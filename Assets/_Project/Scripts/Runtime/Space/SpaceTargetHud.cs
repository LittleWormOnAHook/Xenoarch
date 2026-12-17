using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// F4 visuals (approved mockup F4_target_popup_mockup.png, t492u). UI Toolkit overlay in the shared HUD style
    /// (XenoarchPalette, Painter2D like ScannerEdgeArrows, every element PickingMode.Ignore):
    ///  - lock brackets + dwell progress ring on the hovered / locked target, "LOCKING name %" label;
    ///  - mini popup beside a locked target: name, type · distance, reach chip, up to 4 fact rows, [T] / [G] hints;
    ///  - gold diamond on the tagged destination with distance + ETA (or ly for systems);
    ///  - edge arrows when the tagged (gold) or locked (teal) target is off screen;
    ///  - grey LOCKED brackets on star points of known systems without nav data;
    ///  - landing-site markers (base landing + revealed sites) on the nearest landable body;
    ///  - centered Land / Dock banner (Press [G] to Dock / Land) when a pad, port or body is in range, hidden during
    ///    auto-approach; a dimmer hint if the only blocker is sublight still engaged or winding down.
    /// Shown only while flying (controls taken) with the space view up and no window open. Projection uses the space
    /// camera, so it matches both the cockpit and the chase view. The Land / Dock banner also shows when the rest of
    /// the target HUD is turned off.
    /// </summary>
    [DefaultExecutionOrder(230)]
    public sealed class SpaceTargetHud : MonoBehaviour
    {
        const float BracketSize = 84f, DiamondSize = 36f, ArrowSize = 28f, Inset = 48f, TopInset = 110f, SmallBracket = 40f, MarkerSize = 22f;

        sealed class Painted { public VisualElement el; public Color color; public float progress = -1f; public Label lab; }

        UIDocument _doc;
        VisualElement _root;
        bool _built;

        Painted _bracket, _diamond, _arrowTag, _arrowLock;
        Label _lockLabel;
        VisualElement _popup, _chip, _rule, _dockBanner;
        Label _title, _sub, _chipLabel, _hints, _dockBannerLabel;
        bool _dockBannerDim;
        readonly Label[] _rowKey = new Label[4], _rowVal = new Label[4];
        readonly List<Painted> _lockedPool = new List<Painted>();
        readonly List<Painted> _markerPool = new List<Painted>();
        readonly List<Painted> _poiArrowPool = new List<Painted>();
        int _poiArrowUsed;
        readonly System.Collections.Generic.HashSet<string> _markedLandingIds = new System.Collections.Generic.HashSet<string>();
        readonly System.Collections.Generic.Dictionary<string, Vector3> _protoBaseDirections = new System.Collections.Generic.Dictionary<string, Vector3>();

        SpaceTarget _popupFor; float _popupAt;
        static Color Teal => XenoarchPalette.Highlight;
        static Color Grey => new Color(0.6f, 0.6f, 0.65f, 0.9f);

        void Start()
        {
            var go = new GameObject("[Space Target HUD]");
            go.transform.SetParent(transform, false);
            _doc = go.AddComponent<UIDocument>();
            _doc.panelSettings = XenoarchUI.LoadPanelSettings();
            _doc.sortingOrder = 18;   // with the other HUD widgets: above the helmet mask (5), below the compass (20) and windows
        }

        void OnDisable() { SpaceTargeting.HudActive = false; }

        DMI.Xenoarch.UI.HudText _lockTxt;
        object _lockFor;

        static VisualElement E() => new VisualElement { pickingMode = PickingMode.Ignore };

        static Label L(float size, Color col, bool bold = true)
        {
            var l = new Label { pickingMode = PickingMode.Ignore };
            l.style.fontSize = size; l.style.color = col;
            l.style.unityFontStyleAndWeight = bold ? FontStyle.Bold : FontStyle.Normal;
            l.style.paddingLeft = l.style.paddingRight = l.style.paddingTop = l.style.paddingBottom = 0;
            l.style.marginLeft = l.style.marginRight = l.style.marginTop = l.style.marginBottom = 0;
            l.style.textShadow = new TextShadow { offset = new Vector2(1f, 1f), blurRadius = 0f, color = new Color(0f, 0f, 0f, 0.85f) };
            return l;
        }

        Painted P(float size, System.Action<MeshGenerationContext, Painted> paint, bool label = true, float labelW = 260f)
        {
            var v = new Painted { el = E() };
            v.el.style.position = Position.Absolute; v.el.style.width = size; v.el.style.height = size; v.el.style.display = DisplayStyle.None;
            var view = v;
            v.el.generateVisualContent += ctx => paint(ctx, view);
            _root.Add(v.el);
            if (label)
            {
                v.lab = L(13f, Teal);
                v.lab.style.position = Position.Absolute; v.lab.style.width = labelW; v.lab.style.display = DisplayStyle.None;
                v.lab.style.whiteSpace = WhiteSpace.Normal;
                _root.Add(v.lab);
            }
            return v;
        }

        void Build()
        {
            var r = _doc != null ? _doc.rootVisualElement : null;
            if (r == null) return;
            XenoarchUI.FillRoot(r); r.pickingMode = PickingMode.Ignore;
            _root = E();
            _root.style.position = Position.Absolute;
            _root.style.left = 0; _root.style.top = 0; _root.style.right = 0; _root.style.bottom = 0;
            r.Add(_root);

            _bracket = P(BracketSize, PaintBracket, false);
            _lockLabel = L(16f, Teal); _lockLabel.style.position = Position.Absolute; _lockLabel.style.display = DisplayStyle.None; _root.Add(_lockLabel);
            _diamond = P(DiamondSize, PaintDiamond);
            _arrowTag = P(ArrowSize, PaintArrow, true, 200f);
            _arrowLock = P(ArrowSize, PaintArrow, true, 200f);

            // Popup panel (PanelDeep with a highlight frame, like the HUD panels).
            _popup = E();
            var ps = _popup.style;
            ps.position = Position.Absolute; ps.width = 400f; ps.display = DisplayStyle.None;
            ps.backgroundColor = XenoarchPalette.A(XenoarchPalette.PanelDeep, 0.86f);
            ps.borderLeftWidth = ps.borderRightWidth = ps.borderTopWidth = ps.borderBottomWidth = 2f;
            var fc = XenoarchPalette.A(Teal, 0.8f);
            ps.borderLeftColor = ps.borderRightColor = ps.borderTopColor = ps.borderBottomColor = fc;
            ps.borderTopLeftRadius = ps.borderTopRightRadius = ps.borderBottomLeftRadius = ps.borderBottomRightRadius = 8f;
            ps.paddingLeft = ps.paddingRight = 16f; ps.paddingTop = 12f; ps.paddingBottom = 12f;

            var head = E(); head.style.flexDirection = FlexDirection.Row; head.style.justifyContent = Justify.SpaceBetween; head.style.alignItems = Align.FlexStart;
            var titles = E(); titles.style.flexShrink = 1f;
            _title = L(20f, XenoarchPalette.Text); _sub = L(14f, Teal, false); _sub.style.marginTop = 2f;
            titles.Add(_title); titles.Add(_sub); head.Add(titles);
            _chip = E();
            var cs = _chip.style; cs.borderLeftWidth = cs.borderRightWidth = cs.borderTopWidth = cs.borderBottomWidth = 1f;
            cs.borderTopLeftRadius = cs.borderTopRightRadius = cs.borderBottomLeftRadius = cs.borderBottomRightRadius = 5f;
            cs.paddingLeft = cs.paddingRight = 8f; cs.paddingTop = 2f; cs.paddingBottom = 2f; cs.marginLeft = 10f; cs.flexShrink = 0f;
            _chipLabel = L(12f, Color.white); _chip.Add(_chipLabel); head.Add(_chip);
            _popup.Add(head);
            for (int i = 0; i < 4; i++)
            {
                var row = E(); row.style.flexDirection = FlexDirection.Row; row.style.marginTop = i == 0 ? 10f : 4f;
                _rowKey[i] = L(14f, XenoarchPalette.SecondaryText, false); _rowKey[i].style.width = 120f;
                _rowVal[i] = L(14f, XenoarchPalette.Text); _rowVal[i].style.flexShrink = 1f; _rowVal[i].style.whiteSpace = WhiteSpace.Normal;
                row.Add(_rowKey[i]); row.Add(_rowVal[i]); _popup.Add(row);
            }
            _rule = E(); _rule.style.height = 1f; _rule.style.marginTop = 10f; _rule.style.marginBottom = 8f; _rule.style.backgroundColor = XenoarchPalette.A(Teal, 0.35f);
            _popup.Add(_rule);
            _hints = L(14f, XenoarchPalette.Primary); _popup.Add(_hints);
            _root.Add(_popup);

            _dockBanner = E();
            var ds = _dockBanner.style;
            ds.position = Position.Absolute; ds.display = DisplayStyle.None;
            ds.backgroundColor = XenoarchPalette.A(XenoarchPalette.PanelDeep, 0.86f);
            ds.borderLeftWidth = ds.borderRightWidth = ds.borderTopWidth = ds.borderBottomWidth = 2f;
            var dbc = XenoarchPalette.A(Teal, 0.8f);
            ds.borderLeftColor = ds.borderRightColor = ds.borderTopColor = ds.borderBottomColor = dbc;
            ds.borderTopLeftRadius = ds.borderTopRightRadius = ds.borderBottomLeftRadius = ds.borderBottomRightRadius = 8f;
            ds.paddingLeft = ds.paddingRight = 22f; ds.paddingTop = 12f; ds.paddingBottom = 12f;
            _dockBannerLabel = L(22f, XenoarchPalette.Text);
            _dockBannerLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            _dockBannerLabel.style.whiteSpace = WhiteSpace.NoWrap;
            _dockBanner.Add(_dockBannerLabel);
            _root.Add(_dockBanner);
            _built = true;
        }

        // ---------------------------------------------------------------- painters

        static void PaintBracket(MeshGenerationContext ctx, Painted v)
        {
            var p = ctx.painter2D; float s = BracketSize, c = s * 0.5f, arm = 16f, m = 3f;
            p.strokeColor = v.color; p.lineWidth = 3f; p.lineCap = LineCap.Butt;
            void Corner(float x, float y, float dx, float dy) { p.BeginPath(); p.MoveTo(new Vector2(x + dx * arm, y)); p.LineTo(new Vector2(x, y)); p.LineTo(new Vector2(x, y + dy * arm)); p.Stroke(); }
            Corner(m, m, 1, 1); Corner(s - m, m, -1, 1); Corner(m, s - m, 1, -1); Corner(s - m, s - m, -1, -1);
            float rr = c - 16f;
            if (v.progress >= 0f && v.progress < 1f)
            {
                p.lineWidth = 3f;
                p.strokeColor = XenoarchPalette.A(v.color, 0.25f);
                p.BeginPath(); p.Arc(new Vector2(c, c), rr, 0f, 360f); p.Stroke();
                p.strokeColor = v.color;
                p.BeginPath(); p.Arc(new Vector2(c, c), rr, -90f, -90f + 360f * Mathf.Clamp01(v.progress)); p.Stroke();
            }
            else if (v.progress >= 1f)
            {
                p.lineWidth = 2f; p.strokeColor = v.color;
                p.BeginPath(); p.Arc(new Vector2(c, c), rr, 0f, 360f); p.Stroke();
            }
        }

        static void PaintDiamond(MeshGenerationContext ctx, Painted v)
        {
            var p = ctx.painter2D; float s = DiamondSize, c = s * 0.5f, o = c - 3f, i = 6f;
            p.strokeColor = v.color; p.lineWidth = 3f; p.lineJoin = LineJoin.Miter;
            p.BeginPath(); p.MoveTo(new Vector2(c, c - o)); p.LineTo(new Vector2(c + o, c)); p.LineTo(new Vector2(c, c + o)); p.LineTo(new Vector2(c - o, c)); p.ClosePath(); p.Stroke();
            p.fillColor = v.color;
            p.BeginPath(); p.MoveTo(new Vector2(c, c - i)); p.LineTo(new Vector2(c + i, c)); p.LineTo(new Vector2(c, c + i)); p.LineTo(new Vector2(c - i, c)); p.ClosePath(); p.Fill();
        }

        static void PaintArrow(MeshGenerationContext ctx, Painted v)
        {
            var p = ctx.painter2D;
            p.fillColor = v.color; p.strokeColor = XenoarchPalette.A(XenoarchPalette.PanelDeep, 0.9f);
            p.lineWidth = 2f; p.lineJoin = LineJoin.Round;
            p.BeginPath();
            p.MoveTo(new Vector2(14f, 2f)); p.LineTo(new Vector2(25f, 25f)); p.LineTo(new Vector2(14f, 19f)); p.LineTo(new Vector2(3f, 25f)); p.ClosePath();
            p.Fill(); p.Stroke();
        }

        static void PaintSmallBracket(MeshGenerationContext ctx, Painted v)
        {
            var p = ctx.painter2D; float s = SmallBracket, arm = 9f, m = 2f;
            p.strokeColor = v.color; p.lineWidth = 2f;
            void Corner(float x, float y, float dx, float dy) { p.BeginPath(); p.MoveTo(new Vector2(x + dx * arm, y)); p.LineTo(new Vector2(x, y)); p.LineTo(new Vector2(x, y + dy * arm)); p.Stroke(); }
            Corner(m, m, 1, 1); Corner(s - m, m, -1, 1); Corner(m, s - m, 1, -1); Corner(s - m, s - m, -1, -1);
        }

        static void PaintMarker(MeshGenerationContext ctx, Painted v)
        {
            var p = ctx.painter2D; float s = MarkerSize, c = s * 0.5f, o = c - 2.5f;
            p.strokeColor = v.color; p.lineWidth = 1.2f; p.lineJoin = LineJoin.Miter;
            if (v.progress == SurfacePin)
            {
                p.BeginPath();
                p.MoveTo(new Vector2(c, s - 2f));
                p.LineTo(new Vector2(c - o, c - 2f));
                p.LineTo(new Vector2(c, 2f));
                p.LineTo(new Vector2(c + o, c - 2f));
                p.ClosePath();
                p.Stroke();
                return;
            }
            p.BeginPath(); p.MoveTo(new Vector2(c, c - o)); p.LineTo(new Vector2(c + o, c)); p.LineTo(new Vector2(c, c + o)); p.LineTo(new Vector2(c - o, c)); p.ClosePath(); p.Stroke();
            p.fillColor = v.color;
            float i = 3.2f;
            p.BeginPath(); p.MoveTo(new Vector2(c, c - i)); p.LineTo(new Vector2(c + i, c)); p.LineTo(new Vector2(c, c + i)); p.LineTo(new Vector2(c - i, c)); p.ClosePath(); p.Fill();
        }

        const float SurfacePin = -2f;

        // ---------------------------------------------------------------- update

        void LateUpdate()
        {
            if (_doc == null) return;
            if (_built && (_root == null || _root.panel == null)) { _built = false; _root?.RemoveFromHierarchy(); }
            if (!_built) Build();
            if (!_built) return;

            var d = SpaceFlightDirector.Instance; var s = SpaceFlightSettings.Active;
            var tg = d != null ? d.Targeting : null;
            var cam = d != null && d.CameraRig != null ? d.CameraRig.SpaceCamera : null;
            bool flying = d != null && d.Pilot != null && d.Pilot.Controlling && cam != null && cam.isActiveAndEnabled && !UIState.BlocksGameplay;
            bool show = s != null && s.targeting.showTargetHud && tg != null && flying && d.Builder != null && !d.Pilot.AutopilotActive;
            string dockText = flying && d.Docking != null ? d.Docking.HudPopupText(out _) : null;
            bool banner = !string.IsNullOrEmpty(dockText);
            SpaceTargeting.HudActive = show;
            XenoarchUI.Show(_root, show || banner);
            if (!(show || banner)) return;

            float W = _root.resolvedStyle.width, H = _root.resolvedStyle.height;
            if (!(W > 100f) || !(H > 100f)) { W = HudLayout.RefWidth; H = HudLayout.RefHeight; }
            if (!show)
            {
                Hide(_bracket); _lockLabel.style.display = DisplayStyle.None;
                _popup.style.display = DisplayStyle.None; _popupFor = null;
                Hide(_diamond); Hide(_arrowTag); Hide(_arrowLock);
                for (int i = 0; i < _lockedPool.Count; i++) Hide(_lockedPool[i]);
                for (int i = 0; i < _markerPool.Count; i++) Hide(_markerPool[i]);
                for (int i = 0; i < _poiArrowPool.Count; i++) Hide(_poiArrowPool[i]);
                UpdateDockBanner(W, H);
                return;
            }

            var gold = s.hud.routeGold;
            var locked = tg.Locked; var hovered = tg.Hovered; var tagged = tg.TaggedTarget();

            // Lock bracket: the locked target, else the target being locked.
            var bt = locked ?? (hovered != null && tg.LockProgress > 0f ? hovered : null);
            Vector2 bpos = default; bool bOn = bt != null && Project(cam, bt, W, H, out bpos);
            if (bOn)
            {
                float prog = locked != null ? 1f : tg.LockProgress;
                Place(_bracket, bpos, BracketSize, Teal, Mathf.Round(prog * 40f) / 40f);
                _lockLabel.style.display = locked == null ? DisplayStyle.Flex : DisplayStyle.None;
                if (locked == null)
                {
                    // Stage 1C (GC): rebuilt only when the target or the shown percentage changes.
                    long lk = DMI.Xenoarch.UI.HudText.Q(tg.LockProgress * 100f, 1);
                    if (!ReferenceEquals(_lockFor, bt) | _lockTxt.Stale(lk)) { _lockFor = bt; _lockTxt.Text = $"LOCKING  {bt.name}  {tg.LockProgress * 100f:0}%"; }
                    if (!ReferenceEquals(_lockLabel.text, _lockTxt.Text)) _lockLabel.text = _lockTxt.Text;
                    _lockLabel.style.left = bpos.x + BracketSize * 0.5f + 8f; _lockLabel.style.top = bpos.y - BracketSize * 0.5f;
                }
            }
            else { Hide(_bracket); _lockLabel.style.display = DisplayStyle.None; }

            // Popup beside the locked target (clamped on screen). Hidden while the Survey Suite plate is showing
            // the same lock, so the two target cards do not stack.
            if (locked != null && bOn && !SpaceFlightHud.OwnsTargetPlate) UpdatePopup(tg, locked, s, bpos, W, H);
            else { _popup.style.display = DisplayStyle.None; _popupFor = null; }

            // Tag diamond / edge arrows.
            Vector2 tpos = default; bool tOn = tagged != null && Project(cam, tagged, W, H, out tpos);
            if (tOn && tagged != locked)
            {
                Place(_diamond, tpos, DiamondSize, gold, -1f);
                ShowLabel(_diamond, tpos + new Vector2(DiamondSize * 0.5f + 8f, -18f), gold, TagLabel(tg, tagged, s));
            }
            else Hide(_diamond);
            if (tagged != null && !tOn) Edge(_arrowTag, cam, tagged, W, H, gold, TagLabel(tg, tagged, s)); else Hide(_arrowTag);
            if (locked != null && !bOn && locked != tagged) Edge(_arrowLock, cam, locked, W, H, Teal, locked.name); else Hide(_arrowLock);

            // Grey "NO NAV" brackets on star points without nav data. Hidden while a local body is locked
            // so they are not mistaken for empty target locks after a drop-out.
            int used = 0;
            bool hideStarLocks = locked != null && locked.type == SpaceTarget.Type.Body;
            if (s.targeting.showStarPoints && !hideStarLocks)
                foreach (var c in tg.Candidates)
                {
                    if (used >= s.targeting.maxLockedBrackets) break;
                    if (c.type != SpaceTarget.Type.System || c.systemUnlocked || c == locked) continue;
                    if (!Project(cam, c, W, H, out var sp)) continue;
                    var v = Pool(_lockedPool, used++, SmallBracket, PaintSmallBracket);
                    Place(v, sp, SmallBracket, Grey, -1f);
                    ShowLabel(v, sp + new Vector2(-SmallBracket * 0.5f, SmallBracket * 0.5f + 2f), Grey, "NO NAV");
                }
            for (int i = used; i < _lockedPool.Count; i++) Hide(_lockedPool[i]);

            // Landing-site markers on the nearest landable body.
            int mk = LandingMarkers(cam, tg, s, W, H);
            mk += DrawMothershipPoi(cam, mk, W, H);
            for (int i = mk; i < _markerPool.Count; i++) Hide(_markerPool[i]);
            for (int i = _poiArrowUsed; i < _poiArrowPool.Count; i++) Hide(_poiArrowPool[i]);

            UpdateDockBanner(W, H);
        }

        void UpdateDockBanner(float W, float H)
        {
            var dk = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Docking : null;
            bool dim = false;
            string text = dk != null ? dk.HudPopupText(out dim) : null;
            if (string.IsNullOrEmpty(text))
            {
                _dockBanner.style.display = DisplayStyle.None;
                return;
            }
            _dockBannerLabel.text = text;
            // shown centred on screen, below the reticle (never over the objective panel)
            if (dim != _dockBannerDim || _dockBanner.style.display == DisplayStyle.None)
            {
                _dockBannerDim = dim;
                if (dim)
                {
                    var edge = XenoarchPalette.A(XenoarchPalette.Secondary, 0.45f);
                    _dockBanner.style.backgroundColor = XenoarchPalette.A(XenoarchPalette.PanelDeep, 0.55f);
                    _dockBanner.style.borderLeftColor = _dockBanner.style.borderRightColor = _dockBanner.style.borderTopColor = _dockBanner.style.borderBottomColor = edge;
                    _dockBannerLabel.style.color = XenoarchPalette.SecondaryText;
                    _dockBannerLabel.style.fontSize = 16f;
                    _dockBannerLabel.style.unityFontStyleAndWeight = FontStyle.Normal;
                }
                else
                {
                    var edge = XenoarchPalette.A(Teal, 0.8f);
                    _dockBanner.style.backgroundColor = XenoarchPalette.A(XenoarchPalette.PanelDeep, 0.86f);
                    _dockBanner.style.borderLeftColor = _dockBanner.style.borderRightColor = _dockBanner.style.borderTopColor = _dockBanner.style.borderBottomColor = edge;
                    _dockBannerLabel.style.color = XenoarchPalette.Text;
                    _dockBannerLabel.style.fontSize = 22f;
                    _dockBannerLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
                }
            }
            _dockBanner.style.display = DisplayStyle.Flex;
            float bh = _dockBanner.resolvedStyle.height;
            if (!(bh > 8f)) bh = 52f;
            float bw = _dockBanner.resolvedStyle.width;
            if (!(bw > 8f)) bw = 360f;
            _dockBanner.style.left = Mathf.Max(HudLayout.Margin, (W - bw) * 0.5f);
            _dockBanner.style.top = Mathf.Clamp(H * 0.64f, HudLayout.Margin, Mathf.Max(HudLayout.Margin, H - bh - HudLayout.Margin));
        }

        string TagLabel(SpaceTargeting tg, SpaceTarget c, SpaceFlightSettings s)
        {
            string n = c.name.ToUpperInvariant() + "  (tagged)";
            if (c.type == SpaceTarget.Type.System)
            {
                var x = XenoarchRuntime.Session?.Exploration; var pb = x != null ? x.PlottedBody : null;
                return pb != null ? $"{n}\n{x.DistanceLy(pb):0.0} ly  ·  {pb.displayName}" : n;
            }
            float eta = tg.EtaSeconds(c);
            return $"{n}\n{SpaceTargeting.FormatDistance(c.distance, s)}{(eta >= 0f ? $"  ·  gold route {SpaceTargeting.FormatEta(eta)}" : "")}";
        }

        void UpdatePopup(SpaceTargeting tg, SpaceTarget c, SpaceFlightSettings s, Vector2 at, float W, float H)
        {
            if (c != _popupFor || Time.unscaledTime >= _popupAt) { FillPopup(tg, c, s); _popupFor = c; _popupAt = Time.unscaledTime + 0.25f; }
            _popup.style.display = DisplayStyle.Flex;
            float pw = 400f, ph = _popup.resolvedStyle.height; if (!(ph > 10f)) ph = 230f;
            float x = at.x + BracketSize * 0.5f + 24f, y = at.y - BracketSize * 0.5f - 40f;
            if (x + pw > W - HudLayout.Margin) x = at.x - BracketSize * 0.5f - 24f - pw;   // flip to the left side
            x = Mathf.Clamp(x, HudLayout.Margin, W - pw - HudLayout.Margin);
            y = Mathf.Clamp(y, TopInset, H - ph - 90f);
            _popup.style.left = x; _popup.style.top = y;
        }

        void FillPopup(SpaceTargeting tg, SpaceTarget c, SpaceFlightSettings s)
        {
            var x = XenoarchRuntime.Session?.Exploration;
            _title.text = c.name.ToUpperInvariant();
            var reach = tg.ReachOf(c, out var why);
            int n = 0;
            void Row(string k, string v) { if (n >= 4 || string.IsNullOrEmpty(v)) return; _rowKey[n].text = k; _rowVal[n].text = v; n++; }
            float eta = tg.EtaSeconds(c);
            switch (c.type)
            {
                case SpaceTarget.Type.System:
                {
                    float ly = x != null && x.CurrentSystem != null ? Vector3.Distance(x.CurrentSystem.galacticPosition, c.system.galacticPosition) : 0f;
                    _sub.text = $"Star system  ·  {ly:0.0} ly";
                    var arr = ProceduralGalaxy.ArrivalBody(c.system);
                    Row("Class", c.system.stellarClass);
                    Row("Arrival", arr != null ? arr.displayName : "-");
                    if (!c.systemUnlocked) Row("Nav data", "None: can't be tagged");
                    else if (x != null && arr != null) Row("FTL fuel", reach == SpaceTargeting.Reach.InRange ? $"{x.FuelCost(arr):0.#}" : why);
                    Row("Bodies", c.system.BodyCount.ToString());
                    break;
                }
                case SpaceTarget.Type.Body:
                {
                    string kind = c.body != null ? c.body.kind.ToString() : "Body";
                    _sub.text = $"{kind}  ·  {SpaceTargeting.FormatDistance(c.distance, s)}";
                    Row("Landing", c.body == null ? "-" : c.body.HasLanding ? (ShipTravel.UsesShuttle(c.body) ? "Landable (shuttle)" : "Landable") : "Orbit only");
                    Row("Sublight ETA", SpaceTargeting.FormatEta(eta));
                    if (x != null && c.body != null) Row("FTL fuel", reach == SpaceTargeting.Reach.InRange ? $"{x.FuelCost(c.body):0.#}" : (why ?? "-"));
                    if (x != null && c.body != null) { int sites = 0; foreach (var site in x.SitesOnBody(c.body.Id)) if (site != null && Revealed(x, site.Id)) sites++; if (sites > 0) Row("Known sites", sites.ToString()); }
                    break;
                }
                case SpaceTarget.Type.Station:
                case SpaceTarget.Type.LandableAsteroid:
                {
                    _sub.text = $"{(c.type == SpaceTarget.Type.Station ? "Station" : "Landable asteroid")}  ·  {SpaceTargeting.FormatDistance(c.distance, s)}";
                    if (c.dock != null)
                    {
                        var parts = new List<string>();
                        if (c.dock.CanLand) parts.Add($"{c.dock.landingPads.Count} pad{(c.dock.landingPads.Count == 1 ? "" : "s")}");
                        if (c.dock.CanDock) parts.Add($"{c.dock.ports.Count} port{(c.dock.ports.Count == 1 ? "" : "s")}");
                        Row("Docking", parts.Count > 0 ? string.Join("  +  ", parts) : "None");
                        var svc = new List<string>();
                        if (c.dock.hasVendors) svc.Add("Vendors"); if (c.dock.hasFuel) svc.Add("Fuel"); if (c.dock.hasAgxa) svc.Add("AGXA");
                        if (c.type == SpaceTarget.Type.Station) Row("Services", svc.Count > 0 ? string.Join(" · ", svc) : "None");
                    }
                    Row("Sublight ETA", SpaceTargeting.FormatEta(eta));
                    Row("Fuel", "-  (sublight / ion only)");
                    break;
                }
                default:
                    _sub.text = $"Asteroid field  ·  {SpaceTargeting.FormatDistance(c.distance, s)}";
                    Row("Sublight ETA", SpaceTargeting.FormatEta(eta));
                    break;
            }
            for (int i = 0; i < 4; i++) { bool on = i < n; _rowKey[i].parent.style.display = on ? DisplayStyle.Flex : DisplayStyle.None; }

            // Reach chip (F6 colours).
            string chip; Color col;
            switch (reach)
            {
                case SpaceTargeting.Reach.InRange: chip = c.type == SpaceTarget.Type.System || c.type == SpaceTarget.Type.Body ? "FTL READY" : "IN RANGE"; col = s.hud.routeGreen; break;
                case SpaceTargeting.Reach.Sublight: chip = "SUBLIGHT"; col = s.hud.routeGold; break;
                case SpaceTargeting.Reach.Locked: chip = "LOCKED"; col = Grey; break;
                default: chip = "OUT OF REACH"; col = s.hud.routeRed; break;
            }
            _chipLabel.text = chip; _chipLabel.style.color = col;
            _chip.style.backgroundColor = XenoarchPalette.A(col, 0.18f);
            _chip.style.borderLeftColor = _chip.style.borderRightColor = _chip.style.borderTopColor = _chip.style.borderBottomColor = col;

            // Hints.
            var k = s.keys;
            var hints = new List<string>();
            bool canTag = c.type != SpaceTarget.Type.System || c.systemUnlocked;
            if (k.tagTarget != UnityEngine.InputSystem.Key.None && canTag) hints.Add(tg.IsTagged(c) ? $"[{k.tagTarget}] Clear tag" : $"[{k.tagTarget}] Tag destination");
            if (k.landOrDock != UnityEngine.InputSystem.Key.None && tg.CanLandOrDockNow(c))
                hints.Add($"[{k.landOrDock}] {(c.type == SpaceTarget.Type.Body ? "Enter orbit" : "Land / Dock")}");
            _hints.text = hints.Count > 0 ? string.Join("      ", hints) : "";
            _rule.style.display = _hints.style.display = hints.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>t1069u: while flying the shuttle, the mothership is a POI (name, distance, on-screen marker or off-screen edge arrow) in the existing target style.</summary>
        int DrawMothershipPoi(Camera cam, int used, float W, float H)
        {
            if (!ShuttleFlight.IsFlownCraft) return 0;
            if (!ShuttleFlight.TryGetMothershipWorldPose(out var wp, out var name)) return 0;
            if (string.IsNullOrEmpty(name)) name = ShuttleFlight.MothershipName;
            float dist = Vector3.Distance(cam.transform.position, wp);
            string text = name + "\n" + FormatRange(dist);
            var col = Teal;
            Vector2 sp = default;
            bool onScreen = ProjectWorld(cam, wp, W, H, out sp);
            if (onScreen)
            {
                var v = Pool(_markerPool, used, MarkerSize, PaintMarker);
                Place(v, sp, MarkerSize, col, -1f);
                ShowLabel(v, sp + new Vector2(12f, -16f), col, text);
                if (v.lab != null) v.lab.style.textShadow = new TextShadow { offset = new Vector2(1f, 1f), blurRadius = 0f, color = new Color(0f, 0f, 0f, 0.9f) };
                return 1;
            }
            var a = Pool(_poiArrowPool, _poiArrowUsed++, ArrowSize, PaintArrow);
            EdgeWorld(a, cam, wp, W, H, col, text);
            return 0;
        }

        int LandingMarkers(Camera cam, SpaceTargeting tg, SpaceFlightSettings s, float W, float H)
        {
            _poiArrowUsed = 0;
            var x = XenoarchRuntime.Session?.Exploration;
            if (x == null || s.targeting.maxLandingMarkers <= 0) return 0;
            SpaceTarget near = null; double best = double.MaxValue;
            foreach (var c in tg.Candidates)
            {
                if (c.type != SpaceTarget.Type.Body || c.body == null || !c.body.HasLanding || c.anchor == null || c.anchor.radius <= 0f) continue;
                double lim = c.anchor.radius * (double)s.targeting.landingMarkerRadii;
                if (c.distance > lim || c.distance >= best) continue;
                best = c.distance; near = c;
            }
            if (near == null) return 0;
            int used = 0;
            var a = near.anchor;
            float r = a.radius * a.ImpostorFactor;
            var centre = a.transform.position;
            var camPos = cam.transform.position;
            bool moon = TonysMoonLanding.IsBody(near.body.Id);
            bool closeMoon = moon && TonysMoonApproach.IsClose && near.body.Id == TonysMoonApproach.ActiveBodyId;
            _markedLandingIds.Clear();
            void Mark(string id, string label, bool tracked = false)
            {
                if (string.IsNullOrEmpty(id) || !_markedLandingIds.Add(id)) return;
                if (used + _poiArrowUsed >= s.targeting.maxLandingMarkers) return;
                Vector3 dir;
                if (near.body.Id == ProtoB2130.BodyId)
                {
                    if (id == "dev.proto.range" && TonysMoonPlanetForgeHook.ProtoRangeDirection != null)
                        dir = TonysMoonPlanetForgeHook.ProtoRangeDirection();
                    else if (id == near.body.Id + ".base")
                    {
                        if (!_protoBaseDirections.TryGetValue(id, out dir))
                        {
                            if (!TonysMoonWorld.TryProtoDryDirection(id, out dir)) return;
                            _protoBaseDirections[id] = dir;
                        }
                    }
                    else if (!TonysMoonWorld.TrySurfaceDir(id, out dir)) return;
                }
                else if (moon && id != near.body.Id + ".base" && TonysMoonWorld.TrySurfaceDir(id, out var siteDir)) dir = siteDir;
                else dir = SurfaceDir(id);
                Vector3 wp, c0 = centre;
                // Tony's Moon: anchor POIs to the live 60 km moon frame (close-up rotation incl. on-foot alignment)
                // and its live displaced surface, or the far impostor's current radius.
                if (moon && (!TonysMoonApproach.IsClose || closeMoon) && TonysMoonLanding.TryPoiWorld(id, dir, a, out var poiWorld, out var poiCentre))
                {
                    wp = poiWorld;
                    c0 = poiCentre;
                }
                else
                {
                    var worldDir = (a.transform.rotation * dir).normalized;
                    float rad = r;
                    if (closeMoon)
                    {
                        float sampled = TonysMoonLanding.SampledSurfaceRadius(worldDir);
                        if (sampled > 100f) rad = sampled;
                    }
                    wp = centre + worldDir * rad;
                }
                var nrm = (wp - c0).normalized;
                bool farSide = Vector3.Dot(nrm, (camPos - wp).normalized) < (moon ? 0f : 0.15f);
                float dist = Vector3.Distance(camPos, wp);
                string text = label + "\n" + FormatRange(dist);
                var markerColor = tracked ? XenoarchPalette.Primary : Teal;
                var col = farSide ? XenoarchPalette.A(markerColor, 0.45f) : markerColor;
                Vector2 sp = default;
                bool onScreen = false;
                if (!farSide) onScreen = ProjectWorld(cam, wp, W, H, out sp);
                else if (moon) onScreen = ProjectMoonRim(cam, c0, wp, W, H, out sp);
                if (onScreen)
                {
                    var v = Pool(_markerPool, used++, MarkerSize, PaintMarker);
                    var markerCentre = moon ? sp - Vector2.up * (MarkerSize * 0.5f - 2f) : sp;
                    Place(v, markerCentre, MarkerSize, col, moon ? SurfacePin : -1f);
                    ShowLabel(v, markerCentre + new Vector2(12f, -16f), col, text);
                    if (v.lab != null) v.lab.style.textShadow = new TextShadow { offset = new Vector2(1f, 1f), blurRadius = 0f, color = new Color(0f, 0f, 0f, 0.9f) };
                }
                else
                {
                    var v = Pool(_poiArrowPool, _poiArrowUsed++, ArrowSize, PaintArrow);
                    EdgeWorld(v, cam, wp, W, H, col, text);
                }
            }
            void MarkWorld(string label, Vector3 wp, Vector3 c0)
            {
                if (used + _poiArrowUsed >= s.targeting.maxLandingMarkers) return;
                var nrm = (wp - c0).normalized;
                bool farSide = Vector3.Dot(nrm, (camPos - wp).normalized) < 0.15f;
                float dist = Vector3.Distance(camPos, wp);
                string text = label + "\n" + FormatRange(dist);
                var col = farSide ? XenoarchPalette.A(Teal, 0.45f) : Teal;
                Vector2 sp = default;
                bool onScreen = false;
                if (!farSide) onScreen = ProjectWorld(cam, wp, W, H, out sp);
                if (onScreen)
                {
                    var v = Pool(_markerPool, used++, MarkerSize, PaintMarker);
                    Place(v, sp, MarkerSize, col, -1f);
                    ShowLabel(v, sp + new Vector2(12f, -16f), col, text);
                    if (v.lab != null) v.lab.style.textShadow = new TextShadow { offset = new Vector2(1f, 1f), blurRadius = 0f, color = new Color(0f, 0f, 0f, 0.9f) };
                }
                else
                {
                    var v = Pool(_poiArrowPool, _poiArrowUsed++, ArrowSize, PaintArrow);
                    EdgeWorld(v, cam, wp, W, H, col, text);
                }
            }
            // Legacy flat-scene landing coordinates are not an actual base on a spherical world.
#if UNITY_EDITOR
            // Editor-only test marker; it is not a generated site and does not enter saves.
            if (near.body.Id == ProtoB2130.BodyId && TonysMoonPlanetForgeHook.ProtoRangeDirection != null)
                Mark("dev.proto.range", "TEST: Proto mountain range", tracked: true);
#endif
            if (near.body.hasBaseLanding && !moon) Mark(near.body.Id + ".base", "Base landing");
            var trackedSite = moon ? XenoarchRuntime.Session?.Waypoints?.TrackedOn(near.body.Id) : null;
            if (trackedSite != null && !trackedSite.IsCustom) Mark(trackedSite.siteId, "Waypoint: " + trackedSite.name, tracked: true);
            foreach (var site in x.SitesOnBody(near.body.Id))
            {
                if (site == null || site.Id == trackedSite?.siteId) continue;
                if (!Revealed(x, site.Id) && !TonysMoonWorld.ShowOnHud(near.body.Id, site.Id)) continue;
                Mark(site.Id, site.isSurveyCache ? "Cache site" : (string.IsNullOrEmpty(site.displayName) ? "Site" : site.displayName));
            }
            if (TonysMoonIds.IsBody(near.body.Id))
            {
                foreach (var poi in TonysMoonWorld.HudPois(near.body.Id))
                {
                    if (poi.isDigSite) continue; // already painted from the site registry when present
                    Mark(poi.id, poi.label);
                }
            }
            if (ShuttleFlight.TryGetParkedWorldPose(out var shWorld, out _, out var shBody) && shBody == near.body.Id)
                MarkWorld("Shuttle", shWorld, centre);
            return used;
        }

        /// <summary>Stable pseudo-random surface direction per id (biased toward the equator band so markers read well).</summary>
        static Vector3 SurfaceDir(string id)
        {
            if (TonysMoonWorld.TrySurfaceDir(id, out var seeded)) return seeded;
            int h = SpaceFlightMath.StableHash(id ?? "");
            float lon = (h & 0xFFFF) / 65535f * 360f;
            float lat = (((h >> 16) & 0xFFFF) / 65535f - 0.5f) * 100f;
            return Quaternion.Euler(-lat, lon, 0f) * Vector3.forward;
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>Read-only reveal check (ExplorationService.Site() would add a state entry for unseen sites).</summary>
        static bool Revealed(ExplorationService x, string siteId)
        {
            var sites = x?.Discovery?.sites;
            if (sites == null) return false;
            foreach (var st in sites) if (st != null && st.siteId == siteId) return st.revealLevel > 0;
            return false;
        }

        Painted Pool(List<Painted> pool, int i, float size, System.Action<MeshGenerationContext, Painted> paint)
        {
            while (pool.Count <= i) pool.Add(P(size, paint));
            return pool[i];
        }

        static bool Project(Camera cam, SpaceTarget c, float W, float H, out Vector2 sp)
        {
            Vector3 wp;
            if (c.type == SpaceTarget.Type.System) wp = cam.transform.position + c.direction * (cam.farClipPlane * 0.95f);
            else if (c.anchor != null) wp = c.anchor.transform.position;
            else { sp = default; return false; }
            return ProjectWorld(cam, wp, W, H, out sp);
        }

        static bool ProjectMoonRim(Camera cam, Vector3 centre, Vector3 site, float width, float height, out Vector2 point)
        {
            point = default;
            var toCamera = cam.transform.position - centre;
            float distance = toCamera.magnitude;
            float radius = (site - centre).magnitude;
            if (distance <= radius || radius <= 0f) return false;

            // The silhouette lies on the circle where rays from the camera are tangent to the sphere.
            Vector3 axis = toCamera / distance;
            float along = radius / distance;
            var rimCentre = centre + axis * (radius * along);
            float rimRadius = radius * Mathf.Sqrt(1f - along * along);
            Vector3 bearing = Vector3.ProjectOnPlane(site - centre, axis);
            if (bearing.sqrMagnitude < 0.001f) bearing = Vector3.ProjectOnPlane(cam.transform.up, axis);
            bearing.Normalize();
            if (ProjectWorld(cam, rimCentre + bearing * rimRadius, width, height, out point)) return true;

            // If this section of the rim is off-screen, use the closest visible section.
            Vector3 sideways = Vector3.Cross(axis, bearing);
            for (int step = 1; step <= 12; step++)
            {
                float angle = step * Mathf.PI / 12f;
                Vector3 offset = bearing * (Mathf.Cos(angle) * rimRadius);
                Vector3 turn = sideways * (Mathf.Sin(angle) * rimRadius);
                if (ProjectWorld(cam, rimCentre + offset + turn, width, height, out point) ||
                    ProjectWorld(cam, rimCentre + offset - turn, width, height, out point)) return true;
            }
            return false;
        }

        static bool ProjectWorld(Camera cam, Vector3 wp, float W, float H, out Vector2 sp)
        {
            var vp = cam.WorldToViewportPoint(wp);
            sp = new Vector2(vp.x * W, (1f - vp.y) * H);
            return vp.z > 0f && vp.x >= 0.02f && vp.x <= 0.98f && vp.y >= 0.02f && vp.y <= 0.98f;
        }

        static void Place(Painted v, Vector2 centre, float size, Color col, float progress)
        {
            if (v.color != col || !Mathf.Approximately(v.progress, progress)) { v.color = col; v.progress = progress; v.el.MarkDirtyRepaint(); }
            v.el.style.display = DisplayStyle.Flex;
            v.el.style.left = centre.x - size * 0.5f; v.el.style.top = centre.y - size * 0.5f;
            v.el.style.rotate = new Rotate(new Angle(0f, AngleUnit.Degree));
        }

        static void ShowLabel(Painted v, Vector2 at, Color col, string text)
        {
            if (v.lab == null) return;
            v.lab.style.display = DisplayStyle.Flex;
            v.lab.style.left = at.x; v.lab.style.top = at.y;
            v.lab.style.color = col;
            if (v.lab.text != text) v.lab.text = text;
        }

        static void Hide(Painted v)
        {
            if (v == null) return;
            if (v.el.style.display != DisplayStyle.None) v.el.style.display = DisplayStyle.None;
            if (v.lab != null && v.lab.style.display != DisplayStyle.None) v.lab.style.display = DisplayStyle.None;
        }

        static string FormatRange(float metres)
        {
            if (metres >= 1.0e6f) return $"{metres / 1000f:0} km";
            if (metres >= 1000f) return $"{metres / 1000f:0.0} km";
            return $"{metres:0} m";
        }

        /// <summary>Edge-clamped chevron toward a world point (same geometry as ScannerEdgeArrows / Edge).</summary>
        static void EdgeWorld(Painted v, Camera cam, Vector3 wp, float W, float H, Color col, string label)
        {
            var local = cam.transform.InverseTransformPoint(wp);
            var dir = new Vector2(local.x, -local.y);
            if (local.z < 0f && dir.sqrMagnitude < 1e-6f) dir = new Vector2(0f, 1f);
            if (dir.sqrMagnitude < 1e-8f) { Hide(v); return; }
            dir.Normalize();
            Vector2 cc = new Vector2(W * 0.5f, H * 0.5f);
            // Keep clear of Objectives (UL), heading tape (top), Integrity (LL) and Reserves (LR).
            float l = 72f, rgt = W - 72f, t = 130f, b = H - 130f;
            float tx = dir.x > 1e-4f ? (rgt - cc.x) / dir.x : dir.x < -1e-4f ? (l - cc.x) / dir.x : float.MaxValue;
            float ty = dir.y > 1e-4f ? (b - cc.y) / dir.y : dir.y < -1e-4f ? (t - cc.y) / dir.y : float.MaxValue;
            var p = cc + dir * Mathf.Min(tx, ty);
            if (v.color != col) { v.color = col; v.el.MarkDirtyRepaint(); }
            v.el.style.display = DisplayStyle.Flex;
            v.el.style.left = p.x - ArrowSize * 0.5f; v.el.style.top = p.y - ArrowSize * 0.5f;
            float ang = Mathf.Atan2(dir.x, -dir.y) * Mathf.Rad2Deg;
            v.el.style.rotate = new Rotate(new Angle(ang, AngleUnit.Degree));
            var lp = p - dir * 36f;
            ShowLabel(v, new Vector2(Mathf.Clamp(lp.x - 100f, 8f, W - 208f), lp.y - 18f), col, label);
            v.lab.style.unityTextAlign = TextAnchor.MiddleCenter;
            v.lab.style.textShadow = new TextShadow { offset = new Vector2(1f, 1f), blurRadius = 0f, color = new Color(0f, 0f, 0f, 0.9f) };
        }

        /// <summary>Edge arrow toward an off-screen target (same geometry as ScannerEdgeArrows: 0 = up, + = right).</summary>
        static void Edge(Painted v, Camera cam, SpaceTarget c, float W, float H, Color col, string label)
        {
            Vector3 wp = c.type == SpaceTarget.Type.System ? cam.transform.position + c.direction * 1000f : (c.anchor != null ? c.anchor.transform.position : cam.transform.position + cam.transform.forward);
            var local = cam.transform.InverseTransformPoint(wp);
            var dir = new Vector2(local.x, -local.y);
            if (local.z < 0f && dir.sqrMagnitude < 1e-6f) dir = new Vector2(0f, 1f);
            if (dir.sqrMagnitude < 1e-8f) { Hide(v); return; }
            dir.Normalize();
            Vector2 cc = new Vector2(W * 0.5f, H * 0.5f);
            float l = Inset, r = W - Inset, t = TopInset, b = H - Inset - 60f;
            float tx = dir.x > 1e-4f ? (r - cc.x) / dir.x : dir.x < -1e-4f ? (l - cc.x) / dir.x : float.MaxValue;
            float ty = dir.y > 1e-4f ? (b - cc.y) / dir.y : dir.y < -1e-4f ? (t - cc.y) / dir.y : float.MaxValue;
            var p = cc + dir * Mathf.Min(tx, ty);
            if (v.color != col) { v.color = col; v.el.MarkDirtyRepaint(); }
            v.el.style.display = DisplayStyle.Flex;
            v.el.style.left = p.x - ArrowSize * 0.5f; v.el.style.top = p.y - ArrowSize * 0.5f;
            float ang = Mathf.Atan2(dir.x, -dir.y) * Mathf.Rad2Deg;
            v.el.style.rotate = new Rotate(new Angle(ang, AngleUnit.Degree));
            var lp = p - dir * 34f;
            ShowLabel(v, new Vector2(Mathf.Clamp(lp.x - 100f, 8f, W - 208f), lp.y - 16f), col, label);
            v.lab.style.unityTextAlign = TextAnchor.MiddleCenter;
        }
    }
}
