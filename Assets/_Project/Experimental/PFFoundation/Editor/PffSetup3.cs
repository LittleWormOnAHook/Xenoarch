// PFFoundation Phase 3 (2026-12-15, worktree only): Phase 3 scene copies. Copies existing PFF scenes to PFF3_* names with
// AssetDatabase.CopyAsset (no scene is opened, switched or saved; Phase 2 scenes stay byte-identical). The Phase 3 components
// are added at runtime by PffPhase3Hook for any scene named PFF3_*.
using System;
using UnityEditor;

namespace DMI.Xenoarch.Experimental.PFFoundation.Editor
{
    public static class PffSetup3
    {
        const string Dir = "Assets/_Project/Experimental/PFFoundation/Scenes/";
        static readonly string[,] Copies = { { "PFF_Lunara_5000km", "PFF3_Lunara_Dig" }, { "PFF_Alythar_Surface", "PFF3_Alythar_Dig" }, { "PFF_Bryndor_Surface", "PFF3_Bryndor_Descent" } };

        public static void CopyScenes(Action<string> log)
        {
            for (int i = 0; i < Copies.GetLength(0); i++)
            {
                string src = Dir + Copies[i, 0] + ".unity", dst = Dir + Copies[i, 1] + ".unity";
                if (AssetDatabase.LoadAssetAtPath<SceneAsset>(dst) != null) { log("exists " + dst); continue; }
                log((AssetDatabase.CopyAsset(src, dst) ? "copied " : "COPY FAILED ") + src + " -> " + dst);
            }
        }
    }
}
