using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.Vehicles;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Scripting;
using Debug = UnityEngine.Debug;

namespace DMI.Xenoarch.Core
{
    // ------------------------------------------------------------------ report model (JsonUtility-serialisable)

    [Serializable] public sealed class BenchStat { public int count; public float avg, p50, p95, p99, max; }
    [Serializable] public sealed class BenchCounter { public int count; public double totalMs, avgMs, maxMs; }
    [Serializable] public sealed class BenchWorstFrame { public float ms; public string phase; public float tSec; }

    [Serializable]
    public sealed class BenchPhaseResult
    {
        public string phase;
        public int visits;
        public int frames;
        public float durationSec;
        public float avgFps;
        public BenchStat frameMs = new BenchStat();
        public BenchStat cpuMainMs = new BenchStat();
        public BenchStat cpuFrameMs = new BenchStat();
        public BenchStat renderThreadMs = new BenchStat();
        public BenchStat gpuMs = new BenchStat();
        public int spikesOver33ms, spikesOver50ms;
        public float worstFrameMs;
        public float gcAllocKBPerFrameAvg, gcAllocKBPerFrameMax;
        public long gcAllocTotalKB;
        public int gcCollectionsGen0, gcCollectionsGen1, gcCollectionsGen2;
        public float allocMBStart, allocMBEnd, allocMBPeak, reservedMBPeak, managedMBPeak;
        public float texMBStart, texMBEnd, texMBPeak, texDesiredMBPeak;
        public int texLoadingPeak, texPendingPeak;
        public BenchCounter colliderGen = new BenchCounter();
        public BenchCounter colliderGenBlocking = new BenchCounter();
        public BenchCounter colliderUpload = new BenchCounter();
        public BenchCounter colliderBake = new BenchCounter();
        public BenchCounter colliderSwap = new BenchCounter();
        public BenchCounter excavationStroke = new BenchCounter();
    }

    [Serializable]
    public sealed class BenchEnvironment
    {
        public string gpu, gpuApi, cpu, os, unityVersion, appVersion, buildGuid, buildTag, gitCommit, scriptingBackend;
        public int cpuCores, ramMB, vramMB;
        public int screenWidth, screenHeight; public float refreshHz; public string fullscreenMode;
        public string qualityLevel; public int vSyncCount, targetFrameRate;
        public string renderPipelineAsset, rendererMode, gpuResidentDrawer;
        public bool streamingMipmapsActive; public float streamingMipmapsBudgetMB;
        public float shadowDistance; public int shadowCascades, antiAliasing;
        public bool incrementalGC, frameTimingGpuAvailable, gcRecorderAvailable;
        public string startScene;
    }

    [Serializable]
    public sealed class BenchReport
    {
        public int schemaVersion = 1;
        public string label;
        public bool isEditor, isDevelopmentBuild;
        public string startedLocal, stoppedBy, endScene;
        public float durationSec;
        public bool autoPhaseDetect;
        public BenchEnvironment environment = new BenchEnvironment();
        public BenchPhaseResult overall = new BenchPhaseResult();
        public List<BenchPhaseResult> phases = new List<BenchPhaseResult>();
        public List<BenchWorstFrame> worstFrames = new List<BenchWorstFrame>();
        public string notes;
    }

    /// <summary>
    /// Foundation Phase 0 benchmark harness. Works in Editor Play mode and Development Player builds (absent from release
    /// builds). Records per-phase frame-time distributions (avg / p95 / p99 / spikes), CPU main / render thread / GPU time
    /// (FrameTimingManager, needs PlayerSettings.enableFrameTimingStats), GC allocation and collections, RAM / texture memory
    /// and collider + excavation counters, then writes JSON and Markdown. Idle cost while not recording: one key poll.
    /// Hotkeys (chosen to avoid F5/F7/F9/F10 which the game already uses): F6 start/stop, F8 next phase (switches to manual
    /// phases), F11 toggle auto phase detection, Shift+F12 show/hide the status indicator.
    /// </summary>
    [DefaultExecutionOrder(10001)]
    public sealed class XenoarchBenchmarkHarness : MonoBehaviour
    {
        public static readonly string[] PhaseNames = { "SpaceFlight", "Approach", "Landing", "Walking", "Rover", "Excavation", "Liftoff" };
        const int Spike33 = 33, Spike50 = 50;
        const int SeriesCapacity = 18000;      // ~5 min at 60 fps per phase before a list has to grow
        const float PhaseSwitchStableSeconds = 0.5f;
        const float ExcavationRecentSeconds = 3f;
        const float RoverPollSeconds = 2f;
        const float MemorySampleSeconds = 0.5f;
        const int WorstCount = 8;

        static XenoarchBenchmarkHarness s_instance;
        public static bool IsRecording => s_instance != null && s_instance._recording;

