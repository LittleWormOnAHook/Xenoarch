using Digger.Modules.Core.Sources;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Phase 2 procedural geology (experimental, 10 Dec 2026). A pure deterministic function of planet-space position: no System.Random, no
    /// load order, no patch state. Class ids live in Digger's existing 5 texture bits (Voxel.FirstTextureIndex), written once at generation.
    /// Digging and adding never repaint (VoxelPatch sets PaintWhileDigging = false), so a dug wall keeps its class; ground added later
    /// keeps whatever the voxel held (air above the ground = class 0, spoil).
    ///
    /// Strata, by depth below the seeded surface height (metres):
    ///   Regolith  0 .. 0.6 (noise thickness, can thin to 0)     hardness 1
    ///   Sediment  below, and again under the basalt              hardness 2
    ///   Basalt    one unit ~0.75-1.25 m thick, top ~0.8-7.6 m deep, tilted (steepest 2 m segments ~20 deg, mean ~8), domain-warped   hardness 3
    ///   Iron ore  small ellipsoid pockets on a hashed 6 m lattice, replacing sediment only                    hardness 3 (deposit class)
    /// Hardness (HardnessOf) is read by Phase 3: a per-voxel cap on how much one stroke removes (see VoxelPatchHardness / HardnessDigJob).
    /// Planet space = patch-local metres + <see cref="Params.origin"/> (double). All noise is lattice-hashed with the lattice cell taken
    /// in double, so it stays exact at moon-scale coordinates. Phase 1 will give every tile one shared frame.
    /// </summary>
    public static class VoxelPatchGeology
    {
        public const int Spoil = 0, Regolith = 1, Sediment = 2, Basalt = 3, IronOre = 4, ClassCount = 5;
        public const uint DefaultSeed = 0x5EED2026u;

        public struct Params
        {
            public uint seed;
            public double3 origin;   // planet-space position of the patch-local origin
            public int forceClass;   // tests only: every solid voxel gets this class (0 = the real geology)
        }

        /// <summary>Depth intervals of one (x, z) column. Pure function of planet x, z.</summary>
        public struct Column
        {
            public float regolithBase, basaltTop, basaltBottom;
        }

        public static string NameOf(int cls)
        {
            switch (cls) { case Spoil: return "spoil"; case Regolith: return "regolith"; case Sediment: return "sediment"; case Basalt: return "basalt"; case IronOre: return "iron ore"; default: return "unknown"; }
        }

        /// <summary>Stored hardness per class (Phase 3 reads it; Phase 2 only stores it).</summary>
        public static int HardnessOf(int cls)
        {
            switch (cls) { case Regolith: return 1; case Sediment: return 2; case Basalt: return 3; case IronOre: return 3; default: return 1; }
        }

        // ---- hashing and noise (integer lattice, exact at any planet coordinate) ----
        static uint Mix(uint x)
        {
            x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16;
            return x;
        }

        static uint H3(int a, int b, int c, uint seed)
        {
            uint h = Mix(seed + 0x9E3779B9u);
            h = Mix(h ^ ((uint)a * 0x85ebca6bu));
            h = Mix(h ^ ((uint)b * 0xc2b2ae35u));
            h = Mix(h ^ ((uint)c * 0x27d4eb2fu));
            return h;
        }

        static float U01(uint h) => (h >> 8) * (1f / 16777216f);

        /// <summary>Smooth value noise in [-1, 1], lattice cell = 1 / invCell metres.</summary>
        static float Noise2(double x, double z, double invCell, uint seed)
        {
            double fx = x * invCell, fz = z * invCell;
            double ix = math.floor(fx), iz = math.floor(fz);
            float tx = (float)(fx - ix), tz = (float)(fz - iz);
            tx = tx * tx * tx * (tx * (tx * 6f - 15f) + 10f);
            tz = tz * tz * tz * (tz * (tz * 6f - 15f) + 10f);
            int ax = (int)ix, az = (int)iz;
            float v00 = U01(H3(ax, az, 0, seed)), v10 = U01(H3(ax + 1, az, 0, seed));
            float v01 = U01(H3(ax, az + 1, 0, seed)), v11 = U01(H3(ax + 1, az + 1, 0, seed));
            return math.lerp(math.lerp(v00, v10, tx), math.lerp(v01, v11, tx), tz) * 2f - 1f;
        }

        /// <summary>Strata depths of the column at planet (x, z).</summary>
        public static Column EvalColumn(in Params p, double x, double z)
        {
            uint s = p.seed;
            // Regolith: 0..0.6 m, thin-to-nothing in places (two octaves).
            float n = 0.7f * Noise2(x, z, 1.0 / 7.0, s + 1u) + 0.3f * Noise2(x, z, 1.0 / 2.6, s + 11u);
            float reg = 0.6f * math.saturate(0.5f + 1.6f * n);
            // Basalt unit: a sheet tilted along a fixed azimuth (swing 3 m over a 72 m wavelength (Phase 3 retune, was 100 m): steepest 2 m segments about 20 deg, mean about 8 along x), domain-warped.
            double wx = 4.0 * Noise2(x, z, 1.0 / 23.0, s + 2u), wz = 4.0 * Noise2(x, z, 1.0 / 23.0, s + 3u);
            double u = 0.819152 * (x + wx) + 0.573576 * (z + wz);   // azimuth 35 deg
            double ph = u / 72.0; ph -= math.floor(ph);
            float top = 4.2f + 3.0f * math.sin((float)(ph * 6.283185307179586)) + 0.4f * Noise2(x, z, 1.0 / 11.0, s + 4u);
            float thick = 0.75f + 0.5f * math.saturate(0.5f + 0.5f * Noise2(x, z, 1.0 / 9.0, s + 5u));
            Column c;
            c.regolithBase = reg;
            c.basaltTop = math.max(top, reg + 0.2f);
            c.basaltBottom = c.basaltTop + thick;
            return c;
        }

        /// <summary>Iron-ore pocket test: one optional ellipsoid per 6 m cell (about 1 cell in 3), centred inside the cell.</summary>
        public static bool InOrePocket(in Params p, double x, double y, double z)
        {
            const double cell = 6.0;
            double fx = math.floor(x / cell), fy = math.floor(y / cell), fz = math.floor(z / cell);
            return InOrePocketCell((int)fx, (int)fy, (int)fz, (float)(x - fx * cell), (float)(y - fy * cell), (float)(z - fz * cell), p.seed);
        }

        /// <summary>Pocket of lattice cell (cx, cy, cz), if it has one: centre and radii in cell-local metres.</summary>
        public static bool OrePocketAt(int cx, int cy, int cz, uint seed, out float3 centre, out float3 radius)
        {
            uint h = H3(cx, cy, cz, seed ^ 0xA11CE5u);
            centre = default; radius = new float3(1f);
            if ((h & 0xFFu) >= 85u) return false;
            uint h2 = Mix(h + 1u), h3 = Mix(h + 2u);
            centre = new float3(1.4f + 3.2f * U01(h2), 1.2f + 3.6f * U01(Mix(h2)), 1.4f + 3.2f * U01(h3));
            radius = new float3(0.55f + 0.4f * U01(Mix(h3)), 0.4f + 0.25f * U01(Mix(h3 + 1u)), 0.5f + 0.3f * U01(Mix(h3 + 2u)));
            return true;
        }

        public static bool InOrePocketCell(int cx, int cy, int cz, float lx, float ly, float lz, uint seed)
        {
            if (!OrePocketAt(cx, cy, cz, seed, out var centre, out var radius)) return false;
            float3 d = (new float3(lx, ly, lz) - centre) / radius;
            return math.dot(d, d) < 1f;
        }
        /// <summary>Class of one position: depth = surface height - y (metres, below the surface is positive).</summary>
        public static int Classify(in Params p, in Column col, float depth, double px, double py, double pz)
        {
            if (depth < 0f) return Spoil;
            if (depth < col.regolithBase) return Regolith;
            if (depth >= col.basaltTop && depth < col.basaltBottom) return Basalt;
            return InOrePocket(p, px, py, pz) ? IronOre : Sediment;
        }

        /// <summary>Convenience for tests and tools: class at a planet position given the surface height there.</summary>
        public static int ClassAt(in Params p, double px, double py, double pz, double surfaceY)
        {
            var col = EvalColumn(p, px, pz);
            return Classify(p, col, (float)(surfaceY - py), px, py, pz);
        }
    }

    /// <summary>
    /// Writes the geology class into FirstTextureIndex of every voxel of one chunk. One work item per (x, z) column: the strata depths are
    /// computed once per column, the ore lattice cell once per 6 m of height. Runs after SimpleVoxelGenerationJob; touches no other bits.
    /// </summary>
    [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Default)]
    public struct GeologyClassifyJob : IJobParallelFor
    {
        public int3 ChunkPosition;
        public int SizeVox;
        public int SizeVox2;
        public float3 HeightmapScale;
        public VoxelPatchGeology.Params Geo;
        [ReadOnly] [NativeDisableParallelForRestriction] public NativeArray<float> Heights;
        [NativeDisableParallelForRestriction] public NativeArray<Voxel> Voxels;

        public void Execute(int column)
        {
            int xi = column / SizeVox, zi = column - xi * SizeVox;
            var p0 = Utils.ChunkVoxelToUnityPosition(ChunkPosition, new int3(xi, 0, zi), HeightmapScale);
            float height = Heights[Utils.XYZToHeightIndex(new int3(xi, 0, zi), SizeVox)];
            double px = Geo.origin.x + p0.x, pz = Geo.origin.z + p0.z;
            var col = VoxelPatchGeology.EvalColumn(Geo, px, pz);
            const double cell = 6.0;   // ore lattice (same as VoxelPatchGeology.InOrePocket); the pocket of the current cell is cached per column
            double fx = math.floor(px / cell), fz = math.floor(pz / cell);
            int cxi = (int)fx, czi = (int)fz;
            float lx = (float)(px - fx * cell), lz = (float)(pz - fz * cell);
            int lastCy = int.MinValue; bool active = false; float3 pc = default, pr = new float3(1f);
            for (int yi = 0; yi < SizeVox; yi++)
            {
                float y = Utils.ChunkVoxelToUnityPosition(ChunkPosition, new int3(xi, yi, zi), HeightmapScale).y;
                int index = xi * SizeVox2 + yi * SizeVox + zi;
                float depth = height - y;
                int cls;
                if (depth < 0f) cls = VoxelPatchGeology.Spoil;
                else if (depth < col.regolithBase) cls = VoxelPatchGeology.Regolith;
                else if (depth >= col.basaltTop && depth < col.basaltBottom) cls = VoxelPatchGeology.Basalt;
                else
                {
                    cls = VoxelPatchGeology.Sediment;
                    double py = Geo.origin.y + y;
                    double fy = math.floor(py / cell);
                    int cy = (int)fy;
                    if (cy != lastCy) { lastCy = cy; active = VoxelPatchGeology.OrePocketAt(cxi, cy, czi, Geo.seed, out pc, out pr); }
                    if (active)
                    {
                        float3 d = (new float3(lx, (float)(py - fy * cell), lz) - pc) / pr;
                        if (math.dot(d, d) < 1f) cls = VoxelPatchGeology.IronOre;
                    }
                }
                if (Geo.forceClass > 0 && cls != VoxelPatchGeology.Spoil) cls = Geo.forceClass;
                var v = Voxels[index];
                v.FirstTextureIndex = (uint)cls;
                Voxels[index] = v;
            }        }
    }
}
