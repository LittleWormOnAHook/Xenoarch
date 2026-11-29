using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DMI.Xenoarch.Player;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Points HeldToolCatalog at authored prefabs and copies the pistol Held clip.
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
        const string PistolFbx = "Assets/FPS_Starter_Pack/Animations/Stun_Gun/Hands_Stun_Gun@Idle.FBX";
        const string PistolClipPath = "Assets/_Project/Animation/FPArms/XA_Arms_PistolIdle.anim";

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
            public HeldGripStyle grip;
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

            var pistolClip = EnsurePistolClip(log);
            if (pistolClip != null && catalog.pistolHeldClip != pistolClip)
            {
                catalog.pistolHeldClip = pistolClip;
                log.AppendLine("pistol clip " + PistolClipPath);
            }

            var pistol = new Vector3(0.025f, 0.008f, 0.035f);
            var pistolE = new Vector3(0f, 90f, 90f);
            var maps = new[]
            {
                new Map { itemId = HeldToolMeshFactory.ProbeId, prefabName = "Depth Probe", mkFrom = 1, mkThrough = 0, pos = new Vector3(0.028f, 0.01f, 0.038f), euler = pistolE, grip = HeldGripStyle.Pistol },
                new Map { itemId = HeldToolMeshFactory.ScannerId, prefabName = "Handheld Scanner", mkFrom = 1, mkThrough = 0, pos = pistol, euler = pistolE, grip = HeldGripStyle.Pistol },
                new Map { itemId = HeldToolMeshFactory.ShovelId, prefabName = "Sonic Blaster MK1", mkFrom = 1, mkThrough = 1, pos = pistol, euler = pistolE, grip = HeldGripStyle.Pistol },
                new Map { itemId = HeldToolMeshFactory.ShovelId, prefabName = "Sonic Blaster MK2", mkFrom = 2, mkThrough = 0, pos = pistol, euler = pistolE, grip = HeldGripStyle.Pistol },
                new Map { itemId = HeldToolMeshFactory.DrillId, prefabName = "Sonic Burster", mkFrom = 1, mkThrough = 0, pos = pistol, euler = pistolE, grip = HeldGripStyle.Pistol },
                new Map { itemId = HeldToolMeshFactory.BrushId, prefabName = "Held_ProbeWand", mkFrom = 1, mkThrough = 0, pos = pistol, euler = pistolE, grip = HeldGripStyle.Pistol },
                new Map { itemId = HeldToolMeshFactory.PrecisionId, prefabName = "Held_Fine Focus", mkFrom = 1, mkThrough = 0, pos = pistol, euler = pistolE, grip = HeldGripStyle.Pistol },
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
                    list.Add(NewEntry(m, prefab));
                    log.AppendLine($"added {m.itemId} Mk {m.mkFrom} -> {m.prefabName} ({m.grip})");
                }
                else
                {
                    if (existing.prefab != prefab)
                    {
                        existing.prefab = prefab;
                        log.AppendLine($"updated prefab {m.itemId} Mk {m.mkFrom} -> {m.prefabName}");
                    }
                    existing.gripStyle = m.grip;
                    log.AppendLine($"ok {m.itemId} Mk {m.mkFrom} -> {m.prefabName} grip={m.grip}");
                }
            }

            catalog.entries = list.ToArray();
            EditorUtility.SetDirty(catalog);
            AssetDatabase.SaveAssets();
            log.AppendLine("catalog " + CatalogPath + " entries=" + catalog.entries.Length);
            log.AppendLine("done");
        }

        static HeldToolEntry NewEntry(Map m, GameObject prefab) => new HeldToolEntry
        {
            itemId = m.itemId,
            mkFrom = m.mkFrom,
            mkThrough = m.mkThrough,
            prefab = prefab,
            gripStyle = m.grip,
            slotPosition = m.pos,
            slotEuler = m.euler,
            slotScale = Vector3.one,
            vibrationAmplitude = 0.0015f,
            vibrationFrequency = 18f
        };

        static AnimationClip EnsurePistolClip(StringBuilder log)
        {
            var existing = AssetDatabase.LoadAssetAtPath<AnimationClip>(PistolClipPath);
            if (existing != null) return existing;
            var src = AssetDatabase.LoadAllAssetsAtPath(PistolFbx).OfType<AnimationClip>().FirstOrDefault(c => c != null && !c.name.StartsWith("__preview__"));
            if (src == null)
            {
                log.AppendLine("MISSING pistol source clip " + PistolFbx);
                return null;
            }
            var dir = Path.GetDirectoryName(PistolClipPath);
            if (!AssetDatabase.IsValidFolder(dir))
            {
                log.AppendLine("MISSING folder " + dir);
                return null;
            }
            var copy = Object.Instantiate(src);
            copy.name = "XA_Arms_PistolIdle";
            var settings = AnimationUtility.GetAnimationClipSettings(copy);
            settings.loopTime = true;
            AnimationUtility.SetAnimationClipSettings(copy, settings);
            AssetDatabase.CreateAsset(copy, PistolClipPath);
            log.AppendLine("created " + PistolClipPath);
            return AssetDatabase.LoadAssetAtPath<AnimationClip>(PistolClipPath);
        }

        static GameObject LoadPrefab(string name)
        {
            string path = PrefabFolder + "/" + name + ".prefab";
            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }
    }
}