        // ---------------------------------------------------------------- phase accumulator
        sealed class PhaseAcc
        {
            public string name;
            public int visits, frames, spike33, spike50;
            public double duration;
            public float worst;
            public readonly List<float> frame = new List<float>(SeriesCapacity), cpuMain = new List<float>(SeriesCapacity),
                cpuFrame = new List<float>(SeriesCapacity), render = new List<float>(SeriesCapacity), gpu = new List<float>(SeriesCapacity);
            public double gcBytes; public float gcMaxBytes; public int gcFrames;
            public int gc0, gc1, gc2;
            public double allocStart = -1, allocEnd, allocPeak, reservedPeak, managedPeak, texStart = -1, texEnd, texPeak, texDesiredPeak;
            public ulong texLoadingPeak, texPendingPeak;
            public readonly Counter[] counters = new Counter[6];
            public int enterGc0, enterGc1, enterGc2;
            public float enterTime;
        }

        struct Counter { public int count; public double sum, max; }
        struct Worst { public float ms, t; public string phase; }

        PhaseAcc[] _acc;
        int _cur;
        bool _recording, _autoDetect = true, _showIndicator = true;
        float _startTime, _stopMessageUntil, _nextLabel, _nextMem, _nextRoverPoll, _nextAuto, _lastStrokeTime = -999f;
        int _pendingPhase = -1; float _pendingSince;
        int _skipFrames;
        DateTime _startedLocal;
        string _startScene, _label = "baseline", _stopMessage = "", _indicator = "";
        readonly Worst[] _worst = new Worst[WorstCount];
        readonly object _counterLock = new object();
        bool _rover; RoverVehicle[] _rovers = new RoverVehicle[0];

        ProfilerRecorder _gcBytes, _mainRec;
        readonly FrameTiming[] _timing = new FrameTiming[1];
        bool _gpuSeen;
        GUIStyle _style;

        // ---------------------------------------------------------------- bootstrap
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { s_instance = null; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (s_instance != null) return;
            if (!Application.isEditor && !Debug.isDebugBuild) return;   // release players never carry the harness
            var go = new GameObject("[Xenoarch Benchmark Harness]") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            s_instance = go.AddComponent<XenoarchBenchmarkHarness>();
        }

        void OnDestroy()
        {
            if (s_instance == this) s_instance = null;
        }

        void OnApplicationQuit()
        {
            if (_recording) StopRecording("application quit");
        }

        // ---------------------------------------------------------------- input / loop
        void Update()
        {
            var kb = Keyboard.current;
            if (kb == null) return;
            if (kb.f6Key.wasPressedThisFrame) { if (_recording) StopRecording("F6"); else StartRecording(); }
            if (!_recording) return;
            if (kb.f8Key.wasPressedThisFrame) { _autoDetect = false; EnterPhase((_cur + 1) % PhaseNames.Length, "manual F8"); _nextLabel = 0f; }
            if (kb.f11Key.wasPressedThisFrame) { _autoDetect = !_autoDetect; _pendingPhase = -1; _nextLabel = 0f; }
            if (kb.f12Key.wasPressedThisFrame && (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed)) _showIndicator = !_showIndicator;
        }

        void LateUpdate()
        {
            if (!_recording) return;
            if (_skipFrames > 0) { _skipFrames--; return; }
            float now = Time.unscaledTime;
            if (_autoDetect && now >= _nextAuto) { _nextAuto = now + 0.1f; AutoPhase(now); }

            var p = _acc[_cur];
            float frameMs = Time.unscaledDeltaTime * 1000f;
            p.frames++; p.frame.Add(frameMs);
            if (frameMs > Spike33) p.spike33++;
            if (frameMs > Spike50) p.spike50++;
            if (frameMs > p.worst) p.worst = frameMs;
            TrackWorst(frameMs, p.name, now - _startTime);

            if (_gcBytes.Valid && _gcBytes.Count > 0)
            {
                float b = _gcBytes.LastValue;
                p.gcBytes += b; p.gcFrames++; if (b > p.gcMaxBytes) p.gcMaxBytes = b;
            }

            if (PlanetaryPerfTelemetry.CaptureFrame != Time.frameCount) FrameTimingManager.CaptureFrameTimings();
            bool ft = FrameTimingManager.GetLatestTimings(1, _timing) > 0;
            bool gotMain = false;
            if (ft)
            {
                var t = _timing[0];
                if (t.cpuFrameTime > 0.0) p.cpuFrame.Add((float)t.cpuFrameTime);
                if (t.cpuMainThreadFrameTime > 0.0) { p.cpuMain.Add((float)t.cpuMainThreadFrameTime); gotMain = true; }
                if (t.cpuRenderThreadFrameTime > 0.0) p.render.Add((float)t.cpuRenderThreadFrameTime);
                if (t.gpuFrameTime > 0.0) { p.gpu.Add((float)t.gpuFrameTime); _gpuSeen = true; }
            }
            // Fallback when FrameTimingManager gives no main-thread time: the profiler "Main Thread" recorder (ns -> ms).
            if (!gotMain && _mainRec.Valid && _mainRec.Count > 0) p.cpuMain.Add((float)(_mainRec.LastValue * 1e-6));

            if (now >= _nextMem) { _nextMem = now + MemorySampleSeconds; SampleMemory(p); }
            if (now >= _nextLabel) { _nextLabel = now + 1f; RefreshIndicator(now); }
        }

