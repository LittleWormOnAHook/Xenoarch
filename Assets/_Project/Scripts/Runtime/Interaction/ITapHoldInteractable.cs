namespace DMI.Xenoarch.Interaction
{
    /// <summary>
    /// Interactable that distinguishes a short tap from a completed hold.
    /// <see cref="IInteractable.TryInteract"/> runs when the hold duration completes;
    /// <see cref="TryTap"/> runs if Interact is released before then.
    /// </summary>
    public interface ITapHoldInteractable : IInteractable
    {
        bool TryTap(in InteractionContext context);
        /// <summary>Second-line HUD hint while this device is targeted (e.g. "Hold E  Systems").</summary>
        string HoldHint => "Hold E  Systems";
    }
}
