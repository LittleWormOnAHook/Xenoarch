using System;
using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>
    /// Multilayer geological terrain material (sediment, scree, bedrock, strata, optional snow/frost cap).
    /// Slope rules reproduce Dark Matter: Genesis's Gaia texture spawner ("Book of the Dead - Macro Textures" and
    /// "Micro Textures" session operations, 2026-08-25): Gaia measures slope as 1 - cos(angle) against up and applies
    /// smoothstep(min, max, slope) with a linear curve. Here up is the planet radial and the angle uses SGT's relief
    /// normal. Degrees below are the Gaia values converted (2.63..26.88 deg gravel/scree ramp, 28.37..31.94 deg
    /// noise-patched cliff rock, snow cap at 56-73 % of relief faded out by 19.19 deg slope).
    /// Textures are named, not referenced (this settings type stays asset-free): Resources/XenoGeo.
    /// </summary>
    [Serializable]
    public sealed class GeologicalMaterialSettings
    {
        /// <summary>Material diagnostic view for the live terrain shader (0 off). Not saved.</summary>
        public static int DebugView;
        public static readonly string[] DebugViewNames = { "Off (normal shading)", "Sediment weight", "Scree weight", "Bedrock weight", "Strata contribution", "Combined (R bedrock, G sediment, B scree, white cap)", "Slope (blue flat to red 30 deg+)", "Elevation", "Texture fade (green = textured)", "Regional mask", "Snow/frost cap weight" };

        public string profile = "Rocky";
        public Color sediment = new Color(0.42f, 0.39f, 0.28f);
        public Color scree = new Color(0.38f, 0.36f, 0.31f);
        public Color bedrock = new Color(0.27f, 0.29f, 0.29f);
        public Color cap = new Color(0.86f, 0.88f, 0.9f);
        [Tooltip("Gaia 'Gravel' rule: scree fades in from this slope...")]
        [Range(0f, 80f)] public float screeSlopeMinDegrees = 2.63f;
        [Tooltip("...to full at this slope (Gaia 1-cos smoothstep).")]
        [Range(0f, 85f)] public float screeSlopeMaxDegrees = 26.88f;
        [Tooltip("Gaia 'Stone Moss' rule: cliff rock fades in from this slope...")]
        [Range(0f, 88f)] public float bedrockSlopeMinDegrees = 28.37f;
        [Range(1f, 89f)] public float bedrockSlopeMaxDegrees = 31.94f;
        [Tooltip("Gaia noise mask on the rock rule (threshold 0.45-0.55). 1 = Genesis exact (patchy rock), 0 = rock everywhere above the slope.")]
        [Range(0f, 1f)] public float bedrockPatchiness = 1f;
        [Range(4f, 400f)] public float bedrockNoiseMeters = 42.6f;
        [Tooltip("Xenoarch addition: faces steeper than this are always bedrock, whatever the noise patching says.")]
        [Range(30f, 89f)] public float cliffForceDegrees = 45f;
        [Tooltip("Gaia 'Snow Cover' rule strength (0 = no cap on this planet).")]
        [Range(0f, 1f)] public float capStrength = 0f;
        [Tooltip("Cap patches start above this fraction of max relief (Gaia 56.2 %).")]
        [Range(0f, 1f)] public float capStartFraction = 0.562f;
        [Tooltip("Cap is full above this fraction of max relief (Gaia 73.2 %).")]
        [Range(0f, 1f)] public float capFullFraction = 0.732f;
        [Tooltip("Cap fades out linearly from flat to this slope (Gaia subtract slope mask, 19.19 deg).")]
        [Range(1f, 60f)] public float capSlopeFadeDegrees = 19.19f;
        [Range(0f, 1f)] public float strength = 0.65f;
        [Range(0f, 1f)] public float regionalVariation = 0.18f;
        [Range(0f, 1f)] public float strataStrength = 0.55f;
        [Range(0.5f, 40f)] public float strataSpacingMeters = 6f;
        [Range(0f, 0.6f)] public float strataContrast = 0.22f;
        [Range(0f, 80f)] public float strataWarpMeters = 18f;
        [Tooltip("Texture layers (Genesis NatureManufacture / ANGRY MESH). 0 = palette only.")]
        [Range(0f, 1f)] public float textureStrength = 1f;
        [Range(0f, 2f)] public float textureNormalStrength = 1f;
        [Tooltip("Height-blend depth: rocks poke through sediment instead of a linear fade.")]
        [Range(0.02f, 1f)] public float heightBlend = 0.25f;
        [Tooltip("Body-fixed regional noise jittering the slope thresholds and adding boulder fields (Genesis Micro Textures patches).")]
        [Range(0f, 1f)] public float regionalMaskStrength = 0.5f;
        [Tooltip("Tile sizes snap to powers of two (they must divide the 256 m anchor grid). Genesis: sand 10, gravel 4, cliffs 21 m.")]
        public float sedimentTileMeters = 8f;
        public float screeTileMeters = 4f;
        public float bedrockTileMeters = 16f;
        public float macroTileMeters = 128f;
        [Range(0f, 1f)] public float macroVariation = 0.5f;
        [Range(20f, 3000f)] public float textureFadeStartMeters = 600f;
        [Range(50f, 6000f)] public float textureFadeEndMeters = 2500f;
        public GeologicalMaterialSettings Clone() => (GeologicalMaterialSettings)MemberwiseClone();

        public static readonly string[] ProfileNames = { "Rocky", "Desert", "Icy", "Volcanic", "Barren" };

        /// <summary>Applies a planetary profile's palette and cap. Slope rules, textures and strata are kept.</summary>
        public void ApplyProfile(string name)
        {
            profile = name;
            switch (name)
            {
                case "Desert":
                    sediment = new Color(0.62f, 0.47f, 0.30f); scree = new Color(0.55f, 0.38f, 0.25f); bedrock = new Color(0.45f, 0.28f, 0.20f);
                    capStrength = 0f; break;
                case "Icy":
                    sediment = new Color(0.78f, 0.82f, 0.86f); scree = new Color(0.50f, 0.54f, 0.58f); bedrock = new Color(0.30f, 0.32f, 0.35f);
                    cap = new Color(0.92f, 0.95f, 0.98f); capStrength = 1f; capStartFraction = 0.2f; capFullFraction = 0.35f; break;
                case "Volcanic":
                    sediment = new Color(0.20f, 0.19f, 0.18f); scree = new Color(0.16f, 0.15f, 0.15f); bedrock = new Color(0.11f, 0.10f, 0.10f);
                    capStrength = 0f; break;
                case "Barren":
                    sediment = new Color(0.45f, 0.44f, 0.42f); scree = new Color(0.36f, 0.35f, 0.34f); bedrock = new Color(0.27f, 0.27f, 0.27f);
                    capStrength = 0f; break;
                default:
                    profile = "Rocky";
                    sediment = new Color(0.42f, 0.39f, 0.28f); scree = new Color(0.38f, 0.36f, 0.31f); bedrock = new Color(0.27f, 0.29f, 0.29f);
                    cap = new Color(0.86f, 0.88f, 0.9f); capStrength = 0f; capStartFraction = 0.562f; capFullFraction = 0.732f; break;
            }
        }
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
        [Range(0f, 1f)] public float surfaceFogStrength = 0.5f;
        [Tooltip("Clear-weather haze extinction per metre (before Surface fog strength). Weather fog adds on top.")]
        [Range(0f, 0.004f)] public float surfaceFogBaseDensity = 0.0008f;
        [Tooltip("Exponential scale height of the surface fog above the base radius (m).")]
        [Range(20f, 1000f)] public float surfaceFogHeightMeters = 220f;
        public GeologicalMaterialSettings geologicalMaterial = new GeologicalMaterialSettings();
        [Tooltip("Phase A terrain-type generator (plains/basins, hills, valleys, plateaus with cliff bands, badlands). Off by default.")]
        public PlanetTerrainTypeSettings terrainTypes = new PlanetTerrainTypeSettings();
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
            copy.terrainTypes = terrainTypes != null ? terrainTypes.Clone() : null;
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
