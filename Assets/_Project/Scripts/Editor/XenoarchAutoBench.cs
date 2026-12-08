using System.IO;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Hands-off Space PSO trace + benchmark run (t1215u). Armed only by Temp/xenoarch_autobench.trigger (content "record" or
    /// "verify"; empty = record) or Tools > Xenoarch > Rendering > Auto Bench. "record" turns on the Record Space PSO Trace pref for
    /// this one Play session and restores it afterwards. Enters Play without saving the open scene; the runtime side
    /// (XenoarchDevAutoBench) stops Play itself. A 480 s safety limit leaves Play if anything hangs.
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchAutoBench
    {
        public const string Trigger = "Temp/xenoarch_autobench.trigger";
        const string Key = "Xenoarch.DevAutoBench";
        const string ArmedAtKey = "Xenoarch.DevAutoBench.ArmedAt";
        const string PrefBackupKey = "Xenoarch.DevAutoBench.TracePrefBefore";
        const string TracePref = "xa.space.psoTrace";
        const double MaxSeconds = 480.0;

        static XenoarchAutoBench() { EditorApplication.update += Poll; }

        [MenuItem("Tools/Xenoarch/Rendering/Auto Bench (record trace + benchmark)")]
        static void MenuRecord() => Arm("record");
        [MenuItem("Tools/Xenoarch/Rendering/Auto Bench (verify, no trace)")]
        static void MenuVerify() => Arm("verify");

        static void Poll()
        {
            float armedAt = SessionState.GetFloat(ArmedAtKey, -1f);
            if (armedAt >= 0f)
            {
                if (!EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isPlaying && EditorApplication.timeSinceStartup - armedAt > 20.0)
                {
                    SessionState.EraseFloat(ArmedAtKey);
                    RestorePref();
                    Debug.Log("[AutoBench] finished; Play exited.");
                }
                else if (EditorApplication.isPlaying && EditorApplication.timeSinceStartup - armedAt > MaxSeconds)
                {
                    Debug.LogWarning("[AutoBench] safety limit reached; leaving Play.");
                    EditorApplication.isPlaying = false;
                }
                return;
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (File.Exists(BuildTrigger)) { File.Delete(BuildTrigger); DevBenchBuild(); return; }
            if (!File.Exists(Trigger)) return;
            string mode = "record";
            try { var t = File.ReadAllText(Trigger).Trim().ToLowerInvariant(); if (t.Length == 0) return; /* file still being written */ if (t == "verify") mode = "verify"; } catch { return; }
            File.Delete(Trigger);
            Arm(mode);
        }

        // t1225u: Windows64 Development player for the autobench (-xenoautobench). Explicit options only: the saved build
        // settings are not changed and no scene is saved (the build uses the scenes on disk). No profiler autoconnect.
        public const string BuildTrigger = "Temp/xenoarch_devbuild.trigger";
        static void DevBenchBuild()
        {
            // Bench route scenes only (boot, menu, ship): Digger's build processor needs every build scene open in the Editor,
            // so the missing ones are opened additively for the build and closed again afterwards (never saved).
            var want = new System.Collections.Generic.HashSet<string> { "Bootstrap", "MainMenu", "Ship_Starter" };
            var scenes = new System.Collections.Generic.List<string>();
            foreach (var s in EditorBuildSettings.scenes) if (s.enabled && want.Contains(Path.GetFileNameWithoutExtension(s.path))) scenes.Add(s.path);
            var opened = new System.Collections.Generic.List<UnityEngine.SceneManagement.Scene>();
            foreach (var path in scenes)
            {
                var sc = UnityEditor.SceneManagement.EditorSceneManager.GetSceneByPath(path);
                if (!sc.IsValid() || !sc.isLoaded) opened.Add(UnityEditor.SceneManagement.EditorSceneManager.OpenScene(path, UnityEditor.SceneManagement.OpenSceneMode.Additive));
            }
            string exe = Path.GetFullPath("_AgentBuilds/DevBench/Xenoarch.exe");
            var o = new BuildPlayerOptions
            {
                scenes = scenes.ToArray(), locationPathName = exe,
                target = BuildTarget.StandaloneWindows64, targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.Development
            };
            var sb = new System.Text.StringBuilder();
            try
            {
                var r = BuildPipeline.BuildPlayer(o);
                var sm = r.summary;
                sb.AppendLine($"result={sm.result} errors={sm.totalErrors} warnings={sm.totalWarnings} time={sm.totalTime} size={sm.totalSize} exe={exe}");
                foreach (var st in r.steps) foreach (var m in st.messages) if (m.type == LogType.Error || m.type == LogType.Exception) sb.AppendLine("ERR " + m.content);
            }
            catch (System.Exception e) { sb.AppendLine("EXCEPTION " + e); }
            foreach (var sc in opened) if (sc.IsValid()) UnityEditor.SceneManagement.EditorSceneManager.CloseScene(sc, true);
            sb.AppendLine("scenes: " + string.Join(", ", scenes) + " (opened additively for the build and closed: " + opened.Count + ")");
            File.WriteAllText("Logs/xenoarch_devbuild.txt", sb.ToString());
            Debug.Log("[AutoBench] dev build: " + sb);
        }

        static void Arm(string mode)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogWarning("[AutoBench] already in Play; not starting."); return; }
            SessionState.SetInt(PrefBackupKey, EditorPrefs.GetBool(TracePref, false) ? 1 : 0);
            EditorPrefs.SetBool(TracePref, mode == "record");
            SessionState.SetString(Key, mode);
            SessionState.SetFloat(ArmedAtKey, (float)EditorApplication.timeSinceStartup);
            Debug.Log("[AutoBench] entering Play (" + mode + ", trace pref " + (mode == "record") + "; no scene save).");
            EditorApplication.isPlaying = true;
        }

        static void RestorePref()
        {
            int before = SessionState.GetInt(PrefBackupKey, -1);
            if (before >= 0) { EditorPrefs.SetBool(TracePref, before == 1); SessionState.EraseInt(PrefBackupKey); }
        }
    }
}