// EXPERIMENTAL (strata textures, 10 Dec 2026). Binds the three baked geology Texture2DArrays (albedo, normal, HDRP mask; 5 slices in
// class order 0 spoil, 1 regolith, 2 sediment, 3 basalt, 4 iron ore) as globals for VX_StrataTex.hlsl in Xenoarch/Experimental/Mega Lit
// DigClip. The arrays are baked once into asset files next to the Genesis textures by the editor menu
// "Tools/Xenoarch/Experimental/Voxel Patch Phase 0/Bake Strata Texture Arrays" (VoxelPatchStrataBake). Nothing is built at runtime,
// on domain reload or per frame: if the baked assets are missing, the pit keeps its own look.
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    public static class VoxelPatchStrataTextures
    {
        public const string Folder = "Assets/_Project/Art/Textures/Ground/FromGenesis/StrataArrays/";
        public const string AlbedoArrayPath = Folder + "VX_Strata_Albedo.asset";
        public const string NormalArrayPath = Folder + "VX_Strata_Normal.asset";
        public const string MaskArrayPath = Folder + "VX_Strata_Mask.asset";

        static readonly int IdAlbedo = Shader.PropertyToID("_VX_StrataAlbedoArray");
        static readonly int IdNormal = Shader.PropertyToID("_VX_StrataNormalArray");
        static readonly int IdMask = Shader.PropertyToID("_VX_StrataMaskArray");
        static readonly int IdParams = Shader.PropertyToID("_VX_StrataParams");

        static Texture2DArray _albedo, _normal, _mask;
        static bool _tried, _bound;
        public static string Status { get; private set; } = "not loaded";
        public static bool Ready => _albedo != null && _normal != null && _mask != null;

        public static bool DebugView { get; private set; }
        public static float BlendContrast = 2f;

        /// <summary>Loads the baked arrays once and binds the globals. Cheap to call every frame (returns at once after the first call).</summary>
        public static void EnsureBound()
        {
            if (_bound && Ready) return;
            if (!_tried) { _tried = true; Load(); }
            if (!Ready) return;
            Shader.SetGlobalTexture(IdAlbedo, _albedo);
            Shader.SetGlobalTexture(IdNormal, _normal);
            Shader.SetGlobalTexture(IdMask, _mask);
            _bound = true;
            SetParams();
        }

        public static void SetDebugView(bool on)
        {
            DebugView = on;
            SetParams();
        }

        static void SetParams()
        {
            Shader.SetGlobalVector(IdParams, new Vector4(Ready ? 1f : 0f, DebugView ? 1f : 0f, BlendContrast, 0f));
        }

        static void Load()
        {
#if UNITY_EDITOR
            _albedo = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2DArray>(AlbedoArrayPath);
            _normal = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2DArray>(NormalArrayPath);
            _mask = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2DArray>(MaskArrayPath);
            Status = Ready
                ? $"loaded baked arrays, {_albedo.width}px, {_albedo.graphicsFormat} / {_normal.graphicsFormat} / {_mask.graphicsFormat}"
                : "baked strata arrays missing (menu: Voxel Patch Phase 0 > Bake Strata Texture Arrays)";
            if (!Ready) Debug.LogWarning("[VoxelPatch strata] " + Status);
#else
            Status = "player build: baked strata arrays are not referenced by any asset";
#endif
        }

        /// <summary>Forgets the cached references (the baked assets themselves are untouched).</summary>
        public static void Release()
        {
            _albedo = _normal = _mask = null;
            _tried = false; _bound = false;
            SetParams();
        }
    }
}