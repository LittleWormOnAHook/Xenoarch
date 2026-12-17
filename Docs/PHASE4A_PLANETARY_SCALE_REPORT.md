# Xenoarch – Phase 4A: Planetary Scale Investigation

Branch experimental/pf-foundation, HEAD 5efc7b2a. Date: Wed Dec 16, 2026 (America/New_York).
Audience: Anthony (Founder) and Rook. Scope: investigation and documentation only. No code, scene, asset, cache or save was changed, and nothing was committed. This document is the only new file.

Labels: [VERIFIED] means read from a file, line or value, or measured at runtime (the source is cited). [ESTIMATE] means calculated from verified values; it has not been play-tested. [RECOMMENDATION] means a proposal that needs Founder approval.
Units: every size is written as **R** (radius) or **D** (diameter), usually both. 1 Unity unit = 1 m in every system reviewed [VERIFIED: all root/landscape transforms have m_LocalScale {1,1,1} in the PFF scenes; TonysMoonPlanetForgeBinder.cs:172 sets root localScale 1].

---

## 1. Verified measurements

| Body | Scene / source | Configured value (Unity m) | R / D | Rendered surface | Collision | Scaling applied | Evidence |
|---|---|---|---|---|---|---|---|
| **Proto B2130** (original) | Original Proto scene, ProtoB2130 settings | radiusMeters = 10000 | **10 km R / 20 km D** | Same as configured (SGT landscape Radius = Proto radius) | PlanetaryLocalCollider Burst patches on the same height function | None. Transform scale 1. Floating origin only shifts position. | [VERIFIED] ProtoB2130.cs:21 (10000f), :148 (radiusKm = radiusMeters/1000 → CSV 10 km R); SpaceSystemBuilder.BodyRadius returns the Proto settings radius; TonysMoonPlanetForgeBinder.cs:185 landscape.Radius = radius, :684 Proto radius |
| **Tony's Moon** (Ceti Beta Moon, body.sol.tonys_moon) | Original close-up via TonysMoonPlanetForgeBinder | closeUpRadiusKm 60 → 60000 m | **60 km R / 120 km D** (in flight). Lore: 280 km R / 560 km D | 60 km R; macro relief ≈200 m + hills 50 m + bumps 6 m | PlanetaryLocalCollider (SGT physics not used) | None. Space-view impostor uses the same 60 km R, so the size doesn't jump on approach. | [VERIFIED] SpaceFlightSettings.asset approachScale.closeUpRadiusKm 60; SpaceSystemBuilder.cs ~305–318; PlanetCreatorSettings.cs ~148–175 (max(1000, closeUpRadiusKm×1000)); TonysMoonIds.cs RadiusKm 280 (lore only); binder :779 MacroReliefFor, :765–767 |
| **"Lunara test planet"** (the enormous one) | PFF_Lunara_5000km and PFF3_Lunara_Dig, both copied from the demo "Lunara - Earth Sized (Orbit)" | SgtSphereLandscape radius: 5000000 | **5,000 km R / 10,000 km D** | 5,000 km R; sky innerMeshRadius 5,000,000, height 100,000 | SgtLandscapeCollider added by PffBootstrap (collider=true); Phase 2 measured avg error 0.125 m | None. Scale 1 everywhere; CW floating origin. PffSetup scale = 1 for these copies. | [VERIFIED] scene YAML radius: 5000000; PffSetup.cs:26; 4A run p4a_run4 measured R=5000000 m at runtime |
| PFF_Lunara_Surface | **No scene with this name exists.** Closest: PFF_Lunara_5000km / PFF3_Lunara_Dig (above) and the smaller copies PFF_Lunara_500km (500 km R / 1,000 km D) and PFF_Lunara_50km (50 km R / 100 km D) | – | – | – | – | PffSetup.cs:27–28 scale 0.1 / 0.01 | [VERIFIED] scene list; YAML radius 500000 / 50000 |
| **PFF_Alythar_Surface** | from "Alythar - Earth Sized (Surface)" | radius 5000000; SgtOcean radius 5000000; cloud outerRadius 5,006,000 | **5,000 km R / 10,000 km D** | as configured; relief layers 8000 / 500 / 100 / 1 m | Native SgtLandscapeCollider; SgtGravitySphere mass 5.972e24 kg | None | [VERIFIED] YAML; runtime R=5000000 (4A run4) |
| **PFF_Bryndor_Surface** | from "Bryndor - Earth Sized (Surface)" | radius 5000000; cloud outerRadius 5,008,000 | **5,000 km R / 10,000 km D** | relief 6000 / 300 / 30 / 2 m | Collider and gravity added by PffBootstrap | None | [VERIFIED] YAML; PffSetup.cs:25; runtime R=5000000 |
| **PFF_Draxxor_Surface** | from "Draxxor - Earth Sized (Surface)" | radius 5000000; cloud outerRadius 5,009,000 | **5,000 km R / 10,000 km D** | relief 2500 / 50 / 5 / 1 m | Collider and gravity added by PffBootstrap | None | [VERIFIED] YAML; PffSetup.cs:24; runtime R=5000000 |

