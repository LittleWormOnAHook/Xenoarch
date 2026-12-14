using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Cached, shared UV-sphere meshes for planets, moons and stars. Built once per resolution and reused.
    /// Equirectangular UVs so body textures stay correct. Unity's built-in sphere is only ~20 segments (visible facets).
    /// </summary>
    public static class SpacePlanetMesh
    {
        const int MinSeg = 8;
        const int MaxSeg = 512;
        static readonly Dictionary<int, Mesh> Cache = new Dictionary<int, Mesh>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Cache.Clear();

        public static int ClampSeg(int segments) => Mathf.Clamp(segments, MinSeg, MaxSeg);

        public static Mesh Get(int segments)
        {
            segments = ClampSeg(segments);
            if (Cache.TryGetValue(segments, out var mesh) && mesh != null) return mesh;
            mesh = BuildUvSphere(segments);
            mesh.name = $"SpacePlanetUV_{segments}";
            mesh.hideFlags = HideFlags.DontSave;
            Cache[segments] = mesh;
            return mesh;
        }

        /// <summary>Unique, sorted, clamped LOD resolutions, far (coarse) to near (fine).</summary>
        public static int[] Resolutions(SpaceFlightSettings.PlanetMeshSettings s)
        {
            int hi = ClampSeg(s != null ? s.resolution : 72);
            int[] raw = s != null && s.lodResolutions != null && s.lodResolutions.Length > 0
                ? s.lodResolutions
                : new[] { Mathf.Max(MinSeg, hi / 4), Mathf.Max(MinSeg, hi / 2), Mathf.Max(MinSeg, (hi * 3) / 4), hi };
            var set = new SortedSet<int>();
            for (int i = 0; i < raw.Length; i++) set.Add(ClampSeg(raw[i]));
            set.Add(hi);
            var list = new int[set.Count];
            set.CopyTo(list);
            return list;
        }

        public static int Pick(SpaceFlightSettings.PlanetMeshSettings s, float screenHeight)
        {
            var lods = Resolutions(s);
            var th = s != null ? s.lodScreenHeights : null;
            int want = lods[0];
            for (int i = 1; i < lods.Length; i++)
            {
                float gate = 0.03f;
                if (th != null && th.Length > 0)
                    gate = th[Mathf.Clamp(i - 1, 0, th.Length - 1)];
                else
                    gate = 0.02f * i * i;
                if (screenHeight >= gate) want = lods[i];
            }
            return want;
        }

        /// <summary>Unit-diameter UV sphere (radius 0.5), same as Unity's primitive, so existing diameter scales stay valid.</summary>
        static Mesh BuildUvSphere(int segments)
        {
            int lon = segments;
            int lat = Mathf.Max(4, segments / 2);
            int vertsLon = lon + 1;
            int vertsLat = lat + 1;
            var verts = new Vector3[vertsLon * vertsLat];
            var norms = new Vector3[verts.Length];
            var uvs = new Vector2[verts.Length];
            int vi = 0;
            for (int y = 0; y < vertsLat; y++)
            {
                float v = y / (float)lat;
                float phi = v * Mathf.PI;
                float sinPhi = Mathf.Sin(phi);
                float cosPhi = Mathf.Cos(phi);
                for (int x = 0; x < vertsLon; x++)
                {
                    float u = x / (float)lon;
                    float theta = u * Mathf.PI * 2f;
                    var n = new Vector3(Mathf.Sin(theta) * sinPhi, cosPhi, Mathf.Cos(theta) * sinPhi);
                    verts[vi] = n * 0.5f;
                    norms[vi] = n;
                    uvs[vi] = new Vector2(u, 1f - v);
                    vi++;
                }
            }

            var tris = new int[lon * lat * 6];
            int ti = 0;
            for (int y = 0; y < lat; y++)
            {
                for (int x = 0; x < lon; x++)
                {
                    int a = y * vertsLon + x;
                    int b = a + vertsLon;
                    tris[ti++] = a;
                    tris[ti++] = b;
                    tris[ti++] = a + 1;
                    tris[ti++] = a + 1;
                    tris[ti++] = b;
                    tris[ti++] = b + 1;
                }
            }

            var mesh = new Mesh();
            if (verts.Length > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            return mesh;
        }
    }

    /// <summary>
    /// Swaps the shared planet/moon/star mesh based on apparent screen height. Meshes are generated once and shared.
    /// </summary>
    [DefaultExecutionOrder(200)]
    public sealed class SpacePlanetLod : MonoBehaviour
    {
        MeshFilter _mf;
        int _current = -1;
        float _next;
        int _frame;
        /// <summary>When set, used once the body fills enough of the view (close approach / orbit). 0 = settings only.</summary>
        public int closeUpResolution;
        bool _protoGeography;

        public void UseProtoGeography()
        {
            _protoGeography = true;
            _current = -1;
            Apply(true);
        }

        void Awake() => _mf = GetComponent<MeshFilter>();

        void OnEnable()
        {
            _current = -1;
            Apply(true);
        }

        void LateUpdate()
        {
            _frame++;
            if ((_frame & 3) != 0 && Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.12f;
            Apply(false);
        }

        void Apply(bool force)
        {
            if (_mf == null) _mf = GetComponent<MeshFilter>();
            if (_mf == null) return;
            var s = SpaceFlightSettings.Active;
            var pm = s != null ? s.planetMesh : null;
            var cam = ResolveCamera();
            float screen = cam != null ? ScreenHeight(cam) : 1f;
            int want = SpacePlanetMesh.Pick(pm, screen);
            if (closeUpResolution > 0 && screen >= 0.18f)
                want = SpacePlanetMesh.ClampSeg(Mathf.Max(want, closeUpResolution));
            if (!force && want == _current) return;
            _current = want;
            _mf.sharedMesh = _protoGeography && TonysMoonPlanetForgeHook.LoadProtoFarMesh != null
                ? TonysMoonPlanetForgeHook.LoadProtoFarMesh() ?? SpacePlanetMesh.Get(want)
                : SpacePlanetMesh.Get(want);
        }

        float ScreenHeight(Camera cam)
        {
            // Mesh is unit diameter; lossyScale.x is the world diameter.
            float worldRadius = Mathf.Abs(transform.lossyScale.x) * 0.5f;
            float dist = Vector3.Distance(cam.transform.position, transform.position);
            float ang = 2f * Mathf.Atan(worldRadius / Mathf.Max(0.05f, dist));
            return ang / Mathf.Max(0.01f, cam.fieldOfView * Mathf.Deg2Rad);
        }

        static Camera ResolveCamera()
        {
            var d = SpaceFlightDirector.Instance;
            if (d != null && d.CameraRig != null && d.CameraRig.SpaceCamera != null && d.CameraRig.SpaceCamera.isActiveAndEnabled)
                return d.CameraRig.SpaceCamera;
            return Camera.main;
        }
    }
}
