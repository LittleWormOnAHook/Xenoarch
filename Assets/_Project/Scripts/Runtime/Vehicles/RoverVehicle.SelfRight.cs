using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.Vehicles
{
    /// <summary>
    /// Grasshopper stability helpers (Dec 4 resize pass): local planet up, a gentle self-right / unstick, the wheelie guard,
    /// hull-aware park distance and the door-entry eye clearance. Tuning lives in <see cref="RoverPhysicsProfile"/> (wide ranges).
    /// <para>Self-right: a rover that is tipped past Self Right Angle (measured from local planet up, and not just lying on a
    /// slope with 2+ wheels down aligned to it) and nearly stopped for Self Right Delay seconds, or any time the driver holds
    /// the right key (G), gets a capped righting angular acceleration plus a small lift along local up; it ends when upright,
    /// after Self Right Seconds (then a pause), and it never runs while the body is kinematic. Planet gravity on Tony's Moon is
    /// only ~0.44 m/s^2, so the passive restoring torque there is tiny: the assist is acceleration based (mass independent).</para>
    /// </summary>
    public sealed partial class RoverVehicle
    {
        [Header("Self-right (tuning: RoverPhysicsProfile)")]
        [Tooltip("Hold while seated to right the rover (gamepad: West button).")]
        public Key rightKey = Key.G;

        Vector3 _upAxis = Vector3.up;
        Vector3 _groundN = Vector3.up;
        int _groundWheels;
        float _pitchRelDeg;
        bool _tipped, _righting;
        float _tippedFor, _rightStart, _rightCooldownUntil;
        float _doorTopLocalY; bool _doorTopKnown;

        /// <summary>Local planet up in the rover's world (SeamlessSurface.Up while landed on a seamless body, else world up).</summary>
        public Vector3 UpAxis => _upAxis;
        /// <summary>Angle between the rover's up and local planet up (degrees), refreshed every physics step.</summary>
        public float TiltDeg { get; private set; }
        /// <summary>True while the self-right assist is acting.</summary>
        public bool SelfRighting => _righting;

        void RefreshUp()
        {
            var u = SeamlessSurface.Landed ? SeamlessSurface.UpAt(transform.position) : Vector3.up;
            _upAxis = u.sqrMagnitude > 0.25f ? u.normalized : Vector3.up;
        }

        bool RightKeyHeld()
        {
            if (_state != State.Driving || !_powered || _player == null || !_player.InputEnabled || UIState.BlocksGameplay) return false;
            var kb = Keyboard.current; var gp = Gamepad.current;
            return (kb != null && kb[rightKey].isPressed) || (gp != null && gp.buttonWest.isPressed);
        }

        Vector3 SelfRightTarget(Vector3 wup) => (_groundWheels >= 2 && !_tipped) ? _groundN : wup;

        /// <summary>Reads wheel contacts and decides whether a righting attempt starts or stops. Called once per physics step.</summary>
        void SelfRightSense(Vector3 wup)
        {
            var p = _profile;
            float dt = Time.fixedDeltaTime;
            var tup = transform.up;
            TiltDeg = Vector3.Angle(tup, wup);

            int gc = 0; var nSum = Vector3.zero;
            for (int i = 0; i < wheels.Count; i++)
            {
                var w = wheels[i];
                if (w == null || w.collider == null) continue;
                if (w.collider.GetGroundHit(out var hit)) { gc++; nSum += hit.normal; }
            }
            _groundWheels = gc;
            _groundN = gc > 0 && nSum.sqrMagnitude > 1e-4f ? nSum.normalized : wup;
            float rel = gc >= 2 ? Vector3.Angle(tup, _groundN) : TiltDeg;
            var f3 = rig != null ? rig.forward : transform.forward;
            _pitchRelDeg = Mathf.Asin(Mathf.Clamp(Vector3.Dot(f3, gc >= 2 ? _groundN : wup), -1f, 1f)) * Mathf.Rad2Deg;

            bool enabled = p == null || p.selfRight;
            float limit = p != null ? p.selfRightAngle : 32f;
            float vmax = p != null ? p.selfRightMaxSpeed : 2f;
            bool slow = _rb.linearVelocity.magnitude < vmax && _rb.angularVelocity.magnitude < 1.5f;
            _tipped = enabled && TiltDeg > limit && (gc < 2 || rel > 16f);
            if (_tipped && slow) _tippedFor += dt; else _tippedFor = Mathf.Max(0f, _tippedFor - 2f * dt);

            bool keyHeld = enabled && RightKeyHeld();
            float delay = p != null ? p.selfRightDelay : 1.2f;
            if (!_righting)
            {
                bool want = keyHeld ? (rel > 4f || TiltDeg > 4f) : (enabled && _tippedFor >= delay);
                if (want && Time.time >= _rightCooldownUntil)
                {
                    _righting = true; _rightStart = Time.time;
                    Debug.Log($"[RoverRight] start: tilt {TiltDeg:0} deg, vs ground {rel:0} deg, wheels down {gc}/{wheels.Count}, speed {_rb.linearVelocity.magnitude:0.0} m/s, key {keyHeld}");
                    if (_state != State.Parked) Toast.Show("Righting the rover...", 2f);
                }
            }
            else
            {
                float maxSec = p != null ? p.selfRightSeconds : 6f;
                bool upright = Vector3.Angle(tup, SelfRightTarget(wup)) < 5f;
                bool timeout = !keyHeld && Time.time - _rightStart > maxSec;
                bool released = !keyHeld && !_tipped;
                if (!enabled || upright || timeout || released)
                {
                    _righting = false; _tippedFor = 0f;
                    _rightCooldownUntil = Time.time + (timeout ? 3f : 0.4f);
                    Debug.Log($"[RoverRight] end: {(upright ? "upright" : timeout ? "timed out" : "released")}, tilt {TiltDeg:0} deg, wheels down {gc}/{wheels.Count}");
                }
            }
        }

        /// <summary>Gentle righting about the axis that turns the rover's up toward the target, capped rate and acceleration.</summary>
        void SelfRightApply(Vector3 wup, float g)
        {
            if (!_righting) return;
            var p = _profile;
            var tup = transform.up;
            var target = SelfRightTarget(wup);
            var axisV = Vector3.Cross(tup, target);
            float sin = axisV.magnitude;
            float ang = Mathf.Atan2(sin, Vector3.Dot(tup, target));
            Vector3 axis;
            if (sin > 1e-3f) axis = axisV / sin;
            else
            {
                axis = Vector3.ProjectOnPlane(transform.forward, target);
                axis = axis.sqrMagnitude > 1e-4f ? axis.normalized : transform.forward;   // upside down: roll about the long axis
            }
            float maxRate = p != null ? p.selfRightMaxRate : 1f;
            float maxAcc = p != null ? p.selfRightAccel : 3f;
            var wDes = axis * Mathf.Min(maxRate, ang * 1.5f);
            var w = _rb.angularVelocity;
            var wTilt = w - target * Vector3.Dot(w, target);   // leave the spin about the target up (yaw) alone
            _rb.AddTorque(Vector3.ClampMagnitude((wDes - wTilt) * 4f, maxAcc), ForceMode.Acceleration);

            float liftG = p != null ? p.selfRightLift : 2f;
            float angDeg = ang * Mathf.Rad2Deg;
            if (liftG > 0f && angDeg > 8f && Vector3.Dot(_rb.linearVelocity, wup) < 1f)
                _rb.AddForce(wup * (liftG * g * Mathf.Clamp01((angDeg - 8f) / 12f)), ForceMode.Acceleration);
            if (_rb.IsSleeping()) _rb.WakeUp();
        }

        /// <summary>The parked settle-to-sleep must not freeze a rover that is lying tipped (or being righted).</summary>
        bool SleepAllowed() => !_righting && !_tipped;

        /// <summary>Wheelie guard: 1 normally, fading to 0 as the nose lifts past the profile angle above the ground the wheels stand on.</summary>
        float WheelieGuardScale()
        {
            float guard = _profile != null ? _profile.wheelieGuardDeg : 10f;
            if (guard <= 0.01f || _pitchRelDeg <= guard) return 1f;
            return Mathf.Clamp01(1f - (_pitchRelDeg - guard) / 12f);
        }

        /// <summary>Half the hull length in world metres (the chassis box length; scale aware).</summary>
        float HullHalfLength()
        {
            if (chassis == null) return 1.5f;
            var ls = chassis.transform.lossyScale;
            return Mathf.Max(0.5f, 0.5f * chassis.size.z * Mathf.Abs(ls.z));
        }

        /// <summary>Emergency-call stopping distance (rover centre to player): the old fixed 6 m, or the hull half length plus 3 m if larger.</summary>
        float ParkDistance => Mathf.Max(AutoParkDistance, HullHalfLength() + 3f);

        /// <summary>Root scale the prefab's deploy distance (RoverDirector / item asset: 14 m) was authored at; deploy spacing follows the live scale.</summary>
        const float AuthoredRootScale = 0.5f;

        void CaptureDoorTop()
        {
            _doorTopKnown = false;
            if (door == null) return;
            var saved = door.localRotation;
            door.localRotation = doorClosed;
            var b = Bounds(door.GetComponentsInChildren<Renderer>(true));
            door.localRotation = saved;
            _doorTopLocalY = transform.InverseTransformPoint(new Vector3(b.center.x, b.max.y, b.center.z)).y;
            _doorTopKnown = true;
        }

        /// <summary>Best-fit ground plane normal under the wheels (rays down from above; the rover and <paramref name="ignore"/> are skipped).
        /// False if fewer than 3 wheels find ground. Used to lay a freshly deployed rover on the slope instead of flat in world space.</summary>
        bool GroundPlaneNormal(Transform ignore, out Vector3 n)
        {
            n = Vector3.up;
            int cnt = 0; var pts = new Vector3[wheels.Count];
            for (int i = 0; i < wheels.Count; i++)
            {
                var w = wheels[i];
                if (w == null || w.collider == null) continue;
                if (!Ground(w.collider.transform.position, ignore, out var h)) return false;
                pts[cnt++] = h.point;
            }
            if (cnt < 3) return false;
            var c = Vector3.zero;
            for (int i = 0; i < cnt; i++) c += pts[i];
            c /= cnt;
            float sxx = 0f, szz = 0f, sxz = 0f, sxy = 0f, szy = 0f;
            for (int i = 0; i < cnt; i++)
            {
                float x = pts[i].x - c.x, z = pts[i].z - c.z, y = pts[i].y - c.y;
                sxx += x * x; szz += z * z; sxz += x * z; sxy += x * y; szy += z * y;
            }
            float det = sxx * szz - sxz * sxz;
            if (Mathf.Abs(det) < 1e-4f) return false;
            float a = (sxy * szz - szy * sxz) / det, b = (szy * sxx - sxy * sxz) / det;   // height = a*x + b*z
            n = new Vector3(-a, 1f, -b).normalized;
            return true;
        }

        /// <summary>Camera height (above the player root) that clears the top of the doorway while gliding through it: a smaller rover has a
        /// lower door, so the camera ducks instead of clipping the frame. Never taller than <paramref name="eye"/>.</summary>
        float DoorEye(float eye)
        {
            if (!_doorTopKnown || doorInside == null) return eye;
            float top = transform.TransformPoint(new Vector3(0f, _doorTopLocalY, 0f)).y;
            return Mathf.Clamp(top - doorInside.position.y - 0.1f, 0.9f, eye);
        }
    }
}
