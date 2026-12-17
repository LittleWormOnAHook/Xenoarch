// PFFoundation Phase 3 (2026-12-15, worktree only): lets tooling build the PFF3 standalone player from the editor Anthony has
// open on A:\Xenoarch_PF without batchmode. Triggers (files in Temp/): pff3_scripts.trigger (scripts-only rebuild),
// pff3_full.trigger (full development build), pff3_copyscenes.trigger (PFF3_* scene copies via AssetDatabase.CopyAsset).
// Refuses (and keeps the trigger) while playing, compiling, importing, building, or while ANY open scene is dirty, so no save
// dialog can appear. Never opens, switches or saves scenes. Output: Builds/PFF3/PFF.exe (Phase 2 Builds/PFF is left as is).
// Results: Logs/pff3_build.txt.
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation.Editor
{
    [InitializeOnLoad]
    static class PffBuildTrigger
    {
        const string Scripts = "Temp/pff3_scripts.trigger", Full = "Temp/pff3_full.trigger", Copy = "Temp/pff3_copyscenes.trigger", Log = "Logs/pff3_build.txt";
        public const string Out = "Builds/PFF3/PFF.exe";
        static double _next; static string _lastRefusal;
        static PffBuildTrigger() { EditorApplication.update += Poll; }

        static void Write(string s) { try { File.AppendAllText(Log, System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + s + "\n"); } catch { } }

        public static string[] ScenePaths3()
        {
            var l = new List<string>(PffSetup.ScenePaths());
            const string dir = "Assets/_Project/Experimental/PFFoundation/Scenes/";
            foreach (var f in Directory.GetFiles(dir, "PFF3_*.unity")) l.Add(dir + Path.GetFileName(f));
            return l.ToArray();
        }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 2.0;
            bool s = File.Exists(Scripts), f = File.Exists(Full), c = File.Exists(Copy);
            if (!s && !f && !c) return;
            string why = null;
            if (EditorApplication.isPlayingOrWillChangePlaymode) why = "playing";
            else if (EditorApplication.isCompiling) why = "compiling";
            else if (EditorApplication.isUpdating) why = "importing";
            else if (BuildPipeline.isBuildingPlayer) why = "already building";
            else for (int i = 0; i < EditorSceneManager.sceneCount; i++) { var sc = EditorSceneManager.GetSceneAt(i); if (sc.isDirty) { why = "dirty scene " + sc.path; break; } }
            if (why != null) { if (why != _lastRefusal) Write("waiting: " + why); _lastRefusal = why; return; }
            _lastRefusal = null;
            if (c) { File.Delete(Copy); PffSetup3.CopyScenes(Write); return; }
            bool scriptsOnly = !f; File.Delete(Scripts); if (f) File.Delete(Full);
            var opt = new BuildPlayerOptions { scenes = ScenePaths3(), locationPathName = Out, target = BuildTarget.StandaloneWindows64, options = BuildOptions.Development | (scriptsOnly ? BuildOptions.BuildScriptsOnly : BuildOptions.None) };
            Write("build start " + (scriptsOnly ? "scripts-only" : "full") + " scenes=" + opt.scenes.Length);
            var r = BuildPipeline.BuildPlayer(opt);
            Write("build " + r.summary.result + " time=" + r.summary.totalTime + " errors=" + r.summary.totalErrors + " warnings=" + r.summary.totalWarnings + " size=" + r.summary.totalSize);
            foreach (var st in r.steps) foreach (var m in st.messages) if (m.type == LogType.Warning || m.type == LogType.Error) Write("  " + m.type + ": " + m.content.Replace("\n", " | "));
        }
    }
}

