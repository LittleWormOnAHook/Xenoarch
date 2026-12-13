using System;
using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Save;
using UnityEngine;

namespace DMI.Xenoarch.Materials
{
    /// <summary>How much of a body's resource profile the player has surveyed.</summary>
    public enum SurveyLevel
    {
        None = 0,
        /// <summary>Landed on it but never scanned from orbit: which materials are there, no amounts.</summary>
        Sampled = 1,
        /// <summary>One orbital pass: materials with abundance bands.</summary>
        Surveyed = 2,
        /// <summary>Two or more passes: abundance plus the resource regions inside orbital scan coverage.</summary>
        Mapped = 3,
    }

    [Serializable]
    public sealed class SurveyRecord
    {
        public string bodyId;
        public int level;
        /// <summary>Play seconds of the first record (-1 = recorded from an older save, time unknown).</summary>
        public float firstAt = -1f;
        public float lastAt = -1f;
        /// <summary><see cref="ResourceProfiles.FormulaVersion"/> when last updated.</summary>
        public int formula;
        public SurveyLevel Level => (SurveyLevel)Mathf.Clamp(level, 0, 3);
    }

    [Serializable]
    public sealed class SurveyState
    {
        public List<SurveyRecord> records = new List<SurveyRecord>();
        /// <summary>Bodies pinned for the Nav compare view (max <see cref="ResourceSurveyService.MaxCompare"/>).</summary>
        public List<string> compare = new List<string>();
        /// <summary>True = resource regions are hidden on the orbital scanner map (default false = shown). Older saves: shown.</summary>
        public bool hideOverlay;
    }

    /// <summary>One material across the compared bodies (null cell text = not surveyed there).</summary>
    public sealed class SurveyCompareRow
    {
        public string itemId;
        public string name;
        public readonly List<string> cells = new List<string>();
        public readonly List<float> values = new List<float>();
    }

    /// <summary>A resource region ready for a map overlay (world x/z, metres; tint from the material).</summary>
    public struct ResourceOverlayShape
    {
        public string regionId;
        public ResourceRegionKind kind;
        public Vector2 centre;
        public float radius;
        public float richness;
        public Color tint;
        public string label;
        /// <summary>Every material of the region (filtered to one when a filter is set) and its tint, in order.</summary>
        public List<string> itemIds;
        public List<Color> tints;
        /// <summary>Known to exist but outside orbital scan coverage (drawn dashed, no detail).</summary>
        public bool ghost;
    }

    /// <summary>
    /// Phase 2 M3 (section "survey.records", new key: older saves simply start empty and are back-filled from the
    /// orbital pass counts they already hold, no migration). The survey level of a body is derived from facts the game
    /// already keeps (orbital scan passes, landing); records only remember the best level reached, when, and the
    /// bodies pinned for comparison. Profiles come from <see cref="ResourceProfiles"/>, never from the save.
    /// </summary>
    public sealed class ResourceSurveyService
    {
        public const string Key = "survey.records";
        public const int MaxCompare = 3;

        public SurveyState State { get; private set; } = new SurveyState();
        public event Action Changed;
        /// <summary>Raised when a body reaches a higher survey level (body id, new level). Not raised by load back-fill.</summary>
        public event Action<string, SurveyLevel> Recorded;
        public Func<float> Clock;

        /// <summary>Overlay filter value meaning "dig-site strata only".</summary>
        public const string StrataFilter = "@strata";

        readonly SaveService _saves;
        readonly Core.XenoarchConfig _cfg;
        readonly ExplorationService _x;
        readonly Items.IItemLookup _items;

        public ResourceSurveyService(Core.XenoarchConfig cfg, ExplorationService exploration, Items.IItemLookup items, SaveService saves)
        {
            _cfg = cfg; _x = exploration; _items = items; _saves = saves;
            saves?.Register(new JsonStateSection<SurveyState>(Key, 30, () => State, s =>
            {
                State = s ?? new SurveyState();
                if (State.records == null) State.records = new List<SurveyRecord>();
                if (State.compare == null) State.compare = new List<string>();
                SyncAll(false);
                Changed?.Invoke();
            }));
            if (_x != null) _x.Changed += () => SyncCurrent();
        }

        // ------------------------------------------------------------------ profiles
        public ResourceProfile Profile(string bodyId)
        {
            var b = _x?.Galaxy != null ? _x.Galaxy.FindBody(bodyId) : null;
            return b == null ? null : ResourceProfiles.For(_cfg, b, _x.SitesOnBody(b.Id));
        }

        // ------------------------------------------------------------------ levels
        /// <summary>Level the current facts justify (orbital passes, landed now), regardless of the record.</summary>
        public SurveyLevel DerivedLevel(string bodyId)
        {
            if (_x == null || string.IsNullOrEmpty(bodyId)) return SurveyLevel.None;
            BodyDiscovery bd = null;
            foreach (var d in _x.Discovery.bodies) if (d != null && d.bodyId == bodyId) { bd = d; break; }
            int passes = bd != null ? bd.orbitalScanPasses : 0;
            if (passes >= 2) return SurveyLevel.Mapped;
            if (passes >= 1) return SurveyLevel.Surveyed;
            if (_x.Ship.landed && _x.Ship.currentBodyId == bodyId) return SurveyLevel.Sampled; // on the ground now (the record keeps it)
            return SurveyLevel.None;
        }

