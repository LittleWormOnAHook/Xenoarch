using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;

namespace Xenoarch.Shaders.Editor
{
    /// <summary>
    /// Generates the procedural wear textures (albedo + alpha mask, tangent-space normal, emission mask where the type glows)
    /// for the "Xenoarch/Decals/Wear" shader, builds a normal map for the existing "Scratches" decal texture, and creates
    /// one example material per type. Menu: Tools > Xenoarch > Decals > Wear Generator.
    /// Trigger file (for agents): Temp/decalwear.trigger containing "all", "textures", "materials", "scratchesnormal" or "check".
    /// Never touches scenes or prefabs. Existing materials are never overwritten unless you tick that in the window.
    /// </summary>
    [InitializeOnLoad]
    public class XenoDecalWearGenerator : EditorWindow
    {
        public const string TexRoot = "Assets/_Project/Art/Decals/Wear";
        public const string MatFolder = "Assets/_Project/Materials";
        public const string ExistingScratchesSource = "Assets/_Project/Texure-Materials/Textures/Scratches.png";
        public const string ExistingNormalPath = TexRoot + "/ScratchesExisting/T_Wear_ScratchesExisting_Normal.png";
        const string Trigger = "Temp/decalwear.trigger";
        const string LogPath = "Logs/xenoarch_decalwear.txt";
        static readonly int TypeCount = Enum.GetValues(typeof(WearType)).Length;

        [SerializeField] int seed = 1337;
        [SerializeField] int resolution = 1024;
        [SerializeField] bool extreme;
        [SerializeField] float globalAmount = 1f;
        [SerializeField] float normalMultiplier = 1f;
        [SerializeField] bool overwriteMaterials;
        [SerializeField] bool[] include;
        [SerializeField] float[] amount;
        [SerializeField] int[] seedOffset;
        [SerializeField] float existingNormalStrength = 3f;
        [SerializeField] bool existingInvert;
        Vector2 _scroll;
        static double _next;

        static XenoDecalWearGenerator() { EditorApplication.update += Poll; }

        void EnsureArrays()
        {
            if (include == null || include.Length != TypeCount) include = Enumerable.Repeat(true, TypeCount).ToArray();
            if (amount == null || amount.Length != TypeCount) amount = Enumerable.Repeat(1f, TypeCount).ToArray();
            if (seedOffset == null || seedOffset.Length != TypeCount) seedOffset = new int[TypeCount];
        }

        [MenuItem("Tools/Xenoarch/Decals/Wear Generator")]
        static void Open() { GetWindow<XenoDecalWearGenerator>("Decal Wear Generator"); }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 2.0;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (!File.Exists(Trigger)) return;
            string cmd = File.ReadAllText(Trigger).Trim().ToLowerInvariant();
            File.Delete(Trigger);
            var g = CreateInstance<XenoDecalWearGenerator>();
            try { g.Run(string.IsNullOrEmpty(cmd) ? "all" : cmd); }
            catch (Exception e) { Log("EXCEPTION " + e); Debug.LogError("[XenoDecalWear] " + e); }
            finally { DestroyImmediate(g); }
        }

