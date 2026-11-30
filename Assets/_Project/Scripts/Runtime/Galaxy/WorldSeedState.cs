using System;
using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>
    /// Per-save world seed, rolled on New Game and stored in the save. Separate from
    /// <see cref="BakedPlanetRegistry"/> galaxySeed. Stable for the life of a save; a new game rolls a new one.
    /// Tony's Moon places its dig site, cache and other POIs from this seed. Game-wide site generation can hook the
    /// same section later without changing the key.
    /// </summary>
    [Serializable]
    public sealed class WorldSeedState
    {
        public const string Key = "world.seed";

        /// <summary>Non-zero integer seed for this playthrough. 0 in a loaded save means "not yet assigned".</summary>
        public int worldSeed;

        public static WorldSeedState Roll()
        {
            int n = UnityEngine.Random.Range(int.MinValue, int.MaxValue);
            if (n == 0) n = 1;
            return new WorldSeedState { worldSeed = n };
        }

        /// <summary>Current save's seed, or 0 if no session is loaded.</summary>
        public static int Current
        {
            get
            {
                var s = DMI.Xenoarch.Core.XenoarchRuntime.Session;
                if (s?.WorldSeed == null) return 0;
                if (s.WorldSeed.worldSeed == 0) s.WorldSeed = Roll();
                return s.WorldSeed.worldSeed;
            }
        }
    }
}
