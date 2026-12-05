using System.IO;
using System.Linq;
using System.Text;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Crafting;
using DMI.Xenoarch.Inventory;
using DMI.Xenoarch.Materials;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Cargo capacity upgrade recipes (t1125s4923): Pack Expansion I-III (pack.capacity), Shuttle Cargo Expansion I-III (shuttle.cargo) and
    /// Rover Cargo Expansion I-III (rover.cargo). Costs, craft times, craft levels and prerequisites copy the ship.hold "Storage Expansion"
    /// recipes (alloy plate 4 / plate 6 + nickel 2 + circuit 1 / plate 8 + circuit 2 + platinum 1, Ship workshop), so the three new lines cost the same as
    /// a crate upgrade. Additive and rerunnable: creates missing Craft_*.asset files, refreshes their fields, appends them to config.craftRecipes.
    /// Trigger: Temp/xenoarch_cargoup.trigger. Report: Logs/xenoarch_cargoup.txt.
    /// </summary>
    public static class XenoarchCargoUpgradesSetup
    {
        public const string Trigger = "Temp/xenoarch_cargoup.trigger";
        const string CraftFolder = XenoarchSetup.Root + "/Data/Crafting";

        [MenuItem("Tools/Xenoarch/Setup/Cargo Capacity Upgrades (pack, shuttle, rover)")]
        public static void Menu() => RunFromTrigger();

        public static void RunFromTrigger()
        {
            var sb = new StringBuilder();
            var config = AssetDatabase.LoadAssetAtPath<XenoarchConfig>(XenoarchSetup.ConfigPath);
            if (config == null) sb.AppendLine("No XenoarchConfig at " + XenoarchSetup.ConfigPath);
            else Run(config, sb);
            Directory.CreateDirectory("Logs");
            File.WriteAllText("Logs/xenoarch_cargoup.txt", sb.ToString());
            Debug.Log("[Xenoarch] Cargo upgrades setup:\n" + sb);
        }

        public static void Run(XenoarchConfig config, StringBuilder log)
        {
            XenoarchSetup.EnsureFolder(CraftFolder);
            const string P = XenoarchCraftingSetup.Plate, C = XenoarchCraftingSetup.Circuit, Ni = XenoarchCraftingSetup.Nickel, Pt = XenoarchCraftingSetup.Platinum;
            var lines = new (string key, string upgradeId, string title, string what, int[] slots)[]
            {
                ("pack", UpgradeCatalog.PackCapacity, "Pack Expansion", "backpack", CargoCapacity.PackSlotsByLevel),
                ("shuttle_cargo", UpgradeCatalog.ShuttleCargo, "Shuttle Cargo Expansion", "shuttle hold", CargoCapacity.ShuttleSlotsByLevel),
                ("rover_cargo", UpgradeCatalog.RoverCargo, "Rover Cargo Expansion", "rover hold", CargoCapacity.RoverSlotsByLevel),
            };
            string[] roman = { "", "I", "II", "III" };
            // Same shape as craft.hold_1..3: (ingredients, seconds, craft level, prerequisite recipes)
            var tiers = new (( string, int)[] ins, float secs, int craftLevel, string[] prereq)[]
            {
                (new[] { (P, 4) }, 6f, 0, new[] { "craft.alloy_plate" }),
                (new[] { (P, 6), (Ni, 2), (C, 1) }, 8f, 2, new[] { "craft.circuit" }),
                (new[] { (P, 8), (C, 2), (Pt, 1) }, 10f, 3, new string[0]),
            };

            int added = 0, total = 0;
            var crafts = config.craftRecipes ?? new System.Collections.Generic.List<CraftRecipe>();
            foreach (var l in lines)
                for (int lvl = 1; lvl <= 3; lvl++)
                {
                    string id = $"craft.{l.key}_{lvl}";
                    var t = tiers[lvl - 1];
                    var r = Load($"{CraftFolder}/Craft_{l.key}_{lvl}.asset");
                    r.SetIdForTooling(id);
                    r.displayName = $"{l.title} {roman[lvl]}";
                    r.description = $"More {l.what} slots ({l.slots[lvl - 1]} to {l.slots[lvl]}).";
                    r.category = CraftCategory.Upgrades;
                    r.ingredients = t.ins.Select(i => new ItemAmount(i.Item1, i.Item2)).ToList();
                    r.outputItemId = ""; r.outputAmount = 1; r.upgradeId = l.upgradeId; r.upgradeLevel = lvl;
                    r.craftSeconds = t.secs; r.station = CraftStation.Ship; r.unlockFact = "";
                    r.discoverResources = new System.Collections.Generic.List<string>(); r.discoverCount = 0;
                    r.craftLevel = t.craftLevel; r.prerequisiteRecipes = t.prereq.ToList(); r.requiredFacts = new System.Collections.Generic.List<string>();
                    r.creditCost = 0; r.xp = 0;
                    EditorUtility.SetDirty(r);
                    total++;
                    if (!crafts.Contains(r)) { crafts.Add(r); added++; }
                }
            config.craftRecipes = crafts;
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssets();
            log.AppendLine($"Cargo upgrades: {total} recipes ensured, {added} appended to config ({crafts.Count} recipes total).");
            foreach (var l in lines)
                log.AppendLine($"  {l.upgradeId}: {string.Join(" / ", l.slots)} slots");
        }

        static CraftRecipe Load(string path)
        {
            var a = AssetDatabase.LoadAssetAtPath<CraftRecipe>(path);
            if (a != null) return a;
            a = ScriptableObject.CreateInstance<CraftRecipe>();
            AssetDatabase.CreateAsset(a, path);
            return a;
        }
    }
}
