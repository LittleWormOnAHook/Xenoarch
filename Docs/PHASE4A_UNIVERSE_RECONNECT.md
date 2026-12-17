# PHASE 4A - Reconnect the existing Xenoarch universe to Planet Forge

Written 2026-12-16, about 4:15 PM ET, by the Grok Bot executor for Anthony (Tony) Black. Founder approval for Phase 4 / Milestone 4A: Dec 16, 3:54 PM ET.
Permanent rules: **A:\Xenoarch_PF\AGENTS.md** (read it first). Also PHASE4_INTEGRATION_MAP.md (system 1) and PHASE3_HANDOFF.md.
Work copy: A:\Xenoarch_PF, branch experimental/pf-foundation, HEAD 5efc7b2a (Phase 3 checkpoint, local). Reference: A:\Xenoarch (read only), experimental/hybrid-voxel-excavation at 3328cdb5.
Nothing committed or pushed. stash@{0} untouched. Assets/Plugins/CW untouched. No scene, site registry or cache outside the isolated test caches was written.

Status of 4A: **Implemented. Compiled (0 errors, no new warnings). Runtime-tested (numeric, editor Play, RESULT PASS). NOT visually verified.** 4B has not been started.

---
## 1. Reference: the original universe (A:\Xenoarch, verified by reading files)
Paths under A:\Xenoarch\Assets\_Project. The PF worktree has the same files, unchanged (git status shows no edits in Scripts/Runtime/Galaxy, Data/Galaxy or Resources/Galaxy).

| What | Where | Notes |
|---|---|---|
| Galaxy root | Data/Galaxy/Galaxy_MilkyWay.asset (GalaxyDefinition, id galaxy.milky_way, seed 1337) | Referenced by Resources/XenoarchConfig.asset (field galaxy). 7 authored systems. |
| Star systems | Data/Galaxy/System_Sol.asset + Data/Galaxy/Systems/System_*.asset (alpha_centauri, barnards_star, epsilon_eridani, proxima_centauri, sirius, tau_ceti) | StarSystemDefinition: id sys.*, galacticPosition (ly), stellarClass, seed, bodies list. Only Sol has authored bodies. |
| Bodies | Data/Galaxy/Sol/Body_*.asset (25) | CelestialBodyDefinition: id body.<system>.<name>, kind (Star/Planet/DwarfPlanet/Moon/Belt/Station), parentId, orbitAU, orbitPeriodDays, rotationPeriodHours, radiusKm, gravityG, environment, sceneName, seed. |
| Environments | Data/Galaxy/Environments/Env_*.asset (14) | EnvironmentProfile: id env.*, gravity, atmosphere text, temperature, fog, skybox. This is the existing "planet type" for authored bodies. |
| Generation | Scripts/Runtime/Galaxy/ProceduralGalaxy.cs | Ensure(galaxy, artifactPool), called once by GameSession (Core/GameSession.cs:187). Adds 3 uncharted systems (from galaxy seed ^ 0x5EED), Proto B2130, Planet Studio worlds (StudioWorldManifest) and planets for the 6 authored non-Sol systems (StarFacts names, else seeded). Planet type enum ProceduralPlanetType {Rocky, Desert, Ice, Barren, Volcanic, GasGiant, Earthlike}; recipes via ProceduralGalaxy.Recipe(bodyId). |
| Seed scheme | GalaxyDefinition.GeneratedId (FNV of parent, galaxy seed, index); ProceduralGalaxy.Hash(id, galaxySeed); ProceduralGalaxy.Stream(stableId, stream, galaxySeed) | Body seed = Hash(bodyId, galaxySeed) for generated planets; authored bodies have a fixed seed field. WorldSeedState (per save) is separate and only used for Tony's Moon POIs. |
| Orbits | parentId + orbitAU/orbitPeriodDays/rotationPeriodHours on each body; Space/SpaceOrbitLayout.cs and SpaceSystemBuilder.cs draw them | Unchanged by 4A. |
| How a landing scene is chosen today | Galaxy/ShipTravel.cs: TakeShuttle/Disembark -> rt.Travel(body.sceneName, ...). Generated bodies get sceneName Surface_Procedural, or a baked Surface_* scene from Resources/Galaxy/BakedPlanetRegistry.asset (ProceduralGalaxy.ApplyBakedScene). GalaxyDefinition.FindBodyByScene maps back. | Sol bodies use <Name>_Excavation_01 Unity-terrain scenes. Tony's Moon uses Integrations/PlanetForge/TonysMoonPlanetForgeBinder.cs (a runtime PF close-up, retired by PHASE1 as REPLACE). |
| Phase 1 verdict | A:\Xenoarch\_AgentBackups\zeno3_pf_foundation_20261214\PHASE1.md rows "Galaxy + system data" (keep ids/seeds) and section 7 (preset per body, keyed by body id) | 4A follows this. |

