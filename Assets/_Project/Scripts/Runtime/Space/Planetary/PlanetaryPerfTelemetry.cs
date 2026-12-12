using System.Diagnostics;
using System.Text;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;
using Debug = UnityEngine.Debug;

namespace DMI.Xenoarch.Planetary
{
    /// <summary>
    /// Lightweight planetary performance telemetry (no deep profiling): Stopwatch timings from the collision pipeline,
    /// ProfilerRecorder main-thread time, FrameTimingManager GPU time when the platform reports it, and memory counters.
    /// Logs one <c>[PlanetPerf]</c> line per phase change and every <see cref="SnapshotSeconds"/> while a phase is active,
    /// plus an immediate line for any frame slower than <see cref="HitchMs"/>.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    public sealed class PlanetaryPerfTelemetry : MonoBehaviour
    {
        public const float SnapshotSeconds = 5f;
        public const float HitchMs = 50f;

        static PlanetaryPerfTelemetry s_instance;
        public static bool Enabled = true;
        public static string Phase { get; private set; }

        /// <summary>Counter streams forwarded to <see cref="Sink"/> (benchmark harness) in addition to the per-phase [PlanetPerf] log line.</summary>
        public enum CounterKind { ColliderGen, ColliderGenBlocking, ColliderUpload, ColliderBake, ColliderSwap, ExcavationStroke }

        /// <summary>Optional sink set by the benchmark harness while recording; receives every counter report (milliseconds). May be called from any thread.</summary>
        public static System.Action<CounterKind, double> Sink;

        static int s_captureFrame = -1;
        /// <summary>Frame index of the last <c>FrameTimingManager.CaptureFrameTimings</c> call made here (lets the harness avoid capturing twice in one frame).</summary>
        public static int CaptureFrame => s_captureFrame;

        ProfilerRecorder _mainThread;
        readonly FrameTiming[] _timings = new FrameTiming[1];
        readonly StringBuilder _sb = new StringBuilder(320);

        string _nextPhase;
        float _phaseUntil;
        float _phaseStart, _snapStart;
        int _frames;
        double _frameSum, _frameMax, _mainSum, _gpuSum;
        int _mainCount, _gpuCount, _hitches;
        Accum _gen, _genBlock, _upload, _bake, _swap;

        struct Accum
        {
            public int Count;
            public double Sum, Max;
            public void Add(double ms) { Count++; Sum += ms; if (ms > Max) Max = ms; }
            public string Format() => Count == 0 ? "-" : $"{Sum / Count:0.00}/{Max:0.00}ms x{Count}";
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { s_instance = null; Phase = null; Enabled = true; Sink = null; s_captureFrame = -1; }

        static PlanetaryPerfTelemetry Instance
        {
            get
            {
                if (s_instance == null && Application.isPlaying)
                {
                    var go = new GameObject("[Planetary Perf Telemetry]");
                    go.hideFlags = HideFlags.DontSave;
                    DontDestroyOnLoad(go);
                    s_instance = go.AddComponent<PlanetaryPerfTelemetry>();
                }
                return s_instance;
            }
        }

        /// <summary>Begin a phase (null ends telemetry). Optional hold: after <paramref name="holdSeconds"/> switch to <paramref name="then"/>.</summary>
        public static void SetPhase(string phase, float holdSeconds = 0f, string then = null)
        {
            if (!Enabled || !Application.isPlaying) return;
            if (phase == null && s_instance == null) return;
            var t = Instance;
            if (t == null) return;
            if (phase == Phase && holdSeconds <= 0f) return;
            t.Flush(Phase != null ? "end" : null);
            Phase = phase;
            t._nextPhase = holdSeconds > 0f ? then : null;
            t._phaseUntil = holdSeconds > 0f ? Time.unscaledTime + holdSeconds : 0f;
            t._phaseStart = Time.unscaledTime;
            t.ResetWindow();
        }

        public static void ReportGeneration(double totalMs, double blockingMs)
        {
            if (s_instance != null) { s_instance._gen.Add(totalMs); s_instance._genBlock.Add(blockingMs); }
            var sink = Sink; if (sink != null) { sink(CounterKind.ColliderGen, totalMs); sink(CounterKind.ColliderGenBlocking, blockingMs); }
        }
        public static void ReportUpload(double ms) { if (s_instance != null) s_instance._upload.Add(ms); Sink?.Invoke(CounterKind.ColliderUpload, ms); }
        public static void ReportBake(double ms) { if (s_instance != null) s_instance._bake.Add(ms); Sink?.Invoke(CounterKind.ColliderBake, ms); }
        public static void ReportSwap(double ms) { if (s_instance != null) s_instance._swap.Add(ms); Sink?.Invoke(CounterKind.ColliderSwap, ms); }
        /// <summary>One excavation stroke (grid update + mesh rebuild + carve queue) on the main thread, in ms.</summary>
        public static void ReportExcavation(double ms) { Sink?.Invoke(CounterKind.ExcavationStroke, ms); }
        public static void Marker(string what)
        {
            if (!Enabled || Phase == null) return;
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[PlanetPerf] marker {0} phase={1} t={2:0.00}s frame={3}", what, Phase, Time.unscaledTime, Time.frameCount);
        }

        public static double TicksToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        void OnEnable()
        {
            _mainThread = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 15);
        }

        void OnDisable()
        {
            _mainThread.Dispose();
        }

        void ResetWindow()
        {
            _snapStart = Time.unscaledTime;
            _frames = 0; _frameSum = _frameMax = _mainSum = _gpuSum = 0;
            _mainCount = _gpuCount = _hitches = 0;
            _gen = _genBlock = _upload = _bake = _swap = default;
        }

        void LateUpdate()
        {
            if (Phase == null) return;
            double frameMs = Time.unscaledDeltaTime * 1000.0;
            _frames++;
            _frameSum += frameMs;
            if (frameMs > _frameMax) _frameMax = frameMs;
            if (frameMs > HitchMs && _frames > 1)
            {
                _hitches++;
                Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[PlanetPerf] hitch {0:0.0}ms phase={1} frame={2}", frameMs, Phase, Time.frameCount);
            }
            if (_mainThread.Valid && _mainThread.Count > 0)
            {
                _mainSum += _mainThread.LastValue * 1e-6; // ns -> ms
                _mainCount++;
            }
            s_captureFrame = Time.frameCount;
            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, _timings) > 0 && _timings[0].gpuFrameTime > 0.0)
            {
                _gpuSum += _timings[0].gpuFrameTime;
                _gpuCount++;
            }

