using System;
using System.Collections.Generic;
using DMI.Xenoarch.Crafting;
using UnityEngine;

namespace DMI.Xenoarch.Core
{
    /// <summary>What a requirement checks (append-only: stored as numbers in gate assets).</summary>
    public enum RequirementKind { Upgrade, Fact, Item, Resource, CraftLevel, Credits, Recipe }

    /// <summary>One requirement: an upgrade level, a fact, an item count, a found resource, a crafting level, credits or a crafted recipe.</summary>
    [Serializable]
    public sealed class Requirement
    {
        public RequirementKind kind;
        [Tooltip("Upgrade id, fact key, item / material id or recipe id (unused for CraftLevel / Credits).")] public string id;
        [Tooltip("Upgrade level, item count, crafting level or credits (min 1).")] [Min(1)] public int amount = 1;
        [Tooltip("Optional player-facing text (default: generated, e.g. 'Heat Shield Module required').")] public string label;
    }

    public sealed class RequirementStatus
    {
        public Requirement requirement;
        public bool met;
        public int have, need;
        public string text;
    }

    public sealed class GateResult
    {
        public string gateId;
        public bool passed;
        /// <summary>Player-facing hint when blocked ("Heat Shield Module required"); null when passed.</summary>
        public string hint;
        public readonly List<RequirementStatus> missing = new List<RequirementStatus>();
        public static GateResult Pass(string id) => new GateResult { gateId = id, passed = true };
    }

    /// <summary>
    /// Phase 2 M4 generic requirement / gate system: evaluates <see cref="Requirement"/>s against the session (upgrades,
    /// facts, items, found resources, crafting level, credits, crafted recipes) and turns failures into hint text.
    /// Unknown gate ids pass, so code can name a gate before its data exists. Hints go through
    /// <see cref="Objectives.NotificationService.Hint"/> (toast only, no log entry, short cooldown).
    /// </summary>
    public sealed class RequirementGateService
    {
        readonly GameSession _s;
        readonly Dictionary<string, GateDefinition> _gates = new Dictionary<string, GateDefinition>();

        public RequirementGateService(GameSession session, IEnumerable<GateDefinition> gates = null)
        {
            _s = session;
            foreach (var g in gates ?? Resources.LoadAll<GateDefinition>(GateDefinition.ResourceFolder))
                if (g != null && !string.IsNullOrEmpty(g.Id)) _gates[g.Id] = g;
        }

        public IEnumerable<GateDefinition> Gates => _gates.Values;
        public GateDefinition Find(string gateId) => gateId != null && _gates.TryGetValue(gateId, out var g) ? g : null;

        public RequirementStatus Evaluate(Requirement r)
        {
            var st = new RequirementStatus { requirement = r, need = Mathf.Max(1, r != null ? r.amount : 1) };
            if (r == null || _s == null) { st.met = true; return st; }
            switch (r.kind)
            {
                case RequirementKind.Upgrade: st.have = _s.UpgradeLevel(r.id); break;
                case RequirementKind.Fact: st.have = _s.Discovery != null && _s.Discovery.Has(r.id) ? 1 : 0; st.need = 1; break;
                case RequirementKind.Item: st.have = _s.Stock != null ? _s.Stock.Count(r.id) : 0; break;
                case RequirementKind.Resource: st.have = _s.ResourceDiscovery != null && _s.ResourceDiscovery.IsFound(r.id) ? 1 : 0; st.need = 1; break;
                case RequirementKind.CraftLevel: st.have = _s.CraftProgress != null ? _s.CraftProgress.Level : 1; break;
                case RequirementKind.Credits: st.have = _s.Economy != null ? _s.Economy.Credits : 0; break;
                case RequirementKind.Recipe: st.have = _s.CraftProgress != null && _s.CraftProgress.HasCrafted(r.id) ? 1 : 0; st.need = 1; break;
            }
            st.met = st.have >= st.need;
            st.text = !string.IsNullOrEmpty(r.label) ? r.label : DefaultText(r, st.have, st.need);
            return st;
        }

