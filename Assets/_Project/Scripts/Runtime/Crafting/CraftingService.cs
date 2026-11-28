using System;
using System.Collections.Generic;
using System.Linq;
using DMI.Xenoarch.Inventory;
using DMI.Xenoarch.Items;
using UnityEngine;

namespace DMI.Xenoarch.Crafting
{
    /// <summary>
    /// Hand / ship crafting, after ASH's flow: MissingReason (gate, busy, upgrade order, ingredients, station, space),
    /// a timed craft, then ingredients are re-checked and consumed, and the output (or upgrade) is applied. Ingredients
    /// come from the item pool (backpack, then ship crates); the product goes to the backpack (overflow to a crate).
    /// </summary>
    public sealed class CraftingService
    {
        public IReadOnlyList<CraftRecipe> Recipes => _recipes;
        public ItemPool Pool { get; set; }
        public Func<string, bool> HasFact = _ => true;
        /// <summary>True while the player is aboard the ship (ship-station recipes).</summary>
        public Func<bool> AboardShip = () => false;
        /// <summary>Upgrade hooks: (upgradeId) -> current level, and apply(upgradeId) -> success.</summary>
        public Func<string, int> UpgradeLevel = _ => 0;
        public Func<string, int> UpgradeMax = _ => 0;
        public Func<string, bool> ApplyUpgrade = _ => false;

        // ---- Phase 2 M4 hooks. Defaults are permissive so a bare CraftingService (editor checks, tools) behaves as before;
        // GameSession wires them to ResourceDiscoveryService, CraftingProgress and EconomyService.
        /// <summary>True when the resource (material id) has been found (collected or surveyed).</summary>
        public Func<string, bool> ResourceFound = _ => true;
        /// <summary>Current crafting level.</summary>
        public Func<int> CraftLevel = () => int.MaxValue;
        /// <summary>True when the recipe has been crafted before (tree parents).</summary>
        public Func<string, bool> HasCrafted = _ => true;
        public Func<int> Credits = () => int.MaxValue;
        public Func<int, string, bool> SpendCredits = (_, __) => true;
        public Action<int, string> RefundCredits = (_, __) => { };
        /// <summary>Player-facing label of a fact (requirements); default = the key.</summary>
        public Func<string, string> FactLabel = k => k;

        public CraftRecipe Current { get; private set; }
        public float Progress01 => Current == null ? 0f : _duration <= 0f ? 1f : Mathf.Clamp01(_elapsed / _duration);
        public bool Busy => Current != null;
        public event Action<CraftRecipe> Crafted;
        public event Action<CraftRecipe, string> Failed;

        readonly IItemLookup _items;
        readonly List<CraftRecipe> _recipes = new List<CraftRecipe>();
        float _elapsed, _duration;

        public CraftingService(IItemLookup items, ItemPool pool, IEnumerable<CraftRecipe> recipes)
        {
            _items = items; Pool = pool;
            if (recipes != null) foreach (var r in recipes) if (r != null) _recipes.Add(r);
        }

        public string Name(string id) => _items != null && _items.TryGetItem(id, out var d) ? d.DisplayNameOrId : id;
        public bool Known(CraftRecipe r) => r != null && (string.IsNullOrEmpty(r.unlockFact) || HasFact(r.unlockFact));
        public bool HasIngredients(CraftRecipe r) => r != null && r.ingredients.All(i => Pool.Count(i.itemId) >= i.count);

        public CraftRecipe Find(string id) { foreach (var r in _recipes) if (r != null && r.Id == id) return r; return null; }

