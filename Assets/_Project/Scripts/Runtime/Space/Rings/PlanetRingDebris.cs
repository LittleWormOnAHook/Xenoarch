using System.Collections.Generic;
using DMI.Xenoarch.Planetary;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Streams the debris field of one planetary ring (visual only, no colliders) around the ship. Each frame, only when
    /// the ship is within <see cref="RingSystemDefinition.debrisRangeM"/> of the ring, a Burst job
    /// (<see cref="PlanetRingDebrisJob"/>) fills preallocated native matrix buffers from a seeded lattice in ring space
    /// and the rocks are drawn with Graphics.RenderMeshInstanced (3 rock meshes x ice / rock materials = 6 draws). No
    /// per-frame allocation; nothing at all happens away from the rings. Lives on the ring object, which is a child of the
    /// body's SpaceAnchor, so it follows the floating origin and the impostor scale.
    /// </summary>
    [DefaultExecutionOrder(150)]
    public sealed class PlanetRingDebris : MonoBehaviour
    {
        const int MeshCount = 3;
        static readonly int PlanetPosId = Shader.PropertyToID("_PlanetPos");
        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int SoftId = Shader.PropertyToID("_ShadowSoft");
        static Mesh[] _rockMeshes;
        static float s_prox;
        static int s_proxFrame = -10;

        /// <summary>0..1: how deep the ship is inside the debris range of any ring this frame (0 = clear of all rings). Read by the glass impact system.</summary>
        public static float Proximity01 => Time.frameCount - s_proxFrame <= 2 ? s_prox : 0f;

        RingSystemDefinition _def;
        float _planetRadius, _inner, _outer, _kRef;
        int _capacity;
        NativeArray<float> _density;
        NativeArray<Matrix4x4> _matrices;
        NativeArray<int> _counts;
        Material _rockMat, _iceMat;
        RenderParams _rockParams, _iceParams;
        bool _ready;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => _rockMeshes = null;

        /// <param name="planetRadius">Planet radius in ring-local units.</param>
        /// <param name="kRef">Typical impostor scale factor at the ring; metres in the definition are as seen from the ship, ring-local = metres / kRef.</param>
        public void Init(RingSystemDefinition def, float planetRadius, float inner, float outer, float kRef, int layer, float[] density)
        {
            var sh = Shader.Find("Xenoarch/Space/RingDebris");
            if (sh == null) { Debug.LogWarning("[Rings] Shader Xenoarch/Space/RingDebris not found; ring debris disabled."); enabled = false; return; }
            _def = def; _planetRadius = planetRadius; _inner = inner; _outer = outer; _kRef = kRef;

            int n = Mathf.CeilToInt(def.debrisRangeM / def.debrisCellM) + 2;
            _capacity = (2 * n + 1) * (2 * n + 1) * 2;
            _matrices = new NativeArray<Matrix4x4>(_capacity * MeshCount * 2, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            _counts = new NativeArray<int>(MeshCount * 2, Allocator.Persistent);
            _density = new NativeArray<float>(density, Allocator.Persistent);

            _rockMat = MakeMaterial(sh, def.rockColor, "RingDebris Rock (runtime)", def);
            _iceMat = MakeMaterial(sh, def.iceColor, "RingDebris Ice (runtime)", def);
            uint lit = (uint)SpaceSystemBuilder.SpaceLitRenderingLayer | 1u;
            _rockParams = MakeParams(_rockMat, layer, lit);
            _iceParams = MakeParams(_iceMat, layer, lit);

            if (_rockMeshes == null)
            {
                _rockMeshes = new Mesh[MeshCount];
                for (int i = 0; i < MeshCount; i++) _rockMeshes[i] = BuildRockMesh(1000 + i * 77);
            }
            _ready = true;
        }

        static Material MakeMaterial(Shader sh, Color c, string name, RingSystemDefinition def)
        {
            var m = new Material(sh) { name = name, enableInstancing = true, hideFlags = HideFlags.HideAndDontSave };
            m.SetColor(ColorId, c);
            m.SetFloat(SoftId, def.shadowSoftness);
            return m;
        }

        static RenderParams MakeParams(Material m, int layer, uint renderingLayers)
        {
            return new RenderParams(m)
            {
                layer = layer,
                renderingLayerMask = renderingLayers,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                motionVectorMode = MotionVectorGenerationMode.ForceNoMotion,
                lightProbeUsage = LightProbeUsage.Off,
                worldBounds = new Bounds(Vector3.zero, Vector3.one * 1000f)
            };
        }

        void OnDestroy()
        {
            if (_density.IsCreated) _density.Dispose();
            if (_matrices.IsCreated) _matrices.Dispose();
            if (_counts.IsCreated) _counts.Dispose();
            if (_rockMat != null) Destroy(_rockMat);
            if (_iceMat != null) Destroy(_iceMat);
        }

        void LateUpdate()
        {
            if (!_ready) return;
            var o = SpaceFloatingOrigin.Instance;
            if (o == null) return;
            var t = transform;
            Vector3 focusW = o.FocusWorld;
            Vector3 cam = t.InverseTransformPoint(focusW);

            float cell = _def.debrisCellM / _kRef, range = _def.debrisRangeM / _kRef, thick = _def.debrisThicknessM / _kRef;
            float rc = Mathf.Sqrt(cam.x * cam.x + cam.z * cam.z);
            if (Mathf.Abs(cam.y) > range + thick * 0.5f || rc < _inner - range || rc > _outer + range) return; // far from the rings: nothing runs

            float outsideBand = Mathf.Max(0f, Mathf.Max(_inner - rc, rc - _outer));
            float prox = 1f - Mathf.Clamp01(Mathf.Max(outsideBand, Mathf.Abs(cam.y) - thick * 0.5f) / Mathf.Max(range, 1e-3f));
            if (s_proxFrame != Time.frameCount) { s_proxFrame = Time.frameCount; s_prox = 0f; }
            if (prox > s_prox) s_prox = prox;

            var job = new PlanetRingDebrisJob
            {
                RingToWorld = t.localToWorldMatrix,
                Camera = new float3(cam.x, cam.y, cam.z),
                Cell = cell, Range = range, Thickness = thick,
                Clear = _def.debrisClearM / _kRef,
                MinSize = _def.debrisMinSizeM / _kRef, MaxSize = _def.debrisMaxSizeM / _kRef,
                Inner = _inner, Outer = _outer,
                Occupancy = _def.debrisOccupancy, IceFraction = _def.iceFraction,
                Seed = (uint)_def.seed * 2654435761u,
                Capacity = _capacity, MeshCount = MeshCount,
                Density = _density, Output = _matrices, Counts = _counts
            };
            job.Run();

            // planet shadow test inputs (world space) for the debris shader
            float worldR = _planetRadius * t.lossyScale.x;
            var pp = new Vector4(t.position.x, t.position.y, t.position.z, worldR);
            _rockMat.SetVector(PlanetPosId, pp);
            _iceMat.SetVector(PlanetPosId, pp);
            var bounds = new Bounds(focusW, Vector3.one * (_def.debrisRangeM * 2.5f));
            _rockParams.worldBounds = bounds;
            _iceParams.worldBounds = bounds;

            for (int v = 0; v < MeshCount * 2; v++)
            {
                int n = _counts[v];
                if (n <= 0) continue;
                var rp = (v & 1) == 1 ? _iceParams : _rockParams;
                Graphics.RenderMeshInstanced(rp, _rockMeshes[v >> 1], 0, _matrices, n, v * _capacity);
            }
        }

        // ---------------------------------------------------------------- rock meshes

        /// <summary>Low-poly faceted rock (subdivided icosahedron, randomly displaced, flat shaded). Unit radius.</summary>
        static Mesh BuildRockMesh(int seed)
        {
            float tt = (1f + Mathf.Sqrt(5f)) / 2f;
            var v = new List<Vector3>
            {
                new Vector3(-1, tt, 0), new Vector3(1, tt, 0), new Vector3(-1, -tt, 0), new Vector3(1, -tt, 0),
                new Vector3(0, -1, tt), new Vector3(0, 1, tt), new Vector3(0, -1, -tt), new Vector3(0, 1, -tt),
                new Vector3(tt, 0, -1), new Vector3(tt, 0, 1), new Vector3(-tt, 0, -1), new Vector3(-tt, 0, 1)
            };
            for (int i = 0; i < v.Count; i++) v[i] = v[i].normalized;
            int[] f =
            {
                0,11,5, 0,5,1, 0,1,7, 0,7,10, 0,10,11, 1,5,9, 5,11,4, 11,10,2, 10,7,6, 7,1,8,
                3,9,4, 3,4,2, 3,2,6, 3,6,8, 3,8,9, 4,9,5, 2,4,11, 6,2,10, 8,6,7, 9,8,1
            };
            var cache = new Dictionary<long, int>();
            int Mid(int a, int b)
            {
                long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (cache.TryGetValue(key, out int idx)) return idx;
                v.Add(((v[a] + v[b]) * 0.5f).normalized);
                idx = v.Count - 1; cache[key] = idx; return idx;
            }
            var faces = new List<int>();
            for (int i = 0; i < f.Length; i += 3)
            {
                int a = f[i], b = f[i + 1], c = f[i + 2];
                int ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
                faces.AddRange(new[] { a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca });
            }
            var rng = new System.Random(seed);
            var rad = new float[v.Count];
            for (int i = 0; i < rad.Length; i++) rad[i] = 0.62f + 0.48f * (float)rng.NextDouble();
            float sx = 0.85f + 0.3f * (float)rng.NextDouble(), sy = 0.7f + 0.3f * (float)rng.NextDouble();
            var verts = new List<Vector3>(faces.Count);
            var norms = new List<Vector3>(faces.Count);
            var tris = new int[faces.Count];
            for (int i = 0; i < faces.Count; i += 3)
            {
                Vector3 p0 = Shape(v[faces[i]], rad[faces[i]], sx, sy), p1 = Shape(v[faces[i + 1]], rad[faces[i + 1]], sx, sy), p2 = Shape(v[faces[i + 2]], rad[faces[i + 2]], sx, sy);
                var n = Vector3.Cross(p1 - p0, p2 - p0).normalized;
                verts.Add(p0); verts.Add(p1); verts.Add(p2);
                norms.Add(n); norms.Add(n); norms.Add(n);
                tris[i] = i; tris[i + 1] = i + 1; tris[i + 2] = i + 2;
            }
            var m = new Mesh { name = "RingRock_" + seed, hideFlags = HideFlags.HideAndDontSave };
            m.SetVertices(verts); m.SetNormals(norms); m.SetTriangles(tris, 0);
            m.RecalculateBounds();
            return m;
        }

        static Vector3 Shape(Vector3 dir, float r, float sx, float sy) => new Vector3(dir.x * r * sx, dir.y * r * sy, dir.z * r);
    }
}