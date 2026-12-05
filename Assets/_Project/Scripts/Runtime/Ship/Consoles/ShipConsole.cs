using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.UI;
using UnityEngine;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Runtime data for a mothership console pop-up. Not itself an <see cref="IInteractable"/> —
    /// lift consoles keep <see cref="ShuttleLiftConsole"/> as the only interactable on the root;
    /// other stations add <see cref="ShipConsoleUse"/>.
    /// </summary>
    public sealed class ShipConsole : MonoBehaviour
    {
        public ConsoleKind kind;
        public string panelId = "console";
        public string title = "Console";
        public ShuttleLift lift;
        public bool port;

        public void OpenPopup() => ConsolePopup.Show(this);
    }

    /// <summary>Look-at + E opener for non-lift consoles (Comms, bridge stations).</summary>
    public sealed class ShipConsoleUse : MonoBehaviour, IInteractable
    {
        public ShipConsole console;
        public Transform InteractionTransform => transform;
        public float MaxInteractDistance => 2f;

        public float GetPriority(in InteractionContext c)
        {
            if (console == null) return -1f;
            if (ConsolePopup.IsShowing(console)) return -1f;
            return 1f;
        }

        public string GetPrompt(in InteractionContext c)
        {
            if (console == null) return "Use console";
            return console.kind switch
            {
                ConsoleKind.Comms => "Use Comms",
                ConsoleKind.BridgeStation => "Use Bridge Station",
                ConsoleKind.LiftSystems => "Use Systems",
                ConsoleKind.SystemsOverview => "Use Systems",
                _ => $"Use {console.title}"
            };
        }

        public float GetHoldDuration(in InteractionContext c) => 0f;

        public bool TryInteract(in InteractionContext c)
        {
            if (console == null) return false;
            console.OpenPopup();
            return true;
        }
    }
}
