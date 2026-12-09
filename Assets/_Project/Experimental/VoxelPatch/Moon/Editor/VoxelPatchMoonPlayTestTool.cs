using System;
using System.IO;
using System.Text;
using DMI.Xenoarch.Experimental.VoxelPatch.Moon;
using UnityEditor;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon.EditorTools
{
    /// <summary>
    /// Trigger file Temp/xenoarch_moonplay.trigger containing "status" (reports the open scenes and whether they are dirty) or "run"
    /// (enters Play for the short automated check in <see cref="VoxelPatchMoonPlayTest"/>, only if VoxelPatch_TonysMoon is the single open scene and
    /// is clean; it never saves anything). Refuses while Playing, compiling or updating.
    /// </summary>
    [InitializeOnLoad]
    static class VoxelPatchMoonPlayTestTool
    {
        public const string Trigger = "Temp/xenoarch_moonplay.trigger";
        static double _next;
        static VoxelPatchMoonPlayTestTool() { EditorApplication.update += Poll; }
        static bool Busy => EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer;

        static void Result(string line)
        {
            Directory.CreateDirectory("Logs/VoxelPatch");
            File.WriteAllText("Logs/VoxelPatch/last_result.txt", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}\n");
        }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (Busy || !File.Exists(Trigger)) return;
            string what = "";
            try { what = File.ReadAllText(Trigger).Trim().ToLowerInvariant(); File.Delete(Trigger); } catch { return; }
            var sb = new StringBuilder();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                sb.Append(" [").Append(s.path).Append(s.isDirty ? " DIRTY" : " clean").Append(i == 0 ? "" : "").Append(']');
            }
            var active = SceneManager.GetActiveScene();
            string state = $"scenes{sb} active '{active.path}'";
            if (what == "status") { Result("MOONPLAY status: " + state); return; }
            if (what != "run") return;
            if (SceneManager.sceneCount != 1 || active.path != VoxelPatchMoonTool.ScenePath || active.isDirty)
            {
                Result("MOONPLAY REFUSED: " + state + " (needs VoxelPatch_TonysMoon as the only open scene, clean)");
                return;
            }
            File.WriteAllText(VoxelPatchMoonPlayTest.FlagPath, "1");
            Result("MOONPLAY entering Play: " + state);
            EditorApplication.EnterPlaymode();
        }
    }
}
