using System;
using System.Collections.Generic;
using DMI.Xenoarch.Inventory;
using DMI.Xenoarch.Items;
using DMI.Xenoarch.Save;

namespace DMI.Xenoarch.Materials
{
    public enum ResourceFoundHow { Collected = 0, Surveyed = 1 }

    [Serializable] public sealed class FoundResource { public string itemId; public ResourceFoundHow how; public float at = -1f; }
    [Serializable] public sealed class ResourceDiscoveryState { public List<FoundResource> found = new List<FoundResource>(); }

    /// <summary>
    /// Phase 2 M4: which resources (materials) the player has found, first collected (backpack / crates) or surveyed
    /// (any body with a survey record: its profile's materials). Recipes unlock from these. Save key
    /// "materials.discovered" (new key, no migration). Older saves start empty and are back-filled from the survey
    /// records and the current stock on load, so nothing already found has to be found again.
    /// </summary>
    public sealed class ResourceDiscoveryService
    {
        public const string Key = "materials.discovered";
        public ResourceDiscoveryState State { get; private set; } = new ResourceDiscoveryState();
        public event Action Changed;
        /// <summary>(itemId, how) for each resource found for the first time (not raised while a save restores).</summary>
        public event Action<string, ResourceFoundHow> Found;
        public Func<float> Clock = () => 0f;

        readonly IItemLookup _items;
        readonly ItemPool _stock;
        readonly ResourceSurveyService _survey;
        readonly SaveService _saves;
        readonly HashSet<string> _set = new HashSet<string>();

        public ResourceDiscoveryService(IItemLookup items, ItemPool stock, ResourceSurveyService survey, SaveService saves)
        {
            _items = items; _stock = stock; _survey = survey; _saves = saves;
            saves?.Register(new JsonStateSection<ResourceDiscoveryState>(Key, 32, () => State, s =>
            {
                State = s ?? new ResourceDiscoveryState();
                if (State.found == null) State.found = new List<FoundResource>();
                _set.Clear();
                foreach (var f in State.found) if (f != null && !string.IsNullOrEmpty(f.itemId)) _set.Add(f.itemId);
                Rescan(false);
                Changed?.Invoke();
            }));
            if (_stock != null) foreach (var inv in _stock.All()) if (inv != null) inv.Changed += () => ScanStock(true);
            if (_survey != null) _survey.Changed += () => ScanSurvey(true);
        }

        public bool IsFound(string itemId) => !string.IsNullOrEmpty(itemId) && _set.Contains(itemId);
        public int FoundCount => _set.Count;
        public FoundResource Get(string itemId) { foreach (var f in State.found) if (f != null && f.itemId == itemId) return f; return null; }

        /// <summary>True when the id names a resource (a MaterialDefinition), the only items this service records.</summary>
        public bool IsResource(string itemId) => _items != null && _items.TryGetItem(itemId, out var d) && d is MaterialDefinition;

        /// <summary>Records a resource. Returns true when it is new.</summary>
        public bool Mark(string itemId, ResourceFoundHow how, bool announce = true)
        {
            if (string.IsNullOrEmpty(itemId) || _set.Contains(itemId) || !IsResource(itemId)) return false;
            _set.Add(itemId);
            State.found.Add(new FoundResource { itemId = itemId, how = how, at = Clock != null ? Clock() : -1f });
            if (announce && !(_saves != null && _saves.Applying)) Found?.Invoke(itemId, how);
            Changed?.Invoke();
            return true;
        }

        public int Rescan(bool announce) => ScanStock(announce) + ScanSurvey(announce);

        int ScanStock(bool announce)
        {
            int n = 0;
            if (_stock == null) return 0;
            var ids = new List<string>(_stock.Ids());
            foreach (var id in ids) if (Mark(id, ResourceFoundHow.Collected, announce)) n++;
            return n;
        }

        int ScanSurvey(bool announce)
        {
            int n = 0;
            if (_survey == null) return 0;
            var recs = new List<SurveyRecord>(_survey.State.records);
            foreach (var r in recs)
            {
                if (r == null || r.Level == SurveyLevel.None) continue;
                var p = _survey.Profile(r.bodyId);
                if (p == null) continue;
                foreach (var e in p.entries) if (Mark(e.itemId, ResourceFoundHow.Surveyed, announce)) n++;
            }
            return n;
        }

        /// <summary>DEV / Test All: every material counts as found (no announcements).</summary>
        public void MarkAll()
        {
            if (_items is ItemRegistry reg && reg.Entries != null)
                foreach (var e in reg.Entries) if (e is MaterialDefinition m) Mark(m.Id, ResourceFoundHow.Collected, false);
        }
    }
}
