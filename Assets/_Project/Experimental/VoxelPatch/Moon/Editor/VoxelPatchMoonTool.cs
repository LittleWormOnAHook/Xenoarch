using System;
using System.IO;
using System.Text;
using DMI.Xenoarch.Experimental.VoxelPatch.Playtest;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon.EditorTools
{
    /// <summary>
    /// Moon scene tooling. Trigger file Temp/xenoarch_voxelpatch_moon.trigger containing:
    ///   "scene"   creates Experimental/VoxelPatch/Scenes/VoxelPatch_TonysMoon.unity and its materials (new files only; refuses to overwrite);
    ///   "rebuild" (dig-anywhere step 1) re-configures that scene in place: removes the Phase 1 slab host, sets up the moon site (clip shader,
    ///             pit material) and the dig field, and saves it. Refuses if the scene is open with unsaved changes (it never saves anyone
    ///             else's edits). Only this experimental scene is ever opened or saved.
    /// The scene holds the moon site, the dig field, an instance of the real XA_Player prefab (never modified) and a sun.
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
        /// <summary>Pit ground for dig-anywhere: the ground material's settings on the experimental Mega Lit copy that draws only dug cells.</summary>
        public const string DigMaterialPath = Folder + "/Scenes/VoxelPatch_Moon_DigGround.mat";
        public const string LandscapeClipShaderPath = Folder + "/Moon/Shaders/XA_LandscapeCloseUpDetail_DigClip.shader";
        public const string MegaClipShaderPath = Folder + "/Moon/Shaders/XenoMegaLit_DigClip.shader";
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
            else if (what == "rebuild") RebuildScene();
            else if (what == "shadercheck") ShaderCheck();
        }

        [MenuItem("Tools/Xenoarch/Experimental/Voxel Patch Playtest/Create Tony's Moon Scene")]
        static void MenuScene() => CreateScene();

        [MenuItem("Tools/Xenoarch/Experimental/Voxel Patch Playtest/Rebuild Tony's Moon Scene (dig anywhere)")]
        static void MenuRebuild() => RebuildScene();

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

        static Material CreateDigMaterial(out string note)
        {
            note = "";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(DigMaterialPath);
            if (existing != null) { note = "pit material existed"; return existing; }
            var clip = AssetDatabase.LoadAssetAtPath<Shader>(MegaClipShaderPath);
            if (clip == null) { note = "pit clip shader missing: " + MegaClipShaderPath; return null; }
            var src = CreateMaterial(out string baseNote);
            var m = new Material(src) { name = "VoxelPatch_Moon_DigGround" };
            var keywords = m.shaderKeywords;
            m.shader = clip;               // same properties as Mega Lit, so every setting carries over
            m.shaderKeywords = keywords;
            AssetDatabase.CreateAsset(m, DigMaterialPath);
            note = "pit material created on " + clip.name + " (from " + baseNote + ")";
            return m;
        }

        /// <summary>Dig-anywhere layout of the scene: no slab host; moon site + dig field; player spawn next to the landing anchor.</summary>
        static string Configure(Scene scene, Material digMat)
        {
            var sb = new StringBuilder();
            int removed = 0;
            VoxelPatchMoonSite site = null; VoxelPatchMoonDigField field = null; GameObject player = null;
            foreach (var go in scene.GetRootGameObjects())
            {
                if (go.GetComponentInChildren<VoxelPatchPlaytestHost>(true) != null) { UnityEngine.Object.DestroyImmediate(go); removed++; continue; }
                if (site == null) site = go.GetComponentInChildren<VoxelPatchMoonSite>(true);
                if (field == null) field = go.GetComponentInChildren<VoxelPatchMoonDigField>(true);
                if (player == null && PrefabUtility.GetCorrespondingObjectFromSource(go) != null &&
                    AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(go)) == PlayerPrefabPath) player = go;
            }
            sb.Append("removed ").Append(removed).Append(" slab host object(s)");
            if (site == null)
            {
                var siteGo = new GameObject("Tony's Moon Site (builds the moon at Play)");
                SceneManager.MoveGameObjectToScene(siteGo, scene);
                site = siteGo.AddComponent<VoxelPatchMoonSite>();
                sb.Append(", created moon site");
            }
            site.gameObject.name = "Tony's Moon Site (builds the moon at Play)";
            site.landscapeClipShader = AssetDatabase.LoadAssetAtPath<Shader>(LandscapeClipShaderPath);
            site.groundMaterial = digMat;
            site.regolithAlbedo = AssetDatabase.LoadAssetAtPath<Texture2D>(RegolithAlbedoPath);
            site.spawnOffset = new Vector2(0f, -6f);
            EditorUtility.SetDirty(site);
            if (field == null)
            {
                var fieldGo = new GameObject("Dig Field (free dig anywhere, runtime pits)");
                SceneManager.MoveGameObjectToScene(fieldGo, scene);
                field = fieldGo.AddComponent<VoxelPatchMoonDigField>();
                sb.Append(", created dig field");
            }
            field.site = site;
            EditorUtility.SetDirty(field);
            if (player != null) { player.transform.position = new Vector3(0f, 3f, -6f); sb.Append(", player kept"); }
            else sb.Append(", WARNING no XA_Player instance");
            sb.Append(site.landscapeClipShader != null ? ", moon clip shader set" : ", WARNING moon clip shader missing");
            sb.Append(digMat != null ? ", pit material set" : ", WARNING pit material missing");
            EditorSceneManager.MarkSceneDirty(scene);
            return sb.ToString();
        }

        /// <summary>Compiles every pass of the two experimental clip shaders (current graphics API) and reports their errors and warnings.</summary>
        static void ShaderCheck()
        {
            if (Busy) { Result("MOON shadercheck SKIPPED: editor busy"); return; }
            var sb = new StringBuilder("MOON shadercheck:");
            foreach (var (path, kw) in new[] { (LandscapeClipShaderPath, "_SGT_SHAPE_SPHERE"), (MegaClipShaderPath, "_XM_TRIPLANAR") })
            {
                var sh = AssetDatabase.LoadAssetAtPath<Shader>(path);
                if (sh == null) { sb.Append(" [").Append(path).Append(": MISSING]"); continue; }
                var m = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
                m.EnableKeyword(kw);
                try { for (int i = 0; i < m.passCount; i++) ShaderUtil.CompilePass(m, i, true); }
                finally { UnityEngine.Object.DestroyImmediate(m); }
                var msgs = ShaderUtil.GetShaderMessages(sh);
                int err = 0, warn = 0;
                foreach (var x in msgs) { if (x.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error) err++; else warn++; }
                sb.Append(" [").Append(sh.name).Append(": passes ").Append(sh.passCount).Append(", errors ").Append(err).Append(", warnings ").Append(warn)
                  .Append(", supported ").Append(sh.isSupported).Append(", hasError ").Append(ShaderUtil.ShaderHasError(sh)).Append(']');
                foreach (var x in msgs) if (x.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                    Debug.LogError($"[VoxelPatch shadercheck] {sh.name}: {x.message} ({x.file}:{x.line}, {x.platform})");
                // Warnings go into the result file only (not the Console), so they can be compared run to run.
                foreach (var x in msgs) if (x.severity != UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                    sb.Append("\n    warning: ").Append(x.message).Append(" (").Append(System.IO.Path.GetFileName(x.file)).Append(':').Append(x.line).Append(')');
            }
            Result(sb.ToString());
        }

        static void RebuildScene()
        {
            if (Busy) { Result("MOON rebuild SKIPPED: editor busy"); return; }
            if (!File.Exists(ScenePath)) { CreateScene(); return; }
            var loaded = SceneManager.GetSceneByPath(ScenePath);
            bool wasLoaded = loaded.IsValid() && loaded.isLoaded;
            if (wasLoaded && loaded.isDirty)
            {
                Result("MOON rebuild REFUSED: " + ScenePath + " is open with unsaved changes; nothing was changed or saved");
                return;
            }
            var digMat = CreateDigMaterial(out string matNote);
            var scene = wasLoaded ? loaded : EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Additive);
            string what;
            try
            {
                what = Configure(scene, digMat);
                EditorSceneManager.SaveScene(scene, ScenePath);
            }
            finally
            {
                if (!wasLoaded) EditorSceneManager.CloseScene(scene, true);
            }
            AssetDatabase.SaveAssets();
            Result("MOON scene rebuilt: " + ScenePath + " (" + what + "; " + matNote + "; scene was " + (wasLoaded ? "open, clean" : "closed") + ")");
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
                var player = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                player.transform.position = new Vector3(0f, 3f, -6f);   // held here until the moon is ready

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
                Configure(scene, CreateDigMaterial(out _));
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
