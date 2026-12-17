using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.Weather;
using DMI.Xenoarch.Galaxy;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;
using UnityEngine.Experimental.Rendering;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Rendering
{
    /// <summary>
    /// URP 17.4 has no built-in Screen Space Reflection feature (that ships in URP 17.6 / Unity 6.7).
    /// This pass copies the opaque color and depth at half resolution, then draws the ship glass meshes
    /// with a short ray-march so the inner canopy reflects the cabin and the outer canopy reflects
    /// whatever that camera can see (hull / exterior). Misses never sample the sky, so the sun cannot
    /// bleed onto the glass. The vendor Glass.mat is left untouched.
    /// </summary>
    public sealed class XenoarchGlassSSRFeature : ScriptableRendererFeature
    {
        const string ShaderName = "Hidden/Xenoarch/GlassSSR";

        [Range(1, 4)] public int downsample = 2;
        [Range(8, 64)] public int maxSteps = 24;
        [Range(0.05f, 2f)] public float thickness = 0.35f;
        [Range(1f, 80f)] public float maxDistance = 24f;
        [Range(0f, 2f)] public float intensity = 0.65f;
        [Range(0.01f, 0.4f)] public float edgeFade = 0.12f;

        static readonly List<Renderer> s_glass = new List<Renderer>(8);
        static readonly Dictionary<Renderer, bool> s_interior = new Dictionary<Renderer, bool>(8);

        Material _ssrMat;
        CopyPass _copy;
        DrawPass _draw;
        SurfaceFogPass _surfaceFog;
        Material _surfaceFogMaterial;

        /// <summary>Register a glass renderer. interior=true is Glass_Interior (cabin-facing).</summary>
        public static void Register(Renderer renderer, bool interior)
        {
            if (renderer == null) return;
            if (!s_glass.Contains(renderer)) s_glass.Add(renderer);
            s_interior[renderer] = interior;
        }

        public static void Unregister(Renderer renderer)
        {
            if (renderer == null) return;
            s_glass.Remove(renderer);
            s_interior.Remove(renderer);
        }

        public static void ClearRegistered()
        {
            s_glass.Clear();
            s_interior.Clear();
        }

        public override void Create()
        {
            var sh = Shader.Find(ShaderName);
            if (sh != null)
            {
                _ssrMat = CoreUtils.CreateEngineMaterial(sh);
                _ssrMat.name = "Glass SSR (runtime)";
            }
            _copy = new CopyPass();
            _draw = new DrawPass();
            var fogShader = Shader.Find("Hidden/Xenoarch/SurfaceVolumeFog");
            if (fogShader != null) _surfaceFogMaterial = CoreUtils.CreateEngineMaterial(fogShader);
            _surfaceFog = new SurfaceFogPass();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var camType = renderingData.cameraData.cameraType;
            if (camType == CameraType.Preview || camType == CameraType.Reflection
                || UniversalRenderer.IsOffscreenDepthTexture(ref renderingData.cameraData))
                return;
            var weather = WeatherDirector.Instance;
            var surface = SeamlessSurface.Active;
            var fogCamera = renderingData.cameraData.camera;
            // Proto resolves to the 'Default Airless' weather profile (its Earthlike recipe type is not mapped), so weather.HasAir is false
            // there and the fog pass used to be skipped entirely. Proto's fog is driven by its own settings instead of the weather profile.
            bool protoFog = surface != null && surface.Body != null && surface.Body.Id == ProtoB2130.BodyId;
            bool weatherAir = weather != null && weather.Active && weather.Profile != null && weather.Profile.HasAir;
            if (camType == CameraType.Game && fogCamera != null && fogCamera == Camera.main &&
                SeamlessSurface.PlayerOutside && surface?.Collider != null && surface.Collider.Frame != null &&
                (weatherAir || protoFog) &&
                SphericalBodyProfile.TryCreate(surface.Body, out var bodyProfile) && _surfaceFogMaterial != null)
            {
                float intensity = weatherAir ? Mathf.Clamp01(weather.Current.fog / 8f) : 0f;
                var fogSettings = ProtoB2130.Settings;
                float fogScale = protoFog ? Mathf.Clamp01(fogSettings.surfaceFogStrength) : 1f;
                // Proto adds a clear-weather haze floor so distance/valley haze exists without a weather fog event.
                float baseHaze = protoFog ? Mathf.Clamp(fogSettings.surfaceFogBaseDensity, 0f, 0.004f) : 0f;
                float fogHeight = protoFog ? Mathf.Clamp(fogSettings.surfaceFogHeightMeters, 20f, 1000f) : 180f;
                _surfaceFog.Setup(_surfaceFogMaterial, surface.Collider.Frame.position, bodyProfile.radiusMeters,
                    weatherAir ? Color.Lerp(AtmosphereEntryCatalog.VisualTint(surface.Body), weather.Profile.fogTint, intensity) : AtmosphereEntryCatalog.VisualTint(surface.Body),
                    (Mathf.Lerp(0.00012f, 0.0035f, intensity) + baseHaze) * fogScale, fogHeight);
                _surfaceFog.ConfigureInput(ScriptableRenderPassInput.Depth);
                _surfaceFog.renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                renderer.EnqueuePass(_surfaceFog);
            }
            if (_ssrMat == null || !isActive || s_glass.Count == 0) return;

            var cam = renderingData.cameraData.camera;
            if (cam == null) return;
            int mask = cam.cullingMask;
            bool any = false;
            for (int i = 0; i < s_glass.Count; i++)
            {
                var r = s_glass[i];
                if (r != null && r.enabled && r.gameObject.activeInHierarchy && (mask & (1 << r.gameObject.layer)) != 0)
                { any = true; break; }
            }
            if (!any) return;

            _copy.Setup(Mathf.Clamp(downsample, 1, 4));
            _copy.ConfigureInput(ScriptableRenderPassInput.Depth);
            _copy.renderPassEvent = RenderPassEvent.AfterRenderingOpaques;
            renderer.EnqueuePass(_copy);

            _draw.Setup(_ssrMat, intensity, maxSteps, thickness, maxDistance, edgeFade, s_glass, s_interior, cam);
            _draw.renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
            renderer.EnqueuePass(_draw);
        }

        protected override void Dispose(bool disposing)
        {
            if (_ssrMat != null) CoreUtils.Destroy(_ssrMat);
            if (_surfaceFogMaterial != null) CoreUtils.Destroy(_surfaceFogMaterial);
            _ssrMat = null;
            _surfaceFogMaterial = null;
        }

        // Runs independently of the glass draws but shares the already-configured PC renderer feature.
        sealed class SurfaceFogPass : ScriptableRenderPass
        {
            Material _material; Vector3 _center; float _radius, _density, _height = 180f; Color _tint;
            sealed class PassData { public Material material; public TextureHandle depth; public Vector3 center; public float radius, density, height; public Color tint; }
            public void Setup(Material material, Vector3 center, float radius, Color tint, float density, float height = 180f)
            { _material = material; _center = center; _radius = radius; _tint = tint; _density = density; _height = Mathf.Max(1f, height); }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                if (!resources.cameraColor.IsValid() || !resources.cameraDepthTexture.IsValid()) return;
                using (var builder = graph.AddRasterRenderPass<PassData>("Surface volume fog", out var data))
                {
                    data.material = _material; data.depth = resources.cameraDepthTexture; data.center = _center;
                    data.radius = _radius; data.density = _density; data.height = _height; data.tint = _tint;
                    builder.UseTexture(data.depth, AccessFlags.Read);
                    builder.SetRenderAttachment(resources.cameraColor, 0, AccessFlags.ReadWrite);
                    builder.SetRenderFunc((PassData p, RasterGraphContext ctx) =>
                    {
                        if (p.material == null) return;
                        p.material.SetTexture("_FogDepth", p.depth);
                        p.material.SetVector("_FogCenterRadius", new Vector4(p.center.x, p.center.y, p.center.z, p.radius));
                        p.material.SetColor("_FogTint", p.tint);
                        p.material.SetFloat("_FogDensity", p.density);
                        p.material.SetFloat("_FogHeight", p.height);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, p.material, 0, MeshTopology.Triangles, 3, 1);
                    });
                }
            }
        }

        sealed class SsrFrameData : ContextItem
        {
            public TextureHandle color;
            public TextureHandle depth;
            public override void Reset() { color = TextureHandle.nullHandle; depth = TextureHandle.nullHandle; }
        }

        sealed class CopyPass : ScriptableRenderPass
        {
            int _down = 2;

            public void Setup(int down) { _down = Mathf.Clamp(down, 1, 4); }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                if (!resources.cameraColor.IsValid()) return;
                var desc = renderGraph.GetTextureDesc(resources.cameraColor);
                desc.name = "_XenoSSRColor";
                desc.width = Mathf.Max(1, desc.width / _down);
                desc.height = Mathf.Max(1, desc.height / _down);
                desc.clearBuffer = false;
                desc.msaaSamples = MSAASamples.None;
                desc.bindTextureMS = false;
                var color = renderGraph.CreateTexture(desc);
                renderGraph.AddBlitPass(resources.cameraColor, color, Vector2.one, Vector2.zero, passName: "Glass SSR Color Copy");

                var ssr = frameData.GetOrCreate<SsrFrameData>();
                ssr.color = color;
                ssr.depth = TextureHandle.nullHandle;

                // Sampleable depth must be a unique texture. Aliasing resources.cameraDepth made the
                // draw pass both UseTexture and SetRenderAttachmentDepth on _CameraDepthAttachment,
                // which throws and resets the URP render graph (loading UI freezes at 27%).
                TextureHandle depthSrc = resources.cameraDepthTexture.IsValid()
                    ? resources.cameraDepthTexture
                    : resources.cameraDepth;
                if (!depthSrc.IsValid()) return;

                var depthDesc = renderGraph.GetTextureDesc(depthSrc);
                if (GraphicsFormatUtility.IsDepthStencilFormat(depthDesc.format) || depthDesc.format == GraphicsFormat.None)
                    depthDesc.format = GraphicsFormat.R32_SFloat;
                depthDesc.name = "_XenoSSRDepth";
                depthDesc.width = Mathf.Max(1, depthDesc.width / _down);
                depthDesc.height = Mathf.Max(1, depthDesc.height / _down);
                depthDesc.clearBuffer = false;
                depthDesc.msaaSamples = MSAASamples.None;
                depthDesc.bindTextureMS = false;
                depthDesc.isShadowMap = false;
                var depth = renderGraph.CreateTexture(depthDesc);
                renderGraph.AddBlitPass(depthSrc, depth, Vector2.one, Vector2.zero, passName: "Glass SSR Depth Copy");
                ssr.depth = depth;
            }
        }

        sealed class DrawPass : ScriptableRenderPass
        {
            static readonly int ColorId = Shader.PropertyToID("_XenoSSRColor");
            static readonly int DepthId = Shader.PropertyToID("_XenoSSRDepth");
            static readonly int IntensityId = Shader.PropertyToID("_SSRIntensity");
            static readonly int StepsId = Shader.PropertyToID("_SSRMaxSteps");
            static readonly int ThicknessId = Shader.PropertyToID("_SSRThickness");
            static readonly int MaxDistId = Shader.PropertyToID("_SSRMaxDistance");
            static readonly int EdgeId = Shader.PropertyToID("_SSREdgeFade");
            static readonly int CullId = Shader.PropertyToID("_Cull");

            Material _mat;
            float _intensity, _thickness, _maxDist, _edge;
            int _steps;
            List<Renderer> _glass;
            Dictionary<Renderer, bool> _interior;
            Camera _cam;

            public void Setup(Material mat, float intensity, int steps, float thickness, float maxDist, float edge,
                List<Renderer> glass, Dictionary<Renderer, bool> interior, Camera cam)
            {
                _mat = mat;
                _intensity = intensity;
                _steps = steps;
                _thickness = thickness;
                _maxDist = maxDist;
                _edge = edge;
                _glass = glass;
                _interior = interior;
                _cam = cam;
            }

            class PassData
            {
                public TextureHandle color;
                public TextureHandle depth;
                public Material mat;
                public float intensity, thickness, maxDist, edge;
                public int steps;
                public List<(Renderer r, bool interior, int subMeshes)> draws;
            }

            static readonly int PaneModeId = Shader.PropertyToID("_PaneMode");

            static bool IsDoubleSidedPane(Renderer r)
            {
                var m = r != null ? r.sharedMaterial : null;
                return m != null && m.HasProperty(PaneModeId) && m.GetFloat(PaneModeId) > 0.5f;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                if (!frameData.Contains<SsrFrameData>()) return;
                var ssr = frameData.Get<SsrFrameData>();
                if (!ssr.color.IsValid() || !resources.cameraColor.IsValid()) return;

                var draws = new List<(Renderer r, bool interior, int subMeshes)>(8);
                int mask = _cam != null ? _cam.cullingMask : ~0;
                for (int i = 0; i < _glass.Count; i++)
                {
                    var r = _glass[i];
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                    if ((mask & (1 << r.gameObject.layer)) == 0) continue;
                    bool interior = _interior.TryGetValue(r, out var inn) && inn;
                    int n = r.sharedMaterials != null ? Mathf.Max(1, r.sharedMaterials.Length) : 1;
                    draws.Add((r, interior, n));
                }
                if (draws.Count == 0) return;

                using (var builder = renderGraph.AddRasterRenderPass<PassData>("Glass SSR Draw", out var pass))
                {
                    pass.color = ssr.color;
                    pass.depth = ssr.depth;
                    pass.mat = _mat;
                    pass.intensity = _intensity;
                    pass.steps = _steps;
                    pass.thickness = _thickness;
                    pass.maxDist = _maxDist;
                    pass.edge = _edge;
                    pass.draws = draws;
                    builder.UseTexture(ssr.color, AccessFlags.Read);
                    bool sampleDepth = ssr.depth.IsValid();
                    bool attachDepth = resources.cameraDepth.IsValid();
                    if (sampleDepth && attachDepth && ssr.depth.Equals(resources.cameraDepth))
                        sampleDepth = false;
                    if (sampleDepth) builder.UseTexture(ssr.depth, AccessFlags.Read);
                    else pass.depth = TextureHandle.nullHandle;
                    builder.SetRenderAttachment(resources.cameraColor, 0, AccessFlags.Write);
                    if (attachDepth)
                        builder.SetRenderAttachmentDepth(resources.cameraDepth, AccessFlags.Read);
                    builder.SetRenderFunc((PassData data, RasterGraphContext ctx) =>
                    {
                        var m = data.mat;
                        if (m == null) return;
                        m.SetTexture(ColorId, data.color);
                        if (data.depth.IsValid()) m.SetTexture(DepthId, data.depth);
                        m.SetFloat(IntensityId, data.intensity);
                        m.SetFloat(StepsId, data.steps);
                        m.SetFloat(ThicknessId, data.thickness);
                        m.SetFloat(MaxDistId, data.maxDist);
                        m.SetFloat(EdgeId, data.edge);
                        for (int i = 0; i < data.draws.Count; i++)
                        {
                            var d = data.draws[i];
                            if (d.r == null) continue;
                            // Interior mesh is typically the same winding as the outer glass, so cull front
                            // to show only the cabin-facing side. Outer glass uses standard back-face culling.
                            // The single double-sided pane (Pane Mode 1) draws both faces (the SSR shader flips the normal per face).
                            UnityEngine.Rendering.CullMode cull = d.interior ? UnityEngine.Rendering.CullMode.Front : UnityEngine.Rendering.CullMode.Back;
                            if (IsDoubleSidedPane(d.r)) cull = UnityEngine.Rendering.CullMode.Off;
                            m.SetFloat(CullId, (float)cull);
                            for (int s = 0; s < d.subMeshes; s++)
                                ctx.cmd.DrawRenderer(d.r, m, s, 0);
                        }
                    });
                }
            }
        }
    }

    /// <summary>
    /// Finds the ship glass (the single double-sided Glass_Interior pane, or a Glass + Glass_Interior two-pane set as a fallback)
    /// and registers it with <see cref="XenoarchGlassSSRFeature"/>.
    /// Assigns dedicated runtime reflection probes so high specular does not pick up the near-black
    /// cockpit / cabin probes used by hull metals. Does not modify Glass.mat, the Mark_1 prefab, or any scene asset.
    /// </summary>
    public sealed class XenoarchGlassSSR : MonoBehaviour
    {
        const HideFlags Flags = HideFlags.DontSave | HideFlags.HideInHierarchy;
        const float FindInterval = 2f;
        const float CheckInterval = 1f;
        const float MinRenderGap = 12f;   // was 3 s: two full-scene cube captures every time the ship turned (sun / helm direction changed)
        const int UiLayer = 5;

        static XenoarchGlassSSR _instance;

        readonly List<Renderer> _interiorGlass = new List<Renderer>(4);
        readonly List<Renderer> _exteriorGlass = new List<Renderer>(4);

        ReflectionProbe _innerProbe, _outerProbe;
        CockpitHelm _helm;
        float _nextFind, _nextCheck, _nextRender;
        int _lightSig;
        int _boundKey;
        bool _dirty = true;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (_instance != null) return;
            var go = new GameObject("[Xenoarch Glass SSR]");
            DontDestroyOnLoad(go);
            go.hideFlags = Flags;
            _instance = go.AddComponent<XenoarchGlassSSR>();
        }

        void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            FindGlass();
        }

        void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            XenoarchGlassSSRFeature.ClearRegistered();
            SetProbesEnabled(false);
        }

        void OnSceneLoaded(Scene s, LoadSceneMode mode)
        {
            _helm = null;
            _dirty = true;
            _nextFind = 0f;
            _nextRender = 0f;
            FindGlass();
        }

        void LateUpdate()
        {
            if (Time.unscaledTime >= _nextFind)
            {
                // The full scene walk (every root, GetComponent + sharedMaterials per renderer) used to run every 2 s forever,
                // a GC / CPU hitch on the big planet scenes. Re-scan only when nothing is registered or a registered pane is gone;
                // scene loads still force a scan through OnSceneLoaded.
                if (NeedsFind()) FindGlass();
                else _nextFind = Time.unscaledTime + FindInterval;
            }
            PlaceProbes();
            if (Time.unscaledTime >= _nextCheck) RefreshProbes();
        }

        bool NeedsFind()
        {
            if (_interiorGlass.Count == 0 && _exteriorGlass.Count == 0) return true;
            for (int i = 0; i < _interiorGlass.Count; i++) if (_interiorGlass[i] == null) return true;
            for (int i = 0; i < _exteriorGlass.Count; i++) if (_exteriorGlass[i] == null) return true;
            return false;
        }

        void FindGlass()
        {
            _nextFind = Time.unscaledTime + FindInterval;
            _interiorGlass.Clear();
            _exteriorGlass.Clear();
            XenoarchGlassSSRFeature.ClearRegistered();
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.IsValid() || !scene.isLoaded) continue;
                var roots = scene.GetRootGameObjects();
                for (int i = 0; i < roots.Length; i++) Walk(roots[i].transform);
            }
            BindRenderers();
        }

        void Walk(Transform t)
        {
            if (t == null) return;
            var r = t.GetComponent<Renderer>();
            if (r != null)
            {
                int side = ClassifyGlass(r, t.name);
                if (side != 0)
                {
                    bool inner = side > 0;
                    if (inner) _interiorGlass.Add(r);
                    else _exteriorGlass.Add(r);
                    XenoarchGlassSSRFeature.Register(r, interior: inner);
                }
            }
            for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i));
        }

        /// <returns>1 inner, -1 outer, 0 skip. Prefers the Xenoarch/Glass shader and Cull mode; names are a fallback
        /// (Glass_Interior is the single double-sided pane and the primary path; Glass_Outer / the older name Glass only as a
        /// two-pane fallback). Tube/Tunnel meshes are ignored.</returns>
        static int ClassifyGlass(Renderer r, string n)
        {
            var mats = r.sharedMaterials;
            bool glassShader = false, cullFront = false;
            if (mats != null)
            {
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null || m.shader == null) continue;
                    string sn = m.shader.name;
                    if (sn != "Xenoarch/Glass" && sn != "Xenoarch/Glass 2") continue;
                    glassShader = true;
                    if (m.HasProperty("_Cull") && Mathf.Approximately(m.GetFloat("_Cull"), (float)UnityEngine.Rendering.CullMode.Front))
                        cullFront = true;
                }
            }
            if (glassShader)
            {
                // Name wins over Cull: inner materials may use Cull Back when the interior mesh normals point inward.
                if (!string.IsNullOrEmpty(n))
                {
                    if (n.IndexOf("Outer", System.StringComparison.OrdinalIgnoreCase) >= 0) return -1;
                    if (n.StartsWith("Glass_Interior", System.StringComparison.Ordinal) || n.IndexOf("Interior", System.StringComparison.OrdinalIgnoreCase) >= 0) return 1;
                }
                if (r.sharedMaterial != null)
                {
                    string mn = r.sharedMaterial.name;
                    if (!string.IsNullOrEmpty(mn) && mn.IndexOf("Inner", System.StringComparison.OrdinalIgnoreCase) >= 0) return 1;
                    if (!string.IsNullOrEmpty(mn) && mn.IndexOf("Outer", System.StringComparison.OrdinalIgnoreCase) >= 0) return -1;
                }
                return cullFront ? 1 : -1;
            }
            if (string.IsNullOrEmpty(n)) return 0;
            if (n.StartsWith("Glass_Interior", System.StringComparison.Ordinal) || (n.IndexOf("Interior", System.StringComparison.OrdinalIgnoreCase) >= 0 && n.IndexOf("Glass", System.StringComparison.OrdinalIgnoreCase) >= 0))
                return 1;
            if (n.Equals("Glass_Outer", System.StringComparison.OrdinalIgnoreCase) || n == "Glass")
                return -1;
            if (n.StartsWith("Glass", System.StringComparison.Ordinal) && n.IndexOf("Tube", System.StringComparison.Ordinal) < 0 && n.IndexOf("Tunnel", System.StringComparison.Ordinal) < 0)
                return -1;
            return 0;
        }

        void BindRenderers()
        {
            Bind(_interiorGlass, _innerProbe);
            Bind(_exteriorGlass, _outerProbe);
        }

        static void Bind(List<Renderer> list, ReflectionProbe probe)
        {
            if (probe == null) return;
            var anchor = probe.transform;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r == null) continue;
                // Simple + a dedicated anchor so the glass never blends with the near-black
                // cockpit / cabin probes used by hull metals. Material asset is not touched.
                r.reflectionProbeUsage = ReflectionProbeUsage.Simple;
                r.probeAnchor = anchor;
            }
        }

        void RefreshProbes()
        {
            _nextCheck = Time.unscaledTime + CheckInterval;
            var scene = SceneManager.GetActiveScene();
            if (scene.name != SceneNames.ShipStarter)
            {
                SetProbesEnabled(false);
                return;
            }
            if (_interiorGlass.Count == 0 && _exteriorGlass.Count == 0) return;

            EnsureProbes();
            SetProbesEnabled(true);
            BindRenderers();
            PlaceProbes();

            int sig = LightingSignature();
            if (sig != _lightSig) { _lightSig = sig; _dirty = true; }
            int key = GlassKey();
            if (key != _boundKey) { _boundKey = key; _dirty = true; }
            if (!_dirty) return;
            if (Time.unscaledTime < _nextRender) return;

            RenderHidden();
            _dirty = false;
            _nextRender = Time.unscaledTime + MinRenderGap;
        }

        void EnsureProbes()
        {
            if (_innerProbe == null)
            {
                // Skybox clear fills window directions (no black voids). Space layer is excluded so
                // the HDR sun / corona cannot bake a red tint into the inner cubemap.
                _innerProbe = MakeProbe("Glass Interior Reflection Probe", includeSpace: false,
                    size: 16f, near: 0.12f, far: 28f, res: 128, boxProjection: true);
            }
            if (_outerProbe == null)
            {
                // Exterior only: skybox + space layer, no box projection so the sky is not squashed.
                _outerProbe = MakeProbe("Glass Exterior Reflection Probe", includeSpace: true,
                    size: 36f, near: 0.4f, far: 400f, res: 128, boxProjection: false);
            }
        }

        ReflectionProbe MakeProbe(string name, bool includeSpace, float size, float near, float far, int res, bool boxProjection)
        {
            var go = new GameObject(name);
            go.hideFlags = Flags;
            go.transform.SetParent(transform, false);
            var p = go.AddComponent<ReflectionProbe>();
            p.mode = ReflectionProbeMode.Realtime;
            p.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            // No time slicing: all faces finish while the glass meshes stay hidden.
            p.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
            p.resolution = res;
            p.hdr = true;
            p.boxProjection = boxProjection;
            p.intensity = 1f;
            p.importance = 20;
            p.nearClipPlane = near;
            p.farClipPlane = far;
            p.size = Vector3.one * size;
            p.clearFlags = ReflectionProbeClearFlags.Skybox;
            p.backgroundColor = new Color(0.04f, 0.045f, 0.06f, 1f);
            int spaceLayer = 30;
            var fs = SpaceFlightSettings.Active;
            if (fs != null) spaceLayer = fs.general.spaceLayer;
            int ui = 1 << UiLayer;
            int space = 1 << spaceLayer;
            p.cullingMask = includeSpace ? ~(ui) : ~(ui | space);
            p.enabled = true;
            return p;
        }

        void PlaceProbes()
        {
            if (_innerProbe == null && _outerProbe == null) return;
            if (_helm == null) _helm = FindAnyObjectByType<CockpitHelm>();

            Vector3 dir = Vector3.forward;
            if (_helm != null && _helm.windowDirection.sqrMagnitude > 0.01f)
                dir = _helm.windowDirection.normalized;

            if (_innerProbe != null && _innerProbe.enabled)
            {
                Vector3 pos;
                if (TryBounds(_interiorGlass, out var ib))
                    pos = ib.center - dir * 0.6f;
                else if (_helm != null)
                    pos = _helm.transform.position + Vector3.up * 1.2f;
                else
                    pos = _innerProbe.transform.position;
                _innerProbe.transform.position = pos;
                if (ib.size.sqrMagnitude > 0.01f)
                {
                    var padded = ib.size + new Vector3(4f, 3f, 4f);
                    _innerProbe.size = new Vector3(Mathf.Max(12f, padded.x), Mathf.Max(6f, padded.y), Mathf.Max(10f, padded.z));
                }
            }

            if (_outerProbe != null && _outerProbe.enabled)
            {
                Vector3 pos;
                if (TryBounds(_exteriorGlass, out var eb))
                {
                    float outward = Mathf.Max(eb.extents.x, eb.extents.y, eb.extents.z) * 0.35f + 1.8f;
                    pos = eb.center + dir * outward;
                }
                else if (_helm != null)
                    pos = _helm.transform.position + dir * 3.5f + Vector3.up * 1.2f;
                else
                    pos = _outerProbe.transform.position;
                _outerProbe.transform.position = pos;
            }
        }

        void RenderHidden()
        {
            // Hide both glass meshes so they are not captured as dark sheets in either cubemap.
            int n = _interiorGlass.Count + _exteriorGlass.Count;
            var cached = n > 0 ? new Renderer[n] : null;
            var was = n > 0 ? new bool[n] : null;
            int k = 0;
            CacheAndHide(_interiorGlass, cached, was, ref k);
            CacheAndHide(_exteriorGlass, cached, was, ref k);
            if (_innerProbe != null && _innerProbe.enabled) _innerProbe.RenderProbe();
            if (_outerProbe != null && _outerProbe.enabled) _outerProbe.RenderProbe();
            if (cached != null)
            {
                for (int i = 0; i < k; i++)
                    if (cached[i] != null) cached[i].enabled = was[i];
            }
        }

        static void CacheAndHide(List<Renderer> list, Renderer[] cached, bool[] was, ref int k)
        {
            if (cached == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r == null) continue;
                cached[k] = r;
                was[k] = r.enabled;
                r.enabled = false;
                k++;
            }
        }

        void SetProbesEnabled(bool on)
        {
            if (_innerProbe != null) _innerProbe.enabled = on;
            if (_outerProbe != null) _outerProbe.enabled = on;
        }

        static bool TryBounds(List<Renderer> list, out Bounds b)
        {
            b = default;
            bool any = false;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r == null) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            return any;
        }

        int GlassKey()
        {
            unchecked
            {
                int h = 17;
                h = h * 31 + _interiorGlass.Count;
                h = h * 31 + _exteriorGlass.Count;
                if (_interiorGlass.Count > 0 && _interiorGlass[0] != null) h = h * 31 + _interiorGlass[0].name.GetHashCode();
                if (_exteriorGlass.Count > 0 && _exteriorGlass[0] != null) h = h * 31 + _exteriorGlass[0].name.GetHashCode();
                return h;
            }
        }

        int LightingSignature()
        {
            unchecked
            {
                int h = 17;
                var a = RenderSettings.ambientLight;
                h = h * 31 + Mathf.RoundToInt(a.r * 40f);
                h = h * 31 + Mathf.RoundToInt(a.g * 40f);
                h = h * 31 + Mathf.RoundToInt(a.b * 40f);
                h = h * 31 + Mathf.RoundToInt(RenderSettings.ambientIntensity * 20f);
                h = h * 31 + (int)RenderSettings.ambientMode;
                var sky = RenderSettings.skybox;
                if (sky != null) h = h * 31 + sky.name.GetHashCode();
                var sun = RenderSettings.sun;
                if (sun != null && sun.isActiveAndEnabled)
                {
                    var f = sun.transform.forward;
                    h = h * 31 + Mathf.RoundToInt(f.x * 20f);
                    h = h * 31 + Mathf.RoundToInt(f.y * 20f);
                    h = h * 31 + Mathf.RoundToInt(f.z * 20f);
                    h = h * 31 + Mathf.RoundToInt(sun.intensity * 10f);
                    h = h * 31 + Mathf.RoundToInt(sun.color.r * 20f);
                    h = h * 31 + Mathf.RoundToInt(sun.color.g * 20f);
                    h = h * 31 + Mathf.RoundToInt(sun.color.b * 20f);
                }
                if (_helm != null)
                {
                    var f = _helm.transform.forward;
                    h = h * 31 + Mathf.RoundToInt(f.x * 8f);
                    h = h * 31 + Mathf.RoundToInt(f.y * 8f);
                    h = h * 31 + Mathf.RoundToInt(f.z * 8f);
                }
                return h;
            }
        }
    }
}
