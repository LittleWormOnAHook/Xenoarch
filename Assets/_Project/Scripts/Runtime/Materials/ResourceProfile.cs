using System;
using System.Collections.Generic;
using System.Text;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Items;
using UnityEngine;

namespace DMI.Xenoarch.Materials
{
    /// <summary>Where a body's material comes from: harvestable surface nodes, excavation strata, or both.</summary>
    [Flags] public enum ResourceSource { None = 0, SurfaceNodes = 1, Strata = 2 }

    /// <summary>Kind of a resource region (what the area means on the ground).</summary>
    public enum ResourceRegionKind { NodeField = 0, DigSiteStrata = 1 }

    /// <summary>Qualitative abundance band shown by surveys (from <see cref="ResourceEntry.abundance"/>).</summary>
    public enum AbundanceBand { None = 0, Trace = 1, Low = 2, Moderate = 3, High = 4 }

    /// <summary>One material on one body: how much of it there is and how it is obtained.</summary>
    public sealed class ResourceEntry
    {
        public string itemId;
        /// <summary>0..1 on an absolute scale shared by every body (so bodies can be compared).</summary>
        public float abundance;
        public ResourceSource source;
        /// <summary>Surface nodes per landing (same count MaterialsDirector spawns, before per-site extras).</summary>
        public int nodeCount;
        /// <summary>Shallowest / deepest strata band holding it (m below the surface; 0 when strata-free).</summary>
        public float minDepth, maxDepth;
        /// <summary>Expected units per cubic metre dug across its bands (chance / volumePerUnit, summed).</summary>
        public float strataRate;
        public AbundanceBand Band => ResourceProfiles.BandOf(abundance);
    }

    /// <summary>A map area where a body's materials concentrate (world x/z, metres).</summary>
    public sealed class ResourceRegion
    {
        public string id;
        public ResourceRegionKind kind;
        public Vector2 centre;
        public float radius;
        /// <summary>0..1 relative richness of this area.</summary>
        public float richness;
        public readonly List<string> itemIds = new List<string>();
        /// <summary>Dig site the strata region belongs to (DigSiteStrata only).</summary>
        public string siteId;
    }

    /// <summary>
    /// Phase 2 M3: a body's resource profile, derived only from the same data the game already uses: MaterialDefinition
    /// node lists (as MaterialsDirector spawns them), StrataProfile bands (as StrataYield digs them) and, for generated
    /// planets, the <see cref="GeneratedMaterialTable"/> (independent <c>materials</c> stream). Nothing is stored in the
    /// save; the same inputs always give the same profile (<see cref="Signature"/>).
    /// </summary>
    public sealed class ResourceProfile
    {
        public string bodyId;
        public bool generated;
        public readonly List<ResourceEntry> entries = new List<ResourceEntry>();
        public readonly List<ResourceRegion> regions = new List<ResourceRegion>();

        public ResourceEntry Entry(string itemId) { foreach (var e in entries) if (e.itemId == itemId) return e; return null; }
        public bool Has(string itemId) => Entry(itemId) != null;

