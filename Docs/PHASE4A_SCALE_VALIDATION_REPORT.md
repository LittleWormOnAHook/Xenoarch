# Phase 4A - Planetary Scale Validation Report

Date: 2026-12-16 (America/New_York, EST). Repo A:\Xenoarch_PF, branch experimental/pf-foundation, HEAD 5efc7b2a. Nothing committed or pushed.
Authority: Founder decision "APPROVED WITH CONDITIONS" (Phase 4A planetary scale). Scope: per-body dimensions, terrain scaling, gravity data + hook, regional sites, validation. Not done (not authorized): Phase 4B travel, Range Orbit, any flight speed/acceleration/boost/altitude-cap/FTL change, mothership/shuttle, galaxy generator changes, plugin edits.

Status labels used below: Implemented / Compiled / Runtime-tested (numeric, editor Play) / Visually verified. **Nothing in this report is visually verified.** All runtime numbers come from short -pff-quit editor runs with isolated caches.

## 1. Checkpoints and patches

Backups: A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\backups\P4A-0x_*  |  Patches: ...\changes\P4A-0x_*.patch  |  Run reports: ...\runs\  |  Caches: ...\scale\cache_*

| Patch | Change | Files | Revert |
|---|---|---|---|
| P4A-04 | Per-body scale data + runtime applier | NEW Universe/Resources/PfBodyScaleTable.json (42 bodies), NEW Universe/PfBodyScale.cs (PfBodyScaleEntry/Table, PfBodyScale, PfBodyScales, PfBodyScaleRuntime) | delete both files + .meta (and Resources folder .meta) |
| P4A-05 | Adapter: resolve scale on visit, scaled site key, sceneLoaded hook, in-place visit (-pff-p4a-body) | Universe/PfUniverseAdapter.cs | restore backups\P4A-05_adapter_scale\PfUniverseAdapter.cs |
| P4A-06 | Regional designated sites for scaled visits only | NEW Universe/PfSiteRegions.cs; PffSiteManager.cs (one line at top of Generate) | delete file; restore backups\P4A-06_site_regions\PffSiteManager.cs |
| P4A-07 | Validation extensions | Universe/PfUniverseTest.cs | restore backups\P4A-07_scale_test\PfUniverseTest.cs |

P4A-06 was revised once during validation (cluster radius / spacing, see 3.4 and R1); the patch file holds the final version.

Compile: two compiles via Temp/agent_compile.lock + Temp/xenoarch_compile.trigger (17:54, 18:07): PFFoundation.dll and PFFoundation.Editor.dll OK, 0 errors, 0 warnings in the changed files (pre-existing warnings in PffSiteTest.cs / Editor/PffSetup.cs unchanged). Lock removed both times. No Play was stopped; every run started only with playing=False and ended with playing=False.

## 2. How it works

