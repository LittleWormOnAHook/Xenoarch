using System;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Scenes
{
    /// <summary>
    /// Creepy_Cat <c>PhysicAddTorqueAtStart</c> calls Rigidbody.AddTorque and sets Time.timeScale = 1.5 in Start
    /// on interior props that have no Rigidbody (P_Barrel_03, crates, stool, container). Those props are also
    /// instantiated at runtime (ship interior / orbit view / re-spawns), after the one-off scene-load pass, which is why the
    /// MissingComponentException kept coming back. t788: besides the scene-load passes, this now also scans at the very start
    /// of every frame (just before Unity runs the pending Start calls) and again in late update, and disables any such
    /// component that has no Rigidbody before its Start can run. Does not edit vendor prefabs, scripts or Ship_Starter.
    /// </summary>
    static class VendorTorqueGuard
    {
        static Type _type;
        static bool _typeResolved;
        static bool _loopHooked;
        static int _logged;

        struct GuardEarly { }
        struct GuardLate { }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Hook()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            _loopHooked = false; _typeResolved = false; // domain reload may be off: the player loop is rebuilt on every Play
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            HookPlayerLoop();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AfterFirstScene()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            HookPlayerLoop();
            DisableBrokenTorque();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => DisableBrokenTorque();

        static void HookPlayerLoop()
        {
            if (_loopHooked) return;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            bool early = false, late = false;
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                var sys = loop.subSystemList[i];
                if (sys.type == typeof(EarlyUpdate) && !early)
                {
                    // First thing in EarlyUpdate: runs before ScriptRunDelayedStartupFrame (pending Start calls).
                    var list = new PlayerLoopSystem[sys.subSystemList.Length + 1];
                    list[0] = new PlayerLoopSystem { type = typeof(GuardEarly), updateDelegate = DisableBrokenTorque };
                    Array.Copy(sys.subSystemList, 0, list, 1, sys.subSystemList.Length);
                    sys.subSystemList = list;
                    loop.subSystemList[i] = sys;
                    early = true;
                }
                else if (sys.type == typeof(PreUpdate) && !late)
                {
                    // End of PreUpdate: after input / physics callbacks, before the Update scripts.
                    var list = new PlayerLoopSystem[sys.subSystemList.Length + 1];
                    Array.Copy(sys.subSystemList, 0, list, 0, sys.subSystemList.Length);
                    list[list.Length - 1] = new PlayerLoopSystem { type = typeof(GuardLate), updateDelegate = DisableBrokenTorque };
                    sys.subSystemList = list;
                    loop.subSystemList[i] = sys;
                    late = true;
                }
            }
            if (early || late)
            {
                PlayerLoop.SetPlayerLoop(loop);
                _loopHooked = true;
            }
        }

        static void DisableBrokenTorque()
        {
            if (!Application.isPlaying) return;
            if (!_typeResolved) { _type = FindType("PhysicAddTorqueAtStart"); _typeResolved = true; }
            if (_type == null) return;
            var found = UnityEngine.Object.FindObjectsByType(_type, FindObjectsInactive.Include);
            for (int i = 0; i < found.Length; i++)
            {
                var mb = found[i] as MonoBehaviour;
                if (mb == null || !mb.enabled) continue;
                if (!mb.TryGetComponent<Rigidbody>(out _)) { mb.enabled = false; if (_logged < 3) { _logged++; Debug.Log($"[Xenoarch] VendorTorqueGuard: disabled PhysicAddTorqueAtStart on '{mb.name}' (no Rigidbody)."); } }
            }
        }

        static Type FindType(string name)
        {
            var direct = Type.GetType(name + ", Assembly-CSharp");
            if (direct != null) return direct;
            var asms = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < asms.Length; i++)
            {
                try
                {
                    var t = asms[i].GetType(name, false);
                    if (t != null) return t;
                }
                catch (Exception) { /* skip dynamic / reflection-only assemblies */ }
            }
            return null;
        }
    }
}