using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Ship navigation: system map + body list (discovery state), destination details, fuel cost, Travel (orbit
    /// change) and Land/Dock (leave the ship into the body's scene). Data: GalaxyDefinition + ExplorationService.
    /// </summary>
    public sealed partial class NavigationTerminal : TerminalWindow
    {
        protected override string PanelId => "terminal.navigation";
        protected override string BackgroundResource => "UI/Backgrounds/bg_navigation";
        string _selectedId;
        string _message;
        bool _galaxy;
        string _selectedSystemId;
        string _viewSystemId;   // system shown on the system map (dropdown); null = the ship's current system
        bool _sysMenuOpen;
        readonly MapView3D.ViewState _sysView = new MapView3D.ViewState();
        readonly MapView3D.ViewState _galView = new MapView3D.ViewState { pitch = 50f };
        string _sysViewFor;   // mapbounds: system id the system-map view was last framed for
        MapView3D _liveMap;
        bool _liveGalaxy;
        readonly Dictionary<string, Vector3> _placed = new Dictionary<string, Vector3>();
        float _systemMaxAU;

        void Reset() => terminalName = "Navigation Terminal";

        protected override void OnOpened() { _message = null; Session?.Survey?.SyncAll(false); _selectedId ??= Session?.Exploration.Ship.currentBodyId; }
        protected override void OnClosed() { _liveMap = null; }

        void RefreshLiveShipMarker()
        {
            if (_liveMap == null) return;
            var x = Session != null ? Session.Exploration : null;
            var s = SpaceFlightSettings.Active;
            if (_liveGalaxy) { SpaceMapShipMarker.PlaceOnGalaxyMap(_liveMap, x, s); SpaceMapShipMarker.PlaceCourseOnGalaxyMap(_liveMap, x, s); }
            else
            {
                var sys = ViewedSystem(x);
                SpaceMapShipMarker.PlaceOnSystemMap(_liveMap, x, sys, _placed, _systemMaxAU, s);
                SpaceMapShipMarker.PlaceCourseOnSystemMap(_liveMap, x, sys, _placed, s);
            }
            _liveMap.RefreshShip();
        }

        protected override void Build(VisualElement body)
        {
            var x = Session.Exploration;
            var cur = x.CurrentSystem;
            var sys = cur;
            if (!string.IsNullOrEmpty(_viewSystemId) && _viewSystemId != cur?.Id && x.IsNavSystemUnlocked(_viewSystemId))
                sys = x.Galaxy.FindSystem(_viewSystemId) ?? cur;
            bool remote = sys != cur;
            var course = x.PlottedBody;
            Status.text = $"{ShipTravel.LocationText(x)}   |   Fuel {x.Ship.fuel:0.#} / {x.Ship.fuelCapacity:0}" + (course != null ? $"   |   Course: {course.displayName}" : "");
            if (sys == null) { Text(body, "No star system data (run Xenoarch > Setup > 7. Phase 1B assets).", "xa-term__warn"); return; }
            if (_galaxy && !x.GalaxyMapUnlocked) _galaxy = false;
            if (Hint != null) Hint.text = _survey ? SurveyHint : DefaultHint;
            if (_survey) { BuildSurvey(body, x); return; }
            if (_galaxy) { BuildGalaxy(body, x, cur); return; }

            // --- left: list
            var left = Col(body); ListCol(left); left.style.overflow = Overflow.Hidden;
            SystemDropdown(left, x, sys);
            var list = new ScrollView(); list.AddToClassList("xa-term__list"); left.Add(list);
            if (Ordered(sys).Count == 0)
            {
                var star = new Button(() => { _selectedId = sys.Id; _message = null; Refresh(); }) { text = "" };
                star.AddToClassList("xa-term__row"); if (_selectedId == sys.Id) star.AddToClassList("xa-term__row--sel");
                star.Add(new Label(sys.displayName)); var st = new Label("star"); st.style.color = XenoarchPalette.SecondaryText; star.Add(st);
                list.Add(star);
                var facts = StarFacts.For(sys.Id);
                if (facts != null)
                    foreach (var pl in facts.planets)
                    {
                        var r = new VisualElement(); r.AddToClassList("xa-term__row"); r.AddToClassList("xa-term__row--child"); r.AddToClassList("xa-term__row--locked"); r.AddToClassList("xa-term__row--static");
                        r.Add(new Label(pl.name)); var t = new Label(pl.Candidate ? "candidate" : "planet"); t.style.color = XenoarchPalette.SecondaryText; r.Add(t);
                        list.Add(r);
                    }
                Text(list, "No survey data yet: only the star can be inspected.", "xa-term__dim");
            }
            foreach (var b in Ordered(sys))
            {
                bool known = x.IsDiscovered(b.Id);
                var row = new Button(() => { _selectedId = b.Id; _message = null; Refresh(); }) { text = "" };
                row.AddToClassList("xa-term__row");
                if (!string.IsNullOrEmpty(b.parentId)) row.AddToClassList("xa-term__row--child");
                if (b.Id == _selectedId) row.AddToClassList("xa-term__row--sel");
                if (b.Id == x.Ship.currentBodyId) row.AddToClassList("xa-term__row--here");
                if (!known) row.AddToClassList("xa-term__row--locked");
                var name = new Label((b.Id == x.Ship.currentBodyId ? "> " : "") + (known ? b.displayName : "Unknown object"));
                var tag = new Label(known ? Tag(x, b) : "?"); tag.style.color = XenoarchPalette.SecondaryText;
                row.Add(name); row.Add(tag);
                list.Add(row);
            }

            // --- middle: interactive map
            var mid = Col(body, true);
            MapHeader(mid, x, false);
            var map = new MapView3D(_sysView); mid.Add(map);
            map.LockCenter = true;   // mapbounds: system map stays centred
            string sysViewId = sys.Id;
            if (sysViewId != _sysViewFor) { _sysViewFor = sysViewId; _sysView.Reset(); }
            FillSystemMap(map, sys, x);
            _liveMap = map; _liveGalaxy = false;
            map.Clicked += id => { _selectedId = id; _message = null; Refresh(); };

            // --- right: details + actions
            var right = Col(body); right.style.minHeight = 0; right.style.overflow = Overflow.Hidden;
            if (remote)
            {
                var sb = sys.FindBody(_selectedId);
                if (sb != null) InfoSection(right, BodyInfo(x, sys, sb), 0, "xa-term__dim");
                else InfoSection(right, SystemInfo(x, cur ?? sys, sys), 0, "xa-term__dim");
                // t186u: interstellar jump to a body of the viewed system (flown from the helm like any course).
                var target = sb != null && sb.kind != CelestialKind.Star ? sb : ProceduralGalaxy.ArrivalBody(sys);
                if (target != null) PlotRow(right, x, target, true);
                else Text(right, $"No charted destination in {sys.displayName} yet.", "xa-term__dim");
                if (!string.IsNullOrEmpty(_message)) Text(right, _message, "xa-term__good");
                Btn(right, $"Back to {(cur != null ? cur.displayName : "current system")}", () => { _viewSystemId = null; _selectedId = x.Ship.currentBodyId; Refresh(); });
                return;
            }
            var sel = sys.FindBody(_selectedId) ?? x.CurrentBody;
            if (sel == null) return;
            InfoSection(right, BodyInfo(x, sys, sel), 0, "xa-term__dim");
            bool here = sel.Id == x.Ship.currentBodyId;
            if (!here)
            {
                PlotRow(right, x, sel, false);
            }
            else if (sel.HasLanding)
            {
                bool station = sel.kind == CelestialKind.Station;
                bool down = x.Ship.landed || x.Ship.docked;
                if (down) Text(right, station ? "Docked. Use the airlock to go aboard the station." : "Landed. Use the airlock to go outside.", "xa-term__good");
                bool busy = ShipLanding.Running;
                if (busy) Text(right, "Manoeuvre in progress...", "xa-term__warn");
                // t108u: planets are reached by shuttle only (shuttle bay / airlock "Take Shuttle"); the Nav terminal no
                // longer lands the ship. Stations still dock here; a ship already landed by an older save can take off.
                if (station || down)
                    Btn(right, station ? (down ? "Undock" : "Dock") : "Take off", () =>
                    {
                        if (ShipLanding.Begin(sel, !down, station)) { _message = null; Close(); }
                    }, !busy);
                else Text(right, "Landing zone surveyed. Take the shuttle from the shuttle bay or airlock to go down.", "xa-term__dim");
            }
            else Text(right, "In orbit. No surveyed landing zone here yet.", "xa-term__dim");
            if (!string.IsNullOrEmpty(_message)) Text(right, _message, "xa-term__good");
        }

        /// <summary>Fuel cost, reason it can't be flown, and Plot / Clear course (in-system hop or interstellar jump).</summary>
        void PlotRow(VisualElement right, ExplorationService x, CelestialBodyDefinition sel, bool interstellar)
        {
            float cost = x.FuelCost(sel);
            bool can = x.CanTravel(sel, out var why);
            if (interstellar || x.IsInterstellar(sel)) Text(right, $"Interstellar jump: {x.DistanceLy(sel):0.0} ly   |   drive range {x.FtlRangeLy:0.#} ly   |   fuel cost {cost:0.#}");
            else Text(right, $"Fuel cost {cost:0.#}"); // distance from the ship is in the info above
            if (!can) Text(right, why, "xa-term__warn");
            bool plotted = x.Ship.plottedBodyId == sel.Id;
            bool gated = !can && !plotted && BodyGates.TravelBlock(Session, sel, x.IsInterstellar(sel), false) != null;   // clickable: shows the requirement hint
            if (plotted) Text(right, "Course plotted. Engage the drive at the cockpit helm.", "xa-term__good");
            Btn(right, plotted ? "Clear course" : (x.IsInterstellar(sel) ? $"Plot jump: {sel.displayName}" : "Plot course"), () =>
            {
                if (plotted) { x.ClearCourse(); _message = null; }
                else if (gated) { BodyGates.TravelBlock(Session, sel, x.IsInterstellar(sel), true); return; }
                else if (x.PlotCourse(sel, out var r)) _message = $"Course to {sel.displayName} plotted. Go to the cockpit helm.";
                else _message = r;
                Refresh();
            }, can || plotted || gated);
        }

        /// <summary>Right-panel details for the selected body / system: title, info lines and description in a
        /// scroll area that takes the free height, so the actions added after it stay at the bottom.</summary>
        void InfoSection(VisualElement right, (string title, List<string> lines, string desc) info, int slot, string descCls)
        {
            Text(right, info.title, "xa-term__h");
            var sv = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            sv.style.flexGrow = 1; sv.style.flexShrink = 1; sv.style.minHeight = 0; sv.style.marginBottom = 6;
            right.Add(sv);
            foreach (var l in info.lines) { var lb = Text(sv, l); lb.style.whiteSpace = WhiteSpace.Normal; }
            if (!string.IsNullOrEmpty(info.desc)) { var d = Text(sv, info.desc, descCls); d.style.whiteSpace = WhiteSpace.Normal; d.style.marginTop = 4; }
        }

        static (string, List<string>, string) BodyInfo(ExplorationService x, StarSystemDefinition sys, CelestialBodyDefinition b)
        {
            var lines = new List<string>();
            bool known = x.IsDiscovered(b.Id);
            if (!known) return ("UNKNOWN OBJECT", new List<string> { "Not yet identified. Fly closer or scan the system." }, null);
            var parent = string.IsNullOrEmpty(b.parentId) ? null : sys.FindBody(b.parentId);
            lines.Add($"Type: {b.kind}{(parent != null ? $" of {parent.displayName}" : "")}");
            if (b.kind != CelestialKind.Station && b.kind != CelestialKind.Belt && b.radiusKm > 0f) lines.Add($"Radius {b.radiusKm:N0} km   Gravity {b.gravityG:0.##} g");
            if (b.environment != null) lines.Add($"Atmosphere: {b.environment.atmosphere}");
            if (b.kind != CelestialKind.Star)
            {
                lines.Add($"From the star: {(parent != null ? parent.orbitAU : b.orbitAU):0.###} AU{(b.orbitPeriodDays > 0f ? $"   Orbit {b.orbitPeriodDays:0.#} days" : "")}");
                if (x.CurrentBody != null && x.CurrentBody != b) lines.Add($"From the ship: {x.DistanceAU(x.CurrentBody, b):0.###} AU");
                else if (x.CurrentBody == b) lines.Add("The ship is here.");
            }
            int total = 0, revealed = 0, pinned = 0;
            foreach (var s in x.SitesOnBody(b.Id)) { total++; var st = x.Site(s.Id); if (st.revealLevel > 0) revealed++; if (st.revealLevel >= 3) pinned++; }
            var bd = x.Body(b.Id);
            if (b.HasLanding && b.kind != CelestialKind.Station)
                lines.Add(bd.orbitalScanPasses == 0 ? "Sites: not scanned yet (orbital scanner)" : $"Sites: {revealed} signature(s) found, {pinned} pinpointed ({bd.orbitalScanPasses} scan pass{(bd.orbitalScanPasses == 1 ? "" : "es")})");
            lines.Add($"Archaeological potential: {Potential(b.archaeologicalPotential)}");
            lines.Add($"Status: {(bd.visited ? "visited" : "not visited")}{(b.HasLanding ? (b.kind == CelestialKind.Station ? ", docking available" : ", landing zone surveyed") : ", orbit only")}");
            return (b.displayName.ToUpperInvariant(), lines, b.description);
        }

        static (string, List<string>, string) SystemInfo(ExplorationService x, StarSystemDefinition here, StarSystemDefinition s)
        {
            var lines = new List<string>
            {
                $"Star class {s.stellarClass}",
                s == here ? "Current system" : $"Distance {Vector3.Distance(here.galacticPosition, s.galacticPosition):0.0} ly",
                $"Known bodies: {s.BodyCount}",
                $"Archaeological potential: {Potential(s.archaeologicalPotential)}",
                $"Status: {(s == here ? "explored" : !string.IsNullOrEmpty(s.revealFact) ? "located from decoded Vael data" : "charted")}",
            };
            var f = StarFacts.For(s.Id);
            if (f != null) { lines.RemoveAll(l => l.StartsWith("Star class") || l.StartsWith("Known bodies")); lines.AddRange(StarFacts.Lines(f)); return (s.displayName.ToUpperInvariant(), lines, f.summary + (string.IsNullOrEmpty(s.revealNote) ? "" : " " + s.revealNote)); }
            return (s.displayName.ToUpperInvariant(), lines, s.revealNote);
        }

        static string Tag(ExplorationService x, CelestialBodyDefinition b)
        {
            if (b.kind == CelestialKind.Star) return "star";
            string t = b.HasLanding ? (b.kind == CelestialKind.Station ? "dock" : "landing") : "";
            if (x.Body(b.Id).visited) t = (t.Length > 0 ? t + " | " : "") + "visited";
            return t;
        }

        static string Potential(float p) => p <= 0f ? "none detected" : p < 0.3f ? "low" : p < 0.6f ? "moderate" : "high";

        static List<CelestialBodyDefinition> Ordered(StarSystemDefinition sys)
        {
            var roots = new List<CelestialBodyDefinition>();
            foreach (var b in sys.AllBodies) if (string.IsNullOrEmpty(b.parentId)) roots.Add(b);
            roots.Sort((a, c) => a.orbitAU.CompareTo(c.orbitAU));
            var result = new List<CelestialBodyDefinition>();
            foreach (var r in roots)
            {
                result.Add(r);
                foreach (var b in sys.AllBodies) if (b.parentId == r.Id) result.Add(b);
            }
            return result;
        }

        /// <summary>Header of the system list: "SOL SYSTEM v" toggles a palette-styled list of the Nav systems.
        /// Locked systems are greyed with a lock note; picking an unlocked one switches the system map to it.</summary>
        void SystemDropdown(VisualElement col, ExplorationService x, StarSystemDefinition sys)
        {
            var head = new Button(() => { _sysMenuOpen = !_sysMenuOpen; Refresh(); }) { text = "" };
            head.AddToClassList("xa-term__dropdown");
            if (_sysMenuOpen) head.AddToClassList("xa-term__dropdown--open");
            var hl = new Label($"{sys.displayName.ToUpperInvariant()} SYSTEM"); hl.AddToClassList("xa-term__dropdown-label");
            var arrow = new Label(_sysMenuOpen ? "\u25B2" : "\u25BC"); arrow.AddToClassList("xa-term__dropdown-arrow");
            head.Add(hl); head.Add(arrow); col.Add(head);
            if (!_sysMenuOpen) return;
            var menu = new VisualElement(); menu.AddToClassList("xa-term__dropdown-menu"); col.Add(menu);
            foreach (var (id, name) in x.NavDestinations())
            {
                bool open = x.IsNavSystemUnlocked(id);
                bool shown = id == sys.Id;
                string sid = id;
                var row = new Button(() =>
                {
                    if (!open) return;
                    _viewSystemId = sid == x.Ship.currentSystemId ? null : sid;
                    _sysMenuOpen = false; _selectedId = null; _message = null;
                    if (_viewSystemId == null) _selectedId = x.Ship.currentBodyId;
                    _sysView.Reset();
                    Refresh();
                }) { text = "" };
                row.AddToClassList("xa-term__row");
                row.AddToClassList("xa-term__dropdown-item");
                if (shown) row.AddToClassList("xa-term__row--sel");
                if (!open) { row.AddToClassList("xa-term__row--locked"); row.SetEnabled(false); }
                row.Add(new Label(name));
                var tag = new Label(!open ? "LOCKED" : id == x.Ship.currentSystemId ? "current" : "");
                tag.style.color = XenoarchPalette.SecondaryText; row.Add(tag);
                menu.Add(row);
            }
            Text(menu, "Locked systems open as the discovery chain reveals them.", "xa-term__dim");
        }

        void MapHeader(VisualElement col, ExplorationService x, bool galaxy)
        {
            var row = new VisualElement(); row.style.flexDirection = FlexDirection.Row; row.style.alignItems = Align.Center; col.Add(row);
            var sysBtn = Btn(row, "System map", () => { _galaxy = false; _survey = false; Refresh(); }, galaxy);
            sysBtn.style.minWidth = 130; sysBtn.style.marginRight = 6;
            if (x.GalaxyMapUnlocked) { var g = Btn(row, "Galaxy map", () => { _galaxy = true; _survey = false; Refresh(); }, !galaxy); g.style.minWidth = 130; g.style.marginRight = 6; }
            if (Session.Survey != null) { var sv = Btn(row, "Resource survey", () => { _survey = true; _galaxy = false; Refresh(); }); sv.style.minWidth = 150; sv.style.marginRight = 6; }
            var reset = Btn(row, "Reset view", () => { (galaxy ? _galView : _sysView).Reset(); if (galaxy) _galView.pitch = 50f; Refresh(); }); reset.style.minWidth = 120;
            Text(col, "LMB drag: rotate (all axes; near the edge rolls)   Q E / Shift+LMB: roll   RMB / MMB drag: pan   Ctrl+RMB: depth   Wheel: zoom at cursor   Click: select   Double-click: focus   R: reset", "xa-term__dim");
            if (galaxy) Text(col, "Milky Way backdrop is illustrative; system distances use navigation data.", "xa-term__dim");
        }

        /// <summary>Map units: star at the origin, planets on log-scaled orbits (radius 0..1), moons around their parent.</summary>
        StarSystemDefinition ViewedSystem(ExplorationService x)
        {
            if (x == null) return null;
            if (!string.IsNullOrEmpty(_viewSystemId) && x.Galaxy != null)
            {
                var sys = x.Galaxy.FindSystem(_viewSystemId);
                if (sys != null) return sys;
            }
            return x.CurrentSystem;
        }

        void FillSystemMap(MapView3D map, StarSystemDefinition sys, ExplorationService x)
        {
            map.Extent = 1.08f;
            _placed.Clear();
            if (sys == null) return;
            float maxAU = 0.1f;
            bool hasStar = false;
            foreach (var b in sys.AllBodies) { if (string.IsNullOrEmpty(b.parentId)) maxAU = Mathf.Max(maxAU, b.orbitAU); if (b.kind == CelestialKind.Star) hasStar = true; }
            if (!hasStar) // unsurveyed system: its star (the only clickable item) plus any published planets, display-only
            {
                map.Items.Add(new MapView3D.Item { id = sys.Id, pos = Vector3.zero, label = sys.displayName, color = StarColor(sys.stellarClass), size = 22f, alwaysLabel = true, selected = _selectedId == sys.Id });
                var f = StarFacts.For(sys.Id);
                if (f != null)
                {
                    float maxP = 0.05f; foreach (var pl in f.planets) maxP = Mathf.Max(maxP, pl.au);
                    int i = 0;
                    foreach (var pl in f.planets)
                    {
                        float r = 0.18f + 0.8f * Mathf.Log(1f + pl.au * 40f) / Mathf.Log(1f + maxP * 40f);
                        float ang = (i * 137.5f + 20f) * Mathf.Deg2Rad; i++;
                        var col = pl.Candidate ? XenoarchPalette.A(XenoarchPalette.Secondary, 0.5f) : XenoarchPalette.Secondary;
                        map.Rings.Add(new MapView3D.Ring { centre = Vector3.zero, radius = r, color = XenoarchPalette.A(XenoarchPalette.Secondary, pl.Candidate ? 0.12f : 0.25f) });
                        map.Items.Add(new MapView3D.Item { id = null, pos = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * r, label = pl.name + (pl.Candidate ? " ?" : ""), color = col, size = 7f, dim = pl.Candidate, alwaysLabel = true });
                    }
                }
            }
            var helio = new List<CelestialBodyDefinition>();
            var children = new List<CelestialBodyDefinition>();
            SpaceOrbitLayout.SplitBodies(sys, helio, children, out maxAU, out int ringCount, out _);
            var layout = new List<SpaceOrbitLayout.Helio>();
            var settings = SpaceFlightSettings.Active;
            SpaceOrbitLayout.ComputeHelio(helio, maxAU, ringCount, SpaceOrbitLayout.Spacing(settings), 1.0, layout);
            foreach (var h in layout)
            {
                var b = sys.FindBody(h.id);
                if (b == null) continue;
                if (h.visualNorm > 0f) map.Rings.Add(new MapView3D.Ring { centre = Vector3.zero, radius = h.visualNorm, color = XenoarchPalette.A(XenoarchPalette.Secondary, 0.32f) });
                var p = new Vector3(Mathf.Cos(h.angleRad), 0f, Mathf.Sin(h.angleRad)) * h.visualNorm;
                _placed[b.Id] = p;
                AddTerminalBody(map, x, b, p, child: false);
            }
            foreach (var b in children)
            {
                _placed.TryGetValue(b.parentId, out var pp);
                int idx = SpaceOrbitLayout.ChildIndex(children, b);
                float ang = SpaceOrbitLayout.ChildAngleRad(idx), rr = SpaceOrbitLayout.ChildMapRadius(idx);
                var p = pp + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * rr;
                map.Rings.Add(new MapView3D.Ring { centre = pp, radius = rr, color = XenoarchPalette.A(XenoarchPalette.Secondary, 0.16f) });
                _placed[b.Id] = p;
                AddTerminalBody(map, x, b, p, child: true);
            }
            _systemMaxAU = maxAU;
            SpaceMapShipMarker.PlaceOnSystemMap(map, x, sys, _placed, maxAU, settings);
            SpaceMapShipMarker.PlaceCourseOnSystemMap(map, x, sys, _placed, settings);
        }

        void AddTerminalBody(MapView3D map, ExplorationService x, CelestialBodyDefinition b, Vector3 p, bool child)
        {
            bool known = x.IsDiscovered(b.Id);
            map.Items.Add(new MapView3D.Item
            {
                id = b.Id, pos = p, label = known ? b.displayName : "?",
                color = known ? (b.mapColor.a > 0.01f ? b.mapColor : XenoarchPalette.Text) : XenoarchPalette.Secondary,
                size = b.kind == CelestialKind.Star ? 22f : child ? 6f : b.kind == CelestialKind.Belt ? 5f : 10f,
                selected = b.Id == _selectedId, here = b.Id == x.Ship.currentBodyId, dim = !known, alwaysLabel = !child,
            });
        }

        // ------------------------------------------------------------------ galaxy
        void BuildGalaxy(VisualElement body, ExplorationService x, StarSystemDefinition here)
        {
            var g = x.Galaxy;
            var known = new List<StarSystemDefinition>();
            // Core destinations (Sol, Proxima Centauri, Barnard's Star, Epsilon Eridani + DLC extras); legacy charted systems
            // (Alpha Centauri, Sirius) stay in the data for old saves but are not shown; a chain-revealed signal source
            // (Tau Ceti) still appears as a marker once its fact is decoded.
            foreach (var s in g.AllSystems)
                if (s == here || (x.IsSystemKnown(s) && (x.IsNavDestination(s.Id) || !string.IsNullOrEmpty(s.revealFact)))) known.Add(s);
            _selectedSystemId ??= here.Id;

            var left = Col(body); ListCol(left); left.style.overflow = Overflow.Hidden;
            Text(left, "KNOWN SYSTEMS", "xa-term__h");
            var list = new ScrollView(); list.AddToClassList("xa-term__list"); left.Add(list);
            foreach (var s in known)
            {
                var id = s.Id;
                var row = new Button(() => { _selectedSystemId = id; Refresh(); }) { text = "" };
                row.AddToClassList("xa-term__row");
                if (id == _selectedSystemId) row.AddToClassList("xa-term__row--sel");
                if (s == here) row.AddToClassList("xa-term__row--here");
                row.Add(new Label((s == here ? "> " : "") + s.displayName));
                bool dest = x.IsNavDestination(id);
                string status = s == here ? "current" : !dest ? "signal" : x.IsNavSystemUnlocked(id) ? "open" : "LOCKED";
                var tag = new Label($"{Vector3.Distance(here.galacticPosition, s.galacticPosition):0.0} ly  {status}"); tag.style.color = XenoarchPalette.SecondaryText; row.Add(tag);
                list.Add(row);
            }

            var mid = Col(body, true);
            MapHeader(mid, x, true);
            var map = new MapView3D(_galView); mid.Add(map);
            map.ClampGalaxyView = true;   // mapbounds: no zoom-out past the fit; galaxy stays in view
            _liveMap = map; _liveGalaxy = true;
            float ext = 2f;
            foreach (var s in known) ext = Mathf.Max(ext, (s.galacticPosition - here.galacticPosition).magnitude);
            map.GalaxyBackdrop = true;
            map.GalaxyRadius = Mathf.Max(25f, ext * 1.6f);
            map.GalaxyCenter = new Vector3(-map.GalaxyRadius * 0.4f, 0f, 0f) - here.galacticPosition;
            map.Extent = Mathf.Max(ext * 1.1f, map.GalaxyRadius * 1.4f);
            foreach (var s in known)
            {
                var p = s.galacticPosition - here.galacticPosition;
                bool signal = !string.IsNullOrEmpty(s.revealFact);
                map.Items.Add(new MapView3D.Item
                {
                    id = s.Id, pos = p, label = s.displayName + (signal ? "  [Vael signal]" : ""), alwaysLabel = true,
                    color = signal ? XenoarchPalette.Primary : StarColor(s.stellarClass),
                    size = s == here ? 12f : signal ? 11f : 8f, selected = s.Id == _selectedSystemId, here = s == here,
                });
            }
            SpaceMapShipMarker.PlaceOnGalaxyMap(map, x, SpaceFlightSettings.Active);
            SpaceMapShipMarker.PlaceCourseOnGalaxyMap(map, x, SpaceFlightSettings.Active);
            map.Clicked += id => { _selectedSystemId = id; Refresh(); };

            var right = Col(body); right.style.minHeight = 0; right.style.overflow = Overflow.Hidden;
            var sel = g.FindSystem(_selectedSystemId) ?? here;
            InfoSection(right, SystemInfo(x, here, sel), 1, "xa-term__good");
            if (sel != here)
            {
                float need = Mathf.Max(sel.minFtlRangeLy, Vector3.Distance(here.galacticPosition, sel.galacticPosition));
                Text(right, x.FtlRangeLy >= need ? "Within FTL range." : $"Out of range: needs a long-range drive ({need:0.0} ly, this ship {x.FtlRangeLy:0.#} ly).", "xa-term__warn");
                // t186u: interstellar jump to the system's arrival planet.
                var target = ProceduralGalaxy.ArrivalBody(sel);
                if (!x.IsNavSystemUnlocked(sel.Id)) Text(right, "Locked: fit the decoded navigation core at the research lab to plot jumps beyond Sol.", "xa-term__dim");
                else if (target != null) PlotRow(right, x, target, true);
                if (!string.IsNullOrEmpty(_message)) Text(right, _message, "xa-term__good");
            }
        }

        static Color StarColor(string cls)
        {
            char c = string.IsNullOrEmpty(cls) ? 'G' : char.ToUpperInvariant(cls[0]);
            switch (c)
            {
                case 'O': case 'B': return new Color(0.65f, 0.75f, 1f);
                case 'A': return new Color(0.85f, 0.9f, 1f);
                case 'F': return new Color(1f, 0.97f, 0.88f);
                case 'G': return new Color(1f, 0.92f, 0.7f);
                case 'K': return new Color(1f, 0.78f, 0.5f);
                default: return new Color(1f, 0.6f, 0.45f);
            }
        }
    }
}
