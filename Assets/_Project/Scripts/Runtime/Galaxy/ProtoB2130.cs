using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>First PCG planet-creator preset.  Kept in code so the prototype has no authored planet assets.</summary>
    public static class ProtoB2130
    {
        public const string SystemId = "sys.proto_b2130";
        public const string StarId = "body.proto_b2130.star";
        public const string BodyId = "body.proto_b2130.earthlike";
        public const string DisplayName = "Proto B2130";
        public const string SystemDisplayName = "Praxus";
        public const string StarDisplayName = "Praxus";
        public const int Seed = 2130;

        public static PlanetCreatorSettings Settings { get; } = new PlanetCreatorSettings
        {
            seed = Seed,
            radiusMeters = 10000f,
            waterCoverage = 0.75f,
            continentalness = 0.56f,
            maxReliefMeters = 620f,
            hillReliefMeters = 130f,
            polarIceCoverage = 0.12f,
            desertCoverage = 0.18f,
            forestCoverage = 0.46f,
            grassCoverage = 0.64f,
            treesPerTerrainPatch = 2,
            grassDensity = 7,
            treeLod0Distance = 55f,
            treeLod1Distance = 140f,
            foliageDrawDistance = 240f,
            maxDetailBuildsPerFrame = 1,
        };

        public static StarSystemDefinition CreateSystem()
        {
            var system = ScriptableObject.CreateInstance<StarSystemDefinition>();
            system.hideFlags = HideFlags.DontSave;
            system.SetIdForTooling(SystemId);
            system.name = SystemId;
            system.displayName = SystemDisplayName;
            system.stellarClass = "G2V";
            system.seed = Seed;
            system.knownByDefault = true;
            system.navDestination = true;
            system.galacticPosition = new Vector3(2.13f, 0.3f, -1.2f);
            system.generatedBodies = new System.Collections.Generic.List<CelestialBodyDefinition>();

            var star = ScriptableObject.CreateInstance<CelestialBodyDefinition>();
            star.hideFlags = HideFlags.DontSave;
            star.SetIdForTooling(StarId);
            star.name = StarId;
            star.displayName = StarDisplayName;
            star.kind = CelestialKind.Star;
            star.seed = Seed;
            star.radiusKm = 696000f;
            star.mapColor = new Color(1f, 0.91f, 0.72f);

            var planet = ScriptableObject.CreateInstance<CelestialBodyDefinition>();
            planet.hideFlags = HideFlags.DontSave;
            planet.SetIdForTooling(BodyId);
            planet.name = BodyId;
            planet.displayName = DisplayName;
            planet.kind = CelestialKind.Planet;
            planet.seed = Seed;
            planet.orbitAU = 1.03f;
            planet.orbitPeriodDays = 381f;
            planet.radiusKm = Settings.radiusMeters / 1000f;
            planet.gravityG = 1f;
            planet.discoveredByDefault = true;
            planet.mapColor = new Color(0.18f, 0.43f, 0.67f);
            planet.description = "Seed 2130 procedural Earth-like prototype. Terrain, water distribution, biomes and future scatter are generated from its body settings.";
            system.generatedBodies.Add(star);
            system.generatedBodies.Add(planet);
            return system;
        }
    }
}
