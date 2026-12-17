using DMI.Xenoarch.Core;
using DMI.Xenoarch.Lighting;
using DMI.Xenoarch.Player;
using UnityEngine;

namespace DMI.Xenoarch.Excavation
{
    /// <summary>
    /// ZEN-21: hotbar keys 2-8 are handled by <see cref="DigTool"/> and <see cref="DepthProbeTool"/>, which used to be
    /// added only on planets with dig sites or caches (ExcavationDirector / ValuableSiteDirector), so on the ship, the hub
    /// or an empty site the keys did nothing. This keeps both on the player in every scene with a game session (checked
    /// once a second until the current rig has them). Away from a site the tools equip and say there is nothing to dig.
    /// </summary>
    public sealed class PlayerToolsBootstrap : MonoBehaviour
    {
        Transform _done;
        float _next;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (FindAnyObjectByType<PlayerToolsBootstrap>() != null) return;
            var go = new GameObject("[Xenoarch] Player tools");
            DontDestroyOnLoad(go);
            go.AddComponent<PlayerToolsBootstrap>();
        }

        static void CullExtraAudioListeners(Transform playerRoot)
        {
            var all = Object.FindObjectsByType<AudioListener>(FindObjectsInactive.Include);
            if (all == null || all.Length == 0) return;

            AudioListener keep = playerRoot != null ? playerRoot.GetComponentInChildren<AudioListener>(true) : null;
            if (keep != null && !(keep.enabled && keep.gameObject.activeInHierarchy))
            {
                for (int i = 0; i < all.Length; i++)
                {
                    var l = all[i];
                    if (l == null || !l.enabled || !l.gameObject.activeInHierarchy) continue;
                    if (l.transform.IsChildOf(playerRoot)) { keep = l; break; }
                }
            }
            if (keep == null)
            {
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && all[i].enabled && all[i].gameObject.activeInHierarchy)
                    { keep = all[i]; break; }
                }
            }
            if (keep == null) return;

            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i] != keep && all[i].enabled)
                    all[i].enabled = false;
            }
        }

        void LateUpdate()
        {
            CullExtraAudioListeners(_done);
        }

        void Update()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            if (_done != null && _done.gameObject.activeInHierarchy) return;
            if (XenoarchRuntime.Session == null) return;
            var rig = PlayerRigLocator.Find();
            if (rig == null || rig.Root == null) return;
            var root = rig.Root;
            if (root.GetComponent<DigTool>() == null) root.gameObject.AddComponent<DigTool>();
            DepthProbeTool.Ensure(root);
            if (root.GetComponent<DMI.Xenoarch.Exploration.SurfaceScannerTool>() == null)
                root.gameObject.AddComponent<DMI.Xenoarch.Exploration.SurfaceScannerTool>();
            if (root.GetComponent<HeldToolVisuals>() == null) root.gameObject.AddComponent<HeldToolVisuals>();
            PlayerLighting.Ensure(root);
            _done = root;
        }
    }
}