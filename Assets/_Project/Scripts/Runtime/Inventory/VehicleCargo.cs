using System;
using System.Collections.Generic;
using DMI.Xenoarch.Artifacts;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Crafting;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.Inventory;
using DMI.Xenoarch.Items;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Save;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.UI;
using DMI.Xenoarch.Vehicles;
using UnityEngine;

namespace DMI.Xenoarch.Inventory
{
    /// <summary>
    /// Remote ship send plus shuttle and rover stashes (t302u / t303u). Ship crates can receive items from the surface.
    /// Shuttle and rover holds are usable when the player is nearby (or seated). Sizes come from the cargo upgrade nodes
    /// (<see cref="CargoCapacity"/>: shuttle 10/15/25/30, rover 5/10/15/20, all whole rows of five). Saved under their own keys so
    /// older saves just start with empty vehicle holds. When the backpack is full, loot auto-routes to a vehicle with room
    /// (<see cref="AutoRoute"/>: seated one first, then the closer, then the shuttle).
    /// </summary>
    public sealed class VehicleCargo
    {
        /// <summary>New Game sizes (level 0 of the cargo nodes).</summary>
        public static int ShuttleSlots => CargoCapacity.Shuttle(0);
        public static int RoverSlots => CargoCapacity.Rover(0);
        public const float NearbyRange = 12f;
        public const string ShuttleKey = "shuttle.hold";
        public const string RoverKey = "rover.hold";

        public InventoryModel Shuttle { get; }
        public InventoryModel Rover { get; }

        static VehicleCargo _current;
        public static VehicleCargo Current => _current ?? XenoarchRuntime.Session?.VehicleCargo;

        public VehicleCargo(IItemLookup items)
        {
            Shuttle = new InventoryModel(items, ShuttleSlots);
            Rover = new InventoryModel(items, RoverSlots);
        }

        public void Bind(GameSession session)
        {
            _current = this;
            session.Saves.Register(new Section(ShuttleKey, 31, Shuttle, ShuttleSlots, () => CargoCapacity.Shuttle(session.UpgradeLevel(UpgradeCatalog.ShuttleCargo))));
            session.Saves.Register(new Section(RoverKey, 31, Rover, RoverSlots, () => CargoCapacity.Rover(session.UpgradeLevel(UpgradeCatalog.RoverCargo))));
            var guard = session.Inventory.CanBulkRemoveInstance;
            if (guard != null)
            {
                Shuttle.CanBulkRemoveInstance = guard;
                Rover.CanBulkRemoveInstance = guard;
            }
        }

        public static bool OwnsInstance(GameSession s, string instanceId)
        {
            if (s?.VehicleCargo == null || string.IsNullOrEmpty(instanceId)) return false;
            return s.VehicleCargo.Shuttle.ContainsInstance(instanceId) || s.VehicleCargo.Rover.ContainsInstance(instanceId);
        }

        public static bool ShuttleNearby() => Near(ShuttleTransform());
        public static bool RoverNearby() => Near(RoverTransform());

        public static Transform ShuttleTransform()
        {
            var sh = ShuttleDirector.Instance?.Shuttle;
            return sh != null && sh.activeInHierarchy ? sh.transform : null;
        }

        public static Transform RoverTransform()
        {
            var r = RoverDirector.Instance?.Current;
            return r != null && r.isActiveAndEnabled ? r.transform : null;
        }

        static bool Near(Transform t)
        {
            if (t == null) return false;
            var rig = PlayerRigLocator.Find();
            if (rig == null || rig.Root == null) return false;
            return Vector3.Distance(rig.Root.position, t.position) <= NearbyRange;
        }

        /// <summary>Ship first (always, remote), then nearby shuttle, then nearby rover, each only if it can take the stack.</summary>
        public static List<CargoDest> Destinations(ItemStack stack, InventoryModel alreadyIn = null)
        {
            var list = new List<CargoDest>();
            var s = XenoarchRuntime.Session;
            if (s == null || stack == null || stack.IsEmpty) return list;
            s.Items.TryGetItem(stack.itemId, out var def);

            InventoryModel ship = BestShipHold(s, def, stack);
            if (ship != null && ship != alreadyIn)
                list.Add(new CargoDest { Id = "ship", Label = "Send to ship", Inventory = ship });

            var cargo = s.VehicleCargo;
            if (cargo != null)
            {
                if (ShuttleNearby() && cargo.Shuttle != alreadyIn && CanTake(cargo.Shuttle, stack, def))
                    list.Add(new CargoDest { Id = "shuttle", Label = "Stash in shuttle", Inventory = cargo.Shuttle });
                if (RoverNearby() && cargo.Rover != alreadyIn && CanTake(cargo.Rover, stack, def))
                    list.Add(new CargoDest { Id = "rover", Label = "Stash in rover", Inventory = cargo.Rover });
            }
            return list;
        }

