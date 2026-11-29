using System.Collections.Generic;
using DMI.Xenoarch.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>
    /// GPU-instanced tumbling asteroid field around the ship while parked at the belt or a named belt asteroid.
    /// Built at runtime only; it never dirties Ship_Starter.
    /// </summary>
    public sealed class BeltFieldDirector : MonoBehaviour
    {
        BeltFieldProfile _profile;
        Matrix4x4[][] _mats;
        Vector3[][] _axes;
        float[][] _speeds;
        int[] _counts;
        int _density;
        string _bodyId;
        Transform _anchor;

        void OnEnable()
        {
            if (_profile == null) _profile = Resources.Load<BeltFieldProfile>(BeltFieldProfile.ResourcePath);
        }

        void LateUpdate()
        {
            var s = XenoarchRuntime.Session;
            var x = s != null ? s.Exploration : null;
            var body = x != null ? x.CurrentBody : null;
            int density = _profile != null && body != null && x.Ship != null && !x.Ship.landed && !x.Ship.docked
                ? _profile.DensityFor(body.Id)
                : 0;
            if (density > 0 && (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != SceneNames.ShipStarter))
                density = 0;
            if (density <= 0)
            {
                _density = 0;
                _bodyId = null;
                return;
            }
            if (_density != density || _bodyId != body.Id || _mats == null) Rebuild(body, density, x.Ship != null ? x.Ship.arrivalSeed : body.seed);
            AnimateAndDraw();
        }

        void Rebuild(CelestialBodyDefinition body, int density, int seed)
        {
            _density = density;
            _bodyId = body != null ? body.Id : "";
            _anchor = Camera.main != null ? Camera.main.transform : transform;
            var lods = _profile.lods;
            if (lods == null || lods.Length == 0) { _mats = null; return; }
            int used = 0;
            _mats = new Matrix4x4[lods.Length][];
            _axes = new Vector3[lods.Length][];
            _speeds = new float[lods.Length][];
            _counts = new int[lods.Length];
            float sparse = density == 1 ? Mathf.Clamp01(_profile.sparseScale) : 1f;
            var rng = new System.Random(unchecked(seed * 397) ^ (_bodyId.GetHashCode() & 0x7fffffff));
            int cap = Mathf.Max(1, _profile.cap);
            for (int i = 0; i < lods.Length; i++)
            {
                var lod = lods[i];
                if (lod == null || lod.mesh == null || lod.material == null) continue;
                int n = Mathf.Clamp(Mathf.RoundToInt(lod.count * sparse), 0, Mathf.Max(0, cap - used));
                if (n <= 0) continue;
                var mats = new Matrix4x4[n];
                var axes = new Vector3[n];
                var speeds = new float[n];
                for (int k = 0; k < n; k++)
                {
                    float u = (float)rng.NextDouble();
                    float v = (float)rng.NextDouble();
                    float w = (float)rng.NextDouble();
                    float radius = Mathf.Lerp(_profile.innerRadius, _profile.outerRadius, Mathf.Pow(u, 0.65f));
                    float yaw = v * Mathf.PI * 2f;
                    float pitch = (w - 0.5f) * Mathf.PI * 0.7f;
                    var pos = new Vector3(Mathf.Cos(yaw) * Mathf.Cos(pitch), Mathf.Sin(pitch), Mathf.Sin(yaw) * Mathf.Cos(pitch)) * radius;
                    float s0 = Mathf.Lerp(lod.scale.x, lod.scale.y, (float)rng.NextDouble());
                    var rot = Quaternion.Euler((float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 360f, (float)rng.NextDouble() * 360f);
                    mats[k] = Matrix4x4.TRS(pos, rot, Vector3.one * s0);
                    var axis = new Vector3((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f);
                    if (axis.sqrMagnitude < 0.01f) axis = Vector3.up;
                    axes[k] = axis.normalized;
                    speeds[k] = _profile.tumbleDegPerSec * Mathf.Lerp(0.4f, 1.4f, (float)rng.NextDouble());
                }
                _mats[i] = mats;
                _axes[i] = axes;
                _speeds[i] = speeds;
                _counts[i] = n;
                used += n;
            }
        }

        void AnimateAndDraw()
        {
            if (_mats == null || _profile == null || _profile.lods == null) return;
            var origin = _anchor != null ? _anchor.position : Vector3.zero;
            float dt = Time.deltaTime;
            for (int i = 0; i < _profile.lods.Length; i++)
            {
                var lod = _profile.lods[i];
                int n = _counts != null && i < _counts.Length ? _counts[i] : 0;
                if (lod == null || lod.mesh == null || lod.material == null || n <= 0 || _mats[i] == null) continue;
                var batch = _mats[i];
                for (int k = 0; k < n; k++)
                {
                    Decompose(batch[k], out var pos, out var rot, out var scale);
                    rot = Quaternion.AngleAxis(_speeds[i][k] * dt, _axes[i][k]) * rot;
                    batch[k] = Matrix4x4.TRS(pos, rot, scale);
                }
                // Shift into world space around the current camera / ship without allocating a second array:
                // RenderMeshInstanced takes local matrices, so bake the origin into a temporary copy in chunks.
                Draw(lod, batch, n, origin);
            }
        }

        static readonly Matrix4x4[] Chunk = new Matrix4x4[1023];

        // The profile's rock material (vendor, gitignored) ships with GPU instancing off, and RenderMeshInstanced
        // throws without it. Draw with a runtime copy that has instancing on; the asset itself is never touched.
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

        void Draw(BeltFieldProfile.Lod lod, Matrix4x4[] local, int n, Vector3 origin)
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
                int c = Mathf.Min(1023, n - off);
                for (int i = 0; i < c; i++)
                {
                    Decompose(local[off + i], out var pos, out var rot, out var scale);
                    Chunk[i] = Matrix4x4.TRS(pos + origin, rot, scale);
                }
                Graphics.RenderMeshInstanced(rp, lod.mesh, 0, Chunk, c);
                off += c;
            }
        }

        static void Decompose(Matrix4x4 m, out Vector3 pos, out Quaternion rot, out Vector3 scale)
        {
            pos = m.GetColumn(3);
            scale = new Vector3(m.GetColumn(0).magnitude, m.GetColumn(1).magnitude, m.GetColumn(2).magnitude);
            var r = m;
            r.SetColumn(0, m.GetColumn(0) / Mathf.Max(0.0001f, scale.x));
            r.SetColumn(1, m.GetColumn(1) / Mathf.Max(0.0001f, scale.y));
            r.SetColumn(2, m.GetColumn(2) / Mathf.Max(0.0001f, scale.z));
            rot = r.rotation;
        }
    }
}

