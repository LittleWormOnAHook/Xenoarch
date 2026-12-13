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