        void OnGUI()
        {
            EnsureArrays();
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.LabelField("Global", EditorStyles.boldLabel);
            seed = EditorGUILayout.IntField("Seed", seed);
            resolution = EditorGUILayout.IntPopup("Resolution", resolution, new[] { "512", "1024", "2048" }, new[] { 512, 1024, 2048 });
            globalAmount = EditorGUILayout.Slider("Amount (all types)", globalAmount, 0.1f, 3f);
            normalMultiplier = EditorGUILayout.Slider("Normal Strength x", normalMultiplier, 0f, 6f);
            extreme = EditorGUILayout.Toggle("EXTREME (3x density, max sizes)", extreme);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Types   (include | amount | seed offset)", EditorStyles.boldLabel);
            foreach (WearType t in Enum.GetValues(typeof(WearType)))
            {
                int i = (int)t;
                using (new EditorGUILayout.HorizontalScope())
                {
                    include[i] = EditorGUILayout.ToggleLeft(t.ToString(), include[i], GUILayout.Width(150));
                    amount[i] = EditorGUILayout.Slider(amount[i], 0.1f, 3f);
                    seedOffset[i] = EditorGUILayout.IntField(seedOffset[i], GUILayout.Width(50));
                }
            }
            EditorGUILayout.HelpBox("Output: " + TexRoot + "/<Type>/  (Albedo with alpha mask, Normal, Emission for glowing types). Regenerating overwrites those PNGs only.", MessageType.None);
            if (GUILayout.Button("Generate Selected Textures")) Run("textures");

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Existing 'Scratches' decal texture", EditorStyles.boldLabel);
            existingNormalStrength = EditorGUILayout.Slider("Normal Strength", existingNormalStrength, 0f, 12f);
            existingInvert = EditorGUILayout.Toggle("Invert (scratches raised)", existingInvert);
            if (GUILayout.Button("Generate Scratches Normal Map")) Run("scratchesnormal");

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Materials (" + MatFolder + ")", EditorStyles.boldLabel);
            overwriteMaterials = EditorGUILayout.Toggle("Overwrite existing DecalWear_* materials", overwriteMaterials);
            if (GUILayout.Button("Create Example Materials")) Run("materials");
            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Do Everything")) Run("all");
                if (GUILayout.Button("Shader Compile Check")) Run("check");
            }
            EditorGUILayout.EndScrollView();
        }

        // ---------------------------------------------------------------------------------------------- orchestration
        void Run(string cmd)
        {
            EnsureArrays();
            var sb = new StringBuilder();
            sb.AppendLine($"=== Decal wear '{cmd}' {DateTime.Now:yyyy-MM-dd HH:mm:ss} seed={seed} res={resolution} extreme={extreme} ===");
            try
            {
                if (cmd == "all" || cmd == "textures") GenerateTextures(sb);
                if (cmd == "all" || cmd == "scratchesnormal") GenerateScratchesNormal(sb);
                if (cmd == "all" || cmd == "materials") CreateMaterials(sb);
                if (cmd == "all" || cmd == "check") CompileCheck(sb);
            }
            finally { EditorUtility.ClearProgressBar(); }
            AssetDatabase.SaveAssets();
            Log(sb.ToString());
            Debug.Log("[XenoDecalWear] '" + cmd + "' finished, see " + LogPath);
        }

        static void Log(string s)
        {
            Directory.CreateDirectory("Logs");
            File.AppendAllText(LogPath, s + "\n");
        }

        // ---------------------------------------------------------------------------------------------- textures
        public static string TexPath(WearType t, string kind) => $"{TexRoot}/{t}/T_Wear_{t}_{kind}.png";

        void GenerateTextures(StringBuilder sb)
        {
            var types = (WearType[])Enum.GetValues(typeof(WearType));
            for (int i = 0; i < types.Length; i++)
            {
                var t = types[i];
                if (!include[i]) continue;
                EditorUtility.DisplayProgressBar("Decal wear textures", t.ToString(), i / (float)types.Length);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var prm = new WearParams { n = resolution, seed = seed + seedOffset[i] * 131, amount = amount[i] * globalAmount, extreme = extreme };
                var maps = WearTypes.Build(t, prm);
                float ns = WearTypes.DefaultNormalStrength(t) * normalMultiplier * (extreme ? 2f : 1f);
                WritePng(TexPath(t, "Albedo"), WearMath.Albedo(maps), maps.n, maps.n);
                WritePng(TexPath(t, "Normal"), WearMath.NormalFromHeight(maps.h, maps.n, maps.n, ns, maps.tileable), maps.n, maps.n);
                string extra = "";
                if (maps.hasEmission) { WritePng(TexPath(t, "Emission"), WearMath.Emission(maps), maps.n, maps.n); extra = " + Emission"; }
                sb.AppendLine($"  {t}: Albedo + Normal{extra}  ({sw.ElapsedMilliseconds} ms, normal strength {ns:0.##})");
            }
        }

        void GenerateScratchesNormal(StringBuilder sb)
        {
            if (!File.Exists(ExistingScratchesSource)) { sb.AppendLine("  Scratches source texture not found: " + ExistingScratchesSource); return; }
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                if (!ImageConversion.LoadImage(tex, File.ReadAllBytes(ExistingScratchesSource), false)) { sb.AppendLine("  could not decode Scratches.png"); return; }
                int w = tex.width, h = tex.height;
                var px = tex.GetPixels32();
                byte amin = 255, amax = 0;
                foreach (var c in px) { if (c.a < amin) amin = c.a; if (c.a > amax) amax = c.a; }
                bool useAlpha = (amax - amin) > 24;
                var height = new float[w * h];
                for (int i = 0; i < px.Length; i++)
                {
                    float v = useAlpha ? px[i].a / 255f : (0.299f * px[i].r + 0.587f * px[i].g + 0.114f * px[i].b) / 255f;
                    height[i] = existingInvert ? v : -v;     // scratches read as grooves unless inverted
                }
                WearMath.BlurWH(height, w, h);
                var normal = WearMath.NormalFromHeight(height, w, h, existingNormalStrength, false);
                WritePng(ExistingNormalPath, normal, w, h);
                sb.AppendLine($"  Scratches normal: {ExistingNormalPath} ({w}x{h}, height from {(useAlpha ? "alpha" : "luminance")}, strength {existingNormalStrength:0.##}, {(existingInvert ? "raised" : "grooves")})");
            }
            finally { UnityEngine.Object.DestroyImmediate(tex); }
        }

        static void WritePng(string assetPath, Color32[] px, int w, int h)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(assetPath));
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            t.SetPixels32(px);
            File.WriteAllBytes(assetPath, t.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
        }

        // ---------------------------------------------------------------------------------------------- materials
        static Texture2D Tex(string path) => AssetDatabase.LoadAssetAtPath<Texture2D>(path);

        void CreateMaterials(StringBuilder sb)
        {
            var shader = Shader.Find(XenoDecalWearGUI.ShaderName);
            if (shader == null) { sb.AppendLine("  shader " + XenoDecalWearGUI.ShaderName + " not found"); return; }
            if (!AssetDatabase.IsValidFolder(MatFolder)) { sb.AppendLine("  materials folder missing: " + MatFolder); return; }

            void Make(string name, Texture2D albedo, Texture2D normal, Texture2D emission, Action<Material> setup)
            {
                string path = $"{MatFolder}/{name}.mat";
                var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (existing != null && !overwriteMaterials) { sb.AppendLine($"  kept existing {path}"); return; }
                var m = existing != null ? existing : new Material(shader) { name = name };
                m.shader = shader;
                if (existing != null) m.CopyPropertiesFromMaterial(new Material(shader));
                m.SetTexture("_BaseMap", albedo);
                m.SetTexture("_BumpMap", normal);
                if (emission != null) m.SetTexture("_EmissionMap", emission);
                setup(m);
                XenoDecalWearGUI.SetupMaterial(m);
                if (existing == null) AssetDatabase.CreateAsset(m, path); else EditorUtility.SetDirty(m);
                sb.AppendLine($"  {(existing == null ? "created" : "updated")} {path}");
            }

            foreach (WearType t in Enum.GetValues(typeof(WearType)))
            {
                var tt = t;
                Make("DecalWear_" + t, Tex(TexPath(t, "Albedo")), Tex(TexPath(t, "Normal")), Tex(TexPath(t, "Emission")), m => ConfigureType(m, tt));
            }
            Make("DecalWear_ScratchesExisting_Normal", Tex(ExistingScratchesSource), Tex(ExistingNormalPath), null, m =>
            {
                m.SetFloat("_AffectAlbedo", 1); m.SetFloat("_AffectNormal", 1); m.SetFloat("_NormalStrength", 1.5f);
                m.SetFloat("_EdgeFade", 0.03f);
            });
        }

        static void ConfigureType(Material m, WearType t)
        {
            void S(string n, float v) { if (m.HasProperty(n)) m.SetFloat(n, v); }
            void C(string n, float r, float g, float b, float a = 1f) { if (m.HasProperty(n)) m.SetColor(n, new Color(r, g, b, a)); }
            void Maos(float metal, float smooth, float opacity) { S("_AffectMAOS", 1); S("_Metallic", metal); S("_Smoothness", smooth); S("_MAOSOpacity", opacity); }
            S("_AffectAlbedo", 1); S("_AffectNormal", 1); S("_EdgeFade", 0.03f);
            switch (t)
            {
                case WearType.Scratches: S("_NormalStrength", 1.5f); Maos(1f, 0.85f, 0.9f); break;
                case WearType.RustSpots: S("_NormalStrength", 1.2f); Maos(0f, 0.12f, 1f); break;
                case WearType.ChippedPaint: S("_NormalStrength", 1.4f); Maos(0.9f, 0.55f, 1f); break;
                case WearType.ScorchBurn: S("_NormalStrength", 1f); Maos(0f, 0.2f, 0.7f); break;
                case WearType.GrimeStreaks: S("_NormalStrength", 1f); S("_Opacity", 0.9f); Maos(0f, 0.35f, 0.8f); break;
                case WearType.DentsImpacts: S("_NormalStrength", 1.6f); Maos(0.8f, 0.6f, 1f); break;
                case WearType.EdgeWear: S("_NormalStrength", 1.2f); S("_EdgeFade", 0.01f); Maos(1f, 0.7f, 1f); break;
                case WearType.PanelGlowLines:
                    S("_AffectEmission", 1); C("_EmissionColor", 0.05f, 0.85f, 1f); S("_EmissionIntensity", 6f);
                    S("_EmissionAnim", 1); S("_AnimSpeed", 0.35f); S("_AnimDepth", 0.35f); break;
                case WearType.HazardStripes:
                    S("_AffectEmission", 1); C("_EmissionColor", 1f, 0.75f, 0.05f); S("_EmissionIntensity", 0.6f);
                    S("_EmissionAnim", 2); S("_AnimSpeed", 0.8f); S("_AnimDepth", 0.35f); Maos(0f, 0.3f, 1f); break;
                case WearType.StencilMarkings:
                    S("_AffectEmission", 1); C("_EmissionColor", 1f, 0.6f, 0.15f); S("_EmissionIntensity", 1.2f); Maos(0f, 0.3f, 1f); break;
                case WearType.RunningLights:
                    S("_AffectEmission", 1); C("_EmissionColor", 1f, 0.55f, 0.08f); S("_EmissionIntensity", 8f);
                    S("_EmissionAnim", 4); S("_AnimChaseCount", 12); S("_AnimSpeed", 1.2f); S("_AnimDepth", 1f); break;
                case WearType.HeatTint:
                    S("_TintStrength", 0f); S("_AffectEmission", 1); C("_EmissionColor", 0f, 0f, 0f); S("_NormalStrength", 0.5f);
                    S("_HeatAmount", 1f); S("_HeatLevel", 1.1f); S("_HeatAngle", 0f); S("_HeatSharpness", 1.2f); S("_HeatNoise", 0.35f); S("_HeatGlow", 4f);
                    Maos(1f, 0.5f, 0.8f); break;
            }
        }

        // ---------------------------------------------------------------------------------------------- shader compile check
        static readonly string[] ForwardSet = { "_MAIN_LIGHT_SHADOWS_CASCADE", "_ADDITIONAL_LIGHTS", "_CLUSTER_LIGHT_LOOP", "_SHADOWS_SOFT_HIGH", "_LIGHT_COOKIES", "_ADDITIONAL_LIGHT_SHADOWS" };
        static readonly string[] AllFeatures = { "_MATERIAL_AFFECTS_NORMAL", "_MATERIAL_AFFECTS_EMISSION", "_DECALWEAR_ANGLEFADE", "_DECALWEAR_CHANNELMASK" };

        void CompileCheck(StringBuilder sb)
        {
            var shader = Shader.Find(XenoDecalWearGUI.ShaderName);
            if (shader == null) { sb.AppendLine("  shader not found: " + XenoDecalWearGUI.ShaderName); return; }
            var data = ShaderUtil.GetShaderData(shader);
            var target = EditorUserBuildSettings.activeBuildTarget;
            int ok = 0, fail = 0;
            if (data == null || data.SubshaderCount == 0) { sb.AppendLine("  no shader data (compile error?)"); }
            else
            {
                var sub = data.GetSubshader(0);
                var featureSets = new List<string[]>
                {
                    new string[0],
                    new[] { "_MATERIAL_AFFECTS_NORMAL" },
                    new[] { "_MATERIAL_AFFECTS_NORMAL", "_MATERIAL_AFFECTS_EMISSION" },
                    new[] { "_DECALWEAR_ANGLEFADE" },
                    new[] { "_DECALWEAR_CHANNELMASK" },
                    AllFeatures,
                };
                for (int p = 0; p < sub.PassCount; p++)
                {
                    var pass = sub.GetPass(p);
                    var sets = new List<string[]>();
                    foreach (var f in featureSets)
                    {
                        if (pass.Name == "DBufferProjector") { sets.Add(f.Append("_DBUFFER_MRT3").ToArray()); sets.Add(f.Append("_DBUFFER_MRT1").ToArray()); }
                        else if (pass.Name == "DecalScreenSpaceProjector") { sets.Add(f); sets.Add(f.Concat(ForwardSet).ToArray()); }
                        else sets.Add(f);
                    }
                    foreach (var kw in sets)
                        foreach (ShaderType stage in new[] { ShaderType.Vertex, ShaderType.Fragment })
                        {
                            if (!pass.HasShaderStage(stage)) continue;
                            var r = pass.CompileVariant(stage, kw, ShaderCompilerPlatform.D3D, target);
                            if (r.Success) { ok++; continue; }
                            fail++;
                            sb.AppendLine($"  FAIL {pass.Name} / {stage} [{string.Join(" ", kw)}]");
                            foreach (var msg in r.Messages) sb.AppendLine($"    {msg.severity} {msg.file}:{msg.line} {msg.message}");
                        }
                }
            }
            foreach (var msg in ShaderUtil.GetShaderMessages(shader)) sb.AppendLine($"  shader message: {msg.severity} {msg.file}:{msg.line} {msg.message}");
            sb.AppendLine($"  {XenoDecalWearGUI.ShaderName}: hasErrors={ShaderUtil.ShaderHasError(shader)} variants compiled OK={ok} FAIL={fail}");
        }
    }

    /// <summary>First-import settings for generated wear textures (only applies when the .meta has no settings yet, so manual tweaks stick).</summary>
    class XenoDecalWearImporter : AssetPostprocessor
    {
        static readonly string[] TileableFolders = { "Scratches", "RustSpots", "ChippedPaint", "ScorchBurn", "GrimeStreaks", "DentsImpacts" };

        void OnPreprocessTexture()
        {
            if (!assetPath.StartsWith(XenoDecalWearGenerator.TexRoot + "/", StringComparison.Ordinal)) return;
            var ti = (TextureImporter)assetImporter;
            if (!ti.importSettingsMissing) return;
            string fn = Path.GetFileNameWithoutExtension(assetPath);
            bool tile = TileableFolders.Any(f => assetPath.Contains("/" + f + "/"));
            ti.mipmapEnabled = true;
            ti.filterMode = FilterMode.Trilinear;
            ti.anisoLevel = 4;
            ti.isReadable = false;
            ti.maxTextureSize = 4096;
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.wrapMode = tile ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            ti.textureCompression = TextureImporterCompression.CompressedHQ;
            if (fn.EndsWith("_Normal", StringComparison.Ordinal))
            {
                ti.textureType = TextureImporterType.NormalMap;
                ti.convertToNormalmap = false;
            }
            else if (fn.EndsWith("_Emission", StringComparison.Ordinal))
            {
                ti.textureType = TextureImporterType.Default;
                ti.sRGBTexture = false;
                ti.alphaSource = TextureImporterAlphaSource.None;
            }
            else
            {
                ti.textureType = TextureImporterType.Default;
                ti.sRGBTexture = true;
                ti.alphaSource = TextureImporterAlphaSource.FromInput;
                ti.alphaIsTransparency = true;
            }
        }
    }
}
