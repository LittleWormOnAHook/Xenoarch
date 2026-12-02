using System.IO;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Authorized short lighting playtest (t798). Armed only by Temp/xenoarch_lighting_playtest.trigger: sets the SessionState
    /// key read by the runtime XenoarchDevLightingRun and enters Play (normal Bootstrap start, the open scene is not saved).
    /// The runtime side lands on Tony's Moon, logs the landed lighting report and the Scene view state, and stops Play via
    /// Temp/xenoarch_stopplay.trigger. A 300 s safety limit stops Play if anything hangs.
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchLightingPlaytest
    {
        public const string Trigger = "Temp/xenoarch_lighting_playtest.trigger";
        const string Key = "Xenoarch.DevLighting";
        const string ArmedAtKey = "Xenoarch.DevLighting.ArmedAt";
        const double MaxSeconds = 300.0;

        static XenoarchLightingPlaytest() { EditorApplication.update += Poll; }

        static void Poll()
        {
            float armedAt = SessionState.GetFloat(ArmedAtKey, -1f);
            if (armedAt >= 0f)
            {
                if (!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isPlaying && EditorApplication.timeSinceStartup - armedAt > 20.0)
                    SessionState.EraseFloat(ArmedAtKey);   // finished (Play exited)
                else if (EditorApplication.isPlaying && EditorApplication.timeSinceStartup - armedAt > MaxSeconds)
                {
                    SessionState.EraseFloat(ArmedAtKey);
                    Debug.LogWarning("[DevLighting] safety limit reached; leaving Play.");
                    EditorApplication.isPlaying = false;
                }
                return;
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (!File.Exists(Trigger)) return;
            File.Delete(Trigger);
            SessionState.SetString(Key, "1");
            SessionState.SetFloat(ArmedAtKey, (float)EditorApplication.timeSinceStartup);
            Debug.Log("[DevLighting] entering Play for the lighting playtest (no scene save).");
            EditorApplication.isPlaying = true;
        }
    }
}