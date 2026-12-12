using System;
using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.Crafting
{
    /// <summary>Crafting-tree branch (append-only: stored nowhere, but keep the order stable for the UI).</summary>
    /// <summary>Crafting tree branches (one tab each in the planned UI). Suit and Refining were added for the M4 scope expansion.</summary>
    public enum CraftBranch { Components, DigTools, Scanners, Navigation, Ship, Rover, Equipment, Suit, Refining }

    /// <summary>One upgrade id: player-facing title, branch and what each level does.</summary>
    public sealed class UpgradeDefinition
    {
        public string id, title;
        public CraftBranch branch;
        /// <summary>Max level when the upgrade's level lives in <see cref="UpgradeStore"/> (Phase 2 M4 ids); 0 = the
        /// game reads the max from its existing data (ship / scanner / rover profiles).</summary>
        public int storedMax;
        /// <summary>Planned upgrade shown in the tree with no gameplay effect yet (ship drives etc.): it can't be crafted ("Coming in a later update").</summary>
        public bool placeholder;
        /// <summary>Effect per level, index 0 = level 1. Missing entries fall back to "Level n".</summary>
        public string[] effects = Array.Empty<string>();
        public string Effect(int level) => level >= 1 && level <= effects.Length ? effects[level - 1] : $"Level {level}";
        public string LevelTitle(int level) => storedMax == 1 || level <= 1 && effects.Length <= 1 ? title : $"{title} {Roman(level)}";
        public static string Roman(int n) => n switch { 1 => "I", 2 => "II", 3 => "III", 4 => "IV", 5 => "V", _ => n.ToString() };
    }

    /// <summary>
    /// Phase 2 M4: every upgrade id the game knows (dig tools, scanners, navigation, FTL efficiency, ship, rover).
    /// Levels of the existing ids stay in ShipState (exploration section, unchanged); the new M4 ids
    /// (<see cref="StoredIds"/>) keep their levels in the new <see cref="UpgradeStore"/> save key "upgrades.levels".
    /// </summary>
    public static class UpgradeCatalog
    {
        public const string NavComputer = "nav.computer", FtlEfficiency = "ftl.efficiency", HeatShield = "module.heat_shield", OuterDrive = "drive.outer_sol";
        public const string SuitCold = "suit.cold", SuitHeat = "suit.heat", SuitFilter = "suit.filter", SuitPressure = "suit.pressure", SuitRadiation = "suit.radiation";
        public const string RoverTires = "rover.tires", RoverMotor = "rover.motor", RoverBrakes = "rover.brakes", RoverSuspension = "rover.suspension", RoverBoost = "rover.boost", RoverHeater = "rover.heater";
        public const string ShipDrive = "ship.drive", ShipShielding = "ship.shielding", RefinerSpeed = "refiner.speed";
        /// <summary>Cargo capacity nodes (levels 0-3; slot counts in <see cref="DMI.Xenoarch.Inventory.CargoCapacity"/>): backpack, shuttle hold, rover hold.</summary>
        public const string PackCapacity = "pack.capacity", ShuttleCargo = "shuttle.cargo", RoverCargo = "rover.cargo";

        /// <summary>In-system hop fuel saved per nav-computer level, interstellar fuel saved per FTL-efficiency level.</summary>
        public const float NavFuelSavingPerLevel = 0.10f, FtlFuelSavingPerLevel = 0.12f;

        static readonly List<UpgradeDefinition> _all = new List<UpgradeDefinition>
        {
            new UpgradeDefinition { id = "sonic.excavator", title = "Sonic Excavator", branch = CraftBranch.DigTools, effects = new[] { "Mk II: faster, wider dig", "Mk III: faster, wider dig", "Mk IV: fastest dig" } },
            new UpgradeDefinition { id = "sonic.brush", title = "Ultrasonic Brush", branch = CraftBranch.DigTools, effects = new[] { "Mk II: cleans faster", "Mk III: cleans faster", "Mk IV: cleans fastest" } },
            new UpgradeDefinition { id = "sonic.burster", title = "Sonic Burster", branch = CraftBranch.DigTools, effects = new[] { "Mk II: bigger burst", "Mk III: bigger burst", "Mk IV: biggest burst" } },
            new UpgradeDefinition { id = "scanner.depth_probe", title = "LiDAR 6", branch = CraftBranch.DigTools, effects = new[] { "Mk II: +50% scan size and depth (16.2 m across, 8.8 m down)", "Mk III: +50% more scan size and depth (24.3 m across, 13.2 m down)" } },
            new UpgradeDefinition { id = "scanner.handheld", title = "Handheld Scanner Range", branch = CraftBranch.Scanners, effects = new[] { "Scan radius 30 to 45 m", "Scan radius 45 to 60 m", "Scan radius 60 to 80 m" } },
            new UpgradeDefinition { id = "scanner.orbital", title = "Orbital Scanner Range", branch = CraftBranch.Scanners, effects = new[] { "Wider orbital coverage", "Wider orbital coverage", "Widest orbital coverage" } },
            new UpgradeDefinition { id = NavComputer, title = "Navigation Computer", branch = CraftBranch.Navigation, storedMax = 3,
                effects = new[] { "In-system hops use 10% less fuel", "In-system hops use 20% less fuel", "In-system hops use 30% less fuel" } },
            new UpgradeDefinition { id = FtlEfficiency, title = "FTL Efficiency", branch = CraftBranch.Navigation, storedMax = 3,
                effects = new[] { "Interstellar jumps use 12% less fuel", "Interstellar jumps use 24% less fuel", "Interstellar jumps use 36% less fuel" } },
            new UpgradeDefinition { id = OuterDrive, title = "Outer-System Drive", branch = CraftBranch.Navigation, storedMax = 1,
                effects = new[] { "Opens travel to the outer Sol system (gate.travel.outer_sol)" } },
            new UpgradeDefinition { id = "ship.hold", title = "Storage Expansion", branch = CraftBranch.Ship, effects = new[] { "More crate slots", "More crate slots", "Most crate slots" } },
            new UpgradeDefinition { id = HeatShield, title = "Heat Shield Module", branch = CraftBranch.Ship, storedMax = 1,
                effects = new[] { "Shuttle can land on volcanic worlds such as Io (gate.land.io)" } },
            new UpgradeDefinition { id = "shuttle.emergency", title = "Emergency Shuttle Beacon", branch = CraftBranch.Ship, effects = new[] { "Call the shuttle from anywhere" } },
            new UpgradeDefinition { id = "rover.fuel_tank", title = "Rover Fuel Tank", branch = CraftBranch.Rover, effects = new[] { "Bigger tank", "Bigger tank", "Biggest tank" } },
            new UpgradeDefinition { id = "rover.fuel_efficiency", title = "Rover Fuel Efficiency", branch = CraftBranch.Rover, effects = new[] { "Uses less fuel", "Uses less fuel", "Uses least fuel" } },
            new UpgradeDefinition { id = "rover.emergency", title = "Emergency Rover Beacon", branch = CraftBranch.Rover, effects = new[] { "Call the rover from anywhere" } },
            // ---- Suit (environmental protection; read by RequirementGates through upgrade levels, see UpgradeEffects.Suit)
            new UpgradeDefinition { id = SuitCold, title = "Cold-Weather Suit", branch = CraftBranch.Suit, storedMax = 3,
                effects = new[] { "Rated to -80 °C (icy moons' day side)", "Rated to -160 °C (Europa, Titan)", "Rated to -240 °C (Triton, Pluto)" } },
            new UpgradeDefinition { id = SuitHeat, title = "Heat-Resistant Suit", branch = CraftBranch.Suit, storedMax = 3,
                effects = new[] { "Rated to +120 °C", "Rated to +250 °C (Io lava plains)", "Rated to +450 °C" } },
            new UpgradeDefinition { id = SuitFilter, title = "Atmosphere Filter", branch = CraftBranch.Suit, storedMax = 2,
                effects = new[] { "Filters toxic atmospheres (methane, sulfur)", "Filters corrosive atmospheres" } },
            new UpgradeDefinition { id = SuitPressure, title = "Pressure Layer", branch = CraftBranch.Suit, storedMax = 2,
                effects = new[] { "Handles dense atmospheres up to 2 bar (Titan)", "Handles up to 10 bar" } },
            new UpgradeDefinition { id = SuitRadiation, title = "Radiation Shielding", branch = CraftBranch.Suit, storedMax = 2,
                effects = new[] { "Shields Jovian radiation (Europa, Ganymede)", "Shields intense radiation (Io)" } },
            // ---- Rover (runtime modifiers on top of RoverPhysicsProfile; the asset itself is never written)
            new UpgradeDefinition { id = RoverTires, title = "Rover Tires", branch = CraftBranch.Rover, storedMax = 3,
                effects = new[] { "All-terrain tires: +15% grip", "Low-pressure regolith tires: +30% grip", "Studded ice tires: +45% grip" } },
            new UpgradeDefinition { id = RoverMotor, title = "Drive Motors", branch = CraftBranch.Rover, storedMax = 3,
                effects = new[] { "+10% acceleration, +8% top speed", "+20% acceleration, +16% top speed", "+30% acceleration, +24% top speed" } },
            new UpgradeDefinition { id = RoverBrakes, title = "Brakes", branch = CraftBranch.Rover, storedMax = 2,
                effects = new[] { "+15% braking", "+30% braking" } },
            new UpgradeDefinition { id = RoverSuspension, title = "Long-Travel Suspension", branch = CraftBranch.Rover, storedMax = 2,
                effects = new[] { "+10% spring and damping", "+20% spring and damping" } },
            new UpgradeDefinition { id = RoverBoost, title = "Boost Injectors", branch = CraftBranch.Rover, storedMax = 2,
                effects = new[] { "+1 s boost, 10% faster recharge", "+2 s boost, 20% faster recharge" } },
            new UpgradeDefinition { id = RoverHeater, title = "Cabin & Battery Heater", branch = CraftBranch.Rover, storedMax = 1,
                effects = new[] { "Rover can drive on cryogenic worlds (gate.rover.cryo)" } },
            // ---- Ship (later milestone: shown in the tree, not craftable yet)
            new UpgradeDefinition { id = ShipDrive, title = "Sublight Drive", branch = CraftBranch.Ship, storedMax = 3, placeholder = true,
                effects = new[] { "Faster in-system travel", "Faster in-system travel", "Fastest in-system travel" } },
            new UpgradeDefinition { id = ShipShielding, title = "Hull Shielding", branch = CraftBranch.Ship, storedMax = 1, placeholder = true,
                effects = new[] { "Survives debris fields and radiation belts" } },
            // ---- Cargo capacity (backpack, shuttle hold, rover hold). Slot counts are whole rows of five (CargoCapacity).
            new UpgradeDefinition { id = PackCapacity, title = "Pack Expansion", branch = CraftBranch.Equipment, storedMax = 3,
                effects = new[] { "Backpack 10 to 15 slots", "Backpack 15 to 20 slots", "Backpack 20 to 30 slots" } },
            new UpgradeDefinition { id = ShuttleCargo, title = "Shuttle Cargo Expansion", branch = CraftBranch.Ship, storedMax = 3,
                effects = new[] { "Shuttle hold 10 to 15 slots", "Shuttle hold 15 to 25 slots", "Shuttle hold 25 to 30 slots" } },
            new UpgradeDefinition { id = RoverCargo, title = "Rover Cargo Expansion", branch = CraftBranch.Rover, storedMax = 3,
                effects = new[] { "Rover hold 5 to 10 slots", "Rover hold 10 to 15 slots", "Rover hold 15 to 20 slots" } },            // ---- Refining
            new UpgradeDefinition { id = RefinerSpeed, title = "Refiner Speed", branch = CraftBranch.Refining, storedMax = 3,
                effects = new[] { "Refining takes 15% less time", "Refining takes 30% less time", "Refining takes 45% less time" } },
        };

        public static IReadOnlyList<UpgradeDefinition> All => _all;
        public static UpgradeDefinition Find(string id) { foreach (var u in _all) if (u.id == id) return u; return null; }
        public static bool IsStored(string id) { var u = Find(id); return u != null && u.storedMax > 0; }
        public static IEnumerable<string> StoredIds { get { foreach (var u in _all) if (u.storedMax > 0) yield return u.id; } }
        public static string Title(string id) => Find(id)?.title ?? id;
        public static bool IsPlaceholder(string id) => Find(id)?.placeholder ?? false;
    }

    [Serializable] public sealed class UpgradeLevelEntry { public string id; public int level; }
    [Serializable] public sealed class UpgradeStoreState { public List<UpgradeLevelEntry> levels = new List<UpgradeLevelEntry>(); }

    /// <summary>Levels of the Phase 2 M4 upgrade ids (save key "upgrades.levels"; new key, no migration).</summary>
    public sealed class UpgradeStore
    {
        public const string Key = "upgrades.levels";
        public UpgradeStoreState State { get; private set; } = new UpgradeStoreState();
        public event Action Changed;

        public UpgradeStore(Save.SaveService saves)
        {
            saves?.Register(new Save.JsonStateSection<UpgradeStoreState>(Key, 21, () => State, s =>
            {
                State = s ?? new UpgradeStoreState();
                if (State.levels == null) State.levels = new List<UpgradeLevelEntry>();
                Changed?.Invoke();
            }));
        }

        public int Level(string id) { foreach (var e in State.levels) if (e != null && e.id == id) return Mathf.Max(0, e.level); return 0; }
        public int Max(string id) => UpgradeCatalog.Find(id)?.storedMax ?? 0;

        public bool Raise(string id)
        {
            if (!UpgradeCatalog.IsStored(id) || Level(id) >= Max(id)) return false;
            foreach (var e in State.levels) if (e != null && e.id == id) { e.level++; Changed?.Invoke(); return true; }
            State.levels.Add(new UpgradeLevelEntry { id = id, level = 1 });
            Changed?.Invoke();
            return true;
        }
    }
}
