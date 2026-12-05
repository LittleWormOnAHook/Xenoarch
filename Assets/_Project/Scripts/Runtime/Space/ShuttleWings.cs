using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Movement-driven Wing_Left / Wing_Right on every shuttle copy (flown, parked, refuel, recall).
    /// Rest pose is captured at bind (authored local Euler X is already 90 = vertical). Forward flight adds
    /// +forwardMax (default 90°) on local X so the exhaust tips aft of the real nose after PrefabNoseYaw.
    /// Reverse tips the other way, capped lower (default 45°). Q/E roll adds a damped opposite offset.
    /// Landed / descent / auto-land forces vertical. Afterburner FX stay parented to each nozzle.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(160)]
    public sealed class ShuttleWings : MonoBehaviour
    {
        const string LeftName = "Wing_Left";
        const string RightName = "Wing_Right";

        Transform _left, _right, _root;
        Quaternion _leftRest, _rightRest;
        float _leftAngle, _rightAngle, _leftVel, _rightVel;
        bool _bound, _loggedMissing;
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
            Vector3 vel = d.Pilot != null ? d.Pilot.Velocity : Vector3.zero;
            float roll = 0f;
            if (d.Pilot != null && model != null)
            {
                var fwd = model.forward;
                float rate = Vector3.Dot(d.Pilot.AngularVelocity, fwd);
                roll = Mathf.Clamp(rate / 1.2f, -1f, 1f);
            }
            w.Apply(vel, roll, Time.deltaTime);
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
            _leftVel = _rightVel = 0f;
            _lastPos = transform.position;   // no first-frame velocity spike on recall / refuel copies
            _bound = true;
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
            if (_forceVertical) { Apply(Vector3.zero, 0f, Time.deltaTime); return; }
            var d = SpaceFlightDirector.Instance;
            bool flown = d != null && d.Builder != null && (transform == d.Builder.ShipModel || transform.IsChildOf(d.Builder.ShipModel));
            if (flown) return;   // ShuttleFlight.TickFlown drives it with the pilot velocity
            // Recall / refuel flyer: use this root's motion.
            Vector3 vel = Vector3.zero;
            var rb = GetComponentInParent<Rigidbody>();
            if (rb != null) vel = rb.linearVelocity;
            else vel = (transform.position - _lastPos) / Mathf.Max(0.0001f, Time.deltaTime);
            _lastPos = transform.position;
            Apply(vel, 0f, Time.deltaTime);
        }

        Vector3 _lastPos;

        void SnapVertical()
        {
            _leftAngle = _rightAngle = 0f;
            _leftVel = _rightVel = 0f;
            if (_left != null) _left.localRotation = _leftRest;
            if (_right != null) _right.localRotation = _rightRest;
        }

        void Apply(Vector3 worldVel, float rollCmd, float dt)
        {
            if (!_bound || _left == null || _right == null) return;
            var cfg = SpaceFlightSettings.Active != null ? SpaceFlightSettings.Active.shuttle : null;
            if (cfg != null && !cfg.wingsEnabled) { SnapVertical(); return; }

            float fwdMax = cfg != null ? Mathf.Clamp(cfg.wingForwardMaxDeg, 0f, 90f) : 90f;
            float revMax = cfg != null ? Mathf.Clamp(cfg.wingReverseMaxDeg, 0f, 90f) : 45f;
            float rollMax = cfg != null ? Mathf.Clamp(cfg.wingRollMaxDeg, 0f, 90f) : 30f;
            float rate = cfg != null ? Mathf.Max(0.5f, cfg.wingFollowRate) : 8f;
            float speedRef = cfg != null ? Mathf.Max(0.5f, cfg.wingSpeedRef) : 12f;
            float pitchSign = cfg != null ? (cfg.wingPitchSign < 0f ? -1f : 1f) : 1f;
            float rollSign = cfg != null ? (cfg.wingRollSign < 0f ? -1f : 1f) : 1f;

            float targetL = 0f, targetR = 0f;
            if (!_forceVertical)
            {
                var nose = _root != null ? _root.forward : transform.forward;
                var up = _root != null ? _root.up : transform.up;
                float fwd = Vector3.Dot(worldVel, nose);
                float vert = Vector3.Dot(worldVel, up);
                float along = Mathf.Abs(fwd) + Mathf.Abs(vert) + 0.05f;
                float ratio = fwd / along;                         // -1..1, 0 when vertical motion dominates
                float speedK = Mathf.Clamp01(new Vector2(fwd, vert).magnitude / speedRef);
                float pitch01 = ratio * speedK;
                float pitch = pitch01 >= 0f ? pitch01 * fwdMax : pitch01 * revMax;
                pitch *= pitchSign;
                float roll = Mathf.Clamp(rollCmd, -1f, 1f) * rollMax * rollSign;
                targetL = pitch + roll;
                targetR = pitch - roll;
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
