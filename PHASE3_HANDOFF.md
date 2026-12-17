# XENOARCH - PHASE 3 HANDOFF (Planet Forge foundation)
Written by Xeno 3 on 2026-12-16 ~01:00 ET, on Anthony's order (t208u): stop all development and debugging, hand off to a fresh agent (Xeno 4).
**Phase 3 was accepted by the Founder on Dec 16, 2026, at checkpoint 5efc7b2a** ("Phase 3 is accepted. Personal testing confirms the excavation foundation is satisfactory for proceeding into Phase 4."). The rest of this file is the earlier handoff, kept for history; section 6 describes the texture regression as it stood then. Known limitations are listed in Docs/DEV_BACKLOG.md.

Evidence labels: **Verified** = read in files or git. **Measured** = from a run log. **Observed** = Anthony saw it. **Assumed** = not proven.

---
## 0. Read first
1. `A:\Xenoarch_PF\AGENTS.md`, then follow it.
2. This file, then section 6 (the open regression) and section 9 (do not repeat).
3. Detailed history (long): `A:\Xenoarch\_AgentBackups\zeno3_pf_phase3_20261215\PHASE3.md`. It was last written 2026-12-15 18:42. **It is stale after section 18.** Material matching, grass, the walker run-through and the dig regression are only in this handoff. Its "Open: material matching not started" line is out of date.
4. Earlier phases: `A:\Xenoarch\_AgentBackups\zeno3_pf_foundation_20261214\PHASE1.md` (audit), `A:\Xenoarch\_AgentBackups\zeno3_pf_phase2_20261214\PHASE2.md` (foundation, benchmarks).

---
## 1. Project path, branch, Git status (Verified 2026-12-16 00:56-01:00)
| | Path | Branch | HEAD |
|---|---|---|---|
| **Work here** | `A:\Xenoarch_PF` (git worktree) | `experimental/pf-foundation` | `86c3d3e3` "checkpoint: pre-PF-foundation snapshot of working tree (incl. untracked, non-ignored) 2026-12-14" |
| Original, protect | `A:\Xenoarch` | `experimental/hybrid-voxel-excavation` | `3328cdb5` |
- Branch `checkpoint/pre-pf-foundation` also points at `86c3d3e3`. That checkpoint was made with a temporary index, so Anthony's `.git\index` was not touched.
- Stash `stash@{0}: On experimental/hybrid-voxel-excavation: toolswap_20261210 user files`. It's Anthony's, so don't touch it.
- `git status --porcelain` on `A:\Xenoarch_PF` gives **81 lines, all uncommitted**:
  - Deleted: `Assets/!GET_MORE_ASSETS_FOR_FREE*` (5 entries, pre-existing).
  - Modified, mostly Phase 2 gate edits that were already in place: `Assets/Settings/PC_RPAsset.asset` and `UniversalRenderPipelineGlobalSettings.asset`, Alien Terrain Pack dust materials and prefabs, `Assets/_Project/Data/ItemRegistry.asset`, about 45 runtime scripts under `Assets/_Project/Scripts/Runtime/**`, `StudioSession.cs`, two microsplat sample scenes (line endings only) and `SOURCES.md`.
  - Modified by Phase 3, in the voxel engine folder of this worktree only: `Assets/_Project/Experimental/VoxelPatch/Runtime/VoxelPatch.cs` (read-only diagnostics C30b/C32), `VoxelPatch/Moon/Shaders/VX_SeamMatch.hlsl` and `VX_DigMask.hlsl` (PF surface blend C42-C50), plus `CetiBetaVoxelDigHost.cs` and `VoxelPatchMoonPlayTest.cs`.
  - Untracked: `Assets/_Project/Experimental/PFFoundation/` plus `.meta` (all Phase 2/3 code, shaders, scenes), `VoxelPatch/Moon/Shaders/VX_PfSurface.hlsl` plus `.meta`, and `Assets/_Project/Scripts/Runtime/Core/XenoarchBootGate.cs` plus `.meta`.
