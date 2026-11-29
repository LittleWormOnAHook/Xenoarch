using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// F1 groundwork for landing and docking: on a station (or big asteroid) root, finds the children the flow uses by
    /// name (settings.docking): LandingX* = landing pad, Port* = sideways dock, PlayerSpawn* = where the player appears
    /// inside, *Airlock* = the clickable airlock past the shuttle bay. Also holds the station's seeded services (vendors,
    /// Deuterium fuel, the Artifacts Guild of Xeno Archeology). F3 adds the Land / Dock popup and the auto approach.
    /// </summary>
    public sealed class SpaceDockPoints : MonoBehaviour
    {
        public string stationId;
        public string displayName;
        public List<Transform> landingPads = new List<Transform>();
        public List<Transform> ports = new List<Transform>();
        public List<Transform> playerSpawns = new List<Transform>();
        public List<Transform> airlocks = new List<Transform>();
        public bool hasVendors, hasFuel, hasAgxa;
        /// <summary>Scene whose vendors (VendorDefinition.sceneName) open terminals in this station's visit copy (TradeHub_Sol).</summary>
        public string vendorScene;
        /// <summary>F3 station visit: the prefab and the spawned copy, so a walkable copy can be rebuilt for the player.</summary>
        public GameObject sourcePrefab;
        public Transform instanceRoot;

        SpaceAnchor _anchor;
        /// <summary>The station's SpaceAnchor (same GameObject): its true double-precision position. The transform is
        /// impostor-placed (pulled in and scaled down) beyond the impostor distance, so never measure from it far out.</summary>
        public SpaceAnchor Anchor => _anchor != null ? _anchor : (_anchor = GetComponent<SpaceAnchor>());

        public bool CanLand => landingPads.Count > 0;
        public bool CanDock => ports.Count > 0;

        public void Scan(SpaceFlightSettings s)
        {
            landingPads.Clear(); ports.Clear(); playerSpawns.Clear(); airlocks.Clear();
            foreach (var t in GetComponentsInChildren<Transform>(true))
            {
                if (t == transform) continue;
                string n = t.name;
                if (SpaceFlightMath.IsLandingPad(n, s)) landingPads.Add(t);
                else if (SpaceFlightMath.IsDockPort(n, s)) ports.Add(t);
                else if (SpaceFlightMath.IsPlayerSpawn(n, s)) playerSpawns.Add(t);
                if (SpaceFlightMath.IsAirlock(n, s)) airlocks.Add(t);
            }
        }

        public string Summary() =>
            $"{displayName}: pads {landingPads.Count}, ports {ports.Count}, spawns {playerSpawns.Count}, airlocks {airlocks.Count}" +
            $"{(hasVendors ? ", vendors" : "")}{(hasFuel ? ", fuel" : "")}{(hasAgxa ? ", AGXA" : "")}";
    }
}
