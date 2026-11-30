using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Wave 1 terrain rebake (Europa, Io, Miranda, Enceladus) and edit-mode overview screenshots.
    /// Reuses <see cref="XenoarchPlanetBake"/> terrain write / Digger sync / version repair. Never opens or saves
    /// Ship_Starter, never moves placed objects except the existing landing/spawn Y snap inside RebakeExisting.
    /// Trigger commands (Temp/xenoarch_planet_bake.trig): "wave1", "shots".
    /// </summary>
    public static class XenoarchWave1Bake
    {
        public const string ShotFolder = "Temp/wave1_shots";
        public static readonly string[] BodyIds =
        {
            "body.sol.europa", "body.sol.io", "body.sol.miranda", "body.sol.enceladus",
        };

        [MenuItem("Xenoarch/Planets/Wave 1/Rebake Europa Io Miranda Enceladus", priority = 86)]
        public static void MenuRebake() => Rebake();

        [MenuItem("Xenoarch/Planets/Wave 1/Capture Overview Shots", priority = 87)]
        public static void MenuShots() => CaptureShots();

        public static void Rebake()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Log("exit Play Mode first");
                return;
            }
            var log = new StringBuilder();
            int n = 0, failed = 0;
            foreach (var id in BodyIds)
            {
                try
                {
                    if (RebakeOne(id, log)) n++;
                    else failed++;
                }
                catch (Exception e)
                {
                    failed++;
                    log.AppendLine(id + ": EXCEPTION " + e.GetType().Name + ": " + e.Message);
                    Debug.LogWarning("[Xenoarch] Wave 1 rebake failed for " + id + ": " + e);
                }
            }
            Log($"wave 1 rebake finished ({n} ok, {failed} failed).\n{log}");
        }

        public static bool RebakeOne(string bodyId, StringBuilder log)
        {
            var config = AssetDatabase.LoadAssetAtPath<XenoarchConfig>(XenoarchSetup.ConfigPath);
            if (config == null || config.galaxy == null) { log.AppendLine(bodyId + ": no galaxy"); return false; }
            var body = config.galaxy.FindBody(bodyId);
            if (body == null || string.IsNullOrEmpty(body.sceneName)) { log.AppendLine(bodyId + ": no body/scene"); return false; }
            string scenePath = "Assets/_Project/Scenes/Sol/" + body.sceneName + ".unity";
            if (!File.Exists(scenePath))
            {
                scenePath = "Assets/_Project/Scenes/" + body.sceneName + ".unity";
                if (!File.Exists(scenePath)) { log.AppendLine(body.displayName + ": scene missing"); return false; }
            }
            var rec = BuildRecipe(body);
            if (rec == null) { log.AppendLine(body.displayName + ": no recipe"); return false; }
            return XenoarchPlanetBake.RebakeExisting(body, scenePath, rec, log);
        }

        public static ProceduralPlanetRecipe BuildRecipe(CelestialBodyDefinition body)
        {
            if (body == null) return null;
            var type = TypeOf(body.Id);
            var rec = new ProceduralPlanetRecipe
            {
                bodyId = body.Id,
                seed = body.seed,
                type = type,
                relief = 45f,
                frequency = 0.003f,
                low = body.mapColor * 0.7f,
                high = body.mapColor,
                rock = body.mapColor * 0.5f,
                noiseOffset = new Vector2((body.seed % 1000) * 0.017f, (body.seed / 13) * 0.013f),
            };
            var profile = PlanetHeightCatalog.For(body.Id);
            if (profile != null)
            {
                rec.relief = profile.relief;
                rec.frequency = profile.frequency;
                rec.noiseOffset = profile.noiseOffset;
            }
            rec.pads.Add(new Vector3(0f, -40f, 24f));
            foreach (var guid in AssetDatabase.FindAssets("t:ArchaeologicalSiteDefinition", new[] { "Assets/_Project/Data/Galaxy/Sites" }))
            {
                var site = AssetDatabase.LoadAssetAtPath<ArchaeologicalSiteDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                if (site == null || site.bodyId != body.Id) continue;
                rec.pads.Add(new Vector3(site.position.x, site.position.z, 16f));
                if (site.hasLandingHint) rec.pads.Add(new Vector3(site.landingHint.x, site.landingHint.z, 18f));
            }
            return rec;
        }

        static ProceduralPlanetType TypeOf(string bodyId)
        {
            if (bodyId == "body.sol.io" || bodyId == "body.sol.venus") return ProceduralPlanetType.Volcanic;
            if (bodyId == "body.sol.mercury" || bodyId == "body.sol.vesta" || bodyId == "body.sol.psyche") return ProceduralPlanetType.Barren;
            return ProceduralPlanetType.Ice;
        }

        public static void CaptureShots() => CaptureShots(null);

        public static void CaptureShots(string onlyId)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Log("exit Play Mode first");
                return;
            }
            var log = new StringBuilder();
            Directory.CreateDirectory(ShotFolder);
            var config = AssetDatabase.LoadAssetAtPath<XenoarchConfig>(XenoarchSetup.ConfigPath);
            int n = 0;
            foreach (var id in BodyIds)
            {
                if (!string.IsNullOrEmpty(onlyId)
                    && !id.Equals(onlyId, StringComparison.OrdinalIgnoreCase)
                    && !id.EndsWith("." + onlyId, StringComparison.OrdinalIgnoreCase)
                    && (id.IndexOf(onlyId, StringComparison.OrdinalIgnoreCase) < 0))
                    continue;
                var body = config != null && config.galaxy != null ? config.galaxy.FindBody(id) : null;
                if (body == null || string.IsNullOrEmpty(body.sceneName)) { log.AppendLine(id + ": no body"); continue; }
                string scenePath = "Assets/_Project/Scenes/Sol/" + body.sceneName + ".unity";
                if (!File.Exists(scenePath)) scenePath = "Assets/_Project/Scenes/" + body.sceneName + ".unity";
                if (!File.Exists(scenePath)) { log.AppendLine(body.displayName + ": scene missing"); continue; }
                if (XenoarchPlanetBake.IsOpenUserScene(scenePath)) { log.AppendLine(body.displayName + ": scene is the open user scene, skipped"); continue; }
                var existing = SceneManager.GetSceneByPath(scenePath);
                bool wasLoaded = existing.IsValid() && existing.isLoaded;
                var scene = wasLoaded ? existing : EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                try
                {
                    Terrain terrain = null;
                    foreach (var r in scene.GetRootGameObjects()) { terrain = r.GetComponentInChildren<Terrain>(true); if (terrain != null) break; }
                    if (terrain == null) { log.AppendLine(body.displayName + ": no terrain"); continue; }
                    string file = Path.Combine(ShotFolder, body.sceneName + ".png");
                    if (RenderOverview(terrain, file)) { n++; log.AppendLine(body.displayName + ": " + file); }
                    else log.AppendLine(body.displayName + ": capture failed");
                }
                finally
                {
                    if (!wasLoaded && scene.IsValid() && scene.isLoaded)
                        EditorSceneManager.CloseScene(scene, true);
                }
            }
            Log($"wave 1 shots: {n} written under {ShotFolder}.\n{log}");
        }

        static bool RenderOverview(Terrain terrain, string path)
        {
            var td = terrain.terrainData;
            if (td == null) return false;
            var pos = terrain.transform.position;
            var size = td.size;
            var look = pos + new Vector3(size.x * 0.5f, size.y * 0.15f, size.z * 0.55f);
            var camPos = pos + new Vector3(size.x * 0.12f, Mathf.Max(180f, size.y * 2.4f), size.z * -0.08f);
            var go = new GameObject("_Wave1ShotCam") { hideFlags = HideFlags.HideAndDontSave };
            var cam = go.AddComponent<Camera>();
            cam.orthographic = false;
            cam.fieldOfView = 50f;
            cam.nearClipPlane = 1f;
            cam.farClipPlane = 4000f;
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.allowHDR = false;
            cam.transform.position = camPos;
            cam.transform.LookAt(look, Vector3.up);
            int w = 1920, h = 1080;
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;
            cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            cam.targetTexture = null;
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            UnityEngine.Object.DestroyImmediate(rt);
            UnityEngine.Object.DestroyImmediate(go);
            return File.Exists(path);
        }

        static void Log(string s)
        {
            Debug.Log("[Xenoarch] Wave 1: " + s);
            try
            {
                Directory.CreateDirectory("Logs");
                File.AppendAllText(XenoarchPlanetBake.LogFile, $"{DateTime.Now:HH:mm:ss} wave1 {s}\n");
            }
            catch { /* tooling only */ }
        }
    }
}
