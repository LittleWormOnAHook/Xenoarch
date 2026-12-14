using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using DMI.Xenoarch.Galaxy;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.Studio.EditorTools
{
    /// <summary>A separate design workspace. Its illustrative preview does not modify game worlds.</summary>
    public sealed class PlanetMoonStudioWindow : EditorWindow
    {
        [SerializeField] PlanetCreatorSettings settings = new PlanetCreatorSettings();
        [SerializeField] Vector2 scroll;
        [SerializeField] int systemIndex, bodyIndex, parentIndex;
        [SerializeField] string newSystemName = "", newBodyName = "", stellarClass = "G2V";
        [SerializeField] Vector3 newSystemPosition;
        [SerializeField] float newOrbitAU = 1f;
        [SerializeField] bool addMoon;
        [SerializeField] bool liveProtoMaterial;
        [Serializable] sealed class DraftBody { public string id, name, parentId, orbitParentId; public bool moon; public float orbitAU; public PlanetCreatorSettings settings; }
        [Serializable] sealed class DraftSystem { public string id, name, stellarClass; public Vector3 position; public List<DraftBody> bodies = new List<DraftBody>(); }
        [Serializable] sealed class DraftLibrary { public List<DraftSystem> systems = new List<DraftSystem>(); public List<DraftBody> bodies = new List<DraftBody>(); }
        sealed class SystemEntry { public string id, name; public StarSystemDefinition source; public DraftSystem draft; }
        sealed class BodyEntry { public string id, name; public bool moon; public CelestialBodyDefinition source; public DraftBody draft; }
        DraftLibrary drafts;
        readonly List<SystemEntry> systems = new List<SystemEntry>();
        readonly List<BodyEntry> bodies = new List<BodyEntry>();
        const string DraftPath = "ProjectSettings/XenoarchPlanetStudioDrafts.json";
        Texture2D preview;
        bool dirty = true;

        [MenuItem("Tools/Planet and Moon Studio", priority = 2001)]
        [MenuItem("Xenoarch/Planet and Moon Studio", priority = 1)]
        public static void Open()
        {
            var window = GetWindow<PlanetMoonStudioWindow>();
            window.titleContent = new GUIContent("Planet and Moon Studio");
            window.minSize = new Vector2(650, 460);
            window.Show();
        }

        void OnEnable() { if (settings == null) settings = new PlanetCreatorSettings(); LoadDrafts(); RefreshCatalogue(); dirty = true; }
        void OnFocus() { LoadDrafts(); RefreshCatalogue(); Repaint(); }
        void OnDisable() { if (preview != null) DestroyImmediate(preview); preview = null; }

        void OnGUI()
        {
            EditorGUILayout.LabelField("PLANET AND MOON STUDIO", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Preview is illustrative. Publish drafts to load them in a new game session. Seed, size, orbit and broad terrain type are supported; water, detailed biomes and foliage are not connected yet.", MessageType.Info);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.BeginVertical(GUILayout.MinWidth(300));
            scroll = EditorGUILayout.BeginScrollView(scroll);
            if (EditorApplication.isPlaying)
            {
                liveProtoMaterial = EditorGUILayout.Foldout(liveProtoMaterial, "Live Proto materials and haze", true);
                if (liveProtoMaterial)
                {
                    var live = ProtoB2130.Settings;
                    if (live.geologicalMaterial == null) live.geologicalMaterial = new GeologicalMaterialSettings();
                    var geo = live.geologicalMaterial;
                    EditorGUILayout.HelpBox("Live test controls for Proto; these changes are not saved to the project.", MessageType.Info);
                    geo.sediment = EditorGUILayout.ColorField("Sediment", geo.sediment);
                    geo.scree = EditorGUILayout.ColorField("Scree", geo.scree);
                    geo.bedrock = EditorGUILayout.ColorField("Bedrock", geo.bedrock);
                    geo.screeSlopeDegrees = EditorGUILayout.Slider("Scree slope", geo.screeSlopeDegrees, 0f, 80f);
                    geo.bedrockSlopeDegrees = EditorGUILayout.Slider("Bedrock slope", geo.bedrockSlopeDegrees, 1f, 89f);
                    geo.transitionDegrees = EditorGUILayout.Slider("Slope transition", geo.transitionDegrees, 1f, 30f);
                    geo.strength = EditorGUILayout.Slider("Palette strength", geo.strength, 0f, 1f);
                    geo.regionalVariation = EditorGUILayout.Slider("Regional variation", geo.regionalVariation, 0f, 1f);
                    live.cloudOpacity = EditorGUILayout.Slider("Cloud opacity", live.cloudOpacity, 0f, 1f);
                    live.surfaceFogStrength = EditorGUILayout.Slider("Surface fog", live.surfaceFogStrength, 0f, 1f);
                    EditorGUILayout.Space();
                }
            }
            DrawCatalogue();
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.LabelField("World", EditorStyles.boldLabel);
            settings.seed = EditorGUILayout.IntField("Seed", settings.seed);
            settings.radiusMeters = Mathf.Max(100f, EditorGUILayout.FloatField("Radius (m)", settings.radiusMeters));
            EditorGUILayout.LabelField("Diameter", $"{settings.radiusMeters * 2f / 1000f:0.##} km");
            settings.waterCoverage = EditorGUILayout.Slider("Water coverage", settings.waterCoverage, 0f, 1f);
            settings.continentalness = EditorGUILayout.Slider("Continental scale", settings.continentalness, 0f, 1f);
            settings.maxReliefMeters = Mathf.Max(0f, EditorGUILayout.FloatField("Maximum relief (m)", settings.maxReliefMeters));
            settings.hillReliefMeters = Mathf.Max(0f, EditorGUILayout.FloatField("Hill relief (m)", settings.hillReliefMeters));
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Biome targets", EditorStyles.boldLabel);
            settings.polarIceCoverage = EditorGUILayout.Slider("Polar ice", settings.polarIceCoverage, 0f, 1f);
            settings.desertCoverage = EditorGUILayout.Slider("Desert", settings.desertCoverage, 0f, 1f);
            settings.forestCoverage = EditorGUILayout.Slider("Forest", settings.forestCoverage, 0f, 1f);
            settings.grassCoverage = EditorGUILayout.Slider("Grassland", settings.grassCoverage, 0f, 1f);
            EditorGUILayout.HelpBox("Biome sliders are independent targets, not percentages that must add up to 100%. Relief, size and biome values are design inputs; the preview is illustrative.", MessageType.None);
            if (EditorGUI.EndChangeCheck()) dirty = true;
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Randomize seed")) { settings.seed = Guid.NewGuid().GetHashCode() & int.MaxValue; dirty = true; }
            if (GUILayout.Button("Proto starting values")) { settings = ProtoB2130.Settings.Clone(); dirty = true; }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Save settings...")) SaveSettings();
            if (GUILayout.Button("Load settings...")) LoadSettings();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
            EditorGUILayout.BeginVertical(GUILayout.Width(280));
            EditorGUILayout.LabelField("Concept preview", EditorStyles.boldLabel);
            if (dirty || preview == null) BuildPreview();
            var rect = GUILayoutUtility.GetRect(256, 256, GUILayout.Width(256), GUILayout.Height(256));
            GUI.DrawTexture(rect, preview, ScaleMode.ScaleToFit, true);
            EditorGUILayout.LabelField($"Seed {settings.seed}  |  {settings.radiusMeters * 2f / 1000f:0.##} km across", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("Illustrative globe; actual generated terrain and water are not yet wired to this studio.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
        }

        void LoadDrafts()
        {
            try { drafts = File.Exists(DraftPath) ? JsonUtility.FromJson<DraftLibrary>(File.ReadAllText(DraftPath)) : null; }
            catch (Exception e) { Debug.LogWarning("Planet studio draft catalogue could not be loaded: " + e.Message); }
            if (drafts == null) drafts = new DraftLibrary();
            if (drafts.systems == null) drafts.systems = new List<DraftSystem>();
            if (drafts.bodies == null) drafts.bodies = new List<DraftBody>();
        }

        bool SaveDrafts()
        {
            try { File.WriteAllText(DraftPath, JsonUtility.ToJson(drafts, true)); return true; }
            catch (Exception e) { EditorUtility.DisplayDialog("Could not save draft", e.Message, "OK"); return false; }
        }

        void RefreshCatalogue()
        {
            string oldId = systemIndex >= 0 && systemIndex < systems.Count ? systems[systemIndex].id : null;
            systems.Clear();
            var ids = AssetDatabase.FindAssets("t:GalaxyDefinition");
            var galaxy = ids.Length > 0 ? AssetDatabase.LoadAssetAtPath<GalaxyDefinition>(AssetDatabase.GUIDToAssetPath(ids[0])) : null;
            if (galaxy != null) foreach (var system in galaxy.AllSystems)
                if (system != null && !systems.Any(s => s.id == system.Id)) systems.Add(new SystemEntry { id = system.Id, name = system.displayName, source = system });
            if (!systems.Any(s => s.id == ProtoB2130.SystemId)) systems.Add(new SystemEntry { id = ProtoB2130.SystemId, name = ProtoB2130.SystemDisplayName });
            foreach (var system in drafts.systems) if (system != null) systems.Add(new SystemEntry { id = system.id, name = system.name + " (draft)", draft = system });
            int found = systems.FindIndex(s => s.id == oldId);
            systemIndex = found >= 0 ? found : Mathf.Clamp(systemIndex, 0, Mathf.Max(0, systems.Count - 1));
            RefreshBodies();
        }

        void RefreshBodies()
        {
            bodies.Clear();
            if (systems.Count == 0) return;
            var system = systems[systemIndex];
            if (system.source != null) foreach (var body in system.source.AllBodies)
                if (body != null && (body.kind == CelestialKind.Planet || body.kind == CelestialKind.DwarfPlanet || body.kind == CelestialKind.Moon))
                    bodies.Add(new BodyEntry { id = body.Id, name = body.displayName, moon = body.kind == CelestialKind.Moon, source = body });
            if (system.id == ProtoB2130.SystemId && !bodies.Any(b => b.id == ProtoB2130.BodyId))
                bodies.Add(new BodyEntry { id = ProtoB2130.BodyId, name = ProtoB2130.DisplayName });
            var facts = StarFacts.For(system.id);
            if (facts != null && system.source != null && system.source.BodyCount == 0)
                for (int i = 0; i < facts.planets.Length; i++)
                    bodies.Add(new BodyEntry { id = "body." + system.id.Substring(4) + ".p" + i, name = facts.planets[i].name + " (generated)" });
            foreach (var body in drafts.bodies) if (body != null && body.parentId == system.id)
                bodies.Add(new BodyEntry { id = body.id, name = body.name + " (draft)", moon = body.moon, draft = body });
            bodyIndex = Mathf.Clamp(bodyIndex, 0, Mathf.Max(0, bodies.Count - 1)); parentIndex = 0;
        }

        void LoadBody(BodyEntry body)
        {
            if (body.draft != null && body.draft.settings != null) settings = body.draft.settings.Clone();
            else if (body.id == ProtoB2130.BodyId) settings = ProtoB2130.Settings.Clone();
            else
            {
                settings = new PlanetCreatorSettings { waterCoverage = 0f, polarIceCoverage = 0f, desertCoverage = 0f, forestCoverage = 0f, grassCoverage = 0f };
                if (body.source != null)
                {
                    settings.seed = body.source.seed;
                    if (SphericalBodyProfile.TryCreate(body.source, out var profile)) settings.radiusMeters = profile.radiusMeters;
                }
            }
            dirty = true;
        }

        void DrawCatalogue()
        {
            EditorGUILayout.LabelField("System and body", EditorStyles.boldLabel);
            if (systems.Count == 0) { EditorGUILayout.HelpBox("No galaxy catalogue found.", MessageType.Warning); return; }
            int chosenSystem = EditorGUILayout.Popup("System", systemIndex, systems.Select(s => s.name).ToArray());
            if (chosenSystem != systemIndex) { systemIndex = chosenSystem; bodyIndex = 0; RefreshBodies(); if (bodies.Count > 0) LoadBody(bodies[0]); }
            if (bodies.Count > 0)
            {
                int chosenBody = EditorGUILayout.Popup("Planet / moon", bodyIndex, bodies.Select(b => b.name).ToArray());
                if (chosenBody != bodyIndex) { bodyIndex = chosenBody; LoadBody(bodies[bodyIndex]); }
                EditorGUILayout.HelpBox("Existing bodies show known values where available. Biomes and water are design values, not a reading of the live world.", MessageType.None);
            }
            else EditorGUILayout.LabelField("Planet / moon", "None available in this catalogue");
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Add a body draft", EditorStyles.boldLabel);
            newBodyName = EditorGUILayout.TextField("Name", newBodyName);
            addMoon = EditorGUILayout.Toggle("Moon", addMoon);
            newOrbitAU = Mathf.Max(0.000001f, EditorGUILayout.FloatField(addMoon ? "Distance from planet (AU)" : "Distance from star (AU)", newOrbitAU));
            var parents = bodies.Where(b => !b.moon).ToList();
            if (addMoon && parents.Count > 0) { parentIndex = Mathf.Clamp(parentIndex, 0, parents.Count - 1); parentIndex = EditorGUILayout.Popup("Orbits planet", parentIndex, parents.Select(p => p.name).ToArray()); }
            if (addMoon && parents.Count == 0) EditorGUILayout.HelpBox("Add a planet first to serve as this moon's parent.", MessageType.Info);
            using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(newBodyName) || (addMoon && parents.Count == 0)))
                if (GUILayout.Button("Add body draft to selected system"))
                {
                    var entry = new DraftBody { id = "draft.body." + Guid.NewGuid().ToString("N"), name = newBodyName.Trim(), parentId = systems[systemIndex].id, moon = addMoon, orbitAU = newOrbitAU, settings = settings.Clone() };
                    if (addMoon) entry.orbitParentId = parents[parentIndex].id;
                    drafts.bodies.Add(entry); if (!SaveDrafts()) drafts.bodies.Remove(entry); else { newBodyName = ""; RefreshBodies(); bodyIndex = bodies.FindIndex(b => b.id == entry.id); }
                }
            if (bodies.Count > 0 && bodies[bodyIndex].draft != null && GUILayout.Button("Save current settings to body draft"))
            { bodies[bodyIndex].draft.settings = settings.Clone(); SaveDrafts(); }
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("New star system draft", EditorStyles.boldLabel);
            newSystemName = EditorGUILayout.TextField("System name", newSystemName);
            stellarClass = EditorGUILayout.TextField("Star class", stellarClass);
            newSystemPosition = EditorGUILayout.Vector3Field("Position (light years)", newSystemPosition);
            using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(newSystemName)))
                if (GUILayout.Button("Create system draft"))
                {
                    var entry = new DraftSystem { id = "draft.system." + Guid.NewGuid().ToString("N"), name = newSystemName.Trim(), stellarClass = stellarClass, position = newSystemPosition };
                    drafts.systems.Add(entry); if (!SaveDrafts()) drafts.systems.Remove(entry); else { newSystemName = ""; RefreshCatalogue(); systemIndex = systems.FindIndex(s => s.id == entry.id); RefreshBodies(); }
                }
            if (GUILayout.Button("Publish drafts to game")) PublishDrafts();
            EditorGUILayout.HelpBox("Publishing writes a runtime manifest; restart the game session to load changes. Changing a published seed or size may move terrain and discoveries in existing saves.", MessageType.Info);
            EditorGUILayout.Space();
        }

        void PublishDrafts()
        {
            var galaxyGuids = AssetDatabase.FindAssets("t:GalaxyDefinition");
            var galaxy = galaxyGuids.Length > 0 ? AssetDatabase.LoadAssetAtPath<GalaxyDefinition>(AssetDatabase.GUIDToAssetPath(galaxyGuids[0])) : null;
            foreach (var draft in drafts.systems)
            {
                if (draft == null || string.IsNullOrWhiteSpace(draft.id) || string.IsNullOrWhiteSpace(draft.name))
                { EditorUtility.DisplayDialog("Cannot publish", "Every draft system needs an ID and name.", "OK"); return; }
                if (galaxy != null && galaxy.AllSystems.Any(s => string.Equals(s.displayName, draft.name, StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(draft.name, ProtoB2130.SystemDisplayName, StringComparison.OrdinalIgnoreCase))
                { EditorUtility.DisplayDialog("Cannot publish", "A system named " + draft.name + " already exists. Resolve the duplicate before publishing.", "OK"); return; }
                if (drafts.systems.Count(s => s != null && string.Equals(s.name, draft.name, StringComparison.OrdinalIgnoreCase)) > 1)
                { EditorUtility.DisplayDialog("Cannot publish", "Two drafts have the same system name: " + draft.name, "OK"); return; }
            }
            string path = Path.Combine(Application.streamingAssetsPath, StudioWorldManifest.FileName);
            try
            {
                Directory.CreateDirectory(Application.streamingAssetsPath);
                File.WriteAllText(path, JsonUtility.ToJson(drafts, true));
                EditorUtility.DisplayDialog("Drafts published", "The manifest will load when a new game session starts. Water and detailed biome controls are not connected yet.", "OK");
            }
            catch (Exception e) { EditorUtility.DisplayDialog("Could not publish", e.Message, "OK"); }
        }

        void SaveSettings()
        {
            string path = EditorUtility.SaveFilePanel("Save planet settings", "", "PlanetSettings", "json");
            if (string.IsNullOrEmpty(path)) return;
            try { File.WriteAllText(path, JsonUtility.ToJson(settings, true)); }
            catch (Exception e) { EditorUtility.DisplayDialog("Could not save settings", e.Message, "OK"); }
        }

        void LoadSettings()
        {
            string path = EditorUtility.OpenFilePanel("Load planet settings", "", "json");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var loaded = JsonUtility.FromJson<PlanetCreatorSettings>(File.ReadAllText(path));
                if (loaded == null) throw new InvalidDataException("The file does not contain planet settings.");
                settings = loaded;
                settings.radiusMeters = Mathf.Max(100f, settings.radiusMeters);
                settings.waterCoverage = Mathf.Clamp01(settings.waterCoverage);
                settings.continentalness = Mathf.Clamp01(settings.continentalness);
                settings.polarIceCoverage = Mathf.Clamp01(settings.polarIceCoverage);
                settings.desertCoverage = Mathf.Clamp01(settings.desertCoverage);
                settings.forestCoverage = Mathf.Clamp01(settings.forestCoverage);
                settings.grassCoverage = Mathf.Clamp01(settings.grassCoverage);
                settings.maxReliefMeters = Mathf.Max(0f, settings.maxReliefMeters);
                settings.hillReliefMeters = Mathf.Max(0f, settings.hillReliefMeters);
                dirty = true;
            }
            catch (Exception e) { EditorUtility.DisplayDialog("Could not load settings", e.Message, "OK"); }
        }

        float Height(Vector3 p)
        {
            float offset = (settings.seed & 0xffff) * 0.013f;
            float scale = Mathf.Lerp(5f, 1.8f, settings.continentalness);
            float a = Mathf.PerlinNoise(offset + p.x * scale, offset + p.y * scale);
            float b = Mathf.PerlinNoise(offset + 31f + p.y * scale, offset + p.z * scale);
            float c = Mathf.PerlinNoise(offset + 67f + p.z * scale, offset + p.x * scale);
            return (a + b + c) / 3f;
        }

        void BuildPreview()
        {
            const int size = 256, samples = 4096;
            if (preview == null) preview = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, name = "Planet design preview" };
            var elevations = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                float y = 1f - 2f * (i + 0.5f) / samples;
                float angle = i * 2.39996323f;
                float r = Mathf.Sqrt(1f - y * y);
                elevations[i] = Height(new Vector3(Mathf.Cos(angle) * r, y, Mathf.Sin(angle) * r));
            }
            Array.Sort(elevations);
            float sea = settings.waterCoverage <= 0f ? -1f : settings.waterCoverage >= 1f ? 2f : elevations[Mathf.Clamp((int)(settings.waterCoverage * samples), 0, samples - 1)];
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                float px = (x + 0.5f) * 2f / size - 1f, py = (y + 0.5f) * 2f / size - 1f;
                float rr = px * px + py * py;
                if (rr >= 1f) { pixels[y * size + x] = new Color32(0, 0, 0, 0); continue; }
                var p = new Vector3(px, py, Mathf.Sqrt(1f - rr));
                float h = Height(p);
                Color color;
                if (h < sea) color = Color.Lerp(new Color(0.025f, 0.12f, 0.28f), new Color(0.08f, 0.40f, 0.50f), Mathf.Clamp01((h - sea + 0.12f) / 0.12f));
                else
                {
                    color = Color.Lerp(new Color(0.35f, 0.31f, 0.24f), new Color(0.26f, 0.49f, 0.20f), settings.grassCoverage);
                    color = Color.Lerp(color, new Color(0.10f, 0.30f, 0.13f), settings.forestCoverage * Mathf.SmoothStep(0.42f, 0.7f, h));
                    color = Color.Lerp(color, new Color(0.72f, 0.53f, 0.29f), settings.desertCoverage * (1f - Mathf.Abs(py)));
                    float ice = settings.polarIceCoverage <= 0f ? 0f : Mathf.InverseLerp(1f - settings.polarIceCoverage, 1f, Mathf.Abs(py));
                    color = Color.Lerp(color, new Color(0.91f, 0.94f, 0.95f), Mathf.SmoothStep(0f, 1f, ice));
                }
                float light = 0.35f + 0.65f * Mathf.Clamp01(Vector3.Dot(p, new Vector3(-0.3f, 0.45f, 0.84f).normalized));
                pixels[y * size + x] = new Color(color.r * light, color.g * light, color.b * light, 1f);
            }
            preview.SetPixels32(pixels); preview.Apply(false, false); dirty = false;
        }
    }
}
