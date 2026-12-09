using System;
using System.Globalization;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>Fixed-capacity sample buffer. Add() never allocates; percentiles are computed only when a report is written.</summary>
    public sealed class SampleBuffer
    {
        readonly double[] _v;
        public int Count { get; private set; }
        public int Dropped { get; private set; }
        public SampleBuffer(int capacity) { _v = new double[capacity]; }
        public void Clear() { Count = 0; Dropped = 0; }
        public void Add(double x) { if (Count < _v.Length) _v[Count++] = x; else Dropped++; }
        public double this[int i] => _v[i];

        public double Sum { get { double s = 0; for (int i = 0; i < Count; i++) s += _v[i]; return s; } }
        public double Avg => Count > 0 ? Sum / Count : 0;
        public double Max { get { double m = 0; for (int i = 0; i < Count; i++) if (_v[i] > m) m = _v[i]; return m; } }
        public int CountAbove(double t) { int n = 0; for (int i = 0; i < Count; i++) if (_v[i] > t) n++; return n; }

        /// <summary>Nearest-rank percentile (allocates a sorted copy; report time only).</summary>
        public double Percentile(double p)
        {
            if (Count == 0) return 0;
            var c = new double[Count];
            Array.Copy(_v, c, Count);
            Array.Sort(c);
            int rank = (int)Math.Ceiling(p * Count) - 1;
            return c[Math.Max(0, Math.Min(Count - 1, rank))];
        }

        public string Row(string name, string unit = "ms") =>
            string.Format(CultureInfo.InvariantCulture, "| {0} | {1} | {2:0.000} | {3:0.000} | {4:0.000} | {5:0.000} | {6} |",
                name, Count, Avg, Percentile(0.95), Percentile(0.99), Max, unit);

        public const string Header = "| Metric | Samples | Avg | P95 | P99 | Worst | Unit |\n|---|---|---|---|---|---|---|";
    }
}