"Arthuria/Athar": no scene or body with that name turned up in the scenes reviewed. [ESTIMATE] Anthony most likely means **Alythar**, the Earth-like ocean world. Alythar and the Lunara 5,000 km copy are both "Earth Sized" PF presets at **5,000 km R / 10,000 km D**, so the answer is the same whichever one he flew.

Shared PF landscape settings in every PFF/PFF3 scene above [VERIFIED YAML]: detail 2, minimumTriangleSize 0.01, lodBudget 0.0005 s, globalSizes up to 10,000,000 m, sky height 100 km (2% of R). Gravity on foot: PffWalker uses a constant 9.81 m/s² (PffWalker.cs:27), whatever the radius. Alythar's SgtGravitySphere (Earth mass at 5,000 km R) works out to ≈15.9 m/s² for SGT rigidbodies [ESTIMATE: GM/R²].

**The 5,000 km figure is confirmed.** Every PF scene used in Phase 3 and 4A has **5,000 km RADIUS = 10,000 km DIAMETER** (Earth itself is 6,371 km R / 12,742 km D) [VERIFIED].

## 2. Actual versus perceived size (how big each one feels in flight)

Ship numbers [VERIFIED, SpaceFlightSettings.asset]:
- ion max 2,000 m/s; boost ×2.5 = 5,000 m/s; acceleration 480 m/s².
- sublight unlockedCruiseMps 20,000; sublight drops out at 6 body radii.
- Speed tapers below 2,000 m altitude, with a landing cap of 400 m/s.
- Below 500 m altitude: 100 m/s cruise, 150 m/s boost.
- FOV: 70° first person, 65° third person.

PF dev rig speed [VERIFIED, PffFlight.cs:17,79]: speed = |altitude| × gain (gain 1, min 4 m/s, max 3e7 m/s). Speed grows with altitude.

Rover top speed: 13.9 m/s (50 km/h) [VERIFIED, RoverVehicle.cs:38]. Walk/run: 4.5 / 9 m/s [VERIFIED, PffWalker.cs:27].

| | **Proto** | **Tony's Moon (close-up)** | **Lunara / Alythar test planet** |
|---|---|---|---|
| Measured size | **10 km R / 20 km D** | **60 km R / 120 km D** | **5,000 km R / 10,000 km D** |
| Circumference | 63 km | 377 km | 31,416 km |
| Full lap, ion max 2 km/s | **31 s** | **3.1 min** | **4.4 h** |
| Full lap, boost 5 km/s | 13 s | 75 s | 1.7 h |
| Full lap, low cruise 400 m/s | 2.6 min | 15.7 min | 21.8 h |
| Full lap in PF rig at 1 km AGL (speed ≈1 km/s) | ≈63 s | ≈6.3 min | ≈8.7 h |
| Approach: sublight drop point | 6R = 60 km from centre (50 km altitude) → ≈25 s at ion max | approach shell 10 km / drop 18 km altitude → ≈10 s | 6R = 30,000 km from centre → ≈3.5 h at ion max if the original ship rules applied; the PF rig takes ≈15 s from 10,000 km because speed scales with altitude |
| Horizon from eye height 1.65 m | **182 m** | 445 m | 4.1 km (Earth-like) |
| Horizon from 1 km altitude | 4.5 km | 11 km | 100 km |
| Max relief / radius | 620 m / 10 km = **6.2%** (reads as an asteroid) | ≈256 m / 60 km = 0.43% | ≈8.9 km / 5,000 km = 0.18% (Earth: Everest ≈0.14%) |
| Feel (Anthony) | "far too small" | "undersized" | "impressive but excessively enormous" |

Measures are from [VERIFIED] values; the times, horizons and ratios are [ESTIMATE] (sqrt(2Rh), 2πR/v).

