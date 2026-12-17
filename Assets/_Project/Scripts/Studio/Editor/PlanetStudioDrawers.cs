using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DMI.Xenoarch.Galaxy;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Studio.EditorTools
{
    /// <summary>
    /// Shared IMGUI drawers for the Planets &amp; Terrain section of the Xenoarch Studio (2026-12-14, Anthony t37u: merge everything
    /// into the Xenoarch Studio). The code is the old Planet and Moon Studio window's drawing code, moved here so both windows
    /// draw the same thing. Data and save rules stay where they were: Proto live values in ProtoB2130 (auto-saved by
    /// <see cref="ProtoLiveAutoSave"/>, 0.8 s after the last change, ProjectSettings/XenoarchProtoLiveSettings.json), drafts in
    /// ProjectSettings/XenoarchPlanetStudioDrafts.json (written only by the draft buttons), published manifest in StreamingAssets.
    /// Removed from the UI (fields stay serialized so old drafts load): water coverage, continental scale and hill relief (no
    /// runtime code reads them; the sea level is fixed) and the illustrative globe preview that was built from them.
    /// </summary>
    [InitializeOnLoad]
    public static class PlanetStudioDrawers
    {
        static readonly Color OnColor = new Color(0.35f, 0.92f, 0.5f);
        static readonly Color OffColor = new Color(1f, 0.5f, 0.38f);

        static PlanetStudioDrawers()
        {
            StudioCustomDrawers.Set(PlanetStudioTabs.Terrain, root => Mount(root, DrawTerrainTab));
            StudioCustomDrawers.Set(PlanetStudioTabs.Materials, root => Mount(root, DrawMaterialsTab));
            StudioCustomDrawers.Set(PlanetStudioTabs.Water, root => Mount(root, DrawWaterTab));
            StudioCustomDrawers.Set(PlanetStudioTabs.Publish, root => Mount(root, DrawPublishTab));
            EditorApplication.update -= ProtoLiveAutoSave.Tick;
            EditorApplication.update += ProtoLiveAutoSave.Tick;
            EditorApplication.quitting -= ProtoLiveAutoSave.FlushIfPending;
            EditorApplication.quitting += ProtoLiveAutoSave.FlushIfPending;
            AssemblyReloadEvents.beforeAssemblyReload -= ProtoLiveAutoSave.FlushIfPending;
            AssemblyReloadEvents.beforeAssemblyReload += ProtoLiveAutoSave.FlushIfPending;
        }

        /// <summary>Hosts an IMGUI drawer inside a UI Toolkit Studio tab; repaints twice a second in Play so live values show.</summary>
        public static void Mount(VisualElement root, Action draw)
        {
            var c = new IMGUIContainer(() =>
            {
                try { draw(); }
                catch (ExitGUIException) { throw; }
                catch (Exception e) { EditorGUILayout.HelpBox("Panel error: " + e.Message, MessageType.Error); Debug.LogException(e); }
            });
            c.style.flexGrow = 1;
            root.Add(c);
            c.schedule.Execute(() => { if (Application.isPlaying) c.MarkDirtyRepaint(); }).Every(500);
        }

        static void Section(string title) { EditorGUILayout.Space(6); EditorGUILayout.LabelField(title, EditorStyles.boldLabel); }

        static void Badge(bool on, string onText, string offText)
        {
            var st = new GUIStyle(EditorStyles.boldLabel) { fontSize = 13 };
            st.normal.textColor = on ? OnColor : OffColor;
            EditorGUILayout.LabelField(on ? onText : offText, st, GUILayout.Height(20));
        }

        // ===================================================================================================================
        // Selection + design copy (shared by Terrain / Water / Save and publish, and by the old window)
        // ===================================================================================================================
        public const string DraftPath = "ProjectSettings/XenoarchPlanetStudioDrafts.json";
        sealed class SystemEntry { public string id, name; public StarSystemDefinition source; public PlanetDraftSystem draft; }
        sealed class BodyEntry { public string id, name; public bool moon; public CelestialBodyDefinition source; public PlanetDraftBody draft; public bool IsProto => id == ProtoB2130.BodyId; }

        static PlanetDraftLibrary _drafts;
        static string _draftsError;
        static readonly List<SystemEntry> _systems = new List<SystemEntry>();
        static readonly List<BodyEntry> _bodies = new List<BodyEntry>();
        static int _systemIndex, _bodyIndex, _parentIndex;
        static PlanetCreatorSettings _design;
        static string _designFor;
        static string _newSystemName = "", _newBodyName = "", _stellarClass = "G2V";
        static Vector3 _newSystemPosition;
        static float _newOrbitAU = 1f;
        static bool _addMoon;
        static double _catalogueDue = -1;
        static bool _liveFileHasTerrain;
        static bool _advancedMaterials, _biomesFold, _draftToolsFold;
        const string SysKey = "XenoarchStudio.Planets.System", BodyKey = "XenoarchStudio.Planets.Body";

        static void EnsureCatalogue(bool force = false)
        {
            double now = EditorApplication.timeSinceStartup;
            if (!force && now < _catalogueDue && _systems.Count > 0) return;
            _catalogueDue = now + 2.0;
            LoadDrafts();
            RefreshCatalogue();
            try { _liveFileHasTerrain = File.Exists(ProtoB2130.LiveSettingsPath) && File.ReadAllText(ProtoB2130.LiveSettingsPath).Contains("\"terrain\""); }
            catch (Exception) { _liveFileHasTerrain = false; }
            var b = CurrentBody();
            if (_design == null || b == null || _designFor != b.id) LoadBodyDesign(b);
        }

        static void LoadDrafts()
        {
            _draftsError = null;
            PlanetDraftLibrary loaded = null;
            try { loaded = File.Exists(DraftPath) ? JsonUtility.FromJson<PlanetDraftLibrary>(File.ReadAllText(DraftPath)) : null; }
            catch (Exception e) { _draftsError = e.Message; Debug.LogWarning("Planet studio draft catalogue could not be loaded: " + e.Message); }
            if (_draftsError != null && _drafts != null) return; // keep the last good copy; saving is blocked while the file is unreadable
            _drafts = (loaded ?? new PlanetDraftLibrary()).Normalize();
        }

        static bool SaveDrafts()
        {
            if (_draftsError != null) { EditorUtility.DisplayDialog("Drafts not saved", "The draft file could not be read (" + _draftsError + "), so it is not overwritten. Fix or move " + DraftPath + " first.", "OK"); return false; }
            try { File.WriteAllText(DraftPath, JsonUtility.ToJson(_drafts, true)); return true; }
            catch (Exception e) { EditorUtility.DisplayDialog("Could not save draft", e.Message, "OK"); return false; }
        }

        static GalaxyDefinition AuthoredGalaxy()
        {
            var ids = AssetDatabase.FindAssets("t:GalaxyDefinition");
            return ids.Length > 0 ? AssetDatabase.LoadAssetAtPath<GalaxyDefinition>(AssetDatabase.GUIDToAssetPath(ids[0])) : null;
        }

        static void RefreshCatalogue()
        {
            string oldSys = _systems.Count > 0 && _systemIndex < _systems.Count ? _systems[_systemIndex].id : SessionState.GetString(SysKey, ProtoB2130.SystemId);
            _systems.Clear();
            var galaxy = AuthoredGalaxy();
            if (galaxy != null) foreach (var system in galaxy.AllSystems)
                if (system != null && !_systems.Any(s => s.id == system.Id)) _systems.Add(new SystemEntry { id = system.Id, name = system.displayName, source = system });
            if (!_systems.Any(s => s.id == ProtoB2130.SystemId)) _systems.Add(new SystemEntry { id = ProtoB2130.SystemId, name = ProtoB2130.SystemDisplayName + " (Proto)" });
            foreach (var system in _drafts.systems) if (system != null) _systems.Add(new SystemEntry { id = system.id, name = system.name + " (draft)", draft = system });
            int found = _systems.FindIndex(s => s.id == oldSys);
            _systemIndex = found >= 0 ? found : Mathf.Clamp(_systemIndex, 0, Mathf.Max(0, _systems.Count - 1));
            RefreshBodies();
        }

        static void RefreshBodies()
        {
            string oldBody = _bodies.Count > 0 && _bodyIndex < _bodies.Count ? _bodies[_bodyIndex].id : SessionState.GetString(BodyKey, ProtoB2130.BodyId);
            _bodies.Clear();
            if (_systems.Count == 0) return;
            var system = _systems[_systemIndex];
            if (system.source != null) foreach (var body in system.source.AllBodies)
                if (body != null && (body.kind == CelestialKind.Planet || body.kind == CelestialKind.DwarfPlanet || body.kind == CelestialKind.Moon))
                    _bodies.Add(new BodyEntry { id = body.Id, name = body.displayName, moon = body.kind == CelestialKind.Moon, source = body });
            if (system.id == ProtoB2130.SystemId && !_bodies.Any(b => b.id == ProtoB2130.BodyId))
                _bodies.Add(new BodyEntry { id = ProtoB2130.BodyId, name = ProtoB2130.DisplayName });
            var facts = StarFacts.For(system.id);
            if (facts != null && system.source != null && system.source.BodyCount == 0)
                for (int i = 0; i < facts.planets.Length; i++)
                    _bodies.Add(new BodyEntry { id = "body." + system.id.Substring(4) + ".p" + i, name = facts.planets[i].name + " (generated)" });
            foreach (var body in _drafts.bodies) if (body != null && body.parentId == system.id)
                _bodies.Add(new BodyEntry { id = body.id, name = body.name + " (draft)", moon = body.moon, draft = body });
            int found = _bodies.FindIndex(b => b.id == oldBody);
            _bodyIndex = found >= 0 ? found : Mathf.Clamp(_bodyIndex, 0, Mathf.Max(0, _bodies.Count - 1));
            _parentIndex = 0;
        }

        static BodyEntry CurrentBody() => _bodies.Count > 0 && _bodyIndex >= 0 && _bodyIndex < _bodies.Count ? _bodies[_bodyIndex] : null;

        static void LoadBodyDesign(BodyEntry body)
        {
            _designFor = body?.id;
            if (body != null && body.draft != null && body.draft.settings != null) _design = body.draft.settings.Clone();
            else if (body != null && body.IsProto) _design = ProtoB2130.Settings.Clone();
            else
            {
                _design = new PlanetCreatorSettings { waterCoverage = 0f, polarIceCoverage = 0f, desertCoverage = 0f, forestCoverage = 0f, grassCoverage = 0f };
                if (body?.source != null)
                {
                    _design.seed = body.source.seed;
                    if (SphericalBodyProfile.TryCreate(body.source, out var profile)) _design.radiusMeters = profile.radiusMeters;
                }
            }
        }

        /// <summary>Selects Proto B2130 (used by the "Select Proto" shortcuts).</summary>
        public static void SelectProto()
        {
            EnsureCatalogue(true);
            int s = _systems.FindIndex(x => x.id == ProtoB2130.SystemId);
            if (s < 0) return;
            _systemIndex = s; _bodies.Clear(); RefreshBodies();
            int b = _bodies.FindIndex(x => x.IsProto);
            if (b >= 0) _bodyIndex = b;
            Remember(); LoadBodyDesign(CurrentBody());
        }

        static void Remember()
        {
            if (_systems.Count > 0) SessionState.SetString(SysKey, _systems[_systemIndex].id);
            var b = CurrentBody(); if (b != null) SessionState.SetString(BodyKey, b.id);
        }

        static void DrawSelector()
        {
            if (_systems.Count == 0) { EditorGUILayout.HelpBox("No galaxy catalogue found.", MessageType.Warning); return; }
            int chosenSystem = EditorGUILayout.Popup("System", _systemIndex, _systems.Select(s => s.name).ToArray());
            if (chosenSystem != _systemIndex) { _systemIndex = chosenSystem; _bodyIndex = 0; _bodies.Clear(); RefreshBodies(); Remember(); LoadBodyDesign(CurrentBody()); }
            if (_bodies.Count > 0)
            {
                int chosenBody = EditorGUILayout.Popup("Planet / moon", _bodyIndex, _bodies.Select(b => b.name).ToArray());
                if (chosenBody != _bodyIndex) { _bodyIndex = chosenBody; Remember(); LoadBodyDesign(CurrentBody()); }
            }
            else EditorGUILayout.LabelField("Planet / moon", "None available in this catalogue");
        }

        // ===================================================================================================================
        // Terrain
        // ===================================================================================================================
        public static void DrawTerrainTab()
        {
            EnsureCatalogue();
            DrawSelector();
            var body = CurrentBody();
            bool proto = body != null && body.IsProto;
            var live = ProtoB2130.Settings;

            Section("Terrain types (Phase A)");
            if (live.terrainTypes == null) live.terrainTypes = new PlanetTerrainTypeSettings();
            if (proto) DrawProtoTerrainTypes(live);
            else
            {
                Badge(live.terrainTypes.enabled, "Proto B2130: terrain types ON", "Proto B2130: terrain types OFF");
                EditorGUILayout.HelpBox("Phase A terrain types are wired to Proto B2130 only for now. Select Proto to edit them.", MessageType.Info);
                if (GUILayout.Button("Select Proto B2130")) SelectProto();
            }

            Section("Shape");
            if (proto)
            {
                EditorGUILayout.HelpBox("Proto's shape is code-defined (ProtoB2130.cs). Changing it would move terrain heights and dig-site positions, so it is read-only here.", MessageType.None);
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.IntField("Seed", live.seed);
                    EditorGUILayout.FloatField("Radius (m)", live.radiusMeters);
                    EditorGUILayout.FloatField("Maximum relief (m)", live.maxReliefMeters);
                    EditorGUILayout.FloatField("Mountain relief (m)", live.mountainReliefMeters);
                    EditorGUILayout.FloatField("Cloud layer altitude (m)", live.cloudLayerAltitudeMeters);
                }
            }
            else if (_design != null)
            {
                EditorGUILayout.HelpBox(body != null && body.draft != null
                    ? "Draft body: edit, then 'Save current settings to body draft' (Save and publish tab). Publishing applies seed, size and planet type in a new game session."
                    : "Existing body: these are design values only (they do not change the game). Use them to start a new body draft or save a settings file.", MessageType.None);
                _design.seed = EditorGUILayout.IntField("Seed", _design.seed);
                _design.radiusMeters = Mathf.Max(100f, EditorGUILayout.FloatField("Radius (m)", _design.radiusMeters));
                EditorGUILayout.LabelField("Diameter", $"{_design.radiusMeters * 2f / 1000f:0.##} km");
                _design.maxReliefMeters = Mathf.Max(0f, EditorGUILayout.FloatField(new GUIContent("Maximum relief (m)", "Used by Proto's close-up. Other sphere bodies currently derive relief from their radius."), _design.maxReliefMeters));
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Randomize seed")) _design.seed = Guid.NewGuid().GetHashCode() & int.MaxValue;
                if (GUILayout.Button("Proto starting values")) _design = ProtoB2130.Settings.Clone();
                EditorGUILayout.EndHorizontal();
                _biomesFold = EditorGUILayout.Foldout(_biomesFold, "Biomes and foliage (published drafts)", true);
                if (_biomesFold)
                {
                    EditorGUI.indentLevel++;
                    _design.polarIceCoverage = EditorGUILayout.Slider(new GUIContent("Polar ice", "Picks the planet type at publish (ice above 0.65)."), _design.polarIceCoverage, 0f, 1f);
                    _design.desertCoverage = EditorGUILayout.Slider(new GUIContent("Desert", "Picks the planet type at publish (desert above 0.5)."), _design.desertCoverage, 0f, 1f);
                    _design.forestCoverage = EditorGUILayout.Slider(new GUIContent("Forest", "Planet type (earthlike above 0.25) and foliage."), _design.forestCoverage, 0f, 1f);
                    _design.grassCoverage = EditorGUILayout.Slider(new GUIContent("Grassland", "Planet type (earthlike above 0.35) and foliage."), _design.grassCoverage, 0f, 1f);
                    EditorGUILayout.HelpBox("Independent targets, not percentages that add up to 100%.", MessageType.None);
                    EditorGUI.indentLevel--;
                }
            }
        }

        /// <summary>Phase A terrain-type generator controls (Proto). Saved with the live values; applied when Proto's close-up
        /// is built, or immediately with "Rebuild terrain now" in Play Mode.</summary>
        public static void DrawProtoTerrainTypes(PlanetCreatorSettings live)
        {
            if (live.terrainTypes == null) live.terrainTypes = new PlanetTerrainTypeSettings();
            var t = live.terrainTypes;
            Badge(t.enabled, "Terrain types ON", "Terrain types OFF (terrain is identical to before Phase A)");
            if (!_liveFileHasTerrain)
                EditorGUILayout.HelpBox("The saved live settings file was written before Phase A existed, so it holds no terrain-type values yet. Turning them on saves them automatically.", MessageType.Info);
            EditorGUILayout.HelpBox("Changes Proto's shared terrain height: rendering, collision, landing, digging and scanning all follow it. Applied when Proto's close-up is built; in Play Mode, 'Rebuild terrain now' applies it live (do that from orbit, not while landed or digging). Base height, the fixed sea level and dig sites never change.", MessageType.Warning);
            EditorGUI.BeginChangeCheck();
            t.enabled = EditorGUILayout.Toggle("Enable terrain types", t.enabled);
            using (new EditorGUI.DisabledScope(!t.enabled))
            {
                EditorGUILayout.LabelField("Region map", EditorStyles.miniBoldLabel);
                t.regionSizeMeters = EditorGUILayout.Slider("Region size (m)", t.regionSizeMeters, 400f, 6000f);
                t.regionBlend = EditorGUILayout.Slider("Region blend", t.regionBlend, 0.05f, 0.6f);
                t.regionWarp = EditorGUILayout.Slider("Border warp", t.regionWarp, 0f, 0.6f);
                EditorGUILayout.LabelField("Type weights (share of regions)", EditorStyles.miniBoldLabel);
                t.plainsWeight = EditorGUILayout.Slider("Plains and basins", t.plainsWeight, 0f, 1f);
                t.hillsWeight = EditorGUILayout.Slider("Rolling hills", t.hillsWeight, 0f, 1f);
                t.valleysWeight = EditorGUILayout.Slider("Moderate valleys", t.valleysWeight, 0f, 1f);
                t.plateausWeight = EditorGUILayout.Slider("Plateaus with cliff bands", t.plateausWeight, 0f, 1f);
                t.badlandsWeight = EditorGUILayout.Slider("Eroded badlands", t.badlandsWeight, 0f, 1f);
                s_typeLimitsFold = EditorGUILayout.Foldout(s_typeLimitsFold, "Per-type limits", true);
                if (s_typeLimitsFold)
                {
                    EditorGUI.indentLevel++;
                    t.basinDepthMeters = EditorGUILayout.Slider("Basin depth (m)", t.basinDepthMeters, 0f, 30f);
                    EditorGUILayout.MinMaxSlider("Hill height (m)", ref t.hillMinMeters, ref t.hillMaxMeters, 0f, 60f);
                    EditorGUILayout.LabelField(" ", $"{t.hillMinMeters:0}–{t.hillMaxMeters:0} m");
                    t.hillWavelengthMeters = EditorGUILayout.Slider("Hill wavelength (m)", t.hillWavelengthMeters, 100f, 1500f);
                    EditorGUILayout.MinMaxSlider("Valley depth (m)", ref t.valleyMinMeters, ref t.valleyMaxMeters, 0f, 60f);
                    EditorGUILayout.LabelField(" ", $"{t.valleyMinMeters:0}–{t.valleyMaxMeters:0} m");
                    t.valleyWidthMeters = EditorGUILayout.Slider("Valley width (m)", t.valleyWidthMeters, 40f, 600f);
                    EditorGUILayout.MinMaxSlider("Plateau height (m)", ref t.plateauMinMeters, ref t.plateauMaxMeters, 0f, 120f);
                    EditorGUILayout.LabelField(" ", $"{t.plateauMinMeters:0}–{t.plateauMaxMeters:0} m");
                    t.plateauMinSteps = EditorGUILayout.IntSlider("Cliff steps min", t.plateauMinSteps, 1, 3);
                    t.plateauMaxSteps = EditorGUILayout.IntSlider("Cliff steps max", Mathf.Max(t.plateauMinSteps, t.plateauMaxSteps), 1, 3);
                    EditorGUILayout.MinMaxSlider("Cliff angle (deg)", ref t.cliffMinDegrees, ref t.cliffMaxDegrees, 30f, 80f);
                    EditorGUILayout.LabelField(" ", $"{t.cliffMinDegrees:0}–{t.cliffMaxDegrees:0}°");
                    t.cliffStepQuantumMeters = EditorGUILayout.Slider("Cliff step multiple (m)", t.cliffStepQuantumMeters, 1f, 20f);
                    if (live.geologicalMaterial != null && GUILayout.Button($"Match step multiple to strata spacing ({live.geologicalMaterial.strataSpacingMeters:0.#} m)"))
                        t.cliffStepQuantumMeters = Mathf.Clamp(live.geologicalMaterial.strataSpacingMeters, 1f, 20f);
                    t.badlandsMeters = EditorGUILayout.Slider("Badlands relief (m)", t.badlandsMeters, 0f, 40f);
                    t.badlandsGullyMeters = EditorGUILayout.Slider("Badlands gully spacing (m)", t.badlandsGullyMeters, 30f, 400f);
                    EditorGUILayout.LabelField("Protected sites (dig sites: zero change)", EditorStyles.miniBoldLabel);
                    t.protectRadiusMeters = EditorGUILayout.Slider("Protected radius (m)", t.protectRadiusMeters, 20f, 500f);
                    t.protectFalloffMeters = EditorGUILayout.Slider("Falloff (m)", t.protectFalloffMeters, 10f, 800f);
                    EditorGUI.indentLevel--;
                }
            }
            if (EditorGUI.EndChangeCheck()) ProtoLiveAutoSave.MarkChanged();
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(!Application.isPlaying))
            {
                if (GUILayout.Button(new GUIContent("Rebuild terrain now", "Play Mode: re-applies these settings to Proto's live terrain and rebuilds SGT and collision. Use from orbit.")) &&
                    EditorUtility.DisplayDialog("Rebuild Proto terrain", "Rebuild Proto's terrain with these settings now? Expect a hitch. Do this from orbit or in flight, not while landed or digging.", "Rebuild", "Cancel"))
                {
                    bool ok = PlanetTerrainTypeSettings.RebuildActiveTerrain != null && PlanetTerrainTypeSettings.RebuildActiveTerrain();
                    Notify(ok ? "Proto terrain rebuilding" : "No Proto close-up active; settings apply at the next approach");
                }
            }
            if (GUILayout.Button("Terrain types to defaults") &&
                EditorUtility.DisplayDialog("Terrain types to defaults", "Reset only the terrain-type settings (this also switches them off)? Materials and haze are kept.", "Reset", "Cancel"))
            { live.terrainTypes = new PlanetTerrainTypeSettings(); ProtoLiveAutoSave.MarkChanged(); }
            EditorGUILayout.EndHorizontal();
            if (!Application.isPlaying) EditorGUILayout.LabelField("Rebuild is available in Play Mode; otherwise the settings apply at the next approach to Proto.", EditorStyles.wordWrappedMiniLabel);
        }

        static bool s_typeLimitsFold = true;

        static void Notify(string msg)
        {
            var w = EditorWindow.focusedWindow;
            if (w != null) w.ShowNotification(new GUIContent(msg));
            Debug.Log("[PlanetStudio] " + msg);
        }

        // ===================================================================================================================
        // Materials and textures (Proto live values)
        // ===================================================================================================================
        static readonly int[] TileOptions = { 1, 2, 4, 8, 16, 32, 64, 128, 256 };
        static readonly string[] TileLabels = { "1", "2", "4", "8", "16", "32", "64", "128", "256" };
        /// <summary>Tile sizes must divide the 256 m detail anchor grid, so only powers of two are offered.</summary>
        static float TileField(string label, float meters) => EditorGUILayout.IntPopup(label, Mathf.ClosestPowerOfTwo(Mathf.Clamp(Mathf.RoundToInt(meters), 1, 256)), TileLabels, TileOptions);

        public static void DrawMaterialsTab()
        {
            EnsureCatalogue();
            var body = CurrentBody();
            if (body != null && !body.IsProto)
            {
                EditorGUILayout.HelpBox("Live materials and haze are wired to Proto B2130 only for now (other bodies use their generated textures). These are Proto's values.", MessageType.Info);
                if (GUILayout.Button("Select Proto B2130")) SelectProto();
            }
            DrawProtoMaterials(ProtoB2130.Settings);
        }

        public static void DrawProtoMaterials(PlanetCreatorSettings live)
        {
            if (live.geologicalMaterial == null) live.geologicalMaterial = new GeologicalMaterialSettings();
            var geo = live.geologicalMaterial;
            EditorGUILayout.HelpBox("Proto B2130, live in Play Mode. Changes auto-save about a second after you stop adjusting (ProjectSettings/XenoarchProtoLiveSettings.json). Saved values load as Proto's defaults in edit mode and every Play session; code defaults are the fallback. The surface fog only draws while the player is on foot on Proto.", MessageType.Info);
            EditorGUILayout.LabelField("Live values", ProtoLiveAutoSave.Pending ? "saving..." : "saved");

            EditorGUILayout.BeginHorizontal();
            int pIdx = Mathf.Max(0, Array.IndexOf(GeologicalMaterialSettings.ProfileNames, geo.profile));
            pIdx = EditorGUILayout.Popup("Planet profile", pIdx, GeologicalMaterialSettings.ProfileNames);
            if (GUILayout.Button("Apply palette", GUILayout.Width(100)))
            {
                if (EditorUtility.DisplayDialog("Apply profile palette", $"Replace Proto's tuned sediment/scree/bedrock/cap colours with the '{GeologicalMaterialSettings.ProfileNames[pIdx]}' profile? Slope rules, textures and strata are kept.", "Apply", "Cancel"))
                { geo.ApplyProfile(GeologicalMaterialSettings.ProfileNames[pIdx]); ProtoLiveAutoSave.MarkChanged(); }
            }
            EditorGUILayout.EndHorizontal();

            EditorGUI.BeginChangeCheck();
            Section("Palette");
            geo.sediment = EditorGUILayout.ColorField("Sediment (flats)", geo.sediment);
            geo.scree = EditorGUILayout.ColorField("Scree (slopes)", geo.scree);
            geo.bedrock = EditorGUILayout.ColorField("Cliff rock", geo.bedrock);
            geo.cap = EditorGUILayout.ColorField("Snow/frost cap", geo.cap);
            geo.strength = EditorGUILayout.Slider("Palette strength", geo.strength, 0f, 1f);

            Section("Slope layers (degrees from radial up)");
            geo.screeSlopeMinDegrees = EditorGUILayout.Slider("Scree fade-in start", geo.screeSlopeMinDegrees, 0f, 80f);
            geo.screeSlopeMaxDegrees = EditorGUILayout.Slider("Scree full", geo.screeSlopeMaxDegrees, 0f, 85f);
            geo.bedrockSlopeMinDegrees = EditorGUILayout.Slider("Cliff rock fade-in start", geo.bedrockSlopeMinDegrees, 0f, 88f);
            geo.bedrockSlopeMaxDegrees = EditorGUILayout.Slider("Cliff rock full", geo.bedrockSlopeMaxDegrees, 1f, 89f);
            geo.cliffForceDegrees = EditorGUILayout.Slider("Always rock above", geo.cliffForceDegrees, 30f, 89f);

            Section("Snow/frost cap (by height)");
            geo.capStrength = EditorGUILayout.Slider("Cap strength", geo.capStrength, 0f, 1f);
            geo.capStartFraction = EditorGUILayout.Slider("Cap patches above (relief %)", geo.capStartFraction * 100f, 0f, 100f) / 100f;
            geo.capFullFraction = EditorGUILayout.Slider("Cap full above (relief %)", geo.capFullFraction * 100f, 0f, 100f) / 100f;
            geo.capSlopeFadeDegrees = EditorGUILayout.Slider("Cap gone at slope", geo.capSlopeFadeDegrees, 1f, 60f);

            Section("Haze and clouds");
            live.cloudOpacity = EditorGUILayout.Slider("Cloud opacity", live.cloudOpacity, 0f, 1f);
            live.surfaceFogStrength = EditorGUILayout.Slider("Surface fog", live.surfaceFogStrength, 0f, 1f);
            live.surfaceFogBaseDensity = EditorGUILayout.Slider("Clear-air haze", live.surfaceFogBaseDensity, 0f, 0.004f);
            live.surfaceFogHeightMeters = EditorGUILayout.Slider("Fog height (m)", live.surfaceFogHeightMeters, 20f, 1000f);

            EditorGUILayout.Space(6);
            _advancedMaterials = EditorGUILayout.Foldout(_advancedMaterials, "Advanced: textures, strata, regional variation", true);
            if (_advancedMaterials)
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.LabelField("Regional variation", EditorStyles.miniBoldLabel);
                geo.regionalVariation = EditorGUILayout.Slider("Regional brightness", geo.regionalVariation, 0f, 1f);
                geo.regionalMaskStrength = EditorGUILayout.Slider("Regional mask strength", geo.regionalMaskStrength, 0f, 1f);
                geo.bedrockPatchiness = EditorGUILayout.Slider("Cliff rock noise patching", geo.bedrockPatchiness, 0f, 1f);
                geo.bedrockNoiseMeters = EditorGUILayout.Slider("Cliff noise size (m)", geo.bedrockNoiseMeters, 4f, 400f);
                EditorGUILayout.LabelField("Texture layers", EditorStyles.miniBoldLabel);
                geo.textureStrength = EditorGUILayout.Slider("Texture strength", geo.textureStrength, 0f, 1f);
                geo.textureNormalStrength = EditorGUILayout.Slider("Texture normal strength", geo.textureNormalStrength, 0f, 2f);
                geo.heightBlend = EditorGUILayout.Slider("Height blend", geo.heightBlend, 0.02f, 1f);
                geo.sedimentTileMeters = TileField("Sediment tile (m)", geo.sedimentTileMeters);
                geo.screeTileMeters = TileField("Scree tile (m)", geo.screeTileMeters);
                geo.bedrockTileMeters = TileField("Bedrock tile (m)", geo.bedrockTileMeters);
                geo.macroTileMeters = TileField("Macro variation tile (m)", geo.macroTileMeters);
                geo.macroVariation = EditorGUILayout.Slider("Macro variation", geo.macroVariation, 0f, 1f);
                geo.textureFadeStartMeters = EditorGUILayout.Slider("Texture full to (m)", geo.textureFadeStartMeters, 20f, 3000f);
                geo.textureFadeEndMeters = EditorGUILayout.Slider("Texture gone at (m)", geo.textureFadeEndMeters, 50f, 6000f);
                EditorGUILayout.LabelField("Rock strata (visual bands)", EditorStyles.miniBoldLabel);
                geo.strataStrength = EditorGUILayout.Slider("Strata strength", geo.strataStrength, 0f, 1f);
                geo.strataSpacingMeters = EditorGUILayout.Slider("Strata spacing (m)", geo.strataSpacingMeters, 0.5f, 40f);
                geo.strataContrast = EditorGUILayout.Slider("Strata contrast", geo.strataContrast, 0f, 0.6f);
                geo.strataWarpMeters = EditorGUILayout.Slider("Strata warp (m)", geo.strataWarpMeters, 0f, 80f);
                EditorGUI.indentLevel--;
            }
            if (EditorGUI.EndChangeCheck()) ProtoLiveAutoSave.MarkChanged();

            if (_advancedMaterials)
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.LabelField("Diagnostics (not saved)", EditorStyles.miniBoldLabel);
                GeologicalMaterialSettings.DebugView = EditorGUILayout.Popup("Diagnostic view", GeologicalMaterialSettings.DebugView, GeologicalMaterialSettings.DebugViewNames);
                EditorGUI.indentLevel--;
            }
            DrawLiveButtons(live);
        }

        static void DrawLiveButtons(PlanetCreatorSettings live)
        {
            EditorGUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Save now")) Notify(ProtoLiveAutoSave.SaveNow() ? "Proto live values saved" : "Could not save Proto live values (see Console)");
            if (GUILayout.Button("Reset to code defaults") &&
                EditorUtility.DisplayDialog("Reset Proto live values", "Replace ALL of Proto's tuned materials, haze and terrain-type values with the code defaults and delete the saved live file? This cannot be undone.", "Reset", "Cancel"))
            { ProtoB2130.ResetLive(); ProtoLiveAutoSave.Cancel(); }
            if (GUILayout.Button("Log values"))
                Debug.Log("[PlanetStudio] Proto live values: " + JsonUtility.ToJson(live.geologicalMaterial) + $" cloudOpacity={live.cloudOpacity:0.###} surfaceFog={live.surfaceFogStrength:0.###} haze={live.surfaceFogBaseDensity:0.#####} fogHeight={live.surfaceFogHeightMeters:0} terrainTypes={JsonUtility.ToJson(live.terrainTypes)}");
            EditorGUILayout.EndHorizontal();
        }

        // ===================================================================================================================
        // Water (read-only: the sea level is fixed)
        // ===================================================================================================================
        public static void DrawWaterTab()
        {
            EnsureCatalogue();
            DrawSelector();
            var body = CurrentBody();
            EditorGUILayout.HelpBox("The sea level is fixed: radius + 5% of the relief (height-texture value 0.55). The terrain decides where oceans, lakes and rivers form. There is no water-coverage slider any more.", MessageType.Info);
            if (body != null && body.IsProto)
            {
                var s = ProtoB2130.Settings;
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.FloatField("Radius (m)", s.radiusMeters);
                    EditorGUILayout.FloatField("Maximum relief (m)", s.maxReliefMeters);
                    EditorGUILayout.FloatField("Sea level above base (m)", PlanetStudioWater.SeaLevelAboveBase(s.maxReliefMeters));
                    EditorGUILayout.FloatField("Sea level radius (m)", PlanetStudioWater.SeaLevelRadius(s.radiusMeters, s.maxReliefMeters));
                    EditorGUILayout.FloatField("Height-texture value", PlanetStudioWater.SeaLevelHeightTexture);
                }
                EditorGUILayout.LabelField("Water shell", "On (Proto's close-up draws the ocean shell at this radius)");
            }
            else if (body != null && body.id == "body.sol.earth")
                EditorGUILayout.LabelField("Water shell", "On (Earth's close-up draws the ocean shell at radius + 5% of its relief)");
            else
                EditorGUILayout.LabelField("Water shell", "None yet on this body");
            Section("Planned (not built yet)");
            EditorGUILayout.LabelField("• Oceans below the fixed level, lakes filled to their spill point, rivers traced downhill", EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("• Simple URP water shader with waves (approved, not built)", EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("• Dig sites always kept dry", EditorStyles.wordWrappedLabel);
        }

        // ===================================================================================================================
        // Save and publish
        // ===================================================================================================================
        public static void DrawPublishTab()
        {
            EnsureCatalogue();
            Section("Proto live values (auto-saved)");
            EditorGUILayout.LabelField("Status", ProtoLiveAutoSave.Pending ? "saving..." : "saved (" + ProtoB2130.LiveSettingsPath + ")");
            DrawLiveButtons(ProtoB2130.Settings);

            Section("Body drafts");
            if (_draftsError != null) EditorGUILayout.HelpBox("The draft file could not be read: " + _draftsError + ". Draft saving is blocked so the file is not overwritten.", MessageType.Error);
            DrawSelector();
            var body = CurrentBody();
            if (body != null && body.draft != null && GUILayout.Button("Save current settings to body draft"))
            { body.draft.settings = _design.Clone(); if (SaveDrafts()) Notify("Draft saved: " + body.draft.name); }

            _draftToolsFold = EditorGUILayout.Foldout(_draftToolsFold, "Add a body or system draft", true);
            if (_draftToolsFold)
            {
                EditorGUI.indentLevel++;
                _newBodyName = EditorGUILayout.TextField("Body name", _newBodyName);
                _addMoon = EditorGUILayout.Toggle("Moon", _addMoon);
                _newOrbitAU = Mathf.Max(0.000001f, EditorGUILayout.FloatField(_addMoon ? "Distance from planet (AU)" : "Distance from star (AU)", _newOrbitAU));
                var parents = _bodies.Where(b => !b.moon).ToList();
                if (_addMoon && parents.Count > 0) { _parentIndex = Mathf.Clamp(_parentIndex, 0, parents.Count - 1); _parentIndex = EditorGUILayout.Popup("Orbits planet", _parentIndex, parents.Select(p => p.name).ToArray()); }
                if (_addMoon && parents.Count == 0) EditorGUILayout.HelpBox("Add a planet first to serve as this moon's parent.", MessageType.Info);
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(_newBodyName) || (_addMoon && parents.Count == 0) || _systems.Count == 0))
                    if (GUILayout.Button("Add body draft to selected system (uses the Terrain tab's values)"))
                    {
                        var entry = new PlanetDraftBody { id = "draft.body." + Guid.NewGuid().ToString("N"), name = _newBodyName.Trim(), parentId = _systems[_systemIndex].id, moon = _addMoon, orbitAU = _newOrbitAU, settings = (_design ?? new PlanetCreatorSettings()).Clone() };
                        if (_addMoon) entry.orbitParentId = parents[_parentIndex].id;
                        _drafts.bodies.Add(entry);
                        if (!SaveDrafts()) _drafts.bodies.Remove(entry);
                        else { _newBodyName = ""; RefreshBodies(); _bodyIndex = Mathf.Max(0, _bodies.FindIndex(b => b.id == entry.id)); Remember(); LoadBodyDesign(CurrentBody()); }
                    }
                EditorGUILayout.Space();
                _newSystemName = EditorGUILayout.TextField("System name", _newSystemName);
                _stellarClass = EditorGUILayout.TextField("Star class", _stellarClass);
                _newSystemPosition = EditorGUILayout.Vector3Field("Position (light years)", _newSystemPosition);
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(_newSystemName)))
                    if (GUILayout.Button("Create system draft"))
                    {
                        var entry = new PlanetDraftSystem { id = "draft.system." + Guid.NewGuid().ToString("N"), name = _newSystemName.Trim(), stellarClass = _stellarClass, position = _newSystemPosition };
                        _drafts.systems.Add(entry);
                        if (!SaveDrafts()) _drafts.systems.Remove(entry);
                        else { _newSystemName = ""; RefreshCatalogue(); _systemIndex = Mathf.Max(0, _systems.FindIndex(s => s.id == entry.id)); _bodies.Clear(); RefreshBodies(); Remember(); }
                    }
                EditorGUI.indentLevel--;
            }

            Section("Publish to game");
            string published = Path.Combine(Application.streamingAssetsPath, StudioWorldManifest.FileName);
            bool same = false;
            try { same = File.Exists(published) && File.Exists(DraftPath) && File.ReadAllText(published) == File.ReadAllText(DraftPath); } catch (Exception) { }
            EditorGUILayout.LabelField("Published manifest", File.Exists(published) ? (same ? "up to date with the drafts" : "differs from the drafts") : "not published yet");
            EditorGUILayout.LabelField("Drafts", $"{_drafts.systems.Count} system(s), {_drafts.bodies.Count} body(ies)");
            using (new EditorGUI.DisabledScope(_draftsError != null))
                if (GUILayout.Button("Publish drafts to game")) PublishDrafts();
            EditorGUILayout.HelpBox("Publishing writes the runtime manifest; start a new game session to load it. Changing a published seed or size may move terrain and discoveries in existing saves.", MessageType.Info);

            Section("Settings files");
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Save Terrain values to file...")) SaveSettingsFile();
            if (GUILayout.Button("Load file into Terrain values...")) LoadSettingsFile();
            EditorGUILayout.EndHorizontal();
        }

        static void PublishDrafts()
        {
            var galaxy = AuthoredGalaxy();
            foreach (var draft in _drafts.systems)
            {
                if (draft == null || string.IsNullOrWhiteSpace(draft.id) || string.IsNullOrWhiteSpace(draft.name))
                { EditorUtility.DisplayDialog("Cannot publish", "Every draft system needs an ID and name.", "OK"); return; }
                if (galaxy != null && galaxy.AllSystems.Any(s => string.Equals(s.displayName, draft.name, StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(draft.name, ProtoB2130.SystemDisplayName, StringComparison.OrdinalIgnoreCase))
                { EditorUtility.DisplayDialog("Cannot publish", "A system named " + draft.name + " already exists. Resolve the duplicate before publishing.", "OK"); return; }
                if (_drafts.systems.Count(s => s != null && string.Equals(s.name, draft.name, StringComparison.OrdinalIgnoreCase)) > 1)
                { EditorUtility.DisplayDialog("Cannot publish", "Two drafts have the same system name: " + draft.name, "OK"); return; }
            }
            string path = Path.Combine(Application.streamingAssetsPath, StudioWorldManifest.FileName);
            try
            {
                Directory.CreateDirectory(Application.streamingAssetsPath);
                File.WriteAllText(path, JsonUtility.ToJson(_drafts, true));
                EditorUtility.DisplayDialog("Drafts published", "The manifest will load when a new game session starts.", "OK");
            }
            catch (Exception e) { EditorUtility.DisplayDialog("Could not publish", e.Message, "OK"); }
        }

        static void SaveSettingsFile()
        {
            string path = EditorUtility.SaveFilePanel("Save planet settings", "", "PlanetSettings", "json");
            if (string.IsNullOrEmpty(path)) return;
            try { File.WriteAllText(path, JsonUtility.ToJson(_design ?? new PlanetCreatorSettings(), true)); }
            catch (Exception e) { EditorUtility.DisplayDialog("Could not save settings", e.Message, "OK"); }
        }

        static void LoadSettingsFile()
        {
            string path = EditorUtility.OpenFilePanel("Load planet settings", "", "json");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var loaded = JsonUtility.FromJson<PlanetCreatorSettings>(File.ReadAllText(path));
                if (loaded == null) throw new InvalidDataException("The file does not contain planet settings.");
                loaded.radiusMeters = Mathf.Max(100f, loaded.radiusMeters);
                loaded.polarIceCoverage = Mathf.Clamp01(loaded.polarIceCoverage);
                loaded.desertCoverage = Mathf.Clamp01(loaded.desertCoverage);
                loaded.forestCoverage = Mathf.Clamp01(loaded.forestCoverage);
                loaded.grassCoverage = Mathf.Clamp01(loaded.grassCoverage);
                loaded.maxReliefMeters = Mathf.Max(0f, loaded.maxReliefMeters);
                _design = loaded;
            }
            catch (Exception e) { EditorUtility.DisplayDialog("Could not load settings", e.Message, "OK"); }
        }
    }
}
