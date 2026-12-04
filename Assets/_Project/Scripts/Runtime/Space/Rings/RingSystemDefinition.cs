using System;
using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Data for one planetary ring system (any ringed planet): radial bands (opacity + colour), tilt, lighting tuning and
    /// the streamed debris field. Author an asset at <c>Resources/Rings/&lt;bodyId&gt;</c> (e.g. <c>Rings/body.sol.uranus</c>)
    /// to give another planet rings; Saturn has a built-in default (<see cref="Saturn"/>). Radii are in planet radii, so the
    /// same asset scales with <c>planetScale</c>. <see cref="PlanetRingBuilder"/> turns it into a mesh, a profile texture,
    /// a planet-shadow shell and a <see cref="PlanetRingDebris"/> streamer.
    /// </summary>
    [CreateAssetMenu(menuName = "Xenoarch/Galaxy/Ring System", fileName = "Ring_")]
    public sealed class RingSystemDefinition : ScriptableObject
    {
        [Serializable]
        public struct Band
        {
            public string name;
            [Tooltip("Inner / outer edge in planet radii.")] public float startRadii, endRadii;
            [Range(0f, 1f)] public float opacity;
            public Color color;
            [Tooltip("Edge feather in planet radii (soft edges).")] public float feather;
        }

        [Header("Geometry")]
        [Min(1.01f)] public float innerRadii = 1.24f;
        [Min(1.02f)] public float outerRadii = 2.43f;
        [Tooltip("Ring plane tilt (deg) about the body's Z axis, i.e. the planet's equator. Ignored when the body has an orbit view and useOrbitViewTilt is set.")]
        public float tiltDeg = 26.7f;
        public bool useOrbitViewTilt = true;
        [Range(128, 2048)] public int profileResolution = 1024;
        [Tooltip("Bands are applied in order; later bands override earlier ones (so gaps are just low-opacity bands).")]
        public List<Band> bands = new List<Band>();
        [Range(0f, 0.6f)] public float ringletNoise = 0.28f;
        public int seed = 94756;

        [Header("Lighting")]
        [Range(0f, 4f)] public float exposure = 1.35f;
        [Tooltip("Share of sunlight seen through the rings from the unlit side.")] [Range(0f, 2f)] public float transmitted = 0.55f;
        [Tooltip("Forward-scatter glow when the rings are backlit.")] [Range(0f, 2f)] public float forwardScatter = 0.9f;
        [Range(0f, 0.95f)] public float scatterG = 0.62f;
        [Range(0f, 0.1f)] public float ambient = 0.012f;
        [Tooltip("Planet shadow penumbra width (planet radii).")] [Range(0.001f, 0.1f)] public float shadowSoftness = 0.02f;
        [Tooltip("How dark the ring shadow on the planet is (0 = none).")] [Range(0f, 1f)] public float ringShadowOnPlanet = 0.8f;

        [Header("Debris (visual only, streamed around the ship, GPU instanced)")]
        public bool debris = true;
        [Tooltip("Visible radius around the ship (m, space-scene metres as seen by the ship).")] [Min(100f)] public float debrisRangeM = 1100f;
        [Tooltip("Spacing of the placement lattice (m).")] [Min(5f)] public float debrisCellM = 40f;
        [Tooltip("Ring thickness the rocks fill (m).")] [Min(1f)] public float debrisThicknessM = 120f;
        [Min(0.1f)] public float debrisMinSizeM = 0.8f;
        [Min(0.2f)] public float debrisMaxSizeM = 26f;
        [Tooltip("Rocks inside this radius of the ship shrink away so none clip through the hull (m).")] [Min(0f)] public float debrisClearM = 35f;
        [Range(0f, 1f)] public float debrisOccupancy = 0.85f;
        [Range(0f, 1f)] public float iceFraction = 0.6f;
        public Color rockColor = new Color(0.30f, 0.26f, 0.22f, 1f);
        public Color iceColor = new Color(0.82f, 0.88f, 0.95f, 1f);

        // ------------------------------------------------------------------ lookup

        static RingSystemDefinition _saturn;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => _saturn = null;

        /// <summary>Authored ring asset (Resources/Rings/&lt;bodyId&gt;) else the built-in default for known ringed bodies, else null.</summary>
        public static RingSystemDefinition Resolve(CelestialBodyDefinition body)
        {
            if (body == null || string.IsNullOrEmpty(body.Id)) return null;
            var authored = Resources.Load<RingSystemDefinition>("Rings/" + body.Id);
            if (authored != null) return authored;
            if (body.Id.EndsWith(".saturn", StringComparison.OrdinalIgnoreCase)) return Saturn();
            return null;
        }

        /// <summary>Saturn's A, B and C rings with the Cassini division, Encke gap and F ring (radii from real ring edges / 58,232 km).</summary>
        public static RingSystemDefinition Saturn()
        {
            if (_saturn != null) return _saturn;
            var d = CreateInstance<RingSystemDefinition>();
            d.name = "Ring_Saturn (built-in)";
            d.hideFlags = HideFlags.HideAndDontSave;
            d.innerRadii = 1.24f; d.outerRadii = 2.43f; d.tiltDeg = 26.7f; d.seed = 94756;
            Band B(string n, float a, float b, float op, float r, float g, float bl, float f = 0.006f) =>
                new Band { name = n, startRadii = a, endRadii = b, opacity = op, color = new Color(r, g, bl, 1f), feather = f };
            d.bands = new List<Band>
            {
                B("D/C ring inner",   1.24f, 1.28f, 0.05f, 0.30f, 0.27f, 0.24f, 0.02f),
                B("C ring",           1.28f, 1.58f, 0.24f, 0.46f, 0.40f, 0.34f, 0.02f),
                B("B ring inner",     1.58f, 1.68f, 0.62f, 0.78f, 0.68f, 0.52f, 0.02f),
                B("B ring core",      1.68f, 1.95f, 0.96f, 0.93f, 0.83f, 0.65f, 0.015f),
                B("B ring outer",     1.95f, 2.019f, 0.82f, 0.88f, 0.78f, 0.62f, 0.01f),
                B("Cassini division", 2.019f, 2.098f, 0.07f, 0.40f, 0.36f, 0.31f, 0.004f),
                B("A ring",           2.098f, 2.349f, 0.62f, 0.80f, 0.72f, 0.60f, 0.004f),
                B("Encke gap",        2.286f, 2.296f, 0.02f, 0.40f, 0.36f, 0.31f, 0.0015f),
                B("Keeler gap",       2.335f, 2.342f, 0.04f, 0.40f, 0.36f, 0.31f, 0.001f),
                B("F ring",           2.402f, 2.414f, 0.28f, 0.72f, 0.66f, 0.56f, 0.003f),
            };
            _saturn = d;
            return d;
        }
    }
}