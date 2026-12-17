// PFF C55 (2026-12-16, worktree only, Anthony t35u/pt36u): native Planet Forge vegetation at a newly committed dig-anywhere spot.
// Reference (A:\Xenoarch): RockScatterDirector keeps decorative rocks clear of dig sites, and Digger cut Unity Terrain holes only over
// dug columns, so terrain grass/trees were not drawn there. In Planet Forge the equivalent for designated sites is the site's
// SgtLandscapeCave hole: it is registered >= preRegisterKm away, so every spawner tile built on approach already skips the disc
// (SgtLandscapeSpawner.SpawnJob PointInHole), and PffGrassTest (-pff-grasstest) puts PF's grass back on the voxel ground, hiding
// tufts only over changed columns. A dig-anywhere spot registers its hole at commit, while the player stands on it, so the
// tiles around it were spawned BEFORE the hole existed and kept their grass, trees and boulders standing over the dug ground.
// Fix: after the commit registers the hole, ask the affected spawners to respawn (their public MarkAsDirty), so the new tiles
// honour the hole exactly like designated sites. Trees/boulders/other spawners always; the grass spawner only when PffGrassTest
// is active (it replaces the disc's grass with tufts hidden only around the dug columns). Without it, native grass is left as is,
// so grass is never removed across the whole patch. No plugin code is modified; nothing outside the landscape's spawners is touched.
using SpaceGraphicsToolkit.Landscape;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public static class PffDigVegetation
    {
        public static string Last = "none";

        /// <summary>Call right after a dig-anywhere spot's SgtLandscapeCave hole was registered.</summary>
        public static void RespawnAroundNewHole(SgtSphereLandscape land, string siteId)
        {
            if (land == null) return;
            bool grassReplaced = PffGrassTest.ReplacementActive; // C56: also in normal PFF3 play, where the grass replacement now runs
            var sb = new System.Text.StringBuilder();
            int n = 0;
            foreach (var sp in land.GetComponentsInChildren<SgtLandscapeSpawner>(false))
            {
                if (sp == null || !sp.isActiveAndEnabled) continue;
                bool grass = sp.gameObject.name.Contains("Grass");
                if (grass && !grassReplaced) { sb.Append(sp.gameObject.name).Append(" kept, "); continue; }
                // C58: SgtLandscapeStaticSpawner fades despawned tiles out over 1/fadeSpeed s (fadeSpeed 2 = 0.5 s) and keeps them in its
                // tile map meanwhile; the respawn finishes within a few frames, and its HandleSpawn finds the old tile still mapped,
                // cancels the despawn and keeps the OLD positions (spawned before the hole). So the tiles never rebuild with the hole.
                // Raise the fade speed for a moment so the old tiles are dropped in the next LateUpdate, before the respawn arrives.
                var st = sp as SgtLandscapeStaticSpawner;
                if (st != null) FadeBoost.Boost(st);
                sp.MarkAsDirty(); n++;
                sb.Append(sp.gameObject.name).Append(" respawn, ");
            }
            Last = siteId + ": " + n + " spawner(s) respawned around the new hole (" + sb.ToString().TrimEnd(' ', ',') + ")";
            Debug.Log("[PFF dig vegetation] " + Last);
        }
    }
}

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    // C58: temporarily raises static spawners' fade speed so a MarkAsDirty respawn really rebuilds their tiles (see above), then restores it.
    sealed class FadeBoost : MonoBehaviour
    {
        const float FastFade = 1000f;   // full fade in 1 ms: old tiles are gone after the next LateUpdate
        const float HoldSeconds = 1.5f; // restore well after the respawn (a few frames) has rebuilt the tiles
        static FadeBoost _inst;
        readonly System.Collections.Generic.Dictionary<SgtLandscapeStaticSpawner, float> _orig = new System.Collections.Generic.Dictionary<SgtLandscapeStaticSpawner, float>();
        readonly System.Collections.Generic.Dictionary<SgtLandscapeStaticSpawner, float> _until = new System.Collections.Generic.Dictionary<SgtLandscapeStaticSpawner, float>();
        readonly System.Collections.Generic.List<SgtLandscapeStaticSpawner> _restore = new System.Collections.Generic.List<SgtLandscapeStaticSpawner>();

        public static void Boost(SgtLandscapeStaticSpawner st)
        {
            if (_inst == null) { var go = new GameObject("PFF dig vegetation fade boost") { hideFlags = HideFlags.DontSave }; DontDestroyOnLoad(go); _inst = go.AddComponent<FadeBoost>(); }
            if (!_inst._orig.ContainsKey(st)) _inst._orig[st] = st.FadeSpeed;
            st.FadeSpeed = FastFade;
            _inst._until[st] = Time.unscaledTime + HoldSeconds;
        }

        void Update()
        {
            if (_until.Count == 0) return;
            _restore.Clear();
            foreach (var kv in _until) if (Time.unscaledTime >= kv.Value) _restore.Add(kv.Key);
            foreach (var st in _restore)
            {
                if (st != null && _orig.TryGetValue(st, out var f)) st.FadeSpeed = f;
                _orig.Remove(st); _until.Remove(st);
            }
        }
    }
}
