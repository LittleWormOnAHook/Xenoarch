using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>
    /// Per-body height profiles, loaded from Resources/Galaxy/PlanetHeightCatalog. Lives in its own file (matching the class name)
    /// so the .asset's script link resolves; before it was nested in PlanetHeightProfile.cs and the asset's m_Script was broken.
    /// </summary>
    [CreateAssetMenu(menuName = "Xenoarch/World/Planet Height Catalog", fileName = "PlanetHeightCatalog")]
    public sealed class PlanetHeightCatalog : ScriptableObject
    {
        public const string ResourcePath = "Galaxy/PlanetHeightCatalog";
        public List<PlanetHeightProfile> profiles = new List<PlanetHeightProfile>();

        static PlanetHeightCatalog _loaded;
        // True once a Resources.Load came back empty: Height() is sampled per terrain vertex, so never retry per call.
        static bool _loadFailed;

        public static void Invalidate() { _loaded = null; _loadFailed = false; }

        public static PlanetHeightCatalog Load()
        {
            if (_loaded != null) return _loaded;
            if (_loadFailed) return null;
            _loaded = Resources.Load<PlanetHeightCatalog>(ResourcePath);
            if (_loaded == null)
            {
                _loadFailed = true;
                Debug.LogWarning("[Xenoarch] PlanetHeightCatalog not found or its script link is broken (" + ResourcePath + "); planets use default heights.");
            }
            else Debug.Log("[Xenoarch] PlanetHeightCatalog loaded: " + (_loaded.profiles != null ? _loaded.profiles.Count : 0) + " profile(s).");
            return _loaded;
        }

#if UNITY_EDITOR
        // Domain reload is off in some setups; keep the flag from sticking across Play sessions.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _loaded = null; _loadFailed = false; }
#endif

        public static PlanetHeightProfile For(string bodyId)
        {
            if (string.IsNullOrEmpty(bodyId)) return null;
            var cat = Load();
            if (cat == null || cat.profiles == null) return null;
            for (int i = 0; i < cat.profiles.Count; i++)
            {
                var p = cat.profiles[i];
                if (p != null && p.bodyId == bodyId) return p;
            }
            return null;
        }
    }
}