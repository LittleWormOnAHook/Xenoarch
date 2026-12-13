# Constellation RCS and naming — plan

Visual-only directional thrusters on the Constellation (`Mark_1_StandMode`, including the 3P copy from `SpaceSystemBuilder.EnsureShipModel`). Anthony places the mount empties on the outer hull. No physics change. Planning size: ~72 × 31 × 88 m.

## 1. Pilot inputs (as coded)

`SpaceShipPilot` + `SpaceFlightSettings.KeySettings`. Same map for the Constellation and the shuttle (A/D = yaw, Q/E = roll).

| Action | Keys / mouse | Public signal today |
|---|---|---|
| Forward / reverse | W / S | `Thrust.z` |
| Strafe left / right | Z / X | `Thrust.x` |
| Up / down | Space / Left Ctrl | `Thrust.y` |
| Yaw left / right | A / D | `KeyYawRoll.x` (keys only) |
| Roll right / left | Q / E | `KeyYawRoll.y` (keys only) |
| Pitch | *No pitch keys* (unbound) | — |

Mouse and view:

- **1P helm:** mouse Y pitches the nose (eases back when the mouse stops). Mouse X looks around the cockpit, it does not yaw. Hold **C** to look up/down without pitching.
- **3P chase:** mouse moves a lead reticle; the ship follows (mouse X = yaw, mouse Y = pitch). Hold **Left Alt** to orbit the camera only (and it zeros vertical thrust). Mouse wheel: 4 zoom steps. **V** toggles 1P / 3P.
- **Q/E are swapped** on purpose (t673u): Q = roll right (clockwise from the cockpit), E = roll left. HUD still says "Q/E roll".
- Left Shift is boost / sublight, not RCS.

RCS must follow **mouse pitch and 3P stick yaw/pitch**, not just `KeyYawRoll`. Add a public `TurnCommand` (pitch, yaw, roll in −1..1, including mouse) and drive jets from `Thrust` + `TurnCommand` after the existing deadzone / spool. Main afterburners (`SpaceThrusterFx`) already cover forward W; RCS should not double them.

## 2. Layout — 16 mounts, 4 corner quads

Four clusters at the visual corners (fore-left, fore-right, aft-left, aft-right). Each cluster has four nozzles: **Up, Down, Out** (outboard), and **Fore** (front) or **Aft** (rear). That covers pitch, yaw, roll, up/down, strafe, and reverse/braking. Optional later: mid-ship Up/Down packs for a fuller roll.

**Prefab axes (confirm when placing):** like the shuttle, the Constellation's nose is **−Z** (cockpit at about z −33; 3P yaw offset is 180°). Up = +Y. From the cockpit, looking forward: **right / starboard = +X**, **left / port = −X**.

Parent all empties under `RCS_Mounts` on the **`Mark_1_StandMode` prefab** (not only the `Ship_Starter` instance). The 3P copy is a fresh prefab instance, so scene-only empties will not appear in space.

Each empty: sit it on the outer skin, local **+Z = exhaust** (flame direction). With `autoOrient` on, Play will fix rotation from the name if a mount is left unrotated.

Fire direction below is **exhaust** (the visible flame). A nozzle fires when any listed input is active; intensity is the sum, clamped.

| Mount | Exhaust (prefab local) | Fires on |
|---|---|---|
| `RCS_FL_Up` | +Y (up) | Pitch down; roll left (E); down (Ctrl) |
| `RCS_FL_Down` | −Y (down) | Pitch up; roll right (Q); up (Space) |
| `RCS_FL_Fore` | −Z (out the nose) | Yaw right (D / 3P mouse right); reverse (S) |
| `RCS_FL_Out` | −X (out port) | Yaw right (D / 3P mouse right); strafe right (X) |
| `RCS_FR_Up` | +Y | Pitch down; roll right (Q); down (Ctrl) |
| `RCS_FR_Down` | −Y | Pitch up; roll left (E); up (Space) |
| `RCS_FR_Fore` | −Z | Yaw left (A / 3P mouse left); reverse (S) |
| `RCS_FR_Out` | +X (out starboard) | Yaw left (A / 3P mouse left); strafe left (Z) |
| `RCS_AL_Up` | +Y | Pitch up; roll left (E); down (Ctrl) |
| `RCS_AL_Down` | −Y | Pitch down; roll right (Q); up (Space) |
| `RCS_AL_Aft` | +Z (out the tail) | Yaw left (A / 3P mouse left); *(W left to the mains)* |
| `RCS_AL_Out` | −X | Yaw left (A / 3P mouse left); strafe right (X) |
| `RCS_AR_Up` | +Y | Pitch up; roll right (Q); down (Ctrl) |
| `RCS_AR_Down` | −Y | Pitch down; roll left (E); up (Space) |
| `RCS_AR_Aft` | +Z | Yaw right (D / 3P mouse right); *(W left to the mains)* |
| `RCS_AR_Out` | +X | Yaw right (D / 3P mouse right); strafe left (Z) |

