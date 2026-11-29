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
    /// Tooling for the Mega shaders. Drop Temp/megashader_check.trigger to (1) create the test materials in
    /// Assets/_Project/Shaders/Mega/Tests (only missing ones, never overwrites) and (2) compile a representative set of
    /// variants per pass with ShaderData.Pass.CompileVariant, writing results to Logs/xenoarch_megashader_check.txt.
    /// Never touches scenes/prefabs, never enters Play mode. Also available from Tools/Xenoarch/Mega Shader.
    /// </summary>
    [InitializeOnLoad]
    static class XenoMegaShaderTools
    {
        const string Trigger = "Temp/megashader_check.trigger";
        const string LogPath = "Logs/xenoarch_megashader_check.txt";
        const string TestFolder = "Assets/_Project/Shaders/Mega/Tests";
        static double _next;

        static XenoMegaShaderTools() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 2.0;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (!File.Exists(Trigger)) return;
            File.Delete(Trigger);
            try { RunAll(); }
            catch (Exception e) { File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} EXCEPTION {e}\n"); }
        }

        [MenuItem("Tools/Xenoarch/Mega Shader/Create Test Materials + Compile Check")]
        static void RunAll()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"=== Mega shader check {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===");
            var mats = CreateTestMaterials(sb);
            CompileCheck(mats, sb);
            Directory.CreateDirectory("Logs");
            File.AppendAllText(LogPath, sb.ToString());
            Debug.Log("[XenoMega] check finished, see " + LogPath);
        }

        // ------------------------------------------------------------------ test materials
        static List<Material> CreateTestMaterials(StringBuilder sb)
        {
            if (!AssetDatabase.IsValidFolder(TestFolder)) AssetDatabase.CreateFolder("Assets/_Project/Shaders/Mega", "Tests");
            var list = new List<Material>();
            Material Make(string name, string shader, Action<Material> setup)
            {
                string path = $"{TestFolder}/{name}.mat";
                var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (existing != null) { list.Add(existing); return existing; }
                var sh = Shader.Find(shader);
                if (sh == null) { sb.AppendLine($"  MISSING SHADER {shader}"); return null; }
                var m = new Material(sh) { name = name, enableInstancing = true };
                setup(m);
                if (shader.Contains("Unlit")) XenoMegaUnlitGUI.SetupMaterial(m);
                else if (shader.Contains("Decal")) XenoMegaDecalGUI.SetupMaterial(m);
                else XenoMegaLitGUI.SetupMaterial(m);
                AssetDatabase.CreateAsset(m, path);
                sb.AppendLine($"  created {path}");
                list.Add(m);
                return m;
            }
            const string L = XenoMegaLitGUI.LitShader, T = XenoMegaLitGUI.TessShader;
            Make("M_Mega_Default", L, m => { });
            Make("M_Mega_WornMetal", L, m => { m.SetFloat("_Metallic", 1); m.SetFloat("_DetailEnabled", 1); m.SetFloat("_WearEnabled", 1); m.SetFloat("_WearLevel", 2); m.SetFloat("_RimEnabled", 1); });
            Make("M_Mega_SpecularWorkflow", L, m => { m.SetFloat("_WorkflowMode", 0); m.SetFloat("_ParallaxMode", 1); });
            Make("M_Mega_RockTriplanarDust", L, m => { m.SetFloat("_UVMode", 1); m.SetFloat("_CoverageEnabled", 1); m.SetFloat("_WetnessEnabled", 1); m.SetFloat("_DetailEnabled", 1); });
            Make("M_Mega_RegolithStochasticPOM", L, m => { m.SetFloat("_UVMode", 2); m.SetFloat("_ParallaxMode", 2); });
            Make("M_Mega_Foliage", L, m => { m.SetFloat("_AlphaClip", 1); m.SetFloat("_Cull", 0); m.SetFloat("_DoubleSidedNormalMode", 1); m.SetFloat("_MaterialModel", 4); m.SetFloat("_WindEnabled", 1); });
            Make("M_Mega_ClearCoatPaint", L, m => { m.SetFloat("_MaterialModel", 1); m.SetColor("_BaseColor", new Color(0.55f, 0.08f, 0.05f)); });
            Make("M_Mega_BrushedAniso", L, m => { m.SetFloat("_MaterialModel", 2); m.SetFloat("_Metallic", 1); m.SetFloat("_Smoothness", 0.75f); });
            Make("M_Mega_IridescentAlloy", L, m => { m.SetFloat("_MaterialModel", 3); m.SetFloat("_Metallic", 1); m.SetFloat("_Smoothness", 0.85f); });
            Make("M_Mega_DissolveTransparent", L, m => { m.SetFloat("_Surface", 1); m.SetFloat("_DissolveEnabled", 1); m.SetFloat("_Dissolve", 0.3f); m.SetColor("_EmissionColor", new Color(0.2f, 0.6f, 1f)); });
            Make("M_Mega_Tessellated", T, m => { m.SetFloat("_DetailEnabled", 1); m.SetFloat("_WindEnabled", 0); });
            Make("M_Mega_TessellatedWind", T, m => { m.SetFloat("_WindEnabled", 1); m.SetFloat("_AlphaClip", 1); });
            Make("M_MegaUnlit_Hologram", "Xenoarch/Mega Unlit", m => { m.SetFloat("_Surface", 1); m.SetFloat("_Blend", 2); m.SetFloat("_RimEnabled", 1); m.SetFloat("_SoftFadeEnabled", 1); m.SetVector("_UVScroll", new Vector4(0, 0.2f, 0, 0)); m.SetColor("_BaseColor", new Color(0.2f, 0.7f, 1f, 0.4f)); });
            Make("M_MegaUnlit_Screen", "Xenoarch/Mega Unlit", m => { m.SetColor("_EmissionColor", Color.white * 1.5f); m.SetFloat("_CastShadows", 0); });
            Make("M_MegaDecal_Default", "Xenoarch/Mega Decal", m => { m.SetFloat("_AffectMAOS", 1); m.SetFloat("_WearBreakup", 0.3f); });
            AssetDatabase.SaveAssets();
            return list.Where(m => m != null).ToList();
        }

        // ------------------------------------------------------------------ variant compile check
        static readonly string[] ForwardPipelineSet =
        {
            "_MAIN_LIGHT_SHADOWS_CASCADE", "_ADDITIONAL_LIGHTS", "_CLUSTER_LIGHT_LOOP", "_ADDITIONAL_LIGHT_SHADOWS",
            "_SHADOWS_SOFT", "_SHADOWS_SOFT_MEDIUM", "_SCREEN_SPACE_OCCLUSION", "_DBUFFER_MRT3", "_LIGHT_LAYERS",
            "_REFLECTION_PROBE_BLENDING", "_REFLECTION_PROBE_BOX_PROJECTION", "_LIGHT_COOKIES", "PROBE_VOLUMES_L1",
            "LOD_FADE_CROSSFADE", "_WRITE_RENDERING_LAYERS"
        };
        static readonly string[] ForwardLightmapSet = { "_MAIN_LIGHT_SHADOWS", "LIGHTMAP_ON", "DIRLIGHTMAP_COMBINED", "SHADOWS_SHADOWMASK", "LIGHTMAP_SHADOW_MIXING", "_ADDITIONAL_LIGHTS_VERTEX" };

        static void CompileCheck(List<Material> mats, StringBuilder sb)
        {
            var target = EditorUserBuildSettings.activeBuildTarget;
            int ok = 0, fail = 0;
            var seen = new HashSet<string>();
            foreach (var mat in mats)
            {
                var shader = mat.shader;
                var data = ShaderUtil.GetShaderData(shader);
                if (data == null || data.SubshaderCount == 0) { sb.AppendLine($"  {mat.name}: no shader data"); fail++; continue; }
                var sub = data.GetSubshader(0);
                var matKw = mat.shaderKeywords;
                for (int p = 0; p < sub.PassCount; p++)
                {
                    var pass = sub.GetPass(p);
                    if (!mat.GetShaderPassEnabled(PassLightMode(shader, p))) continue;
                    var sets = new List<string[]> { matKw };
                    bool fwd = pass.Name == "ForwardLit" || pass.Name == "DecalScreenSpaceProjector";
                    if (fwd) { sets.Add(matKw.Concat(ForwardPipelineSet).ToArray()); sets.Add(matKw.Concat(ForwardLightmapSet).ToArray()); }
                    if (pass.Name == "DBufferProjector") sets = new List<string[]> { matKw.Append("_DBUFFER_MRT3").ToArray(), matKw.Append("_DBUFFER_MRT1").ToArray() };
                    if (!pass.Name.StartsWith("Decal") && pass.Name != "DBufferProjector" && pass.Name != "Meta")
                    {
                        sets.Add(sets[sets.Count - 1].Concat(new[] { "DOTS_INSTANCING_ON" }).ToArray());
                        sets.Add(matKw.Append("INSTANCING_ON").ToArray());
                    }
                    if (pass.Name == "ShadowCaster") sets.Add(matKw.Append("_CASTING_PUNCTUAL_LIGHT_SHADOW").ToArray());
                    if (pass.Name == "DepthNormalsOnly") sets.Add(matKw.Append("_GBUFFER_NORMALS_OCT").ToArray());

                    foreach (var kw in sets)
                    {
                        string key = shader.name + "|" + pass.Name + "|" + string.Join(",", kw.OrderBy(k => k));
                        if (!seen.Add(key)) continue;
                        foreach (ShaderType stage in new[] { ShaderType.Vertex, ShaderType.Hull, ShaderType.Domain, ShaderType.Fragment })
                        {
                            if (!pass.HasShaderStage(stage)) continue;
                            var r = pass.CompileVariant(stage, kw, ShaderCompilerPlatform.D3D, target);
                            if (r.Success) { ok++; continue; }
                            fail++;
                            sb.AppendLine($"  FAIL {shader.name} / {pass.Name} / {stage} [{string.Join(" ", kw)}]");
                            foreach (var msg in r.Messages)
                                sb.AppendLine($"    {msg.severity} {msg.file}:{msg.line} {msg.message}");
                        }
                    }
                }
            }
            // Control: URP's own Lit with the same lightmap + DOTS set, to tell our bugs from tool/combination artefacts.
            var urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (urpLit != null)
            {
                var sub = ShaderUtil.GetShaderData(urpLit).GetSubshader(0);
                for (int p = 0; p < sub.PassCount; p++)
                {
                    var pass = sub.GetPass(p);
                    if (pass.Name != "ForwardLit") continue;
                    var kw = ForwardLightmapSet.Concat(new[] { "DOTS_INSTANCING_ON" }).ToArray();
                    var r = pass.CompileVariant(ShaderType.Fragment, kw, ShaderCompilerPlatform.D3D, target);
                    sb.AppendLine($"  CONTROL URP Lit ForwardLit lightmap+DOTS: {(r.Success ? "OK" : "FAIL " + string.Join(" | ", r.Messages.Select(m => m.message)))}");
                }
            }
            foreach (var name in new[] { XenoMegaLitGUI.LitShader, XenoMegaLitGUI.TessShader, "Xenoarch/Mega Unlit", "Xenoarch/Mega Decal" })
            {
                var sh = Shader.Find(name);
                if (sh == null) { sb.AppendLine($"  {name}: NOT FOUND"); continue; }
                foreach (var m in ShaderUtil.GetShaderMessages(sh))
                    sb.AppendLine($"  {name} message: {m.severity} {m.file}:{m.line} {m.message}");
                sb.AppendLine($"  {name}: hasErrors={ShaderUtil.ShaderHasError(sh)} srpBatcherCompatible={IsSrpBatcherCompatible(sh)}");
            }
            sb.AppendLine($"  compiled stage-variants OK={ok} FAIL={fail}");
        }

        static string PassLightMode(Shader shader, int pass)
        {
            var tag = shader.FindPassTagValue(pass, new UnityEngine.Rendering.ShaderTagId("LightMode"));
            return tag.name;
        }

        static string IsSrpBatcherCompatible(Shader shader)
        {
            try
            {
                var mi = typeof(ShaderUtil).GetMethod("GetSRPBatcherCompatibilityCode", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                if (mi == null) return "unknown";
                var code = mi.Invoke(null, new object[] { shader, 0 });
                return code.ToString() == "0" ? "yes" : "code " + code;
            }
            catch { return "unknown"; }
        }
    }
}
