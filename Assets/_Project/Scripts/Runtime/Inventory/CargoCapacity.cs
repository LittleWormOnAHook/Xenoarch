using UnityEngine;

namespace DMI.Xenoarch.Inventory
{
    /// <summary>
    /// Slot counts for the three carried holds (backpack, shuttle cargo, rover cargo), by upgrade level, and the grid column
    /// counts the slot UIs draw them with. Every tier is a whole number of rows of its grid, so no hold ever ends in a
    /// half-empty row (Anthony, t1125s4923). Level 0 is a New Game.
    /// Ratios follow the first proposal (pack 10/16/22/29, shuttle 10/16/24/32, rover 5/8/12/16) rounded to full rows of five.
    /// The ship crates keep their own table (ShipDefinition.holdSlotsByLevel 24/36/48/72), drawn six wide so those are full rows too.
    /// </summary>
    public static class CargoCapacity
    {
        /// <summary>Backpack grid columns (Inventory window and the left side of every storage window).</summary>
        public const int PackColumns = 5;
        /// <summary>Shuttle / rover hold grid columns.</summary>
        public const int VehicleColumns = 5;
        /// <summary>Ship crate grid columns (24, 36, 48 and 72 slots are all whole rows of six).</summary>
        public const int ShipColumns = 6;

        public static readonly int[] PackSlotsByLevel = { 10, 15, 20, 30 };
        public static readonly int[] ShuttleSlotsByLevel = { 10, 15, 25, 30 };
        public static readonly int[] RoverSlotsByLevel = { 5, 10, 15, 20 };

        /// <summary>Top upgrade level of the cargo nodes (3 upgrades each).</summary>
        public const int MaxLevel = 3;

        /// <summary>Slots in the backpack before the old fixed-size saves were migrated (used to recognise Test All saves).</summary>
        public const int LegacyPackSlots = 29;

        public static int Pack(int level) => At(PackSlotsByLevel, level);
        public static int Shuttle(int level) => At(ShuttleSlotsByLevel, level);
        public static int Rover(int level) => At(RoverSlotsByLevel, level);

        static int At(int[] t, int level) => t[Mathf.Clamp(level, 0, t.Length - 1)];

        /// <summary>Smallest whole number of rows that holds <paramref name="slots"/>.</summary>
        public static int RoundUpToRows(int slots, int columns) => columns <= 0 ? slots : Mathf.Max(1, (slots + columns - 1) / columns) * columns;
    }
}
