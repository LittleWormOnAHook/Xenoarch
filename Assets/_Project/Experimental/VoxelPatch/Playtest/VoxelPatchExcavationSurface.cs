using Digger.Modules.Core.Sources;
using DMI.Xenoarch.Excavation;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Playtest
{
    /// <summary>
    /// Adapter: the game's own excavation tools (shovel / sonic excavator, burster, brush ...) -> the experimental voxel patch.
    /// A production <see cref="ExcavationSite"/> finds this component in its scene (it looks for any IExcavationSurface), keeps its
    /// own cell grid as the authority on what a tool may remove, and mirrors every accepted stroke here, exactly as it does for
    /// DiggerExcavationSurface on a real terrain. Reads production types only; no production file is changed.
    /// </summary>
    public sealed class VoxelPatchExcavationSurface : MonoBehaviour, IExcavationSurface
    {
        VoxelPatch _patch;
        public long StrokesApplied { get; private set; }
        public long StrokesRefused { get; private set; }
        /// <summary>Strokes that were applied smaller than requested because they ran into the buffer ring, floor or side wall.</summary>
        public long StrokesClipped { get; private set; }

        [Header("Dig rate (Anthony t1345u: big heads dig too fast)")]
        [Tooltip("Heads at or below this radius (m) keep today's feel. Default 0.45 = the Sonic Excavator's default size.")]
        [Min(0.05f)] public float referenceRadius = VoxelPatchDigRate.DefaultReferenceRadius;
        [Tooltip("Largest head radius (m) the ramp reaches; the Sonic Excavator size tops out around 0.8-0.95 m.")]
        [Min(0.1f)] public float maxRadius = VoxelPatchDigRate.DefaultMaxRadius;
        [Tooltip("Dig strength multiplier at maxRadius (heads between referenceRadius and maxRadius are interpolated). Lower = slower big heads. Strength is a steep dial: below about 0.1-0.3 the visible pit nearly stops.")]
        [Range(0.01f, 1f)] public float strengthAtMax = VoxelPatchDigRate.DefaultStrengthAtMax;
        [Tooltip("Overall multiplier on the dig strength of every mirrored dig stroke (1 = unchanged).")]
        [Range(0.05f, 2f)] public float digRateScale = VoxelPatchDigRate.DefaultDigRateScale;
        /// <summary>Strength factor applied to the last mirrored dig stroke (1 = unchanged).</summary>
        public float LastStrengthFactor { get; private set; } = 1f;

        public void Bind(VoxelPatch patch) { _patch = patch; }

        public bool IsBusy => _patch == null || _patch.PendingEdits > 24;
        /// <summary>About 1.2 voxels (0.25 m): smaller strokes may fall between voxel samples.</summary>
        public float MinRadius => 0.3f;

        public bool Apply(in ExcavationEdit edit)
        {
            if (_patch == null) return false;
            var local = _patch.Root.InverseTransformPoint(edit.position);
            float r = Mathf.Max(MinRadius, edit.radius);
            bool ok;
            var e = new VoxelEdit { center = local, radius = r, intensity = Mathf.Clamp01(edit.strength) };
            VoxelHeads.Shape(ref e, Map(edit.brush));
            switch (edit.stroke)
            {
                case ExcavationStroke.Remove:
                    e.action = ActionType.Dig;
                    LastStrengthFactor = VoxelPatchDigRate.StrengthFactor(r, referenceRadius, maxRadius, strengthAtMax, digRateScale);
                    e.intensity *= LastStrengthFactor;
                    ok = _patch.Enqueue(e);
                    break;
                case ExcavationStroke.Fill:
                    e.action = ActionType.Add;
                    ok = _patch.Enqueue(e);
                    break;
                default:
                    return true; // Smooth / TerrainHole: not part of Phase 0 (accepted, no change)
            }
            if (ok) { StrokesApplied++; if (_patch.LastEditResult == EditResult.Clipped) StrokesClipped++; } else StrokesRefused++;
            return ok;
        }

        public void Persist(string saveSlot) { /* playtest patch is not saved */ }

        /// <summary>The game's head shapes -> the patch's head shapes (Sphere, flattened Disc, RoundedCube, point-down Cone).</summary>
        public static VoxelHead Map(ExcavationBrush b)
        {
            switch (b)
            {
                case ExcavationBrush.Cube: return VoxelHead.Cube;
                case ExcavationBrush.Disc: return VoxelHead.Disc;
                case ExcavationBrush.Cone: return VoxelHead.Cone;
                default: return VoxelHead.Sphere;
            }
        }
    }
}
