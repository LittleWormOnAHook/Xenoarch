using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.EditorTools.Art
{
    /// <summary>
    /// Compiles the Xenoarch Lit Detail shaders' passes for D3D11/12 and Vulkan with a few keyword sets and writes the
    /// result to Logs/xeno_shadercheck.txt. Run from the menu or by touching Temp/xeno_shadercheck.trigger.
    /// </summary>
    [InitializeOnLoad]
    public static class XenoShaderCheck
    {
        const string Trigger = "Temp/xeno_shadercheck.trigger";
        const string Out = "Logs/xeno_shadercheck.txt";
        static readonly string[] Shaders = { "Xenoarch/Lit Detail Full", "Xenoarch/Lit Detail Full Tessellated" };
        static readonly string[][] KeywordSets =
        {
            new string[0],
            new[] { "_NORMALMAP", "_METALLICSPECGLOSSMAP", "_EMISSION", "_XWEAR" },
            new[] { "_NORMALMAP", "_DETAIL_MULX2", "_XWEAR", "_XTESS_ON" },
            new[] { "_XTESS_ON", "_CASTING_PUNCTUAL_LIGHT_SHADOW" },
        };

        static XenoShaderCheck() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (!File.Exists(Trigger) || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
            File.Delete(Trigger);
            Run();
        }

        [MenuItem("Xenoarch/Ship Skins/Check Lit Detail Shaders")]
        public static void Run()
        {
            var sb = new StringBuilder();
            int fails = 0;
            var targets = new[] { (ShaderCompilerPlatform.D3D, "D3D"), (ShaderCompilerPlatform.Vulkan, "Vulkan") };
            foreach (var name in Shaders)
            {
                var sh = Shader.Find(name);
                if (sh == null) { sb.AppendLine($"MISSING shader {name}"); fails++; continue; }
                sb.AppendLine($"== {name}  hasErrors={ShaderUtil.ShaderHasError(sh)}");
                foreach (var m in ShaderUtil.GetShaderMessages(sh)) { sb.AppendLine($"  import msg [{m.severity}] {m.message} ({m.file}:{m.line})"); if (m.severity == ShaderCompilerMessageSeverity.Error) fails++; }
                var data = ShaderUtil.GetShaderData(sh);
                for (int s = 0; s < data.SubshaderCount; s++)
                {
                    var sub = data.GetSubshader(s);
                    for (int p = 0; p < sub.PassCount; p++)
                    {
                        var pass = sub.GetPass(p);
                        bool tess = name.Contains("Tessellated") && (pass.Name == "ForwardLit" || pass.Name == "GBuffer" || pass.Name == "ShadowCaster" || pass.Name == "DepthOnly" || pass.Name == "DepthNormals");
                        var stages = tess ? new[] { ShaderType.Vertex, ShaderType.Hull, ShaderType.Domain, ShaderType.Fragment } : new[] { ShaderType.Vertex, ShaderType.Fragment };
                        foreach (var (plat, pname) in targets)
                            foreach (var kws in KeywordSets)
                                foreach (var st in stages)
                                {
                                    var r = pass.CompileVariant(st, kws, plat, BuildTarget.StandaloneWindows64);
                                    if (!r.Success) fails++;
                                    if (!r.Success || r.Messages.Length > 0)
                                    {
                                        sb.AppendLine($"  {pass.Name} {pname} {st} [{string.Join(" ", kws)}] success={r.Success}");
                                        foreach (var m in r.Messages) sb.AppendLine($"    [{m.severity}] {m.message} ({m.file}:{m.line})");
                                    }
                                }
                        sb.AppendLine($"  pass {pass.Name}: checked ({(tess ? "VS/HS/DS/PS" : "VS/PS")})");
                    }
                }
            }
            sb.Insert(0, $"{System.DateTime.Now:yyyy-MM-dd HH:mm:ss} shader check: {(fails == 0 ? "ALL OK" : fails + " FAILURES")}\n");
            File.WriteAllText(Out, sb.ToString());
            Debug.Log("[XenoShaderCheck] " + (fails == 0 ? "ALL OK" : fails + " failures") + " -> " + Out);
        }
    }
}
