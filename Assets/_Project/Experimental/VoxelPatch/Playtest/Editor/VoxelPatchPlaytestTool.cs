using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Playtest.EditorTools
{
    /// <summary>
    /// Editor tooling for the hands-on playtest scene. Trigger file Temp/xenoarch_voxelpatch_playtest.trigger containing "scene" creates the
    /// scene (new files only, the real XA_Player prefab is instanced, never modified), "smoke" runs the scripted smoke test in Play mode and then
    /// reopens the scene that was open before. Both refuse to run while Playing, compiling or building, and the smoke test also refuses when the
    /// open scene has unsaved changes. Never touches production scenes or prefabs.
    /// </summary>
    [InitializeOnLoad]
    static class VoxelPatchPlaytestTool
    {
        public const string Trigger = "Temp/xenoarch_voxelpatch_playtest.trigger";
        public const string SmokeFlag = "Temp/xenoarch_voxelpatch_smoke.flag";
        public const string Folder = "Assets/_Project/Experimental/VoxelPatch";
        public const string ScenePath = Folder + "/Scenes/VoxelPatch_Playtest.unity";
        /// <summary>Phase 1 scene (created by VoxelPatchMoonTool). Play starts it directly too.</summary>
        public const string MoonScenePath = Folder + "/Scenes/VoxelPatch_TonysMoon.unity";
        public const string GroundMaterialPath = Folder + "/Scenes/VoxelPatch_Phase0_Ground.mat";
        public const string PlayerPrefabPath = "Assets/_Project/Prefabs/Player/XA_Player.prefab";
        const string PrevSceneKey = "xeno_voxelpatch_prev_scene";
        static double _next;

        static VoxelPatchPlaytestTool()
        {
            EditorApplication.update += Poll;
            EditorApplication.playModeStateChanged += OnPlayMode;
            EditorSceneManager.activeSceneChangedInEditMode += (a, b) => ApplyPlayStart();
            EditorSceneManager.sceneOpened += (sc, mode) => ApplyPlayStart();
            // The project's "Full Flow (from Bootstrap)" setting re-applies itself after every domain reload (delayCall): run after it.
            EditorApplication.delayCall += () => EditorApplication.delayCall += ApplyPlayStart;
        }

        const string SavedStartKey = "xeno_voxelpatch_saved_playstart";

        /// <summary>
        /// The game's editor setting "Play Mode > Full Flow (from Bootstrap)" makes Play start Bootstrap -> MainMenu whatever scene is open, which
        /// would skip this scene. While the playtest scene (or the Phase 1 Tony's Moon scene) is the active edit scene, Play starts it directly (playModeStartScene = null); the
        /// previous value is restored as soon as another scene becomes active. Nothing in the game's own editor code is changed.
        /// </summary>
        // = XenoarchPlayFromBootstrap.FromBootstrap (same EditorPrefs key; that class is in an assembly this one does not reference).
        // 10 Dec 2026 (Anthony): the scene override applies only in Quick Play (Xenoarch > Play Mode); Full Flow keeps Bootstrap -> Main Menu (TEST: MOON DIG).
        static bool FullFlowOn => EditorPrefs.GetBool("DMI.Xenoarch.PlayFromBootstrap", true);

        static void ApplyPlayStart()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            var active = SceneManager.GetActiveScene();
            bool mine = !FullFlowOn && active.IsValid() && (active.path == ScenePath || active.path == MoonScenePath);   // Full Flow: the else branch restores Bootstrap
            if (mine)
            {
                var cur = EditorSceneManager.playModeStartScene;
                if (cur != null) { SessionState.SetString(SavedStartKey, AssetDatabase.GetAssetPath(cur)); EditorSceneManager.playModeStartScene = null; }
            }
            else
            {
                string saved = SessionState.GetString(SavedStartKey, "");
                if (saved.Length > 0 && EditorSceneManager.playModeStartScene == null)
                    EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(saved);
                SessionState.EraseString(SavedStartKey);
                if (FullFlowOn && EditorSceneManager.playModeStartScene == null) EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/_Project/Scenes/Bootstrap.unity");
            }
        }

        [MenuItem("Tools/Xenoarch/Experimental/Voxel Patch Playtest/Create Playtest Scene")]
        static void MenuScene() => CreateScene();

        [MenuItem("Tools/Xenoarch/Experimental/Voxel Patch Playtest/Open Playtest Scene")]
        static void MenuOpen()
        {
            if (File.Exists(ScenePath) && EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        }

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
            if (what == "scene") CreateScene();
            else if (what == "smoke") RunSmoke();
        }

        static void CreateScene()
        {
            if (Busy) { Result("PLAYTEST scene SKIPPED: editor busy"); return; }
            if (File.Exists(ScenePath)) { Result("PLAYTEST scene exists already: " + ScenePath); return; }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            if (prefab == null) { Result("PLAYTEST scene FAILED: player prefab missing " + PlayerPrefabPath); return; }
            var mat = AssetDatabase.LoadAssetAtPath<Material>(GroundMaterialPath);
            var previousActive = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                SceneManager.SetActiveScene(scene);
                var host = new GameObject("VoxelPatch Playtest Host");
                var h = host.AddComponent<VoxelPatchPlaytestHost>();
                h.material = mat;
                SceneManager.MoveGameObjectToScene(host, scene);

                // The game's real on-foot player (prefab instance only; no overrides are applied back to the prefab).
                var player = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                player.transform.position = new Vector3(-6f, 0.1f, -3f); // the host re-places it on the patch surface at Start

                var lightGo = new GameObject("Directional Light");
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.shadows = LightShadows.Soft;
                light.intensity = 1.1f;
                lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
                SceneManager.MoveGameObjectToScene(lightGo, scene);
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.42f, 0.44f, 0.48f);
                EditorSceneManager.SaveScene(scene, ScenePath);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
                if (previousActive.IsValid()) SceneManager.SetActiveScene(previousActive);
            }
            AssetDatabase.SaveAssets();
            Result("PLAYTEST scene created: " + ScenePath);
        }

        static void RunSmoke()
        {
            if (Busy) { Result("SMOKE SKIPPED: editor busy"); return; }
            if (!File.Exists(ScenePath)) { Result("SMOKE SKIPPED: playtest scene missing"); return; }
            var active = SceneManager.GetActiveScene();
            if (SceneManager.sceneCount != 1) { Result("SMOKE SKIPPED: more than one scene is open"); return; }
            if (active.isDirty) { Result($"SMOKE SKIPPED: open scene '{active.name}' has unsaved changes"); return; }
            if (string.IsNullOrEmpty(active.path)) { Result("SMOKE SKIPPED: open scene is unsaved/untitled"); return; }
            EditorPrefs.SetString(PrevSceneKey, active.path);
            File.WriteAllText(SmokeFlag, "1");
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            Result("SMOKE started (Play mode entered on the playtest scene; previous scene will be reopened)");
            EditorApplication.EnterPlaymode();
        }

        static void OnPlayMode(PlayModeStateChange s)
        {
            if (s != PlayModeStateChange.EnteredEditMode) return;
            if (!EditorPrefs.HasKey(PrevSceneKey)) return;
            string prev = EditorPrefs.GetString(PrevSceneKey);
            EditorPrefs.DeleteKey(PrevSceneKey);
            if (File.Exists(SmokeFlag)) File.Delete(SmokeFlag);
            var cur = SceneManager.GetActiveScene();
            if (cur.path == ScenePath && cur.isDirty) { Result("SMOKE finished but the playtest scene is dirty; previous scene NOT reopened automatically: " + prev); return; }
            if (!string.IsNullOrEmpty(prev) && File.Exists(prev)) EditorSceneManager.OpenScene(prev, OpenSceneMode.Single);
        }
    }
}
