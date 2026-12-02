# XENOARCH: Unified Architecture and Implementation Roadmap

_Approved by Anthony and Rook, 2026-12-02. This is the single living plan for the seamless planetary architecture, the Foundation phases and the expanded gameplay phases. It supersedes nothing: the older docs below stay as the record of what was built; new work is tracked here._

Related docs: [Development Roadmap](XENOARCH_Development_Roadmap.md) (original Phase 1A-3E history), [System Architecture](XENOARCH_System_Architecture.md), [Excavation Design](XENOARCH_Excavation_Design.md), [Galaxy Architecture](XENOARCH_Galaxy_Architecture.md), [Discovery Chains](XENOARCH_Discovery_Chain_System.md), [System Reuse Audit](XENOARCH_System_Reuse_Audit.md), [Changelog](XENOARCH_Changelog.md).

_Status legend: Done (verified) · Implemented (compiles, not yet validated in play) · In progress · Planned · Deferred._

## 1. Goals and rules

Goal: a stable, scalable, seamless planetary exploration and archaeology framework (flight, approach, landing, walking, rovers, excavation, takeoff) with no lag, stutter, excess memory or uneven frame pacing, while keeping visual quality and gameplay. Tony's Moon is the prototype that proves the universal architecture; nothing is hardcoded to it.

Development rules (approved): do not modify `Assets/Plugins/CW`; no voxel excavation and no new Digger dependencies; preserve existing working systems and uncommitted user changes; avoid unnecessary packages and overengineering; deterministic procedural generation; stable identifiers; versioned persistence; data-driven reusable systems; stable frame pacing first; never trade collision reliability for performance; keep seamless transitions and avoid loading screens; no performance claims without measurements; delete legacy content only after its replacement is validated.

## 2. Approved architecture

| Area | Decision |
|---|---|
| Rendering | URP 17.4, **Forward+** (not Deferred), GPU Resident Drawer **on** (SGT landscape renderers excluded), SRP Batcher, SSAO, Decals, HDR, depth + opaque textures on; 4 cascades, 50 m shadow distance. |
| Prototype world | Tony's Moon is the universal planetary prototype. Every system takes body parameters (size, gravity, geology, atmosphere, materials, hazards, asset library) from data. |
| Excavation | **Zero voxel.** Tier A: local high-resolution patch with synchronized visual mesh and collider (authoritative until persisted). Tier B: compacted persistent deformation folded into planetary terrain through the Geo-Journal (`XA_GeoJournalFeature`, an `SgtLandscapeFeature` subclass outside `Assets/Plugins/CW`). Regional (not global) cutout invalidation; the 64-hole SGT cap limits simultaneously active openings only. Caves and chambers use separate mesh environments (`ChamberDirector`). Impact craters reuse the same deformation profiles. |
| Spatial addressing | Permanent address = body `StableId` + 64-bit cell key. The key is evaluated against cube-face addressing, lat/lon precision, polar distortion and body size before it is frozen; irregular bodies use body-local coordinates without a spherical terrain assumption. Used by excavation, deformation, sites, scanner hits, Codex landmarks, impacts and Temporal Echoes. |
| Upgrades | Generic `(upgradeId, level)` table replaces hard-coded tool-level fields in `ShipState`; one `v1 -> v2` save migration that preserves progression. |
| Progression | `DiscoveryService` facts are the single progression and unlock store (Codex, objectives, nav unlocks, blueprints). Reuse `ArtifactProgression.StoryCritical`, `ArtifactEligibility`, `ArtifactRecoveryService`, `CraftRecipe`, `ISaveSection`. Specialised runtime state stays in its own save section. |
| Excavation contract | Extend `IExcavationSurface` so tools and impact profiles submit deltas through one contract; gameplay never sees the backend. |
| Mapping | `SurfaceMapView` / `MinimapHud` gain spherical lat/lon projection with longitude wrap and polar handling (player, ship, rover, discoveries, markers, scans, landings, Codex overlays, landmarks, impacts). |
| Terrain collision | Existing `PlanetaryLocalCollider` (predictive lead, A/B patch slots, off-thread `Physics.BakeMesh`, cutout-masked indices) stays; cutout invalidation becomes regional. |
| Streaming | Incremental Addressables (only when Phase 3 starts), sever hard `Resources` references, collision-first Arrival Readiness and Surface Lock, GPU-instanced scatter. |

