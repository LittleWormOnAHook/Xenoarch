using System;
using System.IO;
using System.Linq;
using DMI.Xenoarch.Vehicles;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Grasshopper console screens: put the four screen renderers (Screen_A..Screen_D) on ship screen materials and add the
    /// RoverDisplays component to the prefab root. Prefab asset only (LoadPrefabContents / SaveAsPrefabAsset); never saves a scene,
    /// never edits the vendor / ship materials themselves.
    /// Trigger: Temp/xenoarch_roverdisplays.trigger  Log: Logs/xenoarch_roverdisplays.txt
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchRoverDisplaysSetup
    {
        const string Trigger = "Temp/xenoarch_roverdisplays.trigger";
        const string TriggerC = "Temp/xenoarch_roverdisplays_c.trigger";
        const string LogFile = "Logs/xenoarch_roverdisplays.txt";
        const string GrasshopperGuid = "73a3d6dceb2a6f747b43ee02c5144d36";
        const string ScreenDir = "Assets/_Project/Texure-Materials/Materials/Ship/Screens/";

        // A and D are the Computer_01-shaped faces (1.109), B and C the Rectangular-shaped faces (1.095).
        static readonly (string screen, string material)[] Plan =
        {
            (RoverDisplays.NameA, "Ship_Computer_01_DetailB"),
            (RoverDisplays.NameB, "Ship_Rectangular_Screen_C_DetailA"),
            (RoverDisplays.NameC, "Ship_Rectangular_Screen_C_DetailA"),
            (RoverDisplays.NameD, "Ship_Computer_01_DetailB"),
        };

        static XenoarchRoverDisplaysSetup() => EditorApplication.update += Poll;

        static double _next;
        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 0.5;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
            if (File.Exists(TriggerC))
            {
                File.Delete(TriggerC);
                try { RunScreenC(); }
                catch (Exception e) { Log("FAILED " + e); }
                return;
            }
            if (!File.Exists(Trigger)) return;
            File.Delete(Trigger);
            try { Run(); }
            catch (Exception e) { Log("FAILED " + e); }
        }

        /// <summary>Screen C is now a 3D wire map rendered at 5-10 Hz: set the local-map live refresh on the prefab component (0.5 s -> 0.15 s).</summary>
        public static void RunScreenC()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Log("abort: exit Play Mode first"); return; }
            string path = AssetDatabase.GUIDToAssetPath(GrasshopperGuid);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) { Log("abort: Grasshopper prefab not found for guid " + GrasshopperGuid); return; }
            GameObject contents = null;
            try
            {
                contents = PrefabUtility.LoadPrefabContents(path);
                var rd = contents.GetComponent<RoverDisplays>();
                if (rd == null) { Log("abort: no RoverDisplays on root (run the materials setup first)"); return; }
                Log($"screen C: localMapLiveSeconds {rd.localMapLiveSeconds:0.###} -> 0.15");
                rd.localMapLiveSeconds = 0.15f;
                PrefabUtility.SaveAsPrefabAsset(contents, path);
                Log("screen C: saved prefab asset");
            }
            finally
            {
                if (contents != null) PrefabUtility.UnloadPrefabContents(contents);
            }
            var sh = Resources.Load<Shader>("Shaders/Xenoarch_RoverMapWire");
            if (sh == null) Log("shader: Xenoarch/RoverMapWire not found in Resources/Shaders");
            else
            {
                var msgs = ShaderUtil.GetShaderMessages(sh);
                Log($"shader: {sh.name} supported={sh.isSupported} messages={msgs.Length}");
                foreach (var m in msgs) Log($"shader {m.severity}: {m.message} ({m.file}:{m.line})");
            }
            Log("done");
        }

        [MenuItem("Xenoarch/Setup/Rover: Screen Materials + RoverDisplays", priority = 65)]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Log("abort: exit Play Mode first"); return; }
            string path = AssetDatabase.GUIDToAssetPath(GrasshopperGuid);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) { Log("abort: Grasshopper prefab not found for guid " + GrasshopperGuid); return; }

            GameObject contents = null;
            try
            {
                contents = PrefabUtility.LoadPrefabContents(path);
                if (contents.GetComponent<RoverVehicle>() == null) { Log("abort: no RoverVehicle on prefab root"); return; }
                Log("start: " + path);

                var renderers = contents.GetComponentsInChildren<MeshRenderer>(true);
                foreach (var (screen, matName) in Plan)
                {
                    var r = renderers.FirstOrDefault(x => x.name == screen);
                    if (r == null) { Log("abort: renderer " + screen + " not found"); return; }
                    var mat = AssetDatabase.LoadAssetAtPath<Material>(ScreenDir + matName + ".mat");
                    if (mat == null) { Log("abort: material not found " + matName); return; }
                    var before = r.sharedMaterials.Select(m => m != null ? m.name : "null");
                    r.sharedMaterials = new[] { mat };
                    Log($"{screen}: [{string.Join(", ", before)}] -> {mat.name}");
                }

                var rd = contents.GetComponent<RoverDisplays>();
                if (rd == null) { rd = contents.AddComponent<RoverDisplays>(); Log("added RoverDisplays to root"); }
                else Log("RoverDisplays already on root");

                PrefabUtility.SaveAsPrefabAsset(contents, path);
                Log("saved prefab asset");
            }
            finally
            {
                if (contents != null) PrefabUtility.UnloadPrefabContents(contents);
            }

            // verify from the saved asset
            var saved = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (saved != null)
            {
                Log("verify: RoverDisplays on root = " + (saved.GetComponent<RoverDisplays>() != null));
                foreach (var (screen, _) in Plan)
                {
                    var r = saved.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault(x => x.name == screen);
                    Log("verify: " + screen + " material = " + (r != null && r.sharedMaterial != null ? r.sharedMaterial.name : "null"));
                }
            }
            Log("done");
        }

        static void Log(string s)
        {
            try
            {
                Directory.CreateDirectory("Logs");
                File.AppendAllText(LogFile, DateTime.Now.ToString("HH:mm:ss") + "  " + s + "\n");
            }
            catch { /* log only */ }
            Debug.Log("[RoverDisplaysSetup] " + s);
        }
    }
}