- `Assets/Plugins/CW`: **0 changes** (Verified with `git status -- Assets/Plugins/CW`). Plugins are gitignored, so also confirm no file there was written.
- Unity at handoff: editor PID 25216 on `A:\Xenoarch_PF`, title `Xenoarch_PF - PFF3_Alythar_Dig`, responding. `Logs\xenoarch_editor_state.txt` = `playing=False compiling=False updating=False`. Other Unity processes on the PC are Anthony's. Leave them alone.
- Last compile: 2026-12-16 00:46:06, `DMI.Xenoarch.Experimental.PFFoundation.dll: OK`, 0 errors.

---
## 2. Completed work
### Phase 1 (read-only audit, 2026-12-14), PHASE1.md
- Native PF/SGT capability map. The installed SGT is the Planet Forge subset: no stars, rings, belts or starfields.
- Native holes are `SgtLandscapeCave` volumes, max 64 per landscape, applied when a chunk is generated.
- 56 Xenoarch system groups classified (keep, adapt, replace, retire). The old binder ran SGT at Detail 5 and LodBudget 2 ms, against the demo's Detail 2 and 0.5 ms.

### Phase 2 (native PF foundation, 2026-12-14/15, ACCEPTED by Anthony t75u), PHASE2.md
- Worktree `A:\Xenoarch_PF` created, with gitignored vendor packs copied and a cold import with 0 errors.
- 38 PF demo scenes catalogued. Test scenes `PFF_*` (Lunara 5000/500/50 km, Alythar, Bryndor, Draxxor, Ophyria, Launcher).
- Baselines measured, for example the Lunara surface at about 513-544 fps in the standalone dev build.
- Standalone Phase 2 build: `A:\Xenoarch_PF\Builds\PFF`. **Preserve it, don't rebuild it.**
- Anthony approved native PF visual quality. PF is the planetary foundation, subject to excavation and gameplay integration.

### Phase 3 (excavation on native PF, 2026-12-15/16)
All new code lives in `Assets/_Project/Experimental/PFFoundation/`. Phase 3 components are added at runtime by `PffPhase3Hook` to scenes named `PFF3_*`, so the Phase 2 scenes stay byte-identical.
- **Descent stall**: root cause found. **Weather audio** (t84u approved): project-owned copies, Thunderstorm Streaming plus background load, Rain CompressedInMemory plus preload. Stock CW import settings untouched. 1.3-1.6 s hitch removed, audio memory 51.2 MB down to 4.4 MB.
- **Native collision**: probes showed native PF collision and gravity work. Earlier walk failures came from the test walker entering before LOD converged (PHASE3 section 21b).
- **Designated-site manager** (`PffSiteManager`):
  - 24 sites per planet, generated once into a registry, with stable IDs such as `Alythar_Dig-S003`.
  - Native `SgtLandscapeCave` holes stay within the 64 cap through recycling.
  - States Dormant, Prepared, Active. Activation takes about 350-400 ms.
- **Voxel integration**: reuses the existing hybrid voxel engine (`VoxelPatch`), not rewritten.
  - Patch is a 40 m square, 8 m chunks of 32 cells at 0.25 m.
  - Hole radius 12 m. Exact cut disc 13.5 m (C38). Rim 3 m.
- **Dig clip** (`PffDigClip`): per-patch cut, show and dug atlases, clip shaders `PFF_SGT_Landscape_DigClip.shader` and `PFF_MegaLit_DigClip.shader`.
- **Persistence** (`PffSiteCache`): edits, discovered and recovered artifacts are replayed on return and on cold restart. Voxel values match.
  - PASS on Lunara and Alythar, including cold restart.
  - Controlled artifact test passed (discovered and recovered).
- **Performance** (t102u/t103u accepted, no further optimization):
  - About 263 fps while digging.
  - Stroke main thread about 0.04 ms on average, under 0.8 ms at most.
  - Phase 3 adds no measurable route cost.
- **C33 positioning fix (critical, do not undo)**:
  - Cause: the site frame was a child of a landscape about 4e6 m from origin. Float composition placed each chunk up to 0.25 m off, which caused cracks and collision holes.
  - Fix: the site frame is a scene-root object posed every frame in double precision (`PffVoxelSite.cs`, new `PffFrameFollow.cs`).
  - Result: collision grid holes went from 692 to 0, steps over 0.25 m from about 25k to 0, and mesh vs ground error from 0.26 m to 0.02 m.
  - Patch `changes\C33_frame_precision.patch`.