Is the size seen in flight the same as the configured size? **Yes, for all three** [VERIFIED: no transform, shader or adapter scaling; the space-view radius for Proto and Tony's Moon equals the close-up radius]. The problem is the configured sizes themselves, not a rendering error.

Why apparent size from orbit doesn't help: from the park orbit (parkOrbitRadii 1.6) every body fills the same ≈77° of view, whatever its radius [ESTIMATE: 2·asin(1/1.6)]. So players judge size by **time to travel, curvature and horizon near the ground, and how relief compares with the ground detail**, not by disc size.

**Main reason Proto felt small** [ESTIMATE, from VERIFIED inputs]: Proto really is tiny, **10 km R / 20 km D**, 500× smaller in radius than the PF test worlds. With a 2 km/s ship (5 km/s boost) a full lap takes 31 s (13 s with boost). The horizon on foot is 182 m away, so the ground visibly curves. Its 620 m of relief is 6.2% of its radius, roughly 40× rougher than Earth, which makes it look like an asteroid.

Tony's Moon felt undersized because its close-up is drawn at 60 km R / 120 km D, not the lore 280 km R / 560 km D [VERIFIED].

Lunara felt enormous because it is Earth-class at 5,000 km R / 10,000 km D. A lap takes 4.4 h at ion max, and with 24 sites the average spacing between them is ≈3,600 km [ESTIMATE].

## 3. Where the 5,000 km radius comes from

[VERIFIED] PF ships its demo planets in two forms: base demo scenes at R = 500 m, and "<Name> - Earth Sized (Orbit/Surface)" scenes at R = 5,000,000 m (Yloria Large: 9,000 / 8,950 m). Phase 2 copied the Earth Sized variants unchanged, with scale = 1 (PffSetup.cs:23–26). Only Lunara also got 500 km R and 50 km R test copies (PffSetup.cs:27–28).

So 5,000 km R was never a Xenoarch design decision. It came with the plugin's "Earth Sized" presets. Phase 1 section 7 already recommended 50–500 km R, and Phase 1 Decision 2 (radius range) is still open [VERIFIED, PHASE1.md].

The universe generator stores real-world radii in km (Earth 6,371 km R; generated planets 2,500–7,926 km R) [VERIFIED, p4a_bodies CSV]. The original space view does not draw those values:
- Landable bodies are drawn at 10 km × radiusKm / 1737.4 R: Moon 10 km R, Mars ≈19.5 km R, Earth ≈36.7 km R (PlanetCreatorSettings.cs ~148–175).
- Non-landable bodies are drawn at max(200 m, radiusKm × 1000 × 0.02) (SpaceSystemBuilder.BodyRadius).
- Distances are compressed to 1 AU = 2,000 km (metersPerAU 2,000,000).

## 4. Recommended target DIAMETER ranges per world type [RECOMMENDATION]

| World type | Anthony's discussion range (D) | **Recommended target (D)** | Equivalent R | Lap at ion 2 km/s | Lap at boost 5 km/s |
|---|---|---|---|---|---|
| Small asteroids / minor bodies | 1–100 km D | **100–300 km D** (anything below 100 km D is untested in PF) | 50–150 km R | 2.6–7.9 min | 1–3 min |
| Small moons | 300–1,000 km D | **400–1,000 km D** | 200–500 km R | 10–26 min | 4–10 min |
| Large moons | 1,000–2,500 km D | **1,000–2,500 km D** | 500–1,250 km R | 26–65 min | 10–26 min |
| Standard rocky planets | 2,000–6,000 km D | **2,000–4,000 km D** | 1,000–2,000 km R | 52–105 min | 21–42 min |
| Major exploration planets | 6,000–10,000 km D | **4,000–6,000 km D** (up to 8,000 km D for 1–2 hero worlds, by Founder choice) | 2,000–3,000 km R | 1.7–2.6 h | 42–63 min |

Why [ESTIMATE]: Tony's Moon (120 km D) felt too small and Lunara (10,000 km D) felt too big. Their geometric middle is ≈1,100 km D. Moons sit around that middle and planets sit 2–6× above it, still clearly below 10,000 km D. At 2,000–6,000 km D:
- The eye-level horizon is 1.8–3.1 km, close to Earth's 4–5 km, so the ground reads as a planet.
- Relief of 8 km is under 0.8% of radius, so the planet still looks round and smooth from orbit.
- A full lap at ion speed takes about 1–2.5 h. The planet feels big without travel being forced.

Reference table for any size [ESTIMATE: 24 designated sites spread evenly gives a mean spacing of ≈0.724 R]:

| Size | Circumference | Lap ion 2 km/s | Lap boost 5 km/s | Lap sublight 20 km/s | Lap 400 m/s low cruise | Horizon at eye 1.65 m | Horizon from 1 km | Mean spacing, 24 sites | Ion time between sites | Rover time between sites |
|---|---|---|---|---|---|---|---|---|---|---|
| 10 km R / 20 km D | 63 km | 31 s | 13 s | 3 s | 2.6 min | 182 m | 4.5 km | 7 km | 4 s | 8.7 min |
| 60 km R / 120 km D | 377 km | 3.1 min | 75 s | 19 s | 15.7 min | 445 m | 11.0 km | 43 km | 22 s | 52.1 min |
| 250 km R / 500 km D | 1,571 km | 13.1 min | 5.2 min | 79 s | 65.4 min | 908 m | 22.4 km | 181 km | 91 s | 3.6 h |
| 500 km R / 1,000 km D | 3,142 km | 26.2 min | 10.5 min | 2.6 min | 2.2 h | 1,285 m | 31.6 km | 362 km | 3.0 min | 7.2 h |
| 1,000 km R / 2,000 km D | 6,283 km | 52.4 min | 20.9 min | 5.2 min | 4.4 h | 1,817 m | 44.7 km | 724 km | 6.0 min | 14.5 h |
| 1,500 km R / 3,000 km D | 9,425 km | 78.5 min | 31.4 min | 7.9 min | 6.5 h | 2,225 m | 54.8 km | 1,086 km | 9.1 min | 21.7 h |
| 2,000 km R / 4,000 km D | 12,566 km | 104.7 min | 41.9 min | 10.5 min | 8.7 h | 2,569 m | 63.2 km | 1,448 km | 12.1 min | 29.0 h |
| 3,000 km R / 6,000 km D | 18,850 km | 2.6 h | 62.8 min | 15.7 min | 13.1 h | 3,146 m | 77.5 km | 2,172 km | 18.1 min | 43.4 h |
| 5,000 km R / 10,000 km D | 31,416 km | 4.4 h | 104.7 min | 26.2 min | 21.8 h | 4,062 m | 100.0 km | 3,620 km | 30.2 min | 72.4 h |

## 5. Recommended scale for each of the 42 mapped surface bodies [RECOMMENDATION]

The galaxy, orbits, body ids, names and presets all stay as they are; only the **surface radius used when a body is visited** changes. Rule: D_game = 6,000 km × (D_real / 12,742 km)^0.8, clamped to the band for the body's class, rounded to 50 km. This keeps the real ordering (Earth > Mars > Moon > Ceres) while compressing the spread. Proto and Tony's Moon are set by hand.

| Body | bodyId | Kind | PF preset | Generator radius (real, km) | Current PF visit size | Class | **Proposed size** | Lap at ion 2 km/s | Rationale |
|---|---|---|---|---|---|---|---|---|---|
| Mercury | body.sol.mercury | Planet | Lunara | 2,440.0 km R / 4,880.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,400 km R / 2,800 km D** | 73.3 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| Venus | body.sol.venus | Planet | Draxxor | 6,052.0 km R / 12,104.0 km D | 5,000 km R / 10,000 km D | Major exploration planet | **2,875 km R / 5,750 km D** | 2.5 h | rule D=6000x(Dreal/12742)^0.8 clamped to class 4,000-6,000 km D |
| Earth | body.sol.earth | Planet | Alythar | 6,371.0 km R / 12,742.0 km D | 5,000 km R / 10,000 km D | Major exploration planet | **3,000 km R / 6,000 km D** | 2.6 h | rule D=6000x(Dreal/12742)^0.8 clamped to class 4,000-6,000 km D |
| Moon | body.sol.moon | Moon | Lunara | 1,737.0 km R / 3,474.0 km D | 5,000 km R / 10,000 km D | Large moon | **1,050 km R / 2,100 km D** | 55.0 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 1,000-2,500 km D |
| Mars | body.sol.mars | Planet | Draxxor | 3,390.0 km R / 6,780.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,800 km R / 3,600 km D** | 94.2 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| Ceres | body.sol.ceres | DwarfPlanet | Lunara | 473.0 km R / 946.0 km D | 5,000 km R / 10,000 km D | Small moon class (dwarf) | **375 km R / 750 km D** | 19.6 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 300-1,000 km D |
| Vesta | body.sol.vesta | DwarfPlanet | Lunara | 262.0 km R / 524.0 km D | 5,000 km R / 10,000 km D | Small moon class (dwarf) | **225 km R / 450 km D** | 11.8 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 300-1,000 km D |
| 16 Psyche | body.sol.psyche | DwarfPlanet | Lunara | 113.0 km R / 226.0 km D | 5,000 km R / 10,000 km D | Small asteroid / minor body | **125 km R / 250 km D** | 6.5 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 100-300 km D |
| Ceti Beta Moon | body.sol.tonys_moon | Moon | Lunara | 280.0 km R / 560.0 km D | 5,000 km R / 10,000 km D | Small moon | **300 km R / 600 km D** | 15.7 min | lore radius 280 km (560 km D); close-up today 120 km D felt undersized; 600 km D = 5x larger, circles in ~16 min at ion max |
| Io | body.sol.io | Moon | Draxxor | 1,821.0 km R / 3,642.0 km D | 5,000 km R / 10,000 km D | Large moon | **1,100 km R / 2,200 km D** | 57.6 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 1,000-2,500 km D |
| Europa | body.sol.europa | Moon | Bryndor | 1,561.0 km R / 3,122.0 km D | 5,000 km R / 10,000 km D | Large moon | **975 km R / 1,950 km D** | 51.1 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 1,000-2,500 km D |
| Ganymede | body.sol.ganymede | Moon | Bryndor | 2,634.0 km R / 5,268.0 km D | 5,000 km R / 10,000 km D | Large moon | **1,250 km R / 2,500 km D** | 65.4 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 1,000-2,500 km D |
| Callisto | body.sol.callisto | Moon | Bryndor | 2,410.0 km R / 4,820.0 km D | 5,000 km R / 10,000 km D | Large moon | **1,250 km R / 2,500 km D** | 65.4 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 1,000-2,500 km D |
| Titan | body.sol.titan | Moon | Bryndor | 2,575.0 km R / 5,150.0 km D | 5,000 km R / 10,000 km D | Large moon | **1,250 km R / 2,500 km D** | 65.4 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 1,000-2,500 km D |
| Enceladus | body.sol.enceladus | Moon | Bryndor | 252.0 km R / 504.0 km D | 5,000 km R / 10,000 km D | Small moon | **225 km R / 450 km D** | 11.8 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 300-1,000 km D |
| Miranda | body.sol.miranda | Moon | Bryndor | 236.0 km R / 472.0 km D | 5,000 km R / 10,000 km D | Small moon | **225 km R / 450 km D** | 11.8 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 300-1,000 km D |
| Triton | body.sol.triton | Moon | Bryndor | 1,353.0 km R / 2,706.0 km D | 5,000 km R / 10,000 km D | Large moon | **875 km R / 1,750 km D** | 45.8 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 1,000-2,500 km D |
| Pluto | body.sol.pluto | DwarfPlanet | Bryndor | 1,188.0 km R / 2,376.0 km D | 5,000 km R / 10,000 km D | Small moon class (dwarf) | **500 km R / 1,000 km D** | 26.2 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 300-1,000 km D |
| Alpha Centauri b | body.alpha_centauri.p0 | Planet | Lunara | 6,098.0 km R / 12,196.0 km D | 5,000 km R / 10,000 km D | Major exploration planet | **2,900 km R / 5,800 km D** | 2.5 h | rule D=6000x(Dreal/12742)^0.8 clamped to class 4,000-6,000 km D |
| Alpha Centauri c | body.alpha_centauri.p1 | Planet | Draxxor | 4,412.0 km R / 8,824.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **2,000 km R / 4,000 km D** | 104.7 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| Barnard d | body.barnards_star.p0 | Planet | Lunara | 3,536.0 km R / 7,072.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,875 km R / 3,750 km D** | 98.2 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| Barnard b | body.barnards_star.p1 | Planet | Draxxor | 7,874.0 km R / 15,748.0 km D | 5,000 km R / 10,000 km D | Major exploration planet | **3,000 km R / 6,000 km D** | 2.6 h | rule D=6000x(Dreal/12742)^0.8 clamped to class 4,000-6,000 km D |
| Barnard c | body.barnards_star.p2 | Planet | Draxxor | 2,704.0 km R / 5,408.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,500 km R / 3,000 km D** | 78.5 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| Barnard e | body.barnards_star.p3 | Planet | Lunara | 5,425.0 km R / 10,850.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **2,000 km R / 4,000 km D** | 104.7 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| Sirius b | body.sirius.p0 | Planet | Lunara | 4,247.0 km R / 8,494.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **2,000 km R / 4,000 km D** | 104.7 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| Epsilon Eridani c | body.epsilon_eridani.p1 | Planet | Bryndor | 5,409.0 km R / 10,818.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **2,000 km R / 4,000 km D** | 104.7 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| Tau Ceti b | body.tau_ceti.p0 | Planet | Draxxor | 7,107.0 km R / 14,214.0 km D | 5,000 km R / 10,000 km D | Major exploration planet | **3,000 km R / 6,000 km D** | 2.6 h | rule D=6000x(Dreal/12742)^0.8 clamped to class 4,000-6,000 km D |
| Tau Ceti c | body.tau_ceti.p1 | Planet | Draxxor | 2,519.0 km R / 5,038.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,425 km R / 2,850 km D** | 74.6 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| Tau Ceti d | body.tau_ceti.p2 | Planet | Draxxor | 5,693.0 km R / 11,386.0 km D | 5,000 km R / 10,000 km D | Major exploration planet | **2,750 km R / 5,500 km D** | 2.4 h | rule D=6000x(Dreal/12742)^0.8 clamped to class 4,000-6,000 km D |
| Tau Ceti e | body.tau_ceti.p3 | Planet | Lunara | 2,902.0 km R / 5,804.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,600 km R / 3,200 km D** | 83.8 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| Proxima d | body.proxima_centauri.p0 | Planet | Draxxor | 3,332.0 km R / 6,664.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,775 km R / 3,550 km D** | 92.9 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| Proxima b | body.proxima_centauri.p1 | Planet | Lunara | 7,670.0 km R / 15,340.0 km D | 5,000 km R / 10,000 km D | Major exploration planet | **3,000 km R / 6,000 km D** | 2.6 h | rule D=6000x(Dreal/12742)^0.8 clamped to class 4,000-6,000 km D |
| Proxima c | body.proxima_centauri.p2 | Planet | Lunara | 2,500.0 km R / 5,000.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,425 km R / 2,850 km D** | 74.6 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| XS-9104 b | body.g93ce5fd0.p0 | Planet | Draxxor | 2,944.0 km R / 5,888.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,625 km R / 3,250 km D** | 85.1 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| XS-9104 c | body.g93ce5fd0.p1 | Planet | Bryndor | 4,696.0 km R / 9,392.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **2,000 km R / 4,000 km D** | 104.7 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| XS-9104 d | body.g93ce5fd0.p2 | Planet | Bryndor | 3,464.0 km R / 6,928.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,850 km R / 3,700 km D** | 96.9 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| XS-3787 b | body.g94ce6163.p0 | Planet | Draxxor | 3,143.0 km R / 6,286.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,700 km R / 3,400 km D** | 89.0 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| XS-3787 c | body.g94ce6163.p1 | Planet | Bryndor | 7,926.0 km R / 15,852.0 km D | 5,000 km R / 10,000 km D | Major exploration planet | **3,000 km R / 6,000 km D** | 2.6 h | rule D=6000x(Dreal/12742)^0.8 clamped to class 4,000-6,000 km D |
| XS-6970 b | body.g95ce62f6.p0 | Planet | Draxxor | 6,537.0 km R / 13,074.0 km D | 5,000 km R / 10,000 km D | Major exploration planet | **3,000 km R / 6,000 km D** | 2.6 h | rule D=6000x(Dreal/12742)^0.8 clamped to class 4,000-6,000 km D |
| XS-6970 c | body.g95ce62f6.p1 | Planet | Draxxor | 2,723.0 km R / 5,446.0 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,525 km R / 3,050 km D** | 79.8 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |
| Proto B2130 | body.proto_b2130.earthlike | Planet | Alythar | 10.0 km R / 20.0 km D | 5,000 km R / 10,000 km D | Hero home world (special) | **2,000 km R / 4,000 km D** | 104.7 min | hand-authored Earthlike home; today 20 km D (far too small). 4,000 km D is the middle of the major-exploration band and 2.5x smaller than Lunara 10,000 km D |
| Beta Sontarium | draft.body.68240890988a4f7fbf502eb62a505bb2 | Planet | Alythar | 1,737.4 km R / 3,474.8 km D | 5,000 km R / 10,000 km D | Standard rocky planet | **1,050 km R / 2,100 km D** | 55.0 min | rule D=6000x(Dreal/12742)^0.8 clamped to class 2,000-4,000 km D |

Notes:
- Proto's generator value is 10 km R; it is the game radius, not a real-world one [VERIFIED].
- Beta Sontarium is a draft body at 1,737.4 km R [VERIFIED CSV].
- Psyche (113 km R real) is the only body in the asteroid class.
- 16 bodies are Provisional preset matches from 4A; the radius proposal doesn't depend on that choice.

## 6. Effects on approach, landing, terrain, digging and saves

**Will gameplay stay smooth at the proposed scales?**

| Area | Status | Basis |
|---|---|---|
| Frame rate / terrain LOD | **Yes** | [VERIFIED, PHASE2.md section 23] Lunara at 5,000 / 500 / 50 km R ran 511 / 494 / 561 fps on the surface, with 1,836 / 2,088 / 1,380 pieces and 1,168 / 1,273 / 959 MB GPU memory. LOD depth follows camera-to-surface distance, not planet size. Every proposed size sits inside the tested 50–5,000 km R range. |
| Collision | **Yes, and better at smaller R** | [VERIFIED, PHASE2 section 23] collider avg error 0.125 m at 5,000 km R, 0.067 m at 500 km R, 0.024 m at 50 km R. |
| Landing | **Yes** | [VERIFIED] the landing cap (400 m/s), the 500 m low-altitude limits and the PF fast-arrival tests (300/1,000/3,000 m/s descents, PffFastArrival.cs:34) are all in absolute metres and don't depend on radius. [ESTIMATE] The final descent feels the same at every size. |
| Approach from space | **Only with a speed change** (risk) | [ESTIMATE] The original ship drops out of sublight at 6R. At 2,000 km R that is 10,000 km of altitude, ≈83 min at 2 km/s. Approach needs altitude-scaled speed (as PffFlight already does), or a drop point in absolute altitude (approachScale.dropAltitudeKm 18 km already exists for close-ups). At Proto/Tony's Moon sizes this never showed. |
| Digging | **Yes, unchanged** | [VERIFIED] 40 m patch, 12 m hole (PffSiteManager.cs ~68/295), 42 m spacing (PatchSpacingMeters, :307); C33 double-precision planet-local maths. All absolute metres. [ESTIMATE] Curvature across a 40 m patch: 0.0004 m at 500 km R, 0.004 m at 50 km R. Negligible, so digging resolution does not depend on planet size. |
| Saves / caches | **Changes the keys** (Founder decision) | [VERIFIED] TerrainKey = Body + "\|R" + Radius + "\|" + landscape name + "\|v1" (PffSiteManager.cs:66). A record with a different key is marked Stale: kept on disk, not replayed, not regenerated (PffSiteCache.cs:9–10, :64). The site registry sites_<body>.json is reused whatever the key (PffSiteCache.cs:43). Site directions are unit vectors, so they survive. Dig ids DA_x_y_z are quantised from direction × Radius (PffSiteManager.cs:289), so a new radius produces new dig ids. |

Terrain look [VERIFIED + ESTIMATE]:
- PffSetup's 500 km R / 50 km R copies scaled only the landscape radius, sky, cloud and ocean (PffSetup.cs:52–57). The biome height layers kept their 5,000 km values: heightRange 8,000 m and globalSize 8,000,000 m in PFF_Lunara_500km [VERIFIED YAML].
- At smaller R, the continental layer (8,000 km tile) is longer than the whole circumference (3,142 km at 500 km R), so that layer stops producing distinct continents.
- 8 km of relief at 500 km R is 1.6% of radius, still believable.
- [RECOMMENDATION] Scale the 1–2 largest layers' globalSize with R, and their relief by about sqrt(f). Leave every layer finer than about 5 km (hills, bumps, ground detail) untouched, so walking and digging look identical at every size.

Planet-relative coordinates [VERIFIED]: PF positions are planet-local doubles plus a floating origin. Smaller R reduces magnitudes, so precision only improves.

## 7. Technical solution: per-body radius without editing Planet Forge [RECOMMENDATION]

1. **Data, not hard-coding:** add one optional surfaceDiameterKm per body (or per class with an override) in a project-owned table, e.g. PfPlanetPresets or a small ScriptableObject. The default comes from the section 5 rule. Store the diameter, label it D, and derive R = D/2 in exactly one place.
2. **Apply at load in PfUniverseAdapter.BeginVisit**, after the scene loads and before the landscape builds. Every field it sets is public in the plugin, and PffSetup.cs:52–57 already does this at edit time, runtime-tested in Phase 2:
   - f = R_target / landscape.Radius
   - landscape.Radius = R_target
   - SgtSky.InnerMeshRadius and Height ×f
   - SgtCloud InnerRadius and OuterRadius ×f
   - SgtOcean.Radius ×f
   - the largest biome layers' GlobalSize ×f
   - SgtGravitySphere.Mass = g_body × R² / G, or keep the walker's fixed g using the body's gravityG × 9.81
   - re-place the spawn camera at the same AGL
3. **Direct-open scenes stay at 5,000 km R**, keeping their existing PF:Lunara_Dig and anthony_* keys. Only adapter visits (PF:<bodyId>) get the new radius.
4. **Space view stays compressed** (1 AU = 2,000 km). [ESTIMATE] The Earth–Moon distance in the space view is ≈154 km (0.00257 AU × moonOrbitScale 30 × 2,000 km/AU). A 6,000 km D Earth drawn there would swallow its own Moon's orbit. So the surface radius must be **separate from** the space-view radius. That keeps the galaxy and orbits exactly as they are, with the scene transition covering the change in scale. A seamless transition would need a Founder decision (section 10).
5. **Approach speed:** an altitude-proportional speed cap above 2 km AGL (for example v = max(2,000 m/s, k × altitude) with k ≈ 0.5–1 /s), or a sublight drop at an absolute altitude. This matches the PF rig, where approach time grows only with the log of the radius.
6. **Site manager distances** (registerKm 400, releaseKm 600, preRegisterKm 20, prepareKm 8: PffSiteManager.cs:32) are absolute km. Keep prepare/preRegister fixed. Scale register/release with R only for bodies under about 400 km R, so you don't register half a small moon at once.

## 8. Risks, performance and compatibility

| Risk / trade-off | Severity | Notes |
|---|---|---|
| Radius in TerrainKey → existing records for that body go Stale | Medium | Kept, not replayed, not regenerated [VERIFIED]. Today only 4A test data exists under PF:<bodyId> keys. Choosing sizes **before** players build PF:<bodyId> saves avoids any loss. anthony_*, PFF3Cache and DA_*.xps stay valid if direct-open scenes stay at 5,000 km R. |
| Registry reused at a new radius | Low–Medium | The "above sea level" check was made at the old radius and height. [RECOMMENDATION] Bump to v2 or include R in the registry file name for resized bodies. |
| Approach too slow on large bodies with the original ship rules | High if not addressed | Section 7, item 5. |
| Biome layers not scaled → flat or repetitive continents on small bodies | Medium (visual) | Section 6. |
| Space-to-surface size mismatch (space view Earth ≈36.7 km R vs surface 3,000 km R) | Medium (immersion) | Already true today (36.7 km R vs 5,000 km R). It needs a decision, not a fix. |
| Bodies under 50 km R (asteroids under 100 km D) | Unknown | Not tested in PF; 50 km R was the smallest tested. |
| Performance / memory | Low | [VERIFIED, Phase 2] within ±10% across 50–5,000 km R; smaller is slightly cheaper. |
| Gravity consistency | Low | The walker uses fixed 9.81 [VERIFIED]; Alythar's gravity sphere gives ≈15.9 m/s² [ESTIMATE]. Choose one source (the body's gravityG). |
| Fewer, more distant sites on large worlds | High (fun) | Section 9a. |

