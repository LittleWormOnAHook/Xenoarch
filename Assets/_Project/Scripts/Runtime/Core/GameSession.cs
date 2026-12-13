using System;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Inventory;
using DMI.Xenoarch.Items;
using DMI.Xenoarch.Objectives;
using DMI.Xenoarch.Save;
using DMI.Xenoarch.World;
using UnityEngine;

namespace DMI.Xenoarch.Core
{
    /// <summary>Where the player is. Saved as section "player.location".</summary>
    [Serializable]
    public sealed class PlayerLocationState
    {
        public string sceneName;
        public string spawnId;
        public bool hasPose;
        public Vector3 position;
        public float yaw;
    }

    /// <summary>
    /// All runtime game state for one playthrough plus the services that operate on it. Plain C# (composition root
    /// is <see cref="XenoarchRuntime"/>), so systems receive what they need instead of reaching into singletons.
    /// Static definitions (ScriptableObjects) are referenced; player/world state is separate and serialisable.
    /// </summary>
    public sealed class GameSession
    {
        public XenoarchConfig Config { get; }
        public IItemLookup Items { get; }
        public InventoryModel Inventory { get; }
        /// <summary>Ship storage, one inventory per crate role (Artifacts / Equipment / General). Slots grow with
        /// <c>ShipState.holdLevel</c>. Crates with the same role share an inventory.</summary>
        public readonly System.Collections.Generic.Dictionary<DMI.Xenoarch.Ship.StorageRole, InventoryModel> Holds = new System.Collections.Generic.Dictionary<DMI.Xenoarch.Ship.StorageRole, InventoryModel>();
        public InventoryModel Hold(DMI.Xenoarch.Ship.StorageRole role) => Holds[role];
        public WorldPersistence World { get; }
        /// <summary>Per-save world seed (separate from galaxySeed). Rolled on New Game; Tony's Moon POIs use it.</summary>
        public WorldSeedState WorldSeed { get; set; } = WorldSeedState.Roll();
        public SaveService Saves { get; }
        public ExplorationService Exploration { get; }
        public DMI.Xenoarch.Discovery.DiscoveryService Discovery { get; }
        /// <summary>Random valuable caches on planets (handheld-scanner finds, not part of the discovery chain).</summary>
        public DMI.Xenoarch.Valuables.ValuableService Valuables { get; }
        public DMI.Xenoarch.Journals.JournalService Journals { get; }
        public DMI.Xenoarch.Artifacts.ArtifactService Artifacts { get; }
        /// <summary>Phase 2 M1: the artifact pool generated sites actually use (tooling: Galaxy Snapshot).</summary>
        /// <summary>Frozen pool v1 (explicit ordered ids, <see cref="DMI.Xenoarch.Galaxy.ProceduralArtifactPools"/>); no longer
        /// rebuilt from ItemRegistry order. Verified equal to the old registry filter by the Galaxy Snapshot baseline.</summary>
        public static System.Collections.Generic.IList<string> RuntimeArtifactPool(IItemLookup items) => DMI.Xenoarch.Galaxy.ProceduralArtifactPools.ForVersion(1);

        /// <summary>Fragment puzzles (e.g. the Vael star map that reveals Proxima Centauri).</summary>
        public DMI.Xenoarch.Artifacts.ArtifactPuzzleService Puzzles { get; }
        /// <summary>Phase 2 M1: the central artifact eligibility gate (story-critical protection, star-map safeguards).</summary>
        public DMI.Xenoarch.Artifacts.ArtifactEligibility Eligibility { get; }
        /// <summary>Phase 2 M1: runtime recovery of items mandatory progression still needs.</summary>
        public DMI.Xenoarch.Artifacts.ArtifactRecoveryService Recovery { get; }

