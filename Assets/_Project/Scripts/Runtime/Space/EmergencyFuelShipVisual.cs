using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Emergency fuel ship visual (Anthony, 4 Dec 2026, t1013u/t1014u; 6 Dec 2026, t1186u): a runtime instance of
    /// SpaceFlightSettings.emergencyFuel.freighterPrefab (default Isabella_FuelShip) flies in and holds at a standoff
    /// beside the flown vehicle, pumps for pumpSeconds, then departs. The prefab asset is never touched. On the instance
    /// every script is disabled, rigidbodies are kinematic and every collider ignores the vehicle's colliders, so it can
    /// never shove the ship or shuttle.
    /// The chase camera only renders the space layer, so the instance (and every child) is moved onto that layer and
    /// given the space-lit rendering mask; it is not parented under the live ship (whose cabin is hidden in 3P).
    /// It keeps its own world-space pose, follows <see cref="SpaceFloatingOrigin.Shifted"/>, and eases toward the
    /// standoff when the vehicle moves instead of locking to it each frame.
    /// </summary>
    public sealed class EmergencyFuelShipVisual : MonoBehaviour
    {
        Transform _target;
        SpaceFlightSettings.EmergencyFuelSettings _cfg;
        Action _onPumped;
        GameObject _ship;
        float _side;
        SpaceFloatingOrigin _origin;
        Vector3 _anchor;

        public static void Run(GameObject prefab, Transform target, SpaceFlightSettings.EmergencyFuelSettings cfg, Action onPumped)
        {
            var go = new GameObject("EmergencyFuelShip (runtime)");
            var d = SpaceFlightDirector.Instance;
            if (d != null && d.SpaceScene.IsValid() && d.SpaceScene.isLoaded)
                SceneManager.MoveGameObjectToScene(go, d.SpaceScene);
            var v = go.AddComponent<EmergencyFuelShipVisual>();
            v._target = target; v._cfg = cfg; v._onPumped = onPumped;
            v._ship = Instantiate(prefab, go.transform);
            v.Neutralise();
            v.ApplySpaceLayer();
            v.BindOrigin();
            v.StartCoroutine(v.Fly());
        }

        void Neutralise()
        {
            foreach (var mb in _ship.GetComponentsInChildren<MonoBehaviour>(true)) if (mb != null) mb.enabled = false;
            foreach (var rb in _ship.GetComponentsInChildren<Rigidbody>(true)) { rb.isKinematic = true; rb.detectCollisions = false; }
            var mine = _ship.GetComponentsInChildren<Collider>(true);
            var theirs = _target != null ? _target.root.GetComponentsInChildren<Collider>(true) : new Collider[0];
            foreach (var a in mine)
                foreach (var b in theirs)
                    if (a != null && b != null) Physics.IgnoreCollision(a, b, true);
            float mineHalf = HalfWidth(_ship.transform, _ship);
            float theirHalf = VehicleHalfWidth();
            float gap = _cfg.standoffDistance > 0.01f ? _cfg.standoffDistance : _cfg.dockOffsetMeters;
            _side = mineHalf + theirHalf + Mathf.Max(0f, gap);
        }

        float VehicleHalfWidth()
        {
            var d = SpaceFlightDirector.Instance;
            if (d != null && d.Builder != null && d.Builder.ShipModel != null)
                return Mathf.Max(1f, d.Builder.ShipModelHalfWidth);
            if (_target != null) return HalfWidth(_target, _target.root.gameObject);
            return 10f;
        }

        static float HalfWidth(Transform space, GameObject root)
        {
            var rs = root.GetComponentsInChildren<Renderer>(true);
            if (rs.Length == 0) return 5f;
            var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
            var ext = b.extents;
            return Mathf.Clamp(Mathf.Max(ext.x, ext.z) * 0.5f + Mathf.Min(ext.x, ext.z) * 0.5f, 1f, 2000f);
        }

        void ApplySpaceLayer()
        {
            int layer = 30;
            var s = SpaceFlightSettings.Active;
            if (s != null) layer = s.general.spaceLayer;
            ApplyLayer(transform, layer);
            foreach (var r in GetComponentsInChildren<Renderer>(true))
                if (r != null) r.renderingLayerMask |= SpaceSystemBuilder.SpaceLitRenderingLayer;
            foreach (var li in GetComponentsInChildren<Light>(true))
                if (li != null) li.cullingMask = 1 << layer;
        }

        static void ApplyLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++) ApplyLayer(t.GetChild(i), layer);
        }

        void BindOrigin()
        {
            var o = SpaceFloatingOrigin.Instance;
            if (o == _origin) return;
            UnbindOrigin();
            if (o == null) return;
            _origin = o;
            _origin.Shifted += OnOriginShifted;
        }

        void UnbindOrigin()
        {
            if (_origin != null) _origin.Shifted -= OnOriginShifted;
            _origin = null;
        }

        void OnOriginShifted(Vector3 delta)
        {
            transform.position += delta;
            _anchor += delta;
        }

        bool HasTarget
        {
            get
            {
                if (_target != null) return true;
                var o = SpaceFloatingOrigin.Instance;
                return o != null;
            }
        }

        void GetTargetPose(out Vector3 pos, out Quaternion rot)
        {
            var o = SpaceFloatingOrigin.Instance;
            if (o != null)
            {
                pos = o.FocusWorld;
                rot = o.FocusRotation;
                return;
            }
            if (_target != null)
            {
                pos = _target.position;
                rot = _target.rotation;
                return;
            }
            pos = transform.position;
            rot = transform.rotation;
        }

        Vector3 DockPos
        {
            get
            {
                GetTargetPose(out var p, out var r);
                return p + r * Vector3.right * _side;
            }
        }

        void FollowToward(Vector3 dock, Quaternion rot, float speed, bool clampLag)
        {
            float k = 1f - Mathf.Exp(-Mathf.Max(0.01f, speed) * Time.deltaTime);
            var pos = Vector3.Lerp(transform.position, dock, k);
            if (clampLag)
            {
                float maxLag = Mathf.Max(1f, _cfg.maxLagDistance);
                var off = pos - dock;
                float lag = off.magnitude;
                if (lag > maxLag) pos = dock + off * (maxLag / lag);
            }
            transform.SetPositionAndRotation(pos, Quaternion.Slerp(transform.rotation, rot, k));
        }

        IEnumerator Fly()
        {
            float far = Mathf.Max(10f, _cfg.approachDistance);
            GetTargetPose(out var tPos, out var tRot);
            Vector3 startOff = (tRot * (Vector3.forward + Vector3.right)).normalized * far;
            if (startOff.sqrMagnitude < 1f) startOff = tRot * Vector3.forward * far;
            transform.SetPositionAndRotation(DockPos + startOff, tRot);

            float t = 0f, dur = Mathf.Max(0.5f, _cfg.approachSeconds);
            float speed = Mathf.Max(0.05f, _cfg.followSpeed);
            while (t < dur && HasTarget)
            {
                t += Time.deltaTime;
                BindOrigin();
                GetTargetPose(out _, out var rot);
                // Tightening follow so the ship still arrives within approachSeconds, without a rigid lock.
                float tighten = Mathf.SmoothStep(speed, Mathf.Max(speed, 8f), Mathf.Clamp01(t / dur));
                FollowToward(DockPos, rot, tighten, false);
                yield return null;
            }

            if (HasTarget && !_cfg.approachOnArrival)
            {
                GetTargetPose(out _, out var snapRot);
                transform.SetPositionAndRotation(DockPos, snapRot);
            }

            t = 0f;
            while (t < _cfg.pumpSeconds && HasTarget)
            {
                t += Time.deltaTime;
                BindOrigin();
                GetTargetPose(out _, out var rot);
                FollowToward(DockPos, rot, speed, true);
                yield return null;
            }
            try { _onPumped?.Invoke(); } catch (Exception e) { Debug.LogException(e); }
            _onPumped = null;
            t = 0f; dur = Mathf.Max(0.5f, _cfg.departSeconds);
            _anchor = transform.position;
            Vector3 fwd = transform.forward;
            while (t < dur)
            {
                t += Time.deltaTime;
                BindOrigin();
                float k = t / dur;
                transform.position = _anchor + fwd * (k * k * far);
                yield return null;
            }
            Destroy(gameObject);
        }

        void OnDestroy()
        {
            UnbindOrigin();
            if (_onPumped != null) { var a = _onPumped; _onPumped = null; a(); }
        }
    }
}