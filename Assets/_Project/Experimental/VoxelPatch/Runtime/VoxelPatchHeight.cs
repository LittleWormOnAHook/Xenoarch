using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Stand-in surface for Phase 0: a smooth analytic height field in patch-local metres. It plays the role the SGT
    /// height source (SgtPlanetHeightSource) will play in Phase 1, so the voxel code never depends on Unity Terrain.
    /// </summary>
    public static class VoxelPatchHeight
    {
        public struct Parameters
        {
            public float baseHeight, largeAmplitude, largeFrequency, smallAmplitude, smallFrequency;
            public float2 offset;
        }

        public static float Evaluate(float2 xz, in Parameters p)
        {
            var q = xz + p.offset;
            return p.baseHeight
                   + p.largeAmplitude * noise.snoise(q * p.largeFrequency)
                   + p.smallAmplitude * noise.snoise(q * p.smallFrequency + 17.3f);
        }
    }

    /// <summary>
    /// Fills one chunk column's Digger-layout height and normal arrays ((SizeVox+2)^2, index (x+1)*(SizeVox+2)+z+1,
    /// x and z from -1 to SizeVox) with the stand-in height field. One array pair is shared by every chunk in the column.
    /// </summary>
    [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Fast, OptimizeFor = OptimizeFor.Performance)]
    public struct ColumnHeightJob : IJobParallelFor
    {
        public int SizeVox;
        public int2 ColumnVoxelOrigin;
        public float VoxelSize;
        public VoxelPatchHeight.Parameters Params;
        [WriteOnly] public NativeArray<float> Heights;
        [WriteOnly] public NativeArray<float3> Normals;

        public void Execute(int index)
        {
            int w = SizeVox + 2;
            int ix = index / w - 1;
            int iz = index % w - 1;
            var xz = new float2(ColumnVoxelOrigin.x + ix, ColumnVoxelOrigin.y + iz) * VoxelSize;
            float h = VoxelPatchHeight.Evaluate(xz, Params);
            float e = VoxelSize * 0.5f;
            float hx = VoxelPatchHeight.Evaluate(xz + new float2(e, 0f), Params) - VoxelPatchHeight.Evaluate(xz - new float2(e, 0f), Params);
            float hz = VoxelPatchHeight.Evaluate(xz + new float2(0f, e), Params) - VoxelPatchHeight.Evaluate(xz - new float2(0f, e), Params);
            Heights[index] = h;
            Normals[index] = math.normalize(new float3(-hx, 2f * e, -hz));
        }
    }
}
