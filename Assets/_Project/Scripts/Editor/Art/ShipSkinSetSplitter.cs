using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DMI.Xenoarch.Ship;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Moves a ShipSkinSet's variant materials out of the set's own hard references into lazily loaded
    /// Resources/ShipSkins buckets (<see cref="ShipSkinBucket"/>), so referencing the set (e.g. from the Mark_1 prefab) no longer
    /// pulls every palette x wear variant - and their 4K textures - into memory. The set asset stays valid for existing
    /// references (same GUID, same entries / originals); only the variant references move. Idempotent. Verifies that every
    /// (original, palette, wear / dynamic / screen) resolves to the same material before and after.
    /// Run: menu Xenoarch/Ship Skins/Split Ship Skin Set into lazy buckets, or drop Temp/xenoarch_skinsplit.trigger.
    /// Never edits prefabs or scenes.
    /// </summary>
    static class ShipSkinSetSplitter
    {
        const string Trigger = "Temp/xenoarch_skinsplit.trigger";
        const string Log = "Logs/xenoarch_skinsplit.txt";
        const string SetPath = "Assets/_Project/Texure-Materials/ShipSkinSet_Ship.asset";
        const string BucketResources = "ShipSkins";
        const string BucketFolder = "Assets/_Project/Resources/ShipSkins";
        const string ShipPrefab = "Assets/_Project/Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab";
        const string ShipScene = "Assets/_Project/Scenes/Ship_Starter.unity";
        static double _next;

        [InitializeOnLoadMethod]
        static void Hook() => EditorApplication.update += Poll;

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (!File.Exists(Trigger)) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            File.Delete(Trigger);
            Menu();
        }

        [MenuItem("Xenoarch/Ship Skins/Split Ship Skin Set into lazy buckets")]
        static void Menu()
        {
            var sb = new StringBuilder();
            try { Run(sb); }
            catch (Exception e) { sb.AppendLine("FAILED: " + e); }
            Directory.CreateDirectory("Logs");
            File.WriteAllText(Log, sb.ToString());
            Debug.Log("[ShipSkins] split:\n" + sb);
        }

        static void Run(StringBuilder log)
        {
            var set = AssetDatabase.LoadAssetAtPath<ShipSkinSet>(SetPath);
            if (set == null) { log.AppendLine("no set at " + SetPath); return; }
            log.AppendLine($"[{DateTime.Now:HH:mm:ss}] before: ship prefab deps ~{EstimateMB(ShipPrefab)} MB textures, scene ~{EstimateMB(ShipScene)} MB; set deps materials in Texure-Materials: {MatDeps(SetPath)}");
            Split(set, log);
            log.AppendLine($"after: ship prefab deps ~{EstimateMB(ShipPrefab)} MB textures, scene ~{EstimateMB(ShipScene)} MB; set deps materials in Texure-Materials: {MatDeps(SetPath)}");
        }

        public static void Split(ShipSkinSet set, StringBuilder log)
        {
            // 1) expected resolution (only while hard references exist)
            var expected = new List<(Material orig, string pal, string kind, Material want)>();
            var palettes = new[] { ShipSkinSet.Palette.Navy, ShipSkinSet.Palette.Rust, ShipSkinSet.Palette.Olive };
            bool legacy = set.entries.Any(e => e != null && (e.variants.Any(v => v.material != null) || e.dynamic.Any(d => d.material != null)))
                          || set.screens.Any(s => s != null && (s.detailA != null || s.detailB != null || s.detailC != null));
            set.InvalidateCaches();
            if (legacy)
            {
                foreach (var e in set.entries)
                {
                    if (e == null || e.original == null) continue;
                    foreach (var p in palettes)
                    {
                        for (int w = 0; w <= 3; w++) expected.Add((e.original, p.ToString(), ((ShipSkinSet.Wear)w).ToString(), set.Resolve(e.original, p, (ShipSkinSet.Wear)w)));
                        expected.Add((e.original, p.ToString(), "Dynamic", set.ResolveDynamic(e.original, p)));
                    }
                }
                foreach (var s in set.screens)
                {
                    if (s == null || s.original == null) continue;
                    foreach (var d in new[] { ShipSkinSet.ScreenDetail.A, ShipSkinSet.ScreenDetail.B, ShipSkinSet.ScreenDetail.C })
                        expected.Add((s.original, "Screen", d.ToString(), set.ResolveScreen(s.original, d)));
                }

                // 2) gather buckets
                var buckets = new Dictionary<string, List<ShipSkinBucket.Item>>();
                void Add(string name, Material original, Material material)
                {
                    if (original == null || material == null) return;
                    if (!buckets.TryGetValue(name, out var l)) buckets[name] = l = new List<ShipSkinBucket.Item>();
                    int i = l.FindIndex(x => x.original == original);
                    var it = new ShipSkinBucket.Item { original = original, material = material };
                    if (i >= 0) l[i] = it; else l.Add(it);
                }
                foreach (var e in set.entries)
                {
                    if (e == null) continue;
                    foreach (var v in e.variants) Add($"{set.vehicle}_{v.palette}_{v.wear}", e.original, v.material);
                    foreach (var d in e.dynamic) Add($"{set.vehicle}_{d.palette}_Dynamic", e.original, d.material);
                }
                foreach (var s in set.screens)
                {
                    Add($"{set.vehicle}_Screen_A", s.original, s.detailA);
                    Add($"{set.vehicle}_Screen_B", s.original, s.detailB);
                    Add($"{set.vehicle}_Screen_C", s.original, s.detailC);
                }

                // 3) write bucket assets
                if (!AssetDatabase.IsValidFolder(BucketFolder)) AssetDatabase.CreateFolder("Assets/_Project/Resources", BucketResources);
                foreach (var kv in buckets.OrderBy(k => k.Key))
                {
                    string path = $"{BucketFolder}/{kv.Key}.asset";
                    var b = AssetDatabase.LoadAssetAtPath<ShipSkinBucket>(path);
                    if (b == null) { b = ScriptableObject.CreateInstance<ShipSkinBucket>(); AssetDatabase.CreateAsset(b, path); }
                    b.items = kv.Value;
                    EditorUtility.SetDirty(b);
                    log.AppendLine($"bucket {kv.Key}: {kv.Value.Count} materials");
                }

                // 4) drop the hard references from the set (entries keep their originals; the prefab's reference to the set stays valid)
                foreach (var e in set.entries) { if (e == null) continue; e.variants.Clear(); e.dynamic.Clear(); }
                foreach (var s in set.screens) { if (s == null) continue; s.detailA = s.detailB = s.detailC = null; }
                set.bucketFolder = BucketResources;
                EditorUtility.SetDirty(set);
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }
            else log.AppendLine("set already split (no hard variant references); verifying only");
            set.bucketFolder = BucketResources;
            set.InvalidateCaches();

            // 5) verify
            int mism = 0, checkedN = 0, bad = 0;
            foreach (var x in expected)
            {
                Material got = x.pal == "Screen" ? set.ResolveScreen(x.orig, (ShipSkinSet.ScreenDetail)Enum.Parse(typeof(ShipSkinSet.ScreenDetail), x.kind))
                    : x.kind == "Dynamic" ? set.ResolveDynamic(x.orig, (ShipSkinSet.Palette)Enum.Parse(typeof(ShipSkinSet.Palette), x.pal))
                    : set.Resolve(x.orig, (ShipSkinSet.Palette)Enum.Parse(typeof(ShipSkinSet.Palette), x.pal), (ShipSkinSet.Wear)Enum.Parse(typeof(ShipSkinSet.Wear), x.kind));
                checkedN++;
                if (got != x.want) { mism++; if (mism <= 10) log.AppendLine($"MISMATCH {x.orig?.name} {x.pal}/{x.kind}: expected {x.want?.name} got {got?.name}"); }
            }
            foreach (var guid in AssetDatabase.FindAssets("t:ShipSkinBucket", new[] { BucketFolder }))
            {
                var b = AssetDatabase.LoadAssetAtPath<ShipSkinBucket>(AssetDatabase.GUIDToAssetPath(guid));
                foreach (var it in b.items)
                {
                    var sh = it.material != null ? it.material.shader : null;
                    if (it.material == null || sh == null || !sh.isSupported || sh.name == "Hidden/InternalErrorShader") { bad++; log.AppendLine($"BAD material in {b.name}: {(it.material != null ? it.material.name : "null")}"); }
                }
            }
            log.AppendLine($"verified {checkedN} resolutions: {mism} mismatches; {bad} missing / unsupported-shader materials; Resources.Load works for {Resources.LoadAll<ShipSkinBucket>(BucketResources).Length} buckets");
        }

        static int MatDeps(string path) =>
            AssetDatabase.GetDependencies(path, true).Count(p => p.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) && p.Contains("/Texure-Materials/Materials/"));

        /// <summary>Rough GPU size of every texture reachable from <paramref name="root"/> (import max size, 1 B/px compressed / 4 B/px uncompressed, +1/3 mips). Matches the Editor's tex= figure closely.</summary>
        static long EstimateMB(string root)
        {
            double bytes = 0;
            foreach (var p in AssetDatabase.GetDependencies(root, true))
            {
                if (!(AssetImporter.GetAtPath(p) is TextureImporter ti)) continue;
                double px = (double)ti.maxTextureSize * ti.maxTextureSize;
                bytes += px * (ti.textureCompression == TextureImporterCompression.Uncompressed ? 4.0 : 1.0) * (ti.mipmapEnabled ? 1.333 : 1.0);
            }
            return (long)(bytes / (1024 * 1024));
        }
    }
}