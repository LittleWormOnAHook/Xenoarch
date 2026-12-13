using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Slim teal/amber AGL popup tape. Appears at or below 10,000 m above the rendered surface
    /// (hides above ~10,150 m) and marks the 500 m [G] auto-land gate. Sits just left of the 1P pitch ladder.
    /// </summary>
    public sealed partial class SpaceFlightHud
    {
        const float AglShowM = 10000f;
        const float AglCautionM = 150f;
        const float AglTouchM = 30f;
        const float AglTapeW = 86f;
        const float AglTapeH = 268f;

        VisualElement _aglVe;
        Label _aglTitle, _aglRead, _aglLandLab;
        bool _aglBuilt;
        Label[] _aglLabs;
        bool _aglHidden;   // HideAgl runs every non-flight frame: only touch the UI on the shown -> hidden edge

        // Final approach (Ceti polish A, 11 Dec 2026): at or below 2,000 m AGL the tape switches to a focused 0-2,000 m scale,
        // gets wider and turns warm amber; it shifts back to the full-range cyan tape above 2,000 m (small hysteresis).
        const float AglFocusM = 2000f;
        const float AglFocusReleaseM = 2100f;
        const float AglFocusWiden = 1.6f;
        static readonly Color AglFocusColor = new Color(1f, 0.64f, 0.22f, 1f);
        bool _aglFocused;
        float _aglScale = 1f;   // UI scale of the last shown frame (paint uses it for tick lengths)

        void BuildAgl()
        {
            if (_aglBuilt || _root == null) return;
            _aglVe = E();
            _aglVe.pickingMode = PickingMode.Ignore;
            _aglVe.style.position = Position.Absolute;
            _aglVe.style.width = AglTapeW;
            _aglVe.style.height = AglTapeH;
            _aglVe.style.display = DisplayStyle.None;
            _aglVe.generateVisualContent += PaintAgl;
            _root.Add(_aglVe);

            _aglTitle = L(9f, XenoarchPalette.Highlight, true, TextAnchor.MiddleLeft);
            _aglTitle.text = "HEIGHT";
            _aglRead = L(13f, XenoarchPalette.Text, true, TextAnchor.MiddleLeft);
            _aglLandLab = L(8f, XenoarchPalette.Primary, true, TextAnchor.MiddleLeft);
            _aglLandLab.text = "LAND";
            foreach (var lab in new[] { _aglTitle, _aglRead, _aglLandLab })
            {
                lab.style.position = Position.Absolute;
                lab.style.textShadow = new TextShadow { offset = new Vector2(1f, 1f), blurRadius = 0f, color = new Color(0f, 0f, 0f, 0.9f) };
                lab.pickingMode = PickingMode.Ignore;
                _root.Add(lab);
            }
            _aglBuilt = true;
        }

        DMI.Xenoarch.UI.HudText _aglValTxt;

        void HideAgl()
        {
            if (!_aglBuilt || _aglHidden) return;
            _aglHidden = true;
            _aglVe.style.display = DisplayStyle.None;
            _aglLabs ??= new[] { _aglTitle, _aglRead, _aglLandLab };
            foreach (var lab in _aglLabs)
                lab.style.display = DisplayStyle.None;
        }

        void TickAgl(SpaceFlightDirector d, SpaceFlightSettings s, float W, float H, float sx, float sy, float scale)
        {
            if (!_aglBuilt) BuildAgl();
            if (!_aglBuilt) return;

            LandingHeightZone.Tick(Time.deltaTime);
            bool flying = d != null && d.Pilot != null && d.Pilot.Controlling && d.Mode == SpaceFlightMode.Flying;
            float showAt = LandingHeightZone.ShowAltitudeM;
            float agl = LandingHeightZone.AglMeters;
            if (!flying || !LandingHeightZone.Latched || float.IsInfinity(agl) || float.IsNaN(agl))
            {
                HideAgl();
                return;
            }

            float sc = Mathf.Clamp(scale * 0.95f, 0.7f, 1.35f);
            _aglScale = sc;
            if (agl <= AglFocusM) _aglFocused = true;
            else if (agl > AglFocusReleaseM) _aglFocused = false;
            float tw = AglTapeW * sc * (_aglFocused ? AglFocusWiden : 1f), th = AglTapeH * sc;
            // Just left of the 1P pitch ladder (PitchInset 150 + tick labels), vertically centred on the reticle.
            // Clear of the MARK reticle, the G-bar column on the right, and the top-left Objectives card.
            float x = W * 0.5f - (204f * sc) - tw;
            x = Mathf.Clamp(x, 24f * sx, W * 0.42f);
            float y = H * 0.5f - th * 0.5f;
            y = Mathf.Clamp(y, H * 0.22f, H * 0.58f - th);

            _aglHidden = false;
            _aglVe.style.display = DisplayStyle.Flex;
            _aglVe.style.left = x;
            _aglVe.style.top = y;
            _aglVe.style.width = tw;
            _aglVe.style.height = th;
            _aglVe.MarkDirtyRepaint();

            bool hot = agl <= AglCautionM;
            bool touch = agl <= AglTouchM;
            var readCol = touch ? XenoarchPalette.Primary : (hot ? new Color(1f, 0.72f, 0.28f, 1f) : XenoarchPalette.Text);
            // Stage 1C (GC): format only when the displayed digits change (band + value rounded like the format string).
            bool coarseReading = agl > AglFocusM;
            long aglKey = coarseReading ? DMI.Xenoarch.UI.HudText.Band(2, DMI.Xenoarch.UI.HudText.Q(agl / 1000f, 10))
                : DMI.Xenoarch.UI.HudText.Band(1, DMI.Xenoarch.UI.HudText.Q(agl, 1));
            if (_aglValTxt.Stale(aglKey))
            {
                _aglValTxt.Text = (agl / 1000f).ToString(coarseReading ? "0.0" : "0.000") + " km";
            }
            string val = _aglValTxt.Text;

            _aglTitle.style.display = DisplayStyle.Flex;
            _aglRead.style.display = DisplayStyle.Flex;
            _aglTitle.style.left = x + 28f * sc; _aglTitle.style.top = y - 2f * sc;
            _aglTitle.style.fontSize = 9f * sc;
            _aglTitle.style.color = _aglFocused ? AglFocusColor : XenoarchPalette.Highlight;
            _aglRead.style.left = x + 28f * sc; _aglRead.style.top = y + 10f * sc;
            _aglRead.style.fontSize = 13f * sc; _aglRead.style.color = readCol;
            if (_aglRead.text != val) _aglRead.text = val;

            float landM = TonysMoonLanding.AutoLandTriggerPivotAglM;   // proximity auto-land height (no G press)
            float tLand = Mathf.Clamp01(landM / Mathf.Max(1f, _aglFocused ? AglFocusM : showAt));
            float landY = y + 40f * sc + (th - 52f * sc) * (1f - tLand);
            _aglLandLab.style.display = DisplayStyle.Flex;
            _aglLandLab.style.left = x + 28f * sc;
            _aglLandLab.style.top = landY - 6f * sc;
            _aglLandLab.style.fontSize = 8f * sc;
        }

        void PaintAgl(MeshGenerationContext ctx)
        {
            var s = SpaceFlightSettings.Active;
            float maxM = s != null && s.approachScale != null ? s.approachScale.aglGaugeMaxM : AglShowM;
            float landM = TonysMoonLanding.AutoLandTriggerPivotAglM;   // proximity auto-land height (no G press)
            if (!LandingHeightZone.TryAgl(SpaceFlightDirector.Instance, out float agl)) agl = maxM;
            if (_aglFocused) maxM = AglFocusM;   // focused 0-2,000 m final-approach scale
            agl = Mathf.Clamp(agl, 0f, maxM);

            var p = ctx.painter2D;
            float w = _aglVe.resolvedStyle.width, h = _aglVe.resolvedStyle.height;
            if (!(w > 8f) || !(h > 8f)) { w = AglTapeW; h = AglTapeH; }
            float top = 40f, bot = h - 12f, x0 = 16f;
            var teal = _aglFocused ? AglFocusColor : XenoarchPalette.Highlight;
            var amber = XenoarchPalette.Primary;
            var ink = new Color(0f, 0f, 0f, 0.55f);
            float k = (_aglFocused ? AglFocusWiden * 0.85f : 1f) * Mathf.Max(0.7f, _aglScale);   // wider ticks on the focused tape

            p.strokeColor = ink; p.lineWidth = 3f;
            p.BeginPath(); p.MoveTo(new Vector2(x0, top)); p.LineTo(new Vector2(x0, bot)); p.Stroke();
            p.strokeColor = teal; p.lineWidth = _aglFocused ? 2f : 1f;
            p.BeginPath(); p.MoveTo(new Vector2(x0, top)); p.LineTo(new Vector2(x0, bot)); p.Stroke();

            void Tick(float metres, float len, Color col, bool major)
            {
                float t = Mathf.Clamp01(metres / Mathf.Max(1f, maxM));
                float y = bot - (bot - top) * t;
                p.strokeColor = col; p.lineWidth = major ? 1.2f : 1f;
                p.BeginPath(); p.MoveTo(new Vector2(x0, y)); p.LineTo(new Vector2(x0 + len * k, y)); p.Stroke();
            }

            // Focused tape: a major tick every 500 m (0, 500, 1,000, 1,500, 2,000) and minor ticks every 250 m.
            int steps = _aglFocused ? 8 : 10;
            for (int i = 0; i <= steps; i++)
            {
                float m = maxM * (i / (float)steps);
                bool major = i % 2 == 0;
                Tick(m, major ? 12f : 7f, teal, major);
            }
            Tick(landM, 16f, amber, true);
            Tick(AglCautionM, 10f, amber, false);

            float tNow = Mathf.Clamp01(agl / Mathf.Max(1f, maxM));
            float yNow = bot - (bot - top) * tNow;
            bool hot = agl <= AglCautionM;
            var mark = hot ? amber : teal;
            p.strokeColor = mark; p.fillColor = mark; p.lineWidth = 1.2f;
            p.BeginPath();
            p.MoveTo(new Vector2(x0 + 14f * k, yNow));
            p.LineTo(new Vector2(x0 + 3f, yNow - 5f * (_aglFocused ? 1.3f : 1f)));
            p.LineTo(new Vector2(x0 + 3f, yNow + 5f * (_aglFocused ? 1.3f : 1f)));
            p.ClosePath(); p.Fill(); p.Stroke();
        }
    }
}
