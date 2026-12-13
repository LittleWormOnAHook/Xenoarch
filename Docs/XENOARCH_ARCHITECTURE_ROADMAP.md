# XENOARCH: Unified Architecture and Implementation Roadmap

_Approved by Anthony and Rook, 2026-12-02. This is the single living plan for the seamless planetary architecture, the Foundation phases and the expanded gameplay phases. It supersedes nothing: the older docs below stay as the record of what was built; new work is tracked here._

Related docs: [Development Roadmap](XENOARCH_Development_Roadmap.md) (original Phase 1A-3E history), [System Architecture](XENOARCH_System_Architecture.md), [Excavation Design](XENOARCH_Excavation_Design.md), [Galaxy Architecture](XENOARCH_Galaxy_Architecture.md), [Discovery Chains](XENOARCH_Discovery_Chain_System.md), [System Reuse Audit](XENOARCH_System_Reuse_Audit.md), [Changelog](XENOARCH_Changelog.md).

Planet and moon creator integration and delivery plan: [Planet_Moon_Generator_Plan.md](Planet_Moon_Generator_Plan.md). Seamless spherical worlds are the primary target; flat procedural terrain remains a legacy test fallback.

_2026-12-08 update (t1294u): Anthony approved an **experimental** hybrid voxel excavation direction (Option B, section 15) for localized planetary digging only. The zero-voxel rule below is superseded for that scope only; the non-voxel Tier A/B plan and the current working implementation stay as the fallback._

_Status legend: Done (verified) · Implemented (compiles, not yet validated in play) · In progress · Planned · Deferred._

## 1. Goals and rules

Goal: a stable, scalable, seamless planetary exploration and archaeology framework (flight, approach, landing, walking, rovers, excavation, takeoff) with no lag, stutter, excess memory or uneven frame pacing, while keeping visual quality and gameplay. Tony's Moon is the prototype that proves the universal architecture; nothing is hardcoded to it.

