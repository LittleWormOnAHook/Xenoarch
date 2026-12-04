using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;

namespace DMI.Xenoarch.Studio
{
    [Serializable] public sealed class StudioKV { public string path; public string value; }

    [Serializable]
    public sealed class StudioPresetEntry
    {
        public string key;      // StudioTab.Key(target)
        public string preset;   // Default / Subtle / Extreme / custom name
        public string savedAt;
        public List<StudioKV> values = new List<StudioKV>();
    }

    /// <summary>
    /// Xenoarch Studio settings + saved presets (Resources/Studio/XenoarchStudioPresets.asset).
    /// "Default" for a tab target is a snapshot of the values the first time Studio saw it, so it always equals
    /// Anthony's hand-tuned values at that moment (nothing is ever reset to code defaults).
    /// </summary>
    public sealed class StudioPresetLibrary : ScriptableObject
    {
        public const string ResourcePath = "Studio/XenoarchStudioPresets";
        public const string AssetPath = "Assets/_Project/Resources/Studio/XenoarchStudioPresets.asset";

        [Header("Runtime panel")]
        [Tooltip("Key that toggles the in-game Studio panel (players and Play mode). F12 is also the benchmark harness indicator toggle in Editor / Development builds.")]
        public Key runtimeToggleKey = Key.F12;
        [Tooltip("Allow the in-game panel in release builds (not only the Editor and Development builds).")]
        public bool runtimePanelInReleaseBuilds = true;

        [Header("Presets")]
        [Tooltip("Subtle preset multiplies 'amount' values (intensity, strength, opacity, ...) of the Default by this.")]
        public float subtleScale = 0.5f;
        [Tooltip("Extreme preset multiplies 'amount' values of the Default by this (clamped to the extreme range).")]
        public float extremeScale = 2.5f;

        public List<StudioPresetEntry> entries = new List<StudioPresetEntry>();

        static StudioPresetLibrary _active;
        public static StudioPresetLibrary Active
        {
            get
            {
                if (_active != null) return _active;
                if (StudioHooks.LoadAssetAtPath != null) _active = StudioHooks.LoadAssetAtPath(AssetPath) as StudioPresetLibrary;
                if (_active == null) _active = Resources.Load<StudioPresetLibrary>(ResourcePath);
                if (_active == null)
                {
                    _active = CreateInstance<StudioPresetLibrary>();
                    _active.name = "XenoarchStudioPresets (unsaved)";
                    StudioHooks.CreateOrSaveLibrary?.Invoke(_active);
                }
                return _active;
            }
        }

        public StudioPresetEntry Get(string key, string preset) => entries.Find(e => e.key == key && e.preset == preset);

        public void Put(string key, string preset, Dictionary<string, string> values)
        {
            var e = Get(key, preset);
            if (e == null) { e = new StudioPresetEntry { key = key, preset = preset }; entries.Add(e); }
            e.values.Clear();
            foreach (var kv in values) e.values.Add(new StudioKV { path = kv.Key, value = kv.Value });
            e.savedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            StudioHooks.CreateOrSaveLibrary?.Invoke(this);
        }

        public bool Remove(string key, string preset)
        {
            int n = entries.RemoveAll(e => e.key == key && e.preset == preset);
            if (n > 0) StudioHooks.CreateOrSaveLibrary?.Invoke(this);
            return n > 0;
        }

        public List<string> CustomPresetNames(string key)
        {
            var list = new List<string>();
            foreach (var e in entries)
                if (e.key == key && e.preset != StudioSession.Default && e.preset != StudioSession.Subtle && e.preset != StudioSession.Extreme && !list.Contains(e.preset))
                    list.Add(e.preset);
            return list;
        }

        public static Dictionary<string, string> ToMap(StudioPresetEntry e)
        {
            var d = new Dictionary<string, string>();
            if (e != null) foreach (var kv in e.values) d[kv.path] = kv.value;
            return d;
        }
    }
}
