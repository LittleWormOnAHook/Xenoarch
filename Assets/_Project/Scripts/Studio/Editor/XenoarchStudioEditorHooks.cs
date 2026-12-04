using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DMI.Xenoarch.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DMI.Xenoarch.Studio.EditorTools
{
    /// <summary>
    /// Wires the Studio core to the Editor (AssetDatabase, Undo, saving) and runs two agent triggers:
    /// Temp/xenoarch_studio_audit.trigger (read-only field audit -> Logs/xenoarch_studio_audit.txt) and
    /// Temp/xenoarch_studio_glassprofile.trigger (one-time Plexstone Glass profile creation, approved t942u).
    /// </summary>
    [InitializeOnLoad]
    public static class XenoarchStudioEditorHooks
    {
        public const string AuditTrigger = "Temp/xenoarch_studio_audit.trigger";
        public const string AuditLog = "Logs/xenoarch_studio_audit.txt";
        public const string GlassTrigger = "Temp/xenoarch_studio_glassprofile.trigger";
        public const string Mark1PrefabPath = "Assets/_Project/Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab";
        public const string GlassProfilePath = "Assets/_Project/Shaders/Glass/Profiles/PlexstoneGlass_Mark1.asset";

        static double _nextPoll;

        static XenoarchStudioEditorHooks()
        {
            StudioHooks.FindAssets = FindAssets;
            StudioHooks.LoadAssetAtPath = p => AssetDatabase.LoadAssetAtPath<Object>(p);
            StudioHooks.AssetPath = o => o != null && EditorUtility.IsPersistent(o) ? AssetDatabase.GetAssetPath(o) : null;
            StudioHooks.BeforeEdit = (o, n) => { if (o != null) Undo.RecordObject(o, n); };
            StudioHooks.AfterEdit = AfterEdit;
            StudioHooks.SaveAsset = o => { if (o != null && EditorUtility.IsPersistent(o)) AssetDatabase.SaveAssetIfDirty(o); };
            StudioHooks.CreateOrSaveLibrary = SaveLibrary;
            EditorApplication.update -= Poll;
            EditorApplication.update += Poll;
            EditorApplication.update -= PollHotkey;
            EditorApplication.update += PollHotkey;
        }

        static List<Object> FindAssets(Type t)
        {
            var list = new List<Object>();
            foreach (var guid in AssetDatabase.FindAssets("t:" + t.Name, new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var o = AssetDatabase.LoadAssetAtPath(path, t);
                if (o != null && t.IsInstanceOfType(o)) list.Add(o);
            }
            return list;
        }

        static void AfterEdit(Object o)
        {
            if (o == null) return;
            EditorUtility.SetDirty(o);
            if (!Application.isPlaying && o is Component c && !EditorUtility.IsPersistent(c))
            {
                if (PrefabUtility.IsPartOfPrefabInstance(c)) PrefabUtility.RecordPrefabInstancePropertyModifications(c);
                if (c.gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(c.gameObject.scene);
            }
        }

        static void SaveLibrary(Object lib)
        {
            if (lib == null) return;
            if (!EditorUtility.IsPersistent(lib))
            {
                if (Application.isPlaying) return; // created in Play: kept in memory until the next edit-mode save
                Directory.CreateDirectory(Path.GetDirectoryName(StudioPresetLibrary.AssetPath));
                AssetDatabase.CreateAsset(lib, StudioPresetLibrary.AssetPath);
            }
            EditorUtility.SetDirty(lib);
            AssetDatabase.SaveAssetIfDirty(lib);
        }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _nextPoll) return;
            _nextPoll = EditorApplication.timeSinceStartup + 1.0;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (File.Exists(AuditTrigger)) { File.Delete(AuditTrigger); WriteAudit(); }
            if (File.Exists(GlassTrigger)) { File.Delete(GlassTrigger); Debug.Log("[Studio] " + CreateGlassProfile()); }
        }

        static void PollHotkey() => XenoarchStudioWindow.PollHotkey();

        // ---- P0 audit -------------------------------------------------------------------------------------------
        [MenuItem("Tools/Xenoarch Studio Utilities/Write Field Audit", priority = 2001)]
        public static void WriteAudit()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Xenoarch Studio field audit " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " (read-only)");
            sb.AppendLine("category | tab | targets | fields(first target) | encodable | amounts | read-only | note");
            int tabs = 0, wired = 0, stubs = 0, fieldsTotal = 0, errors = 0;
            foreach (var tab in StudioRegistry.All)
            {
                tabs++;
                if (tab.IsStub) { stubs++; sb.AppendLine(tab.Category + " | " + tab.Title + " | STUB | - | - | - | - | " + tab.Note); continue; }
                List<Object> targets;
                int nf = 0, ne = 0, na = 0; string ro = "-";
                try
                {
                    targets = tab.ResolveTargets();
                    if (targets.Count > 0)
                    {
                        var fs = tab.Fields(targets[0]);
                        nf = fs.Count; ne = fs.Count(f => f.Encodable); na = fs.Count(f => f.IsAmount);
                        ro = StudioProtection.ReadOnlyReason(tab, targets[0]) ?? "editable";
                        wired++;
                    }
                }
                catch (Exception e)
                {
                    errors++;
                    sb.AppendLine(tab.Category + " | " + tab.Title + " | ERROR | " + e.GetType().Name + ": " + e.Message);
                    continue;
                }
                fieldsTotal += nf;
                sb.AppendLine(tab.Category + " | " + tab.Title + " | " + targets.Count + " | " + nf + " | " + ne + " | " + na + " | " + ro + " | " +
                              (targets.Count > 0 ? string.Join(", ", targets.Take(4).Select(t => t.name)) + (targets.Count > 4 ? ", ..." : "") : "no targets in the open project/scenes"));
            }
            sb.AppendLine("TOTAL tabs=" + tabs + " withTargets=" + wired + " stubs=" + stubs + " fields(first targets)=" + fieldsTotal + " errors=" + errors);
            Directory.CreateDirectory("Logs");
            File.WriteAllText(AuditLog, sb.ToString());
            Debug.Log("[Studio] audit written: " + AuditLog);
        }

        // ---- Plexstone Glass profile (one approved prefab addition) ----------------------------------------------
        [MenuItem("Tools/Xenoarch Studio Utilities/Create Plexstone Glass Profile (Mark_1)", priority = 2002)]
        static void CreateGlassProfileMenu() => EditorUtility.DisplayDialog("Xenoarch Studio", CreateGlassProfile(), "OK");

        /// <summary>
        /// Creates the profile from the current component values (the open scene's instance if present, else the prefab)
        /// and assigns it to the FX component on Mark_1_StandMode. Touches only that one field on the prefab.
        /// </summary>
        public static string CreateGlassProfile()
        {
            if (Application.isPlaying) return "Leave Play mode first.";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Mark1PrefabPath);
            if (prefab == null) return "Mark_1_StandMode prefab not found at " + Mark1PrefabPath;
            var fxAsset = prefab.GetComponentInChildren<XenoarchGlassFX>(true);
            if (fxAsset == null) return "No Plexstone Glass FX component on the Mark_1_StandMode prefab.";
            if (fxAsset.profile != null) return "Already assigned: " + AssetDatabase.GetAssetPath(fxAsset.profile);

            // Prefer the scene instance (it may carry hand-tuned overrides); fall back to the prefab values.
            XenoarchGlassFX source = fxAsset;
            foreach (var fx in Object.FindObjectsByType<XenoarchGlassFX>(FindObjectsInactive.Include))
                if (PrefabUtility.GetCorrespondingObjectFromOriginalSource(fx) == fxAsset) { source = fx; break; }

            var profile = AssetDatabase.LoadAssetAtPath<XenoarchGlassProfile>(GlassProfilePath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<XenoarchGlassProfile>();
                profile.CaptureFrom(source);
                // Persistent object references (audio slots) survive with EditorJsonUtility.
                EditorJsonUtility.FromJsonOverwrite(EditorJsonUtility.ToJson(source.cracks), profile.cracks);
                EditorJsonUtility.FromJsonOverwrite(EditorJsonUtility.ToJson(source.flight), profile.flight);
                EditorJsonUtility.FromJsonOverwrite(EditorJsonUtility.ToJson(source.liveReflection), profile.liveReflection);
                Directory.CreateDirectory(Path.GetDirectoryName(GlassProfilePath));
                AssetDatabase.CreateAsset(profile, GlassProfilePath);
            }

            var so = new SerializedObject(fxAsset);
            var prop = so.FindProperty("profile");
            if (prop == null) return "The FX component has no 'profile' field (scripts not compiled yet?).";
            prop.objectReferenceValue = profile;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(fxAsset);
            AssetDatabase.SaveAssets();
            return "Created " + GlassProfilePath + " from " + (source == fxAsset ? "the prefab" : "the scene instance") +
                   " and assigned it on Mark_1_StandMode (only the profile field).";
        }
    }
}
