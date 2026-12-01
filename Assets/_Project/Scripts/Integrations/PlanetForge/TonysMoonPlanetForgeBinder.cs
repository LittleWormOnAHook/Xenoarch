using DMI.Xenoarch.SpaceFlight;
using SpaceGraphicsToolkit;
using SpaceGraphicsToolkit.Landscape;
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
        }

        static GameObject Create(Transform parent, float radius)
        {
            TonysMoonPlanetForgeHook.LastError = null;
            try
            {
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

                var landscape = SgtSphereLandscape.Create(layer, root.transform);
                landscape.Radius = radius;
                // Default MinimumTriangleSize is 0.1 m, which on a 500 km sphere asks for ~36 LOD depths and hitching near the surface.
                landscape.MinimumTriangleSize = Mathf.Max(280f, radius * 0.0006f);
                var col = landscape.GetComponent<SgtLandscapeCollider>();
                if (col == null) col = landscape.gameObject.AddComponent<SgtLandscapeCollider>();
                col.MinimumTriangleSize = Mathf.Max(600f, landscape.MinimumTriangleSize * 2f);
                var mat = ResolveLandscapeMaterial();
                if (mat == null)
                {
                    Object.Destroy(root);
                    TonysMoonPlanetForgeHook.LastError = "SGT Landscape material/shader missing";
                    return null;
                }
                landscape.Material = mat;
                landscape.CastShadows = false;
                landscape.ReceiveShadows = false;
                landscape.CompressBounds = false;
                root.AddComponent<OwnedMaterial>().material = mat;
                HookSpaceCameraObserver(landscape);
                Texture2D height = LoadExampleHeightmap();
                bool ownedHeight = false;
                if (height == null)
                {
                    height = MakeProceduralHeight();
                    ownedHeight = true;
                }
                height = EnsureReadableHeight(height, ref ownedHeight);
                landscape.HeightTex = height;
                landscape.HeightMidpoint = 0.5f;
                landscape.HeightRange = Mathf.Clamp(radius * 0.008f, 400f, 4000f);

                var biome = SgtLandscapeBiome.Create(layer, landscape.transform);
                biome.Color = true;
                biome.Variation = 0.28f;
                // Color / variation only. Displace stays off so the same heightmap is not applied twice
                // (landscape.HeightTex already displaces the sphere).
                biome.Layers.Add(new SgtLandscapeBiome.SgtLandscapeBiomeLayer
                {
                    Enabled = true,
                    Displace = false,
                    HeightTexture = height,
                    HeightMidpoint = 0.5f,
                    HeightRange = landscape.HeightRange,
                    GlobalSize = Mathf.Max(1000f, radius / 280f * 1000f),
                    LocalTiling = new Vector2(1f, 1f),
                    Strata = 1f
                });

                if (ownedHeight)
                {
                    var hold = root.AddComponent<OwnedTexture>();
                    hold.texture = height;
                }

                var query = root.AddComponent<SurfaceRadiusQuery>();
                query.landscape = landscape;
                TonysMoonPlanetForgeHook.SampleSurfaceRadius = query.Sample;
                TonysMoonPlanetForgeHook.PrepareSurfaceQuery = query.Prepare;

                landscape.MarkForRebuild();
                return root;
            }
            catch (System.Exception e)
            {
                TonysMoonPlanetForgeHook.LastError = e.Message;
                return null;
            }
        }

        const string LandscapeMatPath = "Assets/Plugins/CW/SpaceGraphicsToolkit/Features/Landscape/Required/Shaders/SGT_Landscape_Sphere.mat";

        static Material ResolveLandscapeMaterial()
        {
#if UNITY_EDITOR
            var src = AssetDatabase.LoadAssetAtPath<Material>(LandscapeMatPath);
            if (src != null)
            {
                var inst = new Material(src);
                inst.name = "Tony's Moon Landscape (runtime)";
                inst.hideFlags = HideFlags.HideAndDontSave;
                return inst;
            }
#endif
            var shader = Shader.Find("Space Graphics Toolkit/Landscape");
            if (shader == null) return null;
            var m = new Material(shader);
            m.name = "Tony's Moon Landscape (runtime)";
            m.hideFlags = HideFlags.HideAndDontSave;
            m.EnableKeyword("_SGT_SHAPE_SPHERE");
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
            dst.name = "Tony's Moon Height (readable)";
            dst.wrapMode = TextureWrapMode.Repeat;
            dst.filterMode = FilterMode.Bilinear;
            dst.hideFlags = HideFlags.HideAndDontSave;
            if (src.isReadable)
            {
                for (int y = 0; y < h; y++)
                {
                    float v = (y + 0.5f) / h;
                    for (int x = 0; x < w; x++)
                    {
                        float u = (x + 0.5f) / w;
                        float s = src.GetPixelBilinear(u, v).grayscale;
                        dst.SetPixel(x, y, new Color(s, s, s, 1f));
                    }
                }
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

        /// <summary>CPU sample of the same height formula SGT uses: radius + (sample - midpoint) * range.</summary>
        sealed class SurfaceRadiusQuery : MonoBehaviour
        {
            public SgtSphereLandscape landscape;

            void OnDestroy()
            {
                TonysMoonPlanetForgeHook.ClearSurfaceQuery();
            }

            public void Prepare()
            {
                if (landscape == null) landscape = GetComponentInChildren<SgtSphereLandscape>();
                if (landscape == null) return;
                // MarkForRebuild / ForceUpdateLOD / Rebuild / CompleteAllPendingJobs are the public
                // SgtLandscape APIs (Execute() lives on the jobs, not the component).
                landscape.MarkForRebuild();
                landscape.ForceUpdateLOD();
                landscape.Rebuild();
                landscape.CompleteAllPendingJobs();
                var col = landscape.GetComponent<SgtLandscapeCollider>();
                if (col == null) col = landscape.GetComponentInChildren<SgtLandscapeCollider>();
                if (col != null) col.MarkForRebuild();
            }

            public float Sample(Vector3 dirFromCentre)
            {
                if (landscape == null) landscape = GetComponentInChildren<SgtSphereLandscape>();
                if (landscape == null) return 0f;
                if (dirFromCentre.sqrMagnitude < 1e-8f) dirFromCentre = Vector3.up;
                dirFromCentre.Normalize();
                // World radius: the close-up root may be impostor-scaled while still approaching.
                float scale = Mathf.Max(1e-4f, landscape.transform.lossyScale.x);
                float r = landscape.Radius * scale;
                var dir = dirFromCentre;
                var centre = landscape.transform.position;
                float analytic = AnalyticRadius(dirFromCentre, r);

                // Cast from well above the maximum displaced peak so the ray never starts inside a ridge
                // (HeightRange is peak-to-trough; peaks sit at r + HeightRange * (1 - midpoint)).
                float maxDisp = Mathf.Abs(landscape.HeightRange) * scale;
                float span = r + maxDisp + 5000f;
                var origin = centre + dir * span;
                int mask = 1 << landscape.gameObject.layer;
                float rayR = 0f;
                if (Physics.Raycast(origin, -dir, out var hit, span + maxDisp + 5000f, mask, QueryTriggerInteraction.Ignore)
                    || Physics.Raycast(origin, -dir, out hit, span + maxDisp + 5000f, ~0, QueryTriggerInteraction.Ignore))
                {
                    float live = Vector3.Distance(centre, hit.point);
                    // Ignore hits that are clearly not the close-up surface (other ships, etc.).
                    if (live > r - maxDisp - 1000f && live < r + maxDisp + 1000f)
                        rayR = live;
                }

                // The SgtLandscapeCollider can lag the visual LOD and sit near the undisplaced sphere.
                // Always raise to the heightmap (and the live hit when it is higher) so the hull never
                // ends up under a refined ridge.
                float surface = Mathf.Max(r, analytic);
                if (rayR > 100f) surface = Mathf.Max(surface, rayR);
                return surface;
            }

            float AnalyticRadius(Vector3 dirFromCentre, float worldRadius)
            {
                var tex = landscape.HeightTex;
                if (tex == null || !tex.isReadable) return worldRadius;
                // Same equirectangular UV SgtSphereLandscape.CalculateDetailCoords1 uses for displacement.
                float u = Mathf.Atan2(dirFromCentre.z, dirFromCentre.x) / (Mathf.PI * 2f) + 0.5f;
                float v = Mathf.Asin(Mathf.Clamp(dirFromCentre.y, -1f, 1f)) / Mathf.PI + 0.5f;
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
        sealed class SpaceCameraObserver : MonoBehaviour
        {
            public SgtSphereLandscape landscape;

            void LateUpdate() => Sync();

            public void Sync()
            {
                if (landscape == null) landscape = GetComponent<SgtSphereLandscape>();
                if (landscape == null) return;
                Transform space = null;
                var d = SpaceFlightDirector.Instance;
                if (d != null && d.CameraRig != null && d.CameraRig.SpaceCamera != null)
                    space = d.CameraRig.SpaceCamera.transform;
                var list = landscape.Observers;
                if (space == null)
                {
                    if (list.Count > 0) list.Clear();
                    return;
                }
                if (list.Count == 1 && list[0] == space) return;
                list.Clear();
                list.Add(space);
            }
        }
    }
}
