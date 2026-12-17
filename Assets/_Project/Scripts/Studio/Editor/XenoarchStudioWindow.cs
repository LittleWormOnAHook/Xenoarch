using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.ShortcutManagement;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace DMI.Xenoarch.Studio.EditorTools
{
    /// <summary>
    /// Xenoarch Studio: one window for every system's tunables, usable in Edit mode and in Play.
    /// Tabs come from <see cref="StudioRegistry"/>; fields are discovered by reflection.
    /// </summary>
    public sealed class XenoarchStudioWindow : EditorWindow
    {
        static readonly Color Heading = new Color(1f, 0.663f, 0.404f);
        static readonly Color Teal = new Color(0.408f, 0.875f, 0.839f);
        static readonly Color Dim = new Color(0.82f, 0.8f, 0.74f, 0.75f);

        [SerializeField] string _tabId;
        [SerializeField] int _targetIndex;
        [SerializeField] bool _wide;
        [SerializeField] string _search = "";

        VisualElement _nav, _content;
        readonly List<Action> _refreshers = new List<Action>();
        readonly Dictionary<string, bool> _foldState = new Dictionary<string, bool>();

        [MenuItem("Tools/Xenoarch Studio", priority = 2000)]
        [MenuItem("Xenoarch/Studio", priority = 0)]
        public static void Open()
        {
            var w = GetWindow<XenoarchStudioWindow>();
            w.titleContent = new GUIContent("Xenoarch Studio");
            w.minSize = new Vector2(760, 420);
            w.Show();
            w.Focus();
        }

        /// <summary>Opens the window on a specific tab (used by the deprecated Planet and Moon Studio window and cross-tab links).</summary>
        public static void OpenTab(string tabId)
        {
            Open();
            var w = GetWindow<XenoarchStudioWindow>();
            if (!string.IsNullOrEmpty(tabId) && StudioRegistry.Find(tabId) != null) { w._tabId = tabId; w._targetIndex = 0; }
            w.BuildNav();
            w.BuildContent();
        }

        /// <summary>
        /// F12 (default, changeable in Studio Settings): open and focus the window, or close it if it already has focus.
        /// The Shortcut covers edit mode and editor-focused Play; <see cref="PollHotkey"/> covers Play with the Game view focused.
        /// </summary>
        [Shortcut("Xenoarch/Toggle Studio", KeyCode.F12)]
        public static void Toggle()
        {
            if (EditorApplication.timeSinceStartup - _lastToggle < 0.12) return;
            _lastToggle = EditorApplication.timeSinceStartup;
            if (HasOpenInstances<XenoarchStudioWindow>())
            {
                var w = GetWindow<XenoarchStudioWindow>(false, "Xenoarch Studio", false);
                if (focusedWindow == w) w.Close();
                else w.Focus();
            }
            else Open();
        }

        static double _lastToggle;
        static bool _hotkeyHeld;

        /// <summary>Called from editor update so F12 still fires when the Game view has focus in Play.</summary>
        public static void PollHotkey()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (EditorGUIUtility.editingTextField) return;
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null) return;
            var key = UnityEngine.InputSystem.Key.F12;
            var lib = StudioPresetLibrary.Active;
            if (lib != null) key = lib.runtimeToggleKey;
            if (key == UnityEngine.InputSystem.Key.None) return;
            bool mods = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed
                        || kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed
                        || kb.leftAltKey.isPressed || kb.rightAltKey.isPressed
                        || kb.leftMetaKey.isPressed || kb.rightMetaKey.isPressed;
            bool down = kb[key].isPressed;
            bool want = down && !mods;
            if (want && !_hotkeyHeld) Toggle();
            _hotkeyHeld = want;
        }

        void OnEnable()
        {
            EditorApplication.playModeStateChanged += OnPlayMode;
            Undo.undoRedoPerformed += RefreshValues;
        }

        void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayMode;
            Undo.undoRedoPerformed -= RefreshValues;
        }

        void OnPlayMode(PlayModeStateChange s)
        {
            if (s == PlayModeStateChange.EnteredPlayMode || s == PlayModeStateChange.EnteredEditMode)
            { StudioFieldBuilder.ClearCache(); BuildNav(); BuildContent(); }
        }

        void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();

            var bar = new Toolbar();
            var title = new Label("XENOARCH STUDIO");
            title.style.unityFontStyleAndWeight = FontStyle.Bold; title.style.color = Heading;
            title.style.marginLeft = 6; title.style.marginRight = 12; title.style.unityTextAlign = TextAnchor.MiddleLeft;
            bar.Add(title);
            var search = new ToolbarSearchField { value = _search };
            search.style.flexGrow = 1;
            search.RegisterValueChangedCallback(e => { _search = e.newValue ?? ""; BuildNav(); BuildContent(); });
            bar.Add(search);
            var wide = new ToolbarToggle { text = "Wide ranges", value = _wide, tooltip = "Sliders use the Extreme range (typed values are never clamped)." };
            wide.RegisterValueChangedCallback(e => { _wide = e.newValue; BuildContent(); });
            bar.Add(wide);
            bar.Add(new ToolbarButton(() => { StudioFieldBuilder.ClearCache(); BuildNav(); BuildContent(); }) { text = "Refresh" });
            root.Add(bar);

            var split = new TwoPaneSplitView(0, 240, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1;
            var navScroll = new ScrollView(ScrollViewMode.Vertical);
            _nav = navScroll.contentContainer;
            var contentScroll = new ScrollView(ScrollViewMode.Vertical);
            contentScroll.style.paddingLeft = 8; contentScroll.style.paddingRight = 8;
            _content = contentScroll.contentContainer;
            split.Add(navScroll);
            split.Add(contentScroll);
            root.Add(split);

            BuildNav();
            BuildContent();
            root.schedule.Execute(() => { if (Application.isPlaying) RefreshValues(); }).Every(750);
        }

        // ---- navigation ---------------------------------------------------------------------------------------
        bool TabMatches(StudioTab tab)
        {
            if (string.IsNullOrEmpty(_search)) return true;
            if (tab.Title.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0 || tab.Category.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (tab.IsStub) return false;
            var t = tab.ResolveTargets();
            return t.Count > 0 && tab.Fields(t[0]).Any(f => f.Matches(_search));
        }

        void BuildNav()
        {
            if (_nav == null) return;
            _nav.Clear();
            var tabs = StudioRegistry.All.Where(TabMatches).ToList();
            if (string.IsNullOrEmpty(_tabId) || StudioRegistry.Find(_tabId) == null) _tabId = tabs.FirstOrDefault()?.Id;
            foreach (var cat in tabs.Select(t => t.Category).Distinct())
            {
                var fold = new Foldout { text = cat.ToUpperInvariant(), value = !_foldState.TryGetValue("nav:" + cat, out var open) || open };
                fold.RegisterValueChangedCallback(e => { if (e.target == fold) _foldState["nav:" + cat] = e.newValue; });
                fold.Q<Toggle>().style.color = Heading;
                foreach (var tab in tabs.Where(t => t.Category == cat))
                {
                    var tabRef = tab;
                    var b = new Button(() => { _tabId = tabRef.Id; _targetIndex = 0; BuildNav(); BuildContent(); })
                    { text = tab.Title + (tab.IsStub ? "  (planned)" : "") };
                    b.style.unityTextAlign = TextAnchor.MiddleLeft;
                    b.style.marginLeft = 0; b.style.marginRight = 2;
                    if (tab.Id == _tabId) { b.style.backgroundColor = new Color(Teal.r, Teal.g, Teal.b, 0.35f); b.style.unityFontStyleAndWeight = FontStyle.Bold; }
                    if (tab.IsStub) b.style.color = Dim;
                    fold.Add(b);
                }
                _nav.Add(fold);
            }
        }

        // ---- content ------------------------------------------------------------------------------------------
        void BuildContent()
        {
            if (_content == null) return;
            _content.Clear();
            _refreshers.Clear();
            var tab = string.IsNullOrEmpty(_tabId) ? null : StudioRegistry.Find(_tabId);
            if (tab == null) { _content.Add(new Label("No tab selected.")); return; }

            var h = new Label(tab.Category + "  /  " + tab.Title);
            h.style.fontSize = 16; h.style.unityFontStyleAndWeight = FontStyle.Bold; h.style.color = Heading; h.style.marginTop = 6;
            _content.Add(h);
            if (!string.IsNullOrEmpty(tab.Note)) { var n = new Label(tab.Note); n.style.color = Dim; n.style.whiteSpace = WhiteSpace.Normal; n.style.marginBottom = 4; _content.Add(n); }

            if (tab.IsStub) { _content.Add(new HelpBox("Planned system: this tab fills in when the system has settings.", HelpBoxMessageType.Info)); return; }

            if (tab.DrawCustom != null) { tab.DrawCustom(_content); return; }   // custom tab (e.g. Experimental), drawn by its own code

            var targets = tab.ResolveTargets();
            if (targets.Count == 0)
            {
                _content.Add(new HelpBox(Application.isPlaying ? "Nothing to edit in the running game." : "No targets found (scene components appear when their scene is open or in Play).", HelpBoxMessageType.Info));
                if (tab.Id == "Rendering/PlexstoneGlassFXProfile" && !Application.isPlaying)
                    _content.Add(new Button(() => { Debug.Log("[Studio] " + XenoarchStudioEditorHooks.CreateGlassProfile()); StudioFieldBuilder.ClearCache(); BuildContent(); })
                    { text = "Create Glass Profile from Mark_1 (current values) and assign it" });
                return;
            }
            _targetIndex = Mathf.Clamp(_targetIndex, 0, targets.Count - 1);
            var target = targets[_targetIndex];

            // target row
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginBottom = 4 } };
            if (targets.Count > 1)
            {
                var names = targets.Select((t, i) => i + ": " + t.name).ToList();
                var pop = new PopupField<string>("Target", names, _targetIndex);
                pop.style.flexGrow = 1;
                pop.RegisterValueChangedCallback(e => { _targetIndex = names.IndexOf(e.newValue); BuildContent(); });
                row.Add(pop);
            }
            var of = new ObjectField { objectType = target.GetType(), value = target, allowSceneObjects = true };
            of.SetEnabled(false); of.style.flexGrow = 1;
            row.Add(of);
            row.Add(new Button(() => { EditorGUIUtility.PingObject(target); Selection.activeObject = target; }) { text = "Select" });
            _content.Add(row);

            string ro = StudioProtection.ReadOnlyReason(tab, target);
            if (ro != null) _content.Add(new HelpBox("Read-only: " + ro, HelpBoxMessageType.Warning));
            else if (StudioProtection.IsRuntimeOnly(target)) _content.Add(new HelpBox("Play mode, scene object: changes are live but are lost when Play stops.", HelpBoxMessageType.Info));
            else if (Application.isPlaying && EditorUtility.IsPersistent(target)) _content.Add(new HelpBox("Play mode: this is an asset, so edits are kept after Play stops.", HelpBoxMessageType.Info));

            if (ro == null) StudioSession.Touch(tab, target);
            _content.Add(BuildActions(tab, target, ro == null));

            var fields = tab.Fields(target).Where(f => f.Matches(_search) || string.IsNullOrEmpty(_search)
                                                       || tab.Title.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (fields.Count == 0) { _content.Add(new Label("No fields" + (string.IsNullOrEmpty(_search) ? "." : " match the search."))); return; }
            bool many = fields.Count > 60;
            foreach (var sec in fields.Select(f => f.Section).Distinct())
            {
                string key = tab.Id + "|" + sec;
                var fold = new Foldout { text = sec, value = _foldState.TryGetValue(key, out var o) ? o : (!many || !string.IsNullOrEmpty(_search)) };
                fold.RegisterValueChangedCallback(e => { if (e.target == fold) _foldState[key] = e.newValue; });
                fold.Q<Toggle>().style.color = Heading;
                fold.Q<Toggle>().style.unityFontStyleAndWeight = FontStyle.Bold;
                foreach (var f in fields.Where(x => x.Section == sec))
                    fold.Add(FieldRow(tab, target, f, ro == null));
                _content.Add(fold);
            }
        }

        VisualElement BuildActions(StudioTab tab, Object target, bool editable)
        {
            var box = new VisualElement();
            var r1 = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, marginBottom = 2 } };
            void Btn(VisualElement parent, string text, string tip, Action a)
            {
                var b = new Button(a) { text = text, tooltip = tip };
                b.SetEnabled(editable);
                parent.Add(b);
            }
            Btn(r1, "Default", "Back to the Default snapshot (your values when Studio first saw this).", () => Done(StudioSession.ApplyPreset(tab, target, StudioSession.Default), "Default"));
            Btn(r1, "Subtle", StudioSession.IsGeneratedPreset(tab, target, StudioSession.Subtle) ? "Generated: amounts x Subtle scale. Save your own with 'Save as'." : "Saved Subtle preset.",
                () => Done(StudioSession.ApplyPreset(tab, target, StudioSession.Subtle), "Subtle"));
            Btn(r1, "Extreme", StudioSession.IsGeneratedPreset(tab, target, StudioSession.Extreme) ? "Generated: amounts x Extreme scale. Save your own with 'Save as'." : "Saved Extreme preset.",
                () => Done(StudioSession.ApplyPreset(tab, target, StudioSession.Extreme), "Extreme"));
            var custom = StudioPresetLibrary.Active.CustomPresetNames(tab.Key(target));
            foreach (var c in custom) { var cn = c; Btn(r1, cn, "Saved preset", () => Done(StudioSession.ApplyPreset(tab, target, cn), cn)); }
            Btn(r1, "Revert", "Back to the values when this tab was first opened this session.", () => Done(StudioSession.RevertToSnapshot(tab, target), "Revert"));
            Btn(r1, "Snapshot", "Take a new session snapshot (Revert returns here).", () => { StudioSession.TakeSnapshot(tab, target); ShowNotification(new GUIContent("Snapshot taken")); });
            var save = new Button(() =>
            {
                string msg;
                if (!Application.isPlaying && target is Component c && !EditorUtility.IsPersistent(c))
                { if (c.gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(c.gameObject.scene); msg = "Scene object: save the scene to keep it."; }
                else msg = StudioSession.Save(tab, target);
                ShowNotification(new GUIContent(msg));
            }) { text = "Save", tooltip = "Write the asset to disk (players: write overrides)." };
            save.SetEnabled(editable);
            save.style.unityFontStyleAndWeight = FontStyle.Bold;
            r1.Add(save);
            box.Add(r1);

            var r2 = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginBottom = 6 } };
            var presetName = new TextField("Save as preset") { value = "" };
            presetName.style.flexGrow = 1;
            r2.Add(presetName);
            Btn(r2, "Save", "Save the current values as this preset (Default / Subtle / Extreme or a new name).", () =>
            {
                var n = (presetName.value ?? "").Trim();
                if (n.Length == 0) return;
                if (n == StudioSession.Default && !EditorUtility.DisplayDialog("Xenoarch Studio", "Replace the Default snapshot with the current values?", "Replace", "Cancel")) return;
                StudioSession.SaveCurrentAsPreset(tab, target, n);
                BuildContent();
            });
            box.Add(r2);
            return box;
        }

        void Done(int changed, string what)
        {
            ShowNotification(new GUIContent(what + ": " + changed + " value(s) changed"));
            RefreshValues();
        }

        void RefreshValues()
        {
            foreach (var r in _refreshers) { try { r(); } catch (Exception) { } }
        }

        // ---- field rows ---------------------------------------------------------------------------------------
        VisualElement FieldRow(StudioTab tab, Object target, StudioField f, bool editable)
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            VisualElement control = MakeControl(tab, target, f);
            control.style.flexGrow = 1;
            control.tooltip = string.IsNullOrEmpty(f.Tooltip) ? f.Path : f.Tooltip + "\n(" + f.Path + ")";
            control.SetEnabled(editable);
            row.Add(control);
            if (editable && f.Encodable)
            {
                var reset = new Button(() => { StudioSession.ResetFieldToDefault(tab, target, f); RefreshValues(); }) { text = "↺", tooltip = "Reset to Default" };
                reset.style.width = 22;
                Action vis = () => reset.style.visibility = StudioSession.DiffersFromDefault(tab, target, f) ? Visibility.Visible : Visibility.Hidden;
                vis();
                _refreshers.Add(vis);
                row.Add(reset);
            }
            return row;
        }

        void Set(StudioTab tab, Object target, StudioField f, object v)
        {
            StudioSession.SetValue(tab, target, f, v);
            foreach (var r in _refreshers) { try { r(); } catch (Exception) { } }
        }

        VisualElement MakeControl(StudioTab tab, Object target, StudioField f)
        {
            object cur = f.Get(target);
            string label = f.Label;
            switch (f.Kind)
            {
                case StudioFieldKind.Float:
                {
                    var box = new VisualElement { style = { flexDirection = FlexDirection.Row } };
                    float v = cur != null ? Convert.ToSingle(cur) : 0f;
                    float lo = _wide ? f.ExtremeMin : f.Min, hi = _wide ? f.ExtremeMax : f.Max;
                    var slider = new Slider(label, Mathf.Min(lo, v), Mathf.Max(hi, v)) { value = v };
                    slider.style.flexGrow = 1;
                    var field = new FloatField { value = v };
                    field.style.width = 70;
                    slider.RegisterValueChangedCallback(e => { field.SetValueWithoutNotify(e.newValue); Set(tab, target, f, e.newValue); });
                    field.RegisterValueChangedCallback(e =>
                    {
                        if (e.newValue < slider.lowValue) slider.lowValue = e.newValue;
                        if (e.newValue > slider.highValue) slider.highValue = e.newValue;
                        slider.SetValueWithoutNotify(e.newValue); Set(tab, target, f, e.newValue);
                    });
                    _refreshers.Add(() =>
                    {
                        var o = f.Get(target); if (o == null) return; float nv = Convert.ToSingle(o);
                        if (nv < slider.lowValue) slider.lowValue = nv; if (nv > slider.highValue) slider.highValue = nv;
                        slider.SetValueWithoutNotify(nv); field.SetValueWithoutNotify(nv);
                    });
                    box.Add(slider); box.Add(field);
                    return box;
                }
                case StudioFieldKind.Int:
                {
                    int v = cur != null ? Convert.ToInt32(cur) : 0;
                    var box = new VisualElement { style = { flexDirection = FlexDirection.Row } };
                    var field = new IntegerField(label) { value = v };
                    field.style.flexGrow = 1;
                    SliderInt slider = null;
                    if (f.HasRange && (_wide ? f.ExtremeMax - f.ExtremeMin : f.Max - f.Min) <= 10000f)
                    {
                        int lo = Mathf.FloorToInt(_wide ? f.ExtremeMin : f.Min), hi = Mathf.CeilToInt(_wide ? f.ExtremeMax : f.Max);
                        slider = new SliderInt(label, Mathf.Min(lo, v), Mathf.Max(hi, v)) { value = v };
                        slider.style.flexGrow = 1;
                        field.label = ""; field.style.flexGrow = 0; field.style.width = 70;
                        var s = slider;
                        slider.RegisterValueChangedCallback(e => { field.SetValueWithoutNotify(e.newValue); Set(tab, target, f, e.newValue); });
                        field.RegisterValueChangedCallback(e =>
                        {
                            if (e.newValue < s.lowValue) s.lowValue = e.newValue; if (e.newValue > s.highValue) s.highValue = e.newValue;
                            s.SetValueWithoutNotify(e.newValue); Set(tab, target, f, e.newValue);
                        });
                        box.Add(slider);
                    }
                    else field.RegisterValueChangedCallback(e => Set(tab, target, f, e.newValue));
                    box.Add(field);
                    _refreshers.Add(() =>
                    {
                        var o = f.Get(target); if (o == null) return; int nv = Convert.ToInt32(o);
                        field.SetValueWithoutNotify(nv);
                        if (slider != null) { if (nv < slider.lowValue) slider.lowValue = nv; if (nv > slider.highValue) slider.highValue = nv; slider.SetValueWithoutNotify(nv); }
                    });
                    return box;
                }
                case StudioFieldKind.Bool:
                {
                    var t = new Toggle(label) { value = cur is bool b && b };
                    t.RegisterValueChangedCallback(e => Set(tab, target, f, e.newValue));
                    _refreshers.Add(() => { if (f.Get(target) is bool nb) t.SetValueWithoutNotify(nb); });
                    return t;
                }
                case StudioFieldKind.Enum:
                {
                    var ev = cur as Enum ?? (Enum)Activator.CreateInstance(f.ValueType);
                    bool flags = f.ValueType.IsDefined(typeof(FlagsAttribute), false);
                    BaseField<Enum> e2 = flags ? (BaseField<Enum>)new EnumFlagsField(label, ev) : new EnumField(label, ev);
                    e2.RegisterValueChangedCallback(e => Set(tab, target, f, e.newValue));
                    _refreshers.Add(() => { if (f.Get(target) is Enum ne) e2.SetValueWithoutNotify(ne); });
                    return e2;
                }
                case StudioFieldKind.String:
                {
                    var t = new TextField(label) { value = cur as string ?? "", isDelayed = true };
                    t.RegisterValueChangedCallback(e => Set(tab, target, f, e.newValue));
                    _refreshers.Add(() => t.SetValueWithoutNotify(f.Get(target) as string ?? ""));
                    return t;
                }
                case StudioFieldKind.Color:
                {
                    var c = new ColorField(label) { value = cur is Color col ? col : Color.white, hdr = f.Hdr, showAlpha = true };
                    c.RegisterValueChangedCallback(e => Set(tab, target, f, e.newValue));
                    _refreshers.Add(() => { if (f.Get(target) is Color nc) c.SetValueWithoutNotify(nc); });
                    return c;
                }
                case StudioFieldKind.Vector2: return Bind(new Vector2Field(label), tab, target, f, cur);
                case StudioFieldKind.Vector3: return Bind(new Vector3Field(label), tab, target, f, cur);
                case StudioFieldKind.Vector4: return Bind(new Vector4Field(label), tab, target, f, cur);
                case StudioFieldKind.Vector2Int: return Bind(new Vector2IntField(label), tab, target, f, cur);
                case StudioFieldKind.Vector3Int: return Bind(new Vector3IntField(label), tab, target, f, cur);
                case StudioFieldKind.Curve:
                {
                    var c = new CurveField(label) { value = cur as AnimationCurve ?? new AnimationCurve() };
                    c.RegisterValueChangedCallback(e => Set(tab, target, f, e.newValue));
                    return c;
                }
                case StudioFieldKind.LayerMask:
                {
                    var lm = new LayerMaskField(label, cur is LayerMask m ? m.value : 0);
                    lm.RegisterValueChangedCallback(e => { LayerMask nm = e.newValue; Set(tab, target, f, nm); });
                    return lm;
                }
                case StudioFieldKind.ObjectRef:
                {
                    var o = new ObjectField(label) { objectType = f.ValueType, value = cur as Object, allowSceneObjects = !EditorUtility.IsPersistent(target) };
                    o.RegisterValueChangedCallback(e => Set(tab, target, f, e.newValue));
                    _refreshers.Add(() => o.SetValueWithoutNotify(f.Get(target) as Object));
                    return o;
                }
                default:
                    return new Label(label + " (not editable here)");
            }
        }

        VisualElement Bind<T>(BaseField<T> field, StudioTab tab, Object target, StudioField f, object cur)
        {
            if (cur is T v) field.value = v;
            field.RegisterValueChangedCallback(e => Set(tab, target, f, e.newValue));
            _refreshers.Add(() => { if (f.Get(target) is T nv) field.SetValueWithoutNotify(nv); });
            return field;
        }
    }
}
