using DMI.Xenoarch.Core;
using DMI.Xenoarch.Ship;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Live attitude, altitude, throttle and felt-G samples for the reticle meters
    /// (approved mockups reticle_meters_mockup.png / reticle_meters_highg_mockup.png).
    /// Every value is derived from the current ship pose, velocity and fuel — nothing is fabricated.
    /// </summary>
    public sealed class SpaceFlightMeters
    {
        public const float StandardG = 9.80665f;

        public float PitchDeg { get; private set; }
        public float BankDeg { get; private set; }
        public float GForce { get; private set; }
        /// <summary>Most recent ship G-force sample (0 when no meters are ticking).</summary>
        public static float CurrentGForce { get; private set; }
        public float HighGStrength { get; private set; }
        public float AltitudeM { get; private set; }
        public float BodyDistanceM { get; private set; }
        public float VerticalSpeedMps { get; private set; }
        public float DriftMps { get; private set; }
        public float ForwardAccelMps2 { get; private set; }
        public float Throttle01 { get; private set; }
        public float DeltaVRangeAU { get; private set; }
        public bool NearBody { get; private set; }
        public bool HasBody { get; private set; }
        public bool HighG { get; private set; }
        public string BodyName { get; private set; }
        public string AltText { get; private set; } = SpaceFlightReadout.NA;
        public string VsLabel { get; private set; } = "V/S";
        public string VsText { get; private set; } = SpaceFlightReadout.NA;
        public string ThrText { get; private set; } = "0%";
        public string DvText { get; private set; } = SpaceFlightReadout.NA;
        public string GText { get; private set; } = "0.0 G";

        bool _hasSample;
        Vector3 _prevFelt;
        Vector3 _prevOmegaDeg;
        float _smoothedG;
        int _lastFrame = -1;
        string _lastScene;
        SpaceFlightMode _lastMode = (SpaceFlightMode)(-1);
        bool _lastSublight;
        bool _lastFtl;

        public void Reset()
        {
            _hasSample = false;
            _prevFelt = Vector3.zero;
            _prevOmegaDeg = Vector3.zero;
            _smoothedG = 0f;
            GForce = 0f;
            CurrentGForce = 0f;   // the G-force vision volume reads this static; a hidden HUD must not leave it stuck high
            HighGStrength = 0f;
            HighG = false;
            GText = "0.0 G";
        }

        public void Tick(SpaceFlightDirector d, SpaceFlightSettings s, float dt)
        {
            if (d == null || s == null) { Reset(); return; }

            var p = d.Pilot;
            var o = d.Origin;
            var live = SpaceFlightReadout.Capture();
            Throttle01 = live.throttle01;
            // Stage 1C (GC): rebuilt only when the displayed value changes.
            int thr = Mathf.RoundToInt(Throttle01 * 100f);
            if (_thrTxt.Stale(thr)) _thrTxt.Text = $"{thr}%";
            ThrText = _thrTxt.Text;
            DeltaVRangeAU = RemainingRangeAU(s);
            float au = Mathf.Max(0f, DeltaVRangeAU);
            long auKey = au >= 10f ? DMI.Xenoarch.UI.HudText.Band(3, DMI.Xenoarch.UI.HudText.Q(au, 10))
                : au >= 1f ? DMI.Xenoarch.UI.HudText.Band(2, DMI.Xenoarch.UI.HudText.Q(au, 100))
                : DMI.Xenoarch.UI.HudText.Band(1, DMI.Xenoarch.UI.HudText.Q(au, 1000));
            if (_dvTxt.Stale(auKey)) _dvTxt.Text = FormatAu(DeltaVRangeAU);
            DvText = _dvTxt.Text;

            var q = o != null ? o.FocusRotation : (d != null ? d.ShipRotation : Quaternion.identity);
            var fwd = q * Vector3.forward;
            var right = q * Vector3.right;
            var upShip = q * Vector3.up;

            Vector3 localUp = Vector3.up;
            NearBody = false;
            HasBody = false;
            BodyName = null;
            AltitudeM = 0f;
            BodyDistanceM = 0f;
            VerticalSpeedMps = 0f;

            if (TryNearestBody(d, out var bodyPos, out float radius, out string bodyName, out double dist))
            {
                HasBody = true;
                BodyName = bodyName;
                BodyDistanceM = (float)dist;
                AltitudeM = (float)(dist - radius);
                if (o != null)
                {
                    var radial = (o.Focus - bodyPos).Normalized.ToVector3();
                    if (radial.sqrMagnitude > 1e-8f) localUp = radial.normalized;
                }
                float nearR = Mathf.Max(2f, s.hud.meterNearBodyRadii) * Mathf.Max(1f, radius);
                NearBody = dist <= nearR;
            }

            // Pitch: nose above / below the local horizon. Bank: wing-up vs local vertical.
            PitchDeg = Mathf.Asin(Mathf.Clamp(Vector3.Dot(fwd, localUp), -1f, 1f)) * Mathf.Rad2Deg;
            BankDeg = Mathf.Atan2(Vector3.Dot(right, localUp), Vector3.Dot(upShip, localUp)) * Mathf.Rad2Deg;

            var vel = p != null ? p.Velocity : Vector3.zero;
            VerticalSpeedMps = Vector3.Dot(vel, localUp);
            var lateral = vel - fwd * Vector3.Dot(vel, fwd);
            DriftMps = lateral.magnitude;

            if (NearBody)
            {
                AltText = FormatAltitude(AltitudeM);
                VsLabel = "V/S";
                VsText = FormatSignedRate(VerticalSpeedMps);
            }
            else
            {
                AltText = HasBody ? FormatDistance(BodyDistanceM, s) : SpaceFlightReadout.NA;
                VsLabel = "DRIFT";
                VsText = FormatRate(DriftMps);
            }

            SampleG(d, s, p, q, vel, dt, live);
        }

        void SampleG(SpaceFlightDirector d, SpaceFlightSettings s, SpaceShipPilot p, Quaternion rot, Vector3 velocity, float dt, SpaceFlightReadout live)
        {
            var ftl = ShipFtlSequence.Active;
            bool ftlRunning = ftl != null && ftl.Running;
            var mode = d.Mode;
            bool sublight = p != null && (p.SublightEngaged || p.SublightLevel > 0.02f);
            string scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            int frame = Time.frameCount;

            bool snap = !_hasSample
                || dt < 1e-4f || dt > 0.12f
                || ftlRunning || _lastFtl
                || mode == SpaceFlightMode.FtlSpool || mode == SpaceFlightMode.FtlJump
                || mode == SpaceFlightMode.Parked || mode == SpaceFlightMode.Docking || mode == SpaceFlightMode.Docked
                || _lastMode != mode
                || _lastSublight != sublight
                || !string.Equals(_lastScene, scene, System.StringComparison.Ordinal)
                || frame != _lastFrame + 1 && _lastFrame >= 0
                || p == null || !p.Controlling;

            float ionMax = Mathf.Max(1f, s.ion.maxSpeed);
            float ionCap = ionMax * Mathf.Max(1f, s.ion.boostMultiplier);
            // Ion-capped felt velocity only. Raw sublight (~16.7 km/s) must never enter
            // dv/dt or ω×v — even a 2°/s turn at that speed is hundreds of G.
            Vector3 felt = Vector3.ClampMagnitude(velocity, ionCap * 1.25f);

            _lastFrame = frame;
            _lastScene = scene;
            _lastMode = mode;
            _lastSublight = sublight;
            _lastFtl = ftlRunning;

            if (snap)
            {
                _hasSample = true;
                _prevFelt = felt;
                _prevOmegaDeg = p != null ? p.AngularVelocity : Vector3.zero;
                _smoothedG = 0f;
                GForce = 0f;
                CurrentGForce = 0f;
                HighG = false;
                HighGStrength = 0f;
                GText = "0.0 G";
                ForwardAccelMps2 = 0f;
                return;
            }

            Vector3 aLin = (felt - _prevFelt) / dt;
            if ((felt - _prevFelt).magnitude > ionCap * 0.5f)
            {
                // Teleport-sized step (origin shift leftover, landing handoff). Ignore this sample.
                _prevFelt = felt;
                _prevOmegaDeg = p.AngularVelocity;
                _smoothedG = 0f;
                GForce = 0f;
                CurrentGForce = 0f;
                HighG = false;
                HighGStrength = 0f;
                GText = "0.0 G";
                ForwardAccelMps2 = 0f;
                return;
            }

            ForwardAccelMps2 = Vector3.Dot(aLin, rot * Vector3.forward);

            // Longitudinal / braking: soft-compress so full ion (~60 m/s²) sits around
            // 1.4 G and hard boost/brake tops out near 2.1–2.3 G. Straight flight never HIGH-G.
            const float maxLinearG = 2.3f, linK = 6.2f;
            float linG = maxLinearG * (1f - Mathf.Exp(-(aLin.magnitude / StandardG) / linK));

            // Angular: use pitch/yaw/roll rates (deg/s) plus snap (|dω/dt|), scaled by a
            // bounded 0.45–1.0 speed factor — never multiplied by raw cruise m/s.
            Vector3 omegaDeg = p.AngularVelocity;
            float turnRate = Mathf.Sqrt(omegaDeg.x * omegaDeg.x + omegaDeg.y * omegaDeg.y);
            float rollRate = Mathf.Abs(omegaDeg.z);
            float rollMax = Mathf.Max(30f, s.ion.rollSpeed);
            // Full roll at rollSpeed maps to about the same maneuver as a full 45°/s yaw.
            float rollTerm = rollRate * (45f / rollMax);
            float maneuver = Mathf.Sqrt(turnRate * turnRate + rollTerm * rollTerm);

            Vector3 dOmega = (omegaDeg - _prevOmegaDeg) / Mathf.Max(1e-4f, dt);
            _prevOmegaDeg = omegaDeg;
            float snapG = 1.15f * (1f - Mathf.Exp(-dOmega.magnitude / 220f));

            float speedForFactor = sublight ? ionMax : Mathf.Min(velocity.magnitude, ionCap);
            float speedT = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(speedForFactor / ionMax));
            float speedFactor = Mathf.Lerp(0.45f, 1f, speedT);

            const float maxAngG = 5.5f, angK = 32f;
            float angG = (maxAngG * (1f - Mathf.Exp(-maneuver / angK)) + snapG) * speedFactor;

            float raw = Mathf.Sqrt(linG * linG + angG * angG) * Mathf.Max(0.05f, s.hud.gSensitivity);
            raw = Mathf.Min(raw, s.hud.maxGDisplay);

            // Fast attack on a punchy maneuver, slower decay as the ship levels out.
            float attack = Mathf.Clamp(s.hud.gSmoothTime, 0.08f, 0.22f);
            float decay = Mathf.Max(0.35f, attack * 2.6f);
            float tau = raw >= _smoothedG ? attack : decay;
            float k = 1f - Mathf.Exp(-dt / tau);
            _smoothedG = Mathf.Lerp(_smoothedG, raw, k);
            if (_smoothedG < 0.02f && raw < 0.02f) _smoothedG = 0f;

            _prevFelt = felt;
            _hasSample = true;

            GForce = _smoothedG;
            CurrentGForce = GForce;
            float thresh = Mathf.Max(0.5f, s.hud.highGThreshold);
            float maxG = Mathf.Max(thresh + 0.5f, s.hud.maxGDisplay);
            HighG = GForce >= thresh;
            HighGStrength = HighG ? Mathf.Clamp01((GForce - thresh) / (maxG - thresh)) : 0f;
            if (_gTxt.Stale(DMI.Xenoarch.UI.HudText.Q(GForce, 10))) _gTxt.Text = $"{GForce:0.0} G";
            GText = _gTxt.Text;
        }

        DMI.Xenoarch.UI.HudText _thrTxt, _dvTxt, _gTxt;

        static bool TryNearestBody(SpaceFlightDirector d, out SpaceVector3d pos, out float radius, out string name, out double dist)
        {
            pos = SpaceVector3d.Zero;
            radius = 0f;
            name = null;
            dist = 0.0;
            var o = d != null ? d.Origin : null;
            var b = d != null ? d.Builder : null;
            if (o == null || b == null || b.Bodies == null) return false;

            var focus = o.Focus;
            double best = double.PositiveInfinity;
            bool found = false;
            foreach (var kv in b.Bodies)
            {
                var a = kv.Value;
                if (a == null || a.radius <= 0f) continue;
                if (a.kind != SpaceAnchor.Kind.Body && a.kind != SpaceAnchor.Kind.Star
                    && a.kind != SpaceAnchor.Kind.LandableAsteroid) continue;
                double dlt = SpaceVector3d.Distance(focus, a.position);
                if (dlt < best)
                {
                    best = dlt;
                    pos = a.position;
                    radius = a.radius;
                    name = string.IsNullOrEmpty(a.displayName) ? a.id : a.displayName;
                    dist = dlt;
                    found = true;
                }
            }
            return found;
        }

        static float RemainingRangeAU(SpaceFlightSettings s)
        {
            var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
            if (x == null) return 0f;
            float per = x.FtlFuelPerAU();
            if (per <= 1e-4f) return 0f;
            return Mathf.Max(0f, x.Ship.fuel) / per;
        }

        public static string FormatAltitude(float meters)
        {
            float a = Mathf.Max(0f, meters);
            if (a < 1000f) return $"{a:0} m";
            if (a < 10000f) return $"{a / 1000f:0.00} km";
            if (a < 1000000f) return $"{a / 1000f:0.0} km";
            return $"{a / 1000f:0} km";
        }

        public static string FormatDistance(float meters, SpaceFlightSettings s)
        {
            float au = Mathf.Max(1f, s != null ? s.scale.metersPerAU : 2e6f);
            float a = Mathf.Abs(meters);
            if (a >= au * 0.05f)
            {
                float n = a / au;
                return n >= 10f ? $"{n:0.0} AU" : $"{n:0.00} AU";
            }
            return FormatAltitude(a);
        }

        public static string FormatAu(float au)
        {
            au = Mathf.Max(0f, au);
            if (au >= 10f) return $"{au:0.0} AU";
            if (au >= 1f) return $"{au:0.00} AU";
            return $"{au:0.000} AU";
        }

        public static string FormatSignedRate(float mps)
        {
            string s = FormatRate(Mathf.Abs(mps));
            if (mps < -0.05f) return "\u2212" + s;
            if (mps > 0.05f) return "+" + s;
            return "0.0";
        }

        public static string FormatRate(float mps)
        {
            float a = Mathf.Abs(mps);
            if (a >= 10000f) return $"{a / 1000f:0.0}k";
            if (a >= 100f) return $"{a:0}";
            return $"{a:0.0}";
        }
    }
}
