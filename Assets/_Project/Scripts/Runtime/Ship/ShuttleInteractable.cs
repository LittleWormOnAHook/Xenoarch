using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Interaction;
using UnityEngine;

namespace DMI.Xenoarch.Ship
{
    /// <summary>The landed shuttle on a planet: hold E to fly back up (fade to black, arrive at the ship's airlock bay).</summary>
    public sealed class ShuttleInteractable : MonoBehaviour, IInteractable
    {
        public string prompt = "Board shuttle: return to ship";
        public Transform InteractionTransform => transform;
        public float GetPriority(in InteractionContext c) => 1f;
        public string GetPrompt(in InteractionContext c) => Seamless ? "Send the shuttle back to orbit" : prompt;
        public float GetHoldDuration(in InteractionContext c) => 0.5f;
        public bool TryInteract(in InteractionContext c)
        {
            // t847u: on a seamless landing the ship is right here (no scene to return to): the called shuttle just leaves.
            if (Seamless) { Exploration.ShuttleDirector.Instance.DismissSeamless(); return true; }
            return ShipTravel.ReturnToShip();
        }

        bool Seamless => SpaceFlight.SeamlessSurface.Landed && Exploration.ShuttleDirector.Instance != null
            && Exploration.ShuttleDirector.Instance.IsSeamlessShuttle(gameObject);
    }
}