Examples: Space = all eight Down nozzles. Q (roll right) = FL/AL Down + FR/AR Up. S (brake) = FL_Fore + FR_Fore. W does not fire RCS.

## 3. How the effect works

New `SpaceRcsFx` on the `[Ship Exterior]` wrapper, bound from `EnsureShipModel` next to `SpaceThrusterFx`. Finds children named `RCS_*`, parses station + direction, and in LateUpdate reads the pilot's `Thrust` / `TurnCommand`.

Look: short repeating **puffs** while the input is held (burst emission, not a long main-engine flame), plus a brief unshadowed point light, then a fast fade. Drive colour can follow the mains (Ion amber / Sublight cyan / FTL violet) or stay warm amber.

**Reuse (do not edit vendor prefabs):**

- `Assets/_Project/Art/VFX/Space/M_SpaceAfterburner_Additive.mat` + `T_SpaceAfterburner_Soft.png` — already the 3P afterburner material.
- Creepy Cat `Particle_Afterburner_Small` as a visual reference; spawn a **project** puff (or a runtime copy of that setup) scaled down. The ship's four `Particle_Afterburner_Big` systems stay mains-only.
- `SpaceThrusterFx.SetupAdditive` / `SoftTexture` as the fallback (URP Particles/Unlit, additive, no Z-write).
- `SpaceThrusterAudio` already adds a little turn hiss (`turnScale` 0.12). Optional later: a quiet puff one-shot. Not required for v1.

**Perf and shadows:**

- One pooled particle system per mount (16). Low burst count, cap on-screen size, no shadow-casting renderers.
- Lights: `LightShadows.None` (same rule as the afterburners; `ShipShadowBudget` allows at most 8 shadowed spots, and RCS must not take any). Default **max 4** simultaneous short-range lights.
- **3P: on. 1P helm: off by default** (`cockpitVisibility = 0`), with a 0–1 slider if hull jets should show through the glass later.
- The parked mothership copy (shuttle out) does not fire. Idle RCS stays off.

No prefab/scene code hookup beyond the named empties. The component stays off the prefab itself.

## 4. Tunables and Studio

New `SpaceFlightSettings.RcsFxSettings rcsFx`. Add a **RCS FX** tab under existing Studio category **Ship & Flight**, next to **Thruster FX**. Mark amount-like fields with `[StudioAmount]` and `[StudioRange]` so Default / Subtle / Extreme presets work (Extreme already scales amount fields by `extremeScale`, default 2.5).

| Field | Default (wide range) | Extreme preset feel |
|---|---|---|
| `enabled` | on | on |
| `namePrefix` | `RCS_` | — |
| `autoOrient` | on | — |
| `deadzone` | 0.06 (0–0.4) | 0 |
| `response` | 0.08 s (0–1) | near-instant |
| `burstInterval` | 0.08 s | very fast / almost continuous |
| `sizeScale` | ~0.35 of the small afterburner | huge plumes |
| `lifetime` / `emission` / `brightness` | short, dim, readable in 3P | overbright |
| `maxScreenSize` | ~0.04 | 0.15+ |
| `lightIntensity` / `lightRange` / `maxLights` | modest, max 4, 0 = no lights | bright, max 8 |
| `cockpitVisibility` | 0 | 1 (visible in 1P) |
| `followDriveColor` | on | on |
| `soundVolume` | 0 (v1) | audible hiss |

## 5. Naming: "the Constellation"

**"Constellation Mk I" is already the official display name** (`Ship_ConstellationMk1.asset`, `ShipDefinition.displayName`, and the SYSTEMS cockpit screen). Toasts, load screens, the dock prompt, and the 3P target POI already go through `ShuttleFlight.MothershipName`, which reads that display name (fallback `"mothership"` if it is empty).

