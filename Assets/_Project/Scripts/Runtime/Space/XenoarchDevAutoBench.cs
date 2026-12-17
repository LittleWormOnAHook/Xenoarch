using System.Collections;
using System.Reflection;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Scenes;
using DMI.Xenoarch.Ship;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// DEV / TESTING (t1215u, editor only): hands-off Space PSO trace + benchmark run. Armed only by
    /// Temp/xenoarch_autobench.trigger (XenoarchAutoBench, Editor), which sets SessionState <see cref="Key"/> to "record" or
    /// "verify". Starts a throw-away Test All session aboard the ship parked at Tony's Moon (no saves; main menu bypassed, the
    /// loading screen and its warmups run as normal), sits at the helm, takes the controls, starts the built-in benchmark (same as
    /// F6), switches 1P/3P several times, then runs the real Tony's Moon approach + auto-landing, stops the benchmark, saves the
    /// PSO trace (record) and stops Play through the stop trigger. The player's saved 1P/3P preference is restored.
    /// t1225u: also runs in a Development player when launched with -xenoautobench (mode "player"; quits when done; the
    /// report goes to persistentDataPath/Benchmarks). Release players never start it. Every frame >= 200 ms is logged with
    /// the run phase, plus the worst frame per phase at the end.
    /// </summary>
    public sealed class XenoarchDevAutoBench : MonoBehaviour
    {
        public const string Key = "Xenoarch.DevAutoBench";
        string _mode;
        bool _prevRunInBackground, _prevThird, _thirdTouched;
        string _phase = "menu";
        readonly System.Collections.Generic.List<string> _phaseOrder = new System.Collections.Generic.List<string>();
        readonly System.Collections.Generic.Dictionary<string, float> _phaseWorst = new System.Collections.Generic.Dictionary<string, float>();
        static bool s_started;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void ResetStatics() => s_started = false;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (s_started) return;
            string mode = "";
#if UNITY_EDITOR
            mode = UnityEditor.SessionState.GetString(Key, "");
            if (string.IsNullOrEmpty(mode)) return;
            UnityEditor.SessionState.SetString(Key, "");   // one shot
#else
            if (!Debug.isDebugBuild) return;
            foreach (var a in System.Environment.GetCommandLineArgs())
                if (string.Equals(a, "-xenoautobench", System.StringComparison.OrdinalIgnoreCase)) mode = "player";
            if (string.IsNullOrEmpty(mode)) return;
#endif
            s_started = true;
            var go = new GameObject("[XenoarchDevAutoBench]");
            DontDestroyOnLoad(go);
            var r = go.AddComponent<XenoarchDevAutoBench>();
            r._mode = mode;
            r._prevRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            r.StartCoroutine(r.Run());
        }

        void OnDestroy()
        {
            Application.runInBackground = _prevRunInBackground;
            if (_thirdTouched) SpaceShipPilot.ThirdPerson = _prevThird;
        }

        static void Say(string s) => Debug.Log("[AutoBench] " + s);

        void SetPhase(string p) { _phase = p; }

#if UNITY_EDITOR
        // Optional (t1225u): Temp/xenoarch_helmcap.on containing a point name ("helm" or "sw1to1P") starts a normal (non-deep,
        // no call stacks) 3 s profiler capture there, read by XenoarchGcDump.
        static bool CapAt(string point)
        {
            const string f = "Temp/xenoarch_helmcap.on";
            if (!System.IO.File.Exists(f)) return false;
            string want = "helm"; try { want = System.IO.File.ReadAllText(f).Trim(); } catch { }
            if (want != point && !(point == "helm" && want == "1")) return false;
            System.IO.File.WriteAllText("Temp/xenoarch_gcdump.trigger", "capture 3 nostack");
            return true;
        }
