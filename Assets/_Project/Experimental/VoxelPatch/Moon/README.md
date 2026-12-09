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
4. Mask: each live site owns a 128 x 128 quadrant of a 256 x 256 R8 point-filtered atlas (1 texel = one 0.25 m cell; a cell is dug if any
   of its 4 corner columns is altered). Globals `_VX_DigMaskAtlas`, `_VX_DigMaskWorldToSite[4]`, `_VX_DigMaskSlotOn`, `_VX_DigMaskParams`,
   `_VX_DigMaskHeight` (`Shaders/VX_DigMask.hlsl`). The moon shader copy multiplies alpha by "not dug" in all 18 passes; the pit material
   (`Scenes/VoxelPatch_Moon_DigGround.mat`, `Xenoarch/Experimental/Mega Lit DigClip`) discards everything except dug cells in all 6 passes
   (forward, shadow, depth, depth-normals, motion, meta). So every cell shows exactly one surface.
5. Collision hand-off: when a site's first swap has enabled its voxel colliders, the next frame adds one `PlanetaryCutout` cone
   (r = 8 x 1.414 + 0.5 = 11.8 m) on the moon's rolling collider. The moon collider drops cells touching the cut (about +1 m), still well
   inside the 16 m voxel collider ring, so there is never a frame without ground. Removing a site removes its cone first, holds its
   colliders 1 s, then frees it.
6. Limits now: at most 2 sites (a third replaces the one farthest from you, never one within 48 m); sites more than 200 m from you show the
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
- Moon rocks/scatter are not removed over pits. Pit shading is Mega Lit regolith tinted to the moon colour; it will not match SGT exactly.
- Pits are not saved. Real tools and a roaming ExcavationSite come later (step 4).
- Creating a site samples 16,641 heights on the main thread (one-off hitch, shown in the console log).