- **Data** (project-owned): PfBodyScaleTable.json. diameterKm is a DIAMETER; runtime radius = diameterKm x 500 m. Rule columns are the approved ones: Sol = 1000 x D_real/12742 rounded to 10 km, floor 120 km D; Tony's Moon 200; Proto 1000; Beta Sontarium draft 270 (linear); generated = linear clamped 400-1400 km D. gravityG = clamp(source g, 0.15, 1.0) (Proto 1.0). landShare (Earth 0.29, Alythar preset 0.5, others 1.0) and regions = round(4 pi R^2 x land / 150,000 km^2 x importance) clamped 1-12. gravityValidated = false for every body. Bodies missing from the table use the same rule in code (PfBodyScales.For).
- **When applied**: only for a body visited through PfUniverseAdapter.BeginVisit (or the in-place test/play-test arg -pff-p4a-body). The adapter's sceneLoaded hook calls PfBodyScaleRuntime.Apply after Awake/OnEnable and before the landscape's first LateUpdate build, so the first build already uses the new radius. Only public properties of the loaded scene instance are set; no scene is saved. Direct-open scenes have no active visit and are never touched.
- **What is scaled** (f = R_target / scene radius): SgtSphereLandscape.Radius; Global biome layers: wavelength x k, height x sqrt(k), with k = 1 for <= 5 km, f for >= 500 km, log-blend between, and clamped to the circumference (SGT silently DROPS a Global layer wider than the circumference - GetTilingLayer gives GlobalTile 0 - so clamping is required, not optional); SgtCloud inner/outer = R1 + altitude x sqrt(f) (clouds stay above the scaled relief); SgtSky inner x f, height x f (at least 2 x cloud top) + MarkLutDirty; SgtOcean radius = R1 (+offset x sqrt(f)); camera start: kept AGL if below 0.5 R, else scaled; SgtGravitySphere radius/height x f.
- **Gravity hook (default unchanged)**: default keeps today's behaviour: SgtGravitySphere mass x f^2 (same surface acceleration as the authored scene) and PffWalker.gravity stays 9.81. Gameplay gravity (gravityG x 9.81 for the walker, sphere mass from gravityG) is applied only when gravityValidated is true for the body or with the test arg -pff-p4a-gravity. Ship flight/landing code is not touched.
- **Site keys**: scaled visits use body key "PF:<bodyId>@R<radius m>v<terrainVersion>" (e.g. PF:body.sol.moon@R135000v1). Registry file sites_PF_body.sol.moon@R135000v1.json and site folder PF_body.sol.moon@R135000v1\ are new names, so the old R5000000 records (PffSiteCache marks key mismatches Stale and never saves them) can never block or be overwritten. Site ids keep the 4A form "<bodyId>-S001". Changing a radius or the terrain scaling rule (bump terrainVersion) gives a new key, i.e. a fresh registry for that body; old files stay on disk untouched.
- **Regional sites** (scaled visits only, PfSiteRegions): deterministic from the body id; region centres on land with a minimum angular separation; 4-8 land sites per region inside clamp(8% R, 18 km, 40 km) with spacing >= PffSiteManager.prepareKm + 1 km (9 km). Direct-open scenes keep the Phase 3 generator. Deferred: biome weighting, beacons, scanners, missions. Ocean planets are not enlarged (Earth 1,000 km D, land share 0.29).
- **The 21 4A backup-cache site lists** (cache_run1-4) are now outdated test data (unscaled keys). They were not deleted or changed (documented reason to keep: they are the evidence for the P4A-01..03 runs).

## 3. Results (10 items + regression)

Main suite: run scale_run4 (18:24, fresh copy of the live cache, final code): **114 PASS, 0 FAIL, 0 errors/exceptions**. Cross-session: scale_run5 (18:26, same cache): PASS. Earlier runs scale_run1-3 (pre-spacing-fix) also PASS.

