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
            switch (edit.stroke)
            {
                case ExcavationStroke.Remove:
                    ok = _patch.Dig(local, r, Mathf.Clamp01(edit.strength), Map(edit.brush));
                    break;
                case ExcavationStroke.Fill:
                    ok = _patch.Add(local, r, Mathf.Clamp01(edit.strength), Map(edit.brush));
                    break;
                default:
                    return true; // Smooth / TerrainHole: not part of Phase 0 (accepted, no change)
            }
            if (ok) { StrokesApplied++; if (_patch.LastEditResult == EditResult.Clipped) StrokesClipped++; } else StrokesRefused++;
            return ok;
        }

        public void Persist(string saveSlot) { /* playtest patch is not saved */ }

        static BrushType Map(ExcavationBrush b)
        {
            switch (b)
            {
                case ExcavationBrush.Cube: return BrushType.RoundedCube;
                default: return BrushType.Sphere; // Disc / Cone: sphere stand-ins in Phase 0
            }
        }
    }
}
