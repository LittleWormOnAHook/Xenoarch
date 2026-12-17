using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.Studio
{
    /// <summary>Tab ids of the read-only Planets &amp; Terrain overview panels (Phase 2, 2026-12-14).</summary>
    public static class PlanetStudioOverviewTabs
    {
        public const string Overview = "Planets&Terrain/Overview";
        public const string StarLighting = "Planets&Terrain/Star&Lighting";
    }

    /// <summary>Computed light for one body, using the same formulas as SunDirector and SpaceSystemBuilder (display only), with the Phase 3 lighting profile applied.</summary>
    public struct PlanetStudioBodyLight
    {
        public StarPhysics.SunView view;
        /// <summary>Scene sun on a surface (planets / moons / dwarf planets) as it will be set: profile override, else surface constant x sqrt(flux) x system brightness.</summary>
        public float surfaceSun;
        /// <summary>Cabin [Sun Light] aboard the ship as it will be set.</summary>
        public float shipSun;
        /// <summary>The same two values with no per-system or per-body override (the derived defaults).</summary>
        public float derivedSurfaceSun, derivedShipSun;
        public bool surfaceOverridden, shipOverridden;
    }

    /// <summary>
    /// Star and lighting numbers for the Studio (runtime-side so an in-game panel can reuse them). Values mirror the code that
    /// sets the lights (SunDirector, SpaceSystemBuilder) and read the same <see cref="LightingProfiles"/> resolvers; nothing here
    /// changes a light. Star colour comes from the class letter unless a per-system override is set, radius / luminosity from
    /// the system asset or the StarPhysics table (0 = table).
    /// </summary>
    public static class PlanetStudioLighting
    {
        /// <summary>SunDirector inspector defaults, used when no SunDirector is running (edit mode).</summary>
        public const float DefaultSurfaceAtEarthFlux = 1.6f, DefaultShipAtEarthFlux = 1.1f;

        public static bool LiveSunDirector => SunDirector.Instance != null;
        public static float SurfaceAtEarthFlux => LightingProfiles.SurfaceAtEarthFlux(SunDirector.Instance != null ? SunDirector.Instance.surfaceLightAtEarthFlux : DefaultSurfaceAtEarthFlux);
        public static float ShipAtEarthFlux => LightingProfiles.ShipAtEarthFlux(SunDirector.Instance != null ? SunDirector.Instance.shipLightAtEarthFlux : DefaultShipAtEarthFlux);

        /// <summary>In-system star light (space layer) as it will be set for the system.</summary>
        public static float SpaceStarLight(StarSystemDefinition sys) => LightingProfiles.SpaceStarLight(sys != null ? sys.Id : null);
        /// <summary>The in-system star light with no override: the code's original 1.6.</summary>
        public static float DerivedSpaceStarLight => LightingProfiles.DefaultSpaceStarLight;

        public static PlanetStudioBodyLight For(GalaxyDefinition galaxy, CelestialBodyDefinition body, StarSystemDefinition system)
        {
            var v = StarPhysics.For(galaxy, body, system);
            float k = Mathf.Sqrt(Mathf.Max(0f, v.flux));
            string sid = system != null ? system.Id : null, bid = body != null ? body.Id : null;
            float surf = SurfaceAtEarthFlux * k, ship = ShipAtEarthFlux * k;
            var l = new PlanetStudioBodyLight
            {
                view = v, derivedSurfaceSun = surf, derivedShipSun = ship,
                surfaceSun = LightingProfiles.SurfaceSun(sid, bid, surf),
                shipSun = LightingProfiles.ShipSun(sid, bid, ship),
            };
            l.surfaceOverridden = !Mathf.Approximately(l.surfaceSun, surf);
            l.shipOverridden = !Mathf.Approximately(l.shipSun, ship);
            return l;
        }

        /// <summary>Where the star radius / luminosity comes from: "set on asset", "built-in table" or "default (1)".</summary>
        public static string Source(StarSystemDefinition sys, bool radius)
        {
            if (sys == null) return "default (1)";
            float own = radius ? sys.starRadiusSolar : sys.starLuminositySolar;
            if (own > 0f) return "set on the system";
            float table = radius ? StarPhysics.RadiusSolar(sys) : StarPhysics.LuminositySolar(sys);
            return Mathf.Approximately(table, 1f) && sys.Id != "sys.sol" ? "default (1)" : "built-in table";
        }
    }

    public sealed class PlanetStudioOverviewBody
    {
        public string id, name, kind, origin, parentId;
        public float orbitAU;
        public CelestialBodyDefinition source;
    }

    public sealed class PlanetStudioOverviewSystem
    {
        public string id, name, stellarClass, origin;
        public StarSystemDefinition source;
        public readonly List<PlanetStudioOverviewBody> bodies = new List<PlanetStudioOverviewBody>();
    }

    /// <summary>
    /// Every system and body for the Overview. In Play it reads the running game's galaxy (authored + generated + Proto +
    /// published). In edit mode it reads the authored galaxy asset, adds Proto (a private display copy; the game's copy is
    /// untouched), shows planets that are only generated in game as placeholders, and adds draft systems / bodies.
    /// It never runs the procedural generator (that would build sites outside a game session).
    /// </summary>
    public static class PlanetStudioCatalog
    {
        static StarSystemDefinition _protoDisplay;

        public static GalaxyDefinition LiveGalaxy => DMI.Xenoarch.Core.XenoarchRuntime.Session?.Exploration?.Galaxy;

        public static StarSystemDefinition ProtoDisplaySystem
        {
            get { if (_protoDisplay == null) _protoDisplay = ProtoB2130.CreateSystem(); return _protoDisplay; }
        }

        static string SystemOrigin(StarSystemDefinition s)
        {
            if (s.Id == ProtoB2130.SystemId) return "Proto (code)";
            if (ProceduralGalaxy.IsStudioSystem(s.Id)) return "published draft";
            if (s.Id.StartsWith("sys.gen.")) return "uncharted (generated)";
            return (s.hideFlags & HideFlags.DontSave) != 0 ? "generated" : "authored";
        }

        static string BodyOrigin(CelestialBodyDefinition b)
        {
            if (b.Id == ProtoB2130.BodyId) return "Proto (code)";
            if ((b.hideFlags & HideFlags.DontSave) != 0 || ProceduralGalaxy.IsGenerated(b.Id)) return "generated";
            return "authored";
        }

        public static List<PlanetStudioOverviewSystem> Build(GalaxyDefinition authored, PlanetDraftLibrary drafts)
        {
            var list = new List<PlanetStudioOverviewSystem>();
            var live = LiveGalaxy;
            var galaxy = live != null ? live : authored;
            if (galaxy != null)
                foreach (var s in galaxy.AllSystems)
                {
                    if (s == null || list.Exists(x => x.id == s.Id)) continue;
                    var e = new PlanetStudioOverviewSystem { id = s.Id, name = s.displayName, stellarClass = s.stellarClass, origin = SystemOrigin(s), source = s };
                    foreach (var b in s.AllBodies)
                        if (b != null)
                            e.bodies.Add(new PlanetStudioOverviewBody { id = b.Id, name = b.displayName, kind = b.kind.ToString(), origin = BodyOrigin(b), parentId = b.parentId, orbitAU = b.orbitAU, source = b });
                    if (live == null && s.BodyCount == 0)
                    {
                        var facts = StarFacts.For(s.Id);
                        if (facts != null)
                            foreach (var p in facts.planets)
                                e.bodies.Add(new PlanetStudioOverviewBody { name = p.name, kind = "Planet", origin = "generated in game", orbitAU = p.au });
                        else e.bodies.Add(new PlanetStudioOverviewBody { name = "(planets generated in game)", kind = "-", origin = "generated in game" });
                    }
                    list.Add(e);
                }
            if (!list.Exists(x => x.id == ProtoB2130.SystemId))
            {
                var s = ProtoDisplaySystem;
                var e = new PlanetStudioOverviewSystem { id = s.Id, name = s.displayName, stellarClass = s.stellarClass, origin = "Proto (code)", source = s };
                foreach (var b in s.AllBodies)
                    e.bodies.Add(new PlanetStudioOverviewBody { id = b.Id, name = b.displayName, kind = b.kind.ToString(), origin = "Proto (code)", parentId = b.parentId, orbitAU = b.orbitAU, source = b });
                list.Add(e);
            }
            if (drafts != null)
            {
                if (drafts.systems != null)
                    foreach (var d in drafts.systems)
                        if (d != null && !list.Exists(x => x.id == d.id))
                            list.Add(new PlanetStudioOverviewSystem { id = d.id, name = d.name, stellarClass = d.stellarClass, origin = "draft" });
                if (drafts.bodies != null)
                    foreach (var d in drafts.bodies)
                    {
                        if (d == null) continue;
                        var sys = list.Find(x => x.id == d.parentId);
                        if (sys == null || sys.bodies.Exists(b => b.id == d.id)) continue;
                        sys.bodies.Add(new PlanetStudioOverviewBody { id = d.id, name = d.name, kind = d.moon ? "Moon" : "Planet", origin = "draft", parentId = d.orbitParentId, orbitAU = d.orbitAU });
                    }
            }
            return list;
        }
    }
}
