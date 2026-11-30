using DMI.Xenoarch.Core;
using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>
    /// Scene-flow rules for the ship: travel (orbit change, stays aboard), land/dock (leave the ship into the body's
    /// scene) and return to the ship. State changes go through <see cref="ExplorationService"/>; scenes through the runtime.
    /// </summary>
    public static class ShipTravel
    {
        public const string ShipScene = SceneNames.ShipStarter;
        public const string ShipSpawnBridge = PlayerSpawnIds.Default;
        public const string ShipSpawnAirlock = "airlock";
        /// <summary>Beside the bay shuttle (a placed PlayerSpawnPoint with this id wins; otherwise ShuttleBayShuttle makes one).</summary>
        public const string ShipSpawnShuttleBay = "shuttle_bay";
        /// <summary>Planet arrival spawn created beside the landed shuttle (ShuttleDirector).</summary>
        public const string ShuttleSpawn = "shuttle";

        /// <summary>Planets/moons are reached by shuttle from the airlock (the ship stays where it is); stations dock.</summary>
        public static bool UsesShuttle(CelestialBodyDefinition b) => b != null && b.HasLanding && b.kind != CelestialKind.Station && !DMI.Xenoarch.SpaceFlight.TonysMoonLanding.IsBody(b);

        /// <summary>Take the shuttle down to the current body, landing near <paramref name="siteId"/> (empty = base zone).</summary>
        public static bool TakeShuttle(string siteId, out string reason)
        {
            reason = null;
            var x = X; var rt = XenoarchRuntime.Instance;
            if (x == null || rt == null) { reason = "No session"; return false; }
            var body = x.CurrentBody;
            if (!UsesShuttle(body)) { reason = body == null ? "Nothing in range" : "No surveyed landing zone"; return false; }
            var gate = BodyGates.LandingBlock(XenoarchRuntime.Session, body);   // Io heat shield, EVA suits
            if (gate != null) { reason = gate; return false; }
            x.Ship.shuttleSiteId = siteId ?? "";
            x.Body(body.Id).visited = true;
            XenoarchRuntime.Session?.Survey?.NoteLanded(body.Id); // shuttle descents do not set Ship.landed: record the landing explicitly
            var site = string.IsNullOrEmpty(siteId) ? null : x.SiteDef(siteId);
            var st = site != null ? x.Site(site.Id) : null;
            string where = site == null ? "base landing zone" : st != null && st.revealLevel >= (int)SiteRevealLevel.Pinpointed ? site.displayName : st != null && st.revealLevel <= 0 ? "selected landing zone" : "orbital signature";
            Scenes.SceneLoader.NextTitle = $"Shuttle descent: {body.displayName}";
            Scenes.SceneLoader.NextSubtitle = $"Landing near the {where}";
            Debug.Log($"[Xenoarch] Shuttle to {body.displayName} ({(site != null ? site.Id : "base zone")})");
            return rt.Travel(body.sceneName, ShuttleSpawn);
        }

        static ExplorationService X => XenoarchRuntime.Session?.Exploration;

        /// <summary>In-system hop: spends fuel and re-enters the ship scene in the new orbit (fade = "jump").</summary>
        public static bool TravelTo(CelestialBodyDefinition body, out string reason)
        {
            reason = null;
            var x = X; var rt = XenoarchRuntime.Instance;
            if (x == null || rt == null) { reason = "No session"; return false; }
            if (!x.CommitTravel(body, out reason)) return false;
            Debug.Log($"[Xenoarch] Ship travelled to {body.displayName} (fuel {x.Ship.fuel:0.#}/{x.Ship.fuelCapacity:0})");
            Scenes.SceneLoader.NextTitle = $"In-system transit: {body.displayName}";
            return rt.Travel(ShipScene, ShipSpawnBridge);
        }

        /// <summary>Land on / dock at the current body (needs a landing scene).</summary>
        public static bool Disembark(out string reason)
        {
            reason = null;
            var x = X; var rt = XenoarchRuntime.Instance;
            if (x == null || rt == null) { reason = "No session"; return false; }
            var body = x.CurrentBody;
            if (body == null || !body.HasLanding) { reason = "No surveyed landing zone"; return false; }
            var gate = BodyGates.LandingBlock(XenoarchRuntime.Session, body);
            if (gate != null) { reason = gate; return false; }
            bool station = body.kind == CelestialKind.Station;
            var dir = DMI.Xenoarch.SpaceFlight.SpaceFlightDirector.Instance;
            if (dir != null && dir.Builder != null && station)
            {
                // Authored runtime stations (TradeHub, etc.) must use SpaceStationVisit, not body.sceneName.
                var docks = dir.Builder.Stations;
                if (docks != null)
                {
                    for (int i = 0; i < docks.Count; i++)
                    {
                        var p = docks[i];
                        if (p == null) continue;
                        var a = p.Anchor;
                        if (p.stationId == body.Id || (a != null && a.id == body.Id))
                        {
                            reason = "Use the ship airlock to exit to the station";
                            return false;
                        }
                    }
                }
            }
            x.SetLanded(!station, station);
            var bd = x.Body(body.Id); bd.visited = true;
            if (!station) XenoarchRuntime.Session?.Survey?.NoteLanded(body.Id);
            Scenes.SceneLoader.NextTitle = station ? $"Docking: {body.displayName}" : $"Landing: {body.displayName}";
            return rt.Travel(body.sceneName, string.IsNullOrEmpty(body.arrivalSpawnId) ? PlayerSpawnIds.Default : body.arrivalSpawnId);
        }

        /// <summary>From a surface/station scene back aboard (arrives at the airlock).</summary>
        public static bool ReturnToShip()
        {
            var rt = XenoarchRuntime.Instance;
            if (rt == null) return false;
            Scenes.SceneLoader.NextTitle = "Returning to the ship";
            var b = X?.CurrentBody;
            Scenes.SceneLoader.NextSubtitle = b != null ? $"Shuttle ascent from {b.displayName}" : null;
            return rt.Travel(ShipScene, ShipSpawnShuttleBay + "|" + ShipSpawnAirlock); // bay, else the airlock
        }

        public static string LocationText(ExplorationService x)
        {
            var b = x?.CurrentBody;
            if (b == null) return "Deep space";
            string mode = x.Ship.docked ? "Docked at" : x.Ship.landed ? "Landed on" : "In orbit of";
            return $"{mode} {b.displayName}";
        }
    }
}
