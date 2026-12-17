// PFFoundation Phase 3 (2026-12-15, worktree only): rapid-approach collision test (-pff-fastarrival). Each case flies to a fresh
// site (deterministic PickSite salts) so no case benefits from LOD built by an earlier one. Descents start at 30 km and fly
// straight down at the case speed (slowing as min(speed, 3 x AGL)), then hover at 2 m AGL; skims fly at 2 m AGL at speed.
// Every frame below 300 m AGL a ray from 5 m above the camera checks the ground: "miss" = no collider within 60 m below
// the authoritative surface, "coarse" = nearest hit more than 1 m from it. Counted for any collider and for SGT's own only.
// At touchdown a 0.5 m sphere (radial gravity, continuous collision) is fired at the ground at 30 m/s (hard landing).
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using SpaceGraphicsToolkit.Landscape;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PffFastArrival : MonoBehaviour
    {
        sealed class Counts { public int Frames, MissAny, CoarseAny, MissNative, CoarseNative, HoverFrames, HoverMissAny, HoverCoarseAny, HoverMissNative; public float WorstMs, FirstOkS = -1, T; public string Drop = "n/a"; }
        readonly RaycastHit[] _hits = new RaycastHit[32];
        readonly StringBuilder _log = new StringBuilder();
        static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
        int _salt = 11; Transform _native;

        IEnumerator Start()
        {
            float w = 0; while (!PffNav.Ready() && w < 90f) { w += Time.unscaledDeltaTime; yield return null; }
            if (!PffNav.Ready()) yield break;
            yield return new WaitForSecondsRealtime(2f);
            PffNav.Driving = true;
            _native = PffNav.Land.transform.Find("Colliders");
            _log.AppendLine("PFF fast arrival | scene " + gameObject.scene.name + " | args " + PffArgs.All());
            _log.AppendLine("case | frames<300m | miss_any coarse_any | miss_native coarse_native | hover frames miss_any coarse_any miss_native | worst_ms | first_ok_s | drop | bridge");
            float[] speeds = { 300f, 1000f, 3000f };
            foreach (var s in speeds) { yield return Descent(s, false); yield return Descent(s, true); }
            float[] skims = { 60f, 150f };
            foreach (var s in skims) { yield return Skim(s, false); yield return Skim(s, true); }
            _log.AppendLine("final " + PffCollisionBridge.Status());
            string dir = PffArgs.Get("out", @"A:\Xenoarch\_AgentBackups\zeno3_pf_phase3_20261215\runs"); Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "pff_fastarrival_" + PffArgs.Get("run", "manual") + "_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss", Ci) + ".txt"), _log.ToString());
            PffNav.Driving = false;
            if (PffArgs.Has("quit")) PffPerf.FinishAndQuit();
        }

        double3 NewSite() => PffNav.PickSite(0.55f, _salt++);
        static double SurfR(double3 d) => PffNav.SurfaceR(d);

        void Begin(bool bridge) { if (PffCollisionBridge.I != null) PffCollisionBridge.I.ClearAll(); PffCollisionBridge.Active = bridge; }

        IEnumerator Descent(float speed, bool bridge)
        {
            Begin(bridge);
            var L = PffNav.Land; double sc = PffNav.Scale; var site = NewSite();
            double agl = 30000; PffNav.Place(site * (SurfR(site) + agl / sc));
            PffNav.Look(PffNav.Tangent(site, new double3(0, 1, 0)), site);
            yield return new WaitForSecondsRealtime(4f); // LOD settles at 30 km, same start state for every case
            var c = new Counts(); float t = 0, hover = 0;
            while (hover < 4f)
            {
                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f); t += dt;
                double v = math.min(speed, math.max(5.0, (agl - 2.0) * 3.0));
                agl = math.max(2.0, agl - v * dt);
                double r = SurfR(site); PffNav.MoveTo(site * (r + agl / sc));
                if (agl <= 2.0001) hover += dt;
                if (agl < 300) Probe(site, agl, c, hover > 0, t);
                yield return null;
            }
            yield return Drop(site, c);
            Report("descent " + speed + " m/s", c, bridge);
        }

        IEnumerator Skim(float speed, bool bridge)
        {
            Begin(bridge);
            double sc = PffNav.Scale; var site = NewSite(); var tan = PffNav.Tangent(site, new double3(0, 1, 0));
            PffNav.Place(site * (SurfR(site) + 2.0 / sc)); PffNav.Look(tan, site);
            yield return new WaitForSecondsRealtime(5f); // settle at the start point
            var c = new Counts(); float t = 0; double ang = 0, R = PffNav.Land.Radius * sc;
            while (t < 10f)
            {
                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f); t += dt; ang += speed * dt / R;
                var d = PffNav.Rotate(site, tan, ang); PffNav.MoveTo(d * (SurfR(d) + 2.0 / sc)); PffNav.Look(math.normalize(tan * math.cos(ang) - site * math.sin(ang)), d);
                Probe(d, 2.0, c, false, t);
                yield return null;
            }
            Report("skim 2m AGL " + speed + " m/s", c, bridge);
        }

        void Probe(double3 dir, double agl, Counts c, bool hovering, float t)
        {
            var up = PffNav.Land.transform.TransformDirection((float3)math.normalize(dir));
            float expect = (float)(5.0 + agl);
            int n = Physics.RaycastNonAlloc(PffNav.Cam.position + up * 5f, -up, _hits, expect + 60f, ~0, QueryTriggerInteraction.Ignore);
            float bestAny = 1e9f, bestNat = 1e9f;
            for (int i = 0; i < n; i++)
            {
                float e = Mathf.Abs(_hits[i].distance - expect); if (e < bestAny) bestAny = e;
                if (_native != null && _hits[i].collider.transform.parent == _native && e < bestNat) bestNat = e;
            }
            c.Frames++; float ms = Time.unscaledDeltaTime * 1000f; if (ms > c.WorstMs) c.WorstMs = ms;
            bool missA = bestAny > 1e8f, coarseA = !missA && bestAny > 1f, missN = bestNat > 1e8f, coarseN = !missN && bestNat > 1f;
            if (missA) c.MissAny++; else if (coarseA) c.CoarseAny++;
            if (missN) c.MissNative++; else if (coarseN) c.CoarseNative++;
            if (!missA && !coarseA && c.FirstOkS < 0) c.FirstOkS = t;
            if (hovering) { c.HoverFrames++; if (missA) c.HoverMissAny++; else if (coarseA) c.HoverCoarseAny++; if (missN) c.HoverMissNative++; }
        }

        // Drop v2 (Phase 3): classifies WHY a sphere ends below the authoritative surface.
        //   impact: deepest sphere-bottom penetration below the collider surface straight under it during the first 0.5 s after release
        //   swaps:  how often the collider directly under the sphere changed identity (SGT LOD collider swap / bridge release)
        //   verdict: TUNNEL_IMPACT (went through on first contact), LOST_ON_SWAP (was resting, fell after the collider under it changed),
        //            SANK (below authoritative but on a collider that itself is low = coarse native surface), ok, HELD_ABOVE
        IEnumerator Drop(double3 site, Counts c)
        {
            var L = PffNav.Land; double sc = PffNav.Scale; double r = SurfR(site);
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere); go.name = "PFF drop"; Destroy(go.GetComponent<MeshRenderer>());
            go.layer = 2; // IgnoreRaycast so the probe ray below does not hit the sphere itself
            go.transform.SetParent(L.transform, false); go.transform.localScale = Vector3.one * (float)(1.0 / sc);
            go.transform.localPosition = (float3)(site * (r + 6.0 / sc));
            var rb = go.AddComponent<Rigidbody>(); rb.useGravity = false; rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            var up = L.transform.TransformDirection((float3)site); rb.linearVelocity = -up * 30f;
            float t = 0, worstImpact = 0, tRest = -1; int swaps = 0; Collider lastCol = null; double restAgl = double.NaN, minAgl = 1e9, surfAglEnd = double.NaN;
            int mask = ~(1 << 2);
            while (t < 2.5f)
            {
                t += Time.fixedDeltaTime; rb.AddForce(-up * 9.81f, ForceMode.Acceleration); yield return new WaitForFixedUpdate();
                var lp = L.transform.InverseTransformPoint(go.transform.position); double agl = (math.length(new double3(lp.x, lp.y, lp.z)) - r) * sc;
                if (agl < minAgl) minAgl = agl;
                var p = go.transform.position;
                if (Physics.Raycast(p + up * 12f, -up, out var hit, 40f, mask, QueryTriggerInteraction.Ignore))
                {
                    double surf = agl + 0.5 - (hit.distance - 12f) - 0.5; // collider surface AGL (relative to authoritative)
                    surf = agl - (hit.distance - 12f); surfAglEnd = surf;
                    var col = hit.collider; if (lastCol != null && col != lastCol) swaps++; lastCol = col;
                    double bottomBelow = (hit.distance - 12f) - 0.5; // >0 => sphere bottom is below the collider surface
                    if (t < 0.5f && bottomBelow > worstImpact) worstImpact = (float)bottomBelow;
                }
                if (tRest < 0 && rb.linearVelocity.magnitude < 0.5f) { tRest = t; restAgl = agl; }
            }
            var lp2 = L.transform.InverseTransformPoint(go.transform.position); double h = (math.length(new double3(lp2.x, lp2.y, lp2.z)) - r) * sc;
            string verdict = h > 2 ? "HELD_ABOVE" : h >= -0.5 ? "ok"
                : worstImpact > 0.6f ? "TUNNEL_IMPACT" : (tRest >= 0 && restAgl > h + 0.5 && swaps > 0) ? "LOST_ON_SWAP"
                : (!double.IsNaN(surfAglEnd) && surfAglEnd < -0.3) ? "SANK_LOW_COLLIDER" : "TUNNELLED";
            c.Drop = "sphere_center_agl=" + h.ToString("0.00", Ci) + " " + verdict + " impact_pen=" + worstImpact.ToString("0.00", Ci)
                + " rest_t=" + tRest.ToString("0.00", Ci) + " rest_agl=" + restAgl.ToString("0.00", Ci) + " min_agl=" + minAgl.ToString("0.00", Ci)
                + " collider_surf_agl=" + surfAglEnd.ToString("0.00", Ci) + " swaps=" + swaps;
            Destroy(go);
        }

        void Report(string name, Counts c, bool bridge)
        {
            _log.Append(name).Append(bridge ? " +bridge" : " native").Append(" | ").Append(c.Frames).Append(" | ").Append(c.MissAny).Append(' ').Append(c.CoarseAny)
                .Append(" | ").Append(c.MissNative).Append(' ').Append(c.CoarseNative).Append(" | ").Append(c.HoverFrames).Append(' ').Append(c.HoverMissAny).Append(' ').Append(c.HoverCoarseAny).Append(' ').Append(c.HoverMissNative)
                .Append(" | ").Append(c.WorstMs.ToString("0.0", Ci)).Append(" | ").Append(c.FirstOkS.ToString("0.00", Ci)).Append(" | ").Append(c.Drop).Append(" | ").Append(PffCollisionBridge.Status()).AppendLine();
        }
    }
}


