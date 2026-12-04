using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;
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
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var camType = renderingData.cameraData.cameraType;
            if (camType == CameraType.Preview || camType == CameraType.Reflection
                || UniversalRenderer.IsOffscreenDepthTexture(ref renderingData.cameraData))
                return;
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
            CoreUtils.Destroy(_ssrMat);
            _ssrMat = null;
        }

        sealed class SsrFrameData : ContextItem
        {
            public TextureHandle color;
            public TextureHandle depth;
            public override void Reset()
            {
                color = TextureHandle.nullHandle;
                depth = TextureHandle.nullHandle;
            }
        }

        sealed class CopyPass : ScriptableRenderPass
        {
            int _down;

            public void Setup(int down) { _down = down; }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                if (!resources.cameraColor.IsValid()) return;
                var data = frameData.GetOrCreate<SsrFrameData>();

                var colorDesc = renderGraph.GetTextureDesc(resources.cameraColor);
                colorDesc.name = "_XenoSSRColor";
                colorDesc.clearBuffer = false;
                colorDesc.msaaSamples = UnityEngine.Rendering.MSAASamples.None;
                int dw = Mathf.Max(1, colorDesc.width / _down);
                int dh = Mathf.Max(1, colorDesc.height / _down);
                colorDesc.width = dw;
                colorDesc.height = dh;
                var colorCopy = renderGraph.CreateTexture(colorDesc);
                renderGraph.AddBlitPass(resources.cameraColor, colorCopy, Vector2.one, Vector2.zero, passName: "Glass SSR Copy Color");
                data.color = colorCopy;

                TextureHandle depthSrc = resources.cameraDepthTexture.IsValid()
                    ? resources.cameraDepthTexture
                    : resources.cameraDepth;
                if (depthSrc.IsValid())
                {
                    var depthDesc = renderGraph.GetTextureDesc(depthSrc);
                    depthDesc.name = "_XenoSSRDepth";
                    depthDesc.clearBuffer = false;
                    depthDesc.msaaSamples = UnityEngine.Rendering.MSAASamples.None;
                    depthDesc.width = dw;
                    depthDesc.height = dh;
                    var depthCopy = renderGraph.CreateTexture(depthDesc);
                    renderGraph.AddBlitPass(depthSrc, depthCopy, Vector2.one, Vector2.zero, passName: "Glass SSR Copy Depth");
                    data.depth = depthCopy;
                }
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
                _mat = mat; _intensity = intensity; _steps = steps; _thickness = thickness;
                _maxDist = maxDist; _edge = edge; _glass = glass; _interior = interior; _cam = cam;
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
                    if (ssr.depth.IsValid()) builder.UseTexture(ssr.depth, AccessFlags.Read);
                    builder.SetRenderAttachment(resources.cameraColor, 0, AccessFlags.Write);
                    if (resources.cameraDepth.IsValid())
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
                            m.SetFloat(CullId, d.interior ? (float)UnityEngine.Rendering.CullMode.Front : (float)UnityEngine.Rendering.CullMode.Back);
                            for (int s = 0; s < d.subMeshes; s++)
                                ctx.cmd.DrawRenderer(d.r, m, s, 0);
                        }
                    });
                }
            }
        }
    }

    /// <summary>
    /// Finds the ship Glass and Glass_Interior meshes and registers them with <see cref="XenoarchGlassSSRFeature"/>.
    /// Does not modify Glass.mat, the Mark_1 prefab, or any scene asset.
    /// </summary>
    public sealed class XenoarchGlassSSR : MonoBehaviour
    {
        const HideFlags Flags = HideFlags.DontSave | HideFlags.HideInHierarchy;
        static XenoarchGlassSSR _instance;
        float _nextFind;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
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
        }

        void OnSceneLoaded(Scene s, LoadSceneMode mode) { _nextFind = 0f; FindGlass(); }

        void LateUpdate()
        {
            if (Time.unscaledTime >= _nextFind) FindGlass();
        }

        void FindGlass()
        {
            _nextFind = Time.unscaledTime + 2f;
            XenoarchGlassSSRFeature.ClearRegistered();
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.IsValid() || !scene.isLoaded) continue;
                var roots = scene.GetRootGameObjects();
                for (int i = 0; i < roots.Length; i++) Walk(roots[i].transform);
            }
        }

        static void Walk(Transform t)
        {
            if (t == null) return;
            string n = t.name;
            if (n == "Glass_Interior" || n.StartsWith("Glass_Interior"))
            {
                var r = t.GetComponent<Renderer>();
                if (r != null) XenoarchGlassSSRFeature.Register(r, interior: true);
            }
            else if (n == "Glass" || (n.StartsWith("Glass") && !n.Contains("Tube") && !n.Contains("Tunnel")))
            {
                var r = t.GetComponent<Renderer>();
                if (r != null) XenoarchGlassSSRFeature.Register(r, interior: false);
            }
            for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i));
        }
    }
}
