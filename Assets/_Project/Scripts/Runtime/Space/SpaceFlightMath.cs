using System;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>Pure helpers for space flight (no scene state), so the editor check can test them.</summary>
    public static class SpaceFlightMath
    {
        /// <summary>Sublight time multiplier for an upgrade tier: base (10×) at tier 0, best (4×) at the last tier, linear between.</summary>
        public static float SublightMultiplier(SpaceFlightSettings s, int tier)
        {
            var sl = s != null ? s.sublight : new SpaceFlightSettings.SublightSettings();
            float worst = Mathf.Max(1f, sl.timeMultiplierBase);
            float best = Mathf.Clamp(sl.timeMultiplierBest, 1f, worst);
            if (sl.upgradeTiers <= 0) return worst;
            float t = Mathf.Clamp01(tier / (float)sl.upgradeTiers);
            return Mathf.Lerp(worst, best, t);
        }

        /// <summary>Sublight travel time = the FTL jump time for the same trip × the tier's multiplier.</summary>
        public static float SublightSeconds(SpaceFlightSettings s, int tier, float ftlJumpSeconds) => Mathf.Max(0f, ftlJumpSeconds) * SublightMultiplier(s, tier);

        public static bool IsLandingPad(string objectName, SpaceFlightSettings s) =>
            !string.IsNullOrEmpty(objectName) && objectName.StartsWith(s.docking.landingPadPrefix, StringComparison.OrdinalIgnoreCase);

        public static bool IsDockPort(string objectName, SpaceFlightSettings s) =>
            !string.IsNullOrEmpty(objectName) && objectName.StartsWith(s.docking.dockPortPrefix, StringComparison.OrdinalIgnoreCase);

        public static bool IsPlayerSpawn(string objectName, SpaceFlightSettings s) =>
            !string.IsNullOrEmpty(objectName) && objectName.StartsWith(s.docking.playerSpawnName, StringComparison.OrdinalIgnoreCase);

        public static bool IsAirlock(string objectName, SpaceFlightSettings s) =>
            !string.IsNullOrEmpty(objectName) && objectName.IndexOf(s.docking.airlockNameContains, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>
        /// Render placement relative to the camera: within <paramref name="impostorDistance"/> the object sits at its true
        /// offset. Beyond, it is pulled in along the same direction to D·(1 + c·ln(d/D)) and scaled by the same factor, so
        /// its direction and apparent angular size are unchanged, far objects keep their depth order (no z-fighting between
        /// a moon and its planet) and float precision stays good. Render distance stays under ~2.5·D for any real distance.
        /// </summary>
        public static void ImpostorPlacement(SpaceVector3d offsetFromCamera, double impostorDistance, out Vector3 renderOffset, out float scaleFactor, double compression = 0.1)
        {
            double d = offsetFromCamera.Magnitude;
            if (d <= impostorDistance || d < 1e-9 || impostorDistance <= 0) { renderOffset = offsetFromCamera.ToVector3(); scaleFactor = 1f; return; }
            double renderDistance = impostorDistance * (1.0 + compression * Math.Log(d / impostorDistance));
            double k = renderDistance / d;
            renderOffset = (offsetFromCamera * k).ToVector3();
            scaleFactor = (float)k;
        }

        /// <summary>Far clip the space camera needs for <see cref="ImpostorPlacement"/> (covers ~1e12 m plus the biggest impostor radius).</summary>
        public static float SpaceCameraFar(double impostorDistance) => (float)(impostorDistance * 5.0);

        /// <summary>True when the focus has drifted far enough from the origin that the world should recentre.</summary>
        public static bool NeedsOriginShift(SpaceVector3d focus, SpaceVector3d origin, double shiftDistance) =>
            (focus - origin).SqrMagnitude > shiftDistance * shiftDistance;

        /// <summary>Stable 32-bit hash (FNV-1a) for seeding per body / station.</summary>
        public static int StableHash(string s)
        {
            unchecked
            {
                uint h = 2166136261;
                if (s != null) foreach (char c in s) { h ^= c; h *= 16777619; }
                return (int)h;
            }
        }
    }
}