## 9a. Keeping waypoint and dig-site density fun [RECOMMENDATION]

Today [VERIFIED, PffSiteManager.cs:31, :80–91]: designatedCount 24 sites are spread randomly over the whole sphere, seeded from the body id, land only. Patch cap 64 (:29). Dig spots (DA_) can be placed anywhere at least 42 m apart, and at least 59.4 m from a site.

Spacing for those 24 sites [ESTIMATE]:

| Size | Mean spacing | By ion ship | By rover |
|---|---|---|---|
| 20 km D (Proto) | 7 km | 4 s | – |
| 1,000 km D | 362 km | 3 min | 7.2 h |
| 4,000 km D | 1,448 km | 12 min | 29 h |
| 10,000 km D | 3,620 km | 30 min | 72 h |

A fixed count spread evenly does not scale.

Proposal: **regions, not a fixed count**. Planet size sets the number of regions. Gameplay density inside a region is the same on every planet:
- **Region** (a landing zone with a waypoint beacon): 4–8 designated sites within a 3–10 km radius. Rover hop 2–6 min at 13.9 m/s; walking hop 1–4 min between neighbouring sites 0.5–2 km apart.
- **Regions per body:** about 1 per 1–2 million km² of surface, clamped to 4–24.
  - 1,000 km D (≈3.1 M km²): 2–4 regions
  - 4,000 km D (≈50 M km²): 16–24
  - 6,000 km D: 24 (cap)
