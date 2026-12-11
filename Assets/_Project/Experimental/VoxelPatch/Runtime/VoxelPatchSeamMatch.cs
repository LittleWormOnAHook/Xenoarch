using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Seam material match (Anthony, 11 Dec 2026): settings and shader globals for the blend band where the voxel pit ground meets the moon surface
    /// (VX_SeamMatch.hlsl, used only by Xenoarch/Experimental/Mega Lit DigClip). Pure globals, no keyword: Enabled = false leaves every pixel
    /// exactly as before, so the old look is the fallback and can be compared live (hotkey F9 on the test moon, or the Studio tab
    /// Experimental / Voxel Patch). Settings persist in PlayerPrefs (edit-mode changes apply at the next Play; in Play they apply next frame).
    /// <see cref="Push"/> is called each frame by VoxelPatchMoonDigField after it copies the moon's close-up detail; it only touches the shader
    /// globals when the landscape pose, the detail anchor or a setting changed.
    /// </summary>
    public static class VoxelPatchSeamMatch
    {
        const string Key = "VoxelPatch.SeamMatch.";
        public const float BandMinM = 0.25f, BandMaxM = 0.5f;
        public const float DefaultBandM = 0.35f;
        const float AnchorGridM = 256f;   // TonysMoonPlanetForgeBinder.DetailAnchorGridM: the close-up detail anchor is snapped to this grid in landscape space

        static readonly int IdParams = Shader.PropertyToID("_VX_SeamParams");
        static readonly int IdParams2 = Shader.PropertyToID("_VX_SeamParams2");
        static readonly int IdAlbedo = Shader.PropertyToID("_VX_SeamMoonAlbedo");
        static readonly int IdW2L = Shader.PropertyToID("_VX_SeamW2L");
        static readonly int IdAnchorW = Shader.PropertyToID("_VX_SeamAnchorW");
        static readonly int IdAnchorL = Shader.PropertyToID("_VX_SeamAnchorL");
        static readonly int IdStrataM = Shader.PropertyToID("_VX_SeamStrataM");
        static readonly int IdStrataA = Shader.PropertyToID("_VX_SeamStrataA");

        static bool _loaded;
        static bool _enabled = true, _planetStrata = true;
        static float _bandM = DefaultBandM, _strength = 1f, _wall = 0.3f, _moonSmooth = 0f;
        static int _rev = 1, _pushedRev;

        // moon-fixed strata frame, recorded the first time a landscape is pushed
        static Transform _lt0;
        static Quaternion _rot0;
        static Vector3 _anchorObj0, _anchorWorld0;
        // change detection for Push
        static Vector3 _lastPos, _lastAnchorW; static Quaternion _lastRot; static Vector3 _lastScale; static Texture _lastAlbedo; static float _lastCpm;

        static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            _enabled = PlayerPrefs.GetInt(Key + "on", 1) != 0;
            _planetStrata = PlayerPrefs.GetInt(Key + "planetStrata", 1) != 0;
            _bandM = Mathf.Clamp(PlayerPrefs.GetFloat(Key + "bandM", DefaultBandM), BandMinM, BandMaxM);
            _strength = Mathf.Clamp01(PlayerPrefs.GetFloat(Key + "strength", 1f));
            _wall = Mathf.Clamp01(PlayerPrefs.GetFloat(Key + "wall", 0.3f));
            _moonSmooth = Mathf.Clamp01(PlayerPrefs.GetFloat(Key + "smooth", 0f));
        }

        /// <summary>Master switch: false = the old look (no blend, no planet-fixed strata uv).</summary>
        public static bool Enabled { get { Load(); return _enabled; } set { Load(); _enabled = value; PlayerPrefs.SetInt(Key + "on", value ? 1 : 0); _rev++; } }
        /// <summary>Strata triplanar uvs in the moon-fixed frame (sub-toggle; only has an effect while Enabled).</summary>
        public static bool PlanetStrata { get { Load(); return _planetStrata; } set { Load(); _planetStrata = value; PlayerPrefs.SetInt(Key + "planetStrata", value ? 1 : 0); _rev++; } }
        /// <summary>Blend band width in metres, measured inward from the moon's clip edge (25 to 50 cm, default 35).</summary>
        public static float BandMeters { get { Load(); return _bandM; } set { Load(); _bandM = Mathf.Clamp(value, BandMinM, BandMaxM); PlayerPrefs.SetFloat(Key + "bandM", _bandM); _rev++; } }
        /// <summary>How far the band pulls the pit ground toward the moon look at the edge (0 = nothing, 1 = fully the moon's).</summary>
        public static float Strength { get { Load(); return _strength; } set { Load(); _strength = Mathf.Clamp01(value); PlayerPrefs.SetFloat(Key + "strength", _strength); _rev++; } }
        /// <summary>Share of the blend kept on steep walls (the 2D distance says nothing about depth there): 0 keeps the wall rock, 1 blends walls like flat ground.</summary>
        public static float WallBlend { get { Load(); return _wall; } set { Load(); _wall = Mathf.Clamp01(value); PlayerPrefs.SetFloat(Key + "wall", _wall); _rev++; } }
        /// <summary>Smoothness the band fades to (SGT writes 0 for the moon unless a biome sets it).</summary>
        public static float MoonSmoothness { get { Load(); return _moonSmooth; } set { Load(); _moonSmooth = Mathf.Clamp01(value); PlayerPrefs.SetFloat(Key + "smooth", _moonSmooth); _rev++; } }

        public static void ResetDefaults()
        {
            Load();
            _enabled = true; _planetStrata = true; _bandM = DefaultBandM; _strength = 1f; _wall = 0.3f; _moonSmooth = 0f;
            PlayerPrefs.SetInt(Key + "on", 1); PlayerPrefs.SetInt(Key + "planetStrata", 1); PlayerPrefs.SetFloat(Key + "bandM", _bandM);
            PlayerPrefs.SetFloat(Key + "strength", _strength); PlayerPrefs.SetFloat(Key + "wall", _wall); PlayerPrefs.SetFloat(Key + "smooth", _moonSmooth);
            _rev++;
        }

        /// <summary>Everything off (shaders see _VX_SeamParams.x = 0) and forget the strata frame; call when the dig field starts or stops.</summary>
        public static void Clear()
        {
            Shader.SetGlobalVector(IdParams, Vector4.zero);
            Shader.SetGlobalVector(IdParams2, Vector4.zero);
            _lt0 = null; _lastAlbedo = null; _lastRot = Quaternion.identity; _pushedRev = 0;
        }

        /// <param name="landscape">the moon's landscape transform</param>
        /// <param name="anchorWorld">the close-up detail's snapped anchor (world), as copied to _VXM_DetailAnchor</param>
        /// <param name="moonAlbedo">SgtSphereLandscape.AlbedoTex (Moon_Albedo_8k)</param>
        /// <param name="cellsPerMetre">mask cells per metre (4)</param>
        public static void Push(Transform landscape, Vector3 anchorWorld, Texture moonAlbedo, float cellsPerMetre)
        {
            Load();
            if (landscape == null || moonAlbedo == null || !_enabled)
            {
                if (_pushedRev != -_rev) { Shader.SetGlobalVector(IdParams, Vector4.zero); Shader.SetGlobalVector(IdParams2, Vector4.zero); _pushedRev = -_rev; _lastAlbedo = null; }
                return;
            }
            var pos = landscape.position; var rot = landscape.rotation; var scale = landscape.lossyScale;
            if (_pushedRev == _rev && pos == _lastPos && rot == _lastRot && scale == _lastScale && anchorWorld == _lastAnchorW && moonAlbedo == _lastAlbedo && cellsPerMetre == _lastCpm) return;
            _pushedRev = _rev; _lastPos = pos; _lastRot = rot; _lastScale = scale; _lastAnchorW = anchorWorld; _lastAlbedo = moonAlbedo; _lastCpm = cellsPerMetre;

            var w2l = landscape.worldToLocalMatrix;
            // The anchor in landscape units, snapped back to its exact 256 m grid point (the float round trip through world space is only good to ~0.1 m at planet scale).
            var ao = landscape.InverseTransformPoint(anchorWorld);
            ao = new Vector3(Mathf.Round(ao.x / AnchorGridM) * AnchorGridM, Mathf.Round(ao.y / AnchorGridM) * AnchorGridM, Mathf.Round(ao.z / AnchorGridM) * AnchorGridM);
            if (_lt0 != landscape) { _lt0 = landscape; _rot0 = rot; _anchorObj0 = ao; _anchorWorld0 = anchorWorld; }
            // Moon-fixed strata frame: the world frame at start carried with the landscape. Identity while the moon stays where it started.
            var m = Matrix4x4.Rotate(_rot0 * Quaternion.Inverse(rot));
            var sa = _anchorWorld0 + _rot0 * Vector3.Scale(ao - _anchorObj0, scale);

            Shader.SetGlobalTexture(IdAlbedo, moonAlbedo);
            Shader.SetGlobalMatrix(IdW2L, w2l);
            Shader.SetGlobalVector(IdAnchorW, anchorWorld);
            Shader.SetGlobalVector(IdAnchorL, ao);
            Shader.SetGlobalMatrix(IdStrataM, m);
            Shader.SetGlobalVector(IdStrataA, sa);
            Shader.SetGlobalVector(IdParams2, new Vector4(_moonSmooth, _planetStrata ? 1f : 0f, 1f, 0f));
            Shader.SetGlobalVector(IdParams, new Vector4(1f, Mathf.Clamp(_bandM, BandMinM, BandMaxM) * Mathf.Max(0.1f, cellsPerMetre), _strength, _wall));
        }

        /// <summary>One-line state for HUDs and logs.</summary>
        public static string Describe()
        {
            Load();
            return _enabled
                ? $"seam match ON: band {_bandM * 100f:0} cm, strength {_strength:0.00}, steep walls {_wall:0.00}, moon smoothness {_moonSmooth:0.00}, planet-fixed strata {(_planetStrata ? "on" : "off")}"
                : "seam match OFF (old look)";
        }
    }
}