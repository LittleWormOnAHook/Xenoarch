using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Builds a tangent-plane Unity Terrain tile for a landing on Tony's Moon: height-profile samples, spherical
    /// curvature drape, a flattened ship footprint, and a rover-limit corridor toward a nearby site when one is on the tile.
    /// </summary>
    public static class TonysMoonPatch
    {
        public struct Result
        {
            public Terrain terrain;
            public Vector3 origin;       // world-space centre (visit offset)
            public Vector3 east, north, up;
            public float visualRadius;   // metres, the space-view sphere radius used for draping
            public Vector3 shipStand;    // flattened pad, world
            public Quaternion shipRot;
        }

        public static string PersistKey(int worldSeed, float lat, float lon)
        {
            // Half-tile bins so a reland near the same spot reuses digs; worldSeed keeps saves isolated.
            float R = Mathf.Max(1000f, VisualRadiusFallback());
            float bin = TonysMoonIds.TileSize * 0.5f;
            float east = lon * Mathf.Deg2Rad * R;
            float north = lat * Mathf.Deg2Rad * R;
            int bx = Mathf.RoundToInt(east / bin);
            int bz = Mathf.RoundToInt(north / bin);
            return $"tonys_moon/{worldSeed}/{bx}_{bz}";
        }

        public static float VisualRadiusFallback()
        {
            if (TonysMoonLanding.LandingSurfaceRadius > 1000f)
                return TonysMoonLanding.LandingSurfaceRadius;
            var d = SpaceFlightDirector.Instance;
            if (d != null && d.Builder != null && d.Builder.TryGetBodyPosition(TonysMoonIds.BodyId, out _, out float r) && r > 1f)
                return r;
            var s = SpaceFlightSettings.Active;
            float scale = s != null ? s.scale.planetScale : 0.02f;
            return Mathf.Max(200f, TonysMoonIds.RadiusKm * 1000f * scale);
        }

        public static Result Build(Transform parent, Vector3 origin, Quaternion rotation, float lat, float lon, int worldSeed, int layer)
        {
            float size = TonysMoonIds.TileSize;
            int res = TonysMoonIds.HeightmapResolution;
            float maxH = TonysMoonIds.TerrainHeight;
            float R = VisualRadiusFallback();
            var profile = PlanetHeightCatalog.For(TonysMoonIds.BodyId);

            var up = rotation * Vector3.up;
            var east = rotation * Vector3.right;
            var north = rotation * Vector3.forward;

            var data = new TerrainData();
            data.heightmapResolution = res;
            data.size = new Vector3(size, maxH, size);

            float[,] heights = new float[res, res];
            float step = size / (res - 1);
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            // Work in a scratch of "metres above tangent plane", then normalize into 0..1.
            var raw = new float[res, res];
            for (int z = 0; z < res; z++)
            {
                float northM = -size * 0.5f + z * step;
                for (int x = 0; x < res; x++)
                {
                    float eastM = -size * 0.5f + x * step;
                    float sag = -(eastM * eastM + northM * northM) / (2f * Mathf.Max(1f, R));
                    float h = sag + SampleProfile(profile, R, lat, lon, eastM, northM);
                    raw[z, x] = h;
                    if (h < min) min = h;
                    if (h > max) max = h;
                }
            }
            float span = Mathf.Max(1f, max - min + 8f);
            // Keep a little headroom so flatten and drape stay inside the heightmap.
            data.size = new Vector3(size, Mathf.Clamp(span + 20f, 40f, 400f), size);
            float heightSpan = data.size.y;
            for (int z = 0; z < res; z++)
                for (int x = 0; x < res; x++)
                    heights[z, x] = (raw[z, x] - min + 4f) / heightSpan;

            FlattenDisc(heights, res, step, size, Vector2.zero, TonysMoonIds.FlattenRadius, 2.2f);
            var nearest = NearestDigOnTile(R, lat, lon, size * 0.5f - 40f);
            if (nearest.ok)
                FlattenCorridor(heights, res, step, size, Vector2.zero, new Vector2(nearest.east, nearest.north), 9f, 18f);

            data.SetHeights(0, 0, heights);

            var go = Terrain.CreateTerrainGameObject(data);
            go.name = "TonysMoon Patch";
            go.layer = layer;
            go.transform.SetParent(parent, false);
            // Terrain origin is the SW corner, local Y-up.
            go.transform.SetPositionAndRotation(origin - east * (size * 0.5f) - north * (size * 0.5f), rotation);

            float mid = heights[res / 2, res / 2] * data.size.y;
            var shipStand = origin + up * mid;
            // Snap to the actual surface.
            if (Physics.Raycast(origin + up * (data.size.y + 20f), -up, out var hit, data.size.y + 80f, ~0, QueryTriggerInteraction.Ignore))
                shipStand = hit.point;

            var result = new Result
            {
                terrain = go.GetComponent<Terrain>(),
                origin = origin,
                east = east,
                north = north,
                up = up,
                visualRadius = R,
                shipStand = shipStand,
                shipRot = rotation
            };
            PlaceCoveredSites(result, lat, lon, size);
            return result;
        }

        static float SampleProfile(PlanetHeightProfile profile, float R, float lat0, float lon0, float east, float north)
        {
            if (profile == null) return 0f;
            float lat = lat0 + (north / Mathf.Max(1f, R)) * Mathf.Rad2Deg;
            float cos = Mathf.Max(0.2f, Mathf.Cos(lat0 * Mathf.Deg2Rad));
            float lon = lon0 + (east / (Mathf.Max(1f, R) * cos)) * Mathf.Rad2Deg;
            float wx = lon * Mathf.Deg2Rad * R;
            float wz = lat * Mathf.Deg2Rad * R;
            return profile.Sample(wx, wz);
        }

        static void FlattenDisc(float[,] h, int res, float step, float size, Vector2 centre, float radius, float falloff)
        {
            int cx = Mathf.RoundToInt((centre.x + size * 0.5f) / step);
            int cz = Mathf.RoundToInt((centre.y + size * 0.5f) / step);
            cx = Mathf.Clamp(cx, 0, res - 1);
            cz = Mathf.Clamp(cz, 0, res - 1);
            float target = h[cz, cx];
            float rad = Mathf.Max(1f, radius);
            int r = Mathf.CeilToInt(rad * falloff / step) + 1;
            for (int z = Mathf.Max(0, cz - r); z <= Mathf.Min(res - 1, cz + r); z++)
            {
                for (int x = Mathf.Max(0, cx - r); x <= Mathf.Min(res - 1, cx + r); x++)
                {
                    float dx = (x - cx) * step, dz = (z - cz) * step;
                    float d = Mathf.Sqrt(dx * dx + dz * dz);
                    float t = 1f - Mathf.Clamp01((d - rad) / Mathf.Max(0.01f, rad * (falloff - 1f)));
                    t = t * t * (3f - 2f * t);
                    h[z, x] = Mathf.Lerp(h[z, x], target, t);
                }
            }
        }

        // 9 m half-width, 18° cruise: drop any step that would be steeper than the rover limit toward the site.
        static void FlattenCorridor(float[,] h, int res, float step, float size, Vector2 from, Vector2 to, float halfWidth, float maxDeg)
        {
            var delta = to - from;
            float len = delta.magnitude;
            if (len < 8f) return;
            var dir = delta / len;
            var perp = new Vector2(-dir.y, dir.x);
            float maxSlope = Mathf.Tan(maxDeg * Mathf.Deg2Rad);
            int samples = Mathf.CeilToInt(len / step);
            float start = SampleBilinear(h, res, step, size, from);
            for (int i = 0; i <= samples; i++)
            {
                float t = i / (float)samples;
                var p = from + dir * (len * t);
                float allowed = start + maxSlope * (len * t);
                // Also don't climb faster than the limit the other way: clamp toward a linear grade to the end.
                float end = SampleBilinear(h, res, step, size, to);
                float grade = Mathf.Lerp(start, end, t);
                float target = Mathf.Min(allowed, grade + 0.25f);
                int r = Mathf.CeilToInt(halfWidth / step) + 1;
                int cx = Mathf.RoundToInt((p.x + size * 0.5f) / step);
                int cz = Mathf.RoundToInt((p.y + size * 0.5f) / step);
                for (int z = Mathf.Max(0, cz - r); z <= Mathf.Min(res - 1, cz + r); z++)
                {
                    for (int x = Mathf.Max(0, cx - r); x <= Mathf.Min(res - 1, cx + r); x++)
                    {
                        float east = -size * 0.5f + x * step;
                        float north = -size * 0.5f + z * step;
                        float lat = Vector2.Dot(new Vector2(east, north) - p, perp);
                        if (Mathf.Abs(lat) > halfWidth + step) continue;
                        float k = 1f - Mathf.Clamp01((Mathf.Abs(lat) - halfWidth * 0.6f) / Mathf.Max(0.01f, halfWidth * 0.4f + step));
                        if (h[z, x] > target) h[z, x] = Mathf.Lerp(h[z, x], target, k);
                    }
                }
            }
        }

        static float SampleBilinear(float[,] h, int res, float step, float size, Vector2 p)
        {
            float u = (p.x + size * 0.5f) / step;
            float v = (p.y + size * 0.5f) / step;
            int x0 = Mathf.Clamp(Mathf.FloorToInt(u), 0, res - 1);
            int z0 = Mathf.Clamp(Mathf.FloorToInt(v), 0, res - 1);
            int x1 = Mathf.Min(x0 + 1, res - 1);
            int z1 = Mathf.Min(z0 + 1, res - 1);
            float tx = u - x0, tz = v - z0;
            float a = Mathf.Lerp(h[z0, x0], h[z0, x1], tx);
            float b = Mathf.Lerp(h[z1, x0], h[z1, x1], tx);
            return Mathf.Lerp(a, b, tz);
        }

        struct Near { public bool ok; public float east, north; public string id; }

        static Near NearestDigOnTile(float R, float lat, float lon, float maxRange)
        {
            var n = new Near();
            float best = maxRange;
            foreach (var p in TonysMoonWorld.Pois)
            {
                if (!p.isDigSite) continue;
                Enu(R, lat, lon, p.latitude, p.longitude, out float e, out float nn);
                float d = Mathf.Sqrt(e * e + nn * nn);
                if (d >= best) continue;
                best = d; n = new Near { ok = true, east = e, north = nn, id = p.id };
            }
            return n;
        }

        public static void Enu(float R, float lat0, float lon0, float lat, float lon, out float east, out float north)
        {
            float dLat = (lat - lat0) * Mathf.Deg2Rad * R;
            float dLon = (lon - lon0) * Mathf.Deg2Rad * R * Mathf.Max(0.2f, Mathf.Cos(lat0 * Mathf.Deg2Rad));
            east = dLon;
            north = dLat;
        }

        static void PlaceCoveredSites(Result tile, float lat, float lon, float size)
        {
            float half = size * 0.5f - 8f;
            foreach (var p in TonysMoonWorld.Pois)
            {
                if (!p.isDigSite) continue;
                Enu(tile.visualRadius, lat, lon, p.latitude, p.longitude, out float e, out float n);
                if (Mathf.Abs(e) > half || Mathf.Abs(n) > half) continue;
                var site = XenoarchRuntime.Session?.Exploration?.SiteDef(p.id);
                if (site == null) continue;
                var world = tile.origin + tile.east * e + tile.north * n;
                float y = tile.shipStand.y;
                if (Physics.Raycast(world + tile.up * 80f, -tile.up, out var hit, 160f, ~0, QueryTriggerInteraction.Ignore))
                    y = hit.point.y;
                // Scene-local xz for SiteMarkerDirector / the scanner: the visit tile is Y-up at origin.
                var local = world; // will be in the visit scene at visitOffset; directors use world/scene position.
                site.position = local;
                site.hasLandingHint = true;
                site.landingHint = tile.shipStand;
                site.hasSurfaceCoord = true;
                site.surfaceLatitude = p.latitude;
                site.surfaceLongitude = p.longitude;
            }
        }
    }
}
