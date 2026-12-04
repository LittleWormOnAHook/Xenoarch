using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DMI.Xenoarch.Ship;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Inspector UI for <see cref="ShipMaterialProfile"/>: pick the colour set and the material in use, Capture From Material, Apply To Material
    /// (works in edit mode: Undo + SetDirty + SaveAssetIfDirty) and every shader setting grouped as Colors, Specular / Smoothness, Wear, Edge Wear, Other.
    /// Shared by the profile asset inspector and the ShipSkinSwitcher inspector (the "profile on the ship").
    /// </summary>
    static class ShipMaterialProfileGUI
    {
        static readonly bool[] s_fold = { true, true, true, true, false };
        static bool s_setsFold;

        public static ShipMaterialProfile FindProfile()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:ShipMaterialProfile"))
            {
                var p = AssetDatabase.LoadAssetAtPath<ShipMaterialProfile>(AssetDatabase.GUIDToAssetPath(guid));
                if (p != null) return p;
            }
            return null;
        }

        static string[] SetLabels(ShipMaterialProfile p)
            => p.colorSets.Select(s => $"{s.name}  ({(s.materials != null ? s.materials.Count : 0)})").ToArray();

        static string[] MaterialLabels(ShipMaterialProfile.ColorSet s)
            => s.materials.Select(MatLabel).ToArray();

        /// <summary>Asset file name (a few materials carry a different internal name).</summary>
        static string MatLabel(Material m)
        {
            if (m == null) return "(missing)";
            string n = System.IO.Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(m));
            return string.IsNullOrEmpty(n) ? m.name : n;
        }

        /// <summary>Returns false (and does nothing) when the user cancels a switch that would drop unapplied edits.</summary>
        static bool ConfirmLeave(ShipMaterialProfile p)
        {
            int pending = p.PendingChangeCount();
            if (pending == 0) return true;
            int c = EditorUtility.DisplayDialogComplex("Unapplied profile edits",
                $"{pending} profile value(s) differ from '{p.ActiveMaterial.name}' and have not been applied.",
                "Apply To Material, then switch", "Cancel", "Discard edits and switch");
            if (c == 0) { p.Apply(); return true; }
            return c == 2;
        }

        public static void Draw(ShipMaterialProfile p, ShipSkinSwitcher switcher)
        {
            if (p == null) return;
            if (p.colorSets == null) p.colorSets = new List<ShipMaterialProfile.ColorSet>();

            if (p.colorSets.Count == 0)
            {
                EditorGUILayout.HelpBox("No colour sets yet. Fill them from the Ship Skin Set (Navy / Rust / Olive Dynamic materials plus the stock originals).", MessageType.Info);
                if (GUILayout.Button("Auto-fill Color Sets From Ship Skin Set")) ShipMaterialProfileSetup.AutoFill(p);
                return;
            }

            p.activeSet = Mathf.Clamp(p.activeSet, 0, p.colorSets.Count - 1);
            var set = p.colorSets[p.activeSet];
            var mat = p.ActiveMaterial;

            // --- colour set + material pickers (switching CAPTURES the newly selected material; nothing is written)
            int newSet = EditorGUILayout.Popup("Color Set", p.activeSet, SetLabels(p));
            if (newSet != p.activeSet && ConfirmLeave(p))
            {
                Undo.RecordObject(p, "Select Color Set");
                var ns = p.colorSets[newSet];
                int idx = Mathf.Clamp(ns.activeIndex, 0, Mathf.Max(0, ns.materials.Count - 1));
                if (p.SelectMaterial(newSet, idx)) EditorUtility.SetDirty(p);
                GUIUtility.ExitGUI();
            }
            if (set.materials.Count > 0)
            {
                int newMat = EditorGUILayout.Popup("Material In Use", Mathf.Clamp(set.activeIndex, 0, set.materials.Count - 1), MaterialLabels(set));
                if (newMat != set.activeIndex && ConfirmLeave(p))
                {
                    Undo.RecordObject(p, "Select Material");
                    if (p.SelectMaterial(p.activeSet, newMat)) EditorUtility.SetDirty(p);
                    GUIUtility.ExitGUI();
                }
            }
            mat = p.ActiveMaterial;
            if (mat == null) { EditorGUILayout.HelpBox("The selected slot has no material.", MessageType.Warning); return; }

            using (new EditorGUI.DisabledScope(true)) EditorGUILayout.ObjectField("Active Material", mat, typeof(Material), false);
            EditorGUILayout.LabelField("Shader", mat.shader != null ? mat.shader.name : "(none)");

            int pendingCount = p.PendingChangeCount();
            EditorGUILayout.HelpBox(pendingCount == 0
                ? "Profile matches the material. Nothing is written until you press Apply To Material."
                : $"{pendingCount} unapplied change(s) in the profile. The material is untouched until you press Apply To Material.",
                pendingCount == 0 ? MessageType.None : MessageType.Warning);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Capture From Material", "Read the material's current values into the profile (drops unapplied edits). Never writes the material.")))
            {
                Undo.RecordObject(p, "Capture From Material");
                p.Capture(); EditorUtility.SetDirty(p);
            }
            using (new EditorGUI.DisabledScope(pendingCount == 0))
                if (GUILayout.Button(new GUIContent("Apply To Material", "Write the changed values to the material asset (Undo-able) and save it. Works in edit mode.")))
                {
                    int n = p.Apply();
                    Debug.Log($"[ShipMaterialProfile] Applied {n} value(s) to {mat.name}.", mat);
                }
            EditorGUILayout.EndHorizontal();

            EditorGUI.BeginChangeCheck();
            bool live = EditorGUILayout.Toggle(new GUIContent("Live Apply", "Push every edit to the active material immediately (Undo + dirty; saved with the project). Off = only Apply writes."), p.liveApply);
            if (EditorGUI.EndChangeCheck()) { Undo.RecordObject(p, "Live Apply"); p.liveApply = live; EditorUtility.SetDirty(p); }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Ping Material")) EditorGUIUtility.PingObject(mat);
            var sw = switcher != null ? switcher : UnityEngine.Object.FindAnyObjectByType<ShipSkinSwitcher>(FindObjectsInactive.Include);
            using (new EditorGUI.DisabledScope(sw == null || sw.skinSet == null))
                if (GUILayout.Button(new GUIContent("Show Set On Ship", "Sets the ship's Skin Switcher palette to this colour set and applies it in edit mode (scene objects only; no material is written).")))
                    ShipMaterialProfileSetup.ShowSetOnShip(sw, set.name);
            EditorGUILayout.EndHorizontal();

            // --- grouped shader fields
            var bindings = p.Bindings();
            for (int g = 0; g < ShipMaterialProfile.GroupNames.Length; g++)
            {
                s_fold[g] = EditorGUILayout.BeginFoldoutHeaderGroup(s_fold[g], ShipMaterialProfile.GroupNames[g]);
                if (s_fold[g])
                {
                    foreach (var b in bindings.Where(x => x.group == g)) DrawField(p, b, mat);
                }
                EditorGUILayout.EndFoldoutHeaderGroup();
            }

            // --- list management
            s_setsFold = EditorGUILayout.BeginFoldoutHeaderGroup(s_setsFold, "Edit Color Sets");
            if (s_setsFold)
            {
                if (GUILayout.Button("Auto-fill / Refresh From Ship Skin Set (adds missing, removes nothing)")) ShipMaterialProfileSetup.AutoFill(p);
                var so = new SerializedObject(p);
                EditorGUILayout.PropertyField(so.FindProperty("colorSets"), true);
                if (so.ApplyModifiedProperties()) EditorUtility.SetDirty(p);
            }
            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        static void DrawField(ShipMaterialProfile p, ShipMaterialProfile.Binding b, Material mat)
        {
            bool present = ShipMaterialProfile.IsOnMaterial(mat, b.property);
            var tip = b.field.GetCustomAttribute<TooltipAttribute>();
            var content = new GUIContent(b.Label, (tip != null ? tip.tooltip + "  " : "") + "[" + b.property + "]" + (present ? "" : " not on this shader: ignored by Apply"));
            object cur = b.field.GetValue(b.owner);
            object next = cur;
            EditorGUI.BeginChangeCheck();
            using (new EditorGUI.DisabledScope(!present))
            {
                var t = b.field.FieldType;
                if (t == typeof(Color))
                {
                    var cu = b.field.GetCustomAttribute<ColorUsageAttribute>();
                    next = EditorGUILayout.ColorField(content, (Color)cur, true, cu == null || cu.showAlpha, cu != null && cu.hdr);
                }
                else if (t == typeof(bool)) next = EditorGUILayout.Toggle(content, (bool)cur);
                else if (t == typeof(float))
                {
                    var r = b.field.GetCustomAttribute<RangeAttribute>();
                    next = r != null ? EditorGUILayout.Slider(content, (float)cur, r.min, r.max) : EditorGUILayout.FloatField(content, (float)cur);
                }
            }
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(p, "Edit Ship Material Profile");
                b.field.SetValue(b.owner, next);
                EditorUtility.SetDirty(p);
                p.ApplyLive();
            }
        }
    }

    [CustomEditor(typeof(ShipMaterialProfile))]
    sealed class ShipMaterialProfileEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            EditorGUILayout.HelpBox("Ship and Creepy Cat material profile. Pick a colour set and the material in use; the profile captures that material's values. Edit them here, then press Apply To Material (nothing is written before that, unless Live Apply is on).", MessageType.None);
            ShipMaterialProfileGUI.Draw((ShipMaterialProfile)target, null);
        }
    }

    /// <summary>The profile on the ship: extra section under the ShipSkinSwitcher with a working edit-mode Apply and the material profile.</summary>
    [CustomEditor(typeof(ShipSkinSwitcher))]
    sealed class ShipSkinSwitcherEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var sw = (ShipSkinSwitcher)target;
            EditorGUILayout.Space();
            using (new EditorGUI.DisabledScope(sw.skinSet == null))
                if (GUILayout.Button(new GUIContent("Apply Skin (works in edit mode)", "Swaps this ship's renderer materials to the chosen palette. In edit mode this records Undo and marks the scene or prefab dirty.")))
                    sw.Apply();
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Material Profile", EditorStyles.boldLabel);
            var p = ShipMaterialProfileGUI.FindProfile();
            if (p == null)
            {
                EditorGUILayout.HelpBox("No ShipMaterialProfile asset found. Create it with Xenoarch > Ship Material Profile > Create / Refresh.", MessageType.Info);
                if (GUILayout.Button("Create / Refresh Profile")) { ShipMaterialProfileSetup.CreateOrRefresh(); }
                return;
            }
            EditorGUILayout.ObjectField("Profile Asset", p, typeof(ShipMaterialProfile), false);
            ShipMaterialProfileGUI.Draw(p, sw);
        }
    }
}