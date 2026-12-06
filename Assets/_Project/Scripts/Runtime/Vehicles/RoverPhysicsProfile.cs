using UnityEngine;

namespace DMI.Xenoarch.Vehicles
{
    /// <summary>
    /// Adjustable Grasshopper drive / suspension / air profile (t213u). Loaded at runtime from
    /// Resources/Vehicles/RoverPhysics_Grasshopper so the uncommitted prefab does not need a new reference.
    /// </summary>
    [CreateAssetMenu(menuName = "Xenoarch/Rover Physics Profile", fileName = "RoverPhysics_Grasshopper")]
    public sealed class RoverPhysicsProfile : ScriptableObject
    {
        public const string ResourcePath = "Vehicles/RoverPhysics_Grasshopper";

        [Header("Gravity")]
        [Tooltip("Multiplies the current planet / environment gravity.")]
        public float gravityMultiplier = 1f;
        [Tooltip("Extra downward acceleration while grounded, as a fraction of planet g, so the rover sits firmly.")]
        public float extraDownforceG = 0.35f;
        [Tooltip("Downforce from speed (acceleration = coeff * planar speed squared).")]
        public float downforceCoeff = 0.12f;

        [Header("Mass and centre")]
        public float mass = 2800f;
        [Tooltip("Metres to drop the centre of mass below the axle midpoint (0-2, wide range). Lower = less pitch.")]
        public float comDown = 0.55f;
        [Tooltip("Metres to shift the centre of mass along forward from the axle midpoint (negative = toward the rear). -2 to 2.")]
        public float comForeAft = 0f;

        [Header("Suspension (world metres / N / N-s)")]
        public float spring = 70000f;
        public float damper = 5500f;
        [Tooltip("Suspension travel in world metres.")]
        public float travel = 0.28f;
        [Tooltip("Spring target (0 = full droop, 1 = fully compressed).")]
        public float targetPosition = 0.45f;
        [Tooltip("0 applies forces at the contact patch (less wheel wobble).")]
        public float forceAppPointDistance = 0f;

        [Header("Grip")]
        public float sidewaysStiffness = 2.0f;
        public float forwardStiffness = 1.8f;

        [Header("Speed (km/h and m/s^2)")]
        [Tooltip("Top speed (km/h). Studio: wide range so you can push it.")]
        [Range(5f, 150f)] public float maxSpeedKph = 40f;
        [Tooltip("Boost top speed (km/h).")]
        [Range(5f, 250f)] public float boostSpeedKph = 80f;
        [Tooltip("Drive acceleration on flat ground (m/s^2). Wheel torque is mass * acceleration * wheel radius.")]
        [Range(0.5f, 30f)] public float acceleration = 5.5f;
        [Tooltip("Braking deceleration (m/s^2).")]
        [Range(1f, 40f)] public float brakeDecel = 12f;
        [Tooltip("Max steer angle at low speed (degrees). Higher = tighter turns.")]
        [Range(5f, 80f)] public float maxSteer = 30f;
        [Tooltip("Max steer angle at top speed (degrees).")]
        [Range(1f, 40f)] public float highSpeedSteer = 8f;
        public float boostSeconds = 3.5f;
        public float boostRechargeSeconds = 7f;
        [Tooltip("Seconds to ease the throttle up to the stick/key value (0.05-2). Smooths squat on takeoff.")]
        public float throttleRise = 0.45f;
        [Tooltip("Seconds to ease the throttle back to zero (0.05-2).")]
        public float throttleFall = 0.22f;
        [Tooltip("Do not apply reverse/forward drive torque until speed along the body is below this (m/s). Brakes only until then.")]
        public float reverseEngageSpeed = 0.35f;

        [Header("Air / bounce")]
        [Header("Pitch (wide ranges; 0 disables each one)")]
        [Tooltip("Damps pitch rate (0-40). Stops the ends from pumping up when you accelerate or brake.")]
        public float antiPitch = 18f;
        [Tooltip("Nose-down torque while accelerating, as a multiplier of longitudinal accel (0-40). Kills wheelies.")]
        public float antiSquat = 10f;
        [Tooltip("On the brakes: stops the front lifting and leaves only a mild nose-dive (0-40). Higher = firmer, less pitch.")]
        public float antiDive = 16f;
        [Tooltip("Multiplies pitch inertia (1-4). Higher = the nose is slower to rise or dip.")]
        public float pitchInertia = 1.6f;
        [Tooltip("Rigidbody angular damping (0-8). Was 1.2.")]
        public float angularDamping = 2.2f;

        [Tooltip("Anti-flip uprighting torque.")]
        public float antiFlip = 16f;