| # | Item | Result | Status |
|---|---|---|---|
| 1 | Earth / Proto 1,000 km D | Earth R = 500,000 m, Proto R = 500,000 m (PFF3_Alythar_Dig, ocean 500,000 m, clouds 500,632-501,897 m, sky 500,000 + 10,000 m) | Implemented, Compiled, Runtime-tested |
| 2 | Tony's Moon 200 km D via adapter | R = 100,000 m (PFF3_Lunara_Dig instance; original Tony's Moon test scene not opened or modified) | Runtime-tested |
| 3 | Moon 270 km D | R = 135,000 m | Runtime-tested |
| 4 | Mars 530 km D | R = 265,000 m (PFF_Draxxor_Surface, clouds 266,151-267,072 m) | Runtime-tested |
| 5 | One generated planet per preset | Lunara: Alpha Centauri b 960 km D (R 480,000). Alythar: Proto B2130 1,000 km D. Bryndor: Epsilon Eridani c 850 km D (R 425,000). Draxxor: Tau Ceti b 1,120 km D (R 560,000) | Runtime-tested |
| 6 | Terrain proxies | No Global layer exceeds the circumference on any body (table 3.1). Layers >= 500 km keep their authored proportion of the planet (max wavelength/C = 0.2546 Lunara, 0.1592 Alythar, 0.1273 Bryndor, 0.0608 Draxxor: same as at 5,000 km R) | Runtime-tested (numbers only) |
| 7 | Dig test hole on resized bodies | Moon (270 km D) and Earth (1,000 km D): site S001 registered, voxel patch active, 20/20 strokes, physics spheres bad=0, artifact recovered, save written, leave + return replays edits and the voxel value at the dug point matches (0.250). **Risk R1: collision coverage during approach is worse than on 5,000 km bodies (3.4)** | Runtime-tested; R1 open |
| 8 | Site stability and saves | Same-session revisit: ids/seeds identical, max direction delta 1.1e-16 (1.5e-11 m). Cross-session (run5): all 8 registries LOADED, Moon hash 2086be54 equal to run4's loaded revisit. Same registry from independent runs (run4 vs dig runs: Earth and Moon site lists identical). Direct-open: start scene key PF:Lunara_Dig\|R5000000 LOADED (24 sites, hash 668a7c93, identical to the live registry); 44 pre-existing cache files in the copied caches unchanged (SHA-256); live LocalLow PFF3Cache unchanged (44 files, hash + size + mtime identical before/after) | Runtime-tested |
| 9 | Deterministic mapping | 11 systems, 64 bodies; two resolves identical; ids, seeds, radii (source data), orbits, rotation: 0 mismatches; parents: 0 broken | Runtime-tested |
| 10 | Performance + floating origin | Scene load 0.3-1.4 s, manager ready 0.4-1.9 s. 12 km sweep at 2 km AGL, 2 km/s: 94-141 fps (run4), worst frames 39-908 ms (one-off hitches on Mars and Epsilon Eridani at sweep start). Floating origin: 11-12 origin shifts per sweep (~1 km each), planet-local camera error max 0.039 m. Editor memory allocated 1.88-2.12 GB, reserved 2.92-3.00 GB, managed 1.08-1.13 GB across 9 visits, no upward trend | Runtime-tested (editor numbers, not a player build) |
| R | Regression: direct-open PFF3_Lunara_Dig | 5,000,000 m radius, no scale runtime, Phase 3 key and 24 sites loaded unchanged. Direct-open sitetests today (no adapter): Lunara and Alythar clean (3.4) | Runtime-tested |

### 3.1 Per-body terrain numbers (scale_run1, same terrain code as final)

| Body | R (m) | Max wavelength/C | Summed layer heights (m) | Sampled relief min..max (m), sd | Above datum |
|---|---|---|---|---|---|
| Earth / Proto (Alythar) | 500,000 | 0.1592 | 2,870 | -1,558..752, 449 | 48.3% |
| Tony's Moon (Lunara) | 100,000 | 0.2546 | 1,283 | -600..622, 320 | 50.2% |
| Moon (Lunara) | 135,000 | 0.2546 | 1,487 | -713..723, 372 | 49.8% |
| Mars (Draxxor) | 265,000 | 0.0608 | 603 | 6..597, 162 | 100% |
| Alpha Centauri b (Lunara) | 480,000 | 0.2546 | 2,779 | -1,324..1,353, 701 | 49.8% |
| Epsilon Eridani c (Bryndor) | 425,000 | 0.1273 | 3,832 | -835..1,177, 369 | 84.1% |
| Tau Ceti b (Draxxor) | 560,000 | 0.0608 | 869 | 5..858, 235 | 100% |

Example (Moon, f = 0.027): 8,000 km/8,000 m layer -> 216 km/1,315 m; 800 km/800 m -> 21.6 km/131 m; 50 km/80 m -> 8.2 km/32 m; 2 km and 80 m layers unchanged (dig-scale detail preserved).

### 3.2 Regions and sites (scale_run4, final code)

Earth 9 regions [5,8,5,5,6,6,6,8,5] = 54 sites, cluster 40 km. Proto 12 regions = 78. Tony's Moon 1 region = 4 (cluster 18 km). Moon 2 regions [5,8] = 13 (cluster 18 km). Mars 7 regions = 43 (21.2 km). Alpha Centauri b 12 = 74. Epsilon Eridani c 12 = 75. Tau Ceti b 12 = 73. All sites above the datum, ids "<bodyId>-Snnn", region counts equal the table, every region 4-8 sites (test PASS).

