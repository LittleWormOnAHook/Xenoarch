using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Planetary
{
    /// <summary>
    /// Burst job that fills the visible slice of a planetary ring's debris field around the ship. Placement is a seeded
    /// lattice in ring-local space (hash of the cell index), so rocks stay fixed in the ring as the ship moves and nothing
    /// is stored or allocated per frame. Each rock goes into one of <c>variants</c> segments (mesh x material) of
    /// <see cref="Output"/>; the caller draws each segment with Graphics.RenderMeshInstanced. Visual only: no colliders.
    /// </summary>
    [BurstCompile]
    public struct PlanetRingDebrisJob : IJob
    {
        public float4x4 RingToWorld;
        public float3 Camera;        // ship in ring-local space
        public float Cell;           // lattice spacing (ring-local units)
        public float Range;          // visible radius (ring-local units)
        public float Thickness;      // ring-local units
        public float Clear;          // shrink-away radius around the ship (ring-local units)
        public float MinSize, MaxSize; // rock radius (ring-local units)
        public float Inner, Outer;   // ring radii (ring-local units)
        public float Occupancy;
        public float IceFraction;
        public uint Seed;
        public int Capacity;         // per-variant capacity
        public int MeshCount;        // rock meshes; variant = mesh * 2 + (ice ? 1 : 0)

        [ReadOnly] public NativeArray<float> Density;            // ring opacity profile, 0..1 over [Inner, Outer]
        public NativeArray<Matrix4x4> Output; // variants * Capacity
        public NativeArray<int> Counts;                          // per variant

        public void Execute()
        {
            int variants = MeshCount * 2;
            for (int v = 0; v < variants; v++) Counts[v] = 0;

            int i0 = (int)math.floor((Camera.x - Range) / Cell), i1 = (int)math.floor((Camera.x + Range) / Cell);
            int j0 = (int)math.floor((Camera.z - Range) / Cell), j1 = (int)math.floor((Camera.z + Range) / Cell);
            float fadeStart = Range * 0.62f;
            float span = math.max(1e-3f, Outer - Inner);
            int dens = Density.Length;

            for (int i = i0; i <= i1; i++)
            {
                for (int j = j0; j <= j1; j++)
                {
                    for (int slot = 0; slot < 2; slot++)
                    {
                        var rng = Unity.Mathematics.Random.CreateFromIndex(math.hash(new int3(i, j, slot)) ^ Seed);
                        float3 pos = new float3((i + rng.NextFloat()) * Cell, (rng.NextFloat() - 0.5f) * Thickness, (j + rng.NextFloat()) * Cell);
                        float r = math.sqrt(pos.x * pos.x + pos.z * pos.z);
                        float u = (r - Inner) / span;
                        float keep = rng.NextFloat();
                        float sizeT = rng.NextFloat();
                        float iceT = rng.NextFloat();
                        float3 euler = rng.NextFloat3(0f, 6.2831853f);
                        float3 squash = rng.NextFloat3(0.7f, 1.3f);
                        int meshIdx = rng.NextInt(0, MeshCount);
                        if (u <= 0f || u >= 1f) continue;
                        float d01 = Density[math.min(dens - 1, (int)(u * dens))];
                        // slot 1 is the sparse second rock of a cell
                        if (keep > Occupancy * d01 * (slot == 0 ? 1f : 0.45f)) continue;

                        float3 delta = pos - Camera;
                        float dist = math.length(delta);
                        if (dist > Range) continue;
                        float fade = 1f - math.smoothstep(fadeStart, Range, dist);
                        if (Clear > 0f) fade *= math.smoothstep(Clear * 0.5f, Clear, dist);
                        float size = math.lerp(MinSize, MaxSize, sizeT * sizeT * sizeT) * fade;
                        if (size < MinSize * 0.05f) continue;

                        int variant = meshIdx * 2 + (iceT < IceFraction ? 1 : 0);
                        int n = Counts[variant];
                        if (n >= Capacity) continue;
                        float4x4 local = float4x4.TRS(pos, quaternion.EulerXYZ(euler), squash * size);
                        Output[variant * Capacity + n] = math.mul(RingToWorld, local);
                        Counts[variant] = n + 1;
                    }
                }
            }
        }
    }
}