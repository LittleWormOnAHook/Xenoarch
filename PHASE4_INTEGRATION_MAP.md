# PHASE 4 INTEGRATION MAP (Xenoarch_PF)

Written 2026-12-16 at the end of Phase 3. This is a starting reference, not an audit. Read A:\Xenoarch_PF\AGENTS.md first ("Reference first. Compare second. Adapt third. Test fourth.").
Reference project: A:\Xenoarch (protected, read-only). Integration project: A:\Xenoarch_PF, branch experimental/pf-foundation.
Phase 4 has NOT started. Don't start it until Anthony approves the Phase 3 checkpoint.

## Where things stand after Phase 3
- In the PF scenes (Assets/_Project/Experimental/PFFoundation/Scenes/PFF3_*), XenoarchBootGate.Allow() returns false, so none of Xenoarch's auto-spawned systems run. Ship, HUD, tools, saves, music and the rest are all suppressed. Every caller is a one-line gate in the original bootstrappers.
- Phase 3 test scaffolding stands in for real systems. The Pff* flight and walker components are not to be improved (PHASE3_HANDOFF.md, section 4):
  - PffFlight, PffGroundedFlight and PffFastArrival: descent and flight.
  - PffWalker: player and dig input.
  - PffSiteManager, PffSiteCache and PffVoxelSite: excavation sites, the voxel patch, and per-site save files (.xps under persistentDataPath/PFF3Cache).
- Planet Forge owns terrain, LOD, native collision, atmosphere, weather, ocean, surface materials, biomes, vegetation and native openings. Xenoarch owns everything listed below. Connect the two with adapters. Don't replace working Xenoarch systems.
- Phase 4's general approach: lift the boot gate for one system at a time, behind an adapter, in a PFF3 scene. Each system gets its own acceptance check.

## Systems
Original file locations are under A:\Xenoarch\Assets\_Project\Scripts\Runtime unless stated otherwise. The "Protections to keep" entries are checks to make against the original code before adapting. They have not yet been verified one by one.

### 1. Universe / solar system
- Original: Galaxy/ProceduralGalaxy.cs, GalaxyDefinition(s).cs, ShipTravel.cs, ExplorationService.cs (ShuttleMissionState), ProceduralArtifactPools.cs.
- PF needs: a mapping from each Xenoarch planet/moon to a PF planet (body name, radius, preset). PffSiteCache already keys terrain as body|radius|preset.
- Adapter: galaxy body to PF planet descriptor. Planets load and unload when the ship arrives and leaves.
- Missing: there is no link yet. PF scenes are standalone, one planet each.
- Acceptance: selecting a body in the original universe flow loads the matching PF planet. The same seed always gives the same planet and the same designated site list.

