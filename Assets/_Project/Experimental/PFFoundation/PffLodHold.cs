// PFFoundation Phase 3 C37 (2026-12-15, worktree only): LOD hold at designated / committed sites, reusing the original hybrid's
// VoxelPatchMoonLodHold (Anthony approved 9 Dec 2026): SGT refines its drawn mesh around its Observers, so an extra observer at eye height
// over each live site's hole centre keeps the native ground around the hole edge at near-full detail wherever the camera is. Measured
// (C35, Alythar S003): with the camera at the site the drawn rim is depth 40-43 and lies on the voxel ground within 0.006 m mean
// (0.078 max); with the camera elsewhere it fell to depth 37-38 (0.023 mean, 0.134 max), which is the visible perimeter step.
// The voxel ground keeps the height function (no regeneration, deterministic for saved edits). No CW file is edited.
using System.Collections.Generic;
using DMI.Xenoarch.Experimental.VoxelPatch.Moon;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [DefaultExecutionOrder(-300)]
    public sealed class PffLodHold : MonoBehaviour
    {
        public PffSiteManager M; public float holdKm = 6f, eye = 1.7f;
        public static int Held; public static string Status = "off";
        VoxelPatchMoonLodHold _hold; readonly List<Transform> _extra = new List<Transform>();
        readonly Dictionary<PffSiteManager.Site, Transform> _obs = new Dictionary<PffSiteManager.Site, Transform>();
        readonly List<PffSiteManager.Site> _drop = new List<PffSiteManager.Site>();

        void LateUpdate()
        {
            if (M == null || M.Land == null) return;
            if (_hold == null) _hold = new VoxelPatchMoonLodHold(M.Land);
            _extra.Clear(); var cam = PffNav.Cam;
            Visit(M.Sites, cam); Visit(M.DigSpots, cam);
            _drop.Clear(); foreach (var kv in _obs) if (!_extra.Contains(kv.Value)) _drop.Add(kv.Key);
            foreach (var s in _drop) { if (_obs[s] != null) Destroy(_obs[s].gameObject); _obs.Remove(s); }
            _hold.Apply(_extra); Held = _hold.AppliedExtra;
            Status = "held " + Held + ", observers " + M.Land.Observers.Count + (Camera.main != null && cam != null && Camera.main.transform == cam ? " (main camera = PffNav.Cam)" : " (main camera != PffNav.Cam)") + ", lod max " + _hold.MaxDepth;
        }

        void Visit(List<PffSiteManager.Site> list, Transform cam)
        {
            foreach (var s in list)
            {
                bool want = s.Vox != null && s.Vox.Root != null && s.Cave != null && (s.S == PffSiteManager.St.Active || s.S == PffSiteManager.St.Preparing) && cam != null && (cam.position - s.Vox.Frame.position).sqrMagnitude < holdKm * holdKm * 1e6f;
                if (!want) continue;
                if (!_obs.TryGetValue(s, out var t) || t == null) { t = new GameObject("PFF LOD hold " + s.Def.id) { hideFlags = HideFlags.DontSave }.transform; _obs[s] = t; }
                t.position = s.Vox.Root.TransformPoint(PffSiteManager.HoleCentrePatch(s) + Vector3.up * eye);
                _extra.Add(t);
            }
        }

        void OnDestroy() { if (_hold != null) { _extra.Clear(); _hold.Apply(_extra); } foreach (var kv in _obs) if (kv.Value != null) Destroy(kv.Value.gameObject); _obs.Clear(); }
    }
}
