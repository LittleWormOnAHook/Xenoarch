using DMI.Xenoarch.Galaxy;
using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Runtime photosphere, corona / prominence shells, and a URP lens flare on the in-system 3D star.
    /// The star mesh itself is not replaced; only its material and child shells / flare are added.
    /// Distance LOD keeps a far star cheap. Radius is recomputed each frame so impostor scaling stays correct.
    /// </summary>
    [DefaultExecutionOrder(250)]
    public sealed class SpaceStarVisual : MonoBehaviour
    {
        const float InnerCoronaScale = 1.55f;
        const float OuterCoronaScale = 2.8f;

        Material _photo, _corona, _outer;
        Transform _photoTf, _shell, _outerShell, _flareTf;
        LensFlareComponentSRP _flare;
        float _radius = 1f;

        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int BrightId = Shader.PropertyToID("_Brightness");
        static readonly int GranId = Shader.PropertyToID("_Granulation");
        static readonly int GlowId = Shader.PropertyToID("_Glow");
        static readonly int LodId = Shader.PropertyToID("_Lod");
        static readonly int InnerId = Shader.PropertyToID("_InnerRatio");
        static readonly int ProminenceId = Shader.PropertyToID("_Prominence");
        static readonly int StreamersId = Shader.PropertyToID("_Streamers");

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
            var mr = FindPhotosphere();
            if (mr == null) return;
            _photoTf = mr.transform;
            _radius = Mathf.Max(1f, _photoTf.lossyScale.x * 0.5f);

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
            if (coronaSh != null)
            {
                EnsureShell(ref _shell, ref _corona, coronaSh, mr, "Corona", InnerCoronaScale);
                if (_corona != null)
                {
                    _corona.SetColor(ColorId, photosphere * new Color(1.15f, 0.72f, 0.32f, 1f));
                    _corona.SetFloat(GlowId, 2.2f);
                    _corona.SetFloat(LodId, 0f);
                    if (_corona.HasProperty(InnerId)) _corona.SetFloat(InnerId, 1f / InnerCoronaScale);
                    if (_corona.HasProperty(ProminenceId)) _corona.SetFloat(ProminenceId, 1.35f);
                    if (_corona.HasProperty(StreamersId)) _corona.SetFloat(StreamersId, 0.85f);
                }

                EnsureShell(ref _outerShell, ref _outer, coronaSh, mr, "Outer Corona", OuterCoronaScale);
                if (_outer != null)
                {
                    _outer.SetColor(ColorId, photosphere * new Color(1.0f, 0.78f, 0.55f, 1f));
                    _outer.SetFloat(GlowId, 1.1f);
                    _outer.SetFloat(LodId, 0f);
                    if (_outer.HasProperty(InnerId)) _outer.SetFloat(InnerId, 1f / OuterCoronaScale);
                    if (_outer.HasProperty(ProminenceId)) _outer.SetFloat(ProminenceId, 0.25f);
                    if (_outer.HasProperty(StreamersId)) _outer.SetFloat(StreamersId, 1.4f);
                }
            }

            EnsureFlare();
        }

        MeshRenderer FindPhotosphere()
        {
            foreach (var r in GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r == null) continue;
                string n = r.gameObject.name;
                if (n == "Corona" || n == "Outer Corona" || n == "Star Flare") continue;
                return r;
            }
            return null;
        }

        void EnsureShell(ref Transform shell, ref Material mat, Shader sh, MeshRenderer photo, string name, float scale)
        {
            if (shell == null)
            {
                var existing = photo.transform.Find(name);
                var go = existing != null ? existing.gameObject : new GameObject(name);
                go.layer = photo.gameObject.layer;
                go.transform.SetParent(photo.transform, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one * scale;
                var filter = go.GetComponent<MeshFilter>();
                if (filter == null) filter = go.AddComponent<MeshFilter>();
                var src = photo.GetComponent<MeshFilter>();
                filter.sharedMesh = src != null ? src.sharedMesh : null;
                var smr = go.GetComponent<MeshRenderer>();
                if (smr == null) smr = go.AddComponent<MeshRenderer>();
                smr.shadowCastingMode = ShadowCastingMode.Off;
                smr.receiveShadows = false;
                smr.lightProbeUsage = LightProbeUsage.Off;
                smr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                shell = go.transform;
                mat = new Material(sh) { name = "Star " + name + " (runtime)", hideFlags = HideFlags.HideAndDontSave };
                smr.sharedMaterial = mat;
            }
            else
            {
                shell.localScale = Vector3.one * scale;
            }
        }

        void EnsureFlare()
        {
            if (_flareTf != null && _flare != null) return;
            var existing = transform.Find("Star Flare");
            var go = existing != null ? existing.gameObject : new GameObject("Star Flare");
            go.layer = gameObject.layer;
            go.transform.SetParent(transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            _flareTf = go.transform;
            _flare = go.GetComponent<LensFlareComponentSRP>();
            if (_flare == null) _flare = go.AddComponent<LensFlareComponentSRP>();
            _flare.lensFlareData = SunDirector.SharedFlareData();
            _flare.useOcclusion = true;
            _flare.occlusionRadius = 0.5f;
            _flare.sampleCount = 24;
            _flare.allowOffScreen = false;
            _flare.attenuationByLightShape = false;
            _flare.environmentOcclusion = false;
            _flare.lightOverride = null;
            // Default curves die at 100 m; a system star can be far even as an impostor.
            _flare.maxAttenuationDistance = 1e12f;
            _flare.maxAttenuationScale = 1e12f;
            _flare.distanceAttenuationCurve = AnimationCurve.Constant(0f, 1f, 1f);
            _flare.scaleByDistanceCurve = AnimationCurve.Constant(0f, 1f, 1f);
        }

        void LateUpdate()
        {
            var cam = Camera.main;
            var flight = SpaceFlightDirector.Instance;
            var rig = flight != null ? flight.CameraRig : null;
            if (rig != null && rig.SpaceCamera != null && rig.SpaceCamera.enabled) cam = rig.SpaceCamera;
            if (cam == null || _photoTf == null) return;

            _radius = Mathf.Max(1f, _photoTf.lossyScale.x * 0.5f);
            float dist = Vector3.Distance(cam.transform.position, _photoTf.position);
            float ang = Mathf.Atan2(_radius, Mathf.Max(1f, dist)); // radians, half-angle ~ radius/dist
            // Full detail inside ~2.5 deg apparent radius; fade out by ~0.15 deg.
            float lod = 1f - Mathf.InverseLerp(0.0026f, 0.044f, ang);
            lod = Mathf.Clamp01(lod);
            if (_photo != null) _photo.SetFloat(LodId, lod);

            bool coronaOn = lod < 0.97f;
            if (_corona != null)
            {
                _corona.SetFloat(LodId, lod);
                if (_shell != null && _shell.gameObject.activeSelf != coronaOn)
                    _shell.gameObject.SetActive(coronaOn);
            }
            if (_outer != null)
            {
                _outer.SetFloat(LodId, Mathf.Clamp01(lod * 1.15f));
                bool outerOn = lod < 0.92f;
                if (_outerShell != null && _outerShell.gameObject.activeSelf != outerOn)
                    _outerShell.gameObject.SetActive(outerOn);
            }

            bool showFlare = _flare != null
                && !SunDirector.Hidden
                && !SpaceArrivalGate.HideSpaceLayer
                && flight != null && flight.SpaceViewShown;
            if (_flare != null && _flare.enabled != showFlare) _flare.enabled = showFlare;
            if (!showFlare || _flareTf == null) return;

            // Sit just in front of the photosphere so the star's own depth does not occlude the flare.
            Vector3 center = _photoTf.position;
            Vector3 toCam = cam.transform.position - center;
            float toCamDist = toCam.magnitude;
            if (toCamDist < 0.001f) return;
            Vector3 dir = toCam / toCamDist;
            float offset = Mathf.Min(_radius * 1.04f, Mathf.Max(0f, toCamDist - cam.nearClipPlane * 2f));
            _flareTf.position = center + dir * offset;
            _flare.occlusionOffset = Mathf.Max(0.05f, _radius * 0.02f);
            _flare.occlusionRadius = Mathf.Max(0.5f, _radius * 0.08f);

            float angDeg = ang * 2f * Mathf.Rad2Deg;
            _flare.scale = Mathf.Clamp(Mathf.Sqrt(angDeg / 0.533f), 0.4f, 2.8f);
            _flare.intensity = Mathf.Clamp(0.55f + 0.35f * (1f - lod), 0.45f, 1.2f);
        }

        void OnDestroy()
        {
            if (_photo != null) Destroy(_photo);
            if (_corona != null) Destroy(_corona);
            if (_outer != null) Destroy(_outer);
        }
    }
}
