using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.Excavation
{
    /// <summary>
    /// Shared prefab visual helper (11 Dec 2026, Ceti Beta step 4): instantiates an authored prefab (ItemDefinition.worldPrefab, the
    /// Prefabs/Resources, Prefabs/Atrifacts and RUINS meshes) under a parent with its pivot normalised (bounds centre or bottom centre at the
    /// parent's origin, the prefab's own root offset dropped), optional per-axis scale, a size clamp, and physics stripped. Used by
    /// <see cref="BuriedArtifact"/> and the Ceti Beta buried-object field, so both treat authored meshes the same way.
    /// </summary>
    public static class PrefabVisuals
    {
        public enum Pivot { Centre, Bottom }

        static readonly Dictionary<GameObject, Bounds> _measured = new Dictionary<GameObject, Bounds>();
        static readonly List<Renderer> _rs = new List<Renderer>(16);

        /// <summary>Instantiates <paramref name="prefab"/> under <paramref name="parent"/>. targetLongest &gt; 0 scales the longest side to it;
        /// otherwise the natural size is kept, clamped to [minLongest, maxLongest] when those are &gt; 0. Returns the visual's bounds in parent space
        /// (size zero = nothing renderable).</summary>
        public static Bounds Attach(GameObject prefab, Transform parent, float targetLongest, Vector3 axisScale, Pivot pivot,
            bool keepColliders = false, float minLongest = 0f, float maxLongest = 0f)
        {
            if (prefab == null || parent == null) return default;
            var inst = Object.Instantiate(prefab, parent, false);
            inst.name = prefab.name;
            var t = inst.transform;
            t.localPosition = Vector3.zero;
            if (axisScale.x > 0f && axisScale.y > 0f && axisScale.z > 0f) t.localScale = Vector3.Scale(t.localScale, axisScale);
            foreach (var rb in inst.GetComponentsInChildren<Rigidbody>(true)) { rb.isKinematic = true; Object.Destroy(rb); }
            if (!keepColliders)
                foreach (var c in inst.GetComponentsInChildren<Collider>(true)) { c.enabled = false; Object.Destroy(c); }
            var b = LocalBounds(inst, parent);
            if (b.size.sqrMagnitude < 1e-10f) return b;
            float m = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z)), k = 1f;
            if (targetLongest > 0f) k = targetLongest / m;
            else if (maxLongest > 0f && m > maxLongest) k = maxLongest / m;
            else if (minLongest > 0f && m < minLongest) k = minLongest / m;
            if (Mathf.Abs(k - 1f) > 1e-4f) { t.localScale *= k; b = LocalBounds(inst, parent); }
            Vector3 a = pivot == Pivot.Centre ? b.center : new Vector3(b.center.x, b.min.y, b.center.z);
            t.localPosition -= a;
            b.center -= a;
            return b;
        }

        /// <summary>Renderable bounds of an instantiated object in <paramref name="space"/>'s local frame.</summary>
        public static Bounds LocalBounds(GameObject go, Transform space)
        {
            _rs.Clear(); go.GetComponentsInChildren(true, _rs);
            bool any = false; var b = new Bounds();
            foreach (var r in _rs)
            {
                if (r == null || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                var lb = r.localBounds; var mx = r.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var c = lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                    var p = space.InverseTransformPoint(mx.MultiplyPoint3x4(c));
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                }
            }
            return b;
        }

        /// <summary>Bounds of a prefab asset (root rotation and scale kept, root position dropped), measured once from its meshes without instantiating.</summary>
        public static Bounds Measure(GameObject prefab)
        {
            if (prefab == null) return default;
            if (_measured.TryGetValue(prefab, out var cached)) return cached;
            var root = prefab.transform;
            var toRoot = Matrix4x4.TRS(Vector3.zero, root.localRotation, root.localScale) * root.worldToLocalMatrix;
            bool any = false; var b = new Bounds();
            void Add(Mesh mesh, Transform t)
            {
                if (mesh == null) return;
                var mx = toRoot * t.localToWorldMatrix; var lb = mesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var c = lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                    var p = mx.MultiplyPoint3x4(c);
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                }
            }
            foreach (var mf in prefab.GetComponentsInChildren<MeshFilter>(true)) Add(mf.sharedMesh, mf.transform);
            foreach (var sk in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true)) Add(sk.sharedMesh, sk.transform);
            _measured[prefab] = b;
            return b;
        }
    }
}
