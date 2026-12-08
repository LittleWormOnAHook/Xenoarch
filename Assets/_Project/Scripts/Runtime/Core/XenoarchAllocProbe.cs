#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.Profiling;

namespace DMI.Xenoarch.Core
{
    /// <summary>
    /// TEMPORARY DEV PROBE (t1218u, editor only, off unless Temp/xenoarch_probe.on exists at Play start). Lightweight:
    /// inserts PlayerLoop markers around every engine phase / subsystem and an EditorApplication.update pair, and reads
    /// "GC Allocated In Frame", "GC Allocation In Frame Count", main thread, editor loop and GPU frame-time counters per frame.
    /// No deep profiling. Writes Logs/xenoarch_probe_frames.csv (one row per frame) and Logs/xenoarch_probe_hitches.txt
    /// (per-subsystem breakdown of frames over 150 ms).
    /// </summary>
    public static class XenoarchAllocProbe
    {
        const string Flag = "Temp/xenoarch_probe.on";
        const string FramesCsv = "Logs/xenoarch_probe_frames.csv";
        const string HitchTxt = "Logs/xenoarch_probe_hitches.txt";
        const double HitchMs = 150.0;

        struct Mark { public string phase; public string name; public bool end; public int slot; }
        static readonly List<Mark> _marks = new List<Mark>();
        static long[] _allocAt, _ticksAt;
        static long[] _slotAlloc, _slotTicks;
        static string[] _slotName;
        static int _nSlots;

