using DMI.Xenoarch.Core;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.Player
{
    /// <summary>
    /// Xenoarch first-person controller (CharacterController + Input System). The FPS_Starter_Pack provides arms and
    /// animations only, so locomotion is ours; arms are driven by <see cref="FirstPersonArms"/>.
    /// Gravity is per scene (Moon 1.62, Mars 3.71, ship/hub 9.81) and set on the scene instance.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    [DisallowMultipleComponent]
    public sealed class FirstPersonController : MonoBehaviour, IPlayerRig, IPlayerSeat
    {
        [Header("References")]
        [SerializeField] private Camera viewCamera;
        [SerializeField] private Transform head;

        [Header("Movement")]
        public float walkSpeed = 3.2f;
        public float sprintSpeed = 5.8f;
        public float acceleration = 12f;
        public float jumpHeight = 1.0f;
        [Tooltip("Downward acceleration in m/s^2 (Earth 9.81, Moon 1.62, Mars 3.71).")]
        public float gravity = 9.81f;
        [Range(0f, 1f)] public float airControl = 0.35f;

        [Header("Look")]
        public float mouseSensitivity = 0.08f;
        public float stickSensitivity = 140f;
        [Tooltip("Max look-up angle (degrees).")]
        public float pitchLimit = 85f;
        [Tooltip("Max look-down angle (degrees).")]
        [Range(30f, 89f)] public float pitchDownLimit = 60f;

        CharacterController _cc;
        InputAction _move, _sprint, _jump;
        Vector3 _planarVelocity;
        float _verticalVelocity, _pitch;

        // Seated (cockpit chairs): no locomotion/gravity, CharacterController off, look clamped around the seat facing.
        bool _seatLook;
        float _seatYaw, _seatYawRange, _seatPitchDown, _seatPitchUp, _yawOffset, _standEyeY;
        public bool Seated { get; private set; }
        /// <summary>Space flight: while the mouse pitches the ship from the cockpit, the seat camera keeps its vertical angle.</summary>
        public static bool SeatPitchLocked;
        public static bool SeatYawLocked;
        public static float SeatFlightForwardYaw;
        public static float SeatFlightBank;
        float _seatFlightBank;
        /// <summary>Space flight: resting seat pitch (deg, + = down) and the rate (1/s) the view eases to it while pitch-locked. 0 rate = hold.</summary>
        public static float SeatRestPitch, SeatLevelRate;
        /// <summary>Seat-look mouse smoothing time (s), set by SpaceShipPilot while flying from the cockpit. 0 = raw (normal seated look).</summary>
        public static float SeatLookSmoothing;
        Vector2 _seatLookSm;
        public Vector3 SeatExitPosition { get; private set; }
        public float Pitch => _pitch;
        /// <summary>Yaw from the seat facing, degrees (negative = left). 0 when not seated.</summary>
        public float SeatYawOffset => _yawOffset;
        public float SeatFacingYaw => _seatYaw;
        public float SeatBank => _seatFlightBank;
        /// <summary>Camera height above the root while standing (prefab value).</summary>
        public float StandingEyeHeight => _standEyeY;

        public Transform Root => transform;
        public Camera ViewCamera => viewCamera != null ? viewCamera : (viewCamera = GetComponentInChildren<Camera>());
        public bool InputEnabled { get; private set; } = true;

        /// <summary>Horizontal speed in m/s (arms animation, footsteps).</summary>
        public float PlanarSpeed => _planarVelocity.magnitude;
        /// <summary>Horizontal velocity in world space (body locomotion blend).</summary>
        public Vector3 PlanarVelocity => _planarVelocity;
        /// <summary>Vertical velocity in m/s (positive = rising).</summary>
        public float VerticalVelocity => _verticalVelocity;
        public float SprintSpeed => sprintSpeed;
        public bool IsGrounded => _cc != null && (_cc.isGrounded || _probeGrounded);

        /// <summary>t783: optional external ground (streamed planet collision). Given the world feet point, returns the
        /// ground height there. After every move the controller keeps its feet on that surface: a capsule that ended up
        /// under it is put back on top with no vertical speed (no fall, no bounce), and while walking downhill it stays
        /// glued within the step height. Null = CharacterController collision only.</summary>
        public delegate bool GroundProbe(Vector3 feet, out float groundY);
        public static GroundProbe ExternalGround;
        /// <summary>Raised when the external ground had to lift the feet out from under the surface (metres lifted).</summary>
        public static event System.Action<FirstPersonController, float> ExternalGroundCorrected;
        bool _probeGrounded;
        public bool IsSprinting { get; private set; }
        /// <summary>Raised on the frame a jump starts.</summary>
        public event System.Action Jumped;

        void Awake()
        {
            _cc = GetComponent<CharacterController>();
            if (head == null && ViewCamera != null) head = ViewCamera.transform;
            // A small standing eye-height adjustment keeps the body below the camera without changing collision scale.
            if (head != null) head.localPosition += Vector3.up * 0.03f;
            _standEyeY = head != null ? head.localPosition.y : 1.6f;
            _move = new InputAction("Move", InputActionType.Value);
            _move.AddCompositeBinding("2DVector").With("Up", "<Keyboard>/w").With("Down", "<Keyboard>/s").With("Left", "<Keyboard>/a").With("Right", "<Keyboard>/d");
            _move.AddBinding("<Gamepad>/leftStick");
            _sprint = new InputAction("Sprint", InputActionType.Button);
            _sprint.AddBinding("<Keyboard>/leftShift");
            _sprint.AddBinding("<Gamepad>/leftStickPress");
            _jump = new InputAction("Jump", InputActionType.Button);
            _jump.AddBinding("<Keyboard>/space");
            _jump.AddBinding("<Gamepad>/buttonSouth");
        }

        void OnEnable()
        {
            _move.Enable(); _sprint.Enable(); _jump.Enable();
            UIState.ApplyCursor();
        }

        void OnDisable() { _move.Disable(); _sprint.Disable(); _jump.Disable(); }
        void OnDestroy() { _move.Dispose(); _sprint.Dispose(); _jump.Dispose(); }

        public void SetInputEnabled(bool enabled)
        {
            InputEnabled = enabled;
            if (!enabled) _planarVelocity = Vector3.zero;
        }

        public void Teleport(Vector3 position, Quaternion rotation)
        {
            if (Seated) EndSeat(); // spawn/load always stands the player up
            _cc.enabled = false;
            transform.SetPositionAndRotation(position, Quaternion.Euler(0f, rotation.eulerAngles.y, 0f));
            _cc.enabled = true;
            _planarVelocity = Vector3.zero;
            _verticalVelocity = 0f;
            _pitch = 0f;
            if (head != null) head.localRotation = Quaternion.identity;
        }

        void Update()
        {
            bool canAct = InputEnabled && !UIState.BlocksGameplay;
            float dt = Time.deltaTime;
            if (Seated)
            {
                _planarVelocity = Vector3.zero; _verticalVelocity = 0f; IsSprinting = false;
                if (canAct && _seatLook && !UIState.ConsoleCursor) SeatedLook(dt);
                return;
            }
            if (canAct) Look(dt);

            Vector2 mv = canAct ? Vector2.ClampMagnitude(_move.ReadValue<Vector2>(), 1f) : Vector2.zero;
            IsSprinting = canAct && _sprint.IsPressed() && mv.y > 0.1f;
            Vector3 wish = (transform.right * mv.x + transform.forward * mv.y) * (IsSprinting ? sprintSpeed : walkSpeed);
            bool grounded = _cc.isGrounded || _probeGrounded;
            float accel = acceleration * (grounded ? 1f : airControl);
            _planarVelocity = Vector3.MoveTowards(_planarVelocity, wish, accel * Mathf.Max(walkSpeed, 1f) * dt);

            if (grounded)
            {
                if (_verticalVelocity < 0f) _verticalVelocity = -2f; // stick to ground/slopes
                if (canAct && _jump.WasPressedThisFrame())
                {
                    _verticalVelocity = Mathf.Sqrt(2f * Mathf.Max(0.01f, gravity) * jumpHeight);
                    Jumped?.Invoke();
                }
            }
            _verticalVelocity -= gravity * dt;

            bool wasGrounded = grounded;
            var flags = _cc.Move((_planarVelocity + Vector3.up * _verticalVelocity) * dt);
            if ((flags & CollisionFlags.Above) != 0 && _verticalVelocity > 0f) _verticalVelocity = 0f;
            ApplyExternalGround(wasGrounded);
        }

        void ApplyExternalGround(bool wasGrounded)
        {
            _probeGrounded = false;
            var probe = ExternalGround;
            if (probe == null || _verticalVelocity > 0.01f || _cc == null || !_cc.enabled) return;
            float s = Mathf.Abs(transform.lossyScale.y);
            var feet = transform.TransformPoint(_cc.center) - Vector3.up * (_cc.height * 0.5f * s);
            if (!probe(feet, out float gy)) return;
            float gap = feet.y - gy; // + = above the ground
            // t794: a micro-penetration inside the CharacterController skin (0.03) is normal contact, not a fall: lifting by it every
            // frame popped the capsule and cleared its vertical speed on every bend. Only a real sink gets the lift.
            if (gap >= -(_cc.skinWidth + 0.02f) && gap < -0.01f)
            {
                _probeGrounded = true;
            }
            else if (gap < -0.01f)
            {
                // Under the surface: back on top, vertical speed cleared (stick speed only).
                transform.position += Vector3.up * (-gap);
                Physics.SyncTransforms();
                _verticalVelocity = -0.5f;
                _probeGrounded = true;
                ExternalGroundCorrected?.Invoke(this, -gap);
            }
            else if (gap <= _cc.skinWidth + 0.03f)
            {
                _probeGrounded = true;
            }
            else if (wasGrounded && !_cc.isGrounded && gap > 0.01f)
            {
                // t813: don't teleport the full remaining gap (the old +0.75 m snap hitched on every crater lip and downhill).
                // Stay glued within a step; on a slightly taller lip, pull one step and let the capsule catch the rest.
                if (gap <= _cc.stepOffset)
                {
                    transform.position -= Vector3.up * gap;
                    Physics.SyncTransforms();
                    _probeGrounded = true;
                }
                else if (gap <= _cc.stepOffset + 0.15f)
                {
                    transform.position -= Vector3.up * _cc.stepOffset;
                    Physics.SyncTransforms();
                    _probeGrounded = true;
                }
            }
            if (_probeGrounded)
            {
                // Stick into shallow slopes/folds with downward speed instead of a teleport, so downhill stays smooth.
                float stick = Mathf.Max(2f, _planarVelocity.magnitude * 1.4f);
                if (_verticalVelocity > -stick) _verticalVelocity = -stick;
            }
        }

        // ---------------------------------------------------------------- seat API (driven by Ship.CockpitSeat)
        /// <summary>Enter the seated state: movement, gravity and the CharacterController stop. The caller animates the
        /// pose with <see cref="SetSeatPose"/>, then calls <see cref="EnableSeatLook"/>.</summary>
        public void BeginSeat(Vector3 exitPosition)
        {
            if (!Seated)
            {
                SeatExitPosition = exitPosition;
                SnapshotLocomotion();
            }
            Seated = true; _seatLook = false;
            _planarVelocity = Vector3.zero; _verticalVelocity = 0f; IsSprinting = false;
            _cc.enabled = false;
        }

        /// <summary>Hard-set root position, yaw, view pitch and camera height (seated transitions only).</summary>
        public void SetSeatPose(Vector3 rootPosition, float yaw, float pitch, float eyeHeight)
        {
            if (!Seated) return;
            transform.SetPositionAndRotation(rootPosition, Quaternion.Euler(0f, yaw, 0f));
            _pitch = pitch;
            if (head != null)
            {
                head.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
                var lp = head.localPosition; lp.y = eyeHeight; head.localPosition = lp;
            }
        }

        /// <summary>Seated free-look, clamped to +-yawRange around seatYaw.</summary>
        public void EnableSeatLook(float seatYaw, float yawRange, float pitchDown, float pitchUp)
        {
            if (!Seated) return;
            _seatYaw = seatYaw; _seatYawRange = yawRange; _seatPitchDown = pitchDown; _seatPitchUp = pitchUp;
            _yawOffset = Mathf.Clamp(Mathf.DeltaAngle(seatYaw, transform.eulerAngles.y), -yawRange, yawRange);
            _seatLook = true;
        }

        /// <summary>t187u: moving seat (rover): move the seated root and turn the seat facing, keeping the free look offset.</summary>
        public void SetSeatFrame(Vector3 rootPosition, float seatYaw)
        {
            if (!Seated) return;
            _seatYaw = seatYaw;
            transform.SetPositionAndRotation(rootPosition, Quaternion.Euler(0f, _seatYaw + (_seatLook ? _yawOffset : 0f), 0f));
        }

        /// <summary>Leave the seated state at the current pose (camera height restored, CharacterController back on).</summary>
        public void EndSeat()
        {
            if (!Seated) return;
            Seated = false; _seatLook = false;
            if (head != null) { var lp = head.localPosition; lp.y = _standEyeY; head.localPosition = lp; }
            _cc.enabled = true;
            _planarVelocity = Vector3.zero; _verticalVelocity = 0f;
            RestoreLocomotion();
        }

        Vector3 _savedScale = Vector3.one;
        float _savedWalk, _savedSprint, _savedAccel, _savedGravity, _savedFov;
        bool _haveLocomotionSnapshot;

        void SnapshotLocomotion()
        {
            if (_haveLocomotionSnapshot) return;
            _savedScale = transform.localScale;
            _savedWalk = walkSpeed;
            _savedSprint = sprintSpeed;
            _savedAccel = acceleration;
            _savedGravity = gravity;
            _savedFov = ViewCamera != null ? ViewCamera.fieldOfView : 0f;
            _haveLocomotionSnapshot = true;
        }

        void RestoreLocomotion()
        {
            if (Time.timeScale > 1f) Time.timeScale = 1f;
            if (_haveLocomotionSnapshot)
            {
                transform.localScale = _savedScale;
                walkSpeed = _savedWalk;
                sprintSpeed = _savedSprint;
                acceleration = _savedAccel;
                gravity = _savedGravity;
                if (ViewCamera != null && _savedFov > 1f) ViewCamera.fieldOfView = _savedFov;
            }
            var rt = XenoarchRuntime.Instance;
            var env = rt != null ? rt.GetComponent<DMI.Xenoarch.Galaxy.EnvironmentDirector>() : null;
            if (env != null && env.Current != null) gravity = env.Current.gravity;
            _planarVelocity = Vector3.zero;
            IsSprinting = false;
            _haveLocomotionSnapshot = false;
        }

        /// <summary>Called when leaving the helm (even if still seated): undo flight side effects on timeScale / FOV / scale / speeds.</summary>
        public static void RestoreAfterFlight()
        {
            if (Time.timeScale > 1f) Time.timeScale = 1f;
            var rig = PlayerRigLocator.Find() as FirstPersonController;
            if (rig == null) return;
            if (!rig.Seated) rig.RestoreLocomotion();
            else
            {
                // Still in the chair: restore only global / view leaks (FOV, timeScale), keep the seat snapshot for EndSeat.
                if (rig.ViewCamera != null && rig._haveLocomotionSnapshot && rig._savedFov > 1f)
                    rig.ViewCamera.fieldOfView = rig._savedFov;
            }
        }

        void SeatedLook(float dt)
        {
            var delta = LookDelta(dt);
            if (SeatLookSmoothing > 0.001f && dt > 0f)
            {
                // exponential low-pass on the look rate: same total travel, spread over ~SeatLookSmoothing seconds (frame-rate independent)
                _seatLookSm = Vector2.Lerp(_seatLookSm, delta / dt, 1f - Mathf.Exp(-dt / SeatLookSmoothing));
                delta = _seatLookSm * dt;
            }
            else _seatLookSm = dt > 0f ? delta / dt : Vector2.zero;
            if (!SeatYawLocked) _yawOffset = Mathf.Clamp(_yawOffset + delta.x, -_seatYawRange, _seatYawRange);
            else
            {
                float forward = Mathf.DeltaAngle(_seatYaw, SeatFlightForwardYaw);
                float relative = Mathf.Clamp(Mathf.DeltaAngle(forward, _yawOffset) + delta.x * 0.5f, -15f, 15f);
                _yawOffset = forward + Mathf.Lerp(relative, 0f, 1f - Mathf.Exp(-dt * 2f));
            }
            transform.rotation = Quaternion.Euler(0f, _seatYaw + _yawOffset, 0f);
            if (!SeatPitchLocked) _pitch = Mathf.Clamp(_pitch - delta.y, -_seatPitchUp, _seatPitchDown);
            else
            {
                float rest = Mathf.Clamp(SeatRestPitch, -_seatPitchUp, _seatPitchDown);
                _pitch = Mathf.Clamp(_pitch - delta.y * 0.5f, Mathf.Max(-_seatPitchUp, rest - 10f), Mathf.Min(_seatPitchDown, rest + 10f));
                _pitch = Mathf.Lerp(_pitch, rest, 1f - Mathf.Exp(-dt * 2f));
            }
            _seatFlightBank = Mathf.Lerp(_seatFlightBank, SeatFlightBank, 1f - Mathf.Exp(-dt * 4f));
            if (head != null) head.localRotation = Quaternion.Euler(_pitch, 0f, _seatFlightBank);
        }

        Vector2 LookDelta(float dt)
        {
            var stick = Gamepad.current != null ? Gamepad.current.rightStick.ReadValue() : Vector2.zero;
            if (stick.sqrMagnitude > 0.01f) return stick * (stickSensitivity * dt);
            return (Mouse.current != null ? Mouse.current.delta.ReadValue() : Vector2.zero) * mouseSensitivity;
        }

        void Look(float dt)
        {
            Vector2 delta = LookDelta(dt);
            transform.Rotate(0f, delta.x, 0f, Space.Self);
            _pitch = Mathf.Clamp(_pitch - delta.y, -pitchLimit, Mathf.Min(pitchDownLimit, 60f)); // +pitch = looking down
            if (head != null) head.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
        }
    }
}
