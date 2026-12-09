#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Excavation;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.Lighting;
using DMI.Xenoarch.Player;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Playtest
{
    /// <summary>
    /// Editor-only scripted smoke test for the playtest scene. Runs only when Temp/xenoarch_voxelpatch_smoke.flag exists (the editor tool
    /// writes it, this component deletes it). It does NOT simulate keyboard or mouse input: it calls the same APIs the tools call
    /// (ExcavationSite.Stroke, DigSiteFlags.TryPinpoint, the free-dig stroke path) and reports what it observed to
    /// Logs/VoxelPatch/playtest_smoke_*.md, then leaves Play mode.
    /// </summary>
    public sealed class VoxelPatchPlaytestSmoke : MonoBehaviour
    {
        const string Flag = "Temp/xenoarch_voxelpatch_smoke.flag";
        readonly List<string> _lines = new List<string>();
        readonly List<string> _errors = new List<string>();
        int _warnings, _errCount;
        VoxelPatchPlaytestHost _host;
        readonly List<float> _frames = new List<float>(4096);

        void Awake()
        {
            if (!File.Exists(Flag)) { enabled = false; return; }
            try { File.Delete(Flag); } catch { }
            Application.logMessageReceived += OnLog;
        }

        void OnDestroy() { Application.logMessageReceived -= OnLog; }

        void OnLog(string msg, string stack, LogType t)
        {
            if (t == LogType.Warning) _warnings++;
            else if (t == LogType.Error || t == LogType.Exception || t == LogType.Assert)
            {
                _errCount++;
                if (_errors.Count < 12) _errors.Add($"{t}: {msg}");
            }
        }

        void Update() { if (enabled) _frames.Add(Time.unscaledDeltaTime * 1000f); }

        void Start() { if (enabled) StartCoroutine(Run()); }

        void Note(string s) { _lines.Add(s); }
        void Check(bool ok, string s) { _lines.Add((ok ? "- PASS " : "- FAIL ") + s); }

        IEnumerator Run()
        {
            _host = GetComponent<VoxelPatchPlaytestHost>() ?? FindAnyObjectByType<VoxelPatchPlaytestHost>();
            var t0 = Time.realtimeSinceStartup;
            Note($"Scene '{gameObject.scene.name}', Unity {Application.unityVersion}, editor Play mode, scripted (no real keyboard/mouse input).");
            if (_host == null) { Note("FAIL: no VoxelPatchPlaytestHost in scene"); Finish(); yield break; }
            Note($"Patch generated before first frame in {_host.GenerateMs:0} ms (one-off load wait); ready={_host.Ready}.");

            // 1. session + tools
            while (!_host.SetupDone && Time.realtimeSinceStartup - t0 < 90f) yield return null;
            Note($"Setup done after {Time.realtimeSinceStartup - t0:0.0} s, status: {_host.Status}");
            var session = XenoarchRuntime.Session;
            Check(session != null && XenoarchRuntime.Instance != null && XenoarchRuntime.Instance.SessionActive, "game session active (implicit new game from direct play)");
            var rig = _host.Rig ?? PlayerRigLocator.Find();
            Check(rig != null, "real player rig found (XA_Player, IPlayerRig)");
            if (rig == null) { Finish(); yield break; }
            var root = rig.Root;
            yield return new WaitForSeconds(2f); // let the player settle and the tool bootstrap (1 s poll) run
            var fpc = root.GetComponent<FirstPersonController>();
            float groundY = _host.GroundWorldY;
            Check(fpc != null && fpc.IsGrounded && Mathf.Abs(root.position.y - groundY) < 0.35f,
                $"player stands on the patch: root y {root.position.y:0.00} m vs ground {groundY:0.00} m, grounded={(fpc != null && fpc.IsGrounded)}, pos {root.position:0.0}");
            var present = new StringBuilder();
            present.Append(root.GetComponent<DigTool>() != null ? "DigTool, " : "NO DigTool, ");
            present.Append(root.GetComponent<SurfaceScannerTool>() != null ? "SurfaceScannerTool, " : "NO SurfaceScannerTool, ");
            present.Append(root.GetComponent<DepthProbeTool>() != null ? "DepthProbeTool, " : "NO DepthProbeTool, ");
            present.Append(root.GetComponent<PlayerLighting>() != null ? "PlayerLighting (helmet lamps + flashlight)" : "NO PlayerLighting");
            Note("Components on the player root: " + present);
            if (session != null)
            {
                var inv = new StringBuilder("Inventory counts: ");
                foreach (var spec in DigTools.All) inv.Append($"{spec.itemId}={session.Inventory.Count(spec.itemId)}, ");
                inv.Append($"{PlayerLighting.FlashlightId}={session.Inventory.Count(PlayerLighting.FlashlightId)}, item.tool.handheld_scanner={session.Inventory.Count("item.tool.handheld_scanner")}");
                Note(inv.ToString());
            }

            // 2. free dig stroke on open ground in front of the player
            var patch = _host.Patch;
            var ahead = root.position + root.forward * 3f + Vector3.up * 3f;
            Vector3 spot = default; bool have = patch.Raycast(new Ray(ahead + root.right * 4f, Vector3.down), 8f, out var g0);
            if (have) spot = g0.point;
            Check(have, "free-dig target found by raycast on the patch");
            if (have)
            {
                for (int i = 0; i < 4; i++) { _host.FreeDigStrokeAt(spot, Vector3.up, 1.0f, false); yield return new WaitForSeconds(0.1f); }
                float t1 = Time.realtimeSinceStartup;
                while (!patch.Idle && Time.realtimeSinceStartup - t1 < 10f) yield return null;
                yield return null;
                bool hit = patch.Raycast(new Ray(spot + Vector3.up * 3f, Vector3.down), 8f, out var g1);
                Check(hit && g1.point.y < spot.y - 0.3f, $"free dig lowered the ground at the target by {(hit ? spot.y - g1.point.y : 0f):0.00} m (4 strokes, r 1.0 m)");
                Note($"Last stroke to mesh+collider latency: {_host.LastLatencyMs:0.0} ms (editor Play, informational).");
                Check(patch.VisualPhysicsMismatches() == 0, $"visual/collider mismatches: {patch.VisualPhysicsMismatches()}");
                // add it back
                for (int i = 0; i < 4; i++) { _host.FreeDigStrokeAt(g1.point, Vector3.up, 1.0f, true); yield return new WaitForSeconds(0.1f); }
                float t2 = Time.realtimeSinceStartup;
                while (!patch.Idle && Time.realtimeSinceStartup - t2 < 10f) yield return null;
                yield return null;
                bool hit2 = patch.Raycast(new Ray(spot + Vector3.up * 3f, Vector3.down), 8f, out var g2);
                Check(hit2 && g2.point.y > g1.point.y + 0.2f, $"free Add raised the ground again by {(hit2 ? g2.point.y - g1.point.y : 0f):0.00} m");
            }

            // 3. scanner (same calls the refined scanner makes) + real dig tool
            var site = _host.Site;
            Check(site != null, "game ExcavationSite created for the test site");
            if (site != null)
            {
                Check(site.MirrorsToSurface, "site bound to the voxel patch surface (game dig tools mirror into the patch)");
                Check(site.BorderVisible, "site fenced (refined scan needs the fence)");
                var dep = _host.DepositWorld();
                float spawnToFence = FenceDistance(site, root.position);
                Note($"Deposit at world {dep:0.00} ({_host.GroundWorldY - dep.y:0.0} m down); player-to-fence distance {spawnToFence:0.0} m (refined scan needs <= 6 m).");
                var flags = DigSiteFlags.Instance;
                Check(flags != null, "DigSiteFlags present");
                if (flags != null)
                {
                    bool ok = flags.TryPinpoint(site, dep + new Vector3(1f, 0f, 1f), 8f, out var map, out var spot2, out var find);
                    Check(ok && find != null, $"DigSiteFlags.TryPinpoint (the call the refined scanner makes) pinpointed the find: {(ok ? map.SpotCode(spot2) : "none")}");
                }
                // real shovel strokes over the find column
                var tool = DigTools.Shovel;
                var strokePoint = new Vector3(dep.x, _host.GroundWorldY, dep.z);
                int accepted = 0;
                float before = SurfaceY(patch, strokePoint);
                for (int i = 0; i < 24; i++)
                {
                    var r = site.Stroke(strokePoint, tool);
                    if (r.accepted) accepted++;
                    yield return new WaitForSeconds(0.08f);
                }
                float t3 = Time.realtimeSinceStartup;
                while (!patch.Idle && Time.realtimeSinceStartup - t3 < 10f) yield return null;
                yield return null;
                float after = SurfaceY(patch, strokePoint);
                Check(accepted > 0 && after < before - 0.3f, $"real shovel strokes via ExcavationSite.Stroke: {accepted}/24 accepted, patch surface at the find lowered {before - after:0.00} m ({before:0.00} -> {after:0.00}); adapter applied {_host.Surface.StrokesApplied}, refused {_host.Surface.StrokesRefused}");
                foreach (var a in site.Grid.artifacts) Note($"Find exposure after digging: {site.Exposure(a):P0} (grid {site.Grid.Exposure(a):P0})");
            }

            // 3b. hand-test failures of 9 Dec: hole through the floor, buffer ring, push-out, missing-ground rescue
            {
                var cc = root.GetComponent<CharacterController>();
                float rootY = _host.PatchRoot.position.y;
                // (a) hold LMB in one spot for 45 strokes, straight down past the patch bottom (what made the holes)
                var shaftTop = _host.PatchRoot.TransformPoint(new Vector3(26f, _host.config.baseHeight, 6f));
                int clippedBefore = patch.ClippedEdits;
                for (int i = 0; i < 45; i++) { _host.FreeDigStrokeAt(shaftTop + Vector3.down * (i * 0.3f), Vector3.up, 1.0f, false); yield return new WaitForSeconds(0.07f); }
                float tA = Time.realtimeSinceStartup;
                while (!patch.Idle && Time.realtimeSinceStartup - tA < 20f) yield return null;
                yield return new WaitForSeconds(0.3f);
                bool hasFloor = patch.Raycast(new Ray(shaftTop + Vector3.up * 3f, Vector3.down), 30f, out var fl);
                float floorLocal = hasFloor ? _host.PatchRoot.InverseTransformPoint(fl.point).y : float.NaN;
                Check(hasFloor && floorLocal >= 1.3f, $"45 free-dig strokes straight down past the patch bottom: collider floor at patch-local y {floorLocal:0.00} m (solid floor 1.5 m), {patch.ClippedEdits - clippedBefore} strokes clipped");
                Check(patch.VisualPhysicsMismatches() == 0, "no visual/collider mismatch after the deep shaft");

                // (b) strokes at the player: buffer ring
                var p0 = root.position;
                int rej0 = patch.RejectedEdits, clip0 = patch.ClippedEdits;
                patch.Dig(patch.Root.InverseTransformPoint(p0 + Vector3.up * 0.9f), 1.0f);                       // inside the capsule
                var resA = patch.LastEditResult;
                patch.Add(patch.Root.InverseTransformPoint(p0 + root.forward * 0.8f), 1.0f);                     // overlapping the ring
                var resB = patch.LastEditResult;
                Check(resA == EditResult.Rejected && patch.RejectedEdits == rej0 + 1, $"dig aimed at the player's body is refused by the buffer ring ({resA})");
                Check(resB != EditResult.Applied, $"add 0.8 m in front of the player is clipped/refused by the ring ({resB}, ring {_host.bufferRingMeters:0.00} m around the capsule)");
                // the game's own tools go through the same guard via the adapter
                long ac0 = _host.Surface.StrokesClipped, ar0 = _host.Surface.StrokesRefused;
                bool okClip = _host.Surface.Apply(new ExcavationEdit { position = new Vector3(p0.x, _host.GroundWorldY, p0.z) + root.forward * 0.8f, radius = 0.6f, strength = 1f, stroke = ExcavationStroke.Remove, brush = ExcavationBrush.Sphere });
                bool okBody = _host.Surface.Apply(new ExcavationEdit { position = p0 + Vector3.up * 0.9f, radius = 0.5f, strength = 1f, stroke = ExcavationStroke.Remove, brush = ExcavationBrush.Sphere });
                Check(okClip && _host.Surface.StrokesClipped == ac0 + 1, $"real-tool adapter: a shovel-sized stroke 0.8 m in front of the player is applied clipped (applied={okClip}, clipped count {ac0} -> {_host.Surface.StrokesClipped})");
                Check(!okBody && _host.Surface.StrokesRefused == ar0 + 1, $"real-tool adapter: a stroke inside the player's body is refused (applied={okBody})");
                float tB = Time.realtimeSinceStartup;
                while (!patch.Idle && Time.realtimeSinceStartup - tB < 10f) yield return null;
                yield return new WaitForSeconds(0.5f);
                Check(fpc != null && fpc.IsGrounded && Vector3.Distance(root.position, p0) < 0.15f, $"player undisturbed by strokes aimed at him: moved {Vector3.Distance(root.position, p0):0.00} m, grounded={(fpc != null && fpc.IsGrounded)}, push-outs {_host.PushOutEvents}");

                // (c) push-out: with the ring OFF an add that lands on the player must lift him out of the ground after the swap
                _host.bufferRingEnabled = false;
                yield return null; yield return null;
                int po0 = _host.PushOutEvents;
                patch.Add(patch.Root.InverseTransformPoint(root.position + Vector3.up * 0.9f), 1.0f);
                float tC = Time.realtimeSinceStartup;
                while (!patch.Idle && Time.realtimeSinceStartup - tC < 10f) yield return null;
                yield return new WaitForSeconds(1.0f);
                Check(_host.PushOutEvents > po0, $"ring off: an add that landed inside the player's capsule was detected after the swap and he was lifted out (push-outs {po0} -> {_host.PushOutEvents}), y {root.position.y:0.00}");
                _host.bufferRingEnabled = true;
                yield return new WaitForSeconds(0.5f);

                // (d) missing-ground rescue: put him under the floor
                int mg0 = _host.MissingGroundEvents;
                var under = _host.PatchRoot.TransformPoint(new Vector3(16f, 0.6f, 20f));
                rig.Teleport(under, root.rotation);
                float tD = Time.realtimeSinceStartup;
                while (_host.MissingGroundEvents == mg0 && Time.realtimeSinceStartup - tD < 3f) yield return null;
                yield return new WaitForSeconds(0.5f);
                Check(_host.MissingGroundEvents == mg0 + 1 && root.position.y > _host.GroundWorldY - 0.5f, $"player placed under the patch floor was put back on the surface: events {mg0} -> {_host.MissingGroundEvents}, y {root.position.y:0.00} m (ground {_host.GroundWorldY:0.00} m)");
                Note($"Guard totals: clipped {patch.ClippedEdits}, refused {patch.RejectedEdits}, missing-ground events {_host.MissingGroundEvents}, push-outs {_host.PushOutEvents}.");
            }

            // 3c. directional free add: pointer swept up builds up, not toward the player.
            // Drives the host's own stroke code directly (SmokeAddStrokeAt / SmokeExtrudeAdd) so the check does not depend on where the camera happens to look.
            {
                var cam = rig.ViewCamera;
                // open ground about 5 m in front of the player
                Vector3 addSpot = Vector3.zero; bool addHave = false;
                for (float dist = 5f; dist >= 3f && !addHave; dist -= 1f)
                {
                    var from = root.position + root.forward * dist + Vector3.up * 4f;
                    if (patch.Raycast(new Ray(from, Vector3.down), 8f, out var g)) { addSpot = g.point; addHave = true; }
                }
                if (addHave && cam != null)
                {
                    _host.SmokeAddInput(false, false, Vector2.zero);   // the input-driven path is not used here
                    int steps0 = _host.SmokeExtrudeSteps;
                    _host.SmokeAddStrokeAt(addSpot, Vector3.up);       // first add of the stroke: at the surface point (20% sunk)
                    Vector3 tipStart = _host.AddTipWorld;
                    bool started = _host.AddStrokeActive;
                    Vector3 camFwd = cam.transform.forward, camUp = cam.transform.up;
                    float pitch = Mathf.Asin(Mathf.Clamp(-camFwd.y, -1f, 1f)) * Mathf.Rad2Deg;
                    _host.SmokeAddInput(true, false, new Vector2(0f, 14f));  // pointer swept upward, 14 px per stroke; button reported as released so the input path in Update does not add strokes of its own
                    for (int i = 0; i < 12; i++) { _host.SmokeExtrudeAdd(); yield return new WaitForSeconds(1f / 15f); }
                    Vector3 tipEnd = _host.AddTipWorld;
                    int steps = _host.SmokeExtrudeSteps - steps0;
                    _host.SmokeAddInput(false, false, Vector2.zero);
                    float tB = Time.realtimeSinceStartup;
                    while (!patch.Idle && Time.realtimeSinceStartup - tB < 10f) yield return null;
                    yield return new WaitForSeconds(0.3f);
                    Vector3 d = tipEnd - tipStart;
                    float towardCam = -Vector3.Dot(d, camFwd);
                    float alongScreenUp = Vector3.Dot(d, camUp);
                    Check(started && steps == 12 && alongScreenUp > 1.5f && towardCam < 0.3f && alongScreenUp > 3f * Mathf.Max(towardCam, 0f),
                        $"directional add, 12 continuation adds with the pointer swept up (view pitched {pitch:0} deg down): tip moved {alongScreenUp:0.00} m along screen-up, {towardCam:0.00} m toward the camera, world up {d.y:0.00} m (stroke started={started}, continuation adds={steps})");
                }
                else Note("directional add smoke skipped: no open ground or camera");
            }

            // 4. stand-in scan + demo + reset
            _host.StandInScan();
            Note("Stand-in scan (F4) executed without error.");
            _host.StartDemo();
            float t4 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t4 < 25f) { yield return null; if (patch.Idle && Time.realtimeSinceStartup - t4 > 8f && patch.PendingEdits == 0) break; }
            float t5 = Time.realtimeSinceStartup;
            while (!patch.Idle && Time.realtimeSinceStartup - t5 < 15f) yield return null;
            yield return new WaitForSeconds(0.8f);
            var L = VoxelPatchScenario.MakeLayout(_host.config);
            var shaftTopWorld = _host.PatchRoot.TransformPoint(L.shaftTop);
            bool shaft = patch.Raycast(new Ray(shaftTopWorld + Vector3.up * 2f, Vector3.down), 20f, out var sh);
            Check(shaft && sh.point.y < _host.GroundWorldY - 3f, $"F3 demo: shaft floor {(shaft ? _host.GroundWorldY - sh.point.y : 0f):0.0} m below ground (expected about 6)");
            Note($"Voxel hash after demo: {(_host.HashFresh ? _host.Hash.ToString("X16") : "pending")}");
            Note($"GC frames in the dig path after warm-up: {_host.GcFramesAfterWarmup} (strokes issued {_host.StrokesIssued})");

            int resetsBefore = _host.Resets;
            _host.RequestReset();
            float t6 = Time.realtimeSinceStartup;
            while ((_host.Resets == resetsBefore || !patch.Idle) && Time.realtimeSinceStartup - t6 < 20f) yield return null;
            yield return new WaitForSeconds(1.0f);
            bool back = patch.Raycast(new Ray(shaftTopWorld + Vector3.up * 2f, Vector3.down), 20f, out var sh2);
            Check(back && Mathf.Abs(sh2.point.y - _host.GroundWorldY) < 0.2f, $"F2 reset restored the ground at the shaft ({(back ? sh2.point.y : float.NaN):0.00} m vs {_host.GroundWorldY:0.00} m)");
            yield return new WaitForSeconds(0.5f);
            Check(fpc != null && fpc.IsGrounded && Mathf.Abs(root.position.y - groundY) < 0.35f, $"player back on the ground after reset: y {root.position.y:0.00}");
            Check(_host.Site != null, "fresh dig site created after reset");
            Finish();
        }

        static float SurfaceY(VoxelPatch p, Vector3 at)
        {
            return p.Raycast(new Ray(at + Vector3.up * 3f, Vector3.down), 10f, out var h) ? h.point.y : float.NaN;
        }

        static float FenceDistance(ExcavationSite site, Vector3 me)
        {
            var l = site.transform.InverseTransformPoint(me);
            float dx = Mathf.Max(0f, -l.x, l.x - site.Grid.SizeX), dz = Mathf.Max(0f, -l.z, l.z - site.Grid.SizeZ);
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        void Finish()
        {
            var sb = new StringBuilder();
            sb.Append($"# Voxel patch playtest smoke test ({DateTime.Now:yyyy-MM-dd HH:mm:ss})\n\n");
            foreach (var l in _lines) sb.Append(l.StartsWith("- ") ? l : "- " + l).Append('\n');
            if (_frames.Count > 5)
            {
                var f = _frames.GetRange(3, _frames.Count - 3); f.Sort();
                double avg = 0; foreach (var x in f) avg += x; avg /= f.Count;
                sb.Append($"\nEditor Play frame time over the smoke run ({f.Count} frames, informational only): avg {avg:0.0} ms, p95 {f[(int)(f.Count * 0.95)]:0.0} ms, p99 {f[(int)(f.Count * 0.99)]:0.0} ms, worst {f[f.Count - 1]:0.0} ms.\n");
            }
            sb.Append($"\nConsole during the run: {_errCount} error/exception message(s), {_warnings} warning(s).\n");
            foreach (var e in _errors) sb.Append("  - ").Append(e.Length > 300 ? e.Substring(0, 300) : e).Append('\n');
            Directory.CreateDirectory("Logs/VoxelPatch");
            string path = $"Logs/VoxelPatch/playtest_smoke_{DateTime.Now:yyyyMMdd_HHmmss}.md";
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            File.WriteAllText("Logs/VoxelPatch/last_result.txt", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} SMOKE done, report {path}\n");
            Debug.Log("[VoxelPatch Playtest] smoke finished: " + path);
            UnityEditor.EditorApplication.isPlaying = false;
        }
    }
}
#endif
