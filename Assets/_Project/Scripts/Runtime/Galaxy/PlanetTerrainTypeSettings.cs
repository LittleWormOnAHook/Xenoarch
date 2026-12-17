using System;
using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>
    /// Phase A of the planetary terrain-type generator (Docs/Proto_Heightmap_Detail_Architecture.md, approved by Anthony
    /// 2026-12-14): a seeded region map over the whole sphere that blends five moderate terrain types on top of the
    /// existing macro height. Asset-free and deterministic: the result depends only on the body seed, the direction and
    /// these values. <see cref="enabled"/> is OFF by default; when off the height pipeline is bit-identical to before.
    /// Base height, the fixed sea level (radius + 5 % of relief, height-texture 0.55) and protected sites never change.
    /// </summary>
    [Serializable]
    public sealed class PlanetTerrainTypeSettings
    {
        [Tooltip("Master switch. Off = terrain is bit-identical to the pre-Phase A pipeline.")]
        public bool enabled = false;

        [Header("Region map")]
        [Tooltip("Typical region (cell) size in metres. Proto (10 km radius) default 1800 m.")]
        [Range(400f, 6000f)] public float regionSizeMeters = 1800f;
        [Tooltip("Width of the transition between neighbouring regions, as a fraction of the region size (0.2 = about 360 m on Proto).")]
        [Range(0.05f, 0.6f)] public float regionBlend = 0.2f;
        [Tooltip("Domain warp of the region borders (fraction of region size).")]
        [Range(0f, 0.6f)] public float regionWarp = 0.3f;

        [Header("Type weights (relative share of regions)")]
        [Range(0f, 1f)] public float plainsWeight = 0.30f;
        [Range(0f, 1f)] public float hillsWeight = 0.25f;
        [Range(0f, 1f)] public float valleysWeight = 0.20f;
        [Range(0f, 1f)] public float plateausWeight = 0.15f;
        [Range(0f, 1f)] public float badlandsWeight = 0.10f;

        [Header("Plains and basins")]
        [Tooltip("Deepest shallow basin (m). Plains themselves stay almost flat.")]
        [Range(0f, 30f)] public float basinDepthMeters = 12f;

        [Header("Rolling hills")]
        [Range(0f, 40f)] public float hillMinMeters = 10f;
        [Range(0f, 60f)] public float hillMaxMeters = 30f;
        [Range(100f, 1500f)] public float hillWavelengthMeters = 450f;

        [Header("Moderate valleys")]
        [Range(0f, 40f)] public float valleyMinMeters = 15f;
        [Range(0f, 60f)] public float valleyMaxMeters = 40f;
        [Tooltip("Valley width at the rim (m).")]
        [Range(40f, 600f)] public float valleyWidthMeters = 220f;

        [Header("Plateaus with cliff bands")]
        [Range(0f, 90f)] public float plateauMinMeters = 40f;
        [Range(0f, 120f)] public float plateauMaxMeters = 90f;
        [Range(1, 3)] public int plateauMinSteps = 1;
        [Range(1, 3)] public int plateauMaxSteps = 3;
        [Tooltip("Cliff riser angle range (deg).")]
        [Range(30f, 80f)] public float cliffMinDegrees = 45f;
        [Range(30f, 80f)] public float cliffMaxDegrees = 65f;
        [Tooltip("Step heights snap to multiples of this (m). Tied to the material's strata spacing (6 m) so cliff bands line up with strata.")]
        [Range(1f, 20f)] public float cliffStepQuantumMeters = 6f;

        [Header("Eroded badlands")]
        [Range(0f, 40f)] public float badlandsMeters = 18f;
        [Tooltip("Gully spacing (m).")]
        [Range(30f, 400f)] public float badlandsGullyMeters = 110f;

        [Header("Protected sites (dig/archaeology sites, landing hints, spawn)")]
        [Tooltip("Zero change inside this radius (m).")]
        [Range(20f, 500f)] public float protectRadiusMeters = 150f;
        [Tooltip("Soft falloff beyond the protected radius (m).")]
        [Range(10f, 800f)] public float protectFalloffMeters = 200f;

        public PlanetTerrainTypeSettings Clone() => (PlanetTerrainTypeSettings)MemberwiseClone();

        /// <summary>Set by the Planet Forge binder while a Proto close-up exists: re-applies the current settings to the live
        /// terrain and rebuilds SGT + collision (Studio "Rebuild terrain now"). Returns false when no close-up is active.</summary>
        [NonSerialized] public static Func<bool> RebuildActiveTerrain;
    }
}
