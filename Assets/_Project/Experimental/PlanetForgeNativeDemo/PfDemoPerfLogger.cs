// Planet Forge native demo copy - lightweight perf logger (Priority Zero, 2026-12-14).
// Records unscaled frame time every frame (one float into a list: no per-frame allocation), writes one CSV row per second, and a
// summary (cold start = first ColdStartSeconds, warm = the rest, reported separately) on quit / disable / F10.
// Files: <LogDir>\pf_demo_perf_<yyyyMMdd_HHmmss>.csv and ..._summary.txt  (LogDir default A:\Xenoarch\Logs, falls back to persistentDataPath).
// Active terrain piece count = SgtLandscape.visuals.Count (public Dictionary of built LOD triangles/visuals).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SpaceGraphicsToolkit.Landscape;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.Experimental.PlanetForgeNativeDemo
{
    public sealed class PfDemoPerfLogger : MonoBehaviour
    {
        public string logDir = @"A:\Xenoarch\Logs";
        public float coldStartSeconds = 20f;

        sealed class Phase
        {
            public readonly List<float> Ms = new List<float>(65536);
            public double Seconds;
            public int Hitch33, Hitch50, Hitch100;
            public int VisMin = int.MaxValue, VisMax = -1; public double VisSum; public int VisN;
        }

        readonly Phase _cold = new Phase(), _warm = new Phase();
        readonly List<float> _win = new List<float>(512);
        SgtLandscape _land;
        string _csv, _summary, _stamp;
        double _t0, _winStart;
        int _gc0Start;
        bool _headerDone, _summaryWritten;
        string _meta;
        float _lastHudFps;

        void Awake() { Application.runInBackground = true; }

        void Start()
        {
            _stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string dir = logDir;
            try { Directory.CreateDirectory(dir); } catch { dir = Application.persistentDataPath; Directory.CreateDirectory(dir); }
            _csv = Path.Combine(dir, "pf_demo_perf_" + _stamp + ".csv");
            _summary = Path.Combine(dir, "pf_demo_perf_" + _stamp + "_summary.txt");
            _t0 = Time.unscaledTimeAsDouble; _winStart = _t0; _gc0Start = GC.CollectionCount(0);
            _land = FindAnyObjectByType<SgtLandscape>();
            var sb = new StringBuilder();
            sb.AppendLine("Planet Forge native demo perf log");
            sb.AppendLine("started_local: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("unity: " + Application.unityVersion + "  editor: " + Application.isEditor + "  development_build: " + Debug.isDebugBuild);
            sb.AppendLine("scene: " + gameObject.scene.name);
            sb.AppendLine("gpu: " + SystemInfo.graphicsDeviceName + " (" + SystemInfo.graphicsDeviceType + ", " + SystemInfo.graphicsMemorySize + " MB)");
            sb.AppendLine("cpu: " + SystemInfo.processorType + "  ram_MB: " + SystemInfo.systemMemorySize);
            sb.AppendLine("resolution: " + Screen.width + "x" + Screen.height + "  fullscreen: " + Screen.fullScreenMode);
            sb.AppendLine("quality: " + QualitySettings.names[QualitySettings.GetQualityLevel()] + "  vsync: " + QualitySettings.vSyncCount + "  targetFrameRate: " + Application.targetFrameRate);
            sb.AppendLine("render_pipeline: " + (QualitySettings.renderPipeline != null ? QualitySettings.renderPipeline.name : (UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline != null ? UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline.name : "built-in")));
            sb.AppendLine("landscape: " + (_land != null ? _land.name : "none") + "  piece_count_source: SgtLandscape.visuals.Count");
            sb.AppendLine("cold_start_seconds: " + coldStartSeconds.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("note: if run in the Editor, Editor overhead is included; use the standalone build for performance numbers.");
            _meta = sb.ToString();
            File.WriteAllText(_summary, _meta + "(run in progress; final statistics are written on quit / F10)\n");
        }

        int Pieces()
        {
            if (_land == null) _land = FindAnyObjectByType<SgtLandscape>();
            if (_land == null || !_land.IsActivated || _land.visuals == null) return -1;
            return _land.visuals.Count;
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f10Key.wasPressedThisFrame) WriteSummary(true);

            float ms = Time.unscaledDeltaTime * 1000f;
            double now = Time.unscaledTimeAsDouble;
            bool cold = now - _t0 < coldStartSeconds;
            var ph = cold ? _cold : _warm;
            ph.Ms.Add(ms); ph.Seconds += ms / 1000.0;
            if (ms > 33.4f) ph.Hitch33++; if (ms > 50f) ph.Hitch50++; if (ms > 100f) ph.Hitch100++;
            _win.Add(ms);

            if (now - _winStart >= 1.0)
            {
                int pieces = Pieces();
                if (pieces >= 0) { ph.VisN++; ph.VisSum += pieces; if (pieces < ph.VisMin) ph.VisMin = pieces; if (pieces > ph.VisMax) ph.VisMax = pieces; }
                WriteRow(now - _t0, cold, pieces);
                _win.Clear(); _winStart = now;
            }
        }

        static float Percentile(List<float> sortedAsc, double p)
        {
            if (sortedAsc.Count == 0) return 0f;
            int i = Mathf.Clamp((int)Math.Ceiling(p * sortedAsc.Count) - 1, 0, sortedAsc.Count - 1);
            return sortedAsc[i];
        }

        // Average fps of the slowest 'frac' of frames (standard "1% low" / "0.1% low").
        static float LowFps(List<float> sortedAsc, double frac)
        {
            int n = sortedAsc.Count; if (n == 0) return 0f;
            int k = Math.Max(1, (int)Math.Ceiling(n * frac));
            double sum = 0; for (int i = n - k; i < n; i++) sum += sortedAsc[i];
            double avgMs = sum / k; return avgMs > 0 ? (float)(1000.0 / avgMs) : 0f;
        }

        void WriteRow(double t, bool cold, int pieces)
        {
            if (_win.Count == 0) return;
            var s = new List<float>(_win); s.Sort();
            double sum = 0; for (int i = 0; i < s.Count; i++) sum += s[i];
            double avg = sum / s.Count;
            var sb = new StringBuilder();
            if (!_headerDone)
            {
                sb.AppendLine("t_s,phase,frames,fps_avg,frame_ms_avg,frame_ms_p95,frame_ms_p99,fps_1pct_low,fps_0p1pct_low,frame_ms_max,terrain_pieces,altitude_m,agl_m,speed_mps,boost,gc0_collections,gpu_guard_renderers_touched,controller");
                _headerDone = true;
            }
            var ci = CultureInfo.InvariantCulture;
            sb.Append(t.ToString("0.00", ci)).Append(',').Append(cold ? "cold" : "warm").Append(',').Append(s.Count).Append(',')
              .Append((1000.0 / avg).ToString("0.0", ci)).Append(',').Append(avg.ToString("0.00", ci)).Append(',')
              .Append(Percentile(s, 0.95).ToString("0.00", ci)).Append(',').Append(Percentile(s, 0.99).ToString("0.00", ci)).Append(',')
              .Append(LowFps(s, 0.01).ToString("0.0", ci)).Append(',').Append(LowFps(s, 0.001).ToString("0.0", ci)).Append(',')
              .Append(s[s.Count - 1].ToString("0.00", ci)).Append(',').Append(pieces).Append(',')
              .Append(PfDemoFlight.LastAltitude.ToString("0.0", ci)).Append(',').Append(PfDemoFlight.LastAgl.ToString("0.0", ci)).Append(',')
              .Append(PfDemoFlight.LastSpeed.ToString("0.0", ci)).Append(',').Append(PfDemoFlight.LastBoost.ToString("0", ci)).Append(',')
              .Append(GC.CollectionCount(0) - _gc0Start).Append(',').Append(PfDemoBootstrap.GpuGuardRenderersTouched).Append(',')
              .Append(PfDemoFlight.CustomActive ? "pf" : "stock").AppendLine();
            try { File.AppendAllText(_csv, sb.ToString()); } catch { }
        }

        static void Describe(StringBuilder sb, string name, Phase p)
        {
            var ci = CultureInfo.InvariantCulture;
            sb.AppendLine("== " + name + " ==");
            if (p.Ms.Count == 0) { sb.AppendLine("no frames"); return; }
            var s = new List<float>(p.Ms); s.Sort();
            double sum = 0; for (int i = 0; i < s.Count; i++) sum += s[i];
            double avg = sum / s.Count;
            sb.AppendLine("frames: " + s.Count + "  seconds: " + p.Seconds.ToString("0.0", ci));
            sb.AppendLine("avg fps: " + (1000.0 / avg).ToString("0.0", ci) + "  avg frame ms: " + avg.ToString("0.00", ci));
            sb.AppendLine("median ms: " + Percentile(s, 0.5).ToString("0.00", ci) + "  p95 ms: " + Percentile(s, 0.95).ToString("0.00", ci) + "  p99 ms: " + Percentile(s, 0.99).ToString("0.00", ci) + "  p99.9 ms: " + Percentile(s, 0.999).ToString("0.00", ci));
            sb.AppendLine("1% low fps: " + LowFps(s, 0.01).ToString("0.0", ci) + "  0.1% low fps: " + LowFps(s, 0.001).ToString("0.0", ci));
            sb.AppendLine("max frame ms (worst spike): " + s[s.Count - 1].ToString("0.00", ci));
            sb.AppendLine("frames >33.4 ms: " + p.Hitch33 + "  >50 ms: " + p.Hitch50 + "  >100 ms: " + p.Hitch100);
            if (p.VisN > 0) sb.AppendLine("terrain pieces (visuals.Count, sampled 1 Hz): min " + p.VisMin + "  avg " + (p.VisSum / p.VisN).ToString("0", ci) + "  max " + p.VisMax);
            else sb.AppendLine("terrain pieces: not available");
        }

        void WriteSummary(bool snapshot)
        {
            if (_summary == null) return;
            if (!snapshot && _summaryWritten) return;
            var sb = new StringBuilder(_meta);
            sb.AppendLine("written_local: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + (snapshot ? "  (F10 snapshot)" : "  (final)"));
            sb.AppendLine("gpu_guard_renderers_touched: " + PfDemoBootstrap.GpuGuardRenderersTouched + "  legacy_input_modules_replaced: " + PfDemoBootstrap.LegacyModulesReplaced);
            sb.AppendLine("xenoarch_auto_objects_disabled: " + PfDemoBootstrap.XenoarchAutoObjectsDisabled + "  " + PfDemoBootstrap.XenoarchAutoObjectNames);
            sb.AppendLine("csv: " + _csv);
            Describe(sb, "COLD START (first " + coldStartSeconds + " s, includes loading / LOD build / shader warm-up)", _cold);
            Describe(sb, "WARMED UP (after cold start)", _warm);
            try { File.WriteAllText(_summary, sb.ToString()); } catch { }
            if (!snapshot) _summaryWritten = true;
            Debug.Log("[PFDemo] perf summary written: " + _summary);
        }

        void OnDisable() { WriteSummary(false); }
        void OnApplicationQuit() { WriteSummary(false); }
    }
}