**Ask:** keep **Constellation Mk I**, or shorten in-game text to **Constellation** / **the Constellation**? Recommendation: spoken/UI sentences use "the Constellation"; the formal plaque / SYSTEMS header can stay "Constellation Mk I" if you want the mark. One source of truth: `ShipDefinition.displayName`, plus a short label for tight HUD cells.

### Change these (user-facing, names this ship)

| File | Line | Current text |
|---|---|---|
| `Scripts/Runtime/Space/ShuttleDashDisplays.cs` | 725 | Hardcoded dash label `MOTHERSHIP` (the only UI that still says that word) |
| `Scripts/Runtime/Ship/CockpitFtlDisplays.cs` | 606 | Hardcoded `CONSTELLATION MK I` — should read `displayName` so it stays in sync |
| `Scripts/Runtime/Space/ShuttleFlight.cs` | 124 | Fallback `"mothership"` → the chosen display name |
| `Scripts/Runtime/UI/InventoryWindow.cs` | 232 | `...return to the mothership? The shuttle stays parked on the surface.` |
| `Scripts/Editor/XenoarchPhase1BSetup.cs` | 130 | Setup default `"Constellation Mk I"` — only if the display name changes |

These already use `MothershipName` (they update themselves if `displayName` changes):

- `ShuttleFlight.cs` 214, 381, 459, 475, 481 — toasts, launch card, `{Name} shuttle bay`, "Recovered aboard the {Name}."
- `SpaceDocking.cs` 66, 102 — `G: Dock with the {Name}`, `Press [G] to dock — {Name}`
- `InventoryWindow.cs` 550 — `...m from {MothershipName}`
- `SpaceTargetHud.cs` 466–470 — 3P POI label

### Optional wording ("the ship" meaning this vessel)

Generic "the ship" / "aboard the ship" is everywhere (journals, craft toasts, overflow, objectives, "Return to Ship"). It still reads fine next to "the shuttle". A naming pass can switch the ones that clearly mean this hull, for example:

- `InventoryWindow.cs` 222, 223, 226, 233, 236, 326, 328, 557 — "Return to Ship…" / "Couldn't return to the ship." / "In the ship's shuttle bay"
- `ReturnToShipInteractable.cs` 10 — prompt `Return to ship`
- `ShuttleInteractable.cs` 10, 31 — `Board shuttle: return to ship` / `Send the shuttle back to orbit`
- `ShipTravel.cs` 102 — load title `Returning to the ship`
- `ObjectiveService.cs` 455, 459, 463, 469 — "Return to the ship and…"
- `Journal_ship_shuttle.asset` 20 — "The ship stays in orbit… return to the ship."
- Other journals and craft/lab toasts: "aboard the ship", "the ship's lab / workshop / engines"

Leave "Take Shuttle" and shuttle-only prompts as they are.

### Do not rename (internal)

Prefab / scene: `Mark_1_StandMode`, `Mark_1_FlyMode`, `Mark_1_Fake`, `Mark_2 Shuttle`, `Ship_Starter`, `Spaceship_Constellation_Body_1`, vendor `...Constellation_R1` paths. Asset / id: `Ship_ConstellationMk1`, `ship.constellation_mk1`. APIs: `MothershipName`, `DistanceToMothership`, `RestoreMothership`, `TryReturnToMothership`, `MothershipDock`, etc. Compass mark id `"mothership"` (the compass only shows a distance, not that word). Debug / comments / tooltips.

**"Mk I" on tools and the lab is not the ship** — Handheld Surface Scanner Mk I, Depth Probe Mk I, "LAB IDLE · MK I", etc. Leave those.

No UXML/USS strings name this ship.

## 6. Open questions

1. Display name: **Constellation** or **Constellation Mk I** (already in data and on the SYSTEMS screen)?
2. Is the 16-mount, 4-corner layout enough, or do you also want mid-ship packs?
3. 1P helm: keep RCS **off**, or slightly visible through the windows?
4. You'll place the empties on the **`Mark_1_StandMode` prefab**, so the 3P copy gets them — yes?

Once those are settled: you place the 16 empties, then the code + Studio tab can go in (no bake, no scene work unless you also want them saved on `Ship_Starter`).