Development rules (approved): do not modify `Assets/Plugins/CW`; no voxel excavation and no new Digger dependencies (**superseded 2026-12-08, t1294u, for localized planetary excavation only**: an experimental project-owned voxel patch host may reuse Digger Pro's Burst jobs without modifying Digger source; planets are never converted to voxels; see section 15); preserve existing working systems and uncommitted user changes; avoid unnecessary packages and overengineering; deterministic procedural generation; stable identifiers; versioned persistence; data-driven reusable systems; stable frame pacing first; never trade collision reliability for performance; keep seamless transitions and avoid loading screens; no performance claims without measurements; delete legacy content only after its replacement is validated.

## 2. Approved architecture

| Area | Decision |
|---|---|
| Rendering | URP 17.4, **Forward+** (not Deferred), GPU Resident Drawer **on** (SGT landscape renderers excluded), SRP Batcher, SSAO, Decals, HDR, depth + opaque textures on; 4 cascades, 50 m shadow distance. |
| Prototype world | Tony's Moon is the universal planetary prototype. Every system takes body parameters (size, gravity, geology, atmosphere, materials, hazards, asset library) from data. |
| Excavation | **Experimental (2026-12-08, t1294u):** localized hybrid voxel patches (Option B, section 15) on top of Planet Forge/SGT, Phase 0 only. **Fallback / current plan:** zero voxel (t836u/t839u: the project is moving off voxel terrain entirely; the deformable spherical terrain is part of the Foundation base work right after the performance fixes, and it is this two-tier design, not the ASH snow/ash approach). Tier A: local high-resolution patch with synchronized visual mesh and collider (authoritative until persisted). Tier B: compacted persistent deformation folded into planetary terrain through the Geo-Journal (`XA_GeoJournalFeature`, an `SgtLandscapeFeature` subclass outside `Assets/Plugins/CW`). Regional (not global) cutout invalidation; the 64-hole SGT cap limits simultaneously active openings only. Caves and chambers use separate mesh environments (`ChamberDirector`). Impact craters reuse the same deformation profiles. |
| Spatial addressing | Permanent address = body `StableId` + 64-bit cell key. The key is evaluated against cube-face addressing, lat/lon precision, polar distortion and body size before it is frozen; irregular bodies use body-local coordinates without a spherical terrain assumption. Used by excavation, deformation, sites, scanner hits, Codex landmarks, impacts and Temporal Echoes. |
| Upgrades | Generic `(upgradeId, level)` table replaces hard-coded tool-level fields in `ShipState`; one `v1 -> v2` save migration that preserves progression. |
| Progression | `DiscoveryService` facts are the single progression and unlock store (Codex, objectives, nav unlocks, blueprints). Reuse `ArtifactProgression.StoryCritical`, `ArtifactEligibility`, `ArtifactRecoveryService`, `CraftRecipe`, `ISaveSection`. Specialised runtime state stays in its own save section. |
| Excavation contract | Extend `IExcavationSurface` so tools and impact profiles submit deltas through one contract; gameplay never sees the backend. |
| Terrain texturing | Detailed terrain texturing and excavation material blending are **deferred** until the new deformable terrain architecture is established. Existing texture streaming and visual quality are preserved as they are (no texture-streaming or terrain-texture changes in Phase 1 stages). |
| Mapping | `SurfaceMapView` / `MinimapHud` gain spherical lat/lon projection with longitude wrap and polar handling (player, ship, rover, discoveries, markers, scans, landings, Codex overlays, landmarks, impacts). |
| Terrain collision | Existing `PlanetaryLocalCollider` (predictive lead, A/B patch slots, off-thread `Physics.BakeMesh`, cutout-masked indices) stays; cutout invalidation becomes regional. |
| Streaming | Incremental Addressables (only when Phase 3 starts), sever hard `Resources` references, collision-first Arrival Readiness and Surface Lock, GPU-instanced scatter. |

## 3. Foundation phases

| Phase | Scope | Status |
|---|---|---|
| **0 Benchmarking** | `enableFrameTimingStats` on; `XenoarchBenchmarkHarness` (Editor + Development Player), per-phase avg/p95/p99/spikes, CPU/render/GPU, GC, RAM/VRAM, collider + excavation counters, JSON + Markdown output; capture **baseline before any optimization**. | **Done** (`0a8ff8b`, approved t835u). Editor baseline captured; Development Player baseline still pending. |
| **1 Performance** | Stream the 20 large music WAVs and drop audio preloading; remove unused `com.unity.visualscripting`; strip/optimize the 3rd-person flight ship clone (987 renderers, 59 lights); remove interior rendering/lighting outside the sealed ship (Pocket Interior visibility); evaluate GRD occlusion; investigate combining the 624-renderer cockpit prop. Preserve cockpit visibility, exterior lighting, ramps, ship look and interior function. Benchmark each change individually. | **In progress**: Stage 1A audit and Stage 1B implemented (see sections 8 and 13); music streaming added via a committed Editor import script (vendor files unchanged); Stage 1B re-benchmarked (`de78aa56`, section 9); Stage 1C implemented (`5fccfdf`, section 14.1) and benchmarked (`6dc8bd11`, section 9); walking hiccup root cause fixed and seamless-surface helmet/rover/shuttle wired (14.2, not yet re-benchmarked). **Checkpoint: Foundation Phase 1 complete except the Approach spike watch item (section 10); Phase 2 not started.** |
| **2 Tony's Moon** | Non-voxel excavation vertical slice (Tier A + B), regional cutout invalidation, universal spatial addressing, extended `IExcavationSurface`, generic upgrade persistence + v1->v2 migration, geological layers, buried chambers, rover compatibility. | Planned (not before Phase 0-1 review). |
| **2X Hybrid voxel excavation (experimental)** | Project-owned voxel patch host reusing Digger Pro's voxel generation, modification and marching-cubes Burst jobs; 0.25 m voxels (configurable), 32 x 32 x 16 m patch; planetary prototype later near the ship's landing point. See section 15. | **Phase 0 approved only** (t1294u); planetary integration waits for Phase 0 review. |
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
| Phase 0: `enableFrameTimingStats: 1`, `XenoarchBenchmarkHarness`, telemetry sink, dig-stroke timing (`0a8ff8b`) | **Done (approved t835u)** | Compiled; Editor baseline captured 2026-12-02 6:35 PM EST (GPU timing and GC recorder both reported) |
| Development Player baseline | Pending (manual) | Required before any Player-build comparison |
| **Stage 1A** audit (GC, collider builds, texture residency, terrain LOD) | **Done (static code audit)** | Findings in section 13; GC sources still need one targeted Profiler capture to confirm (section 13.1) |
| **Stage 1B** remove `com.unity.visualscripting` | Implemented | 0 references (text and 864 runtime script GUIDs searched across Assets/ProjectSettings); no package depends on it; manifest + lock updated; Unity compile 0 errors |
| **Stage 1B** strip 3P flight-ship copy (`SpaceSystemBuilder.EnsureShipModel` -> `StripCabin`) | Implemented | Compiles. Removes `_Interior` + `_Props` from the runtime copy only (Mark_1: 970 renderers, 40 lights); keeps hull (17 renderers, 19 exterior lights) and `_Reactors` thruster FX. Bounds measured before stripping. Manual: check 3P look, cockpit windows, landing/docking |
| **Stage 1B** Pocket Interior v1 (`Ship/ShipPocketInterior.cs`) | Implemented | Compiles. Culls `_Interior` + `_Props` renderers (`forceRenderingOff`) and lights while on foot via the airlock teleport, or off the landed ship's deck with the camera > 40 m away (back at < 34 m). Manual: walk away / back, rover, re-board via ramp, no pop |
| **Stage 1B** music streaming | **Implemented** | `Editor/Audio/BackgroundMusicStreamingPostprocessor.cs` (t839s3680): `OnPreprocessAudio` + menu `Tools/Xenoarch/Audio/Apply Music Streaming` + one idempotent domain-reload check. Sets Streaming + Vorbis 0.7, `preloadAudioData = false`, `loadInBackground = true` on every catalog clip (20 vendor WAVs + `MainMenu_Intro.mp3`). Vendor WAVs stay byte-identical and gitignored; only Unity import metadata changes. `BackgroundMusicDirector` uses `AudioSource.Play()` / `clip.length` only (no `GetData()`), so streaming is compatible. Manual: first Editor launch after this change reimports unmatched clips (can take a few minutes). |
| **Stage 1B** cockpit prop combine | Investigated, not combined | Section 13.6 |
| **Stage 1B** GRD GPU occlusion | Evaluated, left off | Section 13.6 |
| **Stage 1C fix** held scanner `AssertionException` (`HandheldScannerScreen`) | Implemented (`a1ccb86`) | Root cause: the panel's UIDocument was parented under the player root, which already carries the `InteractionPromptHud` UIDocument with different PanelSettings (Unity's nested-UIDocument rule asserts). Panel is now a root-level HideAndDontSave object owned by `Teardown`. |
| **Stage 1C fix** "no patch under the feet" / jitter past the ship | Implemented (`a1ccb86`) | Zero-gap guard: `PlanetaryLocalCollider` regenerates when the anchor's actual offset exceeds 75 % of the patch half-size or on an urgent `RequestCoverage`; `TonysMoonLandedFrame` re-asserts the player anchor every frame and backstops a gap > 0.3 s with a synchronous `EnsureGroundNow` (max 1/s, logged with `DescribeCoverage`). Why the stream stopped generating in the 1B session (`gen=-` from t~35 s on foot) is not proven; the new diagnostics log stream state. |
| **Stage 1C** terrain / collider / approach / landing / HUD GC | Implemented (`5fccfdf`), compiled, **not benchmarked** | Section 14.1 |

## 9. Benchmark results

Same machine, same route; compare Editor with Editor and Player with Player only. Original reports stay untouched in `Logs/Benchmarks/`.

**Editor baseline** - `Logs/Benchmarks/baseline_20261202_183531_editor.md` / `.json`, commit `0a8ff8b8`, 294.9 s, RTX 5070 (D3D12) / i7-11700K / 32 GB, 1920x1080 windowed @ 165 Hz, vSync 1, quality PC, URP Forward+, GRD instanced, streaming mips on (1024 MB), incremental GC. Rover and Excavation phases were not exercised in this run.

