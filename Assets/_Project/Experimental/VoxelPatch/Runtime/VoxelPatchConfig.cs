using System;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Phase 0 settings for one experimental voxel patch (approved 8 Dec 2026, t1302u). Patch-local frame: +Y up, origin at
    /// the patch's minimum corner. No planetary integration in Phase 0: the ground is an analytic stand-in height field.
    /// </summary>
    [Serializable]
    public class VoxelPatchConfig
    {
        [Tooltip("Voxel edge length in metres (approved: 0.25 m).")]
        [Min(0.05f)] public float voxelSize = 0.25f;

        [Tooltip("Patch size in metres: X, vertical (Y), Z. Approved: 32 x 16 x 32 (32 x 32 m footprint, 16 m deep).")]
        public Vector3 sizeMeters = new Vector3(32f, 16f, 32f);

        [Tooltip("Cells per chunk edge (Digger SizeOfMesh). 32 cells x 0.25 m = 8 m chunks. Digger's jobs need cubic chunks.")]
        [Range(8, 64)] public int chunkCells = 32;

        [Tooltip("Marching-cubes output buffers (Digger PolyOut, fixed 65,536 vertices = 8 MiB each). Chunks beyond this " +
                 "count in one batch are meshed in further waves.")]
        [Range(1, 16)] public int meshBuffers = 4;

        [Tooltip("Most chunks one batch may touch. Strokes are batched until this is reached.")]
        [Range(1, 32)] public int maxChunksPerBatch = 8;

        [Header("Stand-in height function (Phase 1 swaps in the SGT height source)")]
        public float baseHeight = 10f;
        public float largeAmplitude = 0.8f;
        public float largeFrequency = 0.045f;
        public float smallAmplitude = 0.12f;
        public float smallFrequency = 0.35f;
        public float2 noiseOffset = new float2(137.2f, 58.9f);

        [Header("Procedural geology (Phase 2, experimental; see VoxelPatchGeology)")]
        [Tooltip("Write a geology class (regolith, sediment, basalt, iron ore; 0 = spoil) into every voxel's texture bits at generation. Stored data only: digging is unchanged.")]
        public bool geology = true;
        public uint geologySeed = VoxelPatchGeology.DefaultSeed;
        [Tooltip("Tests and benches only: give every solid voxel this geology class (0 = the real geology).")]
        public int forceGeologyClass;
        /// <summary>Planet-space position (double) of the patch-local origin. Not serialised; the dig field sets it per site.</summary>
        [NonSerialized] public double3 planetOrigin;

        [Header("Edit guard (keeps the patch closed; applies to every stroke from any caller)")]
        [Tooltip("Solid floor in metres above the patch bottom that dig strokes can never reach. Without it a deep shaft opens the bottom of the volume " +
                 "(marching cubes makes no closing face at the array edge) and the ground has no floor. 0 = off.")]
        [Min(0f)] public float solidFloorMeters = 1.5f;

        [Tooltip("Dig strokes keep this far (metres) from the four sides of the patch so the side walls are never opened. 0 = off.")]
        [Min(0f)] public float edgeWallMeters = 1.0f;

        [Header("Collider")]
        public MeshColliderCookingOptions cookingOptions =
            MeshColliderCookingOptions.CookForFasterSimulation | MeshColliderCookingOptions.UseFastMidphase |
            MeshColliderCookingOptions.WeldColocatedVertices | MeshColliderCookingOptions.EnableMeshCleaning;

        public int3 CellCount => new int3(
            Mathf.CeilToInt(sizeMeters.x / voxelSize),
            Mathf.CeilToInt(sizeMeters.y / voxelSize),
            Mathf.CeilToInt(sizeMeters.z / voxelSize));

        public int3 ChunkCount
        {
            get
            {
                var c = CellCount;
                return new int3((c.x + chunkCells - 1) / chunkCells, (c.y + chunkCells - 1) / chunkCells, (c.z + chunkCells - 1) / chunkCells);
            }
        }

        /// <summary>Digger SizeVox: voxels per chunk edge (cells + shared edge + one extra for normals).</summary>
        public int SizeVox => chunkCells + 2;

        public float ChunkMeters => chunkCells * voxelSize;

        public float HeightAt(float x, float z) => VoxelPatchHeight.Evaluate(new float2(x, z), Params);

        public VoxelPatchHeight.Parameters Params => new VoxelPatchHeight.Parameters
        {
            baseHeight = baseHeight, largeAmplitude = largeAmplitude, largeFrequency = largeFrequency,
            smallAmplitude = smallAmplitude, smallFrequency = smallFrequency, offset = noiseOffset
        };
    }
}
