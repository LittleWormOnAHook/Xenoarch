using UnityEngine;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Generic "this mesh shows one region of a shared atlas material" component. Put on a screen renderer whose material
    /// slot holds an atlas material (e.g. ShipScreens_Atlas.mat). It crops the atlas to this screen's region with a
    /// per-renderer MaterialPropertyBlock (_BaseMap_ST / _MainTex_ST / _EmissionMap_ST, applied to the mesh's own UVs, so
    /// orientation is exactly what the original vendor material had). Runs in edit mode and play mode; the block is never saved.
    ///
    /// The shared material stays the single place to tweak colour, emission, smoothness and metallic. Optional per-screen
    /// trims: <see cref="brightness"/> multiplies Emission Intensity (1 = follow the material, nothing overridden) and
    /// <see cref="smoothnessScale"/> scales the material's Smoothness (1 = follow the material). A trim that is not 1 is a
    /// snapshot of the material at the time it was applied; in edit mode it follows material changes live.
    /// Not for screens that a runtime script retargets to its own RenderTexture material (those keep their own setup).
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MeshRenderer))]
    public sealed class AtlasScreenRegion : MonoBehaviour
    {
        public const string AtlasMaterialName = "ShipScreens_Atlas";

        static readonly int BaseMapStId = Shader.PropertyToID("_BaseMap_ST");
        static readonly int MainTexStId = Shader.PropertyToID("_MainTex_ST");
        static readonly int EmissionMapStId = Shader.PropertyToID("_EmissionMap_ST");
        static readonly int EmissionIntensityId = Shader.PropertyToID("_XEmissionIntensity");
        static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");

        [Tooltip("Name of the atlas material this screen expects (the slot must hold a material with exactly this name).")]
        public string atlasMaterialName = AtlasMaterialName;
        [Tooltip("Material slot on the renderer that holds the atlas material.")]
        public int materialSlot = 0;
        [Tooltip("scale.xy / offset.zw applied to the mesh UVs: (regionW/atlasW, regionH/atlasH, regionX/atlasX, regionY/atlasY), origin bottom-left. Set by the setup tool.")]
        public Vector4 regionSt = new Vector4(1f, 1f, 0f, 0f);
        [Tooltip("Which source image this region came from (for reference only).")]
        public string imageName;
        [Tooltip("Per-screen Emission Intensity multiplier on top of the material. 1 = follow the material exactly.")]
        [Range(0f, 3f)] public float brightness = 1f;
        [Tooltip("Per-screen multiplier on the material's Smoothness. 1 = follow the material. The setup tool sets 0 on screens that were matte originally.")]
        [Range(0f, 1f)] public float smoothnessScale = 1f;

        MaterialPropertyBlock _block;
        float _seenIntensity = -1f, _seenSmooth = -1f;
        Renderer _r;

        Renderer R => _r != null ? _r : (_r = GetComponent<Renderer>());

        void OnEnable() { Apply(); }

        void OnValidate() { if (isActiveAndEnabled) Apply(); }

        void OnDisable()
        {
            // Play mode: other systems (ConsolePower, ShipSkinSwitcher) own the block lifetime. Edit mode: leave nothing behind.
            if (Application.isPlaying) return;
            var r = R;
            if (r != null && materialSlot >= 0 && materialSlot < r.sharedMaterials.Length) r.SetPropertyBlock(null, materialSlot);
        }

#if UNITY_EDITOR
        // Editor only (edit and play): follow tweaks made to the shared material (Inspector edits do not call OnValidate on us). Not in builds.
        void Update()
        {
            var m = AtlasMaterial();
            if (m == null) return;
            float inten = m.HasProperty(EmissionIntensityId) ? m.GetFloat(EmissionIntensityId) : 1f;
            float sm = m.HasProperty(SmoothnessId) ? m.GetFloat(SmoothnessId) : 0f;
            if (!Mathf.Approximately(inten, _seenIntensity) || !Mathf.Approximately(sm, _seenSmooth)) Apply();
        }
#endif

        Material AtlasMaterial()
        {
            var r = R;
            if (r == null) return null;
            var mats = r.sharedMaterials;
            if (materialSlot < 0 || materialSlot >= mats.Length) return null;
            var m = mats[materialSlot];
            return m != null && m.name == atlasMaterialName ? m : null;
        }

        /// <summary>Clears the per-slot property block so a live RenderTexture material is not cropped to an atlas region.</summary>
        public static void YieldToLive(Renderer r, int slot = 0)
        {
            if (r == null) return;
            if (slot >= 0 && slot < r.sharedMaterials.Length) r.SetPropertyBlock(null, slot);
        }

        /// <summary>Re-applies the atlas region after a live display restores this renderer's original material.</summary>
        public static void RestoreFromLive(Renderer r)
        {
            if (r == null) return;
            var c = r.GetComponent<AtlasScreenRegion>();
            if (c != null && c.isActiveAndEnabled) c.Apply();
        }

        /// <summary>Puts this screen's region (and optional trims) on the renderer. Safe to call any time.</summary>
        public void Apply()
        {
            var m = AtlasMaterial();
            if (m == null) return;                 // slot no longer holds the atlas material (runtime retarget or a swap): leave it alone
            var r = R;
            _block ??= new MaterialPropertyBlock();
            r.GetPropertyBlock(_block, materialSlot);
            _block.SetVector(BaseMapStId, regionSt);
            _block.SetVector(MainTexStId, regionSt);
            _block.SetVector(EmissionMapStId, regionSt);
            _seenIntensity = m.HasProperty(EmissionIntensityId) ? m.GetFloat(EmissionIntensityId) : 1f;
            _seenSmooth = m.HasProperty(SmoothnessId) ? m.GetFloat(SmoothnessId) : 0f;
            if (m.HasProperty(EmissionIntensityId) && !Mathf.Approximately(brightness, 1f))
                _block.SetFloat(EmissionIntensityId, _seenIntensity * brightness);
            else _block.SetFloat(EmissionIntensityId, _seenIntensity);     // explicit: keeps the block self-consistent when the trim returns to 1
            if (m.HasProperty(SmoothnessId))
                _block.SetFloat(SmoothnessId, _seenSmooth * smoothnessScale);
            r.SetPropertyBlock(_block, materialSlot);
        }
    }
}