| Phase | Avg ms (FPS) | P95 | P99 | Max | >33 / >50 ms | CPU main avg/p95/p99 | Render thread avg/p95 | GPU avg/p95/p99 | GC KB/frame | Collections | Collider gens (avg/max ms) |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Overall | 24.95 (40.1) | 36.80 | 101.85 | 742.10 | 787 / 412 | 17.48/26.07/68.20 | 8.99/16.37 | 7.57/11.83/35.81 | 337.94 (max 18,664.6) | 27 | - |
| SpaceFlight | 22.34 (44.7) | 28.03 | 53.83 | 564.43 | 48 / 31 | 16.64/21.45/47.81 | 5.63/7.14 | 5.32/6.51/8.05 | 57.51 | 1 | - |
| Approach | 35.95 (27.8) | 84.14 | 237.29 | 742.10 | 564 / 283 | 25.44/52.77/153.47 | 11.98/32.52 | 8.84/27.05/66.21 | 347.41 (max 18,664.6) | 6 | 428 (3.85 / 87.94; bake 2.20 / 10.00) |
| Landing | 21.80 (45.9) | 27.95 | 60.10 | 692.50 | 84 / 51 | 14.96/19.66/50.21 | 9.63/12.66 | 8.32/10.99/26.50 | 430.65 | 8 | 6 |
| Walking | 20.68 (48.3) | 26.18 | 51.85 | 229.16 | 87 / 44 | 13.79/18.31/44.65 | 8.74/12.27 | 7.90/11.48/15.81 | 482.76 (1.81 GB in 77.5 s) | 12 | 17 |
| Liftoff | 24.68 (40.5) | 27.63 | 57.14 | 174.84 | 4 / 3 | 17.95/20.18/50.42 | 9.00/10.70 | 5.98/8.98/11.71 | 55.86 | 0 | - |

Memory (overall): RAM allocated 12,026-12,067 MB (reserved peak 12,604 MB, managed peak 1,060 MB); textures 4,555-4,559 MB loaded, 7,051 MB desired, 0 loading / 0 pending.

**Targets (t835u; goals, not permission to cut gameplay or visuals):**

| Metric | Editor baseline | Target |
|---|---|---|
| Overall FPS | 40.1 | 60+ |
| Approach FPS | 27.8 | 60+ |
| Approach P95 | 84.14 ms | < 25 ms |
| Approach P99 | 237.29 ms | < 33.3 ms |
| Max approach frame | 742.10 ms | No major stalls |
| Walking GC | 483 KB/frame | Toward zero |

Also tracked every run: collider rebuild count, CPU main/render, GPU, GC, RAM, VRAM, texture residency.

**Stage 1B Editor re-run (measured)** - `Logs/Benchmarks/baseline_20261202_215631_editor.md` / `.json`, commit `de78aa56`, 153.6 s (shorter route than the baseline: no Liftoff or Rover phase), same machine and settings.

| Phase | Avg ms (FPS) | P95 | P99 | Max | >33 / >50 ms | CPU main avg/p95/p99 | Render thread avg/p95 | GPU avg/p95/p99 | GC KB/frame | Collections (g0) | Collider gens (avg/max ms) |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Overall | 17.28 (57.7) | 25.77 | 59.27 | 3,435.72 | 282 / 131 | 13.96/19.53/47.61 | 6.81/13.52 | 7.84/9.31/24.92 | 78.00 (max 352,773.1) | 4 | 73 (3.63 / 10.22) |
| SpaceFlight | 12.51 (78.9) | 19.05 | 25.42 | 3,435.72 | 19 / 11 | 15.59/13.64/20.36 | 3.96/5.82 | 9.87/4.94/5.85 | 163.19 (max 352,773.1) | 3 | - |
| Approach | 28.50 (35.1) | 62.99 | 174.62 | 241.61 | 172 / 96 | 21.13/52.18/98.35 | 10.01/31.35 | 8.32/25.80/51.78 | 58.62 | 0 | 63 (3.67 / 10.22) |
| Landing | 19.60 (51.0) | 30.93 | 56.42 | 291.71 | 53 / 19 | 13.48/21.26/46.84 | 9.86/22.71 | 8.73/19.23/35.91 | 44.64 | 0 | 3 (3.68 / 3.73) |
| Walking | 16.42 (60.9) | 19.05 | 32.86 | 179.81 | 38 / 5 | 10.80/12.87/25.80 | 6.84/8.90 | 6.06/7.74/8.73 | 35.91 | 1 | 7 (3.29 / 3.50) |

Memory: allocated 11,034-11,309 MB (reserved peak 11,856 MB, managed peak 1,067 MB); textures 4,556-4,605 MB loaded, 7,050 MB desired, 0 loading / 0 pending.

Stage 1B vs. baseline (Editor, measured; routes differ in length, so treat as indicative): overall 40.1 -> 57.7 FPS; Approach 27.8 -> 35.1 FPS, P95 84.14 -> 62.99 ms, P99 237.29 -> 174.62 ms, max 742.10 -> 241.61 ms; Walking 48.3 -> 60.9 FPS, GC 482.76 -> 35.91 KB/frame; RAM peak 12,067 -> 11,309 MB. **New regression:** one 3,435.7 ms frame with ~353 MB GC at t = 32.9 s (end of SpaceFlight, right before Approach); worst Landing frame 291.7 ms at t = 71.4 s (touchdown). Approach targets (P95 < 25 ms, P99 < 33.3 ms) are still not met.

| Run | Commit | Build | Notes |
|---|---|---|---|
| Baseline | `0a8ff8b8` | Editor | above |
| Stage 1B | `de78aa56` | Editor | `Logs/Benchmarks/baseline_20261202_215631_editor.md` / `.json`, below |
| Stage 1C | `6dc8bd11` (includes `5fccfdf`) | Editor | `Logs/Benchmarks/baseline_20261202_224218_editor.md` / `.json`, below |
| Dev Player baseline | TBD | Dev Player | TBD |

**Stage 1C Editor re-run (measured)** - `Logs/Benchmarks/baseline_20261202_224218_editor.md` / `.json`, commit `6dc8bd11`, 156.9 s, same machine and settings. **Route differs:** F6 was pressed only after landing on the moon, so SpaceFlight is 0.6 s and the Approach phase is the *re-approach after liftoff* (walk around, liftoff, re-approach, landing), not the first approach from space.