- **Between regions:** use the ship. Target 1–5 min at low cruise or ion speed. Sublight (20 km/s) covers 1,000–3,000 km in 1–2.5 min.
- **Waypoint rules:** every region gets a beacon visible from orbit. The nearest 3 regions are always revealed; the rest unlock by scanning. Biome-weighted placement, so each region sits inside one biome and every preset's biomes get at least one region.
- **Dig density is unchanged:** 40 m patch, 42 m spacing, 12 m hole. Planet size never sets excavation resolution.
- **Saves:** site ids stay deterministic from the body id plus region index plus site index. Directions are stored as unit vectors, so a later radius change moves sites with the surface and doesn't invalidate them.

## 9. Implementation sequence and validation tests [RECOMMENDATION]
1. Founder approves ranges and per-body sizes (section 10).
2. Add a project-owned surfaceDiameterKm table; no plugin edits.
3. Adapter applies R at load (section 7, item 2), for PF:<bodyId> visits only. Test: the 4A suite (-pff-p4a) logs the landscape, sky, cloud and ocean radius per body, with R = D/2 to within 1 m.
4. Biome macro-layer scaling. Test: screenshots from orbit and at 2 m AGL for each preset at 1,000 / 3,000 / 6,000 km D.
5. Registry and key versioning for resized bodies. Test: visit, dig, leave, revisit gives an identical hash. Direct-open PFF3_Lunara_Dig still loads anthony_* records unchanged (not Stale).
6. Approach speed scaling. Test: the time from sublight drop to 2 km AGL is under 90 s at every proposed size.
7. Region-based site generation. Test: rover time to the nearest site 2–6 min; ship time between regions 1–5 min.
8. Perf runs at the smallest and largest proposed sizes (300 km D and 6,000 km D). Pass if within 10% of the Phase 2 baseline.
9. Anthony play-test: Proto at 4,000 km D, Tony's Moon at 600 km D, Moon at 2,100 km D, Earth at 6,000 km D.

