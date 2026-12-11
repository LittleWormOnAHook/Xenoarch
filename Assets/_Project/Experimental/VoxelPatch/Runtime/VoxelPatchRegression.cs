using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using Digger.Modules.Core.Sources;
using Unity.Mathematics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Regression checks for the hand-test failures of 9 Dec 2026 (t1326u, t1327u, t1328u): (1) the ground opening up into a hole you
    /// can fall through, (2) the player stuck against added terrain, (3) the buffer ring around the player. Edit-mode only: the harness
    /// (VoxelPatchPhase0Tool, mode "regress") supplies fresh patches through <see cref="Make"/>. No rendering, no scene content.
    /// </summary>
    public sealed class VoxelPatchRegression
    {
        public Func<VoxelPatchConfig, VoxelPatch> Make;
        /// <summary>Optional: same as <see cref="Make"/> but with chunk renderers (for the dig-anywhere renderer gate). Null = that check is skipped.</summary>
        public Func<VoxelPatchConfig, VoxelPatch> MakeRendered;
        public Action<VoxelPatch> Release;

        public readonly List<string> Lines = new List<string>();
        public int Passed, Failed;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string F(float v) => float.IsNaN(v) || float.IsInfinity(v) ? "none" : v.ToString("0.00", Inv);

        void Check(bool ok, string what) { Lines.Add((ok ? "PASS " : "FAIL ") + what); if (ok) Passed++; else Failed++; }
        void Info(string what) { Lines.Add("INFO " + what); }

        static VoxelPatchConfig Flat(float floor = 1.5f, float edge = 1f)
        {
            var c = new VoxelPatchConfig { largeAmplitude = 0f, smallAmplitude = 0f, solidFloorMeters = floor, edgeWallMeters = edge };
            return c;
        }

        static void Pump(VoxelPatch p, double timeoutSec = 90)
        {
            var sw = Stopwatch.StartNew();
            p.Tick();
            while (!p.Idle && sw.Elapsed.TotalSeconds < timeoutSec) { p.Tick(); Thread.Sleep(2); }
            p.Tick();
            Physics.SyncTransforms();
        }

        static VoxelPatch Generate(Func<VoxelPatchConfig, VoxelPatch> make, VoxelPatchConfig cfg)
        {
            var p = make(cfg);
            p.BeginGenerate();
            Pump(p);
            return p;
        }

        /// <summary>Local y of the first collider under (x, z) looking down from above the patch; NaN if there is none.</summary>
        static float GroundAt(VoxelPatch p, float x, float z)
        {
            float top = p.Config.sizeMeters.y + 5f;
            var o = p.Root.TransformPoint(new Vector3(x, top, z));
            return p.Raycast(new Ray(o, Vector3.down), top + 5f, out var h) ? p.Root.InverseTransformPoint(h.point).y : float.NaN;
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 17. Phase 3 hardness (10 Dec 2026): a per-voxel cap on how much one stroke removes, keyed by the voxel's class hardness and the tool's
        //     rating (not a strength multiplier). (a) tool ladder and cap maths; (b) regolith volumes with a rated tool = the plain job (+-5 %), basalt with
        //     the shovel <= 25 % of regolith, the burster (rating 4) cuts basalt like regolith; (c) a stroke on a soft-over-basalt boundary removes the soft
        //     voxels and leaves the basalt face (voxels per class); (d) ground added over a dug hole becomes class 0 (spoil), old solid voxels keep their class.
        // ---------------------------------------------------------------------------------------------------------------
        static int[] SolidByClass(VoxelPatch p, Vector3 c, float r)
        {
            var n = new int[VoxelPatchGeology.ClassCount];
            float vs = p.Config.voxelSize;
            for (int x = Mathf.FloorToInt((c.x - r) / vs); x <= Mathf.CeilToInt((c.x + r) / vs); x++)
            for (int y = Mathf.FloorToInt((c.y - r) / vs); y <= Mathf.CeilToInt((c.y + r) / vs); y++)
            for (int z = Mathf.FloorToInt((c.z - r) / vs); z <= Mathf.CeilToInt((c.z + r) / vs); z++)
            {
                if ((new Vector3(x * vs, y * vs, z * vs) - c).sqrMagnitude > r * r) continue;
                var v = new int3(x, y, z);
                float val = p.VoxelValueAt(v);
                if (float.IsNaN(val) || val >= 0f) continue;
                int k = p.ClassAtVoxel(v);
                if (k >= 0 && k < n.Length) n[k]++;
            }
            return n;
        }
        static int Sum(int[] a) { int s = 0; foreach (int v in a) s += v; return s; }

        /// <summary>Removed volume (m3) of <paramref name="strokes"/> full-strength r 1 m strokes at the ground of a flat patch whose solid voxels all have class <paramref name="forceClass"/>.</summary>
        float ClassHold(int forceClass, float rating, int strokes = 4, float hardMin = 0f, float hardMax = 0f)
        {
            var cfg = Flat(); cfg.forceGeologyClass = forceClass;
            var p = Generate(Make, cfg);
            var c = new Vector3(16f, cfg.baseHeight - 0.35f, 16f);
            int s0 = Sum(SolidByClass(p, c, 2.5f));
            for (int i = 0; i < strokes; i++) { p.Dig(c, 1f, VoxelPatchDigAim.FullDigIntensity, BrushType.Sphere, rating, hardMin, hardMax); Pump(p); }
            int s1 = Sum(SolidByClass(p, c, 2.5f));
            float vv = cfg.voxelSize * cfg.voxelSize * cfg.voxelSize;
            Release(p);
            return (s0 - s1) * vv;
        }

        void Hardness()
        {
            // (a) maths
            float full = VoxelToolProfile.PowerFor(2f, 2f), burst = VoxelToolProfile.PowerFor(3.5f, 2f), fine = VoxelToolProfile.PowerFor(0.15f, 2f), brush = VoxelToolProfile.PowerFor(0.035f, 2f);
            Check(full == 1f && burst == 1f && fine < full && brush < fine && brush > 0.05f, $"hardness: tool power ladder shovel {F(full)}, burster {F(burst)}, fine focus {F(fine)}, brush {F(brush)}");
            Check(VoxelPatchHardness.Resist(1f, 2f) == 1f && VoxelPatchHardness.Resist(3f, 4f) == 1f && VoxelPatchHardness.Resist(3f, 0f) == 1f
                  && VoxelPatchHardness.Resist(3f, 2f) <= 0.15f && VoxelPatchHardness.Resist(3f, 1f) < VoxelPatchHardness.Resist(3f, 2f),
                  $"hardness: cap share 1 when the rating reaches the hardness or is 0; basalt {VoxelPatchHardness.Resist(3f, 2f):0.000} for rating 2, {VoxelPatchHardness.Resist(3f, 1f):0.000} for rating 1");

            // (b) volumes on forced classes: regolith (1), basalt (3)
            float regPlain = ClassHold(1, 0f), regShovel = ClassHold(1, 2f), regBrush = ClassHold(1, 1f), basShovel = ClassHold(3, 2f), basBrush = ClassHold(3, 1f), basBurst = ClassHold(3, 4f), basPlain = ClassHold(3, 0f);
            Info($"hardness: 4 full strokes at r 1 m (m3): regolith plain {F(regPlain)}, shovel {F(regShovel)}, brush rating {F(regBrush)}; basalt plain {F(basPlain)}, shovel {F(basShovel)}, brush rating {F(basBrush)}, burster {F(basBurst)}");
            Check(regPlain > 1f && Mathf.Abs(regShovel - regPlain) <= 0.05f * regPlain && Mathf.Abs(regBrush - regPlain) <= 0.05f * regPlain, $"hardness: regolith with a rated tool equals the plain job within 5 % ({F(regShovel)} / {F(regBrush)} vs {F(regPlain)} m3)");
            Check(basShovel <= 0.25f * regShovel, $"hardness: basalt with the excavator (rating 2) is {F(basShovel)} m3, at most 25 % of regolith {F(regShovel)}");
            Check(basBrush <= basShovel + 1e-4f && basBurst >= 2f * basShovel && Mathf.Abs(basBurst - regPlain) <= 0.05f * regPlain, $"hardness: basalt burster {F(basBurst)} m3 (like regolith {F(regPlain)}), at least 2x the excavator {F(basShovel)}; weaker rating {F(basBrush)}");

            // (b2) tool retune (10 Dec 2026): per-tool table + hardness windows. Brush = soft only (hardness <= 2), burster = hard only (hardness >= 3).
            var tEx = VoxelToolProfile.TuningFor(VoxelToolKind.Excavator); var tFr = VoxelToolProfile.TuningFor(VoxelToolKind.FreeBrush); var tFi = VoxelToolProfile.TuningFor(VoxelToolKind.FineFocus);
            var tBr = VoxelToolProfile.TuningFor(VoxelToolKind.Brush); var tBu = VoxelToolProfile.TuningFor(VoxelToolKind.Burster);
            Check(tEx.powerScale < 1f && tBu.powerScale < tEx.powerScale && tBu.maxRadius < tEx.maxRadius && tFr.powerScale == tEx.powerScale && tFr.maxRadius == tEx.maxRadius
                  && tFi.powerScale == 1f && Mathf.Approximately(tFi.maxRadius, 0.3f) && tBr.hardMax == 2f && tBr.hardMin == 0f && tBu.hardMin == 3f && tBu.hardMax == 0f && tEx.hardMin == 0f && tEx.hardMax == 0f,
                  $"tools: excavator x{tEx.powerScale:0.##} head {tEx.maxRadius:0.#} m, free dig = excavator, burster x{tBu.powerScale:0.##} head {tBu.maxRadius:0.#} m window >= {tBu.hardMin}, brush window <= {tBr.hardMax}, fine focus unchanged");
            float winBrushBas = ClassHold(3, 1f, 4, 0f, 2f), winBrushOre = ClassHold(4, 1f, 4, 0f, 2f), winBrushReg = ClassHold(1, 4f, 4, 0f, 2f), winBrushSed = ClassHold(2, 4f, 4, 0f, 2f), plainSed = ClassHold(2, 4f);
            float winBurReg = ClassHold(1, 4f, 4, 3f, 0f), winBurSed = ClassHold(2, 4f, 4, 3f, 0f), winBurBas = ClassHold(3, 4f, 4, 3f, 0f), winBurOre = ClassHold(4, 4f, 4, 3f, 0f);
            Info($"tools: windows (m3, 4 full strokes): brush on basalt {F(winBrushBas)}, ore {F(winBrushOre)}, regolith {F(winBrushReg)}, sediment {F(winBrushSed)}; burster on regolith {F(winBurReg)}, sediment {F(winBurSed)}, basalt {F(winBurBas)}, ore {F(winBurOre)}");
            Check(winBrushBas == 0f && winBrushOre == 0f && winBrushReg > 1f && Mathf.Abs(winBrushReg - regPlain) <= 0.05f * regPlain && winBrushSed > 1f && Mathf.Abs(winBrushSed - plainSed) <= 0.05f * plainSed,
                  $"tools: the brush window (hardness <= 2) leaves basalt ({F(winBrushBas)}) and ore ({F(winBrushOre)}) untouched and digs regolith/sediment like the plain job ({F(winBrushReg)} / {F(winBrushSed)} m3)");
            Check(winBurReg == 0f && winBurSed == 0f && winBurBas > 1f && Mathf.Abs(winBurBas - basBurst) <= 0.05f * basBurst && winBurOre > 0.5f * basBurst,
                  $"tools: the burster window (hardness >= 3) leaves regolith ({F(winBurReg)}) and sediment ({F(winBurSed)}) untouched and cuts basalt ({F(winBurBas)}) and ore ({F(winBurOre)}) m3");

            // (c) mixed stroke on a soft-over-basalt boundary (real geology): pick a column whose basalt top is 1.4-3 m deep and at least 1 m thick
            var origin = new double3(1234567.5, 987654.25, -2345678.75);
            var cm = Flat(); cm.planetOrigin = origin;
            var gp = new VoxelPatchGeology.Params { seed = cm.geologySeed, origin = origin };
            float bx = -1f, bz = -1f, bTop = 0f;
            for (int ix = 8; ix <= 24 && bx < 0f; ix++)
                for (int iz = 8; iz <= 24 && bx < 0f; iz++)
                {
                    var col = VoxelPatchGeology.EvalColumn(gp, origin.x + ix, origin.z + iz);
                    if (col.basaltTop >= 1.4f && col.basaltTop <= 3f && col.basaltBottom - col.basaltTop >= 1f) { bx = ix; bz = iz; bTop = col.basaltTop; }
                }
            if (bx < 0f) { Check(false, "hardness: found no column with basalt 1.4-3 m deep for the boundary test"); }
            else
            {
                var centre = new Vector3(bx, cm.baseHeight - bTop, bz);
                int[] b0 = null, a0 = null, a4 = null, aPlain = null;
                for (int mode = 0; mode < 3; mode++)
                {
                    float rating = mode == 0 ? 2f : mode == 1 ? 4f : 0f;
                    var p = Generate(Make, cm);
                    var before = SolidByClass(p, centre, 1f);
                    for (int i = 0; i < 4; i++) { p.Dig(centre, 1f, VoxelPatchDigAim.FullDigIntensity, BrushType.Sphere, rating); Pump(p); }
                    var after = SolidByClass(p, centre, 1f);
                    Release(p);
                    if (mode == 0) { b0 = before; a0 = after; } else if (mode == 1) a4 = after; else aPlain = after;
                }
                int soft0 = b0[1] + b0[2] + b0[4], softA = a0[1] + a0[2] + a0[4];
                Info($"hardness: boundary stroke at depth {F(bTop)} m, voxels in the 1 m sphere before -> excavator -> burster -> plain: regolith {b0[1]} -> {a0[1]} -> {a4[1]} -> {aPlain[1]}, sediment {b0[2]} -> {a0[2]} -> {a4[2]} -> {aPlain[2]}, basalt {b0[3]} -> {a0[3]} -> {a4[3]} -> {aPlain[3]}");
                Check(b0[3] >= 40 && soft0 >= 40, $"hardness: the boundary sphere holds soft ({soft0}) and basalt ({b0[3]}) voxels");
                Check(softA <= 0.5f * soft0 && a0[3] >= 0.9f * b0[3], $"hardness: excavator on the boundary removes the soft voxels ({soft0} -> {softA}) and leaves the basalt face ({b0[3]} -> {a0[3]})");
                Check(a4[3] <= 0.6f * b0[3] && aPlain[3] <= 0.6f * b0[3], $"hardness: the burster (rating 4) and the unrated stroke do cut the basalt ({b0[3]} -> {a4[3]} / {aPlain[3]})");
            }

            // (d) added ground over a dug hole is spoil; ground that was already solid keeps its class
            var ca = Flat(); ca.planetOrigin = origin;
            var pa = Generate(Make, ca);
            var hole = new Vector3(16f, ca.baseHeight - 0.5f, 16f);
            pa.Dig(hole, 1.5f, 3f); Pump(pa);
            float vsz = ca.voxelSize; var air = new List<int3>(); var solid = new List<(int3, int)>();
            for (int x = Mathf.FloorToInt((16f - 2f) / vsz); x <= Mathf.CeilToInt((16f + 2f) / vsz); x++)
            for (int y = Mathf.FloorToInt((ca.baseHeight - 3f) / vsz); y <= Mathf.CeilToInt(ca.baseHeight / vsz); y++)
            for (int z = Mathf.FloorToInt((16f - 2f) / vsz); z <= Mathf.CeilToInt((16f + 2f) / vsz); z++)
            {
                var v = new int3(x, y, z); float val = pa.VoxelValueAt(v);
                if (float.IsNaN(val)) continue;
                if (val > 0f && y * vsz < ca.baseHeight - 0.2f) air.Add(v); else if (val < 0f) solid.Add((v, pa.ClassAtVoxel(v)));
            }
            pa.Add(hole, 1.5f, 1f); Pump(pa);
            int filled = 0, spoil = 0, kept = 0, keptOk = 0;
            foreach (var v in air) if (pa.VoxelValueAt(v) < 0f) { filled++; if (pa.ClassAtVoxel(v) == VoxelPatchGeology.Spoil) spoil++; }
            foreach (var (v, k) in solid) if (pa.VoxelValueAt(v) < 0f) { kept++; if (pa.ClassAtVoxel(v) == k) keptOk++; }
            Release(pa);
            Check(filled >= 50 && spoil == filled, $"hardness: ground added over a dug hole is class 0 spoil ({spoil} of {filled} new solid voxels)");
            Check(kept > 1000 && keptOk == kept, $"hardness: voxels solid before the add keep their class ({keptOk} of {kept})");

            // (e) the hardness step walks only the stroke's x-slab: with a rating that no class exceeds (99) a stroke sequence must leave exactly what Digger's own job leaves
            var hashes = new ulong[2];
            for (int mode = 0; mode < 2; mode++)
            {
                var pe = Generate(Make, new VoxelPatchConfig { planetOrigin = origin });
                uint s = 12345u;
                Func<float> next = () => { s = s * 1664525u + 1013904223u; return ((s >> 8) & 0xFFFF) / 65535f; };
                for (int i = 0; i < 30; i++)
                {
                    pe.Dig(new Vector3(3f + 26f * next(), 3f + 8f * next(), 3f + 26f * next()), 0.4f + 2.4f * next(), 0.3f + 2.7f * next(), BrushType.Sphere, mode == 0 ? 0f : 99f);
                    if (i % 3 == 2) Pump(pe);
                }
                Pump(pe);
                hashes[mode] = pe.ComputeVoxelHash();
                Release(pe);
            }
            Check(hashes[0] == hashes[1], $"hardness: 30 random dig strokes through the hardness step (uncapped) leave the same voxels as Digger's plain job ({hashes[0]:X16} vs {hashes[1]:X16})");
        }

        public void RunAll()
        {
            ShaftToBottom();
            Fuzz();
            BufferRing();
            MoundsAndWalking();
            DirectionalAdd();
            HeadShapes();
            DigRate();
            MoonSeating();
            DigAnywhere();
            DigRims();
            AimWarmup();
            DigSize();
            ToolStrength();
            AddMatchesDig();
            SizeStrengthIndependent();
            HoldRepeat();
            Geology();
            Hardness();
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 16. Procedural geology (Phase 2, 10 Dec 2026). Class ids in Digger's texture bits, a pure function of planet-space position.
        //     (a) class hash identical across rebuild and across a fresh patch ("reload"); (b) the same planet position gets the same class
        //     from two patches with different origins (stand-in for the tile seam); (c) the surface class and the basalt depth vary across
        //     positions, basalt is 0.75-1.25 m thick and tilted (Phase 3 retune: mean about 8 deg along x, steepest 2 m segments about 20); (d) dig strokes never change a class; (e) dug-wall vertices carry
        //     the class one-hot in the mesh (what the strata shader reads).
        // ---------------------------------------------------------------------------------------------------------------
        void Geology()
        {
            var origin = new double3(1234567.5, 987654.25, -2345678.75);   // moon-scale coordinates, multiples of 0.25 m
            var gp = new VoxelPatchGeology.Params { seed = VoxelPatchGeology.DefaultSeed, origin = origin };

            // (a) rebuild + reload determinism, with the real (noisy) stand-in ground
            var cfg = new VoxelPatchConfig { planetOrigin = origin };
            var p = Generate(Make, cfg);
            ulong h1 = p.ComputeClassHash();
            var counts = new int[VoxelPatchGeology.ClassCount];
            var cc = cfg.CellCount;
            for (int x = 0; x <= cc.x; x++)
                for (int y = 0; y <= cc.y; y++)
                    for (int z = 0; z <= cc.z; z++)
                    {
                        int k = p.ClassAtVoxel(new int3(x, y, z));
                        if (k >= 0 && k < counts.Length) counts[k]++;
                    }
            p.BeginGenerate(); Pump(p);
            ulong h2 = p.ComputeClassHash();
            Release(p);
            p = Generate(Make, new VoxelPatchConfig { planetOrigin = origin });
            ulong h3 = p.ComputeClassHash();
            Release(p);
            Check(h1 == h2 && h2 == h3, $"geology: class hash identical across rebuild and a fresh patch ({h1:X16}, {h2:X16}, {h3:X16})");
            Info($"geology classes in one 32 m patch (voxels): spoil {counts[0]}, regolith {counts[1]}, sediment {counts[2]}, basalt {counts[3]}, iron ore {counts[4]}");
            Check(counts[0] > 0 && counts[1] > 0 && counts[2] > 0 && counts[3] > 0 && counts[4] > 0, "geology: every class (spoil, regolith, sediment, basalt, iron ore) occurs in a patch");
            Check(VoxelPatchGeology.HardnessOf(1) == 1 && VoxelPatchGeology.HardnessOf(2) == 2 && VoxelPatchGeology.HardnessOf(3) == 3, "geology: stored hardness regolith 1, sediment 2, basalt 3");

            // (b) same planet position from two patch origins: B's origin is A's + (8, 0, 4) m. Flat ground first (exact), then the noisy ground
            //     with B's height noise shifted by the same 8 / 4 m.
            for (int mode = 0; mode < 2; mode++)
            {
                var ca = mode == 0 ? Flat() : new VoxelPatchConfig();
                var cb = mode == 0 ? Flat() : new VoxelPatchConfig();
                ca.planetOrigin = origin; cb.planetOrigin = origin + new double3(8.0, 0.0, 4.0);
                if (mode == 1) cb.noiseOffset = ca.noiseOffset + new float2(8f, 4f);
                var pa = Generate(Make, ca); var pb = Generate(Make, cb);
                int compared = 0, bad = 0, firstBadClassA = -1, firstBadClassB = -1;
                for (int x = 32; x <= cc.x; x++)
                    for (int y = 0; y <= cc.y; y++)
                        for (int z = 16; z <= cc.z; z++)
                        {
                            int ka = pa.ClassAtVoxel(new int3(x, y, z)), kb = pb.ClassAtVoxel(new int3(x - 32, y, z - 16));
                            if (ka < 0 || kb < 0) continue;
                            compared++;
                            if (ka != kb) { if (bad == 0) { firstBadClassA = ka; firstBadClassB = kb; } bad++; }
                        }
                Release(pa); Release(pb);
                Check(compared > 100000 && bad == 0, $"geology: same planet position, two patch origins ({(mode == 0 ? "flat" : "noisy")} ground): {bad} of {compared} voxels differ" +
                      (bad > 0 ? $" (first: {firstBadClassA} vs {firstBadClassB})" : ""));
            }

            // (b0) the batch job and the pure function agree: every 2nd column, every voxel height, flat ground (surface at planet y origin.y + baseHeight)
            {
                var cf = Flat(); cf.planetOrigin = origin;
                var pf = Generate(Make, cf);
                int cmp = 0, diff = 0; float vs0 = cf.voxelSize;
                for (int x = 0; x <= cc.x; x += 2)
                    for (int z = 0; z <= cc.z; z += 2)
                        for (int y = 0; y <= cc.y; y++)
                        {
                            int kj = pf.ClassAtVoxel(new int3(x, y, z));
                            int kp = VoxelPatchGeology.ClassAt(gp, origin.x + x * vs0, origin.y + y * vs0, origin.z + z * vs0, origin.y + cf.baseHeight);
                            cmp++; if (kj != kp) diff++;
                        }
                Release(pf);
                Check(diff == 0, $"geology: the batch job equals the pure function at {cmp} voxels ({diff} differ)");
            }
            // (c) variation, thickness and tilt of the pure function over a 200 m square, 2 m spacing
            int nReg = 0, nSed = 0, n = 0; float tMin = float.MaxValue, tMax = float.MinValue, thMin = float.MaxValue, thMax = float.MinValue;
            double slopeSum = 0; int slopeN = 0; float slopeMax = 0f;
            for (int i = 0; i < 100; i++)
                for (int j = 0; j < 100; j++)
                {
                    double x = origin.x + i * 2.0, z = origin.z + j * 2.0;
                    var col = VoxelPatchGeology.EvalColumn(gp, x, z);
                    int sc = VoxelPatchGeology.Classify(gp, col, 0.05f, x, origin.y, z);
                    if (sc == VoxelPatchGeology.Regolith) nReg++; else if (sc == VoxelPatchGeology.Sediment) nSed++;
                    n++;
                    tMin = Mathf.Min(tMin, col.basaltTop); tMax = Mathf.Max(tMax, col.basaltTop);
                    float th = col.basaltBottom - col.basaltTop; thMin = Mathf.Min(thMin, th); thMax = Mathf.Max(thMax, th);
                    if (i + 1 < 100)
                    {
                        var c2 = VoxelPatchGeology.EvalColumn(gp, x + 2.0, z);
                        float sl = Mathf.Abs(Mathf.Atan((c2.basaltTop - col.basaltTop) / 2f) * Mathf.Rad2Deg);
                        slopeSum += sl; slopeN++; slopeMax = Mathf.Max(slopeMax, sl);
                    }
                }
            Check(nReg > n / 10 && nSed > n / 10, $"geology: surface class varies across positions (regolith {nReg}, sediment {nSed} of {n} columns at 5 cm depth)");
            Check(tMax - tMin > 2f && tMin > 0.5f, $"geology: basalt top depth varies {F(tMin)} to {F(tMax)} m across the square");
            Check(thMin >= 0.7499f && thMax <= 1.2501f, $"geology: basalt thickness {F(thMin)}-{F(thMax)} m (0.75-1.25)");
            float meanSlope = (float)(slopeSum / slopeN);
            Check(meanSlope > 7f && meanSlope < 9f && slopeMax < 22f, $"geology: basalt tilt along x averages {F(meanSlope)} deg (max {F(slopeMax)}), mean about 8, steepest 2 m segments under 22");

            // (d) + (e) dig strokes keep every class; dug-wall vertices carry the class
            var cd = Flat(); cd.planetOrigin = origin;
            var pd = Generate(MakeRendered ?? Make, cd);
            ulong before = pd.ComputeClassHash();
            for (int k = 0; k < 10; k++) pd.Dig(new Vector3(16f, 9.5f - 0.75f * k, 16f), 1.5f, 1f);
            Pump(pd);
            ulong after = pd.ComputeClassHash();
            Check(before == after, $"geology: ten dig strokes leave the class hash unchanged ({before:X16} -> {after:X16})");
            if (MakeRendered != null)
            {
                var lo = new List<Vector4>(); var hi = new List<Vector4>(); var vs = new List<Vector3>();
                int wall = 0, good = 0, none = 0; var hist = new int[8];
                foreach (var mf in pd.Root.GetComponentsInChildren<MeshFilter>())
                {
                    var m = mf.sharedMesh; if (m == null || m.vertexCount == 0) continue;
                    m.GetVertices(vs); m.GetUVs(2, lo); m.GetUVs(3, hi);
                    if (lo.Count != vs.Count || hi.Count != vs.Count) continue;
                    for (int v = 0; v < vs.Count; v++)
                    {
                        var lp = pd.Root.InverseTransformPoint(mf.transform.TransformPoint(vs[v]));
                        if (lp.y > 9.6f || lp.y < 3.2f || Mathf.Abs(lp.x - 16f) > 1.2f || Mathf.Abs(lp.z - 16f) > 1.2f) continue;
                        wall++;
                        float[] w = { lo[v].x, lo[v].y, lo[v].z, lo[v].w, hi[v].x, hi[v].y, hi[v].z, hi[v].w };
                        float sum = 0f; int arg = 0; for (int c = 0; c < 8; c++) { sum += w[c]; if (w[c] > w[arg]) arg = c; }
                        if (sum > 0.99f && sum < 1.01f) { good++; hist[arg]++; } else if (sum < 0.5f) none++;
                    }
                }
                int distinct = 0; for (int c = 1; c <= 4; c++) if (hist[c] > 0) distinct++;
                Info($"geology: shaft wall vertices {wall}: one-hot {good}, no class data {none}; by class spoil {hist[0]}, regolith {hist[1]}, sediment {hist[2]}, basalt {hist[3]}, iron ore {hist[4]}");
                Check(wall > 200 && good >= wall * 0.98f && none == 0 && distinct >= 2, $"geology: dug-wall vertices carry the class one-hot in the mesh ({good} of {wall}; {distinct} different strata seen)");
                // (e2) rim: vertices of the pit ground near the undug surface (the lip where the dug mesh meets the moon / blend ring)
                int rim = 0, rimGood = 0, rimNone = 0, rimMatch = 0, allNone = 0, allV = 0;
                foreach (var mf in pd.Root.GetComponentsInChildren<MeshFilter>())
                {
                    var m = mf.sharedMesh; if (m == null || m.vertexCount == 0) continue;
                    m.GetVertices(vs); m.GetUVs(2, lo); m.GetUVs(3, hi);
                    if (lo.Count != vs.Count || hi.Count != vs.Count) continue;
                    for (int v = 0; v < vs.Count; v++)
                    {
                        var lp = pd.Root.InverseTransformPoint(mf.transform.TransformPoint(vs[v]));
                        float sum = lo[v].x + lo[v].y + lo[v].z + lo[v].w + hi[v].x;
                        allV++; if (sum < 0.5f) allNone++;
                        float gh = pd.GroundHeightAt(lp.x, lp.z);
                        float rad = Mathf.Sqrt((lp.x - 16f) * (lp.x - 16f) + (lp.z - 16f) * (lp.z - 16f));
                        if (lp.y < gh - 0.3f || lp.y > gh + 0.3f || rad < 1.0f || rad > 4f) continue;
                        rim++;
                        if (sum < 0.5f) { rimNone++; continue; }
                        rimGood++;
                        float[] w = { lo[v].x, lo[v].y, lo[v].z, lo[v].w, hi[v].x };
                        int arg = 0; for (int c = 1; c < 5; c++) if (w[c] > w[arg]) arg = c;
                        int geo = VoxelPatchGeology.ClassAt(gp, origin.x + lp.x, origin.y + lp.y, origin.z + lp.z, origin.y + gh);
                        if (geo == VoxelPatchGeology.Spoil) geo = VoxelPatchGeology.ClassAt(gp, origin.x + lp.x, origin.y + lp.y - 0.15, origin.z + lp.z, origin.y + gh);
                        if (geo == VoxelPatchGeology.Spoil) geo = VoxelPatchGeology.Regolith;
                        if (arg == geo) rimMatch++;
                    }
                }
                Info($"geology: rim vertices {rim}: with class {rimGood}, no class data {rimNone}, class = geology {rimMatch}; whole mesh {allV} vertices, no class data {allNone}");
                Check(rim > 50 && rimNone == 0 && rimMatch >= rim * 0.95f && allNone == 0, $"geology: pit-rim vertices carry the class ({rimGood} of {rim}), matching the geology function ({rimMatch}); mesh vertices without class data {allNone}");
            }
#if UNITY_EDITOR
            // (f) the pit shader (geology class textures + F10 strata debug colours, keyword _VX_STRATA) compiles (every pass, synchronously) with no errors
            {
                var sh = Shader.Find("Xenoarch/Experimental/Mega Lit DigClip");   // strata textures + F10 debug colours live here since 10 Dec 2026
                int errs = -1; bool compiled = false; string first = "shader not found";
                if (sh != null)
                {
                    var mt = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
                    mt.EnableKeyword("_VX_STRATA");
                    compiled = true;
                    for (int i = 0; i < mt.passCount; i++) { UnityEditor.ShaderUtil.CompilePass(mt, i, true); compiled &= UnityEditor.ShaderUtil.IsPassCompiled(mt, i); }
                    errs = 0; first = "";
                    foreach (var msg in UnityEditor.ShaderUtil.GetShaderMessages(sh))
                        if (msg.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error) { errs++; if (first.Length == 0) first = msg.message + " @" + msg.file + ":" + msg.line; }
                    UnityEngine.Object.DestroyImmediate(mt);
                }
                    Check(errs == 0 && compiled, $"geology: the pit shader (strata textures) compiles ({errs} errors, passes compiled {compiled}) {first}");
            }
#endif
            Release(pd);
        }        // ---------------------------------------------------------------------------------------------------------------
        // 13. Tool strength (9 Dec 2026, "Shift + mouse scroll increases amounts ... start with 10%"; moved to Ctrl on 10 Dec 2026). The strength (0..100 %) is the share
        //     of the full stroke's material; the Digger intensity comes from the measured curve (VoxelPatchDigAim.DigIntensityFor).
        //     One anchored tap on flat ground at 10, 50 and 100 %, a held press (1 s = 15 strokes, with the strength's repeat cap) and
        //     add taps; plus the Ctrl+scroll step rule.
        // ---------------------------------------------------------------------------------------------------------------
        void ToolStrength()
        {
            var cfg = Flat(1.5f, 3f);
            var p = Make(cfg);
            try
            {
                float vs = cfg.voxelSize, vv = vs * vs * vs, g = cfg.baseHeight, mid = cfg.sizeMeters.x * 0.5f, r = 1f, reach = 14f;
                float a = Mathf.Asin(1.7f / 6f);
                var target = new Vector3(mid, g, mid);
                var eye = p.Root.TransformPoint(target + new Vector3(-Mathf.Cos(a) * 6f, Mathf.Sin(a) * 6f, 0f));
                var ray = new Ray(eye, (p.Root.TransformPoint(target) - eye).normalized);
                var tap = new float[3]; var hold = new float[3]; var addTap = new float[3];
                int[] pcts = { 10, 50, 100 };
                var sb = new StringBuilder();
                for (int s = 0; s < 3; s++)
                {
                    float k = VoxelPatchDigAim.DigIntensityFor(pcts[s] / 100f);
                    for (int mode = 0; mode < 3; mode++)
                    {
                        p.BeginGenerate(); Pump(p);
                        int s0 = SolidNear(p, mid, mid, 4f);
                        var press = new VoxelPatchDigPress { maxRepeats = VoxelPatchDigAim.MaxRepeatsFor(pcts[s] / 100f) };
                        int strokes = mode == 0 ? 1 : 15;
                        for (int i = 0; i < strokes; i++)
                        {
                            bool ok = p.Raycast(ray, reach + 2.5f * r, out var hit);
                            if (mode < 2)
                            {
                                if (!press.Resolve(ray, ok, ok ? hit.point : Vector3.zero, ok ? hit.normal : Vector3.up, r, reach + 2.5f * r, out var at, out var an, out _)) continue;
                                p.Dig(p.Root.InverseTransformPoint(VoxelPatchDigAim.Centre(at, an, r)), r, k);
                            }
                            else
                            {
                                if (!ok) continue;
                                var hl = p.Root.InverseTransformPoint(hit.point); var nl = p.Root.InverseTransformDirection(hit.normal);
                                p.Add(hl - nl.normalized * (r * VoxelPatch.AddSinkFraction), r, VoxelPatchDigAim.AddIntensityFor(pcts[s] / 100f));
                            }
                            Pump(p);
                        }
                        float v = (SolidNear(p, mid, mid, 4f) - s0) * vv;
                        if (mode == 0) tap[s] = -v; else if (mode == 1) hold[s] = -v; else addTap[s] = v;
                    }
                    sb.Append($" {pcts[s]}% (intensity {k:0.00}): tap {tap[s]:0.000}, 1 s hold {hold[s]:0.000}, add tap {addTap[s]:0.000} m3;");
                }
                float full = tap[2];
                bool mono = tap[0] < tap[1] && tap[1] <= full;
                bool t10 = tap[0] >= 0.04f * full && tap[0] <= 0.2f * full;
                bool t50 = tap[1] >= 0.35f * full && tap[1] <= 0.65f * full;
                int s1 = VoxelPatchDigAim.StepStrengthPercent(10, 1), s2 = VoxelPatchDigAim.StepStrengthPercent(10, -1), s3 = VoxelPatchDigAim.StepStrengthPercent(9, -1),
                    s4 = VoxelPatchDigAim.StepStrengthPercent(9, 1), s5 = VoxelPatchDigAim.StepStrengthPercent(100, 1), s6 = VoxelPatchDigAim.StepStrengthPercent(0, -1),
                    s7 = VoxelPatchDigAim.StepStrengthPercent(15, -1);
                bool steps = s1 == 15 && s2 == 9 && s3 == 8 && s4 == 10 && s5 == 100 && s6 == 0 && s7 == 10;
                Check(mono && t10 && t50 && steps && Mathf.Abs(VoxelPatchDigAim.DigIntensityFor(1f) - VoxelPatchDigAim.DigIntensity) < 1e-4f,
                    $"tool strength (share of the full tap {full:0.000} m3):" + sb + $" steps 10+ {s1}, 10- {s2}, 9- {s3}, 9+ {s4}, 100+ {s5}, 0- {s6}, 15- {s7}");
            }
            finally { Release(p); }
        }
        // ---------------------------------------------------------------------------------------------------------------
        // 17. Size and strength independent (Anthony, 10 Dec 2026: "the size of the tool and the strength are two different things").
        //     Size sets the width of the bite, strength how much is removed within that width (bite depth). One anchored dig tap on fresh
        //     flat ground at r 0.5, 1 and 3 m (max) x 1 % and 100 %. Iso (mesh) volume removed, depth at the centre, width = span of the
        //     columns dropped more than 5 cm. Asserts: at a fixed size, volume and depth grow with strength (1 % well under 100 %); at a
        //     fixed strength, width grows with size; 1 % at r 3 m is a shallow scrape (depth under 0.5 m and under a third of 100 %'s);
        //     brushes of 1 m or less keep the old intensity (scale 1).
        // ---------------------------------------------------------------------------------------------------------------
        void SizeStrengthIndependent()
        {
            var cfg = Flat(1.5f, 3f);
            var p = Make(cfg);
            try
            {
                float g = cfg.baseHeight, mid = cfg.sizeMeters.x * 0.5f, reach = 14f;
                float a = Mathf.Asin(1.7f / 6f);
                var target = new Vector3(mid, g, mid);
                var eye = p.Root.TransformPoint(target + new Vector3(-Mathf.Cos(a) * 6f, Mathf.Sin(a) * 6f, 0f));
                var ray = new Ray(eye, (p.Root.TransformPoint(target) - eye).normalized);
                float[] radii = { 0.5f, 1f, 3f }; int[] pcts = { 1, 100 };
                var vol = new float[3, 2]; var dep = new float[3, 2]; var wid = new float[3, 2];
                for (int ri = 0; ri < 3; ri++)
                for (int si = 0; si < 2; si++)
                {
                    float r = radii[ri], s01 = pcts[si] / 100f;
                    p.BeginGenerate(); Pump(p);
                    float h0 = IsoVolume(p, mid, mid, r + 2f);
                    bool ok = p.Raycast(ray, reach + 2.5f * r, out var hit);
                    var press = new VoxelPatchDigPress { maxRepeats = VoxelPatchDigAim.MaxRepeatsFor(s01) };
                    if (press.Resolve(ray, ok, ok ? hit.point : Vector3.zero, ok ? hit.normal : Vector3.up, r, reach + 2.5f * r, out var at, out var an, out _))
                        p.Dig(p.Root.InverseTransformPoint(VoxelPatchDigAim.Centre(at, an, r)), r, VoxelPatchDigAim.DigIntensityFor(s01));
                    Pump(p);
                    vol[ri, si] = -(IsoVolume(p, mid, mid, r + 2f) - h0);
                    dep[ri, si] = g - GroundAt(p, mid, mid);
                    float xmin = 1e9f, xmax = -1e9f;
                    for (float x = mid - r - 1f; x <= mid + r + 1f; x += 0.05f)
                        if (g - GroundAt(p, x, mid) > 0.05f) { xmin = Mathf.Min(xmin, x); xmax = Mathf.Max(xmax, x); }
                    wid[ri, si] = xmax >= xmin ? xmax - xmin : 0f;
                }
                var sb = new StringBuilder();
                for (int ri = 0; ri < 3; ri++)
                    for (int si = 0; si < 2; si++)
                        sb.Append($" r {radii[ri]:0.0} m {pcts[si]}%: iso {vol[ri, si]:0.000} m3, depth {dep[ri, si]:0.00} m, width {wid[ri, si]:0.00} m;");
                bool strengthScales = true, widthScales = true;
                for (int ri = 0; ri < 3; ri++)
                {
                    if (!(vol[ri, 0] < 0.5f * vol[ri, 1] && dep[ri, 0] < dep[ri, 1])) strengthScales = false;
                    if (ri > 0 && !(wid[ri, 0] > wid[ri - 1, 0] && wid[ri, 1] > wid[ri - 1, 1])) widthScales = false;
                }
                bool shallow = dep[2, 0] < 0.5f && dep[2, 0] < dep[2, 1] / 3f;
                Check(strengthScales && widthScales && shallow,
                    "size vs strength, one anchored dig tap:" + sb + $" strength scales volume/depth at fixed size {strengthScales}, width scales with size {widthScales}, 1 % at r 3 m shallow {shallow}");
            }
            finally { Release(p); }
        }
        // ---------------------------------------------------------------------------------------------------------------
        // 14. Add vs dig at the same tool strength (Anthony, 10 Dec 2026: add should behave like remove: small at low strength, growing
        //     smoothly with the setting, no flat floor). One anchored tap of each on fresh flat ground at 1, 5, 10, 25, 50, 75, 100 %.
        //     Per stroke: voxel count (solid samples, v < 0: the bench measure; on ground lying exactly on a sample layer every add tips
        //     those ~45 zero samples to a tiny negative value, a 0.70 m3 counting artifact), iso volume (move of the top zero crossing of
        //     the interpolated SDF x column area: the volume the mesh gains or loses, what the player sees) and, for add, the steepest
        //     0.25 m slope of the bump (the player's controller limit is 50 degrees).
        //     Asserts: add iso at 1 % <= 0.2 m3; add iso rises strictly through 100 %; add is the same order as dig (0.15..0.7 of its iso);
        //     bump slope never above that of intensity 1 (the play-tested bump) and under the player's limit; the 605b31b7 curve
        //     (dig intensity 3 at 100 %) is measured for comparison.
        // ---------------------------------------------------------------------------------------------------------------
        void AddMatchesDig()
        {
            var cfg = Flat(1.5f, 3f);
            var p = Make(cfg);
            try
            {
                float vs = cfg.voxelSize, vv = vs * vs * vs, g = cfg.baseHeight, mid = cfg.sizeMeters.x * 0.5f, r = 1f, reach = 14f;
                float a = Mathf.Asin(1.7f / 6f);
                var target = new Vector3(mid, g, mid);
                var eye = p.Root.TransformPoint(target + new Vector3(-Mathf.Cos(a) * 6f, Mathf.Sin(a) * 6f, 0f));
                var ray = new Ray(eye, (p.Root.TransformPoint(target) - eye).normalized);
                int[] pcts = { 1, 5, 10, 25, 50, 75, 100 };
                int n = pcts.Length;
                var digVox = new float[n]; var addVox = new float[n]; var digIso = new float[n]; var addIso = new float[n]; var addSlope = new float[n];

                // mode 0 = dig at strength, 1 = add at strength (AddIntensityFor), 2 = add at an explicit intensity (comparison runs).
                void Stroke(int mode, float strength01, float explicitK, out float vox, out float iso, out float slope)
                {
                    p.BeginGenerate(); Pump(p);
                    int s0 = SolidNear(p, mid, mid, 4f);
                    float h0 = IsoVolume(p, mid, mid, 4f);
                    bool ok = p.Raycast(ray, reach + 2.5f * r, out var hit);
                    if (mode == 0)
                    {
                        var press = new VoxelPatchDigPress { maxRepeats = VoxelPatchDigAim.MaxRepeatsFor(strength01) };
                        if (press.Resolve(ray, ok, ok ? hit.point : Vector3.zero, ok ? hit.normal : Vector3.up, r, reach + 2.5f * r, out var at, out var an, out _))
                            p.Dig(p.Root.InverseTransformPoint(VoxelPatchDigAim.Centre(at, an, r)), r, VoxelPatchDigAim.DigIntensityFor(strength01));
                    }
                    else if (ok)
                    {
                        var hl = p.Root.InverseTransformPoint(hit.point); var nl = p.Root.InverseTransformDirection(hit.normal);
                        p.AddAtSurface(hl, nl, r, mode == 1 ? VoxelPatchDigAim.AddIntensityFor(strength01) : explicitK);
                    }
                    Pump(p);
                    float sign = mode == 0 ? -1f : 1f;
                    vox = sign * (SolidNear(p, mid, mid, 4f) - s0) * vv;
                    iso = sign * (IsoVolume(p, mid, mid, 4f) - h0);
                    slope = mode == 0 ? 0f : MaxSlopeDeg(p, mid, mid, 2.5f, out _);
                }

                for (int s = 0; s < n; s++)
                {
                    Stroke(0, pcts[s] / 100f, 0f, out digVox[s], out digIso[s], out _);
                    Stroke(1, pcts[s] / 100f, 0f, out addVox[Mathf.Min(s, n - 1)], out addIso[s], out addSlope[s]);
                }
                Stroke(2, 1f, 1f, out float refVox, out float refIso, out float refSlope);          // intensity 1: the play-tested bump
                Stroke(2, 1f, 3f, out float oldVox, out float oldIso, out float oldSlope);          // 605b31b7: dig intensity 3 at 100 %

                var sb = new StringBuilder();
                bool mono = true, order = true, slopeOk = true, voxMono = true;
                for (int s = 0; s < n; s++)
                {
                    float ratio = digIso[s] > 1e-4f ? addIso[s] / digIso[s] : 0f;
                    if (s > 0 && addIso[s] <= addIso[s - 1] + 1e-3f) mono = false;
                    if (s > 0 && addVox[s] < addVox[s - 1] - 1e-4f) voxMono = false;
                    if (ratio < 0.15f || ratio > 0.7f) order = false;
                    if (addSlope[s] > refSlope + 0.3f || addSlope[s] > 50f) slopeOk = false;
                    sb.Append($" {pcts[s]}% (k {VoxelPatchDigAim.AddIntensityFor(pcts[s] / 100f):0.00}): iso dig {digIso[s]:0.000} add {addIso[s]:0.000} ({ratio:P0}), voxel dig {digVox[s]:0.000} add {addVox[s]:0.000}, add slope {addSlope[s]:0.0} deg;");
                }
                bool low = addIso[0] <= 0.2f;
                Check(low && mono && order && slopeOk && voxMono,
                    "add vs dig, one anchored tap each:" + sb + $" reference add at intensity 1: iso {refIso:0.000}, voxel {refVox:0.000}, slope {refSlope:0.0} deg; 605b31b7 curve (intensity 3): iso {oldIso:0.000}, voxel {oldVox:0.000}, slope {oldSlope:0.0} deg;" +
                    $" add iso at 1% <= 0.2 {low}, strictly rising {mono}, same order as dig {order}, slope <= reference and <= 50 {slopeOk}, voxel count non-decreasing {voxMono}");
            }
            finally { Release(p); }
        }
        // ---------------------------------------------------------------------------------------------------------------
        // 15. Hold-to-repeat (Anthony, 10 Dec 2026): a tap is one stroke; held still, strokes repeat at VoxelPatchHoldRepeat.DefaultRate,
        //     each re-anchored on the current surface under the aim, so the anchor depth increases step by step (never along the view line).
        // ---------------------------------------------------------------------------------------------------------------
        void HoldRepeat()
        {
            // Timing: held still for N repeats; every tick is a frame at 60 Hz. Expect the first stroke at once, then one per period, none while moving.
            var hold = new VoxelPatchHoldRepeat();
            int fired = 0; float t = 0f, dt = 1f / 60f, rate = VoxelPatchHoldRepeat.DefaultRate, lastAt = 0f, minGap = 9f, maxGap = 0f;
            hold.Note(0f, rate); fired = 1;
            for (int i = 0; i < 600 && fired < 9; i++)
            {
                t += dt;
                if (hold.IsStill && hold.Due(t)) { if (fired > 0) { minGap = Mathf.Min(minGap, t - lastAt); maxGap = Mathf.Max(maxGap, t - lastAt); } lastAt = t; hold.Note(t, rate); fired++; }
            }
            bool timing = fired == 9 && minGap >= 1f / rate - 1e-4f && maxGap <= 1f / rate + 2f * dt;
            var moving = new VoxelPatchHoldRepeat(); moving.Note(0f, rate); moving.NoteMove(5f, 1f);
            bool movingNoRepeat = !moving.IsStill;
            bool released = true; { var h2 = new VoxelPatchHoldRepeat(); h2.Note(0f, rate); h2.Release(); released = !h2.IsStill; }

            // Geometry: N dig repeats and N add repeats at 50 %, each re-anchored on the current surface under the same view ray.
            var cfg = Flat(1.5f, 3f);
            var p = Make(cfg);
            try
            {
                float g = cfg.baseHeight, mid = cfg.sizeMeters.x * 0.5f, r = 1f, reach = 14f;
                float ang = Mathf.Asin(1.7f / 6f);
                var tgt = new Vector3(mid, g, mid);
                var eye = p.Root.TransformPoint(tgt + new Vector3(-Mathf.Cos(ang) * 6f, Mathf.Sin(ang) * 6f, 0f));
                var ray = new Ray(eye, (p.Root.TransformPoint(tgt) - eye).normalized);
                const int N = 6;
                var digDepth = new float[N]; var addRise = new float[N];
                p.BeginGenerate(); Pump(p);
                for (int i = 0; i < N; i++)
                {
                    bool ok = p.Raycast(ray, reach + 2.5f * r, out var hit);
                    if (!ok) break;
                    digDepth[i] = g - p.Root.InverseTransformPoint(hit.point).y;                       // anchor depth below the original ground
                    var press = new VoxelPatchDigPress { maxRepeats = VoxelPatchDigAim.MaxRepeatsFor(0.5f) };   // re-anchored: a fresh press each repeat
                    if (press.Resolve(ray, true, hit.point, hit.normal, r, reach + 2.5f * r, out var at, out var an, out _))
                        p.Dig(p.Root.InverseTransformPoint(VoxelPatchDigAim.Centre(at, an, r)), r, VoxelPatchDigAim.DigIntensityFor(0.5f));
                    Pump(p);
                }
                p.BeginGenerate(); Pump(p);
                for (int i = 0; i < N; i++)
                {
                    bool ok = p.Raycast(ray, reach + 2.5f * r, out var hit);
                    if (!ok) break;
                    addRise[i] = p.Root.InverseTransformPoint(hit.point).y - g;                        // anchor height above the original ground
                    p.AddAtSurface(p.Root.InverseTransformPoint(hit.point), p.Root.InverseTransformDirection(hit.normal), r, VoxelPatchDigAim.AddIntensityFor(0.5f));
                    Pump(p);
                }
                bool digMono = true, addMono = true;
                for (int i = 1; i < N; i++) { if (digDepth[i] <= digDepth[i - 1] + 1e-3f) digMono = false; if (addRise[i] <= addRise[i - 1] + 1e-3f) addMono = false; }
                var sb = new StringBuilder(" dig anchor depth m:"); for (int i = 0; i < N; i++) sb.Append($" {digDepth[i]:0.00}");
                sb.Append("; add anchor height m:"); for (int i = 0; i < N; i++) sb.Append($" {addRise[i]:0.00}");
                Check(timing && movingNoRepeat && released && digMono && addMono,
                    $"hold-to-repeat at {rate:0.0}/s: 9 strokes in order, gaps {minGap:0.000}..{maxGap:0.000} s (ok {timing}), no repeat while moving {movingNoRepeat}, release stops {released}; {N} repeats each, anchor strictly deeper (dig) {digMono} / higher (add) {addMono};" + sb);
            }
            finally { Release(p); }
        }
        /// <summary>Sum over columns (voxel columns within h of (cx, cz)) of the top zero crossing of the SDF, linear between samples,
        /// x column area. Differences between two states give the mesh volume removed or added.</summary>
        static float IsoVolume(VoxelPatch p, float cx, float cz, float h)
        {
            float vs = p.Config.voxelSize;
            int ny = Mathf.RoundToInt(p.Config.sizeMeters.y / vs);
            int x0 = Mathf.FloorToInt((cx - h) / vs), x1 = Mathf.CeilToInt((cx + h) / vs);
            int z0 = Mathf.FloorToInt((cz - h) / vs), z1 = Mathf.CeilToInt((cz + h) / vs);
            double sum = 0;
            for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
            {
                float top = float.NaN;
                for (int y = ny; y >= 1; y--)
                {
                    float v1 = p.VoxelValueAt(new int3(x, y, z)), v0 = p.VoxelValueAt(new int3(x, y - 1, z));
                    if (float.IsNaN(v0) || float.IsNaN(v1)) continue;
                    if (v0 < 0f && v1 >= 0f) { top = ((y - 1) + (0f - v0) / (v1 - v0)) * vs; break; }
                }
                if (!float.IsNaN(top)) sum += top;
            }
            return (float)(sum * vs * vs);
        }
        // ---------------------------------------------------------------------------------------------------------------
        // 12. Dig size vs aim distance and angle (9 Dec 2026, "it dug smaller sizes further away, up close it's a huge dig"). A camera ray
        //     from 2, 6, 10 and 13.9 m (standing eye 1.7 m, steep 60 deg, grazing 8 deg) at flat ground, r 1 m, strokes re-aimed every
        //     stroke like a held mouse button (VoxelPatchDigPress, VoxelPatchDigAim strength): a tap and a 1 s hold (15 strokes) must remove
        //     the same volume everywhere, the hold no more than the preview sphere's part in the ground, the tap most of it.
        // ---------------------------------------------------------------------------------------------------------------
        void DigSize()
        {
            var cfg = Flat(1.5f, 3f);
            var p = Make(cfg);
            try
            {
                float vs = cfg.voxelSize, vv = vs * vs * vs, g = cfg.baseHeight, mid = cfg.sizeMeters.x * 0.5f, r = 1f, reach = 14f;
                // the sphere's part below flat ground when its centre is SinkFraction x r under it
                float hcap = r - r * VoxelPatchDigAim.SinkFraction;
                float ideal = 4f / 3f * Mathf.PI * r * r * r - Mathf.PI * hcap * hcap * (3f * r - hcap) / 3f;
                float tMin = float.MaxValue, tMax = 0f, hMin = float.MaxValue, hMax = 0f; int skipped = 0, misses = 0;
                var sb = new StringBuilder();
                foreach (float L in new[] { 2f, 6f, 10f, 13.9f })
                foreach (float ang in new[] { Mathf.Asin(Mathf.Min(1f, 1.7f / L)) * Mathf.Rad2Deg, 60f, 8f })
                {
                    p.BeginGenerate(); Pump(p);
                    float a = ang * Mathf.Deg2Rad;
                    var target = new Vector3(mid, g, mid);
                    var eye = p.Root.TransformPoint(target + new Vector3(-Mathf.Cos(a) * L, Mathf.Sin(a) * L, 0f));
                    var ray = new Ray(eye, (p.Root.TransformPoint(target) - eye).normalized);
                    int s0 = SolidNear(p, mid, mid, 4f), sTap = s0;
                    var press = new VoxelPatchDigPress();
                    for (int i = 0; i < 15; i++)
                    {
                        bool ok = p.Raycast(ray, press.active ? reach + 2.5f * r : reach, out var hit);
                        if (!ok && !press.active) { misses++; continue; }
                        if (!press.Resolve(ray, ok, ok ? hit.point : Vector3.zero, ok ? hit.normal : Vector3.up, r, reach + 2.5f * r, out var at, out var an, out _)) { skipped++; continue; }
                        p.Dig(p.Root.InverseTransformPoint(VoxelPatchDigAim.Centre(at, an, r)), r, VoxelPatchDigAim.DigIntensity);
                        Pump(p);
                        if (i == 0) sTap = SolidNear(p, mid, mid, 4f);
                    }
                    float tap = (s0 - sTap) * vv, held = (s0 - SolidNear(p, mid, mid, 4f)) * vv;
                    tMin = Mathf.Min(tMin, tap); tMax = Mathf.Max(tMax, tap); hMin = Mathf.Min(hMin, held); hMax = Mathf.Max(hMax, held);
                    sb.Append($" {L:0.#}m/{ang:0}deg {tap:0.00}/{held:0.00}");
                }
                Check(misses == 0 && hMax <= hMin * 1.1f && tMax <= tMin * 1.1f && hMax <= ideal * 1.15f && tMin >= 0.7f * hMin,
                    $"dig size: tap {F(tMin)}..{F(tMax)} m3, 1 s hold {F(hMin)}..{F(hMax)} m3 over 12 aims (preview sphere in the ground {F(ideal)} m3; " +
                    $"before the fix the hold ranged 1.25..12.48 m3); {skipped} held strokes skipped as already dug; tap/hold per aim:{sb}");
            }
            finally { Release(p); }
        }

        static int SolidNear(VoxelPatch p, float cx, float cz, float h)
        {
            int n = 0, ny = Mathf.RoundToInt(p.Config.sizeMeters.y / p.Config.voxelSize);
            int x0 = Mathf.FloorToInt((cx - h) / p.Config.voxelSize), x1 = Mathf.CeilToInt((cx + h) / p.Config.voxelSize);
            int z0 = Mathf.FloorToInt((cz - h) / p.Config.voxelSize), z1 = Mathf.CeilToInt((cz + h) / p.Config.voxelSize);
            for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
            for (int y = 0; y <= ny; y++)
            {
                float v = p.VoxelValueAt(new int3(x, y, z));
                if (!float.IsNaN(v) && v < 0f) n++;
            }
            return n;
        }
        // ---------------------------------------------------------------------------------------------------------------
        // 11. Aim warm-up (9 Dec 2026): the standby patch has no collision until it is committed; the steady-aim timer, grace timer, the one
        //     queued first stroke, its cancel rules, generation ids and the first-stroke gate (pure logic, VoxelPatchAimWarmup).
        // ---------------------------------------------------------------------------------------------------------------
        void AimWarmup()
        {
            var cfg = Flat(1.5f, 8f);
            var p = Make(cfg);
            try
            {
                p.CollidersSuspended = true;
                p.BeginGenerate(); Pump(p);
                float mid = p.Config.sizeMeters.x * 0.5f;
                float gOff = GroundAt(p, mid, mid);
                p.CollidersSuspended = false;
                Physics.SyncTransforms();
                float gOn = GroundAt(p, mid, mid);
                Check(float.IsNaN(gOff) && !float.IsNaN(gOn) && Mathf.Abs(gOn - cfg.baseHeight) < 0.1f,
                    $"aim warm-up: a standby patch is built with no collision ({F(gOff)}), and committing it switches the colliders on in one call (ground {F(gOn)} m, expected {F(cfg.baseHeight)} m)");
            }
            finally { Release(p); }

            // Re-match rebuild (fall-through, 9 Dec 2026 playtest): a standby rebuilt from a changed height grid while its colliders are
            // suspended must have full collision once committed, exactly like a first build.
            {
                var rc = Flat(1.5f, 8f);
                var rp = Make(rc);
                try
                {
                    rp.ReleaseBackMeshes = true; rp.RenderOnlyEditedChunks = true; rp.EnableAlteredColumnTracking();
                    float vs = rc.voxelSize; int res = Mathf.RoundToInt(rc.sizeMeters.x / vs) + 1;
                    var hg = new float[res * res];
                    for (int i = 0; i < hg.Length; i++) hg[i] = rc.baseHeight;
                    rp.CollidersSuspended = true;
                    rp.SetHeightGrid(hg, res, res, vs);
                    rp.BeginGenerate(); Pump(rp);
                    int b1 = rp.BatchesCompleted;
                    float mid = rc.sizeMeters.x * 0.5f;
                    for (int iz = 0; iz < res; iz++) for (int ix = 0; ix < res; ix++)
                        if (Mathf.Abs(ix * vs - mid) < 2f && Mathf.Abs(iz * vs - mid) < 2f) hg[iz * res + ix] = rc.baseHeight + 0.3f;
                    rp.SetHeightGrid(hg, res, res, vs);
                    rp.BeginGenerate(); Pump(rp);
                    float off = GroundAt(rp, mid, mid);
                    rp.CollidersSuspended = false; Physics.SyncTransforms();
                    float gm = GroundAt(rp, mid, mid), ge = GroundAt(rp, mid - 5f, mid + 4f);
                    int enabled = rp.EnabledColliderCount, empty = rp.EmptyColliderMeshes, stale = rp.StaleColliderMeshes, mism = rp.VisualPhysicsMismatches();
                    int again = rp.RefreshColliders(true); Physics.SyncTransforms();
                    float gm2 = GroundAt(rp, mid, mid);
                    Check(float.IsNaN(off) && Mathf.Abs(gm - (rc.baseHeight + 0.3f)) < 0.1f && Mathf.Abs(ge - rc.baseHeight) < 0.1f && rp.BatchesCompleted > b1
                          && empty == 0 && stale == 0 && mism == 0 && again == enabled && Mathf.Abs(gm2 - gm) < 0.01f,
                        $"re-match rebuild: a suspended standby rebuilt from a new height grid gets full collision on commit (suspended {F(off)}, centre {F(gm)} m expected {F(rc.baseHeight + 0.3f)}, side {F(ge)} m, " +
                        $"{enabled} colliders on, {empty} empty, {stale} stale, {mism} visual/physics mismatches, forced re-sync {again} on and centre {F(gm2)} m, batches {b1}->{rp.BatchesCompleted})");
                }
                finally { Release(rp); }
            }
            // Fall-through fix: moon cut gate and refused warm-up backoff.
            {
                var C = VoxelPatchAimWarmup.CutStep.Cut; var W = VoxelPatchAimWarmup.CutStep.Wait; var R = VoxelPatchAimWarmup.CutStep.Retry; var A = VoxelPatchAimWarmup.CutStep.Abort;
                var k0 = VoxelPatchAimWarmup.CutDecision(true, 0f, false, 0.05f, 1f);
                var k1 = VoxelPatchAimWarmup.CutDecision(false, 0.01f, false, 0.05f, 1f);
                var k2 = VoxelPatchAimWarmup.CutDecision(false, 0.06f, false, 0.05f, 1f);
                var k3 = VoxelPatchAimWarmup.CutDecision(false, 0.5f, true, 0.05f, 1f);
                var k4 = VoxelPatchAimWarmup.CutDecision(false, 1.0f, true, 0.05f, 1f);
                var k5 = VoxelPatchAimWarmup.CutDecision(true, 0.9f, true, 0.05f, 1f);
                Check(k0 == C && k1 == W && k2 == R && k3 == W && k4 == A && k5 == C,
                    $"fall-through fix: the moon is cut only once the pit ground is verified; one collider re-sync, then the pit is cancelled with the moon intact ({k0} {k1} {k2} {k3} {k4} {k5})");
                var bo = new VoxelPatchAimWarmup();
                var sp = new Vector3(50f, 0f, 50f);
                bool b0 = bo.Blocked(sp, 7, 6f);
                bo.Refuse(sp, 7);
                bool b1 = bo.Blocked(sp + new Vector3(2f, 0f, 1f), 7, 6f);    // same spot, nothing changed: no retry
                bool b2 = bo.Blocked(sp + new Vector3(7f, 0f, 0f), 7, 6f);    // aim moved well away: cleared
                bool b3 = bo.Blocked(sp, 7, 6f);                               // cleared for good
                bo.Refuse(sp, 7);
                bool b4 = bo.Blocked(sp, 8, 6f);                               // a pit was added / removed / committed: cleared
                Check(!b0 && b1 && !b2 && !b3 && !b4,
                    $"fall-through fix: a refused hover warm-up is not retried at the same spot until the aim moves 6 m away or the pits change ({b0} {b1} {b2} {b3} {b4})");
            }

            var w = new VoxelPatchAimWarmup();
            const float Steady = 0.25f, Dead = 0.75f;
            var a = new Vector3(10f, 0f, 10f);
            bool s0 = w.StepAim(0f, true, a, Steady, Dead);
            bool s1 = w.StepAim(0.2f, true, a + new Vector3(0.5f, 0f, 0f), Steady, Dead);      // jitter inside the dead zone keeps the timer
            bool s2 = w.StepAim(0.26f, true, a + new Vector3(0.3f, 0f, 0.3f), Steady, Dead);
            w.ConsumeSteady();
            bool s3 = w.StepAim(0.4f, true, a, Steady, Dead);                                   // used anchor does not fire again
            bool s4 = w.StepAim(0.5f, true, a + new Vector3(2f, 0f, 0f), Steady, Dead);         // moved: new anchor, timer restarts
            bool s5 = w.StepAim(0.7f, true, a + new Vector3(2f, 0f, 0f), Steady, Dead);
            bool s6 = w.StepAim(0.76f, true, a + new Vector3(2f, 0f, 0f), Steady, Dead);
            bool s7 = w.StepAim(0.8f, false, a, Steady, Dead);                                  // no valid aim resets
            bool s8 = w.StepAim(0.85f, true, a + new Vector3(2f, 0f, 0f), Steady, Dead);
            Check(!s0 && !s1 && s2 && !s3 && !s4 && !s5 && s6 && !s7 && !s8,
                $"aim warm-up: steady aim fires after {Steady} s inside a {Dead} m dead zone, once per spot, and restarts on a move or a lost aim ({s0} {s1} {s2} {s3} {s4} {s5} {s6} {s7} {s8})");

            var g = new VoxelPatchAimWarmup();
            bool g0 = g.StepGrace(0f, false, 2.5f), g1 = g.StepGrace(1.0f, false, 2.5f), g2 = g.StepGrace(1.5f, true, 2.5f);   // glance back at 1.5 s
            bool g3 = g.StepGrace(2.0f, false, 2.5f), g4 = g.StepGrace(4.4f, false, 2.5f), g5 = g.StepGrace(4.5f, false, 2.5f);
            Check(!g0 && !g1 && !g2 && !g3 && !g4 && g5, $"aim warm-up: an unused standby survives a glance away and back, and is dropped {2.5f} s after the aim left it ({g0} {g1} {g2} {g3} {g4} {g5})");

            var q = new VoxelPatchAimWarmup();
            int gen1 = q.NextGen();
            bool q0 = q.Queue(gen1, false, a, 0f), q1 = q.Queue(gen1, true, a, 0.1f);           // one queued action only
            bool keepAdd = !q.Q.add;
            bool c0 = q.ShouldCancel(false, true, a + new Vector3(1f, 0f, 0f), 2f);
            bool c1 = q.ShouldCancel(true, true, a, 2f), c2 = q.ShouldCancel(false, false, a, 2f), c3 = q.ShouldCancel(false, true, a + new Vector3(2.5f, 0f, 0f), 2f);
            Check(q0 && !q1 && keepAdd && !c0 && c1 && c2 && c3,
                $"aim warm-up: a click queues one first stroke (a second press does not replace it), kept while aimed within 2 m, cancelled when the tool is stowed, the aim is lost or moves away ({q0} {q1} {keepAdd} {c0} {c1} {c2} {c3})");

            int gen2 = q.NextGen();
            bool forOld = q.QueueFor(gen1), forNew = q.QueueFor(gen2);
            q.ClearQueue();
            q.Queue(gen2, true, a, 1f);
            bool staleAfter = q.QueueFor(gen1), newAfter = q.QueueFor(gen2);
            Check(gen2 == gen1 + 1 && forOld && !forNew && !staleAfter && newAfter,
                $"aim warm-up: generation ids - a click belongs only to its own target, a late completion of an older target never takes it (gens {gen1}/{gen2}: {forOld} {forNew} {staleAfter} {newAfter})");

            bool d0 = VoxelPatchAimWarmup.FirstStrokeDue(5f, -1f, 0.1f), d1 = VoxelPatchAimWarmup.FirstStrokeDue(5.05f, 5f, 0.1f), d2 = VoxelPatchAimWarmup.FirstStrokeDue(5.11f, 5f, 0.1f);
            Check(!d0 && !d1 && d2, $"aim warm-up: the queued first stroke waits for the confirmed handoff, then the 0.1 s delay ({d0} {d1} {d2})");
        }
        // ---------------------------------------------------------------------------------------------------------------
        // 9. Dig-anywhere (step 1). A dig site is a 32 x 32 x 16 m patch whose outer 8 m chunk ring is collider-only (edge wall 8 m).
        //    Checks: preparation is invisible (no renderer on, no mask cell) yet the whole footprint has collision; a stroke switches on
        //    only the chunks it touched and marks only the columns it altered; the options never change the voxels (same hash as a plain
        //    patch); back meshes are released; regenerating clears everything; plus the site-placement, mask-cell and cutout maths.
        // ---------------------------------------------------------------------------------------------------------------
        void DigAnywhere()
        {
            var cfg = Flat(1.5f, 8f);
            cfg.meshBuffers = 2;
            var a = (MakeRendered ?? Make)(cfg);
            var b = Make(Flat(1.5f, 8f));
            try
            {
                a.RenderOnlyEditedChunks = true;
                a.ReleaseBackMeshes = true;
                a.EnableAlteredColumnTracking();
                a.BeginGenerate(); Pump(a);
                b.BeginGenerate(); Pump(b);
                bool rendered = MakeRendered != null;
                if (!rendered) Info("dig-anywhere: no rendered-patch factory supplied, renderer checks use the collider-only patch");
                Check(a.EnabledRendererCount == 0 && a.AlteredColumnCount == 0 && a.EditedChunkCount == 0,
                    $"dig-anywhere: after generation nothing renders and nothing is masked (renderers on {a.EnabledRendererCount}, altered columns {a.AlteredColumnCount}, edited chunks {a.EditedChunkCount})");
                var rng = new System.Random(91);
                int missing = 0, ringMissing = 0;
                for (int i = 0; i < 200; i++)
                {
                    float x = 0.3f + (float)rng.NextDouble() * 31.4f, z = 0.3f + (float)rng.NextDouble() * 31.4f;
                    if (float.IsNaN(GroundAt(a, x, z))) { missing++; if (x < 8f || x > 24f || z < 8f || z > 24f) ringMissing++; }
                }
                Check(missing == 0, $"dig-anywhere: the whole footprint has voxel collision before any stroke, including the collider-only ring (200 random columns, {missing} without collider, {ringMissing} of them in the ring)");
                var m0 = a.Memory();
                Check(m0.backMeshBytes == 0 && m0.frontMeshBytes > 0, $"dig-anywhere: back meshes released after the swap (back {m0.backMeshBytes} B, front {m0.frontMeshBytes} B)");

                var c = new Vector3(15.1f, cfg.baseHeight + 0.2f, 16.9f);
                a.Dig(c, 1f); b.Dig(c, 1f);
                Pump(a); Pump(b);
                ulong ha = a.ComputeVoxelHash(), hb = b.ComputeVoxelHash();
                Check(ha == hb, $"dig-anywhere: the options do not change the voxels (hash {ha:X16} vs plain patch {hb:X16})");
                int edited = a.EditedChunkCount, on = a.EnabledRendererCount;
                Check(edited >= 1 && edited <= 8 && (!rendered || on == edited),
                    $"dig-anywhere: one 1 m dig touched {edited} chunk(s); renderers on {(rendered ? on.ToString() : "n/a")} (must equal the touched chunks)");
                var cells = cfg.CellCount;
                var cols = a.AlteredColumns;
                int cx = cells.x + 1;
                int centreCol = Mathf.RoundToInt(c.z / cfg.voxelSize) * cx + Mathf.RoundToInt(c.x / cfg.voxelSize);
                int far = 0, flagged = 0;
                for (int iz = 0; iz <= cells.z; iz++)
                for (int ix = 0; ix <= cells.x; ix++)
                {
                    if (cols[iz * cx + ix] == 0) continue;
                    flagged++;
                    float dx = ix * cfg.voxelSize - c.x, dz = iz * cfg.voxelSize - c.z;
                    if (Mathf.Sqrt(dx * dx + dz * dz) > 1f + 3f * cfg.voxelSize) far++;
                }
                Check(cols[centreCol] != 0 && flagged > 20 && far == 0 && flagged == a.AlteredColumnCount,
                    $"dig-anywhere: altered columns follow the stroke ({flagged} flagged, centre {(cols[centreCol] != 0 ? "flagged" : "NOT flagged")}, {far} more than r + 0.75 m from the centre)");
                var cellBuf = new byte[cells.x * cells.z];
                int marked = VoxelPatchDigLayout.ColumnsToCells(cols, cells.x, cells.z, cellBuf);
                Check(marked >= flagged / 2 && marked <= flagged * 4, $"dig-anywhere: {marked} mask cells from {flagged} altered columns");
                var m1 = a.Memory();
                Check(m1.backMeshBytes == 0, $"dig-anywhere: back meshes still released after an edit (back {m1.backMeshBytes} B)");
                float g = GroundAt(a, c.x, c.z);
                Check(!float.IsNaN(g) && g < cfg.baseHeight - 0.4f, $"dig-anywhere: the pit is dug (collider at the centre {F(g)} m, ground {F(cfg.baseHeight)} m)");

                var ring = new VoxelEdit { center = new Vector3(7f, cfg.baseHeight, 16f), radius = 1f, intensity = 1f, action = ActionType.Dig };
                var edge = new VoxelEdit { center = new Vector3(9f, cfg.baseHeight, 16f), radius = 1.5f, intensity = 1f, action = ActionType.Dig };
                var rr = a.Guard(ref ring); var re = a.Guard(ref edge);
                Check(rr == EditResult.Rejected && re == EditResult.Clipped && edge.radius <= 1.01f,
                    $"dig-anywhere: strokes cannot reach the collider-only ring (dig in the ring {rr}; 1 m inside the edge clipped to r {F(edge.radius)} m)");

                // Add bounds (9 Dec 2026, "I can add outside the ring and it offsets the terrains"): add strokes obey the edge wall (plus one
                // voxel of falloff) and stay two voxels below the volume top; clipped, never partly built past the wall.
                {
                    float vs = cfg.voxelSize, wall = cfg.edgeWallMeters + vs, top = cfg.sizeMeters.y - 2f * vs, side = cfg.sizeMeters.x;
                    var aRing = new VoxelEdit { center = new Vector3(7f, cfg.baseHeight, 16f), radius = 1f, intensity = 1f, action = ActionType.Add };
                    var aEdge = new VoxelEdit { center = new Vector3(9.5f, cfg.baseHeight, 16f), radius = 1.5f, intensity = 1f, action = ActionType.Add };
                    var aTop = new VoxelEdit { center = new Vector3(16f, cfg.sizeMeters.y - 1f, 16f), radius = 1.5f, intensity = 1f, action = ActionType.Add };
                    var aRoof = new VoxelEdit { center = new Vector3(16f, cfg.sizeMeters.y - 0.55f, 16f), radius = 1f, intensity = 1f, action = ActionType.Add };
                    var aMound = new VoxelEdit { center = new Vector3(16f, 14f, 16f), radius = 1.5f, intensity = 1f, action = ActionType.Add, brush = BrushType.Stalagmite, heightRatio = 1.25f };
                    var aMid = new VoxelEdit { center = new Vector3(16f, cfg.baseHeight, 16f), radius = 1.5f, intensity = 1f, action = ActionType.Add };
                    var g0 = a.Guard(ref aRing); var g1 = a.Guard(ref aEdge); var g2 = a.Guard(ref aTop); var g3 = a.Guard(ref aRoof); var g4 = a.Guard(ref aMound); var g5 = a.Guard(ref aMid);
                    Check(g0 == EditResult.Rejected && g1 == EditResult.Clipped && aEdge.center.x - aEdge.radius >= wall - 1e-3f
                          && g2 == EditResult.Clipped && aTop.center.y + aTop.radius <= top + 1e-3f && g3 == EditResult.Rejected
                          && g4 == EditResult.Clipped && aMound.center.y + aMound.radius * 1.25f <= top + 1e-3f && g5 == EditResult.Applied && aMid.radius == 1.5f,
                        $"add bounds: add in the ring {g0}; 1.25 m inside the edge {g1} to r {F(aEdge.radius)} m; near the top {g2} to r {F(aTop.radius)} m; " +
                        $"at the roof {g3}; tall mound {g4} to r {F(aMound.radius)} m (tip {F(aMound.center.y + aMound.radius * 1.25f)} of {F(top)} m); mid-pit {g5}");
                    var rngA = new System.Random(17);
                    int bad = 0, kept = 0;
                    for (int i = 0; i < 400; i++)
                    {
                        var br = i % 3 == 0 ? BrushType.Stalagmite : i % 3 == 1 ? BrushType.RoundedCube : BrushType.Sphere;
                        var q = new VoxelEdit { center = new Vector3((float)rngA.NextDouble() * side, (float)rngA.NextDouble() * cfg.sizeMeters.y, (float)rngA.NextDouble() * side),
                                                radius = 0.3f + (float)rngA.NextDouble() * 2.7f, intensity = 1f, action = ActionType.Add, brush = br, heightRatio = 1.25f };
                        if (a.Guard(ref q) == EditResult.Rejected) continue;
                        kept++;
                        float kk = br == BrushType.RoundedCube ? 1.7321f : br == BrushType.Stalagmite ? 1.25f : 1f, reach = q.radius * kk;
                        if (q.center.x - reach < wall - 1e-3f || q.center.x + reach > side - wall + 1e-3f || q.center.z - reach < wall - 1e-3f ||
                            q.center.z + reach > side - wall + 1e-3f || q.center.y + reach > top + 1e-3f) bad++;
                    }
                    Check(bad == 0 && kept > 40, $"add bounds: 400 random add strokes (sphere, rounded cube, mound): {kept} kept, {bad} reach past the edge wall or the top");
                    a.Add(aEdge.center, 1.5f); Pump(a);
                    var colsA = a.AlteredColumns; int ringCols = 0, nearCols = 0;
                    for (int iz = 0; iz <= cells.z; iz++)
                    for (int ix = 0; ix <= cells.x; ix++)
                    {
                        if (colsA[iz * cx + ix] == 0) continue;
                        float x = ix * vs, z = iz * vs;
                        if (x < cfg.edgeWallMeters - 1e-3f || x > side - cfg.edgeWallMeters + 1e-3f || z < cfg.edgeWallMeters - 1e-3f || z > side - cfg.edgeWallMeters + 1e-3f) ringCols++;
                        else if (x < 10.5f) nearCols++;
                    }
                    Check(ringCols == 0 && nearCols > 10, $"add bounds: an add aimed 1.5 m from the edge raised {nearCols} columns by the edge and {ringCols} in the collider-only ring");
                }

                a.BeginGenerate(); Pump(a);
                Check(a.EnabledRendererCount == 0 && a.AlteredColumnCount == 0 && a.EditedChunkCount == 0,
                    $"dig-anywhere: regenerating clears renderers, mask and edit flags ({a.EnabledRendererCount}, {a.AlteredColumnCount}, {a.EditedChunkCount})");
                a.RenderersHidden = true;
                a.Dig(c, 1f); Pump(a);
                Check(a.EnabledRendererCount == 0 && a.AlteredColumnCount > 0, $"dig-anywhere: a hidden (far) site still edits and masks but draws nothing (renderers on {a.EnabledRendererCount}, altered columns {a.AlteredColumnCount})");
                a.RenderersHidden = false;
                Check(!rendered || a.EnabledRendererCount == a.EditedChunkCount, $"dig-anywhere: un-hiding brings back exactly the touched chunks ({a.EnabledRendererCount} of {a.EditedChunkCount})");
            }
            finally { Release(a); Release(b); }

            // Site placement next to existing sites (32 m squares, 0.5 m gap, the stroke may move at most 6.5 m off the new centre).
            var offs = new Vector2[4];
            offs[0] = new Vector2(60f, 3f);
            bool ok0 = VoxelPatchDigLayout.ResolveCentre(offs, 1, 32f, 0.5f, 6.5f, out var s0);
            offs[0] = new Vector2(28f, 5f);
            bool ok1 = VoxelPatchDigLayout.ResolveCentre(offs, 1, 32f, 0.5f, 6.5f, out var s1);
            offs[0] = new Vector2(20f, 2f);
            bool ok2 = VoxelPatchDigLayout.ResolveCentre(offs, 1, 32f, 0.5f, 6.5f, out _);
            offs[0] = new Vector2(30f, 0f); offs[1] = new Vector2(-40f, 0f);
            bool ok3 = VoxelPatchDigLayout.ResolveCentre(offs, 2, 32f, 0.5f, 6.5f, out var s3);
            Check(ok0 && s0 == Vector2.zero && ok1 && Mathf.Abs(s1.x - 4.5f) < 1e-3f && s1.y == 0f && !ok2 && ok3 && Mathf.Abs(30f + s3.x) >= 32.5f - 1e-3f,
                $"dig-anywhere: site placement (60 m away no shift; 28 m away shifted {F(s1.x)} m; 20 m away refused {!ok2}; squeezed between two sites shift {F(s3.x)}, {F(s3.y)})");
            var colsT = new byte[5 * 5];
            colsT[2 * 5 + 2] = 1;
            var cellsT = new byte[4 * 4];
            int mk = VoxelPatchDigLayout.ColumnsToCells(colsT, 4, 4, cellsT);
            Check(mk == 4 && cellsT[1 * 4 + 1] == 255 && cellsT[1 * 4 + 2] == 255 && cellsT[2 * 4 + 1] == 255 && cellsT[2 * 4 + 2] == 255 && cellsT[0] == 0,
                $"dig-anywhere: one altered column marks the 4 cells around it ({mk})");
            float cut = VoxelPatchDigLayout.CutoutRadius(8f, 0.5f);
            Check(cut > 8f * 1.4142f && cut + 1f < 16f, $"dig-anywhere: planet collision cutout r {F(cut)} m covers the 16 m diggable square, and with the 1 m cell drop ({F(cut + 1f)} m) stays inside the 16 m collider ring");

            // Cutout tiling (40 m sites, 3 m ring, 9 Dec 2026). The moon collider drops cells with a corner inside a cone, so it removes up to
            // one cell diagonal (1 m cells: 1.41 m) past a cone; slack = that + 0.25 m. 32 m / 8 m ring keeps the single cone; 40 m / 3 m
            // ring needs an odd n x n tiling that covers every point of the 34 m square and stays inside the 20 m half-side.
            {
                float slack = 1.41421356f + 0.25f;
                int n32 = VoxelPatchDigLayout.CutoutTiles(8f, 16f, 0.5f, slack);
                int n40 = VoxelPatchDigLayout.CutoutTiles(17f, 20f, 0.25f, slack);
                int single40 = VoxelPatchDigLayout.CutoutTiles(17f, 20f, 0.5f, slack, 1);
                float ext = n40 > 0 ? VoxelPatchDigLayout.CutoutTileExtent(17f, n40, 0.25f) : 99f;
                float rt = n40 > 0 ? VoxelPatchDigLayout.CutoutTileRadius(17f, n40, 0.25f) : 0f;
                var rngC = new System.Random(5);
                int uncovered = 0;
                for (int s = 0; s < 3000 && n40 > 0; s++)
                {
                    var pt = s < 4 ? new Vector2(s % 2 == 0 ? -17f : 17f, s < 2 ? -17f : 17f) : new Vector2((float)rngC.NextDouble() * 34f - 17f, (float)rngC.NextDouble() * 34f - 17f);
                    bool inside = false;
                    for (int j = 0; j < n40 && !inside; j++)
                    for (int i = 0; i < n40 && !inside; i++)
                        inside = (pt - VoxelPatchDigLayout.CutoutTileCentre(17f, n40, i, j)).magnitude <= rt - 0.2f;
                    if (!inside) uncovered++;
                }
                Check(n32 == 1 && Mathf.Abs(VoxelPatchDigLayout.CutoutTileRadius(8f, 1, 0.5f) - cut) < 1e-4f && single40 == 0 && n40 > 1 && n40 % 2 == 1
                      && ext + slack <= 20f && uncovered == 0,
                    $"cutout tiling: 32 m / 8 m ring keeps one cone ({n32}); 40 m / 3 m ring one cone does not fit ({single40}), tiled {n40} x {n40}, tile r {F(rt)} m, " +
                    $"farthest reach {F(ext)} + {F(slack)} m <= 20 m, {uncovered} of 3000 points of the 34 m square (corners included) not covered with 0.2 m to spare");
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 10. Pit edges "match and blend" (9 Dec 2026). On a bumpy site after one dig:
        //     height match: undug columns report their surface exactly on the generated ground (surface tracking) and the walking
        //       collider sits on it; dug columns report a lowered surface;
        //     rim coverage: wherever the moon may be clipped, the voxel ground draws (and its chunk renders), with at least one cell of
        //       overlap; far from the stroke the moon is never clipped and the voxel ground never draws;
        //     plus the field encoding and the drawn-moon (LOD mesh) height maths against a brute-force ray cast.
        // ---------------------------------------------------------------------------------------------------------------
        const float RimErode = 0.25f, RimBand = 0.35f, RimDilate = 3f, RimHide = 0.12f, RimHideRamp = 1.5f, RimHideMargin = 1f;   // VoxelPatchMoonDigField defaults

        void DigRims()
        {
            var cfg = new VoxelPatchConfig { solidFloorMeters = 1.5f, edgeWallMeters = 8f };
            var a = Make(cfg);
            try
            {
                a.EnableAlteredColumnTracking();
                a.BeginGenerate(); Pump(a);
                var cells = cfg.CellCount;
                int cx = cells.x + 1;
                float vs = cfg.voxelSize;
                float gmin = float.MaxValue, gmax = float.MinValue;
                for (int iz = 0; iz <= cells.z; iz += 4) for (int ix = 0; ix <= cells.x; ix += 4) { float g0 = a.GroundHeightAt(ix * vs, iz * vs); gmin = Mathf.Min(gmin, g0); gmax = Mathf.Max(gmax, g0); }
                Info($"rims: test ground relief {F(gmax - gmin)} m");
                Check(a.SurfaceChangedCount == 0, $"rims: no surface change before any stroke ({a.SurfaceChangedCount})");

                var c = new Vector3(14.6f, 0f, 17.3f);
                c.y = a.GroundHeightAt(c.x, c.z) - 0.35f;
                const float r = 1.2f;
                a.Dig(c, r); Pump(a);

                // Height match.
                int scanned = 0, off = 0, farFlag = 0, dugLow = 0, dugCols = 0;
                float worst = 0f;
                for (int iz = 0; iz <= cells.z; iz++)
                for (int ix = 0; ix <= cells.x; ix++)
                {
                    float x = ix * vs, z = iz * vs;
                    float dxz = Mathf.Sqrt((x - c.x) * (x - c.x) + (z - c.z) * (z - c.z));
                    bool flagged = a.SurfaceChangedColumns[iz * cx + ix] != 0;
                    float d = a.SurfaceDeltaAt(ix, iz);
                    if (dxz > r + 0.5f)
                    {
                        if (flagged) farFlag++;
                        if (a.AlteredColumns[iz * cx + ix] != 0 || d != 0f) { scanned++; worst = Mathf.Max(worst, Mathf.Abs(d)); if (Mathf.Abs(d) > 0.01f) off++; }
                    }
                    else if (dxz < r * 0.5f) { dugCols++; if (flagged && d < -a.SurfaceChangeThreshold) dugLow++; }
                }
                Check(off == 0 && farFlag == 0, $"rims: height match, undug columns sit on the generated ground ({scanned} scanned columns away from the stroke, worst |surface - ground| {worst * 100f:0.00} cm, {off} over 1 cm, {farFlag} wrongly flagged as changed)");
                Check(dugCols > 0 && dugLow == dugCols, $"rims: dug columns report a lowered surface ({dugLow} of {dugCols} near the stroke centre)");
                var rng = new System.Random(17);
                float colWorst = 0f; int colMiss = 0, colN = 0;
                for (int i = 0; i < 300; i++)
                {
                    int ix = 4 + rng.Next(cells.x - 8), iz = 4 + rng.Next(cells.z - 8);
                    float x = ix * vs, z = iz * vs;
                    if (Mathf.Sqrt((x - c.x) * (x - c.x) + (z - c.z) * (z - c.z)) < r + 0.75f) continue;
                    colN++;
                    float g = GroundAt(a, x, z);
                    if (float.IsNaN(g)) { colMiss++; continue; }
                    colWorst = Mathf.Max(colWorst, Mathf.Abs(g - a.GroundHeightAt(x, z)));
                }
                Check(colMiss == 0 && colWorst < 0.02f, $"rims: height match, the walking collider lies on the generated ground away from the pit ({colN} columns, worst {colWorst * 100f:0.00} cm, {colMiss} without collider)");

                // Rim coverage.
                int n = cells.x * cells.z;
                var cut = new byte[n]; var show = new byte[n];
                int cutCells = VoxelPatchDigLayout.BuildRimFields(a.AlteredColumns, a.SurfaceChangedColumns, cells.x, cells.z, cut, show, new float[n], new float[n], new bool[n]);
                int changedNotCut = 0;
                for (int iz = 0; iz <= cells.z; iz++)
                for (int ix = 0; ix <= cells.x; ix++)
                {
                    if (a.SurfaceChangedColumns[iz * cx + ix] == 0) continue;
                    for (int dz = -1; dz <= 0; dz++) for (int dx = -1; dx <= 0; dx++)
                    {
                        int qx = ix + dx, qz = iz + dz;
                        if (qx < 0 || qz < 0 || qx >= cells.x || qz >= cells.z) continue;
                        if (VoxelPatchDigLayout.DecodeSd(cut[qz * cells.x + qx] / 255f) > -0.4f) changedNotCut++;
                    }
                }
                int clipPts = 0, clipNoVoxel = 0, clipNoChunk = 0, thinOverlap = 0, farClip = 0, farShow = 0, deepCut = 0, hardClipPts = 0, hardNoVoxel = 0, ringPts = 0, ringShallow = 0, ringNearShallow = 0, insideSunk = 0, slotRisk = 0; float maxDrop = 0f;
                for (int iz = 0; iz < cells.z; iz++)
                for (int ix = 0; ix < cells.x; ix++)
                {
                    float ccx = (ix + 0.5f) * vs, ccz = (iz + 0.5f) * vs;
                    float dist = Mathf.Sqrt((ccx - c.x) * (ccx - c.x) + (ccz - c.z) * (ccz - c.z));
                    for (int sz = 0; sz < 3; sz++)
                    for (int sx = 0; sx < 3; sx++)
                    {
                        float px = ix + (sx + 0.5f) / 3f, pz = iz + (sz + 0.5f) / 3f;   // in cells
                        float sdC = VoxelPatchDigLayout.SampleSd(cut, cells.x, cells.z, px, pz);
                        float sdS = VoxelPatchDigLayout.SampleSd(show, cells.x, cells.z, px, pz);
                        if (!VoxelPatchDigLayout.MoonAlwaysKept(sdC, RimErode))
                        {
                            clipPts++;
                            if (!VoxelPatchDigLayout.VoxelShown(sdS, RimDilate)) clipNoVoxel++;
                            if (!a.CellChunkEdited(ix, iz)) clipNoChunk++;
                            if (sdS > RimDilate - 1f) thinOverlap++;
                            if (!VoxelPatchDigLayout.MoonKept(sdC, RimErode, RimBand, 1f)) deepCut++;
                        }
                        if (!VoxelPatchDigLayout.MoonKeptHard(sdC, RimErode, RimBand))
                        {
                            hardClipPts++;   // the shadow / depth passes clip here: the voxel ground must draw too (and it casts its own shadow)
                            if (!VoxelPatchDigLayout.VoxelShown(sdS, RimDilate) || !a.CellChunkEdited(ix, iz)) hardNoVoxel++;
                        }
                        float drop = VoxelPatchDigLayout.HideDrop(sdC, RimErode, RimHide, RimHideRamp, RimHideMargin);
                        maxDrop = Mathf.Max(maxDrop, drop);
                        if (!VoxelPatchDigLayout.MoonKeptHard(sdC, RimErode, RimBand) && drop > 1e-4f) insideSunk++;   // inside the cut the ground is the pit: never sunk
                        if (VoxelPatchDigLayout.VoxelShown(sdS, RimDilate) && VoxelPatchDigLayout.MoonAlwaysKept(sdC, RimErode))
                        {
                            ringPts++;   // voxel ground drawn under a moon that is drawn there: must be hidden well below it
                            if (sdC > -RimErode + RimHideMargin + RimHideRamp && drop < RimHide - 1e-3f) ringShallow++;
                            if (sdC > -RimErode + RimHideMargin + 0.75f && drop < 0.4f * RimHide) ringNearShallow++;
                            if (sdC < -RimErode + RimHideMargin && drop > 1e-4f) slotRisk++;   // join zone: the ground must stay at the tuck (no slot under the moon edge)
                        }
                        if (dist > r + 1.5f + (RimDilate + 1f) * vs)
                        {
                            if (!VoxelPatchDigLayout.MoonAlwaysKept(sdC, RimErode)) farClip++;
                            if (VoxelPatchDigLayout.VoxelShown(sdS, RimDilate)) farShow++;
                        }
                    }
                }
                Check(cutCells > 0 && changedNotCut == 0, $"rims: every surface-changed column's cells are inside the moon cut ({cutCells} cut cells, {changedNotCut} missed)");
                Check(clipPts > 0 && deepCut > 0 && clipNoVoxel == 0 && clipNoChunk == 0 && thinOverlap == 0,
                    $"rims: rim coverage, wherever the moon may be clipped the voxel ground draws ({clipPts} clipped sample points, {deepCut} always clipped; without voxel {clipNoVoxel}, chunk not rendering {clipNoChunk}, overlap under one cell {thinOverlap})");
                Check(hardClipPts > 0 && hardNoVoxel == 0, $"rims: the hard shadow/depth cut never leaves a gap ({hardClipPts} hard-clipped sample points, {hardNoVoxel} without voxel ground)");
                Check(ringPts > 0 && ringShallow == 0 && ringNearShallow == 0 && insideSunk == 0,
                    $"rims: overlap strip hidden under the moon ({ringPts} ring sample points; not fully sunk beyond margin + ramp {ringShallow}, under 40 percent sunk half a ramp out {ringNearShallow}; ground sunk inside the cut {insideSunk})");
                Check(ringPts > 0 && slotRisk == 0 && maxDrop <= 0.15f + 1e-4f,
                    $"rims: no slot at the join (tear fix 9 Dec 2026): the voxel ground is not sunk within {RimHideMargin:0.0} cell of the moon's always-drawn edge ({slotRisk} sunk points there), and the deepest sink is {maxDrop * 100f:0.0} cm (limit 15 cm)");
                Check(farClip == 0 && farShow == 0, $"rims: away from the pit the moon is never clipped and the voxel ground never draws ({farClip} clipped, {farShow} voxel points)");
            }
            finally { Release(a); }

            // LOD settle (lip fix, 9 Dec 2026): the site is seeded only after the drawn moon near the spot stops changing.
            {
                const float Hold = 0.5f, Fallback = 2f, MaxWait = 6f, Dt = 1f / 60f;
                float SettleTime(System.Func<float, (int hash, bool covered, bool atMax)> feed, out VoxelPatchLodSettle.Result res)
                {
                    var st = new VoxelPatchLodSettle(); res = VoxelPatchLodSettle.Result.Waiting;
                    for (float t = 0f; t < 10f; t += Dt)
                    {
                        var f = feed(t);
                        res = st.Step(t, f.hash, f.covered, f.atMax, Hold, Fallback, MaxWait);
                        if (res != VoxelPatchLodSettle.Result.Waiting) return t;
                    }
                    return -1f;
                }
                float tA = SettleTime(t => (7, true, true), out var rA);
                float tB = SettleTime(t => (t < 0.3f ? 5 : 9, true, true), out var rB);
                float tC = SettleTime(t => (3, false, false), out var rC);
                float tD = SettleTime(t => (4, true, false), out var rD);
                float tE = SettleTime(t => ((int)(t * 10f), true, true), out var rE);
                Check(rA == VoxelPatchLodSettle.Result.Settled && tA >= Hold - 1e-3f && tA < Hold + 0.05f
                      && rB == VoxelPatchLodSettle.Result.Settled && tB >= 0.3f + Hold - 1e-3f && tB < 0.3f + Hold + 0.05f
                      && rC == VoxelPatchLodSettle.Result.TimedOut && tC >= MaxWait - 1e-3f
                      && rD == VoxelPatchLodSettle.Result.Settled && tD >= Fallback - 1e-3f && tD < Fallback + 0.05f
                      && rE == VoxelPatchLodSettle.Result.TimedOut,
                    $"lip: LOD settle waits for a stable drawn moon before seeding (settled at max depth {tA:0.00} s; after a change at 0.30 s {tB:0.00} s; never covered: {rC} at {tC:0.00} s; stable below max {tD:0.00} s; always changing: {rE})");
            }

            // Field encoding: one column flagged in an 8 x 8 grid -> its 4 cells are inside (-0.5), the edge reads 0, far reads outside.
            {
                var colsT = new byte[9 * 9]; colsT[4 * 9 + 4] = 1;
                var cutT = new byte[64]; var showT = new byte[64];
                int k = VoxelPatchDigLayout.BuildRimFields(colsT, colsT, 8, 8, cutT, showT);
                float inside = VoxelPatchDigLayout.DecodeSd(cutT[3 * 8 + 3] / 255f);
                float edge = VoxelPatchDigLayout.SampleSd(cutT, 8, 8, 5f, 4f);
                float near = VoxelPatchDigLayout.DecodeSd(cutT[3 * 8 + 5] / 255f);
                float far = VoxelPatchDigLayout.SampleSd(cutT, 8, 8, 0.5f, 7.5f);
                float outside = VoxelPatchDigLayout.SampleSd(cutT, 8, 8, -5f, 4f);
                Check(k == 4 && Mathf.Abs(inside + 0.5f) < 0.08f && Mathf.Abs(edge) < 0.08f && Mathf.Abs(near - 0.5f) < 0.08f && far > 3f && outside >= VoxelPatchDigLayout.RimFieldRangeCells - 0.01f,
                    $"rims: field encoding (cells {k}, inside {F(inside)}, edge {F(edge)}, next cell {F(near)}, far {F(far)}, off the slot {F(outside)})");
            }

            // Screen-pixel dither noise (shader mirror): in [0, 1), roughly uniform, so the clip ramps evenly across the band.
            {
                int n = 0, below25 = 0, below50 = 0, below75 = 0; float lo = 1f, hi = 0f; double sum = 0;
                for (int py = 0; py < 128; py++) for (int px = 0; px < 128; px++)
                {
                    float v = VoxelPatchDigLayout.ScreenNoise(px, py);
                    n++; sum += v; lo = Mathf.Min(lo, v); hi = Mathf.Max(hi, v);
                    if (v < 0.25f) below25++; if (v < 0.5f) below50++; if (v < 0.75f) below75++;
                }
                float f25 = below25 / (float)n, f50 = below50 / (float)n, f75 = below75 / (float)n;
                Check(lo >= 0f && hi < 1f && Mathf.Abs((float)(sum / n) - 0.5f) < 0.03f && Mathf.Abs(f25 - 0.25f) < 0.04f && Mathf.Abs(f50 - 0.5f) < 0.04f && Mathf.Abs(f75 - 0.75f) < 0.04f,
                    $"rims: screen-pixel dither noise is evenly spread (mean {F((float)(sum / n))}, below 25/50/75 percent {F(f25)} / {F(f50)} / {F(f75)}, range {F(lo)} .. {F(hi)})");
                // Hard cut = the dither at noise 0.5, so shadow/depth and the colour passes agree on the middle of the band.
                bool same = true;
                for (float sd = -3f; sd <= 1f; sd += 0.0125f)
                    if (VoxelPatchDigLayout.MoonKeptHard(sd, RimErode, RimBand) != VoxelPatchDigLayout.MoonKept(sd, RimErode, RimBand, 0.5f)) same = false;
                Check(same, "rims: the hard shadow/depth threshold equals the dither at its middle value");
            }

            DrawnSurfaceMaths();
        }

        /// <summary>SGT's landscape vertex layout (SgtLandscape_Mesh.GenerateTriangleData, VERTEX_RESOLUTION 8): three 8 x 8 kites.</summary>
        static void SgtLikeLayout(out double3[] weights, out int[] indices)
        {
            const int m = 8; const float f = m * 2, c3 = f / 3f;
            var pos = new List<float2>(); var idx = new List<int>();
            void Insert(float2 pa, float2 pb, float2 pc, float2 pd)
            {
                int b0 = pos.Count;
                for (int i = 0; i <= m; i++)
                {
                    float t = (float)i / m;
                    var l = math.lerp(pa, pc, t); var rr = math.lerp(pb, pd, t);
                    for (int j = 0; j <= m; j++) pos.Add(math.lerp(l, rr, (float)j / m));
                }
                for (int i = 0; i < m; i++)
                for (int j = 0; j < m; j++)
                {
                    int st = b0 + i * (m + 1) + j;
                    idx.Add(st); idx.Add(st + m + 1); idx.Add(st + 1);
                    idx.Add(st + 1); idx.Add(st + m + 1); idx.Add(st + m + 2);
                }
            }
            Insert(new float2(0, 0), new float2(m, 0), new float2(0, m), new float2(c3, c3));
            Insert(new float2(f, 0), new float2(m, m), new float2(m, 0), new float2(c3, c3));
            Insert(new float2(0, f), new float2(0, m), new float2(m, m), new float2(c3, c3));
            weights = new double3[pos.Count];
            for (int i = 0; i < pos.Count; i++)
            {
                double v = pos[i].x / f, w = pos[i].y / f;
                var d = new double3(1.0 - v - w, v, w);
                d = math.round(d * 1024) / 1024; d /= d.x + d.y + d.z;
                weights[i] = (double3)(float3)d;
            }
            indices = idx.ToArray();
        }

        static double TestRadius(double3 d) => 1000.0 + 3.0 * math.sin(d.x * 4000.0) * math.cos(d.z * 3000.0) + 0.5 * math.sin((d.x + d.z) * 20000.0);

        void DrawnSurfaceMaths()
        {
            SgtLikeLayout(out var w, out var idx);
            var surf = new VoxelPatchRenderedSurface(w, idx);
            var A = math.normalize(new double3(0.3, 1.0, 0.1)) * 1000.0;
            var B = math.normalize(new double3(0.32, 1.0, 0.1)) * 1000.0;
            var C = math.normalize(new double3(0.31, 1.0, 0.12)) * 1000.0;
            var dirs = new double3[surf.VertexCount]; var radii = new double[surf.VertexCount];
            surf.VertexDirections(A, B, C, dirs);
            for (int i = 0; i < dirs.Length; i++) radii[i] = TestRadius(dirs[i]);
            var rng = new System.Random(5);
            int n = 0, miss = 0; double worst = 0, differs = 0;
            for (int k = 0; k < 400; k++)
            {
                double u = rng.NextDouble(), v = rng.NextDouble();
                if (u + v > 1) { u = 1 - u; v = 1 - v; }
                var d = math.normalize(A * (1 - u - v) + B * u + C * v);
                double got = surf.RenderedRadius(A, B, C, dirs, radii, d);
                // Brute force: the ray from the centre against every drawn triangle.
                double best = double.NaN;
                for (int t = 0; t < idx.Length / 3 && double.IsNaN(best); t++)
                {
                    var p0 = dirs[idx[t * 3]] * radii[idx[t * 3]]; var p1 = dirs[idx[t * 3 + 1]] * radii[idx[t * 3 + 1]]; var p2 = dirs[idx[t * 3 + 2]] * radii[idx[t * 3 + 2]];
                    var e1 = p1 - p0; var e2 = p2 - p0; var pv = math.cross(d, e2); double det = math.dot(e1, pv);
                    if (math.abs(det) < 1e-12) continue;
                    double inv = 1.0 / det; var tv = -p0; double bu = math.dot(tv, pv) * inv;
                    if (bu < -1e-9 || bu > 1 + 1e-9) continue;
                    var qv = math.cross(tv, e1); double bv = math.dot(d, qv) * inv;
                    if (bv < -1e-9 || bu + bv > 1 + 1e-9) continue;
                    best = math.dot(e2, qv) * inv;
                }
                if (double.IsNaN(got) || double.IsNaN(best)) { miss++; continue; }
                n++;
                worst = math.max(worst, math.abs(got - best));
                differs = math.max(differs, math.abs(got - TestRadius(d)));
            }
            Check(miss == 0 && worst < 1e-6, $"rims: drawn-moon height maths match a brute-force ray cast on SGT's vertex layout ({n} directions, worst {worst:0.0e0} units, {miss} missed)");
            Info($"rims: on that synthetic surface the drawn (linear) mesh differs from the height function by up to {differs:0.000} units, which is what the rendered seeding removes");
            bool outside = double.IsNaN(surf.RenderedRadius(A, B, C, dirs, radii, math.normalize(A * 1.2 - B * 0.1 - C * 0.1)));
            Check(outside && surf.TriangleCount == 384 && surf.VertexCount == 243, $"rims: layout {surf.VertexCount} vertices / {surf.TriangleCount} triangles, a direction outside the triangle is rejected ({outside})");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 8. Phase 1 (patch seated in Tony's Moon). Synthetic sloped, bumpy "planet" heights go through the same shaping the moon
        //    site uses (VoxelPatchSiteShaping); the planet's own ground is modelled as the moon collider sees it (1 m cells,
        //    bilinear) with the sink mask applied. Checks the patch follows the ground, the dig site is level, and the seam hides.
        // ---------------------------------------------------------------------------------------------------------------
        static float Natural(float x, float z) => 0.045f * x - 0.02f * z + 0.6f * Mathf.Sin(x * 0.3f + 0.4f) * Mathf.Cos(z * 0.25f) + 0.15f * Mathf.Sin(x * 1.1f + z * 0.7f);

        void MoonSeating()
        {
            var cfg = Flat(1.5f, 3f);
            var shape = VoxelPatchSiteShape.Default;
            const float spacing = 0.25f;
            var res = VoxelPatchSiteShaping.GridRes(cfg.sizeMeters, spacing);
            var natural = new float[res.x * res.y];
            for (int iz = 0; iz < res.y; iz++) for (int ix = 0; ix < res.x; ix++) natural[iz * res.x + ix] = Natural(ix * spacing, iz * spacing);
            var site = new Vector2(16f, 17f);
            float siteH = VoxelPatchSiteShaping.SiteMeanHeight(natural, res, spacing, site, shape);
            var heights = new float[natural.Length];
            int clamped = VoxelPatchSiteShaping.PatchHeights(natural, res, spacing, cfg.sizeMeters, site, siteH, cfg.baseHeight, shape,
                cfg.solidFloorMeters + 1f, cfg.sizeMeters.y - 1f, heights);
            Check(clamped == 0, $"moon seating: {clamped} height samples clamped (ground stays inside the patch volume)");
            float sinkLocal = shape.sinkAboveBottomMeters;
            Check(sinkLocal < cfg.solidFloorMeters - 0.5f, $"moon seating: sunk planet ground at {F(sinkLocal)} m is below the solid floor ({F(cfg.solidFloorMeters)} m), so no dig can reach it");

            var px = VoxelPatchSiteShaping.SinkMaskPixels(64, cfg.sizeMeters, shape);
            Check(px[0] == 0 && px[63] == 0 && px[32 * 64 + 32] == 255 && px[32 * 64 + 1] == 0, $"moon seating: sink mask 0 at the sides and corners, 255 inside (corner {px[0]}, side {px[32 * 64 + 1]}, centre {px[32 * 64 + 32]})");

            var p = Make(cfg);
            try
            {
                p.SetHeightGrid(heights, res.x, res.y, spacing);
                p.BeginGenerate();
                Pump(p);
                // a) The collider follows the supplied heights everywhere.
                var rng = new System.Random(77);
                float worst = 0f; int missing = 0;
                for (int i = 0; i < 300; i++)
                {
                    float x = 0.3f + (float)rng.NextDouble() * 31.4f, z = 0.3f + (float)rng.NextDouble() * 31.4f;
                    float g = GroundAt(p, x, z);
                    if (float.IsNaN(g)) { missing++; continue; }
                    worst = Mathf.Max(worst, Mathf.Abs(g - p.GroundHeightAt(x, z)));
                }
                Check(missing == 0 && worst < 0.1f, $"moon seating: voxel collider follows the moon heights (300 random columns, worst error {F(worst)} m, {missing} without collider)");
                // b) The real-tool dig site is level at baseHeight (the game's cell grid is flat).
                float siteWorst = 0f;
                for (int i = 0; i < 100; i++)
                {
                    float a = (float)rng.NextDouble() * Mathf.PI * 2f, r = (float)rng.NextDouble() * (shape.siteFlatRadius - 0.5f);
                    siteWorst = Mathf.Max(siteWorst, Mathf.Abs(GroundAt(p, site.x + Mathf.Cos(a) * r, site.y + Mathf.Sin(a) * r) - cfg.baseHeight));
                }
                Check(siteWorst < 0.06f, $"moon seating: dig site levelled within {F(shape.siteFlatRadius)} m, worst {F(siteWorst)} m off baseHeight");
                // c) The seam. Walk in from each side; the planet surface is its 1 m-cell collider with the sink applied.
                float maxLip = -1f, maxDip = 0f, edgeCover = float.MaxValue, maxStep = 0f; int samples = 0;
                for (int side = 0; side < 4; side++)
                for (int k = 0; k < 9; k++)
                {
                    float along = 6f + k * 2.5f;
                    float prevTop = float.NaN;
                    for (float d = 0.1f; d <= shape.sinkInnerMeters + 0.5f; d += 0.05f)
                    {
                        float x = side == 0 ? d : side == 1 ? 32f - d : along;
                        float z = side == 2 ? d : side == 3 ? 32f - d : along;
                        float nat = cfg.baseHeight + (PlanetCell(x, z) - siteH);
                        float planet = Mathf.Lerp(nat, sinkLocal, VoxelPatchSiteShaping.SinkMask(d, shape));
                        float vox = GroundAt(p, x, z);
                        if (float.IsNaN(vox)) { maxDip = float.PositiveInfinity; continue; }
                        float top = Mathf.Max(vox, planet);
                        float natSmooth = cfg.baseHeight + (Natural(x, z) - siteH);
                        maxLip = Mathf.Max(maxLip, top - Mathf.Max(nat, natSmooth));
                        maxDip = Mathf.Max(maxDip, Mathf.Min(nat, natSmooth) - top);
                        if (d <= 0.5f) edgeCover = Mathf.Min(edgeCover, planet - vox);
                        if (!float.IsNaN(prevTop)) maxStep = Mathf.Max(maxStep, Mathf.Abs(top - prevTop));
                        prevTop = top; samples++;
                    }
                }
                Check(edgeCover > 0.05f, $"moon seating: within 0.5 m of the sides the voxel ground stays under the moon surface (least cover {F(edgeCover)} m), so its open edge is hidden");
                Check(maxLip < 0.05f, $"moon seating: no lip, the walked surface never rises above the natural ground (worst {F(maxLip)} m over {samples} seam samples)");
                Check(maxDip < shape.edgeTuckMeters + 0.06f, $"moon seating: no gap, the walked surface dips at most {F(maxDip)} m at the seam (tuck {F(shape.edgeTuckMeters)} m)");
                Check(maxStep < 0.1f, $"moon seating: largest height change between 5 cm steps across the seam {F(maxStep)} m (player step offset 0.35 m)");
                // d) Digs stay clear of the sides by the edge wall (the moon ground there is only partly sunk).
                var near = new VoxelEdit { center = new Vector3(1.5f, cfg.baseHeight, 16f), radius = 1f, intensity = 1f, action = ActionType.Dig };
                var mid = new VoxelEdit { center = new Vector3(4f, cfg.baseHeight, 16f), radius = 1.5f, intensity = 1f, action = ActionType.Dig };
                var rn = p.Guard(ref near); var rm = p.Guard(ref mid);
                Check(rn == EditResult.Rejected && rm == EditResult.Clipped && mid.radius <= 1.01f,
                    $"moon seating: dig 1.5 m from the side {rn}; dig 4 m from the side clipped to r {F(mid.radius)} m (edge wall {F(cfg.edgeWallMeters)} m)");
            }
            finally { Release(p); }
        }

        /// <summary>Planet ground as its collider sees it: the natural heights on 1 m cells, bilinear (PlanetaryLocalCollider cell size).</summary>
        static float PlanetCell(float x, float z)
        {
            float x0 = Mathf.Floor(x), z0 = Mathf.Floor(z), fx = x - x0, fz = z - z0;
            return Mathf.Lerp(Mathf.Lerp(Natural(x0, z0), Natural(x0 + 1f, z0), fx), Mathf.Lerp(Natural(x0, z0 + 1f), Natural(x0 + 1f, z0 + 1f), fx), fz);
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 7. Dig rate: big heads should sink more slowly (Anthony t1345u). Simulates the mirrored shovel stroke: one full-strength
        //    sphere per stroke centred 0.9 r above the pit floor it makes (ExcavationSite.CarveStroke), 5.6 strokes per second.
        // ---------------------------------------------------------------------------------------------------------------
        const float RefRadius = VoxelPatchDigRate.DefaultReferenceRadius, MaxRadius = VoxelPatchDigRate.DefaultMaxRadius,
            StrengthAtMax = VoxelPatchDigRate.DefaultStrengthAtMax, RateScale = VoxelPatchDigRate.DefaultDigRateScale, ShovelRate = 5.6f;

        /// <summary>Depth (m) of the pit floor below the original flat surface at (x, z), from the voxel sign.</summary>
        static float PitDepth(VoxelPatch p, float x, float z, float ground)
        {
            float g = GroundAt(p, x, z);   // collider surface
            return float.IsNaN(g) ? float.NaN : ground - g;
        }

        void DigRate()
        {
            var cfg = Flat();
            float ground = cfg.baseHeight;
            const float gridBite = 0.5f;   // shovel removal 2.0 cell fractions x 0.25 m cell, soft soil, per stroke
            foreach (float r in new[] { 0.3f, 0.45f, 0.6f, 0.8f })
            {
                float before = 0f, after = 0f;
                for (int mode = 0; mode < 2; mode++)
                {
                    var p = Generate(Make, cfg);
                    try
                    {
                        float factor = mode == 0 ? 1f : VoxelPatchDigRate.StrengthFactor(r, RefRadius, MaxRadius, StrengthAtMax, RateScale);
                        for (int i = 1; i <= 11; i++)   // about 2 s at 5.6 strokes/s; grid floor stays above the solid floor
                        {
                            float gridFloor = ground - gridBite * i;
                            // ExcavationSite.CarveStroke: centre 0.9 r above the grid floor, radius = the head radius
                            p.Enqueue(new VoxelEdit { center = new Vector3(16f, gridFloor + 0.9f * r, 16f), radius = r, intensity = factor, action = ActionType.Dig, brush = BrushType.Sphere });
                            Pump(p);
                        }
                        float d = PitDepth(p, 16f, 16f, ground) / (11f / ShovelRate);
                        if (mode == 0) before = d; else after = d;
                    }
                    finally { Release(p); }
                }
                float f = VoxelPatchDigRate.StrengthFactor(r, RefRadius, MaxRadius, StrengthAtMax, RateScale);
                Info($"head r {F(r)} m: visible pit depth per second before {F(before)} m/s, after {F(after)} m/s (strength factor {f:0.00}, {ShovelRate} strokes/s, grid bite {gridBite} m per stroke)");
                if (r <= RefRadius + 0.001f)
                    Check(Mathf.Abs(after - before) < 0.03f && Mathf.Abs(f - 1f) < 0.001f, $"small head r {F(r)} m unchanged: {F(before)} -> {F(after)} m/s");
                else
                    Check(after < before * 0.75f, $"big head r {F(r)} m digs clearly slower: {F(before)} -> {F(after)} m/s");
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 6. Swappable heads: Sphere, Disc, Cube, Cone carve distinctly.
        // ---------------------------------------------------------------------------------------------------------------
        /// <summary>Signed voxel value (negative = solid) at patch-local metres, nearest voxel.</summary>
        static float V(VoxelPatch p, Vector3 local)
        {
            float vs = p.Config.voxelSize;
            return p.VoxelValueAt(new int3((int)math.round(local.x / vs), (int)math.round(local.y / vs), (int)math.round(local.z / vs)));
        }

        void HeadShapes()
        {
            var cfg = Flat();
            var hashes = new System.Collections.Generic.Dictionary<VoxelHead, ulong>();
            var depth = new System.Collections.Generic.Dictionary<VoxelHead, float>();
            var width = new System.Collections.Generic.Dictionary<VoxelHead, float>();
            float r = 1.5f;
            foreach (VoxelHead head in System.Enum.GetValues(typeof(VoxelHead)))
            {
                var p = Generate(Make, cfg);
                try
                {
                    // Dig with the head centred on the flat ground (surface at y = baseHeight).
                    var e = new VoxelEdit { center = new Vector3(16f, cfg.baseHeight, 16f), radius = r, intensity = 1f, action = ActionType.Dig };
                    VoxelHeads.Shape(ref e, head);
                    p.Enqueue(e);
                    Pump(p);
                    hashes[head] = p.ComputeVoxelHash();
                    // depth of the pit straight below the centre, from the original surface
                    float d = 0f;
                    for (float y = cfg.baseHeight; y > 0.2f; y -= 0.05f) { if (V(p, new Vector3(16f, y, 16f)) < 0f) break; d = cfg.baseHeight - y; }
                    depth[head] = d;
                    // horizontal width of the pit at 0.15 m below the original surface (along +x)
                    float w = 0f;
                    for (float x = 0f; x < 4f; x += 0.05f) { if (V(p, new Vector3(16f + x, cfg.baseHeight - 0.15f, 16f)) < 0f) break; w = x; }
                    width[head] = w;
                }
                finally { Release(p); }
            }
            foreach (var h in hashes) Info($"head {h.Key}: pit depth below surface {F(depth[h.Key])} m, half-width at 0.15 m down {F(width[h.Key])} m, hash {h.Value:X16}");
            var keys = new System.Collections.Generic.List<VoxelHead>(hashes.Keys);
            int distinct = 0;
            for (int i = 0; i < keys.Count; i++) { bool dup = false; for (int j = 0; j < i; j++) if (hashes[keys[j]] == hashes[keys[i]]) dup = true; if (!dup) distinct++; }
            Check(distinct == 4, $"four heads give four different voxel results ({distinct} distinct hashes)");
            Check(width[VoxelHead.Disc] > depth[VoxelHead.Disc] * 1.8f, $"Disc is flat and wide: half-width {F(width[VoxelHead.Disc])} m vs depth {F(depth[VoxelHead.Disc])} m");
            Check(Mathf.Abs(depth[VoxelHead.Sphere] - width[VoxelHead.Sphere]) < 0.35f, $"Sphere is round: depth {F(depth[VoxelHead.Sphere])} m vs half-width {F(width[VoxelHead.Sphere])} m");
            Check(depth[VoxelHead.Cone] > depth[VoxelHead.Sphere] * 0.9f && depth[VoxelHead.Cone] > width[VoxelHead.Cone], $"Cone is a deep narrow bite: depth {F(depth[VoxelHead.Cone])} m vs half-width {F(width[VoxelHead.Cone])} m");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 5. Directional free add: the stroke tip follows the pointer, not the ray hit (which creeps back toward the player).
        // ---------------------------------------------------------------------------------------------------------------
        void DirectionalAdd()
        {
            // Player eye at the origin looking along +Z and 30 degrees down onto the ground 6 m ahead (as when building in front of you).
            var camRot = Quaternion.Euler(0f, 0f, 0f);   // level view: screen up = world up
            Vector3 fwd = camRot * Vector3.forward, right = camRot * Vector3.right, up = camRot * Vector3.up;
            Vector3 camPos = Vector3.zero;
            float radius = 1f, step = 0.5f, still = 1f, dt = 1f / 15f;
            Vector3 hit = camPos + fwd * 6f;   // first add of the stroke lands here
            Vector3 normal = Vector3.up;

            // (a) pointer still: grows along the surface normal
            {
                var st = new VoxelPatchAddStroke(); st.Begin(hit, normal);
                for (int i = 0; i < 20; i++) st.Advance(Vector2.zero, right, up, fwd, still, radius, step, dt, 0f);
                Vector3 d = st.Tip - hit;
                float tc = -Vector3.Dot(d, fwd);
                Check(d.y > 5f && tc < 0.05f, $"pointer still on flat ground: 20 adds grow up and away along the surface normal projected off the view ray, tip moved up {F(d.y)} m, toward the camera {F(tc)} m");
            }
            // (b) sweeping the pointer UP: tip rises much more than it moves toward the camera
            {
                var st = new VoxelPatchAddStroke(); st.Begin(hit, normal);
                for (int i = 0; i < 20; i++) st.Advance(new Vector2(0f, 12f), right, up, fwd, still, radius, step, dt, 0f);
                Vector3 d = st.Tip - hit;
                float towardCam = -Vector3.Dot(d, fwd);
                Check(d.y > 5f && towardCam < 0.5f && d.y > 5f * Mathf.Max(towardCam, 0.01f),
                    $"pointer swept up: tip rose {F(d.y)} m, moved toward the camera {F(towardCam)} m (rise should dominate)");
            }
            // (c) sweeping sideways
            {
                var st = new VoxelPatchAddStroke(); st.Begin(hit, normal);
                for (int i = 0; i < 20; i++) st.Advance(new Vector2(12f, 0f), right, up, fwd, still, radius, step, dt, 0f);
                Vector3 d = st.Tip - hit;
                Check(d.x > 9f && Mathf.Abs(d.y) < 0.1f && Mathf.Abs(Vector3.Dot(d, fwd)) < 0.1f, $"pointer swept right: tip moved +X {F(d.x)} m, up {F(d.y)} m, along the view ray {F(Vector3.Dot(d, fwd))} m");
            }
            // (d) a surface normal that points back at the camera (a wall facing the player) must not pull the tip toward him
            {
                var st = new VoxelPatchAddStroke(); st.Begin(hit, -fwd);
                for (int i = 0; i < 10; i++) st.Advance(Vector2.zero, right, up, fwd, still, radius, step, dt, 0f);
                Vector3 d = st.Tip - hit;
                Check(-Vector3.Dot(d, fwd) < 0.01f, $"still pointer on a wall facing the player: tip moved toward the camera {F(-Vector3.Dot(d, fwd))} m (must be ~0)");
            }
            // (e) physical check: extrude upward and see that the built column is a vertical tower, not a lump toward the camera
            {
                var cfg = Flat();
                var p = Generate(Make, cfg);
                try
                {
                    var st = new VoxelPatchAddStroke();
                    Vector3 baseP = new Vector3(16f, cfg.baseHeight, 16f);
                    st.Begin(baseP, Vector3.up);
                    p.AddAtSurface(baseP, Vector3.up, radius);
                    for (int i = 0; i < 12; i++) { var t = st.Advance(new Vector2(0f, 12f), right, up, fwd, still, radius, step, dt, 0f); p.Add(t, radius); }
                    Pump(p);
                    // Highest solid voxel in the column over the start point, and the horizontal reach of raised material.
                    float top = float.NaN;
                    for (float y = cfg.sizeMeters.y - 0.05f; y > cfg.baseHeight - 0.5f; y -= 0.1f)
                        if (V(p, new Vector3(16f, y, 16f)) < 0f) { top = y; break; }
                    Check(!float.IsNaN(top) && top - cfg.baseHeight > 4f, $"upward sweep built a tower {F(top - cfg.baseHeight)} m tall over the start point (12 adds, step 0.5 m)");
                    float toward = 0f, away = 0f;   // camera looks +Z, so the camera side is -Z
                    for (float dz = 0.25f; dz < 6f; dz += 0.25f)
                    {
                        if (V(p, new Vector3(16f, cfg.baseHeight + 1.5f, 16f - dz)) < 0f) toward = dz;
                        if (V(p, new Vector3(16f, cfg.baseHeight + 1.5f, 16f + dz)) < 0f) away = dz;
                    }
                    Check(toward <= 1.5f && away <= 1.5f, $"the tower stays over its base: solid material 1.5 m up reaches {F(toward)} m toward the camera side and {F(away)} m on the far side");
                }
                finally { Release(p); }
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 1. Digging straight down opens the bottom of the volume.
        // ---------------------------------------------------------------------------------------------------------------
        void ShaftToBottom()
        {
            for (int pass = 0; pass < 2; pass++)
            {
                bool guarded = pass == 1;
                var cfg = Flat(guarded ? 1.5f : 0f, guarded ? 1f : 0f);
                var p = Generate(Make, cfg);
                try
                {
                    float ground = cfg.baseHeight;
                    // Hold LMB in one spot: the brush walks down about 0.3 m per stroke, far faster than the 310 ms rebuild, so strokes pile up.
                    for (float y = ground - 0.35f; y > -1f; y -= 0.3f) p.Dig(new Vector3(16f, y, 16f), 1.0f);
                    Pump(p);
                    float floor = GroundAt(p, 16f, 16f);
                    if (!guarded)
                        Info($"repro, guard OFF: a shaft dug straight down leaves {(float.IsNaN(floor) ? "NO collider under the shaft (open bottom, you fall out of the world)" : "a floor at y " + F(floor) + " m")}");
                    else
                        Check(!float.IsNaN(floor) && floor >= 1.4f && floor <= 3.2f,
                            $"shaft dug straight down to the limit keeps a solid floor: collider y {F(floor)} m (patch bottom 0, solid floor 1.5 m)");
                    Check(p.VisualPhysicsMismatches() == 0, $"{(guarded ? "guard on" : "guard off")}: render/collider agree after the shaft");
                    if (guarded) Check(p.ClippedEdits > 0, $"the guard clipped {p.ClippedEdits} of the shaft strokes at the floor (rest of each stroke still applied)");
                }
                finally { Release(p); }
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 2. Seeded random digging and adding at burst speed: ground must exist in every column.
        // ---------------------------------------------------------------------------------------------------------------
        void Fuzz()
        {
            for (int pass = 0; pass < 2; pass++)
            {
                bool guarded = pass == 1;
                var cfg = Flat(guarded ? 1.5f : 0f, guarded ? 1f : 0f);
                var p = Generate(Make, cfg);
                try
                {
                    var rng = new System.Random(20261209);
                    int strokes = 1500;
                    for (int i = 0; i < strokes; i++)
                    {
                        float r = 0.3f + (float)rng.NextDouble() * 2.7f;
                        var c = new Vector3(1f + (float)rng.NextDouble() * 30f, 1f + (float)rng.NextDouble() * 12f, 1f + (float)rng.NextDouble() * 30f);
                        var brush = rng.Next(4) == 0 ? BrushType.RoundedCube : BrushType.Sphere;
                        bool dig = rng.Next(100) < 70;
                        var e = new VoxelEdit { center = c, radius = r, intensity = 1f, action = dig ? ActionType.Dig : ActionType.Add, brush = brush };
                        p.Enqueue(e);
                        if (i % 40 == 39) { p.Tick(); Thread.Sleep(3); }   // keep issuing while batches are still in flight
                    }
                    Pump(p, 180);
                    int missing = 0, probes = 0;
                    for (float x = 1f; x < 31f; x += 0.5f)
                        for (float z = 1f; z < 31f; z += 0.5f) { probes++; if (float.IsNaN(GroundAt(p, x, z))) missing++; }
                    int bad = p.SharedBoundaryMismatches(out int pairs);
                    string tag = guarded ? "guard on" : "guard OFF";
                    if (guarded)
                    {
                        Check(missing == 0, $"{tag}: random fuzz ({strokes} dig/add strokes, spheres and cubes r 0.3-3 m): {missing} of {probes} ground columns have no collider");
                        Check(bad == 0 && pairs > 0, $"{tag}: fuzz chunk boundaries: {bad} mismatching shared voxels over {pairs} pairs");
                        Check(p.VisualPhysicsMismatches() == 0, $"{tag}: fuzz render/collider mismatches 0");
                        Check(p.OverflowChunks == 0, $"{tag}: fuzz overflowing chunks {p.OverflowChunks}");
                    }
                    else Info($"{tag}: same fuzz leaves {missing} of {probes} ground columns without a collider, {bad} boundary mismatches, {p.OverflowChunks} overflowing chunks, mismatches {p.VisualPhysicsMismatches()}");
                }
                finally { Release(p); }
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 3. Buffer ring: no stroke changes a single voxel inside the zone; the rest of the stroke still applies.
        // ---------------------------------------------------------------------------------------------------------------
        void BufferRing()
        {
            var cfg = Flat();
            var p = Generate(Make, cfg);
            try
            {
                float ground = cfg.baseHeight;
                var feet = new Vector3(16f, ground, 16f);
                float capR = 0.3f, ring = 0.25f, zoneR = capR + ring;
                var a = feet + Vector3.up * capR;
                var b = feet + Vector3.up * (1.8f - capR);
                p.SetProtectZone(p.Root.TransformPoint(a), p.Root.TransformPoint(b), zoneR);
                float vs = cfg.voxelSize;
                // Snapshot every voxel whose centre is inside the zone.
                var snap = new List<(int3, float)>();
                int3 lo = (int3)math.floor((float3)(a - Vector3.one * (zoneR + 0.5f)) / vs), hi = (int3)math.ceil((float3)(b + Vector3.one * (zoneR + 0.5f)) / vs);
                for (int x = lo.x; x <= hi.x; x++) for (int y = lo.y; y <= hi.y; y++) for (int z = lo.z; z <= hi.z; z++)
                {
                    var pos = new Vector3(x, y, z) * vs;
                    float t = Mathf.Clamp01(Vector3.Dot(pos - a, b - a) / (b - a).sqrMagnitude);
                    if ((pos - Vector3.Lerp(a, b, t)).magnitude <= zoneR) snap.Add((new int3(x, y, z), p.VoxelValueAt(new int3(x, y, z))));
                }
                // Strokes aimed at, beside and under the player, dig and add, spheres and cubes.
                int accepted = 0, rejected = 0, clipped = 0;
                void S(Vector3 c, float r, ActionType act, BrushType br)
                {
                    long before = p.ClippedEdits;
                    bool ok = p.Enqueue(new VoxelEdit { center = c, radius = r, intensity = 1f, action = act, brush = br });
                    if (ok) accepted++; else rejected++;
                    if (p.ClippedEdits > before) clipped++;
                }
                foreach (var act in new[] { ActionType.Dig, ActionType.Add })
                    foreach (var br in new[] { BrushType.Sphere, BrushType.RoundedCube })
                    {
                        S(feet + Vector3.up * 0.9f, 1.0f, act, br);             // inside the capsule: nothing left to apply
                        S(feet, 1.2f, act, br);                                 // at the feet
                        S(feet + new Vector3(1.0f, 0f, 0f), 1.0f, act, br);     // beside him, overlaps the ring
                        S(feet + new Vector3(0f, -0.9f, 0.6f), 1.5f, act, br);  // under the feet
                        S(feet + new Vector3(0.4f, 1.8f, 0f), 1.0f, act, br);   // head height
                        p.Tick();
                    }
                Pump(p);
                int changed = 0;
                foreach (var (v, val) in snap) if (math.asuint(p.VoxelValueAt(v)) != math.asuint(val)) changed++;
                Check(snap.Count > 50 && changed == 0, $"buffer ring (capsule r {F(capR)} + {F(ring)} m): {changed} of {snap.Count} protected voxels changed by 20 strokes aimed at the player");
                Check(clipped > 0, $"strokes overlapping the ring are clipped, not rejected: {clipped} clipped, {rejected} rejected, {accepted} accepted");
                // A clipped stroke still applies outside the ring.
                float h0 = GroundAt(p, 17.9f, 16f);
                var q = new VoxelEdit { center = feet + new Vector3(1.5f, -0.2f, 0f), radius = 1.5f, intensity = 1f, action = ActionType.Dig, brush = BrushType.Sphere };
                var qq = q; var res = p.Guard(ref qq);
                Check(res == EditResult.Clipped && qq.radius > 0.2f && qq.radius < q.radius, $"stroke 1.5 m from the player: {res}, radius {F(q.radius)} -> {F(qq.radius)} m");
                var far = new VoxelEdit { center = feet + new Vector3(6f, -0.2f, 0f), radius = 1.5f, intensity = 1f, action = ActionType.Dig, brush = BrushType.Sphere };
                var ff = far; Check(p.Guard(ref ff) == EditResult.Applied && ff.radius == far.radius, "stroke 6 m away is untouched by the ring");
                p.Dig(far.center, far.radius); Pump(p);
                Check(GroundAt(p, 22f, 16f) < ground - 0.8f, $"a far stroke still digs: ground {F(GroundAt(p, 22f, 16f))} m (was {F(ground)})");
                p.ClearProtectZone();
                var cc = p.ClippedEdits; p.Dig(feet, 1f); Check(p.ClippedEdits == cc, "with the zone cleared the same stroke is not clipped");
                Pump(p);
            }
            finally { Release(p); }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 4. Added terrain: surface slope and a CharacterController with the player's real settings walking over it.
        // ---------------------------------------------------------------------------------------------------------------
        public enum AddStyle { OldSphereAbove, AddAtSurface }

        /// <summary>Max slope (degrees) of the top surface along +x from the mound centre, measured over 0.25 m (the voxel size).</summary>
        static float MaxSlopeDeg(VoxelPatch p, float cx, float cz, float span, out float height)
        {
            float prev = GroundAt(p, cx - 0.01f, cz); float max = 0f; height = float.NegativeInfinity;
            var hs = new List<float>(); var xs = new List<float>();
            for (float x = cx - 0.01f; x < cx + span; x += 0.05f) { hs.Add(GroundAt(p, x, cz)); xs.Add(x); }
            for (int i = 0; i < hs.Count; i++) if (!float.IsNaN(hs[i]) && hs[i] > height) height = hs[i];
            int w = 5; // 0.25 m
            for (int i = 0; i + w < hs.Count; i++)
            {
                float a = hs[i], b = hs[i + w];
                if (float.IsNaN(a) || float.IsNaN(b)) continue;
                float ang = Mathf.Atan2(Mathf.Abs(a - b), 0.25f) * Mathf.Rad2Deg;
                if (ang > max) max = ang;
            }
            return max;
        }

        public static void ApplyAdd(VoxelPatch p, AddStyle style, Vector3 groundPoint, float r)
        {
            switch (style)
            {
                case AddStyle.OldSphereAbove: p.Add(groundPoint + Vector3.up * (r * 0.5f), r); break;
                default: p.AddAtSurface(groundPoint, Vector3.up, r); break;
            }
        }

        /// <summary>Walks a CharacterController (player settings) along +x over the origin; returns how far it got (metres), or NaN if the controller can't run here.</summary>
        static float WalkAcross(VoxelPatch p, float startX, float z, float distance, out bool controlOk)
        {
            var go = new GameObject("[VoxelPatchWalkTest]") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var cc = go.AddComponent<CharacterController>();
                cc.height = 1.8f; cc.radius = 0.3f; cc.center = new Vector3(0f, 0.9f, 0f); cc.slopeLimit = 50f; cc.stepOffset = 0.35f; cc.skinWidth = 0.03f; cc.minMoveDistance = 0.001f;
                float gy = GroundAt(p, startX, z);
                cc.enabled = false;
                go.transform.position = p.Root.TransformPoint(new Vector3(startX, gy + 0.05f, z));
                cc.enabled = true;
                Physics.SyncTransforms();
                float startWorldX = go.transform.position.x;
                for (int i = 0; i < 900; i++)
                {
                    cc.Move(new Vector3(0.04f, -0.08f, 0f));   // about 2.4 m/s at 60 Hz, with gravity pull
                    if (go.transform.position.x - startWorldX >= distance) break;
                }
                controlOk = true;
                return go.transform.position.x - startWorldX;
            }
            catch (Exception e) { Debug.LogWarning("[VoxelPatch regression] CharacterController walk unavailable: " + e.Message); controlOk = false; return float.NaN; }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        void MoundsAndWalking()
        {
            float r = 1.0f;
            // Control: flat ground must be walkable, otherwise the walk checks are meaningless in this host.
            {
                var p0 = Generate(Make, Flat());
                try
                {
                    float d = WalkAcross(p0, 8f, 16f, 4f, out bool ok);
                    Check(ok && d >= 3.9f, $"control: CharacterController (player settings: height 1.8, radius 0.3, slope 50, step 0.35, skin 0.03) walks {F(d)} m of 4 m across flat patch ground");
                }
                finally { Release(p0); }
            }
            foreach (AddStyle style in Enum.GetValues(typeof(AddStyle)))
            {
                var cfg = Flat();
                var p = Generate(Make, cfg);
                try
                {
                    var gp = new Vector3(16f, cfg.baseHeight, 16f);
                    ApplyAdd(p, style, gp, r);
                    Pump(p);
                    float slope = MaxSlopeDeg(p, 16f, 16f, 2.5f, out float top);
                    // Walk from x = 12 straight through the mound centre to x = 20.
                    float d = WalkAcross(p, 12f, 16f, 8f, out bool ok);
                    string name = style.ToString();
                    if (style == AddStyle.OldSphereAbove) Check(!(ok && d >= 7.9f), $"repro of the first playtest (sphere centred above the ground): the controller is blocked ({F(d)} of 8 m)");
                    Info($"add style {name}: mound top {F(top - cfg.baseHeight)} m above ground, steepest 0.25 m slope {F(slope)} deg (controller limit 50), controller walked {F(d)} of 8 m through it");
                    if (style == AddStyle.AddAtSurface)
                    {
                        Check(slope <= 50f, $"free add (AddAtSurface): steepest 0.25 m slope {F(slope)} deg is within the player's 50 deg slope limit");
                        Check(ok && d >= 7.9f, $"free add (AddAtSurface): the player's controller walks over the added mound ({F(d)} of 8 m)");
                    }
                }
                finally { Release(p); }
            }
        }

        public string Markdown()
        {
            var sb = new StringBuilder();
            sb.Append($"Regression: {Passed} passed, {Failed} failed.\n\n");
            foreach (var l in Lines) sb.Append("- ").Append(l).Append('\n');
            return sb.ToString();
        }
    }
}
