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
            TonysMoonPlanetForgeHook.LoadMoonAlbedo = LoadMoonAlbedoTexture;
            TonysMoonPlanetForgeHook.ApplyMoonAlbedo = ApplyMoonTextures;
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
                // Keep triangles small enough that chords do not cut under visible ridges, without the 500 km LOD explosion.
                landscape.MinimumTriangleSize = Mathf.Max(16f, radius * 0.0004f);
                var col = landscape.GetComponent<SgtLandscapeCollider>();
                if (col == null) col = landscape.gameObject.AddComponent<SgtLandscapeCollider>();
                // Match the visual LOD so the collider is not a coarser, lower shell the ship can slip under.
                col.MinimumTriangleSize = landscape.MinimumTriangleSize;
                var mat = ResolveLandscapeMaterial();
                if (mat == null)
                {
                    Object.Destroy(root);
                    TonysMoonPlanetForgeHook.LastError = "SGT Landscape material/shader missing";
                    return null;
                }
                landscape.Material = mat;
                var albedo = LoadMoonAlbedoTexture();
                if (albedo != null) landscape.AlbedoTex = albedo;
                ApplyMoonTextures(mat, albedo);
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
                // ~1 km of relief on a 60 km moon (crisp from orbit, natural from the surface).
                landscape.HeightRange = Mathf.Clamp(radius * (1000f / 60000f), 800f, 1200f);

                var biome = SgtLandscapeBiome.Create(layer, landscape.transform);
                // Colour comes from landscape.AlbedoTex (Moon_Albedo_8k). Biome Color/gradient would hide it.
                biome.Color = false;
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

        const string LandscapeMatPath = "Assets/Plugins/CW/SpaceGraphicsToolkit/Features/Landscape/Required/Shaders/SGT_Landscape_Sphere.mat";
        const string MoonAlbedoPath = "Assets/_Project/Art/Space/Sol/Moon_Albedo_8k.jpg";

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

            void OnEnable()
            {
                TonysMoonPlanetForgeHook.CloseUpRoot = gameObject;
            }

            void OnDestroy()
            {
                TonysMoonPlanetForgeHook.ClearSurfaceQuery();
            }

            public void Prepare()
            {
                if (landscape == null) landscape = GetComponentInChildren<SgtSphereLandscape>();
                if (landscape == null) return;
                // Refresh the visual / collider LOD at the ship without a full MarkForRebuild hitch every sample.
                landscape.ForceUpdateLOD();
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
                // World direction -> landscape local space (parent / follower rotation must be honoured).
                var localDir = landscape.transform.InverseTransformDirection(dirFromCentre);
                if (localDir.sqrMagnitude < 1e-8f) localDir = Vector3.up;
                localDir.Normalize();
                var worldDir = landscape.transform.TransformDirection(localDir).normalized;
                var centre = landscape.transform.position;
                float scale = Mathf.Max(1e-4f, landscape.transform.lossyScale.x);
                float r = landscape.Radius * scale;
                float maxDisp = Mathf.Abs(landscape.HeightRange) * scale;
                // Official SGT displacement (same jobs as the rendered mesh), plus a neighbourhood and rays.
                float analytic = NeighborhoodRadius(localDir, r);
                float surface = analytic > 100f ? analytic : r;

                // Inward from well above the peak, and outward from just above the centre so a ship
                // already under the mesh still finds the visual / collider shell.
                float above = r + maxDisp + 8000f;
                if (TryRayRadius(centre + worldDir * above, -worldDir, above + maxDisp + 8000f, centre, r, maxDisp, out float hitR))
                    surface = Mathf.Max(surface, hitR);
                if (TryRayRadius(centre + worldDir * 25f, worldDir, above, centre, r, maxDisp, out hitR))
                    surface = Mathf.Max(surface, hitR);
                return surface;
            }

            bool TryRayRadius(Vector3 origin, Vector3 rayDir, float maxDist, Vector3 centre, float r, float maxDisp, out float worldR)
            {
                worldR = 0f;
                bool any = false;
                var hits = Physics.RaycastAll(origin, rayDir, maxDist, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < hits.Length; i++)
                {
                    var h = hits[i];
                    if (h.collider == null) continue;
                    bool onLandscape = landscape != null && (h.collider.transform == landscape.transform || h.collider.transform.IsChildOf(landscape.transform));
                    if (!onLandscape && landscape != null && h.collider.gameObject.layer != landscape.gameObject.layer)
                        continue;
                    float live = Vector3.Distance(centre, h.point);
                    if (live <= r - maxDisp - 2000f || live >= r + maxDisp + 2000f) continue;
                    if (!any || live > worldR) { worldR = live; any = true; }
                }
                return any;
            }

            float NeighborhoodRadius(Vector3 localDir, float worldRadius)
            {
                float best = OfficialRadius(localDir, worldRadius);
                // ~120 m arc on the close-up sphere — covers the hull footprint.
                float arc = 120f / Mathf.Max(worldRadius, 1f);
                var tan = Vector3.Cross(localDir, Mathf.Abs(localDir.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
                var bit = Vector3.Cross(localDir, tan).normalized;
                for (int i = 0; i < 4; i++)
                {
                    float a = i * 90f * Mathf.Deg2Rad;
                    var d = (localDir + (tan * Mathf.Cos(a) + bit * Mathf.Sin(a)) * arc).normalized;
                    best = Mathf.Max(best, OfficialRadius(d, worldRadius));
                }
                return best;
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
                    var local = new Unity.Mathematics.double3(localDir.x, localDir.y, localDir.z) * landscape.Radius;
                    var pt = landscape.GetLocalPoint(local);
                    var world = landscape.transform.TransformPoint(new Vector3((float)pt.x, (float)pt.y, (float)pt.z));
                    float live = Vector3.Distance(landscape.transform.position, world);
                    if (live > 100f) return live;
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

            void OnEnable() => _lastCount = -1;

            void LateUpdate()
            {
                var rs = GetComponentsInChildren<MeshRenderer>(true);
                if (rs.Length == _lastCount) return;
                _lastCount = rs.Length;
                for (int i = 0; i < rs.Length; i++)
                {
                    if (rs[i] != null)
                        DMI.Xenoarch.Rendering.GpuDrivenRenderingUtil.Disallow(rs[i]);
                }
            }
        }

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
