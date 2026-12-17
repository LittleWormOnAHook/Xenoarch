#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using DMI.Xenoarch.Player;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// Short automated Play check of the dig-anywhere ground safety and pit edges (Anthony asked for it, 9 Dec 2026, 3:59 PM; fix3 shots 5:24 PM:
    /// before/after-dig pairs from identical poses, a magenta hole-check frame per shot, body-shadow-off grazing shot, shot 01 repeats with the
    /// pit shader warm-up state).
    /// Editor only, experimental only: nothing here is in a build and no production or feature code is touched (the dig field is driven
    /// through reflection: it creates the pit exactly as a first stroke does). It only runs when Temp/xenoarch_moonplay.flag exists, which
    /// VoxelPatchMoonPlayTestTool writes just before it enters Play on a clean VoxelPatch_TonysMoon scene.
    /// Steps: spawn + ground confirmation; one pit a few metres ahead; 3 close screenshots of the rim; four 30 m walks out and back through the
    /// normal controller (CharacterController.Move each frame, physics running) crossing the site square edge; teleport 260 m away, wait for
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
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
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
                float sz = VoxelPatchMoonDigField.SiteSize + 0.5f;
                if (l.x < -0.5f || l.x > sz || l.z < -0.5f || l.z > sz) _phase.outsideFrames++;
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
            yield return WaitLoadingGone("before digging");

            // ---- pit spot, sun, fixed camera poses (fix3, 9 Dec 2026 5:24 PM: matched before/after pairs from identical poses)
            if (!GroundHit(p0 + fwd * 4f + Vector3.up * 6f, 14f, out var hit)) { Step("2 free-dig one pit", false, "no ground found 4 m ahead"); yield break; }
            _pitC = hit.point; _havePit = true;
            string dir = Path.GetFullPath("_AgentBackups/diganywhere_rimshots_fix3_20261209");
            Directory.CreateDirectory(dir);
            _camLocalPos = _cam.transform.localPosition; _camLocalRot = _cam.transform.localRotation;
            // Sun: horizontal direction the sunlight travels. The rim on the side the sun comes from shades the pit (shadowed rim);
            // the opposite rim is lit.
            Light sun = RenderSettings.sun;
            if (sun == null) foreach (var l in FindObjectsByType<Light>(FindObjectsInactive.Exclude)) if (l.type == LightType.Directional && l.shadows != LightShadows.None) { sun = l; break; }
            Vector3 sunTravel = sun != null ? Flat(sun.transform.forward) : fwd;
            Vector3 sunSide = -sunTravel;          // rim on this side of the pit is the shadowed one
            Vector3 litSide = sunTravel;
            Vector3 sunPerp = Vector3.Cross(Vector3.up, sunSide);
            Note($"sun {(sun != null ? sun.name : "not found, using player forward")}: light travels horizontally {sunTravel:0.00}, elevation {(sun != null ? -Mathf.Asin(Mathf.Clamp(sun.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg : 0f):0} deg");
            // Player-eye pose: the player's own head camera where he stands, aimed at the pit (shots 01, 08, 09, 10 and B2 all use it).
            Vector3 eyePos = _cam.transform.position;
            Quaternion eyeRot = Quaternion.LookRotation(_pitC - eyePos, Vector3.up);
            // Grazing pose (like shot 04): low camera on the shadowed side, 3 m out, looking across the rim. Computed once on the plain moon.
            Vector3 gXZ = _pitC + sunSide * 3.0f; float gy = gXZ.y;
            if (GroundHit(new Vector3(gXZ.x, gXZ.y + 8f, gXZ.z), 20f, out var gh)) gy = gh.point.y;
            Vector3 grazePos = new Vector3(gXZ.x, gy + 0.45f, gXZ.z);
            Quaternion grazeRot = Quaternion.LookRotation(_pitC + sunSide * 0.8f - grazePos, Vector3.up);
            Note($"poses: player eye {eyePos:0.00}, grazing {grazePos:0.00}; player body at {_rig.Root.position:0.00}");

            // ---- before the dig: the same two views on the plain moon
            _step = "before-dig shots";
            yield return CaptureAt(dir, "B1_before_dig_grazing_rim", grazePos, grazeRot);
            yield return CaptureAt(dir, "B2_before_dig_player_eye", eyePos, eyeRot);
            _camOverride = false;
            _cam.transform.localPosition = _camLocalPos; _cam.transform.localRotation = _camLocalRot;
            yield return null;

            // ---- 2. one pit 4 m ahead
            _step = "2 pit";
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

            // ---- 3. screenshots (quick rim check, Anthony 9 Dec 2026 4:29 PM: walks and far teleport skipped this time)
            _step = "3 screenshots";
            yield return WaitLoadingGone("before the screenshots");

            RingDiagnostics(right, fwd);

            // after the dig: the same two poses as B1 / B2
            yield return CaptureAt(dir, "A1_after_dig_grazing_rim", grazePos, grazeRot);
            yield return CaptureAt(dir, "01_player_eye_pit", eyePos, eyeRot);
            WashState("right after the dig (shot 01)");

            const float RimDist = 1.4f;      // rim is about 1.0-1.5 m from the pit centre
            Vector3 shadowRim = _pitC + sunSide * RimDist;
            Vector3 litRim = _pitC + litSide * RimDist;
            // close-ups: camera 1.6 m outside the rim, 1.0 m above the ground, looking at the rim
            yield return Shot(dir, "02_shadowed_rim_close_a", _pitC + sunSide * (RimDist + 1.6f), 1.0f, shadowRim);
            yield return Shot(dir, "03_lit_rim_close_a", _pitC + litSide * (RimDist + 1.6f), 1.0f, litRim);
            // grazing: low camera on the shadowed side, 3 m out, looking across the rim (same pose as A1), then with the player body's shadow off
            yield return CaptureAt(dir, "04_grazing_low_shadowed_side", grazePos, grazeRot);
            var shadowsOff = BodyShadowsOff();
            yield return null;
            yield return CaptureAt(dir, "04b_grazing_body_shadow_off", grazePos, grazeRot);
            RestoreShadows(shadowsOff);
            Note($"04b: {shadowsOff.Count} player renderers had shadow casting turned off for that shot, restored after");

            // gap debug tint
            var tintField = typeof(VoxelPatchMoonDigField).GetField("debugGapTint", All);
            tintField.SetValue(_dig, true);
            yield return null;
            yield return Shot(dir, "05_shadowed_rim_close_gap_tint_on", _pitC + sunSide * (RimDist + 1.6f), 1.0f, shadowRim);
            // wide gap-tint view from the player eye (the real player-eye pose; the 4:51 PM run reused shot 02's camera here)
            yield return CaptureAt(dir, "08_player_eye_gap_tint_on", eyePos, eyeRot);
            tintField.SetValue(_dig, false);
            yield return null;
            Note($"debug gap tint set back to {(bool)tintField.GetValue(_dig)}");

            // same close-ups from a slightly different angle (camera moved 0.45 m sideways and 0.25 m closer, same look target)
            yield return Shot(dir, "06_shadowed_rim_close_b_shifted", _pitC + sunSide * (RimDist + 1.35f) + sunPerp * 0.45f, 1.1f, shadowRim);
            yield return Shot(dir, "07_lit_rim_close_b_shifted", _pitC + litSide * (RimDist + 1.35f) + sunPerp * 0.45f, 1.1f, litRim);

            // shot 01 repeated at the end of the run and again about 10 s later (wash check)
            yield return CaptureAt(dir, "09_player_eye_end", eyePos, eyeRot);
            WashState("end of the run (shot 09)");
            yield return new WaitForSeconds(10f);
            yield return CaptureAt(dir, "10_player_eye_end_plus_10s", eyePos, eyeRot);
            WashState("10 s later (shot 10)");

            _camOverride = false;
            _cam.transform.localPosition = _camLocalPos; _cam.transform.localRotation = _camLocalRot;
            Step("3 screenshots", _shots.Count >= 14 && !_shots.Exists(s => s.Contains("FAILED") || s.Contains("LOADING SCREEN")), $"{_shots.Count} captured to {dir}");
            Note("walks and far teleport skipped (quick rim screenshot run)");
        }

        // Overlap strip diagnostic (9 Dec 2026, 4:38 PM): at ring points outside the moon's cut but inside the voxel ground's show area, how far
        // is the drawn moon (re-resolved NOW from SGT's shown triangles) from the voxel surface the site was seeded with? dev > 0: moon above
        // the voxel (the voxel is hidden). dev < 0: the voxel ground is above the moon there and would show through.
        void RingDiagnostics(Vector3 right, Vector3 fwd)
        {
            try
            {
                var lt = _site.Landscape.transform; float scale = _site.MoonScale; Vector3 moonC = lt.position;
                var cut = Fld<byte[]>(_pit, "cut"); var show = Fld<byte[]>(_pit, "show");
                int Cells = Mathf.RoundToInt(VoxelPatchMoonDigField.SiteSize * 4f); const float Erode = 0.25f, Dilate = 3f;
                var pts = new List<Vector3>(); var ptsSd = new List<Vector2>();
                for (int a = 0; a < 24; a++)
                for (float rad = 1.8f; rad <= 3.7f; rad += 0.3f)
                {
                    float ang = a * Mathf.PI * 2f / 24f;
                    var p = _pitC + (right * Mathf.Cos(ang) + fwd * Mathf.Sin(ang)) * rad;
                    var up = _pitRoot.up;
                    if (!_patch.Raycast(new Ray(p + up * 4f, -up), 12f, out var h) || !_patch.Owns(h.collider)) continue;
                    var l = _pitRoot.InverseTransformPoint(h.point);
                    float sdC = VoxelPatchDigLayout.SampleSd(cut, Cells, Cells, l.x * 4f, l.z * 4f);
                    float sdS = VoxelPatchDigLayout.SampleSd(show, Cells, Cells, l.x * 4f, l.z * 4f);
                    if (sdC > Erode && sdS < Dilate) { pts.Add(h.point); ptsSd.Add(new Vector2(sdC, sdS)); }
                }
                int n = pts.Count;
                if (n == 0) { Note("ring diagnostic: no sample points in the overlap strip"); return; }
                var dirs = new NativeArray<double3>(n, Allocator.TempJob); var radii = new NativeArray<double>(n, Allocator.TempJob);
                try
                {
                    for (int i = 0; i < n; i++)
                    {
                        var ld = lt.InverseTransformDirection((pts[i] - moonC).normalized).normalized;
                        dirs[i] = new double3(ld.x, ld.y, ld.z);
                    }
                    if (!_site.Heights.SampleSurfaceRadii(dirs, radii)) { Note("ring diagnostic: height sampling failed"); return; }
                    var auth = radii.ToArray();
                    var cd = lt.InverseTransformDirection((_pitRoot.position - moonC).normalized).normalized;
                    var st = VoxelPatchMoonRenderedHeights.Resolve(_site.Landscape, _site.Heights, new double3(cd.x, cd.y, cd.z), VoxelPatchMoonDigField.SiteSize * 0.7072 / scale, dirs, radii);
                    float mn = float.MaxValue, mx = float.MinValue, sum = 0f, amn = float.MaxValue, amx = float.MinValue; int above1 = 0, above4 = 0, above20 = 0;
                    for (int i = 0; i < n; i++)
                    {
                        float vr = (pts[i] - moonC).magnitude;
                        float dev = (float)(radii[i] * scale) - vr, adev = (float)(auth[i] * scale) - vr;
                        mn = Mathf.Min(mn, dev); mx = Mathf.Max(mx, dev); sum += dev; amn = Mathf.Min(amn, adev); amx = Mathf.Max(amx, adev);
                        if (dev < -0.01f) above1++; if (dev < -0.04f) above4++; if (dev < -0.20f) above20++;
                    }
                    Note($"RING DIAGNOSTIC (overlap strip, outside the cut, inside the voxel show area): {n} points. Drawn moon now minus voxel surface: min {mn:0.000} m, mean {sum / n:0.000} m, max {mx:0.000} m " +
                         $"(negative = voxel above the moon). Voxel above the moon by more than 1 cm: {above1}, 4 cm: {above4}, 20 cm: {above20}. " +
                         $"Height function minus voxel surface: min {amn:0.000} m, max {amx:0.000} m. Re-resolve: {st}");
                }
                finally { dirs.Dispose(); radii.Dispose(); }
            }
            catch (Exception e) { Note("ring diagnostic failed: " + e.GetType().Name + " " + e.Message); }
        }

        // Waits until the game's loading screen (SceneLoader) is gone, then settles about 1 s. The 4:26 PM run took its screenshots while
        // the loading screen was still up (ground was confirmed at 17 s, the loading screen ended at 28 s).
        IEnumerator WaitLoadingGone(string why)
        {
            float t = Time.realtimeSinceStartup;
            while (DMI.Xenoarch.Scenes.SceneLoader.Busy && Time.realtimeSinceStartup - t < 120f) yield return null;
            bool stillBusy = DMI.Xenoarch.Scenes.SceneLoader.Busy;
            yield return new WaitForSeconds(1f);
            Note($"loading screen {(stillBusy ? "STILL UP after 120 s" : "gone")} {why} (waited {Time.realtimeSinceStartup - t:0.0} s), settled 1 s");
        }

        IEnumerator Shot(string dir, string name, Vector3 xz, float eye, Vector3 look)
        {
            float gy = xz.y;
            if (GroundHit(new Vector3(xz.x, xz.y + 8f, xz.z), 20f, out var h)) gy = h.point.y;
            _camPos = new Vector3(xz.x, gy + eye, xz.z);
            _camRot = Quaternion.LookRotation(look - _camPos, Vector3.up);
            _camOverride = true;
            yield return Capture(dir, name);
        }

        // Captures the Game view at the end of a frame and records simple content checks: overall brightness, near-black share, and an
        // "orange loading planet" share (the loading screen is a large orange planet with white streaks on black).
        IEnumerator Capture(string dir, string name)
        {
            yield return new WaitForSeconds(0.7f);
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            string path = Path.Combine(dir, name + ".png");
            if (tex == null) { _shots.Add($"{path} FAILED (null texture)"); yield break; }
            var px = tex.GetPixels32();
            long sum = 0; int dark = 0, orange = 0, magenta = 0, cnt = 0;
            for (int i = 0; i < px.Length; i += 17)
            {
                int rr = px[i].r, gg = px[i].g, bb = px[i].b;
                int l = (rr * 30 + gg * 59 + bb * 11) / 100; sum += l; if (l < 8) dark++;
                if (rr > 120 && rr > gg + 30 && gg > bb + 20) orange++;
                if (rr > 150 && bb > 150 && gg < 80) magenta++;
                cnt++;
            }
            float orangePct = 100f * orange / cnt;
            File.WriteAllBytes(path, tex.EncodeToPNG());
            int w = tex.width, h = tex.height;
            Destroy(tex);
            yield return null;   // render the hole-check frame outside the end-of-frame capture (same pose, re-applied in LateUpdate)
            string holes = HoleCheck(dir, name, w, h);
            _shots.Add($"{path} ({w}x{h}, mean luminance {(sum / (float)cnt):0.0}/255, {100f * dark / cnt:0}% near-black, {orangePct:0.0}% orange-planet pixels, " +
                       $"{100f * magenta / cnt:0.00}% magenta pixels, camera {_camPos:0.00}, SceneLoader busy {DMI.Xenoarch.Scenes.SceneLoader.Busy}, " +
                       $"pit shader ready {(_dig != null && _dig.PitShaderReady)}) HOLE CHECK: {holes}" +
                       (orangePct > 8f ? " LOADING SCREEN?" : ""));
        }

        IEnumerator CaptureAt(string dir, string name, Vector3 pos, Quaternion rot)
        {
            _camPos = pos; _camRot = rot; _camOverride = true;
            yield return Capture(dir, name);
        }

        // Hole check (fix3, 9 Dec 2026): the same camera pose rendered again with only the moon and pit layers, no HUD, no shadows, no post,
        // on a pure magenta clear. Any magenta below the horizon is a pixel where neither the moon nor the voxel ground drew: a real hole.
        // Saved next to the shot as <name>_holecheck.png. Above-horizon pixels are sky and are not counted.
        Camera _holeCam; RenderTexture _holeRt; Texture2D _holeTex; int _holeMask = -1; string _holeMaskNote;
        string HoleCheck(string dir, string name, int w, int h)
        {
            try
            {
                if (_holeMask < 0)
                {
                    int mask = 0; var names = new SortedSet<string>();
                    foreach (var r in _site.Landscape.GetComponentsInChildren<Renderer>(true)) { mask |= 1 << r.gameObject.layer; names.Add(LayerMask.LayerToName(r.gameObject.layer)); }
                    mask |= 1 << _dig.gameObject.layer; names.Add(LayerMask.LayerToName(_dig.gameObject.layer));
                    _holeMask = mask; _holeMaskNote = string.Join("+", names);
                }
                if (_holeCam == null)
                {
                    var go = new GameObject("VoxelPatch hole-check camera (harness)") { hideFlags = HideFlags.DontSave };
                    _holeCam = go.AddComponent<Camera>();
                    _holeCam.enabled = false;
                }
                if (_holeRt == null || _holeRt.width != w || _holeRt.height != h)
                {
                    if (_holeRt != null) _holeRt.Release();
                    _holeRt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { name = "hole check", antiAliasing = 1 };
                    _holeTex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                }
                _holeCam.CopyFrom(_cam);
                _holeCam.cullingMask = _holeMask;
                _holeCam.clearFlags = CameraClearFlags.SolidColor;
                _holeCam.backgroundColor = new Color(1f, 0f, 1f, 1f);
                _holeCam.allowHDR = false; _holeCam.allowMSAA = false;
                _holeCam.targetTexture = _holeRt;
                var urp = Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime");
                if (urp != null)
                {
                    var d = _holeCam.GetComponent(urp) ?? _holeCam.gameObject.AddComponent(urp);
                    urp.GetProperty("renderShadows")?.SetValue(d, false);
                    urp.GetProperty("renderPostProcessing")?.SetValue(d, false);
                }
                _holeCam.Render();
                var prev = RenderTexture.active;
                RenderTexture.active = _holeRt;
                _holeTex.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                _holeTex.Apply(false);
                RenderTexture.active = prev;
                _holeCam.targetTexture = null;
                File.WriteAllBytes(Path.Combine(dir, name + "_holecheck.png"), _holeTex.EncodeToPNG());
                // Analytic view rays (pinhole): below the horizon = pointing below the camera's local horizontal (moon radial up).
                var px = _holeTex.GetPixels32();
                var t = _holeCam.transform;
                Vector3 up = (t.position - _site.Landscape.transform.position).normalized;
                float tanY = Mathf.Tan(_holeCam.fieldOfView * 0.5f * Mathf.Deg2Rad), tanX = tanY * _holeCam.aspect;
                int below = 0, holes = 0, minX = w, maxX = -1, minY = h, maxY = -1;
                for (int y = 0; y < h; y += 2)
                for (int x = 0; x < w; x += 2)
                {
                    var dirv = t.forward + t.right * ((2f * (x + 0.5f) / w - 1f) * tanX) + t.up * ((2f * (y + 0.5f) / h - 1f) * tanY);
                    if (Vector3.Dot(dirv.normalized, up) > -0.01f) continue;
                    below++;
                    var c = px[y * w + x];
                    if (c.r > 200 && c.b > 200 && c.g < 60)
                    {
                        holes++;
                        if (x < minX) minX = x; if (x > maxX) maxX = x;
                        if (y < minY) minY = y; if (y > maxY) maxY = y;
                    }
                }
                string where = holes > 0 ? $", hole pixels within x {minX}-{maxX}, y {h - 1 - maxY}-{h - 1 - minY} (top-left origin)" : "";
                return $"{(below > 0 ? 100.0 * holes / below : 0):0.000}% magenta below the horizon ({holes} of {below} sampled pixels{where}; layers {_holeMaskNote})";
            }
            catch (Exception e) { return "hole check failed: " + e.GetType().Name + " " + e.Message; }
        }

        List<KeyValuePair<Renderer, UnityEngine.Rendering.ShadowCastingMode>> BodyShadowsOff()
        {
            var list = new List<KeyValuePair<Renderer, UnityEngine.Rendering.ShadowCastingMode>>();
            if (_rig == null || _rig.Root == null) return list;
            foreach (var r in _rig.Root.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off) continue;
                list.Add(new KeyValuePair<Renderer, UnityEngine.Rendering.ShadowCastingMode>(r, r.shadowCastingMode));
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            return list;
        }

        static void RestoreShadows(List<KeyValuePair<Renderer, UnityEngine.Rendering.ShadowCastingMode>> list)
        {
            foreach (var kv in list) if (kv.Key != null) kv.Key.shadowCastingMode = kv.Value;
        }

        // Cyan wash check: pit shader warm-up state, the site's first draw time, the compiler state and the mask, logged with each shot-01 repeat.
        void WashState(string when)
        {
            try
            {
                float firstShown = _pit != null ? Fld<float>(_pit, "firstShownAt") : -1f;
                var bd = _pit != null ? Fld<GameObject>(_pit, "backdrop") : null;
                Note($"WASH STATE {when}: pit shader {_dig.PitWarmNote} (warm-up started {_dig.PitWarmStartedAt:0.0} s, ready {_dig.PitShaderReady}); " +
                     $"site first drawn at {(firstShown >= 0f ? firstShown.ToString("0.0", Inv) + " s" : "not yet")}; shader compiler busy {UnityEditor.ShaderUtil.anythingCompiling}; " +
                     $"mask slots on {Shader.GetGlobalVector("_VX_DigMaskSlotOn")}; gap sheet active {(bd != null && bd.activeSelf)}; " +
                     $"moon shown triangles {(_site.Landscape.visuals != null ? _site.Landscape.visuals.Count : -1)}, observers {_site.Landscape.Observers.Count}; now {Time.realtimeSinceStartup:0.0} s (realtime since startup)");
            }
            catch (Exception e) { Note("wash state unavailable: " + e.Message); }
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
