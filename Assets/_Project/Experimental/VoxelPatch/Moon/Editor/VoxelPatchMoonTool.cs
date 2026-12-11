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
            else if (what == "pitvariants") PitVariants();
            else if (what == "pitrender") PitRender();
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
            // The pit ground material as it is really used (its own keywords, e.g. _VX_STRATA): compile every pass and report.
            var dm = AssetDatabase.LoadAssetAtPath<Material>(DigMaterialPath);
            if (dm != null && dm.shader != null)
            {
                var m2 = new Material(dm) { hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    for (int i = 0; i < m2.passCount; i++) ShaderUtil.CompilePass(m2, i, true);
                    sb.Append("\n  pit material ").Append(dm.name).Append(" keywords [").Append(string.Join(" ", m2.shaderKeywords)).Append("] passes:");
                    for (int i = 0; i < m2.passCount; i++) sb.Append(" ").Append(m2.GetPassName(i)).Append("=").Append(ShaderUtil.IsPassCompiled(m2, i));
                    foreach (var x in ShaderUtil.GetShaderMessages(dm.shader)) if (x.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                    { sb.Append("\n    ERROR: ").Append(x.message).Append(" (").Append(System.IO.Path.GetFileName(x.file)).Append(":").Append(x.line).Append(")"); Debug.LogError($"[VoxelPatch shadercheck] pit material: {x.message} ({x.file}:{x.line})"); }
                }
                finally { UnityEngine.Object.DestroyImmediate(m2); }
            }
            Result(sb.ToString());
        }

        /// <summary>Compiles the pit material's passes with the global keywords a lit Play frame really has (cascade shadows, additional lights,
        /// SSAO, probe atlas, cookies, DBuffer ...), with and without _VX_STRATA, and reports errors per variant. No Play needed.</summary>
        static void PitVariants()
        {
            if (Busy) { Result("MOON pitvariants SKIPPED: editor busy"); return; }
            var dm = AssetDatabase.LoadAssetAtPath<Material>(DigMaterialPath);
            if (dm == null) { Result("MOON pitvariants: pit material missing"); return; }
            var globals = new[] { "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT", "_SHADOWS_SOFT_HIGH", "_ADDITIONAL_LIGHTS", "_ADDITIONAL_LIGHT_SHADOWS", "_CLUSTER_LIGHT_LOOP",
                                  "_REFLECTION_PROBE_BLENDING", "_REFLECTION_PROBE_BOX_PROJECTION", "_REFLECTION_PROBE_ATLAS", "_SCREEN_SPACE_OCCLUSION", "_LIGHT_COOKIES", "_DBUFFER_MRT3", "EVALUATE_SH_MIXED", "_LIGHT_LAYERS" };
            var sb = new StringBuilder("MOON pitvariants:");
            foreach (var g in globals) Shader.EnableKeyword(g);
            try
            {
                foreach (bool strata in new[] { true, false })
                {
                    var m = new Material(dm) { hideFlags = HideFlags.HideAndDontSave };
                    if (strata) m.EnableKeyword("_VX_STRATA"); else m.DisableKeyword("_VX_STRATA");
                    try
                    {
                        for (int i = 0; i < m.passCount; i++) ShaderUtil.CompilePass(m, i, true);
                        int err = 0;
                        foreach (var x in ShaderUtil.GetShaderMessages(dm.shader)) if (x.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                        { err++; sb.Append("\n    ERROR: ").Append(x.message).Append(" (").Append(System.IO.Path.GetFileName(x.file)).Append(":").Append(x.line).Append(")"); }
                        sb.Append("\n  strata ").Append(strata).Append(": errors ").Append(err).Append(", passes");
                        for (int i = 0; i < m.passCount; i++) sb.Append(" ").Append(m.GetPassName(i)).Append("=").Append(ShaderUtil.IsPassCompiled(m, i));
                    }
                    finally { UnityEngine.Object.DestroyImmediate(m); }
                }
            }
            finally { foreach (var g in globals) Shader.DisableKeyword(g); }
            Result(sb.ToString());
        }

        /// <summary>Edit-mode render test of the pit shader (no Play): a lit quad with regolith class data, drawn through the real URP camera with
        /// a fully "dug" mask, with the strata textures on, off and in the F10 debug view. Reports the share of pixels that are not the clear colour.</summary>
        static void PitRender()
        {
            if (Busy) { Result("MOON pitrender SKIPPED: editor busy"); return; }
            var dm = AssetDatabase.LoadAssetAtPath<Material>(DigMaterialPath);
            if (dm == null) { Result("MOON pitrender: pit material missing"); return; }
            var sb = new StringBuilder("MOON pitrender:");
            bool dirtyBefore = SceneManager.GetActiveScene().isDirty;
            GameObject camGo = null; Mesh mesh = null; Material mat = null; RenderTexture rt = null; Texture2D atlas = null, read = null;
            try
            {
                atlas = new Texture2D(320, 320, TextureFormat.RG16, false, true) { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
                var px = new byte[320 * 320 * 2]; for (int i = 0; i < px.Length; i++) px[i] = 255;
                atlas.SetPixelData(px, 0); atlas.Apply(false, false);
                Shader.SetGlobalTexture("_VX_DigMaskAtlas", atlas);
                var mats = new Matrix4x4[4]; for (int i = 0; i < 4; i++) mats[i] = Matrix4x4.identity;
                Shader.SetGlobalMatrixArray("_VX_DigMaskWorldToSite", mats);
                Shader.SetGlobalVector("_VX_DigMaskSlotOn", new Vector4(1, 0, 0, 0));
                Shader.SetGlobalVector("_VX_DigMaskParams", new Vector4(4f, 160f, 1f / 320f, 0f));
                Shader.SetGlobalVector("_VX_DigMaskHeight", new Vector4(-50f, 50f, 0f, 0f));
                Shader.SetGlobalVector("_VX_DigRim", new Vector4(0f, 1f, 3f, 8f));
                Shader.SetGlobalVector("_VX_DigRim2", new Vector4(0f, 0f, 1f, 0f));
                Shader.SetGlobalVector("_VX_DigRim3", new Vector4(0f, 1f, 0f, 0f));

                mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                mesh.SetVertices(new[] { new Vector3(5, 0, 5), new Vector3(5, 0, 35), new Vector3(35, 0, 35), new Vector3(35, 0, 5) });
                mesh.SetNormals(new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up });
                mesh.SetTangents(new[] { new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1) });
                mesh.SetUVs(0, new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) });
                var cls = new Vector4(0, 1, 0, 0);   // regolith
                mesh.SetUVs(2, new[] { cls, cls, cls, cls });
                mesh.SetUVs(3, new[] { Vector4.zero, Vector4.zero, Vector4.zero, Vector4.zero });
                mesh.SetColors(new[] { Color.white, Color.white, Color.white, Color.white });
                mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
                mesh.RecalculateBounds();

                camGo = new GameObject("pitrender cam") { hideFlags = HideFlags.HideAndDontSave };
                var cam = camGo.AddComponent<Camera>();
                var urpData = Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime");
                if (urpData != null) camGo.AddComponent(urpData);
                cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(1, 0, 1, 1);
                cam.fieldOfView = 40f; cam.nearClipPlane = 0.1f; cam.farClipPlane = 100f; cam.allowHDR = false; cam.allowMSAA = false;
                camGo.transform.SetPositionAndRotation(new Vector3(20, 10, 20), Quaternion.Euler(90, 0, 0));
                rt = new RenderTexture(256, 256, 24, RenderTextureFormat.ARGB32) { hideFlags = HideFlags.HideAndDontSave };
                cam.targetTexture = rt;
                read = new Texture2D(256, 256, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };

                foreach (var (label, ready, debug) in new[] { ("strata textures", true, false), ("arrays not bound (old look)", false, false), ("F10 debug colours", true, true), ("seam match at the moon edge (band, planet-fixed strata)", true, false) })
                {
                    // The seam case puts the mask right at the moon's clip edge (cut distance about 0) with the blend on; the others use a fully dug mask and the blend off.
                    bool seamCase = label.StartsWith("seam match");
                    { byte fill = seamCase ? (byte)128 : (byte)255; for (int fi = 0; fi < px.Length; fi++) px[fi] = fill; atlas.SetPixelData(px, 0); atlas.Apply(false, false); }
                    Shader.SetGlobalTexture("_VX_SeamMoonAlbedo", Texture2D.whiteTexture);
                    Shader.SetGlobalMatrix("_VX_SeamW2L", Matrix4x4.identity); Shader.SetGlobalMatrix("_VX_SeamStrataM", Matrix4x4.identity);
                    Shader.SetGlobalVector("_VX_SeamAnchorW", Vector4.zero); Shader.SetGlobalVector("_VX_SeamAnchorL", Vector4.zero); Shader.SetGlobalVector("_VX_SeamStrataA", Vector4.zero);
                    Shader.SetGlobalVector("_VX_SeamParams2", seamCase ? new Vector4(0f, 1f, 1f, 0f) : Vector4.zero);
                    Shader.SetGlobalVector("_VX_SeamParams", seamCase ? new Vector4(1f, 1.4f, 1f, 1f) : Vector4.zero);
                    VoxelPatchStrataTextures.Release();
                    if (ready) VoxelPatchStrataTextures.EnsureBound();
                    VoxelPatchStrataTextures.SetDebugView(debug);
                    mat = new Material(dm) { hideFlags = HideFlags.HideAndDontSave };
                    mat.EnableKeyword("_VX_STRATA");
                    for (int i = 0; i < mat.passCount; i++) ShaderUtil.CompilePass(mat, i, true);
                    Graphics.DrawMesh(mesh, Matrix4x4.identity, mat, 0, cam);
                    cam.Render();
                    var prev = RenderTexture.active; RenderTexture.active = rt;
                    read.ReadPixels(new Rect(0, 0, 256, 256), 0, 0); read.Apply(); RenderTexture.active = prev;
                    var cols = read.GetPixels32(); int shown = 0; double r = 0, g = 0, b = 0; bool nan = false;
                    foreach (var c in cols) { if (!(c.r > 250 && c.g < 5 && c.b > 250)) { shown++; r += c.r; g += c.g; b += c.b; } }
                    if (shown > 0) { r /= shown; g /= shown; b /= shown; }
                    sb.Append("\n  ").Append(label).Append(": drawn ").Append((100.0 * shown / cols.Length).ToString("0.0")).Append("% of pixels, mean RGB ")
                      .Append(r.ToString("0")).Append(",").Append(g.ToString("0")).Append(",").Append(b.ToString("0")).Append(nan ? " NaN" : "");
                    if (label == "strata textures") File.WriteAllBytes("Logs/VoxelPatch/pitrender_strata.png", read.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(mat); mat = null;
                }
                sb.Append("\n  strata status: ").Append(VoxelPatchStrataTextures.Status);
            }
            catch (Exception e) { sb.Append("\n  EXCEPTION ").Append(e); }
            finally
            {
                Shader.SetGlobalVector("_VX_DigMaskSlotOn", Vector4.zero);
                Shader.SetGlobalVector("_VX_SeamParams", Vector4.zero); Shader.SetGlobalVector("_VX_SeamParams2", Vector4.zero);
                VoxelPatchStrataTextures.SetDebugView(false);
                if (camGo != null) UnityEngine.Object.DestroyImmediate(camGo);
                if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
                if (mat != null) UnityEngine.Object.DestroyImmediate(mat);
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                if (atlas != null) UnityEngine.Object.DestroyImmediate(atlas);
                if (read != null) UnityEngine.Object.DestroyImmediate(read);
            }
            sb.Append("\n  active scene dirty before/after: ").Append(dirtyBefore).Append("/").Append(SceneManager.GetActiveScene().isDirty);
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
