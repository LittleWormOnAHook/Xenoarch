using System;
using System.Collections.Generic;
using System.Text;
using Digger.Modules.Core.Sources;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.EditorTools
{
    /// <summary>
    /// Phase 3 bench (10 Dec 2026, edit mode, hidden patches only): held 1 s dig volumes per (class x tool x strength 10/50/100 %), the way the dig field
    /// digs with each held tool (strength x tool power -> Digger intensity, head limited to the tool's maximum, tool hardness rating from the DigTool_*
    /// assets). One patch per class (every solid voxel forced to that class), flat ground, standing 6 m aim, 15 strokes through VoxelPatchDigPress with the
    /// strength's repeat cap. Also: regolith with a rated tool vs the plain (unrated) job, basalt vs regolith per tool, and edit-job milliseconds with
    /// and without the hardness step.
    /// </summary>
    public static class VoxelPatchHardnessBench
    {
        const string ToolDir = "Assets/_Project/Resources/Excavation/DigTools/";
        static readonly string[] ClassNames = { "spoil", "regolith", "sediment", "basalt", "iron ore" };
        static readonly int[] Pcts = { 10, 50, 100 };
        static readonly int[] Classes = { 1, 2, 3, 4 };

        struct Tool { public string label; public VoxelToolKind kind; public float removal, rating, power, maxRadius; }

        static Tool Load(string asset, string label, VoxelToolKind kind, float shovelRemoval)
        {
            var o = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(ToolDir + asset + ".asset");
            if (o == null) throw new InvalidOperationException("missing tool asset " + asset);
            var so = new SerializedObject(o);
            float removal = so.FindProperty("spec.removal").floatValue, rating = so.FindProperty("spec.maxHardness").floatValue;
            return new Tool { label = label, kind = kind, removal = removal, rating = rating, power = VoxelToolProfile.PowerFor(removal, shovelRemoval > 0f ? shovelRemoval : removal), maxRadius = VoxelToolProfile.MaxRadiusFor(kind) };
        }

        static Tool[] Tools()
        {
            var sh = Load("DigTool_shovel", "Sonic Excavator", VoxelToolKind.Excavator, 0f);
            return new[]
            {
                sh,
                Load("DigTool_drill", "Sonic Burster", VoxelToolKind.Burster, sh.removal),
                Load("DigTool_precision", "Excavator Fine Focus", VoxelToolKind.FineFocus, sh.removal),
                Load("DigTool_brush", "Ultrasonic Brush", VoxelToolKind.Brush, sh.removal),
            };
        }

        static float Held(VoxelPatch p, Tool t, int pct, float rating)
        {
            float eff = pct / 100f * t.power;
            float k = VoxelPatchDigAim.DigIntensityFor(eff);
            var c = new VoxelPatchDigSizeBench.Case { slant = 6f, angleDeg = Mathf.Asin(1.7f / 6f) * Mathf.Rad2Deg, label = "standing" };
            if (k <= 0f) return 0f;
            return VoxelPatchDigSizeBench.Run(p, c, Mathf.Min(1f, t.maxRadius), true, k, VoxelPatchDigSizeBench.HoldStrokes, false, eff, rating, VoxelPatchDigAim.MaxRepeatsFor(eff)).heldSmooth;
        }

        static double Median(double[] a) { Array.Sort(a); return a[a.Length / 2]; }

        public static string RunAll(out string summary)
        {
            var sb = new StringBuilder();
            var tools = Tools();
            sb.Append($"# Hardness and tools, held 1 s volumes, smooth (partly dug voxels count partly) ({DateTime.Now:yyyy-MM-dd HH:mm:ss})\n\nFlat ground, standing 6 m aim, 15 strokes through the dig press (repeat cap by strength x tool power), 0.25 m voxels, head r = min(1 m, tool limit). " +
                      $"Cap = voxel size x min(intensity, 1) x {VoxelPatchHardness.ResistBase} / (hardness - rating)^2 per voxel per stroke when rating < hardness.\n\n");
            sb.Append("| tool | removal | rating (maxHardness) | power | head max m |\n|---|---|---|---|---|\n");
            foreach (var t in tools) sb.Append($"| {t.label} | {t.removal} | {t.rating} | {t.power:0.00} | {(t.maxRadius > 99f ? "any" : t.maxRadius.ToString("0.0"))} |\n");
            sb.Append('\n');
            var vol = new float[tools.Length, Classes.Length, Pcts.Length];
            var plain = new float[tools.Length, Pcts.Length];
            for (int ci = 0; ci < Classes.Length; ci++)
            {
                var p = VoxelPatchDigSizeBench.Make(out var go, Classes[ci]);
                try
                {
                    for (int ti = 0; ti < tools.Length; ti++)
                        for (int pi = 0; pi < Pcts.Length; pi++)
                        {
                            vol[ti, ci, pi] = Held(p, tools[ti], Pcts[pi], tools[ti].rating);
                            if (Classes[ci] == 1) plain[ti, pi] = Held(p, tools[ti], Pcts[pi], 0f);
                        }
                }
                finally { p.Dispose(); UnityEngine.Object.DestroyImmediate(go); }
            }
            for (int ci = 0; ci < Classes.Length; ci++)
            {
                sb.Append($"### {ClassNames[Classes[ci]]} (hardness {VoxelPatchGeology.HardnessOf(Classes[ci])}): held 1 s volume m3\n\n| tool | 10 % | 50 % | 100 % |\n|---|---|---|---|\n");
                for (int ti = 0; ti < tools.Length; ti++)
                    sb.Append($"| {tools[ti].label} | {vol[ti, ci, 0]:0.000} | {vol[ti, ci, 1]:0.000} | {vol[ti, ci, 2]:0.000} |\n");
                sb.Append('\n');
            }
            // checks
            int iReg = 0, iBas = 2, iShovel = 0, iBurst = 1, iBrush = 3;
            float maxDev = 0f; var ratio = new StringBuilder(); bool basaltOk = true, burstOk = true;
            for (int ti = 0; ti < tools.Length; ti++)
                for (int pi = 0; pi < Pcts.Length; pi++)
                    if (plain[ti, pi] >= 0.02f) maxDev = Mathf.Max(maxDev, Mathf.Abs(vol[ti, iReg, pi] - plain[ti, pi]) / plain[ti, pi]);
            sb.Append("### regolith, rated tool vs the plain (unrated) job, m3\n\n| tool | 10 % | 50 % | 100 % |\n|---|---|---|---|\n");
            for (int ti = 0; ti < tools.Length; ti++)
                sb.Append($"| {tools[ti].label} | {vol[ti, iReg, 0]:0.000} vs {plain[ti, 0]:0.000} | {vol[ti, iReg, 1]:0.000} vs {plain[ti, 1]:0.000} | {vol[ti, iReg, 2]:0.000} vs {plain[ti, 2]:0.000} |\n");
            sb.Append($"\nLargest regolith deviation: {maxDev:P1} (limit 5 %).\n\n### basalt as a share of the same tool's regolith\n\n| tool | 10 % | 50 % | 100 % |\n|---|---|---|---|\n");
            for (int ti = 0; ti < tools.Length; ti++)
            {
                sb.Append($"| {tools[ti].label} |");
                for (int pi = 0; pi < Pcts.Length; pi++)
                {
                    float r = vol[ti, iReg, pi], b = vol[ti, iBas, pi];
                    sb.Append(r >= 0.02f ? $" {b / r:P0} |" : " (no regolith dug) |");
                    if (r >= 0.02f && (ti == iShovel || ti == iBrush) && b > 0.25f * r + 1e-4f) basaltOk = false;
                    if (ti == iShovel && r >= 0.02f) ratio.Append($"{b / r:P0} ");
                }
                sb.Append('\n');
            }
            for (int pi = 0; pi < Pcts.Length; pi++) if (vol[iBurst, iBas, pi] < 2f * vol[iBrush, iBas, pi] - 1e-4f) burstOk = false;
            sb.Append($"\nBasalt with the excavator and the brush <= 25 % of their regolith: {(basaltOk ? "PASS" : "FAIL")}. Burster basalt >= 2x the weakest tool (brush) at 10/50/100 %: {(burstOk ? "PASS" : "FAIL")}. Regolith within 5 %: {(maxDev <= 0.05f ? "PASS" : "FAIL")}.\n\n");

            // edit-job milliseconds: plain Digger job vs the hardness step, one chunk batch of a r 1 m full stroke and a r 2.5 m stroke
            string msText = Ms(out double plainMs, out double ratedMs, out double bigPlain, out double bigRated, out double basaltMs, out double noiseMs);
            sb.Append(msText);
            double delta = plainMs > 0 ? ratedMs / plainMs - 1 : 0, deltaBig = bigPlain > 0 ? bigRated / bigPlain - 1 : 0;
            summary = $"regolith dev {maxDev:P1}; excavator basalt/regolith {ratio}; basalt {(basaltOk ? "ok" : "FAIL")}, burster {(burstOk ? "ok" : "FAIL")}; edit-job ms plain {plainMs:0.000} vs rated {ratedMs:0.000} ({delta:+0.0%;-0.0%}), big {bigPlain:0.000} vs {bigRated:0.000} ({deltaBig:+0.0%;-0.0%})";
            return sb.ToString();
        }

        static string Ms(out double plain, out double rated, out double bigPlain, out double bigRated, out double basalt, out double noise)
        {
            var p = VoxelPatchDigSizeBench.Make(out var go, 0);
            var sb = new StringBuilder();
            try
            {
                p.BeginGenerate(); VoxelPatchDigSizeBench.Pump(p);
                var e = new VoxelEdit { center = new Vector3(12f, 9.65f, 12f), radius = 1f, intensity = 3f, action = Digger.Modules.Core.Sources.ActionType.Dig, brush = BrushType.Sphere };
                var eR = e; eR.rating = 2f;
                var big = e; big.radius = 2.5f; big.intensity = 0.6f; var bigR = big; bigR.rating = 2f;
                p.TimeEditJobs(e, 5); p.TimeEditJobs(eR, 5);   // warm up (Burst, caches)
                plain = rated = bigPlain = bigRated = 0;
                var a = new double[9]; var b = new double[9]; var c = new double[9]; var d = new double[9]; var a2 = new double[9];
                for (int i = 0; i < 9; i++) { a[i] = p.TimeEditJobs(e, 40); b[i] = p.TimeEditJobs(eR, 40); c[i] = p.TimeEditJobs(big, 40); d[i] = p.TimeEditJobs(bigR, 40); a2[i] = p.TimeEditJobs(e, 40); }
                noise = Median(a2);
                plain = Median(a); rated = Median(b); bigPlain = Median(c); bigRated = Median(d);
            }
            finally { p.Dispose(); UnityEngine.Object.DestroyImmediate(go); }
            // rated stroke on all-basalt ground: every voxel the stroke lowers takes the cap branch
            var pb = VoxelPatchDigSizeBench.Make(out var gob, 3);
            try
            {
                pb.BeginGenerate(); VoxelPatchDigSizeBench.Pump(pb);
                var e = new VoxelEdit { center = new Vector3(12f, 9.65f, 12f), radius = 1f, intensity = 3f, action = Digger.Modules.Core.Sources.ActionType.Dig, brush = BrushType.Sphere, rating = 2f };
                pb.TimeEditJobs(e, 5);
                var a = new double[9]; for (int i = 0; i < 9; i++) a[i] = pb.TimeEditJobs(e, 40);
                basalt = Median(a);
            }
            finally { pb.Dispose(); UnityEngine.Object.DestroyImmediate(gob); }
            sb.Append("### edit-job milliseconds (all touched chunks, median of 9 x 40 runs)\n\n| stroke | plain Digger job | with hardness step | delta |\n|---|---|---|---|\n");
            sb.Append($"| r 1 m, intensity 3, real geology | {plain:0.000} | {rated:0.000} | {(plain > 0 ? rated / plain - 1 : 0):+0.0%;-0.0%} |\n");
            sb.Append($"| r 2.5 m, intensity 0.6, real geology | {bigPlain:0.000} | {bigRated:0.000} | {(bigPlain > 0 ? bigRated / bigPlain - 1 : 0):+0.0%;-0.0%} |\n");
            sb.Append($"| r 1 m, intensity 3, plain job again (noise floor) | {plain:0.000} | {noise:0.000} | {(plain > 0 ? noise / plain - 1 : 0):+0.0%;-0.0%} |\n");
            sb.Append($"| r 1 m, intensity 3, all basalt (cap branch) | | {basalt:0.000} | {(plain > 0 ? basalt / plain - 1 : 0):+0.0%;-0.0%} vs plain |\n\n");
            return sb.ToString();
        }
    }
}