        [Header("Self-right / unstick (local planet up). Wide ranges; Self Right off disables the automatic assist and the hold key.")]
        [Tooltip("ON = a rover tipped past Self Right Angle and (nearly) stopped rights itself, and the hold key (G) rights it on demand.")]
        public bool selfRight = true;
        [Tooltip("Tilt from local planet up (degrees) that counts as tipped. A rover lying on a steep slope with 2+ wheels down and aligned to it does not count.")]
        [Range(8f, 90f)] public float selfRightAngle = 32f;
        [Tooltip("Seconds tipped and slow before the automatic assist starts.")]
        [Range(0f, 10f)] public float selfRightDelay = 1.2f;
        [Tooltip("Only assists automatically below this speed (m/s).")]
        [Range(0.1f, 20f)] public float selfRightMaxSpeed = 2f;
        [Tooltip("Strongest righting angular acceleration (rad/s^2). Gentle default.")]
        [Range(0.2f, 20f)] public float selfRightAccel = 3f;
        [Tooltip("Fastest righting turn rate (rad/s).")]
        [Range(0.2f, 4f)] public float selfRightMaxRate = 1f;
        [Tooltip("Upward help while righting, as a multiple of planet gravity (needs > 1 to lift; capped at 1 m/s up). 0 = rotate only.")]
        [Range(0f, 6f)] public float selfRightLift = 2f;
        [Tooltip("An automatic righting attempt stops after this many seconds (then a short pause) so it never fights a wedge forever. Holding the key ignores it.")]
        [Range(1f, 30f)] public float selfRightSeconds = 6f;
        [Tooltip("Wheelie guard: drive torque fades out when the nose is this many degrees above the ground the wheels stand on (fully off 12 degrees later). 0 = off.")]
        [Range(0f, 45f)] public float wheelieGuardDeg = 10f;
        [Tooltip("Extra velocity damping per second while airborne (not a launch killer on jumps, just air control).")]
        public float airborneDamping = 1.6f;
        [Tooltip("Clamp on upward speed so hills don't throw the rover into space (m/s).")]
        public float maxAirUpSpeed = 5.5f;
        [Tooltip("Clamp on downward speed (m/s).")]
        public float maxAirDownSpeed = 14f;

        [Header("Follow camera (metres); mid is the current 14 m view.")]
        public float chaseDistanceNear = 8f;
        public float chaseDistanceMid = 14f;
        public float chaseDistanceFar = 22f;
        public float chaseHeightNear = 3.2f;
        public float chaseHeightMid = 4.8f;
        public float chaseHeightFar = 6.8f;

        [Header("Handling (Dec 5): steering at speed, traction, climb. Wide ranges; use the context-menu presets (right-click the asset).")]
        [Tooltip("Steer angle falloff shape: angle = lerp(Max Steer, High Speed Steer, (speed/top)^power). 1 = linear (old), higher keeps full steering to higher speed.")]
        [Range(0.3f, 4f)] public float steerFalloffPower = 1.5f;
        [Tooltip("Lateral acceleration limit as a multiple of the rover's effective downward acceleration (gravity + grip + speed downforce). Caps the steer angle at speed so it stays stable without making it sluggish. 0 = off. Extreme: 2+.")]
        [Range(0f, 4f)] public float maxLateralG = 1.3f;
        [Tooltip("How fast the steer angle moves (degrees/second); returns to centre 1.5x faster. 0 = instant (old).")]
        [Range(0f, 1000f)] public float steerRateDegPerSec = 240f;
        [Tooltip("Constant pressure into the ground while wheels touch (m/s^2, ignores planet gravity). Low-g moons have almost no tyre load, so this is the main traction / hill-climb control. 0 = off (old).")]
        [Range(0f, 60f)] public float groundGripAccel = 9f;
        [Tooltip("Cap on the speed-squared downforce (m/s^2). Stops the suspension bottoming out at boost speed. 0 = no cap (old).")]
        [Range(0f, 300f)] public float downforceMaxAccel = 30f;
        [Tooltip("Motor torque multiplier when climbing at low speed (fades out by ~70% of top speed). 1 = off.")]
        [Range(1f, 5f)] public float climbTorqueBoost = 1.6f;
        [Tooltip("Climb slope (degrees) at which the full climb boost applies.")]
        [Range(2f, 45f)] public float climbFullSlopeDeg = 18f;
        [Tooltip("Brake strength while coasting with no throttle, as a fraction of full brake torque (old 0.05 = rolled on forever and gained speed downhill).")]
        [Range(0f, 1f)] public float coastBrakeFraction = 0.25f;
        [Tooltip("Brake strength with no throttle once nearly stopped (holds the rover on a slope so it cannot creep).")]
        [Range(0f, 1.3f)] public float holdBrakeFraction = 0.85f;
        [Tooltip("Roll-rate damping (0-20). Rigidbody Angular Damping also slows yaw, so it was lowered and roll damping split out to keep roll as stable as before.")]
        [Range(0f, 20f)] public float rollDamping = 1.2f;

