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

        // ---------------------------------------------------------------- F3 sublight / docking math

        /// <summary>Gold-route cruise speed (m/s): the trip takes the FTL jump time × the sublight multiplier.</summary>
        public static float SublightCruiseSpeed(double distanceM, float ftlJumpSeconds, float multiplier) =>
            (float)(distanceM / Math.Max(1.0, Math.Max(0.1, ftlJumpSeconds) * Math.Max(1f, multiplier)));

        /// <summary>Distance covered while ramping down from v to v0 over decelSeconds on a log (exponential) speed ramp.</summary>
        public static double SublightStopDistance(double v, double v0, double decelSeconds)
        {
            v0 = Math.Max(1e-3, v0);
            if (v <= v0 * 1.0001) return v0 * decelSeconds;
            return decelSeconds * (v - v0) / Math.Log(v / v0);
        }

        /// <summary>
        /// True when <paramref name="start"/> is already inside the sphere, or the segment start→end
        /// first enters it. <paramref name="tHit"/> is 0..1 along the segment. <paramref name="hit"/>
        /// lies on the sphere surface (radial projection when starting inside).
        /// </summary>
        public static bool SegmentHitsSphere(SpaceVector3d start, SpaceVector3d end, SpaceVector3d center, double radius, out double tHit, out SpaceVector3d hit)
        {
            tHit = 0.0;
            hit = start;
            radius = Math.Max(0.0, radius);
            var oc = start - center;
            double r2 = radius * radius;
            double c0 = oc.SqrMagnitude;
            if (c0 <= r2)
            {
                double m = Math.Sqrt(c0);
                hit = m > 1e-8 ? center + oc * (radius / m) : center + new SpaceVector3d(0.0, radius, 0.0);
                return true;
            }
            var d = end - start;
            double A = d.SqrMagnitude;
            if (A < 1e-16) return false;
            double B = 2.0 * SpaceVector3d.Dot(oc, d);
            double C = c0 - r2;
            double disc = B * B - 4.0 * A * C;
            if (disc < 0.0) return false;
            double sqrt = Math.Sqrt(disc);
            double inv = 0.5 / A;
            double t1 = (-B - sqrt) * inv;
            double t2 = (-B + sqrt) * inv;
            double t;
            if (t1 >= 0.0 && t1 <= 1.0) t = t1;
            else if (t2 >= 0.0 && t2 <= 1.0) t = t2;
            else return false;
            tHit = t;
            hit = start + d * t;
            var hc = hit - center;
            double hm = hc.Magnitude;
            if (hm > 1e-8) hit = center + hc * (radius / hm);
            return true;
        }

        /// <summary>Log-space speed blend (ion → cruise) for a 0..1 ramp.</summary>
        public static float LogLerp(float v0, float v1, float t)
        {
            v0 = Mathf.Max(0.001f, v0); v1 = Mathf.Max(v0, v1);
            return Mathf.Exp(Mathf.Lerp(Mathf.Log(v0), Mathf.Log(v1), Mathf.Clamp01(t)));
        }

        /// <summary>Sideways dock: ship pose beside a port. <paramref name="outward"/> points away from the station,
        /// <paramref name="up"/> is the station's up. The chosen side of the ship faces the port, gap = half width + clearance.</summary>
        public static void PortDockPose(Vector3 port, Vector3 outward, Vector3 up, float halfWidth, float clearance, bool rightSide,
            out Vector3 position, out Quaternion rotation)
        {
            up = up.sqrMagnitude > 1e-6f ? up.normalized : Vector3.up;
            outward = Vector3.ProjectOnPlane(outward, up);
            if (outward.sqrMagnitude < 1e-6f) outward = Vector3.ProjectOnPlane(Vector3.forward, up);
            if (outward.sqrMagnitude < 1e-6f) outward = Vector3.ProjectOnPlane(Vector3.right, up);
            outward.Normalize();
            var shipRight = rightSide ? -outward : outward;
            var fwd = Vector3.Cross(shipRight, up);
            rotation = Quaternion.LookRotation(fwd, up);
            position = port + outward * (Mathf.Max(0f, halfWidth) + Mathf.Max(0f, clearance));
        }

        /// <summary>Pad landing: belly on the pad, keeping the current heading where possible.</summary>
        public static void PadLandPose(Vector3 pad, Vector3 up, Vector3 currentForward, float bottomOffset, float clearance,
            out Vector3 position, out Quaternion rotation)
        {
            up = up.sqrMagnitude > 1e-6f ? up.normalized : Vector3.up;
            var fwd = Vector3.ProjectOnPlane(currentForward, up);
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.ProjectOnPlane(Vector3.forward, up);
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.ProjectOnPlane(Vector3.right, up);
            rotation = Quaternion.LookRotation(fwd.normalized, up);
            position = pad + up * (Mathf.Max(0f, bottomOffset) + Mathf.Max(0f, clearance));
        }
    }
}
