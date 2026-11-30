using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.World
{
    /// <summary>
    /// Procedural ice meshes shared by <see cref="EuropaIceDirector"/>: faceted convex chunks and cracked shelf plates.
    /// Built once per landing (seeded) and reused with GPU-instanced materials + LOD groups.
    /// </summary>
    static class EuropaIceMeshes
    {
        public struct Set
        {
            public Mesh[] chunksHigh, chunksLow, shelvesHigh, shelvesLow;
        }

        public static Set Build(System.Random rng, float crackDepth, float crackWidth, float thickness)
        {
            const int chunkKinds = 5, shelfKinds = 4;
            var set = new Set
            {
                chunksHigh = new Mesh[chunkKinds],
                chunksLow = new Mesh[chunkKinds],
                shelvesHigh = new Mesh[shelfKinds],
                shelvesLow = new Mesh[shelfKinds],
            };
            for (int i = 0; i < chunkKinds; i++)
            {
                int seed = rng.Next();
                set.chunksHigh[i] = Chunk(seed, 14, true);
                set.chunksLow[i] = Chunk(seed, 8, false);
            }
            for (int i = 0; i < shelfKinds; i++)
            {
                int seed = rng.Next();
                set.shelvesHigh[i] = Shelf(seed, 22, 16, thickness, crackDepth, crackWidth, true);
                set.shelvesLow[i] = Shelf(seed, 10, 8, thickness, crackDepth, crackWidth, false);
            }
            return set;
        }

        public static void Destroy(Set set)
        {
            Kill(set.chunksHigh); Kill(set.chunksLow); Kill(set.shelvesHigh); Kill(set.shelvesLow);
        }

        static void Kill(Mesh[] arr)
        {
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null) Object.Destroy(arr[i]);
        }

        // --- Chunky faceted ice (convex hull of a squat random point cloud) -----------------

        static Mesh Chunk(int seed, int points, bool high)
        {
            var rng = new System.Random(seed);
            var pts = new List<Vector3>(points + 4);
            // A slightly flattened base so the chunk sits, plus a crown of jagged points.
            pts.Add(new Vector3(0f, 0f, 0f));
            int ring = Mathf.Max(4, points / 2);
            for (int i = 0; i < ring; i++)
            {
                float a = (i + (float)rng.NextDouble() * 0.4f) / ring * Mathf.PI * 2f;
                float r = 0.35f + (float)rng.NextDouble() * 0.2f;
                pts.Add(new Vector3(Mathf.Cos(a) * r, 0.02f + (float)rng.NextDouble() * 0.08f, Mathf.Sin(a) * r));
            }
            int rest = Mathf.Max(4, points - ring);
            for (int i = 0; i < rest; i++)
            {
                var d = RandDir(rng);
                d.y = Mathf.Abs(d.y);
                float r = 0.28f + (float)rng.NextDouble() * 0.28f;
                float y = 0.15f + (float)rng.NextDouble() * 0.55f;
                pts.Add(new Vector3(d.x * r, y, d.z * r));
            }
            var faces = Hull(pts);
            var verts = new List<Vector3>(faces.Count * 3);
            var norms = new List<Vector3>(faces.Count * 3);
            var uvs = new List<Vector2>(faces.Count * 3);
            var tris = new List<int>(faces.Count * 3);
            foreach (var f in faces)
            {
                var a = pts[f.a]; var b = pts[f.b]; var c = pts[f.c];
                var n = Vector3.Cross(b - a, c - a);
                if (n.sqrMagnitude < 1e-10f) continue;
                n.Normalize();
                int i0 = verts.Count;
                verts.Add(a); verts.Add(b); verts.Add(c);
                norms.Add(n); norms.Add(n); norms.Add(n);
                uvs.Add(new Vector2(a.x + a.z, a.y));
                uvs.Add(new Vector2(b.x + b.z, b.y));
                uvs.Add(new Vector2(c.x + c.z, c.y));
                tris.Add(i0); tris.Add(i0 + 1); tris.Add(i0 + 2);
            }
            return Finish("IceChunk" + (high ? "H" : "L") + seed, verts, norms, uvs, tris, pivotBottom: true);
        }

        struct Face { public int a, b, c; }

        static List<Face> Hull(List<Vector3> p)
        {
            int n = p.Count;
            int ia = 0, ib = 1, ic = 2, id = 3;
            // Find a tetrahedron with volume.
            bool found = false;
            for (int a = 0; a < n && !found; a++)
                for (int b = a + 1; b < n && !found; b++)
                    for (int c = b + 1; c < n && !found; c++)
                        for (int d = c + 1; d < n && !found; d++)
                            if (Mathf.Abs(Volume(p[a], p[b], p[c], p[d])) > 1e-6f)
                            { ia = a; ib = b; ic = c; id = d; found = true; }
            var faces = new List<Face>(n * 2);
            if (!found) return faces;
            // Orient the four faces outward (away from the opposite vertex).
            AddOriented(faces, p, ia, ib, ic, id);
            AddOriented(faces, p, ia, ic, id, ib);
            AddOriented(faces, p, ia, id, ib, ic);
            AddOriented(faces, p, ib, id, ic, ia);
            var used = new bool[n];
            used[ia] = used[ib] = used[ic] = used[id] = true;
            const float eps = 1e-5f;
            for (int i = 0; i < n; i++)
            {
                if (used[i]) continue;
                var vis = new List<int>();
                for (int f = 0; f < faces.Count; f++)
                {
                    var fa = faces[f];
                    var nrm = Vector3.Cross(p[fa.b] - p[fa.a], p[fa.c] - p[fa.a]);
                    if (Vector3.Dot(nrm, p[i] - p[fa.a]) > eps) vis.Add(f);
                }
                if (vis.Count == 0) continue;
                var edgeUse = new Dictionary<long, int>();
                void Edge(int x, int y)
                {
                    long k = x < y ? ((long)x << 16) | (uint)y : ((long)y << 16) | (uint)x;
                    edgeUse.TryGetValue(k, out int c); edgeUse[k] = c + 1;
                }
                foreach (int f in vis)
                {
                    var fa = faces[f];
                    Edge(fa.a, fa.b); Edge(fa.b, fa.c); Edge(fa.c, fa.a);
                }
                vis.Sort();
                for (int v = vis.Count - 1; v >= 0; v--) faces.RemoveAt(vis[v]);
                foreach (var kv in edgeUse)
                {
                    if (kv.Value != 1) continue;
                    int x = (int)(kv.Key >> 16), y = (int)(kv.Key & 0xffff);
                    // Recover winding from a remaining / removed face is messy; orient against hull centroid later if needed.
                    // Use the midpoint test: build triangle (x,y,i) so it faces outward from the current hull centre.
                    var mid = (p[x] + p[y] + p[i]) / 3f;
                    var nrm = Vector3.Cross(p[y] - p[x], p[i] - p[x]);
                    var centre = Vector3.zero;
                    for (int k = 0; k < p.Count; k++) centre += p[k];
                    centre /= p.Count;
                    if (Vector3.Dot(nrm, mid - centre) < 0f) faces.Add(new Face { a = x, b = i, c = y });
                    else faces.Add(new Face { a = x, b = y, c = i });
                }
            }
            return faces;
        }

        static void AddOriented(List<Face> faces, List<Vector3> p, int a, int b, int c, int opp)
        {
            var nrm = Vector3.Cross(p[b] - p[a], p[c] - p[a]);
            if (Vector3.Dot(nrm, p[opp] - p[a]) > 0f) faces.Add(new Face { a = a, b = c, c = b });
            else faces.Add(new Face { a = a, b = b, c = c });
        }

        static float Volume(Vector3 a, Vector3 b, Vector3 c, Vector3 d) =>
            Vector3.Dot(d - a, Vector3.Cross(b - a, c - a));

        static Vector3 RandDir(System.Random rng)
        {
            float u = (float)rng.NextDouble() * 2f - 1f;
            float t = (float)rng.NextDouble() * Mathf.PI * 2f;
            float s = Mathf.Sqrt(Mathf.Max(0f, 1f - u * u));
            return new Vector3(s * Mathf.Cos(t), u, s * Mathf.Sin(t));
        }

        // --- Cracked ice shelf (radial plate with V-groove cracks) --------------------------

        static Mesh Shelf(int seed, int segs, int rings, float thickness, float crackDepth, float crackWidth, bool high)
        {
            var rng = new System.Random(seed);
            thickness = Mathf.Max(0.12f, thickness);
            crackDepth = Mathf.Min(crackDepth, thickness * 0.85f);
            int cracksN = 3 + rng.Next(high ? 5 : 3);
            var cracks = new List<Vector3>(cracksN * 2); // pairs of endpoints in unit-disk XZ (y unused)
            for (int i = 0; i < cracksN; i++)
            {
                float a0 = (float)rng.NextDouble() * Mathf.PI * 2f;
                float a1 = a0 + ((float)rng.NextDouble() * 1.4f - 0.7f);
                float r0 = 0.05f + (float)rng.NextDouble() * 0.35f;
                float r1 = 0.45f + (float)rng.NextDouble() * 0.5f;
                if (rng.NextDouble() < 0.45) { a1 = a0 + Mathf.PI + ((float)rng.NextDouble() - 0.5f) * 0.6f; r0 = -0.15f + (float)rng.NextDouble() * 0.3f; }
                cracks.Add(new Vector3(Mathf.Cos(a0) * r0, 0f, Mathf.Sin(a0) * r0));
                cracks.Add(new Vector3(Mathf.Cos(a1) * r1, 0f, Mathf.Sin(a1) * r1));
            }
            var outline = new float[segs];
            for (int i = 0; i < segs; i++)
            {
                float a = i / (float)segs * Mathf.PI * 2f;
                outline[i] = 0.78f + 0.18f * Mathf.PerlinNoise(seed * 0.01f + Mathf.Cos(a) * 1.7f, Mathf.Sin(a) * 1.7f)
                             + 0.06f * ((float)rng.NextDouble() - 0.5f);
            }

            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            // Top + bottom rings (same XZ). Ring 0 is the centre.
            int vertsPerLayer = 1 + segs * rings;
            Vector3 Pos(int ring, int seg)
            {
                if (ring == 0) return Vector3.zero;
                float u = ring / (float)rings;
                float r = outline[seg] * u;
                float a = seg / (float)segs * Mathf.PI * 2f;
                return new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
            }
            float Carve(Vector3 p)
            {
                float d = 99f;
                for (int i = 0; i + 1 < cracks.Count; i += 2)
                    d = Mathf.Min(d, DistToSeg(new Vector2(p.x, p.z), new Vector2(cracks[i].x, cracks[i].z), new Vector2(cracks[i + 1].x, cracks[i + 1].z)));
                float t = 1f - Mathf.SmoothStep(0f, Mathf.Max(0.02f, crackWidth), d);
                return t * t * crackDepth;
            }
            float Bevel(int ring)
            {
                float u = ring / (float)rings;
                if (u < 0.78f) return 1f;
                return Mathf.SmoothStep(1f, 0.18f, Mathf.InverseLerp(0.78f, 1f, u));
            }

            // Top vertices.
            for (int ring = 0; ring <= rings; ring++)
                for (int seg = 0; seg < (ring == 0 ? 1 : segs); seg++)
                {
                    var p = Pos(ring, seg);
                    float y = thickness * Bevel(ring) - Carve(p);
                    verts.Add(new Vector3(p.x, Mathf.Max(0.02f, y), p.z));
                    uvs.Add(new Vector2(p.x * 0.5f + 0.5f, p.z * 0.5f + 0.5f));
                }
            // Bottom vertices (flat, slightly inset so sides slope out a touch).
            int bot0 = verts.Count;
            for (int ring = 0; ring <= rings; ring++)
                for (int seg = 0; seg < (ring == 0 ? 1 : segs); seg++)
                {
                    var p = Pos(ring, seg) * 0.98f;
                    verts.Add(new Vector3(p.x, 0f, p.z));
                    uvs.Add(new Vector2(p.x * 0.5f + 0.5f, p.z * 0.5f + 0.5f));
                }

            int TopIdx(int ring, int seg)
            {
                if (ring == 0) return 0;
                return 1 + (ring - 1) * segs + ((seg % segs) + segs) % segs;
            }
            int BotIdx(int ring, int seg) => bot0 + TopIdx(ring, seg);

            // Top faces (fan at centre, quads further out), then bottom flipped, then sides.
            for (int s = 0; s < segs; s++)
            {
                tris.Add(0); tris.Add(TopIdx(1, s)); tris.Add(TopIdx(1, s + 1));
                tris.Add(BotIdx(0, 0)); tris.Add(BotIdx(1, s + 1)); tris.Add(BotIdx(1, s));
            }
            for (int r = 1; r < rings; r++)
                for (int s = 0; s < segs; s++)
                {
                    int a = TopIdx(r, s), b = TopIdx(r, s + 1), c = TopIdx(r + 1, s + 1), d = TopIdx(r + 1, s);
                    tris.Add(a); tris.Add(d); tris.Add(b);
                    tris.Add(b); tris.Add(d); tris.Add(c);
                    int a2 = BotIdx(r, s), b2 = BotIdx(r, s + 1), c2 = BotIdx(r + 1, s + 1), d2 = BotIdx(r + 1, s);
                    tris.Add(a2); tris.Add(b2); tris.Add(d2);
                    tris.Add(b2); tris.Add(c2); tris.Add(d2);
                }
            for (int s = 0; s < segs; s++)
            {
                int a = TopIdx(rings, s), b = TopIdx(rings, s + 1), c = BotIdx(rings, s + 1), d = BotIdx(rings, s);
                tris.Add(a); tris.Add(d); tris.Add(b);
                tris.Add(b); tris.Add(d); tris.Add(c);
            }

            // Placeholders; Finish recomputes normals.
            for (int i = 0; i < verts.Count; i++) norms.Add(Vector3.up);
            return Finish("IceShelf" + (high ? "H" : "L") + seed, verts, norms, uvs, tris, pivotBottom: true, recalcNormals: true);
        }

        static float DistToSeg(Vector2 q, Vector2 a, Vector2 b)
        {
            var ab = b - a; float len = ab.sqrMagnitude;
            float t = len < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(q - a, ab) / len);
            return Vector2.Distance(q, a + ab * t);
        }

        static Mesh Finish(string name, List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris, bool pivotBottom, bool recalcNormals = false)
        {
            if (verts.Count == 0 || tris.Count < 3) return new Mesh { name = name, hideFlags = HideFlags.DontSave };
            if (pivotBottom)
            {
                var b = new Bounds(verts[0], Vector3.zero);
                for (int i = 1; i < verts.Count; i++) b.Encapsulate(verts[i]);
                var o = new Vector3(b.center.x, b.min.y, b.center.z);
                float s = Mathf.Max(b.size.x, b.size.z, 0.001f);
                for (int i = 0; i < verts.Count; i++) verts[i] = (verts[i] - o) / s; // largest horizontal size = 1 m
            }
            var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave, indexFormat = verts.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0, true);
            if (recalcNormals) mesh.RecalculateNormals();
            else mesh.SetNormals(norms);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            mesh.UploadMeshData(false); // colliders need CPU data
            return mesh;
        }
    }
}
