using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Crafting;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Materials;
using DMI.Xenoarch.Objectives;
using DMI.Xenoarch.Save;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Phase 2 M4 focused code-level check (Edit Mode only: no Play Mode, no scenes, in-memory saves). Covers recipe data
    /// (ids resolve, no tree cycles, every branch populated), the crafting tree ("?" nodes and unlock hints), resource
    /// discovery (collected + surveyed), crafting XP / levels, credit costs, the stored upgrades and their effects (fuel,
    /// rover modifiers, refiner, suit ratings), pins as objectives, requirement gates and hints, and save/load of the new keys.
    /// Menu Xenoarch/Validate/Run Phase 2 M4 Check, or trigger file Temp/xenoarch_m4check.trigger. Report: Logs/xenoarch_m4_check.txt.
    /// </summary>
    [InitializeOnLoad]
    public static class XenoarchM4Check
    {
        public const string Trigger = "Temp/xenoarch_m4check.trigger";
        public const string ReportPath = "Logs/xenoarch_m4_check.txt";
        static int _pass, _fail;
        static readonly StringBuilder Report = new StringBuilder();
        static double _next;

        static XenoarchM4Check() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || !File.Exists(Trigger)) return;
            try { File.Delete(Trigger); } catch { return; }
            Run();
        }

        static void Check(bool ok, string what) { if (ok) _pass++; else _fail++; Report.AppendLine($"{(ok ? "PASS" : "FAIL")}  {what}"); }
        static void Section(string title) => Report.AppendLine($"--- {title}");
        static void Info(string line) => Report.AppendLine("      " + line);

        [MenuItem("Xenoarch/Validate/Run Phase 2 M4 Check", priority = 104)]
        public static bool Run()
        {
            _pass = _fail = 0; Report.Clear();
            Report.AppendLine($"Xenoarch Phase 2 M4 check {System.DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}, Unity {Application.unityVersion}");
            XenoarchConfig config = null;
            try { config = AssetDatabase.LoadAssetAtPath<XenoarchConfig>(XenoarchSetup.ConfigPath); RunAll(config); }
            catch (System.Exception e) { Check(false, "Unexpected exception: " + e); }
            finally
            {
                ResourceProfiles.ClearCache(); GeneratedMaterialTable.ClearCache();
                if (config != null && config.galaxy != null) ProceduralGalaxy.ResetForTooling(config.galaxy);
            }
            Report.AppendLine($"SUMMARY: {_pass} passed, {_fail} failed");
            Directory.CreateDirectory("Logs");
            File.WriteAllText(ReportPath, Report.ToString());
            Debug.Log($"[Xenoarch] Phase 2 M4 check: {_pass} passed, {_fail} failed ({ReportPath})");
            return _fail == 0;
        }

        static void Give(GameSession s, CraftRecipe r, int times = 1) { foreach (var i in r.ingredients) s.Stock.Add(i.itemId, i.count * times); }

        static bool Make(GameSession s, CraftRecipe r)
        {
            if (!s.Crafting.TryCraft(r)) return false;
            for (int i = 0; i < 100 && s.Crafting.Busy; i++) s.Crafting.Tick(1f);
            return !s.Crafting.Busy;
        }

        static void RunAll(XenoarchConfig config)
        {
            Check(config != null && config.itemRegistry != null && config.galaxy != null, "Config, item registry and galaxy");
            if (config == null || config.itemRegistry == null || config.galaxy == null) return;
            var reg = config.itemRegistry;
            var s = new GameSession(config, reg, new MemorySaveStorage());
            s.StartNewGame();
            var c = s.Crafting;
            var recipes = c.Recipes.Where(r => r != null).ToList();

            // ---------------------------------------------------------------- data
            Section("Recipe data");
            Check(recipes.Count == config.craftRecipes.Count && recipes.Select(r => r.Id).Distinct().Count() == recipes.Count, $"{recipes.Count} recipes, unique ids, none missing from the config list");
            var bad = new List<string>();
            foreach (var r in recipes)
            {
                foreach (var i in r.ingredients) if (!reg.TryGetItem(i.itemId, out _)) bad.Add($"{r.Id}: ingredient {i.itemId}");
                if (!r.IsUpgrade && !reg.TryGetItem(r.outputItemId, out _)) bad.Add($"{r.Id}: output {r.outputItemId}");
                foreach (var d in r.discoverResources) if (!(reg.TryGetItem(d, out var def) && def is MaterialDefinition)) bad.Add($"{r.Id}: discover {d}");
                foreach (var p in r.prerequisiteRecipes) if (c.Find(p) == null) bad.Add($"{r.Id}: prerequisite {p}");
                if (r.IsUpgrade && UpgradeCatalog.Find(r.upgradeId) == null) bad.Add($"{r.Id}: upgrade {r.upgradeId} not in the catalog");
                if (r.IsUpgrade && r.upgradeLevel > s.UpgradeMax(r.upgradeId)) bad.Add($"{r.Id}: level {r.upgradeLevel} > max {s.UpgradeMax(r.upgradeId)}");
                if (r.discoverCount > r.discoverResources.Count) bad.Add($"{r.Id}: discoverCount > list");
            }
            Check(bad.Count == 0, "Ingredients, outputs, discovery materials, prerequisites and upgrade ids resolve" + (bad.Count > 0 ? ": " + string.Join("; ", bad.Take(8)) : ""));
            foreach (var u in UpgradeCatalog.All.Where(u => u.storedMax > 0))
                for (int l = 1; l <= u.storedMax; l++)
                    if (!recipes.Any(r => r.upgradeId == u.id && r.upgradeLevel == l)) bad.Add($"{u.id} level {l} has no recipe");
            Check(bad.Count == 0, "Every stored upgrade level has a recipe" + (bad.Count > 0 ? ": " + string.Join("; ", bad.Take(8)) : ""));
            Check(recipes.All(r => !string.IsNullOrEmpty(r.displayName) && !string.IsNullOrEmpty(r.description)) && s.Gates.Gates.All(gt => !string.IsNullOrEmpty(gt.hint) && !string.IsNullOrEmpty(gt.action)),
                "Recipe names / descriptions and gate hints are all filled in (no YAML-truncated text)");
            bool cyc = false;
            var state = new Dictionary<string, int>();
            bool Visit(CraftRecipe r) { if (state.TryGetValue(r.Id, out var v)) return v == 1; state[r.Id] = 1; foreach (var p in c.Parents(r)) if (Visit(p)) return true; state[r.Id] = 2; return false; }
            foreach (var r in recipes) if (Visit(r)) { cyc = true; break; }
            Check(!cyc, "Crafting tree has no cycles");

            var tree = CraftingTree.Build(c, s.CraftProgress);
            var byBranch = tree.GroupBy(n => n.branch).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var b in new[] { CraftBranch.Suit, CraftBranch.Rover, CraftBranch.Ship, CraftBranch.DigTools, CraftBranch.Scanners, CraftBranch.Navigation, CraftBranch.Components, CraftBranch.Refining })
            {
                int n = byBranch.TryGetValue(b, out var l) ? l.Count : 0;
                Check(n >= 3, $"Branch {b}: {n} nodes, max depth {(n > 0 ? l.Max(x => x.depth) : 0)}");
            }
            Check(recipes.Where(r => r.IsUpgrade && UpgradeCatalog.IsPlaceholder(r.upgradeId)).All(r => c.MissingReason(r) == "Coming in a later update" || !c.Revealed(r) || c.MissingReason(r).StartsWith("Requires")),
                "Ship placeholder upgrades can't be crafted");

            // ---------------------------------------------------------------- tree at New Game
            Section("Tree at New Game: '?' nodes and unlock hints");
            var hidden = tree.Where(n => n.state == CraftNodeState.Hidden).ToList();
            Info($"{tree.Count} nodes: {hidden.Count} hidden, {tree.Count(n => n.state == CraftNodeState.Locked)} locked, {tree.Count(n => n.state == CraftNodeState.NeedsMaterials)} need materials, {tree.Count(n => n.state == CraftNodeState.Ready)} ready; crafting level {s.CraftProgress.Level}, {s.ResourceDiscovery.FoundCount} resource(s) found");
            Check(hidden.Count > 0 && hidden.All(n => n.title == "?" && !string.IsNullOrEmpty(n.hint)), "Hidden nodes show '?' with an unlock hint");
            var hs = tree.First(n => n.recipe.Id == "craft.heat_shield");
            Check(hs.state == CraftNodeState.Hidden && hs.hint.Contains("more resource"), $"Heat shield is hidden: \"{hs.hint}\"");
            Info("Found at New Game: " + string.Join(", ", s.ResourceDiscovery.State.found.Select(x => $"{x.itemId} ({x.how})")));
            Check(tree.Any(n => n.branch == CraftBranch.Components && n.state != CraftNodeState.Hidden), "Some component recipes are open at New Game (the tree isn't stuck)");
            Check(tree.Where(n => n.parents.Count == 0 && n.recipe.DiscoverNeeded == 0 && string.IsNullOrEmpty(n.recipe.unlockFact)).All(n => n.state != CraftNodeState.Hidden), "Root nodes with no discovery requirement are visible");

            // ---------------------------------------------------------------- discovery
            Section("Resource discovery (collected + surveyed)");
            int found = 0; s.ResourceDiscovery.Found += (_, __) => found++;
            string frost = "material.methane_frost";
            bool had = s.ResourceDiscovery.IsFound(frost);
            s.Stock.Add(frost, 1);
            Check(s.ResourceDiscovery.IsFound(frost) && (had || (found == 1 && s.ResourceDiscovery.Get(frost).how == ResourceFoundHow.Collected)), $"Picking up {frost} records it as collected (already found: {had})");
            var mars = "body.sol.mars";
            s.Survey.NoteLanded(mars);
            var marsMats = s.Survey.Profile(mars)?.entries.Select(e => e.itemId).Where(s.ResourceDiscovery.IsResource).ToList() ?? new List<string>();
            Check(marsMats.Count > 0 && marsMats.All(s.ResourceDiscovery.IsFound), $"Sampling Mars records its {marsMats.Count} profile material(s) as found");
            Check(!s.ResourceDiscovery.IsFound("item.component.wiring"), "Only materials count as resources");
            int left = hs.recipe.DiscoverNeeded - c.DiscoverFound(hs.recipe);
            Info($"Heat shield now: {c.DiscoverFound(hs.recipe)}/{hs.recipe.DiscoverNeeded} resources, reason \"{c.MissingReason(hs.recipe)}\"");
            foreach (var d in hs.recipe.discoverResources) s.ResourceDiscovery.Mark(d, ResourceFoundHow.Collected);
            Check(c.Revealed(hs.recipe) && CraftingTree.Node(c, s.CraftProgress, hs.recipe).title != "?", "Finding the heat shield's resources reveals it");

            // ---------------------------------------------------------------- XP, levels, prerequisites
            Section("Crafting XP, levels and prerequisites");
            Check(CraftingProgress.LevelFor(0) == 1 && CraftingProgress.LevelFor(40) == 2 && CraftingProgress.LevelFor(479) == 4 && CraftingProgress.LevelFor(480) == 5, "Level thresholds 0/40/120/260/480");
            s.ResourceDiscovery.MarkAll();
            c.AboardShip = () => true;
            var circuit = c.Find("craft.circuit"); var wiring = c.Find("craft.wiring");
            s.CraftProgress.State.xp = 0; s.CraftProgress.State.crafted.Clear();
            Check(c.MissingReason(circuit) == "Requires crafting level 2", $"Circuit gated by level: \"{c.MissingReason(circuit)}\"");
            s.CraftProgress.State.xp = 40;
            Check((c.MissingReason(circuit) ?? "").StartsWith("Craft "), $"Then by its parent: \"{c.MissingReason(circuit)}\"");
            int lvlUps = 0; s.CraftProgress.LevelUp += _ => lvlUps++;
            s.CraftProgress.State.xp = 39;
            Give(s, wiring); int xp0 = s.CraftProgress.Xp;
            Check(Make(s, wiring) && s.CraftProgress.HasCrafted(wiring.Id) && s.CraftProgress.Xp == xp0 + wiring.Xp && lvlUps == 1, $"Crafting wiring: +{wiring.Xp} XP, recorded, level up to {s.CraftProgress.Level}");
            Give(s, circuit);
            Check(c.MissingReason(circuit) == null, "Circuit open once level and parent are met");

            // ---------------------------------------------------------------- credits + new upgrades
            Section("Credit costs and new upgrades");
            s.CraftProgress.UnlockAll();
            var nav1 = c.Find("craft.nav_computer_1");
            if (!s.CraftProgress.HasCrafted("craft.circuit")) { Give(s, circuit); Make(s, circuit); }
            Give(s, nav1);
            int cr = s.Economy.Credits;
            if (cr >= nav1.creditCost) s.Economy.Spend(cr, "test", null, null, 1);
            Check(c.MissingReason(nav1) == $"Needs {nav1.creditCost} credits (have 0)", $"Credit cost blocks: \"{c.MissingReason(nav1)}\"");
            s.Economy.Earn(nav1.creditCost + 50, "test");
            var body = config.galaxy.FindBody(mars);
            float fuel0 = s.Exploration.FuelCost(body);
            Check(Make(s, nav1) && s.Economy.Credits == 50 && s.UpgradeLevel(UpgradeCatalog.NavComputer) == 1, "Crafting Navigation Computer I spends its credits and installs level 1");
            float fuel1 = s.Exploration.FuelCost(body);
            Check(fuel0 <= 0f || Mathf.Abs(fuel1 / fuel0 - 0.9f) < 0.02f, $"In-system fuel to Mars {fuel0:0.##} -> {fuel1:0.##} (-10%)");
            var spend = c.SpendCredits; c.SpendCredits = (_, __) => false;
            var nav2 = c.Find("craft.nav_computer_2"); Give(s, nav2); s.Economy.Earn(nav2.creditCost, "test");
            int stock = nav2.ingredients.Sum(i => s.Stock.Count(i.itemId));
            Check(!Make(s, nav2) || (s.UpgradeLevel(UpgradeCatalog.NavComputer) == 1 && nav2.ingredients.Sum(i => s.Stock.Count(i.itemId)) == stock), "A failed credit spend keeps the ingredients and installs nothing");
            c.SpendCredits = spend;
            var ftl = c.Find("craft.ftl_efficiency_1");
            Check(!s.Discovery.Has(ProceduralGalaxy.NavDriveFact) && (c.MissingReason(ftl) ?? "").StartsWith("Requires: "), $"FTL efficiency needs the nav drive: \"{c.MissingReason(ftl)}\"");

            Section("Upgrade effects (runtime only)");
            Check(UpgradeEffects.Rover(_ => 0).IsIdentity, "No rover upgrades = identity (RoverPhysicsProfile values untouched)");
            var rprof = AssetDatabase.FindAssets("t:RoverPhysicsProfile").Select(g => AssetDatabase.LoadAssetAtPath<DMI.Xenoarch.Vehicles.RoverPhysicsProfile>(AssetDatabase.GUIDToAssetPath(g))).FirstOrDefault(p => p != null);
            string before = rprof != null ? JsonUtility.ToJson(rprof) : "";
            int raised = 0; System.Action onCh = () => raised++; UpgradeEffects.Changed += onCh;
            s.Upgrades.Raise(UpgradeCatalog.RoverTires); s.Upgrades.Raise(UpgradeCatalog.RoverMotor);
            UpgradeEffects.Changed -= onCh;
            var m = UpgradeEffects.Rover(s.UpgradeLevel);
            Check(Mathf.Approximately(m.grip, 1.15f) && Mathf.Approximately(m.acceleration, 1.1f) && raised == 2, $"Tires I + Motors I: grip x{m.grip:0.00}, accel x{m.acceleration:0.00}, top speed x{m.topSpeed:0.00} (Changed raised {raised}x)");
            Check(rprof == null || JsonUtility.ToJson(rprof) == before, "Rover physics profile asset unchanged");
            s.Upgrades.Raise(UpgradeCatalog.RefinerSpeed);
            Check(Mathf.Approximately(s.Materials.RefineTimeScale(), 0.85f), "Refiner Speed I: jobs take 85% of the time");
            s.Upgrades.Raise(UpgradeCatalog.SuitCold); s.Upgrades.Raise(UpgradeCatalog.SuitCold);
            var suit = UpgradeEffects.Suit(s.UpgradeLevel);
            Check(Mathf.Approximately(suit.minTempC, -160f), $"Cold-Weather Suit II rated to {suit.minTempC} °C");

            // ---------------------------------------------------------------- pins
            Section("Pinned requirements become objectives");
            var heat2 = c.Find("craft.suit_heat_2");
            s.CraftProgress.State.pinned.Clear();
            var hiddenR = recipes.FirstOrDefault(r => !c.Revealed(r));
            Check(hiddenR == null || !s.CraftProgress.Pin(hiddenR.Id), "'?' recipes can't be pinned");
            Check(s.CraftProgress.Pin(heat2.Id) && s.CraftProgress.Pin(nav2.Id) && !s.CraftProgress.Pin(ftl.Id), $"Two pins max ({CraftingProgress.MaxPins})");
            var pinView = s.Objectives.All().FirstOrDefault(v => v.id == "pin:" + heat2.Id);
            Check(pinView != null && pinView.lines.Count >= 2 && pinView.title.StartsWith("Upgrade: "), $"Pin shows as objective \"{pinView?.title}\" with {pinView?.lines.Count} line(s)");

            // ---------------------------------------------------------------- gates
            Section("Requirement gates and hints");
            Check(s.Gates.Gates.Count() >= 8, $"{s.Gates.Gates.Count()} gate assets loaded");
            var io = s.Gates.Check("gate.land.io");
            Check(!io.passed && io.hint == "Heat shield module required", $"Io blocked: \"{io.hint}\"");
            string shown = null; int shownN = 0; s.Notifications.HintShown += (k, t) => { shown = t; shownN++; };
            s.Gates.TryPass("gate.land.io", out _); s.Gates.TryPass("gate.land.io", out _);
            Check(shown == io.hint && shownN == 1, $"Hint toast shown once within the {NotificationService.HintCooldown}s cooldown");
            s.Upgrades.Raise(UpgradeCatalog.HeatShield);
            Check(s.Gates.Check("gate.land.io").passed, "Installing the heat shield opens gate.land.io");
            Check(s.Gates.Check("gate.no.such.gate").passed, "Unknown gate ids pass");
            var titan = s.Gates.Check("gate.eva.titan");
            Check(!titan.passed && titan.missing.Count == 2, $"Titan EVA: cold suit II met, {titan.missing.Count} missing (pressure, filter)");
            Check(!s.Gates.Check("gate.travel.outer_sol").passed && !s.Gates.Check("gate.rover.cryo").passed, "Outer Sol and cryo rover gates closed without their upgrades");
            var rec = s.Gates.CheckRecipe(c.Find("craft.ship_drive_2"));
            Check(!rec.passed && !string.IsNullOrEmpty(rec.hint), $"Locked recipe shows what unlocks it: \"{rec.hint}\"");

            // ---------------------------------------------------------------- gate wiring (call sites)
            Section("Gates at the call sites (landing, plotting, rover)");
            var g = config.galaxy; var ioB = g.FindBody("body.sol.io"); var euB = g.FindBody("body.sol.europa"); var jupB = g.FindBody("body.sol.jupiter"); var marsB = g.FindBody(mars);
            Check(ioB != null && euB != null && jupB != null, "Io, Europa and Jupiter exist");
            string shownHint = null; s.Notifications.HintShown += (k, t) => shownHint = t;
            Check(BodyGates.LandingBlock(s, ioB, false) == "Heat-resistant suit II and radiation shielding II required", $"Io landing (heat shield installed): walk-out gate blocks: \"{BodyGates.LandingBlock(s, ioB, false)}\"");
            Check(BodyGates.LandingBlock(s, euB, false) != null && BodyGates.LandingBlock(s, marsB, false) == null, "Europa walk-out blocked, Mars open");
            Check(BodyGates.TravelBlock(s, jupB, false, false) == "Outer-system drive upgrade required" && BodyGates.TravelBlock(s, marsB, false, false) == null, "Plotting to Jupiter needs the outer-system drive, Mars doesn't");
            string why; bool canJ = s.Exploration.CanTravel(jupB, out why);
            Check(!canJ && why == "Outer-system drive upgrade required", $"ExplorationService.CanTravel carries the hint: \"{why}\"");
            var jumpHint = BodyGates.TravelBlock(s, jupB, true, false);
            Check(jumpHint != null && jumpHint.StartsWith("Navigation drive required"), $"Interstellar jump needs the navigation drive: \"{jumpHint}\" (navdrive fact {s.Discovery.Has(ProceduralGalaxy.NavDriveFact)}, gate {(s.Gates.Find("gate.travel.interstellar") != null)})");
            Check(BodyGates.RoverBlock(s, euB, false) == "Rover heater required" && BodyGates.RoverBlock(s, marsB, false) == null, "Rover on Europa needs the heater, Mars doesn't");
            shownHint = null; BodyGates.TravelBlock(s, jupB, false, true);
            Check(shownHint == "Outer-system drive upgrade required", "show:true pops the hint toast");
            s.Upgrades.Raise(UpgradeCatalog.OuterDrive); s.Upgrades.Raise(UpgradeCatalog.RoverHeater);
            Check(BodyGates.TravelBlock(s, jupB, false, false) == null && BodyGates.RoverBlock(s, euB, false) == null, "Outer drive and heater open their gates");

            // ---------------------------------------------------------------- component trader
            Section("Trader components");
            var sensor = c.Find("craft.nav_computer_1");
            foreach (var i in sensor.ingredients) s.Stock.Remove(i.itemId, s.Stock.Count(i.itemId));
            var offers = ComponentTrader.Quote(s, sensor);
            Info("Offers: " + (offers.Count == 0 ? "none" : string.Join(", ", offers.Select(o => $"{o.missing} {o.itemId} @ {o.unitPrice} ({o.vendorName})"))));
            s.Economy.Earn(ComponentTrader.Total(offers) + 10, "test");
            int crB = s.Economy.Credits;
            Check(offers.Count > 0 && (ComponentTrader.Buy(s, offers) == null && s.Economy.Credits == crB - ComponentTrader.Total(offers) && offers.All(o => s.Stock.Count(o.itemId) >= o.missing)), $"Buying missing parts ({ComponentTrader.Total(offers)} cr)");

            // ---------------------------------------------------------------- save / load
            Section("Save/load of upgrades.levels, materials.discovered, crafting.progress (CurrentVersion stays " + SaveService.CurrentVersion + ")");
            Check(SaveService.CurrentVersion == 1, "SaveService.CurrentVersion unchanged (1)");
            s.CraftProgress.BackFill();   // upgrades raised directly above count as crafted (the load would back-fill them too)
            string up = JsonUtility.ToJson(s.Upgrades.State), cp = JsonUtility.ToJson(s.CraftProgress.State); int fc = s.ResourceDiscovery.FoundCount;
            Check(s.Saves.Save("m4"), "Save");
            s.StartNewGame();
            Check(s.Upgrades.State.levels.Count == 0 && s.CraftProgress.State.pinned.Count == 0 && s.UpgradeLevel(UpgradeCatalog.HeatShield) == 0, "New Game clears upgrades and pins");
            int posts = 0; s.Notifications.Posted += _ => posts++; found = 0;
            Check(s.Saves.TryRead("m4", out var f, out var err), "Read " + err); s.Saves.Apply(f);
            Check(posts == 0 && found == 0, $"Loading raises no notices ({posts} posted, {found} found events)");
            Check(JsonUtility.ToJson(s.Upgrades.State) == up && JsonUtility.ToJson(s.CraftProgress.State) == cp && s.ResourceDiscovery.FoundCount == fc, $"Upgrade levels, crafting progress and found resources restored ({s.ResourceDiscovery.FoundCount}/{fc} found; upgrades {(JsonUtility.ToJson(s.Upgrades.State) == up ? "same" : JsonUtility.ToJson(s.Upgrades.State) + " vs " + up)}; progress {(JsonUtility.ToJson(s.CraftProgress.State) == cp ? "same" : JsonUtility.ToJson(s.CraftProgress.State) + " vs " + cp)})");
            s.Saves.TryRead("m4", out var old, out _);
            old.sections.RemoveAll(sec => sec.key == UpgradeStore.Key || sec.key == CraftingProgress.Key || sec.key == ResourceDiscoveryService.Key);
            s.Saves.Apply(old);
            int xpOld = s.CraftProgress.Xp;
            Check(s.Upgrades.State.levels.Count == 0 && s.ResourceDiscovery.FoundCount > 0, $"Save without the new keys: no stored upgrades, {s.ResourceDiscovery.FoundCount} resource(s) back-filled from stock / survey, {s.CraftProgress.State.crafted.Count} installed upgrade(s) back-filled as crafted ({xpOld} XP)");
            s.Saves.Apply(old);
            Check(s.CraftProgress.Xp == xpOld, "Back-fill is idempotent");

            // ---------------------------------------------------------------- bare service (editor setup checks)
            var bare = new CraftingService(reg, s.Stock, recipes);
            Check(bare.Revealed(hs.recipe) && bare.MissingReason(c.Find("craft.circuit")) != "Requires crafting level 2", "A bare CraftingService stays permissive (no tree gating without a session)");
        }
    }
}