Universe size at runtime (measured, run p4a_run4): **11 systems, 64 bodies, 9 with a parent body.** Includes Proto B2130 and one Planet Studio draft body (draft.body.68240890988a4f7fbf502eb62a505bb2 "Beta Sontarium").

---
## 2. Compare: Planet Forge presets and the mapping
PF ships no preset assets. A preset is one of its planet scenes (Assets/Plugins/CW/Planet Forge/Scenes, 37 scenes, 26 named planets). Characterised from the scene files (read only): ocean, clouds, biomes and the average colour of the gradient texture.

Presets that already have a project test scene (the only ones used, nothing invented):

| Preset | Project scene | Ocean | Clouds | Other evidence | Prior verification |
|---|---|---|---|---|---|
| Lunara | PFF3_Lunara_Dig (R 5,000 km) | no | no | grey Gradient57, airless | Phase 3 excavation, Anthony visually |
| Alythar | PFF3_Alythar_Dig (R 5,000 km) | yes | yes | Earth-like, tree/grass/boulder spawners | Phase 3 excavation, Anthony visually |
| Draxxor | PFF_Draxxor_Surface (Phase 2, R 5,000 km) | no | yes | dark red Gradient35 | Phase 2 visuals only |
| Bryndor | PFF_Bryndor_Surface (Phase 2, R 5,000 km) | no | yes | Snow biome + IceCaps mask, grey-blue | Phase 2 visuals only |

Other shipped presets (not used yet; candidates only): Zephyrus (orange, clouds, no ocean: possible Mars/desert), Ophyria (green, no ocean), Myrion/Rylith/Xenara/Feros (no ocean), and 15 ocean worlds (Caelith, Eryndor, Grythia, Halonix, ...).

Mapping rules (PfUniverseAdapter). Authored bodies map by their EnvironmentProfile; generated bodies by the original ProceduralPlanetType.

| Existing definition | PF preset | Status | Why |
|---|---|---|---|
| env.moon, env.mercury, env.asteroid; type Barren | Lunara | Mapped | airless grey rock, no ocean, no clouds |
| env.earth; type Earthlike | Alythar | Mapped | Earth-like with ocean |
| env.icy_moon, env.enceladus, env.titan; type Ice | Bryndor | **Provisional** | only project preset with snow and ice caps, but it has clouds (icy moons are airless) |
| env.mars, env.io, env.venus; types Rocky, Desert, Volcanic | Draxxor | **Provisional** | only project preset that is dry, reddish and without ocean |
| env.gas_giant; type GasGiant; kinds Star, Belt, Station | none | NoSurface | orbit only, as in the original; installed SGT has no stars, rings or belts |
| anything else | none | Unmapped | original flow unchanged (0 bodies today) |

Result over the whole universe (measured): Lunara 13 bodies (Mapped), Alythar 3 (Mapped), Draxxor 14 (Provisional), Bryndor 12 (Provisional), NoSurface 22 (11 stars, 9 gas giants, 1 belt, 1 station), Unmapped 0.

Sol bodies:

