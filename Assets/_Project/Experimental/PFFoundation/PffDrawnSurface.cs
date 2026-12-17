// PFFoundation Phase 3 C35 (2026-12-15, worktree only): the ground SGT actually DRAWS, in double precision.
// Same idea as the original hybrid's VoxelPatchMoonRenderedHeights (Anthony, 9 Dec 2026): SGT draws each landscape triangle as a fixed
// vertex layout (VoxelPatchRenderedSurface) whose vertices sit on the height function and are joined by flat faces (~1.5 m apart at
// the finest depth), so the drawn ground is not the height function. Difference to the moon version: on a 5,000 km planet the float3
// corners in SGT's visual list are only good to ~0.3 m, so the exact double triangles are read from SGT's own leaf list (protected
// field "triangles", read by reflection, never written) and kept only when SGT currently shows them (visual with a batch).
using System.Collections.Generic;
using System.Reflection;
using DMI.Xenoarch.Experimental.VoxelPatch;
using DMI.Xenoarch.Experimental.VoxelPatch.Moon;
using DMI.Xenoarch.Integrations.PlanetForge;
using SpaceGraphicsToolkit.Landscape;
using Unity.Collections;
using Unity.Mathematics;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public static class PffDrawnSurface
    {
        public sealed class Leaf { public double3 a, b, c; public int depth; public double3[] dirs; public double[] radii; public bool sampled, failed; }

        public struct Stats
        {
            public int samples, drawn, fallback, leaves, minDepth, maxDepth, lodMax, depthHash; public double maxAbs, meanAbs; public string note;
            public override string ToString() => drawn + "/" + samples + " on drawn leaves (" + fallback + " fallback" + (string.IsNullOrEmpty(note) ? "" : ", " + note) + "), " + leaves + " leaves, depth " + minDepth + "-" + maxDepth + " (lod max " + lodMax + "), drawn - authoritative max |" + maxAbs.ToString("0.000") + "| mean |" + meanAbs.ToString("0.000") + "|";
        }

        static FieldInfo _triangles;

        /// <summary>Shown leaf triangles (exact doubles) within <paramref name="footprintLocal"/> (landscape-local) of centreDir, deepest first.</summary>
        public static List<Leaf> Leaves(SgtSphereLandscape land, double3 centreDir, double footprintLocal, out string note)
        {
            note = null; var res = new List<Leaf>(64);
            if (land == null || land.visuals == null) { note = "no landscape"; return res; }
            if (_triangles == null) _triangles = typeof(SgtLandscape).GetField("triangles", BindingFlags.NonPublic | BindingFlags.Instance);
            if (_triangles == null) { note = "SGT triangles field not found"; return res; }
            var boxed = _triangles.GetValue(land); if (!(boxed is NativeList<SgtLandscape.Triangle> list) || !list.IsCreated) { note = "SGT triangles not created"; return res; }
            double R = math.max(1.0, land.Radius), ang = footprintLocal / R * 1.5 + 1e-6;
            for (int i = 0; i < list.Length; i++)
            {
                var t = list[i]; if (t.Split) continue;
                if (!land.visuals.TryGetValue(t.Hash, out var v) || v == null || v.Batch == null) continue;
                double3 a = math.normalize(t.PositionA), b = math.normalize(t.PositionB), c = math.normalize(t.PositionC), mid = math.normalize(a + b + c);
                double cr = math.min(math.dot(mid, a), math.min(math.dot(mid, b), math.dot(mid, c)));
                if (math.acos(math.clamp(math.dot(mid, centreDir), -1.0, 1.0)) > math.acos(math.clamp(cr, -1.0, 1.0)) + ang) continue;
                res.Add(new Leaf { a = t.PositionA, b = t.PositionB, c = t.PositionC, depth = t.Depth });
            }
            res.Sort((x, y) => y.depth.CompareTo(x.depth));
            return res;
        }

        /// <summary>radii: authoritative radii in, drawn radii out (unchanged where no shown leaf covers the direction). depthOut optional.</summary>
        public static Stats Resolve(SgtSphereLandscape land, SgtPlanetHeightSource heights, double3 centreDir, double footprintLocal, double3[] dirs, double[] radii, int[] depthOut = null, double maxCorrection = 3.0)
        {
            var st = new Stats { samples = dirs.Length, minDepth = int.MaxValue, maxDepth = int.MinValue };
            st.lodMax = land != null ? land.CalculateLodDepth(land.MinimumTriangleSize) : 0;
            var layout = VoxelPatchMoonRenderedHeights.Layout();
            if (layout == null || heights == null) { st.fallback = st.samples; st.note = layout == null ? "SGT vertex tables not ready" : "no height source"; st.minDepth = st.maxDepth = 0; return st; }
            var leaves = Leaves(land, centreDir, footprintLocal, out st.note); st.leaves = leaves.Count;
            int nv = layout.VertexCount; double sum = 0; Leaf last = null; int hash = 17;
            for (int i = 0; i < dirs.Length; i++)
            {
                var d = dirs[i]; Leaf hit = null;
                if (last != null && VoxelPatchRenderedSurface.Contains(last.a, last.b, last.c, d)) hit = last;
                else for (int t = 0; t < leaves.Count; t++) if (VoxelPatchRenderedSurface.Contains(leaves[t].a, leaves[t].b, leaves[t].c, d)) { hit = leaves[t]; break; }
                if (depthOut != null) depthOut[i] = hit != null ? hit.depth : -1;
                hash = hash * 31 + (hit != null ? hit.depth + 1 : 0);
                if (hit == null) { st.fallback++; continue; }
                last = hit;
                if (!hit.sampled) Sample(hit, layout, heights, nv);
                if (hit.failed) { st.fallback++; continue; }
                double r = layout.RenderedRadius(hit.a, hit.b, hit.c, hit.dirs, hit.radii, d), delta = r - radii[i];
                if (double.IsNaN(r) || math.abs(delta) > maxCorrection) { st.fallback++; continue; }
                radii[i] = r; st.drawn++; sum += math.abs(delta); st.maxAbs = math.max(st.maxAbs, math.abs(delta));
                st.minDepth = math.min(st.minDepth, hit.depth); st.maxDepth = math.max(st.maxDepth, hit.depth);
            }
            st.meanAbs = st.drawn > 0 ? sum / st.drawn : 0; st.depthHash = hash; if (st.drawn == 0) st.minDepth = st.maxDepth = 0;
            return st;
        }

        static void Sample(Leaf t, VoxelPatchRenderedSurface layout, SgtPlanetHeightSource heights, int nv)
        {
            t.sampled = true; t.dirs = new double3[nv]; t.radii = new double[nv];
            layout.VertexDirections(t.a, t.b, t.c, t.dirs);
            var nd = new NativeArray<double3>(nv, Allocator.TempJob); var nr = new NativeArray<double>(nv, Allocator.TempJob);
            try { for (int i = 0; i < nv; i++) nd[i] = t.dirs[i]; if (!heights.SampleSurfaceRadii(nd, nr)) { t.failed = true; return; } for (int i = 0; i < nv; i++) t.radii[i] = nr[i]; }
            finally { nd.Dispose(); nr.Dispose(); }
        }
    }
}
