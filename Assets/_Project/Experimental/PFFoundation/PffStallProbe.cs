// PFFoundation Phase 3 (2026-12-15, worktree only): targeted stall profiler for standalone development builds.
// Records every time-unit profiler marker the player exposes (ProfilerRecorder, all threads, capacity 1) and, for every frame
// slower than -pff-stallms (default 50 ms), appends the markers that took >= 1 ms in that frame (with sample counts) to
// runs\pff_stall_<tag>_<stamp>.txt. At the end it writes run totals (markers in hitch frames vs all frames).
// Diagnostic only (-pff-stall); it adds ~0.1-0.3 ms per frame, so perf baselines are taken without it.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Profiling;
using Unity.Profiling.LowLevel;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [DefaultExecutionOrder(-32000)]
    public sealed class PffStallProbe : MonoBehaviour
    {
        struct Rec { public string Name, Cat; public ProfilerRecorder R; public double HitchSum, AllSum, Max; public int HitchFrames; }
        readonly List<ProfilerRecorderHandle> _h = new List<ProfilerRecorderHandle>(8192);
        readonly HashSet<string> _seen = new HashSet<string>();
        Rec[] _r = new Rec[2048]; int _n;
        readonly List<int> _idx = new List<int>(512);
        string _path; float _thr; double _t0; float _nextScan; int _hitches, _frames; double _hitchMsSum;
        static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
        bool _done;

        void Start()
        {
            _thr = PffArgs.F("stallms", 50f);
            string dir = PffArgs.Get("out", @"A:\Xenoarch\_AgentBackups\zeno3_pf_phase3_20261215\runs");
            try { Directory.CreateDirectory(dir); } catch { dir = Application.persistentDataPath; }
            _path = Path.Combine(dir, "pff_stall_" + PffArgs.Get("run", "manual") + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", Ci) + ".txt");
            _t0 = Time.realtimeSinceStartupAsDouble;
            Scan();
            Append("PFF stall probe | scene " + SceneManager.GetActiveScene().name + " | threshold " + _thr + " ms | markers " + _n + " | " + SystemInfo.graphicsDeviceName + " " + SystemInfo.graphicsDeviceType + " | args " + PffArgs.All() + "\n");
        }

        void Scan()
        {
            _h.Clear();
            ProfilerRecorderHandle.GetAvailable(_h);
            foreach (var h in _h)
            {
                var d = ProfilerRecorderHandle.GetDescription(h);
                if (d.UnitType != ProfilerMarkerDataUnit.TimeNanoseconds) continue;
                string key = d.Category.Name + "/" + d.Name;
                if (!_seen.Add(key)) continue;
                if (_n == _r.Length) Array.Resize(ref _r, _n * 2);
                var rec = new ProfilerRecorder(h, 1, ProfilerRecorderOptions.Default);
                rec.Start();
                _r[_n++] = new Rec { Name = d.Name, Cat = d.Category.Name, R = rec };
            }
        }

        void Append(string s) { try { File.AppendAllText(_path, s); } catch { } }

        void Update()
        {
            _frames++;
            float ms = Time.unscaledDeltaTime * 1000f;
            bool hitch = ms >= _thr && Time.frameCount > 3;
            if (hitch) _idx.Clear();
            for (int i = 0; i < _n; i++)
            {
                if (!_r[i].R.Valid) continue;
                long v = _r[i].R.LastValue; if (v <= 0) continue;
                double m = v * 1e-6;
                _r[i].AllSum += m; if (m > _r[i].Max) _r[i].Max = m;
                if (hitch) { _r[i].HitchSum += m; _r[i].HitchFrames++; if (m >= 1.0) _idx.Add(i); }
            }
            if (hitch)
            {
                _hitches++; _hitchMsSum += ms;
                _idx.Sort((a, b) => _r[b].R.LastValue.CompareTo(_r[a].R.LastValue));
                var sb = new StringBuilder(4096);
                double alt = -1; try { if (PffNav.Land != null && PffNav.Cam != null) alt = PffNav.AltitudeSea(); } catch { }
                sb.Append("\n== HITCH t=").Append((Time.realtimeSinceStartupAsDouble - _t0).ToString("0.000", Ci)).Append("s frame=").Append(Time.frameCount - 1)
                  .Append(" frame_ms=").Append(ms.ToString("0.0", Ci)).Append(" phase=").Append(PffNav.Phase).Append(" alt_m=").Append(alt.ToString("0", Ci)).Append('\n');
                int k = 0;
                foreach (var i in _idx)
                {
                    if (k++ >= 60) break;
                    long c = 0; try { c = _r[i].R.GetSample(0).Count; } catch { }
                    sb.Append("  ").Append((_r[i].R.LastValue * 1e-6).ToString("0.00", Ci).PadLeft(9)).Append(" ms  x").Append(c.ToString(Ci).PadRight(6)).Append(' ').Append(_r[i].Cat).Append('/').Append(_r[i].Name).Append('\n');
                }
                Append(sb.ToString());
            }
            if (Time.unscaledTime >= _nextScan) { _nextScan = Time.unscaledTime + 2f; Scan(); }
        }

        void Totals()
        {
            if (_done || _path == null) return; _done = true;
            var sb = new StringBuilder(16384);
            sb.Append("\n== TOTALS frames=").Append(_frames).Append(" hitch_frames=").Append(_hitches).Append(" hitch_ms_sum=").Append(_hitchMsSum.ToString("0", Ci)).Append(" markers=").Append(_n).Append(" | ").Append(PffAudioPrewarm.Report).Append('\n');
            var order = new List<int>(); for (int i = 0; i < _n; i++) if (_r[i].HitchSum > 0) order.Add(i);
            order.Sort((a, b) => _r[b].HitchSum.CompareTo(_r[a].HitchSum));
            sb.Append("-- markers summed over hitch frames (ms total, frames, max single-frame ms, all-frames ms total)\n");
            for (int j = 0; j < order.Count && j < 80; j++) { var r = _r[order[j]]; sb.Append("  ").Append(r.HitchSum.ToString("0.0", Ci).PadLeft(9)).Append("  f").Append(r.HitchFrames.ToString(Ci).PadRight(4)).Append(" max ").Append(r.Max.ToString("0.0", Ci).PadLeft(7)).Append(" all ").Append(r.AllSum.ToString("0", Ci).PadLeft(8)).Append("  ").Append(r.Cat).Append('/').Append(r.Name).Append('\n'); }
            Append(sb.ToString());
            for (int i = 0; i < _n; i++) if (_r[i].R.Valid) _r[i].R.Dispose();
        }
        void OnApplicationQuit() => Totals();
        void OnDestroy() => Totals();
    }
}

