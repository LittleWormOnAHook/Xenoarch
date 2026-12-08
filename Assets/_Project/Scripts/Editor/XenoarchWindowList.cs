using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>t1218u: lists open EditorWindows / views, their maximized state and memory. Trigger Temp/xenoarch_winlist.trigger.</summary>
    [InitializeOnLoad]
    static class XenoarchWindowList
    {
        const string Trigger = "Temp/xenoarch_winlist.trigger";
        static XenoarchWindowList() { EditorApplication.update += Poll; }
        static void Poll()
        {
            if (!File.Exists(Trigger)) return;
            File.Delete(Trigger);
            var sb = new StringBuilder();
            sb.AppendLine("playing=" + EditorApplication.isPlaying);
            var views = Resources.FindObjectsOfTypeAll<EditorWindow>();
            foreach (var w in views.OrderBy(v => v.GetType().FullName))
            {
                bool docked = false; string host = "";
                try { docked = w.docked; } catch { }
                try { host = w.rootVisualElement != null ? w.rootVisualElement.childCount.ToString() : ""; } catch { }
                sb.AppendLine($"{w.GetType().FullName} | title='{w.titleContent.text}' | pos={w.position} | docked={docked} | maximized={w.maximized} | hasFocus={w.hasFocus} | mem={Profiler.GetRuntimeMemorySizeLong(w) / 1024}KB");
            }
            var hv = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("UnityEditor.HostView")).FirstOrDefault(t => t != null);
            if (hv != null)
            {
                var m = hv.GetProperty("actualView", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                foreach (var h in Resources.FindObjectsOfTypeAll(hv))
                {
                    var av = m != null ? m.GetValue(h) as EditorWindow : null;
                    sb.AppendLine("HostView -> " + (av != null ? av.GetType().Name + " '" + av.titleContent.text + "'" : "null"));
                }
            }
            File.WriteAllText("Logs/xenoarch_winlist.txt", sb.ToString());
        }
    }
}