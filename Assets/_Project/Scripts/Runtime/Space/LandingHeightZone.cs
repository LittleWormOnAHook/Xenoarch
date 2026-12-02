using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Shared landing-height zone used by the AGL elevation popup and by ship handling.
    /// Engages at or below <see cref="ShowAltitudeM"/> (default 5,000 m AGL) over a close-up
    /// landable body, and clears above <see cref="HideAltitudeM"/> (default 5,150 m) or when
    /// the close-up / body is left. One hysteresis latch is shared so the height meter and
    /// the handling damp switch on and off together.
    /// </summary>
    public static class LandingHeightZone
    {
        const float DefaultShowM = 5000f;
        const float DefaultHideSlopM = 150f;
        const float DefaultEaseSeconds = 0.4f;
        const float DefaultTurnScale = 0.45f;
        const float DefaultAccelScale = 0.4f;
        const float DefaultSpeedCapMps = 400f;

        static int _tickFrame = -1;
        static int _blendFrame = -1;
        static float _blendTarget;

        /// <summary>True while the elevation gauge should be on (hysteresis included).</summary>
        public static bool Latched { get; private set; }
        /// <summary>Last successful AGL sample in metres, or +inf when there is no valid surface.</summary>
        public static float AglMeters { get; private set; } = float.PositiveInfinity;
        /// <summary>0 = full space handling, 1 = fully damped at the surface. Smoothed over landingHandleEaseSeconds.</summary>
        public static float HandleBlend { get; private set; }

        public static float ShowAltitudeM
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float m = s != null && s.approachScale != null ? s.approachScale.aglGaugeMaxM : DefaultShowM;
                return Mathf.Max(100f, m);
            }
        }

        public static float HideAltitudeM => ShowAltitudeM + HideSlopM;

        public static float HideSlopM
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float m = s != null && s.approachScale != null ? s.approachScale.aglGaugeHideSlopM : DefaultHideSlopM;
                return Mathf.Max(0f, m);
            }
        }

        /// <summary>Pitch / yaw / roll and 3P stick sensitivity scale (1 at the gauge ceiling, landingTurnScale at 0 m).</summary>
        public static float TurnScale
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float floor = s != null && s.approachScale != null ? s.approachScale.landingTurnScale : DefaultTurnScale;
                return Mathf.Lerp(1f, Mathf.Clamp(floor, 0.05f, 1f), HandleBlend);
            }
        }

        /// <summary>Forward / strafe / vertical acceleration scale (1 at the gauge ceiling, landingAccelScale at 0 m).</summary>
        public static float AccelScale
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float floor = s != null && s.approachScale != null ? s.approachScale.landingAccelScale : DefaultAccelScale;
                return Mathf.Lerp(1f, Mathf.Clamp(floor, 0.05f, 1f), HandleBlend);
            }
        }

        /// <summary>Extra ion speed cap (m/s) while the zone is blending in. 0 = no extra cap.</summary>
        public static float SpeedCap
        {
            get
            {
                if (HandleBlend <= 0.0001f) return 0f;
                var s = SpaceFlightSettings.Active;
                float ionMax = s != null && s.ion != null ? Mathf.Max(1f, s.ion.maxSpeed) : 2000f;
                float floor = DefaultSpeedCapMps;
                if (s != null && s.approachScale != null)
                {
                    floor = s.approachScale.landingSpeedCapMps;
                    floor = Mathf.Min(floor, Mathf.Max(10f, s.approachScale.planetaryCruiseSpeed));
                }
                floor = Mathf.Clamp(floor, 10f, ionMax);
                return Mathf.Lerp(ionMax, floor, HandleBlend);
            }
        }

        /// <summary>Updates the shared latch and handling blend. Safe to call more than once a frame.</summary>
        public static void Tick(float dt)
        {
            int frame = Time.frameCount;
            if (_tickFrame != frame)
            {
                _tickFrame = frame;
                var d = SpaceFlightDirector.Instance;
                bool flying = d != null && d.Pilot != null && d.Pilot.Controlling && d.Mode == SpaceFlightMode.Flying;
                float agl = 0f;
                bool ok = flying && TryAgl(d, out agl);
                AglMeters = ok ? agl : float.PositiveInfinity;
                if (!ok) Latched = false;
                else if (Latched) { if (agl > HideAltitudeM) Latched = false; }
                else if (agl <= ShowAltitudeM) Latched = true;

                _blendTarget = 0f;
                if (Latched && ok)
                    _blendTarget = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(agl / ShowAltitudeM));
            }

            if (_blendFrame == frame) return;
            _blendFrame = frame;
            var settings = SpaceFlightSettings.Active;
            float ease = settings != null && settings.approachScale != null
                ? Mathf.Max(0.05f, settings.approachScale.landingHandleEaseSeconds)
                : DefaultEaseSeconds;
            if (dt <= 0f) HandleBlend = _blendTarget;
            else
            {
                float k = 1f - Mathf.Exp(-dt / ease);
                HandleBlend = Mathf.Lerp(HandleBlend, _blendTarget, k);
                if (Mathf.Abs(HandleBlend - _blendTarget) < 0.0005f) HandleBlend = _blendTarget;
            }
        }

        /// <summary>Altitude in metres above the rendered surface of the nearest close-up landable body.</summary>
        public static bool TryAgl(SpaceFlightDirector d, out float agl)
        {
            agl = float.PositiveInfinity;
            if (d == null || d.Origin == null || d.Builder == null) return false;
            if (TonysMoonApproach.IsClose && d.Builder.Bodies != null && d.Builder.Bodies.TryGetValue(TonysMoonIds.BodyId, out var moon) && moon != null)
            {
                if (TonysMoonLanding.TryAltitude(moon, out agl)) return true;
            }
            // Other close-up landable bodies: radial altitude above the body radius (no heightmap hook).
            SpaceAnchor best = null;
            double bestAlt = double.MaxValue;
            if (d.Builder.Bodies == null) return false;
            foreach (var kv in d.Builder.Bodies)
            {
                var a = kv.Value;
                if (a == null || a.kind != SpaceAnchor.Kind.Body || a.radius <= 0f) continue;
                double alt = (d.Origin.Focus - a.position).Magnitude - a.radius;
                if (alt < -a.radius * 0.5) continue;
                if (alt >= bestAlt) continue;
                bestAlt = alt;
                best = a;
            }
            if (best == null || bestAlt > HideAltitudeM + best.radius * 0.01) return false;
            agl = (float)bestAlt;
            return true;
        }
    }
}
