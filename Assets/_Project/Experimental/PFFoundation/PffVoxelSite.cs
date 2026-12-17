// PFFoundation Phase 3 (2026-12-15, worktree only): adapter that runs OUR existing voxel excavation engine (VoxelPatch: Digger
// Burst density/edit/marching-cubes jobs, async mesh + Physics.BakeMesh pipeline, procedural geology strata + hardness) on a
// native Planet Forge landscape. It mirrors VoxelPatchMoonDigField.CreateSiteNow (same 40 x 40 m patch, 0.25 m voxels, 3 m
// collider-only ring, relief-adaptive height, clamping, VoxelPatchConfig fields, planetOrigin for geology) with three PF changes:
// (1) heights come from SgtPlanetHeightSource (SGT's own SchedulePoints jobs) scheduled ASYNC and completed on a later frame;
// (2) the site frame keeps an INTEGER planet-local position, but (C33, 15 Dec 2026) is a SCENE-ROOT object posed from the landscape
//     transform in double precision every frame (SyncFrame). As a child of the landscape (planet ~5,000 km from the world origin)
//     Unity composed every chunk's world matrix through 4e6 m intermediates (float step 0.25-0.5 m), so each 8 m chunk landed up to
//     ~0.25 m off its neighbours: the visible cracks / height steps between chunks and the collision holes along chunk borders;
// (3) optional rendered-height matching through VoxelPatchMoonRenderedHeights.Resolve (reads SGT's drawn visuals) when close.
// The engine itself is not changed.
using System;
using System.Diagnostics;
using DMI.Xenoarch.Experimental.VoxelPatch;
using DMI.Xenoarch.Experimental.VoxelPatch.Moon;
using DMI.Xenoarch.Integrations.PlanetForge;
using SpaceGraphicsToolkit.Landscape;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using VPatch = DMI.Xenoarch.Experimental.VoxelPatch.VoxelPatch;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PffVoxelSite : IDisposable
    {
        public const float SiteSize = 40f, SiteHeight = 16f, Ring = 3f, Sp = 0.25f;
        const int Cells = 160;
        public enum State { Sampling, Generating, Ready, Failed, Disposed }
        public State S { get; private set; }
        public readonly string Id; public readonly double3 Dir; public readonly uint Seed;
        public Transform Frame, Root; public VPatch Patch;
        public double SampleMs, BuildMs, ReadyMs, RenderedMaxAbsM = -1; public int Clamped, RenderedMatched; public float Relief;
        public bool Rendered; public string Note = "";
        readonly SgtSphereLandscape _land; readonly SgtPlanetHeightSource _hs; readonly Material _mat;
        readonly bool _renderAll, _collideWhenReady, _matchRendered;
        NativeArray<double3> _dirs; NativeArray<double> _radii; JobHandle _h; IDisposable _scratch;
        double3 _origin, _up, _right, _fwd; int _genMark; readonly Stopwatch _sw = new Stopwatch(); float _t0;
        public float[] SeedHeights; public float Bottom;

        /// <param name="renderAll">designated sites (native hole above): draw the voxel ground at once; dig-anywhere: only edited chunks.</param>
        public PffVoxelSite(string id, SgtSphereLandscape land, SgtPlanetHeightSource hs, double3 dirLocal, uint seed, Material mat, bool renderAll, bool collideWhenReady, bool matchRendered)
        {
            Id = id; _land = land; _hs = hs; Dir = math.normalize(dirLocal); Seed = seed; _mat = mat; _renderAll = renderAll; _collideWhenReady = collideWhenReady; _matchRendered = matchRendered;
            _t0 = Time.realtimeSinceStartup; _sw.Start();
            double sc = land.transform.lossyScale.x;
            _up = Dir; _right = PffNav.Tangent(Dir, new double3(0, 1, 0)); _fwd = math.cross(_right, _up);
            _origin = math.round(Dir * land.Radius); // integer planet-local position: exact in float
            Frame = new GameObject("PFF voxel site " + id) { hideFlags = HideFlags.DontSave }.transform;
            _landT = land.transform; _frameLocalRot = Quaternion.LookRotation((float3)_fwd, (float3)_up);
            SyncFrame();
            Frame.gameObject.AddComponent<PffFrameFollow>().Site = this;
            int res = Cells + 1, n = res * res;
            _dirs = new NativeArray<double3>(n, Allocator.Persistent); _radii = new NativeArray<double>(n, Allocator.Persistent);
            for (int iz = 0; iz < res; iz++) for (int ix = 0; ix < res; ix++)
                {
                    double x = (ix * Sp - SiteSize * 0.5) / sc, z = (iz * Sp - SiteSize * 0.5) / sc;
                    _dirs[iz * res + ix] = math.normalize(_origin + _right * x + _fwd * z);
                }
            if (!hs.TryScheduleSurfaceRadii(_dirs, _radii, out _h, out _scratch)) { S = State.Failed; Note = "height source not ready"; return; }
            JobHandle.ScheduleBatchedJobs();
            S = State.Sampling; SampleMs = _sw.Elapsed.TotalMilliseconds;
        }

        /// <summary>Advance once per frame. Main-thread work per call stays small: height completion + patch objects once, then patch.Tick().</summary>
        public void Tick()
        {
            SyncFrame();
            if (S == State.Sampling)
            {
                if (!_h.IsCompleted) return;
                var sw = Stopwatch.StartNew();
                _h.Complete(); _scratch?.Dispose(); _scratch = null;
                if (_matchRendered)
                {
                    try { var st = VoxelPatchMoonRenderedHeights.Resolve(_land, _hs, Dir, SiteSize * 0.7072 / _land.transform.lossyScale.x, _dirs, _radii); RenderedMatched = st.rendered; RenderedMaxAbsM = st.maxAbs * _land.transform.lossyScale.x; Rendered = true; Note += " rendered-match " + st; }
                    catch (Exception e) { Note += " rendered-match failed: " + e.Message; }
                }
                Build();
                BuildMs = sw.Elapsed.TotalMilliseconds;
                return;
            }
            if (S == State.Generating || S == State.Ready) Patch.Tick();
            if (S == State.Generating && Patch.Idle && Patch.BatchesCompleted > _genMark)
            {
                S = State.Ready; ReadyMs = (Time.realtimeSinceStartup - _t0) * 1000.0;
                if (_collideWhenReady) Patch.CollidersSuspended = false;
            }
        }

        void Build()
        {
            int res = Cells + 1, n = res * res; double sc = _land.transform.lossyScale.x;
            var h = new float[n]; float mn = float.MaxValue, mx = float.MinValue;
            for (int i = 0; i < n; i++) { var p = _dirs[i] * _radii[i]; h[i] = (float)(math.dot(p - _origin, _up) * sc); if (h[i] < mn) mn = h[i]; if (h[i] > mx) mx = h[i]; }
            _dirs.Dispose(); _radii.Dispose();
            Relief = mx - mn;
            float above = 9f, solid = 1.5f, siteH = SiteHeight; // same defaults as VoxelPatchMoonDigField (surfaceAboveBottomMeters, solidFloorMeters)
            float loN = solid + 1f, top = (mx - mn) * 0.5f + above, bot = above - (mx - mn) * 0.5f;
            if (top > SiteHeight - 1f || bot < loN) { above = Mathf.Max(above, (mx - mn) * 0.5f + 9f); siteH = Mathf.Max(SiteHeight, Mathf.Ceil(((mx - mn) * 0.5f + above + 1.5f) / 8f) * 8f); }
            float bottom = (mn + mx) * 0.5f - above, lo = solid + 1f, hi = siteH - 1f;
            for (int i = 0; i < n; i++) { float v = h[i] - bottom; if (v < lo || v > hi) { Clamped++; v = Mathf.Clamp(v, lo, hi); } h[i] = v; }
            Bottom = bottom; SeedHeights = h;
            var rootGo = new GameObject("Patch") { hideFlags = HideFlags.DontSave };
            Root = rootGo.transform; Root.SetParent(Frame, false); Root.localPosition = new Vector3(-SiteSize * 0.5f, bottom, -SiteSize * 0.5f); Root.localRotation = Quaternion.identity;
            var cfg = new VoxelPatchConfig { voxelSize = Sp, sizeMeters = new Vector3(SiteSize, siteH, SiteSize), chunkCells = 32, meshBuffers = 2, maxChunksPerBatch = 8, baseHeight = above, solidFloorMeters = solid, edgeWallMeters = Ring, geology = true, geologySeed = Seed };
            var po = _origin * sc + (_right * (-SiteSize * 0.5) + _fwd * (-SiteSize * 0.5) + _up * bottom); cfg.planetOrigin = po; // planet-space origin (m) for geology/strata
            Patch = new VPatch(cfg, Root, _mat, withRenderers: true, objectFlags: HideFlags.DontSave);
            Patch.RenderOnlyEditedChunks = !_renderAll;
            Patch.ReleaseBackMeshes = true;
            Patch.EnableAlteredColumnTracking();
            Patch.CollidersSuspended = true; // no collision until the whole patch is built (then _collideWhenReady releases it)
            Patch.SetHeightGrid(h, res, res, Sp);
            _genMark = Patch.BatchesCompleted;
            Patch.BeginGenerate();
            S = State.Generating;
        }

        /// <summary>World point -> patch-local metres (VPatch edit space).</summary>
        public Vector3 ToPatch(Vector3 world) => Root.InverseTransformPoint(world);
        public bool Contains(Vector3 world, float margin = 0f) { if (Frame == null) return false; var l = Frame.InverseTransformPoint(world); return Mathf.Abs(l.x) < SiteSize * 0.5f - Ring - margin && Mathf.Abs(l.z) < SiteSize * 0.5f - Ring - margin; }
        public Vector3 UpWorld => Frame.up;

        /// <summary>C36: landscape-local point (double) -> patch-local metres, exact (no float round trip through the 5,000 km hierarchy).</summary>
        public Vector3 PatchFromLand(double3 p) { double sc = _landT.lossyScale.x; var d = p - _origin; return new Vector3((float)(math.dot(d, _right) * sc + SiteSize * 0.5), (float)(math.dot(d, _up) * sc - Bottom), (float)(math.dot(d, _fwd) * sc + SiteSize * 0.5)); }
        public double LandRadius => _land != null ? _land.Radius : 0.0;
        /// <summary>C35: landscape-local unit direction of patch-local (px, pz), the same mapping Build samples heights with.</summary>
        public double3 DirAtPatch(float px, float pz) { double sc = _landT.lossyScale.x; return math.normalize(_origin + _right * ((px - SiteSize * 0.5) / sc) + _fwd * ((pz - SiteSize * 0.5) / sc)); }
        /// <summary>C35: patch-local height (m, before clamping) of the surface point at dir and landscape-local radius.</summary>
        public float PatchHeight(double3 dir, double radius) => (float)(math.dot(dir * radius - _origin, _up) * _landT.lossyScale.x) - Bottom;

        /// <summary>C35 diagnosis (read-only): drawn native ground (PffDrawnSurface) against the voxel ground and the height function on
        /// rings of radius rads[k] around patch-local (cx, cz).</summary>
        public string DrawnVsVoxel(float cx, float cz, float[] rads, int per)
        {
            if (Patch == null || _hs == null) return "no patch";
            int n = rads.Length * per; var dirs = new double3[n]; var radii = new double[n]; var auth = new double[n]; var px = new float[n]; var pz = new float[n]; var dep = new int[n];
            for (int k = 0; k < rads.Length; k++) for (int i = 0; i < per; i++) { int q = k * per + i; float a = i * 2f * Mathf.PI / per; px[q] = cx + rads[k] * Mathf.Cos(a); pz[q] = cz + rads[k] * Mathf.Sin(a); dirs[q] = DirAtPatch(px[q], pz[q]); }
            var nd = new NativeArray<double3>(dirs, Allocator.TempJob); var nr = new NativeArray<double>(n, Allocator.TempJob);
            bool ok = _hs.SampleSurfaceRadii(nd, nr); for (int i = 0; i < n; i++) { radii[i] = nr[i]; auth[i] = nr[i]; } nd.Dispose(); nr.Dispose();
            if (!ok) return "height source sample failed";
            var st = PffDrawnSurface.Resolve(_land, _hs, Dir, SiteSize * 0.7072 / _landT.lossyScale.x, dirs, radii, dep);
            var sb = new System.Text.StringBuilder(st.ToString());
            for (int k = 0; k < rads.Length; k++)
            {
                double sv = 0, mv = 0, ss = 0, sa = 0, ma = 0; int c = 0, dmin = 999, dmax = -1;
                for (int i = 0; i < per; i++)
                {
                    int q = k * per + i; if (dep[q] < 0) continue; c++; dmin = math.min(dmin, dep[q]); dmax = math.max(dmax, dep[q]);
                    float dh = PatchHeight(dirs[q], radii[q]), vh = Patch.GroundHeightAt(px[q], pz[q]), ah = PatchHeight(dirs[q], auth[q]);
                    sv += math.abs(dh - vh); ss += dh - vh; mv = math.max(mv, math.abs(dh - vh)); sa += math.abs(dh - ah); ma = math.max(ma, math.abs(dh - ah));
                }
                sb.Append(" | r " + rads[k].ToString("0.00") + ": drawn-voxel mean " + (c > 0 ? sv / c : 0).ToString("0.000") + " max " + mv.ToString("0.000") + " signed " + (c > 0 ? ss / c : 0).ToString("0.000") + ", drawn-heightfn mean " + (c > 0 ? sa / c : 0).ToString("0.000") + " max " + ma.ToString("0.000") + ", depth " + dmin + "-" + dmax + " (" + c + "/" + per + ")");
            }
            return sb.ToString();
        }

        readonly Transform _landT; readonly Quaternion _frameLocalRot;
        /// <summary>C33: poses the scene-root site frame at landscape.TransformPoint(_origin) computed in DOUBLE precision (the landscape's
        /// float position / rotation / scale are exact in double; only the final ~1 km world position is rounded once), and mirrors the
        /// landscape's active state. Called from Tick and from PffFrameFollow.LateUpdate (after floating-origin snaps).</summary>
        public void SyncFrame()
        {
            if (Frame == null || _landT == null) return;
            bool act = _landT.gameObject.activeInHierarchy; if (Frame.gameObject.activeSelf != act) Frame.gameObject.SetActive(act);
            Vector3 lp = _landT.position; Quaternion lq = _landT.rotation; Vector3 ls = _landT.lossyScale;
            double3 v = _origin * new double3(ls.x, ls.y, ls.z), u = new double3(lq.x, lq.y, lq.z); double w = lq.w;
            double3 t2 = 2.0 * math.cross(u, v); double3 rv = v + w * t2 + math.cross(u, t2);
            double3 wp = new double3(lp.x, lp.y, lp.z) + rv;
            Frame.SetPositionAndRotation(new Vector3((float)wp.x, (float)wp.y, (float)wp.z), lq * _frameLocalRot);
            if (Frame.localScale != ls) Frame.localScale = ls;
        }

        public void Dispose()
        {
            if (S == State.Disposed) return;
            if (S == State.Sampling) { _h.Complete(); _scratch?.Dispose(); }
            if (_dirs.IsCreated) _dirs.Dispose(); if (_radii.IsCreated) _radii.Dispose();
            Patch?.Dispose(); Patch = null;
            if (Frame != null) UnityEngine.Object.Destroy(Frame.gameObject);
            S = State.Disposed;
        }
    }
}