| Body | Kind | Parent | Radius km | g | Seed | Rule | Preset |
|---|---|---|---|---|---|---|---|
| Sun | Star | | 696,340 | 28 | 9235 | kind.Star | none |
| Mercury | Planet | | 2,440 | 0.38 | 19098 | env.mercury | Lunara |
| Venus | Planet | | 6,052 | 0.9 | 15236 | env.venus | Draxxor (prov.) |
| Earth | Planet | | 6,371 | 1 | 17 | env.earth | Alythar |
| Moon | Moon | Earth | 1,737 | 0.165 | 34618 | env.moon | Lunara |
| TradeHub Sol | Station | | 0 | 1 | 79050 | kind.Station | none |
| Mars | Planet | | 3,390 | 0.38 | 21262 | env.mars | Draxxor (prov.) |
| Asteroid Belt | Belt | | 0 | 0 | 96842 | kind.Belt | none |
| Ceres, Vesta, 16 Psyche | DwarfPlanet | | 473 / 262 / 113 | | 44120 / 55201 / 61833 | env.asteroid | Lunara |
| Ceti Beta Moon (tonys_moon) | Moon | (none) | 280 | 0.045 | 77001 | env.asteroid | Lunara |
| Jupiter, Saturn, Uranus, Neptune | Planet | | | | 95196 / 94756 / 80257 / 82040 | env.gas_giant | none |
| Io | Moon | Jupiter | 1,821 | 0.18 | 39969 | env.io | Draxxor (prov.) |
| Europa, Ganymede, Callisto | Moon | Jupiter | 1,561 / 2,634 / 2,410 | | 8361 / 71689 / 52284 | env.icy_moon | Bryndor (prov.) |
| Titan | Moon | Saturn | 2,575 | 0.138 | 92499 | env.titan | Bryndor (prov.) |
| Enceladus | Moon | Saturn | 252 | 0.011 | 42775 | env.enceladus | Bryndor (prov.) |
| Miranda | Moon | Uranus | 236 | 0.008 | 33771 | env.enceladus | Bryndor (prov.) |
| Triton | Moon | Neptune | 1,353 | 0.079 | 70412 | env.icy_moon | Bryndor (prov.) |
| Pluto | DwarfPlanet | | 1,188 | 0.063 | 89339 | env.icy_moon | Bryndor (prov.) |

All 64 bodies, generated ones included: A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\runs\p4a_bodies_p4a_run4.csv (ids, seeds, orbits, rule, status, preset).

Gaps (flagged, not solved in 4A):
1. **One preset is shared by many bodies.** Moon, Mercury, Ceres, etc. all get the same Lunara terrain. Identity is kept (own id, seed, site registry), but terrain does not vary per body yet. Per-body variation (gradient, heightmaps, seeds into PF) is Generator Studio work (Phase 5), which was explicitly not started.
2. **Radius.** Every preset scene is 5,000 km. Bodies keep their real radiusKm in the descriptor, but the PF planet is not resized. PHASE1 decision 2 (radius range) is still open.
3. **No icy airless preset and no thick-haze preset.** Bryndor (has clouds) is used for icy moons and Titan. Venus uses Draxxor.
4. **Gas giants, stars, belts, rings** have no PF representation (installed SGT subset). They stay orbit-only.
5. **Draxxor and Bryndor test scenes are uncommitted Phase 2 files** (PFF_Draxxor_Surface, PFF_Bryndor_Surface are untracked, not in 5efc7b2a).
6. **The original travel flow is not wired yet.** ShipTravel still loads body.sceneName. In PF scenes the XenoarchBootGate suppresses the runtime, so ship travel can't run there yet. The adapter's BeginVisit is the hook that 4B/4C (spacecraft, landing) will call.

---
## 3. Adapt: what was implemented
Smallest layer: a read-only lookup over the existing universe plus one visit call. No new galaxy, system, travel or site manager. Everything is in the PF foundation assembly (A:\Xenoarch_PF\Assets\_Project\Experimental\PFFoundation\Universe\, new folder).

- **PfPlanetPresets.cs** (P4A-01): the four presets above, with demo scene, project scene, ocean, clouds and snow flags, and evidence text.
- **PfUniverseAdapter.cs** (P4A-01):
  - LoadGalaxy(): uses the session's galaxy if the game runtime is up, else XenoarchConfig.galaxy. Then calls the original ProceduralGalaxy.Ensure with the same artifact pool as GameSession (GameSession.RuntimeArtifactPool). It's a no-op if the session already ran it.
  - Resolve(body) / Resolve(id) / All(): returns a PfBodyDescriptor. Id, name, system, parent, kind, seed, radius, gravity, orbit and rotation are straight copies. RuleKey, Status (Mapped / Provisional / NoSurface / Unmapped), Preset and Reason come from the tables in section 2.
  - BeginVisit(bodyId): remembers the body as Active and loads its preset scene. In the editor this uses EditorSceneManager.LoadSceneAsyncInPlayMode; in a player the scene must be in the build list. EndVisit() clears it.
  - SiteBodyFor(sceneName): returns "PF:<bodyId>" only while a visit to that scene is active.