        public SurveyRecord Record(string bodyId)
        {
            if (string.IsNullOrEmpty(bodyId)) return null;
            foreach (var r in State.records) if (r != null && r.bodyId == bodyId) return r;
            return null;
        }

        public SurveyLevel Level(string bodyId) { var r = Record(bodyId); return r != null ? r.Level : SurveyLevel.None; }

        /// <summary>Raises the record to the derived level (never lowers it). Returns true when it went up.</summary>
        public bool Sync(string bodyId, bool announce = true) => Raise(bodyId, DerivedLevel(bodyId), announce);

        /// <summary>The player set foot on a body (shuttle descent or landing): at least Sampled. Idempotent.</summary>
        public bool NoteLanded(string bodyId) => Raise(bodyId, SurveyLevel.Sampled, true);

        bool Raise(string bodyId, SurveyLevel lvl, bool announce)
        {
            if (announce && _saves != null && _saves.Applying) announce = false; // no toasts for state restored by a load
            if (lvl == SurveyLevel.None) return false;
            var p = Profile(bodyId);
            if (p == null || (p.entries.Count == 0 && bodyId != ProtoB2130.BodyId)) return false; // Proto's resource content is not populated yet.
            var r = Record(bodyId);
            float now = announce && Clock != null ? Clock() : -1f;
            if (r == null) { r = new SurveyRecord { bodyId = bodyId, level = 0, firstAt = now }; State.records.Add(r); }
            if ((int)lvl <= r.level) return false;
            r.level = (int)lvl; if (announce || r.lastAt < 0f) r.lastAt = now; r.formula = ResourceProfiles.FormulaVersion;
            if (announce) Recorded?.Invoke(bodyId, lvl);
            Changed?.Invoke();
            return true;
        }

        void SyncCurrent() { var b = _x?.CurrentBody; if (b != null) Sync(b.Id); }

        /// <summary>Back-fills every body with orbital passes, plus the body the ship is landed on (load of older saves, idempotent).</summary>
        public int SyncAll(bool announce)
        {
            if (_x == null) return 0;
            int n = 0;
            var ids = new List<string>();
            foreach (var bd in _x.Discovery.bodies) if (bd != null && !string.IsNullOrEmpty(bd.bodyId) && !ids.Contains(bd.bodyId)) ids.Add(bd.bodyId);
            if (!string.IsNullOrEmpty(_x.Ship.currentBodyId) && !ids.Contains(_x.Ship.currentBodyId)) ids.Add(_x.Ship.currentBodyId);
            foreach (var id in ids) if (Sync(id, announce)) n++;
            return n;
        }

        // ------------------------------------------------------------------ what a level reveals
        /// <summary>Entries visible at the body's survey level (Sampled: ids only, abundance hidden).</summary>
        public bool AbundanceKnown(string bodyId) => Level(bodyId) >= SurveyLevel.Surveyed;

        /// <summary>Regions visible to the player: Mapped level and inside orbital scan coverage of the map centre.</summary>
        public List<ResourceRegion> VisibleRegions(string bodyId)
        {
            Split(bodyId, out var inside, out _);
            return inside;
        }

        /// <summary>Regions of a Mapped body that exist but lie outside orbital scan coverage (no detail is given).</summary>
        public List<ResourceRegion> OutsideCoverage(string bodyId)
        {
            Split(bodyId, out _, out var outside);
            return outside;
        }

        void Split(string bodyId, out List<ResourceRegion> inside, out List<ResourceRegion> outside)
        {
            inside = new List<ResourceRegion>(); outside = new List<ResourceRegion>();
            if (Level(bodyId) < SurveyLevel.Mapped) return;
            var p = Profile(bodyId);
            var b = _x.Galaxy.FindBody(bodyId);
            if (p == null || b == null) return;
            float radius = _x.OrbitalScanRadius;
            bool hasCentre = b.surfaceMapRect.width > 1f;
            var centre = b.surfaceMapRect.center;
            foreach (var r in p.regions)
            {
                if (r.kind == ResourceRegionKind.DigSiteStrata && !string.IsNullOrEmpty(r.siteId) && SiteReveal(r.siteId) <= 0) continue; // site not found yet
                if (hasCentre && (r.centre - centre).magnitude > radius + r.radius * 0.5f) outside.Add(r);
                else inside.Add(r);
            }
        }

        /// <summary>Player-facing name of a region ("Base landing field", "Strata: Buried Spire"); never names an unfound site.</summary>
        public string RegionTitle(ResourceRegion r)
        {
            if (r == null) return "";
            if (r.kind == ResourceRegionKind.DigSiteStrata) return "Strata: " + SiteName(r.siteId);
            if (r.id.Contains(".zone.base")) return "Base landing field";
            int k = r.id.IndexOf(".zone.", StringComparison.Ordinal);
            if (k >= 0) return "Landing field: " + SiteName(r.id.Substring(k + 6));
            int f = r.id.LastIndexOf(".field.", StringComparison.Ordinal);
            if (f >= 0 && int.TryParse(r.id.Substring(f + 7), out var n)) return "Surface field " + (n + 1);
            return "Surface field";
        }

