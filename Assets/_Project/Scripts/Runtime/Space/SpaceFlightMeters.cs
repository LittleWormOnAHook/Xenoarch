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
            _smoothedG = 0f;
            GForce = 0f;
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
            ThrText = $"{Mathf.RoundToInt(Throttle01 * 100f)}%";
            DeltaVRangeAU = RemainingRangeAU(s);
            DvText = FormatAu(DeltaVRangeAU);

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

            float ionCap = Mathf.Max(1f, s.ion.maxSpeed) * Mathf.Max(1f, s.ion.boostMultiplier);
            // Felt velocity: true ion-frame speed. Sublight cruise speeds would otherwise invent
            // absurd centripetal G from tiny turn rates, and FTL/sublight ramps look like snaps.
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
                _smoothedG = 0f;
                GForce = 0f;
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
                _smoothedG = 0f;
                GForce = 0f;
                HighG = false;
                HighGStrength = 0f;
                GText = "0.0 G";
                ForwardAccelMps2 = 0f;
                return;
            }

            Vector3 omegaDeg = p.AngularVelocity;
            // SpaceShipPilot applies local Euler(-pitch, yaw, roll) * dt.
            Vector3 omegaRad = new Vector3(-omegaDeg.x, omegaDeg.y, omegaDeg.z) * Mathf.Deg2Rad;
            Vector3 omegaWorld = rot * omegaRad;
            Vector3 aCent = Vector3.Cross(omegaWorld, felt);
            Vector3 a = aLin + aCent;
            ForwardAccelMps2 = Vector3.Dot(aLin, rot * Vector3.forward);

            float raw = a.magnitude / StandardG * Mathf.Max(0.05f, s.hud.gSensitivity);
            raw = Mathf.Min(raw, s.hud.maxGDisplay * 2f);

            float smooth = Mathf.Max(0.02f, s.hud.gSmoothTime);
            float k = 1f - Mathf.Exp(-dt / smooth);
            _smoothedG = Mathf.Lerp(_smoothedG, raw, k);
            if (_smoothedG < 0.02f && raw < 0.02f) _smoothedG = 0f;

            _prevFelt = felt;
            _hasSample = true;

            GForce = _smoothedG;
            float thresh = Mathf.Max(0.5f, s.hud.highGThreshold);
            float maxG = Mathf.Max(thresh + 0.5f, s.hud.maxGDisplay);
            HighG = GForce >= thresh;
            HighGStrength = HighG ? Mathf.Clamp01((GForce - thresh) / (maxG - thresh)) : 0f;
            GText = $"{GForce:0.0} G";
        }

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
