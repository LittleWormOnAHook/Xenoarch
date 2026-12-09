using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Digger.Modules.Core.Sources;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Profiling;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Phase 0 scripted test (t1302u), frame-driven so the same code runs in the Edit-mode harness and in the Development
    /// player: generate the patch, dig a vertical shaft on a four-chunk corner, dig a horizontal tunnel off its bottom across
    /// a chunk border, add freeform footholds on the shaft wall and a mound above the original surface, then verify.
    /// </summary>
    public sealed class VoxelPatchScenario
    {
        public enum Phase { Generate, Shaft, Tunnel, Add, Settle, Done }

        public struct Layout
        {
            public Vector3 shaftTop, shaftBottom, tunnelStart, tunnelEnd, moundCenter;
            public float shaftRadius, tunnelRadius, step, surfaceAtShaft, footholdRadius;
            public Vector3[] footholds;
        }

        public static Layout MakeLayout(VoxelPatchConfig cfg)
        {
            // Shaft on the corner of four 8 m chunks (16, 16) so a stroke touches the most chunks.
            float cx = cfg.sizeMeters.x * 0.5f, cz = cfg.sizeMeters.z * 0.5f;
            float s = cfg.HeightAt(cx, cz);
            var l = new Layout { shaftRadius = 1.5f, tunnelRadius = 1.25f, step = 0.5f, surfaceAtShaft = s, footholdRadius = 0.6f };
            l.shaftTop = new Vector3(cx, s + 0.75f, cz);
            l.tunnelStart = new Vector3(cx, s - 5f, cz);
            l.shaftBottom = l.tunnelStart;
            l.tunnelEnd = new Vector3(Mathf.Min(cx + 12f, cfg.sizeMeters.x - 2.5f), s - 5f, cz);
            // Footholds: freeform Add strokes on the shaft wall (never the tunnel side), climbing up, each at a different spot.
            l.footholds = new[]
            {
                new Vector3(cx - l.shaftRadius, s - 5.0f, cz),
                new Vector3(cx, s - 3.6f, cz - l.shaftRadius),
                new Vector3(cx, s - 2.2f, cz + l.shaftRadius), // its own wall spot: a top-down check must not see another foothold
            };
            float mx = 6f, mz = 6f;
            l.moundCenter = new Vector3(mx, cfg.HeightAt(mx, mz) + 0.4f, mz);
            return l;
        }

        // ---- Run state ----
        public readonly VoxelPatch Patch;
        public readonly Layout L;
        readonly List<VoxelEdit> _shaft = new List<VoxelEdit>(), _tunnel = new List<VoxelEdit>(), _add = new List<VoxelEdit>();
        readonly Vector3[] _probes;
        readonly double _strokeInterval;
        double _nextStroke;
        int _next;
        Recorder _gc;
        public Phase Current { get; private set; } = Phase.Generate;
        public bool Finished => Current == Phase.Done;

        // ---- Measurements (session = from the first stroke to the last swap) ----
        public readonly SampleBuffer TickAllMs = new SampleBuffer(20000);   // voxel main-thread ms, every session frame
        public readonly SampleBuffer TickWorkMs = new SampleBuffer(20000);  // frames where the pipeline did work
        public readonly SampleBuffer LatencyMs = new SampleBuffer(4096);    // stroke request -> mesh+collider swap
        public readonly SampleBuffer FrameMs = new SampleBuffer(20000);     // whole frame (supplied by the host)
        public readonly SampleBuffer GcAllocsPerFrame = new SampleBuffer(20000); // GC.Alloc samples in patch code per frame
        public readonly SampleBuffer BakeWorkerMaxMs = new SampleBuffer(4096), UploadMs = new SampleBuffer(4096), SwapMs = new SampleBuffer(4096);
        public readonly SampleBuffer BatchChunks = new SampleBuffer(4096), BatchEdits = new SampleBuffer(4096);
        public double GenerateWallMs, GenerateMainThreadMs;
        public int GenerateFrames;
        public int MissingGroundEvents, MismatchEvents, StrokesIssued, GcAllocsAfterWarmup, WarmupStrokes = 5;
        public long ProcessMemStart, ProcessMemPeak;
        int _batchesSeen;

        public VoxelPatchScenario(VoxelPatch patch, float strokesPerSecond = 15f)
        {
            Patch = patch;
            L = MakeLayout(patch.Config);
            _strokeInterval = 1.0 / Mathf.Max(1f, strokesPerSecond);
            Line(_shaft, L.shaftTop, L.shaftBottom, L.shaftRadius, L.step, ActionType.Dig);
            Line(_tunnel, L.tunnelStart, L.tunnelEnd, L.tunnelRadius, L.step, ActionType.Dig);
            foreach (var f in L.footholds) _add.Add(new VoxelEdit { center = f, radius = L.footholdRadius, intensity = 1f, action = ActionType.Add, brush = BrushType.Sphere });
            for (int i = 0; i < 3; i++) _add.Add(new VoxelEdit { center = L.moundCenter + new Vector3(0.4f * i, 0.2f * i, 0f), radius = 1.2f, intensity = 1f, action = ActionType.Add, brush = BrushType.Sphere });
            var cfg = patch.Config;
            float cm = cfg.ChunkMeters;
            // Ground probes: chunk-border points, the shaft rim, the mound and the tunnel line (columns that always have ground).
            _probes = new[]
            {
                new Vector3(cm, 0, cm), new Vector3(cm * 2, 0, cm), new Vector3(cm * 3, 0, cm * 3), new Vector3(cm, 0, cm * 3),
                new Vector3(L.shaftTop.x - L.shaftRadius - 0.6f, 0, L.shaftTop.z), new Vector3(L.shaftTop.x, 0, L.shaftTop.z + L.shaftRadius + 0.6f),
                new Vector3(L.moundCenter.x, 0, L.moundCenter.z), new Vector3(cm * 3, 0, L.tunnelStart.z), new Vector3(L.shaftTop.x, 0, L.shaftTop.z)
            };
            _gc = Recorder.Get("GC.Alloc");
            _gc.enabled = false;
        }

        static void Line(List<VoxelEdit> list, Vector3 a, Vector3 b, float r, float step, ActionType action)
        {
            int n = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(a, b) / step));
            for (int i = 0; i <= n; i++)
                list.Add(new VoxelEdit { center = Vector3.Lerp(a, b, i / (float)n), radius = r, intensity = 1f, action = action, brush = BrushType.Sphere });
        }

        public int TotalStrokes => _shaft.Count + _tunnel.Count + _add.Count;

        List<VoxelEdit> CurrentList => Current == Phase.Shaft ? _shaft : Current == Phase.Tunnel ? _tunnel : _add;

        public void Start()
        {
            ProcessMemStart = Profiler.GetTotalAllocatedMemoryLong();
            ProcessMemPeak = ProcessMemStart;
            Patch.BeginGenerate();
            Current = Phase.Generate;
        }

        /// <summary>One frame. nowSec = monotonic seconds; frameMs = the host's measured frame time (0 if unknown).</summary>
        public void Frame(double nowSec, double frameMs)
        {
            if (Finished) return;
            bool session = Current != Phase.Generate;

            // Patch work (measured): issue due strokes, advance the pipeline.
            _gc.FilterToCurrentThread();
            _gc.enabled = true;
            if (Current == Phase.Shaft || Current == Phase.Tunnel || Current == Phase.Add)
            {
                var list = CurrentList;
                if (_next < list.Count && nowSec >= _nextStroke)
                {
                    var e = list[_next++];
                    e.requestTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                    Patch.Enqueue(e);
                    StrokesIssued++;
                    _nextStroke = nowSec + _strokeInterval;
                }
            }
            Patch.Tick();
            _gc.enabled = false;
            _gc.CollectFromAllThreads();
            int allocs = _gc.sampleBlockCount;

            if (Current == Phase.Generate)
            {
                GenerateFrames++;
                GenerateMainThreadMs += Patch.LastTickMs;
            }
            else
            {
                TickAllMs.Add(Patch.LastTickMs);
                if (Patch.LastTickDidWork) TickWorkMs.Add(Patch.LastTickMs);
                if (frameMs > 0) FrameMs.Add(frameMs);
                GcAllocsPerFrame.Add(allocs);
                if (StrokesIssued > WarmupStrokes) GcAllocsAfterWarmup += allocs;
            }
            long mem = Profiler.GetTotalAllocatedMemoryLong();
            if (mem > ProcessMemPeak) ProcessMemPeak = mem;

            // Collect finished strokes and batch stats.
            for (int i = 0; i < Patch.CompletedCount; i++) LatencyMs.Add(Patch.CompletedLatencyMs[i]);
            Patch.CompletedCount = 0;
            if (Patch.BatchesCompleted != _batchesSeen)
            {
                _batchesSeen = Patch.BatchesCompleted;
                if (session)
                {
                    BakeWorkerMaxMs.Add(Patch.LastBatchBakeWorkerMaxMs); UploadMs.Add(Patch.LastBatchUploadMs); SwapMs.Add(Patch.LastBatchSwapMs);
                    BatchChunks.Add(Patch.LastBatchChunks); BatchEdits.Add(Patch.LastBatchEdits);
                }
            }

            // Coverage checks (not timed): visual and collider meshes agree; every probe column still has ground under it.
            if (Current != Phase.Generate)
            {
                if (Patch.VisualPhysicsMismatches() != 0) MismatchEvents++;
                if (!ProbesHaveGround()) MissingGroundEvents++;
            }

            // Phase changes.
            switch (Current)
            {
                case Phase.Generate:
                    if (Patch.Idle)
                    {
                        GenerateWallMs = Patch.LastGenerateWallMs;
                        Current = Phase.Shaft; _next = 0; _nextStroke = nowSec;
                        Patch.CompletedCount = 0;
                    }
                    break;
                case Phase.Shaft:
                    if (_next >= _shaft.Count) { Current = Phase.Tunnel; _next = 0; }
                    break;
                case Phase.Tunnel:
                    if (_next >= _tunnel.Count) { Current = Phase.Add; _next = 0; }
                    break;
                case Phase.Add:
                    if (_next >= _add.Count) Current = Phase.Settle;
                    break;
                case Phase.Settle:
                    if (Patch.Idle) Current = Phase.Done;
                    break;
            }
        }

        bool ProbesHaveGround()
        {
            var root = Patch.Root;
            float top = Patch.Config.sizeMeters.y + 5f;
            for (int i = 0; i < _probes.Length; i++)
            {
                var p = _probes[i]; p.y = top;
                if (!Patch.Raycast(new Ray(root.TransformPoint(p), root.TransformDirection(Vector3.down)), top + 5f, out _)) return false;
            }
            return true;
        }

        // ---- Verification (after the run; allocations allowed) ----

        public readonly List<string> Checks = new List<string>();
        public int Passed, Failed;
        public ulong Hash;

        void Check(bool ok, string what)
        {
            Checks.Add((ok ? "PASS " : "FAIL ") + what);
            if (ok) Passed++; else Failed++;
        }

        static string F(float v) => float.IsNaN(v) || float.IsInfinity(v) ? "none" : v.ToString("0.00", CultureInfo.InvariantCulture);

        /// <summary>Raycast and capsule checks. capsuleRadius/height approximate the player (assumption, configurable).</summary>
        public void Verify(float capsuleRadius = 0.35f, float capsuleHeight = 1.8f, float stepOffset = 0.3f)
        {
            Physics.SyncTransforms();
            var patch = Patch; var cfg = patch.Config; var root = patch.Root;
            Vector3 W(Vector3 local) => root.TransformPoint(local);
            Vector3 D(Vector3 d) => root.TransformDirection(d);
            float LY(Vector3 world) => root.InverseTransformPoint(world).y;
            float top = cfg.sizeMeters.y + 5f;
            float Down(float x, float z)
            {
                return patch.Raycast(new Ray(W(new Vector3(x, top, z)), D(Vector3.down)), top + 5f, out var h) ? LY(h.point) : float.NaN;
            }

            // 1. Undug ground matches the height function.
            { float y = Down(4f, 4f), h = cfg.HeightAt(4f, 4f); Check(Mathf.Abs(y - h) < 0.1f, $"undug ground at (4,4): collider y {F(y)} m vs height {F(h)} m (tolerance 0.10 m)"); }

            // 2. Vertical shaft: a ray down the axis reaches the bottom.
            {
                float y = Down(L.shaftTop.x, L.shaftTop.z);
                float expect = L.shaftBottom.y - L.shaftRadius;
                Check(Mathf.Abs(y - expect) < 0.6f, $"vertical shaft: ray down the axis hits y {F(y)} m (surface {F(L.surfaceAtShaft)} m, expected bottom ~{F(expect)} m)");
            }

            // 3. Horizontal tunnel open along its length.
            float tunnelLen = L.tunnelEnd.x - L.tunnelStart.x;
            {
                bool hit = patch.Raycast(new Ray(W(L.tunnelStart), D(Vector3.right)), tunnelLen + 5f, out var h);
                float d = hit ? h.distance : float.NaN;
                Check(hit && d > tunnelLen - 0.5f && d < tunnelLen + L.tunnelRadius + 0.6f, $"horizontal tunnel open: ray travels {F(d)} m before the end wall (length {F(tunnelLen)} m)");
            }

            // 4. Tunnel enclosed, and an overhang (rock above air) over it.
            {
                var mid = Vector3.Lerp(L.tunnelStart, L.tunnelEnd, 0.6f);
                bool hs = patch.Raycast(new Ray(W(mid), D(Vector3.forward)), 10f, out var side);
                bool hu = patch.Raycast(new Ray(W(mid), D(Vector3.up)), 10f, out var up);
                bool hd = patch.Raycast(new Ray(W(mid), D(Vector3.down)), 10f, out var down);
                float ds = hs ? side.distance : float.NaN, du = hu ? up.distance : float.NaN, dd = hd ? down.distance : float.NaN;
                Check(hs && hu && hd && Mathf.Abs(ds - L.tunnelRadius) < 0.5f && Mathf.Abs(du - L.tunnelRadius) < 0.5f && Mathf.Abs(dd - L.tunnelRadius) < 0.5f,
                    $"tunnel enclosed: side {F(ds)} m, ceiling {F(du)} m, floor {F(dd)} m from the axis (radius {F(L.tunnelRadius)} m)");
                float ceilingY = mid.y + (hu ? up.distance : float.NaN);
                float surf = Down(mid.x, mid.z);
                Check(hu && surf - ceilingY > 2f, $"overhang: tunnel ceiling at {F(ceilingY)} m with the ground surface at {F(surf)} m above it (two stacked surfaces, >2 m of rock)");
            }

            // 5. Tunnel crosses a chunk border (8 m chunks): a probe inside the tunnel just past the border sees walls on both sides.
            {
                float border = Mathf.Ceil((L.tunnelStart.x + 1f) / cfg.ChunkMeters) * cfg.ChunkMeters;
                bool crosses = border < L.tunnelEnd.x - 1f;
                var p = new Vector3(border + 0.1f, L.tunnelStart.y, L.tunnelStart.z);
                bool a = patch.Raycast(new Ray(W(p), D(Vector3.forward)), 5f, out var ha);
                bool b = patch.Raycast(new Ray(W(p), D(Vector3.back)), 5f, out var hb);
                Check(crosses && a && b && Mathf.Abs(ha.distance - L.tunnelRadius) < 0.5f && Mathf.Abs(hb.distance - L.tunnelRadius) < 0.5f,
                    $"chunk border at x={F(border)} m inside the tunnel: walls at {F(a ? ha.distance : float.NaN)} / {F(b ? hb.distance : float.NaN)} m (no gap)");
            }

            // 6. Shared chunk boundary voxels identical (no cracks possible at chunk borders).
            {
                int bad = patch.SharedBoundaryMismatches(out int pairs);
                Check(bad == 0 && pairs > 0, $"chunk boundaries: {pairs} neighbouring chunk pairs, {bad} mismatching shared voxels");
            }

            // 7. Freeform Add: footholds stand out from the shaft wall.
            for (int i = 0; i < L.footholds.Length; i++)
            {
                var f = L.footholds[i];
                var inward = (new Vector3(L.shaftTop.x, f.y, L.shaftTop.z) - f).normalized;
                var p = f + inward * (L.footholdRadius * 0.5f);
                float y = Down(p.x, p.z);
                // Looking down the shaft at that spot: the first hit must be the foothold top, not the shaft floor.
                bool ok = !float.IsNaN(y) && y > L.shaftBottom.y - L.shaftRadius + 0.75f && y < f.y + L.footholdRadius + 0.3f;
                Check(ok, $"foothold {i + 1} (Add on the shaft wall at y {F(f.y)} m): top at {F(y)} m, above the shaft floor");
            }

            // 8. Freeform Add above the original surface: the mound rises above the height function.
            {
                float y = Down(L.moundCenter.x, L.moundCenter.z), h = cfg.HeightAt(L.moundCenter.x, L.moundCenter.z);
                Check(y > h + 0.5f, $"Add above the original surface: mound top {F(y)} m vs original ground {F(h)} m");
            }

            // 9. Collision: a player-sized capsule drops down the shaft and walks the tunnel floor (scene physics queries;
            //    every hit must be a patch collider).
            {
                float r = capsuleRadius, half = capsuleHeight * 0.5f - r;
                var start = new Vector3(L.shaftTop.x, L.surfaceAtShaft + 3f, L.shaftTop.z);
                bool ok = CapsuleDown(start, 20f, r, half, out var feetY, out bool foreign);
                float expectFloor = L.shaftBottom.y - L.shaftRadius;
                Check(ok && !foreign && Mathf.Abs(feetY - expectFloor) < 0.6f, $"capsule (r {F(r)} m, h {F(capsuleHeight)} m) dropped down the shaft lands at {F(feetY)} m (shaft floor ~{F(expectFloor)} m){(foreign ? " [hit a non-patch collider]" : "")}");

                // Walk along the tunnel in 0.25 m steps: each step must be free and find floor within the step offset.
                float x = L.shaftTop.x, z = L.shaftTop.z, y = feetY;
                int steps = 0; bool walkOk = ok; string why = "";
                float endX = L.tunnelEnd.x - L.tunnelRadius - r - 0.2f;
                while (walkOk && x < endX)
                {
                    float nx = Mathf.Min(endX, x + 0.25f);
                    var from = new Vector3(nx, y + stepOffset + 0.05f, z);
                    if (!CapsuleDown(from + Vector3.up * 0.0f, stepOffset * 2f + 0.6f, r, half, out var ny, out foreign)) { walkOk = false; why = $"no floor at x {F(nx)}"; break; }
                    if (foreign) { walkOk = false; why = "hit a non-patch collider"; break; }
                    if (ny - y > stepOffset + 0.01f) { walkOk = false; why = $"step {F(ny - y)} m higher than {F(stepOffset)} at x {F(nx)}"; break; }
                    // Free at the new spot (no wall overlap).
                    var c0 = W(new Vector3(nx, ny + r + 0.02f, z)); var c1 = W(new Vector3(nx, ny + r + 0.02f + 2f * half, z));
                    if (Physics.CheckCapsule(c0, c1, r * 0.95f, ~0, QueryTriggerInteraction.Ignore)) { walkOk = false; why = $"capsule blocked at x {F(nx)}"; break; }
                    x = nx; y = ny; steps++;
                }
                float tunnelFloor = L.tunnelStart.y - L.tunnelRadius;
                Check(walkOk && Mathf.Abs(y - tunnelFloor) < 0.5f, $"capsule walked {steps} steps into the tunnel to x {F(x)} m, feet at {F(y)} m (tunnel floor ~{F(tunnelFloor)} m){(walkOk ? "" : "; stopped: " + why)}");
            }

            // 10. Overflow guard.
            Check(patch.OverflowChunks == 0, $"no chunk hit Digger's 65,536-vertex PolyOut cap (overflowing chunks: {patch.OverflowChunks})");

            Hash = patch.ComputeVoxelHash();
        }

        bool CapsuleDown(Vector3 localStart, float dist, float r, float half, out float feetY, out bool foreign)
        {
            var root = Patch.Root;
            var p0 = root.TransformPoint(localStart + Vector3.up * r);
            var p1 = root.TransformPoint(localStart + Vector3.up * (r + 2f * half));
            feetY = float.NaN; foreign = false;
            var hits = Physics.CapsuleCastAll(p0, p1, r, root.TransformDirection(Vector3.down), dist, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue; bool any = false;
            foreach (var h in hits)
            {
                if (h.distance <= 0f) continue; // initial overlap
                if (!Patch.Owns(h.collider)) { if (h.distance < best) foreign = true; continue; }
                if (h.distance < best) { best = h.distance; any = true; foreign = false; }
            }
            if (any) feetY = localStart.y - best;
            return any;
        }

        // ---- Report ----

        public string Markdown(string title, string environment)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            var mem = Patch.Memory();
            sb.Append("# ").Append(title).Append("\n\n").Append(environment).Append("\n\n");
            sb.Append($"Patch {Patch.Config.sizeMeters.x}x{Patch.Config.sizeMeters.z}x{Patch.Config.sizeMeters.y} m, voxel {Patch.Config.voxelSize} m, {Patch.ChunkCount} chunks of {Patch.Config.ChunkMeters} m, {Patch.Config.meshBuffers} mesh buffers, max {Patch.Config.maxChunksPerBatch} chunks per batch. Strokes: {StrokesIssued} ({_shaft.Count} shaft dig, {_tunnel.Count} tunnel dig, {_add.Count} add).\n\n");
            sb.Append(string.Format(inv, "Generation (heights, voxels, first meshes and colliders): {0:0.0} ms wall clock over {1} frames, {2:0.00} ms main thread in total.\n\n", GenerateWallMs, GenerateFrames, GenerateMainThreadMs));
            sb.Append("## Timings\n\n").Append(SampleBuffer.Header).Append('\n');
            sb.Append(TickAllMs.Row("Voxel main thread, every session frame")).Append('\n');
            sb.Append(TickWorkMs.Row("Voxel main thread, frames with pipeline work")).Append('\n');
            sb.Append(LatencyMs.Row("Stroke to mesh + collider swap")).Append('\n');
            if (FrameMs.Count > 0) sb.Append(FrameMs.Row("Whole frame")).Append('\n');
            sb.Append(UploadMs.Row("Mesh upload per batch (main thread)")).Append('\n');
            sb.Append(SwapMs.Row("Swap per batch (main thread)")).Append('\n');
            sb.Append(BakeWorkerMaxMs.Row("Collider bake, slowest chunk per batch (worker)")).Append('\n');
            sb.Append(BatchChunks.Row("Chunks per batch", "chunks")).Append('\n');
            sb.Append(BatchEdits.Row("Strokes per batch", "strokes")).Append('\n');
            sb.Append(string.Format(inv, "\nFrames over 33 ms during the session: {0}. GC.Alloc samples in patch code: {1} in total, {2} after the first {3} strokes. Missing-ground frames: {4}. Visual/collider mismatch frames: {5}.\n\n",
                FrameMs.Count > 0 ? FrameMs.CountAbove(33.0).ToString(inv) : "n/a (no frame timing in this host)", (int)GcAllocsPerFrame.Sum, GcAllocsAfterWarmup, WarmupStrokes, MissingGroundEvents, MismatchEvents));
            sb.Append("## Memory\n\n| Item | Bytes | MiB |\n|---|---|---|\n");
            void M(string n, long b) => sb.Append($"| {n} | {b.ToString(inv)} | {(b / 1048576.0).ToString("0.00", inv)} |\n");
            M("Persistent: voxels", mem.voxelBytes);
            M("Persistent: chunk side arrays (holes, counters)", mem.chunkSideBytes);
            M("Persistent: heights and normals", mem.heightNormalBytes);
            M("Persistent data total", mem.PersistentData);
            M("Pooled working: marching-cubes buffers", mem.polyPoolBytes);
            M("Pooled working: job scratch", mem.jobScratchBytes);
            M("Meshes: front vertex+index data (computed)", mem.frontMeshBytes);
            M("Meshes: back vertex+index data (computed)", mem.backMeshBytes);
            M("Meshes: peak front+back vertex data during the run (computed)", Patch.PeakMeshBytes);
            M($"Meshes: Unity runtime size, {mem.meshObjects} mesh objects (Profiler)", mem.meshRuntimeBytes);
            M("Colliders: Unity runtime size (Profiler; PhysX cooked data may not be included)", mem.colliderRuntimeBytes);
            M("Process: total allocated at start", ProcessMemStart);
            M("Process: peak total allocated during the run", ProcessMemPeak);
            M("Process: peak minus start", ProcessMemPeak - ProcessMemStart);
            sb.Append($"\nVertices {mem.vertices} in {mem.chunksWithMesh} chunks.\n\n## Checks ({Passed} passed, {Failed} failed)\n\n");
            foreach (var c in Checks) sb.Append("- ").Append(c).Append('\n');
            sb.Append($"\nVoxel hash: {Hash:X16}\n");
            return sb.ToString();
        }
    }
}
