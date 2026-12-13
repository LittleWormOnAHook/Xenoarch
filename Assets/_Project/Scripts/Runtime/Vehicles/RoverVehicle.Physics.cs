using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.Vehicles
{
    /// <summary>
    /// Runtime physics, suspension (P_Rover_Setup_* pivots), parked settle, and chase-cam zoom (t213u-t217u).
    /// Does not move authored pivot positions or write the Grasshopper prefab.
    /// </summary>
    public sealed partial class RoverVehicle
    {
        public static bool AnySeated { get; private set; }
        public static RoverVehicle SeatedRover { get; private set; }
        public static bool ChaseActive { get; private set; }
        public static bool ThirdPersonView => ThirdPerson;

        const string ZoomPref = "xa.rover.zoom";
        RoverPhysicsProfile _profile;
        int _zoomStep = 1;
        float _settleTimer;
        float _throttleSmooth;
        float _prevFwdVel;
        float _steerSmooth, _lastG = 9.81f, _wheelbase = 2.5f;
        bool _pivotsBound;
        readonly List<Corner> _corners = new List<Corner>();

        sealed class Corner
        {
            public WheelSlot slot;
            public Transform pivot;          // P_Rover_Setup_FLeft_01 / FRight / LRear / RRear (or legacy Left/Right)
            public Quaternion pivotRestLocal;
            public Transform wheel;          // visual wheel
            public Quaternion wheelRestLocal;
            public Vector3 wheelRestLocalPos;
            public Vector3 tyreCentreLocal;   // true tyre centre in the wheel mesh's local space
            public float spin;
        }

        void InitPhysicsRuntime()
        {
            _profile = RoverPhysicsProfile.LoadOrDefault();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (DiagProfileOverride != null) _profile = DiagProfileOverride;   // dev rover test only: a throw-away clone, never the asset
#endif
            _zoomStep = Mathf.Clamp(PlayerPrefs.GetInt(ZoomPref, 1), 0, 2);
            SubscribeProfileChanges();
            ApplyProfile();
            BindPivots();
            StartParkedPhysics(true);
            ApplyPresence(false);
        }

        void ApplyProfile()
        {
            var p = _profile != null ? _profile : RoverPhysicsProfile.LoadOrDefault();
            _profile = p;
            mass = p.mass;
            var up = UpgradeMods();   // M4 crafting upgrades: runtime multipliers only, the profile asset is never written
            acceleration = p.acceleration * up.acceleration;
            brakeDecel = p.brakeDecel * up.braking;
            maxSpeed = p.MaxSpeedMs * up.topSpeed;
            boostSpeed = p.BoostSpeedMs * up.topSpeed;
            boostSeconds = p.boostSeconds + up.boostSeconds;
            boostRechargeSeconds = p.boostRechargeSeconds * up.boostRecharge;
            maxSteer = p.maxSteer;
            highSpeedSteer = p.highSpeedSteer;
            suspension = p.EffTravel;
            p.DistanceForZoom(_zoomStep, out chaseDistance, out chaseHeight);
            if (_rb != null)
            {
                _rb.mass = mass;
                _rb.angularDamping = p.angularDamping;
                ApplyPitchInertia();
                _rb.maxAngularVelocity = 3f;
            }
            ApplyBodyScale();
            ApplyWheelScale();
            AlignWheelCollidersToVisuals();   // radius comes from the (scaled) visual, so torque below uses the final radius
            float r = AverageWorldRadius();
            int n = Mathf.Max(1, WheelCount());
            _motorTorque = mass * acceleration * r / n;
            _brakeTorque = mass * brakeDecel * r / n;
            _wheelbase = ComputeWheelbase();
            ApplyHandlingFromProfile();
            ApplySuspensionSprings();
            ApplyCom();
        }

        static DMI.Xenoarch.Crafting.RoverModifiers UpgradeMods()
        {
            var s = DMI.Xenoarch.Core.XenoarchRuntime.Session;
            return s != null ? DMI.Xenoarch.Crafting.UpgradeEffects.Rover(s.UpgradeLevel) : DMI.Xenoarch.Crafting.RoverModifiers.Identity;
        }

        void OnUpgradesChanged() { if (Live && isActiveAndEnabled) ApplyProfile(); }

        void SubscribeProfileChanges()
        {
            DMI.Xenoarch.Crafting.UpgradeEffects.Changed -= OnUpgradesChanged;
            DMI.Xenoarch.Crafting.UpgradeEffects.Changed += OnUpgradesChanged;
#if UNITY_EDITOR
            RoverPhysicsProfile.Changed -= OnProfileChanged;
            RoverPhysicsProfile.Changed += OnProfileChanged;
#endif
        }

        void UnsubscribeProfileChanges()
        {
            DMI.Xenoarch.Crafting.UpgradeEffects.Changed -= OnUpgradesChanged;
#if UNITY_EDITOR
            RoverPhysicsProfile.Changed -= OnProfileChanged;
#endif
        }

        void OnProfileChanged(RoverPhysicsProfile p)
        {
            if (!Live || !isActiveAndEnabled) return;
            if (p != null && _profile != null && p != _profile) return;
            ApplyProfile();
        }

        int WheelCount()
        {
            int n = 0;
            foreach (var w in wheels) if (w != null && w.collider != null) n++;
            return n;
        }

        static float WorldRadius(WheelCollider wc)
        {
            if (wc == null) return 0.3f;
            var s = wc.transform.lossyScale;
            float sc = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z), 1e-4f);
            return wc.radius * sc;
        }

        float AverageWorldRadius()
        {
            float r = 0f; int n = 0;
            foreach (var w in wheels)
                if (w != null && w.collider != null) { r += WorldRadius(w.collider); n++; }
            return n > 0 ? r / n : 0.35f;
        }

        /// <summary>Front-to-rear axle distance in world metres (steering geometry for the lateral-acceleration steer limit).</summary>
        float ComputeWheelbase()
        {
            float lo = float.MaxValue, hi = float.MinValue; var f = Fwd;
            foreach (var w in wheels)
            {
                if (w == null || w.collider == null) continue;
                float d = Vector3.Dot(w.collider.transform.position, f);
                if (d < lo) lo = d;
                if (d > hi) hi = d;
            }
            return hi > lo ? Mathf.Clamp(hi - lo, 0.5f, 20f) : 2.5f;
        }

        float DownforceAt(float speed)
        {
            var p = _profile;
            float d = (p != null ? p.downforceCoeff : 0.12f) * speed * speed;
            if (p != null && p.downforceMaxAccel > 0f) d = Mathf.Min(d, p.downforceMaxAccel);
            return d;
        }

        /// <summary>Steer angle (degrees): speed falloff, then a lateral-acceleration cap, then rate smoothing.</summary>
        float ComputeSteerAngle(float steer, float v, float cap, float dt)
        {
            var p = _profile;
            float frac = Mathf.Clamp01(Mathf.Abs(v) / Mathf.Max(0.01f, cap));
            float power = p != null ? Mathf.Max(0.1f, p.steerFalloffPower) : 1f;
            float maxDeg = Mathf.Lerp(maxSteer, highSpeedSteer, Mathf.Pow(frac, power));
            if (p != null && p.maxLateralG > 0.01f)
            {
                float av = Mathf.Max(Mathf.Abs(v), 0.5f);
                float gEff = _lastG * (1f + Mathf.Max(0f, p.extraDownforceG)) + Mathf.Max(0f, p.groundGripAccel) + DownforceAt(av);
                float latDeg = Mathf.Atan(p.maxLateralG * gEff * _wheelbase / (av * av)) * Mathf.Rad2Deg;
                maxDeg = Mathf.Min(maxDeg, Mathf.Max(latDeg, 3f));
            }
            float target = steer * maxDeg;
            float rate = p != null ? p.steerRateDegPerSec : 0f;
            if (rate > 0.01f)
            {
                float step = rate * dt * (Mathf.Abs(target) < Mathf.Abs(_steerSmooth) ? 1.5f : 1f);
                _steerSmooth = Mathf.MoveTowards(_steerSmooth, target, step);
            }
            else _steerSmooth = target;
            return _steerSmooth;
        }

        /// <summary>Extra motor torque while climbing at low speed (slope measured along the drive direction from the wheel contact normals).</summary>
        float ClimbTorqueScale(float throttle, float v)
        {
            var p = _profile;
            if (p == null || p.climbTorqueBoost <= 1.001f || _groundWheels < 2) return 1f;
            float uphill = -Vector3.Dot(Fwd, _groundN) * Mathf.Sign(throttle);
            if (uphill <= 0f) return 1f;
            float slopeDeg = Mathf.Asin(Mathf.Clamp01(uphill)) * Mathf.Rad2Deg;
            float slope01 = Mathf.Clamp01(slopeDeg / Mathf.Max(1f, p.climbFullSlopeDeg));
            float fade = 1f - Mathf.Clamp01(Mathf.Abs(v) / Mathf.Max(1f, 0.7f * maxSpeed));
            return 1f + (p.climbTorqueBoost - 1f) * slope01 * fade;
        }

        float ScaleOf(WheelCollider wc)
        {
            var s = wc.transform.lossyScale;
            return Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z), 1e-4f);
        }

        /// <summary>World bounds of the actual tyre vertices. Renderer.bounds is the mesh's authored box, which on this wheel reaches ~0.3 m below the tread
        /// (that made the collider too big and the tyres hover). Falls back to Renderer.bounds when the mesh is not readable.</summary>
        static Bounds TightBounds(Renderer r)
        {
            var mf = r != null ? r.GetComponent<MeshFilter>() : null;
            var mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null || !mesh.isReadable) return r != null ? r.bounds : new Bounds();
            var m = mf.transform.localToWorldMatrix; var vs = mesh.vertices;
            if (vs.Length == 0) return r.bounds;
            var lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue); var hi = -lo;
            for (int i = 0; i < vs.Length; i++) { var v = m.MultiplyPoint3x4(vs[i]); lo = Vector3.Min(lo, v); hi = Vector3.Max(hi, v); }
            var b = new Bounds(); b.SetMinMax(lo, hi); return b;
        }

        float _wheelScaleApplied = 1f;
        /// <summary>Scales each wheel mesh about its own centre (the axle stays where it was authored); the collider radius is then read from the scaled mesh.</summary>

        float _bodyScaleApplied = 1f;
        /// <summary>Uniform runtime scale of the rover root (visuals, rig, seats). Prefab is not edited.</summary>
        void ApplyBodyScale()
        {
            float want = _profile != null ? Mathf.Clamp(_profile.bodyScale, 0.1f, 3f) : 1f;
            float ratio = want / Mathf.Max(1e-4f, _bodyScaleApplied);
            if (Mathf.Abs(ratio - 1f) < 1e-4f) return;
            transform.localScale *= ratio;
            _bodyScaleApplied = want;
            Physics.SyncTransforms();
        }

        /// <summary>While seated, ignore all collisions between the player and the rover so a 3rd-to-1st camera snap cannot shove the chassis.</summary>
        void IgnorePlayerRoverCollisions(bool ignore)
        {
            if (_player == null) return;
            var pc = _player.GetComponentsInChildren<Collider>(true);
            var rc = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < pc.Length; i++)
            {
                if (pc[i] == null) continue;
                for (int j = 0; j < rc.Length; j++)
                {
                    if (rc[j] == null) continue;
                    Physics.IgnoreCollision(pc[i], rc[j], ignore);
                }
            }
        }
        void ApplyWheelScale()
        {
            float want = _profile != null ? Mathf.Max(0.1f, _profile.wheelScale) : 1f;
            float ratio = want / _wheelScaleApplied;
            if (Mathf.Abs(ratio - 1f) < 1e-4f) return;
            foreach (var w in wheels)
            {
                if (w == null || w.visual == null) continue;
                var rs = w.visual.GetComponentsInChildren<Renderer>();
                if (rs.Length == 0) continue;
                var b = TightBounds(rs[0]); for (int i = 1; i < rs.Length; i++) b.Encapsulate(TightBounds(rs[i]));
                var centre = b.center;
                w.visual.localScale *= ratio;
                w.visual.position = centre + (w.visual.position - centre) * ratio;
            }
            _wheelScaleApplied = want;
            _pivotsBound = false;   // rest local positions changed
            Physics.SyncTransforms();
        }

        void AlignWheelCollidersToVisuals()
        {
            var p = _profile;
            float travel = p != null ? p.EffTravel : suspension;
            float target = p != null ? p.RestFraction : 0.5f;
            foreach (var w in wheels)
            {
                if (w == null || w.collider == null) continue;
                var vis = w.visual;
                if (vis == null) continue;
                var rend = vis.GetComponentInChildren<Renderer>();
                var b = rend != null ? TightBounds(rend) : new Bounds(vis.position, Vector3.one * 0.4f);
                float worldR = Mathf.Max(0.08f, b.extents.y);
                float sc = ScaleOf(w.collider);
                float groundOff = p != null ? Mathf.Clamp(p.wheelGroundOffset, -1f, 1f) : 0f;
                w.collider.radius = Mathf.Max(0.05f, worldR - groundOff) / sc;   // smaller collider = rover (and the visual tyre) rides lower by groundOff
                w.collider.suspensionDistance = travel / sc;
                w.collider.forceAppPointDistance = (p != null ? p.forceAppPointDistance : 0f) / sc;
                w.collider.mass = 25f;
                // Attachment sits above the visual centre so mid-travel matches the authored wheel.
                w.collider.transform.position = b.center + Vector3.up * (travel * target);
                w.collider.transform.rotation = Quaternion.LookRotation(Fwd.sqrMagnitude > 0.01f ? Fwd : transform.forward, Vector3.up);
            }
        }

        void ApplySuspensionSprings()
        {
            var p = _profile;
            if (p == null) return;
            int n = Mathf.Max(1, WheelCount());
            float sprung = mass / n;
            float susp = UpgradeMods().suspension;   // M4 suspension upgrade; targetPosition is left as authored
            float spring = (p.EffSpring > 0f ? p.EffSpring : sprung * 90f) * susp;
            float damper = p.EffDamper(sprung) * susp;
            float tgt = p.SpringTarget(sprung, PlanetGravity() + Mathf.Max(0f, p.groundGripAccel) / (1f + Mathf.Max(0f, p.extraDownforceG)));   // grip pressure counts as load so the rest ride height stays put
            foreach (var w in wheels)
            {
                if (w == null || w.collider == null) continue;
                w.collider.suspensionSpring = new JointSpring
                {
                    spring = spring,
                    damper = damper,
                    targetPosition = tgt
                };
            }
        }

        void ApplyHandlingFromProfile()
        {
            var p = _profile;
            if (p == null) { ApplyHandling(); return; }
            float grip = UpgradeMods().grip;   // M4 tire upgrade
            if (_rb != null) { _rb.mass = mass; _rb.angularDamping = p != null ? p.angularDamping : 2.2f; _rb.maxAngularVelocity = 3f; ApplyPitchInertia(); }
            foreach (var w in wheels)
            {
                if (w == null || w.collider == null) continue;
                var side = w.collider.sidewaysFriction;
                side.stiffness = p.sidewaysStiffness * grip; side.extremumSlip = 0.4f; side.asymptoteSlip = 0.8f;
                side.extremumValue = 1f; side.asymptoteValue = 0.75f;
                w.collider.sidewaysFriction = side;
                var fw = w.collider.forwardFriction;
                fw.stiffness = p.forwardStiffness * grip; fw.extremumSlip = 0.4f; fw.asymptoteSlip = 0.8f;
                fw.extremumValue = 1f; fw.asymptoteValue = 0.75f;
                w.collider.forwardFriction = fw;
            }
        }

        /// <summary>
        /// Bind each wheel to its authored P_Rover_Setup_* pivot (t217u: FLeft, FRight, LRear, RRear,
        /// with a fallback to older Left/Right names). Pivot positions are never written.
        /// </summary>
        void BindPivots()
        {
            _corners.Clear();
            _pivotsBound = true;
            foreach (var w in wheels)
            {
                if (w == null || w.visual == null) continue;
                var rr = w.visual.GetComponentInChildren<Renderer>();
                var c = new Corner { slot = w, wheel = w.visual, tyreCentreLocal = rr != null ? w.visual.InverseTransformPoint(TightBounds(rr).center) : Vector3.zero, wheelRestLocal = w.visual.localRotation, wheelRestLocalPos = w.visual.localPosition };
                Transform t = w.visual;
                while (t != null && t != transform)
                {
                    if (IsSetupPivot(t.name)) { c.pivot = t; c.pivotRestLocal = t.localRotation; break; }
                    t = t.parent;
                }
                _corners.Add(c);
            }
        }

        static bool IsSetupPivot(string name)
        {
            if (string.IsNullOrEmpty(name) || !name.StartsWith("P_Rover_Setup_")) return false;
            // Preferred (t217u) and legacy baked names.
            return name.IndexOf("FLeft", System.StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("FRight", System.StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("LRear", System.StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("RRear", System.StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Left", System.StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Right", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Live parked: stay non-kinematic, chassis on, concave meshes off, handbrake, optional snap to ground.</summary>
        void StartParkedPhysics(bool snap)
        {
            if (_rb == null) return;
            foreach (var mc in _concave) if (mc != null) mc.enabled = false;
            if (chassis != null) chassis.enabled = true;
            if (_rb.isKinematic) _rb.isKinematic = false;
            ApplyCom();
            ApplyPitchInertia();   // colliders are final now; the tensor from Awake time was ~(1,1,1) and got pinned
            foreach (var w in wheels)
            {
                if (w == null || w.collider == null) continue;
                w.collider.motorTorque = 0f;
                w.collider.brakeTorque = _brakeTorque * 1.4f;
                w.collider.steerAngle = 0f;
            }
            _rb.linearVelocity = Vector3.zero;
            _rb.angularVelocity = Vector3.zero;
            if (snap) SnapToGround();
            _rb.WakeUp();
            _settleTimer = 0f;
        }

        void StartDrivingPhysics()
        {
            if (_rb == null) return;
            foreach (var mc in _concave) if (mc != null) mc.enabled = false;
            if (chassis != null) chassis.enabled = true;
            _rb.isKinematic = false;
            _steerSmooth = 0f;
            ApplyCom();
            ApplyHandlingFromProfile();
            ApplySuspensionSprings();
            foreach (var w in wheels)
            {
                if (w == null || w.collider == null) continue;
                w.collider.motorTorque = 0f;
                w.collider.brakeTorque = 0f;
            }
            _rb.WakeUp();
        }

        void ApplyCom()
        {
            if (_rb == null) return;
            // Midway between the axles, then lowered and optionally shifted fore/aft (t224u).
            Vector3 mid = Vector3.zero; int n = 0;
            foreach (var w in wheels)
            {
                if (w == null || w.collider == null) continue;
                mid += w.collider.transform.position;
                n++;
            }
            if (n > 0) mid /= n;
            else mid = com != null ? com.position : transform.position;
            float down = _profile != null ? _profile.comDown : 0.55f;
            float fore = _profile != null ? _profile.comForeAft : 0f;
            mid += Vector3.down * down;
            mid += Fwd * fore;
            _rb.centerOfMass = transform.InverseTransformPoint(mid);
        }

        void ApplyPitchInertia()
        {
            if (_rb == null) return;
            float mul = _profile != null ? _profile.pitchInertia : 1.6f;
            _rb.ResetInertiaTensor();
            if (mul > 1.01f)
            {
                var it = _rb.inertiaTensor;
                it.x *= mul;
                _rb.inertiaTensor = it;
            }
        }

        void ApplyDriveState(bool driving)
        {
            // t861u: on a seamless planet make sure a collision patch is under the rover (and bound to it) BEFORE it is
            // re-simulated, then verify it is on top of that patch. No-op on flat scenes.
            if (Live && SpaceFlight.SeamlessSurface.Landed && SpaceFlight.SeamlessSurface.GroundReady)
            {
                SpaceFlight.SeamlessSurface.Track(RoverDirector.RoverAnchorKey, transform);
                SpaceFlight.SeamlessSurface.EnsureGround(transform.position, RoverDirector.RoverAnchorKey);
            }
            if (driving) StartDrivingPhysics();
            else StartParkedPhysics(true);
            SeamlessGroundGuard(true);
        }

        // ---------------------------------------------------------------- t861u: seamless-surface ground safety

        static RoverVehicle s_occupied;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetOccupied() => s_occupied = null;

        /// <summary>True while a player is anywhere in a live rover's board / drive / get-out sequence (seated in it), not
        /// only while driving like <see cref="AnySeated"/>.</summary>
        public static bool AnyOccupied => s_occupied != null && s_occupied.Live && s_occupied._state != State.Parked;

        float _guardLostSince = -1f;
        float _nextGroundEnsure;
        float _nextGuardLog;

        /// <summary>
        /// t861u: on a seamless planet the ground is a rolling collision patch, a single-sided triangle sheet rather than a
        /// solid TerrainCollider: a wheel or chassis that ends up under it (teleport, snap, depenetration push, a long frame)
        /// keeps falling and nothing pushes it back. Called by <see cref="RoverDirector"/> ~10x per second and after every
        /// parked / driving physics switch: re-requests a patch if one is missing under a wheel, and lifts the rover back on
        /// top if a wheel's suspension origin (or the chassis centre) is under the sheet. Body-agnostic; no-op on flat scenes
        /// and while the body is kinematic. Allocation-free unless it logs.
        /// </summary>
        public bool SeamlessGroundGuard(bool immediate)
        {
            if (!Live || _rb == null || _rb.isKinematic) return false;
            if (!SpaceFlight.SeamlessSurface.Landed || !SpaceFlight.SeamlessSurface.GroundReady) return false;
            float now = Time.unscaledTime;
            Vector3 radialUp = SpaceFlight.SeamlessSurface.UpAt(transform.position);
            float travel = _profile != null ? _profile.EffTravel : suspension;
            float rest = _profile != null ? _profile.RestFraction : 0.45f;
            int lost = 0, missed = 0;
            float lift = 0f;
            foreach (var w in wheels)
            {
                if (w == null || w.collider == null) continue;
                var attach = w.collider.transform.position;
                // Rays start 40 m above, so a wheel already under the sheet still finds its top face.
                if (!SpaceFlight.SeamlessSurface.TryGround(attach, 40f, 80f, out var hit)) { missed++; continue; }
                float groundHeight = Vector3.Dot(hit.point - attach, radialUp);
                if (groundHeight > -0.02f) lost++;
                lift = Mathf.Max(lift, groundHeight + WorldRadius(w.collider) + travel * (1f - rest));
            }
            if (chassis != null)
            {
                var c = chassis.bounds.center;
                if (SpaceFlight.SeamlessSurface.TryGround(c, 40f, 80f, out var ch) && Vector3.Dot(ch.point - c, radialUp) > 0f)
                {
                    lost += 2;
                    var e = chassis.bounds.extents;
                    float half = Mathf.Abs(radialUp.x) * e.x + Mathf.Abs(radialUp.y) * e.y + Mathf.Abs(radialUp.z) * e.z;
                    lift = Mathf.Max(lift, Vector3.Dot(ch.point - c, radialUp) + half);
                }
            }
            // A wheel with no patch below it (outside every patch; cutouts are holes on purpose and land here too): ask
            // for coverage now, with a synchronous cook as backstop at most once a second (cheap no-op when covered).
            if (missed > 0 && now >= _nextGroundEnsure)
            {
                _nextGroundEnsure = now + 1f;
                SpaceFlight.SeamlessSurface.RequestCoverage(RoverDirector.RoverAnchorKey);
                SpaceFlight.SeamlessSurface.EnsureGround(transform.position, RoverDirector.RoverAnchorKey);
            }
            if (lost == 0) { _guardLostSince = -1f; return false; }
            // One wheel briefly under (hard landing on a rock edge) gets 0.2 s to recover by itself; two or more, the
            // chassis, or a state switch (immediate) are recovered at once.
            bool recover = lost >= 2 || immediate || (_guardLostSince >= 0f && now - _guardLostSince > 0.2f);
            if (!recover) { if (_guardLostSince < 0f) _guardLostSince = now; return false; }
            _guardLostSince = -1f;
            float dy = Mathf.Max(0f, lift) + 0.15f;
            var p = transform.position + radialUp * dy;
            _rb.linearVelocity = Vector3.zero;
            _rb.angularVelocity = Vector3.zero;
            transform.position = p;
            _rb.position = p;
            Physics.SyncTransforms();
            SnapToGround();
            _rb.WakeUp();
            if (now >= _nextGuardLog)
            {
                _nextGuardLog = now + 5f;
                Debug.LogWarning($"[Xenoarch] Rover: {lost} wheel/chassis point(s) were under the surface collision patch; lifted {dy:0.00} m back onto the ground ({(immediate ? "state switch" : "guard")}).");
            }
            return true;
        }

        /// <summary>
        /// Raycast each wheel down and move the root so contacts sit at rest-suspension height.
        /// Does not move P_Rover_Setup_* pivot local positions.
        /// </summary>
        public void SnapToGround()
        {
            if (wheels == null || wheels.Count == 0) return;
            float travel = _profile != null ? _profile.EffTravel : suspension;
            float target = _profile != null ? _profile.RestFraction : 0.45f;
            Vector3 localUp = SpaceFlight.SeamlessSurface.Landed ? SpaceFlight.SeamlessSurface.UpAt(transform.position) : Vector3.up;
            // At rest the contact is roughly radius + travel * (1 - target) below the attachment,
            // which we aligned so the visual centre sits at travel * target below the attachment.
            float sum = 0f; int n = 0;
            foreach (var w in wheels)
            {
                if (w == null || w.collider == null) continue;
                var vis = w.visual;
                Vector3 origin = vis != null ? vis.position + localUp * 4f : w.collider.transform.position + localUp * 4f;
                var hits = Physics.RaycastAll(origin, -localUp, 20f, ~0, QueryTriggerInteraction.Ignore);
                System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
                RaycastHit hit = default; bool ok = false;
                foreach (var h in hits)
                {
                    if (h.collider.transform.IsChildOf(transform)) continue;
                    // t861u: ground only: never seat the wheels on the player's capsule or another moving body.
                    if (h.collider is CharacterController || (h.collider.attachedRigidbody != null && !h.collider.attachedRigidbody.isKinematic)) continue;
                    hit = h; ok = true; break;
                }
                if (!ok) continue;
                float worldR = WorldRadius(w.collider);
                // Rest centre of the wheel = the collider attach point minus the rest extension (NOT vis.position: the mesh pivot is not the wheel centre).
                Vector3 wheelPos = w.collider.transform.position - localUp * (travel * target);
                // Desired visual-centre height at rest: ground + radius (wheel sitting on terrain).
                sum += Vector3.Dot(hit.point - wheelPos, localUp) + worldR;
                n++;
            }
            if (n == 0) return;
            var tp = transform.position;
            tp += localUp * (sum / n);
            transform.position = tp;
            Physics.SyncTransforms();
            if (_rb != null && !_rb.isKinematic)
            {
                _rb.linearVelocity = Vector3.zero;
                _rb.angularVelocity = Vector3.zero;
            }
        }

        float PlanetGravity()
        {
            float mul = _profile != null ? _profile.gravityMultiplier : 1f;
            var body = SpaceFlight.SeamlessSurface.Body;
            if (SpaceFlight.SeamlessSurface.Landed && body != null)
            {
                if (body.environment != null && body.environment.gravity > 0.05f) return body.environment.gravity * mul;
                if (body.gravityG > 0f) return body.gravityG * 9.81f * mul;
            }
            var env = FindAnyObjectByType<EnvironmentDirector>();
            if (env != null && env.Current != null && env.Current.gravity > 0.05f)
                return env.Current.gravity * mul;
            if (_player != null && _player.gravity > 0.05f) return _player.gravity * mul;
            return 9.81f * mul;
        }

        bool AnyWheelGrounded()
        {
            foreach (var w in wheels)
                if (w != null && w.collider != null && w.collider.isGrounded) return true;
            return false;
        }

        void PhysicsTick()
        {
            if (!Live || _rb == null) return;
            if (_rb.isKinematic)
            {
                // Inert scene copies stay kinematic. Live rovers should not.
                return;
            }

            // Local planet up (SeamlessSurface.Up while landed on a seamless body, else world up). Gravity, downforce,
            // anti-flip, the air clamps and the self-right assist all work along it instead of a fixed Vector3.up.
            RefreshUp();
            var wup = _upAxis;
            float g = PlanetGravity();
            bool grounded = AnyWheelGrounded();
            var p = _profile;
            SelfRightSense(wup);   // tilt, wheel-contact normal, wheelie angle, and the start / stop of a righting attempt
            _rb.AddForce(-wup * g, ForceMode.Acceleration);
            _lastG = g;
            // While righting, the extra downforce is dropped so the lift can actually raise the rover off a wedge.
            if (grounded && !_righting && p != null && p.extraDownforceG > 0f)
                _rb.AddForce(-wup * (g * p.extraDownforceG), ForceMode.Acceleration);
            // Traction pressure along the surface normal (no slope-parallel component). Low-g moons have almost no tyre load otherwise.
            if (grounded && !_righting && p != null && p.groundGripAccel > 0f)
                _rb.AddForce(-(_groundWheels >= 2 ? _groundN : wup) * p.groundGripAccel, ForceMode.Acceleration);

            var vel = _rb.linearVelocity;
            var planar = Vector3.ProjectOnPlane(vel, wup);
            float downforce = (p != null ? p.downforceCoeff : 0.12f) * planar.sqrMagnitude;
            if (p != null && p.downforceMaxAccel > 0f) downforce = Mathf.Min(downforce, p.downforceMaxAccel);
            if (!_righting) _rb.AddForce(-wup * downforce, ForceMode.Acceleration);

            // Anti-flip (soft; fades in past ~11 degrees, none past ~78 degrees: SelfRightApply takes over when truly tipped)
            var up = transform.up;
            float upDot = Vector3.Dot(up, wup);
            if (upDot < 0.98f && upDot > 0.2f)
            {
                var correct = Vector3.Cross(up, wup);
                float tip = 1f - Mathf.Clamp01(upDot);
                float k = p != null ? p.antiFlip : 16f;
                _rb.AddTorque(correct * (tip * k), ForceMode.Acceleration);
            }
            SelfRightApply(wup, g);

            // Air control / launch clamp
            float maxUp = p != null ? p.maxAirUpSpeed : 5.5f;
            float maxDown = p != null ? p.maxAirDownSpeed : 14f;
            if (!grounded)
            {
                float air = p != null ? p.airborneDamping : 1.6f;
                vel = _rb.linearVelocity;
                float damp = Mathf.Exp(-air * Time.fixedDeltaTime);
                var vUp0 = wup * Vector3.Dot(vel, wup);
                _rb.linearVelocity = vUp0 + (vel - vUp0) * damp;
            }
            vel = _rb.linearVelocity;
            float vUp = Vector3.Dot(vel, wup);
            // The up-speed clamp stops hills launching the rover, but climbing a slope is upward speed too: skip it while rolling along the surface.
            bool onSurface = grounded && _groundWheels >= 2 && Mathf.Abs(Vector3.Dot(vel, _groundN)) < 3f;
            if (vUp > maxUp && !onSurface) vel -= wup * (vUp - maxUp);
            if (vUp < -maxDown) vel += wup * (-maxDown - vUp);
            _rb.linearVelocity = vel;

            ApplyAntiPitch(grounded);
            float rollK = p != null ? p.rollDamping : 0f;
            if (rollK > 0f) _rb.AddTorque(-transform.forward * (Vector3.Dot(_rb.angularVelocity, transform.forward) * rollK), ForceMode.Acceleration);

            bool parked = _state != State.Driving || !_powered;
            if (parked)
            {
                foreach (var w in wheels)
                {
                    if (w == null || w.collider == null) continue;
                    w.collider.motorTorque = 0f;
                    w.collider.brakeTorque = _brakeTorque * 1.4f;
                    w.collider.steerAngle = 0f;
                }
                vel = _rb.linearVelocity;
                if (grounded && SleepAllowed() && vel.magnitude < 0.15f && _rb.angularVelocity.magnitude < 0.15f)
                {
                    _settleTimer += Time.fixedDeltaTime;
                    if (_settleTimer > 0.4f)
                    {
                        _rb.linearVelocity = Vector3.zero;
                        _rb.angularVelocity = Vector3.zero;
                        _rb.Sleep();
                    }
                }
                else _settleTimer = 0f;
            }
        }

        void ClampPlanarSpeed(float cap)
        {
            if (_rb == null || _rb.isKinematic) return;
            var vel = _rb.linearVelocity;
            var planar = new Vector3(vel.x, 0f, vel.z);
            if (planar.magnitude > cap)
            {
                planar = planar.normalized * cap;
                vel.x = planar.x;
                vel.z = planar.z;
                _rb.linearVelocity = vel;
            }
        }

        void SyncSuspensionAndWheels()
        {
            if (!_pivotsBound || _corners.Count == 0) BindPivots();
            float dt = Time.deltaTime;
            foreach (var c in _corners)
            {
                if (c.slot == null || c.slot.collider == null || c.wheel == null) continue;
                var wc = c.slot.collider;
                wc.GetWorldPose(out var posePos, out var poseRot);

                c.wheel.localPosition = c.wheelRestLocalPos;   // undo last frame's tyre-to-pose correction before the arm is swung
                // Rotate the authored setup pivot so the wheel tracks the collider, without moving the pivot.
                if (c.pivot != null)
                {
                    c.pivot.localRotation = c.pivotRestLocal;
                    Vector3 pivotPos = c.pivot.position;
                    Vector3 restWheel = c.wheel.position;
                    Vector3 axis = c.pivot.right;
                    if (axis.sqrMagnitude < 1e-6f) axis = transform.right;
                    Vector3 from = Vector3.ProjectOnPlane(restWheel - pivotPos, axis);
                    Vector3 to = Vector3.ProjectOnPlane(posePos - pivotPos, axis);
                    if (from.sqrMagnitude > 1e-6f && to.sqrMagnitude > 1e-6f)
                    {
                        float ang = Vector3.SignedAngle(from, to, axis);
                        ang = Mathf.Clamp(ang, -35f, 35f);
                        c.pivot.rotation = Quaternion.AngleAxis(ang, axis) * c.pivot.rotation;
                    }
                }

                // The arm only swings on an arc; put the tyre exactly on the collider pose so there is never a gap to the ground.
                if (c.pivot != null)
                {
                    var cur = c.wheel.TransformPoint(c.tyreCentreLocal);
                    var resid = posePos - cur;
                    if (resid.sqrMagnitude < 0.25f * 0.25f) c.wheel.position += resid;
                }

                // Spin and (front) steer on the wheel mesh itself, around its own axle — not RotateAround of bounds (wobble).
                if (Mathf.Abs(wc.rpm) > 0.01f) c.spin += wc.rpm * 6f * dt; // rpm * 360 * dt / 60
                var spin = Quaternion.AngleAxis(c.spin, Vector3.right);
                if (c.slot.front)
                {
                    var steer = Quaternion.AngleAxis(wc.steerAngle, Vector3.up);
                    c.wheel.localRotation = c.wheelRestLocal * steer * spin;
                }
                else c.wheel.localRotation = c.wheelRestLocal * spin;
            }
        }

        void ApplyAntiPitch(bool grounded)
        {
            if (!grounded || _rb == null || _state != State.Driving || !_powered) { _prevFwdVel = _rb != null ? Vector3.Dot(_rb.linearVelocity, Fwd) : 0f; return; }
            var p = _profile;
            var right = transform.right;
            // Right-hand rule about +right turns up toward forward, i.e. a positive rate is the nose going DOWN.
            float pitchRate = Vector3.Dot(_rb.angularVelocity, right);
            float noseUpRate = -pitchRate;
            float damp = p != null ? p.antiPitch : 18f;
            if (damp > 0f) _rb.AddTorque(-right * pitchRate * damp, ForceMode.Acceleration);

            float dt = Time.fixedDeltaTime;
            float vNow = Vector3.Dot(_rb.linearVelocity, Fwd);
            float longAcc = dt > 1e-5f ? (vNow - _prevFwdVel) / dt : 0f;
            _prevFwdVel = vNow;
            float accMag = Mathf.Min(Mathf.Abs(longAcc), 25f);
            bool braking = (vNow > 0.2f && longAcc < -0.4f) || (vNow < -0.2f && longAcc > 0.4f);
            bool accel = !braking && accMag > 0.4f && Mathf.Abs(vNow) > 0.05f;
            float noseDown = 0f;
            if (accel) noseDown += (p != null ? p.antiSquat : 10f) * accMag;
            if (braking)
            {
                float dive = p != null ? p.antiDive : 16f;
                // Always a little nose-down on the brakes (real dive). If the nose is rising, fight it hard.
                noseDown += dive * 0.35f * accMag;
                if (noseUpRate > 0f) noseDown += dive * noseUpRate;
            }
            // +right torque = nose down (the old -right lifted the nose, which is why anti-squat / anti-dive "lifted the rear").
            if (noseDown > 0f) _rb.AddTorque(right * noseDown, ForceMode.Acceleration);
        }

        void HideDriverArms()
        {
            var arms = _player != null ? _player.GetComponentInChildren<FirstPersonArms>(true) : null;
            if (arms == null) return;
            bool tool = false;
            var held = _player.GetComponentInChildren<HeldToolVisuals>(true);
            if (held != null) tool = held.HasTool;
            // 3rd person: always hide arms and the held tool. 1st person: show them only while a tool is equipped.
            arms.ForcedHidden = _state == State.Driving && (ThirdPerson || !tool);
        }

        void ClearDriverArms()
        {
            var arms = _player != null ? _player.GetComponentInChildren<FirstPersonArms>(true) : null;
            if (arms != null) arms.ForcedHidden = false;
        }

        void TickCameraZoom()
        {
            if (_state != State.Driving || !ThirdPerson || _player == null) return;
            if (!_player.InputEnabled || UIState.BlocksGameplay) return;
            var mouse = Mouse.current;
            if (mouse == null) return;
            float scroll = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(scroll) < 0.01f) return;
            int next = Mathf.Clamp(_zoomStep + (scroll > 0f ? -1 : 1), 0, 2);
            if (next == _zoomStep) return;
            _zoomStep = next;
            PlayerPrefs.SetInt(ZoomPref, _zoomStep);
            if (_profile != null) _profile.DistanceForZoom(_zoomStep, out chaseDistance, out chaseHeight);
            else { chaseDistance = _zoomStep == 0 ? 8f : _zoomStep == 2 ? 22f : 14f; chaseHeight = _zoomStep == 0 ? 3.2f : _zoomStep == 2 ? 6.8f : 4.8f; }
        }

        void ApplySeatLookForCamera()
        {
            if (_player == null) return;
            // Symmetric around rover forward (LookYaw). 1st person stays ±80; follow cam gets a wider, still-symmetric orbit.
            if (ThirdPerson) _player.EnableSeatLook(LookYaw, 160f, 55f, 60f);
            else _player.EnableSeatLook(LookYaw, 80f, 55f, 60f);
        }

        float WheelContactBelowRoot()
        {
            float low = float.MaxValue;
            foreach (var w in wheels)
            {
                if (w == null || w.collider == null) continue;
                float y = w.collider.transform.position.y - WorldRadius(w.collider) - (_profile != null ? _profile.EffTravel * (1f - _profile.RestFraction) : suspension * 0.5f);
                if (y < low) low = y;
            }
            return low == float.MaxValue ? 0f : transform.position.y - low;
        }

        void RefreshSeatedFlags()
        {
            AnySeated = Live && _state == State.Driving;
            if (_state == State.Parked && s_occupied == this) s_occupied = null;
            SeatedRover = AnySeated ? this : (SeatedRover == this ? null : SeatedRover);
            ChaseActive = AnySeated && ThirdPerson;
        }
    }
}
