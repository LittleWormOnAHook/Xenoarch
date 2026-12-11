using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DMI.Xenoarch.Studio
{
    /// <summary>
    /// One Studio tab: which objects it edits and which part of them. Tabs are registered in code
    /// (<see cref="StudioRegistry"/>, built-ins in <see cref="StudioBuiltinTabs"/>); fields are discovered by reflection
    /// so new fields on a profile show up automatically (no fixed field list).
    /// </summary>
    public sealed class StudioTab
    {
        public string Id;
        public string Category;
        public string Title;
        public string Description;
        public int Order;                 // lower = earlier (main systems first)
        public Func<List<Object>> Targets; // resolved on demand (edit mode, Play and builds)
        public string MemberPath = "";    // "" = whole object, else e.g. "sublight"
        public HashSet<string> ExcludeTopLevel;
        public bool IsStub;               // planned system: no targets yet
        public string Note;               // shown under the title
        public string ReadOnlyReason;     // forces read-only for every target
        public Action<Object> OnChanged;  // refresh hook for systems that cache values
        /// <summary>Optional custom content (editor UI): when set, the Studio window draws the heading and note, then this instead of targets/fields.</summary>
        public Action<UnityEngine.UIElements.VisualElement> DrawCustom;

        public List<Object> ResolveTargets()
        {
            if (IsStub || Targets == null) return new List<Object>();
            try { return Targets().Where(o => o != null).Distinct().ToList(); }
            catch (Exception e) { Debug.LogWarning("[Studio] " + Id + ": target lookup failed: " + e.Message); return new List<Object>(); }
        }

        public List<StudioField> Fields(Object target) => StudioFieldBuilder.Build(target, MemberPath, ExcludeTopLevel);

        /// <summary>Stable key of a target inside this tab (presets / snapshots / overrides).</summary>
        public string Key(Object target) => Id + "|" + (target != null ? target.GetType().Name + "/" + target.name : "");
    }

    /// <summary>Editor services injected by DMI.Xenoarch.Studio.Editor (null in players).</summary>
    public static class StudioHooks
    {
        public static Func<Type, List<Object>> FindAssets;
        public static Func<string, Object> LoadAssetAtPath;
        public static Func<Object, string> AssetPath;
        public static Action<Object, string> BeforeEdit;   // Undo.RecordObject
        public static Action<Object> AfterEdit;            // SetDirty
        public static Action<Object> SaveAsset;            // AssetDatabase.SaveAssetIfDirty
        public static Action<Object> CreateOrSaveLibrary;  // persist the preset library asset
    }

    /// <summary>Type lookup by full name across loaded assemblies (keeps Studio decoupled from each system).</summary>
    public static class StudioTypes
    {
        static readonly Dictionary<string, Type> Cache = new Dictionary<string, Type>();
        public static Type Find(string fullName)
        {
            if (Cache.TryGetValue(fullName, out var t)) return t;
            t = null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                t = a.GetType(fullName, false);
                if (t != null) break;
            }
            Cache[fullName] = t;
            return t;
        }
    }

    /// <summary>Target resolvers used by tab registrations.</summary>
    public static class StudioTargets
    {
        public static Func<List<Object>> Resource(string path) => () =>
        {
            var o = Resources.Load<Object>(path);
            return o != null ? new List<Object> { o } : new List<Object>();
        };

        /// <summary>Every asset of the type (editor: AssetDatabase; player: every loaded instance).</summary>
        public static Func<List<Object>> Assets(string typeName) => () =>
        {
            var t = StudioTypes.Find(typeName);
            if (t == null) return new List<Object>();
            List<Object> found;
            if (StudioHooks.FindAssets != null) found = StudioHooks.FindAssets(t);
            else found = Resources.FindObjectsOfTypeAll(t).Where(o => !(o is Component) && !(o is GameObject)).ToList();
            return found.OrderBy(o => o.name, StringComparer.OrdinalIgnoreCase).ToList();
        };

        /// <summary>Components of the type in the loaded scenes (inactive included).</summary>
        public static Func<List<Object>> Scene(string typeName) => () =>
        {
            var t = StudioTypes.Find(typeName);
            if (t == null) return new List<Object>();
            return Object.FindObjectsByType(t, FindObjectsInactive.Include).ToList();
        };

        /// <summary>Assets at explicit project paths (editor) or loaded objects with the same names (player).</summary>
        public static Func<List<Object>> AssetPaths(params string[] paths) => () =>
        {
            var list = new List<Object>();
            foreach (var p in paths)
            {
                Object o = null;
                if (StudioHooks.LoadAssetAtPath != null) o = StudioHooks.LoadAssetAtPath(p);
                else
                {
                    string name = System.IO.Path.GetFileNameWithoutExtension(p);
                    o = Resources.FindObjectsOfTypeAll<Object>().FirstOrDefault(x => x.name == name && !(x is Component) && !(x is GameObject));
                }
                if (o != null) list.Add(o);
            }
            return list;
        };

        public static Func<List<Object>> Concat(params Func<List<Object>>[] parts) => () =>
        {
            var list = new List<Object>();
            foreach (var p in parts) list.AddRange(p());
            return list;
        };

        /// <summary>Live material instances (including runtime HideAndDontSave ones) whose shader name is in the list.</summary>
        public static Func<List<Object>> MaterialsByShader(params string[] shaderNames) => () =>
        {
            var want = new HashSet<string>(shaderNames);
            var list = new List<Object>();
            var renderers = Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include);
            foreach (var r in renderers)
            {
                if (r == null) continue;
                var mats = r.sharedMaterials;
                if (mats == null) continue;
                foreach (var m in mats)
                {
                    if (m == null || m.shader == null || !want.Contains(m.shader.name)) continue;
                    bool seen = false;
                    for (int i = 0; i < list.Count; i++) if (ReferenceEquals(list[i], m)) { seen = true; break; }
                    if (!seen) list.Add(m);
                }
            }
            return list;
        };
    }

    /// <summary>Which targets Studio may write. Studio never writes protected or vendor assets.</summary>
    public static class StudioProtection
    {
        public static readonly string[] Protected =
        {
            "Assets/Plugins/CW", "Ship_Starter.unity", "VP_CC_Profile_A_2018", "RotateObject", "Art/Rocks",
            "Build Profiles", "Grasshopper", "/Glass.mat", "Mark_1_StandMode",
        };

        public static bool IsProtectedPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            path = path.Replace('\\', '/');
            foreach (var p in Protected) if (path.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>null = editable; otherwise the reason the target is read-only.</summary>
        public static string ReadOnlyReason(StudioTab tab, Object target)
        {
            if (target == null) return "missing";
            if (!string.IsNullOrEmpty(tab.ReadOnlyReason)) return tab.ReadOnlyReason;
            if (!Application.isEditor) return null; // players: edits are runtime + JSON overrides only
            if (StudioHooks.AssetPath != null)
            {
                string path = StudioHooks.AssetPath(target);
                if (!string.IsNullOrEmpty(path))
                {
                    if (tab.Id == "Vehicles/RoverPhysics" && path.Replace('\\', '/').Equals("Assets/_Project/Resources/Vehicles/RoverPhysics_Grasshopper.asset", StringComparison.OrdinalIgnoreCase)) return null;
                    if (IsProtectedPath(path)) return "Protected asset (" + path + ")";
                    if (!path.StartsWith("Assets/_Project/", StringComparison.OrdinalIgnoreCase)) return "Vendor / outside Assets/_Project (" + path + ")";
                    return null;
                }
            }
            if (target is Component c)
            {
                string scenePath = c.gameObject.scene.path;
                if (!Application.isPlaying && IsProtectedPath(scenePath))
                    return "Lives in a protected scene (" + System.IO.Path.GetFileName(scenePath) + "); editable in Play only (runtime, not saved)";
            }
            return null;
        }

        public static bool IsRuntimeOnly(Object target) => target is Component && Application.isPlaying;
    }
}
