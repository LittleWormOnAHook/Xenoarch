using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.Galaxy;
using SpaceGraphicsToolkit;
using SpaceGraphicsToolkit.Landscape;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace DMI.Xenoarch.Integrations.PlanetForge
{
    /// <summary>
    /// Builds a Tony's Moon close-up sphere with Planet Forge / SGT Landscape at runtime. Does not modify
    /// Assets/Plugins/CW. No ocean, clouds, or sky are added (the moon is airless).
    /// </summary>
    public static class TonysMoonPlanetForgeBinder
    {
        const string PrefabPath = "Assets/Plugins/CW/Planet Forge/Prefabs/PlanetForge.prefab";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Bind()
        {
            TonysMoonPlanetForgeHook.LastError = null;
            TonysMoonPlanetForgeHook.Create = Create;
            TonysMoonPlanetForgeHook.LoadMoonAlbedo = LoadMoonAlbedoTexture;
            TonysMoonPlanetForgeHook.LoadProtoAlbedo = () => ProtoTexture(false);
            TonysMoonPlanetForgeHook.LoadProtoHeight = () => ProtoTexture(true);
            TonysMoonPlanetForgeHook.ApplyMoonAlbedo = ApplyMoonTextures;
            TonysMoonPlanetForgeHook.PrewarmAssets = PrewarmStep;
        }

        // ---------------------------------------------------------------- Stage 1C: cached, progressive close-up assets
        //
        // Create() used to build every CPU-side asset of the close-up in the frame the ship crossed the swap shell (or the
        // arrival gate pre-warmed it): decode six 2048² PNG/JPG sources + GetPixels32 copies (~100+ MB managed), the
        // 1024² relief noise, the readable height map. PrewarmStep() builds ONE of those per call, long before arrival
        // (TonysMoonApproach steps it in space flight), and the results are kept for the session and written to a
        // disk cache (Library/XenoarchCache in the Editor), so later sessions only read raw bytes. Same pixels as
        // before (deterministic), so the collider, landing and POI heights are unchanged. Nothing lowers resolution.

        static int _prewarmStep;
        static Texture2D _heightCached;
        static bool _heightCachedOwned;

        /// <summary>Build the next missing close-up asset (one per call). Returns true once everything is warm.</summary>
        public static bool PrewarmStep()
        {
            if (TonysMoonApproach.ActiveBodyId == ProtoB2130.BodyId)
            {
                ProtoTexture(true);
                return true;
            }
            double started = Time.realtimeSinceStartupAsDouble;
            string asset = null;
            try
            {
                switch (_prewarmStep)
                {
                    case 0: asset = "crater relief"; TileableRelief(); break;
                    case 1: asset = "fine crater relief"; TileableReliefB(); break;
                    case 2: asset = "regolith textures"; EnsureGroundLayer(rock: false); break;
                    case 3: asset = "rock textures"; EnsureGroundLayer(rock: true); break;
                    case 4: asset = "height map"; CachedHeight(out _); break;
                    case 5: asset = "orbital albedo"; LoadMoonAlbedoTexture(); break;
                    default: return true;
                }
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Xenoarch] Tony's Moon prewarm step " + _prewarmStep + " failed (Create will retry): " + e.Message);
            }
            double elapsedMs = (Time.realtimeSinceStartupAsDouble - started) * 1000.0;
            if (elapsedMs >= 50.0) Debug.Log($"[Xenoarch] Ceti asset prewarm: {asset} took {elapsedMs:0} ms.");
            _prewarmStep++;
            return _prewarmStep > 5;
        }

        /// <summary>Readable, pole-corrected height map, built once per session and shared by every close-up.</summary>
        static Texture2D CachedHeight(out bool owned)
        {
            if (_heightCached != null) { owned = _heightCachedOwned; return _heightCached; }
            Texture2D height = LoadExampleHeightmap();
            owned = false;
            if (height == null)
            {
                height = MakeProceduralHeight();
                owned = true;
            }
            height = EnsureReadableHeight(height, ref owned);
            if (height != null && !PlanetHeightPoleFix.IsCorrected(height))
            {
                height = PlanetHeightPoleFix.Apply(height);
                owned = true;
            }
            if (height != null && owned) height.hideFlags = HideFlags.HideAndDontSave;
            _heightCached = height;
            _heightCachedOwned = owned;
            return height;
        }

        static string CacheDir()
        {
#if UNITY_EDITOR
            return System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Library", "XenoarchCache"));
#else
            return System.IO.Path.Combine(Application.temporaryCachePath, "XenoarchCache");
#endif
        }

        static byte[] CacheRead(string file, int minBytes)
        {
            try
            {
                var path = System.IO.Path.Combine(CacheDir(), file);
                if (!System.IO.File.Exists(path)) return null;
                var b = System.IO.File.ReadAllBytes(path);
                return b.Length >= minBytes ? b : null;
            }
            catch (System.Exception) { return null; }
        }

        static void CacheWrite(string file, byte[] bytes)
        {
            try
            {
                var dir = CacheDir();
                System.IO.Directory.CreateDirectory(dir);
                var path = System.IO.Path.Combine(dir, file);
                var tmp = path + ".tmp";
                System.IO.File.WriteAllBytes(tmp, bytes);
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                System.IO.File.Move(tmp, path);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Xenoarch] Tony's Moon asset cache write skipped: " + e.Message);
            }
        }

        static GameObject Create(Transform parent, float radius)
        {
            TonysMoonPlanetForgeHook.LastError = null;
            try
            {
                bool proto = TonysMoonApproach.ActiveBodyId == ProtoB2130.BodyId;
                if (radius < 100f)
                {
                    TonysMoonPlanetForgeHook.LastError = "radius too small";
                    return null;
                }

                int layer = parent != null ? parent.gameObject.layer : 0;
                var root = new GameObject("Tony's Moon Close-Up (Planet Forge)");
                root.layer = layer;
                if (parent != null) root.transform.SetParent(parent, false);
                root.transform.localPosition = Vector3.zero;
                root.transform.localRotation = Quaternion.identity;
                root.transform.localScale = Vector3.one;
                if (proto)
                {
                    ProtoCloudShell.AttachWater(root.transform, radius + ProtoB2130.Settings.maxReliefMeters * 0.05f);
                    ProtoCloudShell.Attach(root.transform, radius);
                }

                var landscape = SgtSphereLandscape.Create(layer, root.transform);
                landscape.Radius = radius;
                // Visual-only quadtree: ~12 m finest triangles (depth 19 at 60 km, ~1.5 m vertex spacing at the
                // observer). Physics never comes from SGT: see PlanetaryLocalCollider below.
                landscape.MinimumTriangleSize = MinimumTriangleSizeFor(radius);
                landscape.Detail = LodDetail;
                landscape.InitDetail = LodInitDetail;
                landscape.LodBudget = LodBudgetSeconds;
                landscape.LodSteps = LodStepsPerUpdate;
                // No whole-planet PhysX: SgtLandscapeCollider only enables chunks at its max depth, so ground under a
                // fresh airlock exit could be missing (fall-through) while every refined chunk cooked a MeshCollider.
                var sgtCol = landscape.GetComponent<SgtLandscapeCollider>();
                if (sgtCol != null)
                {
                    sgtCol.enabled = false;
                    Object.Destroy(sgtCol);
                }
                var mat = ResolveLandscapeMaterial();
                if (mat == null)
                {
                    Object.Destroy(root);
                    TonysMoonPlanetForgeHook.LastError = "SGT Landscape material/shader missing";
                    return null;
                }
                landscape.Material = mat;
                var albedo = proto ? ProtoTexture(false) : LoadMoonAlbedoTexture();
                if (albedo != null) landscape.AlbedoTex = albedo;
                ApplyMoonTextures(mat, albedo);
                // Receives Sol shadows from the ship / player / rover. Casting would draw the whole 60 km quadtree into
                // the shadow map; localized terrain self-shadowing is a later step.
                landscape.CastShadows = false;
                landscape.ReceiveShadows = true;
                landscape.CompressBounds = false;
                root.AddComponent<OwnedMaterial>().material = mat;
                HookSpaceCameraObserver(landscape);
                // Stage 1C: shared per session (built ahead of arrival by PrewarmStep); not destroyed with the close-up.
                Texture2D height = proto ? ProtoTexture(true) : CachedHeight(out _);
                landscape.HeightTex = height;
                landscape.HeightMidpoint = 0.5f;
                // Macro relief only ~200 m on a 60 km moon (~0.3% of radius): a clean sphere from orbit.
                landscape.HeightRange = proto ? ProtoB2130.Settings.maxReliefMeters : MacroReliefFor(radius);

                // Near-field hills and small craters. They are high-frequency, so the distance quadtree cannot resolve
                // them from orbit (smooth silhouette) and they appear as LOD refines on approach / on foot. All of this
                // is CPU displacement, so GetLocalPoint, the collider and the mesh stay identical.
                var relief = proto ? null : TileableRelief();
                // ZEN-193: the bump layer uses its OWN crater map (other seed, transposed) and a non-harmonic tile size, so the two layers never repeat on a shared grid.
                var reliefB = proto ? null : TileableReliefB();
                var biome = SgtLandscapeBiome.Create(layer, landscape.transform);
                // Colour comes from landscape.AlbedoTex (Moon_Albedo_8k). Biome Color/gradient would hide it.
                biome.Color = false;
                // Add on top of the macro HeightTex (CW defaults Replace = true, which would wipe the macro relief).
                biome.Replace = false;
                if (relief != null && reliefB != null)
                {
                    biome.Layers.Add(new SgtLandscapeBiome.SgtLandscapeBiomeLayer
                    {
                        Enabled = true,
                        Displace = true,
                        HeightTexture = relief,
                        HeightMidpoint = 0.5f,
                        HeightRange = HillReliefM,
                        GlobalSize = HillTileM,
                        LocalTiling = new Vector2(1f, 1f),
                        Strata = 1f
                    });
                    biome.Layers.Add(new SgtLandscapeBiome.SgtLandscapeBiomeLayer
                    {
                        Enabled = true,
                        Displace = true,
                        HeightTexture = reliefB,
                        HeightMidpoint = 0.5f,
                        HeightRange = BumpReliefM,
                        GlobalSize = BumpTileM,
                        LocalTiling = new Vector2(1f, 1f),
                        Strata = 1f
                    });
                }
                AddGroundTextures(layer, landscape);

                // One authoritative height function for visuals, collision, landing and POIs.
                var heights = landscape.gameObject.AddComponent<SgtPlanetHeightSource>();
                heights.landscape = landscape;
                heights.bodyId = TonysMoonApproach.ActiveBodyId;
                heights.extraReliefMeters = proto ? 0f : (HillReliefM + BumpReliefM) * 0.5f;
                var local = landscape.gameObject.AddComponent<PlanetaryLocalCollider>();
                var cs = SpaceFlightSettings.Active != null ? SpaceFlightSettings.Active.planetaryCollision : null;
                local.Init(heights, cs ?? new PlanetaryCollisionSettings());
                TonysMoonPlanetForgeHook.LocalCollider = local;

                var query = root.AddComponent<SurfaceRadiusQuery>();
                query.landscape = landscape;
                query.heights = heights;
                TonysMoonPlanetForgeHook.SampleSurfaceRadius = query.Sample;
                TonysMoonPlanetForgeHook.PrepareSurfaceQuery = query.Prepare;
                TonysMoonPlanetForgeHook.CloseUpBuiltChunks = query.BuiltChunks;
                // t783: crisp close-up regolith / rock detail that fades out with distance (Unity-Terrain style).
                var detail = root.AddComponent<CloseUpDetail>();
                detail.landscape = landscape;
                detail.material = mat;
                var padHolder = root.AddComponent<LandingPad>();
                padHolder.landscape = landscape;
                padHolder.heights = heights;
                padHolder.local = local;
                TonysMoonPlanetForgeHook.EnsureLandingPad = padHolder.Ensure;
                TonysMoonPlanetForgeHook.CloseUpRoot = root;
                if (root.GetComponent<DisableGpuDrivenRendering>() == null)
                    root.AddComponent<DisableGpuDrivenRendering>();

                landscape.MarkForRebuild();
                return root;
            }
            catch (System.Exception e)
            {
                TonysMoonPlanetForgeHook.LastError = e.Message;
                return null;
            }
        }

        // Equirectangular textures sample one direction-based noise function: no longitude seam and stable poles.
        // Both maps share the same samples; collision queries use SGT's exact displaced height data.
        static Texture2D _protoHeight, _protoAlbedo;
        static Texture2D ProtoTexture(bool height)
        {
            if (_protoHeight != null && _protoAlbedo != null) return height ? _protoHeight : _protoAlbedo;
            const int w = 512, h = 256;
            _protoHeight = new Texture2D(w, h, TextureFormat.R8, false, true) { name = "Proto B2130 height", wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
            _protoAlbedo = new Texture2D(w, h, TextureFormat.RGBA32, false) { name = "Proto B2130 colour", wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
            var heights = new Color[w * h]; var colors = new Color[w * h];
            float seed = ProtoB2130.Settings.seed * 0.013f;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float lat = (y / (float)(h - 1) - 0.5f) * Mathf.PI;
                float lon = x / (float)(w - 1) * Mathf.PI * 2f;
                float a = Mathf.Cos(lat) * Mathf.Cos(lon), b = Mathf.Sin(lat), c = Mathf.Cos(lat) * Mathf.Sin(lon);
                float n = (Mathf.PerlinNoise(seed + a * 2.4f, seed + b * 2.4f) + Mathf.PerlinNoise(seed + b * 2.4f, seed + c * 2.4f) + Mathf.PerlinNoise(seed + c * 2.4f, seed + a * 2.4f)) / 3f;
                float detail = Mathf.PerlinNoise(seed + a * 9f + b * 3f, seed + c * 9f);
                float v = Mathf.Clamp01(n * 0.82f + detail * 0.18f);
                heights[x + y * w] = new Color(v, v, v, 1f);
                float pole = Mathf.Abs(b);
                float arid = Mathf.PerlinNoise(seed + a * 4.1f + c, seed + b * 4.1f);
                Color land = Color.Lerp(new Color(0.10f, 0.27f, 0.10f), new Color(0.39f, 0.48f, 0.22f), detail);
                land = Color.Lerp(land, new Color(0.57f, 0.46f, 0.25f), Mathf.SmoothStep(0.58f, 0.76f, arid) * (1f - pole));
                land = Color.Lerp(land, new Color(0.42f, 0.40f, 0.35f), Mathf.SmoothStep(0.62f, 0.74f, v));
                land = Color.Lerp(land, new Color(0.86f, 0.9f, 0.9f), Mathf.SmoothStep(0.78f, 0.88f, pole));
                colors[x + y * w] = v < 0.55f ? Color.Lerp(new Color(0.025f, 0.10f, 0.22f), new Color(0.04f, 0.28f, 0.37f), Mathf.InverseLerp(0.35f, 0.55f, v)) : land;
            }
            _protoHeight.SetPixels(heights); _protoHeight.Apply(false, false);
            _protoAlbedo.SetPixels(colors); _protoAlbedo.Apply(false, false);
            return height ? _protoHeight : _protoAlbedo;
        }

        const string LandscapeMatPath = "Assets/Plugins/CW/SpaceGraphicsToolkit/Features/Landscape/Required/Shaders/SGT_Landscape_Sphere.mat";
        const string MoonAlbedoPath = "Assets/_Project/Art/Space/Sol/Moon_Albedo_8k.jpg";

        // ---------------------------------------------------------------- terrain tuning (t726–t737)

        /// <summary>Finest SGT triangle (m) on the 60 km reference moon, clamped 11–13 m (depth 19; ≈1.5 m vertex
        /// spacing with SGT's 8×8 tessellation). Visual only; collision is the rolling Burst patch (1 m cells).
        /// t863u: at 18 m (2.25 m vertex spacing) the rendered mesh itself cut the corners of the 6 m bump layer's small
        /// crater rims, so it disagreed with ANY collider by up to ~1 m there (p99 0.17 m); 1.5 m visual + 1 m collider
        /// halves that (p99 ~0.07 m, max ~0.55 m). Only the camera's nearest LOD ring gets the extra depth level.</summary>
        const float FinestTriangleM = 12f;
        /// <summary>Quadtree detail (CW default 5).</summary>
        const float LodDetail = 5f;
        /// <summary>Detail used on the first build after a swap/rebuild (CW default 0 = coarsest).</summary>
        const float LodInitDetail = 1f;
        /// <summary>Seconds per frame SGT may spend on LOD (CW default 0.001 s).</summary>
        const float LodBudgetSeconds = 0.002f;
        /// <summary>LOD chunks per update (CW default 30).</summary>
        const int LodStepsPerUpdate = 28;
        /// <summary>Macro relief on the reference 60 km moon (m), clamped 160–240 m.</summary>
        const float MacroReliefAt60Km = 200f;
        /// <summary>Near-field hills / small craters: tile size and range (m).</summary>
        const float HillTileM = 3100f, HillReliefM = 50f;
        /// <summary>Fine bumps: tile size and range (m).</summary>
        const float BumpTileM = 337f, BumpReliefM = 6f;
        /// <summary>Close-up ground detail (Moon_Regolith / Moon_Rock): tile size (m) and runtime texture size.</summary>
        const float RegolithTileM = 6f, RockTileM = 9f;
        const int GroundTexSize = 1024;
        /// <summary>Constant biome mask byte. With SGT's texture blend ((mask + 0.3)^3 after its sharpness curve) 119 ≈ 40%
        /// regolith detail over Moon_Albedo_8k, so the macro map still reads from orbit and the detail reads up close.</summary>
        const byte GroundMaskByte = 119;
        /// <summary>Rock on slopes steeper than this (deg).</summary>
        const float RockMinSlopeDeg = 24f, RockSlopeFalloffDeg = 10f;

        static float MinimumTriangleSizeFor(float radius) => Mathf.Clamp(radius * (FinestTriangleM / 60000f), 11f, 13f);

        static float MacroReliefFor(float radius) => Mathf.Clamp(radius * (MacroReliefAt60Km / 60000f), 160f, 240f);

        static Texture2D _relief, _reliefB;
        static Texture2D _groundMask;
        static Texture2D _regAlbedo, _regNormal, _rockAlbedo, _rockNormal;
        /// <summary>Mean albedo luminance of the packed detail textures (the shader modulates the macro map by detail/mean).</summary>
        static float _regMean = 0.3f, _rockMean = 0.3f;
        static bool _groundFailed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetGroundStatics() { _groundFailed = false; _rockTried = false; _prewarmStep = 0; }

        /// <summary>Tileable R8 relief (value-noise hills + crater bowls), readable so SGT's CPU jobs can sample it.</summary>
        static Texture2D TileableRelief() => ReliefMap(ref _relief, 77001, "tonysmoon_relief_v2_77001_1024.r8", 36, 0.012f, 0.07f, false);

        /// <summary>Second, independent crater map (seed 91357, 44 craters, slightly smaller bowls, transposed) for the bump layer.</summary>
        static Texture2D TileableReliefB() => ReliefMap(ref _reliefB, 91357, "tonysmoon_relief_v2b_91357_1024.r8", 44, 0.010f, 0.055f, true);

        static Texture2D ReliefMap(ref Texture2D cache, int seed, string cacheFile, int craters, float rMin, float rMax, bool transpose)
        {
            if (cache != null) return cache;
            const int size = 1024;
            // Deterministic (seed 77001): bump the version if the generator below changes.
            // cacheFile v2 (ZEN-193): old single-map v1 cache is ignored.
            var cached = CacheRead(cacheFile, size * size);
            if (cached != null && cached.Length == size * size)
            {
                cache = MakeRelief(size, cached);
                return cache;
            }
            var h = new float[size * size];
            var rng = new System.Random(seed);
            int[] periods = { 4, 8, 16, 32, 64 };
            float amp = 0.5f;
            for (int o = 0; o < periods.Length; o++)
            {
                int P = periods[o];
                var lattice = new float[P * P];
                for (int i = 0; i < lattice.Length; i++) lattice[i] = (float)rng.NextDouble() * 2f - 1f;
                float cell = (float)size / P;
                for (int y = 0; y < size; y++)
                {
                    float fy = y / cell;
                    int y0 = (int)fy;
                    float ty = fy - y0; ty = ty * ty * ty * (ty * (ty * 6f - 15f) + 10f);
                    int ya = (y0 % P) * P, yb = ((y0 + 1) % P) * P;
                    for (int x = 0; x < size; x++)
                    {
                        float fx = x / cell;
                        int x0 = (int)fx;
                        float tx = fx - x0; tx = tx * tx * tx * (tx * (tx * 6f - 15f) + 10f);
                        int xa = x0 % P, xb = (x0 + 1) % P;
                        float a = Mathf.Lerp(lattice[ya + xa], lattice[ya + xb], tx);
                        float b = Mathf.Lerp(lattice[yb + xa], lattice[yb + xb], tx);
                        h[y * size + x] += Mathf.Lerp(a, b, ty) * amp;
                    }
                }
                amp *= 0.5f;
            }
            // Crater bowls with raised rims (wrapped distances so the tile stays seamless).
            for (int c = 0; c < craters; c++)
            {
                float cx = (float)rng.NextDouble() * size, cy = (float)rng.NextDouble() * size;
                float r = Mathf.Lerp(rMin, rMax, (float)(rng.NextDouble() * rng.NextDouble())) * size;
                float depth = Mathf.Lerp(0.35f, 0.8f, (float)rng.NextDouble());
                int ext = Mathf.CeilToInt(r * 1.6f);
                for (int dy = -ext; dy <= ext; dy++)
                {
                    int y = ((int)cy + dy) % size; if (y < 0) y += size;
                    for (int dx = -ext; dx <= ext; dx++)
                    {
                        float d = Mathf.Sqrt(dx * dx + dy * dy) / r;
                        if (d > 1.6f) continue;
                        int x = ((int)cx + dx) % size; if (x < 0) x += size;
                        float bowl = d < 1f ? (d * d - 1f) * depth : 0f;
                        float rim = Mathf.Exp(-(d - 1f) * (d - 1f) * 18f) * depth * 0.35f;
                        h[y * size + x] += bowl + rim;
                    }
                }
            }
            float min = float.MaxValue, max = float.MinValue;
            for (int i = 0; i < h.Length; i++) { if (h[i] < min) min = h[i]; if (h[i] > max) max = h[i]; }
            float inv = max > min ? 1f / (max - min) : 1f;
            var px = new byte[h.Length];
            for (int i = 0; i < h.Length; i++) px[i] = (byte)Mathf.Clamp(Mathf.RoundToInt((h[i] - min) * inv * 255f), 0, 255);
            if (transpose) { var tp = new byte[px.Length]; for (int yy = 0; yy < size; yy++) for (int xx = 0; xx < size; xx++) tp[yy * size + xx] = px[xx * size + yy]; px = tp; }
            CacheWrite(cacheFile, px);
            cache = MakeRelief(size, px);
            return cache;
        }

        static Texture2D MakeRelief(int size, byte[] px)
        {
            var t = new Texture2D(size, size, TextureFormat.R8, false, true);
            t.name = "Tony's Moon Relief (runtime)";
            t.wrapMode = TextureWrapMode.Repeat;
            t.filterMode = FilterMode.Bilinear;
            t.hideFlags = HideFlags.HideAndDontSave;
            t.SetPixelData(px, 0);
            t.Apply(false, false);
            return t;
        }

        static Texture2D GroundMask()
        {
            if (_groundMask != null) return _groundMask;
            const int size = 8;
            var t = new Texture2D(size, size, TextureFormat.R8, false, true);
            t.name = "Tony's Moon Ground Mask (runtime)";
            t.wrapMode = TextureWrapMode.Repeat;
            t.filterMode = FilterMode.Bilinear;
            t.hideFlags = HideFlags.HideAndDontSave;
            var px = new byte[size * size];
            for (int i = 0; i < px.Length; i++) px[i] = GroundMaskByte;
            t.SetPixelData(px, 0);
            t.Apply(false, false);
            _groundMask = t;
            return t;
        }

        /// <summary>Unity-Terrain-style close-up ground: Moon_Regolith everywhere, Moon_Rock on steep slopes, partially
        /// blended over Moon_Albedo_8k. Textures are packed for SGT (albedo.a = AO; normal = xy, smoothness, height).</summary>
        static void AddGroundTextures(int layer, SgtSphereLandscape landscape)
        {
            if (!EnsureGroundTextures()) return;
            var tb = SgtLandscapeBiome.Create(layer, landscape.transform);
            tb.name = "Ground Textures";
            tb.Color = false;
            tb.Replace = false;
            tb.Mask = GroundMask();
            tb.MaskSharpness = 1f;
            tb.TextureLayers.Add(new SgtLandscapeBiome.SgtLandscapeBiomeTexture
            {
                Enabled = true,
                AlbedoTexture = _regAlbedo,
                NormalTexture = _regNormal,
                GlobalSize = RegolithTileM,
                LocalTiling = new Vector2(1f, 1f),
                StrataWeight = 0f
            });
            if (_rockAlbedo != null && _rockNormal != null)
            {
                tb.TextureLayers.Add(new SgtLandscapeBiome.SgtLandscapeBiomeTexture
                {
                    Enabled = true,
                    AlbedoTexture = _rockAlbedo,
                    NormalTexture = _rockNormal,
                    GlobalSize = RockTileM,
                    LocalTiling = new Vector2(1f, 1f),
                    StrataWeight = 0f,
                    UseMinSlope = true,
                    MinSlope = RockMinSlopeDeg,
                    MinSlopeFalloff = RockSlopeFalloffDeg
                });
            }
        }

        static bool _rockTried;

        static bool EnsureGroundTextures()
        {
            if (!EnsureGroundLayer(rock: false)) return false;
            EnsureGroundLayer(rock: true);
            return true;
        }

        /// <summary>Build (or load from the disk cache) one packed ground layer. Regolith is required; rock is optional.</summary>
        static bool EnsureGroundLayer(bool rock)
        {
            if (!rock && _regAlbedo != null && _regNormal != null) return true;
            if (rock && (_rockTried || (_rockAlbedo != null && _rockNormal != null))) return _rockAlbedo != null;
            if (_groundFailed) return false;
#if UNITY_EDITOR
            try
            {
                if (rock)
                {
                    _rockTried = true;
                    return BuildGroundLayer("Moon_Rock", 255, out _rockAlbedo, out _rockNormal, out _rockMean);
                }
                if (!BuildGroundLayer("Moon_Regolith", 0, out _regAlbedo, out _regNormal, out _regMean)) { _groundFailed = true; return false; }
                return true;
            }
            catch (System.Exception e)
            {
                _groundFailed = true;
                Debug.LogWarning("[Xenoarch] Tony's Moon: ground detail textures skipped: " + e.Message);
                return false;
            }
#else
            _groundFailed = true;
            return false;
#endif
        }

#if UNITY_EDITOR
        static bool BuildGroundLayer(string name, byte heightByte, out Texture2D albedo, out Texture2D normal, out float meanLum)
        {
            albedo = null;
            normal = null;
            meanLum = 0.3f;
            string dir = "Assets/_Project/Art/Terrain/SolPBR/" + name + "/" + name;
            int size = GroundTexSize;
            int px = size * size;
            string cacheFile = GroundCacheFile(name, size, heightByte, dir + "_Albedo.jpg", dir + "_Normal.png", dir + "_Mask.png");
            const int Magic = 0x58414731; // "XAG1"
            var cached = cacheFile != null ? CacheRead(cacheFile, 12 + px * 8) : null;
            if (cached != null && cached.Length == 12 + px * 8 && System.BitConverter.ToInt32(cached, 0) == Magic && System.BitConverter.ToInt32(cached, 4) == size)
            {
                meanLum = System.BitConverter.ToSingle(cached, 8);
                using (var ca = new NativeArray<byte>(px * 4, Allocator.Persistent, NativeArrayOptions.UninitializedMemory))
                using (var cn = new NativeArray<byte>(px * 4, Allocator.Persistent, NativeArrayOptions.UninitializedMemory))
                {
                    NativeArray<byte>.Copy(cached, 12, ca, 0, px * 4);
                    NativeArray<byte>.Copy(cached, 12 + px * 4, cn, 0, px * 4);
                    albedo = MakePacked(name + " Albedo (SGT runtime)", size, ca.Reinterpret<Color32>(1), false);
                    normal = MakePacked(name + " Normal (SGT runtime)", size, cn.Reinterpret<Color32>(1), true);
                }
                return true;
            }

            var a = LoadRaw(dir + "_Albedo.jpg");
            var n = LoadRaw(dir + "_Normal.png");
            var m = LoadRaw(dir + "_Mask.png");
            var ap = default(NativeArray<Color32>);
            var np = default(NativeArray<Color32>);
            var mp = default(NativeArray<Color32>);
            var outA = default(NativeArray<Color32>);
            var outN = default(NativeArray<Color32>);
            try
            {
                if (a == null || n == null) return false;
                // Burst downsample straight from the decoded pixel memory (no GetPixels32 copies of the 2048² sources).
                ap = Downsample(a, size);
                np = Downsample(n, size);
                bool hasMask = m != null;
                if (hasMask) mp = Downsample(m, size);
                outA = new NativeArray<Color32>(px, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                outN = new NativeArray<Color32>(px, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                // Terrain mask map: R metallic, G AO, B height, A smoothness. Dusty regolith stays rough.
                new PackGroundJob { A = ap, N = np, M = hasMask ? mp : ap, HasMask = hasMask, HeightByte = heightByte, OutA = outA, OutN = outN }
                    .Schedule(px, 4096).Complete();
                // Same luminance the shader computes (sRGB texture sampled as linear colour).
                double sum = 0.0;
                for (int i = 0; i < px; i += 7)
                {
                    var c = outA[i];
                    float r = Mathf.GammaToLinearSpace(c.r / 255f), g = Mathf.GammaToLinearSpace(c.g / 255f), b = Mathf.GammaToLinearSpace(c.b / 255f);
                    sum += 0.299f * r + 0.587f * g + 0.114f * b;
                }
                meanLum = Mathf.Max(0.02f, (float)(sum / ((px + 6) / 7)));
                albedo = MakePacked(name + " Albedo (SGT runtime)", size, outA, false);
                normal = MakePacked(name + " Normal (SGT runtime)", size, outN, true);
                if (cacheFile != null)
                {
                    var bytes = new byte[12 + px * 8];
                    System.BitConverter.GetBytes(Magic).CopyTo(bytes, 0);
                    System.BitConverter.GetBytes(size).CopyTo(bytes, 4);
                    System.BitConverter.GetBytes(meanLum).CopyTo(bytes, 8);
                    NativeArray<byte>.Copy(outA.Reinterpret<byte>(4), 0, bytes, 12, px * 4);
                    NativeArray<byte>.Copy(outN.Reinterpret<byte>(4), 0, bytes, 12 + px * 4, px * 4);
                    CacheWrite(cacheFile, bytes);
                }
                return true;
            }
            finally
            {
                if (ap.IsCreated) ap.Dispose();
                if (np.IsCreated) np.Dispose();
                if (mp.IsCreated) mp.Dispose();
                if (outA.IsCreated) outA.Dispose();
                if (outN.IsCreated) outN.Dispose();
                if (a != null) Object.Destroy(a);
                if (n != null) Object.Destroy(n);
                if (m != null) Object.Destroy(m);
            }
        }

        /// <summary>Cache file name keyed on the source files' size + timestamp (a re-exported texture rebuilds the cache).</summary>
        static string GroundCacheFile(string name, int size, byte heightByte, params string[] assetPaths)
        {
            try
            {
                long key = 1469598103934665603L;
                foreach (var ap in assetPaths)
                {
                    var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", ap));
                    var fi = new System.IO.FileInfo(full);
                    long v = fi.Exists ? fi.Length ^ fi.LastWriteTimeUtc.Ticks : 0L;
                    key = (key ^ v) * 1099511628211L;
                }
                return $"tonysmoon_ground_v1_{name}_{size}_{heightByte}_{key:x16}.bin";
            }
            catch (System.Exception) { return null; }
        }

        [BurstCompile]
        struct DownsampleJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<byte> Src;
            public int W, H, Bpp, OR, OG, OB, OA, Size, Fx, Fy;
            [WriteOnly] public NativeArray<Color32> Dst;

            public void Execute(int i)
            {
                int y = i / Size, x = i - y * Size;
                int sy0 = math.min(H - Fy, y * H / Size);
                int sx0 = math.min(W - Fx, x * W / Size);
                int r = 0, g = 0, b = 0, al = 0;
                for (int j = 0; j < Fy; j++)
                {
                    int row = (sy0 + j) * W;
                    for (int k = 0; k < Fx; k++)
                    {
                        int p = (row + sx0 + k) * Bpp;
                        r += Src[p + OR]; g += Src[p + OG]; b += Src[p + OB];
                        al += OA >= 0 ? Src[p + OA] : 255;
                    }
                }
                int nn = Fx * Fy;
                Dst[i] = new Color32((byte)(r / nn), (byte)(g / nn), (byte)(b / nn), (byte)(al / nn));
            }
        }

        [BurstCompile]
        struct PackGroundJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<Color32> A, N, M;
            public bool HasMask;
            public byte HeightByte;
            [WriteOnly] public NativeArray<Color32> OutA, OutN;

            public void Execute(int i)
            {
                var ap = A[i];
                var np = N[i];
                byte ao = HasMask ? M[i].g : (byte)255;
                byte smooth = HasMask ? (byte)(M[i].a * 0.5f) : (byte)30;
                OutA[i] = new Color32(ap.r, ap.g, ap.b, ao);
                OutN[i] = new Color32(np.r, np.g, smooth, HeightByte);
            }
        }

        static Texture2D LoadRaw(string assetPath)
        {
            var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", assetPath));
            if (!System.IO.File.Exists(full)) return null;
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            t.hideFlags = HideFlags.HideAndDontSave;
            if (!t.LoadImage(System.IO.File.ReadAllBytes(full), false))
            {
                Object.Destroy(t);
                return null;
            }
            return t;
        }

        /// <summary>Box-downsample a decoded source to size² (same arithmetic as the old GetPixels32 loop). Caller disposes.</summary>
        static NativeArray<Color32> Downsample(Texture2D src, int size)
        {
            int w = src.width, h = src.height;
            int bpp, oR, oG, oB, oA;
            switch (src.format)
            {
                case TextureFormat.RGBA32: bpp = 4; oR = 0; oG = 1; oB = 2; oA = 3; break;
                case TextureFormat.ARGB32: bpp = 4; oR = 1; oG = 2; oB = 3; oA = 0; break;
                case TextureFormat.BGRA32: bpp = 4; oR = 2; oG = 1; oB = 0; oA = 3; break;
                case TextureFormat.RGB24: bpp = 3; oR = 0; oG = 1; oB = 2; oA = -1; break;
                default: bpp = 0; oR = oG = oB = oA = 0; break;
            }
            var dst = new NativeArray<Color32>(size * size, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            int fx = Mathf.Max(1, w / size), fy = Mathf.Max(1, h / size);
            if (bpp > 0)
            {
                var raw = src.GetPixelData<byte>(0);
                new DownsampleJob { Src = raw, W = w, H = h, Bpp = bpp, OR = oR, OG = oG, OB = oB, OA = oA, Size = size, Fx = fx, Fy = fy, Dst = dst }
                    .Schedule(size * size, 1024).Complete();
                return dst;
            }
            // Unusual decode format: fall back to Unity's conversion.
            using (var conv = new NativeArray<Color32>(src.GetPixels32(), Allocator.TempJob))
            {
                new DownsampleJob { Src = conv.Reinterpret<byte>(4), W = w, H = h, Bpp = 4, OR = 0, OG = 1, OB = 2, OA = 3, Size = size, Fx = fx, Fy = fy, Dst = dst }
                    .Schedule(size * size, 1024).Complete();
            }
            return dst;
        }

        static Texture2D MakePacked(string name, int size, NativeArray<Color32> px, bool linear)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, true, linear);
            t.name = name;
            t.wrapMode = TextureWrapMode.Repeat;
            t.filterMode = FilterMode.Trilinear;
            t.anisoLevel = 4;
            t.hideFlags = HideFlags.HideAndDontSave;
            t.SetPixelData(px, 0);
            t.Apply(true, true);
            return t;
        }
