using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.UI;
using UnityEngine;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Up / Down Console: a tap of E (with a hand reach) toggles the shuttle bay lift.
    /// When a <see cref="ShipConsole"/> is on the same object, hold E for 0.4 s opens the Systems pop-up instead.
    /// </summary>
    public sealed class ShuttleLiftConsole : MonoBehaviour, ITapHoldInteractable
    {
        public const float PopupHoldDuration = 0.4f;

        public ShuttleLift lift;
        public Transform InteractionTransform => transform;
        public string HoldHint => "Hold E  Systems";

        void Awake() { if (lift == null) lift = FindAnyObjectByType<ShuttleLift>(); }

        ShipConsole Console => GetComponent<ShipConsole>();
        bool HasPopup => Console != null;

        public float GetPriority(in InteractionContext c) => lift != null && !lift.Moving ? 1f : -1f;

        public string GetPrompt(in InteractionContext c)
        {
            if (lift == null) return "Lift console (no platform)";
            return lift.Current == ShuttleLift.State.Up ? "Lower shuttle platform" : lift.IsDown ? "Raise shuttle platform" : "Platform moving";
        }

        public float GetHoldDuration(in InteractionContext c) => HasPopup ? PopupHoldDuration : 0f;

        /// <summary>Hold completed: open the Systems pop-up, do not run the lift.</summary>
        public bool TryInteract(in InteractionContext c)
        {
            var sc = Console;
            if (sc == null) return RunLift(c);
            sc.OpenPopup();
            return true;
        }

        /// <summary>Released before the hold completed: run the lift.</summary>
        public bool TryTap(in InteractionContext c) => RunLift(c);

        bool RunLift(in InteractionContext c)
        {
            if (lift == null || lift.Moving) return false;
            var arms = c.Rig != null ? c.Rig.Root.GetComponentInChildren<FirstPersonArms>() : null;
            var b = GetComponentInChildren<Renderer>();
            var target = b != null ? b.bounds.center + Vector3.up * b.bounds.extents.y * 0.6f : transform.position + Vector3.up;
            System.Action go = lift.Toggle;
            if (arms != null) arms.Reach(target, go); else go();
            return true;
        }
    }
}
