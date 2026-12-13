# Planet and moon graph — working draft

Updated 13 December 2026. This is a snapshot of the current project and its intended art direction, not a Play Mode certification. Diameters are approximate in-game values; solid-body scale uses Proto's 20 km diameter as the reference for Earth's Moon. Ceti retains its own configurable radius. Body coordinates and source astronomy values are separate from this gameplay scale.

Latest texture pass: Mercury and Venus use individually sourced global color maps, Io uses a reduced USGS color mosaic, and the remaining worlds use their existing dedicated Earth/Moon/Mars sources or body-seeded procedural maps. Io has procedural volcanic relief; Pluto has a separate icy terrain treatment. See `SOURCES.md` for provenance. This is a first pass: orbital-to-surface appearance, texture alignment, normal detail and anti-tiling need Play Mode review. The requested close-up crossfade and post-sublight screen flicker remain unresolved.

```text
GALAXY
├─ SOL — Sun
│  ├─ Mercury — cratered grey rock [P]
│  ├─ Venus — warm, rocky / volcanic [P]
│  ├─ Earth — NOAA land and ocean relief; generated land colours [N]
│  │  └─ Moon — existing Moon globe, regolith and rock [A]
│  ├─ Mars — existing Mars globe, regolith and rock [A/P]
│  ├─ Asteroid belt
│  │  ├─ Ceres — dark rock [P]
│  │  ├─ Vesta — basalt-like rock [P]
│  │  └─ 16 Psyche — dark metallic-looking rock [P]
│  ├─ Jupiter — gas giant; no landing surface
│  │  ├─ Io — sulfur-coloured volcanic terrain [P]
│  │  ├─ Europa — pale ice with procedural fracture markings [P]
│  │  ├─ Ganymede — grey-brown rock and ice [P]
│  │  └─ Callisto — dark rock and ice [P]
│  ├─ Saturn — gas giant; no landing surface
│  │  ├─ Titan — ochre terrain and orange haze [P]
│  │  └─ Enceladus — pale ice with procedural fracture markings [P]
│  ├─ Uranus — ice giant; no landing surface
│  │  └─ Miranda — pale rock and ice [P]
│  ├─ Neptune — ice giant; no landing surface
│  │  └─ Triton — pale frozen terrain [P]
│  ├─ Pluto — brown and pale polar terrain [P]
│  └─ Ceti Beta Moon — seeded color and ground detail; existing terrain height [A/P]
├─ PRAXUS — Praxus star
│  └─ Proto B2130 — seeded Earth-like prototype [P]
├─ PROXIMA CENTAURI — d, b, c [P]
├─ BARNARD'S STAR — d, b, c, e [P]
├─ EPSILON ERIDANI — b (AEgir), c [P where landable]
├─ ALPHA CENTAURI — generated bodies [P]
├─ TAU CETI — generated bodies [P]
├─ SIRIUS — generated bodies [P]
└─ UNCHARTED SYSTEMS — seed-generated bodies [P]
```

**Key:** [N] NOAA-derived coarse elevation with procedural rendering; [A] existing authored globe/ground maps; [P] seeded procedural colour, height or detail; [A/P] mixes existing maps and procedural terrain. For Solar System bodies other than Earth, the Moon and Mars, the body-specific appearance is a **provisional artistic approximation**, not measured topography. Converted bodies now use body-seeded crater relief, with lower relief and fewer craters for icy Europa, Enceladus and Titan; Ceti and Earth's Moon keep the existing relief. Proto's moon-derived close-detail material is still a placeholder. Near-field detail blends fine and broader layers; visible repetition, seams, collision and transitions need Play Mode inspection.

## Solid-body specifications

Atmosphere entries describe the **intended appearance**; shell and entry effects do not establish physically accurate composition, weather, volumetric fog or breathability. "Trace" includes airless or nearly airless worlds where any haze is a visual choice.

| Body | Approx. game diameter | Present texture / height source | Atmosphere look to review |
| --- | ---: | --- | --- |
| Mercury | 28.1 km | Sourced global color; seeded ground detail and height [A/P] | Trace |
| Venus | 69.7 km | Sourced global color; seeded ground detail and height [A/P] | Dense yellow-orange |
| Earth | 73.3 km | NOAA ETOPO 2022 one-degree sampled elevation and bathymetry; generated colour and detail [N/P] | Blue; prototype clouds and water shell |
| Moon | 20.0 km | Existing Moon globe, ground albedo and normals; existing height/relief [A/P] | Trace |
| Mars | 39.0 km | Existing Mars globe, regolith and rock albedo/normals; generated macro height [A/P] | Thin dusty red-orange |
| Ceres | 5.4 km | Seeded dark rocky detail [P] | Trace |
| Vesta | 3.0 km | Seeded grey-brown rocky detail [P] | Trace |
| 16 Psyche | 1.3 km | Seeded grey metallic-looking detail [P] | Trace |
| Io | 21.0 km | USGS global color mosaic; seeded volcanic height and ground detail [A/P] | Thin volcanic haze |
| Europa | 18.0 km | Seeded pale ground and fracture-like colour markings [P] | Trace |
| Ganymede | 30.3 km | Seeded grey-brown ground [P] | Trace |
| Callisto | 27.7 km | Seeded dark ground [P] | Trace |
| Enceladus | 2.9 km | Seeded pale ground and fracture-like colour markings [P] | Trace; possible plume treatment later |
| Titan | 29.6 km | Seeded ochre ground [P] | Orange methane-style haze |
| Miranda | 2.7 km | Seeded pale rocky ground [P] | Trace |
| Triton | 15.6 km | Seeded pale ground and polar coloration [P] | Thin cold haze |
| Pluto | 13.7 km | Seeded brown ground and polar coloration [P] | Thin cold haze |
| Ceti Beta Moon | 120 km at current 60 km-radius setting | Seeded globe and ground detail; existing terrain height and relief [A/P] | Trace |
| Proto B2130 | 20 km; seed 2130 | Seeded height and Earth-like colour; provisional Moon-derived close detail [P] | Blue; prototype clouds and water shell |

The Ceti and Proto diameters are configurable and should be rechecked against the active flight settings in Unity. The numbers for the remaining solids follow their stored radii and the spherical profile's current scaling; landability, gate requirements and final appearance still require testing per body. Gas and ice giants are shown in their systems but are not intended to be landable.

## Creator and review notes

- Generated extrasolar systems select body type, radius, color, seed and site records at runtime. Names, body counts and exact generated values depend on the galaxy seed and saved state; the creator UI is still planned.
- Targets for the creator include adjustable radius, seed, water ratio, elevation, terrain, biomes, atmosphere, trees, grass, rocks and site density. Existing settings do not mean all of these are connected or visible yet.
- The 75% water figure is specific to Proto's design target, not a measured guarantee or an average for other worlds. The creator should support a wide range of seeded or manually chosen water coverage, including completely dry bodies. Rivers, lakes, volumetric atmosphere, full water, vegetation streaming and persistent excavation remain future work.
- Use body-specific imagery and elevation where licensed and available, preserving a shared height source for collision, land/water and site placement. Record sources in `SOURCES.md`; NOAA's coarse sample does not represent the fine detail shown in its higher-resolution maps.
- Play-test approach and transition, texture scale and tiling, slope and collision, dry sites, scanner/waypoint alignment, vehicle entry/exit, takeoff and revisits on representative bodies. Keep Ceti and Proto as regressions.
- FTL departure/arrival movement is a visual transition. The underlying destination still loads via the existing travel and arrival-hold system; it is not continuous physical flight.
