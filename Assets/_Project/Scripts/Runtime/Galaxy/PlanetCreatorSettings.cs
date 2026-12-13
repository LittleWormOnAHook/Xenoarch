using System;
using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>
    /// Editable, entirely procedural input for a landable planet.  It intentionally contains no asset references:
    /// every visual, terrain, biome and scatter stream must be reproducible from these values and the seed.
    /// </summary>
    [Serializable]
    public sealed class PlanetCreatorSettings
    {
        [Min(1)] public int seed = 2130;
        [Min(100f)] public float radiusMeters = 6000f;
        [Range(0f, 1f)] public float waterCoverage = 0.75f;
        [Range(0f, 1f)] public float continentalness = 0.56f;
        [Min(0f)] public float maxReliefMeters = 620f;
        [Min(0f)] public float hillReliefMeters = 130f;
        [Range(0f, 1f)] public float polarIceCoverage = 0.12f;
        [Range(0f, 1f)] public float desertCoverage = 0.18f;
        [Range(0f, 1f)] public float forestCoverage = 0.46f;
        [Range(0f, 1f)] public float grassCoverage = 0.64f;
        [Range(0, 4)] public int treesPerTerrainPatch = 2;
        [Range(0, 16)] public int grassDensity = 7;
        [Min(8f)] public float treeLod0Distance = 55f;
        [Min(16f)] public float treeLod1Distance = 140f;
        [Min(24f)] public float foliageDrawDistance = 240f;
        [Min(0)] public int maxDetailBuildsPerFrame = 1;

        public PlanetCreatorSettings Clone() => (PlanetCreatorSettings)MemberwiseClone();
    }
}
