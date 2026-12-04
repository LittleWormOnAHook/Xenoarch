# Xenoarch/Glass

Single-pass URP transparent specular glass with optional effect layers.

## Use
1. Swap `M_Xenoarch_Glass_Inner` onto `Glass_Interior` and `M_Xenoarch_Glass_Outer` onto `Glass` (your own swap; nothing is assigned for you).
2. Add `XenoarchGlassFX` (Add Component > Xenoarch > Glass FX) on the canopy object. It finds both renderers and drives them with
   MaterialPropertyBlocks, so the shared materials are never changed.
3. Effects are off or subtle by default. Effects Intensity on the material (and on the component) scales all layers.

## Layers (material sliders; all skipped at 0)
- Moisture (inner): edge fog, droplets, slow drips, animated fade. Needs a pane edge: UV edge by default; the FX component switches it to object bounds.
- Dirt / Dust, Rain (Wetness), Ice crystals (Cold), Scratches, Impact Crack, HUD tint, Heat haze.
- "Blur / Refraction" keyword needs Opaque Texture on the URP asset (it is on in PC_RPAsset): blurs fog/frost and refracts through drops.
- Normal map is optional, off, and defaults to 0.05 strength.

## Per body
`XenoarchGlassFX.Wetness` / `Cold` / `SetClimate()` take 0-1 targets. With "Auto From Body" it reads the nearest body (WeatherProfile
temperature / pressure / rain, else EnvironmentProfile) and fades in on arrival and out on departure.
