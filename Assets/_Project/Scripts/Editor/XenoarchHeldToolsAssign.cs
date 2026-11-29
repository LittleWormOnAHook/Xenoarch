using System.Collections.Generic;
using System.IO;
using System.Text;
using DMI.Xenoarch.Player;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Points HeldToolCatalog at the authored prefabs in Assets/Xenoarch/Tools/Held/Prefabs and fills default grip poses.
    /// Never modifies prefab contents, never enters Play, and never saves a scene.
    /// Menu: Tools/Xenoarch/Player/Assign Held Tool Prefabs
    /// Trigger: Temp/xenoarch_heldtools_assign.trigger -> Logs/xenoarch_heldtools_assign.txt
    /// </summary>
    [InitializeOnLoad]
    public static class XenoarchHeldToolsAssign
    {
        public const string Trigger = "Temp/xenoarch_heldtools_assign.trigger";
        public const string LogPath = "Logs/xenoarch_heldtools_assign.txt";
        public const string PrefabFolder = "Assets/Xenoarch/Tools/Held/Prefabs";
        public const string CatalogPath = "Assets/_Project/Resources/Tools/HeldToolCatalog.asset";

        static XenoarchHeldToolsAssign()
        {
            EditorApplication.update += Tick;
        }

        static void Tick()
        {
            if (!File.Exists(Trigger)) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
            File.Delete(Trigger);
            RunFromTrigger();
        }

        [MenuItem("Tools/Xenoarch/Player/Assign Held Tool Prefabs")]
        public static void MenuAssign() => RunFromTrigger();

        [MenuItem("Tools/Xenoarch/Player/Capture Held Tool Pose From Play")]
        public static void MenuCapture()
        {
            if (!Application.isPlaying)
            {
                Debug.LogWarning("[Xenoarch] Capture Held Tool Pose only works while Play is running with a tool equipped.");
                return;
            }
            var vis = Object.FindAnyObjectByType<HeldToolVisuals>();
            if (vis == null)
            {
                Debug.LogWarning("[Xenoarch] No HeldToolVisuals in the scene.");
                return;
            }
            var catalog = HeldToolCatalog.Load();
            var entry = vis.CaptureActivePose();
            if (entry == null)
            {
                Debug.LogWarning("[Xenoarch] Nothing to capture — equip a tool that has a catalog row, move it in the hand, then run this again.");
                return;
            }
            if (catalog != null) EditorUtility.SetDirty(catalog);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Xenoarch] Saved grip pose for {entry.itemId} (Mk from {entry.mkFrom}): pos={entry.slotPosition} euler={entry.slotEuler} scale={entry.slotScale}");
        }

        public static void RunFromTrigger()
        {
            var log = new StringBuilder();
            try { Run(log); }
            catch (System.Exception e) { log.AppendLine("ERROR " + e); }
            Directory.CreateDirectory("Logs");
            File.WriteAllText(LogPath, log.ToString());
            Debug.Log("[Xenoarch] Held tool assign: " + log.ToString().TrimEnd());
        }

        struct Map
        {
            public string itemId, prefabName;
            public int mkFrom, mkThrough;
            public Vector3 pos, euler;
        }

        static void Run(StringBuilder log)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                log.AppendLine("skipped: editor is playing");
                return;
            }

            var catalog = AssetDatabase.LoadAssetAtPath<HeldToolCatalog>(CatalogPath);
            if (catalog == null)
            {
                log.AppendLine("ERROR catalog missing at " + CatalogPath);
                return;
            }

            var pistol = new Vector3(0.025f, 0.008f, 0.035f);
            var pistolE = new Vector3(0f, 90f, 90f);
            var defaultP = new Vector3(0.03f, 0.012f, 0.04f);
            var maps = new[]
            {
                new Map { itemId = HeldToolMeshFactory.ProbeId, prefabName = "Depth Probe", mkFrom = 1, mkThrough = 0, pos = new Vector3(0.028f, 0.01f, 0.038f), euler = pistolE },
                new Map { itemId = HeldToolMeshFactory.ScannerId, prefabName = "Handheld Scanner", mkFrom = 1, mkThrough = 0, pos = pistol, euler = pistolE },
                new Map { itemId = HeldToolMeshFactory.ShovelId, prefabName = "Sonic Blaster MK1", mkFrom = 1, mkThrough = 1, pos = pistol, euler = pistolE },
                new Map { itemId = HeldToolMeshFactory.ShovelId, prefabName = "Sonic Blaster MK2", mkFrom = 2, mkThrough = 0, pos = pistol, euler = pistolE },
                new Map { itemId = HeldToolMeshFactory.DrillId, prefabName = "Sonic Burster", mkFrom = 1, mkThrough = 0, pos = pistol, euler = pistolE },
                new Map { itemId = HeldToolMeshFactory.BrushId, prefabName = "Held_BrushStubby", mkFrom = 1, mkThrough = 0, pos = defaultP, euler = pistolE },
                new Map { itemId = HeldToolMeshFactory.PrecisionId, prefabName = "Held_PrecisionDual", mkFrom = 1, mkThrough = 0, pos = defaultP, euler = pistolE },
            };

            var list = catalog.entries != null ? new List<HeldToolEntry>(catalog.entries) : new List<HeldToolEntry>();
            list.RemoveAll(e => e == null);
            foreach (var m in maps)
            {
                var prefab = LoadPrefab(m.prefabName);
                if (prefab == null)
                {
                    log.AppendLine("MISSING prefab " + m.prefabName);
                    continue;
                }
                var existing = list.Find(e => e.itemId == m.itemId && e.mkFrom == m.mkFrom);
                if (existing == null)
                {
                    list.Add(new HeldToolEntry
                    {
                        itemId = m.itemId,
                        mkFrom = m.mkFrom,
                        mkThrough = m.mkThrough,
                        prefab = prefab,
                        slotPosition = m.pos,
                        slotEuler = m.euler,
                        slotScale = Vector3.one
                    });
                    log.AppendLine($"added {m.itemId} Mk {m.mkFrom} -> {m.prefabName}");
                }
                else
                {
                    if (existing.prefab != prefab)
                    {
                        existing.prefab = prefab;
                        log.AppendLine($"updated prefab {m.itemId} Mk {m.mkFrom} -> {m.prefabName}");
                    }
                    else
                        log.AppendLine($"ok {m.itemId} Mk {m.mkFrom} -> {m.prefabName}");
                }
            }

            catalog.entries = list.ToArray();
            EditorUtility.SetDirty(catalog);
            AssetDatabase.SaveAssets();
            log.AppendLine("catalog " + CatalogPath + " entries=" + catalog.entries.Length);
            log.AppendLine("done");
        }

        static GameObject LoadPrefab(string name)
        {
            string path = PrefabFolder + "/" + name + ".prefab";
            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }
    }
}
