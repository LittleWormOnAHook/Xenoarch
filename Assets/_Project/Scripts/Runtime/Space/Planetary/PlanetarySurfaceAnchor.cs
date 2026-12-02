using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Planetary
{
    /// <summary>
    /// Safe planet-relative anchoring for things left on the surface (deployed equipment, excavation props). Stores a
    /// stable planet coordinate (planet-frame unit direction + height above the authoritative surface + planet-frame
    /// rotation). While no collision patch covers it, its Rigidbody is held kinematic and it is re-seated on that
    /// coordinate every frame, so it can never fall through the planet when the rolling collider moves away; physics
    /// resumes once a patch covers it again.
    /// </summary>
    [DefaultExecutionOrder(-150)]
    public sealed class PlanetarySurfaceAnchor : MonoBehaviour
    {
        public PlanetaryLocalCollider planet;
        [Tooltip("Height of the pivot above the surface (m), captured on Capture().")]
        public double heightAboveSurface;
        public double3 planetDirection = new double3(0, 1, 0);
        public quaternion planetRotation = quaternion.identity;
        public bool captured;

        Rigidbody _rb;
        bool _forcedKinematic;
        double _surfaceRadius;
        float _nextCheck;

        void Awake() => _rb = GetComponent<Rigidbody>();

        /// <summary>Record the current pose as the persistent planet-relative coordinate.</summary>
        public void Capture()
        {
            if (planet == null) planet = Nearest(transform.position);
            if (planet == null || !planet.Ready) return;
            var frame = planet.Frame;
            planetDirection = planet.PlanetDirection(transform.position);
            _surfaceRadius = planet.Source.SampleSurfaceRadius(planetDirection);
            double r = math.length((double3)(float3)frame.InverseTransformPoint(transform.position));
            heightAboveSurface = r - _surfaceRadius;
            planetRotation = math.mul(math.inverse((quaternion)frame.rotation), (quaternion)transform.rotation);
            captured = true;
        }

        void LateUpdate()
        {
            if (!captured || planet == null || !planet.Ready) return;
            bool covered = planet.Covers(transform.position, 2f);
            if (!covered)
            {
                if (_rb != null && !_rb.isKinematic) { _rb.isKinematic = true; _forcedKinematic = true; }
                Seat();
            }
            else if (_forcedKinematic && Time.unscaledTime >= _nextCheck)
            {
                _nextCheck = Time.unscaledTime + 0.25f;
                Seat();
                if (_rb != null) _rb.isKinematic = false;
                _forcedKinematic = false;
            }
        }

        void Seat()
        {
            var frame = planet.Frame;
            if (_surfaceRadius <= 0.0) _surfaceRadius = planet.Source.SampleSurfaceRadius(planetDirection);
            var local = planetDirection * (_surfaceRadius + heightAboveSurface);
            transform.SetPositionAndRotation(frame.TransformPoint((Vector3)(float3)local),
                frame.rotation * (Quaternion)planetRotation);
        }

        static PlanetaryLocalCollider Nearest(Vector3 p)
        {
            PlanetaryLocalCollider best = null;
            float bestD = float.MaxValue;
            var all = PlanetaryLocalCollider.All;
            for (int i = 0; i < all.Count; i++)
            {
                var c = all[i];
                if (c == null || c.Frame == null) continue;
                float d = (c.Frame.position - p).sqrMagnitude;
                if (d < bestD) { bestD = d; best = c; }
            }
            return best;
        }
    }
}
