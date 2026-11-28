using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.Materials
{
    /// <summary>
    /// Phase 2 M3: the material table of a generated planet, decided before anything else reads it and drawn only from
    /// the independent <c>ProceduralGalaxy.Stream(bodyId, "materials", galaxySeed)</c> stream, so it never shifts the
    /// generator, the frozen v1 sites or any other stream. Strata are the planet type's StrataProfile unchanged (dig
    /// yields stay exactly as before); the table adds the planet's surface node materials, counts and node fields.
    /// </summary>
    public sealed class GeneratedMaterialTable
    {
        public const string StreamName = "materials";
        public const string FieldStreamName = "materials.fields";

        public sealed class NodeLine { public string itemId; public int count; }
        public sealed class Field { public string id; public Vector2 centre; public float radius; public float richness; public readonly List<string> itemIds = new List<string>(); }

        public string bodyId;
        public ProceduralPlanetType type;
        public StrataProfile strata;
        public readonly List<NodeLine> nodes = new List<NodeLine>();
        public readonly List<Field> fields = new List<Field>();

        /// <summary>Candidate surface materials per planet type: (item id, always present?). Order is part of the
        /// stream contract: append only, never reorder.</summary>
        static readonly Dictionary<ProceduralPlanetType, (string id, bool core)[]> Candidates = new Dictionary<ProceduralPlanetType, (string, bool)[]>
        {
            { ProceduralPlanetType.Rocky,    new[] { ("material.regolith", true), ("material.iron_ore", false), ("material.mineral_salts", false), ("material.water_ice", false) } },
            { ProceduralPlanetType.Desert,   new[] { ("material.regolith", true), ("material.mineral_salts", true), ("material.iron_ore", false), ("material.methane_frost", false) } },
            { ProceduralPlanetType.Ice,      new[] { ("material.water_ice", true), ("material.methane_frost", true), ("material.regolith", false), ("material.helium3", false) } },
            { ProceduralPlanetType.Barren,   new[] { ("material.regolith", true), ("material.iron_ore", false), ("material.helium3", false), ("material.water_ice", false) } },
            { ProceduralPlanetType.Volcanic, new[] { ("material.regolith", true), ("material.mineral_salts", true), ("material.iron_ore", false) } },
        };

        static readonly Dictionary<string, GeneratedMaterialTable> _cache = new Dictionary<string, GeneratedMaterialTable>();
        static object _owner;
        public static void ClearCache() { _cache.Clear(); _owner = null; }

        public static GeneratedMaterialTable For(Core.XenoarchConfig cfg, string bodyId, int galaxySeed)
        {
            if (cfg == null || string.IsNullOrEmpty(bodyId)) return null;
            if (!ReferenceEquals(_owner, cfg)) { _cache.Clear(); _owner = cfg; }
            string key = bodyId + "|" + galaxySeed;
            if (_cache.TryGetValue(key, out var t)) return t;
            t = Build(cfg, bodyId, galaxySeed);
            _cache[key] = t;
            return t;
        }

        /// <summary>Uncached build. Null when the body is not a generated planet with a surface.</summary>
        public static GeneratedMaterialTable Build(Core.XenoarchConfig cfg, string bodyId, int galaxySeed)
        {
            var rec = ProceduralGalaxy.Recipe(bodyId);
            if (rec == null || rec.type == ProceduralPlanetType.GasGiant) return null;
            var t = new GeneratedMaterialTable { bodyId = bodyId, type = rec.type, strata = StrataProfile.For(cfg.strata, bodyId) };
            float mult = Mathf.Max(0f, cfg.resourceNodeMultiplier);

            // Node lines: exactly two draws per candidate whether or not it is used, so the table is stable.
            var rng = ProceduralGalaxy.Stream(bodyId, StreamName, galaxySeed);
            if (Candidates.TryGetValue(rec.type, out var cands))
                foreach (var (id, core) in cands)
                {
                    double present = rng.NextDouble(), scale = rng.NextDouble();
                    if (!core && present >= 0.55) continue;
                    if (cfg.itemRegistry == null || !cfg.itemRegistry.TryGetItem(id, out var d) || !(d is MaterialDefinition m) || m.refined) continue;
                    int baseCount = Mathf.Max(1, m.nodesPerScene);
                    int count = Mathf.Max(1, Mathf.RoundToInt(baseCount * (0.5f + (float)scale) * mult));
                    t.nodes.Add(new NodeLine { itemId = id, count = count });
                }

            // Node fields: 2-4 areas on the map, clear of the base pad and dig-site pads (separate stream).
            if (t.nodes.Count > 0)
            {
                var fr = ProceduralGalaxy.Stream(bodyId, FieldStreamName, galaxySeed);
                float half = ProceduralGalaxy.TerrainSize * 0.5f;
                var area = new Rect(-half * 0.8f, -half * 0.8f, half * 1.6f, half * 1.6f);
                int nFields = 2 + fr.Next(3);
                for (int i = 0; i < nFields; i++)
                {
                    float radius = 45f + (float)fr.NextDouble() * 45f;
                    Vector2 c = Vector2.zero; bool ok = false;
                    for (int tries = 0; tries < 16; tries++)
                    {
                        c = new Vector2(Mathf.Lerp(area.xMin + radius, area.xMax - radius, (float)fr.NextDouble()), Mathf.Lerp(area.yMin + radius, area.yMax - radius, (float)fr.NextDouble()));
                        ok = true;
                        foreach (var p in rec.pads) if (Vector2.Distance(c, new Vector2(p.x, p.y)) < radius * 0.5f + p.z + 10f) { ok = false; break; }
                        if (ok) foreach (var f in t.fields) if (Vector2.Distance(c, f.centre) < radius + f.radius) { ok = false; break; }
                        if (ok) break;
                    }
                    var field = new Field { id = $"res.{bodyId}.field.{i}", centre = c, radius = radius, richness = Mathf.Round((0.35f + (float)fr.NextDouble() * 0.6f) * 100f) / 100f };
                    // Every node material gets at least one field: round-robin, plus a second material on some fields.
                    field.itemIds.Add(t.nodes[i % t.nodes.Count].itemId);
                    var extra = t.nodes[fr.Next(t.nodes.Count)].itemId;
                    if (!field.itemIds.Contains(extra)) field.itemIds.Add(extra);
                    if (!ok) field.richness = Mathf.Min(field.richness, 0.35f);
                    t.fields.Add(field);
                }
                // Materials not yet in any field (more materials than fields) join the first field.
                foreach (var n in t.nodes)
                {
                    bool inAny = false;
                    foreach (var f in t.fields) if (f.itemIds.Contains(n.itemId)) { inAny = true; break; }
                    if (!inAny) t.fields[0].itemIds.Add(n.itemId);
                }
            }
            return t;
        }

        public int NodeCount(string itemId) { foreach (var n in nodes) if (n.itemId == itemId) return n.count; return 0; }

        /// <summary>Fields holding a material, in table order.</summary>
        public List<Field> FieldsFor(string itemId)
        {
            var l = new List<Field>();
            foreach (var f in fields) if (f.itemIds.Contains(itemId)) l.Add(f);
            return l;
        }
    }
}
