PHASE 3 REPORT FOR ROOK - Xenoarch / Planet Forge integration
Date: Wed Dec 16, 2026 (America/New_York, EST)

REPO / BRANCH
- Repo: github.com/LittleWormOnAHook/Xenoarch. Working copy A:\Xenoarch_PF, which is a git worktree of A:\Xenoarch.
- Branch: experimental/pf-foundation
- Base commit: 86c3d3e3 ("checkpoint: pre-PF-foundation snapshot ... 2026-12-14")
- Phase 3 commit: 5efc7b2adc58b39e261eb78ff4e66f3406945577 (5efc7b2a) "Phase 3: PF foundation dig patches", 144 files, made locally Dec 16, 2026, about 3:43 PM EST. The guard pre-commit hook ran normally and passed.
- Guard fix: the first commit attempt (about 3:31 PM) was blocked because A:\Xenoarch_PF was not in policy.repos. With Anthony's authorization (3:41 PM), approval APR-20261216T204208Z-9b3f20 was recorded through the enforcement engine. Then A:\Xenoarch_PF was added to policy.repos in enforcement_policy.json. Backup: A:\Xenoarch\_AgentBackups\zeno3_pf_phase3_20261215\backups\guard_policy_repos\.
- Push: FAILED, not on origin. At 3:54 PM EST Anthony approved a one-time push that skips the hook. It was run once: git push --no-verify origin experimental/pf-foundation:experimental/pf-foundation. Git reported:
    error: RPC failed; HTTP 500 curl 22 The requested URL returned error: 500
    send-pack: unexpected disconnect while reading sideband packet
    fatal: the remote end hung up unexpectedly
    Everything up-to-date
  git ls-remote shows origin has only experimental/hybrid-voxel-excavation (3328cdb5) and main (ea7e619b). There is no experimental/pf-foundation branch. 5efc7b2a is preserved locally. The push was not retried.
- Founder acceptance: on Dec 16, 2026 the Founder wrote "Phase 3 is accepted. Personal testing confirms the excavation foundation is satisfactory for proceeding into Phase 4." The remaining known limitations are recorded in Docs/DEV_BACKLOG.md. Phase 4 Milestone 4A (reconnecting the existing Xenoarch universe to Planet Forge) is authorized.

WHAT PHASE 3 DELIVERED
- Planet Forge test scenes PFF3_Alythar_Dig and PFF3_Lunara_Dig. Planet Forge owns terrain, LOD, native collision, atmosphere, weather, surface and vegetation. Xenoarch owns the excavation.
- Designated excavation sites: generated once, cached permanently (sites_<body>.json plus per-site .xps), loaded before arrival, saved before release.
- Dig-anywhere patches: 40 m voxel patch, 12 m native hole, 13.5 m cut, 15 m show rim.
- Double-precision positioning (C33), voxel chunk and seam alignment, native terrain to voxel boundary match, native collision cut registry, and collision handoff/bridge.
- Planet Forge surface material on the undug voxel ground: each planet's own PF textures, one shared material (PffPfSurface plus VX_PfSurface).
- Vegetation on dig patches:
  - Grass follows the native spawner's rules per tuft.
  - Respawn fades in.
  - Trees, boulders and seaweed are replaced by stand-ins that hide only within 3 m of a dig.
- XenoarchBootGate keeps Xenoarch's auto-spawned systems out of the PF test scenes.
- First-weather audio stall measured. The PffAudioPrewarm workaround is not committed (see limits).

CHANGE LOG (late Phase 3)
- C58: grass/tree/rock respawn fade boost, plus cleanup of stray tufts from an earlier session.
- C59: per-tuft grass check against the native grass spawner rules (no grass laid on dirt).
- C60: stand-in trees, boulders and seaweed inside the hole disc; each hides when a dig reaches it.
- C61 (other worker): rim/corner fix in PffDigClip.
- C62 (other worker): 4-slot shader eviction. When all 4 slots are taken, it evicts the slotted patch farthest from the player in favour of a nearer one (10 m margin).
- C63: the stand-ins also start under Fast Play (EnsureRunning from PffGrassTest.Tick). The cause is a best guess, not proven.
- C64: hide radius is 3 m from the object's base instead of its canopy footprint.
- C65: dig-patch spacing. A new dig-anywhere patch may not start with its centre inside a 42 m x 42 m half-extent square around an existing patch centre. The square is measured in the existing patch's frame. For a site with no voxel patch yet, the rule is 59.4 m centre distance.
  - Why 42: a patch is a 40 m square and neighbouring frames are practically parallel, so offsets of 40 m or more on x or z cannot overlap. The extra 2 m covers frame difference; the cut and rim sit inside the square.
  - A dig inside an existing patch's usable area keeps using that patch.
  - A dig in the buffer zone is blocked. The HUD shows "CAN'T DIG HERE: too close to another dig patch (42 m spacing)..." for 3 s, and the log line is "[PFF dig spacing]".
  - Existing patches, saves and old overlaps are untouched.
- C66: removed the test probes PffOverlapProbe.cs and PffTextureProbe.cs (no references anywhere).

TEST STATUS
- Implemented: everything above.
- Compiled: C65 and C66 each compiled with 0 errors (Dec 16, 3:25 and 3:27 PM EST), on top of the earlier changes. Warnings: CS0618 obsolete-API warnings already existed in PffBootstrap, PffHoleLab and PffPerf. CS0219 ("inside" unused) is in PffSiteTest.cs. This is not zero-warning, and the guard's note asks for zero.
- Runtime-tested (automated): earlier Phase 3 dig tests and fast-arrival collision runs (see PHASE3_HANDOFF.md). C62 to C66 have no runtime test.
- Visually confirmed by Anthony:
  - Grass behaviour.
  - Object stand-ins (C60: "works good").
  - Corners (C61).
  - The whole-patch blur/texture issue gone.
- Not yet tested: C62 eviction, C63 Fast Play start, C64 3 m radius, C65 spacing, C66 removal, and Lunara with the latest changes.

KNOWN LIMITS
- The dig shader has only 4 slots, so at most 4 patches render their cut at once (when all 4 are taken, C62 evicts the farthest slotted patch in favour of a nearer one, with a 10 m margin).
- Dig-anywhere saves reload only when the same quantised spot (1 m) is dug again. C65 only checks patches loaded in this session, not old DA saves on disk.
- Overlapping DA patches made before C65 still exist; this was intentional.
- The PffAudio wav copies of the CW Planet Forge audio (about 100 MB, Asset Store content) are not in git, so PffAudioPrewarm reports "copy MISSING" in a clean clone.
- Not in the commit: PFF3_Bryndor_Descent, the Phase 2 PFF_* scenes, and unrelated working-tree changes. Assets/Plugins/CW is untracked.
- PHASE3_HANDOFF.md line 3 used to say "Phase 3 is NOT complete"; it now says Phase 3 was accepted Dec 16 at 5efc7b2a (uncommitted doc edit).
- The Pff* walker and flight are test scaffolding.

NEXT
- Get 5efc7b2a onto origin experimental/pf-foundation. The one approved --no-verify push failed with an HTTP 500 from the remote, so Anthony decides whether to retry.
- Phase 4 is next; the Founder accepted Phase 3 and authorized Milestone 4A. Its map is in A:\Xenoarch_PF\PHASE4_INTEGRATION_MAP.md: reconnect the universe, ship, landing, FTL, player, rover, tools, LiDAR, inventory, artifacts, missions, economy and saves through adapters, one system at a time. Phase 4 implementation was not part of this report.
