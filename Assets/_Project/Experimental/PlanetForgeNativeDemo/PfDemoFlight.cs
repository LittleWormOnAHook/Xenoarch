// Planet Forge native demo copy - minimal free-flight controller (Priority Zero, 2026-12-14).
// Controls (new Input System):
//   Hold LMB or RMB + move mouse = look      Q / E = roll       W A S D = move       Space = up    Ctrl = down
//   Shift = boost (multiplies speed)          B = cycle boost range (x3 / x10 / x50 / x200)
//   Mouse wheel = scale the altitude->speed gain up/down (x1.1 per notch)
//   F1 = switch between this controller and the stock CW CwCameraMove/CwCameraLook rig     F3 = toggle HUD
//   P = toggle the above-ground-level probe (SgtSphereLandscape.GetLocalPoint, 4 Hz, only below 30 km)
// Speed (m/s) = clamp(altitudeAboveGround * gain, minSpeed, maxSpeed) * boost. So speed falls smoothly as you approach the ground
// and rises as you leave it, which lets one continuous flight go from ground level to space and back.
using CW.Common;
using SpaceGraphicsToolkit.Landscape;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.Experimental.PlanetForgeNativeDemo
{
    [DefaultExecutionOrder(-100)]
    public sealed class PfDemoFlight : MonoBehaviour
    {
        public float gain = 1.0f;                 // 1/s: altitude lengths per second
        public float minSpeed = 4f;               // m/s
        public float maxSpeed = 3.0e7f;           // m/s
        public float lookDegPerPixel = 0.1f;
        public float rollDegPerSecond = 45f;
        public float damping = 10f;
        public bool useAglProbe = true;
        public bool showHud = true;

        static readonly float[] BoostRanges = { 3f, 10f, 50f, 200f };
        int _boostIndex;
        bool _custom = true;
        Transform _cam;
        SgtSphereLandscape _land;
        CwCameraMove _stockMove;
        CwCameraLook _stockLook;
        Vector3 _vel;
        Vector2 _look; // smoothed pixels this frame
        float _roll;
        double _agl = -1;
        float _nextProbe;

        public static float LastAltitude;     // above sea-level radius (m)
        public static float LastAgl;          // above sampled ground (m), -1 if not sampled
        public static float LastSpeed;        // m/s
        public static float LastBoost = 1f;
        public static bool CustomActive = true;

        void Start()
        {
            _stockMove = FindAnyObjectByType<CwCameraMove>();
            _stockLook = FindAnyObjectByType<CwCameraLook>();
            _cam = _stockMove != null ? _stockMove.transform : (Camera.main != null ? Camera.main.transform : null);
            _land = FindAnyObjectByType<SgtSphereLandscape>();
            if (_cam == null) { Debug.LogError("[PFDemo] No camera found for PfDemoFlight"); enabled = false; return; }
            ApplyMode();
            Debug.Log("[PFDemo] Flight controller ready on '" + _cam.name + "' (landscape: " + (_land != null ? _land.name : "none") + ")");
        }

        void ApplyMode()
        {
            if (_stockMove != null) _stockMove.Listen = !_custom;
            if (_stockLook != null) _stockLook.Listen = !_custom;
            CustomActive = _custom;
        }

        void Update()
        {
            var kb = Keyboard.current; var ms = Mouse.current;
            if (_cam == null) return;
            if (kb != null)
            {
                if (kb.f1Key.wasPressedThisFrame) { _custom = !_custom; ApplyMode(); _vel = Vector3.zero; Debug.Log("[PFDemo] controller = " + (_custom ? "PF demo flight" : "stock CW rig")); }
                if (kb.f3Key.wasPressedThisFrame) showHud = !showHud;
                if (kb.bKey.wasPressedThisFrame) _boostIndex = (_boostIndex + 1) % BoostRanges.Length;
                if (kb.pKey.wasPressedThisFrame) { useAglProbe = !useAglProbe; _agl = -1; }
            }
            UpdateAltitude();
            if (!_custom) { LastSpeed = 0; return; }

            float dt = Time.unscaledDeltaTime;
            if (ms != null)
            {
                float wheel = ms.scroll.ReadValue().y;
                if (wheel != 0f) gain *= 1f + Mathf.Clamp(wheel / 120f, -1f, 1f) * 0.1f;
                gain = Mathf.Clamp(gain, 1e-4f, 1e4f);
            }

            // Look: hold LMB or RMB.
            Vector2 lookIn = Vector2.zero;
            if (ms != null && (ms.leftButton.isPressed || ms.rightButton.isPressed)) lookIn = ms.delta.ReadValue();
            float f = damping < 0f ? 1f : 1f - Mathf.Exp(-damping * dt);
            _look = Vector2.Lerp(_look, lookIn, f);
            float rollIn = 0f;
            if (kb != null) rollIn = (kb.qKey.isPressed ? 1f : 0f) - (kb.eKey.isPressed ? 1f : 0f);
            _roll = Mathf.Lerp(_roll, rollIn, f);
            _cam.Rotate(-_look.y * lookDegPerPixel, _look.x * lookDegPerPixel, 0f, Space.Self);
            _cam.Rotate(0f, 0f, _roll * rollDegPerSecond * dt, Space.Self);

            // Move.
            Vector3 dir = Vector3.zero;
            if (kb != null)
            {
                dir.z = (kb.wKey.isPressed || kb.upArrowKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed || kb.downArrowKey.isPressed ? 1f : 0f);
                dir.x = (kb.dKey.isPressed || kb.rightArrowKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed || kb.leftArrowKey.isPressed ? 1f : 0f);
                dir.y = (kb.spaceKey.isPressed ? 1f : 0f) - (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed ? 1f : 0f);
            }
            if (dir.sqrMagnitude > 1f) dir.Normalize();
            float refHeight = _agl >= 0 ? (float)_agl : LastAltitude;
            float speed = Mathf.Clamp(Mathf.Abs(refHeight) * gain, minSpeed, maxSpeed);
            bool boost = kb != null && (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed);
            LastBoost = boost ? BoostRanges[_boostIndex] : 1f;
            speed *= LastBoost;
            LastSpeed = speed;
            Vector3 target = _cam.TransformDirection(dir) * speed;
            _vel = Vector3.Lerp(_vel, target, f);
            _cam.position += _vel * dt;
        }

        void UpdateAltitude()
        {
            if (_land == null || _cam == null) return;
            var tr = _land.transform;
            float scale = tr.lossyScale.x;
            Vector3 local = tr.InverseTransformPoint(_cam.position);
            float r = local.magnitude;
            LastAltitude = (r - _land.Radius) * scale;
            if (useAglProbe && LastAltitude < 30000f && Time.unscaledTime >= _nextProbe && _land.IsActivated)
            {
                _nextProbe = Time.unscaledTime + 0.25f;
                double3 p = new double3(local.x, local.y, local.z);
                double3 dirn = math.normalize(p);
                double3 surf = _land.GetLocalPoint(dirn * _land.Radius);
                _agl = (math.length(p) - math.length(surf)) * scale;
            }
            else if (!useAglProbe || LastAltitude >= 30000f) _agl = -1;
            LastAgl = (float)_agl;
        }

        void OnGUI()
        {
            if (!showHud) return;
            var style = new GUIStyle(GUI.skin.label) { fontSize = 14 };
            style.normal.textColor = Color.white;
            string s = "PF native demo  |  alt " + Fmt(LastAltitude) + (LastAgl >= 0 ? "  agl " + Fmt(LastAgl) : "") +
                       "  |  speed " + Fmt(LastSpeed) + "/s  |  boost x" + BoostRanges[_boostIndex] + (LastBoost > 1f ? " ON" : "") +
                       "  |  gain " + gain.ToString("0.###") + "  |  ctrl " + (_custom ? "PF" : "stock") +
                       "  |  F3 hud  F1 ctrl  B boost  P agl  G gpuguard  F10 perf summary";
            GUI.Label(new Rect(8, Screen.height - 28, Screen.width - 16, 24), s, style);
        }

        static string Fmt(float m)
        {
            float a = Mathf.Abs(m);
            if (a >= 1000f) return (m / 1000f).ToString("0.0") + " km";
            return m.ToString("0.0") + " m";
        }
    }
}