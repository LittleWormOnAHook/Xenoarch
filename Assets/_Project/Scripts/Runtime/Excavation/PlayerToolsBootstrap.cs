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
        {
            if (FindAnyObjectByType<PlayerToolsBootstrap>() != null) return;
            var go = new GameObject("[Xenoarch] Player tools");
            DontDestroyOnLoad(go);
            go.AddComponent<PlayerToolsBootstrap>();
        }

        static void CullExtraAudioListeners(Transform playerRoot)
        {
            var keep = playerRoot != null ? playerRoot.GetComponentInChildren<AudioListener>(true) : null;
            var all = Object.FindObjectsByType<AudioListener>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            int live = 0;
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null || !all[i].enabled) continue;
                live++;
                if (keep != null && all[i] != keep && all[i] != keep) { all[i].enabled = false; live--; }
            }
            // If the player has no listener, leave exactly one enabled (the first we saw).
            if (keep == null && live > 1)
            {
                bool first = true;
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] == null || !all[i].enabled) continue;
                    if (first) { first = false; continue; }
                    all[i].enabled = false;
                }
            }
        }

        void Update()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            if (_done != null && _done.gameObject.activeInHierarchy) { CullExtraAudioListeners(_done); return; }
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
            CullExtraAudioListeners(root);
        }
    }
}