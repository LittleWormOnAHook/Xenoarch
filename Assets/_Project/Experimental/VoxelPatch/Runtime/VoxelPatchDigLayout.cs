using Unity.Collections;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Plain maths for dig-anywhere (Anthony, 9 Dec 2026), kept here so the edit-mode regression can check it without a moon:
    /// where a new dig site may go next to existing ones, which mask cells a site's altered voxel columns cover, and how big the
    /// planet collision cutout under a site must be.
    /// </summary>
    public static class VoxelPatchDigLayout
    {
        /// <summary>
        /// Moves a new square site (side <paramref name="size"/>) so it does not overlap existing ones of the same size.
        /// <paramref name="offsets"/>[i] = new centre minus existing centre i, in the existing sites' horizontal axes (x, z), which are
        /// assumed parallel (sites within a couple of km on a moon are within a fraction of a degree). Returns false if a shift of at most
        /// <paramref name="maxShift"/> (per site the stroke must stay inside the new site's diggable middle) cannot clear every site.
        /// </summary>
        public static bool ResolveCentre(Vector2[] offsets, int count, float size, float gap, float maxShift, out Vector2 shift)
        {
            shift = Vector2.zero;
            float need = size + gap;
            if (!AnyOverlap(offsets, count, need, Vector2.zero)) return true;
            float best = float.MaxValue;
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                var d = offsets[i];
                if (Mathf.Abs(d.x) >= need || Mathf.Abs(d.y) >= need) continue;
                for (int axis = 0; axis < 2; axis++)
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    float cur = axis == 0 ? d.x : d.y;
                    float target = sign * need;
                    var s = axis == 0 ? new Vector2(target - cur, 0f) : new Vector2(0f, target - cur);
                    float m = s.magnitude;
                    if (m > maxShift || m >= best) continue;
                    if (AnyOverlap(offsets, count, need - 1e-3f, s)) continue;
                    best = m; shift = s; found = true;
                }
            }
            return found;
        }

        static bool AnyOverlap(Vector2[] offsets, int count, float need, Vector2 shift)
        {
            for (int i = 0; i < count; i++)
            {
                var d = offsets[i] + shift;
                if (Mathf.Abs(d.x) < need && Mathf.Abs(d.y) < need) return true;
            }
            return false;
        }

        /// <summary>
        /// Mask cells from altered voxel columns: cell (ix, iz) spans columns ix..ix+1, iz..iz+1 (the marching-cubes cube footprint), and is
        /// marked (255) if any of those four columns holds an altered voxel. Columns are (cellsX + 1) x (cellsZ + 1), row-major; cells are
        /// cellsX x cellsZ, row-major iz * cellsX + ix. Returns the number of marked cells.
        /// </summary>
        public static int ColumnsToCells(NativeArray<byte>.ReadOnly columns, int cellsX, int cellsZ, byte[] cells)
        {
            int cx = cellsX + 1, marked = 0;
            for (int iz = 0; iz < cellsZ; iz++)
            for (int ix = 0; ix < cellsX; ix++)
            {
                int c = iz * cx + ix;
                bool on = columns[c] != 0 || columns[c + 1] != 0 || columns[c + cx] != 0 || columns[c + cx + 1] != 0;
                cells[iz * cellsX + ix] = on ? (byte)255 : (byte)0;
                if (on) marked++;
            }
            return marked;
        }

        /// <summary>Same as <see cref="ColumnsToCells(NativeArray{byte}.ReadOnly,int,int,byte[])"/> for a managed array (tests).</summary>
        public static int ColumnsToCells(byte[] columns, int cellsX, int cellsZ, byte[] cells)
        {
            using (var n = new NativeArray<byte>(columns, Allocator.Temp)) return ColumnsToCells(n.AsReadOnly(), cellsX, cellsZ, cells);
        }

        /// <summary>
        /// Radius (m along the surface) of the planet collision cutout under a site whose diggable middle is a square of half-side
        /// <paramref name="innerHalf"/>: it covers the whole square (half-diagonal) plus <paramref name="margin"/>.
        /// </summary>
        public static float CutoutRadius(float innerHalf, float margin) => innerHalf * 1.41421356f + margin;
    }
}
