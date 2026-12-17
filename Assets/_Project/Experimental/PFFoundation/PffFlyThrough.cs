// PFFoundation Phase 3 (2026-12-15, worktree only): fly-through test (-pff-flythrough). Reproduces Anthony's report (t77u/t78u)
// with the same movement PffFlight uses (direct cam.position += v * dt, not a scripted route): from 20 m above a fresh site,
// fly 3 s straight down at 25 m/s, then 3 s diagonally into the ground at 40 m/s. Logs the lowest and final eye height above
// the authoritative surface, with PffGroundedFlight off (Phase 2 behaviour) and on. Negative = camera went through the ground.
using System.Collections;
using System.Globalization;
using System.IO;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PffFlyThrough : MonoBehaviour
    {
        static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
        IEnumerator Start()
        {
            float w = 0; while (!PffNav.Ready() && w < 90f) { w += Time.unscaledDeltaTime; yield return null; }
            if (!PffNav.Ready()) yield break;
            yield return new WaitForSecondsRealtime(2f);
            var sb = new System.Text.StringBuilder("PFF fly-through | scene " + gameObject.scene.name + " | native collider=" + (PffNav.Land.GetComponent<SpaceGraphicsToolkit.Landscape.SgtLandscapeCollider>() is var c && c != null && c.enabled) + "\n");
            int salt = 21;
            foreach (bool on in new[] { false, true })
            {
                PffGroundedFlight.Enabled = on; PffGroundedFlight.Blocked = 0; PffGroundedFlight.FloorPushes = 0;
                var site = PffNav.PickSite(0.5f, salt++); double sc = PffNav.Scale;
                PffNav.Place(site * (PffNav.SurfaceR(site) + 20.0 / sc));
                yield return new WaitForSecondsRealtime(4f);
                var tr = PffNav.Land.transform; Vector3 up = tr.TransformDirection((float3)site);
                Vector3 fwd = tr.TransformDirection((float3)PffNav.Tangent(site, new double3(0, 1, 0)));
                float minAgl = 1e9f, t = 0;
                while (t < 6f)
                {
                    float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f); t += dt;
                    Vector3 v = t < 3f ? -up * 25f : (fwd - up).normalized * 40f;
                    PffNav.Cam.position += v * dt;
                    yield return null;
                    float a = EyeAgl(); if (a < minAgl) minAgl = a;
                }
                sb.Append(on ? "grounded ON " : "grounded OFF (Phase 2 behaviour) ").Append("| min_eye_agl_m=").Append(minAgl.ToString("0.00", Ci)).Append(" final_eye_agl_m=").Append(EyeAgl().ToString("0.00", Ci))
                  .Append(minAgl < 0 ? " -> WENT THROUGH TERRAIN" : " -> stayed above").Append(" | ").Append(PffGroundedFlight.Status()).Append('\n');
            }
            string dir = PffArgs.Get("out", @"A:\Xenoarch\_AgentBackups\zeno3_pf_phase3_20261215\runs"); Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "pff_flythrough_" + PffArgs.Get("run", "manual") + "_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss", Ci) + ".txt"), sb.ToString());
            if (PffArgs.Has("quit")) PffPerf.FinishAndQuit();
        }

        static float EyeAgl()
        {
            var tr = PffNav.Land.transform; var l = tr.InverseTransformPoint(PffNav.Cam.position); var lp = new double3(l.x, l.y, l.z);
            return (float)((math.length(lp) - PffNav.SurfaceR(lp)) * PffNav.Scale);
        }
    }
}
