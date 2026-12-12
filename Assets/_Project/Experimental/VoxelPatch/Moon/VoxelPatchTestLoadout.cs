using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Crafting;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// Test scene mode for the Moon dig scene (10 Dec 2026). Reuses the game's own New Test All path (<see cref="GameSession.ApplyTestAllLoadout"/>: everything unlocked,
    /// all tools and slots, full stacks, crafting level maxed), then does the one thing that differs: every upgrade starts at level 0 (so the tools can be tested at each Mk level)
    /// and the game's own upgrade currency is topped up to buy all of them: credits (CraftRecipe.creditCost) and the recipe ingredients. No new upgrade system: upgrades are
    /// bought through the normal crafting tree. Cargo capacity upgrades (pack, hold, shuttle, rover) stay unlocked so the extra stock still fits.
    /// </summary>
    public static class VoxelPatchTestLoadout
    {
        const string DoneFact = "test.moon_dig.loadout";
        public const int TestCredits = 1000000;
        static bool IsCapacity(string id) => id == GameSession.UpgradeHold || id == UpgradeCatalog.PackCapacity || id == UpgradeCatalog.ShuttleCargo || id == UpgradeCatalog.RoverCargo;

        /// <summary>Applies Test All, resets upgrades to 0 and grants the credits and ingredients for every upgrade recipe to max. Returns a one-line summary.</summary>
        public static string Apply(GameSession s)
        {
            // LiDAR 6 (11 Dec 2026, Anthony): available at its highest level (Level 3 / Mk III, DepthProbeDefinition.MaxLevel) in test / God mode.
            s.Exploration.Ship.depthProbeLevel = DMI.Xenoarch.Excavation.DepthProbeDefinition.Load().MaxLevel;
            if (s.Inventory != null && s.Inventory.Count(DMI.Xenoarch.Excavation.DepthProbeDefinition.Load().itemId) == 0) s.Inventory.Add(DMI.Xenoarch.Excavation.DepthProbeDefinition.Load().itemId, 1);
            if (s.Discovery != null && s.Discovery.Has(DoneFact)) return "already granted this session";   // re-entering the scene must not reset upgrades bought since
            if (!(s.Cargo != null && s.Cargo.State.testAll)) s.ApplyTestAllLoadout();   // a New Test All session already has it
            s.Discovery?.Publish(DoneFact);
            var ship = s.Exploration.Ship;
            ship.handheldScannerLevel = 0; ship.orbitalRangeLevel = 0; ship.depthProbeLevel = DMI.Xenoarch.Excavation.DepthProbeDefinition.Load().MaxLevel;
            ship.sonicExcavatorLevel = 0; ship.sonicBrushLevel = 0; ship.sonicBursterLevel = 0;
            ship.emergencyShuttleLevel = 0; ship.emergencyRoverLevel = 0; ship.roverFuelTankLevel = 0; ship.roverFuelEfficiencyLevel = 0;
            int reset = 0;
            if (s.Upgrades != null)
                foreach (var e in s.Upgrades.State.levels)
                    if (e != null && e.level > 0 && !IsCapacity(e.id)) { e.level = 0; reset++; }

            // Cost of buying every upgrade recipe once (all levels): credits plus ingredients not already in the pack and crates.
            long credits = 0; var need = new Dictionary<string, int>(); int recipes = 0;
            if (s.Crafting != null)
                foreach (var r in s.Crafting.Recipes)
                {
                    if (r == null || !r.IsUpgrade || IsCapacity(r.upgradeId) || UpgradeCatalog.IsPlaceholder(r.upgradeId)) continue;
                    recipes++; credits += r.creditCost;
                    foreach (var i in r.ingredients) { need.TryGetValue(i.itemId, out int n); need[i.itemId] = n + i.count; }
                }
            // 10 Dec 2026 (Anthony): exactly 1,000,000 credits (replaces the summed recipe cost above, which is still reported).
            if (s.Economy != null) { int have = s.Economy.Credits; if (have < TestCredits) s.Economy.Earn(TestCredits - have, "test_credits"); else if (have > TestCredits) s.Economy.Spend(have - TestCredits, "test_credits"); }
            int topped = 0, short_ = 0;
            if (s.Crafting != null && s.Crafting.Pool != null)
                foreach (var kv in need)
                {
                    int left = kv.Value - s.Crafting.Pool.Count(kv.Key);
                    if (left <= 0) continue;
                    topped++;
                    left = s.Inventory.Add(kv.Key, left);
                    foreach (var h in s.Holds.Values) if (left > 0) left = h.Add(kv.Key, left);
                    if (left > 0) short_++;
                }
            return $"upgrades reset to 0 ({reset} stored + ship/tool levels), {recipes} upgrade recipes (cost {credits} cr), credits set to {s.Economy?.Credits ?? 0}; pack {s.Inventory?.Capacity} slots, hold level {ship.holdLevel}; {topped} ingredients topped up, {short_} still short";
        }
    }
}