- **PffSiteManager.cs, one line** (P4A-02): Body = PfUniverseAdapter.SiteBodyFor(scene) ?? (the old "PF:" + scene name). A visit through the adapter gets one designated-site registry per Xenoarch body: sites_PF_body.sol.moon.json, site ids body.sol.moon-S001... A PFF3 scene opened directly keeps PF:Lunara_Dig / PF:Alythar_Dig, so Anthony's existing registries, DA saves and anthony_* caches are untouched and never regenerated.
- **PfUniverseTest.cs** (P4A-03): the numeric check. It runs only with -pff-p4a.
- Boot gate: **unchanged**. No original runtime file was edited.

Backups and patches (root A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\):
- P4A-01: backups\P4A-01_universe_adapter\NEW_FILES.txt (new files, no prior version), changes\P4A-01_universe_adapter.patch. Revert: delete PfPlanetPresets.cs, PfUniverseAdapter.cs and their .meta. P4A-02 depends on it, so revert P4A-02 first.
- P4A-02: backups\P4A-02_site_body_link\PffSiteManager.cs (original), changes\P4A-02_site_body_link.patch. Revert: copy the backup back.
- P4A-03: backups\P4A-03_universe_test\NEW_FILES.txt, changes\P4A-03_universe_test.patch. Revert: delete PfUniverseTest.cs and its .meta.
- To remove all of 4A: revert P4A-02, then delete the Universe folder and Universe.meta.

---
## 4. Test (numeric, editor Play, isolated cache)
Compile: trigger method with lock. DMI.Xenoarch.Experimental.PFFoundation(.Editor).dll OK, 0 error CS, no warnings in the new or edited files. The older warnings in PffBootstrap, PffHoleLab, PffSetup and PffSiteTest are unchanged.

Run (final): Temp/pff3_play.trigger with
Assets/_Project/Experimental/PFFoundation/Scenes/PFF3_Lunara_Dig.unity
-pff-p4a -pff-sites -pff-quit -pff-run p4a_run4 -pff-out A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\runs -pff-cache A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\cache_run4
Report: runs\p4a_p4a_run4_20261216_161355.txt. **RESULT PASS, 0 errors/exceptions logged.** Play ended by itself; playing=False afterwards.

| Check | Result |
|---|---|
| Control: a directly opened PFF3 scene keeps its Phase 3 key | PASS (PF:Lunara_Dig) |
| Determinism: 2 resolves of all 64 bodies are identical | PASS |
| Identity: ids, seeds, radii, orbits, rotation copied unchanged | PASS (0 mismatches) |
| Orbits: every parent resolves in the same system | PASS (9 children) |
| Moon (moon of Earth) -> Lunara | PASS: PFF3_Lunara_Dig, R 5,000 km, no ocean, PF:body.sol.moon, 24 sites |
| Mars (planet) -> Draxxor (prov.) | PASS: PFF_Draxxor_Surface, no ocean, PF:body.sol.mars, 24 sites |
| Earth (planet) -> Alythar | PASS: PFF3_Alythar_Dig, ocean, PF:body.sol.earth, 24 sites |
| Mercury -> Lunara (same preset as the Moon) | PASS: own registry, site list differs from the Moon's |
| Callisto (moon of Jupiter) -> Bryndor (prov.) | PASS: PFF_Bryndor_Surface, no ocean, PF:body.sol.callisto, 24 sites |
| Moon revisit in the same session | PASS: registry LOADED, same 24 ids and seeds |
| Each visit: no errors or exceptions | PASS (0) |
| Same seed, same sites across sessions | PASS: cache_run1 vs cache_run2 registries byte-identical apart from the "created" timestamp, for all 6 registries |

Scene load plus ready per visit: 0.3-1.4 s.

Observations (not fixed, not in 4A scope):
- **ProceduralGalaxy.Ensure took about 28-31 s in the editor** (runs 1-4). It's the original generator, called the same way GameSession calls it at boot. Whether the original game pays the same cost at boot hasn't been measured. Flagged, no optimisation done.
- Phase 3 PffSiteCache uses JsonUtility: after a registry reload, site directions can differ in the last bit (max 1.1e-16, about 0.6 nanometres at 5,000 km). Ids and seeds are exact. The revisit check allows 1e-12 for this.
- Runs 1-3 failed only on the revisit check while that check was being fixed: list order in run 1, then exact bit equality in runs 2-3. Not a product defect.

