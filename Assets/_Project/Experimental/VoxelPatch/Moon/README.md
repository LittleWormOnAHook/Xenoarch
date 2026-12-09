# Dig anywhere on Tony's Moon (experimental copy). Step 1

Branch `experimental/hybrid-voxel-excavation`. Experimental only. No production file, scene, prefab, CW, Digger or Planet Forge
source is changed. Anthony's decisions of 9 Dec 2026: shader copy approved, pits far away may revert to the plain moon, digging capped
at 1 to 2 km from the landing anchor, the moon is not re-posed.

## Core rules
- The moon is never converted to voxels. Pits are small voxel patches that exist only where someone dug.
- Preparation is invisible: a new pit renders nothing until a stroke actually alters voxels, and then only those cells.
- Never `MarkForRebuild`: no SGT flatten, no SGT holes, no sink. The moon surface is untouched; it is only clipped per pixel.

## What the scene does
`Scenes/VoxelPatch_TonysMoon.unity` (rebuilt by `Moon/Editor/VoxelPatchMoonTool.cs`, trigger `Temp/xenoarch_voxelpatch_moon.trigger` =
`rebuild`; `scene` still creates it if missing). Objects: moon site, dig field, the real `XA_Player` prefab instance, a sun.

1. `VoxelPatchMoonSite` builds a runtime-only copy of the Tony's Moon close-up with the game's own Planet Forge binder
   (`TonysMoonPlanetForgeHook.Create`), picks the landing anchor (lat 14, lon 38, then the flattest of 24 spots within 1.5 km) and poses
   the moon once so the anchor's up is world +Y at the site object's origin. Moon gravity, far clip, player on the moon's rolling collider.
   It swaps the moon material's shader to `Xenoarch/Experimental/Landscape Close-Up Detail DigClip` (keywords kept).
2. `VoxelPatchMoonDigField` handles free dig. The first stroke at a new spot creates a **dig site**: a 32 x 32 x 16 m `VoxelPatch`
   (0.25 m voxels, 4 x 4 x 2 chunks) in that spot's own tangent frame, ground sampled from the moon's height function (129 x 129 at
   0.25 m). The middle 16 x 16 m is diggable; the outer 8 m chunk ring is collider-only (edge wall 8 m).
3. The whole surface is meshed (it is the walking collider), but `RenderOnlyEditedChunks` keeps chunk renderers off until a stroke
   touches the chunk, `ReleaseBackMeshes` frees the old mesh after every swap, and `EnableAlteredColumnTracking` reports which voxel
   columns hold altered voxels (Digger alteration 2 and up), updated in the same frame the new meshes swap in.
4. Mask (pit edges "match and blend", 9 Dec 2026): each live site owns a 128 x 128 quadrant of a 256 x 256 RG8 atlas (1 texel = one
   0.25 m cell) holding two signed-distance fields, read with explicit bilinear filtering (`VoxelPatchDigLayout.BuildRimFields`):
   R = cut, distance to cells whose ground surface really moved (more than 2 cm, from `VoxelPatch.SurfaceChangedColumns`);
   G = show, distance to every cell holding altered voxels. The moon shader copy (all 18 passes) keeps the moon where cut > -0.25 cells and
   dithers it away over the next 0.35 cell (a short soft edge that follows the dug shape). The dither is interleaved gradient noise in
   screen space (1 pixel cells, static, colour passes only: forward and gbuffer); the shadow caster, depth, depth-normals, motion and meta
   passes use one hard cut at the middle of the band, so shadows never show the pattern. The voxel ground never dithers and draws past
   the moon's clip edge in every pass, so the two shaders share that hard edge with no gap and no doubled shadow. Overlap strip
   and pit lip (fix3, 9 Dec 2026 5:24 PM, approved by Anthony): the drawn moon is an SGT LOD mesh; the 4:51 PM run seeded a pit from LOD depth
   17 (up to 1.4 m off) while it was still refining to depth 19, leaving a ~28 cm raised lip. Now each new dig spot first gets extra SGT
   observers (`VoxelPatchMoonLodHold`: centre + 4 at +-6 m, 1 m up; the production binder's observer sync is paused on this landscape copy
   while a hold is active and its own Sync() still runs first), the site is seeded only after the shown triangle depths over a 4 m disk
   have not changed for 0.5 s at the finest depth (or 2 s below it; 6 s cap), and the observers stay while the pit is live and shown, so the
   moon keeps full detail there wherever the camera goes. Outside the cut the voxel ground stays at the 4 cm tuck through
   `rimHideMarginCells` (1 cell) past the moon's always-drawn edge (no slot can open under the moon's edge), then sinks `rimHideMeters`
   (12 cm) over 1.5 cells. Cyan wash: the Editor draws an unclipped flat cyan placeholder while a shader variant compiles; the pit material
   is now drawn on a tiny hidden quad in front of the camera from load (scene lighting, so the real variants compile) and pits stay hidden,
   moon intact, until it has compiled (`warmPitShader`). The dig mask global is a black (neutral) texture from Awake. Debug tint (inspector "Debug gap tint", off by default): a flat unlit magenta sheet under
   each live pit, below its solid floor, so any magenta on screen is a pixel where neither the moon nor the voxel ground drew (a real gap),
   not shadow; nothing else changes while it is on. The pit material (`Xenoarch/Experimental/Mega Lit DigClip`,
   all 6 passes) draws the voxel ground up to 3 cells past every altered cell, tucked 4 cm under the moon wherever the moon still draws, plus
   a 15 cm skirt over its last cell (vertex stage, visual only). So the two surfaces overlap instead of butting: no black gaps, no raised
   cells. Globals `_VX_DigMaskAtlas`, `_VX_DigMaskWorldToSite[4]`, `_VX_DigMaskSlotOn`, `_VX_DigMaskParams`, `_VX_DigMaskHeight`,
   `_VX_DigRim`, `_VX_DigRim2` (`Shaders/VX_DigMask.hlsl`); the numbers are inspector fields on the dig field ("Pit edges").
   Ground match: SGT draws the moon as its height function sampled every ~1.5 m and joined linearly, so a site sampled every 0.25 m from the
   function sat a few cm to dm above or below the drawn moon. Sites are now seeded from the radii the moon is drawn at
   (`VoxelPatchMoonRenderedHeights`, maths in `Runtime/VoxelPatchRenderedSurface.cs`); each new site logs how many samples matched and the
   largest drawn-vs-function difference. Pit shading: the pit shader also applies the moon's close-up lunar detail (same textures, moon-fixed
   frame and fade, `Shaders/VX_MoonDetail.hlsl`), copied from the moon material each frame.