- **Collision corrections**:
  - C36: exact hole centre.
  - C37: LOD hold.
  - C38: SGT hole margin 1.25 m. Our exact double-precision disc is always outside SGT's jagged float hole, so the dark crescent is gone and the edge is flush.
  - C39/C40 (`PffNativeCut.cs`): the native collider is cut in SGT's exact chunk frame. C40 fixed the one-outside-vertex triangle split. Native hits inside 0.9r are 0/16 on S001 and S003.
  - C41: the walker is scene-root, using double-precision local and world conversion.
  - C26 NativeGuard re-cuts native meshes after each LOD change.
- **Material matching** (after PHASE3.md was last written), Visually verified by Anthony:
  - C42: ground match.
  - C43: port of PF's own surface colour bake to the voxel top (`PffPfSurface.cs`, `VX_PfSurface.hlsl`).
  - C44: sampler-limit fix (pink shader).
  - C50: PF topology and detail normals.
  - C51: copies the landscape's `_SGT_Occlusion`.
  - Alythar matched and accepted. **Lunara: "Alright, we got a match."** (t157u, 21:03 Dec 15).
- **Vegetation**:
  - C45/C48 `PffGrassTest.cs` places PF's own grass prefab (the swap prefab of `SgtLandscapeStaticSpawner (Grass)`) on the voxel surface inside the disc, with the spawner's density and scale, plus a distance impostor swap (C48).
  - Tufts are hidden over changed columns.
  - Anthony said the grass looks good. It is **test-only**, active only with `-pff-grasstest`.
- **Both planets were declared complete by Anthony** (21:10 Dec 15), apart from the regression below.
- **Walker run-through by Anthony** (21:15-21:30): walking, collision and excavation were good.
- **Waterline** (t172u-t183u):
  - Alythar ocean is `SgtOcean` at radius 5,000,000 m, equal to the landscape radius. The Lunara dig scene has no ocean.
  - All 24 designated Alythar_Dig sites are above water, the lowest patch ground about 177 m above sea level. The underwater spot Anthony saw was a dig-anywhere spot.
  - Decision: future designated sites are generated above the waterline with a 20-40 m margin. Dig-anywhere stays as it is. **No existing sites moved.**

---
## 3. Architectural decisions
- Planet Forge owns terrain, LOD, native collision, atmosphere, weather, ocean, surface materials, biomes, vegetation and native openings. Xenoarch owns universe, flight, player, excavation, geology, artifacts, saves and progression (Phase 4 plan).
- PF demo scenes and the `Pff*` flight and walker components are **test scaffolding**. Don't improve them (t85u). Phase 4 replaces the walker with the real player controller.
- One shared excavation architecture: designated, pre-generated, cached sites are primary. Dig-anywhere uses the same code and must not be removed (t87u).
- Reuse, adapt, and replace only when necessary. Don't rewrite the voxel engine, and don't build duplicate managers.
- **One shared top-layer material** (t150u): each planet's own PF textures and settings are fed into it at runtime (`PffPfSurface` publishes `_PfCw*`, `_PfS0..7` and `_PfOcclusion` globals). No per-planet captured colour.
- Site frames and any object near the surface must be positioned in doubles at scene root (C33 lesson).
- Space light (night-side fill) and per-system sun colour are deferred to after integration (t197u-t199u).

### Key files (all in `A:\Xenoarch_PF\Assets\_Project\`)
- `Experimental/PFFoundation/`:
  - `PffSiteManager.cs`: registry, site states, `Stroke`, NativeGuard.
  - `PffVoxelSite.cs` (C33) and `PffFrameFollow.cs`.
  - `PffDigClip.cs`: atlases, `_PffGround`, `BuildFields`.
  - `PffPfSurface.cs`: PF material inputs.
  - `PffNativeCut.cs`, `PffSiteCache.cs`.
  - `PffWalker.cs`: test harness. F4 walk, F5 nearest site, F6 save, LMB dig, RMB add, `[` and `]` brush size.
  - `PffSiteTest.cs`: automated tests.
  - `PffGrassTest.cs`, `PffPhase3Hook.cs`.
  - `Editor/PffPlayTrigger.cs`, `Editor/PffBuildTrigger.cs`.
  - `Resources/PffShaders/*`. Scenes `Scenes/PFF3_Alythar_Dig.unity`, `PFF3_Lunara_Dig.unity`, `PFF3_Bryndor_Descent.unity`.
