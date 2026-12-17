using System;
using System.Diagnostics;
using Digger.Modules.Core.Sources;
using Digger.Modules.Core.Sources.Jobs;
using Digger.Modules.Core.Sources.NativeCollections;
using Digger.Modules.Core.Sources.Polygonizers;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>One queued terrain edit in patch-local metres. Dig and Add only in Phase 0 (both are Digger's own actions).</summary>
    public struct VoxelEdit
    {
        public float3 center;
        public float radius;
        public float intensity;
        public ActionType action;
        public BrushType brush;
        public long requestTimestamp; // Stopwatch timestamp when the edit was requested
        /// <summary>Cone height / radius for <see cref="BrushType.Stalagmite"/> (0 = 1); for the Sphere brush it is the vertical
        /// semi-axis / radius, so below 1 it is a flattened disc (ellipsoid). 0 = 1.</summary>
        public float heightRatio;
        /// <summary>Stalagmite cone pointing down (tip at the bottom) instead of up.</summary>
        public bool upsideDown;
        /// <summary>Tool hardness rating of a dig stroke (Phase 3): a voxel harder than this loses only a capped share per stroke. 0 = no limit (the old behaviour).</summary>
        public float rating;
        /// <summary>Hardness window of a dig stroke (tool retune, 10 Dec 2026): voxels whose class hardness is below <see cref="hardMin"/> or above <see cref="hardMax"/> are left untouched (0 = no limit). Burster: min 3 (hard only); brush: max 2 (soft only).</summary>
        public float hardMin, hardMax;
    }

    /// <summary>Tool head shapes offered by the game's swappable heads, mapped onto Digger's brushes.</summary>
    public enum VoxelHead : byte { Sphere, Disc, Cube, Cone }

    public static class VoxelHeads
    {
        /// <summary>Disc: vertical semi-axis as a fraction of the radius (flattened ellipsoid).</summary>
        public const float DiscFlatten = 0.35f;
        /// <summary>Cone: height / radius.</summary>
        public const float ConeHeightRatio = 1.6f;

        /// <summary>Fills brush, heightRatio and upsideDown of an edit for a head. The cone points down (narrow deep bite).</summary>
        public static void Shape(ref VoxelEdit e, VoxelHead head)
        {
            e.upsideDown = false;
            switch (head)
            {
                case VoxelHead.Disc: e.brush = BrushType.Sphere; e.heightRatio = DiscFlatten; break;
                case VoxelHead.Cube: e.brush = BrushType.RoundedCube; e.heightRatio = 1f; break;
                case VoxelHead.Cone: e.brush = BrushType.Stalagmite; e.heightRatio = ConeHeightRatio; e.upsideDown = true; break;
                default: e.brush = BrushType.Sphere; e.heightRatio = 1f; break;
            }
        }
    }

    /// <summary>What the edit guard did to a stroke.</summary>
    public enum EditResult : byte { Applied, Clipped, Rejected }

    /// <summary>
    /// Phase 0 project-owned voxel patch host (approved t1302u). Runs Digger PRO's own Burst jobs (SimpleVoxelGenerationJob,
    /// VoxelModificationJob, MarchingCubesJob) on plain NativeArrays with no Terrain, DiggerSystem or DiggerMaster. Digger
    /// source is not modified.
    ///
    /// Asynchronous pipeline driven by <see cref="Tick"/> once per frame; the main thread never waits on a running job:
    ///   Idle -> (edits scheduled: VoxelModificationJob per touched chunk, chained per chunk)
    ///   Meshing -> MarchingCubesJob in waves of <see cref="VoxelPatchConfig.meshBuffers"/> pooled PolyOut buffers; each
    ///              finished wave is uploaded into the chunk's BACK mesh while the front mesh keeps rendering and colliding
    ///   Baking  -> Physics.BakeMesh on worker threads for every back mesh
    ///   Swap    -> renderer mesh and collider mesh switch to the back mesh in the same frame (visual hole == physics hole)
    /// All working memory is allocated once in the constructor and reused, so steady-state edits allocate no managed memory.
    /// Not wired to any planetary or production system; isolated test scene only.
    /// </summary>
    public sealed class VoxelPatch : IDisposable
    {
        enum State { Idle, Generating, Meshing, Baking }

        sealed class Column
        {
            public int2 coord;
            public NativeArray<float> heights;  // (SizeVox+2)^2, Digger layout
            public NativeArray<float3> normals;
        }

        sealed class Chunk
        {
            public int index;
            public int3 coord;
            public int3 voxelOrigin;
            public float3 originMeters;
            public Column column;
            public NativeArray<Voxel> voxels;
            public NativeArray<int> holes, newHoles, modified;
            public NativeArray<long> removed, added;
            public JobHandle modHandle;
            public GameObject go;
            public MeshFilter filter;
            public MeshRenderer renderer;
            public MeshCollider collider;
            public readonly Mesh[] meshes = new Mesh[2];
            public int front;           // index of the mesh currently rendered and collided
            public int backVertices;
            public int frontVertices;
            public bool dirty;          // needs remesh
            public bool inBatch;
            public bool overflow;
            public bool edited;         // a stroke has touched this chunk since generation (dig-anywhere: renderer gate)
            public bool maskPending;    // edited in the batch in flight: rescan its altered columns when the batch swaps
            public Mesh Back => meshes[1 - front];
            public Mesh Front => meshes[front];
        }

        static readonly ProfilerMarker s_tick = new ProfilerMarker("VoxelPatch.Tick");
        static readonly ProfilerMarker s_upload = new ProfilerMarker("VoxelPatch.MeshUpload");
        static readonly ProfilerMarker s_swap = new ProfilerMarker("VoxelPatch.Swap");
        static readonly ProfilerMarker s_schedule = new ProfilerMarker("VoxelPatch.Schedule");

        public readonly VoxelPatchConfig Config;
        public readonly Transform Root;
        readonly Column[] _columns;
        readonly Chunk[] _chunks;
        readonly Material _material;

        // Pooled working buffers (allocated once).
        readonly PolyOut[] _poly;
        readonly NativeCounter[] _counters;
        readonly Chunk[] _waveChunks;
        NativeArray<JobHandle> _handles;
        NativeArray<EntityId> _bakeIds;
        NativeArray<long> _bakeTicks;
        NativeArray<Voxel> _noInput;
        NativeArray<float> _noAlphamaps;
        // Optional sampled ground (Phase 1: a planet's own height function). Not created = the analytic stand-in.
        NativeArray<float> _heightGrid;
        int2 _heightGridRes;
        float _heightGridSpacing;
        readonly Chunk[] _batch;
        int _batchCount;
        readonly Chunk[] _bakeChunks;
        int _bakeCount;

        // Edit queue (ring) and the edits of the batch in flight.
        readonly VoxelEdit[] _pending;
        int _pendingHead, _pendingCount;
        readonly long[] _batchRequests;
        int _batchEditCount;

        State _state;
        int _waveStart, _waveCount;
        JobHandle _stageHandle;
        long _batchStart, _bakeScheduled;
        bool _disposed;

        // ---- Results for tests and benchmarks (read by the harness; no allocation) ----
        /// <summary>Stroke-to-swap latencies (ms) of edits finished since the harness last reset <see cref="CompletedCount"/>.</summary>
        public readonly double[] CompletedLatencyMs;
        public int CompletedCount;
        /// <summary>Main-thread milliseconds spent in the last <see cref="Tick"/>.</summary>
        public double LastTickMs { get; private set; }
        public bool LastTickDidWork { get; private set; }
        public int BatchesCompleted { get; private set; }
        /// <summary>Phase 3 C30 diagnosis (read-only): voxel values down one column (patch-local x, z) in every chunk layer, plus each chunk's mesh state.</summary>
        public string DiagColumn(float x, float z)
        {
            var cc = Config.ChunkCount; int sv = SizeVox, n = Config.chunkCells; float vs = Config.voxelSize; var sb = new System.Text.StringBuilder("ground " + GroundHeightAt(x, z).ToString("0.000"));
            int cx = math.clamp((int)(x / (n * vs)), 0, cc.x - 1), cz = math.clamp((int)(z / (n * vs)), 0, cc.z - 1);
            for (int y = 0; y < cc.y; y++)
            {
                var c = _chunks[(cx * cc.z + cz) * cc.y + y]; c.modHandle.Complete();
                int px = math.clamp((int)math.round(x / vs) - c.voxelOrigin.x, 0, sv - 1), pz = math.clamp((int)math.round(z / vs) - c.voxelOrigin.z, 0, sv - 1);
                sb.Append(" | L" + y + " dirty=" + c.dirty + " front=" + c.frontVertices + " back=" + c.backVertices + " ovf=" + c.overflow + " v:");
                for (int py = 0; py < sv; py++) { var vx = c.voxels[px * sv * sv + py * sv + pz]; float v = vx.Value; if (math.abs(v) < 0.6f || vx.Alteration != 0) sb.Append(" y" + ((c.voxelOrigin.y + py) * vs).ToString("0.00") + "=" + v.ToString("0.00") + (vx.Alteration != 0 ? "a" + vx.Alteration : "")); }
            }
            return sb.ToString();
        }
        public int OverflowChunks { get; private set; }
        /// <summary>Phase 3 C30 diagnosis (read-only): compares the voxel values two neighbouring chunks hold for their shared face
        /// (chunk A index n and n+1 against chunk B index 0 and 1 along each axis). Marching cubes stays crack-free only if they are equal.</summary>
        public string DiagSharedFaces()
        {
            var cc = Config.ChunkCount; int sv = SizeVox, n = Config.chunkCells, pairs = 0, mism = 0; float maxd = 0f; var where = new System.Text.StringBuilder();
            for (int i = 0; i < _chunks.Length; i++) _chunks[i].modHandle.Complete();
            for (int i = 0; i < _chunks.Length; i++)
            {
                var a = _chunks[i];
                for (int ax = 0; ax < 3; ax++)
                {
                    var bc = a.coord; bc[ax] += 1; if (bc.x >= cc.x || bc.y >= cc.y || bc.z >= cc.z) continue;
                    var b = _chunks[(bc.x * cc.z + bc.z) * cc.y + bc.y]; pairs++; int pm = 0;
                    for (int k = 0; k < 2; k++)
                    for (int u = 0; u < sv; u++)
                    for (int v = 0; v < sv; v++)
                    {
                        int3 pa = ax == 0 ? new int3(n + k, u, v) : ax == 1 ? new int3(u, n + k, v) : new int3(u, v, n + k);
                        int3 pb = pa; pb[ax] = k;
                        float va = a.voxels[pa.x * sv * sv + pa.y * sv + pa.z].Value, vb = b.voxels[pb.x * sv * sv + pb.y * sv + pb.z].Value;
                        float d = math.abs(va - vb); if (d > 1e-4f) { pm++; if (d > maxd) maxd = d; }
                    }
                    mism += pm; if (pm > 0 && where.Length < 300) where.Append(" " + a.coord + "->" + "xyz"[ax] + ":" + pm);
                }
            }
            int ov = 0; for (int i = 0; i < _chunks.Length; i++) if (_chunks[i].overflow) ov++;
            return "shared faces: chunk pairs " + pairs + ", differing voxels " + mism + " (max diff " + maxd.ToString("0.000") + ")" + where + " | overflow chunks " + ov + " (MaxVertexCount " + PolyOut.MaxVertexCount + ")";
        }
        public double LastBatchUploadMs, LastBatchSwapMs, LastBatchBakeWorkerMaxMs, LastBatchBakeWorkerSumMs, LastBatchScheduleToSwapMs;
        public int LastBatchChunks, LastBatchEdits, LastBatchWaves;
        /// <summary>Generation (heights + voxels + first meshes + colliders) wall-clock from <see cref="BeginGenerate"/> to the last swap.</summary>
        public double LastGenerateWallMs { get; private set; }
        long _generateStart;
        bool _generating;
        public long PeakMeshBytes { get; private set; }

        public int SizeVox => Config.SizeVox;
        public float3 Scale => new float3(Config.voxelSize);
        public int ChunkCount => _chunks.Length;
        public bool Idle => _state == State.Idle && _pendingCount == 0 && !AnyDirty();
        public int PendingEdits => _pendingCount;

        public VoxelPatch(VoxelPatchConfig config, Transform root, Material material, bool withRenderers, HideFlags objectFlags = HideFlags.None,
            Func<string, GameObject> createObject = null)
        {
            Config = config;
            Root = root;
            _material = material;
            int sv = SizeVox, w = sv + 2;
            var cc = config.ChunkCount;
            int total = cc.x * cc.y * cc.z;

            _noInput = new NativeArray<Voxel>(0, Allocator.Persistent);
            _noAlphamaps = new NativeArray<float>(1, Allocator.Persistent);
            int buffers = Mathf.Max(1, config.meshBuffers);
            _poly = new PolyOut[buffers];
            _counters = new NativeCounter[buffers];
            _waveChunks = new Chunk[buffers];
            for (int i = 0; i < buffers; i++)
            {
                _poly[i] = PolyOut.New();
                _counters[i] = new NativeCounter(Allocator.Persistent, 3);
            }
            _handles = new NativeArray<JobHandle>(Mathf.Max(total, buffers), Allocator.Persistent);
            _bakeIds = new NativeArray<EntityId>(total, Allocator.Persistent);
            _bakeTicks = new NativeArray<long>(total, Allocator.Persistent);
            _batch = new Chunk[total];
            _bakeChunks = new Chunk[total];
            _pending = new VoxelEdit[1024];
            _batchRequests = new long[1024];
            CompletedLatencyMs = new double[8192];

            _columns = new Column[cc.x * cc.z];
            _chunks = new Chunk[total];
            int ci = 0;
            for (int cx = 0; cx < cc.x; cx++)
            for (int cz = 0; cz < cc.z; cz++)
            {
                var col = new Column
                {
                    coord = new int2(cx, cz),
                    heights = new NativeArray<float>(w * w, Allocator.Persistent),
                    normals = new NativeArray<float3>(w * w, Allocator.Persistent)
                };
                _columns[cx * cc.z + cz] = col;
                for (int cy = 0; cy < cc.y; cy++)
                {
                    var c = new Chunk
                    {
                        index = ci,
                        coord = new int3(cx, cy, cz),
                        voxelOrigin = new int3(cx, cy, cz) * config.chunkCells,
                        column = col,
                        voxels = new NativeArray<Voxel>(sv * sv * sv, Allocator.Persistent),
                        holes = new NativeArray<int>(sv * sv, Allocator.Persistent),
                        newHoles = new NativeArray<int>(1, Allocator.Persistent),
                        modified = new NativeArray<int>(1, Allocator.Persistent),
                        removed = new NativeArray<long>(1, Allocator.Persistent),
                        added = new NativeArray<long>(1, Allocator.Persistent),
                    };
                    c.originMeters = (float3)c.voxelOrigin * config.voxelSize;
                    string goName = $"VoxelChunk_{cx}_{cy}_{cz}";
                    var go = createObject != null ? createObject(goName) : new GameObject(goName);
                    go.hideFlags = objectFlags;
                    go.transform.SetParent(root, false);
                    go.transform.localPosition = c.originMeters;
                    c.go = go;
                    for (int m = 0; m < 2; m++)
                    {
                        c.meshes[m] = new Mesh { name = go.name + (m == 0 ? "_A" : "_B"), hideFlags = objectFlags };
                        c.meshes[m].MarkDynamic();
                    }
                    if (withRenderers)
                    {
                        c.filter = go.AddComponent<MeshFilter>();
                        c.filter.sharedMesh = c.Front;
                        var mr = go.AddComponent<MeshRenderer>();
                        mr.sharedMaterial = material;
                        c.renderer = mr;
                    }
                    c.collider = go.AddComponent<MeshCollider>();
                    c.collider.cookingOptions = config.cookingOptions;
                    c.collider.enabled = false;
                    _chunks[ci++] = c;
                }
            }
        }

        static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        bool AnyDirty()
        {
            for (int i = 0; i < _chunks.Length; i++) if (_chunks[i].dirty) return true;
            return false;
        }

        /// <summary>True when the ground comes from <see cref="SetHeightGrid"/> instead of the analytic stand-in.</summary>
        public bool HasHeightGrid => _heightGrid.IsCreated;

        /// <summary>
        /// Uses a sampled ground for every later <see cref="BeginGenerate"/>: patch-local surface heights (m), row-major
        /// iz * resX + ix, sample (ix, iz) at (ix * spacing, iz * spacing). Bilinear in between, clamped past the last sample.
        /// Must be called while the patch is idle. Pass null to go back to the analytic stand-in.
        /// </summary>
        public void SetHeightGrid(float[] heights, int resX, int resZ, float spacing)
        {
            if (_state != State.Idle) throw new InvalidOperationException("VoxelPatch.SetHeightGrid while busy");
            if (_heightGrid.IsCreated) _heightGrid.Dispose();
            if (heights == null) return;
            if (resX < 2 || resZ < 2 || heights.Length < resX * resZ || spacing <= 0f) throw new ArgumentException("bad height grid");
            _heightGrid = new NativeArray<float>(resX * resZ, Allocator.Persistent);
            NativeArray<float>.Copy(heights, _heightGrid, resX * resZ);
            _heightGridRes = new int2(resX, resZ);
            _heightGridSpacing = spacing;
        }

        /// <summary>Undug ground height (patch-local m) at (x, z): the sampled grid if set, else the analytic stand-in.</summary>
        public float GroundHeightAt(float x, float z) =>
            _heightGrid.IsCreated ? GridColumnHeightJob.Sample(_heightGrid, _heightGridRes, _heightGridSpacing, new float2(x, z)) : Config.HeightAt(x, z);

        /// <summary>Schedules heights and voxel generation for the whole patch (clears all edits). Meshes and colliders follow
        /// through the normal pipeline on later ticks. Must be called while the patch is idle.</summary>
        public void BeginGenerate()
        {
            if (_state != State.Idle) throw new InvalidOperationException("VoxelPatch.BeginGenerate while busy");
            _pendingCount = 0; _pendingHead = 0;
            ResetEditTracking();
            int sv = SizeVox, w = sv + 2;
            _generateStart = Stopwatch.GetTimestamp();
            _generating = true;
            for (int i = 0; i < _columns.Length; i++)
            {
                var col = _columns[i];
                if (_heightGrid.IsCreated)
                    _handles[i] = new GridColumnHeightJob
                    {
                        SizeVox = sv,
                        ColumnVoxelOrigin = col.coord * Config.chunkCells,
                        VoxelSize = Config.voxelSize,
                        Grid = _heightGrid,
                        GridRes = _heightGridRes,
                        Spacing = _heightGridSpacing,
                        Heights = col.heights,
                        Normals = col.normals
                    }.Schedule(w * w, 64);
                else
                    _handles[i] = new ColumnHeightJob
                    {
                        SizeVox = sv,
                        ColumnVoxelOrigin = col.coord * Config.chunkCells,
                        VoxelSize = Config.voxelSize,
                        Params = Config.Params,
                        Heights = col.heights,
                        Normals = col.normals
                    }.Schedule(w * w, 64);
            }
            var cc = Config.ChunkCount;
            for (int i = 0; i < _chunks.Length; i++)
            {
                var c = _chunks[i];
                var colIndex = c.coord.x * cc.z + c.coord.z;
                var dep = _handles[colIndex];
                var clear = new ClearIntJob { Values = c.holes }.Schedule(dep);
                c.modHandle = new SimpleVoxelGenerationJob
                {
                    ChunkPosition = c.voxelOrigin,
                    SizeVox = sv,
                    SizeVox2 = sv * sv,
                    HeightmapScale = Scale,
                    Heights = c.column.heights,
                    Voxels = c.voxels,
                    RefreshOnly = 0
                }.Schedule(c.voxels.Length, sv, clear);                if (Config.geology)
                    c.modHandle = new GeologyClassifyJob
                    {
                        ChunkPosition = c.voxelOrigin,
                        SizeVox = sv,
                        SizeVox2 = sv * sv,
                        HeightmapScale = Scale,
                        Geo = GeologyParams,
                        Heights = c.column.heights,
                        Voxels = c.voxels
                    }.Schedule(sv * sv, 8, c.modHandle);
            }
            for (int i = 0; i < _chunks.Length; i++) _handles[i] = _chunks[i].modHandle;
            _stageHandle = JobHandle.CombineDependencies(_handles.GetSubArray(0, _chunks.Length));
            JobHandle.ScheduleBatchedJobs();
            _state = State.Generating;
        }

        // ---- Edit guard: closed volume + protected zone around the player ----
        /// <summary>Smallest radius a clipped stroke may shrink to; below it the stroke is rejected.</summary>
        public const float MinClipRadius = 0.2f;
        bool _zoneActive;
        float3 _zoneA, _zoneB;
        float _zoneRadius;
        /// <summary>Strokes the guard shrank (still applied) / refused since creation.</summary>
        public int ClippedEdits { get; private set; }
        public int RejectedEdits { get; private set; }
        public EditResult LastEditResult { get; private set; }
        public bool ProtectZoneActive => _zoneActive;

        /// <summary>
        /// Keeps strokes out of a capsule-shaped zone (the player's capsule plus a buffer ring). Endpoints are the capsule's two
        /// sphere centres in world space; <paramref name="radius"/> already includes the buffer. Nothing is allocated.
        /// </summary>
        public void SetProtectZone(Vector3 worldSegA, Vector3 worldSegB, float radius)
        {
            _zoneA = (float3)Root.InverseTransformPoint(worldSegA);
            _zoneB = (float3)Root.InverseTransformPoint(worldSegB);
            _zoneRadius = radius;
            _zoneActive = radius > 0f;
        }

        public void ClearProtectZone() { _zoneActive = false; }

        static float DistanceToSegment(float3 p, float3 a, float3 b)
        {
            float3 ab = b - a;
            float l2 = math.dot(ab, ab);
            float t = l2 > 1e-8f ? math.saturate(math.dot(p - a, ab) / l2) : 0f;
            return math.length(p - (a + ab * t));
        }

        /// <summary>
        /// The guard. Shrinks the stroke so its whole reach stays outside the protected zone and inside the limits: dig strokes
        /// above the solid floor and inside the side wall, add strokes inside the side wall and below the volume top. The shrunk stroke is a subset of the requested one, so nothing is applied that was not
        /// asked for. Returns Rejected if no useful stroke is left. Pure: does not queue anything.
        /// </summary>
        public EditResult Guard(ref VoxelEdit e)
        {
            // Reach multiplier: a rounded cube reaches its corners, a cone its height.
            float k = ReachFactor(e);
            float cap = float.MaxValue;
            if (_zoneActive) cap = math.min(cap, (DistanceToSegment(e.center, _zoneA, _zoneB) - _zoneRadius) / k);
            if (e.action == ActionType.Dig)
            {
                var size = (float3)Config.sizeMeters;
                if (Config.solidFloorMeters > 0f) cap = math.min(cap, (e.center.y - Config.solidFloorMeters) / k);
                float w = Config.edgeWallMeters;
                if (w > 0f)
                {
                    float m = math.min(math.min(e.center.x - w, size.x - w - e.center.x), math.min(e.center.z - w, size.z - w - e.center.z));
                    cap = math.min(cap, m / k);
                }
            }
            else if (e.action == ActionType.Add)
            {
                // Add bounds (Anthony, 9 Dec 2026: "I can add outside the ring and it offsets the terrains"). Raised ground used to be
                // checked only against the player zone, so a mound could grow into the collider-only ring (whose altered columns then
                // replaced the moon there) and past the volume's side or top, where it was sliced open. Now the whole reach, plus one
                // voxel of density falloff, stays inside the edge wall (at least two voxels from the side) and two voxels below the top.
                var size = (float3)Config.sizeMeters;
                float vs = Config.voxelSize;
                float w = math.max(Config.edgeWallMeters, 2f * vs) + vs;
                float m = math.min(math.min(e.center.x - w, size.x - w - e.center.x), math.min(e.center.z - w, size.z - w - e.center.z));
                cap = math.min(cap, m / k);
                cap = math.min(cap, (size.y - 2f * vs - e.center.y) / k);
            }
            if (cap >= e.radius) return EditResult.Applied;
            if (cap < MinClipRadius) return EditResult.Rejected;
            e.radius = cap;
            return EditResult.Clipped;
        }

        /// <summary>Queues one edit (after the guard). Cheap and allocation-free; the work happens on later ticks. False = refused.</summary>
        public bool Enqueue(in VoxelEdit edit)
        {
            var e = edit;
            var g = Guard(ref e);
            LastEditResult = g;
            if (g == EditResult.Rejected) { RejectedEdits++; return false; }
            if (g == EditResult.Clipped) ClippedEdits++;
            // Size and strength independent (Anthony, 10 Dec 2026): Digger changes each voxel by intensity x (r - distance from the brush
            // centre), so at a fixed intensity a bigger brush removes more. Above the 1 m calibration radius, scale dig intensity by 1/r
            // (applied radius after the guard); brushes of 1 m or less are unchanged. Sphere brush only (the free-dig brush), so the cone, cube
            // and add heads keep their tested shapes. Add is unchanged.
            if (e.action == ActionType.Dig && e.brush == BrushType.Sphere && e.radius > VoxelPatchDigAim.StrengthRadiusRef) e.intensity *= VoxelPatchDigAim.StrengthRadiusRef / e.radius;
            if (_pendingCount >= _pending.Length) return false;
            if (e.requestTimestamp == 0) e.requestTimestamp = Stopwatch.GetTimestamp();
            _pending[(_pendingHead + _pendingCount) % _pending.Length] = e;
            _pendingCount++;
            return true;
        }

        public bool Dig(Vector3 center, float radius, float intensity = 1f, BrushType brush = BrushType.Sphere, float rating = 0f, float hardMin = 0f, float hardMax = 0f) =>
            Enqueue(new VoxelEdit { center = center, radius = radius, intensity = intensity, action = ActionType.Dig, brush = brush, rating = rating, hardMin = hardMin, hardMax = hardMax });

        public bool Add(Vector3 center, float radius, float intensity = 1f, BrushType brush = BrushType.Sphere) =>
            Enqueue(new VoxelEdit { center = center, radius = radius, intensity = intensity, action = ActionType.Add, brush = brush });

        /// <summary>
        /// Fraction of the radius the free-add sphere sinks into the surface it was aimed at. Measured with the player's controller
        /// (see VoxelPatchRegression): a sphere centred ABOVE the ground (the first playtest) leaves a 74 degree undercut wall the
        /// player cannot climb; 0.2 gives a rounded 0.55 m bump at r = 1 m with a 38 degree slope that he walks over.
        /// </summary>
        public const float AddSinkFraction = 0.2f;

        /// <summary>Free-add stroke aimed at a surface point: a rounded bump that blends into the ground and stays walkable.</summary>
        public bool AddAtSurface(Vector3 hitLocal, Vector3 normalLocal, float radius, float intensity = 1f) =>
            Add(hitLocal - normalLocal.normalized * (radius * AddSinkFraction), radius, intensity);

        /// <summary>Adds a cone of material (Digger's Stalagmite brush). heightRatio = height / radius; 1.25 gives about 39 degrees.</summary>
        public bool AddMound(Vector3 baseCenter, float radius, float heightRatio = 1.25f, float intensity = 1f) =>
            Enqueue(new VoxelEdit { center = baseCenter, radius = radius, intensity = intensity, action = ActionType.Add, brush = BrushType.Stalagmite, heightRatio = heightRatio });

        /// <summary>Advances the pipeline. Call once per frame. Never blocks on a running job.</summary>
        public void Tick()
        {
            long t0 = Stopwatch.GetTimestamp();
            bool work = false;
            using (s_tick.Auto())
            {
                if (_state == State.Generating && _stageHandle.IsCompleted)
                {
                    _stageHandle.Complete();
                    for (int i = 0; i < _chunks.Length; i++) _chunks[i].dirty = true;
                    _state = State.Idle;
                    work = true;
                }
                if (_state == State.Baking && _stageHandle.IsCompleted)
                {
                    FinishBake();
                    work = true;
                }
                if (_state == State.Meshing && _stageHandle.IsCompleted)
                {
                    FinishWave();
                    work = true;
                }
                if (_state == State.Idle && (_pendingCount > 0 || AnyDirty()))
                {
                    StartBatch();
                    work = true;
                }
            }
            LastTickMs = Ms(Stopwatch.GetTimestamp() - t0);
            LastTickDidWork = work;
        }

        bool Touches(Chunk c, in VoxelEdit e)
        {
            float vs = Config.voxelSize;
            float reach = e.radius * ReachFactor(e) + 2f * vs;
            float3 lo = c.originMeters;
            float3 hi = lo + (SizeVox - 1) * vs;
            return !(e.center.x + reach < lo.x || e.center.x - reach > hi.x ||
                     e.center.y + reach < lo.y || e.center.y - reach > hi.y ||
                     e.center.z + reach < lo.z || e.center.z - reach > hi.z);
        }

        /// <summary>How far a stroke can reach from its centre, in radii: rounded-cube corners sqrt(3), a cone its height.</summary>
        static float ReachFactor(in VoxelEdit e)
        {
            float k = e.brush == BrushType.RoundedCube ? 1.7321f : 1f;
            if (e.brush == BrushType.Stalagmite && e.heightRatio > k) k = e.heightRatio;
            return k;
        }

        void StartBatch()
        {
            using (s_schedule.Auto())
            {
                _batchStart = Stopwatch.GetTimestamp();
                LastBatchUploadMs = 0;
                _batchCount = 0;
                _batchEditCount = 0;
                for (int i = 0; i < _chunks.Length; i++) { _chunks[i].inBatch = false; _chunks[i].modHandle = default; }

                // Take edits in order while the union of touched chunks stays within the batch limit.
                int limit = Mathf.Max(1, Config.maxChunksPerBatch);
                while (_pendingCount > 0)
                {
                    ref var e = ref _pending[_pendingHead];
                    if (_zoneActive)
                    {
                        // The player may have walked since the stroke was queued: clip against where he is now.
                        var g = Guard(ref e);
                        if (g == EditResult.Rejected)
                        {
                            RejectedEdits++;
                            _pendingHead = (_pendingHead + 1) % _pending.Length;
                            _pendingCount--;
                            continue;
                        }
                        if (g == EditResult.Clipped) ClippedEdits++;
                    }
                    int extra = 0;
                    for (int i = 0; i < _chunks.Length; i++)
                        if (!_chunks[i].inBatch && !_chunks[i].dirty && Touches(_chunks[i], e)) extra++;
                    if (_batchEditCount > 0 && _batchCount + extra > limit) break;
                    for (int i = 0; i < _chunks.Length; i++)
                    {
                        var c = _chunks[i];
                        if (!Touches(c, e)) continue;
                        ScheduleEdit(c, e);
                        if (!c.inBatch) { c.inBatch = true; _batch[_batchCount++] = c; }
                    }
                    if (_batchEditCount < _batchRequests.Length) _batchRequests[_batchEditCount] = e.requestTimestamp;
                    _batchEditCount++;
                    _pendingHead = (_pendingHead + 1) % _pending.Length;
                    _pendingCount--;
                }
                // Chunks dirtied by generation join the batch (no edit jobs needed).
                for (int i = 0; i < _chunks.Length; i++)
                {
                    var c = _chunks[i];
                    if (c.dirty && !c.inBatch) { c.inBatch = true; _batch[_batchCount++] = c; }
                    c.dirty = false;
                }
                if (_batchCount == 0) { _state = State.Idle; return; } // every queued stroke was refused by the guard
                _waveStart = 0;
                LastBatchWaves = 0;
                _state = State.Meshing;
                ScheduleWave();
                JobHandle.ScheduleBatchedJobs();
            }
        }

        void ScheduleEdit(Chunk c, in VoxelEdit e)
        {
            c.edited = true;
            c.maskPending = true;
            int sv = SizeVox;
            var job = new VoxelModificationJob
            {
                SizeVox = sv,
                SizeVox2 = sv * sv,
                HeightmapScale = Scale,
                ChunkAltitude = c.originMeters.y,
                Voxels = c.voxels,
                Heights = c.column.heights,
                Holes = c.holes,
                NewHolesConcurrentCounter = c.newHoles,
                Brush = e.brush,
                Action = e.action,
                Intensity = e.intensity,
                IsTargetIntensity = false,
                Center = e.center - c.originMeters,
                Size = new float3(e.radius, e.radius * (e.heightRatio > 0f ? e.heightRatio : 1f), e.radius),
                UpsideDown = e.upsideDown,
                TextureIndex = 1,
                InputOriginVox = int3.zero,
                InputSizeVox = int3.zero,
                InputVoxels = _noInput,
                PaintWhileDigging = false,
                BypassDestructability = false,
                IsIndestructible = false,
                RemovedMatterCounter = c.removed,
                AddedMatterCounter = c.added,
                ModifiedVoxelCounter = c.modified
            };
            job.PostConstruct();
            // Phase 3: add strokes (new ground becomes spoil) and rated dig strokes (per-voxel hardness cap) run through HardnessDigJob; unrated digs run Digger's plain job.
            if (e.action == ActionType.Add || (e.action == ActionType.Dig && (e.rating > 0f || e.hardMin > 0f || e.hardMax > 0f)))
            {
                // Only the x-slab the stroke can reach is walked (Digger's own job visits every voxel of the chunk; beyond the reach nothing changes, and the hole
                // counters it bumps there are never read). Layout: index = x * SizeVox2 + y * SizeVox + z.
                float vs = Config.voxelSize, cx = e.center.x - c.originMeters.x, reach = e.radius * ReachFactor(e) + 2f * vs;
                int x0 = math.max(0, (int)math.floor((cx - reach) / vs)), x1 = math.min(sv - 1, (int)math.ceil((cx + reach) / vs));
                c.modHandle = new HardnessDigJob { Inner = job, Rating = e.rating, HardMin = e.hardMin, HardMax = e.hardMax, VoxelSize = vs, Intensity = e.intensity, Lo = x0 * sv * sv, Hi = (x1 + 1) * sv * sv }.Schedule(c.voxels.Length, sv, c.modHandle);
            }
            else
                c.modHandle = job.Schedule(c.voxels.Length, sv, c.modHandle);
        }

        /// <summary>Bench only (patch idle): runs this edit's voxel jobs on every touched chunk <paramref name="reps"/> times, each to completion; mean milliseconds per run.</summary>
        public double TimeEditJobs(in VoxelEdit edit, int reps)
        {
            var e = edit; var sw = new Stopwatch(); double total = 0;
            for (int r = 0; r < reps; r++)
            {
                sw.Restart();
                for (int i = 0; i < _chunks.Length; i++) if (Touches(_chunks[i], e)) ScheduleEdit(_chunks[i], e);
                JobHandle.ScheduleBatchedJobs();
                for (int i = 0; i < _chunks.Length; i++) if (Touches(_chunks[i], e)) _chunks[i].modHandle.Complete();
                sw.Stop(); total += sw.Elapsed.TotalMilliseconds;
            }
            return total / reps;
        }

        void ScheduleWave()
        {
            int sv = SizeVox;
            _waveCount = Mathf.Min(_poly.Length, _batchCount - _waveStart);
            var edge = NativeCollectionsPool.Instance.GetMCEdgeTable();
            var tri = NativeCollectionsPool.Instance.GetMCTriTable();
            var corners = NativeCollectionsPool.Instance.GetMCCorners();
            for (int i = 0; i < _waveCount; i++)
            {
                var c = _batch[_waveStart + i];
                _waveChunks[i] = c;
                _counters[i].Count = 0;
                var job = new MarchingCubesJob(edge, tri, corners, _counters[i].ToConcurrent(), c.voxels, c.column.normals, _noAlphamaps,
                    _poly[i], (Vector3)Scale, new Vector2(0.25f, 0.25f), (Vector3)c.originMeters, 1,
                    int2.zero, new int2(2, 2), new int3(2, 2, 0), TerrainMaterialType.URP);
                job.SizeVox = sv;
                job.SizeVox2 = sv * sv;
                job.Isovalue = 0f;
                job.AlteredOnly = 0;
                job.FullOutput = 1;
                job.IsBuiltInHDRP = 0;
                job.IsLowPolyStyle = 0;
                _handles[i] = job.Schedule(c.voxels.Length, 64, c.modHandle);
            }
            _stageHandle = JobHandle.CombineDependencies(_handles.GetSubArray(0, _waveCount));
            LastBatchWaves++;
        }

        void FinishWave()
        {
            _stageHandle.Complete();
            long t0 = Stopwatch.GetTimestamp();
            using (s_upload.Auto())
            {
                float size = (SizeVox - 1) * Config.voxelSize;
                var bounds = new Bounds(new Vector3(size, size, size) * 0.5f, new Vector3(size, size, size));
                for (int i = 0; i < _waveCount; i++)
                {
                    var c = _waveChunks[i];
                    int vc = _counters[i].Count;
                    var po = _poly[i];
                    po.vertexCount = vc;
                    po.triangleCount = vc;
                    c.overflow = vc >= PolyOut.MaxVertexCount;
                    if (c.overflow) OverflowChunks++;
                    var back = c.Back;
                    if (Config.geology) FillMissingStrataClasses(c, po, vc);
                    if (!po.TransferVertexData(back, bounds)) { back.Clear(); vc = 0; }
                    c.backVertices = vc;
                }
            }
            LastBatchUploadMs += Ms(Stopwatch.GetTimestamp() - t0);
            _waveStart += _waveCount;
            if (_waveStart < _batchCount)
            {
                ScheduleWave();
                JobHandle.ScheduleBatchedJobs();
                return;
            }
            // All waves uploaded: cook every non-empty back mesh on worker threads.
            _bakeCount = 0;
            for (int i = 0; i < _batchCount; i++)
            {
                var c = _batch[i];
                if (c.backVertices < 3) continue;
                _bakeIds[_bakeCount] = c.Back.GetEntityId();
                _bakeTicks[_bakeCount] = 0;
                _bakeChunks[_bakeCount++] = c;
            }
            _bakeScheduled = Stopwatch.GetTimestamp();
            _stageHandle = new BakeJob { Meshes = _bakeIds, Options = Config.cookingOptions, Ticks = _bakeTicks }.Schedule(_bakeCount, 1);
            JobHandle.ScheduleBatchedJobs();
            _state = State.Baking;
        }

        // Strata debug view rim fix (Anthony, 10 Dec 2026: magenta line along the pit rim and a magenta patch near it). Digger's mesher
        // gives vertices whose voxel is Unaltered / OnSurface the terrain alphamap weights instead of the voxel's texture bits; this patch
        // has no alphamaps, so those rim / blend-ring vertices carry no class. Fill them from the pure geology function (depth below the
        // undug ground); a vertex slightly above that ground (tuck / skirt) takes the class just under it.
        void FillMissingStrataClasses(Chunk c, PolyOut po, int vc)
        {
            var gp = GeologyParams;
            var verts = po.outVertexData;
            int n = Mathf.Min(vc, verts.Length);
            for (int i = 0; i < n; i++)
            {
                var vd = verts[i];
                float sum = vd.SplatControl1.x + vd.SplatControl1.y + vd.SplatControl1.z + vd.SplatControl1.w + vd.SplatControl2.x;
                if (sum >= 0.5f) continue;
                float3 lp = c.originMeters + vd.Vertex;
                double px = gp.origin.x + lp.x, py = gp.origin.y + lp.y, pz = gp.origin.z + lp.z;
                double surf = gp.origin.y + GroundHeightAt(lp.x, lp.z);
                int cls = VoxelPatchGeology.ClassAt(gp, px, py, pz, surf);
                if (cls == VoxelPatchGeology.Spoil) cls = VoxelPatchGeology.ClassAt(gp, px, py - 0.15, pz, surf);
                if (cls == VoxelPatchGeology.Spoil) cls = VoxelPatchGeology.Regolith;
                var lo = float4.zero; var hi = float4.zero;
                if (cls < 4) lo[cls] = 1f; else hi[cls - 4] = 1f;
                vd.SplatControl1 = lo;
                vd.SplatControl2 = hi;
                verts[i] = vd;
            }
        }
        void FinishBake()
        {
            _stageHandle.Complete();
            long t0 = Stopwatch.GetTimestamp();
            using (s_swap.Auto())
            {
                long meshBytes = 0;
                for (int i = 0; i < _batchCount; i++)
                {
                    var c = _batch[i];
                    c.front = 1 - c.front;
                    c.frontVertices = c.backVertices;
                    if (c.filter != null) c.filter.sharedMesh = c.Front;
                    if (c.frontVertices >= 3)
                    {
                        c.collider.cookingOptions = Config.cookingOptions; // must equal the bake options so the cooked data is reused
                        c.collider.sharedMesh = c.Front;
                        c.collider.enabled = !_collidersSuspended;   // standby: cooked and assigned, switched on later
                    }
                    else
                    {
                        c.collider.enabled = false;
                        c.collider.sharedMesh = null;
                    }
                    c.inBatch = false;
                    if (_renderOnlyEdited && c.renderer != null && !c.renderer.enabled && ShouldRender(c)) c.renderer.enabled = true;
                    if (ReleaseBackMeshes && c.backVertices > 0) { c.Back.Clear(); c.backVertices = 0; }
                }
                if (_alteredColumns.IsCreated) ScanAlteredColumns();
                for (int i = 0; i < _chunks.Length; i++) meshBytes += (long)(_chunks[i].frontVertices + _chunks[i].backVertices) * VertexStructSize;
                if (meshBytes > PeakMeshBytes) PeakMeshBytes = meshBytes;
            }
            long now = Stopwatch.GetTimestamp();
            LastBatchSwapMs = Ms(now - t0);
            double sum = 0, max = 0;
            for (int i = 0; i < _bakeCount; i++) { double m = Ms(_bakeTicks[i]); sum += m; if (m > max) max = m; }
            LastBatchBakeWorkerSumMs = sum; LastBatchBakeWorkerMaxMs = max;
            LastBatchScheduleToSwapMs = Ms(now - _batchStart);
            LastBatchChunks = _batchCount;
            LastBatchEdits = _batchEditCount;
            int n = Mathf.Min(_batchEditCount, _batchRequests.Length);
            for (int i = 0; i < n; i++)
                if (CompletedCount < CompletedLatencyMs.Length) CompletedLatencyMs[CompletedCount++] = Ms(now - _batchRequests[i]);
            if (_generating && _batchEditCount == 0)
            {
                _generating = false;
                LastGenerateWallMs = Ms(now - _generateStart);
            }
            BatchesCompleted++;
            _batchCount = 0;
            _state = State.Idle;
        }

        struct BakeJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<EntityId> Meshes;
            public MeshColliderCookingOptions Options;
            [NativeDisableParallelForRestriction] public NativeArray<long> Ticks;
            public void Execute(int i)
            {
                long t0 = Stopwatch.GetTimestamp();
                Physics.BakeMesh(Meshes[i], false, Options);
                Ticks[i] = Stopwatch.GetTimestamp() - t0;
            }
        }

        [Unity.Burst.BurstCompile]
        struct ClearIntJob : IJob
        {
            public NativeArray<int> Values;
            public void Execute() { for (int i = 0; i < Values.Length; i++) Values[i] = 0; }
        }

        // ---- Dig-anywhere support (all off by default: the Phase 0 bench and regression run exactly as before) ----

        bool _renderOnlyEdited;
        NativeArray<byte> _alteredColumns;
        // Surface tracking (rim fix, 9 Dec 2026): per column, the top surface crossing found in each vertical chunk layer, whether that
        // layer has been scanned since generation, and the resulting "surface moved" flag / delta (top surface minus generated ground).
        NativeArray<float> _layerTop;
        NativeArray<byte> _layerScanned;
        NativeArray<byte> _surfaceColumns;
        NativeArray<float> _surfaceDelta;

        /// <summary>
        /// When true a chunk's renderer is switched on only once a stroke has touched it (and off again on the next generation).
        /// Used by the moon dig field: the full surface is still meshed (it is the walking collider), but untouched chunks never draw.
        /// </summary>
        public bool RenderOnlyEditedChunks
        {
            get => _renderOnlyEdited;
            set { _renderOnlyEdited = value; RefreshRenderers(); }
        }

        bool _renderersHidden;
        /// <summary>Switches every chunk renderer off (colliders stay). Used when a dig site is far from the player and the moon's own
        /// surface is shown there instead. Off by default.</summary>
        public bool RenderersHidden
        {
            get => _renderersHidden;
            set { if (_renderersHidden == value) return; _renderersHidden = value; RefreshRenderers(); }
        }

        bool ShouldRender(Chunk c) => !_renderersHidden && (!_renderOnlyEdited || c.edited);

        void RefreshRenderers()
        {
            for (int i = 0; i < _chunks.Length; i++)
            {
                var r = _chunks[i].renderer;
                if (r != null) { bool on = ShouldRender(_chunks[i]); if (r.enabled != on) r.enabled = on; }
            }
        }

        /// <summary>Chunk renderers currently switched on (0 when the patch has no renderers).</summary>
        public int EnabledRendererCount { get { int n = 0; for (int i = 0; i < _chunks.Length; i++) if (_chunks[i].renderer != null && _chunks[i].renderer.enabled) n++; return n; } }

        /// <summary>When true the previous mesh of every swapped chunk is cleared right after the swap (about half the mesh memory;
        /// the next remesh of that chunk allocates it again). Off by default.</summary>
        public bool ReleaseBackMeshes { get; set; }

        bool _collidersSuspended;
        /// <summary>Standby (dig-anywhere aim warm-up, 9 Dec 2026): while true, swaps still assign each chunk's cooked mesh to its collider but
        /// keep every collider disabled, so a prepared patch has no collision at all. Setting it back to false switches on, in this call, the
        /// collider of every chunk that has a mesh (the cooked data from the bake is reused). Off by default.</summary>
        public bool CollidersSuspended
        {
            get => _collidersSuspended;
            set
            {
                if (_collidersSuspended == value) return;
                _collidersSuspended = value;
                if (value) { for (int i = 0; i < _chunks.Length; i++) if (_chunks[i].collider.enabled) _chunks[i].collider.enabled = false; }
                else RefreshColliders(true);   // re-assign while enabled: a mesh assigned to a disabled MeshCollider was left stale in Play (fall-through, 9 Dec 2026)
            }
        }

        /// <summary>
        /// Puts every chunk collider in the state its rendered mesh says: on with the current front mesh if that has a surface (and
        /// colliders are not suspended), else off. <paramref name="force"/> re-assigns the mesh while the collider is enabled (null, enable,
        /// front), so a stale shape from an earlier build can never survive. Uses the cooked data from the bake. Returns the colliders on.
        /// </summary>
        public int RefreshColliders(bool force)
        {
            int n = 0;
            for (int i = 0; i < _chunks.Length; i++)
            {
                var c = _chunks[i];
                var f = c.Front;
                bool want = !_collidersSuspended && c.frontVertices >= 3 && f != null && f.vertexCount >= 3;
                if (!want)
                {
                    if (c.collider.enabled) c.collider.enabled = false;
                    if (c.frontVertices < 3 && c.collider.sharedMesh != null) c.collider.sharedMesh = null;
                    continue;
                }
                if (force || !c.collider.enabled || c.collider.sharedMesh != f)
                {
                    c.collider.sharedMesh = null;
                    c.collider.cookingOptions = Config.cookingOptions;
                    c.collider.enabled = true;
                    c.collider.sharedMesh = f;
                }
                n++;
            }
            return n;
        }

        /// <summary>Enabled chunk colliders whose mesh has no surface (should always be 0).</summary>
        public int EmptyColliderMeshes { get { int n = 0; for (int i = 0; i < _chunks.Length; i++) { var col = _chunks[i].collider; if (col.enabled && (col.sharedMesh == null || col.sharedMesh.vertexCount < 3)) n++; } return n; } }

        /// <summary>Chunks with a surface whose collider holds a different mesh than the one rendered (should always be 0).</summary>
        public int StaleColliderMeshes { get { int n = 0; for (int i = 0; i < _chunks.Length; i++) { var c = _chunks[i]; if (c.frontVertices >= 3 && c.collider.sharedMesh != c.Front) n++; } return n; } }

        /// <summary>Chunk colliders currently enabled with a mesh (diagnostics and commit verification).</summary>
        public int EnabledColliderCount { get { int n = 0; for (int i = 0; i < _chunks.Length; i++) if (_chunks[i].collider.enabled && _chunks[i].collider.sharedMesh != null) n++; return n; } }
        /// <summary>Chunks touched by a stroke since the last generation.</summary>
        public int EditedChunkCount { get { int n = 0; for (int i = 0; i < _chunks.Length; i++) if (_chunks[i].edited) n++; return n; } }

        /// <summary>
        /// Starts tracking which voxel columns hold altered voxels (Digger alteration 2 and up: dug, filled, or holes).
        /// Columns are (cells.x + 1) x (cells.z + 1), row-major iz * (cells.x + 1) + ix, 1 = altered. Rescanned for the chunks a batch
        /// edited, at the moment that batch swaps in (all its jobs are complete then), so the column flags and the visible meshes change
        /// on the same frame. Flags only ever turn on until the next generation.
        /// </summary>
        public void EnableAlteredColumnTracking()
        {
            if (_alteredColumns.IsCreated) return;
            var cells = Config.CellCount;
            int ncol = (cells.x + 1) * (cells.z + 1);
            _alteredColumns = new NativeArray<byte>(ncol, Allocator.Persistent);
            _layerTop = new NativeArray<float>(ncol * Config.ChunkCount.y, Allocator.Persistent);
            _layerScanned = new NativeArray<byte>(ncol * Config.ChunkCount.y, Allocator.Persistent);
            _surfaceColumns = new NativeArray<byte>(ncol, Allocator.Persistent);
            _surfaceDelta = new NativeArray<float>(ncol, Allocator.Persistent);
            for (int i = 0; i < _chunks.Length; i++) if (_chunks[i].edited) _chunks[i].maskPending = true;
            if (_state == State.Idle) ScanAlteredColumns();
        }

        public bool TracksAlteredColumns => _alteredColumns.IsCreated;
        /// <summary>Column flags (see <see cref="EnableAlteredColumnTracking"/>); read on the main thread between ticks only.</summary>
        public NativeArray<byte>.ReadOnly AlteredColumns => _alteredColumns.AsReadOnly();
        /// <summary>Bumped whenever <see cref="AlteredColumns"/> changes.</summary>
        public int AlteredColumnsVersion { get; private set; }
        public int AlteredColumnCount { get; private set; }

        /// <summary>Columns whose top surface moved more than this (m) from the generated ground count as "surface changed".</summary>
        public float SurfaceChangeThreshold { get; set; } = 0.02f;
        /// <summary>
        /// Same layout as <see cref="AlteredColumns"/>: 1 where the column's top surface (highest air-over-solid crossing) is more than
        /// <see cref="SurfaceChangeThreshold"/> above or below the generated ground, i.e. where the ground really changed. Altered columns
        /// whose surface did not move (air inside a brush, a sphere's untouched rim) stay 0. Updated with <see cref="AlteredColumnsVersion"/>.
        /// </summary>
        public NativeArray<byte>.ReadOnly SurfaceChangedColumns => _surfaceColumns.AsReadOnly();
        public int SurfaceChangedCount { get; private set; }
        /// <summary>Top surface minus generated ground (m) at column (ix, iz); 0 for columns never scanned (untouched ground).</summary>
        public float SurfaceDeltaAt(int ix, int iz)
        {
            if (!_surfaceDelta.IsCreated) return 0f;
            var cells = Config.CellCount;
            if (ix < 0 || iz < 0 || ix > cells.x || iz > cells.z) return 0f;
            return _surfaceDelta[iz * (cells.x + 1) + ix];
        }

        /// <summary>True if any chunk holding mask cell (cx, cz) (0.25 m cells, row-major like the columns) was touched by a stroke,
        /// i.e. its mesh can render in a dig-anywhere site.</summary>
        public bool CellChunkEdited(int cx, int cz)
        {
            var cc = Config.ChunkCount;
            int n = Config.chunkCells;
            int x = math.clamp(cx / n, 0, cc.x - 1), z = math.clamp(cz / n, 0, cc.z - 1);
            for (int y = 0; y < cc.y; y++) if (_chunks[(x * cc.z + z) * cc.y + y].edited) return true;
            return false;
        }

        void ResetEditTracking()
        {
            for (int i = 0; i < _chunks.Length; i++)
            {
                var c = _chunks[i];
                c.edited = false; c.maskPending = false;
            }
            RefreshRenderers();
            if (_alteredColumns.IsCreated)
            {
                for (int i = 0; i < _alteredColumns.Length; i++) _alteredColumns[i] = 0;
                for (int i = 0; i < _layerScanned.Length; i++) _layerScanned[i] = 0;
                for (int i = 0; i < _surfaceColumns.Length; i++) { _surfaceColumns[i] = 0; _surfaceDelta[i] = 0f; }
                AlteredColumnCount = 0;
                SurfaceChangedCount = 0;
                AlteredColumnsVersion++;
            }
        }

        void ScanAlteredColumns()
        {
            var cells = Config.CellCount;
            int cx = cells.x + 1, cz = cells.z + 1;
            int added = 0, surfaceChanged = 0;
            int3 lo = new int3(int.MaxValue), hi = new int3(int.MinValue);
            using (var count = new NativeArray<int>(1, Allocator.TempJob))
            {
                for (int i = 0; i < _chunks.Length; i++)
                {
                    var c = _chunks[i];
                    if (!c.maskPending) continue;
                    c.maskPending = false;
                    c.modHandle.Complete();
                    new AlteredColumnsJob
                    {
                        Voxels = c.voxels, SizeVox = SizeVox, Cells = Config.chunkCells, Origin = c.voxelOrigin,
                        ColumnsX = cx, ColumnsZ = cz, Columns = _alteredColumns, Added = count,
                        Layer = c.coord.y, VoxelSize = Config.voxelSize, LayerTop = _layerTop, LayerScanned = _layerScanned
                    }.Run();
                    lo = math.min(lo, c.voxelOrigin);
                    hi = math.max(hi, c.voxelOrigin + Config.chunkCells);
                }
                added = count[0];
            }
            if (lo.x != int.MaxValue) surfaceChanged = UpdateSurfaceColumns(math.max(lo.x, 0), math.min(hi.x, cx - 1), math.max(lo.z, 0), math.min(hi.z, cz - 1));
            if (added > 0) AlteredColumnCount += added;
            if (added > 0 || surfaceChanged != 0) AlteredColumnsVersion++;
        }

        /// <summary>Top surface per column from the scanned layers (unscanned layers still hold the generated ground), then the flags.
        /// Returns the number of flags that changed.</summary>
        int UpdateSurfaceColumns(int x0, int x1, int z0, int z1)
        {
            var cells = Config.CellCount;
            int cx = cells.x + 1, ncol = cx * (cells.z + 1), layers = Config.ChunkCount.y, n = Config.chunkCells;
            float vs = Config.voxelSize, thr = SurfaceChangeThreshold;
            int changed = 0;
            for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                int idx = z * cx + x;
                float ground = GroundHeightAt(x * vs, z * vs);
                float top = float.NegativeInfinity;
                for (int l = 0; l < layers; l++)
                {
                    float v;
                    if (_layerScanned[l * ncol + idx] != 0) v = _layerTop[l * ncol + idx];
                    else
                    {
                        float y0 = l * n * vs, y1 = (l * n + n + 1) * vs;
                        v = ground >= y0 && ground <= y1 ? ground : float.NegativeInfinity;
                    }
                    if (v > top) top = v;
                }
                float delta = float.IsNegativeInfinity(top) ? -ground : top - ground;
                _surfaceDelta[idx] = delta;
                byte flag = (byte)(math.abs(delta) > thr ? 1 : 0);
                if (_surfaceColumns[idx] != flag)
                {
                    _surfaceColumns[idx] = flag;
                    SurfaceChangedCount += flag != 0 ? 1 : -1;
                    changed++;
                }
            }
            return changed;
        }

        [Unity.Burst.BurstCompile]
        struct AlteredColumnsJob : IJob
        {
            [ReadOnly] public NativeArray<Voxel> Voxels;
            public int SizeVox, Cells, ColumnsX, ColumnsZ, Layer;
            public float VoxelSize;
            public int3 Origin;
            public NativeArray<byte> Columns;
            public NativeArray<int> Added;
            [NativeDisableParallelForRestriction] public NativeArray<float> LayerTop;
            [NativeDisableParallelForRestriction] public NativeArray<byte> LayerScanned;

            public void Execute()
            {
                int sv = SizeVox, sv2 = sv * sv, added = 0, ncol = ColumnsX * ColumnsZ;
                for (int x = 0; x <= Cells; x++)
                {
                    int gx = Origin.x + x;
                    if (gx < 0 || gx >= ColumnsX) continue;
                    for (int z = 0; z <= Cells; z++)
                    {
                        int gz = Origin.z + z;
                        if (gz < 0 || gz >= ColumnsZ) continue;
                        int idx = gz * ColumnsX + gx;
                        int b = x * sv2 + z;
                        if (Columns[idx] == 0)
                        {
                            for (int y = 0; y < sv; y++)
                            {
                                if (Voxels[b + y * sv].Alteration >= Voxel.NearBelowSurface)
                                {
                                    Columns[idx] = 1;
                                    added++;
                                    break;
                                }
                            }
                        }
                        // Highest air-over-solid crossing in this layer (Digger: value = height above the surface, negative = solid).
                        float top = float.NegativeInfinity;
                        if (Voxels[b + (sv - 1) * sv].Value <= 0f) top = (Origin.y + sv - 1) * VoxelSize;   // solid to the layer top
                        else
                        {
                            for (int y = sv - 1; y >= 1; y--)
                            {
                                float va = Voxels[b + y * sv].Value, vb = Voxels[b + (y - 1) * sv].Value;
                                if (va > 0f && vb <= 0f)
                                {
                                    float t = -vb / math.max(va - vb, 1e-6f);
                                    top = (Origin.y + y - 1 + t) * VoxelSize;
                                    break;
                                }
                            }
                        }
                        LayerTop[Layer * ncol + idx] = top;
                        LayerScanned[Layer * ncol + idx] = 1;
                    }
                }
                Added[0] += added;
            }
        }

        // ---- Queries for tests (off the stroke path) ----

        /// <summary>Raycast against this patch's colliders only (never other scene colliders).</summary>
        public bool Raycast(Ray worldRay, float maxDistance, out RaycastHit best)
        {
            best = default;
            bool any = false;
            float bestD = maxDistance;
            for (int i = 0; i < _chunks.Length; i++)
            {
                var col = _chunks[i].collider;
                if (!col.enabled || col.sharedMesh == null) continue;
                if (col.Raycast(worldRay, out var h, bestD) && h.distance <= bestD) { best = h; bestD = h.distance; any = true; }
            }
            return any;
        }

        /// <summary>True if this collider belongs to the patch.</summary>
        public bool Owns(Collider c)
        {
            for (int i = 0; i < _chunks.Length; i++) if (_chunks[i].collider == c) return true;
            return false;
        }

        /// <summary>Chunks whose rendered mesh differs from their collider mesh (should always be 0 between ticks).</summary>
        public int VisualPhysicsMismatches()
        {
            int n = 0;
            for (int i = 0; i < _chunks.Length; i++)
            {
                var c = _chunks[i];
                bool colliderHas = c.collider.enabled && c.collider.sharedMesh != null;
                bool visualHas = c.frontVertices >= 3;
                if (colliderHas != visualHas) { n++; continue; }
                if (colliderHas && c.collider.sharedMesh != c.Front) n++;
                if (c.filter != null && c.filter.sharedMesh != c.Front) n++;
            }
            return n;
        }

        /// <summary>
        /// Checks that the voxels two neighbouring chunks share are identical (Digger chunks overlap by two voxel layers).
        /// Identical shared voxels mean marching cubes produces matching edges, so there are no cracks at chunk borders.
        /// Returns the number of mismatching voxels.
        /// </summary>
        public int SharedBoundaryMismatches(out int pairsChecked)
        {
            int sv = SizeVox, n = Config.chunkCells, bad = 0;
            pairsChecked = 0;
            var cc = Config.ChunkCount;
            for (int i = 0; i < _chunks.Length; i++)
            {
                var a = _chunks[i];
                for (int axis = 0; axis < 3; axis++)
                {
                    var nc = a.coord; nc[axis] += 1;
                    if (nc.x >= cc.x || nc.y >= cc.y || nc.z >= cc.z) continue;
                    var b = _chunks[(nc.x * cc.z + nc.z) * cc.y + nc.y];
                    pairsChecked++;
                    // Chunk a's voxel layers n and n+1 along the axis are chunk b's layers 0 and 1.
                    for (int layer = 0; layer < 2; layer++)
                    for (int u = 0; u < sv - 2; u++)
                    for (int v = 0; v < sv - 2; v++)
                    {
                        int3 pa = default, pb = default;
                        pa[axis] = n + layer; pb[axis] = layer;
                        int ua = (axis + 1) % 3, va = (axis + 2) % 3;
                        pa[ua] = u; pb[ua] = u; pa[va] = v; pb[va] = v;
                        var x = a.voxels[pa.x * sv * sv + pa.y * sv + pa.z];
                        var y = b.voxels[pb.x * sv * sv + pb.y * sv + pb.z];
                        if (math.asuint(x.Value) != math.asuint(y.Value)) bad++;
                    }
                }
            }
            return bad;
        }

        /// <summary>Geology parameters this patch classifies with (seed + planet-space origin of the patch-local origin).</summary>
        public VoxelPatchGeology.Params GeologyParams => new VoxelPatchGeology.Params { seed = Config.geologySeed, origin = Config.planetOrigin, forceClass = Config.forceGeologyClass };

        /// <summary>FNV-1a over every voxel's geology class (the 5 texture bits), in chunk order. Same order as <see cref="ComputeVoxelHash"/>.</summary>
        public ulong ComputeClassHash()
        {
            ulong h = 1469598103934665603UL;
            for (int ci = 0; ci < _chunks.Length; ci++)
            {
                var v = _chunks[ci].voxels;
                for (int i = 0; i < v.Length; i++) { h ^= v[i].FirstTextureIndex; h *= 1099511628211UL; }
            }
            return h;
        }

        /// <summary>Geology class of the voxel at a patch-local voxel coordinate; -1 outside the patch.</summary>
        public int ClassAtVoxel(int3 v)
        {
            var cc = Config.ChunkCount;
            int n = Config.chunkCells, sv = SizeVox;
            if (math.any(v < 0)) return -1;
            int3 c = math.min(v / n, cc - 1);
            var ch = _chunks[(c.x * cc.z + c.z) * cc.y + c.y];
            int3 l = v - ch.voxelOrigin;
            if (math.any(l < 0) || math.any(l >= sv)) return -1;
            return (int)ch.voxels[l.x * sv * sv + l.y * sv + l.z].FirstTextureIndex;
        }

        /// <summary>Swaps the material on every chunk renderer (debug views, e.g. the strata colours).</summary>
        public void SetMaterial(Material m)
        {
            for (int i = 0; i < _chunks.Length; i++) if (_chunks[i].renderer != null) _chunks[i].renderer.sharedMaterial = m;
        }
        /// <summary>FNV-1a over every voxel's SDF bits and alteration state, in chunk order (determinism check).</summary>
        public ulong ComputeVoxelHash()
        {
            ulong h = 1469598103934665603UL;
            for (int ci = 0; ci < _chunks.Length; ci++)
            {
                var v = _chunks[ci].voxels;
                for (int i = 0; i < v.Length; i++)
                {
                    uint bits = math.asuint(v[i].Value) ^ (v[i].Alteration << 28);
                    h ^= bits; h *= 1099511628211UL;
                }
            }
            return h;
        }

        /// <summary>Signed voxel value at a patch-local voxel coordinate (negative = solid in Digger's convention).</summary>
        public float VoxelValueAt(int3 v)
        {
            var cc = Config.ChunkCount;
            int n = Config.chunkCells, sv = SizeVox;
            int3 c = math.clamp(v / n, int3.zero, cc - 1);
            var ch = _chunks[(c.x * cc.z + c.z) * cc.y + c.y];
            int3 l = v - ch.voxelOrigin;
            if (math.any(l < 0) || math.any(l >= sv)) return float.NaN;
            return ch.voxels[l.x * sv * sv + l.y * sv + l.z].Value;
        }

        public int TotalVertices { get { int s = 0; for (int i = 0; i < _chunks.Length; i++) s += _chunks[i].frontVertices; return s; } }

        public struct MemoryReport
        {
            public long voxelBytes, chunkSideBytes, heightNormalBytes, polyPoolBytes, jobScratchBytes;
            public long frontMeshBytes, backMeshBytes, meshRuntimeBytes, colliderRuntimeBytes;
            public int vertices, chunksWithMesh, meshObjects;
            /// <summary>Native data that lives as long as the patch (voxels, side arrays, heights, normals).</summary>
            public long PersistentData => voxelBytes + chunkSideBytes + heightNormalBytes;
            /// <summary>Pooled working buffers (marching-cubes output buffers, counters, handle and bake arrays).</summary>
            public long PooledWorking => polyPoolBytes + jobScratchBytes;
        }

        public MemoryReport Memory()
        {
            var r = new MemoryReport();
            int sv = SizeVox, w = sv + 2;
            int voxelSize = UnsafeUtility.SizeOf<Voxel>();
            r.voxelBytes = (long)_chunks.Length * sv * sv * sv * voxelSize;
            r.chunkSideBytes = (long)_chunks.Length * (sv * sv * 4 + 4 + 4 + 8 + 8);
            r.heightNormalBytes = (long)_columns.Length * w * w * (4 + 12);
            r.polyPoolBytes = (long)_poly.Length * (PolyOut.MaxVertexCount * (long)VertexStructSize + PolyOut.MaxTriangleCount * 2L);
            r.jobScratchBytes = (long)_handles.Length * UnsafeUtility.SizeOf<JobHandle>() + (long)_bakeIds.Length * (UnsafeUtility.SizeOf<EntityId>() + 8) + _poly.Length * 4L;
            for (int i = 0; i < _chunks.Length; i++)
            {
                var c = _chunks[i];
                r.meshObjects += 2;
                r.frontMeshBytes += (long)c.frontVertices * (VertexStructSize + 2);
                r.backMeshBytes += (long)c.backVertices * (VertexStructSize + 2);
                r.meshRuntimeBytes += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(c.meshes[0]) + UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(c.meshes[1]);
                r.colliderRuntimeBytes += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(c.collider);
                if (c.frontVertices >= 3) { r.chunksWithMesh++; r.vertices += c.frontVertices; }
            }
            return r;
        }

        public static int VoxelStructSize => UnsafeUtility.SizeOf<Voxel>();
        public static int VertexStructSize => UnsafeUtility.SizeOf<VertexData>();

        /// <summary>Waits for any job in flight. For teardown and tests only, never on the stroke path.</summary>
        public void CompleteAllForTeardown()
        {
            _stageHandle.Complete();
            for (int i = 0; i < _chunks.Length; i++) _chunks[i].modHandle.Complete();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CompleteAllForTeardown();
            foreach (var c in _chunks)
            {
                c.voxels.Dispose(); c.holes.Dispose(); c.newHoles.Dispose(); c.modified.Dispose(); c.removed.Dispose(); c.added.Dispose();
                if (c.meshes[0] != null) DestroyObj(c.meshes[0]);
                if (c.meshes[1] != null) DestroyObj(c.meshes[1]);
                if (c.go != null) DestroyObj(c.go);
            }
            foreach (var col in _columns) { col.heights.Dispose(); col.normals.Dispose(); }
            foreach (var p in _poly) p.Dispose();
            foreach (var k in _counters) k.Dispose();
            _handles.Dispose(); _bakeIds.Dispose(); _bakeTicks.Dispose();
            _noInput.Dispose();
            _noAlphamaps.Dispose();
            if (_heightGrid.IsCreated) _heightGrid.Dispose();
            if (_alteredColumns.IsCreated) _alteredColumns.Dispose();
            if (_layerTop.IsCreated) _layerTop.Dispose();
            if (_layerScanned.IsCreated) _layerScanned.Dispose();
            if (_surfaceColumns.IsCreated) _surfaceColumns.Dispose();
            if (_surfaceDelta.IsCreated) _surfaceDelta.Dispose();
        }

        static void DestroyObj(Object o)
        {
            if (Application.isPlaying) Object.Destroy(o); else Object.DestroyImmediate(o);
        }
    }
}
