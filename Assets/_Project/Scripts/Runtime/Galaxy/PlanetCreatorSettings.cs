using System;
using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    [Serializable]
    public sealed class GeologicalMaterialSettings
    {
        public Color sediment = new Color(0.42f, 0.39f, 0.28f);
        public Color scree = new Color(0.38f, 0.36f, 0.31f);
        public Color bedrock = new Color(0.27f, 0.29f, 0.29f);
        [Range(0f, 80f)] public float screeSlopeDegrees = 16f;
        [Range(1f, 89f)] public float bedrockSlopeDegrees = 34f;
        [Range(1f, 30f)] public float transitionDegrees = 10f;
        [Range(0f, 1f)] public float strength = 0.65f;
        [Range(0f, 1f)] public float regionalVariation = 0.18f;
        public GeologicalMaterialSettings Clone() => (GeologicalMaterialSettings)MemberwiseClone();
    }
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
        [Min(0f)] public float mountainReliefMeters = 370f;
        [Min(0f)] public float cloudLayerAltitudeMeters = 600f;
        [Range(0f, 1f)] public float cloudOpacity = 0.32f;
        [Range(0f, 1f)] public float surfaceFogStrength = 0.35f;
        public GeologicalMaterialSettings geologicalMaterial = new GeologicalMaterialSettings();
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

        public PlanetCreatorSettings Clone()
        {
            var copy = (PlanetCreatorSettings)MemberwiseClone();
            copy.geologicalMaterial = geologicalMaterial != null ? geologicalMaterial.Clone() : null;
            return copy;
        }
    }

    /// <summary>
    /// Data for the spherical-world migration. This does not switch a legacy surface on by itself: flight,
    /// terrain, sites and collision must all consume a profile before a body is made landable seamlessly.
    /// </summary>
    public readonly struct SphericalBodyProfile
    {
        // NASA/JPL mean lunar radius. Proto's current in-game radius is the large-moon reference.
        public const float ReferenceMoonRadiusKm = 1737.4f;
        public readonly string bodyId;
        public readonly float radiusMeters;
        public readonly int seed;
        public readonly ProceduralPlanetType terrainType;
        public readonly string terrainPalette;

        SphericalBodyProfile(string bodyId, float radiusMeters, int seed, ProceduralPlanetType terrainType, string terrainPalette)
        {
            this.bodyId = bodyId; this.radiusMeters = radiusMeters; this.seed = seed;
            this.terrainType = terrainType; this.terrainPalette = terrainPalette;
        }

        public static bool TryCreate(CelestialBodyDefinition body, out SphericalBodyProfile profile)
        {
            profile = default;
            if (body == null || !body.HasLanding || body.radiusKm <= 0f ||
                (body.kind != CelestialKind.Planet && body.kind != CelestialKind.DwarfPlanet && body.kind != CelestialKind.Moon)) return false;
            float radius = body.Id == ProtoB2130.BodyId ? ProtoB2130.Settings.radiusMeters :
                ProtoB2130.Settings.radiusMeters * body.radiusKm / ReferenceMoonRadiusKm;
            // Ceti retains its existing configurable approach radius until its own migration is validated.
            if (TonysMoonIds.IsBody(body.Id))
            {
                var flight = DMI.Xenoarch.SpaceFlight.SpaceFlightSettings.Active;
                radius = Mathf.Max(1000f, (flight != null && flight.approachScale != null ? flight.approachScale.closeUpRadiusKm : 60f) * 1000f);
            }
            var recipe = ProceduralGalaxy.Recipe(body.Id);
            var type = recipe != null ? recipe.type : ProceduralPlanetType.Rocky;
            string palette = body.Id == "body.sol.mars" ? "mars" : body.Id == "body.sol.moon" ? "moon" : "generated";
            int seed = body.seed != 0 ? body.seed : DMI.Xenoarch.SpaceFlight.SpaceFlightMath.StableHash(body.Id ?? "");
            profile = new SphericalBodyProfile(body.Id, Mathf.Max(100f, radius), seed, type, palette);
            return true;
        }
    }
}
