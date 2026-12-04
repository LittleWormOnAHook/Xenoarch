# Xenoarch/Glass

URP transparent specular glass with optional effect layers. Two passes: a multiplicative transmission tint (so the tint colour
really colours what you see through the pane) and the lit pass (premultiplied alpha).

## Use
- `M_Xenoarch_Glass_Inner` is on `Glass_Interior` (cull front), `M_Xenoarch_Glass_Outer` is on `Glass` (cull off) inside the Mark_1_StandMode prefab.
- `XenoarchGlassFX` sits on the canopy parent. It finds both renderers and drives them with MaterialPropertyBlocks, so the shared
  materials are never changed. Rain and rolling water (Wetness) go to the outer pane only; ice (Cold) goes to both (inner scaled by "Inner Frost");
  moisture and edge fog go to the inner pane only.
- The outer pane is double sided: seen from the cockpit you see its effects (rain, ice, dirt, dust) but no cabin reflection
  ("Reflection Seen From Behind" = 0). Both panes keep the same property set.

## Surface
- Tint colour: RGB colours the glass, alpha is clarity. "Tint Absorption Strength" scales the transmitted tint with Base Opacity and Thickness, "Tint Body Color" adds the body colour.
- Base alpha = tint.a * Base Opacity (+ capped absorption and "Edge Opacity (Fresnel)"). Effects add their own coverage on top.
- Reflection Source: Gradient Sky (default, never shows scene probes or dark world shapes), Scene Probes (Unity probes: in Play the glass
  uses the runtime cabin / exterior glass probes), Custom Cubemap. "Reflection Max Brightness" and "Direct Light Max Brightness" clamp glare.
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
