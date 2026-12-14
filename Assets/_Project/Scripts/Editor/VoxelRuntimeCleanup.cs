#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.Editor
{
    /// <summary>Remove only explicitly temporary excavation roots left over after a play session.</summary>
    [InitializeOnLoad]
    static class VoxelRuntimeCleanup
    {
        const string Trigger = "Temp/xenoarch_excavation_cleanup.trigger";
        const string Report = "Logs/xenoarch_excavation_cleanup.txt";

        static VoxelRuntimeCleanup()
        {
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorApplication.update += PollCleanup;
        }

        static void PollCleanup()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !System.IO.File.Exists(Trigger)) return;
            System.IO.File.Delete(Trigger);
            int count = Cleanup();
            System.IO.Directory.CreateDirectory("Logs");
            System.IO.File.WriteAllText(Report, "Removed temporary excavation roots: " + count);
        }

        static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredEditMode) return;
            Cleanup();
        }

        static int Cleanup()
        {
            int count = 0;
            foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (go == null || !go.scene.IsValid()) continue;
                string n = go.name;
                bool marked = go.GetComponent("PlanetaryExcavationTransient") != null;
                bool buried = n.StartsWith("[Ceti Beta Buried] ") && go.GetComponent("CetiBetaBuriedObject") != null;
                bool temporary = (go.hideFlags & HideFlags.DontSave) != 0;
                // Generated root name is exact; some old sessions lost its runtime flags/components.
                if (marked || buried || n == "[Ceti Beta Buried Objects]" || (temporary && (
                    n == "[Ceti Beta Voxel Dig Host]" || n == "[Ceti Beta Voxel Site]" ||
                    n == "[Ceti Beta Voxel Dig Field]" || n.StartsWith("VoxelPatch Dig Site #") ||
                    n.StartsWith("[Ceti Beta Buried] "))))
                {
                    Object.DestroyImmediate(go);
                    count++;
                }
            }
            return count;
        }
    }
}
#endif
