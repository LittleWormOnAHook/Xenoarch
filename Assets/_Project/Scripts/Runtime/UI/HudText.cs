namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// Stage 1C (GC): one per HUD text field. The caller quantizes the value exactly as its format string displays it
    /// (<see cref="Q"/>), and only rebuilds the string when that key changes, so a steady readout allocates nothing.
    /// </summary>
    public struct HudText
    {
        long _key;
        bool _has;
        public string Text;

        /// <summary>True when <paramref name="key"/> differs from the last one (the caller then sets <see cref="Text"/>).</summary>
        public bool Stale(long key)
        {
            if (_has && key == _key && Text != null) return false;
            _has = true;
            _key = key;
            return true;
        }

        /// <summary>Value rounded the way a "0" / "0.0" / "0.00" format rounds it (away from zero), times <paramref name="scale"/>.</summary>
        public static long Q(double value, double scale) => (long)System.Math.Round(value * scale, System.MidpointRounding.AwayFromZero);

        /// <summary>Combine a band id (which format branch) with a quantized value.</summary>
        public static long Band(int band, long q) => ((long)band << 52) ^ (q & 0xFFFFFFFFFFFFFL);
    }
}
