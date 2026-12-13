using System.Text;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Excavation.Lidar
{
    /// <summary>
    /// LiDAR 6 centred 3D scan viewer (11 Dec 2026, approved Phase 0 mockups). Same dedicated-camera RenderTexture pattern as
    /// RoverDisplays.WireTerrain (camera disabled, rendered by hand, Graphics.DrawMesh restricted to it), with MapView3D.ViewState
    /// holding the orbit (LockCenter style: the pivot stays on the scanned volume). The camera and RT exist only while open.
    /// The cloud mesh is built once per scan; orbit / zoom only re-render it.
    /// </summary>
    public sealed class LidarViewer
    {
        const int RtW = 1280, RtH = 620;
        readonly MapView3D.ViewState _view = new MapView3D.ViewState { pitch = 26f, yaw = -32f };
        GameObject _go; Camera _cam; RenderTexture _rt; int _layer = -1;
        Mesh _cloud, _box; Material _mat, _lineMat;
        Vector3[] _v; Color32[] _c; Vector3[] _uv; int[] _idx;
        LidarScan _scan; bool _dirty, _drag, _pan, _open;
        // MMB pan: world-vertical offset of the orbit pivot (m). Clamped to half the box height so the volume can never leave the view.
        float _panY, _boxBot = -6f, _boxH = 6f;
        public VisualElement Root { get; private set; }
        VisualElement _viewport; Label _title, _tier, _telemetry, _status, _detail, _strata, _legend;
        public float RenderMsLast { get; private set; }
        public bool IsOpen => _open;

        static Color A(Color c, float a) { c.a = a; return c; }
        static Label L(string t, int size, Color c, bool bold = false)
        {
            var l = new Label(t) { pickingMode = PickingMode.Ignore };
            l.style.fontSize = size; l.style.color = c; l.style.whiteSpace = WhiteSpace.Normal;
            if (bold) l.style.unityFontStyleAndWeight = FontStyle.Bold;
            return l;
        }
        static void Pad(VisualElement e, float h, float v) { e.style.paddingLeft = h; e.style.paddingRight = h; e.style.paddingTop = v; e.style.paddingBottom = v; }
        static void Border(VisualElement e, float w, Color c) { e.style.borderLeftWidth = w; e.style.borderRightWidth = w; e.style.borderTopWidth = w; e.style.borderBottomWidth = w; e.style.borderLeftColor = c; e.style.borderRightColor = c; e.style.borderTopColor = c; e.style.borderBottomColor = c; }

        /// <summary>Builds the (hidden) viewer UI under a full-screen root.</summary>
        public void Build(VisualElement parent)
        {
            Root = new VisualElement { pickingMode = PickingMode.Position };
            Root.style.position = Position.Absolute; Root.style.left = 0; Root.style.right = 0; Root.style.top = 0; Root.style.bottom = 0;
            Root.style.alignItems = Align.Center; Root.style.justifyContent = Justify.Center;
            Root.style.backgroundColor = A(XenoarchPalette.PanelDeep, 0.55f);
            var card = new VisualElement { pickingMode = PickingMode.Position };
            card.style.width = new Length(72, LengthUnit.Percent); card.style.maxWidth = 1180; card.style.minWidth = 760;
            card.style.backgroundColor = A(XenoarchPalette.PanelDeep, 0.97f);
            Border(card, 2, XenoarchPalette.Frame); Pad(card, 18, 14);
            var head = new VisualElement { pickingMode = PickingMode.Ignore }; head.style.flexDirection = FlexDirection.Row; head.style.justifyContent = Justify.SpaceBetween; head.style.alignItems = Align.Center;
            _title = L("LIDAR 6  ·  SUBSURFACE IMAGING", 20, XenoarchPalette.Primary, true);
            _tier = L("MK I", 15, XenoarchPalette.Highlight, true);
            head.Add(_title); head.Add(_tier); card.Add(head);
            var strip = new VisualElement { pickingMode = PickingMode.Ignore }; strip.style.marginTop = 8; strip.style.backgroundColor = A(XenoarchPalette.Panel, 0.85f);
            strip.style.borderLeftWidth = 3; strip.style.borderLeftColor = XenoarchPalette.Highlight; Pad(strip, 12, 6);
            _telemetry = L("", 13, XenoarchPalette.Text); strip.Add(_telemetry); card.Add(strip);
            _viewport = new VisualElement { pickingMode = PickingMode.Position };
            _viewport.style.marginTop = 10; _viewport.style.height = 470; _viewport.style.backgroundColor = new Color(0.03f, 0.035f, 0.05f, 1f);
            Border(_viewport, 1, A(XenoarchPalette.Frame, 0.8f));
            _viewport.RegisterCallback<PointerDownEvent>(OnDown);
            _viewport.RegisterCallback<PointerMoveEvent>(OnMove);
            _viewport.RegisterCallback<PointerUpEvent>(OnUp);
            _viewport.RegisterCallback<WheelEvent>(OnWheel);
            _strata = L("", 12, XenoarchPalette.SecondaryText); _strata.style.position = Position.Absolute; _strata.style.left = 10; _strata.style.bottom = 8; _strata.style.right = 10;
            _viewport.Add(_strata);
            card.Add(_viewport);
            var status = new VisualElement { pickingMode = PickingMode.Ignore }; status.style.marginTop = 10;
            _status = L("", 17, XenoarchPalette.Highlight, true);
            _detail = L("", 13, XenoarchPalette.Text); _detail.style.marginTop = 4;
            status.Add(_status); status.Add(_detail); card.Add(status);
            _legend = L("Amber cross: scan origin  ·  Arrow: scan heading  ·  LMB Orbit  ·  MMB Pan  ·  Scroll Zoom  ·  RMB / Esc / 6 Close", 12, XenoarchPalette.SecondaryText); _legend.style.marginTop = 10; _legend.style.unityTextAlign = TextAnchor.MiddleCenter;
            card.Add(_legend);
            Root.Add(card);
            parent.Add(Root);
            XenoarchUI.Show(Root, false);
        }

        static int ResolveLayer()
        {
            int l = LayerMask.NameToLayer("LidarCloud");
            if (l >= 0) return l;
            l = LayerMask.NameToLayer("RoverMapWire");
            if (l >= 0) return l;
            for (int i = 31; i >= 8; i--) if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) return i;
            return 31;
        }

        public static Material NewMaterial(string name)
        {
            var sh = Resources.Load<Shader>("Shaders/Xenoarch_LidarCloud");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            if (sh == null) return null;
            var m = new Material(sh) { name = name, hideFlags = HideFlags.HideAndDontSave };
            m.renderQueue = 3000;
            DMI.Xenoarch.Scenes.ShaderPrewarm.Warm(m);
            return m;
        }

        void EnsureRender()
        {
            if (_layer < 0) _layer = ResolveLayer();
            if (_go == null)
            {
                _go = new GameObject("LiDAR 6 Viewer Camera") { hideFlags = HideFlags.DontSave };
                _cam = _go.AddComponent<Camera>();
                _cam.enabled = false; _cam.clearFlags = CameraClearFlags.SolidColor; _cam.backgroundColor = new Color(0.025f, 0.03f, 0.045f, 1f);
                _cam.cullingMask = 1 << _layer; _cam.orthographic = true; _cam.allowHDR = false; _cam.allowMSAA = true; _cam.useOcclusionCulling = false; _cam.depth = -50f;
                var ad = _cam.GetUniversalAdditionalCameraData();
                if (ad != null) { ad.renderShadows = false; ad.renderPostProcessing = false; ad.requiresDepthOption = CameraOverrideOption.Off; ad.requiresColorOption = CameraOverrideOption.Off; ad.antialiasing = AntialiasingMode.None; }
            }
            _go.SetActive(true);
            if (_rt == null)
            {
                _rt = new RenderTexture(RtW, RtH, 16, RenderTextureFormat.ARGB32) { name = "LiDAR6_ViewerRT", antiAliasing = 4, filterMode = FilterMode.Bilinear, useMipMap = false, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
                _rt.Create();
            }
            _cam.targetTexture = _rt;
            _viewport.style.backgroundImage = new StyleBackground(Background.FromRenderTexture(_rt));
            if (_mat == null) { _mat = NewMaterial("LiDAR6 Cloud"); }
            if (_lineMat == null) { _lineMat = NewMaterial("LiDAR6 Box"); }
            if (_cloud == null) { _cloud = new Mesh { name = "LiDAR6 Cloud", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 }; _cloud.MarkDynamic(); }
            if (_box == null) _box = new Mesh { name = "LiDAR6 Box", hideFlags = HideFlags.HideAndDontSave };
            if (_v == null)
            {
                int n = LidarScan.MaxPoints;
                _v = new Vector3[n * 4]; _c = new Color32[n * 4]; _uv = new Vector3[n * 4]; _idx = new int[n * 6];
                for (int i = 0; i < n; i++) { int b = i * 4, k = i * 6; _idx[k] = b; _idx[k + 1] = b + 1; _idx[k + 2] = b + 2; _idx[k + 3] = b; _idx[k + 4] = b + 2; _idx[k + 5] = b + 3; }
            }
        }

        void BuildMeshes(LidarScan s)
        {
            int n = s.count;
            for (int i = 0; i < n; i++)
            {
                int b = i * 4; var p = s.pos[i]; var c = s.col[i]; float z = s.size[i];
                _v[b] = p; _v[b + 1] = p; _v[b + 2] = p; _v[b + 3] = p;
                _c[b] = c; _c[b + 1] = c; _c[b + 2] = c; _c[b + 3] = c;
                _uv[b] = new Vector3(-1f, -1f, z); _uv[b + 1] = new Vector3(1f, -1f, z); _uv[b + 2] = new Vector3(1f, 1f, z); _uv[b + 3] = new Vector3(-1f, 1f, z);
            }
            _cloud.Clear();
            _cloud.SetVertices(_v, 0, n * 4);
            _cloud.SetColors(_c, 0, n * 4);
            _cloud.SetUVs(0, _uv, 0, n * 4);
            _cloud.SetIndices(_idx, 0, n * 6, MeshTopology.Triangles, 0, false);
            float h = s.footprint * 0.5f, d = s.depth;
            // Box top = the rebased un-dug surface (y = 0, see LidarScan.Rebase) + a hair of margin; bottom = lowest ground - scan depth.
            float top = 0.05f, bot = s.boxBottom < -0.5f ? s.boxBottom : -d;
            _boxBot = bot; _boxH = top - bot;
            _cloud.bounds = new Bounds(new Vector3(0f, bot * 0.5f, 0f), new Vector3(s.footprint + 2f, _boxH + 6f, s.footprint + 2f));

            // Subtle scanned-volume box with 1 m depth ticks on its four vertical edges.
            var verts = new System.Collections.Generic.List<Vector3>(96); var cols = new System.Collections.Generic.List<Color32>(96); var idx = new System.Collections.Generic.List<int>(128);
            var teal = XenoarchPalette.Highlight; if (QualitySettings.activeColorSpace == ColorSpace.Linear) teal = teal.linear;
            Color32 edge = A(teal, 0.32f), tick = A(teal, 0.5f);
            void Seg(Vector3 a, Vector3 b2, Color32 c) { idx.Add(verts.Count); verts.Add(a); cols.Add(c); idx.Add(verts.Count); verts.Add(b2); cols.Add(c); }
            var corners = new[] { new Vector3(-h, 0, -h), new Vector3(h, 0, -h), new Vector3(h, 0, h), new Vector3(-h, 0, h) };
            for (int i = 0; i < 4; i++)
            {
                var a = corners[i]; var b2 = corners[(i + 1) % 4];
                Seg(a + Vector3.up * top, b2 + Vector3.up * top, edge);
                Seg(a + Vector3.up * bot, b2 + Vector3.up * bot, edge);
                Seg(a + Vector3.up * top, a + Vector3.up * bot, edge);
                for (float y = -1f; y > bot - 0.01f; y -= 1f) { var dir = (Vector3.zero - a).normalized * (s.footprint * 0.025f); Seg(a + Vector3.up * y, a + Vector3.up * y + dir, tick); }
            }
            // Providers expose position, orientation and bounds, not the buried object's mesh. Draw those measured
            // volumes as luminous holographic wireframes rather than implying an exact reconstructed shape.
            foreach (var ret in s.returns)
            {
                var half = ret.size * 0.5f;
                var center = ret.local - Vector3.up * s.surfaceTop;
                var wire = new Color(1f, 0.75f, 0.32f, Mathf.Lerp(0.6f, 0.9f, ret.confidence));
                if (QualitySettings.activeColorSpace == ColorSpace.Linear) { float alpha = wire.a; wire = wire.linear; wire.a = alpha; }
                var p = new Vector3[8];
                for (int i = 0; i < 8; i++) p[i] = center + ret.rotation * new Vector3((i & 1) == 0 ? -half.x : half.x, (i & 2) == 0 ? -half.y : half.y, (i & 4) == 0 ? -half.z : half.z);
                for (int i = 0; i < 8; i++)
                    for (int bit = 1; bit <= 4; bit <<= 1)
                        if ((i & bit) == 0) Seg(p[i], p[i | bit], wire);
            }
            // The scan origin is the aimed ground point. Apply the same height offset as the cloud.
            var origin = Vector3.up * (-s.surfaceTop + 0.05f);
            float arm = Mathf.Clamp(s.footprint * 0.035f, 0.15f, 1.5f);
            var amber = new Color(1f, 0.72f, 0.2f);
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) amber = amber.linear;
            Seg(origin - Vector3.right * arm, origin + Vector3.right * arm, amber);
            Seg(origin - Vector3.forward * arm, origin + Vector3.forward * arm, amber);
            Seg(origin, origin + Vector3.up * arm, amber);
            // The map stays in a stable frame; the arrow shows the player's position and heading at scan time.
            var heading = new Vector3(s.headingLocal.x, 0f, s.headingLocal.z).normalized;
            if (heading.sqrMagnitude < 0.5f) heading = Vector3.forward;
            var side = Vector3.Cross(Vector3.up, heading);
            var player = new Vector3(s.playerLocal.x, origin.y, s.playerLocal.z);
            var tip = player + heading * (arm * 2.5f);
            var headBase = tip - heading * (arm * 0.6f);
            Seg(player, tip, amber);
            Seg(tip, headBase + side * (arm * 0.35f), amber);
            Seg(tip, headBase - side * (arm * 0.35f), amber);
            _box.Clear();
            _box.SetVertices(verts); _box.SetColors(cols);
            var zeros = new System.Collections.Generic.List<Vector3>(verts.Count); for (int i = 0; i < verts.Count; i++) zeros.Add(Vector3.zero);
            _box.SetUVs(0, zeros);
            _box.SetIndices(idx, MeshTopology.Lines, 0);
        }

        public void Open(LidarScan s, string title, string tier, string telemetry, string status, Color statusColor, string detail, string strata)
        {
            _scan = s;
            EnsureRender();
            BuildMeshes(s);
            _view.Reset(); _panY = 0f; _pan = false;
            _title.text = title; _tier.text = tier; _telemetry.text = telemetry; _status.text = status; _status.style.color = statusColor; _detail.text = detail; _strata.text = strata;
            if (_mat != null) _mat.SetFloat("_PointSize", Mathf.Max(0.02f, s.footprint / 260f));
            if (_lineMat != null) _lineMat.SetFloat("_PointSize", 0f);
            XenoarchUI.Show(Root, true);
            _open = true; _dirty = true;
            Render();
        }

        public void Close()
        {
            _open = false; _drag = false; _pan = false;
            if (Root != null) XenoarchUI.Show(Root, false);
            if (_viewport != null) _viewport.style.backgroundImage = StyleKeyword.None;
            if (_cam != null) _cam.targetTexture = null;
            if (_rt != null) { _rt.Release(); Object.Destroy(_rt); _rt = null; }
            if (_go != null) _go.SetActive(false);
        }

        public void Tick() { if (_open && _dirty) Render(); }

        void Render()
        {
            if (_cam == null || _scan == null || _mat == null) return;
            _dirty = false;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            float ext = Ext();
            var centre = new Vector3(0f, _boxBot * 0.45f + _panY, 0f);   // LockCenter: the pivot is the scanned volume (+ the clamped MMB pan)
            var q = _view.Cam;
            float dist = ext * 3f;
            _cam.transform.SetPositionAndRotation(centre - q * Vector3.forward * dist, q);
            _cam.aspect = RtW / (float)RtH;
            _cam.orthographicSize = Ortho(ext);
            _cam.nearClipPlane = 0.1f; _cam.farClipPlane = dist * 2f + ext * 2f;
            Graphics.DrawMesh(_cloud, Matrix4x4.identity, _mat, _layer, _cam, 0, null, ShadowCastingMode.Off, false);
            if (_lineMat != null) Graphics.DrawMesh(_box, Matrix4x4.identity, _lineMat, _layer, _cam, 0, null, ShadowCastingMode.Off, false);
            _cam.Render();
            RenderMsLast = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        }

        float Ext() => Mathf.Max(_scan != null ? _scan.footprint : 1f, _boxH * 1.6f);
        float Ortho(float ext) => ext * 0.6f / Mathf.Clamp(_view.zoom, 0.4f, 6f);
        /// <summary>Strict MMB pan limit: the pivot may travel half the box height either way, so the top / bottom face centre can reach the view centre but the volume never leaves the screen.</summary>
        float PanLimit => _boxH * 0.5f;

        void OnDown(PointerDownEvent e)
        {
            if (e.button == 0) _drag = true; else if (e.button == 2) _pan = true; else return;
            _viewport.CapturePointer(e.pointerId); e.StopPropagation();
        }
        void OnUp(PointerUpEvent e)
        {
            if (e.button == 0) _drag = false; else if (e.button == 2) _pan = false; else return;
            if (!_drag && !_pan && _viewport.HasPointerCapture(e.pointerId)) _viewport.ReleasePointer(e.pointerId);
        }
        void OnMove(PointerMoveEvent e)
        {
            if (!_open) return;
            var dt = e.deltaPosition;
            if (_drag)
            {
                _view.Cam = Quaternion.AngleAxis(dt.x * 0.4f, Vector3.up) * _view.Cam * Quaternion.AngleAxis(dt.y * 0.3f, Vector3.right);
                _dirty = true;
            }
            else if (_pan)
            {
                // Drag down = the scan slides down (pivot rises). World metres per UI pixel at the current zoom, corrected for the camera pitch.
                float vh = Mathf.Max(200f, _viewport.resolvedStyle.height);
                float upY = Mathf.Max(0.3f, Mathf.Abs((_view.Cam * Vector3.up).y));
                _panY = Mathf.Clamp(_panY + dt.y * (2f * Ortho(Ext()) / vh) / upY, -PanLimit, PanLimit);
                _dirty = true;
            }
        }
        void OnWheel(WheelEvent e)
        {
            if (!_open) return;
            _view.zoom = Mathf.Clamp(_view.zoom * Mathf.Exp(-e.delta.y * 0.06f), 0.4f, 6f);
            _dirty = true; e.StopPropagation();
        }

        public void Dispose()
        {
            Close();
            if (_cloud != null) Object.Destroy(_cloud);
            if (_box != null) Object.Destroy(_box);
            if (_mat != null) Object.Destroy(_mat);
            if (_lineMat != null) Object.Destroy(_lineMat);
            if (_go != null) Object.Destroy(_go);
        }

        /// <summary>"Regolith 0.0-0.5 m · Sediment 0.5-4.1 m ..." for the strata readout.</summary>
        public static string StrataLine(LidarScan s)
        {
            if (s.centreBandCount == 0) return "STRATA  no return";
            var sb = new StringBuilder("STRATA  ");
            for (int i = 0; i < s.centreBandCount; i++)
            {
                var b = s.centreBands[i];
                if (b.top >= s.depth) break;
                if (i > 0) sb.Append("  ·  ");
                sb.Append(LidarMaterials.Name(b.material)).Append(' ').Append(b.top.ToString("0.0")).Append('-').Append(Mathf.Min(b.bottom, s.depth).ToString("0.0")).Append(" m");
            }
            if (s.centreDug > 0.05f) sb.Append("   (").Append(s.centreDug.ToString("0.0")).Append(" m excavated)");
            return sb.ToString();
        }
    }
}
