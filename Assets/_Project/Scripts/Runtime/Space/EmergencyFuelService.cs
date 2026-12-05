using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Shared emergency-fuel entry path (t1112u / Phase 1). Every UI (Inventory, Comms, later shuttle/rover)
    /// must go through <see cref="Request"/> / <see cref="Cancel"/> so payment, units, and pending state stay one copy.
    /// <see cref="Source"/> is only for logging and UI.
    /// </summary>
    public static class EmergencyFuelService
    {
        public enum Source
        {
            Inventory,
            CommsTerminal,
            ShuttleDash,
            RoverMenu,
            Key
        }

        public static bool CanCall(out string reason) => SpaceEmergencyFuel.CanCall(out reason);
        public static bool IsPending => SpaceEmergencyFuel.IsPending;
        public static string TargetLabel => SpaceEmergencyFuel.TargetLabel;
        public static float UnitsToDeliver() => SpaceEmergencyFuel.UnitsToDeliver();
        public static int CostFor(float units) => SpaceEmergencyFuel.CostFor(units);
        public static bool OnSurface => SpaceEmergencyFuel.OnSurface;
        public static string FormatEta(float seconds) => SpaceEmergencyFuel.FormatEta(seconds);
        public static float RemainingSeconds() => SpaceEmergencyFuel.RemainingSeconds();

        /// <summary>Confirm-step copy, same wording as Inventory.</summary>
        public static string ConfirmPrompt()
        {
            float u = SpaceEmergencyFuel.UnitsToDeliver();
            int cost = SpaceEmergencyFuel.CostFor(u);
            if (u < 1f) return "Call emergency fuel delivery?";
            if (SpaceEmergencyFuel.OnSurface)
                return $"Drop a fuel crate nearby ({Mathf.CeilToInt(u / 25f - 0.001f)} Fuel Cells, {cost} cr, double the station rate)?";
            return $"Send the fuel ship to the {SpaceEmergencyFuel.TargetLabel} ({u:0} u, {cost} cr, double the station rate)?";
        }

        public static bool Request(Source source, out string message)
        {
            bool ok = SpaceEmergencyFuel.TryCall(out message);
            Debug.Log(ok
                ? $"[Xenoarch] Emergency fuel requested from {source}: {message}"
                : $"[Xenoarch] Emergency fuel request from {source} failed: {message}");
            return ok;
        }

        public static bool Cancel(out string message)
        {
            bool ok = SpaceEmergencyFuel.TryCancel(out message);
            if (ok) Debug.Log($"[Xenoarch] Emergency fuel delivery cancelled: {message}");
            return ok;
        }
    }
}
