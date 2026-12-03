using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Planetary
{
    /// <summary>Burst jobs that turn authoritative surface radii into one tangent-plane collision patch.</summary>
    public static class PlanetaryCollisionJobs
    {
        /// <summary>Unit directions of a (n+1)x(n+1) grid on the tangent plane at <see cref="Centre"/>, offset by
        /// (<see cref="OffsetA"/>, <see cref="OffsetB"/>) metres in that plane. With a shared Centre (the collider's lattice
        /// origin) and cell-multiple offsets, overlapping patches sample exactly the same directions.</summary>
        [BurstCompile]
        public struct BuildDirectionsJob : IJobParallelFor
        {
            public double3 Centre, TangentA, TangentB;
            public double BaseRadius, HalfSize, Cell;
            public double OffsetA, OffsetB;
            public int VertsPerEdge;
            [WriteOnly] public NativeArray<double3> Directions;

            public void Execute(int i)
            {
                int ix = i % VertsPerEdge;
                int iy = i / VertsPerEdge;
                double x = OffsetA - HalfSize + ix * Cell;
                double y = OffsetB - HalfSize + iy * Cell;
                Directions[i] = math.normalize(Centre * BaseRadius + TangentA * x + TangentB * y);
            }
        }

        /// <summary>Patch-local vertices (relative to Centre * BaseRadius) and per-vertex cutout flags.</summary>
        [BurstCompile]
        public struct BuildVerticesJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<double3> Directions;
            [ReadOnly] public NativeArray<double> Radii;
            [ReadOnly] public NativeArray<double4> CutoutCones;
            public int CutoutCount;
            public double3 Origin;
            [WriteOnly] public NativeArray<float3> Vertices;
            [WriteOnly] public NativeArray<byte> Cut;

            public void Execute(int i)
            {
                var d = Directions[i];
                Vertices[i] = (float3)(d * Radii[i] - Origin);
                byte cut = 0;
                for (int k = 0; k < CutoutCount; k++)
                {
                    var c = CutoutCones[k];
                    if (math.dot(d, c.xyz) >= c.w) { cut = 1; break; }
                }
                Cut[i] = cut;
            }
        }

        /// <summary>Outward-facing triangle list (cells touching a cutout are skipped) and the patch bounds.</summary>
        [BurstCompile]
        public struct BuildIndicesJob : IJob
        {
            public int Cells;
            [ReadOnly] public NativeArray<byte> Cut;
            [ReadOnly] public NativeArray<float3> Vertices;
            [WriteOnly] public NativeArray<int> Indices;
            public NativeArray<int> Count;
            public NativeArray<float3> Bounds;

            public void Execute()
            {
                int n1 = Cells + 1;
                int w = 0;
                for (int iy = 0; iy < Cells; iy++)
                {
                    for (int ix = 0; ix < Cells; ix++)
                    {
                        int a = iy * n1 + ix, b = a + 1, c = a + n1, d = c + 1;
                        // Unity front face = cross(b - a, c - a); with cross(TangentA, TangentB) = Centre both face outward.
                        if ((Cut[a] | Cut[b] | Cut[c]) == 0) { Indices[w++] = a; Indices[w++] = b; Indices[w++] = c; }
                        if ((Cut[b] | Cut[d] | Cut[c]) == 0) { Indices[w++] = b; Indices[w++] = d; Indices[w++] = c; }
                    }
                }
                Count[0] = w;
                float3 mn = new float3(float.MaxValue), mx = new float3(float.MinValue);
                for (int i = 0; i < Vertices.Length; i++) { mn = math.min(mn, Vertices[i]); mx = math.max(mx, Vertices[i]); }
                Bounds[0] = mn;
                Bounds[1] = mx;
            }
        }

        /// <summary>
        /// Off-thread PhysX cook. Not Burst-compiled: Physics.BakeMesh is a managed engine call (Burst cannot compile it),
        /// but it is documented thread-safe from the job system once the mesh data was written on the main thread.
        /// </summary>
        public struct BakeMeshJob : IJob
        {
            public EntityId Mesh;
            public MeshColliderCookingOptions Options;
            public NativeArray<long> ElapsedTicks;

            public void Execute()
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                Physics.BakeMesh(Mesh, false, Options);
                ElapsedTicks[0] = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            }
        }
    }
}
