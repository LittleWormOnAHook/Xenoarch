// PFFoundation Phase 3 (2026-12-15, worktree only): designated-site manager + dig-anywhere spots on native Planet Forge.
// Designated sites (stable ids from the write-once registry, PffSiteCache):
//   Dormant -> Registered (native SgtLandscapeCave hole, registered while the observer is >= preRegisterKm away so every fine
//   chunk generated on approach already carries it; a "lid" collider from the authoritative surface covers the footprint from
//   that moment) -> Preparing (our voxel patch, async heights + Burst generation, cache loaded async in parallel) -> Active
//   (voxel colliders live, cached edits replayed, lid removed) -> Releasing (hole unregistered when far; the voxel patch is kept
//   until native collision inside the footprint is verified restored, or the observer is so far that no fine chunk can exist)
//   -> Dormant. Never MarkForRebuild. The 64-entrance SGT limit is enforced HERE (SGT has no bounds check): designated sites
//   use at most 64 - digReserve entrances, nearest first; slots are recycled from the farthest released sites.
// Dig-anywhere spots: PffVoxelSite in standby (built, invisible, no collision) -> commit on the first stroke: voxel colliders on
//   first, next frame native hole for future chunks + exact clipped replacement of existing chunk colliders (PffNativeCut).
//   Removal: restore swapped chunk meshes, unregister the hole, keep the voxel collider until native ground inside is verified.
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using DMI.Xenoarch.Experimental.VoxelPatch;
using DMI.Xenoarch.Integrations.PlanetForge;
using SpaceGraphicsToolkit.Landscape;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [DefaultExecutionOrder(-400)]
    public sealed class PffSiteManager : MonoBehaviour
    {
        public const int Cap = 64;
        public static PffSiteManager I;
        public int designatedCount = 24, digReserve = 8;
        public float preRegisterKm = 20f, registerKm = 400f, prepareKm = 8f, releaseKm = 600f;
        public enum St { Dormant, Registered, Preparing, Active, Releasing }
        public sealed class Site
        {
            public PffSiteDef Def; public St S; public bool Dig; public SgtLandscapeCave Cave; public GameObject Lid; public PffVoxelSite Vox;
            public Task<PffSiteRecord> Load; public PffSiteRecord Rec; public bool Replayed; public PffNativeCut Cut; public int CommitFrame = -1;
            public double RegisterMs, PrepareStartT = -1, ActiveLatencyMs = -1, CutMs; public int Artifacts = 6; public string Log = "";
            public float3[] ArtifactPos; // patch-local
        }
        public readonly List<Site> Sites = new List<Site>();
        public readonly List<Site> DigSpots = new List<Site>();
        public bool Ready { get; private set; } public SgtSphereLandscape Land; public SgtPlanetHeightSource Heights; public string Body, TerrainKey; public bool RegistryCreated;
        /// <summary>P1: the one shared authoritative record of active native-collider cutouts and original SGT collider meshes (per-site Cut objects are handles into it).</summary>
        public readonly PffNativeCut.Registry NativeCuts = new PffNativeCut.Registry();
        Transform _nativeRoot; Material _mat; SgtLandscapeCaveData _tpl; float _next; public static readonly StringBuilder EventLog = new StringBuilder();
        public int RefusedByCap, Recycled; public double MaxTickMs;

        void Awake() { I = this; gameObject.AddComponent<PffLodHold>().M = this; } // C37: LOD hold at live sites
        void OnDestroy() { SaveAll(true); foreach (var s in Sites) Drop(s); foreach (var s in DigSpots) Drop(s); NativeCuts.Clear(); if (I == this) I = null; }
        void OnApplicationQuit() => SaveAll(true);

        public static void Ev(string s) { EventLog.Append(Time.realtimeSinceStartup.ToString("0.00")).Append("s ").AppendLine(s); }
        public int Entrances() { int n = 0; foreach (var s in Sites) if (s.Cave != null) n++; foreach (var s in DigSpots) if (s.Cave != null) n++; return n; }
        public int ActivePatches() { int n = 0; foreach (var s in Sites) if (s.Vox != null) n++; foreach (var s in DigSpots) if (s.Vox != null) n++; return n; }

        bool Init()
        {
            // Phase 3 fix (11:20): Land is published only once the landscape is activated and Init completes, so callers that wait
            // for Land != null (PffSiteTest) never see a half-initialised manager (empty Body, 0 sites) and Init is retried until then.
            var land = PffNav.Land != null ? PffNav.Land : FindAnyObjectByType<SgtSphereLandscape>();
            if (land == null || !land.IsActivated) return false;
            Land = land;
            Heights = Land.GetComponent<SgtPlanetHeightSource>(); if (Heights == null) { Heights = Land.gameObject.AddComponent<SgtPlanetHeightSource>(); Heights.landscape = Land; }
            Body = PfUniverseAdapter.SiteBodyFor(gameObject.scene.name) ?? ("PF:" + gameObject.scene.name.Replace("PFF3_", "").Replace("PFF_", "")); Heights.bodyId = Body; // P4A-02: a visit through the universe adapter keys the registry by the Xenoarch body id; direct-open scenes keep their Phase 3 key
            TerrainKey = Body + "|R" + Land.Radius.ToString("0") + "|" + Land.name + "|v1";
            _nativeRoot = Land.transform.Find("Colliders");
            var sh = Shader.Find("Universal Render Pipeline/Lit"); _mat = new Material(sh != null ? sh : Shader.Find("Standard")) { name = "PFF voxel ground", color = new Color(0.55f, 0.52f, 0.48f) };
            var go = new GameObject("PFF hole template"); go.SetActive(false); go.transform.SetParent(transform, false);
            _tpl = go.AddComponent<SgtLandscapeCaveData>(); _tpl.Entrances.Add(new SgtLandscapeCaveData.Entrance { Shape = SgtLandscapeCaveData.ShapeType.Circle, Radius = 12f, Size = new Vector3(1f, 8f / 12f, 1f) });
            foreach (var c in FindObjectsByType<SgtLandscapeCave>()) if (!c.name.StartsWith("PFF")) { c.gameObject.SetActive(false); Ev("disabled scene cave " + c.name + " (exact cap accounting)"); }
            var reg = PffSiteCache.LoadOrCreateRegistry(Body, TerrainKey, Generate, out RegistryCreated);
            foreach (var d in reg.sites) Sites.Add(new Site { Def = d });
            Ready = true;
            Ev("init body=" + Body + " key=" + TerrainKey + " sites=" + Sites.Count + (RegistryCreated ? " (registry CREATED, written once)" : " (registry LOADED, not regenerated)") + " cache=" + PffSiteCache.Root);
            return true;
        }

        List<PffSiteDef> Generate()
        {
            var regional = PfSiteRegions.TryGenerate(Body, Land, gameObject.scene.name); if (regional != null) return regional; // P4A-06: scaled adapter visits only (regional distribution); everything else below is unchanged
            // deterministic from the body id; land sites only (above sea level by the authoritative height), stable ids
            var l = new List<PffSiteDef>(); uint h = 2166136261; foreach (var ch in Body) h = (h ^ ch) * 16777619;
            var rnd = new Unity.Mathematics.Random(h | 1); int i = 0;
            while (l.Count < designatedCount && i < 4000)
            {
                i++; var d = math.normalize(new double3(rnd.NextDouble(-1, 1), rnd.NextDouble(-0.8, 0.8), rnd.NextDouble(-1, 1)));
                if (PffNav.SurfaceR(d) < Land.Radius) continue;
                l.Add(new PffSiteDef { id = Body.Replace("PF:", "") + "-S" + (l.Count + 1).ToString("000"), x = d.x, y = d.y, z = d.z, seed = rnd.NextUInt() });
            }
            return l;
        }

        double DistKm(double3 dir)
        {
            var cam = PffNav.ReadCamLocal(); double sc = Land.transform.lossyScale.x; var p = dir * PffNav.SurfaceR(dir);
            return math.length(cam - p) * sc / 1000.0;
        }

        void Update()
        {
            if (!Ready && !Init()) return;
            if (PffNav.Cam == null) return;
            var sw = Stopwatch.StartNew();
            foreach (var s in Sites) Advance(s);
            foreach (var s in DigSpots) Advance(s);
            NativeGuard();
            if (Time.unscaledTime >= _next) { _next = Time.unscaledTime + 0.5f; Policy(); }
            double ms = sw.Elapsed.TotalMilliseconds; if (ms > MaxTickMs && Time.frameCount > 10) MaxTickMs = ms;
        }

        void Policy()
        {
            // nearest designated sites first; capacity enforced externally
            Sites.Sort((a, b) => DistKm(a.Def.Dir).CompareTo(DistKm(b.Def.Dir)));
            int budget = Cap - digReserve;
            for (int i = 0; i < Sites.Count; i++)
            {
                var s = Sites[i]; double km = DistKm(s.Def.Dir);
                bool want = i < budget && km < registerKm;
                if (want && s.S == St.Dormant && km >= preRegisterKm) Register(s, km);
                if (s.S == St.Registered && km < prepareKm) Prepare(s);
                if (!want && km > releaseKm && (s.S == St.Registered || s.S == St.Active || s.S == St.Preparing)) BeginRelease(s, "far " + km.ToString("0") + " km");
                if (s.S == St.Releasing) TryFinishRelease(s, km);
            }
            // Dig-anywhere spots are not in Sites, so their release never finished: they stayed Releasing and kept the voxel patch.
            // Original moon dig field frees a removed pit after its hold (removeHoldSeconds) once the cutout is gone. Use the same
            // finish check as designated sites, then drop the spot so the same location can be started again.
            for (int i = DigSpots.Count - 1; i >= 0; i--)
            {
                var s = DigSpots[i];
                if (s.S != St.Releasing) continue;
                TryFinishRelease(s, DistKm(s.Def.Dir));
                if (s.S == St.Dormant) DigSpots.RemoveAt(i);
            }
        }

        bool RegisterHole(Site s, double3 dir, float r)
        {
            if (Entrances() + 1 > Cap) { RefusedByCap++; Ev("CAP refused " + s.Def.id + " (entrances " + Entrances() + ")"); return false; }
            var sw = Stopwatch.StartNew();
            var go = new GameObject("PFF hole " + s.Def.id); go.SetActive(false); go.transform.SetParent(Land.transform, false);
            go.transform.localPosition = (float3)(math.normalize(dir) * Land.Radius);
            var tpl = _tpl; if (math.abs(r - 12f) > 0.01f) { var g2 = new GameObject("PFF hole template r" + r); g2.SetActive(false); g2.transform.SetParent(transform, false); tpl = g2.AddComponent<SgtLandscapeCaveData>(); tpl.Entrances.Add(new SgtLandscapeCaveData.Entrance { Shape = SgtLandscapeCaveData.ShapeType.Circle, Radius = r, Size = new Vector3(1f, 8f / r, 1f) }); }
            var cave = go.AddComponent<SgtLandscapeCave>(); cave.Prefab = tpl; go.SetActive(true); var _ = cave.SpawnedInstance;
            s.Cave = cave; s.RegisterMs = sw.Elapsed.TotalMilliseconds; return true;
        }

        void Register(Site s, double km)
        {
            if (!RegisterHole(s, s.Def.Dir, s.Def.holeRadius)) return;
            s.Lid = BuildLid(s.Def.Dir, s.Def.holeRadius + 2f);
            s.S = St.Registered; Ev("register " + s.Def.id + " at " + km.ToString("0.0") + " km, " + s.RegisterMs.ToString("0.000") + " ms, entrances " + Entrances());
        }

        GameObject BuildLid(double3 dir, float r)
        {
            int g = 17; double sc = Land.transform.lossyScale.x; var t1 = PffNav.Tangent(dir, new double3(0, 1, 0)); var t2 = math.cross(dir, t1);
            var pts = new NativeList<double3>(g * g, Allocator.TempJob);
            for (int j = 0; j < g; j++) for (int i = 0; i < g; i++) { double u = (i / (double)(g - 1) - 0.5) * 2 * r / sc, w = (j / (double)(g - 1) - 0.5) * 2 * r / sc; pts.Add(math.normalize(dir * Land.Radius + t1 * u + t2 * w) * Land.Radius); }
            var pp = Land.SchedulePoints(pts); pts.Dispose(); pp.Handle.Complete();
            var c = math.round(pp.GetPosition((g / 2) * g + g / 2));
            var v = new Vector3[g * g]; for (int k = 0; k < g * g; k++) v[k] = (Vector3)(float3)(pp.GetPosition(k) - c); pp.Dispose();
            var idx = new int[(g - 1) * (g - 1) * 6]; int q = 0;
            for (int j = 0; j < g - 1; j++) for (int i = 0; i < g - 1; i++) { int a = j * g + i, b = a + 1, cc = a + g, d = cc + 1; idx[q++] = a; idx[q++] = b; idx[q++] = cc; idx[q++] = b; idx[q++] = d; idx[q++] = cc; }
            var m = new Mesh { name = "PFF lid" }; m.vertices = v; m.triangles = idx;
            var go = new GameObject("PFF lid"); go.transform.SetParent(Land.transform, false); go.transform.localPosition = (float3)c;
            go.AddComponent<MeshCollider>().sharedMesh = m; return go;
        }

        void Prepare(Site s)
        {
            s.Vox = new PffVoxelSite(s.Def.id, Land, Heights, s.Def.Dir, s.Def.seed, VoxMat, renderAll: true, collideWhenReady: true, matchRendered: false); // C20: designated sites prepare at < 8 km where the rendered LOD is still coarse (matched heights were off by up to the 5 m clamp); authoritative heights = what the converged native surface shows
            s.Load = PffSiteCache.LoadAsync(Body, s.Def.id, s.Def.seed, TerrainKey);
            s.PrepareStartT = Time.realtimeSinceStartupAsDouble; s.S = St.Preparing; Ev("prepare " + s.Def.id);
        }

        void Advance(Site s)
        {
            if (s.Vox != null) s.Vox.Tick();
            if (s.Rec == null && s.Load != null && s.Load.IsCompleted) { s.Rec = s.Load.Result; s.Load = null; Ev("cache " + s.Def.id + ": " + s.Rec.Note); }
            if (s.S == St.Preparing && s.Vox != null && s.Vox.S == PffVoxelSite.State.Ready && s.Rec != null)
            {
                if (!s.Replayed) { foreach (var e in s.Rec.Edits) { var re = e; if (LimitToMeetingEdge(s, ref re)) s.Vox.Patch.Enqueue(re); } s.Replayed = true; MakeArtifacts(s); }
                if (s.Vox.Patch.Idle && s.Vox.Patch.EnabledColliderCount > 0)
                {
                    if (s.Lid != null) { Destroy(s.Lid); s.Lid = null; }
                    s.S = St.Active; s.ActiveLatencyMs = (Time.realtimeSinceStartupAsDouble - s.PrepareStartT) * 1000.0;
                    Ev("ACTIVE " + s.Def.id + " latency " + s.ActiveLatencyMs.ToString("0") + " ms (heights+objects " + s.Vox.BuildMs.ToString("0.0") + " ms main thread, relief " + s.Vox.Relief.ToString("0.0") + " m, clamped " + s.Vox.Clamped + ", replayed " + s.Rec.Edits.Count + " edits; " + s.Vox.Note.Trim() + ")");
                }
            }
            if (s.Dig && s.CommitFrame > 0 && s.Cut == null && Time.frameCount > s.CommitFrame)
            {
                // hand-off step 2 (next frame after voxel colliders went live): native hole for future chunks + exact cut of existing chunks
                var up = s.Vox.UpWorld; var c = HoleCentreWorld(s); // C36: exact hole centre (was Frame.position)
                RegisterHole(s, s.Def.Dir, s.Def.holeRadius);
                if (s.Cave != null) PffDigVegetation.RespawnAroundNewHole(Land, s.Def.id); // C55: tiles spawned before this hole existed keep grass/trees/boulders over the dig; respawn them so they honour it (as designated sites do)
                s.Cut = new PffNativeCut(NativeCuts, s.Def.id); if (_nativeRoot != null) { bool ex = HoleCentreLand(s, out var cl); s.Cut.Apply(_nativeRoot, c, up, s.Def.holeRadius, ex, cl); } // C39: exact land-local cut
                s.CutMs = s.Cut.CutMs + s.Cut.BakeWaitMs; s.S = St.Active;
                Ev("dig " + s.Def.id + " committed: hole " + s.RegisterMs.ToString("0.00") + " ms, cut " + s.Cut.Chunks + " chunks (" + s.Cut.TrisSplit + " split, " + s.Cut.TrisRemoved + " removed) build " + s.Cut.CutMs.ToString("0.00") + " ms + bake wait " + s.Cut.BakeWaitMs.ToString("0.00") + " ms | native cut record: " + NativeCuts.Summary());
            }
        }

        // C26: native collision must not come back inside an active excavation after LOD changes. SGT bakes the registered hole
        // into chunks it builds later, but chunks that existed before registration (or coarse ones shown during an LOD swap) do not
        // carry it. Whenever SGT adds/removes chunk colliders, the exact circular cut (PffNativeCut; P1: shared record, idempotent - a collider is
        // only rebuilt, from its ORIGINAL mesh, when its set of active cutouts changed) is re-applied for active sites within 3 km. Designated sites get their first cut when they turn Active
        // (voxel colliders already live, so collision is never removed before its replacement exists).
        int _guardChildren = -1; public static int GuardRecuts; public static double GuardMaxMs;
        void NativeGuard()
        {
            if (_nativeRoot == null) return;
            int cc = _nativeRoot.childCount; if (cc == _guardChildren) return; _guardChildren = cc;
            var sw = Stopwatch.StartNew(); bool any = false;
            for (int pass = 0; pass < 2; pass++)
            {
                var list = pass == 0 ? Sites : DigSpots;
                foreach (var s in list)
                {
                    if (s.S != St.Active || s.Vox == null || s.Vox.Frame == null || s.Vox.Patch == null || s.Vox.Patch.EnabledColliderCount == 0) continue;
                    if (s.Dig && s.Cut == null) continue; // dig spot not committed yet: Advance does the first cut
                    if (DistKm(s.Def.Dir) > 3.0) continue;
                    if (s.Cut == null) s.Cut = new PffNativeCut(NativeCuts, s.Def.id);
                    { bool ex = HoleCentreLand(s, out var cl); s.Cut.Apply(_nativeRoot, HoleCentreWorld(s), s.Vox.UpWorld, s.Def.holeRadius, ex, cl); } any = true; // C39: exact land-local cut // C36: exact hole centre
                }
            }
            if (any) { GuardRecuts++; double ms = sw.Elapsed.TotalMilliseconds; if (ms > GuardMaxMs) GuardMaxMs = ms; }
        }

        void MakeArtifacts(Site s)
        {
            var r = new Unity.Mathematics.Random(s.Def.seed | 1); s.ArtifactPos = new float3[s.Artifacts];
            for (int i = 0; i < s.Artifacts; i++) { float x = r.NextFloat(-9, 9), z = r.NextFloat(-9, 9); float gx = x + 20f, gz = z + 20f; float gy = s.Vox.Patch.GroundHeightAt(gx, gz) - r.NextFloat(0.6f, 3.5f); s.ArtifactPos[i] = new float3(gx, gy, gz); }
        }

        void BeginRelease(Site s, string why)
        {
            if (s.Cave != null) { Kill(s.Cave); s.Cave = null; }
            if (s.Lid != null) { Destroy(s.Lid); s.Lid = null; }
            if (s.Cut != null) { s.Cut.Restore(); }
            if (s.Rec != null && s.Rec.Dirty) { var _ = PffSiteCache.SaveAsync(Body, s.Rec); }
            s.S = St.Releasing; Ev("release " + s.Def.id + " (" + why + "): hole unregistered, voxel collision kept until native ground is verified; native cut record: " + NativeCuts.Summary());
        }

        void TryFinishRelease(Site s, double km)
        {
            bool verified = s.Vox == null || NativeRestored(s);
            if (verified || km > releaseKm * 2)
            {
                Ev("released " + s.Def.id + (verified ? " (native ground inside verified)" : " (observer " + km.ToString("0") + " km: no fine chunk can exist)") + "; patch freed");
                Drop(s); s.S = St.Dormant; Recycled++;
            }
        }

        bool NativeRestored(Site s)
        {
            if (_nativeRoot == null || s.Vox == null || s.Vox.Frame == null || Land == null) return false;
            // The site frame sits at the integer planet radius, which can be hundreds of metres from the drawn surface.
            // Aim at the authoritative surface along the site direction, and keep that aim after the cave is removed.
            var f = s.Vox.Frame; var hits = new RaycastHit[16];
            var tr = Land.transform; double3 sd = math.normalize(s.Def.Dir);
            Vector3 c = tr.TransformPoint((float3)(sd * PffNav.SurfaceR(sd)));
            Vector3 up = tr.TransformDirection((float3)sd).normalized;
            Vector3 side = Vector3.ProjectOnPlane(f.right, up).normalized;
            Vector3 fwd = Vector3.Cross(up, side).normalized;
            for (int k = 0; k < 5; k++)
            {
                Vector3 off = k == 1 ? side * 6f : k == 2 ? -side * 6f : k == 3 ? fwd * 6f : k == 4 ? -fwd * 6f : Vector3.zero;
                var o = c + off + up * 30f;
                int n = Physics.RaycastNonAlloc(o, -up, hits, 80f, ~0, QueryTriggerInteraction.Ignore); bool ok = false;
                for (int i = 0; i < n; i++) if (hits[i].collider.transform.parent == _nativeRoot) ok = true;
                if (!ok) return false;
            }
            return true;
        }

        void Drop(Site s)
        {
            if (s.Rec != null && s.Rec.Dirty) { var _ = PffSiteCache.SaveAsync(Body, s.Rec); }
            if (s.Cave != null) Kill(s.Cave); s.Cave = null;
            if (s.Lid != null) Destroy(s.Lid); s.Lid = null;
            if (s.Cut != null) { s.Cut.Restore(); s.Cut = null; }
            s.Vox?.Dispose(); s.Vox = null; s.Rec = null; s.Replayed = false; s.Load = null;
        }

        // ---------- dig-anywhere ----------
        public Site StartDigSpot(Vector3 world)
        {
            var l = Land.transform.InverseTransformPoint(world); var d = math.normalize(new double3(l.x, l.y, l.z));
            var q = math.round(d * Land.Radius); // 1 m quantized planet-local position -> stable id
            string id = "DA_" + (long)q.x + "_" + (long)q.y + "_" + (long)q.z; uint seed = (uint)(id.GetHashCode());
            foreach (var x in DigSpots) if (x.Def.id == id) return x;
            if (DigSpotBlocked(world, d, out LastDigBlock)) { UnityEngine.Debug.Log("[PFF dig spacing] C65 dig blocked: " + LastDigBlock); return null; } // C65
            var s = new Site { Def = new PffSiteDef { id = id, x = d.x, y = d.y, z = d.z, seed = seed, holeRadius = 12f }, Dig = true, S = St.Preparing };
            s.Vox = new PffVoxelSite(id, Land, Heights, d, seed, VoxMat, renderAll: false, collideWhenReady: false, matchRendered: false); // C53: was matchRendered: true. Seeded before the LOD hold engages (it needs the cave, set at commit), the drawn rim then refines away from that seed; the held rim converges to the height function (designated sites, measured flush)
            s.Load = PffSiteCache.LoadAsync(Body, id, seed, TerrainKey); s.PrepareStartT = Time.realtimeSinceStartupAsDouble;
            DigSpots.Add(s); Ev("dig spot " + id + " standby build started"); return s;
        }

        // C65 (Anthony t64u): dig patches need a zone between them so they never overlap. A dig-anywhere patch is a 40 m square
        // (PffVoxelSite.SiteSize) centred on the dig point, in a frame that is practically parallel to its neighbours' frames (same tangent
        // reference, < 0.001 deg apart over 100 m on this planet). Two squares do not overlap when, in the existing patch's frame, the centre
        // offset is >= 40 m on x or on z; 2 m margin is added for the frame difference and the native cut/rim (13.5 m cut, 15 m show rim lie
        // well inside the square), so a NEW patch may not start with its centre inside a 42 m x 42 m square (half 42 m) around an existing
        // patch centre. A dig point inside an existing patch's usable area never gets here (SiteAt / the walker reuse that patch). Sites with no
        // voxel patch yet (designated, dormant) are compared by centre distance >= 42 * sqrt(2) = 59.4 m (no frame to compare in).
        // Only creation is blocked; existing patches, saves and overlaps from before are not touched.
        public const float PatchSpacingMeters = 42f;
        public static string LastDigBlock = "";
        bool DigSpotBlocked(Vector3 world, double3 dirNew, out string why)
        {
            string w = ""; why = ""; double sc = Land.transform.lossyScale.x, mPerUnit = Land.Radius * sc;
            bool Check(Site s)
            {
                if (s == null || s.Def == null) return false;
                if (s.Vox != null && s.Vox.Frame != null)
                {
                    var l = s.Vox.Frame.InverseTransformPoint(world);
                    if (Mathf.Abs(l.x) < PatchSpacingMeters && Mathf.Abs(l.z) < PatchSpacingMeters) { w = "too close to patch " + s.Def.id + " (offset " + l.x.ToString("0.0") + ", " + l.z.ToString("0.0") + " m; a new patch needs " + PatchSpacingMeters.ToString("0") + " m on x or z)"; return true; }
                    return false;
                }
                double m = math.distance(math.normalize(dirNew), s.Def.Dir) * mPerUnit;
                if (m < PatchSpacingMeters * 1.41421356) { w = "too close to site " + s.Def.id + " (" + m.ToString("0.0") + " m; needs " + (PatchSpacingMeters * 1.41421356).ToString("0.0") + " m)"; return true; }
                return false;
            }
            bool hit = false; foreach (var s in DigSpots) if (!hit && Check(s)) hit = true;
            foreach (var s in Sites) if (!hit && Check(s)) hit = true;
            why = w; return hit;
        }

        /// <summary>First stroke: hand-off step 1 (voxel colliders live now); step 2 (hole + native cut) runs next frame in Advance.</summary>
        public bool CommitDigSpot(Site s)
        {
            if (s.Vox == null || s.Vox.S != PffVoxelSite.State.Ready || s.Rec == null) return false;
            if (!s.Replayed) { foreach (var e in s.Rec.Edits) { var re = e; if (LimitToMeetingEdge(s, ref re)) s.Vox.Patch.Enqueue(re); } s.Replayed = true; MakeArtifacts(s); }
            s.Vox.Patch.CollidersSuspended = false; s.CommitFrame = Time.frameCount; s.ActiveLatencyMs = (Time.realtimeSinceStartupAsDouble - s.PrepareStartT) * 1000.0; return true;
        }

        public void RemoveDigSpot(Site s) { BeginRelease(s, "dig spot removal"); }

        /// <summary>Applies one dig/add stroke (patch-local edit) and records it for the cache; returns main-thread ms.</summary>
        public double Stroke(Site s, Vector3 world, float radius, bool add, float rating = 0f)
        {
            if (s.Vox == null || s.Vox.Patch == null) return -1; var sw = Stopwatch.StartNew();
            var c = s.Vox.ToPatch(world);
            var e = new VoxelEdit { center = c, radius = radius, intensity = 1f, action = add ? Digger.Modules.Core.Sources.ActionType.Add : Digger.Modules.Core.Sources.ActionType.Dig, brush = Digger.Modules.Core.Sources.BrushType.Sphere, heightRatio = 1f, rating = rating, requestTimestamp = Stopwatch.GetTimestamp() };
            if (!LimitToMeetingEdge(s, ref e)) return -2;
            if (s.Vox.Patch.Guard(ref e) == EditResult.Rejected) return -2;
            s.Vox.Patch.Enqueue(e);
            if (s.Rec != null) { s.Rec.Edits.Add(e); s.Rec.Dirty = true; }
            if (!add && s.ArtifactPos != null && s.Rec != null) for (int i = 0; i < s.ArtifactPos.Length; i++) if (!s.Rec.Discovered.Contains(i) && math.distance(s.ArtifactPos[i], (float3)c) <= radius + 0.3f) { s.Rec.Discovered.Add(i); Ev("artifact " + s.Def.id + "#" + i + " DISCOVERED"); }
            return sw.Elapsed.TotalMilliseconds;
        }


        /// <summary>Keep a dig or add stroke inside the edge where native terrain meets the voxel ground.
        /// That edge is the exact cut disc (hole radius 12 m + 0.25 m + the SGT hole margin, 13.5 m).
        /// The existing square edge wall is farther out (17 m from the centre), so a stroke could pass the meeting edge,
        /// cut native terrain outside the opening, and expose the underneath texture. Shrink the brush so its reach stays inside the disc; reject it if the centre is already past the edge.</summary>
        static bool LimitToMeetingEdge(Site s, ref VoxelEdit e)
        {
            if (s == null || s.Vox == null || s.Vox.Root == null || s.Def == null) return true;
            var hc = HoleCentrePatch(s);
            float margin = PffDigClip.I != null ? PffDigClip.I.sgtHoleMargin : 1.25f;
            float edge = s.Def.holeRadius + 0.25f + Mathf.Max(0f, margin);
            float dx = e.center.x - hc.x, dz = e.center.z - hc.z;
            float dist = Mathf.Sqrt(dx * dx + dz * dz);
            float cap = edge - dist;
            if (cap >= e.radius) return true;
            if (cap < DMI.Xenoarch.Experimental.VoxelPatch.VoxelPatch.MinClipRadius) return false;
            e.radius = cap;
            return true;
        }

        /// <summary>C26: recover a discovered artifact (persistent; saved with the site record).</summary>
        public bool Recover(Site s, int i) { if (s.Rec == null || !s.Rec.Discovered.Contains(i) || s.Rec.Recovered.Contains(i)) return false; s.Rec.Recovered.Add(i); s.Rec.Dirty = true; Ev("artifact " + s.Def.id + "#" + i + " RECOVERED"); return true; }

        public Site SiteAt(Vector3 world) { foreach (var s in DigSpots) if (s.Vox != null && s.Vox.Contains(world)) return s; foreach (var s in Sites) if (s.Vox != null && s.Vox.Contains(world)) return s; return null; }

        public void SaveAll(bool all) { foreach (var s in Sites) if (s.Rec != null && s.Rec.Dirty) { var _ = PffSiteCache.SaveAsync(Body, s.Rec); } foreach (var s in DigSpots) if (s.Rec != null && s.Rec.Dirty) { var _ = PffSiteCache.SaveAsync(Body, s.Rec); } }

        public Transform NativeRoot => _nativeRoot;
        /// <summary>Phase 3 visual clipping: the DigClip pit material when PffDigClip is present (no z-fighting with native ground), else URP Lit.</summary>
        Material VoxMat => PffDigClip.I != null && PffDigClip.I.PitMaterial != null ? PffDigClip.I.PitMaterial : _mat;
        /// <summary>Deactivate first (SGT unregisters in OnDisable immediately), then destroy: a deferred Destroy alone would let an old
        /// and a new entrance coexist for one LateUpdate and could exceed SGT's 64 slots.</summary>
        static System.Reflection.FieldInfo _anchorF;
        /// <summary>C36: exact centre of a site's native hole in patch-local metres. SGT opens the hole around the cave's double
        /// anchorPosition (read by reflection, never written); the cave transform's float world position is up to ~0.5 m off on a
        /// 5,000 km planet, which shifted the voxel "show" disc against the native hole (dark crescent gap on one side, overlap on the other)
        /// and the native collider cut against both.</summary>
        public static Vector3 HoleCentrePatch(Site s)
        {
            if (s == null || s.Vox == null) return new Vector3(20f, 0f, 20f);
            if (s.Cave != null)
            {
                if (_anchorF == null) _anchorF = typeof(SgtLandscapeCave).GetField("anchorPosition", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (_anchorF != null && _anchorF.GetValue(s.Cave) is double3 a && math.lengthsq(a) > 1.0) return s.Vox.PatchFromLand(a);
            }
            return s.Vox.PatchFromLand((double3)(float3)(math.normalize(s.Def.Dir) * s.Vox.LandRadius));
        }
        /// <summary>C39: the same exact hole centre in landscape-local units (double), for cutting SGT's collider chunks in their own
        /// exact frame (child localPosition = int3 Origin), independent of float world matrices at planet scale and of the frame's
        /// last LateUpdate pose (the cut at commit runs in Update, one frame after the frame was posed - up to ~1 m stale while descending).</summary>
        public static bool HoleCentreLand(Site s, out double3 land)
        {
            land = default; if (s == null || s.Vox == null) return false;
            if (s.Cave != null)
            {
                if (_anchorF == null) _anchorF = typeof(SgtLandscapeCave).GetField("anchorPosition", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (_anchorF != null && _anchorF.GetValue(s.Cave) is double3 a && math.lengthsq(a) > 1.0) { land = a; return true; }
            }
            return false;
        }
        public static Vector3 HoleCentreWorld(Site s) => s != null && s.Vox != null && s.Vox.Root != null ? s.Vox.Root.TransformPoint(HoleCentrePatch(s)) : Vector3.zero;

        static void Kill(SgtLandscapeCave c) { if (c == null) return; c.gameObject.SetActive(false); Destroy(c.gameObject); }

        // tests only: bare holes (no patch) to exercise the external cap and slot recycling
        public Site TestRegister(double3 dir) { var s = new Site { Def = new PffSiteDef { id = "CAPTEST" + DigSpots.Count, x = dir.x, y = dir.y, z = dir.z } }; if (!RegisterHole(s, dir, 12f)) return null; DigSpots.Add(s); return s; }
        public void TestUnregister(Site s) { if (s.Cave != null) Kill(s.Cave); s.Cave = null; DigSpots.Remove(s); }
    }
}