| Phase | Avg ms (FPS) | P95 | P99 | Max | >33 / >50 ms | CPU main avg/p95/p99 | Render thread avg/p95 | GPU avg/p95/p99 | GC KB/frame avg (max) | Collections (g0) | Collider gens (avg/max ms; blocking) |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Overall | 19.67 (50.8) | 25.48 | 52.71 | 797.96 | 198 / 101 | 13.42/18.48/44.41 | 7.82/18.20 | 7.71/19.33/22.66 | 40.86 (1,730.5) | 3 | 76 (0.12 / 0.17; 0.00) |
| SpaceFlight | 15.49 (57.6) | 17.28 | 18.31 | 18.31 | 0 / 0 | 10.23/12.76/13.06 | 5.82/7.55 | 5.02/6.62/6.69 | 20.74 (61.4) | 0 | - |
| Approach | 25.68 (38.9) | 33.86 | 76.69 | 797.96 | 85 / 51 | 18.27/21.96/60.08 | 7.54/21.89 | 6.22/12.38/29.53 | 54.82 (1,730.5) | 0 | 48 (0.12 / 0.17; 0.00) |
| Landing | 19.09 (52.4) | 23.75 | 53.00 | 178.09 | 67 / 30 | 13.10/17.34/45.69 | 10.14/19.91 | 11.07/20.44/31.60 | 38.17 (1,716.6) | 2 | 4 (0.13 / 0.14; 0.00) |
| Walking | 17.57 (56.9) | 21.12 | 31.95 | 61.02 | 40 / 18 | 11.62/14.21/24.81 | 6.82/11.21 | 6.76/18.25/20.57 | 36.41 (1,671.2) | 1 | 24 (0.11 / 0.16; 0.00) |
| Liftoff | 19.41 (51.6) | 24.12 | 47.68 | 53.12 | 6 / 2 | 13.96/19.32/45.44 | 7.65/8.89 | 6.34/7.02/29.51 | 47.03 (1,631.8) | 0 | - |

Memory: allocated 11,675-11,795 MB (reserved peak 12,580 MB, managed peak 1,156 MB); textures 4,866 MB loaded, 7,372 MB desired, 0 loading / 0 pending. Bake (off-thread `Physics.BakeMesh`) avg 1.99 ms / max 2.65 ms.

Stage 1C vs. Stage 1B (Editor, measured; routes differ, so indicative only): collider generation main-thread cost 3.63 / 10.22 ms -> 0.12 / 0.17 ms with 0.00 ms blocking (frame split works); Approach P95 62.99 -> 33.86 ms, P99 174.62 -> 76.69 ms, FPS 35.1 -> 38.9; Landing max 291.71 -> 178.09 ms, P95 30.93 -> 23.75 ms; Walking P99 32.86 -> 31.95 ms, max 179.81 -> 61.02 ms; GC 78.00 -> 40.86 KB/frame avg, worst GC frame ~353 MB -> 1.73 MB (the 1B handoff spike did not recur, but this run had no first approach from space, so the space-to-approach handoff is **not** re-measured). Walking FPS 60.9 -> 56.9 and RAM peak 11,309 -> 11,795 MB are within route/scene differences and not attributed. **Still open:** Approach worst frames 798.0 ms (t = 129.6 s), 572.0 ms (t = 132.4 s), 313.1 / 240.8 / 203.5 ms (t = 111.6-112.6 s) and 194.3 ms (t = 149.1 s); the Approach P95/P99 targets (25 / 33.3 ms) are still not met.

## 10. Known issues

- `Assets/_Project/Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab` has a large uncommitted user edit (about 9.8k changed lines at last check); Phase 1 ship work must be coordinated with it and must not overwrite it.
- `enableFrameTimingStats` was off, so no GPU time existed in player builds until this change.
- Catalog music (20 vendor WAVs, ~865 MB, plus `MainMenu_Intro.mp3`) is imported as Streaming + Vorbis 0.7 via `BackgroundMusicStreamingPostprocessor` (vendor files unchanged; first reimport happens automatically after the script compiles).
- The 3rd-person flight ship clones all 987 renderers and 59 lights of `Mark_1_StandMode`.
- `TonysMoonDiggerHook.Attach` is never called; Tony's Moon dig sites fall back to a stepped trench mesh. Digger is still in 39 flat-terrain scenes.
- `Assets/Plugins/` appears as untracked in git; confirm what is intentionally versioned (not changed by this work).
- Approach/landing stalls: synchronous close-up build (742 ms max) and full-landscape rebuild from the landing pad (692 ms max); see 13.1-13.2. Stage 1B run: 3,435.7 ms / ~353 MB GC spike at the space-to-approach handoff, 216.3 ms pad-flatten hitch, 291.7 ms touchdown frame. Stage 1C targets the first two (14.1); the touchdown frame is not yet explained.
- Catalog music streaming is applied by an Editor postprocessor; the vendor pack itself stays gitignored (13.5).
- **Watch item (Stage 1C run):** Approach spikes of 798 ms and 572 ms at t = 129.6 / 132.4 s during the re-approach after liftoff (collider gens were 0.17 ms max with no blocking at that time, so the collider is not the cause; candidates are SGT LOD / close-up re-creation and the re-approach path re-running approach setup). Needs a profiler capture (no Deep Profiling) of that window; the first approach from space also needs a fresh run.
- **Watch item:** the rover applies gravity from `EnvironmentDirector.Current` (the ship environment, ~1 g) on seamless landings, so it drives as usual instead of in moon gravity (0.045 g would make it barely drivable). Design decision pending.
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
7. 2026-12-02 (t836u-t839u): Zero voxels. The deformable spherical terrain (Tier A local deformable mesh + collider + pooled `SgtLandscapeCave` cutout + regional invalidation + atomic A/B swap; Tier B `XA_GeoJournalFeature` deltas folded in hidden windows) is Foundation base work right after the performance fixes. It is not the ASH snow/ash approach. t835u's "preserve voxel excavation compatibility" is superseded: Phase 1 work must stay compatible with this non-voxel system, and existing Digger content stays until its replacement is validated.
8. 2026-12-02: Detailed terrain texturing and excavation material blending are deferred until the new terrain architecture exists; texture streaming and visual quality stay as they are in Phase 1.
9. 2026-12-02: The 3P flight-ship copy is an exterior-only view (cabin stripped at runtime); the real cabin is culled by Pocket Interior when unseen. Neither edits `Mark_1_StandMode` or `Ship_Starter`.
10. 2026-12-08 (t1294u): Hybrid voxel excavation (Option B) is approved as an experimental direction (section 15). It supersedes decision 7 for localized planetary excavation only; decision 7's non-voxel Tier A/B design remains the fallback.

## 13. Stage 1A audit findings (2026-12-02, static code audit; no Play mode)