### 2. Spacecraft / flight
- Original: Space/SpaceFlightDirector.cs, SpaceShipPilot.cs, ShuttleFlight.cs, SpaceFlightHud*.cs, SpaceShipIntegrity.cs, Ship/ShipSeatedFlightMode.cs, and the Ship/* interior.
- Protections to keep: input/tool activation, floating origin (Space/SpaceFloatingOrigin.cs), and the HUD altitude (AGL) readout source.
- PF needs: altitude above PF terrain (PffNav.SurfaceR or SGT sampling), double-precision positioning (the Phase 3 C33 fix), and atmosphere/cloud entry under PF.
- Adapter: a terrain height/AGL provider backed by PF. Floating origin must stay consistent with the PF landscape transform.
- Acceptance: fly the original ship from orbit to low altitude over a PF planet with a correct AGL readout and no jitter.

### 3. Approach / landing / takeoff
- Original: Space/TonysMoonApproach.cs, TonysMoonLanding.cs, LandingHeightZone.cs, Ship/ShipLanding.cs, Exploration/LandingZone*.cs, Space/SeamlessSurface.cs.
- PF needs: collision must be ready at the landing point before touchdown. Phase 3 measured this; PffCollisionBridge and fast-arrival results are in PHASE3.md section 2. Landing zones must also sit on PF terrain.
- Adapter: landing-zone placement and touchdown raycasts against PF native collision and the bridge.
- Acceptance: landing at 300 and 1,000 m/s approach speeds never puts the ship below the surface. Takeoff works.

### 4. FTL
- Original: Ship/ShipFtlSequence.cs, CockpitFtlDisplays.cs, Space/SpaceFtlPilotJump.cs, FtlEngageBoom.cs, UI/FtlEngageHud.cs.
- PF needs: unload the planet before or during a jump and load the destination planet. No hitch is allowed (PffAudioPrewarm already covers the first-weather audio decode stall).
- Acceptance: a jump between two PF planets with no main-thread stall above the existing budget.

### 5. Player
- Original: Player/FirstPersonController.cs, PlayerBody.cs, FirstPersonArms.cs, PlayerSpawnPoint.cs, IPlayerRig.cs, Footsteps/*.
- PF needs: radial gravity on a sphere, grounding on PF native collision and on the voxel patch, and a safe collision handoff between the two (Phase 3 protection).
- Adapter: replace PffWalker with the real controller (PHASE3_HANDOFF.md, section 4).
- Acceptance: walk on and around a dig patch without falling through. Footsteps follow the PF ground type.

### 6. Rover
- Original: Vehicles/RoverVehicle*.cs, RoverDirector.cs, RoverTerrainHeightSources.cs, World/RoverTerrainCorridors.cs, UI/RoverHud.cs.
- PF needs: RoverTerrainHeightSources must read PF height. The rover must also physically drive on PF collision chunks as they stream in.
- Acceptance: drive a few kilometres on a PF planet with no fall-through or snagging on collider seams.

### 7. Excavation tools
- Original: Excavation/DigTool*.cs, ExcavationService.cs, ExcavationDirector.cs, ExcavationSite.cs, ExcavationGrid.cs, DigAimRing.cs, DepthProbeTool.cs, PlayerToolsBootstrap.cs, Sonic/*, UI/ToolWheelHud.cs, plus Integrations/Digger/*.
- Protections to keep: one operation per click, stroke timing for continuous use, cooldowns, async sequencing, and material preservation.
- PF side today: PffSiteManager.Stroke, PffVoxelSite, PffNativeCut (only cut native collision when an opening changes), PffDigClip (4 shader slots), and dig-patch spacing (C65, 42 m).
- Adapter: route DigTool strokes into PffSiteManager / VoxelPatch.
- Rule from AGENTS.md: do not expand dig-anywhere. Designated sites remain primary.
- Acceptance: every original tool works inside a PF site with the original feel, and native collision is not re-cut on every stroke.

### 8. LiDAR / scanning
- Original: Excavation/Lidar/LidarScan.cs, LidarSubsurface.cs, LidarPois.cs, LidarViewer.cs, Exploration/SurfaceScannerTool.cs, ScanTriangulation.cs, Ship/OrbitalScannerTerminal.cs.
- PF needs: scans must hit PF terrain and the voxel patch, and the subsurface view must read the voxel/geology data of the PF site.
- Acceptance: a scan near a designated PF site shows its POIs and buried artifacts.

### 9. Inventory / equipment
- Original: Inventory/InventoryModel.cs, UI/InventoryWindow.cs, Player/HeldTool*.cs, Ship/ShipHold.cs.
- PF needs: none expected beyond lifting the gate. Check the UI bootstraps (UIResolutionGuard, GameMenus) in PF scenes.
- Acceptance: the inventory opens and held tools display in a PF scene.

### 10. Artifacts / resources
- Original: Artifacts/*.cs (ArtifactService, ArtifactRecoveryService, ArtifactPuzzleService), Excavation/BuriedArtifact.cs, Materials/Resource*.cs.
- PF side today: artifact recovery was verified in Phase 3 (AGENTS.md "Protect completed Phase 3 work").
- Adapter: buried-artifact placement driven by the PF site seed and geology.
- Acceptance: dig up an artifact in a PF site, it reaches the inventory, and it stays recovered after save and reload.

### 11. Missions
- Original: Galaxy/ExplorationService.cs (ShuttleMissionState), Artifacts/ArtifactService.cs (ResearchJob), Materials/MaterialsService.cs (RefinerJob). No separate mission system was found by file name; confirm in the original before adding anything.
- Acceptance: an existing mission/job flow runs end to end with a PF planet as its target.

### 12. Economy / progression
- Original: Economy/EconomyService.cs, EconomySettings.cs, Artifacts/ArtifactProgression.cs, Crafting/CraftingProgress.cs.
- PF needs: none expected (no terrain coupling). Lift the gate and check.
- Acceptance: selling or researching a PF-recovered artifact updates the economy and progression the same way as in the original.

### 13. Save data / persistence
- Original: Save/SaveService.cs, SaveData.cs, SaveStorage.cs, World/WorldPersistence.cs, UI/SaveThumbnails.cs.
- PF side today: PffSiteCache keeps designated-site registries (sites_<body>.json) and per-site .xps files. Saves happen before resources are released.
- Gaps:
  - Dig-anywhere patches only reload when the same quantised id (to 1 m) is dug again.
  - Old DA saves near the landing point are not considered by the C65 spacing check.
- Adapter: link the PF site cache into the Xenoarch save slot (slot-scoped cache root, stable ids).
- Acceptance: excavation, artifacts and the player position survive a save/load and a restart, per save slot.

## Order
The order is not set by Anthony. Proposed only: 1, 2, 3, then 5 and 7 (player and tools), then 13, then the rest. Anthony decides.
