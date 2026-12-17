// PFFoundation Phase 3 (2026-12-15, worktree only): collision readiness bridge for native Planet Forge.
// Source finding (SgtLandscapeCollider.cs, read-only): SGT builds one MeshCollider per LOD visual (depth <= maxDepth from
// MinimumTriangleSize) synchronously in OnAddVisual, and enables only the shown/finest ones. LOD refinement is time-budgeted
// (LodBudget ms per frame), so a fast observer reaches the ground while the visual under it is still coarse: the collider
// there is coarse (off by metres) or absent beyond the probe range for a few frames.
// Mechanism: near the surface this component samples the AUTHORITATIVE PF surface (SgtLandscape.SchedulePoints, Burst jobs
// on worker threads) on a grid around the observer and around its predicted position (velocity lookahead), bakes a
// MeshCollider off the main thread (Physics.BakeMesh in a job), and parents the tile to the landscape so it follows
// floating-origin snaps. A tile is released only after raycasts over it hit SGT's own colliders within tolerance three
// checks in a row (or when it is far behind the observer). It never touches SGT colliders and never rebuilds the planet.
using System.Collections.Generic;
using System.Diagnostics;
using SpaceGraphicsToolkit.Landscape;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [DefaultExecutionOrder(-500)]
    public sealed class PffCollisionBridge : MonoBehaviour
    {
        public static PffCollisionBridge I;
        public static bool Active = true;
        public float activateAglM = 2500f, lookaheadS = 0.6f, tileSizeM = 160f, toleranceM = 0.4f;
        public int grid = 41, maxTiles = 8;
        public static int Built, ReleasedVerified, ReleasedFar, LiveCount;
        public static double SampleMsMax, AssignMsMax, LatencyMsMax, LatencyMsSum; public static float Agl = -1;

        enum St { Sampling, Baking, Live }
        sealed class Tile
        {
            public St S; public double3 Dir, Center; public SgtLandscape.PendingPoints P; public Mesh Mesh; public JobHandle Bake;
            public GameObject Go; public MeshCollider Col; public float T0; public int Ok; public float Next; public readonly double3[] Check = new double3[9];
        }
        readonly List<Tile> _t = new List<Tile>();
        SgtSphereLandscape _land; Transform _nativeRoot; double3 _prev, _vel; bool _hasPrev; int[] _indices;
        readonly RaycastHit[] _hits = new RaycastHit[32];
        readonly Stopwatch _sw = new Stopwatch();

        struct BakeJob : IJob { public EntityId Id; public void Execute() { Physics.BakeMesh(Id, false); } }

        void Awake() { I = this; var s = PffArgs.Get("set.bridge"); if (s != null) Active = s != "0"; }
        void OnDestroy() { ClearAll(); if (I == this) I = null; }

        public void ClearAll() { foreach (var t in _t) Free(t); _t.Clear(); LiveCount = 0; }

        void Free(Tile t)
        {
            if (t.S == St.Sampling && t.P != null) { t.P.Handle.Complete(); t.P.Dispose(); t.P = null; }
            if (t.S == St.Baking) t.Bake.Complete();
            if (t.Go != null) Destroy(t.Go);
            if (t.Mesh != null) Destroy(t.Mesh);
        }

        double Sc => _land.transform.lossyScale.x;

        /// <summary>True when a collider (SGT or bridge) lies under the world point within tolerance of the authoritative surface.</summary>
        public static bool GroundReady(Vector3 world, out float errM, out bool native)
        {
            errM = -1; native = false; if (I == null || I._land == null) return false;
            var l = I._land; var loc = l.transform.InverseTransformPoint(world); double3 d = math.normalize(new double3(loc.x, loc.y, loc.z));
            double3 s = l.GetLocalPoint(d * l.Radius); var sw = l.transform.TransformPoint((float3)s); var up = l.transform.TransformDirection((float3)d);
            int n = Physics.RaycastNonAlloc(sw + up * 30f, -up, I._hits, 60f, ~0, QueryTriggerInteraction.Ignore); float best = 1e9f;
            for (int i = 0; i < n; i++) { float e = Mathf.Abs(I._hits[i].distance - 30f); if (e < best) { best = e; native = I.IsNative(I._hits[i].collider); } }
            errM = best < 1e8f ? best : -1; return best < I.toleranceM;
        }

        bool IsNative(Collider c) => c != null && _nativeRoot != null && c.transform.parent == _nativeRoot;

        void Update()
        {
            if (_land == null) { _land = PffNav.Land != null ? PffNav.Land : FindAnyObjectByType<SgtSphereLandscape>(); if (_land == null) return; }
            if (!_land.IsActivated || PffNav.Cam == null) return;
            if (_nativeRoot == null) _nativeRoot = _land.transform.Find("Colliders");
            if (_indices == null) BuildIndices();

            // finish bakes started last frame (main thread only assigns an already-cooked mesh)
            for (int i = 0; i < _t.Count; i++)
            {
                var t = _t[i];
                if (t.S == St.Baking && t.Bake.IsCompleted)
                {
                    _sw.Restart(); t.Bake.Complete();
                    t.Col = t.Go.AddComponent<MeshCollider>(); t.Col.sharedMesh = t.Mesh; t.S = St.Live; LiveCount++;
                    double ms = _sw.Elapsed.TotalMilliseconds; if (ms > AssignMsMax) AssignMsMax = ms;
                    double lat = (Time.realtimeSinceStartup - t.T0) * 1000.0; LatencyMsSum += lat; if (lat > LatencyMsMax) LatencyMsMax = lat; Built++;
                }
            }

            double3 p = PffNav.ReadCamLocal(); double dt = Mathf.Max(Time.unscaledDeltaTime, 1e-4f);
            if (_hasPrev) { var v = (p - _prev) / dt; _vel = math.length(v) * Sc > 50000 ? double3.zero : math.lerp(_vel, v, 0.5); }
            _prev = p; _hasPrev = true;
            double3 dir = math.normalize(p);
            double surf = math.length(_land.GetLocalPoint(dir * _land.Radius));
            Agl = (float)((math.length(p) - surf) * Sc);

            if (Active && Agl < activateAglM)
            {
                Want(dir);
                var pred = p + _vel * lookaheadS; if (math.lengthsq(pred) > 0) Want(math.normalize(pred));
            }
            // verification + release
            double halfAng = tileSizeM * 0.5 / (_land.Radius * Sc);
            for (int i = _t.Count - 1; i >= 0; i--)
            {
                var t = _t[i]; if (t.S != St.Live) continue;
                double ang = math.acos(math.clamp(math.dot(t.Dir, dir), -1, 1));
                if (ang > halfAng * 6 || !Active) { Release(i, false); continue; }
                if (Time.unscaledTime < t.Next) continue; t.Next = Time.unscaledTime + 0.2f;
                if (NativeCovers(t)) { if (++t.Ok >= 3 && ang > halfAng * 0.25) { Release(i, true); } } else t.Ok = 0;
            }
        }

        void LateUpdate()
        {
            // complete the height jobs scheduled this frame (they ran on workers during the frame), build the mesh, start the bake job
            for (int i = 0; i < _t.Count; i++)
            {
                var t = _t[i]; if (t.S != St.Sampling) continue;
                _sw.Restart();
                t.P.Handle.Complete();
                int g = grid, mid = (g / 2) * g + g / 2;
                t.Center = t.P.GetPosition(mid);
                var v = new NativeArray<Vector3>(g * g, Allocator.Temp);
                for (int k = 0; k < g * g; k++) v[k] = (Vector3)(float3)(t.P.GetPosition(k) - t.Center);
                int c = 0; for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++) { int ii = (int)((0.2f + 0.3f * a) * (g - 1)), jj = (int)((0.2f + 0.3f * b) * (g - 1)); t.Check[c++] = t.P.GetPosition(jj * g + ii); }
                t.P.Dispose(); t.P = null;
                t.Mesh = new Mesh { name = "PFF bridge" }; t.Mesh.SetVertices(v); t.Mesh.SetIndices(_indices, MeshTopology.Triangles, 0); v.Dispose();
                t.Go = new GameObject("PFF CollisionBridge"); t.Go.transform.SetParent(_land.transform, false); t.Go.transform.localPosition = (Vector3)(float3)t.Center;
                t.Bake = new BakeJob { Id = t.Mesh.GetEntityId() }.Schedule(); JobHandle.ScheduleBatchedJobs();
                t.S = St.Baking;
                double ms = _sw.Elapsed.TotalMilliseconds; if (ms > SampleMsMax) SampleMsMax = ms;
            }
        }

        void Want(double3 d)
        {
            double halfAng = tileSizeM * 0.5 / (_land.Radius * Sc);
            foreach (var t in _t) if (math.acos(math.clamp(math.dot(t.Dir, d), -1, 1)) < halfAng * 0.5) return;
            if (_t.Count >= maxTiles)
            {
                int far = -1; double fa = -1;
                for (int i = 0; i < _t.Count; i++) if (_t[i].S == St.Live) { double a = math.acos(math.clamp(math.dot(_t[i].Dir, d), -1, 1)); if (a > fa) { fa = a; far = i; } }
                if (far < 0) return; Release(far, false);
            }
            var tile = new Tile { S = St.Sampling, Dir = d, T0 = Time.realtimeSinceStartup };
            _sw.Restart();
            int g = grid; var t1 = PffNav.Tangent(d, new double3(0, 1, 0)); var t2 = math.cross(d, t1);
            var pts = new NativeList<double3>(g * g, Allocator.TempJob); double R = _land.Radius, sc = Sc;
            for (int j = 0; j < g; j++) for (int i = 0; i < g; i++)
                {
                    double u = (i / (double)(g - 1) - 0.5) * tileSizeM / sc, w = (j / (double)(g - 1) - 0.5) * tileSizeM / sc;
                    pts.Add(math.normalize(d * R + t1 * u + t2 * w) * R);
                }
            tile.P = _land.SchedulePoints(pts); pts.Dispose(); JobHandle.ScheduleBatchedJobs();
            _t.Add(tile);
            double ms = _sw.Elapsed.TotalMilliseconds; if (ms > SampleMsMax) SampleMsMax = ms;
        }

        bool NativeCovers(Tile t)
        {
            var tr = _land.transform;
            foreach (var c in t.Check)
            {
                var w = tr.TransformPoint((float3)c); var up = tr.TransformDirection((float3)math.normalize(c));
                int n = Physics.RaycastNonAlloc(w + up * 30f, -up, _hits, 60f, ~0, QueryTriggerInteraction.Ignore); bool ok = false;
                for (int i = 0; i < n; i++) if (IsNative(_hits[i].collider) && Mathf.Abs(_hits[i].distance - 30f) < toleranceM) { ok = true; break; }
                if (!ok) return false;
            }
            return true;
        }

        void Release(int i, bool verified)
        {
            var t = _t[i]; if (t.S == St.Live) LiveCount--; Free(t); _t.RemoveAt(i);
            if (verified) ReleasedVerified++; else ReleasedFar++;
        }

        void BuildIndices()
        {
            int g = grid; _indices = new int[(g - 1) * (g - 1) * 6]; int k = 0;
            for (int j = 0; j < g - 1; j++) for (int i = 0; i < g - 1; i++)
                {
                    int a = j * g + i, b = a + 1, c = a + g, d = c + 1;
                    _indices[k++] = a; _indices[k++] = b; _indices[k++] = c; _indices[k++] = b; _indices[k++] = d; _indices[k++] = c; // upward-facing (raycasts do not hit back faces)
                }
        }

        public static string Status() => "bridge active=" + Active + " live=" + LiveCount + " built=" + Built + " released_verified=" + ReleasedVerified + " released_far=" + ReleasedFar +
            " sample_ms_max=" + SampleMsMax.ToString("0.00") + " assign_ms_max=" + AssignMsMax.ToString("0.00") + " latency_ms_avg=" + (Built > 0 ? (LatencyMsSum / Built).ToString("0") : "n/a") + " latency_ms_max=" + LatencyMsMax.ToString("0");
    }
}

