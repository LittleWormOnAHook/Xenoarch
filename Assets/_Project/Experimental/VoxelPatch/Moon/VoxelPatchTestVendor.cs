using DMI.Xenoarch.Core;
using DMI.Xenoarch.Economy;
using DMI.Xenoarch.Player;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// Test moon vendor (10 Dec 2026, Anthony: "add a vendor outside the ship"). Test mode only (TEST: MOON DIG, saves suppressed).
    /// Reuses the game's vendor system: the same placeholder pillar the TradeHub_Sol anchors and SpaceStationVisit vendors use
    /// (0.6 x 2 x 0.3 cube) with a <see cref="VendorTerminal"/> bound to the existing Equipment Supplier definition.
    /// Placed a few metres in front of the player on the ground (snapped by raycast), facing him. Runtime only, no scene edits.
    /// </summary>
    public static class VoxelPatchTestVendor
    {
        public const string VendorId = "vendor.sol.equipment_supplier";
        const float Distance = 5f, Side = 2.5f;
        static bool _spawned;

        public static void TrySpawn()
        {
            if (_spawned) return;
            if (!XenoarchRuntime.SuppressSaves) { _spawned = true; return; }
            var rig = PlayerRigLocator.Find();
            if (rig == null || rig.Root == null) return;
            var player = rig.Root;
            Vector3 up = player.up;
            Vector3 fwd = Vector3.ProjectOnPlane(player.forward, up).normalized;
            if (fwd.sqrMagnitude < 0.5f) fwd = Vector3.ProjectOnPlane(player.right, up).normalized;
            Vector3 right = Vector3.Cross(up, fwd);
            Vector3 want = player.position + fwd * Distance + right * Side;

            Vector3 pos = want; bool hitGround = false;
            var hits = Physics.RaycastAll(want + up * 20f, -up, 60f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            foreach (var h in hits)
            {
                if (h.collider == null || h.collider.transform.IsChildOf(player)) continue;
                float d = Mathf.Abs(Vector3.Dot(h.point - player.position, up));
                if (d < best) { best = d; pos = h.point; hitGround = true; }
            }
            if (!hitGround) pos = want - up * 0.9f;

            VendorDefinition def = null, any = null;
            foreach (var v in VendorDefinition.All())
            {
                if (v == null) continue;
                any ??= v;
                if (v.Id == VendorId) { def = v; break; }
            }
            def ??= any;

            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "Test Moon Vendor (" + (def != null ? def.displayName : "vendor") + ")";
            go.transform.SetPositionAndRotation(pos + up * 1f, Quaternion.LookRotation(-fwd, up));
            go.transform.localScale = new Vector3(0.6f, 2f, 0.3f);
            var r = go.GetComponent<Renderer>();
            if (r != null)
            {
                var c = new Color(0.42f, 0.5f, 0.58f);
                var mpb = new MaterialPropertyBlock(); mpb.SetColor("_BaseColor", c); mpb.SetColor("_Color", c);
                r.SetPropertyBlock(mpb);
            }
            var term = go.AddComponent<VendorTerminal>();
            term.vendor = def; term.terminalName = def != null ? def.displayName : "Vendor";
            _spawned = true;
            Debug.Log($"[VoxelPatch TestVendor] spawned '{go.name}' at {go.transform.position} (ground hit: {hitGround}), {Distance} m ahead of the player.");
        }
    }
}