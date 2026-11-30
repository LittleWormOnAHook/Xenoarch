using System;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Bound by the Planet Forge integration assembly at boot. Keeps Planet Forge / SGT types out of the Runtime
    /// assembly (same split as <see cref="TonysMoonDiggerHook"/>). Does not modify Assets/Plugins/CW.
    /// </summary>
    public static class TonysMoonPlanetForgeHook
    {
        /// <summary>Create a close-up Planet Forge sphere. Args: parent, radius metres. Returns the root, or null on failure.</summary>
        public static Func<Transform, float, GameObject> Create;
        public static string LastError;
        public static bool Ready => Create != null;
    }
}
