using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DMI.Xenoarch.Studio
{
    /// <summary>
    /// Every built-in Studio tab, main systems first. Types are looked up by name so a renamed or missing system
    /// turns its tab empty instead of breaking the build. Planned systems are registered as stubs.
    /// </summary>
    public static class StudioBuiltinTabs
    {
        const string SFS = "DMI.Xenoarch.SpaceFlight.SpaceFlightSettings";
        const string SfsResource = "Space/SpaceFlightSettings";

        static int _order;

        static readonly string[] SfsSections =
        {
            "general", "ion", "sublight", "ftl", "emergencyFuel", "alertLights", "scale", "cameras", "keys", "thrusters",
            "thrusterAudio", "targeting", "docking", "stations", "asteroids", "shields", "hull", "solarHeat", "postProcess",
            "reveal", "hud", "planetMesh", "approachScale", "starTracers", "arrivalHold", "planetaryCollision", "shuttle", "roverRefuel",
        };

        public static void RegisterAll()
        {
            _order = 0;

            // ---- 1. Ship & Flight ----------------------------------------------------------------------------
            const string flight = "Ship & Flight";
            Sfs(flight, "Sublight", "sublight");
            Sfs(flight, "Ion Boost", "ion");
            Sfs(flight, "FTL / Warp", "ftl");
            Scene(flight, "FTL Jump Sequence", "DMI.Xenoarch.Ship.ShipFtlSequence", "Cockpit FTL sequence (scene component; Play-mode edits are runtime only).");
            Sfs(flight, "Flight General", "general");
            Add(flight, "Flight Feel & G-LOC", StudioTargets.Resource(SfsResource), "", new HashSet<string>(SfsSections),
                "SpaceFlightSettings fields outside the named sections (boost, F3 feel, mouse pitch, muffle, landing pad, low-altitude cap, reticle, G-LOC).");
            Sfs(flight, "Cameras", "cameras");
            Sfs(flight, "Thruster FX", "thrusters");
            Sfs(flight, "Thruster Audio", "thrusterAudio");
            Sfs(flight, "Scale", "scale");
            Sfs(flight, "Keys", "keys");
            Sfs(flight, "Shuttle Flight", "shuttle");
            Sfs(flight, "Grasshopper Refuel", "roverRefuel");

            const string ship = "Ship Systems";
            Sfs(ship, "Hull", "hull");
            Sfs(ship, "Shields", "shields");
            Sfs(ship, "Sol Solar Heat", "solarHeat");
            Sfs(ship, "Alert Lights", "alertLights");
            Sfs(ship, "Emergency Fuel Freighter", "emergencyFuel");
            Sfs(ship, "Docking", "docking");
            Sfs(ship, "Stations", "stations");
            Assets(ship, "Ship Definition", "DMI.Xenoarch.Galaxy.ShipDefinition");
            Res(ship, "Ship SFX", "XenoarchShipSfx");
            Assets(ship, "Ship Skins", "DMI.Xenoarch.Ship.ShipSkinSet");
            Add(ship, "Ship Material Profile", StudioTargets.Assets("DMI.Xenoarch.Ship.ShipMaterialProfile"), "",
                new HashSet<string> { "colorSets", "activeSet" },
                "Every shader setting of the ship material in use (Colors, Specular / Smoothness, Wear, Edge Wear, Other). Pick the colour set and material, Capture and Apply in the profile's Inspector (or the ship's Skin Switcher). Edits here only change the profile; they reach the material through Apply, or immediately when Live Apply is on.",
                o => { if (o is DMI.Xenoarch.Ship.ShipMaterialProfile p) p.ApplyLive(); });
            Scene(ship, "Console Power", "DMI.Xenoarch.Ship.ConsolePower", null);
            Scene(ship, "Console Screens: NAV + SYSTEMS", "DMI.Xenoarch.Ship.CockpitFtlDisplays", "Refresh intervals for the two FTL console screens (idle 5 s by default; live interval during a jump).");
            Scene(ship, "Console Screens: SPEED + GALAXY", "DMI.Xenoarch.Ship.HelmAuxDisplays", "Refresh intervals for the speed and galaxy console screens.");
            Scene(ship, "Shuttle Lift", "DMI.Xenoarch.Ship.ShuttleLift", null);
            Scene(ship, "Seated Flight Mode", "DMI.Xenoarch.Ship.ShipSeatedFlightMode", "Cuts rendered polygons, lights and colliders while the pilot has the helm (3P chase and 1P cockpit), restores everything on release. Live tris / draw-call counters and an ON/OFF A/B test.");

            // ---- 2. Landing ----------------------------------------------------------------------------------
            const string landing = "Landing & Approach";
            Sfs(landing, "Approach Scale", "approachScale");
            Sfs(landing, "Arrival Hold", "arrivalHold");
            Sfs(landing, "Planetary Collision", "planetaryCollision");
            Sfs(landing, "Planet Mesh", "planetMesh");
            Sfs(landing, "Reveal", "reveal");
            Scene(landing, "Landing Zones", "DMI.Xenoarch.Exploration.LandingZone", null);

            // ---- 3. Planets & Terrain ------------------------------------------------------------------------
            // 2026-12-14 (Anthony t37u/t39u): condensed. Removed from the Studio UI only (the assets, types and runtime code
            // stay, they still feed the flat scenes and sites): Planet Height Profiles, Planet Surfaces, Galaxy.
            // Strata moved to Excavation & Scanning (it drives dig yields and lidar, not the visual terrain).
            const string planets = "Planets & Terrain";
            Custom(planets, "Overview", PlanetStudioOverviewTabs.Overview,
                "Every star system and body, read-only: authored, generated, uncharted, Proto, published and draft. Full generated list in Play.");
            Custom(planets, "Star & Lighting", PlanetStudioOverviewTabs.StarLighting,
                "Per system, read-only: star class, radius, luminosity, derived colour, in-system light, and each body's computed surface and cabin sun with its environment.");
            Add(planets, "Star Systems", StudioTargets.Assets("DMI.Xenoarch.Galaxy.StarSystemDefinition"), "", null,
                "Authored star systems (Sol and six nearby stars). Generated, uncharted, Proto and Studio-published systems exist only at runtime. Star class sets the light colour; star radius / luminosity 0 = built-in table. In Play, edits rebuild the sun.",
                o => DMI.Xenoarch.Galaxy.SunDirector.Refresh());
            Add(planets, "Environments", StudioTargets.Assets("DMI.Xenoarch.Galaxy.EnvironmentProfile"), "", null,
                "Ambient, fog, sky, sun shadow strength and post profile per environment; bodies point to one. Ambient and fog only apply when Apply Lighting is on. In Play, edits re-apply to the current scene.",
                RefreshEnvironment);
            // Merged from the Planet and Moon Studio window (drawn by PlanetStudioDrawers in the editor).
            Custom(planets, "Terrain", PlanetStudioTabs.Terrain,
                "Pick a system and body. Proto B2130: Phase A terrain types (ON/OFF, Rebuild in Play) and its code-defined shape. Drafts: seed, size, relief and biome targets.");
            Custom(planets, "Materials & Textures", PlanetStudioTabs.Materials,
                "Proto's live slope-layer materials, snow cap, haze and clouds; advanced texture / strata settings folded. Live in Play, auto-saved.");
            Custom(planets, "Water", PlanetStudioTabs.Water,
                "The fixed sea level (radius + 5% of relief), read-only. Oceans, lakes, rivers and the wave shader are planned.");
            Add(planets, "Celestial Bodies", StudioTargets.Assets("DMI.Xenoarch.Galaxy.CelestialBodyDefinition"), "", BakedBodyFields,
                "Authored bodies (generated planets are runtime-only). Orbit AU is map layout and travel distance; gravity G is informational (the environment drives the player). The surface map fields are written by the bake tools and are hidden here. In Play, edits rebuild the sun.",
                o => DMI.Xenoarch.Galaxy.SunDirector.Refresh());
            Add(planets, "Europa Ice", StudioTargets.Resource("World/EuropaIceProfile"), "", null,
                "Flat Sol scenes only (Resources/World/EuropaIceProfile): ice plates and ridges in the flat Sol excavation scenes (Europa and the listed bodies). Not used by the sphere planets.");
            Add(planets, "Rock Scatter", StudioTargets.Resource("World/RockScatterProfile"), "", null,
                "Flat scenes only (Resources/World/RockScatterProfile): boulder scatter per body in the flat excavation scenes. Not used by the sphere planets.");
            Custom(planets, "Save & Publish", PlanetStudioTabs.Publish,
                "Proto live-value save status, body and system drafts, publishing drafts to the game, and settings files.");

            // ---- 4. Space ------------------------------------------------------------------------------------
            const string space = "Space";
            Add(space, "Sun & Flare", FindSunTargets, "", null,
                "Live in Play: in-flight star materials (Xenoarch/StarPlasma, StarCorona) and the parked/surface Sun Disc (Xenoarch/SunDisc), plus SunDirector light and flare sliders. The sun is built at runtime, so this tab has no targets in edit mode.",
                o => { if (o is DMI.Xenoarch.Galaxy.SunDirector) DMI.Xenoarch.Galaxy.SunDirector.Refresh(); });
            Assets(space, "Planet Rings", "DMI.Xenoarch.SpaceFlight.RingSystemDefinition");
            Res(space, "Asteroid Belt", "Galaxy/BeltFieldProfile");
            Sfs(space, "Asteroids", "asteroids");
            Sfs(space, "Star Tracers", "starTracers");
            Assets(space, "Orbit Views", "DMI.Xenoarch.Galaxy.OrbitViewDefinition");
            Scene(space, "Landing Diagnostics", "DMI.Xenoarch.SpaceFlight.SpaceDocking",
                "Play Mode only: enable Landing Diagnostics to record rate-limited landing gates in the Console. Off by default.");

            // ---- 5. Weather ----------------------------------------------------------------------------------
            const string weather = "Weather";
            Assets(weather, "Weather Profiles", "DMI.Xenoarch.Weather.WeatherProfile");
            Res(weather, "Weather Catalog", "Weather/WeatherCatalog");

            // ---- 6. HUD --------------------------------------------------------------------------------------
            const string hud = "HUD";
            Sfs(hud, "Flight HUD & Star Map", "hud");
            Sfs(hud, "Targeting", "targeting");
            Add(hud, "Helmet HUD", StudioTargets.Resource("XenoarchConfig"), "helmetHud", null,
                "Helmet breathing fog, droplets and sound. Edit the saved settings here in Edit or Play mode.");

            // ---- 7. Player -----------------------------------------------------------------------------------
            const string player = "Player";
            Player(player, "Lighting & Battery", "DMI.Xenoarch.Lighting.PlayerLighting");
            Player(player, "Movement", "DMI.Xenoarch.Player.FirstPersonController");
            Player(player, "Body", "DMI.Xenoarch.Player.PlayerBody");
            Player(player, "Arms", "DMI.Xenoarch.Player.FirstPersonArms");
            Player(player, "Footsteps", "DMI.Xenoarch.Footsteps.PlayerFootsteps");
            Player(player, "Interaction", "DMI.Xenoarch.Interaction.Interactor");
            Res(player, "Held Tools", "Tools/HeldToolCatalog");
            Res(player, "Footstep Surfaces", "Footsteps/XA_FootstepSurfaceMap");

            // ---- 8. Vehicles ---------------------------------------------------------------------------------
            const string vehicles = "Vehicles";
            Add(vehicles, "Rover Physics", StudioTargets.Assets("DMI.Xenoarch.Vehicles.RoverPhysicsProfile"), "", null,
                "Rover physics profile; changes apply to the live rover in Play mode.", o =>
                {
#if UNITY_EDITOR
                    if (o is DMI.Xenoarch.Vehicles.RoverPhysicsProfile p) p.NotifyStudioChanged();
#endif
                });
            Scene(vehicles, "Rover (live)", "DMI.Xenoarch.Vehicles.RoverVehicle", null);
            Scene(vehicles, "Rover Displays", "DMI.Xenoarch.Vehicles.RoverDisplays", "Console screens: scan / speed / maps. Refresh intervals, map ranges, relief brightness, marker size, LMB scan. Turn on Wide ranges for the extended limits.");

            // ---- 9. Excavation & Scanning --------------------------------------------------------------------
            const string dig = "Excavation & Scanning";
            Assets(dig, "Dig Tools", "DMI.Xenoarch.Excavation.DigToolDefinition");
            Assets(dig, "Depth Probe", "DMI.Xenoarch.Excavation.DepthProbeDefinition");
            Assets(dig, "Chambers", "DMI.Xenoarch.Excavation.ChamberDefinition");
            Assets(dig, "Dig Site Styles", "DMI.Xenoarch.Excavation.DigSiteStyle");
            Assets(dig, "Archaeological Sites", "DMI.Xenoarch.Galaxy.ArchaeologicalSiteDefinition");
            // Moved from Planets & Terrain (2026-12-14); keeps its old tab id so saved Studio presets still match.
            Add(dig, "Strata (dig yields)", StudioTargets.Assets("DMI.Xenoarch.Materials.StrataProfile"), "", null,
                "Depth bands of raw materials per body: what digging yields and what the lidar shows. Not the visual rock strata (that is Planets & Terrain / Materials & Textures).",
                null, "Planets&Terrain/Strata");
            Assets(dig, "Surface Scanners", "DMI.Xenoarch.Galaxy.SurfaceScannerDefinition");
            Assets(dig, "Loot Tables", "DMI.Xenoarch.Valuables.LootTableDefinition");
            Res(dig, "Sonic Tool Audio", "Audio/SonicToolAudio");

            // ---- 10. Artifacts & Research --------------------------------------------------------------------
            const string artifacts = "Artifacts & Research";
            Assets(artifacts, "Artifacts", "DMI.Xenoarch.Artifacts.ArtifactDefinition");
            Assets(artifacts, "Civilizations", "DMI.Xenoarch.Artifacts.CivilizationDefinition");
            Assets(artifacts, "Discovery Chains", "DMI.Xenoarch.Discovery.DiscoveryChainDefinition");

            // ---- 11. Crafting --------------------------------------------------------------------------------
            const string crafting = "Crafting";
            Assets(crafting, "Recipes", "DMI.Xenoarch.Crafting.CraftRecipe");
            Assets(crafting, "Refining", "DMI.Xenoarch.Materials.RefineRecipe");
            Assets(crafting, "Materials", "DMI.Xenoarch.Materials.MaterialDefinition");

            // ---- 12. Puzzles ---------------------------------------------------------------------------------
            Stub("Puzzles", "Artifact Puzzles", "The artifact puzzle (ArtifactPuzzleWindow) has no tunable data yet; its rules are in code. Tab reserved; it fills in when puzzle settings move to a profile.");

            // ---- 13. Economy, Items, Journals ----------------------------------------------------------------
            const string economy = "Economy & Items";
            Assets(economy, "Vendors", "DMI.Xenoarch.Economy.VendorDefinition");
            Assets(economy, "Items", "DMI.Xenoarch.Items.ItemDefinition");
            Stub(economy, "Economy Settings", "EconomySettings (prices, rank unlocks) is created in code by EconomyService, not an asset yet. Tab reserved.");

            const string story = "Journals & Objectives";
            Assets(story, "Journal Entries", "DMI.Xenoarch.Journals.JournalEntry");
            Assets(story, "Objectives", "DMI.Xenoarch.Objectives.ObjectiveDefinition");
            Assets(story, "Gates", "DMI.Xenoarch.Core.GateDefinition");

            // ---- 14. Rendering -------------------------------------------------------------------------------
            const string render = "Rendering";
            Assets(render, "Plexstone Glass FX Profile", "DMI.Xenoarch.Rendering.XenoarchGlassProfile",
                "Cracks, flight wiring, climate and live reflection settings used by Plexstone Glass FX in Play.");
            Add(render, "Plexstone Glass Materials",
                StudioTargets.AssetPaths("Assets/_Project/Shaders/Glass/Materials/M_Plexstone_Glass.mat",
                                         "Assets/_Project/Shaders/Glass/Materials/M_Xenoarch_Glass_Outer.mat",
                                         "Assets/_Project/Shaders/Glass/Materials/M_Xenoarch_Glass_Inner.mat"),
                "", null, "Plexstone is the current single pane; Outer and Inner are legacy two-pane materials.");
            Scene(render, "Plexstone Glass FX (live)", "DMI.Xenoarch.Rendering.XenoarchGlassFX",
                "The live component. Edit mode is read-only (it lives in Ship_Starter); use the profile tab to keep changes.");
            Sfs(render, "Post-Processing", "postProcess");

            // ---- 15. Audio -----------------------------------------------------------------------------------
            const string audio = "Audio";
            Res(audio, "Music", "Audio/BackgroundMusicCatalog");
            Assets(audio, "UI Sounds", "DMI.Xenoarch.Audio.UISoundCatalog");
            Assets(audio, "Footstep Sounds", "DMI.Xenoarch.Audio.ProSoundFootstepCatalog");

            // ---- 16. Core ------------------------------------------------------------------------------------
            Res("Core", "Game Config", "XenoarchConfig");
            Add("Core", "Studio Settings", () => new List<Object> { StudioPresetLibrary.Active }, "",
                new HashSet<string> { "entries" }, "Editor window shortcut (default F12) and preset scales.");

            // ---- 17. Planned ---------------------------------------------------------------------------------
            const string planned = "Planned";
            Stub(planned, "Ancient Ruins", "Ruins placed near dig sites (density, clearance, civilization style). Tab fills in when the system is built.");
            Stub(planned, "Descent & Landing Plan", "Collision-first predictive landing, Arrival Readiness, Surface Lock (roadmap Phase 3).");
            Stub(planned, "Tony's Moon Excavation", "Non-voxel excavation slice, geological layers, buried chambers (roadmap Phase 2).");
            Stub(planned, "Celestial Codex", "Cartography alignment solver and Sol expedition (roadmap G1-G2).");
            Stub(planned, "Dynamic Universe", "Comet flybys, meteor showers, solar activity (roadmap G5).");
        }

        // ---- helpers ----------------------------------------------------------------------------------------
        /// <summary>A tab drawn by custom code registered in <see cref="StudioCustomDrawers"/> (editor today, in-game panel later).</summary>
        static void Custom(string category, string title, string id, string note)
        {
            StudioRegistry.Register(new StudioTab
            {
                Id = id, Category = category, Title = title, Order = (_order += 10), Note = note,
                DrawCustom = root => StudioCustomDrawers.Draw(id, root),
            });
        }

        /// <summary>Celestial body fields the bake tools overwrite (hidden in the Studio so edits are not silently lost).</summary>
        static readonly HashSet<string> BakedBodyFields = new HashSet<string> { "surfaceMap", "surfaceMapRect", "baseLanding", "hasBaseLanding" };

        /// <summary>Play only: re-apply the current scene's environment after an Environments edit.</summary>
        static void RefreshEnvironment(Object o)
        {
            if (!Application.isPlaying) return;
            var d = Object.FindAnyObjectByType<DMI.Xenoarch.Galaxy.EnvironmentDirector>();
            if (d != null) d.Apply(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
        }

        static string Id(string category, string title) => (category + "/" + title).Replace(" ", "");

        static void Add(string category, string title, Func<List<Object>> targets, string memberPath, HashSet<string> exclude,
                        string note, Action<Object> onChanged = null, string idOverride = null)
        {
            StudioRegistry.Register(new StudioTab
            {
                Id = idOverride ?? Id(category, title), Category = category, Title = title, Order = (_order += 10), Targets = targets,
                MemberPath = memberPath ?? "", ExcludeTopLevel = exclude, Note = note, OnChanged = onChanged,
            });
        }

        static void Sfs(string category, string title, string section)
            => Add(category, title, StudioTargets.Resource(SfsResource), section, null, "SpaceFlightSettings." + section);

        static void Res(string category, string title, string resourcePath)
            => Add(category, title, StudioTargets.Resource(resourcePath), "", null, "Resources/" + resourcePath);

        static void Assets(string category, string title, string typeName, string note = null)
            => Add(category, title, StudioTargets.Assets(typeName), "", null, note ?? ShortType(typeName) + " assets");

        static void Scene(string category, string title, string typeName, string note, Action<Object> onChanged = null)
            => Add(category, title, StudioTargets.Scene(typeName), "", null,
                   note ?? ShortType(typeName) + " in the open scenes (Play-mode edits are runtime only).", onChanged);

        /// <summary>Player components: the live player in Play, otherwise the player prefab from XenoarchConfig.</summary>
        static void Player(string category, string title, string typeName)
        {
            Func<List<Object>> targets = () =>
            {
                var live = StudioTargets.Scene(typeName)();
                if (live.Count > 0) return live;
                var t = StudioTypes.Find(typeName);
                var cfg = Resources.Load<DMI.Xenoarch.Core.XenoarchConfig>(DMI.Xenoarch.Core.XenoarchConfig.ResourcePath);
                if (t == null || cfg == null || cfg.playerPrefab == null) return new List<Object>();
                return cfg.playerPrefab.GetComponentsInChildren(t, true).Cast<Object>().ToList();
            };
            Add(category, title, targets, "", null, ShortType(typeName) + " (player prefab in edit mode, live player in Play).");
        }

        /// <summary>Runtime sun: live materials first (what you see in flight), then SunDirector sliders.</summary>
        static List<Object> FindSunTargets()
        {
            var list = new List<Object>();
            // Preferred order: corona/glow (prominences), photosphere, then the parked/surface disc.
            string[] order = { "Xenoarch/StarCorona", "Xenoarch/StarPlasma", "Xenoarch/SunDisc" };
            var mats = StudioTargets.MaterialsByShader(order)();
            foreach (var name in order)
                foreach (var o in mats)
                {
                    var m = o as Material;
                    if (m != null && m.shader != null && m.shader.name == name) list.Add(m);
                }
            list.AddRange(StudioTargets.Scene("DMI.Xenoarch.Galaxy.SunDirector")());
            return list;
        }

        static void Stub(string category, string title, string note)
        {
            StudioRegistry.Register(new StudioTab
            {
                Id = Id(category, title), Category = category, Title = title, Order = (_order += 10), IsStub = true, Note = note,
            });
        }

        static string ShortType(string full) { int i = full.LastIndexOf('.'); return i >= 0 ? full.Substring(i + 1) : full; }
    }
}
