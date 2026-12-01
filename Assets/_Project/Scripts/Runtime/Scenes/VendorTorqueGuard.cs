using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Scenes
{
    /// <summary>
    /// Creepy_Cat <c>PhysicAddTorqueAtStart</c> calls Rigidbody.AddTorque and sets timeScale in Start
    /// on interior props that have no Rigidbody (P_Barrel_03, crates, stool, container). Disables those
    /// components before Start so they cannot throw or change timeScale. Does not edit vendor prefabs
    /// or Ship_Starter.
    /// </summary>
    static class VendorTorqueGuard
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Hook()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AfterFirstScene()
        {
            DisableBrokenTorque();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            DisableBrokenTorque();
        }

        static void DisableBrokenTorque()
        {
            var type = FindType("PhysicAddTorqueAtStart");
            if (type == null) return;
            var found = Resources.FindObjectsOfTypeAll(type);
            for (int i = 0; i < found.Length; i++)
            {
                var mb = found[i] as MonoBehaviour;
                if (mb == null) continue;
                if (!mb.gameObject.scene.IsValid()) continue;
                if (mb.GetComponent<Rigidbody>() == null)
                    mb.enabled = false;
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