        /// <summary>Resources of the recipe's discovery list found so far.</summary>
        public int DiscoverFound(CraftRecipe r) { int n = 0; if (r?.discoverResources != null) foreach (var id in r.discoverResources) if (ResourceFound(id)) n++; return n; }
        /// <summary>Phase 2 M4: the node is revealed (not "?"): unlock fact known and enough of its resources found.</summary>
        public bool Revealed(CraftRecipe r) => Known(r) && DiscoverFound(r) >= r.DiscoverNeeded;
        /// <summary>Tree parents: explicit prerequisites plus the previous level of the same upgrade.</summary>
        public List<CraftRecipe> Parents(CraftRecipe r)
        {
            var list = new List<CraftRecipe>();
            if (r == null) return list;
            if (r.prerequisiteRecipes != null) foreach (var id in r.prerequisiteRecipes) { var p = Find(id); if (p != null && !list.Contains(p)) list.Add(p); }
            if (r.IsUpgrade && r.upgradeLevel > 1)
                foreach (var p in _recipes) if (p != null && p.IsUpgrade && p.upgradeId == r.upgradeId && p.upgradeLevel == r.upgradeLevel - 1 && !list.Contains(p)) list.Add(p);
            return list;
        }
        /// <summary>Parent satisfied: crafted before, its upgrade level installed, or (item recipe) one of its products is held (bought / looted).</summary>
        public bool ParentDone(CraftRecipe p) => p != null && (HasCrafted(p.Id) || (p.IsUpgrade ? UpgradeLevel(p.upgradeId) >= p.upgradeLevel : !string.IsNullOrEmpty(p.outputItemId) && Pool != null && Pool.Count(p.outputItemId) > 0));

        /// <summary>Every requirement of a recipe with its current state (UI, objectives, requirement hints).</summary>
        public List<CraftRequirement> Requirements(CraftRecipe r)
        {
            var list = new List<CraftRequirement>();
            if (r == null) return list;
            int need = r.DiscoverNeeded;
            if (need > 0)
            {
                int found = DiscoverFound(r);
                int left = need - found;
                list.Add(new CraftRequirement { kind = CraftRequirementKind.Discover, id = "discover", have = found, need = need, met = left <= 0,
                    text = left <= 0 ? $"Resources found ({found}/{need})" : $"Find {left} more resource{(left == 1 ? "" : "s")}" });
            }
            if (r.craftLevel > 1)
            {
                int lvl = Math.Min(CraftLevel(), 999);
                list.Add(new CraftRequirement { kind = CraftRequirementKind.CraftLevel, id = "level", have = lvl, need = r.craftLevel, met = lvl >= r.craftLevel, text = $"Crafting level {r.craftLevel}" });
            }
            foreach (var p in Parents(r))
                list.Add(new CraftRequirement { kind = CraftRequirementKind.Recipe, id = p.Id, have = ParentDone(p) ? 1 : 0, need = 1, met = ParentDone(p), text = Revealed(p) ? $"Craft {p.Title} first" : "Craft an undiscovered recipe first" });
            if (r.requiredFacts != null)
                foreach (var f in r.requiredFacts)
                    if (!string.IsNullOrEmpty(f)) list.Add(new CraftRequirement { kind = CraftRequirementKind.Fact, id = f, have = HasFact(f) ? 1 : 0, need = 1, met = HasFact(f), text = FactLabel(f) });
            foreach (var i in r.ingredients)
            {
                int have = Pool.Count(i.itemId);
                list.Add(new CraftRequirement { kind = CraftRequirementKind.Item, id = i.itemId, have = have, need = i.count, met = have >= i.count, text = $"{Name(i.itemId)} {Math.Min(have, i.count)}/{i.count}" });
            }
            if (r.creditCost > 0)
            {
                int c = Credits();
                list.Add(new CraftRequirement { kind = CraftRequirementKind.Credits, id = "credits", have = c, need = r.creditCost, met = c >= r.creditCost, text = $"{r.creditCost} credits" });
            }
            if (r.station == CraftStation.Ship)
                list.Add(new CraftRequirement { kind = CraftRequirementKind.Station, id = "station", have = AboardShip() ? 1 : 0, need = 1, met = AboardShip(), text = "Ship's workshop" });
            return list;
        }

