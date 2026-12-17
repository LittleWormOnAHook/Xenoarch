using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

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
            public bool verboseLog = false;
        }

        [Serializable]
        public sealed class IonSettings
        {
            [Tooltip("Ion drive top speed (m/s).")] [Range(1f, 100000f)] public float maxSpeed = 2000f;
            [Tooltip("Forward thrust acceleration (m/s²).")] [Range(0.1f, 10000f)] public float acceleration = 480f;
            [Tooltip("Reverse thrust as a share of forward thrust.")] [Range(0f, 2f)] public float reverseFraction = 0.6f;
            [Tooltip("Max reverse speed as a share of max speed.")] [Range(0f, 1f)] public float reverseMaxFraction = 0.4f;
            [Tooltip("Z/X strafe acceleration (m/s²).")] [Range(0f, 10000f)] public float strafeAcceleration = 200f;
            [Tooltip("Vertical (up/down) acceleration (m/s²).")] [Range(0f, 10000f)] public float verticalAcceleration = 200f;
            [Tooltip("A/D turn rate (deg/s).")] [Range(1f, 720f)] public float yawRate = 45f;
            [Tooltip("Pitch rate (deg/s): 3P mouse steering and the optional pitch keys.")] [Range(1f, 720f)] public float pitchRate = 35f;
            [Tooltip("Max roll speed (deg/s). Q rolls right (clockwise), E rolls left.")] [Range(1f, 720f)]
            [UnityEngine.Serialization.FormerlySerializedAs("rollRate")]
            public float rollSpeed = 60f;
            [Tooltip("Roll acceleration and damping (deg/s²). Time to full roll is rollSpeed / this (0 = instant).")] [Range(0f, 10000f)] public float rollAcceleration = 240f;
            [Tooltip("Q/E roll input smoothing (s): the roll command eases in and out along an S-curve (critically damped, frame-rate independent) before the roll acceleration limit, so roll no longer starts and stops abruptly. 0 = off (old feel).")] [Range(0f, 1f)] public float rollInputSmoothing = 0.12f;
            [Tooltip("Turn smoothing: seconds to reach the full turn rate (pitch / yaw).")] [Range(0f, 5f)] public float turnResponse = 0.25f;
            [Tooltip("Thrust smoothing: seconds for the engines to spool to the input (0 = instant).")] [Range(0f, 3f)] public float thrustResponse = 0.18f;
            [Tooltip("Lateral / vertical top speed as a share of max speed.")] [Range(0f, 1f)] public float strafeMaxFraction = 0.5f;
            [Tooltip("Ships never get closer than this many body radii to a planet / moon / star centre (no crashes yet).")] [Range(1f, 10f)] public float bodyClearanceRadii = 1.02f;
            [Tooltip("Flight assist: bleeds off drift and stops the ship when no thrust is held (Starfield feel).")] public bool flightAssist = true;
            [Tooltip("Flight assist braking strength (1/s).")] [Range(0f, 50f)] public float assistDamping = 1.5f;
            [Tooltip("Ion fuel burned per minute of thrust or boost (0 = free).")] [Range(0f, 100f)] public float fuelPerMinute = 5f;
            [Header("Boost (hold Boost key, ion drive)")]
            [Tooltip("Boost multiplies top forward speed and forward thrust by this at full boost.")] [Range(1f, 50f)] public float boostMultiplier = 2.5f;
            [Tooltip("Seconds for boost to ramp up to full.")] [Range(0f, 10f)] public float boostRampSeconds = 0.5f;
            [Tooltip("Seconds for boost to fade after release; speed above the normal top speed bleeds off over about this long.")] [Range(0f, 20f)] public float boostReleaseSeconds = 1.2f;
            [Tooltip("Boost energy in seconds of full boost (0 = unlimited).")] [Range(0f, 600f)] public float boostSeconds = 0f;
            [Tooltip("Seconds to recharge an empty boost (when Boost Seconds > 0).")] [Range(0.1f, 600f)] public float boostRechargeSeconds = 6f;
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
            [Tooltip("Free sublight cruise speed in metres per second when no destination is selected.")] [Range(1000f, 1000000f)] public float unlockedCruiseMps = 20000f;
            [Tooltip("Steering scale while cruising (1 = full ion turn rates).")] [Range(0f, 1f)] public float turnScale = 0.3f;
            [Tooltip("Deceleration time back to ion speed (s).")] [Range(0f, 60f)] public float decelSeconds = 2f;
            [Tooltip("Auto-drop out of cruise within this many body radii.")] [Range(1f, 1000f)] public float dropRadiusBodyRadii = 6f;
            [Tooltip("Sublight / cruise fuel per real AU, as a share of the FTL rate (capacity / fullTankRangeAU). 1 = same as FTL, 0 = free.")] [Range(0f, 10f)] public float fuelScale = 1f;
            [Tooltip("Max interstellar distance (ly) a gold (sublight) route may cover. 0 = sublight is in-system only.")] [Range(0f, 1000f)] public float maxInterstellarLy = 2f;
            [Header("F3 flight feel")]
            [Tooltip("After the spool (charge), seconds to ramp from ion speed up to cruise (log ramp, Starfield-style whoosh).")] [Range(0f, 60f)] public float accelSeconds = 2.5f;
            [Tooltip("With a course plotted in this system, sublight turns the nose toward it at this rate (deg/s) while you aren't steering. 0 = off.")] [Range(0f, 360f)] public float autoAlignDegPerSec = 25f;
            [Tooltip("Hold Shift this long (s) while already in sublight with a T-tagged target to lock auto-cruise. Shorter holds without a target are still boost.")] [Range(0.25f, 5f)] public float cruiseLockHoldSeconds = 1.5f;
            [Tooltip("After a steering input during cruise lock, wait this long (s) before easing the nose back toward the target.")] [Range(0f, 5f)] public float cruiseRealignDelay = 0.35f;
            [Tooltip("Cruise-lock realign rate (deg/s). 0 = use Auto Align Deg Per Sec.")] [Range(0f, 360f)] public float cruiseRealignDegPerSec = 40f;
            [Tooltip("Cruise lock cancels (and throttle releases) if the nose is more than this many degrees off the target.")] [Range(1f, 180f)] public float cruiseBreakAngleDeg = 30f;
            [Tooltip("Red SHIP OFF TARGET warning starts when the nose is more than this many degrees off the cruise target.")] [Range(0f, 180f)] public float cruiseWarnAngleDeg = 5f;
            [Tooltip("Seconds the SHIP OFF TARGET warning flashes (once per second).")] [Range(0.5f, 15f)] public float cruiseWarnSeconds = 3f;
            [Tooltip("Holding reverse thrust (S) drops out of sublight.")] public bool reverseDisengages = true;
            [Tooltip("Stations / landable asteroids drop you out at max(this, popup range) metres.")] [Range(100f, 1.0e7f)] public float stationDropDistance = 6000f;
            [Tooltip("3P: extra FOV at full sublight speed.")] [Range(0f, 60f)] public float fovKick = 14f;
            [Header("Star map course change (t1041u)")]
            [Tooltip("When the star map destination changes mid-sublight, the nose turns to the new target at up to this rate (deg/s), eased in and out. Low = wide arc, high = near-instant.")] [Range(1f, 720f)] public float retargetTurnDegPerSec = 30f;
            [Tooltip("Seconds to ease cruise speed to the new route's speed after a star map course change (log blend, no speed pop). 0 = instant.")] [Range(0f, 30f)] public float retargetSpeedBlendSeconds = 3f;
            [Tooltip("The course-change turn hands back to normal auto-align once the nose is within this many degrees of the new target.")] [Range(0.1f, 30f)] public float retargetDoneAngleDeg = 2f;
        }

        [Serializable]
        public sealed class FtlSettings
        {
            [Tooltip("Display name of the FTL fuel (ShipState.fuel).")] public string fuelName = "Deuterium";
            [Tooltip("Item id of the Deuterium crystal that refuels the FTL drive (F8; empty until the item exists).")] public string deuteriumItemId = "";
            [Tooltip("FTL fuel per Deuterium crystal.")] [Range(0f, 10000f)] public float fuelPerCrystal = 10f;
            [Tooltip("Disengage during the jump drops the ship into empty space along the route (prorated fuel).")] public bool disengageDropsAlongRoute = true;
            [Tooltip("Chance (0-1) that a mid-route drop lands near a random station or big asteroid.")] [Range(0f, 1f)] public float dropNearPointOfInterestChance = 0.25f;
            [Tooltip("Hold the FTL key this many seconds while piloting to engage a jump to a plotted or T-tagged destination.")]
            [Range(0.5f, 10f)] public float holdSeconds = 3f;
            [Tooltip("Warped boom length (s) that crossfades into the FTL warp loop when the jump starts.")]
            [Range(1f, 1.5f)] public float boomSeconds = 1.25f;
            [Header("Engage readout + boom (3 s pilot hold)")]
            [Tooltip("Show the text-only FTL engage readout and slim meter under the objective tracker while holding the FTL key (replaces the old popup toast).")] public bool engageHud = true;
            [Tooltip("Engage meter colour at the start of the bar.")] public Color engageMeterStart = new Color(0.41f, 0.87f, 0.84f, 1f);
            [Tooltip("Engage meter colour at the full end of the bar.")] public Color engageMeterEnd = new Color(1f, 0.66f, 0.40f, 1f);
            [Tooltip("Flash / spark colour when the jump engages.")] public Color engageFlash = new Color(1f, 0.96f, 0.85f, 1f);
            [Tooltip("Play the deep reverberating engage boom (procedural, no audio asset) when the hold completes.")] public bool engageBoom = true;
            [Tooltip("Engage boom volume (0-1, on top of the master volume).")] [Range(0f, 1f)] public float engageBoomVolume = 1f;
            [Header("Engage meter (vertical, left of the reticle)")]
            [Tooltip("Meter bar width (reference px).")] [Range(6f, 60f)] public float engageMeterWidth = 18f;
            [Tooltip("Meter bar height as a fraction of the screen height.")] [Range(0.1f, 0.8f)] public float engageMeterHeight = 0.36f;
            [Tooltip("How far left of the screen centre the bar sits, as a fraction of the screen width. 0.21 keeps it outside the 1P pitch ladder and the AGL tape.")] [Range(0.05f, 0.45f)] public float engageMeterOffsetX = 0.21f;
            [Tooltip("Outer glow / halo strength (1 = default, 0 = off).")] [Range(0f, 3f)] public float engageMeterGlow = 1f;
            [Tooltip("Effect strength: pulse, shimmer, spark trail, burst ring (1 = default, 0 = minimal).")] [Range(0f, 3f)] public float engageMeterEffects = 1f;
            [Tooltip("Gradient stop: deep blue.")] public Color engageColorDeepBlue = new Color(0.10f, 0.22f, 0.85f, 1f);
            [Tooltip("Gradient stop: cyan.")] public Color engageColorCyan = new Color(0.10f, 0.85f, 0.95f, 1f);
            [Tooltip("Gradient stop: violet.")] public Color engageColorViolet = new Color(0.52f, 0.25f, 0.95f, 1f);
            [Tooltip("Gradient stop: magenta.")] public Color engageColorMagenta = new Color(0.95f, 0.25f, 0.80f, 1f);
            [Tooltip("Gradient stop: gold.")] public Color engageColorGold = new Color(1.00f, 0.78f, 0.30f, 1f);
            [Tooltip("Gradient stop: white-hot.")] public Color engageColorWhiteHot = new Color(1.00f, 0.98f, 0.92f, 1f);
            [Tooltip("Cancel flicker colour.")] public Color engageCancelColor = new Color(1f, 0.25f, 0.22f, 1f);
            [Tooltip("Size of the bulleted control-hint list under the objective tracker, relative to the objective panel's own text size (1 = same size). The list is never wider than the objective panel.")] [Range(0.5f, 2f)] public float controlHintsScale = 1f;
            [Tooltip("A full FTL tank covers this many AU of in-system travel. Jump cost = capacity * (real AU / this).")]
            [Range(1f, 2000f)] public float fullTankRangeAU = 25f;
        }

        [Serializable]
        public sealed class EmergencyFuelSettings
        {
            [Tooltip("Freighter speed in game-world metres per second (1 AU = scale.metersPerAU).")]
            [Range(1000f, 1.0e8f)] public float freighterSpeedMps = 100000f;
            [Tooltip("Units delivered on arrival. 0 = fill the tank.")]
            [Range(0f, 10000f)] public float units = 0f;
            [Tooltip("Price multiplier on the normal station fuel price per unit (2 = double).")]
            [Range(0.1f, 20f)] public float costMultiplier = 2f;
            [Tooltip("Credits per fuel unit if no station refuelling price is authored.")]
            [Range(0f, 1000f)] public float fallbackPricePerUnit = 4f;
            [Tooltip("Minimum real-AU heliocentric radius in Sol for a random freighter spawn.")]
            [Range(0.1f, 50f)] public float minSpawnAU = 0.4f;
            [Tooltip("Maximum real-AU heliocentric radius in Sol for a random freighter spawn.")]
            [Range(0.5f, 80f)] public float maxSpawnAU = 30f;
            [Header("Fuel ship (space / orbit only)")]
            [Tooltip("Model spawned as a runtime instance to dock beside the ship or shuttle. Scripts are disabled and it ignores the vehicle's colliders. Default: Isabella_FuelShip. Null = no visual, instant refill.")]
            public GameObject freighterPrefab;
            [Tooltip("Side gap (m) between the vehicle's bounds and the fuel ship's bounds while docked.")] [Range(0f, 200f)] public float dockOffsetMeters = 4f;
            [Tooltip("Fuel ship starts this far (m) ahead/aside of the vehicle and flies in.")] [Range(10f, 20000f)] public float approachDistance = 600f;
            [Range(0.5f, 120f)] public float approachSeconds = 8f;
            [Tooltip("Seconds docked and pumping before the fuel is added.")] [Range(0f, 120f)] public float pumpSeconds = 5f;
            [Range(0.5f, 120f)] public float departSeconds = 6f;
            [Header("Fuel ship follow (world space)")]
            [Tooltip("How quickly the fuel ship eases toward its standoff (1/s). Lower = more lag when the vehicle moves.")] [Range(0.05f, 20f)] public float followSpeed = 1.5f;
            [Tooltip("If the vehicle pulls farther than this (m), the fuel ship catches up so it cannot be left behind.")] [Range(5f, 2000f)] public float maxLagDistance = 120f;
            [Tooltip("Hold this far (m) from the vehicle's hull while pumping. 0 = use the Side Gap (dockOffsetMeters).")] [Range(0f, 500f)] public float standoffDistance = 0f;
            [Tooltip("On arrival, ease into the standoff instead of snapping beside the vehicle.")] public bool approachOnArrival = true;
            [Header("Surface crate drop")]
            [Tooltip("Crate model for the surface drop (existing prop). Null = a plain cube.")] public GameObject cratePrefab;
            [Tooltip("Fuel units in a surface crate (packed as 25 u Fuel Cells, rounded up).")] [Range(25f, 2000f)] public float crateUnits = 50f;
            [Tooltip("Seconds from the call until the crate drops.")] [Range(0f, 600f)] public float crateEtaSeconds = 20f;
            [Tooltip("Crate lands this far (m) from the player / vehicle, clear of its bounds.")] [Range(2f, 100f)] public float crateDistance = 7f;
            [Range(5f, 500f)] public float crateDropHeight = 60f;
            [Range(1f, 200f)] public float crateFallSpeed = 25f;
        }

        [Serializable]
        public sealed class AlertLightSettings
        {
            [Tooltip("Emission when the ship is stopped (or coasting without thrust).")] public Color stopped = Color.white;
            [Range(0f, 16f)] public float stoppedIntensity = 1.2f;
            [Tooltip("Emission during ion acceleration or boost.")] public Color ionAccel = new Color(0.15f, 0.45f, 1f);
            [Range(0f, 16f)] public float ionIntensity = 2.5f;
            [Tooltip("Emission while sublight is spooling or cruising.")] public Color sublight = new Color(1f, 0.82f, 0.15f);
            [Range(0f, 16f)] public float sublightIntensity = 3f;
            [Tooltip("Emission during FTL spool and jump.")] public Color ftl = new Color(1f, 0.12f, 0.08f);
            [Range(0f, 16f)] public float ftlIntensity = 4f;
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
        [Tooltip("Floating origin: recentre when the ship is this far (km) from the origin. 0 = use the legacy metres value above (2000 m in the saved asset). 20 km stops the 3P copy re-landing on the live ship (a one-frame flash) every 2 km of flight; floats still hold about 2 mm at 20 km.")]
        [Range(0f, 100f)] public float originShiftKm = 20f;
        /// <summary>Distance (m) at which the floating origin re-centres.</summary>
        public float EffectiveOriginShiftMeters => originShiftKm > 0f ? originShiftKm * 1000f : originShiftDistance;
            [Tooltip("Space camera near clip (m).")] [Range(0.01f, 100f)] public float cameraNear = 0.3f;
            [Tooltip("Orbital motion speed-up of the bodies (0 = frozen at their seeded positions).")] [Range(0f, 100000f)] public float orbitTimeScale = 0f;
        }

        public enum ViewTransitionMode { Blend = 0, Fade = 1 }

        [Serializable]
        public sealed class CameraSettings
        {
            [Tooltip("1P cockpit: WASD/QE only; the mouse looks around, it never steers (no hold-RMB steering in 1P).")] public bool firstPersonMouseSteer = false;
            [Range(20f, 150f)] public float firstPersonFov = 70f;
            [Tooltip("3P chase zoom steps (m behind the ship), cycled with the mouse wheel. 3-4 steps. Mark_1_StandMode is ~88 m long (radius ~59 m); the camera never goes closer than 1.3 x the ship radius.")]
            public float[] thirdPersonZoomSteps = { 95f, 150f, 230f, 360f };
            [Tooltip("Starting zoom step index.")] [Range(0, 7)] public int thirdPersonStartStep = 1;
            [Tooltip("Chase camera height as a share of the distance. Lower sits the camera flatter and the ship higher in frame.")] [Range(0f, 2f)] public float thirdPersonHeight = 0.14f;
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
            [Tooltip("3P: extra FOV at full boost.")] [Range(0f, 40f)] public float boostFovKick = 8f;
            [Tooltip("3P: cosmetic bank of the ship model into turns (deg at full yaw rate).")] [Range(0f, 80f)] public float visualBankDeg = 18f;
            [Tooltip("3P: cosmetic nose dip / lift with thrust (deg at full thrust).")] [Range(0f, 30f)] public float visualPitchDeg = 2.5f;
            [Tooltip("3P: yaw offset (deg) of the ship model if its nose is not +Z.")] [Range(-180f, 180f)] public float thirdPersonShipYawOffset = 180f;
            [Tooltip("RMB virtual stick: how far the mouse pushes the stick (stick units per mouse count).")] [Range(0.0001f, 0.05f)] public float rmbStickPerCount = 0.004f;
            [Header("Mouse pitch (nose up / down)")]
            [Tooltip("Mouse up / down pitches the ship's nose while flying (3P without RMB, and in the cockpit if Mouse Pitch In Cockpit). With RMB held in 3P the virtual stick pitches instead.")]
            public bool mousePitchShip = true;
            [Tooltip("Cockpit: mouse up / down pitches the ship; mouse left / right still looks around. Hold Cockpit Free Look (keys) to look up / down without pitching.")]
            public bool mousePitchInCockpit = true;
            [Tooltip("Pitch command per mouse count (higher = more nose movement per mouse movement).")] [Range(0.0005f, 0.2f)] public float mousePitchSensitivity = 0.03f;
            [Tooltip("Invert mouse pitch (mouse up = nose down, flight-sim style). Also applies to RMB steering in 3P.")] public bool mousePitchInvert = false;
            [Tooltip("How fast the mouse pitch command eases back to zero when the mouse stops (1/s). 0 = it holds like a throttle.")] [Range(0f, 50f)] public float mousePitchReturn = 3f;
            [Tooltip("Cockpit: the seat view's resting vertical angle while the mouse pitches the ship (degrees, + = looking down, 0 = level out the window).")] [Range(-30f, 30f)] public float cockpitRestPitch = 0f;
            [Tooltip("Cockpit: how fast the seat view eases back to the resting angle while the mouse pitches the ship (1/s). 0 = keep whatever angle it had.")] [Range(0f, 20f)] public float cockpitLevelRate = 4f;
            [Header("Smooth controls (first-person cockpit + parked orbit)")]
            [Tooltip("Cockpit (1P) mouse smoothing time (s): mouse steering and the seat look are low-passed (exponential, frame-rate independent). Total mouse travel is unchanged, only spread over this time. 0 = raw mouse (old feel). 3P is untouched.")] [Range(0f, 0.5f)] public float cockpitMouseSmoothing = 0.07f;
            [Tooltip("When the ship or shuttle is landed / parked and the chase camera is showing, the mouse orbits the camera round the vehicle (it never steers the ship). Wheel zooms.")] public bool parkedOrbit = true;
            [Tooltip("Parked orbit mouse smoothing time (s) on top of the camera lag. 0 = raw.")] [Range(0f, 0.5f)] public float parkedOrbitSmoothing = 0.06f;
            [Tooltip("Invert the 3P camera free-look orbit (ship pitch has its own Mouse Pitch Invert).")] public bool invertY = false;
            [Tooltip("The 3P ship (reference only, never modified): Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab.")] public GameObject thirdPersonShipPrefab;
            [Tooltip("Uniform scale of the 3P ship in the space scene.")] [Range(0.01f, 100f)] public float thirdPersonShipScale = 1f;

            [Header("3P exterior lighting (t1188u)")]
            [Tooltip("Soft, non-shadowing fill on the 3P copy only (SpaceLit rendering layer). It cannot light the live ship or the cabin. Applied every frame, so Play-mode Inspector edits show immediately.")]
            public bool exteriorFillEnabled = true;
            [Tooltip("Fill intensity at the hull (the same scale as the star, which is typically 1.6). Default 0.35. Raise to 1-2 if the outside view is dark; tick Use Extreme for 2.")]
            [Range(0f, 8f)] public float exteriorFillIntensity = 0.35f;
            [Tooltip("Extreme fill intensity for a Studio / stress-test pass.")]
            [Range(0f, 8f)] public float exteriorFillIntensityExtreme = 2f;
            [Tooltip("Use the extreme fill intensity.")]
            public bool exteriorFillUseExtreme = false;
            [Tooltip("Fill colour. Slightly cool white reads as space bounce.")]
            public Color exteriorFillColor = new Color(0.85f, 0.92f, 1f, 1f);
            [Tooltip("0 = fill from the opposite side of the star (classic fill). 1 = fill from the chase camera.")]
            [Range(0f, 1f)] public float exteriorFillAimAtCamera = 0.25f;
            [Tooltip("Ambient / bounce lift on the 3P copy only (custom SH, not the live ship's baked probes). 0 = none. 0.2 is a soft lift; the extreme is 1.5.")]
            [Range(0f, 4f)] public float exteriorAmbientBoost = 0.25f;
            [Tooltip("Extreme ambient lift.")]
            [Range(0f, 4f)] public float exteriorAmbientBoostExtreme = 1.5f;

            [Header("Sun (main light) shadow range - cabin shadows (t1212u)")]
            [Tooltip("Cap the URP main-light shadow distance while the space-flight scene runs (the URP asset on disk is never edited; the previous value is restored on exit). Short range = sharper, cheaper cabin shadows. Off = leave the URP asset value (50 m).")]
            public bool mainShadowRangeEnabled = true;
            [Tooltip("Shadow distance (m) from the camera. 60 covers the whole cabin with sharp shadows. The old exterior-shadow setting (349 m) is gone: exterior shadows are off.")]
            [Range(10f, 2000f)] public float mainShadowDistance = 60f;
            [Tooltip("Extreme shadow distance (m) for a stress-test pass (blurrier and costlier).")]
            [Range(10f, 2000f)] public float mainShadowDistanceExtreme = 400f;
            [Tooltip("Use the extreme shadow distance.")]
            public bool mainShadowUseExtreme = false;
            [Header("View transitions (1P <-> 3P and leaving the helm)")]
            [Tooltip("Ease the camera between the 1P eye and the 3P chase pose, and back when leaving the helm. Off = the old instant cut.")]
            public bool viewBlendEnabled = true;
            [Tooltip("Duration (s). 0.45 is a short eased pull-out. Tick Use Extreme to try 1.25 s.")]
            [Range(0.05f, 3f)] public float viewBlendSeconds = 0.45f;
            [Tooltip("Longer duration for a Studio / stress-test pass.")]
            [Range(0.05f, 3f)] public float viewBlendSecondsExtreme = 1.25f;
            [Tooltip("Use the extreme blend duration.")]
            public bool viewBlendUseExtreme = false;
            [Tooltip("Blend: fly the camera between the 1P eye and the 3P chase pose. Fade: fade to black, swap the view, fade back in (same duration).")]
            public ViewTransitionMode viewTransitionMode = ViewTransitionMode.Blend;
            [Tooltip("When in a Blend (0 = start, 1 = end) to swap the cabin and the exterior. ~0.45 is as the camera passes the hull. Fade always swaps at 0.5.")]
            [Range(0f, 1f)] public float viewSwapNormalized = 0.45f;
            /// <summary>Active view-blend duration (s), honouring the extreme toggle.</summary>
            public float EffectiveViewBlendSeconds => viewBlendUseExtreme ? viewBlendSecondsExtreme : viewBlendSeconds;
        }

        [Serializable]
        public sealed class KeySettings
        {
            public Key thrustForward = Key.W;
            public Key thrustReverse = Key.S;
            public Key turnLeft = Key.A;
            public Key turnRight = Key.D;
            public Key strafeLeft = Key.Z;
            public Key strafeRight = Key.X;
            public Key moveUp = Key.Space;
            public Key moveDown = Key.LeftCtrl;
            [Tooltip("Optional (None = unbound).")] public Key pitchUp = Key.None;
            public Key pitchDown = Key.None;
            [Tooltip("Q = roll right (clockwise from the cockpit).")] public Key rollLeft = Key.Q;
            [Tooltip("E = roll left (counter-clockwise from the cockpit).")] public Key rollRight = Key.E;
            [Tooltip("HOLD = ion boost while held (kicks in once the press outlasts Sublight Tap Seconds when it shares a key with Sublight). While already in sublight with a T-tagged target, a longer hold locks auto-cruise instead.")] public Key boost = Key.LeftShift;
            [Tooltip("TAP = toggle sublight (F3 flies it). A press longer than Sublight Tap Seconds is a hold and never toggles. In sublight with a T-tagged target, hold Cruise Lock Hold Seconds to lock auto-cruise.")] public Key sublight = Key.LeftShift;
            [Tooltip("Max press length (s) that counts as a tap of the Sublight key; longer = hold (boost, or cruise lock when already in sublight with a target).")] [Range(0.05f, 2f)] public float sublightTapSeconds = 0.25f;
            [Tooltip("1P cockpit / 3P chase toggle.")] public Key toggleView = Key.V;
            [Tooltip("Tag the locked target as the destination (PlotCourse).")] public Key tagTarget = Key.T;
            [Tooltip("Accept the Land / Dock prompt. G by default: F toggles the helmet light, and G sits right next to it and is free everywhere else.")] public Key landOrDock = Key.G;
            public Key disengage = Key.Backspace;
            [Tooltip("Take / leave the controls while seated at the helm.")] public Key takeControls = Key.R;
            [Tooltip("Cockpit: hold to look up / down freely instead of pitching the ship with the mouse.")] public Key cockpitFreeLook = Key.C;
            [Tooltip("Third person: hold to mouse-orbit the chase camera without steering. Left Ctrl is move-down.")] public Key thirdPersonFreeOrbit = Key.LeftAlt;
            [Tooltip("Open the in-flight galaxy / system map while flying. Same key as the on-foot maps window (M).")]
            public Key starMap = Key.M;
            [Tooltip("HOLD while piloting to spool FTL to a plotted or T-tagged destination. On foot, F still toggles the helmet lamps.")]
            public Key ftlJump = Key.F;
            [Tooltip("Call an emergency fuel freighter (anytime, at double the station fuel price).")] public Key emergencyFuel = Key.H;
            [Tooltip("Open the freighter sell window (existing station prices) to raise credits.")] public Key emergencyFuelSell = Key.N;
            [Tooltip("Hold while piloting the shuttle: pump the rover reserve into the main tank.")] public Key shuttleReserveTransfer = Key.K;
            [Tooltip("Recall a shuttle parked on the surface back into the bay (None = Inventory only).")] public Key recallShuttle = Key.None;
        }

        [Serializable]
        public sealed class ThrusterAudioSettings
        {
            [Tooltip("Variable engine sound while flying (both views).")] public bool enabled = true;
            [Tooltip("Optional mixer group (the project has no AudioMixer yet; empty = plain output).")] public UnityEngine.Audio.AudioMixerGroup mixerGroup;
            [Tooltip("Base engine loop: low hum at idle, rises with thrust.")] public AudioClip engineLoop;
            [Tooltip("Thrust loop: jet hiss / roar that follows the throttle.")] public AudioClip thrustLoop;
            [Tooltip("Boost loop layered on top while boosting.")] public AudioClip boostLoop;
            [Tooltip("One-shot when boost kicks in (optional).")] public AudioClip boostStart;
            [Range(0f, 3f)] public float masterVolume = 0.8f;
            [Tooltip("Engine loop volume at idle (the low hum).")] [Range(0f, 1f)] public float idleVolume = 0.2f;
            [Tooltip("Engine loop volume at full thrust.")] [Range(0f, 1f)] public float engineVolume = 0.55f;
            [Range(0f, 1f)] public float thrustVolume = 0.7f;
            [Range(0f, 1f)] public float boostVolume = 0.85f;
            [Range(0f, 2f)] public float boostStartVolume = 0.9f;
            [Tooltip("Engine loop pitch at idle / full thrust.")] [Range(0.05f, 3f)] public float enginePitchIdle = 0.7f;
            [Range(0.05f, 3f)] public float enginePitchFull = 1.2f;
            [Range(0.05f, 3f)] public float thrustPitchMin = 0.75f;
            [Range(0.05f, 3f)] public float thrustPitchMax = 1.35f;
            [Range(0.05f, 3f)] public float boostPitchMin = 1.0f;
            [Range(0.05f, 3f)] public float boostPitchMax = 1.5f;
            [Tooltip("Extra engine pitch at full boost.")] [Range(0f, 2f)] public float boostEnginePitchAdd = 0.2f;
            [Tooltip("Reverse thrust loudness vs forward.")] [Range(0f, 1f)] public float reverseScale = 0.5f;
            [Tooltip("Strafe / vertical thrust loudness vs forward.")] [Range(0f, 1f)] public float strafeScale = 0.4f;
            [Tooltip("Turning adds this much thrust hiss (manoeuvring jets).")] [Range(0f, 1f)] public float turnScale = 0.12f;
            [Tooltip("Seconds to blend volume / pitch changes.")] [Range(0.01f, 5f)] public float blendSeconds = 0.25f;
            [Tooltip("Seconds to fade in / out when taking / leaving the controls.")] [Range(0.01f, 10f)] public float fadeSeconds = 0.8f;
            [Tooltip("Min seconds between boost start one-shots.")] [Range(0f, 10f)] public float boostStartCooldown = 0.6f;
            [Header("Cockpit muffle")]
            [Tooltip("Cockpit (1P): low-pass the engines so they sound like they're behind the hull.")] public bool cockpitMuffle = true;
            [Range(50f, 22000f)] public float cockpitCutoffHz = 1500f;
            [Tooltip("Cockpit volume multiplier.")] [Range(0f, 2f)] public float cockpitVolume = 0.75f;
            [Tooltip("3P chase cutoff (22000 = unfiltered).")] [Range(50f, 22000f)] public float thirdPersonCutoffHz = 22000f;
        }

        [Serializable]
        public sealed class ThrusterFxSettings
        {
            [Tooltip("Drive the ship's thruster particles from the throttle (3P chase copy).")] public bool enabled = true;
            [Tooltip("Particle objects whose name contains this are thrusters (Mark_1_StandMode: Particle_Afterburner_Big Center / Variant x4).")] public string nameContains = "Particle_Afterburner";
            [Tooltip("Thruster level with no forward thrust (0-1).")] [Range(0f, 1f)] public float idleLevel = 0.15f;
            [Tooltip("Idle flicker strength (share of the idle level).")] [Range(0f, 2f)] public float idleFlicker = 0.4f;
            [Tooltip("Flicker speed (Hz-ish).")] [Range(0f, 60f)] public float flickerSpeed = 12f;
            [Tooltip("Level at full reverse thrust (main engines throttled down).")] [Range(0f, 1f)] public float reverseLevel = 0.04f;
            [Tooltip("Seconds for the flames to follow the throttle.")] [Range(0f, 3f)] public float response = 0.12f;
            [Tooltip("Emission rate at full thrust, as a multiple of the authored rate.")] [Range(0f, 20f)] public float emissionAtFull = 1f;
            [Tooltip("Size at idle as a share of the authored size (full thrust = authored).")] [Range(0f, 1f)] public float sizeAtIdle = 0.45f;
            [Tooltip("Start speed at idle as a share of the authored speed.")] [Range(0f, 1f)] public float speedAtIdle = 0.35f;
            [Tooltip("Flame length (lifetime / stretch) at idle as a share of the authored length.")] [Range(0f, 1f)] public float lengthAtIdle = 0.4f;
            [Tooltip("Boost flare: size, speed and length multiplier at full boost.")] [Range(1f, 10f)] public float boostFlare = 1.8f;
            [Tooltip("Boost: emission multiplier at full boost.")] [Range(1f, 20f)] public float boostEmission = 2f;
            [Tooltip("Flame material for the copy's thruster particles (URP Particles/Unlit, additive, soft round sprite). The vendor 'Flare' material is URP Lit with a linear gradient, which draws hard-edged lit squares. Empty = a soft additive material is built at runtime.")]
            public Material material;
            [Tooltip("Particle size as a share of the authored size (authored 6-8 m x2 over life is huge from a chase camera).")] [Range(0.05f, 5f)] public float sizeScale = 0.45f;
            [Tooltip("Largest a single flame particle may get on screen (share of screen height). Authored 0.5 lets one particle fill half the view.")] [Range(0.01f, 1f)] public float maxScreenSize = 0.08f;
            [Tooltip("Overall flame brightness (vertex colour multiplier, additive).")] [Range(0f, 4f)] public float brightness = 1f;
        }

        [Serializable]
        public sealed class TargetingSettings
        {
            [Range(0.1f, 45f)] public float lockConeDeg = 3f;
            [Range(0.1f, 90f)] public float lockBreakConeDeg = 8f;
            [Range(0f, 10f)] public float lockDwellSeconds = 0.6f;
            [Tooltip("Max lock distance for in-system objects (AU).")] [Range(0.001f, 10000f)] public float maxLockDistanceAU = 100f;
            [Tooltip("Aim preference (deg) for the tagged destination when several targets sit in the cone.")] [Range(0f, 10f)] public float taggedBiasDeg = 1f;
            [Tooltip("Aim preference (deg) for in-system objects over star points behind them.")] [Range(0f, 10f)] public float inSystemBiasDeg = 0.5f;
            [Header("Star points (F4)")]
            [Tooltip("Show known systems as points in the sky (one particle system, sky distance).")] public bool showStarPoints = true;
            [Tooltip("Apparent size of a star point (degrees). Locked target x1.6, tagged x1.4.")] [Range(0.02f, 5f)] public float starPointSizeDeg = 0.35f;
            [Tooltip("Star point colour multiplier.")] [Range(0f, 8f)] public float starPointBrightness = 1.5f;
            [Tooltip("Locked systems (no nav data): grey and dimmed by this.")] [Range(0f, 1f)] public float lockedStarDim = 0.45f;
            [Header("Target HUD (F4 visuals, approved mockup F4_target_popup_mockup)")]
            [Tooltip("Lock brackets + ring, target popup, tag diamond, edge arrows, LOCKED brackets, landing-site markers. Off = the interim prompt-line text.")] public bool showTargetHud = true;
            [Tooltip("Landing-site markers show on a landable body within this many body radii.")] [Range(1f, 50f)] public float landingMarkerRadii = 8f;
            [Range(0, 16)] public int maxLandingMarkers = 12;
            [Tooltip("Grey LOCKED brackets on star points of systems without nav data (max shown).")] [Range(0, 16)] public int maxLockedBrackets = 6;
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
            [Tooltip("Approach speed (m/s) used to lengthen the approach for far pads (time = max(auto approach seconds, distance / this)).")] [Range(1f, 100000f)] public float approachSpeed = 150f;
            [Tooltip("Hover height (m) above the pad / out from the port before the final move. 0 = automatic from the ship size.")] [Range(0f, 5000f)] public float approachHeight = 0f;
            [Tooltip("Gap (m) between the ship's belly and the pad.")] [Range(0f, 100f)] public float padClearance = 1.5f;
            [Tooltip("Gap (m) between the ship's side and the port.")] [Range(0f, 200f)] public float portClearance = 6f;
            [Tooltip("Which side of the ship faces a Port when docking sideways.")] public bool dockRightSide = true;
            [Tooltip("Offer 'Enter orbit' within this many body radii of a planet / moon.")] [Range(1.05f, 100f)] public float orbitPromptRadii = 3f;
            [Tooltip("Automatic orbit-capture time (s).")] [Range(1f, 300f)] public float orbitApproachSeconds = 10f;
            [Tooltip("Lift-off time from a pad / port when taking the controls again (s).")] [Range(0.5f, 60f)] public float undockSeconds = 4f;
            [Header("Station visit (runtime fallback until stations have Airlock / PlayerSpawn objects)")]
            [Tooltip("Walkable station copy is built this far (m) from the ship interior, away from everything.")] public Vector3 visitOffset = new Vector3(5000f, 0f, 0f);
            [Tooltip("Layer for the walkable copy (lit by its own sun light only). Falls back to Default if the camera or player can't see / touch it.")] [Range(0, 31)] public int visitLayer = 29;
            [Range(0f, 10f)] public float visitSunIntensity = 1.2f;
            [Tooltip("Fix 5b: on the walkable copy keep only colliders near the pad / ports / airlocks / PlayerSpawns and along the pad → airlock → spawn path (cuts Ptolemy's ~1,600 convex colliders). Off = keep every collider.")]
            public bool visitPruneColliders = true;
            [Tooltip("Keep colliders within this distance (m) of the pad, ports, airlocks and PlayerSpawns.")] [Range(5f, 2000f)] public float visitKeepRadius = 80f;
            [Tooltip("Keep colliders within this distance (m) of the straight walk path pad → airlock → PlayerSpawn.")] [Range(2f, 500f)] public float visitPathRadius = 30f;
            [Header("Station visit vendors (TradeHub: terminals spawned into the walkable copy)")]
            [Tooltip("Spawn working vendor terminals (VendorDefinition data for the station's vendor scene) into a station visit.")] public bool visitVendors = true;
            [Tooltip("Default layout: terminals in an arc in front of PlayerSpawn at this distance (m).")] [Range(0.5f, 50f)] public float visitVendorDistance = 3.5f;
            [Tooltip("Default layout: angle (deg) between neighbouring terminals in the arc.")] [Range(0f, 180f)] public float visitVendorArcDeg = 40f;
            [Tooltip("Per-station layouts (match = station id or prefab name). Offsets in metres in PlayerSpawn's frame (x right, z forward); one per terminal, missing ones use the arc.")]
            public List<VisitVendorLayout> visitVendorLayouts = new List<VisitVendorLayout>();
        }

        [Serializable]
        public sealed class StationSettings
        {
            [Tooltip("Random stations picked from Prefabs/Space Stations (filled by Setup; edit freely).")] public List<GameObject> stationPrefabs = new List<GameObject>();
            [Tooltip("Authored station bodies (TradeHub Sol) with a fixed prefab: picked by prefab reference, else by name from stationPrefabs. Services come from data (vendors in the body's scene), not random rolls.")]
            public List<AuthoredStation> authoredStations = new List<AuthoredStation> { new AuthoredStation { bodyId = "body.sol.tradehub", prefabName = "P_Space_Base_Module_01_B" } };
            [Range(0, 50)] public int stationsPerSystemMin = 1;
            [Range(0, 50)] public int stationsPerSystemMax = 3;
            [Tooltip("Uniform scale on spawned stations.")] [Range(0.01f, 100f)] public float stationScale = 1f;
            [Tooltip("Chance a station has vendors.")] [Range(0f, 1f)] public float vendorChance = 0.6f;
            [Tooltip("Chance a station sells FTL fuel (Deuterium).")] [Range(0f, 1f)] public float fuelChance = 0.5f;
            [Tooltip("Chance a station hosts the Artifacts Guild of Xeno Archeology (AGXA).")] [Range(0f, 1f)] public float agxaChance = 0.25f;
            [Tooltip("Stations sit between two neighbouring orbits at this share of the way (min, max).")] public Vector2 betweenOrbitsT = new Vector2(0.3f, 0.7f);
            [Header("Distance LODs (fix 5c, runtime LODGroup on the space copy only; prefabs untouched)")]
            public bool lodEnabled = true;
            [Tooltip("Full detail while the station covers at least this share of the screen height.")] [Range(0.001f, 0.5f)] public float lodFullDetailScreenHeight = 0.03f;
            [Tooltip("Stand-in (largest parts only) down to this share of the screen height; smaller = culled.")] [Range(0.0001f, 0.1f)] public float lodStandInScreenHeight = 0.002f;
            [Tooltip("Stand-in keeps this share of the station's renderers (largest first).")] [Range(0.01f, 1f)] public float lodStandInFraction = 0.1f;
            [Range(1, 500)] public int lodStandInMax = 60;
        }

        [Serializable]
        public sealed class VisitVendorLayout
        {
            [Tooltip("Station id (e.g. body.sol.tradehub) or prefab name (e.g. P_Space_Base_Module_01_B).")] public string match;
            [Tooltip("Optional child name the offsets are relative to (empty = the PlayerSpawn).")] public string anchorName;
            public List<Vector3> offsets = new List<Vector3>();
        }

        [Serializable]
        public sealed class AuthoredStation
        {
            public string bodyId;
            [Tooltip("Optional direct reference; when empty the prefab is found by name in stationPrefabs.")] public GameObject prefab;
            public string prefabName;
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
        public sealed class HullSettings
        {
            [Tooltip("Hull points. Drained only after shields are gone (terrain impacts).")]
            [Range(1f, 100000f)] public float capacity = 100f;
        }

        [Serializable]
        public sealed class ShieldSettings
        {
            [Tooltip("No combat, but shields exist (hazards: asteroids, collisions, star heat).")] [Range(0f, 100000f)] public float capacity = 100f;
            [Range(0f, 10000f)] public float regenPerSecond = 5f;
            [Range(0f, 120f)] public float regenDelaySeconds = 3f;
        }

        [Serializable]
        public sealed class SolarHeatSettings
        {
            [Tooltip("Warning starts closer than this to the star (AU at Sol luminosity; scaled by sqrt(L) for other stars).")]
            [Range(0.01f, 80f)] public float warningRadiusAU = 0.4f;
            [Tooltip("Critical / danger radius (AU at Sol luminosity).")]
            [Range(0.001f, 40f)] public float dangerRadiusAU = 0.12f;
            [Range(-270f, 20000f)] public float maxTempC = 1800f;
            [Range(-270f, 200f)] public float nominalTempC = 22f;
            [Tooltip("Shield points drained per second in the danger zone (warning drains 35% of this).")]
            [Range(0f, 10000f)] public float shieldDrainPerSecond = 12f;
            [Range(0f, 1f)] public float vignetteMax = 0.42f;
            public Color vignetteColor = new Color(1f, 0.32f, 0.08f, 1f);
            public Color noseGlowColor = new Color(1f, 0.18f, 0.04f, 1f);
            public bool buzzerEnabled = true;
            [Tooltip("Loops while inside the warning or danger zone. Defaults to Pro Sound sci-fi_alarm_warning_loop_01.")]
            public AudioClip buzzerClip;
        }

        [Serializable]
        public sealed class PostProcessSettings
        {
            [Tooltip("Runtime URP Volume stack (bloom, tonemapping, grading). No package install.")]
            public bool enabled = true;
            [Tooltip("Opt-in runtime 1P cockpit volume (clear/bright, exposure 0). Leave off so walking the ship and sitting at the helm share Ship_Starter's authored darker volume (VP_CC_Profile_A_2018). 3P chase and planet surfaces are unaffected.")]
            public bool spaceCockpitClear = false;
            [Tooltip("3P chase: stronger bloom and a more cinematic grade.")]
            public bool spaceChaseCinematic = true;
            [Tooltip("On surfaces, add light fog only for worlds with an atmosphere that don't already have environment or weather fog.")]
            public bool surfaceFogFallback = true;

            [Header("Post-Processing Profiles")]
            [Tooltip("Authored ship-interior grade used while walking the cabin. References VP_CC_Profile_A_2018; Edit Mode preview uses this asset as-is. This tool never rewrites that file.")]
            public VolumeProfile interiorVolumeProfile;
            [Tooltip("1P helm look (bloom protect + optional color/vignette). Applied while flying in first person, across every scene.")]
            public VolumeProfile helm1PVolumeProfile;
            [Tooltip("3P chase / space look. Applied while flying in third-person chase, across every scene.")]
            public VolumeProfile space3PVolumeProfile;
            [Tooltip("Priority of the 1P helm volume (above the authored cabin volume at 1, below 3P space).")]
            public float helm1PPriority = 5f;
            [Tooltip("Priority of the 3P space volume.")]
            public float space3PPriority = 10f;
        }

        [Serializable]
        public sealed class RevealSettings
        {
            public bool coastReveal = true;
            [Range(0f, 1000f)] public float revealRadiusLy = 8f;
            [Range(1f, 3600f)] public float revealEverySeconds = 60f;
        }

        [Serializable]
        public sealed class PlanetMeshSettings
        {
            [Tooltip("Meridian count of the highest-detail planet/moon/star sphere. Unity's built-in sphere is 20 (the faceted look). Generated once and shared.")]
            [Range(8, 256)] public int resolution = 72;
            [Tooltip("Far-to-near LOD resolutions (meridians). Empty = auto fractions of Resolution. Generated once per value and shared.")]
            public int[] lodResolutions = new[] { 16, 32, 48, 72 };
            [Tooltip("Screen-height fractions (apparent body diameter / screen height) at which to step up to the next LOD.")]
            public float[] lodScreenHeights = new[] { 0.02f, 0.08f, 0.25f };
        }

        [Serializable]
        public sealed class ShuttleFlightSettings
        {
            [Header("Launch: E on the bay shuttle while the ship holds orbit")]
            [Tooltip("E on the bay shuttle pilots it (off = the old Take Shuttle site menu).")] public bool enabled = true;
            [Tooltip("Orbit hold = the ship is Parked within this many park distances (centre to parked pose) of its current body.")]
            [Range(1f, 20f)] public float orbitHoldParkMultiple = 2.5f;
            [Tooltip("Gap (m) between the mothership hull and the shuttle at launch, toward the body below.")] [Range(5f, 5000f)] public float spawnGapMeters = 60f;
            [Tooltip("Shortest time (s) the launch / dock load screen stays up.")] [Range(0f, 10f)] public float loadScreenMinSeconds = 1.5f;

            [Header("Model")]
            [Tooltip("Flown exterior. Empty = ShipDefinition.shuttlePrefab (Mark_2 Shuttle). Copied and stripped; the prefab is never edited.")]
            public GameObject shuttlePrefabOverride;
            [Tooltip("Model scale. 0 = ShipDefinition.shuttleScale (same as the bay shuttle).")] [Range(0f, 10f)] public float modelScale = 0f;
            [Tooltip("Extra yaw (deg) on top of the built-in correction: the Mark_2 prefab's nose is -Z, so 180 deg is always applied and this stays 0.")]
            [Range(-180f, 180f)] public float modelYawOffset = 0f;
            [Tooltip("3P zoom steps (sized for the mothership) are multiplied by this while flying the shuttle.")] [Range(0.05f, 2f)] public float chaseZoomScale = 0.2f;

            [Header("Cockpit view (V toggles chase / cockpit; the last view is remembered)")]
            [Tooltip("Pilot eye in the shuttle prefab's own space (as authored, before the model scale). Mark_2: pilot chair (0, 0.75, -3.5), nose toward -Z, floor at y 0.75.")]
            public Vector3 cockpitEyeInPrefab = new Vector3(0f, 2.35f, -3.6f);
            [Tooltip("Cockpit field of view (deg). 0 = the helm camera's.")] [Range(0f, 120f)] public float cockpitFov = 0f;

            [Header("Engine FX on the flown copy")]
            [Tooltip("Run the prefab's Afterburner nozzles as thruster flames (throttle, boost and drive tint like the ship's).")] public bool thrusterFx = true;
            [Tooltip("The Mark_2 nozzles point down (landing jets). Turn them so the exhaust leaves aft while flying.")] public bool aimNozzlesAft = true;
            [Tooltip("Flame size scale for the shuttle nozzles (the ship's thruster size is tuned for the mothership).")] [Range(0.05f, 3f)] public float thrusterSizeScale = 0.6f;

            [Header("Wings (Wing_Left / Wing_Right)")]
            [Tooltip("Drive the wing pods from the shuttle's movement. Off leaves them at their captured rest (vertical).")] public bool wingsEnabled = true;
            [Tooltip("Max extra local-X tilt (deg) when flying forward. 90 tips the exhaust aft of the real nose. Landed / hover is 0 (vertical).")] [Range(0f, 90f)] public float wingForwardMaxDeg = 90f;
            [Tooltip("Max extra local-X tilt (deg) the other way when going backward (lower than forward, because reverse is slower).")] [Range(0f, 90f)] public float wingReverseMaxDeg = 45f;
            [Tooltip("Max opposite-pod tilt (deg) added while rolling with Q/E, as if the pods are helping the roll.")] [Range(0f, 90f)] public float wingRollMaxDeg = 30f;
            [Tooltip("Max opposite-pod twist (deg) added while yawing with A/D. Smaller than the roll split so a turn just twists them a little.")] [Range(0f, 90f)] public float wingYawMaxDeg = 20f;
            [Tooltip("How quickly the pods follow the target angle (higher is snappier).")] [Range(0.5f, 30f)] public float wingFollowRate = 8f;
            [Tooltip("Forward speed (m/s) at which recall / refuel copies reach their max tilt. The flown shuttle uses W/S thrust instead. Vertical motion does not pitch the pods.")] [Range(0.5f, 80f)] public float wingSpeedRef = 12f;
            [Tooltip("+1 keeps the bind-time measured sign (W tips exhaust aft, S tips it forward). -1 flips that measurement.")] [Range(-1f, 1f)] public float wingPitchSign = 1f;
            [Tooltip("+1 = left pod +tilt / right pod -tilt for a positive Q/E roll. Flip if Q/E looks backwards.")] [Range(-1f, 1f)] public float wingRollSign = 1f;
            [Tooltip("+1 = left pod +tilt / right pod -tilt for a positive A/D yaw (D = turn right). Flip if A/D looks backwards.")] [Range(-1f, 1f)] public float wingYawSign = 1f;

            [Header("Shuttle ion drive (the ship's ion section is untouched)")]
            [Tooltip("Shuttle ion profile (starts equal to the ship's code defaults; fuel per minute 0 = the shuttle never burns the mothership's fuel).")]
            public IonSettings ion = new IonSettings { fuelPerMinute = 0f };
            [Tooltip("Ion boost allowed in the shuttle.")] public bool allowBoost = true;

            [Header("Dock (G near the mothership)")]
            [Tooltip("G docks when the shuttle is within this distance (m) of the mothership.")] [Range(50f, 50000f)] public float dockRangeMeters = 200f;

            [Header("Quick Transfer (Inventory > Return to Ship while in the shuttle)")]
            [Tooltip("Fraction of the flight-to-ship fuel cost charged to the shuttle main tank (then topped up from the ship on dock). 0 = free. The transfer is always allowed, even if the tank is empty.")]
            [Range(0f, 2f)] public float instantDockFuelFraction = 0f;

            [Header("Tether wall, measured from the mothership (Phase 3 acts on it)")]
            [Tooltip("Auto: radius = the mothership's altitude above the body surface at launch + margin, so the surface below is always inside.")]
            public bool tetherAuto = true;
            [Tooltip("Added to the mothership altitude in Auto (m).")] [Range(0f, 200000f)] public float tetherMarginMeters = 2000f;
            [Tooltip("Radius (m) when Auto is off.")] [Range(500f, 5000000f)] public float tetherRadiusMeters = 20000f;
            [Tooltip("Warning band starts at this share of the radius.")] [Range(0.3f, 0.99f)] public float tetherWarnFraction = 0.85f;
            [Tooltip("Past the wall: auto-turn toward the mothership and burn full throttle.")] public bool autoReturnEnabled = true;
            [Range(1f, 120f)] public float autoReturnSeconds = 10f;
            [Tooltip("Throttle during the auto-return burn (1 = full).")] [Range(0.1f, 1f)] public float autoReturnThrottle = 1f;
            [Tooltip("Past the wall: oxygen drains faster.")] public bool oxygenStressEnabled = false;
            [Range(1f, 50f)] public float oxygenOutsideMultiplier = 4f;

            [Header("Oxygen (Phase 3 drains it)")]
            [Range(0.5f, 240f)] public float oxygenMinutes = 20f;
            public bool refillOnDock = true;
            public bool refillWhileLanded = false;
            [Tooltip("Anthony, 4 Dec 2026: at zero oxygen the player dies and respawns on the ship.")] public ShuttleZeroOxygen zeroOxygen = ShuttleZeroOxygen.DieRespawnOnShip;

            [Header("Tanks and condition (Anthony, 4 Dec 2026: main flight tank + rover reserve, shuttle-local hull)")]
            [Tooltip("Main (flight) tank capacity, units. Burned by piloted thrust and by automated Grasshopper Refuel runs.")] [Range(1f, 10000f)] public float mainTankCapacity = 40f;
            [Tooltip("Main tank burn while the shuttle flies (units per minute of thrust / automated flight). 0 = free.")] [Range(0f, 1000f)] public float mainBurnPerMinute = 2f;
            [Tooltip("Rover reserve tank capacity, units. Used only to refuel the Grasshopper; empty = no Grasshopper Refuel.")] [Range(0f, 10000f)] public float reserveTankCapacity = 100f;
            [Tooltip("New Game only: starting fill of the rover reserve (0 = empty, 1 = full). Default 0.5 = half. Older saves with no tank data still load both tanks full.")] [Range(0f, 1f)] public float reserveStartFraction = 0.5f;
            [Tooltip("Hold-key reserve -> main transfer rate (units / s) while piloting the shuttle.")] [Range(0.1f, 1000f)] public float reserveTransferPerSecond = 5f;
            [Tooltip("Most units moved per key hold (0 = until main is full or reserve is empty).")] [Range(0f, 1000f)] public float reserveTransferPerHold = 10f;
            [Tooltip("Dock / return to the ship: top up main first, then the reserve, 1:1 from the ship's fuel tank.")] public bool refillTanksOnDock = true;
            [Tooltip("Shuttle hull capacity (its own, separate from the mothership hull).")] [Range(1f, 10000f)] public float hullCapacity = 100f;
            [Tooltip("Shuttle shield capacity (its own, separate from the mothership shields).")] [Range(0f, 10000f)] public float shieldCapacity = 100f;

            [Header("Recall (parked shuttle flies itself back to the bay)")]
            [Tooltip("Inventory > EMERGENCY CALLS 'Recall Shuttle'. Off disables the call.")] public bool recallEnabled = true;
            [Tooltip("Climb speed after leaving the surface (m/s).")] [Range(1f, 2000f)] public float recallClimbSpeed = 40f;
            [Tooltip("Cruise speed toward the mothership (m/s).")] [Range(1f, 4000f)] public float recallCruiseSpeed = 80f;
            [Tooltip("Height (m) the shuttle climbs before turning toward the mothership.")] [Range(10f, 100000f)] public float recallClimbMeters = 400f;
            [Tooltip("Distance (m) from the mothership at which the recall docks (and fades, if set).")] [Range(1f, 2000f)] public float recallDockRange = 25f;
            [Tooltip("Short fade at the last approach (0 = cut, no load screen).")] [Range(0f, 8f)] public float recallFadeSeconds = 0.6f;

            [Header("Land near a parked shuttle (G auto-land)")]
            [Tooltip("Closest the mothership may land to the parked shuttle (m). Never lands on top of it or the rover.")] [Range(10f, 400f)] public float landNearMinMeters = 40f;
            [Tooltip("Preferred landing distance from the parked shuttle (m).")] [Range(20f, 800f)] public float landNearMaxMeters = 80f;
            [Tooltip("If the ship is within this distance of the parked shuttle, G auto-land prefers a clear pad near it. Farther away, the ship lands where it is.")] [Range(50f, 200000f)] public float landNearSearchMeters = 2500f;

            [Header("Stepping out of a landed shuttle (t1052u)")]
            [Tooltip("How long (s) the exit waits for the surface under the hatch to load (collision patches cooked, ground confirmed) before it gives up and keeps you in the seat. Never a free fall.")] [Range(1f, 60f)] public float exitGroundWaitSeconds = 20f;
            [Tooltip("Fade out / in (s) around stepping out onto the surface and boarding the shuttle again (0 = cut).")] [Range(0f, 3f)] public float surfaceFadeSeconds = 0.5f;
            [Tooltip("On foot beside the shuttle the moon is posed into the ship scene this far (m) above the mothership interior so the interior is buried under the ground and never clips the terrain.")] [Range(200f, 10000f)] public float surfaceFrameDropMeters = 800f;
            [Tooltip("Safety net while on foot beside the shuttle: if no ground is found under the player for this long (s), they are put back in the shuttle seat with a toast.")] [Range(0.5f, 10f)] public float surfaceLostGroundSeconds = 2f;
        }

        public enum ShuttleZeroOxygen { DieRespawnOnShip, WarnOnly }

        [Serializable]
        public sealed class ApproachScaleSettings
        {
            [Tooltip("Matched visual radius (km) of Tony's Moon for both the far impostor and the Planet Forge close-up. Lore radius stays 280 km. Default 60 km for a No Man's Sky-style seamless swap.")]
            [Range(10f, 1000f)] public float closeUpRadiusKm = 60f;
            [Tooltip("Legacy centre-distance swap multiplier (close-up radii). The veil now uses approachShellAltitudeKm (altitude above the surface). Kept so older assets still serialize.")]
            [Range(1.2f, 20f)] public float approachShellRadii = 5f;
            [Tooltip("Legacy centre-distance sublight drop multiplier (close-up radii). The drop now uses dropAltitudeKm. Kept so older assets still serialize.")]
            [Range(1.5f, 30f)] public float dropRadii = 6f;
            [Tooltip("Park / ArriveInView distance from Tony's Moon, in close-up radii.")]
            [Range(1.05f, 20f)] public float parkOrbitRadii = 1.6f;
            [Tooltip("Swap to the Planet Forge close-up when the ship is this many kilometres above the surface (default 240 km = 5x radius minus radius on a 60 km moon, while it is still a medium disc). Independent of Sublight drop-out.")]
            [Range(1f, 2000f)] public float approachShellAltitudeKm = 10f;
            [Tooltip("Leave the close-up sphere once altitude exceeds this (hysteresis, default 260 km AGL).")]
            [Range(1f, 2500f)] public float approachExitAltitudeKm = 20f;
            [Tooltip("Drop out of sublight / FTL this many kilometres above the close-up surface (default 18 km). Independent of the far close-up swap shell.")]
            [Range(2f, 1000f)] public float dropAltitudeKm = 18f;
            [Tooltip("G auto-lands only when the ship's altitude above the rendered lunar surface is at or below this many metres (500 m).")]
            [Range(5f, 500f)] public float autoLandMaxAltitudeM = 500f;
            [Tooltip("Elevation popup gauge appears at or below this many metres AGL.")]
            [Range(500f, 20000f)] public float aglGaugeMaxM = 10000f;
            [Tooltip("Belly / gear clearance (metres) above the rendered surface at touchdown.")]
            [Range(0.5f, 20f)] public float touchdownClearanceM = 3f;
            [Tooltip("After G takeoff, lift straight up this many metres above the rendered surface (about 2-3 ship heights), then hand back manual control.")]
            [Range(4f, 80f)] public float takeoffHoverHeightM = 12f;
            [Tooltip("Automatic takeoff lift duration (seconds).")]
            [Range(0.5f, 6f)] public float takeoffSeconds = 1.8f;
            [Tooltip("Automatic G landing: time (seconds) to descend vertically onto the surface after levelling.")]
            [Range(1f, 6f)] public float touchdownSeconds = 2.5f;
            [Tooltip("Ion speed cap (m/s) only in the last approachSpeedTaperAltitudeM above the surface. Above that, full ion max (2 km/s) is allowed.")]
            [Range(10f, 2000f)] public float planetaryCruiseSpeed = 400f;
            [Tooltip("Altitude (metres) below which ion speed eases from ion max down to planetaryCruiseSpeed for a controlled landing. Above this, no extra cap.")]
            [Range(200f, 20000f)] public float approachSpeedTaperAltitudeM = 2000f;
            [Tooltip("Duration (seconds) of the atmosphere-entry veil (only when descending through a real atmosphere).")]
            [Range(1f, 12f)] public float entryDurationSeconds = 5f;
            [Tooltip("Duration (seconds) of the surface-to-space exit boundary cue.")]
            [Range(0.4f, 6f)] public float exitDurationSeconds = 1.4f;
            [Header("Landing pad (SGT Landscape Flatten, applied when G starts the landing)")]
            [Tooltip("Flatten the terrain under the landing site with SGT's own SgtLandscapeFlatten (visual landscape and the Burst collision patches both read it). The pad lives on the runtime close-up only; nothing is written to the project.")]
            public bool landingPadEnabled = true;
            [Tooltip("Fully flat radius (m) around the touchdown point: Mark_1's footprint plus the ramp landing area.")]
            [Range(8f, 80f)] public float landingPadFlatRadiusM = 24f;
            [Tooltip("Outer radius (m) where the pad has blended back into the natural terrain (smooth falloff between the flat and outer radius).")]
            [Range(12f, 160f)] public float landingPadBlendRadiusM = 48f;
            [Header("Landing-height handling (ties to the AGL elevation gauge)")]
            [Tooltip("Hysteresis (metres) added above the AGL gauge ceiling before the meter and landing handling switch off. Default 150 m (hides above 5,150 m).")]
            [Range(0f, 1000f)] public float aglGaugeHideSlopM = 150f;
            [Tooltip("Seconds to ease ship handling in and out of the landing-height zone so crossing the AGL gauge never jerks.")]
            [Range(0.05f, 3f)] public float landingHandleEaseSeconds = 0.4f;
            [Tooltip("Pitch, yaw, roll, and 3P mouse/stick steering sensitivity at the surface, as a share of space rates. Eases from 1 at the AGL gauge ceiling down to this at 0 m AGL. 1 = no change.")]
            [Range(0.05f, 1f)] public float landingTurnScale = 0.45f;
            [Tooltip("Forward, strafe, and vertical acceleration at the surface, as a share of space thrust. Eases from 1 at the AGL gauge ceiling down to this at 0 m AGL.")]
            [Range(0.05f, 1f)] public float landingAccelScale = 0.4f;
            [Tooltip("Ion top speed (m/s) at the surface while the AGL gauge is on. Eases from full ion max at the gauge ceiling down to this, and is also limited by the existing planetary cruise taper (never faster than planetaryCruiseSpeed at 0 m).")]
            [Range(10f, 2000f)] public float landingSpeedCapMps = 400f;
            [Header("Low-altitude flight cap (t795)")]
            [Tooltip("Below this altitude (metres AGL) over a close-up landable body the ship is held to the low-altitude speeds below.")]
            [Range(100f, 5000f)] public float lowAltitudeLimitM = 500f;
            [Tooltip("Top speed (m/s) below the low-altitude limit, unboosted.")]
            [Range(10f, 1000f)] public float lowAltitudeCruiseMps = 100f;
            [Tooltip("Top speed (m/s) below the low-altitude limit at full boost.")]
            [Range(10f, 1000f)] public float lowAltitudeBoostMps = 150f;
            [Tooltip("Metres above the limit over which the cap eases back out (log-smooth), so there is no snap on descent or after takeoff.")]
            [Range(50f, 5000f)] public float lowAltitudeEaseM = 1000f;
        }

        [Serializable]
        public sealed class HudSettings
        {
            [Tooltip("Show the Survey Suite flight HUD while at the helm (1P cockpit and 3P chase).")]
            public bool showFlightHud = true;
            [Tooltip("Overall size of the flight HUD (1 = the approved mockup at 1920×1080).")]
            [Range(0.5f, 2.5f)] public float scale = 1f;
            [Range(0f, 1f)] public float opacity = 0.9f;
            [Tooltip("Extra size for the bottom sensor arc and the mid-lower speed readout. 0.7 = 30% smaller than the approved mockup.")]
            [Range(0.5f, 2f)] public float flightHudArcScale = 0.7f;
            [Tooltip("Extra size for the corner instrument plates (integrity / reserves).")]
            [Range(0.5f, 2f)] public float flightHudPlateScale = 1f;
            [Tooltip("Extra size for the MARK reticle and its adjacent meters (pitch, bank, G, ALT / V/S, THR, ΔV). 0.7 = 30% smaller than the approved mockup.")]
            [Range(0.5f, 2f)] public float flightHudReticleScale = 0.7f;
            public bool showShields = true;
            public Color primary = new Color(0.41f, 0.87f, 0.84f);
            public Color warn = new Color(1f, 0.75f, 0.2f);
            public Color danger = new Color(1f, 0.3f, 0.25f);
            [Tooltip("Galaxy-map route colours (F6): FTL in range, sublight only, out of reach.")]
            public Color routeGreen = new Color(0.3f, 0.95f, 0.45f);
            public Color routeGold = new Color(1f, 0.78f, 0.25f);
            public Color routeRed = new Color(1f, 0.3f, 0.25f);
            [Tooltip("Show the in-flight star map (approved mockups F_starmap_galaxy_mockup / F_starmap_system_mockup).")]
            public bool showStarMap = true;
            [Tooltip("Overall size of the star map overlay (1 = the approved mockup at 1920×1080).")]
            [Range(0.5f, 2.5f)] public float starMapScale = 1f;
            [Range(0f, 1f)] public float starMapOpacity = 0.92f;
            [Tooltip("System-map orbit radius spacing. 1 = compact log scale; higher values spread rings more evenly so planets are clearly separated. Wide range.")]
            [Range(0.25f, 8f)] public float starMapOrbitSpacing = 3.5f;
            [Tooltip("Hold Tab this many seconds to close the star map (Esc and the map key also close it).")]
            [Range(0.15f, 2f)] public float starMapHoldExitSeconds = 0.45f;

            [Header("Reticle meters")]
            [Tooltip("Show the slim pitch tape, bank arc and G-force column around the MARK reticle while piloting.")]
            public bool showReticleMeters = true;
            [Tooltip("Felt-G multiplier on the dampened flight-G model. 1 = calibrated realistic feel (cruise / gentle steering stay under 3G; quick turns, hard pitch, or fast rolls can reach HIGH-G).")]
            [Range(0.1f, 5f)] public float gSensitivity = 1f;
            [Tooltip("G-force at which the HIGH-G readout and G-LOC tunnel start.")]
            [Range(1f, 6f)] public float highGThreshold = 3f;
            [Tooltip("Top of the G bar and the G-LOC tunnel's full strength.")]
            [Range(3f, 12f)] public float maxGDisplay = 6f;
            [Header("G-LOC vision (t816)")]
            [Tooltip("G-force at which the outer vignette blur and tunnel vision begin.")]
            [Range(0.5f, 12f)] public float gVignetteStartG = 3f;
            [Tooltip("G-force at which vignette blur and tunnel vision reach full strength.")]
            [Range(1f, 20f)] public float gVignetteFullG = 6f;
            [Tooltip("Outer-edge vignette darkness at full G (0 = off, 1 = black rim).")]
            [Range(0f, 1f)] public float gVignetteMax = 0.62f;
            [Tooltip("Outer-edge chromatic / smear amount at full G (stand-in for a radial blur).")]
            [Range(0f, 1f)] public float gBlurMax = 0.55f;
            [Tooltip("How tightly tunnel vision closes the clear centre at full G (0 = almost none, 1 = tight).")]
            [Range(0f, 1f)] public float gTunnelMax = 0.7f;
            [Tooltip("G-force that must be held to start the eyelid-blackout blink.")]
            [Range(1f, 20f)] public float gBlackoutG = 6f;
            [Tooltip("Seconds at or above gBlackoutG before the eyelid blink and fade begin.")]
            [Range(0.1f, 15f)] public float gBlackoutHoldSeconds = 2f;
            [Tooltip("Eyelid blink and fade clear once G-force falls below this.")]
            [Range(0.5f, 12f)] public float gBlackoutClearG = 3f;
            [Tooltip("Partial whole-screen black fade during the eyelid blackout (0 = none, 1 = full black).")]
            [Range(0f, 1f)] public float gBlackoutFade = 0.38f;
            [Tooltip("Seconds per eyelid blink cycle during blackout.")]
            [Range(0.3f, 5f)] public float gBlinkSeconds = 1.55f;
            [Tooltip("Smoothing time (seconds) for the G readout. Longer = fewer spikes.")]
            [Range(0.02f, 1f)] public float gSmoothTime = 0.14f;
            [Tooltip("Treat a body as 'near' (local-up pitch/bank, ALT and V/S) within this many body radii.")]
            [Range(2f, 100f)] public float meterNearBodyRadii = 12f;
        }

        public GeneralSettings general = new GeneralSettings();
        public IonSettings ion = new IonSettings();
        public SublightSettings sublight = new SublightSettings();
        public FtlSettings ftl = new FtlSettings();
        public EmergencyFuelSettings emergencyFuel = new EmergencyFuelSettings();
        public AlertLightSettings alertLights = new AlertLightSettings();
        public ScaleSettings scale = new ScaleSettings();
        public CameraSettings cameras = new CameraSettings();
        [Tooltip("Startup warmup for the first 1P to 3P switch (hidden render of the 3P copy, PSO collection playback / recording).")]
        public SpaceWarmupSettings warmup = new SpaceWarmupSettings();
        public KeySettings keys = new KeySettings();
        public ThrusterFxSettings thrusters = new ThrusterFxSettings();
        public ThrusterAudioSettings thrusterAudio = new ThrusterAudioSettings();
        public TargetingSettings targeting = new TargetingSettings();
        public DockingSettings docking = new DockingSettings();
        public StationSettings stations = new StationSettings();
        public AsteroidSettings asteroids = new AsteroidSettings();
        public ShieldSettings shields = new ShieldSettings();
        public HullSettings hull = new HullSettings();
        public SolarHeatSettings solarHeat = new SolarHeatSettings();
        public PostProcessSettings postProcess = new PostProcessSettings();
        public RevealSettings reveal = new RevealSettings();
        public HudSettings hud = new HudSettings();
        public PlanetMeshSettings planetMesh = new PlanetMeshSettings();
        public ApproachScaleSettings approachScale = new ApproachScaleSettings();
        public StarTracerSettings starTracers = new StarTracerSettings();
        [Tooltip("FTL / sublight arrival: hold the drop-out effect until the destination planet or moon has loaded.")]
        public ArrivalHoldSettings arrivalHold = new ArrivalHoldSettings();
        [Tooltip("Flyable bay shuttle: launch, model, ion profile, dock, tether wall and oxygen (Studio: Ship & Flight / Shuttle Flight).")]
        public ShuttleFlightSettings shuttle = new ShuttleFlightSettings();
        [Tooltip("Grasshopper fuel: ship apron fill and the automated shuttle hover refuel (Studio: Ship & Flight / Grasshopper Refuel).")]
        public RoverRefuelSettings roverRefuel = new RoverRefuelSettings();

        [Serializable]
        public sealed class RoverRefuelSettings
        {
            [Header("Low fuel warning (Grasshopper, shuttle main tank, and mothership tank)")]
            [Tooltip("Warn on the HUD (and a one-shot alert sound) when a tank falls to this share of capacity. 0.1 = 10%. At empty, the flown ship or shuttle also loses translational thrust and boost (weak attitude remains).")]
            [Range(0.01f, 1f)] public float lowFuelFraction = 0.1f;

            [Header("Ship apron: a parked Grasshopper near the landed ship fills from the ship tank (seamless landings)")]
            public bool apronEnabled = true;
            [Tooltip("Rover within this distance (m) of the landed ship's contact point fills.")] [Range(5f, 500f)] public float apronRangeMeters = 40f;
            [Tooltip("Fill rate, units per second, 1:1 from the ship tank.")] [Range(0.1f, 1000f)] public float apronUnitsPerSecond = 10f;
            [Tooltip("Rover must be slower than this (m/s) to fill.")] [Range(0f, 30f)] public float apronMaxSpeed = 1.5f;

            [Header("Grasshopper Refuel run (automated shuttle hover + hose, from the shuttle reserve)")]
            [Tooltip("Hover height above the rover (m).")] [Range(4f, 200f)] public float hoverHeight = 18f;
            [Tooltip("Cruise height above the higher of start and rover (m).")] [Range(0f, 500f)] public float cruiseClearance = 40f;
            [Tooltip("Cruise speed (m/s).")] [Range(2f, 400f)] public float cruiseSpeed = 60f;
            [Tooltip("Climb / descent speed (m/s).")] [Range(1f, 200f)] public float verticalSpeed = 12f;
            [Tooltip("Shuttle in the ship's bay: it appears this high above the landed ship (or above the rover when the ship is in orbit).")] [Range(20f, 3000f)] public float spawnHeight = 140f;
            [Tooltip("Hose pump rate, units per second from the reserve.")] [Range(0.1f, 1000f)] public float pumpUnitsPerSecond = 10f;
            [Tooltip("Hose drop / reel-in time (s).")] [Range(0.1f, 30f)] public float hoseSeconds = 2.5f;
            [Tooltip("Hose sag at mid length (m).")] [Range(0f, 30f)] public float hoseSag = 2.5f;
            [Range(0.02f, 2f)] public float hoseWidth = 0.18f;
            public Color hoseColor = new Color(0.13f, 0.13f, 0.14f, 1f);
            [Tooltip("Rider 3P chase distance / height (V while riding).")] [Range(4f, 200f)] public float riderChaseDistance = 26f;
            [Range(0f, 100f)] public float riderChaseHeight = 8f;

            [Header("Extreme preset (stress test: tiny tanks, rover burn x10, low hover, fast pumps)")]
            public bool extremePreset = false;
            [Range(0.5f, 1000f)] public float extremeMainTank = 8f;
            [Range(0.5f, 1000f)] public float extremeReserveTank = 15f;
            [Range(0f, 1000f)] public float extremeMainBurnPerMinute = 20f;
            [Range(1f, 100f)] public float extremeRoverBurnMultiplier = 10f;
            [Range(2f, 200f)] public float extremeHoverHeight = 5f;
            [Range(0.1f, 5000f)] public float extremePumpUnitsPerSecond = 50f;
            [Range(0.1f, 5000f)] public float extremeApronUnitsPerSecond = 50f;
        }

        [Serializable]
        public sealed class ArrivalHoldSettings
        {
            [Tooltip("Hold the FTL / sublight drop-out until the destination body (and its Planet Forge close-up) is loaded.")]
            public bool enabled = true;
            [Tooltip("FTL: the tunnel is always held at least this many extra seconds before the drop-out flash (the destination system is built behind it from the jump midpoint).")]
            [Range(0f, 10f)] public float ftlMinExtraHoldSeconds = 1.6f;
            [Tooltip("FTL: never hold the tunnel longer than this, loaded or not.")]
            [Range(0.5f, 20f)] public float ftlMaxWaitSeconds = 5f;
            [Tooltip("The destination counts as loaded once its close-up mesh count has stayed unchanged this long.")]
            [Range(0f, 3f)] public float readySettleSeconds = 0.35f;
            [Tooltip("Sublight: start streaming the destination close-up when the sublight ETA drops below this (seconds).")]
            [Range(0f, 20f)] public float sublightPrewarmSeconds = 4f;
            [Tooltip("Sublight: when the close-up is not ready at drop-out, keep the star tracers streaming at least this long.")]
            [Range(0f, 5f)] public float sublightHoldMinSeconds = 0.6f;
            [Tooltip("Sublight: never hold the drop-out tracers longer than this.")]
            [Range(0f, 10f)] public float sublightHoldMaxSeconds = 2.5f;
        }
        [Tooltip("Rolling Burst collision patches around the ship / player / rovers on landable bodies (visual LOD is separate).")]
        public DMI.Xenoarch.Planetary.PlanetaryCollisionSettings planetaryCollision = new DMI.Xenoarch.Planetary.PlanetaryCollisionSettings();

        [Serializable]
        public sealed class StarTracerSettings
        {
            [Tooltip("1P helm star streaks outside the cockpit window (space layer only).")]
            public bool enabled = true;
            [Tooltip("How many streaks to keep in the pool.")]
            [Range(0, 400)] public int count = 20;
            [Tooltip("Speed (m/s) below which the effect fades out.")]
            [Range(0f, 500f)] public float speedThreshold = 12f;
            [Tooltip("Log-scale reference for the most stretched sublight streaks (m/s).")]
            [Range(100f, 10000000f)] public float sublightReferenceSpeed = 20000f;
            [Range(0.1f, 80f)] public float minLength = 2f;
            [Range(1f, 4000f)] public float maxLength = 160f;
            [Range(0.5f, 4000f)] public float minSpeed = 8f;
            [Range(1f, 20000f)] public float maxSpeed = 400f;
            [Range(0.005f, 4f)] public float width = 0.035f;
            [Range(1f, 8f)] public float boostWidth = 1.8f;
            [Tooltip("How far off the view axis streaks may spawn (metres).")]
            [Range(0.2f, 40f)] public float spawnRadius = 6f;
            [Tooltip("How far ahead of the camera the spawn tunnel extends (metres).")]
            [Range(2f, 400f)] public float spawnDepth = 50f;
            [Tooltip("Minimum distance in front of SpaceCamera (metres). Keeps streaks outside the cockpit.")]
            [Range(0.5f, 30f)] public float spawnNear = 2.5f;
            [Range(0.05f, 8f)] public float fadeSeconds = 0.55f;
            public Color color = new Color(0.85f, 0.93f, 1f, 0.1125f);
        }

        static SpaceFlightSettings _active;
        /// <summary>The project asset, or built-in defaults when Setup has not been run.</summary>
        public static SpaceFlightSettings Active
        {
            get
            {
                if (_active == null)
                {
                    _active = Resources.Load<SpaceFlightSettings>(ResourcePath);
                    if (_active == null) { _active = CreateInstance<SpaceFlightSettings>(); _active.name = "SpaceFlightSettings (defaults)"; _active.hideFlags = HideFlags.DontSave; }
                }
                if (_active.approachScale == null) _active.approachScale = new ApproachScaleSettings();
                if (_active.starTracers == null) _active.starTracers = new StarTracerSettings();
                if (_active.arrivalHold == null) _active.arrivalHold = new ArrivalHoldSettings();
                if (_active.shuttle == null) _active.shuttle = new ShuttleFlightSettings();
                if (_active.shuttle.ion == null) _active.shuttle.ion = new IonSettings();
                if (_active.planetaryCollision == null) _active.planetaryCollision = new DMI.Xenoarch.Planetary.PlanetaryCollisionSettings();
                return _active;
            }
        }

        void OnValidate()
        {
            if (stations.stationsPerSystemMax < stations.stationsPerSystemMin) stations.stationsPerSystemMax = stations.stationsPerSystemMin;
            if (sublight.timeMultiplierBest > sublight.timeMultiplierBase) sublight.timeMultiplierBest = sublight.timeMultiplierBase;
            if (targeting.lockBreakConeDeg < targeting.lockConeDeg) targeting.lockBreakConeDeg = targeting.lockConeDeg;
            if (cameras.thirdPersonZoomSteps == null || cameras.thirdPersonZoomSteps.Length == 0) cameras.thirdPersonZoomSteps = new[] { 95f, 150f, 230f, 360f };
            cameras.viewBlendSeconds = Mathf.Clamp(cameras.viewBlendSeconds, 0.05f, 3f);
            cameras.viewBlendSecondsExtreme = Mathf.Clamp(cameras.viewBlendSecondsExtreme, 0.05f, 3f);
            cameras.viewSwapNormalized = Mathf.Clamp01(cameras.viewSwapNormalized);
            int hi = Mathf.Clamp(planetMesh.resolution, 8, 256);
            planetMesh.resolution = hi;
            if (planetMesh.lodResolutions == null || planetMesh.lodResolutions.Length == 0)
                planetMesh.lodResolutions = new[] { Mathf.Max(8, hi / 4), Mathf.Max(8, hi / 2), Mathf.Max(8, (hi * 3) / 4), hi };
            if (planetMesh.lodScreenHeights == null || planetMesh.lodScreenHeights.Length == 0)
                planetMesh.lodScreenHeights = new[] { 0.02f, 0.08f, 0.25f };
            if (approachScale == null) approachScale = new ApproachScaleSettings();
            if (arrivalHold == null) arrivalHold = new ArrivalHoldSettings();
            if (shuttle == null) shuttle = new ShuttleFlightSettings();
            if (shuttle.ion == null) shuttle.ion = new IonSettings();
            arrivalHold.ftlMinExtraHoldSeconds = Mathf.Clamp(arrivalHold.ftlMinExtraHoldSeconds, 0f, 10f);
            arrivalHold.ftlMaxWaitSeconds = Mathf.Clamp(arrivalHold.ftlMaxWaitSeconds, Mathf.Max(0.5f, arrivalHold.ftlMinExtraHoldSeconds), 20f);
            arrivalHold.readySettleSeconds = Mathf.Clamp(arrivalHold.readySettleSeconds, 0f, 3f);
            arrivalHold.sublightPrewarmSeconds = Mathf.Clamp(arrivalHold.sublightPrewarmSeconds, 0f, 20f);
            arrivalHold.sublightHoldMinSeconds = Mathf.Clamp(arrivalHold.sublightHoldMinSeconds, 0f, 5f);
            arrivalHold.sublightHoldMaxSeconds = Mathf.Clamp(arrivalHold.sublightHoldMaxSeconds, arrivalHold.sublightHoldMinSeconds, 10f);
            approachScale.closeUpRadiusKm = Mathf.Clamp(approachScale.closeUpRadiusKm, 10f, 1000f);
            if (planetaryCollision == null) planetaryCollision = new DMI.Xenoarch.Planetary.PlanetaryCollisionSettings();
            planetaryCollision.Sanitize();
            if (starTracers == null) starTracers = new StarTracerSettings();
            starTracers.count = Mathf.Clamp(starTracers.count, 0, 400);
            starTracers.speedThreshold = Mathf.Clamp(starTracers.speedThreshold, 0f, 500f);
            starTracers.sublightReferenceSpeed = Mathf.Clamp(starTracers.sublightReferenceSpeed, 100f, 10000000f);
            starTracers.minLength = Mathf.Clamp(starTracers.minLength, 0.1f, 80f);
            starTracers.maxLength = Mathf.Clamp(starTracers.maxLength, 1f, 4000f);
            starTracers.minSpeed = Mathf.Clamp(starTracers.minSpeed, 0.5f, 4000f);
            starTracers.maxSpeed = Mathf.Clamp(starTracers.maxSpeed, 1f, 20000f);
            starTracers.width = Mathf.Clamp(starTracers.width, 0.005f, 4f);
            starTracers.boostWidth = Mathf.Clamp(starTracers.boostWidth, 1f, 8f);
            starTracers.spawnRadius = Mathf.Clamp(starTracers.spawnRadius, 0.2f, 40f);
            starTracers.spawnDepth = Mathf.Clamp(starTracers.spawnDepth, 2f, 400f);
            starTracers.spawnNear = Mathf.Clamp(starTracers.spawnNear, 0.5f, 30f);
            starTracers.fadeSeconds = Mathf.Clamp(starTracers.fadeSeconds, 0.05f, 8f);
            approachScale.approachShellRadii = Mathf.Clamp(approachScale.approachShellRadii, 1.2f, 20f);
            approachScale.dropRadii = Mathf.Clamp(approachScale.dropRadii, 1.5f, 30f);
            approachScale.parkOrbitRadii = Mathf.Clamp(approachScale.parkOrbitRadii, 1.05f, 20f);
            approachScale.approachShellAltitudeKm = Mathf.Clamp(approachScale.approachShellAltitudeKm, 1f, 2000f);
            approachScale.approachExitAltitudeKm = Mathf.Clamp(approachScale.approachExitAltitudeKm, 1f, 2500f);
            if (approachScale.approachExitAltitudeKm < approachScale.approachShellAltitudeKm + 10f)
                approachScale.approachExitAltitudeKm = approachScale.approachShellAltitudeKm + 10f;
            approachScale.dropAltitudeKm = Mathf.Clamp(approachScale.dropAltitudeKm, 2f, 1000f);
            approachScale.autoLandMaxAltitudeM = Mathf.Clamp(approachScale.autoLandMaxAltitudeM, 5f, 500f);
            approachScale.aglGaugeMaxM = Mathf.Clamp(approachScale.aglGaugeMaxM, 500f, 20000f);
            approachScale.touchdownClearanceM = Mathf.Clamp(approachScale.touchdownClearanceM, 0.5f, 20f);
            approachScale.takeoffHoverHeightM = Mathf.Clamp(approachScale.takeoffHoverHeightM, 4f, 80f);
            approachScale.takeoffSeconds = Mathf.Clamp(approachScale.takeoffSeconds, 0.5f, 6f);
            approachScale.touchdownSeconds = Mathf.Clamp(approachScale.touchdownSeconds, 1f, 6f);
            approachScale.planetaryCruiseSpeed = Mathf.Clamp(approachScale.planetaryCruiseSpeed, 10f, 2000f);
            approachScale.approachSpeedTaperAltitudeM = Mathf.Clamp(approachScale.approachSpeedTaperAltitudeM, 200f, 20000f);
            approachScale.entryDurationSeconds = Mathf.Clamp(approachScale.entryDurationSeconds, 1f, 12f);
            approachScale.exitDurationSeconds = Mathf.Clamp(approachScale.exitDurationSeconds, 0.4f, 6f);
            approachScale.landingPadFlatRadiusM = Mathf.Clamp(approachScale.landingPadFlatRadiusM, 8f, 80f);
            approachScale.landingPadBlendRadiusM = Mathf.Clamp(approachScale.landingPadBlendRadiusM, approachScale.landingPadFlatRadiusM + 4f, 160f);
            approachScale.aglGaugeHideSlopM = Mathf.Clamp(approachScale.aglGaugeHideSlopM, 0f, 1000f);
            approachScale.landingHandleEaseSeconds = Mathf.Clamp(approachScale.landingHandleEaseSeconds, 0.05f, 3f);
            approachScale.landingTurnScale = Mathf.Clamp(approachScale.landingTurnScale, 0.05f, 1f);
            approachScale.landingAccelScale = Mathf.Clamp(approachScale.landingAccelScale, 0.05f, 1f);
            approachScale.landingSpeedCapMps = Mathf.Clamp(approachScale.landingSpeedCapMps, 10f, 2000f);
            approachScale.lowAltitudeLimitM = Mathf.Clamp(approachScale.lowAltitudeLimitM, 100f, 5000f);
            approachScale.lowAltitudeCruiseMps = Mathf.Clamp(approachScale.lowAltitudeCruiseMps, 10f, 1000f);
            approachScale.lowAltitudeBoostMps = Mathf.Clamp(approachScale.lowAltitudeBoostMps, approachScale.lowAltitudeCruiseMps, 1000f);
            approachScale.lowAltitudeEaseM = Mathf.Clamp(approachScale.lowAltitudeEaseM, 50f, 5000f);
        }
    }
}
