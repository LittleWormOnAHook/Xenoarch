using System.IO;
using DMI.Xenoarch.SpaceFlight;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>Menu for the space-view warmup: PSO trace recording (GraphicsStateCollection) and the ShaderVariantCollection fallback.
    /// Creates files only under Assets/_Project/Resources/Shaders; never touches scenes or prefabs.</summary>
    static class XenoarchSpaceWarmupMenu
    {
        const string TracePref = "xa.space.psoTrace";
        const string Root = "Tools/Xenoarch/Rendering/";
        const string SvcPath = "Assets/_Project/Resources/Shaders/XenoarchSpaceVariants.shadervariants";

        [MenuItem(Root + "Record Space PSO Trace")]
        static void ToggleTrace()
        {
            bool on = !EditorPrefs.GetBool(TracePref, false);
            EditorPrefs.SetBool(TracePref, on);
            Debug.Log(on
                ? "[SpaceWarm] PSO trace recording ON for the next Play session. Press Play, play through 1P / 3P / boost / sublight / FTL / shuttle, then stop Play (or use 'Save Space PSO Trace Now'). The file lands in Assets/_Project/Resources/Shaders/XenoarchSpaceViews_<GraphicsAPI>.graphicsstate."
                : "[SpaceWarm] PSO trace recording OFF.");
        }

        [MenuItem(Root + "Record Space PSO Trace", true)]
        static bool ToggleTraceValidate() { Menu.SetChecked(Root + "Record Space PSO Trace", EditorPrefs.GetBool(TracePref, false)); return true; }

        [MenuItem(Root + "Save Space PSO Trace Now (Play mode)")]
        static void SaveNow()
        {
            if (!Application.isPlaying) { Debug.Log("[SpaceWarm] Enter Play with 'Record Space PSO Trace' ticked first."); return; }
            string p = SpaceViewWarmup.SaveTraceNow();
            if (p == null) Debug.Log("[SpaceWarm] Not tracing. Tick 'Record Space PSO Trace', stop Play, and press Play again (tracing starts at boot).");
        }

        [MenuItem(Root + "Clear Tracked Shader Variants (SVC fallback)")]
        static void ClearSvc() { CallShaderUtil("ClearCurrentShaderVariantCollection"); Debug.Log("[SpaceWarm] Cleared the Editor's tracked shader variants. Play through 1P/3P, then 'Save Tracked Shader Variants'."); }

        [MenuItem(Root + "Save Tracked Shader Variants (SVC fallback)")]
        static void SaveSvc()
        {
            Directory.CreateDirectory("Assets/_Project/Resources/Shaders");
            if (!CallShaderUtil("SaveCurrentShaderVariantCollection", SvcPath)) return;
            AssetDatabase.ImportAsset(SvcPath, ImportAssetOptions.ForceUpdate);
            Debug.Log("[SpaceWarm] Saved tracked variants to " + SvcPath + " (used as the fallback when no .graphicsstate exists for the graphics API).");
        }
        // These are internal in UnityEditor.ShaderUtil (the Graphics Settings 'Save to asset' button uses them), so call by reflection.
        static bool CallShaderUtil(string method, params object[] args)
        {
            var m = typeof(ShaderUtil).GetMethod(method, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (m == null) { Debug.LogWarning("[SpaceWarm] ShaderUtil." + method + " not found in this Unity version. Use Project Settings > Graphics > Shader Preloading > Save to asset instead."); return false; }
            m.Invoke(null, args);
            return true;
        }
    }
}
