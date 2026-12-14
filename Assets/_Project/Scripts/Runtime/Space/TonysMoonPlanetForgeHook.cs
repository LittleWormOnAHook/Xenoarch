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
        /// <summary>Sync the close-up LOD observers before a height sample (cheap; no synchronous LOD passes).</summary>
        public static Action PrepareSurfaceQuery;
        /// <summary>Load Moon_Albedo_8k for the close-up landscape and the far impostor.</summary>
        public static Func<Texture2D> LoadMoonAlbedo;
        public static Func<Texture2D> LoadProtoAlbedo;
        public static Func<Texture2D> LoadProtoFarAlbedo;
        public static Func<Vector3> ProtoRangeDirection;
        public static Func<Mesh> LoadProtoFarMesh;
        /// <summary>The same readable height texture used by Proto's landscape and collision.</summary>
        public static Func<Texture2D> LoadProtoHeight;
        public static Func<string, Texture2D> LoadBodyHeight;
        public static Func<string, Texture2D> LoadBodyAlbedo;
        /// <summary>Assign Moon_Albedo_8k onto a material using the shader's real texture slots.</summary>
        public static Action<Material> ApplyMoonAlbedo;
        public static string LastError;
        /// <summary>Runtime close-up root spawned by the Planet Forge binder, or null when swapped out.</summary>
        public static GameObject CloseUpRoot;
        /// <summary>Rolling Burst collision patches for the active close-up planet (the only planet physics), or null.</summary>
        public static DMI.Xenoarch.Planetary.PlanetaryLocalCollider LocalCollider;
        /// <summary>t770: how many SGT landscape chunks the active close-up has built (0 while not activated). Used by
        /// <see cref="SpaceArrivalGate"/> to hold FTL / sublight drop-outs until the moon is on screen.</summary>
        public static Func<int> CloseUpBuiltChunks;
        /// <summary>t778: flatten the close-up landscape into a landing pad. Args: world direction from the moon centre to the
        /// touchdown point, fully-flat radius (m), outer blend radius (m). Returns true when the landscape was rebuilt (the
        /// caller waits a couple of frames before sampling heights again). Null when no close-up is active.</summary>
        public static Func<Vector3, float, float, bool> EnsureLandingPad;
        /// <summary>Stage 1C: build the next CPU-side close-up asset (relief, ground layers, height, albedo) ahead of arrival,
        /// one per call. Returns true once everything is warm. Bound at boot; survives close-up swaps.</summary>
        public static Func<bool> PrewarmAssets;

        public static bool Ready => Create != null;

        public static void ClearSurfaceQuery()
        {
            SampleSurfaceRadius = null;
            PrepareSurfaceQuery = null;
            CloseUpRoot = null;
            LocalCollider = null;
            CloseUpBuiltChunks = null;
            EnsureLandingPad = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => ClearSurfaceQuery();
    }
}
