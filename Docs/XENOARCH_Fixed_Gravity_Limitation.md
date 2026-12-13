# XENOARCH: Fixed-Gravity Limitation (seamless planetary surfaces)

_Recorded 2026-12-08 at Anthony's request (t1294u). Documentation only: nothing here changes code, and the current behaviour stays as it is. Source: static reading of the code as on disk on 2026-12-08; not play-tested by the agent._

## What the code does today

On a seamless landing, gravity is **one fixed world-space vector**, not a field that points at the planet's centre.

| Where | What happens |
|---|---|
| `Assets/_Project/Scripts/Runtime/Space/TonysMoonLandedFrame.cs` (~line 700, ramp exit) | When the player steps off the ship it saves the current values, then sets `Physics.gravity = (0, -g, 0)` and the first-person controller's `gravity = g`. `RestoreGravity()` (~line 718) puts the saved values back when the player re-boards. |
| `Assets/_Project/Scripts/Runtime/Space/TonysMoonVisit.cs` (~line 158, airlock exit) | Same swap for the airlock path; restored at ~lines 597 and 614. |
| `g` in both places | `Mathf.Max(0.4f, TonysMoonIds.GravityG * 9.81f)`, with `TonysMoonIds.GravityG = 0.045f` (`Runtime/Galaxy/TonysMoonIds.cs`), so about 0.44 m/s². |
| Why "down" is right near the ship | `TonysMoonLandedFrame` re-poses the moon so the radial at the landing site is world +Y. World −Y is then "toward the planet centre" at that point only. |

## Where this stops being correct

- **Distance from the landing site.** On the ~60 km Tony's Moon close-up, the true local "down" tilts away from world −Y by about 1° per ~1 km walked (angle ≈ distance / radius). For the walk distances in use now this is small; it grows with long rover drives or walks.
- **Anything that isn't re-posed.** Objects that rely on `Physics.gravity` far from the landed radial (thrown items, rigidbody debris, a rover far away) fall slightly sideways relative to the surface.
- **The rover.** Section 10 of the roadmap already lists that the rover takes its gravity from `EnvironmentDirector.Current` (ship environment, about 1 g), so it does not use moon gravity on seamless landings. That design decision is still open.
- **A body-agnostic future.** Other seamless bodies (Earth's Moon, Mars, Ceres, Europa) get the same fixed-vector behaviour unless a radial gravity source is added. Irregular bodies (no sphere) need body-local gravity in any case.
- **Voxel excavation (experimental, Phase 0+).** Debris or physics props in dug tunnels use the same fixed vector. Inside a 32 m patch near the ship the error is negligible (well under 0.1°).

## Options for later (not approved, not started)

1. **Radial gravity per body.** A small `IGravitySource` keyed by the seamless body: `g * normalize(bodyCentre - position)`. Rigidbodies use a custom force with `useGravity = false`; the character controller takes its "up" from the same source.
2. **Re-anchor the landed frame.** Re-pose the moon again when the player has moved a set distance from the last anchor, so world −Y stays close to local down. This is cheap but causes a visible re-pose step and moves every world-space object.
3. **Keep as is, with a cap.** Accept the error within a radius (for example 1-2 km from the anchor) and log a warning beyond it.

## Constraints for any fix

Preserve existing gravity, flight, landing, rover and terrain behaviour (t1294u). Do not modify `Assets/Plugins/CW`. Measure before and after in a Development Player.
