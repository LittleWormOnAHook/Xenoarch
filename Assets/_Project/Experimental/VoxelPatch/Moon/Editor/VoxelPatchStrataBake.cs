// EXPERIMENTAL (strata textures, 10 Dec 2026). Bakes the three geology Texture2DArrays once into asset files next to the Genesis
// textures (FromGenesis/StrataArrays). GPU copy of the already-imported compressed mips (Graphics.CopyTexture): no GetPixels, no CPU
// decompression. On demand only: the menu item, or the trigger file Temp/xenoarch_strata_bake.trigger. Never on domain reload.
using System.IO;
using DMI.Xenoarch.Experimental.VoxelPatch.Moon;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon.EditorTools
{
    [InitializeOnLoad]
    public static class VoxelPatchStrataBake
    {
        public const string Trigger = "Temp/xenoarch_strata_bake.trigger";
        const string Root = "Assets/_Project/Art/Textures/Ground/FromGenesis/";

        // Slice = geology class id: 0 spoil, 1 regolith, 2 sediment, 3 basalt, 4 iron ore.
        static readonly string[] Albedo =
        {
            Root + "Set01_TC_Rock0005/Io4K_Set01_TC_Rock0005_Color.jpg",
            Root + "Set05_Ash_Regolith/Io4K_Set05_ACG_Ground099_Color.jpg",
            Root + "Set01_ACG_Rock030/Io4K_Set01_ACG_Rock030_Color.jpg",
            Root + "Set01_ACG_Rock031/Io4K_Set01_ACG_Rock031_Color.jpg",
            Root + "MarRocks/MarRocks_COL.tga",
        };
        static readonly string[] Normal =
        {
            Root + "Set01_TC_Rock0005/Io4K_Set01_TC_Rock0005_Normal.png",
            Root + "Set05_Ash_Regolith/Io4K_Set05_ACG_Ground099_Normal.png",
            Root + "Set01_ACG_Rock030/Io4K_Set01_ACG_Rock030_Normal.png",
            Root + "Set01_ACG_Rock031/Io4K_Set01_ACG_Rock031_Normal.png",
            Root + "MarRocks/MarRocks_NRM.png",
        };
        static readonly string[] Mask =
        {
            Root + "Set01_TC_Rock0005/Io4K_Set01_TC_Rock0005_MaskHDRP.png",
            Root + "Set05_Ash_Regolith/Io4K_Set05_ACG_Ground099_MaskHDRP.png",
            Root + "Set01_ACG_Rock030/Io4K_Set01_ACG_Rock030_MaskHDRP.png",
            Root + "Set01_ACG_Rock031/Io4K_Set01_ACG_Rock031_MaskHDRP.png",
            Root + "MarRocks/MarRocks_HDRP_Mask.png",
        };

        static VoxelPatchStrataBake() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (!File.Exists(Trigger)) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            File.Delete(Trigger);
            Bake();
        }

        [MenuItem("Tools/Xenoarch/Experimental/Voxel Patch Phase 0/Bake Strata Texture Arrays")]
        public static void Bake()
        {
            Directory.CreateDirectory(VoxelPatchStrataTextures.Folder);
            var sb = new System.Text.StringBuilder("STRATA bake:");
            sb.Append(BakeOne(Albedo, VoxelPatchStrataTextures.AlbedoArrayPath));
            sb.Append(BakeOne(Normal, VoxelPatchStrataTextures.NormalArrayPath));
            sb.Append(BakeOne(Mask, VoxelPatchStrataTextures.MaskArrayPath));
            AssetDatabase.SaveAssets();
            VoxelPatchStrataTextures.Release();   // re-load the freshly baked assets on the next bind
            Directory.CreateDirectory("Logs/VoxelPatch");
            File.WriteAllText("Logs/VoxelPatch/strata_bake.txt", $"{System.DateTime.Now:yyyy-MM-dd HH:mm:ss} {sb}\n");
            Debug.Log("[VoxelPatch strata] " + sb);
        }

        static string BakeOne(string[] paths, string outPath)
        {
            var src = new Texture2D[paths.Length];
            for (int i = 0; i < paths.Length; i++)
            {
                src[i] = AssetDatabase.LoadAssetAtPath<Texture2D>(paths[i]);
                if (src[i] == null) return $" [{Path.GetFileName(outPath)}: missing {paths[i]}]";
            }
            var s0 = src[0];
            for (int i = 1; i < src.Length; i++)
                if (src[i].width != s0.width || src[i].height != s0.height || src[i].graphicsFormat != s0.graphicsFormat || src[i].mipmapCount != s0.mipmapCount)
                    return $" [{Path.GetFileName(outPath)}: slice {i} differs ({src[i].width}px {src[i].graphicsFormat} mips {src[i].mipmapCount}) from slice 0 ({s0.width}px {s0.graphicsFormat} mips {s0.mipmapCount})]";
            if (!SystemInfo.copyTextureSupport.HasFlag(UnityEngine.Rendering.CopyTextureSupport.Basic))
                return $" [{Path.GetFileName(outPath)}: Graphics.CopyTexture unsupported]";

            var arr = new Texture2DArray(s0.width, s0.height, src.Length, s0.graphicsFormat, TextureCreationFlags.MipChain, s0.mipmapCount)
            { name = Path.GetFileNameWithoutExtension(outPath), wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = Mathf.Max(1, s0.anisoLevel) };
            for (int i = 0; i < src.Length; i++)
                for (int mip = 0; mip < s0.mipmapCount; mip++)
                    Graphics.CopyTexture(src[i], 0, mip, arr, i, mip);

            var existing = AssetDatabase.LoadAssetAtPath<Texture2DArray>(outPath);
            if (existing != null)
            {
                EditorUtility.CopySerialized(arr, existing);
                Object.DestroyImmediate(arr);
                EditorUtility.SetDirty(existing);
            }
            else AssetDatabase.CreateAsset(arr, outPath);

            long bytes = File.Exists(outPath) ? new FileInfo(outPath).Length : 0;
            return $" [{Path.GetFileName(outPath)}: {s0.width}px x {src.Length} slices, {s0.graphicsFormat}, mips {s0.mipmapCount}, {bytes / 1048576.0:0.0} MB on disk]";
        }
    }
}