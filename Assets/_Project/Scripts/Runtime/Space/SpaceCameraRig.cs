using System.Collections.Generic;
using DMI.Xenoarch.Core;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// F1 camera stack. A base "space camera" in the Space_System scene renders only the space layer (with the sky);
    /// the existing interior / cockpit camera (Camera.main) becomes an overlay on top of it, so the windows look out at
    /// real space. The space camera copies the interior camera's FOV and its pose relative to the cockpit (helm window
    /// direction = ship nose), multiplied by the ship's space rotation, so there is no parallax mismatch. Everything is
    /// restored exactly on <see cref="Unbind"/> (render type, culling mask, its own overlay stack).
    /// </summary>
    [DefaultExecutionOrder(200)]
    public sealed class SpaceCameraRig : MonoBehaviour
    {
        public Camera SpaceCamera { get; private set; }
        public Camera Interior { get; private set; }

        UniversalAdditionalCameraData _spaceData, _interiorData;
        CameraRenderType _prevType;
        int _prevMask;
        readonly List<Camera> _movedOverlays = new List<Camera>();
        int _layer;
        Quaternion _interiorBasisInv = Quaternion.identity;
        Vector3 _interiorPivot;
        bool _thirdPerson;
        Vector3 _chasePos;
        Quaternion _chaseRot = Quaternion.identity;
        float _chaseFov = 65f;

        /// <summary>F2: 3P chase view. The interior camera stays in the stack (post-processing, UI overlays) but draws
        /// nothing; the space camera takes the pose given by <see cref="SetChasePose"/>.</summary>
        public bool ThirdPerson => _thirdPerson;
        /// <summary>The chase pose is the shuttle's cockpit eye (not an exterior chase camera): aim along the nose, not the camera.</summary>
        public bool ChaseFirstPerson { get; set; }
        /// <summary>Inverse of the helm's interior basis: interior → space rotation is FocusRotation · this.</summary>
        public Quaternion InteriorBasisInverse => _interiorBasisInv;
        /// <summary>Interior pivot (helm) the space camera is mapped about.</summary>
        public Vector3 InteriorPivot => _interiorPivot;
        public void SetThirdPerson(bool on)
        {
            _thirdPerson = on;
            if (Interior != null) Interior.cullingMask = on ? 0 : (_prevMask & ~(1 << _layer));
        }
        public void SetChasePose(Vector3 position, Quaternion rotation, float fov) { _chasePos = position; _chaseRot = rotation; _chaseFov = fov; }

        public static SpaceCameraRig Create(Transform parent, int layer)
        {
            var go = new GameObject("Space Camera");
            go.transform.SetParent(parent, false);
            go.layer = layer;
            var rig = go.AddComponent<SpaceCameraRig>();
            rig._layer = layer;
            rig.SpaceCamera = go.AddComponent<Camera>();
            rig.SpaceCamera.cullingMask = 1 << layer;
            rig.SpaceCamera.clearFlags = CameraClearFlags.Skybox;
            rig.SpaceCamera.depth = -10f;
            rig._spaceData = rig.SpaceCamera.GetUniversalAdditionalCameraData();
            rig._spaceData.renderType = CameraRenderType.Base;
            rig._spaceData.renderPostProcessing = true;
            rig._spaceData.renderShadows = false;
            rig.ApplyMilkyWaySky();
            return rig;
        }

        public bool Bound => Interior != null;

        public void Bind(Camera interior)
        {
            if (interior == null || interior == Interior) return;
            if (_spaceData == null && SpaceCamera != null)
                _spaceData = SpaceCamera.GetUniversalAdditionalCameraData();
            if (_spaceData == null) return;
            Unbind();
            Interior = interior;
            _interiorData = interior.GetUniversalAdditionalCameraData();
            _prevType = _interiorData.renderType;
            _prevMask = interior.cullingMask;
            interior.cullingMask = _thirdPerson ? 0 : (_prevMask & ~(1 << _layer));
            // The interior camera's own overlays (UI / inspector cameras) move onto the space camera's stack after it.
            _movedOverlays.Clear();
            if (_prevType == CameraRenderType.Base) _movedOverlays.AddRange(_interiorData.cameraStack);
            _interiorData.cameraStack.Clear();
            _interiorData.renderType = CameraRenderType.Overlay;
            _spaceData.cameraStack.Clear();
            _spaceData.cameraStack.Add(interior);
            foreach (var c in _movedOverlays) if (c != null) _spaceData.cameraStack.Add(c);
            SpaceCamera.targetDisplay = interior.targetDisplay;
            SyncFromInterior();

            // Cockpit basis: the helm's window direction is the ship's nose.
            var helm = FindAnyObjectByType<DMI.Xenoarch.Ship.CockpitHelm>();
            var fwd = helm != null && helm.windowDirection.sqrMagnitude > 0.01f ? helm.windowDirection : Vector3.forward;
            fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            _interiorBasisInv = Quaternion.Inverse(Quaternion.LookRotation(fwd.normalized, Vector3.up));
            _interiorPivot = helm != null ? helm.transform.position : interior.transform.position;
        }

        /// <summary>SpaceCamera is the URP Base camera in the stack, so it owns post-processing for the
        /// combined interior+space image. Keep its volume mask/trigger and HDR flag matched to Interior
        /// so 1P helm uses the same Ship_Starter volume as walking (VP_CC_Profile_A_2018, Default layer).</summary>
        void SyncFromInterior()
        {
            if (_spaceData == null || _interiorData == null || Interior == null || SpaceCamera == null) return;
            _spaceData.volumeLayerMask = _interiorData.volumeLayerMask;
            _spaceData.volumeTrigger = _interiorData.volumeTrigger != null
                ? _interiorData.volumeTrigger
                : Interior.transform;
            SpaceCamera.allowHDR = Interior.allowHDR;
        }

        public void Unbind()
        {
            if (Interior != null && _interiorData != null)
            {
                _interiorData.renderType = _prevType;
                Interior.cullingMask = _prevMask;
                _interiorData.cameraStack.Clear();
                foreach (var c in _movedOverlays) if (c != null) _interiorData.cameraStack.Add(c);
            }
            if (_spaceData != null) _spaceData.cameraStack.Clear();
            _movedOverlays.Clear();
            Interior = null; _interiorData = null;
        }

        /// <summary>Add or update the per-camera Milky Way skybox. Uses Unity's overloaded null check
        /// (the <c>??</c> operator does not) so a missing component cannot throw mid-Create and leave
        /// the interior camera stuck as an overlay with no base stack.</summary>
        void ApplyMilkyWaySky()
        {
            if (SpaceCamera == null) return;
            SpaceCamera.clearFlags = CameraClearFlags.Skybox;
            var sky = GetComponent<Skybox>();
            if (sky == null) sky = gameObject.AddComponent<Skybox>();
            var milky = ResolveMilkyWaySky();
            if (sky != null && milky != null && sky.material != milky) sky.material = milky;
        }

        /// <summary>Milky Way-only backdrop for the space camera. Painted orbit skies (Earth-like kit skies)
        /// stay off this camera; real planets are the in-scene bodies.</summary>
        public static Material ResolveMilkyWaySky()
        {
            var session = XenoarchRuntime.Session;
            var cfg = session != null ? session.Config : null;
            if (cfg == null)
            {
                var loaded = Resources.Load<XenoarchConfig>("XenoarchConfig");
                cfg = loaded;
            }
            if (cfg != null && cfg.defaultSpaceSkybox != null) return cfg.defaultSpaceSkybox;
            var sys = session != null ? session.Exploration?.CurrentSystem : null;
            if (sys != null && sys.spaceSkybox != null) return sys.spaceSkybox;
            return null;
        }

        void OnDestroy() => Unbind();

        void LateUpdate()
        {
            var main = Camera.main;
            if (main != null && main != SpaceCamera && main != Interior) Bind(main);
            if (Interior == null) { SpaceCamera.enabled = false; return; }
            SpaceCamera.enabled = true;
            // t770: 1P FTL preload builds the destination behind the tunnel; draw only the sky until the drop-out reveal.
            // 3P keeps the space layer on so the exterior ship (and the tunnel, which is on this layer) stay visible.
            int mask = (SpaceArrivalGate.HideSpaceLayer && !_thirdPerson) ? 0 : 1 << _layer;
            if (SpaceCamera.cullingMask != mask) SpaceCamera.cullingMask = mask;
            SyncFromInterior();
            var o = SpaceFloatingOrigin.Instance;
            var s = SpaceFlightSettings.Active;
            SpaceCamera.nearClipPlane = s.scale.cameraNear;
            float far = SpaceFlightMath.SpaceCameraFar(s.scale.impostorDistance);
            // Cover the 5x-radius close-up swap (~300 km from centre) so the matched-radius moon is never clipped.
            far = Mathf.Max(far, TonysMoonApproach.ApproachShellMeters + TonysMoonApproach.CloseUpRadiusMeters + 50000f);
            SpaceCamera.farClipPlane = far;
            ApplyMilkyWaySky();
            if (_thirdPerson)
            {
                SpaceCamera.fieldOfView = _chaseFov;
                SpaceCamera.transform.SetPositionAndRotation(_chasePos, _chaseRot);
                return;
            }
            SpaceCamera.fieldOfView = Interior.fieldOfView;
            var shipRot = o != null ? o.FocusRotation : Quaternion.identity;
            var shipPos = o != null ? o.FocusWorld : Vector3.zero;
            var it = Interior.transform;
            SpaceCamera.transform.SetPositionAndRotation(
                shipPos + shipRot * (_interiorBasisInv * (it.position - _interiorPivot)),
                shipRot * _interiorBasisInv * it.rotation);
        }
    }
}
