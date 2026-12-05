using System;
using System.Collections;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Emergency fuel ship visual (Anthony, 4 Dec 2026, t1013u/t1014u): a runtime instance of
    /// SpaceFlightSettings.emergencyFuel.freighterPrefab (default Isabella_FuelShip) flies in, matches the flown
    /// vehicle's orientation and holds side by side at dockOffsetMeters, pumps for pumpSeconds, then departs.
    /// The prefab asset is never touched. On the instance every script is disabled, rigidbodies are kinematic and
    /// every collider ignores the vehicle's colliders, so it can never shove the ship or shuttle.
    /// </summary>
    public sealed class EmergencyFuelShipVisual : MonoBehaviour
    {
        Transform _target;
        SpaceFlightSettings.EmergencyFuelSettings _cfg;
        Action _onPumped;
        GameObject _ship;
        float _side;

        public static void Run(GameObject prefab, Transform target, SpaceFlightSettings.EmergencyFuelSettings cfg, Action onPumped)
        {
            var go = new GameObject("EmergencyFuelShip (runtime)");
            var v = go.AddComponent<EmergencyFuelShipVisual>();
            v._target = target; v._cfg = cfg; v._onPumped = onPumped;
            v._ship = Instantiate(prefab, go.transform);
            v.Neutralise();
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
            float theirHalf = _target != null ? HalfWidth(_target, _target.root.gameObject) : 10f;
            _side = mineHalf + theirHalf + Mathf.Max(0f, _cfg.dockOffsetMeters);
        }

        static float HalfWidth(Transform space, GameObject root)
        {
            var rs = root.GetComponentsInChildren<Renderer>(true);
            if (rs.Length == 0) return 5f;
            var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
            var ext = b.extents;
            return Mathf.Clamp(Mathf.Max(ext.x, ext.z) * 0.5f + Mathf.Min(ext.x, ext.z) * 0.5f, 1f, 2000f);
        }

        Vector3 DockPos => _target.position + _target.right * _side;

        IEnumerator Fly()
        {
            float far = Mathf.Max(10f, _cfg.approachDistance);
            Vector3 startOff = (_target.forward + _target.right) .normalized * far;
            float t = 0f, dur = Mathf.Max(0.5f, _cfg.approachSeconds);
            while (t < dur && _target != null)
            {
                t += Time.deltaTime;
                float k = Mathf.SmoothStep(0f, 1f, t / dur);
                transform.SetPositionAndRotation(Vector3.Lerp(DockPos + startOff, DockPos, k), _target.rotation);
                yield return null;
            }
            t = 0f;
            while (t < _cfg.pumpSeconds && _target != null)
            {
                t += Time.deltaTime;
                transform.SetPositionAndRotation(DockPos, _target.rotation);
                yield return null;
            }
            try { _onPumped?.Invoke(); } catch (Exception e) { Debug.LogException(e); }
            _onPumped = null;
            t = 0f; dur = Mathf.Max(0.5f, _cfg.departSeconds);
            Vector3 p0 = transform.position, fwd = transform.forward;
            while (t < dur)
            {
                t += Time.deltaTime;
                float k = t / dur;
                transform.position = p0 + fwd * (k * k * far);
                yield return null;
            }
            Destroy(gameObject);
        }

        void OnDestroy() { if (_onPumped != null) { var a = _onPumped; _onPumped = null; a(); } }
    }
}