# Xenoarch/Glass

URP transparent specular glass with optional effect layers. Two passes: a multiplicative transmission tint (so the tint colour
really colours what you see through the pane) and the lit pass (premultiplied alpha).

## Use
- `M_Xenoarch_Glass_Inner` is on `Glass_Interior` (Cull Back, queue 3001), `M_Xenoarch_Glass_Outer` is on `Glass` / `Glass_Outer` (Cull Off, queue 3000). The two meshes in Mark_1_StandMode share the same transform, so a small gap (slightly smaller interior) avoids z-fighting; do not rely on queue alone.
- `XenoarchGlassFX` sits on the canopy parent. It finds both renderers and drives them with MaterialPropertyBlocks, so the shared
  materials are never changed. In Edit mode it does not overwrite effect amounts (Preview overrides is opt-in). In Play, every effect
  starts at 0 and ramps to the material slider as the peak when triggered. Rain (Wetness) is outer only; ice (Cold) goes to both (inner scaled by "Inner Frost");
  moisture and edge fog go to the inner pane only.
- The outer pane is double sided: seen from the cockpit you see its effects (rain, ice, dirt, dust) but no cabin reflection
  ("Reflection Seen From Behind" = 0). Both panes keep the same property set.

## Surface
- Tint colour: RGB colours the glass, alpha is clarity. "Tint Absorption Strength" scales the transmitted tint with Base Opacity and Thickness, "Tint Body Color" adds the body colour.
- Base alpha = tint.a * Base Opacity (+ capped absorption and "Edge Opacity (Fresnel)"). Effects add their own coverage on top.
- Reflection Source: Gradient Sky (default, never shows scene probes or dark world shapes), Scene Probes (Unity probes: in Play the glass
  uses the runtime cabin / exterior glass probes), Custom Cubemap. "Reflection Max Brightness" and "Direct Light Max Brightness" clamp glare.
- Specular Color tints both sun glints and environment reflections (including the edges). Black turns them off; the default 0.04 grey is clear-glass dielectric. The inner material is currently white, so facing reflections there are strong.
- Specular (0-8, default 1) scales direct-light glints. Reflection (0-8, default 1) scales the environment / cube / gradient reflection, including grazing edges. These are not overwritten by the FX script.
- From inside the ship, the outer pane still hides its reflections unless you raise "Reflection Seen From Behind". Tune Specular / Reflection / Specular Color on the inner pane for the cockpit view, or on the outer pane while looking at the ship from outside.
- Reflections and specular are not multiplied by Base Opacity (premultiplied lit pass: body * alpha, reflections added). Schlick Fresnel (Specular Color as F0, power / facing / grazing sliders) keeps facing panes clear and edges reflective. Default reflection source is still Gradient Sky (no URP probe sampling).
- "Enable Effect Layers" is a material keyword. The FX script cannot turn it back on and never writes the shared materials. Leave it on so Play-mode rain, frost, cracks and flight effects can appear.
- No shadows are received and no screen space occlusion is applied (own lighting, not the Lit shader).

## Layers (each has its own Opacity slider; all skipped at 0)
- Moisture (inner): Fog Opacity, Droplet Opacity. Needs a pane edge: Object Bounds (default, set by the FX component).
- Dirt, Dust, Rain (Wetness), Ice crystals (Cold), Scratches, Impact Crack, HUD tint, Heat haze.
- "Effect Self-Light" keeps layers readable in a dark cabin.
- "Blur / Refraction" keyword needs Opaque Texture on the URP asset (it is on in PC_RPAsset): blurs fog/frost and refracts through drops.
- Normal map is optional, off, and defaults to 0.05 strength.

## Per body
`XenoarchGlassFX.Wetness` / `Cold` / `SetClimate()` take 0-1 targets. With "Auto From Body" it reads the nearest body (WeatherProfile
temperature / pressure / rain, else EnvironmentProfile) and fades in on arrival and out on departure.

