// P4A-01 (Phase 4 Milestone 4A, 2026-12-16, A:\Xenoarch_PF only): universe -> Planet Forge adapter.
// Reads the EXISTING universe (XenoarchConfig.galaxy + ProceduralGalaxy.Ensure, both unchanged and still the source of truth) and
// maps each body to one of the PF presets in PfPlanetPresets. Body ids, seeds, parents, orbits and radii are copied, never changed
// or re-rolled. No new universe, galaxy or travel manager: this is a read-only lookup plus one adapter-driven scene visit.
// Revert: delete this file, PfPlanetPresets.cs and PfUniverseTest.cs, and revert P4A-02 in PffSiteManager.cs.
// P4A-05 (planetary scale): a visit resolves per-body dimensions (PfBodyScales, project data) and PfBodyScaleRuntime applies them to
// the loaded preset scene instance; the site key gains "@R<radius m>v<terrain version>" so scaled registries/saves never collide with
// the 5,000 km ones. -pff-p4a-body <bodyId> starts an in-place visit on a directly opened preset scene (tests / play-test only).
using System.Collections.Generic;
using System.Globalization;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public enum PfMapStatus { Mapped, Provisional, NoSurface, Unmapped }

    /// <summary>One Xenoarch body as Planet Forge sees it. Identity fields are straight copies of the CelestialBodyDefinition.</summary>
    public sealed class PfBodyDescriptor
    {
        public string BodyId, DisplayName, SystemId, ParentId, RuleKey, Reason;
        public CelestialKind Kind;
        public int Seed;
        public float RadiusKm, GravityG, OrbitAU, OrbitPeriodDays, RotationHours;
        public bool Generated, HasLanding;
        public PfMapStatus Status;
        public PfPreset Preset;
        /// <summary>P4A-05: dimensions for this visit (set by BeginVisit / BeginVisitInPlace), null when unscaled.</summary>
        public PfBodyScale Scale;

        public bool Connectable => Preset != null && (Status == PfMapStatus.Mapped || Status == PfMapStatus.Provisional);
        /// <summary>PffSiteManager body key for a visit made through the adapter: one designated-site registry per Xenoarch body.</summary>
        public string SiteBodyKey => Scale != null
            ? "PF:" + BodyId + "@R" + Scale.RadiusM.ToString("0", CultureInfo.InvariantCulture) + "v" + Scale.TerrainVersion // P4A-05: scaled visit
            : "PF:" + BodyId;

        public const string CsvHeader = "system,bodyId,name,kind,parent,orbitAU,periodDays,rotationH,radiusKm,gravityG,seed,generated,landing,rule,status,preset,testScene,reason";
        public string Csv()
        {
            var c = CultureInfo.InvariantCulture;
            return string.Join(",", SystemId, BodyId, Q(DisplayName), Kind, ParentId ?? "", OrbitAU.ToString("0.#####", c), OrbitPeriodDays.ToString("0.##", c),
                RotationHours.ToString("0.##", c), RadiusKm.ToString("0.#", c), GravityG.ToString("0.###", c), Seed.ToString(c), Generated ? 1 : 0, HasLanding ? 1 : 0,
                RuleKey, Status, Preset != null ? Preset.Name : "", Preset != null ? Preset.TestSceneName : "", Q(Reason));
        }
        static string Q(string s) => "\"" + (s ?? "").Replace("\"", "'") + "\"";
    }

    public static class PfUniverseAdapter
    {
        public static GalaxyDefinition Galaxy { get; private set; }
        /// <summary>The body currently visited through <see cref="BeginVisit"/>, or null.</summary>
        public static PfBodyDescriptor Active { get; private set; }
        public static string LastError;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Galaxy = null; Active = null; LastError = null; }

        /// <summary>P4A-05: scale every preset scene loaded for the active visit before its landscape builds (sceneLoaded runs after
        /// Awake/OnEnable and before Start / the first LateUpdate). Also starts an in-place visit for -pff-p4a-body.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void HookScenes()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            string inPlace = PffArgs.Get("p4a-body");
            if (!string.IsNullOrEmpty(inPlace) && Active == null) BeginVisitInPlace(inPlace.Trim(), out _);
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (Active != null && Active.Scale != null && Active.Preset != null && Active.Preset.TestSceneName == scene.name) PfBodyScaleRuntime.Apply(scene, Active.Scale);
        }

        /// <summary>The session's galaxy when the game runtime is up, else the same asset from XenoarchConfig. Generated systems come
        /// from the original ProceduralGalaxy.Ensure call with the same artifact pool as GameSession (a no-op if it already ran).</summary>
        public static GalaxyDefinition LoadGalaxy()
        {
            if (Galaxy != null) return Galaxy;
            var session = XenoarchRuntime.Session;
            GalaxyDefinition g = session != null && session.Config != null ? session.Config.galaxy : null;
            if (g == null) { var cfg = Resources.Load<XenoarchConfig>(XenoarchConfig.ResourcePath); if (cfg != null) g = cfg.galaxy; }
            if (g == null) { LastError = "XenoarchConfig.galaxy not found"; return null; }
            ProceduralGalaxy.Ensure(g, GameSession.RuntimeArtifactPool(null));
            Galaxy = g;
            return g;
        }

        public static PfBodyDescriptor Resolve(string bodyId) { var g = LoadGalaxy(); return g != null ? Resolve(g.FindBody(bodyId)) : null; }

        public static PfBodyDescriptor Resolve(CelestialBodyDefinition b)
        {
            if (b == null) return null;
            var g = LoadGalaxy();
            var sys = g != null ? g.SystemOf(b.Id) : null;
            var d = new PfBodyDescriptor
            {
                BodyId = b.Id, DisplayName = b.displayName, SystemId = sys != null ? sys.Id : "", ParentId = b.parentId, Kind = b.kind, Seed = b.seed,
                RadiusKm = b.radiusKm, GravityG = b.gravityG, OrbitAU = b.orbitAU, OrbitPeriodDays = b.orbitPeriodDays, RotationHours = b.rotationPeriodHours,
                Generated = sys != null && sys.generatedBodies != null && sys.generatedBodies.Contains(b), HasLanding = b.HasLanding,
            };
            Classify(b, d);
            return d;
        }

        /// <summary>Every body of every system (authored first, then generated), in the galaxy's own order.</summary>
        public static List<PfBodyDescriptor> All()
        {
            var l = new List<PfBodyDescriptor>();
            var g = LoadGalaxy();
            if (g == null) return l;
            foreach (var s in g.AllSystems) foreach (var b in s.AllBodies) l.Add(Resolve(b));
            return l;
        }

        static void Classify(CelestialBodyDefinition b, PfBodyDescriptor d)
        {
            if (b.kind == CelestialKind.Star || b.kind == CelestialKind.Belt || b.kind == CelestialKind.Station)
            { Set(d, "kind." + b.kind, PfMapStatus.NoSurface, null, "no landable PF surface (installed SGT is the Planet Forge subset: no stars, belts or stations)"); return; }
            var rec = ProceduralGalaxy.Recipe(b.Id);
            if (rec != null) { ByType(d, rec.type); return; }   // generated / studio bodies: the original generator's planet type
            ByEnv(d, EnvKey(b.environment));                    // authored bodies: their EnvironmentProfile
        }

        /// <summary>Generated bodies carry a clone named "Env_x (bodyId)" with id env.gen.*: recover the source profile id.</summary>
        static string EnvKey(EnvironmentProfile e)
        {
            if (e == null) return "env.none";
            if (!string.IsNullOrEmpty(e.Id) && !e.Id.StartsWith("env.gen.")) return e.Id;
            string n = e.name ?? "";
            int k = n.IndexOf(" (");
            if (k > 0) n = n.Substring(0, k);
            return n.StartsWith("Env_") ? "env." + n.Substring(4).ToLowerInvariant() : "env.unknown";
        }

        const string IceNote = "PROVISIONAL: only project PF preset with a Snow biome + IceCaps mask; it has clouds (decision for Anthony)";
        const string DryNote = "PROVISIONAL: only project PF preset that is dry, reddish and has no ocean (decision for Anthony)";

        static void ByType(PfBodyDescriptor d, ProceduralPlanetType t)
        {
            string k = "type." + t;
            switch (t)
            {
                case ProceduralPlanetType.Barren: Set(d, k, PfMapStatus.Mapped, PfPlanetPresets.Lunara, "airless cratered rock = Lunara"); break;
                case ProceduralPlanetType.Earthlike: Set(d, k, PfMapStatus.Mapped, PfPlanetPresets.Alythar, "Earth-like = Alythar"); break;
                case ProceduralPlanetType.Ice: Set(d, k, PfMapStatus.Provisional, PfPlanetPresets.Bryndor, IceNote); break;
                case ProceduralPlanetType.Rocky:
                case ProceduralPlanetType.Desert:
                case ProceduralPlanetType.Volcanic: Set(d, k, PfMapStatus.Provisional, PfPlanetPresets.Draxxor, DryNote); break;
                default: Set(d, k, PfMapStatus.NoSurface, null, "gas giant: orbit only (original rule)"); break;
            }
        }

        static void ByEnv(PfBodyDescriptor d, string env)
        {
            switch (env)
            {
                case "env.moon":
                case "env.mercury":
                case "env.asteroid": Set(d, env, PfMapStatus.Mapped, PfPlanetPresets.Lunara, "airless rocky body = Lunara (no ocean, no clouds)"); break;
                case "env.earth": Set(d, env, PfMapStatus.Mapped, PfPlanetPresets.Alythar, "Earth-like with ocean = Alythar"); break;
                case "env.icy_moon":
                case "env.enceladus":
                case "env.titan": Set(d, env, PfMapStatus.Provisional, PfPlanetPresets.Bryndor, IceNote); break;
                case "env.mars":
                case "env.io":
                case "env.venus": Set(d, env, PfMapStatus.Provisional, PfPlanetPresets.Draxxor, DryNote); break;
                case "env.gas_giant": Set(d, env, PfMapStatus.NoSurface, null, "gas giant: orbit only (original rule)"); break;
                case "env.station":
                case "env.ship_interior":
                case "env.vacuum": Set(d, env, PfMapStatus.NoSurface, null, "no planetary surface"); break;
                default: Set(d, env, PfMapStatus.Unmapped, null, "no rule for this environment: original flow unchanged"); break;
            }
        }

        static void Set(PfBodyDescriptor d, string rule, PfMapStatus st, string preset, string why)
        { d.RuleKey = rule; d.Status = st; d.Preset = preset != null ? PfPlanetPresets.Get(preset) : null; d.Reason = why; }

        /// <summary>Adapter-driven arrival: remembers the body and loads its preset's PF scene. PffSiteManager in that scene then keys its
        /// designated-site registry by the Xenoarch body id (P4A-02). Returns null (and why) when the body has no PF surface.</summary>
        public static AsyncOperation BeginVisit(string bodyId, out PfBodyDescriptor d, out string why)
        {
            why = null;
            d = Resolve(bodyId);
            if (d == null) { why = "unknown body " + bodyId; return null; }
            if (!d.Connectable) { why = d.Status + ": " + d.Reason; return null; }
            Active = d;
            d.Scale = PfBodyScales.For(d); // P4A-05
            Debug.Log("[PF universe] scale " + (d.Scale != null ? d.Scale.ToString() : "off (-pff-p4a-noscale)") + " | " + PfBodyScales.LoadNote);
            Debug.Log("[PF universe] visit " + d.BodyId + " (" + d.DisplayName + ") preset=" + d.Preset.Name + " (" + d.Status + ") scene=" + d.Preset.TestSceneName + " siteBody=" + d.SiteBodyKey + " seed=" + d.Seed);
#if UNITY_EDITOR
            return UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(d.Preset.TestScene, new LoadSceneParameters(LoadSceneMode.Single));
#else
            return SceneManager.LoadSceneAsync(d.Preset.TestScene, LoadSceneMode.Single); // player: the PF scene must be in the build list
#endif
        }

        /// <summary>P4A-05 (tests / Anthony's play-test): treat the directly opened preset scene as a visit to bodyId, scaled in place.
        /// Only when the scene is that body's preset scene; otherwise nothing changes. Loads the galaxy (about 28 s in the editor).</summary>
        public static bool BeginVisitInPlace(string bodyId, out string why)
        {
            why = null;
            var scene = SceneManager.GetActiveScene();
            var d = Resolve(bodyId);
            if (d == null) why = "unknown body " + bodyId;
            else if (!d.Connectable) why = d.Status + ": " + d.Reason;
            else if (d.Preset.TestSceneName != scene.name) why = bodyId + " uses " + d.Preset.TestSceneName + ", not the open scene " + scene.name;
            if (why != null) { Debug.Log("[PF universe] in-place visit not started: " + why); return false; }
            Active = d;
            d.Scale = PfBodyScales.For(d);
            Debug.Log("[PF universe] in-place visit " + d.BodyId + " (" + d.DisplayName + ") scene=" + scene.name + " siteBody=" + d.SiteBodyKey + " scale " + (d.Scale != null ? d.Scale.ToString() : "off") + " | " + PfBodyScales.LoadNote);
            if (d.Scale != null) PfBodyScaleRuntime.Apply(scene, d.Scale);
            return true;
        }

        public static void EndVisit() => Active = null;

        /// <summary>P4A-02: site-registry body key for a PF scene, or null when the scene was not reached through the adapter (then
        /// PffSiteManager keeps its Phase 3 key, so existing registries and saves are untouched).</summary>
        public static string SiteBodyFor(string sceneName) =>
            Active != null && Active.Preset != null && Active.Preset.TestSceneName == sceneName ? Active.SiteBodyKey : null;
    }
}
