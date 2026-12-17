// PFFoundation Phase 3 (2026-12-15, worktree only): ground collision for the free-flight test camera.
// Finding (Anthony t77u/t78u, source PffFlight.cs:83): the Phase 2 free flight moves the camera with cam.position += _vel * dt
// (no collider, Rigidbody or sweep), and F1's stock CW camera does the same, so the camera passes through terrain in every
// scene even where SGT colliders exist. This component runs after all movement each frame: it sweeps a 0.6 m sphere from
// last frame's position (kept planet-relative, so floating-origin snaps are harmless) to the new one, stops at the first
// collider and slides along it; and as a last resort it never lets the eye go below the AUTHORITATIVE PF surface (covers
// scenes or moments with no collider at all) unless AllowBelowSurface says the point is inside an excavation footprint.
// Added at runtime to PFF3_* scenes (and with -pff-grounded); Phase 2 scenes and PffFlight are unchanged.
using System;
using SpaceGraphicsToolkit.Landscape;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [DefaultExecutionOrder(10000)]
    public sealed class PffGroundedFlight : MonoBehaviour
    {
        public static bool Enabled = true;
        public static Func<Vector3, bool> AllowBelowSurface; // set by the excavation layer (inside a dig footprint)
        public float radius = 0.6f, skin = 0.05f;
        public static int Blocked, FloorPushes; public static float MinEyeAgl = 1e9f;
        SgtSphereLandscape _land; double3 _prevLocal; bool _has;
        readonly RaycastHit[] _hits = new RaycastHit[32];

        void Awake() { var s = PffArgs.Get("set.grounded"); if (s != null) Enabled = s != "0"; }

        void LateUpdate()
        {
            if (_land == null) _land = PffNav.Land != null ? PffNav.Land : FindAnyObjectByType<SgtSphereLandscape>();
            var cam = PffNav.Cam; if (_land == null || cam == null || !_land.IsActivated) { _has = false; return; }
            var tr = _land.transform;
            if (!Enabled || PffNav.Driving) { _has = false; return; }
            if (_has)
            {
                Vector3 from = tr.TransformPoint((float3)_prevLocal), to = cam.position, mv = to - from; float len = mv.magnitude;
                if (len > 1e-4f && len < 5000f)
                {
                    Vector3 pos = Sweep(from, mv, len, out Vector3 n);
                    if (n != Vector3.zero)
                    {
                        Blocked++;
                        Vector3 rest = Vector3.ProjectOnPlane(to - pos, n);
                        if (rest.sqrMagnitude > 1e-8f) pos = Sweep(pos, rest, rest.magnitude, out _);
                        cam.position = pos;
                    }
                }
            }
            // authoritative-surface floor (no collider needed)
            var l = tr.InverseTransformPoint(cam.position); double3 lp = new double3(l.x, l.y, l.z); double3 d = math.normalize(lp);
            double sc = tr.lossyScale.x; double surf = math.length(_land.GetLocalPoint(d * _land.Radius));
            float eye = (float)((math.length(lp) - surf) * sc); if (eye < MinEyeAgl) MinEyeAgl = eye;
            if (eye < radius && (AllowBelowSurface == null || !AllowBelowSurface(cam.position)))
            { cam.position = tr.TransformPoint((float3)(d * (surf + radius / sc))); FloorPushes++; }
            var e = tr.InverseTransformPoint(cam.position); _prevLocal = new double3(e.x, e.y, e.z); _has = true;
        }

        Vector3 Sweep(Vector3 from, Vector3 mv, float len, out Vector3 normal)
        {
            normal = Vector3.zero; var dir = mv / len;
            int n = Physics.SphereCastNonAlloc(from, radius, dir, _hits, len + skin, ~0, QueryTriggerInteraction.Ignore);
            float best = len + skin; int bi = -1;
            for (int i = 0; i < n; i++) { if (_hits[i].distance <= 0f) continue; if (_hits[i].collider.attachedRigidbody != null) continue; if (_hits[i].distance < best) { best = _hits[i].distance; bi = i; } }
            if (bi < 0) return from + mv;
            normal = _hits[bi].normal; return from + dir * Mathf.Max(0f, best - skin);
        }

        public static string Status() => "grounded enabled=" + Enabled + " blocked=" + Blocked + " floor_pushes=" + FloorPushes + " min_eye_agl=" + MinEyeAgl.ToString("0.00");
    }
}
