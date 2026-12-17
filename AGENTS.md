# AGENTS.md — Xenoarch

- **Project:** Xenoarch (`A:\Xenoarch`), URP, primary agent `Xeno`.
- **Studio rules (single source):** `A:\DMI-Harness\Intelligence\Constitution\DMI_Constitution_v1.0.md` (`S1–S18`) outranks project rules. Load on demand if you need full rule text.
- **Scope:** Keep work scoped to Xenoarch. Do not modify Genesis or ASH (`S12`); only check or pull read-only Genesis references/assets when Anthony asks, and record provenance in `SOURCES.md`.

## Safety, Compile & Git Essentials
- **Code first (`S1–S3`):** Read only the files involved, batch related fixes, and verify only what changed. Anthony handles play-testing.
- **Zero errors/warnings (`S6`):** After C# or asset edits, verify 0 errors and 0 warnings via Unity Bridge:
  `python -B A:\DMI-Harness\UnityBridge\unity_bridge.py compile-check --project Xenoarch`
- **Unity refresh (`S18`):** Auto Refresh stays off. Refresh only via `UnityBridge/unity_bridge.py refresh --project Xenoarch` (forced refresh/recompile needs Founder approval).
- **Hard stops:** No deep profiling without Founder warning/approval (`S4`); never report untested work as tested (`S5`); no silent git/Plastic restores (`S7`); never touch secrets/wallets/2FA (`S16`); publishing needs separate approval (`S17`).
- **Git Guard:** `.git/hooks/pre-commit` and `pre-push` (`dmi_git_guard.py`) remain enforced. Backups go to `A:\Xenoarch\_AgentBackups\`.

## Xenoarch Project Rules (`X1–X7`)
- **X1** First-person with no combat (Genesis combat rules do not apply).
- **X2** Never sacrifice collision reliability for performance.
- **X3** Record asset provenance in `SOURCES.md` for copied assets.
- **X4** URP render pipeline; use Burst/Collections/Mathematics for data-heavy systems.
- **X5** Target PC and Mac only (no mobile, `S11`); leave template Mobile quality / `DefaultCompany` alone until scheduled cleanup.
- **X6** Invector is excluded from Xenoarch.
- **X7** No NavMesh (even though `com.unity.ai.navigation` is in the manifest).

## On-Demand References (Load Only When Needed)
- **Voxel excavation (`experimental/hybrid-voxel-excavation`):** `A:\Xenoarch\Docs\VoxelPatch_Architecture.md`
- **Project docs:** `A:\Xenoarch\Docs\` (`XENOARCH_System_Architecture.md`, `XENOARCH_Game_Design.md`, etc.)
- **Harness context pack:** Request one only when prior lessons or the agent profile would help. Once the applicable studio and project rules are in context, run:
  `python -B A:\DMI-Harness\Orchestrator\context_pack.py --project Xenoarch --agent xeno --task "<task>" --skip-rules`
  If the applicable rules are missing, load them first or omit `--skip-rules`.

## Context Warnings
- Applies to every agent working on Xenoarch. Send Anthony a standalone message headed **Context warning** when reported context usage reaches 80% or the client warns that compaction is approaching. If no usage figure is available, warn when the client reports compaction or when earlier task details are already being summarized or lost. State the signal you observed and use percentages only when the client provides a usage figure.
- Include a short handoff covering the current task, changes, verification, and what remains. Send the warning separately from the task response, once per chat unless the situation materially worsens. Continue the current task unless Anthony asks to switch chats.

## Permanent Planet Forge integration rules (16 Dec 2026)

All future agents must read this file before development work. Include `A:\Xenoarch_PF\AGENTS.md` in every future handoff document.

Fundamental rule: Reference first. Compare second. Adapt third. Test fourth.

We are integrating Planet Forge into an existing game that has already undergone months of development, debugging, testing and architectural refinement. We are not developing Xenoarch from scratch. Problems that were previously identified and resolved in the original project indicate that protections, behaviors and architectural decisions may have been overlooked during integration.

### Original project as the reference implementation

- Original reference project: `A:\Xenoarch`
- Active integration project: `A:\Xenoarch_PF`

The original project is the reference implementation for existing gameplay systems, established behaviors, architectural decisions and previously resolved problems.

Before attempting to fix a regression, implement a replacement system or introduce a new architecture:

1. Locate the corresponding implementation in the original project.
2. Examine its behavior and architectural design.
3. Review relevant Git history, previous fixes, development documentation and backups where available.
4. Identify existing protections, timing restrictions, ownership rules and performance safeguards.
5. Compare those against the current Planet Forge implementation.
6. Determine what was omitted, changed or made incompatible during integration.
7. Reuse or adapt the existing solution wherever practical.

Do not assume that a problem is new simply because it appears in the Planet Forge project. Do not blindly copy old code either. Understand why the original solution worked and adapt it to the new terrain architecture.

### Mandatory regression investigation procedure

Before writing a fix, establish:

- Did this functionality previously exist?
- Did it previously work?
- Was this problem previously encountered?
- How was it resolved?
- Was that solution carried into the integration?
- Does Planet Forge require an adapter or a genuinely different solution?

Classify the problem as one of: missing original functionality; integration regression; Planet Forge compatibility issue; existing unresolved bug; genuinely new requirement.

Use the smallest appropriate correction. If an existing solution is available, do not independently develop another solution without a documented technical reason.

### Integration architecture

Planet Forge owns the planetary environment: terrain generation and rendering, terrain LOD, native terrain collision, atmospheres, clouds and weather, oceans, surface materials and biomes, vegetation, and native terrain openings.

Xenoarch retains ownership of: universe and solar system generation, spacecraft and flight controls, FTL travel, approach, landing and takeoff, player and rover controllers, excavation tools and voxel geometry, geological layers and hardness, scanning and LiDAR, artifacts and resources, inventory and equipment, missions, economy and progression, and save data and persistence.

Use adapters to connect these systems rather than replacing working Xenoarch functionality.

### Preserve existing behavioral protections

Integration must preserve more than the visible functionality. Review and retain existing protections involving input handling and tool activation; one-operation-per-click behavior where applicable; intentional continuous tool activation and stroke timing; duplicate operation prevention; cooldowns and throttling; asynchronous operation sequencing; mesh regeneration; collider cooking; collision handoff; material assignment and preservation; floating-origin positioning; resource ownership and cleanup; memory management; persistence and stable identifiers; and existing performance safeguards.

A system is not fully integrated simply because it appears to work visually. Its underlying protections and established behaviors must also be preserved.

### Collider cutting

Distinguish voxel excavation strokes from native terrain cutout operations. Ordinary excavation inside an existing voxel patch should not repeatedly cut unchanged native terrain.

Native terrain collision should only require updating when a new excavation opening is created, an existing opening changes, an opening is removed, or Planet Forge creates or replaces an affected terrain collider.

Preserve the shared `PffNativeCut.Registry` correction until testing establishes whether further changes are necessary. Do not redesign either registry simply because their implementations differ. `PffSiteManager` may remain the authoritative source of Planet Forge excavation site definitions, with the native cut registry managing derived collision geometry and collider lifecycle.

Never recursively subdivide previously modified native collision meshes.

### Excavation architecture

Do not expand dig-anywhere functionality. Designated excavation sites remain the primary excavation architecture: generate once, cache permanently, load before arrival, excavate and save changes.

Ensure excavation modifications are saved before releasing resources where persistence requires it.

### Surface materials

Preserve the existing successful Planet Forge surface material integration. Do not introduce another material system, texture capture system or replacement shader without clear evidence that it is required.

### Protect completed Phase 3 work

Preserve previously verified functionality, including the C33 double-precision positioning correction, voxel chunk alignment, internal seam corrections, native terrain and voxel boundary alignment, native terrain collision, safe collision handoff, existing geological layers and hardness, surface material matching, grass integration, designated excavation site caching, excavation persistence, artifact recovery, and established excavation performance.

Do not regress completed functionality while correcting another issue.

### Phase 4

Before beginning Phase 4 implementation, conduct a focused comparison of the original Xenoarch systems against the Planet Forge integration requirements and create a concise `PHASE4_INTEGRATION_MAP.md` documenting the existing system, original implementation and relevant file locations, existing behavioral protections, Planet Forge compatibility requirements, required adapters, missing functionality, and acceptance criteria. Cover universe, spacecraft, landing, FTL, player, rover, excavation tools, LiDAR, inventory, artifacts, missions, economy and persistence. This is a practical integration reference, not an exhaustive audit or rewrite.

Do not begin Phase 4 until the texture regression is fixed and the Phase 3 checkpoint is approved.

### Development efficiency

- Do not repeatedly investigate problems that have already been resolved.
- Do not repeat identical tests without a specific reason.
- Do not introduce duplicate systems unnecessarily.
- Do not expand the current task without approval.
- Do not pursue unrelated optimization opportunities.
- Do not repeatedly produce standalone builds for minor corrections.
- Use targeted Editor testing as the primary development workflow.
- Do not repeatedly reread large logs or entire codebases when targeted inspection is sufficient.
- Report specific blockers rather than entering open-ended investigation loops.

If multiple attempts fail to produce meaningful progress, stop and report what was attempted, what the evidence establishes, what remains unknown, the available options, and the recommended next action. Tony determines how to proceed when architectural decisions or significant scope changes are required.

### Handoffs

Maintain concise development documentation throughout each milestone. When a major milestone is completed, or when instruction adherence, context efficiency or development progress noticeably declines, prepare a handoff for a fresh agent session.

Handoffs must contain the current project and branch, Git status and checkpoints, completed functionality, important architectural decisions, modified files, verified test results, known regressions, unresolved issues, failed approaches that should not be repeated, permanent project instructions, and the exact next development objective. Include the location of this file.

Do not require future agents to reconstruct the entire development history from conversation logs.

### Project protection

- Work in `A:\Xenoarch_PF`.
- Treat `A:\Xenoarch` as a protected reference project.
- Do not modify `Assets/Plugins/CW`.
- Preserve existing work and backups.
- Do not revert, commit, merge or push without Tony's approval.
- Do not save or discard unidentified Editor changes without authorization.
- Do not replace existing working systems unnecessarily.
- Do not proceed into another development phase without approval.
- Do not bypass a dirty-scene Play Mode blocker by producing another standalone build.