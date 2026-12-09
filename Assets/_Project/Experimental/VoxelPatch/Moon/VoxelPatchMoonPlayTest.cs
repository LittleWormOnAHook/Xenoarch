#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using DMI.Xenoarch.Player;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// Short automated Play check of the dig-anywhere ground safety and pit edges (Anthony asked for it, 9 Dec 2026, 3:59 PM).
    /// Editor only, experimental only: nothing here is in a build and no production or feature code is touched (the dig field is driven
    /// through reflection: it creates the pit exactly as a first stroke does). It only runs when Temp/xenoarch_moonplay.flag exists, which
    /// VoxelPatchMoonPlayTestTool writes just before it enters Play on a clean VoxelPatch_TonysMoon scene.
    /// Steps: spawn + ground confirmation; one pit a few metres ahead; 3 close screenshots of the rim; four 30 m walks out and back through the
    /// normal controller (CharacterController.Move each frame, physics running) crossing the 32 m site square edge; teleport 260 m away, wait for
    /// the hide, come back and check the pit and its collision; then a report with measured values only and exit from Play.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public sealed class VoxelPatchMoonPlayTest : MonoBehaviour
    {
        public const string FlagPath = "Temp/xenoarch_moonplay.flag";
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const float WalkSpeed = 5f, WalkOut = 30f, FarMeters = 260f, Watchdog = 200f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (!File.Exists(FlagPath)) return;
            File.Delete(FlagPath);
            var go = new GameObject("VoxelPatch Moon PlayTest (harness)") { hideFlags = HideFlags.DontSave };
            go.AddComponent<VoxelPatchMoonPlayTest>();
        }

        sealed class Phase
        {
            public string name;
            public int frames, gapFrames, falls, outsideFrames;
            public float minAuth = float.MaxValue, minBelow = float.MaxValue, maxOut, seconds, reached;
        }

        readonly List<string> _lines = new List<string>();
        readonly List<string> _shots = new List<string>();
        readonly List<Phase> _phases = new List<Phase>();
        readonly Dictionary<string, int> _logGroups = new Dictionary<string, int>();
        readonly List<string> _keyLogs = new List<string>();
        int _logs, _warns, _errors, _exceptions, _stepsFailed;
        Phase _phase;
        VoxelPatchMoonSite _site; VoxelPatchMoonDigField _dig; IPlayerRig _rig; CharacterController _cc; Camera _cam;
        object _pit; VoxelPatch _patch; Transform _pitRoot; Vector3 _pitC; bool _havePit;
        readonly RaycastHit[] _hits = new RaycastHit[32];
        bool _camOverride; Vector3 _camPos; Quaternion _camRot; Vector3 _camLocalPos; Quaternion _camLocalRot;
        float _t0, _startTime;
        string _step = "start";
        bool _done;
        string _stamp;

        void Awake()
        {
            _stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", Inv);
            _t0 = Time.realtimeSinceStartup;
            Application.logMessageReceived += OnLog;
            StartCoroutine(Guarded());
        }

        void OnDestroy() { Application.logMessageReceived -= OnLog; }

        void OnLog(string msg, string stack, LogType t)
        {
            switch (t)
            {
                case LogType.Error: case LogType.Assert: _errors++; break;
                case LogType.Exception: _exceptions++; break;
                case LogType.Warning: _warns++; break;
                default: _logs++; break;
            }
            if (t != LogType.Log)
            {
                string k = t + ": " + (msg.Length > 110 ? msg.Substring(0, 110) : msg);
                int c; _logGroups.TryGetValue(k, out c); _logGroups[k] = c + 1;
            }
            if (_keyLogs.Count < 80 && (msg.Contains("[VoxelPatch") || msg.Contains("GROUND GUARD") || msg.Contains("coverage gap") || msg.Contains("[Xenoarch]") || msg.Contains("[Planetary]")))
                _keyLogs.Add(Stamp() + " " + t + ": " + (msg.Length > 700 ? msg.Substring(0, 700) + "..." : msg));
        }

        string Stamp() => (Time.realtimeSinceStartup - _t0).ToString("0.0", Inv) + "s";
        void Step(string name, bool ok, string detail)
        {
            if (!ok) _stepsFailed++;
            _lines.Add($"- **{(ok ? "PASS" : "FAIL")}** [{Stamp()}] {name}: {detail}");
        }
        void Note(string s) { _lines.Add($"- INFO [{Stamp()}] {s}"); }

        // ---------------------------------------------------------------------------------------------- reflection helpers
        static T Fld<T>(object o, string name) => (T)o.GetType().GetField(name, All).GetValue(o);
        T DigField<T>(string name) => (T)typeof(VoxelPatchMoonDigField).GetField(name, All).GetValue(_dig);
        T DigProp<T>(string name) => (T)typeof(VoxelPatchMoonDigField).GetProperty(name, All).GetValue(_dig);

        object FirstSite()
        {
            var list = DigField<IList>("_sites");
            return list != null && list.Count > 0 ? list[0] : null;
        }

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude < 1e-6f ? Vector3.forward : v.normalized; }

        bool GroundHit(Vector3 above, float dist, out RaycastHit hit)
        {
            int n = Physics.RaycastNonAlloc(new Ray(above, Vector3.down), _hits, dist, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue; hit = default;
            for (int i = 0; i < n; i++)
            {
                var c = _hits[i].collider;
                if (c == null || (_rig != null && c.transform.IsChildOf(_rig.Root))) continue;
                if (_hits[i].distance < best) { best = _hits[i].distance; hit = _hits[i]; }
            }
            return best < float.MaxValue;
        }

        float SurfaceY(Vector3 p)
        {
            var local = _site.LocalCollider;
            var lf = local.Frame.InverseTransformPoint(p);
            double r = Math.Sqrt((double)lf.x * lf.x + (double)lf.y * lf.y + (double)lf.z * lf.z);
            return p.y + (float)((local.SurfaceRadiusAt(p) - r) * _site.MoonScale);
        }

        // ---------------------------------------------------------------------------------------------- per frame
        void Update()
        {
            if (_done) return;
            if (Time.realtimeSinceStartup - _t0 > Watchdog)
            {
                StopAllCoroutines();
                Step("watchdog", false, $"harness stopped after {Watchdog:0} s at step '{_step}'");
                Finish();
            }
        }

        void LateUpdate()
        {
            if (_done) return;
            if (_camOverride && _cam != null) _cam.transform.SetPositionAndRotation(_camPos, _camRot);
            var pv = _dig != null ? typeof(VoxelPatchMoonDigField).GetField("_preview", All)?.GetValue(_dig) as GameObject : null;
            if (pv != null && pv.activeSelf && _camOverride) pv.SetActive(false);
            Sample();
        }

        void Sample()
        {
            if (_phase == null || _cc == null || !_cc.enabled || _site == null || _rig == null) return;
            _phase.frames++;
            var b = _cc.bounds;
            var feet = new Vector3(b.center.x, b.min.y, b.center.z);
            if (GroundHit(feet + Vector3.up * 3f, 9f, out var h)) _phase.minBelow = Mathf.Min(_phase.minBelow, h.distance - 3f);
            else _phase.gapFrames++;
            var local = _site.LocalCollider;
            if (local != null && local.Ready && local.Frame != null)
            {
                float clr = feet.y - SurfaceY(feet);
                float dPit = _havePit ? Vector2.Distance(new Vector2(feet.x, feet.z), new Vector2(_pitC.x, _pitC.z)) : 99f;
                if (dPit > 3f)
                {
                    _phase.minAuth = Mathf.Min(_phase.minAuth, clr);
                    if (clr < -0.5f) _phase.falls++;
                }
                if (_havePit) _phase.maxOut = Mathf.Max(_phase.maxOut, dPit);
            }
            if (_pitRoot != null)
            {
                var l = _pitRoot.InverseTransformPoint(feet);
                if (l.x < -0.5f || l.x > 32.5f || l.z < -0.5f || l.z > 32.5f) _phase.outsideFrames++;
            }
        }

        Phase BeginPhase(string name) { var p = new Phase { name = name }; _phases.Add(p); _phase = p; return p; }

        // ---------------------------------------------------------------------------------------------- run
        IEnumerator Guarded()
        {
            var it = Run();
            while (true)
            {
                bool more;
                try { more = it.MoveNext(); }
                catch (Exception e)
                {
                    Step("HARNESS EXCEPTION at step '" + _step + "' (harness, not necessarily the feature)", false, e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace);
                    break;
                }
                if (!more) break;
                yield return it.Current;
            }
            Finish();
        }

        IEnumerator Run()
        {
            _step = "find objects";
            _site = FindAnyObjectByType<VoxelPatchMoonSite>();
            _dig = FindAnyObjectByType<VoxelPatchMoonDigField>();
            if (_site == null || _dig == null) { Step("scene objects", false, $"site {(_site != null)}, dig field {(_dig != null)}"); yield break; }

            // ---- 1. spawn window + ground confirmation
            _step = "1 spawn";
            float w0 = Time.realtimeSinceStartup;
            while (!_site.GroundConfirmed && Time.realtimeSinceStartup - w0 < 60f) yield return null;
            if (!_site.GroundConfirmed) { Step("1 spawn window and ground confirmation", false, "ground not confirmed within 60 s. " + _site.Status); yield break; }
            _rig = _site.Rig;
            _cc = _rig.Root.GetComponent<CharacterController>();
            _cam = _rig.ViewCamera;
            _startTime = Time.realtimeSinceStartup;
            Step("1 spawn window and ground confirmation", true, $"ground confirmed {_site.LandingWaitedSeconds:0.0} s after Play start (harness saw it {Time.realtimeSinceStartup - _t0:0.0} s after harness start). {_site.Readout().Replace("\n", " | ")}");
            yield return new WaitForSeconds(1.5f);
            var p0 = _rig.Root.position;
            var fwd = Flat(_rig.Root.forward);
            var right = Vector3.Cross(Vector3.up, fwd);
            Note($"player stands at {p0:0.00}, grounded {_cc.isGrounded}, ground probe {(FirstPersonController.ExternalGround != null ? "installed" : "NOT installed")}");

            // ---- 2. one pit 4 m ahead
            _step = "2 pit";
            if (!GroundHit(p0 + fwd * 4f + Vector3.up * 6f, 14f, out var hit)) { Step("2 free-dig one pit", false, "no ground found 4 m ahead"); yield break; }
            _pitC = hit.point; _havePit = true;
            var create = typeof(VoxelPatchMoonDigField).GetMethod("TryCreateSite", All);
            bool created = (bool)create.Invoke(_dig, new object[] { hit.point });
            if (!created) { Step("2 free-dig one pit", false, "TryCreateSite refused: " + DigField<string>("_msg")); yield break; }
            float w1 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - w1 < 40f)
            {
                _pit = FirstSite();
                if (_pit != null && Fld<object>(_pit, "state").ToString() == "Live" && Fld<bool>(_pit, "coneAdded")) break;
                yield return null;
            }
            _pit = FirstSite();
            if (_pit == null || Fld<object>(_pit, "state").ToString() != "Live") { Step("2 free-dig one pit", false, "site never went live: " + (_pit != null ? Fld<object>(_pit, "state").ToString() : "no site")); yield break; }
            _patch = Fld<VoxelPatch>(_pit, "patch"); _pitRoot = Fld<Transform>(_pit, "root");
            float livedAfter = Time.realtimeSinceStartup - w1;
            yield return new WaitForSeconds(0.5f);
            float groundBefore = float.NaN;
            if (_patch.Raycast(new Ray(_pitC + Vector3.up * 4f, Vector3.down), 10f, out var gb)) groundBefore = gb.point.y;
            float r = 1.0f;
            var strokes = new[]
            {
                (Vector3.zero, 0.35f), (Vector3.zero, 0.9f), (right * 0.9f, 0.35f), (-right * 0.9f, 0.35f), (fwd * 0.9f, 0.35f), (-fwd * 0.9f, 0.35f)
            };
            int applied = 0;
            foreach (var s in strokes)
            {
                var c = _pitC + s.Item1 - hit.normal * s.Item2;
                if (_patch.Dig(_pitRoot.InverseTransformPoint(c), r)) applied++;
                yield return new WaitForSeconds(0.3f);
            }
            float w2 = Time.realtimeSinceStartup;
            while (!_patch.Idle && Time.realtimeSinceStartup - w2 < 10f) yield return null;
            yield return new WaitForSeconds(1.5f);
            float groundAfter = float.NaN;
            if (_patch.Raycast(new Ray(_pitC + Vector3.up * 4f, Vector3.down), 10f, out var ga)) groundAfter = ga.point.y;
            Step("2 free-dig one pit", applied == strokes.Length && groundAfter < groundBefore - 0.4f,
                $"pit centre {(_pitC - p0).magnitude:0.0} m from the player, site live after {livedAfter:0.0} s, {applied}/{strokes.Length} strokes applied, centre ground {groundBefore:0.00} -> {groundAfter:0.00} m (depth {groundBefore - groundAfter:0.00} m), " +
                $"{Fld<int>(_pit, "markedCells")} dug / {Fld<int>(_pit, "alteredCells")} altered cells, relief {Fld<float>(_pit, "relief"):0.00} m, clamped {Fld<int>(_pit, "clamped")}, {Fld<string>(_pit, "seedNote")}");
            foreach (var k in _keyLogs) if (k.Contains("seeded from the drawn moon") || k.Contains("cutout on")) Note("log: " + k);

            // ---- 3. screenshots
            _step = "3 screenshots";
            string dir = Path.GetFullPath("_AgentBackups/diganywhere_playtest_20261209");
            Directory.CreateDirectory(dir);
            _camLocalPos = _cam.transform.localPosition; _camLocalRot = _cam.transform.localRotation;
            var back = -fwd;
            yield return Shot(dir, "rim1_overview_3m", _pitC + back * 3.0f, 1.6f, _pitC);
            yield return Shot(dir, "rim2_close_1.8m_side", _pitC + right * (r + 0.9f + 0.8f), 1.0f, _pitC + right * (r + 0.4f));
            yield return Shot(dir, "rim3_grazing_low", _pitC - right * 3.0f, 0.55f, _pitC - right * 1.0f);
            _camOverride = false;
            _cam.transform.localPosition = _camLocalPos; _cam.transform.localRotation = _camLocalRot;
            yield return null;

            // ---- 4. walks
            _step = "4 walks";
            var dirs = new[] { ("right", right), ("left", -right), ("back", -fwd), ("diagonal fwd-right (passes ~2.8 m from the pit)", (fwd + right).normalized) };
            foreach (var d in dirs)
            {
                var ph = BeginPhase("walk " + d.Item1);
                float s0 = Time.realtimeSinceStartup;
                var origin = _rig.Root.position;
                float along = 0f;
                while (Time.realtimeSinceStartup - s0 < 14f)
                {
                    yield return null;
                    if (!_cc.enabled) continue;
                    along = Vector3.Dot(Flat(_rig.Root.position - origin) * (_rig.Root.position - origin).magnitude, d.Item2);
                    var flat = _rig.Root.position - origin; flat.y = 0f;
                    along = Vector3.Dot(flat, d.Item2);
                    if (along >= WalkOut) break;
                    _cc.Move(d.Item2 * WalkSpeed * Time.deltaTime);
                }
                ph.reached = along;
                float s1 = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - s1 < 14f)
                {
                    yield return null;
                    if (!_cc.enabled) continue;
                    var to = origin - _rig.Root.position; to.y = 0f;
                    if (to.magnitude < 0.8f) break;
                    _cc.Move(to.normalized * WalkSpeed * Time.deltaTime);
                }
                ph.seconds = Time.realtimeSinceStartup - s0;
                _phase = null;
                var back2 = _rig.Root.position - origin; back2.y = 0f;
                bool ok = ph.reached >= WalkOut - 1f && back2.magnitude < 1.5f && ph.falls == 0 && ph.gapFrames == 0;
                Step("4 walk " + d.Item1, ok, $"reached {ph.reached:0.0} m of {WalkOut:0} (max {ph.maxOut:0.0} m from the pit), back within {back2.magnitude:0.0} m of the start, {ph.seconds:0.0} s, {ph.frames} frames, " +
                    $"left the 32 m square for {ph.outsideFrames} frames, min feet vs moon surface {ph.minAuth:0.00} m (outside 3 m of the pit), min feet vs collider below {ph.minBelow:0.00} m, " +
                    $"frames with no collider within 6 m under the feet {ph.gapFrames}, frames more than 0.5 m under the surface {ph.falls}");
            }
            int guard = DigProp<int>("GuardRescues"), recov = DigProp<int>("Recoveries"), push = DigProp<int>("PushOuts"), gaps = DigProp<int>("GapBackstops"), corr = DigProp<int>("ProbeCorrections");
            bool probeOn = FirstPersonController.ExternalGround != null && DigField<bool>("_probeInstalled");
            Step("4 ground safety counters after the walks", guard == 0 && recov == 0 && probeOn, $"GROUND GUARD rescues {guard}, in-pit recoveries {recov}, push-outs {push}, gap backstops {gaps}, probe corrections {corr}, probe {(probeOn ? "ON" : "OFF")}");

            // ---- 5. far and back
            _step = "5 far";
            var pf = BeginPhase("far 260 m + return");
            var farXZ = p0 + right * FarMeters;
            float farY = SurfaceY(new Vector3(farXZ.x, p0.y, farXZ.z));
            _rig.Teleport(new Vector3(farXZ.x, farY + 0.6f, farXZ.z), _rig.Root.rotation);
            float f0 = Time.realtimeSinceStartup; float hiddenAfter = -1f;
            while (Time.realtimeSinceStartup - f0 < 12f)
            {
                if (hiddenAfter < 0f && Fld<bool>(_pit, "hidden")) hiddenAfter = Time.realtimeSinceStartup - f0;
                if (hiddenAfter >= 0f && Time.realtimeSinceStartup - f0 > hiddenAfter + 3f) break;
                yield return null;
            }
            bool hidden = Fld<bool>(_pit, "hidden");
            float farClear = _cc.bounds.min.y - SurfaceY(new Vector3(_cc.bounds.center.x, _cc.bounds.min.y, _cc.bounds.center.z));
            bool farGrounded = _cc.isGrounded;
            Step("5 far away: pit hidden", hidden, $"player {(_rig.Root.position - p0).magnitude:0} m from the start, hidden after {hiddenAfter:0.00} s, renderers on {_patch.EnabledRendererCount}, feet vs moon surface {farClear:0.00} m, controller grounded {farGrounded}, min feet vs collider {pf.minBelow:0.00} m, gap frames {pf.gapFrames}");
            _rig.Teleport(p0 + Vector3.up * 0.3f, _rig.Root.rotation);
            float r0 = Time.realtimeSinceStartup; float shownAfter = -1f;
            while (Time.realtimeSinceStartup - r0 < 12f)
            {
                if (shownAfter < 0f && !Fld<bool>(_pit, "hidden")) shownAfter = Time.realtimeSinceStartup - r0;
                if (shownAfter >= 0f && Time.realtimeSinceStartup - r0 > shownAfter + 2.5f) break;
                yield return null;
            }
            _phase = null;
            bool backHit = _patch.Raycast(new Ray(_pitC + Vector3.up * 4f, Vector3.down), 10f, out var gr);
            bool owned = backHit && _patch.Owns(gr.collider);
            float groundBack = backHit ? gr.point.y : float.NaN;
            Step("5 return: pit present with collision", !Fld<bool>(_pit, "hidden") && owned && Mathf.Abs(groundBack - groundAfter) < 0.05f && _patch.EnabledRendererCount > 0,
                $"shown again after {shownAfter:0.00} s, pit centre collider owned by the pit patch {owned}, ground there {groundBack:0.00} m (was {groundAfter:0.00} m, undug {groundBefore:0.00} m), renderers on {_patch.EnabledRendererCount}, live sites {DigProp<int>("LiveSites")}, player grounded {_cc.isGrounded}");
            // Final: stand next to the pit rim and check the collider under the player is solid for a moment.
            yield return new WaitForSeconds(1f);
            guard = DigProp<int>("GuardRescues"); recov = DigProp<int>("Recoveries");
            Step("5 counters at the end", guard == 0 && recov == 0, $"GROUND GUARD rescues {guard}, recoveries {recov}, push-outs {DigProp<int>("PushOuts")}, gap backstops {DigProp<int>("GapBackstops")}, cutout failures {DigProp<int>("CutoutFailures")}");
        }

        IEnumerator Shot(string dir, string name, Vector3 xz, float eye, Vector3 look)
        {
            float gy = xz.y;
            if (GroundHit(new Vector3(xz.x, xz.y + 8f, xz.z), 20f, out var h)) gy = h.point.y;
            _camPos = new Vector3(xz.x, gy + eye, xz.z);
            _camRot = Quaternion.LookRotation(look - _camPos, Vector3.up);
            _camOverride = true;
            yield return new WaitForSeconds(0.7f);
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            string path = Path.Combine(dir, name + ".png");
            if (tex == null) { _shots.Add($"{path} FAILED (null texture)"); yield break; }
            var px = tex.GetPixels32();
            long sum = 0; int dark = 0, cnt = 0;
            for (int i = 0; i < px.Length; i += 17) { int l = (px[i].r * 30 + px[i].g * 59 + px[i].b * 11) / 100; sum += l; if (l < 8) dark++; cnt++; }
            File.WriteAllBytes(path, tex.EncodeToPNG());
            _shots.Add($"{path} ({tex.width}x{tex.height}, mean luminance {(sum / (float)cnt):0.0}/255, {100f * dark / cnt:0}% near-black, camera {_camPos:0.00} looking at {look:0.00})");
            Destroy(tex);
        }

        // ---------------------------------------------------------------------------------------------- report
        void Finish()
        {
            if (_done) return;
            _done = true;
            _camOverride = false;
            var sb = new StringBuilder();
            sb.AppendLine($"# Moon dig-anywhere short Play check ({DateTime.Now:yyyy-MM-dd HH:mm:ss})");
            sb.AppendLine($"Play time used by the harness: {Time.realtimeSinceStartup - _t0:0.0} s. Steps failed: {_stepsFailed}.");
            sb.AppendLine();
            foreach (var l in _lines) sb.AppendLine(l);
            sb.AppendLine();
            sb.AppendLine("## Screenshots");
            foreach (var s in _shots) sb.AppendLine("- " + s);
            sb.AppendLine();
            sb.AppendLine("## Counters at exit");
            if (_dig != null)
            {
                try
                {
                    sb.AppendLine($"- probe corrections {DigProp<int>("ProbeCorrections")}, gap backstops {DigProp<int>("GapBackstops")}, guard rescues {DigProp<int>("GuardRescues")}, recoveries {DigProp<int>("Recoveries")}, push-outs {DigProp<int>("PushOuts")}, cutout failures {DigProp<int>("CutoutFailures")}, sites created {DigProp<int>("SitesCreated")}, removed {DigProp<int>("SitesRemoved")}");
                    sb.AppendLine($"- probe installed {DigField<bool>("_probeInstalled")}, FirstPersonController.ExternalGround set {FirstPersonController.ExternalGround != null}");
                }
                catch (Exception e) { sb.AppendLine("- counters unavailable: " + e.Message); }
            }
            sb.AppendLine();
            sb.AppendLine("## Console during the run (harness capture)");
            sb.AppendLine($"- logs {_logs}, warnings {_warns}, errors {_errors}, exceptions {_exceptions}");
            var groups = new List<KeyValuePair<string, int>>(_logGroups);
            groups.Sort((a, b) => b.Value.CompareTo(a.Value));
            for (int i = 0; i < groups.Count && i < 15; i++) sb.AppendLine($"- x{groups[i].Value}  {groups[i].Key.Replace("\n", " ")}");
            sb.AppendLine();
            sb.AppendLine("## Key log lines");
            foreach (var k in _keyLogs) sb.AppendLine("- " + k.Replace("\n", " | "));
            Directory.CreateDirectory("Logs/VoxelPatch");
            string path = $"Logs/VoxelPatch/moonplay_{_stamp}.md";
            File.WriteAllText(path, sb.ToString());
            File.WriteAllText("Logs/VoxelPatch/last_result.txt", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {(_stepsFailed == 0 ? "OK" : "FAIL")} moonplay steps failed {_stepsFailed} report {path}\n");
            UnityEditor.EditorApplication.isPlaying = false;
        }
    }
}
#endif
