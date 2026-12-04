using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Vehicles
{
    /// <summary>
    /// Live console screens for the Grasshopper. Bound by renderer name on the rover prefab (Screen_A..Screen_D), same
    /// technique as <c>HelmAuxDisplays</c>: a UITK panel renders to a RenderTexture that is put on a runtime copy of
    /// each screen's (ship) material, and the authored material is restored on destroy.
    ///   A = SCAN / SURFACE   scope + readings (feeds from the shared <see cref="SurfaceScannerTool"/> pulse path; LMB pulses from the seat)
    ///   B = SPEED / DRIVE    speed, heading, attitude, throttle, fuel and boost
    ///   C = MAP / LOCAL      near field, heading up (3D wire view: the map slot is a stub until the mockup is approved)
    ///   D = MAP / REGION     north-up chart of the landing region with POIs
    /// Cost model: every text is dirty-checked, each face has its own refresh interval (idle vs driving), and a face is
    /// skipped while its renderer is not visible to any camera or the console is unpowered.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RoverDisplays : MonoBehaviour
    {
        public const string NameA = "Screen_A", NameB = "Screen_B", NameC = "Screen_C", NameD = "Screen_D";
        const int TexH = 960;
        const int TexWAD = 1065;   // A and D (aspect 1.109 after the cockpit's Y scale)
        const int TexWBC = 1051;   // B and C (aspect 1.095)
        const float S = 1.6f;      // layout authored at 800x600 (approved mockups), scaled to the 960 px texture

        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");

        [Header("Scanner (Screen A) and input")]
        [Tooltip("LMB (or gamepad X) pulses the rover's own scanner while seated and powered. Off = the screen only mirrors the handheld.")]
        public bool scanFromSeat = true;
        [Tooltip("Seconds between scanner-screen updates while driving (also refreshes at once on every pulse and while the cooldown ticks).")]
        [Range(0.05f, 60f)] public float scannerLiveSeconds = 0.5f;

        [Header("Refresh (seconds)")]
        [Tooltip("Seconds between updates of every screen while parked with the console on. 5 s = calm and nearly free.")]
        [Range(0.05f, 60f)] public float idleRefreshSeconds = 5f;
        [Tooltip("Speed screen (B) while driving.")]
        [Range(0.05f, 60f)] public float speedLiveSeconds = 0.25f;
        [Tooltip("Local map (C) while driving.")]
        [Range(0.05f, 60f)] public float localMapLiveSeconds = 0.5f;
        [Tooltip("Region map (D) while driving.")]
        [Range(0.05f, 60f)] public float regionMapLiveSeconds = 1f;

        [Header("Maps")]
        [Tooltip("Radius (m) of the outer ring on the local map (C). The status line shows twice this.")]
        [Range(25f, 5000f)] public float localRangeMeters = 200f;
        [Tooltip("Width (m) of the chart when the body has no landing-region map; centred on the rover.")]
        [Range(200f, 20000f)] public float regionFallbackSpanMeters = 2000f;
        [Tooltip("Brightness of the relief image on the region map (D).")]
        [Range(0.2f, 3f)] public float reliefBrightness = 1f;
        [Tooltip("Size of the POI markers on the maps.")]
        [Range(0.5f, 3f)] public float markerScale = 1f;

        // ------------------------------------------------------------------ palette (ship console style)
        static class K
        {
            public static readonly Color Bg = new Color(0.02f, 0.055f, 0.12f, 1f);
            public static readonly Color BgDeep = new Color(0.016f, 0.047f, 0.1f);
            public static readonly Color Section = new Color(0.03f, 0.125f, 0.227f);
            public static readonly Color BarBg = new Color(0.04f, 0.11f, 0.19f);
            public static readonly Color StatusGreen = new Color(0.07f, 0.2f, 0.12f);
            public static readonly Color StatusBlue = new Color(0.07f, 0.16f, 0.23f);
            public static readonly Color Cyan = new Color(0.35f, 0.86f, 1f);
            public static readonly Color CyanMid = new Color(0.24f, 0.7f, 0.86f);
            public static readonly Color CyanDim = new Color(0.16f, 0.47f, 0.63f);
            public static readonly Color White = new Color(0.86f, 0.96f, 1f);
            public static readonly Color Yellow = new Color(1f, 0.82f, 0.27f);
            public static readonly Color Green = new Color(0.31f, 0.9f, 0.55f);
            public static readonly Color Orange = new Color(1f, 0.55f, 0.2f);
            public static readonly Color Label = new Color(0.27f, 0.59f, 0.71f);
            public static readonly Color Grid = new Color(0.07f, 0.2f, 0.31f);
            public static readonly Color SiteRed = new Color(0.95f, 0.2f, 0.15f);
            public static readonly Color Landing = new Color(0.35f, 1f, 0.55f);
            public static readonly Color Amber = new Color(1f, 0.66f, 0.4f);
        }

        sealed class Face
        {
            public MeshRenderer renderer;
            public MeshFilter filter;
            public Material original, instance;
            public RenderTexture rt;
            public PanelSettings panelSettings;
            public UIDocument doc;
            public bool built, seen;
            public float next;
        }

        RoverVehicle _rover;
        Face _a, _b, _c, _d;
        float _nextBind;
        int _bindTries;
        bool _subscribed;
        bool _warnedNoScanner;

        // scan snapshot (the scanner clears its own text after 5 s, so keep our own)
        bool _pulsed, _snapFix;
        float _snapSignal, _snapDist, _snapRel, _snapDepth, _snapAbs, _snapRange = 40f;
        string _snapText;
        bool _forceA;

        // map data
        string _bodyScene;
        CelestialBodyDefinition _body;
        readonly List<Poi> _pois = new List<Poi>(32);

        enum PoiKind { Site, Shuttle, Base, Waypoint, Cache }
        struct Poi { public Vector2 xz; public PoiKind kind; public string label; public bool dim; }

        // ------------------------------------------------------------------ lifecycle
        void Awake()
        {
            _rover = GetComponent<RoverVehicle>();
        }

        void OnDestroy()
        {
            if (_subscribed) SurfaceScannerTool.PulseFired -= OnPulse;
            Restore(_a); Restore(_b); Restore(_c); Restore(_d);
        }

        void Update()
        {
            if (_rover == null || !_rover.Live) return;       // scene copies of the prefab stay inert
            if (!_subscribed) { SurfaceScannerTool.PulseFired += OnPulse; _subscribed = true; }

            if (_a == null || _b == null || _c == null || _d == null)
            {
                float now = Time.unscaledTime;
                if (now >= _nextBind && _bindTries < 40) { _nextBind = now + 1.5f; _bindTries++; TryBind(); }
            }
            BuildReady(_a, BuildA); BuildReady(_b, BuildB); BuildReady(_c, BuildC); BuildReady(_d, BuildD);

            TickScanInput();

            bool on = _rover.ConsolePowered;
            if (!on) { MarkUnseen(); return; }
            bool live = _rover.IsDriving;
            float t = Time.unscaledTime;
            float idle = Mathf.Max(0.05f, idleRefreshSeconds);

            if (Visible(_a))
            {
                var sc = SurfaceScannerTool.Active;
                bool cooling = sc != null && sc.CooldownRemaining > 0.02f;
                float iv = cooling ? 0.25f : (live ? Mathf.Max(0.05f, scannerLiveSeconds) : idle);
                if (_forceA || !_a.seen || t >= _a.next) { _a.next = t + iv; _forceA = false; UpdateA(sc); }
                _a.seen = true;
            }
            else if (_a != null) _a.seen = false;

            if (Visible(_b))
            {
                if (!_b.seen || t >= _b.next) { _b.next = t + (live ? Mathf.Max(0.05f, speedLiveSeconds) : idle); UpdateB(); }
                _b.seen = true;
            }
            else if (_b != null) _b.seen = false;

            if (Visible(_c))
            {
                if (!_c.seen || t >= _c.next) { _c.next = t + (live ? Mathf.Max(0.05f, localMapLiveSeconds) : idle); UpdateC(); }
                _c.seen = true;
            }
            else if (_c != null) _c.seen = false;

            if (Visible(_d))
            {
                if (!_d.seen || t >= _d.next) { _d.next = t + (live ? Mathf.Max(0.05f, regionMapLiveSeconds) : idle); UpdateD(); }
                _d.seen = true;
            }
            else if (_d != null) _d.seen = false;
        }

        void MarkUnseen()
        {
            if (_a != null) _a.seen = false;
            if (_b != null) _b.seen = false;
            if (_c != null) _c.seen = false;
            if (_d != null) _d.seen = false;
        }

        static bool Visible(Face f) => f != null && f.built && f.renderer != null && f.renderer.enabled && f.renderer.isVisible;

        // ------------------------------------------------------------------ scanner: one shared pulse path
        void TickScanInput()
        {
            if (!scanFromSeat || !_rover.DriverInputOpen) return;
            var mouse = Mouse.current; var gp = Gamepad.current;
            // Gamepad RT is the rover throttle, so the pad scans with X (buttonWest).
            bool fire = (mouse != null && mouse.leftButton.wasPressedThisFrame) || (gp != null && gp.buttonWest.wasPressedThisFrame);
            if (!fire) return;
            var sc = SurfaceScannerTool.Active;
            if (sc == null)
            {
                if (!_warnedNoScanner) { _warnedNoScanner = true; Debug.LogWarning("[RoverDisplays] No SurfaceScannerTool on the player rig: the rover scanner cannot pulse."); }
                return;
            }
            // Third person: scan along the rover's forward. First person: the look ray (NaN = the scanner's own camera yaw).
            float yaw = RoverVehicle.ThirdPerson ? _rover.HeadingDeg : float.NaN;
            sc.PulseFromVehicle(yaw);
        }

        void OnPulse()
        {
            var sc = SurfaceScannerTool.Active;
            if (sc == null) return;
            _pulsed = true;
            _snapText = sc.LastReading;
            _snapFix = sc.HasLastFix;
            _snapSignal = sc.LastSignal01;
            _snapDist = sc.LastDistanceM;
            _snapRel = sc.LastBearingRel;
            _snapDepth = sc.LastDepthM;
            _snapAbs = Mathf.Repeat(sc.LastPulseYaw + sc.LastBearingRel, 360f);
            _snapRange = Mathf.Max(10f, ScannerStats.HandheldRange());
            _forceA = true;
        }

        // ------------------------------------------------------------------ binding
        void TryBind()
        {
            var rs = GetComponentsInChildren<MeshRenderer>(true);
            foreach (var r in rs)
            {
                if (r == null) continue;
                string n = r.name;
                if (_a == null && n == NameA) _a = BindFace(r, "Rover Scan Panel", "Rover_ScanRT", TexWAD);
                else if (_b == null && n == NameB) _b = BindFace(r, "Rover Speed Panel", "Rover_SpeedRT", TexWBC);
                else if (_c == null && n == NameC) _c = BindFace(r, "Rover Local Map Panel", "Rover_LocalMapRT", TexWBC);
                else if (_d == null && n == NameD) _d = BindFace(r, "Rover Region Map Panel", "Rover_RegionMapRT", TexWAD);
            }
        }

        Face BindFace(MeshRenderer r, string panelName, string rtName, int texW)
        {
            var f = new Face { renderer = r, filter = r.GetComponent<MeshFilter>(), original = r.sharedMaterial };
            if (f.filter == null || f.filter.sharedMesh == null) return null;

            f.rt = new RenderTexture(texW, TexH, 0, RenderTextureFormat.ARGB32) { name = rtName, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp, useMipMap = true, autoGenerateMips = true, anisoLevel = 4 };
            f.rt.Create();

            var src = XenoarchUI.LoadPanelSettings();
            f.panelSettings = src != null ? Instantiate(src) : ScriptableObject.CreateInstance<PanelSettings>();
            f.panelSettings.targetTexture = f.rt;
            f.panelSettings.scaleMode = PanelScaleMode.ConstantPixelSize;
            f.panelSettings.scale = 1f;
            f.panelSettings.clearDepthStencil = true;
            f.panelSettings.colorClearValue = K.Bg;

            var go = new GameObject(panelName);
            go.transform.SetParent(transform, false);
            f.doc = go.AddComponent<UIDocument>();
            f.doc.panelSettings = f.panelSettings;
            f.doc.sortingOrder = 0;
            // Draw to texture only: do not let this panel map the Game view onto itself and steal clicks / hover.
            f.panelSettings.SetScreenToPanelSpaceFunction(_ => new Vector2(float.NaN, float.NaN));

            f.instance = f.original != null ? new Material(f.original) { name = f.original.name + " (Rover RT)" } : new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture"));
            AssignTex(f.instance, f.rt);
            if (f.instance.HasProperty(EmissionColorId))
            {
                f.instance.EnableKeyword("_EMISSION");
                f.instance.SetColor(EmissionColorId, new Color(1.4f, 1.6f, 1.8f));
                if (f.instance.HasProperty(EmissionMapId)) f.instance.SetTexture(EmissionMapId, f.rt);
            }
            DeriveUvOrientation(f.filter.sharedMesh, r.transform, ViewerHint(r.transform), out bool flipU, out bool flipV);
            ApplySt(f.instance, BaseMapId, flipU, flipV);
            if (f.instance.HasProperty(MainTexId)) ApplySt(f.instance, MainTexId, flipU, flipV);
            if (f.instance.HasProperty(EmissionMapId)) ApplySt(f.instance, EmissionMapId, flipU, flipV);
            r.sharedMaterial = f.instance;
            Debug.Log($"[RoverDisplays] {r.name} bound flipU={flipU} flipV={flipV}");
            return f;
        }

        static void AssignTex(Material m, Texture tex)
        {
            if (m.HasProperty(BaseMapId)) m.SetTexture(BaseMapId, tex);
            if (m.HasProperty(MainTexId)) m.SetTexture(MainTexId, tex);
        }

        static void ApplySt(Material m, int id, bool flipU, bool flipV)
        {
            m.SetTextureScale(id, new Vector2(flipU ? -1f : 1f, flipV ? -1f : 1f));
            m.SetTextureOffset(id, new Vector2(flipU ? 1f : 0f, flipV ? 1f : 0f));
        }

        Vector3 ViewerHint(Transform screen)
        {
            if (_rover != null && _rover.seat != null) return _rover.seat.position + _rover.transform.up * 0.5f;
            return screen.position + screen.TransformDirection(Vector3.back);
        }

        // Same UV orientation derivation as CockpitFtlDisplays / HelmAuxDisplays so the faces read upright and un-mirrored.
        static void DeriveUvOrientation(Mesh mesh, Transform t, Vector3 viewFrom, out bool flipU, out bool flipV)
        {
            flipU = false;
            flipV = false;
            if (mesh == null || t == null || !mesh.isReadable || mesh.vertexCount < 3) return;
            var verts = mesh.vertices;
            var uvs = mesh.uv;
            var tris = mesh.triangles;
            if (uvs == null || uvs.Length < verts.Length || tris == null || tris.Length < 3) return;

            Vector3 n = Vector3.zero, c = Vector3.zero;
            float areaSum = 0f;
            for (int i = 0; i < tris.Length; i += 3)
            {
                Vector3 a = t.TransformPoint(verts[tris[i]]);
                Vector3 b = t.TransformPoint(verts[tris[i + 1]]);
                Vector3 d = t.TransformPoint(verts[tris[i + 2]]);
                Vector3 cr = Vector3.Cross(b - a, d - a);
                float area = cr.magnitude;
                if (area < 1e-12f) continue;
                n += cr;
                c += (a + b + d) * (area / 3f);
                areaSum += area;
            }
            if (areaSum < 1e-12f) return;
            c /= areaSum;
            n.Normalize();
            if (Vector3.Dot(n, viewFrom - c) < 0f) n = -n;

            Vector3 upHint = t.root != null ? t.root.up : Vector3.up;
            Vector3 up = Vector3.ProjectOnPlane(upHint, n);
            if (up.sqrMagnitude < 1e-6f) up = Vector3.ProjectOnPlane(Vector3.up, n);
            if (up.sqrMagnitude < 1e-6f) return;
            up.Normalize();
            Vector3 right = Vector3.Cross(n, up);
            if (right.sqrMagnitude < 1e-6f) return;
            right.Normalize();

            float sumS = 0f, sumT = 0f, sumU = 0f, sumV = 0f, sumSU = 0f, sumTV = 0f;
            int count = 0;
            for (int i = 0; i < verts.Length && i < uvs.Length; i++)
            {
                Vector3 w = t.TransformPoint(verts[i]);
                float s = Vector3.Dot(w - c, right);
                float vt = Vector3.Dot(w - c, up);
                float u = uvs[i].x, v = uvs[i].y;
                sumS += s; sumT += vt; sumU += u; sumV += v;
                sumSU += s * u; sumTV += vt * v;
                count++;
            }
            if (count < 2) return;
            float inv = 1f / count;
            flipU = (sumSU * inv - (sumS * inv) * (sumU * inv)) < 0f;
            flipV = (sumTV * inv - (sumT * inv) * (sumV * inv)) < 0f;
        }

        static void Restore(Face f)
        {
            if (f == null) return;
            if (f.renderer != null && f.original != null) f.renderer.sharedMaterial = f.original;
            if (f.instance != null) Destroy(f.instance);
            if (f.rt != null) { f.rt.Release(); Destroy(f.rt); }
            if (f.panelSettings != null) Destroy(f.panelSettings);
        }

        static void BuildReady(Face f, System.Action<VisualElement> build)
        {
            if (f == null || f.built || f.doc == null) return;
            var root = f.doc.rootVisualElement;
            if (root == null) return;
            f.built = true;
            build(root);
        }

        // ------------------------------------------------------------------ UITK helpers
        static float P(float v) => v * S;

        static VisualElement Div(VisualElement parent)
        {
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            parent?.Add(e);
            return e;
        }

        static VisualElement Row(VisualElement parent, float h = -1f)
        {
            var e = Div(parent);
            e.style.flexDirection = FlexDirection.Row;
            if (h > 0f) e.style.height = h;
            return e;
        }

        static VisualElement Col(VisualElement parent)
        {
            var e = Div(parent);
            e.style.flexDirection = FlexDirection.Column;
            return e;
        }

        static Label Lbl(VisualElement parent, string text, float size, Color color, bool bold)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            l.style.color = color;
            l.style.fontSize = size;
            l.style.marginTop = l.style.marginBottom = l.style.marginLeft = l.style.marginRight = 0;
            l.style.paddingTop = l.style.paddingBottom = l.style.paddingLeft = l.style.paddingRight = 0;
            if (bold) l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.overflow = Overflow.Hidden;
            l.style.whiteSpace = WhiteSpace.NoWrap;
            parent?.Add(l);
            return l;
        }

        static void Border(VisualElement e, Color c, float w)
        {
            e.style.borderLeftColor = e.style.borderRightColor = e.style.borderTopColor = e.style.borderBottomColor = c;
            e.style.borderLeftWidth = e.style.borderRightWidth = e.style.borderTopWidth = e.style.borderBottomWidth = w;
        }

        static void Txt(Label l, string s)
        {
            if (l != null && !string.Equals(l.text, s)) l.text = s;
        }

        static void TxtColor(Label l, Color c)
        {
            if (l != null && l.style.color != new StyleColor(c)) l.style.color = c;
        }

        static void StyleRoot(VisualElement root)
        {
            XenoarchUI.FillRoot(root);
            root.pickingMode = PickingMode.Ignore;
            root.style.backgroundColor = K.Bg;
            root.style.paddingLeft = P(22); root.style.paddingRight = P(22); root.style.paddingTop = P(14); root.style.paddingBottom = P(10);
            root.style.flexDirection = FlexDirection.Column;
        }

        static void Header(VisualElement parent, string model, string role)
        {
            var row = Row(parent, P(36));
            row.style.alignItems = Align.Center;
            var left = Row(row);
            left.style.alignItems = Align.Center;
            var b = Lbl(left, "XENO", P(26), K.Cyan, true); b.style.marginRight = P(12);
            Lbl(left, model, P(18), K.White, true);
            var r = Lbl(row, role, P(22), K.Yellow, true);
            r.style.unityTextAlign = TextAnchor.MiddleRight;
            r.style.flexGrow = 1;
            var rule = Div(parent);
            rule.style.height = 2; rule.style.backgroundColor = K.Grid;
            rule.style.marginTop = P(4); rule.style.marginBottom = P(8);
        }

        static Label StatusBar(VisualElement parent, Color bg, string text, out VisualElement bar)
        {
            bar = Div(parent);
            bar.style.height = P(28); bar.style.backgroundColor = bg; bar.style.marginBottom = P(8);
            bar.style.justifyContent = Justify.Center; bar.style.paddingLeft = P(12);
            return Lbl(bar, text, P(13), K.Green, false);
        }

        static Label Section(VisualElement parent, string title, string right)
        {
            var row = Row(parent, P(26));
            row.style.backgroundColor = K.Section;
            row.style.marginBottom = P(8);
            row.style.alignItems = Align.Center;
            var accent = Div(row); accent.style.width = P(4); accent.style.height = Length.Percent(100); accent.style.backgroundColor = K.Cyan;
            var t = Lbl(row, title, P(15), K.Cyan, true); t.style.paddingLeft = P(10); t.style.flexGrow = 1;
            var r = Lbl(row, right, P(12), K.Yellow, false); r.style.paddingRight = P(10);
            return r;
        }

        /// <summary>Horizontal bar with a 0 / 50 / 100 tick row under it. Returns the fill element.</summary>
        static VisualElement BarWithTicks(VisualElement parent)
        {
            var bar = Div(parent);
            bar.style.height = P(18); bar.style.backgroundColor = K.BarBg;
            Border(bar, K.CyanDim, 1);
            var fill = Div(bar); fill.style.height = Length.Percent(100); fill.style.width = Length.Percent(0); fill.style.backgroundColor = K.Cyan;
            var ticks = Row(parent);
            ticks.style.justifyContent = Justify.SpaceBetween; ticks.style.marginTop = P(4); ticks.style.marginBottom = P(8);
            Lbl(ticks, "0", P(11), K.Label, false);
            Lbl(ticks, "50", P(11), K.Label, false);
            Lbl(ticks, "100", P(11), K.Label, false);
            return fill;
        }

        static void SetWidthPct(VisualElement e, float pct)
        {
            pct = Mathf.Clamp(pct, 0f, 100f);
            float cur = e.style.width.keyword == StyleKeyword.Undefined ? e.style.width.value.value : -1f;
            if (Mathf.Abs(cur - pct) > 0.4f) e.style.width = Length.Percent(pct);
        }

        // drawing helpers (Painter2D, polyline based like the ship screens)
        static void CirclePath(Painter2D p, float cx, float cy, float rad, int seg)
        {
            p.BeginPath();
            for (int i = 0; i < seg; i++)
            {
                float a = i * (Mathf.PI * 2f / seg);
                var pt = new Vector2(cx + Mathf.Cos(a) * rad, cy + Mathf.Sin(a) * rad);
                if (i == 0) p.MoveTo(pt); else p.LineTo(pt);
            }
            p.ClosePath();
        }

        static void ArcPath(Painter2D p, Vector2 c, float rad, float a0, float a1)
        {
            int seg = Mathf.Max(2, Mathf.CeilToInt(Mathf.Abs(a1 - a0) / 6f));
            p.BeginPath();
            for (int i = 0; i <= seg; i++)
            {
                float a = Mathf.Lerp(a0, a1, i / (float)seg) * Mathf.Deg2Rad;
                var pt = new Vector2(c.x + Mathf.Cos(a) * rad, c.y + Mathf.Sin(a) * rad);
                if (i == 0) p.MoveTo(pt); else p.LineTo(pt);
            }
        }

        static void Poly(Painter2D p, params Vector2[] pts)
        {
            p.BeginPath();
            for (int i = 0; i < pts.Length; i++) { if (i == 0) p.MoveTo(pts[i]); else p.LineTo(pts[i]); }
            p.ClosePath();
        }

        static void Line(Painter2D p, Vector2 a, Vector2 b)
        {
            p.BeginPath(); p.MoveTo(a); p.LineTo(b);
        }

        static Color A(Color c, float a) => new Color(c.r, c.g, c.b, a);

        // ================================================================== SCREEN A: SCAN / SURFACE
        Label _aStatus, _aSignalText;
        VisualElement _aSignalFill;
        ScopeView _aScope;
        Label _aBearing, _aRange, _aDepth, _aSignal, _aMode, _aCooldown;
        Label _aLine0, _aLine1, _aLine2, _aLine3;
        const string ReadyLine0 = "ROVER SCANNER ONLINE";
        const string ReadyLine1 = "Press LMB to pulse. The scan runs along the rover's forward.";
        const string ReadyLine2 = "Pulse from different spots to triangulate a signal.";

        sealed class ScopeView : VisualElement
        {
            public bool hasFix;
            public float bearingRelDeg, range01;

            public ScopeView()
            {
                pickingMode = PickingMode.Ignore;
                generateVisualContent += Paint;
            }

            public void Set(bool fix, float rel, float r01)
            {
                if (fix == hasFix && Mathf.Abs(rel - bearingRelDeg) < 0.05f && Mathf.Abs(r01 - range01) < 0.002f) return;
                hasFix = fix; bearingRelDeg = rel; range01 = r01;
                MarkDirtyRepaint();
            }

            void Paint(MeshGenerationContext ctx)
            {
                var r = contentRect;
                if (r.width < 8f || r.height < 8f) return;
                var p = ctx.painter2D;
                float cx = r.center.x, cy = r.center.y + 6f;
                float rad = Mathf.Min(r.width, r.height) * 0.42f;
                p.lineCap = LineCap.Round;
                // rings 33 / 66 / 100 %
                p.lineWidth = 1f; p.strokeColor = K.Grid;
                CirclePath(p, cx, cy, rad * 0.33f, 48); p.Stroke();
                CirclePath(p, cx, cy, rad * 0.66f, 48); p.Stroke();
                p.lineWidth = 2f; p.strokeColor = K.CyanDim;
                CirclePath(p, cx, cy, rad, 64); p.Stroke();
                // crosshair
                p.lineWidth = 1f; p.strokeColor = K.Grid;
                Line(p, new Vector2(cx - rad, cy), new Vector2(cx + rad, cy)); p.Stroke();
                Line(p, new Vector2(cx, cy - rad), new Vector2(cx, cy + rad)); p.Stroke();
                if (hasFix)
                {
                    float a = (bearingRelDeg - 90f) * Mathf.Deg2Rad;
                    // faint sweep fan (+-18 deg)
                    p.fillColor = A(K.Cyan, 0.11f);
                    p.BeginPath(); p.MoveTo(new Vector2(cx, cy));
                    for (int i = 0; i <= 15; i++)
                    {
                        float ang = (bearingRelDeg - 18f + 36f * i / 15f - 90f) * Mathf.Deg2Rad;
                        p.LineTo(new Vector2(cx + Mathf.Cos(ang) * rad, cy + Mathf.Sin(ang) * rad));
                    }
                    p.ClosePath(); p.Fill();
                    float br = rad * Mathf.Clamp(range01, 0.06f, 1f);
                    var blip = new Vector2(cx + Mathf.Cos(a) * br, cy + Mathf.Sin(a) * br);
                    p.lineWidth = 2f; p.strokeColor = K.Cyan;
                    Line(p, new Vector2(cx, cy), blip); p.Stroke();
                    p.fillColor = A(K.Yellow, 0.18f); CirclePath(p, blip.x, blip.y, 16f, 24); p.Fill();
                    p.fillColor = A(K.Yellow, 0.3f); CirclePath(p, blip.x, blip.y, 11f, 24); p.Fill();
                    p.fillColor = K.Yellow; CirclePath(p, blip.x, blip.y, 6f, 20); p.Fill();
                    p.lineWidth = 1f; p.strokeColor = K.White; CirclePath(p, blip.x, blip.y, 6f, 20); p.Stroke();
                }
                p.fillColor = K.Cyan; CirclePath(p, cx, cy, 3f, 12); p.Fill();
            }
        }

        void BuildA(VisualElement root)
        {
            StyleRoot(root);
            Header(root, "GH-01  GRASSHOPPER", "SCAN  /  SURFACE");
            _aStatus = StatusBar(root, K.StatusGreen, "STANDBY  \u00b7  LMB PULSE", out _);
            Section(root, "SENSOR", "LIVE");

            var row = Row(root, P(280));
            row.style.marginBottom = P(8);
            var scope = Div(row);
            scope.style.width = Length.Percent(58.6f); scope.style.backgroundColor = K.BgDeep; Border(scope, K.Grid, 1);
            _aScope = new ScopeView(); _aScope.style.position = Position.Absolute; _aScope.style.left = 0; _aScope.style.right = 0; _aScope.style.top = 0; _aScope.style.bottom = 0;
            scope.Add(_aScope);
            var cap = Lbl(scope, "AIM  \u00b7  LMB PULSE", P(11), K.Label, false);
            cap.style.position = Position.Absolute; cap.style.left = 0; cap.style.right = 0; cap.style.bottom = P(6);
            cap.style.unityTextAlign = TextAnchor.MiddleCenter;

            var stats = Col(row);
            stats.style.flexGrow = 1; stats.style.marginLeft = P(10); stats.style.backgroundColor = K.BgDeep; Border(stats, K.Grid, 1);
            stats.style.paddingLeft = P(20); stats.style.paddingRight = P(16); stats.style.paddingTop = P(8);
            var accent = Div(stats); accent.style.position = Position.Absolute; accent.style.left = 0; accent.style.top = 0; accent.style.bottom = 0; accent.style.width = P(4); accent.style.backgroundColor = K.Cyan;
            _aBearing = StatRow(stats, "BEARING", "--", K.White);
            _aRange = StatRow(stats, "RANGE", "--", K.White);
            _aDepth = StatRow(stats, "DEPTH", "--", K.White);
            _aSignal = StatRow(stats, "SIGNAL", "--", K.Yellow);
            _aMode = StatRow(stats, "MODE", "STANDBY", K.White);
            _aCooldown = StatRow(stats, "COOLDOWN", "READY", K.Green);

            _aSignalText = Section(root, "LAST READING", "SCREEN A");
            _aSignalFill = BarWithTicks(root);

            var box = Col(root);
            box.style.flexGrow = 1; box.style.backgroundColor = K.BgDeep; Border(box, K.Grid, 1);
            box.style.paddingLeft = P(18); box.style.paddingTop = P(12); box.style.paddingRight = P(10); box.style.overflow = Overflow.Hidden;
            box.style.marginBottom = P(8);
            var acc2 = Div(box); acc2.style.position = Position.Absolute; acc2.style.left = 0; acc2.style.top = 0; acc2.style.bottom = 0; acc2.style.width = P(4); acc2.style.backgroundColor = K.Cyan;
            _aLine0 = Lbl(box, ReadyLine0, P(16), K.White, true); _aLine0.style.marginBottom = P(6);
            _aLine1 = Lbl(box, ReadyLine1, P(15), A(K.White, 0.9f), false); _aLine1.style.marginBottom = P(4);
            _aLine2 = Lbl(box, ReadyLine2, P(15), A(K.White, 0.9f), false); _aLine2.style.marginBottom = P(4);
            _aLine3 = Lbl(box, "", P(15), A(K.White, 0.9f), false);
        }

        static Label StatRow(VisualElement parent, string key, string value, Color valueColor)
        {
            var row = Row(parent, P(42));
            row.style.alignItems = Align.Center;
            var sep = Div(row);
            sep.style.position = Position.Absolute; sep.style.left = 0; sep.style.right = 0; sep.style.bottom = 0; sep.style.height = 1; sep.style.backgroundColor = K.Grid;
            var k = Lbl(row, key, P(13), K.Label, false); k.style.flexGrow = 1;
            var v = Lbl(row, value, P(22), valueColor, true);
            v.style.unityTextAlign = TextAnchor.MiddleRight;
            return v;
        }

        void UpdateA(SurfaceScannerTool sc)
        {
            if (_aScope == null) return;
            bool lockOn = _pulsed && _snapFix;
            if (!_pulsed)
            {
                Txt(_aStatus, "STANDBY  \u00b7  LMB PULSE"); TxtColor(_aStatus, K.Green);
            }
            else if (lockOn)
            {
                Txt(_aStatus, "SIGNAL LOCK  \u00b7  " + Mathf.RoundToInt(_snapSignal * 100f) + "%"); TxtColor(_aStatus, K.Green);
            }
            else
            {
                Txt(_aStatus, "NO SIGNAL  \u00b7  MOVE AND PULSE AGAIN"); TxtColor(_aStatus, K.Orange);
            }
            _aScope.Set(lockOn, _snapRel, _snapRange > 0f ? _snapDist / _snapRange : 0f);

            Txt(_aBearing, lockOn ? _snapAbs.ToString("000.0") + "\u00b0" : "--");
            Txt(_aRange, lockOn ? Mathf.RoundToInt(_snapDist) + " m" : "--");
            Txt(_aDepth, lockOn ? _snapDepth.ToString("0.0") + " m" : "--");
            Txt(_aSignal, lockOn ? Mathf.RoundToInt(_snapSignal * 100f) + "%" : "--");
            Txt(_aMode, _pulsed ? "SCAN" : "STANDBY");
            float cd = sc != null ? sc.CooldownRemaining : 0f;
            if (cd > 0.05f) { Txt(_aCooldown, cd.ToString("0.0") + " s"); TxtColor(_aCooldown, K.Yellow); }
            else { Txt(_aCooldown, sc != null ? "READY" : "OFFLINE"); TxtColor(_aCooldown, sc != null ? K.Green : K.Orange); }

            SetWidthPct(_aSignalFill, lockOn ? _snapSignal * 100f : 0f);
            Txt(_aSignalText, lockOn ? Mathf.RoundToInt(_snapSignal * 100f) + "%" : "SCREEN A");

            if (!_pulsed || string.IsNullOrEmpty(_snapText))
            {
                Txt(_aLine0, ReadyLine0); Txt(_aLine1, ReadyLine1); Txt(_aLine2, ReadyLine2); Txt(_aLine3, "");
            }
            else
            {
                var lines = _snapText.Split('\n');
                Txt(_aLine0, lines.Length > 0 ? lines[0] : "");
                Txt(_aLine1, lines.Length > 1 ? lines[1] : "");
                Txt(_aLine2, lines.Length > 2 ? lines[2] : "");
                Txt(_aLine3, lines.Length > 3 ? lines[3] : "");
            }
        }

        // ================================================================== SCREEN B: SPEED / DRIVE
        Label _bStatus, _bSpeed, _bSub, _bHeading, _bBoost, _bPitch, _bRoll, _bCharge, _bThrPct, _bFoot;
        VisualElement _bThrFill;
        ArcGauge _bGThr, _bGFuel, _bGBoost;
        float _prevBoost = 1f;

        sealed class ArcGauge : VisualElement
        {
            readonly Color _accent;
            readonly Label _val;
            int _pct = -1;
            float _v01;

            public ArcGauge(string name, Color accent)
            {
                _accent = accent;
                pickingMode = PickingMode.Ignore;
                style.flexGrow = 1; style.flexBasis = 0; style.minHeight = P(90);
                style.alignItems = Align.Center; style.justifyContent = Justify.Center;
                generateVisualContent += Paint;
                _val = Lbl(this, "0%", P(28), K.White, true);
                Lbl(this, name, P(13), K.CyanMid, false);
            }

            public void Set(float v01)
            {
                int pct = Mathf.RoundToInt(Mathf.Clamp01(v01) * 100f);
                if (pct == _pct) return;
                _pct = pct; _v01 = pct * 0.01f;
                _val.text = pct + "%";
                MarkDirtyRepaint();
            }

            void Paint(MeshGenerationContext ctx)
            {
                var r = contentRect;
                if (r.width < 8f || r.height < 8f) return;
                var p = ctx.painter2D;
                var c = r.center;
                float rad = Mathf.Min(r.width, r.height) * 0.5f - P(12);
                p.lineCap = LineCap.Round;
                p.lineWidth = P(10);
                p.strokeColor = new Color(0.08f, 0.2f, 0.31f);
                ArcPath(p, c, rad, 135f, 405f);
                p.Stroke();
                if (_v01 > 0.005f)
                {
                    p.strokeColor = _accent;
                    ArcPath(p, c, rad, 135f, 135f + 270f * _v01);
                    p.Stroke();
                }
            }
        }

        void BuildB(VisualElement root)
        {
            StyleRoot(root);
            Header(root, "GH-01  GRASSHOPPER", "SPEED  /  DRIVE");
            _bStatus = StatusBar(root, K.StatusGreen, "CONSOLE ONLINE", out _);
            Section(root, "VELOCITY", "LIVE");

            var box = Row(root, P(96));
            box.style.backgroundColor = K.BgDeep; Border(box, K.Grid, 1);
            box.style.marginBottom = P(8); box.style.justifyContent = Justify.SpaceBetween;
            var left = Col(box);
            left.style.paddingLeft = P(22); left.style.paddingTop = P(10); left.style.paddingBottom = P(6); left.style.justifyContent = Justify.SpaceBetween;
            Lbl(left, "CURRENT SPEED", P(12), K.Label, false);
            var big = Row(left); big.style.alignItems = Align.FlexEnd;
            _bSpeed = Lbl(big, "0", P(56), K.Cyan, true); _bSpeed.style.marginRight = P(10);
            var uc = Col(big); uc.style.marginBottom = P(6);
            Lbl(uc, "km/h", P(22), K.CyanMid, true);
            _bSub = Lbl(uc, "STOPPED", P(13), K.White, false);
            var right = Col(box);
            right.style.paddingRight = P(16); right.style.paddingTop = P(10); right.style.paddingBottom = P(8);
            right.style.justifyContent = Justify.SpaceBetween; right.style.alignItems = Align.FlexEnd;
            var hl = Lbl(right, "HEADING", P(12), K.Label, false); hl.style.unityTextAlign = TextAnchor.MiddleRight;
            _bHeading = Lbl(right, "--", P(22), K.White, true); _bHeading.style.unityTextAlign = TextAnchor.MiddleRight;
            _bBoost = Lbl(right, "BOOST  OFF", P(13), K.Label, false); _bBoost.style.unityTextAlign = TextAnchor.MiddleRight;

            Section(root, "ATTITUDE  /  CHARGE", "RIG");
            var chips = Row(root, P(60));
            chips.style.marginBottom = P(8);
            _bPitch = Chip(chips, "PITCH", "+0.0\u00b0", K.White, false);
            _bRoll = Chip(chips, "ROLL", "+0.0\u00b0", K.White, true);
            _bCharge = Chip(chips, "BOOST CHARGE", "100%", K.Cyan, true);

            _bThrPct = Section(root, "THROTTLE  /  OUTPUT", "0%");
            _bThrFill = BarWithTicks(root);

            Section(root, "DRIVE GAUGES", "GH-01");
            var gauges = Row(root);
            gauges.style.flexGrow = 1; gauges.style.marginBottom = P(4);
            _bGThr = new ArcGauge("THR", K.Cyan); gauges.Add(_bGThr);
            _bGFuel = new ArcGauge("FUEL", K.Green); gauges.Add(_bGFuel);
            _bGBoost = new ArcGauge("BOOST", K.Yellow); gauges.Add(_bGBoost);
            _bFoot = Lbl(root, "", P(11), K.Label, false);
            _bFoot.style.unityTextAlign = TextAnchor.MiddleCenter;
        }

        static Label Chip(VisualElement parent, string key, string value, Color valueColor, bool gap)
        {
            var c = Div(parent);
            c.style.flexGrow = 1; c.style.flexBasis = 0; c.style.backgroundColor = K.BgDeep; Border(c, K.Grid, 1);
            c.style.justifyContent = Justify.SpaceBetween; c.style.paddingLeft = P(14); c.style.paddingTop = P(8); c.style.paddingBottom = P(6);
            if (gap) c.style.marginLeft = P(6);
            Lbl(c, key, P(11), K.Label, false);
            return Lbl(c, value, P(28), valueColor, false);
        }

        void UpdateB()
        {
            if (_bSpeed == null) return;
            bool driving = _rover.IsDriving;
            float kph = _rover.SpeedKph;
            int kphInt = Mathf.RoundToInt(kph);
            bool boosting = driving && _rover.Boost01 < _prevBoost - 0.0005f;
            _prevBoost = _rover.Boost01;
            var dir = RoverDirector.Instance;
            float fuel01 = dir != null ? Mathf.Clamp01(dir.Fuel01) : 0f;
            bool empty = dir != null && fuel01 <= 0.001f;

            string status = !driving ? "PARKED  \u00b7  CONSOLE ONLINE" : empty ? "FUEL EMPTY" : boosting ? "SURFACE DRIVE  \u00b7  BOOST" : "SURFACE DRIVE  \u00b7  NOMINAL";
            Txt(_bStatus, status); TxtColor(_bStatus, empty ? K.Orange : K.Green);

            Txt(_bSpeed, kphInt.ToString());
            Txt(_bSub, kphInt < 1 ? "STOPPED" : boosting ? "BOOST" : "CRUISE");
            Txt(_bHeading, _rover.HeadingDeg.ToString("000.0") + "\u00b0");
            Txt(_bBoost, boosting ? "BOOST  ON" : "BOOST  OFF");
            TxtColor(_bBoost, boosting ? K.Yellow : K.Label);

            _rover.GetAttitude(out float pitch, out float roll);
            Txt(_bPitch, Signed(pitch)); Txt(_bRoll, Signed(roll));
            Txt(_bCharge, Mathf.RoundToInt(_rover.Boost01 * 100f) + "%");

            float thr = _rover.Throttle01;
            SetWidthPct(_bThrFill, thr * 100f);
            Txt(_bThrPct, Mathf.RoundToInt(thr * 100f) + "%");
            _bGThr.Set(thr); _bGFuel.Set(fuel01); _bGBoost.Set(_rover.Boost01);

            string cap = Mathf.RoundToInt(_rover.maxSpeed * 3.6f) + " km/h  (boost " + Mathf.RoundToInt(_rover.boostSpeed * 3.6f) + ")";
            string fuelTxt = dir != null ? Mathf.RoundToInt(dir.Fuel) + " / " + Mathf.RoundToInt(dir.FuelCapacity) : "--";
            Txt(_bFoot, "FUEL  " + fuelTxt + "     \u00b7     CAP  " + cap + "     \u00b7     MASS  " + Mathf.RoundToInt(_rover.mass) + " kg     \u00b7     STEER  " + Mathf.RoundToInt(_rover.maxSteer) + "\u00b0");
        }

        static string Signed(float deg)
        {
            int tenth = Mathf.RoundToInt(deg * 10f);
            return (tenth >= 0 ? "+" : "\u2212") + (Mathf.Abs(tenth) / 10f).ToString("0.0") + "\u00b0";
        }

        // ================================================================== SCREEN C: MAP / LOCAL (frame now, 3D wire view drops into the slot)
        Label _cStatus, _cRight;
        string _cBodyLabel = "";

        void BuildC(VisualElement root)
        {
            StyleRoot(root);
            Header(root, "GH-01  GRASSHOPPER", "MAP  /  LOCAL");
            _cStatus = StatusBar(root, K.StatusBlue, "HEADING UP", out _);
            _cRight = Section(root, "NEAR FIELD", "HDG --");
            // The map slot: a 3D wire-terrain view (heading up, tilted) is planned and waits for sign-off on its mockup.
            // It will fill this element (a small camera -> RT, or a mesh painter) without changing the frame around it.
            var slot = Div(root);
            slot.style.flexGrow = 1; slot.style.backgroundColor = K.BgDeep; Border(slot, K.Grid, 1);
            slot.style.alignItems = Align.Center; slot.style.justifyContent = Justify.Center;
            slot.style.marginBottom = P(8);
            Lbl(slot, "LOCAL MAP LINK STANDBY", P(15), K.Label, false);
            var lg = Row(root, P(60));
            LegendInto(lg);
        }

        void UpdateC()
        {
            if (_cStatus == null) return;
            ResolveBody();
            Txt(_cStatus, "HEADING UP  \u00b7  " + Mathf.RoundToInt(localRangeMeters * 2f) + " m  \u00b7  " + _cBodyLabel);
            Txt(_cRight, "HDG " + _rover.HeadingDeg.ToString("000.0") + "\u00b0");
        }

        // ================================================================== SCREEN D: MAP / REGION
        Label _dStatus, _dRight;
        RegionMap _dMap;

        void BuildD(VisualElement root)
        {
            StyleRoot(root);
            Header(root, "GH-01  GRASSHOPPER", "MAP  /  REGION");
            _dStatus = StatusBar(root, K.StatusBlue, "NORTH UP  \u00b7  LANDING REGION", out _);
            _dRight = Section(root, "SURFACE CHART", "--");
            _dMap = new RegionMap();
            _dMap.style.flexGrow = 1; _dMap.style.marginBottom = P(8);
            root.Add(_dMap);
            var lg = Row(root, P(60));
            LegendInto(lg);
        }

        void UpdateD()
        {
            if (_dMap == null) return;
            ResolveBody();
            GatherPois();
            var rover = new Vector2(_rover.transform.position.x, _rover.transform.position.z);
            bool relief = _body != null && _body.surfaceMap != null && _body.surfaceMapRect.width >= 10f;
            Rect rect = relief ? _body.surfaceMapRect : new Rect(rover.x - regionFallbackSpanMeters * 0.5f, rover.y - regionFallbackSpanMeters * 0.5f, regionFallbackSpanMeters, regionFallbackSpanMeters);
            _dMap.SetData(relief ? _body.surfaceMap : null, rect, rover, _rover.HeadingDeg, _pois, reliefBrightness, markerScale);
            Txt(_dStatus, "NORTH UP  \u00b7  LANDING REGION  \u00b7  " + _cBodyLabel);
            Txt(_dRight, FormatSpan(rect.width));
        }

        static string FormatSpan(float m) => m >= 1000f ? (m / 1000f).ToString(m >= 10000f ? "0" : "0.#") + " km" : Mathf.RoundToInt(m) + " m";

        // ------------------------------------------------------------------ shared map data
        void ResolveBody()
        {
            string scene = SceneManager.GetActiveScene().name;
            if (scene == _bodyScene && _body != null) return;
            _bodyScene = scene;
            var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
            _body = x != null && x.Galaxy != null ? x.Galaxy.FindBodyByScene(scene) : null;
            _cBodyLabel = _body != null ? _body.displayName.ToUpperInvariant() : "SURFACE";
        }

        void GatherPois()
        {
            _pois.Clear();
            var session = XenoarchRuntime.Session;
            if (session == null || _body == null) return;
            var x = session.Exploration;
            foreach (var k in KnownSites.OnBody(x, _body.Id))
                _pois.Add(new Poi { xz = k.Map, kind = PoiKind.Site, label = k.Label(), dim = k.Cleared });
            var vdir = DMI.Xenoarch.Valuables.ValuableSiteDirector.Instance;
            if (vdir != null && session.Valuables != null)
                foreach (var v in vdir.Sites)
                    if (session.Valuables.IsRevealed(v.id) && !session.Valuables.IsCollected(v.id))
                        _pois.Add(new Poi { xz = new Vector2(v.position.x, v.position.z), kind = PoiKind.Cache, label = "Cache" });
            if (session.Waypoints != null)
                foreach (var w in session.Waypoints.OnBody(_body.Id))
                    _pois.Add(new Poi { xz = w.Xz, kind = PoiKind.Waypoint, label = w.name });
            if (_body.hasBaseLanding)
                _pois.Add(new Poi { xz = new Vector2(_body.baseLanding.x, _body.baseLanding.z), kind = PoiKind.Base, label = "Base" });
            var shuttle = ShuttleDirector.Instance != null ? ShuttleDirector.Instance.Shuttle : null;
            if (shuttle != null)
                _pois.Add(new Poi { xz = new Vector2(shuttle.transform.position.x, shuttle.transform.position.z), kind = PoiKind.Shuttle, label = "Shuttle" });
        }

        static void LegendInto(VisualElement row)
        {
            row.style.flexWrap = Wrap.Wrap; row.style.height = StyleKeyword.Auto; row.style.alignContent = Align.FlexStart;
            LegendItem(row, K.Cyan, "ROVER");
            LegendItem(row, K.SiteRed, "DIG SITE");
            LegendItem(row, K.Landing, "SHUTTLE / LZ");
            LegendItem(row, K.Amber, "WAYPOINT");
            LegendItem(row, K.Yellow, "CACHE");
            LegendItem(row, K.CyanMid, "BASE");
        }

        static void LegendItem(VisualElement row, Color dot, string text)
        {
            var it = Row(row);
            it.style.alignItems = Align.Center; it.style.marginRight = P(14); it.style.marginBottom = P(4);
            var d = Div(it); d.style.width = P(7); d.style.height = P(7); d.style.backgroundColor = dot; d.style.marginRight = P(6);
            d.style.borderTopLeftRadius = d.style.borderTopRightRadius = d.style.borderBottomLeftRadius = d.style.borderBottomRightRadius = P(4);
            Lbl(it, text, P(11), K.Label, false);
        }

        // ------------------------------------------------------------------ region map element
        sealed class RegionMap : VisualElement
        {
            readonly VisualElement _ground;
            readonly VisualElement _overlay;
            readonly List<Label> _labels = new List<Label>(24);
            readonly Label _scaleLbl;
            readonly Label[] _compass = new Label[4];
            Rect _world;
            Vector2 _rover;
            float _heading, _ms = 1f;
            readonly List<Poi> _poi = new List<Poi>(32);
            bool _has, _hasRelief;
            // layout cache (map -> px)
            Vector2 _origin, _center; float _scale;
            float _barPx;

            public RegionMap()
            {
                pickingMode = PickingMode.Ignore;
                style.backgroundColor = K.BgDeep; Border(this, K.Grid, 1);
                style.overflow = Overflow.Hidden;
                _ground = new VisualElement { pickingMode = PickingMode.Ignore };
                _ground.style.position = Position.Absolute;
                _ground.style.display = DisplayStyle.None;
                _ground.style.backgroundSize = new BackgroundSize(Length.Percent(100f), Length.Percent(100f));
                Add(_ground);
                _overlay = new VisualElement { pickingMode = PickingMode.Ignore };
                _overlay.style.position = Position.Absolute; _overlay.style.left = 0; _overlay.style.right = 0; _overlay.style.top = 0; _overlay.style.bottom = 0;
                _overlay.generateVisualContent += Paint;
                Add(_overlay);
                _scaleLbl = Lbl(_overlay, "", P(11), K.White, false);
                _scaleLbl.style.position = Position.Absolute;
                string[] cn = { "N", "E", "S", "W" };
                for (int i = 0; i < 4; i++)
                {
                    _compass[i] = Lbl(_overlay, cn[i], P(10), i == 0 ? K.Yellow : K.Label, i == 0);
                    _compass[i].style.position = Position.Absolute; _compass[i].style.width = 18; _compass[i].style.unityTextAlign = TextAnchor.MiddleCenter;
                }
                RegisterCallback<GeometryChangedEvent>(_ => { if (_has) Relayout(); });
            }

            public void SetData(Texture2D relief, Rect world, Vector2 rover, float headingDeg, List<Poi> pois, float brightness, float markerScale)
            {
                _world = world; _rover = rover; _heading = headingDeg; _ms = markerScale;
                _poi.Clear(); _poi.AddRange(pois);
                _has = true;
                _hasRelief = relief != null;
                if (relief != null)
                {
                    _ground.style.display = DisplayStyle.Flex;
                    _ground.style.backgroundImage = new StyleBackground(relief);
                    float b = Mathf.Clamp(brightness, 0.2f, 3f) * 0.8f;
                    _ground.style.unityBackgroundImageTintColor = new Color(Mathf.Min(1f, 0.55f * b), Mathf.Min(1f, 0.85f * b), Mathf.Min(1f, 1f * b), 1f);
                }
                else _ground.style.display = DisplayStyle.None;
                Relayout();
            }

            static float NiceLength(float m)
            {
                if (m <= 0f) return 1f;
                float pow = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(m)));
                float n = m / pow;
                float nice = n < 1.5f ? 1f : n < 3.5f ? 2f : n < 7.5f ? 5f : 10f;
                return nice * pow;
            }

            Vector2 ToPx(Vector2 w) => new Vector2(_origin.x + (w.x - _center.x) * _scale, _origin.y - (w.y - _center.y) * _scale);

            void Relayout()
            {
                var r = contentRect;
                if (r.width < 8f || r.height < 8f) return;
                bool relief = _hasRelief;
                _origin = new Vector2(r.width * 0.5f, r.height * 0.5f);
                if (relief)
                {
                    _scale = Mathf.Min(r.width / _world.width, r.height / _world.height);
                    _center = _world.center;
                    _ground.style.left = _origin.x - _world.width * 0.5f * _scale;
                    _ground.style.top = _origin.y - _world.height * 0.5f * _scale;
                    _ground.style.width = _world.width * _scale;
                    _ground.style.height = _world.height * _scale;
                }
                else
                {
                    _scale = Mathf.Min(r.width, r.height) / Mathf.Max(1f, _world.width);
                    _center = _rover;
                }
                float meters = NiceLength(r.width * 0.2f / _scale);
                _barPx = meters * _scale;
                float sx = 16f, sy = r.height - 22f;
                _scaleLbl.text = FormatSpan(meters);
                _scaleLbl.style.left = sx; _scaleLbl.style.top = sy - P(11) - 8f; _scaleLbl.style.width = _barPx;
                _scaleLbl.style.unityTextAlign = TextAnchor.MiddleCenter;
                // compass N / E / S / W at the top-right
                float ccx = r.width - 40f, ccy = 40f, cr = 28f - 9f;
                _compass[0].style.left = ccx - 9f; _compass[0].style.top = ccy - cr - 9f;
                _compass[1].style.left = ccx + cr - 9f; _compass[1].style.top = ccy - 9f;
                _compass[2].style.left = ccx - 9f; _compass[2].style.top = ccy + cr - 9f;
                _compass[3].style.left = ccx - cr - 9f; _compass[3].style.top = ccy - 9f;

                // marker labels
                int used = 0;
                for (int i = 0; i < _poi.Count && used < 24; i++)
                {
                    var p = _poi[i];
                    if (string.IsNullOrEmpty(p.label)) continue;
                    var px = ToPx(p.xz);
                    if (px.x < -30f || px.y < -30f || px.x > r.width + 30f || px.y > r.height + 30f) continue;
                    Label l;
                    if (used < _labels.Count) l = _labels[used];
                    else
                    {
                        l = Lbl(_overlay, "", P(12), K.White, false);
                        l.style.position = Position.Absolute; l.style.width = 160f; l.style.unityTextAlign = TextAnchor.UpperCenter;
                        _labels.Add(l);
                    }
                    used++;
                    l.style.display = DisplayStyle.Flex;
                    if (l.text != p.label) l.text = p.label;
                    l.style.color = p.kind == PoiKind.Site ? (p.dim ? K.Label : K.SiteRed) : K.White;
                    l.style.left = px.x - 80f; l.style.top = px.y + 20f * _ms;
                }
                for (int i = used; i < _labels.Count; i++) _labels[i].style.display = DisplayStyle.None;
                _overlay.MarkDirtyRepaint();
            }

            void Paint(MeshGenerationContext ctx)
            {
                var r = contentRect;
                if (!_has || r.width < 8f || r.height < 8f) return;
                var p = ctx.painter2D;
                p.lineCap = LineCap.Butt;
                // grid every nice step (about 6 columns)
                float step = NiceLength(r.width / 6f / _scale);
                float x0 = _center.x + (0f - _origin.x) / _scale, x1 = _center.x + (r.width - _origin.x) / _scale;
                float z1 = _center.y + _origin.y / _scale, z0 = _center.y - (r.height - _origin.y) / _scale;
                p.lineWidth = 1f; p.strokeColor = A(K.Grid, 0.55f);
                for (float gx = Mathf.Ceil(x0 / step) * step; gx <= x1; gx += step)
                { float px = ToPx(new Vector2(gx, 0f)).x; Line(p, new Vector2(px, 0f), new Vector2(px, r.height)); p.Stroke(); }
                for (float gz = Mathf.Ceil(z0 / step) * step; gz <= z1; gz += step)
                { float py = ToPx(new Vector2(0f, gz)).y; Line(p, new Vector2(0f, py), new Vector2(r.width, py)); p.Stroke(); }

                // scale bar
                float sx = 16f, sy = r.height - 22f;
                p.lineWidth = 2f; p.strokeColor = K.White;
                Line(p, new Vector2(sx, sy), new Vector2(sx + _barPx, sy)); p.Stroke();
                Line(p, new Vector2(sx, sy - 4f), new Vector2(sx, sy + 4f)); p.Stroke();
                Line(p, new Vector2(sx + _barPx, sy - 4f), new Vector2(sx + _barPx, sy + 4f)); p.Stroke();
                // compass ring
                p.lineWidth = 1f; p.strokeColor = K.CyanDim;
                CirclePath(p, r.width - 40f, 40f, 28f, 36); p.Stroke();

                // glow under bright markers
                for (int i = 0; i < _poi.Count; i++)
                {
                    var q = ToPx(_poi[i].xz);
                    if (q.x < -30f || q.y < -30f || q.x > r.width + 30f || q.y > r.height + 30f) continue;
                    Color g = MarkerColor(_poi[i].kind);
                    p.fillColor = A(g, 0.14f); CirclePath(p, q.x, q.y, 20f * _ms, 24); p.Fill();
                    p.fillColor = A(g, 0.22f); CirclePath(p, q.x, q.y, 13f * _ms, 20); p.Fill();
                }
                for (int i = 0; i < _poi.Count; i++)
                {
                    var q = ToPx(_poi[i].xz);
                    if (q.x < -30f || q.y < -30f || q.x > r.width + 30f || q.y > r.height + 30f) continue;
                    DrawMarker(p, q, _poi[i].kind, _poi[i].dim, _ms);
                }
                // rover (north-up chart: arrow rotates with heading)
                var rp = ToPx(_rover);
                p.fillColor = A(K.Cyan, 0.35f); CirclePath(p, rp.x, rp.y, 18f * _ms, 24); p.Fill();
                float ah = _heading * Mathf.Deg2Rad;
                var f = new Vector2(Mathf.Sin(ah), -Mathf.Cos(ah));
                var rt = new Vector2(-f.y, f.x);
                float sz = 18f * _ms;
                var tip = rp + f * sz;
                var l2 = rp - f * sz * 0.7f - rt * sz * 0.65f;
                var r2 = rp - f * sz * 0.7f + rt * sz * 0.65f;
                Poly(p, tip, l2, rp, r2);
                p.fillColor = K.Cyan; p.Fill();
                p.lineWidth = 1f; p.strokeColor = K.White; p.Stroke();
            }

            static Color MarkerColor(PoiKind k)
            {
                switch (k)
                {
                    case PoiKind.Site: return K.SiteRed;
                    case PoiKind.Shuttle: return K.Landing;
                    case PoiKind.Waypoint: return K.Amber;
                    case PoiKind.Cache: return K.Yellow;
                    default: return K.CyanMid;
                }
            }

            static void DrawMarker(Painter2D p, Vector2 q, PoiKind kind, bool dim, float m)
            {
                var c = MarkerColor(kind);
                if (dim) c = A(c, 0.5f);
                p.lineCap = LineCap.Butt;
                switch (kind)
                {
                    case PoiKind.Site:
                        p.lineWidth = 2f; p.strokeColor = c;
                        CirclePath(p, q.x, q.y, 11f * m, 24); p.Stroke();
                        p.fillColor = c; CirclePath(p, q.x, q.y, 4f * m, 12); p.Fill();
                        Line(p, q + new Vector2(-16f, 0f) * m, q + new Vector2(-11f, 0f) * m); p.Stroke();
                        Line(p, q + new Vector2(11f, 0f) * m, q + new Vector2(16f, 0f) * m); p.Stroke();
                        Line(p, q + new Vector2(0f, -16f) * m, q + new Vector2(0f, -11f) * m); p.Stroke();
                        Line(p, q + new Vector2(0f, 11f) * m, q + new Vector2(0f, 16f) * m); p.Stroke();
                        break;
                    case PoiKind.Shuttle:
                        Poly(p, q + new Vector2(0f, -10f) * m, q + new Vector2(8f, 8f) * m, q + new Vector2(-8f, 8f) * m);
                        p.fillColor = c; p.Fill(); p.lineWidth = 1f; p.strokeColor = K.White; p.Stroke();
                        break;
                    case PoiKind.Waypoint:
                        Poly(p, q + new Vector2(0f, -8f) * m, q + new Vector2(8f, 0f) * m, q + new Vector2(0f, 8f) * m, q + new Vector2(-8f, 0f) * m);
                        p.fillColor = c; p.Fill(); p.lineWidth = 1f; p.strokeColor = K.White; p.Stroke();
                        break;
                    case PoiKind.Cache:
                    {
                        var pts = new Vector2[8];
                        for (int i = 0; i < 8; i++)
                        {
                            float ang = (-90f + i * 45f) * Mathf.Deg2Rad;
                            float rr = (i % 2 == 0 ? 9f : 3.5f) * m;
                            pts[i] = q + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * rr;
                        }
                        Poly(p, pts);
                        p.fillColor = c; p.Fill(); p.lineWidth = 1f; p.strokeColor = K.White; p.Stroke();
                        break;
                    }
                    default:
                        Poly(p, q + new Vector2(-7f, -7f) * m, q + new Vector2(7f, -7f) * m, q + new Vector2(7f, 7f) * m, q + new Vector2(-7f, 7f) * m);
                        p.fillColor = c; p.Fill(); p.lineWidth = 1f; p.strokeColor = K.White; p.Stroke();
                        break;
                }
            }
        }
    }
}
