using System.Collections.Generic;
using DMI.Xenoarch.Artifacts;
using DMI.Xenoarch.Discovery;
using DMI.Xenoarch.Crafting;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Inventory;
using DMI.Xenoarch.Items;
using UnityEngine;

namespace DMI.Xenoarch.Core
{
    /// <summary>
    /// DEV / TESTING helper for the main-menu "New Test All" button. Applied once after
    /// <see cref="GameSession.StartNewGame"/>; it does not change normal New Game.
    /// Grants are data-driven from the item registry, craft recipes, galaxy and upgrade tables
    /// so newly added content is included automatically.
    /// </summary>
    public static class TestAllLoadout
    {
        public static void Apply(GameSession session)
        {
            if (session == null) return;

            // Upgrades first so crate capacity is already at max when the holds are filled.
            var upgradeIds = new System.Collections.Generic.List<string>
            {
                GameSession.UpgradeHold, GameSession.UpgradeHandheldScanner, GameSession.UpgradeOrbitalScanner, GameSession.UpgradeDepthProbe,
                GameSession.UpgradeEmergencyShuttle, GameSession.UpgradeEmergencyRover,
                // Cargo capacity nodes: backpack, shuttle hold, rover hold (ship crates are GameSession.UpgradeHold above). Also raised by the recipes loop below.
                UpgradeCatalog.PackCapacity, UpgradeCatalog.ShuttleCargo, UpgradeCatalog.RoverCargo
            };
            if (session.Crafting != null)
                foreach (var r in session.Crafting.Recipes)
                    if (r != null && r.IsUpgrade && !upgradeIds.Contains(r.upgradeId))
                        upgradeIds.Add(r.upgradeId);
            foreach (var id in upgradeIds)
                while (session.ApplyUpgrade(id)) { }
            session.ApplyCargoCapacities();   // pack 30, shuttle 30, rover 20 at max. The vehicle holds are left EMPTY on purpose (t1125s4923).
            if (session.Cargo != null) session.Cargo.State.testAll = true;   // Test All saves are never shrunk by the cargo migration

            // Tank upgrades raise capacity after the rover section already reset to a full stock tank.
            var rover = DMI.Xenoarch.Vehicles.RoverDirector.Instance;
            if (rover != null) rover.FillToCapacity();

            UnlockTravelAndRecipes(session);
            InstallAvailableTech(session);
            session.GrantStarterVehicles();

            FillPlayerInventory(session);
            FillCrates(session);
            EnsureGodModeExtras(session);

            Debug.Log("[Xenoarch] New Test All: unlocked travel/tech/recipes, maxed upgrades, granted tools/equipment and filled every stackable item in the backpack and crates to max (250).");
        }

        /// <summary>
        /// God mode parity (11 Dec 2026, Anthony t1611u): everything the test-moon God mode grants is also in New Test All, even when no recipe /
        /// item category covers it: LiDAR 6 owned and at its top tier (Mk III, DepthProbeDefinition.MaxLevel), the sonic tool and scanner upgrades
        /// maxed, crafting level maxed, and the testAll flag that lifts the LiDAR 6 crafting-level gate. Only raises, never lowers.
        /// </summary>
        static void EnsureGodModeExtras(GameSession session)
        {
            var probe = DMI.Xenoarch.Excavation.DepthProbeDefinition.Load();
            var ship = session.Exploration != null ? session.Exploration.Ship : null;
            if (probe != null && ship != null && ship.depthProbeLevel < probe.MaxLevel) ship.depthProbeLevel = probe.MaxLevel;
            if (probe != null && !string.IsNullOrEmpty(probe.itemId) && session.Inventory != null && session.Inventory.Count(probe.itemId) <= 0)
            {
                var inv = session.Inventory;
                if (inv.FreeSlots <= 0) inv.SetCapacity(inv.Capacity + CargoCapacity.PackColumns);
                if (inv.Add(probe.itemId, 1) != 0) Debug.LogWarning("[Xenoarch] New Test All: could not add LiDAR 6 to the backpack.");
                else session.Hotbar.ShelveFrom(inv);
            }
            foreach (var id in new[] { DMI.Xenoarch.Excavation.SonicTools.UpgradeExcavator, DMI.Xenoarch.Excavation.SonicTools.UpgradeBrush, DMI.Xenoarch.Excavation.SonicTools.UpgradeBurster, GameSession.UpgradeHandheldScanner, GameSession.UpgradeOrbitalScanner, GameSession.UpgradeDepthProbe })
                while (session.ApplyUpgrade(id)) { }
            session.CraftProgress?.UnlockAll();
            if (session.Cargo != null) session.Cargo.State.testAll = true;
        }