        void TrackWorst(float ms, string phase, float t)
        {
            int min = 0;
            for (int i = 1; i < WorstCount; i++) if (_worst[i].ms < _worst[min].ms) min = i;
            if (ms > _worst[min].ms) _worst[min] = new Worst { ms = ms, phase = phase, t = t };
        }

        // ---------------------------------------------------------------- phase handling
        void AutoPhase(float now)
        {
            // Rover occupancy poll (cheap, 2 s) - no hook needed in RoverVehicle.
            if (now >= _nextRoverPoll)
            {
                _nextRoverPoll = now + RoverPollSeconds;
                _rovers = FindObjectsByType<RoverVehicle>();
                _rover = false;
                for (int i = 0; i < _rovers.Length; i++) if (_rovers[i] != null && _rovers[i].Occupied) { _rover = true; break; }
            }
            int want = Detect(now);
            if (want == _cur) { _pendingPhase = -1; return; }
            if (want != _pendingPhase) { _pendingPhase = want; _pendingSince = now; return; }
            if (now - _pendingSince >= PhaseSwitchStableSeconds) { _pendingPhase = -1; EnterPhase(want, "auto"); }
        }

        int Detect(float now)
        {
            if (now - _lastStrokeTime < ExcavationRecentSeconds) return 5;           // Excavation
            if (_rover) return 4;                                                    // Rover
            switch (PlanetaryPerfTelemetry.Phase)
            {
                case "approach": return 1;                                           // Approach
                case "descent":
                case "descent<500m":
                case "touchdown":
                case "landed": return 2;                                             // Landing (touchdown + settle)
                case "airlock-exit":
                case "on-foot": return 3;                                            // Walking
                case "takeoff": return 6;                                            // Liftoff
                default: return 0;                                                   // SpaceFlight (no planetary phase active)
            }
        }

        void EnterPhase(int idx, string why)
        {
            if (idx == _cur && _acc[_cur].visits > 0) return;
            float now = Time.unscaledTime;
            LeavePhase(now);
            _cur = idx;
            var p = _acc[idx];
            p.visits++; p.enterTime = now;
            p.enterGc0 = GC.CollectionCount(0); p.enterGc1 = GC.CollectionCount(1); p.enterGc2 = GC.CollectionCount(2);
            SampleMemory(p);
            if (p.allocStart < 0) { p.allocStart = LastAllocMB; p.texStart = LastTexMB; }
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[Benchmark] phase -> {0} ({1}) t={2:0.0}s", p.name, why, now - _startTime);
        }

        void LeavePhase(float now)
        {
            var p = _acc[_cur];
            if (p.visits == 0) return;
            p.duration += now - p.enterTime;
            p.gc0 += GC.CollectionCount(0) - p.enterGc0; p.gc1 += GC.CollectionCount(1) - p.enterGc1; p.gc2 += GC.CollectionCount(2) - p.enterGc2;
            SampleMemory(p);
            p.allocEnd = LastAllocMB; p.texEnd = LastTexMB;
        }

        double LastAllocMB, LastTexMB;

        void SampleMemory(PhaseAcc p)
        {
            double alloc = Profiler.GetTotalAllocatedMemoryLong() / 1048576.0;
            double reserved = Profiler.GetTotalReservedMemoryLong() / 1048576.0;
            double managed = GC.GetTotalMemory(false) / 1048576.0;
            double tex = Texture.currentTextureMemory / 1048576.0;
            double desired = Texture.desiredTextureMemory / 1048576.0;
            LastAllocMB = alloc; LastTexMB = tex;
            if (alloc > p.allocPeak) p.allocPeak = alloc;
            if (reserved > p.reservedPeak) p.reservedPeak = reserved;
            if (managed > p.managedPeak) p.managedPeak = managed;
            if (tex > p.texPeak) p.texPeak = tex;
            if (desired > p.texDesiredPeak) p.texDesiredPeak = desired;
            ulong loading = Texture.streamingTextureLoadingCount, pending = Texture.streamingTexturePendingLoadCount;
            if (loading > p.texLoadingPeak) p.texLoadingPeak = loading;
            if (pending > p.texPendingPeak) p.texPendingPeak = pending;
        }

