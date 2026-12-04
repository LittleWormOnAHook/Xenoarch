using DMI.Xenoarch.UI;
using UnityEngine;

namespace DMI.Xenoarch.Vehicles
{
    /// <summary>
    /// Read-only telemetry for <see cref="RoverDisplays"/> (the four console screens). Kept in its own partial so the
    /// drive code is untouched; nothing here changes rover behaviour.
    /// </summary>
    public sealed partial class RoverVehicle
    {
        /// <summary>Console is lit: the driver is seated and the rover is powered up (screens live).</summary>
        public bool ConsolePowered => Live && _powered;

        /// <summary>Seated and driving (not boarding / exiting).</summary>
        public bool IsDriving => Live && _state == State.Driving;

        /// <summary>Heading in degrees clockwise from world north (+Z), 0..360, from the rig forward.</summary>
        public float HeadingDeg => LookYaw;

        /// <summary>Smoothed throttle magnitude 0..1 (the value that drives the wheels).</summary>
        public float Throttle01 => Mathf.Clamp01(Mathf.Abs(_throttleSmooth));

        /// <summary>Nose pitch (+ = nose up) and roll (+ = right side up) of the rig, in degrees.</summary>
        public void GetAttitude(out float pitchDeg, out float rollDeg)
        {
            var t = rig != null ? rig : transform;
            pitchDeg = Mathf.Asin(Mathf.Clamp(t.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
            rollDeg = Mathf.Asin(Mathf.Clamp(t.right.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        /// <summary>True while the seated driver may give input (not boarding, not in a menu or on the free cursor).</summary>
        public bool DriverInputOpen =>
            IsDriving && _powered && _player != null && _player.InputEnabled
            && !UIState.BlocksGameplay && !UIState.ConsoleCursor
            && Time.unscaledTime - _seatedAt > 0.6f;
    }
}
