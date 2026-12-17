// PFFoundation hole lab (Phase 2 limited experiment; run with -pff-holelab -pff-quit on the Alythar copy).
// Native SgtLandscapeCave holes registered from planet-relative directions, an external 64-entrance cap, ring probes that
// check collision OUTSIDE each footprint every frame (gap frames are logged), LOD cycles, floating-origin snaps, removal,
// MarkForRebuild, slot recycling, and a small timing prototype of localized collision replacement for dig-anywhere.
// Not production code. CW untouched.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using CW.SimpleOriginSystem;
using SpaceGraphicsToolkit.Landscape;
using Unity.Mathematics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PffHoleLab : MonoBehaviour
    {
        public const int Cap = 64;
        public float holeRadius = 12f, holeHalfDepth = 8f;
        readonly List<SgtLandscapeCave> _caves = new List<SgtLandscapeCave>();
        readonly Dictionary<float, SgtLandscapeCaveData> _templates = new Dictionary<float, SgtLandscapeCaveData>();
        SgtSphereLandscape L; double R, sc, Rm; Transform _colRoot;
        StringBuilder _log = new StringBuilder(), _sum = new StringBuilder();
        string _file; double _t0; int _snaps; string _test = "setup";
        // probe state
        double3 _probeDir; bool _probing; float _probeR;
        int _pFrames, _pGapFrames, _pInsidePF, _pInsideOther, _pInsideMiss, _pNoCollider;
        float _frameMaxAfterOp; int _framesAfterOp = -1;

        void Start() { if (PffArgs.Has("holelab")) StartCoroutine(Lab()); }

        void Log(string ev, string val)
        {
            string line = (Time.unscaledTimeAsDouble - _t0).ToString("0.000", CultureInfo.InvariantCulture) + "," + _test + "," + ev + "," + val.Replace(',', ';') + "," + (Time.unscaledDeltaTime * 1000f).ToString("0.00", CultureInfo.InvariantCulture) + "," + (L != null && L.visuals != null ? L.visuals.Count : -1) + "," + (_colRoot != null ? _colRoot.childCount : -1) + "," + _snaps;
            _log.AppendLine(line); Debug.Log("[PFF-HOLE] " + line);
        }
        void Res(string s) { _sum.AppendLine("[" + _test + "] " + s); Log("RESULT", s); }

        // ---------- external slot manager ----------
        int ActiveEntrances() { int n = 0; foreach (var c in _caves) if (c != null && c.isActiveAndEnabled && c.Prefab != null) n += c.Prefab.Entrances.Count; return n; }
        SgtLandscapeCaveData Template(float r, float halfDepth)
        {
            SgtLandscapeCaveData t; if (_templates.TryGetValue(r, out t)) return t;
            var go = new GameObject("PFF hole template r" + r); go.SetActive(false); go.transform.SetParent(transform, false);
            t = go.AddComponent<SgtLandscapeCaveData>();
            t.Entrances.Add(new SgtLandscapeCaveData.Entrance { Shape = SgtLandscapeCaveData.ShapeType.Circle, Radius = r, Size = new Vector3(1f, halfDepth / r, 1f) });
            _templates[r] = t; return t;
        }
        /// <summary>Registers a hole at a planet-relative direction. Refuses (returns null) instead of ever exceeding 64 entrances.</summary>
        public SgtLandscapeCave Register(double3 dir, float r, string name)
        {
            var tpl = Template(r, holeHalfDepth);
            if (ActiveEntrances() + tpl.Entrances.Count > Cap) { Log("cap_refused", name + " active=" + ActiveEntrances()); return null; }
            var sw = Stopwatch.StartNew();
            var go = new GameObject("PFF hole " + name); go.SetActive(false); go.transform.SetParent(L.transform, false);
            go.transform.localPosition = (float3)(math.normalize(dir) * R);
            var cave = go.AddComponent<SgtLandscapeCave>(); cave.Prefab = tpl; go.SetActive(true);
            var inst = cave.SpawnedInstance; // forces GenerateNow: entrance matrix is set now
            sw.Stop(); _caves.Add(cave);
            Log("register", name + " ms=" + sw.Elapsed.TotalMilliseconds.ToString("0.000") + " active=" + ActiveEntrances() + " instance=" + (inst != null));
            ArmFrameWatch(); return cave;
        }
        public void Unregister(SgtLandscapeCave c, string name)
        {
            if (c == null) return; var sw = Stopwatch.StartNew();
            _caves.Remove(c); Destroy(c.gameObject); // OnDisable unregisters + cleans the spawned instance
            sw.Stop(); Log("unregister", name + " ms=" + sw.Elapsed.TotalMilliseconds.ToString("0.000") + " active(after destroy)=" + ActiveEntrances()); ArmFrameWatch();
        }
        void ArmFrameWatch() { _framesAfterOp = 0; _frameMaxAfterOp = 0; }

        // ---------- probes ----------
        void ProbeStart(double3 dir, float r) { _probeDir = math.normalize(dir); _probeR = r; _pFrames = _pGapFrames = _pInsidePF = _pInsideOther = _pInsideMiss = _pNoCollider = 0; _probing = true; }
        string ProbeStop() { _probing = false; return "frames=" + _pFrames + " outside_gap_frames=" + _pGapFrames + " no_collider_frames=" + _pNoCollider + " inside: pf_hit=" + _pInsidePF + " other_hit=" + _pInsideOther + " miss=" + _pInsideMiss; }
        bool IsPF(Collider c) => c != null && _colRoot != null && c.transform.parent == _colRoot;

        void LateUpdate()
        {
            if (_framesAfterOp >= 0)
            {
                float ms = Time.unscaledDeltaTime * 1000f; if (ms > _frameMaxAfterOp) _frameMaxAfterOp = ms;
                if (++_framesAfterOp >= 10) { Log("op_next10_max_frame_ms", _frameMaxAfterOp.ToString("0.00")); _framesAfterOp = -1; }
            }
            if (!_probing || L == null) return;
            if (_colRoot == null) { var c = L.GetComponentInChildren<SgtLandscapeCollider>(); if (c != null) _colRoot = c.transform.Find("Colliders"); }
            double3 cam = PffNav.ReadCamLocal();
            double distM = math.length(cam - _probeDir * R) * sc;
            if (distM > 1500) return; // colliders only exist near the observer
            _pFrames++;
            double surf = PffNav.SurfaceR(_probeDir);
            var t = PffNav.Tangent(_probeDir, new double3(0, 1, 0)); var b = math.cross(_probeDir, t);
            var up = L.transform.TransformDirection((float3)_probeDir);
            bool gap = false; int anyPF = 0, anyOther = 0, deep = 0, miss = 0;
            for (int i = 0; i < 16; i++)
            {
                double a = i * Math.PI / 8; double off = _probeR * 1.4 / Rm;
                double3 d = math.normalize(_probeDir + (t * math.cos(a) + b * math.sin(a)) * off);
                Vector3 p = L.transform.TransformPoint((float3)(d * (PffNav.SurfaceR(d) + 30 / sc)));
                RaycastHit h; bool hit = Physics.Raycast(p, -up, out h, 70f, ~0, QueryTriggerInteraction.Ignore); bool ok = hit && h.distance * sc < 32.0; if (ok && IsPF(h.collider)) anyPF++; else if (ok) anyOther++; else { gap = true; if (hit) deep++; else miss++; }
            }
            if (anyPF + anyOther == 0) { _pNoCollider++; if (_pNoCollider <= 10) Log("NO_COLLIDER_outside", "all 16 ring rays unsupported (miss=" + miss + " deep=" + deep + ")"); return; }
            if (gap) { _pGapFrames++; if (_pGapFrames <= 20) Log("GAP_outside", "pf=" + anyPF + " other=" + anyOther + " deep=" + deep + " miss=" + miss + " of 16"); }
            for (int i = 0; i < 5; i++)
            {
                double a = i * Math.PI * 0.4; double off = i == 0 ? 0 : _probeR * 0.5 / Rm;
                double3 d = math.normalize(_probeDir + (t * math.cos(a) + b * math.sin(a)) * off);
                Vector3 p = L.transform.TransformPoint((float3)(d * (surf + 30 / sc)));
                RaycastHit h;
                if (Physics.Raycast(p, -up, out h, 70f, ~0, QueryTriggerInteraction.Ignore)) { if (IsPF(h.collider)) _pInsidePF++; else _pInsideOther++; } else _pInsideMiss++;
            }
        }

        // ---------- motion ----------
        IEnumerator Fly(double3 d0, double3 d1, double a0, double a1, float T, string phase)
        {
            PffNav.Phase = phase; float t = 0; d0 = math.normalize(d0); d1 = math.normalize(d1);
            double ang = Math.Acos(Math.Max(-1, Math.Min(1, math.dot(d0, d1)))); double3 tan = ang > 1e-9 ? PffNav.Tangent(d0, d1) : PffNav.Tangent(d0, new double3(0, 1, 0));
            while (t < T)
            {
                t += Mathf.Min(Time.unscaledDeltaTime, 0.1f); float u = Mathf.Clamp01(t / T);
                double3 d = ang > 1e-9 ? PffNav.Rotate(d0, tan, ang * u) : d0;
                double a = a0 * Math.Pow(a1 / a0, u);
                double s = a < 50000 ? PffNav.SurfaceR(d) : R;
                PffNav.MoveTo(d * (s + a / sc));
                PffNav.Look(PffNav.Tangent(d, tan) * 0.9 - d * 0.45, d);
                yield return null;
            }
        }
        IEnumerator Hover(float T) { float t = 0; while (t < T) { t += Time.unscaledDeltaTime; yield return null; } }
        IEnumerator LodCycle(double3 site, double low, string label)
        {
            var sw = Stopwatch.StartNew(); int f0 = Time.frameCount;
            yield return Fly(site, site, low, 30000, 12f, label + "_up"); yield return Hover(3f);
            yield return Fly(site, site, 30000, low, 15f, label + "_down");
            int p0 = L.visuals.Count; float settle = 0; int stable = 0;
            while (settle < 20f && stable < 30) { int p = L.visuals.Count; stable = p == p0 ? stable + 1 : 0; p0 = p; settle += Time.unscaledDeltaTime; yield return null; }
            Log("lod_cycle", label + " seconds=" + sw.Elapsed.TotalSeconds.ToString("0.0") + " frames=" + (Time.frameCount - f0) + " settle_s=" + settle.ToString("0.00") + " pieces=" + L.visuals.Count);
        }
        double3 Offset(double3 dir, double meters, double angle)
        {
            var t = PffNav.Tangent(dir, new double3(0, 1, 0)); var b = math.cross(dir, t);
            return math.normalize(dir + (t * Math.Cos(angle) + b * Math.Sin(angle)) * (meters / Rm));
        }

        // ---------- the lab ----------
        IEnumerator Lab()
        {
            _t0 = Time.unscaledTimeAsDouble;
            string dir = PffArgs.Get("out", @"A:\Xenoarch\_AgentBackups\zeno3_pf_phase2_20261214\runs"); Directory.CreateDirectory(dir);
            _file = Path.Combine(dir, "pff_holelab_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv");
            _log.AppendLine("t_s,test,event,value,frame_ms,pieces,colliders,snaps");
            var se = gameObject.AddComponent<SnappingEvent>(); se.OnSnap.AddListener(d => { _snaps++; Log("origin_snap", d.ToString()); });
            float w = 0; while (!PffNav.Ready() && w < 90) { w += Time.unscaledDeltaTime; yield return null; }
            L = PffNav.Land; R = L.Radius; sc = PffNav.Scale; Rm = R * sc; PffNav.Driving = true;
            var colComp = L.GetComponentInChildren<SgtLandscapeCollider>(); _colRoot = colComp != null ? colComp.transform.Find("Colliders") : null;
            Res("landscape R_m=" + Rm.ToString("0") + " collider=" + (colComp != null) + " collider_minTri=" + (colComp != null ? colComp.MinimumTriangleSize : 0) + " existing_caves=" + FindObjectsByType<SgtLandscapeCave>(FindObjectsSortMode.None).Length + " hole_r=" + holeRadius + " half_depth=" + holeHalfDepth);
            foreach (var c in FindObjectsByType<SgtLandscapeCave>(FindObjectsSortMode.None)) if (!c.name.StartsWith("PFF")) { c.gameObject.SetActive(false); Res("disabled scene cave " + c.name + " (so our cap count is exact)"); }

            double3 A = PffNav.PickSite(0.75f, 3), B = PffNav.PickSite(0.70f, 5), E = PffNav.PickSite(0.66f, 7), Dd = PffNav.PickSite(0.62f, 9);
            double3 N = Offset(A, holeRadius * 3.2, 0.3);
            const double low = 60;

            // T1: pre-registration from 300 km, before the site's fine chunks exist
            _test = "T1_prereg"; PffNav.Place(A * (R + 300000 / sc)); yield return Hover(4f);
            var cA = Register(A, holeRadius, "A"); var cN = Register(N, holeRadius, "N_neighbour");
            yield return Fly(A, A, 300000, low, 40f, "T1_descent");
            yield return Hover(3f);
            ProbeStart(A, holeRadius); yield return Hover(5f); Res("site A " + ProbeStop());
            ProbeStart(N, holeRadius); yield return Hover(3f); Res("neighbour N (" + (holeRadius * 3.2f) + " m from A) " + ProbeStop());

            // T2: runtime add on already generated terrain
            _test = "T2_runtime_add"; yield return Fly(A, B, low, 50000, 15f, "T2_transfer"); yield return Fly(B, B, 50000, low, 20f, "T2_descent"); yield return Hover(6f);
            ProbeStart(B, holeRadius); yield return Hover(2f); Res("B before register " + ProbeStop());
            var cB = Register(B, holeRadius, "B");
            ProbeStart(B, holeRadius); yield return Hover(5f); Res("B after register, no regeneration " + ProbeStop());

            // T3: LOD merge/split cycle regenerates chunks
            _test = "T3_lod_cycle"; ProbeStart(B, holeRadius); yield return LodCycle(B, low, "B_with_hole"); Res("probes during cycle " + ProbeStop());
            ProbeStart(B, holeRadius); yield return Hover(4f); Res("B after LOD cycle " + ProbeStop());

            // T4: floating-origin snaps with the hole active (SnappingCamera max distance in the scene)
            _test = "T4_origin"; int s0 = _snaps; ProbeStart(B, holeRadius);
            var B3 = Offset(B, 3000, 0); yield return Fly(B, B3, low, low, 8f, "T4_out"); yield return Fly(B3, B, low, low, 8f, "T4_back"); yield return Hover(3f);
            Res("snaps=" + (_snaps - s0) + " " + ProbeStop());
            ProbeStart(B, holeRadius); yield return Hover(3f); Res("B after snaps " + ProbeStop());

            // T5: removal and restoration
            _test = "T5_remove"; Unregister(cB, "B");
            ProbeStart(B, holeRadius); yield return Hover(5f); Res("B right after unregister (no regeneration) " + ProbeStop());
            ProbeStart(B, holeRadius); yield return LodCycle(B, low, "B_removed"); Res("probes during cycle " + ProbeStop());
            ProbeStart(B, holeRadius); yield return Hover(4f); Res("B after LOD cycle " + ProbeStop());

            // T6: MarkForRebuild cost (whole planet)
            _test = "T6_markforrebuild"; yield return Fly(B, A, low, 50000, 12f, "T6_transfer"); yield return Fly(A, A, 50000, low, 18f, "T6_descent"); yield return Hover(6f);
            int before = L.visuals.Count; int cBefore = _colRoot != null ? _colRoot.childCount : -1;
            ProbeStart(A, holeRadius);
            var sw = Stopwatch.StartNew(); L.MarkForRebuild(); float worst = 0; int fr = 0; float tBack = -1, tCol = -1; int minPieces = int.MaxValue, minCol = int.MaxValue;
            while (sw.Elapsed.TotalSeconds < 20)
            {
                yield return null; fr++; float ms = Time.unscaledDeltaTime * 1000f; if (ms > worst) worst = ms;
                int p = L.visuals.Count; if (p < minPieces) minPieces = p; int cc = _colRoot != null ? _colRoot.childCount : -1; if (cc < minCol) minCol = cc;
                if (tBack < 0 && p >= before * 0.9) tBack = (float)sw.Elapsed.TotalSeconds; if (tCol < 0 && cc >= cBefore * 0.9) tCol = (float)sw.Elapsed.TotalSeconds;
                if (tBack >= 0 && tCol >= 0 && sw.Elapsed.TotalSeconds > tBack + 2) break;
            }
            Res("pieces_before=" + before + " min_after=" + minPieces + " back_to_90pct_s=" + tBack.ToString("0.00") + " colliders_before=" + cBefore + " min=" + minCol + " back_s=" + tCol.ToString("0.00") + " worst_frame_ms=" + worst.ToString("0.0") + " frames=" + fr + " | " + ProbeStop());
            ProbeStart(A, holeRadius); yield return Hover(3f); Res("A after rebuild " + ProbeStop());

            // T7: external 64-entrance cap
            _test = "T7_cap"; var extra = new List<SgtLandscapeCave>(); var swc = Stopwatch.StartNew(); int i = 0;
            while (ActiveEntrances() < Cap && i < 200) { double y = 1 - (i + 0.5) / 80.0 * 2, rr = Math.Sqrt(Math.Max(0, 1 - y * y)), th = i * 2.399963; var c = Register(new double3(Math.Cos(th) * rr, y, Math.Sin(th) * rr), holeRadius, "cap" + i); if (c != null) extra.Add(c); i++; }
            Res("filled to " + ActiveEntrances() + " entrances, " + extra.Count + " registrations, total ms=" + swc.Elapsed.TotalMilliseconds.ToString("0.0"));
            var c65 = Register(Offset(A, 500, 1), holeRadius, "the_65th"); Res("65th registration " + (c65 == null ? "REFUSED by our cap (no exception)" : "ACCEPTED (bug)"));
            ProbeStart(A, holeRadius); yield return LodCycle(A, low, "A_with_64_active"); Res("probes during 64-active cycle " + ProbeStop());

            // T8: recycle 60 slots, register a far site, approach, verify
            _test = "T8_recycle"; foreach (var c in extra) Unregister(c, c.name); extra.Clear();
            var cD = Register(Dd, holeRadius, "D_recycled");
            yield return Fly(A, A, low, 300000, 15f, "T8_up"); yield return Fly(A, Dd, 300000, 300000, 10f, "T8_transfer"); yield return Fly(Dd, Dd, 300000, low, 35f, "T8_descent"); yield return Hover(3f);
            ProbeStart(Dd, holeRadius); yield return Hover(4f); Res("D (recycled slot, planet-relative reconstruction) " + ProbeStop());

            // T9: dig-anywhere localized collision replacement prototype (timing only)
            yield return DigAnywhere(E, low);

            _test = "done"; Res("lab finished");
            Flush(); PffNav.Driving = false;
            if (PffArgs.Has("quit")) PffPerf.FinishAndQuit();
        }

        void Flush() { try { File.WriteAllText(_file, _log.ToString()); File.WriteAllText(_file.Replace(".csv", "_summary.txt"), _sum.ToString()); } catch (Exception e) { Debug.LogError(e); } }
        void OnApplicationQuit() { if (_file != null) Flush(); }

        // ---------- dig-anywhere prototype ----------
        sealed class Swap { public MeshCollider Mc; public Mesh Original, Cut; }
        IEnumerator DigAnywhere(double3 E, double low)
        {
            _test = "T9_dig_anywhere"; yield return Fly(PffNav.CamLocal, E, low, 50000, 15f, "T9_transfer"); yield return Fly(E, E, 50000, 25, 22f, "T9_descent"); yield return Hover(6f);
            float r = holeRadius; var upW = L.transform.TransformDirection((float3)E);
            double surf = PffNav.SurfaceR(E); Vector3 centerW = L.transform.TransformPoint((float3)(E * surf));
            // a) which native chunk colliders overlap the footprint, and how big are they?
            var hits = new List<MeshCollider>(); var sb = new StringBuilder();
            if (_colRoot != null) foreach (Transform tch in _colRoot) { var mc = tch.GetComponent<MeshCollider>(); if (mc == null || !mc.enabled) continue; var bb = mc.bounds; if (bb.SqrDistance(centerW) <= r * r) { hits.Add(mc); sb.Append(bb.size.magnitude.ToString("0")).Append("m "); } }
            Res("enabled chunk colliders overlapping the " + (2 * r) + " m footprint: " + hits.Count + " (bounds diagonals: " + sb + ") => ignoring a whole chunk would remove collision far outside the footprint");
            ProbeStart(E, r); yield return Hover(2f); Res("E before activation " + ProbeStop());
            // b) activation: stand-in for the voxel patch collider first, then native hole (future chunks) + cut existing chunk meshes
            var sw = Stopwatch.StartNew();
            var stand = new GameObject("PFF voxel stand-in collider"); stand.transform.SetParent(L.transform, true);
            stand.transform.position = centerW - upW * 4f; stand.transform.rotation = Quaternion.FromToRotation(Vector3.up, upW);
            var box = stand.AddComponent<BoxCollider>(); box.size = new Vector3(2 * r + 6, 1f, 2 * r + 6);
            double tStand = sw.Elapsed.TotalMilliseconds;
            var cE = Register(E, r, "E_dig"); double tHole = sw.Elapsed.TotalMilliseconds - tStand;
            var swaps = new List<Swap>(); var cutSw = Stopwatch.StartNew(); int trisIn = 0, trisOut = 0;
            foreach (var mc in hits)
            {
                var m = mc.sharedMesh; if (m == null) continue;
                var v = m.vertices; var idx = m.triangles; var ct = mc.transform;
                Vector3 c = ct.InverseTransformPoint(centerW), u = ct.InverseTransformDirection(upW).normalized;
                var keep = new List<int>(idx.Length);
                for (int k = 0; k < idx.Length; k += 3)
                {
                    var g = (v[idx[k]] + v[idx[k + 1]] + v[idx[k + 2]]) / 3f - c; var hz = g - u * Vector3.Dot(g, u);
                    if (hz.sqrMagnitude < r * r) { trisIn++; continue; }
                    keep.Add(idx[k]); keep.Add(idx[k + 1]); keep.Add(idx[k + 2]); trisOut++;
                }
                var cut = new Mesh { name = m.name + " (PFF cut)" }; cut.SetVertices(v); cut.SetTriangles(keep, 0);
                swaps.Add(new Swap { Mc = mc, Original = m, Cut = cut }); mc.sharedMesh = cut; // cooks on the main thread
            }
            cutSw.Stop(); ArmFrameWatch();
            Res("activation ms: stand-in=" + tStand.ToString("0.000") + " native_hole=" + tHole.ToString("0.000") + " cut+cook=" + cutSw.Elapsed.TotalMilliseconds.ToString("0.000") + " for " + swaps.Count + " chunk colliders (tris removed " + trisIn + ", kept " + trisOut + ")");
            ProbeStart(E, r); yield return Hover(3f); Res("E active " + ProbeStop());
            // physics objects: inside should land on the stand-in (~-4 m), outside on native terrain (~0 m)
            var bodies = new List<Rigidbody>();
            for (int k = 0; k < 6; k++)
            {
                bool inside = k < 3; double3 d = inside ? Offset(E, r * 0.4 * k, k) : Offset(E, r * 1.8, k);
                var s = GameObject.CreatePrimitive(PrimitiveType.Sphere); s.transform.localScale = Vector3.one * 0.6f; s.transform.SetParent(L.transform, true);
                s.transform.position = L.transform.TransformPoint((float3)(d * (PffNav.SurfaceR(d) + 3 / sc))); s.name = inside ? "in" : "out";
                var rb = s.AddComponent<Rigidbody>(); rb.useGravity = false; bodies.Add(rb);
            }
            var cc = new GameObject("PFF CharacterController probe"); cc.transform.SetParent(L.transform, true); cc.transform.position = centerW + upW * 3f; cc.transform.rotation = Quaternion.FromToRotation(Vector3.up, upW);
            var ch = cc.AddComponent<CharacterController>(); ch.height = 1.8f; ch.radius = 0.35f;
            float tt = 0; while (tt < 3f) { tt += Time.deltaTime; foreach (var rb in bodies) rb.AddForce(-upW * 9.81f, ForceMode.Acceleration); ch.Move(-upW * 6f * Time.deltaTime); yield return null; }
            var rs = new StringBuilder();
            foreach (var rb in bodies) { double3 lp = PffNav.ReadLocal(L, rb.position); rs.Append(rb.name).Append('=').Append(((math.length(lp) - PffNav.SurfaceR(lp)) * sc).ToString("0.0")).Append("m "); }
            double3 cl = PffNav.ReadLocal(L, cc.transform.position); rs.Append("CC_center=").Append(((math.length(cl) - PffNav.SurfaceR(cl)) * sc).ToString("0.0")).Append("m");
            Res("bodies above native surface after 3 s (inside expect ~-3.4, outside ~+0.3; CC centre inside expect ~-2.6): " + rs);
            // LOD cycle and origin snaps while active
            ProbeStart(E, r); yield return LodCycle(E, 25, "E_active"); Res("probes during cycle " + ProbeStop());
            int alive = 0; foreach (var s in swaps) if (s.Mc != null) alive++;
            ProbeStart(E, r); yield return Hover(3f); Res("E after LOD cycle (swapped colliders still alive " + alive + "/" + swaps.Count + ", new chunks get the native hole) " + ProbeStop());
            int s0 = _snaps; ProbeStart(E, r); var E3 = Offset(E, 3000, 0.5); yield return Fly(E, E3, 25, 25, 8f, "T9_out"); yield return Fly(E3, E, 25, 25, 8f, "T9_back"); yield return Hover(3f); Res("snaps=" + (_snaps - s0) + " " + ProbeStop());
            // deactivation: restore originals still alive, unregister native hole, then remove stand-in
            var dsw = Stopwatch.StartNew(); int restored = 0;
            foreach (var s in swaps) { if (s.Mc != null) { s.Mc.sharedMesh = s.Original; restored++; } Destroy(s.Cut); }
            double tRestore = dsw.Elapsed.TotalMilliseconds; Unregister(cE, "E_dig");
            ProbeStart(E, r); yield return Hover(2f); string mid = ProbeStop();
            Destroy(stand); foreach (var rb in bodies) Destroy(rb.gameObject); Destroy(cc);
            Res("deactivation restore_ms=" + tRestore.ToString("0.000") + " restored=" + restored + " | stand-in still present: " + mid);
            ProbeStart(E, r); yield return Hover(3f); Res("E after stand-in removed (chunks regenerated while the hole was registered keep it until regenerated again) " + ProbeStop());
            ProbeStart(E, r); yield return LodCycle(E, 25, "E_after"); Res("cycle " + ProbeStop());
            ProbeStart(E, r); yield return Hover(3f); Res("E after final LOD cycle " + ProbeStop());
        }
    }
}
