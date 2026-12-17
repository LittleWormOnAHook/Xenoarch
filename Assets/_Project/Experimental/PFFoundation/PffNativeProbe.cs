// PFFoundation Phase 3 (2026-12-15, worktree only): native Planet Forge collision + gravity probe, independent of any player
// controller (Anthony t87u: "determine whether the problem originates from native PF collision or the test controller").
// -pff-nativeprobe: parks the camera 1.8 m above the authoritative surface, then measures (a) native collider availability and
// height error vs the authoritative surface on a ray grid while stationary, (b) dynamic spheres under SGT gravity
// (SgtGravityRigidbody) and under a plain radial force, (c) a single camera-column ray while the camera moves at 2 and 6 m/s.
// Test-only; touches no SGT component. Output: pff_native_<run>_<time>.txt in -pff-out.
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SpaceGraphicsToolkit.Gravity;
using SpaceGraphicsToolkit.Landscape;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PffNativeProbe : MonoBehaviour
    {
        static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
        readonly StringBuilder _log = new StringBuilder();
        readonly List<Rigidbody> _radial = new List<Rigidbody>();

        IEnumerator Start()
        {
            _log.Append("PFF native probe | scene ").Append(gameObject.scene.name).Append(" | ").Append(PffArgs.All()).Append('\n');
            float t0 = Time.realtimeSinceStartup;
            while (!PffNav.Ready() && Time.realtimeSinceStartup - t0 < 60f) yield return null;
            if (!PffNav.Ready()) { Finish("land not ready"); yield break; }
            var land = PffNav.Land;
            foreach (var fl in FindObjectsByType<PffFlight>()) fl.enabled = false;
            PffGroundedFlight.Enabled = false; PffNav.Driving = true;
            var col = land.GetComponent<SgtLandscapeCollider>();
            _log.Append("landscape radius=").Append(land.Radius).Append(" scale=").Append(PffNav.Scale.ToString("0.###", Ci)).Append(" minTri(visual)=").Append(land.MinimumTriangleSize).Append(" lodBudget=").Append(land.LodBudget)
                .Append(" collider=").Append(col != null ? (col.enabled ? "enabled" : "disabled") + " minTri=" + col.MinimumTriangleSize + " maxDepth=" + land.CalculateLodDepth(col.MinimumTriangleSize) : "none")
                .Append(" visualMaxDepth=").Append(land.CalculateLodDepth(land.MinimumTriangleSize))
                .Append(" observers=").Append(land.Observers.Count).Append(" cam.main=").Append(Camera.main != null ? Camera.main.name : "null").Append(" PffNav.Cam=").Append(PffNav.Cam.name)
                .Append(" simulationMode=").Append(Physics.simulationMode)
                .Append(" gravity=").Append(FindAnyObjectByType<SgtGravitySphere>() != null).Append('\n');
            // park 1.8 m above the authoritative surface where the camera is
            var dir = math.normalize(PffNav.ReadCamLocal());
            PffNav.Place(dir * (PffNav.SurfaceR(dir) + 1.8 / PffNav.Scale));
            for (int i = 0; i < 3; i++) yield return null;
            Colliders("t0 after park");
            yield return new WaitForSeconds(8f);
            Colliders("after 8 s settle");
            // (a) stationary ray grid
            int hits = 0, n = 0, within03 = 0, within1 = 0; double maxAbs = 0, sum = 0; var kinds = new Dictionary<string, int>();
            for (int s = 0; s < 12; s++)
            {
                for (int gx = -2; gx <= 2; gx++) for (int gz = -2; gz <= 2; gz++)
                {
                    n++; var r = Ray(dir, gx * 6.0, gz * 6.0, out var dm, out var kind);
                    if (!r) continue; hits++; double a = math.abs(dm); sum += a; maxAbs = math.max(maxAbs, a); if (a <= 0.3) within03++; if (a <= 1.0) within1++;
                    kinds[kind] = kinds.TryGetValue(kind, out var c) ? c + 1 : 1;
                }
                yield return new WaitForSeconds(0.5f);
            }
            _log.Append("(a) stationary grid 5x5 (+-12 m) x12: hits ").Append(hits).Append('/').Append(n).Append(" |native-authoritative| avg ").Append((hits > 0 ? sum / hits : 0).ToString("0.000", Ci))
                .Append(" max ").Append(maxAbs.ToString("0.000", Ci)).Append(" within0.3m ").Append(within03).Append(" within1m ").Append(within1).Append(" kinds ");
            foreach (var kv in kinds) _log.Append(kv.Key).Append('=').Append(kv.Value).Append(' ');
            _log.Append('\n');
            // (b) spheres: SGT gravity vs plain radial force, dropped 1 m above the actual collider hit (not the authoritative height)
            var spheres = new List<(Rigidbody rb, string tag, double3 d)>();
            int k = 0;
            foreach (var off in new[] { new float2(3, 0), new float2(-3, 4), new float2(0, -5) })
            {
                var d = Offset(dir, off.x, off.y); if (!Hit(d, out var hp, out _)) { _log.Append("(b) no collider for sphere at ").Append(off).Append('\n'); continue; }
                var up = Up(hp);
                foreach (var sgt in new[] { true, false })
                {
                    var go = GameObject.CreatePrimitive(PrimitiveType.Sphere); go.name = "PFF probe sphere " + k++; go.transform.localScale = Vector3.one * 0.6f;
                    go.transform.position = hp + up * (1f + 0.3f + (sgt ? 0f : 0.01f)) + Vector3.Cross(up, Vector3.right).normalized * (sgt ? 0.7f : -0.7f);
                    var rb = go.AddComponent<Rigidbody>(); rb.useGravity = false; rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic; rb.interpolation = RigidbodyInterpolation.Interpolate;
                    if (sgt) go.AddComponent<SgtGravityRigidbody>(); else _radial.Add(rb);
                    spheres.Add((rb, (sgt ? "sgt-gravity" : "radial") + "@" + off.x + "," + off.y, d));
                }
            }
            yield return new WaitForSeconds(5f);
            foreach (var e in spheres)
            {
                var p = e.rb.position; var up = Up(p); double3 l = PffNav.ReadLocal(PffNav.Land, p);
                double agl = (math.length(l) - PffNav.SurfaceR(l)) * PffNav.Scale - 0.3;
                string rest = Physics.Raycast(p + up * 5f, -up, out var h, 10f, ~(1 << 2), QueryTriggerInteraction.Ignore) && h.collider.attachedRigidbody != e.rb ? ((5f - h.distance) - 0.3f).ToString("0.00", Ci) : "NO_COLLIDER_UNDER";
                // ray hits the sphere itself first; cast again excluding it
                var hits2 = Physics.RaycastAll(p + up * 5f, -up, 12f, ~(1 << 2), QueryTriggerInteraction.Ignore); float best = -1; foreach (var hh in hits2) if (hh.rigidbody != e.rb && (best < 0 || hh.distance < best)) best = hh.distance;
                rest = best < 0 ? "NO_COLLIDER_UNDER" : (5f - best - 0.3f).ToString("0.00", Ci);
                _log.Append("(b) ").Append(e.tag).Append(": bottom above collider ").Append(rest).Append(" m, bottom vs authoritative ").Append(agl.ToString("0.00", Ci)).Append(" m, speed ").Append(e.rb.linearVelocity.magnitude.ToString("0.00", Ci)).Append(" sleeping ").Append(e.rb.IsSleeping()).Append('\n');
                Destroy(e.rb.gameObject);
            }
            // (c) moving camera column
            foreach (var speed in new[] { 2.0, 6.0 })
            {
                var tan = PffNav.Tangent(dir, new double3(0, 1, 0)); int frames = 0, miss = 0, bad03 = 0, bad1 = 0; double worst = 0; float t = 0;
                while (t < 10f)
                {
                    t += Time.deltaTime; frames++;
                    dir = PffNav.Rotate(dir, tan, speed * Time.deltaTime / PffNav.Scale / land.Radius);
                    PffNav.Place(dir * (PffNav.SurfaceR(dir) + 1.8 / PffNav.Scale));
                    yield return null;
                    if (!Ray(dir, 0, 0, out var dm, out _)) { miss++; continue; }
                    double a = math.abs(dm); worst = math.max(worst, a); if (a > 0.3) bad03++; if (a > 1.0) bad1++;
                }
                _log.Append("(c) camera moving ").Append(speed).Append(" m/s 10 s: frames ").Append(frames).Append(" no-collider ").Append(miss).Append(" |d|>0.3m ").Append(bad03).Append(" |d|>1m ").Append(bad1).Append(" worst ").Append(worst.ToString("0.00", Ci)).Append('\n');
            }
            Colliders("end");
            Finish("done");
        }

        void FixedUpdate()
        {
            if (PffNav.Land == null) return;
            foreach (var rb in _radial) if (rb != null) rb.AddForce(-Up(rb.position) * 9.81f, ForceMode.Acceleration);
        }

        Vector3 Up(Vector3 w) => (w - PffNav.Land.transform.position).normalized;
        double3 Offset(double3 dir, double east, double north)
        {
            var t1 = PffNav.Tangent(dir, new double3(0, 1, 0)); var t2 = math.normalize(math.cross(dir, t1));
            var R = PffNav.Land.Radius * PffNav.Scale; return math.normalize(dir + (t1 * east + t2 * north) / R);
        }
        bool Hit(double3 d, out Vector3 p, out Collider c)
        {
            var tr = PffNav.Land.transform; var top = tr.TransformPoint((float3)(d * (PffNav.SurfaceR(d) + 40.0 / PffNav.Scale))); var up = Up(top);
            if (Physics.Raycast(top, -up, out var h, 80f, ~(1 << 2), QueryTriggerInteraction.Ignore)) { p = h.point; c = h.collider; return true; }
            p = default; c = null; return false;
        }
        bool Ray(double3 dir, double east, double north, out double deltaM, out string kind)
        {
            var d = Offset(dir, east, north); deltaM = 0; kind = "none";
            if (!Hit(d, out var p, out var c)) return false;
            double3 l = PffNav.ReadLocal(PffNav.Land, p); deltaM = (math.length(l) - PffNav.SurfaceR(d)) * PffNav.Scale;
            kind = c.GetComponentInParent<SgtLandscape>() != null ? (c is MeshCollider mc && mc.sharedMesh != null ? "native(tri~" + TriSize(mc).ToString("0.0", Ci) + "m)" : "native") : c.name;
            return true;
        }
        static float TriSize(MeshCollider mc) { var m = mc.sharedMesh; int t = m.triangles.Length / 3; if (t == 0) return 0; var s = m.bounds.size; float area = Mathf.Max(s.x * s.y, Mathf.Max(s.y * s.z, s.x * s.z)); return Mathf.Round(Mathf.Sqrt(2f * area / t) * 2f) / 2f; }
        void Colliders(string tag)
        {
            var col = PffNav.Land.GetComponent<SgtLandscapeCollider>(); int total = 0, en = 0;
            if (col != null) { var root = col.transform.Find("Colliders"); if (root != null) foreach (Transform ch in root) { total++; var mc = ch.GetComponent<MeshCollider>(); if (mc != null && mc.enabled) en++; } }
            _log.Append("colliders [").Append(tag).Append("]: SGT children ").Append(total).Append(" enabled ").Append(en).Append(" cam agl_m ").Append(((math.length(PffNav.ReadCamLocal()) - PffNav.SurfaceR(PffNav.ReadCamLocal())) * PffNav.Scale).ToString("0.00", Ci)).Append('\n');
        }
        void Finish(string why)
        {
            _log.Append("finish: ").Append(why).Append('\n');
            string dirOut = PffArgs.Get("out", Application.persistentDataPath);
            try { Directory.CreateDirectory(dirOut); File.WriteAllText(Path.Combine(dirOut, "pff_native_" + PffArgs.Get("run", "x") + "_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"), _log.ToString()); } catch (System.Exception e) { Debug.LogWarning("[PFF native] " + e.Message); }
            Debug.Log("[PFF native]\n" + _log);
            if (PffArgs.Has("quit")) Application.Quit();
        }
    }
}
