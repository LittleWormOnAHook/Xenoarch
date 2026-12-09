using System.Collections.Generic;
using System.Reflection;
using SpaceGraphicsToolkit.Landscape;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// LOD hold for dig sites (Anthony approved, 9 Dec 2026 5:24 PM). SGT refines the moon's drawn mesh around its <c>Observers</c>
    /// (<see cref="SgtLandscape.Observers"/>; with none it uses Camera.main). The 4:51 PM run seeded a pit from LOD depth 17 (up to 1.4 m
    /// off the true height) while the moon was still refining to depth 19, which left a ~28 cm raised lip, and the mesh coarsens again when
    /// the camera walks away. This adds extra observer transforms at each live, shown pit so the moon stays at full detail there wherever
    /// the camera is, and the site can be seeded from that settled mesh.
    /// <para>Runtime only, on the experimental moon copy; no CW file is edited. The production binder's observer sync
    /// (TonysMoonPlanetForgeBinder.SpaceCameraObserver, which rebuilds the list in its LateUpdate and would wipe extra entries) is disabled
    /// on this landscape while a hold is active; its own Sync() is still called first each frame so the game's observers (space camera,
    /// ship, player camera) stay exactly as it would set them, then the pit observers are appended. With no hold active it is re-enabled
    /// and the list goes back to what it sets (or empty = Camera.main).</para>
    /// </summary>
    public sealed class VoxelPatchMoonLodHold
    {
        readonly SgtLandscape _land;
        MonoBehaviour _sync; MethodInfo _syncMethod; bool _syncSearched, _syncWasEnabled, _active;
        public int AppliedExtra { get; private set; }
        public bool SyncFound => _sync != null;

        public VoxelPatchMoonLodHold(SgtLandscape land) { _land = land; }

        public int MaxDepth => _land != null ? _land.CalculateLodDepth(_land.MinimumTriangleSize) : 0;

        void FindSync()
        {
            _syncSearched = true;
            if (_land == null) return;
            foreach (var mb in _land.GetComponents<MonoBehaviour>())
            {
                if (mb == null || mb.GetType().Name != "SpaceCameraObserver") continue;
                _sync = mb;
                _syncMethod = mb.GetType().GetMethod("Sync", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                break;
            }
        }

        /// <summary>Call once per frame from LateUpdate (before SGT's LateUpdate reads the list). <paramref name="extra"/>: pit observers to hold.</summary>
        public void Apply(List<Transform> extra)
        {
            if (_land == null) return;
            if (!_syncSearched) FindSync();
            var list = _land.Observers;
            if (extra.Count == 0)
            {
                if (_active)
                {
                    _active = false;
                    if (_sync != null) { _sync.enabled = _syncWasEnabled; if (_syncMethod != null) _syncMethod.Invoke(_sync, null); }
                    else list.Clear();
                }
                AppliedExtra = 0;
                return;
            }
            if (!_active)
            {
                _active = true;
                if (_sync != null) { _syncWasEnabled = _sync.enabled; _sync.enabled = false; }
            }
            // The game's own observers first (the first one also drives SGT's spawn anchor), then the pits.
            if (_sync != null && _syncMethod != null) _syncMethod.Invoke(_sync, null);
            else list.Clear();
            for (int i = list.Count - 1; i >= 0; i--) if (list[i] == null || extra.Contains(list[i])) list.RemoveAt(i);
            if (list.Count == 0 && Camera.main != null) list.Add(Camera.main.transform);
            int n = 0;
            foreach (var t in extra) if (t != null) { list.Add(t); n++; }
            AppliedExtra = n;
        }
    }
}
