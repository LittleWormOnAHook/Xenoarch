using System;
using System.Collections.Generic;
using DMI.Xenoarch.Core;
using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>
    /// Places Tony's Moon dig site, cache and other POIs from the per-save <see cref="WorldSeedState"/>.
    /// Positions are deterministic for a given seed, use stable site ids, and are re-applied on load (never written
    /// back to the site assets). Game-wide pre-run generation can replace <see cref="Rebuild"/> later; keep the
    /// result list and <see cref="TrySurfaceDir"/> contract.
    /// </summary>
    public static class TonysMoonWorld
    {
        public struct Poi
        {
            public string id;
            public string label;
            public float latitude;
            public float longitude;
            public bool isCache;
            public bool isDigSite;
        }

        static int _appliedSeed = int.MinValue;
        static readonly List<Poi> _pois = new List<Poi>(4);
        static readonly Dictionary<string, Vector3> _protoDryDirections = new Dictionary<string, Vector3>();
        static int _protoDrySeed = int.MinValue;
        static float _protoDryRadius;

        public static IReadOnlyList<Poi> Pois
        {
            get { Ensure(); return _pois; }
        }

        public static void Apply(GameSession session)
        {
            int seed = session?.WorldSeed != null ? session.WorldSeed.worldSeed : 0;
            if (seed == 0)
            {
                if (session != null) session.WorldSeed = WorldSeedState.Roll();
                seed = session != null ? session.WorldSeed.worldSeed : WorldSeedState.Current;
            }
            Rebuild(seed);
            ApplyToSites(session);
        }

        public static void Ensure()
        {
            int seed = WorldSeedState.Current;
            if (seed == 0 || seed == _appliedSeed && _pois.Count > 0) return;
            Rebuild(seed);
            ApplyToSites(XenoarchRuntime.Session);
        }

        /// <summary>Build a fresh POI list for <paramref name="worldSeed"/>. Swap-friendly: this is the only
        /// place that turns a seed into lat/lon. Site ids stay fixed so saves and HUD labels remain stable.</summary>
        public static void Rebuild(int worldSeed)
        {
            _pois.Clear();
            _appliedSeed = worldSeed;
            // Separate stream from galaxySeed / body.seed. Cheap local RNG; later this can call
            // ProceduralGalaxy.Stream(bodyId, "pois", worldSeed) without changing callers.
            var rng = new System.Random(Mix(worldSeed, TonysMoonIds.BodyId, "pois"));
            _pois.Add(Roll(rng, TonysMoonIds.DigSiteId, TonysMoonIds.DigDisplayName, isDig: true, isCache: false, latSpan: 55f));
            _pois.Add(RollSeparated(rng, TonysMoonIds.CacheSiteId, TonysMoonIds.CacheDisplayName, isDig: true, isCache: true, latSpan: 50f, minArcDeg: 35f));
            _pois.Add(RollSeparated(rng, TonysMoonIds.LookoutId, TonysMoonIds.LookoutDisplayName, isDig: false, isCache: false, latSpan: 40f, minArcDeg: 20f));
        }

        static Poi Roll(System.Random rng, string id, string label, bool isDig, bool isCache, float latSpan)
        {
            float lat = ((float)rng.NextDouble() - 0.5f) * 2f * latSpan;
            float lon = (float)rng.NextDouble() * 360f - 180f;
            return new Poi { id = id, label = label, latitude = lat, longitude = lon, isDigSite = isDig, isCache = isCache };
        }

        static Poi RollSeparated(System.Random rng, string id, string label, bool isDig, bool isCache, float latSpan, float minArcDeg)
        {
            for (int i = 0; i < 24; i++)
            {
                var p = Roll(rng, id, label, isDig, isCache, latSpan);
                bool ok = true;
                for (int j = 0; j < _pois.Count; j++)
                    if (ArcDeg(p, _pois[j]) < minArcDeg) { ok = false; break; }
                if (ok) return p;
            }
            return Roll(rng, id, label, isDig, isCache, latSpan);
        }

        static float ArcDeg(in Poi a, in Poi b)
        {
            var da = Dir(a.latitude, a.longitude);
            var db = Dir(b.latitude, b.longitude);
            return Vector3.Angle(da, db);
        }

        public static Vector3 Dir(float lat, float lon) => Quaternion.Euler(-lat, lon, 0f) * Vector3.forward;

        public static bool TrySurfaceDir(string id, out Vector3 dir)
        {
            dir = default;
            if (string.IsNullOrEmpty(id)) return false;
            Ensure();
            for (int i = 0; i < _pois.Count; i++)
            {
                if (_pois[i].id != id) continue;
                dir = Dir(_pois[i].latitude, _pois[i].longitude);
                return true;
            }
            // Site assets may also have authored (or applied) surface coords.
            var session = XenoarchRuntime.Session;
            var site = session?.Exploration?.SiteDef(id);
            if (site != null && !TonysMoonIds.IsBody(site.bodyId) && !site.hasSurfaceCoord &&
                SphericalBodyProfile.TryCreate(session?.Exploration?.Galaxy?.FindBody(site.bodyId), out var profile))
            {
                if (site.bodyId == ProtoB2130.BodyId || site.bodyId == "body.sol.earth")
                {
                    if (!TryBodyDryDirection(id, site.bodyId, profile.seed, profile.radiusMeters, out dir)) return false;
                }
                else
                {
                    var rng = new System.Random(DMI.Xenoarch.SpaceFlight.SpaceFlightMath.StableHash(id) ^ profile.seed);
                    float y = (float)rng.NextDouble() * 2f - 1f;
                    float a = (float)rng.NextDouble() * Mathf.PI * 2f;
                    float r = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
                    dir = new Vector3(r * Mathf.Cos(a), y, r * Mathf.Sin(a));
                }
                site.surfaceLatitude = Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) * Mathf.Rad2Deg;
                site.surfaceLongitude = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
                site.hasSurfaceCoord = true;
                return true;
            }
            if (site != null && site.hasSurfaceCoord)
            {
                dir = Dir(site.surfaceLatitude, site.surfaceLongitude);
                return true;
            }
            return false;
        }

        // Use the very height texture assigned to the close-up sphere, including the same equirectangular mapping.
        // No fallback to a random ocean direction when a dry footprint cannot be verified.
        public static bool TryProtoDryDirection(string id, out Vector3 direction)
            => TryBodyDryDirection(id, ProtoB2130.BodyId, ProtoB2130.Settings.seed, ProtoB2130.Settings.radiusMeters, out direction);

        static bool TryBodyDryDirection(string id, string bodyId, int recipeSeed, float recipeRadius, out Vector3 direction)
        {
            direction = default;
            if (_protoDrySeed != recipeSeed || _protoDryRadius != recipeRadius)
            {
                _protoDryDirections.Clear();
                _protoDrySeed = recipeSeed;
                _protoDryRadius = recipeRadius;
            }
            string key = bodyId + ":" + (id ?? "");
            if (_protoDryDirections.TryGetValue(key, out direction)) return direction.sqrMagnitude > 0.5f;
            var height = DMI.Xenoarch.SpaceFlight.TonysMoonPlanetForgeHook.LoadBodyHeight?.Invoke(bodyId);
            if (height == null || !height.isReadable) return false;
            int seed = DMI.Xenoarch.SpaceFlight.SpaceFlightMath.StableHash(id ?? "") ^ recipeSeed;
            var rng = new System.Random(seed);
            float radius = Mathf.Max(100f, recipeRadius);
            float arc = 25f / radius;
            for (int i = 0; i < 2048; i++)
            {
                float y = (float)rng.NextDouble() * 2f - 1f;
                float a = (float)rng.NextDouble() * Mathf.PI * 2f;
                float ring = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
                var d = new Vector3(ring * Mathf.Cos(a), y, ring * Mathf.Sin(a));
                var tangent = Vector3.Cross(d, Mathf.Abs(d.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                var bitangent = Vector3.Cross(d, tangent).normalized;
                bool dry = true;
                for (int x = -1; x <= 1 && dry; x++) for (int z = -1; z <= 1; z++)
                {
                    var p = (d + tangent * (x * arc) + bitangent * (z * arc)).normalized;
                    float u = Mathf.Atan2(p.z, p.x) / (Mathf.PI * 2f) + 0.5f;
                    // Match SGT's height UV polynomial; existing saved coordinates are left untouched.
                    float py = Mathf.Clamp(p.y, -1f, 1f);
                    float py2 = py * py;
                    float v = (bodyId == ProtoB2130.BodyId
                        ? py + py * py2 / 6f + 3f * py * py2 * py2 / 40f
                        : Mathf.Asin(py)) / Mathf.PI + 0.5f;
                    if (height.GetPixelBilinear(u, v).r <= 0.56f) { dry = false; break; }
                }
                if (dry) { direction = d; _protoDryDirections[key] = d; return true; }
            }
            _protoDryDirections[key] = Vector3.zero;
            return false;
        }

        public static bool ShowOnHud(string bodyId, string siteId)
        {
            if (!TonysMoonIds.IsBody(bodyId)) return false;
            Ensure();
            for (int i = 0; i < _pois.Count; i++)
                if (_pois[i].id == siteId) return true;
            return false;
        }

        public static IEnumerable<Poi> HudPois(string bodyId)
        {
            if (!TonysMoonIds.IsBody(bodyId)) yield break;
            Ensure();
            for (int i = 0; i < _pois.Count; i++) yield return _pois[i];
        }

        public static bool TryGet(string id, out Poi poi)
        {
            Ensure();
            for (int i = 0; i < _pois.Count; i++)
                if (_pois[i].id == id) { poi = _pois[i]; return true; }
            poi = default;
            return false;
        }

        static void ApplyToSites(GameSession session)
        {
            var x = session?.Exploration;
            if (x == null) return;
            for (int i = 0; i < _pois.Count; i++)
            {
                var p = _pois[i];
                if (!p.isDigSite) continue;
                var site = x.SiteDef(p.id);
                if (site == null) continue;
                site.hasSurfaceCoord = true;
                site.surfaceLatitude = p.latitude;
                site.surfaceLongitude = p.longitude;
                // Keep site ids stable. Local scene xz is filled in when a landing patch covers this POI.
            }
        }

        static int Mix(int worldSeed, string bodyId, string stream)
        {
            unchecked
            {
                int h = 17;
                h = h * 31 + worldSeed;
                h = h * 31 + (bodyId != null ? bodyId.GetHashCode() : 0);
                h = h * 31 + (stream != null ? stream.GetHashCode() : 0);
                return h == 0 ? 1 : h;
            }
        }
    }
}