        /// <summary>Stable text of the whole profile (determinism checks and the galaxy-style snapshot).</summary>
        public string Signature()
        {
            var sb = new StringBuilder();
            sb.Append(bodyId).Append(generated ? " gen" : " authored").Append('\n');
            foreach (var e in entries)
                sb.Append("  ").Append(e.itemId).Append(" a=").Append(e.abundance.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture))
                  .Append(" src=").Append((int)e.source).Append(" nodes=").Append(e.nodeCount)
                  .Append(" depth=").Append(e.minDepth.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)).Append('-')
                  .Append(e.maxDepth.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
            foreach (var r in regions)
                sb.Append("  region ").Append(r.id).Append(' ').Append((int)r.kind).Append(" (")
                  .Append(r.centre.x.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)).Append(", ")
                  .Append(r.centre.y.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)).Append(") r=")
                  .Append(r.radius.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)).Append(" rich=")
                  .Append(r.richness.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(" [")
                  .Append(string.Join(",", r.itemIds)).Append("]\n");
            return sb.ToString();
        }
    }

    /// <summary>Builds (and caches) <see cref="ResourceProfile"/>s. Pure: no RNG other than named streams, no scene access.</summary>
    public static class ResourceProfiles
    {
        /// <summary>Bump when the abundance formula changes (survey records remember the version they were made with).</summary>
        public const int FormulaVersion = 1;
        /// <summary>Landing-zone ring the node placer favours (MaterialsDirector.ZoneRingMax).</summary>
        public const float ZoneFieldRadius = 120f;

        static readonly Dictionary<string, ResourceProfile> _cache = new Dictionary<string, ResourceProfile>();
        static object _cacheOwner;

        public static void ClearCache() { _cache.Clear(); _cacheOwner = null; }

        public static AbundanceBand BandOf(float a) =>
            a <= 0f ? AbundanceBand.None : a < 0.15f ? AbundanceBand.Trace : a < 0.35f ? AbundanceBand.Low : a < 0.6f ? AbundanceBand.Moderate : AbundanceBand.High;

        public static string BandText(AbundanceBand b) => b switch
        {
            AbundanceBand.Trace => "trace", AbundanceBand.Low => "low", AbundanceBand.Moderate => "moderate", AbundanceBand.High => "high", _ => "none",
        };

        /// <summary>Cached profile for a body (cache is reset when the config changes).</summary>
        public static ResourceProfile For(Core.XenoarchConfig cfg, CelestialBodyDefinition body, IEnumerable<ArchaeologicalSiteDefinition> sitesOnBody)
        {
            if (cfg == null || body == null) return null;
            if (!ReferenceEquals(_cacheOwner, cfg)) { _cache.Clear(); _cacheOwner = cfg; }
            if (_cache.TryGetValue(body.Id, out var p)) return p;
            p = Build(cfg, body, sitesOnBody);
            _cache[body.Id] = p;
            return p;
        }

        /// <summary>Uncached build (determinism checks call this twice and compare signatures).</summary>
        public static ResourceProfile Build(Core.XenoarchConfig cfg, CelestialBodyDefinition body, IEnumerable<ArchaeologicalSiteDefinition> sitesOnBody)
        {
            var prof = new ResourceProfile { bodyId = body != null ? body.Id : "" };
            if (cfg == null || body == null || cfg.itemRegistry == null) return prof;
            if (body.kind == CelestialKind.Star || body.kind == CelestialKind.Station || !body.HasLanding) return prof; // no ground to survey
            var sites = new List<ArchaeologicalSiteDefinition>();
            if (sitesOnBody != null) foreach (var s in sitesOnBody) if (s != null) sites.Add(s);
            sites.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));

            int galaxySeed = cfg.galaxy != null ? cfg.galaxy.seed : 0;
            var table = ProceduralGalaxy.IsGenerated(body.Id) ? GeneratedMaterialTable.For(cfg, body.Id, galaxySeed) : null;
            prof.generated = table != null;
            var strata = table != null ? table.strata : StrataProfile.For(cfg.strata, body.Id);

            // Surface nodes: exactly the materials and counts MaterialsDirector spawns for this body.
            var nodeCounts = new List<(MaterialDefinition m, int count)>();
            float mult = Mathf.Max(0f, cfg.resourceNodeMultiplier);
            if (table != null)
            {
                foreach (var n in table.nodes)
                    if (cfg.itemRegistry.TryGetItem(n.itemId, out var d) && d is MaterialDefinition m && !m.refined) nodeCounts.Add((m, n.count));
            }
            else
            {
                foreach (var item in cfg.itemRegistry.Entries)
                    if (item is MaterialDefinition m && !m.refined && m.bodies != null && m.bodies.Contains(body.Id))
                        nodeCounts.Add((m, Mathf.RoundToInt(m.nodesPerScene * mult)));
            }
            int perSite = Mathf.Max(0, cfg.resourceNodesPerSite);

            var byId = new Dictionary<string, (float nodeScore, float strataScore, ResourceEntry e)>();
            ResourceEntry Get(string id, out float ns, out float ss)
            {
                if (!byId.TryGetValue(id, out var t)) { t = (0f, 0f, new ResourceEntry { itemId = id }); byId[id] = t; prof.entries.Add(t.e); }
                ns = t.nodeScore; ss = t.strataScore; return t.e;
            }
            foreach (var (m, count) in nodeCounts)
            {
                if (count <= 0) continue;
                var e = Get(m.Id, out var ns, out var ss);
                float avgUnits = (m.unitsPerNode.x + Mathf.Max(m.unitsPerNode.x, m.unitsPerNode.y)) * 0.5f;
                float siteExtra = nodeCounts.Count > 0 ? perSite * sites.Count / (float)nodeCounts.Count : 0f;
                e.nodeCount += count;
                e.source |= ResourceSource.SurfaceNodes;
                ns += (count + siteExtra) * avgUnits / 10f;
                byId[m.Id] = (ns, ss, e);
            }
            if (strata != null && strata.bands != null)
                foreach (var b in strata.bands)
                {
                    if (b == null || string.IsNullOrEmpty(b.itemId)) continue;
                    var e = Get(b.itemId, out var ns, out var ss);
                    float rate = b.chance / Mathf.Max(0.001f, b.volumePerUnit);
                    float thick = Mathf.Clamp(b.maxDepth - b.minDepth, 0f, 4f);
                    ss += rate * Mathf.Clamp(thick / 2f, 0.25f, 1f) / (1f + 0.5f * b.minDepth);
                    if ((e.source & ResourceSource.Strata) == 0) { e.minDepth = b.minDepth; e.maxDepth = b.maxDepth; }
                    else { e.minDepth = Mathf.Min(e.minDepth, b.minDepth); e.maxDepth = Mathf.Max(e.maxDepth, b.maxDepth); }
                    e.source |= ResourceSource.Strata;
                    e.strataRate += rate;
                    byId[b.itemId] = (ns, ss, e);
                }
            foreach (var e in prof.entries)
            {
                var t = byId[e.itemId];
                float raw = t.nodeScore + t.strataScore;
                e.abundance = Mathf.Round((1f - Mathf.Exp(-raw / 3.5f)) * 1000f) / 1000f;
            }
            prof.entries.Sort((a, b) => b.abundance != a.abundance ? b.abundance.CompareTo(a.abundance) : string.CompareOrdinal(a.itemId, b.itemId));

            BuildRegions(prof, body, sites, strata, table, nodeCounts);
            return prof;
        }

        static void BuildRegions(ResourceProfile prof, CelestialBodyDefinition body, List<ArchaeologicalSiteDefinition> sites, StrataProfile strata,
                                 GeneratedMaterialTable table, List<(MaterialDefinition m, int count)> nodeCounts)
        {
            // Strata: digging yields the body's bands at every dig site, so each site is a strata region.
            var strataIds = new List<string>();
            if (strata != null && strata.bands != null)
                foreach (var b in strata.bands) if (b != null && !string.IsNullOrEmpty(b.itemId) && !strataIds.Contains(b.itemId)) strataIds.Add(b.itemId);
            if (strataIds.Count > 0)
                foreach (var s in sites)
                {
                    var r = new ResourceRegion
                    {
                        id = $"res.{body.Id}.site.{s.Id}", kind = ResourceRegionKind.DigSiteStrata, siteId = s.Id,
                        centre = new Vector2(s.position.x, s.position.z), radius = s.radius * 1.42f + 6f,
                        richness = Mathf.Clamp01(0.4f + 0.12f * s.difficulty),
                    };
                    r.itemIds.AddRange(strataIds);
                    prof.regions.Add(r);
                }

            var nodeIds = new List<string>();
            foreach (var (m, count) in nodeCounts) if (count > 0 && !nodeIds.Contains(m.Id)) nodeIds.Add(m.Id);
            if (nodeIds.Count == 0) return;

            if (table != null)
            {
                // Generated planets: the table's node fields are where MaterialsDirector puts that planet's nodes.
                foreach (var f in table.fields)
                {
                    var r = new ResourceRegion { id = f.id, kind = ResourceRegionKind.NodeField, centre = f.centre, radius = f.radius, richness = f.richness };
                    r.itemIds.AddRange(f.itemIds);
                    prof.regions.Add(r);
                }
                return;
            }

            // Authored bodies (Moon, Mars): the node placer favours rings round the landing zones; the rest spreads over
            // the map. Regions describe that layout; placement itself is unchanged.
            if (body.hasBaseLanding)
            {
                var r = new ResourceRegion { id = $"res.{body.Id}.zone.base", kind = ResourceRegionKind.NodeField, centre = new Vector2(body.baseLanding.x, body.baseLanding.z), radius = ZoneFieldRadius, richness = 0.6f };
                r.itemIds.AddRange(nodeIds); prof.regions.Add(r);
            }
            foreach (var s in sites)
            {
                if (!s.hasLandingHint) continue;
                var r = new ResourceRegion { id = $"res.{body.Id}.zone.{s.Id}", kind = ResourceRegionKind.NodeField, centre = new Vector2(s.landingHint.x, s.landingHint.z), radius = ZoneFieldRadius, richness = 0.45f };
                r.itemIds.AddRange(nodeIds); prof.regions.Add(r);
            }
        }
    }
}
