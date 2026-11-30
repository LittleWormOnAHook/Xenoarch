using System;
using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// In-flight galaxy / system map (approved mockups F_starmap_galaxy_mockup.png and F_starmap_system_mockup.png).
    /// UI Toolkit + Painter2D, XenoarchPalette, same chrome language as <see cref="SpaceFlightHud"/>. Opened with the
    /// existing maps key (M) while flying. Reuses NavigationTerminal's system/galaxy data paths, MapView3D, and
    /// ExplorationService plotting; JUMP calls <see cref="CockpitHelm.Engage"/> (same path as the helm).
    ///
    /// Flavour fields with no game data (survey grade, catalogue id, magnitude when StarFacts has none) show "--".
    /// </summary>
    [DefaultExecutionOrder(230)]
    public sealed class SpaceStarMapHud : MonoBehaviour
    {
        public const string PanelId = Panels.FlightStarMap;
        public static bool IsOpen { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { IsOpen = false; }

        const float RefW = HudLayout.RefWidth, RefH = HudLayout.RefHeight;

        UIDocument _doc;
        VisualElement _root, _veil, _left, _right, _mapHost, _chip, _hintBar, _wave;
        Label _modeStamp, _chipLab, _leftKicker, _leftTitle, _leftSub, _leftGrade, _leftCat, _leftGlyphCap, _leftWaveCap, _leftSummary;
        Label _rightKicker, _rightTitle, _fuelLab, _burnLab, _spoolLab, _spoolState, _rightNote, _watermark, _hintLab, _mapCap;
        readonly List<Label> _leftStats = new List<Label>();
        readonly List<Label> _rightNodes = new List<Label>();
        readonly List<Label> _rightStats = new List<Label>();
        readonly List<Label> _siteLabs = new List<Label>();
        Button _tabGalaxy, _tabSystem, _cta, _clear;
        MapView3D _map;
        readonly MapView3D.ViewState _galView = new MapView3D.ViewState { pitch = 50f };
        readonly MapView3D.ViewState _sysView = new MapView3D.ViewState { pitch = 60f };
        bool _built, _galaxy = true;
        string _selectedSystemId, _selectedBodyId, _viewSystemId;
        float _tabHeld, _refreshAt;
        readonly Dictionary<string, Vector3> _placed = new Dictionary<string, Vector3>();
        float _systemMaxAU = 0.1f;
        string _ctaShown, _noteShown, _titleShown;

        static ExplorationService X => XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
        static SpaceFlightSettings S => SpaceFlightSettings.Active;
        static SpaceShipPilot Pilot => SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Pilot : null;

        void Start()
        {
            var go = new GameObject("[Space Star Map]");
            go.transform.SetParent(transform, false);
            _doc = go.AddComponent<UIDocument>();
            _doc.panelSettings = XenoarchUI.LoadPanelSettings();
            _doc.sortingOrder = 40;   // above flight HUD (17) and target HUD (18)
        }

        void OnDisable()
        {
            if (IsOpen) Close();
        }

        // ---------------------------------------------------------------- input

        void Update()
        {
            if (_doc == null) return;
            if (_built && (_root == null || _root.panel == null)) { _built = false; _root?.RemoveFromHierarchy(); }
            if (!_built) Build();
            if (!_built) return;

            var s = S;
            var p = Pilot;
            var kb = Keyboard.current;
            bool flying = p != null && p.Controlling && s != null && s.general.enabled && s.hud.showStarMap;
            if (!flying)
            {
                if (IsOpen) Close();
                else XenoarchUI.Show(_root, false);
                return;
            }

            var key = s.keys.starMap;
            bool otherPanel = UIState.BlocksGameplay && !IsOpen;
            if (!otherPanel && key != Key.None && kb != null && kb[key].wasPressedThisFrame)
            {
                if (IsOpen) Close(); else Open();
            }

            if (!IsOpen) { XenoarchUI.Show(_root, false); return; }

            if (kb != null)
            {
                if (kb.escapeKey.wasPressedThisFrame) { Close(); return; }
                if (kb.tabKey.isPressed)
                {
                    _tabHeld += Time.unscaledDeltaTime;
                    if (_tabHeld >= Mathf.Max(0.15f, s.hud.starMapHoldExitSeconds)) { Close(); return; }
                }
                else _tabHeld = 0f;

                if (kb[Key.J].wasPressedThisFrame && CanJump()) DoJump();
                else if (kb[Key.G].wasPressedThisFrame && CanSetCourse()) DoSetCourse();
                else if (kb[Key.C].wasPressedThisFrame) DoClearCourse();
            }

            if (Time.unscaledTime >= _refreshAt)
            {
                _refreshAt = Time.unscaledTime + 0.25f;
                RefreshPanels();
                _wave?.MarkDirtyRepaint();
            }
            RefreshShipMarker();
        }

        void Open()
        {
            if (IsOpen) return;
            var x = X;
            _selectedSystemId = x != null && x.CurrentSystem != null ? x.CurrentSystem.Id : _selectedSystemId;
            _selectedBodyId = x != null ? x.Ship.currentBodyId : _selectedBodyId;
            _viewSystemId = _selectedSystemId;
            _galaxy = x == null || x.GalaxyMapUnlocked;
            _tabHeld = 0f;
            IsOpen = true;
            UIState.SetOpen(PanelId, true);
            XenoarchUI.Show(_root, true);
            if (_root != null) _root.pickingMode = PickingMode.Position;
            FillMap();
            RefreshChrome();
            RefreshPanels();
        }

        void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            _tabHeld = 0f;
            UIState.SetOpen(PanelId, false);
            if (_root != null) { XenoarchUI.Show(_root, false); _root.pickingMode = PickingMode.Ignore; }
        }

        // ---------------------------------------------------------------- build

        static VisualElement E(bool pick = false) => new VisualElement { pickingMode = pick ? PickingMode.Position : PickingMode.Ignore };

        static Label L(float size, Color col, bool bold = false, TextAnchor align = TextAnchor.UpperLeft)
        {
            var l = new Label { pickingMode = PickingMode.Ignore };
            l.style.fontSize = size; l.style.color = col;
            l.style.unityFontStyleAndWeight = bold ? FontStyle.Bold : FontStyle.Normal;
            l.style.unityTextAlign = align;
            l.style.paddingLeft = l.style.paddingRight = l.style.paddingTop = l.style.paddingBottom = 0;
            l.style.marginLeft = l.style.marginRight = l.style.marginTop = l.style.marginBottom = 0;
            l.style.whiteSpace = WhiteSpace.NoWrap;
            l.style.textShadow = new TextShadow { offset = new Vector2(1f, 1f), blurRadius = 0f, color = new Color(0f, 0f, 0f, 0.85f) };
            return l;
        }

        static void Round(VisualElement e, float r)
        {
            e.style.borderTopLeftRadius = e.style.borderTopRightRadius = e.style.borderBottomLeftRadius = e.style.borderBottomRightRadius = r;
        }

        static void Border(VisualElement e, float w, Color c)
        {
            e.style.borderTopWidth = e.style.borderBottomWidth = e.style.borderLeftWidth = e.style.borderRightWidth = w;
            e.style.borderTopColor = e.style.borderBottomColor = e.style.borderLeftColor = e.style.borderRightColor = c;
        }

        Button TabBtn(string text, Action click)
        {
            var b = new Button(click) { text = text };
            b.style.fontSize = 13; b.style.height = 26; b.style.minWidth = 88;
            b.style.marginLeft = b.style.marginRight = 4;
            b.style.unityFontStyleAndWeight = FontStyle.Bold;
            b.style.unityBackgroundImageTintColor = Color.white;
            Round(b, 3);
            return b;
        }

        void Build()
        {
            var r = _doc != null ? _doc.rootVisualElement : null;
            if (r == null) return;
            XenoarchUI.FillRoot(r);
            r.pickingMode = PickingMode.Ignore;

            _root = E(true);
            _root.style.position = Position.Absolute;
            _root.style.left = 0; _root.style.top = 0; _root.style.right = 0; _root.style.bottom = 0;
            r.Add(_root);

            _veil = E(true);
            _veil.style.position = Position.Absolute;
            _veil.style.left = 0; _veil.style.top = 0; _veil.style.right = 0; _veil.style.bottom = 0;
            _veil.style.backgroundColor = new Color(6f / 255f, 3f / 255f, 8f / 255f, 0.82f);
            _root.Add(_veil);

            _modeStamp = L(11f, XenoarchPalette.A(XenoarchPalette.Secondary, 0.7f));
            _modeStamp.style.position = Position.Absolute;
            _modeStamp.text = "IN FLIGHT";
            _root.Add(_modeStamp);

            _tabGalaxy = TabBtn("GALAXY", () => SetTab(true));
            _tabSystem = TabBtn("SYSTEM", () => SetTab(false));
            _tabGalaxy.style.position = Position.Absolute;
            _tabSystem.style.position = Position.Absolute;
            _root.Add(_tabGalaxy); _root.Add(_tabSystem);

            _chip = E(true);
            _chip.style.position = Position.Absolute;
            _chip.style.backgroundColor = XenoarchPalette.A(XenoarchPalette.PanelDeep, 0.85f);
            Border(_chip, 1f, XenoarchPalette.A(XenoarchPalette.Highlight, 0.8f));
            Round(_chip, 3);
            _chipLab = L(12f, XenoarchPalette.Highlight, true, TextAnchor.MiddleCenter);
            _chipLab.style.position = Position.Absolute;
            _chipLab.style.left = 0; _chipLab.style.right = 0; _chipLab.style.top = 3; _chipLab.style.bottom = 0;
            _chip.Add(_chipLab);
            _root.Add(_chip);

            _mapHost = E(true);
            _mapHost.style.position = Position.Absolute;
            _mapHost.style.overflow = Overflow.Hidden;
            _map = new MapView3D(_galView);
            _map.style.flexGrow = 1;
            _map.style.width = Length.Percent(100);
            _map.style.height = Length.Percent(100);
            _map.style.backgroundColor = Color.clear;
            _map.Clicked += OnMapClicked;
            _mapHost.Add(_map);
            _root.Add(_mapHost);

            _mapCap = L(11f, XenoarchPalette.A(XenoarchPalette.Secondary, 0.7f));
            _mapCap.style.position = Position.Absolute;
            _root.Add(_mapCap);

            _left = MakeTablet();
            _leftKicker = L(12f, XenoarchPalette.Highlight, true, TextAnchor.MiddleCenter);
            _leftTitle = L(24f, XenoarchPalette.Primary, true, TextAnchor.MiddleCenter);
            _leftSub = L(12f, XenoarchPalette.Text, false, TextAnchor.MiddleCenter);
            _leftGrade = L(12f, XenoarchPalette.Primary, false);
            _leftCat = L(12f, XenoarchPalette.Primary, false);
            _leftGlyphCap = L(10f, XenoarchPalette.Secondary, false, TextAnchor.MiddleCenter);
            foreach (var l in new[] { _leftKicker, _leftTitle, _leftSub, _leftGrade, _leftCat, _leftGlyphCap })
            { l.style.position = Position.Absolute; _left.Add(l); }
            for (int i = 0; i < 12; i++)
            {
                var lab = L(12f, XenoarchPalette.Text);
                lab.style.position = Position.Absolute;
                _leftStats.Add(lab); _left.Add(lab);
            }
            _wave = E();
            _wave.style.position = Position.Absolute;
            _wave.style.backgroundColor = XenoarchPalette.A(new Color(14f / 255f, 4f / 255f, 6f / 255f), 0.75f);
            Round(_wave, 3);
            _wave.generateVisualContent += PaintWave;
            _left.Add(_wave);
            _leftWaveCap = L(10f, XenoarchPalette.Secondary, false, TextAnchor.MiddleCenter);
            _leftWaveCap.style.position = Position.Absolute;
            _left.Add(_leftWaveCap);
            _leftSummary = L(11f, XenoarchPalette.A(XenoarchPalette.Text, 0.75f), false);
            _leftSummary.style.position = Position.Absolute;
            _leftSummary.style.whiteSpace = WhiteSpace.Normal;
            _left.Add(_leftSummary);
            for (int i = 0; i < 6; i++)
            {
                var lab = L(12f, XenoarchPalette.Text);
                lab.style.position = Position.Absolute;
                _siteLabs.Add(lab); _left.Add(lab);
            }
            _root.Add(_left);

            _right = MakeTablet();
            _rightKicker = L(12f, XenoarchPalette.Highlight, true, TextAnchor.MiddleCenter);
            _rightTitle = L(22f, XenoarchPalette.Primary, true, TextAnchor.MiddleCenter);
            _rightKicker.style.position = Position.Absolute;
            _rightTitle.style.position = Position.Absolute;
            _right.Add(_rightKicker); _right.Add(_rightTitle);
            for (int i = 0; i < 6; i++)
            {
                var lab = L(14f, XenoarchPalette.Primary, true);
                lab.style.position = Position.Absolute;
                _rightNodes.Add(lab); _right.Add(lab);
            }
            for (int i = 0; i < 8; i++)
            {
                var lab = L(13f, XenoarchPalette.Text);
                lab.style.position = Position.Absolute;
                _rightStats.Add(lab); _right.Add(lab);
            }
            _fuelLab = L(12f, XenoarchPalette.Highlight, true);
            _burnLab = L(11f, XenoarchPalette.Secondary, false);
            _spoolLab = L(13f, XenoarchPalette.Highlight, true);
            _spoolState = L(12f, XenoarchPalette.Secondary, true);
            foreach (var l in new[] { _fuelLab, _burnLab, _spoolLab, _spoolState })
            { l.style.position = Position.Absolute; _right.Add(l); }
            _cta = new Button(OnCta) { text = "JUMP" };
            _cta.style.position = Position.Absolute;
            _cta.style.fontSize = 20;
            _cta.style.unityFontStyleAndWeight = FontStyle.Bold;
            _cta.style.height = 52;
            _cta.style.backgroundColor = XenoarchPalette.Button;
            _cta.style.color = XenoarchPalette.OnButton;
            Round(_cta, 6);
            _right.Add(_cta);
            _clear = new Button(DoClearCourse) { text = "CLEAR ROUTE  [ C ]" };
            _clear.style.position = Position.Absolute;
            _clear.style.fontSize = 11;
            _clear.style.backgroundColor = Color.clear;
            _clear.style.color = XenoarchPalette.Secondary;
            _clear.style.borderBottomWidth = _clear.style.borderTopWidth = _clear.style.borderLeftWidth = _clear.style.borderRightWidth = 0;
            _right.Add(_clear);
            _rightNote = L(11f, XenoarchPalette.Secondary, false, TextAnchor.MiddleCenter);
            _rightNote.style.position = Position.Absolute;
            _rightNote.style.whiteSpace = WhiteSpace.Normal;
            _right.Add(_rightNote);
            _root.Add(_right);

            _watermark = L(13f, XenoarchPalette.A(XenoarchPalette.Primary, 0.35f), false, TextAnchor.MiddleCenter);
            _watermark.text = "XENOARCH   ·   SURVEY SUITE";
            _watermark.style.position = Position.Absolute;
            _root.Add(_watermark);

            _hintLab = L(12f, XenoarchPalette.Text, false, TextAnchor.MiddleCenter);
            _hintLab.style.position = Position.Absolute;
            _root.Add(_hintLab);

            XenoarchUI.Show(_root, false);
            _built = true;
        }

        VisualElement MakeTablet()
        {
            var e = E(true);
            e.style.position = Position.Absolute;
            e.style.backgroundColor = XenoarchPalette.A(XenoarchPalette.PanelDeep, 0.88f);
            Border(e, 2f, XenoarchPalette.A(XenoarchPalette.Frame, 0.8f));
            e.generateVisualContent += PaintTablet;
            return e;
        }

        void PaintTablet(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            var r = ctx.visualElement.contentRect;
            // pediment
            p.strokeColor = XenoarchPalette.A(XenoarchPalette.Frame, 0.9f);
            p.lineWidth = 2f;
            p.BeginPath();
            p.MoveTo(new Vector2(r.center.x - 36f, 0f));
            p.LineTo(new Vector2(r.center.x - 16f, -8f));
            p.LineTo(new Vector2(r.center.x + 16f, -8f));
            p.LineTo(new Vector2(r.center.x + 36f, 0f));
            p.Stroke();
            // hash ticks along the top
            p.strokeColor = XenoarchPalette.A(XenoarchPalette.Primary, 0.65f);
            p.lineWidth = 1f;
            int n = 15;
            for (int i = 0; i < n; i++)
            {
                float x = 24f + i * (r.width - 48f) / (n - 1);
                float h = i % 4 == 0 ? 7f : 3f;
                p.BeginPath(); p.MoveTo(new Vector2(x, 8f)); p.LineTo(new Vector2(x, 8f + h)); p.Stroke();
            }
        }

        void PaintWave(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            var r = ctx.visualElement.contentRect;
            if (r.width < 8f) return;
            var col = _galaxy ? XenoarchPalette.Highlight : XenoarchPalette.Primary;
            p.strokeColor = col; p.lineWidth = 2f; p.BeginPath();
            int n = 80; float mid = r.height * 0.5f, amp = mid - 4f, seed = _galaxy ? 2.1f : 1.3f;
            for (int i = 0; i < n; i++)
            {
                float t = i / (n - 1f);
                float sig = Mathf.Sin(t * Mathf.PI * 9.5f + seed) * 0.55f + Mathf.Sin(t * Mathf.PI * 23f + 0.4f + seed) * 0.22f;
                if (t > 0.58f && t < 0.70f) sig += Mathf.Sin((t - 0.58f) / 0.12f * Mathf.PI) * 0.75f;
                var pt = new Vector2(8f + t * (r.width - 16f), mid - sig * amp);
                if (i == 0) p.MoveTo(pt); else p.LineTo(pt);
            }
            p.Stroke();
        }

        // ---------------------------------------------------------------- layout + chrome

        void LateUpdate()
        {
            if (!IsOpen || _root == null || !_built) return;
            RefreshShipMarker();
            float W = _root.resolvedStyle.width, H = _root.resolvedStyle.height;
            if (!(W > 100f) || !(H > 100f)) { W = RefW; H = RefH; }
            float sx = W / RefW, sy = H / RefH;
            float scale = Mathf.Max(0.5f, S != null ? S.hud.starMapScale : 1f);
            _root.style.opacity = Mathf.Clamp01(S != null ? S.hud.starMapOpacity : 0.92f);
            Layout(W, H, sx, sy, scale);
        }

        void Layout(float W, float H, float sx, float sy, float scale)
        {
            float u = scale * sx;
            float v = scale * sy;
            // keep panels readable: scale towards the smaller axis a little
            float k = Mathf.Min(u, v);

            Place(_modeStamp, 40f * sx, 16f * sy, 280f * k, 32f * sy);

            float tabW = 96f * k, tabH = 26f * sy, tabY = 22f * sy;
            float tabCx = W * 0.5f;
            Place(_tabGalaxy, tabCx - tabW - 6f * k, tabY, tabW, tabH);
            Place(_tabSystem, tabCx + 6f * k, tabY, tabW, tabH);

            float chipW = 340f * k, chipH = 24f * sy;
            Place(_chip, tabCx - chipW * 0.5f, 56f * sy, chipW, chipH);

            float pad = 36f * sx;
            float panelW = 380f * k;
            float panelTop = 86f * sy;
            float panelBot = 90f * sy;
            float panelH = H - panelTop - panelBot;
            Place(_left, pad, panelTop, panelW, panelH);
            Place(_right, W - pad - panelW, panelTop, panelW, panelH);

            float mapPad = 16f * k;
            Place(_mapHost, pad + panelW + mapPad, 100f * sy, W - (pad + panelW + mapPad) * 2f, H - 200f * sy);
            Place(_mapCap, pad + panelW + mapPad, H - 96f * sy, 520f * k, 18f * sy);

            LayoutLeftInner(panelW, panelH, k);
            LayoutRightInner(panelW, panelH, k);

            Place(_watermark, W * 0.5f - 200f * k, H - 72f * sy, 400f * k, 18f * sy);
            Place(_hintLab, 80f * sx, H - 46f * sy, W - 160f * sx, 22f * sy);
        }

        void LayoutLeftInner(float w, float h, float k)
        {
            if (w < 8f) return;
            Place(_leftKicker, 8f, 16f, w - 16f, 16f);
            Place(_leftTitle, 8f, 34f, w - 16f, 28f);
            Place(_leftSub, 8f, 64f, w - 16f, 16f);
            Place(_leftGrade, 22f, 86f, (w - 44f) * 0.5f, 32f);
            Place(_leftCat, 22f + (w - 44f) * 0.5f, 86f, (w - 44f) * 0.5f, 32f);
            Place(_leftGlyphCap, 8f, 268f, w - 16f, 14f);
            float sy0 = 290f;
            for (int i = 0; i < _leftStats.Count; i++)
                Place(_leftStats[i], 22f, sy0 + i * 20f, w - 44f, 18f);
            float sitesY = sy0 + _leftStats.Count * 20f + 8f;
            for (int i = 0; i < _siteLabs.Count; i++)
                Place(_siteLabs[i], 22f, sitesY + i * 18f, w - 44f, 16f);
            float waveY = h - 110f;
            Place(_wave, 22f, waveY, w - 44f, 36f);
            Place(_leftWaveCap, 8f, waveY + 38f, w - 16f, 14f);
            Place(_leftSummary, 22f, waveY + 54f, w - 44f, 40f);
        }

        void LayoutRightInner(float w, float h, float k)
        {
            if (w < 8f) return;
            Place(_rightKicker, 8f, 16f, w - 16f, 16f);
            Place(_rightTitle, 8f, 34f, w - 16f, 26f);
            float y = 72f;
            for (int i = 0; i < _rightNodes.Count; i++)
                Place(_rightNodes[i], 28f, y + i * 36f, w - 48f, 32f);
            float sy0 = 72f + 3 * 36f + 12f;
            for (int i = 0; i < _rightStats.Count; i++)
                Place(_rightStats[i], 22f, sy0 + i * 22f, w - 44f, 20f);
            float fy = sy0 + _rightStats.Count * 22f + 8f;
            Place(_fuelLab, 22f, fy, w - 44f, 16f);
            Place(_burnLab, 22f, fy + 18f, w - 44f, 14f);
            Place(_spoolLab, 22f, fy + 40f, w - 44f, 16f);
            Place(_spoolState, 22f, fy + 58f, w - 44f, 16f);
            Place(_cta, 22f, h - 110f, w - 44f, 52f);
            Place(_clear, 22f, h - 54f, w - 44f, 18f);
            Place(_rightNote, 16f, h - 36f, w - 32f, 28f);
        }

        static void Place(VisualElement e, float x, float y, float w, float h)
        {
            if (e == null) return;
            e.style.left = x; e.style.top = y; e.style.width = w; e.style.height = h;
        }

        void RefreshChrome()
        {
            StyleTab(_tabGalaxy, _galaxy);
            StyleTab(_tabSystem, !_galaxy);
            var x = X;
            var locked = x != null && !x.GalaxyMapUnlocked;
            _tabGalaxy.SetEnabled(!locked);
            _modeStamp.text = _galaxy ? "IN FLIGHT  ·  GALAXY" : "IN FLIGHT  ·  SYSTEM";
            string mapKey = S != null && S.keys.starMap != Key.None ? S.keys.starMap.ToString().ToUpperInvariant() : "M";
            _hintLab.text = $"[{mapKey}] Close    [Esc] Close    [Hold Tab] Exit    [J] Jump    [G] Set Course    [C] Clear Route    Click select";
        }

        static void StyleTab(Button b, bool on)
        {
            if (b == null) return;
            b.style.backgroundColor = on ? XenoarchPalette.A(XenoarchPalette.Panel, 0.9f) : Color.clear;
            b.style.color = on ? XenoarchPalette.Primary : XenoarchPalette.Secondary;
            Border(b, 1f, on ? XenoarchPalette.Primary : XenoarchPalette.A(XenoarchPalette.Frame, 0.55f));
        }

        void SetTab(bool galaxy)
        {
            var x = X;
            if (galaxy && x != null && !x.GalaxyMapUnlocked)
            {
                Toast.Show("Galaxy map locked: no navigation data.", 3f);
                return;
            }
            if (_galaxy == galaxy) return;
            _galaxy = galaxy;
            if (_map != null) _map.State = galaxy ? _galView : _sysView;
            RefreshChrome();
            FillMap();
            RefreshPanels();
        }

        void OnMapClicked(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            var x = X; if (x == null || x.Galaxy == null) return;
            if (_galaxy)
            {
                var sys = x.Galaxy.FindSystem(id);
                if (sys == null) return;
                _selectedSystemId = sys.Id;
                _viewSystemId = sys.Id;
            }
            else
            {
                var body = x.Galaxy.FindBody(id);
                if (body != null) _selectedBodyId = body.Id;
                else _selectedSystemId = id;
            }
            FillMap();
            RefreshPanels();
        }

        // ---------------------------------------------------------------- map data (same filters / scaling as NavigationTerminal)

        static Color StarColor(string cls)
        {
            char c = string.IsNullOrEmpty(cls) ? 'G' : char.ToUpperInvariant(cls[0]);
            switch (c)
            {
                case 'O': case 'B': return new Color(0.65f, 0.75f, 1f);
                case 'A': return new Color(0.85f, 0.9f, 1f);
                case 'F': return new Color(1f, 0.97f, 0.88f);
                case 'G': return new Color(1f, 0.92f, 0.7f);
                case 'K': return new Color(1f, 0.78f, 0.5f);
                default: return new Color(1f, 0.6f, 0.45f);
            }
        }

        List<StarSystemDefinition> KnownSystems(ExplorationService x)
        {
            var list = new List<StarSystemDefinition>();
            var g = x != null ? x.Galaxy : null;
            var here = x != null ? x.CurrentSystem : null;
            if (g == null) return list;
            foreach (var s in g.AllSystems)
                if (s == here || (x.IsSystemKnown(s) && (x.IsNavDestination(s.Id) || !string.IsNullOrEmpty(s.revealFact))))
                    list.Add(s);
            return list;
        }

        StarSystemDefinition ViewedSystem(ExplorationService x)
        {
            if (x == null || x.Galaxy == null) return null;
            var s = !string.IsNullOrEmpty(_viewSystemId) ? x.Galaxy.FindSystem(_viewSystemId) : null;
            return s ?? x.CurrentSystem;
        }

        void FillMap()
        {
            if (_map == null) return;
            _map.Items.Clear(); _map.Rings.Clear(); _map.Lines.Clear();
            var x = X;
            if (x == null || x.Galaxy == null) { _map.Rebuild(); return; }
            if (_galaxy) FillGalaxy(x); else FillSystem(x, ViewedSystem(x));
            _map.Rebuild();
        }

        void FillGalaxy(ExplorationService x)
        {
            var here = x.CurrentSystem;
            if (here == null) return;
            var known = KnownSystems(x);
            _selectedSystemId ??= here.Id;
            float ext = 2f;
            foreach (var s in known) ext = Mathf.Max(ext, (s.galacticPosition - here.galacticPosition).magnitude);
            _map.Extent = ext * 1.1f;
            var sCol = S != null ? S.hud.routeGreen : XenoarchPalette.Highlight;
            for (float r = 5f; r <= ext + 0.01f; r += 5f)
                _map.Rings.Add(new MapView3D.Ring { centre = Vector3.zero, radius = r, color = XenoarchPalette.A(XenoarchPalette.Secondary, 0.24f) });
            if (x.FtlRangeLy > 0f)
                _map.Rings.Add(new MapView3D.Ring { centre = Vector3.zero, radius = x.FtlRangeLy, color = XenoarchPalette.A(XenoarchPalette.Highlight, 0.45f) });

            var dest = !string.IsNullOrEmpty(_selectedSystemId) ? x.Galaxy.FindSystem(_selectedSystemId) : null;
            if (dest != null && dest != here)
            {
                var col = InFtlRange(x, dest) ? XenoarchPalette.Highlight : (S != null ? S.hud.routeRed : XenoarchPalette.WarnText);
                _map.Lines.Add(new MapView3D.Line { a = Vector3.zero, b = dest.galacticPosition - here.galacticPosition, color = col });
            }

            foreach (var s in known)
            {
                var p = s.galacticPosition - here.galacticPosition;
                _map.Lines.Add(new MapView3D.Line { a = p, b = new Vector3(p.x, 0f, p.z), color = XenoarchPalette.A(XenoarchPalette.Secondary, 0.28f) });
                bool signal = !string.IsNullOrEmpty(s.revealFact);
                _map.Items.Add(new MapView3D.Item
                {
                    id = s.Id, pos = p,
                    label = s.displayName + (signal ? "  [Vael signal]" : ""),
                    alwaysLabel = true,
                    color = signal ? XenoarchPalette.Primary : StarColor(s.stellarClass),
                    size = s == here ? 12f : signal ? 11f : 8f,
                    selected = s.Id == _selectedSystemId,
                    here = s == here,
                    dim = !x.IsNavSystemUnlocked(s.Id) && s != here
                });
            }
            _mapCap.text = $"GALACTIC PLANE  ·  FTL RANGE {(x.FtlRangeLy > 0f ? x.FtlRangeLy.ToString("0.#") + " ly" : "—")}";
            PlaceShipOnGalaxyMap(x);
        }

        void FillSystem(ExplorationService x, StarSystemDefinition sys)
        {
            if (sys == null) return;
            _map.Extent = 1.08f;
            float maxAU = 0.1f;
            bool hasStar = false;
            foreach (var b in sys.AllBodies) { if (string.IsNullOrEmpty(b.parentId)) maxAU = Mathf.Max(maxAU, b.orbitAU); if (b.kind == CelestialKind.Star) hasStar = true; }
            if (!hasStar)
            {
                _map.Items.Add(new MapView3D.Item { id = sys.Id, pos = Vector3.zero, label = sys.displayName, color = StarColor(sys.stellarClass), size = 22f, alwaysLabel = true, selected = _selectedBodyId == sys.Id || _selectedSystemId == sys.Id });
                var f = StarFacts.For(sys.Id);
                if (f != null)
                {
                    float maxP = 0.05f; foreach (var pl in f.planets) maxP = Mathf.Max(maxP, pl.au);
                    int i = 0;
                    foreach (var pl in f.planets)
                    {
                        float r = 0.18f + 0.8f * Mathf.Log(1f + pl.au * 40f) / Mathf.Log(1f + maxP * 40f);
                        float ang = (i * 137.5f + 20f) * Mathf.Deg2Rad; i++;
                        var col = pl.Candidate ? XenoarchPalette.A(XenoarchPalette.Secondary, 0.5f) : XenoarchPalette.Secondary;
                        _map.Rings.Add(new MapView3D.Ring { centre = Vector3.zero, radius = r, color = XenoarchPalette.A(XenoarchPalette.Secondary, pl.Candidate ? 0.12f : 0.25f) });
                        _map.Items.Add(new MapView3D.Item { id = null, pos = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * r, label = pl.name + (pl.Candidate ? " ?" : ""), color = col, size = 7f, dim = pl.Candidate, alwaysLabel = true });
                    }
                }
            }
            _placed.Clear();
            var placed = _placed;
            var helio = new List<CelestialBodyDefinition>();
            var children = new List<CelestialBodyDefinition>();
            SpaceOrbitLayout.SplitBodies(sys, helio, children, out maxAU, out int ringCount, out _);
            var layout = new List<SpaceOrbitLayout.Helio>();
            SpaceOrbitLayout.ComputeHelio(helio, maxAU, ringCount, SpaceOrbitLayout.Spacing(S), 1.0, layout);
            foreach (var h in layout)
            {
                var b = sys.FindBody(h.id);
                if (b == null) continue;
                if (h.visualNorm > 0f) _map.Rings.Add(new MapView3D.Ring { centre = Vector3.zero, radius = h.visualNorm, color = XenoarchPalette.A(XenoarchPalette.Secondary, 0.32f) });
                var p = new Vector3(Mathf.Cos(h.angleRad), 0f, Mathf.Sin(h.angleRad)) * h.visualNorm;
                placed[b.Id] = p;
                AddBodyItem(x, b, p, child: false);
            }
            foreach (var b in children)
            {
                placed.TryGetValue(b.parentId, out var pp);
                int idx = SpaceOrbitLayout.ChildIndex(children, b);
                float ang = SpaceOrbitLayout.ChildAngleRad(idx), rr = SpaceOrbitLayout.ChildMapRadius(idx);
                var p = pp + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * rr;
                _map.Rings.Add(new MapView3D.Ring { centre = pp, radius = rr, color = XenoarchPalette.A(XenoarchPalette.Secondary, 0.16f) });
                placed[b.Id] = p;
                AddBodyItem(x, b, p, child: true);
            }
            _systemMaxAU = maxAU;
            PlaceShipOnSystemMap(x, sys, placed, maxAU);
            // gold sublight route in the current system
            var gold = S != null ? S.hud.routeGold : XenoarchPalette.Primary;
            var from = x.CurrentBody;
            var to = !string.IsNullOrEmpty(_selectedBodyId) ? x.Galaxy.FindBody(_selectedBodyId) : null;
            if (from != null && to != null && from != to && sys == x.CurrentSystem && placed.TryGetValue(from.Id, out var a) && placed.TryGetValue(to.Id, out var bpos))
                _map.Lines.Add(new MapView3D.Line { a = a, b = bpos, color = gold });
            _mapCap.text = (sys.displayName ?? "SYSTEM").ToUpperInvariant() + "  ·  ORBITS  ·  MOONS EXAGGERATED";
        }

        void AddBodyItem(ExplorationService x, CelestialBodyDefinition b, Vector3 p, bool child)
        {
            bool known = x.IsDiscovered(b.Id);
            int pri = b.kind == CelestialKind.Star ? 80 : child ? (b.kind == CelestialKind.Station ? 35 : 20) : b.kind == CelestialKind.Station ? 45 : b.kind == CelestialKind.Belt ? 15 : 60;
            bool always = !child && b.kind != CelestialKind.Belt;
            _map.Items.Add(new MapView3D.Item
            {
                id = b.Id, pos = p, label = known ? b.displayName : "?",
                color = known ? (b.mapColor.a > 0.01f ? b.mapColor : XenoarchPalette.Text) : XenoarchPalette.Secondary,
                size = b.kind == CelestialKind.Star ? 22f : child ? 6f : b.kind == CelestialKind.Belt ? 5f : 10f,
                selected = b.Id == _selectedBodyId, here = b.Id == x.Ship.currentBodyId, dim = !known,
                alwaysLabel = always, labelPriority = pri
            });
        }

        void ConfigureShipMarker(Vector3 pos, float heading, bool atLocation, Vector3 anchor, float anchorRadius)
        {
            _map.HasShip = true;
            _map.ShipPos = pos;
            _map.ShipHeading = heading;
            _map.ShipAtLocation = atLocation;
            _map.ShipAnchor = atLocation ? anchor : pos;
            _map.ShipAnchorRadius = anchorRadius;
            _map.ShipColor = S != null ? S.hud.routeGold : XenoarchPalette.Primary;
        }

        void ClearShipMarker() { _map.HasShip = false; _map.ShipAtLocation = false; }

        /// <summary>System map: same radius mapping as the bodies. Docked / landed / inside a body's arrival
        /// radius uses a compact gold chevron and arc beside the body, never over the planet dot or its label.</summary>
        void PlaceShipOnSystemMap(ExplorationService x, StarSystemDefinition sys,
            Dictionary<string, Vector3> placed, float maxAU)
        {
            ClearShipMarker();
            if (x == null || sys == null || sys != x.CurrentSystem) return;
            string hereId = x.Ship.currentBodyId;
            var d = SpaceFlightDirector.Instance;
            bool parked = d != null && d.Mode == SpaceFlightMode.Parked;
            bool flyingFree = d != null && d.Origin != null && d.Pilot != null && d.Pilot.Controlling
                && !x.Ship.landed && !x.Ship.docked
                && d.Mode != SpaceFlightMode.Parked && d.Mode != SpaceFlightMode.Docked;
            // Parked / docked / landed: compact marker beside the body. In flight, use the live world pose
            // so the silhouette moves; currentBodyId alone must not pin the ship to the last planet.
            if (!flyingFree && !string.IsNullOrEmpty(hereId) && placed != null && placed.TryGetValue(hereId, out var at))
            {
                float rad = 6f;
                for (int i = 0; i < _map.Items.Count; i++) if (_map.Items[i].id == hereId) { rad = Mathf.Max(4f, _map.Items[i].size * 0.5f); break; }
                ConfigureShipMarker(at, ShipMapHeading(d), true, at, rad);
                return;
            }
            if (d == null || d.Origin == null) return;
            float mAU = Mathf.Max(1f, S != null ? S.scale.metersPerAU : 2e6f);
            var pos = SpaceOrbitLayout.WorldToMap(d.Origin.Focus, maxAU, mAU);
            string nearId = null; float nearD = float.MaxValue; Vector3 nearP = pos; float nearRad = 6f;
            const float arrive = 0.035f;
            if (placed != null)
            {
                for (int i = 0; i < _map.Items.Count; i++)
                {
                    var it = _map.Items[i];
                    if (string.IsNullOrEmpty(it.id)) continue;
                    float dist = (it.pos - pos).magnitude;
                    float rad = Mathf.Max(4f, it.size * 0.5f);
                    if (dist < arrive && dist < nearD) { nearD = dist; nearId = it.id; nearP = it.pos; nearRad = rad; }
                }
            }
            bool atLoc = nearId != null;
            ConfigureShipMarker(atLoc ? nearP : pos, ShipMapHeading(d), atLoc, atLoc ? nearP : pos, nearRad);
        }

        void RefreshShipMarker()
        {
            if (_map == null) return;
            var x = X;
            if (_galaxy) PlaceShipOnGalaxyMap(x);
            else PlaceShipOnSystemMap(x, ViewedSystem(x), _placed, _systemMaxAU);
            _map.RefreshShip();
        }

        void PlaceShipOnGalaxyMap(ExplorationService x)
        {
            ClearShipMarker();
            if (x == null || string.IsNullOrEmpty(x.Ship.currentSystemId)) return;
            for (int i = 0; i < _map.Items.Count; i++)
            {
                var it = _map.Items[i];
                if (it.id != x.Ship.currentSystemId) continue;
                ConfigureShipMarker(it.pos, 0f, true, it.pos, Mathf.Max(4f, it.size * 0.5f));
                return;
            }
        }

        const float MinVelocityHeading = 0.5f;

        static float ShipMapHeading(SpaceFlightDirector d)
        {
            if (d == null || d.Origin == null) return 0f;
            Vector3 dir = Vector3.zero;
            var p = d.Pilot;
            if (p != null && p.Velocity.sqrMagnitude >= MinVelocityHeading * MinVelocityHeading)
                dir = p.Velocity;
            if (dir.sqrMagnitude < 1e-6f)
                dir = d.Origin.FocusRotation * Vector3.forward;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-6f) return 0f;
            return Mathf.Atan2(dir.x, dir.z);
        }

        // ---------------------------------------------------------------- panels

        static string Dash(string s) => string.IsNullOrEmpty(s) ? "--" : s;
        static string Potential(float p) => p <= 0f ? "none detected" : p < 0.3f ? "low" : p < 0.6f ? "moderate" : "high";

        void SetStat(IList<Label> labs, int i, string label, string value)
        {
            if (i < 0 || i >= labs.Count) return;
            labs[i].text = string.IsNullOrEmpty(label) ? "" : $"{label,-16}  {value}";
            labs[i].style.display = string.IsNullOrEmpty(label) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        void RefreshPanels()
        {
            var x = X;
            RefreshChrome();
            string station = NearestStationName(x);
            _chipLab.text = string.IsNullOrEmpty(station) ? "NEAREST STATION  ·  --" : "NEAREST STATION  ·  " + station.ToUpperInvariant();

            if (_galaxy) RefreshGalaxyPanels(x);
            else RefreshSystemPanels(x);
        }

        static string NearestStationName(ExplorationService x)
        {
            var sys = x != null ? x.CurrentSystem : null;
            if (sys == null) return null;
            foreach (var b in sys.AllBodies)
                if (b != null && b.kind == CelestialKind.Station && x.IsDiscovered(b.Id))
                    return b.displayName;
            return null;
        }

        void RefreshGalaxyPanels(ExplorationService x)
        {
            var here = x != null ? x.CurrentSystem : null;
            var sel = x != null && x.Galaxy != null ? x.Galaxy.FindSystem(_selectedSystemId) ?? here : here;
            _leftKicker.text = "SIGNAL CATALOGUE";
            _leftTitle.text = sel != null ? sel.displayName.ToUpperInvariant() : "--";
            var facts = sel != null ? StarFacts.For(sel.Id) : null;
            _leftSub.text = facts != null ? facts.type.ToUpperInvariant() : (sel != null ? sel.stellarClass : "--");
            _leftGrade.text = "SURVEY GRADE\n--";
            _leftCat.text = "CATALOGUE\n--";
            _leftGlyphCap.text = facts != null ? "SYSTEM ORBIT  ·  STARFACTS" : "SYSTEM ORBIT";

            int i = 0;
            void Row(string a, string b) { SetStat(_leftStats, i++, a, b); }
            if (facts != null)
            {
                Row("CLASS", facts.type);
                Row("TEMPERATURE", facts.temperature);
                Row("MASS", facts.mass);
                Row("RADIUS", facts.radius);
                Row("AGE", facts.age);
                Row("DISTANCE", facts.distance);
                int conf = 0, cand = 0; foreach (var pl in facts.planets) { if (pl.Candidate) cand++; else conf++; }
                Row("PLANETS", cand > 0 ? $"{conf} conf. + {cand} cand." : conf.ToString());
            }
            else if (sel != null)
            {
                Row("CLASS", Dash(sel.stellarClass));
                Row("TEMPERATURE", "--");
                Row("MASS", "--");
                Row("RADIUS", "--");
                Row("AGE", "--");
                Row("DISTANCE", here != null && sel != here ? Vector3.Distance(here.galacticPosition, sel.galacticPosition).ToString("0.00") + " ly" : "current");
                Row("PLANETS", sel.BodyCount.ToString());
            }
            Row("MAGNITUDE", "--");
            int sites = 0, revealed = 0;
            if (sel != null && x != null)
                foreach (var b in sel.AllBodies)
                    foreach (var site in x.SitesOnBody(b.Id))
                    {
                        sites++;
                        var st = x.Site(site.Id);
                        if (st.revealLevel > 0) revealed++;
                    }
            Row("ARTIFACT / SITES", sites > 0 ? $"{revealed} found / {sites}" : "--");
            Row("POTENTIAL", sel != null ? Potential(sel.archaeologicalPotential) : "--");
            for (; i < _leftStats.Count; i++) SetStat(_leftStats, i, null, null);
            for (int s = 0; s < _siteLabs.Count; s++) _siteLabs[s].text = "";

            _leftWaveCap.text = "RESIDUE TRACE";
            _leftSummary.text = facts != null ? facts.summary : (sel != null ? Dash(sel.revealNote) : "");
            _leftSummary.style.whiteSpace = WhiteSpace.Normal;

            RefreshTravelGalaxy(x, here, sel);
        }

        void RefreshSystemPanels(ExplorationService x)
        {
            var sys = ViewedSystem(x);
            var body = x != null && x.Galaxy != null && !string.IsNullOrEmpty(_selectedBodyId) ? x.Galaxy.FindBody(_selectedBodyId) : null;
            if (body == null && x != null) body = x.CurrentBody;
            _leftKicker.text = "BODY CATALOGUE";
            if (body != null && x != null && x.IsDiscovered(body.Id))
            {
                var parent = !string.IsNullOrEmpty(body.parentId) && sys != null ? sys.FindBody(body.parentId) : null;
                _leftTitle.text = body.displayName.ToUpperInvariant();
                _leftSub.text = body.kind == CelestialKind.Moon && parent != null ? $"MOON OF {parent.displayName.ToUpperInvariant()}" : body.kind.ToString().ToUpperInvariant();
                _leftGrade.text = body.HasLanding ? (body.kind == CelestialKind.Station ? "STATUS\nDOCKABLE" : "STATUS\nLANDABLE") : "STATUS\nORBIT ONLY";
                float sig = 0f; int n = 0, revealed = 0, pinned = 0;
                foreach (var site in x.SitesOnBody(body.Id))
                {
                    n++; sig = Mathf.Max(sig, site.signalStrength);
                    var st = x.Site(site.Id);
                    if (st.revealLevel > 0) revealed++;
                    if (st.revealLevel >= 3) pinned++;
                }
                _leftCat.text = n > 0 ? $"SIGNAL\nSIG {sig * 100f:0}%" : "SIGNAL\n--";
                _leftGlyphCap.text = parent != null ? $"{parent.displayName.ToUpperInvariant()} SYSTEM  ·  MARKED" : "ORBIT";
                int i = 0;
                void Row(string a, string b) { SetStat(_leftStats, i++, a, b); }
                if (body.kind != CelestialKind.Station && body.kind != CelestialKind.Belt && body.radiusKm > 0f)
                    Row("RADIUS", $"{body.radiusKm:N0} km");
                if (body.kind != CelestialKind.Star) Row("GRAVITY", $"{body.gravityG:0.###} g");
                if (body.kind != CelestialKind.Star) Row("FROM SOL", $"{(parent != null ? parent.orbitAU : body.orbitAU):0.###} AU");
                if (parent != null) Row("FROM PARENT", $"{body.orbitAU:0.###} AU");
                Row("POTENTIAL", Potential(body.archaeologicalPotential));
                var bd = x.Body(body.Id);
                Row("VISITS", bd.visited ? "visited" : "not visited");
                Row("LANDING", body.HasLanding ? (body.kind == CelestialKind.Station ? "docking available" : "zone surveyed") : "orbit only");
                Row("SITES", n == 0 ? "--" : $"{revealed} found, {pinned} pinned");
                for (; i < _leftStats.Count; i++) SetStat(_leftStats, i, null, null);

                int si = 0;
                _siteLabs[si].text = "SCAN SITES"; _siteLabs[si].style.color = XenoarchPalette.Highlight; si++;
                foreach (var site in x.SitesOnBody(body.Id))
                {
                    if (si >= _siteLabs.Count) break;
                    var st = x.Site(site.Id);
                    string tag = st.revealLevel >= 3 ? "PINNED" : st.revealLevel > 0 ? "SIG " + (site.signalStrength * 100f).ToString("0") + "%" : "CATALOGUED";
                    _siteLabs[si].text = site.displayName.ToUpperInvariant() + "  ·  " + tag;
                    _siteLabs[si].style.color = XenoarchPalette.Text;
                    si++;
                }
                if (body.HasLanding && si < _siteLabs.Count)
                {
                    _siteLabs[si].text = body.kind == CelestialKind.Station ? "DOCKING PORT  ·  AVAILABLE" : "LANDING PAD  ·  SURVEYED";
                    _siteLabs[si].style.color = XenoarchPalette.Secondary;
                    si++;
                }
                for (; si < _siteLabs.Count; si++) _siteLabs[si].text = "";
                _leftWaveCap.text = "RESIDUE TRACE";
                _leftSummary.text = Dash(body.description);
            }
            else if (sys != null)
            {
                _leftTitle.text = sys.displayName.ToUpperInvariant();
                _leftSub.text = Dash(sys.stellarClass);
                _leftGrade.text = "SURVEY GRADE\n--";
                _leftCat.text = "CATALOGUE\n--";
                _leftGlyphCap.text = "STAR";
                for (int i = 0; i < _leftStats.Count; i++) SetStat(_leftStats, i, i == 0 ? "BODIES" : null, i == 0 ? sys.BodyCount.ToString() : null);
                for (int s = 0; s < _siteLabs.Count; s++) _siteLabs[s].text = "";
                _leftSummary.text = "Select a body.";
            }
            else
            {
                _leftTitle.text = "--"; _leftSub.text = ""; _leftSummary.text = "No system data.";
            }
            RefreshTravelSystem(x, sys, body);
        }

        void RefreshTravelGalaxy(ExplorationService x, StarSystemDefinition here, StarSystemDefinition sel)
        {
            _rightKicker.text = "TRAVEL DATA";
            _rightTitle.text = "PLOTTED COURSE";
            for (int i = 0; i < _rightNodes.Count; i++) _rightNodes[i].text = "";
            if (here != null)
            {
                _rightNodes[0].text = here.displayName.ToUpperInvariant() + "\nORIGIN  ·  HERE";
                _rightNodes[0].style.color = XenoarchPalette.Highlight;
            }
            var destBody = sel != null ? ProceduralGalaxy.ArrivalBody(sel) : null;
            if (sel != null && sel != here)
            {
                _rightNodes[1].text = sel.displayName.ToUpperInvariant() + "\nDESTINATION  ·  FTL";
                _rightNodes[1].style.color = XenoarchPalette.Primary;
                if (destBody != null)
                {
                    _rightNodes[2].text = destBody.displayName.ToUpperInvariant() + "\nARRIVAL BODY";
                    _rightNodes[2].style.color = XenoarchPalette.Text;
                }
            }
            else if (here != null)
            {
                _rightNodes[1].text = "NO DESTINATION";
                _rightNodes[1].style.color = XenoarchPalette.Secondary;
            }

            float ly = here != null && sel != null ? Vector3.Distance(here.galacticPosition, sel.galacticPosition) : 0f;
            bool away = sel != null && here != null && sel != here;
            int si = 0;
            void Row(string a, string b) { SetStat(_rightStats, si++, a, b); }
            Row("FTL JUMPS", away ? "1" : "none");
            Row("JUMP RANGE", x != null && x.FtlRangeLy > 0f ? x.FtlRangeLy.ToString("0.#") + " ly" : "0 ly");
            Row("DISTANCE", away ? ly.ToString("0.00") + " ly" : "--");
            Row("ETA", away ? FmtEta(FtlEtaSeconds(ly)) : "--");
            Row("DRIVE", x != null && x.FtlRangeLy > 0f ? "NAV CORE" : "NONE FITTED");
            for (; si < _rightStats.Count; si++) SetStat(_rightStats, si, null, null);

            float cost = destBody != null && x != null && away ? x.FuelCost(destBody) : 0f;
            SetFuel(x, cost, true);
            SetCta(away && CanJump(), "JUMP    [ J ]", JumpNote(x, here, sel, destBody));
        }

        void RefreshTravelSystem(ExplorationService x, StarSystemDefinition sys, CelestialBodyDefinition body)
        {
            bool foreign = x != null && sys != null && x.CurrentSystem != null && sys.Id != x.CurrentSystem.Id;
            _rightKicker.text = "TRAVEL DATA";
            _rightTitle.text = foreign ? "PLOTTED COURSE" : "SUBLIGHT HOP";
            for (int i = 0; i < _rightNodes.Count; i++) _rightNodes[i].text = "";
            var hereBody = x != null ? x.CurrentBody : null;
            if (hereBody != null)
            {
                _rightNodes[0].text = hereBody.displayName.ToUpperInvariant() + "\nORIGIN  ·  HERE";
                _rightNodes[0].style.color = XenoarchPalette.Highlight;
            }
            if (body != null && body != hereBody)
            {
                _rightNodes[1].text = body.displayName.ToUpperInvariant() + "\nDESTINATION  ·  " + (foreign ? "FTL" : "LANDABLE");
                _rightNodes[1].style.color = XenoarchPalette.Primary;
            }

            int si = 0;
            void Row(string a, string b) { SetStat(_rightStats, si++, a, b); }
            if (foreign)
            {
                var dest = body != null && body.kind != CelestialKind.Star ? body : (sys != null ? ProceduralGalaxy.ArrivalBody(sys) : null);
                float ly = dest != null && x != null ? x.DistanceLy(dest) : 0f;
                Row("MODE", "FTL");
                Row("DISTANCE", ly > 0f ? ly.ToString("0.00") + " ly" : "--");
                Row("ETA", ly > 0f ? FmtEta(FtlEtaSeconds(ly)) : "--");
                Row("JUMP RANGE", x != null && x.FtlRangeLy > 0f ? x.FtlRangeLy.ToString("0.#") + " ly" : "0 ly");
                for (; si < _rightStats.Count; si++) SetStat(_rightStats, si, null, null);
                float cost = dest != null && x != null ? x.FuelCost(dest) : 0f;
                SetFuel(x, cost, true);
                SetCta(CanJump(), "JUMP    [ J ]", JumpNote(x, x.CurrentSystem, sys, dest));
            }
            else
            {
                float au = hereBody != null && body != null && hereBody != body && x != null ? x.DistanceAU(hereBody, body) : 0f;
                Row("MODE", "SUBLIGHT");
                Row("DISTANCE", au > 0f ? au.ToString("0.00") + " AU" : "--");
                Row("ETA", au > 0f ? FmtEta(SubEtaSeconds(au)) : "--");
                Row("FTL JUMPS", "none  ·  in-system");
                Row("JUMP RANGE", x != null && x.FtlRangeLy > 0f ? x.FtlRangeLy.ToString("0.#") + " ly  (standby)" : "--");
                for (; si < _rightStats.Count; si++) SetStat(_rightStats, si, null, null);
                float cost = body != null && x != null && hereBody != body ? x.FuelCost(body) : 0f;
                SetFuel(x, cost, false);
                string note;
                if (body == null || body == hereBody) note = "Select a destination in this system.";
                else if (!CanSetCourse()) { x.CanTravel(body, out var why); note = why ?? "Can't set course."; }
                else note = body.HasLanding ? "Sublight hop. Landing zone is surveyed." : "Sublight hop. Orbit only.";
                SetCta(CanSetCourse(), "SET COURSE    [ G ]", note);
            }
        }

        void SetFuel(ExplorationService x, float cost, bool ftl)
        {
            float fuel = x != null ? x.Ship.fuel : 0f, cap = x != null ? Mathf.Max(1f, x.Ship.fuelCapacity) : 1f;
            _fuelLab.text = $"FUEL  ·  {fuel:0.#} / {cap:0}    COST {cost:0.#}";
            _burnLab.text = cost > 0f ? $"CONSUMPTION  -{cost:0.#}" : "CONSUMPTION  --";
            var seq = ShipFtlSequence.Active;
            bool ready = !ftl || (seq == null || !seq.Running);
            _spoolLab.text = ftl ? "FTL CHARGE" : "SUBLIGHT SPOOL";
            _spoolState.text = ready ? "READY  ·  100%" : "BUSY";
            _spoolState.style.color = ready ? XenoarchPalette.Highlight : XenoarchPalette.WarnText;
        }

        void SetCta(bool enabled, string label, string note)
        {
            _cta.SetEnabled(enabled);
            _cta.text = label;
            _cta.style.backgroundColor = enabled ? XenoarchPalette.Button : XenoarchPalette.A(XenoarchPalette.Frame, 0.55f);
            _cta.style.color = enabled ? XenoarchPalette.OnButton : XenoarchPalette.SecondaryText;
            _ctaShown = label;
            _rightNote.text = note ?? "";
            _noteShown = note;
        }

        static string JumpNote(ExplorationService x, StarSystemDefinition here, StarSystemDefinition sel, CelestialBodyDefinition dest)
        {
            if (sel == null || here == null || sel == here) return "Select a star system to plot an FTL jump.";
            if (x != null && !x.IsNavSystemUnlocked(sel.Id)) return "Locked: fit the decoded navigation core at the research lab.";
            if (dest == null) return "No arrival body in this system.";
            if (x != null && !x.CanTravel(dest, out var why)) return why ?? "Can't jump.";
            return "Plots a course and engages the drive from the helm.";
        }

        static bool InFtlRange(ExplorationService x, StarSystemDefinition sel)
        {
            if (x == null || sel == null || x.CurrentSystem == null) return false;
            float need = Mathf.Max(sel.minFtlRangeLy, Vector3.Distance(x.CurrentSystem.galacticPosition, sel.galacticPosition));
            return x.FtlRangeLy + 0.001f >= need;
        }

        static float FtlEtaSeconds(float ly)
        {
            var seq = ShipFtlSequence.Active;
            if (seq != null) return seq.InterstellarSecondsFor(ly);
            return Mathf.Lerp(25f, 45f, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(ly / 15f)));
        }

        static float SubEtaSeconds(float au)
        {
            var seq = ShipFtlSequence.Active;
            float jump = seq != null ? seq.JumpSecondsFor(au) : Mathf.Lerp(5f, 15f, Mathf.Clamp01(au / 30f));
            var d = SpaceFlightDirector.Instance;
            float mul = d != null && d.SublightMultiplier > 0.01f ? d.SublightMultiplier : 1f;
            return jump * mul;
        }

        static string FmtEta(float sec)
        {
            if (sec < 0f || float.IsNaN(sec)) return "--";
            int s = Mathf.Max(0, Mathf.RoundToInt(sec));
            int h = s / 3600, m = (s % 3600) / 60, r = s % 60;
            return h > 0 ? $"{h:00}:{m:00}:{r:00}" : $"{m:00}:{r:00}";
        }

        // ---------------------------------------------------------------- actions

        CelestialBodyDefinition JumpTarget()
        {
            var x = X; if (x == null || x.Galaxy == null) return null;
            if (_galaxy)
            {
                var sel = x.Galaxy.FindSystem(_selectedSystemId);
                if (sel == null || sel == x.CurrentSystem) return null;
                return ProceduralGalaxy.ArrivalBody(sel);
            }
            var sys = ViewedSystem(x);
            if (sys == null || x.CurrentSystem == null || sys.Id == x.CurrentSystem.Id) return null;
            var body = !string.IsNullOrEmpty(_selectedBodyId) ? x.Galaxy.FindBody(_selectedBodyId) : null;
            if (body != null && body.kind != CelestialKind.Star) return body;
            return ProceduralGalaxy.ArrivalBody(sys);
        }

        CelestialBodyDefinition CourseTarget()
        {
            var x = X; if (x == null || x.Galaxy == null) return null;
            var body = !string.IsNullOrEmpty(_selectedBodyId) ? x.Galaxy.FindBody(_selectedBodyId) : null;
            if (body == null) return null;
            var sys = x.Galaxy.SystemOf(body.Id);
            if (sys == null || x.CurrentSystem == null || sys.Id != x.CurrentSystem.Id) return null;
            if (body.Id == x.Ship.currentBodyId) return null;
            return body;
        }

        bool CanJump()
        {
            var x = X; var to = JumpTarget();
            if (to == null || x == null) return false;
            return x.CanTravel(to, out _) && (ShipFtlSequence.Active == null || !ShipFtlSequence.Active.Running);
        }

        bool CanSetCourse()
        {
            var x = X; var to = CourseTarget();
            return to != null && x != null && x.CanTravel(to, out _);
        }

        void OnCta()
        {
            if (_galaxy || (X != null && ViewedSystem(X) != null && X.CurrentSystem != null && ViewedSystem(X).Id != X.CurrentSystem.Id))
                DoJump();
            else
                DoSetCourse();
        }

        void DoJump()
        {
            var x = X; var to = JumpTarget();
            if (x == null || to == null) return;
            if (!x.PlotCourse(to, out var why)) { Toast.Show(why ?? "Can't plot jump.", 3.5f); RefreshPanels(); return; }
            Close();
            var helm = FindAnyObjectByType<CockpitHelm>();
            if (helm != null && helm.Engage()) return;
            Toast.Show("Course plotted, but the helm couldn't engage. Use the ship console.", 4f);
        }

        void DoSetCourse()
        {
            var x = X; var to = CourseTarget();
            if (x == null || to == null) return;
            var tg = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Targeting : null;
            if (x.PlottedBody == to) { x.ClearCourse(); if (tg != null) tg.ClearLocalTag(); Toast.Show($"Course cleared: {to.displayName}.", 2.5f); RefreshPanels(); FillMap(); return; }
            if (x.PlotCourse(to, out var why))
            {
                if (tg != null) tg.ClearLocalTag();
                Toast.Show($"Course set: {to.displayName}.", 3f);
            }
            else Toast.Show($"Can't set course: {why}.", 3.5f);
            RefreshPanels();
            FillMap();
        }

        void DoClearCourse()
        {
            var x = X;
            if (x == null) return;
            x.ClearCourse();
            var tg = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Targeting : null;
            if (tg != null) tg.ClearLocalTag();
            Toast.Show("Course cleared.", 2f);
            RefreshPanels();
            FillMap();
        }
    }
}