        /// <summary>True if the player can reach this unique instance: backpack, any ship crate, or held for pickup at the lab.</summary>
        public bool OwnsInstance(string instanceId) =>
            !string.IsNullOrEmpty(instanceId) && (Inventory.ContainsInstance(instanceId) || System.Linq.Enumerable.Any(Holds.Values, h => h.ContainsInstance(instanceId))
            || DMI.Xenoarch.Inventory.VehicleCargo.OwnsInstance(this, instanceId)
            || (Cargo != null && Cargo.ContainsInstance(instanceId))
            || (Recovery != null && Recovery.IsPending(instanceId)));
        public DMI.Xenoarch.Excavation.ExcavationService Excavation { get; }
        /// <summary>Dig site maps: fenced site codes (Ma1), refined-scan spots (Ma11) and their dig state.</summary>
        public DMI.Xenoarch.Excavation.DigSiteMapsService DigMaps { get; }
        public DMI.Xenoarch.Exploration.WaypointService Waypoints { get; }
        public DMI.Xenoarch.Materials.MaterialsService Materials { get; }
        /// <summary>Backpack + the three ship crates as one stock (refiner and crafting take from it, backpack first).</summary>
        public ItemPool Stock { get; }
        /// <summary>Shuttle and rover stashes (t303u). Empty in older saves.</summary>
        public DMI.Xenoarch.Inventory.VehicleCargo VehicleCargo { get; }
        /// <summary>Cargo save version, Test All flag and the overflow list ("cargo.meta").</summary>
        public CargoState Cargo { get; private set; }
        public DMI.Xenoarch.Crafting.CraftingService Crafting { get; }
        public bool AboardShip => Location != null && Location.sceneName == SceneNames.ShipStarter;
        public PlayerLocationState Location { get; internal set; } = new PlayerLocationState();
        public float PlaySeconds { get; set; }

        /// <summary>Hotbar assignment (keys 1-8), saved; missing in old saves = default layout.</summary>
        public Hotbar Hotbar { get; }
        public const string LocationKey = "player.location";
        public const string InventoryKey = "player.inventory";
        public const string WorldKey = "world.persistence";

