using System.Collections.Generic;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Planetary;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Seats a landed shuttle so the lowest landing-gear foot pad is flush with the ground.
    /// Rays under each pad, ignoring the shuttle, the player and triggers, and hits Unity Terrain,
    /// Digger meshes and PlanetaryLocalCollider patches. The craft stays upright; the move is the
    /// minimum pad-to-ground gap, with a small clamp.
    /// </summary>
    public static class ShuttleFootSettle
    {
        public const float ContactEpsilon = 0.02f;
        public const float MaxDrop = 2.5f;
        public const float MaxLift = 0.75f;
        const float ProbeUp = 6f;
        const float ProbeDown = 24f;

        static readonly List<Vector3> Feet = new List<Vector3>(8);
        static readonly RaycastHit[] Hits = new RaycastHit[32];

        /// <summary>World bottom-centres of the landing-gear pads (or the hull lowest point if no gear is found).</summary>
        public static int CollectFeet(Transform shuttle, Vector3 up, List<Vector3> feet)
        {
            feet.Clear();
            if (shuttle == null) return 0;
            if (up.sqrMagnitude < 1e-8f) up = Vector3.up;
            up.Normalize();
            var nodes = shuttle.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < nodes.Length; i++)
            {
                var t = nodes[i];
                if (t == null || !t.gameObject.activeInHierarchy) continue;
                if (!t.name.StartsWith("Gear_")) continue;
                if (TryPadBottom(t, up, out var pad)) feet.Add(pad);
            }
            if (feet.Count > 0) return feet.Count;

            for (int i = 0; i < nodes.Length; i++)
            {
                var t = nodes[i];
                if (t == null || !t.gameObject.activeInHierarchy) continue;
                if (!IsLooseLandingGearName(t.name)) continue;
                if (HasNamedAncestor(t, shuttle, "Gear_")) continue;
                if (HasNamedAncestor(t, shuttle, "P_Landing_Gear") || HasNamedAncestor(t, shuttle, "Landing_Gear")) continue;
                if (TryPadBottom(t, up, out var pad)) feet.Add(pad);
            }
            if (feet.Count > 0) return feet.Count;

            if (!TryPadBottom(shuttle, up, out var hull)) return 0;
            feet.Add(hull);
            return 1;
        }

        /// <summary>Distance from the shuttle pivot down to the lowest pad, along <paramref name="up"/>.</summary>
        public static float MeasurePivotToFeet(Transform shuttle, Vector3 up)
        {
            if (shuttle == null) return 0f;
            if (up.sqrMagnitude < 1e-8f) up = Vector3.up;
            up.Normalize();
            if (CollectFeet(shuttle, up, Feet) == 0) return 0f;
            float skid = 0f;
            var origin = shuttle.position;
            for (int i = 0; i < Feet.Count; i++)
                skid = Mathf.Max(skid, Vector3.Dot(origin - Feet[i], up));
            return skid;
        }

        /// <summary>
        /// Smallest pad-to-ground gap along <paramref name="up"/> (positive = hovering).
        /// False if no ground was hit under any pad.
        /// </summary>
        public static bool TryMeasureMinGap(Transform shuttle, Vector3 up, out float minGap, out int hits, out int feet, PlanetaryLocalCollider terrain = null)
        {
            minGap = 0f;
            hits = 0;
            feet = 0;
            if (shuttle == null) return false;
            if (up.sqrMagnitude < 1e-8f) up = Vector3.up;
            up.Normalize();
            Physics.SyncTransforms();
            feet = CollectFeet(shuttle, up, Feet);
            if (feet == 0) return false;
            float best = float.PositiveInfinity;
            for (int i = 0; i < Feet.Count; i++)
            {
                var foot = Feet[i];
                Vector3 point;
                if (terrain != null)
                {
                    if (!terrain.RaycastPatches(new Ray(foot + up * ProbeUp, -up), ProbeUp + ProbeDown, out var hit))
                        continue;
                    point = hit.point;
                }
                else if (!TryGround(foot + up * ProbeUp, -up, ProbeUp + ProbeDown, shuttle, out point))
                    continue;
                hits++;
                best = Mathf.Min(best, Vector3.Dot(foot - point, up));
            }
            if (hits == 0 || (terrain != null && hits != feet)) return false;
            minGap = best;
            return true;
        }

        /// <summary>
        /// Moves <paramref name="shuttle"/> so the closest pad sits <see cref="ContactEpsilon"/> above the ground.
        /// Drop is clamped to <see cref="MaxDrop"/>, lift to <see cref="MaxLift"/>.
        /// <paramref name="movedAlongUp"/> is the translation along <paramref name="up"/> (negative = dropped).
        /// </summary>
        public static bool TrySettle(Transform shuttle, Vector3 up, out float movedAlongUp, PlanetaryLocalCollider terrain = null)
        {
            movedAlongUp = 0f;
            if (!TryMeasureMinGap(shuttle, up, out float minGap, out int hits, out int feet, terrain))
                return false;
            if (up.sqrMagnitude < 1e-8f) up = Vector3.up;
            up.Normalize();
            float delta = minGap - ContactEpsilon;
            if (Mathf.Abs(delta) <= 0.005f)
            {
                Debug.Log($"[Shuttle] Foot settle: {hits}/{feet} pads already flush (min gap {minGap:0.000} m).");
                return true;
            }
            float requested = delta;
            delta = Mathf.Clamp(delta, -MaxLift, MaxDrop);
            shuttle.position -= up * delta;
            Physics.SyncTransforms();
            movedAlongUp = -delta;
            Debug.Log($"[Shuttle] Foot settle: {hits}/{feet} pads hit, min gap was {minGap:0.000} m, moved {movedAlongUp:+0.000;-0.000} m along up.");
            return terrain == null || Mathf.Abs(requested - delta) <= 0.005f;
        }

        public static bool IsHullRenderer(Renderer r, bool requireActive = true)
        {
            if (r == null || !r.enabled) return false;
            if (requireActive && !r.gameObject.activeInHierarchy) return false;
            if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) return false;
            for (var t = r.transform; t != null; t = t.parent)
                if (t.name == "Afterburner") return false;
            return true;
        }

        static bool IsLooseLandingGearName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.StartsWith("Landing_Gear") || name.StartsWith("P_Landing_Gear");
        }

        static bool HasNamedAncestor(Transform t, Transform root, string prefix)
        {
            for (var p = t.parent; p != null && p != root && p != t; p = p.parent)
                if (!string.IsNullOrEmpty(p.name) && p.name.StartsWith(prefix)) return true;
            return false;
        }

        static bool TryPadBottom(Transform gear, Vector3 up, out Vector3 pad)
        {
            pad = Vector3.zero;
            float best = float.PositiveInfinity;
            Vector3 sum = Vector3.zero;
            int n = 0;
            foreach (var r in gear.GetComponentsInChildren<Renderer>())
            {
                if (!IsHullRenderer(r)) continue;
                var b = r.bounds;
                var c = b.center;
                var e = b.extents;
                for (int k = 0; k < 8; k++)
                {
                    var p = c + new Vector3((k & 1) != 0 ? e.x : -e.x, (k & 2) != 0 ? e.y : -e.y, (k & 4) != 0 ? e.z : -e.z);
                    float d = Vector3.Dot(p, up);
                    if (n == 0 || d < best - 0.01f)
                    {
                        best = d;
                        sum = p;
                        n = 1;
                    }
                    else if (Mathf.Abs(d - best) <= 0.01f)
                    {
                        sum += p;
                        n++;
                    }
                }
            }
            if (n == 0) return false;
            pad = sum / n;
            return true;
        }

        static bool TryGround(Vector3 origin, Vector3 dir, float distance, Transform shuttle, out Vector3 point)
        {
            point = Vector3.zero;
            int n = Physics.RaycastNonAlloc(origin, dir, Hits, distance, ~0, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity;
            bool found = false;
            for (int i = 0; i < n; i++)
            {
                var h = Hits[i];
                var c = h.collider;
                if (c == null || !c.enabled) continue;
                var tr = c.transform;
                if (shuttle != null && (tr == shuttle || tr.IsChildOf(shuttle))) continue;
                if (c is CharacterController) continue;
                if (tr.GetComponentInParent<FirstPersonController>() != null) continue;
                if (h.distance < best)
                {
                    best = h.distance;
                    point = h.point;
                    found = true;
                }
            }
            return found;
        }
    }
}
