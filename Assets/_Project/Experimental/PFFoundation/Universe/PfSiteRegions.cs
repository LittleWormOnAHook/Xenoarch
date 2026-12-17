// P4A-06 (Phase 4 Milestone 4A planetary scale, 2026-12-16, A:\Xenoarch_PF only): regional designated-site distribution for SCALED
// adapter visits only. PffSiteManager.Generate calls TryGenerate first (one line, P4A-06); it returns null for every other case, so
// direct-open PF scenes keep the Phase 3 generator, registries and saves unchanged. Deterministic from the Xenoarch body id:
// region centres on land (above sea level by the authoritative SGT height), spread by a minimum angular separation; 4-8 land
// sites per region inside a cluster of clamp(8% R, 18 km, 40 km). Sites in a region are spaced by more than PffSiteManager.prepareKm
// (+1 km) so arriving at one site prepares one voxel patch, not the whole cluster (first validation run: 5 patches at once on the
// Moon, prepare->active 4 s instead of 0.65 s). Ids keep the "<bodyId>-S001" form.
// Deferred (not 4A): biome weighting, scanners, beacons, missions.
// Revert: delete this file and remove the P4A-06 line in PffSiteManager.Generate.
using System;
using System.Collections.Generic;
using System.Globalization;
using SpaceGraphicsToolkit.Landscape;
using Unity.Mathematics;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public static class PfSiteRegions
    {
        public static string LastSummary;
        public static double LastClusterRadiusM;

        public static List<PffSiteDef> TryGenerate(string body, SgtSphereLandscape land, string sceneName)
        {
            var a = PfUniverseAdapter.Active;
            if (a == null || a.Scale == null || a.Preset == null || land == null || a.Preset.TestSceneName != sceneName || body != a.SiteBodyKey) return null;
            return Generate(a.BodyId, a.Scale, land);
        }

        public static double ClusterRadiusM(double radiusM) => Math.Min(40000.0, Math.Max(18000.0, 0.08 * radiusM));
        public static double MinSpacingM => (PffSiteManager.I != null ? PffSiteManager.I.prepareKm : 8f) * 1000.0 + 1000.0;

        public static List<PffSiteDef> Generate(string bodyId, PfBodyScale s, SgtSphereLandscape land)
        {
            var t = PfBodyScales.Table;
            double R = land.Radius, cr = ClusterRadiusM(R), minSpacing = MinSpacingM;
            int n = Math.Max(1, s.Regions), lo = Math.Max(1, t.minSitesPerRegion), hi = Math.Max(lo, t.maxSitesPerRegion);
            uint h = 2166136261; foreach (var ch in bodyId + "|regions") h = unchecked((h ^ ch) * 16777619);
            var rnd = new Unity.Mathematics.Random(h | 1);

            var centres = new List<double3>();
            double minSep = 0.6 * Math.Sqrt(4.0 * Math.PI / n);
            int tries = 0;
            while (centres.Count < n && tries < 20000)
            {
                tries++;
                if (tries % 2000 == 0) minSep *= 0.8; // not enough land at this separation: relax
                var d = math.normalize(new double3(rnd.NextDouble(-1, 1), rnd.NextDouble(-0.8, 0.8), rnd.NextDouble(-1, 1)));
                if (!IsLand(land, d)) continue;
                bool ok = true; foreach (var c in centres) if (Ang(c, d) < minSep) { ok = false; break; }
                if (ok) centres.Add(d);
            }

            var l = new List<PffSiteDef>();
            var counts = new List<int>();
            foreach (var c in centres)
            {
                int want = rnd.NextInt(lo, hi + 1);
                var t1 = PffNav.Tangent(c, new double3(0, 1, 0)); var t2 = math.normalize(math.cross(c, t1));
                var mine = new List<double3>();
                for (int k = 0; mine.Count < want && k < 1500; k++)
                {
                    double rr = k == 0 ? 0.0 : cr * math.sqrt(rnd.NextDouble()), ang = rnd.NextDouble(0.0, 2.0 * math.PI);
                    var d = math.normalize(c * R + (t1 * math.cos(ang) + t2 * math.sin(ang)) * rr);
                    if (!IsLand(land, d)) continue;
                    bool ok = true; foreach (var q in mine) if (Ang(q, d) * R < minSpacing) { ok = false; break; }
                    if (!ok) continue;
                    mine.Add(d);
                    l.Add(new PffSiteDef { id = bodyId + "-S" + (l.Count + 1).ToString("000"), x = d.x, y = d.y, z = d.z, seed = rnd.NextUInt() });
                }
                counts.Add(mine.Count);
            }
            LastClusterRadiusM = cr;
            LastSummary = string.Format(CultureInfo.InvariantCulture, "{0}: {1}/{2} regions, sites per region [{3}], total {4}, cluster radius {5:0} m, site spacing >= {8:0} m, centre tries {6}, final separation {7:0.000} rad",
                bodyId, centres.Count, n, string.Join(",", counts), l.Count, cr, tries, minSep, minSpacing);
            PffSiteManager.Ev("P4A regions " + LastSummary);
            return l;
        }

        static bool IsLand(SgtSphereLandscape land, double3 d) => math.length(land.GetLocalPoint(d * land.Radius)) >= land.Radius;
        static double Ang(double3 a, double3 b) => math.acos(math.clamp(math.dot(a, b), -1.0, 1.0));
    }
}