5. Collision hand-off: when a site's first swap has enabled its voxel colliders, the next frame adds one `PlanetaryCutout` cone
   (r = 8 x 1.414 + 0.5 = 11.8 m) on the moon's rolling collider. The moon collider drops cells touching the cut (about +1 m), still well
   inside the 16 m voxel collider ring, so there is never a frame without ground. Removing a site removes its cone first, holds its
   colliders 1 s, then frees it.
6. Ground safety outside pits: in the game the landed frame gives the player a per-move ground probe and a 0.1 s ground guard on the moon's
   rolling collision patch (a single-sided sheet that is swapped on recentres and rebuilt whenever a cutout changes). This scene had neither,
   which is how the player could fall through after walking out past a pit. The dig field now stands in for both (inspector "Ground
   safety"): the probe skips live pit squares and cutouts, falls back to the authoritative surface with an urgent patch request and a
   0.3 s synchronous backstop; the guard puts the player back on top if he is 1.5 m under the patch (3 m under the surface where there is
   no patch) and logs `GROUND GUARD` with the coverage state.
7. Limits now: at most 2 sites (a third replaces the one farthest from you, never one within 48 m); sites more than 200 m from you show the
   plain moon (renderers and mask off, pit kept); no new site more than 1500 m (inspector range 1000-2000) from the landing anchor.

## Start of Play: simulated landing (spawn fix, 9 Dec 2026)
In the game the walking collider is built during the ship's descent, so it is ready when the player steps out. This scene has no ship, so
`VoxelPatchMoonSite` simulates only the time: the player is held floating at the spawn point (nothing is created) for
`landingWindowSeconds` (3 s; production's `TouchdownSeconds` default is 2.5 s) while the moon's rolling collider builds around him. It then
releases him only when a downward ray hits ground within 15 m of the spawn height (after the window it also calls
`EnsureGroundNow` as a backstop, every 2 s), and puts him on that ground. The screen reads "WAIT ..." until then. The moon is also posed
so its real surface at the anchor (not the undisplaced base sphere, which can be far above or below it) is at the origin; the readout
shows that offset.

## Controls (free dig, active when no real tool is out)
Hold LMB dig, hold RMB add (directional), wheel or [ ] brush size. Preview sphere: white = a new pit will be prepared, blue = dig,
green = add, orange = clipped, red = blocked (edge ring, too close to you, or beyond the dig cap). Readout top-left.

## Known limits of step 1
- A pit is at most 16 x 16 m diggable. A new pit cannot start within about 24 m of an existing pit's centre (it would overlap).
- Moon rocks/scatter are not removed over pits. Pit shading is Mega Lit regolith tinted to the moon colour plus the moon's close-up
  detail; the moon's far-field (SGT biome) colour is not reproduced exactly.
- The drawn-moon seeding matches the LOD the moon shows when the pit is created. If the moon later shows that spot at a coarser LOD,
  the rim can differ by a few cm again (hidden by the 4 cm tuck in most places).
- Pits are not saved. Real tools and a roaming ExcavationSite come later (step 4).
- Creating a site samples 16,641 heights on the main thread (one-off hitch, shown in the console log).
