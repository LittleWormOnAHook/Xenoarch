using System;
using UnityEngine;

namespace DMI.Xenoarch.Crafting
{
    /// <summary>Multipliers the rover applies on top of RoverPhysicsProfile (identity with no upgrades; the asset is never written).</summary>
    public struct RoverModifiers
    {
        public float grip, acceleration, topSpeed, braking, suspension, boostSeconds, boostRecharge;
        public static RoverModifiers Identity => new RoverModifiers { grip = 1f, acceleration = 1f, topSpeed = 1f, braking = 1f, suspension = 1f, boostSeconds = 0f, boostRecharge = 1f };
        public bool IsIdentity => grip == 1f && acceleration == 1f && topSpeed == 1f && braking == 1f && suspension == 1f && boostSeconds == 0f && boostRecharge == 1f;
    }

    /// <summary>Suit protection ratings from the suit upgrades (gates read the upgrade levels; this is for UI and future EVA checks).</summary>
    public struct SuitRatings
    {
        public float minTempC, maxTempC;
        public int filter, pressure, radiation;
    }

    /// <summary>
    /// Phase 2 M4: gameplay effects of the stored upgrades. Rover modifiers are applied by RoverVehicle when its profile is
    /// applied and again on <see cref="Changed"/>; refiner speed scales new refiner jobs; nav / FTL scale fuel (ExplorationService).
    /// </summary>
    public static class UpgradeEffects
    {
        /// <summary>Raised when any stored upgrade level changes (also on load / new game).</summary>
        public static event Action Changed;
        public static void RaiseChanged() => Changed?.Invoke();

        public static readonly float[] SuitColdC = { -20f, -80f, -160f, -240f };
        public static readonly float[] SuitHeatC = { 50f, 120f, 250f, 450f };

        public static RoverModifiers Rover(Func<string, int> level)
        {
            var m = RoverModifiers.Identity;
            if (level == null) return m;
            m.grip = 1f + 0.15f * level(UpgradeCatalog.RoverTires);
            int motor = level(UpgradeCatalog.RoverMotor);
            m.acceleration = 1f + 0.10f * motor;
            m.topSpeed = 1f + 0.08f * motor;
            m.braking = 1f + 0.15f * level(UpgradeCatalog.RoverBrakes);
            m.suspension = 1f + 0.10f * level(UpgradeCatalog.RoverSuspension);
            int boost = level(UpgradeCatalog.RoverBoost);
            m.boostSeconds = boost;
            m.boostRecharge = 1f - 0.10f * boost;
            return m;
        }

        public static SuitRatings Suit(Func<string, int> level)
        {
            int Lv(string id, int max) => level == null ? 0 : Mathf.Clamp(level(id), 0, max);
            return new SuitRatings
            {
                minTempC = SuitColdC[Lv(UpgradeCatalog.SuitCold, 3)],
                maxTempC = SuitHeatC[Lv(UpgradeCatalog.SuitHeat, 3)],
                filter = Lv(UpgradeCatalog.SuitFilter, 2),
                pressure = Lv(UpgradeCatalog.SuitPressure, 2),
                radiation = Lv(UpgradeCatalog.SuitRadiation, 2),
            };
        }

        /// <summary>Refiner job time multiplier (1 = no upgrade).</summary>
        public static float RefineTimeScale(Func<string, int> level) => level == null ? 1f : Mathf.Clamp(1f - 0.15f * level(UpgradeCatalog.RefinerSpeed), 0.4f, 1f);
    }
}
