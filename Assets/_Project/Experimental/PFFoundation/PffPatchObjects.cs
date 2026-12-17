// PFF C60 (2026-12-16, Anthony t49u/t50u): trees, boulders, rocks and every other landscape-spawner object on a committed dig patch stay
// until a dig reaches that object's own footprint; only then is that one object hidden. Before, the site's SgtLandscapeCave hole made the
// native static spawners skip every instance inside the 12 m hole disc (SgtLandscapeSpawner.SpawnJob PointInHole), and C58 made the
// dig-anywhere respawn honour the hole at once, so all of them vanished across the whole disc. Designated sites register their hole 20 km
// away, so their tiles were always built without those objects.
// Approach (same idea as the C59 grass replacement): keep the native spawners exactly as they are, and put the spawner's own swap prefab
// back inside the hole disc at the positions, rotations and scales the native spawner would have used. The native placement is
// reproduced from the spawner's public settings (tile grid from GetSlices/TileSize, seed, density, sample stride, mask, height and slope
// rules, rotation mode, offset), using the landscape's SchedulePoints like C57/C59. Each stand-in is hidden (renderers and colliders, via
// SetActive) when a surface-changed column of its own site lies within its footprint. Grass keeps its working C59 path and is skipped here.
using System.Collections.Generic;
using SpaceGraphicsToolkit.Landscape;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using RNG = Unity.Mathematics.Random;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [DefaultExecutionOrder(9101)]
    public sealed class PffPatchObjects : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded; UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
            Ensure();
        }

        static PffPatchObjects _inst;
        static bool Pff3Loaded()
        {
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            { var s = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i); if (s.isLoaded && s.name.StartsWith("PFF3_")) return true; }
            return false;
        }
        static void OnSceneLoaded(UnityEngine.SceneManagement.Scene s, UnityEngine.SceneManagement.LoadSceneMode m) { Ensure(); }
        // C63: Anthony 3:09 PM "the trees in a patch all go away again". His Play session (Fast Play, domain + scene reload disabled) logged no
        // "[PFF patch objects]" line at all, while the earlier sessions after a domain reload did: the RuntimeInitializeOnLoadMethod Boot /
        // sceneLoaded start is not reliable across Fast Play entries, so the stand-in component never existed and nothing was put back inside
        // the hole. The grass replacement (PffGrassTest) kept running because its DontDestroyOnLoad object survives between Fast Play sessions.
        // Now PffGrassTest.Tick (running in every PFF3 session) calls EnsureRunning every tick, so the component is recreated whenever missing.
        public static void EnsureRunning() { Ensure(); }

        static void Ensure()
        {
            if (_inst != null || !Pff3Loaded()) return;
            RemoveLeftovers();
            Debug.Log("[PFF patch objects] C63 component started");
            var go = new GameObject("PFF Patch Objects") { hideFlags = HideFlags.DontSave }; DontDestroyOnLoad(go); _inst = go.AddComponent<PffPatchObjects>();
        }

        // Enter Play Mode runs with scene reload disabled: stand-ins from an earlier Play session can survive (as the C58 grass tufts did).
        static void RemoveLeftovers()
        {
            int n = 0;
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (t == null || !t.name.StartsWith("PFF patch object ") || !t.gameObject.scene.IsValid()) continue;
                Destroy(t.gameObject); n++;
            }
            if (n > 0) Debug.Log("[PFF patch objects] C60 removed " + n + " stand-ins left over from an earlier Play session");
        }

        sealed class Obj { public GameObject Go; public Vector2 P; public float Foot; public bool Hidden; }
        sealed class SiteObjects { public PffSiteManager.Site S; public Transform Root; public int Ver = -1; public readonly List<Obj> Objs = new List<Obj>(); }
        readonly Dictionary<PffVoxelSite, SiteObjects> _done = new Dictionary<PffVoxelSite, SiteObjects>();
        float _next;
        // C64 (Anthony t61u): a stand-in is hidden only when a dug column is within this distance of its base/trunk position (was its
        // collider/renderer footprint, up to 6 m, so a wide canopy disappeared from digs far from the trunk). Intended range 2-4 m.
        public const float hideRadiusMeters = 3f;

        static bool Live(PffSiteManager.Site s) => s != null && s.Vox != null && s.Vox.Patch != null && s.Vox.Root != null && s.Vox.S == PffVoxelSite.State.Ready;

        void Update()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.25f;
            if (!Pff3Loaded()) return;
            var M = PffSiteManager.I; if (M == null) return;
            foreach (var s in M.Sites) TryPlace(s, M);
            foreach (var s in M.DigSpots) TryPlace(s, M);
            List<PffVoxelSite> dead = null;
            foreach (var kv in _done)
            {
                var so = kv.Value;
                if (so.Root == null || !Live(so.S)) { foreach (var o in so.Objs) if (o.Go != null) Destroy(o.Go); so.Objs.Clear(); (dead ?? (dead = new List<PffVoxelSite>())).Add(kv.Key); continue; }
                UpdateHidden(so);
            }
            if (dead != null) foreach (var k in dead) _done.Remove(k);
        }

        struct Cand { public double3 Base; public double3 PU, PV; }

        void TryPlace(PffSiteManager.Site s, PffSiteManager M)
        {
            if (!Live(s) || _done.ContainsKey(s.Vox)) return;
            if (s.Cave == null) return; // dig-anywhere standby: native objects still stand on the disc
            var land = M.Land; if (land == null) return;
            var so = new SiteObjects { S = s, Root = s.Vox.Root }; _done[s.Vox] = so;
            var hc = PffSiteManager.HoleCentrePatch(s);
            float hr = s.Def != null ? s.Def.holeRadius : 12f;
            foreach (var sp in land.GetComponentsInChildren<SgtLandscapeStaticSpawner>(false))
            {
                if (sp == null || !sp.isActiveAndEnabled || sp.gameObject.name.Contains("Grass")) continue; // grass: C59 path
                var prefab = sp.SwapPrefab; if (prefab == null) continue;
                try { PlaceForSpawner(s, land, sp, prefab, so, hc, hr); }
                catch (System.Exception e) { Debug.LogWarning("[PFF patch objects] C60 " + sp.gameObject.name + " at " + s.Vox.Id + " failed: " + e.Message); }
            }
        }

        static void Face(int f, double h, out double3 o, out double3 u, out double3 v)
        {
            switch (f)
            {
                case 0: o = new double3(-h, -h, h); u = new double3(1, 0, 0); v = new double3(0, 1, 0); break;
                case 1: o = new double3(h, -h, -h); u = new double3(-1, 0, 0); v = new double3(0, 1, 0); break;
                case 2: o = new double3(h, -h, h); u = new double3(0, 0, -1); v = new double3(0, 1, 0); break;
                case 3: o = new double3(-h, -h, -h); u = new double3(0, 0, 1); v = new double3(0, 1, 0); break;
                case 4: o = new double3(-h, h, -h); u = new double3(1, 0, 0); v = new double3(0, 0, 1); break;
                default: o = new double3(-h, -h, h); u = new double3(1, 0, 0); v = new double3(0, 0, -1); break;
            }
        }

        void PlaceForSpawner(PffSiteManager.Site s, SgtSphereLandscape land, SgtLandscapeStaticSpawner sp, GameObject prefab, SiteObjects so, Vector3 hc, float hr)
        {
            double R = land.Radius; float sc = land.transform.lossyScale.x;
            int slices = sp.GetSlices(); double size = R * 2.0, cs = size / slices;
            // landscape-local direction of the hole centre
            double3 cdir = s.Vox.DirAtPatch(hc.x, hc.z);
            double ax = math.abs(cdir.x), ay = math.abs(cdir.y), az = math.abs(cdir.z);
            int face = az >= ax && az >= ay ? (cdir.z >= 0 ? 0 : 1) : ax >= ay ? (cdir.x >= 0 ? 2 : 3) : (cdir.y >= 0 ? 4 : 5);
            Face(face, R, out var fO, out var fU, out var fV);
            int dom = face < 2 ? 2 : face < 4 ? 0 : 1;
            double3 cube = cdir * R * (R / math.abs(cdir[dom] * R));
            double3 dd = cube - fO; double uVal = math.dot(dd, fU), vVal = math.dot(dd, fV);
            int cU = (int)math.floor(uVal / cs), cV = (int)math.floor(vVal / cs);
            int rad = (int)math.ceil((hr + 4f) / (cs * sc)) + 1;
            float stride = sp.SampleStride;
            var cands = new List<Cand>();
            for (int tu = math.max(0, cU - rad); tu <= math.min(slices - 1, cU + rad); tu++)
                for (int tv = math.max(0, cV - rad); tv <= math.min(slices - 1, cV + rad); tv++)
                {
                    double3 corner = fO + fU * (tu * cs) + fV * (tv * cs);
                    double3 center = fO + fU * (tu * cs + cs * 0.5) + fV * (tv * cs + cs * 0.5);
                    double distSq = math.lengthsq(center);
                    double areaRatio = (R * R * R) / (distSq * math.sqrt(distSq));
                    var rng = new RNG(math.hash(center) + (uint)sp.Seed);
                    double theoretical = cs * cs * areaRatio * sp.Density;
                    if (sp.Distribution == SgtLandscapeSpawner.DistributionType.Grid)
                    {
                        int gridRes = (int)math.round(math.sqrt(theoretical)); if (gridRes < 1) gridRes = 1;
                        double step = cs / gridRes, start = step * 0.5;
                        for (int x = 0; x < gridRes; x++)
                            for (int y = 0; y < gridRes; y++)
                            {
                                double pU = tu * cs + start + x * step, pV = tv * cs + start + y * step;
                                if (sp.GridScatter > 0f)
                                {
                                    uint cellHash = math.hash(center) + (uint)(x + y * gridRes);
                                    var cellRng = new RNG(cellHash + (uint)sp.Seed);
                                    pU += (cellRng.NextDouble() - 0.5) * step * sp.GridScatter;
                                    pV += (cellRng.NextDouble() - 0.5) * step * sp.GridScatter;
                                }
                                AddCand(cands, fO, fU, fV, pU, pV, stride, R);
                            }
                    }
                    else
                    {
                        int baseCount = (int)math.floor(theoretical);
                        double frac = theoretical - baseCount;
                        if (rng.NextDouble() < frac) baseCount += 1;
                        for (int p = 0; p < baseCount; p++)
                        {
                            double pU = tu * cs + rng.NextDouble() * cs, pV = tv * cs + rng.NextDouble() * cs;
                            AddCand(cands, fO, fU, fV, pU, pV, stride, R);
                        }
                    }
                }
            if (cands.Count == 0) return;
            var pts = new NativeList<double3>(cands.Count * 3, Allocator.TempJob);
            SgtLandscape.PendingPoints pp = null;
            int placed = 0;
            try
            {
                foreach (var c in cands) { pts.Add(c.Base); pts.Add(c.PU); pts.Add(c.PV); }
                pp = land.SchedulePoints(pts); pp.Handle.Complete();
                var tex = sp.MaskTex; bool maskOk = tex != null && tex.isReadable && (tex.format == TextureFormat.R8 || tex.format == TextureFormat.Alpha8);
                NativeArray<byte> maskPx = maskOk ? tex.GetPixelData<byte>(0) : default(NativeArray<byte>);
                for (int i = 0; i < cands.Count; i++)
                {
                    int g = i * 3;
                    double3 p0 = pp.GetPosition(g), p1 = pp.GetPosition(g + 1), p2 = pp.GetPosition(g + 2);
                    float height = (float)pp.Heights[g];
                    float3 upDir = (float3)pp.Directions[g];
                    float3 norm = math.normalize(math.cross((float3)(p1 - p0), (float3)(p2 - p0))); if (math.dot(norm, upDir) < 0f) norm = -norm;
                    float slope = math.degrees(math.acos(math.saturate(math.abs(math.dot(norm, upDir)))));
                    var rng = new RNG(math.hash(p0) + (uint)sp.Seed);
                    float prob = 1f;
                    if (maskOk) { double2 uv = pp.DataA[g].xy; float mv = SampleMask(maskPx, tex.width, tex.height, uv); prob = sp.InvertMask ? 1f - mv : mv; }
                    if (sp.UseMinHeight) prob *= Mathf.Clamp01((height - sp.MinHeight) / Mathf.Max(sp.MinHeightFalloff, 0.0001f));
                    if (sp.UseMaxHeight) prob *= Mathf.Clamp01((sp.MaxHeight - height) / Mathf.Max(sp.MaxHeightFalloff, 0.0001f));
                    if (sp.UseMinSlope) prob *= Mathf.Clamp01((slope - sp.MinSlope) / Mathf.Max(sp.MinSlopeFalloff, 0.0001f));
                    if (sp.UseMaxSlope) prob *= Mathf.Clamp01((sp.MaxSlope - slope) / Mathf.Max(sp.MaxSlopeFalloff, 0.0001f));
                    if (prob < rng.NextFloat()) continue;
                    quaternion rot = quaternion.identity;
                    quaternion spin = quaternion.RotateY(rng.NextFloat(0f, math.PI * 2f));
                    float seed = rng.NextFloat();
                    float scale = math.lerp(sp.ScaleMin, sp.ScaleMax, seed);
                    switch (sp.Rotate)
                    {
                        case SgtLandscapeSpawner.RotateType.Randomly: rot = rng.NextQuaternionRotation(); break;
                        case SgtLandscapeSpawner.RotateType.ToLandscapeCenter: rot = math.mul(FromTo(new float3(0, 1, 0), upDir), spin); break;
                        case SgtLandscapeSpawner.RotateType.ToSurfaceNormal: rot = math.mul(FromTo(new float3(0, 1, 0), norm), spin); break;
                    }
                    if (sp.Rotate != SgtLandscapeSpawner.RotateType.Randomly && sp.AngleScatter > 0f)
                    {
                        float3 axis = rng.NextFloat3Direction();
                        rot = math.mul(rot, quaternion.AxisAngle(axis, rng.NextFloat(0f, math.radians(sp.AngleScatter))));
                    }
                    double3 surf = sp.SampleCenter ? (p0 + p1 + p2) / 3.0 : p0;
                    double3 finalPos = surf + (double3)math.rotate(rot, new float3(0, sp.Offset, 0));
                    Vector3 pp0 = s.Vox.PatchFromLand(finalPos);
                    float dx = pp0.x - hc.x, dz = pp0.z - hc.z;
                    if (dx * dx + dz * dz > hr * hr) continue; // outside the hole disc: the native instance is still there
                    if (pp0.x < 0.2f || pp0.z < 0.2f || pp0.x > PffVoxelSite.SiteSize - 0.2f || pp0.z > PffVoxelSite.SiteSize - 0.2f) continue;
                    Vector3 ps = s.Vox.PatchFromLand(surf);
                    float offUp = pp0.y - ps.y; // the spawner's own vertical offset, kept relative to the voxel ground
                    var go = Instantiate(prefab, so.Root);
                    go.name = "PFF patch object " + sp.gameObject.name;
                    go.transform.localPosition = new Vector3(pp0.x, s.Vox.Patch.GroundHeightAt(pp0.x, pp0.z) + offUp, pp0.z);
                    go.transform.rotation = land.transform.rotation * rot;
                    go.transform.localScale = prefab.transform.localScale * scale;
                    go.SetActive(true);
                    so.Objs.Add(new Obj { Go = go, P = new Vector2(pp0.x, pp0.z), Foot = Footprint(go) });
                    placed++;
                }
            }
            finally { pts.Dispose(); if (pp != null) pp.Dispose(); }
            Debug.Log("[PFF patch objects] C60 site " + s.Vox.Id + ": " + sp.gameObject.name + " -> " + placed + " stand-in(s) inside the hole disc (r " + hr.ToString("0.0") + " m), from " + cands.Count + " native candidates");
        }

        static void AddCand(List<Cand> c, double3 fO, double3 fU, double3 fV, double pU, double pV, float stride, double R)
        {
            c.Add(new Cand
            {
                Base = math.normalize(fO + fU * pU + fV * pV) * R,
                PU = math.normalize(fO + fU * (pU + stride) + fV * pV) * R,
                PV = math.normalize(fO + fU * pU + fV * (pV + stride)) * R
            });
        }

        // Horizontal footprint radius in patch metres, from colliders if the prefab has any, else renderers.
        static float Footprint(GameObject go)
        {
            bool has = false; Bounds b = new Bounds();
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) { if (!has) { b = c.bounds; has = true; } else b.Encapsulate(c.bounds); }
            if (!has) foreach (var r in go.GetComponentsInChildren<Renderer>(true)) { if (!has) { b = r.bounds; has = true; } else b.Encapsulate(r.bounds); }
            if (!has) return 0.5f;
            float lossy = Mathf.Max(0.0001f, go.transform.lossyScale.x / Mathf.Max(0.0001f, go.transform.localScale.x));
            float f = Mathf.Max(b.extents.x, b.extents.z) / Mathf.Max(0.0001f, go.transform.lossyScale.x) * go.transform.lossyScale.x;
            return Mathf.Clamp(f, 0.5f, 6f);
        }

        static quaternion FromTo(float3 from, float3 to)
        {
            float dot = math.dot(from, to);
            if (dot > 0.999999f) return quaternion.identity;
            if (dot < -0.999999f)
            {
                float3 axis = math.abs(from.z) < 0.9f ? new float3(-from.y, from.x, 0) : new float3(0, -from.z, from.y);
                return quaternion.AxisAngle(math.normalize(axis), math.PI);
            }
            return math.normalize(new quaternion(new float4(math.cross(from, to), 1f + dot)));
        }

        static float SampleMask(NativeArray<byte> px, int w, int h, double2 uv)
        {
            double fx = uv.x * w - 0.5, fy = uv.y * h - 0.5;
            int x0 = (int)math.floor(fx), y0 = (int)math.floor(fy); double tx = fx - x0, ty = fy - y0;
            int x1 = x0 + 1, y1 = y0 + 1;
            x0 = ((x0 % w) + w) % w; x1 = ((x1 % w) + w) % w; y0 = math.clamp(y0, 0, h - 1); y1 = math.clamp(y1, 0, h - 1);
            double a = px[y0 * w + x0] / 255.0, b = px[y0 * w + x1] / 255.0, c = px[y1 * w + x0] / 255.0, d = px[y1 * w + x1] / 255.0;
            return (float)math.lerp(math.lerp(a, b, tx), math.lerp(c, d, tx), ty);
        }

        void UpdateHidden(SiteObjects so)
        {
            var p = so.S.Vox.Patch; if (!p.TracksAlteredColumns) return;
            int ver = p.AlteredColumnsVersion; if (ver == so.Ver) return; so.Ver = ver;
            var sc = p.SurfaceChangedColumns; int side = 161; if (sc.Length < side * side) return;
            int changed = 0;
            foreach (var o in so.Objs)
            {
                if (o.Go == null || o.Hidden) continue;
                bool hit = false;
                int cx = Mathf.RoundToInt(o.P.x / 0.25f), cz = Mathf.RoundToInt(o.P.y / 0.25f);
                float rad = hideRadiusMeters; // C64: from the base position, not the canopy/footprint
                int rc = Mathf.CeilToInt(rad / 0.25f);
                float f2 = rad * rad;
                for (int j = -rc; j <= rc && !hit; j++)
                    for (int i = -rc; i <= rc; i++)
                    {
                        float ex = i * 0.25f, ez = j * 0.25f; if (ex * ex + ez * ez > f2) continue;
                        int ix = cx + i, iz = cz + j; if (ix < 0 || iz < 0 || ix >= side || iz >= side) continue;
                        if (sc[iz * side + ix] != 0) { hit = true; break; }
                    }
                if (hit) { o.Hidden = true; o.Go.SetActive(false); changed++; } // renderers and colliders go together
            }
            if (changed > 0) Debug.Log("[PFF patch objects] C60 site " + so.S.Vox.Id + ": " + changed + " object(s) hidden by digging at their footprint, hidden now " + so.Objs.FindAll(o => o.Hidden).Count + " of " + so.Objs.Count);
        }
    }
}
