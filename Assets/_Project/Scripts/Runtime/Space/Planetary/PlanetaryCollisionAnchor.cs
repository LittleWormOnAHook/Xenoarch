using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.Planetary
{
    /// <summary>
    /// Put on anything that needs ground under it on a planet (rover, deployed equipment). While enabled it gets its own
    /// rolling patch on every <see cref="PlanetaryLocalCollider"/> it is low enough over (altitude gating is per planet).
    /// Set <see cref="pinned"/> for things that do not move, so their patch stays put when the player walks away.
    /// </summary>
    public sealed class PlanetaryCollisionAnchor : MonoBehaviour
    {
        [Tooltip("Static object (equipment, dig site): keep one fixed patch here instead of a rolling one.")]
        public bool pinned;

        static readonly List<PlanetaryCollisionAnchor> s_all = new List<PlanetaryCollisionAnchor>();
        public static IReadOnlyList<PlanetaryCollisionAnchor> All => s_all;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_all.Clear();

        void OnEnable() { if (!s_all.Contains(this)) s_all.Add(this); Sync(); }

        void OnDisable()
        {
            s_all.Remove(this);
            var planets = PlanetaryLocalCollider.All;
            for (int i = 0; i < planets.Count; i++) if (planets[i] != null) planets[i].RemoveAnchor(this);
        }

        void LateUpdate()
        {
            if (pinned) return;
            Sync();
        }

        void Sync()
        {
            var planets = PlanetaryLocalCollider.All;
            for (int i = 0; i < planets.Count; i++)
            {
                var p = planets[i];
                if (p == null || !p.Ready) continue;
                if (pinned) p.SetPinned(this, transform.position);
                else if (!p.HasAnchor(this)) p.SetAnchor(this, transform);
            }
        }
    }
}
