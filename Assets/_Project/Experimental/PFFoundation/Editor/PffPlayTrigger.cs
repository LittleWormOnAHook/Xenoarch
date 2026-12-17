// PFFoundation Phase 3 (2026-12-15, worktree only): editor Play Mode test runner for the A:\Xenoarch_PF editor
// (Anthony asked at 4:16 PM ET to move routine testing to editor Play Mode in this worktree).
// Temp/pff3_play.trigger: line 1 = scene asset path to play (via EditorSceneManager.playModeStartScene - the open scene is NOT
// switched or saved), line 2 = -pff- args (written to Temp/pff3_play_args.txt for PffArgs, deleted when Play ends).
// Refuses while playing, compiling, importing, building, or while ANY open scene is dirty (so no save dialog can appear).
// Temp/pff3_stop.trigger leaves Play mode. Log: Logs/pff3_play.txt.
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace DMI.Xenoarch.Experimental.PFFoundation.Editor
{
    [InitializeOnLoad]
    static class PffPlayTrigger
    {
        const string Play = "Temp/pff3_play.trigger", Stop = "Temp/pff3_stop.trigger", Args = "Temp/pff3_play_args.txt", Log = "Logs/pff3_play.txt";
        static double _next; static string _last;

        static PffPlayTrigger()
        {
            EditorApplication.update += Poll;
            EditorApplication.playModeStateChanged += s =>
            {
                if (!File.Exists(Args) && EditorSceneManager.playModeStartScene == null) return; // not one of our runs
                W("state " + s);
                if (s == PlayModeStateChange.EnteredEditMode) { EditorSceneManager.playModeStartScene = null; try { File.Delete(Args); } catch { } }
            };
        }

        static void W(string s) { try { File.AppendAllText(Log, System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + s + "\n"); } catch { } }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (File.Exists(Stop)) { File.Delete(Stop); if (EditorApplication.isPlaying) { W("stop requested"); EditorApplication.isPlaying = false; } return; }
            if (!File.Exists(Play)) return;
            string why = null;
            if (EditorApplication.isPlayingOrWillChangePlaymode) why = "playing";
            else if (EditorApplication.isCompiling) why = "compiling";
            else if (EditorApplication.isUpdating) why = "importing";
            else if (BuildPipeline.isBuildingPlayer) why = "building";
            else for (int i = 0; i < EditorSceneManager.sceneCount; i++) { var sc = EditorSceneManager.GetSceneAt(i); if (sc.isDirty) { why = "dirty scene " + sc.path; break; } }
            if (why != null) { if (why != _last) W("waiting: " + why); _last = why; return; }
            _last = null;
            var lines = File.ReadAllLines(Play); File.Delete(Play);
            var path = lines.Length > 0 ? lines[0].Trim() : "";
            var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
            if (scene == null) { W("refused: scene not found " + path); return; }
            File.WriteAllText(Args, lines.Length > 1 ? lines[1] : "");
            EditorSceneManager.playModeStartScene = scene;
            W("enter play " + path + " | " + (lines.Length > 1 ? lines[1] : ""));
            W("start scene asset '" + scene.name + "' guid " + AssetDatabase.AssetPathToGUID(path) + " -> path " + AssetDatabase.GetAssetPath(scene) + " | open scene " + EditorSceneManager.GetActiveScene().path);
            EditorApplication.isPlaying = true;
        }
    }
}
