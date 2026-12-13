using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Excavation.Lidar
{
    /// <summary>
    /// LiDAR 6 -> compass / scanner edge-arrow hand-off (11 Dec 2026). After each scan, returns above a confidence floor are logged here as
    /// approximate "LIDAR RETURN" points of interest. CompassSource.Gather turns them into CompassKind.Lidar marks, so they show on the
    /// compass strip and flash as screen-edge arrows on the handheld scanner pulse (ScannerEdgeArrows). The position is deliberately
    /// approximate (hashed offset per object: stable between rescans, shrinks with confidence) and never says what the object is.
    /// A rescan updates / replaces POIs within <see cref="DedupeMetres"/>, and drops POIs inside the scanned footprint that no longer return
    /// (dug up). In memory only: cleared on scene change.
    /// </summary>
    public static class LidarPois
    {
        public sealed class Poi { public int key; public string bodyId; public Vector3 pos; public float confidence; public int stamp; }

        public const float DedupeMetres = 6f;
        public static readonly List<Poi> All = new List<Poi>(8);
        // The temporary handheld guide uses individual detections, separate from the approximate compass POIs.
        internal static readonly HashSet<int> GuideKeys = new HashSet<int>();
        internal static ILidarSubsurface GuideProvider { get; private set; }
        internal static Bounds GuideBounds { get; private set; }
        internal static int GuideScan { get; private set; }

        static int _stamp;
        static bool _hooked;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            SceneManager.activeSceneChanged -= OnSceneChanged;
            ClearScene();
            _stamp = 0;
            _hooked = false;
        }

        static void OnSceneChanged(Scene a, Scene b) => ClearScene();

        static void ClearScene()
        {
            All.Clear();
            GuideKeys.Clear();
            GuideProvider = null;
            GuideScan = 0;
        }

        static uint H(uint a) { unchecked { a ^= a >> 16; a *= 0x7feb352du; a ^= a >> 15; a *= 0x846ca68bu; a ^= a >> 16; return a; } }
        static float Flat(Vector3 a, Vector3 b, Vector3 up) { var d = Vector3.ProjectOnPlane(b - a, up); return d.magnitude; }

        public static void Remove(string bodyId, int key)
        {
            All.RemoveAll(p => p.bodyId == bodyId && p.key == key);
            if (GuideProvider?.BodyId == bodyId) GuideKeys.Remove(key);
        }

        /// <summary>Handheld scanner hand-off (ZEN-186, 11 Dec 2026): a pulse that picks up a subsurface anomaly logs an approximate POI here
        /// (same key = the anomaly's seed, so a later LiDAR 6 scan of the same object refines this marker instead of adding a second one).
        /// A weaker handheld fix never overwrites a stronger LiDAR one. Returns true when a marker was added or moved.</summary>
        public static bool Mark(int key, string bodyId, Vector3 approxPos, Vector3 up, float confidence, int maxPerBody = 12)
        {
            if (!_hooked) { SceneManager.activeSceneChanged += OnSceneChanged; _hooked = true; }
            string body = bodyId ?? "";
            int stamp = ++_stamp;
            Poi hit = null;
            for (int i = 0; i < All.Count; i++)
            {
                var q = All[i];
                if (q.bodyId != body) continue;
                if (q.key == key || (!DMI.Xenoarch.Galaxy.TonysMoonIds.IsBody(body) && Flat(q.pos, approxPos, up) < DedupeMetres)) { hit = q; break; }
            }
            if (hit != null && hit.confidence > confidence) { hit.stamp = stamp; return false; }
            if (hit == null) { hit = new Poi { bodyId = body }; All.Add(hit); }
            hit.key = key; hit.pos = approxPos; hit.confidence = confidence; hit.stamp = stamp;
            int n = 0, oldest = -1;
            for (int i = 0; i < All.Count; i++)
            {
                if (All[i].bodyId != body) continue;
                n++;
                if (All[i] != hit && (oldest < 0 || All[i].stamp < All[oldest].stamp)) oldest = i;
            }
            if (n > Mathf.Max(1, maxPerBody) && oldest >= 0) All.RemoveAt(oldest);
            return true;
        }

        /// <summary>Logs / refreshes the POIs of a finished scan. Returns how many returns are currently marked.</summary>
        public static int Report(LidarScan s, float minConfidence, float approxRadius, int maxPerBody)
        {
            if (s == null || !s.Done) return 0;
            if (!_hooked) { SceneManager.activeSceneChanged += OnSceneChanged; _hooked = true; }
            string body = s.bodyId ?? "";
            int stamp = ++_stamp, marked = 0;
            GuideKeys.Clear();
            GuideProvider = s.provider;
            GuideBounds = s.AnomalyBounds;
            GuideScan = stamp;
            var up = s.up;
            var ax = Vector3.ProjectOnPlane(Vector3.right, up); if (ax.sqrMagnitude < 1e-4f) ax = Vector3.ProjectOnPlane(Vector3.forward, up);
            ax.Normalize(); var az = Vector3.Cross(up, ax);

            for (int r = 0; r < s.returns.Count; r++)
            {
                var ret = s.returns[r];
                if (ret.confidence < minConfidence) continue;
                GuideKeys.Add(ret.seed);
                uint h = H((uint)ret.seed ^ 0x51ED270Bu);
                float ang = (h & 0xFFFF) / 65536f * Mathf.PI * 2f;
                float rad = Mathf.Max(0f, approxRadius) * Mathf.Lerp(1f, 0.35f, ret.confidence) * (0.5f + 0.5f * ((h >> 16) / 65536f));
                var p = ret.world + ax * (Mathf.Cos(ang) * rad) + az * (Mathf.Sin(ang) * rad);

                Poi hit = null;
                for (int i = 0; i < All.Count; i++)
                {
                    var q = All[i];
                    if (q.bodyId != body) continue;
                    if (q.key == ret.seed || (!DMI.Xenoarch.Galaxy.TonysMoonIds.IsBody(body) && Flat(q.pos, p, up) < DedupeMetres)) { hit = q; break; }
                }
                if (hit != null && hit.stamp == stamp && hit.confidence >= ret.confidence) continue;   // two returns merged into one marker: keep the stronger
                if (hit == null) { hit = new Poi { bodyId = body }; All.Add(hit); }
                hit.key = ret.seed; hit.pos = p; hit.confidence = ret.confidence; hit.stamp = stamp;
                marked++;
            }

            // Drop POIs inside the scanned footprint that did not return this time (dug up / recovered).
            var inv = Quaternion.Inverse(s.rot);
            float half = Mathf.Max(0f, s.footprint * 0.5f - approxRadius);
            for (int i = All.Count - 1; i >= 0; i--)
            {
                var q = All[i];
                if (q.bodyId != body || q.stamp == stamp) continue;
                var l = inv * (q.pos - s.origin);
                if (Mathf.Abs(l.x) <= half && Mathf.Abs(l.z) <= half) All.RemoveAt(i);
            }

            // Cap per body: oldest first.
            int cap = Mathf.Max(1, maxPerBody);
            while (true)
            {
                int n = 0, oldest = -1;
                for (int i = 0; i < All.Count; i++)
                {
                    if (All[i].bodyId != body) continue;
                    n++;
                    if (All[i].stamp != stamp && (oldest < 0 || All[i].stamp < All[oldest].stamp)) oldest = i;
                }
                if (n <= cap || oldest < 0) break;
                All.RemoveAt(oldest);
            }
            return marked;
        }
    }
}