        public GameSession(XenoarchConfig config, IItemLookup items, ISaveStorage storage)
        {
            Config = config != null ? config : throw new ArgumentNullException(nameof(config));
            Items = items ?? throw new ArgumentNullException(nameof(items));
            Inventory = new InventoryModel(items, CargoCapacity.Pack(0));   // New Game base (10); upgrades raise it (CargoCapacity)
            World = new WorldPersistence(WorldKey, 10);
            Saves = new SaveService(storage);

            Saves.Register(new JsonStateSection<PlayerLocationState>(LocationKey, 0, () => Location, v => Location = v));
            Saves.Register(new InventorySection(InventoryKey, 0, Inventory, CargoCapacity.Pack(0)));
            Hotbar = new Hotbar(() => Config.surfaceScanner != null ? Config.surfaceScanner.itemId : "item.tool.handheld_scanner",
                () => { var l = new System.Collections.Generic.List<string>(); foreach (var t in DMI.Xenoarch.Excavation.DigTools.All) { l.Add(t.itemId); if (t.itemId == DMI.Xenoarch.Excavation.SonicTools.ExcavatorId) l.Add(DMI.Xenoarch.Excavation.SonicTools.LegacyPrecisionId); } l.Add(DMI.Xenoarch.Excavation.DepthProbeDefinition.Load().itemId); return l; });
            Saves.Register(new JsonStateSection<HotbarData>(Hotbar.Key, 0, () => Hotbar.Data, v => Hotbar.Set(v)));
            Inventory.ExtraStacks = () => Hotbar.StoredStacks;
            Inventory.ExtraRemove = (id, n) => Hotbar.Remove(id, n);
            Inventory.ExtraRemoveInstance = id => Hotbar.RemoveInstance(id);
            Inventory.Changed += () => Hotbar.ShelveFrom(Inventory);
            Saves.Register(World);
            Saves.Register(new JsonStateSection<WorldSeedState>(WorldSeedState.Key, 11,
                () => WorldSeed ?? WorldSeedState.Roll(),
                v =>
                {
                    WorldSeed = (v == null || v.worldSeed == 0) ? WorldSeedState.Roll() : v;
                },
                WorldSeedState.Roll));
            Exploration = new ExplorationService(config.galaxy, config.starterShip, config.siteRegistry, Saves);
            Exploration.Clock = () => PlaySeconds;
            Discovery = new DMI.Xenoarch.Discovery.DiscoveryService(config.discoveryChains, Exploration, Saves) { Clock = () => PlaySeconds };
            Artifacts = new DMI.Xenoarch.Artifacts.ArtifactService(items, config.civilizations, Discovery, Saves) { Clock = () => PlaySeconds, TranslationCap = config.labTranslationCap };
            Puzzles = new DMI.Xenoarch.Artifacts.ArtifactPuzzleService(Artifacts, Discovery, Saves) { Clock = () => PlaySeconds };
            Excavation = new DMI.Xenoarch.Excavation.ExcavationService(Saves);
            DigMaps = new DMI.Xenoarch.Excavation.DigSiteMapsService(Saves);
            Waypoints = new DMI.Xenoarch.Exploration.WaypointService(Saves);
            Materials = new DMI.Xenoarch.Materials.MaterialsService(items, Inventory, config.refineRecipes, Saves);
            Valuables = new DMI.Xenoarch.Valuables.ValuableService(Saves);
            Journals = new DMI.Xenoarch.Journals.JournalService(Saves) { Clock = () => PlaySeconds };
            foreach (DMI.Xenoarch.Ship.StorageRole role in System.Enum.GetValues(typeof(DMI.Xenoarch.Ship.StorageRole)))
            {
                var hold = new InventoryModel(items, DMI.Xenoarch.Ship.ShipHold.SlotsFor(config.starterShip, 0));
                Holds[role] = hold;
                Saves.Register(new DMI.Xenoarch.Ship.ShipHold.Section(role, hold, () => DMI.Xenoarch.Ship.ShipHold.SlotsFor(config.starterShip, Exploration.Ship.holdLevel)));
            }
            VehicleCargo = new DMI.Xenoarch.Inventory.VehicleCargo(items);
            Stock = new ItemPool(items, Inventory, HoldOrder);
            Puzzles.Owns = OwnsInstance;
            // Phase 2 M1: one eligibility gate for every artifact path, and recovery for mandatory items.
            Eligibility = new DMI.Xenoarch.Artifacts.ArtifactEligibility(Artifacts, Puzzles, Discovery) { Owns = OwnsInstance };
            Artifacts.Gate = Eligibility.Check;
            Recovery = new DMI.Xenoarch.Artifacts.ArtifactRecoveryService(Artifacts, Puzzles, Eligibility, Discovery, Inventory, ArtifactCrates, Saves) { Clock = () => PlaySeconds };
            Recovery.Definitions = () => AllArtifactDefinitions(items);
            System.Func<string, bool> bulkGuard = id => { var a = Artifacts.Get(id); return a == null || !Eligibility.Check(a, DMI.Xenoarch.Artifacts.ArtifactAction.Dismantle).IsBlocked; };
            Inventory.CanBulkRemoveInstance = bulkGuard;
            foreach (var h in Holds.Values) h.CanBulkRemoveInstance = bulkGuard;
            VehicleCargo.Bind(this);
            Cargo = new CargoState(Saves);
            Recovery.HeldElsewhere = id => DMI.Xenoarch.Inventory.VehicleCargo.OwnsInstance(this, id) || Cargo.ContainsInstance(id);
            Saves.Loaded += _ => Recovery.Ensure("load");
            Saves.Loaded += _ => TonysMoonWorld.Apply(this);
            Materials.Pool = Stock;
            Crafting = new DMI.Xenoarch.Crafting.CraftingService(items, Stock, config.craftRecipes)
            {
                HasFact = k => Discovery.Has(k),
                AboardShip = () => AboardShip,
                UpgradeLevel = UpgradeLevel,
                UpgradeMax = UpgradeMax,
                ApplyUpgrade = ApplyUpgrade,
            };
            Artifacts.HasReagents = n => Materials.ReagentUnits() >= n;
            Artifacts.PayReagents = n => Materials.PayReagents(n);
            Exploration.Gate = key => Discovery.Has(key);
            Exploration.SiteRevealed += (id, level) => Discovery.Publish(DMI.Xenoarch.Discovery.Facts.Site(id), level);

            // Phase 1D: credits + notoriety, and the deeds that earn notoriety (each one-off, keyed).
            Economy = new DMI.Xenoarch.Economy.EconomyService(config.economy, Saves) { Clock = () => PlaySeconds };
            var eco = config.economy ?? new DMI.Xenoarch.Economy.EconomySettings();
            Artifacts.Recovered += (a, d) =>
            {
                var r = eco.recoverByRarity; int i = (int)d.rarity;
                Economy.Award(r != null && r.Length > 0 ? r[Math.Min(i, r.Length - 1)] : 0, "recover:" + a.instanceId, "recovered " + d.DisplayNameOrId);
            };
            Artifacts.ResearchCompleted += (a, op, msg) =>
            {
                if (a == null) return;
                if (op == DMI.Xenoarch.Artifacts.ResearchOp.CivilizationIdentification) Economy.Award(eco.civilizationIdentified, "civ:" + a.instanceId, "civilization identified");
                else if (op == DMI.Xenoarch.Artifacts.ResearchOp.Translation) Economy.Award(eco.translationPass, null, "translation");
                else Economy.Award(eco.researchOp, "op:" + op + ":" + a.instanceId, op.ToString());
            };
            Exploration.SiteRevealed += (id, level) => { if (level >= 3) Economy.Award(eco.sitePinpointed, "site:" + id, "site pinpointed " + id); };
            Artifacts.Installed += (a, d) => Economy.Award(eco.techInstalled, "installed:" + a.instanceId, "installed " + d.DisplayNameOrId);
            Recovery.SalePrice = id =>
            {
                var tx = Economy.Wallet.transactions;
                for (int i = tx.Count - 1; i >= 0; i--) if (tx[i] != null && tx[i].kind == "sell" && tx[i].instanceId == id) return Math.Max(0, tx[i].credits);
                return 0;
            };
            Recovery.Charge = (price, defId) => Economy.CanAfford(price) && Economy.Spend(price, "buyback", "lab.recovery", defId, 1);
            Exploration.OrbitalTechBonus = () => Artifacts.TechBonus(DMI.Xenoarch.Artifacts.TechInstallTarget.OrbitalScanner);

            // t186u: procedural systems / planets (runtime only, deterministic from the galaxy seed) and the navigation
            // drive (the decoded Vael navigation core, fitted at the research lab) that opens jumps beyond Sol.
            DMI.Xenoarch.Galaxy.ProceduralGalaxy.Ensure(config.galaxy, RuntimeArtifactPool(items));
            Artifacts.InstallBlock = (a, d) =>
            {
                var spec = string.IsNullOrEmpty(d.fragmentOf) ? null : DMI.Xenoarch.Artifacts.ArtifactPuzzleService.Spec(d.fragmentOf);
                return spec != null && !Puzzles.IsSolved(d.fragmentOf) ? $"Assemble the {spec.title} first: this device is one of its pieces." : null;
            };
            Exploration.NavDriveTiers = () => Artifacts.TechBonus(DMI.Xenoarch.Artifacts.TechInstallTarget.NavigationDrive);
            Artifacts.Installed += (a, d) =>
            {
                if (d.installTarget == DMI.Xenoarch.Artifacts.TechInstallTarget.NavigationDrive)
                    Discovery.Publish(DMI.Xenoarch.Galaxy.ProceduralGalaxy.NavDriveFact);
            };
            Economy.Changed += ApplyRankUnlocks;   // also after a load (restore raises Changed)
            Valuables.Collected += id => Economy.Award(eco.cacheCollected, "cache:" + id, "cache " + id);

            Log = new CaptainsLogService(Saves) { Clock = () => PlaySeconds };
            Notifications = new NotificationService(Log);
            Objectives = new ObjectiveService(Discovery, this, Saves);
            Objectives.Advanced += (id, title) => Notifications.Post(NoticeKind.Objective, "objective:" + id, "Objective: " + title, id != null && id.StartsWith("done:") ? 5f : 0f);

            // Phase 2 M3: orbital resource survey (profiles derived from materials/strata data; records in survey.records).
            Survey = new DMI.Xenoarch.Materials.ResourceSurveyService(config, Exploration, items, Saves) { Clock = () => PlaySeconds };
            // Phase 2 M3: survey records go through the notification system (deduped Captain's Log entry; Sampled is log-only).
            Survey.Recorded += (bodyId, lvl) =>
            {
                var sb = Exploration.Galaxy != null ? Exploration.Galaxy.FindBody(bodyId) : null;
                string n = sb != null ? sb.displayName : bodyId;
                string what = lvl == DMI.Xenoarch.Materials.SurveyLevel.Mapped ? "resource regions mapped"
                    : lvl == DMI.Xenoarch.Materials.SurveyLevel.Surveyed ? "resource abundance recorded" : "surface sampled";
                if (bodyId == DMI.Xenoarch.Galaxy.ProtoB2130.BodyId && (Survey.Profile(bodyId)?.entries.Count ?? 0) == 0)
                    what = lvl == DMI.Xenoarch.Materials.SurveyLevel.Sampled ? "landing recorded" : "orbital scan recorded";
                Notifications.Post(NoticeKind.Discovery, "survey:" + bodyId + ":" + (int)lvl, $"Survey: {n}, {what}", lvl == DMI.Xenoarch.Materials.SurveyLevel.Sampled ? 0f : 5f);
            };

            // Phase 2 M4: upgrades (new ids in upgrades.levels), found resources (materials.discovered), crafting tree
            // progress (crafting.progress) and the generic requirement gates (Resources/Gates).
            Upgrades = new DMI.Xenoarch.Crafting.UpgradeStore(Saves);
            ResourceDiscovery = new DMI.Xenoarch.Materials.ResourceDiscoveryService(items, Stock, Survey, Saves) { Clock = () => PlaySeconds };
            CraftProgress = new DMI.Xenoarch.Crafting.CraftingProgress(Crafting, Saves);
            Gates = new RequirementGateService(this);
            Crafting.ResourceFound = id => ResourceDiscovery.IsFound(id);
            Crafting.Credits = () => Economy.Credits;
            Crafting.SpendCredits = (amount, recipeId) => Economy.CanAfford(amount) && Economy.Spend(amount, "craft", null, recipeId, 1);
            Crafting.RefundCredits = (amount, recipeId) => Economy.Earn(amount, "craft.refund", null, recipeId);
            Crafting.FactLabel = RequirementGateService.FactLabel;
            Exploration.FuelCostScale = interstellar => 1f - (interstellar
                ? UpgradeLevel(DMI.Xenoarch.Crafting.UpgradeCatalog.FtlEfficiency) * DMI.Xenoarch.Crafting.UpgradeCatalog.FtlFuelSavingPerLevel
                : UpgradeLevel(DMI.Xenoarch.Crafting.UpgradeCatalog.NavComputer) * DMI.Xenoarch.Crafting.UpgradeCatalog.NavFuelSavingPerLevel);
            Exploration.TravelBlock = to => BodyGates.TravelBlock(this, to, Exploration.IsInterstellar(to), false);
            if (Materials != null) Materials.RefineTimeScale = () => DMI.Xenoarch.Crafting.UpgradeEffects.RefineTimeScale(UpgradeLevel);
            Upgrades.Changed += DMI.Xenoarch.Crafting.UpgradeEffects.RaiseChanged;   // rover re-applies its modifiers
            Upgrades.Changed += ApplyCargoCapacities;   // pack / shuttle / rover cargo nodes grow their hold
            Saves.Loaded += _ => CargoMigration.OnLoaded(this);   // one-time shrink of old saves + overflow flush
            foreach (var h in Holds.Values) h.Changed += () => CargoMigration.Flush(this);   // waiting overflow moves into the ship as room appears
            Objectives.ExtraSides = PinnedObjectiveViews;
            CraftProgress.Changed += () => Objectives.Evaluate(false);
            ResourceDiscovery.Changed += () => Objectives.Evaluate(false);
            Economy.Changed += () => { if (CraftProgress.State.pinned.Count > 0) Objectives.Evaluate(false); };
            ResourceDiscovery.Found += (id, how) =>
            {
                string name = Items.TryGetItem(id, out var d) && d != null ? d.DisplayNameOrId : id;
                Notifications.Post(NoticeKind.Discovery, "resource:" + id, $"New resource {(how == DMI.Xenoarch.Materials.ResourceFoundHow.Surveyed ? "surveyed" : "collected")}: {name}", 0f);
                AnnounceRevealedRecipes(true);
            };
            CraftProgress.LevelUp += lvl => Notifications.Post(NoticeKind.System, "craftlevel:" + lvl, $"Crafting level {lvl} reached", 0f);
            Saves.Loaded += _ => AnnounceRevealedRecipes(false);
            AnnounceRevealedRecipes(false);
            TonysMoonWorld.Apply(this);
        }

