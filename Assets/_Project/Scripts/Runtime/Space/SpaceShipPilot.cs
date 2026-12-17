using System;
using DMI.Xenoarch.Planetary;
using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.UI;
using DMI.Xenoarch.Audio;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// F2: ion flight and the two flight cameras.
    /// Seated in a cockpit chair, press R (keys.takeControls) to take the controls; R again hands them back (the ship
    /// holds position, flight assist brings it to rest). While flying:
    ///  W/S forward / reverse thrust, A/D turn (yaw), Q/E roll, Z/X strafe, Space/Ctrl up/down, optional pitch keys.
    ///  Left Shift: TAP toggles sublight (F3 flies it). HOLD ~1-2 s while already in sublight with a T-tagged target locks auto-cruise (throttle held, auto-realign, drop at arrival). HOLD without a target = ion boost.
    ///  V toggles 1P cockpit ⇄ 3P chase (remembered). Mouse up / down pitches the nose (smoothed, eases out when the
    ///  mouse stops). 1P: mouse left / right still looks around the cockpit (no RMB steering); hold C to look up / down
    ///  without pitching. 3P: mouse left / right orbits the camera (eases back behind); hold RMB for full virtual-stick
    ///  steering (pitch + yaw toward the mouse). Mouse wheel: 4 zoom steps.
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
        static int s_thirdPerson = -1;   // cached PlayerPrefs value (-1 = not read yet)
        public static bool ThirdPerson
        {
            get { if (ShuttleFlight.IsFlownCraft) return !ShuttleFlight.FirstPerson;   // the flyable shuttle keeps its own remembered view (V)
                if (s_thirdPerson < 0) s_thirdPerson = PlayerPrefs.GetInt(ThirdPersonPref, 0) == 1 ? 1 : 0; return s_thirdPerson == 1; }
            set { s_thirdPerson = value ? 1 : 0; PlayerPrefs.SetInt(ThirdPersonPref, s_thirdPerson); PlayerPrefs.Save(); }
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_thirdPerson = -1;

        /// <summary>World-frame velocity (m/s) in system space.</summary>
        public Vector3 Velocity { get; private set; }
        public float Speed => Velocity.magnitude;
        /// <summary>Signed forward speed (m/s).</summary>
        public float ForwardSpeed { get; private set; }
        /// <summary>Smoothed thrust per local axis (x strafe, y vertical, z forward), -1..1.</summary>
        public Vector3 Thrust { get; private set; }
        /// <summary>Angular velocity (deg/s): x pitch (+ up), y yaw (+ right), z roll (+ right, clockwise from the cockpit).</summary>
        public Vector3 AngularVelocity { get; private set; }
        /// <summary>This-frame keyboard-only yaw (A/D) and roll (Q/E), -1..1. Mouse pitch/yaw is not included.</summary>
        public Vector2 KeyYawRoll { get; private set; }
        /// <summary>Smoothed boost level 0..1 (ion boost).</summary>
        public float Boost { get; private set; }
        /// <summary>Boost energy 0..1 (1 when boost is unlimited).</summary>
        public float BoostEnergy { get; private set; } = 1f;
        /// <summary>True while the boost key is held past the tap threshold (boost requested).</summary>
        public bool BoostHeld { get; private set; }
        /// <summary>Sublight requested by a TAP of the sublight key (F3): spool, log ramp to cruise, auto-drop near bodies.</summary>
        public bool SublightEngaged { get; private set; }
        /// <summary>Current sublight forward speed (m/s), 0 when not in sublight.</summary>
        public float SublightSpeed { get; private set; }
        /// <summary>0..1: spool charge then speed ramp (for FX / audio / FOV).</summary>
        public float SublightLevel { get; private set; }
        /// <summary>0..1 sublight spool charge (0 when disengaged). Exposed for the Survey Suite HUD.</summary>
        public float SublightCharge => _subCharge;
        /// <summary>Plotted in-system body the current sublight run is heading for (gold route), else null.</summary>
        public string SublightTargetName { get; private set; }
        /// <summary>Seconds left on a gold route at cruise (estimate), else -1.</summary>
        public float SublightEta { get; private set; } = -1f;
        /// <summary>Auto-cruise is locked: throttle stays up toward the T-tagged target until arrival or a cancel.</summary>
        public bool CruiseLocked { get; private set; }
        /// <summary>Unscaled time until which the red SHIP OFF TARGET warning should flash (0 = inactive).</summary>
        public float OffTargetWarningUntil { get; private set; }
        /// <summary>True on the visible half of each 1 Hz flash while the off-target warning is running.</summary>
        public bool OffTargetWarningVisible => Time.unscaledTime < OffTargetWarningUntil && (Time.unscaledTime % 1f) < 0.5f;
        /// <summary>F3 automatic approach (landing / docking / orbit capture) owns the pose; input is ignored.</summary>
        public bool AutopilotActive { get; private set; }
        float _subCharge, _subRamp, _subCruise, _fuelAcc;
        // t1041u: star map course change mid-sublight (smooth turn + cruise-speed blend).
        float _subCruiseEff, _cruiseFrom, _cruiseBlendT = 1f, _retargetStart;
        bool _retargeting;
        bool _warnedFuelLow, _warnedFuelEmpty;
        readonly HashSet<string> _subIgnoreIds = new HashSet<string>();
        string _subTargetId;
        bool _subTargetLocal;   // F4: tagged station / asteroid instead of a plotted body

        bool TrySubTarget(out SpaceVector3d p, out float r)
        {
            p = SpaceVector3d.Zero; r = 0f;
            var d = D;
            if (d == null || _subTargetId == null) return false;
            if (_subTargetLocal) return d.Targeting != null && d.Targeting.TryGetTaggedLocal(out p, out r, out _);
            return d.Builder != null && d.Builder.TryGetBodyPosition(_subTargetId, out p, out r);
        }
        public event Action<bool> SublightToggled;
        float _boostKeyTime, _subKeyTime, _cruiseSteerAt, _sublightGraceUntil;
        bool _manualSteer;   // this-frame pitch/yaw from keys or mouse (not leftover 3P stick, not roll)
        bool _shiftBoostLogged;

        Vector2 _stick;           // 3P lead-reticle / virtual stick, -1..1 (mouse moves it, ship follows)
        float _mousePitch;        // 1P mouse Y pitch command, -1..1 (eases back to 0)
        float _mouseYaw;
        public Vector2 CockpitReticleOffset => new Vector2(_mouseYaw, _mousePitch);
        Vector2 _orbit;           // 3P free-look offsets (deg): x yaw, y pitch
        bool _ctrlOrbit;          // 3P: hold thirdPersonFreeOrbit (default Left Alt) to mouse-orbit the camera without steering
        float _lastOrbitInput;
        bool _parkedOrbit;                 // landed / parked chase view: the mouse orbits the camera (never steers)
        Vector2 _parkSm, _mouseSm;         // smoothed mouse rates (counts/s)
        float _rollCmd, _rollCmdVel;       // smoothed Q/E roll command
        int _zoomStep = -1;
        float _zoomDistance, _zoomVel, _lastScroll;
        float _mainShipCockpitBank, _mainShipVisualBank;
        Quaternion _camRot = Quaternion.identity;
        bool _camInit;
        bool _chaseResetDone;   // one hull-derived 3P snap per time the controls are taken
        float _fov;
        bool _lastThirdPerson;
        DMI.Xenoarch.Player.FirstPersonController _shuttleLook;   // seat look (yaw / pitch within the helm limits) drives the shuttle cockpit camera

        static SpaceFlightSettings S => SpaceFlightSettings.Active;
        static SpaceFlightDirector D => SpaceFlightDirector.Instance;
        static SpaceDrive Drive => D != null ? D.Drive : SpaceDrive.Ion;

        public void ResetMotion()
        {
            Velocity = Vector3.zero; Thrust = Vector3.zero; AngularVelocity = Vector3.zero; KeyYawRoll = Vector2.zero;
            _stick = Vector2.zero; _orbit = Vector2.zero; _camInit = false; _mousePitch = 0f; Boost = 0f; BoostHeld = false; _boostKeyTime = _subKeyTime = 0f; SublightEngaged = false; CruiseLocked = false; OffTargetWarningUntil = 0f; _sublightGraceUntil = 0f; _shiftBoostLogged = false; _subCharge = _subRamp = 0f; SublightSpeed = 0f; SublightLevel = 0f; SublightEta = -1f;
            _subIgnoreIds.Clear(); _subTargetId = null; _subTargetLocal = false; SublightTargetName = null;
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
            if (D.Builder != null) D.Builder.EnsureShipModel(S);   // pre-build the 3P copy so the first V is not a hitch
            var xs = XenoarchRuntime.Session?.Exploration;
            if (TonysMoonLanding.AnyTouchedDown && !TonysMoonLanding.IsOnSurface)
            {
                // R takes the helm on Tony's Moon; G then lifts off. Do not undock or switch to free flight yet.
                Controlling = true;
                CockpitSeat.Occupied?.ShowSeatHint();
                UIState.FlightInputCaptured = true;
                D.SetDrive(SpaceDrive.Ion);
                _chaseResetDone = false;
                _camInit = false;
                return;
            }
            if (xs != null && (xs.Ship.landed || xs.Ship.docked))
            {
                DMI.Xenoarch.UI.Toast.Show(xs.Ship.docked ? "Docked: undock from the Navigation Terminal first." : "Landed: take off from the Navigation Terminal first.", 4f);
                return;
            }
            Controlling = true;
            CockpitSeat.Occupied?.ShowSeatHint();
            UIState.FlightInputCaptured = true;
            D.SetDrive(SpaceDrive.Ion);
            if (D.Mode == SpaceFlightMode.Docked && D.Docking != null && D.Docking.BeginUndock()) { }
            else D.SetMode(SpaceFlightMode.Flying);
            _chaseResetDone = false;
            _camInit = false;
            if (S.general.verboseLog) Debug.Log("[Space] Pilot took the controls");
        }

        public void ReleaseControls()
        {
            if (!Controlling) return;
            bool traceRelease = D != null && D.Docking != null && D.Docking.landingDiagnostics;
            long releaseStart = traceRelease ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            PlanetaryPerfTelemetry.Marker("flight controls released");
            Controlling = false;
            UIState.FlightInputCaptured = false;
            DMI.Xenoarch.Player.FirstPersonController.SeatPitchLocked = false;
            DMI.Xenoarch.Player.FirstPersonController.SeatYawLocked = false;
            DMI.Xenoarch.Player.FirstPersonController.SeatFlightBank = 0f;
            _mainShipCockpitBank = _mainShipVisualBank = 0f;
            _mousePitch = _mouseYaw = 0f; DMI.Xenoarch.Player.FirstPersonController.SeatLookSmoothing = 0f; _mouseSm = _parkSm = Vector2.zero; _parkedOrbit = false; BoostHeld = false; _boostKeyTime = _subKeyTime = 0f;
            if (SublightEngaged) DropSublight(null);
            _subCharge = _subRamp = 0f; SublightSpeed = 0f; SublightLevel = 0f; SublightEta = -1f;
            if (D != null)
            {
                if (D.Mode == SpaceFlightMode.Flying || D.Mode == SpaceFlightMode.SublightCruise) { D.SetMode(SpaceFlightMode.Parked); D.SetDrive(SpaceDrive.Ion); }
                // Leave the camera and 3P copy alone here: LateUpdate blends back to 1P and hides the copy at the swap.
                // If this component is disabling there will be no further LateUpdate, so cut immediately.
                if (!isActiveAndEnabled)
                {
                    if (D.CameraRig != null) D.CameraRig.SetThirdPerson(false);
                    if (D.Builder != null) D.Builder.ShowShipModel(ShuttleFlight.IsFlownCraft);
                }
            }
            InteractionPromptHud.IdlePrompt = null;
            long restoreStart = traceRelease ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            DMI.Xenoarch.Player.FirstPersonController.RestoreAfterFlight();
            if (traceRelease)
            {
                long end = System.Diagnostics.Stopwatch.GetTimestamp();
                double scale = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null,
                    "[LandingDiag] helm release frame={0} preRestore={1:0.00}ms restorePlayer={2:0.00}ms total={3:0.00}ms; later frame work is not included",
                    Time.frameCount, (restoreStart - releaseStart) * scale, (end - restoreStart) * scale, (end - releaseStart) * scale);
            }
            if (S.general.verboseLog) Debug.Log("[Space] Pilot left the controls");
        }

        void OnDisable() { if (Controlling) ReleaseControls(); }

        // ---------------------------------------------------------------- input + simulation

        static bool Held(Keyboard kb, Key k) => k != Key.None && kb[k].isPressed;
        static bool Pressed(Keyboard kb, Key k) => k != Key.None && kb[k].wasPressedThisFrame;
        static float Axis(Keyboard kb, Key neg, Key pos) => (Held(kb, pos) ? 1f : 0f) - (Held(kb, neg) ? 1f : 0f);

        /// <summary>1P cockpit mouse steering: exponential low-pass on the mouse rate (frame-rate independent, total travel preserved).</summary>
        Vector2 SmoothSteerMouse(Vector2 md, float dt, float T)
        {
            if (T <= 0.0005f || dt <= 0f) { _mouseSm = dt > 0f ? md / dt : Vector2.zero; return md; }
            _mouseSm = Vector2.Lerp(_mouseSm, md / dt, 1f - Mathf.Exp(-dt / T));
            return _mouseSm * dt;
        }

        /// <summary>Landed / parked chase view: mouse yaw + clamped pitch orbit the camera round the vehicle, smoothed; wheel zooms. Ship is untouched.</summary>
        void ParkedOrbitTick(Mouse mouse, SpaceFlightSettings.CameraSettings cam, float dt)
        {
            var md = mouse.delta.ReadValue();
            float T = cam.parkedOrbitSmoothing;
            if (T > 0.0005f && dt > 0f)
            {
                _parkSm = Vector2.Lerp(_parkSm, md / dt, 1f - Mathf.Exp(-dt / T));
                md = _parkSm * dt;
            }
            else _parkSm = dt > 0f ? md / dt : Vector2.zero;
            _orbit.x = Mathf.Repeat(_orbit.x + md.x * cam.orbitSensitivity + 180f, 360f) - 180f;
            _orbit.y = Mathf.Clamp(_orbit.y - md.y * cam.orbitSensitivity * (cam.invertY ? -1f : 1f), -80f, 80f);
            _lastOrbitInput = Time.unscaledTime;
            _stick = Vector2.zero;
            HandleZoom(mouse.scroll.ReadValue().y, cam);
        }

        void Update()
        {
            var s = S;
            var kb = Keyboard.current;
            bool blocked = UIState.BlocksGameplay || UIState.ConsoleCursor;

            if (Controlling && !CanFly())
            {
                // Stay at the helm during an FTL jump so drop-out does not depend on taking the controls again.
                var ftl = DMI.Xenoarch.Ship.ShipFtlSequence.Active;
                var seat = CockpitSeat.Occupied;
                bool midFtl = seat != null && !seat.Transitioning && (
                    (ftl != null && ftl.Running) ||
                    (D != null && (D.Mode == SpaceFlightMode.FtlSpool || D.Mode == SpaceFlightMode.FtlJump)));
                if (!midFtl) ReleaseControls();
            }
            if (kb != null && !blocked && CanFly() && !AutopilotActive && Pressed(kb, s.keys.takeControls))
            {
                if (Controlling) { if (!ShuttleFlight.BlocksHelmRelease()) ReleaseControls(); } else TakeControls();
            }

            var d = D;
            var o = d != null ? d.Origin : null;
            if (o == null || d.Builder == null) return;
            var x = XenoarchRuntime.Session?.Exploration;
            bool free = x != null && x.Ship.hasSpacePose;
            // Landed / parked (ship or shuttle) with the chase camera showing: the mouse orbits the camera round the vehicle and never turns the ship.
            _parkedOrbit = false;
            DMI.Xenoarch.Player.FirstPersonController.SeatLookSmoothing = 0f;
            if (s.cameras.parkedOrbit && !AutopilotActive && !blocked && Mouse.current != null)
            {
                bool chaseView = ShuttleFlight.IsFlownCraft ? (ShuttleFlight.InSeat && !ShuttleFlight.FirstPerson) : (Controlling && ThirdPerson);
                bool planted = TonysMoonLanding.AnyTouchedDown && !TonysMoonLanding.IsDescending && d.Mode == SpaceFlightMode.Docked;
                bool parked = planted || (x != null && (x.Ship.landed || x.Ship.docked)) || (ShuttleFlight.IsFlownCraft && ShuttleFlight.ParkedOnSurface);
                if (chaseView && parked) { _parkedOrbit = true; ParkedOrbitTick(Mouse.current, s.cameras, Time.deltaTime); }
            }
            if (!Controlling && !free && Velocity.sqrMagnitude < 1e-4f) { DMI.Xenoarch.Player.FirstPersonController.SeatPitchLocked = false; DMI.Xenoarch.Player.FirstPersonController.SeatYawLocked = false; DMI.Xenoarch.Player.FirstPersonController.SeatFlightBank = 0f; return; }   // parked at a body: nothing to simulate

            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            // t796/t797: landed on Tony's Moon with the helm taken (R) and G not yet pressed: the ship is planted. Do not
            // integrate thrust / turn / flight assist and above all do not run KeepOutOfBodies, which re-seats the focus at
            // surface + belly (a different height than the gear-seated touchdown) and lifted the ship off the ground.
            // Takeoff (G) runs under autopilot in Docking mode, so this ends the moment the lift-off starts.
            if (TonysMoonLanding.AnyTouchedDown && !TonysMoonLanding.IsDescending && !AutopilotActive && d.Mode == SpaceFlightMode.Docked)
            {
                Velocity = Vector3.zero; ForwardSpeed = 0f; Thrust = Vector3.zero; AngularVelocity = Vector3.zero; KeyYawRoll = Vector2.zero;
                Boost = 0f; BoostHeld = false; _mousePitch = 0f; _stick = Vector2.zero; _boostKeyTime = _subKeyTime = 0f;
                DMI.Xenoarch.Player.FirstPersonController.SeatPitchLocked = false;
                DMI.Xenoarch.Player.FirstPersonController.SeatYawLocked = false;
                DMI.Xenoarch.Player.FirstPersonController.SeatFlightBank = 0f;
                _mouseYaw = 0f;
                return;
            }
            LandingHeightZone.Tick(dt);
            var ion = ShuttleFlight.Ion(s);   // the shuttle's own ion profile while it is out
            var cam = s.cameras;
            float landTurn = LandingHeightZone.TurnScale;
            float landAccel = LandingHeightZone.AccelScale;
            float landCap = LandingHeightZone.SpeedCap;

            // ---- input
            Vector3 thrustIn = Vector3.zero, turnIn = Vector3.zero;
            bool input = Controlling && kb != null && !blocked && !AutopilotActive;
            bool mousePitch = false;
            bool mouseYaw = false;
            bool boostHeld = false;
            bool third = Controlling && ThirdPerson;
            var mouse = Mouse.current;
            if (input)
            {
                var k = s.keys;
                thrustIn = new Vector3(Axis(kb, k.strafeLeft, k.strafeRight), Axis(kb, k.moveDown, k.moveUp), Axis(kb, k.thrustReverse, k.thrustForward));
                // Q/E roll is swapped (t673u): keep rollLeft=Q and rollRight=E so the HUD still reads "Q/E roll".
                turnIn = new Vector3(Axis(kb, k.pitchDown, k.pitchUp), Axis(kb, k.turnLeft, k.turnRight), Axis(kb, k.rollRight, k.rollLeft));
                KeyYawRoll = new Vector2(turnIn.y, turnIn.z);
                _manualSteer = Mathf.Abs(turnIn.x) > 0.01f || Mathf.Abs(turnIn.y) > 0.01f;
                // 3P hold free-orbit (default Left Alt): mouse orbits the chase camera. Left Ctrl is move-down (opposite of Space).
                _ctrlOrbit = third && k.thirdPersonFreeOrbit != Key.None && Held(kb, k.thirdPersonFreeOrbit);
                if (_ctrlOrbit) thrustIn.y = 0f;
                // Shared Shift key: TAP (< sublightTapSeconds, min 0.25s) toggles sublight.
                // A press longer than the tap window is a hold and never toggles.
                // While already in sublight / spooling, a hold never applies ion boost and never resets the spool.
                // HOLD ~1-2 s in sublight with a T-tagged target = auto-cruise lock.
                // HOLD without a target, and not in sublight, = ion boost.
                float tap = Mathf.Max(0.25f, k.sublightTapSeconds);
                float cruiseHold = Mathf.Max(tap + 0.05f, s.sublight.cruiseLockHoldSeconds);
                bool inSubOrSpool = SublightEngaged || CruiseLocked || (Drive == SpaceDrive.Sublight && (_subCharge > 0f || _subRamp > 0f));
                void TickShift(ref float heldFor, Key key, bool isBoostKey)
                {
                    if (Held(kb, key))
                    {
                        heldFor += dt;
                        if (inSubOrSpool || CruiseLocked)
                        {
                            // Never ion-boost while spooling or cruising; a long hold may lock cruise.
                            if (!CruiseLocked && HasCruiseDestination() && heldFor >= cruiseHold) EngageCruise();
                            if (_shiftBoostLogged) { ShiftDiag($"boost suppressed (in sublight/spool, held {heldFor:0.00}s)"); _shiftBoostLogged = false; }
                        }
                        else if (isBoostKey && heldFor > tap)
                        {
                            boostHeld = true;
                            if (!_shiftBoostLogged) { _shiftBoostLogged = true; ShiftDiag($"hold -> ion boost ({heldFor:0.00}s, sublight={SublightEngaged})"); }
                        }
                    }
                    else
                    {
                        if (heldFor > 0f && heldFor <= tap)
                        {
                            if (SublightEngaged && Time.unscaledTime < _sublightGraceUntil)
                                ShiftDiag($"tap ignored (grace {(_sublightGraceUntil - Time.unscaledTime):0.00}s left, would have toggled off)");
                            else
                            {
                                ShiftDiag($"tap {heldFor:0.00}s -> toggle sublight (now {(!SublightEngaged ? "on" : "off")})");
                                ToggleSublight();
                            }
                        }
                        else if (heldFor > tap)
                            ShiftDiag($"hold released {heldFor:0.00}s (cruise={CruiseLocked}, boost={boostHeld})");
                        heldFor = 0f;
                        _shiftBoostLogged = false;
                    }
                }
                if (k.boost == k.sublight) TickShift(ref _boostKeyTime, k.boost, true);
                else
                {
                    if (Held(kb, k.boost) && !inSubOrSpool && !CruiseLocked)
                    {
                        boostHeld = true;
                        if (!_shiftBoostLogged) { _shiftBoostLogged = true; ShiftDiag("hold -> ion boost (separate key)"); }
                    }
                    else if (!Held(kb, k.boost)) _shiftBoostLogged = false;
                    TickShift(ref _subKeyTime, k.sublight, false);
                }
                if (boostHeld) thrustIn.z = 1f;   // boost always drives forward
                if (CruiseLocked && Pressed(kb, k.tagTarget)) CancelCruise("Cruise cancelled.", dropSublight: true);
                if (Pressed(kb, k.toggleView))
                {
                    if (ShuttleFlight.IsFlownCraft) { ShuttleFlight.FirstPerson = !ShuttleFlight.FirstPerson; _stick = Vector2.zero; _orbit = Vector2.zero; _camInit = false; }
                    else { ThirdPerson = !ThirdPerson; _orbit = Vector2.zero; _camInit = false; }
                }
                third = ThirdPerson;

                var md = mouse != null ? mouse.delta.ReadValue() : Vector2.zero;
                float inv = cam.mousePitchInvert ? -1f : 1f;
                bool freeLook = !third && (Held(kb, k.cockpitFreeLook) || kb.leftAltKey.isPressed || kb.rightAltKey.isPressed);
                // 1P: mouse steers the nose unless cockpit free-look is held.
                // 3P: mouse moves the lead reticle and the ship follows, unless free-orbit is held for camera-only orbit.
                mousePitch = !third && cam.mousePitchShip && cam.mousePitchInCockpit && !freeLook;
                mouseYaw = !third && !freeLook;
                if (_parkedOrbit) { mousePitch = false; mouseYaw = false; }   // parked: the mouse orbits the camera, never steers
                if (mouseYaw && Mathf.Abs(md.x) > 0.1f) _manualSteer = true;
                if (mousePitch && Mathf.Abs(md.y) > 0.1f) _manualSteer = true;
                if (third && _ctrlOrbit)
                {
                    if (Mathf.Abs(md.x) > 0.1f || Mathf.Abs(md.y) > 0.1f)
                        _lastOrbitInput = Time.unscaledTime + 3600f;
                    _orbit.x = Mathf.Repeat(_orbit.x + md.x * cam.orbitSensitivity + 180f, 360f) - 180f;
                    _orbit.y = Mathf.Clamp(_orbit.y - md.y * cam.orbitSensitivity * (cam.invertY ? -1f : 1f), -80f, 80f);
                }
                else if (third && !_parkedOrbit)
                {
                    // Mouse-follow: move a clamped lead reticle around the nose. The stick stays put when the mouse stops so the ship keeps following.
                    float sens = cam.rmbStickPerCount * Mathf.Max(0.25f, cam.rmbSteerSensitivity) * landTurn;
                    if (Mathf.Abs(md.x) > 0.1f || Mathf.Abs(md.y) > 0.1f) _manualSteer = true;
                    _stick = Vector2.ClampMagnitude(_stick + new Vector2(md.x * sens, md.y * sens * inv), 1f);
                    float m = _stick.magnitude, dz = cam.rmbSteerDeadzone;
                    var eff = m > dz ? _stick / m * ((m - dz) / Mathf.Max(0.0001f, 1f - dz)) : Vector2.zero;
                    turnIn.y = Mathf.Clamp(turnIn.y + eff.x, -1f, 1f);
                    turnIn.x = Mathf.Clamp(turnIn.x + eff.y, -1f, 1f);
                }
                // 1P cockpit: low-pass the mouse rate so steering no longer follows raw per-frame mouse counts (3P path above is unchanged).
                var mdSteer = (mousePitch || mouseYaw) ? SmoothSteerMouse(md, dt, cam.cockpitMouseSmoothing) : Vector2.zero;
                if (mousePitch) _mousePitch = Mathf.Clamp(_mousePitch + mdSteer.y * cam.mousePitchSensitivity * inv * landTurn, -1f, 1f);
                if (mouseYaw) _mouseYaw = Mathf.Clamp(_mouseYaw + mdSteer.x * cam.mousePitchSensitivity * landTurn, -1f, 1f);
                if (third && !_parkedOrbit && mouse != null) HandleZoom(mouse.scroll.ReadValue().y, cam);
            }

            // Mouse pitch command eases back to zero when the mouse stops, then rides the same turn spool as the keys.
            if (cam.mousePitchReturn > 0f) _mousePitch = Mathf.Lerp(_mousePitch, 0f, 1f - Mathf.Exp(-dt * cam.mousePitchReturn));
            if (cam.mousePitchReturn > 0f) _mouseYaw = Mathf.Lerp(_mouseYaw, 0f, 1f - Mathf.Exp(-dt * cam.mousePitchReturn));
            if (!input || !mouseYaw) _mouseYaw = 0f;
            if (!input || !mousePitch) _mousePitch = 0f;
            turnIn.x = Mathf.Clamp(turnIn.x + _mousePitch, -1f, 1f);
            turnIn.y = Mathf.Clamp(turnIn.y + _mouseYaw, -1f, 1f);
            // Both cockpits use a restrained seated look while the mouse steers.
            DMI.Xenoarch.Player.FirstPersonController.SeatPitchLocked = input && !third && mousePitch;
            DMI.Xenoarch.Player.FirstPersonController.SeatYawLocked = input && !third && mouseYaw;
            DMI.Xenoarch.Player.FirstPersonController.SeatLookSmoothing = input && !third ? cam.cockpitMouseSmoothing : 0f;   // smooth the cockpit head look too
            float cockpitBank = input && !third ? KeyYawRoll.x * cam.visualBankDeg * Mathf.Clamp01(ForwardSpeed / 5f) : 0f;
            _mainShipCockpitBank = Mathf.Lerp(_mainShipCockpitBank, cockpitBank, 1f - Mathf.Exp(-dt * 1.2f));
            DMI.Xenoarch.Player.FirstPersonController.SeatFlightBank = ShuttleFlight.IsFlownCraft ? cockpitBank : _mainShipCockpitBank;
            if (mouseYaw)
            {
                if (ShuttleFlight.IsFlownCraft)
                {
                    if (_shuttleLook == null) _shuttleLook = DMI.Xenoarch.Player.PlayerRigLocator.Find() as DMI.Xenoarch.Player.FirstPersonController;
                    if (_shuttleLook != null) DMI.Xenoarch.Player.FirstPersonController.SeatFlightForwardYaw = _shuttleLook.SeatFacingYaw;
                }
                else if (d.CameraRig != null && d.CameraRig.Bound)
                    DMI.Xenoarch.Player.FirstPersonController.SeatFlightForwardYaw = Quaternion.Inverse(d.CameraRig.InteriorBasisInverse).eulerAngles.y - 2f;
            }
            DMI.Xenoarch.Player.FirstPersonController.SeatRestPitch = cam.cockpitRestPitch;
            DMI.Xenoarch.Player.FirstPersonController.SeatLevelRate = cam.cockpitLevelRate;

            // ---- boost: smooth ramp up / fade, optional energy
            if (ShuttleFlight.IsFlownCraft && !s.shuttle.allowBoost) boostHeld = false;
            if (!input) { _boostKeyTime = _subKeyTime = 0f; _ctrlOrbit = false; _manualSteer = false; KeyYawRoll = Vector2.zero; _mouseSm = Vector2.zero; }
            BoostHeld = boostHeld;
            bool canBoost = ion.boostSeconds <= 0f || BoostEnergy > 0.001f;
            float boostTarget = boostHeld && canBoost && Drive == SpaceDrive.Ion ? 1f : 0f;
            float boostT = boostTarget > Boost ? ion.boostRampSeconds : ion.boostReleaseSeconds;
            Boost = Mathf.Lerp(Boost, boostTarget, boostT > 0f ? 1f - Mathf.Exp(-dt * 3f / boostT) : 1f);
            if (Boost < 0.001f && boostTarget == 0f) Boost = 0f;
            if (ion.boostSeconds > 0f)
                BoostEnergy = boostTarget > 0f ? Mathf.Max(0f, BoostEnergy - dt / ion.boostSeconds) : Mathf.Min(1f, BoostEnergy + dt / ion.boostRechargeSeconds);
            else BoostEnergy = 1f;
            float boostMul = Mathf.Lerp(1f, ion.boostMultiplier, Boost);

            // ---- sublight (F3): charge, log ramp to cruise, auto-align to a plotted body, auto-drop near bodies
            var sub = s.sublight;
            if (SublightEngaged && input && sub.reverseDisengages && Held(kb, s.keys.thrustReverse)) DropSublight("Sublight disengaged.");
            if (SublightEngaged && !Controlling) DropSublight(null);
            if (SublightEngaged)
            {
                if (_subCharge < 1f) _subCharge = Mathf.MoveTowards(_subCharge, 1f, dt / Mathf.Max(0.01f, sub.spoolSeconds));
                else _subRamp = Mathf.MoveTowards(_subRamp, 1f, dt / Mathf.Max(0.01f, sub.accelSeconds));
            }
            else
            {
                _subCharge = 0f;
                _subRamp = Mathf.MoveTowards(_subRamp, 0f, dt / Mathf.Max(0.01f, sub.decelSeconds));
                if (_subRamp <= 0f && d.Drive == SpaceDrive.Sublight) { d.SetDrive(SpaceDrive.Ion); if (d.Mode == SpaceFlightMode.SublightCruise) d.SetMode(SpaceFlightMode.Flying); }
            }
            float subE = Mathf.SmoothStep(0f, 1f, _subRamp);
            float cruiseSpeed = EffectiveCruise(sub, dt);
            if (_subTargetId == null && TonysMoonApproach.IsClose && LandingHeightZone.TryAgl(d, out float bodyAgl))
            {
                float clear = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((bodyAgl - 10000f) / 10000f));
                cruiseSpeed = Mathf.Min(cruiseSpeed, Mathf.Lerp(ion.maxSpeed, Mathf.Max(ion.maxSpeed, sub.unlockedCruiseMps), clear));
            }
            SublightSpeed = _subRamp > 0f ? SpaceFlightMath.LogLerp(ion.maxSpeed, Mathf.Max(ion.maxSpeed, cruiseSpeed), subE) : 0f;
            SublightLevel = Mathf.Max(_subCharge * 0.25f, subE);
            if (SublightLevel > 0f) { thrustIn.z = Mathf.Max(thrustIn.z, 1f); Boost = Mathf.Max(Boost, subE); }
            // Sublight drop-out is a swept test after Velocity is known, so a single frame cannot tunnel past the shell.
            float turnScaleNow = Mathf.Lerp(1f, sub.turnScale, Mathf.Max(_subCharge, subE));
            turnIn *= turnScaleNow;
            ApplyEmptyTankLimits(ref thrustIn, ref turnIn, ref boostHeld);   // after sublight so a decaying cruise cannot re-apply thrust

            // ---- spool thrust / turn (smooth, AAA feel)
            float kT = ion.thrustResponse > 0f ? 1f - Mathf.Exp(-dt / ion.thrustResponse) : 1f;
            Thrust = Vector3.Lerp(Thrust, thrustIn, kT);
            // Q/E roll: ease the command in and out (critically damped S-curve, frame-rate independent); the roll acceleration limit below still applies.
            float rollCmd = turnIn.z;
            if (ion.rollInputSmoothing > 0.001f) { _rollCmd = Mathf.SmoothDamp(_rollCmd, turnIn.z, ref _rollCmdVel, ion.rollInputSmoothing, Mathf.Infinity, dt); rollCmd = _rollCmd; }
            else { _rollCmd = turnIn.z; _rollCmdVel = 0f; }
            var targetAng = new Vector3(turnIn.x * ion.pitchRate, turnIn.y * ion.yawRate, rollCmd * ion.rollSpeed) * landTurn;
            float kR = ion.turnResponse > 0f ? 1f - Mathf.Exp(-dt / ion.turnResponse) : 1f;
            var ang = Vector3.Lerp(AngularVelocity, targetAng, kR);
            float rollAccel = ion.rollAcceleration > 0f ? ion.rollAcceleration : 1e6f;
            ang.z = Mathf.MoveTowards(AngularVelocity.z, targetAng.z, rollAccel * dt);
            AngularVelocity = ang;

            if (AutopilotActive) return;   // SpaceDocking moves the ship (smooth approach)

            var rot = o.FocusRotation;
            rot = rot * Quaternion.Euler(-AngularVelocity.x * dt, AngularVelocity.y * dt, AngularVelocity.z * dt);
            // Auto-realign when a destination is actively locked: cruise lock, sublight with a
            // course / T-tag / HUD lock, or an FTL jump/spool toward that same destination.
            // Free ion, free sublight, and unlocked FTL never pull the nose, and never re-aim.
            bool cruiseSteer = CruiseLocked && (_manualSteer || turnIn.sqrMagnitude > 0.0004f || Mathf.Abs(thrustIn.x) > 0.01f);
            if (cruiseSteer) _cruiseSteerAt = Time.unscaledTime;
            if (_retargeting && !SublightEngaged) _retargeting = false;
            bool destinationLocked = CruiseLocked
                || ((Drive == SpaceDrive.Ftl || d.Mode == SpaceFlightMode.FtlSpool || d.Mode == SpaceFlightMode.FtlJump)
                    && HasLockedDestination())
                || (SublightEngaged && HasLockedDestination());
            bool aligning = false;
            var destDir = Vector3.zero;
            if (destinationLocked && TryLockedDestinationDir(out destDir))
            {
                var want = Quaternion.LookRotation(destDir, rot * Vector3.up);
                float offDeg = Vector3.Angle(rot * Vector3.forward, destDir);
                if (_retargeting && offDeg <= sub.retargetDoneAngleDeg) { _retargeting = false; _cruiseSteerAt = Time.unscaledTime; }
                if (_retargeting)
                {
                    // t1041u: star map course change. Eased constant-rate turn; no cruise warn / break / drop while turning.
                    if (!_manualSteer && !cruiseSteer)
                    {
                        float rate = Mathf.Max(1f, sub.retargetTurnDegPerSec);
                        float easeIn = Mathf.SmoothStep(0.1f, 1f, Mathf.Clamp01((Time.unscaledTime - _retargetStart) / 0.75f));
                        float easeOut = Mathf.Clamp(offDeg / Mathf.Max(1f, rate * 0.5f), 0.2f, 1f);
                        rot = Quaternion.RotateTowards(rot, want, rate * easeIn * easeOut * dt);
                        aligning = true;
                        _stick = Vector2.MoveTowards(_stick, Vector2.zero, dt * 4f);
                    }
                }
                else if (CruiseLocked)
                {
                    if (offDeg > sub.cruiseWarnAngleDeg) PulseOffTargetWarning(sub);
                    if (offDeg > sub.cruiseBreakAngleDeg)
                    {
                        PulseOffTargetWarning(sub);
                        CancelCruise("Cruise cancelled: off course.", dropSublight: true);
                    }
                    else if (!cruiseSteer && Time.unscaledTime - _cruiseSteerAt >= sub.cruiseRealignDelay)
                    {
                        float rate = sub.cruiseRealignDegPerSec > 0f ? sub.cruiseRealignDegPerSec : sub.autoAlignDegPerSec;
                        rot = SmoothRealign(rot, want, rate, dt);
                        aligning = true;
                    }
                }
                else if (!_manualSteer)
                {
                    float rate = sub.autoAlignDegPerSec > 0f ? sub.autoAlignDegPerSec : 25f;
                    // Snappier for the first couple of seconds after entering sublight so the trajectory picks up the target.
                    if (SublightEngaged && Time.unscaledTime < _sublightGraceUntil + 1.65f)
                        rate = Mathf.Max(rate, 45f);
                    rot = SmoothRealign(rot, want, rate, dt);
                    aligning = true;
                    // Recenter the 3P lead reticle onto the nose so it rides the yellow diamond instead of fighting it.
                    _stick = Vector2.MoveTowards(_stick, Vector2.zero, dt * 4f);
                }
            }
            rot = Quaternion.Normalize(rot);

            // ---- linear: thrust in ship space, flight assist per idle axis, per-axis speed clamp
            var local = Quaternion.Inverse(rot) * Velocity;
            var acc = new Vector3(Thrust.x * ion.strafeAcceleration, Thrust.y * ion.verticalAcceleration,
                Thrust.z >= 0f ? Thrust.z * ion.acceleration * boostMul : Thrust.z * ion.acceleration * ion.reverseFraction) * landAccel;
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
            float maxF = ion.maxSpeed * boostMul;
            float approachCap = TonysMoonApproach.IonSpeedLimit;
            if (approachCap > 0f) maxF = Mathf.Min(maxF, approachCap * Mathf.Max(1f, boostMul));
            // Landing-height cap (AGL gauge zone): eases from ion max at the gauge ceiling down to landingSpeedCapMps,
            // and never exceeds the existing planetary cruise taper at the surface.
            if (landCap > 0f)
            {
                maxF = Mathf.Min(maxF, landCap);
                side = Mathf.Min(side, landCap * ion.strafeMaxFraction);
            }
            // t795: under ~500 m AGL: 100 m/s cruise, 150 m/s boosted (eases in/out smoothly, see LandingHeightZone.LowAltitudeCap).
            float lowCap = LandingHeightZone.LowAltitudeCap(Boost);
            float reverseMax = ion.maxSpeed * ion.reverseMaxFraction;
            if (lowCap > 0f)
            {
                maxF = Mathf.Min(maxF, lowCap);
                side = Mathf.Min(side, lowCap);
                reverseMax = Mathf.Min(reverseMax, lowCap);
            }
            local.x = Mathf.Clamp(local.x, -side, side);
            local.y = Mathf.Clamp(local.y, -side, side);
            // Forward top speed rises with boost; above it (boost released) the extra speed bleeds off smoothly, no snap.
            if (local.z > maxF) local.z = Mathf.Lerp(local.z, maxF, 1f - Mathf.Exp(-dt * 3f / Mathf.Max(0.05f, ion.boostReleaseSeconds)));
            local.z = Mathf.Max(local.z, -reverseMax);
            if (SublightSpeed > 0f)
            {
                local.z = SublightSpeed;
                float k2 = Mathf.Exp(-4f * dt);
                local.x *= k2; local.y *= k2;
            }
            ForwardSpeed = local.z;
            Velocity = rot * local;
            // Keep the trajectory vector with the nose during locked sublight (covers residual ion speed during spool).
            if (aligning && SublightEngaged && !_retargeting && Velocity.sqrMagnitude > 1f && destDir.sqrMagnitude > 0.5f)
            {
                float spd = Velocity.magnitude;
                float kV = 1f - Mathf.Exp(-dt * 3f);
                Velocity = Vector3.Slerp(Velocity / spd, destDir, kV) * spd;
            }

            var pos = o.Focus + SpaceVector3d.From(Velocity) * dt;
            if ((SublightEngaged || SublightSpeed > ion.maxSpeed * 1.05f) && d.Builder != null)
                TrySweepSublightDrop(o.Focus, ref pos, ref rot, d.Builder, s);
            if (x != null)
            {
                if (SublightSpeed > 0f && sub.fuelScale > 0f)
                {
                    float moved = SpaceOrbitLayout.RealDistanceAU(
                        x.CurrentSystem, o.Focus, pos, s.scale.metersPerAU, SpaceOrbitLayout.Spacing(s));
                    _fuelAcc += moved * x.FtlFuelPerAU() * sub.fuelScale;
                }
                else if (ion.fuelPerMinute > 0f && Controlling)
                {
                    bool thrusting = thrustIn.sqrMagnitude > 0.0001f || Boost > 0.02f;
                    if (thrusting) _fuelAcc += ion.fuelPerMinute / 60f * dt;
                }
                if (ShuttleFlight.IsFlownCraft)
                {
                    // Anthony, 4 Dec 2026: the flown shuttle burns its own main tank, never the mothership's.
                    if (Controlling && (thrustIn.sqrMagnitude > 0.0001f || Boost > 0.02f))
                    {
                        float burn = ShuttleTanks.MainBurnPerMinute / 60f * dt;
                        if (burn > 0f && ShuttleTanks.Main > 0f) ShuttleTanks.BurnMain(burn);
                    }
                }
                TickReserveTransfer(dt);
                TickFuelWarnings();
                if (_fuelAcc > 0.01f) { x.ConsumeFuel(_fuelAcc); _fuelAcc = 0f; }
                if (!ShuttleFlight.IsFlownCraft && ShuttleTanks.IsEmpty(x.Ship.fuel) && SublightEngaged) DropSublight("Sublight: out of fuel.");
            }
            pos = KeepOutOfBodies(pos, d.Builder, ion.bodyClearanceRadii, rot);
            o.Focus = pos;
            o.FocusRotation = rot;
            d.StoreShipPose();
        }

        /// <summary>Hard floor against planets / moons / stars. Close-up Tony's Moon uses the displaced visual surface.
        /// Fast impacts drain Shield then Hull (see SpaceShipIntegrity); auto-landing skips damage.</summary>
        float _nextFlightFootprintDiagnostic;
        readonly List<Vector3> _flightDiagnosticFeet = new List<Vector3>(4);
        SpaceVector3d KeepOutOfBodies(SpaceVector3d pos, SpaceSystemBuilder b, float clearance, Quaternion rotation)
        {
            foreach (var kv in b.Bodies)
            {
                var a = kv.Value;
                if (a == null || (a.kind != SpaceAnchor.Kind.Body && a.kind != SpaceAnchor.Kind.Star) || a.radius <= 0f) continue;
                var off = pos - a.position;
                double dist = off.Magnitude;
                if (dist < 1e-6) continue;
                var n = off / dist;
                // Close-up Tony's Moon: keep-out is a few metres above the displaced visual surface, not 1.02 * 500 km
                // (that would park the ship 10 km up and undo a 12 m takeoff / 500 m landing gate).
                double min = a.radius * clearance + 5.0, centerMin = -1.0;
                if (a.id == TonysMoonApproach.ActiveBodyId && TonysMoonApproach.IsClose)
                {
                    float surface = TonysMoonLanding.SampledSurfaceRadius(n.ToVector3());
                    float belly = 2f;
                    var built = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Builder : null;
                    if (built != null) belly = Mathf.Clamp(built.ShipModelBottom, 0.5f, 12f);
                    min = surface + belly;
                    centerMin = min;
                    // Close to ground, also protect the lower hull footprint. The previous center-only test could let the
                    // tail enter an uphill slope. Uses the VISIBLE hull bounds (ShipViewBounds, ~58 m radius for Mark_1);
                    // ShipModelBounds is the full pre-strip prefab (~860 m radius) and made the corners sample terrain hundreds of
                    // metres away, which lifted the ship (and charged shield damage) near mountains with nothing visible in the way.
                    // Corners are inset horizontally because the hull is not a box.
                    if (built != null && built.ShipModel != null && built.ShipViewBounds.size.sqrMagnitude > 1f &&
                        dist - surface < built.ShipViewRadius + 12f)
                    {
                        var bounds = built.ShipViewBounds;
                        const float footprintInset = 0.75f;
                        for (int i = 0; i < 4; i++)
                        {
                            var corner = new Vector3(bounds.center.x + ((i & 1) == 0 ? -bounds.extents.x : bounds.extents.x) * footprintInset,
                                bounds.min.y, bounds.center.z + ((i & 2) == 0 ? -bounds.extents.z : bounds.extents.z) * footprintInset);
                            Vector3 point = n.ToVector3() * (float)dist + rotation * corner;
                            float pointRadius = point.magnitude;
                            if (pointRadius < 1f) continue;
                            Vector3 direction = point / pointRadius;
                            float ground = TonysMoonLanding.SampledSurfaceRadius(direction);
                            float radialFactor = Vector3.Dot(direction, n.ToVector3());
                            if (radialFactor > 0.5f && pointRadius < ground)
                                min = System.Math.Max(min, dist + (ground - pointRadius) / radialFactor);
                        }
                    }
                    var director = SpaceFlightDirector.Instance;
                    if (!ShuttleFlight.IsFlownCraft && director != null && director.Docking != null && director.Docking.landingDiagnostics &&
                        dist - surface < 35.0 && Time.unscaledTime >= _nextFlightFootprintDiagnostic)
                    {
                        _nextFlightFootprintDiagnostic = Time.unscaledTime + 2f;
                        var ship = TonysMoonLandedFrame.FindShip();
                        if (ship != null && ShipRampGeometry.GearFeet(ship, _flightDiagnosticFeet) > 0)
                        {
                            var inv = Quaternion.Inverse(ship.rotation);
                            float low = float.PositiveInfinity, high = float.NegativeInfinity;
                            foreach (var foot in _flightDiagnosticFeet)
                            {
                                var p = n.ToVector3() * (float)dist + rotation * (inv * (foot - ship.position));
                                float gap = p.magnitude - TonysMoonLanding.SampledSurfaceRadius(p.normalized);
                                low = Mathf.Min(low, gap); high = Mathf.Max(high, gap);
                            }
                            Debug.Log($"[LandingDiag] flight footprint body={a.id} centerAgl={dist - surface:0.00}m bellyFloor={belly:0.00}m gearGapMin={low:0.00}m gearGapMax={high:0.00}m; gear samples do not cover the hull.");
                        }
                    }
                }
                if (dist >= min) continue;
                var nv = n.ToVector3();
                float inward = Vector3.Dot(Velocity, nv);
                float into = inward < 0f ? -inward : 0f;
                // A correction that comes only from the footprint corners (centre still above surface + belly) is a lift, not an impact:
                // no shield damage or bounce from the conservative box.
                bool footprintOnly = centerMin >= 0.0 && dist >= centerMin;
                if (into > 0f && !footprintOnly && SpaceShipIntegrity.TryTerrainImpact(into, out float bounce))
                {
                    Velocity -= nv * inward;
                    Velocity += nv * bounce;
                }
                else if (inward < 0f) Velocity -= nv * inward;
                pos = a.position + n * min;
            }
            return pos;
        }

        /// <summary>Clears free-orbit and any saved zoom that would not frame the visible hull, then snaps
        /// behind the ship at the start step (or the first step that stays outside the hull). No dedicated
        /// reset key exists; this runs when the controls are taken and 3P is shown for the first time.</summary>
        void ResetChaseCamera(SpaceFlightSettings.CameraSettings cam)
        {
            _orbit = Vector2.zero;
            _zoomVel = 0f;
            _camInit = false;
            var steps = cam != null ? cam.thirdPersonZoomSteps : null;
            if (steps == null || steps.Length == 0) { _zoomStep = 0; return; }
            var built = D != null ? D.Builder : null;
            float minDist = 1.3f * (built != null ? Mathf.Max(1f, built.ShipViewRadius) : 10f);
            int start = Mathf.Clamp(cam.thirdPersonStartStep, 0, steps.Length - 1);
            int pick = start;
            if (steps[start] < minDist)
            {
                for (int i = 0; i < steps.Length; i++)
                    if (steps[i] >= minDist) { pick = i; break; }
            }
            _zoomStep = pick;
            PlayerPrefs.SetInt(ZoomPref, _zoomStep);
            PlayerPrefs.Save();
            Debug.Log($"[Space] 3P camera reset: zoom step {_zoomStep} ({steps[_zoomStep]:0} m), hull radius {(built != null ? built.ShipViewRadius : 0f):0.#} m, orbit cleared.");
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
            else if (CockpitSeat.Occupied != null && CockpitSeat.Occupied.SeatHintOpacity > 0f && CanFly() && !UIState.BlocksGameplay)
            {
                string hint = $"{s.keys.takeControls}: Take the controls";
                var p = InteractionPromptHud.IdlePrompt;
                if (string.IsNullOrEmpty(p)) InteractionPromptHud.IdlePrompt = hint;
                else if (!p.Contains(hint)) InteractionPromptHud.IdlePrompt = p + "  ·  " + hint;
            }
            if (d == null || d.CameraRig == null || d.Origin == null || d.Builder == null) { _lastThirdPerson = false; return; }
            // Shuttle out: its own camera (chase or cockpit eye) whenever the player sits in it, flying or landed; on foot = the normal view.
            bool shuttleCam = ShuttleFlight.IsFlownCraft && ShuttleFlight.InSeat;
            bool shuttleEye = shuttleCam && ShuttleFlight.FirstPerson;
            bool chase = ShuttleFlight.IsFlownCraft ? shuttleCam : Controlling && ThirdPerson;
            var rig = d.CameraRig;
            if (chase != _lastThirdPerson)
            {
                if (chase)
                {
                    d.Builder.EnsureShipModel(s);
                    ShuttleBayShuttle.HideInExteriorCopy(d.Builder.ShipModel);
                    if (!_chaseResetDone) { ResetChaseCamera(s.cameras); _chaseResetDone = true; }
                    else _camInit = false;   // snap the *target* chase pose; the rig eases the visible camera to it
                }
                rig.RequestThirdPerson(chase, s.cameras);
                _lastThirdPerson = chase;
            }
            else if (chase && d.Builder.ShipModel == null)
            {
                // Mid-FTL system rebuild destroys the builder / 3P copy without changing the view flag.
                d.Builder.EnsureShipModel(s);
                ShuttleBayShuttle.HideInExteriorCopy(d.Builder.ShipModel);
            }
            else if (!rig.ViewBlending && rig.ThirdPerson != chase)
                rig.SetThirdPerson(chase);   // safety: stay in sync if something else flipped the flag
            // Keep the copy up for the whole blend so it does not pop out at the start or vanish mid-pull-in.
            bool showCopy = chase || rig.ThirdPerson || rig.ViewBlending || ShuttleFlight.IsFlownCraft;
            d.Builder.ShowShipModel(showCopy);
            rig.ChaseFirstPerson = shuttleEye;
            bool needChasePose = chase || (rig.ViewBlending && rig.BlendToThird);
            if (!needChasePose) return;
            if (shuttleEye) { ShuttleCockpitCamera(d, s, rig); return; }

            var o = d.Origin;
            var cam = s.cameras;
            float dt = Time.deltaTime;
            var shipRot = o.FocusRotation;
            var shipPos = o.FocusWorld;

            // Ship model with cosmetic bank into turns and a slight nose dip / lift under thrust.
            var ionCam = ShuttleFlight.Ion(s);
            float yawK = ionCam.yawRate > 0.01f ? AngularVelocity.y / ionCam.yawRate : 0f;
            float bankTarget = -yawK * cam.visualBankDeg - Thrust.x * cam.visualBankDeg * 0.5f;
            _mainShipVisualBank = Mathf.Lerp(_mainShipVisualBank, bankTarget, 1f - Mathf.Exp(-dt * 1.2f));
            var cosmetic = Quaternion.Euler(-Thrust.z * cam.visualPitchDeg, 0f, ShuttleFlight.IsFlownCraft ? bankTarget : _mainShipVisualBank);
            d.Builder.PoseShipModel(shipPos, shipRot, cosmetic);

            // Zoom: 4 steps, smoothed; never inside the visible hull, never so far the hull becomes a speck.
            var steps = cam.thirdPersonZoomSteps;
            if (_zoomStep < 0) _zoomStep = Mathf.Clamp(PlayerPrefs.GetInt(ZoomPref, cam.thirdPersonStartStep), 0, Mathf.Max(0, steps.Length - 1));
            float zoomMul = ShuttleFlight.IsFlownCraft ? Mathf.Max(0.01f, s.shuttle.chaseZoomScale) : 1f;
            float viewRadius = Mathf.Max(1f, d.Builder.ShipViewRadius);
            float minDist = viewRadius * 1.3f;
            float maxDist = Mathf.Max(viewRadius * 8f, minDist);
            float stepDist = (steps.Length > 0 ? steps[Mathf.Clamp(_zoomStep, 0, steps.Length - 1)] : 30f) * zoomMul;
            float wanted = Mathf.Clamp(stepDist, minDist, maxDist);
            if (!_camInit) _zoomDistance = wanted;
            _zoomDistance = Mathf.SmoothDamp(_zoomDistance, wanted, ref _zoomVel, Mathf.Max(0.01f, cam.zoomSmoothing), Mathf.Infinity, dt);

            // Free-look eases back behind the ship after a pause, or sooner while thrusting / steering.
            // Free-orbit stays put until the bound key (default Left Alt) is released (it must not yank the view while looking around).
            bool steering = Mouse.current != null && Mouse.current.rightButton.isPressed;
            bool thrusting = Thrust.sqrMagnitude > 0.05f;
            var orbitKey = S != null ? S.keys.thirdPersonFreeOrbit : Key.LeftAlt;
            bool orbitHold = Keyboard.current != null && orbitKey != Key.None && Keyboard.current[orbitKey].isPressed;
            if (!orbitHold && !_parkedOrbit && (steering || thrusting || Time.unscaledTime - _lastOrbitInput > cam.orbitRecenterDelay))
                _orbit = Vector2.Lerp(_orbit, Vector2.zero, 1f - Mathf.Exp(-dt * cam.orbitRecenterSpeed * (steering ? 4f : 1f)));

            var desired = shipRot * Quaternion.Euler(cam.thirdPersonPitch + _orbit.y, _orbit.x, 0f);
            float kLag = cam.thirdPersonLag > 0f ? 1f - Mathf.Exp(-dt / cam.thirdPersonLag) : 1f;
            _camRot = _camInit ? Quaternion.Slerp(_camRot, desired, kLag) : desired;
            var pivot = shipPos + shipRot * d.Builder.ShipViewCenter;
            var camPos = pivot + _camRot * new Vector3(0f, _zoomDistance * cam.thirdPersonHeight, -_zoomDistance);
            // Slight ship-attached look-ahead keeps the hull just below center. A 2x-distance look-at left the
            // reticle on empty space and, with a bad radius, parked the ship in a distant corner.
            var lookAt = pivot + shipRot * Vector3.forward * (_zoomDistance * 0.35f)
                + shipRot * Vector3.up * (_zoomDistance * cam.thirdPersonHeight * 0.15f);
            camPos = KeepChaseCameraAboveTerrain(camPos);
            var lookRot = Quaternion.LookRotation(lookAt - camPos, shipRot * Vector3.up);

            float speedK = ionCam.maxSpeed > 0f ? Mathf.Clamp01(Speed / ionCam.maxSpeed) : 0f;
            float fovWanted = cam.thirdPersonFov + cam.ionFovKick * speedK * speedK + cam.boostFovKick * Mathf.Max(0f, Boost - SublightLevel) + s.sublight.fovKick * SublightLevel;
            _fov = _camInit ? Mathf.Lerp(_fov, fovWanted, 1f - Mathf.Exp(-dt * 3f)) : fovWanted;
            _camInit = true;
            rig.SetChasePose(camPos, lookRot, _fov);
        }

        static Vector3 KeepChaseCameraAboveTerrain(Vector3 world)
        {
            var collider = TonysMoonPlanetForgeHook.LocalCollider;
            if (!TonysMoonApproach.IsClose || collider == null || !collider.Ready || collider.Source == null || collider.Frame == null)
                return world;
            var frame = collider.Frame;
            var local = frame.InverseTransformPoint(world);
            float radius = local.magnitude;
            if (radius < 1f || radius > collider.Source.BaseRadius + collider.Source.MaxReliefMeters + 100f) return world;
            var direction = local / radius;
            double surface = collider.Source.SampleSurfaceRadius(new Unity.Mathematics.double3(direction.x, direction.y, direction.z));
            float clearance = Mathf.Max(0.5f, Camera.main != null ? Camera.main.nearClipPlane * 2f : 0.5f);
            return radius < surface + clearance ? frame.TransformPoint(direction * ((float)surface + clearance)) : world;
        }

        /// <summary>Shuttle cockpit view: the camera sits at the pilot eye inside the shuttle model and looks where the seat look points,
        /// within the helm's look limits. The ship's own cabin is not drawn (the interior camera is culled), the hull is.</summary>
        void ShuttleCockpitCamera(SpaceFlightDirector d, SpaceFlightSettings s, SpaceCameraRig rig)
        {
            var o = d.Origin;
            var shipRot = o.FocusRotation;
            d.Builder.PoseShipModel(o.FocusWorld, shipRot, Quaternion.identity);   // no cosmetic bank: the eye is inside the hull
            var eye = d.Builder.ShipModelWorldPoint(s.shuttle.cockpitEyeInPrefab);
            if (_shuttleLook == null) _shuttleLook = DMI.Xenoarch.Player.PlayerRigLocator.Find() as DMI.Xenoarch.Player.FirstPersonController;
            float pitch = _shuttleLook != null ? _shuttleLook.Pitch : 0f;
            float yaw = _shuttleLook != null ? _shuttleLook.SeatYawOffset : 0f;
            float bank = _shuttleLook != null ? _shuttleLook.SeatBank : 0f;
            float fov = s.shuttle.cockpitFov > 1f ? s.shuttle.cockpitFov : rig.Interior != null ? rig.Interior.fieldOfView : 70f;
            _camInit = false;   // the chase camera re-snaps when V goes back to it
            rig.SetChasePose(eye, shipRot * Quaternion.Euler(pitch, yaw, bank), fov);
        }

        /// <summary>3P lead-reticle aim stick, -1..1. Zero is the ship's nose. The ship steers to follow this.</summary>
        public Vector2 AimStick => _stick;
        /// <summary>Max angle (deg) the 3P lead reticle can sit off the nose (stick at 1).</summary>
        public const float LeadMaxDeg = 22f;
        /// <summary>World direction of the 3P lead reticle: the nose plus the mouse lead. Zero stick = the nose.</summary>
        public Vector3 LeadAimDirection
        {
            get
            {
                var shipRot = D != null ? D.ShipRotation : Quaternion.identity;
                var lead = Quaternion.Euler(-_stick.y * LeadMaxDeg, _stick.x * LeadMaxDeg, 0f);
                return shipRot * lead * Vector3.forward;
            }
        }
        public bool CtrlOrbit => _ctrlOrbit;

        /// <summary>
        /// Project the aim reticle (MARK ring, ticks, diamond, cross, pitch / bank meters) into HUD / UI-toolkit panel pixels through the
        /// camera that is actually rendering. The aim is the true aim ray, the same one <see cref="SpaceTargeting"/> locks with: the
        /// ship's nose in the cockpit (and the shuttle cockpit eye), <see cref="LeadAimDirection"/> in the 3P chase view. The ray starts at
        /// the ship, so the point drawn is on it at the depth of the target it is aimed at (the lock / hover / tag, whose impostor
        /// sits at its own render distance). That keeps the ring on the lock brackets (both are projected from the camera) instead of
        /// drifting by the camera-to-ship parallax. Without a target it uses a fixed depth. inFront is false when the point is behind the
        /// camera (3P Ctrl orbit); in the cockpit it is clamped inside the panel so looking around never loses the reticle.
        /// </summary>
        public bool TryGetReticleScreen(Camera cam, float panelW, float panelH, out Vector2 ui, out bool inFront)
        {
            ui = new Vector2(panelW * 0.5f, panelH * 0.5f);
            inFront = true;
            if (cam == null) return false;
            var d = D;
            var o = d != null ? d.Origin : null;
            if (o == null) return false;
            var rig = d.CameraRig;
            // The view that is really on screen (the rig flips at the blend swap point, not at the key press).
            bool third = rig != null ? rig.ThirdPerson && !rig.ChaseFirstPerson : ThirdPerson;
            var shipRot = o.FocusRotation;
            var pivot = o.FocusWorld + (third ? shipRot * (d.Builder != null ? d.Builder.ShipViewCenter : Vector3.zero) : Vector3.zero);
            var lead = third ? Quaternion.Euler(-_stick.y * LeadMaxDeg, _stick.x * LeadMaxDeg, 0f) : Quaternion.identity;
            var dir = shipRot * lead * Vector3.forward;
            float far = third ? Mathf.Max(400f, _zoomDistance * 12f) : 20000f;
            if (d.Targeting != null) far = d.Targeting.AimDepthMeters(pivot, dir, far);
            var world = pivot + dir * far;
            var sp = cam.WorldToScreenPoint(world);
            var pr = cam.pixelRect;
            if (pr.width < 1f || pr.height < 1f) return false;
            inFront = sp.z > 0.05f;
            ui.x = (sp.x - pr.x) / pr.width * panelW;
            ui.y = (1f - (sp.y - pr.y) / pr.height) * panelH;
            if (!third)
            {
                // Cockpit: the head can look off the nose (seat yaw / rest pitch), so the nose is not always at screen centre.
                if (!inFront) { ui = new Vector2(panelW * 0.5f, panelH * 0.5f); inFront = true; }
                ui.x = Mathf.Clamp(ui.x, panelW * 0.12f, panelW * 0.88f);
                ui.y = Mathf.Clamp(ui.y, panelH * 0.12f, panelH * 0.88f);
            }
            return true;
        }

        /// <summary>True when the player has explicitly T-tagged a local target or plotted a body. Not an F4 soft-lock and not a nearby body.</summary>
        bool HasExplicitDestination()
        {
            var d = D;
            if (d != null && d.Targeting != null && d.Targeting.TaggedLocal != null) return true;
            var x = XenoarchRuntime.Session?.Exploration;
            return x != null && x.PlottedBody != null;
        }

        /// <summary>Starmap course lock, T-tagged local target, or in-system HUD lock. Not a soft hover and not an out-of-system star point.</summary>
        bool HasLockedDestination()
        {
            if (HasExplicitDestination()) return true;
            var locked = D != null && D.Targeting != null ? D.Targeting.Locked : null;
            if (locked == null || locked.type == SpaceTarget.Type.System) return false;
            return locked.anchor != null || locked.body != null;
        }

        /// <summary>Direction from the ship to the T-tagged / plotted destination, if one is set.</summary>
        bool TryLockedDestinationDir(out Vector3 dir)
        {
            dir = Vector3.zero;
            var d = D;
            var o = d != null ? d.Origin : null;
            if (o == null) return false;
            var x = XenoarchRuntime.Session?.Exploration;
            var pb = x != null ? x.PlottedBody : null;
            // A destination in another system has no local SpaceAnchor. Use exactly the galactic direction used by
            // the star HUD, independent of which authored or procedurally generated system owns the arrival body.
            if (pb != null && x.IsInterstellar(pb) &&
                (Drive == SpaceDrive.Ftl || d.Mode == SpaceFlightMode.FtlSpool || d.Mode == SpaceFlightMode.FtlJump))
            {
                var from = x.CurrentSystem;
                var targetSystem = x.Galaxy != null ? x.Galaxy.SystemOf(pb.Id) : null;
                if (from != null && targetSystem != null)
                {
                    dir = (targetSystem.galacticPosition - from.galacticPosition).normalized;
                    if (dir.sqrMagnitude > 0.5f) return true;
                }
            }
            if (_subTargetId != null && TrySubTarget(out var tgt, out _))
            {
                dir = (tgt - o.Focus).Normalized.ToVector3();
                return dir.sqrMagnitude > 0.5f;
            }
            if (d.Targeting != null)
            {
                if (d.Targeting.TryGetTaggedLocal(out var local, out _, out _))
                {
                    dir = (local - o.Focus).Normalized.ToVector3();
                    if (dir.sqrMagnitude > 0.5f) return true;
                }
            }
            if (pb != null && d.Builder != null && d.Builder.TryGetBodyPosition(pb.Id, out var bodyPos, out _))
            {
                dir = (bodyPos - o.Focus).Normalized.ToVector3();
                return dir.sqrMagnitude > 0.5f;
            }
            var hud = d.Targeting != null ? d.Targeting.Locked : null;
            if (hud != null && hud.type != SpaceTarget.Type.System)
            {
                if (hud.anchor != null)
                {
                    dir = (hud.anchor.position - o.Focus).Normalized.ToVector3();
                    if (dir.sqrMagnitude > 0.5f) return true;
                }
                if (hud.body != null && d.Builder != null && d.Builder.TryGetBodyPosition(hud.body.Id, out var hudPos, out _))
                {
                    dir = (hudPos - o.Focus).Normalized.ToVector3();
                    return dir.sqrMagnitude > 0.5f;
                }
            }
            return false;
        }

        /// <summary>Damped slerp toward a heading. Faster rates settle quicker, without a constant-speed snap at the end.</summary>
        static Quaternion SmoothRealign(Quaternion from, Quaternion to, float degPerSec, float dt)
        {
            if (degPerSec <= 0.01f || dt <= 0f) return from;
            float tau = 8f / degPerSec;
            float k = 1f - Mathf.Exp(-dt / Mathf.Max(0.05f, tau));
            return Quaternion.Slerp(from, to, k);
        }

        void ApplyEmptyTankLimits(ref Vector3 thrustIn, ref Vector3 turnIn, ref bool boostHeld)
        {
            // t1008u / t1009u: empty propulsion tank cuts main, translational and boost thrust (and drops sublight).
            // Weak attitude stays so the player can orient for a landing. Docking autopilot is left alone.
            if (AutopilotActive || !ShuttleTanks.PilotedTankEmpty) return;
            if (SublightEngaged) DropSublight(ShuttleFlight.IsFlownCraft ? "Shuttle out of fuel." : "Out of fuel.");
            _subCharge = 0f;
            _subRamp = 0f;
            SublightSpeed = 0f;
            SublightLevel = 0f;
            thrustIn = Vector3.zero;
            boostHeld = false;
            Boost = 0f;
            BoostHeld = false;
            Thrust = Vector3.zero;
            turnIn *= ShuttleTanks.EmptyAttitudeScale;
        }

        float _xferThisHold;
        bool _xferActive;
        /// <summary>HUD hint for the shuttle reserve -> main transfer (null when unavailable). Shown under LOW FUEL / OUT OF FUEL.</summary>
        public static string ReserveTransferHint { get; private set; }

        // Anthony, 4 Dec 2026 (t1012u): hold the transfer key while piloting the shuttle to pump the rover reserve into
        // the main tank. Rate and per-hold cap: SpaceFlightSettings.shuttle.reserveTransferPerSecond / reserveTransferPerHold.
        void TickReserveTransfer(float dt)
        {
            ReserveTransferHint = null;
            var s = SpaceFlightSettings.Active;
            if (!Controlling || !ShuttleFlight.IsFlownCraft || s == null || s.shuttle == null) { _xferThisHold = 0f; _xferActive = false; return; }
            Key key = s.keys.shuttleReserveTransfer;
            float cap = ShuttleTanks.MainCapacity, main = ShuttleTanks.Main, res = ShuttleTanks.Reserve;
            bool lowOrEmpty = ShuttleTanks.IsEmpty(main) || ShuttleTanks.IsLow01(cap > 0f ? main / cap : 0f);
            bool can = res > 0.01f && main < cap - 0.01f && key != Key.None;
            var kb = Keyboard.current;
            bool held = can && kb != null && kb[key].isPressed && !UIState.BlocksGameplay;
            if (!held)
            {
                if (_xferActive && _xferThisHold > 0.05f) Toast.Show($"Reserve transfer: +{_xferThisHold:0.#} u. Main {ShuttleTanks.Main:0}/{cap:0}, reserve {ShuttleTanks.Reserve:0}.", 3f);
                _xferThisHold = 0f; _xferActive = false;
                if (can && (lowOrEmpty || _xferActive)) ReserveTransferHint = $"HOLD {key.ToString().ToUpperInvariant()} · RESERVE TO MAIN ({res:0} u)";
                return;
            }
            float perHold = s.shuttle.reserveTransferPerHold;
            float want = Mathf.Max(0.1f, s.shuttle.reserveTransferPerSecond) * dt;
            if (perHold > 0f) want = Mathf.Min(want, perHold - _xferThisHold);
            want = Mathf.Min(want, cap - main);
            if (want > 0f)
            {
                float got = ShuttleTanks.TakeReserve(want);
                ShuttleTanks.AddMain(got);
                _xferThisHold += got;
                _xferActive = true;
            }
            ReserveTransferHint = perHold > 0f && _xferThisHold >= perHold - 0.01f
                ? $"TRANSFER DONE ({_xferThisHold:0} u) · RELEASE {key.ToString().ToUpperInvariant()}"
                : $"TRANSFERRING RESERVE TO MAIN · {ShuttleTanks.Main:0}/{cap:0}";
        }

        void TickFuelWarnings()
        {
            if (!Controlling) return;
            float units, cap;
            string lowMsg, emptyMsg;
            if (ShuttleFlight.IsFlownCraft)
            {
                units = ShuttleTanks.Main;
                cap = ShuttleTanks.MainCapacity;
                lowMsg = "Shuttle main tank low.";
                emptyMsg = ShuttleTanks.Reserve > 0.01f ? "Shuttle main tank empty. Hold " + SpaceFlightSettings.Active.keys.shuttleReserveTransfer + " to transfer from the reserve." : "Shuttle main tank empty. Call Emergency Fuel from Inventory.";
            }
            else
            {
                var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
                if (x == null || x.Ship == null) return;
                units = x.Ship.fuel;
                cap = x.Ship.fuelCapacity;
                lowMsg = "Ship fuel low.";
                emptyMsg = "Ship out of fuel. Call Emergency Fuel from Inventory to refill.";
            }
            float fuel01 = cap > 0f ? units / cap : 0f;
            if (ShuttleTanks.IsEmpty(units))
            {
                if (!_warnedFuelEmpty)
                {
                    _warnedFuelEmpty = true;
                    Toast.Show(emptyMsg, 5f);
                    UISound.Play(UISoundEvent.Error);
                }
            }
            else if (ShuttleTanks.IsLow01(fuel01))
            {
                if (!_warnedFuelLow)
                {
                    _warnedFuelLow = true;
                    Toast.Show(lowMsg, 3.5f);
                    UISound.Play(UISoundEvent.Error);
                }
            }
            else { _warnedFuelLow = false; _warnedFuelEmpty = false; }
        }

        void ToggleSublight()
        {
            if (SublightEngaged) { DropSublight("Sublight disengaged."); return; }
            if (ShuttleFlight.DeniesDrive("Sublight")) return;   // flyable shuttle: ion only
            var d = D; var s = S; var x = XenoarchRuntime.Session?.Exploration;
            if (d == null || d.Origin == null || d.Builder == null || !Controlling || AutopilotActive) return;
            if (x != null && ShuttleTanks.IsEmpty(x.Ship.fuel)) { DMI.Xenoarch.UI.Toast.Show("Sublight needs fuel.", 3f); return; }
            var o = d.Origin;
            BindSublightTarget();
            // Entering sublight with a lock: drop any leftover 3P lead so alignment can start immediately.
            if (HasLockedDestination()) _stick = Vector2.zero;
            // Ignore every body we are already inside (the Sun's drop sphere reaches past 1 AU, so a single
            // first match would ignore the Sun and then immediately drop out near Earth).
            _subIgnoreIds.Clear();
            foreach (var kv in d.Builder.Bodies)
            {
                var a = kv.Value;
                if (a == null || a.radius <= 0f) continue;
                if (SpaceVector3d.Distance(a.position, o.Focus) < TonysMoonApproach.SublightDropDistance(a, s)) _subIgnoreIds.Add(kv.Key);
            }
            var here = x != null ? x.Ship.currentBodyId : null;
            if (!string.IsNullOrEmpty(here)) _subIgnoreIds.Add(here);
            if (_subIgnoreIds.Count > 0) ShiftDiag("sublight ignore departures: " + string.Join(", ", _subIgnoreIds));
            SublightEngaged = true; _subCharge = 0f; _cruiseBlendT = 1f; _retargeting = false;
            _sublightGraceUntil = Time.unscaledTime + 0.35f;
            d.SetDrive(SpaceDrive.Sublight);
            ShiftDiag($"sublight engaged drive={d.Drive} target={SublightTargetName ?? "free"} cruise={_subCruise:0} m/s grace=0.35s");
            d.SetMode(SpaceFlightMode.SublightCruise);
            DMI.Xenoarch.UI.Toast.Show(SublightTargetName != null ? $"Sublight spooling: {SublightTargetName} (gold route, ~{SublightEta:0} s at x{d.SublightMultiplier:0.#} FTL time)" : "Sublight spooling.", 3f);
            if (s.general.verboseLog) Debug.Log($"[Space] Sublight engaged: cruise {_subCruise:0} m/s, target {(SublightTargetName ?? "free")}");
            SublightToggled?.Invoke(true);
        }

        float EffectiveCruise(SpaceFlightSettings.SublightSettings sub, float dt)
        {
            if (_cruiseBlendT < 1f)
            {
                float secs = sub.retargetSpeedBlendSeconds;
                _cruiseBlendT = secs <= 0.01f ? 1f : Mathf.MoveTowards(_cruiseBlendT, 1f, dt / secs);
                _subCruiseEff = _cruiseBlendT >= 1f ? _subCruise
                    : SpaceFlightMath.LogLerp(Mathf.Max(1f, _cruiseFrom), Mathf.Max(1f, _subCruise), Mathf.SmoothStep(0f, 1f, _cruiseBlendT));
            }
            else _subCruiseEff = _subCruise;
            return _subCruiseEff;
        }

        /// <summary>
        /// t1041u: the star map closed (Esc / hold Tab / map key) with a different plotted course or tag while in sublight.
        /// Rebinds the sublight target and turns onto it smoothly; sublight stays engaged, never starts FTL.
        /// Cleared course (nothing left to bind): cruise lock releases, the ship holds its current heading and speed.
        /// </summary>
        public void RetargetFromStarMap()
        {
            if (!SublightEngaged || AutopilotActive || !Controlling) return;
            if (ShuttleTanks.PilotedTankEmpty) return;   // empty-tank rules own this case (sublight is dropping)
            string oldId = _subTargetId; bool oldLocal = _subTargetLocal;
            float from = _subCruiseEff > 0f ? _subCruiseEff : _subCruise;
            bool has = BindSublightTarget();
            if (!has)
            {
                _cruiseFrom = Mathf.Max(1f, from);
                var settings = S;
                _subCruise = settings != null ? Mathf.Max(settings.ion.maxSpeed * 2f, settings.sublight.unlockedCruiseMps) : 20000f;
                _cruiseBlendT = 0f; _retargeting = false;
                CruiseLocked = false;
                ShiftDiag("star map: course cleared mid-sublight -> holding heading");
                DMI.Xenoarch.UI.Toast.Show("COURSE CLEARED: holding heading", 3f);
                return;
            }
            _cruiseFrom = from;
            _cruiseBlendT = Mathf.Abs(from - _subCruise) < 1f ? 1f : 0f;
            if (_subTargetId == oldId && _subTargetLocal == oldLocal) return;
            _retargeting = true;
            _retargetStart = Time.unscaledTime;
            _stick = Vector2.zero;
            ShiftDiag($"star map: course changed mid-sublight -> {SublightTargetName} cruise {from:0}->{_subCruise:0} m/s");
            DMI.Xenoarch.UI.Toast.Show($"COURSE CHANGED: {SublightTargetName ?? "target"}", 3f);
        }

        /// <summary>Used by the piloted FTL hold so a live sublight run is cleared before the jump starts.</summary>
        public void DropSublightForFtl() => DropSublight(null);

        void DropSublight(string message)
        {
            if (!SublightEngaged) return;
            ShiftDiag($"sublight dropped (was cruise={CruiseLocked}): {message ?? "silent"}");
            SublightEngaged = false;
            CruiseLocked = false;
            _subCharge = 0f;
            // Freeze any course-change speed blend where it is so the wind-down starts from the current speed.
            if (_cruiseBlendT < 1f && _subCruiseEff > 0f) _subCruise = _subCruiseEff;
            _cruiseBlendT = 1f; _retargeting = false;
            if (!string.IsNullOrEmpty(message)) DMI.Xenoarch.UI.Toast.Show(message, 3f);
            SublightToggled?.Invoke(false);
        }

        bool HasCruiseDestination()
        {
            var d = D;
            if (d == null || d.Origin == null || d.Builder == null) return false;
            if (d.Targeting != null && d.Targeting.TryGetTaggedLocal(out _, out _, out _)) return true;
            var plotted = XenoarchRuntime.Session?.Exploration?.PlottedBody;
            return plotted != null && d.Builder.TryGetBodyPosition(plotted.Id, out _, out _);
        }

        /// <summary>Bind the current T-tagged station / asteroid, else the plotted body, as the sublight / cruise target.</summary>
        bool BindSublightTarget()
        {
            var d = D; var s = S; var x = XenoarchRuntime.Session?.Exploration;
            if (d == null || d.Origin == null || d.Builder == null) return false;
            var o = d.Origin;
            // Gold route: a body plotted in this system sets the cruise so the trip takes FTL time × the sublight multiplier.
            _subTargetId = null; _subTargetLocal = false; SublightTargetName = null; SublightEta = -1f;
            var plotted = x != null ? x.PlottedBody : null;
            double dist = 0;
            if (d.Targeting != null && d.Targeting.TryGetTaggedLocal(out var lp, out float lr, out var ln))
            {
                // F4: a tagged station / asteroid wins; it has no FTL time, so cruise at the default sublight speed.
                dist = System.Math.Max(0.0, SpaceVector3d.Distance(lp, o.Focus) - System.Math.Max(lr, s.sublight.stationDropDistance));
                _subTargetId = d.Targeting.TaggedLocal.id; _subTargetLocal = true; SublightTargetName = ln;
            }
            else if (plotted != null && d.Builder.TryGetBodyPosition(plotted.Id, out var tp, out float tr))
            {
                dist = System.Math.Max(0.0, SpaceVector3d.Distance(tp, o.Focus) - TonysMoonApproach.SublightDropDistance(plotted.Id, tr, s));
                _subTargetId = plotted.Id; SublightTargetName = plotted.displayName;
            }
            else if (d.Targeting != null && d.Targeting.Locked != null && d.Targeting.Locked.type != SpaceTarget.Type.System)
            {
                var hud = d.Targeting.Locked;
                if (hud.body != null && d.Builder.TryGetBodyPosition(hud.body.Id, out var hp, out float hr))
                {
                    dist = System.Math.Max(0.0, SpaceVector3d.Distance(hp, o.Focus) - TonysMoonApproach.SublightDropDistance(hud.body.Id, hr, s));
                    _subTargetId = hud.body.Id; SublightTargetName = hud.name;
                }
                else if (hud.anchor != null)
                {
                    dist = System.Math.Max(0.0, SpaceVector3d.Distance(hud.anchor.position, o.Focus) - System.Math.Max(hud.anchor.radius, s.sublight.stationDropDistance));
                    _subTargetId = hud.id; _subTargetLocal = true; SublightTargetName = hud.name;
                }
            }
            if (_subTargetId != null && !_subTargetLocal && dist > 1.0)
            {
                float au = (float)(dist / System.Math.Max(1.0, s.scale.metersPerAU));
                var ftl = ShipFtlSequence.Active;
                float jump = ftl != null ? ftl.JumpSecondsFor(au) : Mathf.Lerp(5f, 15f, Mathf.Clamp01(au / 30f));
                _subCruise = SpaceFlightMath.SublightCruiseSpeed(dist, jump, d.SublightMultiplier);
                SublightEta = (float)(dist / System.Math.Max(1.0, _subCruise));
            }
            else _subCruise = _subTargetId == null ? Mathf.Max(1000f, s.sublight.unlockedCruiseMps) : s.sublight.cruiseAUPerMinute * s.scale.metersPerAU / 60f;
            _subCruise = Mathf.Max(_subCruise, s.ion.maxSpeed * 2f);
            if (_subTargetLocal && dist > 1.0) SublightEta = (float)(dist / System.Math.Max(1.0, _subCruise));
            return _subTargetId != null;
        }

        void EngageCruise()
        {
            if (CruiseLocked || !SublightEngaged || AutopilotActive) return;
            if (!BindSublightTarget() || _subTargetId == null) return;
            CruiseLocked = true;
            _cruiseSteerAt = 0f;
            ShiftDiag($"cruise locked -> {SublightTargetName ?? "target"} eta={SublightEta:0.0}s");
            DMI.Xenoarch.UI.Toast.Show(SublightTargetName != null ? $"Cruise locked: {SublightTargetName}." : "Cruise locked.", 2.5f);
        }

        void CancelCruise(string message, bool dropSublight)
        {
            if (!CruiseLocked && !(dropSublight && SublightEngaged)) return;
            ShiftDiag($"cruise cancelled drop={dropSublight}: {message}");
            CruiseLocked = false;
            if (dropSublight) DropSublight(message);
            else if (!string.IsNullOrEmpty(message)) DMI.Xenoarch.UI.Toast.Show(message, 3f);
        }

        void PulseOffTargetWarning(SpaceFlightSettings.SublightSettings sub)
        {
            float dur = Mathf.Max(0.5f, sub.cruiseWarnSeconds);
            if (Time.unscaledTime >= OffTargetWarningUntil)
                OffTargetWarningUntil = Time.unscaledTime + dur;
        }

        static void ShiftDiag(string msg) => UnityEngine.Debug.Log("[ShiftDiag] " + msg);

        /// <summary>
        /// Swept drop-out against every eligible body's (or station's) drop shell, before the ship is
        /// allowed to advance and before terrain keep-out. A single Sublight frame can cover tens of
        /// kilometres, so a point test at the start of the step can miss the shell and slam the terrain.
        /// On hit: clamp onto the outer surface, hard-cut to Ion approach speed, and grant a brief
        /// impact-damage grace so this drop cannot wreck the ship.
        /// </summary>
        bool TrySweepSublightDrop(SpaceVector3d start, ref SpaceVector3d end, ref Quaternion rot, SpaceSystemBuilder b, SpaceFlightSettings s)
        {
            if (b == null || s == null) return false;
            var sub = s.sublight;
            var proposed = end;
            bool haveTarget = _subTargetId != null;
            double bestT = double.PositiveInfinity;
            SpaceVector3d bestHit = start, bestCenter = start;
            string bestName = null;
            string bestBodyId = null;   // t771: body drops feed the arrival gate (stations don't stream a close-up)

            foreach (var kv in b.Bodies)
            {
                var a = kv.Value;
                if (a == null || a.radius <= 0f) continue;
                double dropR = TonysMoonApproach.SublightDropDistance(a, s);
                double dist = SpaceVector3d.Distance(start, a.position);
                if (_subIgnoreIds.Contains(kv.Key))
                {
                    if (dist > dropR * 1.05) _subIgnoreIds.Remove(kv.Key);
                    else continue;
                }
                // With a bound destination, only arrive at that body — not at Earth / the Sun on the way out.
                if (haveTarget && !_subTargetLocal && kv.Key != _subTargetId) continue;
                if (haveTarget && _subTargetLocal) continue;
                if (!SpaceFlightMath.SegmentHitsSphere(start, proposed, a.position, dropR, out double tHit, out var hit))
                    continue;
                if (tHit >= bestT) continue;
                bestT = tHit; bestHit = hit; bestCenter = a.position; bestName = a.displayName; bestBodyId = kv.Key;
            }

            void ConsiderDock(SpaceDockPoints dk)
            {
                if (dk == null) return;
                if (haveTarget && !_subTargetLocal) return;
                if (haveTarget && _subTargetLocal && dk.stationId != _subTargetId) return;
                var an = dk.Anchor;
                var ap = an != null ? an.position : (D != null && D.Origin != null ? D.Origin.ToSpace(dk.transform.position) : start);
                double dropR = System.Math.Max(sub.stationDropDistance, s.docking.popupRange);
                double dist = SpaceVector3d.Distance(start, ap);
                if (!string.IsNullOrEmpty(dk.stationId) && _subIgnoreIds.Contains(dk.stationId))
                {
                    if (dist > dropR * 1.05) _subIgnoreIds.Remove(dk.stationId);
                    else return;
                }
                if (!SpaceFlightMath.SegmentHitsSphere(start, proposed, ap, dropR, out double tHit, out var hit))
                    return;
                if (tHit >= bestT) return;
                bestT = tHit; bestHit = hit; bestCenter = ap; bestName = dk.displayName; bestBodyId = null;
            }
            if (b.Stations != null) foreach (var dk in b.Stations) ConsiderDock(dk);
            if (b.LandableDocks != null) foreach (var dk in b.LandableDocks) ConsiderDock(dk);

            if (double.IsPositiveInfinity(bestT))
            {
                if (SublightEngaged && _subTargetId != null && TrySubTarget(out var tp, out float tr))
                {
                    SublightEta = (float)(System.Math.Max(0.0, SpaceVector3d.Distance(tp, start) - TonysMoonApproach.SublightDropDistance(_subTargetId, tr, s)) / System.Math.Max(1.0, SublightSpeed));
                    // t771: start streaming the destination close-up a few seconds before the drop (no-op when too far).
                    var ah = s.arrivalHold;
                    if (ah != null && ah.enabled && !_subTargetLocal && SublightEta < ah.sublightPrewarmSeconds)
                        SpaceArrivalGate.Prewarm(_subTargetId, ah.sublightPrewarmSeconds + ah.sublightHoldMaxSeconds);
                }
                return false;
            }

            HardCutSublight(string.IsNullOrEmpty(bestName) ? "Sublight: dropping out." : ("Sublight: dropping out near " + bestName + "."));
            // t771: hold the drop-out tracers briefly only if this body's close-up isn't loaded yet.
            if (bestBodyId != null) SpaceArrivalGate.OnSublightDrop(bestBodyId);
            end = bestHit;
            var inward = (bestCenter - bestHit).Normalized;
            var look = inward.ToVector3();
            if (look.sqrMagnitude < 1e-6f) look = rot * Vector3.forward;
            else look.Normalize();
            var up = rot * Vector3.up;
            if (Mathf.Abs(Vector3.Dot(up, look)) > 0.98f) up = rot * Vector3.right;
            rot = Quaternion.LookRotation(look, up);
            float cap = IonApproachCap();
            Velocity = look * cap;
            ForwardSpeed = cap;
            AngularVelocity = Vector3.zero;
            return true;
        }

        void HardCutSublight(string message)
        {
            if (SublightEngaged) DropSublight(message);
            else if (!string.IsNullOrEmpty(message)) DMI.Xenoarch.UI.Toast.Show(message, 3f);
            CruiseLocked = false;
            _subCharge = 0f;
            _subRamp = 0f;
            SublightSpeed = 0f;
            SublightLevel = 0f;
            SublightEta = -1f;
            var d = D;
            if (d != null)
            {
                if (d.Drive == SpaceDrive.Sublight) d.SetDrive(SpaceDrive.Ion);
                if (d.Mode == SpaceFlightMode.SublightCruise) d.SetMode(SpaceFlightMode.Flying);
            }
            SpaceShipIntegrity.GrantTerrainImpactGrace(0.5f);
        }

        float IonApproachCap()
        {
            float cap = S != null && S.ion != null ? ShuttleFlight.Ion(S).maxSpeed : 2000f;
            float approach = TonysMoonApproach.IonSpeedLimit;
            if (approach > 0f) cap = Mathf.Min(cap, approach);
            return Mathf.Max(1f, cap);
        }

        // ---------------------------------------------------------------- F3 autopilot hooks (SpaceDocking)

        public void HaltMotion()
        {
            Velocity = Vector3.zero;
            ForwardSpeed = 0f;
            AngularVelocity = Vector3.zero;
            Thrust = Vector3.zero;
        }

        public void BeginAutopilot()

        {
            AutopilotActive = true;
            CruiseLocked = false;
            if (SublightEngaged) DropSublight(null);
            _subCharge = _subRamp = 0f; SublightSpeed = 0f; SublightLevel = 0f;
            BoostHeld = false; _boostKeyTime = _subKeyTime = 0f; _mousePitch = 0f; _stick = Vector2.zero;
        }

        public void EndAutopilot()
        {
            AutopilotActive = false;
            Velocity = Vector3.zero; ForwardSpeed = 0f; AngularVelocity = Vector3.zero; Thrust = Vector3.zero; KeyYawRoll = Vector2.zero;
        }

        public void SetExternalMotion(Vector3 velocity, Quaternion rotation)
        {
            Velocity = velocity;
            ForwardSpeed = Vector3.Dot(velocity, rotation * Vector3.forward);
        }

        static string FormatSpeed(float mps) => mps >= 10000f ? $"{mps / 1000f:0} km/s" : mps >= 1000f ? $"{mps / 1000f:0.0} km/s" : $"{mps:0} m/s";

        static string KeyName(Key key) => key switch
        {
            Key.LeftShift => "Shift", Key.RightShift => "RShift", Key.LeftCtrl => "Ctrl", Key.RightCtrl => "RCtrl",
            Key.LeftAlt => "Alt", Key.Space => "Space", Key.None => "-", _ => key.ToString()
        };

        // P4: the prompt line is rebuilt at most ~10x a second (plus immediately on a mode / target change), not every frame.
        float _promptAt; int _promptKey = int.MinValue; string _promptText;
        const float PromptInterval = 0.1f;

        /// <summary>Existing HUD prompt line. Hidden while the Survey Suite flight HUD is up, so the two do not overlap.</summary>
        void UpdatePrompt(bool third)
        {
            var tg = D != null ? D.Targeting : null;
            int pkey = (third ? 1 : 0) | (AutopilotActive ? 2 : 0) | (SublightEngaged ? 4 : 0) | (SublightLevel > 0f ? 8 : 0) | (Boost > 0.05f ? 16 : 0)
                       | (CruiseLocked ? 1 << 20 : 0) | (OffTargetWarningVisible ? 1 << 21 : 0)
                       | ((tg != null ? tg.StateStamp : 0) << 5);
            if (pkey == _promptKey && Time.unscaledTime < _promptAt && _promptText != null
                && ReferenceEquals(InteractionPromptHud.IdlePrompt, _promptText) && InteractionPromptHud.ForceIdlePrompt) return;
            _promptKey = pkey; _promptAt = Time.unscaledTime + PromptInterval;
            BuildPrompt(third);
            _promptText = InteractionPromptHud.IdlePrompt;
        }

        void BuildPrompt(bool third)
        {
            var k = S.keys;
            // Speed, target and Land/Dock live on the Survey Suite HUD / target banner while it is up.
            if (SpaceFlightHud.Visible)
            {
                var seat = CockpitSeat.Occupied;
                bool showSeatHint = !third && seat != null && seat.SeatHintOpacity > 0f && !ShuttleFlight.IsFlownCraft;
                InteractionPromptHud.IdlePrompt = showSeatHint ? seat.SeatHint : null;
                InteractionPromptHud.ForceIdlePrompt = showSeatHint;
                return;
            }
            string speed = SublightLevel > 0f
                ? $"SUBLIGHT {(SublightSpeed > 0f ? FormatSpeed(SublightSpeed) : "SPOOLING")}{(SublightTargetName != null ? $"  → {SublightTargetName}{(SublightEta >= 0f ? $" {SublightEta:0} s" : "")}" : "")}"
                : $"ION {Mathf.Abs(ForwardSpeed):0} m/s{(Boost > 0.05f ? "  BOOST" : "")}";
            if (OffTargetWarningVisible) speed = "SHIP OFF TARGET  ·  " + speed;
            else if (CruiseLocked) speed = $"CRUISE → {SublightTargetName ?? "target"}  ·  " + speed;
            var dock = D != null ? D.Docking : null;
            string land = dock != null ? dock.PromptFragment() : null;
            if (AutopilotActive)
            {
                InteractionPromptHud.IdlePrompt = $"{land ?? "AUTOPILOT"}  ·  {FormatSpeed(Velocity.magnitude)}";
                InteractionPromptHud.ForceIdlePrompt = true;
                return;
            }
            var tgtFrag = D != null && D.Targeting != null ? D.Targeting.PromptFragment() : null;   // F4 interim popup
            if (!string.IsNullOrEmpty(tgtFrag)) speed = $"{speed}  ·  {tgtFrag}";
            if (!string.IsNullOrEmpty(land)) speed = $"{speed}  ·  {land}";
            string shift = k.boost == k.sublight
                ? $"{KeyName(k.boost)}: tap sublight / hold cruise (T target) or boost"
                : $"Tap {KeyName(k.sublight)}: sublight  ·  Hold {KeyName(k.sublight)}: cruise  ·  Hold {KeyName(k.boost)}: boost";
            string common = $"{speed}  ·  W/S thrust  ·  A/D turn  ·  {KeyName(k.rollLeft)}/{KeyName(k.rollRight)} roll  ·  {KeyName(k.strafeLeft)}/{KeyName(k.strafeRight)} strafe  ·  {KeyName(k.moveUp)}/{KeyName(k.moveDown)} up/down  ·  Mouse: pitch  ·  {shift}";
            InteractionPromptHud.IdlePrompt = third
                ? $"{common}  ·  Mouse: aim (ship follows)  ·  Hold {KeyName(k.thirdPersonFreeOrbit)}: free orbit  ·  Wheel: zoom  ·  {k.toggleView}: cockpit  ·  {k.takeControls}: leave controls"
                : $"{common}  ·  Hold Alt: free look  ·  {k.toggleView}: chase view  ·  {k.takeControls}: leave controls";
            InteractionPromptHud.ForceIdlePrompt = true;
        }
    }
}
