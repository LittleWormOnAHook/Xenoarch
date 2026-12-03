using System;
using UnityEngine;

namespace DMI.Xenoarch.Planetary
{
    /// <summary>
    /// Tuning for the rolling local collision patches (<see cref="PlanetaryLocalCollider"/>). One instance per planet;
    /// the defaults suit a walking player, a rover and a landing ship on a 60 km moon.
    /// </summary>
    [Serializable]
    public sealed class PlanetaryCollisionSettings
    {
        [Tooltip("Edge length of one rolling collision patch (m).")]
        [Min(16f)] public float patchSizeMeters = 128f;

        [Tooltip("Cells per patch edge. 128 = 129x129 = 16641 vertices / 32768 triangles (1 m spacing at 128 m). t863u: 2 m cells could not follow the sub-2 m relief the visual mesh shows (small crater rims, bumps); generation and the PhysX cook run off the main thread, so the finer grid costs worker time, not frame time.")]
        [Range(8, 254)] public int gridResolution = 128;

        [Tooltip("A new patch is generated when the predicted anchor point is this far (m, along the surface) from the active patch centre.")]
        [Min(1f)] public float recenterDistanceMeters = 20f;

        [Tooltip("The patch centre leads the anchor by its velocity x this (s), so a descending ship or a fast rover always has ground ready ahead of it.")]
        [Range(0f, 3f)] public float predictiveLeadSeconds = 0.35f;

        [Tooltip("Largest lead as a share of the patch half-size, so a very fast anchor never leaves its own patch.")]
        [Range(0f, 0.9f)] public float maxLeadFraction = 0.5f;

        [Tooltip("Patches stay off while the anchor is higher than this above the highest possible ground (base radius + max relief), m.")]
        [Min(0f)] public float enableThresholdAglMeters = 1500f;

        [Tooltip("Stage 1C: the recenter distance grows by the anchor's surface speed x this (s), capped at 45% of the patch half-size, so a fast ship / rover rebuilds less often while the lead keeps ground ahead of it.")]
        [Range(0f, 3f)] public float recenterSpeedSeconds = 0.6f;

        [Tooltip("Stage 1C time-to-touchdown gate: below the enable threshold, a moving anchor only gets (re)built patches when it is within max(this, descent rate x touchdownLeadSeconds) of the highest possible ground (m).")]
        [Min(0f)] public float minActiveAglMeters = 150f;

        [Tooltip("Stage 1C time-to-touchdown gate: seconds of descent the patch must be ready ahead of.")]
        [Range(1f, 30f)] public float touchdownLeadSeconds = 8f;

        [Tooltip("Emergency safeguard only: lift the player if their feet are this far below the authoritative surface (m) and they are not inside an excavation cutout.")]
        [Min(0.5f)] public float emergencyClampDepthMeters = 3f;

        [Tooltip("PhysX cooking options. Bake and collider must use the same options so the off-thread bake is reused on assignment.")]
        public MeshColliderCookingOptions cookingOptions =
            MeshColliderCookingOptions.CookForFasterSimulation | MeshColliderCookingOptions.UseFastMidphase;

        public int VertsPerEdge => gridResolution + 1;
        public int VertexCount => VertsPerEdge * VertsPerEdge;
        public int MaxIndexCount => gridResolution * gridResolution * 6;

        public void Sanitize()
        {
            patchSizeMeters = Mathf.Max(16f, patchSizeMeters);
            gridResolution = Mathf.Clamp(gridResolution, 8, 254);
            recenterDistanceMeters = Mathf.Clamp(recenterDistanceMeters, 1f, patchSizeMeters * 0.45f);
            predictiveLeadSeconds = Mathf.Clamp(predictiveLeadSeconds, 0f, 3f);
            maxLeadFraction = Mathf.Clamp(maxLeadFraction, 0f, 0.9f);
            enableThresholdAglMeters = Mathf.Max(0f, enableThresholdAglMeters);
            emergencyClampDepthMeters = Mathf.Max(0.5f, emergencyClampDepthMeters);
            recenterSpeedSeconds = Mathf.Clamp(recenterSpeedSeconds, 0f, 3f);
            minActiveAglMeters = Mathf.Max(0f, minActiveAglMeters);
            touchdownLeadSeconds = Mathf.Clamp(touchdownLeadSeconds, 1f, 30f);
        }

        public PlanetaryCollisionSettings Clone() => (PlanetaryCollisionSettings)MemberwiseClone();
    }
}
