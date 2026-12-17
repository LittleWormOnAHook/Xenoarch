using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Planetary;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// t847u: one shared answer to "is the player on a seamless planetary surface?" for systems that used to key off the
    /// scene name (helmet HUD, rover, emergency shuttle). A seamless landing keeps the player in the ship scene
    /// (Ship_Starter), so the scene name alone says "aboard". Each seamless body registers an <see cref="IProvider"/>
    /// (Tony's Moon today: <see cref="TonysMoonSurfaceProvider"/>); future SGT planets plug in the same way, and the
    /// consumers below never name a specific body.
    /// </summary>
    public static class SeamlessSurface
    {
        public interface IProvider
        {
            /// <summary>The ship is down on this body (landed frame or legacy visit alive). Surface objects may exist.</summary>
            bool Landed { get; }
            /// <summary>The surface collision patches are in the player's physics scene right now (false e.g. while the
            /// helm view is in 3P and the moon is handed back to the space view).</summary>
            bool GroundReady { get; }
            /// <summary>The player is off the ship: on foot or in a surface vehicle.</summary>
            bool PlayerOutside { get; }
            CelestialBodyDefinition Body { get; }
            /// <summary>Local up (away from the body centre) in the player's world.</summary>
            Vector3 UpWorld { get; }
            PlanetaryLocalCollider Collider { get; }
        }

        static readonly List<IProvider> s_providers = new List<IProvider>(2);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_providers.Clear();

        public static void Register(IProvider p) { if (p != null && !s_providers.Contains(p)) s_providers.Add(p); }
        public static void Unregister(IProvider p) => s_providers.Remove(p);

        /// <summary>The provider whose ship is landed, or null.</summary>
        public static IProvider Active
        {
            get
            {
                for (int i = 0; i < s_providers.Count; i++) if (s_providers[i].Landed) return s_providers[i];
                return null;
            }
        }

        public static bool Landed => Active != null;
        public static bool GroundReady { get { var a = Active; return a != null && a.GroundReady && a.Collider != null && a.Collider.Ready; } }
        public static bool PlayerOutside { get { var a = Active; return a != null && a.PlayerOutside; } }
        public static CelestialBodyDefinition Body => Active?.Body;
        public static Vector3 Up { get { var a = Active; return a != null ? a.UpWorld : Vector3.up; } }

        /// <summary>Radial up at a world position, including away from the original landing point.</summary>
        public static Vector3 UpAt(Vector3 world)
        {
            var a = Active;
            var frame = a != null && a.Collider != null ? a.Collider.Frame : null;
            if (frame != null)
            {
                var radial = world - frame.position;
                if (radial.sqrMagnitude > 1f) return radial.normalized;
            }
            return a != null ? a.UpWorld : Vector3.up;
        }

        /// <summary>Ray along local down against this body's collision patches only (no scene colliders).</summary>
        public static bool TryGround(Vector3 world, float above, float range, out RaycastHit hit)
        {
            hit = default;
            var a = Active;
            var c = a != null ? a.Collider : null;
            if (c == null || !c.Ready || !a.GroundReady) return false;
            var up = UpAt(world);
            return c.RaycastPatches(new Ray(world + up * above, -up), range, out hit);
        }

        /// <summary>True for this body's collision patch colliders (so obstacle tests can ignore the ground itself).</summary>
        public static bool IsGround(Collider col)
        {
            var c = Active?.Collider;
            return c != null && c.IsPatchCollider(col);
        }

        /// <summary>Cook a patch under a point now if none covers it (spawning something onto the surface).</summary>
        public static bool EnsureGround(Vector3 world, object key)
        {
            var a = Active;
            if (a == null || a.Collider == null || !a.GroundReady) return false;
            bool ok = a.Collider.EnsureGroundNow(world, key);
            Physics.SyncTransforms();
            return ok;
        }

        /// <summary>Give a surface object (rover, deployed equipment) its own rolling collision patch.
        /// t861u: always (re)binds the transform. <see cref="EnsureGround"/> with the same key creates a PINNED stream when it
        /// has to cook a patch (drop point off every active patch); the old "only if no stream" test then never attached the
        /// object, so its patch stayed at the drop point while it drove away. SetAnchor is idempotent (no allocation).</summary>
        public static void Track(object key, Transform t)
        {
            var c = Active?.Collider;
            if (c != null && t != null) c.SetAnchor(key, t);
        }

        /// <summary>Ask the body's collider for a top-priority (non-blocking) patch on an anchored key.</summary>
        public static void RequestCoverage(object key) => Active?.Collider?.RequestCoverage(key);

        public static void Untrack(object key)
        {
            for (int i = 0; i < s_providers.Count; i++) s_providers[i].Collider?.RemoveAnchor(key);
        }
    }

    /// <summary>Tony's Moon as a seamless surface: landed frame (ramp) or the legacy airlock visit.</summary>
    public sealed class TonysMoonSurfaceProvider : SeamlessSurface.IProvider
    {
        static TonysMoonSurfaceProvider s_instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void RegisterSelf()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (s_instance == null) s_instance = new TonysMoonSurfaceProvider();
            SeamlessSurface.Register(s_instance);
        }

        public bool Landed => TonysMoonLanding.AnyTouchedDown && (TonysMoonLandedFrame.IsActive || TonysMoonVisit.IsActive);
        public bool GroundReady => TonysMoonLandedFrame.IsAttached || TonysMoonVisit.IsActive;
        public bool PlayerOutside => TonysMoonLanding.IsOnSurface;
        public Vector3 UpWorld => TonysMoonLandedFrame.IsActive ? TonysMoonLandedFrame.UpWorld : Vector3.up;
        public PlanetaryLocalCollider Collider => TonysMoonPlanetForgeHook.LocalCollider;

        CelestialBodyDefinition _body;
        public CelestialBodyDefinition Body
        {
            get
            {
                var id = TonysMoonApproach.ActiveBodyId;
                if (_body == null || _body.Id != id) _body = XenoarchRuntime.Session?.Exploration?.Galaxy?.FindBody(id);
                return _body;
            }
        }
    }
}
