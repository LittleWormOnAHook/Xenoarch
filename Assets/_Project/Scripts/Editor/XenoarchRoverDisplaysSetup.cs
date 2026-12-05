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
        const string TriggerAtlas = "Temp/xenoarch_roverdisplays_atlas.trigger";
        const string AtlasDir = "Assets/_Project/Materials/RoverDisplays";
        const string AtlasMatPath = AtlasDir + "/RoverDisplays_Atlas.mat";
        const string AtlasPngPath = AtlasDir + "/RoverDisplays_AtlasPreview.png";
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
            if (File.Exists(TriggerAtlas))
            {
                File.Delete(TriggerAtlas);
                try { RunAtlas(); }
                catch (Exception e) { Log("FAILED " + e); }
                return;
            }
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

        /// <summary>
        /// One shared atlas material for the four screens: creates Assets/_Project/Materials/RoverDisplays/RoverDisplays_Atlas.mat
        /// (shader "Xenoarch/Lit Detail Full", the same shader the ship screens use) with the static preview atlas PNG, then puts it on the four
        /// screen renderers of the Grasshopper prefab, replacing the vendor screen material on those slots only. Vendor materials are never edited.
        /// An existing atlas material keeps the user's tweaks (only its textures / shader are repaired).
        /// </summary>
        [MenuItem("Xenoarch/Setup/Rover: Atlas Screen Material", priority = 66)]
        public static void RunAtlas()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Log("atlas: abort: exit Play Mode first"); return; }
            string path = AssetDatabase.GUIDToAssetPath(GrasshopperGuid);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) { Log("atlas: abort: Grasshopper prefab not found for guid " + GrasshopperGuid); return; }
            if (!File.Exists(AtlasPngPath)) { Log("atlas: abort: preview png missing " + AtlasPngPath); return; }

            // folders
            if (!AssetDatabase.IsValidFolder("Assets/_Project/Materials")) AssetDatabase.CreateFolder("Assets/_Project", "Materials");
            if (!AssetDatabase.IsValidFolder(AtlasDir)) AssetDatabase.CreateFolder("Assets/_Project/Materials", "RoverDisplays");

            // preview texture import settings (a 1024 preview is enough: the material samples it by UV fractions)
            AssetDatabase.ImportAsset(AtlasPngPath, ImportAssetOptions.ForceSynchronousImport);
            if (AssetImporter.GetAtPath(AtlasPngPath) is TextureImporter ti)
            {
                ti.textureType = TextureImporterType.Default;
                ti.sRGBTexture = true;
                ti.wrapMode = TextureWrapMode.Clamp;
                ti.mipmapEnabled = true;
                ti.filterMode = FilterMode.Trilinear;
                ti.anisoLevel = 4;
                ti.maxTextureSize = 2048;
                ti.alphaSource = TextureImporterAlphaSource.None;
                ti.SaveAndReimport();
            }
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(AtlasPngPath);
            if (tex == null) { Log("atlas: abort: preview png did not import"); return; }

            // material
            var shader = Shader.Find("Xenoarch/Lit Detail Full");
            bool lit = shader != null;
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) { Log("atlas: abort: no shader found"); return; }
            var mat = AssetDatabase.LoadAssetAtPath<Material>(AtlasMatPath);
            bool created = mat == null;
            if (created)
            {
                mat = new Material(shader) { name = "RoverDisplays_Atlas" };
                AssetDatabase.CreateAsset(mat, AtlasMatPath);
                // First-time defaults, taken from the ship screen look the rover used so far.
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
                if (mat.HasProperty("_XTint")) mat.SetColor("_XTint", Color.white);
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.5f);
                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
                if (mat.HasProperty("_XEmissionIntensity")) mat.SetFloat("_XEmissionIntensity", 1f);
                if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", new Color(1.4f, 1.6f, 1.8f));
                mat.DisableKeyword("_DETAIL_MULX2");
                mat.DisableKeyword("_DETAIL_SCALED");
            }
            else if (mat.shader != shader) mat.shader = shader;
            mat.EnableKeyword("_EMISSION");
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            foreach (var prop in new[] { "_BaseMap", "_EmissionMap", "_MainTex" })
                if (mat.HasProperty(prop)) { mat.SetTexture(prop, tex); mat.SetTextureScale(prop, Vector2.one); mat.SetTextureOffset(prop, Vector2.zero); }
            EditorUtility.SetDirty(mat);
            AssetDatabase.SaveAssets();
            Log($"atlas: material {(created ? "created" : "updated")} {AtlasMatPath} shader={mat.shader.name} (Xenoarch Lit Detail Full found={lit}) emission={mat.IsKeywordEnabled("_EMISSION")}");

            GameObject contents = null;
            try
            {
                contents = PrefabUtility.LoadPrefabContents(path);
                if (contents.GetComponent<RoverVehicle>() == null) { Log("atlas: abort: no RoverVehicle on prefab root"); return; }
                Log($"atlas: prefab root localScale before = {contents.transform.localScale}");
                var renderers = contents.GetComponentsInChildren<MeshRenderer>(true);
                foreach (var (screen, _) in Plan)
                {
                    var r = renderers.FirstOrDefault(x => x.name == screen);
                    if (r == null) { Log("atlas: abort: renderer " + screen + " not found"); return; }
                    var mf = r.GetComponent<MeshFilter>();
                    var mesh = mf != null ? mf.sharedMesh : null;
                    if (mesh != null)
                    {
                        // item 3: confirm the screen mesh UVs are 0-1 (read from the asset, so this works for non-readable meshes too)
                        var b = UvBounds(mesh);
                        Log($"atlas: {screen} mesh '{mesh.name}' UV bounds u[{b.x:0.####},{b.z:0.####}] v[{b.y:0.####},{b.w:0.####}] readable={mesh.isReadable}");
                    }
                    var mats = r.sharedMaterials;
                    Log($"atlas: {screen} slots before: [{string.Join(", ", mats.Select(m => m != null ? m.name : "null"))}]");
                    for (int i = 0; i < mats.Length; i++)
                        if (mats[i] != null && AssetDatabase.GetAssetPath(mats[i]).StartsWith(ScreenDir, StringComparison.OrdinalIgnoreCase)) mats[i] = mat;   // the vendor screen slot (matched by folder: the material asset names differ from the file names)
                    r.sharedMaterials = mats;
                    Log($"atlas: {screen} slots after:  [{string.Join(", ", r.sharedMaterials.Select(m => m != null ? m.name : "null"))}]");
                }
                PrefabUtility.SaveAsPrefabAsset(contents, path);
                Log("atlas: saved prefab asset");
            }
            finally
            {
                if (contents != null) PrefabUtility.UnloadPrefabContents(contents);
            }
            var saved = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (saved != null)
            {
                Log("atlas: verify root localScale = " + saved.transform.localScale);
                foreach (var (screen, _) in Plan)
                {
                    var r = saved.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault(x => x.name == screen);
                    Log("atlas: verify " + screen + " = [" + (r != null ? string.Join(", ", r.sharedMaterials.Select(m => m != null ? m.name : "null")) : "missing") + "]");
                }
            }
            Log("atlas: done");
        }

        /// <summary>(minU, minV, maxU, maxV) of a mesh's UV0, read from the serialized mesh data.</summary>
        static Vector4 UvBounds(Mesh mesh)
        {
            var uvs = new System.Collections.Generic.List<Vector2>();
            try { mesh.GetUVs(0, uvs); } catch { return new Vector4(float.NaN, float.NaN, float.NaN, float.NaN); }
            if (uvs.Count == 0) return new Vector4(float.NaN, float.NaN, float.NaN, float.NaN);
            var b = new Vector4(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
            foreach (var uv in uvs) { b.x = Mathf.Min(b.x, uv.x); b.y = Mathf.Min(b.y, uv.y); b.z = Mathf.Max(b.z, uv.x); b.w = Mathf.Max(b.w, uv.y); }
            return b;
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
