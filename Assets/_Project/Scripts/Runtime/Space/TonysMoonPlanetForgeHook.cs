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
        /// <summary>Sample the displaced surface radius (metres) along a direction from the close-up sphere's centre. Null when no close-up is active.</summary>
        public static Func<Vector3, float> SampleSurfaceRadius;
        /// <summary>Force the close-up landscape + collider to rebuild at the current observer before a height sample.</summary>
        public static Action PrepareSurfaceQuery;
        /// <summary>Load Moon_Albedo_8k for the close-up landscape and the far impostor.</summary>
        public static Func<Texture2D> LoadMoonAlbedo;
        /// <summary>Assign Moon_Albedo_8k onto a material using the shader's real texture slots.</summary>
        public static Action<Material> ApplyMoonAlbedo;
        public static string LastError;
        /// <summary>Runtime close-up root spawned by the Planet Forge binder, or null when swapped out.</summary>
        public static GameObject CloseUpRoot;

        public static bool Ready => Create != null;

        public static void ClearSurfaceQuery()
        {
            SampleSurfaceRadius = null;
            PrepareSurfaceQuery = null;
            CloseUpRoot = null;
        }
    }
}
