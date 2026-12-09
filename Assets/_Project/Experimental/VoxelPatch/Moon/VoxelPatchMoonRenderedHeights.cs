using System.Collections.Generic;
using DMI.Xenoarch.Integrations.PlanetForge;
using SpaceGraphicsToolkit.Landscape;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// Pit edges "match" (Anthony, 9 Dec 2026): replaces authoritative surface radii with the radii the moon is actually DRAWN at, so a
    /// dig site's undug voxel ground lies exactly on the visible moon. See <see cref="VoxelPatchRenderedSurface"/> for why they differ
    /// (SGT draws the height function sampled every ~1.5 m and linearly joined; the site samples it every 0.25 m).
    /// <para>Reads SGT's public visual list (shown triangles only, Batch != null) and its static vertex layout; nothing in SGT is changed.
    /// A direction with no shown triangle over it keeps its authoritative radius (counted as a fallback).</para>
    /// </summary>
    public static class VoxelPatchMoonRenderedHeights
    {
        public struct Stats
        {
            public int samples, rendered, fallback, candidates, used, minDepth, maxDepth;
            public double maxAbs, meanAbs, maxUp, maxDown;   // rendered - authoritative, landscape-local units
            public string note;
            public override string ToString() =>
                $"{rendered}/{samples} samples on the drawn moon ({fallback} kept authoritative{(string.IsNullOrEmpty(note) ? "" : ", " + note)}), " +
                $"{used} of {candidates} nearby SGT triangles, depth {minDepth}-{maxDepth}, drawn - authoritative: max |{maxAbs:0.000}| " +
                $"mean |{meanAbs:0.000}| (up {maxUp:0.000}, down {maxDown:0.000})";
        }

        static VoxelPatchRenderedSurface _layout;

        sealed class Tri
        {
            public double3 a, b, c;
            public int depth;
            public double3[] dirs;
            public double[] radii;
            public bool sampled, failed;
        }

        /// <summary>Layout from SGT's static tables, or null before SGT has generated them.</summary>
        public static VoxelPatchRenderedSurface Layout()
        {
            if (_layout != null) return _layout;
            if (!SgtLandscape.VERTEX_WEIGHTS.IsCreated || !SgtLandscape.VERTEX_INDICES.IsCreated) return null;
            var w = new double3[SgtLandscape.VERTEX_WEIGHTS.Length];
            for (int i = 0; i < w.Length; i++) w[i] = SgtLandscape.VERTEX_WEIGHTS[i];
            var idx = new int[SgtLandscape.VERTEX_INDICES.Length];
            for (int i = 0; i < idx.Length; i++) idx[i] = SgtLandscape.VERTEX_INDICES[i];
            _layout = new VoxelPatchRenderedSurface(w, idx);
            return _layout;
        }

        /// <summary>
        /// <paramref name="dirs"/>: landscape-local unit directions; <paramref name="radii"/>: their authoritative radii (landscape-local),
        /// replaced in place by the drawn radii where a shown triangle covers them. <paramref name="footprintRadius"/>: landscape-local
        /// distance from <paramref name="centreDir"/> that covers every direction (used to pick nearby triangles).
        /// </summary>
        public static Stats Resolve(SgtSphereLandscape land, SgtPlanetHeightSource heights, double3 centreDir, double footprintRadius,
            NativeArray<double3> dirs, NativeArray<double> radii, double maxCorrection = 5.0)
        {
            var st = new Stats { samples = dirs.Length, minDepth = int.MaxValue, maxDepth = int.MinValue, maxUp = 0, maxDown = 0 };
            var layout = Layout();
            if (land == null || heights == null || layout == null || land.visuals == null)
            {
                st.fallback = st.samples; st.note = layout == null ? "SGT vertex tables not ready" : "no landscape";
                st.minDepth = st.maxDepth = 0;
                return st;
            }
            double R = math.max(1.0, land.Radius);
            double ang = footprintRadius / R * 1.5 + 1e-6;
            var tris = new List<Tri>(64);
            foreach (var kv in land.visuals)
            {
                var v = kv.Value;
                if (v == null || v.Batch == null) continue;
                double3 a = math.normalize((double3)v.PositionA), b = math.normalize((double3)v.PositionB), c = math.normalize((double3)v.PositionC);
                var mid = math.normalize(a + b + c);
                double cr = math.min(math.dot(mid, a), math.min(math.dot(mid, b), math.dot(mid, c)));
                double triAng = math.acos(math.clamp(cr, -1.0, 1.0));
                double d = math.acos(math.clamp(math.dot(mid, centreDir), -1.0, 1.0));
                if (d > triAng + ang) continue;
                tris.Add(new Tri { a = (double3)v.PositionA, b = (double3)v.PositionB, c = (double3)v.PositionC, depth = v.Depth });
            }
            st.candidates = tris.Count;
            tris.Sort((x, y) => y.depth.CompareTo(x.depth));   // deepest first, in case two shown triangles overlap during a LOD change
            int nv = layout.VertexCount;
            double sumAbs = 0;
            Tri last = null;
            for (int i = 0; i < dirs.Length; i++)
            {
                var d = dirs[i];
                Tri hit = null;
                if (last != null && VoxelPatchRenderedSurface.Contains(last.a, last.b, last.c, d))
                {
                    hit = last;
                    // A deeper triangle could still overlap it (only during LOD changes): check the deeper ones only.
                    for (int t = 0; t < tris.Count && tris[t].depth > last.depth; t++)
                        if (VoxelPatchRenderedSurface.Contains(tris[t].a, tris[t].b, tris[t].c, d)) { hit = tris[t]; break; }
                }
                else
                {
                    for (int t = 0; t < tris.Count; t++)
                        if (VoxelPatchRenderedSurface.Contains(tris[t].a, tris[t].b, tris[t].c, d)) { hit = tris[t]; break; }
                }
                if (hit == null) { st.fallback++; continue; }
                last = hit;
                if (!hit.sampled) Sample(hit, layout, heights, nv);
                if (hit.failed) { st.fallback++; continue; }
                double r = layout.RenderedRadius(hit.a, hit.b, hit.c, hit.dirs, hit.radii, d);
                double delta = r - radii[i];
                if (double.IsNaN(r) || math.abs(delta) > maxCorrection) { st.fallback++; continue; }
                radii[i] = r;
                st.rendered++;
                sumAbs += math.abs(delta);
                st.maxAbs = math.max(st.maxAbs, math.abs(delta));
                st.maxUp = math.max(st.maxUp, delta);
                st.maxDown = math.min(st.maxDown, delta);
                st.minDepth = math.min(st.minDepth, hit.depth);
                st.maxDepth = math.max(st.maxDepth, hit.depth);
            }
            foreach (var t in tris) if (t.sampled) st.used++;
            st.meanAbs = st.rendered > 0 ? sumAbs / st.rendered : 0;
            if (st.rendered == 0) { st.minDepth = st.maxDepth = 0; }
            return st;
        }

        /// <summary>
        /// LOD hold (9 Dec 2026): depth of the deepest shown SGT triangle over each probe direction (landscape-local unit vectors), for the
        /// settle test before seeding. <paramref name="hash"/> changes whenever any probe's covering depth changes. Reads SGT's public visual
        /// list only; nothing in SGT is changed.
        /// </summary>
        public static void DepthOver(SgtSphereLandscape land, double3 centreDir, double footprintRadius, double3[] probes,
            out int minDepth, out int maxDepth, out int uncovered, out int hash, out int shownTriangles)
        {
            minDepth = int.MaxValue; maxDepth = int.MinValue; uncovered = 0; hash = 17; shownTriangles = 0;
            if (land == null || land.visuals == null || probes == null) { uncovered = probes != null ? probes.Length : 0; minDepth = maxDepth = 0; return; }
            double R = math.max(1.0, land.Radius);
            double ang = footprintRadius / R * 1.5 + 1e-6;
            var tris = new List<Tri>(64);
            foreach (var kv in land.visuals)
            {
                var v = kv.Value;
                if (v == null || v.Batch == null) continue;
                shownTriangles++;
                double3 a = math.normalize((double3)v.PositionA), b = math.normalize((double3)v.PositionB), c = math.normalize((double3)v.PositionC);
                var mid = math.normalize(a + b + c);
                double cr = math.min(math.dot(mid, a), math.min(math.dot(mid, b), math.dot(mid, c)));
                double triAng = math.acos(math.clamp(cr, -1.0, 1.0));
                double d = math.acos(math.clamp(math.dot(mid, centreDir), -1.0, 1.0));
                if (d > triAng + ang) continue;
                tris.Add(new Tri { a = (double3)v.PositionA, b = (double3)v.PositionB, c = (double3)v.PositionC, depth = v.Depth });
            }
            tris.Sort((x, y) => y.depth.CompareTo(x.depth));
            for (int i = 0; i < probes.Length; i++)
            {
                int dep = -1;
                for (int t = 0; t < tris.Count; t++)
                    if (VoxelPatchRenderedSurface.Contains(tris[t].a, tris[t].b, tris[t].c, probes[i])) { dep = tris[t].depth; break; }
                hash = hash * 31 + dep + 1;
                if (dep < 0) { uncovered++; continue; }
                minDepth = math.min(minDepth, dep); maxDepth = math.max(maxDepth, dep);
            }
            if (minDepth == int.MaxValue) minDepth = maxDepth = 0;
        }

        static void Sample(Tri t, VoxelPatchRenderedSurface layout, SgtPlanetHeightSource heights, int nv)
        {
            t.sampled = true;
            t.dirs = new double3[nv];
            t.radii = new double[nv];
            layout.VertexDirections(t.a, t.b, t.c, t.dirs);
            var nd = new NativeArray<double3>(nv, Allocator.TempJob);
            var nr = new NativeArray<double>(nv, Allocator.TempJob);
            try
            {
                for (int i = 0; i < nv; i++) nd[i] = t.dirs[i];
                if (!heights.SampleSurfaceRadii(nd, nr)) { t.failed = true; return; }
                for (int i = 0; i < nv; i++) t.radii[i] = nr[i];
            }
            finally { nd.Dispose(); nr.Dispose(); }
        }
    }
}
