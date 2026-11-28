using System.Collections.Generic;

namespace DMI.Xenoarch.Crafting
{
    /// <summary>Node state in the crafting tree (Phase 2 M4).</summary>
    public enum CraftNodeState
    {
        /// <summary>Discovery not met: the node shows as "?" with a hint ("Find 2 more resources").</summary>
        Hidden,
        /// <summary>Revealed but gated by crafting level, a parent node or a fact.</summary>
        Locked,
        /// <summary>Unlocked; missing materials, credits or the workshop.</summary>
        NeedsMaterials,
        /// <summary>Craftable now.</summary>
        Ready,
        /// <summary>Upgrade installed (item recipes never reach Done: they stay repeatable).</summary>
        Done,
    }

    public sealed class CraftNode
    {
        public CraftRecipe recipe;
        public CraftBranch branch;
        /// <summary>Column in the tree: 0 for roots, 1 + deepest parent otherwise.</summary>
        public int depth;
        public CraftNodeState state;
        /// <summary>"?" while hidden, else the recipe title.</summary>
        public string title;
        /// <summary>What unlocks / blocks the node (null when Ready or Done).</summary>
        public string hint;
        public bool crafted, pinned;
        public readonly List<string> parents = new List<string>();
        public readonly List<CraftRequirement> requirements = new List<CraftRequirement>();
    }

    /// <summary>
    /// Phase 2 M4: the crafting tree as data for the (later) tree UI and the M4 check. Branches come from the upgrade
    /// catalog (upgrades) or the recipe category (items); edges are prerequisites plus the previous upgrade level.
    /// Built fresh on request; nothing here is saved.
    /// </summary>
    public static class CraftingTree
    {
        public static CraftBranch BranchOf(CraftRecipe r)
        {
            if (r == null) return CraftBranch.Components;
            if (r.IsUpgrade) { var u = UpgradeCatalog.Find(r.upgradeId); if (u != null) return u.branch; }
            return r.category switch
            {
                CraftCategory.Components => CraftBranch.Components,
                CraftCategory.Consumables => CraftBranch.Components,
                CraftCategory.Tools => CraftBranch.DigTools,
                _ => CraftBranch.Equipment,
            };
        }

        public static List<CraftNode> Build(CraftingService c, CraftingProgress progress = null)
        {
            var nodes = new List<CraftNode>();
            if (c == null) return nodes;
            var depth = new Dictionary<string, int>();
            foreach (var r in c.Recipes) if (r != null) nodes.Add(Node(c, progress, r, depth));
            return nodes;
        }

        public static CraftNode Node(CraftingService c, CraftingProgress progress, CraftRecipe r, Dictionary<string, int> depthCache = null)
        {
            var n = new CraftNode { recipe = r, branch = BranchOf(r), depth = Depth(c, r, depthCache ?? new Dictionary<string, int>(), 0) };
            foreach (var p in c.Parents(r)) n.parents.Add(p.Id);
            n.requirements.AddRange(c.Requirements(r));
            n.crafted = progress != null ? progress.HasCrafted(r.Id) : false;
            n.pinned = progress != null && progress.IsPinned(r.Id);
            bool revealed = c.Revealed(r);
            n.title = revealed ? r.Title : "?";
            if (!revealed) { n.state = CraftNodeState.Hidden; n.hint = UnlockHint(c, r); return n; }
            if (r.IsUpgrade && c.UpgradeLevel(r.upgradeId) >= r.upgradeLevel) { n.state = CraftNodeState.Done; return n; }
            var why = c.Busy ? MissingIgnoringBusy(c, r) : c.MissingReason(r);
            if (why == null) { n.state = CraftNodeState.Ready; return n; }
            n.hint = why;
            n.state = IsLockReason(c, r) ? CraftNodeState.Locked : CraftNodeState.NeedsMaterials;
            return n;
        }

        /// <summary>Hint for a hidden node: resources to find, plus the crafting level when it is also needed.</summary>
        public static string UnlockHint(CraftingService c, CraftRecipe r)
        {
            if (!c.Known(r)) return "Discover the blueprint";
            int left = r.DiscoverNeeded - c.DiscoverFound(r);
            string h = left > 0 ? $"Find {left} more resource{(left == 1 ? "" : "s")}" : null;
            if (r.craftLevel > 1 && c.CraftLevel() < r.craftLevel) h = (h != null ? h + " · " : "") + $"crafting level {r.craftLevel}";
            return h ?? "Undiscovered";
        }

        static bool IsLockReason(CraftingService c, CraftRecipe r)
        {
            if (r.craftLevel > 1 && c.CraftLevel() < r.craftLevel) return true;
            foreach (var p in c.Parents(r)) if (!c.ParentDone(p)) return true;
            if (r.requiredFacts != null) foreach (var f in r.requiredFacts) if (!string.IsNullOrEmpty(f) && !c.HasFact(f)) return true;
            return false;
        }

        static string MissingIgnoringBusy(CraftingService c, CraftRecipe r)
        {
            foreach (var q in c.Requirements(r)) if (!q.met) return q.text;
            return null;
        }

        static int Depth(CraftingService c, CraftRecipe r, Dictionary<string, int> cache, int guard)
        {
            if (cache.TryGetValue(r.Id, out var d)) return d;
            if (guard > 32) return 0; // cycle guard (validated by the M4 check)
            int best = -1;
            foreach (var p in c.Parents(r)) best = System.Math.Max(best, Depth(c, p, cache, guard + 1));
            cache[r.Id] = best + 1;
            return best + 1;
        }
    }
}