        [Header("Fuel")]
        [Tooltip("Tank capacity in fuel units.")]
        [Range(1f, 10000f)] public float tankCapacity = 50f;
        [Tooltip("Fuel units spent per second at full throttle (before boost and efficiency upgrades).")]
        [Range(0f, 10f)] public float fuelPerSecond = 0.12f;
        [Tooltip("Extra fuel units spent per metre travelled.")]
        [Range(0f, 1f)] public float fuelPerMetre = 0.008f;
        [Tooltip("Fuel use multiplier while boosting.")]
        [Range(0.1f, 20f)] public float boostFuelMul = 2.5f;
        [Tooltip("Fuel units spent per second while driving and idling (0 = no idle burn).")]
        [Range(0f, 10f)] public float idleFuelPerSecond = 0f;

        [Header("Fuel upgrades (index = upgrade level; 0 is the stock rover)")]
        [Tooltip("Tank capacity multiplier at each Fuel Tank upgrade level (level 0 = stock).")]
        public float[] tankCapacityMulByLevel = { 1f, 1.25f, 1.5f, 2f };
        [Tooltip("Fuel burn multiplier at each Fuel Efficiency upgrade level (level 0 = stock). Lower is better.")]
        public float[] fuelBurnMulByLevel = { 1f, 0.85f, 0.70f, 0.55f };

        public static float PickMul(float[] byLevel, int level, float fallback = 1f)
        {
            if (byLevel == null || byLevel.Length == 0) return fallback;
            return byLevel[Mathf.Clamp(level, 0, byLevel.Length - 1)];
        }

        public int FuelTankMaxLevel => tankCapacityMulByLevel != null ? Mathf.Max(0, tankCapacityMulByLevel.Length - 1) : 0;
        public int FuelEfficiencyMaxLevel => fuelBurnMulByLevel != null ? Mathf.Max(0, fuelBurnMulByLevel.Length - 1) : 0;

        public float TankCapacityAt(int tankLevel) => Mathf.Max(1f, tankCapacity) * PickMul(tankCapacityMulByLevel, tankLevel, 1f);

        [Header("Soft independent suspension (t424u) - when ON it replaces spring/damper/travel/targetPosition above, which stay as the stock values")]
        [Tooltip("ON = use the soft values below. OFF = use the stock spring / damper / travel / targetPosition fields.")]
        public bool softSuspension = true;
        [Tooltip("Spring rate per wheel (N/m). Stock is 200000.")]
        public float softSpring = 90000f;
        [Tooltip("Damping ratio (1 = critical, no overshoot). The damper is derived: ratio * 2 * sqrt(spring * sprung mass per wheel). 0.8-1.0 = no oscillation.")]
        public float softDampingRatio = 0.9f;
        [Tooltip("Suspension travel in world metres. Stock is 0.28.")]
        public float softTravel = 0.5f;
        [Tooltip("Where the rover sits in the travel at rest under planet gravity (0 = fully compressed, 1 = fully extended). 0.5 = equal bump and droop travel; the spring target is derived from the load so this holds on any planet.")]
        [Range(0.2f, 0.8f)] public float softRestPosition = 0.5f;

        [Header("Wheels")]
        [Tooltip("Scale of the wheel meshes and wheel colliders (1 = authored size). The wheel centre stays where it was authored.")]
        [Range(0.5f, 2.5f)] public float wheelScale = 1f;
        [Tooltip("Uniform runtime scale of the whole rover on top of the prefab root scale (1 = as authored; the prefab root is 0.25 since the Dec 4 resize). Wide range 0.1-3 for live tuning; does not edit the prefab. Seat eye height and the door-entry eye clearance follow the scale; keep the cabin first-person view from getting cramped.")]
        [Range(0.1f, 3f)] public float bodyScale = 0.75f;
        [Tooltip("Metres the tyres sit lower / press into the ground (-1..1). Shrinks the wheel collider radius by this much while the visual tyre keeps its size, so the whole rover rides lower and the tyre visibly touches the terrain. Positive = lower, negative = higher.")]
        [Range(-1f, 1f)] public float wheelGroundOffset = 0f;

