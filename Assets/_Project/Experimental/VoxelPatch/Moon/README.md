# Voxel patch on Tony's Moon (experimental copy). Phase 1

Branch `experimental/hybrid-voxel-excavation`. Experimental only. No production file, scene, prefab, CW, Digger or Planet Forge source is changed.

## What the scene does
`Scenes/VoxelPatch_TonysMoon.unity` (made by `Moon/Editor/VoxelPatchMoonTool.cs`, trigger `Temp/xenoarch_voxelpatch_moon.trigger` = `scene`):

1. At Play, `VoxelPatchMoonSite` builds a runtime-only copy of Tony's Moon close-up with the game's own Planet Forge binder
   (`TonysMoonPlanetForgeHook.Create`, the same call the main game makes). Nothing of the moon is saved or copied into assets.
   It is posed the way the landed frame poses it: the site's local up is +Y and its north is +Z.
2. It picks a site (default lat 14, lon 38, then the flattest of 24 candidates within 1.5 km, judged on a 5x5 height spread),
   samples the moon's heights over the 32 x 32 m footprint (0.25 m grid), levels the real-tool dig site (radius 7 m + 3 m blend,
   because the game's cell grid is flat) at the mean height, and tucks the voxel ground 0.2 m under the moon surface at the sides.
3. The voxel patch is built from those heights (`VoxelPatch.SetHeightGrid`). Ground material: `Scenes/VoxelPatch_Moon_Ground.mat`,
   the project's Mega Lit shader, world triplanar, the close-up's own regolith textures at the close-up's 6 m tile,
   tinted at run time to the moon's macro colour at the site.
4. One frame later the moon ground under the patch is sunk to 0.5 m above the patch bottom (under the 1.5 m solid floor) with an
   SGT flatten feature and a square mask: untouched within 1 m of the sides, fully sunk 3 m in. The two surfaces cross near
   the sides, so the voxel edge is always under the moon surface: no lip, no gap, and the colliders cross the same way.
   Digs stay 3 m from the sides (edge wall), so a hole never meets the partly sunk ring.
5. The moon's local collider is pinned at the site and anchored on the player. Moon gravity (max(0.4, GravityG x 9.81) m/s^2, about 0.44 with GravityG 0.045; the game's
   `TonysMoonIds.GravityG` with the same 0.4 floor as the landed frame) is applied to the player controller and `Physics.gravity`,
   and both are restored when Play stops. The player spawns on the moon 5 m south of the patch and walks on.

## Handoff to the main game (design, not built)
- **Placement:** the site is a moon direction (lat/lon) plus a yaw. In the main game the patch should be ≥ 30 m from the landing
  pad. `TonysMoonLanding` samples the authoritative heights, which are sunk inside the patch, and the pad's own flatten feature
  must not overlap the patch's sink feature. Alternatively the pad could sit beside the patch.
- **Frame:** the patch must follow the moon's frame. `VoxelPatchMoonSite` already keeps the patch at a fixed moon-local pose every
  LateUpdate, so it survives the landed-frame re-pose.
- **Ground guard:** the landed frame's per-frame ground probe and emergency clamp use the moon heights. Inside the patch these are the
  sunk heights (below the voxel floor), so the clamp will not pull the player down. It may need to treat voxel colliders as ground,
  or skip inside a registered cutout-like area. That is a production change and needs Anthony's OK before it is made.
- **Shuttle / rover:** they are normal physics bodies on layer 0, and voxel colliders are normal mesh colliders, so they can drive and
  land on the patch with no new code. To be checked in the main-game step: the rover's own ground probe, and physics-scene
  hosting if the main game simulates the moon in a separate physics scene.
- **Persistence:** dug state is not saved yet. That is a later phase (voxel diff save).
