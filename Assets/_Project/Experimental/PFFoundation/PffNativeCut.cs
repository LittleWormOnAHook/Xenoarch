// PFFoundation Phase 3 (2026-12-15, worktree only): localized native chunk-collider replacement with an EXACT circular boundary.
// Phase 2 (holelab T9) removed every chunk triangle whose centroid lay inside the footprint, which leaves partial triangles
// sticking into the pit (invisible barrier) or removes ground outside it (unsupported terrain) along the perimeter. Here each
// overlapping SGT chunk MeshCollider gets a copy of its mesh clipped to the circle (same idea as SGT's own hole clipping in
// SgtLandscapeCollider.BuildIndicesJob): triangles fully outside are kept, fully inside dropped, crossing ones are split at the
// circle so only the outside part stays (residual error = chord sagitta, ~1 cm for 1 m triangles on a 12 m circle). Whole chunk
// colliders are never disabled. Cooking runs on worker threads (Physics.BakeMesh job) and the swap happens in one frame.
//
// P1 (2026-12-16, repeated-cut fix): ONE shared authoritative record per landscape (PffNativeCut.Registry, owned by PffSiteManager)
// holds every active cutout and, per SGT collider, the ORIGINAL native mesh plus the single derived mesh we assigned. A derived mesh is
// always rebuilt from the original with the current set of active cutouts that touch it; a previously cut mesh is never cut again.
// Before P1 each site had its own PffNativeCut with a private _done set, so overlapping sites (walker dig spots chain every ~15 m)
// cut each other's output on every NativeGuard pass (" (PFF cut)" x18, > 2,097,152 triangles), and a site's Restore destroyed the
// mesh another site still held as its "original". Per-site PffNativeCut objects remain as thin handles (stats + ownership key).
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Unity.Jobs;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PffNativeCut
    {
        // ---------------------------------------------------------------- per-site handle (stats are attributed to the cutout that caused them)
        public int TrisRemoved, TrisKept, TrisSplit, TrisSubdiv, ExactChunks, Chunks; public double CutMs, BakeWaitMs; public bool Applied;
        public int OverlapMax => _reg != null ? _reg.OverlapMax : 0;
        public readonly string Key; readonly Registry _reg;

        public PffNativeCut(Registry registry, string key) { _reg = registry; Key = key ?? ""; }

        /// <param name="nativeRoot">SGT's "Colliders" root under the landscape (only its children are cut).</param>
        public void Apply(Transform nativeRoot, Vector3 centreW, Vector3 upW, float radius, bool exactLand = false, Unity.Mathematics.double3 centreLand = default)
            => _reg.Apply(this, nativeRoot, centreW, upW, radius, exactLand, centreLand);

        /// <summary>Swapped chunk colliders that are still alive and still carry this cutout.</summary>
        public int Alive() => _reg.Alive(this);

        /// <summary>Removes this cutout from the shared record: every collider it touched is rebuilt from its original mesh with the
        /// remaining active cutouts (or gets its original back). Idempotent.</summary>
        public void Restore() => _reg.Remove(this);

        // ---------------------------------------------------------------- shared authoritative record
        public sealed class Registry
        {
            sealed class RefEq<T> : IEqualityComparer<T> where T : class { public bool Equals(T a, T b) => ReferenceEquals(a, b); public int GetHashCode(T o) => RuntimeHelpers.GetHashCode(o); }
            sealed class Cutout { public PffNativeCut H; public string Key; public int Ord, Ver; public Vector3 CentreW, UpW; public float R; public bool Exact; public Unity.Mathematics.double3 CentreLand; }
            sealed class Rec { public MeshCollider Mc; public Mesh Original, Derived; public bool Empty; public string Sig = ""; public readonly List<int> Ords = new List<int>(); }
            struct Eff { public Cutout K; public Vector3 C, U; public bool Exact; }
            struct Pend { public Rec R; public Mesh M; }

            readonly Dictionary<string, Cutout> _cut = new Dictionary<string, Cutout>();
            readonly List<Cutout> _order = new List<Cutout>(); // registration order = clip order (stable signatures)
            readonly Dictionary<MeshCollider, Rec> _rec = new Dictionary<MeshCollider, Rec>(new RefEq<MeshCollider>());
            readonly Collider[] _over = new Collider[1024]; // C39: was 64 - the voxel patch's own chunk colliders filled it and native chunks were silently skipped
            readonly List<Eff> _eff = new List<Eff>(); readonly List<Pend> _pend = new List<Pend>(); readonly HashSet<MeshCollider> _seen = new HashSet<MeshCollider>(new RefEq<MeshCollider>());
            readonly List<Rec> _tmp = new List<Rec>();
            int _nextOrd = 1; bool _warnedGrowth;
            public int OverlapMax, Derivations, Restores, Contained, KeyDuplicates, OrphansFreed, MaxTris, MaxGrowthPct;

            public int ActiveCutouts => _cut.Count;
            public int Records => _rec.Count;
            public string Summary() { int sw = 0; foreach (var r in _rec.Values) if (r.Derived != null || r.Empty) sw++; return "cutouts " + _cut.Count + ", colliders tracked " + _rec.Count + " (swapped " + sw + "), derivations " + Derivations + ", restores " + Restores + ", contained-dup skipped " + Contained + ", key-dup " + KeyDuplicates + ", max derived tris " + MaxTris + " (" + MaxGrowthPct + "% of original)"; }

            public void Apply(PffNativeCut h, Transform nativeRoot, Vector3 centreW, Vector3 upW, float radius, bool exact, Unity.Mathematics.double3 centreLand)
            {
                var sw = Stopwatch.StartNew(); Sweep();
                if (!_cut.TryGetValue(h.Key, out var k)) { k = new Cutout { H = h, Key = h.Key, Ord = _nextOrd++, Ver = 1 }; _cut.Add(h.Key, k); _order.Add(k); k.CentreW = centreW; k.UpW = upW; k.R = radius; k.Exact = exact; k.CentreLand = centreLand; }
                else
                {
                    if (!ReferenceEquals(k.H, h)) { KeyDuplicates++; k.H = h; } // same site id twice: one cutout, never two
                    bool moved = exact != k.Exact || Mathf.Abs(radius - k.R) > 1e-4f || (exact ? Unity.Mathematics.math.distancesq(centreLand, k.CentreLand) > 1e-6 : (centreW - k.CentreW).sqrMagnitude > 1e-4f);
                    k.CentreW = centreW; k.UpW = upW; if (moved) { k.Ver++; k.R = radius; k.Exact = exact; k.CentreLand = centreLand; }
                }
                h.Applied = true;
                if (nativeRoot == null) { h.CutMs = sw.Elapsed.TotalMilliseconds; h.BakeWaitMs = 0; return; }
                int n = Physics.OverlapSphereNonAlloc(centreW, radius * 1.5f, _over, ~0, QueryTriggerInteraction.Ignore); if (n > OverlapMax) OverlapMax = n;
                _seen.Clear();
                for (int i = 0; i < n; i++) { var mc = _over[i] as MeshCollider; if (mc == null || mc.transform.parent != nativeRoot || !_seen.Add(mc)) continue; Process(mc); }
                h.CutMs = sw.Elapsed.TotalMilliseconds; h.BakeWaitMs = Bake();
            }

            public void Remove(PffNativeCut h)
            {
                h.Applied = false;
                if (!_cut.TryGetValue(h.Key, out var k) || !ReferenceEquals(k.H, h)) return;
                Sweep(); _cut.Remove(h.Key); _order.Remove(k);
                _tmp.Clear(); foreach (var r in _rec.Values) if (r.Ords.Contains(k.Ord)) _tmp.Add(r);
                foreach (var r in _tmp) if (r.Mc != null) Process(r.Mc);
                Bake();
            }

            public int Alive(PffNativeCut h)
            {
                if (!_cut.TryGetValue(h.Key, out var k)) return 0; int a = 0;
                foreach (var r in _rec.Values) if (r.Mc != null && (r.Derived != null || r.Empty) && r.Ords.Contains(k.Ord) && Ours(r, r.Mc.sharedMesh)) a++;
                return a;
            }

            /// <summary>Puts every original native mesh back and frees all derived meshes (manager teardown).</summary>
            public void Clear()
            {
                foreach (var r in _rec.Values)
                {
                    if (r.Mc != null && r.Original != null && Ours(r, r.Mc.sharedMesh)) r.Mc.sharedMesh = r.Original;
                    if (r.Derived != null) Object.Destroy(r.Derived);
                }
                _rec.Clear(); _cut.Clear(); _order.Clear();
            }

            static bool Ours(Rec r, Mesh cur)
            {
                if (r.Empty) return cur == null;
                if (!ReferenceEquals(r.Derived, null)) return cur != null && cur == r.Derived;
                return cur != null && cur == r.Original;
            }

            // Colliders SGT destroyed: SGT DestroyImmediate()s whatever mesh the collider held, so free the other one.
            void Sweep()
            {
                _tmp.Clear(); foreach (var r in _rec.Values) if (r.Mc == null) _tmp.Add(r);
                foreach (var r in _tmp)
                {
                    _rec.Remove(r.Mc);
                    if (r.Derived != null) { Object.Destroy(r.Derived); OrphansFreed++; }                                   // SGT destroyed the original
                    else if ((!ReferenceEquals(r.Derived, null) || r.Empty) && r.Original != null) { Object.Destroy(r.Original); OrphansFreed++; } // SGT destroyed our derived mesh (or none was assigned): original orphaned
                }
            }

            void Process(MeshCollider mc)
            {
                _rec.TryGetValue(mc, out var r); var cur = mc.sharedMesh;
                if (r != null && !Ours(r, cur)) { if (r.Derived != null) Object.Destroy(r.Derived); _rec.Remove(mc); r = null; } // SGT assigned a new native mesh: it is the new original
                if (r == null) { if (cur == null || !cur.isReadable) return; r = new Rec { Mc = mc, Original = cur }; _rec.Add(mc, r); }
                if (r.Original == null) { _rec.Remove(mc); return; }

                // relevant active cutouts, in this collider's frame
                _eff.Clear(); var t = mc.transform; var root = t.parent; var ob = r.Original.bounds;
                bool exactFrame = root != null && root.localPosition == Vector3.zero && root.localRotation == Quaternion.identity && root.localScale == Vector3.one
                    && t.localRotation == Quaternion.identity && t.localScale == Vector3.one && Mathf.Abs(t.lossyScale.x - 1f) < 1e-4f;
                foreach (var k in _order)
                {
                    Vector3 c, u; bool ex = false;
                    // C39: SGT collider chunks sit at localPosition = int3 Origin (exact) with identity rotation/scale under an identity
                    // "Colliders" root, and their vertices are (land-local - Origin). Cut in that exact frame when we can.
                    if (k.Exact && exactFrame)
                    {
                        var o = (Unity.Mathematics.double3)(Unity.Mathematics.float3)t.localPosition;
                        c = (Vector3)(Unity.Mathematics.float3)(k.CentreLand - o); u = (Vector3)(Unity.Mathematics.float3)Unity.Mathematics.math.normalize(k.CentreLand); ex = true;
                    }
                    else { c = t.InverseTransformPoint(k.CentreW); u = t.InverseTransformDirection(k.UpW).normalized; }
                    float reach = k.R * 1.5f + 2f; if (ob.SqrDistance(c) > reach * reach) continue;
                    _eff.Add(new Eff { K = k, C = c, U = u, Exact = ex });
                }
                // duplicate prevention: a cutout whose disc lies inside another active disc adds nothing (equal discs: the older one wins)
                for (int i = _eff.Count - 1; i >= 0; i--)
                {
                    var a = _eff[i]; bool redundant = false;
                    for (int j = 0; j < _eff.Count && !redundant; j++)
                    {
                        if (j == i) continue; var b = _eff[j]; var g = a.C - b.C; g -= b.U * Vector3.Dot(g, b.U); float d = g.magnitude;
                        bool equal = d < 1e-3f && Mathf.Abs(a.K.R - b.K.R) < 1e-3f;
                        if (equal ? b.K.Ord < a.K.Ord : d + a.K.R <= b.K.R + 1e-3f) redundant = true;
                    }
                    if (redundant) { _eff.RemoveAt(i); Contained++; }
                }
                var sb = new System.Text.StringBuilder(); foreach (var e in _eff) sb.Append(e.K.Ord).Append(':').Append(e.K.Ver).Append(';');
                string sig = sb.ToString();
                if (sig == r.Sig) return; // unchanged set of cutouts and this collider still holds our mesh: nothing to do (idempotent)
                r.Sig = sig; r.Ords.Clear(); foreach (var e in _eff) r.Ords.Add(e.K.Ord);

                if (_eff.Count == 0) { SetOriginal(r); _rec.Remove(mc); return; }

                // derive from the ORIGINAL native mesh, never from a previously cut one
                var v = new List<Vector3>(r.Original.vertices); var src = new List<int>(r.Original.triangles); var dst = new List<int>(src.Count); bool changed = false;
                foreach (var e in _eff)
                {
                    if (e.Exact) e.K.H.ExactChunks++;
                    dst.Clear(); if (Clip(v, src, dst, e.C, e.U, e.K.R, e.K.H)) { changed = true; e.K.H.Chunks++; }
                    var sw = src; src = dst; dst = sw; // clip result feeds the next cutout
                    if (src.Count == 0) break;
                }
                if (!changed) { SetOriginal(r); return; }
                Derivations++;
                int origTris = Mathf.Max(1, r.Original.triangles.Length / 3), tris = src.Count / 3;
                if (tris > MaxTris) MaxTris = tris; int pct = (int)(100L * tris / origTris); if (pct > MaxGrowthPct) MaxGrowthPct = pct;
                if (!_warnedGrowth && tris > origTris * 16 + 100000) { _warnedGrowth = true; UnityEngine.Debug.LogWarning("[PFF native cut] derived collider " + r.Original.name + " has " + tris + " triangles from " + origTris + " (" + _eff.Count + " cutouts)"); }
                if (src.Count == 0) { _pend.Add(new Pend { R = r, M = null }); return; } // chunk fully inside the hole(s): no collision mesh (no empty-mesh bake warning)
                var cut = new Mesh { name = r.Original.name + " (PFF cut)" }; // one suffix: always derived from the original
                if (v.Count > 65535) cut.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                cut.SetVertices(v); cut.SetTriangles(src, 0); _pend.Add(new Pend { R = r, M = cut });
            }

            void SetOriginal(Rec r)
            {
                if (r.Mc != null && (r.Derived != null || r.Empty)) { r.Mc.sharedMesh = r.Original; Restores++; }
                if (r.Derived != null) Object.Destroy(r.Derived);
                r.Derived = null; r.Empty = false;
            }

            struct BakeJob : IJobParallelFor { [Unity.Collections.ReadOnly] public Unity.Collections.NativeArray<EntityId> Ids; public void Execute(int i) { Physics.BakeMesh(Ids[i], false); } }

            double Bake()
            {
                if (_pend.Count == 0) return 0; var sw = Stopwatch.StartNew();
                int nb = 0; foreach (var p in _pend) if (p.M != null) nb++;
                if (nb > 0)
                {
                    var ids = new Unity.Collections.NativeArray<EntityId>(nb, Unity.Collections.Allocator.TempJob); int q = 0;
                    foreach (var p in _pend) if (p.M != null) ids[q++] = p.M.GetEntityId();
                    new BakeJob { Ids = ids }.Schedule(nb, 1).Complete(); // parallel cooking on workers; main thread waits only for the slowest chunk
                    ids.Dispose();
                }
                foreach (var p in _pend) // swap in one frame; the previous derived mesh (ours only) is freed after the swap
                {
                    var r = p.R; var old = r.Derived;
                    if (r.Mc == null) { if (p.M != null) Object.Destroy(p.M); continue; }
                    r.Mc.sharedMesh = p.M; r.Derived = p.M; r.Empty = p.M == null;
                    if (old != null && old != p.M) Object.Destroy(old);
                }
                _pend.Clear(); return sw.Elapsed.TotalMilliseconds;
            }
        }

        // C39: a triangle whose three vertices are all outside the circle can still cross it (a long edge's chord dips inside:
        // on coarse SGT collider chunks, ~10 m edges reach r 10.7 on a 12 m hole). Such triangles are subdivided (4-way, in their
        // own plane, so the surface is unchanged) until every piece is either clear of the disc or has a vertex inside it.
        static bool Clip(List<Vector3> v, List<int> idx, List<int> keep, Vector3 c, Vector3 u, float radius, PffNativeCut st)
        {
            bool changed = false;
            void Tri(int a, int b, int d, int depth)
            {
                bool ia = In(v[a], c, u, radius), ib = In(v[b], c, u, radius), id = In(v[d], c, u, radius);
                int cnt = (ia ? 1 : 0) + (ib ? 1 : 0) + (id ? 1 : 0);
                if (cnt == 0)
                {
                    if (depth < 6 && (EdgeIn(v[a], v[b], c, u, radius) || EdgeIn(v[b], v[d], c, u, radius) || EdgeIn(v[d], v[a], c, u, radius)))
                    {
                        changed = true; st.TrisSubdiv++;
                        int ab = v.Count; v.Add((v[a] + v[b]) * 0.5f); int bd = v.Count; v.Add((v[b] + v[d]) * 0.5f); int da = v.Count; v.Add((v[d] + v[a]) * 0.5f);
                        Tri(a, ab, da, depth + 1); Tri(ab, b, bd, depth + 1); Tri(da, bd, d, depth + 1); Tri(ab, bd, da, depth + 1);
                        return;
                    }
                    keep.Add(a); keep.Add(b); keep.Add(d); st.TrisKept++; return;
                }
                changed = true;
                if (cnt == 3) { st.TrisRemoved++; return; }
                st.TrisSplit++;
                // rotate so the odd vertex is first, preserving winding
                int p0 = a, p1 = b, p2 = d;
                if (cnt == 1) { if (ib) { p0 = b; p1 = d; p2 = a; } else if (id) { p0 = d; p1 = a; p2 = b; } }
                else { if (!ib) { p0 = b; p1 = d; p2 = a; } else if (!id) { p0 = d; p1 = a; p2 = b; } }
                Vector3 P0 = v[p0], P1 = v[p1], P2 = v[p2];
                // C40: Cross() takes (inside, outside). When p0 is the OUTSIDE vertex (cnt == 2) the old call passed it as "inside",
                // the far root clamped to the inside vertex, and the kept triangle p0-q1-q2 was the whole original triangle.
                int q1 = v.Count; v.Add(cnt == 1 ? Cross(P0, P1, c, u, radius) : Cross(P1, P0, c, u, radius));
                int q2 = v.Count; v.Add(cnt == 1 ? Cross(P0, P2, c, u, radius) : Cross(P2, P0, c, u, radius));
                if (cnt == 1) { keep.Add(q1); keep.Add(p1); keep.Add(p2); keep.Add(q1); keep.Add(p2); keep.Add(q2); } // p0 inside: keep the quad q1-p1-p2-q2
                else { keep.Add(p0); keep.Add(q1); keep.Add(q2); } // p0 outside: keep triangle p0-q1-q2
            }
            for (int i = 0; i + 2 < idx.Count; i += 3) Tri(idx[i], idx[i + 1], idx[i + 2], 0);
            return changed;
        }

        static bool In(Vector3 p, Vector3 c, Vector3 u, float r) { var g = p - c; g -= u * Vector3.Dot(g, u); return g.sqrMagnitude < r * r; }

        // C39: does segment p-q (projected on the tangent plane) come within r of the centre?
        static bool EdgeIn(Vector3 p, Vector3 q, Vector3 c, Vector3 u, float r)
        {
            Vector3 a = p - c; a -= u * Vector3.Dot(a, u); Vector3 d = q - p; d -= u * Vector3.Dot(d, u);
            float dd = Vector3.Dot(d, d); float t = dd > 1e-12f ? Mathf.Clamp01(-Vector3.Dot(a, d) / dd) : 0f;
            return (a + d * t).sqrMagnitude < r * r;
        }

        static Vector3 Cross(Vector3 inside, Vector3 outside, Vector3 c, Vector3 u, float r)
        {
            // solve |proj(inside + t (outside - inside) - c)| = r for t in [0,1] (projection onto the tangent plane)
            Vector3 a = inside - c; a -= u * Vector3.Dot(a, u); Vector3 d = outside - inside; d -= u * Vector3.Dot(d, u);
            float A = Vector3.Dot(d, d), B = 2f * Vector3.Dot(a, d), C = Vector3.Dot(a, a) - r * r;
            float disc = B * B - 4f * A * C; float t = A > 1e-12f && disc >= 0f ? (-B + Mathf.Sqrt(disc)) / (2f * A) : 0.5f;
            return Vector3.Lerp(inside, outside, Mathf.Clamp01(t));
        }

        /// <summary>C40 diagnostic (read-only): exact land-local audit of SGT collider chunks around a hole. Counts triangles that still
        /// reach inside radius - tol (vertex or edge closest approach, tangent plane at the centre), and reports the smallest such r.</summary>
        public static string ExactAudit(Transform nativeRoot, Unity.Mathematics.double3 centreLand, float radius, float tol = 0.05f)
        {
            if (nativeRoot == null) return "no native root";
            var u = Unity.Mathematics.math.normalize(centreLand); int chunks = 0, near = 0, inside = 0, cutMeshes = 0, nonId = 0; double minR = 1e9; string worst = "";
            for (int k = 0; k < nativeRoot.childCount; k++)
            {
                var t = nativeRoot.GetChild(k); var mc = t.GetComponent<MeshCollider>(); if (mc == null || !mc.enabled || mc.sharedMesh == null) continue;
                if (t.localRotation != Quaternion.identity || t.localScale != Vector3.one) { nonId++; continue; }
                var o = (Unity.Mathematics.double3)(Unity.Mathematics.float3)t.localPosition; var co = centreLand - o;
                if (Unity.Mathematics.math.length(co) > radius * 3 + 2000) continue; // chunk origins can be far from their vertices; coarse reject only
                var m = mc.sharedMesh; var v = m.vertices; var idx = m.triangles; bool any = false;
                for (int i = 0; i < idx.Length; i += 3)
                {
                    double r = 1e9;
                    for (int e = 0; e < 3; e++)
                    {
                        var p = (Unity.Mathematics.double3)(Unity.Mathematics.float3)v[idx[i + e]] - co; var q = (Unity.Mathematics.double3)(Unity.Mathematics.float3)v[idx[i + (e + 1) % 3]] - co;
                        p -= u * Unity.Mathematics.math.dot(p, u); q -= u * Unity.Mathematics.math.dot(q, u);
                        var d = q - p; double dd = Unity.Mathematics.math.dot(d, d); double s = dd > 1e-12 ? Unity.Mathematics.math.clamp(-Unity.Mathematics.math.dot(p, d) / dd, 0, 1) : 0;
                        r = System.Math.Min(r, Unity.Mathematics.math.length(p + d * s));
                    }
                    if (r < radius + 2) { any = true; near++; }
                    if (r < radius - tol) { inside++; if (r < minR) { minR = r; worst = t.name + "/" + m.name; } }
                }
                if (any) { chunks++; if (m.name.Contains("PFF cut")) cutMeshes++; }
            }
            return "chunks near " + chunks + " (cut meshes " + cutMeshes + ", non-identity skipped " + nonId + ") tris near " + near + " | tris reaching inside r-" + tol.ToString("0.00") + ": " + inside + (inside > 0 ? " min r " + minR.ToString("0.00") + " (" + worst + ")" : "");
        }
    }
}
