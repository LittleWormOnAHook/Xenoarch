// P4A-04 (Phase 4 Milestone 4A planetary scale, 2026-12-16, A:\Xenoarch_PF only; Founder approval "approved with conditions").
// Per-body planetary dimensions from PROJECT-OWNED data (Universe/Resources/PfBodyScaleTable.json, DIAMETER in km) applied at
// RUNTIME to the PF preset scene that PfUniverseAdapter loads for a body. Planet Forge / CW sources are not modified: only public
// properties of the loaded scene instance are set, before the landscape's first build. Scene files are never saved, so PF scenes
// opened directly (demo scenes, PFF_*, PFF3_*, Tony's Moon test scene) keep their authored 5,000 km radius.
// Gameplay gravity (0.15-1.0 g) is data plus a hook: it is applied only when an entry has gravityValidated = true or with the test
// arg -pff-p4a-gravity. By default the scene's existing surface acceleration and PffWalker gravity are kept unchanged.
// Revert: delete this file, PfSiteRegions.cs and Resources/PfBodyScaleTable.json (+ .meta files) and revert P4A-05..P4A-07.
using System;
using System.Collections.Generic;
using System.Globalization;
using CW.Common;
using SpaceGraphicsToolkit.Cloud;
using SpaceGraphicsToolkit.Gravity;
using SpaceGraphicsToolkit.Landscape;
using SpaceGraphicsToolkit.Ocean;
using SpaceGraphicsToolkit.Sky;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [Serializable] public sealed class PfBodyScaleEntry
    {
        public string bodyId, name, preset, rule;
        public float sourceRadiusKm, diameterKm, gravityG, sourceGravityG, landShare;
        public int regions;
        public bool gravityValidated;
    }

    [Serializable] public sealed class PfBodyScaleTable
    {
        public int version = 1, terrainVersion = 1;
        public string note;
        public float referenceEarthDiameterKm = 1000f, realEarthDiameterKm = 12742f, minSurfaceDiameterKm = 120f, generatedMinKm = 400f, generatedMaxKm = 1400f;
        public float minGravityG = 0.15f, maxGravityG = 1f, regionAreaKm2 = 150000f;
        public int minSitesPerRegion = 4, maxSitesPerRegion = 8, maxRegions = 12;
        public List<PfBodyScaleEntry> bodies = new List<PfBodyScaleEntry>();
    }

    /// <summary>Resolved dimensions for one visit. DiameterKm is a DIAMETER; RadiusM = DiameterKm * 500.</summary>
    public sealed class PfBodyScale
    {
        public string BodyId, Source;
        public double DiameterKm;
        public float GravityG, LandShare;
        public int Regions, TerrainVersion = 1;
        public bool GravityValidated;
        public double RadiusM => DiameterKm * 500.0;
        public bool ApplyGameplayGravity => GravityValidated || PffArgs.Has("p4a-gravity");
        public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0}: D={1:0.###} km (R={2:0} m) g={3:0.###} land={4:0.##} regions={5} gravity={6} [{7}]",
            BodyId, DiameterKm, RadiusM, GravityG, LandShare, Regions, ApplyGameplayGravity ? "gameplay" : "unchanged (not validated)", Source);
    }

    public static class PfBodyScales
    {
        public const string ResourcePath = "PfBodyScaleTable";
        static PfBodyScaleTable _t;
        static Dictionary<string, PfBodyScaleEntry> _by;
        public static string LoadNote;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _t = null; _by = null; LoadNote = null; }

        public static PfBodyScaleTable Table { get { Load(); return _t; } }

        static void Load()
        {
            if (_t != null) return;
            var ta = Resources.Load<TextAsset>(ResourcePath);
            try { _t = ta != null ? JsonUtility.FromJson<PfBodyScaleTable>(ta.text) : null; }
            catch (Exception ex) { LoadNote = "table parse failed: " + ex.Message; _t = null; }
            if (_t == null) { _t = new PfBodyScaleTable(); LoadNote = LoadNote ?? ("Resources/" + ResourcePath + ".json missing: rule fallback only"); }
            else LoadNote = "table v" + _t.version + " terrain v" + _t.terrainVersion + ", " + _t.bodies.Count + " bodies";
            _by = new Dictionary<string, PfBodyScaleEntry>();
            foreach (var e in _t.bodies) if (e != null && !string.IsNullOrEmpty(e.bodyId)) _by[e.bodyId] = e;
        }

        public static PfBodyScaleEntry Entry(string bodyId) { Load(); return bodyId != null && _by.TryGetValue(bodyId, out var e) ? e : null; }

        static int RegionsFor(double diameterKm, float land, PfBodyScaleTable t)
        { double rk = diameterKm / 2.0; return Mathf.Clamp((int)Math.Round(4.0 * Math.PI * rk * rk * land / Math.Max(1.0, t.regionAreaKm2)), 1, Math.Max(1, t.maxRegions)); }

        /// <summary>Dimensions for a connectable body: its table entry, else the approved rule (Sol: linear with the 120 km D floor;
        /// other systems: linear clamped 400-1,400 km D). Null when scaling is switched off with -pff-p4a-noscale (test comparison only).</summary>
        public static PfBodyScale For(PfBodyDescriptor d)
        {
            if (d == null || PffArgs.Has("p4a-noscale")) return null;
            var t = Table;
            var e = Entry(d.BodyId);
            var s = new PfBodyScale { BodyId = d.BodyId, TerrainVersion = Math.Max(1, t.terrainVersion) };
            if (e != null && e.diameterKm > 0f)
            {
                s.DiameterKm = e.diameterKm; s.GravityG = e.gravityG; s.LandShare = e.landShare; s.Regions = e.regions; s.GravityValidated = e.gravityValidated;
                s.Source = "table: " + e.rule;
            }
            else
            {
                double lin = t.referenceEarthDiameterKm * 2.0 * d.RadiusKm / Math.Max(1f, t.realEarthDiameterKm), r10 = Math.Round(lin / 10.0) * 10.0;
                bool sol = d.SystemId == "sys.sol";
                s.DiameterKm = sol ? Math.Max(t.minSurfaceDiameterKm, r10) : Math.Min(t.generatedMaxKm, Math.Max(t.generatedMinKm, r10));
                s.GravityG = d.GravityG; s.LandShare = d.Preset != null && d.Preset.Ocean ? 0.5f : 1f;
                s.Regions = RegionsFor(s.DiameterKm, s.LandShare, t);
                s.Source = sol ? "rule: Sol linear, 120 km D floor" : "rule: generated linear, clamped 400-1400 km D";
            }
            s.GravityG = Mathf.Clamp(s.GravityG, t.minGravityG, t.maxGravityG);
            s.Regions = Mathf.Clamp(s.Regions, 1, Math.Max(1, t.maxRegions));
            float ov = PffArgs.F("p4a-diam", 0f); // TEST ONLY (isolated asteroid tests): DIAMETER override in km; bypasses the 120 km floor
            if (ov > 0f)
            {
                s.DiameterKm = ov; s.Regions = RegionsFor(ov, s.LandShare, t);
                s.Source = "TEST override -pff-p4a-diam " + ov.ToString("0.###", CultureInfo.InvariantCulture) + " km D";
            }
            return s;
        }

        /// <summary>Macro-layer scale factor for a layer of wavelength S (m) when the radius changes by f: features up to 5 km keep
        /// their size (rocks, craters, dig-scale detail), features of 500 km and more scale with the planet, log-blend between.</summary>
        public static double LayerFactor(double globalSizeM, double f)
        {
            if (globalSizeM <= 5000.0) return 1.0;
            if (globalSizeM >= 500000.0) return f;
            return Math.Pow(f, Math.Log10(globalSizeM / 5000.0) / 2.0);
        }
    }

    /// <summary>Applies a PfBodyScale to one loaded PF preset scene (runtime instance only) and keeps the per-visit numbers for tests.</summary>
    [DefaultExecutionOrder(1000)]
    public sealed class PfBodyScaleRuntime : MonoBehaviour
    {
        public const double G = 6.674e-11;
        public static PfBodyScaleRuntime Current;
        public PfBodyScale Scale;
        public SgtSphereLandscape Land;
        public double SceneRadiusM, F;
        public float SurfaceG = -1f, WalkerGravity = -1f;
        public int Spheres, Walkers;
        public readonly List<string> Lines = new List<string>();
        readonly HashSet<UnityEngine.Object> _grav = new HashSet<UnityEngine.Object>(), _walk = new HashSet<UnityEngine.Object>();
        int _checks;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Current = null; }

        public static PfBodyScaleRuntime Apply(Scene scene, PfBodyScale s)
        {
            if (s == null || !scene.IsValid()) return null;
            if (Current != null && Current.gameObject.scene == scene) return Current; // already applied to this scene instance
            SgtSphereLandscape land = null;
            foreach (var root in scene.GetRootGameObjects()) { land = root.GetComponentInChildren<SgtSphereLandscape>(true); if (land != null) break; }
            if (land == null) { Debug.Log("[PF scale] no SgtSphereLandscape in " + scene.name + ": not scaled"); return null; }
            if (land.IsActivated) Debug.Log("[PF scale] " + scene.name + ": landscape already built; scaling with MarkForRebuild");
            var go = new GameObject("PF body scale (" + s.BodyId + ")");
            SceneManager.MoveGameObjectToScene(go, scene);
            var rt = go.AddComponent<PfBodyScaleRuntime>();
            rt.Scale = s; rt.Land = land; rt.SceneRadiusM = land.Radius; rt.F = s.RadiusM / land.Radius;
            rt.ApplyNow(scene);
            Current = rt;
            return rt;
        }

        void L(string s) { Lines.Add(s); }

        void ApplyNow(Scene scene)
        {
            var c = CultureInfo.InvariantCulture;
            double R0 = SceneRadiusM, R1 = Scale.RadiusM, f = F, v = Math.Sqrt(f);
            L(string.Format(c, "scale {0} | scene radius {1:0} m -> {2:0} m (D {3:0.###} km), f={4:0.######}", Scale, R0, R1, Scale.DiameterKm, f));

            // camera: keep a low authored start altitude (AGL), scale a far start view with the planet
            Transform cam = null;
            var mover = FindAnyObjectByType<CwCameraMove>();
            if (mover != null && mover.gameObject.scene == scene) cam = mover.transform; else if (Camera.main != null) cam = Camera.main.transform;
            if (cam != null)
            {
                var lp = Land.transform.InverseTransformPoint(cam.position);
                double r = lp.magnitude, alt0 = r - R0, alt1 = alt0 <= 0.5 * R0 ? alt0 : alt0 * f;
                if (r > 1e-3) cam.position = Land.transform.TransformPoint(lp / (float)r * (float)(R1 + alt1));
                L(string.Format(c, "camera {0}: altitude {1:0} m -> {2:0} m", cam.name, alt0, alt1));
            }

            Land.Radius = (float)R1;

            // macro terrain: layers wider than ~5 km shrink toward the planet scale; heights by sqrt of the same factor.
            // SGT drops a Global layer whose wavelength exceeds the circumference (GetTilingLayer -> GlobalTile 0), so clamp to it.
            double circ1 = 2.0 * Math.PI * R1;
            foreach (var b in Land.GetComponentsInChildren<SgtLandscapeBiome>(true))
            {
                if (b.Space != SgtLandscapeBiome.SpaceType.Global) { L("biome " + b.name + ": local space, unchanged"); continue; }
                foreach (var layer in b.Layers)
                {
                    if (layer == null) continue;
                    double s0 = layer.GlobalSize, h0 = layer.HeightRange, k = PfBodyScales.LayerFactor(s0, f), s1 = Math.Min(s0 * k, circ1), h1 = h0 * Math.Sqrt(k);
                    layer.GlobalSize = (float)s1; layer.HeightRange = (float)h1;
                    L(string.Format(c, "layer {0}: wavelength {1:0} m -> {2:0} m (lambda/C {3:0.0000}) height {4:0.###} m -> {5:0.###} m (k={6:0.####})", b.name, s0, s1, s1 / circ1, h0, h1, k));
                }
            }

            // clouds: radii follow the planet, altitude/thickness follow the relief factor sqrt(f) so clouds stay above scaled mountains
            double cloudTop = 0;
            foreach (var cl in FindObjectsByType<SgtCloud>(FindObjectsInactive.Include))
            {
                if (cl.gameObject.scene != scene) continue;
                double i0 = cl.InnerRadius, o0 = cl.OuterRadius, i1 = R1 + (i0 - R0) * v, o1 = R1 + (o0 - R0) * v;
                cl.InnerRadius = (float)i1; cl.OuterRadius = (float)o1; cloudTop = Math.Max(cloudTop, o1 - R1);
                L(string.Format(c, "cloud {0}: inner {1:0} -> {2:0} m, outer {3:0} -> {4:0} m (top {5:0} m above R)", cl.name, i0, i1, o0, o1, o1 - R1));
            }
            foreach (var sky in FindObjectsByType<SgtSky>(FindObjectsInactive.Include))
            {
                if (sky.gameObject.scene != scene) continue;
                double r0 = sky.InnerMeshRadius, hh0 = sky.Height, r1 = r0 * f, hh1 = Math.Max(hh0 * f, cloudTop * 2.0);
                sky.InnerMeshRadius = (float)r1; sky.Height = (float)hh1; sky.MarkLutDirty();
                L(string.Format(c, "sky {0}: inner {1:0} -> {2:0} m, height {3:0} -> {4:0} m", sky.name, r0, r1, hh0, hh1));
            }
            foreach (var oc in FindObjectsByType<SgtOcean>(FindObjectsInactive.Include))
            {
                if (oc.gameObject.scene != scene) continue;
                double r0 = oc.Radius, r1 = R1 + (r0 - R0) * v;
                oc.Radius = (float)r1;
                L(string.Format(c, "ocean {0}: radius {1:0} -> {2:0} m", oc.name, r0, r1));
            }
            Land.MarkForRebuild();
        }

        void Start() { ApplyGravity(); }

        void Update()
        {
            // PffBootstrap (order -1000) adds its SgtGravitySphere in Start; walkers can appear later: re-check for a few seconds
            if (_checks < 20 && Time.frameCount % 15 == 0) { _checks++; ApplyGravity(); }
        }

        void ApplyGravity()
        {
            if (Land == null || Scale == null) return;
            double R1 = Scale.RadiusM, f = F;
            bool gameplay = Scale.ApplyGameplayGravity;
            foreach (var g in FindObjectsByType<SgtGravitySphere>(FindObjectsInactive.Include))
            {
                if (g.gameObject.scene != gameObject.scene || !_grav.Add(g)) continue;
                double m0 = g.Mass, m1 = gameplay ? Scale.GravityG * 9.81 * R1 * R1 / G : m0 * f * f; // default: same surface acceleration as today
                g.Mass = (float)m1; g.Radius = (float)(g.Radius * f); g.Height = (float)(g.Height * f);
                SurfaceG = (float)(G * m1 / (R1 * R1) / 9.81); Spheres++;
                L(string.Format(CultureInfo.InvariantCulture, "gravity sphere {0}: mass {1:E3} -> {2:E3} kg, surface {3:0.###} g ({4})", g.name, m0, m1, SurfaceG, gameplay ? "gameplay g" : "unchanged surface g"));
            }
            foreach (var w in FindObjectsByType<PffWalker>(FindObjectsInactive.Include))
            {
                if (!_walk.Add(w)) continue;
                Walkers++;
                if (gameplay) w.gravity = Scale.GravityG * 9.81f;
                WalkerGravity = w.gravity;
                L(string.Format(CultureInfo.InvariantCulture, "walker {0}: gravity {1:0.###} m/s2 ({2})", w.name, w.gravity, gameplay ? "gameplay g" : "unchanged"));
            }
        }

        void OnDestroy() { if (Current == this) Current = null; }
    }
}