        public DMI.Xenoarch.Crafting.UpgradeStore Upgrades { get; private set; }
        public DMI.Xenoarch.Materials.ResourceDiscoveryService ResourceDiscovery { get; private set; }
        public DMI.Xenoarch.Crafting.CraftingProgress CraftProgress { get; private set; }
        public RequirementGateService Gates { get; private set; }

        readonly System.Collections.Generic.HashSet<string> _revealedRecipes = new System.Collections.Generic.HashSet<string>();

        /// <summary>Recipes whose discovery requirement became met get a (log-only) "Recipe discovered" entry. Without
        /// <paramref name="announce"/> (load / new game) the current set is only recorded.</summary>
        void AnnounceRevealedRecipes(bool announce)
        {
            if (Crafting == null) return;
            if (!announce) _revealedRecipes.Clear();
            foreach (var r in Crafting.Recipes)
            {
                if (r == null || r.DiscoverNeeded == 0 || !Crafting.Revealed(r) || !_revealedRecipes.Add(r.Id)) continue;
                if (announce && !Saves.Applying) Notifications.Post(NoticeKind.Discovery, "recipe:" + r.Id, "Recipe discovered: " + r.Title, 0f);
            }
        }

        /// <summary>Phase 2 M4: pinned recipes as side objectives (one line per requirement, read live).</summary>
        System.Collections.Generic.IEnumerable<ObjectiveView> PinnedObjectiveViews()
        {
            if (CraftProgress == null || Crafting == null) yield break;
            foreach (var id in CraftProgress.State.pinned.ToArray())
            {
                var r = Crafting.Find(id);
                if (r == null) continue;
                var v = new ObjectiveView { id = "pin:" + id, title = (r.IsUpgrade ? "Upgrade: " : "Craft: ") + r.Title, subtitle = "Pinned crafting requirements", kind = ObjectiveKind.Side, open = true };
                bool all = true;
                foreach (var q in Crafting.Requirements(r))
                {
                    if (!q.met) all = false;
                    v.lines.Add(new ObjectiveLineView { id = $"pin:{id}:{q.kind}:{q.id}", label = q.text, complete = q.met, prompt = q.met ? null : q.text });
                }
                v.lines.Add(new ObjectiveLineView { id = $"pin:{id}:craft", label = r.IsUpgrade ? "Install it at the workshop" : "Craft it", complete = false,
                    prompt = all ? (r.station == DMI.Xenoarch.Crafting.CraftStation.Ship ? "Everything is ready: craft it at the ship's workshop." : "Everything is ready: craft it.") : null });
                yield return v;
            }
        }

