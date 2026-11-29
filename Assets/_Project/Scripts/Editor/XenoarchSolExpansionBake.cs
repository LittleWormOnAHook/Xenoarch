using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DMI.Xenoarch.Artifacts;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Excavation;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.Items;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Materials;
using DMI.Xenoarch.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Sol expansion: create missing body / site / gate / profile assets and bake a dedicated landing scene
    /// for every landable Sol body that does not already have one. Trigger: Temp/xenoarch_solbake.trigger
    /// (or menu Xenoarch/Sol/Bake Expansion Surfaces). Never saves Ship_Starter, Moon, Mars or TradeHub.
    /// </summary>
    [InitializeOnLoad]
    public static class XenoarchSolExpansionBake
    {
        public const string Trigger = "Temp/xenoarch_solbake.trigger";
        const string LogPath = "Logs/xenoarch_solbake.txt";
        const string ScenesFolder = "Assets/_Project/Scenes/Sol";
        const string TerrainFolder = "Assets/_Project/Data/Terrain/Sol";
        const string BodyFolder = "Assets/_Project/Data/Galaxy/Sol";
        const string EnvFolder = "Assets/_Project/Data/Galaxy/Environments";
        const string HeightFolder = "Assets/_Project/Data/Terrain/HeightProfiles";
        const string SiteFolder = "Assets/_Project/Data/Galaxy/Sites";
        const string ArtifactFolder = "Assets/_Project/Data/Artifacts";
        const string GateFolder = "Assets/_Project/Resources/Gates";
        const string SolPath = "Assets/_Project/Data/Galaxy/System_Sol.asset";
        const string HeightCatPath = "Assets/_Project/Resources/Galaxy/PlanetHeightCatalog.asset";
        const string ScatterPath = "Assets/_Project/Resources/World/RockScatterProfile.asset";
        const string SiteRegPath = "Assets/_Project/Data/Galaxy/Sites/SiteRegistry.asset";
        const string ItemRegPath = "Assets/_Project/Data/ItemRegistry.asset";
        const string BeltProfilePath = "Assets/_Project/Resources/Galaxy/BeltFieldProfile.asset";
        const string TerrainLit = "Packages/com.unity.render-pipelines.universal/Runtime/Materials/TerrainLit.mat";
        const string AsteroidFolder = "Assets/_Creepy_Cat/_3D Scifi Kit Vol 3/Prefabs/Props/_Update 1.10-Spaceship Infinity_R3/_Space_Stuff";

        static readonly string[] ProtectedScenes = { "Ship_Starter", "Moon_Excavation_01", "Mars_Excavation_01", "TradeHub_Sol" };

        struct BodySpec
        {
            public string id, display, parent, scene, desc;
            public CelestialKind kind;
            public float au, period, radiusKm, rotH, gravityG, arch;
            public int seed;
            public string env, sky;
            public ProceduralPlanetType type;
            public HeightShapeKind shape;
            public float relief, crater, peak, freq;
            public Color tint, map;
            public string strata; // ice, volcanic, barren, rocky, desert
            public int rocks;
            public bool createBody;
        }

        static readonly BodySpec[] Landables =
        {
            S("body.sol.mercury", "Mercury", "", "Mercury_Excavation_01", "Scorched, airless basins.", CelestialKind.Planet, 0.39f, 88f, 2440f, 1407.5f, 0.38f, 0.1f, 19098, "Env_mercury", "Sky_Starfield", ProceduralPlanetType.Barren, HeightShapeKind.HeavyCraters, 70f, 0.85f, 0.15f, 0.0032f, new Color(0.55f,0.52f,0.48f), new Color(0.6f,0.58f,0.55f), "barren", 480, false),
            S("body.sol.venus", "Venus", "", "Venus_Excavation_01", "Dense, scalding atmosphere; a rare cleared landing window.", CelestialKind.Planet, 0.72f, 225f, 6052f, -5832f, 0.9f, 0.05f, 15236, "Env_venus", "Sky_NebulaGold", ProceduralPlanetType.Volcanic, HeightShapeKind.RollingHills, 90f, 0.15f, 0.1f, 0.0024f, new Color(0.82f,0.7f,0.4f), new Color(0.85f,0.72f,0.35f), "volcanic", 400, false),
            S("body.sol.ceres", "Ceres", "", "Ceres_Excavation_01", "Icy-rock dwarf planet with bright salt deposits.", CelestialKind.DwarfPlanet, 2.77f, 1680f, 473f, 9.07f, 0.029f, 0.4f, 44120, "Env_asteroid", "Sky_IcyOrbit", ProceduralPlanetType.Ice, HeightShapeKind.CrateredBasin, 45f, 0.55f, 0.1f, 0.0036f, new Color(0.82f,0.84f,0.86f), new Color(0.75f,0.76f,0.78f), "ice", 360, true),
            S("body.sol.vesta", "Vesta", "", "Vesta_Excavation_01", "Basaltic highlands around a huge crater basin.", CelestialKind.DwarfPlanet, 2.36f, 1325f, 262f, 5.34f, 0.025f, 0.3f, 55201, "Env_asteroid", "Sky_Starfield", ProceduralPlanetType.Rocky, HeightShapeKind.HeavyCraters, 80f, 0.7f, 0.2f, 0.003f, new Color(0.5f,0.45f,0.4f), new Color(0.55f,0.48f,0.4f), "rocky", 420, true),
            S("body.sol.psyche", "16 Psyche", "", "Psyche_Excavation_01", "Metal-rich asteroid; abandoned works and an alien-tech mystery.", CelestialKind.DwarfPlanet, 2.92f, 1826f, 113f, 4.2f, 0.04f, 0.55f, 61833, "Env_asteroid", "Sky_DeepSpace", ProceduralPlanetType.Barren, HeightShapeKind.BrokenPlateau, 55f, 0.35f, 0.15f, 0.004f, new Color(0.55f,0.5f,0.48f), new Color(0.62f,0.55f,0.5f), "barren", 380, true),
            S("body.sol.io", "Io", "body.sol.jupiter", "Io_Excavation_01", "Volcanic sulphur plains. Heat-shield gear required to land.", CelestialKind.Moon, 0.0028f, 1.77f, 1821f, 42.5f, 0.18f, 0.2f, 39969, "Env_io", "Sky_NebulaRed", ProceduralPlanetType.Volcanic, HeightShapeKind.VolcanicCaldera, 110f, 0.2f, 0.25f, 0.0028f, new Color(0.85f,0.7f,0.25f), new Color(0.9f,0.75f,0.2f), "volcanic", 400, false),
            S("body.sol.europa", "Europa", "body.sol.jupiter", "Europa_Excavation_01", "Ice shell over a subsurface ocean.", CelestialKind.Moon, 0.0045f, 3.55f, 1561f, 85.2f, 0.134f, 0.45f, 8361, "Env_icy_moon", "Sky_IcyOrbit", ProceduralPlanetType.Ice, HeightShapeKind.RollingIce, 35f, 0.08f, 0.05f, 0.0022f, new Color(0.86f,0.9f,0.95f), new Color(0.8f,0.88f,0.95f), "ice", 320, false),
            S("body.sol.ganymede", "Ganymede", "body.sol.jupiter", "Ganymede_Excavation_01", "Largest moon: grooved dark terrain mixed with bright ice.", CelestialKind.Moon, 0.0072f, 7.15f, 2634f, 171.7f, 0.146f, 0.35f, 71689, "Env_icy_moon", "Sky_IcyOrbit", ProceduralPlanetType.Ice, HeightShapeKind.FissureRidges, 70f, 0.25f, 0.15f, 0.0026f, new Color(0.7f,0.72f,0.75f), new Color(0.65f,0.68f,0.72f), "ice", 400, false),
            S("body.sol.callisto", "Callisto", "body.sol.jupiter", "Callisto_Excavation_01", "Ancient, densely cratered ice-rock.", CelestialKind.Moon, 0.0126f, 16.7f, 2410f, 400.5f, 0.126f, 0.4f, 52284, "Env_icy_moon", "Sky_IcyOrbit", ProceduralPlanetType.Ice, HeightShapeKind.HeavyCraters, 60f, 0.9f, 0.05f, 0.003f, new Color(0.55f,0.52f,0.5f), new Color(0.5f,0.48f,0.46f), "ice", 460, false),
            S("body.sol.titan", "Titan", "body.sol.saturn", "Titan_Excavation_01", "Thick nitrogen haze and hydrocarbon flats.", CelestialKind.Moon, 0.0082f, 15.9f, 2575f, 382f, 0.138f, 0.5f, 92499, "Env_titan", "Sky_NebulaGold", ProceduralPlanetType.Desert, HeightShapeKind.RollingHills, 50f, 0.1f, 0.05f, 0.002f, new Color(0.78f,0.55f,0.28f), new Color(0.8f,0.55f,0.25f), "ice", 300, false),
            S("body.sol.enceladus", "Enceladus", "body.sol.saturn", "Enceladus_Excavation_01", "Bright ice, tiger-stripe vents, plume grains.", CelestialKind.Moon, 0.0016f, 1.37f, 252f, 32.9f, 0.0113f, 0.25f, 42775, "Env_enceladus", "Sky_IcyOrbit", ProceduralPlanetType.Ice, HeightShapeKind.CrevassedGlacier, 40f, 0.12f, 0.08f, 0.0034f, new Color(0.92f,0.95f,0.98f), new Color(0.9f,0.95f,1f), "ice", 280, false),
            S("body.sol.miranda", "Miranda", "body.sol.uranus", "Miranda_Excavation_01", "Chaotic terrain and enormous cliffs.", CelestialKind.Moon, 0.00087f, 1.41f, 236f, 33.9f, 0.008f, 0.25f, 33771, "Env_enceladus", "Sky_IcyOrbit", ProceduralPlanetType.Ice, HeightShapeKind.JaggedCliffs, 160f, 0.2f, 0.3f, 0.0028f, new Color(0.8f,0.82f,0.85f), new Color(0.75f,0.78f,0.82f), "ice", 340, true),
            S("body.sol.triton", "Triton", "body.sol.neptune", "Triton_Excavation_01", "Pinkish ices and cryovolcanic vents on retrograde ground.", CelestialKind.Moon, 0.00237f, 5.88f, 1353f, 141f, 0.079f, 0.35f, 70412, "Env_icy_moon", "Sky_IcyOrbit", ProceduralPlanetType.Ice, HeightShapeKind.FrozenFjords, 75f, 0.3f, 0.15f, 0.0026f, new Color(0.85f,0.7f,0.72f), new Color(0.82f,0.65f,0.7f), "ice", 360, true),
            S("body.sol.pluto", "Pluto", "", "Pluto_Excavation_01", "Nitrogen ice plains against dark highlands. Edge of charted space.", CelestialKind.DwarfPlanet, 39.5f, 90560f, 1188f, 153.3f, 0.063f, 0.35f, 89339, "Env_icy_moon", "Sky_IcyOrbit", ProceduralPlanetType.Ice, HeightShapeKind.BasinAndRange, 65f, 0.35f, 0.12f, 0.0024f, new Color(0.85f,0.8f,0.75f), new Color(0.8f,0.78f,0.74f), "ice", 340, false),
        };

        static BodySpec S(string id, string display, string parent, string scene, string desc, CelestialKind kind, float au, float period, float radiusKm, float rotH, float gravityG, float arch, int seed, string env, string sky, ProceduralPlanetType type, HeightShapeKind shape, float relief, float crater, float peak, float freq, Color tint, Color map, string strata, int rocks, bool createBody) =>
            new BodySpec { id = id, display = display, parent = parent, scene = scene, desc = desc, kind = kind, au = au, period = period, radiusKm = radiusKm, rotH = rotH, gravityG = gravityG, arch = arch, seed = seed, env = env, sky = sky, type = type, shape = shape, relief = relief, crater = crater, peak = peak, freq = freq, tint = tint, map = map, strata = strata, rocks = rocks, createBody = createBody };

        static bool _busy;

        static XenoarchSolExpansionBake() => EditorApplication.update += Poll;

        static void Poll()
        {
            if (_busy || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!File.Exists(Trigger)) return;
            _busy = true;
            try { File.Delete(Trigger); Run(); }
            catch (Exception e) { File.WriteAllText(LogPath, "FAILED " + e); Debug.LogError("[Xenoarch] Sol bake failed: " + e); }
            finally { _busy = false; }
        }

        [MenuItem("Xenoarch/Sol/Bake Expansion Surfaces", priority = 90)]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.WriteAllText(LogPath, "exit Play Mode first");
                return;
            }
            var log = new StringBuilder();
            log.AppendLine("Sol expansion bake " + DateTime.Now.ToString("o"));
            try
            {
                EnsureFolders();
                EnsureEnvironments(log);
                var sol = AssetDatabase.LoadAssetAtPath<StarSystemDefinition>(SolPath);
                if (sol == null) throw new InvalidOperationException("System_Sol.asset missing");
                EnsureBodies(sol, log);
                EnsureHeightProfiles(log);
                EnsureStrata(log);
                EnsureScatter(log);
                EnsureGates(log);
                EnsurePuzzlesAndSites(log);
                EnsureBeltProfile(log);
                AssignOrbitSkies(log);
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
                int made = 0, skipped = 0, failed = 0;
                foreach (var spec in Landables)
                {
                    string msg = BakeOne(spec, log);
                    if (msg == "made") made++;
                    else if (msg == "skipped") skipped++;
                    else failed++;
                }
                RegisterBuildSettings(log);
                AssetDatabase.SaveAssets();
                log.AppendLine($"Done. made={made} skipped={skipped} failed={failed}");
            }
            catch (Exception e)
            {
                log.AppendLine("FAILED " + e);
            }
            Directory.CreateDirectory("Logs");
            File.WriteAllText(LogPath, log.ToString());
            Debug.Log("[Xenoarch] Sol bake finished. See " + LogPath);
        }

        static void EnsureFolders()
        {
            XenoarchSetup.EnsureFolder(ScenesFolder);
            XenoarchSetup.EnsureFolder(TerrainFolder);
            XenoarchSetup.EnsureFolder(BodyFolder);
            XenoarchSetup.EnsureFolder(EnvFolder);
            XenoarchSetup.EnsureFolder(HeightFolder);
            XenoarchSetup.EnsureFolder(SiteFolder);
            XenoarchSetup.EnsureFolder(ArtifactFolder);
            XenoarchSetup.EnsureFolder(GateFolder);
            XenoarchSetup.EnsureFolder("Assets/_Project/Resources/Galaxy");
            XenoarchSetup.EnsureFolder("Assets/_Project/Resources/World");
        }

        static void EnsureEnvironments(StringBuilder log)
        {
            EnsureEnv("Env_mercury", "env.mercury", "Mercury surface", 3.7f, "None", false, 170f, new Color(0.18f, 0.16f, 0.14f), false, Color.black, 0f, "Sky_Starfield", log);
            EnsureEnv("Env_io", "env.io", "Io volcanic surface", 1.8f, "Tenuous SO2", false, -140f, new Color(0.28f, 0.18f, 0.08f), true, new Color(0.45f, 0.32f, 0.1f), 0.008f, "Sky_NebulaRed", log);
            EnsureEnv("Env_titan", "env.titan", "Titan haze", 1.35f, "N2 + methane, 1.45 bar", false, -179f, new Color(0.35f, 0.22f, 0.1f), true, new Color(0.62f, 0.4f, 0.16f), 0.04f, "Sky_NebulaGold", log);
            EnsureEnv("Env_enceladus", "env.enceladus", "Enceladus ice", 0.113f, "None", false, -200f, new Color(0.2f, 0.22f, 0.26f), false, Color.black, 0f, "Sky_IcyOrbit", log);
            EnsureEnv("Env_asteroid", "env.asteroid", "Small-body surface", 0.28f, "None", false, -80f, new Color(0.14f, 0.14f, 0.15f), false, Color.black, 0f, "Sky_DeepSpace", log);
        }

        static void EnsureEnv(string name, string id, string display, float gravity, string atmo, bool breathable, float tempC, Color ambient, bool fog, Color fogColor, float fogDensity, string skyName, StringBuilder log)
        {
            string path = EnvFolder + "/" + name + ".asset";
            var env = AssetDatabase.LoadAssetAtPath<EnvironmentProfile>(path);
            if (env == null)
            {
                env = ScriptableObject.CreateInstance<EnvironmentProfile>();
                env.SetIdForTooling(id);
                AssetDatabase.CreateAsset(env, path);
                log.AppendLine("created " + path);
            }
            env.displayName = display;
            env.gravity = gravity;
            env.atmosphere = atmo;
            env.breathable = breathable;
            env.surfaceTemperatureC = tempC;
            env.applyLighting = true;
            env.ambientColor = ambient;
            env.fog = fog;
            env.fogColor = fogColor;
            env.fogDensity = fogDensity;
            env.skybox = FindSky(skyName);
            EditorUtility.SetDirty(env);
        }

        static Material FindSky(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var p in AssetDatabase.FindAssets(name + " t:Material"))
            {
                var path = AssetDatabase.GUIDToAssetPath(p);
                if (Path.GetFileNameWithoutExtension(path) == name) return AssetDatabase.LoadAssetAtPath<Material>(path);
            }
            return AssetDatabase.LoadAssetAtPath<Material>("Assets/_Project/Art/Skyboxes/" + name + ".mat");
        }

        static void EnsureBodies(StarSystemDefinition sol, StringBuilder log)
        {
            var list = sol.bodies != null ? new List<CelestialBodyDefinition>(sol.bodies) : new List<CelestialBodyDefinition>();
            bool changed = false;
            foreach (var spec in Landables)
            {
                var body = FindBodyAsset(spec.id) ?? FindInList(list, spec.id);
                if (body == null && spec.createBody)
                {
                    body = ScriptableObject.CreateInstance<CelestialBodyDefinition>();
                    body.SetIdForTooling(spec.id);
                    body.displayName = spec.display;
                    AssetDatabase.CreateAsset(body, BodyFolder + "/Body_" + Slug(spec.id) + ".asset");
                    log.AppendLine("created body " + spec.id);
                }
                if (body == null) { log.AppendLine("missing body " + spec.id); continue; }
                body.displayName = spec.display;
                body.kind = spec.kind;
                body.parentId = spec.parent ?? "";
                body.orbitAU = spec.au;
                body.orbitPeriodDays = spec.period;
                body.radiusKm = spec.radiusKm;
                body.rotationPeriodHours = spec.rotH;
                body.gravityG = spec.gravityG;
                body.archaeologicalPotential = spec.arch;
                body.seed = spec.seed;
                body.description = spec.desc;
                body.mapColor = spec.map;
                body.discoveredByDefault = true;
                body.arrivalSpawnId = "default";
                body.environment = AssetDatabase.LoadAssetAtPath<EnvironmentProfile>(EnvFolder + "/" + spec.env + ".asset");
                body.orbitSkybox = FindSky(spec.sky);
                EditorUtility.SetDirty(body);
                if (!list.Contains(body)) { InsertBody(list, body, spec); changed = true; log.AppendLine("added " + spec.id + " to System_Sol"); }
            }
            if (changed)
            {
                sol.bodies = list;
                EditorUtility.SetDirty(sol);
            }
        }

        static CelestialBodyDefinition FindBodyAsset(string id)
        {
            foreach (var guid in AssetDatabase.FindAssets("t:CelestialBodyDefinition", new[] { BodyFolder }))
            {
                var b = AssetDatabase.LoadAssetAtPath<CelestialBodyDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                if (b != null && b.Id == id) return b;
            }
            return null;
        }

        static CelestialBodyDefinition FindInList(List<CelestialBodyDefinition> list, string id)
        {
            foreach (var b in list) if (b != null && b.Id == id) return b;
            return null;
        }

        static void InsertBody(List<CelestialBodyDefinition> list, CelestialBodyDefinition body, BodySpec spec)
        {
            // Keep a sensible orbital order: after the parent (or after the belt for named asteroids, after Uranus/Neptune for their moons).
            string afterId = spec.id switch
            {
                "body.sol.ceres" => "body.sol.asteroid_belt",
                "body.sol.vesta" => "body.sol.ceres",
                "body.sol.psyche" => "body.sol.vesta",
                "body.sol.miranda" => "body.sol.uranus",
                "body.sol.triton" => "body.sol.neptune",
                _ => spec.parent
            };
            int at = list.Count;
            if (!string.IsNullOrEmpty(afterId))
            {
                for (int i = 0; i < list.Count; i++)
                    if (list[i] != null && list[i].Id == afterId) { at = i + 1; break; }
            }
            list.Insert(Mathf.Clamp(at, 0, list.Count), body);
        }

        static string Slug(string id)
        {
            int i = id.LastIndexOf('.');
            return i >= 0 ? id.Substring(i + 1) : id;
        }

        static void EnsureHeightProfiles(StringBuilder log)
        {
            var cat = AssetDatabase.LoadAssetAtPath<PlanetHeightCatalog>(HeightCatPath);
            if (cat == null)
            {
                cat = ScriptableObject.CreateInstance<PlanetHeightCatalog>();
                AssetDatabase.CreateAsset(cat, HeightCatPath);
                log.AppendLine("created " + HeightCatPath);
            }
            if (cat.profiles == null) cat.profiles = new List<PlanetHeightProfile>();
            foreach (var spec in Landables)
            {
                string path = HeightFolder + "/Height_sol_" + Slug(spec.id) + ".asset";
                var p = AssetDatabase.LoadAssetAtPath<PlanetHeightProfile>(path);
                if (p == null)
                {
                    p = ScriptableObject.CreateInstance<PlanetHeightProfile>();
                    AssetDatabase.CreateAsset(p, path);
                    log.AppendLine("created " + path);
                }
                p.bodyId = spec.id;
                p.description = spec.display + " landing region";
                p.shape = spec.shape;
                p.heightmapResolution = 1025;
                p.relief = spec.relief;
                p.frequency = spec.freq;
                p.craterDensity = spec.crater;
                p.peakDensity = spec.peak;
                p.flattenRadius = 22f;
                p.flattenFalloff = 2.2f;
                p.seedOffset = spec.seed;
                p.noiseOffset = new Vector2((spec.seed % 1000) * 0.017f, (spec.seed / 13) * 0.013f);
                p.futureSnowLayer = spec.type == ProceduralPlanetType.Ice;
                EditorUtility.SetDirty(p);
                if (!cat.profiles.Contains(p)) cat.profiles.Add(p);
            }
            EditorUtility.SetDirty(cat);
            PlanetHeightCatalog.Invalidate();
        }

        static void EnsureStrata(StringBuilder log)
        {
            foreach (var spec in Landables)
            {
                string path = "Assets/_Project/Data/Materials/Strata_" + spec.strata + ".asset";
                var s = AssetDatabase.LoadAssetAtPath<StrataProfile>(path);
                if (s == null) { log.AppendLine("missing strata " + path); continue; }
                if (s.bodyIds == null) s.bodyIds = new List<string>();
                if (!s.bodyIds.Contains(spec.id)) { s.bodyIds.Add(spec.id); EditorUtility.SetDirty(s); log.AppendLine("strata " + spec.strata + " += " + spec.id); }
            }
        }

        static void EnsureScatter(StringBuilder log)
        {
            var p = AssetDatabase.LoadAssetAtPath<RockScatterProfile>(ScatterPath);
            if (p == null) { log.AppendLine("no RockScatterProfile, fallback will be used"); return; }
            if (p.bodies == null) p.bodies = new List<RockScatterProfile.BodyRocks>();
            foreach (var spec in Landables)
            {
                RockScatterProfile.BodyRocks entry = null;
                foreach (var b in p.bodies) if (b != null && b.bodyId == spec.id) { entry = b; break; }
                if (entry == null)
                {
                    entry = new RockScatterProfile.BodyRocks { bodyId = spec.id };
                    p.bodies.Add(entry);
                }
                entry.count = spec.rocks;
                entry.tint = spec.tint;
                entry.clusterShare = 0.35f;
                entry.maxSlope = 32f;
                entry.slopeClusters = Mathf.RoundToInt(spec.rocks * 0.1f);
                entry.clusterRocks = new Vector2Int(4, 8);
            }
            EditorUtility.SetDirty(p);
            log.AppendLine("scatter entries updated");
        }

        static void EnsureGates(StringBuilder log)
        {
            MakeGate("Gate_eva_enceladus", "gate.eva.enceladus", "Walk on Enceladus", "Cold-weather suit II required", UpgradeCatalogId("suit.cold"), 2, log);
            MakeGate("Gate_eva_miranda", "gate.eva.miranda", "Walk on Miranda", "Cold-weather suit II required", UpgradeCatalogId("suit.cold"), 2, log);
            MakeGate("Gate_eva_triton", "gate.eva.triton", "Walk on Triton", "Cold-weather suit III required", UpgradeCatalogId("suit.cold"), 3, log);
            MakeGate("Gate_eva_mercury", "gate.eva.mercury", "Walk on Mercury", "Heat-resistant suit I required", UpgradeCatalogId("suit.heat"), 1, log);
            MakeGate("Gate_eva_venus", "gate.eva.venus", "Walk on Venus", "Heat-resistant suit III and pressure layer II required", UpgradeCatalogId("suit.heat"), 3, log);
            // Venus also needs pressure: add a second requirement on the existing or new gate.
            var venus = AssetDatabase.LoadAssetAtPath<GateDefinition>(GateFolder + "/Gate_eva_venus.asset");
            if (venus != null)
            {
                venus.requirements = new List<Requirement>
                {
                    new Requirement { kind = RequirementKind.Upgrade, id = "suit.heat", amount = 3 },
                    new Requirement { kind = RequirementKind.Upgrade, id = "suit.pressure", amount = 2 },
                    new Requirement { kind = RequirementKind.Upgrade, id = "suit.filter", amount = 1 },
                };
                EditorUtility.SetDirty(venus);
            }
        }

        static string UpgradeCatalogId(string id) => id;

        static void MakeGate(string file, string id, string action, string hint, string upgradeId, int amount, StringBuilder log)
        {
            string path = GateFolder + "/" + file + ".asset";
            var g = AssetDatabase.LoadAssetAtPath<GateDefinition>(path);
            if (g == null)
            {
                g = ScriptableObject.CreateInstance<GateDefinition>();
                g.SetIdForTooling(id);
                AssetDatabase.CreateAsset(g, path);
                log.AppendLine("created " + path);
            }
            g.action = action;
            g.hint = hint;
            g.anyOf = false;
            g.requirements = new List<Requirement> { new Requirement { kind = RequirementKind.Upgrade, id = upgradeId, amount = amount } };
            EditorUtility.SetDirty(g);
        }

        static void EnsurePuzzlesAndSites(StringBuilder log)
        {
            var styleIce = AssetDatabase.LoadAssetAtPath<DigSiteStyle>("Assets/_Project/Data/Excavation/DigStyle_ice_vault.asset");
            var styleReg = AssetDatabase.LoadAssetAtPath<DigSiteStyle>("Assets/_Project/Data/Excavation/DigStyle_regolith_cache.asset");
            var styleDune = AssetDatabase.LoadAssetAtPath<DigSiteStyle>("Assets/_Project/Data/Excavation/DigStyle_dune_shrine.asset");

            var icePieces = new[]
            {
                MakeArtifact("artifact.sol.ice_register_europa", "Ice Register Plate", "sol_ice_register", "A tide-flexed ice plate engraved with a register of depths.", log),
                MakeArtifact("artifact.sol.ice_register_enceladus", "Plume Cache Shard", "sol_ice_register", "A shard deposited with Enceladus plume ice.", log),
                MakeArtifact("artifact.sol.ice_register_callisto", "Crater Register Chip", "sol_ice_register", "A cold chip from a Callisto crater floor cache.", log),
                MakeArtifact("artifact.sol.ice_register_ganymede", "Groove Tablet Fragment", "sol_ice_register", "A fragment from grooved terrain on Ganymede.", log),
                MakeArtifact("artifact.sol.ice_register_triton", "Nitrogen Seal", "sol_ice_register", "A nitrogen-ice seal from Triton.", log),
            };
            var alloyPieces = new[]
            {
                MakeArtifact("artifact.sol.alloy_seal_ceres", "Salt-Crust Seal", "sol_alloy_seal", "A seal buried in a Ceres salt deposit.", log),
                MakeArtifact("artifact.sol.alloy_seal_vesta", "Basalt Quarry Mark", "sol_alloy_seal", "A quarry mark from Vesta's big basin.", log),
                MakeArtifact("artifact.sol.alloy_seal_psyche_a", "Industrial Alloy Key", "sol_alloy_seal", "A key from the abandoned works on 16 Psyche.", log),
                MakeArtifact("artifact.sol.alloy_seal_psyche_b", "Metal-Ridge Token", "sol_alloy_seal", "A token cut from Psyche's metal ridge.", log),
                MakeArtifact("artifact.sol.alloy_seal_pallas", "Belt Claim Tag", "sol_alloy_seal", "A belt miner's claim tag, restamped with an older mark.", log),
            };

            // One cache per landable body, plus the two gated mystery sites.
            foreach (var spec in Landables)
            {
                string sid = "site.sol." + Slug(spec.id) + ".cache";
                var style = spec.strata == "ice" ? styleIce : (spec.id.Contains("titan") || spec.id.Contains("venus") ? styleDune : styleReg);
                var arts = PiecesFor(spec.id, icePieces, alloyPieces);
                var pos = CachePos(spec.seed);
                MakeSite(sid, spec.display + " Cache", spec.id, spec.scene, pos, pos + new Vector3(18f, 0f, 8f), 3f, 1.2f, spec.seed, "", style, arts, log);
            }
            MakeSite("site.sol.europa.ocean_shaft", "Ocean Contact Shaft", "body.sol.europa", "Europa_Excavation_01",
                new Vector3(80f, 0f, 120f), new Vector3(95f, 0f, 110f), 4f, 2f, 8362, "puzzle.solved:sol_ice_register", styleIce, Array.Empty<string>(), log);
            MakeSite("site.sol.psyche.mystery", "Psyche Mystery Chamber", "body.sol.psyche", "Psyche_Excavation_01",
                new Vector3(-60f, 0f, 90f), new Vector3(-42f, 0f, 80f), 4f, 2f, 61834, "puzzle.solved:sol_alloy_seal", styleReg, Array.Empty<string>(), log);

            var items = AssetDatabase.LoadAssetAtPath<ItemRegistry>(ItemRegPath);
            if (items != null)
            {
                var list = new List<ItemDefinition>(items.Entries);
                bool ch = false;
                foreach (var a in icePieces) if (a != null && !list.Contains(a)) { list.Add(a); ch = true; }
                foreach (var a in alloyPieces) if (a != null && !list.Contains(a)) { list.Add(a); ch = true; }
                if (ch) { items.SetEntries(list); EditorUtility.SetDirty(items); log.AppendLine("ItemRegistry updated"); }
            }
            var sites = AssetDatabase.LoadAssetAtPath<SiteRegistry>(SiteRegPath);
            if (sites != null)
            {
                var list = new List<ArchaeologicalSiteDefinition>(sites.Entries);
                bool ch = false;
                foreach (var guid in AssetDatabase.FindAssets("t:ArchaeologicalSiteDefinition", new[] { SiteFolder }))
                {
                    var s = AssetDatabase.LoadAssetAtPath<ArchaeologicalSiteDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                    if (s != null && !list.Contains(s)) { list.Add(s); ch = true; }
                }
                if (ch) { sites.SetEntries(list); EditorUtility.SetDirty(sites); log.AppendLine("SiteRegistry updated"); }
            }
        }

        static string[] PiecesFor(string bodyId, ArtifactDefinition[] ice, ArtifactDefinition[] alloy)
        {
            if (bodyId == "body.sol.europa") return new[] { ice[0].Id };
            if (bodyId == "body.sol.enceladus") return new[] { ice[1].Id };
            if (bodyId == "body.sol.callisto") return new[] { ice[2].Id };
            if (bodyId == "body.sol.ganymede") return new[] { ice[3].Id };
            if (bodyId == "body.sol.triton") return new[] { ice[4].Id };
            if (bodyId == "body.sol.ceres") return new[] { alloy[0].Id };
            if (bodyId == "body.sol.vesta") return new[] { alloy[1].Id };
            if (bodyId == "body.sol.psyche") return new[] { alloy[2].Id, alloy[3].Id };
            return Array.Empty<string>();
        }

        static Vector3 CachePos(int seed)
        {
            var rng = new System.Random(seed);
            float x = (float)(rng.NextDouble() * 2.0 - 1.0) * 180f;
            float z = (float)(rng.NextDouble() * 2.0 - 1.0) * 180f;
            if (Mathf.Abs(x) < 40f && Mathf.Abs(z + 40f) < 40f) x += 80f;
            return new Vector3(x, 0f, z);
        }

        static ArtifactDefinition MakeArtifact(string id, string display, string group, string desc, StringBuilder log)
        {
            string path = ArtifactFolder + "/Artifact_" + id.Replace('.', '_') + ".asset";
            var a = AssetDatabase.LoadAssetAtPath<ArtifactDefinition>(path);
            if (a == null)
            {
                a = ScriptableObject.CreateInstance<ArtifactDefinition>();
                a.SetIdForTooling(id);
                AssetDatabase.CreateAsset(a, path);
                log.AppendLine("created " + path);
            }
            a.displayName = display;
            a.category = ItemCategory.Artifact;
            a.unidentifiedName = "Unidentified fragment";
            a.researchedDescription = desc;
            a.fragmentOf = group;
            a.rarity = ArtifactRarity.Uncommon;
            a.historicalSignificance = 0.55f;
            a.technologicalSignificance = 0.4f;
            EditorUtility.SetDirty(a);
            return a;
        }

        static void MakeSite(string id, string display, string bodyId, string scene, Vector3 pos, Vector3 hint, float radius, float depth, int seed, string gateFact, DigSiteStyle style, string[] artifactIds, StringBuilder log)
        {
            string path = SiteFolder + "/Site_" + id.Replace('.', '_') + ".asset";
            var s = AssetDatabase.LoadAssetAtPath<ArchaeologicalSiteDefinition>(path);
            if (s == null)
            {
                s = ScriptableObject.CreateInstance<ArchaeologicalSiteDefinition>();
                s.SetIdForTooling(id);
                AssetDatabase.CreateAsset(s, path);
                log.AppendLine("created " + path);
            }
            s.displayName = display;
            s.bodyId = bodyId;
            s.sceneName = scene;
            s.position = pos;
            s.radius = radius;
            s.depth = depth;
            s.seed = seed;
            s.gateFact = gateFact ?? "";
            s.landingHint = hint;
            s.hasLandingHint = true;
            s.style = style;
            s.orbitalPassesNeeded = 1;
            s.signalStrength = 0.7f;
            s.artifacts = new List<SiteArtifactSpawn>();
            if (artifactIds != null)
            {
                int i = 0;
                foreach (var aid in artifactIds)
                {
                    if (string.IsNullOrEmpty(aid)) continue;
                    s.artifacts.Add(new SiteArtifactSpawn { artifactId = aid, cell = new Vector3Int(6 + i * 3, 2, 8 + i), footprint = 1 });
                    i++;
                }
            }
            EditorUtility.SetDirty(s);
        }

        static void EnsureBeltProfile(StringBuilder log)
        {
            var p = AssetDatabase.LoadAssetAtPath<BeltFieldProfile>(BeltProfilePath);
            if (p == null)
            {
                p = ScriptableObject.CreateInstance<BeltFieldProfile>();
                AssetDatabase.CreateAsset(p, BeltProfilePath);
                log.AppendLine("created " + BeltProfilePath);
            }
            p.denseBodyIds = new[] { "body.sol.asteroid_belt" };
            p.sparseBodyIds = new[] { "body.sol.ceres", "body.sol.vesta", "body.sol.psyche" };
            p.innerRadius = 80f;
            p.outerRadius = 420f;
            p.sparseScale = 0.45f;
            p.tumbleDegPerSec = 4f;
            p.cap = 500;
            var lods = new List<BeltFieldProfile.Lod>();
            AddLod(lods, "P_Asteroid_01_High", 8, new Vector2(14f, 28f), true);
            AddLod(lods, "P_Asteroid_01_Medium", 40, new Vector2(8f, 18f), true);
            AddLod(lods, "P_Asteroid_01_Low", 120, new Vector2(4f, 10f), false);
            AddLod(lods, "P_Asteroid_01_Small", 200, new Vector2(1.5f, 5f), false);
            p.lods = lods.ToArray();
            EditorUtility.SetDirty(p);
            log.AppendLine("belt profile lods=" + lods.Count);
        }

        static void AddLod(List<BeltFieldProfile.Lod> lods, string prefab, int count, Vector2 scale, bool shadows)
        {
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(AsteroidFolder + "/" + prefab + ".prefab");
            if (go == null) return;
            var mf = go.GetComponentInChildren<MeshFilter>();
            var mr = go.GetComponentInChildren<MeshRenderer>();
            if (mf == null || mf.sharedMesh == null || mr == null || mr.sharedMaterial == null) return;
            lods.Add(new BeltFieldProfile.Lod { mesh = mf.sharedMesh, material = mr.sharedMaterial, count = count, scale = scale, shadows = shadows });
        }

        static void AssignOrbitSkies(StringBuilder log)
        {
            // Belt stays orbit-only; give it a deep-space sky so arrival isn't a blank wrap.
            var belt = FindBodyAsset("body.sol.asteroid_belt");
            if (belt != null)
            {
                belt.orbitSkybox = FindSky("Sky_DeepSpace");
                EditorUtility.SetDirty(belt);
            }
            foreach (var name in new[] { "jupiter", "saturn", "uranus", "neptune" })
            {
                var b = FindBodyAsset("body.sol." + name);
                if (b == null || b.orbitSkybox != null) continue;
                b.orbitSkybox = FindSky(name == "jupiter" || name == "saturn" ? "Sky_NebulaGold" : "Sky_IcyOrbit");
                EditorUtility.SetDirty(b);
                log.AppendLine(b.Id + " orbit sky assigned");
            }
        }

        static string BakeOne(BodySpec spec, StringBuilder log)
        {
            var body = FindBodyAsset(spec.id);
            if (body == null) { log.AppendLine(spec.id + ": no body asset"); return "failed"; }
            string scenePath = ScenesFolder + "/" + spec.scene + ".unity";
            string terrainPath = TerrainFolder + "/" + spec.scene + "_Terrain.asset";
            if (File.Exists(scenePath))
            {
                body = ReloadBody(spec.id);
                if (body != null && body.sceneName != spec.scene)
                {
                    body.sceneName = spec.scene;
                    EditorUtility.SetDirty(body);
                    AssetDatabase.SaveAssetIfDirty(body);
                }
                log.AppendLine(spec.display + ": " + scenePath + " exists, left alone");
                return "skipped";
            }
            foreach (var name in ProtectedScenes)
                if (spec.scene == name || scenePath.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                { log.AppendLine("refusing to write protected scene " + name); return "failed"; }
            if (IsOpen(scenePath)) { log.AppendLine(spec.display + ": destination is open, skipped"); return "failed"; }

            var rec = new ProceduralPlanetRecipe
            {
                bodyId = spec.id,
                seed = spec.seed,
                type = spec.type,
                relief = spec.relief,
                frequency = spec.freq,
                low = spec.tint * 0.7f,
                high = spec.tint,
                rock = spec.tint * 0.5f,
                noiseOffset = new Vector2((spec.seed % 1000) * 0.017f, (spec.seed / 13) * 0.013f),
            };
            rec.pads.Add(new Vector3(0f, -40f, 24f));
            // Flatten every landing hint / cache on this body.
            foreach (var guid in AssetDatabase.FindAssets("t:ArchaeologicalSiteDefinition", new[] { SiteFolder }))
            {
                var site = AssetDatabase.LoadAssetAtPath<ArchaeologicalSiteDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                if (site == null || site.bodyId != spec.id) continue;
                rec.pads.Add(new Vector3(site.position.x, site.position.z, 16f));
                if (site.hasLandingHint) rec.pads.Add(new Vector3(site.landingHint.x, site.landingHint.z, 18f));
            }

            var previous = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                SceneManager.SetActiveScene(scene);
                var env = body.environment;
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = env != null ? env.ambientColor : new Color(0.16f, 0.15f, 0.15f);
                if (env != null && env.fog) { RenderSettings.fog = true; RenderSettings.fogColor = env.fogColor; RenderSettings.fogMode = FogMode.Exponential; RenderSettings.fogDensity = env.fogDensity; }
                if (env != null && env.skybox != null) RenderSettings.skybox = env.skybox;

                var data = ProceduralSurface.CreateTerrainData(rec, cutHoles: false);
                data.name = spec.scene + "_Terrain";
                AssetDatabase.CreateAsset(data, terrainPath);
                XenoarchPlanetBake.PersistBakedLayers(data, terrainPath);

                float half = ProceduralGalaxy.TerrainSize * 0.5f;
                var go = Terrain.CreateTerrainGameObject(data);
                go.name = spec.scene + "_Terrain";
                go.transform.position = new Vector3(-half, 0f, -half);
                var terrain = go.GetComponent<Terrain>();
                var mat = AssetDatabase.LoadAssetAtPath<Material>(TerrainLit);
                if (mat != null) terrain.materialTemplate = mat;
                terrain.drawInstanced = true; terrain.heightmapPixelError = 4f; terrain.basemapDistance = 400f;
                terrain.Flush();

                var sun = new GameObject("Sun", typeof(Light));
                sun.transform.rotation = Quaternion.Euler(spec.id.Contains("pluto") || spec.id.Contains("triton") ? 18f : 42f, -35f, 0f);
                var light = sun.GetComponent<Light>();
                light.type = LightType.Directional;
                light.color = spec.type == ProceduralPlanetType.Ice ? new Color(0.85f, 0.9f, 1f) : (spec.id.Contains("titan") ? new Color(1f, 0.75f, 0.4f) : new Color(1f, 0.95f, 0.88f));
                light.intensity = spec.id.Contains("pluto") || spec.id.Contains("triton") || spec.id.Contains("enceladus") ? 0.55f : 1.15f;
                light.shadows = LightShadows.Soft;
                RenderSettings.sun = light;

                float hy = rec.Height(0f, -40f);
                var spawnPos = new Vector3(0f, hy + 0.1f, -40f);
                var sp = new GameObject("Spawn_Default");
                sp.transform.position = spawnPos;
                sp.AddComponent<PlayerSpawnPoint>();
                XenoarchPlanetBake.PlaceLandingZone("", "LandingZone_Base", new Vector3(0f, hy, -40f), Vector3.forward);
                body.baseLanding = new Vector3(0f, hy, -40f);
                body.hasBaseLanding = true;

                foreach (var guid in AssetDatabase.FindAssets("t:ArchaeologicalSiteDefinition", new[] { SiteFolder }))
                {
                    var site = AssetDatabase.LoadAssetAtPath<ArchaeologicalSiteDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                    if (site == null || site.bodyId != spec.id || !site.hasLandingHint) continue;
                    var p = site.landingHint;
                    p.y = rec.Height(p.x, p.z);
                    site.landingHint = p;
                    site.sceneName = spec.scene;
                    EditorUtility.SetDirty(site);
                    var look = site.position - p; look.y = 0f;
                    XenoarchPlanetBake.PlaceLandingZone(site.Id, "LandingZone_" + site.Id.Replace('.', '_'), p, look.sqrMagnitude > 0.01f ? look.normalized : Vector3.forward);
                }

                EditorSceneManager.SaveScene(scene, scenePath);
                SceneManager.SetActiveScene(scene);
                bool digger = XenoarchPlanetBake.TrySetupDigger(scene, log);
                EditorSceneManager.SaveScene(scene, scenePath);
                body = ReloadBody(spec.id);
                if (body != null)
                {
                    body.sceneName = spec.scene;
                    EditorUtility.SetDirty(body);
                    AssetDatabase.SaveAssetIfDirty(body);
                }
                else log.AppendLine(spec.display + ": body asset vanished after save, sceneName not set");
                log.AppendLine(spec.display + ": wrote " + scenePath + " (Digger " + (digger ? "yes" : "pending") + ")");
                return "made";
            }
            finally
            {
                if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous);
                if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
            }
        }

        static CelestialBodyDefinition ReloadBody(string id)
        {
            // Scene saves and terrain imports can unload ScriptableObject handles; always reload by path.
            return FindBodyAsset(id);
        }

        static bool IsOpen(string scenePath)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                if (!string.IsNullOrEmpty(s.path) && string.Equals(s.path, scenePath, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        static void RegisterBuildSettings(StringBuilder log)
        {
            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            bool changed = false;
            foreach (var spec in Landables)
            {
                string path = ScenesFolder + "/" + spec.scene + ".unity";
                if (!File.Exists(path)) continue;
                bool found = false;
                foreach (var s in list) if (s.path == path) { found = true; break; }
                if (found) continue;
                list.Add(new EditorBuildSettingsScene(path, true));
                changed = true;
                log.AppendLine("Build Settings: added " + path);
            }
            if (changed) EditorBuildSettings.scenes = list.ToArray();
        }
    }
}

