using UnityEngine;

namespace DMI.Xenoarch.Scenes
{
    /// <summary>
    /// litconvert 2026-12-08: the one shader for code-made lit materials. Returns "Xenoarch/Lit Detail Full" (a superset of
    /// URP Lit: same property names and defaults, extra detail/tint/wear inputs default to neutral and are keyword-gated),
    /// or URP Lit if LDF is missing or unsupported on this device. LDF is always in builds: shipped materials use it and
    /// Resources/Shaders/XenoarchVariants.shadervariants lists its plain and _EMISSION variants (see XenoarchShaderWarmup).
    /// </summary>
    public static class XenoarchLitShader
    {
        public const string Name = "Xenoarch/Lit Detail Full";
        public const string FallbackName = "Universal Render Pipeline/Lit";
        static Shader _shader;
        static bool _warned;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _shader = null; _warned = false; }

        /// <summary>Lit Detail Full, else URP Lit, else null (callers keep their own further fallbacks).</summary>
        public static Shader Find()
        {
            if (_shader != null) return _shader;
            var s = Shader.Find(Name);
            if (s == null || !s.isSupported)
            {
                var f = Shader.Find(FallbackName);
                if (!_warned)
                {
                    _warned = true;
                    Debug.LogWarning($"[XenoarchLitShader] '{Name}' {(s == null ? "not found" : "unsupported")}; using '{FallbackName}'{(f == null ? " (also missing)" : "")}.");
                }
                if (f != null) s = f;
            }
            _shader = s;
            return s;
        }
    }
}