        void OnCounter(PlanetaryPerfTelemetry.CounterKind kind, double ms)
        {
            if (kind == PlanetaryPerfTelemetry.CounterKind.ExcavationStroke) _lastStrokeTime = Time.unscaledTime;
            lock (_counterLock)
            {
                if (!_recording || _acc == null) return;
                ref var c = ref _acc[_cur].counters[(int)kind];
                c.count++; c.sum += ms; if (ms > c.max) c.max = ms;
            }
        }

        // ---------------------------------------------------------------- start / stop
        void StartRecording()
        {
            _label = ArgValue("-benchLabel") ?? "baseline";
            _acc = new PhaseAcc[PhaseNames.Length];
            for (int i = 0; i < _acc.Length; i++) _acc[i] = new PhaseAcc { name = PhaseNames[i] };
            Array.Clear(_worst, 0, _worst.Length);
            _gcBytes = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            _mainRec = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 15);
            _gpuSeen = false; _autoDetect = true; _pendingPhase = -1; _lastStrokeTime = -999f;
            _startedLocal = DateTime.Now; _startTime = Time.unscaledTime;
            _startScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            _skipFrames = 2; _nextMem = 0f; _nextLabel = 0f; _nextAuto = 0f; _nextRoverPoll = 0f;
            PlanetaryPerfTelemetry.Sink = OnCounter;
            _cur = 0;
            _recording = true;
            _acc[0].visits = 1; _acc[0].enterTime = _startTime;
            _acc[0].enterGc0 = GC.CollectionCount(0); _acc[0].enterGc1 = GC.CollectionCount(1); _acc[0].enterGc2 = GC.CollectionCount(2);
            SampleMemory(_acc[0]); _acc[0].allocStart = LastAllocMB; _acc[0].texStart = LastTexMB;
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[Benchmark] RECORDING started ({0}). F6 stop, F8 next phase, F11 auto-detect, Shift+F12 indicator.", Application.isEditor ? "EDITOR - not a player baseline" : "player");
        }

