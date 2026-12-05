using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Makes a live (RenderTexture) cockpit screen a pure emissive display: no gloss, no reflection-probe sample, no shadow
    /// receive/cast. Without this the live screens inherit the ship screen atlas material (Smoothness 1, shadows on), so every
    /// lighting change (shadow-budget re-ranking, mixed / baked light, reflection probe blending, spot highlights, shadow
    /// acne against the bezel) shimmers across the picture. Runtime instances only: no asset, scene or prefab is touched,
    /// and every renderer value is put back when the screen is released.
    /// </summary>
    public static class ScreenMatte
    {
        public sealed class State
        {
            public bool captured, applied;
            public float smooth, metal, specHl, envRefl;
            public bool receive;
            public ShadowCastingMode cast;
            public ReflectionProbeUsage probes;
        }

        static readonly int SmoothId = Shader.PropertyToID("_Smoothness");
        static readonly int MetalId = Shader.PropertyToID("_Metallic");
        static readonly int SpecHlId = Shader.PropertyToID("_SpecularHighlights");
        static readonly int EnvReflId = Shader.PropertyToID("_EnvironmentReflections");

        /// <summary>Apply (matte = true) or undo (false) on the live material instance and the screen renderer. Either may be null.</summary>
        public static void Set(State s, Material m, Renderer r, bool matte)
        {
            if (s == null) return;
            if (!s.captured)
            {
                if (r != null) { s.receive = r.receiveShadows; s.cast = r.shadowCastingMode; s.probes = r.reflectionProbeUsage; }
                if (m != null)
                {
                    s.smooth = m.HasProperty(SmoothId) ? m.GetFloat(SmoothId) : 0f;
                    s.metal = m.HasProperty(MetalId) ? m.GetFloat(MetalId) : 0f;
                    s.specHl = m.HasProperty(SpecHlId) ? m.GetFloat(SpecHlId) : 1f;
                    s.envRefl = m.HasProperty(EnvReflId) ? m.GetFloat(EnvReflId) : 1f;
                }
                s.captured = true;
            }
            if (matte == s.applied) return;
            s.applied = matte;
            if (r != null)
            {
                r.receiveShadows = matte ? false : s.receive;
                r.shadowCastingMode = matte ? ShadowCastingMode.Off : s.cast;
                r.reflectionProbeUsage = matte ? ReflectionProbeUsage.Off : s.probes;
            }
            if (m == null) return;
            if (m.HasProperty(SmoothId)) m.SetFloat(SmoothId, matte ? 0f : s.smooth);
            if (m.HasProperty(MetalId)) m.SetFloat(MetalId, matte ? 0f : s.metal);
            if (m.HasProperty(SpecHlId)) m.SetFloat(SpecHlId, matte ? 0f : s.specHl);
            if (m.HasProperty(EnvReflId)) m.SetFloat(EnvReflId, matte ? 0f : s.envRefl);
            if (matte) { m.EnableKeyword("_SPECULARHIGHLIGHTS_OFF"); m.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF"); }
            else
            {
                if (s.specHl > 0.5f) m.DisableKeyword("_SPECULARHIGHLIGHTS_OFF");
                if (s.envRefl > 0.5f) m.DisableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            }
        }
    }
}
