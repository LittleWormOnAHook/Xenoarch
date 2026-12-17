// Planet Forge native demo copy - standalone build trigger (Priority Zero, 2026-12-14). Editor-only.
// Armed ONLY by Temp/pfdemo_build.trigger. Refuses to run in / while entering Play Mode or while compiling.
// Builds ONLY the copied demo scene to A:\Xenoarch\Builds\PlanetForgeNativeDemo\ as a Windows x64 development build using an explicit
// scene list. Does not touch EditorBuildSettings, does not switch the active build target, changes no Player settings,
// opens no scene and launches nothing. Result is written to Logs/pf_demo_build.txt.
using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PlanetForgeNativeDemo.EditorTools
{
    [InitializeOnLoad]
    static class PfDemoBuild
    {
        const string Trigger = "Temp/pfdemo_build.trigger";
        const string ScenePath = "Assets/_Project/Experimental/PlanetForgeNativeDemo/PlanetForgeNativeDemo_AlytharSurface.unity";
        const string OutDir = @"A:\Xenoarch\Builds\PlanetForgeNativeDemo";
        const string OutExe = OutDir + @"\PlanetForgeNativeDemo.exe";
        const string LogFile = "Logs/pf_demo_build.txt";

        static PfDemoBuild() { EditorApplication.update += Tick; }

        static void Log(string s) { try { Directory.CreateDirectory("Logs"); File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + s + "\n"); } catch { } }

        static void Tick()
        {
            if (!File.Exists(Trigger)) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isPlaying || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            File.Delete(Trigger);
            RunBuild();
        }

        [MenuItem("Tools/PF Native Demo/Build Standalone (Development)")]
        static void MenuBuild() { if (!EditorApplication.isPlaying && !EditorApplication.isCompiling) RunBuild(); }

        static void RunBuild()
        {
            try
            {
                // Building makes Unity ask to save modified open scenes (a modal that blocks the Editor). Never trigger that: refuse instead.
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var sc = SceneManager.GetSceneAt(i);
                    if (sc.isLoaded && sc.isDirty) { Log("ABORT: open scene '" + sc.name + "' has unsaved changes; building would raise a modal 'Scene(s) Have Been Modified' prompt. Save or discard it yourself first."); return; }
                }
                if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
                { Log("ABORT: active build target is " + EditorUserBuildSettings.activeBuildTarget + " (not StandaloneWindows64); not switching it."); return; }
                if (!File.Exists(ScenePath)) { Log("ABORT: scene missing " + ScenePath); return; }
                Directory.CreateDirectory(OutDir);
                var opts = new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    locationPathName = OutExe,
                    target = BuildTarget.StandaloneWindows64,
                    targetGroup = BuildTargetGroup.Standalone,
                    options = BuildOptions.Development
                };
                Log("build starting (scene list: " + ScenePath + ")");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                BuildReport rep = BuildPipeline.BuildPlayer(opts);
                var sum = rep.summary;
                var sb = new StringBuilder();
                sb.Append("build finished: result=" + sum.result + " errors=" + sum.totalErrors + " warnings=" + sum.totalWarnings + " size_MB=" + (sum.totalSize / 1048576.0).ToString("0.0") + " time_s=" + sw.Elapsed.TotalSeconds.ToString("0") + " output=" + sum.outputPath);
                Log(sb.ToString());
                foreach (var step in rep.steps)
                    foreach (var m in step.messages)
                        if (m.type == LogType.Error || m.type == LogType.Exception) Log("  [" + step.name + "] " + m.content);
            }
            catch (Exception e) { Log("EXCEPTION " + e); }
        }
    }
}