        /// <summary>Why a recipe can't be crafted right now (null = craftable).</summary>
        public string MissingReason(CraftRecipe r)
        {
            if (r == null || (!r.IsUpgrade && string.IsNullOrEmpty(r.outputItemId))) return "Invalid recipe";
            if (!Known(r)) return "Not discovered yet";
            int left = r.DiscoverNeeded - DiscoverFound(r);
            if (left > 0) return $"Find {left} more resource{(left == 1 ? "" : "s")}";
            if (r.IsUpgrade && UpgradeCatalog.IsPlaceholder(r.upgradeId)) return "Coming in a later update";
            if (Busy) return "Busy";
            if (r.craftLevel > 1 && CraftLevel() < r.craftLevel) return $"Requires crafting level {r.craftLevel}";
            foreach (var p in Parents(r))
                if (!ParentDone(p) && !(r.IsUpgrade && p.IsUpgrade && p.upgradeId == r.upgradeId)) return Revealed(p) ? $"Craft {p.Title} first" : "Craft an undiscovered recipe first";
            if (r.requiredFacts != null) foreach (var f in r.requiredFacts) if (!string.IsNullOrEmpty(f) && !HasFact(f)) return "Requires: " + FactLabel(f);
            if (r.IsUpgrade)
            {
                int have = UpgradeLevel(r.upgradeId);
                if (have >= r.upgradeLevel) return "Already installed";
                if (have < r.upgradeLevel - 1) return "Install the previous upgrade first";
                if (r.upgradeLevel > UpgradeMax(r.upgradeId)) return "Max level";
            }
            foreach (var i in r.ingredients)
            {
                int have = Pool.Count(i.itemId);
                if (have < i.count) return $"Needs {i.count} {Name(i.itemId)} (have {have})";
            }
            if (r.creditCost > 0 && Credits() < r.creditCost) return $"Needs {r.creditCost} credits (have {Credits()})";
            if (r.station == CraftStation.Ship && !AboardShip()) return "Needs the ship's workshop (craft aboard)";
            if (!r.IsUpgrade && !HasSpace(r)) return "No space in backpack or crates";
            return null;
        }

        bool HasSpace(CraftRecipe r)
        {
            var snap = Pool.Capture();
            foreach (var i in r.ingredients) Pool.Remove(i.itemId, i.count); // the slots they free count
            bool ok = Pool.Add(r.outputItemId, r.outputAmount) == 0;
            Pool.Restore(snap);
            return ok;
        }

        public bool TryCraft(CraftRecipe r)
        {
            var why = MissingReason(r);
            if (why != null) { Failed?.Invoke(r, why); return false; }
            Current = r; _elapsed = 0f; _duration = r.craftSeconds;
            if (_duration <= 0f) Finish();
            return true;
        }

        public void Cancel() { Current = null; _elapsed = 0f; }

        public void Tick(float dt)
        {
            if (Current == null) return;
            _elapsed += Mathf.Max(0f, dt);
            if (_elapsed >= _duration) Finish();
        }

        void Finish()
        {
            var r = Current; Current = null;
            if (!HasIngredients(r)) { Failed?.Invoke(r, "Missing materials"); return; }
            if (r.creditCost > 0 && Credits() < r.creditCost) { Failed?.Invoke(r, "Not enough credits"); return; }
            var snap = Pool.Capture();
            foreach (var i in r.ingredients) Pool.Remove(i.itemId, i.count);
            if (r.creditCost > 0 && !SpendCredits(r.creditCost, r.Id)) { Pool.Restore(snap); Failed?.Invoke(r, "Not enough credits"); return; }
            if (r.IsUpgrade)
            {
                if (!ApplyUpgrade(r.upgradeId)) { Pool.Restore(snap); if (r.creditCost > 0) RefundCredits(r.creditCost, r.Id); Failed?.Invoke(r, "Upgrade could not be installed"); return; }
            }
            else if (Pool.Add(r.outputItemId, r.outputAmount) > 0) { Pool.Restore(snap); if (r.creditCost > 0) RefundCredits(r.creditCost, r.Id); Failed?.Invoke(r, "No space"); return; }
            Crafted?.Invoke(r);
        }
    }
}

namespace DMI.Xenoarch.Crafting
{
    public enum CraftRequirementKind { Discover, CraftLevel, Recipe, Fact, Item, Credits, Station }

    /// <summary>One requirement row of a recipe (Phase 2 M4): what it needs, what the player has, and a short text.</summary>
    public sealed class CraftRequirement
    {
        public CraftRequirementKind kind;
        public string id, text;
        public int have, need;
        public bool met;
    }
}
