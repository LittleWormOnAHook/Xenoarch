using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Materials;
using UnityEngine;

namespace DMI.Xenoarch.Crafting
{
    public enum CraftCategory { Components, Tools, Equipment, Upgrades, Consumables }
    /// <summary>Anywhere = hand crafting; Ship = needs the ship's workshop (crafting while aboard).</summary>
    public enum CraftStation { Anywhere, Ship }

    /// <summary>
    /// Crafting recipe. Same shape as ASH's recipe (id, name, description, category, ingredients, output + amount,
    /// craft time, station, optional upgrade instead of an item), with Xenoarch item ids and an optional unlock fact.
    /// </summary>
    [CreateAssetMenu(menuName = "Xenoarch/Crafting/Craft Recipe", fileName = "Craft_")]
    public sealed class CraftRecipe : DefinitionAsset
    {
        protected override string DefaultIdPrefix => "craft.";
        public string displayName;
        [TextArea(2, 3)] public string description;
        public CraftCategory category = CraftCategory.Components;
        public List<ItemAmount> ingredients = new List<ItemAmount>();
        [Tooltip("Item made (empty for upgrade recipes).")] public string outputItemId;
        [Min(1)] public int outputAmount = 1;
        [Tooltip("If set, crafting applies this upgrade instead of making an item: ship.hold, scanner.handheld, scanner.orbital.")] public string upgradeId;
        [Tooltip("Upgrade level this recipe takes you to (must be exactly one above the current level).")] [Min(0)] public int upgradeLevel;
        [Range(0f, 30f)] public float craftSeconds = 2f;
        public CraftStation station = CraftStation.Anywhere;
        [Tooltip("Discovery fact that unlocks this recipe (empty = known from the start).")] public string unlockFact;

        // ---- Phase 2 M4: crafting tree, discovery unlocks and extra costs (all optional; defaults keep old behaviour).
        [Header("Tree / unlock (Phase 2 M4)")]
        [Tooltip("Resources (material ids) that reveal this node once found (collected or surveyed). Until then it shows as '?'.")]
        public List<string> discoverResources = new List<string>();
        [Tooltip("How many of discoverResources must be found (0 = all of them).")] [Min(0)] public int discoverCount;
        [Tooltip("Crafting level needed (0 or 1 = none).")] [Min(0)] public int craftLevel;
        [Tooltip("Parent nodes in the tree: recipe ids that must have been crafted (or their upgrade installed) first.")]
        public List<string> prerequisiteRecipes = new List<string>();
        [Tooltip("Discovery / tech facts that must be known (shown as requirements, unlike unlockFact which hides the node).")]
        public List<string> requiredFacts = new List<string>();
        [Tooltip("Credits paid when the craft completes (0 = none).")] [Min(0)] public int creditCost;
        [Tooltip("Crafting XP for a completed craft (0 = automatic from the recipe size).")] [Min(0)] public int xp;

        /// <summary>Resources needed to reveal the node.</summary>
        public int DiscoverNeeded => discoverResources == null || discoverResources.Count == 0 ? 0 : (discoverCount <= 0 ? discoverResources.Count : System.Math.Min(discoverCount, discoverResources.Count));
        public int Xp => xp > 0 ? xp : 10 + 5 * (ingredients != null ? ingredients.Count : 0) + 10 * upgradeLevel;

        public bool IsUpgrade => !string.IsNullOrEmpty(upgradeId) && upgradeLevel > 0;
        public string Title => string.IsNullOrEmpty(displayName) ? Id : displayName;
    }
}