---
## 5. Open decisions for Anthony
1. **Icy bodies** (Europa, Ganymede, Callisto, Triton, Pluto, Enceladus, Miranda, Titan, generated Ice planets): keep Bryndor (snow and ice caps, but clouds), or use Lunara (airless, grey)? Currently Bryndor, Provisional.
2. **Mars, Io, Venus and generated Rocky/Desert/Volcanic planets**: keep Draxxor (dark red), or bring in Zephyrus (orange, no ocean; would need a new project scene)? Currently Draxxor, Provisional.
3. **Ceti Beta Moon (Tony's Moon)**: the original had its own runtime PF moon (TonysMoonPlanetForgeBinder, Moon_Albedo_8k). Now mapped to Lunara. OK?
4. **Planet radius**: all bodies currently use 5,000 km preset scenes (PHASE1 decision 2 still open).
5. **Commit the Phase 2 Draxxor/Bryndor scenes**, which the adapter now uses but which aren't in git, at the next approved checkpoint?
6. Should the ProceduralGalaxy.Ensure editor cost (about 28 s) be investigated? It's out of scope unless you ask.

---
## 6. Anthony's personal test (editor, about 5 minutes)
1. Make sure no scene is dirty (the play trigger refuses otherwise) and Unity is not in Play.
2. Create the file A:\Xenoarch_PF\Temp\pff3_play.trigger with exactly two lines:
   Assets/_Project/Experimental/PFFoundation/Scenes/PFF3_Lunara_Dig.unity
   -pff-p4a -pff-sites -pff-p4a-dwell 40 -pff-run anthony_4a -pff-out A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\runs -pff-cache A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\cache_anthony_4a
   (No -pff-quit, so Play stays on the last body. Your normal caches aren't used.)
3. Unity enters Play on Lunara, then about 30 s later (the galaxy generation pause) visits, 40 s each: Moon (Lunara), Mars (Draxxor), Earth (Alythar with ocean), Mercury (Lunara again), Callisto (Bryndor, snowy), and the Moon again.
4. Watch the Console for "[PF universe] visit body.sol.xxx ..." and "[P4A] visit ..." lines. Each says the body, preset, scene, site key and site count. On the Lunara and Alythar visits you can press F5 to jump to the nearest designated site for that body.
5. Judge whether each body's look is acceptable for its type, especially Mars on Draxxor and Callisto on Bryndor (decisions 1 and 2).
6. Stop Play yourself. The report is in runs\p4a_anthony_4a_<time>.txt and should end with "RESULT PASS".

---
## 7. Not done / next
- Not done in 4A, deliberately: wiring ShipTravel/ExplorationService to BeginVisit, lifting the boot gate, the ship, FTL, landing, player, save-slot linking (4B onward). Also per-body terrain variation (Generator Studio, Phase 5) and radius changes.
- Next milestone (needs Anthony's approval after his test): 4B per PHASE4_INTEGRATION_MAP.md. Its order is proposed only (2 spacecraft, 3 landing); Anthony decides.

## Planetary scale (P4A-04..P4A-07, 2026-12-16)

Adapter visits are now scaled to per-body dimensions from Universe/Resources/PfBodyScaleTable.json (DIAMETER km; Earth 1,000 km D = 500 km R). PfBodyScaleRuntime applies radius, macro terrain layers, sky, clouds, ocean and camera start to the loaded preset scene instance before its first build. Gameplay gravity is data plus a hook, off until validated. Scaled visits use site key PF:<bodyId>@R<radius m>v<terrainVersion> and regional site generation (PfSiteRegions). Direct-open PF scenes are unchanged at 5,000 km R. New args: -pff-p4a-body <id> (in-place visit on a directly opened preset scene, for tests and play-tests), -pff-p4a-noscale, -pff-p4a-diam <km D> (asteroid tests only), -pff-p4a-gravity, -pff-p4a-nosweep. Validation, risks and play-test recipes: Docs/PHASE4A_SCALE_VALIDATION_REPORT.md.
