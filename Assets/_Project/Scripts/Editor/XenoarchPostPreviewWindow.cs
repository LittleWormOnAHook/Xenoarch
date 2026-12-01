using System.Reflection;
using DMI.Xenoarch.SpaceFlight;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Edit Mode live preview of Interior / 1P Helm / 3P Space volume profiles. Spawns a hidden
    /// HideAndDontSave global Volume so the Scene and Game views update as sliders are dragged,
    /// without dirtying Ship_Starter or any other scene.
    /// </summary>
    public sealed class XenoarchPostPreviewWindow : EditorWindow
    {
        enum Mode { Off, Interior, Helm1P, Space3P }

        Mode _mode = Mode.Off;
        Vector2 _scroll;
        UnityEditor.Editor _profileEditor;
        VolumeProfile _editorTarget;
        static GameObject _previewGo;
        static Volume _previewVolume;

        [MenuItem("Xenoarch/Post-Processing/Preview Switcher")]
        public static void Open()
        {
            var w = GetWindow<XenoarchPostPreviewWindow>(false, "Post Preview", true);
            w.minSize = new Vector2(360f, 280f);
            w.Show();
        }

        [InitializeOnLoadMethod]
        static void HookPlayMode()
        {
            EditorApplication.playModeStateChanged -= OnPlayMode;
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        static void OnPlayMode(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode || state == PlayModeStateChange.EnteredPlayMode)
                DestroyPreview();
        }

        void OnDisable()
        {
            ReleaseEditor();
            DestroyPreview();
        }

        void OnDestroy()
        {
            ReleaseEditor();
            DestroyPreview();
        }

        void OnGUI()
        {
            EditorGUILayout.LabelField("Edit Mode Post-Processing Preview", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Pick a mode to preview that Volume Profile in the Scene and Game views. " +
                "The preview volume is hidden and never saved into a scene.\n\n" +
                "Interior inspects the authored VP_CC_Profile_A_2018 (slider edits save to that asset). " +
                "1P Helm and 3P Space edit VP_Ship_1PHelm / VP_Ship_3PSpace, which also apply at runtime across every scene.",
                MessageType.Info);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Ensure Default Profiles"))
                {
                    XenoarchPostProfiles.Ensure(true);
                    Repaint();
                }
                if (GUILayout.Button("Enable Scene View Post Processing"))
                    EnableSceneViewPost();
            }

            EditorGUILayout.Space(6f);
            using (new EditorGUILayout.HorizontalScope())
            {
                ModeButton(Mode.Off, "Off");
                ModeButton(Mode.Interior, "Interior");
                ModeButton(Mode.Helm1P, "1P Helm");
                ModeButton(Mode.Space3P, "3P Space");
            }

            var profile = ProfileFor(_mode);
            if (_mode != Mode.Off && profile == null)
            {
                EditorGUILayout.HelpBox(
                    "That profile slot is empty. Click Ensure Default Profiles, or assign the Volume Profile on SpaceFlightSettings → Post Process.",
                    MessageType.Warning);
                ReleaseEditor();
                return;
            }

            if (_mode == Mode.Off)
            {
                ReleaseEditor();
                return;
            }

            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField("Active profile", profile != null ? profile.name : "(none)", EditorStyles.miniBoldLabel);
            if (profile == null) return;

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            var editor = GetEditor(profile);
            if (editor != null)
            {
                EditorGUI.BeginChangeCheck();
                editor.OnInspectorGUI();
                if (EditorGUI.EndChangeCheck())
                {
                    EditorUtility.SetDirty(profile);
                    SceneView.RepaintAll();
                    InternalEditorUtility.RepaintAllViews();
                }
            }
            EditorGUILayout.EndScrollView();
        }

        void ModeButton(Mode mode, string label)
        {
            var was = GUI.backgroundColor;
            if (_mode == mode) GUI.backgroundColor = new Color(0.45f, 0.85f, 0.82f, 1f);
            if (GUILayout.Toggle(_mode == mode, label, "Button"))
            {
                if (_mode != mode)
                {
                    _mode = mode;
                    ApplyMode();
                }
            }
            GUI.backgroundColor = was;
        }

        void ApplyMode()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                DestroyPreview();
                return;
            }
            if (_mode == Mode.Off)
            {
                DestroyPreview();
                SceneView.RepaintAll();
                InternalEditorUtility.RepaintAllViews();
                return;
            }

            var profile = ProfileFor(_mode);
            if (profile == null)
            {
                DestroyPreview();
                return;
            }

            EnsurePreview();
            _previewVolume.sharedProfile = profile;
            _previewVolume.enabled = true;
            _previewVolume.weight = 1f;
            _previewVolume.priority = 100f;
            _previewVolume.isGlobal = true;
            EnableSceneViewPost();
            SceneView.RepaintAll();
            InternalEditorUtility.RepaintAllViews();
        }

        static VolumeProfile ProfileFor(Mode mode)
        {
            var settings = AssetDatabase.LoadAssetAtPath<SpaceFlightSettings>(XenoarchPostProfiles.SettingsPath);
            var p = settings != null ? settings.postProcess : null;
            if (p == null) return null;
            switch (mode)
            {
                case Mode.Interior: return p.interiorVolumeProfile;
                case Mode.Helm1P: return p.helm1PVolumeProfile;
                case Mode.Space3P: return p.space3PVolumeProfile;
                default: return null;
            }
        }

        static void EnsurePreview()
        {
            if (_previewGo != null && _previewVolume != null) return;
            DestroyPreview();
            _previewGo = new GameObject("[Xenoarch Post Preview]")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            _previewVolume = _previewGo.AddComponent<Volume>();
            _previewVolume.hideFlags = HideFlags.HideAndDontSave;
            _previewVolume.isGlobal = true;
            _previewVolume.priority = 100f;
            _previewVolume.weight = 1f;
        }

        static void DestroyPreview()
        {
            if (_previewGo != null)
            {
                Object.DestroyImmediate(_previewGo);
                _previewGo = null;
                _previewVolume = null;
            }
        }

        static void EnableSceneViewPost()
        {
            var sv = SceneView.lastActiveSceneView;
            if (sv == null) return;
            object state = sv.sceneViewState;
            var typ = state.GetType();
            foreach (var name in new[] { "postProcessingEnabled", "imageEffectsEnabled", "fxEnabled", "showImageEffects" })
            {
                var prop = typ.GetProperty(name);
                if (prop == null || !prop.CanWrite || prop.PropertyType != typeof(bool)) continue;
                prop.SetValue(state, true);
                sv.sceneViewState = (SceneView.SceneViewState)state;
                break;
            }
            sv.Repaint();
        }

        UnityEditor.Editor GetEditor(VolumeProfile profile)
        {
            if (profile == null)
            {
                ReleaseEditor();
                return null;
            }
            if (_profileEditor != null && _editorTarget == profile) return _profileEditor;
            ReleaseEditor();
            _profileEditor = UnityEditor.Editor.CreateEditor(profile);
            _editorTarget = profile;
            return _profileEditor;
        }

        void ReleaseEditor()
        {
            if (_profileEditor != null)
            {
                DestroyImmediate(_profileEditor);
                _profileEditor = null;
                _editorTarget = null;
            }
        }
    }
}