## 3. Foundation phases

| Phase | Scope | Status |
|---|---|---|
| **0 Benchmarking** | `enableFrameTimingStats` on; `XenoarchBenchmarkHarness` (Editor + Development Player), per-phase avg/p95/p99/spikes, CPU/render/GPU, GC, RAM/VRAM, collider + excavation counters, JSON + Markdown output; capture **baseline before any optimization**. | Harness **implemented**, compile result in section 8. **Baseline capture pending (manual Development Player run).** |
| **1 Performance** | Stream the 20 large music WAVs and drop audio preloading; remove unused `com.unity.visualscripting`; strip/optimize the 3rd-person flight ship clone (987 renderers, 59 lights); remove interior rendering/lighting outside the sealed ship (Pocket Interior visibility); evaluate GRD occlusion; investigate combining the 624-renderer cockpit prop. Preserve cockpit visibility, exterior lighting, ramps, ship look and interior function. Benchmark each change individually. | **Not started** (blocked on the Phase 0 baseline). |
| **2 Tony's Moon** | Non-voxel excavation vertical slice (Tier A + B), regional cutout invalidation, universal spatial addressing, extended `IExcavationSurface`, generic upgrade persistence + v1->v2 migration, geological layers, buried chambers, rover compatibility. | Planned (not before Phase 0-1 review). |
| **3 Streaming and expansion** | Resolve hard `Resources` refs, incremental Addressables (no duplicates), Arrival Readiness, collision-first predictive landing, Surface Lock, GPU-instanced scatter, spherical surface maps, validate on a second world, convert Earth's Moon, Mars, Ceres, Europa (in that order), then remaining suitable bodies. | Planned |

## 4. Expanded gameplay phases

| Phase | Scope |
|---|---|
| **G1-G2 Celestial Codex** | Placeholder artifact fragments A-D; shared cartography alignment solver with galactic, star-system and planetary adapters (`MapView3D` extended); historical map simulation independent of game time; one complete authored Sol expedition; technology blueprint rewards via `CraftRecipe`; existing progression and crafting integration. |
| **G3-G4 Advanced archaeology** | Gravitational manipulator; physical archaeological reconstruction; alien technology reverse engineering; **geological fingerprinting** (compare strata/core samples across bodies for shared origins and destroyed parents, via `DepthProbeTool` + `StrataProfile`); **orbital anomaly triangulation** (orbital scans + nav beacons, via `ScanTriangulation`); **automatic archaeological field journal** (built from `DiscoveryService` facts and scanned strata); procedural Codex expansion with reachability and non-circular tech-dependency validation. |
| **G5 Dynamic universe** | Scheduled comet flybys, meteor showers, solar activity, astronomical notifications, persistent impact craters, impact-exposed discoveries. |
| **G6-G7 Anomalous worlds and history** | Ancient impact worlds, mesh-based landable asteroids, fractured moons, localized Temporal Echo reconstructions. |
| **G8 Advanced expansion** | Landable moving/rotating comets, shattered worlds, planetary remnants, destroyed-world Codex expeditions, interconnected ancient machinery. |

Also retained: alien language/symbol deciphering, progressive galaxy discovery, on-demand procedural star systems. Do not build the storyline on legacy flat-terrain scenes.

## 5. Dependencies