        public DMI.Xenoarch.Materials.ResourceSurveyService Survey { get; private set; }

        public DMI.Xenoarch.Economy.EconomyService Economy { get; private set; }
        public ObjectiveService Objectives { get; private set; }
        public CaptainsLogService Log { get; private set; }
        public NotificationService Notifications { get; private set; }

        int _rankApplied = -1;
        /// <summary>Phase 1D: publishes notoriety.rank and every reached <see cref="DMI.Xenoarch.Economy.RankUnlock"/> (idempotent facts).</summary>
        void ApplyRankUnlocks()
        {
            int r = Economy.Rank;
            if (r == _rankApplied) return;
            _rankApplied = r;
            Discovery.Publish(DMI.Xenoarch.Discovery.Facts.NotorietyRank, r);
            var list = Economy.Settings.rankUnlocks;
            if (list == null) return;
            foreach (var u in list)
            {
                if (u == null || u.rank > r) continue;
                if (!string.IsNullOrEmpty(u.setFact)) Discovery.Publish(u.setFact);
                if (!string.IsNullOrEmpty(u.unlockSystemId)) Discovery.Publish(DMI.Xenoarch.Discovery.Facts.NavSystem(u.unlockSystemId));
            }
        }

        /// <summary>Crates that take artifacts, Artifacts crate first (recovery destination after the backpack).</summary>
        System.Collections.Generic.IEnumerable<InventoryModel> ArtifactCrates()
        {
            foreach (var role in new[] { DMI.Xenoarch.Ship.StorageRole.Artifacts, DMI.Xenoarch.Ship.StorageRole.General, DMI.Xenoarch.Ship.StorageRole.Equipment })
                if (Holds.TryGetValue(role, out var h) && DMI.Xenoarch.Ship.ShipHold.Accepts(role, ItemCategory.Artifact)) yield return h;
        }

