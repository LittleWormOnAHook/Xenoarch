using Unity.Collections;
using Unity.Mathematics;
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

        /// <summary>Radius of each cone when the diggable square (half-side <paramref name="innerHalf"/>) is tiled n x n: the tile's
        /// half-diagonal plus <paramref name="margin"/>. n = 1 is <see cref="CutoutRadius"/>.</summary>
        public static float CutoutTileRadius(float innerHalf, int n, float margin) => innerHalf / n * 1.41421356f + margin;

        /// <summary>Farthest reach of the n x n tile cones from the square's centre along either axis (edge tile centre plus its radius).</summary>
        public static float CutoutTileExtent(float innerHalf, int n, float margin) => innerHalf - innerHalf / n + CutoutTileRadius(innerHalf, n, margin);

        /// <summary>Centre (tangent-plane metres from the site centre) of tile (i, j), 0 &lt;= i, j &lt; n.</summary>
        public static Vector2 CutoutTileCentre(float innerHalf, int n, int i, int j)
        {
            float t = innerHalf / n;
            return new Vector2(-innerHalf + (2 * i + 1) * t, -innerHalf + (2 * j + 1) * t);
        }

        /// <summary>
        /// Smallest odd n (up to <paramref name="maxPerSide"/>) whose n x n tile cones cover the diggable square and, with
        /// <paramref name="slack"/> added (the collider's own spill past a cone: one collider cell diagonal, plus safety), stay within
        /// <paramref name="halfSide"/> (the voxel square). Odd so there is a centre tile. 0 = none fits.
        /// </summary>
        public static int CutoutTiles(float innerHalf, float halfSide, float margin, float slack, int maxPerSide = 9)
        {
            for (int n = 1; n <= maxPerSide; n += 2)
                if (CutoutTileExtent(innerHalf, n, margin) + slack <= halfSide) return n;
            return 0;
        }
        // ------------------------------------------------------------------------------------------------------------------
        // Rim fields (pit edges "match and blend", Anthony 9 Dec 2026). Two signed-distance fields per site, in 0.25 m cells:
        //   cut  = distance to the cells whose ground really moved (dug or raised more than the patch's threshold). The moon is hidden
        //          only well inside them: kept where sd > -erode, dithered away (screen-pixel noise in colour passes, one hard cut mid-band elsewhere) over the next `band` cells, gone deeper inside.
        //   show = distance to every cell holding an altered voxel (or a moved surface). The voxel ground draws where sd < dilate, so it
        //          always reaches past the moon's clip edge; outside the cut it is tucked a few cm under the moon (skirt), see VX_DigMask.hlsl.
        // Encoding (shared with the shader): byte = clamp01(0.5 - sd / (2 * range)) * 255, sd in cells (negative inside).
        // ------------------------------------------------------------------------------------------------------------------

        /// <summary>Distance range (cells) the 8-bit fields can express on each side of an edge.</summary>
        public const float RimFieldRangeCells = 8f;

        public static byte EncodeSd(float sdCells) => (byte)Mathf.Clamp(Mathf.RoundToInt((0.5f - sdCells / (2f * RimFieldRangeCells)) * 255f), 0, 255);
        public static float DecodeSd(float encoded01) => (0.5f - encoded01) * 2f * RimFieldRangeCells;

        /// <summary>
        /// Builds both rim fields for one site from its column flags (columns are (cellsX + 1) x (cellsZ + 1); a cell is a member if any of its
        /// four corner columns is flagged, same footprint rule as <see cref="ColumnsToCells(NativeArray{byte}.ReadOnly,int,int,byte[])"/>).
        /// Writes cellsX * cellsZ bytes to each output. Returns the number of cut-member cells.
        /// </summary>
        public static int BuildRimFields(NativeArray<byte>.ReadOnly altered, NativeArray<byte>.ReadOnly surface, int cellsX, int cellsZ,
            byte[] outCut, byte[] outShow, float[] scratchIn, float[] scratchOut, bool[] member)
        {
            int cx = cellsX + 1, cutCount = 0;
            for (int iz = 0; iz < cellsZ; iz++)
            for (int ix = 0; ix < cellsX; ix++)
            {
                int c = iz * cx + ix;
                bool on = surface[c] != 0 || surface[c + 1] != 0 || surface[c + cx] != 0 || surface[c + cx + 1] != 0;
                member[iz * cellsX + ix] = on;
                if (on) cutCount++;
            }
            SignedField(member, cellsX, cellsZ, scratchIn, scratchOut, outCut);
            for (int iz = 0; iz < cellsZ; iz++)
            for (int ix = 0; ix < cellsX; ix++)
            {
                int c = iz * cx + ix;
                member[iz * cellsX + ix] |= altered[c] != 0 || altered[c + 1] != 0 || altered[c + cx] != 0 || altered[c + cx + 1] != 0;
            }
            SignedField(member, cellsX, cellsZ, scratchIn, scratchOut, outShow);
            return cutCount;
        }

        /// <summary>Managed overload (tests).</summary>
        public static int BuildRimFields(byte[] altered, byte[] surface, int cellsX, int cellsZ, byte[] outCut, byte[] outShow)
        {
            int n = cellsX * cellsZ;
            using (var a = new NativeArray<byte>(altered, Allocator.Temp))
            using (var b = new NativeArray<byte>(surface, Allocator.Temp))
                return BuildRimFields(a.AsReadOnly(), b.AsReadOnly(), cellsX, cellsZ, outCut, outShow, new float[n], new float[n], new bool[n]);
        }

        /// <summary>Chamfer (1, sqrt 2) distances between cell centres, both ways, combined into the encoded signed field.</summary>
        static void SignedField(bool[] member, int w, int h, float[] dOut, float[] dIn, byte[] output)
        {
            const float Far = 1e6f;
            int n = w * h;
            bool any = false, all = true;
            for (int i = 0; i < n; i++) { dOut[i] = member[i] ? 0f : Far; dIn[i] = member[i] ? Far : 0f; any |= member[i]; all &= member[i]; }
            if (!any) { for (int i = 0; i < n; i++) output[i] = 0; return; }
            Chamfer(dOut, w, h);
            if (!all) Chamfer(dIn, w, h);
            for (int i = 0; i < n; i++)
            {
                float sd = member[i] ? -(math.min(dIn[i], RimFieldRangeCells * 4f) - 0.5f) : dOut[i] - 0.5f;
                output[i] = EncodeSd(sd);
            }
        }

        static void Chamfer(float[] d, int w, int h)
        {
            const float D = 1.41421356f;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                float v = d[i];
                if (x > 0) v = math.min(v, d[i - 1] + 1f);
                if (y > 0)
                {
                    v = math.min(v, d[i - w] + 1f);
                    if (x > 0) v = math.min(v, d[i - w - 1] + D);
                    if (x < w - 1) v = math.min(v, d[i - w + 1] + D);
                }
                d[i] = v;
            }
            for (int y = h - 1; y >= 0; y--)
            for (int x = w - 1; x >= 0; x--)
            {
                int i = y * w + x;
                float v = d[i];
                if (x < w - 1) v = math.min(v, d[i + 1] + 1f);
                if (y < h - 1)
                {
                    v = math.min(v, d[i + w] + 1f);
                    if (x < w - 1) v = math.min(v, d[i + w + 1] + D);
                    if (x > 0) v = math.min(v, d[i + w - 1] + D);
                }
                d[i] = v;
            }
        }

        /// <summary>Bilinear field value (decoded sd, cells) at a patch-local position in cells (cell centres at i + 0.5), exactly as the
        /// shader samples it; positions outside the slot read as far outside.</summary>
        public static float SampleSd(byte[] field, int w, int h, float xCells, float zCells)
        {
            float fx = xCells - 0.5f, fz = zCells - 0.5f;
            if (fx < -1f || fz < -1f || fx > w || fz > h) return RimFieldRangeCells;
            int x0 = Mathf.FloorToInt(fx), z0 = Mathf.FloorToInt(fz);
            float tx = fx - x0, tz = fz - z0;
            int ax = Mathf.Clamp(x0, 0, w - 1), bx = Mathf.Clamp(x0 + 1, 0, w - 1), az = Mathf.Clamp(z0, 0, h - 1), bz = Mathf.Clamp(z0 + 1, 0, h - 1);
            float v00 = field[az * w + ax] / 255f, v10 = field[az * w + bx] / 255f, v01 = field[bz * w + ax] / 255f, v11 = field[bz * w + bx] / 255f;
            float v = Mathf.Lerp(Mathf.Lerp(v00, v10, tx), Mathf.Lerp(v01, v11, tx), tz);
            return DecodeSd(v);
        }

        /// <summary>Shader mirror: the moon is drawn at this point (noise in [0, 1) is the dither value).</summary>
        public static bool MoonKept(float sdCut, float erodeCells, float bandCells, float noise) => sdCut > -(erodeCells + bandCells * noise);
        /// <summary>Shader mirror: the moon is drawn at this point in the shadow, depth and other non-colour passes (one hard cut, mid-band).</summary>
    public static bool MoonKeptHard(float sdCut, float erodeCells, float bandCells) => sdCut > -(erodeCells + 0.5f * bandCells);
    /// <summary>Shader mirror (VX_DigTuckWS): extra sink (m) of the voxel ground under the moon: 0 up to `marginCells` past the moon's always-drawn edge (so no slot can open at the join), then growing smoothly to `hideMeters` over `rampCells`.</summary>
    public static float HideDrop(float sdCut, float erodeCells, float hideMeters, float rampCells, float marginCells)
    {
        float t = Mathf.Clamp01((sdCut + erodeCells - marginCells) / Mathf.Max(rampCells, 1e-3f));
        return hideMeters * t * t * (3f - 2f * t);
    }
    /// <summary>Shader mirror (VX_DigScreenNoise): interleaved gradient noise in [0, 1) for a screen pixel.</summary>
    public static float ScreenNoise(int px, int py)
    {
        float d = px * 0.06711056f + py * 0.00583715f;
        float f = d - Mathf.Floor(d);
        float g = 52.9829189f * f;
        return g - Mathf.Floor(g);
    }
    /// <summary>Shader mirror: the moon is drawn at this point whatever the dither.</summary>
        public static bool MoonAlwaysKept(float sdCut, float erodeCells) => sdCut > -erodeCells;
        /// <summary>Shader mirror: the voxel ground is drawn at this point.</summary>
        public static bool VoxelShown(float sdShow, float dilateCells) => sdShow < dilateCells;

        /// <summary>
        /// Planet-frame unit direction for a cutout, normalised in double precision. (The collision patch tests vertices against cos of a
        /// ~2e-4 rad half-angle, so the direction must be unit length to ~1e-12.)
        /// </summary>
        public static double3 ConeDirection(Vector3 planetLocal) => math.normalize(new double3(planetLocal.x, planetLocal.y, planetLocal.z));

        /// <summary>Radius (m along the surface) the collision patch actually removes for a cone (direction, cos half-angle) on a planet of
        /// <paramref name="baseRadius"/>, before its one-cell triangle drop. 0 if it removes nothing.</summary>
        public static double EffectiveCutRadius(double4 cone, double baseRadius)
        {
            double len = math.length(cone.xyz);
            double c = cone.w / math.max(len, 1e-300);
            if (c >= 1.0) return 0.0;
            return math.acos(math.clamp(c, -1.0, 1.0)) * baseRadius;
        }
    }

    /// <summary>
    /// LOD hold (9 Dec 2026, 5:24 PM): decides when the drawn moon near a new dig spot has settled, so the site is seeded from the mesh that
    /// will stay on screen (the 4:51 PM run seeded from LOD depth 17, up to 1.4 m off, while the moon was still refining to depth 19).
    /// Feed it every frame with a hash of the shown triangle depths over the spot. Settled = every probe covered, nothing changed for
    /// <c>holdSeconds</c>, and either the finest LOD depth is reached or nothing changed for <c>fallbackSeconds</c>. Gives up after <c>maxWait</c>.
    /// </summary>
    public struct VoxelPatchLodSettle
    {
        public enum Result { Waiting, Settled, TimedOut }
        public bool started;
        public int lastHash;
        public float startedAt, stableSince;

        public float StableFor(float now) => started ? now - stableSince : 0f;

        public Result Step(float now, int hash, bool covered, bool atMax, float holdSeconds, float fallbackSeconds, float maxWait)
        {
            if (!started) { started = true; startedAt = now; stableSince = now; lastHash = hash; }
            else if (hash != lastHash || !covered) { lastHash = hash; stableSince = now; }
            float stable = now - stableSince;
            if (covered && stable >= holdSeconds && (atMax || stable >= fallbackSeconds)) return Result.Settled;
            if (now - startedAt >= maxWait) return Result.TimedOut;
            return Result.Waiting;
        }
    }
}