            if (_phaseUntil > 0f && Time.unscaledTime >= _phaseUntil)
            {
                var next = _nextPhase;
                _phaseUntil = 0f;
                SetPhase(next);
                return;
            }
            if (Time.unscaledTime - _snapStart >= SnapshotSeconds) { Flush("snapshot"); ResetWindow(); }
        }

        void Flush(string kind)
        {
            if (kind == null || Phase == null || _frames == 0) return;
            float span = Mathf.Max(1e-3f, Time.unscaledTime - _snapStart);
            _sb.Clear();
            _sb.Append("[PlanetPerf] ").Append(kind).Append(" phase=").Append(Phase)
               .Append(" t=").Append((Time.unscaledTime - _phaseStart).ToString("0.0")).Append('s')
               .Append(" fps=").Append((_frames / span).ToString("0.0"))
               .Append(" frame avg/max=").Append((_frameSum / _frames).ToString("0.0")).Append('/').Append(_frameMax.ToString("0.0")).Append("ms")
               .Append(" main=").Append(_mainCount > 0 ? (_mainSum / _mainCount).ToString("0.0") + "ms" : "N/A")
               .Append(" gpu=").Append(_gpuCount > 0 ? (_gpuSum / _gpuCount).ToString("0.0") + "ms" : "N/A")
               .Append(" hitches>").Append(HitchMs.ToString("0")).Append("ms=").Append(_hitches)
               .Append(" | collider gen=").Append(_gen.Format())
               .Append(" genBlock=").Append(_genBlock.Format())
               .Append(" upload=").Append(_upload.Format())
               .Append(" bake=").Append(_bake.Format())
               .Append(" swap=").Append(_swap.Format())
               .Append(" | mem alloc=").Append((Profiler.GetTotalAllocatedMemoryLong() / 1048576.0).ToString("0")).Append("MB")
               .Append(" reserved=").Append((Profiler.GetTotalReservedMemoryLong() / 1048576.0).ToString("0")).Append("MB")
               .Append(" managed=").Append((System.GC.GetTotalMemory(false) / 1048576.0).ToString("0")).Append("MB")
               .Append(" tex=").Append((Texture.currentTextureMemory / 1048576.0).ToString("0")).Append("MB");
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", _sb.ToString());
        }
    }
}