        static System.Collections.Generic.IEnumerable<DMI.Xenoarch.Artifacts.ArtifactDefinition> AllArtifactDefinitions(IItemLookup items)
        {
            if (items is ItemRegistry reg && reg.Entries != null)
                foreach (var e in reg.Entries) if (e is DMI.Xenoarch.Artifacts.ArtifactDefinition a) yield return a;
        }

        System.Collections.Generic.IEnumerable<(InventoryModel, Func<ItemCategory, bool>)> HoldOrder()
        {
            foreach (var role in new[] { DMI.Xenoarch.Ship.StorageRole.General, DMI.Xenoarch.Ship.StorageRole.Equipment, DMI.Xenoarch.Ship.StorageRole.Artifacts })
            {
                var r = role;
                if (Holds.TryGetValue(r, out var h)) yield return (h, c => DMI.Xenoarch.Ship.ShipHold.Accepts(r, c));
            }
        }

        public const string UpgradeHold = "ship.hold", UpgradeHandheldScanner = "scanner.handheld", UpgradeOrbitalScanner = "scanner.orbital",
            UpgradeDepthProbe = DMI.Xenoarch.Excavation.DepthProbeDefinition.UpgradeId,
            UpgradeEmergencyShuttle = "shuttle.emergency", UpgradeEmergencyRover = "rover.emergency",
            UpgradeRoverFuelTank = "rover.fuel_tank", UpgradeRoverFuelEfficiency = "rover.fuel_efficiency";

