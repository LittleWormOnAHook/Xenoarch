using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Excavation;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Player;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// Maps window (M = Surface tab, N = Dig Sites tab; t108u merged the minimap's large view into it), ZEN-9B.
    /// Same size as the Nav terminal / menus (.xa-term); while open the cursor is free and gameplay is paused. Tabs: "Surface" (this body's landing region with marked sites by code) and "Dig Sites"
    /// (one plan per fenced dig site: fence, numbered spot flags and their state: flagged, digging, unfinished, done).
    /// Reads <see cref="DigSiteMapsService"/>, so it works away from the site (e.g. aboard the ship) too.
    /// </summary>
    public sealed class DigSiteMapWindow : MonoBehaviour
    {
        public Key toggleKey = Key.N;
        [Tooltip("Opens the maps window on the Surface tab (the big map).")] public Key mapKey = Key.M;
        float _prevTimeScale = 1f;
        UIDocument _doc; VisualElement _veil, _body;
        string _tab = "sites", _selected;
        float _next;
        SurfaceMapView _surface;
        readonly SurfaceMapView.ViewState _surfaceView = new SurfaceMapView.ViewState();
        VisualElement _info;
        string _surfaceSelected;
        public bool IsOpen => _veil != null;
        public const string Panel = "digsite_maps";

        void Update()
        {
            if (UIState.FlightInputCaptured)
            {
                if (IsOpen) Close();
                return;
            }
            var kb = Keyboard.current;
            bool n = kb != null && kb[toggleKey].wasPressedThisFrame, m = kb != null && kb[mapKey].wasPressedThisFrame;
            if (n || m)
            {
                string want = m ? "surface" : "sites";
                if (IsOpen) { if (_tab == want) Close(); else { _tab = want; Render(); } }
                else if (!UIState.BlocksGameplay && XenoarchRuntime.Instance != null && XenoarchRuntime.Instance.SessionActive && !(XenoarchRuntime.Scenes?.IsLoading ?? true)) { _tab = want; Open(); }
            }
            else if (IsOpen && kb != null && kb.escapeKey.wasPressedThisFrame) Close();
            if (IsOpen && _tab == "surface" && Time.unscaledTime >= _next) { _next = Time.unscaledTime + 0.5f; RefreshSurface(); }
        }

        void Open()
        {
            if (_doc == null)
            {
                var host = new GameObject("DigSiteMaps"); host.transform.SetParent(transform, false);
                _doc = host.AddComponent<UIDocument>(); _doc.panelSettings = XenoarchUI.LoadPanelSettings(); _doc.sortingOrder = 55;
            }
            var root = _doc.rootVisualElement; XenoarchUI.FillRoot(root);
            var uss = Resources.Load<StyleSheet>("UI/Xenoarch"); if (uss != null && !root.styleSheets.Contains(uss)) root.styleSheets.Add(uss);
            _veil = new VisualElement(); XenoarchUI.FillRoot(_veil); _veil.AddToClassList("xa-term-root");
            var win = new VisualElement(); win.AddToClassList("xa-term");   // same frame/size as the Nav terminal
            var head = new VisualElement(); head.style.flexDirection = FlexDirection.Row; head.style.alignItems = Align.Center;
            var title = new Label("MAPS"); title.AddToClassList("xa-title"); title.style.fontSize = 30; title.style.marginRight = 24; head.Add(title);
            Tab(head, "Surface", "surface"); Tab(head, "Dig Sites", "sites");
            var close = new Label("[M] map   [N] dig sites   Wheel zoom   drag pan   WASD   [R] reset   Esc close"); close.AddToClassList("xa-hint"); close.style.marginLeft = 20; head.Add(close);
            win.Add(head);
            _body = new VisualElement(); _body.style.flexGrow = 1; _body.style.flexDirection = FlexDirection.Row; _body.style.marginTop = 10;
            win.Add(_body);
            _veil.Add(win); root.Add(_veil);
            XenoarchUI.SetBackground(_veil, "UI/Backgrounds/bg_dig_site_map");
            UIState.SetOpen(Panel, true);   // frees the cursor and blocks player input
            _prevTimeScale = Time.timeScale > 0f ? Time.timeScale : 1f;
            Time.timeScale = 0f;              // gameplay paused while the map is open
            Render();
        }

        void Close()
        {
            bool wasOpen = _veil != null;
            if (wasOpen) XenoarchUI.ClearBackground(_veil);
            _veil?.RemoveFromHierarchy(); _veil = null; _body = null; _surface = null; _info = null;
            UIState.SetOpen(Panel, false);
            if (wasOpen && Time.timeScale == 0f && !UIState.IsOpen(Panels.Pause)) Time.timeScale = _prevTimeScale;
        }

        void OnDisable() { if (IsOpen) Close(); }

        void Tab(VisualElement head, string label, string id)
        {
            var b = new Button(() => { _tab = id; Render(); }) { text = label };
            b.AddToClassList("xa-button"); b.style.width = 160; b.style.marginRight = 8;
            head.Add(b);
        }

        void Render()
        {
            if (_body == null) return;
            _surface = null; _info = null;
            _body.Clear();
            if (_tab == "surface") RenderSurface(); else RenderSites();
        }

        // ---------------------------------------------------------------- Surface tab
        static bool OnCetiSurface => TonysMoonLanding.IsOnSurface || TonysMoonVisit.IsActive;

        static CelestialBodyDefinition SurfaceBody(ExplorationService exploration) => OnCetiSurface
            ? exploration.Galaxy?.FindBody(TonysMoonApproach.ActiveBodyId)
            : exploration.Galaxy?.FindBodyByScene(SceneManager.GetActiveScene().name);

        void RenderSurface()
        {
            var s = XenoarchRuntime.Session; if (s == null) return;
            var x = s.Exploration;
            var body = SurfaceBody(x);
            bool ceti = OnCetiSurface;
            if (body == null || (!ceti && body.surfaceMapRect.width < 10f)) { Note(_body, "No surface map here. Land on a body to see its landing region; the Dig Sites tab works anywhere."); return; }
            _surface = new SurfaceMapView(ceti ? null : body.surfaceMap, ceti ? MinimapHud.CetiMapBounds() : body.surfaceMapRect, _surfaceView)
                { AutoSquare = false, PanAtOverview = ceti };
            _surface.style.width = 660; _surface.style.height = 660; _surface.ShowLabels = true;
            FillSurfaceMarkers(body);
            _surface.Clicked += id =>
            {
                _surfaceSelected = id;
                if (!string.IsNullOrEmpty(id) && s.DigMaps.Find(id) != null) _selected = id;
                FillSurfaceMarkers(body);
                _surface.Rebuild();
                RenderInfo(body);
            };
            _surface.Dropped += world => DropCustom(body, world);
            _surface.Rebuild();
            _body.Add(_surface);
            _info = new VisualElement(); _info.style.marginLeft = 16; _info.style.flexShrink = 1; _info.style.minWidth = 240; _info.style.maxWidth = 340;
            _body.Add(_info);
            RenderInfo(body);
            _surface.schedule.Execute(() => _surface.Focus());
        }

        void RefreshSurface()
        {
            if (_surface == null || _info == null) { Render(); return; }
            var s = XenoarchRuntime.Session; if (s == null) return;
            var x = s.Exploration;
            var body = SurfaceBody(x);
            if (body == null || (!OnCetiSurface && body.surfaceMapRect.width < 10f)) { Render(); return; }
            FillSurfaceMarkers(body);
            _surface.Rebuild();
            // Gameplay is paused while the map is open, so the info panel stays as built.
        }

        void FillSurfaceMarkers(CelestialBodyDefinition body)
        {
            var s = XenoarchRuntime.Session; if (s == null || _surface == null || body == null) return;
            var x = s.Exploration;
            string sel = _surfaceSelected;
            _surface.Markers.Clear();
            if (OnCetiSurface) MinimapHud.AddCetiMarkers(_surface, body.Id);
            if (body.hasBaseLanding && !OnCetiSurface)
                _surface.Markers.Add(new SurfaceMapView.Marker { id = "landing:", kind = SurfaceMapView.Kind.Base, world = new Vector2(body.baseLanding.x, body.baseLanding.z), label = "Base", selected = sel == "landing:" });
            foreach (var k in KnownSites.OnBody(x, body.Id))   // t182u: orbital + handheld reveals, shared with the minimap
            {
                var mapPosition = k.Map;
                if (OnCetiSurface)
                {
                    if (!TonysMoonLanding.TryLandedSiteWorldPosition(k.Def.Id, out var position)) continue;
                    mapPosition = new Vector2(position.x, position.z);
                }
                var dm = s.DigMaps.Find(k.Def.Id);
                string label = dm != null ? $"{dm.Code} {k.Def.displayName}" + (k.Cleared ? " (cleared)" : "") : k.Label();
                _surface.Markers.Add(new SurfaceMapView.Marker { id = k.Def.Id, kind = SurfaceMapView.Kind.Site, world = mapPosition, uncertainty = k.Uncertainty, label = label, selected = sel == k.Def.Id });
                if (k.Def.hasLandingHint && !OnCetiSurface)
                    _surface.Markers.Add(new SurfaceMapView.Marker { id = "landing:" + k.Def.Id, kind = SurfaceMapView.Kind.Landing, world = new Vector2(k.Def.landingHint.x, k.Def.landingHint.z), label = "Landing zone", selected = sel == "landing:" + k.Def.Id });
            }
            var vdir = DMI.Xenoarch.Valuables.ValuableSiteDirector.Instance;
            if (vdir != null)
                foreach (var v in vdir.Sites)
                {
                    bool collected = s.Valuables.IsCollected(v.id);
                    if (!s.Valuables.IsRevealed(v.id) && !collected) continue;
                    _surface.Markers.Add(new SurfaceMapView.Marker { id = v.id, kind = SurfaceMapView.Kind.Cache, world = new Vector2(v.position.x, v.position.z), label = collected ? "Cache (excavated)" : "Cache", selected = sel == v.id });
                }
            if (s.Waypoints != null)
                foreach (var w in s.Waypoints.OnBody(body.Id))
                    if (w.TrySurfacePosition(out var waypointPosition))
                        _surface.Markers.Add(new SurfaceMapView.Marker { id = w.id, kind = SurfaceMapView.Kind.Waypoint, world = waypointPosition,
                            label = w.name + (s.Waypoints.IsTracked(w.id) ? " (tracked)" : ""), selected = sel == w.id || s.Waypoints.IsTracked(w.id) });
            var shuttle = ShuttleDirector.Instance != null ? ShuttleDirector.Instance.Shuttle : null;
            if (shuttle != null) _surface.Markers.Add(new SurfaceMapView.Marker { id = "shuttle", kind = SurfaceMapView.Kind.Shuttle, world = new Vector2(shuttle.transform.position.x, shuttle.transform.position.z), label = "Shuttle" });
            else if (ShuttleFlight.TryGetParkedWorldPose(out var parkedShuttle, out _, out _))
                _surface.Markers.Add(new SurfaceMapView.Marker { id = "shuttle", kind = SurfaceMapView.Kind.Shuttle, world = new Vector2(parkedShuttle.x, parkedShuttle.z), label = "Shuttle" });
            var rig = PlayerRigLocator.Find();
            if (rig != null) { var p = rig.Root.position; _surface.Markers.Add(new SurfaceMapView.Marker { id = "player", kind = SurfaceMapView.Kind.Player, world = new Vector2(p.x, p.z), heading = rig.Root.eulerAngles.y }); }
        }

        void RenderInfo(CelestialBodyDefinition body)
        {
            if (_info == null) return;
            _info.Clear();
            var head = new Label(body != null ? body.displayName.ToUpperInvariant() : "SURFACE MAP");
            head.AddToClassList("xa-term__h"); head.style.marginTop = 0; _info.Add(head);
            Note(_info, "Click a site, cache or landing zone for details. Right-click empty ground to drop a waypoint. Wheel zooms; drag or WASD pans; R resets.");
            var reset = new Button(() => { _surface?.ResetView(); _surface?.Focus(); }) { text = "Reset view" };
            reset.AddToClassList("xa-term__btn"); reset.AddToClassList("xa-term__btn--ghost"); reset.style.marginBottom = 10;
            _info.Add(reset);
            if (string.IsNullOrEmpty(_surfaceSelected))
            {
                Note(_info, body != null ? $"Landing region {_surface.WorldRect.width:0} m. Marked dig sites show their code (e.g. {DigSiteMapsService.PrefixFor(body.displayName)}1)." : "");
                AddWaypointList(_info, body);
                return;
            }
            var box = new VisualElement();
            box.AddToClassList("xa-ctx");
            box.style.marginTop = 6;
            if (!MapSiteInfo.Fill(box, _surfaceSelected, body, MapSiteInfo.PlayerXz(),
                openDigMap: () => { if (!string.IsNullOrEmpty(_selected)) { _tab = "sites"; Render(); } },
                setWaypoint: () => SetFromSelected(body),
                track: () => { XenoarchRuntime.Session?.Waypoints?.Track(_surfaceSelected); FillSurfaceMarkers(body); _surface?.Rebuild(); RenderInfo(body); },
                remove: () => { XenoarchRuntime.Session?.Waypoints?.Remove(_surfaceSelected); _surfaceSelected = null; FillSurfaceMarkers(body); _surface?.Rebuild(); RenderInfo(body); }))
            {
                Note(_info, "No details for that marker.");
                return;
            }
            _info.Add(box);
            AddWaypointList(_info, body);
        }

        void DropCustom(CelestialBodyDefinition body, Vector2 world)
        {
            var s = XenoarchRuntime.Session;
            if (s?.Waypoints == null || body == null) return;
            var w = s.Waypoints.AddCustom(body.Id, world);
            if (w == null) { Toast.Show($"Waypoint list is full ({DMI.Xenoarch.Exploration.WaypointService.MaxPerBody}). Remove one first."); return; }
            _surfaceSelected = w.id;
            FillSurfaceMarkers(body);
            _surface?.Rebuild();
            RenderInfo(body);
        }

        void SetFromSelected(CelestialBodyDefinition body)
        {
            var s = XenoarchRuntime.Session;
            if (s?.Waypoints == null || body == null || _surface == null || string.IsNullOrEmpty(_surfaceSelected)) return;
            SurfaceMapView.Marker? found = null;
            foreach (var m in _surface.Markers) if (m.id == _surfaceSelected) { found = m; break; }
            if (found == null) return;
            var m0 = found.Value;
            string name = string.IsNullOrEmpty(m0.label) ? "Waypoint" : m0.label.Replace(" (cleared)", "").Replace(" (tracked)", "").Trim();
            var w = s.Waypoints.AddOrTrackSite(body.Id, m0.id, name, m0.world);
            if (w == null) { Toast.Show($"Waypoint list is full ({DMI.Xenoarch.Exploration.WaypointService.MaxPerBody}). Remove one first."); return; }
            _surfaceSelected = w.id;
            FillSurfaceMarkers(body);
            _surface.Rebuild();
            RenderInfo(body);
        }

        void AddWaypointList(VisualElement parent, CelestialBodyDefinition body)
        {
            var s = XenoarchRuntime.Session;
            if (s?.Waypoints == null || body == null) return;
            int n = s.Waypoints.CountOn(body.Id);
            var h = new Label($"WAYPOINTS  {n}/{DMI.Xenoarch.Exploration.WaypointService.MaxPerBody}");
            h.AddToClassList("xa-term__h");
            parent.Add(h);
            var tracked = s.Waypoints.TrackedOn(body.Id);
            var player = MapSiteInfo.PlayerXz();
            if (tracked != null && player.HasValue && tracked.TrySurfacePosition(out var trackedPosition))
            {
                string dir = DMI.Xenoarch.Exploration.WaypointService.BearingLabel(player.Value, trackedPosition, out _);
                Note(parent, $"Tracked: {tracked.name}  ·  {dir}  {MapSiteInfo.DistanceLabel(player.Value, trackedPosition)}");
            }
            foreach (var w in s.Waypoints.OnBody(body.Id))
            {
                var id = w.id;
                string tag = s.Waypoints.IsTracked(id) ? "  [tracked]" : "";
                var b = new Button(() => { _surfaceSelected = id; FillSurfaceMarkers(body); _surface?.Rebuild(); RenderInfo(body); }) { text = w.name + tag };
                b.AddToClassList("xa-term__row");
                b.style.marginTop = 2;
                parent.Add(b);
            }
            if (n > 0)
            {
                var clear = new Button(() => { s.Waypoints.ClearBody(body.Id); _surfaceSelected = null; FillSurfaceMarkers(body); _surface?.Rebuild(); RenderInfo(body); }) { text = "Clear all waypoints" };
                clear.AddToClassList("xa-term__btn");
                clear.AddToClassList("xa-term__btn--ghost");
                clear.style.marginTop = 8;
                parent.Add(clear);
            }
        }

        // ---------------------------------------------------------------- Dig Sites tab
        void RenderSites()
        {
            var s = XenoarchRuntime.Session; if (s == null) return;
            var maps = s.DigMaps.Sites;
            var list = new ScrollView(); list.style.width = 300; list.style.marginRight = 14;
            _body.Add(list);
            if (maps.Count == 0) { Note(list, "No fenced dig sites yet. Pinpoint a site with the scanner (1); it gets a fence and a code like Ma1. Then hold 1 inside the fence for the refined scanner, which flags buried finds."); return; }
            if (_selected == null || s.DigMaps.Find(_selected) == null) _selected = maps[0].siteId;
            foreach (var m in maps)
            {
                int open = 0, unfinished = 0, done = 0;
                foreach (var sp in m.spots) { if (sp.State == DigSpotState.Done) done++; else if (sp.State == DigSpotState.Unfinished) unfinished++; else open++; }
                var id = m.siteId;
                var b = new Button(() => { _selected = id; Render(); }) { text = $"{m.Code}  {m.displayName}\n{m.spots.Count} spots: {open} open, {unfinished} unfinished, {done} done" };
                b.AddToClassList("xa-button"); b.style.height = 58; b.style.fontSize = 14; b.style.whiteSpace = WhiteSpace.Normal;
                if (id == _selected) { b.style.borderTopColor = b.style.borderBottomColor = b.style.borderLeftColor = b.style.borderRightColor = XenoarchPalette.Primary; }
                list.Add(b);
            }
            var sel = s.DigMaps.Find(_selected);
            var right = new VisualElement(); right.style.flexGrow = 1; right.style.flexDirection = FlexDirection.Row;
            var plan = new DigSitePlan(sel); plan.style.width = 470; plan.style.height = 470;
            right.Add(plan);
            var spots = new ScrollView(); spots.style.marginLeft = 12; spots.style.flexGrow = 1;
            var h = new Label($"{sel.Code}  {sel.displayName}"); h.style.color = XenoarchPalette.Primary; h.style.fontSize = 20; h.style.marginBottom = 6; spots.Add(h);
            Note(spots, $"Fenced {sel.sizeX:0} x {sel.sizeZ:0} m. Codes: {sel.prefix} = body, {sel.number} = dig site, last digit(s) = spot.");
            if (sel.spots.Count == 0) Note(spots, "No spots yet: hold 1 inside the fence (refined scanner) and pulse to flag buried finds.");
            foreach (var sp in sel.spots)
            {
                var l = new Label($"{sel.SpotCode(sp)}   {StateText(sp.State)}");
                l.style.color = DigSitePlan.ColorFor(sp.State); l.style.fontSize = 16; l.style.marginTop = 3;
                spots.Add(l);
            }
            right.Add(spots);
            _body.Add(right);
        }

        static string StateText(DigSpotState s) => s switch
        {
            DigSpotState.Flagged => "flagged (red flag)",
            DigSpotState.Digging => "digging",
            DigSpotState.Unfinished => "UNFINISHED dig (flag replaced)",
            _ => "done: find recovered",
        };

        static void Note(VisualElement parent, string text)
        {
            var l = new Label(text); l.AddToClassList("xa-hint"); l.style.whiteSpace = WhiteSpace.Normal; l.style.fontSize = 14; l.style.marginBottom = 6;
            parent.Add(l);
        }
    }

    /// <summary>Top-down plan of one dig site: fence, 1 m grid, spot flags with codes coloured by state.</summary>
    public sealed class DigSitePlan : VisualElement
    {
        readonly DigSiteMap _map;
        readonly List<Label> _labels = new List<Label>();

        public static Color ColorFor(DigSpotState s) => s switch
        {
            DigSpotState.Flagged => new Color(0.95f, 0.2f, 0.15f),
            DigSpotState.Digging => XenoarchPalette.Primary,
            DigSpotState.Unfinished => new Color(1f, 0.45f, 0.35f),
            _ => new Color(0.4f, 1f, 0.55f),
        };

        public DigSitePlan(DigSiteMap map)
        {
            _map = map;
            style.backgroundColor = XenoarchPalette.PanelDeep;
            style.borderTopWidth = style.borderBottomWidth = style.borderLeftWidth = style.borderRightWidth = 1;
            style.borderTopColor = style.borderBottomColor = style.borderLeftColor = style.borderRightColor = XenoarchPalette.A(XenoarchPalette.Secondary, 0.5f);
            generateVisualContent += Draw;
            RegisterCallback<GeometryChangedEvent>(_ => Layout());
        }

        Rect Area()
        {
            var r = contentRect; float pad = 24f;
            float s = Mathf.Min((r.width - pad * 2) / Mathf.Max(1f, _map.sizeX), (r.height - pad * 2) / Mathf.Max(1f, _map.sizeZ));
            float w = _map.sizeX * s, h = _map.sizeZ * s;
            return new Rect((r.width - w) * 0.5f, (r.height - h) * 0.5f, w, h);
        }

        Vector2 ToPx(float lx, float lz) { var a = Area(); return new Vector2(a.x + lx / Mathf.Max(0.01f, _map.sizeX) * a.width, a.yMax - lz / Mathf.Max(0.01f, _map.sizeZ) * a.height); }

        void Layout()
        {
            int i = 0;
            foreach (var s in _map.spots)
            {
                if (i >= _labels.Count) { var l = new Label { pickingMode = PickingMode.Ignore }; l.style.position = Position.Absolute; l.style.fontSize = 13; _labels.Add(l); Add(l); }
                var lbl = _labels[i++]; var p = ToPx(s.lx, s.lz);
                lbl.text = _map.SpotCode(s) + (s.State == DigSpotState.Unfinished ? " unfinished" : "");
                lbl.style.left = p.x + 8; lbl.style.top = p.y - 22; lbl.style.color = ColorFor(s.State);
            }
            MarkDirtyRepaint();
        }

        void Draw(MeshGenerationContext ctx)
        {
            var p = ctx.painter2D; var a = Area();
            if (a.width < 4f) return;
            p.lineWidth = 1f; p.strokeColor = XenoarchPalette.A(XenoarchPalette.Secondary, 0.18f);
            for (float x = 1f; x < _map.sizeX; x += 1f) { var q = ToPx(x, 0); p.BeginPath(); p.MoveTo(new Vector2(q.x, a.yMin)); p.LineTo(new Vector2(q.x, a.yMax)); p.Stroke(); }
            for (float z = 1f; z < _map.sizeZ; z += 1f) { var q = ToPx(0, z); p.BeginPath(); p.MoveTo(new Vector2(a.xMin, q.y)); p.LineTo(new Vector2(a.xMax, q.y)); p.Stroke(); }
            // fence
            p.lineWidth = 3f; p.strokeColor = new Color(1f, 0.45f, 0.1f);
            p.BeginPath(); p.MoveTo(new Vector2(a.xMin, a.yMin)); p.LineTo(new Vector2(a.xMax, a.yMin)); p.LineTo(new Vector2(a.xMax, a.yMax)); p.LineTo(new Vector2(a.xMin, a.yMax)); p.ClosePath(); p.Stroke();
            p.fillColor = new Color(0.86f, 0.8f, 0.68f);
            float step = 2.5f / Mathf.Max(0.01f, _map.sizeX) * a.width;
            if (step > 4f)
                for (float t = 0; t <= a.width + 0.1f; t += step) { Post(p, new Vector2(a.xMin + t, a.yMin)); Post(p, new Vector2(a.xMin + t, a.yMax)); }
            // spots
            foreach (var s in _map.spots)
            {
                var c = ToPx(s.lx, s.lz); var col = ColorFor(s.State);
                if (s.State == DigSpotState.Done)
                {
                    p.strokeColor = col; p.lineWidth = 2.5f; p.BeginPath(); p.MoveTo(c + new Vector2(-5, 0)); p.LineTo(c + new Vector2(-1, 5)); p.LineTo(c + new Vector2(6, -6)); p.Stroke();
                    continue;
                }
                p.strokeColor = Color.white; p.lineWidth = 1.5f; p.BeginPath(); p.MoveTo(c); p.LineTo(c + new Vector2(0, -16)); p.Stroke();
                p.fillColor = col; p.BeginPath(); p.MoveTo(c + new Vector2(0, -16)); p.LineTo(c + new Vector2(11, -12)); p.LineTo(c + new Vector2(0, -8)); p.ClosePath(); p.Fill();
                if (s.State == DigSpotState.Unfinished || s.State == DigSpotState.Digging) { p.strokeColor = col; p.lineWidth = 1.5f; p.BeginPath(); p.Arc(c, 9f, 0f, 360f); p.Stroke(); }
            }
        }

        static void Post(Painter2D p, Vector2 c) { p.BeginPath(); p.Arc(c, 2.5f, 0f, 360f); p.Fill(); }
    }
}