## Xenoarch/Glass 2
`Xenoarch_Glass2.shader` is the original version exactly as committed in 9272fd5 (shader name "Xenoarch/Glass 2"), kept for comparison. No materials use it.
## Per-effect colours, edges, projection (Dec 2026)
- Every layer has its own HDR colour: Fog Tint, Droplet Color + Drip Trail Color (moisture), Dirt Color + Dirt Streak Color, Dust Color, Rain Drop Color + Rain Streak Color, Frost Color, Scratch Color, Crack Color, HUD Color, Heat Tint. Defaults equal the previous look. Values above 1 glow slightly (Effect Self-Light).
- Dirt, Dust, Rain, Frost, Scratch and Heat each have Edge Mode (Whole Pane / Near Edges Only / Away From Edges), Edge Width and Edge Softness. Moisture keeps its own Edge Width; Frost also keeps Edge Reach.
- Drop Size Variation (Rain and Moisture) mixes many small drops with a few large ones.
- Effect Projection: "Surface Axis" (default) maps every pattern from object-space position along the dominant axis of the surface, with no per-pixel frame, so nothing stretches on the curved front. "Legacy Normal Frame" is the old behaviour.

## Real droplet textures, flow, live reflections (Dec 2026)
- **Droplet textures** (`Textures/`, see `Textures/CREDITS.md` for sources and licences): `Textured Drops` (default 1 on both materials) draws every bead and rolling drop from a sprite atlas (irregular round/oval/teardrop shapes with real edge refraction) and trails from a rivulet texture; `Micro Droplets` adds a fine CC0 droplet layer (moisture fog and rain). Rain motion is unchanged. Set `Textured Drops` and `Micro Droplets Amount` to 0 for the old procedural look.
- **Flow**: drops run along `Physics.gravity` projected onto the glass surface (Gravity Source = World on `XenoarchGlassFX`; Cabin uses Gravity Local). Airflow only bends them while the ship moves through an atmosphere: amount = speed / Airflow Full Speed x density x in-atmosphere, direction = opposite the ship's velocity relative to the cabin. Below ~3 % airflow the flow is exactly gravity.
- **Live reflections** (Play only, `XenoarchGlassFX.liveReflection`): the glass uses its own hidden camera and cube RenderTexture, not a ReflectionProbe, so URP never blends it and scene probes cannot cause dark spots. Inner pane: cabin capture from the cockpit helm, box projected, while the player is aboard. Outer pane: exterior capture only while the player is on foot outside the ship. Time sliced (Faces Per Second, Resolution). Without a capture (Edit mode, other pane state, not ready yet) the material's own Reflection Source (gradient) is used.
## Impact cracks, Plexstone Glass in flight (Dec 2026, ZEN-107)
- **Why the old crack vanished**: it was drawn in the pane-UV plane from Object Bounds, and the thin bounds axis of the canopy is vertical, so the crack was painted on the roof projection instead of the front glass. The old `_Crack`, `_CrackCenter`, `_CrackScale` are removed.
- **Cracks**: up to 4 at once (`XenoarchGlassFX.cracks`), laid out around a 3D impact point on the outer pane's mesh (object space, independent of UVs, no stretching), random seed / size / radial-arm count / spider-web ring share per crack. Seen from the cockpit through the inner pane (`Inner Visibility`). Each crack grows, holds for `Heal Delay`, then heals over `Heal Duration` with a cyan shimmer front travelling along the lines. Colours, line width, shimmer strength, impact rates (per minute per hazard) and volumes are on the component.
- **Triggers**: `XenoarchGlassFX.Impact(worldPoint, strength)` (nearest glass point), `ImpactRandom(strength)`, inspector context menu `Cracks/Test impact (Play mode)`. Automatic random impacts from `GlassFlightSensor`: storm weather (wind / dust / ash / dust devils, scaled by atmosphere density), belt fields (`BeltFieldDirector.ActiveDensity`), ring debris (`PlanetRingDebris.Proximity01`), fast flight in thick atmosphere. Belt / ring / atmosphere impacts scale with ship speed (`Speed For Full Rate`).
- **Sound**: `Impact Clip` / `Heal Clip` slots; empty = a short generated glass crackle and a soft chime shimmer (procedural, nothing from vendor packs is referenced). Plain AudioSources, no mixer.
- **Flight wiring** (`XenoarchGlassFX.flight`, all polled from existing directors, a few static reads per frame): atmosphere-entry heat + plasma (speed squared x air density x depth in the atmosphere, plus the `TonysMoonEntryFx` veil for atmospheric looks; heat dries rain and melts frost), Sol heat zone (`SpaceSolarHeat.Heat01`), speed streaks for ion boost / sublight / FTL wind-up, spool, jump and drop (`_Warp` layer), cloud wetness and descent condensation, surface-wind airflow, dust / mud kick-up from the landing / take-off blast (`LandingHeightZone.AglMeters`, `TonysMoonLanding` touchdown and lift-off bursts), frost on cold bodies (existing). Sky-side effects go to the outer pane; the cabin pane only gets a faint heat glow and condensation.
