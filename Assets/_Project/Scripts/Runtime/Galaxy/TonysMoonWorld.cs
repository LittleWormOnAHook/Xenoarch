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
            if (site != null && site.hasSurfaceCoord)
            {
                dir = Dir(site.surfaceLatitude, site.surfaceLongitude);
                return true;
            }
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
