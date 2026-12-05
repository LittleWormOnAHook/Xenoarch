using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Movement-driven Wing_Left / Wing_Right on every shuttle copy (flown, parked, refuel, recall).
    /// Rest pose is captured at bind (authored local Euler X is already 90 = vertical). The 3P visual is
    /// yawed 180° (PrefabNoseYaw) under the flight wrapper, so a raw positive local-X tilt would tip
    /// exhaust toward the nose. Pitch sign is measured at bind so W tips exhaust aft and S tips it
    /// forward. Space / Ctrl (vertical) keep the pods near that vertical rest. A/D yaw and Q/E roll add
    /// a damped opposite-pod offset; mouse pitch/yaw never does. Afterburner FX stay parented to each
    /// nozzle, so the flames follow the pod.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(160)]
    public sealed class ShuttleWings : MonoBehaviour
    {
        const string LeftName = "Wing_Left";
        const string RightName = "Wing_Right";

        Transform _left, _right, _root;
        Quaternion _leftRest, _rightRest;
        float _leftAngle, _rightAngle;
        float _pitchSign = -1f;
        bool _bound, _loggedMissing, _loggedSign;
        bool _forceVertical;
        float _nextRebind;
        static Transform s_flownModel;      // per-frame lookup cache for TickFlown
        static ShuttleWings s_flownWings;

        public static ShuttleWings Bind(Transform root, bool forceVertical = false)
        {
            if (root == null) return null;
            var w = root.GetComponent<ShuttleWings>();
            if (w == null) w = root.gameObject.AddComponent<ShuttleWings>();
            w._forceVertical = forceVertical;
            w.Capture(root);
            if (forceVertical) w.SnapVertical();
            w.enabled = true;
            return w;
        }

        public static void ForceVertical(Transform root)
        {
            if (root == null) return;
            if (!root.TryGetComponent<ShuttleWings>(out var w)) w = root.GetComponentInChildren<ShuttleWings>(true);   // not ??: fake null in the Editor
            if (w != null) { w._forceVertical = true; w.SnapVertical(); }
        }

        public static void TickFlown()
        {
            var d = SpaceFlightDirector.Instance;
            var model = d != null && d.Builder != null ? d.Builder.ShipModel : null;
            if (model == null) return;
            ShuttleWings w = s_flownModel == model ? s_flownWings : null;
            if (w == null)
            {
                if (!model.TryGetComponent(out w)) w = model.GetComponentInChildren<ShuttleWings>(true);   // not ??: fake null in the Editor
                if (w == null) w = Bind(model, false);
                s_flownModel = model; s_flownWings = w;
            }
            if (w == null) return;
            bool landed = ShuttleFlight.Instance != null &&
                          (ShuttleFlight.Instance.CurrentPhase == ShuttleFlight.Phase.Landed
                           || TonysMoonLanding.ShuttleTouchedDown
                           || TonysMoonLanding.IsDescending);
            w._forceVertical = landed;
            // Drive from the pilot's commands, not world velocity / AngularVelocity: W/S tilt the
            // pods, Space/Ctrl leave them vertical, and only A/D + Q/E split them. Mouse pitch/yaw
            // used to leak into a world-dot of Euler rates and twist the nacelles the wrong way.
            Vector3 thrust = d.Pilot != null ? d.Pilot.Thrust : Vector3.zero;
            Vector2 keyYawRoll = d.Pilot != null ? d.Pilot.KeyYawRoll : Vector2.zero;
            w.Apply(thrust.z, keyYawRoll.x, keyYawRoll.y, Time.deltaTime);
        }

        void Capture(Transform root)
        {
            _root = root;
            _left = FindNamed(root, LeftName);
            _right = FindNamed(root, RightName);
            if (_left == null || _right == null)
            {
                if (!_loggedMissing)
                {
                    _loggedMissing = true;
                    Debug.LogWarning($"[Shuttle] Wings: could not find {LeftName} and {RightName} under {root.name}.");
                }
                _bound = false;
                return;
            }
            _leftRest = _left.localRotation;
            _rightRest = _right.localRotation;
            _leftAngle = _rightAngle = 0f;
            _lastPos = transform.position;   // no first-frame velocity spike on recall / refuel copies
            MeasurePitchSign();
            _bound = true;
        }

        /// <summary>
        /// Which extra local-X sign tips exhaust (wing local +Z) toward the flight wrapper's aft
        /// (-_root.forward). The Mark_2 instance is yawed 180° under that wrapper, so the physical
        /// sign is typically -1. wingPitchSign of -1 then flips the measured result.
        /// </summary>
        void MeasurePitchSign()
        {
            float user = 1f;
            var cfg = SpaceFlightSettings.Active != null ? SpaceFlightSettings.Active.shuttle : null;
            if (cfg != null && cfg.wingPitchSign < 0f) user = -1f;
            float phys = -1f;
            if (_left != null && _left.parent != null && _root != null)
            {
                var aft = -_root.forward;
                var parent = _left.parent.rotation;
                var dPlus = parent * (_leftRest * Quaternion.Euler(10f, 0f, 0f)) * Vector3.forward;
                var dMinus = parent * (_leftRest * Quaternion.Euler(-10f, 0f, 0f)) * Vector3.forward;
                phys = Vector3.Dot(dPlus, aft) >= Vector3.Dot(dMinus, aft) ? 1f : -1f;
            }
            _pitchSign = phys * user;
            if (!_loggedSign)
            {
                _loggedSign = true;
                Debug.Log($"[Shuttle] Wings: pitch sign {_pitchSign:0} (W tips exhaust aft, S tips it forward).");
            }
        }

        void LateUpdate()
        {
            if (!_bound)
            {
                if (_root == null) _root = transform;
                if (Time.unscaledTime < _nextRebind) return;   // wings missing: retry once a second, not a hierarchy walk every frame
                _nextRebind = Time.unscaledTime + 1f;
                Capture(_root);
                if (!_bound) return;
            }
            // Parked / recall copies tick themselves. The flown model is also ticked from ShuttleFlight so
            // this is a fallback if that call is skipped for a frame.
            if (_forceVertical) { Apply(0f, 0f, 0f, Time.deltaTime); return; }
            var d = SpaceFlightDirector.Instance;
            bool flown = d != null && d.Builder != null && (transform == d.Builder.ShipModel || transform.IsChildOf(d.Builder.ShipModel));
            if (flown) return;   // ShuttleFlight.TickFlown drives it with the pilot commands
            // Recall / refuel flyer: use this root's motion. Vertical motion does not pitch the pods.
            Vector3 vel = Vector3.zero;
            var rb = GetComponentInParent<Rigidbody>();
            if (rb != null) vel = rb.linearVelocity;
            else vel = (transform.position - _lastPos) / Mathf.Max(0.0001f, Time.deltaTime);
            _lastPos = transform.position;
            var nose = _root != null ? _root.forward : transform.forward;
            var cfg = SpaceFlightSettings.Active != null ? SpaceFlightSettings.Active.shuttle : null;
            float speedRef = cfg != null ? Mathf.Max(0.5f, cfg.wingSpeedRef) : 12f;
            float fwdCmd = Mathf.Clamp(Vector3.Dot(vel, nose) / speedRef, -1f, 1f);
            Apply(fwdCmd, 0f, 0f, Time.deltaTime);
        }

        Vector3 _lastPos;

        void SnapVertical()
        {
            _leftAngle = _rightAngle = 0f;
            if (_left != null) _left.localRotation = _leftRest;
            if (_right != null) _right.localRotation = _rightRest;
        }

        void Apply(float fwdCmd, float yawCmd, float rollCmd, float dt)
        {
            if (!_bound || _left == null || _right == null) return;
            var cfg = SpaceFlightSettings.Active != null ? SpaceFlightSettings.Active.shuttle : null;
            if (cfg != null && !cfg.wingsEnabled) { SnapVertical(); return; }

            float fwdMax = cfg != null ? Mathf.Clamp(cfg.wingForwardMaxDeg, 0f, 90f) : 90f;
            float revMax = cfg != null ? Mathf.Clamp(cfg.wingReverseMaxDeg, 0f, 90f) : 45f;
            float rollMax = cfg != null ? Mathf.Clamp(cfg.wingRollMaxDeg, 0f, 90f) : 30f;
            float yawMax = cfg != null ? Mathf.Clamp(cfg.wingYawMaxDeg, 0f, 90f) : 20f;
            float rate = cfg != null ? Mathf.Max(0.5f, cfg.wingFollowRate) : 8f;
            float rollSign = cfg != null ? (cfg.wingRollSign < 0f ? -1f : 1f) : 1f;
            float yawSign = cfg != null ? (cfg.wingYawSign < 0f ? -1f : 1f) : 1f;

            float targetL = 0f, targetR = 0f;
            if (!_forceVertical)
            {
                // W/S only. Space (up) and Ctrl (down) stay near the vertical rest — down must not
                // cock the nacelles upward.
                float pitch01 = Mathf.Clamp(fwdCmd, -1f, 1f);
                float pitch = pitch01 >= 0f ? pitch01 * fwdMax : pitch01 * revMax;
                pitch *= _pitchSign;
                float yaw = Mathf.Clamp(yawCmd, -1f, 1f) * yawMax * yawSign;
                float roll = Mathf.Clamp(rollCmd, -1f, 1f) * rollMax * rollSign;
                targetL = pitch + roll + yaw;
                targetR = pitch - roll - yaw;
            }

            float k = 1f - Mathf.Exp(-rate * Mathf.Max(0f, dt));
            _leftAngle = Mathf.Lerp(_leftAngle, targetL, k);
            _rightAngle = Mathf.Lerp(_rightAngle, targetR, k);
            _left.localRotation = _leftRest * Quaternion.Euler(_leftAngle, 0f, 0f);
            _right.localRotation = _rightRest * Quaternion.Euler(_rightAngle, 0f, 0f);
        }

        static Transform FindNamed(Transform root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root;
            var all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
                if (all[i] != null && all[i].name == name) return all[i];
            return null;
        }
    }
}