        /// <summary>True when <paramref name="inv"/> has a free slot (or, for a plain stack, a partly filled stack to merge into).</summary>
        public static bool HasRoomFor(InventoryModel inv, ItemStack stack, ItemDefinition def)
        {
            if (inv == null || stack == null || stack.IsEmpty) return false;
            if (inv.FreeSlots > 0) return true;
            return string.IsNullOrEmpty(stack.instanceId) && CanMerge(inv, stack, def);
        }

        /// <summary>Room check plus the artifact move gate (an artifact that may not ride in a vehicle is not offered one).</summary>
        static bool CanTake(InventoryModel inv, ItemStack stack, ItemDefinition def)
        {
            if (!HasRoomFor(inv, stack, def)) return false;
            if (string.IsNullOrEmpty(stack.instanceId)) return true;
            var session = XenoarchRuntime.Session;
            var art = session?.Artifacts?.Get(stack.instanceId);
            if (art == null) return true;
            return !session.Artifacts.Check(art, ArtifactAction.MoveToRoverCargo).IsBlocked;
        }

        /// <summary>
        /// Vehicle holds that can take the stack right now, in auto-route order (Anthony, t1125s4923): the vehicle the player is seated in first,
        /// then whichever nearby vehicle is closer, with the shuttle ahead of the rover on a tie. A vehicle counts as nearby inside
        /// <see cref="NearbyRange"/> metres or while seated in it.
        /// </summary>
        public static List<CargoDest> NearbyVehicles(ItemStack stack, InventoryModel alreadyIn = null)
        {
            var list = new List<CargoDest>();
            var s = XenoarchRuntime.Session;
            var cargo = s?.VehicleCargo;
            if (cargo == null || stack == null || stack.IsEmpty) return list;
            s.Items.TryGetItem(stack.itemId, out var def);

            var rig = PlayerRigLocator.Find();
            Vector3? at = rig != null && rig.Root != null ? rig.Root.position : (Vector3?)null;
            var cand = new List<(CargoDest d, int seated, float dist, int order)>();

            bool roverSeated = RoverVehicle.AnySeated;
            var rt = RoverTransform();
            if (cargo.Rover != alreadyIn && (roverSeated || Near(rt)) && CanTake(cargo.Rover, stack, def))
                cand.Add((new CargoDest { Id = "rover", Label = "Stash in rover", Inventory = cargo.Rover }, roverSeated ? 0 : 1, Dist(at, rt), 1));

            bool shuttleSeated = DMI.Xenoarch.SpaceFlight.ShuttleFlight.IsFlownCraft;
            var st = ShuttleTransform();
            if (cargo.Shuttle != alreadyIn && (shuttleSeated || Near(st)) && CanTake(cargo.Shuttle, stack, def))
                cand.Add((new CargoDest { Id = "shuttle", Label = "Stash in shuttle", Inventory = cargo.Shuttle }, shuttleSeated ? 0 : 1, Dist(at, st), 0));

            cand.Sort((a, b) =>
            {
                int c = a.seated.CompareTo(b.seated);
                if (c != 0) return c;
                c = a.dist.CompareTo(b.dist);
                return Mathf.Abs(a.dist - b.dist) < 0.01f ? a.order.CompareTo(b.order) : c;
            });
            foreach (var entry in cand) list.Add(entry.d);
            return list;
        }

        static float Dist(Vector3? at, Transform t) => at.HasValue && t != null ? Vector3.Distance(at.Value, t.position) : 0f;

        /// <summary>
        /// Moves as much of a world / leftover stack as fits into the nearby vehicle holds (see <see cref="NearbyVehicles"/> order).
        /// Returns how many moved (0 = no vehicle with room); <paramref name="where"/> names the vehicle(s) used ("rover", "shuttle", "rover and shuttle").
        /// </summary>
        public static int AutoRoute(ItemStack stack, out string where)
        {
            where = null;
            if (stack == null || stack.IsEmpty) return 0;
            var cur = stack.Clone();
            int total = 0;
            var used = new List<string>();
            foreach (var d in NearbyVehicles(cur))
            {
                int moved = Send(null, d.Inventory, cur, fromWorld: true);
                if (moved <= 0) continue;
                total += moved;
                used.Add(d.Id);
                if (!string.IsNullOrEmpty(cur.instanceId)) break;
                cur.count -= moved;
                if (cur.count <= 0) break;
            }
            if (used.Count > 0) where = string.Join(" and ", used);
            return total;
        }

