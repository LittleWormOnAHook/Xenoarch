using DMI.Xenoarch.Artifacts;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon.EditorTools
{
    /// <summary>
    /// Ceti Beta step 4 (11 Dec 2026): after a compile, makes sure the buried catalog asset exists in Resources (prefab references by GUID,
    /// so builds load it) and gives the two Ceti Beta artifact definitions an authored worldPrefab when theirs is empty (tablet = Gilded caged
    /// orb, seal = RUINS SM_Disc). Data assets only; never touches scenes, never overwrites a prefab someone already assigned. Not in Play mode.
    /// Menu: Tools/Xenoarch/Ceti Beta/Refresh Buried Catalog rebuilds the lists from the default paths.
    /// </summary>
    [InitializeOnLoad]
    static class CetiBetaBuriedSetup
    {
        static int _tries;
        static CetiBetaBuriedSetup() { EditorApplication.update += Tick; }

        /// <summary>Runs once the Editor is idle after a reload (retries while importing / compiling, gives up after ~2000 ticks).</summary>
        static void Tick()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorApplication.update -= Tick; return; }
            if ((EditorApplication.isCompiling || EditorApplication.isUpdating) && ++_tries < 2000) return;
            EditorApplication.update -= Tick;
            Ensure(false);
        }

        [MenuItem("Tools/Xenoarch/Ceti Beta/Refresh Buried Catalog")]
        static void Refresh() => Ensure(true);

        static void Ensure(bool rebuild)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            bool changed = false;
            changed |= SetPrefab(CetiBetaBuriedCatalog.TabletPath, "Assets/_Project/Prefabs/Atrifacts/Gilded caged orb.prefab");
            changed |= SetPrefab(CetiBetaBuriedCatalog.SealPath, "Assets/RUINS/Props/SM_Disc.prefab");

            var cat = AssetDatabase.LoadAssetAtPath<CetiBetaBuriedCatalog>(CetiBetaBuriedCatalog.AssetPath);
            if (cat == null)
            {
                cat = ScriptableObject.CreateInstance<CetiBetaBuriedCatalog>();
                int n = cat.FillDefaults();
                AssetDatabase.CreateAsset(cat, CetiBetaBuriedCatalog.AssetPath);
                Debug.Log($"[CetiBeta Buried] created {CetiBetaBuriedCatalog.AssetPath} ({n} references: {cat.resources.Count} resources, {cat.artifacts.Count} artifacts, {cat.structures.Count} ruins).");
                changed = true;
            }
            else if (rebuild)
            {
                int n = cat.FillDefaults();
                EditorUtility.SetDirty(cat);
                Debug.Log($"[CetiBeta Buried] refreshed the catalog ({n} references).");
                changed = true;
            }
            if (changed) AssetDatabase.SaveAssets();
        }

        static bool SetPrefab(string defPath, string prefabPath)
        {
            var def = AssetDatabase.LoadAssetAtPath<ArtifactDefinition>(defPath);
            if (def == null || def.worldPrefab != null) return false;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null) { Debug.LogWarning("[CetiBeta Buried] prefab not found: " + prefabPath); return false; }
            var so = new SerializedObject(def);
            so.FindProperty("worldPrefab").objectReferenceValue = prefab;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(def);
            Debug.Log($"[CetiBeta Buried] {def.name}.worldPrefab = {prefab.name}");
            return true;
        }
    }
}
