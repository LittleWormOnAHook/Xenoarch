using System;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// F1 floating origin for the Space_System scene. Every space position is kept in double precision (system-local
    /// metres, <see cref="SpaceVector3d"/>); Unity transforms only ever hold (position − Origin) as floats. When the focus
    /// (the ship) drifts more than <c>scale.originShiftDistance</c> from the origin, the origin jumps to the focus, so
    /// everything near the ship stays within a few km of (0,0,0) and never jitters. Anchors re-place themselves every
    /// frame from their doubles; <see cref="Shifted"/> lets later systems (rigidbodies, particles, trails) follow.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class SpaceFloatingOrigin : MonoBehaviour
    {
        public static SpaceFloatingOrigin Instance { get; private set; }

        /// <summary>System-space position that maps to Unity (0,0,0).</summary>
        public SpaceVector3d Origin { get; private set; }
        /// <summary>The ship (camera focus) in system space.</summary>
        public SpaceVector3d Focus { get; set; }
        public Quaternion FocusRotation { get; set; } = Quaternion.identity;
        public int ShiftCount { get; private set; }
        /// <summary>World-space delta applied to everything on a shift (new world = old world + delta).</summary>
        public event Action<Vector3> Shifted;

        void Awake() { Instance = this; }
        void OnDestroy() { if (Instance == this) Instance = null; }

        public Vector3 ToWorld(SpaceVector3d p) => (p - Origin).ToVector3();
        public SpaceVector3d ToSpace(Vector3 world) => Origin + SpaceVector3d.From(world);
        public Vector3 FocusWorld => ToWorld(Focus);

        /// <summary>Puts the origin on the focus immediately (used after a rebuild or a teleport).</summary>
        public void ResetTo(SpaceVector3d focus)
        {
            Focus = focus;
            var delta = (Origin - focus).ToVector3();
            Origin = focus;
            Shifted?.Invoke(delta);
        }

        void LateUpdate()
        {
            var s = SpaceFlightSettings.Active;
            if (!SpaceFlightMath.NeedsOriginShift(Focus, Origin, s.scale.EffectiveOriginShiftMeters)) return;
            var delta = (Origin - Focus).ToVector3();
            Origin = Focus;
            ShiftCount++;
            Shifted?.Invoke(delta);
            if (s.general.verboseLog) Debug.Log($"[Space] Floating origin shift #{ShiftCount}: origin now {Origin} (delta {delta.magnitude:0} m)");
        }
    }

    /// <summary>
    /// Anything placed in the space scene by a double-precision position: bodies, stations, asteroid fields. Each frame
    /// it re-places itself relative to the floating origin, and beyond <c>scale.impostorDistance</c> from the ship it
    /// becomes a scaled impostor (same direction and apparent size, see <see cref="SpaceFlightMath.ImpostorPlacement"/>).
    /// </summary>
    [DefaultExecutionOrder(100)]
    public sealed class SpaceAnchor : MonoBehaviour
    {
        public enum Kind { Star, Body, Station, AsteroidField, LandableAsteroid, Other }
        public string id;
        public string displayName;
        public Kind kind = Kind.Other;
        public SpaceVector3d position;
        [Tooltip("Visual radius (m) at scale 1, for targeting / drop radius later.")] public float radius;
        [Tooltip("Local scale at true distance.")] public float baseScale = 1f;
        public bool impostor = true;
        /// <summary>Current impostor factor (1 = true distance).</summary>
        public float ImpostorFactor { get; private set; } = 1f;

        void LateUpdate() => Place();

        public void Place()
        {
            var o = SpaceFloatingOrigin.Instance;
            if (o == null) return;
            var s = SpaceFlightSettings.Active;
            var rel = position - o.Focus;
            SpaceFlightMath.ImpostorPlacement(rel, impostor ? s.scale.impostorDistance : double.MaxValue, out var off, out var k);
            var ftl = DMI.Xenoarch.Ship.ShipFtlSequence.Active;
            if (ftl != null && ftl.Running && (ftl.CurrentPhase == DMI.Xenoarch.Ship.ShipFtlSequence.Phase.Jump || ftl.CurrentPhase == DMI.Xenoarch.Ship.ShipFtlSequence.Phase.Drop))
                off += ftl.DepartureVisualOffset;
            transform.position = o.FocusWorld + off;
            transform.localScale = Vector3.one * (baseScale * k);
            ImpostorFactor = k;
        }
    }
}
