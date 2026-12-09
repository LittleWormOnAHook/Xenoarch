using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// How a voxel patch is seated into a planet's own ground (Phase 1, Tony's Moon copy). Pure maths, shared by the moon site
    /// (Experimental/VoxelPatch/Moon) and the edit-mode regression, so the checks test exactly what the scene uses.
    /// <para>The planet's ground under the patch is sunk below the patch's solid floor (an SGT flatten feature driven by
    /// <see cref="SinkMask"/>), so it can never show through a dug hole or catch the player. Near the four sides the two surfaces
    /// CROSS instead of meeting edge to edge: the voxel ground is tucked a little below the natural surface at the patch edge
    /// (<see cref="TuckOffset"/>) while the planet ground is still natural there, and the planet only starts sinking further in.
    /// The voxel edge (marching cubes makes no side face) is therefore always hidden under the planet surface: no lip, no gap,
    /// and the collision surfaces cross the same way, so walking on or off the patch is a few centimetres of step at most.</para>
    /// </summary>
    [Serializable]
    public struct VoxelPatchSiteShape
    {
        [Tooltip("Voxel ground is lowered by this much (m) at the very edge of the patch, so the planet's own surface covers the seam.")]
        public float edgeTuckMeters;
        [Tooltip("Width (m) over which the edge tuck fades back to the natural height.")]
        public float edgeTuckWidth;
        [Tooltip("The planet ground is untouched within this distance (m) of the patch edge...")]
        public float sinkOuterMeters;
        [Tooltip("...and fully sunk beyond this distance (m). Dig strokes are kept at least this far from the sides (edge wall).")]
        public float sinkInnerMeters;
        [Tooltip("The real-tool dig site is levelled flat within this radius (m) of its centre, so the game's flat cell grid matches the ground.")]
        public float siteFlatRadius;
        [Tooltip("Blend (m) from the levelled site back to the natural ground.")]
        public float siteBlendMeters;
        [Tooltip("Sunk planet ground sits this far (m) above the patch bottom, below the patch's solid floor.")]
        public float sinkAboveBottomMeters;

        public static VoxelPatchSiteShape Default => new VoxelPatchSiteShape
        {
            edgeTuckMeters = 0.2f, edgeTuckWidth = 1.25f, sinkOuterMeters = 1.0f, sinkInnerMeters = 3.0f,
            siteFlatRadius = 7f, siteBlendMeters = 3f, sinkAboveBottomMeters = 0.5f
        };
    }

    public static class VoxelPatchSiteShaping
    {
        /// <summary>Quintic smoothstep on 0..1 (same curve as the game's landing-pad mask).</summary>
        public static float Smooth01(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * t * (t * (t * 6f - 15f) + 10f);
        }

        /// <summary>Distance (m) from patch-local (x, z) to the nearest side of a sizeX x sizeZ footprint (negative outside).</summary>
        public static float EdgeDistance(float x, float z, float sizeX, float sizeZ) => Mathf.Min(Mathf.Min(x, sizeX - x), Mathf.Min(z, sizeZ - z));

        /// <summary>Height offset (m, 0 or negative) of the voxel ground at edge distance d.</summary>
        public static float TuckOffset(float d, in VoxelPatchSiteShape s) =>
            s.edgeTuckMeters <= 0f ? 0f : -s.edgeTuckMeters * (1f - Smooth01(d / Mathf.Max(0.01f, s.edgeTuckWidth)));

        /// <summary>0 = planet ground untouched, 1 = fully sunk, at edge distance d.</summary>
        public static float SinkMask(float d, in VoxelPatchSiteShape s) =>
            Smooth01((d - s.sinkOuterMeters) / Mathf.Max(0.01f, s.sinkInnerMeters - s.sinkOuterMeters));

        /// <summary>1 inside the levelled dig site, fading to 0 over the blend.</summary>
        public static float SiteWeight(float distToSiteCentre, in VoxelPatchSiteShape s) =>
            1f - Smooth01((distToSiteCentre - s.siteFlatRadius) / Mathf.Max(0.01f, s.siteBlendMeters));

        /// <summary>Grid size for a footprint sampled every <paramref name="spacing"/> metres (both ends included).</summary>
        public static int2 GridRes(Vector3 sizeMeters, float spacing) =>
            new int2(Mathf.RoundToInt(sizeMeters.x / spacing) + 1, Mathf.RoundToInt(sizeMeters.z / spacing) + 1);

        /// <summary>Mean of the natural heights inside the site's flat radius (cut and fill balance, like the landing pad).</summary>
        public static float SiteMeanHeight(float[] natural, int2 res, float spacing, Vector2 siteCentre, in VoxelPatchSiteShape s)
        {
            double sum = 0; int n = 0;
            for (int iz = 0; iz < res.y; iz++)
            for (int ix = 0; ix < res.x; ix++)
            {
                float dx = ix * spacing - siteCentre.x, dz = iz * spacing - siteCentre.y;
                if (dx * dx + dz * dz > s.siteFlatRadius * s.siteFlatRadius) continue;
                sum += natural[iz * res.x + ix]; n++;
            }
            return n > 0 ? (float)(sum / n) : natural[(res.y / 2) * res.x + res.x / 2];
        }

        /// <summary>
        /// Turns natural ground heights (metres, any reference, row-major iz * res.x + ix, patch-local x = ix * spacing) into
        /// patch-local surface heights: the dig site levelled at <paramref name="siteHeight"/>, which lands exactly on
        /// <paramref name="baseHeight"/> in the patch, plus the edge tuck. Results are clamped to [minLocal, maxLocal].
        /// Returns how many samples had to be clamped.
        /// </summary>
        public static int PatchHeights(float[] natural, int2 res, float spacing, Vector3 sizeMeters, Vector2 siteCentre, float siteHeight,
            float baseHeight, in VoxelPatchSiteShape s, float minLocal, float maxLocal, float[] result)
        {
            int clamped = 0;
            for (int iz = 0; iz < res.y; iz++)
            for (int ix = 0; ix < res.x; ix++)
            {
                int i = iz * res.x + ix;
                float x = ix * spacing, z = iz * spacing;
                float w = SiteWeight(Vector2.Distance(new Vector2(x, z), siteCentre), s);
                float h = Mathf.Lerp(natural[i], siteHeight, w);
                float local = baseHeight + (h - siteHeight) + TuckOffset(EdgeDistance(x, z, sizeMeters.x, sizeMeters.z), s);
                if (local < minLocal) { local = minLocal; clamped++; }
                else if (local > maxLocal) { local = maxLocal; clamped++; }
                result[i] = local;
            }
            return clamped;
        }

        /// <summary>R8 sink mask covering exactly the patch footprint (texel centres), 255 = fully sunk.</summary>
        public static byte[] SinkMaskPixels(int size, Vector3 sizeMeters, in VoxelPatchSiteShape s)
        {
            var px = new byte[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float mx = (x + 0.5f) / size * sizeMeters.x, mz = (y + 0.5f) / size * sizeMeters.z;
                px[y * size + x] = (byte)Mathf.RoundToInt(SinkMask(EdgeDistance(mx, mz, sizeMeters.x, sizeMeters.z), s) * 255f);
            }
            return px;
        }
    }

    /// <summary>
    /// Fills one chunk column's Digger-layout height and normal arrays from a sampled height grid (patch-local metres, row-major
    /// iz * GridRes.x + ix, sample (ix, iz) at (ix, iz) * Spacing). Bilinear, clamped at the grid edge. Same layout and normal
    /// estimate as <see cref="ColumnHeightJob"/>, which stays the analytic path (Phase 0 bench hash unchanged).
    /// </summary>
    [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Fast, OptimizeFor = OptimizeFor.Performance)]
    public struct GridColumnHeightJob : IJobParallelFor
    {
        public int SizeVox;
        public int2 ColumnVoxelOrigin;
        public float VoxelSize;
        [ReadOnly] public NativeArray<float> Grid;
        public int2 GridRes;
        public float Spacing;
        [WriteOnly] public NativeArray<float> Heights;
        [WriteOnly] public NativeArray<float3> Normals;

        public static float Sample(NativeArray<float> grid, int2 res, float spacing, float2 xz)
        {
            float2 g = math.clamp(xz / spacing, 0f, (float2)(res - 1));
            int2 i0 = math.min((int2)math.floor(g), res - 2);
            i0 = math.max(i0, 0);
            float2 f = g - i0;
            float a = grid[i0.y * res.x + i0.x], b = grid[i0.y * res.x + i0.x + 1];
            float c = grid[(i0.y + 1) * res.x + i0.x], d = grid[(i0.y + 1) * res.x + i0.x + 1];
            return math.lerp(math.lerp(a, b, f.x), math.lerp(c, d, f.x), f.y);
        }

        public void Execute(int index)
        {
            int w = SizeVox + 2;
            int ix = index / w - 1;
            int iz = index % w - 1;
            var xz = new float2(ColumnVoxelOrigin.x + ix, ColumnVoxelOrigin.y + iz) * VoxelSize;
            float h = Sample(Grid, GridRes, Spacing, xz);
            float e = VoxelSize * 0.5f;
            float hx = Sample(Grid, GridRes, Spacing, xz + new float2(e, 0f)) - Sample(Grid, GridRes, Spacing, xz - new float2(e, 0f));
            float hz = Sample(Grid, GridRes, Spacing, xz + new float2(0f, e)) - Sample(Grid, GridRes, Spacing, xz - new float2(0f, e));
            Heights[index] = h;
            Normals[index] = math.normalize(new float3(-hx, 2f * e, -hz));
        }
    }
}
