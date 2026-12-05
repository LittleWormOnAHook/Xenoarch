using System;
using System.Collections.Generic;
using System.Linq;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Crafting;
using DMI.Xenoarch.Items;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// Phase 2 M4 crafting tree (K, or "Open crafting tree" in the inventory). Built to the approved mockups m4a-m4c: a tab per
    /// branch, the crafting level bar, tiered nodes with arrows to their parents, "?" nodes with unlock hints, and a detail
    /// panel (requirements, Craft, Buy missing parts, Pin). All state comes from CraftingTree / CraftingService /
    /// CraftingProgress; nothing is stored here. Q / E change branch, P pins, Enter crafts, K / Esc close.
    /// </summary>
    public sealed class CraftingWindow : TerminalWindow
    {
        protected override string PanelId => "crafting.tree";
        protected override string BackgroundResource => "UI/Backgrounds/bg_crafting";
        public const float NodeW = 250f, NodeH = 90f, ColW = 296f, RowH = 110f, HeadH = 30f;

        static readonly (CraftBranch branch, string label, string glyph)[] BranchTabs =
        {
            (CraftBranch.Suit, "Suit", "ui-equipment"), (CraftBranch.Rover, "Rover", "nav-rover-buggy"), (CraftBranch.Ship, "Ship", "ship-starship"),
            (CraftBranch.DigTools, "Tools", "ui-upgrade"), (CraftBranch.Scanners, "Scanners", "nav-radar-dish"), (CraftBranch.Navigation, "Navigation", "nav-satellite"),
            (CraftBranch.Components, "Components", "ui-skill"), (CraftBranch.Refining, "Refining", "nav-refinery"), (CraftBranch.Equipment, "Equipment", "ui-equipment"),
        };

        /// <summary>When true (Engineering Hub Upgrades tab) the tree shows only upgrade recipes.</summary>
        public bool UpgradesOnly;

        CraftBranch _branch = CraftBranch.Suit;
        string _sel, _message;
        float _openTime, _nextRefresh;
        bool _hooked;
        ScrollView _sv; Vector2 _scroll;
        Dictionary<string, int> _depthOf = new Dictionary<string, int>();

        void Awake() { terminalName = "Crafting"; }

        /// <summary>Opens on <paramref name="recipeId"/> (its branch tab, node selected).</summary>
        public void OpenTo(string recipeId)
        {
            var r = Session?.Crafting?.Find(recipeId);
            if (r != null) { _branch = CraftingTree.BranchOf(r); _sel = r.Id; _scroll = Vector2.zero; }
            Open();
        }

        protected override void OnOpened() { _openTime = Time.unscaledTime; }

        protected override void Update()
        {
            base.Update();
            var s = Session; if (s == null) return;
            if (!_hooked)
            {
                _hooked = true;
                s.Crafting.Failed += (r, why) => { _message = $"{r?.Title}: {why}"; Refresh(); };
                s.Crafting.Crafted += _ => { _message = null; Refresh(); };
                s.CraftProgress.Changed += Refresh; s.ResourceDiscovery.Changed += Refresh; s.Upgrades.Changed += Refresh;
            }
            var kb = Keyboard.current; if (kb == null) return;
            if (IsOpen || PanelActive)
            {
                if (IsOpen && Time.unscaledTime - _openTime < 0.2f) return;
                if (IsOpen && kb.kKey.wasPressedThisFrame) { Close(); return; }
                var tabs = ActiveTabs();
                if (kb.qKey.wasPressedThisFrame || kb.eKey.wasPressedThisFrame) { Step(tabs, kb.qKey.wasPressedThisFrame ? -1 : 1); }
                else if (kb.pKey.wasPressedThisFrame) TogglePin();
                else if (kb.enterKey.wasPressedThisFrame) { var r = s.Crafting.Find(_sel); if (r != null && s.Crafting.Revealed(r)) { _message = null; s.Crafting.TryCraft(r); Refresh(); } }
            }
            else if (kb.kKey.wasPressedThisFrame && !UIState.BlocksGameplay)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
                if (scene == SceneNames.MainMenu || scene == SceneNames.Bootstrap || Scenes.SceneLoader.Busy) return;
                if (s.AboardShip) EngineeringHubWindow.OpenTo(EngineeringHubWindow.Tab.Crafting);
                else Open();
            }
        }

        protected override void Tick()
        {
            if (UIClickKit.Busy) return;
            if (Session.Crafting.Busy && Time.unscaledTime >= _nextRefresh) { _nextRefresh = Time.unscaledTime + 0.2f; Refresh(); }
        }

        List<CraftBranch> ActiveTabs()
        {
            var recs = Session.Crafting.Recipes.Where(r => r != null);
            if (UpgradesOnly) recs = recs.Where(r => r.IsUpgrade);
            var have = new HashSet<CraftBranch>(recs.Select(CraftingTree.BranchOf));
            return BranchTabs.Where(t => have.Contains(t.branch)).Select(t => t.branch).ToList();
        }

        void Step(List<CraftBranch> tabs, int dir)
        {
            if (tabs.Count == 0) return;
            int i = Mathf.Max(0, tabs.IndexOf(_branch));
            _branch = tabs[(i + dir + tabs.Count) % tabs.Count]; _scroll = Vector2.zero; _sel = null; Refresh();
        }

        void TogglePin()
        {
            var p = Session.CraftProgress; if (string.IsNullOrEmpty(_sel)) return;
            if (p.IsPinned(_sel)) p.Unpin(_sel);
            else if (!p.Pin(_sel)) _message = Session.Crafting.Revealed(Session.Crafting.Find(_sel)) ? $"Only {CraftingProgress.MaxPins} pins at a time" : "Can't pin an undiscovered recipe";
            Refresh();
        }

        // ---------------------------------------------------------------- build
        protected override void Build(VisualElement body)
        {
            if (_sv != null) _scroll = _sv.scrollOffset;
            var s = Session; var c = s.Crafting; var prog = s.CraftProgress;
            var tabs = ActiveTabs();
            if (!tabs.Contains(_branch) && tabs.Count > 0) _branch = tabs[0];
            if (Status != null) Status.text = (UpgradesOnly ? "Upgrades" : "Crafting level") + $" {prog.Level}   |   {s.Economy.Credits:N0} cr" + (s.AboardShip ? "   |   Aboard: ship workshop" : "   |   Ship workshop needs you aboard");
            if (Hint != null) Hint.text = "Q / E: branch   |   P: pin   |   Enter: craft   |   K / Esc: close";

            var nodesQ = CraftingTree.Build(c, prog).Where(n => n.branch == _branch);
            if (UpgradesOnly) nodesQ = nodesQ.Where(n => n.recipe != null && n.recipe.IsUpgrade);
            var nodes = nodesQ.ToList();
            if (UpgradesOnly && nodes.Count == 0)
            {
                var empty = new Label("No upgrades yet.");
                empty.AddToClassList("xa-term__text");
                body.Add(empty);
                return;
            }
            if (!string.IsNullOrEmpty(_sel) && nodes.All(n => n.recipe.Id != _sel)) _sel = null;
            if (_sel == null) _sel = (nodes.FirstOrDefault(n => n.state == CraftNodeState.Ready) ?? nodes.FirstOrDefault(n => n.state != CraftNodeState.Hidden) ?? nodes.FirstOrDefault())?.recipe.Id;

            var left = new VisualElement(); left.AddToClassList("xa-craft__left"); body.Add(left);
            var tabList = BranchTabs.Where(t => tabs.Contains(t.branch)).Select(t => (id: t.branch.ToString(), label: t.label, glyph: t.glyph)).ToList();
            MUI.Tabs(left, tabList, _branch.ToString(), id => { _branch = (CraftBranch)Enum.Parse(typeof(CraftBranch), id); _scroll = Vector2.zero; _sel = null; Refresh(); });

            var lv = new VisualElement(); lv.AddToClassList("xa-craft__level"); left.Add(lv);
            lv.Add(XenoarchIcons.Glyph("ui-level", "xa-craft__levelicon"));
            MUI.L(lv, $"CRAFTING LEVEL {prog.Level}", "xa-m-head__title");
            var bar = MUI.Bar(lv, prog.Progress01); bar.style.maxWidth = 420; bar.style.marginLeft = 16; bar.style.marginRight = 12;
            MUI.L(lv, prog.NextLevelXp < 0 ? $"{prog.Xp} XP  (MAX)" : $"{prog.Xp} / {prog.NextLevelXp} XP", "xa-m-dim");
            MUI.L(lv, "LEVELS UNLOCK HIGHER TIERS  |  ? = NOT DISCOVERED YET", "xa-craft__levelnote");

            _sv = new ScrollView(ScrollViewMode.VerticalAndHorizontal); _sv.AddToClassList("xa-craft__scroll"); left.Add(_sv);
            BuildTree(_sv.contentContainer, nodes);
            var off = _scroll;
            EventCallback<GeometryChangedEvent> restore = null;
            restore = _ => { _sv.scrollOffset = off; _sv.contentContainer.UnregisterCallback(restore); };
            _sv.contentContainer.RegisterCallback(restore);

            var right = new VisualElement(); right.AddToClassList("xa-craft__detail"); body.Add(right);
            var selNode = nodes.FirstOrDefault(n => n.recipe.Id == _sel);
            if (selNode != null) BuildDetail(right, selNode);
        }

        // Layout: one row per chain (an upgrade's levels, or a single item recipe); column = depth among in-branch parents.
        void BuildTree(VisualElement host, List<CraftNode> nodes)
        {
            var byId = nodes.ToDictionary(n => n.recipe.Id);
            var depth = new Dictionary<string, int>();
            int Depth(CraftNode n, int guard = 0)
            {
                if (depth.TryGetValue(n.recipe.Id, out var d)) return d;
                if (guard > 40) return 0;
                int m = 0;
                foreach (var p in n.parents) if (byId.TryGetValue(p, out var pn)) m = Mathf.Max(m, Depth(pn, guard + 1) + 1);
                return depth[n.recipe.Id] = m;
            }
            foreach (var n in nodes) Depth(n);
            _depthOf = depth;
            string ChainKey(CraftNode n) => n.recipe.IsUpgrade ? "u:" + n.recipe.upgradeId : "r:" + n.recipe.Id;
            var chains = nodes.GroupBy(ChainKey).OrderBy(g => g.Min(n => depth[n.recipe.Id])).ThenBy(g => nodes.IndexOf(g.First())).Select(g => g.Key).ToList();
            var pos = new Dictionary<string, Vector2>();
            int cols = 1;
            foreach (var n in nodes)
            {
                int col = depth[n.recipe.Id]; cols = Mathf.Max(cols, col + 1);
                pos[n.recipe.Id] = new Vector2(col * ColW, HeadH + chains.IndexOf(ChainKey(n)) * RowH);
            }
            host.style.width = cols * ColW + 20; host.style.height = HeadH + chains.Count * RowH + 20;

            for (int i = 0; i < cols; i++)
            {
                var t = MUI.L(host, "TIER " + UpgradeDefinition.Roman(i + 1), "xa-craft__tier");
                t.style.left = i * ColW;
            }
            var edges = new List<(Vector2 a, Vector2 b, bool lit, bool dashed)>();
            foreach (var n in nodes)
                foreach (var p in n.parents)
                    if (byId.TryGetValue(p, out var pn))
                    {
                        var a = pos[p] + new Vector2(NodeW, NodeH / 2f); var b = pos[n.recipe.Id] + new Vector2(0, NodeH / 2f);
                        edges.Add((a, b, pn.state == CraftNodeState.Done, n.state == CraftNodeState.Hidden));
                    }
            var lines = new VisualElement { pickingMode = PickingMode.Ignore }; lines.AddToClassList("xa-fill");
            lines.generateVisualContent += mgc =>
            {
                var pa = mgc.painter2D; pa.lineWidth = 2f;
                foreach (var e in edges)
                {
                    pa.strokeColor = e.lit ? new Color(0.41f, 0.87f, 0.84f, 0.6f) : new Color(0.91f, 0.89f, 0.82f, e.dashed ? 0.16f : 0.26f);
                    float mx = (e.a.x + e.b.x) * 0.5f;
                    pa.BeginPath(); pa.MoveTo(e.a); pa.BezierCurveTo(new Vector2(mx, e.a.y), new Vector2(mx, e.b.y), e.b); pa.Stroke();
                }
            };
            host.Add(lines);
            foreach (var n in nodes) host.Add(Node(n, pos[n.recipe.Id]));
        }

        VisualElement Node(CraftNode n, Vector2 at)
        {
            var id = n.recipe.Id;
            bool placeholder = n.recipe.IsUpgrade && UpgradeCatalog.IsPlaceholder(n.recipe.upgradeId);
            var b = new Button(() => { _sel = id; _message = null; Refresh(); }) { text = "" };
            b.AddToClassList("xa-craft__node");
            b.style.left = at.x; b.style.top = at.y;
            string st = n.state switch { CraftNodeState.Hidden => "hidden", CraftNodeState.Done => "done", CraftNodeState.Ready => "ready", CraftNodeState.Locked => "locked", _ => "need" };
            if (placeholder && n.state != CraftNodeState.Hidden && n.state != CraftNodeState.Done) st = "later";
            b.AddToClassList("xa-craft__node--" + st);
            if (id == _sel) b.AddToClassList("xa-craft__node--sel");

            if (n.state == CraftNodeState.Hidden)
            {
                var q = MUI.L(b, "?", "xa-craft__q"); q.pickingMode = PickingMode.Ignore;
            }
            else b.Add(NodeIcon(n.recipe, "xa-craft__icon"));
            var col = new VisualElement { pickingMode = PickingMode.Ignore };
            col.AddToClassList("xa-craft__body");
            var titleRow = new VisualElement { pickingMode = PickingMode.Ignore };
            titleRow.AddToClassList("xa-craft__title-row");
            MUI.L(titleRow, n.state == CraftNodeState.Hidden ? "UNDISCOVERED" : n.title.ToUpperInvariant(), "xa-craft__title").pickingMode = PickingMode.Ignore;
            string mark = st switch { "done" => "DONE", "ready" => "READY", "locked" => "LOCKED", "later" => "LATER", _ => null };
            if (mark != null) { var m = MUI.L(titleRow, mark, "xa-craft__mark", "xa-craft__mark--" + st); m.pickingMode = PickingMode.Ignore; }
            if (n.pinned) { var pin = MUI.L(titleRow, "PIN", "xa-craft__pin"); pin.pickingMode = PickingMode.Ignore; }
            col.Add(titleRow);
            string sub = n.state switch
            {
                CraftNodeState.Hidden => n.hint,
                CraftNodeState.Done => n.recipe.IsUpgrade ? UpgradeCatalog.Find(n.recipe.upgradeId)?.Effect(n.recipe.upgradeLevel) : "Crafted",
                CraftNodeState.Ready => n.recipe.IsUpgrade ? UpgradeCatalog.Find(n.recipe.upgradeId)?.Effect(n.recipe.upgradeLevel) : "Ready to craft",
                _ => n.hint,
            };
            MUI.L(col, sub ?? "", "xa-craft__sub").pickingMode = PickingMode.Ignore;
            b.Add(col);
            return b;
        }

        VisualElement NodeIcon(CraftRecipe r, string cls)
        {
            if (!r.IsUpgrade && Session.Items.TryGetItem(r.outputItemId, out var d) && d != null && d.icon != null)
            {
                var img = new VisualElement { pickingMode = PickingMode.Ignore }; img.AddToClassList(cls);
                XenoarchIcons.ApplyItem(img, d); return img;
            }
            return XenoarchIcons.Glyph(GlyphFor(r), cls);
        }

        static string GlyphFor(CraftRecipe r)
        {
            string up = r.upgradeId ?? "";
            if (up.StartsWith("ship.drive") || up == UpgradeCatalog.OuterDrive) return "ship-engine";
            if (up.StartsWith("ship.shield") || up == UpgradeCatalog.HeatShield) return "ship-shield";
            if (up == "ship.hold") return "ship-cargo";
            if (up == "shuttle.emergency") return "ship-shuttle";
            switch (CraftingTree.BranchOf(r))
            {
                case CraftBranch.Suit: case CraftBranch.Equipment: return "ui-equipment";
                case CraftBranch.Rover: return up == "rover.emergency" ? "nav-radar-dish" : "nav-rover-buggy";
                case CraftBranch.Ship: return "ship-starship";
                case CraftBranch.Scanners: return "nav-radar-dish";
                case CraftBranch.Navigation: return "nav-satellite";
                case CraftBranch.Refining: return "nav-refinery";
                case CraftBranch.Components: return "ui-skill";
                default: return "ui-upgrade";
            }
        }

        // ---------------------------------------------------------------- detail panel
        void BuildDetail(VisualElement right, CraftNode n)
        {
            var s = Session; var c = s.Crafting; var r = n.recipe;
            bool hidden = n.state == CraftNodeState.Hidden;
            var top = new VisualElement(); top.AddToClassList("xa-craft__dhead"); right.Add(top);
            if (hidden) { var q = MUI.L(top, "?", "xa-craft__q", "xa-craft__q--big"); }
            else top.Add(NodeIcon(r, "xa-craft__dicon"));
            var tcol = new VisualElement(); tcol.style.flexShrink = 1; tcol.style.flexGrow = 1; top.Add(tcol);
            var up = r.IsUpgrade ? UpgradeCatalog.Find(r.upgradeId) : null;
            MUI.L(tcol, $"{_branch.ToString().ToUpperInvariant()}  |  TIER {UpgradeDefinition.Roman((_depthOf.TryGetValue(r.Id, out var td) ? td : n.depth) + 1)}  |  {(r.IsUpgrade ? "UPGRADE" : "ITEM")}", "xa-m-dim");
            MUI.L(tcol, hidden ? "UNKNOWN RECIPE" : r.Title.ToUpperInvariant(), "xa-craft__dtitle");
            if (hidden) MUI.L(tcol, n.hint ?? "", "xa-craft__dhint");
            else if (up != null) MUI.L(tcol, up.Effect(r.upgradeLevel), "xa-craft__deffect");
            else MUI.L(tcol, $"Makes {r.outputAmount}x {c.Name(r.outputItemId)}", "xa-craft__deffect");

            if (hidden) MUI.L(right, "Collect or survey new resources to reveal this recipe." + (r.craftLevel > 1 ? $" It also needs crafting level {r.craftLevel}." : ""), "xa-m-dim").style.marginTop = 10;
            else if (!string.IsNullOrEmpty(r.description)) MUI.L(right, r.description, "xa-m-dim").style.marginTop = 10;

            var reqs = new List<CraftRequirement>(n.requirements);
            int met = reqs.Count(q => q.met);
            MUI.Head(right, hidden ? "To unlock" : "Requirements", hidden ? $"{c.DiscoverFound(r)} / {r.DiscoverNeeded} found" : $"{met} / {reqs.Count} met").style.marginTop = 12;
            var list = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden }; list.style.flexGrow = 1; list.style.minHeight = 0; right.Add(list);
            if (hidden)
            {
                int unknown = Mathf.Max(0, r.DiscoverNeeded - c.DiscoverFound(r));
                foreach (var res in r.discoverResources.Where(x => s.ResourceDiscovery.IsFound(x))) ReqRow(list, true, c.Name(res), "FOUND");
                for (int i = 0; i < unknown; i++) ReqRow(list, false, "Unknown resource", "NOT FOUND");
                if (r.craftLevel > 1) ReqRow(list, c.CraftLevel() >= r.craftLevel, $"Crafting level {r.craftLevel}", $"LV {Mathf.Min(c.CraftLevel(), 99)} / {r.craftLevel}");
                if (!c.Known(r)) ReqRow(list, false, "Find the blueprint", "UNKNOWN");
            }
            else foreach (var q in reqs) ReqRow(list, q.met, q.text, q.kind == CraftRequirementKind.Discover || q.kind == CraftRequirementKind.Station ? (q.met ? "OK" : "NO") : q.need > 1 || q.kind == CraftRequirementKind.Credits ? (q.kind == CraftRequirementKind.Credits ? $"{q.need:N0} cr" : $"{q.have} / {q.need}") : (q.met ? "DONE" : "NO"));
            if (!hidden) MUI.L(list, $"ON CRAFT: +{r.Xp} XP  |  {r.craftSeconds:0.#} s", "xa-m-dim").style.marginTop = 8;

            // gates this upgrade opens (Io landing, suit walk-outs, outer drive, ...)
            if (r.IsUpgrade && s.Gates != null)
            {
                var opens = s.Gates.Gates.Where(g => g.requirements.Any(q => q.kind == RequirementKind.Upgrade && q.id == r.upgradeId)).OrderBy(g => g.Id).ToList();
                if (opens.Count > 0)
                {
                    MUI.Head(list, "Opens", "From requirement gates").style.marginTop = 14;
                    foreach (var g in opens)
                    {
                        var ok = s.Gates.Check(g.Id).passed;
                        var row = new VisualElement(); row.AddToClassList("xa-craft__req");
                        var col = new VisualElement(); col.style.flexGrow = 1; col.style.flexShrink = 1; row.Add(col);
                        MUI.L(col, string.IsNullOrEmpty(g.action) ? g.Id : g.action, "xa-m-text");
                        MUI.L(col, g.hint, "xa-m-dim");
                        MUI.L(row, ok ? "OPEN" : "LOCKED", "xa-craft__reqright", ok ? "xa-craft__ok" : "xa-m-dim");
                        list.Add(row);
                    }
                }
            }
            if (c.Busy && c.Current == r) { MUI.L(right, $"Crafting: {r.Title}", "xa-m-text").style.marginTop = 8; MUI.Bar(right, c.Progress01, true); }
            if (!string.IsNullOrEmpty(_message)) MUI.L(right, _message, "xa-craft__warn").style.marginTop = 6;

            var btns = new VisualElement(); btns.AddToClassList("xa-craft__btns"); right.Add(btns);
            if (hidden) { Btn(btns, "Can't craft or pin an undiscovered recipe", null, false); return; }
            string why = c.MissingReason(r);
            if (n.state == CraftNodeState.Done) Btn(btns, "Installed", null, false);
            else
            {
                var craft = Btn(btns, why == null ? "Craft  [Enter]" : "Craft  |  " + why, () => { _message = null; c.TryCraft(r); Refresh(); }, why == null);
                if (why == null) craft.AddToClassList("xa-craft__btn--go");
                var offers = ComponentTrader.Quote(s, r);
                if (offers.Count > 0)
                {
                    int total = ComponentTrader.Total(offers);
                    string txt = "Buy missing parts  |  " + string.Join(", ", offers.Select(o => $"{o.missing} {c.Name(o.itemId)}")) + $"  |  {total:N0} cr";
                    Btn(btns, txt, () => { var err = ComponentTrader.Buy(s, offers); _message = err; Refresh(); }, s.Economy.CanAfford(total));
                    var unsold = r.ingredients.Where(i => s.Stock.Count(i.itemId) < i.count && offers.All(o => o.itemId != i.itemId)).Select(i => c.Name(i.itemId)).ToList();
                    if (unsold.Count > 0) MUI.L(btns, "Not sold: " + string.Join(", ", unsold), "xa-m-dim");
                }
            }
            bool pinned = s.CraftProgress.IsPinned(r.Id);
            if (n.state != CraftNodeState.Done) Btn(btns, pinned ? "Unpin from objectives  [P]" : "Pin to objectives  [P]", TogglePin).AddToClassList("xa-term__btn--ghost");
        }

        static void ReqRow(VisualElement list, bool ok, string text, string right)
        {
            var row = new VisualElement(); row.AddToClassList("xa-craft__req");
            var dot = new VisualElement(); dot.AddToClassList("xa-craft__dot"); dot.AddToClassList(ok ? "xa-craft__dot--ok" : "xa-craft__dot--no"); row.Add(dot);
            var l = MUI.L(row, text, "xa-m-text"); l.style.flexGrow = 1; l.style.flexShrink = 1;
            if (!ok) l.style.color = XenoarchPalette.SecondaryText;
            MUI.L(row, right, "xa-craft__reqright", ok ? "xa-craft__ok" : "xa-m-dim");
            list.Add(row);
        }
    }
}
