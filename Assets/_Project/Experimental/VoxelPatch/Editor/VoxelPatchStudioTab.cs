using System;
using System.IO;
using System.Reflection;
using DMI.Xenoarch.Experimental.VoxelPatch;
using DMI.Xenoarch.Studio;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Experimental.VoxelPatch.EditorTools
{
    /// <summary>
    /// Xenoarch Studio "Experimental / Voxel Patch" tab (10 Dec 2026, Anthony: collect the experimental work in its own Studio tab, migrate it
    /// into the regular tabs when it is done). Draws only; every button runs the existing menu item or trigger of the VoxelPatch editor tools,
    /// and every value is read from the existing code (VoxelToolProfile.TuningFor, VoxelPatchTestLoadout, the play-mode settings). Nothing here
    /// changes scenes, prefabs or runtime behaviour. Move this file's contents when the experimental work graduates.
    /// </summary>
    [InitializeOnLoad]
    static class VoxelPatchStudioTab
    {
        public const string TabId = "Experimental/VoxelPatch";
        const string Folder = "Assets/_Project/Experimental/VoxelPatch";
        const string Playtest = "Tools/Xenoarch/Experimental/Voxel Patch Playtest/";
        const string Phase0 = "Tools/Xenoarch/Experimental/Voxel Patch Phase 0/";
        const string MoonTrigger = "Temp/xenoarch_voxelpatch_moon.trigger";
        const string LastResult = "Logs/VoxelPatch/last_result.txt";
        const string ShipPrefab = Folder + "/Moon/Prefabs/Ship_Landed_Test.prefab";
        const string MoonScene = Folder + "/Scenes/VoxelPatch_TonysMoon.unity";
        static readonly Color Heading = new Color(1f, 0.663f, 0.404f);
        static readonly Color Dim = new Color(0.82f, 0.8f, 0.74f, 0.75f);

        static VoxelPatchStudioTab()
        {
            EditorApplication.delayCall += Register;
        }

        static void Register()
        {
            StudioRegistry.Register(new StudioTab
            {
                Id = TabId, Category = "Experimental", Title = "Voxel Patch", Order = 100000,
                Note = "Experimental hybrid voxel excavation (Assets/_Project/Experimental/VoxelPatch). Buttons run the existing Tools/Xenoarch/Experimental menu items. Move into the regular tabs when the work is done.",
                DrawCustom = Draw,
            });
        }

        // ---- drawing (same Foldout / Heading / Dim / HelpBox style as the Studio window) ------------------------------------
        static void Draw(VisualElement root)
        {
            Section(root, "Tony's Moon (test moon)", s =>
            {
                Row(s, "Open Tony's Moon Scene", "Opens VoxelPatch_TonysMoon (asks to save the current scene first).", () => Menu(Playtest + "Open Tony's Moon Scene"));
                Row(s, "Create Tony's Moon Scene", "Creates the scene and its materials (new files only, never overwrites).", () => Menu(Playtest + "Create Tony's Moon Scene"));
                Row(s, "Rebuild Tony's Moon Scene (dig anywhere)", "Re-configures the experimental moon scene in place; refuses if it has unsaved changes.", () =>
                {
                    if (EditorUtility.DisplayDialog("Rebuild Tony's Moon Scene", "Re-configure VoxelPatch_TonysMoon in place?", "Rebuild", "Cancel"))
                        Menu(Playtest + "Rebuild Tony's Moon Scene (dig anywhere)");
                });
                SceneExists(s, MoonScene);
            });

            Section(root, "Playtest scene", s =>
            {
                Row(s, "Open Playtest Scene", "Opens VoxelPatch_Playtest.", () => Menu(Playtest + "Open Playtest Scene"));
                Row(s, "Create Playtest Scene", "Creates the playtest scene (new files only).", () => Menu(Playtest + "Create Playtest Scene"));
            });

            Section(root, "Phase 0", s =>
            {
                Row(s, "Create Test Scene", "Creates VoxelPatch_Phase0 (new files only).", () => Menu(Phase0 + "Create Test Scene"));
                Row(s, "Run Edit-mode Test", "Phase 0 edit-mode bench (no Play).", () => Menu(Phase0 + "Run Edit-mode Test"));
                Row(s, "Run Regression Checks", "VoxelPatch regression checks (no Play).", () => Menu(Phase0 + "Run Regression Checks"));
                Row(s, "Bake Strata Texture Arrays", "Bakes the strata texture arrays.", () => Menu(Phase0 + "Bake Strata Texture Arrays"));
                Row(s, "Build Test Scene Player (Development)", "Builds a development player of the Phase 0 scene.", () =>
                {
                    if (EditorUtility.DisplayDialog("Build Test Scene Player", "Start the Phase 0 development player build?", "Build", "Cancel"))
                        Menu(Phase0 + "Build Test Scene Player (Development)");
                });
            });

            Section(root, "Seam match (moon / voxel material blend)", s =>
            {
                Info(s, "Blends the pit ground toward the moon's own look (Moon_Albedo_8k colour, smoothness, mesh normal, strata normal faded) inside a band at the moon's clip edge, following the real dig / mound contour. Off = the previous look. Applies live in Play (hotkey F1 on the test moon); changes made now are saved in PlayerPrefs and used at the next Play.");
                var state = Info(s, VoxelPatchSeamMatch.Describe());
                Action upd = () => state.text = VoxelPatchSeamMatch.Describe();
                var on = new Toggle("Seam match on (off = old look)") { value = VoxelPatchSeamMatch.Enabled };
                on.RegisterValueChangedCallback(e => { VoxelPatchSeamMatch.Enabled = e.newValue; upd(); });
                s.Add(on);
                var band = new Slider("Band width (cm)", VoxelPatchSeamMatch.BandMinM * 100f, VoxelPatchSeamMatch.BandMaxM * 100f) { value = VoxelPatchSeamMatch.BandMeters * 100f, showInputField = true, tooltip = "Measured inward from the moon's clip edge; 25 to 50 cm (default 35)." };
                band.RegisterValueChangedCallback(e => { VoxelPatchSeamMatch.BandMeters = e.newValue / 100f; upd(); });
                s.Add(band);
                var str = new Slider("Strength", 0f, 1f) { value = VoxelPatchSeamMatch.Strength, showInputField = true, tooltip = "0 = no blend, 1 = the pit ground reaches the moon's look at the clip edge." };
                str.RegisterValueChangedCallback(e => { VoxelPatchSeamMatch.Strength = e.newValue; upd(); });
                s.Add(str);
                var wall = new Slider("Steep walls keep blend", 0f, 1f) { value = VoxelPatchSeamMatch.WallBlend, showInputField = true, tooltip = "Share of the blend applied on steep walls (0 = wall rock untouched, 1 = walls blend like flat ground)." };
                wall.RegisterValueChangedCallback(e => { VoxelPatchSeamMatch.WallBlend = e.newValue; upd(); });
                s.Add(wall);
                var smooth = new Slider("Moon smoothness at the edge", 0f, 1f) { value = VoxelPatchSeamMatch.MoonSmoothness, showInputField = true, tooltip = "SGT writes smoothness 0 for the moon unless a biome sets it." };
                smooth.RegisterValueChangedCallback(e => { VoxelPatchSeamMatch.MoonSmoothness = e.newValue; upd(); });
                s.Add(smooth);
                var planet = new Toggle("Planet-fixed strata uvs (sub-toggle)") { value = VoxelPatchSeamMatch.PlanetStrata, tooltip = "Strata triplanar uvs live in the moon-fixed frame, so they cannot swim if the moon is re-posed. Same look while it stays put." };
                planet.RegisterValueChangedCallback(e => { VoxelPatchSeamMatch.PlanetStrata = e.newValue; upd(); });
                s.Add(planet);
                Row(s, "Reset to defaults", "On, 35 cm band, strength 1, steep walls 0.3, moon smoothness 0, planet-fixed strata on.", () =>
                {
                    VoxelPatchSeamMatch.ResetDefaults();
                    on.SetValueWithoutNotify(VoxelPatchSeamMatch.Enabled); band.SetValueWithoutNotify(VoxelPatchSeamMatch.BandMeters * 100f); str.SetValueWithoutNotify(VoxelPatchSeamMatch.Strength);
                    wall.SetValueWithoutNotify(VoxelPatchSeamMatch.WallBlend); smooth.SetValueWithoutNotify(VoxelPatchSeamMatch.MoonSmoothness); planet.SetValueWithoutNotify(VoxelPatchSeamMatch.PlanetStrata); upd();
                });
            });

            Section(root, "Pit checks", s =>
            {
                var status = Info(s, LastResultText());
                Action<string> run = what =>
                {
                    if (File.Exists(MoonTrigger)) { status.text = "A moon trigger is already pending; try again in a moment."; return; }
                    File.WriteAllText(MoonTrigger, what);
                    status.text = "Requested " + what + "; result appears in " + LastResult + ".";
                };
                Row(s, "Pit Variants (pitvariants)", "Compiles the pit material's shader variants and reports errors. No Play.", () => run("pitvariants"));
                Row(s, "Pit Render (pitrender)", "Renders the pit material in the editor and reports. No Play.", () => run("pitrender"));
                Row(s, "Refresh result", "Re-reads " + LastResult + ".", () => status.text = LastResultText());
            });

            Section(root, "Tool tuning (VoxelToolProfile.TuningFor, read-only)", s =>
            {
                Info(s, string.Format("{0,-12} {1,6} {2,9} {3,8} {4,8} {5,7} {6,6}", "tool", "power", "head max", "hardMin", "hardMax", "chunks", "fans"));
                foreach (var k in new[] { VoxelToolKind.Excavator, VoxelToolKind.FreeBrush, VoxelToolKind.FineFocus, VoxelToolKind.Brush, VoxelToolKind.Burster })
                {
                    var t = VoxelToolProfile.TuningFor(k);
                    string head = float.IsInfinity(t.maxRadius) || t.maxRadius >= float.MaxValue ? "none" : t.maxRadius.ToString("0.##") + " m";
                    var l = Info(s, string.Format("{0,-12} x{1,-5:0.##} {2,9} {3,8} {4,8} {5,7:0.##} {6,6}",
                        k == VoxelToolKind.FreeBrush ? "Free dig" : k.ToString(), t.powerScale, head,
                        t.hardMin > 0f ? t.hardMin.ToString("0.#") : "-", t.hardMax > 0f ? t.hardMax.ToString("0.#") : "-", t.chunkScale, t.fanBeam ? "yes" : "no"));
                    l.style.color = Color.white;
                }
                Info(s, "Hardness window: the tool only affects voxels whose class hardness is within hardMin..hardMax ('-' = no limit). Upgrade Mk levels scale head size and reach.");
            });

            Section(root, "Test mode: loadout, vendor, stations, landed ship", s =>
            {
                Info(s, "Test loadout (VoxelPatchTestLoadout): New Test All, upgrades start at 0 (capacity upgrades stay maxed), credits set to " + TestCredits().ToString("N0") + ", upgrade ingredients topped up. Runs once per session.");
                Info(s, "Vendor (VoxelPatchTestVendor): Equipment Supplier pillar by the landed ship's ramp, or beside the player if the ship could not be placed.");
                Info(s, "Landed ship (VoxelPatchTestShip): copy of Mark_1_StandMode saved as " + ShipPrefab + (File.Exists(ShipPrefab) ? " (present)" : " (not found)") + ". Landed, ramp usable, onboard Engineering Hub / crafting / research hooked up, takeoff locked.");
                Info(s, "No settings are exposed here; these are set in code.");
            });

            Section(root, "Play-mode start", s =>
            {
                var mode = Info(s, "");
                Action refresh = () =>
                {
                    bool f = EditorPrefs.GetBool("DMI.Xenoarch.PlayFromBootstrap", true);
                    var start = EditorSceneManager.playModeStartScene;
                    mode.text = "Xenoarch/Play Mode: " + (f ? "Full Flow (from Bootstrap)" : "Quick Play (open scene)")
                        + "\nCurrent Play start scene: " + (start != null ? start.name : "open scene (direct)")
                        + "\nActive scene: " + SceneManager.GetActiveScene().name;
                };
                refresh();
                var r = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, marginBottom = 2 } };
                Btn(r, "Use Full Flow", "Xenoarch/Play Mode/Full Flow (from Bootstrap): Play starts Bootstrap -> Main Menu.", () => { Menu("Xenoarch/Play Mode/Full Flow (from Bootstrap)"); refresh(); });
                Btn(r, "Use Quick Play", "Xenoarch/Play Mode/Quick Play (open scene): Play starts the open scene directly.", () => { Menu("Xenoarch/Play Mode/Quick Play (open scene)"); refresh(); });
                Btn(r, "Refresh", "Re-reads the play-mode settings.", refresh);
                s.Add(r);
                Info(s, "Note: in Quick Play, VoxelPatchPlaytestTool makes Play start the open playtest or Tony's Moon scene directly. In Full Flow it leaves Bootstrap -> Main Menu alone, and the moon is reached with TEST: MOON DIG. Direct Play of the test moon scene also applies the test loadout (Editor only, saves suppressed).");
            });
        }

        // ---- helpers --------------------------------------------------------------------------------------------------------
        static void Section(VisualElement root, string title, Action<VisualElement> fill)
        {
            var fold = new Foldout { text = title, value = true };
            var t = fold.Q<Toggle>(); if (t != null) t.style.color = Heading;
            fill(fold);
            root.Add(fold);
        }

        static void Row(VisualElement parent, string text, string tip, Action a)
        {
            var r = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            Btn(r, text, tip, a);
            parent.Add(r);
        }

        static void Btn(VisualElement parent, string text, string tip, Action a)
        {
            parent.Add(new Button(a) { text = text, tooltip = tip });
        }

        static Label Info(VisualElement parent, string text)
        {
            var l = new Label(text);
            l.style.color = Dim; l.style.whiteSpace = WhiteSpace.Normal; l.style.marginBottom = 2;
            parent.Add(l);
            return l;
        }

        static void SceneExists(VisualElement parent, string path) => Info(parent, Path.GetFileName(path) + (File.Exists(path) ? " exists." : " is missing."));

        static void Menu(string path)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogWarning("[VoxelPatch Studio] Not while in Play mode: " + path); return; }
            if (!EditorApplication.ExecuteMenuItem(path)) Debug.LogWarning("[VoxelPatch Studio] Menu item not found: " + path);
        }

        static string LastResultText()
        {
            try { return File.Exists(LastResult) ? "Last result: " + File.ReadAllText(LastResult).Trim() : "No result yet (" + LastResult + ")."; }
            catch (Exception e) { return "Could not read " + LastResult + ": " + e.Message; }
        }

        /// <summary>VoxelPatchTestLoadout.TestCredits, read by reflection so a rename there never breaks the Studio tab.</summary>
        static int TestCredits()
        {
            var t = StudioTypes.Find("DMI.Xenoarch.Experimental.VoxelPatch.Moon.VoxelPatchTestLoadout");
            var f = t?.GetField("TestCredits", BindingFlags.Public | BindingFlags.Static);
            return f != null && f.GetValue(null) is int v ? v : 0;
        }
    }
}
