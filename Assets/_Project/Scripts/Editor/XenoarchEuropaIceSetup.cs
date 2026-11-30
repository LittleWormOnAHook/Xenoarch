using System.IO;
using System.Text;
using DMI.Xenoarch.World;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Builds URP Lit ice materials from the licensed ambientCG Ice002 / Ice004 textures already in
    /// Assets/Xenoarch_Free, and creates Resources/World/EuropaIceProfile if missing (hand-tuned counts survive).
    /// Touches no scene: ice is placed at runtime by EuropaIceDirector.
    /// </summary>
    public static class XenoarchEuropaIceSetup
    {
        public const string Trigger = "Temp/xenoarch_europa_ice.trigger";
        const string MatFolder = XenoarchSetup.Root + "/Art/Ice";
        const string ProfilePath = XenoarchSetup.ResourcesFolder + "/" + EuropaIceProfile.ResourcePath + ".asset";
        const string Ice002 = "Assets/Xenoarch_Free/Textures/ambientCG/Ice002/";
        const string Ice004 = "Assets/Xenoarch_Free/Textures/ambientCG/Ice004/";

        [MenuItem("Tools/Xenoarch/World/Build Europa Ice Materials + Profile")]
        public static void Menu() => RunFromTrigger();

        public static void RunFromTrigger()
        {
            var sb = new StringBuilder();
            Run(sb);
            Directory.CreateDirectory("Logs");
            File.WriteAllText("Logs/xenoarch_europa_ice.txt", sb.ToString());
            Debug.Log("[Xenoarch] Europa ice setup:\n" + sb);
        }

        public static void Run(StringBuilder log)
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) { log.AppendLine("URP Lit shader not found - skipped"); return; }
            XenoarchSetup.EnsureFolder(MatFolder);
            XenoarchSetup.EnsureFolder(Path.GetDirectoryName(ProfilePath).Replace('\\', '/'));

            var chunk = BuildMat("Ice_Formation", shader,
                Ice004 + "Ice004_2K-JPG_Color.jpg",
                Ice004 + "Ice004_2K-JPG_NormalGL.jpg",
                0.58f, log);
            var shelf = BuildMat("Ice_Shelf", shader,
                Ice002 + "Ice002_2K-JPG_Color.jpg",
                Ice002 + "Ice002_2K-JPG_NormalGL.jpg",
                0.76f, log);

            var profile = AssetDatabase.LoadAssetAtPath<EuropaIceProfile>(ProfilePath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<EuropaIceProfile>();
                AssetDatabase.CreateAsset(profile, ProfilePath);
                log.AppendLine("created " + ProfilePath);
            }
            else log.AppendLine("kept existing " + ProfilePath);
            if (chunk != null) profile.formationMaterial = chunk;
            if (shelf != null) profile.shelfMaterial = shelf;
            if (profile.bodyIds == null || profile.bodyIds.Count == 0)
                profile.bodyIds = new System.Collections.Generic.List<string> { EuropaIceProfile.EuropaBodyId };
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            log.AppendLine($"profile materials: formation={(chunk != null ? chunk.name : "missing")}, shelf={(shelf != null ? shelf.name : "missing")}");
        }

        static Material BuildMat(string name, Shader shader, string colorPath, string nrmPath, float smoothness, StringBuilder log)
        {
            string matPath = $"{MatFolder}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null) { mat = new Material(shader); AssetDatabase.CreateAsset(mat, matPath); log.AppendLine("created " + matPath); }
            else log.AppendLine("updated " + matPath);
            mat.shader = shader;
            var baseTex = AssetDatabase.LoadAssetAtPath<Texture2D>(colorPath);
            var nrm = AssetDatabase.LoadAssetAtPath<Texture2D>(nrmPath);
            if (baseTex != null) mat.SetTexture("_BaseMap", baseTex);
            else log.AppendLine("missing color " + colorPath);
            mat.SetColor("_BaseColor", Color.white);
            if (nrm != null) { mat.SetTexture("_BumpMap", nrm); mat.SetFloat("_BumpScale", 1f); mat.EnableKeyword("_NORMALMAP"); }
            else log.AppendLine("missing normal " + nrmPath);
            mat.SetFloat("_Smoothness", smoothness);
            mat.SetFloat("_Metallic", 0f);
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }
    }
}
