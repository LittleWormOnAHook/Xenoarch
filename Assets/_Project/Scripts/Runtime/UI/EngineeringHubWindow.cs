using System;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Materials;
using DMI.Xenoarch.Ship;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// Engineering table hub on <c>P_Holo_Table_02</c> (not the navigation table
    /// <c>P_Holo_Table_04</c>). Tabs host the real Refiner, Crafting tree, artifact lab,
    /// upgrade tree and ship storage UIs. Chrome matches the approved mockups
    /// (<c>.xa-con</c>) and uses Inventory/Journal builders (<c>.xa-term</c>, <c>MUI</c>)
    /// inside each tab. Added at runtime by <see cref="ShipConsoleBootstrap"/>.
    /// </summary>
    public sealed class EngineeringHubWindow : TerminalWindow
    {
        public enum Tab { Refining, Crafting, Research, Upgrades, Storage }

        public static EngineeringHubWindow Instance { get; private set; }

        Tab _tab = Tab.Refining;
        StorageRole _storageRole = StorageRole.General;
        RefinerTerminal _refiner;
        ResearchTerminal _research;
        CraftingWindow _crafting;
        StorageTerminal _storageGeneral, _storageArtifacts, _storageEquipment;
        VisualElement _panel;
        bool _bound;

        protected override string PanelId => "terminal.engineering";
        public override string GetPrompt(in InteractionContext c) => "Use Engineering Hub";

        public static bool IsOpenOn(Tab tab) => Instance != null && Instance.IsOpen && Instance._tab == tab;

        /// <summary>Opens the hub on <paramref name="tab"/> (used by K / Inventory while aboard).</summary>
        public static bool OpenTo(Tab tab)
        {
            var hub = Instance ?? FindAnyObjectByType<EngineeringHubWindow>();
            if (hub == null)
            {
                Toast.Show("The Engineering Hub is on the ship's holotable.");
                return false;
            }
            var standalone = FindStandaloneCrafting();
            if (standalone != null && standalone.IsOpen) standalone.Close();
            if (ConsolePopup.Instance != null && ConsolePopup.Instance.IsOpen) ConsolePopup.Instance.Close();
            hub._tab = tab;
            if (hub.IsOpen) hub.Refresh();
            else hub.Open();
            return hub.IsOpen;
        }

        static CraftingWindow FindStandaloneCrafting()
        {
            foreach (var c in FindObjectsByType<CraftingWindow>(FindObjectsInactive.Exclude))
                if (c != null && !c.PanelHosted) return c;
            return null;
        }

        void Awake()
        {
            Instance = this;
            terminalName = "Engineering Hub";
            interactDistance = 2.5f;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            ReleasePanels();
        }

        protected override void EnsureUi()
        {
            base.EnsureUi();
            if (Root == null) return;
            Root.AddToClassList("xa-con-root");
            if (Window != null)
            {
                Window.AddToClassList("xa-con");
                Window.AddToClassList("xa-con--hub");
            }
            if (Body != null)
            {
                Body.AddToClassList("xa-con__stack");
                Body.style.flexDirection = FlexDirection.Column;
                Body.style.flexGrow = 1;
                Body.style.minHeight = 0;
            }
            var sheet = Resources.Load<StyleSheet>("UI/ConsolePopup");
            if (sheet != null && !Root.styleSheets.Contains(sheet)) Root.styleSheets.Add(sheet);
        }

        protected override void OnOpened()
        {
            EnsurePanels();
            ShareRoots();
            BindJobPanels(true);
            SyncPanels();
            if (Hint != null) Hint.text = HintFor(_tab);
        }

        protected override void OnClosed()
        {
            BindJobPanels(false);
            SyncPanels();
        }

        protected override void Update()
        {
            base.Update();
            if (!IsOpen) return;
            if (Time.unscaledTime - _openedAt < 0.2f) return;
            if (JournalReader.Blocking || ItemInspector.IsOpen || ItemInspector.ClosedThisFrame || OverflowPrompt.IsOpen) return;
            var kb = Keyboard.current;
            if (kb != null && kb.kKey.wasPressedThisFrame)
            {
                if (_tab != Tab.Crafting) { _tab = Tab.Crafting; Refresh(); }
            }
        }

        protected override void Tick()
        {
            ActivePanel()?.TickPanel();
        }

        protected override void Build(VisualElement body)
        {
            EnsurePanels();
            ShareRoots();
            SyncPanels();

            var eye = new VisualElement(); eye.AddToClassList("xa-con__eyebrow"); body.Add(eye);
            var mark = new Label("XENO"); mark.AddToClassList("xa-con__wordmark"); eye.Add(mark);
            var ship = new Label("MK-1  CONSTELLATION"); ship.AddToClassList("xa-con__sub"); ship.style.marginBottom = 0; eye.Add(ship);

            var pill = new Label(StatusText());
            pill.AddToClassList("xa-con__pill");
            if (_tab == Tab.Refining && Session?.Materials != null && Session.Materials.Busy)
                pill.AddToClassList("xa-con__pill--amber");
            body.Add(pill);

            var tabs = new VisualElement(); tabs.AddToClassList("xa-con__tabs"); body.Add(tabs);
            AddTab(tabs, Tab.Refining, "REFINING");
            AddTab(tabs, Tab.Crafting, "CRAFTING");
            AddTab(tabs, Tab.Research, "RESEARCH");
            AddTab(tabs, Tab.Upgrades, "UPGRADES");
            AddTab(tabs, Tab.Storage, "STORAGE");

            if (_tab == Tab.Storage)
            {
                var sub = new VisualElement(); sub.AddToClassList("xa-con__tabs"); sub.AddToClassList("xa-con__tabs--sub"); body.Add(sub);
                AddStorageSub(sub, StorageRole.General, "GENERAL");
                AddStorageSub(sub, StorageRole.Artifacts, "ARTIFACTS");
                AddStorageSub(sub, StorageRole.Equipment, "EQUIPMENT");
            }

            _panel = new VisualElement();
            _panel.AddToClassList("xa-con__hub-panel");
            _panel.style.flexGrow = 1;
            _panel.style.flexDirection = FlexDirection.Row;
            _panel.style.minHeight = 0;
            _panel.style.width = Length.Percent(100);
            _panel.style.overflow = Overflow.Hidden;
            body.Add(_panel);

            if (_tab == Tab.Crafting && _crafting != null) _crafting.UpgradesOnly = false;
            if (_tab == Tab.Upgrades && _crafting != null) _crafting.UpgradesOnly = true;

            var panel = ActivePanel();
            if (panel != null) panel.BuildPanel(_panel);
            else Text(_panel, "This tab is not available.", "xa-term__text");

            if (Hint != null) Hint.text = HintFor(_tab);
            if (TitleLabel != null) TitleLabel.text = "ENGINEERING  HUB";
        }

        void AddTab(VisualElement row, Tab tab, string label)
        {
            var b = new Button(() => { _tab = tab; Refresh(); }) { text = label };
            b.AddToClassList("xa-con__tab");
            if (tab == _tab) b.AddToClassList("xa-con__tab--on");
            row.Add(b);
        }

        void AddStorageSub(VisualElement row, StorageRole role, string label)
        {
            var b = new Button(() => { _storageRole = role; Refresh(); }) { text = label };
            b.AddToClassList("xa-con__tab");
            if (role == _storageRole) b.AddToClassList("xa-con__tab--on");
            row.Add(b);
        }

        string StatusText()
        {
            var s = Session;
            if (s == null) return "OFFLINE";
            switch (_tab)
            {
                case Tab.Refining:
                    var m = s.Materials;
                    if (m == null) return "REFINER  UNAVAILABLE";
                    int done = 0, run = 0;
                    foreach (var j in m.Jobs) { if (j.done) done++; else run++; }
                    if (done > 0) return $"BATCH READY    ·    {done} TO COLLECT";
                    if (run > 0) return $"{run} / {MaterialsService.RefinerSlots}  REFINING";
                    return "REFINER  IDLE";
                case Tab.Crafting:
                    return $"CRAFTING LEVEL  {s.CraftProgress.Level}    ·    {s.Economy.Credits:N0} CR    ·    ABOARD: SHIP WORKSHOP";
                case Tab.Upgrades:
                    return $"UPGRADES    ·    CRAFTING LEVEL  {s.CraftProgress.Level}    ·    {s.Economy.Credits:N0} CR";
                case Tab.Storage:
                    var hold = s.Hold(_storageRole);
                    int used = hold != null ? hold.Capacity - hold.FreeSlots : 0;
                    int cap = hold != null ? hold.Capacity : 0;
                    string name = _storageRole == StorageRole.General ? "GENERAL" : _storageRole.ToString().ToUpperInvariant();
                    return $"STORAGE  {name}    ·    {used} / {cap} SLOTS    ·    LEVEL {ShipHold.Level + 1}";
                default:
                    return s.Artifacts != null && s.Artifacts.Busy ? "LAB BUSY    ·    MK I" : "LAB IDLE    ·    MK I    ·    ONE OPERATION AT A TIME";
            }
        }

        static string HintFor(Tab tab) => tab switch
        {
            Tab.Crafting or Tab.Upgrades => "Q / E: branch   |   P: pin   |   Enter: craft   |   Esc / Tab / B: close",
            Tab.Storage => "LMB: move / drag   |   RMB: inspect   |   Esc / Tab / B: close",
            _ => "Esc / Tab / B: close"
        };

        TerminalWindow ActivePanel() => _tab switch
        {
            Tab.Refining => _refiner,
            Tab.Research => _research,
            Tab.Crafting or Tab.Upgrades => _crafting,
            Tab.Storage => _storageRole switch
            {
                StorageRole.Artifacts => _storageArtifacts,
                StorageRole.Equipment => _storageEquipment,
                _ => _storageGeneral
            },
            _ => _crafting
        };

        void EnsurePanels()
        {
            if (_refiner != null) return;
            var host = transform.Find("EngineeringHub_Panels");
            GameObject go;
            if (host != null) go = host.gameObject;
            else
            {
                go = new GameObject("EngineeringHub_Panels");
                go.transform.SetParent(transform, false);
            }

            _refiner = go.GetComponent<RefinerTerminal>() ?? go.AddComponent<RefinerTerminal>();
            _research = go.GetComponent<ResearchTerminal>() ?? go.AddComponent<ResearchTerminal>();
            Host(_refiner, "Refiner");
            Host(_research, "Research Laboratory");

            _crafting = FindStandaloneCrafting();
            if (_crafting == null)
            {
                _crafting = go.AddComponent<CraftingWindow>();
                _crafting.PanelHosted = true;
            }
            _crafting.PanelRefresh = Refresh;

            _storageGeneral = MakeStorage(go.transform, "Hub_Storage_General", StorageRole.General);
            _storageArtifacts = MakeStorage(go.transform, "Hub_Storage_Artifacts", StorageRole.Artifacts);
            _storageEquipment = MakeStorage(go.transform, "Hub_Storage_Equipment", StorageRole.Equipment);
        }

        static void Host(TerminalWindow w, string name)
        {
            w.PanelHosted = true;
            w.terminalName = name;
        }

        StorageTerminal MakeStorage(Transform parent, string goName, StorageRole role)
        {
            var t = parent.Find(goName);
            GameObject child;
            if (t != null) child = t.gameObject;
            else
            {
                child = new GameObject(goName);
                child.transform.SetParent(parent, false);
            }
            var st = child.GetComponent<StorageTerminal>() ?? child.AddComponent<StorageTerminal>();
            st.PanelHosted = true;
            st.roleFromName = false;
            st.role = role;
            st.lid = null;
            st.PanelRefresh = Refresh;
            st.terminalName = role == StorageRole.General ? "General Storage" : role + " Storage";
            return st;
        }

        void ShareRoots()
        {
            if (Root == null) return;
            _refiner?.ShareHostRoot(Root);
            _research?.ShareHostRoot(Root);
            _crafting?.ShareHostRoot(Root);
            _storageGeneral?.ShareHostRoot(Root);
            _storageArtifacts?.ShareHostRoot(Root);
            _storageEquipment?.ShareHostRoot(Root);
        }

        void BindJobPanels(bool bind)
        {
            if (_refiner == null) return;
            if (bind && !_bound)
            {
                _refiner.BindPanel();
                _research.BindPanel();
                _storageGeneral.BindPanel();
                _storageArtifacts.BindPanel();
                _storageEquipment.BindPanel();
                _bound = true;
            }
            else if (!bind && _bound)
            {
                _refiner.UnbindPanel();
                _research.UnbindPanel();
                _storageGeneral.UnbindPanel();
                _storageArtifacts.UnbindPanel();
                _storageEquipment.UnbindPanel();
                _bound = false;
            }
        }

        void SyncPanels()
        {
            if (_refiner != null)
            {
                _refiner.PanelActive = IsOpen && _tab == Tab.Refining;
                _refiner.PanelRefresh = Refresh;
            }
            if (_research != null)
            {
                _research.PanelActive = IsOpen && _tab == Tab.Research;
                _research.PanelRefresh = Refresh;
            }
            if (_crafting != null)
            {
                _crafting.UpgradesOnly = _tab == Tab.Upgrades;
                _crafting.PanelActive = IsOpen && (_tab == Tab.Crafting || _tab == Tab.Upgrades);
                _crafting.PanelRefresh = Refresh;
            }
            SyncStorage(_storageGeneral, StorageRole.General);
            SyncStorage(_storageArtifacts, StorageRole.Artifacts);
            SyncStorage(_storageEquipment, StorageRole.Equipment);
        }

        void SyncStorage(StorageTerminal st, StorageRole role)
        {
            if (st == null) return;
            st.PanelActive = IsOpen && _tab == Tab.Storage && _storageRole == role;
            st.PanelRefresh = Refresh;
        }

        void ReleasePanels()
        {
            if (_crafting != null)
            {
                _crafting.PanelActive = false;
                _crafting.UpgradesOnly = false;
                if (_crafting.PanelRefresh != null) _crafting.PanelRefresh = null;
            }
            BindJobPanels(false);
        }
    }
}