        public float EffSpring => softSuspension ? Mathf.Max(1000f, softSpring) : spring;
        public float EffTravel => softSuspension ? Mathf.Max(0.05f, softTravel) : travel;
        /// <summary>Fraction of travel (extension) at which the wheel centre sits at rest, i.e. where the authored wheel pose is.</summary>
        public float RestFraction => softSuspension ? Mathf.Clamp01(softRestPosition) : targetPosition;
        /// <summary>JointSpring.targetPosition: shifted so the static load puts the wheel at <see cref="RestFraction"/>.</summary>
        public float SpringTarget(float sprungKg, float gravity)
        {
            if (!softSuspension) return Mathf.Clamp01(targetPosition);
            float load = sprungKg * gravity * (1f + Mathf.Max(0f, extraDownforceG));
            return Mathf.Clamp01(RestFraction + load / (EffSpring * EffTravel));
        }
        public float EffDamper(float sprungKg)
        {
            if (softSuspension) return Mathf.Max(0f, softDampingRatio) * 2f * Mathf.Sqrt(EffSpring * Mathf.Max(1f, sprungKg));
            return damper > 0f ? damper : 0.4f * 2f * Mathf.Sqrt(spring * Mathf.Max(1f, sprungKg));
        }
        public float MaxSpeedMs => maxSpeedKph / 3.6f;
        public float BoostSpeedMs => boostSpeedKph / 3.6f;

        public static RoverPhysicsProfile LoadOrDefault()
        {
            var p = Resources.Load<RoverPhysicsProfile>(ResourcePath);
            return p != null ? p : CreateInstance<RoverPhysicsProfile>();
        }

        public void DistanceForZoom(int step, out float distance, out float height)
        {
            step = Mathf.Clamp(step, 0, 2);
            if (step == 0) { distance = chaseDistanceNear; height = chaseHeightNear; }
            else if (step == 2) { distance = chaseDistanceFar; height = chaseHeightFar; }
            else { distance = chaseDistanceMid; height = chaseHeightMid; }
        }

        void MarkHandlingDirty()
        {
#if UNITY_EDITOR
            UnityEditor.EditorUtility.SetDirty(this);
#endif
        }

        /// <summary>Experimental: push the new handling fields to extreme values to see what breaks (right-click the asset). Edit mode only.</summary>
        [ContextMenu("Handling: Apply EXTREME preset (experimental)")]
        public void ApplyExtremeHandlingPreset()
        {
            acceleration = 20f; maxSpeedKph = 110f; boostSpeedKph = 180f;
            maxSteer = 45f; highSpeedSteer = 35f; steerFalloffPower = 1f; maxLateralG = 2.2f; steerRateDegPerSec = 400f;
            groundGripAccel = 16f; downforceMaxAccel = 60f; climbTorqueBoost = 2.5f; climbFullSlopeDeg = 15f;
            sidewaysStiffness = 3.5f; forwardStiffness = 3.2f; throttleRise = 0.15f;
            coastBrakeFraction = 0.4f; holdBrakeFraction = 1f; rollDamping = 3f; angularDamping = 1.0f; downforceCoeff = 0.05f;
            MarkHandlingDirty();
        }

        /// <summary>Back to the Dec 5 handling defaults (right-click the asset). Edit mode only.</summary>
        [ContextMenu("Handling: Apply Dec 5 default preset")]
        public void ApplyDefaultHandlingPreset()
        {
            acceleration = 12f; maxSpeedKph = 70f; boostSpeedKph = 120f;
            maxSteer = 39f; highSpeedSteer = 22f; steerFalloffPower = 1.5f; maxLateralG = 1.3f; steerRateDegPerSec = 240f;
            groundGripAccel = 9f; downforceMaxAccel = 30f; climbTorqueBoost = 1.6f; climbFullSlopeDeg = 18f;
            sidewaysStiffness = 2.6f; forwardStiffness = 2.4f; throttleRise = 0.3f;
            coastBrakeFraction = 0.25f; holdBrakeFraction = 0.85f; rollDamping = 1.2f; angularDamping = 1.0f; downforceCoeff = 0.05f;
            MarkHandlingDirty();
        }

#if UNITY_EDITOR
        /// <summary>Editor Play only: raised from OnValidate so a live rover can reapply every field immediately.</summary>
        public static event System.Action<RoverPhysicsProfile> Changed;

        public void NotifyStudioChanged()
        {
            if (Application.isPlaying) Changed?.Invoke(this);
        }

        void OnValidate()
        {
            if (!Application.isPlaying) return;
            Changed?.Invoke(this);
        }
#endif
    }
}
