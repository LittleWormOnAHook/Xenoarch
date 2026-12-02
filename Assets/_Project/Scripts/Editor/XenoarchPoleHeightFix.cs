using System.IO;
using DMI.Xenoarch.Integrations.PlanetForge;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Builds a pole-corrected copy of Tony's Moon''s equirectangular heightmap (Planet Forge ExampleHeightmap)
    /// without touching anything under Assets/Plugins/CW. Armed by the menu or Temp/xenoarch_polefix.trigger.
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchPoleHeightFix
    {
        public const string Trigger = "Temp/xenoarch_polefix.trigger";
        const string SourceTif = "Assets/Plugins/CW/Planet Forge/Heightmaps/Heightmap1.tif";

        static XenoarchPoleHeightFix() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (!File.Exists(Trigger)) return;
            File.Delete(Trigger);
            Run();
        }

        [MenuItem("Xenoarch/Planet/Fix Tony's Moon heightmap poles")]
        public static void Run()
        {
            var src = LoadSource();
            if (src == null) { Debug.LogWarning("[PoleFix] no source heightmap (Planet Forge ExampleHeightmap)."); return; }
            var fixedMap = PlanetHeightPoleFix.Apply(src);
            if (fixedMap == null) { Debug.LogWarning("[PoleFix] apply failed."); return; }

            string path = PlanetHeightPoleFix.OutputPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var png = fixedMap.EncodeToPNG();
            File.WriteAllBytes(path, png);
            if (fixedMap.hideFlags == HideFlags.HideAndDontSave && fixedMap != src) Object.DestroyImmediate(fixedMap);

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var imp = AssetImporter.GetAtPath(path) as TextureImporter;
            if (imp != null)
            {
                imp.sRGBTexture = false;
                imp.mipmapEnabled = false;
                imp.isReadable = true;
                imp.wrapMode = TextureWrapMode.Repeat;
                imp.filterMode = FilterMode.Bilinear;
                imp.textureCompression = TextureImporterCompression.Uncompressed;
                imp.maxTextureSize = 4096;
                imp.alphaSource = TextureImporterAlphaSource.None;
                imp.npotScale = TextureImporterNPOTScale.None;
                imp.SaveAndReimport();
            }
            var asset = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (asset != null) asset.name = "TonysMoon_Height_" + PlanetHeightPoleFix.NameTag;
            Debug.Log($"[PoleFix] wrote {path} ({(asset != null ? asset.width + "x" + asset.height : "imported")}) from '{src.name}'.");
        }

        static Texture2D LoadSource()
        {
            return AssetDatabase.LoadAssetAtPath<Texture2D>(SourceTif);
        }
    }
}