        static void UnlockTravelAndRecipes(GameSession session)
        {
            var discovery = session.Discovery;
            var exploration = session.Exploration;
            if (discovery == null || exploration == null) return;

            if (exploration.Galaxy != null)
            {
                foreach (var sys in exploration.Galaxy.AllSystems)
                {
                    if (sys == null) continue;
                    if (!string.IsNullOrEmpty(sys.revealFact)) discovery.Publish(sys.revealFact);
                    discovery.Publish(Facts.NavSystem(sys.Id));
                    foreach (var b in sys.AllBodies)
                        if (b != null) exploration.Body(b.Id).discovered = true;
                }
            }

            foreach (var dest in exploration.NavDestinations())
                discovery.Publish(Facts.NavSystem(dest.id));

            discovery.Publish(ProceduralGalaxy.NavDriveFact);
            exploration.NotifyChanged();

            if (session.Crafting != null)
                foreach (var r in session.Crafting.Recipes)
                    if (r != null && !string.IsNullOrEmpty(r.unlockFact))
                        discovery.Publish(r.unlockFact);
            // Phase 2 M4: every resource found and max crafting level, so the whole crafting tree is open.
            session.ResourceDiscovery?.MarkAll();
            session.CraftProgress?.UnlockAll();
            // Sol expansion: Test All must open Io and outer Sol (and EVA / cryo gates) even if a recipe is missing.
            if (session.Upgrades != null)
            {
                foreach (var id in new[] {
                    UpgradeCatalog.HeatShield, UpgradeCatalog.OuterDrive, UpgradeCatalog.RoverHeater,
                    UpgradeCatalog.SuitCold, UpgradeCatalog.SuitHeat, UpgradeCatalog.SuitFilter,
                    UpgradeCatalog.SuitPressure, UpgradeCatalog.SuitRadiation })
                    while (session.Upgrades.Raise(id)) { }
            }

            var unlocks = session.Economy != null && session.Economy.Settings != null ? session.Economy.Settings.rankUnlocks : null;
            if (unlocks != null)
            {
                foreach (var u in unlocks)
                {
                    if (u == null) continue;
                    if (!string.IsNullOrEmpty(u.setFact)) discovery.Publish(u.setFact);
                    if (!string.IsNullOrEmpty(u.unlockSystemId)) discovery.Publish(Facts.NavSystem(u.unlockSystemId));
                }
            }
        }

        static void InstallAvailableTech(GameSession session)
        {
            if (session.Artifacts == null) return;
            foreach (var def in AllItems(session.Items))
            {
                if (def is ArtifactDefinition a && a.installTarget != TechInstallTarget.None)
                    session.Artifacts.ForceInstallForTest(a);
            }
        }

        static void FillPlayerInventory(GameSession session)
        {
            var inv = session.Inventory;
            var tools = new List<ItemDefinition>();
            var resources = new List<ItemDefinition>();
            foreach (var def in AllItems(session.Items))
            {
                if (def.IsStackable) resources.Add(def);
                else if (def.category == ItemCategory.Tool || def.category == ItemCategory.Equipment)
                    tools.Add(def);
            }

            foreach (var d in tools)
            {
                if (inv.Count(d.Id) > 0) continue;
                if (inv.FreeSlots <= 0) inv.SetCapacity(inv.Capacity + CargoCapacity.PackColumns);   // a whole new row
                if (inv.Add(d.Id, 1) != 0)
                    Debug.LogWarning($"[Xenoarch] New Test All: could not add {d.Id} to the backpack.");
            }
            session.Hotbar.ShelveFrom(inv);

            int extra = 0;
            foreach (var d in resources)
                if (inv.Count(d.Id) <= 0) extra++;
                else
                {
                    // A full stack may still need a new slot if the existing one is already full.
                    int room = 0;
                    foreach (var s in inv.Slots)
                        if (!s.IsEmpty && s.itemId == d.Id) room += System.Math.Max(0, d.EffectiveMaxStack - s.count);
                    if (d.EffectiveMaxStack - inv.Count(d.Id) > room) extra++;
                }
            // The test goods need more room than the maxed pack: grow it in whole rows of the grid, never a half row.
            if (extra > inv.FreeSlots) inv.SetCapacity(CargoCapacity.RoundUpToRows(inv.Capacity + extra - inv.FreeSlots, CargoCapacity.PackColumns));

            foreach (var d in resources)
            {
                int want = d.EffectiveMaxStack - inv.Count(d.Id);
                if (want > 0 && inv.Add(d.Id, want) != 0)
                    Debug.LogWarning($"[Xenoarch] New Test All: backpack could not take a full stack of {d.Id}.");
            }
        }

        static void FillCrates(GameSession session)
        {
            var resources = new List<ItemDefinition>();
            foreach (var def in AllItems(session.Items))
                if (def.IsStackable)
                    resources.Add(def);
            if (resources.Count == 0) return;

            foreach (var hold in session.Holds.Values)
            {
                if (hold.Capacity < resources.Count) hold.SetCapacity(CargoCapacity.RoundUpToRows(resources.Count, CargoCapacity.ShipColumns));
                foreach (var d in resources)
                {
                    int want = d.EffectiveMaxStack - hold.Count(d.Id);
                    if (want > 0) hold.Add(d.Id, want);
                }
                int guard = 0;
                while (hold.FreeSlots > 0 && guard++ < 10000)
                {
                    bool added = false;
                    foreach (var d in resources)
                    {
                        if (hold.FreeSlots <= 0) break;
                        int left = hold.Add(d.Id, d.EffectiveMaxStack);
                        if (left < d.EffectiveMaxStack) added = true;
                    }
                    if (!added) break;
                }
            }
        }

        static IEnumerable<ItemDefinition> AllItems(IItemLookup items)
        {
            if (items is ItemRegistry reg && reg.Entries != null)
                foreach (var e in reg.Entries)
                    if (e != null && !string.IsNullOrEmpty(e.Id)) yield return e;
        }
    }
}