- `Experimental/VoxelPatch/Moon/Shaders/`: `VX_SeamMatch.hlsl` (`VX_PffGroundBlend`), `VX_PfSurface.hlsl` (untracked), `VX_DigMask.hlsl`.

---
## 4. Last known working material configuration (accepted 21:03-21:10 Dec 15)
- Code state = the current files. No material file has been edited since C51.
  - `PffPfSurface.cs` 21:00:18, `VX_PfSurface.hlsl` 21:00:20, `VX_SeamMatch.hlsl` 20:53:11, `PffDigClip.cs` 19:09:46, `PffGrassTest.cs` 20:07:00 (all Dec 15).
  - Backups of each step: `A:\Xenoarch\_AgentBackups\zeno3_pf_phase3_20261215\backups\C42_ground_match`, `C43_pf_surface`, `C44_sampler_limit`, `C48_grass_lod`, `C49_lunara_topology`, `C49_revert_pink`, `C50_pf_topology` (with `.C50.diff.txt`), `C51_pf_occlusion` (with `.C51.diff.txt`).
- `PffDigClip.pfMaterial = true`. `_PffGround = (1, 2, 6, 0)` when `PffPfSurface.Update(Land)` succeeds, otherwise zero (flat voxel look).
- Blend in `VX_PffGroundBlend`: `w = smoothstep(2, 6, dug) * smoothstep(0.55, 0.85, dot(geomN, up))`.
  - `dug` = distance in cells from `_PffDugAtlas`.
  - PF surface fully on at 6 or more cells (1.5 m) from edits, off at 2 or fewer cells.
- C50: PF shading normal from topology. C51: occlusion from the landscape material `_SGT_Occlusion` (Lunara 0, Alythar 1).
- Pit material: `Resources/PffShaders/PffPitGround.mat` (C27, regolith triplanar).
- Accepted visually on designated sites, Lunara (21:02 run) and Alythar.
  - Known warning: `_PfD0` array cap (64 vs 4). It was present when the match was accepted, so it is not the regression.

---
## 5. Verified functionality
- Native PF terrain, LOD, collision and gravity on Lunara and Alythar (Measured).
- Designated sites: generate once, load from the registry, activate in about 350-400 ms (Measured).
- Dig and add strokes, artifacts, persistence across leave/return and cold restart (Measured on both planets).
- C33: no cracks and no collision holes (Measured and Visually verified).
- Perimeter flush at 13.5 m (Measured and Visually verified).
- Walking across the patch boundary and into pits (Measured, c41d), and in Anthony's run-through (Observed).
- PF surface material on undug voxel tops of designated sites, before and after automated digging (Visually verified 21:03 and 21:07, Dec 15).
- Grass on the patch, test only (Observed: "looks good").
- Weather audio approach (Measured, approved).
- Performance targets met (Measured, accepted).

---
## 6. OPEN: texture regression when digging (NOT FIXED)
**Observed (Anthony 21:27:45 and 21:29:53, Dec 15, editor walker run):**
- On landing, the patch blends well.
- "Soon as I dig or additive dig or add ... it changes the whole texture of that patch, the top texture", not only where he dug.
- Lunara: "soon as I dig in one little spot, it changes the whole texture back to that blurry thing". Screenshot: a large, smooth, dark-grey disc with a faint grid and a circular edge, against lighter cratered ground. Copies on Xeno 3's box only: `/workspace/pff3/anthony_lunara_small.png`, `anthony_disc_zoom.png`.
- Alythar (underwater dig-anywhere spot): grass became seaweed and didn't disappear when dug. Seaweed is PF's `SgtLandscapeStaticSpawner (Seaweed)` below sea level. Underwater digging is out of scope (t172u).

**Facts established (Verified or Measured):**
- Anthony's saves from that session are **dig-anywhere** spots, not designated sites:
  - `C:\Users\Teabagger\AppData\LocalLow\DefaultCompany\Xenoarch\PFF3Cache\PF_Alythar_Dig\DA_-91522_515323_-4972531.xps`, `DA_-91544_515512_-4972511.xps`, `DA_-91560_515487_-4972513.xps`.
  - `...\PF_Lunara_Dig\DA_4963_460978_-4978702.xps`.
  - The registries `sites_PF_*.json` live in the same folder.
