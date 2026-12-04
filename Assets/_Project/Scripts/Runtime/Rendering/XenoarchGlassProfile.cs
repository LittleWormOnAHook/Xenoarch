using UnityEngine;

namespace DMI.Xenoarch.Rendering
{
    /// <summary>
    /// Settings asset for Plexstone Glass FX (edited in Xenoarch Studio). When assigned on <see cref="XenoarchGlassFX"/>,
    /// these values drive the component in Play mode; Edit mode keeps using the component's own fields, so nothing in
    /// the scene or prefab is rewritten. Create it from the component (Studio: "Create Glass Profile") so it starts
    /// with the current hand-tuned values.
    /// </summary>
    [CreateAssetMenu(menuName = "Xenoarch/Plexstone Glass Profile", fileName = "XenoarchGlassProfile")]
    public sealed class XenoarchGlassProfile : ScriptableObject
    {
        [Header("Master")]
        [Range(0f, 1f)] public float effectsIntensity = 1f;

        [Header("Climate")]
        public bool autoFromBody = true;
        [Min(0.1f)] public float fadeInSeconds = 6f;
        [Min(0.1f)] public float fadeOutSeconds = 10f;
        public Vector2 coldRangeC = new Vector2(5f, -70f);
        [Min(100f)] public float airlessColdReachMeters = 20000f;
        [Min(1f)] public float airflowFullSpeed = 150f;

        [Header("Impact cracks")]
        public GlassCrackSettings cracks = new GlassCrackSettings();

        [Header("Flight wiring")]
        public GlassFlightSettings flight = new GlassFlightSettings();

        [Header("Inner pane")]
        [Range(0f, 1f)] public float innerFrost = 0.5f;

        [Header("Flow")]
        public XenoarchGlassFX.GravitySource gravitySource = XenoarchGlassFX.GravitySource.World;

        [Header("Live reflections")]
        public GlassLiveReflectionSettings liveReflection = new GlassLiveReflectionSettings();
        [Min(5f)] public float outsideDistanceInShipScene = 40f;

        [Header("Cabin condensation")]
        public bool moistureFromTemperature;
        public float cabinTemperatureC = 21f;
        [Range(0f, 1f)] public float cabinHumidity = 0.6f;
        public float fallbackOutsideC = -20f;

        /// <summary>Copies the component's current values into this profile (used once when the profile is created).</summary>
        public void CaptureFrom(XenoarchGlassFX fx)
        {
            if (fx == null) return;
            effectsIntensity = fx.effectsIntensity; autoFromBody = fx.autoFromBody;
            fadeInSeconds = fx.fadeInSeconds; fadeOutSeconds = fx.fadeOutSeconds; coldRangeC = fx.coldRangeC;
            airlessColdReachMeters = fx.airlessColdReachMeters; airflowFullSpeed = fx.airflowFullSpeed;
            cracks = JsonUtility.FromJson<GlassCrackSettings>(JsonUtility.ToJson(fx.cracks));
            flight = JsonUtility.FromJson<GlassFlightSettings>(JsonUtility.ToJson(fx.flight));
            liveReflection = JsonUtility.FromJson<GlassLiveReflectionSettings>(JsonUtility.ToJson(fx.liveReflection));
            innerFrost = fx.innerFrost; gravitySource = fx.gravitySource; outsideDistanceInShipScene = fx.outsideDistanceInShipScene;
            moistureFromTemperature = fx.moistureFromTemperature; cabinTemperatureC = fx.cabinTemperatureC;
            cabinHumidity = fx.cabinHumidity; fallbackOutsideC = fx.fallbackOutsideC;
        }
    }
}