        /// <summary>First vehicle hold (auto-route order) with room for <paramref name="stack"/> that also passes <paramref name="fits"/>; null if none.</summary>
        public static CargoDest AutoDest(ItemStack stack, Func<InventoryModel, bool> fits = null)
        {
            foreach (var d in NearbyVehicles(stack))
                if (fits == null || fits(d.Inventory)) return d;
            return null;
        }
        public static InventoryModel BestShipHold(GameSession s, ItemDefinition def, ItemStack stack)
        {
            if (s == null) return null;
            foreach (var role in new[] { StorageRole.General, StorageRole.Equipment, StorageRole.Artifacts })
            {
                if (!s.Holds.TryGetValue(role, out var h) || h == null) continue;
                if (def != null && !ShipHold.Accepts(role, def.category)) continue;
                if (!string.IsNullOrEmpty(stack?.instanceId))
                {
                    if (h.FreeSlots > 0) return h;
                }
                else if (h.FreeSlots > 0 || (stack != null && CanMerge(h, stack, def)))
                    return h;
            }
            return null;
        }

        static bool CanMerge(InventoryModel inv, ItemStack stack, ItemDefinition def)
        {
            if (inv == null || stack == null || def == null || !def.IsStackable) return false;
            int max = def.EffectiveMaxStack;
            foreach (var o in inv.Slots)
                if (!o.IsEmpty && o.itemId == stack.itemId && o.SameMeta(stack) && o.count < max) return true;
            return false;
        }

        /// <summary>Move as much of the stack as will fit. Returns how many moved. Uses artifact-accessible move gates.</summary>
        public static int Send(InventoryModel from, InventoryModel to, ItemStack stack, bool fromWorld = false)
        {
            if (stack == null || stack.IsEmpty || to == null) return 0;
            var session = XenoarchRuntime.Session;
            if (!string.IsNullOrEmpty(stack.instanceId))
            {
                var art = session?.Artifacts.Get(stack.instanceId);
                if (art != null)
                {
                    bool toShip = session.Holds != null && session.Holds.ContainsValue(to);
                    var action = toShip ? ArtifactAction.MoveToShipStorage : ArtifactAction.MoveToRoverCargo;
                    var gate = session.Artifacts.Check(art, action);
                    if (gate.IsBlocked) { Toast.Show(gate.Message, 5f); return 0; }
                }
                if (to.FreeSlots <= 0) return 0;
                if (!fromWorld)
                {
                    if (from == null || !from.RemoveInstance(stack.instanceId)) return 0;
                    if (!to.AddInstance(stack.itemId, stack.instanceId))
                    {
                        if (!from.AddInstance(stack.itemId, stack.instanceId))
                            session?.Recovery.Ensure("vehicle-cargo");
                        return 0;
                    }
                }
                else if (!to.AddInstance(stack.itemId, stack.instanceId)) return 0;
                return 1;
            }

            int n = stack.count;
            int left = to.Add(stack.itemId, n, stack.originBodyId, stack.originSiteId, stack.grade);
            int moved = n - left;
            if (moved > 0 && !fromWorld && from != null) from.Remove(stack.itemId, moved);
            return moved;
        }

        public static int SendToShip(InventoryModel from, ItemStack stack, bool fromWorld = false)
        {
            var s = XenoarchRuntime.Session;
            s.Items.TryGetItem(stack.itemId, out var def);
            var dest = BestShipHold(s, def, stack);
            if (dest == null) return 0;
            return Send(from, dest, stack, fromWorld);
        }

        public sealed class CargoDest
        {
            public string Id;
            public string Label;
            public InventoryModel Inventory;
        }

        sealed class Section : ISaveSection
        {
            readonly InventoryModel _hold; readonly int _slots; readonly Func<int> _current;
            public string Key { get; }
            public int RestoreOrder { get; }
            /// <param name="slots">New Game size.</param><param name="current">Size for the owned upgrade level (upgrades restore first, order 21).</param>
            public Section(string key, int order, InventoryModel hold, int slots, Func<int> current)
            { Key = key; RestoreOrder = order; _hold = hold; _slots = slots; _current = current; }
            public string CaptureJson() => JsonUtility.ToJson(_hold.Capture());
            public void RestoreJson(string json)
            {
                _hold.SetCapacity(_current != null ? Mathf.Max(_slots, _current()) : _slots);
                if (!string.IsNullOrEmpty(json))
                    _hold.Restore(JsonUtility.FromJson<InventorySaveData>(json));
            }
            public void ResetToNewGame() { _hold.Clear(); _hold.SetCapacity(_slots); }
        }
    }
}
