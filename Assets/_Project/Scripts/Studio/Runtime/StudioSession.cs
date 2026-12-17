using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DMI.Xenoarch.Studio
{
    /// <summary>
    /// Edit / preset / snapshot / save logic used by the Xenoarch Studio editor window.
    /// There is no in-game / in-build panel. Editor: edits go straight to the asset with Undo; Save writes the asset.
    /// Optional player JSON overrides (no UI): if a file is present at
    /// persistentDataPath/XenoarchStudio/overrides.json, it is re-applied on every scene load in player builds only.
    /// </summary>
    public static class StudioSession
    {
        public const string Default = "Default";
        public const string Subtle = "Subtle";
        public const string Extreme = "Extreme";

        static readonly Dictionary<string, Dictionary<string, string>> Snapshots = new Dictionary<string, Dictionary<string, string>>();

        // ---- values ---------------------------------------------------------------------------------------------
        public static Dictionary<string, string> Capture(StudioTab tab, Object target)
        {
            var map = new Dictionary<string, string>();
            if (target == null) return map;
            foreach (var f in tab.Fields(target))
            {
                if (!f.Encodable) continue;
                string v = f.GetEncoded(target);
                if (v != null) map[f.Path] = v;
            }
            return map;
        }

        /// <summary>Applies <paramref name="values"/> (only paths that exist). Returns how many fields changed.</summary>
        public static int Apply(StudioTab tab, Object target, Dictionary<string, string> values, string undoName)
        {
            if (target == null || values == null || StudioProtection.ReadOnlyReason(tab, target) != null) return 0;
            StudioHooks.BeforeEdit?.Invoke(target, undoName);
            int n = 0;
            foreach (var f in tab.Fields(target))
                if (values.TryGetValue(f.Path, out var v) && f.TrySetEncoded(target, v)) n++;
            if (n > 0) Changed(tab, target);
            return n;
        }

        /// <summary>Single edit from a UI control.</summary>
        public static bool SetValue(StudioTab tab, Object target, StudioField field, object value)
        {
            if (target == null || StudioProtection.ReadOnlyReason(tab, target) != null) return false;
            if (field.HardMin.HasValue && value is float fv && fv < field.HardMin.Value) value = field.HardMin.Value;
            if (field.HardMin.HasValue && value is int iv && iv < field.HardMin.Value) value = (int)field.HardMin.Value;
            if (value != null && field.ValueType != null && value.GetType() != field.ValueType && !field.ValueType.IsEnum
                && value is IConvertible && typeof(IConvertible).IsAssignableFrom(field.ValueType))
                value = Convert.ChangeType(value, field.ValueType, CultureInfo.InvariantCulture);
            StudioHooks.BeforeEdit?.Invoke(target, "Studio: " + field.Label);
            field.Set(target, value);
            Changed(tab, target);
            return true;
        }

        static void Changed(StudioTab tab, Object target)
        {
            StudioHooks.AfterEdit?.Invoke(target);
            try { tab.OnChanged?.Invoke(target); }
            catch (Exception e) { Debug.LogWarning("[Studio] " + tab.Id + " refresh hook: " + e.Message); }
        }

        // ---- snapshots (per tab target, this session) -----------------------------------------------------------
        public static bool HasSnapshot(StudioTab tab, Object target) => Snapshots.ContainsKey(tab.Key(target));

        public static void TakeSnapshot(StudioTab tab, Object target) => Snapshots[tab.Key(target)] = Capture(tab, target);

        /// <summary>Takes the session snapshot the first time a target is shown, and records Default if none exists.</summary>
        public static void Touch(StudioTab tab, Object target)
        {
            if (target == null) return;
            if (!HasSnapshot(tab, target)) TakeSnapshot(tab, target);
            EnsureDefault(tab, target);
        }

        public static int RevertToSnapshot(StudioTab tab, Object target)
            => Snapshots.TryGetValue(tab.Key(target), out var m) ? Apply(tab, target, m, "Studio: revert " + tab.Title) : 0;

        // ---- presets --------------------------------------------------------------------------------------------
        public static void EnsureDefault(StudioTab tab, Object target)
        {
            var lib = StudioPresetLibrary.Active;
            string key = tab.Key(target);
            if (lib.Get(key, Default) != null) return;
            // Never record a Default from a player override or a mid-edit state: in players use the session snapshot.
            var source = Snapshots.TryGetValue(key, out var snap) ? snap : Capture(tab, target);
            lib.Put(key, Default, source);
        }

        public static Dictionary<string, string> PresetValues(StudioTab tab, Object target, string preset)
        {
            var lib = StudioPresetLibrary.Active;
            string key = tab.Key(target);
            var saved = lib.Get(key, preset);
            if (saved != null) return StudioPresetLibrary.ToMap(saved);
            if (preset != Subtle && preset != Extreme) return null;
            EnsureDefault(tab, target);
            var def = StudioPresetLibrary.ToMap(lib.Get(key, Default));
            float scale = preset == Subtle ? lib.subtleScale : lib.extremeScale;
            var result = new Dictionary<string, string>();
            foreach (var f in tab.Fields(target))
            {
                if (!f.IsAmount || !def.TryGetValue(f.Path, out var s)) continue;
                if (!float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
                float nv = v * scale;
                if (f.HasRange) nv = Mathf.Clamp(nv, Mathf.Min(f.ExtremeMin, v), Mathf.Max(f.ExtremeMax, v));
                if (f.HardMin.HasValue) nv = Mathf.Max(nv, f.HardMin.Value);
                result[f.Path] = StudioValueCodec.Encode(nv);
            }
            return result;
        }

        public static bool IsGeneratedPreset(StudioTab tab, Object target, string preset)
            => (preset == Subtle || preset == Extreme) && StudioPresetLibrary.Active.Get(tab.Key(target), preset) == null;

        public static int ApplyPreset(StudioTab tab, Object target, string preset)
            => Apply(tab, target, PresetValues(tab, target, preset), "Studio: " + preset + " " + tab.Title);

        public static void SaveCurrentAsPreset(StudioTab tab, Object target, string preset)
            => StudioPresetLibrary.Active.Put(tab.Key(target), preset, Capture(tab, target));

        public static int ResetFieldToDefault(StudioTab tab, Object target, StudioField f)
        {
            var def = StudioPresetLibrary.ToMap(StudioPresetLibrary.Active.Get(tab.Key(target), Default));
            if (!def.TryGetValue(f.Path, out var v)) return 0;
            return Apply(tab, target, new Dictionary<string, string> { { f.Path, v } }, "Studio: reset " + f.Label);
        }

        public static bool DiffersFromDefault(StudioTab tab, Object target, StudioField f)
        {
            var e = StudioPresetLibrary.Active.Get(tab.Key(target), Default);
            if (e == null || !f.Encodable) return false;
            foreach (var kv in e.values) if (kv.path == f.Path) return kv.value != f.GetEncoded(target);
            return false;
        }

        // ---- save -----------------------------------------------------------------------------------------------
        /// <summary>Editor: writes the asset. Player: writes the diff vs Default into the overrides file.</summary>
        public static string Save(StudioTab tab, Object target)
        {
            if (target == null) return "Nothing to save.";
            if (Application.isEditor)
            {
                if (StudioProtection.IsRuntimeOnly(target)) return "Scene component in Play: runtime only, not saved (copy values to the asset or prefab by hand).";
                StudioHooks.SaveAsset?.Invoke(target);
                return "Saved " + target.name + ".";
            }
            var cur = Capture(tab, target);
            var def = StudioPresetLibrary.ToMap(StudioPresetLibrary.Active.Get(tab.Key(target), Default));
            var diff = new Dictionary<string, string>();
            foreach (var kv in cur) if (!def.TryGetValue(kv.Key, out var d) || d != kv.Value) diff[kv.Key] = kv.Value;
            StudioOverrides.Set(tab.Key(target), diff);
            return diff.Count + " override(s) saved for " + target.name + ".";
        }
    }

    // -------------------------------------------------------------------------------------------------------------
    /// <summary>Player-side JSON overrides (persistentDataPath/XenoarchStudio/overrides.json). Not used in the Editor.</summary>
    public static class StudioOverrides
    {
        [Serializable] sealed class Entry { public string key; public List<StudioKV> values = new List<StudioKV>(); }
        [Serializable] sealed class FileData { public int version = 1; public List<Entry> entries = new List<Entry>(); }

        static FileData _data;
        static string FilePath => Path.Combine(Application.persistentDataPath, "XenoarchStudio", "overrides.json");

        static FileData Data
        {
            get
            {
                if (_data != null) return _data;
                _data = new FileData();
                try { if (File.Exists(FilePath)) _data = JsonUtility.FromJson<FileData>(File.ReadAllText(FilePath)) ?? new FileData(); }
                catch (Exception e) { Debug.LogWarning("[Studio] overrides unreadable: " + e.Message); _data = new FileData(); }
                return _data;
            }
        }

        public static void Set(string key, Dictionary<string, string> values)
        {
            Data.entries.RemoveAll(e => e.key == key);
            if (values.Count > 0)
            {
                var e = new Entry { key = key };
                foreach (var kv in values) e.values.Add(new StudioKV { path = kv.Key, value = kv.Value });
                Data.entries.Add(e);
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonUtility.ToJson(Data, true));
            }
            catch (Exception ex) { Debug.LogWarning("[Studio] could not write overrides: " + ex.Message); }
        }

        public static void ClearAll()
        {
            _data = new FileData();
            try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch (Exception) { }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (Application.isEditor) return;          // the Editor edits assets directly
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            ApplyAll();
        }

        static void OnSceneLoaded(Scene s, LoadSceneMode m) => ApplyAll();

        public static int ApplyAll()
        {
            if (Data.entries.Count == 0) return 0;
            int n = 0;
            foreach (var tab in StudioRegistry.All)
                foreach (var t in tab.ResolveTargets())
                {
                    var e = Data.entries.Find(x => x.key == tab.Key(t));
                    if (e == null) continue;
                    StudioSession.Touch(tab, t);   // Default/snapshot first, so overrides never become the Default
                    var map = new Dictionary<string, string>();
                    foreach (var kv in e.values) map[kv.path] = kv.value;
                    n += StudioSession.Apply(tab, t, map, "Studio overrides");
                }
            return n;
        }
    }
}
