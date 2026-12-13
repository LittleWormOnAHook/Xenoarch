using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Materials;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Orbital scanning: each pass over the current body progressively reveals archaeological anomalies
    /// (hidden -> orbital anomaly ~60 m -> surface signal ~15 m). Pinpointing needs the handheld scanner on the surface.
    /// Pass count is limited by the ship's scanner level; state persists per body.
    /// </summary>
    public sealed class OrbitalScannerTerminal : TerminalWindow
    {
        public float passSeconds = 2.5f;
        protected override string PanelId => "terminal.orbital_scanner";
        protected override string BackgroundResource => "UI/Backgrounds/bg_orbital_scanner";

        float _scanT = -1f;
        VisualElement _fill;
        string _message;
        string _selectedSite;
        SurfaceMapView _surface;
        string _selRegion;      // selected survey-overlay region id (null = none)
        string _filter = "";    // overlay filter: "" = all, an item id, or ResourceSurveyService.StrataFilter
        const string DefaultHint = "Esc / Tab / B: close";
        const string OverlayHint = "O: overlay   F: next filter   R: reset view   Esc: close";
        readonly SurfaceMapView.ViewState _mapView = new SurfaceMapView.ViewState();
        Texture2D _surveyBackdrop;
        CelestialBodyDefinition _backdropBody;
        Rect _mapBounds;

        void Reset() => terminalName = "Orbital Scanning Terminal";

        protected override void OnOpened() { _message = null; _landMsg = null; _scanT = -1f; _selRegion = null; }
        protected override void OnClosed()
        {
            _scanT = -1f;
            if (_surveyBackdrop != null) Destroy(_surveyBackdrop);
            _surveyBackdrop = null;
            _backdropBody = null;
        }

        protected override void Tick()
        {
            var kb = Keyboard.current; var sv = Session?.Survey; var cb = Session?.Exploration.CurrentBody;
            if (kb != null && sv != null && cb != null && sv.Level(cb.Id) >= SurveyLevel.Mapped)
            {
                if (kb.oKey.wasPressedThisFrame) { sv.ShowOverlay = !sv.ShowOverlay; Refresh(); }
                else if (kb.fKey.wasPressedThisFrame && sv.ShowOverlay) { CycleFilter(sv, cb); Refresh(); }
            }
            if (_scanT < 0f) return;
            _scanT += Time.unscaledDeltaTime;
            if (_fill != null) _fill.style.width = Length.Percent(Mathf.Clamp01(_scanT / passSeconds) * 100f);
            if (_surface != null) { _surface.Sweep = Mathf.Clamp01(_scanT / passSeconds); _surface.MarkDirtyRepaint(); }
            if (_scanT < passSeconds) return;
            _scanT = -1f;
            int n = Session.Exploration.OrbitalScanPass();
            _message = n > 0 ? $"Scan complete: {n} signature(s) refined." : "Scan complete: no new signatures.";
            Refresh();
        }

        protected override void Build(VisualElement body)
        {
            var x = Session.Exploration;
            var b = x.CurrentBody;
            Status.text = $"{ShipTravel.LocationText(x)}   |   Scanner Mk {x.Ship.scannerLevel}";
            if (Hint != null) Hint.text = DefaultHint;
            var left = Col(body);
            var right = Col(body, true);
            if (b == null) { Text(left, "No body in range.", "xa-term__warn"); return; }
            bool globeSurvey = DMI.Xenoarch.SpaceFlight.TonysMoonLanding.IsBody(b);
            float globeRadius = SphericalBodyProfile.TryCreate(b, out var sphericalProfile) ? sphericalProfile.radiusMeters : DMI.Xenoarch.SpaceFlight.TonysMoonApproach.CloseUpRadiusMeters;
            float metresPerDegree = globeRadius * Mathf.Deg2Rad;

            var bd = x.Body(b.Id);
            Text(left, $"TARGET: {b.displayName.ToUpperInvariant()}", "xa-term__h");
            Text(left, $"Scan passes {bd.orbitalScanPasses} / {x.MaxOrbitalPasses}");
            Bar(left, bd.orbitalScanPasses / (float)x.MaxOrbitalPasses);
            Text(left, $"Archaeological potential: {(b.archaeologicalPotential <= 0f ? "none detected" : b.archaeologicalPotential < 0.3f ? "low" : b.archaeologicalPotential < 0.6f ? "moderate" : "high")}");
            bool landedOrDocked = x.Ship.landed || x.Ship.docked;
            bool canScan = !landedOrDocked && bd.orbitalScanPasses < x.MaxOrbitalPasses && b.kind != CelestialKind.Station && b.kind != CelestialKind.Star;
            if (_scanT >= 0f)
            {
                Text(left, "Scanning...", "xa-term__good");
                var barFill = Bar(left, 0f); _fill = barFill;
            }
            else
            {
                Btn(left, bd.orbitalScanPasses == 0 ? "Begin orbital scan" : "Run another pass", () => { _scanT = 0f; _message = null; Refresh(); }, canScan);
                if (landedOrDocked) Text(left, "Orbital scan needs the ship in orbit.", "xa-term__dim");
                else if (bd.orbitalScanPasses >= x.MaxOrbitalPasses) Text(left, "Scanner resolution limit reached. Upgrade the scanner or survey on foot.", "xa-term__dim");
            }
            if (!string.IsNullOrEmpty(_message)) Text(left, _message, "xa-term__good");
            var survey = Session.Survey;
            var surveyLvl = survey != null ? survey.Level(b.Id) : SurveyLevel.None;
            bool overlayOn = !globeSurvey && survey != null && surveyLvl >= SurveyLevel.Mapped && survey.ShowOverlay;
            if (survey != null && b.kind != CelestialKind.Station && b.kind != CelestialKind.Star)
            {
                var lsc = new ScrollView(ScrollViewMode.Vertical); lsc.style.flexGrow = 1; lsc.style.minHeight = 0; left.Add(lsc);
                SurveyPanel(lsc.contentContainer, b, survey, surveyLvl);
            }
            if (overlayOn && Hint != null) Hint.text = OverlayHint;

            Text(right, "SIGNATURES", "xa-term__h");
            var scroll = new ScrollView(ScrollViewMode.Vertical); scroll.style.flexGrow = 1; scroll.style.minHeight = 0; right.Add(scroll);
            var col = scroll.contentContainer;
            var bounds = b.surfaceMapRect;
            if (globeSurvey || b.surfaceMap == null || bounds.width <= 1f || bounds.height <= 1f)
            {
                bounds = globeSurvey
                    ? new Rect(-180f * metresPerDegree, -90f * metresPerDegree, 360f * metresPerDegree, 180f * metresPerDegree)
                    : SurveyBounds(x, b);
                if (_backdropBody != b || _mapBounds != bounds) _mapView.Reset();
                _surface = new SurfaceMapView(SurveyBackdrop(b), bounds, _mapView);
                _mapBounds = bounds;
                Text(right, "Illustrated terrain · scan positions shown over the survey grid", "xa-term__dim");
            }
            else
            {
                _surface = new SurfaceMapView(b.surfaceMap, bounds, _mapView);
            }
            if (_scanT >= 0f) _surface.Sweep = Mathf.Clamp01(_scanT / passSeconds);
            col.Add(_surface);
            if (overlayOn) AddOverlay(_surface, x, b, survey);
            string shuttleSite = x.Ship.shuttleSiteId ?? "";
            if (!globeSurvey && b.hasBaseLanding) _surface.Markers.Add(new SurfaceMapView.Marker { id = "landing:", kind = SurfaceMapView.Kind.Base, world = new Vector2(b.baseLanding.x, b.baseLanding.z), label = "Base", selected = shuttleSite == "" });
            int hidden = 0, shown = 0;
            var rows = new VisualElement();
            ArchaeologicalSiteDefinition sel = null;
            foreach (var site in x.SitesOnBody(b.Id))
            {
                var st = x.Site(site.Id);
                if (st.revealLevel <= 0) { hidden++; continue; }
                shown++;
                var est = site.position + ExplorationService.EstimateOffset(site, st.revealLevel);
                var mapPosition = new Vector2(est.x, est.z);
                string where = st.revealLevel >= 3 ? $"marked at ({site.position.x:0}, {site.position.z:0})" : $"near ({est.x:0}, {est.z:0}) +/- {ExplorationService.Uncertainty(st.revealLevel):0} m";
                if (globeSurvey && TonysMoonWorld.TrySurfaceDir(site.Id, out var siteDir))
                {
                    var offset = ExplorationService.EstimateOffset(site, st.revealLevel);
                    float siteLon = Mathf.Atan2(siteDir.x, siteDir.z) * Mathf.Rad2Deg;
                    float siteLat = Mathf.Asin(Mathf.Clamp(siteDir.y, -1f, 1f)) * Mathf.Rad2Deg;
                    float lon = Mathf.Repeat(siteLon + offset.x / metresPerDegree + 180f, 360f) - 180f;
                    float lat = Mathf.Clamp(siteLat + offset.z / metresPerDegree, -90f, 90f);
                    mapPosition = new Vector2(lon, lat) * metresPerDegree;
                    where = $"near {lat:0.00}° lat, {lon:0.00}° lon";
                }
                string what = (st.revealLevel >= 3 ? site.displayName : st.revealLevel == 2 ? $"Subsurface structure ({site.displayName})" : $"Unresolved anomaly {shown}")
                    + (KnownSites.IsCleared(x, site) ? " (cleared)" : "");
                bool isSel = site.Id == _selectedSite;
                if (isSel) sel = site;
                _surface.Markers.Add(new SurfaceMapView.Marker { id = site.Id, kind = SurfaceMapView.Kind.Site, world = mapPosition, uncertainty = ExplorationService.Uncertainty(st.revealLevel), label = isSel ? what : null, selected = isSel });
                if (!globeSurvey && site.hasLandingHint)
                    _surface.Markers.Add(new SurfaceMapView.Marker { id = "landing:" + site.Id, kind = SurfaceMapView.Kind.Landing, world = new Vector2(site.landingHint.x, site.landingHint.z), label = "Landing site", selected = shuttleSite == site.Id });
                var id = site.Id;
                var row = new Button(() => { _selectedSite = id; Refresh(); }) { text = "" };
                row.AddToClassList("xa-term__row");
                if (isSel) row.AddToClassList("xa-term__row--sel");
                row.Add(new Label((shuttleSite == id ? "[shuttle] " : "") + what));
                row.Add(new Label($"{where}  |  depth ~{(st.revealLevel >= 2 ? $"{site.depth:0.#} m" : "?")}"));
                rows.Add(row);
            }
            if (!globeSurvey && Session.Waypoints != null)
                foreach (var w in Session.Waypoints.OnBody(b.Id))
                    _surface.Markers.Add(new SurfaceMapView.Marker { id = w.id, kind = SurfaceMapView.Kind.Waypoint, world = w.Xz,
                        label = w.name + (Session.Waypoints.IsTracked(w.id) ? " (tracked)" : ""), selected = w.id == _selectedSite || Session.Waypoints.IsTracked(w.id) });
            _surface.Clicked += id =>
            {
                _selRegion = null;
                if (string.IsNullOrEmpty(id)) { _selectedSite = null; Refresh(); return; }
                if (id.StartsWith("landing:")) { SetShuttleSite(id.Substring(8)); return; }
                _selectedSite = id; Refresh();
            };
            _surface.RegionClicked += rid => { _selRegion = rid; _selectedSite = null; _landMsg = null; Refresh(); };
            _surface.Dropped += world =>
            {
                if (globeSurvey) return;
                var w = Session.Waypoints?.AddCustom(b.Id, world);
                if (w == null) { _landMsg = Session.Waypoints != null && Session.Waypoints.CountOn(b.Id) >= DMI.Xenoarch.Exploration.WaypointService.MaxPerBody ? $"Waypoint list is full ({DMI.Xenoarch.Exploration.WaypointService.MaxPerBody})." : ""; Refresh(); return; }
                _selectedSite = w.id; _landMsg = $"Waypoint set: {w.name}"; Refresh();
            };
            Text(col, globeSurvey ? "Click a signature for details. Wheel zooms, drag or WASD pans, R resets."
                : "Red: dig-site signatures (circle = position uncertainty). Green: shuttle landing sites; click one to set the shuttle's destination. Wheel zooms, drag or WASD pans, R resets. Right-click to drop a waypoint.", "xa-term__dim");
            if (overlayOn && _selRegion != null) RegionPanel(col, x, b, survey);
            if (!globeSurvey && DMI.Xenoarch.Exploration.WaypointService.IsId(_selectedSite))
            {
                var info = new VisualElement(); info.AddToClassList("xa-ctx"); info.style.marginBottom = 8;
                MapSiteInfo.Fill(info, _selectedSite, b, MapSiteInfo.PlayerXz(),
                    track: () => { Session.Waypoints?.Track(_selectedSite); Refresh(); },
                    remove: () => { Session.Waypoints?.Remove(_selectedSite); _selectedSite = null; Refresh(); });
                col.Add(info);
            }
            else if (sel != null)
            {
                Text(col, $"Selected: {(x.Site(sel.Id).revealLevel >= 3 ? sel.displayName : "signature")}", "xa-term__h");
                var info = new VisualElement(); info.AddToClassList("xa-ctx"); info.style.marginBottom = 8;
                var known = KnownSites.Get(x, sel);
                var waypoint = Session.Waypoints?.FindForSite(b.Id, sel.Id);
                bool waypointTracked = waypoint != null && Session.Waypoints.IsTracked(waypoint.id);
                MapSiteInfo.Fill(info, sel.Id, b, globeSurvey ? null : MapSiteInfo.PlayerXz(),
                    setWaypoint: () =>
                    {
                        var w = Session.Waypoints?.AddOrTrackSite(b.Id, sel.Id,
                            globeSurvey ? known?.Label() ?? "Signature" : sel.displayName, known?.Map ?? Vector2.zero);
                        _landMsg = w == null ? $"Waypoint list is full ({DMI.Xenoarch.Exploration.WaypointService.MaxPerBody})." : $"Waypoint set: {w.name}";
                        if (w != null && !globeSurvey) _selectedSite = w.id;
                        Refresh();
                    }, waypointTracked: waypointTracked, waypointSaved: waypoint != null);
                col.Add(info);
                if (globeSurvey)
                {
                    if (waypoint != null)
                        Btn(info, "Remove waypoint", () => { Session.Waypoints.Remove(waypoint.id); _landMsg = null; Refresh(); });
                }
                else
                {
                    bool already = shuttleSite == sel.Id;
                    Btn(col, already ? "Shuttle will land here" : "Land the shuttle near this site", () => SetShuttleSite(sel.Id), !already);
                }
            }
            if (!string.IsNullOrEmpty(_landMsg)) Text(col, _landMsg, "xa-term__good");
            col.Add(rows);
            if (shown == 0) Text(col, bd.orbitalScanPasses == 0 ? "No scan data. Run an orbital scan." : "No anomalies resolved.", "xa-term__dim");
            if (hidden > 0 && bd.orbitalScanPasses > 0) Text(col, "Faint signals remain below the resolution threshold.", "xa-term__dim");
            Text(col, globeSurvey ? "Use the flight HUD to approach a signature and the handheld scanner on the surface to pinpoint it."
                : "Positions are landing-zone coordinates. Use the handheld scanner on the surface to pinpoint.", "xa-term__dim");
        }

        static Rect SurveyBounds(ExplorationService exploration, CelestialBodyDefinition body)
        {
            var rect = body.surfaceMapRect;
            if (rect.width <= 1f || rect.height <= 1f)
                rect = new Rect(-150f, -150f, 300f, 300f);
            foreach (var site in KnownSites.OnBody(exploration, body.Id))
            {
                float margin = Mathf.Max(20f, site.Uncertainty);
                rect.xMin = Mathf.Min(rect.xMin, site.Map.x - margin);
                rect.xMax = Mathf.Max(rect.xMax, site.Map.x + margin);
                rect.yMin = Mathf.Min(rect.yMin, site.Map.y - margin);
                rect.yMax = Mathf.Max(rect.yMax, site.Map.y + margin);
            }
            return rect;
        }

        Texture2D SurveyBackdrop(CelestialBodyDefinition body)
        {
            if (_surveyBackdrop != null && _backdropBody == body) return _surveyBackdrop;
            if (_surveyBackdrop != null) Destroy(_surveyBackdrop);
            var globe = !DMI.Xenoarch.SpaceFlight.TonysMoonLanding.IsBody(body) ? null :
                body.Id == "body.sol.moon"
                    ? DMI.Xenoarch.SpaceFlight.TonysMoonPlanetForgeHook.LoadMoonAlbedo?.Invoke()
                    : DMI.Xenoarch.SpaceFlight.TonysMoonPlanetForgeHook.LoadBodyAlbedo?.Invoke(body.Id);
            if (globe != null && globe.isReadable)
            {
                const int width = 256, height = 128;
                var globePixels = new Color[width * height];
                for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
                {
                    float lon = x / (float)(width - 1);
                    globePixels[y * width + x] = globe.GetPixelBilinear(Mathf.Repeat(1.25f - lon, 1f), y / (float)(height - 1));
                }
                _surveyBackdrop = new Texture2D(width, height, TextureFormat.RGBA32, false)
                    { name = body.displayName + " spherical survey", hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Clamp };
                _surveyBackdrop.SetPixels(globePixels); _surveyBackdrop.Apply(false, true);
                _backdropBody = body;
                return _surveyBackdrop;
            }
            const int size = 96;
            var pixels = new Color32[size * size];
            var random = new System.Random(body.seed);
            float offsetX = (float)random.NextDouble() * 100f;
            float offsetY = (float)random.NextDouble() * 100f;
            Color tint = Color.Lerp(body.mapColor, new Color(0.32f, 0.31f, 0.29f), 0.3f);
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = offsetX + x * 0.055f;
                float v = offsetY + y * 0.055f;
                float relief = Mathf.PerlinNoise(u, v) - Mathf.PerlinNoise(u + 0.08f, v + 0.08f);
                float grain = Mathf.PerlinNoise(u * 5f, v * 5f) - 0.5f;
                var color = tint * (0.72f + relief * 0.8f + grain * 0.18f);
                color.a = 1f;
                pixels[y * size + x] = color;
            }
            _surveyBackdrop = new Texture2D(size, size, TextureFormat.RGBA32, false)
                { name = body.displayName + " survey backdrop", hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Clamp };
            _surveyBackdrop.SetPixels32(pixels);
            _surveyBackdrop.Apply(false, true);
            _backdropBody = body;
            return _surveyBackdrop;
        }

        string _landMsg;

        // ------------------------------------------------------------------ Phase 2 M3: resource overlay
        /// <summary>Survey line, overlay filter chips, legend and the overlay toggle (left column).</summary>
        void SurveyPanel(VisualElement left, CelestialBodyDefinition b, ResourceSurveyService sv, SurveyLevel lvl)
        {
            var row = new VisualElement(); row.style.flexDirection = FlexDirection.Row; row.style.alignItems = Align.Center; row.style.flexShrink = 0; row.style.marginTop = 6; left.Add(row);
            var lab = new Label("SURVEY"); lab.AddToClassList("xa-svy__blevel"); lab.style.marginRight = 8; row.Add(lab);
            row.Add(SurveyWidgets.LevelChip(lvl));
            if (b.Id == ProtoB2130.BodyId && (sv.Profile(b.Id)?.entries.Count ?? 0) == 0 && lvl != SurveyLevel.None)
            {
                var pending = new Label(" SCAN RECORDED · RESOURCE DATA NOT YET AVAILABLE");
                pending.AddToClassList("xa-svy__blevel"); pending.style.whiteSpace = WhiteSpace.Normal; row.Add(pending);
                return;
            }
            int inside = sv.VisibleRegions(b.Id).Count, outside = sv.OutsideCoverage(b.Id).Count;
            string detail = lvl >= SurveyLevel.Mapped ? $" {inside} of {inside + outside} regions in coverage"
                : lvl == SurveyLevel.Surveyed ? " one more pass maps resource regions"
                : lvl == SurveyLevel.Sampled ? " run a pass to measure abundance" : " no survey data yet";
            var d = new Label(detail.ToUpperInvariant().Replace("  ", " ")); d.AddToClassList("xa-svy__blevel"); d.style.marginLeft = 8; d.style.whiteSpace = WhiteSpace.Normal; row.Add(d);
            if (lvl < SurveyLevel.Mapped) return;

            SurveyWidgets.Head(left, "Overlay", "Filter");
            if (FilterList(sv, b).IndexOf(_filter) < 0) _filter = "";
            var chips = new VisualElement(); chips.AddToClassList("xa-svy__chips"); left.Add(chips);
            foreach (var f in FilterList(sv, b))
            {
                var fid = f;
                bool strata = f == ResourceSurveyService.StrataFilter;
                string text = f == "" ? "All" : strata ? "Strata only" : sv.ItemName(f);
                chips.Add(SurveyWidgets.FilterChip(text, _filter == f, () => { _filter = fid; _selRegion = null; Refresh(); }, f == "" || strata ? null : f));
            }
            SurveyWidgets.Head(left, "Legend");
            Legend(left, "xa-svy__sw--field", "Surface field: harvestable nodes (slices = materials)");
            Legend(left, "xa-svy__sw--strata", "Strata: dig-site layers (excavate)");
            Legend(left, "xa-svy__sw--scan", "Orbital scan coverage");
            Legend(left, "xa-svy__sw--site", "Dig-site signature (existing)");
            var tog = Btn(left, sv.ShowOverlay ? "Overlay on  ·  O" : "Overlay off  ·  O", () => { sv.ShowOverlay = !sv.ShowOverlay; _selRegion = null; Refresh(); });
            tog.style.marginTop = 10;
        }

        static void Legend(VisualElement parent, string swatchClass, string text)
        {
            var r = new VisualElement(); r.AddToClassList("xa-svy__legend"); parent.Add(r);
            var sw = new VisualElement(); sw.AddToClassList("xa-svy__sw"); sw.AddToClassList(swatchClass); r.Add(sw);
            var l = new Label(text); l.AddToClassList("xa-svy__sub"); r.Add(l);
        }

        /// <summary>"" (all), each material present in a surface field, then strata only (when a strata region is visible).</summary>
        static List<string> FilterList(ResourceSurveyService sv, CelestialBodyDefinition b)
        {
            var list = new List<string> { "" };
            bool strata = false;
            foreach (var s in sv.Overlay(b.Id))
            {
                if (s.kind == ResourceRegionKind.DigSiteStrata) { strata = true; continue; }
                foreach (var id in s.itemIds) if (!list.Contains(id)) list.Add(id);
            }
            if (strata) list.Add(ResourceSurveyService.StrataFilter);
            return list;
        }

        void CycleFilter(ResourceSurveyService sv, CelestialBodyDefinition b)
        {
            var l = FilterList(sv, b); int i = l.IndexOf(_filter);
            _filter = l[(i + 1) % l.Count]; _selRegion = null;
        }

        void AddOverlay(SurfaceMapView map, ExplorationService x, CelestialBodyDefinition b, ResourceSurveyService sv)
        {
            foreach (var s in sv.Overlay(b.Id, _filter)) map.Regions.Add(ToRegion(sv, s, false));
            if (string.IsNullOrEmpty(_filter)) foreach (var s in sv.GhostOverlay(b.Id)) map.Regions.Add(ToRegion(sv, s, true));
            if (b.surfaceMapRect.width > 1f) { map.ScanCentre = b.surfaceMapRect.center; map.ScanRadius = x.OrbitalScanRadius; map.ScanDashed = true; }
        }

        SurfaceMapView.Region ToRegion(ResourceSurveyService sv, ResourceOverlayShape s, bool ghost)
        {
            bool strata = s.kind == ResourceRegionKind.DigSiteStrata;
            string label = null;
            if (ghost) label = "OUTSIDE COVERAGE";
            else if (strata) label = ("STRATA · " + StrataName(s.regionId, sv)).ToUpperInvariant();
            else if (s.regionId == _selRegion) label = (s.regionId.Contains(".zone.base") ? "BASE FIELD" : "SURFACE FIELD") + $" · {s.itemIds.Count} MATERIALS";
            return new SurfaceMapView.Region
            {
                id = s.regionId, label = label, world = s.centre, radius = s.radius, richness = s.richness,
                hatched = strata, ghost = ghost, selected = s.regionId == _selRegion,
                slices = s.tints != null && s.tints.Count > 0 ? s.tints.ToArray() : new[] { s.tint },
            };
        }

        string StrataName(string regionId, ResourceSurveyService sv)
        {
            foreach (var r in sv.VisibleRegions(Session.Exploration.CurrentBody.Id))
                if (r.id == regionId) { var t = sv.RegionTitle(r); return t.StartsWith("Strata: ") ? t.Substring(8) : t; }
            return "";
        }

        /// <summary>Selected-region panel under the map: title, centre / radius / richness, materials with bands, actions.</summary>
        void RegionPanel(VisualElement col, ExplorationService x, CelestialBodyDefinition b, ResourceSurveyService sv)
        {
            ResourceRegion reg = null;
            foreach (var r in sv.VisibleRegions(b.Id)) if (r.id == _selRegion) { reg = r; break; }
            if (reg == null) { _selRegion = null; return; }
            bool strata = reg.kind == ResourceRegionKind.DigSiteStrata;
            SurveyWidgets.Head(col, "Selected region");
            var panel = new VisualElement(); panel.AddToClassList("xa-m-panel"); panel.AddToClassList("xa-svy__region"); col.Add(panel);
            var title = new Label(sv.RegionTitle(reg)); title.AddToClassList("xa-svy__name"); panel.Add(title);
            var sub = new Label((strata ? "STRATA · DIG SITE" : reg.id.Contains(".zone.base") ? "SURFACE FIELD · BASE LANDING ZONE" : reg.id.Contains(".zone.") ? "SURFACE FIELD · LANDING ZONE" : "SURFACE FIELD")); sub.AddToClassList("xa-svy__src"); panel.Add(sub);
            string rich = reg.richness < 0.34f ? "low" : reg.richness < 0.67f ? "moderate" : "high";
            Text(panel, $"Centre ({reg.centre.x:0}, {reg.centre.y:0})  ·  radius {reg.radius:0} m  ·  richness {rich}", "xa-term__dim");
            var slots = new VisualElement(); slots.style.flexDirection = FlexDirection.Row; slots.style.flexWrap = Wrap.Wrap; slots.style.marginTop = 6; panel.Add(slots);
            var prof = sv.Profile(b.Id);
            foreach (var id in reg.itemIds)
            {
                var e = prof?.Entry(id);
                slots.Add(SurveyWidgets.Slot(id, e != null ? ResourceProfiles.BandText(e.Band) : null));
            }
            Text(panel, strata ? "Strata layers are found by excavating at the dig site; depth ranges are in the Nav survey view." : "Nodes cluster round landing zones; the rest are scattered across the map. Harvested nodes respawn.", "xa-term__dim");
            var centre = reg.centre; string rid = reg.id; string rname = sv.RegionTitle(reg);
            Btn(col, "Set waypoint at region", () =>
            {
                var w = Session.Waypoints?.AddCustom(b.Id, centre);
                _landMsg = w == null ? $"Waypoint list is full ({DMI.Xenoarch.Exploration.WaypointService.MaxPerBody})." : $"Waypoint set: {w.name}";
                Refresh();
            });
            int zi = rid.IndexOf(".zone.", System.StringComparison.Ordinal);
            if (zi >= 0)
            {
                string zone = rid.Substring(zi + 6); string siteId = zone == "base" ? "" : zone;
                bool already = (x.Ship.shuttleSiteId ?? "") == siteId;
                Btn(col, already ? "Shuttle will land here" : (zone == "base" ? "Land the shuttle at base" : "Land the shuttle at this field"), () => SetShuttleSite(siteId), !already);
            }
            if (!string.IsNullOrEmpty(_landMsg)) Text(col, _landMsg, "xa-term__good");
        }

        void SetShuttleSite(string siteId)
        {
            var x = Session.Exploration;
            x.Ship.shuttleSiteId = siteId ?? "";
            _landMsg = string.IsNullOrEmpty(siteId) ? "Shuttle set to the base landing zone." : "Shuttle landing site set. Take the shuttle at the airlock.";
            if (!string.IsNullOrEmpty(siteId)) _selectedSite = siteId;
            Refresh();
        }
    }
}

