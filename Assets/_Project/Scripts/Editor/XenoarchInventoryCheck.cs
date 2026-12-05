using System.IO;
using System.Text;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Excavation;
using DMI.Xenoarch.Inventory;
using DMI.Xenoarch.Items;
using DMI.Xenoarch.Save;
using DMI.Xenoarch.Ship;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// t243u / t244u / t1125s4923: New Game backpack is 10 slots (upgrade tiers 10/15/20/30 in rows of five), restoring never shrinks,
    /// the one-time cargo migration shrinks old 29-slot saves without losing items, hotbar stacks do not use backpack space,
    /// New Test All maxes every hold (vehicle holds empty) and still fills. Edit Mode only. Menu Xenoarch/Validate/Run Inventory Check, or trigger
    /// Temp/xenoarch_invcheck.trigger. Report: Logs/xenoarch_inv_check.txt.
    /// </summary>
    [InitializeOnLoad]
    public static class XenoarchInventoryCheck
    {
        public const string Trigger = "Temp/xenoarch_invcheck.trigger";
        public const string ReportPath = "Logs/xenoarch_inv_check.txt";
        static int _pass, _fail;
        static readonly StringBuilder Report = new StringBuilder();
        static double _next;

        static XenoarchInventoryCheck() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || !File.Exists(Trigger)) return;
            try { File.Delete(Trigger); } catch { return; }
            Run();
        }

        static void Check(bool ok, string what)
        {
            if (ok) _pass++; else _fail++;
            Report.AppendLine($"{(ok ? "PASS" : "FAIL")}  {what}");
        }

        static void Section(string title) => Report.AppendLine($"--- {title}");

        [MenuItem("Xenoarch/Validate/Run Inventory Check", priority = 103)]
        public static bool Run()
        {
            _pass = _fail = 0; Report.Clear();
            Report.AppendLine($"Xenoarch inventory check {System.DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}, Unity {Application.unityVersion}");
            try { RunAll(); }
            catch (System.Exception e) { Check(false, "Unexpected exception: " + e); }
            Report.AppendLine($"SUMMARY: {_pass} passed, {_fail} failed");
            Directory.CreateDirectory("Logs");
            File.WriteAllText(ReportPath, Report.ToString());
            Debug.Log($"[Xenoarch] Inventory check: {_pass} passed, {_fail} failed ({ReportPath})");
            return _fail == 0;
        }

        static void RunAll()
        {
            var config = Resources.Load<XenoarchConfig>(XenoarchConfig.ResourcePath);
            if (config == null || config.itemRegistry == null)
            {
                Check(false, "XenoarchConfig and item registry are available");
                return;
            }
            Check(true, "Config and item registry are available");
            Check(CargoCapacity.Pack(0) == 10 && CargoCapacity.Shuttle(0) == 10 && CargoCapacity.Rover(0) == 5, "New Game cargo bases are pack 10 / shuttle 10 / rover 5");
            bool rows = true;
            foreach (var n in CargoCapacity.PackSlotsByLevel) rows &= n % CargoCapacity.PackColumns == 0;
            foreach (var n in CargoCapacity.ShuttleSlotsByLevel) rows &= n % CargoCapacity.VehicleColumns == 0;
            foreach (var n in CargoCapacity.RoverSlotsByLevel) rows &= n % CargoCapacity.VehicleColumns == 0;
            foreach (var n in config.starterShip.holdSlotsByLevel) rows &= n % CargoCapacity.ShipColumns == 0;
            Check(rows, "Every cargo tier is a whole number of rows of its grid");

            Section("New Game capacity and hotbar shelving");
            var s = new GameSession(config, config.itemRegistry, new MemorySaveStorage());
            s.StartNewGame();
            Check(s.Inventory.Capacity == 10, $"New Game backpack has 10 slots (got {s.Inventory.Capacity})");
            Check(s.VehicleCargo.Shuttle.Capacity == 10 && s.VehicleCargo.Rover.Capacity == 5, $"New Game shuttle / rover holds are 10 / 5 (got {s.VehicleCargo.Shuttle.Capacity} / {s.VehicleCargo.Rover.Capacity})");
            Check(s.Cargo.State.version == CargoState.CurrentVersion, "New Game is stamped with the current cargo save version");
            s.Hotbar.ShelveFrom(s.Inventory);
            string shovel = DigTools.All != null && DigTools.All.Length > 0 ? DigTools.All[0].itemId : null;
            if (string.IsNullOrEmpty(shovel)) Check(false, "Default dig tool id is available");
            else
            {
                Check(s.Inventory.Count(shovel) > 0, "New Game owns the default shovel (dev loadout or hotbar)");
                int inPack = 0;
                foreach (var st in s.Inventory.Slots) if (!st.IsEmpty && st.itemId == shovel) inPack++;
                bool onBar = false;
                for (int i = 1; i < Hotbar.Size; i++) if (s.Hotbar.StackAt(i) != null && s.Hotbar.StackAt(i).itemId == shovel) onBar = true;
                Check(onBar, "The shovel stack is stored on the hotbar");
                Check(inPack == 0, "The shovel no longer occupies a backpack slot");
            }

            Section("Restoring a larger save never shrinks");
            var old = new InventorySaveData { capacity = 24 };
            for (int i = 0; i < 24; i++) old.slots.Add(new ItemStack());
            string res = FirstResource(config);
            if (res != null) { old.slots[0].itemId = res; old.slots[0].count = 3; }
            s.Inventory.Restore(old);
            Check(s.Inventory.Capacity == 24, $"Restoring a 24-slot save keeps 24 slots (got {s.Inventory.Capacity})");
            Check(s.Inventory.Slots[23].IsEmpty, "The last slot is empty");
            if (res != null) Check(s.Inventory.Count(res) == 3, "The saved stack is still in the backpack");

            Section("Grown inventories survive save and load");
            s.Inventory.SetCapacity(40);
            if (res != null) s.Inventory.Add(res, 1);
            Check(s.Saves.Save("invcap"), "Save a 40-slot backpack");
            var s2 = new GameSession(config, config.itemRegistry, s.Saves.Storage);
            Check(s2.Saves.TryRead("invcap", out var file, out var err), "Read saved slot " + err);
            s2.Saves.Apply(file);
            Check(s2.Inventory.Capacity == 40, $"Loaded backpack keeps 40 slots (got {s2.Inventory.Capacity})");
            if (res != null) Check(s2.Inventory.Count(res) >= 3, "Loaded resource stack is intact");

            Section("New Test All");
            var t = new GameSession(config, config.itemRegistry, new MemorySaveStorage());
            t.StartNewGame();
            t.ApplyTestAllLoadout();
            Check(t.Inventory.Capacity >= 30 && t.Inventory.Capacity % CargoCapacity.PackColumns == 0, $"Test All backpack is at least the max tier (30) in whole rows (got {t.Inventory.Capacity})");
            Check(t.VehicleCargo.Shuttle.Capacity == 30 && t.VehicleCargo.Rover.Capacity == 20, $"Test All shuttle / rover holds are maxed 30 / 20 (got {t.VehicleCargo.Shuttle.Capacity} / {t.VehicleCargo.Rover.Capacity})");
            Check(t.VehicleCargo.Shuttle.FreeSlots == t.VehicleCargo.Shuttle.Capacity && t.VehicleCargo.Rover.FreeSlots == t.VehicleCargo.Rover.Capacity, "Test All leaves the vehicle holds empty");
            Check(t.Cargo.State.testAll, "Test All flags the save as Test All (the cargo migration never shrinks it)");
            // ShipHold.Upgrade reads XenoarchRuntime.Session for its max level, which only exists in a running game: ship hold maxing is a Play check.
            if (XenoarchRuntime.Session != null) Check(t.UpgradeLevel(GameSession.UpgradeHold) == t.UpgradeMax(GameSession.UpgradeHold), "Test All maxes the ship hold");
            if (!string.IsNullOrEmpty(shovel)) Check(t.Inventory.Count(shovel) > 0, "Test All still grants the shovel");
            if (res != null)
            {
                config.itemRegistry.TryGetItem(res, out var def);
                Check(def != null && t.Inventory.Count(res) >= def.EffectiveMaxStack, "Test All still grants a full resource stack");
            }
            int toolsMissing = 0;
            foreach (var d in config.itemRegistry.Entries)
                if (d != null && (d.category == ItemCategory.Tool || d.category == ItemCategory.Equipment) && t.Inventory.Count(d.Id) <= 0) toolsMissing++;
            Check(toolsMissing == 0, "Test All grants every tool and equipment item (" + toolsMissing + " missing)");

            Section("Cargo migration shrinks an old 29 / 16 / 8 save without losing items");
            var m = new GameSession(config, config.itemRegistry, new MemorySaveStorage());
            m.StartNewGame();
            m.Inventory.Clear();
            m.Inventory.SetCapacity(29);
            string mat = res ?? FirstResource(config);
            if (mat != null)
            {
                m.Inventory.Add(mat, 2);                                  // slot 0 (stays)
                for (int i = 1; i < 29; i++) m.Inventory.TryPlace(new ItemStack(mat, 1), i);   // fill (merges are not forced: place by slot)
            }
            m.VehicleCargo.Shuttle.SetCapacity(16);
            m.VehicleCargo.Rover.SetCapacity(8);
            if (mat != null) { m.VehicleCargo.Shuttle.TryPlace(new ItemStack(mat, 3), 15); m.VehicleCargo.Rover.TryPlace(new ItemStack(mat, 4), 7); }
            int before = mat == null ? 0 : m.Inventory.Count(mat) + m.VehicleCargo.Shuttle.Count(mat) + m.VehicleCargo.Rover.Count(mat) + ShipTotal(m, mat);
            m.Cargo.State.version = 0;                                    // an old save: no cargo.meta
            CargoMigration.OnLoaded(m);
            Check(m.Inventory.Capacity == 10 && m.VehicleCargo.Shuttle.Capacity == 10 && m.VehicleCargo.Rover.Capacity == 5, $"Migration shrinks to 10 / 10 / 5 (got {m.Inventory.Capacity} / {m.VehicleCargo.Shuttle.Capacity} / {m.VehicleCargo.Rover.Capacity})");
            Check(m.Cargo.State.version == CargoState.CurrentVersion, "Migration stamps the current cargo version");
            if (mat != null)
            {
                int after = m.Inventory.Count(mat) + m.VehicleCargo.Shuttle.Count(mat) + m.VehicleCargo.Rover.Count(mat) + ShipTotal(m, mat) + m.Cargo.OverflowCount;
                Check(after == before, $"Migration loses nothing ({before} before, {after} after)");
            }
            int cap = m.Inventory.Capacity;
            CargoMigration.OnLoaded(m);
            Check(m.Inventory.Capacity == cap, "A second load does not migrate again");
        }

        static int ShipTotal(GameSession s, string itemId)
        {
            int n = 0;
            foreach (var h in s.Holds.Values) n += h.Count(itemId);
            return n;
        }

        static string FirstResource(XenoarchConfig config)
        {
            if (config.itemRegistry?.Entries == null) return null;
            foreach (var e in config.itemRegistry.Entries)
                if (e != null && e.category == ItemCategory.Resource && !e.uniqueInstance) return e.Id;
            return null;
        }
    }
}
