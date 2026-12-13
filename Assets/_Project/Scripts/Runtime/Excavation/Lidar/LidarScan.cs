using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.Excavation.Lidar
{
    /// <summary>
    /// One LiDAR 6 scan snapshot (11 Dec 2026). Sampled once per sweep, a few columns per frame, into preallocated buffers (no GC
    /// per scan); the viewer only orbits / zooms this cached cloud and never resamples. Points are in the scan frame: x right,
    /// y up, z forward, origin = the aimed ground point. Jitter is hashed from world-quantised positions, so rescanning the same
    /// unchanged ground gives the same cloud.
    /// </summary>
    public sealed class LidarScan
    {
        public const int MaxPoints = 48000;   // 11 Dec 2026: denser cloud (viewer mesh uses 32-bit indices)
        public readonly Vector3[] pos = new Vector3[MaxPoints];
        public readonly Color32[] col = new Color32[MaxPoints];
        public readonly float[] size = new float[MaxPoints];
        public int count;

        /// <summary>local = scan-frame offset from the aimed point (origin frame, not rebased); world / seed identify the anomaly for the compass hand-off.</summary>
        public struct Return { public Vector3 local, world, size; public Quaternion rotation; public float depth, confidence, across; public LidarAnomalyKind kind; public int seed; }
        public readonly List<Return> returns = new List<Return>(8);
        readonly List<LidarAnomaly> _anoms = new List<LidarAnomaly>(16);

        public Vector3 origin, up, fwd;
        public Vector3 playerLocal, headingLocal;
        public Quaternion rot;
        public float footprint, depth, noise, levelFactor;
        /// <summary>Rebase done when sampling ends: points are shifted so the highest UNDUG surface in the footprint sits at y = 0 (box top). boxBottom = lowest ground - depth, relative to that (negative).</summary>
        public float surfaceTop, boxBottom;
        public int budget, version;
        public string bodyId;
        public ILidarSubsurface provider;
        public bool Done { get; private set; }
        public float Progress => _total <= 0 ? 1f : Mathf.Clamp01(_next / (float)_total);
        public readonly LidarBand[] centreBands = new LidarBand[LidarColumn.MaxBands];
        public int centreBandCount;
        public float centreDug;

        int _side, _total, _next, _strataPer;
        float _cell;
        float _lowestBottom = -1f;   // depth (m) of the bottom of the deepest detected item below its local ground; < 0 = none
        Transform _ignore;
        readonly RaycastHit[] _hits = new RaycastHit[16];
        readonly LidarColumn _col = new LidarColumn();
        float[] _groundY = new float[0], _dug = new float[0];
        LidarColumn[] _cols = new LidarColumn[0];

        // Palette (gamma-space; converted for linear projects).
        static readonly Color Grid = new Color(0.36f, 0.66f, 1f, 0.85f);

        public void Begin(ILidarSubsurface p, Vector3 o, Vector3 u, Vector3 f, float foot, float dep, int pointBudget, int columnsPerSide, float tierNoise, float levelF, Transform ignoreRoot)
        {
            provider = p; origin = o; up = u.normalized;
            fwd = Vector3.ProjectOnPlane(Vector3.forward, up).normalized;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(Vector3.right, up).normalized;
            rot = Quaternion.LookRotation(fwd, up);
            var heading = Vector3.ProjectOnPlane(f, up).normalized;
            if (heading.sqrMagnitude < 1e-4f) heading = fwd;
            headingLocal = Quaternion.Inverse(rot) * heading;
            playerLocal = ignoreRoot != null ? Quaternion.Inverse(rot) * (ignoreRoot.position - origin) : Vector3.zero;
            footprint = foot; depth = dep; noise = tierNoise; levelFactor = Mathf.Clamp01(levelF); _ignore = ignoreRoot;
            budget = Mathf.Clamp(pointBudget * 3, 1000, MaxPoints);   // ~3x density budget (surface down to 10 m below the lowest detected item)
            _side = Mathf.Clamp(columnsPerSide, 8, 48); _total = _side * _side; _cell = footprint / _side;
            if (_groundY.Length != _total) { _groundY = new float[_total]; _dug = new float[_total]; }
            surfaceTop = 0f; boxBottom = -dep;
            if (_cols.Length != _total) { _cols = new LidarColumn[_total]; for (int i = 0; i < _total; i++) _cols[i] = new LidarColumn(); }
            _strataPer = Mathf.Clamp((int)(budget * 0.55f / _total), 2, 14);   // base (old even) density; strata are placed after the anomalies are known
            count = 0; _next = 0; returns.Clear(); _anoms.Clear(); centreBandCount = 0; centreDug = 0f; Done = false;
            version = p != null ? p.Version : 0; bodyId = p != null ? p.BodyId : "";
        }

        static uint H(uint a) { unchecked { a ^= a >> 16; a *= 0x7feb352du; a ^= a >> 15; a *= 0x846ca68bu; a ^= a >> 16; return a; } }
        static float F01(uint a) => (H(a) & 0xFFFFFF) / 16777216f;
        static uint Q(Vector3 w) { unchecked { return H((uint)Mathf.RoundToInt(w.x * 20f) * 73856093u ^ (uint)Mathf.RoundToInt(w.y * 4f) * 19349663u ^ (uint)Mathf.RoundToInt(w.z * 20f) * 83492791u); } }

        static Color32 C(Color c, float a)
        {
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) { var l = c.linear; l.a = a; return l; }
            c.a = a; return c;
        }

        void Add(Vector3 local, Color32 c, float s)
        {
            if (count >= budget) return;
            pos[count] = local; col[count] = c; size[count] = s; count++;
        }

        public static Color MaterialColor(LidarMaterial m)
        {
            switch (m)
            {
                case LidarMaterial.Regolith: return new Color(0.42f, 0.66f, 0.68f);
                case LidarMaterial.Sediment: return new Color(0.30f, 0.52f, 0.60f);
                case LidarMaterial.Basalt: return new Color(0.36f, 0.42f, 0.66f);
                case LidarMaterial.Rock: return new Color(0.42f, 0.47f, 0.58f);
                case LidarMaterial.Ore: return new Color(0.58f, 0.66f, 0.84f);
                case LidarMaterial.Ice: return new Color(0.62f, 0.82f, 0.96f);
                default: return new Color(0.3f, 0.4f, 0.5f);
            }
        }

        bool Ground(Vector3 top, float dist, out Vector3 g)
        {
            g = default;
            int n = Physics.RaycastNonAlloc(new Ray(top, -up), _hits, dist, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                var h = _hits[i];
                if (_ignore != null && h.transform.IsChildOf(_ignore)) continue;
                if (h.distance < best) { best = h.distance; g = h.point; }
            }
            return best < float.MaxValue;
        }

        /// <summary>Samples up to maxColumns columns; then the anomalies once. Call each frame until Done.</summary>
        public void Step(int maxColumns)
        {
            if (Done) return;
            int end = Mathf.Min(_total, _next + Mathf.Max(1, maxColumns));
            const float lift = 4f;
            for (; _next < end; _next++)
            {
                int i = _next % _side, j = _next / _side;
                float x = (-0.5f + (i + 0.5f) / _side) * footprint, z = (-0.5f + (j + 0.5f) / _side) * footprint;
                Vector3 top = origin + rot * new Vector3(x, lift, z);
                if (!Ground(top, lift * 2f + 2f, out var g)) { _groundY[_next] = float.NaN; _dug[_next] = 0f; _cols[_next].Clear(); continue; }
                float gy = Vector3.Dot(g - origin, up);
                _groundY[_next] = gy; _dug[_next] = 0f;
                // Surface grid: clean cool-blue lines along x and z.
                var gc = C(Grid, 0.8f);
                for (int k = 0; k < 3; k++) Add(new Vector3(x + k * _cell / 3f, gy, z), gc, 0.9f);
                for (int k = 1; k < 3; k++) Add(new Vector3(x, gy, z + k * _cell / 3f), gc, 0.9f);
                var c = _cols[_next];
                if (provider == null || !provider.SampleColumn(g, up, depth, c)) { c.Clear(); continue; }
                _dug[_next] = c.dugDepth;
                if (i == _side / 2 && j == _side / 2) { centreBandCount = c.count; centreDug = c.dugDepth; for (int b = 0; b < c.count; b++) centreBands[b] = c.bands[b]; }
            }
            if (_next >= _total) { Anomalies(); Strata(); Rebase(); Done = true; }
        }

        /// <summary>
        /// The aimed point can sit in a crater (or on a slope), so the real un-dug surface is above / below y = 0 of the origin frame. Shift every
        /// point so the highest UNDUG surface (ground + dug depth) is y = 0: the viewer's box top then coincides with the original surface and any
        /// excavation hangs below it inside the box. The box bottom is the lowest current ground minus the scan depth.
        /// </summary>
        void Rebase()
        {
            float top = float.NegativeInfinity, low = float.PositiveInfinity;
            for (int i = 0; i < _total; i++)
            {
                float g = _groundY[i];
                if (float.IsNaN(g)) continue;
                float t = g + _dug[i];
                if (t > top) top = t;
                if (g < low) low = g;
            }
            if (float.IsInfinity(top)) { top = 0f; low = 0f; }
            surfaceTop = top; boxBottom = (low - top) - depth;
            if (top != 0f) for (int i = 0; i < count; i++) pos[i].y -= top;
        }


        /// <summary>
        /// Subsurface strata points (11 Dec 2026, Ceti polish B): dense (about 3x the old even density) from the surface down to 10 m below the
        /// bottom of the lowest detected item (clamped to the scan depth; no items: the upper 10 m), sparse below that down to the scan depth.
        /// Points still respect the budget, so the anomaly silhouettes added before are never displaced.
        /// </summary>
        void Strata()
        {
            float denseEnd = _lowestBottom >= 0f ? _lowestBottom + 10f : 10f;
            denseEnd = Mathf.Min(denseEnd, depth);
            float below = Mathf.Max(0f, depth - denseEnd);
            int denseN = Mathf.Clamp(Mathf.CeilToInt(_strataPer * 3f * denseEnd / Mathf.Max(depth, 0.01f)), 3, 48);
            int sparseN = below > 0.05f ? Mathf.Max(1, Mathf.RoundToInt(_strataPer * 0.35f * below / Mathf.Max(depth, 0.01f))) : 0;
            for (int idx = 0; idx < _total; idx++)
            {
                float gy = _groundY[idx];
                if (float.IsNaN(gy) || _cols[idx].count == 0) continue;
                int i = idx % _side, j = idx / _side;
                float x = (-0.5f + (i + 0.5f) / _side) * footprint, z = (-0.5f + (j + 0.5f) / _side) * footprint;
                var c = _cols[idx];
                uint q = Q(origin + rot * new Vector3(x, gy, z));
                int total = denseN + sparseN;
                for (int k = 0; k < total; k++)
                {
                    if (count >= budget) return;
                    uint hk = q + (uint)k * 2654435761u;
                    float d = k < denseN ? denseEnd * (k + F01(hk)) / denseN
                                         : denseEnd + below * ((k - denseN) + F01(hk)) / sparseN;
                    var m = c.At(d);
                    if (m == LidarMaterial.Air) continue;
                    bool iface = d > 0.08f && c.At(d - 0.12f) != m;
                    float att = Mathf.Exp(-c.AttenuationTo(d) * 0.8f);
                    float a = Mathf.Lerp(0.12f, 0.5f, att) * (iface ? 1.8f : 1f);
                    float jx = (F01(hk ^ 0x9E37u) - 0.5f) * _cell, jz = (F01(hk ^ 0x7F4Au) - 0.5f) * _cell;
                    Add(new Vector3(x + jx, gy - d, z + jz), C(MaterialColor(m), Mathf.Clamp01(a)), iface ? 0.9f : 0.75f);
                }
            }
        }

        float GroundAtLocal(float x, float z)
        {
            int i = Mathf.Clamp(Mathf.FloorToInt((x / footprint + 0.5f) * _side), 0, _side - 1), j = Mathf.Clamp(Mathf.FloorToInt((z / footprint + 0.5f) * _side), 0, _side - 1);
            float g = _groundY[j * _side + i];
            return float.IsNaN(g) ? 0f : g;
        }

        internal Bounds AnomalyBounds => new Bounds(origin - up * (depth * 0.5f),
            Vector3.one * ((footprint * 0.75f + depth) * 2f));

        void Anomalies()
        {
            if (provider == null) return;
            _lowestBottom = -1f;
            provider.EnumerateAnomalies(AnomalyBounds, _anoms);
            var inv = Quaternion.Inverse(rot);
            for (int a = 0; a < _anoms.Count; a++)
            {
                var an = _anoms[a];
                var l = inv * (an.position - origin);
                if (Mathf.Abs(l.x) > footprint * 0.5f || Mathf.Abs(l.z) > footprint * 0.5f) continue;
                float gy = GroundAtLocal(l.x, l.z);
                float topY = l.y + an.size.y * 0.5f;
                float over = gy - topY;
                if (over > depth || l.y - an.size.y * 0.5f > gy + 0.5f) continue;   // too deep, or already above ground
                over = Mathf.Max(0f, over);
                int ci = Mathf.Clamp(Mathf.FloorToInt((l.x / footprint + 0.5f) * _side), 0, _side - 1) + Mathf.Clamp(Mathf.FloorToInt((l.z / footprint + 0.5f) * _side), 0, _side - 1) * _side;
                float att = _cols[ci].AttenuationTo(over);
                float conf = Mathf.Clamp01(an.strength * Mathf.Exp(-att) * Mathf.Lerp(0.75f, 1f, levelFactor));
                if (conf < 0.08f) continue;
                var lrot = inv * an.rotation;
                _lowestBottom = Mathf.Max(_lowestBottom, over + an.size.y);
                returns.Add(new Return { local = l, world = an.position, size = an.size, rotation = lrot, seed = an.seed, depth = over, confidence = conf, across = Mathf.Max(an.size.x, an.size.z), kind = an.kind });
            }
            returns.Sort((p, q) => q.confidence.CompareTo(p.confidence));
        }
    }

    /// <summary>The ~1.2 s teal ground-penetrating sweep: a light curtain crossing the footprint plus its faint outline.</summary>
    public sealed class LidarSweepFx
    {
        readonly Mesh _curtain, _outline;
        readonly Material _mat;
        Vector3 _o, _up; Quaternion _rot; float _foot; bool _on;

        public LidarSweepFx(Material mat)
        {
            _mat = mat;
            var teal = new Color(0.41f, 0.87f, 0.84f);
            Color32 T(float a) { var c = QualitySettings.activeColorSpace == ColorSpace.Linear ? teal.linear : teal; c.a = a; return c; }
            _curtain = new Mesh { name = "LiDAR6 Sweep", hideFlags = HideFlags.HideAndDontSave };
            _curtain.vertices = new[] { new Vector3(-0.5f, -1f, 0f), new Vector3(0.5f, -1f, 0f), new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f), new Vector3(-0.5f, 1f, 0f), new Vector3(0.5f, 1f, 0f) };
            _curtain.colors32 = new[] { T(0f), T(0f), T(0.75f), T(0.75f), T(0f), T(0f) };
            _curtain.SetUVs(0, new List<Vector3> { Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero });
            _curtain.triangles = new[] { 0, 2, 1, 1, 2, 3, 2, 4, 3, 3, 4, 5 };
            _curtain.bounds = new Bounds(Vector3.zero, Vector3.one * 4f);
            _outline = new Mesh { name = "LiDAR6 Footprint", hideFlags = HideFlags.HideAndDontSave };
            _outline.vertices = new[] { new Vector3(-0.5f, 0.04f, -0.5f), new Vector3(0.5f, 0.04f, -0.5f), new Vector3(0.5f, 0.04f, 0.5f), new Vector3(-0.5f, 0.04f, 0.5f) };
            _outline.colors32 = new[] { T(0.5f), T(0.5f), T(0.5f), T(0.5f) };
            _outline.SetUVs(0, new List<Vector3> { Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero });
            _outline.SetIndices(new[] { 0, 1, 1, 2, 2, 3, 3, 0 }, MeshTopology.Lines, 0);
            _outline.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
        }

        public void Begin(Vector3 origin, Vector3 up, Quaternion rot, float footprint) { _o = origin; _up = up; _rot = rot; _foot = footprint; _on = true; }
        public void Hide() => _on = false;

        /// <summary>t: 0..1 across the footprint; above 1 only the outline lingers (processing).</summary>
        public void Tick(float t)
        {
            if (!_on || _mat == null) return;
            var outline = Matrix4x4.TRS(_o, _rot, new Vector3(_foot, 1f, _foot));
            Graphics.DrawMesh(_outline, outline, _mat, 0, null, 0, null, false, false);
            if (t > 1f) return;
            var p = _o + _rot * new Vector3(0f, 0f, Mathf.Lerp(-0.5f, 0.5f, t) * _foot);
            Graphics.DrawMesh(_curtain, Matrix4x4.TRS(p, _rot, new Vector3(_foot, 1.1f, 1f)), _mat, 0, null, 0, null, false, false);
        }

        public void Dispose() { if (_curtain != null) Object.Destroy(_curtain); if (_outline != null) Object.Destroy(_outline); }
    }
}
