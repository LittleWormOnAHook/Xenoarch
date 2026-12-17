using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Runtime safety net for static chain props that are not under a <see cref="HangingSway"/>
    /// (SM_LChainD2, SM_ChainStop, ...). Their Deadly_Ruins collision proxies (C_SM_LChain*, C_SM_Chain*)
    /// are concave MeshColliders that can wedge the player's CharacterController. Chains are visual only,
    /// so those proxies are switched off after each scene load (and once more shortly after, for props
    /// spawned late). No scene or prefab data is changed.
    /// </summary>
    public static class ChainColliderGuard
    {
        static readonly string[] ProxyPrefixes = { "C_SM_LChain", "C_SM_Chain" };
        static bool _hooked;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => _hooked = false;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Init()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (!_hooked)
            {
                _hooked = true;
                SceneManager.sceneLoaded += OnSceneLoaded;
            }
            Sweep("startup");
            Runner.Spawn();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            Sweep("sceneLoaded " + scene.name);
            Runner.Spawn();
        }

        static bool IsChainProxy(string name)
        {
            for (int i = 0; i < ProxyPrefixes.Length; i++)
                if (name.StartsWith(ProxyPrefixes[i], System.StringComparison.Ordinal)) return true;
            return false;
        }

        static void Sweep(string why)
        {
            var cols = Object.FindObjectsByType<Collider>(FindObjectsInactive.Include);
            int off = 0;
            for (int i = 0; i < cols.Length; i++)
            {
                var c = cols[i];
                if (c == null || c.isTrigger || !c.enabled) continue;
                if (!IsChainProxy(c.gameObject.name)) continue;
                c.enabled = false;
                off++;
            }
            if (off > 0)
                Debug.Log("[ChainColliderGuard] " + why + ": disabled " + off + " chain collision proxy collider(s).");
        }

        sealed class Runner : MonoBehaviour
        {
            static Runner _live;

            public static void Spawn()
            {
                if (_live != null) return;
                var go = new GameObject("[ChainColliderGuard]") { hideFlags = HideFlags.HideAndDontSave };
                _live = go.AddComponent<Runner>();
            }

            IEnumerator Start()
            {
                yield return new WaitForSecondsRealtime(3f);
                Sweep("late sweep");
                Destroy(gameObject);
            }
        }
    }
}