using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>Reticle-adjacent pitch / bank / G meters and the UITK over-3G G-LOC overlay.</summary>
    public sealed partial class SpaceFlightHud
    {
        const float MeterW = 640f, MeterH = 480f;
        const float PitchHalfH = 112f, PitchInset = 150f, PitchCurveR = 520f;
        const float RollRadius = 112f;
        const float GBarW = 7f, GBarH = 200f, GBarX = 138f, GBarTop = 100f;
        // Shared with PaintArc / PlacePowerLabel so 1P and 3P stay on the same instrument geometry.
        const float ArchMidA = -90f;
        const float ArchSpan = 124f;
        const float ArchRadius = 390f;
        const float ArchPowerR = 362f;
        const float ArchPowerThick = 3f;
        const float ArchBankHalf = 22f;

        readonly SpaceFlightMeters _meters = new SpaceFlightMeters();
        VisualElement _meterVe, _glocVe;
        Label _pitchCap, _pitchRead, _bankCap, _bankRead, _gCap, _gRead, _gTag;
        Label _altLab, _altVal, _vsLab, _vsVal, _thrLabM, _thrVal, _dvLab, _dvVal;
        readonly Label[] _pitchTicks = new Label[7];
        readonly Label[] _rollTicks = new Label[3];
        Label _gMaxLab, _gThreshLab, _gZeroLab;
        bool _metersBuilt;
        Label[] _meterLabs;        // cached once: SetMeterDisplay used to allocate a new Label[18] on every call
        int _meterDisplay = -1;    // -1 unknown, 0 hidden, 1 shown (the hide path runs every non-flight frame)
        bool _meterHideApplied;    // UI writes of HideMeters already applied; cleared when the meters tick again
        float _glocShown;
        bool _gBlackout;
        float _gHighFor, _gBlinkT;
        float _meterSc = 1f;
        float _pitchPaintX, _pitchPaintY, _gPaintX, _gPaintY;

        void BuildMeters()
        {
            if (_metersBuilt || _root == null || _doc == null) return;

            _glocVe = E();
            _glocVe.style.position = Position.Absolute;
            _glocVe.style.left = 0; _glocVe.style.top = 0; _glocVe.style.right = 0; _glocVe.style.bottom = 0;
            _glocVe.style.display = DisplayStyle.None;
            _glocVe.generateVisualContent += PaintGloc;
            // Sit behind the flight instruments so the centre reticle stays readable.
            var docRoot = _doc.rootVisualElement;
            docRoot.Insert(0, _glocVe);

            _meterVe = E();
            _meterVe.style.position = Position.Absolute;
            _meterVe.generateVisualContent += PaintMeters;
            // Behind the MARK reticle (already on _root) but above the bottom arc.
            int idx = _root.IndexOf(_reticleVe);
            if (idx >= 0) _root.Insert(idx, _meterVe);
            else _root.Add(_meterVe);

            _pitchCap = CapLab(); _pitchCap.text = "PITCH";
            _pitchRead = L(14f, XenoarchPalette.Highlight, true, TextAnchor.MiddleRight);
            _bankCap = CapLab(); _bankCap.text = "BANK";
            _bankRead = L(11f, XenoarchPalette.Primary, true, TextAnchor.MiddleLeft);
            _gCap = CapLab(); _gCap.text = "G";
            _gRead = L(16f, XenoarchPalette.Highlight, true, TextAnchor.MiddleCenter);
            _gTag = CapLab(); _gTag.text = "HIGH-G";
            _gTag.style.color = XenoarchPalette.WarnText;
            _gMaxLab = TickLab(); _gMaxLab.text = "6G";
            _gThreshLab = TickLab(); _gThreshLab.text = "3.0"; _gThreshLab.style.color = XenoarchPalette.Primary;
            _gZeroLab = TickLab(); _gZeroLab.text = "0G";
            _altLab = CapLab(); _altLab.text = "ALT";
            _altVal = TickLab();
            _vsLab = CapLab(); _vsLab.text = "V/S";
            _vsVal = TickLab();
            _thrLabM = CapLab(); _thrLabM.text = "THR";
            _thrVal = TickLab();
            _dvLab = CapLab(); _dvLab.text = "\u0394V";
            _dvVal = TickLab();

            foreach (var lab in new[] { _pitchCap, _pitchRead, _bankCap, _bankRead, _gCap, _gRead, _gTag,
                         _gMaxLab, _gThreshLab, _gZeroLab, _altLab, _altVal, _vsLab, _vsVal, _thrLabM, _thrVal, _dvLab, _dvVal })
            {
                lab.style.position = Position.Absolute;
                _root.Add(lab);
            }

            for (int i = 0; i < _pitchTicks.Length; i++)
            {
                int p = 30 - i * 10;
                var l = TickLab();
                l.text = p == 0 ? "0" : (p > 0 ? $"+{p}" : $"{p}");
                l.style.position = Position.Absolute;
                l.style.unityTextAlign = TextAnchor.MiddleRight;
                if (p == 0) l.style.color = XenoarchPalette.Primary;
                _pitchTicks[i] = l;
                _root.Add(l);
            }
            int[] banks = { -45, 0, 45 };
            for (int i = 0; i < _rollTicks.Length; i++)
            {
                var l = TickLab();
                l.text = banks[i] == 0 ? "0" : $"{banks[i]:+#;-#}\u00b0";
                l.style.position = Position.Absolute;
                l.style.unityTextAlign = TextAnchor.MiddleCenter;
                if (banks[i] == 0) l.style.color = XenoarchPalette.Primary;
                _rollTicks[i] = l;
                _root.Add(l);
            }

            _metersBuilt = true;
            _meterDisplay = -1;
            _meterHideApplied = false;
        }

        Label CapLab() => L(10f, XenoarchPalette.Secondary, true, TextAnchor.MiddleLeft);
        Label TickLab() => L(10f, XenoarchPalette.Text, true, TextAnchor.MiddleLeft);

        void HideMeters()
        {
            _meters.Reset();
            _glocShown = 0f;
            _gBlackout = false; _gHighFor = 0f;
            if (_meterHideApplied) return;   // already hidden: no per-frame allocations / style writes while on foot or landed
            _meterHideApplied = true;
            if (_root != null) _root.style.translate = new Translate(0, 0);
            SetMeterDisplay(false);
            if (_glocVe != null) _glocVe.style.display = DisplayStyle.None;
            HideAgl();
        }

        void SetMeterDisplay(bool on)
        {
            if (!_metersBuilt) return;
            if (!on && _meterDisplay == 0) return;   // already hidden
            _meterDisplay = on ? 1 : 0;
            var d = on ? DisplayStyle.Flex : DisplayStyle.None;
            _meterVe.style.display = d;
            _meterLabs ??= new[] { _pitchCap, _pitchRead, _bankCap, _bankRead, _gCap, _gRead, _gTag,
                         _gMaxLab, _gThreshLab, _gZeroLab, _altLab, _altVal, _vsLab, _vsVal, _thrLabM, _thrVal, _dvLab, _dvVal };
            foreach (var lab in _meterLabs)
                lab.style.display = d;
            foreach (var l in _pitchTicks) l.style.display = d;
            foreach (var l in _rollTicks) l.style.display = d;
        }

        void TickMeters(SpaceFlightDirector d, SpaceFlightSettings s)
        {
            if (!_metersBuilt) return;
            _meterHideApplied = false;
            _meters.Tick(d, s, Time.deltaTime);
            _meterVe.MarkDirtyRepaint();
            ApplyGloc(s);
        }

        void ApplyGloc(SpaceFlightSettings s)
        {
            var h = s != null ? s.hud : null;
            float startG = h != null && h.gVignetteStartG > 0.1f ? h.gVignetteStartG : 3f;
            float fullG = h != null && h.gVignetteFullG > startG ? h.gVignetteFullG : 6f;
            float blackG = h != null && h.gBlackoutG > 0.1f ? h.gBlackoutG : 6f;
            float hold = h != null && h.gBlackoutHoldSeconds > 0.05f ? h.gBlackoutHoldSeconds : 2f;
            float clearG = h != null && h.gBlackoutClearG > 0.1f ? h.gBlackoutClearG : 3f;
            float g = _meters.GForce;
            float dt = Time.unscaledDeltaTime;
            if (g >= blackG) _gHighFor += dt; else _gHighFor = 0f;
            if (_gHighFor >= hold) _gBlackout = true;
            if (g < clearG) _gBlackout = false;
            if (_gBlackout) _gBlinkT += dt; else _gBlinkT = 0f;

            float target = Mathf.Clamp01((g - startG) / Mathf.Max(0.1f, fullG - startG));
            if (_gBlackout) target = Mathf.Max(target, 0.85f);
            float k = target > _glocShown ? 8f : 5f;
            _glocShown = Mathf.MoveTowards(_glocShown, target, dt * k);
            if (_glocShown < 0.01f && !_gBlackout)
            {
                _glocShown = 0f;
                _glocVe.style.display = DisplayStyle.None;
                _root.style.translate = new Translate(0, 0);
                return;
            }
            _glocVe.style.display = DisplayStyle.Flex;
            _glocVe.style.opacity = Mathf.Clamp01(h != null ? h.opacity : 1f);
            _glocVe.MarkDirtyRepaint();

            float amp = Mathf.Lerp(0.6f, 2f, _glocShown);
            float t = Time.unscaledTime * 26f;
            float ox = (Mathf.PerlinNoise(t, 0.31f) * 2f - 1f) * amp;
            float oy = (Mathf.PerlinNoise(0.73f, t) * 2f - 1f) * amp;
            _root.style.translate = new Translate(ox, oy);
        }

        void LayoutMeters(float W, float H, float sx, float sy, float scale, float rx, float ry, bool hide, float arcCy, float arcS)
        {
            if (!_metersBuilt) return;
            bool third = SpaceShipPilot.ThirdPerson;
            bool want = SpaceFlightSettings.Active != null && SpaceFlightSettings.Active.hud.showReticleMeters;
            // 1P: hide with the reticle. 3P: keep the docked clusters visible even if MARK is off-screen.
            bool show = want && (!hide || third);
            SetMeterDisplay(show);
            if (!show) return;

            float sc = scale;
            _meterSc = sc;

            // MARK stays under the live reticle in both views (Layout already hid it when off-screen).
            if (!hide)
            {
                _markLab.style.unityTextAlign = TextAnchor.MiddleCenter;
                _markLab.style.left = rx - 40f * sc;
                _markLab.style.top = ry + 96f * sc;
                _markLab.style.width = 80f * sc;
                _markLab.style.height = 14f * sc;
                _markLab.style.fontSize = 11f * sc;
            }

            if (third)
            {
                // Pitch / bank / G are painted on the speed arch itself; hide the reticle-cluster strokes.
                _meterVe.style.display = DisplayStyle.None;
                LayoutArchMeterLabels(W, H, sx, sy, arcCy, arcS);
                return;
            }

            // Restore 1P bank tick captions if we just left the 3P ±20° crown.
            int[] banks1p = { -45, 0, 45 };
            for (int i = 0; i < _rollTicks.Length; i++)
                _rollTicks[i].text = banks1p[i] == 0 ? "0" : $"{banks1p[i]:+#;-#}\u00b0";

            float pitchCx = rx, pitchCy = ry, gCx = rx, gCy = ry;

            // _meterVe covers both paint origins with enough margin for the scaled graphics.
            float mPadX = 280f * sc, mPadY = 200f * sc;
            float veL = Mathf.Min(pitchCx, gCx) - mPadX;
            float veT = Mathf.Min(pitchCy, gCy) - mPadY;
            float veR = Mathf.Max(pitchCx, gCx) + mPadX;
            float veB = Mathf.Max(pitchCy, gCy) + mPadY;
            _meterVe.style.left = veL;
            _meterVe.style.top = veT;
            _meterVe.style.width = Mathf.Max(8f, veR - veL);
            _meterVe.style.height = Mathf.Max(8f, veB - veT);
            _meterVe.style.scale = new Scale(Vector2.one);
            _meterVe.style.translate = new Translate(0, 0);
            _pitchPaintX = pitchCx - veL;
            _pitchPaintY = pitchCy - veT;
            _gPaintX = gCx - veL;
            _gPaintY = gCy - veT;

            // Pitch ticks / caption / readout around the pitch origin.
            float pitch = _meters.PitchDeg;
            for (int i = 0; i < _pitchTicks.Length; i++)
            {
                int pt = 30 - i * 10;
                PitchPos(pitchCx, pitchCy, sc, pt, out float lx, out float ly, outward: true);
                var lab = _pitchTicks[i];
                bool hideTick = Mathf.Abs(pt - pitch) < 7f;
                lab.style.display = hideTick ? DisplayStyle.None : DisplayStyle.Flex;
                float tw = 36f * sc;
                lab.style.left = lx - tw - 2f * sc;
                lab.style.top = ly - 7f * sc;
                lab.style.width = tw;
                lab.style.height = 14f * sc;
                lab.style.fontSize = 10f * sc;
            }
            PitchPos(pitchCx, pitchCy, sc, 30f, out float topx, out float topy, outward: true);
            _pitchCap.style.left = topx - 24f * sc;
            _pitchCap.style.top = topy - 28f * sc;
            _pitchCap.style.width = 48f * sc;
            _pitchCap.style.height = 14f * sc;
            _pitchCap.style.fontSize = 10f * sc;
            // Hide the caption when the live pitch readout is already sitting on the +30 tick.
            _pitchCap.style.display = Mathf.Abs(pitch - 30f) < 7f ? DisplayStyle.None : DisplayStyle.Flex;

            float pitchClamped = Mathf.Clamp(pitch, -30f, 30f);
            PitchPos(pitchCx, pitchCy, sc, pitchClamped, out float px, out float py, outward: true);
            _pitchRead.text = $"{pitch:+0;-0}\u00b0";
            _pitchRead.style.color = XenoarchPalette.Highlight;
            _pitchRead.style.left = px - 64f * sc;
            _pitchRead.style.top = py - 10f * sc;
            _pitchRead.style.width = 52f * sc;
            _pitchRead.style.height = 18f * sc;
            _pitchRead.style.fontSize = 14f * sc;

            // Bank ticks / caption / readout around the roll arc (above the pitch tape in 3P).
            int[] banks = { -45, 0, 45 };
            for (int i = 0; i < _rollTicks.Length; i++)
            {
                RollPos(pitchCx, pitchCy, sc, banks[i], RollRadius + 14f, out float bx, out float by);
                var lab = _rollTicks[i];
                lab.style.left = bx - 18f * sc;
                lab.style.top = by - 8f * sc;
                lab.style.width = 36f * sc;
                lab.style.height = 14f * sc;
                lab.style.fontSize = 10f * sc;
            }
            RollPos(pitchCx, pitchCy, sc, 0f, RollRadius + 28f, out float bcx, out float bcy);
            _bankCap.style.left = bcx - 40f * sc;
            _bankCap.style.top = bcy - 8f * sc;
            _bankCap.style.width = 40f * sc;
            _bankCap.style.height = 14f * sc;
            _bankCap.style.fontSize = 10f * sc;
            _bankRead.text = $"{_meters.BankDeg:+0;-0}\u00b0";
            _bankRead.style.left = bcx + 4f * sc;
            _bankRead.style.top = bcy - 8f * sc;
            _bankRead.style.width = 40f * sc;
            _bankRead.style.height = 14f * sc;
            _bankRead.style.fontSize = 11f * sc;

            // G bar labels and the compact technical column around the G origin.
            float barX = gCx + GBarX * sc;
            float barTop = gCy - GBarTop * sc;
            float barH = GBarH * sc;
            float barW = GBarW * sc;
            float thresh = SpaceFlightSettings.Active != null ? SpaceFlightSettings.Active.hud.highGThreshold : 3f;
            float maxG = SpaceFlightSettings.Active != null ? SpaceFlightSettings.Active.hud.maxGDisplay : 6f;
            _gMaxLab.text = $"{maxG:0}G";
            _gThreshLab.text = thresh.ToString("0.0");
            _gCap.style.left = barX + barW * 0.5f - 8f * sc;
            _gCap.style.top = barTop - 22f * sc;
            _gCap.style.width = 20f * sc;
            _gCap.style.height = 14f * sc;
            _gCap.style.fontSize = 10f * sc;
            _gCap.style.unityTextAlign = TextAnchor.MiddleCenter;

            _gMaxLab.style.left = barX - 28f * sc;
            _gMaxLab.style.top = barTop - 6f * sc;
            _gMaxLab.style.width = 24f * sc;
            _gMaxLab.style.height = 14f * sc;
            _gMaxLab.style.fontSize = 10f * sc;
            _gMaxLab.style.unityTextAlign = TextAnchor.MiddleRight;

            float yTh = barTop + barH * (1f - Mathf.Clamp01(thresh / Mathf.Max(0.01f, maxG)));
            _gThreshLab.style.left = barX - 32f * sc;
            _gThreshLab.style.top = yTh - 7f * sc;
            _gThreshLab.style.width = 28f * sc;
            _gThreshLab.style.height = 14f * sc;
            _gThreshLab.style.fontSize = 10f * sc;
            _gThreshLab.style.unityTextAlign = TextAnchor.MiddleRight;

            _gZeroLab.style.left = barX - 28f * sc;
            _gZeroLab.style.top = barTop + barH - 8f * sc;
            _gZeroLab.style.width = 24f * sc;
            _gZeroLab.style.height = 14f * sc;
            _gZeroLab.style.fontSize = 10f * sc;
            _gZeroLab.style.unityTextAlign = TextAnchor.MiddleRight;

            _gRead.text = _meters.GText;
            _gRead.style.color = _meters.HighG ? XenoarchPalette.WarnText : XenoarchPalette.Highlight;
            _gRead.style.left = barX + barW * 0.5f - 40f * sc;
            _gRead.style.top = barTop + barH + 10f * sc;
            _gRead.style.width = 80f * sc;
            _gRead.style.height = 20f * sc;
            _gRead.style.fontSize = 16f * sc;

            _gTag.style.display = _meters.HighG ? DisplayStyle.Flex : DisplayStyle.None;
            _gTag.style.left = barX + barW * 0.5f + 28f * sc;
            _gTag.style.top = barTop + barH + 14f * sc;
            _gTag.style.width = 56f * sc;
            _gTag.style.height = 14f * sc;
            _gTag.style.fontSize = 10f * sc;
            _gTag.style.unityTextAlign = TextAnchor.MiddleLeft;

            float colX = barX + barW + 16f * sc;
            float colY = barTop + 4f * sc;
            PlacePair(_altLab, _altVal, "ALT", _meters.AltText, colX, colY, sc);
            PlacePair(_vsLab, _vsVal, _meters.VsLabel, _meters.VsText, colX, colY + 22f * sc, sc);
            PlacePair(_thrLabM, _thrVal, "THR", _meters.ThrText, colX, colY + 48f * sc, sc);
            PlacePair(_dvLab, _dvVal, "\u0394V", _meters.DvText, colX, colY + 74f * sc, sc);
        }

        void PlacePair(Label lab, Label val, string name, string value, float x, float y, float sc)
        {
            // Name column is wide enough for "DRIFT" so it no longer runs into the value.
            const float nameW = 44f;
            lab.text = name;
            lab.style.left = x;
            lab.style.top = y;
            lab.style.width = nameW * sc;
            lab.style.height = 14f * sc;
            lab.style.fontSize = 10f * sc;
            lab.style.unityTextAlign = TextAnchor.MiddleLeft;
            val.text = value;
            val.style.color = XenoarchPalette.Text;
            val.style.left = x + (nameW + 4f) * sc;
            val.style.top = y - 1f * sc;
            val.style.width = 72f * sc;
            val.style.height = 14f * sc;
            val.style.fontSize = 10f * sc;
            val.style.unityTextAlign = TextAnchor.MiddleLeft;
        }

        static void PitchPos(float cx, float cy, float sc, float pitch, out float x, out float y, bool outward)
        {
            float dy = -pitch / 30f * PitchHalfH * sc;
            float r = PitchCurveR * sc;
            float arcCx = cx + (PitchCurveR - PitchInset) * sc;
            float inside = r * r - dy * dy;
            float dx = Mathf.Sqrt(Mathf.Max(0f, inside));
            x = arcCx - dx;
            y = cy + dy;
            if (outward)
            {
                float vx = x - arcCx, vy = y - cy;
                float mag = Mathf.Sqrt(vx * vx + vy * vy);
                if (mag > 1e-4f) { x += vx / mag * 12f * sc; y += vy / mag * 12f * sc; }
            }
        }

        static void RollPos(float cx, float cy, float sc, float bank, float radius, out float x, out float y)
        {
            // Painter2D / UITK: 0 = east, -90 = up, clockwise positive in this HUD (PaintArc).
            // Bank sign: +bank (right wing down) runs clockwise from up.
            float a = (-90f + bank) * Mathf.Deg2Rad;
            float r = radius * sc;
            x = cx + Mathf.Cos(a) * r;
            y = cy + Mathf.Sin(a) * r;
        }


        static float ArchA0() => ArchMidA - ArchSpan * 0.5f;
        static float ArchA1() => ArchMidA + ArchSpan * 0.5f;
        static float ArchPitchA1() => ArchMidA - (ArchBankHalf + 6f);
        static float ArchGA1() => ArchMidA + (ArchBankHalf + 6f);

        static float ArchPitchAngle(float pitch)
        {
            float t = Mathf.InverseLerp(-30f, 30f, Mathf.Clamp(pitch, -30f, 30f));
            return Mathf.Lerp(ArchA0(), ArchPitchA1(), t);
        }

        static float ArchGAngle(float g, float maxG)
        {
            float t = Mathf.Clamp01(g / Mathf.Max(0.5f, maxG));
            return Mathf.Lerp(ArchA1(), ArchGA1(), t);
        }

        static Vector2 ArchPt(float cx, float cy, float r, float deg)
        {
            float a = deg * Mathf.Deg2Rad;
            return new Vector2(cx + Mathf.Cos(a) * r, cy + Mathf.Sin(a) * r);
        }

        void LayoutArchMeterLabels(float W, float H, float sx, float sy, float arcCy, float arcS)
        {
            float sc = Mathf.Max(0.1f, arcS);
            float cx = W * 0.5f, cy = arcCy;
            float rO = ArchRadius * sc;
            float pitch = _meters.PitchDeg;

            for (int i = 0; i < _pitchTicks.Length; i++)
            {
                int pt = 30 - i * 10;
                var pos = ArchPt(cx, cy, rO + 18f * sc, ArchPitchAngle(pt));
                var lab = _pitchTicks[i];
                bool hideTick = Mathf.Abs(pt - pitch) < 7f;
                lab.style.display = hideTick ? DisplayStyle.None : DisplayStyle.Flex;
                float tw = 36f * sc, th = 14f * sc;
                lab.style.left = pos.x - tw - 2f * sc;
                lab.style.top = pos.y - th * 0.5f;
                lab.style.width = tw;
                lab.style.height = th;
                lab.style.fontSize = 10f * sc;
                lab.style.unityTextAlign = TextAnchor.MiddleRight;
            }

            var pitchCapPos = ArchPt(cx, cy, rO + 32f * sc, ArchPitchAngle(30f));
            _pitchCap.style.left = pitchCapPos.x - 24f * sc;
            _pitchCap.style.top = pitchCapPos.y - 18f * sc;
            _pitchCap.style.width = 48f * sc;
            _pitchCap.style.height = 14f * sc;
            _pitchCap.style.fontSize = 10f * sc;
            _pitchCap.style.unityTextAlign = TextAnchor.MiddleCenter;
            _pitchCap.style.display = Mathf.Abs(pitch - 30f) < 7f ? DisplayStyle.None : DisplayStyle.Flex;

            var pitchReadPos = ArchPt(cx, cy, rO + 22f * sc, ArchPitchAngle(Mathf.Clamp(pitch, -30f, 30f)));
            _pitchRead.text = $"{pitch:+0;-0}\u00b0";
            _pitchRead.style.color = XenoarchPalette.Highlight;
            _pitchRead.style.left = pitchReadPos.x - 56f * sc;
            _pitchRead.style.top = pitchReadPos.y - 10f * sc;
            _pitchRead.style.width = 52f * sc;
            _pitchRead.style.height = 18f * sc;
            _pitchRead.style.fontSize = 14f * sc;
            _pitchRead.style.unityTextAlign = TextAnchor.MiddleRight;

            int[] banks = { -20, 0, 20 };
            float bankR = rO + 16f * sc;
            for (int i = 0; i < _rollTicks.Length; i++)
            {
                var lab = _rollTicks[i];
                lab.text = banks[i] == 0 ? "0" : $"{banks[i]:+#;-#}\u00b0";
                var pos = ArchPt(cx, cy, bankR + 12f * sc, ArchMidA + banks[i]);
                lab.style.left = pos.x - 18f * sc;
                lab.style.top = pos.y - 8f * sc;
                lab.style.width = 36f * sc;
                lab.style.height = 14f * sc;
                lab.style.fontSize = 10f * sc;
                lab.style.unityTextAlign = TextAnchor.MiddleCenter;
                lab.style.display = DisplayStyle.Flex;
            }

            var peak = ArchPt(cx, cy, rO + 36f * sc, ArchMidA);
            _bankCap.style.left = peak.x - 48f * sc;
            _bankCap.style.top = peak.y - 16f * sc;
            _bankCap.style.width = 44f * sc;
            _bankCap.style.height = 14f * sc;
            _bankCap.style.fontSize = 10f * sc;
            _bankCap.style.unityTextAlign = TextAnchor.MiddleRight;
            _bankCap.style.display = DisplayStyle.Flex;
            _bankRead.text = $"{_meters.BankDeg:+0;-0}\u00b0";
            _bankRead.style.left = peak.x + 2f * sc;
            _bankRead.style.top = peak.y - 16f * sc;
            _bankRead.style.width = 44f * sc;
            _bankRead.style.height = 14f * sc;
            _bankRead.style.fontSize = 11f * sc;
            _bankRead.style.unityTextAlign = TextAnchor.MiddleLeft;

            var s = SpaceFlightSettings.Active;
            float thresh = s != null ? s.hud.highGThreshold : 3f;
            float maxG = s != null ? s.hud.maxGDisplay : 6f;
            _gMaxLab.text = $"{maxG:0}G";
            _gThreshLab.text = thresh.ToString("0.0");

            void PlaceGTick(Label lab, float g, float w, TextAnchor align)
            {
                var pos = ArchPt(cx, cy, rO + 18f * sc, ArchGAngle(g, maxG));
                lab.style.left = pos.x + 4f * sc;
                lab.style.top = pos.y - 7f * sc;
                lab.style.width = w * sc;
                lab.style.height = 14f * sc;
                lab.style.fontSize = 10f * sc;
                lab.style.unityTextAlign = align;
                lab.style.display = DisplayStyle.Flex;
            }
            PlaceGTick(_gMaxLab, maxG, 24f, TextAnchor.MiddleLeft);
            PlaceGTick(_gThreshLab, thresh, 28f, TextAnchor.MiddleLeft);
            PlaceGTick(_gZeroLab, 0f, 24f, TextAnchor.MiddleLeft);

            var gCapPos = ArchPt(cx, cy, rO + 34f * sc, ArchGAngle(maxG, maxG));
            _gCap.style.left = gCapPos.x + 4f * sc;
            _gCap.style.top = gCapPos.y - 20f * sc;
            _gCap.style.width = 20f * sc;
            _gCap.style.height = 14f * sc;
            _gCap.style.fontSize = 10f * sc;
            _gCap.style.unityTextAlign = TextAnchor.MiddleLeft;
            _gCap.style.display = DisplayStyle.Flex;

            var gReadPos = ArchPt(cx, cy, rO + 28f * sc, ArchGAngle(Mathf.Clamp(_meters.GForce, 0f, maxG), maxG));
            _gRead.text = _meters.GText;
            _gRead.style.color = _meters.HighG ? XenoarchPalette.WarnText : XenoarchPalette.Highlight;
            _gRead.style.left = gReadPos.x + 8f * sc;
            _gRead.style.top = gReadPos.y - 10f * sc;
            _gRead.style.width = 80f * sc;
            _gRead.style.height = 20f * sc;
            _gRead.style.fontSize = 16f * sc;
            _gRead.style.unityTextAlign = TextAnchor.MiddleLeft;

            _gTag.style.display = _meters.HighG ? DisplayStyle.Flex : DisplayStyle.None;
            _gTag.style.left = gReadPos.x + 8f * sc;
            _gTag.style.top = gReadPos.y + 10f * sc;
            _gTag.style.width = 56f * sc;
            _gTag.style.height = 14f * sc;
            _gTag.style.fontSize = 10f * sc;
            _gTag.style.unityTextAlign = TextAnchor.MiddleLeft;

            // ALT / V/S / THR / ΔV stack in the upper-right inside the arch, clear of ticks and speed numerals.
            var col = ArchPt(cx, cy, rO - 52f * sc, -74f);
            float colX = col.x - 16f * sc;
            float colY = col.y;
            PlacePair(_altLab, _altVal, "ALT", _meters.AltText, colX, colY, sc);
            PlacePair(_vsLab, _vsVal, _meters.VsLabel, _meters.VsText, colX, colY + 22f * sc, sc);
            PlacePair(_thrLabM, _thrVal, "THR", _meters.ThrText, colX, colY + 44f * sc, sc);
            PlacePair(_dvLab, _dvVal, "\u0394V", _meters.DvText, colX, colY + 66f * sc, sc);
        }

        void PaintArchMeters(Painter2D p, float cx, float cy, float sc, float rO)
        {
            var cyan = XenoarchPalette.Highlight;
            var amber = XenoarchPalette.Primary;
            var settings = SpaceFlightSettings.Active;
            float thresh = settings != null ? settings.hud.highGThreshold : 3f;
            float maxG = settings != null ? settings.hud.maxGDisplay : 6f;
            float lw = Mathf.Max(1f, 1f * sc);

            void Spoke(float ang, float r0, float r1, Color col, float width)
            {
                float a = ang * Mathf.Deg2Rad;
                float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                p.strokeColor = col; p.lineWidth = width; p.lineCap = LineCap.Butt;
                p.BeginPath();
                p.MoveTo(new Vector2(cx + r0 * ca, cy + r0 * sa));
                p.LineTo(new Vector2(cx + r1 * ca, cy + r1 * sa));
                p.Stroke();
            }

            void Arc(float r, float width, Color col, float from, float to)
            {
                if (from > to) { float tmp = from; from = to; to = tmp; }
                if (to - from < 0.2f) return;
                p.strokeColor = col; p.lineWidth = width; p.lineCap = LineCap.Butt;
                p.BeginPath(); p.Arc(new Vector2(cx, cy), r, from, to); p.Stroke();
            }

            // Pitch scale hugging the left wing.
            float pA0 = ArchA0(), pA1 = ArchPitchA1();
            Arc(rO + 3f * sc, Mathf.Max(1f, 1.15f * sc), XenoarchPalette.A(cyan, 0.35f), pA0, pA1);
            for (int pdeg = 30; pdeg >= -30; pdeg -= 5)
            {
                bool major = pdeg % 10 == 0;
                bool horizon = pdeg == 0;
                float len = (horizon ? 16f : major ? 11f : 6f) * sc;
                Spoke(ArchPitchAngle(pdeg), rO + 3f * sc, rO + 3f * sc + len,
                    XenoarchPalette.A(horizon ? amber : cyan, horizon ? 0.9f : major ? 0.8f : 0.45f),
                    horizon ? Mathf.Max(1.25f, 1.5f * sc) : lw);
            }
            {
                float a = ArchPitchAngle(_meters.PitchDeg);
                var baseP = ArchPt(cx, cy, rO + 3f * sc, a);
                float rad = a * Mathf.Deg2Rad;
                float ox = Mathf.Cos(rad), oy = Mathf.Sin(rad);
                float tx = -oy, ty = ox;
                var tip = new Vector2(baseP.x + ox * 18f * sc, baseP.y + oy * 18f * sc);
                var a1 = new Vector2(baseP.x + tx * 5.5f * sc, baseP.y + ty * 5.5f * sc);
                var a2 = new Vector2(baseP.x - tx * 5.5f * sc, baseP.y - ty * 5.5f * sc);
                p.fillColor = XenoarchPalette.A(cyan, 0.92f);
                p.BeginPath(); p.MoveTo(tip); p.LineTo(a1); p.LineTo(a2); p.ClosePath(); p.Fill();
            }

            // Bank crown centred on the top of the speed arch.
            float b0 = ArchMidA - ArchBankHalf, b1 = ArchMidA + ArchBankHalf;
            float bR = rO + 8f * sc;
            Arc(bR, Mathf.Max(1f, 1.25f * sc), XenoarchPalette.A(cyan, 0.45f), b0, b1);
            for (int b = -20; b <= 20; b += 10)
            {
                bool major = b % 20 == 0;
                float len = (b == 0 ? 8f : major ? 5f : 3f) * sc;
                Spoke(ArchMidA + b, bR - 1f * sc, bR + len,
                    XenoarchPalette.A(b == 0 ? amber : cyan, b == 0 ? 0.95f : major ? 0.8f : 0.5f),
                    b == 0 ? Mathf.Max(1.25f, 1.5f * sc) : lw);
            }
            {
                float bank = Mathf.Clamp(_meters.BankDeg, -ArchBankHalf, ArchBankHalf);
                float a = ArchMidA + bank;
                var tip = ArchPt(cx, cy, bR + 10f * sc, a);
                var baseC = ArchPt(cx, cy, bR - 1f * sc, a);
                float rad = a * Mathf.Deg2Rad;
                float tx = -Mathf.Sin(rad), ty = Mathf.Cos(rad);
                var a1 = new Vector2(baseC.x + tx * 4.5f * sc, baseC.y + ty * 4.5f * sc);
                var a2 = new Vector2(baseC.x - tx * 4.5f * sc, baseC.y - ty * 4.5f * sc);
                p.fillColor = XenoarchPalette.A(amber, 0.95f);
                p.BeginPath(); p.MoveTo(tip); p.LineTo(a1); p.LineTo(a2); p.ClosePath(); p.Fill();
            }

            // G bar hugging the right wing, 0G at the tip up to maxG just below the bank crown.
            float gA0 = ArchA1(), gA1hi = ArchGA1();
            const int segs = 12;
            float gR = rO + 5f * sc;
            float gW = Mathf.Max(2f, 2.5f * sc);
            float gNow = Mathf.Clamp(_meters.GForce, 0f, maxG);
            float tFill = Mathf.Clamp01(gNow / Mathf.Max(0.5f, maxG));
            for (int i = 0; i < segs; i++)
            {
                float t0 = i / (float)segs;
                float t1 = (i + 0.82f) / segs;
                float s0 = Mathf.Lerp(gA0, gA1hi, t0);
                float s1 = Mathf.Lerp(gA0, gA1hi, t1);
                Arc(gR, gW, XenoarchPalette.A(cyan, 0.22f), s0, s1);
                if (tFill > t0)
                {
                    float tEnd = Mathf.Min(t1, tFill);
                    float e0 = Mathf.Lerp(gA0, gA1hi, t0);
                    float e1 = Mathf.Lerp(gA0, gA1hi, tEnd);
                    bool hot = Mathf.Lerp(0f, maxG, (t0 + tEnd) * 0.5f) >= thresh;
                    Arc(gR, gW, XenoarchPalette.A(hot ? amber : cyan, 0.92f), e0, e1);
                }
            }
            Spoke(ArchGAngle(thresh, maxG), gR - 6f * sc, gR + 8f * sc, XenoarchPalette.A(amber, 0.9f), Mathf.Max(1f, 1.25f * sc));
            Spoke(ArchGAngle(gNow, maxG), gR - 5f * sc, gR + 7f * sc, XenoarchPalette.A(cyan, 0.95f), lw);
        }

        void PaintMeters(MeshGenerationContext ctx)
        {
            if (SpaceShipPilot.ThirdPerson) return;
            var p = ctx.painter2D;
            var rc = ctx.visualElement.contentRect;
            float sc = _meterSc > 0.1f ? _meterSc : 1f;
            float px = _pitchPaintX, py = _pitchPaintY;
            float gx = _gPaintX, gy = _gPaintY;
            if (px <= 1f && py <= 1f) { px = rc.width * 0.5f; py = rc.height * 0.5f; }
            if (gx <= 1f && gy <= 1f) { gx = rc.width * 0.5f; gy = rc.height * 0.5f; }
            PaintPitchTape(p, px, py, sc, _meters.PitchDeg);
            PaintRollArc(p, px, py, sc, _meters.BankDeg);
            var s = SpaceFlightSettings.Active;
            float thresh = s != null ? s.hud.highGThreshold : 3f;
            float maxG = s != null ? s.hud.maxGDisplay : 6f;
            PaintGBar(p, gx, gy, sc, _meters.GForce, _meters.Throttle01, _meters.HighG, thresh, maxG);
        }

        void PaintPitchTape(Painter2D p, float cx, float cy, float sc, float pitch)
        {
            var cyan = XenoarchPalette.Highlight;
            var amber = XenoarchPalette.Primary;
            // Outer rail
            Vector2? prev = null;
            for (int i = 0; i <= 40; i++)
            {
                float deg = 30f - i * (60f / 40f);
                PitchLocal(cx, cy, sc, deg, 7f, out float x, out float y);
                var pt = new Vector2(x, y);
                if (prev.HasValue)
                {
                    p.strokeColor = XenoarchPalette.A(cyan, 0.35f);
                    p.lineWidth = 1.25f;
                    p.BeginPath(); p.MoveTo(prev.Value); p.LineTo(pt); p.Stroke();
                }
                prev = pt;
            }
            // Ticks
            for (int pdeg = 30; pdeg >= -30; pdeg -= 5)
            {
                bool major = pdeg % 10 == 0;
                bool horizon = pdeg == 0;
                PitchLocal(cx, cy, sc, pdeg, 0f, out float x, out float y);
                float vx = cx - x, vy = cy - y;
                float mag = Mathf.Sqrt(vx * vx + vy * vy);
                if (mag < 1e-4f) continue;
                vx /= mag; vy /= mag;
                float len = (horizon ? 22f : major ? 14f : 7f) * sc;
                p.strokeColor = XenoarchPalette.A(horizon ? amber : cyan, horizon ? 0.9f : major ? 0.8f : 0.45f);
                p.lineWidth = horizon ? 2f : major ? 1.5f : 1f;
                p.BeginPath();
                p.MoveTo(new Vector2(x, y));
                p.LineTo(new Vector2(x + vx * len, y + vy * len));
                p.Stroke();
            }
            // Current-value chevron
            float shown = Mathf.Clamp(pitch, -30f, 30f);
            PitchLocal(cx, cy, sc, shown, 0f, out float px, out float py);
            float cvx = cx - px, cvy = cy - py;
            float cm = Mathf.Sqrt(cvx * cvx + cvy * cvy);
            if (cm < 1e-4f) return;
            cvx /= cm; cvy /= cm;
            float pxp = -cvy, pyp = cvx;
            var tip = new Vector2(px + cvx * 20f * sc, py + cvy * 20f * sc);
            var a = new Vector2(px - cvx * 2f * sc + pxp * 6f * sc, py - cvy * 2f * sc + pyp * 6f * sc);
            var b = new Vector2(px - cvx * 2f * sc - pxp * 6f * sc, py - cvy * 2f * sc - pyp * 6f * sc);
            p.fillColor = XenoarchPalette.A(cyan, 0.92f);
            p.BeginPath(); p.MoveTo(tip); p.LineTo(a); p.LineTo(b); p.ClosePath(); p.Fill();
        }

        static void PitchLocal(float cx, float cy, float sc, float pitch, float outPx, out float x, out float y)
        {
            float dy = -pitch / 30f * PitchHalfH * sc;
            float r = PitchCurveR * sc;
            float arcCx = cx + (PitchCurveR - PitchInset) * sc;
            float dx = Mathf.Sqrt(Mathf.Max(0f, r * r - dy * dy));
            x = arcCx - dx;
            y = cy + dy;
            if (outPx > 0f)
            {
                float vx = x - arcCx, vy = y - cy;
                float mag = Mathf.Sqrt(vx * vx + vy * vy);
                if (mag > 1e-4f) { x += vx / mag * outPx * sc; y += vy / mag * outPx * sc; }
            }
        }

        void PaintRollArc(Painter2D p, float cx, float cy, float sc, float bank)
        {
            var cyan = XenoarchPalette.Highlight;
            var amber = XenoarchPalette.Primary;
            float r = RollRadius * sc;
            p.strokeColor = XenoarchPalette.A(cyan, 0.45f);
            p.lineWidth = 1.25f;
            p.BeginPath();
            p.Arc(new Vector2(cx, cy), r, -140f, -40f);
            p.Stroke();
            for (int b = -45; b <= 45; b += 15)
            {
                bool major = b % 45 == 0;
                float a = (-90f + b) * Mathf.Deg2Rad;
                float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                float inner = r - (major ? 0f : 4f * sc);
                float outer = r + (major ? 5f : 3f) * sc;
                p.strokeColor = XenoarchPalette.A(b == 0 ? amber : cyan, b == 0 ? 0.95f : major ? 0.8f : 0.5f);
                p.lineWidth = major ? 1.75f : 1.15f;
                p.BeginPath();
                p.MoveTo(new Vector2(cx + ca * inner, cy + sa * inner));
                p.LineTo(new Vector2(cx + ca * outer, cy + sa * outer));
                p.Stroke();
            }
            // Moving triangle, tip on the arc.
            float ba = (-90f + Mathf.Clamp(bank, -50f, 50f)) * Mathf.Deg2Rad;
            float bca = Mathf.Cos(ba), bsa = Mathf.Sin(ba);
            var tip = new Vector2(cx + bca * (r - 3f * sc), cy + bsa * (r - 3f * sc));
            float baseR = r - 13f * sc;
            var mid = new Vector2(cx + bca * baseR, cy + bsa * baseR);
            var tan = new Vector2(-bsa, bca);
            var pa = mid + tan * (5.5f * sc);
            var pb = mid - tan * (5.5f * sc);
            p.fillColor = XenoarchPalette.A(amber, 0.95f);
            p.BeginPath(); p.MoveTo(tip); p.LineTo(pa); p.LineTo(pb); p.ClosePath(); p.Fill();
        }

        void PaintGBar(Painter2D p, float cx, float cy, float sc, float g, float thr, bool highG, float thresh, float maxG)
        {
            var cyan = XenoarchPalette.Highlight;
            var amber = XenoarchPalette.Primary;
            var crimson = XenoarchPalette.Warn;
            float barX = cx + GBarX * sc;
            float barTop = cy - GBarTop * sc;
            float barH = GBarH * sc;
            float barW = GBarW * sc;
            float barBot = barTop + barH;
            maxG = Mathf.Max(0.5f, maxG);
            thresh = Mathf.Clamp(thresh, 0.1f, maxG);

            float Y(float gv) => barBot - Mathf.Clamp01(gv / maxG) * barH;

            const int segs = 12;
            float gap = 2f * sc;
            for (int i = 0; i < segs; i++)
            {
                float g0 = i * (maxG / segs);
                float g1 = (i + 1) * (maxG / segs);
                float yb = Y(g0);
                float yt = Y(g1);
                if (i > 0) yb -= gap * 0.5f;
                if (i < segs - 1) yt += gap * 0.5f;
                bool over = g0 >= thresh - 1e-4f;
                p.strokeColor = XenoarchPalette.A(over && highG ? crimson : cyan, over ? 0.35f : 0.22f);
                p.lineWidth = 1f;
                p.BeginPath();
                p.MoveTo(new Vector2(barX, yt));
                p.LineTo(new Vector2(barX + barW, yt));
                p.LineTo(new Vector2(barX + barW, yb));
                p.LineTo(new Vector2(barX, yb));
                p.ClosePath();
                p.Stroke();
                if (g > g0)
                {
                    float frac = Mathf.Clamp01((g - g0) / (maxG / segs));
                    float fyT = yb + (yt - yb) * frac;
                    Color fill;
                    if (over)
                    {
                        float t = Mathf.InverseLerp(thresh, maxG, g0);
                        fill = Color.Lerp(new Color(0.96f, 0.62f, 0.04f), crimson, t);
                    }
                    else fill = cyan;
                    p.fillColor = XenoarchPalette.A(fill, 0.9f);
                    p.BeginPath();
                    p.MoveTo(new Vector2(barX + 1f * sc, fyT));
                    p.LineTo(new Vector2(barX + barW - 1f * sc, fyT));
                    p.LineTo(new Vector2(barX + barW - 1f * sc, yb));
                    p.LineTo(new Vector2(barX + 1f * sc, yb));
                    p.ClosePath();
                    p.Fill();
                }
            }

            // 3.0G threshold tick (left of the bar)
            float yTh = Y(thresh);
            p.strokeColor = XenoarchPalette.A(amber, 0.95f);
            p.lineWidth = 1.5f;
            p.BeginPath();
            p.MoveTo(new Vector2(barX - 10f * sc, yTh));
            p.LineTo(new Vector2(barX - 2f * sc, yTh));
            p.Stroke();

            // Current G hairline
            float yG = Y(Mathf.Min(g, maxG));
            p.strokeColor = XenoarchPalette.A(XenoarchPalette.Text, 0.9f);
            p.lineWidth = 1.25f;
            p.BeginPath();
            p.MoveTo(new Vector2(barX - 3f * sc, yG));
            p.LineTo(new Vector2(barX + barW + 3f * sc, yG));
            p.Stroke();

            if (highG && g > thresh)
            {
                // Soft pulse on the over-threshold portion
                float pulse = 0.45f + 0.25f * Mathf.Sin(Time.unscaledTime * 8f);
                p.fillColor = XenoarchPalette.A(crimson, 0.18f * pulse);
                p.BeginPath();
                p.MoveTo(new Vector2(barX - 5f * sc, Y(Mathf.Min(g, maxG)) - 4f * sc));
                p.LineTo(new Vector2(barX + barW + 5f * sc, Y(Mathf.Min(g, maxG)) - 4f * sc));
                p.LineTo(new Vector2(barX + barW + 5f * sc, yTh + 4f * sc));
                p.LineTo(new Vector2(barX - 5f * sc, yTh + 4f * sc));
                p.ClosePath();
                p.Fill();
            }

            // THR micro-bar sits under the THR value so it no longer covers "34%".
            float colX = barX + barW + 16f * sc;
            float colY = barTop + 4f * sc;
            float bx = colX + 48f * sc;
            float by = colY + 62f * sc;
            float mw = 36f * sc, mh = 4f * sc;
            p.strokeColor = XenoarchPalette.A(cyan, 0.4f);
            p.lineWidth = 1f;
            p.BeginPath();
            p.MoveTo(new Vector2(bx, by));
            p.LineTo(new Vector2(bx + mw, by));
            p.LineTo(new Vector2(bx + mw, by + mh));
            p.LineTo(new Vector2(bx, by + mh));
            p.ClosePath();
            p.Stroke();
            float fillW = Mathf.Max(1f * sc, (mw - 2f * sc) * Mathf.Clamp01(thr));
            p.fillColor = XenoarchPalette.A(highG ? amber : cyan, 0.9f);
            p.BeginPath();
            p.MoveTo(new Vector2(bx + 1f * sc, by + 1f * sc));
            p.LineTo(new Vector2(bx + 1f * sc + fillW, by + 1f * sc));
            p.LineTo(new Vector2(bx + 1f * sc + fillW, by + mh - 1f * sc));
            p.LineTo(new Vector2(bx + 1f * sc, by + mh - 1f * sc));
            p.ClosePath();
            p.Fill();
        }

        void PaintGloc(MeshGenerationContext ctx)
        {
            float s = _glocShown;
            if (s < 0.01f && !_gBlackout) return;
            var hud = SpaceFlightSettings.Active != null ? SpaceFlightSettings.Active.hud : null;
            float tunnelMax = hud != null && hud.gTunnelMax > 0.01f ? hud.gTunnelMax : 0.7f;
            float fadeMax = hud != null && hud.gBlackoutFade > 0.01f ? hud.gBlackoutFade : 0.38f;
            float blinkSec = hud != null && hud.gBlinkSeconds > 0.2f ? hud.gBlinkSeconds : 1.55f;
            var p = ctx.painter2D;
            var rc = ctx.visualElement.contentRect;
            float W = rc.width, H = rc.height;
            if (W < 8f || H < 8f) return;
            float cx = W * 0.5f, cy = H * 0.5f;
            // Tunnel vision: the clear aperture shrinks as G rises. Rings stay outside the reticle.
            float inner = Mathf.Lerp(0.52f, Mathf.Lerp(0.52f, 0.22f, tunnelMax), s);
            const int rings = 22;
            for (int i = 0; i < rings; i++)
            {
                float t = (i + 0.5f) / rings;
                float u = Mathf.Lerp(inner, 1.22f, t);
                float rx = cx * u, ry = cy * u;
                float edge = t * t;
                var dark = Color.Lerp(new Color(0.015f, 0.02f, 0.03f), new Color(0.08f, 0.02f, 0.03f), Mathf.Clamp01((t - 0.55f) / 0.45f));
                float band = Mathf.Max(10f, 0.09f * Mathf.Min(W, H));
                p.strokeColor = new Color(dark.r, dark.g, dark.b, s * 0.62f * edge);
                p.lineWidth = band;
                p.BeginPath();
                Ellipse(p, cx, cy, rx, ry, true);
                p.Stroke();
            }
            // Soft outer vignette (stacked bands stand in for an edge blur).
            for (int i = 0; i < 6; i++)
            {
                float t = 0.72f + i * 0.07f;
                p.strokeColor = new Color(0f, 0f, 0f, s * (0.18f + 0.08f * i));
                p.lineWidth = Mathf.Max(18f, 0.12f * Mathf.Min(W, H));
                p.BeginPath(); Ellipse(p, cx, cy, cx * t, cy * t, true); p.Stroke();
            }
            if (_gBlackout)
            {
                // Partial fade toward black, plus eyelid blink (top / bottom lids) until G drops below 3.
                p.fillColor = new Color(0f, 0f, 0f, fadeMax);
                p.BeginPath(); p.MoveTo(new Vector2(0, 0)); p.LineTo(new Vector2(W, 0)); p.LineTo(new Vector2(W, H)); p.LineTo(new Vector2(0, H)); p.ClosePath(); p.Fill();
                float cycle = Mathf.Max(0.3f, blinkSec);
                float u = _gBlinkT % cycle;
                float closeT = 0.07f, holdT = 0.11f, openT = 0.20f;
                float blink = 0f;
                if (u < closeT) blink = u / closeT;
                else if (u < closeT + holdT) blink = 1f;
                else if (u < closeT + holdT + openT) blink = 1f - (u - closeT - holdT) / openT;
                float lid = Mathf.Clamp01(0.22f + 0.72f * blink);
                float lidH = lid * H * 0.48f;
                p.fillColor = new Color(0.01f, 0.01f, 0.015f, 0.97f);
                p.BeginPath(); p.MoveTo(new Vector2(0, 0)); p.LineTo(new Vector2(W, 0)); p.LineTo(new Vector2(W, lidH)); p.LineTo(new Vector2(0, lidH)); p.ClosePath(); p.Fill();
                p.BeginPath(); p.MoveTo(new Vector2(0, H - lidH)); p.LineTo(new Vector2(W, H - lidH)); p.LineTo(new Vector2(W, H)); p.LineTo(new Vector2(0, H)); p.ClosePath(); p.Fill();
            }

            // Subtle rim chromatic fringe + radial streaks, only at the outer edge.
            int n = 22;
            for (int i = 0; i < n; i++)
            {
                float a = (i / (float)n) * Mathf.PI * 2f + 0.17f;
                float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                float r0 = Mathf.Lerp(0.78f, 0.88f, (i * 37 % 10) / 10f);
                float r1 = r0 + 0.16f;
                var c0 = new Vector2(cx + ca * cx * r0, cy + sa * cy * r0);
                var c1 = new Vector2(cx + ca * cx * r1, cy + sa * cy * r1);
                var col = (i % 2 == 0) ? XenoarchPalette.WarnText : XenoarchPalette.Highlight;
                p.strokeColor = new Color(col.r, col.g, col.b, s * 0.28f);
                p.lineWidth = 1.2f;
                p.BeginPath(); p.MoveTo(c0); p.LineTo(c1); p.Stroke();
            }
            // Thin red / cyan split on the very rim
            p.lineWidth = 2f;
            p.strokeColor = new Color(1f, 0.25f, 0.22f, s * 0.22f);
            p.BeginPath(); Ellipse(p, cx + 2f, cy, cx * 1.08f, cy * 1.08f, true); p.Stroke();
            p.strokeColor = new Color(0.27f, 0.88f, 0.85f, s * 0.18f);
            p.BeginPath(); Ellipse(p, cx - 2f, cy, cx * 1.08f, cy * 1.08f, true); p.Stroke();
        }

        static void Ellipse(Painter2D p, float cx, float cy, float rx, float ry, bool move)
        {
            const int segs = 48;
            for (int i = 0; i <= segs; i++)
            {
                float a = (i / (float)segs) * Mathf.PI * 2f;
                var pt = new Vector2(cx + Mathf.Cos(a) * rx, cy + Mathf.Sin(a) * ry);
                if (i == 0 && move) p.MoveTo(pt);
                else p.LineTo(pt);
            }
        }
    }
}
