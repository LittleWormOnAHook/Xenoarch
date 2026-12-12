using System;
using System.Linq;
using DMI.Xenoarch.Audio;
using DMI.Xenoarch.Artifacts;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Lighting;
using DMI.Xenoarch.Crafting;
using DMI.Xenoarch.Inventory;
using DMI.Xenoarch.Items;
using DMI.Xenoarch.Materials;
using MaterialDefinition = DMI.Xenoarch.Materials.MaterialDefinition;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Vehicles;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.SpaceFlight;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// Player inventory (I or Tab): backpack slot grid with icons, shared right-click menu (Inspect / Move / Split / Drop / Destroy), item details, ship crate summary, and crafting
    /// (ASH-style: recipes by category, have/need per ingredient, timed craft). Crafting takes ingredients from the
    /// backpack first, then the three ship crates; products go to the backpack (overflow into a crate).
    /// </summary>
    public sealed class InventoryWindow : TerminalWindow
    {
        protected override string PanelId => "player.inventory";
        protected override string BackgroundResource => "UI/Backgrounds/bg_inventory";
        string _selItem; string _selRecipe; CraftCategory? _filter; string _message;
        int _closedFrame = -1; float _nextRefresh; bool _hooked;
        bool _confirmShuttle;
        bool _confirmRover;
        bool _confirmFuel;
        bool _confirmGrass;     // Grasshopper Refuel (4 Dec 2026)
        bool _confirmRecall;    // Recall Shuttle (4 Dec 2026)
        bool _confirmReturn;    // Return to mothership, leave shuttle parked
        bool _confirmDock;      // t1069u: Return to Ship (dock shuttle) while seated in it
        bool _showCondition;    // Shuttle Condition journal page in DETAILS

        void Awake() { terminalName = "Inventory"; }

        protected override void Update()
        {
            bool wasOpen = IsOpen;
            base.Update();
            var s = Session;
            if (wasOpen && IsOpen && !JournalReader.Blocking && !ItemInspector.IsOpen && !ItemInspector.ClosedThisFrame && !OverflowPrompt.IsOpen && Time.unscaledTime - _openTime > 0.2f && Keyboard.current != null && Keyboard.current.iKey.wasPressedThisFrame) Close();
            if (s == null) return;
            if (!_hooked)
            {
                _hooked = true;
                s.Crafting.Crafted += r => { _message = null; Refresh(); };
                s.Crafting.Failed += (r, why) => { _message = $"{r?.Title}: {why}"; Refresh(); };
                s.Journals.Changed += Refresh; // NEW tags clear as notes are read
            }
            if (IsOpen || UIState.BlocksGameplay || Time.frameCount == _closedFrame) return;
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            if (scene == SceneNames.MainMenu || scene == SceneNames.Bootstrap || Scenes.SceneLoader.Busy) return;
            var kb = Keyboard.current;
            if (kb != null && kb.iKey.wasPressedThisFrame) Open(); // t246u: Tab tap opens it via ToolWheelHud (hold = wheel)
        }

        float _openTime;
        protected override void OnOpened() => _openTime = Time.unscaledTime;
        protected override void OnClosed() => _closedFrame = Time.frameCount;

        protected override void Tick()
        {
            if (UIClickKit.Busy) return; // timed rebuilds wait while a button is held or a context menu is open
            if (Session.Crafting.Busy && Time.unscaledTime >= _nextRefresh) { _nextRefresh = Time.unscaledTime + 0.2f; Refresh(); }
            else if (IsOpen && Time.unscaledTime >= _nextRefresh &&
                ((ShuttleDirector.Instance != null && ShuttleDirector.Instance.EmergencyCooldownRemaining > 0f)
                 || (RoverDirector.Instance != null && RoverDirector.Instance.EmergencyCooldownRemaining > 0f)
                 || _showCondition || RoverShuttleRefuel.Busy))
            { _nextRefresh = Time.unscaledTime + 0.5f; Refresh(); }
        }

        ItemDefinition Def(string id) => id != null && Session.Items.TryGetItem(id, out var d) ? d : null;

        protected override void Build(VisualElement body)
        {
            _menu = null;
            if (!_menuHooked) { _menuHooked = true; body.RegisterCallback<PointerDownEvent>(e => { if (_menu != null && !_menu.worldBound.Contains(e.position)) HideMenu(); }); }
            var s = Session; var inv = s.Inventory;
            Status.text = $"Backpack {inv.Capacity - inv.FreeSlots}/{inv.Capacity}   |   {s.Economy.Credits:N0} cr   |   {s.Economy.RankName} ({s.Economy.Score})   |   Ship storage level {s.Exploration.Ship.holdLevel + 1}" + (s.AboardShip ? "   |   Aboard: ship workshop available" : "");
            Hint.text = "I / Tab / Esc: close   |   Right-click: Inspect, Move, Split, Drop, Destroy   |   Hotbar items do not use backpack space";

            // ---------------- backpack grid + ship crates
            var left = ScrollCol(body, 0, true);
            Text(left, "BACKPACK", "xa-term__h");
            // Tight contiguous wrap across the full column width (11 Dec 2026, Anthony): the 80px tiles sit side by side with their normal
            // 4px gutters and reflow with the window size, as many per row as fit. No fixed width cap and no spreading (the earlier
            // five-per-row SpaceBetween rows left ~3/4 of a tile between them).
            var grid = new VisualElement(); grid.style.flexDirection = FlexDirection.Row; grid.style.flexWrap = Wrap.Wrap;
            grid.style.width = Length.Percent(100);
            left.Add(grid);
            for (int i = 0; i < inv.Slots.Count; i++) grid.Add(Tile(inv.Slots[i], i));
            Text(left, "Drag items to rearrange, onto the hotbar, or onto a crate below. Right-click to inspect, move, split, drop or destroy.", "xa-term__dim");

            // Hotbar (keys 1-8). Slot 1 is the scanner; drag tools/items onto 2-8, drag off to clear.
            Text(left, "HOTBAR", "xa-term__h");
            var hb = new VisualElement(); hb.style.flexDirection = FlexDirection.Row; hb.style.flexWrap = Wrap.Wrap; left.Add(hb);
            for (int k = 0; k < Hotbar.Size; k++) hb.Add(HotbarTile(k));
            DragDrop.Target(grid, p => p.kind == "hotbar" || p.kind == "backpack", p => { if (p.kind == "hotbar") { TakeOffHotbar(p.index); Refresh(); } });

            Text(left, "SHIP STORAGE", "xa-term__h");
            foreach (var kv in s.Holds)
            {
                var h = kv.Value; int used = h.Capacity - h.FreeSlots;
                var top = h.Slots.Where(x => !x.IsEmpty).GroupBy(x => x.itemId).Select(g => $"{Def(g.Key)?.DisplayNameOrId ?? g.Key} x{g.Sum(x => x.count)}").Take(4);
                var line = Text(left, $"{kv.Key} crate: {used}/{h.Capacity} slots" + (used > 0 ? $"  ({string.Join(", ", top)}{(h.Slots.Count(x => !x.IsEmpty) > 4 ? ", ..." : "")})" : "") + "   [drop here]", "xa-term__dim");
                var role = kv.Key; var hold = h;
                DragDrop.Target(line, p => p.kind == "backpack", p => DropToCrate(role, hold, p));
                CrateLine(left, "crate:" + role, line, hold.Slots);
            }
            if (!s.AboardShip) Text(left, "On the surface: drop a stack here to send it to the ship.", "xa-term__dim");

            var cargo = s.VehicleCargo;
            if (cargo != null && VehicleCargo.ShuttleNearby())
            {
                var sh = cargo.Shuttle; int used = sh.Capacity - sh.FreeSlots;
                var line = Text(left, $"Shuttle stash: {used}/{sh.Capacity} slots   [drop here]", "xa-term__dim");
                DragDrop.Target(line, p => p.kind == "backpack", p => DropToVehicle(sh, "shuttle", p));
                CrateLine(left, "shuttle", line, sh.Slots);
            }
            if (cargo != null && VehicleCargo.RoverNearby())
            {
                var rv = cargo.Rover; int used = rv.Capacity - rv.FreeSlots;
                var line = Text(left, $"Rover stash: {used}/{rv.Capacity} slots   [drop here]", "xa-term__dim");
                DragDrop.Target(line, p => p.kind == "backpack", p => DropToVehicle(rv, "rover", p));
                CrateLine(left, "rover", line, rv.Slots);
            }

            Text(left, "EMERGENCY CALLS", "xa-term__h");
            if (_confirmShuttle)
            {
                Text(left, "Call the shuttle to land on valid ground near you?", "xa-term__dim");
                Btn(left, "Confirm emergency shuttle call", () =>
                {
                    _confirmShuttle = false;
                    _confirmRover = false;
                    _confirmFuel = false;
                    _confirmGrass = false; _confirmRecall = false; _confirmReturn = false;
                    var d = ShuttleDirector.Instance;
                    if (d == null) Toast.Show("Couldn't call the shuttle.", 3f);
                    else { d.CallEmergency(out var msg); Toast.Show(string.IsNullOrEmpty(msg) ? "Couldn't call the shuttle." : msg, 3f); }
                    Refresh();
                });
                Btn(left, "Cancel", () => { _confirmShuttle = false; Refresh(); }).AddToClassList("xa-term__btn--ghost");
            }
            else if (_confirmRover)
            {
                Text(left, "Call the rover to drive to you (or deploy it nearby if it is not out)?", "xa-term__dim");
                Btn(left, "Confirm emergency rover call", () =>
                {
                    _confirmRover = false;
                    _confirmShuttle = false;
                    _confirmFuel = false;
                    _confirmGrass = false; _confirmRecall = false; _confirmReturn = false;
                    var d = RoverDirector.Instance;
                    if (d == null) Toast.Show("Couldn't call the rover.", 3f);
                    else { d.CallEmergency(out var msg); Toast.Show(string.IsNullOrEmpty(msg) ? "Couldn't call the rover." : msg, 3f); }
                    Refresh();
                });
                Btn(left, "Cancel", () => { _confirmRover = false; Refresh(); }).AddToClassList("xa-term__btn--ghost");
            }
            else if (_confirmFuel)
            {
                float u = SpaceEmergencyFuel.UnitsToDeliver();
                int cost = SpaceEmergencyFuel.CostFor(u);
                Text(left, u >= 1f
                    ? (SpaceEmergencyFuel.OnSurface
                        ? $"Drop a fuel crate nearby ({Mathf.CeilToInt(u / 25f - 0.001f)} Fuel Cells, {cost} cr, double the station rate)?"
                        : $"Send the fuel ship to the {SpaceEmergencyFuel.TargetLabel} ({u:0} u, {cost} cr, double the station rate)?")
                    : "Call emergency fuel delivery?", "xa-term__dim");
                Btn(left, "Confirm emergency fuel delivery", () =>
                {
                    _confirmFuel = false;
                    _confirmShuttle = false;
                    _confirmRover = false;
                    _confirmGrass = false; _confirmRecall = false; _confirmReturn = false;
                    if (!EmergencyFuelService.Request(EmergencyFuelService.Source.Inventory, out var msg)) Toast.Show(msg ?? "Can't call emergency fuel.", 3.5f);
                    else Toast.Show(msg, 4f);
                    Refresh();
                });
                Btn(left, "Cancel", () => { _confirmFuel = false; Refresh(); }).AddToClassList("xa-term__btn--ghost");
            }
            else if (_confirmGrass)
            {
                float gu = RoverShuttleRefuel.UnitsToPump();
                Text(left, $"Send the shuttle to hover over the Grasshopper and refuel it from its reserve ({gu:0} u)? The rover is locked until the hose is in.", "xa-term__dim");
                void CallGrass(bool ride)
                {
                    _confirmGrass = false; _confirmRecall = false; _confirmReturn = false;
                    _confirmShuttle = false;
                    _confirmRover = false;
                    _confirmFuel = false;
                    var g = RoverShuttleRefuel.Instance;
                    string msg = null;
                    if (g == null || !g.TryCall(ride, out msg)) Toast.Show(msg ?? "Couldn't call Grasshopper Refuel.", 3.5f);
                    else { Toast.Show(msg, 4f); if (ride) { Refresh(); Close(); return; } }
                    Refresh();
                }
                Btn(left, "Confirm Grasshopper Refuel", () => CallGrass(false));
                if (RoverShuttleRefuel.CanRide()) Btn(left, "Confirm and ride along in the shuttle", () => CallGrass(true));
                Btn(left, "Cancel", () => { _confirmGrass = false; _confirmRecall = false; _confirmReturn = false; Refresh(); }).AddToClassList("xa-term__btn--ghost");
            }
            else if (_confirmRecall)
            {
                Text(left, "Recall the parked shuttle to the bay? It will lift off, burn main-tank fuel, and dock itself.", "xa-term__dim");
                Btn(left, "Confirm Recall Shuttle", () =>
                {
                    _confirmRecall = false; _confirmReturn = false; _confirmShuttle = false; _confirmRover = false; _confirmFuel = false; _confirmGrass = false;
                    if (!ShuttleFlight.TryRecall(out var msg)) Toast.Show(msg ?? "Couldn't recall the shuttle.", 3.5f);
                    else Toast.Show(msg, 4f);
                    Refresh();
                });
                Btn(left, "Cancel", () => { _confirmRecall = false; Refresh(); }).AddToClassList("xa-term__btn--ghost");
            }
            else if (_confirmDock)
            {
                Text(left, "Dock the shuttle into the bay and return to the ship now? You can also fly back and press G when you are close.", "xa-term__dim");
                Btn(left, "Confirm Return to Ship (dock shuttle)", () =>
                {
                    _confirmDock = false; _confirmReturn = false; _confirmRecall = false; _confirmShuttle = false; _confirmRover = false; _confirmFuel = false; _confirmGrass = false;
                    if (!ShuttleFlight.TryInstantDock(out var msg)) Toast.Show(msg ?? "Couldn't return to the ship.", 3.5f);
                }, true);
                Btn(left, "Cancel", () => { _confirmDock = false; Refresh(); }).AddToClassList("xa-term__btn--ghost");
            }
            else if (_confirmReturn)
            {
                Text(left, "Leave the shuttle where it is and return to the mothership? The shuttle stays parked on the surface.", "xa-term__dim");
                Btn(left, "Confirm Return to Ship (leave shuttle)", () =>
                {
                    _confirmReturn = false; _confirmRecall = false; _confirmDock = false; _confirmShuttle = false; _confirmRover = false; _confirmFuel = false; _confirmGrass = false;
                    if (!ShuttleFlight.TryReturnToMothership(out var msg)) Toast.Show(msg ?? "Couldn't return to the ship.", 3.5f);
                    else { Toast.Show(msg, 4f); Refresh(); Close(); return; }
                    Refresh();
                });
                Btn(left, "Cancel", () => { _confirmReturn = false; Refresh(); }).AddToClassList("xa-term__btn--ghost");
            }
            else
            {
                string shuttleLabel = "Emergency Shuttle Call";
                bool shuttleOn = true;
                var shuttle = ShuttleDirector.Instance;
                if (!s.EmergencyShuttleUnlocked) { shuttleLabel = "Emergency Shuttle Call (locked)"; shuttleOn = false; }
                else if (s.AboardShip && !DMI.Xenoarch.SpaceFlight.SeamlessSurface.PlayerOutside) { shuttleLabel = "Emergency Shuttle Call (aboard ship)"; shuttleOn = false; }
                else if (shuttle == null) { shuttleLabel = "Emergency Shuttle Call (unavailable)"; shuttleOn = false; }
                else if (shuttle.EmergencyCooldownRemaining > 0.5f) { shuttleLabel = $"Emergency Shuttle Call ({shuttle.EmergencyCooldownRemaining:0}s)"; shuttleOn = false; }
                Btn(left, shuttleLabel, () => { _confirmShuttle = true; _confirmRover = false; _confirmFuel = false; _confirmGrass = false; _confirmRecall = false; _confirmReturn = false; Refresh(); }, shuttleOn);

                string roverLabel = "Emergency Rover Call";
                bool roverOn = true;
                var rover = RoverDirector.Instance;
                if (!s.EmergencyRoverUnlocked) { roverLabel = "Emergency Rover Call (locked)"; roverOn = false; }
                else if (!RoverDirector.OnPlanetSurface(out _)) { roverLabel = "Emergency Rover Call (surface only)"; roverOn = false; }
                else if (rover == null) { roverLabel = "Emergency Rover Call (unavailable)"; roverOn = false; }
                else if (RoverShuttleRefuel.LocksAny) { roverLabel = "Emergency Rover Call (refueling)"; roverOn = false; }
                else if (rover.EmergencyCooldownRemaining > 0.5f) { roverLabel = $"Emergency Rover Call ({rover.EmergencyCooldownRemaining:0}s)"; roverOn = false; }
                Btn(left, roverLabel, () => { _confirmRover = true; _confirmShuttle = false; _confirmFuel = false; _confirmGrass = false; _confirmRecall = false; _confirmReturn = false; Refresh(); }, roverOn);

                if (SpaceEmergencyFuel.IsPending)
                {
                    Text(left, $"Fuel delivery inbound · ETA {SpaceEmergencyFuel.FormatEta(SpaceEmergencyFuel.RemainingSeconds())}", "xa-term__dim");
                    Btn(left, "Cancel Fuel Delivery", () =>
                    {
                        if (!EmergencyFuelService.Cancel(out var msg)) Toast.Show(msg ?? "Couldn't cancel fuel delivery.", 3f);
                        else Toast.Show(msg, 4f);
                        Refresh();
                    });
                }
                else
                {
                    string fuelLabel = "Call Emergency Fuel Delivery";
                    bool fuelOn = SpaceEmergencyFuel.CanCall(out var fuelWhy);
                    if (!fuelOn)
                    {
                        if (string.IsNullOrEmpty(fuelWhy)) fuelLabel = "Call Emergency Fuel Delivery (unavailable)";
                        else if (fuelWhy.StartsWith("Not enough credits")) fuelLabel = "Call Emergency Fuel Delivery (need credits)";
                        else if (fuelWhy == "Tank is full.") fuelLabel = $"Call Emergency Fuel Delivery ({SpaceEmergencyFuel.TargetLabel} tank full)";
                        else if (fuelWhy == "No ship.") fuelLabel = "Call Emergency Fuel Delivery (no ship)";
                        else fuelLabel = "Call Emergency Fuel Delivery (unavailable)";
                    }
                    else
                    {
                        float u = SpaceEmergencyFuel.UnitsToDeliver();
                        fuelLabel = $"Call Emergency Fuel Delivery · {SpaceEmergencyFuel.TargetLabel} ({u:0} u, {SpaceEmergencyFuel.CostFor(u)} cr)";
                    }
                    Btn(left, fuelLabel, () => { _confirmFuel = true; _confirmShuttle = false; _confirmRover = false; _confirmGrass = false; _confirmRecall = false; _confirmReturn = false; Refresh(); }, fuelOn);
                }

                // Grasshopper Refuel (Anthony, 4 Dec 2026): directly under Emergency Fuel, same style; shuttle reserve -> rover.
                var grass = RoverShuttleRefuel.Instance;
                if (RoverShuttleRefuel.Busy && grass != null)
                {
                    Text(left, $"Grasshopper refuel · {grass.StageLabel()}", "xa-term__dim");
                    var st = grass.CurrentStage;
                    if (st == RoverShuttleRefuel.Stage.Inbound || st == RoverShuttleRefuel.Stage.Attaching || st == RoverShuttleRefuel.Stage.Pumping)
                        Btn(left, "Cancel Grasshopper Refuel", () => { grass.Cancel(); Refresh(); });
                }
                else
                {
                    string grassLabel = "Grasshopper Refuel (unavailable)";
                    bool grassOn = false;
                    if (grass != null)
                    {
                        grassOn = grass.CanCall(out var grassShort, out _);
                        grassLabel = grassOn ? $"Grasshopper Refuel ({ShuttleTanks.Reserve:0} u reserve)" : $"Grasshopper Refuel ({grassShort})";
                    }
                    Btn(left, grassLabel, () => { _confirmGrass = true; _confirmShuttle = false; _confirmRover = false; _confirmFuel = false; _confirmRecall = false; _confirmReturn = false; Refresh(); }, grassOn);
                }

                if (ShuttleFlight.Recalling)
                    Text(left, "Shuttle returning to the bay…", "xa-term__dim");
                else
                {
                    string recallLabel = "Recall Shuttle (unavailable)";
                    bool recallOn = ShuttleFlight.CanRecall(out var recallWhy);
                    recallLabel = recallOn
                        ? $"Recall Shuttle ({ShuttleTanks.Main:0} u main)"
                        : $"Recall Shuttle ({recallWhy})";
                    Btn(left, recallLabel, () => { _confirmRecall = true; _confirmReturn = false; _confirmShuttle = false; _confirmRover = false; _confirmFuel = false; _confirmGrass = false; Refresh(); }, recallOn);
                }
                if (ShuttleFlight.CanInstantDock(out var dockWhy))
                    Btn(left, "Return to Ship (dock shuttle)", () => { _confirmDock = true; _confirmReturn = false; _confirmRecall = false; _confirmShuttle = false; _confirmRover = false; _confirmFuel = false; _confirmGrass = false; Refresh(); }, true);
                if (ShuttleFlight.CanReturnToMothership(out var returnWhy))
                    Btn(left, "Return to Ship (leave shuttle)", () => { _confirmReturn = true; _confirmDock = false; _confirmRecall = false; _confirmShuttle = false; _confirmRover = false; _confirmFuel = false; _confirmGrass = false; Refresh(); }, true);
            }

            // Journals: survey notes picked up along the way (click to read; prev / next inside).
            var journals = s.Journals.Collected.ToList();
            int unread = s.Journals.UnreadCount;
            Text(left, $"JOURNALS ({journals.Count}{(unread > 0 ? $", {unread} unread" : "")})", "xa-term__h");
            if (journals.Count == 0) Text(left, "No journals yet. Survey crews left datapads near landing zones and dig sites.", "xa-term__dim");
            {
                // Shuttle Condition page (4 Dec 2026): always first; opens in DETAILS.
                var cb = Btn(left, "Shuttle Condition", () => { _showCondition = true; _selItem = null; Refresh(); });
                cb.style.unityTextAlign = TextAnchor.MiddleLeft;
                if (_showCondition) { cb.style.borderLeftWidth = 4; cb.style.borderLeftColor = XenoarchPalette.Highlight; }
            }
            var ids = journals.Select(j => j.Id).ToList();
            foreach (var j in journals)
            {
                var id = j.Id; bool read = s.Journals.IsRead(id);
                var b = Btn(left, $"{(read ? "" : "NEW  ")}{j.title}  ({j.category})", () => JournalReader.Show(id, ids));
                b.style.unityTextAlign = TextAnchor.MiddleLeft;
                if (!read) { b.style.borderLeftWidth = 4; b.style.borderLeftColor = XenoarchPalette.Highlight; }
            }

            // ---------------- details
            var mid = ScrollCol(body, 1);
            Text(mid, "DETAILS", "xa-term__h");
            var d = Def(_selItem);
            if (d != null) _showCondition = false;
            if (d == null && _showCondition) ShuttleConditionPage(mid);
            else if (d == null) Text(mid, "Select an item.", "xa-term__dim");
            else
            {
                if (d.icon != null) { var big = new VisualElement(); big.style.width = 120; big.style.height = 120; XenoarchIcons.ApplyItem(big, d); big.style.marginBottom = 6; mid.Add(big); }
                Text(mid, d.DisplayNameOrId.ToUpperInvariant(), "xa-term__h");
                Text(mid, $"{ResourceGroups.GroupLabel(d)}   |   value {d.baseValue}   |   mass {d.mass:0.##} kg");
                if (d is MaterialDefinition)
                    Text(mid, $"Grade / purity: {ResourceGroups.GradeLabel(d, null)}", "xa-term__dim");
                if (!string.IsNullOrEmpty(d.description)) Text(mid, d.description, "xa-term__dim");
                Btn(mid, "Inspect", () =>
                {
                    var found = inv.Slots.FirstOrDefault(x => !x.IsEmpty && x.itemId == d.Id);
                    ItemInspector.Open(found != null && !found.IsEmpty ? found.Clone() : new ItemStack(d.Id, 1));
                });
                int bp = inv.Count(d.Id), all = s.Stock.Count(d.Id);
                Text(mid, $"Backpack {bp}   |   Ship crates {all - bp}");
                if (d is DMI.Xenoarch.Vehicles.VehicleItemDefinition && DMI.Xenoarch.Vehicles.RoverDirector.Instance is DMI.Xenoarch.Vehicles.RoverDirector rd)
                {
                    // t187u: vehicles deploy from the backpack on planet / moon surfaces only.
                    if (rd.IsDeployed(d)) Btn(mid, "Recall vehicle", () => { rd.Recall(); Refresh(); });
                    else
                    {
                        bool can = rd.CanDeploy(d, out var why);
                        Btn(mid, can ? "Deploy" : $"Deploy\n{why}", () =>
                        {
                            if (rd.Deploy(d, out var r)) { Toast.Show($"{d.DisplayNameOrId} deployed. Rear door: E to open, E to enter."); Close(); }
                            else { Toast.Show(r); Refresh(); }
                        }, can);
                    }
                }
                if (d.Id == PlayerLighting.FloodLightId)
                {
                    int n = inv.Count(d.Id);
                    Btn(mid, n > 0 ? "Place flood light" : "Place flood light (none carried)", () =>
                    {
                        if (PlacedFloodLight.BeginPlacement(out var why)) Close();
                        else { Toast.Show(why); Refresh(); }
                    }, n > 0);
                }
                if (d is MaterialDefinition m)
                {
                    if (m.fuelValue > 0f)
                    {
                        Text(mid, $"Ship or rover fuel: {m.fuelValue:0.#} per item (Refiner: Refuel ship; inventory: Refuel Rover near the rover)");
                        var rover = RoverDirector.Instance;
                        if (rover != null)
                        {
                            bool near = rover.PlayerCanReachForRefuel(out var reachWhy);
                            bool full = rover.Fuel >= rover.FuelCapacity - 0.01f;
                            int nFuel = inv.Count(m.Id);
                            string oneLabel = !near ? $"Refuel Rover\n{reachWhy}"
                                : full ? "Refuel Rover (tank full)"
                                : nFuel <= 0 ? "Refuel Rover (none carried)"
                                : $"Refuel Rover (+{m.fuelValue:0.#})";
                            Btn(mid, oneLabel, () =>
                            {
                                rover.RefuelFromInventory(m.Id, 1, out var msg);
                                Toast.Show(msg);
                                Refresh();
                            }, near && !full && nFuel > 0);

                            float room = Mathf.Max(0f, rover.FuelCapacity - rover.Fuel);
                            int need = Mathf.Max(1, Mathf.CeilToInt((room / m.fuelValue) - 0.001f));
                            int fillN = Mathf.Min(nFuel, need);
                            string fillLabel = !near ? $"Fill rover\n{reachWhy}"
                                : full ? "Fill rover (tank full)"
                                : nFuel <= 0 ? "Fill rover (none carried)"
                                : $"Fill rover ({fillN} cell{(fillN == 1 ? "" : "s")})";
                            Btn(mid, fillLabel, () =>
                            {
                                rover.RefuelFromInventory(m.Id, int.MaxValue, out var msg);
                                Toast.Show(msg);
                                Refresh();
                            }, near && !full && nFuel > 0);

                            if (rover.Current != null)
                                Text(mid, $"Rover tank: {rover.Fuel:0.#} / {rover.FuelCapacity:0}", "xa-term__dim");
                        }
                    }
                    if (m.reagentValue > 0) Text(mid, $"Lab reagent: {m.reagentValue} per item");
                    var uses = s.Materials.Recipes.Where(r => r.inputs.Any(i => i.itemId == m.Id)).Select(r => r.displayName).ToList();
                    if (uses.Count > 0) Text(mid, $"Refiner: {string.Join(", ", uses)}");
                    var crafts = s.Crafting.Recipes.Where(r => s.Crafting.Revealed(r) && r.ingredients.Any(i => i.itemId == m.Id)).Select(r => r.Title).ToList();
                    if (crafts.Count > 0) Text(mid, $"Crafting: {string.Join(", ", crafts)}");
                }
            }

            // ---------------- crafting
            var right = ScrollCol(body, 2);
            var c = s.Crafting;
            Text(right, "CRAFTING", "xa-term__h");
            Btn(right, "Open the crafting tree  [K]", () => { Close(); if (Session != null && Session.AboardShip) EngineeringHubWindow.OpenTo(EngineeringHubWindow.Tab.Crafting); else FindAnyObjectByType<CraftingWindow>()?.Open(); });
            var tabs = new VisualElement(); tabs.style.flexDirection = FlexDirection.Row; tabs.style.flexWrap = Wrap.Wrap; right.Add(tabs);
            void Tab(string label, CraftCategory? cat)
            {
                var b = Btn(tabs, label, () => { _filter = cat; Refresh(); });
                b.style.width = StyleKeyword.Auto; b.style.paddingLeft = b.style.paddingRight = 8; b.style.marginRight = 4;
                if (_filter == cat) b.AddToClassList("xa-term__row--sel");
            }
            Tab("All", null);
            foreach (CraftCategory cat in System.Enum.GetValues(typeof(CraftCategory))) if (c.Recipes.Any(r => r.category == cat && c.Revealed(r))) Tab(cat.ToString(), cat);

            if (c.Busy)
            {
                Text(right, $"Crafting: {c.Current.Title}");
                Bar(right, c.Progress01);
                Btn(right, "Cancel", () => { c.Cancel(); Refresh(); }).AddToClassList("xa-term__btn--ghost");
            }
            foreach (var r in c.Recipes.Where(r => c.Revealed(r) && (_filter == null || r.category == _filter)))
            {
                var why = c.MissingReason(r);
                var id = r.Id;
                var row = new Button(() => { _selRecipe = id; Refresh(); }) { text = "" };
                row.AddToClassList("xa-term__row");
                if (id == _selRecipe) row.AddToClassList("xa-term__row--sel");
                row.Add(new Label((why == null ? "" : "  ") + r.Title) { style = { color = why == null ? XenoarchPalette.Highlight : XenoarchPalette.SecondaryText } });
                right.Add(row);
                if (id != _selRecipe) continue;
                if (!string.IsNullOrEmpty(r.description)) Text(right, r.description, "xa-term__dim");
                Text(right, "REQUIRES (backpack + ship crates)", "xa-term__dim");
                foreach (var i in r.ingredients)
                {
                    int have = s.Stock.Count(i.itemId);
                    string src = have >= i.count ? "" : Source(s, i.itemId);
                    Text(right, $"  {c.Name(i.itemId)}  {have}/{i.count}" + (string.IsNullOrEmpty(src) ? "" : $"   ({src})"), have >= i.count ? "xa-term__text" : "xa-term__warn");
                }
                if (r.IsUpgrade)
                {
                    int lvl = c.UpgradeLevel(r.upgradeId), max = c.UpgradeMax(r.upgradeId);
                    Text(right, $"Upgrade: {r.Title}   level {lvl} -> {r.upgradeLevel} (max {max})", "xa-term__dim");
                    string fx = UpgradeEffect(s, r.upgradeId, lvl, r.upgradeLevel);
                    if (!string.IsNullOrEmpty(fx)) Text(right, fx, "xa-term__good");
                }
                else Text(right, $"Makes: {r.outputAmount}x {c.Name(r.outputItemId)}   |   {r.craftSeconds:0.#} s" + (r.station == CraftStation.Ship ? "   |   ship workshop" : ""), "xa-term__dim");
                Btn(right, why == null ? "Craft" : why, () => { _message = null; c.TryCraft(r); Refresh(); }, why == null);
            }
            if (!string.IsNullOrEmpty(_message)) Text(right, _message, "xa-term__warn");
        }

        VisualElement _menu; bool _menuHooked;

        // ---------------------------------------------------------------- Shuttle Condition (journal page, 4 Dec 2026)

        void ShuttleConditionPage(VisualElement mid)
        {
            var s = Session;
            var sfs = SpaceFlightSettings.Active;
            var flight = ShuttleFlight.Instance;
            var def = s.Config != null ? s.Config.starterShip : null;
            string shuttleName = def != null && def.shuttlePrefab != null ? def.shuttlePrefab.name.Replace("_", " ").Trim() : "Shuttle";
            var parked = VehicleCargo.ShuttleTransform();
            var grass = RoverShuttleRefuel.Instance;
            bool refuelRun = RoverShuttleRefuel.Busy;
            bool flying = ShuttleFlight.IsFlownCraft;
            string bodyName = SeamlessSurface.Landed && SeamlessSurface.Body != null ? SeamlessSurface.Body.displayName
                : s.Exploration?.CurrentBody != null ? s.Exploration.CurrentBody.displayName : "";

            string state;
            if (refuelRun) state = "REFUEL RUN";
            else if (flying) state = flight != null && flight.CurrentPhase == ShuttleFlight.Phase.Docking ? "DOCKING" : flight != null && flight.CurrentPhase == ShuttleFlight.Phase.Launching ? "LAUNCHING" : "IN FLIGHT";
            else if (parked != null) state = "PARKED ON SURFACE";
            else state = "DOCKED IN BAY";

            Text(mid, "SHUTTLE CONDITION", "xa-term__h");
            Text(mid, string.IsNullOrEmpty(bodyName) ? shuttleName : $"{shuttleName}  |  {bodyName}", "xa-term__dim");

            var chips = new VisualElement(); chips.style.flexDirection = FlexDirection.Row; chips.style.flexWrap = Wrap.Wrap; chips.style.marginTop = 4; chips.style.marginBottom = 8;
            Chip(chips, state, true);
            if (!string.IsNullOrEmpty(bodyName)) Chip(chips, bodyName.ToUpperInvariant(), false);
            mid.Add(chips);

            var m = flight != null ? flight.Mission : s.Exploration?.Ship?.shuttleMission;
            float o2 = m != null ? Mathf.Clamp01(m.oxygen01) : 1f;
            float o2Min = sfs != null && sfs.shuttle != null ? sfs.shuttle.oxygenMinutes : 20f;
            float o2Sec = o2 * o2Min * 60f;
            string o2Txt = $"{o2 * 100f:0}%  {Mathf.FloorToInt(o2Sec / 60f)}:{Mathf.FloorToInt(o2Sec % 60f):00} remaining";

            CondBar(mid, "HULL", $"{ShuttleTanks.Hull:0} / {ShuttleTanks.HullCapacity:0}", ShuttleTanks.Hull / Mathf.Max(1f, ShuttleTanks.HullCapacity));
            CondBar(mid, "SHIELDS", $"{ShuttleTanks.Shields:0} / {ShuttleTanks.ShieldCapacity:0}", ShuttleTanks.ShieldCapacity > 0f ? ShuttleTanks.Shields / ShuttleTanks.ShieldCapacity : 0f);
            CondBar(mid, "OXYGEN", o2Txt, o2);
            CondBar(mid, "MAIN FUEL (flight)", $"{ShuttleTanks.Main:0} / {ShuttleTanks.MainCapacity:0}", ShuttleTanks.Main / Mathf.Max(0.01f, ShuttleTanks.MainCapacity));
            CondBar(mid, "ROVER RESERVE", $"{ShuttleTanks.Reserve:0} / {ShuttleTanks.ReserveCapacity:0}", ShuttleTanks.ReserveCapacity > 0f ? ShuttleTanks.Reserve / ShuttleTanks.ReserveCapacity : 0f);

            var rule = new VisualElement(); rule.style.height = 1; rule.style.marginTop = 10; rule.style.marginBottom = 8;
            rule.style.backgroundColor = XenoarchPalette.Frame; mid.Add(rule);

            string tether = flying && flight != null && flight.TetherRadiusMeters > 0f
                ? $"{flight.DistanceToMothership / 1000.0:0.0} / {flight.TetherRadiusMeters / 1000f:0.0} km{(flight.OutsideTether ? "  ·  OUTSIDE" : flight.InTetherWarning ? "  ·  WARNING" : "")}"
                : "— (docked or on the surface)";
            Text(mid, $"Tether   {tether}");

            string loc;
            if (refuelRun && grass != null) loc = $"Grasshopper Refuel  ·  {grass.StageLabel()}";
            else if (flying) loc = $"Flying{(string.IsNullOrEmpty(bodyName) ? "" : $" near {bodyName}")}, {flight.DistanceToMothership:0} m from {ShuttleFlight.MothershipName}";
            else if (parked != null)
            {
                string fromShip = SeamlessSurface.Landed && TonysMoonLandedFrame.IsActive
                    ? $", {Vector3.Distance(parked.position, TonysMoonLandedFrame.ShipContactWorld):0} m from the ship" : "";
                loc = $"Parked{(string.IsNullOrEmpty(bodyName) ? "" : $" on {bodyName}")}{fromShip}";
            }
            else loc = "In the ship's shuttle bay";
            Text(mid, $"Location   {loc}");

            var rd = RoverDirector.Instance;
            string g = rd == null || rd.Current == null ? "not deployed"
                : $"{rd.Fuel:0} / {rd.FuelCapacity:0} u  ·  deployed{(RoverShuttleRefuel.LocksAny ? "  ·  REFUELING" : rd.ApronFilling ? "  ·  filling from the ship" : "")}";
            Text(mid, $"Grasshopper   {g}");
            Text(mid, ShuttleTanks.Extreme
                ? "EXTREME PRESET ON (Studio: Grasshopper Refuel). Reserve refills from the ship tank when the shuttle docks or returns to the bay."
                : "Reserve will refill from the ship tank when the shuttle docks or returns to the bay.", "xa-term__dim");
        }

        static void Chip(VisualElement parent, string text, bool active)
        {
            var c = new Label(text);
            c.style.fontSize = 12; c.style.letterSpacing = 1;
            c.style.paddingLeft = c.style.paddingRight = 10; c.style.paddingTop = c.style.paddingBottom = 3;
            c.style.marginRight = 6; c.style.marginBottom = 4;
            c.style.borderTopWidth = c.style.borderBottomWidth = c.style.borderLeftWidth = c.style.borderRightWidth = 1;
            var bc = active ? XenoarchPalette.Highlight : XenoarchPalette.Frame;
            c.style.borderTopColor = c.style.borderBottomColor = c.style.borderLeftColor = c.style.borderRightColor = bc;
            c.style.backgroundColor = active ? XenoarchPalette.Button : XenoarchPalette.A(XenoarchPalette.PanelDeep, 0.6f);
            c.style.color = active ? XenoarchPalette.OnButton : XenoarchPalette.Text;
            parent.Add(c);
        }

        static void CondBar(VisualElement parent, string label, string value, float fill01)
        {
            var head = new VisualElement(); head.style.flexDirection = FlexDirection.Row; head.style.justifyContent = Justify.SpaceBetween; head.style.marginTop = 6;
            var l = new Label(label); l.style.fontSize = 13; l.style.color = XenoarchPalette.SecondaryText; l.style.letterSpacing = 1;
            var v = new Label(value); v.style.fontSize = 13; v.style.color = XenoarchPalette.Text;
            head.Add(l); head.Add(v); parent.Add(head);
            var track = new VisualElement(); track.style.height = 16; track.style.marginTop = 2;
            track.style.backgroundColor = XenoarchPalette.A(XenoarchPalette.PanelDeep, 0.9f);
            track.style.borderTopWidth = track.style.borderBottomWidth = track.style.borderLeftWidth = track.style.borderRightWidth = 1;
            var fc = XenoarchPalette.A(XenoarchPalette.Frame, 0.8f);
            track.style.borderTopColor = track.style.borderBottomColor = track.style.borderLeftColor = track.style.borderRightColor = fc;
            var fill = new VisualElement(); fill.style.position = Position.Absolute; fill.style.left = 0; fill.style.top = 0; fill.style.bottom = 0;
            fill01 = Mathf.Clamp01(fill01);
            fill.style.width = Length.Percent(fill01 * 100f);
            fill.style.backgroundColor = fill01 <= 0.2f ? XenoarchPalette.WarnText : XenoarchPalette.Heading;
            track.Add(fill); parent.Add(track);
        }

        /// <summary>Right-click menu: Inspect, Move, Split, Drop, Destroy, and Combine when the item is a puzzle piece.
        /// Shared with storage so every screen stays uniform. Destroy still goes through story-critical eligibility.</summary>
        void ShowItemMenu(ItemStack st, System.Action remove, Vector2 screenPos)
        {
            HideMenu();
            if (st == null || st.IsEmpty || remove == null) return;
            _selItem = st.itemId;
            var s = Session;
            var d = Def(st.itemId);
            var art = !string.IsNullOrEmpty(st.instanceId) ? s.Artifacts.Get(st.instanceId) : null;
            var group = art != null ? s.Puzzles.GroupOf(art) : null;
            bool vehicleOut = d is DMI.Xenoarch.Vehicles.VehicleItemDefinition vdef && DMI.Xenoarch.Vehicles.RoverDirector.Instance is DMI.Xenoarch.Vehicles.RoverDirector rd && rd.IsDeployed(vdef);

            Action onMove = null; string moveLabel = null;
            if (s.AboardShip && d != null)
            {
                foreach (var kv in s.Holds)
                {
                    if (!ShipHold.Accepts(kv.Key, d.category)) continue;
                    var hold = kv.Value;
                    var role = kv.Key;
                    onMove = () => DropToCrate(role, hold, new DragDrop.Payload { kind = "backpack", index = IndexOf(st), itemId = st.itemId, container = s.Inventory });
                    moveLabel = $"Move to {role} crate";
                    break;
                }
            }

            var menu = ItemContextMenu.Show(new ItemContextMenu.Request
            {
                Session = s,
                Host = Body,
                Stack = st.Clone(),
                Inventory = s.Inventory,
                Index = IndexOf(st),
                FromHotbar = IndexOf(st) < 0,
                Remove = remove,
                Refresh = Refresh,
                MoveLabel = moveLabel,
                OnMove = onMove,
                Warning = vehicleOut ? "Recall the vehicle before dropping or destroying it." : null,
                BuildExtra = m =>
                {
                    if (group == null) return;
                    var puz = s.Puzzles;
                    var spec = ArtifactPuzzleService.Spec(group);
                    int found = puz.Pieces(group).Count;
                    var line = new Label($"{spec?.title ?? group} piece   ({found} found)");
                    line.AddToClassList("xa-term__dim"); m.Add(line);
                    string inst = st.instanceId;
                    var g = group;
                    bool can = puz.CanCombine(group);
                    string label = puz.IsSolved(group) ? "View reconstructed star map" : "Combine with other artifact";
                    var b = new Button(() => { ItemContextMenu.Hide(Body); OpenPuzzle(g, inst); }) { text = can ? label : "Combine (needs 2 puzzle pieces)" };
                    b.AddToClassList("xa-term__btn");
                    b.SetEnabled(can);
                    m.Add(b);
                }
            }, screenPos);
            _menu = menu;
        }

        int IndexOf(ItemStack st)
        {
            var inv = Session.Inventory;
            if (!string.IsNullOrEmpty(st.instanceId))
            {
                for (int i = 0; i < inv.Slots.Count; i++)
                    if (inv.Slots[i].instanceId == st.instanceId) return i;
                return -1;
            }
            for (int i = 0; i < inv.Slots.Count; i++)
            {
                var s = inv.Slots[i];
                if (!s.IsEmpty && s.itemId == st.itemId && s.count == st.count && s.SameMeta(st)) return i;
            }
            return -1;
        }

        void DoDrop(ItemStack st, System.Action remove, string name)
        {
            if (!DroppedItemPickup.SpawnInFrontOfPlayer(st, Session.Items))
            {
                UISound.Play(UISoundEvent.Error);
                Toast.Show("Can't drop that here.");
                return;
            }
            remove();
            UISound.Play(UISoundEvent.Drop);
            Toast.Show("Dropped " + name + (st.count > 1 ? $" x{st.count}" : "") + ".");
            Refresh();
        }

        void HideMenu() { if (_menu != null) { _menu.RemoveFromHierarchy(); _menu = null; } }

        void OpenPuzzle(string group, string instanceId)
        {
            var w = GetComponent<ArtifactPuzzleWindow>();
            if (w == null) w = gameObject.AddComponent<ArtifactPuzzleWindow>();
            Close();
            w.Back = () => { w.Back = null; Open(); };
            w.Show(group, instanceId);
        }

        /// <summary>Where a missing ingredient comes from: a Refiner recipe or a crafting recipe that makes it.</summary>
        static string Source(GameSession s, string itemId)
        {
            var refine = s.Materials.Recipes.FirstOrDefault(rr => rr.outputs.Any(o => o.itemId == itemId));
            if (refine != null) return $"Refiner: {refine.displayName}";
            var craft = s.Crafting.Recipes.FirstOrDefault(cr => cr.outputItemId == itemId && s.Crafting.Revealed(cr));
            if (craft != null) return $"craft: {craft.Title}";
            return s.Materials.Name(itemId) != itemId ? "dig it at a site" : null;
        }

        /// <summary>What an upgrade actually changes, from the same tables the game uses.</summary>
        static string UpgradeEffect(GameSession s, string upgradeId, int from, int to)
        {
            var ship = s.Config.starterShip; var sc = s.Config.surfaceScanner;
            switch (upgradeId)
            {
                case GameSession.UpgradeHandheldScanner when sc != null:
                    float r0 = Mathf.Max(sc.range, DMI.Xenoarch.Galaxy.ScannerStats.Pick(sc.rangeByLevel, from, sc.range)), r1 = Mathf.Max(sc.range, DMI.Xenoarch.Galaxy.ScannerStats.Pick(sc.rangeByLevel, to, sc.range));
                    return $"Scan range {r0:0} -> {r1:0} m, accuracy {Mathf.Min(0.95f, sc.accuracy + 0.06f * from):P0} -> {Mathf.Min(0.95f, sc.accuracy + 0.06f * to):P0}, depth {sc.maxDepth + 0.5f * from:0.#} -> {sc.maxDepth + 0.5f * to:0.#} m";
                case GameSession.UpgradeOrbitalScanner when ship != null:
                    return $"Orbital scan radius {DMI.Xenoarch.Galaxy.ScannerStats.Pick(ship.orbitalScanRadiusByLevel, from, 400f):0} -> {DMI.Xenoarch.Galaxy.ScannerStats.Pick(ship.orbitalScanRadiusByLevel, to, 400f):0} m";
                case GameSession.UpgradeHold when ship != null && ship.holdSlotsByLevel != null && ship.holdSlotsByLevel.Length > 0:
                    return $"Crate slots {ship.holdSlotsByLevel[Mathf.Clamp(from, 0, ship.holdSlotsByLevel.Length - 1)]} -> {ship.holdSlotsByLevel[Mathf.Clamp(to, 0, ship.holdSlotsByLevel.Length - 1)]}";
                case GameSession.UpgradeRoverFuelTank:
                {
                    var p = RoverPhysicsProfile.LoadOrDefault();
                    return $"Rover tank {p.TankCapacityAt(from):0.#} -> {p.TankCapacityAt(to):0.#} units";
                }
                case GameSession.UpgradeRoverFuelEfficiency:
                {
                    var p = RoverPhysicsProfile.LoadOrDefault();
                    float b0 = RoverPhysicsProfile.PickMul(p.fuelBurnMulByLevel, from, 1f);
                    float b1 = RoverPhysicsProfile.PickMul(p.fuelBurnMulByLevel, to, 1f);
                    return $"Rover fuel burn {b0:P0} -> {b1:P0} of stock";
                }
            }
            return null;
        }

        bool IsAboardShip() => UnityEngine.SceneManagement.SceneManager.GetActiveScene().name.StartsWith("Ship_");

        void DropToCrate(DMI.Xenoarch.Ship.StorageRole role, InventoryModel hold, DragDrop.Payload p)
        {
            var inv = Session.Inventory;
            if (p.index < 0 || p.index >= inv.Slots.Count || inv.Slots[p.index].IsEmpty) return;
            var st = inv.Slots[p.index];
            var d = Def(st.itemId);
            if (d != null && !ShipHold.Accepts(role, d.category)) { Toast.Show($"The {role} crate does not take that"); return; }
            int moved = VehicleCargo.Send(inv, hold, st.Clone());
            if (moved == 0) Toast.Show($"{role} crate is full");
            else if (!IsAboardShip()) Toast.Show($"Sent {moved} to ship storage.");
            Refresh();
        }


        void DropToVehicle(InventoryModel hold, string name, DragDrop.Payload p)
        {
            var inv = Session.Inventory;
            if (p == null || p.index < 0 || p.index >= inv.Slots.Count || inv.Slots[p.index].IsEmpty) return;
            var st = inv.Slots[p.index].Clone();
            int moved = VehicleCargo.Send(inv, hold, st);
            if (moved == 0) Toast.Show($"The {name} is full");
            else Toast.Show($"Stashed {moved} in the {name}.");
            Refresh();
        }


        /// <summary>Hotbar slot dropped on the backpack: the stored stack returns to a backpack slot. Ghost assignments
        /// (default tools not yet owned) just clear the shortcut.</summary>
        void TakeOffHotbar(int index, int preferredIndex = -1)
        {
            var bar = Session.Hotbar; string id = bar.At(index);
            if (index <= 0 || id == null) return;
            bool hadStack = bar.StackAt(index) != null;
            if (!bar.TryReturnTo(index, Session.Inventory, preferredIndex))
            {
                Toast.Show("Backpack is full. Drop or destroy an item first.");
                return;
            }
            string name = Def(id)?.DisplayNameOrId ?? id;
            Toast.Show(hadStack
                ? $"{name} returned to the backpack."
                : Session.Inventory.Count(id) > 0
                    ? $"{name} taken off the hotbar. It is still in your backpack: drag it back onto any slot."
                    : $"{name} taken off the hotbar. You don't have one yet: craft it aboard the ship, then drag it from the backpack onto the hotbar.", 4f);
        }

        readonly System.Collections.Generic.HashSet<string> _openCrates = new System.Collections.Generic.HashSet<string>();

        /// <summary>Storage summary line: click to open its contents as a tile grid; right-click a tile to inspect it.</summary>
        void CrateLine(VisualElement left, string key, Label line, System.Collections.Generic.IEnumerable<ItemStack> slots)
        {
            line.AddToClassList("xa-term__row");
            line.tooltip = "Click to show / hide the contents. Drop a backpack stack here to store it.";
            bool open = _openCrates.Contains(key);
            line.RegisterCallback<PointerUpEvent>(e =>
            {
                if (e.button != 0 || Drag.Dragging) return;
                if (!_openCrates.Remove(key)) _openCrates.Add(key);
                Refresh();
            });
            if (!open) return;
            var g = ItemSlotUI.Grid(6, 64);
            int n = 0;
            foreach (var st in slots)
            {
                if (st == null || st.IsEmpty) continue;
                n++;
                var stack = st.Clone();
                var tile = ItemSlotUI.Create(64, false);
                ItemSlotUI.Paint(tile, Def(stack.itemId), stack, false, "Right-click: inspect");
                UIClickKit.InspectOnRightClick(tile, () => stack);
                g.Add(tile);
            }
            if (n == 0) Text(left, "Empty.", "xa-term__dim"); else left.Add(g);
        }

        VisualElement HotbarTile(int k)
        {
            var bar = Session.Hotbar; string id = bar.At(k);
            var d = Def(id);
            var t = new VisualElement(); t.AddToClassList("xa-item-slot");
            t.style.width = 80; t.style.height = 80; t.style.marginRight = 4; t.style.marginBottom = 4;
            t.style.paddingLeft = t.style.paddingRight = t.style.paddingTop = t.style.paddingBottom = 0;
            t.style.backgroundColor = XenoarchPalette.PanelDark;
            t.style.borderTopWidth = t.style.borderBottomWidth = t.style.borderLeftWidth = t.style.borderRightWidth = 1;
            var bc = k == 0 ? XenoarchPalette.A(XenoarchPalette.Secondary, 0.25f) : XenoarchPalette.A(XenoarchPalette.Primary, 0.6f);
            t.style.borderTopColor = t.style.borderBottomColor = t.style.borderLeftColor = t.style.borderRightColor = bc;
            if (d != null && d.icon != null)
            {
                var img = new VisualElement { pickingMode = PickingMode.Ignore }; img.style.flexGrow = 1; XenoarchIcons.ApplyItem(img, d);
                if (Session.Inventory.Count(id) <= 0) img.style.opacity = 0.35f;
                t.Add(img);
            }
            else if (id != null) t.Add(new Label(d != null ? d.DisplayNameOrId : id) { pickingMode = PickingMode.Ignore, style = { fontSize = 9, whiteSpace = WhiteSpace.Normal } });
            var key = new Label((k + 1).ToString()) { pickingMode = PickingMode.Ignore };
            key.style.position = Position.Absolute; key.style.left = 3; key.style.top = 1; key.style.fontSize = 11; key.style.color = XenoarchPalette.Highlight;
            t.Add(key);
            bool owned = id != null && Session.Inventory.Count(id) > 0;
            t.tooltip = k == 0 ? "1: handheld scanner (fixed)" : id != null ? $"{k + 1}: {(d != null ? d.DisplayNameOrId : id)}" + (owned ? " (drag off to clear, right-click to drop or destroy)" : " (not owned yet: craft it aboard the ship)") : $"{k + 1}: empty (drag an item here)";
            if (id != null)
            {
                int slot = k; string hid = id;
                t.RegisterCallback<PointerDownEvent>(e =>
                {
                    if (e.button != 1) return;
                    e.StopPropagation();
                    var held = slot > 0 ? Session.Hotbar.StackAt(slot) : null;
                    if (held != null) { ShowItemMenu(held.Clone(), () => Session.Hotbar.Clear(slot), e.position); return; }
                    // Slot 1 (the scanner) and ghost slots (assigned but not owned yet): inspect via the item definition.
                    ItemInspector.Open(new ItemStack(hid, 1), e.position);
                });
            }
            if (k > 0)
            {
                if (id != null) Drag.Source(t, () => new DragDrop.Payload { kind = "hotbar", index = k, itemId = id, icon = d != null ? d.icon : null });
                DragDrop.Target(t, p => p.kind == "backpack" || p.kind == "hotbar", p =>
                {
                    if (p.kind == "hotbar") bar.Swap(p.index, k);
                    else if (p.kind == "backpack")
                    {
                        if (!bar.AssignFrom(k, Session.Inventory, p.index))
                            Toast.Show("Backpack is full; couldn't swap the hotbar item back.");
                    }
                    Refresh();
                });
            }
            else DragDrop.Target(t, p => true, p => Toast.Show("Slot 1 is the scanner"));
            return t;
        }

        VisualElement Tile(ItemStack st, int index)
        {
            var t = new VisualElement();
            var inv0 = Session.Inventory;
            string itemId = st.itemId; bool empty = st.IsEmpty;
            Drag.Source(t, () => empty ? null : new DragDrop.Payload { kind = "backpack", index = index, itemId = itemId, container = inv0, icon = Def(itemId)?.icon });
            t.RegisterCallback<PointerUpEvent>(e =>
            {
                if (e.button != 0 || Drag.Dragging || empty) return;
                _selItem = itemId;
                Refresh();
            });
            DragDrop.Target(t, p => p.kind == "backpack" || p.kind == "hotbar", p =>
            {
                if (p.kind == "backpack") inv0.Swap(p.index, index);
                else TakeOffHotbar(p.index, index);
                Refresh();
            });
            t.AddToClassList("xa-item-slot");
            t.style.width = 80; t.style.height = 80; t.style.marginRight = 4; t.style.marginBottom = 4;
            t.style.paddingLeft = t.style.paddingRight = t.style.paddingTop = t.style.paddingBottom = 0;
            t.style.backgroundColor = XenoarchPalette.PanelDark;
            bool sel = !st.IsEmpty && st.itemId == _selItem;
            t.style.borderTopWidth = t.style.borderBottomWidth = t.style.borderLeftWidth = t.style.borderRightWidth = 1;
            var bc = sel ? XenoarchPalette.Highlight : XenoarchPalette.A(XenoarchPalette.Secondary, 0.4f);
            t.style.borderTopColor = t.style.borderBottomColor = t.style.borderLeftColor = t.style.borderRightColor = bc;
            if (st.IsEmpty) return t;
            var d = Def(st.itemId);
            if (d != null && d.icon != null)
            {
                var img = new VisualElement { pickingMode = PickingMode.Ignore };
                img.style.flexGrow = 1; XenoarchIcons.ApplyItem(img, d);
                t.Add(img);
            }
            else t.Add(new Label(d != null ? d.DisplayNameOrId : st.itemId) { pickingMode = PickingMode.Ignore, style = { fontSize = 10, whiteSpace = WhiteSpace.Normal } });
            var art = !string.IsNullOrEmpty(st.instanceId) ? Session.Artifacts.Get(st.instanceId) : null;
            var group = art != null ? Session.Puzzles.GroupOf(art) : null;
            if (group != null)
            {
                var mark = new VisualElement { pickingMode = PickingMode.Ignore };
                mark.style.position = Position.Absolute; mark.style.left = 4; mark.style.top = 4; mark.style.width = 8; mark.style.height = 8; mark.style.backgroundColor = XenoarchPalette.Primary;
                t.Add(mark);
            }
            int slot = index;
            t.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 1 || Session.Inventory.Slots[slot].IsEmpty) return;
                e.StopPropagation();
                var cur = Session.Inventory.Slots[slot];
                _selItem = cur.itemId;
                ShowItemMenu(cur.Clone(), () => Session.Inventory.TakeAt(slot), e.position);
            });
            if (st.count > 1)
            {
                var n = new Label(st.count.ToString()) { pickingMode = PickingMode.Ignore };
                n.style.position = Position.Absolute; n.style.right = 3; n.style.bottom = 1; n.style.fontSize = 12; n.style.color = Color.white;
                t.Add(n);
            }
            t.tooltip = ItemSlotUI.TooltipFor(d, st, (group != null ? "Puzzle piece. " : "") + "Right-click: Inspect, Move, Split, Drop, Destroy");
            return t;
        }
    }
}
