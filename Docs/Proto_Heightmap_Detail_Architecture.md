# Planetary terrain-type generator, heightmap detail and water – architecture proposal

Status: **Phase A approved by Anthony (2026-12-14, before his Play Mode run) and implemented on Proto behind a master flag that is OFF by default** (Zeno3, 2026-12-14 ~01:05 EST; see section 11). With the flag off the height pipeline is bit-identical to before (verified by a before/after sampling comparison). Nothing in Phase A is Play-Mode tested or visually verified yet. All other phases remain proposals. Earlier revisions: proposal revised 2026-12-14 ~00:30 EST, Sol real-data section 3A ~00:45 EST. Previous versions are kept in `_AgentBackups/zeno3_material_overhaul_20261213/` (`.v1.md`–`.v4.md`) and `_AgentBackups/zeno3_phaseA_20261214/orig/`.

## 0. Scope

- **The Generator Studio's procedural pipeline.** The terrain-type generator is the procedural terrain pipeline of the Generator Studio (Planet and Moon Studio). It is for **Proto and every procedurally generated planet and moon outside the Sol system**. Proto is procedurally generated and is the first body to polish.
- **Sol bodies use the same profiles.** Sol planets and moons also use the profile system, loosely tied to each body's real character. Examples:
  - Io: volcanic sulfur, with greens and yellows, lava flows and sulfur plains.
  - Triton (Neptune's moon) and Pluto: icy, with cryovolcanoes (ice volcanoes), ice flats and rocky-ice terrain.
  - Neptune itself is a gas giant, so terrain applies to Triton, not Neptune.

  Each Sol body stays unchanged until it is deliberately migrated. Real-data base heights, such as Earth's NOAA ETOPO grid, stay authoritative.
- **Water and liquids** are covered in section 6.
- **Rendering stays the same.** It stays on the existing SGT sphere landscape with the project's `XA_LandscapeCloseUpDetail` terrain shader (and its DigClip copy for excavation). The terrain-type generator only adds height inside the shared height function. The shader reads the region map as a small baked texture (section 7). No renderer, mesh system or shader family is replaced.

## 1. Current height pipeline (what must be preserved)

- **Every SGT body** gets a macro `landscape.HeightTex` from `TonysMoonPlanetForgeBinder`:
  - Proto: `ProtoTexture` (512×256 R8, Perlin continents, disk-cached).
  - Tony's Moon / the Moon: `CachedHeight`.
  - Other bodies: `GeneratedBodyTexture`. This is procedural and seeded per body. Earth uses the NOAA ETOPO 2022 1° grid, mapped as `v = 0.55 + metres / 20000`. Io and Pluto get seeded volcanic cones (Io 18, Pluto 8). Europa, Ganymede and Enceladus get fracture lines, and Titan gets dune bands.
- **Proto only:** `ProtoGeographyFeature` adds the mountain range and mesa (`ProtoGeographyV1.AdditionalHeight`, version 5). It runs for visual vertices and SGT point queries.
- **Bodies other than Proto and Earth:** two `SgtLandscapeBiome` relief layers (hills 50 m / 3100 m tile, bumps 6 m / 337 m tile), scaled per body.
- **One authoritative query:** `SgtPlanetHeightSource` / `IPlanetHeightSource`. Consumers:
  - collision: `PlanetaryLocalCollider`
  - landing and pads: `LandingPad`, `TonysMoonLanding`
  - ship hull guard and camera guard: `SpaceShipPilot`
  - anchors and placement: `PlanetarySurfaceAnchor`, `PlacedWorldDirector`
  - `ShuttleFlight`
  - excavation: `VoxelPatchMoonDigField` / `VoxelPatchMoonRenderedHeights`
  - lidar: `VoxelPatchMoonLidarSubsurface`
  - scanning: `SurfaceScannerTool` raycasts physics colliders, so it follows the collider.
- **SGT accepts features only on direct children of the landscape.**

## 2. How the Generator Studio works today (read-only inspection)

- **Window:** `Assets/_Project/Scripts/Studio/Editor/PlanetMoonStudioWindow.cs`. The window's own comment calls it "A separate design workspace. Its illustrative preview does not modify game worlds."
  - It edits `PlanetCreatorSettings`: seed, radiusMeters, waterCoverage, continentalness, max/hill/mountain relief, clouds, fog, geologicalMaterial, polar/desert/forest/grass coverage, foliage.
  - Drafts (systems and bodies, each with its own `PlanetCreatorSettings`) are saved to `ProjectSettings/XenoarchPlanetStudioDrafts.json`.
  - "Publish drafts to game" writes a runtime manifest that is loaded in a new game session.
  - The window says: "Seed, size, orbit and broad terrain type are supported; water, detailed biomes and foliage are not connected yet."
  - The preview derives a sea level from `waterCoverage` as a quantile of sampled elevations. That is preview only.
- **Publishing:** `ProceduralGalaxy` (`Assets/_Project/Scripts/Runtime/Galaxy/ProceduralGalaxy.cs`) turns each published draft body into a `CelestialBodyDefinition` plus a `ProceduralPlanetRecipe`:
  - body seed = `settings.seed`
  - recipe keeps `creator = settings.Clone()`
  - planet type is inferred: Earthlike if forest > 0.25 or grass > 0.35; Ice if polar ice > 0.65; Desert if desert > 0.5; otherwise Rocky.
- **Auto-generated procedural systems** use `PickType(orbit, stellarClass)`. Types: Rocky, Desert, Ice, Barren, Volcanic, GasGiant, Earthlike.
- **Proto:** `ProtoB2130.Settings` (`ApplySavedLive`) loads `ProjectSettings/XenoarchProtoLiveSettings.json`. The Studio's "Proto materials and haze" section edits it live in Play Mode and **auto-saves** about 0.8 s after the last change.
- **Gap:** only Proto's terrain currently reads its creator settings at runtime (ProtoTexture, geography, materials). Published Studio bodies get a recipe, but their SGT height still comes from `GeneratedBodyTexture`. The terrain-type generator closes this gap: recipe + seed → profile → terrain.

## 3. Profiles, sub-profiles and body mapping

A new `PlanetTerrainSettings` sits next to `GeologicalMaterialSettings` inside `PlanetCreatorSettings`. It is asset-free; stamps are named. It holds:
- profile and sub-profile names
- terrain-type coverage weights
- per-type scales and limits
- stamp set
- liquid settings (section 6)
- `enabled` and `migrated` flags
- a `version`

Base profiles: **Rocky, Desert, Icy, Volcanic, Barren/airless-cratered**, plus **Earthlike** for Proto and vegetated procedural worlds. Sub-profiles override the palette, the terrain-type mix and the liquid type.

| Profile / sub-profile | Terrain types | Liquid | Material palette notes |
|---|---|---|---|
| Rocky (Earthlike) – Proto reference | plains, rolling hills, moderate valleys, plateaus/mesas with cliff bands, mountains, badlands | water | Genesis-derived sediment/scree/bedrock |
| Desert | dune fields, plains, mesas with cliffs, badlands, rocky hills | none or dry lakes | sand/ochre |
| **Volcanic-Sulfur** (Io) | sulfur plains, lava flows, volcanic cones and calderas (paterae), plateaus/mesas, mountains | lava (flows, lava lakes in calderas) | sulfur yellow/green plains; dark basalt flows; orange-red glowing vents |
| Volcanic (Venus-like) | lava plains, shield volcanoes, rift valleys, tessera highlands | none (or lava) | dark basalt, tan highlands |
| **Icy-Cryovolcanic** (Triton, Pluto) | ice flats (nitrogen/methane ice plains, e.g. Sputnik-like cellular plains), cryovolcanoes (broad low shields with central depressions), rocky-ice terrain, ridges/cantaloupe terrain (Triton), basins | none at surface; frozen nitrogen/methane plains as "solid liquid" | pale frost, pink-tan nitrogen ice, dark rocky ice |
| Icy (Europa, Ganymede, Enceladus, Callisto-like) | ice flats, fractured/ridged plains, cratered ice, chaos terrain | none (ice shell) | bright ice, darker fractures |
| Barren / airless-cratered (Moon, Mercury, Ceres, Vesta, Psyche) | cratered plains, crater fields, basins, highlands | none | grey regolith |
| Titan hybrid | dune fields, icy hills, lake basins | methane/ethane lakes | orange-brown organics, dark lake floors |

### Proposed mapping (nothing migrated)

| Body | Sub-profile | Notes from current code | Stays unchanged by |
|---|---|---|---|
| Proto (body.proto_b2130) | Rocky (Earthlike) | procedural; first polish target | until material baseline accepted |
| Procedural non-Sol bodies (Studio drafts, auto-generated systems) | from `ProceduralPlanetType` → profile | recipe seed + creator settings | terrain generator applies when its flag is on for that body (new bodies have no legacy output to preserve) |
| Io | Volcanic-Sulfur | code already paints sulfur yellow (0.91, 0.64, 0.23), pale sulfur (0.90, 0.83, 0.57), dark flows and red vents, and raises 18 cones | `migrated=false` |
| Venus | Volcanic | | `migrated=false` |
| Triton, Pluto | Icy-Cryovolcanic | code already adds frost and polar frost; Pluto has 8 cones (cryovolcano candidates) | `migrated=false` |
| Europa, Ganymede, Enceladus | Icy | code already carves fracture lines | `migrated=false` |
| Callisto | Icy / cratered | | `migrated=false` |
| Titan | Desert / Titan hybrid | code already adds dune bands | `migrated=false` |
| Moon, Tony's Moon, Mercury, Ceres, Vesta, Psyche | Barren / airless-cratered | Ceres already gets bright spots | `migrated=false` |
| Earth | – | NOAA ETOPO base stays authoritative | excluded from terrain changes unless approved |
| Neptune, Uranus, Saturn, Jupiter | gas giants | no terrain | n/a |

**Migration rule, per body:**
1. Store a fixed-direction height probe of the current surface, plus every site and landing area.
2. Enable `migrated` for that body only.
3. Compare: protected areas must be identical, and the rest within the approved tolerance.
4. Revert = `migrated=false`.

## 3A. Sol bodies: real-data-informed, gameplay-adjusted

Anthony (t23u): Sol bodies should take their surface conditions and surface types from real data sources, then add some fantasy, because the player has to land on them and dig. **Nothing has been downloaded.** Any download needs Anthony's approval.

### 3A.1 What is already in the project

- `Resources/PlanetData/Earth_ETOPO2022_1deg.bytes`: NOAA ETOPO 2022, CC0. Used as Earth's base height.
- `Resources/PlanetData/Sol/Io_Albedo.jpg`: USGS Astrogeology, Io Galileo SSI Global Color Merge Mosaic 1 km. Used as Io's close-up albedo (`BodyAlbedo`, binder lines 324–333).
- `Resources/PlanetData/Sol/Mercury_Albedo.jpg` and `Venus_Albedo.jpg`: Solar System Scope, **CC BY 4.0** (attribution required). Used as those bodies' albedo.
- Other Sol bodies use procedural colours (`GeneratedBodyTexture`).

### 3A.2 Candidate public sources (not downloaded)

| Body | Surface type / geology / colour | Elevation |
|---|---|---|
| Mercury | USGS global geologic map of Mercury; MESSENGER MDIS global mosaics (PDS / USGS) | MESSENGER stereo / MLA-derived DEMs (partial coverage) |
| Venus | USGS global geologic map; Magellan SAR mosaics (radar, not colour) | Magellan altimetry topography |
| Earth | NOAA; USGS land cover (optional) | NOAA ETOPO 2022 (already used) |
| Moon | USGS Unified Geologic Map of the Moon; LROC WAC global mosaic | LOLA DEM (e.g. SLDEM2015 with SELENE); Moon Trek layers |
| Mars | USGS global geologic map of Mars; Viking / MDIM and CTX mosaics | MOLA MEGDR global DEM; HiRISE DTMs (local, ~1 m); Mars Trek layers |
| Ceres, Vesta | Dawn mosaics and geologic maps (PDS / USGS) | Dawn stereo topography |
| Io | USGS Io Galileo SSI colour mosaic (already in project); USGS Io geologic map | limited (Galileo/Voyager stereo, partial) |
| Europa, Ganymede, Callisto | Galileo / Voyager mosaics; USGS geologic maps; Juno imagery (recent, partial) | limited stereo topography |
| Titan | Cassini ISS/VIMS mosaics; radar SAR; USGS Titan geologic map | limited (SAR topo, altimetry tracks) |
| Enceladus | Cassini mosaics; geologic map | Cassini stereo (partial) |
| Triton | Voyager 2 mosaics; USGS geologic map of Triton (if published) | very limited |
| Pluto | New Horizons LORRI/MVIC mosaics; geologic maps (published papers / USGS) | New Horizons stereo DEMs (encounter hemisphere) |

Moon Trek and Mars Trek (NASA) are viewers and layer catalogues over these same USGS/NASA datasets. They are a convenient way to pick layers, not separate data.

### 3A.3 How real data would drive each body

1. **Region-map bias from a low-res real map.** Instead of a purely seeded region map, a low-resolution real geologic-unit map, or a classified albedo/colour map (e.g. 512×256 or 1024×512), biases which terrain type appears where.
   - Example, Io: sulfur plains where the mosaic is yellow-green, dark lava flows and paterae where it is dark, mountains where mapped.
   - Example, Moon: mare vs highlands from albedo; craters from the geologic map or DEM.
   - Example, Pluto: ice flats where Sputnik Planitia is mapped, rocky-ice highlands elsewhere.
   - The seed still drives the procedural detail inside each region, so results stay deterministic.
2. **Profile weights from real coverage.** Measure the fraction of each geologic unit on the real map, then set the body's terrain-type coverage weights from it, adjusted for gameplay.
3. **Palette from real colour.** Sample the real colour mosaic per geologic unit to set the material palette (sediment/scree/bedrock/cap) for that body. Io's existing mosaic is a ready example.
4. **Elevation.** Where a global DEM exists (MOLA, LOLA/SLDEM, Magellan, ETOPO), it can be the body's base height, downsampled like Earth's ETOPO grid, and stays authoritative. Local high-res DTMs (HiRISE) are stamp sources, as in the heightmap section.
5. **Liquid type.** From real knowledge, adjusted: Earth water; Titan methane/ethane lakes; Io lava in flows and paterae; icy bodies none at the surface (frozen plains as solid ground).

### 3A.4 Where fantasy deliberately overrides reality

- **Solid, landable ground:** every body gets solid ground the ship can land on and the player can walk on, including bodies that are really liquid, slushy or loose. Examples: Titan lake shores, Io lava fields as cooled crust, icy plains.
- **Diggable layers:** excavation needs coherent strata and soil. Subsurface layering is invented per profile, styled on the real geology.
- **Gentler slopes near sites:** landing and dig areas are kept moderate and dry, even where real terrain is extreme.
- **Readable colour:** palettes are boosted in contrast and saturation so terrain types read clearly, especially on dark bodies.
- **Gameplay-safe temperatures and hazards:** no lethal heat, cold, radiation, pressure or corrosive atmosphere as a gameplay blocker. Hazards, if any, become visual flavour.
- **Scale:** relief is scaled to each body's game radius, as today.

### 3A.5 Licensing (checked 2026-12-14 where noted)

- **NASA:** the NASA Images and Media Usage Guidelines say NASA content, "images, audio, video, and media files used in the rendition of 3-dimensional models, such as texture maps and polygon data in any format", is "generally not subject to copyright in the United States". Third-party material is marked when copyrighted. Credit NASA. Applies to PDS data, Moon/Mars Trek layers, and mission imagery (MESSENGER, Magellan, LRO, MOLA, Galileo, Juno, Cassini, Dawn, Voyager, New Horizons), unless a product page says otherwise.
- **USGS:** works of the U.S. government are generally public domain. The USGS copyright page notes that some non-USGS images on its sites are copyrighted and marked, and asks for credit. Check each Astrogeology product page for third-party content.
- **NOAA:** ETOPO 2022 is CC0, as recorded in SOURCES.md.
- **Solar System Scope** (already used for Mercury and Venus): CC BY 4.0, attribution required. This is not a public-domain source.
- **Record-keeping:** every downloaded dataset gets an entry in SOURCES.md with URL, date, licence and processing, as done for ETOPO and Io.

## 4. From seed + profile to terrain (new procedural body)

1. The Studio draft stores seed + `PlanetCreatorSettings` (with `PlanetTerrainSettings`).
2. On publish, `ProceduralGalaxy` creates the body and recipe. The recipe keeps the creator settings, including the terrain profile.
3. At close-up build, the binder picks the profile: explicit profile if set, otherwise mapped from `ProceduralPlanetType`. The terrain types run after the mountain feature and before landing-pad flattening. **Ordering (resolved in Phase A):** SGT collects features with `GetComponentsInChildren` (SgtLandscape.cs, line ~717), and Unity does not document that order as stable, so the terrain types are **not** a separate SGT child: they are evaluated inside `ProtoGeographyFeature`'s own job right after the mountain height, which makes the order deterministic. The runtime pad flatten (`SgtLandscapeFlatten`, created later as a sibling) still runs after it, and every consumer uses the same SGT feature list.
4. The feature derives all noise streams from the body seed with stable hashes per stage (region map, each terrain type, stamps, liquids), so the same seed and profile always give the same terrain.
5. Output = base macro height (existing) + Σ type weight × (macro shaping + meso stamps + micro detail) × land mask × protection mask.

### 4.1 Generator Studio controls (proposed)

- **Profile picker** (base profile) and **sub-profile picker** (for example Volcanic-Sulfur, Icy-Cryovolcanic).
- **Terrain-type weight sliders** per profile, shown as targets, like today's biome sliders.
- **Per-type limits:** valley depth, hill amplitude, plateau height, cliff steps and angle, stamp amplitude.
- **Liquid controls:** liquid type, coverage or sea level, lake enable, shoreline width (section 6).
- **Seed** with "Randomize seed", as today.
- **Preview:** extend the concept preview to show the region map colours and the liquid level. It stays illustrative until the preview is wired to the real generator.
- **Saving:** Anthony prefers auto-save. Draft edits auto-save to the drafts JSON after a short debounce, the same way the Proto live settings do. Publishing stays an explicit button, because it changes what a new session loads.
- **Live tuning:** for the body currently visited in Play Mode, expose the profile and weights as live values like the Proto live section. Changes rebuild the close-up. This is a later step, and only after the baseline is stable, because a rebuild is expensive.

## 5. Region map, recipes, stamps, cliffs

These sections are unchanged from the previous revision, summarised here.

- **Region map:** jittered-point cells at 3 scales, warped, seeded by body seed and direction. Terrain types are assigned by coverage weights, biased by elevation, latitude and the land/sea mask. Neighbours blend with C1 falloffs.
- **Per-type recipes:** each type combines procedural macro shaping, a meso heightmap stamp and micro detail.
  - Plains/basins, rolling hills.
  - Moderate valleys: clamped depth.
  - Plateaus/mesas: terraced cliff bands.
  - Mountains: ProtoGeographyV1 on Proto.
  - Badlands.
  - Volcanoes and flows. **Cryovolcanoes** are broad, low shields (a few tens of metres) with shallow central depressions and flow lobes of ice.
  - **Ice flats** are very low-amplitude cellular plains.
  - **Rocky-ice terrain** mixes Icy and Barren stamp sets.
  - Craters: the existing bowl/rim recipe, region-weighted.
- **Stamps:** tileable stamps only. Creepy Cat Mars is tileable; the Creepy Cat Moon is not. Hex-cell blending with random rotation, mirror and offset, and a variance-preserving blend. Stamps are high-passed offline.
- **Sculpted stamps:** Unity Terrain → Export Raw (16-bit LE), registered through a Studio tool into `Resources/HeightDetail/`. Optional authored region masks.
- **Cliffs:** terrace steps tied to `strataSpacingMeters` (default 6 m). Material slope rules paint cliff rock from 28.37° to 31.94°, and always above 45°.
- **Determinism, protection, LOD, persistence:** as before.
  - Protection radii around dig sites, landing pads and spawn give bit-identical heights inside.
  - LOD prefiltering is an open question.
  - Future persistent digs store `terrainGeneratorVersion`.

## 6. Water and liquids

### 6.1 Current setup (inspected read-only)

- **Water shell:** `ProtoCloudShell.AttachWater` (`Assets/_Project/Scripts/Runtime/Space/ProtoCloudShell.cs`, lines 45–74) creates a "Proto water shell". It is a sphere mesh (`SpacePlanetMesh.Get(192)`) with a runtime **URP Unlit transparent** material: colour (0.025, 0.22, 0.36, 0.64), cull off so it is visible from below, no shadows. Its comment: "Temporary sea-level visual only. Landing and collision continue to use the terrain height source."
- **Where it is attached:** `TonysMoonPlanetForgeBinder` lines 173–182.
  - Proto: radius + `maxReliefMeters × 0.05` = 10,000 + 31 m, since Proto's `radiusMeters` is 10,000.
  - Earth: radius + macro relief × 0.05.
  - No other body gets a water shell.
- **Sea level in height units:** SGT uses `HeightMidpoint = 0.5` and `HeightRange = maxReliefMeters` (620 m for Proto). So +31 m corresponds to height-texture value **0.55**.
  - Proto's baked colour paints ocean blue where v < 0.55 (binder line 543).
  - Earth's colour paints ocean where v < 0.55 (line 441).
  - The dry-site check `TonysMoonWorld.TryBodyDryDirection` treats texture value **≤ 0.56** as not dry, over a 3×3 footprint of 25 m spacing (lines 163–185).
  - `ProtoGeographyV1.AdditionalHeight` never raises submerged terrain: its land mask is `smoothstep(relief × 0.05, relief × 0.085, baseHeight)`, i.e. 31–52.7 m above the base radius for Proto.
- **Not used:** SGT's own ocean (`SgtOcean`, `SgtLandscapeOcean` in `Assets/Plugins/CW`) is not referenced anywhere under `Assets/_Project`. The terrain shader's `_SGT_OCEAN_FADE` is off by default, and no project script enables it.
- **waterCoverage:** `PlanetCreatorSettings.waterCoverage` (Proto 0.75) only drives the Studio preview. The Studio says water is "not connected yet". The runtime sea level is the fixed +5 % of relief above.
- **Underwater:** there is no swimming or underwater system. The shell is drawn two-sided because "the player can descend below sea level".

### 6.2 Proposal

- **Decisions (Anthony, t24u):** sea level stays **fixed** (radius + 5 % of relief, height-texture 0.55). The **terrain dictates** where oceans, lakes and rivers form. A simple URP water shader with waves is **approved** for the water phase (not implemented yet).
- **Per-profile liquid settings** in `PlanetTerrainSettings`:
  - `liquidType`: None, Water, Methane/Ethane, Lava, Ice sheet (solid).
  - Sea level: **fixed**, today's +0.05 × relief. The Studio `waterCoverage` slider does not drive it.
  - Liquid colour, opacity, shoreline width, lake enable, minimum lake depth, river enable.
- **Hydrology grid (deterministic, computed once per body at load):**
  - Sample the **final terrain height** (base + geography + terrain types + stamps, with the detail feature enabled) on a fixed equirectangular grid in body-fixed coordinates, for example 2048×1024 (about 30 m per cell on Proto).
  - The grid is derived only from seed + profile + version, so it is identical every session and for every consumer.
  - It is stored in memory only, keyed by body id + terrain version. Nothing new is saved to disk.
- **Oceans:** every grid cell below the fixed sea level that is connected (8-neighbour flood fill) to the main sea becomes ocean. Below-sea-level depressions that are *not* connected are treated as lakes below sea level only if they are enclosed; otherwise they join the ocean. The existing water shell at the fixed level draws all ocean.
- **Lakes:** basins and crater floors above sea level are filled with a deterministic priority-flood:
  1. Start from the ocean cells and the grid border, push them into a min-heap keyed by height.
  2. Pop the lowest cell, visit neighbours, and set each neighbour's fill level to max(its height, the current fill level).
  3. A cell whose fill level exceeds its terrain height by more than the minimum lake depth belongs to a lake. Its lake surface is the fill (spill) level.
  - Ties are broken by cell index, so the result does not depend on processing order.
  - Lakes are drawn as local surface patches at their spill level: a spherical cap clipped to the lake mask, using the same water shader.
- **Rivers:**
  - Flow direction per cell: steepest descent on the filled surface (D8), so water crosses flats toward the spill.
  - Flow accumulation: process cells from high to low, adding each cell's upstream count to its downhill neighbour.
  - Cells above an accumulation threshold, on land above sea level and outside lakes, become river cells. The threshold is per profile.
  - Rivers follow valley floors down to a lake or the ocean. Channel carving is optional and small (for example up to 2–4 m), applied inside the shared height function so it stays consistent; otherwise rivers are visual only on top of the valley floor.
  - River surfaces are ribbon meshes along the flow path, slightly above the bed, using the same water shader with flow-direction UVs.
- **Consistency with the shared height pipeline:**
  - Hydrology is computed from the same height function that rendering, collision, landing, scanning and excavation use. It never feeds back into heights, except optional small river carving, which is part of that function.
  - A **water mask** (ocean / lake / river + surface level per cell) is exposed through a query, e.g. `TryGetWaterSurface(direction, out level, out kind)`.
  - Collision, landing and dig sites consult the water mask: landing pads and dig sites are refused or relocated where the mask says water, and the scanner can report water.
  - Protected sites stay dry: protection radii exclude lake fill and river paths as well as terrain changes. Existing dry-site logic (texture > 0.56 over the footprint) is kept, and a site is also rejected if it lies in a lake or river cell.
  - LOD: the water mask is grid-based and independent of terrain LOD.

### 6.3 Simple URP water shader with waves (approved for the water phase; not implemented)

- **Use:** the existing ocean sphere shell, lake cap patches and river ribbons. One shader, material settings per liquid type.
- **Waves (vertex):** 3–4 summed Gerstner or sine waves in the body-fixed tangent frame, with small amplitudes (about 0.05–0.3 m) and wavelengths of a few metres to tens of metres. Wave displacement fades with distance and on rivers is aligned with flow.
- **Normals:** analytic wave normals (derivative of the same wave sum) in the fragment stage, plus one scrolling normal-map detail layer for small ripples.
- **Depth tint:** scene depth vs. water depth from `_CameraDepthTexture`: shallow water lighter and more transparent, deep water darker and more opaque. Shoreline foam where depth is small.
- **Fresnel:** Schlick fresnel blending toward a reflection colour (sky/ambient tint, optional reflection probe), so grazing views look reflective.
- **Transparency:** alpha blend, depth write off, rendered after opaque terrain.
- **Cost (estimate):**
  - vertex: ~40–80 ALU for waves
  - fragment: ~60–120 ALU, 1–2 texture samples (depth, ripple normal), no extra render passes
  - sphere shell: 192-segment mesh as today, optionally subdivided near the camera later
  - lakes and rivers add a few small meshes per visible area
- **Liquids other than water:** lava = opaque dark crust with emissive cracks, slow or no waves; methane = dark, more reflective, smaller waves; ice sheet = no liquid surface.


## 7. Rendering confirmation

- Terrain rendering stays on the **SGT sphere landscape** with **`Xenoarch/Landscape Close-Up Detail`** (and the DigClip copy during excavation).
- The region map is baked once per body at load into a small equirectangular texture (e.g. 512×256). The shader samples it by direction to bias material layers and palettes per terrain type.
- Water stays a spherical shell.
- Nothing replaces SGT or the terrain shader.

## 8. Costs

- **Measured earlier (editor Mono, not Burst):** bilinear stamp 98–100 ns/sample; bicubic 321–325 ns; existing `ProtoGeographyV1.AdditionalHeight` 8,748 ns/sample; 8 MB per 2048² 16-bit stamp; 32 MB per 4096².
- **Region map (standalone C# .NET 9 JIT benchmark, `_AgentBackups/.../regionbench`):** 2,496–2,516 ns/sample, about 29 % of the geography cost (different runtimes, order of magnitude only).
- **Land/sea mask:** one compare/smoothstep per sample, negligible.
- **Lakes (later):** offline basin analysis per body at load; to be measured.
- **Full stack:** ≈ +4–6 µs per sample before Burst, to be confirmed with `[PlanetPerf]` during implementation.

## 9. Phased rollout (separate commits and flags)

Order decided by Anthony (t24u): **procedural (PCG) bodies first**, starting with Proto, then all procedural non-Sol bodies. **Sol bodies get only a quick themed pass afterward.**

- **Phase 0 – material baseline:** Anthony's Play Mode run.
- **Phase 1 (= Phase A) – Proto, region map + moderate procedural types:** plains and basins, rolling hills, moderate valleys, plateaus with cliff bands, eroded badlands. Craters are not in this batch. Uses the fixed sea level as a hard guard. Disabled by default. **Approved 2026-12-14 and implemented behind the flag (section 11); awaiting Anthony's Play Mode check.**
- **Phase 2 – Proto, heightmap stamps:** Creepy Cat Mars first; hex blending; LOD prefilter.
- **Phase 3 – Proto, sculpted stamps and authored masks:** Studio registration tool (if wanted).
- **Phase 4 – water phase (Proto):**
  - hydrology grid: oceans below the fixed level, priority-flood lakes, flow-accumulation rivers
  - water mask query for collision, landing, dig sites and scanning; protected sites stay dry
  - shoreline/beach shaping and beach material
  - approved simple URP water shader with waves on the ocean shell, lake patches and river ribbons
  - Studio liquid controls
- **Phase 5 – procedural non-Sol bodies:** connect published Studio bodies and auto-generated systems to the generator (terrain types, stamps, water) through seed + profile.
- **Phase 6 – Sol bodies, quick themed pass:** assign profile/sub-profile, palette and liquid type from known characteristics (e.g. Io Volcanic-Sulfur, Triton/Pluto Icy-Cryovolcanic). No deep real-data integration; real-data maps only where already in the project. Each body keeps its `migrated` switch and before/after probe.
- **Revert:** each phase by flag or commit, independent of the material overhaul.

## 10. Decisions and open questions

### Resolved (Anthony, t24u)
- **5. Sea level:** keep the fixed level (radius + 5 % of relief, 0.55 threshold). Not driven by the water coverage slider.
- **6. Water look:** approved – a simple URP water shader with waves on the existing sphere shell, plus lake and river surfaces (spec in 6.3). Not implemented yet.
- **7. Lakes and rivers:** wanted, in the water phase. The terrain dictates where oceans, lakes and rivers form.
- **8. Order:** procedural (PCG) bodies first, starting with Proto, then procedural non-Sol bodies; Sol bodies get a quick themed pass afterward.

### Resolved (Anthony, 2026-12-14: Phase A approved before his Play Mode run)
- **1. First terrain types on Proto:** plains and basins, rolling hills, moderate valleys, plateaus with cliff bands, eroded badlands. **Craters are not in the first batch.**
- **2. Moderate limits (code defaults):** valleys 15–40 m deep; hills 10–30 m; plateaus 40–90 m with 1–3 cliff steps; step height in multiples of the strata spacing (6 m); cliff risers 45–65°.
- The new height feature runs after Proto's mountain feature and before pad flattening, inside the shared authoritative height pipeline. Base height, the fixed sea level and the 0.55 threshold never change. Protected zones (dig/archaeology sites, landing pads, spawn) get zero change. A master flag, off by default, keeps today's output bit-identical.

### Still open
3. Proto mountains: keep the current shape, or apply the rounded-ridge fix in Phase 1.
4. Authored region masks, or purely procedural regions.
9. Stamp sources beyond Creepy Cat Mars (USGS 3DEP, NOAA CUDEM, HiRISE).
10. Which Sol data to use for the quick pass: only what is already in the project (Io mosaic, Mercury/Venus maps, Earth ETOPO), or allow a few small downloads (needs approval).

## 11. Phase A implementation (Proto, 2026-12-14)

Approved by Anthony on 2026-12-14, before his Play Mode run. Implemented by Zeno3 on `experimental/hybrid-voxel-excavation`, **not committed**, and kept separate from the material overhaul (see "Files" below). **Compiled; not Play-Mode tested; not visually verified.**

### What it does
- **Region map:** a deterministic soft-Voronoi map over the whole sphere. Jittered cells (default 1,800 m) have warped borders, and each cell gets one of the five types by the type weights. It depends only on the body seed, the unit direction and the settings, with no textures or state. Neighbouring regions blend with exponential weights over about 20 % of a region (about 360 m). A window fade keeps the blend continuous.
- **Types and shaping (moderate code defaults):**
  - plains and basins: shallow basins up to 12 m
  - rolling hills: 10–30 m, 450 m wavelength
  - moderate valleys: 15–40 m deep, 220 m wide; walls about 1.5 × depth / half-width (≤ about 30°)
  - plateaus with cliff bands: 40–90 m, 1–3 steps, each step a multiple of 6 m (strata spacing); risers 45–65°, placed on contour lines using the local field gradient (chain rule through the domain warp)
  - eroded badlands: up to 18 m of rounded ridged gullies with soft 6 m strata benches
  - each cell also varies its own amplitude, step count, cliff angle and bench spacing
- **Guards, in order:**
  1. land mask on the macro base height, the same as ProtoGeographyV1 (31–52.7 m above the base radius)
  2. no change where the current height is below the fixed sea level (radius + 5 % of relief = 31 m on Proto)
  3. protected sites: exactly zero inside the radius (default 150 m), smoothstep falloff beyond it (default 200 m)
  4. raising is capped by the existing altitude ceiling
  5. lowering is soft-clamped so land stays at least 1 m above sea level
- **Pipeline:** `ProtoGeographyFeature` runs `GeographyTypesJob`, which applies the mountain height (the same expression as before) and then `ProtoTerrainTypesV1.Delta`. With the flag off it runs the original `GeographyJob` unchanged. SGT runs this feature for every visual vertex and for `SgtPlanetHeightSource` point queries, so rendering, collision (`PlanetaryLocalCollider`), landing, the hull and camera guards, anchors, excavation and lidar all read one function.
- **Protected sites:** every Proto site in `ExplorationService.SitesOnBody`, resolved the way the HUD and landing resolve it: authored lat/lon, otherwise `TonysMoonWorld.TryProtoDryDirection`. The lookup is read-only; no site is moved or regenerated. Proto has no fixed surface spawn point: the player arrives by landing. Landing pads are runtime `SgtLandscapeFlatten` features placed after this one, so the pad flattens whatever terrain is under it.
- **Settings and Studio:** `PlanetTerrainTypeSettings` (`PlanetCreatorSettings.terrainTypes`) is saved with the Proto live values in `ProjectSettings/XenoarchProtoLiveSettings.json`. Older files have no `terrain` block, so JsonUtility keeps the code defaults (off), and Anthony's tuned material and haze values are untouched. The controls are in Planet and Moon Studio → Proto section → "Terrain types (Phase A height generator)".

### Verification (editor, probe `Assets/_Project/Scripts/Editor/Zeno3PhaseATemp`, temporary)
- **Method:** the probe drives the real `ProtoGeographyFeature.ScheduleCpu` (the SGT feature path) over 290,000 directions: 200,000 random plus a 300×300 grid at 6 m around the mountain range. It uses base heights from Proto's height texture.
- **Bit-identical (flag off):** the snapshot taken before any Phase A edit vs. after, with the flag off: **0 of 290,000 samples differ bitwise.**
- **Flag on:**
  - Two runs: 0 samples differ (deterministic).
  - Underwater samples raised: 0. Land pushed below sea level: 0.
  - Samples within 150 m of a synthetic protected site: 3,947, with 0 bit-different.
  - Land-sample change percentiles (1 / 50 / 99 %): −21.3 / +0.3 / +45 m; range −28.6 to +72.0 m.
  - Plateau test grid (3 m): risers mostly 40–70°, max 74°.
- **Cost (Burst, editor, single IJob):** flag off 98–100 ns/sample. Flag on 492–494 ns/sample averaged over the mixed set, where ocean and protected samples exit early. That is about +1.1 µs per land sample.

### Deferred (not in this change)
- **Material tie-in** (small baked region texture biasing the material layers per type): deferred. It needs a new shader uniform and texture in the shared geological include, which belongs to the material overhaul and would couple the two changes.
- **Orbit far mesh** (`ProtoFarMesh`, 96-segment orbital impostor): unchanged. Evaluating the types there in managed code would add a load hitch, and the close-up SGT landscape is the authoritative render surface.
- **Hydrology / water mask:** water phase.
- **Craters:** a later batch.
