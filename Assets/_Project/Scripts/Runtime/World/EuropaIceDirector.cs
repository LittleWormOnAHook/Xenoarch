using System.Collections;
using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Excavation;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.Galaxy;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.World
{
    /// <summary>
    /// Shared runtime ice dressing (Europa, Enceladus): chunky rugged formations, pressure ridges and cracked ice shelves.
    /// Built under a new "[Xenoarch Europa Ice]" root that is never saved. Keeps clear of dig sites, fences,
    /// landing zones, the base zone, walking corridors, caches, resource nodes, player spawns and any existing
    /// non-terrain collider, so placed scene objects are never touched. Data: Resources/World/EuropaIceProfile.
    /// </summary>
    public sealed class EuropaIceDirector : MonoBehaviour
    {
        public const string RootName = "[Xenoarch Europa Ice]";
        EuropaIceProfile _profile;
        EuropaIceMeshes.Set _meshes;
        Material _formationMat, _shelfMat;
        bool _ownsFallbackMats;

        void OnEnable() => SceneManager.sceneLoaded += OnLoaded;
        void OnDisable() => SceneManager.sceneLoaded -= OnLoaded;
        void Start() => StartCoroutine(BuildLater(SceneManager.GetActiveScene()));
        void OnLoaded(Scene s, LoadSceneMode m) { if (m == LoadSceneMode.Single) StartCoroutine(BuildLater(s)); }
        void OnDestroy()
        {
            EuropaIceMeshes.Destroy(_meshes);
            if (_ownsFallbackMats)
            {
                if (_formationMat != null) Destroy(_formationMat);
                if (_shelfMat != null) Destroy(_shelfMat);
            }
        }

        sealed class Ctx
        {
            public EuropaIceProfile p;
            public System.Random rng;
            public Terrain terrain; public TerrainData td; public Vector3 tp, size;
            public List<Vector3> discs; public List<(Vector2, Vector2)> paths;
            public readonly List<Vector4> placed = new List<Vector4>();
            public Transform root;
            public Rect rect;
        }

        IEnumerator BuildLater(Scene scene)
        {
            // Let landing zones, caches, resource nodes and rocks build first so ice can avoid them.
            yield return null; yield return null; yield return null; yield return null;
            if (scene.IsValid() && scene.isLoaded) Build(scene);
        }

        void Build(Scene scene)
        {
            var session = XenoarchRuntime.Session;
            if (session == null || session.Config.galaxy == null) return;
            var body = session.Config.galaxy.FindBodyByScene(scene.name);
            if (body == null) return;
            if (_profile == null) _profile = Resources.Load<EuropaIceProfile>(EuropaIceProfile.ResourcePath);
            var p = _profile;
            if (p == null)
            {
                p = ScriptableObject.CreateInstance<EuropaIceProfile>();
                p.hideFlags = HideFlags.DontSave;
                _profile = p;
            }
            if (!p.AppliesTo(body.Id)) return;
            if (p.FormationCount <= 0 && p.ShelfCount <= 0 && p.RidgeCount <= 0) return;
            foreach (var r in scene.GetRootGameObjects()) if (r.name == RootName) return;
            Terrain terrain = null;
            foreach (var r in scene.GetRootGameObjects()) { terrain = r.GetComponentInChildren<Terrain>(); if (terrain != null) break; }
            if (terrain == null || terrain.terrainData == null) return;

            var discs = new List<Vector3>();
            foreach (var s in session.Exploration.SitesInScene(scene.name))
                discs.Add(new Vector3(s.position.x, s.position.z, s.radius * 1.42f + p.siteClearance));
            Vector3? basePos = null; var zonePos = new List<Vector3>();
            foreach (var z in FindObjectsByType<LandingZone>(FindObjectsInactive.Include))
            {
                if (z.gameObject.scene != scene) continue;
                var zp = z.transform.position;
                bool isBase = string.IsNullOrEmpty(z.siteId);
                discs.Add(new Vector3(zp.x, zp.z, z.footprint + (isBase ? p.baseClearance : p.zoneClearance)));
                if (isBase) basePos = zp; else zonePos.Add(zp);
            }
            if (body.hasBaseLanding) { basePos ??= body.baseLanding; discs.Add(new Vector3(body.baseLanding.x, body.baseLanding.z, 8f + p.baseClearance)); }
            foreach (var sp in FindObjectsByType<Player.PlayerSpawnPoint>(FindObjectsInactive.Include))
                if (sp.gameObject.scene == scene) discs.Add(new Vector3(sp.transform.position.x, sp.transform.position.z, 10f));
            var vd = Valuables.ValuableSiteDirector.Instance;
            if (vd != null) foreach (var v in vd.Sites) discs.Add(new Vector3(v.position.x, v.position.z, p.cacheClearance));
            foreach (var n in FindObjectsByType<Materials.ResourceNode>(FindObjectsInactive.Include))
                if (n.gameObject.scene == scene) discs.Add(new Vector3(n.transform.position.x, n.transform.position.z, p.nodeClearance));
            foreach (var site in FindObjectsByType<ExcavationSite>(FindObjectsInactive.Include))
            {
                if (site.gameObject.scene != scene) continue;
                float rad = site.Definition != null ? site.Definition.radius * 1.42f + p.siteClearance : p.siteClearance + 8f;
                var pos = site.transform.position;
                discs.Add(new Vector3(pos.x, pos.z, rad));
            }
            var paths = new List<(Vector2, Vector2)>();
            if (basePos.HasValue) foreach (var z in zonePos) paths.Add((new Vector2(basePos.Value.x, basePos.Value.z), new Vector2(z.x, z.z)));

            var root = new GameObject(RootName);
            SceneManager.MoveGameObjectToScene(root, scene);
            var tp = terrain.transform.position;
            var size = terrain.terrainData.size;
            Rect rect = body.surfaceMapRect.width >= 50f
                ? body.surfaceMapRect
                : new Rect(tp.x + p.edgeMargin, tp.z + p.edgeMargin, Mathf.Max(8f, size.x - p.edgeMargin * 2f), Mathf.Max(8f, size.z - p.edgeMargin * 2f));

            EnsureMeshes(p);
            EnsureMaterials(p);

            int seed = (session.Config.galaxy.seed * 486187739) ^ Materials.MaterialsDirector.StableHash("europa.ice." + body.Id);
            var c = new Ctx
            {
                p = p, rng = new System.Random(seed), terrain = terrain, td = terrain.terrainData,
                tp = tp, size = size, discs = discs, paths = paths, root = root.transform, rect = rect,
            };
            var rng = c.rng;
            float margin = Mathf.Min(20f, Mathf.Min(rect.width, rect.height) * 0.04f);
            float Rx() => Mathf.Lerp(rect.xMin + margin, rect.xMax - margin, (float)rng.NextDouble());
            float Rz() => Mathf.Lerp(rect.yMin + margin, rect.yMax - margin, (float)rng.NextDouble());

            int shelves = 0;
            for (int t = 0; t < p.ShelfCount * 24 && shelves < p.ShelfCount; t++)
            {
                if (TryPlaceShelf(c, Rx(), Rz())) shelves++;
            }

            int ridgeChunks = 0, ridges = 0;
            var ridgeRange = p.RidgeChunks;
            for (int t = 0; t < p.RidgeCount * 20 && ridges < p.RidgeCount; t++)
            {
                float x = Rx(), z = Rz();
                if (!Normal(c, x, z, out var nrm)) continue;
                if (Vector3.Angle(nrm, Vector3.up) > p.maxSlope) continue;
                float ang = (float)rng.NextDouble() * Mathf.PI * 2f;
                var dir = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
                int n = rng.Next(Mathf.Max(1, ridgeRange.x), Mathf.Max(ridgeRange.x, ridgeRange.y) + 1);
                int got = 0;
                float along = 0f;
                for (int i = 0; i < n * 3 && got < n; i++)
                {
                    float side = Gauss(rng) * 1.4f;
                    float px = x + dir.x * along + -dir.y * side;
                    float pz = z + dir.y * along + dir.x * side;
                    float scaleMul = got == 0 ? 1.15f : (0.7f + (float)rng.NextDouble() * 0.5f);
                    if (TryPlaceChunk(c, px, pz, p.maxSlope, 0.25f, scaleMul))
                    {
                        got++;
                        along += 1.6f + (float)rng.NextDouble() * 2.2f;
                    }
                    else along += 1.1f;
                }
                if (got >= 2) { ridges++; ridgeChunks += got; }
            }

            int made = 0, attempts = 0;
            Vector2 groupCentre = default; int groupLeft = 0;
            int want = p.FormationCount;
            while (made < want && attempts < want * 12)
            {
                attempts++;
                float x, z; float scaleMul = 1f;
                if (groupLeft > 0)
                {
                    float a = (float)rng.NextDouble() * Mathf.PI * 2f, rr = 1.6f + (float)rng.NextDouble() * 5f;
                    x = groupCentre.x + Mathf.Cos(a) * rr; z = groupCentre.y + Mathf.Sin(a) * rr;
                    scaleMul = 0.55f + (float)rng.NextDouble() * 0.4f;
                    groupLeft--;
                }
                else { x = Rx(); z = Rz(); }
                bool grouped = scaleMul < 0.99f;
                if (!TryPlaceChunk(c, x, z, p.maxSlope, grouped ? 0.25f : 1f, scaleMul)) continue;
                made++;
                if (!grouped && rng.NextDouble() < p.clusterShare) { groupCentre = new Vector2(x, z); groupLeft = 2 + rng.Next(3); }
            }

            Debug.Log($"[Xenoarch] Europa ice on {body.displayName}: {made} chunky formations, {ridgeChunks} in {ridges} pressure ridges, {shelves} cracked shelves{(p.useExtremePreset ? " (extreme preset)" : "")}");
        }

        void EnsureMeshes(EuropaIceProfile p)
        {
            if (_meshes.chunksHigh != null && _meshes.chunksHigh.Length > 0 && _meshes.chunksHigh[0] != null) return;
            var meshRng = new System.Random(8361 ^ 0x51c3e);
            _meshes = EuropaIceMeshes.Build(meshRng, p.CrackDepth, p.CrackWidth, p.ShelfThickness);
        }

        void EnsureMaterials(EuropaIceProfile p)
        {
            if (_formationMat != null && _shelfMat != null) return;
            if (p.formationMaterial != null) { _formationMat = p.formationMaterial; _formationMat.enableInstancing = true; }
            if (p.shelfMaterial != null) { _shelfMat = p.shelfMaterial; _shelfMat.enableInstancing = true; }
            if (_formationMat != null && _shelfMat != null) return;
            _ownsFallbackMats = true;
            if (_formationMat == null) _formationMat = ProceduralIceMat("EuropaIce Formation (runtime)", new Color(0.78f, 0.88f, 0.95f), 0.55f, 17);
            if (_shelfMat == null) _shelfMat = ProceduralIceMat("EuropaIce Shelf (runtime)", new Color(0.86f, 0.93f, 1f), 0.74f, 31);
        }

        static Material ProceduralIceMat(string name, Color baseCol, float smoothness, int seed)
        {
            var sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Hidden/InternalErrorShader");
            var mat = new Material(sh) { name = name, hideFlags = HideFlags.DontSave, enableInstancing = true };
            const int n = 128;
            var albedo = new Texture2D(n, n, TextureFormat.RGBA32, true) { name = name + " Albedo", wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.DontSave };
            var bump = new Texture2D(n, n, TextureFormat.RGBA32, true) { name = name + " Nrm", wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.DontSave };
            var aPx = new Color[n * n];
            var h = new float[n * n];
            float ox = seed % 97, oz = (seed / 7) % 91;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = (float)x / n, v = (float)y / n;
                    float s = Mathf.PerlinNoise(ox + u * 6f, oz + v * 6f) * 0.65f + Mathf.PerlinNoise(ox + u * 19f, oz + v * 19f) * 0.35f;
                    float crack = Mathf.Abs(Mathf.PerlinNoise(ox + 40f + u * 8f, oz + v * 8f) - 0.5f);
                    crack = 1f - Mathf.SmoothStep(0f, 0.07f, crack);
                    var col = baseCol * (0.78f + 0.35f * s);
                    col = Color.Lerp(col, col * 0.45f, crack * 0.85f);
                    col.a = 1f;
                    aPx[x + y * n] = col;
                    h[x + y * n] = s * 0.7f - crack * 0.5f;
                }
            albedo.SetPixels(aPx); albedo.Apply(true, false);
            var bPx = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float hl = h[(x + n - 1) % n + y * n], hr = h[(x + 1) % n + y * n];
                    float hd = h[x + ((y + n - 1) % n) * n], hu = h[x + ((y + 1) % n) * n];
                    var nrm = new Vector3(hl - hr, 1.6f, hd - hu).normalized;
                    bPx[x + y * n] = new Color(nrm.x * 0.5f + 0.5f, nrm.y * 0.5f + 0.5f, nrm.z * 0.5f + 0.5f, 1f);
                }
            bump.SetPixels(bPx); bump.Apply(true, false);
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", albedo);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_BumpMap")) { mat.SetTexture("_BumpMap", bump); mat.EnableKeyword("_NORMALMAP"); }
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
            return mat;
        }

        bool TryPlaceShelf(Ctx c, float x, float z)
        {
            var p = c.p;
            var size = p.ShelfScale;
            float sz = Mathf.Lerp(size.x, size.y, Mathf.Pow((float)c.rng.NextDouble(), 0.85f));
            float rad = sz * 0.52f;
            if (!Clear(c, x, z, rad, p.spacing * 1.2f)) return false;
            if (!Normal(c, x, z, out var nrm)) return false;
            if (Vector3.Angle(nrm, Vector3.up) > p.shelfMaxSlope) return false;
            float y = c.terrain.SampleHeight(new Vector3(x, 0f, z)) + c.tp.y;
            if (Blocked(new Vector3(x, y + p.ShelfThickness * 0.5f, z), rad, c.terrain)) return false;
            int kind = c.rng.Next(_meshes.shelvesHigh.Length);
            float yaw = (float)c.rng.NextDouble() * 360f;
            var rot = Quaternion.FromToRotation(Vector3.up, Vector3.Slerp(Vector3.up, nrm, 0.55f)) * Quaternion.Euler(0f, yaw, 0f);
            float sink = p.ShelfSink * p.ShelfThickness;
            var go = MakeLod("IceShelf", _meshes.shelvesHigh[kind], _meshes.shelvesLow[kind], _shelfMat, p.tint, p.shelfCullScreen, c.root);
            go.transform.SetPositionAndRotation(new Vector3(x, y - sink, z), rot);
            go.transform.localScale = Vector3.one * sz;
            var col = go.AddComponent<MeshCollider>();
            col.sharedMesh = _meshes.shelvesHigh[kind];
            col.convex = false;
            c.placed.Add(new Vector4(x, z, rad));
            return true;
        }

        bool TryPlaceChunk(Ctx c, float x, float z, float maxSlope, float spacingScale, float scaleMul)
        {
            var p = c.p;
            var size = p.FormationScale;
            float sz = Mathf.Lerp(size.x, size.y, Mathf.Pow((float)c.rng.NextDouble(), 1.25f)) * scaleMul;
            float rad = sz * 0.55f;
            if (!Clear(c, x, z, rad, p.spacing * spacingScale * Mathf.Clamp(sz / 3f, 0.2f, 1.2f))) return false;
            if (!Normal(c, x, z, out var nrm)) return false;
            if (Vector3.Angle(nrm, Vector3.up) > maxSlope) return false;
            float y = c.terrain.SampleHeight(new Vector3(x, 0f, z)) + c.tp.y;
            if (Blocked(new Vector3(x, y + sz * 0.4f, z), rad, c.terrain)) return false;
            int kind = c.rng.Next(_meshes.chunksHigh.Length);
            var rng = c.rng;
            var rot = Quaternion.FromToRotation(Vector3.up, Vector3.Slerp(Vector3.up, nrm, 0.8f))
                      * Quaternion.Euler((float)rng.NextDouble() * 14f - 7f, (float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 14f - 7f);
            float sink = 0.12f + (float)rng.NextDouble() * 0.14f;
            var go = MakeLod("IceChunk", _meshes.chunksHigh[kind], _meshes.chunksLow[kind], _formationMat, p.tint, p.formationCullScreen, c.root);
            go.transform.SetPositionAndRotation(new Vector3(x, y - sz * sink, z), rot);
            float jitter = 0.88f + (float)rng.NextDouble() * 0.28f;
            go.transform.localScale = new Vector3(sz * jitter, sz * (0.7f + (float)rng.NextDouble() * 0.45f), sz * (0.88f + (float)rng.NextDouble() * 0.28f));
            var col = go.AddComponent<MeshCollider>();
            col.sharedMesh = _meshes.chunksHigh[kind];
            col.convex = true;
            c.placed.Add(new Vector4(x, z, rad));
            return true;
        }

        static GameObject MakeLod(string name, Mesh high, Mesh low, Material mat, Color tint, float cull, Transform parent)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var hi = new GameObject("High"); hi.transform.SetParent(go.transform, false);
            var lo = new GameObject("Low"); lo.transform.SetParent(go.transform, false);
            var mfH = hi.AddComponent<MeshFilter>(); mfH.sharedMesh = high;
            var mfL = lo.AddComponent<MeshFilter>(); mfL.sharedMesh = low;
            var mrH = hi.AddComponent<MeshRenderer>();
            var mrL = lo.AddComponent<MeshRenderer>();
            mrH.sharedMaterial = mat; mrL.sharedMaterial = mat;
            mrH.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            mrL.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            if (tint != Color.white && mat != null && mat.HasProperty("_BaseColor"))
            {
                var block = new MaterialPropertyBlock();
                var baseCol = mat.HasProperty("_BaseColor") ? mat.GetColor("_BaseColor") : Color.white;
                block.SetColor("_BaseColor", baseCol * tint);
                mrH.SetPropertyBlock(block);
                mrL.SetPropertyBlock(block);
            }
            var lod = go.AddComponent<LODGroup>();
            float mid = Mathf.Max(cull * 3f, 0.03f);
            lod.SetLODs(new[] { new LOD(mid, new Renderer[] { mrH }), new LOD(cull, new Renderer[] { mrL }) });
            lod.RecalculateBounds();
            return go;
        }

        static bool Normal(Ctx c, float x, float z, out Vector3 nrm)
        {
            float u = (x - c.tp.x) / c.size.x, v = (z - c.tp.z) / c.size.z;
            nrm = Vector3.up;
            if (u < 0.01f || v < 0.01f || u > 0.99f || v > 0.99f) return false;
            nrm = c.td.GetInterpolatedNormal(u, v);
            return true;
        }

        static bool Clear(Ctx c, float x, float z, float rad, float spacing)
        {
            foreach (var d in c.discs) { float dx = d.x - x, dz = d.y - z, r = d.z + rad; if (dx * dx + dz * dz < r * r) return false; }
            var q = new Vector2(x, z);
            foreach (var (a, b) in c.paths) if (DistToSegment(q, a, b) < c.p.pathHalfWidth + rad) return false;
            foreach (var o in c.placed) { float dx = o.x - x, dz = o.y - z, r = o.z + rad + spacing * 0.5f; if (dx * dx + dz * dz < r * r) return false; }
            return true;
        }

        static float DistToSegment(Vector2 q, Vector2 a, Vector2 b)
        {
            var ab = b - a; float len = ab.sqrMagnitude;
            float t = len < 1e-4f ? 0f : Mathf.Clamp01(Vector2.Dot(q - a, ab) / len);
            return Vector2.Distance(q, a + ab * t);
        }

        static float Gauss(System.Random r) =>
            (float)(System.Math.Sqrt(-2.0 * System.Math.Log(1.0 - r.NextDouble())) * System.Math.Cos(2.0 * System.Math.PI * r.NextDouble())) * 0.6f;

        static readonly Collider[] _hits = new Collider[16];
        static bool Blocked(Vector3 c, float r, Terrain terrain)
        {
            int n = Physics.OverlapSphereNonAlloc(c, r + 0.5f, _hits, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var h = _hits[i];
                if (h == null || h is TerrainCollider) continue;
                if (h.GetComponentInParent<Terrain>() == terrain) continue;
                if (h.transform.root.name == RootName) continue;
                if (h.transform.root.name == RockScatterDirector.RootName) continue;
                return true;
            }
            return false;
        }
    }
}