- Automated designated-site digs (21:03 Lunara, 21:07 Alythar) keep the matched surface. Only the pit changes.
- Automated **dig-anywhere** on sunlit Lunara (`-pff-digtest`, run `ed_da_tex_lunara_sun`, 00:51-00:53 Dec 16): 15/15 strokes, sun dot 0.92. Shots `dig_dug` and `dig_afterlod` show the cratered PF surface continuous around a small pit. **The regression did NOT reproduce.** That doesn't count as a fix.
- Mesh regeneration does not reset the material. Chunk `sharedMaterial` is set once at renderer creation.
- Atlas slot starvation ruled out: dig-anywhere slots were published.
- Anthony's Lunara digs cover about 15 by 9 m, so the edits alone don't cover the disc.

**Suspected causes, ranked, NOT proven:**
1. **Walker path vs DigTest path.** Both call `M.Stroke`, but in `PffWalker.Dig` the first click on a new spot creates and commits the dig-anywhere spot and returns without a stroke. Later clicks stroke. Compare exactly what differs (spot creation, slot assignment, `_PffDugAtlas` contents, `_PffGround`) between a walker click sequence and DigTest. **This was the planned next step.**
2. **The `dug` field covering the whole patch.**
   - `PffDigClip.BuildFields` builds `sl.Dug` from `_alt` (altered) and `_surf` (surface-changed) before the hole disc is added. Despite the C42 comment "REAL edits only", the surface-changed input is included.
   - In `SignedField`, no member cells write 0 everywhere, which decodes as far, so PF stays on. If every cell were a member, the whole patch would read as dug and PF would switch off everywhere. That matches "whole top changes".
   - Check whether the walker's stroke or add (brush size, add material) marks surface-changed or altered columns across the whole patch, and whether `TracksAlteredColumns` and the version change trigger a rebuild with all cells set.
3. **`_PffGround` dropping to zero** (global). `PffDigClip.LateUpdate` sets it from `PffPfSurface.Update(PffNav.Land)`. If that returns false after a dig (land change, slot or coordinate refresh failing for a dig-anywhere slot), every patch loses PF and shows the flat voxel look. A smooth disc everywhere fits this. Log `PfStatus` every frame around the first walker dig.
4. Per-slot PF coordinates (`_PfS0..7`) not published, or stale, for a dig-anywhere slot after the spot is committed, so `VX_PfSurface` returns false for that slot. Recorded case: `slot 0` and `slot 1` same dir, `seaLevelPatchY` -1869 vs -1872.
5. Ruled less likely: material reassignment on remesh (Verified no), slot cap (Verified no).

**Attempted so far (no code fix was written for this regression):**
- Read-only source review of `PffDigClip`, `VX_SeamMatch`, `PffWalker.Dig` and `PffSiteManager.Stroke`.
- Automated dig-anywhere reproduction:
  - Lunara night side: too dark to judge.
  - Alythar underwater, near the terminator: unusable.
  - Alythar dry and sunlit (S003 +90 m, alt 724 m): inside a tree cluster, and the canopy hid the patch. The editor hung after the dug shot at 00:47 and Anthony restarted Unity at 00:50.
  - Lunara sunlit: no repro.
- The only code change in this phase of the investigation is **test-only**: `PffSiteTest.cs` gained `PickDrySunlitDigDir()`.
  - Dig-anywhere DigTest now picks a spot 90 m from a designated site, with sun dot over 0.3, and where an ocean exists, centre and 8 samples at 30 m must be at least 40 m above sea level.
  - It does **not** avoid trees.
  - Backup: `A:\Xenoarch\_AgentBackups\zeno3_pf_phase3_20261215\PffSiteTest.cs.bak_before_sunlit_dry_digtest_20261216`. Compiled OK 00:46:06.
  - Keep it or revert it with Anthony's approval.

**Acceptance for the fix (Phase 4 plan item 1):**
- The undug top keeps the PF surface through repeated strokes, both dig and add, using the **walker** in editor Play Mode, on a sunlit, dry, open (no trees) dig-anywhere spot **and** a designated site, on **both** Alythar and Lunara.
- Anthony confirms visually.
- Then write the Phase 3 completion report and propose a Git checkpoint for his approval.