#endif

        static Texture2D LoadMoonAlbedoTexture()
        {
#if UNITY_EDITOR
            var albedo = AssetDatabase.LoadAssetAtPath<Texture2D>(MoonAlbedoPath);
            if (albedo != null) return albedo;
#endif
            // Editor Play Mode usually already has the asset loaded; find it by name if the path load is unavailable.
            var loaded = Resources.FindObjectsOfTypeAll<Texture2D>();
            for (int i = 0; i < loaded.Length; i++)
            {
                var t = loaded[i];
                if (t != null && t.name == "Moon_Albedo_8k") return t;
            }
            return null;
        }

        static void ApplyMoonTextures(Material mat) => ApplyMoonTextures(mat, LoadMoonAlbedoTexture());

        static void ApplyMoonTextures(Material mat, Texture2D albedo)
        {
            if (mat == null) return;
            if (albedo != null)
            {
                // SGT Landscape bakes colour from SgtSphereLandscape.AlbedoTex via _CwAlbedo; the lit
                // material also has an _Albedo slot. Set every recognised name so either path shows the map.
                SetTex(mat, "_Albedo", albedo);
                SetTex(mat, "_BaseMap", albedo);
                SetTex(mat, "_MainTex", albedo);
                SetTex(mat, "_CwAlbedo", albedo);
                SetTex(mat, "_BaseColorMap", albedo);
            }
            // White tint so the 8k map is not washed out by the old tan placeholder colour.
            var tint = Color.white;
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint);
        }

        static void SetTex(Material mat, string name, Texture2D tex)
        {
            if (mat.HasProperty(name)) mat.SetTexture(name, tex);
        }

        static Material ResolveLandscapeMaterial()
        {
#if UNITY_EDITOR
            var src = AssetDatabase.LoadAssetAtPath<Material>(LandscapeMatPath);
            if (src != null)
            {
                var inst = new Material(src);
                inst.name = "Tony's Moon Landscape (runtime)";
                inst.hideFlags = HideFlags.HideAndDontSave;
                UseDetailShader(inst);
                return inst;
            }
#endif
            var shader = Shader.Find("Space Graphics Toolkit/Landscape");
            if (shader == null) return null;
            var m = new Material(shader);
            m.name = "Tony's Moon Landscape (runtime)";
            m.hideFlags = HideFlags.HideAndDontSave;
            m.EnableKeyword("_SGT_SHAPE_SPHERE");
            UseDetailShader(m);
            return m;
        }

        static void HookSpaceCameraObserver(SgtSphereLandscape landscape)
        {
            if (landscape == null) return;
            var hook = landscape.gameObject.GetComponent<SpaceCameraObserver>();
            if (hook == null) hook = landscape.gameObject.AddComponent<SpaceCameraObserver>();
            hook.landscape = landscape;
            hook.Sync();
        }

        static bool IsSgtReadableHeight(Texture2D t)
        {
            if (t == null || !t.isReadable) return false;
            var f = t.format;
            return f == TextureFormat.R16 || f == TextureFormat.R8 || f == TextureFormat.Alpha8;
        }

        /// <summary>
        /// SGT only samples R8 / R16 / Alpha8 readable textures. An unreadable or RGB heightmap is treated as 0,
        /// which with midpoint 0.5 sinks the whole moon by HeightRange/2 (up to 2 km) — the ship then "lands" far above the visual surface.
        /// </summary>
        static Texture2D EnsureReadableHeight(Texture2D src, ref bool owned)
        {
            if (IsSgtReadableHeight(src)) return src;
            var copy = src != null ? CopyAsR8(src) : MakeProceduralHeight();
            owned = true;
            return copy;
        }

        static Texture2D CopyAsR8(Texture2D src)
        {
            int w = Mathf.Clamp(src.width, 32, 2048);
            int h = Mathf.Clamp(src.height, 32, 2048);
            var dst = new Texture2D(w, h, TextureFormat.R8, false, true);
            dst.name = (string.IsNullOrEmpty(src.name) ? "Tony's Moon Height" : src.name) + " (readable)";
            dst.wrapMode = TextureWrapMode.Repeat;
            dst.filterMode = FilterMode.Bilinear;
            dst.hideFlags = HideFlags.HideAndDontSave;
            if (src.isReadable)
            {
                var pixels = new Color[w * h];
                for (int y = 0; y < h; y++)
                {
                    float v = (y + 0.5f) / h;
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        float u = (x + 0.5f) / w;
                        float s = src.GetPixelBilinear(u, v).grayscale;
                        pixels[row + x] = new Color(s, s, s, 1f);
                    }
                }
                dst.SetPixels(pixels);
                dst.Apply(false, false);
                return dst;
            }

            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear);
            var prev = RenderTexture.active;
            try
            {
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                dst.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                dst.Apply(false, false);
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
            return dst;
        }

        static Texture2D LoadExampleHeightmap()
        {
#if UNITY_EDITOR
            var fixedMap = AssetDatabase.LoadAssetAtPath<Texture2D>(PlanetHeightPoleFix.OutputPath);
            if (fixedMap != null) return fixedMap;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (prefab != null)
            {
                var pf = prefab.GetComponent<SgtPlanetForge>();
                if (pf != null && pf.ExampleHeightmap != null) return pf.ExampleHeightmap;
            }
#endif
            return null;
        }

        static Texture2D MakeProceduralHeight()
        {
            const int size = 512;
            // R8 + readable: SgtSphereLandscape HeightData only loads R8 / R16 / Alpha8.
            var t = new Texture2D(size, size, TextureFormat.R8, false, true);
            t.name = "Tony's Moon Height (runtime)";
            t.wrapMode = TextureWrapMode.Repeat;
            t.filterMode = FilterMode.Bilinear;
            t.hideFlags = HideFlags.HideAndDontSave;
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float n = Mathf.PerlinNoise(x * 0.015f, y * 0.015f) * 0.55f
                              + Mathf.PerlinNoise(x * 0.06f + 12.4f, y * 0.06f) * 0.30f
                              + Mathf.PerlinNoise(x * 0.18f, y * 0.18f + 4.1f) * 0.15f;
                    px[y * size + x] = new Color(n, n, n, 1f);
                }
            }
            t.SetPixels(px);
            t.Apply(false, false);
            return t;
        }

        /// <summary>
        /// t778: landing-pad flatten. Uses SGT's own <see cref="SgtLandscapeFlatten"/> (Local space, radial-gradient mask) as a
        /// child of the landscape, so the visual quadtree (GPU feature path) and <see cref="SgtPlanetHeightSource"/> /
        /// the Burst collision patches (<c>SchedulePoints</c> → feature <c>ScheduleCpu</c>) evaluate the same modifier. Lives on
        /// the runtime close-up root: it is replaced at the next landing site and destroyed with the close-up; nothing is
        /// written to the project.
        /// </summary>
        // ---------------------------------------------------------------- t783: close-up detail (distance-faded)

        const string DetailShaderName = "Xenoarch/Landscape Close-Up Detail";
        /// <summary>Fine regolith / medium rock tile sizes (m); both divide <see cref="DetailAnchorGridM"/> so re-anchoring
        /// never shifts the pattern.</summary>
        const float DetailFineTileM = 4f, DetailMediumTileM = 32f, DetailAnchorGridM = 256f;
        /// <summary>Full detail up to this camera distance (m), gone at the second (smoothstep in between).</summary>
        const float DetailFullM = 60f, DetailGoneM = 400f;

        /// <summary>Swap the runtime material to the project's copy of the SGT Landscape shader that adds distance-faded
        /// micro detail (same properties / keywords, so SGT drives it exactly as before). Keeps SGT's shader if missing.</summary>
        static void UseDetailShader(Material m)
        {
            var sh = Shader.Find(DetailShaderName);
            if (sh == null || !sh.isSupported)
            {
                Debug.LogWarning($"[Xenoarch] Tony's Moon: '{DetailShaderName}' not available; close-up detail off (SGT Landscape shader kept).");
                return;
            }
            var keywords = m.shaderKeywords;
            m.shader = sh;
            m.shaderKeywords = keywords;
            m.EnableKeyword("_SGT_SHAPE_SPHERE");
        }

        /// <summary>Feeds the detail shader every frame: textures, a moon-fixed anchor near the rendering camera (snapped to
        /// a 256 m grid, so the tiling is stable in the moon's frame and precise in float), the world→moon rotation and the
        /// fade distances. Runs after the landed frame / close-up follower have posed the moon.</summary>
        [DefaultExecutionOrder(400)]
        sealed class CloseUpDetail : MonoBehaviour
        {
            public SgtSphereLandscape landscape;
            public Material material;

            static readonly int AlbedoId = Shader.PropertyToID("_XA_DetailAlbedo");
            static readonly int NormalId = Shader.PropertyToID("_XA_DetailNormal");
            static readonly int RockAlbedoId = Shader.PropertyToID("_XA_RockAlbedo");
            static readonly int RockNormalId = Shader.PropertyToID("_XA_RockNormal");
            static readonly int AnchorId = Shader.PropertyToID("_XA_DetailAnchor");
            static readonly int BasisId = Shader.PropertyToID("_XA_DetailBasis");
            static readonly int TilesId = Shader.PropertyToID("_XA_DetailTiles");
            static readonly int FadeId = Shader.PropertyToID("_XA_DetailFade");
            static readonly int StrengthId = Shader.PropertyToID("_XA_DetailStrength");
            static Camera[] s_cams = new Camera[8];

            bool _ready;
            bool _logged;

            void Start()
            {
                if (material == null || material.shader == null || material.shader.name != DetailShaderName) { enabled = false; return; }
                _ready = EnsureGroundTextures() && _regAlbedo != null && _regNormal != null;
                if (!_ready)
                {
                    material.SetVector(FadeId, new Vector4(DetailFullM, DetailGoneM, 0f, 0f));
                    enabled = false;
                    return;
                }
                material.SetTexture(AlbedoId, _regAlbedo);
                material.SetTexture(NormalId, _regNormal);
                material.SetTexture(RockAlbedoId, _rockAlbedo != null ? _rockAlbedo : _regAlbedo);
                material.SetTexture(RockNormalId, _rockNormal != null ? _rockNormal : _regNormal);
                material.SetVector(TilesId, new Vector4(DetailFineTileM, DetailMediumTileM, _regMean, _rockAlbedo != null ? _rockMean : _regMean));
                material.SetVector(StrengthId, new Vector4(0.85f, 1f, 0.6f, 0.7f));
                material.SetVector(FadeId, new Vector4(DetailFullM, DetailGoneM, 1f, 0f));
            }

            void LateUpdate()
            {
                if (!_ready || landscape == null || material == null) return;
                var lt = landscape.transform;
                var cam = RenderingCamera(lt);
                if (cam == null) return;
                var camObj = lt.InverseTransformPoint(cam.transform.position);
                var anchorObj = new Vector3(
                    Mathf.Round(camObj.x / DetailAnchorGridM) * DetailAnchorGridM,
                    Mathf.Round(camObj.y / DetailAnchorGridM) * DetailAnchorGridM,
                    Mathf.Round(camObj.z / DetailAnchorGridM) * DetailAnchorGridM);
                material.SetVector(AnchorId, lt.TransformPoint(anchorObj));
                material.SetMatrix(BasisId, Matrix4x4.Rotate(Quaternion.Inverse(lt.rotation)));
                if (!_logged)
                {
                    _logged = true;
                    Debug.Log($"[Xenoarch] Tony's Moon close-up detail: Moon_Regolith {DetailFineTileM:0} m + Moon_Rock {DetailMediumTileM:0} m triplanar, full to {DetailFullM:0} m, faded out by {DetailGoneM:0} m (camera '{cam.name}').");
                }
            }

            /// <summary>The enabled camera that draws the landscape's layer and is closest to it (player view when landed,
            /// the space camera in flight).</summary>
            static Camera RenderingCamera(Transform lt)
            {
                int n = Camera.allCamerasCount;
                if (s_cams.Length < n) s_cams = new Camera[n + 4];
                n = Camera.GetAllCameras(s_cams);
                int layerBit = 1 << lt.gameObject.layer;
                Camera best = null;
                float bestD = float.MaxValue;
                for (int i = 0; i < n; i++)
                {
                    var c = s_cams[i];
                    s_cams[i] = null;
                    if (c == null || (c.cullingMask & layerBit) == 0 || c.targetTexture != null) continue;
                    float d = (c.transform.position - lt.position).sqrMagnitude;
                    if (d < bestD) { bestD = d; best = c; }
                }
                return best;
            }
        }

        sealed class LandingPad : MonoBehaviour
        {
            public SgtSphereLandscape landscape;
            public SgtPlanetHeightSource heights;
            public PlanetaryLocalCollider local;

            /// <summary>Natural relief spread (m) under the flat disk below which no pad is built (gear contact tolerance).</summary>
            const double FlatEnoughSpreadM = 0.25;

            SgtLandscapeFlatten _pad;
            Vector3 _dir;
            float _flat, _blend;
            readonly System.Collections.Generic.List<Texture2D> _masks = new System.Collections.Generic.List<Texture2D>(2);
            Texture2D _mask;
            float _maskFlat, _maskBlend;

            void OnDestroy()
            {
                // The close-up (and its landscape) is going away; the masks are only referenced by it.
                for (int i = 0; i < _masks.Count; i++) if (_masks[i] != null) Destroy(_masks[i]);
                _masks.Clear();
            }

            /// <summary>Returns true when the landscape was marked for rebuild.</summary>
            public bool Ensure(Vector3 worldDir, float flatR, float blendR)
            {
                if (landscape == null || heights == null || !landscape.IsActivated) return false;
                flatR = Mathf.Max(4f, flatR);
                blendR = Mathf.Max(flatR + 4f, blendR);
                var dir = landscape.transform.InverseTransformDirection(worldDir);
                if (dir.sqrMagnitude < 0.25f) return false;
                dir.Normalize();
                double R = landscape.Radius;

                // Same site again (within a third of the flat radius, same size): the pad is already there.
                if (_pad != null && _pad.isActiveAndEnabled && Mathf.Approximately(_flat, flatR) && Mathf.Approximately(_blend, blendR)
                    && Vector3.Angle(dir, _dir) * Mathf.Deg2Rad * R < flatR * 0.35f)
                {
                    Debug.Log("[Xenoarch] Landing pad: reusing the existing pad at this site.");
                    return false;
                }

                // Pad height = mean authoritative surface over the flat disk (cut and fill balance; the gear sits on it).
                // Stage 1C: the 25 samples go to SGT as ONE batch (one schedule, one completion) instead of 25 blocking
                // GetLocalPoint round trips.
                var helper = Mathf.Abs(dir.y) < 0.95f ? Vector3.up : Vector3.right;
                var t1 = Vector3.Cross(helper, dir).normalized;
                var t2 = Vector3.Cross(dir, t1);
                const int n = 25;
                var dirs = new NativeArray<double3>(n, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                var radii = new NativeArray<double>(n, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                double sum = 0.0, min = double.MaxValue, max = double.MinValue;
                try
                {
                    int k = 0;
                    void Dir(float dist, float ang)
                    {
                        var off = (t1 * Mathf.Cos(ang) + t2 * Mathf.Sin(ang)) * dist;
                        var p = (dir * (float)R + off).normalized;
                        dirs[k++] = new double3(p.x, p.y, p.z);
                    }
                    Dir(0f, 0f);
                    for (int i = 0; i < 8; i++) Dir(flatR * 0.5f, i * Mathf.PI * 0.25f);
                    for (int i = 0; i < 16; i++) Dir(flatR, i * Mathf.PI * 0.125f);
                    if (!heights.SampleSurfaceRadii(dirs, radii))
                        for (int i = 0; i < n; i++) radii[i] = heights.SampleSurfaceRadius(dirs[i]);
                    for (int i = 0; i < n; i++)
                    {
                        double r = radii[i];
                        sum += r;
                        if (r < min) min = r;
                        if (r > max) max = r;
                    }
                }
                finally { dirs.Dispose(); radii.Dispose(); }
                double meanR = sum / n;

                // Stage 1C: a site that is already flat within the gear's contact tolerance needs no pad, so skip the
                // full-landscape SGT rebuild (the measured ~216 ms descent hitch) entirely. SGT has no partial rebuild;
                // rough sites still flatten (safe landing first) until Phase 2 localized deformation replaces this.
                if (max - min <= FlatEnoughSpreadM)
                {
                    Debug.Log($"[Xenoarch] Landing pad: site already flat (spread {max - min:0.00} m <= {FlatEnoughSpreadM:0.00} m over {n} samples); no flatten, no landscape rebuild.");
                    return false;
                }

                if (_pad != null)
                {
                    // Replaced: one pad at a time. Disable first (Destroy is end-of-frame, the landscape rebuilds in LateUpdate).
                    _pad.enabled = false;
                    Destroy(_pad.gameObject);
                    _pad = null;
                }
                var mask = PadMask(flatR, blendR);
                var pad = SgtLandscapeFlatten.Create(landscape.gameObject.layer, landscape.transform,
                    dir * (float)R, Quaternion.FromToRotation(Vector3.forward, dir), new Vector3(blendR * 2f, blendR * 2f, 160f));
                pad.gameObject.name = "Landing Pad Flatten (runtime)";
                pad.Space = SgtLandscapeFlatten.SpaceType.Local;
                pad.MaskTexture = mask;
                pad.MaskInvert = false;
                pad.TargetHeight = (float)(meanR - R);
                pad.FlattenHeight = 1f;
                pad.TargetStrata = 0f;
                pad.FlattenStrata = 0f;
                pad.MarkForRebuild();
                _pad = pad;
                _dir = dir; _flat = flatR; _blend = blendR;
                if (local != null) local.InvalidateAll();
                Debug.Log($"[Xenoarch] Landing pad: SgtLandscapeFlatten flat {flatR:0} m / blend {blendR:0} m, target {meanR - R:+0.00;-0.00} m over base radius (mean of {n} samples; natural range {min - R:+0.0;-0.0} .. {max - R:+0.0;-0.0} m, spread {max - min:0.0} m). Landscape rebuild requested; collision patches invalidated.");
                return true;
            }

            /// <summary>R8 radial mask: 1 inside the flat radius, smooth (quintic) falloff to 0 at the blend radius. The
            /// feature's local XY plane is blendR*2 wide, so the texture edge = blendR.</summary>
            Texture2D PadMask(float flatR, float blendR)
            {
                if (_mask != null && Mathf.Approximately(_maskFlat, flatR) && Mathf.Approximately(_maskBlend, blendR)) return _mask;
                const int size = 256;
                var t = new Texture2D(size, size, TextureFormat.R8, false, true);
                t.name = "Tony's Moon Landing Pad Mask (runtime)";
                t.wrapMode = TextureWrapMode.Clamp;
                t.filterMode = FilterMode.Bilinear;
                t.hideFlags = HideFlags.HideAndDontSave;
                var px = new byte[size * size];
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        float u = (x + 0.5f) / size - 0.5f, v = (y + 0.5f) / size - 0.5f;
                        float r = Mathf.Sqrt(u * u + v * v) * 2f * blendR;   // metres from the pad centre
                        float k = Mathf.Clamp01((r - flatR) / (blendR - flatR));
                        float m = 1f - k * k * k * (k * (k * 6f - 15f) + 10f);
                        px[y * size + x] = (byte)Mathf.RoundToInt(Mathf.Clamp01(m) * 255f);
                    }
                }
                t.SetPixelData(px, 0);
                t.Apply(false, false);
                _masks.Add(t);   // old masks stay alive until the close-up dies (SGT's cache may still view their memory)
                _mask = t; _maskFlat = flatR; _maskBlend = blendR;
                return t;
            }
        }

        /// <summary>Surface radius queries for landing / airlock / POIs, from the authoritative SGT height function.</summary>
        sealed class SurfaceRadiusQuery : MonoBehaviour
        {
            public SgtSphereLandscape landscape;
            public SgtPlanetHeightSource heights;

            void OnEnable()
            {
                TonysMoonPlanetForgeHook.CloseUpRoot = gameObject;
            }

            void OnDestroy()
            {
                if (TonysMoonPlanetForgeHook.CloseUpRoot == gameObject) TonysMoonPlanetForgeHook.ClearSurfaceQuery();
            }

            /// <summary>SGT visuals (atlas chunks) built so far; 0 until the quadtree is activated.</summary>
            public int BuiltChunks()
            {
                if (landscape == null || !landscape.IsActivated || landscape.visuals == null) return 0;
                return landscape.visuals.Count;
            }

            /// <summary>Only syncs LOD observers. No synchronous ForceUpdateLOD / CompleteAllPendingJobs: heights come from
            /// the LOD-independent authoritative function, and ground contact from the rolling collision patch, so the
            /// budgeted async LOD can refine without main-thread stalls.</summary>
            public void Prepare()
            {
                if (landscape == null) landscape = GetComponentInChildren<SgtSphereLandscape>();
                if (landscape == null) return;
                var hook = landscape.GetComponent<SpaceCameraObserver>();
                if (hook != null) hook.Sync();
            }

            public float Sample(Vector3 dirFromCentre)
            {
                if (landscape == null) landscape = GetComponentInChildren<SgtSphereLandscape>();
                if (landscape == null) return 0f;
                if (dirFromCentre.sqrMagnitude < 1e-8f) dirFromCentre = Vector3.up;
                dirFromCentre.Normalize();
                // World direction -> landscape local space (parent / follower rotation must be honoured).
                var localDir = landscape.transform.InverseTransformDirection(dirFromCentre);
                if (localDir.sqrMagnitude < 1e-8f) localDir = Vector3.up;
                localDir.Normalize();
                float scale = Mathf.Max(1e-4f, landscape.transform.lossyScale.x);
                float r = landscape.Radius * scale;
                // Exactly the authoritative SGT displacement (the same jobs as the rendered mesh and the collision
                // patch). No raycasts: they were 16 km RaycastAll calls against every cooked chunk, several times per
                // sample, and the result would only ever equal this function.
                return OfficialRadius(localDir, r);
            }

            /// <summary>
            /// World-space radius of the displaced surface along a landscape-local direction, using
            /// SgtSphereLandscape.GetLocalPoint (the same CPU jobs that build the visible mesh).
            /// </summary>
            float OfficialRadius(Vector3 localDir, float worldRadius)
            {
                if (landscape == null) return worldRadius;
                if (localDir.sqrMagnitude < 1e-8f) localDir = Vector3.up;
                localDir.Normalize();
                try
                {
                    if (heights != null && heights.IsReady)
                    {
                        double rr = heights.SampleSurfaceRadius(new Unity.Mathematics.double3(localDir.x, localDir.y, localDir.z));
                        float scale = Mathf.Max(1e-4f, landscape.transform.lossyScale.x);
                        if (rr > 100.0) return (float)(rr * scale);
                    }
                }
                catch (System.Exception)
                {
                    // Fall through to the heightmap formula if a rebuild is mid-flight.
                }
                return AnalyticRadius(localDir, worldRadius);
            }

            float AnalyticRadius(Vector3 localDir, float worldRadius)
            {
                var tex = landscape.HeightTex;
                if (tex == null || !tex.isReadable) return worldRadius;
                // Same equirectangular UV SgtSphereLandscape.CalculateDetailCoords1 uses for DataA / height:
                // u = atan2(z, x)/2pi+0.5, v = asin(y)/pi+0.5 (SGT then stores v*0.5 and doubles it back in DataA.y).
                float u = Mathf.Atan2(localDir.z, localDir.x) / (Mathf.PI * 2f) + 0.5f;
                float v = Mathf.Asin(Mathf.Clamp(localDir.y, -1f, 1f)) / Mathf.PI + 0.5f;
                float s = tex.GetPixelBilinear(u, Mathf.Clamp01(v)).r;
                if (s <= 0.0001f) s = tex.GetPixelBilinear(u, Mathf.Clamp01(v)).grayscale;
                float scale = Mathf.Max(1e-4f, landscape.transform.lossyScale.x);
                return worldRadius + (s - landscape.HeightMidpoint) * landscape.HeightRange * scale;
            }
        }

        sealed class OwnedTexture : MonoBehaviour
        {
            public Texture2D texture;
            void OnDestroy()
            {
                if (texture != null) Destroy(texture);
            }
        }

        sealed class OwnedMaterial : MonoBehaviour
        {
            public Material material;
            void OnDestroy()
            {
                if (material != null) Destroy(material);
            }
        }

        /// <summary>
        /// SgtLandscape LOD and bounds fall back to Camera.main, which is the ship-interior camera
        /// (short far clip, cabin position). Drive LOD from SpaceCamera instead, without modifying CW.
        /// </summary>
        [DefaultExecutionOrder(-50)]

        /// <summary>
        /// SGT Landscape is not SRP Batcher compatible, so GPU Resident Drawer / BatchRendererGroup
        /// throws BatchDrawCommand errors on its runtime quads. Disable GPU-driven rendering on every
        /// MeshRenderer SGT spawns, without editing Assets/Plugins/CW.
        /// </summary>
        sealed class DisableGpuDrivenRendering : MonoBehaviour
        {
            int _lastCount = -1;
            float _next;

            void OnEnable() => _lastCount = -1;

            void LateUpdate()
            {
                // Throttled: GetComponentsInChildren allocates, so never scan every frame.
                if (Time.unscaledTime < _next) return;
                _next = Time.unscaledTime + 1f;
                var rs = GetComponentsInChildren<MeshRenderer>(true);
                // moonlight fix 2026-12-08: the SGT landscape rebuilds chunk renderers as LODs split/merge, so the count can stay
                // equal while some renderers are new (default rendering layer = 1 only, i.e. not lit by Sol's StarLight on the
                // SpaceLit layer). Scan for unmarked renderers every pass instead of trusting the count.
                bool anyUnmarked = false;
                for (int i = 0; i < rs.Length; i++)
                {
                    var r0 = rs[i];
                    if (r0 != null && (r0.renderingLayerMask & ((uint)SpaceSystemBuilder.SpaceLitRenderingLayer | 1u)) != ((uint)SpaceSystemBuilder.SpaceLitRenderingLayer | 1u)) { anyUnmarked = true; break; }
                }
                if (rs.Length == _lastCount && !anyUnmarked) return;
                _lastCount = rs.Length;
                const uint litBits = (uint)SpaceSystemBuilder.SpaceLitRenderingLayer | 1u;
                int fixedMask = 0;
                for (int i = 0; i < rs.Length; i++)
                {
                    var r = rs[i];
                    if (r == null) continue;
                    DMI.Xenoarch.Rendering.GpuDrivenRenderingUtil.Disallow(r);
                    // Sol's StarLight only lights renderers on the SpaceLit rendering layer (URP light layers are on).
                    // Also keep the default bit so the on-foot sun (cabin sun re-aimed at Sol) lights them.
                    if ((r.renderingLayerMask & litBits) != litBits) fixedMask++;
                    r.renderingLayerMask |= litBits;
                    // Terrain receives (ship / player / rover shadows) but does not cast across the whole planet.
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    r.receiveShadows = true;
                }
                if (fixedMask > 0)
                    Debug.Log($"[Xenoarch] Tony's Moon close-up: put {fixedMask} of {rs.Length} landscape renderer(s) on the SpaceLit+default rendering layers (t={Time.unscaledTime:0.0}s).");
            }
        }

        sealed class SpaceCameraObserver : MonoBehaviour
        {
            public SgtSphereLandscape landscape;
            PlanetaryLocalCollider _local;
            Transform _shipAnchor;
            readonly System.Collections.Generic.List<Transform> _want = new System.Collections.Generic.List<Transform>(3);

            void OnDestroy() { if (_shipAnchor != null) Destroy(_shipAnchor.gameObject); }

            /// <summary>t766: the ship collision anchor follows the ship itself (FocusWorld) in 1P too, so patches
            /// pre-warm during approach and descent even with the 3P hull hidden. While landed it sits under Mark_1's feet.</summary>
            Transform ShipCollisionAnchor(SpaceFlightDirector d)
            {
                if (_shipAnchor == null)
                {
                    var go = new GameObject("[Ship Collision Anchor]");
                    go.hideFlags = HideFlags.DontSave;
                    _shipAnchor = go.transform;
                }
                if (TonysMoonLandedFrame.IsAttached) _shipAnchor.position = TonysMoonLandedFrame.ShipContactWorld;
                else if (d != null && d.Origin != null) _shipAnchor.position = d.Origin.FocusWorld;
                return _shipAnchor;
            }

            void LateUpdate() => Sync();

            /// <summary>LOD follows the space camera, the 3P ship hull (so the ground under the skids is always the
            /// finest LOD) and, on foot, the player's camera.</summary>
            public void Sync()
            {
                if (landscape == null) landscape = GetComponent<SgtSphereLandscape>();
                if (landscape == null) return;
                _want.Clear();
                var d = SpaceFlightDirector.Instance;
                bool landedFrame = TonysMoonLandedFrame.IsAttached;
                // In the landed frame the moon lives in Ship_Starter world: the space camera / 3P hull are elsewhere.
                if (!landedFrame && d != null && d.CameraRig != null && d.CameraRig.SpaceCamera != null)
                    _want.Add(d.CameraRig.SpaceCamera.transform);
                var ship = d != null && d.Builder != null ? d.Builder.ShipModel : null;
                if (!landedFrame && ship != null && ship.gameObject.activeInHierarchy && !_want.Contains(ship)) _want.Add(ship);
                var anchor = d != null && d.Origin != null ? ShipCollisionAnchor(d) : null;
                if (anchor != null && !_want.Contains(anchor)) _want.Add(anchor);
                // The ship keeps a rolling collision patch (prepared ahead of touchdown below the enable altitude, and
                // left in place while it is parked, so ground stays under it when the player walks away).
                if (_local == null) _local = GetComponent<PlanetaryLocalCollider>();
                if (_local != null)
                {
                    if (anchor != null) _local.SetAnchor(PlanetaryLocalCollider.ShipAnchor, anchor);
                    else if (_local.HasAnchor(PlanetaryLocalCollider.ShipAnchor)) _local.RemoveAnchor(PlanetaryLocalCollider.ShipAnchor);
                }
                if (TonysMoonVisit.IsActive || landedFrame)
                {
                    var cam = Camera.main;
                    if (cam != null && !_want.Contains(cam.transform)) _want.Add(cam.transform);
                }
                var list = landscape.Observers;
                if (_want.Count == 0)
                {
                    if (list.Count > 0) list.Clear();
                    return;
                }
                bool same = list.Count == _want.Count;
                for (int i = 0; same && i < _want.Count; i++) same = list[i] == _want[i];
                if (same) return;
                list.Clear();
                list.AddRange(_want);
            }
        }
    }
}
