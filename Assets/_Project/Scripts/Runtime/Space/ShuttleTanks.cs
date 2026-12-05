using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.UI;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Shuttle tanks and condition (Anthony, 4 Dec 2026): a main (flight) tank and a rover reserve tank used only for
    /// Grasshopper Refuel, plus shuttle-local hull / shields. Values live on <see cref="ShuttleMissionState"/> (saved
    /// with the ship). New Game: main starts full, reserve starts at ShuttleFlightSettings.reserveStartFraction (default 0.5).
    /// -1 from older saves (no tank data) still reads as full, so existing playthroughs are not shortened. Dock / return refills main first, then the reserve, 1:1 from
    /// the ship tank. Caps and rates: SpaceFlightSettings.shuttle (and roverRefuel.extremePreset).
    /// </summary>
    public static class ShuttleTanks
    {
        static ExplorationService X => XenoarchRuntime.Session?.Exploration;
        static SpaceFlightSettings Sfs => SpaceFlightSettings.Active;

        static ShuttleMissionState M
        {
            get
            {
                var x = X; if (x == null || x.Ship == null) return null;
                if (x.Ship.shuttleMission == null) x.Ship.shuttleMission = new ShuttleMissionState();
                return x.Ship.shuttleMission;
            }
        }

        public static bool Extreme { get { var s = Sfs; return s != null && s.roverRefuel != null && s.roverRefuel.extremePreset; } }

        public static float MainCapacity
        {
            get { var s = Sfs; if (s == null || s.shuttle == null) return 40f; return Extreme ? s.roverRefuel.extremeMainTank : s.shuttle.mainTankCapacity; }
        }
        public static float ReserveCapacity
        {
            get { var s = Sfs; if (s == null || s.shuttle == null) return 100f; return Extreme ? s.roverRefuel.extremeReserveTank : s.shuttle.reserveTankCapacity; }
        }
        public static float MainBurnPerMinute
        {
            get { var s = Sfs; if (s == null || s.shuttle == null) return 2f; return Extreme ? s.roverRefuel.extremeMainBurnPerMinute : s.shuttle.mainBurnPerMinute; }
        }
        public static float HullCapacity { get { var s = Sfs; return s != null && s.shuttle != null ? Mathf.Max(1f, s.shuttle.hullCapacity) : 100f; } }
        public static float ShieldCapacity { get { var s = Sfs; return s != null && s.shuttle != null ? Mathf.Max(0f, s.shuttle.shieldCapacity) : 100f; } }
        /// <summary>New Game only: starting fill of the rover reserve (0..1). Older saves with unset tanks ignore this and load full.</summary>
        public static float ReserveStartFraction
        {
            get { var s = Sfs; if (s == null || s.shuttle == null) return 0.5f; return Mathf.Clamp01(s.shuttle.reserveStartFraction); }
        }
        /// <summary>HUD / toast threshold (default 0.1). Studio: Ship & Flight / Grasshopper Refuel / lowFuelFraction. Range 0.01..1.</summary>
        public static float LowFuelFraction
        {
            get
            {
                var s = Sfs; var r = s != null ? s.roverRefuel : null;
                return r != null ? Mathf.Clamp(r.lowFuelFraction, 0.01f, 1f) : 0.1f;
            }
        }
        public static bool IsEmpty(float units) => units <= 0.01f;
        public static bool IsLow01(float fuel01) => fuel01 > 0.001f && fuel01 <= LowFuelFraction;
        /// <summary>Weak attitude (RCS) left when the flown tank is empty, so the player can still orient for a landing (t1008u/t1009u). Translational thrust and boost are cut.</summary>
        public const float EmptyAttitudeScale = 0.35f;
        /// <summary>True when the craft currently being flown has an empty propulsion tank (shuttle main, or mothership).</summary>
        public static bool PilotedTankEmpty
        {
            get
            {
                if (ShuttleFlight.IsFlownCraft) return IsEmpty(Main);
                var x = X;
                return x != null && x.Ship != null && IsEmpty(x.Ship.fuel);
            }
        }

        public static float Main
        {
            get { var m = M; if (m == null) return 0f; if (m.mainFuel < 0f) m.mainFuel = MainCapacity; return m.mainFuel = Mathf.Clamp(m.mainFuel, 0f, MainCapacity); }
        }
        public static float Reserve
        {
            get { var m = M; if (m == null) return 0f; if (m.reserveFuel < 0f) m.reserveFuel = ReserveCapacity; return m.reserveFuel = Mathf.Clamp(m.reserveFuel, 0f, ReserveCapacity); }
        }
        public static float Hull { get { var m = M; return m != null ? Mathf.Clamp(HullCapacity - m.hullDamage, 0f, HullCapacity) : HullCapacity; } }
        public static float Shields { get { var m = M; return m != null ? Mathf.Clamp(ShieldCapacity - m.shieldDamage, 0f, ShieldCapacity) : ShieldCapacity; } }

        /// <summary>New Game: main tank full, reserve at <see cref="ReserveStartFraction"/> of capacity (default half). Call from ExplorationService.ResetToNewGame only. Does not run for loaded saves: an unset tank (-1) still becomes full on first read.</summary>
        public static void ApplyNewGameStart(ShuttleMissionState m)
        {
            if (m == null) return;
            m.mainFuel = MainCapacity;
            m.reserveFuel = Mathf.Clamp(ReserveCapacity * ReserveStartFraction, 0f, ReserveCapacity);
        }

        /// <summary>Burns main tank fuel; returns the amount actually burned.</summary>
        public static float BurnMain(float units)
        {
            var m = M; if (m == null || units <= 0f) return 0f;
            float have = Main, u = Mathf.Min(have, units);
            m.mainFuel = have - u;
            return u;
        }

        /// <summary>Adds fuel to the main tank; returns the amount actually added.</summary>
        public static float AddMain(float units)
        {
            var m = M; if (m == null || units <= 0f) return 0f;
            float have = Main, u = Mathf.Min(Mathf.Max(0f, MainCapacity - have), units);
            m.mainFuel = have + u;
            return u;
        }

        /// <summary>Takes fuel from the rover reserve; returns the amount actually taken.</summary>
        public static float TakeReserve(float units)
        {
            var m = M; if (m == null || units <= 0f) return 0f;
            float have = Reserve, u = Mathf.Min(have, units);
            m.reserveFuel = have - u;
            return u;
        }

        /// <summary>Pumps the rover reserve into the main tank. Returns units actually moved.</summary>
        public static float TransferReserveToMain(float units)
        {
            if (units <= 0f) return 0f;
            float room = Mathf.Max(0f, MainCapacity - Main);
            float got = TakeReserve(Mathf.Min(units, room));
            return AddMain(got);
        }

        /// <summary>Dock / return into the ship: main first, then the reserve, 1:1 from the ship tank. Returns units moved.</summary>
        public static float RefillFromShip(string reason, bool toast = true)
        {
            var s = Sfs; var x = X; var m = M;
            if (x == null || x.Ship == null || m == null) return 0f;
            if (s != null && s.shuttle != null && !s.shuttle.refillTanksOnDock) return 0f;
            float main = Main, res = Reserve;
            float toMain = Mathf.Min(Mathf.Max(0f, MainCapacity - main), Mathf.Max(0f, x.Ship.fuel));
            if (toMain > 0.001f) { x.ConsumeFuel(toMain); m.mainFuel = main + toMain; }
            float toRes = Mathf.Min(Mathf.Max(0f, ReserveCapacity - res), Mathf.Max(0f, x.Ship.fuel));
            if (toRes > 0.001f) { x.ConsumeFuel(toRes); m.reserveFuel = res + toRes; }
            float moved = toMain + toRes;
            if (moved > 0.05f)
            {
                Debug.Log($"[ShuttleTanks] refill ({reason}): main +{toMain:0.#} -> {Main:0.#}/{MainCapacity:0}, reserve +{toRes:0.#} -> {Reserve:0.#}/{ReserveCapacity:0}, ship tank {x.Ship.fuel:0.#}");
                if (toast) Toast.Show($"Shuttle tanks topped up from the ship: main {Main:0}/{MainCapacity:0}, reserve {Reserve:0}/{ReserveCapacity:0}.", 3.5f);
            }
            else if (toast && (Main < MainCapacity - 0.05f || Reserve < ReserveCapacity - 0.05f) && x.Ship.fuel <= 0.05f)
                Toast.Show("Ship tank empty: shuttle tanks not refilled.", 3.5f);
            return moved;
        }
    }
}
