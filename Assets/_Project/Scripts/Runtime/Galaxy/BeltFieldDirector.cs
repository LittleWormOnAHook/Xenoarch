using System;
using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.SpaceFlight;
using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>
    /// GPU-instanced tumbling asteroid field while at the belt or a named belt asteroid.
    /// Rocks are hashed to world / system-space cells (in the body's orbital frame when one
    /// exists) and streamed around the ship, so they stay fixed as the ship flies past.
    /// Built at runtime only; it never dirties Ship_Starter.
    /// </summary>
    [DefaultExecutionOrder(150)]
    public sealed class BeltFieldDirector : MonoBehaviour
    {
        /// <summary>Belt density tier (0 = not in a belt field) while this director is streaming rocks. Read by the glass impact system.</summary>
        public static int ActiveDensity { get; private set; }

        const int BatchCap = 1023;
        const int CoordBias = 1 << 20;
        const float NearSkip = 6f;
        const float DenseHalfHeightFrac = 0.4f;
        const float SparseMaxBodyDistanceMul = 8f;

        BeltFieldProfile _profile;
        int _density;
        string _bodyId;
        int _seed;
        float _cellSize;
        readonly Dictionary<long, Cell> _lookup = new Dictionary<long, Cell>(128);
        readonly List<Cell> _active = new List<Cell>(128);
        readonly Stack<Cell> _pool = new Stack<Cell>();
        Matrix4x4[][] _batches;
        int[] _batchCounts;

        void OnEnable()
        {
            if (_profile == null) _profile = Resources.Load<BeltFieldProfile>(BeltFieldProfile.ResourcePath);
        }

        void OnDisable() { ActiveDensity = 0; ClearCells(); }

        void LateUpdate()
        {
            var s = XenoarchRuntime.Session;
            var x = s != null ? s.Exploration : null;
            var body = x != null ? x.CurrentBody : null;
            int density = _profile != null && body != null && x.Ship != null && !x.Ship.landed && !x.Ship.docked
                ? _profile.DensityFor(body.Id)
                : 0;
            if (density > 0 && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != SceneNames.ShipStarter)
                density = 0;
            ActiveDensity = density;
            if (density <= 0)
            {
                if (_density != 0) ClearCells();
                _density = 0;
                _bodyId = null;
                return;
            }
            int seed = body.seed != 0 ? body.seed : SpaceFlightMath.StableHash(body.Id);
            if (_density != density || _bodyId != body.Id || _seed != seed || _batches == null)
                BeginField(body, density, seed);
            SyncCells();
            AnimateAndDraw();
        }

        void BeginField(CelestialBodyDefinition body, int density, int seed)
        {
            ClearCells();
            _density = density;
            _bodyId = body != null ? body.Id : "";
            _seed = seed;
            _cellSize = Mathf.Max(80f, Mathf.Max(10f, _profile.outerRadius) * 0.5f);
            var lods = _profile.lods;
            int n = lods != null ? lods.Length : 0;
            _batches = new Matrix4x4[n][];
            _batchCounts = new int[n];
            int cap = Mathf.Max(1, _profile.cap);
            for (int i = 0; i < n; i++)
                _batches[i] = new Matrix4x4[Mathf.Min(BatchCap * 4, cap)];
        }

        void SyncCells()
        {
            var fo = SpaceFloatingOrigin.Instance;
            SpaceVector3d focus = fo != null
                ? fo.Focus
                : (Camera.main != null ? SpaceVector3d.From(Camera.main.transform.position) : SpaceVector3d.Zero);
            TryFrameOrigin(_bodyId, out var frame, out var bodyRadius);
            var local = focus - frame;

            float outer = Mathf.Max(10f, _profile.outerRadius);
            float cell = _cellSize;
            float keepR = outer + cell * 0.866f;
            float keepR2 = keepR * keepR;
            bool dense = _density >= 2;
            float halfH = dense ? outer * DenseHalfHeightFrac : float.MaxValue;
            bool limitToBody = false;
            float sparseLimit = 0f;
            if (!dense)
            {
                float maxFromBody = Mathf.Max(outer * SparseMaxBodyDistanceMul, 4000f) + bodyRadius;
                if (local.Magnitude > maxFromBody + keepR)
                {
                    ClearCells();
                    return;
                }
                limitToBody = true;
                sparseLimit = maxFromBody;
            }

            int sx = FloorCell(local.x, cell);
            int sy = FloorCell(local.y, cell);
            int sz = FloorCell(local.z, cell);
            int ext = Mathf.Max(1, Mathf.CeilToInt(keepR / cell));

            for (int i = 0; i < _active.Count; i++)
                _active[i].wanted = false;

            for (int ix = sx - ext; ix <= sx + ext; ix++)
            {
                for (int iy = sy - ext; iy <= sy + ext; iy++)
                {
                    if (dense)
                    {
                        double yMid = (iy + 0.5) * cell;
                        if (Math.Abs(yMid) > halfH + cell * 0.5) continue;
                    }
                    for (int iz = sz - ext; iz <= sz + ext; iz++)
                    {
                        double mx = (ix + 0.5) * cell - local.x;
                        double my = (iy + 0.5) * cell - local.y;
                        double mz = (iz + 0.5) * cell - local.z;
                        if (mx * mx + my * my + mz * mz > keepR2) continue;
                        if (limitToBody)
                        {
                            double bx = (ix + 0.5) * cell;
                            double by = (iy + 0.5) * cell;
                            double bz = (iz + 0.5) * cell;
                            if (bx * bx + by * by + bz * bz > (double)sparseLimit * sparseLimit) continue;
                        }
                        long key = Pack(ix, iy, iz);
                        if (_lookup.TryGetValue(key, out var existing))
                            existing.wanted = true;
                        else
                        {
                            var built = BuildCell(ix, iy, iz, cell, halfH, dense);
                            built.wanted = true;
                            _lookup[key] = built;
                            _active.Add(built);
                        }
                    }
                }
            }

            int w = 0;
            for (int i = 0; i < _active.Count; i++)
            {
                var c = _active[i];
                if (c.wanted)
                {
                    _active[w++] = c;
                    continue;
                }
                _lookup.Remove(Pack(c.cx, c.cy, c.cz));
                _pool.Push(c);
            }
            if (w < _active.Count) _active.RemoveRange(w, _active.Count - w);
        }

        Cell BuildCell(int cx, int cy, int cz, float cellSize, float halfH, bool dense)
        {
            var lods = _profile.lods;
            var cell = _pool.Count > 0 ? _pool.Pop() : new Cell();
            cell.cx = cx;
            cell.cy = cy;
            cell.cz = cz;
            int lodN = lods != null ? lods.Length : 0;
            if (cell.lods == null || cell.lods.Length != lodN)
                cell.lods = new LodBatch[lodN];

            float sparse = _density == 1 ? Mathf.Clamp01(_profile.sparseScale) : 1f;
            float outer = Mathf.Max(10f, _profile.outerRadius);
            float expected = Mathf.Max(1f, (4f / 3f) * Mathf.PI * Mathf.Pow(outer / cellSize, 3f));
            if (dense)
            {
                float thick = Mathf.Min(outer * 2f, halfH * 2f);
                float slab = (float)(Math.PI * outer * outer * Math.Max(cellSize, thick) / (cellSize * cellSize * cellSize));
                if (slab > 1f) expected = slab;
            }

            for (int i = 0; i < lodN; i++)
            {
                var lod = lods[i];
                var batch = cell.lods[i] ?? (cell.lods[i] = new LodBatch());
                if (lod == null || lod.mesh == null || lod.material == null)
                {
                    batch.count = 0;
                    continue;
                }
                var rng = new System.Random(CellSeed(_seed, _bodyId, cx, cy, cz, i));
                float exact = lod.count * sparse / expected;
                int n = (int)exact;
                if (rng.NextDouble() < exact - n) n++;
                if (n < 0) n = 0;
                if (n <= 0)
                {
                    batch.count = 0;
                    continue;
                }
                Ensure(batch, n);
                int written = 0;
                for (int k = 0; k < n; k++)
                {
                    float lx = (float)(rng.NextDouble() * cellSize);
                    float ly = (float)(rng.NextDouble() * cellSize);
                    float lz = (float)(rng.NextDouble() * cellSize);
                    if (dense && Math.Abs(cy * (double)cellSize + ly) > halfH) continue;
                    float s0 = Mathf.Lerp(lod.scale.x, lod.scale.y, (float)rng.NextDouble());
                    var rot = Quaternion.Euler(
                        (float)rng.NextDouble() * 360f,
                        (float)rng.NextDouble() * 360f,
                        (float)rng.NextDouble() * 360f);
                    var axis = new Vector3(
                        (float)rng.NextDouble() - 0.5f,
                        (float)rng.NextDouble() - 0.5f,
                        (float)rng.NextDouble() - 0.5f);
                    if (axis.sqrMagnitude < 0.01f) axis = Vector3.up;
                    batch.local[written] = new Vector3(lx, ly, lz);
                    batch.rot[written] = rot;
                    batch.scale[written] = Vector3.one * s0;
                    batch.axes[written] = axis.normalized;
                    batch.speeds[written] = _profile.tumbleDegPerSec * Mathf.Lerp(0.4f, 1.4f, (float)rng.NextDouble());
                    written++;
                }
                batch.count = written;
            }
            return cell;
        }

        void AnimateAndDraw()
        {
            if (_profile == null || _profile.lods == null || _batches == null) return;
            var fo = SpaceFloatingOrigin.Instance;
            TryFrameOrigin(_bodyId, out var frame, out _);
            var cam = Camera.main != null
                ? Camera.main.transform.position
                : (fo != null ? fo.FocusWorld : Vector3.zero);
            float outer = Mathf.Max(10f, _profile.outerRadius);
            float drawR2 = (outer + _cellSize) * (outer + _cellSize);
            float near2 = NearSkip * NearSkip;
            float dt = Time.deltaTime;
            float cell = _cellSize;
            int lodN = _profile.lods.Length;
            for (int i = 0; i < lodN && i < _batchCounts.Length; i++)
                _batchCounts[i] = 0;

            for (int c = 0; c < _active.Count; c++)
            {
                var cellData = _active[c];
                var cellSys = frame + new SpaceVector3d(
                    cellData.cx * (double)cell,
                    cellData.cy * (double)cell,
                    cellData.cz * (double)cell);
                Vector3 cellWorld = fo != null ? fo.ToWorld(cellSys) : cellSys.ToVector3();
                var lods = cellData.lods;
                if (lods == null) continue;
                int nL = Mathf.Min(lods.Length, lodN);
                for (int i = 0; i < nL; i++)
                {
                    var batch = lods[i];
                    if (batch == null || batch.count <= 0) continue;
                    var dest = _batches[i];
                    int cap = dest != null ? dest.Length : 0;
                    int written = _batchCounts[i];
                    int n = batch.count;
                    for (int k = 0; k < n && written < cap; k++)
                    {
                        batch.rot[k] = Quaternion.AngleAxis(batch.speeds[k] * dt, batch.axes[k]) * batch.rot[k];
                        var world = cellWorld + batch.local[k];
                        float d2 = (world - cam).sqrMagnitude;
                        if (d2 > drawR2 || d2 < near2) continue;
                        dest[written++] = Matrix4x4.TRS(world, batch.rot[k], batch.scale[k]);
                    }
                    _batchCounts[i] = written;
                }
            }

            for (int i = 0; i < lodN; i++)
            {
                var lod = _profile.lods[i];
                int n = i < _batchCounts.Length ? _batchCounts[i] : 0;
                if (lod == null || lod.mesh == null || lod.material == null || n <= 0) continue;
                Draw(lod, _batches[i], n);
            }
        }

        static readonly Matrix4x4[] Chunk = new Matrix4x4[BatchCap];
        static readonly Dictionary<Material, Material> s_instanced = new Dictionary<Material, Material>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_instanced.Clear();

        static Material InstancingMaterial(Material src)
        {
            if (src == null || !SystemInfo.supportsInstancing) return null;
            if (src.enableInstancing) return src;
            if (s_instanced.TryGetValue(src, out var m) && m != null) return m;
            m = new Material(src) { name = src.name + " (instanced, runtime)", hideFlags = HideFlags.DontSave, enableInstancing = true };
            s_instanced[src] = m;
            return m;
        }

        static void Draw(BeltFieldProfile.Lod lod, Matrix4x4[] world, int n)
        {
            var mat = InstancingMaterial(lod.material);
            if (mat == null) return;
            var rp = new RenderParams(mat)
            {
                shadowCastingMode = lod.shadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                receiveShadows = lod.shadows,
                lightProbeUsage = LightProbeUsage.Off,
            };
            int off = 0;
            while (off < n)
            {
                int c = Mathf.Min(BatchCap, n - off);
                if (off == 0 && c == n)
                    Graphics.RenderMeshInstanced(rp, lod.mesh, 0, world, c);
                else
                {
                    for (int i = 0; i < c; i++) Chunk[i] = world[off + i];
                    Graphics.RenderMeshInstanced(rp, lod.mesh, 0, Chunk, c);
                }
                off += c;
            }
        }

        static bool TryFrameOrigin(string bodyId, out SpaceVector3d frame, out float bodyRadius)
        {
            frame = SpaceVector3d.Zero;
            bodyRadius = 0f;
            if (string.IsNullOrEmpty(bodyId)) return false;
            var director = SpaceFlightDirector.Instance;
            var builder = director != null ? director.Builder : null;
            if (builder == null) return false;
            if (builder.TryGetBodyPosition(bodyId, out frame, out bodyRadius)) return true;
            var fields = builder.AsteroidFields;
            if (fields == null) return false;
            for (int i = 0; i < fields.Count; i++)
            {
                var a = fields[i];
                if (a == null || a.id != bodyId) continue;
                frame = a.position;
                bodyRadius = a.radius;
                return true;
            }
            return false;
        }

        void ClearCells()
        {
            for (int i = 0; i < _active.Count; i++)
                _pool.Push(_active[i]);
            _active.Clear();
            _lookup.Clear();
        }

        static void Ensure(LodBatch b, int n)
        {
            if (b.local != null && b.local.Length >= n) return;
            int cap = Mathf.Max(n, b.local != null ? b.local.Length * 2 : 8);
            b.local = new Vector3[cap];
            b.rot = new Quaternion[cap];
            b.scale = new Vector3[cap];
            b.axes = new Vector3[cap];
            b.speeds = new float[cap];
        }

        static int FloorCell(double v, double size) => (int)Math.Floor(v / size);

        static long Pack(int x, int y, int z) =>
            ((long)(x + CoordBias) & 0x1FFFFF) << 42
            | ((long)(y + CoordBias) & 0x1FFFFF) << 21
            | ((long)(z + CoordBias) & 0x1FFFFF);

        static int CellSeed(int seed, string bodyId, int cx, int cy, int cz, int lod)
        {
            int h = unchecked(seed * 397);
            h = unchecked(h ^ (cx * 73856093));
            h = unchecked(h ^ (cy * 19349663));
            h = unchecked(h ^ (cz * 83492791));
            h = unchecked(h ^ (lod * 39916801));
            if (!string.IsNullOrEmpty(bodyId)) h ^= SpaceFlightMath.StableHash(bodyId);
            return h;
        }

        sealed class Cell
        {
            public int cx, cy, cz;
            public bool wanted;
            public LodBatch[] lods;
        }

        sealed class LodBatch
        {
            public int count;
            public Vector3[] local;
            public Quaternion[] rot;
            public Vector3[] scale;
            public Vector3[] axes;
            public float[] speeds;
        }
    }
}
