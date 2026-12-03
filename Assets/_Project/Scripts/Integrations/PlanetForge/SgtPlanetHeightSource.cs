using System;
using DMI.Xenoarch.Planetary;
using SpaceGraphicsToolkit.Landscape;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Integrations.PlanetForge
{
    /// <summary>
    /// Authoritative height function for any SGT / Planet Forge sphere. It does not re-implement SGT's maths: it calls
    /// the landscape's public <c>SchedulePoints</c>, which runs the exact Burst jobs SGT uses for every visual vertex
    /// (sphere PointJob, HeightTex BaseJob, then every biome / feature's ScheduleCpu displacement). Collision and visuals
    /// therefore sample one function; the only difference left is where each mesh puts its vertices (linear
    /// interpolation between samples). Does not modify Assets/Plugins/CW.
    /// </summary>
    public sealed class SgtPlanetHeightSource : MonoBehaviour, IPlanetHeightSource
    {
        public SgtSphereLandscape landscape;
        public string bodyId;
        [Tooltip("Displacement added by biome layers above HeightRange/2 (m).")]
        public float extraReliefMeters;

        public bool IsReady => landscape != null && landscape.isActiveAndEnabled && landscape.IsActivated;

        /// <summary>Raised from SGT's own Dispose (rebuild or disable), before any landscape / feature data is released.</summary>
        public event Action DataDisposing;
        SgtLandscape _hooked;

        void OnEnable() => Hook();
        void Start() => Hook();
        void OnDestroy() { if (_hooked != null) _hooked.OnDispose -= RaiseDisposing; _hooked = null; }

        void Hook()
        {
            if (_hooked == landscape) return;
            if (_hooked != null) _hooked.OnDispose -= RaiseDisposing;
            _hooked = landscape;
            if (_hooked != null) _hooked.OnDispose += RaiseDisposing;
        }

        void RaiseDisposing()
        {
            try { DataDisposing?.Invoke(); }
            catch (Exception e) { Debug.LogWarning("[Planetary] DataDisposing handler: " + e.Message); }
        }
        public Transform Frame => landscape != null ? landscape.transform : transform;
        public string BodyId => bodyId;
        public double BaseRadius => landscape != null ? landscape.Radius : 0.0;
        public double MaxReliefMeters => landscape != null
            ? math.abs(landscape.HeightRange) * math.max(landscape.HeightMidpoint, 1f - landscape.HeightMidpoint) + extraReliefMeters
            : extraReliefMeters;

        public bool TryScheduleSurfaceRadii(NativeArray<double3> unitDirs, NativeArray<double> outRadius, out JobHandle handle, out IDisposable scratch)
        {
            handle = default;
            scratch = null;
            if (!IsReady || !unitDirs.IsCreated || unitDirs.Length == 0) return false;
            Hook();
            int n = unitDirs.Length;
            var points = new NativeList<double3>(n, Allocator.TempJob);
            SgtLandscape.PendingPoints pending = null;
            try
            {
                points.ResizeUninitialized(n);
                new ScaleJob { Dirs = unitDirs, Radius = landscape.Radius, Points = points.AsArray() }.Run(n);
                // Copies the points synchronously, then schedules SGT's own point / base / feature jobs.
                pending = landscape.SchedulePoints(points);
            }
            catch (Exception e)
            {
                if (pending != null) { pending.Handle.Complete(); pending.Dispose(); }
                Debug.LogWarning("[Planetary] SGT height schedule failed: " + e.Message);
                return false;
            }
            finally
            {
                points.Dispose();
            }

            handle = new RadiusJob
            {
                Points = pending.Points, Directions = pending.Directions, Heights = pending.Heights, Radius = outRadius
            }.Schedule(n, 256, pending.Handle);
            scratch = new Scratch(pending, handle);
            return true;
        }

        /// <summary>
        /// Stage 1C: many authoritative samples in ONE SGT schedule + one completion (instead of one GetLocalPoint per
        /// point, each allocating its own PendingPoints and completing synchronously). Blocks only for this batch.
        /// </summary>
        public bool SampleSurfaceRadii(NativeArray<double3> unitDirs, NativeArray<double> outRadius)
        {
            Hook();
            if (!TryScheduleSurfaceRadii(unitDirs, outRadius, out var handle, out var scratch)) return false;
            handle.Complete();
            scratch?.Dispose();
            return true;
        }

        public double SampleSurfaceRadius(double3 unitDir)
        {
            if (landscape == null) return 0.0;
            if (!IsReady) return landscape.Radius;
            try
            {
                var p = landscape.GetLocalPoint(math.normalizesafe(unitDir, new double3(0, 1, 0)) * landscape.Radius);
                double r = math.length(p);
                return r > 1.0 ? r : landscape.Radius;
            }
            catch (Exception)
            {
                return landscape.Radius;
            }
        }

        [BurstCompile]
        struct ScaleJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<double3> Dirs;
            public double Radius;
            [WriteOnly] public NativeArray<double3> Points;
            public void Execute(int i) => Points[i] = Dirs[i] * Radius;
        }

        [BurstCompile]
        struct RadiusJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<double3> Points;
            [ReadOnly] public NativeArray<double3> Directions;
            [ReadOnly] public NativeArray<double> Heights;
            [WriteOnly] public NativeArray<double> Radius;
            // Same expression as SgtLandscape.PendingPoints.GetPosition: Points + Directions * Heights.
            public void Execute(int i) => Radius[i] = math.length(Points[i] + Directions[i] * Heights[i]);
        }

        sealed class Scratch : IDisposable
        {
            SgtLandscape.PendingPoints _pending;
            JobHandle _handle;
            public Scratch(SgtLandscape.PendingPoints pending, JobHandle handle) { _pending = pending; _handle = handle; }
            public void Dispose()
            {
                if (_pending == null) return;
                _handle.Complete();
                _pending.Handle.Complete();
                _pending.Dispose();
                _pending = null;
            }
        }
    }
}