Report each step as Implemented / Compiled / Runtime-tested / Visually verified, separately.

## 10. Founder decisions needed
1. **Target diameter bands** in section 4: approve or adjust. Key question: major exploration planets at 4,000–6,000 km D (recommended) or up to 10,000 km D?
2. **Proto's size:** 4,000 km D is recommended. Proto's original hand-authored geography is tied to its 10 km R, so this applies to PF visits only unless the original is re-authored later.
3. **Tony's Moon:** 600 km D (recommended), lore 560 km D, or keep 120 km D.
4. **Per-body table:** approve the rule-based sizes in section 5, or hand-set some bodies.
5. **Space view:** keep it compressed and separate from surface size (recommended), or work toward a seamless scale later.
6. **Approach speed rule:** altitude-scaled speed or a drop at an absolute altitude.
7. **Region-based sites** in place of the fixed 24, and the density targets.
8. **Save policy:** accept that 4A PF:<bodyId> test registries and records become Stale or are re-created at the new radius. Direct-open scenes and anthony_* stay at 5,000 km R.
9. **Asteroids under 100 km D:** test before committing to that class.
10. **Gravity source:** the body's gravityG × 9.81 for walker and SGT, or the PF scene's gravity sphere.

## What could not be verified
- Which exact scene Anthony flew as "the Lunara test planet / Arthuria". Every candidate is 5,000 km R / 10,000 km D, so the size answer holds either way.
- No new runtime measurement was taken this session. Anthony may be testing, and none was needed; the runtime radius comes from the earlier 4A run4.
- "Feel" times are calculated, not play-tested.
- SgtLandscapeCollider inspector fields were not read individually; collision accuracy comes from the Phase 2 measurements.
- The space-view Earth–Moon distance (≈154 km) is calculated from settings values, not measured in Play.