        static ProfilerRecorder _gcBytes, _gcCount, _mainNs, _editorLoopNs, _gpuNs;
        static long _lastAlloc, _lastTicks;
        static int _frame;
        static StringBuilder _csv = new StringBuilder(1 << 16);
        static StringBuilder _hitch = new StringBuilder(1 << 14);
        static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;
        static bool _on; static int _gapSlot; static long _endAlloc, _endTicks;
        static long AllocNow() => Profiler.GetMonoUsedSizeLong();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void Boot()
        {
            if (!File.Exists(Flag)) return;
            _on = true;
            _gcBytes = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            _gcCount = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocation In Frame Count");
            _mainNs = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 15);
            _editorLoopNs = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "EditorLoop", 15);
            _gpuNs = ProfilerRecorder.StartNew(ProfilerCategory.Render, "GPU Frame Time", 15);
            Install();
            Application.quitting -= Flush;
            Application.quitting += Flush;
            UnityEditor.EditorApplication.playModeStateChanged -= OnPm;
            UnityEditor.EditorApplication.playModeStateChanged += OnPm;
            File.WriteAllText(FramesCsv, "frame,realtime,dtMs,gcKB_recorder,gcCount_recorder,gcKB_thread,mainMs,editorLoopMs,gpuMs,gc0," + string.Join(",", SlotNames()) + "\n");
            File.WriteAllText(HitchTxt, "");
        }

        static void OnPm(UnityEditor.PlayModeStateChange s) { if (s == UnityEditor.PlayModeStateChange.ExitingPlayMode) Flush(); }

        static List<string> SlotNames()
        {
            var l = new List<string>();
            for (int i = 0; i < _nSlots; i++) l.Add(_slotName[i] + "_kb|" + _slotName[i] + "_ms");
            return l;
        }

        static int AddSlot(string name)
        {
            for (int i = 0; i < _marks.Count; i++) if (_marks[i].name == name && !_marks[i].end) return _marks[i].slot;
            int slot = _nSlots++;
            Array.Resize(ref _slotName, Math.Max(_nSlots, 8));
            _slotName[slot] = name;
            return slot;
        }

        static void Install()
        {
            var root = PlayerLoop.GetCurrentPlayerLoop();
            var phases = root.subSystemList;
            var newPhases = new List<PlayerLoopSystem>();
            // frame boundary marker before the first phase
            newPhases.Add(Marker("FRAME", "FrameStart", false, AddSlot("FrameStart")));
            foreach (var ph in phases)
            {
                var p = ph;
                string pname = ph.type != null ? ph.type.Name : "?";
                var subs = ph.subSystemList;
                var list = new List<PlayerLoopSystem>();
                if (subs != null)
                {
                    foreach (var s in subs)
                    {
                        string sname = s.type != null ? s.type.Name : "?";
                        int slot = AddSlot(pname + "." + sname);
                        list.Add(Marker(pname, sname, false, slot));
                        list.Add(s);
                        list.Add(Marker(pname, sname, true, slot));
                    }
                }
                p.subSystemList = list.ToArray();
                newPhases.Add(p);
            }
            newPhases.Add(Marker("FRAME", "FrameEnd", true, AddSlot("FrameEnd")));
            _gapSlot = AddSlot("OutsideLoop(render+editor)");
            root.subSystemList = newPhases.ToArray();
            PlayerLoop.SetPlayerLoop(root);
            _allocAt = new long[_nSlots]; _ticksAt = new long[_nSlots];
            _slotAlloc = new long[_nSlots]; _slotTicks = new long[_nSlots];
        }

        static PlayerLoopSystem Marker(string phase, string name, bool end, int slot)
        {
            var m = new Mark { phase = phase, name = phase + "." + name, end = end, slot = slot };
            _marks.Add(m);
            int idx = _marks.Count - 1;
            return new PlayerLoopSystem { type = typeof(XenoarchAllocProbe), updateDelegate = () => OnMark(idx) };
        }

        static void OnMark(int idx)
        {
            var m = _marks[idx];
            long a = AllocNow();
            long t = Stopwatch.GetTimestamp();
            if (m.name == "FRAME.FrameStart")
            {
                if (_endTicks != 0) { _slotAlloc[_gapSlot] += Math.Max(0, a - _endAlloc); _slotTicks[_gapSlot] += t - _endTicks; }
                EndFrame(a, t); _lastAlloc = a; _lastTicks = t; return;
            }
            if (m.name == "FRAME.FrameEnd") { _endAlloc = a; _endTicks = t; return; }
            if (!m.end) { _allocAt[m.slot] = a; _ticksAt[m.slot] = t; }
            else { _slotAlloc[m.slot] += Math.Max(0, a - _allocAt[m.slot]); _slotTicks[m.slot] += t - _ticksAt[m.slot]; }
        }

        static void EndFrame(long a, long t)
        {
            if (_frame++ == 0) return;
            double dtMs = (t - _lastTicks) * MsPerTick;
            long threadAlloc = a - _lastAlloc;
            double gcKB = _gcBytes.Valid ? _gcBytes.LastValue / 1024.0 : -1;
            _csv.Append(_frame).Append(',').Append(Time.realtimeSinceStartupAsDouble.ToString("0.000")).Append(',').Append(dtMs.ToString("0.00")).Append(',')
                .Append(gcKB.ToString("0.0")).Append(',').Append(_gcCount.Valid ? _gcCount.LastValue : -1).Append(',').Append((threadAlloc / 1024.0).ToString("0.0")).Append(',')
                .Append((_mainNs.Valid ? _mainNs.LastValue / 1e6 : -1).ToString("0.00")).Append(',')
                .Append((_editorLoopNs.Valid ? _editorLoopNs.LastValue / 1e6 : -1).ToString("0.00")).Append(',')
                .Append((_gpuNs.Valid ? _gpuNs.LastValue / 1e6 : -1).ToString("0.00")).Append(',').Append(GC.CollectionCount(0));
            for (int i = 0; i < _nSlots; i++)
                _csv.Append(',').Append((_slotAlloc[i] / 1024.0).ToString("0.0")).Append('|').Append((_slotTicks[i] * MsPerTick).ToString("0.00"));
            _csv.Append('\n');

            if (dtMs >= HitchMs)
            {
                _hitch.Append($"frame {_frame} t={Time.realtimeSinceStartupAsDouble:0.00} dt={dtMs:0} ms  gcThread={threadAlloc / 1024.0:0} KB  gc0={GC.CollectionCount(0)}  main={(_mainNs.Valid ? _mainNs.LastValue / 1e6 : -1):0} ms editorLoop={(_editorLoopNs.Valid ? _editorLoopNs.LastValue / 1e6 : -1):0} ms\n");
                var order = new List<int>();
                for (int i = 0; i < _nSlots; i++) order.Add(i);
                order.Sort((x, y) => _slotTicks[y].CompareTo(_slotTicks[x]));
                int shown = 0;
                foreach (var i in order)
                {
                    double ms = _slotTicks[i] * MsPerTick;
                    if (ms < 3 && _slotAlloc[i] < 64 * 1024) continue;
                    _hitch.Append($"    {_slotName[i],-55} {ms,8:0.0} ms  {_slotAlloc[i] / 1024.0,9:0.0} KB\n");
                    if (++shown >= 10) break;
                }
            }
            Array.Clear(_slotAlloc, 0, _nSlots);
            Array.Clear(_slotTicks, 0, _nSlots);
            if (_frame % 120 == 0) FlushFiles();
        }

        static void FlushFiles()
        {
            try { File.AppendAllText(FramesCsv, _csv.ToString()); _csv.Clear(); File.AppendAllText(HitchTxt, _hitch.ToString()); _hitch.Clear(); } catch { }
        }
        static void Flush() { if (_on) FlushFiles(); }
    }
}
#endif