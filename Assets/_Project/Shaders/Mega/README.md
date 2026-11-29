# Xenoarch Mega Shaders (URP 17.4 / Unity 6000.4)

Hand-written HLSL. Features switch on with keywords set by the material inspector, and Unity only compiles the
feature combinations that materials actually use. Water, sky, UI and VFX keep their own shaders.

| Shader | Use for |
|---|---|
| `Xenoarch/Mega Lit` | Almost every lit surface: ship interiors, hull, props, rocks, terrain meshes, foliage, artifacts |
| `Xenoarch/Mega Lit Tessellated` | Hero close-up surfaces that need real displacement (rocks, regolith, rivets). Falls back to Mega Lit on GPUs without tessellation |
| `Xenoarch/Mega Unlit` | Screens, signage, emissive strips, holograms, glow cards |
| `Xenoarch/Mega Decal` | URP Decal Projector decals (stencils, scorch, grime, warning stripes, emissive markings) |

## Features (Mega Lit)
- **Workflow**: Metallic, using a packed Mask Map (R metal, G AO, B detail mask, A smoothness), or Specular (RGB spec, A smoothness).
- **Surface**: opaque, cutout or transparent (alpha / premultiply / additive / multiply), with one- or two-sided rendering and back-face normal flip.
- **Mapping**: UV, Triplanar (world-projected, no UVs or stretching; good for rocks and cliffs), or Stochastic (hides tiling on large surfaces; about 3x the texture cost).
- **Parallax**: a cheap offset, or Parallax Occlusion Mapping (fake depth with self-occlusion; steps adapt to the view angle).
- **Detail layer**: detail albedo x2 plus normal and metal/AO/smoothness overlay (same packing as Lit Detail Full).
- **Wear & Grime**: one Wear Level slider (0 clean, 1 light, 2 medium, 3 heavy) drives edge wear, grime in cavities, gravity streaks and scratches. Emission only gets light nicks.
- **Material model** (pick one): Standard, Clear coat (paint and visors), Anisotropic (brushed metal, hair-like streaks), Iridescent (heat-tinted or alien thin-film alloys), or Subsurface/translucent (leaves, wax, ice, alien flesh).
- **Foliage wind**: sway, gusts, flutter and a player-interaction push. Shadows, depth and motion vectors all match the movement.
- **Coverage**: snow, Mars dust, sand or moss settles on surfaces facing a chosen world direction, broken up by noise and an optional vertex-colour mask.
- **Wetness & Rain**: darkening, glossiness, puddles on flat ground and procedural rain ripples.
- **Dissolve**: a noise cut-out with a glowing edge (teleport, scan-in, damage). It also applies to shadows.
- **Fresnel rim**: an edge glow for scanner highlights and alien objects.
- **UV scroll**: conveyors, screens and flowing panels.
- **Tessellation** (Tessellated shader): distance-based subdivision, Phong smoothing, and height displacement from the Height Map G channel.

## Engine features
- Forward and Forward+ (cluster light loop), light layers, light cookies, SSAO, reflection-probe blending/box/atlas, shadowmask, lightmaps, and Adaptive Probe Volumes (per-pixel APV GI).
- DBuffer decals are received.
- SRP Batcher: one `UnityPerMaterial` CBUFFER shared by every pass and every Mega Lit/Unlit shader.
- GPU Resident Drawer / BatchRendererGroup: DOTS instancing. `_BaseColor`, `_EmissionColor`, `_Cutoff`, `_Smoothness`, `_Metallic`, `_WearLevel`, `_Wetness`, `_CoverageAmount` and `_Dissolve` can be per-instance.
- LOD cross-fade (dither). The GPU Resident Drawer excludes LOD Groups with *animated* cross-fade.
- Passes: ForwardOnly, ShadowCaster, DepthOnly, DepthNormalsOnly, MotionVectors (enabled only for wind materials) and Meta (lightmap baking).

## Optional globals
Add `XenoMegaShaderGlobals` to a scene for global wind, a foliage interactor (player or rover) and rain intensity. Without it, each material uses its own settings.

## Tools
`Tools > Xenoarch > Mega Shader > Create Test Materials + Compile Check` (or drop `Temp/megashader_check.trigger`):
- creates any missing test materials in `Tests/`
- compiles representative variants and writes the results to `Logs/xenoarch_megashader_check.txt`

## Later
Absorb the baked 4-level wear sets from `Xenoarch/Lit Detail Full` into the Wear Level slider (texture blend per level) once that job finishes.
