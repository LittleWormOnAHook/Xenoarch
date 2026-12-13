using System.Collections.Generic;
using DMI.Xenoarch.Excavation.Lidar;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// LiDAR 6 provider for the experimental test moon (11 Dec 2026). Registers into LidarSubsurfaceRegistry while enabled.
    /// Strata come from VoxelPatchGeology (regolith / sediment / tilted basalt / iron-ore pockets) evaluated in the anchor's
    /// tangent frame (Phase 1 approximation of the pits' per-site frames); dug depth = original height-function surface minus the
    /// current collision surface, so excavated ground reads as removed. Version follows VoxelPatch.AlteredColumnsVersion via the
    /// dig field. Also places 4 deterministic test buried objects out from the test ship's ramp.
    /// </summary>
    public sealed class VoxelPatchMoonLidarSubsurface : MonoBehaviour, ILidarSubsurface
    {
        struct TestObject { public string id; public float outM, sideM, depth; public Vector3 size; public LidarAnomalyKind kind; public float strength; }

        // Out from the ramp's foot (m), sideways (m, + = rover side axis), depth to the object's top (m), size (m).
        static readonly TestObject[] Tests =
        {
            new TestObject { id = "test.lidar.a_shallow_tablet", outM = 6f,  sideM = 0f,  depth = 0.5f, size = new Vector3(0.45f, 0.15f, 0.35f), kind = LidarAnomalyKind.Artifact, strength = 0.75f },
            new TestObject { id = "test.lidar.b_casket",         outM = 12f, sideM = 3f,  depth = 1.3f, size = new Vector3(0.9f, 0.55f, 0.65f), kind = LidarAnomalyKind.Artifact, strength = 0.85f },
            new TestObject { id = "test.lidar.c_wall",           outM = 18f, sideM = -3f, depth = 2.4f, size = new Vector3(3.2f, 1.3f, 0.6f), kind = LidarAnomalyKind.Structure, strength = 1f },
            new TestObject { id = "test.lidar.d_chamber",        outM = 26f, sideM = 0f,  depth = 3.6f, size = new Vector3(2.2f, 1.8f, 2.2f), kind = LidarAnomalyKind.Structure, strength = 0.95f },
        };

        VoxelPatchMoonSite _site; Transform _ship; Vector3 _rampDir, _side; float _reach;
        VoxelPatchMoonDigField _field;
        readonly List<LidarAnomaly> _placed = new List<LidarAnomaly>(4);
        bool _placedOk;

        public static VoxelPatchMoonLidarSubsurface Create(VoxelPatchMoonSite site, Transform ship, Vector3 rampDir, Vector3 side, float reach)
        {
            if (site == null) return null;
            var go = new GameObject("[VoxelPatch] LiDAR 6 subsurface (test moon)");
            go.SetActive(false);
            var p = go.AddComponent<VoxelPatchMoonLidarSubsurface>();
            p._site = site; p._ship = ship; p._rampDir = rampDir.normalized; p._side = side.normalized; p._reach = reach;
            go.SetActive(true);
            return p;
        }

        void OnEnable() => LidarSubsurfaceRegistry.Register(this);
        void OnDisable() => LidarSubsurfaceRegistry.Unregister(this);

        public int Priority => 100;
        public string BodyId => "test.moon";
        public int Version
        {
            get
            {
                if (_field == null) _field = FindAnyObjectByType<VoxelPatchMoonDigField>();
                return _field != null ? _field.LidarVersion : 0;
            }
        }

        public bool Covers(Vector3 p)
        {
            if (_site == null || _site.Landscape == null) return false;
            float r = (_site.AnchorWorld - _site.MoonCentreWorld).magnitude;
            return (p - _site.MoonCentreWorld).magnitude < r * 1.2f + 200f;
        }

        public Vector3 Up(Vector3 p)
        {
            if (_site == null) return Vector3.up;
            var d = p - _site.MoonCentreWorld;
            return d.sqrMagnitude > 1f ? d.normalized : _site.transform.up;
        }

        Vector3 OriginalSurface(Vector3 p) => OriginalSurface(_site, p);

        /// <summary>Undug surface point above / below p from the moon's height function (shared with the Ceti Beta main-game provider).</summary>
        public static Vector3 OriginalSurface(VoxelPatchMoonSite site, Vector3 p)
        {
            if (site == null) return p;
            var land = site.Landscape; var h = site.Heights;
            if (land != null && h != null && h.IsReady)
            {
                var lt = land.transform;
                Vector3 d = lt.InverseTransformPoint(p).normalized;
                double r = h.SampleSurfaceRadius(new double3(d.x, d.y, d.z));
                if (r > 0.0) return lt.TransformPoint(d * (float)r);
            }
            return p;
        }

        static void PlanetSpace(VoxelPatchMoonSite site, Vector3 p, out double px, out double py, out double pz)
        {
            Vector3 c = site.MoonCentreWorld, R = site.AnchorWorld;
            var lt = site.Landscape.transform;
            Vector3 upA = (R - c).normalized;
            Vector3 f = Vector3.ProjectOnPlane(site.transform.forward, upA);
            if (f.sqrMagnitude < 1e-6f) f = Vector3.ProjectOnPlane(site.transform.right, upA);
            var rotA = Quaternion.LookRotation(f.normalized, upA);
            Vector3 o = Quaternion.Inverse(lt.rotation) * (R - c);
            Vector3 l = Quaternion.Inverse(rotA) * (p - R);
            px = o.x + (double)l.x; py = o.y + (double)l.y; pz = o.z + (double)l.z;
        }

        static LidarMaterial Mat(int cls)
        {
            switch (cls)
            {
                case VoxelPatchGeology.Regolith: case VoxelPatchGeology.Spoil: return LidarMaterial.Regolith;
                case VoxelPatchGeology.Basalt: return LidarMaterial.Basalt;
                case VoxelPatchGeology.IronOre: return LidarMaterial.Ore;
                default: return LidarMaterial.Sediment;
            }
        }

        public bool SampleColumn(Vector3 surface, Vector3 up, float maxDepth, LidarColumn col) => SampleSiteColumn(_site, surface, up, maxDepth, col);

        /// <summary>Strata (VoxelPatchGeology) and dug depth under a CURRENT surface point of an adopted / test moon site. Shared by the test moon
        /// provider and the Ceti Beta main-game provider (CetiBetaBuriedField), so both read the same geology the voxel pits are built from.</summary>
        public static bool SampleSiteColumn(VoxelPatchMoonSite site, Vector3 surface, Vector3 up, float maxDepth, LidarColumn col)
        {
            col.Clear();
            if (site == null || site.Landscape == null) return false;
            Vector3 c = site.MoonCentreWorld;
            var orig = OriginalSurface(site, surface);
            float dug = Mathf.Max(0f, (orig - c).magnitude - (surface - c).magnitude);
            col.dugDepth = dug;
            var P = new VoxelPatchGeology.Params { seed = VoxelPatchGeology.DefaultSeed };
            PlanetSpace(site, surface, out double sx, out _, out double sz);
            var column = VoxelPatchGeology.EvalColumn(P, sx, sz);
            const float step = 0.2f;
            int prev = -1; float start = 0f;
            int steps = Mathf.CeilToInt(maxDepth / step) + 1;
            for (int k = 0; k <= steps; k++)
            {
                float d = k * step;
                PlanetSpace(site, surface - up * d, out double px, out double py, out double pz);
                int cls = VoxelPatchGeology.Classify(P, column, dug + d, px, py, pz);
                if (cls != prev) { if (prev >= 0) col.Add(start, d, Mat(prev)); prev = cls; start = d; }
            }
            if (prev >= 0) col.Add(start, maxDepth + 1f, Mat(prev));
            return true;
        }

        void Place()
        {
            if (_placedOk || _site == null || !_site.Ready || _site.Landscape == null) return;
            Vector3 edge, dir, side;
            if (_ship != null) { edge = _ship.position + _rampDir * _reach; dir = _rampDir; side = _side; }
            else { edge = _site.AnchorWorld; dir = _site.transform.forward; side = _site.transform.right; }
            _placed.Clear();
            var sb = new System.Text.StringBuilder("[VoxelPatch] LiDAR 6 test buried objects placed (out from the ship's ramp):");
            foreach (var t in Tests)
            {
                var g = OriginalSurface(edge + dir * t.outM + side * t.sideM);
                var up = Up(g);
                var fw = Vector3.ProjectOnPlane(dir, up); if (fw.sqrMagnitude < 1e-6f) fw = Vector3.ProjectOnPlane(_site.transform.forward, up);
                var rot = Quaternion.LookRotation(fw.normalized, up) * Quaternion.Euler(0f, LidarMaterials.StableHash(t.id) % 40, 0f);
                _placed.Add(new LidarAnomaly { id = t.id, kind = t.kind, strength = t.strength, size = t.size, rotation = rot, position = g - up * (t.depth + t.size.y * 0.5f), seed = LidarMaterials.StableHash(t.id) });
                sb.Append($"\n  {t.id}: {t.outM:0} m out, {t.sideM:0} m side, top {t.depth:0.0} m down, {t.size.x:0.0} x {t.size.y:0.0} x {t.size.z:0.0} m");
            }
            _placedOk = true;
            Debug.Log(sb.ToString());
        }

        public void EnumerateAnomalies(Bounds b, List<LidarAnomaly> list)
        {
            Place();
            for (int i = 0; i < _placed.Count; i++) if (b.Contains(_placed[i].position)) list.Add(_placed[i]);
        }
    }
}
