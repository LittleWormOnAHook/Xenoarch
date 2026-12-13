using System;
using System.Collections.Generic;
using DMI.Xenoarch.Artifacts;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// What Ceti Beta Moon buries around a landing (11 Dec 2026, step 4). Prefab references serialize by GUID in the asset at
    /// Assets/_Project/Resources/Excavation/CetiBetaBuriedCatalog.asset (loaded with Resources.Load, so it works in builds). The editor
    /// (CetiBetaBuriedSetup) creates / refreshes it from <see cref="DefaultResources"/>, <see cref="DefaultArtifacts"/> and <see cref="DefaultStructures"/>;
    /// in the Editor a missing asset falls back to the same paths through the AssetDatabase. New buried prefabs go in Prefabs/Resources,
    /// Prefabs/Atrifacts, Prefabs/Crafted Items (or RUINS for structures) and get a line here.
    /// </summary>
    [CreateAssetMenu(menuName = "Xenoarch/Ceti Beta/Buried Catalog", fileName = "CetiBetaBuriedCatalog")]
    public sealed class CetiBetaBuriedCatalog : ScriptableObject
    {
        public const string ResourcePath = "Excavation/CetiBetaBuriedCatalog";
        public const string AssetPath = "Assets/_Project/Resources/Excavation/CetiBetaBuriedCatalog.asset";

        [Serializable] public sealed class ResourceEntry
        {
            public GameObject prefab;
            [Tooltip("Inventory item granted when collected (a MaterialDefinition / ItemDefinition id).")] public string itemId;
            [Min(1)] public int unitsMin = 2, unitsMax = 6;
            [Tooltip("Ore: random per-axis size (0.65x-1.55x), overall size and 3D rotation. Others keep natural scale, upright. Names ending _Ore are always ore.")] public bool ore;
            public bool IsOre => ore || (prefab != null && prefab.name.EndsWith("_Ore", StringComparison.OrdinalIgnoreCase));
        }
        [Serializable] public sealed class ArtifactEntry
        {
            public GameObject prefab;
            [Tooltip("Recovered as this artifact (research / journal / value).")] public ArtifactDefinition definition;
        }

        public List<ResourceEntry> resources = new List<ResourceEntry>();
        public List<ArtifactEntry> artifacts = new List<ArtifactEntry>();
        public List<GameObject> structures = new List<GameObject>();

        [Header("Per landing")]
        [Min(0)] public int oreCount = 7;
        [Min(0)] public int otherResourceCount = 3;
        [Min(0)] public int artifactCount = 5;
        [Min(0)] public int structureCount = 3;
        [Tooltip("Ring around the landing anchor (m) objects are placed in (the ship stands at the anchor).")] public float minRadius = 9f, maxRadius = 45f;
        [Tooltip("Top of a buried object below the surface (m).")] public float minDepth = 0.8f, maxDepth = 4.5f;

        public static readonly (string path, string itemId, bool ore)[] DefaultResources =
        {
            ("Assets/_Project/Prefabs/Resources/Blue_Ore.prefab", "material.nickel_iron_ore", true),
            ("Assets/_Project/Prefabs/Resources/Copper_Ore.prefab", "material.copper_sulfide", true),
            ("Assets/_Project/Prefabs/Resources/Gold_Ore.prefab", "material.auriferous_quartz", true),
            ("Assets/_Project/Prefabs/Resources/Platinum_Ore.prefab", "material.platinoid_ore", true),
            ("Assets/_Project/Prefabs/Resources/Dark Crystal.prefab", "item.valuable.starstone", false),
            ("Assets/_Project/Prefabs/Resources/Mineral Salts.prefab", "material.mineral_salts", false),
        };
        /// <summary>Artifact prefab, then the Ceti Beta definition it is recovered as (t = tablet, s = seal).</summary>
        public static readonly (string path, char def)[] DefaultArtifacts =
        {
            ("Assets/_Project/Prefabs/Atrifacts/Gilded caged orb.prefab", 't'),
            ("Assets/RUINS/Props/SM_Relic_Jar.prefab", 's'),
            ("Assets/RUINS/Props/SM_Disc.prefab", 's'),
            ("Assets/RUINS/Props/SM_Goblet.prefab", 't'),
            ("Assets/RUINS/Props/SM_Large_Bowl.prefab", 't'),
            ("Assets/RUINS/Props/SM_Jar2.prefab", 's'),
            ("Assets/RUINS/Props/SM_Treasure_Pile_1.prefab", 's'),
            ("Assets/RUINS/Props/SM_Treasure_Pile_3.prefab", 't'),
            ("Assets/RUINS/Props/SM_Coin_Set_2.prefab", 's'),
            ("Assets/RUINS/17/SM_StatueM_17.prefab", 't'),
            ("Assets/RUINS/21/SM_StatueJ_21.prefab", 't'),
            ("Assets/RUINS/27/SM_StatueE_27.prefab", 't'),
            ("Assets/RUINS/31/SM_VesselB_31.prefab", 's'),
            ("Assets/RUINS/38/SM_VesselC_38.prefab", 's'),
            ("Assets/RUINS/74/SM_StatueL_74.prefab", 't'),
        };
        public const string TabletPath = "Assets/_Project/Data/Artifacts/Artifact_tonys_moon_tablet.asset";
        public const string SealPath = "Assets/_Project/Data/Artifacts/Artifact_tonys_moon_seal.asset";
        public static readonly string[] DefaultStructures =
        {
            "Assets/RUINS/pillar_stone_carved_01/Ruin_01.prefab",
            "Assets/RUINS/pillar_stone_carved_01/Ruin_02.prefab",
            "Assets/RUINS/pillar_stone_carved_01/Ruin_03.prefab",
            "Assets/RUINS/pillar_stone_carved_01/Historic_Desert_Ruin_Pillar_Stone_Carved.prefab",
            "Assets/RUINS/pillar_stone_eroded_02/Historic_Desert_Ruin_Pillar_Stone_Eroded_01_xblied2_Mid.prefab",
            "Assets/RUINS/roman_stone_ruins_01/Roman_Stone_Ruins_tkvuccwfa_Low.prefab",
            "Assets/RUINS/ruin_pillar_stone_s_03/Historic_Desert_Ruin_Pillar_Stone_S_01_xblldcj_High.prefab",
            "Assets/RUINS/ruin_structure_stone_s_05/Historic_Desert_Ruin_Structure_Stone_S_01_xbmoba2_Mid.prefab",
        };

        static CetiBetaBuriedCatalog _fallback;

        /// <summary>The catalog asset (Resources), or in the Editor a transient one built from the default paths.</summary>
        public static CetiBetaBuriedCatalog Load()
        {
            var c = Resources.Load<CetiBetaBuriedCatalog>(ResourcePath);
            if (c != null) return c;
#if UNITY_EDITOR
            if (_fallback == null) { _fallback = CreateInstance<CetiBetaBuriedCatalog>(); _fallback.hideFlags = HideFlags.DontSave; _fallback.FillDefaults(); }
            return _fallback;
#else
            return null;
#endif
        }

#if UNITY_EDITOR
        /// <summary>Editor: (re)fills the lists from the default paths. Returns how many references were resolved.</summary>
        public int FillDefaults()
        {
            int n = 0;
            T L<T>(string p) where T : UnityEngine.Object { var o = UnityEditor.AssetDatabase.LoadAssetAtPath<T>(p); if (o != null) n++; else Debug.LogWarning("[CetiBeta Buried] missing asset: " + p); return o; }
            resources.Clear(); artifacts.Clear(); structures.Clear();
            foreach (var r in DefaultResources) { var g = L<GameObject>(r.path); if (g != null) resources.Add(new ResourceEntry { prefab = g, itemId = r.itemId, ore = r.ore, unitsMin = r.ore ? 3 : 1, unitsMax = r.ore ? 8 : 3 }); }
            var tablet = L<ArtifactDefinition>(TabletPath); var seal = L<ArtifactDefinition>(SealPath);
            foreach (var a in DefaultArtifacts) { var g = L<GameObject>(a.path); if (g != null) artifacts.Add(new ArtifactEntry { prefab = g, definition = a.def == 's' ? seal : tablet }); }
            foreach (var p in DefaultStructures) { var g = L<GameObject>(p); if (g != null) structures.Add(g); }
            return n;
        }
#endif
    }
}