        public int UpgradeLevel(string id) => id switch
        {
            UpgradeHold => Exploration.Ship.holdLevel,
            UpgradeHandheldScanner => Exploration.Ship.handheldScannerLevel,
            UpgradeOrbitalScanner => Exploration.Ship.orbitalRangeLevel,
            UpgradeDepthProbe => Exploration.Ship.depthProbeLevel,
            DMI.Xenoarch.Excavation.SonicTools.UpgradeExcavator => Exploration.Ship.sonicExcavatorLevel,
            DMI.Xenoarch.Excavation.SonicTools.UpgradeBrush => Exploration.Ship.sonicBrushLevel,
            DMI.Xenoarch.Excavation.SonicTools.UpgradeBurster => Exploration.Ship.sonicBursterLevel,
            UpgradeEmergencyShuttle => Exploration.Ship.emergencyShuttleLevel,
            UpgradeEmergencyRover => Exploration.Ship.emergencyRoverLevel,
            UpgradeRoverFuelTank => Exploration.Ship.roverFuelTankLevel,
            UpgradeRoverFuelEfficiency => Exploration.Ship.roverFuelEfficiencyLevel,
            _ => Upgrades != null ? Upgrades.Level(id) : 0,
        };

        public bool EmergencyShuttleUnlocked => UpgradeLevel(UpgradeEmergencyShuttle) > 0;
        public bool EmergencyRoverUnlocked => UpgradeLevel(UpgradeEmergencyRover) > 0;

        static int Top(System.Array a) => a != null ? Math.Max(0, a.Length - 1) : 0;

        public int UpgradeMax(string id) => id switch
        {
            UpgradeHold => Top(Config.starterShip?.holdSlotsByLevel),
            UpgradeHandheldScanner => Top(Config.surfaceScanner?.rangeByLevel),
            UpgradeOrbitalScanner => Top(Config.starterShip?.orbitalScanRadiusByLevel),
            UpgradeDepthProbe => DMI.Xenoarch.Excavation.DepthProbeDefinition.Load().MaxLevel,
            DMI.Xenoarch.Excavation.SonicTools.UpgradeExcavator or DMI.Xenoarch.Excavation.SonicTools.UpgradeBrush or DMI.Xenoarch.Excavation.SonicTools.UpgradeBurster => 3,
            UpgradeEmergencyShuttle => 1,
            UpgradeEmergencyRover => 1,
            UpgradeRoverFuelTank => DMI.Xenoarch.Vehicles.RoverPhysicsProfile.LoadOrDefault().FuelTankMaxLevel,
            UpgradeRoverFuelEfficiency => DMI.Xenoarch.Vehicles.RoverPhysicsProfile.LoadOrDefault().FuelEfficiencyMaxLevel,
            _ => Upgrades != null ? Upgrades.Max(id) : 0,
        };

        /// <summary>Raises an upgrade one level (crafting / future trading). False at max or unknown.</summary>
        public bool ApplyUpgrade(string id)
        {
            if (UpgradeLevel(id) >= UpgradeMax(id)) return false;
            var s = Exploration.Ship;
            switch (id)
            {
                case UpgradeHold:
                    s.holdLevel++;
                    foreach (var h in Holds.Values) h.SetCapacity(DMI.Xenoarch.Ship.ShipHold.SlotsFor(Config.starterShip, s.holdLevel));
                    return true;
                case UpgradeHandheldScanner: s.handheldScannerLevel++; return true;
                case UpgradeOrbitalScanner: s.orbitalRangeLevel++; return true;
                case UpgradeDepthProbe: s.depthProbeLevel++; return true;
                case DMI.Xenoarch.Excavation.SonicTools.UpgradeExcavator: s.sonicExcavatorLevel++; return true;
                case DMI.Xenoarch.Excavation.SonicTools.UpgradeBrush: s.sonicBrushLevel++; return true;
                case DMI.Xenoarch.Excavation.SonicTools.UpgradeBurster: s.sonicBursterLevel++; return true;
                case UpgradeEmergencyShuttle: s.emergencyShuttleLevel++; return true;
                case UpgradeEmergencyRover: s.emergencyRoverLevel++; return true;
                case UpgradeRoverFuelTank:
                    s.roverFuelTankLevel++;
                    DMI.Xenoarch.Vehicles.RoverDirector.Instance?.ClampFuelToCapacity();
                    return true;
                case UpgradeRoverFuelEfficiency: s.roverFuelEfficiencyLevel++; return true;
            }
            return Upgrades != null && Upgrades.Raise(id); // Phase 2 M4 ids (nav, FTL, modules, cargo nodes: ApplyCargoCapacities runs from Upgrades.Changed)
        }

