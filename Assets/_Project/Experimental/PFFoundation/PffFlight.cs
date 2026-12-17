// PFFoundation free flight (port of the Phase 0 PfDemoFlight) with a UI Toolkit HUD (UIDocument; the Phase 0 IMGUI HUD stays in
// A:\Xenoarch untouched). Controls: hold LMB/RMB + mouse = look, Q/E roll, WASD move, Space up, Ctrl down, Shift boost,
// B boost range, wheel = speed gain, F1 PFF flight vs stock CW rig, F3 HUD, P ground probe, G GPU guard, F10 perf snapshot,
// F2 = start/stop the scripted route (same route the automated runs use).
using CW.Common;
using SpaceGraphicsToolkit.Landscape;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [DefaultExecutionOrder(-100)]
    public sealed class PffFlight : MonoBehaviour
    {
        public float gain = 1f, minSpeed = 4f, maxSpeed = 3.0e7f, lookDegPerPixel = 0.1f, rollDegPerSecond = 45f, damping = 10f;
        public bool useAglProbe = true, showHud = true;
        static readonly float[] Boosts = { 3f, 10f, 50f, 200f };
        int _bi; bool _custom = true;
        CwCameraMove _sm; CwCameraLook _sl; SgtSphereLandscape _land;
        Vector3 _vel; Vector2 _look; float _roll, _nextProbe; double _agl = -1;
        Label _hud; float _nextHud;
        public static float Alt, Agl = -1, Speed, Boost = 1f;

        void Start()
        {
            _sm = FindAnyObjectByType<CwCameraMove>(); _sl = FindAnyObjectByType<CwCameraLook>();
            PffNav.Cam = _sm != null ? _sm.transform : (Camera.main != null ? Camera.main.transform : null);
            _land = FindAnyObjectByType<SgtSphereLandscape>(); PffNav.Land = _land;
            if (PffNav.Cam == null) { enabled = false; return; }
            Apply(); BuildHud();
        }

        void BuildHud()
        {
            var ps = Resources.Load<PanelSettings>("UI/XenoarchPanelSettings");
            if (ps == null) { Debug.LogWarning("[PFF] UI/XenoarchPanelSettings not found; HUD off"); return; }
            var go = new GameObject("PFF HUD (UI Toolkit)"); go.SetActive(false); go.transform.SetParent(transform, false);
            var doc = go.AddComponent<UIDocument>(); doc.panelSettings = ps; doc.sortingOrder = 100; go.SetActive(true);
            _hud = new Label { name = "pff-hud" };
            var s = _hud.style; s.position = Position.Absolute; s.left = 8; s.right = 8; s.bottom = 6; s.fontSize = 14; s.color = Color.white;
            s.backgroundColor = new Color(0, 0, 0, 0.45f); s.paddingLeft = 6; s.paddingRight = 6; s.paddingTop = 2; s.paddingBottom = 2; s.whiteSpace = WhiteSpace.Normal;
            doc.rootVisualElement.pickingMode = PickingMode.Ignore; _hud.pickingMode = PickingMode.Ignore;
            doc.rootVisualElement.Add(_hud);
        }

        void Apply() { if (_sm != null) _sm.Listen = !_custom; if (_sl != null) _sl.Listen = !_custom; }

        void Update()
        {
            var kb = Keyboard.current; var ms = Mouse.current; var cam = PffNav.Cam; if (cam == null) return;
            if (kb != null)
            {
                if (kb.f1Key.wasPressedThisFrame) { _custom = !_custom; Apply(); _vel = Vector3.zero; }
                if (kb.f3Key.wasPressedThisFrame) showHud = !showHud;
                if (kb.bKey.wasPressedThisFrame) _bi = (_bi + 1) % Boosts.Length;
                if (kb.pKey.wasPressedThisFrame) { useAglProbe = !useAglProbe; _agl = -1; }
                if (kb.gKey.wasPressedThisFrame) PffBootstrap.GpuGuard = !PffBootstrap.GpuGuard;
            }
            UpdateAltitude(); UpdateHud();
            if (!_custom || PffNav.Driving) return;
            float dt = Time.unscaledDeltaTime;
            if (ms != null) { float w = ms.scroll.ReadValue().y; if (w != 0f) gain *= 1f + Mathf.Clamp(w / 120f, -1f, 1f) * 0.1f; gain = Mathf.Clamp(gain, 1e-4f, 1e4f); }
            Vector2 li = Vector2.zero; if (ms != null && (ms.leftButton.isPressed || ms.rightButton.isPressed)) li = ms.delta.ReadValue();
            float f = 1f - Mathf.Exp(-damping * dt);
            _look = Vector2.Lerp(_look, li, f);
            float ri = kb != null ? (kb.qKey.isPressed ? 1f : 0f) - (kb.eKey.isPressed ? 1f : 0f) : 0f; _roll = Mathf.Lerp(_roll, ri, f);
            cam.Rotate(-_look.y * lookDegPerPixel, _look.x * lookDegPerPixel, 0f, Space.Self); cam.Rotate(0f, 0f, _roll * rollDegPerSecond * dt, Space.Self);
            Vector3 dir = Vector3.zero;
            if (kb != null)
            {
                dir.z = (kb.wKey.isPressed || kb.upArrowKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed || kb.downArrowKey.isPressed ? 1f : 0f);
                dir.x = (kb.dKey.isPressed || kb.rightArrowKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed || kb.leftArrowKey.isPressed ? 1f : 0f);
                dir.y = (kb.spaceKey.isPressed ? 1f : 0f) - (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed ? 1f : 0f);
            }
            if (dir.sqrMagnitude > 1f) dir.Normalize();
            float rh = _agl >= 0 ? (float)_agl : Alt;
            float sp = Mathf.Clamp(Mathf.Abs(rh) * gain, minSpeed, maxSpeed);
            bool bo = kb != null && (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed);
            Boost = bo ? Boosts[_bi] : 1f; sp *= Boost; Speed = sp;
            _vel = Vector3.Lerp(_vel, cam.TransformDirection(dir) * sp, f);
            cam.position += _vel * dt;
        }

        void UpdateAltitude()
        {
            if (_land == null || PffNav.Cam == null) return;
            var tr = _land.transform; float sc = tr.lossyScale.x;
            Vector3 l = tr.InverseTransformPoint(PffNav.Cam.position);
            Alt = (l.magnitude - _land.Radius) * sc;
            if (useAglProbe && Alt < 30000f && Time.unscaledTime >= _nextProbe && _land.IsActivated)
            {
                _nextProbe = Time.unscaledTime + 0.25f;
                double3 p = new double3(l.x, l.y, l.z); double3 s = _land.GetLocalPoint(math.normalize(p) * _land.Radius);
                _agl = (math.length(p) - math.length(s)) * sc;
            }
            else if (!useAglProbe || Alt >= 30000f) _agl = -1;
            Agl = (float)_agl;
        }

        void UpdateHud()
        {
            if (_hud == null) return;
            _hud.style.display = showHud ? DisplayStyle.Flex : DisplayStyle.None;
            if (!showHud || Time.unscaledTime < _nextHud) return;
            _nextHud = Time.unscaledTime + 0.2f;
            _hud.text = gameObject.scene.name + " | " + PffPerf.HudLine + " | alt " + Fmt(Alt) + (Agl >= 0 ? " agl " + Fmt(Agl) : "") + " | speed " + Fmt(PffNav.Driving ? PffRoute.RouteSpeed : Speed) + "/s" +
                        (PffNav.Driving ? " | ROUTE " + PffNav.Phase : " | boost x" + Boosts[_bi] + " gain " + gain.ToString("0.###")) +
                        " | F2 route  F3 hud  F1 ctrl  B boost  P agl  G guard(" + (PffBootstrap.GpuGuard ? "on" : "off") + ")  F10 snapshot";
        }

        static string Fmt(float m) { float a = Mathf.Abs(m); return a >= 1000f ? (m / 1000f).ToString("0.0") + " km" : m.ToString("0.0") + " m"; }
    }
}
