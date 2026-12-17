// PFFoundation Phase 3 (2026-12-15, worktree only): automated excavation validation on native PF terrain.
//  -pff-sitetest           designated site: pre-registration from orbit, descent with protection probes, activation latency,
//                          digging (main-thread ms), artifacts, physics inside/outside, save, leave (release + verify), return
//                          (re-register, async cache load, replay), external 64-entrance cap.
//  -pff-sitetest restart   second launch: fly straight to the same site and verify the saved edits/discoveries came back.
//  -pff-digtest            dig-anywhere: standby build, commit hand-off, exact native cut, boundary rings, digging, LOD cycle
//                          with origin snaps, deactivation keeping voxel collision until native ground is back.
// Results: runs\pff_sitetest_<tag>_<stamp>.txt / pff_digtest_...
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PffSiteTest : MonoBehaviour
    {
        static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
        readonly StringBuilder _r = new StringBuilder(); readonly RaycastHit[] _h = new RaycastHit[32];
        PffSiteManager M => PffSiteManager.I;
        void R(string s) { _r.AppendLine(s); Debug.Log("[PFF test] " + s); if (Application.isEditor) try { File.AppendAllText(Path.Combine(PffArgs.Get("out", @"A:\Xenoarch\_AgentBackups\zeno3_pf_phase3_20261215\runs"), "pff_live_" + PffArgs.Get("run", "manual") + ".txt"), System.DateTime.Now.ToString("HH:mm:ss", Ci) + " " + s + "\n"); } catch { } } // C28: live file for editor runs
        static string F(double v, string f = "0.00") => v.ToString(f, Ci);

        IEnumerator Start()
        {
            float w = 0; while ((!PffNav.Ready() || M == null || !M.Ready) && w < 120f) { w += Time.unscaledDeltaTime; yield return null; }
            if (M == null || !M.Ready || M.Sites.Count == 0) { R("manager not ready or no sites (body '" + (M != null ? M.Body : "null") + "')"); yield return Finish("sitetest"); yield break; }
            yield return new WaitForSecondsRealtime(2f);
            PffNav.Driving = true;
            R("scene " + gameObject.scene.name + " | " + PffArgs.All() + " | body " + M.Body + " | registry " + (M.RegistryCreated ? "CREATED" : "LOADED") + " sites " + M.Sites.Count + " | cache " + PffSiteCache.Root);
            if (PffArgs.Has("digtest")) { yield return DigTest(); yield return Finish("digtest"); yield break; }
            bool restart = PffArgs.Get("sitetest") == "restart";
            PffSiteManager.Site S = null; string want = PffArgs.Get("site", ""); // C27: -pff-site sunlit | <id suffix>
            if (want == "sunlit") { var sun = SunDir(); float best = -2f; foreach (var s in M.Sites) { float d = Vector3.Dot(PffNav.Land.transform.TransformDirection((Vector3)(float3)s.Def.Dir), sun); if (d > best) { best = d; S = s; } } R("sunlit pick: " + (S != null ? S.Def.id : "none") + " sun dot " + F(best) + " (1 = sun overhead)"); }
            else if (want != "") foreach (var s in M.Sites) if (s.Def.id.EndsWith(want)) S = s;
            if (S == null) foreach (var s in M.Sites) if (s.Def.id.EndsWith("-S001")) S = s; if (S == null) S = M.Sites[0];
            var dir = S.Def.Dir; double sc = PffNav.Scale;
            R("target " + S.Def.id + " dir " + dir + " seed " + S.Def.seed);
            yield return Hover(dir, 150000, 1f); // C29: registration needs the observer >= 20 km; 1 s is enough (register_ms < 1)
            R("at 150 km: state " + S.S + " cave " + (S.Cave != null) + " lid " + (S.Lid != null) + " entrances " + M.Entrances() + " register_ms " + F(S.RegisterMs, "0.000"));
            yield return Descend(dir, 150000, 2.0, 9.0, S);
            float t = 0; while (S.S != PffSiteManager.St.Active && t < 20f) { t += Time.unscaledDeltaTime; yield return null; }
            R("active=" + (S.S == PffSiteManager.St.Active) + " latency_ms(prepare->active)=" + F(S.ActiveLatencyMs, "0") + " voxel_ready_ms=" + F(S.Vox != null ? S.Vox.ReadyMs : -1, "0") + " main-thread build ms=" + F(S.Vox != null ? S.Vox.BuildMs : -1) + " relief=" + F(S.Vox != null ? S.Vox.Relief : -1) + " rendered-match max|d| m=" + F(S.Vox != null ? S.Vox.RenderedMaxAbsM : -1, "0.000") + " cache: " + (S.Rec != null ? S.Rec.Note : "none"));
            yield return Rings("active", S, dir);
            if (restart) yield return Shots(dir, "site_restart", S.Def.holeRadius);
            int dug0 = S.Rec != null ? S.Rec.Edits.Count : 0;
            if (!restart)
            {
                yield return Shots(dir, "site_before", S.Def.holeRadius); // C27: undug state, same poses
                if (PffArgs.Has("seamdiag")) yield return SeamDiag(S, dir, "before");
                if (PffArgs.Has("seamonly")) { yield return Finish("seamdiag"); yield break; }
                yield return Hover(dir, 6, 1f);
                yield return Dig(S, dir, 20);
                yield return Physics(S, dir);
                yield return Shots(dir, "site_dug", S.Def.holeRadius);
                if (PffArgs.Has("seamdiag")) yield return SeamDiag(S, dir, "dug");
                yield return ArtifactControlled(S);
                yield return LodCycleActive(S, dir);
                M.SaveAll(true); yield return new WaitForSecondsRealtime(1f);
                R("saved: writes " + PffSiteCache.Writes + " bytes " + PffSiteCache.BytesWritten + " last_write_ms(worker) " + F(PffSiteCache.LastWriteMs) + " edits " + (S.Rec != null ? S.Rec.Edits.Count : 0) + " discovered " + (S.Rec != null ? S.Rec.Discovered.Count : 0));
                float probe = ValueBelow(S, dir, 1.0f); R("voxel value 1 m below the original surface at the centre after digging: " + F(probe, "0.000"));
                long mem0 = System.GC.GetTotalMemory(false);
                // leave and return
                yield return Climb(dir, 2.0, 1500000, 12f);
                t = 0; while (S.S != PffSiteManager.St.Dormant && t < 20f) { t += Time.unscaledDeltaTime; yield return null; }
                R("after leaving (1,500 km): state " + S.S + " patches alive " + M.ActivePatches() + " entrances " + M.Entrances() + " recycled " + M.Recycled + " managed MB " + F(System.GC.GetTotalMemory(false) / 1048576.0, "0.0"));
                yield return Hover(dir, 30000, 2f); // C20: teleport back to 30 km (registers again), then a normal descent; a 1,500 km descent at 2 km/s outlived the run timeout
                yield return Descend(dir, 30000, 2.0, 6.0, S);
                t = 0; while (S.S != PffSiteManager.St.Active && t < 20f) { t += Time.unscaledDeltaTime; yield return null; }
                float probe2 = ValueBelow(S, dir, 1.0f);
                R("returned: active=" + (S.S == PffSiteManager.St.Active) + " latency_ms=" + F(S.ActiveLatencyMs, "0") + " cache: " + (S.Rec != null ? S.Rec.Note : "none") + " | voxel value at the same point " + F(probe2, "0.000") + (Mathf.Abs(probe2 - probe) < 0.05f ? " (MATCHES the dug state)" : " (DIFFERS)"));
                yield return Rings("returned", S, dir);
                yield return CapTest(dir);
            }
            else R("restart check: edits replayed " + dug0 + ", discovered " + (S.Rec != null ? S.Rec.Discovered.Count + " [" + string.Join(",", S.Rec.Discovered) + "] recovered " + S.Rec.Recovered.Count + " [" + string.Join(",", S.Rec.Recovered) + "]" : "-1") + ", voxel value 1 m below centre " + F(ValueBelow(S, dir, 1f), "0.000"));
            R("manager max tick ms " + F(M.MaxTickMs) + " | refused_by_cap " + M.RefusedByCap + " | " + PffCollisionBridge.Status());
            yield return Finish(restart ? "sitetest_restart" : "sitetest");
        }

        float ValueBelow(PffSiteManager.Site S, double3 dir, float depth)
        {
            if (S.Vox == null || S.Vox.Patch == null) return float.NaN;
            var c = new Vector3(20f, 0f, 20f); float g = S.Vox.Patch.GroundHeightAt(20f, 20f) - depth; var vx = new int3((int)(c.x / 0.25f), (int)(g / 0.25f), (int)(c.z / 0.25f));
            return S.Vox.Patch.VoxelValueAt(vx);
        }

        IEnumerator Hover(double3 dir, double agl, float secs)
        {
            double sc = PffNav.Scale; PffNav.Place(dir * (PffNav.SurfaceR(dir) + agl / sc)); PffNav.Look(-dir, PffNav.Tangent(dir, new double3(0, 1, 0))); // look down at the terrain
            float t = 0; while (t < secs) { t += Time.unscaledDeltaTime; PffNav.MoveTo(dir * (PffNav.SurfaceR(dir) + agl / sc)); PffNav.Look(-dir, PffNav.Tangent(dir, new double3(0, 1, 0))); yield return null; }
        }

        IEnumerator Descend(double3 dir, double from, double to, double secs, PffSiteManager.Site S) // C29: time-based exponential descent (Anthony 4:24 PM: ~10 s from 150 km)
        {
            double sc = PffNav.Scale, agl = from; int frames = 0, unprotected = 0, lidFrames = 0, voxFrames = 0, nativeInside = 0, ringGap = 0; float worst = 0, tt = 0;
            PffNav.Place(dir * (PffNav.SurfaceR(dir) + agl / sc));
            while (agl > to + 1e-3)
            {
                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f); tt += dt; agl = math.max(to, from * math.pow(to / from, math.min(1.0, tt / secs)));
                PffNav.MoveTo(dir * (PffNav.SurfaceR(dir) + agl / sc)); PffNav.Look(-dir, PffNav.Tangent(dir, new double3(0, 1, 0))); yield return null;
                if (agl < 2000)
                {
                    frames++; float ms = Time.unscaledDeltaTime * 1000f; if (ms > worst) worst = ms;
                    var hit = Inside(dir, 0f); if (hit == null) unprotected++; else if (hit.name == "PFF lid") lidFrames++; else if (S.Vox != null && S.Vox.Patch != null && S.Vox.Patch.Owns(hit)) voxFrames++; else nativeInside++;
                    if (RingSupport(dir, S.Def.holeRadius * 1.4f, 16) < 16) ringGap++;
                }
            }
            R("descent " + F(from / 1000, "0") + " km -> " + F(to, "0") + " m: frames<2km " + frames + " | centre ray: no collider " + unprotected + ", lid " + lidFrames + ", voxel " + voxFrames + ", native " + nativeInside + " | outside-ring gap frames " + ringGap + " | worst frame " + F(worst, "0.0") + " ms | descent time " + F(tt, "0.0") + " s | state " + S.S);
        }

        IEnumerator Climb(double3 dir, double from, double to, float secs)
        {
            double sc = PffNav.Scale; float t = 0;
            while (t < secs) { t += Mathf.Min(Time.unscaledDeltaTime, 0.1f); double agl = from * math.pow(to / from, math.min(1.0, t / secs)); PffNav.MoveTo(dir * (PffNav.SurfaceR(dir) + agl / sc)); PffNav.Look(-dir, PffNav.Tangent(dir, new double3(0, 1, 0))); yield return null; }
        }

        Collider Inside(double3 dir, float off)
        {
            var tr = PffNav.Land.transform; var up = tr.TransformDirection((float3)dir); var s = tr.TransformPoint((float3)(dir * PffNav.SurfaceR(dir)));
            int n = UnityEngine.Physics.RaycastNonAlloc(s + up * 30f, -up, _h, 60f, ~0, QueryTriggerInteraction.Ignore); Collider best = null; float bd = 1e9f;
            for (int i = 0; i < n; i++) if (_h[i].distance < bd && _h[i].collider.attachedRigidbody == null) { bd = _h[i].distance; best = _h[i].collider; }
            return best;
        }

        int RingSupport(double3 dir, float radiusM, int rays, float tol = 2f)
        {
            var L = PffNav.Land; var tr = L.transform; double sc = PffNav.Scale; var t1 = PffNav.Tangent(dir, new double3(0, 1, 0)); var t2 = math.cross(dir, t1); int ok = 0;
            for (int k = 0; k < rays; k++)
            {
                double a = k * 2 * math.PI_DBL / rays; var d = math.normalize(dir * L.Radius + (t1 * math.cos(a) + t2 * math.sin(a)) * radiusM / sc);
                var sp = tr.TransformPoint((float3)(d * PffNav.SurfaceR(d))); var up = tr.TransformDirection((float3)d);
                int n = UnityEngine.Physics.RaycastNonAlloc(sp + up * 30f, -up, _h, 60f, ~0, QueryTriggerInteraction.Ignore); float best = 1e9f;
                for (int i = 0; i < n; i++) if (_h[i].collider.attachedRigidbody == null) best = Mathf.Min(best, Mathf.Abs(_h[i].distance - 30f));
                if (best < tol) ok++;
            }
            return ok;
        }

        IEnumerator Rings(string label, PffSiteManager.Site S, double3 dir)
        {
            yield return null; float r = S.Def.holeRadius; var sb = new StringBuilder(label + " rings (16 rays each, supported within 0.5 m of the authoritative surface): ");
            foreach (var f in new[] { 1.02f, 1.1f, 1.25f, 1.5f }) sb.Append(F(f, "0.00")).Append("r=").Append(RingSupport(dir, r * f, 16, 0.5f)).Append("/16 ");
            // inside: a native hit at 0.9r means the perimeter was not opened (invisible barrier)
            int nativeIn = 0; var diag = new StringBuilder(); var L = PffNav.Land; var tr = L.transform; double sc = PffNav.Scale; var t1 = PffNav.Tangent(dir, new double3(0, 1, 0)); var t2 = math.cross(dir, t1);
            for (int k = 0; k < 16; k++)
            {
                double a = k * math.PI_DBL / 8; var d = math.normalize(dir * L.Radius + (t1 * math.cos(a) + t2 * math.sin(a)) * r * 0.9 / sc);
                var sp = tr.TransformPoint((float3)(d * PffNav.SurfaceR(d))); var up = tr.TransformDirection((float3)d);
                int n = UnityEngine.Physics.RaycastNonAlloc(sp + up * 30f, -up, _h, 60f, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++) if (M.NativeRoot != null && _h[i].collider.transform.parent == M.NativeRoot && Mathf.Abs(_h[i].distance - 30f) < 0.5f) { nativeIn++; if (S.Vox != null && diag.Length < 900) { var g = _h[i].point - S.Vox.Frame.position; var uu = S.Vox.UpWorld; float hr = (g - uu * Vector3.Dot(g, uu)).magnitude; var mc = _h[i].collider as MeshCollider; diag.Append(" [k" + k + " " + _h[i].collider.name + " en=" + _h[i].collider.enabled + " mesh=" + (mc != null && mc.sharedMesh != null ? mc.sharedMesh.name + " v" + mc.sharedMesh.vertexCount : "?") + " r_from_centre=" + F(hr) + " h=" + F(Vector3.Dot(g, uu)) + "]"); } break; } // C27 diag
            }
            sb.Append("| 0.9r native hits " + nativeIn + "/16 (0 = perimeter fully opened)"); if (PffSiteManager.HoleCentreLand(S, out var clA)) sb.Append(" | exact cut audit: " + PffNativeCut.ExactAudit(M.NativeRoot, clA, S.Def.holeRadius) + (S.Cut != null ? " | cut exactChunks " + S.Cut.ExactChunks + " chunks " + S.Cut.Chunks + " subdiv " + S.Cut.TrisSubdiv : " | no cut")); if (diag.Length > 0) sb.Append(" | native diag:").Append(diag.ToString());
            R(sb.ToString());
        }

        IEnumerator Dig(PffSiteManager.Site S, double3 dir, int strokes)
        {
            var tr = PffNav.Land.transform; var up = tr.TransformDirection((float3)dir); var surf = tr.TransformPoint((float3)(dir * PffNav.SurfaceR(dir)));
            double sum = 0, max = 0; int ok = 0; float worst = 0; var frameMs = new List<float>();
            for (int i = 0; i < strokes; i++)
            {
                var p = surf - up * (0.3f * i) + tr.TransformDirection((float3)PffNav.Tangent(dir, new double3(0, 1, 0))) * ((i % 3) - 1) * 0.8f;
                double ms = M.Stroke(S, p, 1.2f, false, 0f); if (ms >= 0) { ok++; sum += ms; if (ms > max) max = ms; }
                for (int f = 0; f < 8; f++) { yield return null; float fm = Time.unscaledDeltaTime * 1000f; frameMs.Add(fm); if (fm > worst) worst = fm; }
            }
            float t = 0; while (S.Vox != null && S.Vox.Patch != null && !S.Vox.Patch.Idle && t < 5f) { t += Time.unscaledDeltaTime; yield return null; }
            frameMs.Sort(); float p99 = frameMs.Count > 0 ? frameMs[(int)(frameMs.Count * 0.99f)] : 0; float avg = 0; foreach (var x in frameMs) avg += x; avg /= Mathf.Max(1, frameMs.Count);
            R("dig: " + ok + "/" + strokes + " strokes applied, stroke main-thread ms avg " + F(sum / Mathf.Max(1, ok), "0.000") + " max " + F(max, "0.000") + " | frames during digging avg " + F(avg, "0.0") + " ms (" + F(1000 / Mathf.Max(0.01f, avg), "0") + " fps) p99 " + F(p99, "0.0") + " worst " + F(worst, "0.0") + " | discovered artifacts " + (S.Rec != null ? S.Rec.Discovered.Count : 0) + "/" + S.Artifacts + " | edits recorded " + (S.Rec != null ? S.Rec.Edits.Count : 0));
        }

        // C20: spheres start 3 m above the TOP collider found straight down (not above the authoritative surface: a voxel surface above
        // it would otherwise spawn the sphere inside solid ground and it would fall out through the back faces). Reported per offset:
        // surf = collider surface height vs the authoritative surface, rest = sphere bottom vs that collider surface (ok ~0), kind = collider.
        IEnumerator Physics(PffSiteManager.Site S, double3 dir)
        {
            var L = PffNav.Land; var tr = L.transform; double sc = PffNav.Scale; var t1 = PffNav.Tangent(dir, new double3(0, 1, 0));
            var list = new List<(GameObject go, double3 d, float surf, string kind)>();
            float[] offs = { 0f, 4f, 8f, 11f, 13f, 16f, 20f, 26f };
            foreach (var o in offs)
            {
                var d = math.normalize(dir * L.Radius + t1 * o / sc); var r = PffNav.SurfaceR(d); var up = tr.TransformDirection((float3)d);
                var top = tr.TransformPoint((float3)(d * (r + 30.0 / sc)));
                if (!UnityEngine.Physics.Raycast(top, -up, out var hit, 90f, ~(1 << 2), QueryTriggerInteraction.Ignore)) { list.Add((null, d, float.NaN, "NO_COLLIDER")); continue; }
                float surf = 30f - hit.distance; string kind = Kind(S, hit.collider);
                var go = GameObject.CreatePrimitive(PrimitiveType.Sphere); go.name = "PFF test sphere " + o; go.layer = 2; go.transform.SetParent(tr, true); go.transform.localScale = Vector3.one * (float)(0.6 / sc);
                go.transform.position = hit.point + up * 3.3f; var rb = go.AddComponent<Rigidbody>(); rb.useGravity = false; rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                list.Add((go, d, surf, kind));
            }
            float t = 0; while (t < 3f) { t += Time.fixedDeltaTime; foreach (var e in list) if (e.go != null) { var up = tr.TransformDirection((float3)e.d); e.go.GetComponent<Rigidbody>().AddForce(-up * 9.81f, ForceMode.Acceleration); } yield return new WaitForFixedUpdate(); }
            var sb = new StringBuilder("physics (0.6 m spheres from 3 m above the top collider; footprint r=" + S.Def.holeRadius + " m): ");
            int bad = 0;
            foreach (var e in list)
            {
                if (e.go == null) { sb.Append("@? ").Append(e.kind).Append(" | "); bad++; continue; }
                var up = tr.TransformDirection((float3)e.d); string rest = "n/a";
                if (UnityEngine.Physics.Raycast(e.go.transform.position + up * 3f, -up, out var h2, 40f, ~(1 << 2), QueryTriggerInteraction.Ignore)) { float b = (h2.distance - 3f) - 0.3f; rest = F(-b); if (Mathf.Abs(b) > 0.15f) bad++; }
                else { rest = "FELL_THROUGH"; bad++; }
                { var rb2 = e.go.GetComponent<Rigidbody>(); float gap = 9f; string on = "-"; foreach (var oc in UnityEngine.Physics.OverlapSphere(e.go.transform.position, 0.6f, ~(1 << 2), QueryTriggerInteraction.Ignore)) { if (oc.gameObject == e.go) continue; float gd = (oc.ClosestPoint(e.go.transform.position) - e.go.transform.position).magnitude - 0.3f; if (gd < gap) { gap = gd; on = Kind(S, oc.GetComponent<Collider>()); } } rest += " (contact gap " + F(gap) + " on " + on + ", speed " + F(rb2.linearVelocity.magnitude) + ", ground slope under centre " + (UnityEngine.Physics.Raycast(e.go.transform.position + up * 3f, -up, out var h3, 40f, ~(1 << 2), QueryTriggerInteraction.Ignore) ? F(Vector3.Angle(h3.normal, up), "0") + " deg" : "-") + ")"; }
                sb.Append(e.go.name.Replace("PFF test sphere ", "@")).Append("m surf ").Append(F(e.surf)).Append(" ").Append(e.kind).Append(" rest ").Append(rest).Append(" | ");
                Destroy(e.go);
            }
            R(sb.ToString() + "bad=" + bad + " (rest = sphere bottom above the collider below it, ok within +-0.15 m)");
        }

        string Kind(PffSiteManager.Site S, Collider c)
        {
            if (c == null) return "none"; if (c.name == "PFF lid") return "lid";
            if (S.Vox != null && S.Vox.Patch != null && S.Vox.Patch.Owns(c)) return "voxel";
            if (M.NativeRoot != null && c.transform.IsChildOf(M.NativeRoot)) return "native";
            return c.name;
        }

        IEnumerator CapTest(double3 dir)
        {
            var extra = new List<PffSiteManager.Site>(); int before = M.Entrances(), refusedBefore = M.RefusedByCap;
            for (int i = 0; i < 80; i++)
            {
                double y = 1 - (i + 0.5) / 80.0 * 2, rr = math.sqrt(math.max(0, 1 - y * y)), th = i * 2.399963;
                var s = M.TestRegister(new double3(math.cos(th) * rr, y, math.sin(th) * rr)); if (s != null) extra.Add(s);
            }
            R("cap: entrances before " + before + ", added " + extra.Count + ", now " + M.Entrances() + " (limit " + PffSiteManager.Cap + "), refused " + (M.RefusedByCap - refusedBefore) + ", no exception");
            yield return new WaitForSecondsRealtime(1f);
            foreach (var s in extra) M.TestUnregister(s);
            yield return null; R("cap: after recycling " + M.Entrances() + " entrances");
        }


        // C23: standalone screenshots for visual verification (t87u: automated tests alone do not establish visual quality)
        static Vector3 SunDir() { Light b = null; foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.type == LightType.Directional && l.isActiveAndEnabled && (b == null || l.intensity > b.intensity)) b = l; return b != null ? -b.transform.forward : Vector3.up; }


        // C30 seam diagnosis (Anthony 4:27 PM: cracks between voxel sections and along the perimeter). Measures the voxel mesh itself:
        // every chunk-border edge must be matched by an identical edge of the neighbouring chunk; an unmatched open edge inside the disc
        // is a geometric crack (chunk boundary mismatch). Then screenshots with only the voxel layer / only native terrain drawn.
        static long QK(Vector3 p) { long x = (long)Mathf.Round(p.x * 200f), y = (long)Mathf.Round(p.y * 200f), z = (long)Mathf.Round(p.z * 200f); return (x * 73856093L) ^ (y * 19349663L) ^ (z * 83492791L); }
        void MeshSeams(PffSiteManager.Site S, string tag)
        {
            if (S.Vox == null || S.Vox.Root == null) { R("seams " + tag + ": no voxel root"); return; }
            var up = S.Vox.UpWorld; var c0 = S.Vox.Frame.position;
            var mfs = S.Vox.Root.GetComponentsInChildren<MeshFilter>(false);
            var edgeOwners = new Dictionary<long, List<int>>(); var edgeEnds = new Dictionary<long, (Vector3 a, Vector3 b)>();
            var vertHash = new Dictionary<long, List<(Vector3 p, int c)>>();
            float rmax = 0; int chunks = 0, tris = 0, openTotal = 0;
            for (int ci = 0; ci < mfs.Length; ci++)
            {
                var mr = mfs[ci].GetComponent<MeshRenderer>(); var m = mfs[ci].sharedMesh; if (mr == null || !mr.enabled || m == null || m.vertexCount == 0) continue;
                chunks++; var v = m.vertices; var t = m.triangles; var tr = mfs[ci].transform; tris += t.Length / 3;
                var w = new Vector3[v.Length];
                for (int i = 0; i < v.Length; i++)
                {
                    w[i] = tr.TransformPoint(v[i]); var g = w[i] - c0; float hr = (g - up * Vector3.Dot(g, up)).magnitude; if (hr > rmax) rmax = hr;
                    long cell = QK(new Vector3(Mathf.Floor(w[i].x * 4f), Mathf.Floor(w[i].y * 4f), Mathf.Floor(w[i].z * 4f)) / 200f);
                    List<(Vector3, int)> l; if (!vertHash.TryGetValue(cell, out l)) vertHash[cell] = l = new List<(Vector3, int)>(); l.Add((w[i], ci));
                }
                var cnt = new Dictionary<long, int>(); var ends = new Dictionary<long, (Vector3, Vector3)>();
                for (int i = 0; i < t.Length; i += 3)
                    for (int e = 0; e < 3; e++)
                    {
                        Vector3 a = w[t[i + e]], b = w[t[i + (e + 1) % 3]]; long ka = QK(a), kb = QK(b); long k = ka < kb ? ka * 31 + kb : kb * 31 + ka;
                        int n; cnt.TryGetValue(k, out n); cnt[k] = n + 1; ends[k] = (a, b);
                    }
                foreach (var kv in cnt) if (kv.Value == 1)
                {
                    openTotal++; List<int> o; if (!edgeOwners.TryGetValue(kv.Key, out o)) edgeOwners[kv.Key] = o = new List<int>(); o.Add(ci); edgeEnds[kv.Key] = ends[kv.Key];
                }
            }
            _discR = rmax; float rin = rmax - 1.0f; int interior = 0, matched = 0, unmatched = 0; float unLen = 0, maxGap = 0, maxGapR = 0; var sample = new StringBuilder();
            foreach (var kv in edgeOwners)
            {
                var e = edgeEnds[kv.Key]; Vector3 mid = (e.a + e.b) * 0.5f; var g = mid - c0; float hr = (g - up * Vector3.Dot(g, up)).magnitude; var ml = S.Vox.Root.InverseTransformPoint(mid); if (Mathf.Abs(ml.x - 20f) > 19.5f || Mathf.Abs(ml.z - 20f) > 19.5f || ml.y < 0.5f) continue; // C30b: interior of the 40 m square (not its outer edge or floor)
                interior++; if (kv.Value.Count >= 2) { matched++; continue; }
                unmatched++; unLen += (e.b - e.a).magnitude;
                // nearest vertex of ANOTHER chunk to this edge midpoint (searches the 3x3x3 quarter-metre cells around it)
                float best = 9f; int own = kv.Value[0];
                for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
                {
                    long cell = QK(new Vector3(Mathf.Floor(mid.x * 4f) + dx, Mathf.Floor(mid.y * 4f) + dy, Mathf.Floor(mid.z * 4f) + dz) / 200f);
                    List<(Vector3 p, int c)> l; if (!vertHash.TryGetValue(cell, out l)) continue;
                    foreach (var q in l) if (q.c != own) { float d = (q.p - mid).magnitude; if (d < best) best = d; }
                }
                if (best < 9f && best > maxGap) { maxGap = best; maxGapR = hr; }
                if (sample.Length < 700) sample.Append(" [x " + F(ml.x, "0.0") + " z " + F(ml.z, "0.0") + " y " + F(ml.y, "0.0") + " r " + F(hr) + " len " + F((e.b - e.a).magnitude) + " gap " + (best < 9f ? F(best) : ">0.75") + "]");
            }
            R("seams " + tag + ": chunks rendered " + chunks + ", tris " + tris + ", disc radius " + F(rmax) + " m | open edges " + openTotal + ", interior (r < " + F(rin) + ") " + interior + ": matched by neighbour " + matched + ", UNMATCHED " + unmatched + " (length " + F(unLen) + " m, max gap to other chunk " + F(maxGap, "0.000") + " m at r " + F(maxGapR) + ")" + (unmatched > 0 ? " | samples:" + sample : ""));
        }


        // C30 collision seam grid: 0.1 m ray grid over the whole 40 m patch (patch-local, chunk borders every 8 m). Classifies the first
        // collider under each point (voxel / native / none) and finds holes, height steps between neighbouring samples, native colliders
        // above the voxel ground, and the voxel-vs-native height difference around the rendered disc edge.
        float _discR = 20f;
        static string VRange(Mesh m) { var v = m.vertices; if (v.Length == 0) return "empty"; Vector3 lo = v[0], hi = v[0]; foreach (var p in v) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); } var t = m.triangles; int nz = 0; float zx = 0; for (int i = 0; i < t.Length; i += 3) { float zz = Mathf.Max(v[t[i]].z, Mathf.Max(v[t[i + 1]].z, v[t[i + 2]].z)); if (zz > 7.76f) nz++; if (zz > zx) zx = zz; } return lo.ToString("F3") + "-" + hi.ToString("F3") + " tris>z7.76=" + nz + " idx=" + t.Length + " sub=" + m.subMeshCount + " sub0=" + m.GetSubMesh(0).indexCount; }
        static string Cover(Mesh m, float px, float pz)
        {
            var v = m.vertices; var t = m.triangles; int n = 0; var sb = new StringBuilder(); float best = 99f; Vector3 bc = Vector3.zero; int near = 0;
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                float d = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z); var cen = (a + b + c) / 3f; float dd = new Vector2(cen.x - px, cen.z - pz).magnitude;
                if (dd < 0.3f && Mathf.Abs(cen.y - 7.3f) < 3f) { near++; if (near <= 6) sb.Append(" near[" + a.ToString("F3") + b.ToString("F3") + c.ToString("F3") + "]"); }
                if (dd < best) { best = dd; bc = cen; }
                if (Mathf.Abs(d) < 1e-9f) continue;
                float l1 = ((b.z - c.z) * (px - c.x) + (c.x - b.x) * (pz - c.z)) / d, l2 = ((c.z - a.z) * (px - c.x) + (a.x - c.x) * (pz - c.z)) / d, l3 = 1f - l1 - l2;
                if (l1 >= 0 && l2 >= 0 && l3 >= 0) { n++; if (n <= 4) sb.Append(" in@y" + (l1 * a.y + l2 * b.y + l3 * c.y).ToString("F3") + (d > 0 ? "+" : "-")); }
            }
            return "contain " + n + " nearestCentroid " + best.ToString("F3") + " " + bc.ToString("F3") + " nearCount " + near + sb;
        }
        string HoleDetail(PffSiteManager.Site S, float x, float z)
        {
            var root = S.Vox.Root; int cx = Mathf.FloorToInt(x / 8f), cz = Mathf.FloorToInt(z / 8f); var sb = new StringBuilder(" {hole " + F(x) + "," + F(z) + ": chunks");
            foreach (Transform ch in root.GetComponentsInChildren<Transform>(true))
                if (ch.name.StartsWith("VoxelChunk_" + cx + "_") && ch.name.EndsWith("_" + cz))
                { var mc = ch.GetComponentInChildren<MeshCollider>(true); var mf = ch.GetComponentInChildren<MeshFilter>(true); sb.Append(" " + ch.name.Substring(11) + " col=" + (mc == null ? "none" : (mc.enabled + "/" + (mc.sharedMesh != null ? mc.sharedMesh.vertexCount : -1))) + " vis=" + (mf != null && mf.sharedMesh != null ? mf.sharedMesh.vertexCount + " vrange " + VRange(mf.sharedMesh) + " goLocal " + ch.localPosition.ToString("F2") + " cover " + Cover(mf.sharedMesh, x - ch.localPosition.x, z - ch.localPosition.z) : "-1")); }
            var o = root.TransformPoint(new Vector3(x, 40f, z)); var all = UnityEngine.Physics.RaycastAll(o, -root.up, 90f, ~0, QueryTriggerInteraction.Collide);
            UnityEngine.Physics.SyncTransforms(); var allS = UnityEngine.Physics.RaycastAll(o, -root.up, 90f, ~0, QueryTriggerInteraction.Collide); sb.Append(" | after SyncTransforms hits " + allS.Length);
            foreach (Transform ch2 in root.GetComponentsInChildren<Transform>(true)) if (ch2.name.StartsWith("VoxelChunk_" + cx + "_") && ch2.name.EndsWith("_" + cz)) { var mc2 = ch2.GetComponentInChildren<MeshCollider>(true); var mf2 = ch2.GetComponentInChildren<MeshFilter>(true); if (mc2 == null) continue; RaycastHit h2; bool ok2 = mc2.Raycast(new Ray(o, -root.up), out h2, 90f); sb.Append(" | " + ch2.name.Substring(11) + " collider.Raycast " + ok2 + (ok2 ? "@" + F(root.InverseTransformPoint(h2.point).y, "0.000") : "") + " sameMesh " + (mf2 != null && ReferenceEquals(mc2.sharedMesh, mf2.sharedMesh)) + " colBounds " + mc2.bounds.size.ToString("F2") + " layer " + mc2.gameObject.layer + " convex " + mc2.convex + " cook " + mc2.cookingOptions); }
            sb.Append(" | column: " + S.Vox.Patch.DiagColumn(x, z).Substring(0, 60));
            bool bf = UnityEngine.Physics.queriesHitBackfaces; UnityEngine.Physics.queriesHitBackfaces = true; var allB = UnityEngine.Physics.RaycastAll(o, -root.up, 90f, ~0, QueryTriggerInteraction.Collide); UnityEngine.Physics.queriesHitBackfaces = bf;
            sb.Append(" | backface-inclusive hits " + allB.Length); foreach (var hh in allB) sb.Append(" " + hh.collider.name + "@" + F(root.InverseTransformPoint(hh.point).y) + " n.y " + F(root.InverseTransformDirection(hh.normal).y));
            sb.Append(" | all hits " + all.Length); foreach (var hh in all) sb.Append(" " + hh.collider.name + "@" + F(root.InverseTransformPoint(hh.point).y));
            return sb.Append("}").ToString();
        }
        static bool NearBorder(float v) { float m = Mathf.Repeat(v, 8f); return m < 0.15f || m > 7.85f; }
        float _hcx = 20f, _hcz = 20f; double _edgeSum; int _edgeN; float _edgeMax; double _sqSum, _sqAbs; int _sqN, _sqUp5; float _sqMaxUp, _sqMaxDn;
        readonly int[] _inHoleBins = new int[5]; float _inHoleMaxAbove; readonly StringBuilder _inHoleSamp = new StringBuilder();
        IEnumerator CollisionSeams(PffSiteManager.Site S, string tag)
        {
            if (S.Vox == null || S.Vox.Root == null) yield break;
            System.Array.Clear(_inHoleBins, 0, 5); _inHoleMaxAbove = 0; _inHoleSamp.Length = 0; _edgeSum = 0; _edgeN = 0; _edgeMax = 0; _sqSum = 0; _sqAbs = 0; _sqN = 0; _sqUp5 = 0; _sqMaxUp = 0; _sqMaxDn = 0;
            { var hc = PffSiteManager.HoleCentrePatch(S); _hcx = hc.x; _hcz = hc.z; }
            var root = S.Vox.Root; var upL = Vector3.up; const float step = 0.1f; int n = 400;
            var h = new float[n * n]; var kind = new byte[n * n]; float maxPerim = 0, sumPerim = 0; int cntPerim = 0, nativeAbove = 0, nativeAboveBorder = 0;
            int done = 0, nativeAboveHole = 0; var samp = new StringBuilder(); var hsamp = new StringBuilder();
            for (int j = 0; j < n; j++)
            {
                for (int i = 0; i < n; i++)
                {
                    float x = (i + 0.5f) * step, z = (j + 0.5f) * step; var o = root.TransformPoint(new Vector3(x, 40f, z)); var d = -root.up;
                    int c = UnityEngine.Physics.RaycastNonAlloc(o, d, _h, 90f, ~0, QueryTriggerInteraction.Ignore);
                    float best = 1e9f, hv = float.NaN, hn = float.NaN; byte k = 0;
                    for (int q = 0; q < c; q++)
                    {
                        var col = _h[q].collider; bool vox = S.Vox.Patch != null && S.Vox.Patch.Owns(col); bool nat = M.NativeRoot != null && col.transform.parent == M.NativeRoot;
                        float y = root.InverseTransformPoint(_h[q].point).y;
                        if (vox && (float.IsNaN(hv) || y > hv)) hv = y; if (nat && (float.IsNaN(hn) || y > hn)) hn = y;
                        if ((vox || nat) && _h[q].distance < best) { best = _h[q].distance; k = vox ? (byte)1 : (byte)2; }
                    }
                    int ix = j * n + i; kind[ix] = k; h[ix] = k == 1 ? hv : k == 2 ? hn : float.NaN;
                    float r = Mathf.Sqrt((x - _hcx) * (x - _hcx) + (z - _hcz) * (z - _hcz));
                    if (!float.IsNaN(hv) && !float.IsNaN(hn) && r > S.Def.holeRadius + 0.05f && r < S.Def.holeRadius + 0.6f) { float es = Mathf.Abs(hn - hv); _edgeSum += es; _edgeN++; if (es > _edgeMax) _edgeMax = es; }
                    if (!float.IsNaN(hv) && !float.IsNaN(hn) && (x < 0.6f || x > 39.4f || z < 0.6f || z > 39.4f)) { float sd2 = hv - hn; _sqSum += sd2; _sqAbs += Mathf.Abs(sd2); _sqN++; if (sd2 > _sqMaxUp) _sqMaxUp = sd2; if (-sd2 > _sqMaxDn) _sqMaxDn = -sd2; if (sd2 > 0.05f) _sqUp5++; } // C40: patch square edge (outer boundary)
                    if (!float.IsNaN(hv) && !float.IsNaN(hn) && Mathf.Abs(r - _discR) < 1.5f) { float dd = Mathf.Abs(hv - hn); sumPerim += dd; cntPerim++; if (dd > maxPerim) maxPerim = dd; }
                    if (k == 2 && !float.IsNaN(hv) && hn > hv + 0.02f && r < _discR - 0.5f) { nativeAbove++; if (NearBorder(x) || NearBorder(z)) nativeAboveBorder++; if (r < S.Def.holeRadius) { nativeAboveHole++; int bin = r < 6f ? 0 : r < 10f ? 1 : r < 11f ? 2 : r < 11.5f ? 3 : 4; _inHoleBins[bin]++; _inHoleMaxAbove = Mathf.Max(_inHoleMaxAbove, hn - hv); if (_inHoleSamp.Length < 700) { string nm = "?"; for (int q = 0; q < c; q++) if (M.NativeRoot != null && _h[q].collider.transform.parent == M.NativeRoot) nm = _h[q].collider.name; _inHoleSamp.Append(" (r " + F(r) + " +" + F(hn - hv) + " " + nm + ")"); } } }
                }
                done += n; if (done >= 8000) { done = 0; yield return null; }
            }
            int holes = 0, holesBorder = 0, holesPerim = 0, steps = 0, stepsBorder = 0, stepsPerim = 0; float maxStep = 0;
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++)
            {
                int ix = j * n + i; float x = (i + 0.5f) * step, z = (j + 0.5f) * step; float r = Mathf.Sqrt((x - _hcx) * (x - _hcx) + (z - _hcz) * (z - _hcz)); if (r > _discR + 3f) continue;
                bool nb = NearBorder(x) || NearBorder(z), np = Mathf.Abs(r - _discR) < 1f;
                if (kind[ix] == 0) { holes++; if (nb) holesBorder++; if (np) holesPerim++; if (holes <= 4) hsamp.Append(HoleDetail(S, x, z)); if (hsamp.Length < 700 && (holes % 7 == 1)) hsamp.Append(" (" + F(x, "0.0") + "," + F(z, "0.0") + " r" + F(r, "0.0") + ")"); continue; }
                for (int e = 0; e < 2; e++)
                {
                    int i2 = i + (e == 0 ? 1 : 0), j2 = j + (e == 1 ? 1 : 0); if (i2 >= n || j2 >= n) continue; int ix2 = j2 * n + i2; if (kind[ix2] == 0) continue;
                    float dh = Mathf.Abs(h[ix2] - h[ix]); if (dh <= 0.25f) continue;
                    steps++; if (nb) stepsBorder++; if (np) stepsPerim++; if (dh > maxStep) maxStep = dh;
                    if (samp.Length < 800) samp.Append(" step" + F(dh) + "(" + F(x, "0.0") + "," + F(z, "0.0") + " r" + F(r, "0.0") + " " + (kind[ix] == 1 ? "v" : "n") + (kind[ix2] == 1 ? "v" : "n") + ")");
                }
            }
            R("outer patch edge " + tag + " (square boundary band 0.6 m, voxel collider minus native collider): n " + _sqN + " mean " + F(_sqN > 0 ? (float)(_sqSum / _sqN) : 0f, "0.000") + " mean|d| " + F(_sqN > 0 ? (float)(_sqAbs / _sqN) : 0f, "0.000") + " voxel above max " + F(_sqMaxUp, "0.000") + " below max " + F(_sqMaxDn, "0.000") + " | voxel >5 cm above native " + _sqUp5);
            R("hole edge " + tag + ": exact centre (patch) " + F(_hcx, "0.000") + "," + F(_hcz, "0.000") + (S.Cave != null ? " | cave transform says " + S.Vox.Root.InverseTransformPoint(S.Cave.transform.position).ToString("F3") : "") + " | frame centre 20,20 | native-vs-voxel collider step just outside the hole edge (r " + F(S.Def.holeRadius + 0.05f) + "-" + F(S.Def.holeRadius + 0.6f) + "): mean " + F(_edgeN > 0 ? (float)(_edgeSum / _edgeN) : 0f, "0.000") + " max " + F(_edgeMax, "0.000") + " m (" + _edgeN + " pts)");
            R("native above voxel inside hole " + tag + ": r<6 " + _inHoleBins[0] + ", 6-10 " + _inHoleBins[1] + ", 10-11 " + _inHoleBins[2] + ", 11-11.5 " + _inHoleBins[3] + ", 11.5-12 " + _inHoleBins[4] + " | max native above voxel " + F(_inHoleMaxAbove) + " m |" + _inHoleSamp);
            R("collision grid " + tag + " (0.1 m, 160k rays, disc r " + F(_discR) + "): holes " + holes + " (at chunk borders " + holesBorder + ", at disc edge " + holesPerim + ") | steps > 0.25 m " + steps + " (chunk borders " + stepsBorder + ", disc edge " + stepsPerim + ", max " + F(maxStep) + " m) | native collider above voxel inside disc " + nativeAbove + " (chunk borders " + nativeAboveBorder + ", inside hole r<" + F(S.Def.holeRadius) + ": " + nativeAboveHole + ") | voxel-vs-native height at disc edge: mean " + F(cntPerim > 0 ? sumPerim / cntPerim : 0, "0.000") + " max " + F(maxPerim, "0.000") + " m (" + cntPerim + " pts) | hole samples:" + hsamp + " | step samples:" + samp);
        }


        // C31 mesh truth: per chunk, top-facing triangle heights vs the undug ground (stale mesh / offset) and down-facing triangles at
        // the surface (flipped winding).
        readonly StringBuilder _downs = new StringBuilder();
        void MeshTruth(PffSiteManager.Site S, string tag)
        {
            _downs.Length = 0;
            var root = S.Vox.Root; var P = S.Vox.Patch; var sb = new StringBuilder(); int totDown = 0, totUp = 0, badChunks = 0; float worst = 0;
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(false))
            {
                var mr = mf.GetComponent<MeshRenderer>(); var m = mf.sharedMesh; if (mr == null || !mr.enabled || m == null || m.vertexCount < 3) continue;
                var v = m.vertices; var t = m.triangles; var tr = mf.transform; int up = 0, down = 0, off = 0; float maxd = 0, sumd = 0; Vector3 at = Vector3.zero;
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    Vector3 a = root.InverseTransformPoint(tr.TransformPoint(v[t[i]])), b = root.InverseTransformPoint(tr.TransformPoint(v[t[i + 1]])), c = root.InverseTransformPoint(tr.TransformPoint(v[t[i + 2]]));
                    var n = Vector3.Cross(b - a, c - a); float area = n.magnitude; if (area < 1e-7f) continue; n /= area; var cen = (a + b + c) / 3f;
                    float g = P.GroundHeightAt(cen.x, cen.z), d = cen.y - g;
                    if (Mathf.Abs(d) > 1.0f) continue; // surface band only (walls / floor / pits ignored)
                    if (n.y > 0.3f) { up++; sumd += Mathf.Abs(d); if (Mathf.Abs(d) > 0.2f) off++; if (Mathf.Abs(d) > maxd) { maxd = Mathf.Abs(d); at = cen; } }
                    else if (n.y < -0.3f) { down++; if (_downs.Length < 900) _downs.Append(" (" + F(cen.x, "0.00") + "," + F(cen.y, "0.00") + "," + F(cen.z, "0.00") + " ny " + F(n.y) + ")"); }
                }
                totDown += down; totUp += up; if (maxd > worst) worst = maxd;
                if (down > 0 || off > 0) { badChunks++; if (sb.Length < 1400) sb.Append(" [" + mf.gameObject.name.Replace("VoxelChunk_", "") + " up " + up + " down " + down + " off>0.2m " + off + " mean|d| " + F(up > 0 ? sumd / up : 0, "0.000") + " max " + F(maxd) + " at " + F(at.x, "0.0") + "," + F(at.y, "0.0") + "," + F(at.z, "0.0") + "]"); }
            }
            R("down-facing samples " + tag + ":" + _downs);
            R("mesh truth " + tag + ": surface tris up " + totUp + ", DOWN-facing " + totDown + ", worst |height - ground| " + F(worst) + " m, chunks with issues " + badChunks + " |" + sb);
        }


        // C32 CPU coverage grid: rasterises every rendered voxel chunk's triangles (root-local, CPU mesh data) onto the same 0.1 m grid as
        // the collision grid. Separates real mesh gaps (no triangle covers the point) from physics-only misses, and measures the surface
        // height step between neighbouring grid points, split into chunk-border and interior.
        readonly StringBuilder _ext = new StringBuilder();
        void CpuCoverage(PffSiteManager.Site S, string tag)
        {
            _ext.Length = 0;
            var root = S.Vox.Root; var P = S.Vox.Patch; const int N = 400; const float st = 0.1f; var ys = new float[N * N]; var cnt = new byte[N * N]; var owner = new short[N * N];
            for (int i = 0; i < ys.Length; i++) { ys[i] = float.NaN; owner[i] = -1; }
            short ci = 0; var names = new System.Collections.Generic.List<string>();
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(false))
            {
                var mr = mf.GetComponent<MeshRenderer>(); var m = mf.sharedMesh; if (mr == null || !mr.enabled || m == null || m.vertexCount < 3) continue;
                names.Add(mf.gameObject.name.Replace("VoxelChunk_", "")); var v = m.vertices; var t = m.triangles; var tr = mf.transform;
                var w = new Vector3[v.Length]; for (int i = 0; i < v.Length; i++) w[i] = root.InverseTransformPoint(tr.TransformPoint(v[i]));
                { Vector3 lo = w[0], hi = w[0]; foreach (var q in w) { lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q); } var lp = root.InverseTransformPoint(tr.position); _ext.Append(" [" + names[names.Count - 1] + " go " + lp.ToString("F3") + " rot " + (Quaternion.Inverse(root.rotation) * tr.rotation).eulerAngles.ToString("F1") + " sc " + tr.lossyScale.x.ToString("F4") + " x " + lo.x.ToString("F3") + ".." + hi.x.ToString("F3") + " y " + lo.y.ToString("F3") + ".." + hi.y.ToString("F3") + " z " + lo.z.ToString("F3") + ".." + hi.z.ToString("F3") + "]"); }
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    Vector3 a = w[t[i]], b = w[t[i + 1]], c = w[t[i + 2]];
                    float d = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z); if (Mathf.Abs(d) < 1e-10f) continue;
                    int x0 = Mathf.Max(0, Mathf.CeilToInt((Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - 0.05f) / st)), x1 = Mathf.Min(N - 1, Mathf.FloorToInt((Mathf.Max(a.x, Mathf.Max(b.x, c.x)) - 0.05f) / st));
                    int z0 = Mathf.Max(0, Mathf.CeilToInt((Mathf.Min(a.z, Mathf.Min(b.z, c.z)) - 0.05f) / st)), z1 = Mathf.Min(N - 1, Mathf.FloorToInt((Mathf.Max(a.z, Mathf.Max(b.z, c.z)) - 0.05f) / st));
                    for (int gx = x0; gx <= x1; gx++) for (int gz = z0; gz <= z1; gz++)
                    {
                        float px = 0.05f + gx * st, pz = 0.05f + gz * st;
                        float l1 = ((b.z - c.z) * (px - c.x) + (c.x - b.x) * (pz - c.z)) / d, l2 = ((c.z - a.z) * (px - c.x) + (a.x - c.x) * (pz - c.z)) / d, l3 = 1f - l1 - l2;
                        if (l1 < -1e-5f || l2 < -1e-5f || l3 < -1e-5f) continue;
                        float y = l1 * a.y + l2 * b.y + l3 * c.y; int k = gx * N + gz; if (cnt[k] < 255) cnt[k]++;
                        if (float.IsNaN(ys[k]) || y > ys[k]) { ys[k] = y; owner[k] = ci; }
                    }
                }
                ci++;
            }
            int holes = 0, holesB = 0, stepB = 0, stepI = 0, ownerChange = 0; float maxB = 0, maxI = 0, sumB = 0; var hs = new StringBuilder(); var ss = new StringBuilder();
            float r2 = _discR * _discR;
            for (int gx = 0; gx < N; gx++) for (int gz = 0; gz < N; gz++)
            {
                float px = 0.05f + gx * st, pz = 0.05f + gz * st; float dx = px - _hcx, dz = pz - _hcz; if (dx * dx + dz * dz > r2) continue;
                int k = gx * N + gz; bool border = Mathf.Abs(px - Mathf.Round(px / 8f) * 8f) < 0.11f || Mathf.Abs(pz - Mathf.Round(pz / 8f) * 8f) < 0.11f;
                if (cnt[k] == 0) { holes++; if (border) holesB++; if (hs.Length < 500) hs.Append(" (" + F(px) + "," + F(pz) + ")"); continue; }
                if (gx + 1 < N && !float.IsNaN(ys[k + N])) { float dd = Mathf.Abs(ys[k + N] - ys[k]); bool oc = owner[k + N] != owner[k]; if (oc) { ownerChange++; sumB += dd; if (dd > maxB) maxB = dd; if (dd > 0.05f) { stepB++; if (ss.Length < 700) ss.Append(" [" + F(px) + "," + F(pz) + " " + names[owner[k]] + "=" + F(ys[k], "0.000") + " " + names[owner[k + N]] + "=" + F(ys[k + N], "0.000") + "]"); } } else { if (dd > maxI) maxI = dd; if (dd > 0.1f) stepI++; } }
                if (gz + 1 < N && !float.IsNaN(ys[k + 1])) { float dd = Mathf.Abs(ys[k + 1] - ys[k]); bool oc = owner[k + 1] != owner[k]; if (oc) { ownerChange++; sumB += dd; if (dd > maxB) maxB = dd; if (dd > 0.05f) { stepB++; if (ss.Length < 700) ss.Append(" [" + F(px) + "," + F(pz) + " " + names[owner[k]] + "=" + F(ys[k], "0.000") + " " + names[owner[k + 1]] + "=" + F(ys[k + 1], "0.000") + "]"); } } else { if (dd > maxI) maxI = dd; if (dd > 0.1f) stepI++; } }
            }
            R("chunk extents " + tag + " (root-local):" + _ext);
            R("cpu coverage " + tag + " (rendered meshes, 0.1 m grid inside disc r " + F(_discR) + "): uncovered " + holes + " (chunk borders " + holesB + ")" + (hs.Length > 0 ? " e.g." + hs : "") + " | neighbour-chunk pairs of grid points " + ownerChange + ": mean |dy| " + F(ownerChange > 0 ? sumB / ownerChange : 0, "0.000") + " max " + F(maxB, "0.000") + ", > 0.05 m " + stepB + " | same-chunk max step " + F(maxI, "0.000") + ", > 0.1 m " + stepI + (ss.Length > 0 ? " | cross-chunk steps:" + ss : ""));
        }
        // C32 collider truth: compares every chunk's MeshCollider with its MeshFilter (mesh object, vertices, indices, world matrix), tests the
        // covering triangle at a known hole against fresh colliders cooked from a copy of the rendered mesh with different cooking options,
        // then force-recooks every live chunk collider and re-runs the collision grid.
        bool RayHits(MeshCollider c, Vector3 o, Vector3 d, out float y, Transform root) { RaycastHit h; bool ok = c.Raycast(new Ray(o, d), out h, 90f); y = ok ? root.InverseTransformPoint(h.point).y : float.NaN; return ok; }
        IEnumerator ColliderTruth(PffSiteManager.Site S, string tag)
        {
            var root = S.Vox.Root; int chunks = 0, diffMesh = 0, diffMatrix = 0, diffData = 0, disabled = 0; float maxMat = 0; var sb = new StringBuilder();
            foreach (var mc in root.GetComponentsInChildren<MeshCollider>(true))
            {
                var mf = mc.GetComponent<MeshFilter>() ?? mc.GetComponentInParent<MeshFilter>(); if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount < 3) continue; chunks++;
                if (!mc.enabled || mc.sharedMesh == null) { disabled++; if (sb.Length < 400) sb.Append(" disabled:" + mc.name); continue; }
                var a = mc.transform.localToWorldMatrix; var b = mf.transform.localToWorldMatrix; float md = 0; for (int i = 0; i < 16; i++) md = Mathf.Max(md, Mathf.Abs(a[i] - b[i])); if (md > 1e-5f) diffMatrix++; maxMat = Mathf.Max(maxMat, md);
                if (!ReferenceEquals(mc.sharedMesh, mf.sharedMesh)) { diffMesh++; var va = mc.sharedMesh.vertices; var vb = mf.sharedMesh.vertices; var ta = mc.sharedMesh.triangles; var tb = mf.sharedMesh.triangles; bool same = va.Length == vb.Length && ta.Length == tb.Length; if (same) for (int i = 0; i < va.Length && same; i++) same = va[i] == vb[i]; if (same) for (int i = 0; i < ta.Length && same; i++) same = ta[i] == tb[i]; if (!same) diffData++; }
            }
            R("collider truth " + tag + ": chunks " + chunks + ", collider disabled/null " + disabled + ", different Mesh object " + diffMesh + " (different data " + diffData + "), collider vs renderer world matrix differs " + diffMatrix + " (max element diff " + F(maxMat, "0.000000") + ") | autoSyncTransforms " + UnityEngine.Physics.autoSyncTransforms + " simulationMode " + UnityEngine.Physics.simulationMode + sb);
            // covering-triangle test at known holes
            var pts = new Vector2[] { new Vector2(14.15f, 7.95f), new Vector2(14.25f, 7.95f), new Vector2(14.35f, 7.95f) };
            var tests = new StringBuilder();
            foreach (var p in pts)
            {
                int cx = Mathf.FloorToInt(p.x / 8f), cz = Mathf.FloorToInt(p.y / 8f);
                foreach (var mc in root.GetComponentsInChildren<MeshCollider>(true))
                {
                    if (!mc.name.StartsWith("VoxelChunk_" + cx + "_") || !mc.name.EndsWith("_" + cz)) continue; var mf = mc.GetComponent<MeshFilter>(); if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount < 3) continue;
                    var o = root.TransformPoint(new Vector3(p.x, 40f, p.y)); var d = -root.up; float y;
                    tests.Append(" {" + F(p.x) + "," + F(p.y) + " " + mc.name.Substring(11) + " live " + (RayHits(mc, o, d, out y, root) ? F(y, "0.000") : "MISS"));
                    var copy = new Mesh(); copy.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32; copy.vertices = mf.sharedMesh.vertices; copy.triangles = mf.sharedMesh.triangles; copy.RecalculateBounds();
                    var opts = new[] { mc.cookingOptions, MeshColliderCookingOptions.None, mc.cookingOptions & ~(MeshColliderCookingOptions.WeldColocatedVertices | MeshColliderCookingOptions.EnableMeshCleaning), MeshColliderCookingOptions.EnableMeshCleaning, MeshColliderCookingOptions.WeldColocatedVertices };
                    var names = new[] { "copy-sameopts", "copy-None", "copy-noWeldNoClean", "copy-cleanOnly", "copy-weldOnly" };
                    for (int k = 0; k < opts.Length; k++)
                    {
                        var go = new GameObject("pff_cooktest"); go.transform.SetPositionAndRotation(mc.transform.position, mc.transform.rotation); go.transform.localScale = mc.transform.lossyScale; var tc = go.AddComponent<MeshCollider>(); tc.cookingOptions = opts[k]; tc.sharedMesh = copy;
                        UnityEngine.Physics.SyncTransforms(); tests.Append(" " + names[k] + " " + (RayHits(tc, o, d, out y, root) ? F(y, "0.000") : "MISS")); Destroy(go);
                    }
                    { var m = mc.sharedMesh; mc.sharedMesh = null; mc.sharedMesh = m; UnityEngine.Physics.SyncTransforms(); tests.Append(" live-recooked " + (RayHits(mc, o, d, out y, root) ? F(y, "0.000") : "MISS")); }
                    tests.Append("}"); Destroy(copy);
                }
            }
            R("collider cook test " + tag + ":" + tests);
            {
                Transform c100 = null; foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == "VoxelChunk_1_0_0") c100 = t;
                if (c100 != null)
                {
                    var hs = new StringBuilder(); for (var t = c100; t != null; t = t.parent) hs.Append(" <" + t.name + " lp " + t.localPosition.ToString("F3") + " lr " + t.localRotation.eulerAngles.ToString("F2") + " ls " + t.localScale.ToString("G6") + " wp " + t.position.ToString("F3") + ">");
                    R("hierarchy " + tag + ":" + hs);
                    var o = root.TransformPoint(new Vector3(14.15f, 40f, 7.95f)); var lo = c100.InverseTransformPoint(o); var ld = c100.InverseTransformDirection(-root.up);
                    var mf = c100.GetComponent<MeshFilter>(); R("hole ray in chunk 1_0_0 local: origin " + lo.ToString("F4") + " dir " + ld.ToString("F5") + " | cover there " + (mf != null ? Cover(mf.sharedMesh, lo.x + ld.x * (lo.y - 7.3f) / -ld.y, lo.z + ld.z * (lo.y - 7.3f) / -ld.y) : "-"));
                }
            }
            for (int f = 0; f < 3; f++) { var sbF = new StringBuilder(); foreach (var t in root.GetComponentsInChildren<Transform>(false)) if (t.name == "VoxelChunk_1_0_0" || t.name == "VoxelChunk_0_0_0" || t.name == "VoxelChunk_1_0_1") sbF.Append(" " + t.name.Substring(11) + " " + root.InverseTransformPoint(t.position).ToString("F4")); R("frame " + Time.frameCount + " chunk root-local positions:" + sbF + " | root wp " + root.position.ToString("F3")); yield return null; }
            yield return null;
            int n = 0; foreach (var mc in root.GetComponentsInChildren<MeshCollider>(true)) if (mc.enabled && mc.sharedMesh != null) { var m = mc.sharedMesh; mc.sharedMesh = null; mc.sharedMesh = m; n++; }
            UnityEngine.Physics.SyncTransforms(); yield return new WaitForFixedUpdate();
            R("collider recook " + tag + ": " + n + " live chunk colliders re-assigned (same mesh, same options); collision grid follows");
            yield return CollisionSeams(S, tag + "_recooked");
        }
        IEnumerator SeamDiag(PffSiteManager.Site S, double3 dir, string tag)
        {
            MeshSeams(S, tag);
            MeshTruth(S, tag);
            CpuCoverage(S, tag);
            { var rt = S.Vox.Root; var cam = Camera.main; float mag = rt.position.magnitude; R("precision " + tag + ": voxel root world pos " + rt.position.ToString("F2") + " |p| " + F(mag, "0.0") + " m, float ulp there " + F(mag * 1.1920929e-7f, "0.0000") + " m, rot " + rt.rotation.eulerAngles.ToString("F1") + ", lossyScale " + rt.lossyScale.ToString("F3") + " | camera " + (cam != null ? cam.transform.position.ToString("F2") : "none") + " | chunk0 world " + (rt.childCount > 0 ? rt.GetChild(0).position.ToString("F2") : "-")); }
            if (S.Vox != null && S.Vox.Patch != null) R("voxel " + tag + ": " + S.Vox.Patch.DiagSharedFaces());
            yield return CollisionSeams(S, tag);
            yield return ColliderTruth(S, tag);
            if (S.Vox != null && S.Vox.Root != null) { var pc = PffSiteManager.HoleCentrePatch(S); R("drawn perimeter " + tag + ": lod hold " + PffLodHold.Status + " | centre " + F(pc.x) + "," + F(pc.z) + " | " + S.Vox.DrawnVsVoxel(pc.x, pc.z, new[] { S.Def.holeRadius - 2f, S.Def.holeRadius - 0.75f, S.Def.holeRadius + 0.25f, S.Def.holeRadius + 1f, S.Def.holeRadius + 1.5f, S.Def.holeRadius + 2f, S.Def.holeRadius + 3f, 17f, 19.6f }, 180)); }
            if (S.Vox == null || S.Vox.Root == null) yield break;
            var rs = S.Vox.Root.GetComponentsInChildren<MeshRenderer>(false); var old = new int[rs.Length];
            for (int i = 0; i < rs.Length; i++) { old[i] = rs[i].gameObject.layer; rs[i].gameObject.layer = 31; }
            yield return Shots(dir, tag + "_voxonly", S.Def.holeRadius, 1 << 31);
            yield return Shots(dir, tag + "_nativeonly", S.Def.holeRadius, ~(1 << 31));
            // C30c: same voxel-only view with a plain URP/Lit material (no DigClip shader): separates shader discard from mesh gaps
            var plain = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.6f, 0.6f, 0.6f) }; var oldM = new Material[rs.Length];
            for (int i = 0; i < rs.Length; i++) { oldM[i] = rs[i].sharedMaterial; rs[i].sharedMaterial = plain; }
            yield return Shots(dir, tag + "_voxplain", S.Def.holeRadius, 1 << 31);
            for (int i = 0; i < rs.Length; i++) if (rs[i] != null) rs[i].sharedMaterial = oldM[i];
            for (int i = 0; i < rs.Length; i++) if (rs[i] != null) rs[i].gameObject.layer = old[i];
        }

        IEnumerator Shots(double3 dir, string tag, float r, int mask = -1)
        {
            if (PffArgs.Has("noshots")) yield break;
            var cam = Camera.main; int oldMask = cam != null ? cam.cullingMask : -1; if (cam != null && mask != -1) cam.cullingMask = mask; // C30
            R("shots " + tag + ": sun dot at site " + F(Vector3.Dot(PffNav.Land.transform.TransformDirection((Vector3)(float3)dir), SunDir())) + " (>0.3 = daylight)");
            double sc = PffNav.Scale; var c = dir * PffNav.SurfaceR(dir); var t1 = PffNav.Tangent(dir, new double3(0, 1, 0)); var t2 = math.normalize(math.cross(dir, t1));
            var poses = new (string n, double e, double nn, double h, bool down)[] { ("oblique", 0, -2.2 * r, 0.9 * r, false), ("edge_eye", 0, -1.25 * r, 1.7, false), ("side", 2.0 * r, 0.3 * r, 0.5 * r, false), ("top", 0, 0, 3.0 * r, true) };
            string dirOut = PffArgs.Get("out", Application.persistentDataPath);
            foreach (var p in poses)
            {
                var R0 = PffNav.Land.Radius * sc; var d = math.normalize(dir + (t1 * p.e + t2 * p.nn) / R0);
                var pos = d * (PffNav.SurfaceR(d) + p.h / sc);
                PffNav.Place(pos);
                if (p.down) PffNav.Look(-dir, t2); else PffNav.Look(math.normalize(c + dir * (0.5 / sc) - pos), dir);
                yield return new WaitForSecondsRealtime(2.5f);
                yield return new WaitForEndOfFrame();
                var file = Path.Combine(dirOut, "pff_shot_" + PffArgs.Get("run", "x") + "_" + tag + "_" + p.n + ".png");
                ScreenCapture.CaptureScreenshot(file); yield return null; yield return null;
                R("screenshot " + tag + "/" + p.n + ": " + file);
            }
            if (cam != null) cam.cullingMask = oldMask;
        }

        // C26: controlled artifact test - dig straight down onto a known artifact position (patch-local, from MakeArtifacts), then recover it
        IEnumerator ArtifactControlled(PffSiteManager.Site S)
        {
            if (S.ArtifactPos == null || S.Rec == null || S.Vox == null) { R("artifact controlled: no artifacts"); yield break; }
            int k = -1; for (int i = 0; i < S.ArtifactPos.Length; i++) if (!S.Rec.Discovered.Contains(i)) { k = i; break; }
            if (k < 0) { R("artifact controlled: all already discovered"); yield break; }
            var a = S.ArtifactPos[k]; float top = S.Vox.Patch.GroundHeightAt(a.x, a.z); int n = 0;
            for (float y = top; y >= a.y - 0.2f && !S.Rec.Discovered.Contains(k) && n < 40; y -= 0.5f)
            {
                var w = S.Vox.Root.TransformPoint(new Vector3(a.x, y, a.z)); if (M.Stroke(S, w, 1.0f, false) >= 0) n++;
                for (int f = 0; f < 4; f++) yield return null;
            }
            float t = 0; while (!S.Vox.Patch.Idle && t < 5f) { t += Time.unscaledDeltaTime; yield return null; }
            bool disc = S.Rec.Discovered.Contains(k); bool rec = disc && M.Recover(S, k);
            R("artifact controlled: #" + k + " at patch (" + F(a.x) + ", " + F(a.y) + ", " + F(a.z) + "), depth " + F(top - a.y) + " m below ground, strokes " + n + ", discovered " + disc + ", recovered " + rec + " | totals discovered " + S.Rec.Discovered.Count + " recovered " + S.Rec.Recovered.Count);
        }

        // C26: LOD cycle while the designated site stays Active (30 km and back): native collision must not reappear inside the footprint
        IEnumerator LodCycleActive(PffSiteManager.Site S, double3 dir)
        {
            double sc = PffNav.Scale; int recut0 = PffSiteManager.GuardRecuts;
            yield return Climb(dir, 6, 30000, 6f);
            int gap = 0, inside = 0, frames = 0; double agl = 30000;
            while (agl > 2.01) { float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f); agl = math.max(2, agl - math.min(2000, (agl - 2) * 2) * dt); PffNav.MoveTo(dir * (PffNav.SurfaceR(dir) + agl / sc)); PffNav.Look(-dir, PffNav.Tangent(dir, new double3(0, 1, 0))); yield return null; if (agl < 100) { frames++; if (RingSupport(dir, S.Def.holeRadius * 1.25f, 16) < 16) gap++; } }
            yield return new WaitForSecondsRealtime(2f);
            R("designated LOD cycle (30 km and back, state " + S.S + "): outside-ring (1.25r) gap frames below 100 m " + gap + "/" + frames + "; native guard re-cuts " + (PffSiteManager.GuardRecuts - recut0) + ", guard max ms " + F(PffSiteManager.GuardMaxMs));
            yield return Rings("designated after LOD cycle", S, dir);
            yield return Physics(S, dir);
            yield return Shots(dir, "site_afterlod", S.Def.holeRadius);
        }


        // Dig-anywhere texture check: do not use the fixed PickSite salt, which landed on the night side and underwater.
        // Choose a spot offset from a designated land site, sunlit (sun dot > 0.3), and, where an ocean exists, at least 40 m above sea level across the patch.
        double3 PickDrySunlitDigDir()
        {
            var sun = SunDir();
            bool ocean = GameObject.Find("SgtOcean") != null;
            double scale = PffNav.Scale;
            double radiusM = PffNav.Land.Radius * scale;
            double3 best = default; float bestSun = -2f; string bestId = "none"; double bestAlt = 0; bool found = false;
            foreach (var site in M.Sites)
            {
                var sd = site.Def.Dir;
                var tan = PffNav.Tangent(sd, new double3(0, 1, 0));
                var bit = math.normalize(math.cross(sd, tan));
                for (int k = 0; k < 8; k++)
                {
                    double a = k * math.PI / 4.0;
                    var side = math.normalize(tan * math.cos(a) + bit * math.sin(a));
                    var cand = PffNav.Rotate(sd, side, 90.0 / radiusM);
                    double alt = (PffNav.SurfaceR(cand) - PffNav.Land.Radius) * scale;
                    if (ocean && alt < 40.0) continue;
                    bool dry = true;
                    if (ocean)
                    {
                        var ct = PffNav.Tangent(cand, new double3(0, 1, 0));
                        var cb = math.normalize(math.cross(cand, ct));
                        for (int j = 0; j < 8 && dry; j++)
                        {
                            double b = j * math.PI / 4.0;
                            var rs = math.normalize(ct * math.cos(b) + cb * math.sin(b));
                            var rp = PffNav.Rotate(cand, rs, 30.0 / radiusM);
                            if ((PffNav.SurfaceR(rp) - PffNav.Land.Radius) * scale < 40.0) dry = false;
                        }
                    }
                    if (!dry) continue;
                    float sdn = Vector3.Dot(PffNav.Land.transform.TransformDirection((Vector3)(float3)cand), sun);
                    if (sdn > bestSun) { bestSun = sdn; best = cand; bestId = site.Def.id; bestAlt = alt; found = true; }
                }
            }
            if (!found || bestSun <= 0.3f)
            {
                R("dig spot pick failed: no sunlit site at least 40 m above the waterline (ocean " + ocean + ", best sun dot " + F(bestSun) + ")");
                return best;
            }
            R("dig spot pick: offset 90 m from " + bestId + " sun dot " + F(bestSun) + " alt " + F(bestAlt) + " m ocean " + ocean + " (>0.3 = daylight, alt margin 40 m)");
            return best;
        }
        IEnumerator DigTest()
        {
            double sc = PffNav.Scale; var dir = PickDrySunlitDigDir();
            if (math.lengthsq(dir) < 0.5) { R("dig test stopped: no sunlit dig-anywhere spot above the waterline"); yield break; }
            yield return Hover(dir, 2.0, 6f);
            // C23: the dig test teleports from orbit; wait for native LOD convergence under the spot (collider within 0.35 m of the
            // authoritative surface, max 45 s, LodBudget raised meanwhile) so rings/physics measure the excavation, not a coarse chunk
            { var lb = PffNav.Land.LodBudget; PffNav.Land.LodBudget = Mathf.Max(lb, 0.004f); float tw = 0; int good = 0;
              while (tw < 45f && good < 10) { tw += Time.unscaledDeltaTime; yield return null; var trw = PffNav.Land.transform; var cp = trw.TransformPoint((float3)(dir * (PffNav.SurfaceR(dir) + 30.0 / sc))); var uw = (cp - trw.position).normalized;
                if (UnityEngine.Physics.Raycast(cp, -uw, out var hw, 60f, ~(1 << 2), QueryTriggerInteraction.Ignore)) { double3 lw = PffNav.ReadLocal(PffNav.Land, hw.point); double off = (math.length(lw) - PffNav.SurfaceR(dir)) * sc; good = math.abs(off) < 0.35 ? good + 1 : 0; } else good = 0; }
              PffNav.Land.LodBudget = lb; R("native LOD convergence wait at the dig spot: " + F(tw, "0.0") + " s (converged " + (good >= 10) + ")"); }
            var tr = PffNav.Land.transform; var surf = tr.TransformPoint((float3)(dir * PffNav.SurfaceR(dir)));
            var s = M.StartDigSpot(surf); float t = 0;
            while ((s.Vox.S != PffVoxelSite.State.Ready || s.Rec == null) && t < 10f) { t += Time.unscaledDeltaTime; yield return null; }
            R("standby build: ready=" + (s.Vox.S == PffVoxelSite.State.Ready) + " in " + F(s.Vox.ReadyMs, "0") + " ms (main-thread heights+objects " + F(s.Vox.BuildMs) + " ms; target ~100 ms), relief " + F(s.Vox.Relief) + " m, rendered-match " + s.Vox.RenderedMatched + " samples max|d| " + F(s.Vox.RenderedMaxAbsM, "0.000") + " m, cache " + (s.Rec != null ? s.Rec.Note : "?"));
            yield return Rings("standby (nothing cut yet)", s, dir);
            M.CommitDigSpot(s); yield return null; yield return null; yield return null;
            R("commit: voxel colliders " + s.Vox.Patch.EnabledColliderCount + " live; hole " + (s.Cave != null) + " " + F(s.RegisterMs, "0.000") + " ms; cut " + (s.Cut != null ? s.Cut.Chunks + " chunks, " + s.Cut.TrisSplit + " split, " + s.Cut.TrisRemoved + " removed, " + s.Cut.TrisKept + " kept, build " + F(s.Cut.CutMs) + " ms + parallel bake wait " + F(s.Cut.BakeWaitMs) + " ms" : "none"));
            yield return Rings("committed", s, dir);
            yield return Hover(dir, 6, 1f);
            yield return Dig(s, dir, 15);
            yield return Physics(s, dir);
            yield return Shots(dir, "dig_dug", s.Def.holeRadius);
            if (PffArgs.Has("rimdiag")) { yield return RimDiag(s, "dug"); if (PffArgs.Has("rimonly")) yield break; } // C61 diag
            // LOD cycle with origin snaps while active
            yield return Climb(dir, 6, 30000, 6f);
            int gap = 0, frames = 0; double agl = 30000; while (agl > 2.01) { float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f); agl = math.max(2, agl - math.min(2000, (agl - 2) * 2) * dt); PffNav.MoveTo(dir * (PffNav.SurfaceR(dir) + agl / sc)); PffNav.Look(-dir, PffNav.Tangent(dir, new double3(0, 1, 0))); yield return null; if (agl < 100) { frames++; if (RingSupport(dir, s.Def.holeRadius * 1.25f, 16) < 16) gap++; } }
            yield return new WaitForSecondsRealtime(2f);
            R("LOD cycle (30 km and back): outside-ring (1.25r) gap frames below 100 m " + gap + "/" + frames + "; swapped chunk colliders still alive " + (s.Cut != null ? s.Cut.Alive() + "/" + s.Cut.Chunks : "-"));
            yield return Rings("after LOD cycle", s, dir);
            yield return Shots(dir, "dig_afterlod", s.Def.holeRadius);
            M.SaveAll(true);
            // deactivate: voxel collision stays until native ground inside is verified
            M.RemoveDigSpot(s); yield return new WaitForSecondsRealtime(1f);
            R("deactivated: state " + s.S + " voxel patch alive " + (s.Vox != null) + " (kept until native ground is verified)");
            yield return Climb(dir, 2, 30000, 6f); agl = 30000; while (agl > 2.01) { float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f); agl = math.max(2, agl - math.min(2000, (agl - 2) * 2) * dt); PffNav.MoveTo(dir * (PffNav.SurfaceR(dir) + agl / sc)); PffNav.Look(-dir, PffNav.Tangent(dir, new double3(0, 1, 0))); yield return null; }
            t = 0; while (s.S != PffSiteManager.St.Dormant && t < 10f) { t += Time.unscaledDeltaTime; yield return null; }
            R("after second LOD cycle: state " + s.S + " voxel alive " + (s.Vox != null));
            yield return Rings("restored", s, dir);
        }

