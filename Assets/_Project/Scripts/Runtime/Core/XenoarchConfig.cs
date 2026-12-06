using System;
using System.Collections.Generic;
using DMI.Xenoarch.Items;
using UnityEngine;

namespace DMI.Xenoarch.Core
{
    [Serializable]
    public sealed class StartingItem
    {
        public ItemDefinition item;
        [Min(1)] public int count = 1;
    }

    /// <summary>Global project configuration. Lives at Resources/XenoarchConfig so the runtime can start from any scene.</summary>
    [CreateAssetMenu(menuName = "Xenoarch/Core/Xenoarch Config", fileName = "XenoarchConfig")]
    public sealed class XenoarchConfig : ScriptableObject
    {
        public const string ResourcePath = "XenoarchConfig";

        [Header("Helmet HUD")]
        public DMI.Xenoarch.UI.HelmetHudSettings helmetHud = new DMI.Xenoarch.UI.HelmetHudSettings();

        [Header("Content")]
        public ItemRegistry itemRegistry;
        public DMI.Xenoarch.Galaxy.GalaxyDefinition galaxy;
        public DMI.Xenoarch.Galaxy.ShipDefinition starterShip;
        public DMI.Xenoarch.Galaxy.SiteRegistry siteRegistry;
        public DMI.Xenoarch.Galaxy.SurfaceScannerDefinition surfaceScanner;
        [Tooltip("Loot tiers for random valuable caches (common .. super rare).")] public DMI.Xenoarch.Valuables.LootTableDefinition valuableLoot;
        public DMI.Xenoarch.Valuables.ValuableSiteSettings valuableSites = DMI.Xenoarch.Valuables.ValuableSiteSettings.Default;
        [Header("Artifacts and discovery (Phase 1C)")]
        public List<DMI.Xenoarch.Artifacts.CivilizationDefinition> civilizations = new List<DMI.Xenoarch.Artifacts.CivilizationDefinition>();
        public List<DMI.Xenoarch.Discovery.DiscoveryChainDefinition> discoveryChains = new List<DMI.Xenoarch.Discovery.DiscoveryChainDefinition>();
        [Range(0.1f, 1f)] [Tooltip("Max translation the Mk I ship lab reaches (better translators raise it later).")] public float labTranslationCap = 0.6f;
        [Tooltip("Ship refiner recipes (Materials/RefineRecipe).")] public List<DMI.Xenoarch.Materials.RefineRecipe> refineRecipes = new List<DMI.Xenoarch.Materials.RefineRecipe>();
        [Tooltip("Layered ground per body: depth bands of raw materials that digging yields (Materials/StrataProfile).")] public List<DMI.Xenoarch.Materials.StrataProfile> strata = new List<DMI.Xenoarch.Materials.StrataProfile>();
        [Tooltip("Crafting recipes (Crafting/CraftRecipe).")] public List<DMI.Xenoarch.Crafting.CraftRecipe> craftRecipes = new List<DMI.Xenoarch.Crafting.CraftRecipe>();
        [Tooltip("Environment for scenes not tied to a body (fallback).")] public DMI.Xenoarch.Galaxy.EnvironmentProfile defaultEnvironment;
        [Tooltip("Deep-space sky used aboard the ship when the current body has no orbit skybox.")] public Material defaultSpaceSkybox;
        [Tooltip("Aboard the ship, bodies with an Orbit View show the real planet sphere outside the window under the Milky Way sky instead of their painted orbit skybox (off = the kit's orbit skyboxes as before).")]
        public bool preferOrbitViews = true;
        [Tooltip("ZEN-17: per-arrival placement and real-time motion of the orbit view.")] public DMI.Xenoarch.Galaxy.OrbitViewMotionSettings orbitViewMotion = new DMI.Xenoarch.Galaxy.OrbitViewMotionSettings();
        [Tooltip("Aboard the ship: multiplier on the scene's authored ambient light (darker space; 1 = as authored).")]
        [Range(0.2f, 1.5f)] public float shipAmbientScale = 0.7f;
        [Tooltip("Base post-processing look (tonemapping, bloom, colour, vignette) for scenes without their own global Volume " +
                 "(planet surfaces, stations). Editable asset; empty = built-in defaults. Per-body fog/volumes come from the environment profile.")]
        public UnityEngine.Rendering.VolumeProfile basePostProfile;
        public bool basePostEnabled = true;

