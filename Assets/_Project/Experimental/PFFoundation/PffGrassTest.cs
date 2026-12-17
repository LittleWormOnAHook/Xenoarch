// PFF C45 (2026-12-15, worktree only): simple grass placement TEST on the voxel patch (Anthony t128u). Uses Planet Forge's own grass asset:
// the swap prefab of the scene's "SgtLandscapeStaticSpawner (Grass)" (GrassTile1), placed on the voxel ground (Patch.GroundHeightAt), aligned to the
// site up, with the spawner's own density (spacing = sqrt(1 / density)), scale range and random spin. Only inside the site disc (where the SGT cave
// entrance keeps the native spawner from placing grass), and only on columns the player has not changed: a tuft is hidden when any surface-changed
// column lies within its footprint. Nothing outside the patch is touched, and no plugin, geometry, collision or cache code is modified.
// Test only: active with -pff-grasstest.
//
// C56 (2026-12-16, Anthony t35u): the same approved grass replacement now also runs in normal Phase 3 play (scenes named PFF3_*),
// without -pff-grasstest, so grass inside a dug spot is replaced by tufts that disappear only around the dug columns. Other scenes keep
// the -pff-grasstest gate. A dig-anywhere spot gets tufts only after its hole is registered (commit), so no tufts are added on top of the
// native grass while the spot is still on standby.
//
// C48 (Anthony t134u): the same distance behaviour as the native spawner. Beyond the spawner's swapRange (+ swapFalloff) a tuft is drawn as the
// spawner's own cross impostor (StaticMesh + StaticMaterial) with Graphics.DrawMeshInstancedProcedural, exactly as SgtLandscapeStaticSpawner draws it
// (instance data A = position + scale, B = rotation, C.w = -1 so the shader's swap fade hides it inside swapRange); within swapRange the full
// GrassTile1 prefab is shown. The impostor instances are kept in world space with an identity object-to-world matrix.
using System.Collections.Generic;
using SpaceGraphicsToolkit.Landscape;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [DefaultExecutionOrder(9100)]
    public sealed class PffGrassTest : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded; UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
            Ensure();
        }

        static PffGrassTest _inst;

        /// <summary>C56: the grass replacement is active with -pff-grasstest (as before), or in normal play of a Phase 3 scene (PFF3_*).</summary>
        public static bool ReplacementActive
        {
            get
            {
                if (PffArgs.Has("grasstest")) return true;
                for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                { var s = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i); if (s.isLoaded && s.name.StartsWith("PFF3_")) return true; }
                return false;
            }
        }

        static void OnSceneLoaded(UnityEngine.SceneManagement.Scene s, UnityEngine.SceneManagement.LoadSceneMode m) { Ensure(); }

        static void Ensure()
        {
            if (_inst != null || !ReplacementActive) return;
            RemoveLeftoverTufts(); // C58
            var go = new GameObject("PFF Grass Test"); DontDestroyOnLoad(go); _inst = go.AddComponent<PffGrassTest>();
        }

        sealed class Tuft { public GameObject Go; public Vector2 P; public bool Hidden; public Renderer[] Rends; public bool Far; public bool Foreign; public Vector3 World; public Quaternion Rot; public float Scale; public float Seed; public Vector3 Local; }
        sealed class PatchGrass { public PffSiteManager.Site S; public Transform Root; public int Ver = -1; public readonly List<Tuft> Tufts = new List<Tuft>(); }
        readonly Dictionary<PffVoxelSite, PatchGrass> _done = new Dictionary<PffVoxelSite, PatchGrass>();
        SgtLandscapeStaticSpawner _grass; GameObject _prefab; float _next;
        // C48 impostor LOD
        Mesh _impMesh; Material _impMat; MaterialPropertyBlock _mpb; bool _lod;
        const int Batch = 1000;
        readonly Vector4[] _da = new Vector4[Batch], _db = new Vector4[Batch], _dc = new Vector4[Batch];
        static readonly Vector4[] TileOps = Ones();
        static Vector4[] Ones() { var a = new Vector4[Batch / 4]; for (int i = 0; i < a.Length; i++) a[i] = Vector4.one; return a; }
        static readonly int IdA = Shader.PropertyToID("_SGT_ImpostorDataA"), IdB = Shader.PropertyToID("_SGT_ImpostorDataB"), IdC = Shader.PropertyToID("_SGT_ImpostorDataC"),
            IdSwap = Shader.PropertyToID("_SGT_SwapData"), IdTiles = Shader.PropertyToID("_SGT_TileOpacities"), IdO2W = Shader.PropertyToID("_SGT_ObjectToWorld");
        int _lodLog; float _lodNext;

        void Update() { Tick(); }
        void LateUpdate() { if (_lod) Lod(); }
        // C58: Enter Play Mode runs with scene reload disabled, so tufts (and their DontSave patch roots) from the previous Play session can
        // survive into the next one. They are parented outside this session's sites, so nothing hid them: e.g. DA_-91683 (previous session,
        // grassy, 535 tufts) sat 4.1 m from the bare spot DA_-91684 and showed grass there. Remove every tuft not created by this instance.
        static void RemoveLeftoverTufts()
        {
            int n = 0;
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (t == null || t.name != "PFF grass test tuft" || !t.gameObject.scene.IsValid()) continue;
                Destroy(t.gameObject); n++;
            }
            if (n > 0) Debug.Log("[PFF grass test] C58 removed " + n + " replacement tufts left over from an earlier Play session");
        }

        void Tick()
        {
            if (!ReplacementActive) return; // C56: idle if the PFF3 scene was unloaded
            PffPatchObjects.EnsureRunning(); // C63: restart the tree/boulder stand-ins if Fast Play skipped their own start
            if (Time.unscaledTime >= _next)
            {
                _next = Time.unscaledTime + 0.25f;
                var M = PffSiteManager.I;
                if (M != null && (_prefab != null || FindGrass()))
                {
                    foreach (var s in M.Sites) TryPlace(s);
                    foreach (var s in M.DigSpots) TryPlace(s);
                    foreach (var kv in _done) UpdateHidden(kv.Value);
                    CullForeignTufts(M); // C58
                }
            }
        }

        bool FindGrass()
        {
            foreach (var sp in FindObjectsByType<SgtLandscapeStaticSpawner>(FindObjectsInactive.Include))
                if (sp.gameObject.name.Contains("Grass")) { _grass = sp; break; }
            if (_grass == null) { Debug.Log("[PFF grass test] no SgtLandscapeStaticSpawner (Grass) in " + gameObject.scene.name); _next = Time.unscaledTime + 5f; return false; }
            _prefab = _grass.SwapPrefab;
            if (_prefab == null) { Debug.Log("[PFF grass test] grass spawner has no swap prefab"); _next = Time.unscaledTime + 5f; return false; }
            _impMesh = _grass.StaticMesh; _impMat = _grass.StaticMaterial;
            _lod = _impMesh != null && _impMat != null && _grass.SwapRange > 0f && !PffArgs.Has("grassnolod");
            if (_lod) { _mpb = new MaterialPropertyBlock(); _impMat = new Material(_impMat) { enableInstancing = true }; }
            Debug.Log("[PFF grass test] spawner '" + _grass.gameObject.name + "' prefab " + _prefab.name + " density " + _grass.Density + " scale " + _grass.ScaleMin + ".." + _grass.ScaleMax + " tileSize " + _grass.TileSize
                + " | C48 lod " + (_lod ? "on" : "off") + " impostor " + (_impMesh != null ? _impMesh.name : "none") + " / " + (_impMat != null ? _impMat.name : "none") + " swapRange " + _grass.SwapRange + " swapFalloff " + _grass.SwapFalloff);
            return true;
        }

        static bool Live(PffSiteManager.Site s) => s != null && s.Vox != null && s.Vox.Patch != null && s.Vox.Root != null && s.Vox.S == PffVoxelSite.State.Ready;

        // C57: does the Planet Forge grass spawner place grass in the ring around the site disc? Mirrors SgtLandscapeSpawner.SpawnJob:
        // probability = mask * min/max height fades * min/max slope fades, slope from the same 3-point sample (sampleStride along the
        // landscape face axes), heights from the landscape's own SchedulePoints (the jobs the spawner uses). Grass counts as present
        // when the expected number of spawned tufts over the sampled ring is at least 1. Returns false if the sample could not run.
        bool GrassAroundPatch(PffSiteManager.Site s, out bool around)
        {
            around = false;
            var land = PffSiteManager.I != null ? PffSiteManager.I.Land : null;
            if (land == null || _grass == null) return false;
            var hc = PffSiteManager.HoleCentrePatch(s);
            float hr = s.Def != null ? s.Def.holeRadius : 12f;
            float rIn = hr + 2f, rOut = hr + 10f; // ring just outside the hole disc, out to the 40 m patch edge
            const int NA = 24, NR = 3;
            float stride = Mathf.Max(_grass.SampleStride, 0.001f);
            double R = land.Radius;
            var dirs = new List<double3>(); var area = new List<float>();
            for (int a = 0; a < NA; a++)
                for (int k = 0; k < NR; k++)
                {
                    float ang = (a + 0.5f) * Mathf.PI * 2f / NA, rr = rIn + (k + 0.5f) * (rOut - rIn) / NR;
                    float px = hc.x + Mathf.Cos(ang) * rr, pz = hc.z + Mathf.Sin(ang) * rr;
                    if (px < 0f || pz < 0f || px > PffVoxelSite.SiteSize || pz > PffVoxelSite.SiteSize) continue;
                    double3 d0 = s.Vox.DirAtPatch(px, pz);
                    FaceAxes(d0, out var fU, out var fV);
                    dirs.Add(d0 * R);
                    dirs.Add(math.normalize(d0 * R + fU * stride) * R);
                    dirs.Add(math.normalize(d0 * R + fV * stride) * R);
                    area.Add(Mathf.PI * (rOut * rOut - rIn * rIn) / (NA * NR));
                }
            if (dirs.Count == 0) { around = true; return true; }
            var pts = new NativeList<double3>(dirs.Count, Allocator.TempJob);
            foreach (var d in dirs) pts.Add(d);
            SgtLandscape.PendingPoints pp = null;
            try
            {
                pp = land.SchedulePoints(pts); pp.Handle.Complete();
                var tex = _grass.MaskTex; bool maskOk = tex != null && tex.isReadable && (tex.format == TextureFormat.R8 || tex.format == TextureFormat.Alpha8);
                NativeArray<byte> maskPx = maskOk ? tex.GetPixelData<byte>(0) : default(NativeArray<byte>);
                float expected = 0f;
                for (int i = 0; i < area.Count; i++)
                {
                    int g = i * 3;
                    double3 p0 = pp.GetPosition(g), p1 = pp.GetPosition(g + 1), p2 = pp.GetPosition(g + 2);
                    float height = (float)pp.Heights[g];
                    float3 upDir = (float3)pp.Directions[g];
                    float3 norm = math.normalize(math.cross((float3)(p1 - p0), (float3)(p2 - p0))); if (math.dot(norm, upDir) < 0f) norm = -norm;
                    float slope = math.degrees(math.acos(math.saturate(math.abs(math.dot(norm, upDir)))));
                    float prob = 1f;
                    if (maskOk) { double2 uv = pp.DataA[g].xy; float mv = SampleMask(maskPx, tex.width, tex.height, uv); prob = _grass.InvertMask ? 1f - mv : mv; }
                    if (_grass.UseMinHeight) prob *= Mathf.Clamp01((height - _grass.MinHeight) / Mathf.Max(_grass.MinHeightFalloff, 0.0001f));
                    if (_grass.UseMaxHeight) prob *= Mathf.Clamp01((_grass.MaxHeight - height) / Mathf.Max(_grass.MaxHeightFalloff, 0.0001f));
                    if (_grass.UseMinSlope) prob *= Mathf.Clamp01((slope - _grass.MinSlope) / Mathf.Max(_grass.MinSlopeFalloff, 0.0001f));
                    if (_grass.UseMaxSlope) prob *= Mathf.Clamp01((_grass.MaxSlope - slope) / Mathf.Max(_grass.MaxSlopeFalloff, 0.0001f));
                    expected += prob * _grass.Density * area[i];
                }
                around = expected >= 1f;
                Debug.Log("[PFF grass test] site " + s.Vox.Id + ": C57 grass around patch: expected " + expected.ToString("0.0") + " native tufts in ring r " + rIn.ToString("0.0") + ".." + rOut.ToString("0.0") + " m (" + area.Count + " samples) -> " + (around ? "grass present" : "no grass"));
                return true;
            }
            catch (System.Exception e) { Debug.LogWarning("[PFF grass test] C57 grass-around sample failed: " + e.Message); around = false; return false; }
            finally { pts.Dispose(); if (pp != null) pp.Dispose(); }
        }

        // Cube-face tangent axes, as SgtLandscapeSpawner.GridJob.GetFace builds them (dominant axis by largest component).
        static void FaceAxes(double3 d, out double3 fU, out double3 fV)
        {
            double ax = math.abs(d.x), ay = math.abs(d.y), az = math.abs(d.z);
            if (ax >= ay && ax >= az) { double sg = math.sign(d.x); fU = new double3(0, 0, -sg); fV = new double3(0, 1, 0); }
            else if (ay >= az) { double sg = math.sign(d.y); fU = new double3(1, 0, 0); fV = new double3(0, 0, -sg); }
            else { double sg = math.sign(d.z); fU = new double3(sg, 0, 0); fV = new double3(0, 1, 0); }
        }

        // Bilinear wrap-x sample of an R8/Alpha8 mask, like SgtLandscape.Sample_Linear_WrapX.
        static float SampleMask(NativeArray<byte> px, int w, int h, double2 uv)
        {
            double fx = uv.x * w - 0.5, fy = uv.y * h - 0.5;
            int x0 = (int)math.floor(fx), y0 = (int)math.floor(fy); double tx = fx - x0, ty = fy - y0;
            int x1 = x0 + 1, y1 = y0 + 1;
            x0 = ((x0 % w) + w) % w; x1 = ((x1 % w) + w) % w; y0 = math.clamp(y0, 0, h - 1); y1 = math.clamp(y1, 0, h - 1);
            double a = px[y0 * w + x0] / 255.0, b = px[y0 * w + x1] / 255.0, c = px[y1 * w + x0] / 255.0, d = px[y1 * w + x1] / 255.0;
            return (float)math.lerp(math.lerp(a, b, tx), math.lerp(c, d, tx), ty);
        }

        // C59 (Anthony t45u): native grass probability at each candidate tuft position, by the grass spawner's own rules (same sampling as
        // C57 GrassAroundPatch: SchedulePoints triplets along the face axes, mask, min/max height and slope fades). Returns false if the
        // sample could not run yet. prob[i] is the chance the native spawner puts a tuft at cand[i].
        bool NativeGrassProb(PffSiteManager.Site s, List<Vector2> cand, List<float> prob)
        {
            prob.Clear();
            var land = PffSiteManager.I != null ? PffSiteManager.I.Land : null;
            if (land == null || _grass == null) return false;
            if (cand.Count == 0) return true;
            float stride = Mathf.Max(_grass.SampleStride, 0.001f);
            double R = land.Radius;
            var pts = new NativeList<double3>(cand.Count * 3, Allocator.TempJob);
            SgtLandscape.PendingPoints pp = null;
            try
            {
                foreach (var c in cand)
                {
                    double3 d0 = s.Vox.DirAtPatch(c.x, c.y);
                    FaceAxes(d0, out var fU, out var fV);
                    pts.Add(d0 * R);
                    pts.Add(math.normalize(d0 * R + fU * stride) * R);
                    pts.Add(math.normalize(d0 * R + fV * stride) * R);
                }
                pp = land.SchedulePoints(pts); pp.Handle.Complete();
                var tex = _grass.MaskTex; bool maskOk = tex != null && tex.isReadable && (tex.format == TextureFormat.R8 || tex.format == TextureFormat.Alpha8);
                NativeArray<byte> maskPx = maskOk ? tex.GetPixelData<byte>(0) : default(NativeArray<byte>);
                for (int i = 0; i < cand.Count; i++)
                {
                    int g = i * 3;
                    double3 p0 = pp.GetPosition(g), p1 = pp.GetPosition(g + 1), p2 = pp.GetPosition(g + 2);
                    float height = (float)pp.Heights[g];
                    float3 upDir = (float3)pp.Directions[g];
                    float3 norm = math.normalize(math.cross((float3)(p1 - p0), (float3)(p2 - p0))); if (math.dot(norm, upDir) < 0f) norm = -norm;
                    float slope = math.degrees(math.acos(math.saturate(math.abs(math.dot(norm, upDir)))));
                    float p = 1f;
                    if (maskOk) { double2 uv = pp.DataA[g].xy; float mv = SampleMask(maskPx, tex.width, tex.height, uv); p = _grass.InvertMask ? 1f - mv : mv; }
                    if (_grass.UseMinHeight) p *= Mathf.Clamp01((height - _grass.MinHeight) / Mathf.Max(_grass.MinHeightFalloff, 0.0001f));
                    if (_grass.UseMaxHeight) p *= Mathf.Clamp01((_grass.MaxHeight - height) / Mathf.Max(_grass.MaxHeightFalloff, 0.0001f));
                    if (_grass.UseMinSlope) p *= Mathf.Clamp01((slope - _grass.MinSlope) / Mathf.Max(_grass.MinSlopeFalloff, 0.0001f));
                    if (_grass.UseMaxSlope) p *= Mathf.Clamp01((_grass.MaxSlope - slope) / Mathf.Max(_grass.MaxSlopeFalloff, 0.0001f));
                    prob.Add(p);
                }
                return true;
            }
            catch (System.Exception e) { Debug.LogWarning("[PFF grass test] C59 native grass sample failed: " + e.Message); return false; }
            finally { pts.Dispose(); if (pp != null) pp.Dispose(); }
        }

        void TryPlace(PffSiteManager.Site s)
        {
            if (!Live(s) || _done.ContainsKey(s.Vox)) return;
            if (s.Dig && s.Cave == null) return; // C56: dig-anywhere standby (hole not registered yet): native grass still covers the disc, no tufts yet
            // C59 (Anthony t45u): C57 decided once per site from the ring around the hole, so dirt near grass still got tufts. Now each
            // candidate tuft is kept only where the native grass spawner would grow grass at that exact point, with its probability, so
            // native density is matched. The C57 ring check is no longer used here.
            var hc = PffSiteManager.HoleCentrePatch(s);
            float radius = (s.Def != null ? s.Def.holeRadius : 12f) + 1.0f;
            float spacing = _grass.Density > 0f ? Mathf.Sqrt(1f / _grass.Density) : 1f;
            var rng = new System.Random(12345 + s.Vox.Id.GetHashCode());
            var cand = new List<Vector2>();
            for (float x = hc.x - radius; x <= hc.x + radius; x += spacing)
                for (float z = hc.z - radius; z <= hc.z + radius; z += spacing)
                {
                    float px = x + (float)(rng.NextDouble() - 0.5) * spacing * 0.8f, pz = z + (float)(rng.NextDouble() - 0.5) * spacing * 0.8f;
                    float dx = px - hc.x, dz = pz - hc.z; if (dx * dx + dz * dz > radius * radius) continue;
                    if (px < 0.5f || pz < 0.5f || px > PffVoxelSite.SiteSize - 0.5f || pz > PffVoxelSite.SiteSize - 0.5f) continue;
                    cand.Add(new Vector2(px, pz));
                }
            var prob = new List<float>();
            if (!NativeGrassProb(s, cand, prob)) return; // sample not possible yet: try again on the next tick
            var pg = new PatchGrass { S = s, Root = s.Vox.Root }; _done[s.Vox] = pg;
            int n = 0, skipped = 0;
            for (int ci = 0; ci < cand.Count; ci++)
                {
                    float px = cand[ci].x, pz = cand[ci].y;
                    if (rng.NextDouble() >= prob[ci]) { skipped++; continue; } // C59: no native grass here (or thinned like native)
                    float h = s.Vox.Patch.GroundHeightAt(px, pz);
                    var go = Instantiate(_prefab, pg.Root);
                    go.name = "PFF grass test tuft";
                    go.transform.localPosition = new Vector3(px, h, pz);
                    go.transform.localRotation = Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f);
                    go.transform.localScale = _prefab.transform.localScale * Mathf.Lerp(_grass.ScaleMin, _grass.ScaleMax, (float)rng.NextDouble());
                    pg.Tufts.Add(new Tuft { Go = go, P = new Vector2(px, pz), Rends = go.GetComponentsInChildren<Renderer>(true), Seed = (float)rng.NextDouble(), Local = go.transform.localPosition, Scale = go.transform.lossyScale.x, Rot = go.transform.rotation, World = go.transform.position }); n++;
                }
            Debug.Log("[PFF grass test] site " + s.Vox.Id + ": C59 per-tuft native rules: " + cand.Count + " candidates, " + skipped + " skipped where native grass does not grow; placed " + n + " tufts of " + _prefab.name + " inside r " + radius.ToString("0.0") + " m, spacing " + spacing.ToString("0.00") + " m, centre " + hc.x.ToString("0.0") + "," + hc.z.ToString("0.0"));
        }

        // C58: replacement tufts of one site are only hidden by that site's own dug columns. A neighbouring site's tufts (or an earlier
        // session's) inside another committed hole would stay visible over its dug ground. Hide any tuft of a different site inside a
        // committed hole disc, and destroy tufts whose site no longer exists.
        void CullForeignTufts(PffSiteManager M)
        {
            var holes = new List<PffSiteManager.Site>();
            foreach (var s in M.Sites) if (Live(s) && s.Cave != null) holes.Add(s);
            foreach (var s in M.DigSpots) if (Live(s) && s.Cave != null) holes.Add(s);
            List<PffVoxelSite> dead = null;
            foreach (var kv in _done)
            {
                var pg = kv.Value;
                if (pg.Root == null || !Live(pg.S))
                {
                    foreach (var t in pg.Tufts) if (t.Go != null) Destroy(t.Go);
                    pg.Tufts.Clear(); (dead ?? (dead = new List<PffVoxelSite>())).Add(kv.Key); continue;
                }
                foreach (var t in pg.Tufts)
                {
                    if (t.Go == null || t.Foreign) continue;
                    Vector3 w = pg.Root.TransformPoint(t.Local);
                    foreach (var h in holes)
                    {
                        if (h.Vox == kv.Key) continue;
                        Vector3 c = PffSiteManager.HoleCentreWorld(h); Vector3 up = h.Vox.UpWorld;
                        Vector3 d = w - c; d -= up * Vector3.Dot(d, up);
                        float r = (h.Def != null ? h.Def.holeRadius : 12f) + 0.5f;
                        if (d.sqrMagnitude <= r * r) { t.Foreign = true; t.Go.SetActive(false); break; }
                    }
                }
            }
            if (dead != null) foreach (var k in dead) _done.Remove(k);
        }

        void UpdateHidden(PatchGrass pg)
        {
            var s = pg.S; if (!Live(s) || pg.Root == null) return;
            var p = s.Vox.Patch; if (!p.TracksAlteredColumns) return;
            int ver = p.AlteredColumnsVersion; if (ver == pg.Ver) return; pg.Ver = ver;
            var sc = p.SurfaceChangedColumns; int side = 161; if (sc.Length < side * side) return;
            int changed = 0;
            foreach (var t in pg.Tufts)
            {
                if (t.Go == null) continue;
                bool hit = false;
                int cx = Mathf.RoundToInt(t.P.x / 0.25f), cz = Mathf.RoundToInt(t.P.y / 0.25f);
                for (int j = -3; j <= 3 && !hit; j++) for (int i = -3; i <= 3; i++)
                {
                    int ix = cx + i, iz = cz + j; if (ix < 0 || iz < 0 || ix >= side || iz >= side) continue;
                    if (sc[iz * side + ix] != 0) { hit = true; break; }
                }
                if (t.Foreign) { if (t.Go.activeSelf) t.Go.SetActive(false); continue; } // C58
                if (hit != t.Hidden) { t.Hidden = hit; t.Go.SetActive(!hit && !t.Far); changed++; }
            }
            if (changed > 0) Debug.Log("[PFF grass test] site " + s.Vox.Id + ": " + changed + " tufts changed visibility, hidden now " + pg.Tufts.FindAll(t => t.Hidden).Count + " of " + pg.Tufts.Count);
        }

        // C48: per frame, prefab within swapRange + swapFalloff, impostor beyond swapRange (the shader crossfades both over swapFalloff).
        void Lod()
        {
            var cam = Camera.main != null ? Camera.main.transform : PffNav.Cam; // shader fades by _WorldSpaceCameraPos of the rendering camera
            if (cam == null) return;
            Vector3 cp = cam.position;
            float sr = _grass.SwapRange, far = sr + Mathf.Max(_grass.SwapFalloff, 0.001f);
            int count = 0, near = 0; Bounds b = new Bounds(); bool has = false; Transform pg0 = null; bool _act0 = false;
            foreach (var kv in _done)
            {
                var pg = kv.Value; if (pg.Root == null) continue; pg0 = pg.Root;
                foreach (var t in pg.Tufts)
                {
                    if (t.Go == null) continue;
                    if (t.Hidden || t.Foreign) { if (t.Go.activeSelf) t.Go.SetActive(false); continue; } // C58: foreign
                    t.World = pg.Root.TransformPoint(t.Local); t.Rot = pg.Root.rotation * t.Go.transform.localRotation; // current world pose even after origin shifts / while inactive
                    float d = Vector3.Distance(t.World, cp);
                    bool showPrefab = d < far;
                    if (t.Go.activeSelf != showPrefab) t.Go.SetActive(showPrefab);
                    t.Far = !showPrefab; if (!_act0) _act0 = t.Go.activeInHierarchy;
                    if (showPrefab) near++;
                    if (d > sr - 0.01f && count < Batch)
                    {
                        _da[count] = new Vector4(t.World.x, t.World.y, t.World.z, t.Scale);
                        _db[count] = new Vector4(t.Rot.x, t.Rot.y, t.Rot.z, t.Rot.w);
                        _dc[count] = new Vector4(t.Seed, 0f, 0f, PffArgs.Has("grassimpplus") ? 1f : -1f);
                        if (!has) { b = new Bounds(t.World, Vector3.one); has = true; } else b.Encapsulate(t.World);
                        count++;
                    }
                }
            }
            if (count == 0) return;
            b.Expand(4f);
            _mpb.SetVectorArray(IdA, _da); _mpb.SetVectorArray(IdB, _db); _mpb.SetVectorArray(IdC, _dc);
            _mpb.SetVectorArray(IdTiles, TileOps);
            _mpb.SetVector(IdSwap, new Vector4(sr, 1f / Mathf.Max(_grass.SwapFalloff, 0.001f), 0f, 0f));
            _mpb.SetMatrix(IdO2W, Matrix4x4.identity);
            Graphics.DrawMeshInstancedProcedural(_impMesh, 0, _impMat, b, count, _mpb);
            if (Time.unscaledTime >= _lodNext) { _lodNext = Time.unscaledTime + 1f; _lodLog++; Debug.Log("[PFF grass test] C48 lod: impostor instances " + count + ", scale0 " + (count > 0 ? _da[0].w : -1f).ToString("0.00") + " p0 " + (count > 0 ? ((Vector3)_da[0]).ToString("F1") : "-") + " instancing " + _impMat.enableInstancing + " active0 " + (_act0 ? 1 : 0) + " dRoot " + (pg0 != null ? Vector3.Distance(pg0.position, cp) : -1f).ToString("0.0") + " root " + (pg0 != null ? pg0.position.ToString("F1") : "-") + " mainCam " + (Camera.main != null ? Camera.main.name : "null") + ", prefab tufts shown " + near + ", cam " + cp.ToString("F1")); }
        }
    }
}
