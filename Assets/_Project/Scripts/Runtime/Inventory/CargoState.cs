using System;
using System.Collections.Generic;
using System.Text;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Crafting;
using DMI.Xenoarch.Objectives;
using DMI.Xenoarch.Save;
using DMI.Xenoarch.Ship;
using UnityEngine;

namespace DMI.Xenoarch.Inventory
{
    /// <summary>Save key "cargo.meta": the cargo-capacity save version and the overflow list (items that no longer fit after a shrink).</summary>
    [Serializable]
    public sealed class CargoMetaState
    {
        /// <summary>0 = saved before capacities came from upgrades (migrate once), 1 = current.</summary>
        public int version;
        /// <summary>Saved by a New Test All session (holds were maxed / inflated on purpose, so never shrink them).</summary>
        public bool testAll;
        /// <summary>Stacks waiting for ship storage room. Owned by the player (counted by OwnsInstance), flushed into the ship holds as soon as there is space.</summary>
        public List<ItemStack> overflow = new List<ItemStack>();
    }

    /// <summary>Holds <see cref="CargoMetaState"/> and the overflow flush.</summary>
    public sealed class CargoState
    {
        public const string Key = "cargo.meta";
        public const int CurrentVersion = 1;
        public CargoMetaState State { get; private set; } = new CargoMetaState();
        public event Action Changed;

        public CargoState(SaveService saves)
        {
            // New Game / saves without this key reset to version 0 on purpose: GameSession.StartNewGame stamps the current version,
            // so only genuinely old saves (no key) run the one-time migration.
            saves?.Register(new JsonStateSection<CargoMetaState>(Key, 32, () => State, v =>
            {
                State = v ?? new CargoMetaState();
                if (State.overflow == null) State.overflow = new List<ItemStack>();
                Changed?.Invoke();
            }));
        }

        public int OverflowCount { get { int n = 0; foreach (var s in State.overflow) if (s != null && !s.IsEmpty) n += s.count; return n; } }

        public bool ContainsInstance(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return false;
            foreach (var s in State.overflow) if (s != null && !s.IsEmpty && s.instanceId == instanceId) return true;
            return false;
        }

        public void StampCurrent() { State.version = CurrentVersion; Changed?.Invoke(); }
        public void NotifyChanged() => Changed?.Invoke();
    }

    /// <summary>
    /// One-time shrink of saves made when the backpack was 29 slots and the vehicle holds 16 / 8 (Anthony, t1125s4923):
    /// every hold goes back to its base / owned-upgrade size. Items are never deleted: they re-seat in free lower slots of the same
    /// hold, then go to the ship (General, or a role that accepts them), then to the overflow list that flushes later.
    /// Runs on load when "cargo.meta" is missing or version 0. Test All saves are recognised and kept maxed.
    /// </summary>
    public static class CargoMigration
    {
        static bool _flushing;

        public static void OnLoaded(GameSession s)
        {
            if (s == null || s.Cargo == null) return;
            var meta = s.Cargo.State;
            if (meta.version >= CargoState.CurrentVersion)
            {
                s.ApplyCargoCapacities();
                Flush(s, announceLoad: true);
                return;
            }
            Migrate(s);
        }

        static void Migrate(GameSession s)
        {
            var meta = s.Cargo.State;
            var log = new StringBuilder();
            var moved = new List<string>();
            int toShip = 0, toOverflow = 0;

            int holdMax = s.UpgradeMax(GameSession.UpgradeHold);
            bool testAll = holdMax > 0 && s.UpgradeLevel(GameSession.UpgradeHold) >= holdMax && s.Inventory.Capacity > CargoCapacity.LegacyPackSlots;
            if (testAll)
            {
                // A Test All save (everything maxed, backpack inflated past the old 29): keep it maxed, raise the new nodes to match.
                foreach (var id in new[] { UpgradeCatalog.PackCapacity, UpgradeCatalog.ShuttleCargo, UpgradeCatalog.RoverCargo })
                    while (s.Upgrades != null && s.Upgrades.Raise(id)) { }
                meta.testAll = true;
                log.Append("Test All save: kept every hold at its maximum, no items moved.");
            }
            else
            {
                var displaced = new List<ItemStack>();
                int pack = Shrink(s.Inventory, CargoCapacity.Pack(s.UpgradeLevel(UpgradeCatalog.PackCapacity)), displaced);
                int shuttle = Shrink(s.VehicleCargo.Shuttle, CargoCapacity.Shuttle(s.UpgradeLevel(UpgradeCatalog.ShuttleCargo)), displaced);
                int rover = Shrink(s.VehicleCargo.Rover, CargoCapacity.Rover(s.UpgradeLevel(UpgradeCatalog.RoverCargo)), displaced);
                foreach (var st in displaced)
                {
                    var rest = PlaceInShip(s, st);
                    string name = Name(s, st.itemId);
                    int total = Mathf.Max(1, st.count);
                    int placed = total - (rest == null ? 0 : Mathf.Max(1, rest.count));
                    if (placed > 0) { toShip += placed; moved.Add($"{name} x{placed}"); }
                    if (rest != null && !rest.IsEmpty) { meta.overflow.Add(rest); toOverflow += rest.count; }
                }
                log.Append($"Shrunk to base size: backpack {pack} / shuttle {shuttle} / rover {rover} slots removed. ");
                log.Append($"{toShip} item(s) moved to ship storage");
                if (moved.Count > 0) log.Append(" (").Append(string.Join(", ", moved)).Append(')');
                log.Append($", {toOverflow} item(s) waiting in the overflow list.");
            }

            meta.version = CargoState.CurrentVersion;
            s.ApplyCargoCapacities();
            s.Cargo.NotifyChanged();
            Debug.Log("[Xenoarch] Cargo migration v1: " + log);

            if (!testAll && (toShip > 0 || toOverflow > 0))
            {
                string text = toOverflow > 0
                    ? $"Storage resized to the new base sizes. {toShip} item(s) moved to ship storage, {toOverflow} are waiting for ship storage space."
                    : $"Storage resized to the new base sizes. {toShip} item(s) moved to ship storage.";
                s.Notifications?.Post(NoticeKind.System, "cargo.migrate.v1", text, 10f);
            }
        }

