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
        /// <summary>Hardness window (0 = no limit): the tool only affects voxels whose class hardness is at least hardMin and at most hardMax.</summary>
        public float hardMin, hardMax;
        /// <summary>The tool asset's strokes per second in the main game (energy and heat are spent at that rate, not at the moon's faster stroke rate).</summary>
        public float rate;
        public bool Digs => kind != VoxelToolKind.NoDig;

        public static VoxelToolProfile NoDig(string label) => new VoxelToolProfile { kind = VoxelToolKind.NoDig, label = label, power = 0f, rating = 0f, maxRadius = 0f };
        /// <summary>The empty-hand free dig is the Sonic Excavator's feel (same power scale and head limit), with the debug rating.</summary>
        public static VoxelToolProfile Free(float rating) { var t = TuningFor(VoxelToolKind.Excavator); return new VoxelToolProfile { kind = VoxelToolKind.FreeBrush, label = "free-dig brush", power = t.powerScale, rating = rating, maxRadius = t.maxRadius }; }

        /// <summary>Tool strength: sqrt of its removal relative to the shovel (the reference tool, 1), capped at 1. Shovel 1, burster 1, fine focus 0.27, brush 0.13.</summary>
        public static float PowerFor(float removal, float shovelRemoval) => shovelRemoval <= 0f ? 1f : math.min(1f, math.sqrt(math.max(0f, removal) / shovelRemoval));

        /// <summary>Head size limit (m): the excavator keeps the full free-dig range, the burster is narrow, the fine tools are small.</summary>
        public static float MaxRadiusFor(VoxelToolKind k) => TuningFor(k).maxRadius;

        /// <summary>Per-tool tuning on top of the DigTool_* asset numbers (rating and base power still come from the asset, so the main game's Power setting and Mk levels carry through).</summary>
        public readonly struct Tuning
        {
            public readonly float powerScale, maxRadius, hardMin, hardMax;
            /// <summary>Effects (VoxelPatchToolFx): chunk count multiplier (0 = dust only), line fans instead of the chisel head and beam, and the effect size relative to the dig head.</summary>
            public readonly float chunkScale, fxRadius; public readonly bool fanBeam;
            public Tuning(float powerScale, float maxRadius, float hardMin = 0f, float hardMax = 0f, float chunkScale = 1f, bool fanBeam = false, float fxRadius = 0.45f)
            { this.powerScale = powerScale; this.maxRadius = maxRadius; this.hardMin = hardMin; this.hardMax = hardMax; this.chunkScale = chunkScale; this.fanBeam = fanBeam; this.fxRadius = fxRadius; }
        }

        /// <summary>The one table to tune the four dig tools (10 Dec 2026). Excavator: digs anything, weaker than before (x0.4 power, head up to 1.5 m); hard rock still costs effort through its rating (2).
        /// Fine Focus: unchanged (it was approved). Brush: soft only (class hardness 2 or less: spoil, regolith, sediment; nothing on basalt or ore). Burster: hard only (class hardness 3 or more),
        /// slightly weaker than the excavator (x0.32) and a narrower head (up to 0.6 m).</summary>
        public static Tuning TuningFor(VoxelToolKind k)
        {
            switch (k)
            {
                case VoxelToolKind.Excavator: return new Tuning(0.4f, 1.5f);
                case VoxelToolKind.FreeBrush: return new Tuning(0.4f, 1.5f);
                case VoxelToolKind.FineFocus: return new Tuning(1f, 0.3f);
                case VoxelToolKind.Brush: return new Tuning(1f, 0.8f, 0f, 2f, 0f, true);
                case VoxelToolKind.Burster: return new Tuning(0.32f, 0.6f, 3f, 0f, 1f, true);
                default: return new Tuning(1f, float.MaxValue);
            }
        }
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
        /// <summary>Hardness window of the tool (0 = no limit): voxels outside [HardMin, HardMax] are left untouched.</summary>
        public float HardMin, HardMax;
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
                // Refill only: the original height for this column is the same sampled height used to seed the patch.
                // Preserve existing material above that surface, but never add more there.
                int x = index / Inner.SizeVox2;
                int y = (index / Inner.SizeVox) % Inner.SizeVox;
                int z = index % Inner.SizeVox;
                float ground = Inner.Heights[Utils.XYZToHeightIndex(new int3(x, 0, z), Inner.SizeVox)];
                float original = Inner.ChunkAltitude + y * VoxelSize - ground;
                float limit = math.min(before.Value, original);
                if (after.Value < limit) after.SetValue(limit, VoxelSize);
                if (before.Value > 0f && after.Value < 0f) { after.FirstTextureIndex = (uint)VoxelPatchGeology.Spoil; Inner.Voxels[index] = after; }
                else Inner.Voxels[index] = after;
                return;
            }
            float rise = after.Value - before.Value;
            if (rise <= 0f) return;
            int hardness = VoxelPatchGeology.HardnessOf((int)before.FirstTextureIndex);
            if ((HardMin > 0f && hardness < HardMin) || (HardMax > 0f && hardness > HardMax)) { Inner.Voxels[index] = before; return; }
            if (Rating <= 0f) return;
            float cap = VoxelPatchHardness.CapMeters(VoxelSize, Intensity, hardness, Rating);
            if (rise > cap) { after.SetValue(before.Value + cap, VoxelSize); Inner.Voxels[index] = after; }
        }
    }
}