// C61 diag (XEN-7, Anthony 2:11 PM: see-through gaps at the dig edge "seem to be the corners"). Read-only except for a temporary
        // magenta sheet under the rim (test only, destroyed after). Grid around the hole centre, r 10-20 m, 1 deg: native drawn = a SHOWN SGT
        // leaf covers the point and it is outside our exact cut disc; voxel drawn = a voxel collider (same Mesh as the renderer, C32) under the
        // point and inside the show rim. Gap = neither. Also reports SGT leaf sizes at the rim and the chunk renderer state.
        IEnumerator RimDiag(PffSiteManager.Site S, string tag)
        {
            if (S == null || S.Vox == null || S.Vox.Root == null || S.Vox.Patch == null) { R("rimdiag " + tag + ": no site"); yield break; }
            yield return new WaitForSecondsRealtime(1f);
            var land = PffNav.Land; double sc = PffNav.Scale; var hc = PffSiteManager.HoleCentrePatch(S);
            float margin = PffDigClip.I != null ? PffDigClip.I.sgtHoleMargin : 1.25f, cutR = S.Def.holeRadius + 0.25f + margin;
            float showR = cutR + (PffDigClip.I != null ? PffDigClip.I.rimShowDilateCells : 3f) * 0.25f;
            var leaves = PffDrawnSurface.Leaves(land, S.Def.Dir, 30.0 / sc, out var note);
            var lay = DMI.Xenoarch.Experimental.VoxelPatch.Moon.VoxelPatchMoonRenderedHeights.Layout(); int nv = lay != null ? lay.VertexCount : 0; int seg = 0; while ((seg + 1) * (seg + 2) / 2 < nv) seg++;
            System.Func<double3, double3> Sc = p => math.normalize(p) * (double)land.Radius; /* C61: leaf corners are unit-length, scale to the surface */ var lsb = new StringBuilder(); int ln = 0; double emin = 1e9, emax = 0, esum = 0; int dmin = 999, dmax = -1;
            foreach (var L in leaves)
            {
                var cp = S.Vox.PatchFromLand(Sc((L.a + L.b + L.c) / 3.0)); float cr = new Vector2(cp.x - hc.x, cp.z - hc.z).magnitude; if (cr < 6f || cr > 26f) continue;
                double e1 = math.length(Sc(L.a) - Sc(L.b)) * sc, e2 = math.length(Sc(L.b) - Sc(L.c)) * sc, e3 = math.length(Sc(L.c) - Sc(L.a)) * sc, em = math.max(e1, math.max(e2, e3));
                ln++; emin = math.min(emin, em); emax = math.max(emax, em); esum += em; dmin = Mathf.Min(dmin, L.depth); dmax = Mathf.Max(dmax, L.depth);
                if (lsb.Length < 1500) { var pa = S.Vox.PatchFromLand(Sc(L.a)); var pb = S.Vox.PatchFromLand(Sc(L.b)); var pc2 = S.Vox.PatchFromLand(Sc(L.c)); lsb.Append(" [d" + L.depth + " edge " + F(em, "0.0") + " m (" + F(pa.x - hc.x, "0.0") + "," + F(pa.z - hc.z, "0.0") + ")(" + F(pb.x - hc.x, "0.0") + "," + F(pb.z - hc.z, "0.0") + ")(" + F(pc2.x - hc.x, "0.0") + "," + F(pc2.z - hc.z, "0.0") + ")]"); }
            }
            R("rimdiag " + tag + ": cut disc " + F(cutR) + " m, show rim " + F(showR) + " m, lod hold " + PffLodHold.Status + ", lodBudget " + land.LodBudget + " minTri " + land.MinimumTriangleSize + " | shown SGT leaves (centroid r 6-26 m): " + ln + ", depth " + dmin + "-" + dmax + ", longest edge min/mean/max " + F(emin, "0.0") + "/" + F(esum / Mathf.Max(1, ln), "0.0") + "/" + F(emax, "0.0") + " m; " + nv + " drawn vertices per leaf = " + seg + " segments per edge -> drawn triangle edge ~" + F(seg > 0 ? emax / seg : 0, "0.00") + " m (max leaf) " + (note ?? "") + " | leaves (patch xz from hole centre):" + lsb);
            var up = S.Vox.UpWorld; PffDrawnSurface.Leaf last = null; int total = 0, gaps = 0, noLeafOut = 0, noVoxIn = 0, voxOff = 0;
            var rows = new List<string>();
            for (int ia = 0; ia < 360; ia++)
            {
                float a = ia * Mathf.Deg2Rad, ca = Mathf.Cos(a), sa = Mathf.Sin(a); float g0 = -1, g1 = -1; string kinds = "";
                for (int ir = 0; ir <= 40; ir++)
                {
                    float rr = 10f + ir * 0.25f, px = hc.x + ca * rr, pz = hc.z + sa * rr; if (px < 0.1f || pz < 0.1f || px > 39.9f || pz > 39.9f) continue; total++;
                    var d = S.Vox.DirAtPatch(px, pz); bool leaf = false;
                    if (last != null && DMI.Xenoarch.Experimental.VoxelPatch.VoxelPatchRenderedSurface.Contains(last.a, last.b, last.c, d)) leaf = true;
                    else foreach (var L in leaves) if (DMI.Xenoarch.Experimental.VoxelPatch.VoxelPatchRenderedSurface.Contains(L.a, L.b, L.c, d)) { leaf = true; last = L; break; }
                    bool vox = false; var o = S.Vox.Root.TransformPoint(new Vector3(px, 60f, pz));
                    int n = UnityEngine.Physics.RaycastNonAlloc(o, -up, _h, 140f, ~0, QueryTriggerInteraction.Ignore);
                    for (int i = 0; i < n; i++) if (S.Vox.Patch.Owns(_h[i].collider)) { vox = true; var mr = _h[i].collider.GetComponent<MeshRenderer>(); if (mr != null && !mr.enabled) voxOff++; break; }
                    bool nat = leaf && rr > cutR - 0.05f, vis = vox && rr < showR;
                    if (!leaf && rr > cutR) noLeafOut++;
                    if (!vox && rr < showR) noVoxIn++;
                    if (!nat && !vis) { gaps++; if (g0 < 0) g0 = rr; g1 = rr; string k = (leaf ? "L" : "-") + (vox ? "V" : "-"); if (!kinds.Contains(k)) kinds += k + " "; }
                }
                if (g0 >= 0 && rows.Count < 120) rows.Add(ia + "deg r " + F(g0) + "-" + F(g1) + " " + kinds.Trim());
                if (ia % 20 == 19) yield return null;
            }
            R("rimdiag " + tag + " grid: " + total + " points, GAPS " + gaps + " | no shown native leaf outside the cut " + noLeafOut + " | no voxel surface inside the show rim " + noVoxIn + " | voxel hits on a disabled renderer " + voxOff + " | gap azimuths (L = native leaf there, V = voxel there): " + string.Join("; ", rows));
            var rs = S.Vox.Root.GetComponentsInChildren<MeshRenderer>(true); int on = 0, empty = 0; foreach (var mr in rs) { if (mr.enabled && mr.gameObject.activeInHierarchy) on++; var mf = mr.GetComponent<MeshFilter>(); if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount == 0) empty++; }
            R("rimdiag " + tag + " chunks: renderers " + rs.Length + ", enabled " + on + ", empty mesh " + empty + ", RenderOnlyEditedChunks " + S.Vox.Patch.RenderOnlyEditedChunks);
            if (PffArgs.Has("noshots")) yield break;
            // C61b: magenta backstop that follows the ground 0.5 m under the voxel seed heights (only r > cut + 0.25 m, so the dug pit never sees it),
            // plus curtains 40 m down the four patch edges. A ray that slips under the native surface and is not stopped by the voxel ground ends on it.
            // Counted in-engine per pose and per rim configuration (same frame, same LOD), so no visual judgement is involved.
            var sh = S.Vox.SeedHeights; int res = 161; if (sh == null || sh.Length < res * res) { R("rimdiag " + tag + ": no seed heights"); yield break; }
            var verts = new List<Vector3>(); var tris = new List<int>(); float r0 = cutR + 0.25f; /* past every dug cell: strokes stay inside the cut */
            for (int j = 0; j < res; j++) for (int i = 0; i < res; i++) verts.Add(new Vector3(i * 0.25f, sh[j * res + i] - 0.5f, j * 0.25f));
            for (int j = 0; j < res - 1; j++) for (int i = 0; i < res - 1; i++)
            {
                float rr = new Vector2((i + 0.5f) * 0.25f - hc.x, (j + 0.5f) * 0.25f - hc.z).magnitude; if (rr < r0) continue;
                int v0 = j * res + i; tris.Add(v0); tris.Add(v0 + res); tris.Add(v0 + 1); tris.Add(v0 + 1); tris.Add(v0 + res); tris.Add(v0 + res + 1);
            }
            System.Action<int, int> curtain = (ia, ib) => { int n0 = verts.Count; var A = verts[ia]; var B = verts[ib]; verts.Add(A); verts.Add(B); verts.Add(A + Vector3.down * 40f); verts.Add(B + Vector3.down * 40f); tris.Add(n0); tris.Add(n0 + 1); tris.Add(n0 + 2); tris.Add(n0 + 1); tris.Add(n0 + 3); tris.Add(n0 + 2); };
            for (int i = 0; i < res - 1; i++) { curtain(i, i + 1); curtain((res - 1) * res + i, (res - 1) * res + i + 1); curtain(i * res, (i + 1) * res); curtain(i * res + res - 1, (i + 1) * res + res - 1); }
            var bm = new Mesh(); bm.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32; bm.SetVertices(verts); bm.SetTriangles(tris, 0); bm.RecalculateBounds();
            var sheet = new GameObject("PFF C61 gap backstop"); sheet.layer = 30; sheet.transform.SetParent(S.Vox.Root, false);
            sheet.AddComponent<MeshFilter>().sharedMesh = bm; var smr = sheet.AddComponent<MeshRenderer>();
            var smat = new Material(Shader.Find("Universal Render Pipeline/Unlit")); smat.SetColor("_BaseColor", Color.magenta); smat.SetFloat("_Cull", 0f); smr.sharedMaterial = smat;
            smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; smr.receiveShadows = false;
            var rsV = S.Vox.Root.GetComponentsInChildren<MeshRenderer>(false); var oldL = new int[rsV.Length]; for (int i = 0; i < rsV.Length; i++) { if (rsV[i].gameObject == sheet) continue; oldL[i] = rsV[i].gameObject.layer; rsV[i].gameObject.layer = 31; }
            int landLayer = land != null ? land.gameObject.layer : 0; int maskGround = (1 << 31) | (1 << 30) | (1 << landLayer);
            R("rimdiag " + tag + " backstop: " + verts.Count + " verts, " + (tris.Count / 3) + " tris, 0.5 m under seed heights for r > " + F(r0) + " m + patch-edge curtains | landscape layer " + landLayer + " (ground mask = voxel + backstop + landscape layer)");
            var dc = PffDigClip.I; var push = typeof(PffDigClip).GetMethod("PushRim", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            float b0 = dc != null ? dc.rimBandCells : 0.35f, h0 = dc != null ? dc.rimHideMeters : 0.12f, k0 = dc != null ? dc.rimSkirtMeters : 0.15f, t0 = dc != null ? dc.rimTuckMeters : 0.04f;
            string[] cfgN = { "A_C61", "O_preC61_hide0.12_skirt0.15", "B_C61_nodither", "Z_nobackstop" }; int NC = cfgN.Length;
            var sum = new long[NC, 2]; var posesHit = new int[NC, 2]; var worst = new int[NC, 2]; var worstN = new string[NC, 2]; byte[] worstPng = null; string worstPngN = "";
            var poses = new List<(string n, float cx, float cz, float h, float tx, float tz)>();
            for (int k = 0; k < 16; k++) { float a = k * 22.5f * Mathf.Deg2Rad, ca = Mathf.Cos(a), sa = Mathf.Sin(a); poses.Add(("in" + (k * 22.5f).ToString("0.#", CultureInfo.InvariantCulture), hc.x + ca * 7f, hc.z + sa * 7f, 1.7f, hc.x + ca * 14f, hc.z + sa * 14f)); poses.Add(("low" + (k * 22.5f).ToString("0.#", CultureInfo.InvariantCulture), hc.x + ca * 10f, hc.z + sa * 10f, 0.5f, hc.x + ca * 15f, hc.z + sa * 15f)); }
            for (int k = 0; k < 32; k++) { float a = k * 11.25f * Mathf.Deg2Rad, ca = Mathf.Cos(a), sa = Mathf.Sin(a); poses.Add(("graze" + (k * 11.25f).ToString("0.##", CultureInfo.InvariantCulture), hc.x + ca * 11f, hc.z + sa * 11f, 0.3f, hc.x + ca * 17f, hc.z + sa * 17f)); }
            for (int k = 0; k < 8; k++) { float a = k * 45f * Mathf.Deg2Rad, ca = Mathf.Cos(a), sa = Mathf.Sin(a); poses.Add(("out" + (k * 45), hc.x + ca * 22f, hc.z + sa * 22f, 1.7f, hc.x + ca * 13f, hc.z + sa * 13f)); }
            var cam = Camera.main; int oldMask = cam != null ? cam.cullingMask : -1; var perPose = new StringBuilder();
            foreach (var P in poses)
            {
                var d0 = S.Vox.DirAtPatch(P.cx, P.cz); var pos = d0 * (PffNav.SurfaceR(d0) + P.h / sc); PffNav.Place(pos);
                var dt = S.Vox.DirAtPatch(P.tx, P.tz); var tp = dt * PffNav.SurfaceR(dt); PffNav.Look(math.normalize(tp - pos), S.Def.Dir);
                yield return new WaitForSecondsRealtime(1.5f);
                string line = "";
                for (int c = 0; c < NC; c++)
                {
                    if (dc != null) { dc.rimBandCells = c == 2 ? 0.1f : b0; dc.rimHideMeters = c == 1 ? 0.12f : h0; dc.rimSkirtMeters = c == 1 ? 0.15f : k0; dc.rimTuckMeters = t0; if (push != null) push.Invoke(dc, null); }
                    sheet.SetActive(c != 3);
                    for (int m = 0; m < 1; m++) /* landscape is on layer 0, so the ground mask equals the full view */
                    {
                        if (cam != null) cam.cullingMask = m == 0 ? oldMask : maskGround;
                        yield return null; yield return new WaitForEndOfFrame();
                        var tex = ScreenCapture.CaptureScreenshotAsTexture(); var px = tex.GetPixels32(); int cnt = 0;
                        for (int i = 0; i < px.Length; i++) { var q = px[i]; if (q.r > 150 && q.b > 150 && q.g < 100) cnt++; }
                        sum[c, m] += cnt; if (cnt > 0) posesHit[c, m]++; if (cnt > worst[c, m]) { worst[c, m] = cnt; worstN[c, m] = P.n; if (c == 1 && m == 0) { worstPng = tex.EncodeToPNG(); worstPngN = P.n; } }
                        Destroy(tex);
                        line += (m == 0 ? " " : "/") + cnt;
                    }
                }
                perPose.Append(" " + P.n + ":" + line.Trim());
            }
            if (cam != null) cam.cullingMask = oldMask;
            if (dc != null) { dc.rimBandCells = b0; dc.rimHideMeters = h0; dc.rimSkirtMeters = k0; dc.rimTuckMeters = t0; if (push != null) push.Invoke(dc, null); }
            var summ = new StringBuilder();
            for (int c = 0; c < NC; c++) summ.Append(" | " + cfgN[c] + ": full " + sum[c, 0] + " px (" + posesHit[c, 0] + " poses, worst " + worst[c, 0] + " " + worstN[c, 0] + ") ground " + sum[c, 1] + " px (" + posesHit[c, 1] + " poses, worst " + worst[c, 1] + " " + worstN[c, 1] + ")");
            R("rimdiag " + tag + " magenta pixels over " + poses.Count + " eye-level poses (in = r 7 h 1.7 -> r 14, low = r 10 h 0.5 -> r 15, graze = r 11 h 0.3 -> r 17, out = r 22 h 1.7 -> r 13)" + summ);
            R("rimdiag " + tag + " per pose (A_C61 O_preC61 B_nodither Z_nobackstop): " + perPose);
            if (worstPng != null) { var wf = Path.Combine(PffArgs.Get("out", Application.persistentDataPath), "pff_shot_" + PffArgs.Get("run", "x") + "_" + tag + "_rimworst_preC61_" + worstPngN + ".png"); File.WriteAllBytes(wf, worstPng); R("screenshot worst pre-C61 pose: " + wf); }
            for (int i = 0; i < rsV.Length; i++) if (rsV[i] != null && rsV[i].gameObject != sheet) rsV[i].gameObject.layer = oldL[i];
            Destroy(sheet); Destroy(smat); Destroy(bm);
        }

        IEnumerator Snap(PffSiteManager.Site S, string name, float cx, float cz, float h, float tx, float tz, bool down, int mask, Vector3 hc)
        {
            var cam = Camera.main; int old = cam != null ? cam.cullingMask : -1; if (cam != null) cam.cullingMask = mask;
            double sc = PffNav.Scale; var d = S.Vox.DirAtPatch(cx, cz); var pos = d * (PffNav.SurfaceR(d) + h / sc);
            PffNav.Place(pos);
            if (down) PffNav.Look(-S.Def.Dir, PffNav.Tangent(S.Def.Dir, new double3(0, 1, 0)));
            else { var dt = S.Vox.DirAtPatch(tx, tz); var tp = dt * PffNav.SurfaceR(dt); PffNav.Look(math.normalize(tp - pos), S.Def.Dir); }
            yield return new WaitForSecondsRealtime(2f); yield return new WaitForEndOfFrame();
            var file = Path.Combine(PffArgs.Get("out", Application.persistentDataPath), "pff_shot_" + PffArgs.Get("run", "x") + "_" + name + ".png");
            ScreenCapture.CaptureScreenshot(file); yield return null; yield return null;
            string map = "";
            if (cam != null && down) { var rt = S.Vox.Root; var s0 = cam.WorldToScreenPoint(rt.TransformPoint(new Vector3(hc.x, hc.y, hc.z))); var sx = cam.WorldToScreenPoint(rt.TransformPoint(new Vector3(hc.x + 10f, hc.y, hc.z))); var sz = cam.WorldToScreenPoint(rt.TransformPoint(new Vector3(hc.x, hc.y, hc.z + 10f))); map = " | screen (px, y up) centre " + s0.ToString("F0") + " +10 m x " + sx.ToString("F0") + " +10 m z " + sz.ToString("F0") + " size " + Screen.width + "x" + Screen.height; }
            if (cam != null) cam.cullingMask = old;
            R("screenshot " + name + ": " + file + map);
        }

        IEnumerator Finish(string kind)
        {
            R("== manager events ==\n" + PffSiteManager.EventLog);
            string dir = PffArgs.Get("out", @"A:\Xenoarch\_AgentBackups\zeno3_pf_phase3_20261215\runs"); Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "pff_" + kind + "_" + PffArgs.Get("run", "manual") + "_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss", Ci) + ".txt"), _r.ToString());
            yield return new WaitForSecondsRealtime(1f); PffNav.Driving = false;
            if (PffArgs.Has("quit")) PffPerf.FinishAndQuit();
        }
    }
}

























