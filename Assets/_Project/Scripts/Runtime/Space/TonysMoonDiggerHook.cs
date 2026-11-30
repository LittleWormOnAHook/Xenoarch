using System;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Bound by the Digger integration assembly at boot. Keeps Digger types out of the Runtime asmdef
    /// (same split as <c>DiggerExcavationSurface</c>).
    /// </summary>
    public static class TonysMoonDiggerHook
    {
        /// <summary>Attach Digger to a runtime terrain and set the persistence prefix. Args: terrain, persist key.</summary>
        public static Action<Terrain, string> Attach;
        public static Action Persist;
        public static bool Ready => Attach != null;
    }
}
