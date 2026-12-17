using DMI.Xenoarch.SpaceFlight;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// FTL engage readout shown while the pilot holds the FTL key (SpaceFtlPilotJump): a big vertical meter that fills bottom to top,
    /// placed left of the screen-centre reticle, outside the 1P pitch ladder and the AGL tape, with the readout text beside it.
    /// Multi-stop gradient flowing upward, layered glow halo, shimmer sweep, chevron ticks lighting in sequence, leading spark with a
    /// particle trail, a pulse that speeds up near full; at engagement a white flash, scale pop and expanding ring (synced with the boom);
    /// on cancel a red flicker and drain. Drawn with Painter2D on one element (no per-frame allocations).
    /// Tunables: SpaceFlightSettings.ftl (engageMeter*).
    /// </summary>
    public sealed class FtlEngageHud : MonoBehaviour
    {
        enum State { Hidden, Charging, Engaged, Cancelled }

        static FtlEngageHud _instance;

        /// <summary>Kept for stacked HUD code. The vertical meter no longer sits under the objective tracker, so this is always 0.</summary>
        public static float ReservedHeight => 0f;

        UIDocument _doc;
        VisualElement _box, _text;
        MeterElement _meter;
        Label _title, _sub;
        State _state;
        float _target, _shown, _stateAt, _alpha;
        string _dest = "", _key = "F";

        // tunables (defaults; overridden from SpaceFlightSettings.ftl)
        float _barW = 18f, _barHFrac = 0.36f, _offsetFrac = 0.21f, _glow = 1f, _fx = 1f;
        readonly Color[] _stops = {
            new Color(0.10f, 0.22f, 0.85f, 1f),   // deep blue
            new Color(0.10f, 0.85f, 0.95f, 1f),   // cyan
            new Color(0.52f, 0.25f, 0.95f, 1f),   // violet
            new Color(0.95f, 0.25f, 0.80f, 1f),   // magenta
            new Color(1.00f, 0.78f, 0.30f, 1f),   // gold
            new Color(1.00f, 0.98f, 0.92f, 1f),   // white-hot
        };
        Color _flashCol = new Color(1f, 0.98f, 0.92f, 1f);
        Color _cancelCol = new Color(1f, 0.25f, 0.22f, 1f);

        const float TextW = 230f, Gap = 14f, Pad = 70f;   // Pad: room around the bar for glow, ring and particles

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _instance = null; }

        public static FtlEngageHud Ensure(Transform parent)
        {
            if (_instance != null) return _instance;
            var h = parent.GetComponent<FtlEngageHud>();
            if (h == null) h = parent.gameObject.AddComponent<FtlEngageHud>();
            return h;
        }

        // ---- API used by SpaceFtlPilotJump
        public void Begin(string destination, string key)
        {
            _dest = destination ?? ""; _key = string.IsNullOrEmpty(key) ? "F" : key;
            _state = State.Charging; _stateAt = Time.unscaledTime; _target = 0f; _shown = 0f;
            ReadSettings();
            SetText();
        }
        public void Progress(float p01) { if (_state == State.Charging) { _target = Mathf.Clamp01(p01); } }
        public void Engaged() { _state = State.Engaged; _stateAt = Time.unscaledTime; _target = 1f; SetText(); }
        public void Cancelled() { if (_state == State.Hidden) return; _state = State.Cancelled; _stateAt = Time.unscaledTime; SetText(); }
        public void Hide() { _state = State.Hidden; _alpha = 0f; if (_box != null) _box.style.display = DisplayStyle.None; }

        void OnEnable()
        {
            _instance = this;
            if (_doc == null)
            {
                var host = new GameObject("[FTL Engage HUD]");
                host.transform.SetParent(transform, false);
                _doc = host.AddComponent<UIDocument>();
                _doc.panelSettings = XenoarchUI.LoadPanelSettings();
                _doc.sortingOrder = 19;
            }
            var r = _doc.rootVisualElement;
            r.Clear();
            XenoarchUI.FillRoot(r);
            r.pickingMode = PickingMode.Ignore;
            var uss = Resources.Load<StyleSheet>("UI/Xenoarch");
            if (uss != null && !r.styleSheets.Contains(uss)) r.styleSheets.Add(uss);
            Build(r);
            _box.style.display = DisplayStyle.None;
            _state = State.Hidden;
        }

        void OnDisable()
        {
            if (_instance == this) _instance = null;
        }

        void Build(VisualElement root)
        {
            _box = new VisualElement { pickingMode = PickingMode.Ignore };
            _box.style.position = Position.Absolute;
            _box.style.flexDirection = FlexDirection.Row;
            _box.style.alignItems = Align.Center;
            root.Add(_box);

            _text = new VisualElement { pickingMode = PickingMode.Ignore };
            _text.style.width = TextW;
            _text.style.marginRight = Gap + Pad - 40f;
            _box.Add(_text);

            _title = new Label("FTL ENGAGING") { pickingMode = PickingMode.Ignore };
            _title.AddToClassList("xa-obj__header-title");
            _title.style.fontSize = 22f;
            _title.style.letterSpacing = 3f;
            _title.style.whiteSpace = WhiteSpace.Normal;
            _title.style.unityTextAlign = TextAnchor.MiddleRight;
            _text.Add(_title);

            _sub = new Label("") { pickingMode = PickingMode.Ignore };
            _sub.AddToClassList("xa-obj__hint");
            _sub.style.fontSize = 14f;
            _sub.style.marginTop = 4f;
            _sub.style.whiteSpace = WhiteSpace.Normal;
            _sub.style.unityTextAlign = TextAnchor.MiddleRight;
            _text.Add(_sub);

            _meter = new MeterElement { pickingMode = PickingMode.Ignore };
            _box.Add(_meter);
            ReadSettings();
        }

        void ReadSettings()
        {
            var s = SpaceFlightSettings.Active;
            if (s == null || s.ftl == null) return;
            var f = s.ftl;
            _barW = Mathf.Clamp(f.engageMeterWidth, 6f, 60f);
            _barHFrac = Mathf.Clamp(f.engageMeterHeight, 0.1f, 0.8f);
            _offsetFrac = Mathf.Clamp(f.engageMeterOffsetX, 0.05f, 0.45f);
            _glow = Mathf.Clamp(f.engageMeterGlow, 0f, 3f);
            _fx = Mathf.Clamp(f.engageMeterEffects, 0f, 3f);
            _stops[0] = f.engageColorDeepBlue; _stops[1] = f.engageColorCyan; _stops[2] = f.engageColorViolet;
            _stops[3] = f.engageColorMagenta; _stops[4] = f.engageColorGold; _stops[5] = f.engageColorWhiteHot;
            _flashCol = f.engageFlash;
            _cancelCol = f.engageCancelColor;
        }

        void SetText()
        {
            if (_title == null) return;
            string d = string.IsNullOrEmpty(_dest) ? "" : "\n" + _dest;
            _title.style.textShadow = new TextShadow { offset = Vector2.zero, blurRadius = 0f, color = Color.clear };
            switch (_state)
            {
                case State.Charging:
                    _title.text = "FTL ENGAGING" + d;
                    _title.style.color = XenoarchPalette.Heading;
                    _sub.text = "Hold " + _key + "\nrelease to cancel";
                    break;
                case State.Engaged:
                    _title.text = "FTL ENGAGED" + d;
                    _title.style.color = _flashCol;
                    _sub.text = "Jump committed";
                    break;
                case State.Cancelled:
                    _title.text = "FTL CANCELLED";
                    _title.style.color = _cancelCol;
                    _sub.text = "Disengaged";
                    break;
            }
        }

        void Update()
        {
            if (_box == null) return;
            float dt = Time.unscaledDeltaTime;
            float now = Time.unscaledTime;
            float t = now - _stateAt;
            float a = 0f;
            switch (_state)
            {
                case State.Charging:
                    _shown = Mathf.Lerp(_shown, _target, 1f - Mathf.Exp(-dt * 16f));
                    a = 1f;
                    if (_shown > 0.9f && _sub.text.StartsWith("Hold")) _sub.text = "Locking jump...";
                    break;
                case State.Engaged:
                    _shown = 1f;
                    a = 1f - Mathf.SmoothStep(0f, 1f, (t - 1.4f) / 0.6f);
                    if (t > 2.05f) _state = State.Hidden;
                    break;
                case State.Cancelled:
                    _shown = Mathf.Lerp(_shown, 0f, 1f - Mathf.Exp(-dt * 7f));
                    a = 1f - Mathf.SmoothStep(0f, 1f, (t - 0.45f) / 0.4f);
                    if (t > 0.9f) _state = State.Hidden;
                    break;
            }
            _alpha = Mathf.MoveTowards(_alpha, a, dt * (a > _alpha ? 8f : 3f));
            if (_state == State.Hidden && _alpha <= 0.002f)
            {
                if (_box.style.display != DisplayStyle.None) _box.style.display = DisplayStyle.None;
                return;
            }
            _box.style.display = DisplayStyle.Flex;
            _box.style.opacity = _alpha;

            // layout: vertical bar left of the reticle (screen centre), text to its left
            var rootEl = _box.parent;
            float W = rootEl != null ? rootEl.layout.width : 0f, H = rootEl != null ? rootEl.layout.height : 0f;
            if (float.IsNaN(W) || W < 10f) W = HudLayout.RefWidth;
            if (float.IsNaN(H) || H < 10f) H = HudLayout.RefHeight;
            float barH = H * _barHFrac;
            float mw = _barW + Pad * 2f, mh = barH + Pad * 2f;
            _meter.style.width = mw; _meter.style.height = mh;
            float barCx = W * (0.5f - _offsetFrac);
            float left = barCx - _barW * 0.5f - Pad - (Gap + Pad - 40f) - TextW;
            _box.style.left = left;
            _box.style.top = H * 0.5f - mh * 0.5f;

            float f = Mathf.Clamp01(_shown);
            var m = _meter;
            m.Fill = f;
            m.Time = now;
            m.BarW = _barW;
            m.BarH = barH;
            m.Glow = _glow;
            m.Fx = _fx;
            m.Stops = _stops;
            m.FlashColor = _flashCol;
            m.CancelColor = _cancelCol;
            m.Charging = _state == State.Charging;
            m.Engaged = _state == State.Engaged;
            m.Cancelled = _state == State.Cancelled;
            m.StateT = t;

            // pulse speed grows as the charge nears full
            float pop = 1f;
            if (_state == State.Engaged)
            {
                pop = 1f + 0.14f * Mathf.Exp(-t * 6f) * Mathf.Sin(Mathf.Min(t * 18f, Mathf.PI)) * _fx;
                float g = Mathf.Exp(-t * 2.2f) * 10f * _fx;
                _title.style.textShadow = new TextShadow { offset = Vector2.zero, blurRadius = g, color = new Color(_flashCol.r, _flashCol.g, _flashCol.b, 0.9f) };
            }
            _meter.style.scale = new Scale(new Vector2(pop, pop));
            _meter.MarkDirtyRepaint();
        }

        /// <summary>Painter2D meter: vertical track, flowing multi-stop fill, glow, shimmer, chevrons, spark + trail, burst ring.</summary>
        sealed class MeterElement : VisualElement
        {
            public float Fill, Time, BarW = 18f, BarH = 380f, Glow = 1f, Fx = 1f, StateT;
            public bool Charging, Engaged, Cancelled;
            public Color[] Stops;
            public Color FlashColor = Color.white, CancelColor = Color.red;

            const int Slices = 56;
            const int Chevrons = 12;
            const int Trail = 7;

            public MeterElement()
            {
                generateVisualContent += Draw;
            }

            Color Grad(float u)
            {
                // u in 0..1 along the bar (0 bottom); the palette flows upward over time and repeats
                var s = Stops;
                if (s == null || s.Length == 0) return Color.white;
                float x = Mathf.Repeat(u - Time * 0.18f, 1f) * s.Length;
                int i = Mathf.FloorToInt(x) % s.Length;
                int j = (i + 1) % s.Length;
                return Color.Lerp(s[i], s[j], x - Mathf.Floor(x));
            }

            static Color A(Color c, float a) { c.a = Mathf.Clamp01(a); return c; }

            void Rect(Painter2D p, float x0, float y0, float x1, float y1, Color c)
            {
                if (y1 <= y0 || x1 <= x0) return;
                p.fillColor = c;
                p.BeginPath();
                p.MoveTo(new Vector2(x0, y0));
                p.LineTo(new Vector2(x1, y0));
                p.LineTo(new Vector2(x1, y1));
                p.LineTo(new Vector2(x0, y1));
                p.ClosePath();
                p.Fill();
            }

            void Dot(Painter2D p, Vector2 c, float r, Color col)
            {
                if (r <= 0.2f) return;
                p.fillColor = col;
                p.BeginPath();
                p.Arc(c, r, 0f, 360f);
                p.Fill();
            }

            void Draw(MeshGenerationContext ctx)
            {
                var p = ctx.painter2D;
                var rc = contentRect;
                float cx = rc.width * 0.5f;
                float top = (rc.height - BarH) * 0.5f, bot = top + BarH;
                float hw = BarW * 0.5f;
                float f = Mathf.Clamp01(Fill);
                float fillTop = bot - BarH * f;

                // cancel: red flicker
                float flick = 1f;
                Color tint = Color.white;
                if (Cancelled)
                {
                    flick = 0.45f + 0.55f * Mathf.Abs(Mathf.Sin(StateT * 28f));
                    tint = CancelColor;
                }
                float near = Mathf.SmoothStep(0.6f, 1f, f);
                float pulseHz = Mathf.Lerp(1.2f, 5.5f, near);
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time * pulseHz * Mathf.PI * 2f);
                float energy = (0.35f + 0.65f * near * pulse) * Fx;

                // track
                Rect(p, cx - hw - 2f, top - 2f, cx + hw + 2f, bot + 2f, new Color(0.02f, 0.03f, 0.08f, 0.55f));
                Rect(p, cx - hw - 2f, top - 2f, cx - hw - 1f, bot + 2f, new Color(0.6f, 0.8f, 1f, 0.25f));
                Rect(p, cx + hw + 1f, top - 2f, cx + hw + 2f, bot + 2f, new Color(0.6f, 0.8f, 1f, 0.25f));

                if (f > 0.002f)
                {
                    // outer glow halo: stacked translucent bands widening outward, coloured by the local gradient
                    int layers = 6;
                    for (int L = layers; L >= 1; L--)
                    {
                        float ext = L * 3.2f * Mathf.Max(0.2f, Glow);
                        float a = (0.10f / L) * Glow * (1f + 0.8f * energy) * flick;
                        for (int i = 0; i < Slices; i++)
                        {
                            float u0 = i / (float)Slices, u1 = (i + 1) / (float)Slices;
                            if (u0 >= f) break;
                            u1 = Mathf.Min(u1, f);
                            float y1 = bot - BarH * u0, y0 = bot - BarH * u1;
                            Color c = Cancelled ? tint : Grad((u0 + u1) * 0.5f);
                            Rect(p, cx - hw - ext, y0, cx + hw + ext, y1 + 0.5f, A(c, a));
                        }
                    }

                    // fill slices with the flowing gradient, brighter core in the middle
                    float shimmerPos = Mathf.Repeat(Time * 0.55f, 1.3f) - 0.15f;   // sweep bottom -> top
                    for (int i = 0; i < Slices; i++)
                    {
                        float u0 = i / (float)Slices, u1 = (i + 1) / (float)Slices;
                        if (u0 >= f) break;
                        u1 = Mathf.Min(u1, f);
                        float um = (u0 + u1) * 0.5f;
                        float y1 = bot - BarH * u0, y0 = bot - BarH * u1;
                        Color c = Cancelled ? Color.Lerp(tint, Color.black, 0.15f) : Grad(um);
                        if (Engaged) c = Color.Lerp(c, FlashColor, 0.6f * Mathf.Exp(-StateT * 3f));
                        Rect(p, cx - hw, y0, cx + hw, y1 + 0.5f, A(c, 0.95f * flick));
                        // hot core
                        Rect(p, cx - hw * 0.35f, y0, cx + hw * 0.35f, y1 + 0.5f, A(Color.Lerp(c, Color.white, 0.55f), 0.55f * flick));
                        // shimmer / energy streak
                        float d = Mathf.Abs(um - shimmerPos);
                        if (!Cancelled && d < 0.09f)
                        {
                            float k = 1f - d / 0.09f;
                            Rect(p, cx - hw, y0, cx + hw, y1 + 0.5f, A(Color.white, 0.55f * k * Fx));
                        }
                    }
                }

                // chevron ticks beside the bar, lighting in sequence as the fill passes them
                for (int i = 0; i < Chevrons; i++)
                {
                    float u = (i + 0.5f) / Chevrons;
                    float y = bot - BarH * u;
                    bool lit = f >= u - 0.001f;
                    Color c = lit ? (Cancelled ? tint : Color.Lerp(Grad(u), Color.white, 0.35f)) : new Color(0.6f, 0.7f, 0.9f, 1f);
                    float a = lit ? (0.75f + 0.25f * pulse) * flick : 0.22f;
                    float len = lit ? 9f : 6f;
                    float x0 = cx + hw + 7f;
                    p.strokeColor = A(c, a);
                    p.lineWidth = lit ? 2.2f : 1.4f;
                    p.BeginPath();
                    p.MoveTo(new Vector2(x0, y - 4f));
                    p.LineTo(new Vector2(x0 + len, y));
                    p.LineTo(new Vector2(x0, y + 4f));
                    p.Stroke();
                    float xl = cx - hw - 7f;
                    p.BeginPath();
                    p.MoveTo(new Vector2(xl, y - 4f));
                    p.LineTo(new Vector2(xl - len, y));
                    p.LineTo(new Vector2(xl, y + 4f));
                    p.Stroke();
                }
                // end caps
                Rect(p, cx - hw - 6f, bot + 3f, cx + hw + 6f, bot + 5f, new Color(0.8f, 0.9f, 1f, 0.6f));
                Rect(p, cx - hw - 6f, top - 5f, cx + hw + 6f, top - 3f, A(f > 0.999f ? FlashColor : new Color(0.8f, 0.9f, 1f, 1f), f > 0.999f ? 0.95f : 0.4f));

                // leading spark + particle trail
                if (f > 0.01f && !Engaged)
                {
                    Color sc = Cancelled ? tint : Color.Lerp(Grad(f), Color.white, 0.6f);
                    float sr = (5f + 3f * energy) * (Cancelled ? flick : 1f);
                    Dot(p, new Vector2(cx, fillTop), sr * 2.4f, A(sc, 0.18f * Glow));
                    Dot(p, new Vector2(cx, fillTop), sr * 1.4f, A(sc, 0.35f * Glow));
                    Dot(p, new Vector2(cx, fillTop), sr * 0.7f, A(Color.white, 0.95f * flick));
                    for (int i = 0; i < Trail; i++)
                    {
                        float ph = Mathf.Repeat(Time * 0.9f + i / (float)Trail, 1f);
                        float y = fillTop + ph * 46f;
                        if (y > bot) continue;
                        float sway = Mathf.Sin(Time * 7f + i * 2.1f) * (hw * 0.8f) * ph;
                        Dot(p, new Vector2(cx + sway, y), (2.6f - 2f * ph) * Fx, A(sc, 0.8f * (1f - ph) * flick));
                    }
                }

                // engagement burst: white flash + expanding ring(s)
                if (Engaged)
                {
                    float fl = Mathf.Exp(-StateT * 5f);
                    if (fl > 0.01f)
                    {
                        Rect(p, cx - hw - 4f, top - 4f, cx + hw + 4f, bot + 4f, A(FlashColor, 0.9f * fl));
                        Dot(p, new Vector2(cx, (top + bot) * 0.5f), BarW * (1.5f + 2f * (1f - fl)), A(FlashColor, 0.35f * fl * Fx));
                    }
                    for (int k = 0; k < 2; k++)
                    {
                        float rt = StateT - k * 0.18f;
                        if (rt <= 0f) continue;
                        float rr = 10f + rt * 150f * Mathf.Max(0.3f, Fx);
                        float ra = Mathf.Exp(-rt * 2.6f);
                        if (ra < 0.01f) continue;
                        Vector2 c = new Vector2(cx, (top + bot) * 0.5f);
                        p.lineWidth = 6f * ra + 1f;
                        p.strokeColor = A(k == 0 ? FlashColor : Grad(0.5f), 0.8f * ra);
                        p.BeginPath(); p.Arc(c, rr, 0f, 360f); p.Stroke();
                        p.lineWidth = 2f;
                        p.strokeColor = A(Grad(0.2f + k * 0.3f), 0.6f * ra);
                        p.BeginPath(); p.Arc(c, rr * 0.82f, 0f, 360f); p.Stroke();
                    }
                    // rising sparks after the burst
                    for (int i = 0; i < 10; i++)
                    {
                        float ph = Mathf.Repeat(StateT * 0.8f + i / 10f, 1f);
                        float y = bot - ph * BarH;
                        float sway = Mathf.Sin(i * 1.7f + StateT * 5f) * (hw + 10f);
                        Dot(p, new Vector2(cx + sway, y), 2.4f * (1f - ph) * Fx, A(Grad(ph), 0.8f * (1f - ph) * (1f - Mathf.Clamp01(StateT / 2f))));
                    }
                }
            }
        }
    }
}
