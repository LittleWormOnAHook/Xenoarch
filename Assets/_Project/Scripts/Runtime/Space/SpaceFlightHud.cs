using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Survey Suite flight HUD (approved mockup F_flight_hud_mockup.png + sublight variant, t521u–t523u).
    /// UI Toolkit + Painter2D in the shared HUD style (XenoarchPalette, every element PickingMode.Ignore).
    /// Shown in both the 1P cockpit and the 3P chase view while the player has the controls — the cockpit has no
    /// instrument-cluster screens that already show this data. The top-centre survey plate is the target readout, so
    /// <see cref="SpaceTargetHud"/> hides its beside-target lock popup while this plate is up (brackets, tag diamond,
    /// edge arrows and the Land/Dock banner stay).
    ///
    /// Live data: speed / throttle / boost / sublight from <see cref="SpaceShipPilot"/>; heading from the ship pose;
    /// fuel from <see cref="ShipState"/>; shields from ship.shieldDamage vs <see cref="SpaceFlightSettings.ShieldSettings.capacity"/>;
    /// target name, range, type and landable from <see cref="SpaceTargeting"/> / <see cref="SpaceTargetHud"/> sources.
    /// Reticle meters (pitch, bank, felt G, ALT / V/S, THR, ΔV) are live samples from <see cref="SpaceFlightMeters"/>.
    ///
    /// Hull, shields, and ION / SUB / SCAN / SHD power segments have no game systems yet and display "--".
    /// </summary>
    [DefaultExecutionOrder(225)]
    public sealed partial class SpaceFlightHud : MonoBehaviour
    {
        /// <summary>True while this HUD is actually drawn this frame.</summary>
        public static bool Visible { get; private set; }
        /// <summary>True while the top-centre survey plate is showing the locked / tagged target, so the F4 lock popup stays off.</summary>
        public static bool OwnsTargetPlate { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Visible = false; OwnsTargetPlate = false; }

        const float RefW = HudLayout.RefWidth, RefH = HudLayout.RefHeight;

        UIDocument _doc;
        VisualElement _root, _headingVe, _plate, _waveVe, _reticleVe, _arcVe, _leftPlate, _leftBars, _rightPlate, _rightDial;
        Label _headingLab, _kickLab, _nameLab, _metaLab, _traceLab, _markLab;
        Label _speedLab, _unitLab, _modeLab, _thrLab, _ionLab, _subLab, _scanLab, _shdLab, _warnLab;
        Label _shieldName, _shieldVal, _hullName, _hullVal, _fuelTitle, _fuelVal, _spoolTitle, _spoolVal, _spoolState, _watermark;
        bool _built;

        readonly Frame _frame = new Frame();
        float _waveAt, _arcAt, _platesAt;
        int _headingShown = int.MinValue;
        string _speedShown, _unitShown, _modeShown, _thrShown, _nameShown, _metaShown, _kickShown, _fuelShown, _spoolShown, _spoolStateShown;

        void Start()
        {
            var go = new GameObject("[Space Flight HUD]");
            go.transform.SetParent(transform, false);
            _doc = go.AddComponent<UIDocument>();
            _doc.panelSettings = XenoarchUI.LoadPanelSettings();
            _doc.sortingOrder = 17;   // under SpaceTargetHud (18): lock brackets and the Land/Dock banner draw on top
        }

        void OnDisable() { Visible = false; OwnsTargetPlate = false; HideMeters(); }

        static VisualElement E() => new VisualElement { pickingMode = PickingMode.Ignore };

        static Label L(float size, Color col, bool bold = true, TextAnchor align = TextAnchor.UpperLeft)
        {
            var l = new Label { pickingMode = PickingMode.Ignore };
            l.style.fontSize = size; l.style.color = col;
            l.style.unityFontStyleAndWeight = bold ? FontStyle.Bold : FontStyle.Normal;
            l.style.unityTextAlign = align;
            l.style.paddingLeft = l.style.paddingRight = l.style.paddingTop = l.style.paddingBottom = 0;
            l.style.marginLeft = l.style.marginRight = l.style.marginTop = l.style.marginBottom = 0;
            l.style.whiteSpace = WhiteSpace.NoWrap;
            l.style.textShadow = new TextShadow { offset = new Vector2(1f, 1f), blurRadius = 0f, color = new Color(0f, 0f, 0f, 0.85f) };
            l.pickingMode = PickingMode.Ignore;
            return l;
        }

        static void HardenPlateLabel(Label l)
        {
            l.style.textShadow = new TextShadow { offset = new Vector2(1f, 1f), blurRadius = 1.25f, color = new Color(0f, 0f, 0f, 0.92f) };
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

        void Build()
        {
            var r = _doc != null ? _doc.rootVisualElement : null;
            if (r == null) return;
            XenoarchUI.FillRoot(r); r.pickingMode = PickingMode.Ignore;
            _root = E();
            _root.style.position = Position.Absolute;
            _root.style.left = 0; _root.style.top = 0; _root.style.right = 0; _root.style.bottom = 0;
            r.Add(_root);

            _headingVe = E();
            _headingVe.style.position = Position.Absolute;
            _headingVe.generateVisualContent += PaintHeading;
            _root.Add(_headingVe);
            _headingLab = L(14f, XenoarchPalette.Primary, true, TextAnchor.MiddleCenter);
            _headingLab.style.position = Position.Absolute;
            _root.Add(_headingLab);

            _plate = E();
            _plate.style.position = Position.Absolute;
            _plate.style.backgroundColor = XenoarchPalette.A(XenoarchPalette.PanelDeep, 0.82f);
            Border(_plate, 2f, XenoarchPalette.A(XenoarchPalette.Frame, 0.75f));
            Round(_plate, 10f);
            _plate.generateVisualContent += PaintPlateChrome;
            _root.Add(_plate);

            _kickLab = L(12f, XenoarchPalette.Highlight, true, TextAnchor.MiddleCenter);
            _kickLab.style.position = Position.Absolute;
            _nameLab = L(26f, XenoarchPalette.Primary, true, TextAnchor.MiddleCenter);
            _nameLab.style.position = Position.Absolute;
            _metaLab = L(13f, XenoarchPalette.Text, false, TextAnchor.MiddleCenter);
            _metaLab.style.position = Position.Absolute;
            _plate.Add(_kickLab); _plate.Add(_nameLab); _plate.Add(_metaLab);

            _waveVe = E();
            _waveVe.style.position = Position.Absolute;
            _waveVe.style.backgroundColor = XenoarchPalette.A(new Color(14f / 255f, 4f / 255f, 6f / 255f), 0.7f);
            Round(_waveVe, 4f);
            _waveVe.generateVisualContent += PaintWave;
            _plate.Add(_waveVe);
            _traceLab = L(11f, XenoarchPalette.Secondary, false, TextAnchor.MiddleCenter);
            _traceLab.style.position = Position.Absolute;
            _traceLab.text = "RESIDUE TRACE";
            _plate.Add(_traceLab);

            _reticleVe = E();
            _reticleVe.style.position = Position.Absolute;
            _reticleVe.generateVisualContent += PaintReticle;
            _root.Add(_reticleVe);
            _markLab = L(11f, XenoarchPalette.Secondary, false);
            _markLab.style.position = Position.Absolute;
            _markLab.text = "MARK";
            _root.Add(_markLab);

            _arcVe = E();
            _arcVe.style.position = Position.Absolute;
            _arcVe.generateVisualContent += PaintArc;
            _root.Add(_arcVe);

            _speedLab = L(54f, XenoarchPalette.Highlight, true, TextAnchor.MiddleCenter);
            _unitLab = L(16f, XenoarchPalette.Text, false, TextAnchor.MiddleCenter);
            _modeLab = L(13f, XenoarchPalette.Highlight, true, TextAnchor.MiddleCenter);
            _thrLab = L(13f, XenoarchPalette.Secondary, false, TextAnchor.MiddleCenter);
            _ionLab = L(12f, XenoarchPalette.Text, true, TextAnchor.MiddleCenter);
            _subLab = L(12f, XenoarchPalette.Text, true, TextAnchor.MiddleCenter);
            _scanLab = L(12f, XenoarchPalette.Text, true, TextAnchor.MiddleCenter);
            _shdLab = L(12f, XenoarchPalette.Text, true, TextAnchor.MiddleCenter);
            _ionLab.text = "ION"; _subLab.text = "SUB"; _scanLab.text = "SCAN"; _shdLab.text = "SHD";
            foreach (var lab in new[] { _speedLab, _unitLab, _modeLab, _thrLab, _ionLab, _subLab, _scanLab, _shdLab })
            {
                lab.style.position = Position.Absolute;
                _root.Add(lab);
            }
            _warnLab = L(22f, XenoarchPalette.WarnText, true, TextAnchor.MiddleCenter);
            _warnLab.style.position = Position.Absolute;
            _warnLab.style.display = DisplayStyle.None;
            _root.Add(_warnLab);

            _leftPlate = MakePlate();
            _leftBars = E();
            _leftBars.style.position = Position.Absolute;
            _leftBars.generateVisualContent += PaintStrata;
            _leftPlate.Add(_leftBars);
            var leftTitle = L(12f, XenoarchPalette.Primary, true);
            leftTitle.text = "INTEGRITY  ·  STRATA";
            leftTitle.style.position = Position.Absolute;
            leftTitle.style.left = 16f; leftTitle.style.top = 10f;
            leftTitle.style.letterSpacing = 1f;
            HardenPlateLabel(leftTitle);
            _leftPlate.Add(leftTitle);
            _shieldName = L(12f, XenoarchPalette.Text, true); _shieldName.text = "SHIELD";
            _shieldVal = L(13f, XenoarchPalette.Highlight, true, TextAnchor.MiddleRight);
            _hullName = L(12f, XenoarchPalette.Text, true); _hullName.text = "HULL";
            _hullVal = L(13f, XenoarchPalette.Primary, true, TextAnchor.MiddleRight);
            foreach (var lab in new[] { _shieldName, _shieldVal, _hullName, _hullVal })
            { lab.style.position = Position.Absolute; HardenPlateLabel(lab); _leftPlate.Add(lab); }
            _root.Add(_leftPlate);

            _rightPlate = MakePlate();
            _rightDial = E();
            _rightDial.style.position = Position.Absolute;
            _rightDial.generateVisualContent += PaintReserves;
            _rightPlate.Add(_rightDial);
            var rightTitle = L(12f, XenoarchPalette.Primary, true);
            rightTitle.text = "RESERVES  ·  SPOOL";
            rightTitle.style.position = Position.Absolute;
            rightTitle.style.left = 16f; rightTitle.style.top = 10f;
            rightTitle.style.letterSpacing = 1f;
            HardenPlateLabel(rightTitle);
            _rightPlate.Add(rightTitle);
            _fuelTitle = L(12f, XenoarchPalette.Text, true); _fuelTitle.text = "FUEL";
            _fuelVal = L(13f, XenoarchPalette.Highlight, true);
            _spoolTitle = L(12f, XenoarchPalette.Text, true); _spoolTitle.text = "SUBLIGHT";
            _spoolVal = L(13f, XenoarchPalette.Secondary, true);
            _spoolState = L(12f, XenoarchPalette.Secondary, true, TextAnchor.MiddleCenter);
            foreach (var lab in new[] { _fuelTitle, _fuelVal, _spoolTitle, _spoolVal, _spoolState })
            { lab.style.position = Position.Absolute; HardenPlateLabel(lab); _rightPlate.Add(lab); }
            _root.Add(_rightPlate);

            _watermark = L(13f, XenoarchPalette.A(XenoarchPalette.Highlight, 0.38f), false, TextAnchor.MiddleCenter);
            _watermark.text = "XENOARCH   ·   SURVEY SUITE";
            _watermark.style.position = Position.Absolute;
            _root.Add(_watermark);

            BuildMeters();
            BuildAgl();
            _built = true;
        }

        VisualElement MakePlate()
        {
            var e = E();
            e.style.position = Position.Absolute;
            e.style.backgroundColor = Color.clear;
            e.generateVisualContent += PaintCornerBrackets;
            return e;
        }

        // ---------------------------------------------------------------- painters

        void PaintHeading(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            var rc = ctx.visualElement.contentRect;
            float w = rc.width, h = rc.height;
            if (w < 8f || h < 8f) return;
            float cx = w * 0.5f, cy = h * 0.62f, half = w * 0.5f - 8f;
            var f = _frame;
            p.strokeColor = XenoarchPalette.A(XenoarchPalette.Frame, 0.55f);
            p.lineWidth = 1f;
            p.BeginPath(); p.MoveTo(new Vector2(cx - half, cy)); p.LineTo(new Vector2(cx + half, cy)); p.Stroke();

            float window = 35f;
            float bearing = f.heading;
            for (int deg = Mathf.FloorToInt(bearing - window); deg <= Mathf.CeilToInt(bearing + window); deg++)
            {
                float wrap = Mathf.Repeat(deg, 360f);
                float off = (deg - bearing) / window;
                float x = cx + off * half;
                bool major = Mathf.Abs(wrap % 10f) < 0.01f || wrap % 10f > 9.99f;
                p.strokeColor = major ? XenoarchPalette.A(XenoarchPalette.Primary, 0.8f) : XenoarchPalette.A(XenoarchPalette.Secondary, 0.45f);
                p.lineWidth = 1f;
                float tick = major ? 10f : 5f;
                p.BeginPath(); p.MoveTo(new Vector2(x, cy)); p.LineTo(new Vector2(x, cy + tick)); p.Stroke();
            }
            // caret
            p.fillColor = XenoarchPalette.Primary;
            p.BeginPath();
            p.MoveTo(new Vector2(cx, cy - 2f));
            p.LineTo(new Vector2(cx - 6f, cy - 12f));
            p.LineTo(new Vector2(cx + 6f, cy - 12f));
            p.ClosePath(); p.Fill();
        }

        void PaintPlateChrome(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            var rc = ctx.visualElement.contentRect;
            float w = rc.width;
            // hash ticks along the inner top edge
            p.strokeColor = XenoarchPalette.A(XenoarchPalette.Primary, 0.65f);
            p.lineWidth = 1f;
            for (int i = 0; i <= 16; i++)
            {
                float x = 24f + i * (w - 48f) / 16f;
                float ln = i % 4 == 0 ? 7f : 3f;
                p.BeginPath(); p.MoveTo(new Vector2(x, 8f)); p.LineTo(new Vector2(x, 8f + ln)); p.Stroke();
            }
            // small pediment
            float cx = w * 0.5f;
            p.strokeColor = XenoarchPalette.A(XenoarchPalette.Frame, 0.85f);
            p.lineWidth = 2f;
            p.BeginPath();
            p.MoveTo(new Vector2(cx - 36f, 0f));
            p.LineTo(new Vector2(cx - 16f, -8f));
            p.LineTo(new Vector2(cx + 16f, -8f));
            p.LineTo(new Vector2(cx + 36f, 0f));
            p.Stroke();
        }

        void PaintWave(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            var rc = ctx.visualElement.contentRect;
            float w = rc.width, h = rc.height;
            if (w < 8f || h < 8f) return;
            var f = _frame;
            var col = f.sublight ? XenoarchPalette.Primary : XenoarchPalette.Highlight;
            p.strokeColor = col;
            p.lineWidth = 2f;
            p.lineJoin = LineJoin.Round;
            p.lineCap = LineCap.Round;
            float mid = h * 0.5f, amp = h * 0.5f - 4f;
            float t0 = Time.unscaledTime * 1.6f;
            int n = 90;
            p.BeginPath();
            for (int i = 0; i < n; i++)
            {
                float t = i / (n - 1f);
                float sig = Mathf.Sin((t * 9.5f + t0) * Mathf.PI) * 0.55f;
                sig += Mathf.Sin((t * 23f + t0 * 1.7f + 0.4f) * Mathf.PI) * 0.22f;
                float pingAt = Mathf.Repeat(t0 * 0.15f, 1f);
                if (t > pingAt && t < pingAt + 0.1f)
                    sig += Mathf.Sin((t - pingAt) / 0.1f * Mathf.PI) * 0.8f;
                sig *= 0.35f + 0.65f * f.signal;
                float x = 8f + t * (w - 16f);
                float y = mid - sig * amp;
                if (i == 0) p.MoveTo(new Vector2(x, y));
                else p.LineTo(new Vector2(x, y));
            }
            p.Stroke();
        }

        void PaintReticle(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            var rc = ctx.visualElement.contentRect;
            float cx = rc.width * 0.5f, cy = rc.height * 0.5f;
            var col = _frame.sublight ? XenoarchPalette.Primary : XenoarchPalette.Highlight;
            // outer dashed hash ring
            p.strokeColor = XenoarchPalette.A(col, 0.35f);
            p.lineWidth = 1f;
            const int dashes = 12;
            float r0 = 78f;
            for (int i = 0; i < dashes; i++)
            {
                float a0 = i * (360f / dashes) - 8f;
                p.BeginPath(); p.Arc(new Vector2(cx, cy), r0, a0, a0 + 16f); p.Stroke();
            }
            // mid survey ring, 4 cardinal cuts
            p.strokeColor = XenoarchPalette.A(col, 0.85f);
            p.lineWidth = 2f;
            float r1 = 52f;
            for (int i = 0; i < 4; i++)
            {
                float a0 = 20f + i * 90f;
                p.BeginPath(); p.Arc(new Vector2(cx, cy), r1, a0, a0 + 50f); p.Stroke();
            }
            // inner diamond
            p.strokeColor = XenoarchPalette.A(col, 0.9f);
            p.lineWidth = 1.5f;
            float ds = 16f;
            p.BeginPath();
            p.MoveTo(new Vector2(cx, cy - ds)); p.LineTo(new Vector2(cx + ds, cy));
            p.LineTo(new Vector2(cx, cy + ds)); p.LineTo(new Vector2(cx - ds, cy));
            p.ClosePath(); p.Stroke();
            // micro cross
            p.strokeColor = XenoarchPalette.A(XenoarchPalette.Text, 0.8f);
            p.lineWidth = 1f;
            p.BeginPath(); p.MoveTo(new Vector2(cx - 6f, cy)); p.LineTo(new Vector2(cx + 6f, cy)); p.Stroke();
            p.BeginPath(); p.MoveTo(new Vector2(cx, cy - 6f)); p.LineTo(new Vector2(cx, cy + 6f)); p.Stroke();
            // carved corner ticks
            p.strokeColor = XenoarchPalette.A(XenoarchPalette.Primary, 0.8f);
            p.lineWidth = 2f;
            float gap = 60f, arm = 10f;
            void Tick(float dx, float dy)
            {
                float x = cx + dx * gap, y = cy + dy * gap;
                p.BeginPath(); p.MoveTo(new Vector2(x, y)); p.LineTo(new Vector2(x - dx * arm, y)); p.Stroke();
                p.BeginPath(); p.MoveTo(new Vector2(x, y)); p.LineTo(new Vector2(x, y - dy * arm)); p.Stroke();
            }
            Tick(-1, -1); Tick(1, -1); Tick(1, 1); Tick(-1, 1);
        }

        void PaintArc(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            var rc = ctx.visualElement.contentRect;
            var f = _frame;
            // Local coordinates match the mockup: arc centre sits below the element, peak is the top of this ve.
            float cx = rc.width * 0.5f;
            // The element is laid out so its bottom is the screen bottom; the arc centre in panel space is y=1168,
            // element top is ~720, so local cy = 1168 - top.
            float cy = f.arcLocalCy, sc = f.arcScale > 0.1f ? f.arcScale : 1f;
            float rO = ArchRadius * sc, rT = 376f * sc, rP = ArchPowerR * sc;
            // Unity Painter2D: 0 = east, -90 = up (same convention as SpaceTargetHud's dwell ring).
            const float midA = ArchMidA, span = ArchSpan;
            float a0 = midA - span * 0.5f, a1 = midA + span * 0.5f;
            var cyan = XenoarchPalette.Highlight;
            var amber = XenoarchPalette.Primary;
            float trackW = Mathf.Max(1f, 1.35f * sc);
            float speedW = Mathf.Max(2f, 2.4f * sc);
            float thrW = Mathf.Max(1f, 1.5f * sc);

            void Arc(float r, float width, Color col, float from, float to)
            {
                if (from > to) { float tmp = from; from = to; to = tmp; }
                if (to - from < 0.2f) return;
                p.strokeColor = col; p.lineWidth = width; p.lineCap = LineCap.Butt;
                p.BeginPath(); p.Arc(new Vector2(cx, cy), r, from, to); p.Stroke();
            }

            // Slim teal outer track + a faint inner companion rail.
            Arc(rO - 6f * sc, Mathf.Max(1f, 1f * sc), XenoarchPalette.A(cyan, 0.22f), a0, a1);
            Arc(rO, trackW, XenoarchPalette.A(cyan, 0.5f), a0, a1);
            float speedA = a0 + span * Mathf.Clamp01(f.speed01);
            float thrA = a0 + span * Mathf.Clamp01(f.throttle01);
            Arc(rO, speedW, XenoarchPalette.A(amber, 0.95f), a0, speedA);
            Arc(rT, Mathf.Max(1f, 1.1f * sc), XenoarchPalette.A(cyan, 0.28f), a0, a1);
            Arc(rT, thrW, f.sublight ? XenoarchPalette.A(amber, 0.9f) : XenoarchPalette.A(cyan, 0.9f), a0, thrA);

            // Fine outer ticks. Painter2D: 0 = east, -90 = up; x = cx + r*cos(θ), y = cy + r*sin(θ).
            for (int i = 0; i <= 24; i++)
            {
                float t = i / 24f;
                float ang = (a0 + span * t) * Mathf.Deg2Rad;
                float ca = Mathf.Cos(ang), sa = Mathf.Sin(ang);
                bool end = i == 0 || i == 24;
                bool major = i % 4 == 0;
                float r1 = rO + 3f * sc, r2 = rO + (end ? 13f : major ? 11f : 6f) * sc;
                p.strokeColor = XenoarchPalette.A(end ? amber : cyan, end ? 0.9f : major ? 0.8f : 0.4f);
                p.lineWidth = end || major ? Mathf.Max(1f, 1.2f * sc) : 1f;
                p.BeginPath();
                p.MoveTo(new Vector2(cx + r1 * ca, cy + r1 * sa));
                p.LineTo(new Vector2(cx + r2 * ca, cy + r2 * sa));
                p.Stroke();
            }

            // Slim amber speed pointer at the fill tip (no heavy blob needle).
            float nAng = speedA * Mathf.Deg2Rad;
            float nca = Mathf.Cos(nAng), nsa = Mathf.Sin(nAng);
            p.strokeColor = XenoarchPalette.A(amber, 0.95f);
            p.lineWidth = Mathf.Max(1.15f, 1.35f * sc);
            p.BeginPath();
            p.MoveTo(new Vector2(cx + (rO - 5f * sc) * nca, cy + (rO - 5f * sc) * nsa));
            p.LineTo(new Vector2(cx + (rO + 8f * sc) * nca, cy + (rO + 8f * sc) * nsa));
            p.Stroke();

            // Thin inner power segments (ION / SUB / SCAN / SHD).
            const float pSpan = 18f, pGap = 8f;
            float total = 4f * pSpan + 3f * pGap;
            float pStart = midA - total * 0.5f;
            float[] vals = { f.powerIon, f.powerSub, f.powerScan, f.powerShd };
            Color[] cols = { XenoarchPalette.Primary, XenoarchPalette.Primary, XenoarchPalette.Highlight, XenoarchPalette.Highlight };
            float thick = Mathf.Max(2f, ArchPowerThick * sc);
            for (int i = 0; i < 4; i++)
            {
                float s0 = pStart + i * (pSpan + pGap), s1 = s0 + pSpan;
                Arc(rP, thick, XenoarchPalette.A(cyan, 0.22f), s0, s1);
                float fillTo = s0 + pSpan * Mathf.Clamp01(vals[i]);
                if (fillTo - s0 >= 0.2f)
                    Arc(rP, thick, XenoarchPalette.A(cols[i], 0.95f), s0, fillTo);
            }

            if (SpaceShipPilot.ThirdPerson)
                PaintArchMeters(p, cx, cy, sc, rO);
        }

        void PaintStrata(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            var rc = ctx.visualElement.contentRect;
            var f = _frame;
            var cyan = XenoarchPalette.Highlight;
            void Bar(float y, float fill, Color col, bool show)
            {
                float x = 0f, w = rc.width, h = 5f;
                // Slim 5 px telemetry track: translucent wash, clean fill, 1 px teal outline.
                p.fillColor = new Color(0f, 0.04f, 0.05f, 0.42f);
                p.BeginPath(); p.MoveTo(new Vector2(x, y)); p.LineTo(new Vector2(x + w, y));
                p.LineTo(new Vector2(x + w, y + h)); p.LineTo(new Vector2(x, y + h)); p.ClosePath(); p.Fill();
                if (show)
                {
                    float fw = Mathf.Max(0f, w * Mathf.Clamp01(fill));
                    if (fw > 1f)
                    {
                        p.fillColor = XenoarchPalette.A(col, 0.92f);
                        p.BeginPath(); p.MoveTo(new Vector2(x + 1f, y + 1f)); p.LineTo(new Vector2(x + fw - 1f, y + 1f));
                        p.LineTo(new Vector2(x + fw - 1f, y + h - 1f)); p.LineTo(new Vector2(x + 1f, y + h - 1f)); p.ClosePath(); p.Fill();
                    }
                }
                p.strokeColor = XenoarchPalette.A(cyan, 0.7f);
                p.lineWidth = 1f;
                p.BeginPath(); p.MoveTo(new Vector2(x, y)); p.LineTo(new Vector2(x + w, y));
                p.LineTo(new Vector2(x + w, y + h)); p.LineTo(new Vector2(x, y + h)); p.ClosePath(); p.Stroke();
            }
            Bar(0f, f.shield01, XenoarchPalette.Highlight, f.showShields);
            Bar(60f, f.hull01, XenoarchPalette.Primary, true);
        }

        void PaintReserves(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            var f = _frame;
            var cyan = XenoarchPalette.Highlight;
            var amber = XenoarchPalette.Primary;
            // Slim fuel vial (thin telemetry tube, same origin so FUEL labels stay put).
            float vx = 30f, vy = 42f, vw = 8f, vh = 100f, cr = 3f;
            p.fillColor = new Color(0f, 0.04f, 0.05f, 0.42f);
            p.BeginPath();
            p.MoveTo(new Vector2(vx + 1f, vy + cr));
            p.LineTo(new Vector2(vx + 1f, vy + vh - cr));
            p.LineTo(new Vector2(vx + vw - 1f, vy + vh - cr));
            p.LineTo(new Vector2(vx + vw - 1f, vy + cr));
            p.ClosePath(); p.Fill();
            p.strokeColor = XenoarchPalette.A(cyan, 0.8f);
            p.lineWidth = 1f;
            p.BeginPath();
            p.MoveTo(new Vector2(vx, vy + cr));
            p.LineTo(new Vector2(vx, vy + vh - cr));
            p.Arc(new Vector2(vx + cr, vy + vh - cr), cr, 180f, 270f);
            p.LineTo(new Vector2(vx + vw - cr, vy + vh));
            p.Arc(new Vector2(vx + vw - cr, vy + vh - cr), cr, 270f, 360f);
            p.LineTo(new Vector2(vx + vw, vy + cr));
            p.Arc(new Vector2(vx + vw - cr, vy + cr), cr, 0f, 90f);
            p.LineTo(new Vector2(vx + cr, vy));
            p.Arc(new Vector2(vx + cr, vy + cr), cr, 90f, 180f);
            p.ClosePath(); p.Stroke();
            // Amber cap tick
            p.strokeColor = XenoarchPalette.A(amber, 0.9f);
            p.lineWidth = 1f;
            p.BeginPath();
            p.MoveTo(new Vector2(vx - 2f, vy - 3f));
            p.LineTo(new Vector2(vx + vw + 2f, vy - 3f));
            p.Stroke();
            float fillH = (vh - 4f) * Mathf.Clamp01(f.fuel01);
            if (fillH > 1f)
            {
                p.fillColor = XenoarchPalette.A(cyan, 0.85f);
                float top = vy + vh - 2f - fillH;
                p.BeginPath();
                p.MoveTo(new Vector2(vx + 1.5f, top));
                p.LineTo(new Vector2(vx + vw - 1.5f, top));
                p.LineTo(new Vector2(vx + vw - 1.5f, vy + vh - 2f));
                p.LineTo(new Vector2(vx + 1.5f, vy + vh - 2f));
                p.ClosePath(); p.Fill();
            }

            // Thin sublight spool ring (same centre so SUBLIGHT labels stay put).
            float sx = 230f, sy = 92f, sr = 34f;
            var col = f.sublight || f.spool01 > 0.05f ? amber : XenoarchPalette.Secondary;
            p.strokeColor = XenoarchPalette.A(cyan, 0.45f);
            p.lineWidth = 1.15f;
            p.BeginPath(); p.Arc(new Vector2(sx, sy), sr, 0f, 360f); p.Stroke();
            p.strokeColor = col; p.lineWidth = 2f; p.lineCap = LineCap.Butt;
            p.BeginPath(); p.Arc(new Vector2(sx, sy), sr - 3f, -90f, -90f + 360f * Mathf.Clamp01(f.spool01)); p.Stroke();
            for (int i = 0; i < 4; i++)
            {
                float a = i * 90f * Mathf.Deg2Rad;
                // 270° is up in this Painter2D convention; mark it with a short amber tick.
                p.strokeColor = XenoarchPalette.A(i == 3 ? amber : cyan, i == 3 ? 0.9f : 0.5f);
                p.lineWidth = 1f;
                p.BeginPath();
                p.MoveTo(new Vector2(sx + (sr - 10f) * Mathf.Cos(a), sy + (sr - 10f) * Mathf.Sin(a)));
                p.LineTo(new Vector2(sx + (sr - 5f) * Mathf.Cos(a), sy + (sr - 5f) * Mathf.Sin(a)));
                p.Stroke();
            }
        }

        void PaintCornerBrackets(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D;
            var rc = ctx.visualElement.contentRect;
            float w = rc.width, h = rc.height, arm = 16f, m = 1f;
            var cyan = XenoarchPalette.Highlight;
            var amber = XenoarchPalette.Primary;
            p.strokeColor = XenoarchPalette.A(cyan, 0.85f);
            p.lineWidth = 1f;
            void Corner(float x, float y, float dx, float dy)
            {
                p.BeginPath(); p.MoveTo(new Vector2(x + dx * arm, y)); p.LineTo(new Vector2(x, y)); p.LineTo(new Vector2(x, y + dy * arm)); p.Stroke();
            }
            Corner(m, m, 1, 1); Corner(w - m, m, -1, 1); Corner(m, h - m, 1, -1); Corner(w - m, h - m, -1, -1);

            // Short amber ticks at the inner ends of the top brackets.
            p.strokeColor = XenoarchPalette.A(amber, 0.9f);
            p.lineWidth = 1f;
            p.BeginPath(); p.MoveTo(new Vector2(m + arm, m)); p.LineTo(new Vector2(m + arm, m + 4f)); p.Stroke();
            p.BeginPath(); p.MoveTo(new Vector2(w - m - arm, m)); p.LineTo(new Vector2(w - m - arm, m + 4f)); p.Stroke();

            // Thin teal hairline under the 12 px header.
            p.strokeColor = XenoarchPalette.A(cyan, 0.45f);
            p.lineWidth = 1f;
            p.BeginPath(); p.MoveTo(new Vector2(16f, 28f)); p.LineTo(new Vector2(w - 16f, 28f)); p.Stroke();
        }

        // ---------------------------------------------------------------- update

        void LateUpdate()
        {
            if (_doc == null) return;
            if (_built && (_root == null || _root.panel == null)) { _built = false; _root?.RemoveFromHierarchy(); }
            if (!_built) Build();
            if (!_built) return;

            var d = SpaceFlightDirector.Instance;
            var s = SpaceFlightSettings.Active;
            var cam = d != null && d.CameraRig != null ? d.CameraRig.SpaceCamera : null;
            bool flying = d != null && d.Pilot != null && d.Pilot.Controlling && cam != null && cam.isActiveAndEnabled && !UIState.BlocksGameplay;
            bool show = flying && s != null && s.hud.showFlightHud;
            Visible = show;
            if (!show)
            {
                OwnsTargetPlate = false;
                HideMeters();
                HideAgl();
                XenoarchUI.Show(_root, false);
                return;
            }
            XenoarchUI.Show(_root, true);
            _root.style.opacity = Mathf.Clamp01(s.hud.opacity);

            float W = _root.resolvedStyle.width, H = _root.resolvedStyle.height;
            if (!(W > 100f) || !(H > 100f)) { W = RefW; H = RefH; }
            float sx = W / RefW, sy = H / RefH;
            float scale = Mathf.Max(0.5f, s.hud.scale);
            float arcS = scale * Mathf.Max(0.5f, s.hud.flightHudArcScale);
            float plateS = scale * Mathf.Max(0.5f, s.hud.flightHudPlateScale);
            float reticleS = scale * Mathf.Max(0.5f, s.hud.flightHudReticleScale);

            Gather(d, s);
            Layout(W, H, sx, sy, scale, arcS, plateS, reticleS);
            TickMeters(d, s);
            TickAgl(d, s, W, H, sx, sy, scale);
            float jolt = SpaceShipIntegrity.ImpactJolt;
            if (jolt > 0.01f)
            {
                float t = Time.unscaledTime * 38f;
                float ox = (Mathf.PerlinNoise(t, 0.17f) * 2f - 1f) * jolt * 11f;
                float oy = (Mathf.PerlinNoise(0.41f, t) * 2f - 1f) * jolt * 8f;
                _root.style.translate = new Translate(ox, oy);
            }
            else _root.style.translate = new Translate(0, 0);
            RefreshLabels();

            OwnsTargetPlate = _frame.hasTarget;
            _plate.style.display = _frame.hasTarget ? DisplayStyle.Flex : DisplayStyle.None;

            if (Time.unscaledTime >= _waveAt) { _waveAt = Time.unscaledTime + 0.05f; _waveVe.MarkDirtyRepaint(); _rightDial.MarkDirtyRepaint(); }
            if (Time.unscaledTime >= _arcAt) { _arcAt = Time.unscaledTime + 0.03f; _arcVe.MarkDirtyRepaint(); _headingVe.MarkDirtyRepaint(); }
            if (Time.unscaledTime >= _platesAt) { _platesAt = Time.unscaledTime + 0.1f; _leftBars.MarkDirtyRepaint(); }
        }

        void Gather(SpaceFlightDirector d, SpaceFlightSettings s)
        {
            var p = d.Pilot;
            var tg = d.Targeting;
            var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
            var f = _frame;
            var live = SpaceFlightReadout.Capture();
            f.sublight = live.sublight;
            f.heading = live.headingDeg;
            float ionMax = Mathf.Max(1f, s.ion.maxSpeed);
            f.speedMps = live.speedMps;
            f.speed01 = f.sublight ? Mathf.Clamp01(Mathf.Max(p != null ? p.SublightLevel : 0f, live.speedMps > 1f ? 0.5f : 0f)) : Mathf.Clamp01(Mathf.Abs(f.speedMps) / ionMax);
            f.throttle01 = live.throttle01;
            f.boost = live.boost;
            // Power and hull still have no systems. Shields are the star-heat / hazard pool.
            f.powerIon = f.powerSub = f.powerScan = f.powerShd = 0f;
            f.showShields = live.hasShields;
            f.shield01 = live.shield01;
            f.shieldText = live.shieldText;
            f.showHull = live.hasHull;
            f.hull01 = live.hull01;
            f.hullText = live.hullText;
            f.fuel01 = live.fuel01;
            f.fuel = live.fuel;
            f.fuelCap = live.fuelCap;
            f.spool01 = live.spool01;
            f.cruiseLocked = live.cruiseLocked;
            f.cruiseTarget = live.cruiseTarget;
            f.offTargetWarn = p != null && p.OffTargetWarningVisible;
            // Active tank: shuttle main while the shuttle is out, otherwise the mothership (SpaceFlightReadout).
            f.fuelEmpty = p != null && p.Controlling && ShuttleTanks.IsEmpty(live.fuel);
            f.fuelLow = p != null && p.Controlling && ShuttleTanks.IsLow01(live.fuel01);

            // Target plate: locked, else tagged destination. Same sources as SpaceTargetHud.
            var target = tg != null ? (tg.Locked ?? tg.TaggedTarget()) : null;
            f.hasTarget = target != null;
            f.target = target;
            f.signal = 0f;
            if (target != null)
            {
                float maxM = s.targeting.maxLockDistanceAU * Mathf.Max(1f, s.scale.metersPerAU);
                float closeness = maxM > 1f && target.type != SpaceTarget.Type.System
                    ? Mathf.Clamp01(1f - (float)(target.distance / maxM))
                    : 0.7f;
                f.signal = Mathf.Clamp01(0.45f + 0.4f * closeness + (x != null ? x.Ship.scannerLevel * 0.03f : 0f));
                if (tg != null && tg.Locked == target) f.signal = Mathf.Max(f.signal, 0.7f);
            }
            f.arcScale = 1f; // paint uses baked mockup radii; element itself is scaled in Layout
        }

        static float Heading(SpaceFlightDirector d)
        {
            var q = d.Origin != null ? d.Origin.FocusRotation : Quaternion.identity;
            var fwd = q * Vector3.forward;
            float yaw = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
            return Mathf.Repeat(yaw, 360f);
        }

        void Layout(float W, float H, float sx, float sy, float scale, float arcS, float plateS, float reticleS)
        {
            var f = _frame;
            // Heading tape at the top centre.
            float headW = 720f * scale * sx, headH = 70f * scale * sy;
            _headingVe.style.left = (W - headW) * 0.5f;
            _headingVe.style.top = 8f * sy;
            _headingVe.style.width = headW;
            _headingVe.style.height = headH;
            _headingLab.style.left = (W - 280f * scale * sx) * 0.5f;
            _headingLab.style.top = 10f * sy;
            _headingLab.style.width = 280f * scale * sx;
            _headingLab.style.height = 20f * scale * sy;
            _headingLab.style.fontSize = 14f * scale;

            // Target plate
            float pw = 580f * scale * sx, ph = 154f * scale * sy;
            _plate.style.left = (W - pw) * 0.5f;
            _plate.style.top = 86f * sy;
            _plate.style.width = pw;
            _plate.style.height = ph;
            _kickLab.style.left = 0; _kickLab.style.right = 0; _kickLab.style.top = 14f * scale; _kickLab.style.height = 16f * scale;
            _kickLab.style.fontSize = 12f * scale;
            _nameLab.style.left = 0; _nameLab.style.right = 0; _nameLab.style.top = 32f * scale; _nameLab.style.height = 30f * scale;
            _nameLab.style.fontSize = 26f * scale;
            _metaLab.style.left = 0; _metaLab.style.right = 0; _metaLab.style.top = 62f * scale; _metaLab.style.height = 18f * scale;
            _metaLab.style.fontSize = 13f * scale;
            _waveVe.style.left = 16f * scale; _waveVe.style.right = 16f * scale;
            _waveVe.style.top = 86f * scale; _waveVe.style.bottom = 22f * scale;
            _traceLab.style.left = 0; _traceLab.style.right = 0; _traceLab.style.bottom = 4f * scale; _traceLab.style.height = 16f * scale;
            _traceLab.style.fontSize = 11f * scale;

            // 1P: reticle stays at screen centre. 3P: project the lead reticle (nose + mouse offset) so it
            // moves with the mouse while the chase camera keeps the ship steady in lower-center.
            const float reticle = 168f;
            float rx = W * 0.5f, ry = H * 0.5f;
            bool hideReticle = false;
            var d = SpaceFlightDirector.Instance;
            var cam = d != null && d.CameraRig != null ? d.CameraRig.SpaceCamera : null;
            var p = d != null ? d.Pilot : null;
            if (p != null && SpaceShipPilot.ThirdPerson && p.Controlling && cam != null
                && p.TryGetReticleScreen(cam, W, H, out var ui, out bool inFront))
            {
                rx = ui.x; ry = ui.y;
                hideReticle = !inFront;
            }
            else if (p != null && p.Controlling && !SpaceShipPilot.ThirdPerson)
            {
                var offset = p.CockpitReticleOffset;
                rx += offset.x * 20f * scale;
                ry -= offset.y * 20f * scale;
            }
            _reticleVe.style.display = hideReticle ? DisplayStyle.None : DisplayStyle.Flex;
            _markLab.style.display = hideReticle ? DisplayStyle.None : DisplayStyle.Flex;
            _reticleVe.style.left = rx - reticle * 0.5f;
            _reticleVe.style.top = ry - reticle * 0.5f;
            _reticleVe.style.width = reticle;
            _reticleVe.style.height = reticle;
            _reticleVe.style.scale = new Scale(new Vector2(reticleS, reticleS));
            _reticleVe.style.transformOrigin = new TransformOrigin(Length.Percent(50), Length.Percent(50));
            _markLab.style.left = rx + 88f * reticleS;
            _markLab.style.top = ry - 8f * reticleS;
            _markLab.style.fontSize = 11f * reticleS;

            // Bottom sensor arc + speed cluster. Shrink toward the bottom of the 1080
            // reference so a 0.70 scale keeps the numbers tucked under the smaller peak.
            float arcMul = arcS / Mathf.Max(0.01f, scale);
            float ArcY(float y1080) => (1080f + (y1080 - 1080f) * arcMul) * sy;
            float arcCy = ArcY(1168f);
            float arcTop = Mathf.Max(0f, Mathf.Min(ArcY(700f), arcCy - (390f + 24f) * arcS));
            // 3P docks pitch / G to the arch wings; needs arc geometry this frame.
            LayoutMeters(W, H, sx, sy, reticleS, rx, ry, hideReticle, arcCy, arcS);

            _arcVe.style.left = 0; _arcVe.style.right = 0;
            _arcVe.style.top = arcTop;
            _arcVe.style.bottom = 0;
            _arcVe.style.scale = new Scale(Vector2.one);
            f.arcLocalCy = arcCy - arcTop;
            f.arcScale = arcS;

            // Speed / mode labels under the arc peak (mockup y=928, scaled with the arc).
            float labW = 360f * arcS * sx;
            _speedLab.style.left = (W - labW) * 0.5f;
            _speedLab.style.top = ArcY(928f);
            _speedLab.style.width = labW; _speedLab.style.height = 56f * arcS * sy;
            _speedLab.style.fontSize = 54f * arcS;
            _unitLab.style.left = (W - labW) * 0.5f; _unitLab.style.top = ArcY(980f);
            _unitLab.style.width = labW; _unitLab.style.height = 18f * arcS * sy;
            _unitLab.style.fontSize = 16f * arcS;
            _modeLab.style.left = (W - labW) * 0.5f; _modeLab.style.top = ArcY(998f);
            _modeLab.style.width = labW; _modeLab.style.height = 16f * arcS * sy;
            _modeLab.style.fontSize = 13f * arcS;
            _thrLab.style.left = (W - labW) * 0.5f; _thrLab.style.top = ArcY(1014f);
            _thrLab.style.width = labW; _thrLab.style.height = 16f * arcS * sy;
            _thrLab.style.fontSize = 13f * arcS;
            float warnW = 720f * reticleS;
            _warnLab.style.left = (W - warnW) * 0.5f;
            _warnLab.style.top = H * 0.5f - 140f * reticleS;
            _warnLab.style.width = warnW;
            _warnLab.style.height = 32f * reticleS;
            _warnLab.style.fontSize = 22f * reticleS;

            PlacePowerLabel(_ionLab, 0, W, H, sy, arcS, arcCy);
            PlacePowerLabel(_subLab, 1, W, H, sy, arcS, arcCy);
            PlacePowerLabel(_scanLab, 2, W, H, sy, arcS, arcCy);
            PlacePowerLabel(_shdLab, 3, W, H, sy, arcS, arcCy);

            // Corner plates: 24 px outer/bottom margins, mirrored 300x168 (approved t647u mockup).
            float marginX = HudLayout.Margin * sx, marginY = HudLayout.Margin * sy;
            float plW = 300f * plateS * sx, plH = 168f * plateS * sy;
            _leftPlate.style.left = marginX;
            _leftPlate.style.top = H - marginY - plH;
            _leftPlate.style.width = plW; _leftPlate.style.height = plH;
            _rightPlate.style.left = W - marginX - plW;
            _rightPlate.style.top = H - marginY - plH;
            _rightPlate.style.width = plW; _rightPlate.style.height = plH;

            _shieldName.style.left = 16f * plateS; _shieldName.style.top = 36f * plateS;
            _shieldVal.style.right = 16f * plateS; _shieldVal.style.top = 36f * plateS; _shieldVal.style.width = 48f * plateS;
            _hullName.style.left = 16f * plateS; _hullName.style.top = 96f * plateS;
            _hullVal.style.right = 16f * plateS; _hullVal.style.top = 96f * plateS; _hullVal.style.width = 48f * plateS;
            _leftBars.style.left = 16f * plateS; _leftBars.style.right = 16f * plateS;
            _leftBars.style.top = 54f * plateS; _leftBars.style.height = 82f * plateS;

            _rightDial.style.left = 0; _rightDial.style.right = 0; _rightDial.style.top = 0; _rightDial.style.bottom = 0;
            _rightDial.style.scale = new Scale(new Vector2(plateS, plateS));
            _rightDial.style.transformOrigin = new TransformOrigin(0, 0);
            _fuelTitle.style.left = 72f * plateS; _fuelTitle.style.top = 50f * plateS;
            _fuelVal.style.left = 72f * plateS; _fuelVal.style.top = 68f * plateS;
            _spoolTitle.style.left = 160f * plateS; _spoolTitle.style.top = 30f * plateS;
            _spoolVal.style.left = 160f * plateS; _spoolVal.style.top = 46f * plateS;
            _spoolState.style.left = 190f * plateS; _spoolState.style.top = 136f * plateS; _spoolState.style.width = 80f * plateS;

            _watermark.style.left = (W - 400f * arcS * sx) * 0.5f;
            _watermark.style.top = ArcY(1048f);
            _watermark.style.width = 400f * arcS * sx;
            _watermark.style.fontSize = 13f * arcS;
        }

        void PlacePowerLabel(Label lab, int index, float W, float H, float sy, float arcS, float arcCy)
        {
            // Same geometry as PaintArc power segments, then put the label under the lowest point.
            const float midA = -90f, pSpan = 18f, pGap = 8f;
            float total = 4f * pSpan + 3f * pGap;
            float s0 = midA - total * 0.5f + index * (pSpan + pGap);
            float r = ArchPowerR * arcS, thick = ArchPowerThick * arcS;
            float cx = W * 0.5f, cy = arcCy;
            float maxY = -9999f, accX = 0f; int n = 0;
            for (int k = 0; k <= 2; k++)
            {
                float a = (s0 + pSpan * (k * 0.5f)) * Mathf.Deg2Rad;
                float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                float x1 = cx + r * ca, y1 = cy + r * sa;
                float x2 = cx + (r - thick * 0.5f) * ca, y2 = cy + (r - thick * 0.5f) * sa;
                accX += x1 + x2; n += 2;
                if (y1 > maxY) maxY = y1;
                if (y2 > maxY) maxY = y2;
            }
            float lw = 64f * arcS;
            lab.style.left = accX / n - lw * 0.5f;
            lab.style.top = maxY + 5f * arcS;
            lab.style.width = lw; lab.style.height = 16f * arcS;
            lab.style.fontSize = 12f * arcS;
        }

        void RefreshLabels()
        {
            var f = _frame;
            int hd = Mathf.RoundToInt(f.heading);
            if (hd != _headingShown)
            {
                _headingShown = hd;
                _headingLab.text = $"{f.heading:000.00}°  SURVEY";
            }

            FormatSpeed(f.speedMps, f.sublight, out string speed, out string unit);
            if (speed != _speedShown) { _speedShown = speed; _speedLab.text = speed; }
            if (unit != _unitShown) { _unitShown = unit; _unitLab.text = unit; }
            string mode = f.cruiseLocked
                ? (string.IsNullOrEmpty(f.cruiseTarget) ? "CRUISE" : $"CRUISE → {f.cruiseTarget}")
                : f.sublight
                ? (f.spool01 >= 0.99f && Mathf.Abs(f.speedMps) > 1f ? "SUBLIGHT CRUISE" : "SUBLIGHT SPOOL")
                : (f.boost > 0.05f ? "ION BOOST" : "ION CRUISE");
            if (mode != _modeShown)
            {
                _modeShown = mode;
                _modeLab.text = mode;
                _modeLab.style.color = f.sublight ? XenoarchPalette.Primary : XenoarchPalette.Highlight;
            }
            string thr = $"THR  {Mathf.RoundToInt(f.throttle01 * 100f)}%";
            if (thr != _thrShown) { _thrShown = thr; _thrLab.text = thr; }

            _ionLab.style.color = f.powerIon > 0.3f ? XenoarchPalette.Text : XenoarchPalette.Secondary;
            _subLab.style.color = f.powerSub > 0.3f ? XenoarchPalette.Text : XenoarchPalette.Secondary;
            _scanLab.style.color = f.powerScan > 0.3f ? XenoarchPalette.Text : XenoarchPalette.Secondary;
            _shdLab.style.color = f.powerShd > 0.3f ? XenoarchPalette.Text : XenoarchPalette.Secondary;

            if (f.hasTarget && f.target != null)
            {
                string kick = f.sublight && !string.IsNullOrEmpty(SpaceFlightDirector.Instance.Pilot.SublightTargetName)
                    ? "SIGNAL LOCK  ·  GOLD ROUTE"
                    : "SIGNAL LOCK  ·  ARTIFACT RESONANCE";
                if (kick != _kickShown) { _kickShown = kick; _kickLab.text = kick; }
                string name = f.target.name != null ? f.target.name.ToUpperInvariant() : "";
                if (f.sublight && SpaceFlightDirector.Instance.Pilot.SublightTargetName != null
                    && string.Equals(SpaceFlightDirector.Instance.Pilot.SublightTargetName, f.target.name, System.StringComparison.OrdinalIgnoreCase))
                    name = name + "  ·  GOLD ROUTE";
                if (name != _nameShown) { _nameShown = name; _nameLab.text = name; }
                string meta = TargetMeta(f.target, SpaceFlightSettings.Active, f.signal);
                if (meta != _metaShown) { _metaShown = meta; _metaLab.text = meta; }
                _traceLab.text = $"RESIDUE TRACE  {1.8f + f.signal * 4.2f:0.0} Hz";
            }

            _shieldVal.text = f.showShields && !string.IsNullOrEmpty(f.shieldText) ? f.shieldText : SpaceFlightReadout.NA;
            _hullVal.text = f.showHull && !string.IsNullOrEmpty(f.hullText) ? f.hullText : SpaceFlightReadout.NA;
            _shieldName.style.display = DisplayStyle.Flex;
            _shieldVal.style.display = DisplayStyle.Flex;

            string fuel = $"{Mathf.RoundToInt(f.fuel01 * 100f)}%   {f.fuel:0.0} / {f.fuelCap:0}";
            if (fuel != _fuelShown) { _fuelShown = fuel; _fuelVal.text = fuel; }
            string spool = $"{Mathf.RoundToInt(f.spool01 * 100f)}%";
            if (spool != _spoolShown) { _spoolShown = spool; _spoolVal.text = spool; }
            string st = f.cruiseLocked ? "CRUISE LOCK" : f.sublight ? (f.spool01 >= 0.99f ? "CRUISE" : "SPOOLING") : "STANDBY";
            if (st != _spoolStateShown)
            {
                _spoolStateShown = st;
                _spoolState.text = st;
                var col = f.sublight || f.cruiseLocked ? XenoarchPalette.Primary : XenoarchPalette.Secondary;
                _spoolVal.style.color = col; _spoolState.style.color = col;
            }

            if (f.offTargetWarn)
            {
                _warnLab.text = "SHIP OFF TARGET";
                _warnLab.style.color = XenoarchPalette.WarnText;
                _warnLab.style.display = DisplayStyle.Flex;
            }
            else if (f.fuelEmpty)
            {
                _warnLab.text = SpaceShipPilot.ReserveTransferHint != null ? "OUT OF FUEL · " + SpaceShipPilot.ReserveTransferHint : "OUT OF FUEL";
                _warnLab.style.color = XenoarchPalette.WarnText;
                _warnLab.style.display = DisplayStyle.Flex;
            }
            else if (f.fuelLow)
            {
                _warnLab.text = SpaceShipPilot.ReserveTransferHint != null ? "LOW FUEL · " + SpaceShipPilot.ReserveTransferHint : "LOW FUEL";
                _warnLab.style.color = XenoarchPalette.WarnText;
                _warnLab.style.display = DisplayStyle.Flex;
            }
            else
            {
                _warnLab.text = "";
                _warnLab.style.display = DisplayStyle.None;
            }
        }

        static void FormatSpeed(float mps, bool sublight, out string speed, out string unit)
        {
            float a = Mathf.Abs(mps);
            if (a >= 1000f) speed = $"{a / 1000f:0.0}k";
            else speed = $"{a:0}";
            if (TryWarpFactor(a, out float warp, out bool max))
                unit = max ? "m/s  ·  WARP 6.0  MAX" : $"m/s  ·  WARP {warp:0.0}";
            else if (a >= 10000f && sublight)
                unit = "m/s  ·  FTL";
            else
                unit = "m/s";
            if (mps < -0.5f) speed = "−" + speed;
        }

        /// <summary>Incremental warp factor from true speed. 16 km/s = 1.0, 40 = 2.0, 100 = 3.0,
        /// 200 = 4.0, just under 350 = 5.0, 350 km/s and above = 6.0 MAX.</summary>
        static bool TryWarpFactor(float speedMps, out float warp, out bool max)
        {
            const float w1 = 16000f, w2 = 40000f, w3 = 100000f, w4 = 200000f, w5 = 350000f;
            float a = Mathf.Abs(speedMps);
            max = a >= w5;
            if (a < w1) { warp = 0f; max = false; return false; }
            if (max) { warp = 6f; return true; }
            if (a < w2) warp = Mathf.Lerp(1f, 2f, Mathf.InverseLerp(w1, w2, a));
            else if (a < w3) warp = Mathf.Lerp(2f, 3f, Mathf.InverseLerp(w2, w3, a));
            else if (a < w4) warp = Mathf.Lerp(3f, 4f, Mathf.InverseLerp(w3, w4, a));
            else warp = Mathf.Lerp(4f, 5f, Mathf.InverseLerp(w4, w5, a));
            return true;
        }

        static string TargetMeta(SpaceTarget c, SpaceFlightSettings s, float signal)
        {
            string kind = c.type switch
            {
                SpaceTarget.Type.Body => "BODY",
                SpaceTarget.Type.Station => "STATION",
                SpaceTarget.Type.LandableAsteroid => "ASTEROID",
                SpaceTarget.Type.AsteroidField => "FIELD",
                SpaceTarget.Type.System => "SYSTEM",
                _ => "TARGET"
            };
            if (c.type == SpaceTarget.Type.Body && c.body != null && !string.IsNullOrEmpty(c.body.displayName))
            {
                // Keep the generic kind; landing is called out separately.
            }
            string range;
            if (c.type == SpaceTarget.Type.System)
            {
                var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
                var pb = x != null ? x.PlottedBody : null;
                range = pb != null && x != null ? $"{x.DistanceLy(pb):0.00} ly" : "—";
            }
            else range = SpaceTargeting.FormatDistance(c.distance, s);

            bool landable = c.type == SpaceTarget.Type.Station || c.type == SpaceTarget.Type.LandableAsteroid
                            || (c.type == SpaceTarget.Type.Body && c.body != null && c.body.HasLanding);
            string land = landable ? "LANDABLE" : (c.type == SpaceTarget.Type.Body ? "ORBIT" : "");
            string sig = $"SIG {Mathf.RoundToInt(signal * 100f)}%";
            return string.IsNullOrEmpty(land) ? $"{kind}   {range}   {sig}" : $"{kind}   {range}   {land}   {sig}";
        }

        sealed class Frame
        {
            public float heading, speedMps, speed01, throttle01, boost;
            public bool sublight, hasTarget, showShields, showHull, cruiseLocked, offTargetWarn, fuelLow, fuelEmpty;
            public string cruiseTarget;
            public float powerIon, powerSub, powerScan, powerShd;
            public float shield01, hull01, fuel01, fuel, fuelCap, spool01, signal;
            public string shieldText, hullText;
            public float arcLocalCy, arcScale;
            public SpaceTarget target;
        }
    }

    /// <summary>
    /// PLACEHOLDER values for flight-HUD elements that have no game system yet.
    /// Hull HP does not exist; ION / SUB / SCAN / SHD power allocation does not exist.
    /// Replace these with a real provider when those systems are added. The two columns are
    /// the ion-cruise display and the sublight-engaged display (still placeholders, not a real allocator).
    /// </summary>
    public static class FlightHudPlaceholders
    {
        public const float Hull01 = 0.96f;
        public const float PowerIon = 0.85f;
        public const float PowerSub = 0.15f;
        public const float PowerScan = 0.55f;
        public const float PowerShd = 0.70f;
        public const float PowerIonSublight = 0.20f;
        public const float PowerSubSublight = 1.00f;
        public const float PowerScanSublight = 0.40f;
        public const float PowerShdSublight = 0.60f;
    }
}
