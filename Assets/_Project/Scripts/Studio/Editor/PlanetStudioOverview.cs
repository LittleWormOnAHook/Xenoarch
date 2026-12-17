using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DMI.Xenoarch.Galaxy;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.Studio.EditorTools
{
    /// <summary>
    /// Phase 2 (2026-12-14): Overview of every system and body (read-only), and a Star and lighting tab per system (Phase 3: editable, via LightingProfiles), in Xenoarch
    /// Studio / Planets &amp; Terrain. Numbers come from <see cref="PlanetStudioLighting"/> / <see cref="PlanetStudioCatalog"/>
    /// (runtime-side, reusable by an in-game panel). Nothing here writes data.
    /// </summary>
    [InitializeOnLoad]
    public static class PlanetStudioOverview
    {
        static List<PlanetStudioOverviewSystem> _list = new List<PlanetStudioOverviewSystem>();
        static double _due = -1;
        static bool _wasLive;
        static readonly Dictionary<string, bool> _fold = new Dictionary<string, bool>();
        static string _selectedSystem = "sys.sol";
        const string SelKey = "XenoarchStudio.Planets.LightSystem";

        static PlanetStudioOverview()
        {
            StudioCustomDrawers.Set(PlanetStudioOverviewTabs.Overview, root => PlanetStudioDrawers.Mount(root, DrawOverview));
            StudioCustomDrawers.Set(PlanetStudioOverviewTabs.StarLighting, root => PlanetStudioDrawers.Mount(root, DrawStarLighting));
            // Phase 3: lighting profile auto-save (same pattern as ProtoLiveAutoSave in PlanetStudioDrawers)
            EditorApplication.update += LightingProfiles.TickSave;
            EditorApplication.quitting += LightingProfiles.FlushIfPending;
            AssemblyReloadEvents.beforeAssemblyReload += LightingProfiles.FlushIfPending;
            EditorApplication.playModeStateChanged += _ => LightingProfiles.FlushIfPending();
        }

        static GalaxyDefinition Authored()
        {
            var ids = AssetDatabase.FindAssets("t:GalaxyDefinition");
            return ids.Length > 0 ? AssetDatabase.LoadAssetAtPath<GalaxyDefinition>(AssetDatabase.GUIDToAssetPath(ids[0])) : null;
        }

        static GalaxyDefinition Galaxy => PlanetStudioCatalog.LiveGalaxy ?? Authored();

        static void Ensure()
        {
            bool live = PlanetStudioCatalog.LiveGalaxy != null;
            if (EditorApplication.timeSinceStartup < _due && live == _wasLive && _list.Count > 0) return;
            _due = EditorApplication.timeSinceStartup + 3.0;
            _wasLive = live;
            PlanetDraftLibrary drafts = null;
            try { if (File.Exists(PlanetStudioDrawers.DraftPath)) drafts = JsonUtility.FromJson<PlanetDraftLibrary>(File.ReadAllText(PlanetStudioDrawers.DraftPath)); }
            catch (Exception) { drafts = null; }
            _list = PlanetStudioCatalog.Build(Authored(), drafts);
            _selectedSystem = SessionState.GetString(SelKey, _selectedSystem);
        }

        static void Swatch(Color c, float w = 40f)
        {
            var r = GUILayoutUtility.GetRect(w, 16f, GUILayout.Width(w), GUILayout.Height(16f));
            EditorGUI.DrawRect(r, new Color(c.r, c.g, c.b, 1f));
        }

        // ---- Overview -------------------------------------------------------------------------------------------------
        public static void DrawOverview()
        {
            Ensure();
            bool live = PlanetStudioCatalog.LiveGalaxy != null;
            EditorGUILayout.HelpBox(live
                ? "Live game data (Play Mode): authored, generated, uncharted, Proto and published systems as the running game sees them."
                : "Edit mode: authored systems, Proto and drafts. Planets of the nearby stars and the uncharted systems are generated when a game starts; enter Play to see the full list.", MessageType.Info);
            int bodies = _list.Sum(s => s.bodies.Count);
            EditorGUILayout.LabelField("Systems", $"{_list.Count}   Bodies: {bodies}");
            if (GUILayout.Button("Refresh", GUILayout.Width(80))) _due = -1;
            foreach (var s in _list)
            {
                _fold.TryGetValue(s.id, out bool open);
                EditorGUILayout.BeginHorizontal();
                if (s.source != null) Swatch(StarPhysics.StarColor(s.source), 14f); else GUILayout.Space(18);
                open = EditorGUILayout.Foldout(open, $"{s.name}   [{s.stellarClass}]   {s.origin}   {s.bodies.Count(b => b.kind != "Star")} bodies", true);
                if (s.source != null && GUILayout.Button("Star & lighting", GUILayout.Width(110)))
                {
                    _selectedSystem = s.id; SessionState.SetString(SelKey, s.id);
                    XenoarchStudioWindow.OpenTab(PlanetStudioOverviewTabs.StarLighting);
                }
                EditorGUILayout.EndHorizontal();
                _fold[s.id] = open;
                if (!open) continue;
                EditorGUI.indentLevel += 2;
                foreach (var b in s.bodies.OrderBy(b => b.kind == "Star" ? 0 : 1).ThenBy(b => string.IsNullOrEmpty(b.parentId) ? b.orbitAU : 1e6f).ThenBy(b => b.name))
                {
                    string where = b.kind == "Star" ? "" : !string.IsNullOrEmpty(b.parentId) ? $"orbits {Short(b.parentId)}" : $"{b.orbitAU:0.###} AU";
                    EditorGUILayout.LabelField($"{b.kind,-11} {b.name}", $"{where}   {b.origin}");
                }
                EditorGUI.indentLevel -= 2;
            }
        }

        static string Short(string id)
        {
            foreach (var s in _list) foreach (var b in s.bodies) if (b.id == id) return b.name;
            return id;
        }

        // ---- Star and lighting (Phase 3: editable, stored in LightingProfiles) ---------------------------------------
        static bool _foldGlobal;

        static bool Toggle(string label, bool v, float w = 20f) { return EditorGUILayout.ToggleLeft(label, v, GUILayout.Width(w)); }

        public static void DrawStarLighting()
        {
            Ensure();
            var systems = _list.Where(s => s.source != null).ToList();
            if (systems.Count == 0) { EditorGUILayout.HelpBox("No star systems found.", MessageType.Warning); return; }
            int idx = Mathf.Max(0, systems.FindIndex(s => s.id == _selectedSystem));
            int chosen = EditorGUILayout.Popup("System", idx, systems.Select(s => s.name + "  (" + s.origin + ")").ToArray());
            if (chosen != idx) { idx = chosen; _selectedSystem = systems[idx].id; SessionState.SetString(SelKey, _selectedSystem); }
            var e = systems[idx];
            var sys = e.source;
            var galaxy = Galaxy;
            string sid = sys.Id;

            EditorGUILayout.HelpBox(Application.isPlaying
                ? "Live: edits apply to the running scene at once (sun, in-system star light, ambient). They are saved automatically."
                : "Edit mode: edits are saved automatically and used the next time the game runs. Nothing changes until an override is switched on or brightness is moved off 1.", MessageType.None);

            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("Star", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Class", string.IsNullOrEmpty(sys.stellarClass) ? "(none: treated as G)" : sys.stellarClass);
            EditorGUILayout.LabelField("Radius", $"{StarPhysics.RadiusSolar(sys):0.###} solar radii  ({PlanetStudioLighting.Source(sys, true)})");
            EditorGUILayout.LabelField("Luminosity", $"{StarPhysics.LuminositySolar(sys):0.####} solar  ({PlanetStudioLighting.Source(sys, false)})");
            var derived = StarPhysics.DerivedStarColor(sys);
            var eff = StarPhysics.StarColor(sys);
            var so = LightingProfiles.FindSystem(sid);
            bool ovCol = so != null && so.overrideColor;
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.PrefixLabel("Star colour");
            Swatch(derived, 40f);
            GUILayout.Label($"derived RGB {derived.r:0.00} {derived.g:0.00} {derived.b:0.00}", EditorStyles.miniLabel, GUILayout.Width(150));
            if (ovCol) { Swatch(eff, 40f); GUILayout.Label("in use (override)", EditorStyles.miniLabel); }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            EditorGUI.BeginChangeCheck();
            bool newOvCol = EditorGUILayout.Toggle("Override star colour", ovCol);
            Color newCol = so != null ? so.color : derived;
            if (newOvCol) newCol = EditorGUILayout.ColorField(new GUIContent("Colour"), ovCol ? so.color : derived, true, false, false);
            float bright = so != null ? so.brightnessScale : 1f;
            bright = EditorGUILayout.Slider(new GUIContent("Brightness x", "Multiplies the in-system star light and every sun on this system's bodies (surface and cabin) unless that body has an absolute override."), bright, 0f, 4f);
            bool ovStar = so != null && so.overrideStarLight;
            bool newOvStar = EditorGUILayout.Toggle("Override in-system star light", ovStar);
            float starLight = so != null ? so.starLightIntensity : LightingProfiles.DefaultSpaceStarLight;
            if (newOvStar) starLight = EditorGUILayout.FloatField("  Star light intensity", ovStar ? starLight : LightingProfiles.SpaceStarLight(sid));
            if (EditorGUI.EndChangeCheck())
            {
                var r = LightingProfiles.EditSystem(sid);
                if (newOvCol && !r.overrideColor) r.color = derived;
                r.overrideColor = newOvCol; if (newOvCol) r.color = newCol;
                r.brightnessScale = bright;
                r.overrideStarLight = newOvStar; if (newOvStar) r.starLightIntensity = starLight;
                LightingProfiles.Changed();
            }
            EditorGUILayout.LabelField("In-system star light (space layer)", $"{PlanetStudioLighting.SpaceStarLight(sys):0.###}   (code default {PlanetStudioLighting.DerivedSpaceStarLight:0.##})");
            EditorGUILayout.LabelField("Space sky (aboard ship)", sys.spaceSkybox != null ? sys.spaceSkybox.name : "config default (Milky Way)");
            if (so != null && GUILayout.Button("Reset this system to derived values", GUILayout.Width(250))) LightingProfiles.ResetSystem(sid);

            // Global constants
            _foldGlobal = EditorGUILayout.Foldout(_foldGlobal, "Global light constants (all systems)", true);
            if (_foldGlobal)
            {
                var gs = LightingProfiles.Data.global;
                EditorGUI.BeginChangeCheck();
                float spaceL = EditorGUILayout.FloatField(new GUIContent("In-system star light (default)", "Was hard-coded 1.6 in SpaceSystemBuilder."), gs.spaceStarLight);
                bool oSurf = EditorGUILayout.Toggle("Override surface sun at Earth flux", gs.overrideSurfaceAtEarthFlux);
                float vSurf = gs.surfaceAtEarthFlux; if (oSurf) vSurf = EditorGUILayout.FloatField("  Surface sun at Earth flux", gs.overrideSurfaceAtEarthFlux ? vSurf : PlanetStudioLighting.SurfaceAtEarthFlux);
                bool oShip = EditorGUILayout.Toggle("Override cabin sun at Earth flux", gs.overrideShipAtEarthFlux);
                float vShip = gs.shipAtEarthFlux; if (oShip) vShip = EditorGUILayout.FloatField("  Cabin sun at Earth flux", gs.overrideShipAtEarthFlux ? vShip : PlanetStudioLighting.ShipAtEarthFlux);
                if (EditorGUI.EndChangeCheck())
                {
                    gs.spaceStarLight = spaceL;
                    if (oSurf && !gs.overrideSurfaceAtEarthFlux) gs.surfaceAtEarthFlux = PlanetStudioLighting.SurfaceAtEarthFlux;
                    gs.overrideSurfaceAtEarthFlux = oSurf; if (oSurf) gs.surfaceAtEarthFlux = vSurf;
                    if (oShip && !gs.overrideShipAtEarthFlux) gs.shipAtEarthFlux = PlanetStudioLighting.ShipAtEarthFlux;
                    gs.overrideShipAtEarthFlux = oShip; if (oShip) gs.shipAtEarthFlux = vShip;
                    LightingProfiles.Changed();
                }
                EditorGUILayout.LabelField("Sun formulas", $"surface {PlanetStudioLighting.SurfaceAtEarthFlux:0.##} x sqrt(flux), cabin {PlanetStudioLighting.ShipAtEarthFlux:0.##} x sqrt(flux)" + (PlanetStudioLighting.LiveSunDirector ? " (live SunDirector)" : " (SunDirector defaults)"));
                if (GUILayout.Button("Reset global constants", GUILayout.Width(180))) LightingProfiles.ResetGlobal();
            }

            if (EditorUtility.IsPersistent(sys))
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Select system asset", GUILayout.Width(150))) { Selection.activeObject = sys; EditorGUIUtility.PingObject(sys); }
                if (GUILayout.Button("Edit in Star Systems tab", GUILayout.Width(170))) XenoarchStudioWindow.OpenTab("Planets&Terrain/StarSystems");
                EditorGUILayout.EndHorizontal();
            }
            else EditorGUILayout.LabelField(" ", "Runtime-only system (not an asset): lighting overrides still apply (stored by system id).", EditorStyles.wordWrappedMiniLabel);

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Bodies: sunlight and ambient", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Surface sun = the landing scene's directional light (planets and moons). Cabin = the ship's [Sun Light] while at that body. Switch an override on to set an absolute value; otherwise the computed value (shown) is used. Ambient x multiplies the body's environment ambient and only has an effect where the environment's Apply Lighting is on.", MessageType.None);
            foreach (var b in e.bodies)
            {
                if (b.source == null || b.source.kind == CelestialKind.Star || b.source.kind == CelestialKind.Belt) continue;
                DrawBodyLightRow(galaxy, sys, b);
            }
            if (e.bodies.All(b => b.source == null || b.source.kind == CelestialKind.Star))
                EditorGUILayout.HelpBox("No bodies available yet (generated in game; enter Play to see them).", MessageType.Info);

            EditorGUILayout.Space(4);
            string path = Path.Combine(Application.streamingAssetsPath, LightingProfiles.FileName);
            EditorGUILayout.LabelField("Saved to", LightingProfiles.SavePending ? "saving..." : (File.Exists(path) ? "StreamingAssets/" + LightingProfiles.FileName : "not created yet (all values are defaults)"), EditorStyles.miniLabel);
            EditorGUILayout.LabelField("Not hooked", "Exposure: no exposure control exists in the lighting code yet, so none is offered here.", EditorStyles.miniLabel);
            if (GUILayout.Button("Edit environments (ambient, fog, sky)", GUILayout.Width(260))) XenoarchStudioWindow.OpenTab("Planets&Terrain/Environments");
        }

        static void DrawBodyLightRow(GalaxyDefinition galaxy, StarSystemDefinition sys, PlanetStudioOverviewBody b)
        {
            var l = PlanetStudioLighting.For(galaxy, b.source, sys);
            string bid = b.source.Id;
            var bo = LightingProfiles.FindBody(bid);
            var env = b.source.environment;
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(b.name, EditorStyles.boldLabel, GUILayout.Width(170));
            GUILayout.Label($"{l.view.distanceAU:0.###} AU   flux {l.view.flux:0.###}   sun {l.view.angularDiameterDeg:0.###}°   surface {l.surfaceSun:0.##}{(l.surfaceOverridden ? "*" : "")}   cabin {l.shipSun:0.##}{(l.shipOverridden ? "*" : "")}", EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            if (env == null) GUILayout.Label("env: none", EditorStyles.miniLabel);
            else
            {
                if (env.applyLighting) Swatch(env.ambientColor, 14f);
                string envText = env.applyLighting ? (env.fog ? $"fog {env.fogDensity:0.####}" : "no fog") : "lighting off";
                if (GUILayout.Button(env.name + ": " + envText, EditorStyles.miniButton, GUILayout.MaxWidth(240))) { Selection.activeObject = env; EditorGUIUtility.PingObject(env); }
            }
            EditorGUILayout.EndHorizontal();

            bool oS = bo != null && bo.overrideSurfaceSun, oC = bo != null && bo.overrideShipSun;
            float vS = bo != null ? bo.surfaceSun : l.surfaceSun, vC = bo != null ? bo.shipSun : l.shipSun, amb = bo != null ? bo.ambientScale : 1f;
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.BeginHorizontal();
            bool nS = EditorGUILayout.ToggleLeft("Surface sun", oS, GUILayout.Width(95));
            float nvS = nS ? EditorGUILayout.FloatField(oS ? vS : l.surfaceSun, GUILayout.Width(60)) : vS;
            bool nC = EditorGUILayout.ToggleLeft("Cabin sun", oC, GUILayout.Width(85));
            float nvC = nC ? EditorGUILayout.FloatField(oC ? vC : l.shipSun, GUILayout.Width(60)) : vC;
            GUILayout.Label("Ambient x", GUILayout.Width(62));
            float nAmb = EditorGUILayout.FloatField(amb, GUILayout.Width(50));
            GUILayout.FlexibleSpace();
            if (bo != null && GUILayout.Button("Reset", EditorStyles.miniButton, GUILayout.Width(50))) { LightingProfiles.ResetBody(bid); }
            EditorGUILayout.EndHorizontal();
            if (EditorGUI.EndChangeCheck())
            {
                var r = LightingProfiles.EditBody(bid);
                if (nS && !r.overrideSurfaceSun) r.surfaceSun = l.surfaceSun;
                r.overrideSurfaceSun = nS; if (nS) r.surfaceSun = Mathf.Max(0f, nvS);
                if (nC && !r.overrideShipSun) r.shipSun = l.shipSun;
                r.overrideShipSun = nC; if (nC) r.shipSun = Mathf.Max(0f, nvC);
                r.ambientScale = Mathf.Max(0f, nAmb);
                LightingProfiles.Changed();
            }
            if (!Mathf.Approximately(amb, 1f) && (env == null || !env.applyLighting))
                EditorGUILayout.LabelField(" ", "Ambient x has no effect: this body's environment has Apply Lighting off.", EditorStyles.miniLabel);
            EditorGUILayout.EndVertical();
        }
    }
}
