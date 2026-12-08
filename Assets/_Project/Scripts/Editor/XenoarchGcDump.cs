using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine.Profiling;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// TEMPORARY DEV TOOL (t1218u). Temp/xenoarch_gcdump.trigger:
    ///   content "capture [seconds]" -> record normal (non-deep) profiler data for N s in Play, save Logs/gcdump/cap.data
    ///   content "analyze [frames]"  -> read the saved capture, attribute GC.Alloc bytes (and frame time) to the enclosing
    ///                                  sample path; writes Logs/gcdump/gc_attrib.txt
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchGcDump
    {
        const string Trigger = "Temp/xenoarch_gcdump.trigger";
        const string Cap = "Logs/gcdump/cap.data";
        static double _stopAt = -1;
        static bool _prevAllocStacks, _prevEnabled;

        static XenoarchGcDump() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (_stopAt > 0 && EditorApplication.timeSinceStartup >= _stopAt)
            {
                _stopAt = -1;
                ProfilerDriver.enabled = false;
                Profiler.enableAllocationCallstacks = _prevAllocStacks;
                Directory.CreateDirectory("Logs/gcdump");
                bool ok = ProfilerDriver.SaveProfile(Cap);
                Debug.Log("[GcDump] capture saved=" + ok + " frames " + ProfilerDriver.firstFrameIndex + ".." + ProfilerDriver.lastFrameIndex);
            }
            if (!File.Exists(Trigger)) return;
            string cmd = "";
            try { cmd = File.ReadAllText(Trigger).Trim(); } catch { return; }
            if (cmd.Length == 0) return;
            File.Delete(Trigger);
            var parts = cmd.Split(' ');
            float n = 3f; if (parts.Length > 1) float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out n);
            if (parts[0] == "slow") AnalyzeSlow();
            else if (parts[0] == "frames") FramesTable();
            else if (parts[0] == "needle") AnalyzeAlert(parts.Length > 1 ? parts[1] : "SpaceAlertLights");
            else if (parts[0] == "capture")
            {
                _prevAllocStacks = Profiler.enableAllocationCallstacks;
                Profiler.enableAllocationCallstacks = !cmd.Contains("nostack");   // GC.Alloc call stacks only; not deep profiling
                ProfilerDriver.ClearAllFrames();
                ProfilerDriver.enabled = true;
                _stopAt = EditorApplication.timeSinceStartup + n;
                Debug.Log("[GcDump] capturing " + n + " s");
            }
            else if (parts[0] == "analyze") Analyze((int)n);
        }

        static void AnalyzeAlert(string needle)
        {
            var sb = new StringBuilder();
            ProfilerDriver.LoadProfile(Cap, false);
            int first = ProfilerDriver.firstFrameIndex, last = ProfilerDriver.lastFrameIndex;
            var perFrame = new List<(int f, double ms, double kb, string stacks, double frameMs)>();
            for (int f = first; f <= last; f++)
            {
                using (var fd = ProfilerDriver.GetRawFrameDataView(f, 0))
                {
                    if (fd == null || !fd.valid) continue;
                    int gcId = fd.GetMarkerId("GC.Alloc");
                    for (int i = 0; i < fd.sampleCount; i++)
                    {
                        string nm = fd.GetSampleName(i);
                        if (!nm.Contains(needle)) continue;
                        int kids = i + 1 < fd.sampleCount ? fd.GetSampleChildrenCountRecursive(i) : 0;
                        double ms = fd.GetSampleTimeMs(i);
                        long bytes = 0; var stacks = new Dictionary<string, int>();
                        for (int j = i + 1; j <= i + kids; j++)
                        {
                            if (fd.GetSampleMarkerId(j) == gcId)
                            {
                                bytes += fd.GetSampleMetadataAsLong(j, 0);
                                int gk = fd.GetSampleChildrenCountRecursive(j);
                                var s2 = new StringBuilder();
                                for (int k = j + 1; k <= j + gk && k < fd.sampleCount; k++)
                                {
                                    string cn = fd.GetSampleName(k);
                                    if (cn == "Profiler.Callstack") continue;
                                    s2.Append(cn.Replace(" [Invoke]", "")).Append(" < ");
                                }
                                string key = s2.ToString();
                                stacks.TryGetValue(key, out var c); stacks[key] = c + 1;
                            }
                        }
                        var st = new StringBuilder();
                        var l = new List<KeyValuePair<string, int>>(stacks); l.Sort((a, b) => b.Value.CompareTo(a.Value));
                        for (int q = 0; q < Math.Min(4, l.Count); q++) st.Append($"\n        x{l[q].Value}: {l[q].Key}");
                        perFrame.Add((f, ms, bytes / 1024.0, st.ToString(), fd.frameTimeMs));
                    }
                }
            }
            foreach (var r in perFrame) sb.AppendLine($"frame {r.f}: frame {r.frameMs:0.0} ms | sample {r.ms:0.0} ms, GC {r.kb:0.0} KB{r.stacks}");
            File.WriteAllText("Logs/gcdump/needle_" + needle.Replace('.', '_').Replace(':', '_') + ".txt", sb.ToString());
            Debug.Log("[GcDump] needle done");
        }

        static void FramesTable()
        {
            var sb = new StringBuilder();
            ProfilerDriver.LoadProfile(Cap, false);
            int first = ProfilerDriver.firstFrameIndex, last = ProfilerDriver.lastFrameIndex;
            sb.AppendLine("frame,frameMs,gcKB_allThreads,gcCount,topParents");
            for (int f = first; f <= last; f++)
            {
                double frameMs = 0; long bytes = 0; int cnt = 0;
                var parents = new Dictionary<string, double>();
                for (int t = 0; t < 32; t++)
                {
                    using (var fd = ProfilerDriver.GetRawFrameDataView(f, t))
                    {
                        if (fd == null || !fd.valid) break;
                        if (t == 0) frameMs = fd.frameTimeMs;
                        int gcId = fd.GetMarkerId("GC.Alloc");
                        var stack = new List<int>(); var stackEnd = new List<int>();
                        for (int i = 0; i < fd.sampleCount; i++)
                        {
                            while (stackEnd.Count > 0 && i >= stackEnd[stackEnd.Count - 1]) { stackEnd.RemoveAt(stackEnd.Count - 1); stack.RemoveAt(stack.Count - 1); }
                            if (fd.GetSampleMarkerId(i) == gcId)
                            {
                                long b = fd.GetSampleMetadataAsLong(i, 0); bytes += b; cnt++;
                                string p = fd.threadName;
                                for (int s = stack.Count - 1; s >= 0; s--) { string sn = fd.GetSampleName(stack[s]); if (sn.Contains("[Invoke]")) { p = sn.Replace(" [Invoke]", ""); break; } }
                                parents.TryGetValue(p, out var o); parents[p] = o + b / 1024.0;
                            }
                            int kids = fd.GetSampleChildrenCountRecursive(i);
                            if (kids > 0) { stack.Add(i); stackEnd.Add(i + kids + 1); }
                        }
                    }
                }
                var l = new List<KeyValuePair<string, double>>(parents); l.Sort((a, b) => b.Value.CompareTo(a.Value));
                var top = new StringBuilder();
                for (int q = 0; q < Math.Min(4, l.Count); q++) top.Append($" | {l[q].Value:0.0}KB {l[q].Key}");
                sb.AppendLine($"{f},{frameMs:0.0},{bytes / 1024.0:0.0},{cnt}{top}");
            }
            File.WriteAllText("Logs/gcdump/frames_table.csv", sb.ToString());
            Debug.Log("[GcDump] frames table done");
        }

        static void AnalyzeSlow()
        {
            var sb = new StringBuilder();
            bool loaded = ProfilerDriver.LoadProfile(Cap, false);
            int first = ProfilerDriver.firstFrameIndex, last = ProfilerDriver.lastFrameIndex;
            sb.AppendLine($"loaded={loaded} frames {first}..{last}");
            var rows = new List<(int f, double ms)>();
            for (int f = first; f <= last; f++)
            {
                using (var fd = ProfilerDriver.GetRawFrameDataView(f, 0)) { if (fd == null || !fd.valid) continue; rows.Add((f, fd.frameTimeMs)); }
            }
            rows.Sort((a, b) => b.ms.CompareTo(a.ms));
            for (int k = 0; k < Math.Min(4, rows.Count); k++)
            {
                int f = rows[k].f;
                sb.AppendLine($"\n######## frame {f} frameTime={rows[k].ms:0.0} ms");
                for (int t = 0; t < 2; t++)
                {
                    using (var fd = ProfilerDriver.GetRawFrameDataView(f, t))
                    {
                        if (fd == null || !fd.valid) break;
                        sb.AppendLine($"--- thread {t}: '{fd.threadGroupName}/{fd.threadName}' samples={fd.sampleCount} frameTime={fd.frameTimeMs:0.0}");
                        // top-level and 2nd level samples by time
                        var list = new List<(string name, double ms, int depth)>();
                        var stack = new List<int>(); var stackEnd = new List<int>();
                        for (int i = 0; i < fd.sampleCount; i++)
                        {
                            while (stackEnd.Count > 0 && i >= stackEnd[stackEnd.Count - 1]) { stackEnd.RemoveAt(stackEnd.Count - 1); stack.RemoveAt(stack.Count - 1); }
                            int depth = stack.Count;
                            double ms = fd.GetSampleTimeMs(i);
                            if (depth <= 9 && ms >= 8) 
                            {
                                var p = new StringBuilder();
                                for (int s = 0; s < stack.Count; s++) p.Append(fd.GetSampleName(stack[s])).Append(" / ");
                                p.Append(fd.GetSampleName(i));
                                list.Add((p.ToString(), ms, depth));
                            }
                            int kids = i + 1 < fd.sampleCount ? fd.GetSampleChildrenCountRecursive(i) : 0;
                            if (kids > 0) { stack.Add(i); stackEnd.Add(i + kids + 1); }
                        }
                        list.Sort((a, b) => b.ms.CompareTo(a.ms));
                        for (int j = 0; j < Math.Min(60, list.Count); j++) sb.AppendLine($"   {list[j].ms,9:0.0} ms  {list[j].name}");
                    }
                }
            }
            File.WriteAllText("Logs/gcdump/slow_frames.txt", sb.ToString());
            Debug.Log("[GcDump] slow frames -> Logs/gcdump/slow_frames.txt");
        }

        static void Analyze(int maxFrames)
        {
            var sb = new StringBuilder();
            Directory.CreateDirectory("Logs/gcdump");
            bool loaded = ProfilerDriver.LoadProfile(Cap, false);
            int first = ProfilerDriver.firstFrameIndex, last = ProfilerDriver.lastFrameIndex;
            sb.AppendLine($"loaded={loaded} frames {first}..{last}");
            var byPath = new Dictionary<string, double>();
            var byLeaf = new Dictionary<string, double>();
            var timeByPath = new Dictionary<string, double>();
            int frames = 0;
            var stack = new List<int>();   // sample indices
            var stackEnd = new List<int>();
            for (int f = last; f >= first && frames < maxFrames; f--)
            {
                frames++;
                for (int t = 0; t < 64; t++)
                {
                    using (var fd = ProfilerDriver.GetRawFrameDataView(f, t))
                    {
                        if (fd == null || !fd.valid) break;
                        string thread = fd.threadName;
                        int gcId = fd.GetMarkerId("GC.Alloc");
                        int count = fd.sampleCount;
                        stack.Clear(); stackEnd.Clear();
                        for (int i = 0; i < count; i++)
                        {
                            while (stackEnd.Count > 0 && i >= stackEnd[stackEnd.Count - 1]) { stackEnd.RemoveAt(stackEnd.Count - 1); stack.RemoveAt(stack.Count - 1); }
                            int kids = i + 1 < fd.sampleCount ? fd.GetSampleChildrenCountRecursive(i) : 0;
                            if (fd.GetSampleMarkerId(i) == gcId)
                            {
                                long bytes = fd.GetSampleMetadataAsLong(i, 0);
                                var path = new StringBuilder(thread);
                                int from = Math.Max(0, stack.Count - 7);
                                for (int s = from; s < stack.Count; s++) path.Append(" / ").Append(fd.GetSampleName(stack[s]));
                                Add(byPath, path.ToString(), bytes / 1024.0);
                                Add(byLeaf, thread + " / " + (stack.Count > 0 ? fd.GetSampleName(stack[stack.Count - 1]) : "(root)"), bytes / 1024.0);
                            }
                            if (kids > 0) { stack.Add(i); stackEnd.Add(i + kids + 1); }
                        }
                    }
                }
            }
            sb.AppendLine($"analyzed frames={frames}");
            sb.AppendLine("\n== GC.Alloc KB per frame by enclosing path (top 45) ==");
            Dump(sb, byPath, frames, 45);
            sb.AppendLine("\n== GC.Alloc KB per frame by direct parent (top 30) ==");
            Dump(sb, byLeaf, frames, 30);
            File.WriteAllText("Logs/gcdump/gc_attrib.txt", sb.ToString());
            Debug.Log("[GcDump] analyzed -> Logs/gcdump/gc_attrib.txt");
        }

        static void Add(Dictionary<string, double> d, string k, double v) { d.TryGetValue(k, out var o); d[k] = o + v; }

        static void Dump(StringBuilder sb, Dictionary<string, double> d, int frames, int top)
        {
            var l = new List<KeyValuePair<string, double>>(d);
            l.Sort((a, b) => b.Value.CompareTo(a.Value));
            for (int i = 0; i < Math.Min(top, l.Count); i++) sb.AppendLine($"{l[i].Value / Math.Max(1, frames),10:0.0} KB/frame  {l[i].Key}");
        }
    }
}