---
## 7. Other outstanding issues (minor, documented)
- Native collider vs drawn surface at the 40 m square edge: ±0.25 m (SGT collider LOD).
- 3-5 isolated collision points near y = 8 (not at chunk borders).
- After a return, the native-cut audit leaves up to 4 triangles at min r 11.6-11.9 m (rim only).
- `PffWalker.FeetAgl` threw `NullReferenceException` about 3,638 times in the walker log. It's harmless for testing and isn't linked to the texture problem.
- Warning: `" (PFF cut)" mesh must have at least one non-degenerate triangle`.
- Unknown scene script GUID `01614664b831546d2ae94a42149d80ac`.
- `Alythar_Surface-S018` (in `PFF_Alythar_Surface`, not the dig scene) is partly underwater: centre about 12 m above sea, patch minimum about -7 m. `S022`'s lowest ground is about 13 m. `PffSiteManager.Generate` checks only the patch centre against sea level. Future generation should check the whole 40 m patch with a 20-40 m margin. **Don't regenerate existing registries.**
- Play trigger sometimes played the open scene instead of the requested one. Always label results by the scene in the runtime log.
- The standalone `Builds\PFF3` predates C27-C51. Make one final standalone build only after the editor fix is approved (t104u/t117u: Anthony tests in the editor first).
- Deferred: space light, per-system sun colour, Shore.wav and ship-ambience audio, Generator Studio (Phase 5), optimization (Phase 6).

---
## 8. How to run (editor)
- Compile only when `Logs\xenoarch_editor_state.txt` says `playing=False`. Use skill `unity-compile-and-error-check`: lock `Temp/agent_compile.lock`, write `Temp/xenoarch_compile.trigger`, read `Logs/xenoarch_compile.txt`.
  - **Never** run `unity_compile.ps1` or `Get-Content -Tail` on Editor.log. Use `A:\Xenoarch\_AgentBackups\zeno3_pf_phase3_20261215\read_editor_log_tail.ps1`.
  - Never use `Temp/pff3_scripts.trigger` for an editor compile (it builds a player).
- Play: write `Temp/pff3_play.trigger`, line 1 the scene path, line 2 the args. Log `Logs/pff3_play.txt`.
  - It refuses if playing, compiling, importing, building or any scene is dirty.
  - It doesn't switch or save the open scene. Stop with `Temp/pff3_stop.trigger`.
  - Useful args: `-pff-digtest`, `-pff-sitetest`, `-pff-site sunlit`, `-pff-run <name>`, `-pff-out A:\Xenoarch\_AgentBackups\zeno3_pf_phase3_20261215\runs`, `-pff-cache <isolated folder>`, `-pff-quit`, `-pff-grasstest`, `-pff-walk site`.
  - **Always use an isolated `-pff-cache`** so Anthony's caches aren't touched.