### 3.3 Gravity

All bodies: data g recorded (Earth 1.0, Moon 0.165, Mars 0.38, Tony's Moon 0.15, ...), gameplay applied = false (not validated), walker 9.81 m/s2 unchanged, SgtGravitySphere surface acceleration unchanged at the authored scene value (1.625 g on these scenes, i.e. 5.972e24 kg at 5,000 km; only SgtGravityRigidbody bodies use it). Test PASS: "gravity hook default keeps the existing walker gravity".

### 3.4 Dig tests (PffSiteTest, in-place -pff-p4a-body, isolated caches)

| Run | Body / scene | prepare->active | Descent 150 km: centre ray none / outside-ring gap frames | Return 30 km: none / gap | Dig / physics / save / replay |
|---|---|---|---|---|---|
| base_lunara (no adapter) | Lunara 5,000 km R | 649 ms | 3 / 3 (742 frames) | 4 / 4 | OK |
| base_alythar (no adapter) | Alythar 5,000 km R | 714 ms | 2 / 2 (530) | 1 / 1 | OK |
| earth_noscale (in-place, -pff-p4a-noscale) | Alythar 5,000 km R, key PF:body.sol.earth | 998 ms | 3 / 4 (539) | 0 / 16 | OK |
| dig_moon2 (final) | Moon 270 km D | 1,509 ms | 1 / 36 (664) | 2 / 53 | 20/20 strokes, bad=0, saved, replay matches |
| dig_earth2 (final) | Earth 1,000 km D | 1,212 ms | 1 / 11 (504) | **252 / 30 (363)** | 20/20 strokes, saved, replay matches, rings 16/16 |
| dig_moon (pre-fix spacing) | Moon | 3,911 ms (5 patches at once) | 0 / 74 (329) | 0 / 78 | OK |

"centre ray none" = frames below 2 km in which a ray at the site centre found no collider. "outside-ring gap" = frames where rays at 1.4 x hole radius were not supported within 0.5 m. At rest (after activation) every scaled run had full support (rings 16/16).

## 4. Asteroid tests (isolated; DIAMETER override -pff-p4a-diam on body.sol.psyche, PFF3_Lunara_Dig, isolated caches; main table untouched, 120 km D floor kept)

| D (R) | Sites | prepare->active | Descent: none / lid / gap | Return: none / gap | Dig, physics, save, replay | Frames while digging |
|---|---|---|---|---|---|---|
| 50 km (25 km R) | 7 (1 region) | 1,155 ms | 0 / 0 / 10 | 1 / 22 | OK, rings 16/16 | 117 fps avg, worst 46 ms |
| 25 km (12.5 km R) | 5 | 2,101 ms | 0 / 56 / 56 | 2 / 75 | OK, active rings 16/16 (0.9r native hits 2/16) | 78 fps, worst 60 ms |
| 10 km (5 km R) | 1 (9 km spacing leaves room for one) | 1,989 ms | 0 / 46 / 46 | 2 / 57 | OK, rings 16/16 | 81 fps, worst 49 ms |

Findings: excavation, registry, save and replay work down to 10 km D; the site never lost collision at the centre (lid covered until the voxel patch was live). Site relief is larger (25-60 m in a 42 m patch), activation is slower (about 2 s) and gaps outside the hole ring during approach are higher than on 5,000 km bodies. Site density rules (9 km spacing, 18 km cluster) do not fit bodies below about 40 km D; terrain at f = 0.001 keeps 250 m macro relief on a 5 km radius (5% of R). Recommendation: keep the 120 km D floor; sub-100 km bodies need their own site rules and a look at approach collision before approval. Not visually checked.

## 5. Risks and open items

- **R1 (regression, open, NOT fixed - reported per instructions):** on scaled bodies the collision coverage during approach to a designated site is worse than on 5,000 km bodies: outside-ring gap frames 11-78 per descent vs 1-4, and on scaled Earth the return descent had 252 of 363 frames with no collider on the centre ray (in-place unscaled control: 0). Coverage at rest is complete, and the dig, save and replay all pass. Likely contributors: steeper local terrain after macro compression (site relief 27-60 m vs 4-6 m) and slower voxel activation (1.2-1.5 s vs 0.65-0.7 s). The Earth return case is not explained yet. Next steps (need approval, they touch Phase 3 site/collision code or the terrain rule): per-frame lid/collider trace on scaled Alythar; compare with a gentler height rule (x k^0.75) on the 50-500 km layers; or approach-time collision support for scaled bodies.
- R2: the Earth and Proto terrains are identical (same Alythar preset scene, the existing 4A limitation). Variety per body is later content work.
- R3: datum on airless presets: about 50% of Lunara terrain lies below the radius datum and is excluded from sites by the existing land check (Phase 3 behaviour, unchanged).
- R4: Sphere gravity stays at the authored 1.625 g equivalent and the walker at 9.81 until gravity is validated per body. Ship flight does not use SgtGravitySphere.
- R5: in-place mode (-pff-p4a-body) loads the galaxy on the first frame (about 28 s editor freeze). It is a test and play-test path only.
- R6: occasional 0.9 s hitches at the first sweep frames on Mars and Epsilon Eridani (LOD build after a teleport). Not seen during the dig runs.
- R7: the 21 4A test-cache site lists are now outdated, but kept. Live caches (LocalLow PFF3Cache: 3 registries, 41 DA_*.xps) are byte-identical before and after. anthony_* caches were not touched.

Open decisions for Anthony:
- (a) approve R1 investigation (touches site/collision code or the terrain height rule)
- (b) flip gravityValidated per body after a play-test
- (c) keep 9 km site spacing / 18-40 km clusters or prefer tighter clusters (tighter clusters prepare several voxel patches at once; first run: 5 patches at once and 4 s activation)
- (d) small bodies stay at the 120 km D floor

## 6. Anthony's play-test (Temp/pff3_play.trigger; exact contents; only when no scene is dirty and Play is off; Stop Play yourself when done)

Moon at 270 km D, walk and dig (Phase 3 controls; about 28 s freeze while the galaxy loads):

    Assets/_Project/Experimental/PFFoundation/Scenes/PFF3_Lunara_Dig.unity
    -pff-p4a-body body.sol.moon -pff-cache A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\scale\cache_play

Earth at 1,000 km D (ocean planet):

    Assets/_Project/Experimental/PFFoundation/Scenes/PFF3_Alythar_Dig.unity
    -pff-p4a-body body.sol.earth -pff-cache A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\scale\cache_play

Tony's Moon at 200 km D: the first recipe with body.sol.tonys_moon. Mars at 530 km D: PFF_Draxxor_Surface.unity with "-pff-p4a-body body.sol.mars -pff-sites -pff-cache ...". Universe tour through the adapter (20 s per body, no camera sweep):

    Assets/_Project/Experimental/PFFoundation/Scenes/PFF3_Lunara_Dig.unity
    -pff-p4a -pff-sites -pff-p4a-nosweep -pff-p4a-dwell 20 -pff-run play_tour -pff-out A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\runs -pff-cache A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\scale\cache_play -pff-p4a-bodies body.sol.earth,body.sol.moon,body.sol.mars,body.sol.tonys_moon

Add -pff-p4a-gravity to try the data gravity on the walker (test only). The -pff-cache argument keeps scaled registries out of LocalLow.

## 7. Git status

Before (baseline git_before.txt): 52 lines. After implementation: 54 lines; the only differences are the two earlier untracked docs (PHASE4A_PLANETARY_SCALE_REPORT.md, PHASE4A_SCALE_AND_RANGE_ORBIT_PROPOSAL.md), plus this report and the RECONNECT update. New code sits in the already-untracked Universe/ folder, and PffSiteManager.cs was already listed as modified. Files written since 17:45: only the 10 listed in section 1 (plus their .meta). No changes under Assets/Plugins (CW/SGT), the galaxy generator, PffFlight/flight speeds, scenes or Builds. HEAD 5efc7b2a, no commit, push, stash or branch change; stash@{0} untouched.