        /// <summary>Shrinks <paramref name="m"/> to <paramref name="target"/> slots. Stacks beyond the new size are re-seated in free lower slots
        /// of the same hold first; whatever still does not fit is appended to <paramref name="displaced"/>. Returns slots removed.</summary>
        static int Shrink(InventoryModel m, int target, List<ItemStack> displaced)
        {
            if (m == null || m.Capacity <= target) return 0;
            int removed = m.Capacity - target;
            var excess = new List<ItemStack>();
            for (int i = m.Capacity - 1; i >= target; i--)
            {
                var st = m.TakeAt(i);
                if (st != null && !st.IsEmpty) excess.Insert(0, st);
            }
            m.SetCapacity(target);
            foreach (var st in excess)
            {
                int left = m.AddStack(st);
                if (left <= 0) continue;
                var rest = st.Clone();
                if (string.IsNullOrEmpty(st.instanceId)) rest.count = left;
                displaced.Add(rest);
            }
            return removed;
        }

        /// <summary>Puts a stack into a ship hold: General first, then any role that accepts the item. Returns the part that did not fit (null = all placed).</summary>
        public static ItemStack PlaceInShip(GameSession s, ItemStack stack)
        {
            if (stack == null || stack.IsEmpty) return null;
            s.Items.TryGetItem(stack.itemId, out var def);
            var cur = stack.Clone();
            foreach (var role in new[] { StorageRole.General, StorageRole.Equipment, StorageRole.Artifacts })
            {
                if (!s.Holds.TryGetValue(role, out var hold) || hold == null) continue;
                if (def != null && !ShipHold.Accepts(role, def.category)) continue;
                int left = hold.AddStack(cur);
                if (left <= 0) return null;
                if (string.IsNullOrEmpty(cur.instanceId)) cur.count = left;
            }
            return cur;
        }

        /// <summary>Moves overflow stacks into the ship as room appears. Cheap when the list is empty.</summary>
        public static void Flush(GameSession s, bool announceLoad = false)
        {
            if (s == null || s.Cargo == null || _flushing) return;
            var list = s.Cargo.State.overflow;
            if (list == null || list.Count == 0) return;
            if (s.Saves != null && s.Saves.Applying) return;
            _flushing = true;
            int moved = 0;
            try
            {
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var st = list[i];
                    if (st == null || st.IsEmpty) { list.RemoveAt(i); continue; }
                    int before = st.count;
                    var rest = PlaceInShip(s, st);
                    if (rest == null || rest.IsEmpty) { list.RemoveAt(i); moved += before; }
                    else if (rest.count != before) { list[i] = rest; moved += before - rest.count; }
                }
            }
            finally { _flushing = false; }
            if (moved > 0)
            {
                s.Cargo.NotifyChanged();
                Debug.Log($"[Xenoarch] Cargo overflow: {moved} item(s) moved into ship storage, {s.Cargo.OverflowCount} still waiting.");
                s.Notifications?.Post(NoticeKind.System, "cargo.overflow.flush:" + Mathf.RoundToInt(Time.realtimeSinceStartup), $"{moved} waiting item(s) moved into ship storage.", 6f);
            }
            else if (announceLoad && s.Cargo.OverflowCount > 0)
                UI.Toast.Show($"{s.Cargo.OverflowCount} item(s) are waiting for ship storage space. Free up ship storage and they move in automatically.", 7f);
        }

        static string Name(GameSession s, string id) => s.Items.TryGetItem(id, out var d) && d != null ? d.DisplayNameOrId : id;
    }
}