### 13.1 GC allocations (Walking 483 KB/f, Landing 431, Approach 347, 18.7 MB spike)
- The project's own steady-state planetary code is mostly allocation-aware: `PlanetaryLocalCollider` uses persistent NativeArrays and pooled A/B slots; `TonysMoonVisit.StampWalkLayer` reuses a list every 0.5 s; `DisableGpuDrivenRendering` scans once per second; `PlayerFootsteps` uses a fixed hit buffer. No single per-frame allocator large enough to explain about 400 KB/frame was found in project code, so **the source must be confirmed with one targeted Profiler capture** (Editor Profiler, CPU module, "GC Alloc" column, Hierarchy sorted by GC Alloc, a 10 s Walking window; allocation call stacks on; Deep Profiling stays off).
- Ranked candidates to check in that capture:
  1. **SGT Landscape LOD churn while low and moving** (Approach/Landing/Walking only, matching the pattern that SpaceFlight/Liftoff sit at about 56 KB/f): chunk visual create/delete, `PendingTriangle.AdditionalData` dictionaries, feature `ScheduleCpu` per triangle. Read-only plugin; mitigation is fewer LOD changes (observer hysteresis, section 14), not plugin edits.
  2. **Synchronous height samples**: `SgtPlanetHeightSource.SampleSurfaceRadius` -> `SgtSphereLandscape.GetLocalPoint` allocates a `PendingPoints` object plus 6 persistent NativeArrays and **completes the SGT job chain on the main thread for every single point**. Callers include `PlanetarySurfaceAnchor` (37, 65), `TonysMoonLandedFrame` (475), `TonysMoonLanding` (164), `TonysMoonVisit` (466), the landing pad (25 samples) and `SurfaceRadiusQuery.Sample`. Per-frame callers turn this into both GC and main-thread stalls.
  3. **HUD string formatting every frame** (small, but steady): `HelmetHud.Update` lines 155-159 (5 interpolated strings per frame), `RoverHud.Update` 214-216, `DetectorSweepHud.Update` 221-222, `SpaceFlightHud.Agl.TickAgl` 100-101, `SpaceTargetHud.LateUpdate` 266, `SpaceFlightMeters.Tick` 71. Roughly 0.1-1 KB/frame each; fix by updating only when the shown value changes.
  4. **Editor-only noise**: the Editor GC counter includes Editor UI (Hierarchy repaint while SGT creates/destroys chunk GameObjects, Console logging of `[PlanetPerf]` hitch lines). The Development Player baseline separates game from Editor cost.
- **18.7 MB single-frame spike (Approach)**: the Tony's Moon close-up is built synchronously in one frame by `TonysMoonPlanetForgeBinder.Create` (from `TonysMoonApproach` line 333): `PlanetHeightPoleFix.Apply` (`GetPixels` / RFloat readback + float arrays), `EnsureReadableHeight`/`CopyAsR8`, `TileableRelief` (1024x1024 float + byte arrays), `AddGroundTextures` (`GetPixels32` of source maps + two 1024x1024 `Color32[]`), then a full `MarkForRebuild`. This matches the 18.7 MB allocation and is the prime suspect for the 742 ms approach stall.

