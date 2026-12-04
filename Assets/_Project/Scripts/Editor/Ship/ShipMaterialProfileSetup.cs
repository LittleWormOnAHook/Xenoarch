using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using DMI.Xenoarch.Ship;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Creates / refreshes the ShipMaterialProfile asset and its colour sets (Xenoarch menu), plus an Editor self-check.
    /// Drop <c>Temp/ship_matprofile_setup.trigger</c> to create or refresh the profile (never writes a material), and
    /// <c>Temp/ship_matprofile_check.trigger</c> to run the self-check (Logs/xenoarch_ship_matprofile.txt): it audits the ship's skin switcher and runs the
    /// capture / apply tests on a TEMPORARY COPY of one material (deleted afterwards). Never runs in Play mode, never saves scenes.
    /// </summary>
    [InitializeOnLoad]
    static class ShipMaterialProfileSetup
    {
        public const string ProfilePath = "Assets/_Project/Data/Ships/ShipMaterialProfile.asset";
        const string SetupTrigger = "Temp/ship_matprofile_setup.trigger";
        const string CheckTrigger = "Temp/ship_matprofile_check.trigger";
        const string LogPath = "Logs/xenoarch_ship_matprofile.txt";
        const string PrefabPath = "Assets/_Project/Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab";
        const string TempMatPath = "Assets/_Project/Data/Ships/_tmp_matprofile_check.mat";

        static double _next;
        static ShipMaterialProfileSetup() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (!Directory.Exists("Temp")) return;
            if (File.Exists(SetupTrigger)) { File.Delete(SetupTrigger); Safe(() => { var p = CreateOrRefresh(); Log("setup: profile " + (p != null ? AssetDatabase.GetAssetPath(p) : "FAILED")); }); }
            else if (File.Exists(CheckTrigger)) { File.Delete(CheckTrigger); Safe(RunCheck); }
        }

        static void Safe(Action a)
        {
            try { a(); }
            catch (Exception e) { Log("EXCEPTION: " + e); Debug.LogError("[ShipMaterialProfile] " + e.Message); }
        }

        static void Log(string line)
        {
            Directory.CreateDirectory("Logs");
            File.AppendAllText(LogPath, line + "\n");
        }

        // ------------------------------------------------------------------------------------------ menu
        [MenuItem("Xenoarch/Ship Material Profile/Create or Refresh Profile")]
        public static ShipMaterialProfile CreateOrRefresh()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogWarning("[ShipMaterialProfile] Leave Play mode first."); return null; }
            var p = AssetDatabase.LoadAssetAtPath<ShipMaterialProfile>(ProfilePath);
            bool created = false;
            if (p == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath));
                p = ScriptableObject.CreateInstance<ShipMaterialProfile>();
                AssetDatabase.CreateAsset(p, ProfilePath);
                created = true;
            }
            AutoFill(p);
            // Pick the set the ship uses now (read from the prefab's palette: Navy) and CAPTURE its first material. Reads only.
            if (created || p.ActiveMaterial == null)
            {
                int navy = p.colorSets.FindIndex(s => s.name == "Navy");
                int idx = navy >= 0 ? navy : 0;
                if (p.colorSets.Count > 0) p.SelectMaterial(idx, 0);
            }
            EditorUtility.SetDirty(p);
            AssetDatabase.SaveAssetIfDirty(p);
            return p;
        }

        [MenuItem("Xenoarch/Ship Material Profile/Select Profile")]
        static void SelectProfile()
        {
            var p = AssetDatabase.LoadAssetAtPath<ShipMaterialProfile>(ProfilePath) ?? ShipMaterialProfileGUI.FindProfile();
            if (p != null) { Selection.activeObject = p; EditorGUIUtility.PingObject(p); }
            else Debug.LogWarning("[ShipMaterialProfile] No profile yet: use Xenoarch > Ship Material Profile > Create or Refresh Profile.");
        }

        public static ShipSkinSet FindSkinSet()
        {
            ShipSkinSet best = null;
            foreach (var g in AssetDatabase.FindAssets("t:ShipSkinSet"))
            {
                var s = AssetDatabase.LoadAssetAtPath<ShipSkinSet>(AssetDatabase.GUIDToAssetPath(g));
                if (s == null) continue;
                if (s.vehicle == "Ship") return s;
                if (best == null) best = s;
            }
            return best;
        }

        static IEnumerable<Material> BucketMaterials(ShipSkinSet set, string suffix)
        {
            if (string.IsNullOrEmpty(set.bucketFolder)) yield break;
            var b = Resources.Load<ShipSkinBucket>(set.bucketFolder + "/" + set.vehicle + "_" + suffix);
            if (b == null) yield break;
            foreach (var i in b.items) if (i.material != null) yield return i.material;
        }

        static void AddMissing(ShipMaterialProfile p, string name, IEnumerable<Material> mats)
        {
            var set = p.colorSets.FirstOrDefault(s => s.name == name);
            if (set == null) { set = new ShipMaterialProfile.ColorSet { name = name }; p.colorSets.Add(set); }
            foreach (var m in mats) if (m != null && !set.materials.Contains(m)) set.materials.Add(m);
        }

        /// <summary>Navy / Rust / Olive = the Dynamic (shader wear) materials of the Ship Skin Set; Stock = the vendor originals. Adds missing materials, removes nothing.</summary>
        public static int AutoFill(ShipMaterialProfile p)
        {
            var skin = FindSkinSet();
            if (skin == null) { Debug.LogWarning("[ShipMaterialProfile] No ShipSkinSet asset found."); return 0; }
            Undo.RecordObject(p, "Auto-fill Color Sets");
            foreach (var pal in new[] { ShipSkinSet.Palette.Navy, ShipSkinSet.Palette.Rust, ShipSkinSet.Palette.Olive })
            {
                var mats = new List<Material>(BucketMaterials(skin, pal + "_Dynamic"));
                foreach (var e in skin.entries) if (e.dynamic != null) foreach (var d in e.dynamic) if (d.palette == pal && d.material != null) mats.Add(d.material);
                AddMissing(p, pal.ToString(), mats);
            }
            AddMissing(p, "Stock", skin.entries.Where(e => e != null).Select(e => e.original));
            EditorUtility.SetDirty(p);
            return p.colorSets.Sum(s => s.materials.Count);
        }

        public static void ShowSetOnShip(ShipSkinSwitcher sw, string setName)
        {
            if (sw == null || !Enum.TryParse<ShipSkinSet.Palette>(setName, out var pal)) return;
            Undo.RecordObject(sw, "Show Color Set On Ship");
            sw.palette = pal;
            EditorUtility.SetDirty(sw);
            sw.Apply();
        }

        // ------------------------------------------------------------------------------------------ self-check
        static string Hash(string path)
        {
            if (!File.Exists(path)) return "missing";
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").Substring(0, 16);
        }

        static void RunCheck()
        {
            Log("=== ship material profile check " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===");
            var profile = AssetDatabase.LoadAssetAtPath<ShipMaterialProfile>(ProfilePath);
            var skin = FindSkinSet();
            Log("profile asset: " + (profile != null ? ProfilePath : "MISSING (run setup first)") + "; skin set: " + (skin != null ? AssetDatabase.GetAssetPath(skin) : "none"));

            // 1) hashes of everything that must stay untouched
            var realMatPaths = new List<string>();
            if (profile != null)
                foreach (var s in profile.colorSets) foreach (var m in s.materials) { var ap = AssetDatabase.GetAssetPath(m); if (!string.IsNullOrEmpty(ap)) realMatPaths.Add(ap); }
            realMatPaths = realMatPaths.Distinct().ToList();
            var before = realMatPaths.ToDictionary(x => x, Hash);
            string prefabBefore = Hash(PrefabPath);
            Log($"snapshotted {before.Count} real set materials + prefab hash {prefabBefore}");

            // 2) colour sets
            if (profile != null)
            {
                foreach (var s in profile.colorSets)
                {
                    var shaders = s.materials.Where(m => m != null && m.shader != null).GroupBy(m => m.shader.name).Select(g => g.Key + " x" + g.Count());
                    Log($"set '{s.name}': {s.materials.Count} materials; shaders: {string.Join(", ", shaders)}; active index {s.activeIndex} = {(s.Active != null ? s.Active.name : "none")}");
                }
                Log($"active: set '{(profile.CurrentSet != null ? profile.CurrentSet.name : "?")}', material '{(profile.ActiveMaterial != null ? profile.ActiveMaterial.name : "none")}', pending changes right after capture: {profile.PendingChangeCount()}");
                // shader property coverage (non-hidden, non-texture) for the Dynamic shader
                var shader = profile.ActiveMaterial != null ? profile.ActiveMaterial.shader : null;
                if (shader != null)
                {
                    var covered = new HashSet<string>(profile.Bindings().Select(b => b.property));
                    var uncovered = new List<string>();
                    for (int i = 0; i < shader.GetPropertyCount(); i++)
                    {
                        var type = shader.GetPropertyType(i);
                        if (type == ShaderPropertyType.Texture) continue;
                        if ((shader.GetPropertyFlags(i) & ShaderPropertyFlags.HideInInspector) != 0) continue;
                        string n = shader.GetPropertyName(i);
                        if (!covered.Contains(n)) uncovered.Add(n);
                    }
                    var missingOnShader = covered.Where(c => shader.FindPropertyIndex(c) < 0).ToList();
                    Log($"shader {shader.name}: {shader.GetPropertyCount()} properties; profile fields {covered.Count}; visible non-texture props NOT in profile: [{string.Join(", ", uncovered)}]; profile props not on shader: [{string.Join(", ", missingOnShader)}]");
                }
            }

            // 3) the ship's skin switcher (existing Apply) on an in-memory instance of the prefab
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (prefab != null && skin != null) PrefabApplyAudit(prefab, skin, profile);

            // 4) temporary copy of one material: capture, no-op apply, real apply, live apply
            if (profile != null) CopyTest(profile);

            // 5) Studio tab (reflection: the Editor assembly does not reference Studio)
            StudioCheck();

            // 6) nothing real changed
            int changed = realMatPaths.Count(x => Hash(x) != before[x]);
            Log($"real materials changed by this check: {changed}; prefab changed: {Hash(PrefabPath) != prefabBefore}; temp copy exists: {File.Exists(TempMatPath)}");
            Log("=== check done ===");
        }

        static void PrefabApplyAudit(GameObject prefab, ShipSkinSet skin, ShipMaterialProfile profile)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                var sw = inst.GetComponentInChildren<ShipSkinSwitcher>(true);
                if (sw == null) { Log("prefab: no ShipSkinSwitcher found"); return; }
                Log($"prefab switcher: enabled={sw.enabled} palette={sw.palette} useShaderWear={sw.useShaderWear} skinSet={(sw.skinSet != null ? sw.skinSet.name : "none")} applyOnEnable={sw.applyOnEnable}");

                var originals = new HashSet<Material>(skin.entries.Where(e => e != null && e.original != null).Select(e => e.original));
                var dyn = new HashSet<Material>();
                foreach (var pal in new[] { "Navy", "Rust", "Olive" }) foreach (var m in BucketMaterials(skin, pal + "_Dynamic")) dyn.Add(m);
                var baked = new HashSet<Material>();
                foreach (var pal in new[] { "Navy", "Rust", "Olive" }) foreach (var w in new[] { "Clean", "Light", "Medium", "Heavy" }) foreach (var m in BucketMaterials(skin, pal + "_" + w)) baked.Add(m);

                int nOrig = 0, nDyn = 0, nBaked = 0, nOther = 0;
                var snap = new Dictionary<Renderer, Material[]>();
                foreach (var r in inst.GetComponentsInChildren<Renderer>(true))
                {
                    var mats = r.sharedMaterials; snap[r] = mats;
                    foreach (var m in mats)
                    {
                        if (m == null) continue;
                        if (originals.Contains(m)) nOrig++; else if (dyn.Contains(m)) nDyn++; else if (baked.Contains(m)) nBaked++; else nOther++;
                    }
                }
                Log($"prefab renderers: {snap.Count}; material slots: stock originals {nOrig}, dynamic {nDyn}, baked tier {nBaked}, other (glass/screens/etc) {nOther}");

                // existing Apply in edit mode, once per palette
                foreach (var pal in new[] { ShipSkinSet.Palette.Navy, ShipSkinSet.Palette.Rust, ShipSkinSet.Palette.Olive })
                {
                    sw.palette = pal;
                    sw.Apply();
                    int changedR = snap.Count(kv => kv.Key != null && !kv.Key.sharedMaterials.SequenceEqual(kv.Value));
                    int hasMpb = snap.Keys.Count(r => r != null && r.HasPropertyBlock());
                    Log($"existing Apply() in edit mode, palette {pal}: renderers whose materials changed vs prefab = {changedR}; renderers with a property block (not saved) = {hasMpb}");
                }
                // simulate a domain reload: a brand-new switcher component has forgotten the original materials
                sw.palette = ShipSkinSet.Palette.Navy; sw.Apply();
                var expectNavy = snap.Keys.ToDictionary(x => x, x => x.sharedMaterials);
                sw.palette = ShipSkinSet.Palette.Olive; sw.Apply();
                var fresh = sw.gameObject.AddComponent<ShipSkinSwitcher>();
                fresh.skinSet = sw.skinSet; fresh.exteriorWear = sw.exteriorWear; fresh.interiorWear = sw.interiorWear; fresh.useShaderWear = sw.useShaderWear;
                fresh.exteriorWearLevel = sw.exteriorWearLevel; fresh.interiorWearLevel = sw.interiorWearLevel; fresh.screenDetail = sw.screenDetail;
                fresh.exteriorPathKeywords = sw.exteriorPathKeywords; fresh.interiorPathKeywords = sw.interiorPathKeywords;
                fresh.palette = ShipSkinSet.Palette.Navy; fresh.Apply();
                int match = expectNavy.Count(kv => kv.Key.sharedMaterials.SequenceEqual(kv.Value));
                Log($"fresh switcher (as after a script reload) switching Olive -> Navy: renderers now matching a normal Navy apply = {match} of {expectNavy.Count}");
                var fresh2 = sw.gameObject.AddComponent<ShipSkinSwitcher>(); fresh2.skinSet = sw.skinSet;
                fresh2.Restore();
                int stockBack = snap.Count(kv => kv.Key.sharedMaterials.SequenceEqual(kv.Value));
                Log($"fresh switcher Restore Stock: renderers back to the prefab's original materials = {stockBack} of {snap.Count}");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        static void CopyTest(ShipMaterialProfile profile)
        {
            var src = profile.colorSets.Where(s => s.name == "Navy").SelectMany(s => s.materials).FirstOrDefault(m => m != null);
            if (src == null) { Log("copy test: no source material"); return; }
            string srcPath = AssetDatabase.GetAssetPath(src);
            if (AssetDatabase.LoadAssetAtPath<Material>(TempMatPath) != null) AssetDatabase.DeleteAsset(TempMatPath);
            if (!AssetDatabase.CopyAsset(srcPath, TempMatPath)) { Log("copy test: CopyAsset failed"); return; }
            var copy = AssetDatabase.LoadAssetAtPath<Material>(TempMatPath);
            var temp = ScriptableObject.CreateInstance<ShipMaterialProfile>();
            try
            {
                temp.colorSets.Add(new ShipMaterialProfile.ColorSet { name = "Temp", materials = new List<Material> { copy } });
                bool sel = temp.SelectMaterial(0, 0);
                string h0 = Hash(TempMatPath);
                int pend0 = temp.PendingChangeCount();
                int w0 = temp.Apply();
                Log($"copy test: select={sel}; captured {temp.Bindings().Count(b => ShipMaterialProfile.IsOnMaterial(copy, b.property))} fields; pending after capture {pend0}; Apply() with no edits wrote {w0}; file unchanged after no-op Apply: {Hash(TempMatPath) == h0}");

                // edit one value per group
                float wl = temp.wear.wearLevel;
                temp.colors.tint = new Color(0.25f, 0.5f, 0.75f, 1f);
                temp.specular.smoothness = Mathf.Clamp01(temp.specular.smoothness + 0.11f);
                temp.wear.wearLevel = Mathf.Clamp(wl + 0.5f, 0f, 3f);
                temp.edgeWear.edgeWear = Mathf.Clamp(temp.edgeWear.edgeWear + 0.37f, 0f, 2f);
                temp.wear.wearEnabled = !temp.wear.wearEnabled;
                temp.other.detailTiling = Mathf.Clamp(temp.other.detailTiling + 1f, 0.25f, 16f);
                int pend = temp.PendingChangeCount();
                Log("copy test: pending after 6 edits (Colors, Specular, Wear x2, Edge Wear, Other) = " + pend + " [" + string.Join(",", temp.PendingChanges()) + "]; material still untouched before Apply: " + (Hash(TempMatPath) == h0));
                int wrote = temp.Apply();
                var reloaded = AssetDatabase.LoadAssetAtPath<Material>(TempMatPath);
                string text = File.ReadAllText(TempMatPath);
                bool kw = reloaded.IsKeywordEnabled("_XWEAR");
                Log($"copy test: Apply() wrote {wrote}; file changed on disk: {Hash(TempMatPath) != h0}; material in memory tint={reloaded.GetColor("_XTint")} smooth={reloaded.GetFloat("_Smoothness"):F3} wearLevel={reloaded.GetFloat("_XWearLevel"):F2} edge={reloaded.GetFloat("_XEdgeWear"):F2} wearEnable={reloaded.GetFloat("_XWearEnable")} _XWEAR keyword={kw}; pending after Apply {temp.PendingChangeCount()}");
                Log("copy test: on-disk YAML contains new tint: " + text.Contains("_XTint: {r: 0.25, g: 0.5, b: 0.75"));

                // live apply (no save)
                temp.liveApply = true;
                temp.specular.metallic = 0.77f;
                int live = temp.ApplyLive();
                Log($"copy test: ApplyLive wrote {live}; metallic in memory {copy.GetFloat("_Metallic"):F2}");
                // capture again drops edits
                temp.specular.metallic = 0.1f; temp.Capture();
                Log("copy test: Capture after an edit restores the material value: metallic=" + temp.specular.metallic.ToString("F2"));
            }
            finally
            {
                Object.DestroyImmediate(temp);
                bool del = AssetDatabase.DeleteAsset(TempMatPath);
                Log("copy test: temp copy deleted = " + del);
            }
        }

        static void StudioCheck()
        {
            try
            {
                var reg = Type.GetType("DMI.Xenoarch.Studio.StudioRegistry, DMI.Xenoarch.Studio");
                if (reg == null) { Log("studio: registry type not found"); return; }
                var tab = reg.GetMethod("Find").Invoke(null, new object[] { "ShipSystems/ShipMaterialProfile" });
                if (tab == null)
                {
                    var all = (System.Collections.IEnumerable)reg.GetProperty("All").GetValue(null);
                    var ids = new List<string>();
                    foreach (var t in all) { var id = (string)t.GetType().GetField("Id").GetValue(t); if (id.IndexOf("profile", StringComparison.OrdinalIgnoreCase) >= 0 && id.IndexOf("material", StringComparison.OrdinalIgnoreCase) >= 0) ids.Add(id); }
                    Log("studio: tab id not found; candidates: " + string.Join(", ", ids));
                    return;
                }
                var targets = (System.Collections.IList)tab.GetType().GetMethod("ResolveTargets").Invoke(tab, null);
                int fields = 0;
                if (targets.Count > 0) fields = ((System.Collections.ICollection)tab.GetType().GetMethod("Fields").Invoke(tab, new object[] { targets[0] })).Count;
                Log($"studio: tab found; targets {targets.Count}; fields {fields}");
            }
            catch (Exception e) { Log("studio check exception: " + e.Message); }
        }
    }
}