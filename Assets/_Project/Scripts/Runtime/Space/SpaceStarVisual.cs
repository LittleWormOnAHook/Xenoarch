using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Runtime corona shell on the in-system 3D star, plus a distance LOD for the photosphere and corona
    /// materials. The star mesh itself is not replaced; only its material and a child shell are added.
    /// </summary>
    [DefaultExecutionOrder(150)]
    public sealed class SpaceStarVisual : MonoBehaviour
    {
        Material _photo, _corona;
        Transform _shell;
        float _radius = 1f;

        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int BrightId = Shader.PropertyToID("_Brightness");
        static readonly int GranId = Shader.PropertyToID("_Granulation");
        static readonly int GlowId = Shader.PropertyToID("_Glow");
        static readonly int LodId = Shader.PropertyToID("_Lod");

        /// <summary>Hook the star sphere after it is built. Safe to call more than once.</summary>
        public static void Attach(SpaceAnchor star, Color photosphere)
        {
            if (star == null) return;
            var root = star.transform;
            var vis = root.GetComponent<SpaceStarVisual>();
            if (vis == null) vis = root.gameObject.AddComponent<SpaceStarVisual>();
            vis.Build(photosphere);
        }

        void Build(Color photosphere)
        {
            var mr = GetComponentInChildren<MeshRenderer>();
            if (mr == null) return;
            _radius = Mathf.Max(1f, mr.transform.lossyScale.x * 0.5f);

            var plasma = Shader.Find("Xenoarch/StarPlasma");
            if (plasma != null)
            {
                if (_photo == null) _photo = new Material(plasma) { name = "Star Photosphere (runtime)", hideFlags = HideFlags.HideAndDontSave };
                _photo.SetColor(ColorId, photosphere);
                _photo.SetFloat(BrightId, 8f);
                _photo.SetFloat(GranId, 1f);
                _photo.SetFloat(LodId, 0f);
                mr.sharedMaterial = _photo;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.lightProbeUsage = LightProbeUsage.Off;
                mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            }

            var coronaSh = Shader.Find("Xenoarch/StarCorona");
            if (coronaSh == null) return;
            if (_shell == null)
            {
                var go = new GameObject("Corona");
                go.transform.SetParent(mr.transform, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one * 1.45f;
                var filter = mr.GetComponent<MeshFilter>();
                go.AddComponent<MeshFilter>().sharedMesh = filter != null ? filter.sharedMesh : null;
                var smr = go.AddComponent<MeshRenderer>();
                smr.shadowCastingMode = ShadowCastingMode.Off;
                smr.receiveShadows = false;
                smr.lightProbeUsage = LightProbeUsage.Off;
                smr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                _shell = go.transform;
                _corona = new Material(coronaSh) { name = "Star Corona (runtime)", hideFlags = HideFlags.HideAndDontSave };
                smr.sharedMaterial = _corona;
            }
            if (_corona != null)
            {
                _corona.SetColor(ColorId, photosphere * new Color(1.05f, 0.75f, 0.35f, 1f));
                _corona.SetFloat(GlowId, 1.6f);
                _corona.SetFloat(LodId, 0f);
            }
        }

        void LateUpdate()
        {
            var cam = Camera.main;
            var rig = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.CameraRig : null;
            if (rig != null && rig.SpaceCamera != null && rig.SpaceCamera.enabled) cam = rig.SpaceCamera;
            if (cam == null) return;
            float dist = Vector3.Distance(cam.transform.position, transform.position);
            float ang = Mathf.Atan2(_radius, Mathf.Max(1f, dist)); // radians, half-angle ~ radius/dist
            // Full detail inside ~2.5 deg apparent radius; fade out by ~0.15 deg.
            float lod = 1f - Mathf.InverseLerp(0.0026f, 0.044f, ang);
            lod = Mathf.Clamp01(lod);
            if (_photo != null) _photo.SetFloat(LodId, lod);
            if (_corona != null)
            {
                _corona.SetFloat(LodId, lod);
                if (_shell != null && _shell.gameObject.activeSelf != (lod < 0.97f))
                    _shell.gameObject.SetActive(lod < 0.97f);
            }
        }

        void OnDestroy()
        {
            if (_photo != null) Destroy(_photo);
            if (_corona != null) Destroy(_corona);
        }
    }
}
