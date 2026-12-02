using System;
using UnityEngine;

namespace DMI.Xenoarch.Core
{
    /// <summary>
    /// t776: URP's AdditionalLightsShadowCasterPass calls Debug.Log ("Reduced additional punctual light shadows
    /// resolution by 2 to make N shadow maps fit in the 2048x2048 shadow atlas...") every time the number of shadowed
    /// spot / point lights in view changes. Walking around Mark_1 (5–8 shadowed lights) fired it ~3×/s; in the Editor each
    /// one pays for a full managed stack-trace capture plus a Console repaint, rendered from the IMGUI/UIElements repaint
    /// (which is why Editor.log showed UIElements.UIR.UIRenderDevice:EvaluateChain frames under it — they were not
    /// exceptions). This wraps the default log handler and drops only that one URP info message (the first is let through
    /// once per session so the atlas pressure stays visible). Everything else is forwarded unchanged.
    /// </summary>
    public sealed class LogNoiseFilter : ILogHandler
    {
        const string ShadowAtlasPrefix = "Reduced additional punctual light shadows resolution";

        readonly ILogHandler _inner;
        bool _shadowNoted;
        int _dropped;

        static LogNoiseFilter s_installed;

        LogNoiseFilter(ILogHandler inner) { _inner = inner; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Install()
        {
            var logger = Debug.unityLogger;
            if (logger.logHandler is LogNoiseFilter) return;
            s_installed = new LogNoiseFilter(logger.logHandler);
            logger.logHandler = s_installed;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeChanged;
#endif
        }

#if UNITY_EDITOR
        // Domain reload is off: hand the Editor its own handler back when Play Mode ends.
        static void OnPlayModeChanged(UnityEditor.PlayModeStateChange s)
        {
            if (s != UnityEditor.PlayModeStateChange.EnteredEditMode) return;
            var f = s_installed;
            if (f != null && ReferenceEquals(Debug.unityLogger.logHandler, f))
            {
                Debug.unityLogger.logHandler = f._inner;
                if (f._dropped > 0) f._inner.LogFormat(LogType.Log, null, "{0}", $"[Xenoarch] Log filter: suppressed {f._dropped} repeat URP shadow-atlas messages this session.");
            }
            s_installed = null;
        }
#endif

        public void LogFormat(LogType logType, UnityEngine.Object context, string format, params object[] args)
        {
            if (logType == LogType.Log && IsShadowAtlasNoise(format, args))
            {
                if (_shadowNoted) { _dropped++; return; }
                _shadowNoted = true;
            }
            _inner.LogFormat(logType, context, format, args);
        }

        public void LogException(Exception exception, UnityEngine.Object context) => _inner.LogException(exception, context);

        static bool IsShadowAtlasNoise(string format, object[] args)
        {
            if (format != null && format.StartsWith(ShadowAtlasPrefix, StringComparison.Ordinal)) return true;
            if (args != null && args.Length > 0 && args[0] is string s && s.StartsWith(ShadowAtlasPrefix, StringComparison.Ordinal)) return true;
            return false;
        }
    }
}
