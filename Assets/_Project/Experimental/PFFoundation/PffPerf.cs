// PFFoundation perf logger: frame times every frame (no per-frame allocation), one CSV row per second with CPU/GPU timings
// (FrameTimingManager), render counters, memory and terrain counts (ProfilerRecorder; render counters need a development build
// or the Editor), per-route-phase statistics, hitch list and memory at each approach. Files go to -pff-out (default
// A:\Xenoarch\_AgentBackups\zeno3_pf_phase2_20261214\runs). Tag = -pff-run.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SpaceGraphicsToolkit.Landscape;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PffPerf : MonoBehaviour
    {
        public float coldStartSeconds = 20f;
        public static string HudLine = "";
        static PffPerf _i;
        sealed class Stat { public readonly List<float> Ms = new List<float>(16384); public double Sec; public int H33, H50, H100, H1000; public int PMax = -1; public double PSum; public int PN; public long Alloc; public double Gpu, Cpu, Rt; public int TN; }
        readonly Dictionary<string, Stat> _ph = new Dictionary<string, Stat>();
        readonly List<string> _order = new List<string>();
        readonly Stat _cold = new Stat(), _warm = new Stat(), _all = new Stat();
        readonly List<float> _win = new List<float>(1024);
        readonly StringBuilder _hitches = new StringBuilder(), _approach = new StringBuilder();
        readonly FrameTiming[] _ft = new FrameTiming[1];
        double _wGpu, _wCpu, _wRt; int _wN;
        ProfilerRecorder _main, _dc, _batch, _setpass, _tris, _shadow, _alloc, _sys, _gcRes, _gfx, _tex, _late;
        string _csv, _sum, _meta; double _t0, _ws; int _gc0; long _winAlloc; bool _done;
        SgtLandscape _land; Transform _colRoot; int _firstReadyFrame = -1; double _firstReadyT = -1; int _frames;
        string _phase = "start";

        void Awake() { _i = this; Application.runInBackground = true; }

        void OnEnable()
        {
            _main = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 15);
            _dc = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            _batch = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
            _setpass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            _tris = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            _shadow = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Shadow Casters Count");
            _alloc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            _sys = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "System Used Memory");
            _gcRes = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Reserved Memory");
            _gfx = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "Gfx Used Memory");
            _tex = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "Texture Memory");
            _late = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "LateBehaviourUpdate");
        }
        void OnDisable() { WriteSummary(); _main.Dispose(); _dc.Dispose(); _batch.Dispose(); _setpass.Dispose(); _tris.Dispose(); _shadow.Dispose(); _alloc.Dispose(); _sys.Dispose(); _gcRes.Dispose(); _gfx.Dispose(); _tex.Dispose(); _late.Dispose(); }
        void OnApplicationQuit() { WriteSummary(); }

        void Start()
        {
            string tag = PffArgs.Get("run", "manual");
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string dir = PffArgs.Get("out", @"A:\Xenoarch\_AgentBackups\zeno3_pf_phase2_20261214\runs");
            try { Directory.CreateDirectory(dir); } catch { dir = Application.persistentDataPath; }
            _csv = Path.Combine(dir, "pff_" + tag + "_" + stamp + ".csv"); _sum = Path.Combine(dir, "pff_" + tag + "_" + stamp + "_summary.txt");
            _t0 = Time.unscaledTimeAsDouble; _ws = _t0; _gc0 = GC.CollectionCount(0);
            _land = FindAnyObjectByType<SgtLandscape>();
            var sb = new StringBuilder();
            sb.AppendLine("PFFoundation perf run  tag=" + tag + "  started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " (local, America/New_York)");
            sb.AppendLine("scene=" + gameObject.scene.name + "  editor=" + Application.isEditor + "  dev=" + Debug.isDebugBuild + "  unity=" + Application.unityVersion);
            sb.AppendLine("gpu=" + SystemInfo.graphicsDeviceName + " " + SystemInfo.graphicsDeviceType + " " + SystemInfo.graphicsMemorySize + "MB  cpu=" + SystemInfo.processorType + "  ram=" + SystemInfo.systemMemorySize + "MB");
            sb.AppendLine("res=" + Screen.width + "x" + Screen.height + " " + Screen.fullScreenMode + "  quality=" + QualitySettings.names[QualitySettings.GetQualityLevel()] + "  vsync=" + QualitySettings.vSyncCount + "  targetFps=" + Application.targetFrameRate);
            sb.AppendLine("args: " + PffArgs.All());
            sb.AppendLine("recorders valid: main=" + _main.Valid + " drawcalls=" + _dc.Valid + " batches=" + _batch.Valid + " tris=" + _tris.Valid + " shadowCasters=" + _shadow.Valid + " alloc=" + _alloc.Valid + " sys=" + _sys.Valid + " gfx=" + _gfx.Valid + " tex=" + _tex.Valid + " late=" + _late.Valid + "  frameTimingStats=" + FrameTimingManager.IsFeatureEnabled());
            _meta = sb.ToString();
            File.WriteAllText(_sum, _meta + "(in progress)\n");
            File.WriteAllText(_csv, "t_s,phase,frames,fps_avg,ms_avg,ms_p95,ms_p99,ms_max,fps_1pct_low,cpu_main_ms,cpu_render_ms,gpu_ms,main_thread_rec_ms,late_update_ms,draw_calls,batches,setpass,triangles,shadow_casters,terrain_pieces,terrain_colliders,gc_alloc_kb_window,gc0_total,sys_mem_mb,gc_reserved_mb,gfx_mb,texture_mb,lights_active,alt_m,agl_m,speed_mps\n");
        }

        public static void MarkPhase(string p) { if (_i != null) _i._phase = p; }
        public static void MarkApproach(string label)
        {
            if (_i == null) return;
            _i._approach.AppendLine(label + " t=" + (Time.unscaledTimeAsDouble - _i._t0).ToString("0.0") + "s sys_mem_mb=" + (_i._sys.LastValue / 1048576.0).ToString("0") + " gc_reserved_mb=" + (_i._gcRes.LastValue / 1048576.0).ToString("0") + " gfx_mb=" + (_i._gfx.LastValue / 1048576.0).ToString("0") + " pieces=" + _i.Pieces());
        }
        public static void FinishAndQuit()
        {
            if (_i != null) _i.WriteSummary();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false; // C28: in the editor only leave Play mode - never exit the editor
#else
            Application.Quit();
#endif
        }

        int Pieces() { if (_land == null) _land = FindAnyObjectByType<SgtLandscape>(); return _land != null && _land.IsActivated && _land.visuals != null ? _land.visuals.Count : -1; }
        int Colliders()
        {
            if (_colRoot == null) { var c = FindAnyObjectByType<SgtLandscapeCollider>(); if (c != null) _colRoot = c.transform.Find("Colliders"); }
            return _colRoot != null ? _colRoot.childCount : -1;
        }

        Stat P(string n) { Stat s; if (!_ph.TryGetValue(n, out s)) { s = new Stat(); _ph[n] = s; _order.Add(n); } return s; }
        static void Add(Stat s, float ms, long alloc)
        {
            s.Ms.Add(ms); s.Sec += ms / 1000.0; s.Alloc += alloc;
            if (ms > 33.4f) s.H33++; if (ms > 50f) s.H50++; if (ms > 100f) s.H100++; if (ms > 1000f) s.H1000++;
        }

        void Update()
        {
            var kb = Keyboard.current; if (kb != null && kb.f10Key.wasPressedThisFrame) WriteSummary(true);
            float ms = Time.unscaledDeltaTime * 1000f; double now = Time.unscaledTimeAsDouble; _frames++;
            long alloc = _alloc.Valid ? _alloc.LastValue : 0; _winAlloc += alloc;
            bool cold = now - _t0 < coldStartSeconds;
            Add(cold ? _cold : _warm, ms, alloc); Add(_all, ms, alloc); var ps = P(_phase); Add(ps, ms, alloc);
            if (ms > 100f) _hitches.AppendLine((now - _t0).ToString("0.00") + "s phase=" + _phase + " frame_ms=" + ms.ToString("0.0") + " pieces=" + Pieces());
            _win.Add(ms);
            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, _ft) > 0) { _wGpu += _ft[0].gpuFrameTime; _wCpu += _ft[0].cpuMainThreadFrameTime; _wRt += _ft[0].cpuRenderThreadFrameTime; _wN++; ps.Gpu += _ft[0].gpuFrameTime; ps.Cpu += _ft[0].cpuMainThreadFrameTime; ps.Rt += _ft[0].cpuRenderThreadFrameTime; ps.TN++; }
            if (_firstReadyFrame < 0 && Pieces() > 0) { _firstReadyFrame = _frames; _firstReadyT = now - _t0; }
            if (now - _ws >= 1.0) { Row(now - _t0); _win.Clear(); _ws = now; _wGpu = _wCpu = _wRt = 0; _wN = 0; _winAlloc = 0; }
        }

        static float Pct(List<float> s, double p) { if (s.Count == 0) return 0; return s[Mathf.Clamp((int)Math.Ceiling(p * s.Count) - 1, 0, s.Count - 1)]; }
        static float Low(List<float> s, double f) { int n = s.Count; if (n == 0) return 0; int k = Math.Max(1, (int)Math.Ceiling(n * f)); double sum = 0; for (int i = n - k; i < n; i++) sum += s[i]; return (float)(1000.0 / (sum / k)); }

        void Row(double t)
        {
            if (_win.Count == 0) return;
            var s = new List<float>(_win); s.Sort(); double sum = 0; foreach (var v in s) sum += v; double avg = sum / s.Count;
            int pieces = Pieces(); var ps = P(_phase); if (pieces >= 0) { ps.PN++; ps.PSum += pieces; if (pieces > ps.PMax) ps.PMax = pieces; }
            int lights = 0; foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.isActiveAndEnabled) lights++;
            var ci = CultureInfo.InvariantCulture; var sb = new StringBuilder(256);
            Func<double, string> f1 = x => x.ToString("0.0", ci); Func<double, string> f2 = x => x.ToString("0.00", ci);
            double n = Math.Max(1, _wN);
            sb.Append(f2(t)).Append(',').Append(_phase).Append(',').Append(s.Count).Append(',').Append(f1(1000 / avg)).Append(',').Append(f2(avg)).Append(',')
              .Append(f2(Pct(s, .95))).Append(',').Append(f2(Pct(s, .99))).Append(',').Append(f2(s[s.Count - 1])).Append(',').Append(f1(Low(s, .01))).Append(',')
              .Append(f2(_wCpu / n)).Append(',').Append(f2(_wRt / n)).Append(',').Append(f2(_wGpu / n)).Append(',')
              .Append(f2(_main.LastValue / 1e6)).Append(',').Append(f2(_late.LastValue / 1e6)).Append(',')
              .Append(_dc.LastValue).Append(',').Append(_batch.LastValue).Append(',').Append(_setpass.LastValue).Append(',').Append(_tris.LastValue).Append(',').Append(_shadow.LastValue).Append(',')
              .Append(pieces).Append(',').Append(Colliders()).Append(',').Append(f1(_winAlloc / 1024.0)).Append(',').Append(GC.CollectionCount(0) - _gc0).Append(',')
              .Append(f1(_sys.LastValue / 1048576.0)).Append(',').Append(f1(_gcRes.LastValue / 1048576.0)).Append(',').Append(f1(_gfx.LastValue / 1048576.0)).Append(',').Append(f1(_tex.LastValue / 1048576.0)).Append(',')
              .Append(lights).Append(',').Append(f1(PffFlight.Alt)).Append(',').Append(f1(PffFlight.Agl)).Append(',').Append(f1(PffNav.Driving ? PffRoute.RouteSpeed : PffFlight.Speed)).Append('\n');
            try { File.AppendAllText(_csv, sb.ToString()); } catch { }
            HudLine = (1000 / avg).ToString("0") + " fps (" + avg.ToString("0.0") + " ms, gpu " + (_wGpu / n).ToString("0.0") + ") pieces " + pieces;
        }

        static void Describe(StringBuilder sb, string name, Stat p)
        {
            var ci = CultureInfo.InvariantCulture;
            if (p.Ms.Count == 0) { sb.AppendLine(name + ": no frames"); return; }
            var s = new List<float>(p.Ms); s.Sort(); double sum = 0; foreach (var v in s) sum += v; double avg = sum / s.Count;
            sb.Append(name.PadRight(12)).Append(" frames=").Append(s.Count).Append(" sec=").Append(p.Sec.ToString("0.0", ci))
              .Append(" avg_fps=").Append((1000 / avg).ToString("0.0", ci)).Append(" 1%low=").Append(Low(s, .01).ToString("0.0", ci)).Append(" 0.1%low=").Append(Low(s, .001).ToString("0.0", ci))
              .Append(" p50=").Append(Pct(s, .5).ToString("0.00", ci)).Append(" p95=").Append(Pct(s, .95).ToString("0.00", ci)).Append(" p99=").Append(Pct(s, .99).ToString("0.00", ci)).Append(" p99.9=").Append(Pct(s, .999).ToString("0.00", ci))
              .Append(" max=").Append(s[s.Count - 1].ToString("0.0", ci)).Append(" >33ms=").Append(p.H33).Append(" >50=").Append(p.H50).Append(" >100=").Append(p.H100).Append(" >1000=").Append(p.H1000)
              .Append(" gc_alloc_kb_per_frame=").Append((p.Alloc / 1024.0 / s.Count).ToString("0.00", ci));
            if (p.TN > 0) sb.Append(" cpu_main=").Append((p.Cpu / p.TN).ToString("0.00", ci)).Append(" cpu_render=").Append((p.Rt / p.TN).ToString("0.00", ci)).Append(" gpu=").Append((p.Gpu / p.TN).ToString("0.00", ci));
            if (p.PN > 0) sb.Append(" pieces_avg=").Append((p.PSum / p.PN).ToString("0", ci)).Append(" pieces_max=").Append(p.PMax);
            sb.AppendLine();
        }

        public void WriteSummary(bool snapshot = false)
        {
            if (_sum == null || (_done && !snapshot)) return;
            var sb = new StringBuilder(_meta);
            sb.AppendLine("written " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + (snapshot ? " (snapshot)" : " (final)") + "  first_terrain_piece_at=" + _firstReadyT.ToString("0.00") + "s frame " + _firstReadyFrame);
            sb.AppendLine("bootstrap: " + PffBootstrap.Applied + " | gate_suppressed=" + DMI.Xenoarch.Core.XenoarchBootGate.SuppressedCount + " (" + DMI.Xenoarch.Core.XenoarchBootGate.SuppressedNames + ") safety_net_disabled=" + PffBootstrap.SafetyNetDisabled + " " + PffBootstrap.SafetyNetNames + " guard_touched=" + PffBootstrap.GuardTouched);
            sb.AppendLine("collision probe (surface phase): samples=" + PffRoute.ProbeSamples + " misses=" + PffRoute.ProbeMisses + " err_avg_m=" + (PffRoute.ProbeSamples - PffRoute.ProbeMisses > 0 ? (PffRoute.ProbeErrSum / (PffRoute.ProbeSamples - PffRoute.ProbeMisses)).ToString("0.000") : "n/a") + " err_max_m=" + PffRoute.ProbeErrMax.ToString("0.000"));
            Describe(sb, "ALL", _all); Describe(sb, "COLD(<" + coldStartSeconds + "s)", _cold); Describe(sb, "WARM", _warm);
            foreach (var n in _order) Describe(sb, n, _ph[n]);
            sb.AppendLine("== memory at approaches =="); sb.Append(_approach);
            sb.AppendLine("== hitches > 100 ms =="); sb.Append(_hitches);
            sb.AppendLine("csv: " + _csv);
            try { File.WriteAllText(_sum, sb.ToString()); } catch { }
            if (!snapshot) _done = true;
        }
    }
}