- SGT Landscape: no partial rebuild (`MarkForRebuild` rebuilds the whole planet), 64 holes per landscape (`HOLES_CAPACITY`), renderers must stay excluded from GRD.
- Addressables 2.x must pass its duplicate-dependency check against `Resources/` (Phase 3). `Addressables`, `Splines`, `Profile Analyzer` are not installed.
- Dynamic resolution (deferred) needs `enableFrameTimingStats` (now on) and a graphics-API check.
- Burst collider jobs must finish before SGT `LateUpdate`; `Space_System` uses `LocalPhysicsMode.Physics3D`, so streamed colliders must live in the player's physics scene.
- Digger package removal is blocked until the 39 flat-terrain scenes are migrated or retired.
- Phase 2 hooks (cell key, upgrade table, excavation contract) must land before the Codex phases.

## 6. Acceptance criteria

**Performance (all phases):** never judge by average FPS alone. Compare average frame time, CPU and GPU frame time, p95/p99, spikes (>33.3 ms, >50 ms), RAM and VRAM, asset loading, GC allocation and collections, collider preparation, excavation mesh/collider updates. Same route, scene, resolution, quality and build type for every comparison; Development Player numbers only (Editor numbers are labelled and never mixed in).

**Phase 0:** repeatable Development Player baseline with GPU frame time reporting. **Phase 1:** interior renderers/lights verified off outside the sealed ship, no ramp-transition pops, no visual regression on 3P flight or cockpit prop, each change measured against the baseline. **Phase 2 (excavation):** zero groundless frames; < 1 cm visual/collider mismatch in tested areas; no excavation hitch > 50 ms in the agreed benchmark; >= 50 repeated strokes persist; persists across save/load and departure/revisit; reliable rover interaction; no visible terrain restoration during compaction; no loss of progression; v1->v2 migration round-trips. **Phase 3:** zero Addressables duplicates, unused music/ship skins absent from Memory Profiler snapshots, touchdown collider ready before contact on every route (including emergency dives), spherical map plots lat/lon markers correctly. **Gameplay:** one solver for all three map scales with no false-positive alignments; fragments cannot be lost, sold or soft-locked; scrubbing map history never changes world time or physics; manipulable props dormant until targeted and persistent; procedural Codex passes reachability validation; impacts bake without live-surface hitches; Temporal Echo inactive outside its volume; irregular asteroid landing/save/reload preserves position and collision. These are targets requiring verification, not assumed results.

## 7. Phase 0 benchmark harness (how to use)

`Assets/_Project/Scripts/Runtime/Core/XenoarchBenchmarkHarness.cs` (+ counters in `PlanetaryPerfTelemetry`). Present in the Editor and Development builds only. Idle cost is one key poll.

| Key | Action |
|---|---|
| **F6** | Start / stop recording (stop writes the files) |
| **F8** | Next phase (switches to manual phases) |
| **F11** | Toggle automatic phase detection |
| **F12** | Show/hide the on-screen indicator |

Phases: SpaceFlight, Approach, Landing, Walking, Rover, Excavation, Liftoff. Auto detection: `PlanetaryPerfTelemetry.Phase` (approach / descent / touchdown / landed / airlock-exit / on-foot / takeoff), occupied `RoverVehicle`, and a dig stroke in the last 3 s; a change must hold for 0.5 s. Same-phase visits are merged. F9/F10/F5/F7 are not used because the game binds them (quick load, rover HUD, quick save, shuttle debug).

Output: `Logs/Benchmarks/<label>_<yyyyMMdd_HHmmss>_editor.{json,md}` in the Editor; `<persistentDataPath>/Benchmarks/<label>_<timestamp>_player.{json,md}` in a player (Windows: `%USERPROFILE%\AppData\LocalLow\<company>\Xenoarch\Benchmarks`). The exact path is logged and shown on screen at stop. Command-line `-benchLabel <name>` renames the file prefix (default `baseline`); `-benchTag <text>` is stored in the report (use the git short hash of the build). Reports carry `isEditor`, `isDevelopmentBuild`, GPU/CPU/OS/RAM/VRAM, resolution, fullscreen mode, vSync, quality level, URP asset and renderer mode, GRD status, streaming mip budget, GC mode and git/build id.

