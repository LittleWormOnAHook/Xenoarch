# Xenoarch – Phase 4A: Planetary Scale & Range Orbit Proposal

Branch experimental/pf-foundation, HEAD 5efc7b2a. Wed Dec 16, 2026 (America/New_York). Audience: Anthony (Founder) and Rook.
This responds to the Founder Design Directive of Dec 16 and follows Docs/PHASE4A_PLANETARY_SCALE_REPORT.md.
**Planning only.** No code, scenes, sizes, caches or saves were changed, and nothing was committed. This document is the only new file.

Labels: [VERIFIED] means read from a file, line or value (the source is cited). [ESTIMATE] means calculated from verified values and not play-tested. [RECOMMENDATION] means a proposal that needs Founder approval.
Units: every size is written as **R** (radius) or **D** (diameter). Speeds are in m/s; 1 Unity unit = 1 m. The surface frame is separate from the compressed space map, where 1 AU = 2,000 km [VERIFIED SpaceFlightSettings.asset:112 metersPerAU 2000000].

---

## 1. Revised 42-body DIAMETER table (Earth = 1,000 km D = 500 km R) [RECOMMENDATION]

Rules:
- **Sol** uses real proportions: D_game = 1,000 km × D_real / 12,742 km, rounded to 10 km. Bodies that fall below 120 km D are raised to a floor of **120 km D**. The smallest size tested in PF is 100 km D (50 km R) [VERIFIED PHASE2.md section 23]. Anything below 100 km D waits for the asteroid test in section 10.
- **Fictional / generated systems** start from the same linear rule, clamped to 400–1,400 km D. They may be reshaped later; exotic content is out of scope.
- **Proto** is 1,000 km D, as the Founder approved.
- **Tony's Moon** is proposed at 200 km D. The original 120 km D test scene stays untouched until the value is reviewed.

Gameplay gravity is configurable per body and does not follow radius. Proposed value: the real surface gravity, clamped to 0.15–1.0 g (Proto 1.0 g). The current PF walker uses a fixed 9.81 m/s² [VERIFIED PffWalker.cs:27], so this needs a per-body setting.

Site regions use regional clusters of 4–8 sites each. Regions per body = round(accessible land km² / 150,000 × importance), clamped to 1–12. Importance is 1.5 for Earth and Proto, 1.25 for Moon, Mars and Tony's Moon, and 1.0 otherwise. Accessible land:
- Lunara, Draxxor and Bryndor are treated as 100% land. Bryndor has no SgtOcean in its PF scene [VERIFIED YAML], so its ice and snow count as land.
- Earth uses 29% land.
- Other Alythar-preset bodies are a 50% ESTIMATE. Coverage at the new radius has not been measured; see the test in section 10.
- Ocean worlds are **not** enlarged to make up for water.

