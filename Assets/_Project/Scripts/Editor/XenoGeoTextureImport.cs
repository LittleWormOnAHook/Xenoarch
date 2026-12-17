using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Import settings for the shared geological terrain layers in Assets/_Project/Resources/XenoGeo (Genesis
    /// NatureManufacture / ANGRY MESH textures). Normals stay linear "Default" textures (the terrain shader unpacks
    /// xy from RG itself), albedo is sRGB with smoothness in alpha. 2048 max, BC7, trilinear + aniso 8, repeat.
    /// </summary>
    sealed class XenoGeoTextureImport : AssetPostprocessor
    {
        const string Folder = "Assets/_Project/Resources/XenoGeo/";

        void OnPreprocessTexture()
        {
            if (!assetPath.Replace('\\', '/').StartsWith(Folder)) return;
            var ti = (TextureImporter)assetImporter;
            string name = System.IO.Path.GetFileNameWithoutExtension(assetPath);
            bool normal = name.EndsWith("_N") || name.EndsWith("_NM");
            ti.textureType = TextureImporterType.Default;
            ti.sRGBTexture = !normal;
            ti.alphaSource = normal ? TextureImporterAlphaSource.None : TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = false;
            ti.mipmapEnabled = true;
            ti.wrapMode = TextureWrapMode.Repeat;
            ti.filterMode = FilterMode.Trilinear;
            ti.anisoLevel = 8;
            ti.maxTextureSize = 2048;
            ti.textureCompression = TextureImporterCompression.CompressedHQ;
            ti.isReadable = false;
        }
    }
}