#endif

        void Update()
        {
            if (_phase == "boarding" && SceneManager.GetActiveScene().name == SceneNames.ShipStarter) _phase = "after-boarding";
            float dt = Time.unscaledDeltaTime * 1000f;
            if (!_phaseWorst.TryGetValue(_phase, out float w)) { _phaseOrder.Add(_phase); w = 0f; }
            if (dt > w) _phaseWorst[_phase] = dt;
            if (dt >= 200f) Say($"frame>200 {dt:0} ms phase={_phase} frame={Time.frameCount}");
        }

        void LogPhaseWorst()
        {
            var sb = new System.Text.StringBuilder("worst frame per phase:");
            foreach (var p in _phaseOrder) sb.Append($" {p}={_phaseWorst[p]:0}ms");
            Say(sb.ToString());
        }

        void Stop(string why)
        {
            Say("STOP: " + why);
            LogPhaseWorst();
            if (_thirdTouched) { SpaceShipPilot.ThirdPerson = _prevThird; _thirdTouched = false; }
            BenchCall("StopRecording", "autobench");
            if (_mode == "record") { string p = SpaceViewWarmup.SaveTraceNow(); Say("trace save: " + (p ?? "not tracing")); }
#if UNITY_EDITOR
            try { System.IO.File.WriteAllText("Temp/xenoarch_stopplay.trigger", "autobench done"); } catch { UnityEditor.EditorApplication.isPlaying = false; }
#else
            Application.Quit();
#endif
            enabled = false;
        }

        static object Harness()
        {
            var f = typeof(XenoarchBenchmarkHarness).GetField("s_instance", BindingFlags.NonPublic | BindingFlags.Static);
            return f != null ? f.GetValue(null) : null;
        }

        static bool BenchCall(string method, params object[] args)
        {
            var h = Harness();
            if (h == null) return false;
            var m = typeof(XenoarchBenchmarkHarness).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance);
            if (m == null) return false;
            if (method == "StopRecording" && !XenoarchBenchmarkHarness.IsRecording) return false;
            m.Invoke(h, args);
            return true;
        }

        IEnumerator Wait(float s) { yield return new WaitForSecondsRealtime(s); }

        IEnumerator Run()
        {
            float t0 = Time.realtimeSinceStartup;
            bool Late(float s) => Time.realtimeSinceStartup - t0 > s;
            Say("mode " + _mode + ", trace active " + SpaceViewWarmup.TraceActive);
            while ((XenoarchRuntime.Instance == null || XenoarchRuntime.Session == null || SceneLoader.Busy
                    || SceneManager.GetActiveScene().name != SceneNames.MainMenu) && !Late(120f)) yield return null;
            var rt = XenoarchRuntime.Instance;
            if (rt == null) { Stop("no XenoarchRuntime"); yield break; }
            string info = ""; bool started = false;
            for (int i = 0; i < 12 && !started; i++)
            {
                yield return Wait(1.5f);
                while (SceneLoader.Busy) yield return null;
                yield return Wait(0.5f);
                if (SceneLoader.Busy) continue;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                started = rt.DevStartAboard(TonysMoonIds.BodyId, out info);
#else
                info = "release player: dev start is not available";   // XenoarchRuntime.DevStartAboard exists only in editor / development builds
#endif
            }
            Say("start aboard: " + started + " " + info);
            if (started) SetPhase("boarding");
            if (!started) { Stop("DevStartAboard failed"); yield break; }
            yield return Wait(1f);
            while (SceneLoader.Busy && !Late(240f)) yield return null;
            yield return Wait(3f);
            SetPhase("aboard-idle");

            // Sit at the helm seat and take the controls (what E on the helm + R do).
            var fpc = FindAnyObjectByType<FirstPersonController>();
            var helm = FindAnyObjectByType<CockpitHelm>();
            CockpitSeat seat = null; float bd = float.MaxValue;
            if (helm != null)
                foreach (var s in FindObjectsByType<CockpitSeat>(FindObjectsInactive.Exclude))
                {
                    float dd = (s.transform.position - helm.transform.position).sqrMagnitude;
                    if (dd < bd) { bd = dd; seat = s; }
                }
            if (fpc == null || seat == null) { Stop("no player or helm seat"); yield break; }
            _prevThird = SpaceShipPilot.ThirdPerson; _thirdTouched = true;
            SpaceShipPilot.ThirdPerson = false;
#if UNITY_EDITOR
            // Optional (t1225u): a normal (non-deep, no call stacks) profiler capture across the helm sit, read by XenoarchGcDump.
            if (CapAt("helm")) yield return Wait(0.5f);
#endif
            SetPhase("helm-sit");
            bool sat = seat.Sit(fpc);
            float ts = Time.realtimeSinceStartup;
            while ((CockpitSeat.Occupied != seat || seat.Transitioning) && Time.realtimeSinceStartup - ts < 10f) yield return null;
            Say("seated: " + sat + " " + (CockpitSeat.Occupied == seat));
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Pilot == null) { Stop("no SpaceFlightDirector/pilot"); yield break; }
            d.Pilot.TakeControls();
            float tc = Time.realtimeSinceStartup;
            while (!(d.Pilot.Controlling && d.SpaceViewShown && d.CameraRig != null && d.CameraRig.Bound) && Time.realtimeSinceStartup - tc < 20f) yield return null;
            Say("controls: " + d.Pilot.Controlling + " spaceView " + d.SpaceViewShown);
            if (!d.Pilot.Controlling) { Stop("TakeControls failed"); yield break; }
            yield return Wait(1.5f);
            SetPhase("helm-1P-settle");
            yield return Wait(2.5f);   // 1P settle (safety-net warm, 1P cabin draws)

            bool benchOn = BenchCall("StartRecording");
            if (benchOn)
            {
                var lf = typeof(XenoarchBenchmarkHarness).GetField("_label", BindingFlags.NonPublic | BindingFlags.Instance);
                if (lf != null) lf.SetValue(Harness(), "autobench_" + _mode);
            }
            Say("benchmark started: " + benchOn);
            SetPhase("bench-1P");
            yield return Wait(3f);

            for (int i = 0; i < 4; i++)
            {
                SpaceShipPilot.ThirdPerson = true;  Say($"switch {i + 1}: 1P->3P"); SetPhase($"sw{i + 1}-to3P"); yield return Wait(5f);
#if UNITY_EDITOR
                if (i == 0 && CapAt("sw1to1P")) yield return Wait(0.5f);
#endif
                SpaceShipPilot.ThirdPerson = false; Say($"switch {i + 1}: 3P->1P"); SetPhase($"sw{i + 1}-to1P"); yield return Wait(5f);
            }

            // Approach + landing on Tony's Moon (same path as the lighting playtest), from the 1P view.
            d.Pilot.ReleaseControls();
            SetPhase("release");
            yield return Wait(1f);
            SetPhase("approach");
            d = SpaceFlightDirector.Instance;
            if (d == null || d.Builder == null || d.Origin == null || !d.Builder.Bodies.ContainsKey(TonysMoonIds.BodyId)) { Stop("no space view for the approach"); yield break; }
            var anchor = d.Builder.Bodies[TonysMoonIds.BodyId];
            var body = XenoarchRuntime.Session.Exploration.Galaxy.FindBody(TonysMoonIds.BodyId);
            var dir = (d.Origin.Focus - anchor.position).Normalized;
            d.Origin.ResetTo(anchor.position + dir * (TonysMoonApproach.CloseUpRadiusMeters + 2000.0));
            d.StoreShipPose();
            float ta = Time.realtimeSinceStartup;
            while (!TonysMoonApproach.IsClose && Time.realtimeSinceStartup - ta < 40f) yield return null;
            Say("close-up: " + TonysMoonApproach.IsClose);
            yield return Wait(8f);
            for (int i = 0; i < 6; i++)
            {
                float surf = TonysMoonLanding.SampledSurfaceRadius(dir.ToVector3());
                d.Origin.ResetTo(anchor.position + dir * (surf + 250.0));
                d.StoreShipPose();
                yield return Wait(1f);
            }
            bool began = false;
            for (int i = 0; i < 10 && !began; i++)
            {
                began = TonysMoonLanding.BeginDescent(body, anchor);
                if (!began) yield return Wait(1f);
            }
            Say("descent started: " + began);
            SetPhase("landing");
            if (began)
            {
                float tl = Time.realtimeSinceStartup;
                while (!TonysMoonLanding.IsTouchedDown && Time.realtimeSinceStartup - tl < 60f) yield return null;
                Say("touched down: " + TonysMoonLanding.IsTouchedDown);
                yield return Wait(10f);
            }
            Stop("done");
        }
    }
}
