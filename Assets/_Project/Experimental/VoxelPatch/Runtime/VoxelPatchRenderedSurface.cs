using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Pit edges "match" half (Anthony, 9 Dec 2026): the exact height a level-of-detail terrain triangle RENDERS at a direction.
    /// <para>SGT draws each landscape triangle (corners A, B, C in the planet frame) as one fixed vertex layout: vertex i sits on the ray
    /// through A*w.x + B*w.y + C*w.z (w = its barycentric weights) at the authoritative surface radius for that direction, and the vertices
    /// are joined by a fixed triangle list. Between vertices the surface is flat, so the drawn ground is NOT the height function: it is
    /// that function sampled every ~1.5 m (finest LOD on Tony's Moon) and linearly interpolated. Dig sites sampled straight from the
    /// height function every 0.25 m therefore sit above the drawn moon on bumps and below it in hollows. This class finds the drawn
    /// sub-triangle under a direction and intersects the ray with it.</para>
    /// <para>Plain maths only (no SGT types) so the edit-mode regression can check it against a brute-force mesh ray cast.</para>
    /// </summary>
    public sealed class VoxelPatchRenderedSurface
    {
        const int Bins = 16;
        readonly double3[] _w;
        readonly int[] _tri;
        readonly double2[] _uv;      // (w.y, w.z): the layout's own 2D frame (B along x, C along y)
        readonly List<int>[] _bins;

        public int VertexCount => _w.Length;
        public int TriangleCount => _tri.Length / 3;

        public VoxelPatchRenderedSurface(double3[] weights, int[] indices)
        {
            if (weights == null || indices == null || indices.Length % 3 != 0) throw new ArgumentException("bad layout");
            _w = (double3[])weights.Clone();
            _tri = (int[])indices.Clone();
            _uv = new double2[_w.Length];
            for (int i = 0; i < _w.Length; i++)
            {
                double s = _w[i].x + _w[i].y + _w[i].z;
                _uv[i] = new double2(_w[i].y / s, _w[i].z / s);
            }
            _bins = new List<int>[Bins * Bins];
            for (int i = 0; i < _bins.Length; i++) _bins[i] = new List<int>(8);
            for (int t = 0; t < _tri.Length / 3; t++)
            {
                double2 a = _uv[_tri[t * 3]], b = _uv[_tri[t * 3 + 1]], c = _uv[_tri[t * 3 + 2]];
                double2 mn = math.min(a, math.min(b, c)) - 1e-9, mx = math.max(a, math.max(b, c)) + 1e-9;
                int x0 = math.clamp((int)math.floor(mn.x * Bins), 0, Bins - 1), x1 = math.clamp((int)math.floor(mx.x * Bins), 0, Bins - 1);
                int y0 = math.clamp((int)math.floor(mn.y * Bins), 0, Bins - 1), y1 = math.clamp((int)math.floor(mx.y * Bins), 0, Bins - 1);
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) _bins[y * Bins + x].Add(t);
            }
        }

        /// <summary>Unit directions of the layout's vertices for the triangle (a, b, c), double precision (same formula as SGT's TriangleJob).</summary>
        public void VertexDirections(double3 a, double3 b, double3 c, double3[] outDirs)
        {
            for (int i = 0; i < _w.Length; i++) outDirs[i] = math.normalize(a * _w[i].x + b * _w[i].y + c * _w[i].z);
        }

        /// <summary>Barycentric (u for a, v for b, w for c) of the ray d's hit on the plane through a, b, c; false if parallel or behind.</summary>
        public static bool PlaneBary(double3 a, double3 b, double3 c, double3 d, out double3 bary)
        {
            bary = default;
            var n = math.cross(b - a, c - a);
            double den = math.dot(n, d);
            if (math.abs(den) < 1e-300) return false;
            double t = math.dot(n, a) / den;
            if (!(t > 0)) return false;
            var p = d * t;
            var v0 = b - a; var v1 = c - a; var v2 = p - a;
            double d00 = math.dot(v0, v0), d01 = math.dot(v0, v1), d11 = math.dot(v1, v1), d20 = math.dot(v2, v0), d21 = math.dot(v2, v1);
            double den2 = d00 * d11 - d01 * d01;
            if (math.abs(den2) < 1e-300) return false;
            double v = (d11 * d20 - d01 * d21) / den2, w = (d00 * d21 - d01 * d20) / den2;
            bary = new double3(1.0 - v - w, v, w);
            return true;
        }

        /// <summary>True if direction d passes through the triangle (a, b, c) (with a tiny tolerance for shared edges).</summary>
        public static bool Contains(double3 a, double3 b, double3 c, double3 d, double eps = 1e-9) =>
            PlaneBary(a, b, c, d, out var k) && k.x >= -eps && k.y >= -eps && k.z >= -eps;

        /// <summary>
        /// Drawn surface radius along unit direction <paramref name="d"/> for the triangle (a, b, c) whose layout vertices have directions
        /// <paramref name="dirs"/> and surface radii <paramref name="radii"/>. NaN if d is outside the triangle.
        /// </summary>
        public double RenderedRadius(double3 a, double3 b, double3 c, double3[] dirs, double[] radii, double3 d)
        {
            if (!PlaneBary(a, b, c, d, out var k) || k.x < -1e-7 || k.y < -1e-7 || k.z < -1e-7) return double.NaN;
            var q = new double2(k.y, k.z);
            int bx = math.clamp((int)math.floor(q.x * Bins), 0, Bins - 1), by = math.clamp((int)math.floor(q.y * Bins), 0, Bins - 1);
            int best = FindIn(_bins[by * Bins + bx], q, out double bestScore);
            if (best < 0 || bestScore < -1e-9)
            {
                // Rounding at a bin or kite boundary: take the best triangle over the whole layout.
                int all = -1; double allScore = double.NegativeInfinity;
                for (int t = 0; t < _tri.Length / 3; t++) { double sc = Score(t, q); if (sc > allScore) { allScore = sc; all = t; } }
                best = all;
            }
            if (best < 0) return double.NaN;
            int i0 = _tri[best * 3], i1 = _tri[best * 3 + 1], i2 = _tri[best * 3 + 2];
            var p0 = dirs[i0] * radii[i0]; var p1 = dirs[i1] * radii[i1]; var p2 = dirs[i2] * radii[i2];
            var n = math.cross(p1 - p0, p2 - p0);
            double den = math.dot(n, d);
            if (math.abs(den) < 1e-300) return double.NaN;
            return math.dot(n, p0) / den;
        }

        int FindIn(List<int> list, double2 q, out double bestScore)
        {
            int best = -1; bestScore = double.NegativeInfinity;
            for (int i = 0; i < list.Count; i++)
            {
                double sc = Score(list[i], q);
                if (sc > bestScore) { bestScore = sc; best = list[i]; }
                if (sc >= 0) break;
            }
            return best;
        }

        /// <summary>Smallest 2D barycentric of q in layout triangle t (&gt;= 0 inside).</summary>
        double Score(int t, double2 q)
        {
            double2 a = _uv[_tri[t * 3]], b = _uv[_tri[t * 3 + 1]], c = _uv[_tri[t * 3 + 2]];
            double2 v0 = b - a, v1 = c - a, v2 = q - a;
            double den = v0.x * v1.y - v1.x * v0.y;
            if (math.abs(den) < 1e-300) return double.NegativeInfinity;
            double v = (v2.x * v1.y - v1.x * v2.y) / den, w = (v0.x * v2.y - v2.x * v0.y) / den;
            return math.min(1.0 - v - w, math.min(v, w));
        }
    }
}
