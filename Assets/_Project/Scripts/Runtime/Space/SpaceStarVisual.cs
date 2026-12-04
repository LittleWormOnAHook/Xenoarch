using DMI.Xenoarch.Galaxy;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Runtime look of the in-system 3D star: the HDR photosphere (Xenoarch/StarPlasma), one camera-facing glow
    /// billboard (Xenoarch/StarCorona: white-hot core fading to a warm orange corona, looping prominence arches,
    /// analytic falloff to zero at the quad edge) and a URP lens flare. The star mesh itself is not replaced; only
    /// its material and a glow quad are added. Generic: tinted by the star colour, sized from the star's own radius.
    /// </summary>
    [DefaultExecutionOrder(250)]
    public sealed class SpaceStarVisual : MonoBehaviour
    {
        /// <summary>Glow quad half-width in star radii (matches the shader's _QuadScale).</summary>
        const float GlowQuadScale = 7f;
        /// <summary>Smallest glow radius (rad, half-angle) so a far star stays a soft round point.</summary>
        const float MinGlowHalfAngle = 0.003f;

        Material _photo, _glowMat;
        Transform _photoTf, _glowTf, _flareTf;
        MeshRenderer _glowMr;
        LensFlareComponentSRP _flare;
        float _radius = 1f;

        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int BrightId = Shader.PropertyToID("_Brightness");
        static readonly int GranId = Shader.PropertyToID("_Granulation");
        static readonly int GlowId = Shader.PropertyToID("_Glow");
        static readonly int LodId = Shader.PropertyToID("_Lod");
        static readonly int QuadId = Shader.PropertyToID("_QuadScale");
        static readonly int ProminenceId = Shader.PropertyToID("_Prominence");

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

            EnsureGlow(photosphere);
            EnsureFlare();
        }

        MeshRenderer FindPhotosphere()
        {
            foreach (var r in GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r == null) continue;
                string n = r.gameObject.name;
                if (n == "Star Glow" || n == "Star Flare") continue;
                return r;
            }
            return null;
        }

        void EnsureGlow(Color tint)
        {
            var sh = Shader.Find("Xenoarch/StarCorona");
            if (sh == null) return;
            if (_glowTf == null)
            {
                // Not parented: the anchor rescales every frame (impostors) and the quad is sized here in world units.
                var go = new GameObject("Star Glow");
                go.layer = gameObject.layer;
                SceneManager.MoveGameObjectToScene(go, gameObject.scene);
                go.AddComponent<MeshFilter>().sharedMesh = SunDirector.SharedQuad();
                _glowMr = go.AddComponent<MeshRenderer>();
                _glowMr.shadowCastingMode = ShadowCastingMode.Off;
                _glowMr.receiveShadows = false;
                _glowMr.lightProbeUsage = LightProbeUsage.Off;
                _glowMr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                _glowTf = go.transform;
                _glowMat = new Material(sh) { name = "Star Glow (runtime)", hideFlags = HideFlags.HideAndDontSave };
                _glowMr.sharedMaterial = _glowMat;
            }
            _glowMat.SetColor(ColorId, tint);
            _glowMat.SetFloat(GlowId, 3.2f);
            _glowMat.SetFloat(QuadId, GlowQuadScale);
            _glowMat.SetFloat(ProminenceId, 1f);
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
            Vector3 center = _photoTf.position;
            float dist = Vector3.Distance(cam.transform.position, center);
            float ang = Mathf.Atan2(_radius, Mathf.Max(1f, dist)); // radians, half-angle ~ radius/dist
            // Photosphere detail: full inside ~2.5 deg apparent radius; fades out by ~0.15 deg.
            float lod = Mathf.Clamp01(1f - Mathf.InverseLerp(0.0026f, 0.044f, ang));
            if (_photo != null) _photo.SetFloat(LodId, lod);

            // Glow billboard: faces the camera, sized in star radii (never smaller than a soft point).
            if (_glowTf != null)
            {
                bool glowOn = !SunDirector.Hidden;
                if (_glowMr.enabled != glowOn) _glowMr.enabled = glowOn;
                if (glowOn)
                {
                    float effR = Mathf.Max(_radius, dist * Mathf.Tan(MinGlowHalfAngle));
                    _glowTf.SetPositionAndRotation(center, cam.transform.rotation);
                    _glowTf.localScale = Vector3.one * (2f * GlowQuadScale * effR);
                }
            }

            bool showFlare = _flare != null
                && !SunDirector.Hidden
                && !SpaceArrivalGate.HideSpaceLayer
                && flight != null && flight.SpaceViewShown;
            if (_flare != null && _flare.enabled != showFlare) _flare.enabled = showFlare;
            if (!showFlare || _flareTf == null) return;

            // Sit just in front of the photosphere so the star's own depth does not occlude the flare.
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
            if (_glowMat != null) Destroy(_glowMat);
            if (_glowTf != null) Destroy(_glowTf.gameObject);
        }
    }
}
