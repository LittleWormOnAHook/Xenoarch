using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools.Art
{
    /// <summary>
    /// Material verifier. Touch Temp/xeno_matverify.trigger (contents "dump" or "reimport"); paths come from Temp/shaderaudit/verify_list.txt.
    /// "dump": logs the LOADED Material state (keywords, queue, colours, key floats, detail/emission maps, dirty flag) to Logs/xeno_matverify.txt.
    /// "reimport": dumps loaded state, force-reimports each asset from disk (ForceUpdate), then dumps again.
    /// Read-only apart from the reimport; never edits a material.
    /// </summary>
    [InitializeOnLoad]
    public static class XenoarchMatVerify
    {
        const string Trigger = "Temp/xeno_matverify.trigger";
        const string List = "Temp/shaderaudit/verify_list.txt";
        const string Out = "Logs/xeno_matverify.txt";

        static XenoarchMatVerify() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (!File.Exists(Trigger) || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            string mode = File.ReadAllText(Trigger).Trim();
            File.Delete(Trigger);
            Run(mode == "reimport" || mode == "unload", mode == "unload");
        }

        static void Run(bool reimport, bool unloadDirty = false)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{System.DateTime.Now:yyyy-MM-dd HH:mm:ss} matverify mode={(reimport ? "reimport" : "dump")}");
            if (!File.Exists(List)) { sb.AppendLine("no list"); File.WriteAllText(Out, sb.ToString()); return; }
            var paths = File.ReadAllLines(List);
            sb.AppendLine("== LOADED (before)");
            foreach (var p in paths) if (!string.IsNullOrWhiteSpace(p)) Dump(sb, p.Trim());
            if (reimport)
            {
                if (unloadDirty)
                {
                    // A dirty in-memory Material is NOT replaced by a reimport. Unload those objects so they reload from disk.
                    foreach (var p in paths)
                    {
                        if (string.IsNullOrWhiteSpace(p)) continue;
                        var mat = AssetDatabase.LoadAssetAtPath<Material>(p.Trim());
                        if (mat != null && EditorUtility.IsDirty(mat)) { sb.AppendLine("unloading dirty " + Path.GetFileName(p.Trim())); Resources.UnloadAsset(mat); }
                    }
                }
                foreach (var p in paths)
                    if (!string.IsNullOrWhiteSpace(p)) AssetDatabase.ImportAsset(p.Trim(), ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                sb.AppendLine("== LOADED (after ForceUpdate reimport)");
                foreach (var p in paths) if (!string.IsNullOrWhiteSpace(p)) Dump(sb, p.Trim());
            }
            File.WriteAllText(Out, sb.ToString());
            Debug.Log("[XenoarchMatVerify] wrote " + Out);
        }

        static void Dump(StringBuilder sb, string path)
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) { sb.AppendLine($"{Path.GetFileName(path)} MISSING"); return; }
            var kws = new System.Collections.Generic.List<string>(m.shaderKeywords); kws.Sort();
            string Col(string n) => m.HasProperty(n) ? m.GetColor(n).ToString("F3") : "-";
            string Flt(string n) => m.HasProperty(n) ? m.GetFloat(n).ToString("R") : "-";
            string Tex(string n) { if (!m.HasProperty(n)) return "-"; var t = m.GetTexture(n); return t ? t.name : "null"; }
            sb.AppendLine($"{Path.GetFileName(path)} dirty={EditorUtility.IsDirty(m)} shader={m.shader.name} queue={m.renderQueue} kw=[{string.Join(" ", kws)}]");
            sb.AppendLine($"   base={Col("_BaseColor")} xtint={Col("_XTint")} emis={Col("_EmissionColor")} xemI={Flt("_XEmissionIntensity")} smooth={Flt("_Smoothness")} metal={Flt("_Metallic")} surf={Flt("_Surface")} clip={Flt("_AlphaClip")} zw={Flt("_ZWrite")} wearLvl={Flt("_XWearLevel")}");
            sb.AppendLine($"   baseMap={Tex("_BaseMap")} emisMap={Tex("_EmissionMap")} detAlb={Tex("_DetailAlbedoMap")} detNrm={Tex("_DetailNormalMap")} xdetMask={Tex("_XDetailMaskMap")} detScale={Flt("_DetailAlbedoMapScale")}");
        }
    }
}
