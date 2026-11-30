using System;
using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Single source of truth for system-map and world-space orbital phase and heliocentric radius.
    /// Heliocentric bodies share a golden-angle phase spread and a radius remapped by
    /// <see cref="SpaceFlightSettings.HudSettings.starMapOrbitSpacing"/> (TradeHub Sol stays at 1.3 AU,
    /// between Earth and Mars). Moons keep their physical world distances and share the same child angles
    /// the map uses. FTL / sublight targets, drop spheres, docking and the in-space overlay all read
    /// <see cref="SpaceSystemBuilder"/> positions, which this layout feeds.
    /// </summary>
    public static class SpaceOrbitLayout
    {
        public const float GoldenDeg = 137.508f;

        public struct Helio
        {
            public string id;
            public float orbitAU;
            public int rank;
            public float visualNorm;
            public float angleRad;
            public double worldRadius;
        }

        public static float Spacing(SpaceFlightSettings s) =>
            Mathf.Clamp(s != null ? s.hud.starMapOrbitSpacing : 3.5f, 0.25f, 8f);

        public static float LogNorm(float au, float maxAU) =>
            au <= 0f || maxAU <= 0f ? 0f : Mathf.Log(1f + au * 4f) / Mathf.Log(1f + maxAU * 4f);

        public static void SplitBodies(StarSystemDefinition sys,
            List<CelestialBodyDefinition> helio, List<CelestialBodyDefinition> children,
            out float maxAU, out int ringCount, out bool hasStar)
        {
            helio.Clear();
            children.Clear();
            maxAU = 0.1f;
            hasStar = false;
            if (sys == null) { ringCount = 0; return; }
            foreach (var b in sys.AllBodies)
            {
                if (b == null) continue;
                if (b.kind == CelestialKind.Star) hasStar = true;
                if (string.IsNullOrEmpty(b.parentId))
                {
                    helio.Add(b);
                    maxAU = Mathf.Max(maxAU, b.orbitAU);
                }
                else children.Add(b);
            }
            helio.Sort((a, c) => a.orbitAU.CompareTo(c.orbitAU));
            ringCount = 0;
            for (int i = 0; i < helio.Count; i++) if (helio[i].orbitAU > 0f) ringCount++;
        }

        public static int SeedOf(CelestialBodyDefinition b) =>
            b == null ? 0 : (b.seed != 0 ? b.seed : SpaceFlightMath.StableHash(b.Id));

        /// <summary>Map / world unit-disk radius and phase for every heliocentric body, in orbitAU order.</summary>
        public static void ComputeHelio(IList<CelestialBodyDefinition> helioSorted, float maxAU, int ringCount,
            float spacing, double metersPerAU, IList<Helio> dest)
        {
            dest.Clear();
            if (helioSorted == null) return;
            float t = Mathf.InverseLerp(1f, 8f, spacing);
            int ring = 0;
            for (int i = 0; i < helioSorted.Count; i++)
            {
                var b = helioSorted[i];
                if (b == null) continue;
                float logR = LogNorm(b.orbitAU, maxAU);
                float evenR = b.orbitAU <= 0f || ringCount <= 0 ? 0f : (ring + 1) / (ringCount + 0.15f);
                float r = Mathf.Lerp(logR, evenR, t);
                if (b.orbitAU > 0f) ring++;
                int rank = Mathf.Max(0, ring - 1);
                float ang = (rank * GoldenDeg + (Mathf.Abs(SeedOf(b)) % 47)) * Mathf.Deg2Rad;
                dest.Add(new Helio
                {
                    id = b.Id,
                    orbitAU = b.orbitAU,
                    rank = rank,
                    visualNorm = r,
                    angleRad = ang,
                    worldRadius = (double)r * (double)maxAU * metersPerAU
                });
            }
        }

        public static bool TryGet(IList<Helio> helio, string id, out Helio h)
        {
            if (helio != null && !string.IsNullOrEmpty(id))
            {
                for (int i = 0; i < helio.Count; i++)
                    if (helio[i].id == id) { h = helio[i]; return true; }
            }
            h = default;
            return false;
        }

        public static int ChildIndex(IList<CelestialBodyDefinition> children, CelestialBodyDefinition b)
        {
            if (children == null || b == null) return 0;
            int idx = 0;
            for (int i = 0; i < children.Count; i++)
            {
                var s = children[i];
                if (s == b) return idx;
                if (s != null && s.parentId == b.parentId) idx++;
            }
            return idx;
        }

        public static float ChildAngleRad(int siblingIndex) => siblingIndex * 2.1f + 0.6f;
        public static float ChildMapRadius(int siblingIndex) => 0.045f + siblingIndex * 0.016f;

        public static double MoonWorldRadius(CelestialBodyDefinition b, CelestialBodyDefinition parent,
            SpaceFlightSettings.ScaleSettings sc, double parentRadius, double bodyRadius)
        {
            double au = b != null ? b.orbitAU : 0.0;
            double r = au * sc.metersPerAU * sc.moonOrbitScale;
            return System.Math.Max(r, parentRadius * sc.moonMinOrbitParentRadii + bodyRadius);
        }

        /// <summary>Project a world-space heliocentric position onto the system map (same units as visualNorm).
        /// No second radius remap — world already uses the shared layout radii.</summary>
        public static Vector3 WorldToMap(SpaceVector3d world, float maxAU, float metersPerAU)
        {
            double scale = System.Math.Max(1.0, (double)maxAU * (double)metersPerAU);
            return new Vector3((float)(world.x / scale), 0f, (float)(world.z / scale));
        }
    }
}
