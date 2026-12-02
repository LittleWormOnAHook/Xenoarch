using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Planetary
{
    /// <summary>
    /// An excavated opening in a planet's surface, in stable planet-relative coordinates (unit direction in the planet
    /// frame + surface radius of the opening + depth). Collision patches skip their triangles inside a cutout, so
    /// regenerating the rolling collider never fills a dug hole and the emergency clamp never pushes the player out of it.
    /// </summary>
    [Serializable]
    public struct PlanetaryCutout
    {
        /// <summary>Unit direction from the planet centre, planet-frame local.</summary>
        public double3 direction;
        /// <summary>Opening radius along the surface (m).</summary>
        public double radiusMeters;
        /// <summary>Deepest point below the surface (m).</summary>
        public double depthMeters;

        public PlanetaryCutout(double3 dir, double radius, double depth)
        {
            direction = math.normalizesafe(dir, new double3(0, 1, 0));
            radiusMeters = math.max(0.1, radius);
            depthMeters = math.max(0.0, depth);
        }

        /// <summary>Cone test: xyz = direction, w = cos(half-angle) for a sphere of <paramref name="baseRadius"/>.</summary>
        public double4 ToCone(double baseRadius)
        {
            double angle = radiusMeters / math.max(1.0, baseRadius);
            return new double4(direction, math.cos(math.min(angle, math.PI_DBL)));
        }
    }

    /// <summary>Per-body cutout list. Version changes on every edit so collision patches regenerate around new holes.</summary>
    public static class PlanetaryCutoutRegistry
    {
        static readonly Dictionary<string, List<PlanetaryCutout>> s_byBody = new Dictionary<string, List<PlanetaryCutout>>();
        static readonly List<PlanetaryCutout> s_empty = new List<PlanetaryCutout>();

        public static int Version { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { s_byBody.Clear(); Version++; }

        public static IReadOnlyList<PlanetaryCutout> Get(string bodyId)
        {
            if (string.IsNullOrEmpty(bodyId)) return s_empty;
            return s_byBody.TryGetValue(bodyId, out var list) ? list : s_empty;
        }

        public static void Add(string bodyId, PlanetaryCutout cutout)
        {
            if (string.IsNullOrEmpty(bodyId)) return;
            if (!s_byBody.TryGetValue(bodyId, out var list)) s_byBody[bodyId] = list = new List<PlanetaryCutout>();
            list.Add(cutout);
            Version++;
        }

        public static void SetAll(string bodyId, IEnumerable<PlanetaryCutout> cutouts)
        {
            if (string.IsNullOrEmpty(bodyId)) return;
            if (!s_byBody.TryGetValue(bodyId, out var list)) s_byBody[bodyId] = list = new List<PlanetaryCutout>();
            list.Clear();
            if (cutouts != null) list.AddRange(cutouts);
            Version++;
        }

        public static void Clear(string bodyId)
        {
            if (string.IsNullOrEmpty(bodyId) || !s_byBody.Remove(bodyId)) return;
            Version++;
        }

        /// <summary>True if the planet-local unit direction lies inside any cutout (plus a margin in metres).</summary>
        public static bool Contains(string bodyId, double3 unitDir, double baseRadius, double marginMeters = 0.0)
        {
            var list = Get(bodyId);
            for (int i = 0; i < list.Count; i++)
            {
                var c = list[i];
                double angle = (c.radiusMeters + marginMeters) / math.max(1.0, baseRadius);
                if (math.dot(unitDir, c.direction) >= math.cos(angle)) return true;
            }
            return false;
        }
    }
}
