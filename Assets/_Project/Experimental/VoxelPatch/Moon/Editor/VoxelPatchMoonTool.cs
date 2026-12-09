using System;
using System.IO;
using DMI.Xenoarch.Experimental.VoxelPatch.Playtest;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon.EditorTools
{
    /// <summary>
    /// Phase 1 scene tooling. Trigger file Temp/xenoarch_voxelpatch_moon.trigger containing "scene" creates
    /// Experimental/VoxelPatch/Scenes/VoxelPatch_TonysMoon.unity and its ground material (new files only; refuses to overwrite).
    /// The scene holds the voxel patch host, the moon site, an instance of the real XA_Player prefab (never modified) and a sun.
    /// The moon itself is built at Play time by the game's own Planet Forge binder; nothing of Tony's Moon is copied or saved.
    /// Play starts this scene directly while it is the active scene (handled by VoxelPatchPlaytestTool, same rule as the playtest scene).
    /// </summary>
    [InitializeOnLoad]
    static class VoxelPatchMoonTool
    {
        public const string Trigger = "Temp/xenoarch_voxelpatch_moon.trigger";
        public const string Folder = "Assets/_Project/Experimental/VoxelPatch";
        public const string ScenePath = Folder + "/Scenes/VoxelPatch_TonysMoon.unity";
        public const string MaterialPath = Folder + "/Scenes/VoxelPatch_Moon_Ground.mat";
        public const string PlayerPrefabPath = "Assets/_Project/Prefabs/Player/XA_Player.prefab";
        public const string RegolithAlbedoPath = "Assets/_Project/Art/Terrain/SolPBR/Moon_Regolith/Moon_Regolith_Albedo.jpg";
        public const string RegolithNormalPath = "Assets/_Project/Art/Terrain/SolPBR/Moon_Regolith/Moon_Regolith_Normal.png";
        /// <summary>Same tile size as the close-up's regolith detail (TonysMoonPlanetForgeBinder RegolithTileM = 6 m).</summary>
        public const float RegolithTileMeters = 6f;
        static double _next;

        static VoxelPatchMoonTool() { EditorApplication.update += Poll; }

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
        }

        [MenuItem("Tools/Xenoarch/Experimental/Voxel Patch Playtest/Create Tony's Moon Scene")]
        static void MenuScene() => CreateScene();

        [MenuItem("Tools/Xenoarch/Experimental/Voxel Patch Playtest/Open Tony's Moon Scene")]
        static void MenuOpen()
        {
            if (File.Exists(ScenePath) && EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        }

        static Material CreateMaterial(out string note)
        {
            note = "";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (existing != null) { note = "material existed"; return existing; }
            var albedo = AssetDatabase.LoadAssetAtPath<Texture2D>(RegolithAlbedoPath);
            var normal = AssetDatabase.LoadAssetAtPath<Texture2D>(RegolithNormalPath);
            var mega = Shader.Find("Xenoarch/Mega Lit");
            Material m;
            if (mega != null)
            {
                // The project's own lit shader, world triplanar (no stretching on pit walls), regolith at the close-up's 6 m tile.
                m = new Material(mega) { name = "VoxelPatch_Moon_Ground" };
                m.SetTexture("_BaseMap", albedo);
                m.SetColor("_BaseColor", Color.white);
                if (normal != null) { m.SetTexture("_BumpMap", normal); m.EnableKeyword("_NORMALMAP"); }
                m.SetFloat("_BumpScale", 1f);
                m.SetFloat("_Smoothness", 0.12f);
                m.SetFloat("_Metallic", 0f);
                m.SetFloat("_UVMode", 1f);   // XenoMegaLitGUI: 1 = triplanar
                m.EnableKeyword("_XM_TRIPLANAR");
                m.SetFloat("_TriplanarScale", 1f / RegolithTileMeters);
                m.SetFloat("_TriplanarSharpness", 4f);
                note = "Xenoarch/Mega Lit triplanar";
            }
            else
            {
                m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "VoxelPatch_Moon_Ground" };
                m.SetTexture("_BaseMap", albedo);
                m.SetTextureScale("_BaseMap", Vector2.one * (1f / RegolithTileMeters));
                if (normal != null) { m.SetTexture("_BumpMap", normal); m.EnableKeyword("_NORMALMAP"); }
                m.SetFloat("_Smoothness", 0.12f);
                note = "URP Lit fallback (Mega Lit not found)";
            }
            AssetDatabase.CreateAsset(m, MaterialPath);
            return m;
        }

        static void CreateScene()
        {
            if (Busy) { Result("MOON scene SKIPPED: editor busy"); return; }
            if (File.Exists(ScenePath)) { Result("MOON scene exists already: " + ScenePath); return; }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            if (prefab == null) { Result("MOON scene FAILED: player prefab missing " + PlayerPrefabPath); return; }
            var mat = CreateMaterial(out string matNote);
            var previousActive = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                SceneManager.SetActiveScene(scene);
                var hostGo = new GameObject("VoxelPatch Host (patch + real-tool site)");
                var h = hostGo.AddComponent<VoxelPatchPlaytestHost>();
                h.material = mat;
                h.externalBuild = true;
                h.offPatchIsGround = true;
                h.flatGround = false;
                h.title = "VOXEL PATCH ON TONY'S MOON (experimental copy)";
                h.siteCenterLocal = new Vector2(16f, 17f);   // patch centre (the moon site levels this area flat for the game's grid)
                h.spawnLocal = new Vector2(16f, 4f);         // fallback spawn on the patch (normal spawn is on the moon, see the site)
                h.config.edgeWallMeters = 3f;                // matches VoxelPatchSiteShape.sinkInnerMeters
                SceneManager.MoveGameObjectToScene(hostGo, scene);

                var siteGo = new GameObject("Tony's Moon Site (builds the moon at Play)");
                var site = siteGo.AddComponent<VoxelPatchMoonSite>();
                site.host = h;
                site.regolithAlbedo = AssetDatabase.LoadAssetAtPath<Texture2D>(RegolithAlbedoPath);
                SceneManager.MoveGameObjectToScene(siteGo, scene);

                var player = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                player.transform.position = new Vector3(0f, 3f, -21f);   // held here until the moon and patch are ready

                var sunGo = new GameObject("Sun (Directional Light)");
                var sun = sunGo.AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.shadows = LightShadows.Soft;
                sun.intensity = 1.3f;
                sun.color = new Color(1f, 0.97f, 0.92f);
                sunGo.transform.rotation = Quaternion.Euler(35f, -40f, 0f);
                SceneManager.MoveGameObjectToScene(sunGo, scene);
                RenderSettings.sun = sun;
                RenderSettings.skybox = null;   // airless moon: no sky
                RenderSettings.fog = false;
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.2f, 0.2f, 0.22f);
                EditorSceneManager.SaveScene(scene, ScenePath);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
                if (previousActive.IsValid()) SceneManager.SetActiveScene(previousActive);
            }
            AssetDatabase.SaveAssets();
            Result("MOON scene created: " + ScenePath + " (ground material: " + matNote + ")");
        }
    }
}
