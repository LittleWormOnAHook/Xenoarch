// TEMPORARY - Zeno3 2026-12-14. Phase A (terrain types) verification probe. Read-only: modifies no assets, scenes or
// settings, never enters Play Mode. Armed by Temp/zeno3_phaseA.trigger, one command per line:
//   snap <tag> [on]   - runs ProtoGeographyFeature.ScheduleCpu (the exact SGT feature path) over a fixed direction set
//                       and writes Logs/zeno3_phaseA_<tag>.bin (raw doubles) + a summary line.
//   cmp <a> <b>       - bitwise comparison of two snapshots (and sea-level / protection checks when b was 'on').
//   bench             - per-sample cost of the feature job with the terrain-type flag off and on.
// Output: Logs/zeno3_phaseA.txt. DELETE this folder once Phase A is accepted.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using DMI.Xenoarch.Integrations.PlanetForge;
using SpaceGraphicsToolkit.Landscape;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace DMI.Xenoarch.EditorTools.Zeno3PhaseATemp
{
    [InitializeOnLoad]
    static class Zeno3PhaseAProbe
    {
        const string Trigger = "Temp/zeno3_phaseA.trigger";
        const string Out = "Logs/zeno3_phaseA.txt";
        const int RandomCount = 200000, GridSide = 300;

        static Zeno3PhaseAProbe() { EditorApplication.update += Tick; }

        static void Tick()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (!File.Exists(Trigger)) return;
            string[] lines = File.ReadAllLines(Trigger);
            File.Delete(Trigger);
            var sb = new StringBuilder();
            sb.AppendLine("== Zeno3 Phase A probe " + DateTime.Now.ToString("o"));
            bool sync = Unity.Burst.BurstCompiler.Options.EnableBurstCompileSynchronously;
            Unity.Burst.BurstCompiler.Options.EnableBurstCompileSynchronously = true;
            try
            {
                foreach (var raw in lines)
                {
                    var a = raw.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (a.Length == 0) continue;
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        if (a[0] == "snap") Snap(sb, a[1], a.Length > 2 && a[2] == "on");
                        else if (a[0] == "prot") { var tex = ProtoHeight(); var f = MakeFeature(tex, out var go); try { sb.AppendLine("   " + Protected(Directions(f.center), Load(a[1]), Load(a[2]))); } finally { UnityEngine.Object.DestroyImmediate(go); } }
                        else if (a[0] == "cmp") Cmp(sb, a[1], a[2]);
                        else if (a[0] == "bench") Bench(sb);
                        else if (a[0] == "cliff") Cliff(sb, int.Parse(a[1]));
                        else sb.AppendLine("unknown command " + raw);
                    }
                    catch (Exception e) { sb.AppendLine("EXCEPTION in '" + raw + "': " + e); }
                    sb.AppendLine($"   ('{raw.Trim()}' took {sw.Elapsed.TotalSeconds:0.00} s)");
                }
            }
            finally { Unity.Burst.BurstCompiler.Options.EnableBurstCompileSynchronously = sync; }
            File.AppendAllText(Out, sb.ToString());
            Debug.Log("[Zeno3PhaseA] probe done -> " + Out);
        }

        // ------------------------------------------------------------------ inputs
        static Texture2D ProtoHeight()
        {
            var m = typeof(TonysMoonPlanetForgeBinder).GetMethod("ProtoTexture", BindingFlags.NonPublic | BindingFlags.Static);
            return (Texture2D)m.Invoke(null, new object[] { true });
        }

        static double3[] Directions(float3 center)
        {
            var dirs = new double3[RandomCount + GridSide * GridSide];
            var rng = new System.Random(20261214);
            for (int i = 0; i < RandomCount; i++)
            {
                double y = rng.NextDouble() * 2.0 - 1.0, a = rng.NextDouble() * Math.PI * 2.0, r = Math.Sqrt(Math.Max(0.0, 1.0 - y * y));
                dirs[i] = new double3(r * Math.Cos(a), y, r * Math.Sin(a));
            }
            // Dense grid (about 6 m spacing over 1.8 km) around the mountain range centre.
            var east = math.normalizesafe(math.cross(new float3(0, 1, 0), center), new float3(0, 0, 1));
            var north = math.cross(center, east);
            for (int z = 0; z < GridSide; z++)
            for (int x = 0; x < GridSide; x++)
                dirs[RandomCount + x + z * GridSide] = (double3)math.normalize(center + east * ((x - GridSide / 2) * 0.0006f) + north * ((z - GridSide / 2) * 0.0006f));
            return dirs;
        }

        static double BaseHeight(Texture2D tex, double3 d, float relief)
        {
            float u = (float)(Math.Atan2(d.z, d.x) / (2.0 * Math.PI) + 0.5);
            float y = (float)d.y, y2 = y * y;
            float v = (y + y * y2 / 6f + 3f * y * y2 * y2 / 40f) / Mathf.PI + 0.5f;
            return (tex.GetPixelBilinear(u, v).r - 0.5f) * relief;
        }

        static ProtoGeographyFeature MakeFeature(Texture2D tex, out GameObject go)
        {
            var s = DMI.Xenoarch.Galaxy.ProtoB2130.Settings;
            go = new GameObject("Zeno3PhaseA probe feature") { hideFlags = HideFlags.HideAndDontSave };
            var f = go.AddComponent<ProtoGeographyFeature>();
            f.center = ProtoGeographyV1.FindRangeCenter(tex, s.seed);
            f.relief = s.maxReliefMeters;
            f.seed = s.seed;
            f.mountainRelief = s.mountainReliefMeters;
            f.altitudeCeiling = Mathf.Max(s.maxReliefMeters * 0.5f, s.cloudLayerAltitudeMeters - 60f);
            return f;
        }

        static float3[] s_sites;

        static void Configure(ProtoGeographyFeature f, bool on, double3[] dirs)
        {
            var s = DMI.Xenoarch.Galaxy.ProtoB2130.Settings;
            if (!on)
            {
                // The real binder path with the saved / default settings (expected: off).
                TonysMoonPlanetForgeBinder.ConfigureProtoTerrainTypes(f, s.radiusMeters);
                return;
            }
            var t = (s.terrainTypes ?? new DMI.Xenoarch.Galaxy.PlanetTerrainTypeSettings()).Clone();
            t.enabled = true;
            // Synthetic protected sites (no session in edit mode): two inside the dense grid, one random.
            var east = math.normalizesafe(math.cross(new float3(0, 1, 0), f.center), new float3(0, 0, 1));
            var north = math.cross(f.center, east);
            s_sites = new[] { math.normalize(f.center + east * 0.05f + north * 0.04f), math.normalize(f.center - east * 0.06f - north * 0.02f), (float3)dirs[777] };
            var list = new System.Collections.Generic.List<Vector3>();
            foreach (var d in s_sites) list.Add((Vector3)d);
            f.terrainTypesEnabled = true;
            f.terrainTypes = ProtoTerrainTypesV1.Build(t, s.seed, s.radiusMeters, s.maxReliefMeters, f.altitudeCeiling, list);
        }

        static string Protected(double3[] dirs, double[] a, double[] b)
        {
            if (s_sites == null) return "protected check: no synthetic sites (run 'snap <tag> on' first in this probe call)";
            var s = DMI.Xenoarch.Galaxy.ProtoB2130.Settings;
            var t = s.terrainTypes ?? new DMI.Xenoarch.Galaxy.PlanetTerrainTypeSettings();
            int inside = 0, insideDiff = 0, fall = 0; double fallMax = 0;
            for (int i = 0; i < dirs.Length; i++)
            {
                double best = double.MaxValue;
                foreach (var sd in s_sites) best = Math.Min(best, Math.Acos(Math.Max(-1.0, Math.Min(1.0, math.dot((float3)dirs[i], sd)))) * s.radiusMeters);
                if (best <= t.protectRadiusMeters - 0.5)
                {
                    inside++;
                    if (BitConverter.DoubleToInt64Bits(a[i]) != BitConverter.DoubleToInt64Bits(b[i])) insideDiff++;
                }
                else if (best <= t.protectRadiusMeters + t.protectFalloffMeters) { fall++; fallMax = Math.Max(fallMax, Math.Abs(b[i] - a[i])); }
            }
            return $"protected sites: {inside} samples inside {t.protectRadiusMeters:0} m, bit-different={insideDiff}; {fall} samples in falloff, max |d|={fallMax:0.000} m";
        }

        static double[] Run(ProtoGeographyFeature f, Texture2D tex, double3[] dirs, out double ms)
        {
            var s = DMI.Xenoarch.Galaxy.ProtoB2130.Settings;
            int n = dirs.Length;
            var pending = new SgtLandscape.PendingPoints(n);
            var result = new double[n];
            try
            {
                for (int i = 0; i < n; i++)
                {
                    pending.Directions[i] = dirs[i];
                    pending.Points[i] = dirs[i] * s.radiusMeters;
                    pending.Heights[i] = BaseHeight(tex, dirs[i], s.maxReliefMeters);
                }
                var sw = Stopwatch.StartNew();
                f.ScheduleCpu(pending);
                pending.Handle.Complete();
                ms = sw.Elapsed.TotalMilliseconds;
                pending.Heights.CopyTo(result);
            }
            finally { pending.Dispose(); }
            return result;
        }

        static void Snap(StringBuilder sb, string tag, bool on)
        {
            var tex = ProtoHeight();
            var f = MakeFeature(tex, out var go);
            try
            {
                var dirs = Directions(f.center);
                Configure(f, on, dirs);
                Run(f, tex, dirs, out _); // warm (Burst compile)
                var h = Run(f, tex, dirs, out double ms);
                var bytes = new byte[h.Length * 8];
                Buffer.BlockCopy(h, 0, bytes, 0, bytes.Length);
                File.WriteAllBytes($"Logs/zeno3_phaseA_{tag}.bin", bytes);
                double min = double.MaxValue, max = double.MinValue, sum = 0;
                foreach (var v in h) { min = Math.Min(min, v); max = Math.Max(max, v); sum += v; }
                sb.AppendLine($"snap {tag} on={on}: n={h.Length} tex={tex.width}x{tex.height} center=({f.center.x:0.0000},{f.center.y:0.0000},{f.center.z:0.0000}) height min={min:0.000} max={max:0.000} mean={sum / h.Length:0.0000} m; job {ms:0.0} ms ({ms * 1e6 / h.Length:0} ns/sample)");
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        static double[] Load(string tag)
        {
            var b = File.ReadAllBytes($"Logs/zeno3_phaseA_{tag}.bin");
            var h = new double[b.Length / 8];
            Buffer.BlockCopy(b, 0, h, 0, b.Length);
            return h;
        }

        static void Cmp(StringBuilder sb, string ta, string tb)
        {
            var a = Load(ta); var b = Load(tb);
            if (a.Length != b.Length) { sb.AppendLine($"cmp {ta} {tb}: LENGTH MISMATCH {a.Length} vs {b.Length}"); return; }
            var s = DMI.Xenoarch.Galaxy.ProtoB2130.Settings;
            double sea = s.maxReliefMeters * 0.05;
            int diff = 0, raisedUnderwater = 0, pushedBelow = 0, up = 0, down = 0;
            double maxUp = 0, maxDown = 0, sumAbs = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (BitConverter.DoubleToInt64Bits(a[i]) != BitConverter.DoubleToInt64Bits(b[i])) diff++;
                double d = b[i] - a[i];
                if (d > 0) { up++; maxUp = Math.Max(maxUp, d); } else if (d < 0) { down++; maxDown = Math.Min(maxDown, d); }
                sumAbs += Math.Abs(d);
                if (a[i] < sea && b[i] > a[i]) raisedUnderwater++;
                if (a[i] >= sea && b[i] < sea) pushedBelow++;
            }
            sb.AppendLine($"cmp {ta} vs {tb}: n={a.Length} bit-different={diff} raised={up} (max +{maxUp:0.000} m) lowered={down} (max {maxDown:0.000} m) mean|d|={sumAbs / a.Length:0.0000} m; underwater raised={raisedUnderwater}; land pushed below sea level ({sea:0.0} m)={pushedBelow}");
            if (ProbeHooks.ProtectedCheck != null) sb.AppendLine("   " + ProbeHooks.ProtectedCheck(a, b));
        }

        /// <summary>Dense 3 m grid around a land point whose region is fully type <paramref name="type"/>; reports slopes.</summary>
        static void Cliff(StringBuilder sb, int type)
        {
            var tex = ProtoHeight();
            var f = MakeFeature(tex, out var go);
            try
            {
                var s = DMI.Xenoarch.Galaxy.ProtoB2130.Settings;
                var dirs = Directions(f.center);
                Configure(f, true, dirs);
                var p = f.terrainTypes;
                p.sites.Clear();
                f.terrainTypes = p;
                double3 pick = default; bool found = false; int tries = 0;
                for (int i = 0; i < RandomCount && !found; i++)
                {
                    var d = (float3)dirs[i];
                    if (math.dot(d, f.center) > 0.9f) continue;
                    if (BaseHeight(tex, dirs[i], s.maxReliefMeters) < 80.0) continue;
                    ProtoTerrainTypesV1.TypeWeights(d, p, out float4 w, out float w4);
                    float wt = type == 0 ? w.x : type == 1 ? w.y : type == 2 ? w.z : type == 3 ? w.w : w4;
                    tries++;
                    if (wt > (type == 4 ? 0.9f : 0.97f)) { pick = dirs[i]; found = true; }
                }
                if (!found) { sb.AppendLine($"cliff {type}: no land point with region weight > 0.97 (checked {tries})"); return; }
                const int N = 400; const float sp = 3f;
                var pd = (float3)pick;
                var east = math.normalizesafe(math.cross(new float3(0, 1, 0), pd), new float3(0, 0, 1));
                var north = math.cross(pd, east);
                var grid = new double3[N * N];
                for (int z = 0; z < N; z++) for (int x = 0; x < N; x++)
                    grid[x + z * N] = (double3)math.normalize(pd + (east * (x - N / 2) + north * (z - N / 2)) * (sp / s.radiusMeters));
                var on = Run(f, tex, grid, out _);
                f.terrainTypesEnabled = false;
                var off = Run(f, tex, grid, out _);
                var hist = new int[10]; int cells = 0; double maxS = 0, minD = 0, maxD = 0;
                for (int i = 0; i < on.Length; i++) { minD = Math.Min(minD, on[i] - off[i]); maxD = Math.Max(maxD, on[i] - off[i]); }
                foreach (var h in new[] { off, on })
                {
                    Array.Clear(hist, 0, hist.Length); cells = 0; maxS = 0;
                    for (int z = 0; z < N - 1; z++) for (int x = 0; x < N - 1; x++)
                    {
                        int i = x + z * N;
                        double gx = (h[i + 1] - h[i]) / sp, gz = (h[i + N] - h[i]) / sp;
                        double deg = Math.Atan(Math.Sqrt(gx * gx + gz * gz)) * 180.0 / Math.PI;
                        hist[Math.Min(9, (int)(deg / 10.0))]++; cells++; maxS = Math.Max(maxS, deg);
                    }
                    var line = new StringBuilder();
                    for (int k = 0; k < 10; k++) line.Append($"{k * 10}-{k * 10 + 10}:{hist[k] * 100.0 / cells:0.0}% ");
                    sb.AppendLine($"cliff type {type} {(h == on ? "ON " : "OFF")} @({pd.x:0.000},{pd.y:0.000},{pd.z:0.000}) 1.2 km grid, 3 m: max slope {maxS:0.0} deg; {line}");
                }
                sb.AppendLine($"   delta range {minD:0.00} .. {maxD:0.00} m");
                {
                    int bi = 0; double bs = -1;
                    for (int z = 0; z < N - 1; z++) for (int x = 0; x < N - 1; x++)
                    {
                        int i = x + z * N;
                        double gx = (on[i + 1] - on[i]) / sp, gz = (on[i + N] - on[i]) / sp, sl = gx * gx + gz * gz;
                        if (sl > bs) { bs = sl; bi = i; }
                    }
                    int bx = bi % N, bz = bi / N;
                    sb.AppendLine($"   steepest cell ({bx},{bz}): d={on[bi] - off[bi]:0.000} d(+x)={on[bi + 1] - off[bi + 1]:0.000} d(+z)={on[bi + N] - off[bi + N]:0.000} d(-x)={on[bi - 1] - off[bi - 1]:0.000} d(-z)={on[bi - N] - off[bi - N]:0.000}");
                    var line = new StringBuilder("   profile x: ");
                    for (int x = Math.Max(0, bx - 10); x <= Math.Min(N - 1, bx + 10); x++) line.Append($"{on[x + bz * N] - off[x + bz * N]:0.0} ");
                    sb.AppendLine(line.ToString());
                    line = new StringBuilder("   off height x: ");
                    for (int x = Math.Max(0, bx - 10); x <= Math.Min(N - 1, bx + 10); x++) line.Append($"{off[x + bz * N]:0.00} ");
                    sb.AppendLine(line.ToString());
                    ProtoTerrainTypesV1.TypeWeights((float3)grid[bi], p, out float4 w, out float w4);
                    sb.AppendLine($"   weights there: plains {w.x:0.000} hills {w.y:0.000} valleys {w.z:0.000} plateaus {w.w:0.000} badlands {w4:0.000}");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        static void Bench(StringBuilder sb)
        {
            var tex = ProtoHeight();
            var f = MakeFeature(tex, out var go);
            try
            {
                var dirs = Directions(f.center);
                foreach (bool on in new[] { false, true, false, true })
                {
                    Configure(f, on, dirs);
                    Run(f, tex, dirs, out _);
                    double best = double.MaxValue;
                    for (int r = 0; r < 5; r++) { Run(f, tex, dirs, out double ms); best = Math.Min(best, ms); }
                    sb.AppendLine($"bench terrainTypes={(on ? "ON " : "OFF")}: best of 5 = {best:0.0} ms for {dirs.Length} samples = {best * 1e6 / dirs.Length:0} ns/sample (Burst, single IJob, editor)");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }
    }

    /// <summary>Filled in after Phase A exists (keeps this probe compiling against the pre-change code).</summary>
    static class ProbeHooks
    {
        public static Action<ProtoGeographyFeature, bool, double3[]> Configure;
        public static Func<double[], double[], string> ProtectedCheck;
    }
}
