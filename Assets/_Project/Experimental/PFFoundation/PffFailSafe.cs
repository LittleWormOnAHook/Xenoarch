// PFFoundation Phase 3 (2026-12-15, worktree only): automated-run fail-safe. With -pff-quit, the first unhandled exception (a test
// coroutine that dies would otherwise leave the player running until the queue timeout) writes runs\pff_fail_<tag>_<stamp>.txt
// with the message and stack, then quits. Added by PffPhase3Hook only when -pff-quit is present.
using System.IO;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PffFailSafe : MonoBehaviour
    {
        bool _fired;
        void OnEnable() => Application.logMessageReceived += OnLog;
        void OnDisable() => Application.logMessageReceived -= OnLog;
        void OnLog(string msg, string stack, LogType type)
        {
            if (_fired || type != LogType.Exception) return;
            _fired = true;
            try
            {
                string dir = PffArgs.Get("out", Application.persistentDataPath); Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "pff_fail_" + PffArgs.Get("run", "x") + "_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"),
                    "PFF run aborted on exception | scene " + gameObject.scene.name + " | t=" + Time.realtimeSinceStartup.ToString("0.0") + " s | " + PffArgs.All() + "\n" + msg + "\n" + stack);
            }
            catch { }
            Invoke(nameof(Quit), 2f);
        }
        // C46: Application.Quit() does nothing in the editor, so an aborted run stayed in Play Mode (ed_c45a_grass). Leave Play Mode instead; never EditorApplication.Exit.
#if UNITY_EDITOR
        void Quit() => UnityEditor.EditorApplication.isPlaying = false;
#else
        void Quit() => Application.Quit();
#endif
    }
}
