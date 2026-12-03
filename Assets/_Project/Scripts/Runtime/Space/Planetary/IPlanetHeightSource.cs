using System;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Planetary
{
    /// <summary>
    /// The single authoritative surface height function of a planet. The visual terrain and every collision patch must
    /// be built from it, so what the player sees is what they stand on. Directions are unit vectors in the
    /// <see cref="Frame"/>'s local space; radii are metres from the frame origin (planet centre), unit scale.
    /// </summary>
    public interface IPlanetHeightSource
    {
        /// <summary>True once the height data exists (e.g. after the terrain's first build).</summary>
        bool IsReady { get; }
        /// <summary>Planet frame: origin = centre, rotation = planet orientation. Moves with floating origin / alignment.</summary>
        Transform Frame { get; }
        string BodyId { get; }
        /// <summary>Undisplaced radius (m).</summary>
        double BaseRadius { get; }
        /// <summary>Largest possible displacement above the base radius (m).</summary>
        double MaxReliefMeters { get; }

        /// <summary>
        /// Schedules the authoritative surface radius for each direction. <paramref name="unitDirs"/> is read during the
        /// call. The handle may stay in flight across a frame boundary, but must be completed (then
        /// <paramref name="scratch"/> disposed) no later than <see cref="DataDisposing"/>.
        /// </summary>
        bool TryScheduleSurfaceRadii(NativeArray<double3> unitDirs, NativeArray<double> outRadius, out JobHandle handle, out IDisposable scratch);

        /// <summary>Synchronous single sample (m). Same function as <see cref="TryScheduleSurfaceRadii"/>.</summary>
        double SampleSurfaceRadius(double3 unitDir);
        /// <summary>Raised right before the provider rebuilds or releases the data scheduled jobs read (complete them here).</summary>
        event Action DataDisposing;
    }
}