Known harness limits: IMGUI indicator and a 2 s rover poll add tiny allocations while recording (F12 hides the indicator); GC KB/frame is the profiler counter, offset by one frame; GPU time is `N/A` when the platform does not report it (common in the Editor).

## 8. Implementation status

| Item | Status | Verification |
|---|---|---|
| Roadmap doc (this file) | Done | n/a |
| `enableFrameTimingStats: 1` | Implemented | Needs a Development Player build to confirm GPU time is reported |
| `XenoarchBenchmarkHarness` + telemetry sink + excavation stroke timing hook in `DigTool` | Implemented | Automated: Unity compile 2026-12-02 6:03 PM EST, 0 errors, no new warnings. Manual: record in Editor and Development Player (not yet run) |
| Baseline capture | **Pending (manual)** | Anthony runs the guide from the Phase 0 report |
| Phase 1 items | Not started | Blocked on baseline |

## 9. Benchmark results

Development Player, same machine, same route. **Baseline TBD** (pre-optimization; commit recorded when captured).

| Run | Commit / tag | Build | Avg ms | P95 | P99 | Spikes >33 / >50 | CPU main | GPU | GC KB/frame | RAM alloc peak MB | Tex MB peak | Notes |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Baseline (pre-Phase 1) | TBD | Dev Player | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | TBD | |

Earlier unscripted Editor snapshots (`[PlanetPerf]`, 4:41 PM EST, not comparable): approach main thread 19.4-19.6 ms, GPU 9.0-10.1 ms, `tex=10598MB`.

## 10. Known issues

- `Assets/_Project/Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab` has a large uncommitted user edit (about 9.8k changed lines at last check); Phase 1 ship work must be coordinated with it and must not overwrite it.
- `enableFrameTimingStats` was off, so no GPU time existed in player builds until this change.
- 20 music WAVs (865 MB) are `DecompressOnLoad` and hard-referenced by `Resources/Audio/BackgroundMusicCatalog.asset`.
- The 3rd-person flight ship clones all 987 renderers and 59 lights of `Mark_1_StandMode`.
- `TonysMoonDiggerHook.Attach` is never called; Tony's Moon dig sites fall back to a stepped trench mesh. Digger is still in 39 flat-terrain scenes.
- `Assets/Plugins/` appears as untracked in git; confirm what is intentionally versioned (not changed by this work).
- Latest Editor `[PlanetPerf]` showed `tex=10598MB`, likely from `Resources/Space/SpaceFlightSettings` pinning the ship texture graph.

## 11. Deferred features

Galaxy-wide Velocity-Cone Director; station/ruin HLOD baking; octahedral impostors; full planetary-history simulation (start with deterministic seeded rules); custom portal system; adaptive half of the Frame Governor (dynamic resolution, quality steps) until Development Player telemetry still shows variance after Phase 1-3; `Splines` package (no concrete need yet). Kept: Profile Analyzer and Memory Profiler (editor-only, cheap).

## 12. Technical decisions

1. 2026-12-02: Forward+ and GRD are already in place; performance work targets content and memory, not the renderer mode.
2. 2026-12-02: Benchmarks are Development Player first; Editor numbers are tagged `isEditor` and never used as the baseline.
3. 2026-12-02: Benchmark hotkeys are F6/F8/F11/F12 because F5/F7/F9/F10 are bound in-game.
4. 2026-12-02: The harness lives in the Runtime assembly (Input System access); `PlanetaryPerfTelemetry` (Planetary assembly) exposes a `Sink` delegate and `ReportExcavation`, so the Planetary assembly gained no new references.
5. 2026-12-02: Cell Passport and Excavation Transaction live inside the Phase 2 excavation contract, not as standalone frameworks.
6. 2026-12-02: Legacy flat scenes are kept until their seamless replacements are validated; conversion order Earth's Moon, Mars, Ceres, Europa.