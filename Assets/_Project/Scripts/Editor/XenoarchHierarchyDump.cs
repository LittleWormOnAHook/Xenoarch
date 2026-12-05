using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Read-only hierarchy dump (never saves scenes). Drop Temp/xenoarch_hier.trigger to write
    /// Logs/xenoarch_hierarchy_dump.txt with Airlock/Door objects in the open scene.
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchHierarchyDump
    {
        const string Trigger = "Temp/xenoarch_hier.trigger";
        const string LogPath = "Logs/xenoarch_hierarchy_dump.txt";

        static XenoarchHierarchyDump() => EditorApplication.update += Poll;
        static double _next;

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 0.5;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
            if (!File.Exists(Trigger)) return;
            File.Delete(Trigger);
            Dump();
        }

        static void Dump()
        {
            var sb = new StringBuilder();
            var scene = EditorSceneManager.GetActiveScene();
            sb.AppendLine($"active={scene.name} path={scene.path} dirty={scene.isDirty} loaded={scene.isLoaded}");
            sb.AppendLine($"time={System.DateTime.Now:o}");
            int n = 0;
            foreach (var root in scene.GetRootGameObjects())
                Walk(root.transform, sb, ref n, 0, force: false);
            sb.AppendLine($"matched={n}");
            Directory.CreateDirectory("Logs");
            File.WriteAllText(LogPath, sb.ToString());
            Debug.Log($"[Xenoarch] Hierarchy dump: {n} matching object(s) -> {LogPath} (scene dirty={scene.isDirty}, not saved)");
        }

        static bool Interesting(Transform t)
        {
            string n = t.name;
            if (n.IndexOf("Airlock", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (n.IndexOf("Door", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (n.IndexOf("Hatch", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            var types = new[] { "ShipAirlockInteractable", "XenoarchDoor", "DoorDoubleSlide", "DoorDoubleRotate", "SceneTravelInteractable" };
            foreach (var c in t.GetComponents<Component>())
            {
                if (c == null) continue;
                string tn = c.GetType().Name;
                foreach (var typ in types) if (tn == typ) return true;
            }
            return false;
        }

        static void Walk(Transform t, StringBuilder sb, ref int n, int depth, bool force)
        {
            bool hit = Interesting(t);
            if (hit || force)
            {
                n++;
                Write(t, sb, depth);
            }
            bool children = hit || force;
            for (int i = 0; i < t.childCount; i++)
                Walk(t.GetChild(i), sb, ref n, depth + 1, children);
        }

        static void Write(Transform t, StringBuilder sb, int depth)
        {
            var go = t.gameObject;
            var prefab = PrefabUtility.GetCorrespondingObjectFromSource(go);
            var type = PrefabUtility.GetPrefabAssetType(go);
            string indent = new string(' ', depth * 2);
            sb.Append($"{indent}- {PathOf(t)} active={go.activeSelf} inH={go.activeInHierarchy} layer={go.layer}");
            if (prefab != null) sb.Append($" prefab={prefab.name} type={type}");
            sb.AppendLine();
            sb.AppendLine($"{indent}  pos={t.position:F3} local={t.localPosition:F3} scale={t.localScale:F3} rot={t.localEulerAngles:F1}");
            foreach (var c in go.GetComponents<Component>())
            {
                if (c == null) { sb.AppendLine($"{indent}  comp=<missing>"); continue; }
                if (c is Transform) continue;
                sb.Append($"{indent}  comp={c.GetType().FullName}");
                if (c is Behaviour b) sb.Append($" enabled={b.enabled}");
                var anim = c as Animator;
                if (anim != null)
                {
                    string cn = anim.runtimeAnimatorController != null ? anim.runtimeAnimatorController.name : "none";
                    int clips = anim.runtimeAnimatorController != null && anim.runtimeAnimatorController.animationClips != null
                        ? anim.runtimeAnimatorController.animationClips.Length : 0;
                    sb.Append($" controller={cn} clips={clips}");
                }
                sb.AppendLine();
            }
        }

        static string PathOf(Transform t)
        {
            var s = t.name;
            while (t.parent != null) { t = t.parent; s = t.name + "/" + s; }
            return s;
        }
    }
}
