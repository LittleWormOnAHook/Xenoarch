using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace DMI.Xenoarch.Scenes
{
    /// <summary>
    /// shaderfix 2026-12-08: per-load stage timing for <see cref="SceneLoader"/> (Stopwatch based, realtime). One summary
    /// line per load goes to Logs/xenoarch_loadtiming.txt in the Editor (persistentDataPath/xenoarch_loadtiming.txt in a
    /// player) and to the console without a stack trace. Measurement only: it never changes what the loader waits for.
    /// </summary>
    sealed class LoadTiming
    {
        sealed class GateStat { public double callMs; public double busyS; public int calls, busyFrames; }

        readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
        readonly string _scene, _kind;
        readonly List<KeyValuePair<string, double>> _stages = new List<KeyValuePair<string, double>>();
        readonly Dictionary<string, GateStat> _gates = new Dictionary<string, GateStat>();
        double _mark, _iter = -1, _dt;
        double _loadMaxFrame, _holdMaxFrame, _holdShader, _holdGates, _holdSettle, _warmBeginMs;
        int _holdFrames, _warmCount, _warmFrames;
        string _holdNote;

        public LoadTiming(string scene, string kind) { _scene = scene; _kind = kind; }

        public double NowMs => _sw.Elapsed.TotalMilliseconds;

        /// <summary>Closes the current stage (time since the previous Stage call).</summary>
        public void Stage(string name)
        {
            double now = NowMs;
            _stages.Add(new KeyValuePair<string, double>(name, now - _mark));
            _mark = now;
        }

        /// <summary>Realtime length of one frame spent waiting on LoadSceneAsync (activation shows up as the longest).</summary>
        public void LoadFrame(double ms) { if (ms > _loadMaxFrame) _loadMaxFrame = ms; }

        /// <summary>Call at the top of each HoldUntilReady iteration; measures that frame.</summary>
        public void BeginHoldIteration()
        {
            double now = NowMs;
            _dt = _iter < 0 ? 0 : (now - _iter) / 1000.0;
            if (_dt * 1000.0 > _holdMaxFrame) _holdMaxFrame = _dt * 1000.0;
            _iter = now;
            _holdFrames++;
        }

        public void HoldState(bool shaderBusy, bool gateBusy)
        {
            if (shaderBusy) _holdShader += _dt; else if (gateBusy) _holdGates += _dt; else _holdSettle += _dt;
        }

        public void Gate(Func<string> g, double callMs, bool busy)
        {
            string key = GateName(g);
            if (!_gates.TryGetValue(key, out var st)) _gates[key] = st = new GateStat();
            st.calls++; st.callMs += callMs;
            if (busy) { st.busyFrames++; st.busyS += _dt; }
        }

        public void WarmBegin(double ms) => _warmBeginMs += ms;

        public void HoldEnd(int warmCount, int warmFrames, string note) { _warmCount = warmCount; _warmFrames = warmFrames; _holdNote = note; }

        static string GateName(Func<string> g)
        {
            if (g == null) return "null";
            var m = g.Method; var t = m.DeclaringType;
            while (t != null && t.Name.StartsWith("<", StringComparison.Ordinal) && t.DeclaringType != null) t = t.DeclaringType;
            string mn = m.Name;
            if (mn.StartsWith("<", StringComparison.Ordinal)) { int e = mn.IndexOf('>'); if (e > 1) mn = mn.Substring(1, e - 1) + "~lambda"; }
            return (t != null ? t.Name : "?") + "." + mn;
        }

        public void Finish()
        {
            var sb = new StringBuilder(512);
            sb.Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [LoadTiming] {_kind} scene={_scene} total={NowMs / 1000.0:0.00}s |");
            foreach (var kv in _stages) sb.Append($" {kv.Key}={kv.Value / 1000.0:0.00}s");
            sb.Append($" | load maxFrame={_loadMaxFrame:0}ms");
            sb.Append($" | hold: shaders={_holdShader:0.00}s gates={_holdGates:0.00}s settle={_holdSettle:0.00}s frames={_holdFrames} maxFrame={_holdMaxFrame:0}ms");
            sb.Append($" warmPass begin={_warmBeginMs:0}ms frames={_warmFrames} mats={_warmCount}");
            if (!string.IsNullOrEmpty(_holdNote)) sb.Append(" ").Append(_holdNote);
            sb.Append(" | gates:");
            if (_gates.Count == 0) sb.Append(" none");
            foreach (var kv in _gates)
                sb.Append($" {kv.Key} busy={kv.Value.busyS:0.00}s/{kv.Value.busyFrames}f cost={kv.Value.callMs:0.0}ms/{kv.Value.calls};");
            string line = sb.ToString();
            try
            {
#if UNITY_EDITOR
                string path = Path.Combine("Logs", "xenoarch_loadtiming.txt");
                Directory.CreateDirectory("Logs");
#else
                string path = Path.Combine(Application.persistentDataPath, "xenoarch_loadtiming.txt");
#endif
                File.AppendAllText(path, line + "\n");
            }
            catch { /* timing is diagnostics only */ }
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", line);
        }
    }
}
