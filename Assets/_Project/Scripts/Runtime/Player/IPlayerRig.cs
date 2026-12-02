using UnityEngine;

namespace DMI.Xenoarch.Player
{
    /// <summary>
    /// The only thing Xenoarch gameplay systems know about the player controller.
    /// Vendor first-person controller (pending, chosen by Anthony): add a small MonoBehaviour adapter on the vendor
    /// player prefab that implements this interface and forwards to the vendor API. Interaction, inventory, save and
    /// scene management never reference the vendor package directly.
    /// </summary>
    public interface IPlayerRig
    {
        /// <summary>Root transform that moves with the player (position/yaw are saved from here).</summary>
        Transform Root { get; }
        /// <summary>First-person view camera (interaction ray, UI anchoring).</summary>
        Camera ViewCamera { get; }
        bool InputEnabled { get; }
        /// <summary>Freeze/unfreeze movement + look (menus, terminals, scene transitions).</summary>
        void SetInputEnabled(bool enabled);
        /// <summary>Hard-move the player (spawn, load). Must reset controller velocity/grounding state.</summary>
        void Teleport(Vector3 position, Quaternion rotation);
    }

    /// <summary>Optional: a rig that can sit (cockpit chairs). Saves use <see cref="SeatExitPosition"/> while seated.</summary>
    public interface IPlayerSeat
    {
        bool Seated { get; }
        /// <summary>Where the player stands when getting up (also the saved position while seated).</summary>
        Vector3 SeatExitPosition { get; }
    }

    public static class PlayerRigLocator
    {
        // The scene-wide MonoBehaviour scan used to run on every call (MinimapHud every 0.15 s, DigSiteFlags every 0.25 s, ...).
        // The found rig is cached and only re-resolved when it is gone (destroyed / inactive / disabled).
        static MonoBehaviour s_cached;
        static IPlayerRig s_cachedRig;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetCache() { s_cached = null; s_cachedRig = null; }

        /// <summary>Finds the first active IPlayerRig in the loaded scenes (one player per scene by design). Cached while the rig stays active.</summary>
        public static IPlayerRig Find()
        {
            if (s_cached != null && s_cached.isActiveAndEnabled) return s_cachedRig;
            s_cached = null; s_cachedRig = null;
            foreach (var mb in Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude))
                if (mb is IPlayerRig rig && mb.isActiveAndEnabled) { s_cached = mb; s_cachedRig = rig; return rig; }
            return null;
        }
    }
}