        string SiteName(string siteId)
        {
            var def = _x.SiteDef(siteId);
            return def != null && SiteReveal(siteId) >= (int)SiteRevealLevel.Pinpointed ? def.displayName : "unresolved signature";
        }

        /// <summary>Overlay shapes for a surface map, optionally filtered to one material or <see cref="StrataFilter"/>.</summary>
        public List<ResourceOverlayShape> Overlay(string bodyId, string itemFilter = null)
        {
            var shapes = new List<ResourceOverlayShape>();
            foreach (var r in VisibleRegions(bodyId))
            {
                if (itemFilter == StrataFilter) { if (r.kind != ResourceRegionKind.DigSiteStrata) continue; }
                else if (!string.IsNullOrEmpty(itemFilter) && !r.itemIds.Contains(itemFilter)) continue;
                shapes.Add(Shape(r, itemFilter == StrataFilter ? null : itemFilter, false));
            }
            return shapes;
        }

        /// <summary>Dashed placeholders for regions outside coverage.</summary>
        public List<ResourceOverlayShape> GhostOverlay(string bodyId)
        {
            var shapes = new List<ResourceOverlayShape>();
            foreach (var r in OutsideCoverage(bodyId)) shapes.Add(Shape(r, null, true));
            return shapes;
        }

        ResourceOverlayShape Shape(ResourceRegion r, string itemFilter, bool ghost)
        {
            var ids = new List<string>(); var tints = new List<Color>(); var names = new List<string>();
            foreach (var id in r.itemIds)
            {
                if (!string.IsNullOrEmpty(itemFilter) && id != itemFilter) continue;
                var tint = Color.grey;
                if (_items != null && _items.TryGetItem(id, out var d) && d is MaterialDefinition m) tint = m.tint;
                ids.Add(id); tints.Add(tint); names.Add(Name(id));
            }
            return new ResourceOverlayShape
            {
                regionId = r.id, kind = r.kind, centre = r.centre, radius = r.radius, richness = r.richness,
                tint = tints.Count > 0 ? tints[0] : Color.grey, itemIds = ids, tints = tints, ghost = ghost,
                label = (r.kind == ResourceRegionKind.DigSiteStrata ? "Strata: " : "Surface: ") + string.Join(", ", names),
            };
        }

        public bool ShowOverlay { get => !State.hideOverlay; set { if (State.hideOverlay == !value) return; State.hideOverlay = !value; Changed?.Invoke(); } }

        public string ItemName(string id) => Name(id);

        // ------------------------------------------------------------------ compare (Nav)
        public bool IsPinned(string bodyId) => State.compare.Contains(bodyId);

        /// <summary>Pins a body for comparison. False when full or when it has no survey record.</summary>
        public bool Pin(string bodyId)
        {
            if (string.IsNullOrEmpty(bodyId) || State.compare.Contains(bodyId) || State.compare.Count >= MaxCompare || Level(bodyId) == SurveyLevel.None) return false;
            State.compare.Add(bodyId); Changed?.Invoke(); return true;
        }

        public bool Unpin(string bodyId) { bool ok = State.compare.Remove(bodyId); if (ok) Changed?.Invoke(); return ok; }

        /// <summary>Rows (one per material found on any compared body) with one cell per body, respecting survey levels:
        /// "?" not surveyed, "present" sampled only, else the abundance band; "-" surveyed and absent.</summary>
        public List<SurveyCompareRow> Compare(IList<string> bodyIds)
        {
            var rows = new List<SurveyCompareRow>();
            if (bodyIds == null) return rows;
            var order = new List<string>();
            foreach (var id in bodyIds)
            {
                if (Level(id) == SurveyLevel.None) continue;
                var p = Profile(id);
                if (p == null) continue;
                foreach (var e in p.entries) if (!order.Contains(e.itemId)) order.Add(e.itemId);
            }
            foreach (var item in order)
            {
                var row = new SurveyCompareRow { itemId = item, name = Name(item) };
                foreach (var id in bodyIds)
                {
                    var lvl = Level(id);
                    var e = lvl == SurveyLevel.None ? null : Profile(id)?.Entry(item);
                    if (lvl == SurveyLevel.None) { row.cells.Add("?"); row.values.Add(-1f); }
                    else if (e == null) { row.cells.Add("-"); row.values.Add(0f); }
                    else if (lvl == SurveyLevel.Sampled) { row.cells.Add("present"); row.values.Add(-1f); }
                    else { row.cells.Add(ResourceProfiles.BandText(e.Band)); row.values.Add(e.abundance); }
                }
                rows.Add(row);
            }
            return rows;
        }

        int SiteReveal(string siteId) { foreach (var st in _x.Discovery.sites) if (st != null && st.siteId == siteId) return st.revealLevel; return 0; }

        string Name(string id) => _items != null && _items.TryGetItem(id, out var d) && d != null ? d.DisplayNameOrId : id;
    }
}
