// P4A-03 (Phase 4 Milestone 4A, 2026-12-16, A:\Xenoarch_PF only): short numeric check of the universe adapter. Runs only with -pff-p4a
// (editor Play via Temp/pff3_play.trigger, always with -pff-quit, -pff-sites and an isolated -pff-cache). It resolves every body of the
// existing universe twice, checks ids/seeds/orbits are copied unchanged, then visits -pff-p4a-bodies through PfUniverseAdapter.BeginVisit
// and checks preset scene, PF landscape, ocean, per-body site registry and revisit stability. Writes p4a_<run>_<stamp>.txt and
// p4a_bodies_<run>.csv to -pff-out. Changes no scene, registry or cache outside -pff-cache.
// P4A-07 (planetary scale): per visit also checks the applied dimensions (radius vs PfBodyScaleTable), macro-layer wavelength vs
// circumference, sampled relief, regional site distribution, gravity hook defaults, and a short camera sweep for frame time,
// memory and floating-origin error; the control checks the direct-open start scene keeps 5,000 km R. -pff-p4a-nosweep skips it.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SpaceGraphicsToolkit.Landscape;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PfUniverseTest : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (!PffArgs.Has("p4a")) return;
            var go = new GameObject("P4A universe test");
            DontDestroyOnLoad(go);
            go.AddComponent<PfUniverseTest>();
        }

        readonly StringBuilder _r = new StringBuilder();
        readonly List<string> _errs = new List<string>();
        readonly Dictionary<string, string> _siteHash = new Dictionary<string, string>();
        readonly Dictionary<string, List<PffSiteDef>> _siteDefs = new Dictionary<string, List<PffSiteDef>>();
        int _errors, _fails;

        void OnEnable() => Application.logMessageReceived += OnLog;
        void OnDisable() => Application.logMessageReceived -= OnLog;

        void OnLog(string m, string st, LogType t)
        {
            if (t != LogType.Error && t != LogType.Exception && t != LogType.Assert) return;
            _errors++;
            if (_errs.Count < 30) _errs.Add(t + ": " + (m.Length > 300 ? m.Substring(0, 300) : m));
        }

        void W(string s) { _r.AppendLine(s); Debug.Log("[P4A] " + s); }
        void Check(bool ok, string what) { if (!ok) _fails++; W((ok ? "PASS " : "FAIL ") + what); }
        static string Dir => PffArgs.Get("out", Application.persistentDataPath);
        static string Run => PffArgs.Get("run", "p4a");

        IEnumerator Start()
        {
            W("P4A universe adapter check | start scene " + SceneManager.GetActiveScene().name + " | args " + PffArgs.All());

            // Control: a PF scene opened directly (no adapter visit) keeps its Phase 3 site key, so existing registries/saves are untouched.
            yield return WaitManager(60f);
            var m0 = PffSiteManager.I;
            if (m0 != null && m0.Ready) Check(m0.Body.StartsWith("PF:") && !m0.Body.StartsWith("PF:body."), "control: direct-open scene keeps its Phase 3 site body " + m0.Body);
            else W("control: no site manager in the start scene");
            var land0 = FindAnyObjectByType<SgtSphereLandscape>(); // P4A-07
            W(string.Format(CultureInfo.InvariantCulture, "control: start scene {0} radius {1:0} m | scale runtime {2} | sites {3} hash {4} | registry {5}", SceneManager.GetActiveScene().name,
                land0 != null ? land0.Radius : 0.0, PfBodyScaleRuntime.Current != null ? "PRESENT" : "none", m0 != null && m0.Ready ? m0.Sites.Count : 0,
                m0 != null && m0.Ready ? SiteHash(m0) : "-", m0 != null && m0.Ready ? (m0.RegistryCreated ? "created" : "loaded") + " key " + m0.TerrainKey : "-"));
            Check(land0 != null && Math.Abs(land0.Radius - 5000000.0) < 1.0 && PfBodyScaleRuntime.Current == null, "control: direct-open scene keeps its authored 5,000,000 m radius (not scaled)");
            W("scale table: " + PfBodyScales.Table.bodies.Count + " entries | " + PfBodyScales.LoadNote);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var g = PfUniverseAdapter.LoadGalaxy();
            W("galaxy " + (g != null ? g.Id + " seed " + g.seed : "null: " + PfUniverseAdapter.LastError) + " | load + ProceduralGalaxy.Ensure " + sw.ElapsedMilliseconds + " ms");
            if (g == null) { _fails++; Finish(); yield break; }

            var a = PfUniverseAdapter.All();
            var b = PfUniverseAdapter.All();
            var sa = new StringBuilder(); foreach (var d in a) sa.AppendLine(d.Csv());
            var sb = new StringBuilder(); foreach (var d in b) sb.AppendLine(d.Csv());
            Check(sa.ToString() == sb.ToString(), "determinism: two resolves of " + a.Count + " bodies are identical");

            int systems = 0; foreach (var s in g.AllSystems) systems++;
            int idBad = 0, orbitBad = 0, children = 0;
            var counts = new SortedDictionary<string, int>();
            foreach (var d in a)
            {
                var def = g.FindBody(d.BodyId);
                if (def == null || def.Id != d.BodyId || def.seed != d.Seed || def.parentId != d.ParentId || def.orbitAU != d.OrbitAU
                    || def.orbitPeriodDays != d.OrbitPeriodDays || def.radiusKm != d.RadiusKm || def.rotationPeriodHours != d.RotationHours) idBad++;
                if (!string.IsNullOrEmpty(d.ParentId))
                {
                    children++;
                    var ps = g.SystemOf(d.ParentId);
                    if (g.FindBody(d.ParentId) == null || ps == null || ps.Id != d.SystemId) orbitBad++;
                }
                string k = d.Kind + " / " + d.Status + " / " + (d.Preset != null ? d.Preset.Name : "-");
                counts.TryGetValue(k, out var n); counts[k] = n + 1;
            }
            W("universe: " + systems + " systems, " + a.Count + " bodies, " + children + " with a parent body");
            foreach (var kv in counts) W("  " + kv.Key + ": " + kv.Value);
            Check(idBad == 0, "identity: ids, seeds, radii, orbits and rotation copied unchanged (" + idBad + " mismatches)");
            Check(orbitBad == 0, "orbits: every parent body resolves in the same system (" + orbitBad + " broken)");
            try { Directory.CreateDirectory(Dir); File.WriteAllText(Path.Combine(Dir, "p4a_bodies_" + Run + ".csv"), PfBodyDescriptor.CsvHeader + "\n" + sa); }
            catch (System.Exception ex) { W("csv write failed: " + ex.Message); }

            string list = PffArgs.Get("p4a-bodies", "body.sol.moon,body.sol.mars,body.sol.earth,body.sol.mercury,body.sol.callisto,body.sol.moon");
            foreach (var raw in list.Split(','))
            {
                string id = raw.Trim();
                if (id.Length == 0) continue;
                int e0 = _errors;
                float t0 = Time.realtimeSinceStartup;
                var op = PfUniverseAdapter.BeginVisit(id, out var d, out var why);
                if (op == null) { W("SKIP " + id + ": " + why); continue; }
                while (!op.isDone) yield return null;
                float tLoad = Time.realtimeSinceStartup - t0;
                PffNav.Land = null; PffNav.Ready(); // test only: drop the previous scene's landscape reference before the new scene's manager samples heights
                yield return WaitManager(90f);
                float tReady = Time.realtimeSinceStartup - t0;

                var scene = SceneManager.GetActiveScene();
                var land = FindAnyObjectByType<SgtSphereLandscape>();
                bool ocean = FindAnyObjectByType<SpaceGraphicsToolkit.Ocean.SgtOcean>() != null;
                var m = PffSiteManager.I;
                bool ready = m != null && m.Ready && m.gameObject.scene == scene;
                string hash = ready ? SiteHash(m) : "-";
                W(string.Format(CultureInfo.InvariantCulture,
                    "visit {0} '{1}' kind={2} parent={3} seed={4} -> preset {5} ({6}) | scene {7} | R={8:0} m | ocean={9} | siteBody={10} | sites={11} {12} | hash {13} | first {14} | load {15:0.0} s, ready {16:0.0} s",
                    d.BodyId, d.DisplayName, d.Kind, string.IsNullOrEmpty(d.ParentId) ? "-" : d.ParentId, d.Seed, d.Preset.Name, d.Status, scene.name,
                    land != null ? land.Radius : 0.0, ocean, ready ? m.Body : "-", ready ? m.Sites.Count : 0, ready ? (m.RegistryCreated ? "created" : "loaded") : "",
                    hash, ready ? FirstId(m) : "-", tLoad, tReady));
                Check(scene.name == d.Preset.TestSceneName, d.BodyId + ": loaded preset scene " + d.Preset.TestSceneName);
                Check(land != null && land.IsActivated, d.BodyId + ": PF landscape activated");
                Check(ocean == d.Preset.Ocean, d.BodyId + ": ocean presence matches the preset (" + d.Preset.Ocean + ")");
                Check(ready && m.Body == d.SiteBodyKey, d.BodyId + ": site registry keyed by the body id (" + d.SiteBodyKey + ")");
                Check(ready && m.Sites.Count > 0, d.BodyId + ": designated sites available");
                if (ready)
                {
                    var now = Defs(m);
                    if (_siteDefs.TryGetValue(d.BodyId, out var was))
                    {
                        // ids and seeds must match exactly; directions may differ by the last bit after the JSON round trip (Phase 3
                        // PffSiteCache uses JsonUtility), so allow 1e-12 of a unit direction (5 micrometres at R = 5,000 km).
                        bool same = was.Count == now.Count; double maxD = 0;
                        for (int i = 0; same && i < now.Count; i++)
                        {
                            if (was[i].id != now[i].id || was[i].seed != now[i].seed) { same = false; break; }
                            maxD = System.Math.Max(maxD, System.Math.Max(System.Math.Abs(was[i].x - now[i].x), System.Math.Max(System.Math.Abs(was[i].y - now[i].y), System.Math.Abs(was[i].z - now[i].z))));
                        }
                        W(string.Format(CultureInfo.InvariantCulture, "  revisit: {0} sites, ids/seeds {1}, max direction delta {2:E2} ({3:E2} m at this radius), exact hash {4}",
                            now.Count, same ? "identical" : "DIFFERENT", maxD, maxD * (land != null ? land.Radius : 0.0), _siteHash[d.BodyId] == hash ? "equal" : "differs (last-bit JSON rounding)"));
                        Check(same && maxD <= 1e-12 && !m.RegistryCreated, d.BodyId + ": revisit gives the same site list from the cached registry");
                    }
                    else
                    {
                        foreach (var kv in _siteHash) if (kv.Value == hash) { _fails++; W("FAIL " + d.BodyId + " shares its site list with " + kv.Key); }
                        _siteHash[d.BodyId] = hash;
                        _siteDefs[d.BodyId] = now;
                    }
                }
                if (d.Scale != null) ScaleChecks(d, land, m, ready); // P4A-07
                if (!PffArgs.Has("p4a-nosweep")) yield return Sweep(d.BodyId, land, ready ? m : null);
                yield return new WaitForSecondsRealtime(PffArgs.F("p4a-dwell", 3f)); // -pff-p4a-dwell N: stay N s per body (Anthony's personal test)
                Check(_errors == e0, d.BodyId + ": no errors or exceptions during the visit (" + (_errors - e0) + ")");
            }
            PfUniverseAdapter.EndVisit();
            Finish();
        }

        // ---- P4A-07: planetary scale checks ----
        void ScaleChecks(PfBodyDescriptor d, SgtSphereLandscape land, PffSiteManager m, bool ready)
        {
            var c = CultureInfo.InvariantCulture; var s = d.Scale; var rt = PfBodyScaleRuntime.Current;
            bool rtOk = rt != null && land != null && rt.Land == land;
            double R = land != null ? land.Radius : 0.0, circ = 2.0 * Math.PI * R;
            Check(rtOk && Math.Abs(R - s.RadiusM) < 1.0, string.Format(c, "{0}: radius {1:0} m = target {2:0} m ({3:0.###} km DIAMETER; {4})", d.BodyId, R, s.RadiusM, s.DiameterKm, s.Source));
            if (rtOk) foreach (var line in rt.Lines) W("  " + line);
            if (land == null) return;
            int over = 0, layers = 0; double maxRatio = 0, sumH = 0;
            foreach (var b in land.GetComponentsInChildren<SgtLandscapeBiome>(true))
            {
                if (b.Space != SgtLandscapeBiome.SpaceType.Global) continue;
                foreach (var ly in b.Layers) { if (ly == null) continue; layers++; double r = ly.GlobalSize / circ; maxRatio = Math.Max(maxRatio, r); if (r > 1.0001) over++; sumH += ly.HeightRange; }
            }
            Check(layers > 0 && over == 0, string.Format(c, "{0}: {1} global terrain layers, none wider than the circumference {2:0} m (max wavelength/C {3:0.0000}; summed layer height ranges {4:0} m)", d.BodyId, layers, circ, maxRatio, sumH));
            // relief proxy: authoritative SGT height at 2,000 fixed directions
            var rnd = new Unity.Mathematics.Random(12345); double hmin = double.MaxValue, hmax = double.MinValue, hs = 0, hs2 = 0; int landN = 0, N = 2000;
            for (int i = 0; i < N; i++)
            {
                var dir = rnd.NextFloat3Direction(); double h = math.length(land.GetLocalPoint((double3)dir * land.Radius)) - land.Radius;
                hmin = Math.Min(hmin, h); hmax = Math.Max(hmax, h); hs += h; hs2 += h * h; if (h >= 0) landN++;
            }
            double mean = hs / N, sd = Math.Sqrt(Math.Max(0, hs2 / N - mean * mean));
            W(string.Format(c, "  relief at {0} directions: min {1:0} m, max {2:0} m, mean {3:0} m, sd {4:0} m, above sea level {5:0.0}% | relief/R {6:0.00000}", N, hmin, hmax, mean, sd, 100.0 * landN / N, (hmax - hmin) / R));
            if (ready)
            {
                int sea = 0, badId = 0;
                foreach (var st in m.Sites) { if (math.length(land.GetLocalPoint(st.Def.Dir * land.Radius)) < land.Radius) sea++; if (!st.Def.id.StartsWith(d.BodyId + "-S")) badId++; }
                var sizes = Clusters(m, R, PfSiteRegions.ClusterRadiusM(R) * 3.0);
                var t = PfBodyScales.Table; bool sizesOk = sizes.Count > 0; foreach (var n in sizes) if (n < t.minSitesPerRegion || n > t.maxSitesPerRegion) sizesOk = false;
                if (m.RegistryCreated && PfSiteRegions.LastSummary != null) W("  " + PfSiteRegions.LastSummary);
                Check(sea == 0 && badId == 0, string.Format(c, "{0}: {1} sites, all on land ({2} below sea level), ids '<bodyId>-Snnn' ({3} other)", d.BodyId, m.Sites.Count, sea, badId));
                Check(sizes.Count == s.Regions && sizesOk, string.Format(c, "{0}: regions expected {1}, found {2}, sites per region [{3}] (allowed {4}-{5})", d.BodyId, s.Regions, sizes.Count, string.Join(",", sizes), t.minSitesPerRegion, t.maxSitesPerRegion));
            }
            if (rtOk)
            {
                W(string.Format(c, "  gravity: data {0:0.###} g, gameplay applied {1}, spheres {2} (surface {3:0.###} g), walkers {4} (gravity {5:0.###} m/s2)", s.GravityG, s.ApplyGameplayGravity, rt.Spheres, rt.SurfaceG, rt.Walkers, rt.WalkerGravity));
                Check(s.ApplyGameplayGravity || rt.Walkers == 0 || Math.Abs(rt.WalkerGravity - 9.81f) < 1e-3f, d.BodyId + ": gravity hook default keeps the existing walker gravity (9.81 m/s2) until validated");
            }
        }

        static List<int> Clusters(PffSiteManager m, double R, double linkM)
        {
            int n = m.Sites.Count; var parent = new int[n]; for (int i = 0; i < n; i++) parent[i] = i;
            int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
            for (int i = 0; i < n; i++) for (int j = i + 1; j < n; j++)
            {
                double a = math.acos(math.clamp(math.dot(m.Sites[i].Def.Dir, m.Sites[j].Def.Dir), -1.0, 1.0)) * R;
                if (a <= linkM) parent[Find(i)] = Find(j);
            }
            var count = new Dictionary<int, int>(); for (int i = 0; i < n; i++) { int r = Find(i); count.TryGetValue(r, out var k); count[r] = k + 1; }
            var l = new List<int>(count.Values); l.Sort(); return l;
        }

        IEnumerator Sweep(string id, SgtSphereLandscape land, PffSiteManager m)
        {
            if (land == null || PffNav.Cam == null) { W("  sweep skipped (no landscape or camera)"); yield break; }
            var c = CultureInfo.InvariantCulture;
            PffNav.Land = land;
            double3 dir = m != null && m.Sites.Count > 0 ? m.Sites[0].Def.Dir : new double3(0, 1, 0);
            var tan = PffNav.Tangent(dir, new double3(0, 0, 1));
            double R = land.Radius, alt = PffArgs.F("p4a-sweep-alt", 2000f), speed = PffArgs.F("p4a-sweep-speed", 2000f);
            float secs = PffArgs.F("p4a-sweep-secs", 6f);
            PffNav.Driving = true;
            PffNav.Place(dir * (PffNav.SurfaceR(dir) + alt));
            yield return null;
            var lp = land.transform.position; int frames = 0, shifts = 0; float t = 0, worst = 0; double maxErr = 0, maxShift = 0;
            while (t < secs)
            {
                t += Time.unscaledDeltaTime;
                var d = PffNav.Rotate(dir, tan, speed * t / R);
                PffNav.MoveTo(d * (PffNav.SurfaceR(d) + alt)); PffNav.Look(-d, PffNav.Tangent(d, new double3(0, 1, 0)));
                yield return null;
                frames++; worst = Mathf.Max(worst, Time.unscaledDeltaTime * 1000f);
                var p = land.transform.position; double jump = (p - lp).magnitude; if (jump > 1.0) { shifts++; maxShift = Math.Max(maxShift, jump); } lp = p;
                maxErr = Math.Max(maxErr, math.length(PffNav.ReadCamLocal() - PffNav.CamLocal));
            }
            PffNav.Driving = false;
            W(string.Format(c, "  sweep {0}: {1:0.0} km at {2:0} m AGL, {3} frames in {4:0.00} s = {5:0.0} fps, worst frame {6:0.0} ms | origin shifts {7} (largest {8:0} m) | planet-local camera error max {9:0.000} m | memory allocated {10:0} MB, reserved {11:0} MB, managed {12:0} MB",
                id, speed * t / 1000.0, alt, frames, t, frames / Math.Max(1e-3, t), worst, shifts, maxShift, maxErr,
                Profiler.GetTotalAllocatedMemoryLong() / 1048576.0, Profiler.GetTotalReservedMemoryLong() / 1048576.0, GC.GetTotalMemory(false) / 1048576.0));
            Check(maxErr < 1.0, id + ": floating origin keeps the planet-local camera position within 1 m during the sweep");
        }

        IEnumerator WaitManager(float timeout)
        {
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < timeout)
            {
                var m = PffSiteManager.I;
                if (m != null && m.Ready && m.gameObject.scene == SceneManager.GetActiveScene()) yield break;
                yield return null;
            }
        }

        static string FirstId(PffSiteManager m) { string f = null; foreach (var s in m.Sites) if (f == null || string.CompareOrdinal(s.Def.id, f) < 0) f = s.Def.id; return f ?? "-"; }

        static List<string> SiteKeys(PffSiteManager m)
        {
            var c = CultureInfo.InvariantCulture;
            var keys = new List<string>(); // order-independent: PffSiteManager reorders Sites at runtime
            foreach (var s in m.Sites) keys.Add(s.Def.id + ":" + s.Def.x.ToString("R", c) + "," + s.Def.y.ToString("R", c) + "," + s.Def.z.ToString("R", c) + "," + s.Def.seed + ";");
            keys.Sort(System.StringComparer.Ordinal);
            return keys;
        }

        static List<PffSiteDef> Defs(PffSiteManager m)
        {
            var l = new List<PffSiteDef>();
            foreach (var s in m.Sites) l.Add(new PffSiteDef { id = s.Def.id, x = s.Def.x, y = s.Def.y, z = s.Def.z, seed = s.Def.seed, holeRadius = s.Def.holeRadius });
            l.Sort((p, q) => string.CompareOrdinal(p.id, q.id));
            return l;
        }

        static string SiteHash(PffSiteManager m)
        {
            uint h = 2166136261;
            foreach (var k in SiteKeys(m)) foreach (char ch in k) h = unchecked((h ^ ch) * 16777619);
            return h.ToString("x8");
        }

        void Finish()
        {
            W("errors/exceptions logged in total: " + _errors);
            foreach (var e in _errs) W("  " + e);
            W("RESULT " + (_fails == 0 ? "PASS" : "FAIL (" + _fails + ")"));
            try { Directory.CreateDirectory(Dir); File.WriteAllText(Path.Combine(Dir, "p4a_" + Run + "_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"), _r.ToString()); }
            catch (System.Exception ex) { Debug.Log("[P4A] report write failed: " + ex.Message); }
            if (PffArgs.Has("quit")) Invoke(nameof(Quit), 1f);
        }

#if UNITY_EDITOR
        void Quit() => UnityEditor.EditorApplication.isPlaying = false;
#else
        void Quit() => Application.Quit();
#endif
    }
}
