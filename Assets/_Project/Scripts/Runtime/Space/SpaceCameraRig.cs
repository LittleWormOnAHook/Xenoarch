using System.Collections.Generic;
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
            rig._spaceData.renderPostProcessing = false;
            rig._spaceData.renderShadows = false;
            return rig;
        }

        public bool Bound => Interior != null;

        public void Bind(Camera interior)
        {
            if (interior == null || interior == Interior) return;
            Unbind();
            Interior = interior;
            _interiorData = interior.GetUniversalAdditionalCameraData();
            _prevType = _interiorData.renderType;
            _prevMask = interior.cullingMask;
            interior.cullingMask &= ~(1 << _layer);
            // The interior camera's own overlays (UI / inspector cameras) move onto the space camera's stack after it.
            _movedOverlays.Clear();
            if (_prevType == CameraRenderType.Base) _movedOverlays.AddRange(_interiorData.cameraStack);
            _interiorData.cameraStack.Clear();
            _interiorData.renderType = CameraRenderType.Overlay;
            _spaceData.cameraStack.Clear();
            _spaceData.cameraStack.Add(interior);
            foreach (var c in _movedOverlays) if (c != null) _spaceData.cameraStack.Add(c);
            SpaceCamera.targetDisplay = interior.targetDisplay;

            // Cockpit basis: the helm's window direction is the ship's nose.
            var helm = FindAnyObjectByType<DMI.Xenoarch.Ship.CockpitHelm>();
            var fwd = helm != null && helm.windowDirection.sqrMagnitude > 0.01f ? helm.windowDirection : Vector3.forward;
            fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            _interiorBasisInv = Quaternion.Inverse(Quaternion.LookRotation(fwd.normalized, Vector3.up));
            _interiorPivot = helm != null ? helm.transform.position : interior.transform.position;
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

        void OnDestroy() => Unbind();

        void LateUpdate()
        {
            var main = Camera.main;
            if (main != null && main != SpaceCamera && main != Interior) Bind(main);
            if (Interior == null) { SpaceCamera.enabled = false; return; }
            SpaceCamera.enabled = true;
            var o = SpaceFloatingOrigin.Instance;
            var s = SpaceFlightSettings.Active;
            SpaceCamera.fieldOfView = Interior.fieldOfView;
            SpaceCamera.nearClipPlane = s.scale.cameraNear;
            SpaceCamera.farClipPlane = SpaceFlightMath.SpaceCameraFar(s.scale.impostorDistance);
            var shipRot = o != null ? o.FocusRotation : Quaternion.identity;
            var shipPos = o != null ? o.FocusWorld : Vector3.zero;
            var it = Interior.transform;
            SpaceCamera.transform.SetPositionAndRotation(
                shipPos + shipRot * (_interiorBasisInv * (it.position - _interiorPivot)),
                shipRot * _interiorBasisInv * it.rotation);
        }
    }
}