        public string DefaultText(Requirement r, int have, int need)
        {
            switch (r.kind)
            {
                case RequirementKind.Upgrade:
                    var u = UpgradeCatalog.Find(r.id);
                    return (u != null ? (need > 1 ? u.LevelTitle(need) : u.title) : r.id) + " required";
                case RequirementKind.Fact: return "Requires: " + FactLabel(r.id);
                case RequirementKind.Item: return $"Needs {need} {ItemName(r.id)} (have {have})";
                case RequirementKind.Resource: return "Find " + ItemName(r.id);
                case RequirementKind.CraftLevel: return $"Requires crafting level {need}";
                case RequirementKind.Credits: return $"Needs {need} credits (have {have})";
                case RequirementKind.Recipe: return $"Craft {RecipeTitle(r.id)} first";
            }
            return r.id;
        }

        /// <summary>Checks a gate. Unknown ids pass.</summary>
        public GateResult Check(string gateId)
        {
            var g = Find(gateId);
            if (g == null || g.requirements == null || g.requirements.Count == 0) return GateResult.Pass(gateId);
            var res = new GateResult { gateId = gateId };
            int met = 0;
            foreach (var r in g.requirements)
            {
                var st = Evaluate(r);
                if (st.met) met++; else res.missing.Add(st);
            }
            res.passed = g.anyOf ? met > 0 : res.missing.Count == 0;
            if (res.passed) { res.missing.Clear(); return res; }
            res.hint = !string.IsNullOrEmpty(g.hint) ? g.hint : Join(res.missing);
            return res;
        }

        /// <summary>The same gate result for a crafting recipe (tree node), built from its requirement rows.</summary>
        public GateResult CheckRecipe(CraftRecipe recipe)
        {
            var c = _s?.Crafting;
            if (recipe == null || c == null) return GateResult.Pass(recipe?.Id);
            var res = new GateResult { gateId = "recipe:" + recipe.Id };
            foreach (var q in c.Requirements(recipe))
                if (!q.met) res.missing.Add(new RequirementStatus { met = false, have = q.have, need = q.need, text = q.text });
            res.passed = res.missing.Count == 0;
            if (!res.passed) res.hint = c.Revealed(recipe) ? Join(res.missing) : CraftingTree.UnlockHint(c, recipe);
            return res;
        }

        /// <summary>Checks a gate and, when blocked and <paramref name="showHint"/>, pops the hint. True = passed.</summary>
        public bool TryPass(string gateId, out string hint, bool showHint = true)
        {
            var r = Check(gateId);
            hint = r.hint;
            if (!r.passed && showHint) ShowHint(r);
            return r.passed;
        }

        public void ShowHint(GateResult r)
        {
            if (r == null || r.passed || string.IsNullOrEmpty(r.hint)) return;
            _s?.Notifications?.Hint(r.gateId, r.hint);
        }

        static string Join(List<RequirementStatus> missing)
        {
            var parts = new List<string>();
            foreach (var m in missing) if (!string.IsNullOrEmpty(m.text)) parts.Add(m.text);
            return string.Join(" · ", parts);
        }

        string ItemName(string id) => _s != null && _s.Items != null && _s.Items.TryGetItem(id, out var d) && d != null ? d.DisplayNameOrId : id;
        string RecipeTitle(string id) { var r = _s?.Crafting?.Find(id); return r != null ? r.Title : id; }

        /// <summary>Readable text for a fact key ("tech.navdrive" -> "Navigation drive installed").</summary>
        public static string FactLabel(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            if (key == Galaxy.ProceduralGalaxy.NavDriveFact) return "Navigation drive installed";
            int c = key.IndexOf(':');
            if (c > 0)
            {
                string kind = key.Substring(0, c), arg = key.Substring(c + 1);
                int dot = arg.LastIndexOf('.'); string tail = (dot >= 0 ? arg.Substring(dot + 1) : arg).Replace('_', ' ');
                switch (kind)
                {
                    case "tech.installed": return "Install " + tail;
                    case "civ.identified": return "Identify the " + tail + " civilization";
                    case "puzzle.solved": return "Solve " + tail;
                    case "body.visited": return "Visit " + tail;
                    case "blueprint.sonic": return "Find the " + tail + " blueprint";
                }
            }
            return key;
        }
    }
}
