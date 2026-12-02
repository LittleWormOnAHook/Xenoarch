using System;
using System.IO;
using System.Linq;
using DMI.Xenoarch.Ship;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Builds/refreshes a ShipSkinSet from the reworked materials in Assets/_Project/Texure-Materials/Materials/&lt;Vehicle&gt;:
    ///   &lt;Palette&gt;/&lt;Wear&gt;/&lt;Vehicle&gt;_&lt;Original&gt;_&lt;Palette&gt;_&lt;Wear&gt;.mat and Screens/&lt;Vehicle&gt;_&lt;Original&gt;_Detail&lt;A|B|C&gt;.mat.
    /// Originals are matched by exact material name under Assets/_Creepy_Cat. Never edits prefabs or scenes.
    /// </summary>
    static class ShipSkinSetBuilder
    {
        const string Root = "Assets/_Project/Texure-Materials";

        [MenuItem("Xenoarch/Ship Skins/Build Ship Skin Set")]
        static void BuildShip() => Build("Ship");

        public static ShipSkinSet Build(string vehicle)
        {
            string matRoot = $"{Root}/Materials/{vehicle}";
            if (!AssetDatabase.IsValidFolder(matRoot)) { Debug.LogWarning($"[ShipSkins] No folder {matRoot}"); return null; }
            string assetPath = $"{Root}/ShipSkinSet_{vehicle}.asset";
            var set = AssetDatabase.LoadAssetAtPath<ShipSkinSet>(assetPath);
            if (set == null) { set = ScriptableObject.CreateInstance<ShipSkinSet>(); AssetDatabase.CreateAsset(set, assetPath); }
            set.vehicle = vehicle; set.entries.Clear(); set.screens.Clear();
            var vendor = AssetDatabase.FindAssets("t:Material", new[] { "Assets/_Creepy_Cat" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .GroupBy(p => Path.GetFileNameWithoutExtension(p)).ToDictionary(g => g.Key, g => g.First());
            Material Original(string name) => vendor.TryGetValue(name, out var p) ? AssetDatabase.LoadAssetAtPath<Material>(p) : null;
            int n = 0, missing = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { matRoot }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                string file = Path.GetFileNameWithoutExtension(path);
                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (!file.StartsWith(vehicle + "_")) continue;
                string body = file.Substring(vehicle.Length + 1);
                if (path.Contains("/Screens/"))
                {
                    int k = body.LastIndexOf("_Detail", StringComparison.Ordinal);
                    if (k < 0) continue;
                    var orig = Original(body.Substring(0, k)); if (orig == null) { missing++; continue; }
                    var se = set.screens.FirstOrDefault(s => s.original == orig);
                    if (se == null) { se = new ShipSkinSet.ScreenEntry { original = orig }; set.screens.Add(se); }
                    string st = body.Substring(k + 7);
                    if (st == "A") se.detailA = mat; else if (st == "B") se.detailB = mat; else if (st == "C") se.detailC = mat;
                    n++; continue;
                }
                var parts = body.Split('_');
                if (parts.Length < 3) continue;
                if (parts[parts.Length - 1] == "Dynamic")
                {
                    if (!Enum.TryParse(parts[parts.Length - 2], out ShipSkinSet.Palette dpal)) continue;
                    var dorig = Original(string.Join("_", parts.Take(parts.Length - 2))); if (dorig == null) { missing++; continue; }
                    var de = set.entries.FirstOrDefault(x => x.original == dorig);
                    if (de == null) { de = new ShipSkinSet.Entry { original = dorig }; set.entries.Add(de); }
                    de.dynamic.Add(new ShipSkinSet.DynamicVariant { palette = dpal, material = mat });
                    n++; continue;
                }
                if (!Enum.TryParse(parts[parts.Length - 1], out ShipSkinSet.Wear wear)) continue;
                if (!Enum.TryParse(parts[parts.Length - 2], out ShipSkinSet.Palette pal)) continue;
                string origName = string.Join("_", parts.Take(parts.Length - 2));
                var o = Original(origName); if (o == null) { missing++; continue; }
                var e = set.entries.FirstOrDefault(x => x.original == o);
                if (e == null) { e = new ShipSkinSet.Entry { original = o }; set.entries.Add(e); }
                e.variants.Add(new ShipSkinSet.Variant { palette = pal, wear = wear, material = mat });
                n++;
            }
            EditorUtility.SetDirty(set); AssetDatabase.SaveAssets();
            Debug.Log($"[ShipSkins] {assetPath}: {set.entries.Count} materials, {set.screens.Count} screens, {n} variants ({missing} without a vendor original).");
            // Keep the set lazy: re-split the freshly added hard references into the Resources buckets.
            if (!string.IsNullOrEmpty(set.bucketFolder)) ShipSkinSetSplitter.Split(set, new System.Text.StringBuilder());
            return set;
        }
    }
}
