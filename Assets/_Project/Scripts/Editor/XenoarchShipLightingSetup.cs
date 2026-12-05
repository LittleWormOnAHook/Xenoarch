using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// ZEN-138 ship lighting plan (approved by Anthony, Dec 5 2026; see /workspace/ship-lighting/AUDIT.md section 6).
    /// Edits Light components on Mark_1_StandMode.prefab only (plus 5 added fill lights under XA_LightFills).
    /// Never writes Ship_Starter.unity, except the approved bake step which saves the scene's lighting-data reference.
    /// Triggers (polled once a second, never in Play):
    ///   Temp/shiplighting_apply.trigger   apply the plan to the prefab (backup in Temp/lighting/)
    ///   Temp/shiplighting_prebake.trigger write GI-static / lightmap size estimate only
    ///   Temp/shiplighting_bake.trigger    pre-checks, then Lightmapping.BakeAsync for the loaded Ship_Starter
    /// Report: Logs/xenoarch_shiplighting.txt
    /// </summary>
    [InitializeOnLoad]
    public static class XenoarchShipLightingSetup
    {
        const string PrefabPath = "Assets/_Project/Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab";
        const string ScenePath = "Assets/_Project/Scenes/Ship_Starter.unity";
        const string ApplyTrigger = "Temp/shiplighting_apply.trigger";
        const string PrebakeTrigger = "Temp/shiplighting_prebake.trigger";
        const string BakeTrigger = "Temp/shiplighting_bake.trigger";
        const string SaveTrigger = "Temp/shiplighting_savescene.trigger";
        const string RestoreTrigger = "Temp/shiplighting_restore.trigger";
        const string DirtyTrigger = "Temp/shiplighting_dirty.trigger";
        const string SaveRestoreTrigger = "Temp/shiplighting_savegrass.trigger";
        const string BakeState = "Temp/shiplighting_bake.state";
        const string Report = "Logs/xenoarch_shiplighting.txt";
        const string BackupDir = "Temp/lighting";
        // Bake guard rails: refuse when the estimate is huge or almost nothing is GI-static.
        const int MinGiStatic = 50;
        const double MaxEstLightmaps1K = 80;

        static double _next;
        static bool _baking;
        static DateTime _bakeStart;

        struct E
        {
            public int id; public string path; public Vector3 pos; public float expI, I, R, spot, inner; public int lm, shadow; public bool white, disable;
            public E(int id, string path, float x, float y, float z, float expI, float I, float R, float spot, float inner, int lm, int shadow, bool white, bool disable)
            { this.id = id; this.path = path; pos = new Vector3(x, y, z); this.expI = expI; this.I = I; this.R = R; this.spot = spot; this.inner = inner; this.lm = lm; this.shadow = shadow; this.white = white; this.disable = disable; }
        }

        // id = scene-instance light id from AUDIT.md appendix A. pos = world position (prefab root keeps its authored transform).
        // lm: 1 Mixed, 2 Baked, 4 Realtime, -1 unchanged. shadow: 0 None, 1 Hard, 2 Soft, -1 unchanged. NaN = unchanged.
        static readonly E[] Edits =
        {
            new E(0, "Equipment/P_Light_Exterior_02 (1)/P_Light_Exterior_01/Light_Exterior_01/Light_Support/Spotlight_A", 3.617f, -3.357f, -36.053f, 21.14f, 6.0f, 10.0f, 110.0f, 50.0f, -1, -1, false, false),
            new E(1, "Equipment/P_Light_Exterior_02 (1)/P_Light_Exterior_01/Light_Exterior_01/Light_Support/Spotlight_B", 2.644f, -3.357f, -35.801f, 21.14f, 6.0f, 10.0f, 110.0f, 50.0f, -1, -1, false, false),
            new E(2, "Equipment/P_Light_Exterior_02/P_Light_Exterior_01/Light_Exterior_01/Light_Support/Spotlight_A", 0.889f, -3.241f, -25.011f, 20.0f, 6.0f, 10.0f, 110.0f, 50.0f, -1, -1, false, false),
            new E(3, "Equipment/P_Light_Exterior_02/P_Light_Exterior_01/Light_Exterior_01/Light_Support/Spotlight_B", 1.481f, -3.241f, -24.199f, 20.0f, 6.0f, 10.0f, 110.0f, 50.0f, -1, -1, false, false),
            new E(4, "Equipment/P_Light_Exterior_02 (2)/P_Light_Exterior_01/Light_Exterior_01/Light_Support/Spotlight_A", -5.788f, 2.752f, -7.631f, 1.0f, 3.0f, float.NaN, 110.0f, 60.0f, -1, -1, false, false),
            new E(5, "Equipment/P_Light_Exterior_02 (2)/P_Light_Exterior_01/Light_Exterior_01/Light_Support/Spotlight_B", -6.387f, 2.752f, -6.824f, 1.0f, 3.0f, float.NaN, 110.0f, 60.0f, -1, -1, false, false),
            new E(6, "Equipment/P_Light_Exterior_02 (3)/P_Light_Exterior_01/Light_Exterior_01/Light_Support/Spotlight_A", 9.176f, 2.741f, -7.004f, 14.19f, 3.0f, 6.0f, 110.0f, 60.0f, -1, -1, false, false),
            new E(7, "Equipment/P_Light_Exterior_02 (3)/P_Light_Exterior_01/Light_Exterior_01/Light_Support/Spotlight_B", 8.602f, 2.741f, -7.829f, 14.19f, 3.0f, 6.0f, 110.0f, 60.0f, -1, -1, false, false),
            new E(8, "Spaceship_Constellation_Body_1/Point Light (18)", 13.349f, 2.774f, -16.641f, 3.04f, float.NaN, float.NaN, float.NaN, float.NaN, -1, -1, false, true),
            new E(9, "Spaceship_Constellation_Body_1/Point Light (10)", -1.280f, 4.440f, 9.540f, 6.0f, 8.5f, 9.0f, float.NaN, float.NaN, 1, -1, false, false),
            new E(10, "Spaceship_Constellation_Body_1/Flood Light", -21.900f, 3.490f, -24.500f, 38.77f, float.NaN, 60.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(11, "Spaceship_Constellation_Body_1/Point Light (26)", 4.960f, 4.440f, -2.330f, 6.0f, 8.5f, 9.0f, float.NaN, float.NaN, 1, -1, false, false),
            new E(12, "Spaceship_Constellation_Body_1/Point Light (22)", -3.345f, 1.320f, -33.140f, 2.39f, 1.2f, 6.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(17, "Spaceship_Constellation_Body_1/Point Light (21)", 7.050f, 1.320f, -33.300f, 2.39f, 1.2f, 6.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(18, "Spaceship_Constellation_Body_1/Point Light (37)", 11.377f, 3.137f, -21.073f, 20.32f, float.NaN, float.NaN, float.NaN, float.NaN, -1, -1, false, true),
            new E(21, "Spaceship_Constellation_Body_1/Point Light (27)", -1.280f, 4.440f, -2.330f, 6.0f, 8.5f, 9.0f, float.NaN, float.NaN, 1, -1, false, false),
            new E(22, "Spaceship_Constellation_Body_1/Point Light (36)", 11.377f, 3.137f, -19.304f, 20.32f, 11.5f, 8.0f, float.NaN, float.NaN, 1, 0, true, false),
            new E(24, "Spaceship_Constellation_Body_1/Point Light (25)", -1.280f, 4.440f, 3.150f, 6.0f, 8.5f, 9.0f, float.NaN, float.NaN, 1, -1, false, false),
            new E(25, "Spaceship_Constellation_Body_1/Point Light (9)", 4.960f, 4.440f, 9.540f, 6.0f, 8.5f, 9.0f, float.NaN, float.NaN, 1, -1, false, false),
            new E(26, "Spaceship_Constellation_Body_1/Point Light (17)", -8.155f, 3.975f, -20.158f, 20.32f, 26f, 9.0f, float.NaN, float.NaN, 1, 0, true, false),
            new E(27, "Spaceship_Constellation_Body_1/Point Light (28)", 4.960f, 4.440f, -5.550f, 6.0f, 8.5f, 9.0f, float.NaN, float.NaN, 1, -1, false, false),
            new E(29, "Spaceship_Constellation_Body_1/Point Light (8)", 9.500f, 3.510f, -0.860f, 6.0f, 8.5f, 9.0f, float.NaN, float.NaN, 1, -1, false, false),
            new E(31, "Spaceship_Constellation_Body_1/Point Light", 8.416f, 0.967f, -3.951f, float.NaN, 2.0f, float.NaN, float.NaN, float.NaN, -1, -1, false, false),
            new E(33, "Spaceship_Constellation_Body_1/Point Light (4)", 7.840f, 3.390f, 5.280f, 10.0f, 8.5f, 9.0f, float.NaN, float.NaN, 1, -1, false, false),
            new E(34, "Spaceship_Constellation_Body_1/Point Light (24)", 4.960f, 4.440f, 3.150f, 6.0f, 8.5f, 9.0f, float.NaN, float.NaN, 1, -1, false, false),
            new E(36, "Spaceship_Constellation_Body_1/Point Light (39)", 12.282f, 2.774f, -16.641f, 3.04f, 8.0f, 6.5f, float.NaN, float.NaN, 1, 0, true, false),
            new E(38, "Spaceship_Constellation_Body_1/Alert Light/Spot Light (1)", 1.597f, 5.912f, -5.634f, 6.73f, float.NaN, 12.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(39, "Spaceship_Constellation_Body_1/Alert Light/Spot Light", 1.790f, 5.617f, 1.396f, 1.0f, float.NaN, 12.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(40, "Spaceship_Constellation_Body_1/Alert Light/Spot Light (6)", 2.292f, 1.085f, 5.319f, 1.0f, float.NaN, 12.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(41, "Spaceship_Constellation_Body_1/Alert Light/Spot Light (4)", -0.328f, 1.085f, 5.319f, 1.0f, float.NaN, 12.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(42, "Spaceship_Constellation_Body_1/Alert Light/Spot Light (3)", 3.479f, 1.085f, 5.319f, 1.0f, float.NaN, 12.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(43, "Spaceship_Constellation_Body_1/Alert Light/Spot Light (5)", 1.118f, 1.085f, 5.319f, 1.0f, float.NaN, 12.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(44, "Spaceship_Constellation_Body_1/Alert Light/Spot Light (2)", 1.787f, 5.602f, 9.936f, 1.0f, float.NaN, 12.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(47, "Spaceship_Constellation_Body_1/Flood Light", 24.700f, 3.490f, -24.500f, 38.77f, float.NaN, 60.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(49, "Spaceship_Constellation_Body_1/Point Light (38)", 11.377f, 3.635f, -20.255f, 20.32f, float.NaN, float.NaN, float.NaN, float.NaN, -1, -1, false, true),
            new E(50, "Spaceship_Constellation_Body_1/Point Light (23)", -3.345f, 1.322f, -30.550f, 2.39f, 1.2f, 6.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(51, "Spaceship_Constellation_Body_1/Point Light (29)", -1.280f, 4.440f, -5.550f, 6.0f, 8.5f, 9.0f, float.NaN, float.NaN, 1, -1, false, false),
            new E(53, "Spaceship_Constellation_Body_1/Point Light (11)", -6.340f, 3.510f, -0.860f, 6.0f, 8.5f, 9.0f, float.NaN, float.NaN, 1, -1, false, false),
            new E(54, "Spaceship_Constellation_Body_1/Point Light (3)", -4.550f, 3.390f, 5.280f, 6.0f, 8.5f, 9.0f, float.NaN, float.NaN, 1, -1, false, false),
            new E(72, "_Interior/P_Interior_Room_01/_Props/P_Reactor_ColdFusion_01/Point Light", 7.579f, 1.466f, -48.075f, 1.0f, 2.5f, 7.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(73, "_Interior/P_Interior_Room_01/_Props/P_Reactor_ColdFusion_01/Point Light", 7.583f, 1.466f, -38.902f, 1.0f, 2.5f, 7.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(78, "_Interior/P_Wall_Int_Door_Simple_02/P_Light_01/Spotlight", 1.600f, 3.106f, -10.452f, 1.0f, float.NaN, 6.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(79, "_Interior/P_Wall_Int_Door_Simple_02/P_Light_01/Spotlight", 1.600f, 3.106f, -9.535f, 1.0f, float.NaN, 6.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(80, "_Interior/P_Roof_03_D_LP/P_Light_01 (2)/Spotlight", 1.600f, 4.357f, -14.384f, 23.34f, float.NaN, float.NaN, float.NaN, float.NaN, -1, 1, false, false),
            new E(81, "_Interior/P_Roof_03_D_LP/P_Light_01 (1)/Spotlight", 1.600f, 4.357f, -20.034f, 23.34f, float.NaN, float.NaN, float.NaN, float.NaN, -1, 1, false, false),
            new E(82, "_Interior/P_Roof_03_D_LP/P_Light_01/Spotlight", 1.600f, 3.605f, -26.000f, 12.23f, 18f, 12.0f, float.NaN, float.NaN, -1, 1, false, false),
            new E(83, "_Interior/P_Roof_03_D_LP/P_Light_01 (3)/Spotlight", 1.600f, 4.355f, -45.730f, 23.34f, float.NaN, float.NaN, float.NaN, float.NaN, -1, 1, false, false),
            new E(84, "_Interior/P_Roof_03_D_LP/P_Light_01 (5)/Spotlight", 1.600f, 4.357f, -31.653f, 23.34f, 14.5f, 12.0f, float.NaN, float.NaN, -1, 1, false, false),
            new E(85, "_Interior/P_Roof_03_D_LP/P_Light_01 (4)/Spotlight", 1.600f, 4.355f, -40.080f, 23.34f, float.NaN, float.NaN, float.NaN, float.NaN, -1, 1, false, false),
            new E(86, "_Interior/P_Wall_Int_Door_Simple_02/P_Light_01/Spotlight", -4.865f, 3.104f, -20.000f, 1.0f, float.NaN, 6.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(87, "_Interior/P_Wall_Int_Door_Simple_02/P_Light_01/Spotlight", -3.948f, 3.104f, -20.000f, 1.0f, float.NaN, 6.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(88, "_Interior/P_Light_01/Spotlight", 1.600f, -7.339f, -19.340f, 2.0f, float.NaN, float.NaN, float.NaN, float.NaN, -1, 0, false, false),
            new E(91, "_Interior/P_Wall_Int_Door_Simple_02/P_Light_01/Spotlight", 8.052f, 3.104f, -20.000f, 1.0f, float.NaN, 6.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(92, "_Interior/P_Wall_Int_Door_Simple_02/P_Light_01/Spotlight", 7.135f, 3.104f, -20.000f, 1.0f, float.NaN, 6.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(94, "_Interior/P_Light_01 (1)/Spotlight", 2.164f, -1.385f, -31.960f, 2.69f, 4.0f, 10.0f, float.NaN, float.NaN, 1, 0, false, false),
            new E(99, "_Interior/P_Light_01/Spotlight", 1.600f, -7.859f, -36.760f, 2.0f, float.NaN, float.NaN, float.NaN, float.NaN, -1, 0, false, false),
            new E(101, "_Interior/P_Wall_Int_Door_Simple_02/P_Light_01/Spotlight", 1.600f, 3.104f, -35.535f, 1.0f, float.NaN, 6.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(102, "_Interior/P_Wall_Int_Door_Simple_02/P_Light_01/Spotlight", 1.600f, 3.104f, -36.452f, 1.0f, float.NaN, 6.0f, float.NaN, float.NaN, -1, -1, false, false),
            new E(104, "_Interior/P_Light_01/Spotlight", -0.419f, -1.385f, -31.960f, 1.3f, 4.0f, float.NaN, float.NaN, float.NaN, 1, 0, false, false),
            new E(121, "_Props/P_Holo_Table_02/Point Light", -0.036f, 1.686f, -41.653f, 1.3f, float.NaN, float.NaN, float.NaN, float.NaN, -1, 0, false, false),
        };

        static XenoarchShipLightingSetup()
        {
            EditorApplication.update += Poll;
            if (File.Exists(BakeState)) { _baking = true; _bakeStart = DateTime.Now; Log("Resumed after reload: bake state file present, watching for completion."); }
        }

        static void Log(string s)
        {
            try { Directory.CreateDirectory("Logs"); File.AppendAllText(Report, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {s}\n"); } catch { }
            Debug.Log("[ShipLighting] " + s);
        }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (_baking) { WatchBake(); return; }
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (File.Exists(ApplyTrigger)) { File.Delete(ApplyTrigger); Safe(ApplyPlan); }
            else if (File.Exists(PrebakeTrigger)) { File.Delete(PrebakeTrigger); Safe(() => Estimate(out _, out _)); }
            else if (File.Exists(BakeTrigger)) { File.Delete(BakeTrigger); Safe(StartBake); }
            else if (File.Exists(SaveTrigger)) { File.Delete(SaveTrigger); Safe(SaveShipStarter); }
            else if (File.Exists(RestoreTrigger)) { File.Delete(RestoreTrigger); Safe(RestoreGrasshoper); }
            else if (File.Exists(DirtyTrigger)) { File.Delete(DirtyTrigger); Safe(LogSceneDirty); }
            else if (File.Exists(SaveRestoreTrigger)) { File.Delete(SaveRestoreTrigger); Safe(SaveGrasshoperRestore); }
        }

        static void Safe(Action a) { try { a(); } catch (Exception e) { Log("EXCEPTION " + e); } }

        static string RelPath(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var c = t; c != null && c != root; c = c.parent) parts.Add(c.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        [MenuItem("Tools/Xenoarch/Lighting/Apply Ship Lighting Plan (ZEN-138)")]
        public static void ApplyPlan()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Log("Apply skipped: Play mode."); return; }
            Directory.CreateDirectory(BackupDir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string bak = Path.Combine(BackupDir, "Mark_1_StandMode_preLighting_" + stamp + ".prefab");
            File.Copy(PrefabPath, bak, false);
            File.Copy(PrefabPath + ".meta", bak + ".meta", false);
            Log("Apply: backup " + bak);

            var root = PrefabUtility.LoadPrefabContents(PrefabPath);
            try
            {
                var lights = root.GetComponentsInChildren<Light>(true);
                var rel = lights.Select(l => RelPath(l.transform, root.transform)).ToArray();
                int matched = 0, changed = 0, skipped = 0;
                var used = new HashSet<Light>();
                var sb = new StringBuilder();
                foreach (var e in Edits)
                {
                    Light hit = null; float best = 0.2f;
                    for (int i = 0; i < lights.Length; i++)
                    {
                        if (rel[i] != e.path || used.Contains(lights[i])) continue;
                        float d = Vector3.Distance(lights[i].transform.position, e.pos);
                        if (d < best) { best = d; hit = lights[i]; }
                    }
                    if (hit == null) { sb.AppendLine($"  L{e.id} NOT FOUND {e.path} @ {e.pos}"); skipped++; continue; }
                    matched++; used.Add(hit);
                    if (!float.IsNaN(e.expI) && Mathf.Abs(hit.intensity - e.expI) > 0.02f)
                    { sb.AppendLine($"  L{e.id} SKIP intensity is {hit.intensity:0.###}, expected {e.expI:0.###} (changed by someone, or already applied)"); skipped++; continue; }
                    var before = $"I {hit.intensity:0.##} R {hit.range:0.##} spot {hit.spotAngle:0.#}/{hit.innerSpotAngle:0.#} {hit.lightmapBakeType} sh {hit.shadows} on {hit.enabled}";
                    if (!float.IsNaN(e.I)) hit.intensity = e.I;
                    if (!float.IsNaN(e.R)) hit.range = e.R;
                    if (!float.IsNaN(e.spot)) hit.spotAngle = e.spot;
                    if (!float.IsNaN(e.inner)) hit.innerSpotAngle = e.inner;
                    if (e.lm > 0) hit.lightmapBakeType = (LightmapBakeType)e.lm;
                    if (e.shadow >= 0) hit.shadows = (LightShadows)e.shadow;
                    if (e.white) { hit.useColorTemperature = false; hit.color = new Color(1f, 0.97f, 0.92f); }
                    if (e.disable) hit.enabled = false;
                    var after = $"I {hit.intensity:0.##} R {hit.range:0.##} spot {hit.spotAngle:0.#}/{hit.innerSpotAngle:0.#} {hit.lightmapBakeType} sh {hit.shadows} on {hit.enabled}";
                    sb.AppendLine($"  L{e.id} {e.path}: {before} -> {after}");
                    changed++;
                }
                if (matched < Edits.Length / 2)
                {
                    Log($"Apply ABORTED (nothing saved): matched only {matched}/{Edits.Length}.\n{sb}");
                    return;
                }
                int added = AddFills(root, sb);
                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
                Log($"Apply done: {Edits.Length} planned, {matched} matched, {changed} changed, {skipped} skipped, {added} fill lights added. Saved {PrefabPath}\n{sb}");
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        static int AddFills(GameObject root, StringBuilder sb)
        {
            if (root.transform.Find("XA_LightFills") != null) { sb.AppendLine("  XA_LightFills already present, no lights added"); return 0; }
            var group = new GameObject("XA_LightFills");
            group.transform.SetParent(root.transform, false);
            var warm = new Color(1f, 0.97f, 0.92f);
            int n = 0;
            void Add(string name, Vector3 world, LightType type, float I, float R, float spot, float inner)
            {
                var go = new GameObject(name);
                go.transform.SetParent(group.transform, false);
                go.transform.position = world;
                go.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
                var l = go.AddComponent<Light>();
                l.type = type; l.color = warm; l.intensity = I; l.range = R;
                if (type == LightType.Spot) { l.spotAngle = spot; l.innerSpotAngle = inner; }
                l.shadows = LightShadows.None;
                l.lightmapBakeType = LightmapBakeType.Mixed;
                l.GetUniversalAdditionalLightData();
                sb.AppendLine($"  + {name} {type} @ {world} I {I} R {R}" + (type == LightType.Spot ? $" spot {spot}/{inner} aimed down" : ""));
                n++;
            }
            Add("XA_Fill_Reactor_East", new Vector3(7.6f, 3.0f, -43.5f), LightType.Point, 3f, 8f, 0, 0);
            Add("XA_Fill_Hangar_PortFwd", new Vector3(-2.8f, -1.6f, -29f), LightType.Spot, 14f, 8f, 100f, 40f);
            Add("XA_Fill_Hangar_StbdFwd", new Vector3(4.6f, -1.6f, -29f), LightType.Spot, 14f, 8f, 100f, 40f);
            Add("XA_Fill_Hangar_PortAft", new Vector3(-2.8f, -1.6f, -34f), LightType.Spot, 14f, 8f, 100f, 40f);
            Add("XA_Fill_Hangar_StbdAft", new Vector3(4.6f, -1.6f, -34f), LightType.Spot, 14f, 8f, 100f, 40f);
            return n;
        }

        // ---------------- bake ----------------
        static bool Estimate(out int giStatic, out double est1K)
        {
            giStatic = 0; est1K = 0;
            var sb = new StringBuilder();
            int scenes = SceneManager.sceneCount;
            sb.AppendLine($"Pre-bake: loaded scenes {scenes}: " + string.Join(", ", Enumerable.Range(0, scenes).Select(i => SceneManager.GetSceneAt(i)).Select(s => $"{s.path}{(s.isLoaded ? "" : " (unloaded)")}{(s.isDirty ? " DIRTY" : "")}")));
            LightingSettings ls = null;
            try { ls = Lightmapping.lightingSettings; } catch { }
            float res = ls != null ? ls.lightmapResolution : 40f;
            int atlas = ls != null ? ls.lightmapMaxSize : 1024;
            sb.AppendLine(ls != null ? $"  LightingSettings '{ls.name}': lightmapper {ls.lightmapper}, res {res}, max size {atlas}, bounces {ls.maxBounces}, indirect samples {ls.indirectSampleCount}, mixed mode {ls.mixedBakeMode}, directional {ls.directionalityMode}, baked GI {ls.bakedGI}"
                                     : "  No LightingSettings asset on the scene (defaults; YAML shows res 40, atlas 1024, GPU, Shadowmask, 512 samples, 2 bounces)");
            double texels = 0, area = 0; int renderers = 0, nonStaticVisible = 0, terrains = 0;
            for (int s = 0; s < scenes; s++)
            {
                var sc = SceneManager.GetSceneAt(s);
                if (!sc.isLoaded) continue;
                foreach (var go in sc.GetRootGameObjects())
                foreach (var mr in go.GetComponentsInChildren<MeshRenderer>(false))
                {
                    if (!mr.enabled || !mr.gameObject.activeInHierarchy) continue;
                    renderers++;
                    bool gi = (GameObjectUtility.GetStaticEditorFlags(mr.gameObject) & StaticEditorFlags.ContributeGI) != 0;
                    if (!gi) { nonStaticVisible++; continue; }
                    giStatic++;
                    if (mr.receiveGI != ReceiveGI.Lightmaps) continue;
                    var mf = mr.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    double a = WorldArea(mf.sharedMesh, mr.transform.localToWorldMatrix);
                    area += a;
                    texels += a * Math.Max(0f, mr.scaleInLightmap) * res * res;
                }
                foreach (var go in sc.GetRootGameObjects())
                    foreach (var t in go.GetComponentsInChildren<Terrain>(false))
                        if ((GameObjectUtility.GetStaticEditorFlags(t.gameObject) & StaticEditorFlags.ContributeGI) != 0) terrains++;
            }
            est1K = texels / (1024.0 * 1024.0 * 0.65); // ~65% atlas packing
            double perMapMB = 1024 * 1024 * 8 / 1048576.0;  // half RGBA EXR, before compression
            sb.AppendLine($"  Active MeshRenderers {renderers}: GI-static {giStatic}, not static {nonStaticVisible}; GI-static terrains {terrains}");
            sb.AppendLine($"  Lightmapped surface area {area:0} m2 -> {texels / 1e6:0.0} M texels -> about {est1K:0.0} lightmaps at 1024 (x2 with directional maps, + shadowmask), roughly {est1K * perMapMB * 1.6:0} MB on disk before compression");
            var lightsAll = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude);
            sb.AppendLine($"  Active lights: {lightsAll.Length} (Baked {lightsAll.Count(l => l.lightmapBakeType == LightmapBakeType.Baked)}, Mixed {lightsAll.Count(l => l.lightmapBakeType == LightmapBakeType.Mixed)}, Realtime {lightsAll.Count(l => l.lightmapBakeType == LightmapBakeType.Realtime)}); light probe groups {UnityEngine.Object.FindObjectsByType<LightProbeGroup>().Length}");
            Log(sb.ToString());
            return true;
        }

        static double WorldArea(Mesh m, Matrix4x4 w)
        {
            var v = m.vertices; double a = 0;
            for (int sub = 0; sub < m.subMeshCount; sub++)
            {
                if (m.GetTopology(sub) != MeshTopology.Triangles) continue;
                var t = m.GetTriangles(sub);
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    Vector3 p0 = w.MultiplyPoint3x4(v[t[i]]), p1 = w.MultiplyPoint3x4(v[t[i + 1]]), p2 = w.MultiplyPoint3x4(v[t[i + 2]]);
                    a += 0.5 * Vector3.Cross(p1 - p0, p2 - p0).magnitude;
                }
            }
            return a;
        }



        public static void SaveGrasshoperRestore()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Log("Save restore skipped: Play mode."); return; }
            Scene sc = default;
            for (int i = 0; i < SceneManager.sceneCount; i++) { var s = SceneManager.GetSceneAt(i); if (s.path == ScenePath) { sc = s; break; } }
            if (!sc.IsValid() || !sc.isLoaded) { Log("Save restore refused: Ship_Starter not loaded."); return; }
            bool hasG = false;
            foreach (var r in sc.GetRootGameObjects()) if (r.name == "Grasshoper") hasG = true;
            if (!hasG) { Log("Save restore refused: no Grasshoper in the open scene."); return; }
            Log($"Save restore: dirty before MarkSceneDirty={sc.isDirty}; marking dirty then saving Ship_Starter only.");
            EditorSceneManager.MarkSceneDirty(sc);
            bool ok = EditorSceneManager.SaveScene(sc);
            var after = SceneManager.GetSceneByPath(ScenePath);
            Log($"Save restore {(ok ? "ok" : "FAILED")}: dirty after={after.isDirty}; LightingDataAsset={(Lightmapping.lightingDataAsset != null ? AssetDatabase.GetAssetPath(Lightmapping.lightingDataAsset) : "NONE")}");
        }
        public static void LogSceneDirty()
        {
            Scene sc = default;
            for (int i = 0; i < SceneManager.sceneCount; i++) { var s = SceneManager.GetSceneAt(i); if (s.path == ScenePath) { sc = s; break; } }
            if (!sc.IsValid() || !sc.isLoaded) { Log("Dirty check: Ship_Starter not loaded."); return; }
            var roots = sc.GetRootGameObjects();
            bool hasG = false;
            foreach (var r in roots) if (r.name == "Grasshoper") hasG = true;
            Log($"Dirty check: dirty={sc.isDirty}, roots={roots.Length}, hasGrasshoper={hasG}, LightingDataAsset={(Lightmapping.lightingDataAsset != null ? AssetDatabase.GetAssetPath(Lightmapping.lightingDataAsset) : "NONE")}");
        }
        const string GrasshoperPrefab = "Assets/_Project/Prefabs/Vehicles and Ships/Grasshoper .prefab";

        /// <summary>
        /// Recovery: re-adds the root "Grasshoper" PrefabInstance exactly as in git HEAD d34af62 (name Grasshoper, inactive,
        /// position -1662.181, 56.06898, 193.07, identity rotation) into the open Ship_Starter scene. In-Editor only; saves that scene.
        /// </summary>
        public static void RestoreGrasshoper()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Log("Restore skipped: Play mode."); return; }
            Scene sc = default;
            for (int i = 0; i < SceneManager.sceneCount; i++) { var s = SceneManager.GetSceneAt(i); if (s.path == ScenePath) { sc = s; break; } }
            if (!sc.IsValid() || !sc.isLoaded) { Log("Restore refused: Ship_Starter not loaded."); return; }
            Log($"Restore: scene dirty before = {sc.isDirty}");
            foreach (var r in sc.GetRootGameObjects())
                if (r.name == "Grasshoper") { Log("Restore refused: a root named Grasshoper already exists."); return; }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(GrasshoperPrefab);
            if (prefab == null) { Log("Restore refused: prefab missing " + GrasshoperPrefab); return; }
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, sc);
            go.name = "Grasshoper";
            go.transform.localPosition = new Vector3(-1662.181f, 56.06898f, 193.07f);
            go.transform.localRotation = Quaternion.identity;
            go.SetActive(false);
            Log($"Restored root Grasshoper at {go.transform.position} active={go.activeSelf} source={AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(go))}");
            var after = SceneManager.GetSceneByPath(ScenePath);
            Log($"Restore done, NOT saved. dirty after={after.isDirty}; LightingDataAsset={(Lightmapping.lightingDataAsset != null ? AssetDatabase.GetAssetPath(Lightmapping.lightingDataAsset) : "NONE")}");
        }
        [MenuItem("Tools/Xenoarch/Lighting/Save Ship_Starter Scene")]
        public static void SaveShipStarter()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Log("Save skipped: Play mode."); return; }
            Scene sc = default;
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                if (s.path == ScenePath) { sc = s; break; }
            }
            if (!sc.IsValid() || !sc.isLoaded) { Log("Save refused: Ship_Starter is not loaded."); return; }
            var lda = Lightmapping.lightingDataAsset;
            Log($"Save requested: dirty={sc.isDirty}, LightingDataAsset={(lda != null ? AssetDatabase.GetAssetPath(lda) : "NONE")}");
            bool ok = EditorSceneManager.SaveScene(sc);
            var after = SceneManager.GetSceneByPath(ScenePath);
            Log($"Save {(ok ? "ok" : "FAILED")}: dirty after={(after.IsValid() ? after.isDirty.ToString() : "invalid")}");
        }

        [MenuItem("Tools/Xenoarch/Lighting/Bake Ship_Starter (ZEN-138)")]
        public static void StartBake()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Log("Bake refused: Play mode."); return; }
            if (Lightmapping.isRunning) { Log("Bake refused: a bake is already running."); return; }
            if (SceneManager.sceneCount != 1 || SceneManager.GetActiveScene().path != ScenePath)
            { Log($"Bake refused: exactly Ship_Starter must be loaded (loaded {SceneManager.sceneCount}, active {SceneManager.GetActiveScene().path})."); return; }
            var sc = SceneManager.GetActiveScene();
            bool wasDirty = sc.isDirty;
            if (wasDirty) Log("Ship_Starter already has unsaved changes in the Editor; the bake will run but the scene will NOT be saved automatically (a save would write those changes too).");
            Estimate(out int gi, out double est);
            if (gi < MinGiStatic) { Log($"Bake refused: only {gi} GI-static renderers (min {MinGiStatic})."); return; }
            if (est > MaxEstLightmaps1K) { Log($"Bake refused: estimate {est:0} lightmaps at 1024 exceeds {MaxEstLightmaps1K}."); return; }
            if (!Lightmapping.BakeAsync()) { Log("Bake refused by Unity (BakeAsync returned false)."); return; }
            _baking = true; _bakeStart = DateTime.Now;
            File.WriteAllText(BakeState, _bakeStart.ToString("o") + "\n" + Undo.GetCurrentGroup() + "\n" + (wasDirty ? "dirty" : "clean"));
            Log("Bake started (Lightmapping.BakeAsync).");
        }

        static void WatchBake()
        {
            if (Lightmapping.isRunning) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            _baking = false;
            DateTime start = _bakeStart;
            int undoAtStart = int.MinValue; bool wasDirtyAtStart = true;
            try { if (File.Exists(BakeState)) { var st = File.ReadAllLines(BakeState); start = DateTime.Parse(st[0].Trim()); if (st.Length > 1) int.TryParse(st[1].Trim(), out undoAtStart); if (st.Length > 2) wasDirtyAtStart = st[2].Trim() == "dirty"; File.Delete(BakeState); } } catch { }
            var sb = new StringBuilder();
            sb.AppendLine($"Bake finished after {(DateTime.Now - start).TotalMinutes:0.0} min.");
            var lda = Lightmapping.lightingDataAsset;
            sb.AppendLine("  LightingDataAsset: " + (lda != null ? AssetDatabase.GetAssetPath(lda) : "NONE (bake failed or was cancelled)"));
            var maps = LightmapSettings.lightmaps;
            long bytes = 0; var sizes = new Dictionary<string, int>();
            foreach (var m in maps)
                foreach (var tex in new Texture2D[] { m.lightmapColor, m.lightmapDir, m.shadowMask })
                {
                    if (tex == null) continue;
                    string p = AssetDatabase.GetAssetPath(tex);
                    if (!string.IsNullOrEmpty(p) && File.Exists(p)) bytes += new FileInfo(p).Length;
                    string k = tex.width + "x" + tex.height; sizes[k] = sizes.TryGetValue(k, out int c) ? c + 1 : 1;
                }
            if (lda != null) { string p = AssetDatabase.GetAssetPath(lda); if (File.Exists(p)) bytes += new FileInfo(p).Length; }
            sb.AppendLine($"  Lightmap sets {maps.Length}; textures by size: " + string.Join(", ", sizes.Select(kv => kv.Value + " x " + kv.Key)) + $"; files on disk {bytes / 1048576.0:0.0} MB");
            var sc = SceneManager.GetActiveScene();
            if (lda != null && sc.path == ScenePath && wasDirtyAtStart)
                sb.AppendLine("  Scene NOT saved automatically: Ship_Starter had unsaved changes before the bake. Save it manually (Ctrl+S) to keep the lighting reference; that save also writes the pending changes.");
            else if (lda != null && sc.path == ScenePath && sc.isDirty && Undo.GetCurrentGroup() != undoAtStart)
                sb.AppendLine($"  Scene NOT saved automatically: the Editor recorded other actions during the bake (undo group {undoAtStart} -> {Undo.GetCurrentGroup()}), so a save could include them. Save Ship_Starter manually to keep the lighting reference.");
            else if (lda != null && sc.path == ScenePath && sc.isDirty)
            {
                bool ok = EditorSceneManager.SaveScene(sc);
                sb.AppendLine(ok ? "  Saved Ship_Starter (lighting data reference)." : "  Scene save FAILED.");
            }
            else sb.AppendLine($"  Scene not saved (dirty={sc.isDirty}, active={sc.path}).");
            Log(sb.ToString());
        }
    }
}







