using System;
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
    /// Phase 2 M3: the Navigation terminal's "Resource survey" view. Left: surveyed bodies with level chips and pins (up to 3);
    /// middle: abundance comparison of the pinned bodies; right: the selected body's survey record. Data comes from
    /// <see cref="ResourceSurveyService"/>; nothing here is computed beyond presentation.
    /// </summary>
    public sealed partial class NavigationTerminal
    {
        const string DefaultHint = "Esc / Tab / B: close";
        const string SurveyHint = "E: next body   P: pin / unpin   M: regions on map   Esc: close";
        bool _survey;
        string _svyBody;

        protected override void Tick()
        {
            RefreshLiveShipMarker();
            if (!_survey) return;
            var kb = Keyboard.current; var sv = Session?.Survey;
            if (kb == null || sv == null) return;
            if (kb.eKey.wasPressedThisFrame)
            {
                var list = SurveyBodies(Session.Exploration, sv);
                if (list.Count > 0)
                {
                    int i = list.FindIndex(b => b.Id == _svyBody);
                    _svyBody = list[(i + 1) % list.Count].Id; Refresh();
                }
            }
            else if (kb.pKey.wasPressedThisFrame && !string.IsNullOrEmpty(_svyBody)) { TogglePin(sv, _svyBody); }
            else if (kb.mKey.wasPressedThisFrame && !string.IsNullOrEmpty(_svyBody) && sv.Level(_svyBody) >= SurveyLevel.Mapped) { sv.ShowOverlay = !sv.ShowOverlay; Refresh(); }
        }

        void TogglePin(ResourceSurveyService sv, string id)
        {
            if (sv.IsPinned(id)) sv.Unpin(id);
            else if (!sv.Pin(id)) _message = sv.Level(id) == SurveyLevel.None ? "Survey it first to pin it." : $"Only {ResourceSurveyService.MaxCompare} bodies can be compared. Unpin one first.";
            Refresh();
        }

        /// <summary>Bodies with a survey record (any system) first, then unsurveyed landable bodies of the current system.</summary>
        List<CelestialBodyDefinition> SurveyBodies(ExplorationService x, ResourceSurveyService sv)
        {
            var list = new List<CelestialBodyDefinition>();
            foreach (var r in sv.State.records)
            {
                var b = r != null && r.Level != SurveyLevel.None ? x.Galaxy.FindBody(r.bodyId) : null;
                if (b != null && !list.Contains(b)) list.Add(b);
            }
            list.Sort((a, b) => ((int)sv.Level(b.Id)).CompareTo((int)sv.Level(a.Id)));
            var sys = x.CurrentSystem;
            if (sys != null)
                foreach (var b in Ordered(sys))
                    if (!list.Contains(b) && b.HasLanding && b.kind != CelestialKind.Station && b.kind != CelestialKind.Star && x.IsDiscovered(b.Id)) list.Add(b);
            return list;
        }

        void BuildSurvey(VisualElement body, ExplorationService x)
        {
            var sv = Session.Survey;
            if (sv == null) { Text(body, "No survey data.", "xa-term__warn"); return; }
            var list = SurveyBodies(x, sv);
            if (_svyBody == null || !list.Exists(b => b.Id == _svyBody))
                _svyBody = list.Exists(b => b.Id == x.Ship.currentBodyId) ? x.Ship.currentBodyId : list.Count > 0 ? list[0].Id : null;
            var sel = _svyBody != null ? x.Galaxy.FindBody(_svyBody) : null;

            // ---------------- left: surveyed bodies
            var left = Col(body); ListCol(left); left.style.overflow = Overflow.Hidden;
            SurveyWidgets.Head(left, "Surveyed bodies", $"{sv.State.compare.Count} / {ResourceSurveyService.MaxCompare} pinned");
            var scroll = new ScrollView(); scroll.AddToClassList("xa-term__list"); left.Add(scroll);
            foreach (var b in list) scroll.Add(SurveyRow(x, sv, b));
            if (list.Count == 0) Text(scroll, "No survey data yet. Land on a body or run an orbital scan.", "xa-term__dim");
            Text(left, "Pin up to 3 bodies to compare. One orbital pass gives abundance; a second pass maps the resource regions inside scanner coverage.", "xa-term__dim");

            // ---------------- middle: compare
            var mid = Col(body, true);
            SurveyTabs(mid, x);
            var ids = new List<string>(sv.State.compare);
            if (ids.Count == 0 && sel != null && sv.Level(sel.Id) != SurveyLevel.None) ids.Add(sel.Id);
            var names = new List<string>();
            foreach (var id in ids) names.Add(x.Galaxy.FindBody(id)?.displayName ?? id);
            SurveyWidgets.Head(mid, "Compare · abundance", string.Join(" · ", names));
            BuildCompare(mid, x, sv, ids);

            // ---------------- right: selected record
            var right = Col(body); right.style.minHeight = 0; right.style.overflow = Overflow.Hidden;
            if (sel == null) { Text(right, "Select a surveyed body.", "xa-term__dim"); return; }
            BuildRecord(right, x, sv, sel);
        }

        void SurveyTabs(VisualElement col, ExplorationService x)
        {
            var tabs = new VisualElement(); tabs.AddToClassList("xa-m-tabs"); col.Add(tabs);
            Tab(tabs, "System map", false, () => { _survey = false; _galaxy = false; Refresh(); });
            if (x.GalaxyMapUnlocked) Tab(tabs, "Galaxy map", false, () => { _survey = false; _galaxy = true; Refresh(); });
            Tab(tabs, "Resource survey", true, null);
        }

        static void Tab(VisualElement tabs, string text, bool on, Action click)
        {
            var b = new Button(click) { text = text.ToUpperInvariant() }; b.AddToClassList("xa-m-tab"); if (on) b.AddToClassList("xa-m-tab--on");
            tabs.Add(b);
        }

        VisualElement SurveyRow(ExplorationService x, ResourceSurveyService sv, CelestialBodyDefinition b)
        {
            var lvl = sv.Level(b.Id);
            var row = new VisualElement(); row.AddToClassList("xa-svy__row");
            if (b.Id == _svyBody) row.AddToClassList("xa-svy__row--sel");
            if (lvl == SurveyLevel.None) row.AddToClassList("xa-svy__row--dim");
            var id = b.Id;
            var main = new Button(() => { _svyBody = id; _message = null; Refresh(); }) { text = "" }; main.AddToClassList("xa-svy__main");
            main.Add(XenoarchIcons.Glyph(b.kind == CelestialKind.Moon ? "nav-moon" : "nav-planet", "xa-svy__bodyicon"));
            var col = new VisualElement(); col.AddToClassList("xa-svy__col"); main.Add(col);
            var nm = new Label(b.displayName.ToUpperInvariant()); nm.AddToClassList("xa-svy__name"); col.Add(nm);
            var sub = new Label(RowSubtitle(x, sv, b, lvl)); sub.AddToClassList("xa-svy__sub"); col.Add(sub);
            main.Add(SurveyWidgets.LevelChip(lvl));
            row.Add(main);
            bool pinned = sv.IsPinned(b.Id);
            var pin = new Button(() => TogglePin(sv, id)) { text = "" }; pin.AddToClassList("xa-svy__pin");
            if (pinned) pin.AddToClassList("xa-svy__pin--on");
            pin.SetEnabled(lvl != SurveyLevel.None);
            pin.Add(pinned ? XenoarchIcons.Glyph("star", "xa-m-star") : XenoarchIcons.Glyph("star", "xa-m-star", "xa-m-star--off"));
            row.Add(pin);
            return row;
        }

        static string RowSubtitle(ExplorationService x, ResourceSurveyService sv, CelestialBodyDefinition b, SurveyLevel lvl)
        {
            switch (lvl)
            {
                case SurveyLevel.None: return "No survey data";
                case SurveyLevel.Sampled: return "Landed once · no orbital scan";
                default:
                    int n = sv.Profile(b.Id)?.entries.Count ?? 0;
                    if (n == 0 && b.Id == ProtoB2130.BodyId) return "Scan recorded · resource data not yet available";
                    return lvl == SurveyLevel.Mapped ? $"{n} materials · {sv.VisibleRegions(b.Id).Count} regions mapped" : $"{n} materials · regions need 1 more pass";
            }
        }

        void BuildCompare(VisualElement mid, ExplorationService x, ResourceSurveyService sv, List<string> ids)
        {
            var panel = new ScrollView(); panel.AddToClassList("xa-m-panel"); panel.style.flexGrow = 1; panel.style.minHeight = 0; mid.Add(panel);
            if (ids.Count == 0) { Text(panel, "Pin a surveyed body to compare it.", "xa-term__dim"); return; }
            var rows = sv.Compare(ids);
            rows.Sort((a, b) => Max(b.values).CompareTo(Max(a.values)));
            // header row
            var head = new VisualElement(); head.AddToClassList("xa-svy__trow"); head.AddToClassList("xa-svy__trow--head");
            var hm = new Label("MATERIAL"); hm.AddToClassList("xa-svy__matcol"); hm.AddToClassList("xa-svy__blevel"); head.Add(hm);
            foreach (var id in ids)
            {
                var c = new VisualElement(); c.AddToClassList("xa-svy__bcol");
                var n = new Label((x.Galaxy.FindBody(id)?.displayName ?? id).ToUpperInvariant()); n.AddToClassList("xa-svy__bname"); c.Add(n);
                var l = new Label(SurveyWidgets.LevelWord(sv.Level(id)).ToLowerInvariant()); l.AddToClassList("xa-svy__blevel"); c.Add(l);
                head.Add(c);
            }
            panel.Add(head);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var tr = new VisualElement(); tr.AddToClassList("xa-svy__trow"); if (i == 0) tr.AddToClassList("xa-svy__trow--hi");
                var mc = new VisualElement(); mc.AddToClassList("xa-svy__matcol");
                mc.Add(SurveyWidgets.MatIcon(r.itemId));
                var col = new VisualElement(); col.style.flexShrink = 1;
                var nm = new Label(r.name); nm.AddToClassList("xa-svy__name"); col.Add(nm);
                var src = SourceText(sv, ids, r.itemId); if (src != null) { var sl = new Label(src); sl.AddToClassList("xa-svy__src"); col.Add(sl); }
                mc.Add(col); tr.Add(mc);
                for (int k = 0; k < ids.Count; k++)
                {
                    var cell = new VisualElement(); cell.AddToClassList("xa-svy__bcol");
                    var lvl = sv.Level(ids[k]);
                    string t = r.cells[k];
                    if (t == "present") cell.Add(SurveyWidgets.Plain("PRESENT", "xa-svy__band", "xa-svy__band--low"));
                    else if (t == "-") cell.Add(SurveyWidgets.Plain(lvl >= SurveyLevel.Surveyed ? "— NOT FOUND" : "—"));
                    else if (t == "?") cell.Add(SurveyWidgets.Plain("?"));
                    else cell.Add(SurveyWidgets.BandCell(ResourceProfiles.BandOf(r.values[k]), r.values[k]));
                    tr.Add(cell);
                }
                panel.Add(tr);
            }
            var note = Text(panel, "Surface = harvestable nodes. Strata = found by excavating at dig sites (depth below the surface). \"Present\" = sampled on the ground, amounts unknown until an orbital scan.", "xa-term__dim");
            note.style.marginTop = 8; note.style.marginLeft = 12; note.style.marginRight = 12; note.style.marginBottom = 8;
        }

        static float Max(List<float> v) { float m = -2f; foreach (var f in v) if (f > m) m = f; return m; }

        /// <summary>"Surface · Strata 0.3–1.2 m" from the first compared body whose abundance is known; null otherwise.</summary>
        static string SourceText(ResourceSurveyService sv, List<string> ids, string itemId)
        {
            foreach (var id in ids)
            {
                if (!sv.AbundanceKnown(id)) continue;
                var e = sv.Profile(id)?.Entry(itemId); if (e == null) continue;
                var parts = new List<string>();
                if ((e.source & ResourceSource.SurfaceNodes) != 0) parts.Add("Surface");
                if ((e.source & ResourceSource.Strata) != 0) parts.Add($"Strata {e.minDepth:0.#}–{e.maxDepth:0.#} m");
                return parts.Count > 0 ? string.Join(" · ", parts) : null;
            }
            return null;
        }

        void BuildRecord(VisualElement right, ExplorationService x, ResourceSurveyService sv, CelestialBodyDefinition sel)
        {
            var lvl = sv.Level(sel.Id); int n = (int)lvl;
            SurveyWidgets.Head(right, $"{sel.displayName} · survey record", $"Level {n} / 3");
            var panel = new VisualElement(); panel.AddToClassList("xa-m-panel"); panel.style.paddingTop = 8; panel.style.paddingBottom = 8; panel.style.paddingLeft = 12; panel.style.paddingRight = 12; panel.style.flexShrink = 0; right.Add(panel);
            var barRow = new VisualElement(); barRow.style.flexDirection = FlexDirection.Row; barRow.style.alignItems = Align.Center; panel.Add(barRow);
            var bar = Bar(barRow, n / 3f); bar.parent.style.flexGrow = 1;
            var pct = new Label($"{Mathf.RoundToInt(n / 3f * 100f)}%"); pct.AddToClassList("xa-svy__blevel"); pct.style.marginLeft = 8; barRow.Add(pct);
            bool pendingResources = sel.Id == ProtoB2130.BodyId && (sv.Profile(sel.Id)?.entries.Count ?? 0) == 0;
            Text(panel, pendingResources && lvl != SurveyLevel.None ? "Scan recorded · resource data not yet available" : LevelDescription(lvl), "xa-term__text");
            var rec = sv.Record(sel.Id);
            if (rec != null && rec.firstAt >= 0f) Text(panel, $"First record {SurveyWidgets.Clock(rec.firstAt)} · last {SurveyWidgets.Clock(rec.lastAt)} play time", "xa-term__dim");

            var prof = sv.Profile(sel.Id);
            if (prof != null && prof.entries.Count > 0 && lvl >= SurveyLevel.Sampled)
            {
                SurveyWidgets.Head(right, "Top resources");
                var slots = new VisualElement(); slots.style.flexDirection = FlexDirection.Row; slots.style.flexWrap = Wrap.Wrap; slots.style.flexShrink = 0; right.Add(slots);
                var entries = new List<ResourceEntry>(prof.entries);
                entries.Sort((a, b) => b.abundance.CompareTo(a.abundance));
                for (int i = 0; i < entries.Count && i < 4; i++)
                    slots.Add(SurveyWidgets.Slot(entries[i].itemId, lvl >= SurveyLevel.Surveyed ? ResourceProfiles.BandText(entries[i].Band) : null));
            }
            Text(right, pendingResources && lvl != SurveyLevel.None ? "Resource generation for this prototype is not yet available." : NextStep(lvl, sv.VisibleRegions(sel.Id).Count), "xa-svy__next");
            if (!string.IsNullOrEmpty(_message)) Text(right, _message, "xa-term__good");
            var spacer = new VisualElement(); spacer.style.flexGrow = 1; right.Add(spacer);

            bool here = sel.Id == x.Ship.currentBodyId;
            if (!here) PlotRow(right, x, sel, false);
            else Text(right, "You are orbiting this body.", "xa-term__dim");
            bool mapped = lvl >= SurveyLevel.Mapped && !pendingResources;
            Btn(right, sv.ShowOverlay ? "Hide regions on map" : "Show regions on map", () => { sv.ShowOverlay = !sv.ShowOverlay; Refresh(); }, mapped);
            if (mapped) Text(right, "The overlay is drawn on the orbital scanner map.", "xa-term__dim");
            bool pinned = sv.IsPinned(sel.Id);
            Btn(right, pinned ? "Unpin" : "Pin for comparison", () => TogglePin(sv, sel.Id), pinned || lvl != SurveyLevel.None);
        }

        static string LevelDescription(SurveyLevel l) => l switch
        {
            SurveyLevel.Sampled => "Sampled: materials identified, amounts unknown",
            SurveyLevel.Surveyed => "Surveyed: materials and abundance",
            SurveyLevel.Mapped => "Mapped: abundance and resource regions",
            _ => "No survey data",
        };

        static string NextStep(SurveyLevel l, int regions) => l switch
        {
            SurveyLevel.None => "Land on it or run an orbital pass to start a survey record.",
            SurveyLevel.Sampled => "Run an orbital pass to measure abundance.",
            SurveyLevel.Surveyed => "Run one more orbital pass to map resource regions.",
            _ => $"{regions} resource region(s) are drawn on the orbital scanner map.",
        };
    }
}