| Body | bodyId | Kind | PF preset | Generator value (real) | **Proposed gameplay size** | Category | Land / water | Gravity: real → proposed | Site regions | Rationale |
|---|---|---|---|---|---|---|---|---|---|---|
| Mercury | body.sol.mercury | Planet | Lunara | 2,440.0 km R / 4,880.0 km D | **190 km R / 380 km D** | Terrestrial planet | dry, 100% accessible land | 0.380 g → **0.38 g** | 3 | linear: 4,880 km real D × 1,000/12,742 |
| Venus | body.sol.venus | Planet | Draxxor | 6,052.0 km R / 12,104.0 km D | **475 km R / 950 km D** | Terrestrial planet | dry, 100% accessible land | 0.900 g → **0.90 g** | 12 | linear: 12,104 km real D × 1,000/12,742 |
| Earth | body.sol.earth | Planet | Alythar | 6,371.0 km R / 12,742.0 km D | **500 km R / 1,000 km D** | Terrestrial planet | ~71% ocean (real Earth); Alythar ocean coverage at this size is unmeasured | 1.000 g → **1.00 g** | 9 | reference body: exactly 1,000 km D |
| Moon | body.sol.moon | Moon | Lunara | 1,737.0 km R / 3,474.0 km D | **135 km R / 270 km D** | Small moon | dry, 100% accessible land | 0.165 g → **0.17 g** | 2 | linear: 3,474 km real D × 1,000/12,742 |
| Mars | body.sol.mars | Planet | Draxxor | 3,390.0 km R / 6,780.0 km D | **265 km R / 530 km D** | Terrestrial planet | dry, 100% accessible land | 0.380 g → **0.38 g** | 7 | linear: 6,780 km real D × 1,000/12,742 |
| Ceres | body.sol.ceres | DwarfPlanet | Lunara | 473.0 km R / 946.0 km D | **60 km R / 120 km D** | Dwarf / minor body | dry, 100% accessible land | 0.029 g → **0.15 g** | 1 | linear 74 km D, enlarged to the 120 km D floor (tested PF minimum is 100 km D; sub-100 km D needs the asteroid test) |
| Vesta | body.sol.vesta | DwarfPlanet | Lunara | 262.0 km R / 524.0 km D | **60 km R / 120 km D** | Dwarf / minor body | dry, 100% accessible land | 0.025 g → **0.15 g** | 1 | linear 41 km D, enlarged to the 120 km D floor (tested PF minimum is 100 km D; sub-100 km D needs the asteroid test) |
| 16 Psyche | body.sol.psyche | DwarfPlanet | Lunara | 113.0 km R / 226.0 km D | **60 km R / 120 km D** | Dwarf / minor body | dry, 100% accessible land | 0.040 g → **0.15 g** | 1 | linear 18 km D, enlarged to the 120 km D floor (tested PF minimum is 100 km D; sub-100 km D needs the asteroid test) |
| Ceti Beta Moon | body.sol.tonys_moon | Moon | Lunara | 280.0 km R / 560.0 km D | **100 km R / 200 km D** | Small moon (hero) | dry, 100% accessible land | 0.045 g → **0.15 g** | 1 | linear would be 44 km D (below the tested 100 km D floor, and smaller than today's 120 km D close-up, which already felt undersized). 200 km D is a gameplay enlargement; the original 120 km D test scene stays untouched until reviewed |
| Io | body.sol.io | Moon | Draxxor | 1,821.0 km R / 3,642.0 km D | **145 km R / 290 km D** | Small moon | dry, 100% accessible land | 0.180 g → **0.18 g** | 2 | linear: 3,642 km real D × 1,000/12,742 |
| Europa | body.sol.europa | Moon | Bryndor | 1,561.0 km R / 3,122.0 km D | **125 km R / 250 km D** | Small moon | ice/snow, no liquid ocean in the PF scene (no SgtOcean) | 0.134 g → **0.15 g** | 1 | linear: 3,122 km real D × 1,000/12,742 |
| Ganymede | body.sol.ganymede | Moon | Bryndor | 2,634.0 km R / 5,268.0 km D | **205 km R / 410 km D** | Large moon | ice/snow, no liquid ocean in the PF scene (no SgtOcean) | 0.146 g → **0.15 g** | 4 | linear: 5,268 km real D × 1,000/12,742 |
| Callisto | body.sol.callisto | Moon | Bryndor | 2,410.0 km R / 4,820.0 km D | **190 km R / 380 km D** | Large moon | ice/snow, no liquid ocean in the PF scene (no SgtOcean) | 0.126 g → **0.15 g** | 3 | linear: 4,820 km real D × 1,000/12,742 |
| Titan | body.sol.titan | Moon | Bryndor | 2,575.0 km R / 5,150.0 km D | **200 km R / 400 km D** | Large moon | ice/snow, no liquid ocean in the PF scene (no SgtOcean) | 0.138 g → **0.15 g** | 3 | linear: 5,150 km real D × 1,000/12,742 |
| Enceladus | body.sol.enceladus | Moon | Bryndor | 252.0 km R / 504.0 km D | **60 km R / 120 km D** | Small moon | ice/snow, no liquid ocean in the PF scene (no SgtOcean) | 0.011 g → **0.15 g** | 1 | linear 40 km D, enlarged to the 120 km D floor (tested PF minimum is 100 km D; sub-100 km D needs the asteroid test) |
| Miranda | body.sol.miranda | Moon | Bryndor | 236.0 km R / 472.0 km D | **60 km R / 120 km D** | Small moon | ice/snow, no liquid ocean in the PF scene (no SgtOcean) | 0.008 g → **0.15 g** | 1 | linear 37 km D, enlarged to the 120 km D floor (tested PF minimum is 100 km D; sub-100 km D needs the asteroid test) |
| Triton | body.sol.triton | Moon | Bryndor | 1,353.0 km R / 2,706.0 km D | **105 km R / 210 km D** | Small moon | ice/snow, no liquid ocean in the PF scene (no SgtOcean) | 0.079 g → **0.15 g** | 1 | linear: 2,706 km real D × 1,000/12,742 |
| Pluto | body.sol.pluto | DwarfPlanet | Bryndor | 1,188.0 km R / 2,376.0 km D | **95 km R / 190 km D** | Dwarf / minor body | ice/snow, no liquid ocean in the PF scene (no SgtOcean) | 0.063 g → **0.15 g** | 1 | linear: 2,376 km real D × 1,000/12,742 |
| Alpha Centauri b | body.alpha_centauri.p0 | Planet | Lunara | 6,098.0 km R / 12,196.0 km D | **480 km R / 960 km D** | Fictional-system planet | dry, 100% accessible land | 0.480 g → **0.48 g** | 12 | linear 957 km D; may be reshaped later (imaginative proportions allowed) |
| Alpha Centauri c | body.alpha_centauri.p1 | Planet | Draxxor | 4,412.0 km R / 8,824.0 km D | **345 km R / 690 km D** | Fictional-system planet | dry, 100% accessible land | 0.500 g → **0.50 g** | 10 | linear 693 km D; may be reshaped later (imaginative proportions allowed) |
| Barnard d | body.barnards_star.p0 | Planet | Lunara | 3,536.0 km R / 7,072.0 km D | **280 km R / 560 km D** | Fictional-system planet | dry, 100% accessible land | 0.870 g → **0.87 g** | 7 | linear 555 km D; may be reshaped later (imaginative proportions allowed) |
| Barnard b | body.barnards_star.p1 | Planet | Draxxor | 7,874.0 km R / 15,748.0 km D | **620 km R / 1,240 km D** | Fictional-system planet | dry, 100% accessible land | 0.870 g → **0.87 g** | 12 | linear 1,236 km D; may be reshaped later (imaginative proportions allowed) |
| Barnard c | body.barnards_star.p2 | Planet | Draxxor | 2,704.0 km R / 5,408.0 km D | **210 km R / 420 km D** | Fictional-system planet | dry, 100% accessible land | 0.400 g → **0.40 g** | 4 | linear 424 km D; may be reshaped later (imaginative proportions allowed) |
| Barnard e | body.barnards_star.p3 | Planet | Lunara | 5,425.0 km R / 10,850.0 km D | **425 km R / 850 km D** | Fictional-system planet | dry, 100% accessible land | 0.910 g → **0.91 g** | 12 | linear 852 km D; may be reshaped later (imaginative proportions allowed) |
| Sirius b | body.sirius.p0 | Planet | Lunara | 4,247.0 km R / 8,494.0 km D | **335 km R / 670 km D** | Fictional-system planet | dry, 100% accessible land | 0.410 g → **0.41 g** | 9 | linear 667 km D; may be reshaped later (imaginative proportions allowed) |
| Epsilon Eridani c | body.epsilon_eridani.p1 | Planet | Bryndor | 5,409.0 km R / 10,818.0 km D | **425 km R / 850 km D** | Fictional-system planet | ice/snow, no liquid ocean in the PF scene (no SgtOcean) | 0.540 g → **0.54 g** | 12 | linear 849 km D; may be reshaped later (imaginative proportions allowed) |
| Tau Ceti b | body.tau_ceti.p0 | Planet | Draxxor | 7,107.0 km R / 14,214.0 km D | **560 km R / 1,120 km D** | Fictional-system planet | dry, 100% accessible land | 0.740 g → **0.74 g** | 12 | linear 1,116 km D; may be reshaped later (imaginative proportions allowed) |
| Tau Ceti c | body.tau_ceti.p1 | Planet | Draxxor | 2,519.0 km R / 5,038.0 km D | **200 km R / 400 km D** | Fictional-system planet | dry, 100% accessible land | 0.640 g → **0.64 g** | 3 | linear 395 km D clamped to 400–1,400 km D; may be reshaped later (imaginative proportions allowed) |
| Tau Ceti d | body.tau_ceti.p2 | Planet | Draxxor | 5,693.0 km R / 11,386.0 km D | **445 km R / 890 km D** | Fictional-system planet | dry, 100% accessible land | 1.030 g → **1.00 g** | 12 | linear 894 km D; may be reshaped later (imaginative proportions allowed) |
| Tau Ceti e | body.tau_ceti.p3 | Planet | Lunara | 2,902.0 km R / 5,804.0 km D | **230 km R / 460 km D** | Fictional-system planet | dry, 100% accessible land | 0.830 g → **0.83 g** | 4 | linear 456 km D; may be reshaped later (imaginative proportions allowed) |
| Proxima d | body.proxima_centauri.p0 | Planet | Draxxor | 3,332.0 km R / 6,664.0 km D | **260 km R / 520 km D** | Fictional-system planet | dry, 100% accessible land | 0.820 g → **0.82 g** | 6 | linear 523 km D; may be reshaped later (imaginative proportions allowed) |
| Proxima b | body.proxima_centauri.p1 | Planet | Lunara | 7,670.0 km R / 15,340.0 km D | **600 km R / 1,200 km D** | Fictional-system planet | dry, 100% accessible land | 0.820 g → **0.82 g** | 12 | linear 1,204 km D; may be reshaped later (imaginative proportions allowed) |
| Proxima c | body.proxima_centauri.p2 | Planet | Lunara | 2,500.0 km R / 5,000.0 km D | **200 km R / 400 km D** | Fictional-system planet | dry, 100% accessible land | 0.350 g → **0.35 g** | 3 | linear 392 km D clamped to 400–1,400 km D; may be reshaped later (imaginative proportions allowed) |
| XS-9104 b | body.g93ce5fd0.p0 | Planet | Draxxor | 2,944.0 km R / 5,888.0 km D | **230 km R / 460 km D** | Fictional-system planet | dry, 100% accessible land | 0.740 g → **0.74 g** | 4 | linear 462 km D; may be reshaped later (imaginative proportions allowed) |
| XS-9104 c | body.g93ce5fd0.p1 | Planet | Bryndor | 4,696.0 km R / 9,392.0 km D | **370 km R / 740 km D** | Fictional-system planet | ice/snow, no liquid ocean in the PF scene (no SgtOcean) | 0.730 g → **0.73 g** | 11 | linear 737 km D; may be reshaped later (imaginative proportions allowed) |
| XS-9104 d | body.g93ce5fd0.p2 | Planet | Bryndor | 3,464.0 km R / 6,928.0 km D | **270 km R / 540 km D** | Fictional-system planet | ice/snow, no liquid ocean in the PF scene (no SgtOcean) | 0.630 g → **0.63 g** | 6 | linear 544 km D; may be reshaped later (imaginative proportions allowed) |
| XS-3787 b | body.g94ce6163.p0 | Planet | Draxxor | 3,143.0 km R / 6,286.0 km D | **245 km R / 490 km D** | Fictional-system planet | dry, 100% accessible land | 0.510 g → **0.51 g** | 5 | linear 493 km D; may be reshaped later (imaginative proportions allowed) |
| XS-3787 c | body.g94ce6163.p1 | Planet | Bryndor | 7,926.0 km R / 15,852.0 km D | **620 km R / 1,240 km D** | Fictional-system planet | ice/snow, no liquid ocean in the PF scene (no SgtOcean) | 0.210 g → **0.21 g** | 12 | linear 1,244 km D; may be reshaped later (imaginative proportions allowed) |
| XS-6970 b | body.g95ce62f6.p0 | Planet | Draxxor | 6,537.0 km R / 13,074.0 km D | **515 km R / 1,030 km D** | Fictional-system planet | dry, 100% accessible land | 0.830 g → **0.83 g** | 12 | linear 1,026 km D; may be reshaped later (imaginative proportions allowed) |
| XS-6970 c | body.g95ce62f6.p1 | Planet | Draxxor | 2,723.0 km R / 5,446.0 km D | **215 km R / 430 km D** | Fictional-system planet | dry, 100% accessible land | 0.810 g → **0.81 g** | 4 | linear 427 km D; may be reshaped later (imaginative proportions allowed) |
| Proto B2130 | body.proto_b2130.earthlike | Planet | Alythar | 10.0 km R / 20.0 km D | **500 km R / 1,000 km D** | Hero home world | ocean world (Alythar preset); land share ESTIMATE ~50%, must be measured | 1.000 g → **1.00 g** | 12 | Founder-approved 1,000 km D for the first PF integration test |
| Beta Sontarium | draft.body.68240890988a4f7fbf502eb62a505bb2 | Planet | Alythar | 1,737.4 km R / 3,474.8 km D | **135 km R / 270 km D** | Draft planet | ocean world (Alythar preset); land share ESTIMATE ~50%, must be measured | 1.000 g → **1.00 g** | 1 | linear from its 1,737.4 km R draft value |

Notes:
- [VERIFIED] The generator values come from the 4A body dump (_AgentBackups/pf_phase4a_20261216/runs/p4a_bodies_p4a_run4.csv). The 42 bodies are the ones mapped or provisional for PF.
- [ESTIMATE] The generated planets land between 400 and 1,240 km D.
- Gas giants (Jupiter 69,911 km R, Saturn 58,232 km R) stay orbit-only. On the same rule they would be ≈11,000 km D and ≈9,100 km D, so they remain far larger than the terrestrial worlds, but they get no PF surface.
- Venus (950 km D, dry Draxxor) and Proto both hit the 12-region cap. The Founder may want fewer regions on Venus.

## 2. Verified existing flight speeds and units

| Item | Value | Unit | Source |
|---|---|---|---|
| Ion top speed (main ship) | 2,000 | m/s | SpaceFlightSettings.asset:22; SpaceFlightSettings.cs:40 |
| Ion acceleration | 480 | m/s² | asset:23 |
| Boost | ×2.5 → **5,000 m/s** boosted ion; ramp 0.5 s, release 1.2 s, recharge 6 s; boostSeconds 0 = unlimited | – | asset:39–43; cs:61, 64 |
| Boost easing | above the cap, speed bleeds off exponentially (1 − e^(−3dt/1.2 s)); no snap | – | SpaceShipPilot.cs:616–617 |
| **Untargeted sublight (free cruise)** | **20,000** | m/s | asset:50 unlockedCruiseMps; SpaceShipPilot.cs:1323 (no target → max(1000, unlockedCruiseMps)) |
| Sublight with a tagged local target (station/asteroid) | **16,667** (0.5 AU/min × 2,000,000 m/AU ÷ 60) | m/s | asset:49 cruiseAUPerMinute; SpaceShipPilot.cs:1323; SpaceTargeting.cs:597 |
| Sublight on a plotted body route | distance ÷ (FTL jump seconds × tier multiplier 10× base → 4× best), floor 2 × ion = 4,000 m/s | m/s | SpaceFlightMath.cs:10–21, :72; SpaceShipPilot.cs:1318–1324 |
| Sublight spool / accel / decel | 1.5 s / 2.5 s / 2 s; log-speed ramp | s | asset:48, 52, 56; SpaceShipPilot.cs:480–496 |
| Sublight near a body | when close and not targeted, the cap fades from 20,000 m/s at 20 km AGL to ion max at 10 km AGL (smoothstep) | m/s | SpaceShipPilot.cs:491–495 |
| Sublight auto-drop | 6 body radii (space-map radius); close-up drop altitude 18 km | – | asset:53; asset approachScale dropAltitudeKm 18; TonysMoonApproach.cs:188 |
| **FTL in system** | timed jump, not a speed: 5–15 s over 0–30 AU, eased by a curve | s | ShipFtlSequence.cs:30–32, :53–57 |
| FTL interstellar | 25–45 s over 0–15 ly; spool ×2.5 | s | ShipFtlSequence.cs:61–67 |
| FTL fuel | full tank = 25 AU | AU | asset:78 |
| Approach taper (close-up) | below 2,000 m altitude, ion eases from 2,000 to 400 m/s (planetaryCruiseSpeed); boost multiplies this cap | m/s | TonysMoonApproach.cs:93–109; SpaceShipPilot.cs:596–597; asset approachScale |
| Landing-height cap (AGL gauge) | from the gauge ceiling (aglGaugeMaxM 10,000 m) down to the surface, eases ion max → 400 m/s landingSpeedCapMps; boost does **not** raise it | m/s | LandingHeightZone.cs:78–93, :133–135; SpaceShipPilot.cs:598–604 |
| Low-altitude cap | at or below 500 m AGL: 100 m/s cruise, 150 m/s boosted; eases out geometrically over 1,000 m | m/s | LandingHeightZone.cs:96–115; asset lowAltitude* fields; SpaceShipPilot.cs:605–613 |
| Body clearance | ships never get closer than 1.02 radii to a body centre | – | asset:35 |
| Rover top speed | 13.9 (50 km/h) | m/s | RoverVehicle.cs:38 |
| Walk / run | 4.5 / 9 | m/s | PffWalker.cs:27 |
| Shuttle | own ion block at 2,000 m/s with boost 2.5; launch needs the ship parked within ParkDistance × orbitHoldParkMultiple 2.5; tether 20 km; auto-return after 10 s; recall climb 40 m/s, cruise 80 m/s | m/s | asset:476–553; ShuttleFlight.cs:340–353 |
| PF dev rig (test scenes) | speed = altitude × gain 1 (4 m/s to 3e7 m/s) | m/s | PffFlight.cs:17, :79 |

**Anthony's "16.7k m/s" sublight memory** [VERIFIED]: 16,667 m/s exists. It is the sublight speed toward a tagged station or asteroid, and the value used for ETA estimates. **Untargeted** free sublight is **20,000 m/s**.

**Anthony's "600–700 m/s low on Proto"** [ESTIMATE from the verified formulas]: the landing-height cap gives 566 m/s at 2 km AGL, 650 at 2.5 km and 746 at 3 km. So 600–700 m/s is what the current code allows at about 2.2–2.8 km AGL. His memory matches the existing gauge curve. The table assumes the gauge latch shows at aglGaugeMaxM and that the craft is not inside the close-up 2 km taper.

| AGL | Cap, unboosted | Cap, full boost |
|---|---|---|
| 100 m | 100 m/s | 150 m/s |
| 500 m | 100 m/s | 150 m/s |
| 1,000 m | 445 m/s | 445 m/s |
| 1,500 m | 497 m/s | 497 m/s |
| 2,000 m | 566 m/s | 566 m/s |
| 2,500 m | 650 m/s | 650 m/s |
| 3,000 m | 746 m/s | 746 m/s |
| 5,000 m | 1,200 m/s | 1,200 m/s |
| 7,500 m | 1,750 m/s | 1,750 m/s |
| 10,000 m | 2,000 m/s | 2,000 m/s |

## 3. Proposed altitude-dependent flight regimes [RECOMMENDATION]

All altitudes scale with planet radius R. The Earth/Proto column uses R = 500 km.

```mermaid
flowchart TB
  DS["DEEP SPACE (space map, compressed)<br/>sublight 20,000 m/s untargeted · 16,667 tagged · FTL 5–15 s jumps<br/>UNCHANGED"]
  HI["HIGH ORBIT / DEPARTURE  4R – 6R  (2,000–3,000 km)<br/>exit: hold forward + climb → hand-off to existing sublight"]
  RO["RANGE ORBIT  2R – 4R  (1,000–2,000 km)<br/>soft lock · 5-min circuit at 2R · 31–52 km/s path speed"]
  TR["TRANSITION  0.2R – 2R  (100–1,000 km)<br/>log-eased speed 5,000 m/s ↔ Range Orbit speed"]
  SO["SUBORBITAL  10 km – 0.2R  (10–100 km)<br/>ion 2,000 / boost 5,000 m/s (existing)"]
  LO["LOW ALTITUDE  0.5 – 10 km<br/>existing gauge cap 445 → 2,000 m/s (600–700 m/s at ~2.5 km)"]
  SU["SURFACE / LANDING  0 – 500 m<br/>100 / 150 m/s, landing pad, touchdown (existing)"]
  DS <--> HI <--> RO <--> TR <--> SO <--> LO <--> SU
```

| Band | Altitude rule | Earth/Proto (R 500 km) | Max speed | Status |
|---|---|---|---|---|
| Surface / landing | 0–500 m AGL | same | 100 / 150 m/s | existing [VERIFIED] |
| Low altitude | 0.5–10 km AGL | same | 445–2,000 m/s (AGL-eased) | existing [VERIFIED]; keep |
| Suborbital | 10 km – 0.2R | 10–100 km | 2,000 / 5,000 m/s boosted | existing ion; keep |
| Transition | 0.2R – 2R | 100–1,000 km | log-lerp from 5,000 m/s to Range Orbit speed as altitude rises | new |
| **Range Orbit** | **2R – 4R** | **1,000–2,000 km** (Founder band, exact) | path speed for the target circuit time (section 5) | new |
| High orbit / departure | 4R – 6R | 2,000–3,000 km | Range Orbit speed, or sublight once the player engages it | new hand-off |
| Deep space | > 6R, or the space map | – | 20,000 / 16,667 m/s, FTL | existing; **untouched** |

## 4. Range Orbit altitude scaling [RECOMMENDATION]

Rule: **band = 2R to 4R above the surface.** It reproduces the Founder's 1,000–2,000 km exactly at Earth/Proto (R 500 km) and scales with every body. Every body then looks the same from the band [ESTIMATE]: it spans 38.9° at the bottom (2·asin(1/3)) and 23.1° at the top (2·asin(1/5)). Small moons don't vanish and large worlds don't fill the view.

Safety floor: the band bottom is at least the highest terrain + 20 km. That only matters below about 20 km R.

Circuit-time target: T = 5 min × sqrt(D / 1,000 km), clamped to 3–7 min, measured at the band bottom (2R). Small bodies get short laps and large worlds slightly longer ones.

## 5. Cruise speeds on the actual flight-path circumference

**Founder reference check: all six values are correct** [ESTIMATE, path R = 500 km + altitude; v = 2π(R+h) / 300 s]:

| Altitude | Path size | Path circumference | Speed for a 5-min circuit | Lap time at sublight 20,000 m/s |
|---|---|---|---|---|
| 0 km | 500 km R / 1,000 km D | 3,142 km | 10,472 m/s | 2.6 min |
| 100 km | 600 km R / 1,200 km D | 3,770 km | 12,566 m/s | 3.1 min |
| 500 km | 1,000 km R / 2,000 km D | 6,283 km | 20,944 m/s | 5.2 min |
| 1,000 km | 1,500 km R / 3,000 km D | 9,425 km | 31,416 m/s | 7.9 min |
| 1,500 km | 2,000 km R / 4,000 km D | 12,566 km | 41,888 m/s | 10.5 min |
| 2,000 km | 2,500 km R / 5,000 km D | 15,708 km | 52,360 m/s | 13.1 min |

Other body classes [ESTIMATE, the section 4 rule]:

| Class | Body size | Range Orbit band (altitude) | Circuit target | Speed at band bottom (2R) | Speed at 3R | Speed at band top (4R) | Lap at 20,000 m/s, band bottom |
|---|---|---|---|---|---|---|---|
| Asteroid (test only) | 20 km R / 40 km D | 40–80 km | 3.0 min | 2,094 m/s | 2,793 m/s | 3,491 m/s | 19 s |
| Small moon | 75 km R / 150 km D | 150–300 km | 3.0 min | 7,854 m/s | 10,472 m/s | 13,090 m/s | 71 s |
| Tony's Moon (proposed) | 100 km R / 200 km D | 200–400 km | 3.0 min | 10,472 m/s | 13,963 m/s | 17,453 m/s | 94 s |
| Moon | 135 km R / 270 km D | 270–540 km | 3.0 min | 14,137 m/s | 18,850 m/s | 23,562 m/s | 2.1 min |
| Mars | 265 km R / 530 km D | 530–1,060 km | 3.6 min | 22,871 m/s | 30,495 m/s | 38,119 m/s | 4.2 min |
| Earth / Proto reference | 500 km R / 1,000 km D | 1,000–2,000 km | 5.0 min | 31,416 m/s | 41,888 m/s | 52,360 m/s | 7.9 min |
| Larger fictional world | 700 km R / 1,400 km D | 1,400–2,800 km | 5.9 min | 37,172 m/s | 49,562 m/s | 61,953 m/s | 11.0 min |

**Key finding: conflict with deep-space speed** [ESTIMATE]:
- A 5-minute circuit at 1,000–2,000 km altitude around a 1,000 km D world needs **31–52 km/s**. That is faster than untargeted deep-space sublight (20 km/s).
- On Mars-sized and larger bodies, Range Orbit would be the fastest thing in the game.
- Above about 4.5 km/s at 1,000 km altitude, the speed is also beyond real orbital velocity. That is fine for gameplay, but it affects how the HUD should present speed.

Options (Founder decision):
- **A (recommended): allow it.** Range Orbit speed is planet-relative and only exists inside the soft lock. The HUD shows **orbit period and ground speed** (≈10.5 km/s ground track at Earth) instead of a raw m/s number that would compete with sublight. Deep-space sublight and FTL are not changed.
- **B: cap Range Orbit at 20,000 m/s.** An Earth/Proto lap becomes 7.9 min at 1,000 km and 13.1 min at 2,000 km.
- **C: lower the band to 1R–2R** (500–1,000 km at Earth). A 5-min lap then needs 20.9–31.4 km/s.

## 6. Smooth transitions and manual override [RECOMMENDATION]

Reuse patterns the pilot already has [VERIFIED]:
- log-speed ramps (SpaceFlightMath.LogLerp; SpaceShipPilot.cs:496)
- the exponential boost bleed (:617)
- retarget speed blend 3 s (asset:68)
- the cruise lock hold of 1.5 s (asset:58)
- the realign delay of 0.35 s (asset:59)
- the cruise break angle of 30° (asset:61)
- "reverse disengages" (asset:64)

Behaviour:
- **Engage:** only on player intent. The ship must be inside the band, roughly level (within ±15° of the local horizon) and holding forward for 1.5 s, with a HUD prompt. There is no automatic capture.
- **While locked:** altitude hold is a critically damped spring (time constant 4–6 s, vertical correction ≤ 2% of speed per second), so it follows the curve with no snap. The player keeps yaw (heading around the planet), roll and throttle. Pitch nudges altitude inside the band.
- **Leave deliberately:** pitch beyond ±30° for more than 0.35 s, reverse thrust, the disengage key, or leaving the band by more than 5% of its width. The lock releases and speed eases toward the new regime over about 3 s on a log curve, so there is no braking spike.
- **No snap back:** once the player leaves, a "player-released" latch stays set until the ship exits the band entirely and the player engages again.
- **Descending:** below 2R, the transition band log-eases speed down to 5,000 m/s by 0.2R. From there the existing ion, gauge and low-altitude caps take over unchanged.
- **Climbing out:** above 4R, speed holds and sublight becomes available through the existing key. Sublight's own spool and ramp handle the rest.
- **No overrides:** sublight, ion and FTL code paths stay unchanged. Range Orbit is a separate mode the pilot enters, like SublightCruise.

## 7. Mothership and shuttle implications (future; architecture only)

[VERIFIED] A shuttle system already exists (ShuttleFlight.cs, shuttle block in SpaceFlightSettings.asset:476–553):
- Launch requires the main ship Parked and not landed or docked, within ParkDistance × orbitHoldParkMultiple (2.5) of the body (ShuttleFlight.cs:340–353). ParkDistance uses parkOrbitRadii 1.6, which gives a 4R centre-distance limit.
- The shuttle has its own ion block (2,000 m/s, boost 2.5), a 20 km tether, auto-return and recall (climb 40 m/s, cruise 80 m/s).

Implications [RECOMMENDATION]:
1. A Range Orbit hold should count as a valid "orbit hold" for launch. A ship at 2R–4R altitude is 3R–5R from the centre, so the band top sits outside today's 4R limit. Either raise orbitHoldParkMultiple to about 3.2 or add a Range-Orbit-hold check.
2. The mothership in Range Orbit needs a station-keeping pose (fixed altitude and longitude, or a slow drift) stored planet-relative in doubles, so it survives scene and origin shifts.
3. The tether (20 km) and recall speeds (40–80 m/s) were designed for the old close-up. Descending 1,000–2,000 km needs the shuttle to fly the same transition, suborbital and low bands as the main ship. Recall at 80 m/s from 1,000 km would take 3.5 h, so it must use the same regime table.
4. Capable main ships can land, which uses the existing landing path. Shuttle and ship share one flight-regime component; no new shuttle physics.
5. Save hooks needed: mothership pose (body id + planet-relative double position) and shuttle state (deployed, landed, recalled).

## 8. Terrain, gravity, digging, coordinates and saves

**Terrain at 500 km R** [VERIFIED YAML + ESTIMATE]:

| Preset | Largest layer (globalSize / heightRange) | Total relief | Relief ÷ 500 km R | Problem at 500 km R |
|---|---|---|---|---|
| Lunara | 8,000 km / 8,000 m | ≈8.9 km | 1.8% | the 8,000 km tile is longer than the 3,142 km circumference, so continents vanish |
| Alythar | 5,000 km / 8,000 m | ≈8.6 km | 1.7% | same |
| Bryndor | 4,000 km / 6,000 m | ≈6.3 km | 1.3% | same |
| Draxxor | 1,910 km / 2,500 m | ≈2.6 km | 0.5% | OK |

For reference, real Moon relief is about 1.1% and Mars about 0.9% of radius.

The Phase 2 resize code scaled only the radius, sky, cloud and ocean, not the biome layers (PffSetup.cs:52–57). PFF_Lunara_500km kept the 8,000 km layer [VERIFIED].

[RECOMMENDATION] At load, scale only layers larger than 50 km: globalSize × f and heightRange × sqrt(f), where f = R_new / 5,000 km = 0.1 at Earth/Proto. That makes Lunara 800 km / 2,530 m, keeping relief at about 0.5–1%. Layers at or below 5 km stay untouched, so ground detail, walking and digging look identical. Water level must be re-checked per body; that is the land-share measurement test.

**Gravity** [RECOMMENDATION]: a gameplayGravityG field per body feeds the walker (today fixed 9.81, PffWalker.cs:27), dropped objects and any SgtGravitySphere. For SGT, Mass = g × R² / G is derived from the chosen g, never from radius alone. Alythar's current Earth mass at 5,000 km R gives about 15.9 m/s² [ESTIMATE].

**Digging** [VERIFIED]: 40 m patch, 12 m hole, 42 m spacing (PffSiteManager.cs:68, :307), C33 double-precision maths. All in absolute metres. [ESTIMATE] Curvature across 40 m at 500 km R is 0.0004 m, and at 60 km R (120 km D floor) 0.003 m. Excavation resolution does not depend on planet size.

**Planet-relative coordinates** [VERIFIED]:
- Sites are stored as unit direction vectors (PffSiteManager.cs:84–89), so they move with any radius.
- Dig ids are DA_x_y_z, quantised from direction × Radius (PffSiteManager.cs:289), so the same spot gets a new id at a new radius.
- The site registry file is reused whatever the terrain key (PffSiteCache.cs:43).
- Site records with a different key are marked Stale: kept, not replayed, not regenerated (PffSiteCache.cs:9–10, :64).
- TerrainKey = Body|R<radius>|<landscape>|v1 (PffSiteManager.cs:66).

**Records that would become invalid (Phase 4A test data only)** [VERIFIED by listing; nothing touched]:

| Location | Files | Terrain key | Effect of a radius change |
|---|---|---|---|
| A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\cache_run1\ | sites_PF_body.sol.{callisto,earth,mars,mercury,moon}.json (+ sites_PF_Lunara_Dig.json) | e.g. "PF:body.sol.earth\|R5000000\|SgtSphereLandscape\|v1" | 5 body registries are invalid for resized visits (directions reusable, but the land check was made at 5,000 km R). No .xps dig records exist for PF:body.* |
| ...\cache_run2\ | same 5 + Lunara_Dig | same | same |
| ...\cache_run3\ | mercury, moon + Lunara_Dig | same | same |
| ...\cache_run4\ | same 5 + Lunara_Dig | same | same |

Totals: 17 PF:body.* registries (5 + 5 + 2 + 5) plus 4 copies of sites_PF_Lunara_Dig.json. These are test-run caches written through the -cache argument into backups, not live game data.

**Not affected** if direct-open scenes stay at 5,000 km R [VERIFIED listing]. The live cache C:\Users\Teabagger\AppData\LocalLow\DefaultCompany\Xenoarch\PFF3Cache\ contains:
- sites_PF_Alythar_Dig.json, sites_PF_Bryndor_Descent.json, sites_PF_Lunara_Dig.json (all keyed R5000000)
- PF_Alythar_Dig\ (38 DA_*.xps)
- PF_Lunara_Dig\ (3 DA_*.xps)

The live cache has no PF:body.* records, so the live game has no Phase 4A data to invalidate today. I did not find the anthony_* caches in LocalLow or in Xenoarch_PF in this pass; they are presumably under the original A:\Xenoarch project. Leave them alone either way.

[RECOMMENDATION] For resized bodies, bump the key to v2 and the registry name to sites_<body>_R<radius>.json, so the old R5000000 files are left as they are rather than reused.

## 9. Performance and implementation risks

| Risk | Assessment |
|---|---|
| PF LOD / frame rate at 500 km R | [VERIFIED PHASE2 section 23] 500 km R Lunara: 494 fps on the surface, 2,088 pieces, 1,273 MB GPU memory, collider error 0.067 m. 50 km R: 561 fps, 0.024 m. Low risk. |
| Float precision at Range Orbit altitude | [ESTIMATE] The top of the band is up to 5R from the centre (2,500 km at Earth, 3,500 km for a 1,400 km D world). Float spacing at 2.5e6 m is 0.25 m, so this needs floating origin plus double planet-relative state. PF and CW already use doubles plus floating origin, and the Xenoarch ship uses SpaceFloatingOrigin (originShiftDistance 2,000 m, asset:120). |
| Origin-shift churn at 31–52 km/s | [ESTIMATE] With 2 km shifts that is 15–26 rebases per second, which risks hitches and broken trails. Use a larger shift distance in Range Orbit, or keep the ship at the origin and move the planet. Medium risk. |
| LOD refinement during descent | Phase 3 fast-arrival tests passed at up to 3,000 m/s descents (PffFastArrival.cs:34). The transition band must taper to 5,000 m/s or less before 0.2R. Needs a test. |
| Site streaming | registerKm 400 / releaseKm 600 are absolute (PffSiteManager.cs:32). The ground track at Range Orbit is about 10 km/s, so register only below the transition band. |
| HUD and speed meaning | Range Orbit speed exceeding sublight (section 5). Show period and ground speed. |
| Space map vs surface size | The space map shows Earth at ≈36.7 km R while the surface is 500 km R; the scene transition hides the change. Keep them separate (Founder decision 5). |
| Small bodies | Below 120 km D the asteroid test comes first. Tony's Moon at 200 km D is inside the tested range. |
| Proto's original geography | Proto's hand-authored data (ProtoB2130, 10 km R) is not reused at 1,000 km D. The PF test uses the Alythar preset. |

## 10. Implementation sequence and acceptance tests [RECOMMENDATION]

Nothing starts until the Founder authorizes it explicitly.

1. **Per-body data table**: diameter, gravity, land share and importance in a project-owned ScriptableObject. Test: every one of the 42 ids resolves, and R = D/2 is derived in one place.
2. **Adapter applies the radius at load** for PF:<bodyId> visits only. Direct-open scenes stay at 5,000 km R. Test: the 4A suite logs landscape, sky, cloud and ocean radius per body within 1 m. Direct-open PFF3_Lunara_Dig and PFF3_Alythar_Dig load their 41 DA_*.xps records as not Stale.
3. **Macro-layer scaling and land-share measurement.** Test: sample about 10,000 directions per body for the above-water fraction. Screenshots from 2R and at 2 m AGL for each preset at 1,000 km D.
4. **Gameplay gravity.** Test: walker jump height matches the chosen g within 5%.
5. **Key and registry versioning.** Test: visit, dig, leave, revisit gives an identical hash. The R5000000 files stay byte-identical.
6. **Proto at 1,000 km D (Alythar preset)** integration test, then an Anthony play-test.
7. **Flight regime component**: transition band plus Range Orbit soft lock. Tests:
   - engage needs intent
   - leaving releases within 0.35 s
   - no recapture without re-engaging
   - altitude stays within ±2% of the band width for 60 s of hands-off flight
   - speed changes never exceed the log-ramp limits (no single-frame change above 5%)
   - sublight, ion and FTL numbers in section 2 are unchanged (regression check)
8. **Circuit timing.** Test: a lap at the band bottom comes within ±5% of target for Earth/Proto (5.0 min), Mars (3.6 min) and Moon (3.0 min).
9. **Descent**: Range Orbit to touchdown under 4 min at Earth/Proto with no LOD stall over 50 ms. Low altitude at 2–3 km AGL runs at 566–746 m/s.
10. **Regional site generation**, preserving existing data. Test: 4–8 sites per region, rover hop 2–6 min, ship hop between regions 1–5 min.
11. **Asteroid test (proposed, not run)**: Lunara copies at 50, 25 and 10 km D (25 / 12.5 / 5 km R). Measure surface fps, collider error, dig at 42 m spacing, curvature on foot and walker stability. Pass if within 10% of the 50 km R baseline and collider error under 0.05 m.
12. **Shuttle and mothership hooks** (later phase): Range Orbit counts as an orbit hold; regime-aware recall.

Report each step as Implemented / Compiled / Runtime-tested / Visually verified, separately.

### Decisions still needing Founder approval
1. **The revised 42-body table** in section 1, including the 120 km D floor for small Sol bodies and the 400–1,400 km D clamp for fictional systems.
2. **Tony's Moon at 200 km D.** Linear would be 44 km D, smaller than today's 120 km D; the original scene is kept until reviewed.
3. **Range Orbit band rule** 2R–4R, which equals the Founder's 1,000–2,000 km at Earth.
4. **Range Orbit faster than deep-space sublight**: Option A, B or C in section 5.
5. **Circuit-time scaling**: T = 5 min × sqrt(D/1,000), 3–7 min.
6. **Gravity**: real g clamped to 0.15–1.0 g, per body.
7. **Region formula and density**, and whether Venus and other dry worlds should hit the cap.
8. **Invalidating the 21 Phase 4A test registry files** listed in section 8.
9. **Shuttle / mothership**: accept the Range Orbit hold as an orbit hold (later phase).
10. **Authorization to begin implementation** (step 1 onward).

## What could not be verified
- Water and land share at the new radius for Alythar-preset bodies (Earth, Proto and others). It needs the sampling test.
- The exact AGL-gauge latch altitudes (ShowAltitudeM / HideAltitudeM constants). The low-altitude table assumes the gauge ceiling is aglGaugeMaxM 10,000 m.
- Where the anthony_* caches live.
- All speeds and times here come from code and formulas. Nothing was flown or play-tested in this pass.
