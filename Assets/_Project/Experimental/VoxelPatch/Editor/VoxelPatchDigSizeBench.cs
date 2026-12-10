using System;
using System.Collections.Generic;
using System.Text;
using Digger.Modules.Core.Sources;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace DMI.Xenoarch.Experimental.VoxelPatch.EditorTools
{
    /// <summary>
    /// Dig size vs aim distance and angle (Anthony, 9 Dec 2026: "it dug smaller sizes further away, up close it's a huge dig"). Edit mode,
    /// one hidden flat patch (24 m, 3 m wall, 0.25 m voxels) regenerated per case. The aim is a camera ray from an eye point to a ground
    /// point at the patch centre (slant distance L, angle below horizontal a); each stroke re-casts the same ray against the patch
    /// colliders, exactly like holding the mouse still in Play, and digs with the given centre policy. One stroke and a 1 s hold
    /// (15 strokes, the scene's strokesPerSecond) are measured: removed volume (solid voxels lost x voxel volume), deepest point,
    /// crater width along and across the view.
    /// </summary>
    public static class VoxelPatchDigSizeBench
    {
        const float Voxel = 0.25f, Size = 24f, Height = 16f, Ground = 9f, Reach = 14f;
        public const int HoldStrokes = 15;

        public struct Case { public float slant, angleDeg; public string label; }
        public struct Result { public float single, held, heldSmooth, singleDepth, heldDepth, heldAlong, heldAcross; public int heldApplied, missed, saturated; public string trace; }

        public static VoxelPatch Make(out GameObject go, int forceGeologyClass = 0)
        {
            go = EditorUtility.CreateGameObjectWithHideFlags("[VoxelPatchDigSizeBench]", HideFlags.HideAndDontSave);
            go.transform.position = new Vector3(-9000f, -3000f, 9000f);
            var cfg = new VoxelPatchConfig
            {
                voxelSize = Voxel, sizeMeters = new Vector3(Size, Height, Size), chunkCells = 32, meshBuffers = 2, maxChunksPerBatch = 8,
                baseHeight = Ground, solidFloorMeters = 1.5f, edgeWallMeters = 3f, largeAmplitude = 0f, smallAmplitude = 0f, forceGeologyClass = forceGeologyClass
            };
            var p = new VoxelPatch(cfg, go.transform, null, withRenderers: false, objectFlags: HideFlags.HideAndDontSave,
                createObject: nm => EditorUtility.CreateGameObjectWithHideFlags(nm, HideFlags.HideAndDontSave));
            return p;
        }

        public static void Pump(VoxelPatch p)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!p.Idle && sw.Elapsed.TotalSeconds < 60) { p.Tick(); System.Threading.Thread.Sleep(1); }
            Physics.SyncTransforms();
        }

        /// <summary>Like <see cref="Solid"/> but each voxel counts its inside fraction (SDF value -V..V mapped to 1..0), so a partly dug voxel counts partly: a smooth volume for the hardness bench.</summary>
        public static float SolidSmooth(VoxelPatch p, float cx, float cz, float h)
        {
            float n = 0f, vs = p.Config.voxelSize;
            int ny = Mathf.RoundToInt(p.Config.sizeMeters.y / vs);
            int x0 = Mathf.FloorToInt((cx - h) / vs), x1 = Mathf.CeilToInt((cx + h) / vs);
            int z0 = Mathf.FloorToInt((cz - h) / vs), z1 = Mathf.CeilToInt((cz + h) / vs);
            for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
            for (int y = 0; y <= ny; y++)
            {
                float v = p.VoxelValueAt(new Unity.Mathematics.int3(x, y, z));
                if (!float.IsNaN(v)) n += Mathf.Clamp01(0.5f - v / (2f * vs));
            }
            return n;
        }

        /// <summary>Solid voxels in a box (patch-local metres) around (cx, cz), half-size h, whole height.</summary>
        public static int Solid(VoxelPatch p, float cx, float cz, float h)
        {
            int n = 0, ny = Mathf.RoundToInt(p.Config.sizeMeters.y / p.Config.voxelSize);
            int x0 = Mathf.FloorToInt((cx - h) / p.Config.voxelSize), x1 = Mathf.CeilToInt((cx + h) / p.Config.voxelSize);
            int z0 = Mathf.FloorToInt((cz - h) / p.Config.voxelSize), z1 = Mathf.CeilToInt((cz + h) / p.Config.voxelSize);
            for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
            for (int y = 0; y <= ny; y++)
            {
                float v = p.VoxelValueAt(new Unity.Mathematics.int3(x, y, z));
                if (!float.IsNaN(v) && v < 0f) n++;
            }
            return n;
        }

        /// <summary>
        /// Runs one case: fresh flat ground, eye at slant distance / angle from the target (view along +x), one stroke, then the
        /// rest of a 1 s hold. press = false: the old stroke (every stroke at the new ray hit); true: <see cref="VoxelPatchDigPress"/>.
        /// </summary>
        public static Result Run(VoxelPatch p, Case c, float radius, bool press, float intensity, int strokes = HoldStrokes, bool uncapped = false, float strength01 = 1f, float rating = 0f, int repeatCap = 0)
        {
            var res = new Result();
            p.BeginGenerate(); Pump(p);
            var root = p.Root;
            float cx = Size * 0.5f, cz = Size * 0.5f, a = c.angleDeg * Mathf.Deg2Rad;
            var target = new Vector3(cx, Ground, cz);
            var eye = target + new Vector3(-Mathf.Cos(a) * c.slant, Mathf.Sin(a) * c.slant, 0f);
            var we = root.TransformPoint(eye);
            var dir = (root.TransformPoint(target) - we).normalized;
            var ray = new Ray(we, dir);
            float box = radius * 2f + 5f, vv = Voxel * Voxel * Voxel;
            int s0 = Solid(p, cx, cz, box);
            float sm0 = SolidSmooth(p, cx, cz, box);
            var pr = new VoxelPatchDigPress();
            for (int i = 0; i < strokes; i++)
            {
                // the dig field casts reach + 2.5 r while a press is active (the hole may be deeper than the reach)
                bool hitOk = p.Raycast(ray, press && pr.active ? Reach + 2.5f * radius : Reach, out var hit);
                Vector3 w;
                if (press)
                {
                    pr.maxRepeats = uncapped ? int.MaxValue : repeatCap > 0 ? repeatCap : VoxelPatchDigAim.MaxRepeatsAtSpot;
                    if (!pr.Resolve(ray, hitOk, hitOk ? hit.point : Vector3.zero, hitOk ? hit.normal : Vector3.up, radius, Reach + 2.5f * radius, out var at, out var nn, out bool plane))
                    { if (pr.Saturated) res.saturated++; else res.missed++; res.trace += $"  s{i}: {(pr.Saturated ? "skipped, sphere already dug" : "nothing to dig")} (hit {hitOk})\n"; continue; }
                    w = VoxelPatchDigAim.Centre(at, nn, radius);
                }
                else
                {
                    if (!hitOk)
                    {
                        res.missed++;
                        bool far = p.Raycast(ray, 200f, out var h2);
                        res.trace += $"  s{i}: MISS within {Reach} m" + (far ? $" (hit at {h2.distance:0.00} m, local {F3(root.InverseTransformPoint(h2.point))})" : " (no hit within 200 m)") + "\n";
                        continue;
                    }
                    w = OldCentre(hit.point, hit.normal, dir, radius);
                }
                var wl = root.InverseTransformPoint(w);
                bool ok = p.Dig(wl, radius, intensity, BrushType.Sphere, rating);
                if (ok) res.heldApplied++;
                res.trace += $"  s{i}: hit {(hitOk ? hit.distance.ToString("0.00") + " m local " + F3(root.InverseTransformPoint(hit.point)) : "none")} centre {F3(wl)} -> {(ok ? "queued" : "refused")} {p.LastEditResult}\n";
                Pump(p);
                if (i == 0)
                {
                    res.single = (s0 - Solid(p, cx, cz, box)) * vv;
                    res.singleDepth = Ground - MinGround(p, cx, cz, box, out _, out _);
                }
            }
            res.held = (s0 - Solid(p, cx, cz, box)) * vv;
            res.heldSmooth = (sm0 - SolidSmooth(p, cx, cz, box)) * vv;
            res.heldDepth = Ground - MinGround(p, cx, cz, box, out res.heldAlong, out res.heldAcross);
            return res;
        }
        static float MinGround(VoxelPatch p, float cx, float cz, float h, out float along, out float across)
        {
            float mn = Ground; float xmin = 1e9f, xmax = -1e9f, zmin = 1e9f, zmax = -1e9f;
            for (float x = cx - h; x <= cx + h; x += Voxel)
            for (float z = cz - h; z <= cz + h; z += Voxel)
            {
                float g = GroundAt(p, x, z);
                if (float.IsNaN(g)) continue;
                if (g < mn) mn = g;
                if (g < Ground - 0.1f) { xmin = Mathf.Min(xmin, x); xmax = Mathf.Max(xmax, x); zmin = Mathf.Min(zmin, z); zmax = Mathf.Max(zmax, z); }
            }
            along = xmax >= xmin ? xmax - xmin + Voxel : 0f; across = zmax >= zmin ? zmax - zmin + Voxel : 0f;
            return mn;
        }

        public static float GroundAt(VoxelPatch p, float x, float z)
        {
            float top = p.Config.sizeMeters.y + 5f;
            var o = p.Root.TransformPoint(new Vector3(x, top, z));
            return p.Raycast(new Ray(o, Vector3.down), top + 5f, out var h) ? p.Root.InverseTransformPoint(h.point).y : float.NaN;
        }

        static string F3(Vector3 v) => $"({v.x:0.00}, {v.y:0.00}, {v.z:0.00})";

        public static List<Case> Cases()
        {
            var l = new List<Case>();
            foreach (float L in new[] { 2f, 6f, 10f, 13.9f })
            {
                l.Add(new Case { slant = L, angleDeg = Mathf.Asin(Mathf.Min(1f, 1.7f / L)) * Mathf.Rad2Deg, label = "standing (eye 1.7 m)" });
                l.Add(new Case { slant = L, angleDeg = 60f, label = "steep 60 deg" });
                l.Add(new Case { slant = L, angleDeg = 8f, label = "grazing 8 deg" });
            }
            return l;
        }

        public static string Table(string title, VoxelPatch p, float radius, bool press, float intensity, out float singleMin, out float singleMax, out float heldMin, out float heldMax)
        {
            var sb = new StringBuilder();
            sb.Append($"### {title}\n\n| aim | slant m | angle deg | 1 stroke m3 | 1 stroke depth m | 1 s hold m3 | hold depth m | hold along x across m | strokes applied / missed / skipped (dug) |\n|---|---|---|---|---|---|---|---|---|\n");
            singleMin = heldMin = float.MaxValue; singleMax = heldMax = 0f;
            var traces = new StringBuilder();
            foreach (var c in Cases())
            {
                var r = Run(p, c, radius, press, intensity);
                singleMin = Mathf.Min(singleMin, r.single); singleMax = Mathf.Max(singleMax, r.single);
                heldMin = Mathf.Min(heldMin, r.held); heldMax = Mathf.Max(heldMax, r.held);
                if (c.slant == 6f && c.angleDeg == 60f || c.slant == 13.9f && c.angleDeg == 8f) traces.Append($"{title}, {c.label}, {c.slant} m:\n{r.trace}\n");
                sb.Append($"| {c.label} | {c.slant:0.0} | {c.angleDeg:0} | {r.single:0.00} | {r.singleDepth:0.00} | {r.held:0.00} | {r.heldDepth:0.00} | {r.heldAlong:0.0} x {r.heldAcross:0.0} | {r.heldApplied} / {r.missed} / {r.saturated} |\n");
            }
            sb.Append($"\n1 stroke: {singleMin:0.00}..{singleMax:0.00} m3 (ratio {singleMax / Mathf.Max(1e-3f, singleMin):0.0}); 1 s hold: {heldMin:0.00}..{heldMax:0.00} m3 (ratio {heldMax / Mathf.Max(1e-3f, heldMin):0.0})\n\n");
            sb.Append("<details><summary>per-stroke traces</summary>\n\n```\n").Append(traces).Append("```\n</details>\n\n");
            return sb.ToString();
        }

        public static Vector3 OldCentre(Vector3 hit, Vector3 n, Vector3 dir, float r) => hit - n * (r * 0.35f);

        /// <summary>Strength sweep: strokes held on one spot (the press plane) at a given Digger intensity, with the repeat cap lifted.</summary>
        /// <summary>Fine intensity calibration: one anchored stroke on flat ground (r 1 m), dig removed and add gained m3, plus the
        /// dig depth at the stroke centre and the width of the dip (columns lowered more than 2 cm).</summary>
        public static string Calibration(VoxelPatch p, float radius)
        {
            var sb = new StringBuilder();
            var c = new Case { slant = 6f, angleDeg = Mathf.Asin(1.7f / 6f) * Mathf.Rad2Deg, label = "standing" };
            sb.Append("### intensity calibration, one anchored stroke (standing 6 m, r 1 m)\n\n| intensity | dig m3 | dig depth m | dip width m | add m3 |\n|---|---|---|---|---|\n");
            foreach (float k in new[] { 0.2f, 0.25f, 0.3f, 0.35f, 0.4f, 0.45f, 0.5f, 0.6f, 0.7f, 0.8f, 0.9f, 1f, 1.25f, 1.5f, 2f, 2.5f, 3f })
            {
                var r = Run(p, c, radius, true, k, 1, true);
                sb.Append($"| {k:0.00} | {r.held:0.000} | {r.heldDepth:0.00} | {r.heldAcross:0.00} | {AddRun(p, c, radius, k, 1, false):0.000} |\n");
            }
            sb.Append('\n');
            return sb.ToString();
        }

        /// <summary>Tool strength setting (Ctrl + scroll): one tap and a 1 s held press (15 strokes, strength repeat cap) for dig, and one
        /// add tap, at 5..100 %, as volume and as a share of the 100 % value.</summary>
        public static string StrengthSetting(VoxelPatch p, float radius, out string summary)
        {
            var sb = new StringBuilder();
            var c = new Case { slant = 6f, angleDeg = Mathf.Asin(1.7f / 6f) * Mathf.Rad2Deg, label = "standing" };
            int[] pcts = { 5, 10, 25, 50, 75, 100 };
            var tap = new float[pcts.Length]; var hold = new float[pcts.Length]; var add = new float[pcts.Length]; var depth = new float[pcts.Length];
            for (int s = 0; s < pcts.Length; s++)
            {
                float k = VoxelPatchDigAim.DigIntensityFor(pcts[s] / 100f);
                var r1 = Run(p, c, radius, true, k, 1, false, pcts[s] / 100f);
                var r15 = Run(p, c, radius, true, k, 15, false, pcts[s] / 100f);
                tap[s] = r1.held; hold[s] = r15.held; depth[s] = r1.heldDepth;
                add[s] = AddRun(p, c, radius, VoxelPatchDigAim.AddIntensityFor(pcts[s] / 100f), 1, true);
            }
            int full = pcts.Length - 1;
            sb.Append("### tool strength setting (Ctrl + scroll), standing 6 m, r 1 m\n\n| strength | dig intensity | 1 dig tap m3 | share of 100 % | tap depth m | 1 s held dig m3 | share | 1 add tap m3 | share |\n|---|---|---|---|---|---|---|---|---|\n");
            var sum = new List<string>();
            for (int s = 0; s < pcts.Length; s++)
            {
                sb.Append($"| {pcts[s]} % | {VoxelPatchDigAim.DigIntensityFor(pcts[s] / 100f):0.00} | {tap[s]:0.000} | {tap[s] / tap[full]:P0} | {depth[s]:0.00} | {hold[s]:0.000} | {hold[s] / hold[full]:P0} | {add[s]:0.000} | {add[s] / add[full]:P0} |\n");
                if (pcts[s] == 10 || pcts[s] == 50 || pcts[s] == 100) sum.Add($"{pcts[s]}%: tap {tap[s]:0.00} m3, hold {hold[s]:0.00}, add {add[s]:0.00}");
            }
            sb.Append('\n');
            summary = string.Join("; ", sum);
            return sb.ToString();
        }

        public static string StrengthSweep(VoxelPatch p, float radius)
        {
            var sb = new StringBuilder();
            var c = new Case { slant = 6f, angleDeg = Mathf.Asin(1.7f / 6f) * Mathf.Rad2Deg, label = "standing" };
            int[] marks = { 1, 2, 3, 5, 8, 15, 30 };
            sb.Append(Calibration(p, radius));
            sb.Append("### strength sweep: dig removed m3 after N held strokes on one spot (standing 6 m, r 1 m, 0.25 m voxels)\n\n| intensity |");
            foreach (int m in marks) sb.Append($" {m} stroke(s) |");
            sb.Append(" depth after 30 m |\n|---|"); foreach (int m in marks) sb.Append("---|"); sb.Append("---|\n");
            foreach (float k in new[] { 0.03f, 0.05f, 0.1f, 0.15f, 0.2f, 0.3f, 0.5f, 0.75f, 1f, 1.5f, 2f, 3f })
            {
                sb.Append($"| {k:0.00} |");
                float depth = 0f;
                foreach (int m in marks) { var r = Run(p, c, radius, true, k, m, true); sb.Append($" {r.held:0.000} |"); depth = r.heldDepth; }
                sb.Append($" {depth:0.00} |\n");
            }
            sb.Append('\n');
            sb.Append("### strength sweep: add m3 above the ground after N taps on one spot, re-aimed at the new surface / anchored on the original surface (6 m standing, r 1 m)\n\n| intensity |");
            foreach (int m in marks) sb.Append($" {m} stroke(s) |");
            sb.Append("\n|---|"); foreach (int m in marks) sb.Append("---|"); sb.Append("\n");
            foreach (float k in new[] { 0.1f, 0.3f, 0.5f, 1f, 3f })
            {
                sb.Append($"| {k:0.00} |");
                foreach (int m in marks) sb.Append($" {AddRun(p, c, radius, k, m, false):0.000} / {AddRun(p, c, radius, k, m, true):0.000} |");
                sb.Append("\n");
            }
            sb.Append('\n');
            return sb.ToString();
        }

        static float AddRun(VoxelPatch p, Case c, float radius, float intensity, int strokes, bool anchored)
        {
            p.BeginGenerate(); Pump(p);
            var root = p.Root;
            float cx = Size * 0.5f, cz = Size * 0.5f, a = c.angleDeg * Mathf.Deg2Rad;
            var target = new Vector3(cx, Ground, cz);
            var eye = target + new Vector3(-Mathf.Cos(a) * c.slant, Mathf.Sin(a) * c.slant, 0f);
            var we = root.TransformPoint(eye);
            var ray = new Ray(we, (root.TransformPoint(target) - we).normalized);
            float box = radius * 2f + 5f, vv = Voxel * Voxel * Voxel;
            int s0 = Solid(p, cx, cz, box);
            var firstHit = Vector3.zero; var firstN = Vector3.up;
            for (int i = 0; i < strokes; i++)
            {
                if (!p.Raycast(ray, Reach, out var hit)) continue;
                if (i == 0) { firstHit = hit.point; firstN = hit.normal; }
                if (anchored) { hit.point = firstHit; hit.normal = firstN; }
                var hl = root.InverseTransformPoint(hit.point);
                var nl = root.InverseTransformDirection(hit.normal);
                p.Add(hl - nl.normalized * (radius * VoxelPatch.AddSinkFraction), radius, intensity);
                Pump(p);
            }
            return (Solid(p, cx, cz, box) - s0) * vv;
        }

        public static string RunAll(out string summary)
        {
            var sb = new StringBuilder();
            sb.Append($"# Dig size vs aim distance and angle ({DateTime.Now:yyyy-MM-dd HH:mm:ss})\n\nFlat ground, brush r 1 m, reach {Reach} m, 1 s hold = {HoldStrokes} strokes re-aimed each stroke. " +
                      "Ideal sphere-in-flat-ground volume for r 1 m sunk 0.35 r: 3.15 m3.\n\n");
            var p = Make(out var go);
            try
            {
                sb.Append(Table("old stroke (every stroke at the new ray hit, centre = hit - normal x 0.35 r, strength 1)", p, 1f, false, 1f, out var a0, out var a1, out var h0, out var h1));
                summary = $"old: 1 stroke {a0:0.00}..{a1:0.00} m3, 1 s hold {h0:0.00}..{h1:0.00} m3";
                sb.Append($"### tap volume vs stroke strength (standing, 6 m, r 1 m; preview sphere in the ground = 3.15 m3)\n\n| strength | 1 stroke m3 | depth m | 2 strokes m3 | 15 strokes held (press) m3 |\n|---|---|---|---|---|\n");
                var c6 = new Case { slant = 6f, angleDeg = Mathf.Asin(1.7f / 6f) * Mathf.Rad2Deg, label = "standing" };
                foreach (float k in new[] { 1f, 2f, 3f, 4f })
                {
                    var r1 = Run(p, c6, 1f, true, k, 1); var r2 = Run(p, c6, 1f, true, k, 2); var r15 = Run(p, c6, 1f, true, k);
                    sb.Append($"| {k:0} | {r1.held:0.00} | {r1.heldDepth:0.00} | {r2.held:0.00} | {r15.held:0.00} |\n");
                }
                sb.Append('\n');
                sb.Append(StrengthSweep(p, 1f));
                sb.Append(StrengthSetting(p, 1f, out var strengthSummary)); summary += "; " + strengthSummary;
                sb.Append(Table($"new stroke (VoxelPatchDigPress, strength {VoxelPatchDigAim.DigIntensity:0.##})", p, 1f, true, VoxelPatchDigAim.DigIntensity, out var b0, out var b1, out var g0, out var g1));
                summary += $"; new: 1 stroke {b0:0.00}..{b1:0.00} m3, 1 s hold {g0:0.00}..{g1:0.00} m3";
            }
            finally { p.Dispose(); UnityEngine.Object.DestroyImmediate(go); }
            return sb.ToString();
        }
    }
}