        [Header("New game")]
        public string firstGameplayScene = SceneNames.ShipStarter;
        public string firstSpawnId = PlayerSpawnIds.Default;
        [Tooltip("LEGACY, ignored: the backpack starts at CargoCapacity.Pack(0) (10 slots) and grows through the pack.capacity upgrade nodes (10/15/20/30).")]
        [Min(1)] public int inventoryCapacity = 10;
        public List<StartingItem> startingItems = new List<StartingItem>();
        [Tooltip("Spawned by SceneLoader when a surface scene has no XA_Player (Sol expansion excavations such as Io).")]
        public GameObject playerPrefab;
        [Tooltip("DEV / TESTING ONLY: every dig tool (Sonic Excavator, Fine focus, Ultrasonic Brush, Sonic Burster, ...) and the handheld " +
                 "scanner are put in the inventory on New Game, Continue and Load if missing. Untick for release builds.")]
        public bool devTestingLoadout = true;

        [Header("Scenes")]
        public string mainMenuScene = SceneNames.MainMenu;
        [Range(0f, 2f)] public float fadeDuration = 0.35f;

        [Header("Saves")]
        public string saveFolderName = "Saves";
        public string quickSaveSlot = "quick";

        [Header("Dig site lighting")]
        [Tooltip("Shadowless fill light inside a dug pit (0 = off), so pit walls in the sun's shadow stay readable.")]
        [Range(0f, 3f)] public float pitFillIntensity = 0.8f;

        [Header("Resources")]
        [Tooltip("Scales materials found while digging (strata bands). 0.4 = 60% less; fractions carry over between strokes.")]
        [Range(0f, 2f)] public float digYieldMultiplier = 0.4f;
        [Tooltip("Scales each material's nodesPerScene (resource nodes spread over the whole surface map).")]
        [Range(0f, 10f)] public float resourceNodeMultiplier = 3f;
        [Tooltip("Share of resource nodes placed around landing zones (rest spread over the surface map).")]
        [Range(0f, 1f)] public float resourceNodesNearZones = 0.35f;
        [Tooltip("ZEN-25: extra resource nodes around each dig site, spread round the fence perimeter (outside the digging area and the landing zones), using the body's own node materials.")]
        [Range(0, 20)] public int resourceNodesPerSite = 6;

        [Header("Site layout (editor: Tools/Xenoarch/Landing/Spread Sites and Landing Zones)")]
        public DMI.Xenoarch.Exploration.SiteLayoutSettings siteLayout = new DMI.Xenoarch.Exploration.SiteLayoutSettings();
        [Tooltip("Phase 1D: starting credits, notoriety ranks and what earns notoriety.")] public DMI.Xenoarch.Economy.EconomySettings economy = new DMI.Xenoarch.Economy.EconomySettings();

        [Header("Development")]
        [Tooltip("F5 quick save, F9 quick load in gameplay scenes.")]
        public bool enableDebugHotkeys = true;
        [Tooltip("Editor: log [ShaderWarm] lines when a visible material is still compiling (drawn cyan) outside the loading screen.")]
        public bool logShaderWarm = false;
    }

    public static class SceneNames
    {
        public const string Bootstrap = "Bootstrap";
        public const string MainMenu = "MainMenu";
        public const string ShipStarter = "Ship_Starter";
        public const string TradeHubSol = "TradeHub_Sol";
        public const string MoonExcavation01 = "Moon_Excavation_01";
        public const string MarsExcavation01 = "Mars_Excavation_01";

        public static readonly string[] All = { Bootstrap, MainMenu, ShipStarter, TradeHubSol, MoonExcavation01, MarsExcavation01 };
        /// <summary>t186u: shared landing scene of every generated planet (terrain built at runtime).</summary>
        public const string ProceduralSurface = "Surface_Procedural";
        /// <summary>Scenes added by later setup passes (kept in Build Settings, never rebuilt as placeholders).</summary>
        public static readonly string[] Extra = { ProceduralSurface };
    }

    public static class PlayerSpawnIds
    {
        public const string Default = "default";
    }
}
