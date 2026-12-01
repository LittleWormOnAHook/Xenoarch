using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Slim teal/amber AGL popup tape. Appears at or below 5,000 m above the rendered surface
    /// (hides above ~5,150 m) and marks the 500 m [G] auto-land gate.
    /// </summary>
    public sealed partial class SpaceFlightHud
    {
        const float AglShowM = 5000f;
        const float AglHideM = 5150f;
        const float AglCautionM = 150f;
        const float AglTouchM = 30f;
        const float AglTapeW = 86f;
        const float AglTapeH = 268f;

        VisualElement _aglVe;
        Label _aglTitle, _aglRead, _aglUnit, _aglLandLab;
        bool _aglBuilt, _aglLatched;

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
            _aglTitle.text = "AGL";
            _aglRead = L(13f, XenoarchPalette.Text, true, TextAnchor.MiddleLeft);
            _aglUnit = L(9f, XenoarchPalette.Highlight, false, TextAnchor.MiddleLeft);
            _aglLandLab = L(8f, XenoarchPalette.Primary, true, TextAnchor.MiddleLeft);
            _aglLandLab.text = "G";
            foreach (var lab in new[] { _aglTitle, _aglRead, _aglUnit, _aglLandLab })
            {
                lab.style.position = Position.Absolute;
                lab.style.textShadow = new TextShadow { offset = new Vector2(1f, 1f), blurRadius = 0f, color = new Color(0f, 0f, 0f, 0.9f) };
                lab.pickingMode = PickingMode.Ignore;
                _root.Add(lab);
            }
            _aglBuilt = true;
        }

        void HideAgl()
        {
            _aglLatched = false;
            if (!_aglBuilt) return;
            _aglVe.style.display = DisplayStyle.None;
            foreach (var lab in new[] { _aglTitle, _aglRead, _aglUnit, _aglLandLab })
                lab.style.display = DisplayStyle.None;
        }

        void TickAgl(SpaceFlightDirector d, SpaceFlightSettings s, float W, float H, float sx, float sy, float scale)
        {
            if (!_aglBuilt) BuildAgl();
            if (!_aglBuilt) return;

            bool flying = d != null && d.Pilot != null && d.Pilot.Controlling && d.Mode == SpaceFlightMode.Flying;
            float agl = 0f;
            bool ok = flying && TryAgl(d, out agl);
            float hideAt = s != null && s.approachScale != null ? s.approachScale.aglGaugeMaxM + 150f : AglHideM;
            float showAt = s != null && s.approachScale != null ? s.approachScale.aglGaugeMaxM : AglShowM;
            if (!ok)
            {
                HideAgl();
                return;
            }
            if (_aglLatched) { if (agl > hideAt) _aglLatched = false; }
            else if (agl <= showAt) _aglLatched = true;
            if (!_aglLatched)
            {
                HideAgl();
                _aglLatched = false;
                return;
            }

            float sc = Mathf.Clamp(scale * 0.95f, 0.7f, 1.35f);
            float tw = AglTapeW * sc, th = AglTapeH * sc;
            // Mid-left, between Objectives (upper-left) and Integrity (lower-left); clear of the reticle and arches.
            float x = Mathf.Clamp(210f * sx, 96f, W * 0.28f);
            float y = H * 0.38f - th * 0.5f;
            y = Mathf.Clamp(y, H * 0.20f, H * 0.52f);

            _aglVe.style.display = DisplayStyle.Flex;
            _aglVe.style.left = x;
            _aglVe.style.top = y;
            _aglVe.style.width = tw;
            _aglVe.style.height = th;
            _aglVe.MarkDirtyRepaint();

            bool hot = agl <= AglCautionM;
            bool touch = agl <= AglTouchM;
            var readCol = touch ? XenoarchPalette.Primary : (hot ? new Color(1f, 0.72f, 0.28f, 1f) : XenoarchPalette.Text);
            string unit;
            string val;
            if (agl >= 1000f) { val = (agl / 1000f).ToString(agl >= 10000f ? "0" : "0.00"); unit = "km AGL"; }
            else { val = agl < 10f ? agl.ToString("0.0") : agl.ToString("0"); unit = "m AGL"; }

            _aglTitle.style.display = DisplayStyle.Flex;
            _aglRead.style.display = DisplayStyle.Flex;
            _aglUnit.style.display = DisplayStyle.Flex;
            _aglTitle.style.left = x + 28f * sc; _aglTitle.style.top = y - 2f * sc;
            _aglTitle.style.fontSize = 9f * sc;
            _aglRead.style.left = x + 28f * sc; _aglRead.style.top = y + 10f * sc;
            _aglRead.style.fontSize = 13f * sc; _aglRead.style.color = readCol;
            if (_aglRead.text != val) _aglRead.text = val;
            _aglUnit.style.left = x + 28f * sc; _aglUnit.style.top = y + 26f * sc;
            _aglUnit.style.fontSize = 9f * sc;
            if (_aglUnit.text != unit) _aglUnit.text = unit;

            float landM = s != null && s.approachScale != null ? s.approachScale.autoLandMaxAltitudeM : 500f;
            float tLand = Mathf.Clamp01(landM / Mathf.Max(1f, showAt));
            float landY = y + 40f * sc + (th - 52f * sc) * (1f - tLand);
            _aglLandLab.style.display = DisplayStyle.Flex;
            _aglLandLab.style.left = x + 28f * sc;
            _aglLandLab.style.top = landY - 6f * sc;
            _aglLandLab.style.fontSize = 8f * sc;
        }

        static bool TryAgl(SpaceFlightDirector d, out float agl)
        {
            agl = float.PositiveInfinity;
            if (d == null || d.Origin == null || d.Builder == null) return false;
            if (TonysMoonApproach.IsClose && d.Builder.Bodies != null && d.Builder.Bodies.TryGetValue(TonysMoonIds.BodyId, out var moon) && moon != null)
            {
                if (TonysMoonLanding.TryAltitude(moon, out agl)) return true;
            }
            // Other close-up landable bodies: radial altitude above the body radius (no heightmap hook).
            SpaceAnchor best = null; double bestAlt = double.MaxValue;
            foreach (var kv in d.Builder.Bodies)
            {
                var a = kv.Value;
                if (a == null || a.kind != SpaceAnchor.Kind.Body || a.radius <= 0f) continue;
                double alt = (d.Origin.Focus - a.position).Magnitude - a.radius;
                if (alt < -a.radius * 0.5) continue;
                if (alt >= bestAlt) continue;
                bestAlt = alt; best = a;
            }
            if (best == null || bestAlt > AglHideM + best.radius * 0.01) return false;
            agl = (float)bestAlt;
            return true;
        }

        void PaintAgl(MeshGenerationContext ctx)
        {
            var s = SpaceFlightSettings.Active;
            float maxM = s != null && s.approachScale != null ? s.approachScale.aglGaugeMaxM : AglShowM;
            float landM = s != null && s.approachScale != null ? s.approachScale.autoLandMaxAltitudeM : 500f;
            if (!TryAgl(SpaceFlightDirector.Instance, out float agl)) agl = maxM;
            agl = Mathf.Clamp(agl, 0f, maxM);

            var p = ctx.painter2D;
            float w = _aglVe.resolvedStyle.width, h = _aglVe.resolvedStyle.height;
            if (!(w > 8f) || !(h > 8f)) { w = AglTapeW; h = AglTapeH; }
            float top = 40f, bot = h - 12f, x0 = 16f;
            var teal = XenoarchPalette.Highlight;
            var amber = XenoarchPalette.Primary;
            var ink = new Color(0f, 0f, 0f, 0.55f);

            p.strokeColor = ink; p.lineWidth = 3f;
            p.BeginPath(); p.MoveTo(new Vector2(x0, top)); p.LineTo(new Vector2(x0, bot)); p.Stroke();
            p.strokeColor = teal; p.lineWidth = 1f;
            p.BeginPath(); p.MoveTo(new Vector2(x0, top)); p.LineTo(new Vector2(x0, bot)); p.Stroke();

            void Tick(float metres, float len, Color col, bool major)
            {
                float t = Mathf.Clamp01(metres / Mathf.Max(1f, maxM));
                float y = bot - (bot - top) * t;
                p.strokeColor = col; p.lineWidth = major ? 1.2f : 1f;
                p.BeginPath(); p.MoveTo(new Vector2(x0, y)); p.LineTo(new Vector2(x0 + len, y)); p.Stroke();
            }

            for (int i = 0; i <= 10; i++)
            {
                float m = maxM * (i / 10f);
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
            p.MoveTo(new Vector2(x0 + 14f, yNow));
            p.LineTo(new Vector2(x0 + 3f, yNow - 5f));
            p.LineTo(new Vector2(x0 + 3f, yNow + 5f));
            p.ClosePath(); p.Fill(); p.Stroke();
        }
    }
}