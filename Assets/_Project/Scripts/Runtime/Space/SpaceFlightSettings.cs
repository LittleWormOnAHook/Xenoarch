using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Space flight F0: every tunable number for ship flight in one editable asset
    /// (Resources/Space/SpaceFlightSettings, made by Tools/Xenoarch/Space/Setup). It is an asset, not a scene component,
    /// so Inspector edits made in Play are kept. Ranges are deliberately wide. Values used by later phases (F2+) are
    /// already here so the design stays in one place; nothing reads them until that phase lands.
    /// </summary>
    [CreateAssetMenu(menuName = "Xenoarch/Space/Space Flight Settings", fileName = "SpaceFlightSettings")]
    public sealed class SpaceFlightSettings : ScriptableObject
    {
        public const string ResourcePath = "Space/SpaceFlightSettings";

        [Serializable]
        public sealed class GeneralSettings
        {
            [Tooltip("Master switch for the space flight systems (off = the ship behaves exactly as before).")]
            public bool enabled = true;
            [Tooltip("F1: build the real Space_System scene and look at it through the windows while parked aboard the ship " +
                     "(replaces the orbit-view planet). Off by default until F2: use Tools/Xenoarch/Space/Toggle Space View in Play to preview.")]
            public bool spaceViewWhileParked = false;
            [Tooltip("Layer index used for everything in the Space_System scene (the space camera renders only this layer, the " +
                     "interior camera never does). 30 is unnamed in this project; 31 is taken by the item inspector.")]
            [Range(6, 31)] public int spaceLayer = 30;
            [Tooltip("Hide the space view while ShipFtlSequence plays its spool/jump/drop (the old effects run unchanged).")]
            public bool hideDuringFtlSequence = true;
            [Tooltip("Write [Space] lines to the console when the space scene is built or the origin shifts.")]
            public bool verboseLog = true;
        }

        [Serializable]
        public sealed class IonSettings
        {
            [Tooltip("Ion drive top speed (m/s). Free, no fuel.")] [Range(1f, 100000f)] public float maxSpeed = 250f;
            [Tooltip("Forward thrust acceleration (m/s²).")] [Range(0.1f, 10000f)] public float acceleration = 60f;
            [Tooltip("Reverse thrust as a share of forward thrust.")] [Range(0f, 2f)] public float reverseFraction = 0.6f;
            [Tooltip("Max reverse speed as a share of max speed.")] [Range(0f, 1f)] public float reverseMaxFraction = 0.4f;
            [Tooltip("Q/E strafe acceleration (m/s²).")] [Range(0f, 10000f)] public float strafeAcceleration = 40f;
            [Tooltip("Vertical (up/down) acceleration (m/s²).")] [Range(0f, 10000f)] public float verticalAcceleration = 40f;
            [Tooltip("A/D turn rate (deg/s).")] [Range(1f, 720f)] public float yawRate = 45f;
            [Tooltip("Pitch rate (deg/s): 3P mouse steering and the optional pitch keys.")] [Range(1f, 720f)] public float pitchRate = 35f;
            [Tooltip("Roll rate (deg/s) for the optional roll keys.")] [Range(1f, 720f)] public float rollRate = 60f;
            [Tooltip("Turn smoothing: seconds to reach the full turn rate.")] [Range(0f, 5f)] public float turnResponse = 0.25f;
            [Tooltip("Thrust smoothing: seconds for the engines to spool to the input (0 = instant).")] [Range(0f, 3f)] public float thrustResponse = 0.18f;
            [Tooltip("Lateral / vertical top speed as a share of max speed.")] [Range(0f, 1f)] public float strafeMaxFraction = 0.5f;
            [Tooltip("Ships never get closer than this many body radii to a planet / moon / star centre (no crashes yet).")] [Range(1f, 10f)] public float bodyClearanceRadii = 1.02f;
            [Tooltip("Flight assist: bleeds off drift and stops the ship when no thrust is held (Starfield feel).")] public bool flightAssist = true;
            [Tooltip("Flight assist braking strength (1/s).")] [Range(0f, 50f)] public float assistDamping = 1.5f;
            [Tooltip("Ion fuel per minute of thrust (0 = free, as designed).")] [Range(0f, 100f)] public float fuelPerMinute = 0f;
        }

        [Serializable]
        public sealed class SublightSettings
        {
            [Tooltip("Gold routes fly on sublight. Time = the FTL jump time for the same trip × this multiplier at tier 0.")]
            [Range(1f, 1000f)] public float timeMultiplierBase = 10f;
            [Tooltip("Best multiplier, reached at the last sublight upgrade tier (10× → 4× by default).")]
            [Range(1f, 1000f)] public float timeMultiplierBest = 4f;
            [Tooltip("Number of sublight drive upgrade tiers between base and best.")] [Range(0, 20)] public int upgradeTiers = 3;
            [Tooltip("Hold-to-spool time before cruise (s).")] [Range(0f, 60f)] public float spoolSeconds = 1.5f;
            [Tooltip("Free-flight sublight cruise speed (AU per minute) when not on an autopilot route.")] [Range(0.0001f, 1000f)] public float cruiseAUPerMinute = 0.5f;
            [Tooltip("Steering scale while cruising (1 = full ion turn rates).")] [Range(0f, 1f)] public float turnScale = 0.3f;
            [Tooltip("Deceleration time back to ion speed (s).")] [Range(0f, 60f)] public float decelSeconds = 2f;
            [Tooltip("Auto-drop out of cruise within this many body radii.")] [Range(1f, 1000f)] public float dropRadiusBodyRadii = 6f;
            [Tooltip("Fuel per AU as a share of the ship's fuelPerAU (0 = free).")] [Range(0f, 10f)] public float fuelScale = 0f;
            [Tooltip("Max interstellar distance (ly) a gold (sublight) route may cover. 0 = sublight is in-system only.")] [Range(0f, 1000f)] public float maxInterstellarLy = 2f;
        }

        [Serializable]
        public sealed class FtlSettings
        {
            [Tooltip("Display name of the FTL fuel (ShipState.fuel).")] public string fuelName = "Deuterium";
            [Tooltip("Item id of the Deuterium crystal that refuels the FTL drive (F8; empty until the item exists).")] public string deuteriumItemId = "";
            [Tooltip("FTL fuel per Deuterium crystal.")] [Range(0f, 10000f)] public float fuelPerCrystal = 10f;
            [Tooltip("Disengage during the jump drops the ship into empty space along the route (prorated fuel).")] public bool disengageDropsAlongRoute = true;
            [Tooltip("Chance (0-1) that a mid-route drop lands near a random station or big asteroid.")] [Range(0f, 1f)] public float dropNearPointOfInterestChance = 0.25f;
        }

        [Serializable]
        public sealed class ScaleSettings
        {
            [Tooltip("Visual metres per AU in the space scene (compressed, like Starfield). Real AU still drive fuel and jump times.")]
            [Range(1000f, 1.5e11f)] public float metersPerAU = 2.0e6f;
            [Tooltip("Planet / moon radius = radiusKm × 1000 × this.")] [Range(0.00001f, 1f)] public float planetScale = 0.02f;
            [Tooltip("Star radius = solar radii × 696,000 km × 1000 × this.")] [Range(0.000001f, 1f)] public float starScale = 0.0005f;
            [Tooltip("Smallest rendered body radius (m), so tiny moons stay visible.")] [Range(1f, 100000f)] public float minBodyRadius = 200f;
            [Tooltip("Moon orbit distance multiplier on the real orbitAU (moons are very close in real units).")] [Range(1f, 10000f)] public float moonOrbitScale = 30f;
            [Tooltip("Moons orbit at least this many parent radii out.")] [Range(1.1f, 100f)] public float moonMinOrbitParentRadii = 3f;
            [Tooltip("Parked ship distance from the body's centre, in body radii.")] [Range(1.05f, 100f)] public float parkOrbitRadii = 1.6f;
            [Tooltip("Bodies further than this (m) from the camera are drawn as scaled impostors at this distance (same direction and apparent size).")]
            [Range(100f, 1.0e7f)] public float impostorDistance = 50000f;
            [Tooltip("Floating origin: recentre the world when the ship is this far (m) from the origin.")] [Range(10f, 100000f)] public float originShiftDistance = 2000f;
            [Tooltip("Space camera near clip (m).")] [Range(0.01f, 100f)] public float cameraNear = 0.3f;
            [Tooltip("Orbital motion speed-up of the bodies (0 = frozen at their seeded positions).")] [Range(0f, 100000f)] public float orbitTimeScale = 0f;
        }

        [Serializable]
        public sealed class CameraSettings
        {
            [Tooltip("1P cockpit: WASD/QE only; the mouse looks around, it never steers (no hold-RMB steering in 1P).")] public bool firstPersonMouseSteer = false;
            [Range(20f, 150f)] public float firstPersonFov = 70f;
            [Tooltip("3P chase zoom steps (m behind the ship), cycled with the mouse wheel. 3-4 steps. Mark_1_StandMode is ~88 m long (radius ~59 m); the camera never goes closer than 1.3 x the ship radius.")]
            public float[] thirdPersonZoomSteps = { 95f, 150f, 230f, 360f };
            [Tooltip("Starting zoom step index.")] [Range(0, 7)] public int thirdPersonStartStep = 1;
            [Tooltip("Chase camera height as a share of the distance.")] [Range(0f, 2f)] public float thirdPersonHeight = 0.25f;
            [Tooltip("Chase lag (s).")] [Range(0f, 3f)] public float thirdPersonLag = 0.15f;
            [Range(20f, 150f)] public float thirdPersonFov = 65f;
            [Tooltip("Extra FOV at full sublight cruise.")] [Range(0f, 60f)] public float sublightFovKick = 12f;
            [Tooltip("3P: hold RMB to steer toward the mouse reticle.")] [Range(0.01f, 20f)] public float rmbSteerSensitivity = 1f;
            [Tooltip("3P RMB steering deadzone (share of screen half-height).")] [Range(0f, 0.5f)] public float rmbSteerDeadzone = 0.05f;
            [Tooltip("Zoom step change smoothing (s).")] [Range(0f, 3f)] public float zoomSmoothing = 0.25f;
            [Tooltip("3P: default camera pitch above the ship (deg).")] [Range(-45f, 80f)] public float thirdPersonPitch = 8f;
            [Tooltip("3P: mouse free-look sensitivity around the ship when RMB is released (deg per mouse count).")] [Range(0.005f, 2f)] public float orbitSensitivity = 0.12f;
            [Tooltip("3P: seconds without mouse movement before the camera eases back behind the ship (thrusting eases it back sooner).")] [Range(0f, 30f)] public float orbitRecenterDelay = 1.5f;
            [Tooltip("3P: speed of that ease back (1/s).")] [Range(0.05f, 20f)] public float orbitRecenterSpeed = 1.5f;
            [Tooltip("Extra FOV at full ion speed (both views use it in 3P; 1P keeps the cockpit FOV).")] [Range(0f, 40f)] public float ionFovKick = 6f;
            [Tooltip("3P: cosmetic bank of the ship model into turns (deg at full yaw rate).")] [Range(0f, 80f)] public float visualBankDeg = 18f;
            [Tooltip("3P: cosmetic nose dip / lift with thrust (deg at full thrust).")] [Range(0f, 30f)] public float visualPitchDeg = 2.5f;
            [Tooltip("3P: yaw offset (deg) of the ship model if its nose is not +Z.")] [Range(-180f, 180f)] public float thirdPersonShipYawOffset = 180f;
            [Tooltip("RMB virtual stick: how far the mouse pushes the stick (stick units per mouse count).")] [Range(0.0001f, 0.05f)] public float rmbStickPerCount = 0.004f;
            public bool invertY = false;
            [Tooltip("The 3P ship (reference only, never modified): Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab.")] public GameObject thirdPersonShipPrefab;
            [Tooltip("Uniform scale of the 3P ship in the space scene.")] [Range(0.01f, 100f)] public float thirdPersonShipScale = 1f;
        }

        [Serializable]
        public sealed class KeySettings
        {
            public Key thrustForward = Key.W;
            public Key thrustReverse = Key.S;
            public Key turnLeft = Key.A;
            public Key turnRight = Key.D;
            public Key strafeLeft = Key.Q;
            public Key strafeRight = Key.E;
            public Key moveUp = Key.Space;
            public Key moveDown = Key.LeftCtrl;
            [Tooltip("Optional (None = unbound).")] public Key pitchUp = Key.None;
            public Key pitchDown = Key.None;
            public Key rollLeft = Key.None;
            public Key rollRight = Key.None;
            [Tooltip("Hold to spool sublight.")] public Key sublight = Key.LeftShift;
            [Tooltip("1P cockpit / 3P chase toggle.")] public Key toggleView = Key.V;
            [Tooltip("Tag the locked target as the destination (PlotCourse).")] public Key tagTarget = Key.T;
            [Tooltip("Accept the Land / Dock popup.")] public Key landOrDock = Key.F;
            public Key disengage = Key.Backspace;
            [Tooltip("Take / leave the controls while seated at the helm.")] public Key takeControls = Key.R;
        }

        [Serializable]
        public sealed class TargetingSettings
        {
            [Range(0.1f, 45f)] public float lockConeDeg = 3f;
            [Range(0.1f, 90f)] public float lockBreakConeDeg = 8f;
            [Range(0f, 10f)] public float lockDwellSeconds = 0.6f;
            [Tooltip("Max lock distance for in-system objects (AU).")] [Range(0.001f, 10000f)] public float maxLockDistanceAU = 100f;
        }

        [Serializable]
        public sealed class DockingSettings
        {
            [Tooltip("Child objects whose name starts with this are landing pads.")] public string landingPadPrefix = "LandingX";
            [Tooltip("Child objects whose name starts with this are sideways docking ports.")] public string dockPortPrefix = "Port";
            [Tooltip("Where the player appears inside the station.")] public string playerSpawnName = "PlayerSpawn";
            [Tooltip("Child objects whose name contains this are clickable airlocks (shuttle bay → station).")] public string airlockNameContains = "Airlock";
            [Tooltip("Show the Land / Dock popup within this distance (m) of a pad or port.")] [Range(10f, 1.0e6f)] public float popupRange = 1500f;
            [Tooltip("Automatic approach time once Land / Dock is accepted (s).")] [Range(0.5f, 300f)] public float autoApproachSeconds = 8f;
        }

        [Serializable]
        public sealed class StationSettings
        {
            [Tooltip("Random stations picked from Prefabs/Space Stations (filled by Setup; edit freely).")] public List<GameObject> stationPrefabs = new List<GameObject>();
            [Range(0, 50)] public int stationsPerSystemMin = 1;
            [Range(0, 50)] public int stationsPerSystemMax = 3;
            [Tooltip("Uniform scale on spawned stations.")] [Range(0.01f, 100f)] public float stationScale = 1f;
            [Tooltip("Chance a station has vendors.")] [Range(0f, 1f)] public float vendorChance = 0.6f;
            [Tooltip("Chance a station sells FTL fuel (Deuterium).")] [Range(0f, 1f)] public float fuelChance = 0.5f;
            [Tooltip("Chance a station hosts the Artifacts Guild of Xeno Archeology (AGXA).")] [Range(0f, 1f)] public float agxaChance = 0.25f;
            [Tooltip("Stations sit between two neighbouring orbits at this share of the way (min, max).")] public Vector2 betweenOrbitsT = new Vector2(0.3f, 0.7f);
        }

        [Serializable]
        public sealed class AsteroidSettings
        {
            [Tooltip("Asteroid field pieces (Creepy Cat _Space_Stuff, filled by Setup).")] public List<GameObject> asteroidPrefabs = new List<GameObject>();
            [Tooltip("Fields per system (a Belt body always gets one).")] [Range(0, 50)] public int fieldsPerSystem = 1;
            [Range(0, 5000)] public int asteroidsPerField = 60;
            [Tooltip("Field radius (m).")] [Range(10f, 1.0e6f)] public float fieldRadius = 4000f;
            [Tooltip("Asteroid scale range (min, max).")] public Vector2 asteroidScale = new Vector2(2f, 40f);
            [Tooltip("Large landable asteroid for resources: a big project rock, scaled up.")] public GameObject landableAsteroidPrefab;
            [Range(0, 50)] public int landableAsteroidsPerSystem = 2;
            [Tooltip("Landable asteroid scale range (min, max).")] public Vector2 landableAsteroidScale = new Vector2(150f, 400f);
        }

        [Serializable]
        public sealed class ShieldSettings
        {
            [Tooltip("No combat, but shields exist (hazards: asteroids, collisions).")] [Range(0f, 100000f)] public float capacity = 100f;
            [Range(0f, 10000f)] public float regenPerSecond = 5f;
            [Range(0f, 120f)] public float regenDelaySeconds = 3f;
        }

        [Serializable]
        public sealed class RevealSettings
        {
            public bool coastReveal = true;
            [Range(0f, 1000f)] public float revealRadiusLy = 8f;
            [Range(1f, 3600f)] public float revealEverySeconds = 60f;
        }

        [Serializable]
        public sealed class HudSettings
        {
            [Tooltip("F7 (mockups first). Values reserved so the layout can be tuned in one place.")] [Range(0.5f, 2.5f)] public float scale = 1f;
            [Range(0f, 1f)] public float opacity = 0.9f;
            public bool showShields = true;
            public Color primary = new Color(0.41f, 0.87f, 0.84f);
            public Color warn = new Color(1f, 0.75f, 0.2f);
            public Color danger = new Color(1f, 0.3f, 0.25f);
            [Tooltip("Galaxy-map route colours (F6): FTL in range, sublight only, out of reach.")]
            public Color routeGreen = new Color(0.3f, 0.95f, 0.45f);
            public Color routeGold = new Color(1f, 0.78f, 0.25f);
            public Color routeRed = new Color(1f, 0.3f, 0.25f);
        }

        public GeneralSettings general = new GeneralSettings();
        public IonSettings ion = new IonSettings();
        public SublightSettings sublight = new SublightSettings();
        public FtlSettings ftl = new FtlSettings();
        public ScaleSettings scale = new ScaleSettings();
        public CameraSettings cameras = new CameraSettings();
        public KeySettings keys = new KeySettings();
        public TargetingSettings targeting = new TargetingSettings();
        public DockingSettings docking = new DockingSettings();
        public StationSettings stations = new StationSettings();
        public AsteroidSettings asteroids = new AsteroidSettings();
        public ShieldSettings shields = new ShieldSettings();
        public RevealSettings reveal = new RevealSettings();
        public HudSettings hud = new HudSettings();

        static SpaceFlightSettings _active;
        /// <summary>The project asset, or built-in defaults when Setup has not been run.</summary>
        public static SpaceFlightSettings Active
        {
            get
            {
                if (_active != null) return _active;
                _active = Resources.Load<SpaceFlightSettings>(ResourcePath);
                if (_active == null) { _active = CreateInstance<SpaceFlightSettings>(); _active.name = "SpaceFlightSettings (defaults)"; _active.hideFlags = HideFlags.DontSave; }
                return _active;
            }
        }

        void OnValidate()
        {
            if (stations.stationsPerSystemMax < stations.stationsPerSystemMin) stations.stationsPerSystemMax = stations.stationsPerSystemMin;
            if (sublight.timeMultiplierBest > sublight.timeMultiplierBase) sublight.timeMultiplierBest = sublight.timeMultiplierBase;
            if (targeting.lockBreakConeDeg < targeting.lockConeDeg) targeting.lockBreakConeDeg = targeting.lockConeDeg;
            if (cameras.thirdPersonZoomSteps == null || cameras.thirdPersonZoomSteps.Length == 0) cameras.thirdPersonZoomSteps = new[] { 95f, 150f, 230f, 360f };
        }
    }
}
