#if UNITY_EDITOR
// TEMP (ZEN-166): Editor-only main-menu shortcut to the Tony's Moon dig-anywhere test scene. Delete this file (and its .meta) to remove it.
// No production file is changed: the button is injected into the existing MainMenu UI Toolkit tree from outside, and the test scene is
// loaded with EditorSceneManager.LoadSceneAsyncInPlayMode, so Build Settings stay untouched.
using System.IO;
using System.Reflection;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// TEMP, Editor only. Adds a "TEST: MOON DIG" button (with a "TEMP" badge, same style as New Test All's "Test" badge) directly after
    /// Quit on the main menu, and re-adds it whenever MainMenuPlaceholder.ShowMain rebuilds the column (for example after Settings).
    /// Click: saves off (XenoarchRuntime.SuppressSaves) + a throw-away session (GameSession.StartNewGame, session marked active as the
    /// game's direct-play path does) + the loading screen (SceneLoader.CoverCurrentScene) + the experimental moon scene loaded in Play mode.
    /// Never touches the save folder: New Game / ClearDevSaves is NOT used, and every write goes through XenoarchRuntime.SaveGame,
    /// which returns early while SuppressSaves is set (F5, autosave, pause-menu save).
    /// </summary>
    [InitializeOnLoad]
    static class VoxelPatchMoonMenuButton
    {
        const string ScenePath = "Assets/_Project/Experimental/VoxelPatch/Scenes/VoxelPatch_TonysMoon.unity";
        const string ButtonName = "xa-temp-moon-dig";
        const string ButtonText = "TEST: MOON DIG";
        const string Badge = "TEMP";
        const string Icon = "ui-equipment";          // existing pack icon (USS class xa-icon--ui-equipment); no new style
        const int PollEveryFrames = 6;               // about 10 Hz is plenty for a menu

        static MainMenuPlaceholder _menu;
        static int _frame;
        static bool _armedSuppress;                  // true only while WE turned SuppressSaves on
        static FieldInfo _sessionActiveField;

        static VoxelPatchMoonMenuButton()
        {
            // Domain reload is disabled in this project, so hook once per domain and keep the hooks cheap.
            EditorApplication.update += Poll;
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        static void OnPlayMode(PlayModeStateChange s)
        {
            if (s == PlayModeStateChange.EnteredPlayMode) { SceneManager.sceneLoaded -= OnSceneLoaded; SceneManager.sceneLoaded += OnSceneLoaded; }
            else if (s == PlayModeStateChange.ExitingPlayMode) { SceneManager.sceneLoaded -= OnSceneLoaded; _armedSuppress = false; _menu = null; }
        }

        // Back on the main menu after the test session (Esc > Main menu): saves are real again, so Continue / a real game still save.
        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!_armedSuppress || scene.name != SceneNames.MainMenu) return;
            XenoarchRuntime.SuppressSaves = false;
            _armedSuppress = false;
        }

        // ---- injection -------------------------------------------------------------------------------------------------------

        static void Poll()
        {
            if (!Application.isPlaying) return;
            if (++_frame % PollEveryFrames != 0) return;
            if (SceneManager.GetActiveScene().name != SceneNames.MainMenu) { _menu = null; return; }
            if (_menu == null) _menu = Object.FindAnyObjectByType<MainMenuPlaceholder>();
            if (_menu == null || !_menu.TryGetComponent(out UIDocument doc)) return;
            var root = doc.rootVisualElement;
            if (root == null || root.Q(ButtonName) != null) return;       // already there (ShowMain has not rebuilt the column)
            var quit = FindQuitButton(root);
            if (quit == null || quit.parent == null) return;              // another screen (Settings, Load Game...) is showing
            Inject(quit);
        }

        static Button FindQuitButton(VisualElement root)
        {
            // MenuScreens.GlyphButton: Button > [glyph, Label "xa-button__label"]. The main menu's Quit label reads "QUIT".
            foreach (var l in root.Query<Label>(className: "xa-button__label").ToList())
                if (l.text == "QUIT" && l.parent is Button b) return b;
            return null;
        }

        static void Inject(Button quit)
        {
            var parent = quit.parent;
            var b = MenuScreens.ColumnButton(parent, ButtonText, Icon, OnClick, true, Badge);   // same builder + "xa-button" class as the real buttons
            b.name = ButtonName;
            b.RemoveFromHierarchy();
            parent.Insert(parent.IndexOf(quit) + 1, b);                                      // directly after Quit
        }

        // ---- click -----------------------------------------------------------------------------------------------------------

        static void OnClick()
        {
            var rt = XenoarchRuntime.Instance;
            var session = XenoarchRuntime.Session;
            var loader = XenoarchRuntime.Scenes;
            if (rt == null || session == null || loader == null || loader.IsLoading) return;   // same "Busy" guard as the real buttons
            if (!File.Exists(ScenePath)) { Debug.LogError($"[VoxelPatch TEMP] Test scene not found: {ScenePath}"); return; }
            _sessionActiveField ??= typeof(XenoarchRuntime).GetField("_sessionActive", BindingFlags.Instance | BindingFlags.NonPublic);
            if (_sessionActiveField == null) { Debug.LogError("[VoxelPatch TEMP] XenoarchRuntime._sessionActive not found (renamed?); nothing started."); return; }

            // 1) Saves off first, so nothing below or in the test scene can ever write a slot (F5, autosave, pause-menu Save).
            XenoarchRuntime.SuppressSaves = true;
            _armedSuppress = true;

            // 2) Throw-away session, as the game does on direct Play (XenoarchRuntime.Start): fresh in-memory state, no disk access,
            //    then mark it active so the Esc menu, tool wheel, objectives and HUDs run. (NOT NewGame: that deletes dev saves.)
            session.StartNewGame();
            session.Location.sceneName = Path.GetFileNameWithoutExtension(ScenePath);
            _sessionActiveField.SetValue(rt, true);

            // 3) + 4) Load the scene in Play mode (it is not in Build Settings), then put the loading screen over it. The cover is
            //    started once the scene is active so it tracks THIS scene's shaders and gates, exactly like direct Play.
            var op = EditorSceneManager.LoadSceneAsyncInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            if (op == null)
            {
                Debug.LogError("[VoxelPatch TEMP] LoadSceneAsyncInPlayMode returned null; test session not started.");
                XenoarchRuntime.SuppressSaves = false; _armedSuppress = false; _sessionActiveField.SetValue(rt, false);
                return;
            }
            Debug.Log($"[VoxelPatch TEMP] Moon dig test: loading {ScenePath} (saves suppressed, throw-away session).");
            op.completed += _ => XenoarchRuntime.Scenes?.CoverCurrentScene();
        }
    }
}
#endif