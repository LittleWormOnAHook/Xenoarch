using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>Stable ids and authored constants for the Tony's Moon landing prototype.</summary>
    public static class TonysMoonIds
    {
        public const string BodyId = "body.sol.tonys_moon";
        public const string DisplayName = "Ceti Beta Moon";
        public const string SceneName = "TonysMoon_Surface";
        public const string ScenePath = "Assets/_Project/Scenes/Planets/TonysMoon_Surface.unity";
        public const string DigSiteId = "site.sol.tonys_moon.dig";
        public const string CacheSiteId = "site.sol.tonys_moon.cache";
        public const string LookoutId = "poi.sol.tonys_moon.lookout";
        public const string DigDisplayName = "Ceti Beta Dig";
        public const string CacheDisplayName = "Ceti Beta Cache";
        public const string LookoutDisplayName = "Ridge Lookout";

        /// <summary>Heliocentric AU, after Psyche (2.92) and before Jupiter (5.2).</summary>
        public const double OrbitAU = 3.05;
        public const float RadiusKm = 280f;
        public const float GravityG = 0.045f;
        public const float RotationHours = 11.4f;
        public const float OrbitPeriodDays = 1945f;
        public const int BodySeed = 77001;

        /// <summary>Runtime landing tile size in metres (square).</summary>
        public const float TileSize = 1024f;
        public const int HeightmapResolution = 513;
        public const float TerrainHeight = 180f;
        public const float FlattenRadius = 22f;
        public const float ShipHover = 8f;

        /// <summary>How close (as a multiple of the visual body radius) POIs paint on the space HUD.</summary>
        public const float HudPoiRadii = 6f;

        public static bool IsBody(string bodyId) => bodyId == BodyId;
        public static bool IsBody(CelestialBodyDefinition b) => b != null && b.Id == BodyId;
    }
}