- Manual walker: open a `PFF3_*` scene and press Play. F4 walks where the camera is (not the patch centre). F5 goes to the nearest designated site.
- Standalone launchers: `A:\Xenoarch_PF\Builds\PFF3\Play_Alythar_Dig.bat` and `Play_Lunara_Dig.bat` (caches `...\cache\anthony_alythar`, `anthony_lunara`).
- Copy screenshots to `C:\Users\Teabagger\xeno3_shots\` to view them. The agent box can't read `A:\` directly.

---
## 9. Failed approaches, do not repeat
- Prewarming CW audio (moves the freeze, 1.6 s). Rejected.
- Rolling or permanent collision bridge, extreme-speed collision tests, improving the PF demo flight. Rejected (t84u/t85u).
- Hunting cracks in the mesher, welding or collider cooking. The cause was float transforms (C33).
- Site frame or walker as a child of the landscape (float precision).
- A runtime pit material with no textures (bright untextured patch). Use `PffPitGround.mat`.
- Captured-colour ground match (C42 `PffGroundCapture_v1`), replaced by the native PF port (C43).
- C49: calling `PF_Topology` before it is defined caused a pink shader. Reverted (`C49_revert_pink`). The voxel shader is at the 16-sampler D3D limit (C44), so reuse existing samplers.
- Raising specular or metallic for the Lunara "washed out" look. It was occlusion (C51).
- `-pff-digtest` on the default `PickSite` salt (night or underwater), on night-side Lunara, on underwater Alythar, and on the Alythar dry pick at S003 +90 m (tree canopy). If you need an automated dig-anywhere repro, pick open ground: also reject candidates where `SgtLandscapeStaticSpawner (Trees)` places trees (trees: minHeight 10 m, maxSlope 20°), or just reproduce with Anthony's walker steps.
- Repeating automated DigTest runs that already pass. They don't reproduce the walker regression. Reproduce the **walker** path instead.
- Long Play runs back to back while scenes are dirty. One hang needed a Unity restart (00:47 Dec 16).
- Repetitive diagnostics. Anthony wants the specific blocker plus options if stalled (Phase 4 plan item 13, t100u).

---
## 10. Project protection rules (all still in force)
- Work **only** in `A:\Xenoarch_PF`. Don't modify `A:\Xenoarch`, and don't use Anthony's other editor sessions.
- **No commits, merges, pushes, resets, checkout switches, stash operations, `--no-verify` or force pushes** without Anthony's explicit approval. Keep all edits uncommitted.
- Never modify `Assets/Plugins/CW` (Planet Forge and SGT), including audio import settings, or other third-party files. Reading for diagnosis is fine. Use project-owned adapters and shader copies.
- Never edit or remove `XenoGeoTextureImport.cs` without warning (about a 17-minute reimport).
- Leave PF demo scenes and Phase 2 `PFF_*` scenes untouched. Preserve `Builds\PFF` (Phase 2) and its results. Phase 3 builds go to `Builds\PFF3`.
- Back up every file before editing, with one patch per change in `A:\Xenoarch\_AgentBackups\zeno3_pf_phase3_20261215\` (`backups\`, `changes\`), each independently revertible.
- Never regenerate archaeological sites. Preserve site IDs, coordinates, body IDs, registries and caches (including Anthony's `anthony_*` caches and `AppData\LocalLow\...\PFF3Cache`). Don't move existing sites.
- Don't rewrite the voxel engine. Don't remove original terrain collision before the replacement is ready.
- Don't edit scripts while Play Mode runs. Never trigger anything that can raise a save modal while scenes are dirty. Don't save or discard Anthony's scene changes.
- No third-party downloads or purchases without approval. New UI must use UI Toolkit. Don't lower visual quality to hide inefficiency. No more performance work in Phase 3.
- Report Implemented / Compiled / Runtime-tested / Visually verified separately. Never claim visual success without evidence.
- If the PC drops offline, recheck and continue. If a problem looks stuck, send Anthony a report and pause until he says continue (he passes reports to Rook).
- Stop at the end of every phase and wait for approval. **Do not begin Phase 4 (Milestone 4A) until the regression is fixed and Anthony approves the Phase 3 checkpoint.**

---
## 11. Recommended starting point for the next agent
1. Read AGENTS.md and this file. Confirm the git state matches section 1 (read-only). Confirm `playing=False`.
2. Ask Anthony to reproduce once in the editor with the walker on sunlit open ground, Lunara first (no ocean, no trees). While he does, log per frame for about 5 s around his first and second click:
   - `PffDigClip.PfStatus` and the `_PffGround` value set in `LateUpdate`.
   - The slot index, version and `TracksAlteredColumns` for that patch.
   - Counts of altered and surface-changed columns in `_alt` and `_surf`, and of `sl.Dug` cells below the 6-cell threshold.
   - `PffPfSurface.Update` result and `_PfS*` slot publish.
   - Add this as **one diagnostic-only patch** with a backup. It tells suspects 2, 3 and 4 apart in a single run.
3. Fix only the confirmed cause, in project-owned code (`PffDigClip`, `PffPfSurface`, `PffWalker` or `VX_SeamMatch`), with a backup and patch. Keep C33, C38-C41, C43-C51, grass, sites and persistence unchanged.
4. Verify with the walker, dig and add, repeated strokes, on Lunara and Alythar, designated and dig-anywhere. Anthony confirms visually.
5. Update the Phase 3 completion report, propose a Git checkpoint (don't make it), and stop for approval. Only then start Phase 4 Milestone 4A, which reconnects the existing universe and reuses existing systems.
