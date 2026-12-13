using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// Interactive 3D map (system and galaxy maps): orthographic view that orbits a focus point, free in all directions.
    /// LMB drag is an arcball on all 3 axes: near the centre it tilts/turns about the view's own axes (no clamps, no
    /// gimbal flip: over the top and underneath), and toward the edge circular motion rolls; Shift+LMB or Q/E = pure
    /// roll. RMB/MMB drag pans in screen space along the rotated view (any direction); Ctrl+RMB/MMB moves the focus in depth. Wheel zooms smoothly toward the cursor over a wide
    /// range; double-click a body to fly the focus to it and orbit around it; click selects. View state lives in
    /// <see cref="ViewState"/> so it survives terminal rebuilds.
    /// </summary>
    public sealed class MapView3D : VisualElement
    {
        public sealed class ViewState
        {
            [Tooltip("Tilt used by Reset (90 = top-down).")] public float pitch = 60f;
            public float yaw;
            public float zoom = 1f;
            /// <summary>World point at the view centre (the orbit pivot).</summary>
            public Vector3 focus;
            Quaternion _cam; bool _hasCam;
            /// <summary>Camera orientation (view looks along its forward; up is screen up).</summary>
            public Quaternion Cam { get { if (!_hasCam) { _cam = DefaultCam(yaw, pitch); _hasCam = true; } return _cam; } set { _cam = Normalize(value); _hasCam = true; } }
            internal float targetZoom = -1f; internal Vector2 zoomAnchor; internal bool focusAnim; internal Vector3 focusTarget;
            public void Reset() { zoom = 1f; targetZoom = -1f; focus = Vector3.zero; focusAnim = false; _hasCam = false; }
        }

        public static Quaternion DefaultCam(float yaw, float pitch) => Quaternion.Euler(pitch, -yaw, 0f);
        static Quaternion Normalize(Quaternion q) { float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w); return m < 1e-6f ? Quaternion.identity : new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m); }

        public struct Item { public string id, label; public Vector3 pos; public Color color; public float size; public bool selected, here, dim, alwaysLabel; public int labelPriority; }
        public struct Ring { public Vector3 centre; public float radius; public Color color; }
        public struct Line { public Vector3 a, b; public Color color; }

        public readonly List<Item> Items = new List<Item>();
        public readonly List<Ring> Rings = new List<Ring>();
        public readonly List<Line> Lines = new List<Line>();
        public float Extent = 1f;
        /// <summary>mapbounds: system maps stay centred on the star (no pan, zoom about the centre, no double-click focus flights).</summary>
        public bool LockCenter;
        /// <summary>mapbounds: galaxy maps can't zoom out past the fitted view, and pan is clamped so the galaxy stays in view.</summary>
        public bool ClampGalaxyView;
        /// <summary>Keep the system's central star within the viewport while allowing pan and zoom.</summary>
        public bool ClampSystemView;
        public ViewState State;
        /// <summary>Decorative 3D galaxy; star-system positions and interactions remain independent.</summary>
        public bool GalaxyBackdrop;
        public Vector3 GalaxyCenter;
        public float GalaxyRadius = 30f;
        struct GalaxyParticle { public Vector3 position; public float brightness; public bool cloud; }
        static GalaxyParticle[] _galaxyParticles;
        struct GalaxyCloud { public Vector3 position; public float size, brightness; public bool warm, core; }
        struct CloudProjection { public Vector2 position; public float depth, radius; public Color32 tint; }
        static GalaxyCloud[] _galaxyClouds;
        static Texture2D _galaxyCloudTexture;
        readonly List<CloudProjection> _cloudProjection = new List<CloudProjection>(640);
        float _lastInteraction, _lastAnimation;
        /// <summary>Player ship marker. When AtLocation, a compact chevron/arc is drawn beside the body instead of the full icon.</summary>
        public bool HasShip, ShipAtLocation;
        public Vector3 ShipPos, ShipAnchor;
        public float ShipHeading;
        public Color ShipColor = XenoarchPalette.Primary;
        public float ShipAnchorRadius = 6f;
        public string ShipLabel = "SHIP";
        /// <summary>t783 (ZEN-91): the official plotted course. Drawn from the live ship marker (or <see cref="CourseFrom"/>
        /// when no ship is on this map) to <see cref="CourseTo"/>; the start follows the ship on every RefreshShip.</summary>
        public bool HasCourse;
        public Vector3 CourseFrom, CourseTo;
        public Color CourseColor = XenoarchPalette.Primary;
        Vector3 _courseStart;

        public void SetCourse(Vector3 from, Vector3 to, Color color)
        {
            HasCourse = true; CourseFrom = from; CourseTo = to; CourseColor = color;
            _courseStart = CourseStart();
        }

        public void ClearCourse() { HasCourse = false; }

        Vector3 CourseStart() => HasShip ? (ShipAtLocation ? ShipAnchor : ShipPos) : CourseFrom;
        public event Action<string> Clicked;
        /// <summary>Raised after a double-click focused a body.</summary>
        public event Action<string> Focused;

        readonly List<Label> _labels = new List<Label>();
        Vector2 _downPos, _lastPos; int _button = -1; bool _dragged; bool _shift, _ctrl;
        int _hover = -1; // index into Items of the body under the pointer (hover highlight + label)
        // Static: the terminal rebuilds the map on the first click, so a per-instance record would miss the second one.
        static string _lastClickId; static float _lastClickTime;

        public const float MinZoom = 0.05f, MaxZoom = 400f;

        public MapView3D(ViewState state)
        {
            State = state ?? new ViewState();
            AddToClassList("xa-term__map");
            style.overflow = Overflow.Hidden;
            pickingMode = PickingMode.Position;
            focusable = true;
            generateVisualContent += Draw;
            RegisterCallback<GeometryChangedEvent>(_ => Relayout());
            RegisterCallback<PointerDownEvent>(OnDown);
            RegisterCallback<PointerMoveEvent>(OnMove);
            RegisterCallback<PointerUpEvent>(OnUp);
            RegisterCallback<PointerEnterEvent>(_ => { _lastInteraction = Time.realtimeSinceStartup; });
            RegisterCallback<PointerLeaveEvent>(_ => { _lastInteraction = Time.realtimeSinceStartup; SetHover(-1); });
            RegisterCallback<WheelEvent>(OnWheel);
            RegisterCallback<KeyDownEvent>(OnKey);
            RegisterCallback<ContextClickEvent>(e => e.StopPropagation());
            schedule.Execute(Animate).Every(16);
        }

        /// <summary>Orthographic projection for a camera at (yaw, pitch) (90 = top-down, 0 = edge-on). Returns the UI offset
        /// from the view centre in map units (y down) and a depth (larger = nearer the viewer).</summary>
        public static Vector2 Project(Vector3 p, float yaw, float pitch, out float depth) => Project(p, DefaultCam(yaw, pitch), out depth);

        public static Vector2 Project(Vector3 p, Quaternion cam, out float depth)
        {
            var v = Quaternion.Inverse(cam) * p;
            depth = -v.z;
            return new Vector2(v.x, -v.y);
        }

        float ScaleFor(float zoom) => Mathf.Min(contentRect.width, contentRect.height) * 0.46f / Mathf.Max(0.0001f, Extent) * zoom;
        float Scale => ScaleFor(State.zoom);
        // mapbounds: the galaxy view fitted at zoom 1 shows GalaxyRadius * 1.4 as its extent; never zoom out past that fit.
        float MinZoomNow => ClampGalaxyView ? Mathf.Max(MinZoom, Extent / (Mathf.Max(1f, GalaxyRadius) * 1.4f)) : MinZoom;
        internal const float GalaxyBoundsScale = 1.1f;   // backdrop clouds reach ~1.05 x GalaxyRadius

        /// <summary>mapbounds: apply the system-map centring / galaxy zoom and pan limits. Returns true if the view changed.</summary>
        public bool ConstrainView()
        {
            if (State == null) return false;
            bool changed = false;
            if (LockCenter)
            {
                if (State.focus != Vector3.zero || State.focusAnim) { State.focus = Vector3.zero; State.focusAnim = false; changed = true; }
                return changed;
            }
            if (ClampSystemView)
            {
                var bounds = contentRect;
                if (float.IsNaN(bounds.width) || bounds.width < 4f || bounds.height < 4f) return changed;
                var star = ToScreen(Vector3.zero, out _);
                float marginX = Mathf.Min(48f, bounds.width * 0.25f);
                float marginY = Mathf.Min(48f, bounds.height * 0.25f);
                var constrained = new Vector2(Mathf.Clamp(star.x, bounds.xMin + marginX, bounds.xMax - marginX),
                    Mathf.Clamp(star.y, bounds.yMin + marginY, bounds.yMax - marginY));
                var delta = constrained - star;
                if (delta.sqrMagnitude > 0.01f)
                {
                    var adjustment = State.Cam * new Vector3(delta.x, -delta.y, 0f) / Mathf.Max(1e-6f, Scale);
                    State.focus -= adjustment;
                    if (State.focusAnim) State.focusTarget -= adjustment;
                    changed = true;
                }
                return changed;
            }
            if (!ClampGalaxyView) return false;
            float minZ = MinZoomNow;
            if (State.zoom < minZ) { State.zoom = minZ; changed = true; }
            if (State.targetZoom > 0f && State.targetZoom < minZ) { State.targetZoom = minZ; changed = true; }
            var r = contentRect;
            if (float.IsNaN(r.width) || r.width < 4f || r.height < 4f) return changed;
            var c = ToScreen(GalaxyCenter, out _);
            float rad = Scale * GalaxyRadius * GalaxyBoundsScale;
            float nx = ClampAxis(c.x, r.xMin, r.xMax, rad), ny = ClampAxis(c.y, r.yMin, r.yMax, rad);
            var shift = new Vector2(nx - c.x, ny - c.y);
            if (shift.sqrMagnitude > 0.01f)
            {
                State.focus -= State.Cam * new Vector3(shift.x, -shift.y, 0f) / Mathf.Max(1e-6f, Scale);
                if (State.focusAnim) State.focusTarget -= State.Cam * new Vector3(shift.x, -shift.y, 0f) / Mathf.Max(1e-6f, Scale);
                changed = true;
            }
            return changed;
        }

        // Galaxy bigger than the view on this axis: the view stays inside it. Otherwise: the galaxy stays inside the view.
        static float ClampAxis(float v, float min, float max, float rad)
        {
            float size = max - min;
            if (2f * rad >= size) return Mathf.Clamp(v, max - rad, min + rad);
            float m = Mathf.Min(rad, size * 0.5f);
            return Mathf.Clamp(v, min + m, max - m);
        }
        Vector2 Centre => contentRect.center;
        public Vector2 ToScreen(Vector3 p, out float depth) => Centre + Project(p - State.focus, State.Cam, out depth) * Scale;

        /// <summary>World point under a UI position, on the plane through the focus facing the viewer.</summary>
        Vector3 ScreenToWorld(Vector2 local, float zoom)
        {
            var m = (local - Centre) / Mathf.Max(1e-6f, ScaleFor(zoom));
            return State.focus + State.Cam * new Vector3(m.x, -m.y, 0f);
        }

        public void Rebuild() { ConstrainView(); Relayout(); MarkDirtyRepaint(); }

        void Relayout()
        {
            if (float.IsNaN(contentRect.width) || contentRect.width < 4f) return;
            _places.Clear();
            int li = 0;
            for (int ii = 0; ii < Items.Count; ii++)
            {
                var it = Items[ii];
                bool hov = ii == _hover;
                if (string.IsNullOrEmpty(it.label)) continue;
                if (!(hov || it.alwaysLabel || it.selected || it.here || State.zoom >= 1.6f)) continue;
                if (li >= _labels.Count)
                {
                    var l = new Label { pickingMode = PickingMode.Ignore };
                    l.AddToClassList("xa-map-label");
                    l.style.position = Position.Absolute;
                    l.style.fontSize = 10f;
                    l.style.unityTextAlign = TextAnchor.MiddleLeft;
                    l.style.overflow = Overflow.Visible;
                    _labels.Add(l); Add(l);
                }
                var lbl = _labels[li++];
                var p = ToScreen(it.pos, out float depth);
                bool onScreen = contentRect.Contains(p) && !float.IsNaN(p.x) && (GalaxyBackdrop || depth >= -0.001f);
                lbl.text = (it.here ? "> " : "") + it.label;
                lbl.style.position = Position.Absolute;
                lbl.style.fontSize = 10f;
                float ox = Mathf.Max(5f, it.size * 0.5f + 5f);
                lbl.style.left = p.x + ox;
                lbl.style.top = p.y - 7f;
                lbl.style.color = hov ? XenoarchPalette.Highlight : it.here ? XenoarchPalette.Primary : it.selected ? XenoarchPalette.Highlight : XenoarchPalette.A(XenoarchPalette.Text, it.dim ? 0.45f : 0.85f);
                lbl.style.display = onScreen ? DisplayStyle.Flex : DisplayStyle.None;
                if (onScreen)
                {
                    int pri = (hov || it.selected || it.here) ? 1000 : it.labelPriority;
                    _places.Add(new LabelPlace { index = li - 1, item = ii, marker = p, offset = ox, depth = depth, priority = pri, text = lbl.text, hover = hov });
                }
            }
            for (int i = li; i < _labels.Count; i++) _labels[i].style.display = DisplayStyle.None;
            DeclutterLabels();
            PlaceYouLabel();
        }

        Label _youLab;
        void PlaceYouLabel()
        {
            if (_youLab == null)
            {
                _youLab = new Label { pickingMode = PickingMode.Ignore, text = "YOU" };
                _youLab.AddToClassList("xa-map-label");
                _youLab.style.position = Position.Absolute;
                _youLab.style.fontSize = 8f;
                _youLab.style.unityFontStyleAndWeight = FontStyle.Bold;
                _youLab.style.color = XenoarchPalette.Primary;
                Add(_youLab);
            }
            if (!HasShip) { _youLab.style.display = DisplayStyle.None; return; }
            var src = ShipAtLocation ? ShipAnchor : ShipPos;
            var s = ToScreen(src, out float depth);
            if (!contentRect.Contains(s) || (!GalaxyBackdrop && depth < -0.001f)) { _youLab.style.display = DisplayStyle.None; return; }
            _youLab.text = string.IsNullOrEmpty(ShipLabel) ? "SHIP" : ShipLabel;
            _youLab.style.color = ShipColor.a > 0.01f ? ShipColor : XenoarchPalette.Primary;
            _youLab.style.display = DisplayStyle.Flex;
            if (ShipAtLocation)
            {
                float rad = Mathf.Max(3f, ShipAnchorRadius);
                _youLab.style.left = s.x - (rad + 36f);
                _youLab.style.top = s.y - 8f;
            }
            else
            {
                _youLab.style.left = s.x + 12f;
                _youLab.style.top = s.y - 6f;
            }
        }

        struct LabelPlace { public int index, item, priority; public Vector2 marker; public float offset, depth; public string text; public bool hover; }
        readonly List<LabelPlace> _places = new List<LabelPlace>();

        void DeclutterLabels()
        {
            _places.Sort((a, b) => b.priority.CompareTo(a.priority));
            var kept = new List<Rect>();
            foreach (var pl in _places)
            {
                var lbl = _labels[pl.index];
                float w = Mathf.Max(12f, 10f * 0.56f * (pl.text != null ? pl.text.Length : 1) + 4f);
                var rect = new Rect(pl.marker.x + pl.offset - 1f, pl.marker.y - 8f, w, 14f);
                bool overlap = false;
                for (int k = 0; k < kept.Count; k++)
                    if (rect.Overlaps(kept[k])) { overlap = true; break; }
                bool force = pl.priority >= 1000;
                if (overlap && !force)
                    lbl.style.display = DisplayStyle.None;
                else
                    kept.Add(rect);
            }
        }

        static void EnsureGalaxyParticles()
        {
            if (_galaxyParticles != null) return;
            const int count = 760;
            var particles = new GalaxyParticle[count];
            var random = new System.Random(73219);
            float R() => (float)random.NextDouble();
            float Bell() => (R() + R() + R() + R() - 2f) * 1.1f;
            for (int i = 0; i < count; i++)
            {
                bool bulge = i < 140;
                float radius = bulge ? Mathf.Pow(R(), 0.65f) * 0.2f : Mathf.Lerp(0.12f, 1f, Mathf.Sqrt(R()));
                int arm = i % 4;
                float angle = arm * Mathf.PI * 0.5f + radius * 5.2f + Bell() * (bulge ? 2f : 0.32f);
                float height = Bell() * (bulge ? 0.12f * (1f - radius * 2f) : 0.035f + 0.035f * (1f - radius));
                particles[i] = new GalaxyParticle { position = new Vector3(Mathf.Cos(angle) * radius, height, Mathf.Sin(angle) * radius), brightness = 0.35f + R() * 0.65f, cloud = i >= count - 90 };
            }
            _galaxyParticles = particles;
        }

        static void EnsureGalaxyClouds()
        {
            if (_galaxyClouds != null) return;
            var rng = new System.Random(84107);
            float R() => (float)rng.NextDouble();
            float Bell() => R() + R() + R() + R() - 2f;
            var clouds = new GalaxyCloud[640];
            for (int i = 0; i < clouds.Length; i++)
            {
                bool core = i < 120;
                float radius = core ? Mathf.Pow(R(), 0.7f) * 0.21f : Mathf.Lerp(0.10f, 0.94f, Mathf.Sqrt(R()));
                float angle = (i % 4) * Mathf.PI * 0.5f + radius * 5.2f + Bell() * (core ? 2f : 0.19f);
                float height = Bell() * (core ? 0.105f : 0.027f + 0.023f * (1f - radius));
                clouds[i] = new GalaxyCloud
                {
                    position = new Vector3(Mathf.Cos(angle) * radius, height, Mathf.Sin(angle) * radius),
                    size = core ? 0.10f + R() * 0.13f : 0.075f + R() * 0.11f,
                    brightness = 0.4f + R() * 0.6f,
                    warm = core || R() < 0.24f,
                    core = core
                };
            }
            _galaxyClouds = clouds;
        }

        void DrawGalaxy(MeshGenerationContext ctx)
        {
            EnsureGalaxyParticles();
            EnsureGalaxyClouds();
            if (_galaxyCloudTexture == null) _galaxyCloudTexture = Resources.Load<Texture2D>("UI/GalaxyCloud");
            // Both the particles and the system markers use the same 3D projection. The galaxy is illustrative,
            // not a claim that the local light-year coordinates describe the entire Milky Way.
            if (_galaxyCloudTexture != null)
            {
                _cloudProjection.Clear();
                foreach (var cloud in _galaxyClouds)
                {
                    var pos = ToScreen(GalaxyCenter + cloud.position * GalaxyRadius, out float depth);
                    float radius = Scale * GalaxyRadius * cloud.size;
                    if (pos.x + radius < 0f || pos.y + radius < 0f || pos.x - radius > contentRect.width || pos.y - radius > contentRect.height) continue;
                    Color tint = cloud.core ? new Color(0.76f, 0.48f, 1f, 0.085f * cloud.brightness)
                        : cloud.warm ? new Color(1f, 0.69f, 0.44f, 0.085f * cloud.brightness) : new Color(0.63f, 0.76f, 1f, 0.065f * cloud.brightness);
                    _cloudProjection.Add(new CloudProjection { position = pos, depth = depth, radius = radius, tint = tint });
                }
                _cloudProjection.Sort((a, b) => a.depth.CompareTo(b.depth));
                if (_cloudProjection.Count > 0)
                {
                    var mesh = ctx.Allocate(_cloudProjection.Count * 4, _cloudProjection.Count * 6, _galaxyCloudTexture);
                    ushort offset = 0;
                    foreach (var cloud in _cloudProjection)
                    {
                        var p = cloud.position; float r = cloud.radius;
                        mesh.SetNextVertex(new Vertex { position = new Vector3(p.x - r, p.y - r, Vertex.nearZ), uv = new Vector2(0f, 1f), tint = cloud.tint });
                        mesh.SetNextVertex(new Vertex { position = new Vector3(p.x + r, p.y - r, Vertex.nearZ), uv = new Vector2(1f, 1f), tint = cloud.tint });
                        mesh.SetNextVertex(new Vertex { position = new Vector3(p.x + r, p.y + r, Vertex.nearZ), uv = new Vector2(1f, 0f), tint = cloud.tint });
                        mesh.SetNextVertex(new Vertex { position = new Vector3(p.x - r, p.y + r, Vertex.nearZ), uv = new Vector2(0f, 0f), tint = cloud.tint });
                        mesh.SetNextIndex(offset); mesh.SetNextIndex((ushort)(offset + 1)); mesh.SetNextIndex((ushort)(offset + 2));
                        mesh.SetNextIndex(offset); mesh.SetNextIndex((ushort)(offset + 2)); mesh.SetNextIndex((ushort)(offset + 3));
                        offset += 4;
                    }
                }
            }
            var painter = ctx.painter2D;
            foreach (var star in _galaxyParticles)
            {
                if (star.cloud) continue;
                Vector2 pos = ToScreen(GalaxyCenter + star.position * GalaxyRadius, out _);
                float radius = Mathf.Clamp(Scale * GalaxyRadius * 0.0025f * (0.65f + star.brightness), 0.5f, 3.2f);
                if (pos.x < -radius || pos.y < -radius || pos.x > contentRect.width + radius || pos.y > contentRect.height + radius) continue;
                painter.fillColor = Color.Lerp(new Color(0.62f, 0.70f, 0.84f, 0.12f), new Color(1f, 0.91f, 0.76f, 0.48f), star.brightness);
                painter.BeginPath(); painter.Arc(pos, radius, 0f, 360f); painter.Fill();
            }
        }

        void Draw(MeshGenerationContext ctx)
        {
            if (GalaxyBackdrop) DrawGalaxy(ctx);
            var p2 = ctx.painter2D;
            p2.lineWidth = 1f;
            foreach (var r in Rings)
            {
                p2.strokeColor = r.color; p2.BeginPath();
                const int seg = 72;
                for (int i = 0; i <= seg; i++)
                {
                    float a = i * Mathf.PI * 2f / seg;
                    var s = ToScreen(r.centre + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * r.radius, out _);
                    if (i == 0) p2.MoveTo(s); else p2.LineTo(s);
                }
                p2.Stroke();
            }
            foreach (var l in Lines)
            {
                p2.strokeColor = l.color; p2.BeginPath();
                p2.MoveTo(ToScreen(l.a, out _)); p2.LineTo(ToScreen(l.b, out _)); p2.Stroke();
            }
            if (HasCourse)
            {
                var c0 = HasShip ? _courseStart : CourseFrom;
                if ((CourseTo - c0).sqrMagnitude > 1e-10f)
                {
                    p2.lineWidth = 2f;
                    p2.strokeColor = CourseColor;
                    p2.BeginPath(); p2.MoveTo(ToScreen(c0, out _)); p2.LineTo(ToScreen(CourseTo, out _)); p2.Stroke();
                    p2.lineWidth = 1f;
                }
            }
            var order = new List<(float d, int i)>();
            for (int i = 0; i < Items.Count; i++) { ToScreen(Items[i].pos, out float d); order.Add((d, i)); }
            order.Sort((a, b) => a.d.CompareTo(b.d));
            foreach (var (_, i) in order)
            {
                var it = Items[i];
                var s = ToScreen(it.pos, out _);
                bool hov = i == _hover;
                float rad = Mathf.Max(2f, it.size * 0.5f) * (hov ? 1.35f : 1f);
                var baseCol = it.dim ? new Color(it.color.r * 0.5f, it.color.g * 0.5f, it.color.b * 0.55f, 0.8f) : it.color;
                p2.fillColor = hov ? Color.Lerp(baseCol, Color.white, 0.4f) : baseCol;
                p2.BeginPath(); p2.Arc(s, rad, 0f, 360f); p2.Fill();
                if (hov && !(it.selected || it.here))
                {
                    p2.lineWidth = 2f; p2.strokeColor = XenoarchPalette.A(XenoarchPalette.Highlight, 0.9f);
                    p2.BeginPath(); p2.Arc(s, rad + 5f, 0f, 360f); p2.Stroke(); p2.lineWidth = 1f;
                }
                if (it.selected || it.here)
                {
                    p2.lineWidth = 2f; p2.strokeColor = it.selected ? XenoarchPalette.Highlight : XenoarchPalette.Primary;
                    p2.BeginPath(); p2.Arc(s, rad + 4f, 0f, 360f); p2.Stroke(); p2.lineWidth = 1f;
                }
            }
            DrawLabelLeaders(p2);
            DrawShip(p2);
        }

        void DrawLabelLeaders(Painter2D p2)
        {
            p2.lineWidth = 1f;
            for (int i = 0; i < _places.Count; i++)
            {
                var pl = _places[i];
                if (pl.index < 0 || pl.index >= _labels.Count) continue;
                if (_labels[pl.index].style.display == DisplayStyle.None) continue;
                var it = Items[pl.item];
                float rad = Mathf.Max(2f, it.size * 0.5f);
                var to = pl.marker + new Vector2(pl.offset - 1f, 0f);
                var from = pl.marker + new Vector2(rad + 1f, 0f);
                if ((to - from).sqrMagnitude < 4f) continue;
                p2.strokeColor = XenoarchPalette.A(pl.hover || it.selected || it.here ? XenoarchPalette.Highlight : XenoarchPalette.Frame, 0.7f);
                p2.BeginPath(); p2.MoveTo(from); p2.LineTo(to); p2.Stroke();
            }
        }

        void OnDown(PointerDownEvent e)
        {
            _lastInteraction = Time.realtimeSinceStartup;
            _button = e.button; _downPos = _lastPos = (Vector2)e.localPosition; _dragged = false;
            _shift = e.shiftKey; _ctrl = e.ctrlKey || e.commandKey;
            this.CapturePointer(e.pointerId);
            Focus();
            e.StopPropagation();
        }

        void OnMove(PointerMoveEvent e)
        {
            if (_button >= 0) _lastInteraction = Time.realtimeSinceStartup;
            if (_button < 0) { SetHover(HitIndex((Vector2)e.localPosition)); return; }
            if (!this.HasPointerCapture(e.pointerId)) return;
            var pos = (Vector2)e.localPosition; var d = pos - _lastPos; _lastPos = pos;
            if ((pos - _downPos).sqrMagnitude > 16f) _dragged = true;
            if (!_dragged) return;
            var cam = State.Cam;
            if (_button == 0)
            {
                // Arcball: blend from tilt/turn (centre) to roll (outer ring) by the cursor's distance from the centre.
                var c = Centre; float R = Mathf.Max(1f, 0.5f * Mathf.Min(contentRect.width, contentRect.height));
                Vector2 a0 = pos - d - c, a1 = pos - c;
                float w = (_shift || e.shiftKey) ? 1f : Mathf.Clamp01((a1.magnitude / R - 0.55f) / 0.4f);
                float roll = (a0.sqrMagnitude > 4f && a1.sqrMagnitude > 4f) ? Vector2.SignedAngle(a0, a1) * w : 0f;
                var dt = d * (1f - w);
                State.Cam = cam * Quaternion.AngleAxis(dt.x * 0.4f, Vector3.up) * Quaternion.AngleAxis(-dt.y * 0.4f, Vector3.right)
                                * Quaternion.AngleAxis(roll, Vector3.forward);
            }
            else if (LockCenter) { /* mapbounds: system map stays centred; no panning */ }
            else if (_ctrl || e.ctrlKey)
                { State.focus += cam * Vector3.forward * (-d.y / Mathf.Max(1e-6f, Scale)); State.focusAnim = false; } // depth
            else
                { State.focus -= cam * new Vector3(d.x, -d.y, 0f) / Mathf.Max(1e-6f, Scale); State.focusAnim = false; } // RMB/MMB: screen-space pan
            Rebuild();
        }

        void OnUp(PointerUpEvent e)
        {
            if (this.HasPointerCapture(e.pointerId)) this.ReleasePointer(e.pointerId);
            bool click = _button == 0 && !_dragged;
            _button = -1;
            if (!click) return;
            int hi = HitIndex((Vector2)e.localPosition);
            if (hi < 0) return;
            string best = Items[hi].id; Vector3 bestPos = Items[hi].pos;
            bool dbl = best == _lastClickId && Time.unscaledTime - _lastClickTime < 0.4f;
            _lastClickId = best; _lastClickTime = Time.unscaledTime;
            if (dbl) { FocusOn(bestPos); Focused?.Invoke(best); _lastClickId = null; }
            else Clicked?.Invoke(best);
        }

        /// <summary>Nearest clickable body within a generous pick radius (never smaller than 16 px), or -1.</summary>
        int HitIndex(Vector2 pos)
        {
            int best = -1; float bestD = float.MaxValue;
            for (int i = 0; i < Items.Count; i++)
            {
                var it = Items[i];
                if (string.IsNullOrEmpty(it.id)) continue; // display-only item
                var s = ToScreen(it.pos, out _);
                float d = (s - pos).magnitude, hit = Mathf.Max(16f, it.size * 0.5f + 9f);
                if (d <= hit && d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        void SetHover(int i)
        {
            if (i == _hover) return;
            _hover = i;
            Relayout();
            MarkDirtyRepaint();
        }

        /// <summary>Fly the orbit pivot to a world point (rotation then orbits around it); zooms in a little if far out.</summary>
        public void FocusOn(Vector3 world)
        {
            if (LockCenter) return;
            State.focusTarget = world; State.focusAnim = true;
            if (State.zoom < 2f) { State.targetZoom = 2f; State.zoomAnchor = Centre; }
        }

        void OnWheel(WheelEvent e)
        {
            _lastInteraction = Time.realtimeSinceStartup;
            float from = State.targetZoom > 0f ? State.targetZoom : State.zoom;
            if (Mathf.Abs(e.delta.y) < 1e-4f) return;
            float step = e.delta.y > 0f ? 1f / 1.2f : 1.2f;
            State.targetZoom = Mathf.Clamp(from * step, MinZoomNow, MaxZoom);
            State.zoomAnchor = LockCenter ? Centre : (Vector2)e.localMousePosition;
            e.StopPropagation();
        }

        void OnKey(KeyDownEvent e)
        {
            _lastInteraction = Time.realtimeSinceStartup;
            if (e.keyCode == KeyCode.Q || e.keyCode == KeyCode.E)
            {
                State.Cam = State.Cam * Quaternion.AngleAxis(e.keyCode == KeyCode.Q ? 5f : -5f, Vector3.forward);
                Rebuild(); e.StopPropagation();
            }
            else if (e.keyCode == KeyCode.R) { State.Reset(); Rebuild(); e.StopPropagation(); }
        }

        /// <summary>Smooth zoom toward the cursor (the world point under it stays put) and focus flights.</summary>
        void Animate()
        {
            bool dirty = false;
            float now = Time.realtimeSinceStartup;
            float elapsed = _lastAnimation > 0f ? Mathf.Min(0.05f, now - _lastAnimation) : 0f;
            _lastAnimation = now;
            if (GalaxyBackdrop && _button < 0 && !State.focusAnim && State.targetZoom <= 0f && now - _lastInteraction > 5f)
            {
                State.Cam = Quaternion.AngleAxis(1.5f * elapsed, Vector3.up) * State.Cam;
                dirty = true;
            }
            if (State.targetZoom > 0f)
            {
                float z = State.zoom;
                float next = Mathf.Exp(Mathf.Lerp(Mathf.Log(z), Mathf.Log(State.targetZoom), 0.25f));
                if (Mathf.Abs(Mathf.Log(next / State.targetZoom)) < 0.002f) { next = State.targetZoom; State.targetZoom = -1f; }
                var anchorWorld = ScreenToWorld(State.zoomAnchor, z);
                State.zoom = next;
                if (!State.focusAnim)
                {
                    var after = ScreenToWorld(State.zoomAnchor, next);
                    State.focus += anchorWorld - after;
                }
                dirty = true;
            }
            if (State.focusAnim)
            {
                State.focus = Vector3.Lerp(State.focus, State.focusTarget, 0.2f);
                if ((State.focus - State.focusTarget).sqrMagnitude < 1e-8f * Mathf.Max(1f, Extent * Extent)) { State.focus = State.focusTarget; State.focusAnim = false; }
                dirty = true;
            }
            if (ConstrainView()) dirty = true;
            if (dirty) Rebuild();
            else if (HasShip) { PlaceYouLabel(); MarkDirtyRepaint(); }   // gold ring pulse + live YOU label
        }

        /// <summary>Reposition the YOU label and repaint after a live ship-pose update, without rebuilding the map.</summary>
        public void RefreshShip()
        {
            if (HasCourse) _courseStart = CourseStart();
            PlaceYouLabel();
            MarkDirtyRepaint();
        }

        void DrawShip(Painter2D p2)
        {
            if (!HasShip) return;
            var gold = ShipColor.a > 0.01f ? ShipColor : XenoarchPalette.Primary;
            float pulse = 0.4f + 0.6f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * Mathf.PI * 2f)); // ~1 Hz
            if (ShipAtLocation)
            {
                var a = ToScreen(ShipAnchor, out float depth);
                if (!contentRect.Contains(a) || (!GalaxyBackdrop && depth < -0.001f)) return;
                float rad = Mathf.Max(3f, ShipAnchorRadius);
                p2.lineWidth = 1.2f;
                p2.strokeColor = XenoarchPalette.A(gold, 0.35f + 0.55f * pulse);
                p2.BeginPath(); p2.Arc(a, rad + 4f, -70f, 50f); p2.Stroke(); // partial arc, leaves the label side open
                // Filled chevron to the left of the body, clear of the planet dot and its label.
                var c = a + new Vector2(-(rad + 11f), 1f);
                p2.fillColor = XenoarchPalette.A(gold, 0.72f + 0.28f * pulse);
                p2.strokeColor = XenoarchPalette.A(gold, 0.9f);
                p2.lineWidth = 1.2f;
                p2.BeginPath();
                p2.MoveTo(c + new Vector2(0f, 6.4f));
                p2.LineTo(c + new Vector2(4.6f, -4.6f));
                p2.LineTo(c + new Vector2(-4.6f, -4.6f));
                p2.ClosePath();
                p2.Fill();
                p2.Stroke();
                return;
            }
            var s = ToScreen(ShipPos, out float d2);
            if (!contentRect.Contains(s) || d2 < -0.001f) return;
            float sc = 9f;
            // Top-down silhouette: nose along ship heading in XZ, projected through the same camera as the dots.
            Vector3 F(float x, float z)
            {
                float cs = Mathf.Cos(ShipHeading), sn = Mathf.Sin(ShipHeading);
                return ShipPos + new Vector3(x * cs + z * sn, 0f, -x * sn + z * cs) * (sc / Mathf.Max(1f, Scale));
            }
            Vector2 P(float x, float z) => ToScreen(F(x, z), out _);
            p2.lineWidth = 1.2f;
            p2.strokeColor = XenoarchPalette.A(gold, 0.75f + 0.25f * pulse);
            p2.BeginPath();
            p2.MoveTo(P(0f, 1.05f));          // nose
            p2.LineTo(P(0.28f, 0.25f));
            p2.LineTo(P(0.62f, -0.15f));      // right wing
            p2.LineTo(P(0.22f, -0.12f));
            p2.LineTo(P(0.28f, -0.75f));      // right tail
            p2.LineTo(P(0f, -0.48f));
            p2.LineTo(P(-0.28f, -0.75f));
            p2.LineTo(P(-0.22f, -0.12f));
            p2.LineTo(P(-0.62f, -0.15f));
            p2.LineTo(P(-0.28f, 0.25f));
            p2.ClosePath();
            p2.Stroke();
            // Small chevron on the nose, pointing along velocity / heading.
            p2.lineWidth = 1.15f;
            p2.strokeColor = XenoarchPalette.A(gold, 0.9f);
            p2.BeginPath();
            p2.MoveTo(P(0f, 1.62f));
            p2.LineTo(P(0.26f, 1.12f));
            p2.LineTo(P(-0.26f, 1.12f));
            p2.ClosePath();
            p2.Stroke();
            p2.lineWidth = 1.15f;
            p2.strokeColor = XenoarchPalette.A(gold, 0.35f + 0.6f * pulse);
            p2.BeginPath(); p2.Arc(s, sc + 4f, 0f, 360f); p2.Stroke();
        }
    }
}
