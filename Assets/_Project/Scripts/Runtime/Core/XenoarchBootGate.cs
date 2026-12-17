// Phase 2 (PF foundation worktree only, 2026-12-15): scene-aware startup gate for Xenoarch's global bootstrappers.
// Scenes under SuppressedSceneFolder (native Planet Forge test scenes) get no Xenoarch auto-spawned systems.
// Unity loads the first scene's objects before BeforeSceneLoad callbacks, so the active scene path is valid there.
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Core
{
    public static class XenoarchBootGate
    {
        public const string SuppressedSceneFolder = "Assets/_Project/Experimental/PFFoundation/";
        public static int SuppressedCount;
        public static readonly System.Text.StringBuilder SuppressedNames = new System.Text.StringBuilder();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { SuppressedCount = 0; SuppressedNames.Length = 0; }

        /// <summary>False when the active scene is a native Planet Forge test scene: callers skip their auto-spawn.</summary>
        public static bool Allow([System.Runtime.CompilerServices.CallerFilePath] string caller = "")
        {
            string path = SceneManager.GetActiveScene().path ?? "";
            if (!path.StartsWith(SuppressedSceneFolder, System.StringComparison.OrdinalIgnoreCase)) return true;
            SuppressedCount++;
            if (SuppressedNames.Length < 4000) SuppressedNames.Append(System.IO.Path.GetFileNameWithoutExtension(caller)).Append(';');
            return false;
        }
    }
}
