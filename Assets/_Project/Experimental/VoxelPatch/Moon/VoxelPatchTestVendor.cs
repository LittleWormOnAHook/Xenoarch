using DMI.Xenoarch.Core;
using DMI.Xenoarch.Economy;
using DMI.Xenoarch.Player;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// Test moon vendor (10 Dec 2026, Anthony: "add a vendor outside the ship"). Test mode only (saves suppressed).
    /// Reuses the game's vendor system: the same placeholder pillar the TradeHub_Sol anchors and SpaceStationVisit vendors use
    /// (0.6 x 2 x 0.3 cube) with a <see cref="VendorTerminal"/> bound to the existing Equipment Supplier definition.
    /// Placed by the landed test ship's ramp (<see cref="VoxelPatchTestShip"/>), or a few metres in front of the player if the ship
    /// could not be placed. Runtime only, no scene edits.
    /// </summary>
    public static class VoxelPatchTestVendor
    {
        public const string VendorId = "vendor.sol.equipment_supplier";
        const float Distance = 5f, Side = 2.5f;
        static bool _spawned;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _spawned = false; }

        /// <summary>Fallback: in front of and to the right of the player.</summary>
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
            Vector3 pos = want;
            if (!Ground(want, up, player, out pos)) pos = want - up * 0.9f;
            SpawnAt(pos, player.position, up);
        }

        /// <summary>Spawns the vendor pillar standing on <paramref name="ground"/>, facing <paramref name="faceToward"/>.</summary>
        public static GameObject SpawnAt(Vector3 ground, Vector3 faceToward, Vector3 up)
        {
            if (_spawned) return null;
            _spawned = true;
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
            Vector3 face = Vector3.ProjectOnPlane(faceToward - ground, up);
            if (face.sqrMagnitude < 1e-4f) face = Vector3.ProjectOnPlane(Vector3.forward, up);
            go.transform.SetPositionAndRotation(ground + up * 1f, Quaternion.LookRotation(face.normalized, up));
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
            Debug.Log($"[VoxelPatch TestVendor] spawned '{go.name}' at {go.transform.position}.");
            return go;
        }

        static bool Ground(Vector3 at, Vector3 up, Transform ignore, out Vector3 pos)
        {
            pos = at; bool hit = false; float best = float.MaxValue;
            foreach (var h in Physics.RaycastAll(at + up * 20f, -up, 60f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (h.collider == null || (ignore != null && h.collider.transform.IsChildOf(ignore))) continue;
                float d = Mathf.Abs(Vector3.Dot(h.point - at, up));
                if (d < best) { best = d; pos = h.point; hit = true; }
            }
            return hit;
        }
    }
}