        /// <summary>Grows the backpack, shuttle hold and rover hold to the size their upgrade level gives (never shrinks: the one-time shrink of old saves is
        /// <see cref="CargoMigration"/>, and New Test All may inflate the pack on purpose). New Game = level 0 = 10 / 10 / 5.</summary>
        public void ApplyCargoCapacities()
        {
            Grow(Inventory, CargoCapacity.Pack(UpgradeLevel(DMI.Xenoarch.Crafting.UpgradeCatalog.PackCapacity)));
            if (VehicleCargo == null) return;
            Grow(VehicleCargo.Shuttle, CargoCapacity.Shuttle(UpgradeLevel(DMI.Xenoarch.Crafting.UpgradeCatalog.ShuttleCargo)));
            Grow(VehicleCargo.Rover, CargoCapacity.Rover(UpgradeLevel(DMI.Xenoarch.Crafting.UpgradeCatalog.RoverCargo)));
        }

        static void Grow(InventoryModel m, int target) { if (m != null && m.Capacity < target) m.SetCapacity(target); }

        /// <summary>Resets every section and grants the starting kit. Does not load a scene.</summary>
        public void StartNewGame()
        {
            Saves.ResetAllToNewGame();
            PlaySeconds = 0f;
            foreach (var s in Config.startingItems)
            {
                if (s == null || s.item == null) continue;
                int left = Inventory.Add(s.item.Id, s.count);
                if (left > 0) CargoMigration.PlaceInShip(this, new ItemStack(s.item.Id, left));   // never lose a starting item if the 10-slot pack is short
            }
            Cargo?.StampCurrent();   // new saves are already in the current cargo format (no migration)
            Location = new PlayerLocationState { sceneName = Config.firstGameplayScene, spawnId = Config.firstSpawnId };
            ApplyDevLoadout();
            GrantStarterVehicles();
            CraftProgress?.BackFill();
            ResourceDiscovery?.Rescan(false);
            AnnounceRevealedRecipes(false);
        }

        /// <summary>t187u: every expedition owns one Grasshopper rover (item.vehicle.grasshopper). Granted once per save
        /// (fact grant.vehicle.grasshopper), into the backpack or, if full, a ship crate.</summary>
        public void GrantStarterVehicles()
        {
            const string id = "item.vehicle.grasshopper", fact = "grant.vehicle.grasshopper";
            if (Discovery == null || Discovery.Has(fact) || !Items.TryGetItem(id, out _)) return;
            bool ok = Inventory.Add(id, 1) == 0;
            if (!ok) foreach (var h in Holds.Values) if (h.Add(id, 1) == 0) { ok = true; break; }
            if (ok) { Discovery.Publish(fact); Debug.Log("[Xenoarch] Granted the Grasshopper rover (inventory: Deploy on a planet surface)."); }
        }

        /// <summary>DEV / TESTING: main-menu "New Test All" button. Unlocks travel, tech, recipes and upgrades and
        /// fills inventories from the item registry. Normal New Game is unchanged.</summary>
        public void ApplyTestAllLoadout() => TestAllLoadout.Apply(this);

        /// <summary>DEV / TESTING (XenoarchConfig.devTestingLoadout): makes sure every dig tool and the handheld scanner are
        /// in the inventory. Only adds missing ones; turning the flag off stops it (items already granted stay).</summary>
        public void ApplyDevLoadout()
        {
            if (Config == null || !Config.devTestingLoadout) return;
            var granted = new System.Text.StringBuilder();
            void Give(string id)
            {
                if (string.IsNullOrEmpty(id) || Inventory.Count(id) > 0) return;
                if (Inventory.Add(id, 1) == 0) granted.Append(granted.Length > 0 ? ", " : "").Append(id);
            }
            foreach (var t in DMI.Xenoarch.Excavation.DigTools.All) Give(t.itemId);
            Give(Config.surfaceScanner != null ? Config.surfaceScanner.itemId : "item.tool.handheld_scanner");
            Give(DMI.Xenoarch.Excavation.DepthProbeDefinition.Load().itemId);
            if (granted.Length > 0) Debug.Log($"[Xenoarch] DEV testing loadout (XenoarchConfig.devTestingLoadout): granted {granted}");
        }

        sealed class InventorySection : ISaveSection
        {
            readonly InventoryModel _model;
            readonly int _defaultCapacity;
            public string Key { get; }
            public int RestoreOrder { get; }
            public InventorySection(string key, int order, InventoryModel model, int defaultCapacity)
            { Key = key; RestoreOrder = order; _model = model; _defaultCapacity = defaultCapacity; }
            public string CaptureJson() => JsonUtility.ToJson(_model.Capture());
            public void RestoreJson(string json) => _model.Restore(JsonUtility.FromJson<InventorySaveData>(json));
            public void ResetToNewGame() { _model.Clear(); _model.SetCapacity(_defaultCapacity); }
        }
    }
}
