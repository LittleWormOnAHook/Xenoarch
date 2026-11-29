using DMI.Xenoarch.Core;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// F2: ion flight and the two flight cameras.
    /// Seated in a cockpit chair, press R (keys.takeControls) to take the controls; R again hands them back (the ship
    /// holds position, flight assist brings it to rest). While flying:
    ///  W/S forward / reverse thrust, A/D turn (yaw), Q/E strafe, Space/Ctrl up/down, optional pitch/roll keys.
    ///  V toggles 1P cockpit ⇄ 3P chase (remembered). 1P: the mouse only looks around the cockpit, it never steers.
    ///  3P: hold RMB to steer toward the mouse (virtual stick with deadzone); with RMB released the mouse orbits the
    ///  camera around the ship and it eases back behind after a moment. Mouse wheel: 4 zoom steps.
    /// Starfield-style feel: thrust and turn rates spool smoothly, flight assist bleeds off drift on every axis without
    /// input, top speed is clamped per axis, the 3P camera lags in rotation, kicks FOV with speed, and the ship model
    /// banks into turns. Motion is integrated in double precision on the floating origin's focus. The ion drive is free.
    /// No physics collisions yet: the ship is only kept out of planets, moons and the star.
    /// </summary>
    [DefaultExecutionOrder(150)]
    public sealed class SpaceShipPilot : MonoBehaviour
    {
        const string ThirdPersonPref = "xa.space.thirdPerson";
        const string ZoomPref = "xa.space.zoomStep";

        public bool Controlling { get; private set; }
        public static bool ThirdPerson { get => PlayerPrefs.GetInt(ThirdPersonPref, 0) == 1; set { PlayerPrefs.SetInt(ThirdPersonPref, value ? 1 : 0); PlayerPrefs.Save(); } }

        /// <summary>World-frame velocity (m/s) in system space.</summary>
        public Vector3 Velocity { get; private set; }
        public float Speed => Velocity.magnitude;
        /// <summary>Signed forward speed (m/s).</summary>
        public float ForwardSpeed { get; private set; }
        /// <summary>Smoothed thrust per local axis (x strafe, y vertical, z forward), -1..1.</summary>
        public Vector3 Thrust { get; private set; }
        /// <summary>Angular velocity (deg/s): x pitch (+ up), y yaw (+ right), z roll (+ left).</summary>
        public Vector3 AngularVelocity { get; private set; }

        Vector2 _stick;           // 3P RMB virtual stick, -1..1
        Vector2 _orbit;           // 3P free-look offsets (deg): x yaw, y pitch
        float _lastOrbitInput;
        int _zoomStep = -1;
        float _zoomDistance, _zoomVel, _lastScroll;
        Quaternion _camRot = Quaternion.identity;
        bool _camInit;
        float _fov;
        bool _lastThirdPerson;

        static SpaceFlightSettings S => SpaceFlightSettings.Active;
        static SpaceFlightDirector D => SpaceFlightDirector.Instance;

        public void ResetMotion()
        {
            Velocity = Vector3.zero; Thrust = Vector3.zero; AngularVelocity = Vector3.zero;
            _stick = Vector2.zero; _orbit = Vector2.zero; _camInit = false;
        }

        // ---------------------------------------------------------------- controls on / off

        bool CanFly()
        {
            var session = XenoarchRuntime.Session;
            if (session == null || !session.AboardShip || !S.general.enabled) return false;
            var seat = CockpitSeat.Occupied;
            if (seat == null || seat.Transitioning) return false;
            var ftl = ShipFtlSequence.Active;
            if (ftl != null && ftl.Running) return false;
            return true;
        }

        public void TakeControls()
        {
            if (Controlling || !CanFly() || D == null) return;
            Controlling = true;
            UIState.FlightInputCaptured = true;
            D.SetMode(SpaceFlightMode.Flying);
            D.SetDrive(SpaceDrive.Ion);
            _camInit = false;
            if (S.general.verboseLog) Debug.Log("[Space] Pilot took the controls");
        }

        public void ReleaseControls()
        {
            if (!Controlling) return;
            Controlling = false;
            UIState.FlightInputCaptured = false;
            if (D != null)
            {
                if (D.Mode == SpaceFlightMode.Flying) D.SetMode(SpaceFlightMode.Parked);
                if (D.CameraRig != null) D.CameraRig.SetThirdPerson(false);
                if (D.Builder != null) D.Builder.ShowShipModel(false);
            }
            InteractionPromptHud.IdlePrompt = null;
            if (S.general.verboseLog) Debug.Log("[Space] Pilot left the controls");
        }

        void OnDisable() { if (Controlling) ReleaseControls(); }

        // ---------------------------------------------------------------- input + simulation

        static bool Held(Keyboard kb, Key k) => k != Key.None && kb[k].isPressed;
        static bool Pressed(Keyboard kb, Key k) => k != Key.None && kb[k].wasPressedThisFrame;
        static float Axis(Keyboard kb, Key neg, Key pos) => (Held(kb, pos) ? 1f : 0f) - (Held(kb, neg) ? 1f : 0f);

        void Update()
        {
            var s = S;
            var kb = Keyboard.current;
            bool blocked = UIState.BlocksGameplay || UIState.ConsoleCursor;

            if (Controlling && !CanFly()) ReleaseControls();
            if (kb != null && !blocked && CanFly() && Pressed(kb, s.keys.takeControls))
            {
                if (Controlling) ReleaseControls(); else TakeControls();
            }

            var d = D;
            var o = d != null ? d.Origin : null;
            if (o == null || d.Builder == null) return;
            var x = XenoarchRuntime.Session?.Exploration;
            bool free = x != null && x.Ship.hasSpacePose;
            if (!Controlling && !free && Velocity.sqrMagnitude < 1e-4f) return;   // parked at a body: nothing to simulate

            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            var ion = s.ion;
            var cam = s.cameras;

            // ---- input
            Vector3 thrustIn = Vector3.zero, turnIn = Vector3.zero;
            bool input = Controlling && kb != null && !blocked;
            bool third = Controlling && ThirdPerson;
            var mouse = Mouse.current;
            if (input)
            {
                var k = s.keys;
                thrustIn = new Vector3(Axis(kb, k.strafeLeft, k.strafeRight), Axis(kb, k.moveDown, k.moveUp), Axis(kb, k.thrustReverse, k.thrustForward));
                turnIn = new Vector3(Axis(kb, k.pitchDown, k.pitchUp), Axis(kb, k.turnLeft, k.turnRight), Axis(kb, k.rollRight, k.rollLeft));
                if (Pressed(kb, k.toggleView)) ThirdPerson = !ThirdPerson;
                third = ThirdPerson;

                bool rmb = mouse != null && mouse.rightButton.isPressed;
                if (third && rmb)
                {
                    // 3P RMB steering: mouse pushes a virtual stick; outside the deadzone it commands pitch / yaw rate.
                    var md = mouse.delta.ReadValue();
                    _stick = Vector2.ClampMagnitude(_stick + md * cam.rmbStickPerCount * cam.rmbSteerSensitivity, 1f);
                    float m = _stick.magnitude, dz = cam.rmbSteerDeadzone;
                    var eff = m > dz ? _stick / m * ((m - dz) / Mathf.Max(0.0001f, 1f - dz)) : Vector2.zero;
                    turnIn.y = Mathf.Clamp(turnIn.y + eff.x, -1f, 1f);
                    turnIn.x = Mathf.Clamp(turnIn.x + eff.y * (cam.invertY ? -1f : 1f), -1f, 1f);
                }
                else
                {
                    _stick = Vector2.Lerp(_stick, Vector2.zero, 1f - Mathf.Exp(-dt * 10f));
                    if (third && mouse != null)
                    {
                        var md = mouse.delta.ReadValue();
                        if (md.sqrMagnitude > 0.01f) _lastOrbitInput = Time.unscaledTime;
                        _orbit.x = Mathf.Repeat(_orbit.x + md.x * cam.orbitSensitivity + 180f, 360f) - 180f;
                        _orbit.y = Mathf.Clamp(_orbit.y - md.y * cam.orbitSensitivity * (cam.invertY ? -1f : 1f), -80f, 80f);
                    }
                }
                if (third && mouse != null) HandleZoom(mouse.scroll.ReadValue().y, cam);
            }

            // ---- spool thrust / turn (smooth, AAA feel)
            float kT = ion.thrustResponse > 0f ? 1f - Mathf.Exp(-dt / ion.thrustResponse) : 1f;
            Thrust = Vector3.Lerp(Thrust, thrustIn, kT);
            var targetAng = new Vector3(turnIn.x * ion.pitchRate, turnIn.y * ion.yawRate, turnIn.z * ion.rollRate);
            float kR = ion.turnResponse > 0f ? 1f - Mathf.Exp(-dt / ion.turnResponse) : 1f;
            AngularVelocity = Vector3.Lerp(AngularVelocity, targetAng, kR);

            var rot = o.FocusRotation;
            rot = rot * Quaternion.Euler(-AngularVelocity.x * dt, AngularVelocity.y * dt, AngularVelocity.z * dt);
            rot = Quaternion.Normalize(rot);

            // ---- linear: thrust in ship space, flight assist per idle axis, per-axis speed clamp
            var local = Quaternion.Inverse(rot) * Velocity;
            var acc = new Vector3(Thrust.x * ion.strafeAcceleration, Thrust.y * ion.verticalAcceleration,
                Thrust.z >= 0f ? Thrust.z * ion.acceleration : Thrust.z * ion.acceleration * ion.reverseFraction);
            local += acc * dt;
            if (ion.flightAssist || !Controlling)
            {
                float damp = Mathf.Exp(-Mathf.Max(ion.assistDamping, Controlling ? 0f : 0.5f) * dt);
                if (Mathf.Abs(thrustIn.x) < 0.01f) local.x *= damp;
                if (Mathf.Abs(thrustIn.y) < 0.01f) local.y *= damp;
                if (Mathf.Abs(thrustIn.z) < 0.01f) local.z *= damp;
                if (local.sqrMagnitude < 0.0004f) local = Vector3.zero;
            }
            float side = ion.maxSpeed * ion.strafeMaxFraction;
            local.x = Mathf.Clamp(local.x, -side, side);
            local.y = Mathf.Clamp(local.y, -side, side);
            local.z = Mathf.Clamp(local.z, -ion.maxSpeed * ion.reverseMaxFraction, ion.maxSpeed);
            ForwardSpeed = local.z;
            Velocity = rot * local;

            var pos = o.Focus + SpaceVector3d.From(Velocity) * dt;
            pos = KeepOutOfBodies(pos, d.Builder, ion.bodyClearanceRadii);
            o.Focus = pos;
            o.FocusRotation = rot;
            d.StoreShipPose();
        }

        /// <summary>No crashes yet (shields and hazards come later): push the ship out of any planet, moon or star sphere
        /// and drop the inward part of its velocity.</summary>
        SpaceVector3d KeepOutOfBodies(SpaceVector3d pos, SpaceSystemBuilder b, float clearance)
        {
            foreach (var kv in b.Bodies)
            {
                var a = kv.Value;
                if (a == null || (a.kind != SpaceAnchor.Kind.Body && a.kind != SpaceAnchor.Kind.Star) || a.radius <= 0f) continue;
                var off = pos - a.position;
                double min = a.radius * clearance + 5.0, dist = off.Magnitude;
                if (dist >= min || dist < 1e-6) continue;
                var n = off / dist;
                pos = a.position + n * min;
                var nv = n.ToVector3();
                float inward = Vector3.Dot(Velocity, nv);
                if (inward < 0f) Velocity -= nv * inward;
            }
            return pos;
        }

        void HandleZoom(float scroll, SpaceFlightSettings.CameraSettings cam)
        {
            var steps = cam.thirdPersonZoomSteps;
            if (steps == null || steps.Length == 0) return;
            if (_zoomStep < 0) _zoomStep = Mathf.Clamp(PlayerPrefs.GetInt(ZoomPref, cam.thirdPersonStartStep), 0, steps.Length - 1);
            if (Mathf.Abs(scroll) < 0.01f || Time.unscaledTime - _lastScroll < 0.08f) return;
            _lastScroll = Time.unscaledTime;
            int next = Mathf.Clamp(_zoomStep + (scroll > 0f ? -1 : 1), 0, steps.Length - 1);   // wheel up = closer
            if (next == _zoomStep) return;
            _zoomStep = next;
            PlayerPrefs.SetInt(ZoomPref, _zoomStep);
        }

        // ---------------------------------------------------------------- cameras + ship model

        void LateUpdate()
        {
            var d = D;
            var s = S;
            if (Controlling) UpdatePrompt(Controlling && ThirdPerson);
            else if (CockpitSeat.Occupied != null && CanFly() && !UIState.BlocksGameplay)
            {
                string hint = $"{s.keys.takeControls}: Take the controls";
                var p = InteractionPromptHud.IdlePrompt;
                if (string.IsNullOrEmpty(p)) InteractionPromptHud.IdlePrompt = hint;
                else if (!p.Contains(hint)) InteractionPromptHud.IdlePrompt = p + "  ·  " + hint;
            }
            if (d == null || d.CameraRig == null || d.Origin == null || d.Builder == null) { _lastThirdPerson = false; return; }
            bool third = Controlling && ThirdPerson;
            var rig = d.CameraRig;
            if (third != _lastThirdPerson || rig.ThirdPerson != third)
            {
                rig.SetThirdPerson(third);
                if (third) { d.Builder.EnsureShipModel(s); _camInit = false; }
                d.Builder.ShowShipModel(third);
                _lastThirdPerson = third;
            }
            if (!third) return;

            var o = d.Origin;
            var cam = s.cameras;
            float dt = Time.deltaTime;
            var shipRot = o.FocusRotation;
            var shipPos = o.FocusWorld;

            // Ship model with cosmetic bank into turns and a slight nose dip / lift under thrust.
            float yawK = s.ion.yawRate > 0.01f ? AngularVelocity.y / s.ion.yawRate : 0f;
            var cosmetic = Quaternion.Euler(-Thrust.z * cam.visualPitchDeg, 0f, -yawK * cam.visualBankDeg - Thrust.x * cam.visualBankDeg * 0.5f);
            d.Builder.PoseShipModel(shipPos, shipRot, cosmetic);

            // Zoom: 4 steps, smoothed; never inside the hull.
            var steps = cam.thirdPersonZoomSteps;
            if (_zoomStep < 0) _zoomStep = Mathf.Clamp(PlayerPrefs.GetInt(ZoomPref, cam.thirdPersonStartStep), 0, Mathf.Max(0, steps.Length - 1));
            float wanted = Mathf.Max(steps.Length > 0 ? steps[Mathf.Clamp(_zoomStep, 0, steps.Length - 1)] : 30f, d.Builder.ShipModelRadius * 1.3f);
            if (!_camInit) _zoomDistance = wanted;
            _zoomDistance = Mathf.SmoothDamp(_zoomDistance, wanted, ref _zoomVel, Mathf.Max(0.01f, cam.zoomSmoothing), Mathf.Infinity, dt);

            // Free-look eases back behind the ship after a pause, or sooner while thrusting / steering.
            bool steering = Mouse.current != null && Mouse.current.rightButton.isPressed;
            bool thrusting = Thrust.sqrMagnitude > 0.05f;
            if (steering || thrusting || Time.unscaledTime - _lastOrbitInput > cam.orbitRecenterDelay)
                _orbit = Vector2.Lerp(_orbit, Vector2.zero, 1f - Mathf.Exp(-dt * cam.orbitRecenterSpeed * (steering ? 4f : 1f)));

            var desired = shipRot * Quaternion.Euler(cam.thirdPersonPitch + _orbit.y, _orbit.x, 0f);
            float kLag = cam.thirdPersonLag > 0f ? 1f - Mathf.Exp(-dt / cam.thirdPersonLag) : 1f;
            _camRot = _camInit ? Quaternion.Slerp(_camRot, desired, kLag) : desired;
            var pivot = shipPos + shipRot * d.Builder.ShipModelCenter;
            var camPos = pivot + _camRot * new Vector3(0f, _zoomDistance * cam.thirdPersonHeight, -_zoomDistance);
            var lookRot = Quaternion.LookRotation(pivot + shipRot * Vector3.up * (_zoomDistance * cam.thirdPersonHeight * 0.5f) - camPos, shipRot * Vector3.up);

            float speedK = s.ion.maxSpeed > 0f ? Mathf.Clamp01(Speed / s.ion.maxSpeed) : 0f;
            float fovWanted = cam.thirdPersonFov + cam.ionFovKick * speedK * speedK;
            _fov = _camInit ? Mathf.Lerp(_fov, fovWanted, 1f - Mathf.Exp(-dt * 3f)) : fovWanted;
            _camInit = true;
            rig.SetChasePose(camPos, lookRot, _fov);
        }

        /// <summary>Existing HUD prompt line (no new HUD; the flight HUD is F7 and needs mockups first).</summary>
        void UpdatePrompt(bool third)
        {
            var k = S.keys;
            string speed = $"ION {Mathf.Abs(ForwardSpeed):0} m/s";
            InteractionPromptHud.IdlePrompt = third
                ? $"{speed}  ·  W/S thrust  ·  A/D turn  ·  Q/E strafe  ·  Hold RMB: steer  ·  Wheel: zoom  ·  {k.toggleView}: cockpit  ·  {k.takeControls}: leave controls"
                : $"{speed}  ·  W/S thrust  ·  A/D turn  ·  Q/E strafe  ·  {k.toggleView}: chase view  ·  {k.takeControls}: leave controls";
            InteractionPromptHud.ForceIdlePrompt = true;
        }
    }
}