### 13.2 Collider builds (428 during Approach, max 87.94 ms)
- Gate: `PlanetaryLocalCollider.TryWantedCentre` enables patches once the ship anchor is below `enableThresholdAglMeters` = **1,500 m above the highest possible ground** (base radius + max relief). That means a full-resolution 128 m, 65x65 (2 m spacing, 8,192 triangles) collision patch is generated while the ship is still up to 1.5 km up and moving fast.
- Trigger: a new patch whenever the predicted anchor point is more than **20 m** (`recenterDistanceMeters`) from the current patch centre; the lead is capped at half the patch. At approach speeds (hundreds of m/s) that is a rebuild nearly every frame, capped only by "one generation in flight per planet", which gives 428 builds. Most of them are redundant: none are touched by physics before the next replaces them.
- Cost per build: generation is scheduled in `Update` and **force-completed in the same frame's `LateUpdate`** (`FinishGeneration` -> `handle.Complete()`), so the main thread waits for SGT's height jobs over 4,225 points (`TryScheduleSurfaceRadii` -> `SchedulePoints`, which also allocates 6 persistent NativeArrays per call). It competes with SGT's own LOD jobs for workers, and in the Editor the first runs of Burst jobs can execute un-Bursted while async compilation finishes. That explains the 3.85 ms average and the 87.94 ms max. `BuildDirectionsJob` and `ScaleJob` use `.Run()` (main thread).
- Bake: off-thread `Physics.BakeMesh` per slot (A/B double buffer) is already in place; 2.2 ms average, 10 ms max is acceptable once the build count drops.
- Global invalidation: any `PlanetaryCutoutRegistry.Version` change marks every stream dirty, and the landing pad calls `local.InvalidateAll()`.
- **Landing stall (692.5 ms)**: at descent start `TonysMoonLanding` (line 294) calls `EnsureLandingPad`, which takes 25 synchronous height samples and creates an `SgtLandscapeFlatten`. Its `MarkForRebuild` (and the old pad's `OnDisable`) **rebuilds the whole SGT landscape** and invalidates every collision patch. This is the prime suspect for the Landing max frame.

### 13.3 Texture residency (4.56 GB loaded, 7.05 GB desired, 1024 MB budget, 0 loading/pending)
- Only **422 of 3,368** imported textures have `streamingMipmaps: 1`; **2,946 do not** (rough compressed estimate 13.7 GB project-wide). The streaming budget only governs streaming textures. Non-streaming textures referenced by anything loaded are fully resident regardless of the budget, which is why loaded memory is far above 1024 MB.
- The largest non-streaming groups (estimated): `_Project/Texure-Materials` (141, about 2.8 GB), `FPS_Starter_Pack` (337, about 1.8 GB), `_Vendor/PlanetPack02` (32 textures at 8192x4096, about 1.3 GB), `Plugins/CW` (260), `Deadly_Ruins`, `Egypt_Ruins_Environment`, `FuturisticTableProps`, `_Creepy_Cat` (about 0.8-1 GB each). The 8k Sol albedos (`Earth/Mars/Moon_Albedo_8k.jpg`) are non-streaming.
- Why they are loaded at all: hard references from `Resources/` (e.g. `Resources/Space/SpaceFlightSettings` -> station prefabs, ship skins, asteroid / planet prefabs), and runtime-generated textures (`TonysMoonPlanetForgeBinder`: 1024x1024 RGBA32 ground maps with mips, R8 height copies; never streamable).
- "Desired 7.05 GB" is what the streaming system would load at full resolution for visible streaming textures. It exceeds the budget, so streaming textures are held at reduced mips. 0 loading/pending means the streamer has nothing more it is allowed to load, not that residency is healthy.
- Per t836u, **no texture streaming or terrain texture changes are made in Phase 1**. Recommended later steps (with Phase 3 Resources/Addressables work): enable `streamingMipmaps` on large prop/environment textures folder by folder, sever `Resources` hard references, and keep runtime-generated terrain maps small or cached.

### 13.4 Planetary terrain LOD and culling (SGT Landscape, read-only)
- Proximity LOD: SGT quadtree with observers synced every frame by `SpaceCameraObserver` (space camera, ship collision anchor, on-foot player camera). Tuning: `MinimumTriangleSize` about 18 m, `Detail` 5, `InitDetail` 1, `LodBudget` 2 ms/frame, `LodSteps` 28. High detail already exists only near observers; the moon's size does not drive the active triangle count.
- Distant detail: falls off with quadtree depth; texture detail via `CloseUpDetail` fades with distance.
- Horizon culling: SGT has no explicit horizon cull for landscape chunks (only spawners cull by distance); frustum culling is Unity's per renderer. Back-of-planet chunks at coarse depth are cheap, but there is no explicit horizon test.
- Unchanged chunks: SGT only rebuilds diffs (create/delete/status), **except** `MarkForRebuild`, which rebuilds everything (landing pad, initial build, any feature enable/disable).
- Altitude / direction / hysteresis: the SGT LOD uses distance only. Xenoarch adds no altitude, direction or hysteresis control on top; observers move every frame.
- Visual vs. physical separation: **already separated**. SGT colliders are destroyed; physics comes only from `PlanetaryLocalCollider` patches sampled from the same authoritative SGT height function, so excavation integration (cutout cones in `BuildVerticesJob`) is preserved.

### 13.5 Music streaming (done, t839s3680)

Anthony chose option 2: a committed Editor `AssetPostprocessor` (`Assets/_Project/Scripts/Editor/Audio/BackgroundMusicStreamingPostprocessor.cs`). It enforces Streaming + Vorbis (quality 0.7), `preloadAudioData = false`, and `loadInBackground = true` on every `AudioClip` referenced by `Resources/Audio/BackgroundMusicCatalog` (20 WAVs in the gitignored `Assets/AncientEmpiresMusicPack/` plus the untracked local `Assets/_Project/Audio/Music/MainMenu_Intro.mp3`). Vendor file bytes are never modified. A menu item (`Tools/Xenoarch/Audio/Apply Music Streaming`) and a one-time-per-mismatch domain-reload `delayCall` reimport only clips that do not already match, so there is no reimport loop. `BackgroundMusicDirector` is already streaming-safe (`AudioSource.Play()` and `clip.length`; no `GetData()`).

### 13.6 Cockpit prop and GRD occlusion
- `_Props/P_Cockpit_Tech_03_Rev_B` (Creepy Cat vendor prefab): 368 GameObjects, 238 direct MeshRenderers plus 16 nested prefabs (about 624 renderers in Mark_1), **11 unique materials**, about 23 source meshes, 118 BoxColliders + 1 MeshCollider, 1 light, no animators or scripts. A by-material combine could cut it to about 11 draws, but: `ShipSkinSwitcher` swaps materials by path keywords ("Interior", "Cockpit"), interactables are found by name inside the cabin, and the colliders must stay. GRD already instances repeated mesh+material draws. **Recommendation:** no combine now; Pocket Interior v1 already removes the prop from rendering whenever the cabin is unseen. Revisit a skin-aware combine (combine per skin bucket, rebuild on skin change, keep colliders on the source objects) as a separate measured stage if cabin-interior CPU time is still high.
- GRD GPU occlusion: `PC_RPAsset` has `m_GPUResidentDrawerEnableOcclusionCullingInCameras: 0` (Forward+, GRD instanced). The game uses URP camera stacking (`SpaceCameraRig` overlay cameras), and SGT terrain is deliberately excluded from GRD (so it is not a GRD occluder). Turning occlusion on needs a Play-mode A/B for overlay-camera correctness and popping that cannot be verified from code. **Left off**; proposed as a manual A/B toggle test in a later stage.

## 14. Terrain and collider sequencing (Stage 1C vs. Phase 2)

All of the below keep `PlanetaryLocalCollider` as the single collision path (authoritative SGT height function, cutout cones) so they stay compatible with the Phase 2 non-voxel Tier A/Tier B excavation. Nothing is Tony's Moon-specific; values come from `PlanetaryCollisionSettings` and body data.

**Stage 1C (Foundation Phase 1, next isolated stage, each change benchmarked separately):**
1. Collider gate by time-to-contact rather than a fixed 1.5 km AGL (e.g. AGL < max(150 m, descent speed x a few seconds)), so no high-resolution patch exists while the ship is far above the surface.
2. Speed-aware recentre: recentre distance and lead scale with tangential speed, plus hysteresis; optionally a coarse "approach" patch (larger, lower resolution) above a height threshold, switching to the 2 m patch near contact.
3. Do not force-complete generation in the same frame: complete when `IsCompleted` or at a bounded deadline (keeping a valid patch active, A/B swap unchanged, zero groundless frames), with a per-frame generation and activation budget.
4. Landing pad without a full-planet stall: build the flatten earlier (on approach, in a hidden window), or replace it with a local patch-level flatten in `PlanetaryLocalCollider` plus a visual decal or local mesh. Needs a design check because SGT features always rebuild the whole landscape.
5. Close-up creation spread over several frames (height fixes and generated textures cached on first use and reused), removing the 18.7 MB spike and the 742 ms approach stall.
6. Batch synchronous height samples (`GetLocalPoint`) into one scheduled job per frame, or a cached height lookup for per-frame callers.
7. HUD allocation fixes (update text only when the value changes) once the Profiler capture confirms the top sources.

**Phase 2 (depends on Stage 1C and the excavation contract):** regional cutout invalidation (replace the global `PlanetaryCutoutRegistry.Version` dirty-all), the Tier A deformable patch synchronized with the collider, Tier B Geo-Journal folding in hidden windows, a pooled 64-hole `SgtLandscapeCave` budget, and universal spatial addressing.

**Phase 3:** Arrival Readiness / Surface Lock built on the Stage 1C gate, texture streaming and `Resources` work (13.3), GPU-instanced scatter.

### 14.1 Stage 1C implemented (2026-12-02, `5fccfdf`; benchmarked at `6dc8bd11`, section 9)

What was done (optimizing the existing systems; no rewrite, no Plugins/CW change, same texture resolution, no loading screen):

1. **Collider gate** (`PlanetaryLocalCollider.TryWantedCentre`): a stream only generates when AGL < max(`minActiveAglMeters` 150 m, descent speed x `touchdownLeadSeconds` 8 s), with x1.3 hysteresis while open. On foot / rover (AGL ~ 0) it is always open.
2. **Speed-scaled recentre**: recentre distance = clamp(base + surface speed x `recenterSpeedSeconds` 0.6 s, base, 45 % of the half-size), so the next patch is requested ahead of a fast rover. The zero-gap guard from `a1ccb86` (75 % of half-size or urgent request) still overrides.
3. **Non-blocking generation**: the frame is split. `PlanetaryLocalColliderLate` (execution order 2000, after SGT's LateUpdate at 1000) picks and schedules one generation; `PlanetaryLocalCollider.Update` (order -200) completes it at the start of the next frame, so the Burst height/vertex/index jobs overlap rendering. If SGT rebuilds or disables first, the new `IPlanetHeightSource.DataDisposing` event (raised from SGT's own `OnDispose`, before any landscape or feature data is freed) completes the job early. The A/B swap is unchanged, so the previous patch stays active until the new one is baked. Telemetry `gen` now reports main-thread cost (schedule + wait) instead of wall time.
4. **Approach asset prewarm and cache** (`TonysMoonApproach.StepAssetPrewarm` -> `TonysMoonPlanetForgeBinder.PrewarmStep`): while still in space flight, one CPU asset per 0.25 s step (relief, regolith and rock ground layers, height, albedo). Ground layers use Burst downsampling straight from `GetPixelData` (no `GetPixels32` managed copy) and a disk cache (`Library/XenoarchCache` in the Editor, `Application.temporaryCachePath` in players) keyed by source size/mtime. Hypothesis being tested: the 3.4 s / 353 MB spike is the first-time ground texture build at the space-to-approach handoff.
5. **Landing pad**: the 25 height samples go to SGT as one batched schedule (`SgtPlanetHeightSource.SampleSurfaceRadii`) instead of 25 blocking `GetLocalPoint` calls; when the natural spread under the flat disk is <= 0.25 m the flatten and the full-landscape rebuild are skipped. Rough sites (the 1B site had 2.3 m spread) still use `SgtLandscapeFlatten` and the full rebuild, because SGT has no partial rebuild; safe landing comes first.
6. **HUD GC**: `HudText` caches each formatted string by quantized value (HelmetHud O2/N2/CO2/suit/environment, RoverHud speed/fuel/boost, DetectorSweepHud signal/distance, AGL tape, SpaceTargetHud lock label, flight meters thrust/dV/g); UI Toolkit text/width are assigned only when they change.

Expected, **untested** effects (to be confirmed by the Stage 1C re-run): no high-resolution collider work far above the surface; fewer approach collider generations; lower main-thread cost per generation; no multi-second spike at the handoff on the second and later sessions (first run on a machine still pays the build once, spread over steps); no pad rebuild at flat sites; lower GC in Walking / Landing / flight HUD.

Remaining bottlenecks (known): the full SGT rebuild for the landing pad at rough sites (~216 ms measured); the 291.7 ms touchdown frame (cause not isolated: seat stamp, re-pose or LOD); sustained 50-240 ms approach frames from SGT LOD and close-up creation; `SampleSurfaceRadius` single samples still used by some per-event callers (landing seat / footprint); texture residency (13.3).

Phase 2 dependencies created or kept: `IPlanetHeightSource.DataDisposing` is the hook a Tier A deformable patch needs to stay in sync with provider rebuilds; the collider gate, recentre and frame split are body-agnostic (settings + height source only); the landing pad must migrate from `SgtLandscapeFlatten` (full rebuild) to a Phase 2 localized deformation stamp (Tier A patch + visual) so no landing ever triggers a planet-wide rebuild. Regional cutout invalidation still replaces the global `PlanetaryCutoutRegistry.Version` dirty-all in Phase 2.

Deferred: an explicit horizon cull for SGT chunks (needs plugin-side support or a subclassed feature; measure first), and GRD occlusion (13.6).

### 14.2 Walking hiccup fix and seamless-surface gameplay wiring (2026-12-02; compiled, not benchmarked, not play-tested by the agent)

**Hiccup past the landing area (root cause).** Every collision patch built its own sampling grid around its own (lead-predicted) centre, so two patches covering the same ground sampled the terrain at different points. Each recentre swap therefore moved the triangle surface under the feet by centimetres to decimetres; the capsule sank or was lifted by the foot probe (Editor.log: 54 corrections, 3.58 m total, about 3 generations per 5 s on foot). Near the ship the pinned ship/site patches hid this; past ~64 m only the moving player patch exists. Fix: one shared sampling lattice per `PlanetaryLocalCollider` (`SnapToLattice`): patch centres are snapped to whole cells of a tangent-plane lattice anchored at the first patch (`BuildDirectionsJob.OffsetA/OffsetB`, default 0 = old behaviour), so overlapping and consecutive patches are vertex-identical where they overlap. The lattice re-anchors (logged) after `min(20 km / R, 0.1 rad)` of travel. Pinned patches count as "already there" when within one cell of arc. The foot-contact diagnostic now also reports a long patch ray and the scene/layer of each patch.

**Walk layer 0 vs 29.** The landed-frame walk layer was chosen while the helm camera was in 3rd person (interior culling mask 0), so it differed per landing. `TonysMoonLandedFrame.ChooseWalkLayer` ignores an empty camera mask and physics-ignored layers and is re-run on every attach (logged).

**Seamless surface wiring (body-agnostic).** `SeamlessSurface` (Runtime/Space) is a small provider interface (landed, ground ready, player outside, body, up, collider) with helpers to raycast/ensure/track ground on the collision patches. Tony's Moon registers `TonysMoonSurfaceProvider`; any other seamless spherical body registers its own provider and the gameplay code below works unchanged.
- Helmet HUD: shown only when the player is outside on a landed seamless surface (hidden inside the ship, on deck, at the helm and in space); environment line shows `Vacuum  <g>` from the body; text stays dirty-checked and allocation-free.
- Rover: deploy/recall/emergency call work outside on a seamless surface (ground patch ensured at the drop point, no underground spawn); parked rover is frozen while patches are unhosted (helm 3rd-person view) and stowed when the ship lifts off; riding the rover counts as "outside" for moon gravity/helmet logic.
- Shuttle: Emergency Shuttle Call / dev F7 on a seamless surface builds the shuttle on demand, picks clear ground near the player on the patches (`LandingZonePicker` with a patch-raycast height function), descends from 140 m over 9 s and lands level on its gear; E on the shuttle sends it back to orbit; it is removed at liftoff. No auto-spawn at the ship's landing; flat-scene shuttle behaviour is unchanged.

Limitations: local up is taken as world +Y near the landed site (true for the re-posed landed frame); not yet verified in Play mode by the agent.

## 15. Experimental: hybrid planetary voxel excavation (approved 2026-12-08, t1294u)

Source: [Architecture audit page](https://cursor.com/canvas/store-c6c24833-c70a-4672-bcf5-bef8196b8de1/72f49fa7-b075-4d73-aacd-1fdbd7fb0b3b) (read-only audit, 2026-12-08). Status: **Phase 0 approved only.** Planetary integration does not start until Phase 0 has been reviewed and approved.

**Direction (Option B).** A project-owned voxel patch host, parented to the planet frame in a local tangent frame, runs Digger Pro's existing voxel generation, modification and marching-cubes Burst jobs. Digger's Terrain-bound components (`DiggerSystem`, `DiggerMaster`, runtime terrain setup) are not used on the sphere. Planet Forge and SGT stay the planetary terrain and rendering architecture; planets are never converted to voxels.

**Decisions (t1294u).**
- Reuse Digger's jobs without modifying third-party source (`Assets/Digger`, `Assets/Plugins/CW` untouched).
- The planetary assembly reference is approved, provided it introduces no circular dependency.
- 0.25 m voxels (configurable); 32 x 32 x 16 m experimental patch.
- Eventual planetary prototype near the ship's landing point.
- Hiding the SGT surface: investigate both SGT holes (64-hole cap) and a project-owned shader clip; favour the shader if it is reliable and scalable.
- Selective tunnel shadows allowed, subject to performance tests.
- Investigate regional collider invalidation and deterministic voxel-edit persistence (planet-frame coordinates).
- Preserve all existing gravity, flight, landing, rover and terrain behaviour. The fixed-gravity limitation is documented separately: [Fixed-Gravity Limitation](XENOARCH_Fixed_Gravity_Limitation.md).

**Fallback.** The current working implementation (seamless Tony's Moon, `PlanetaryLocalCollider`, stepped trench fallback at dig sites, legacy flat Digger scenes) and the non-voxel Tier A/B plan (section 2, decision 7) remain in place and are not removed. If Phase 0 or later phases fail their acceptance criteria, the project continues on that path.

**Phase 0 scope.** (1) Development Player baseline; (2) isolated experimental test scene under `Assets/_Project/Experimental/VoxelPatch/`, not in the build list; (3) prove the Digger jobs run without Unity Terrain; (4) voxel mesh and collider; (5) a hole and a horizontal tunnel; (6) generation, modification, meshing and collider-bake timings; (7) report results, limits, memory and recommendations. No production scenes, SGT, Planet Forge, Digger source or existing planetary systems are modified.

| Phase 0 step | Status |
|---|---|
| 1 Development Player baseline | Pending (full Development build in progress 2026-12-08) |
| 2-6 Experimental scene and Digger-job proof | Pending (code prepared off-project; waits for the build to finish) |
| 7 Report | Pending |

### 15.1 Dig anywhere (Anthony, 2026-12-09; replaces the single fixed slab of the Phase 1 test)

Goal: the moon becomes diggable only around the player, so he can walk anywhere and start digging. Core rules: the planet is never converted to voxels; preparation is invisible; never call `MarkForRebuild` (no SGT flatten, sink or holes). Decisions: hide the moon surface with an experimental copy of `XA_LandscapeCloseUpDetail.shader` that clips through a 0.25 m R8 dig mask in every pass, swapped on at runtime in the experimental scene only; pits more than about 200 m from the player may show the plain moon; digging is capped at 1-2 km from the landing anchor and the moon is not re-posed (fixed gravity).

- **Dig site.** The first stroke at a new spot creates a 32 x 32 x 16 m voxel patch in that spot's own tangent frame, ground sampled from the moon's authoritative height function. The middle 16 x 16 m is diggable; the outer 8 m chunk ring is collider-only.
- **Untouched voxels never render.** The full surface is meshed only as the walking collider. Chunk renderers stay off until a stroke touches the chunk, and the pit material (experimental Mega Lit copy) draws only the 0.25 m cells whose voxels were altered, exactly the cells the moon shader copy hides.
- **Collision hand-off.** Voxel colliders go live first; the next frame adds one `PlanetaryCutout` cone (r 11.8 m) to the moon's rolling collider. Removal reverses the order with a 1 s hold.
- **Limits now.** At most 2 sites (a new one replaces the farthest); no new site beyond 1.5 km (configurable 1-2 km) from the landing anchor; pits are not persisted.
- **Backlog — excavation persistence (Anthony):** Save voxel excavation and refill edits with the game save and autosave, keyed by save slot, body ID and stable planet-relative location. Restore the terrain and collision when loading or revisiting the same body; preserve collected-object state and avoid writing temporary excavation meshes into the ship scene. Verify manual save, autosave, reload, departure and return in Play Mode. The experimental runtime pits are not currently saved.
- **Generated-body excavation cleanup:** Runtime excavation roots on any planet or moon must use the shared `PlanetaryExcavationTransient` marker and be released with their owning excavation host when leaving the body or returning to the main menu. Editor Play Mode exit also cleans marked, non-saved objects. New generator integrations must register their own excavation roots; the marker alone does not provide excavation support for a new body.
- **Status.** Step 0 (clip shader copies, slab/flatten removed) and step 1 (free dig anywhere) are implemented on `experimental/hybrid-voxel-excavation`, compile clean and pass the edit-mode regression; Anthony's Play test is pending. Later (not started): larger or merging pits, persistence in planet-frame coordinates, real tools with a roaming `ExcavationSite` (step 4).
