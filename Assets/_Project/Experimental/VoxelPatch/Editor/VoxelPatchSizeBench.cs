using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using DMI.Xenoarch.Planetary;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace DMI.Xenoarch.Experimental.VoxelPatch.EditorTools
{
    /// <summary>
    /// Patch size bench (9 Dec 2026, "make it 40 m and 3 m ring"). Edit mode only, hidden (HideAndDontSave) patches far from scene content.
    /// Builds a dig-field-style patch (0.25 m voxels, 32-cell chunks, 2 mesh buffers, 8 chunks per batch, suspended colliders,
    /// render-only-edited, released back meshes, altered-column tracking) from a synthetic height grid (about 5 m relief) for each size,
    /// with 16 ms frame pacing between ticks (the workers keep running), and measures: patch objects + generate start, the hidden build,
    /// a re-match rebuild, the commit (colliders on), memory, counts, and 30 dig + 30 add strokes. 1 warm-up run + 3 measured runs per size;
    /// medians reported. Not measured here: the moon height sampling part of the seed (needs the moon; logged in Play by the probe).
    /// </summary>
    public static class VoxelPatchSizeBench
    {
        const float Voxel = 0.25f, Height = 16f, Frame = 16f;

        struct Run
        {
            public double createMs, buildWallMs, buildMaxTickMs, buildSumTickMs, rematchWallMs, rematchMaxTickMs, commitMs;
            public int buildFrames, rematchFrames, chunks, collidersOn, chunksWithMesh, vertices;
            public long persistent, pooled, meshRuntime, colliderRuntime, frontMesh;
            public double digWallMed, digWallMax, digTickMax, addWallMed, addWallMax, addTickMax;
            public int digApplied, addApplied, digChunksMax, addChunksMax;
        }

        static void ConeJob(int cones, out double median, out double max)
        {
            const int side = 129, n = side * side;
            var dirs = new NativeArray<double3>(n, Allocator.TempJob);
            var radii = new NativeArray<double>(n, Allocator.TempJob);
            var cc = new NativeArray<double4>(math.max(1, cones), Allocator.TempJob);
            var verts = new NativeArray<float3>(n, Allocator.TempJob);
            var cut = new NativeArray<byte>(n, Allocator.TempJob);
            try
            {
                for (int i = 0; i < n; i++) { dirs[i] = math.normalize(new double3((i % side) * 1e-4, 1.0, (i / side) * 1e-4)); radii[i] = 1000.0; }
                for (int k = 0; k < cones; k++) cc[k] = new double4(math.normalize(new double3(1.0, 0.0, k * 1e-3)), 0.99999);
                var job = new PlanetaryCollisionJobs.BuildVerticesJob { Directions = dirs, Radii = radii, CutoutCones = cc, CutoutCount = cones, Origin = new double3(0, 1000, 0), Vertices = verts, Cut = cut };
                var t = new List<double>();
                for (int r = 0; r < 20; r++)
                {
                    var sw = Stopwatch.StartNew();
                    job.Schedule(n, 64).Complete();
                    if (r >= 5) t.Add(sw.Elapsed.TotalMilliseconds);
                }
                t.Sort(); median = t[t.Count / 2]; max = t[t.Count - 1];
                int cutCount = 0; for (int i = 0; i < n; i++) cutCount += cut[i];
                if (cutCount != 0) Debug.LogWarning($"[VoxelPatch SizeBench] cone job: {cutCount} vertices unexpectedly cut");
            }
            finally { dirs.Dispose(); radii.Dispose(); cc.Dispose(); verts.Dispose(); cut.Dispose(); }
        }

        public static string RunAll(out string summary)        {
            var sb = new StringBuilder();
            var sizes = new[] { (32f, 8f), (40f, 3f) };
            var lines = new List<string>();
            sb.Append($"# Voxel patch size bench ({DateTime.Now:yyyy-MM-dd HH:mm:ss}), Unity {Application.unityVersion}, {SystemInfo.processorType}, {SystemInfo.processorCount} threads\n\n");
            sb.Append("Edit mode, hidden patches, synthetic ~5 m relief, 16 ms frame pacing between ticks. 1 warm-up + 3 measured runs per size, medians.\n\n");
            foreach (var (size, ring) in sizes)
            {
                var runs = new List<Run>();
                for (int k = 0; k < 4; k++) { var r = One(size, ring, k); if (k > 0) runs.Add(r); }
                sb.Append($"## {size:0} m patch, {ring:0} m ring ({size - 2f * ring:0} m diggable), {Mathf.RoundToInt(size / Voxel)} cells\n\n");
                void Row(string name, Func<Run, double> f, string unit, string fmt = "0.0")
                {
                    var v = new List<double>(); foreach (var r in runs) v.Add(f(r)); v.Sort();
                    sb.Append($"- {name}: {v[1].ToString(fmt)} {unit} (runs {string.Join(", ", v.ConvertAll(x => x.ToString(fmt)))})\n");
                }
                Row("patch objects + SetHeightGrid + generate start (main thread)", r => r.createMs, "ms");
                Row("hidden standby build, wall to idle", r => r.buildWallMs, "ms");
                Row("  frames (16 ms pacing)", r => r.buildFrames, "", "0");
                Row("  worst single tick (main thread)", r => r.buildMaxTickMs, "ms", "0.00");
                Row("  sum of ticks (main thread)", r => r.buildSumTickMs, "ms");
                Row("re-match rebuild, wall to idle", r => r.rematchWallMs, "ms");
                Row("  worst single tick (main thread)", r => r.rematchMaxTickMs, "ms", "0.00");
                Row("commit: colliders on (forced re-sync) + SyncTransforms (main thread)", r => r.commitMs, "ms", "0.00");
                Row("chunks", r => r.chunks, "", "0");
                Row("chunk colliders on", r => r.collidersOn, "", "0");
                Row("chunks with a mesh", r => r.chunksWithMesh, "", "0");
                Row("vertices", r => r.vertices, "", "0");
                Row("persistent native data (voxels, sides, heights)", r => r.persistent / 1048576.0, "MB", "0.0");
                Row("pooled working buffers", r => r.pooled / 1048576.0, "MB", "0.0");
                Row("mesh objects (runtime size, both buffers)", r => r.meshRuntime / 1048576.0, "MB", "0.0");
                Row("collider objects (runtime size)", r => r.colliderRuntime / 1048576.0, "MB", "0.00");
                Row("TOTAL per patch", r => (r.persistent + r.pooled + r.meshRuntime + r.colliderRuntime) / 1048576.0, "MB", "0.0");
                Row("dig stroke r 1 m, enqueue to swapped, median", r => r.digWallMed, "ms");
                Row("dig stroke, max", r => r.digWallMax, "ms");
                Row("dig stroke, worst tick (main thread)", r => r.digTickMax, "ms", "0.00");
                Row("dig stroke, max chunks remeshed", r => r.digChunksMax, "", "0");
                Row("add stroke r 1 m, enqueue to swapped, median", r => r.addWallMed, "ms");
                Row("add stroke, max", r => r.addWallMax, "ms");
                Row("add stroke, worst tick (main thread)", r => r.addTickMax, "ms", "0.00");
                Row("strokes applied (dig / add of 30)", r => r.digApplied * 1000 + r.addApplied, "(dig*1000+add)", "0");
                sb.Append('\n');
                var med = new List<Run>(runs); med.Sort((a, b) => a.buildWallMs.CompareTo(b.buildWallMs)); var m = med[1];
                lines.Add($"{size:0}m: build {m.buildWallMs:0} ms, rematch {m.rematchWallMs:0} ms, commit {m.commitMs:0.0} ms, total {(m.persistent + m.pooled + m.meshRuntime + m.colliderRuntime) / 1048576.0:0} MB, {m.chunks} chunks, dig {m.digWallMed:0} ms");
            }
            // Moon collision cutout cost: a 40 m site with a 3 m ring puts 7 x 7 = 49 cones in the registry instead of 1 (up to 2 live
            // sites + 1 being removed). Every rebuild of the moon's rolling collider tests each of its vertices against every cone.
            sb.Append("## Moon collision cutout cost (PlanetaryCollisionJobs.BuildVerticesJob)\n\n");
            sb.Append("129 x 129 vertices (the moon collider's 128-cell patch), no vertex inside any cone (worst case: every vertex tests every cone), " +
                      "Schedule(64) + Complete on the main thread, 5 warm-up + 15 measured runs, median and max.\n\n");
            var coneLine = new List<string>();
            foreach (int cones in new[] { 1, 3, 49, 98, 147 })
            {
                ConeJob(cones, out double med, out double max);
                sb.Append($"- {cones} cone(s): median {med:0.000} ms, max {max:0.000} ms\n");
                coneLine.Add($"{cones}:{med:0.00}");
            }
            sb.Append('\n');
            lines.Add("cone job ms " + string.Join(" ", coneLine));
            summary = string.Join("; ", lines);            return sb.ToString();
        }

        static double Ms(long t) => t * 1000.0 / Stopwatch.Frequency;

        static void PumpPaced(VoxelPatch p, out double wall, out int frames, out double maxTick, out double sumTick)
        {
            var w = Stopwatch.StartNew(); frames = 0; maxTick = 0; sumTick = 0;
            while (w.Elapsed.TotalSeconds < 60)
            {
                long t0 = Stopwatch.GetTimestamp(); p.Tick(); double ms = Ms(Stopwatch.GetTimestamp() - t0);
                frames++; sumTick += ms; if (ms > maxTick) maxTick = ms;
                if (p.Idle) break;
                double rest = Frame - ms; if (rest > 0) System.Threading.Thread.Sleep((int)rest);
            }
            wall = w.Elapsed.TotalMilliseconds;
        }

        static Run One(float size, float ring, int seed)
        {
            var r = new Run();
            var go = EditorUtility.CreateGameObjectWithHideFlags("[VoxelPatchSizeBench]", HideFlags.HideAndDontSave);
            go.transform.position = new Vector3(9000f, -3000f, 9000f);
            VoxelPatch p = null;
            try
            {
                var cfg = new VoxelPatchConfig
                {
                    voxelSize = Voxel, sizeMeters = new Vector3(size, Height, size), chunkCells = 32, meshBuffers = 2, maxChunksPerBatch = 8,
                    baseHeight = 9f, solidFloorMeters = 1.5f, edgeWallMeters = ring
                };
                int res = Mathf.RoundToInt(size / Voxel) + 1;
                var h = new float[res * res];
                for (int iz = 0; iz < res; iz++)
                for (int ix = 0; ix < res; ix++)
                {
                    float x = ix * Voxel, z = iz * Voxel;
                    h[iz * res + ix] = Mathf.Clamp(9f + 1.2f * Mathf.Sin(0.21f * x + seed) + 0.9f * Mathf.Cos(0.17f * z) + 0.4f * Mathf.Sin(0.53f * (x + z)), 2.5f, 15f);
                }
                var sw = Stopwatch.StartNew();
                p = new VoxelPatch(cfg, go.transform, null, withRenderers: true, objectFlags: HideFlags.HideAndDontSave,
                    createObject: nm => EditorUtility.CreateGameObjectWithHideFlags(nm, HideFlags.HideAndDontSave));
                p.RenderOnlyEditedChunks = true; p.ReleaseBackMeshes = true; p.EnableAlteredColumnTracking();
                p.CollidersSuspended = true;
                p.SetHeightGrid(h, res, res, Voxel);
                p.BeginGenerate();
                r.createMs = sw.Elapsed.TotalMilliseconds;
                PumpPaced(p, out r.buildWallMs, out r.buildFrames, out r.buildMaxTickMs, out r.buildSumTickMs);

                // re-match rebuild (as Commit does): heights near a point change, the whole patch is rebuilt while suspended
                float px = size * 0.3f, pz = size * 0.4f;
                for (int iz = 0; iz < res; iz++)
                for (int ix = 0; ix < res; ix++)
                {
                    float dx = ix * Voxel - px, dz = iz * Voxel - pz;
                    if (dx * dx + dz * dz < 1.75f * 1.75f) h[iz * res + ix] += 0.3f;
                }
                p.SetHeightGrid(h, res, res, Voxel);
                p.BeginGenerate();
                PumpPaced(p, out r.rematchWallMs, out r.rematchFrames, out r.rematchMaxTickMs, out _);

                sw.Restart();
                p.CollidersSuspended = false;
                Physics.SyncTransforms();
                r.commitMs = sw.Elapsed.TotalMilliseconds;

                var mem = p.Memory();
                r.chunks = p.ChunkCount; r.collidersOn = p.EnabledColliderCount; r.chunksWithMesh = mem.chunksWithMesh; r.vertices = mem.vertices;
                r.persistent = mem.PersistentData; r.pooled = mem.PooledWorking; r.meshRuntime = mem.meshRuntimeBytes; r.colliderRuntime = mem.colliderRuntimeBytes; r.frontMesh = mem.frontMeshBytes;

                var rnd = new System.Random(1234 + seed);
                float lo = ring + 1.5f, hi = size - ring - 1.5f;
                for (int pass = 0; pass < 2; pass++)
                {
                    bool add = pass == 1;
                    var walls = new List<double>(); double tickMax = 0; int applied = 0, chunksMax = 0;
                    for (int i = 0; i < 30; i++)
                    {
                        float x = lo + (float)rnd.NextDouble() * (hi - lo), z = lo + (float)rnd.NextDouble() * (hi - lo);
                        float g = p.GroundHeightAt(x, z);
                        bool ok = add ? p.AddAtSurface(new Vector3(x, g, z), Vector3.up, 1f) : p.Dig(new Vector3(x, g - 0.35f, z), 1f);
                        if (!ok) continue;
                        applied++;
                        PumpPaced(p, out double wall, out _, out double mt, out _);
                        walls.Add(wall); if (mt > tickMax) tickMax = mt; if (p.LastBatchChunks > chunksMax) chunksMax = p.LastBatchChunks;
                    }
                    walls.Sort();
                    double med = walls.Count > 0 ? walls[walls.Count / 2] : 0, mx = walls.Count > 0 ? walls[walls.Count - 1] : 0;
                    if (add) { r.addWallMed = med; r.addWallMax = mx; r.addTickMax = tickMax; r.addApplied = applied; r.addChunksMax = chunksMax; }
                    else { r.digWallMed = med; r.digWallMax = mx; r.digTickMax = tickMax; r.digApplied = applied; r.digChunksMax = chunksMax; }
                }
            }
            finally
            {
                if (p != null) { p.CompleteAllForTeardown(); p.Dispose(); }
                Object.DestroyImmediate(go);
            }
            return r;
        }
    }
}