using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.UI;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Shared live ship marker for the helm starmap and the Navigation Terminal maps.
    /// Draws a clear SHIP chevron + label at the live system pose while flying, and beside the
    /// current body when parked, landed, or docked.
    /// </summary>
    public static class SpaceMapShipMarker
    {
        const float MinVelocityHeading = 0.5f;

        public static void Clear(MapView3D map)
        {
            if (map == null) return;
            map.HasShip = false;
            map.ShipAtLocation = false;
        }

        public static void PlaceOnGalaxyMap(MapView3D map, ExplorationService x, SpaceFlightSettings s)
        {
            Clear(map);
            if (map == null || x == null || string.IsNullOrEmpty(x.Ship.currentSystemId)) return;
            for (int i = 0; i < map.Items.Count; i++)
            {
                var it = map.Items[i];
                if (it.id != x.Ship.currentSystemId) continue;
                Configure(map, it.pos, 0f, true, it.pos, Mathf.Max(4f, it.size * 0.5f), s);
                return;
            }
        }

        public static void PlaceOnSystemMap(MapView3D map, ExplorationService x, StarSystemDefinition sys,
            Dictionary<string, Vector3> placed, float maxAU, SpaceFlightSettings s)
        {
            Clear(map);
            if (map == null || x == null || sys == null) return;
            if (x.CurrentSystem != null && sys.Id != x.CurrentSystem.Id) return;

            var d = SpaceFlightDirector.Instance;
            bool atBody = IsAtBody(x, d);
            string hereId = x.Ship != null ? x.Ship.currentBodyId : null;

            if (atBody && !string.IsNullOrEmpty(hereId) && placed != null && placed.TryGetValue(hereId, out var at))
            {
                float rad = BodyRadius(map, hereId);
                Configure(map, at, ShipHeading(d, x), true, at, rad, s);
                return;
            }

            if (!TryLiveWorld(x, d, out var world)) return;
            float mAU = Mathf.Max(1f, s != null ? s.scale.metersPerAU : 2e6f);
            var pos = SpaceOrbitLayout.WorldToMap(world, maxAU, mAU);
            Configure(map, pos, ShipHeading(d, x), false, pos, 6f, s);
        }

        static bool IsAtBody(ExplorationService x, SpaceFlightDirector d)
        {
            if (x?.Ship == null) return false;
            if (x.Ship.landed || x.Ship.docked) return true;
            if (d == null) return !string.IsNullOrEmpty(x.Ship.currentBodyId);
            if (d.Mode == SpaceFlightMode.Docked || d.Mode == SpaceFlightMode.Docking) return true;
            if (d.Mode == SpaceFlightMode.Parked && (d.Pilot == null || !d.Pilot.Controlling))
                return true;
            return false;
        }

        static bool TryLiveWorld(ExplorationService x, SpaceFlightDirector d, out SpaceVector3d world)
        {
            if (d != null && d.Origin != null)
            {
                world = d.Origin.Focus;
                return true;
            }
            if (x?.Ship != null && x.Ship.hasSpacePose)
            {
                world = new SpaceVector3d(x.Ship.spacePosX, x.Ship.spacePosY, x.Ship.spacePosZ);
                return true;
            }
            world = SpaceVector3d.Zero;
            return false;
        }

        static float BodyRadius(MapView3D map, string id)
        {
            float rad = 6f;
            if (map == null) return rad;
            for (int i = 0; i < map.Items.Count; i++)
                if (map.Items[i].id == id) { rad = Mathf.Max(4f, map.Items[i].size * 0.5f); break; }
            return rad;
        }

        static void Configure(MapView3D map, Vector3 pos, float heading, bool atLocation, Vector3 anchor, float anchorRadius, SpaceFlightSettings s)
        {
            map.HasShip = true;
            map.ShipPos = pos;
            map.ShipHeading = heading;
            map.ShipAtLocation = atLocation;
            map.ShipAnchor = atLocation ? anchor : pos;
            map.ShipAnchorRadius = anchorRadius;
            map.ShipColor = s != null ? s.hud.routeGold : XenoarchPalette.Primary;
            map.ShipLabel = "SHIP";
        }

        static float ShipHeading(SpaceFlightDirector d, ExplorationService x)
        {
            if (d != null && d.Origin != null)
            {
                Vector3 dir = Vector3.zero;
                var p = d.Pilot;
                if (p != null && p.Velocity.sqrMagnitude >= MinVelocityHeading * MinVelocityHeading)
                    dir = p.Velocity;
                if (dir.sqrMagnitude < 1e-6f)
                    dir = d.Origin.FocusRotation * Vector3.forward;
                dir.y = 0f;
                if (dir.sqrMagnitude > 1e-6f) return Mathf.Atan2(dir.x, dir.z);
            }
            if (x?.Ship != null && x.Ship.hasSpacePose)
            {
                var q = x.Ship.spaceRotation;
                if (q.x != 0f || q.y != 0f || q.z != 0f || q.w != 0f)
                {
                    var dir = q * Vector3.forward;
                    dir.y = 0f;
                    if (dir.sqrMagnitude > 1e-6f) return Mathf.Atan2(dir.x, dir.z);
                }
            }
            return 0f;
        }
    }
}
