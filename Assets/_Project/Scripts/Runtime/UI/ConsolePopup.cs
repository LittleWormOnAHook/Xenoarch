using System.Globalization;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Inventory;
using DMI.Xenoarch.Objectives;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.SpaceFlight;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// Phase 1 mothership console pop-up (navy UITK, ~4 Hz live labels only while open).
    /// One instance, created by <see cref="ShipConsoleBootstrap"/>; never an E-target itself.
    /// </summary>
    public sealed class ConsolePopup : TerminalWindow
    {
        const float TickInterval = 0.25f;
        const string DefaultTab = "hull";
        static readonly string[] BridgeTabs = { "life", "hull", "comms", "scan", "power", "cargo" };
        static readonly string[] BridgeTabLabels = { "LIFE SUPPORT", "HULL", "COMMS", "SCAN", "POWER", "CARGO" };

        public static ConsolePopup Instance { get; private set; }

        ShipConsole _source;
        string _tab = DefaultTab;
        bool _confirmFuel;
        float _nextTick;
        Live _live;

        public override float GetPriority(in DMI.Xenoarch.Interaction.InteractionContext c) => -1f;
        public override string GetPrompt(in DMI.Xenoarch.Interaction.InteractionContext c) => "";
        protected override string PanelId => _source != null ? _source.panelId : "console.none";

        public static bool IsShowing(ShipConsole src) => Instance != null && Instance.IsOpen && Instance._source == src;

        public static void Show(ShipConsole src)
        {
            if (src == null) return;
            if (Instance == null) Instance = FindAnyObjectByType<ConsolePopup>();
            if (Instance == null)
            {
                var go = new GameObject("[Xenoarch] Console popup");
                DontDestroyOnLoad(go);
                Instance = go.AddComponent<ConsolePopup>();
            }
            Instance.Present(src);
        }

        void Awake()
        {
            if (Instance == null) Instance = this;
            terminalName = "Console";
        }

        void Present(ShipConsole src)
        {
            if (IsOpen) Close();
            _source = src;
            _confirmFuel = false;
            if (src.kind != ConsoleKind.BridgeStation) _tab = DefaultTab;
            terminalName = HeaderTitle(src);
            Open();
        }

        protected override void OnOpened()
        {
            if (Hint != null) Hint.text = "Esc / Tab / E / B: close";
            _nextTick = 0f;
        }

        protected override void OnClosed()
        {
            _confirmFuel = false;
            _live = null;
        }

        protected override void EnsureUi()
        {
            base.EnsureUi();
            if (Root == null) return;
            Root.AddToClassList("xa-con-root");
            if (Window != null) Window.AddToClassList("xa-con");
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

        protected override void Update()
        {
            base.Update();
            if (!IsOpen) return;
            if (Time.unscaledTime - _openedAt < 0.2f) return;
            if (JournalReader.Blocking || ItemInspector.IsOpen || ItemInspector.ClosedThisFrame || OverflowPrompt.IsOpen) return;
            var kb = Keyboard.current;
            if (kb != null && kb.eKey.wasPressedThisFrame) Close();
        }

        protected override void Tick()
        {
            if (!IsOpen || _live == null) return;
            if (Time.unscaledTime < _nextTick) return;
            _nextTick = Time.unscaledTime + TickInterval;
            ApplyLive();
        }

        protected override void Build(VisualElement body)
        {
            _live = new Live();
            if (_source == null)
            {
                Text(body, "No console.", "xa-con__sub");
                return;
            }
            switch (_source.kind)
            {
                case ConsoleKind.LiftSystems:
                case ConsoleKind.SystemsOverview:
                    BuildSystems(body, _source.kind == ConsoleKind.LiftSystems);
                    break;
                case ConsoleKind.Comms:
                    BuildComms(body);
                    break;
                case ConsoleKind.BridgeStation:
                    BuildBridge(body);
                    break;
                default:
                    Text(body, "This console is not in Phase 1.", "xa-con__sub");
                    break;
            }
        }

        static string HeaderTitle(ShipConsole src)
        {
            if (src == null) return "CONSOLE";
            return src.kind switch
            {
                ConsoleKind.LiftSystems => "LIFT  /  SYSTEMS",
                ConsoleKind.SystemsOverview => "SYSTEMS  /  OVERVIEW",
                ConsoleKind.Comms => "COMMS  /  TRAFFIC",
                ConsoleKind.BridgeStation => BridgeHeader(DefaultTab),
                _ => src.title.ToUpperInvariant()
            };
        }

        static string BridgeHeader(string tab) => tab switch
        {
            "cargo" => "CARGO  /  SAMPLES",
            "life" => "LIFE  SUPPORT",
            "comms" => "COMMS",
            "scan" => "SCAN",
            "power" => "POWER",
            _ => "HULL  INTEGRITY"
        };

        // ---------------------------------------------------------------- systems / lift
        void BuildSystems(VisualElement body, bool lift)
        {
            _live.pill = Pill(body, "");
            var grid = new VisualElement(); grid.AddToClassList("xa-con__grid"); body.Add(grid);

            _live.reactorStat = Tile(grid, "REACTOR", out _live.reactorSub, out _live.reactorBar, out _);
            _live.lsStat = Tile(grid, "LIFE SUPPORT", out _live.lsSub, out _, out var lsChip);
            Chip(lsChip, "PLACEHOLDER");
            _live.hullStat = Tile(grid, "HULL", out _live.hullSub, out _live.hullBar, out _);
            _live.commsStat = Tile(grid, "COMMS", out _live.commsSub, out _, out var commsChip);
            Chip(commsChip, "CHANNELS  NOT FITTED");
            _live.cargoStat = Tile(grid, "CARGO", out _live.cargoSub, out _live.cargoBar, out _);
            _live.shuttleStat = Tile(grid, "SHUTTLE", out _live.shuttleSub, out _live.shuttleBar, out _);

            if (lift)
            {
                var row = Section(body, "SHUTTLE PLATFORM", "BAY LIFT", amber: true);
                row.AddToClassList("xa-con__tile--wide");
                _live.liftStatus = new Label("");
                _live.liftStatus.AddToClassList("xa-con__sub");
                _live.liftStatus.style.fontSize = 16;
                _live.liftStatus.style.color = new Color(219 / 255f, 245 / 255f, 255 / 255f);
                row.Add(_live.liftStatus);
                _live.liftBtn = Btn("LOWER  PLATFORM", OnLiftClicked);
                _live.liftBtn.AddToClassList("xa-con__btn--primary");
                _live.liftBtn.style.width = 260;
                row.Add(_live.liftBtn);
            }

            var log = Section(body, "CAPTAIN'S LOG", "LIVE");
            log.style.width = new Length(100, LengthUnit.Percent);
            log.style.minHeight = 140;
            _live.logRoot = new VisualElement();
            log.Add(_live.logRoot);
            ApplyLive();
        }

        void OnLiftClicked()
        {
            var lift = _source != null ? _source.lift : null;
            if (lift == null || lift.Moving) return;
            lift.Toggle();
            ApplyLive();
        }

        // ---------------------------------------------------------------- comms
        void BuildComms(VisualElement body)
        {
            _live.pill = Pill(body, "");
            var split = new VisualElement(); split.AddToClassList("xa-con__split"); body.Add(split);
            var left = Section(split, "EMERGENCY FUEL", "LIVE", amber: true);
            left.AddToClassList("xa-con__col");
            left.style.width = new Length(62, LengthUnit.Percent);

            Text(left, "Call a fuel freighter to the ship.", "xa-con__sub").style.color = new Color(219 / 255f, 245 / 255f, 255 / 255f);
            Text(left, "Same service as Inventory  ·  double the station rate.", "xa-con__sub");

            var quote = new VisualElement(); quote.AddToClassList("xa-con__quote"); left.Add(quote);
            _live.fuelQuote = Text(quote, "", "xa-con__sub");
            _live.fuelQuote.style.color = new Color(219 / 255f, 245 / 255f, 255 / 255f);
            _live.fuelQuote.style.fontSize = 16;
            _live.fuelDetail = Text(quote, "", "xa-con__sub");

            var actions = new VisualElement();
            actions.style.flexDirection = FlexDirection.Row;
            actions.style.marginBottom = 16;
            left.Add(actions);
            _live.fuelBtn = Btn("CALL EMERGENCY FUEL DELIVERY", OnFuelPrimary);
            _live.fuelBtn.AddToClassList("xa-con__btn--primary");
            actions.Add(_live.fuelBtn);
            _live.fuelCancel = Btn("CANCEL", OnFuelCancel);
            _live.fuelCancel.AddToClassList("xa-term__btn--ghost");
            _live.fuelCancel.style.marginLeft = 12;
            actions.Add(_live.fuelCancel);

            Text(left, "AVAILABLE WHEN", "xa-con__h");
            _live.rulesRoot = new VisualElement(); left.Add(_live.rulesRoot);
            Text(left, "Also available from Inventory (I). Shuttle and rover entry points are not in this pass.", "xa-con__sub");

            var right = Section(split, "CHANNELS", "");
            right.AddToClassList("xa-con__col--side");
            var ph = new VisualElement(); ph.AddToClassList("xa-con__placeholder");
            right.Add(ph);
            Chip(ph, "PLACEHOLDER");
            Text(ph, "Channel list, relay, and signal strength are not fitted.", "xa-con__sub");
            ApplyLive();
        }

        void OnFuelPrimary()
        {
            if (EmergencyFuelService.IsPending)
            {
                if (!EmergencyFuelService.Cancel(out var msg)) Toast.Show(msg ?? "Couldn't cancel fuel delivery.", 3f);
                else Toast.Show(msg, 4f);
                _confirmFuel = false;
                ApplyLive();
                return;
            }
            if (!_confirmFuel)
            {
                if (!EmergencyFuelService.CanCall(out var why))
                {
                    Toast.Show(why ?? "Can't call emergency fuel.", 3.5f);
                    return;
                }
                _confirmFuel = true;
                ApplyLive();
                return;
            }
            _confirmFuel = false;
            if (!EmergencyFuelService.Request(EmergencyFuelService.Source.CommsTerminal, out var message))
                Toast.Show(message ?? "Can't call emergency fuel.", 3.5f);
            else Toast.Show(message, 4f);
            ApplyLive();
        }

        void OnFuelCancel()
        {
            _confirmFuel = false;
            ApplyLive();
        }

        // ---------------------------------------------------------------- bridge
        void BuildBridge(VisualElement body)
        {
            if (TitleLabel != null) TitleLabel.text = BridgeHeader(_tab);
            var meta = new VisualElement(); meta.AddToClassList("xa-con__station-meta"); body.Add(meta);
            Text(meta, _source != null && _source.port ? "BRIDGE STATION  ·  PORT" : "BRIDGE STATION  ·  STARBOARD", "xa-con__sub");
            var only = Text(meta, "INFORMATION ONLY", "xa-con__sub");
            only.AddToClassList("xa-con__only");

            var tabs = new VisualElement(); tabs.AddToClassList("xa-con__tabs"); body.Add(tabs);
            for (int i = 0; i < BridgeTabs.Length; i++)
            {
                string id = BridgeTabs[i];
                var b = new Button(() => SelectTab(id)) { text = BridgeTabLabels[i] };
                b.AddToClassList("xa-con__tab");
                if (id == _tab) b.AddToClassList("xa-con__tab--on");
                tabs.Add(b);
            }

            _live.page = new VisualElement();
            _live.page.style.flexGrow = 1;
            body.Add(_live.page);
            BuildBridgePage(_live.page);
            ApplyLive();
        }

        void SelectTab(string id)
        {
            if (_tab == id) return;
            _tab = id;
            if (TitleLabel != null) TitleLabel.text = BridgeHeader(_tab);
            Refresh();
        }

        void BuildBridgePage(VisualElement page)
        {
            switch (_tab)
            {
                case "cargo":
                    _live.pill = Pill(page, "");
                    var row = new VisualElement(); row.AddToClassList("xa-con__grid"); page.Add(row);
                    _live.holdTiles = new VisualElement[3];
                    _live.holdStats = new Label[3];
                    _live.holdBars = new VisualElement[3];
                    var names = new[] { "ARTIFACTS", "EQUIPMENT", "GENERAL" };
                    for (int i = 0; i < 3; i++)
                    {
                        var tile = new VisualElement(); tile.AddToClassList("xa-con__tile"); tile.AddToClassList("xa-con__tile--amber");
                        row.Add(tile);
                        var h = new Label(names[i]); h.AddToClassList("xa-con__h"); tile.Add(h);
                        var live = new Label("LIVE"); live.AddToClassList("xa-con__sub"); tile.Add(live);
                        var stat = new Label("0 / 0"); stat.AddToClassList("xa-con__stat"); stat.AddToClassList("xa-con__big");
                        stat.style.unityTextAlign = TextAnchor.MiddleCenter;
                        tile.Add(stat);
                        var slots = new Label("SLOTS"); slots.AddToClassList("xa-con__sub");
                        slots.style.unityTextAlign = TextAnchor.MiddleCenter;
                        tile.Add(slots);
                        var bar = new VisualElement(); bar.AddToClassList("xa-con__bar");
                        var fill = new VisualElement(); fill.AddToClassList("xa-con__bar-fill");
                        bar.Add(fill); tile.Add(bar);
                        _live.holdTiles[i] = tile;
                        _live.holdStats[i] = stat;
                        _live.holdBars[i] = fill;
                    }
                    var notes = Section(page, "NOTES", "");
                    notes.style.width = new Length(100, LengthUnit.Percent);
                    Text(notes, "This station is information only. Open the backpack with  I  or  Tab,  or use a storage crate to move items.", "xa-con__sub")
                        .style.color = new Color(219 / 255f, 245 / 255f, 255 / 255f);
                    Text(notes, "Payload mass and named locker states are not fitted — slot counts above are the live hold data.", "xa-con__sub");
                    break;

                case "hull":
                    _live.pill = Pill(page, "");
                    var sh = Section(page, "SHIELDS", "LIVE");
                    sh.style.width = new Length(100, LengthUnit.Percent);
                    sh.style.minHeight = 150;
                    _live.shieldStat = new Label(""); _live.shieldStat.AddToClassList("xa-con__big"); sh.Add(_live.shieldStat);
                    _live.shieldSub = Text(sh, "Hazards drain shields first.", "xa-con__sub");
                    _live.shieldBar = AddBar(sh, 0f);
                    var hu = Section(page, "HULL", "LIVE", amber: true);
                    hu.style.width = new Length(100, LengthUnit.Percent);
                    hu.style.minHeight = 150;
                    _live.hullStat = new Label(""); _live.hullStat.AddToClassList("xa-con__big"); hu.Add(_live.hullStat);
                    _live.hullSub = Text(hu, "Wreck if hull reaches 0.", "xa-con__sub");
                    _live.hullBar = AddBar(hu, 0f, amber: true);
                    var map = Section(page, "SECTION MAP", "");
                    map.style.width = new Length(100, LengthUnit.Percent);
                    map.style.flexGrow = 1;
                    var ph = new VisualElement(); ph.AddToClassList("xa-con__placeholder"); map.Add(ph);
                    Chip(ph, "PLACEHOLDER");
                    Text(ph, "Per-section hull is not fitted. Ship-wide shields and hull above are live.", "xa-con__sub");
                    break;

                default:
                    var title = _tab switch
                    {
                        "life" => "LIFE SUPPORT",
                        "comms" => "COMMS",
                        "scan" => "SCAN",
                        "power" => "POWER",
                        _ => _tab.ToUpperInvariant()
                    };
                    var box = Section(page, title, "");
                    box.style.width = new Length(100, LengthUnit.Percent);
                    box.style.flexGrow = 1;
                    var hole = new VisualElement(); hole.AddToClassList("xa-con__placeholder"); box.Add(hole);
                    Chip(hole, "PLACEHOLDER");
                    Text(hole, PlaceholderCopy(_tab), "xa-con__sub");
                    if (_tab == "life")
                    {
                        _live.lsSub = Text(hole, "", "xa-con__sub");
                    }
                    _live.pill = Pill(page, "INFORMATION ONLY  ·  NO ACTIONS FROM THIS STATION");
                    // pill at end looks wrong — insert at top
                    page.Insert(0, _live.pill);
                    break;
            }
        }

        static string PlaceholderCopy(string tab) => tab switch
        {
            "life" => "Cabin air loop is not fitted. Suit O2 / N2 / CO2 below are display-only helmet readings.",
            "comms" => "Channel list, relay, and signal strength are not fitted. The fuel freighter call lives on the Communication Terminal and in Inventory.",
            "scan" => "Live subsurface sweep is not fitted. Known sites stay on the orbital scanner and the map.",
            "power" => "Power-bus allocation is not fitted. Reactor output is not simulated.",
            _ => "Not fitted."
        };

        // ---------------------------------------------------------------- live values
        void ApplyLive()
        {
            if (_live == null) return;
            var s = Session;
            var x = s?.Exploration;
            var read = SpaceFlightReadout.Capture();
            string loc = x != null ? ShipTravel.LocationText(x) : "—";
            loc = (loc ?? "—").ToUpperInvariant();

            float fuel = 0, fuelCap = 0;
            if (x?.Ship != null) { fuel = x.Ship.fuel; fuelCap = x.Ship.fuelCapacity; }
            string fuelTxt = fuelCap > 0 ? $"{fuel:0} / {fuelCap:0}" : SpaceFlightReadout.NA;
            string shTxt = read.hasShields ? read.shieldText : SpaceFlightReadout.NA;
            string huTxt = read.hasHull ? read.hullText : SpaceFlightReadout.NA;
            string shuttle = ShuttleLine(x, out float shuttle01, out string shuttleStat);
            HoldsSummary(s, out int used, out int cap, out var holdUsed, out var holdCap);
            string cargoTxt = cap > 0 ? $"{used} / {cap} HOLD SLOTS" : "NO HOLD";

            if (_live.pill != null && _source != null)
            {
                if (_source.kind == ConsoleKind.Comms)
                {
                    string inbound = EmergencyFuelService.IsPending
                        ? $"DELIVERY INBOUND  ·  ETA {EmergencyFuelService.FormatEta(EmergencyFuelService.RemainingSeconds())}"
                        : "NO DELIVERY INBOUND";
                    int cr = s?.Economy != null ? s.Economy.Credits : 0;
                    _live.pill.text = $"{loc}  ·  {cr.ToString("N0", CultureInfo.InvariantCulture)} CR  ·  SHIP TANK  {fuelTxt}  ·  {inbound}";
                }
                else if (_source.kind == ConsoleKind.BridgeStation && _tab == "cargo")
                    _live.pill.text = $"SHIP HOLDS  ·  {used} / {cap} SLOTS IN USE  ·  THREE CRATES ABOARD";
                else if (_source.kind == ConsoleKind.BridgeStation && _tab == "hull")
                {
                    bool ok = (!read.hasShields || read.shield01 >= 0.999f) && (!read.hasHull || read.hull01 >= 0.999f);
                    _live.pill.text = $"SHIP-WIDE  ·  SHIELDS  {shTxt}  ·  HULL  {huTxt}  ·  {(ok ? "NO DAMAGE" : "DAMAGE")}";
                }
                else if (_source.kind == ConsoleKind.LiftSystems || _source.kind == ConsoleKind.SystemsOverview)
                    _live.pill.text = $"{loc}  ·  FUEL  {fuelTxt}  ·  SHIELDS  {shTxt}  ·  HULL  {huTxt}  ·  SHUTTLE {shuttleStat}";
            }

            SetStat(_live.reactorStat, fuelCap > 0 ? "ONLINE" : "NO DATA", fuelCap > 0 && fuel / Mathf.Max(0.001f, fuelCap) <= 0.15f);
            SetSub(_live.reactorSub, $"FUEL  {fuelTxt}");
            SetBar(_live.reactorBar, fuelCap > 0 ? fuel / fuelCap : 0f);

            if (_live.lsStat != null) { _live.lsStat.text = "NOT FITTED"; _live.lsStat.EnableInClassList("xa-con__stat--label", true); }
            SetSub(_live.lsSub, $"Cabin air loop  ·  no cabin sim yet    ·    SUIT O2  {HelmetHud.O2 * 100f:0}%  (display only)");

            if (_live.hullStat != null && _source != null && _source.kind != ConsoleKind.BridgeStation)
            {
                _live.hullStat.text = (read.hasHull && read.hull01 < 0.999f) ? "BREACHED" : "SEALED";
                SetSub(_live.hullSub, $"SHIELDS  {shTxt}    HULL  {huTxt}");
                SetBar(_live.hullBar, read.hasHull ? read.hull01 : 0f);
            }
            else if (_source != null && _source.kind == ConsoleKind.BridgeStation && _tab == "hull")
            {
                if (_live.shieldStat != null) _live.shieldStat.text = shTxt;
                SetSub(_live.shieldSub, read.hasShields
                    ? (read.shield01 >= 0.999f ? "FULL  ·  hazards drain shields first" : "Hazards drain shields first")
                    : "Shield data is not available.");
                SetBar(_live.shieldBar, read.hasShields ? read.shield01 : 0f);
                if (_live.hullStat != null) _live.hullStat.text = huTxt;
                SetSub(_live.hullSub, read.hasHull
                    ? (read.hull01 >= 0.999f ? "FULL  ·  wreck if hull reaches 0" : "Wreck if hull reaches 0")
                    : "Hull data is not available.");
                SetBar(_live.hullBar, read.hasHull ? read.hull01 : 0f, read.hasHull && read.hull01 < 0.6f);
            }

            if (_live.commsStat != null)
            {
                _live.commsStat.text = EmergencyFuelService.IsPending ? "INBOUND" : "IDLE";
                _live.commsStat.EnableInClassList("xa-con__stat--label", !EmergencyFuelService.IsPending);
                SetSub(_live.commsSub, EmergencyFuelService.IsPending
                    ? $"Fuel delivery  ·  ETA {EmergencyFuelService.FormatEta(EmergencyFuelService.RemainingSeconds())}"
                    : "No inbound fuel");
            }

            SetStat(_live.cargoStat, used > 0 ? "STOWED" : "EMPTY", used > cap * 0.6f && cap > 0);
            SetSub(_live.cargoSub, cargoTxt);
            SetBar(_live.cargoBar, cap > 0 ? used / (float)cap : 0f, used > cap * 0.6f && cap > 0);

            if (_live.shuttleStat != null)
            {
                _live.shuttleStat.text = shuttleStat;
                _live.shuttleStat.EnableInClassList("xa-con__stat--cyan", true);
                SetSub(_live.shuttleSub, shuttle);
                SetBar(_live.shuttleBar, shuttle01);
            }

            if (_live.liftStatus != null)
            {
                var lift = _source != null ? _source.lift : null;
                string plat = lift == null ? "NO PLATFORM"
                    : lift.Moving ? "PLATFORM MOVING"
                    : lift.Current == ShuttleLift.State.Up ? "PLATFORM IS UP"
                    : "PLATFORM IS DOWN";
                _live.liftStatus.text = $"{plat}  ·  SHUTTLE {shuttleStat}";
                if (_live.liftBtn != null)
                {
                    bool moving = lift != null && lift.Moving;
                    _live.liftBtn.SetEnabled(lift != null && !moving);
                    _live.liftBtn.text = lift != null && lift.Current == ShuttleLift.State.Down ? "RAISE  PLATFORM" : "LOWER  PLATFORM";
                }
            }

            if (_live.logRoot != null) RebuildLog(_live.logRoot, s);

            if (_live.holdStats != null && holdUsed != null)
            {
                for (int i = 0; i < _live.holdStats.Length && i < holdUsed.Length; i++)
                {
                    if (_live.holdStats[i] != null) _live.holdStats[i].text = $"{holdUsed[i]} / {holdCap[i]}";
                    float p = holdCap[i] > 0 ? holdUsed[i] / (float)holdCap[i] : 0f;
                    SetBar(_live.holdBars != null && i < _live.holdBars.Length ? _live.holdBars[i] : null, p, p > 0.6f);
                    if (_live.holdStats[i] != null)
                    {
                        _live.holdStats[i].EnableInClassList("xa-con__stat--amber", p > 0.6f);
                        _live.holdStats[i].EnableInClassList("xa-con__stat--warn", false);
                    }
                }
            }

            if (_live.fuelBtn != null) ApplyFuelActions(s, fuel, fuelCap);
        }

        void ApplyFuelActions(GameSession s, float fuel, float fuelCap)
        {
            var quote = _live.fuelQuote;
            var detail = _live.fuelDetail;
            var btn = _live.fuelBtn;
            var cancel = _live.fuelCancel;
            if (EmergencyFuelService.IsPending)
            {
                if (quote != null) quote.text = $"Fuel delivery inbound · ETA {EmergencyFuelService.FormatEta(EmergencyFuelService.RemainingSeconds())}";
                if (detail != null) detail.text = "Cancel refunds the credits already spent.";
                btn.text = "CANCEL FUEL DELIVERY";
                btn.SetEnabled(true);
                if (cancel != null) cancel.style.display = DisplayStyle.None;
                _confirmFuel = false;
            }
            else
            {
                bool can = EmergencyFuelService.CanCall(out var why);
                float u = EmergencyFuelService.UnitsToDeliver();
                int cost = EmergencyFuelService.CostFor(u);
                int cr = s?.Economy != null ? s.Economy.Credits : 0;
                if (_confirmFuel && can)
                {
                    if (quote != null) quote.text = EmergencyFuelService.ConfirmPrompt();
                    if (detail != null) detail.text = $"{u:0} units  ·  {SpaceEmergencyFuel.UnitCost():0} cr per unit  ·  you have {cr.ToString("N0", CultureInfo.InvariantCulture)} cr";
                    btn.text = "CONFIRM EMERGENCY FUEL DELIVERY";
                    btn.SetEnabled(true);
                    if (cancel != null) cancel.style.display = DisplayStyle.Flex;
                }
                else
                {
                    _confirmFuel = false;
                    if (quote != null)
                    {
                        quote.text = can
                            ? $"Call Emergency Fuel Delivery · {EmergencyFuelService.TargetLabel} ({u:0} u, {cost} cr)"
                            : FuelUnavailableLabel(why);
                    }
                    if (detail != null)
                        detail.text = can
                            ? $"{u:0} units  ·  double the station rate  ·  you have {cr.ToString("N0", CultureInfo.InvariantCulture)} cr"
                            : (why ?? "");
                    btn.text = "CALL EMERGENCY FUEL DELIVERY";
                    btn.SetEnabled(can);
                    if (cancel != null) cancel.style.display = DisplayStyle.None;
                }
            }

            if (_live.rulesRoot != null)
            {
                _live.rulesRoot.Clear();
                bool pending = EmergencyFuelService.IsPending;
                bool can = EmergencyFuelService.CanCall(out var whyNow);
                bool tankFull = whyNow == "Tank is full.";
                bool needCredits = whyNow != null && whyNow.StartsWith("Not enough credits");
                bool noShip = whyNow == "No ship.";
                Rule(_live.rulesRoot, !tankFull && (can || pending || needCredits || whyNow == "Emergency fuel is already inbound."),
                    "Ship or shuttle tank has room", "else  Call Emergency Fuel Delivery (ship tank full)");
                Rule(_live.rulesRoot, !needCredits && (can || pending || tankFull || noShip),
                    "Enough credits for at least 1 unit", "else  … (need credits)   ·   Press N to sell resources to the freighter.");
                Rule(_live.rulesRoot, !pending,
                    "No delivery already inbound", "else  Fuel delivery inbound · ETA …   /   Cancel Fuel Delivery");
                Rule(_live.rulesRoot, !noShip,
                    "A ship is present", "else  Call Emergency Fuel Delivery (no ship)");
            }
        }

        static string FuelUnavailableLabel(string fuelWhy)
        {
            if (string.IsNullOrEmpty(fuelWhy)) return "Call Emergency Fuel Delivery (unavailable)";
            if (fuelWhy.StartsWith("Not enough credits")) return "Call Emergency Fuel Delivery (need credits)";
            if (fuelWhy == "Tank is full.") return $"Call Emergency Fuel Delivery ({EmergencyFuelService.TargetLabel} tank full)";
            if (fuelWhy == "No ship.") return "Call Emergency Fuel Delivery (no ship)";
            return "Call Emergency Fuel Delivery (unavailable)";
        }

        static void RebuildLog(VisualElement root, GameSession s)
        {
            root.Clear();
            var log = s?.Log;
            if (log == null) { Text(root, "No log.", "xa-con__sub"); return; }
            int n = 0;
            foreach (var e in log.Ordered())
            {
                if (e == null || string.IsNullOrEmpty(e.text)) continue;
                var row = new VisualElement(); row.AddToClassList("xa-con__log-row"); root.Add(row);
                var tm = new Label(FmtTime(e.time)); tm.AddToClassList("xa-con__log-time"); row.Add(tm);
                var tx = new Label(e.text); tx.AddToClassList("xa-con__log-text"); row.Add(tx);
                if (++n >= 5) break;
            }
            if (n == 0) Text(root, "No entries yet.", "xa-con__sub");
        }

        static string FmtTime(float sec)
        {
            int s = Mathf.Max(0, Mathf.FloorToInt(sec));
            int h = s / 3600, m = (s % 3600) / 60, r = s % 60;
            return h > 0 ? $"{h:00}:{m:00}:{r:00}" : $"{m:00}:{r:00}";
        }

        static string ShuttleLine(ExplorationService x, out float main01, out string status)
        {
            main01 = 0f;
            status = "NO DATA";
            var m = x?.Ship?.shuttleMission;
            if (m == null) return "NO SHUTTLE DATA";
            if (!string.IsNullOrEmpty(m.parkedBodyId)) status = "PARKED OUT";
            else if (m.deployed || m.phase > 0) status = "AWAY";
            else status = "DOCKED";
            float main = ShuttleTanks.Main, mainCap = ShuttleTanks.MainCapacity;
            float res = ShuttleTanks.Reserve, resCap = ShuttleTanks.ReserveCapacity;
            main01 = mainCap > 0 ? Mathf.Clamp01(main / mainCap) : 0f;
            return $"MAIN  {main:0} / {mainCap:0}    RESERVE  {res:0} / {resCap:0}";
        }

        static void HoldsSummary(GameSession s, out int used, out int cap, out int[] holdUsed, out int[] holdCap)
        {
            var roles = new[] { StorageRole.Artifacts, StorageRole.Equipment, StorageRole.General };
            holdUsed = new int[3];
            holdCap = new int[3];
            used = cap = 0;
            if (s == null) return;
            for (int i = 0; i < 3; i++)
            {
                var h = s.Hold(roles[i]);
                if (h == null) continue;
                holdCap[i] = h.Capacity;
                holdUsed[i] = h.Capacity - h.FreeSlots;
                used += holdUsed[i];
                cap += holdCap[i];
            }
        }

        // ---------------------------------------------------------------- builders
        static Label Pill(VisualElement parent, string text)
        {
            var l = new Label(text); l.AddToClassList("xa-con__pill"); parent.Add(l); return l;
        }

        static VisualElement Section(VisualElement parent, string title, string tag, bool amber = false)
        {
            var box = new VisualElement();
            box.AddToClassList("xa-con__tile");
            if (amber) box.AddToClassList("xa-con__tile--amber");
            box.style.position = Position.Relative;
            parent.Add(box);
            var head = new VisualElement();
            head.style.flexDirection = FlexDirection.Row;
            head.style.justifyContent = Justify.SpaceBetween;
            box.Add(head);
            var h = new Label(title); h.AddToClassList("xa-con__h"); head.Add(h);
            if (!string.IsNullOrEmpty(tag))
            {
                var t = new Label(tag); t.AddToClassList("xa-con__sub"); head.Add(t);
            }
            return box;
        }

        static Label Tile(VisualElement parent, string title, out Label sub, out VisualElement barFill, out VisualElement tile)
        {
            tile = new VisualElement();
            tile.AddToClassList("xa-con__tile");
            tile.style.position = Position.Relative;
            parent.Add(tile);
            var h = new Label(title); h.AddToClassList("xa-con__h"); tile.Add(h);
            var stat = new Label(""); stat.AddToClassList("xa-con__stat"); tile.Add(stat);
            sub = new Label(""); sub.AddToClassList("xa-con__sub"); tile.Add(sub);
            barFill = AddBar(tile, 0f);
            return stat;
        }

        static VisualElement AddBar(VisualElement parent, float fill01, bool amber = false)
        {
            var bar = new VisualElement(); bar.AddToClassList("xa-con__bar");
            var f = new VisualElement(); f.AddToClassList("xa-con__bar-fill");
            if (amber) f.AddToClassList("xa-con__bar-fill--amber");
            f.style.width = Length.Percent(Mathf.Clamp01(fill01) * 100f);
            bar.Add(f); parent.Add(bar);
            return f;
        }

        static void Chip(VisualElement parent, string text)
        {
            var c = new Label(text); c.AddToClassList("xa-con__chip"); parent.Add(c);
        }

        static void Rule(VisualElement parent, bool ok, string good, string otherwise)
        {
            var row = new VisualElement(); row.AddToClassList("xa-con__rule"); parent.Add(row);
            var dot = new VisualElement(); dot.AddToClassList("xa-con__dot");
            if (!ok) dot.AddToClassList("xa-con__dot--off");
            row.Add(dot);
            var col = new VisualElement(); row.Add(col);
            var a = new Label(good); a.AddToClassList("xa-con__sub"); a.style.color = new Color(219 / 255f, 245 / 255f, 255 / 255f); col.Add(a);
            var b = new Label(otherwise); b.AddToClassList("xa-con__sub"); col.Add(b);
        }

        static void SetStat(Label l, string text, bool warn = false)
        {
            if (l == null) return;
            l.text = text;
            l.EnableInClassList("xa-con__stat--amber", warn);
            l.EnableInClassList("xa-con__stat--label", false);
        }

        static void SetSub(Label l, string text) { if (l != null) l.text = text; }

        static void SetBar(VisualElement fill, float t, bool amber = false)
        {
            if (fill == null) return;
            fill.style.width = Length.Percent(Mathf.Clamp01(t) * 100f);
            fill.EnableInClassList("xa-con__bar-fill--amber", amber);
        }

        sealed class Live
        {
            public Label pill, reactorStat, reactorSub, lsStat, lsSub, hullStat, hullSub;
            public Label commsStat, commsSub, cargoStat, cargoSub, shuttleStat, shuttleSub;
            public Label liftStatus, shieldStat, shieldSub, fuelQuote, fuelDetail;
            public Label[] holdStats;
            public VisualElement reactorBar, hullBar, cargoBar, shuttleBar, shieldBar, logRoot, rulesRoot, page;
            public VisualElement[] holdTiles, holdBars;
            public Button liftBtn, fuelBtn, fuelCancel;
        }
    }
}
