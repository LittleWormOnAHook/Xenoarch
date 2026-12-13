#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Text;
using DMI.Xenoarch.Artifacts;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Shader check (must pass on 6000.4 / URP 17.4 before anything else), then Tony's Moon body, height profile,
    /// seeded-site assets, template surface scene with an edit-time Digger terrain, and a Build Settings entry.
    /// Trigger: Temp/xenoarch_tonys_moon.trig (log: Logs/xenoarch_tonys_moon.txt).
    /// Does not save or close the currently open user scene. Does not modify Assets/Plugins/CW.
    /// </summary>
    [InitializeOnLoad]
    public static class XenoarchTonysMoonSetup
    {
        public const string Trigger = "Temp/xenoarch_tonys_moon.trig";
        public const string LogFile = "Logs/xenoarch_tonys_moon.txt";

        static XenoarchTonysMoonSetup() => EditorApplication.delayCall += Tick;

        static void Tick()
        {
            EditorApplication.delayCall += Tick;
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (!File.Exists(Trigger)) return;
            File.Delete(Trigger);
            Run();
        }

        [MenuItem("Tools/Xenoarch/Tony's Moon/Setup (shaders, body, template scene)")]
        public static void MenuRun() => Run();

        [MenuItem("Tools/Xenoarch/Tony's Moon/Shader check only")]
        public static void MenuShaders()
        {
            var log = new StringBuilder();
            bool ok = CheckShaders(log);
            Flush(log, ok);
        }

        public static void Run()
        {
            var log = new StringBuilder();
            log.AppendLine("Tony's Moon setup " + System.DateTime.Now.ToString("o"));
            bool shaders = CheckShaders(log);
            if (!shaders)
            {
                log.AppendLine("STOP: Planet Forge / SGT Landscape shaders did not compile cleanly on this Editor. No body, sites or scene were created.");
                Flush(log, false);
                return;
            }
            try
            {
                var body = EnsureBody(log);
                var height = EnsureHeight(log);
                EnsureSites(log);
                EnsureScene(log);
                log.AppendLine("OK");
                Flush(log, true);
            }
            catch (System.Exception e)
            {
                log.AppendLine("FAIL: " + e);
                Flush(log, false);
            }
        }

        static bool CheckShaders(StringBuilder log)
        {
            log.AppendLine("=== Shader check (Unity " + Application.unityVersion + ", " + UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline + ") ===");
            var folders = new[]
            {
                "Assets/Plugins/CW/Planet Forge",
                "Assets/Plugins/CW/SpaceGraphicsToolkit/Features/Landscape"
            };
            var guids = new List<string>();
            foreach (var f in folders)
            {
                if (!AssetDatabase.IsValidFolder(f)) { log.AppendLine("MISSING folder: " + f); continue; }
                guids.AddRange(AssetDatabase.FindAssets("t:Shader", new[] { f }));
            }
            int checkedN = 0, failed = 0, unsupported = 0;
            var seen = new HashSet<string>();
            foreach (var guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !seen.Add(path)) continue;
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                if (shader == null) { log.AppendLine("LOAD FAIL: " + path); failed++; continue; }
                checkedN++;
                if (!shader.isSupported)
                {
                    unsupported++;
                    log.AppendLine("UNSUPPORTED: " + shader.name + "  (" + path + ")");
                }
                var msgs = ShaderUtil.GetShaderMessages(shader);
                int err = 0;
                if (msgs != null)
                {
                    foreach (var m in msgs)
                    {
                        if (m.severity.ToString().IndexOf("Error", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                        err++;
                        log.AppendLine("ERROR " + shader.name + " : " + m.message + " (" + path + ":" + m.line + ")");
                    }
                }
                if (err == 0 && shader.isSupported) log.AppendLine("OK  " + shader.name + "  (" + path + ")");
                else if (err > 0) failed++;
            }
            log.AppendLine("Checked " + checkedN + " shaders, " + failed + " with errors, " + unsupported + " unsupported.");
            // A single unsupported optional variant is not enough to stop, but any compile error is.
            return failed == 0 && checkedN > 0;
        }

        static CelestialBodyDefinition EnsureBody(StringBuilder log)
        {
            const string folder = "Assets/_Project/Data/Galaxy/Sol";
            const string path = folder + "/Body_tonys_moon.asset";
            EnsureFolder(folder);
            var body = AssetDatabase.LoadAssetAtPath<CelestialBodyDefinition>(path);
            if (body == null)
            {
                body = ScriptableObject.CreateInstance<CelestialBodyDefinition>();
                AssetDatabase.CreateAsset(body, path);
            }
            body.SetIdForTooling(TonysMoonIds.BodyId);
            body.displayName = TonysMoonIds.DisplayName;
            body.kind = CelestialKind.Moon;
            body.parentId = "";
            body.orbitAU = (float)TonysMoonIds.OrbitAU;
            body.orbitPeriodDays = TonysMoonIds.OrbitPeriodDays;
            body.radiusKm = TonysMoonIds.RadiusKm;
            body.rotationPeriodHours = TonysMoonIds.RotationHours;
            body.gravityG = TonysMoonIds.GravityG;
            body.sceneName = TonysMoonIds.SceneName;
            body.arrivalSpawnId = "default";
            body.discoveredByDefault = true;
            body.archaeologicalPotential = 0.55f;
            body.seed = TonysMoonIds.BodySeed;
            body.mapColor = new Color(0.72f, 0.62f, 0.52f, 1f);
            body.description = "A small airless moon in the outer asteroid belt. Fly it, land anywhere, and dig on the patch that loads under the ship.";
            body.hasBaseLanding = false;
            body.environment = AssetDatabase.LoadAssetAtPath<EnvironmentProfile>("Assets/_Project/Data/Galaxy/Sol/Body_ceres.asset") == null
                ? null
                : AssetDatabase.LoadAssetAtPath<CelestialBodyDefinition>("Assets/_Project/Data/Galaxy/Sol/Body_ceres.asset")?.environment;
            var ceres = AssetDatabase.LoadAssetAtPath<CelestialBodyDefinition>("Assets/_Project/Data/Galaxy/Sol/Body_ceres.asset");
            if (ceres != null) body.environment = ceres.environment;
            // Airless moon: the deep-space Milky Way (same material as SpaceCameraRig), never a painted planet orbit sky.
            var cfg = AssetDatabase.LoadAssetAtPath<XenoarchConfig>("Assets/_Project/Resources/XenoarchConfig.asset");
            body.orbitSkybox = cfg != null ? cfg.defaultSpaceSkybox : null;
            EditorUtility.SetDirty(body);

            var sol = AssetDatabase.LoadAssetAtPath<StarSystemDefinition>("Assets/_Project/Data/Galaxy/System_Sol.asset");
            if (sol != null)
            {
                if (sol.bodies == null) sol.bodies = new List<CelestialBodyDefinition>();
                if (!sol.bodies.Contains(body))
                {
                    // Insert after Psyche (2.92 AU) so the asset list roughly follows orbit order; rank is computed from orbitAU at runtime.
                    int at = sol.bodies.FindIndex(b => b != null && b.Id == "body.sol.psyche");
                    if (at >= 0 && at + 1 <= sol.bodies.Count) sol.bodies.Insert(at + 1, body);
                    else sol.bodies.Add(body);
                    EditorUtility.SetDirty(sol);
                    log.AppendLine("Added " + TonysMoonIds.BodyId + " to System_Sol at " + TonysMoonIds.OrbitAU + " AU.");
                }
                else log.AppendLine("System_Sol already lists " + TonysMoonIds.BodyId + ".");
            }
            else log.AppendLine("WARN: System_Sol.asset not found.");
            return body;
        }

        static PlanetHeightProfile EnsureHeight(StringBuilder log)
        {
            const string folder = "Assets/_Project/Data/Terrain/HeightProfiles";
            const string path = folder + "/Height_sol_tonys_moon.asset";
            EnsureFolder(folder);
            var p = AssetDatabase.LoadAssetAtPath<PlanetHeightProfile>(path);
            if (p == null)
            {
                p = ScriptableObject.CreateInstance<PlanetHeightProfile>();
                AssetDatabase.CreateAsset(p, path);
            }
            p.bodyId = TonysMoonIds.BodyId;
            p.description = "Cratered rocky highland, modest relief. Reused shape kind (no new packages).";
            p.shape = HeightShapeKind.HeavyCraters;
            p.heightmapResolution = TonysMoonIds.HeightmapResolution;
            p.relief = 48f;
            p.frequency = 0.0028f;
            p.octaves = 5;
            p.persistence = 0.48f;
            p.lacunarity = 2.07f;
            p.ridgeWeight = 0.25f;
            p.warp = 0.2f;
            p.craterDensity = 0.72f;
            p.rimHeight = 10f;
            p.flattenRadius = TonysMoonIds.FlattenRadius;
            p.flattenFalloff = 2.2f;
            p.seedOffset = 19;
            EditorUtility.SetDirty(p);

            var cat = AssetDatabase.LoadAssetAtPath<PlanetHeightCatalog>(XenoarchHeightProfiles.CatalogPath);
            if (cat != null)
            {
                if (cat.profiles == null) cat.profiles = new List<PlanetHeightProfile>();
                if (!cat.profiles.Contains(p)) { cat.profiles.Add(p); EditorUtility.SetDirty(cat); }
                log.AppendLine("Height profile registered: " + path);
            }
            else log.AppendLine("WARN: PlanetHeightCatalog not found at " + XenoarchHeightProfiles.CatalogPath);
            return p;
        }

        static void EnsureSites(StringBuilder log)
        {
            const string folder = "Assets/_Project/Data/Galaxy/Sites";
            EnsureFolder(folder);
            var style = FindStyle();
            var digArt = EnsureArtifact(folder, "Artifact_tonys_moon_tablet.asset", "artifact.sol.tonys_moon.tablet",
                "Belt Tablet", "A pitted alloy tablet recovered from Ceti Beta Moon.", log);
            var cacheArt = EnsureArtifact(folder, "Artifact_tonys_moon_seal.asset", "artifact.sol.tonys_moon.seal",
                "Belt Seal", "A small stamped seal from a cache on Ceti Beta Moon.", log);

            var dig = EnsureSite(folder, "Site_site_sol_tonys_moon_dig.asset", TonysMoonIds.DigSiteId, TonysMoonIds.DigDisplayName,
                false, 4f, 1.6f, 2, style, digArt, new Vector3Int(6, 2, 8), log);
            var cache = EnsureSite(folder, "Site_site_sol_tonys_moon_cache.asset", TonysMoonIds.CacheSiteId, TonysMoonIds.CacheDisplayName,
                true, 3f, 1.2f, 1, style, cacheArt, new Vector3Int(5, 2, 6), log);

            var reg = AssetDatabase.LoadAssetAtPath<SiteRegistry>("Assets/_Project/Data/Galaxy/Sites/SiteRegistry.asset");
            if (reg != null)
            {
                // DefinitionRegistry typically has an 'entries' list.
                var list = new List<ArchaeologicalSiteDefinition>(reg.Entries ?? System.Array.Empty<ArchaeologicalSiteDefinition>());
                bool dirty = false;
                void Add(ArchaeologicalSiteDefinition s)
                {
                    if (s != null && !list.Contains(s)) { list.Add(s); dirty = true; }
                }
                Add(dig); Add(cache);
                if (dirty) { reg.SetEntries(list); EditorUtility.SetDirty(reg); log.AppendLine("SiteRegistry updated."); }
                else log.AppendLine("SiteRegistry already lists Tony's Moon sites.");
            }
            AssetDatabase.SaveAssets();
        }

        static ArchaeologicalSiteDefinition EnsureSite(string folder, string file, string id, string name,
            bool cache, float radius, float depth, int difficulty, DigSiteStyleRef style,
            ArtifactDefinition art, Vector3Int cell, StringBuilder log)
        {
            string path = folder + "/" + file;
            var s = AssetDatabase.LoadAssetAtPath<ArchaeologicalSiteDefinition>(path);
            if (s == null)
            {
                s = ScriptableObject.CreateInstance<ArchaeologicalSiteDefinition>();
                AssetDatabase.CreateAsset(s, path);
            }
            s.SetIdForTooling(id);
            s.displayName = name;
            s.bodyId = TonysMoonIds.BodyId;
            s.sceneName = TonysMoonIds.SceneName;
            s.radius = radius;
            s.depth = depth;
            s.difficulty = difficulty;
            s.orbitalPassesNeeded = 1;
            s.signalStrength = cache ? 0.55f : 0.75f;
            s.seed = TonysMoonIds.BodySeed;
            s.cellSize = 0.25f;
            s.isSurveyCache = cache;
            s.hasSurfaceCoord = true; // lat/lon overwritten from worldSeed at runtime
            s.description = cache
                ? "A small cache on Ceti Beta Moon. Its map position is rolled from the per-save world seed."
                : "The main dig on Ceti Beta Moon. Its map position is rolled from the per-save world seed.";
            if (style.style != null) s.style = style.style;
            if (art != null)
            {
                if (s.artifacts == null) s.artifacts = new List<SiteArtifactSpawn>();
                if (s.artifacts.Count == 0)
                    s.artifacts.Add(new SiteArtifactSpawn { artifactId = art.Id, cell = cell, footprint = 1 });
                else
                {
                    s.artifacts[0].artifactId = art.Id;
                    s.artifacts[0].cell = cell;
                }
            }
            EditorUtility.SetDirty(s);
            log.AppendLine("Site " + id + " (" + name + ")");
            return s;
        }

        struct DigSiteStyleRef { public DMI.Xenoarch.Excavation.DigSiteStyle style; }

        static DigSiteStyleRef FindStyle()
        {
            var ceres = AssetDatabase.LoadAssetAtPath<ArchaeologicalSiteDefinition>("Assets/_Project/Data/Galaxy/Sites/Site_site_sol_ceres_cache.asset");
            return new DigSiteStyleRef { style = ceres != null ? ceres.style : null };
        }

        static ArtifactDefinition EnsureArtifact(string folder, string file, string id, string name, string desc, StringBuilder log)
        {
            // Keep artifacts next to other site data; also try the standard Artifacts folder if we later relocate.
            string artFolder = "Assets/_Project/Data/Artifacts";
            if (!AssetDatabase.IsValidFolder(artFolder)) artFolder = folder;
            EnsureFolder(artFolder);
            string path = artFolder + "/" + file;
            var a = AssetDatabase.LoadAssetAtPath<ArtifactDefinition>(path);
            if (a == null)
            {
                a = ScriptableObject.CreateInstance<ArtifactDefinition>();
                AssetDatabase.CreateAsset(a, path);
            }
            a.SetIdForTooling(id);
            a.displayName = name;
            a.unidentifiedName = "Unidentified object";
            a.researchedDescription = desc;
            a.description = desc;
            a.rarity = ArtifactRarity.Common;
            a.material = "Pitted alloy";
            a.ageEstimate = "Unknown";
            a.fragility = 0.4f;
            a.size = 0.18f;
            EditorUtility.SetDirty(a);
            TryRegisterItem(a, log);
            log.AppendLine("Artifact " + id);
            return a;
        }

        static void TryRegisterItem(ArtifactDefinition a, StringBuilder log)
        {
            foreach (var guid in AssetDatabase.FindAssets("t:ItemRegistry"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var reg = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
                if (reg == null) continue;
                var field = reg.GetType().GetField("entries") ?? reg.GetType().GetField("items");
                if (field == null) continue;
                var list = field.GetValue(reg) as System.Collections.IList;
                if (list == null) continue;
                bool has = false;
                foreach (var x in list) if (ReferenceEquals(x, a)) { has = true; break; }
                if (!has) { list.Add(a); EditorUtility.SetDirty(reg); log.AppendLine("Registered artifact on " + path); }
                return;
            }
        }

        static void EnsureScene(StringBuilder log)
        {
            string path = TonysMoonIds.ScenePath;
            EnsureFolder(Path.GetDirectoryName(path).Replace("\\", "/"));

            var open = EditorSceneManager.GetActiveScene();
            bool alreadyOpen = false;
            Scene scene;
            for (int i = 0; i < EditorSceneManager.sceneCount; i++)
            {
                var sc = EditorSceneManager.GetSceneAt(i);
                if (sc.path == path || sc.name == TonysMoonIds.SceneName) { scene = sc; alreadyOpen = true; goto Built; }
            }
            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            EditorSceneManager.SetActiveScene(scene);

            var lightGo = new GameObject("Directional Light");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.1f;
            light.color = new Color(1f, 0.95f, 0.88f);
            light.shadows = LightShadows.Soft;
            lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            var data = new TerrainData();
            data.heightmapResolution = TonysMoonIds.HeightmapResolution;
            data.size = new Vector3(TonysMoonIds.TileSize, TonysMoonIds.TerrainHeight, TonysMoonIds.TileSize);
            // A tiny mid-height plateau so the template is walkable even before a runtime rebuild.
            int res = data.heightmapResolution;
            var h = new float[res, res];
            for (int z = 0; z < res; z++)
                for (int x = 0; x < res; x++)
                    h[z, x] = 0.15f;
            data.SetHeights(0, 0, h);
            TryCopyLayer(data);

            string dataPath = "Assets/_Project/Scenes/Planets/TonysMoon_Surface_Terrain.asset";
            AssetDatabase.CreateAsset(data, dataPath);
            var terrainGo = Terrain.CreateTerrainGameObject(data);
            terrainGo.name = "Terrain_TonysMoon_Template";
            var spawn = new GameObject("PlayerSpawn");
            spawn.AddComponent<DMI.Xenoarch.Player.PlayerSpawnPoint>();
            // PlayerSpawnPoint may use a serialized id; name is "default" via arrivalSpawnId convention — set if a field exists.
            var sp = spawn.GetComponent<DMI.Xenoarch.Player.PlayerSpawnPoint>();
            var idField = sp != null ? sp.GetType().GetField("id") : null;
            if (idField != null) idField.SetValue(sp, "default");
            spawn.transform.position = new Vector3(TonysMoonIds.TileSize * 0.5f, TonysMoonIds.TerrainHeight * 0.15f + 2f, TonysMoonIds.TileSize * 0.5f);

            Built:
            if (!alreadyOpen)
            {
                EditorSceneManager.SaveScene(scene, path);
                log.AppendLine("Saved template scene " + path);
                bool digger = XenoarchPlanetBake.TrySetupDigger(scene, log);
                log.AppendLine(digger ? "Digger setup: OK" : "Digger setup: FAILED (the template must have an edit-time Digger terrain).");
                EditorSceneManager.SaveScene(scene, path);
                if (open.IsValid() && open != scene)
                {
                    EditorSceneManager.SetActiveScene(open);
                    EditorSceneManager.CloseScene(scene, true);
                }
            }
            else
            {
                log.AppendLine("Template scene already open; not saving or closing it. Run Digger setup from the menu if needed.");
            }

            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            bool inBuild = false;
            string norm = path.Replace("\\", "/");
            foreach (var e in list) if (e.path == norm) { inBuild = true; break; }
            if (!inBuild)
            {
                list.Add(new EditorBuildSettingsScene(norm, true));
                EditorBuildSettings.scenes = list.ToArray();
                log.AppendLine("Added " + norm + " to EditorBuildSettings. If you use Build Profiles, confirm the scene is also enabled there (profiles are not committed).");
            }
            else log.AppendLine("Already in EditorBuildSettings: " + norm);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        static void TryCopyLayer(TerrainData data)
        {
            foreach (var guid in AssetDatabase.FindAssets("t:TerrainLayer"))
            {
                var p = AssetDatabase.GUIDToAssetPath(guid);
                if (p.IndexOf("Ceres", System.StringComparison.OrdinalIgnoreCase) < 0
                    && p.IndexOf("Vesta", System.StringComparison.OrdinalIgnoreCase) < 0
                    && p.IndexOf("Psyche", System.StringComparison.OrdinalIgnoreCase) < 0
                    && p.IndexOf("regolith", System.StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(p);
                if (layer == null) continue;
                data.terrainLayers = new[] { layer };
                return;
            }
        }

        static void EnsureFolder(string path)
        {
            path = path.Replace("\\", "/");
            if (AssetDatabase.IsValidFolder(path)) return;
            var parts = path.Split('/');
            string cur = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = cur + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(cur, parts[i]);
                cur = next;
            }
        }

        static void Flush(StringBuilder log, bool ok)
        {
            Directory.CreateDirectory("Logs");
            File.WriteAllText(LogFile, (ok ? "RESULT=OK\n" : "RESULT=FAIL\n") + log);
            Debug.Log("[Xenoarch] Tony's Moon setup " + (ok ? "OK" : "FAIL") + " — see " + LogFile);
        }
    }
}
#endif
