using Digger.Modules.Core.Sources;
using Digger.Modules.Core.Sources.Jobs;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>Which held tool is shaping the dig stroke (experimental dig field, read-only view of the player's equipped tool).</summary>
    public enum VoxelToolKind : byte { FreeBrush, Excavator, FineFocus, Brush, Burster, NoDig }

    /// <summary>
    /// Per-tool dig profile (Phase 3, 10 Dec 2026). <see cref="power"/> scales the player's strength setting (the player still adjusts only size and
    /// strength), <see cref="rating"/> is the hardness the tool cuts at full speed (DigToolSpec.maxHardness), <see cref="maxRadius"/> limits the
    /// head size. Rating 0 = no hardness limit (the old behaviour).
    /// </summary>
    public struct VoxelToolProfile
    {
        public VoxelToolKind kind;
        public string label;
        public float power, rating, maxRadius;
        public bool Digs => kind != VoxelToolKind.NoDig;

        public static VoxelToolProfile NoDig(string label) => new VoxelToolProfile { kind = VoxelToolKind.NoDig, label = label, power = 0f, rating = 0f, maxRadius = 0f };
        public static VoxelToolProfile Free(float rating) => new VoxelToolProfile { kind = VoxelToolKind.FreeBrush, label = "free-dig brush", power = 1f, rating = rating, maxRadius = float.MaxValue };

        /// <summary>Tool strength: sqrt of its removal relative to the shovel (the reference tool, 1), capped at 1. Shovel 1, burster 1, fine focus 0.27, brush 0.13.</summary>
        public static float PowerFor(float removal, float shovelRemoval) => shovelRemoval <= 0f ? 1f : math.min(1f, math.sqrt(math.max(0f, removal) / shovelRemoval));

        /// <summary>Head size limit (m): the excavator keeps the full free-dig range, the burster is narrow, the fine tools are small.</summary>
        public static float MaxRadiusFor(VoxelToolKind k) => k == VoxelToolKind.Burster ? 0.6f : k == VoxelToolKind.Brush ? 0.8f : k == VoxelToolKind.FineFocus ? 0.3f : float.MaxValue;
    }

    public static class VoxelPatchHardness
    {
        /// <summary>Per-stroke cap multiplier for a tool one hardness level below the voxel (divided by the square of the deficit for more).</summary>
        public const float ResistBase = 0.04f;

        /// <summary>Share of a stroke's normal removal scale a voxel of <paramref name="hardness"/> still gives to a tool rated <paramref name="rating"/>.
        /// 1 = unlimited (tool rating at or above the voxel's hardness, or no rating).</summary>
        public static float Resist(float hardness, float rating)
        {
            if (rating <= 0f || rating >= hardness) return 1f;
            float d = hardness - rating;
            return ResistBase / (d * d);
        }

        /// <summary>Most the SDF value of one voxel (m) may rise in one stroke: voxel size x min(stroke intensity, 1) x <see cref="Resist"/>.</summary>
        public static float CapMeters(float voxelSize, float intensity, float hardness, float rating)
        {
            float r = Resist(hardness, rating);
            return r >= 1f ? float.MaxValue : voxelSize * math.min(intensity, 1f) * r;
        }
    }

    /// <summary>
    /// Phase 3 edit step. Runs Digger's own VoxelModificationJob per voxel, then (dig) limits how much THAT voxel may be removed in this stroke by its
    /// class hardness against the tool's rating: a per-voxel cap, not a strength multiplier, so at a hard/soft boundary the soft part goes and a hard
    /// ledge stays. (add) ground added over air becomes class 0 (spoil), not the old voxel's class. Used only for add strokes and rated dig strokes;
    /// unrated digs run the plain job.
    /// </summary>
    [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Fast, OptimizeFor = OptimizeFor.Performance)]
    public struct HardnessDigJob : IJobParallelFor
    {
        public VoxelModificationJob Inner;
        /// <summary>Tool hardness rating; 0 = no limit.</summary>
        public float Rating;
        public float VoxelSize;
        public float Intensity;
        /// <summary>Voxel index range [Lo, Hi) of the x-slab the stroke can reach; voxels beyond it change nothing and are skipped.</summary>
        public int Lo, Hi;

        public void Execute(int index)
        {
            if (index < Lo || index >= Hi) return;
            var before = Inner.Voxels[index];
            Inner.Execute(index);
            var after = Inner.Voxels[index];
            if (Inner.Action == ActionType.Add)
            {
                if (before.Value > 0f && after.Value < 0f) { after.FirstTextureIndex = (uint)VoxelPatchGeology.Spoil; Inner.Voxels[index] = after; }
                return;
            }
            float rise = after.Value - before.Value;
            if (rise <= 0f || Rating <= 0f) return;
            float cap = VoxelPatchHardness.CapMeters(VoxelSize, Intensity, VoxelPatchGeology.HardnessOf((int)before.FirstTextureIndex), Rating);
            if (rise > cap) { after.SetValue(before.Value + cap, VoxelSize); Inner.Voxels[index] = after; }
        }
    }
}