        void StopRecording(string by)
        {
            if (!_recording) return;
            float now = Time.unscaledTime;
            LeavePhase(now);
            _recording = false;
            PlanetaryPerfTelemetry.Sink = null;
            var report = BuildReport(by, now);
            _gcBytes.Dispose(); _mainRec.Dispose();
            try
            {
                string dir = OutputDir();
                Directory.CreateDirectory(dir);
                string stem = _label + "_" + _startedLocal.ToString("yyyyMMdd_HHmmss") + (Application.isEditor ? "_editor" : "_player");
                string json = Path.Combine(dir, stem + ".json"), md = Path.Combine(dir, stem + ".md");
                File.WriteAllText(json, JsonUtility.ToJson(report, true), new UTF8Encoding(false));
                File.WriteAllText(md, BuildMarkdown(report), new UTF8Encoding(false));
                _stopMessage = "Benchmark saved: " + md;
                Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[Benchmark] RECORDING stopped ({0}). {1} frames, {2:0.0}s, avg {3:0.00}ms p95 {4:0.00} p99 {5:0.00}. Wrote:\n{6}\n{7}",
                    by, report.overall.frames, report.durationSec, report.overall.frameMs.avg, report.overall.frameMs.p95, report.overall.frameMs.p99, json, md);
            }
            catch (Exception e)
            {
                _stopMessage = "Benchmark save FAILED: " + e.Message;
                Debug.LogError("[Benchmark] write failed: " + e);
            }
            _stopMessageUntil = Time.unscaledTime + 12f;
            _acc = null;
        }

        static string OutputDir()
        {
            if (Application.isEditor) return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "Benchmarks"));
            return Path.Combine(Application.persistentDataPath, "Benchmarks");
        }

        static string ArgValue(string key)
        {
            var a = Environment.GetCommandLineArgs();
            for (int i = 0; i < a.Length - 1; i++) if (string.Equals(a[i], key, StringComparison.OrdinalIgnoreCase)) return Sanitize(a[i + 1]);
            return null;
        }

        static string Sanitize(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s) sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return sb.Length == 0 ? null : sb.ToString();
        }

        // ---------------------------------------------------------------- report building
        BenchReport BuildReport(string by, float now)
        {
            var r = new BenchReport
            {
                label = _label,
                isEditor = Application.isEditor,
                isDevelopmentBuild = Debug.isDebugBuild,
                startedLocal = _startedLocal.ToString("yyyy-MM-dd HH:mm:ss"),
                stoppedBy = by,
                endScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                durationSec = now - _startTime,
                autoPhaseDetect = _autoDetect,
                environment = BuildEnvironment(),
                notes = Application.isEditor ? "EDITOR RUN: not comparable to Development Player numbers." : ""
            };
            var all = new PhaseAcc { name = "Overall" };
            foreach (var p in _acc)
            {
                if (p.visits == 0 && p.frames == 0) continue;
                r.phases.Add(Summarise(p));
                all.visits += p.visits; all.frames += p.frames; all.duration += p.duration;
                all.spike33 += p.spike33; all.spike50 += p.spike50; if (p.worst > all.worst) all.worst = p.worst;
                all.frame.AddRange(p.frame); all.cpuMain.AddRange(p.cpuMain); all.cpuFrame.AddRange(p.cpuFrame); all.render.AddRange(p.render); all.gpu.AddRange(p.gpu);
                all.gcBytes += p.gcBytes; all.gcFrames += p.gcFrames; if (p.gcMaxBytes > all.gcMaxBytes) all.gcMaxBytes = p.gcMaxBytes;
                all.gc0 += p.gc0; all.gc1 += p.gc1; all.gc2 += p.gc2;
                if (all.allocStart < 0 && p.allocStart >= 0) { all.allocStart = p.allocStart; all.texStart = p.texStart; }
                all.allocEnd = p.allocEnd; all.texEnd = p.texEnd;
                all.allocPeak = Math.Max(all.allocPeak, p.allocPeak); all.reservedPeak = Math.Max(all.reservedPeak, p.reservedPeak);
                all.managedPeak = Math.Max(all.managedPeak, p.managedPeak); all.texPeak = Math.Max(all.texPeak, p.texPeak);
                all.texDesiredPeak = Math.Max(all.texDesiredPeak, p.texDesiredPeak);
                all.texLoadingPeak = Math.Max(all.texLoadingPeak, p.texLoadingPeak); all.texPendingPeak = Math.Max(all.texPendingPeak, p.texPendingPeak);
                for (int i = 0; i < p.counters.Length; i++)
                {
                    all.counters[i].count += p.counters[i].count; all.counters[i].sum += p.counters[i].sum;
                    if (p.counters[i].max > all.counters[i].max) all.counters[i].max = p.counters[i].max;
                }
            }
            r.overall = Summarise(all);
            var worst = new List<Worst>(_worst);
            worst.Sort((a, b) => b.ms.CompareTo(a.ms));
            foreach (var w in worst) if (w.ms > 0f) r.worstFrames.Add(new BenchWorstFrame { ms = w.ms, phase = w.phase, tSec = w.t });
            return r;
        }

        BenchPhaseResult Summarise(PhaseAcc p)
        {
            var o = new BenchPhaseResult
            {
                phase = p.name, visits = p.visits, frames = p.frames, durationSec = (float)p.duration,
                avgFps = p.duration > 0.0 ? (float)(p.frames / p.duration) : 0f,
                frameMs = Stat(p.frame), cpuMainMs = Stat(p.cpuMain), cpuFrameMs = Stat(p.cpuFrame), renderThreadMs = Stat(p.render), gpuMs = Stat(p.gpu),
                spikesOver33ms = p.spike33, spikesOver50ms = p.spike50, worstFrameMs = p.worst,
                gcAllocKBPerFrameAvg = p.gcFrames > 0 ? (float)(p.gcBytes / p.gcFrames / 1024.0) : -1f,
                gcAllocKBPerFrameMax = p.gcFrames > 0 ? p.gcMaxBytes / 1024f : -1f,
                gcAllocTotalKB = (long)(p.gcBytes / 1024.0),
                gcCollectionsGen0 = p.gc0, gcCollectionsGen1 = p.gc1, gcCollectionsGen2 = p.gc2,
                allocMBStart = (float)Math.Max(0, p.allocStart), allocMBEnd = (float)p.allocEnd, allocMBPeak = (float)p.allocPeak,
                reservedMBPeak = (float)p.reservedPeak, managedMBPeak = (float)p.managedPeak,
                texMBStart = (float)Math.Max(0, p.texStart), texMBEnd = (float)p.texEnd, texMBPeak = (float)p.texPeak, texDesiredMBPeak = (float)p.texDesiredPeak,
                texLoadingPeak = (int)p.texLoadingPeak, texPendingPeak = (int)p.texPendingPeak,
                colliderGen = Cnt(p.counters[0]), colliderGenBlocking = Cnt(p.counters[1]), colliderUpload = Cnt(p.counters[2]),
                colliderBake = Cnt(p.counters[3]), colliderSwap = Cnt(p.counters[4]), excavationStroke = Cnt(p.counters[5])
            };
            return o;
        }

        static BenchCounter Cnt(Counter c) => new BenchCounter { count = c.count, totalMs = c.sum, avgMs = c.count > 0 ? c.sum / c.count : 0, maxMs = c.max };

        static BenchStat Stat(List<float> v)
        {
            var s = new BenchStat { count = v.Count };
            if (v.Count == 0) return s;
            var a = v.ToArray();
            Array.Sort(a);
            double sum = 0; for (int i = 0; i < a.Length; i++) sum += a[i];
            s.avg = (float)(sum / a.Length); s.max = a[a.Length - 1];
            s.p50 = Pct(a, 0.50); s.p95 = Pct(a, 0.95); s.p99 = Pct(a, 0.99);
            return s;
        }

        static float Pct(float[] sorted, double p)
        {
            int idx = (int)Math.Ceiling(p * sorted.Length) - 1;
            return sorted[Mathf.Clamp(idx, 0, sorted.Length - 1)];
        }

        BenchEnvironment BuildEnvironment()
        {
            var e = new BenchEnvironment
            {
                gpu = SystemInfo.graphicsDeviceName, gpuApi = SystemInfo.graphicsDeviceType.ToString(), vramMB = SystemInfo.graphicsMemorySize,
                cpu = SystemInfo.processorType, cpuCores = SystemInfo.processorCount, ramMB = SystemInfo.systemMemorySize, os = SystemInfo.operatingSystem,
                unityVersion = Application.unityVersion, appVersion = Application.version, buildGuid = Application.buildGUID,
                buildTag = ArgValue("-benchTag") ?? "",
                gitCommit = Application.isEditor ? ReadGitHead() : "",
                screenWidth = Screen.width, screenHeight = Screen.height, refreshHz = (float)Screen.currentResolution.refreshRateRatio.value,
                fullscreenMode = Screen.fullScreenMode.ToString(),
                qualityLevel = QualitySettings.names.Length > 0 ? QualitySettings.names[QualitySettings.GetQualityLevel()] : "?",
                vSyncCount = QualitySettings.vSyncCount, targetFrameRate = Application.targetFrameRate,
                streamingMipmapsActive = QualitySettings.streamingMipmapsActive, streamingMipmapsBudgetMB = QualitySettings.streamingMipmapsMemoryBudget,
                shadowDistance = QualitySettings.shadowDistance, shadowCascades = QualitySettings.shadowCascades, antiAliasing = QualitySettings.antiAliasing,
                incrementalGC = GarbageCollector.isIncremental, frameTimingGpuAvailable = _gpuSeen, gcRecorderAvailable = _gcBytes.Valid,
                startScene = _startScene,
#if ENABLE_IL2CPP
                scriptingBackend = "IL2CPP",
#else
                scriptingBackend = "Mono",
#endif
                renderPipelineAsset = "none", rendererMode = "n/a", gpuResidentDrawer = "n/a"
            };
            try
            {
                var rp = GraphicsSettings.currentRenderPipeline;
                if (rp != null)
                {
                    e.renderPipelineAsset = rp.name;
                    var gt = rp.GetType();
                    var grd = gt.GetProperty("gpuResidentDrawerMode");
                    if (grd != null) e.gpuResidentDrawer = grd.GetValue(rp)?.ToString() ?? "n/a";
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                    var list = gt.GetField("m_RendererDataList", flags)?.GetValue(rp) as Array;
                    var defIdx = gt.GetField("m_DefaultRendererIndex", flags)?.GetValue(rp);
                    if (list != null && list.Length > 0)
                    {
                        int di = defIdx is int i0 ? Mathf.Clamp(i0, 0, list.Length - 1) : 0;
                        var rd = list.GetValue(di);
                        var rm = rd?.GetType().GetProperty("renderingMode", flags);
                        if (rm != null) e.rendererMode = rm.GetValue(rd)?.ToString() ?? "n/a";
                    }
                }
            }
            catch (Exception) { /* reflection is best effort; fields stay "n/a" */ }
            return e;
        }

        static string ReadGitHead()
        {
            try
            {
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                string head = File.ReadAllText(Path.Combine(root, ".git", "HEAD")).Trim();
                if (!head.StartsWith("ref: ")) return head.Substring(0, Math.Min(8, head.Length));
                string refName = head.Substring(5).Trim();
                string refFile = Path.Combine(root, ".git", refName.Replace('/', Path.DirectorySeparatorChar));
                string hash = null;
                if (File.Exists(refFile)) hash = File.ReadAllText(refFile).Trim();
                else
                {
                    string packed = Path.Combine(root, ".git", "packed-refs");
                    if (File.Exists(packed)) foreach (var line in File.ReadAllLines(packed)) if (line.EndsWith(" " + refName)) { hash = line.Substring(0, 40); break; }
                }
                return hash == null ? refName : refName + " @ " + hash.Substring(0, Math.Min(8, hash.Length));
            }
            catch (Exception) { return ""; }
        }

        // ---------------------------------------------------------------- markdown
        static string BuildMarkdown(BenchReport r)
        {
            var e = r.environment;
            var sb = new StringBuilder(4096);
            sb.Append("# Xenoarch benchmark: ").Append(r.label).Append('\n').Append('\n');
            if (r.isEditor) sb.Append("> **EDITOR RUN - not comparable to Development Player numbers.**\n\n");
            else sb.Append("> Player run (development build: ").Append(r.isDevelopmentBuild).Append(")\n\n");
            sb.Append("- Started: ").Append(r.startedLocal).Append(" local, duration ").Append(r.durationSec.ToString("0.0")).Append(" s, stopped by ").Append(r.stoppedBy).Append(", auto phase detect at stop: ").Append(r.autoPhaseDetect).Append('\n');
            sb.Append("- Scene: ").Append(e.startScene).Append(" -> ").Append(r.endScene).Append('\n');
            sb.Append("- isEditor: ").Append(r.isEditor).Append(" | isDevelopmentBuild: ").Append(r.isDevelopmentBuild).Append(" | Unity ").Append(e.unityVersion).Append(" | app ").Append(e.appVersion).Append(" | ").Append(e.scriptingBackend).Append('\n');
            sb.Append("- Git: ").Append(string.IsNullOrEmpty(e.gitCommit) ? "(player: n/a)" : e.gitCommit).Append(" | build tag: ").Append(string.IsNullOrEmpty(e.buildTag) ? "-" : e.buildTag).Append(" | build GUID: ").Append(e.buildGuid).Append('\n');
            sb.Append("- GPU: ").Append(e.gpu).Append(" (").Append(e.gpuApi).Append(", ").Append(e.vramMB).Append(" MB) | CPU: ").Append(e.cpu).Append(" x").Append(e.cpuCores).Append(" | RAM ").Append(e.ramMB).Append(" MB | ").Append(e.os).Append('\n');
            sb.Append("- Display: ").Append(e.screenWidth).Append('x').Append(e.screenHeight).Append(" @ ").Append(e.refreshHz.ToString("0.#")).Append(" Hz, ").Append(e.fullscreenMode).Append(" | vSync ").Append(e.vSyncCount).Append(" | targetFrameRate ").Append(e.targetFrameRate).Append('\n');
            sb.Append("- Quality: ").Append(e.qualityLevel).Append(" | URP asset: ").Append(e.renderPipelineAsset).Append(" | renderer mode: ").Append(e.rendererMode).Append(" | GPU Resident Drawer: ").Append(e.gpuResidentDrawer).Append('\n');
            sb.Append("- Shadows: ").Append(e.shadowDistance.ToString("0")).Append(" m, ").Append(e.shadowCascades).Append(" cascades | MSAA ").Append(e.antiAliasing).Append(" | streaming mips: ").Append(e.streamingMipmapsActive).Append(" budget ").Append(e.streamingMipmapsBudgetMB.ToString("0")).Append(" MB | incremental GC: ").Append(e.incrementalGC).Append('\n');
            sb.Append("- GPU frame time reported: ").Append(e.frameTimingGpuAvailable).Append(" | GC recorder available: ").Append(e.gcRecorderAvailable).Append("\n\n");

            sb.Append("## Frame times (ms)\n\n| Phase | Visits | Frames | Dur s | Avg | P95 | P99 | Max | >33 ms | >50 ms | Avg FPS |\n|---|---|---|---|---|---|---|---|---|---|---|\n");
            Row(sb, r.overall, true);
            foreach (var p in r.phases) Row(sb, p, true);
            sb.Append("\n## CPU / render thread / GPU (ms, FrameTimingManager)\n\n| Phase | CPU main avg/p95/p99 | CPU frame avg/p95 | Render thread avg/p95 | GPU avg/p95/p99 |\n|---|---|---|---|---|\n");
            Row(sb, r.overall, false);
            foreach (var p in r.phases) Row(sb, p, false);
            sb.Append("\n## Memory and GC\n\n| Phase | GC KB/frame avg/max | GC total KB | Collections g0/g1/g2 | Alloc MB start/end/peak | Reserved peak | Managed peak | Tex MB start/end/peak | Tex desired peak | Tex loading/pending peak |\n|---|---|---|---|---|---|---|---|---|---|\n");
            MemRow(sb, r.overall);
            foreach (var p in r.phases) MemRow(sb, p);
            sb.Append("\n## Collider and excavation counters (count, avg ms / max ms)\n\n| Phase | Collider gen | Gen blocking | Upload | Bake | Swap | Excavation stroke |\n|---|---|---|---|---|---|---|\n");
            CntRow(sb, r.overall);
            foreach (var p in r.phases) CntRow(sb, p);
            if (r.worstFrames.Count > 0)
            {
                sb.Append("\n## Worst frames\n\n| ms | Phase | t (s since start) |\n|---|---|---|\n");
                foreach (var w in r.worstFrames) sb.Append("| ").Append(w.ms.ToString("0.0")).Append(" | ").Append(w.phase).Append(" | ").Append(w.tSec.ToString("0.0")).Append(" |\n");
            }
            sb.Append("\nNotes: GC KB/frame is the profiler's per-frame counter (offset by one frame). Counters N/A show as '-'. Same-phase visits are merged into one bucket.\n");
            return sb.ToString();
        }

        static string F(float v) => v.ToString("0.00");
        static string St(BenchStat s, bool p99) => s.count == 0 ? "-" : F(s.avg) + "/" + F(s.p95) + (p99 ? "/" + F(s.p99) : "");

        static void Row(StringBuilder sb, BenchPhaseResult p, bool frame)
        {
            sb.Append("| ").Append(p.phase).Append(" | ");
            if (frame)
            {
                sb.Append(p.visits).Append(" | ").Append(p.frames).Append(" | ").Append(p.durationSec.ToString("0.0")).Append(" | ")
                  .Append(F(p.frameMs.avg)).Append(" | ").Append(F(p.frameMs.p95)).Append(" | ").Append(F(p.frameMs.p99)).Append(" | ").Append(F(p.frameMs.max)).Append(" | ")
                  .Append(p.spikesOver33ms).Append(" | ").Append(p.spikesOver50ms).Append(" | ").Append(p.avgFps.ToString("0.0")).Append(" |\n");
            }
            else
            {
                sb.Append(St(p.cpuMainMs, true)).Append(" | ").Append(St(p.cpuFrameMs, false)).Append(" | ").Append(St(p.renderThreadMs, false)).Append(" | ").Append(St(p.gpuMs, true)).Append(" |\n");
            }
        }

        static void MemRow(StringBuilder sb, BenchPhaseResult p)
        {
            sb.Append("| ").Append(p.phase).Append(" | ")
              .Append(p.gcAllocKBPerFrameAvg < 0 ? "-" : p.gcAllocKBPerFrameAvg.ToString("0.00") + "/" + p.gcAllocKBPerFrameMax.ToString("0.0")).Append(" | ").Append(p.gcAllocTotalKB).Append(" | ")
              .Append(p.gcCollectionsGen0).Append('/').Append(p.gcCollectionsGen1).Append('/').Append(p.gcCollectionsGen2).Append(" | ")
              .Append(p.allocMBStart.ToString("0")).Append('/').Append(p.allocMBEnd.ToString("0")).Append('/').Append(p.allocMBPeak.ToString("0")).Append(" | ")
              .Append(p.reservedMBPeak.ToString("0")).Append(" | ").Append(p.managedMBPeak.ToString("0")).Append(" | ")
              .Append(p.texMBStart.ToString("0")).Append('/').Append(p.texMBEnd.ToString("0")).Append('/').Append(p.texMBPeak.ToString("0")).Append(" | ")
              .Append(p.texDesiredMBPeak.ToString("0")).Append(" | ").Append(p.texLoadingPeak).Append('/').Append(p.texPendingPeak).Append(" |\n");
        }

        static string C(BenchCounter c) => c.count == 0 ? "-" : "x" + c.count + " " + c.avgMs.ToString("0.00") + "/" + c.maxMs.ToString("0.00");

        static void CntRow(StringBuilder sb, BenchPhaseResult p)
        {
            sb.Append("| ").Append(p.phase).Append(" | ").Append(C(p.colliderGen)).Append(" | ").Append(C(p.colliderGenBlocking)).Append(" | ").Append(C(p.colliderUpload)).Append(" | ")
              .Append(C(p.colliderBake)).Append(" | ").Append(C(p.colliderSwap)).Append(" | ").Append(C(p.excavationStroke)).Append(" |\n");
        }

        // ---------------------------------------------------------------- indicator (IMGUI, repaint only, shown only while recording / briefly after stop)
        void RefreshIndicator(float now)
        {
            var sb = new StringBuilder(96);
            double t = now - _startTime;
            sb.Append("REC ").Append(PhaseNames[_cur]).Append(_autoDetect ? " [auto] " : " [manual] ")
              .Append(((int)t / 60).ToString("00")).Append(':').Append(((int)t % 60).ToString("00"))
              .Append("  F6 stop | F8 next | F11 auto | Shift+F12 hide");
            if (Application.isEditor) sb.Append("  (EDITOR)");
            _indicator = sb.ToString();
        }

        void OnGUI()
        {
            bool rec = _recording && _showIndicator;
            bool msg = !_recording && Time.unscaledTime < _stopMessageUntil;
            if (!rec && !msg) return;
            if (Event.current.type != EventType.Repaint) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, wordWrap = false, clipping = TextClipping.Overflow };
                _style.normal.textColor = Color.white;
            }
            string text = rec ? _indicator : _stopMessage;
            if (string.IsNullOrEmpty(text)) return;
            var area = new Rect(6, 6, Mathf.Min(Screen.width - 12, 620), 20);
            var old = GUI.color;
            GUI.color = rec ? new Color(0.55f, 0f, 0f, 0.75f) : new Color(0f, 0f, 0f, 0.75f);
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = old;
            GUI.Label(new Rect(area.x + 6, area.y + 1, area.width - 8, area.height), text, _style);
        }
    }
}