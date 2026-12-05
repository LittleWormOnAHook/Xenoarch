using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Tooling hook to inspect unsaved open-scene changes and to save them.
    /// Triggers (polled once a second, never in Play, never while compiling):
    ///   Temp/xenoarch_scenestatus.trigger  write Logs/xenoarch_savescenes.txt (no save)
    ///   Temp/xenoarch_savescenes.trigger   AssetDatabase.SaveAssets + EditorSceneManager.SaveOpenScenes
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchSaveOpenScenes
    {
        public const string StatusTrigger = "Temp/xenoarch_scenestatus.trigger";
        public const string SaveTrigger = "Temp/xenoarch_savescenes.trigger";
        public const string LogPath = "Logs/xenoarch_savescenes.txt";
        static double _next;

        static XenoarchSaveOpenScenes()
        {
            EditorApplication.update += Poll;
        }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (File.Exists(StatusTrigger))
            {
                File.Delete(StatusTrigger);
                Safe(WriteStatus);
            }
            else if (File.Exists(SaveTrigger))
            {
                File.Delete(SaveTrigger);
                Safe(SaveAll);
            }
        }

        static void Safe(Action a)
        {
            try { a(); }
            catch (Exception e) { Write("EXCEPTION: " + e); }
        }

        static void Write(string s)
        {
            try
            {
                Directory.CreateDirectory("Logs");
                if (!s.EndsWith("\n")) s += "\n";
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + s);
            }
            catch { /* tooling only */ }
        }

        static string PathOf(Transform t)
        {
            string p = t.name;
            while (t.parent != null)
            {
                t = t.parent;
                p = t.name + "/" + p;
            }
            return p;
        }

        static void WriteStatus()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"STATUS playing={EditorApplication.isPlaying} compiling={EditorApplication.isCompiling} updating={EditorApplication.isUpdating} undoGroup={Undo.GetCurrentGroup()} undoName={Undo.GetCurrentGroupName()}");
            int n = SceneManager.sceneCount;
            sb.AppendLine($"openScenes={n} active={SceneManager.GetActiveScene().path}");
            for (int i = 0; i < n; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                sb.AppendLine($"SCENE path={sc.path} name={sc.name} loaded={sc.isLoaded} dirty={sc.isDirty} roots={sc.rootCount}");
                if (!sc.isLoaded) continue;
                foreach (var root in sc.GetRootGameObjects())
                    sb.AppendLine($"  ROOT {root.name} active={root.activeSelf} pos={root.transform.position}");
            }

            int dirtyGo = 0, dirtyCmp = 0;
            for (int i = 0; i < n; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                if (!sc.isLoaded) continue;
                foreach (var root in sc.GetRootGameObjects())
                {
                    foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    {
                        var go = t.gameObject;
                        if (EditorUtility.IsDirty(go))
                        {
                            dirtyGo++;
                            sb.AppendLine($"  DIRTY GO {PathOf(t)}");
                        }
                        foreach (var c in go.GetComponents<Component>())
                        {
                            if (c != null && EditorUtility.IsDirty(c))
                            {
                                dirtyCmp++;
                                sb.AppendLine($"  DIRTY CMP {c.GetType().Name} on {PathOf(t)}");
                            }
                        }
                    }
                }
            }
            sb.AppendLine($"dirtyGameObjects={dirtyGo} dirtyComponents={dirtyCmp}");
            Write(sb.ToString());
        }

        static void SaveAll()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Write("SAVE skipped: Play mode.");
                return;
            }
            WriteStatus();
            AssetDatabase.SaveAssets();
            bool ok = EditorSceneManager.SaveOpenScenes();
            var sb = new StringBuilder();
            sb.AppendLine($"SAVE SaveAssets + SaveOpenScenes => {ok}");
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                sb.AppendLine($"  after path={sc.path} dirty={sc.isDirty}");
            }
            Write(sb.ToString());
        }
    }
}