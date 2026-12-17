using System.Collections;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.UI;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Tony's Moon hybrid landing: the ship or shuttle auto-lands when it descends to within AutoLandClearanceM of the rendered
    /// surface (SpaceDocking.TickProximityLanding; no key), and Space lifts off while the helm is held. Descent samples the Planet Forge / close-up height so the landing skids rest on the
    /// visual ground. The entry veil is not replayed. The airlock walks the player out beside the hull onto the real surface.
    /// Takeoff lifts off that same surface. Does not use the shuttle or a fixed pad.
    /// </summary>
    public sealed class TonysMoonLanding : MonoBehaviour
    {
        public static TonysMoonLanding Instance { get; private set; }
        /// <summary>The MOTHERSHIP is touched down on Tony's Moon (landed frame, ramp, airlock). Never set by the shuttle (t1052u).</summary>
        public static bool IsTouchedDown { get; private set; }
        /// <summary>t1052u: the flown SHUTTLE is touched down. The mothership keeps holding orbit; the two states are separate.</summary>
        public static bool ShuttleTouchedDown { get; private set; }
        /// <summary>The craft being flown (mothership or shuttle) is touched down.</summary>
        public static bool AnyTouchedDown => IsTouchedDown || ShuttleTouchedDown;
        /// <summary>The player is outside the ship: the legacy airlock visit, or off Mark_1's deck via the boarding ramp (t766).</summary>
        public static bool IsOnSurface => TonysMoonVisit.IsActive || TonysMoonLandedFrame.PlayerOffShip;
        public static bool IsDescending => Instance != null && Instance._busy;
        public static float LandingLatitude { get; private set; }
        public static float LandingLongitude { get; private set; }
        /// <summary>Rendered surface radius (metres) at the touchdown point, including Planet Forge displacement.</summary>
        public static float LandingSurfaceRadius { get; private set; }

        public static float AutoLandMaxAltitudeM
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float m = s != null && s.approachScale != null ? s.approachScale.autoLandMaxAltitudeM : 500f;
                return Mathf.Max(5f, m);
            }
        }

        public static float TouchdownClearanceM
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float m = s != null && s.approachScale != null ? s.approachScale.touchdownClearanceM : 3f;
                return Mathf.Clamp(m, 0.5f, 20f);
            }
        }


        /// <summary>Skid-to-ground contact tolerance after measuring the lowest landing-gear point (0-0.25 m). The old 3 m hover clearance is treated as the new default.</summary>
        public static float SkidContactToleranceM
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float m = s != null && s.approachScale != null ? s.approachScale.touchdownClearanceM : 0.15f;
                // The authored field is still the old 3 m hover clearance (clamped to >= 0.5 in the asset).
                // That must not lift the pads off the ground; only a hairline contact tolerance is used here.
                if (m > 0.25f) m = 0.02f;
                return Mathf.Clamp(m, 0f, 0.05f);
            }
        }

        /// <summary>Distance from the 3P ship pivot down to the lowest skid, along ship-local up.</summary>
        public static float MeasureSkidOffset()
        {
            var builder = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Builder : null;
            var ship = builder != null ? builder.ShipModel : null;
            if (ship == null)
                return builder != null ? Mathf.Clamp(builder.ShipModelBottom, 0.5f, 12f) : TonysMoonIds.ShipHover;

            if (ShuttleFlight.IsFlownCraft)
            {
                float gear = ShuttleFootSettle.MeasurePivotToFeet(ship, ship.up);
                if (gear > 0.05f) return Mathf.Clamp(gear, 0.2f, 12f);
            }
            float skid = 0f;
            bool any = false;
            var renderers = ship.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.enabled) continue;
                var b = r.localBounds;
                var c = b.center;
                var e = b.extents;
                for (int k = 0; k < 8; k++)
                {
                    var lp = c + new Vector3((k & 1) != 0 ? e.x : -e.x, (k & 2) != 0 ? e.y : -e.y, (k & 4) != 0 ? e.z : -e.z);
                    var shipLocal = ship.InverseTransformPoint(r.transform.TransformPoint(lp));
                    float depth = -shipLocal.y;
                    if (!any || depth > skid) { skid = depth; any = true; }
                }
            }
            return any ? Mathf.Clamp(skid, 0.2f, 12f) : Mathf.Clamp(builder.ShipModelBottom, 0.5f, 12f);
        }

        /// <summary>Highest displaced surface radius under a small rectangle around the hull, so a slope cannot swallow a skid.</summary>
        public static float FootprintSurfaceRadius(Vector3 dir, Quaternion landRot)
        {
            if (dir.sqrMagnitude < 1e-8f) dir = Vector3.up;
            dir.Normalize();
            var up = landRot * Vector3.up;
            if (up.sqrMagnitude < 1e-8f) up = dir;
            up.Normalize();
            var east = Vector3.ProjectOnPlane(landRot * Vector3.right, up);
            var north = Vector3.ProjectOnPlane(landRot * Vector3.forward, up);
            if (east.sqrMagnitude < 1e-6f) east = Vector3.Cross(up, Vector3.forward);
            if (north.sqrMagnitude < 1e-6f) north = Vector3.Cross(east.normalized, up);
            east.Normalize();
            north.Normalize();
            var builder = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Builder : null;
            float halfW = builder != null ? Mathf.Clamp(builder.ShipModelHalfWidth, 1f, 40f) : 8f;
            float halfL = builder != null ? Mathf.Clamp(builder.ShipModelRadius * 0.65f, halfW, 50f) : 12f;
            float best = SampledSurfaceRadius(dir);
            float R = best > 100f ? best : Mathf.Max(1000f, TonysMoonApproach.CloseUpRadiusMeters);
            float[] es = { 0f, -halfW, halfW };
            float[] ns = { 0f, -halfL, halfL };
            for (int i = 0; i < es.Length; i++)
            {
                for (int j = 0; j < ns.Length; j++)
                {
                    if (es[i] == 0f && ns[j] == 0f) continue;
                    var worldDir = (dir * R + east * es[i] + north * ns[j]).normalized;
                    float r = SampledSurfaceRadius(worldDir);
                    if (r > best) best = r;
                }
            }
            return best;
        }

        /// <summary>World radius of the ship pivot at touchdown: max footprint surface + skid offset + contact tolerance.</summary>
        static float _shuttleSeatedClearance = -1f;
        readonly System.Collections.Generic.List<Vector3> _naturalGear = new System.Collections.Generic.List<Vector3>(4);
        bool _naturalLanding;

        bool TryFitNaturalLanding(Vector3 up, ref Quaternion rotation)
        {
            const float maxSlope = 12f;
            const float maxGearGap = 0.35f;
            var ship = TonysMoonLandedFrame.FindShip();
            if (TonysMoonPlanetForgeHook.SampleSurfaceRadius == null)
            { TraceLanding("gear fit rejected: surface sampler unavailable"); return false; }
            int gearCount = ShipRampGeometry.GearFeet(ship, _naturalGear);
            if (gearCount < 3) { TraceLanding("gear fit rejected: fewer than three gear points (" + gearCount + ")"); return false; }
            var inverse = Quaternion.Inverse(ship.rotation);
            var right = rotation * Vector3.right;
            var forward = rotation * Vector3.forward;
            float radius = SampledSurfaceRadius(up);
            Vector3 centre = up * radius;
            float meanX = 0f, meanZ = 0f, meanH = 0f;
            var heights = new float[_naturalGear.Count];
            for (int i = 0; i < _naturalGear.Count; i++)
            {
                var foot = inverse * (_naturalGear[i] - ship.position);
                _naturalGear[i] = foot;
                var sample = (centre + right * foot.x + forward * foot.z).normalized;
                heights[i] = Vector3.Dot(sample * SampledSurfaceRadius(sample) - centre, up) - foot.y;
                meanX += foot.x; meanZ += foot.z; meanH += heights[i];
            }
            var docking = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Docking : null;
            if (docking != null && docking.landingDiagnostics)
            {
                var details = new System.Text.StringBuilder("[LandingDiag] gear sample centerRadius=");
                details.Append(radius.ToString("0.000")).Append("m points=").Append(heights.Length);
                for (int i = 0; i < heights.Length; i++)
                    details.Append(" [").Append(i).Append(" x=").Append(_naturalGear[i].x.ToString("0.00"))
                        .Append(" z=").Append(_naturalGear[i].z.ToString("0.00"))
                        .Append(" footY=").Append(_naturalGear[i].y.ToString("0.00"))
                        .Append(" requiredPivotHeight=").Append(heights[i].ToString("0.000")).Append("m]");
                Debug.Log(details.ToString());
            }
            meanX /= heights.Length; meanZ /= heights.Length; meanH /= heights.Length;
            float xx = 0f, xz = 0f, zz = 0f, xh = 0f, zh = 0f;
            for (int i = 0; i < heights.Length; i++)
            {
                float x = _naturalGear[i].x - meanX, z = _naturalGear[i].z - meanZ, h = heights[i] - meanH;
                xx += x * x; xz += x * z; zz += z * z; xh += x * h; zh += z * h;
            }
            float determinant = xx * zz - xz * xz;
            if (determinant <= 0.001f) { TraceLanding("gear fit rejected: degenerate footprint determinant=" + determinant.ToString("0.000000")); return false; }
            float slopeX = (zz * xh - xz * zh) / determinant;
            float slopeZ = (xx * zh - xz * xh) / determinant;
            var normal = (up - right * slopeX - forward * slopeZ).normalized;
            float slope = Vector3.Angle(up, normal);
            if (docking != null && docking.landingDiagnostics)
                Debug.Log($"[LandingDiag] fitted slope={slope:0.000}deg limit={maxSlope:0.000}deg determinant={determinant:0.000000}");
            if (slope > maxSlope) { TraceLanding("gear fit rejected: slope limit"); return false; }

            var fitted = Quaternion.LookRotation(Vector3.ProjectOnPlane(forward, normal), normal);
            NaturalGearRadii(up, fitted, out float low, out float high);
            if (docking != null && docking.landingDiagnostics)
                Debug.Log($"[LandingDiag] fitted gear radius low={low:0.000}m high={high:0.000}m spread={high - low:0.000}m limit={maxGearGap:0.000}m");
            if (high - low > maxGearGap) { TraceLanding("gear fit rejected: gear-gap limit"); return false; }
            rotation = fitted;
            Debug.Log($"[Xenoarch] Natural landing: fitted {heights.Length} gear points, slope {slope:0.0}°, gear height spread {high - low:0.00} m.");
            return true;
        }

        void NaturalGearRadii(Vector3 up, Quaternion rotation, out float low, out float high)
        {
            low = float.PositiveInfinity;
            high = float.NegativeInfinity;
            float radius = SampledSurfaceRadius(up);
            foreach (var foot in _naturalGear)
            {
                var offset = rotation * foot;
                var horizontal = Vector3.ProjectOnPlane(offset, up);
                var ray = (up * radius + horizontal).normalized;
                float pivot = Vector3.Dot(ray, up) * SampledSurfaceRadius(ray) - Vector3.Dot(offset, up);
                low = Mathf.Min(low, pivot);
                high = Mathf.Max(high, pivot);
            }
        }

        public static float TouchdownRadius(Vector3 dir, Quaternion landRot)
        {
            if (Instance != null && Instance._naturalLanding)
            {
                Instance.NaturalGearRadii(dir.normalized, landRot, out _, out float high);
                return high + SkidContactToleranceM;
            }
            float surface = FootprintSurfaceRadius(dir, landRot);
            if (ShuttleTouchedDown && _shuttleSeatedClearance >= 0f)
                return surface + _shuttleSeatedClearance;
            return surface + MeasureSkidOffset() + SkidContactToleranceM;
        }

        public static float TakeoffHoverHeightM
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float m = s != null && s.approachScale != null ? s.approachScale.takeoffHoverHeightM : 12f;
                return Mathf.Clamp(m, 4f, 80f);
            }
        }

        static float TakeoffSeconds
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                return s != null && s.approachScale != null ? Mathf.Clamp(s.approachScale.takeoffSeconds, 0.5f, 6f) : 1.8f;
            }
        }

        static float TouchdownSeconds
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                return s != null && s.approachScale != null ? Mathf.Clamp(s.approachScale.touchdownSeconds, 1f, 6f) : 2.5f;
            }
        }

        /// <summary>Displaced close-up surface radius along a direction from the moon's centre, in metres.</summary>
        public static float SampledSurfaceRadius(Vector3 dirFromCentre)
        {
            if (dirFromCentre.sqrMagnitude < 1e-8f) dirFromCentre = Vector3.up;
            var sample = TonysMoonPlanetForgeHook.SampleSurfaceRadius;
            if (sample != null)
            {
                float r = sample(dirFromCentre.normalized);
                if (r > 100f) return r;
            }
            return TonysMoonApproach.CloseUpRadiusMeters;
        }

        /// <summary>Altitude of the ship above the rendered lunar surface, in metres (negative if below).</summary>
        public static bool TryAltitude(SpaceAnchor anchor, out float altitudeM)
        {
            altitudeM = float.PositiveInfinity;
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null || anchor == null) return false;
            var radial = d.Origin.Focus - anchor.position;
            if (radial.SqrMagnitude < 1.0) return false;
            float surface = SampledSurfaceRadius(radial.Normalized.ToVector3());
            altitudeM = (float)(radial.Magnitude - surface);
            return true;
        }

        public static bool IsWithinAutoLandRange(SpaceAnchor anchor) =>
            TryAltitude(anchor, out float alt) && alt <= AutoLandMaxAltitudeM;

        // ---- proximity auto-land (no G press) and Space takeoff. SpaceDocking drives the triggers; the descent / takeoff below are unchanged.
        /// <summary>Auto-land fires once the lowest landing skid is within this many metres of the rendered surface (while descending and slow).</summary>
        public const float AutoLandClearanceM = 7f;
        /// <summary>After a takeoff or touchdown the craft must climb this far above the trigger height before auto-land re-arms (the 12 m takeoff hover never re-lands).</summary>
        public const float AutoLandRearmMarginM = 4f;
        /// <summary>Faster than this sideways (m/s) and a low pass never auto-lands.</summary>
        public const float AutoLandMaxHorizontalMps = 20f;
        /// <summary>Descent rate (m/s) that counts as "descending" when the move-down key is not held.</summary>
        public const float AutoLandMinDescentMps = 0.5f;
        /// <summary>Presses of the takeoff key this soon after touchdown are ignored.</summary>
        public const float TakeoffCooldownSeconds = 1f;

        /// <summary>True once the craft has been above the re-arm height since its last touchdown / takeoff.</summary>
        public static bool AutoLandArmed { get; set; }
        static float _touchdownAt = -100f;
        static float _gearCacheAt = -100f, _gearCache = 2f;
        static bool _gearCacheShuttle;

        public static bool TakeoffCooldownOver => Time.unscaledTime - _touchdownAt >= TakeoffCooldownSeconds;

        /// <summary>Pivot-to-skid depth of the craft being flown (existing MeasureSkidOffset / ship belly), cached for a second.</summary>
        static float CachedGearDepth()
        {
            bool sh = ShuttleFlight.IsFlownCraft;
            if (sh != _gearCacheShuttle || Time.unscaledTime - _gearCacheAt > 1f)
            {
                _gearCacheShuttle = sh;
                _gearCacheAt = Time.unscaledTime;
                var b = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Builder : null;
                _gearCache = Mathf.Max(MeasureSkidOffset(), b != null ? Mathf.Clamp(b.ShipModelBottom, 0.5f, 12f) : 0.5f);
            }
            return _gearCache;
        }

        /// <summary>Pivot altitude (the AGL the HUD shows) at which auto-land triggers: skid depth + <see cref="AutoLandClearanceM"/>.</summary>
        public static float AutoLandTriggerPivotAglM => CachedGearDepth() + AutoLandClearanceM;
        public static float AutoLandRearmPivotAglM => AutoLandTriggerPivotAglM + AutoLandRearmMarginM;

        static void MarkLandedOrLifted()
        {
            _touchdownAt = Time.unscaledTime;
            AutoLandArmed = false;
        }

        public static bool IsBody(CelestialBodyDefinition b) => b != null && IsBody(b.Id);
        public static bool IsBody(string bodyId)
        {
            if (TonysMoonIds.IsBody(bodyId) || bodyId == ProtoB2130.BodyId) return true;
            var body = XenoarchRuntime.Session?.Exploration?.Galaxy?.FindBody(bodyId);
            return SphericalBodyProfile.TryCreate(body, out _);
        }

        bool _busy;
        float _nextClamp;
        Canvas _fadeCanvas;
        Image _fade;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (Instance != null) return;
            var host = SpaceFlightDirector.Instance != null
                ? SpaceFlightDirector.Instance.gameObject
                : new GameObject("[Tony's Moon Landing]");
            if (host.GetComponent<TonysMoonLanding>() == null)
                host.AddComponent<TonysMoonLanding>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        /// <param name="keepHelm">Proximity auto-land: stay at the helm after touchdown so Space can take off again (R hands the helm back).</param>
        public static bool BeginDescent(CelestialBodyDefinition body, SpaceAnchor anchor, bool keepHelm = false)
        {
            if (!IsBody(body) || anchor == null) { TraceLanding("descent rejected: body or anchor"); return false; }
            var self = Instance;
            if (self == null)
            {
                Boot();
                self = Instance;
            }
            if (self == null || self._busy || AnyTouchedDown) { TraceLanding("descent rejected: unavailable, busy, or already landed"); return false; }
            if (ShipLanding.Running) { TraceLanding("descent rejected: other landing running"); return false; }
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null || d.Pilot == null) { TraceLanding("descent rejected: flight context unavailable"); return false; }
            var block = BodyGates.LandingBlock(XenoarchRuntime.Session, body);
            if (block != null) { TraceLanding("descent rejected by body gate: " + block); Toast.Show(block, 5f); return false; }
            if (!TryAltitude(anchor, out float alt) || alt > AutoLandMaxAltitudeM)
            {
                TraceLanding("descent rejected: altitude unavailable or above maximum", alt);
                Toast.Show($"Descend below {AutoLandMaxAltitudeM:0} m to land", 4f);
                return false;
            }
            self.StartCoroutine(self.Descent(body, anchor, keepHelm));
            return true;
        }

        static void TraceLanding(string reason, float altitude = float.NaN)
        {
            var docking = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Docking : null;
            if (docking != null && docking.landingDiagnostics) docking.TraceLandingEvent(reason, false, altitude);
        }

        public static bool BeginTakeoff()
        {
            var self = Instance;
            if (self == null || self._busy || !AnyTouchedDown) return false;
            if (IsOnSurface)
            {
                Toast.Show(ShuttleFlight.IsFlownCraft ? "Board the shuttle before takeoff (aim at it and press E)." : "Return to the ship before takeoff.", 4f);
                return false;
            }
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Pilot == null || !d.Pilot.Controlling)
            {
                Toast.Show("Press R to take the helm, then Space to take off.", 4f);
                return false;
            }
            // t814: do not auto-raise an open (or still-closing) ramp and lift off — ask the player to close it first.
            var hinge = ShipRampHinge.Instance;
            if (hinge != null && !hinge.IsClosed && !ShuttleFlight.IsFlownCraft)   // the shuttle has no ramp (and never the mothership's ramp check)
            {
                Toast.Show("Close the boarding ramp before takeoff.", 4f);
                return false;
            }
            self.StartCoroutine(self.Takeoff());
            return true;
        }

        public static bool TryExitAirlock()
        {
            if (!IsTouchedDown || !IsBody(XenoarchRuntime.Session?.Exploration?.CurrentBody)) return false;
            if (IsOnSurface) return false;
            return TonysMoonVisit.Enter();
        }

        /// <summary>Leave the touched-down state without a takeoff (return to the mothership, or a recall mid-park).</summary>
        public static void ClearTouchedDown()
        {
            if (ShuttleTouchedDown)
            {
                // t1052u: the flown shuttle's touchdown only. The mothership's own landed state (if any) is untouched.
                TonysMoonLandedFrame.End();
                ShuttleTouchedDown = false;
                _shuttleSeatedClearance = -1f;
                if (!IsTouchedDown) LandingSurfaceRadius = 0f;
                return;
            }
            TonysMoonLandedFrame.End();
            IsTouchedDown = false;
            if (Instance != null) Instance._naturalLanding = false;
            LandingSurfaceRadius = 0f;
            XenoarchRuntime.Session?.Exploration?.SetLanded(false, false);
        }

        /// <summary>Re-enter the landed state after a save load (or a parked-shuttle restore) at the current focus pose. Does not replay the descent.</summary>
        public static bool RestoreTouchedDown(bool shuttle = false)
        {
            var d = SpaceFlightDirector.Instance;
            var o = d != null ? d.Origin : null;
            if (d == null || o == null || d.Builder == null) return false;
            if (!IsBody(XenoarchRuntime.Session?.Exploration?.CurrentBody)) return false;
            if (Instance == null) Boot();
            if (Instance == null || Instance._busy) return false;
            if (!d.Builder.TryGetBodyPosition(TonysMoonApproach.ActiveBodyId, out var centre, out _)) return false;
            d.Builder.Bodies.TryGetValue(TonysMoonApproach.ActiveBodyId, out var anchor);
            var radial = o.Focus - centre;
            if (radial.SqrMagnitude < 1.0) return false;
            var dir = radial.Normalized.ToVector3();
            SurfaceCoord(Quaternion.Inverse(MoonFrameRotation(anchor)) * dir, out float lat, out float lon);
            LandingLatitude = lat;
            LandingLongitude = lon;
            float surfaceR = SampledSurfaceRadius(dir);
            if (surfaceR < 100f) surfaceR = (float)radial.Magnitude;
            LandingSurfaceRadius = surfaceR;
            TonysMoonWorld.Ensure();
            var landRot = o.FocusRotation;
            var x = XenoarchRuntime.Session?.Exploration;
            if (shuttle)
            {
                // t1052u: a parked SHUTTLE came back; the mothership state is not touched.
                ShuttleTouchedDown = true;
                if (d.Mode != SpaceFlightMode.Docked) d.SetMode(SpaceFlightMode.Docked);
                d.Builder.EnsureShipModel(SpaceFlightSettings.Active);
                d.Builder.ShowShipModel(true);
                d.Builder.PoseShipModel(o.FocusWorld, landRot, Quaternion.identity);
                SettleTouchedCraft(o, d, anchor, dir, landRot, shuttleCraft: true);
                MarkLandedOrLifted();
                Debug.Log($"[Shuttle] Touchdown restored on {TonysMoonApproach.ActiveBodyName} (lat {lat:0.00}, lon {lon:0.00}, surface radius {surfaceR:0.0} m); mothership landed={x?.Ship.landed}.");
                return true;
            }
            IsTouchedDown = true;
            x?.SetLanded(true, false);
            if (d.Mode != SpaceFlightMode.Docked) d.SetMode(SpaceFlightMode.Docked);
            d.Builder.EnsureShipModel(SpaceFlightSettings.Active);
            d.Builder.ShowShipModel(true);
            d.Builder.PoseShipModel(o.FocusWorld, landRot, Quaternion.identity);
            TonysMoonLandedFrame.Begin();
            d.StoreShipPose();
            MarkLandedOrLifted();
            return true;
        }

        IEnumerator Descent(CelestialBodyDefinition body, SpaceAnchor anchor, bool keepHelm)
        {
            _busy = true;
            _shuttleSeatedClearance = -1f;
            // t1052u: which craft is landing? The shuttle must never mark the MOTHERSHIP landed (state, pose, frame, IsTouchedDown).
            bool shuttleCraft = ShuttleFlight.IsFlownCraft;
            _naturalLanding = false;
            var d = SpaceFlightDirector.Instance;
            var o = d.Origin;
            var p = d.Pilot;
            var from = o.Focus;
            var fromRot = o.FocusRotation;
            var centre = anchor.position;
            var start = from;
            var startRot = fromRot;
            string nearToast = null;
            if (body != null && ShuttleFlight.TryShiftLandingNearParked(body.Id, centre, from, fromRot, out var shifted, out nearToast))
                from = shifted;
            var radial = (from - centre);
            if (radial.SqrMagnitude < 1.0) radial = new SpaceVector3d(0, 1, 0);
            var dir = radial.Normalized;
            // Already inside the close-up shell when auto-land starts; never replay the atmosphere/entry veil.
            TonysMoonApproach.Instance?.EnsureClose(playFx: false);
            PlanetaryPerfTelemetry.SetPhase("descent");
            // Point the LOD observers at this site. Heights come from the authoritative SGT function (LOD-independent),
            // so no synchronous LOD passes are needed here any more.
            var prepare = TonysMoonPlanetForgeHook.PrepareSurfaceQuery;
            if (prepare != null) prepare();
            // The shuttle retains its existing pad path. The ship fits its gear to the natural ground.
            bool padRebuilt = false;
            var padCfg = SpaceFlightSettings.Active != null ? SpaceFlightSettings.Active.approachScale : null;
            if (shuttleCraft && padCfg != null && padCfg.landingPadEnabled && TonysMoonPlanetForgeHook.EnsureLandingPad != null)
            {
                try { padRebuilt = TonysMoonPlanetForgeHook.EnsureLandingPad(dir.ToVector3(), padCfg.landingPadFlatRadiusM, padCfg.landingPadBlendRadiusM); }
                catch (System.Exception e) { Debug.LogWarning("[Xenoarch] Landing pad failed: " + e.Message); }
            }
            yield return null;
            yield return null;
            if (padRebuilt) { yield return null; yield return null; }
            if (prepare != null) prepare();
            // Lat/lon from the current ship position (in the moon's own frame), not a fixed pad.
            SurfaceCoord(Quaternion.Inverse(MoonFrameRotation(anchor)) * dir.ToVector3(), out float lat, out float lon);
            LandingLatitude = lat;
            LandingLongitude = lon;
            float surfaceR = SampledSurfaceRadius(dir.ToVector3());
            if (body != null && (body.Id == ProtoB2130.BodyId || body.Id == "body.sol.earth") && !ProtoDryFootprint(dir.ToVector3(), body.Id))
            {
                TraceLanding("descent rejected: water footprint");
                Toast.Show("Water below. Find dry ground to land.", 5f);
                _busy = false;
                yield break;
            }
            LandingSurfaceRadius = surfaceR;
            TonysMoonWorld.Ensure();

            var up = dir.ToVector3();
            var fwd = Vector3.ProjectOnPlane(fromRot * Vector3.forward, up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(fromRot * Vector3.right, up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.Cross(up, Vector3.right);
            var landRot = Quaternion.LookRotation(fwd.normalized, up);
            if (!shuttleCraft)
            {
                if (!TryFitNaturalLanding(up, ref landRot))
                {
                    TraceLanding("descent rejected: slope or uneven footprint");
                    Toast.Show("Ground is too steep or uneven for the landing gear. Try a nearby spot.", 5f);
                    _busy = false;
                    yield break;
                }
                _naturalLanding = true;
            }
            if (d.Builder != null) d.Builder.EnsureShipModel(SpaceFlightSettings.Active);
            // Sit the measured lowest skid on the highest surface under the hull footprint (0-0.25 m contact).
            float surfaceFoot = FootprintSurfaceRadius(up, landRot);
            if (surfaceFoot > 100f) { surfaceR = surfaceFoot; LandingSurfaceRadius = surfaceR; }

            p.BeginAutopilot();
            p.HaltMotion();
            d.SetMode(SpaceFlightMode.Docking);
            Toast.Show(!string.IsNullOrEmpty(nearToast) ? nearToast : $"Landing on {TonysMoonApproach.ActiveBodyName}…", 3f);

            // Kill forward drift, auto-level pitch/roll in place, then descend straight down onto the surface.
            // The touchdown height is re-sampled all the way down (live collider + GetLocalPoint floor) as SGT
            // refines the LOD under the hull, instead of trusting the one sample taken when G was pressed.
            float alignSec = nearToast != null ? 2.2f : 0.45f;
            yield return Fly(o, p, d, start, startRot, from, landRot, alignSec);
            yield return DescendTracking(o, p, d, anchor, dir, landRot, TouchdownSeconds);
            // Final seat on the refined surface before the settle bump.
            prepare = TonysMoonPlanetForgeHook.PrepareSurfaceQuery;
            if (prepare != null) prepare();
            yield return null;
            var seatDir = (o.Focus - anchor.position).Normalized;
            double seat = TouchdownRadius(up, landRot);
            float seatFoot = FootprintSurfaceRadius(up, landRot);
            if (seatFoot > 100f) LandingSurfaceRadius = seatFoot;
            var touchPos = anchor.position + seatDir * seat;
            o.Focus = touchPos;
            d.StoreShipPose();
            PlanetaryPerfTelemetry.SetPhase("touchdown", 3f, "landed");
            yield return TouchdownSettle(o, p, d, touchPos, landRot, up);

            var x = XenoarchRuntime.Session?.Exploration;
            if (shuttleCraft)
            {
                if (x != null && body != null)
                {
                    x.Body(body.Id).visited = true;
                    XenoarchRuntime.Session?.Survey?.NoteLanded(body.Id);
                }
                ShuttleTouchedDown = true;
                TraceLanding("shuttle touchdown committed");
                Debug.Log($"[Shuttle] Touchdown on {TonysMoonApproach.ActiveBodyName}: lat {LandingLatitude:0.00}, lon {LandingLongitude:0.00}, surface radius {LandingSurfaceRadius:0.0} m. " +
                          $"Mothership untouched (ship landed={x?.Ship.landed}, ship touched down={IsTouchedDown}, body {x?.Ship.currentBodyId}).");
            }
            else
            {
                d.CaptureOrbit(body);
                x?.SetLanded(true, false);
                if (x != null && body != null)
                {
                    x.Body(body.Id).visited = true;
                    XenoarchRuntime.Session?.Survey?.NoteLanded(body.Id);
                }
                IsTouchedDown = true;
                TraceLanding("ship touchdown committed");
                Debug.Log($"[Xenoarch] Mark-1 touchdown on {TonysMoonApproach.ActiveBodyName}: lat {LandingLatitude:0.00}, lon {LandingLongitude:0.00}, surface radius {LandingSurfaceRadius:0.0} m.");
            }
            // Keep the 3P hull posed tangent to the surface (up = radial) even after leaving the seat,
            // so the landed ship isn't left world-upright at a stale chase pose.
            if (d.Builder != null && o != null)
            {
                d.Builder.EnsureShipModel(SpaceFlightSettings.Active);
                d.Builder.ShowShipModel(true);
                d.Builder.PoseShipModel(o.FocusWorld, landRot, Quaternion.identity);
            }
            if (shuttleCraft) SettleTouchedCraft(o, d, anchor, (o.Focus - anchor.position).Normalized.ToVector3(), landRot, shuttleCraft: true);
            // t766: pose the close-up moon under Mark_1's landing feet (shared camera, sun and collision frame).
            if (!shuttleCraft) TonysMoonLandedFrame.Begin();   // the shuttle's on-foot frame starts at the hatch (ShuttleFlight), never under the mothership's feet
            p.EndAutopilot();
            if (!keepHelm) p.ReleaseControls();
            d.SetMode(SpaceFlightMode.Docked);
            d.StoreShipPose();
            MarkLandedOrLifted();
            if (keepHelm)
                // Touchdown hints go to the bulleted list under the objective tracker (same 6 s) instead of the top-centre toast.
                DMI.Xenoarch.UI.ControlHintsHud.ShowTimed(shuttleCraft
                    ? $"Touchdown on {TonysMoonApproach.ActiveBodyName}  \u00b7  Space: Take off  \u00b7  R then E: Leave the shuttle"
                    : $"Touchdown on {TonysMoonApproach.ActiveBodyName}  \u00b7  Space: Take off  \u00b7  R: Leave the helm (Ramp console, airlock)", 6f);
            else
                DMI.Xenoarch.UI.ControlHintsHud.ShowTimed(shuttleCraft
                    ? $"Touchdown on {TonysMoonApproach.ActiveBodyName}  \u00b7  E: Leave the shuttle  \u00b7  R then Space: Take off"
                    : $"Touchdown on {TonysMoonApproach.ActiveBodyName}  \u00b7  Ramp console: Lower the ramp  \u00b7  R then Space: Take off", 6f);
            _busy = false;
        }

        static bool ProtoDryFootprint(Vector3 up, string bodyId)
        {
            float radius = TonysMoonApproach.CloseUpRadiusMeters;
            float relief = bodyId == ProtoB2130.BodyId ? ProtoB2130.Settings.maxReliefMeters : Mathf.Clamp(radius / 300f, 160f, 240f);
            float sea = radius + relief * 0.05f;
            Vector3 tangent = Vector3.Cross(up, Mathf.Abs(up.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 bitangent = Vector3.Cross(up, tangent).normalized;
            float arc = 20f / Mathf.Max(100f, radius);
            for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                    if (SampledSurfaceRadius((up + tangent * (x * arc) + bitangent * (z * arc)).normalized) < sea) return false;
            return true;
        }

        IEnumerator Takeoff()
        {
            _busy = true;
            _naturalLanding = false;
            var d = SpaceFlightDirector.Instance;
            var o = d.Origin;
            var p = d.Pilot;
            bool shuttleCraft = ShuttleFlight.IsFlownCraft;
            TonysMoonVisit.EndIfActive();
            // Ramp is required closed at BeginTakeoff; this is only a last-resort snap if something else started us.
            var hinge = ShipRampHinge.Instance;
            if (hinge != null && !hinge.IsClosed && !shuttleCraft) hinge.CloseNow();
            TonysMoonLandedFrame.End();
            var from = o != null ? o.Focus : default;
            var fromRot = o != null ? o.FocusRotation : Quaternion.identity;
            SpaceVector3d hover = from;
            Quaternion look = fromRot;
            if (o != null && d.Builder != null && d.Builder.TryGetBodyPosition(TonysMoonApproach.ActiveBodyId, out var centre, out float r))
            {
                d.Builder.Bodies.TryGetValue(TonysMoonApproach.ActiveBodyId, out var moonAnchor);
                var dir = (MoonFrameRotation(moonAnchor) * SurfaceDir(LandingLatitude, LandingLongitude)).normalized;
                float R = LandingSurfaceRadius > 1000f ? LandingSurfaceRadius : SampledSurfaceRadius(dir);
                // Straight up, 0° pitch, about two to three ship heights, then the player takes over.
                float lift = Mathf.Max(TakeoffHoverHeightM, MeasureSkidOffset() + 2f);
                hover = centre + SpaceVector3d.From(dir * (R + lift));
                var fwd = Vector3.ProjectOnPlane(fromRot * Vector3.forward, dir);
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(fromRot * Vector3.right, dir);
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.Cross(dir, Vector3.right);
                look = Quaternion.LookRotation(fwd.normalized, dir);
            }

            p.BeginAutopilot();
            p.HaltMotion();
            d.SetMode(SpaceFlightMode.Docking);
            PlanetaryPerfTelemetry.SetPhase("takeoff", 4f, "approach");
            yield return Fly(o, p, d, from, fromRot, hover, look, TakeoffSeconds);

            if (shuttleCraft)
            {
                ShuttleTouchedDown = false;
                _shuttleSeatedClearance = -1f;
                if (!IsTouchedDown) LandingSurfaceRadius = 0f;
                Debug.Log($"[Shuttle] Takeoff from {TonysMoonApproach.ActiveBodyName}: mothership untouched (ship landed={XenoarchRuntime.Session?.Exploration?.Ship.landed}).");
            }
            else
            {
                IsTouchedDown = false;
                LandingSurfaceRadius = 0f;
                XenoarchRuntime.Session?.Exploration?.SetLanded(false, false);
            }
            p.HaltMotion();
            p.EndAutopilot();
            d.SetMode(SpaceFlightMode.Flying);
            d.StoreShipPose();
            MarkLandedOrLifted();
            Toast.Show("You have the controls.", 3f);
            _busy = false;
        }

        IEnumerator TouchdownSettle(SpaceFloatingOrigin o, SpaceShipPilot p, SpaceFlightDirector d,
            SpaceVector3d pos, Quaternion rot, Vector3 up)
        {
            var fx = TonysMoonEntryFx.Instance;
            if (fx != null) StartCoroutine(fx.PlayTouchdownThud());
            if (o == null || p == null) yield break;
            const float dur = 0.22f;
            const float amp = 0.22f;
            if (_naturalLanding)
            {
                o.Focus = pos;
                o.FocusRotation = rot;
                p.HaltMotion();
                if (d != null) d.StoreShipPose();
                yield break;
            }
            float t = 0f;
            while (t < dur)
            {
                t += Time.deltaTime;
                float y = -Mathf.Sin(Mathf.Clamp01(t / dur) * Mathf.PI) * amp;
                o.Focus = pos + SpaceVector3d.From(up * y);
                o.FocusRotation = rot;
                p.SetExternalMotion(Vector3.zero, rot);
                if (d != null) d.StoreShipPose();
                yield return null;
            }
            o.Focus = pos;
            o.FocusRotation = rot;
            p.HaltMotion();
            if (d != null) d.StoreShipPose();
        }

        /// <summary>Straight-down descent onto the authoritative surface (footprint re-sampled every ~0.12 s). The
        /// ship's rolling collision patch is generated ahead of it by PlanetaryLocalCollider. Never moves below it.</summary>
        IEnumerator DescendTracking(SpaceFloatingOrigin o, SpaceShipPilot p, SpaceFlightDirector d, SpaceAnchor anchor,
            SpaceVector3d dir, Quaternion rot, float seconds)
        {
            seconds = Mathf.Max(0.2f, seconds);
            var up = dir.ToVector3();
            double startR = (o.Focus - anchor.position).Magnitude;
            double targetR = TouchdownRadius(up, rot);
            float t = 0f, resample = 0f;
            bool low = false;
            var prev = o.Focus;
            while (t < 1f)
            {
                float dt = Time.deltaTime;
                t = Mathf.Min(1f, t + dt / seconds);
                resample -= dt;
                if (resample <= 0f || t >= 1f)
                {
                    resample = 0.12f;
                    double live = TouchdownRadius(up, rot);
                    if (live > 100.0) targetR = live;
                }
                float s = Mathf.SmoothStep(0f, 1f, t);
                double r = startR + (targetR - startR) * s;
                if (r < targetR) r = targetR;
                if (!low && r - targetR < 500.0) { low = true; PlanetaryPerfTelemetry.SetPhase("descent<500m"); }
                var pos = anchor.position + dir * r;
                var vel = dt > 1e-5f ? ((pos - prev) / dt).ToVector3() : Vector3.zero;
                prev = pos;
                o.Focus = pos;
                o.FocusRotation = rot;
                p.SetExternalMotion(vel, rot);
                d.StoreShipPose();
                yield return null;
            }
        }

        IEnumerator Fly(SpaceFloatingOrigin o, SpaceShipPilot p, SpaceFlightDirector d,
            SpaceVector3d a, Quaternion ra, SpaceVector3d b, Quaternion rb, float seconds)
        {
            seconds = Mathf.Max(0.2f, seconds);
            float t = 0f;
            var prev = a;
            while (t < 1f)
            {
                float dt = Time.deltaTime;
                t = Mathf.Min(1f, t + dt / seconds);
                float s = Mathf.SmoothStep(0f, 1f, t);
                var pos = SpaceVector3d.Lerp(a, b, s);
                var rot = Quaternion.Slerp(ra, rb, s);
                var vel = dt > 1e-5f ? ((pos - prev) / dt).ToVector3() : Vector3.zero;
                prev = pos;
                o.Focus = pos;
                o.FocusRotation = rot;
                p.SetExternalMotion(vel, rot);
                d.StoreShipPose();
                yield return null;
            }
        }

        static Vector3 SurfaceDir(float lat, float lon) => TonysMoonWorld.Dir(lat, lon);

        // ---------------------------------------------------------------- moon frame / POIs

        /// <summary>World rotation of Tony's Moon's surface frame: the live close-up (including the on-foot +Y
        /// alignment) when it is active, otherwise the far impostor. POI lat/lon are expressed in this frame.</summary>
        public static Quaternion MoonFrameRotation(SpaceAnchor farAnchor)
        {
            var root = TonysMoonApproach.IsClose && farAnchor != null && farAnchor.id == TonysMoonApproach.ActiveBodyId ? TonysMoonPlanetForgeHook.CloseUpRoot : null;
            if (root != null) return root.transform.rotation;
            return farAnchor != null ? farAnchor.transform.rotation : Quaternion.identity;
        }

        static readonly System.Collections.Generic.Dictionary<string, float> _poiRadius = new System.Collections.Generic.Dictionary<string, float>();
        static readonly System.Collections.Generic.Dictionary<string, float> _poiAt = new System.Collections.Generic.Dictionary<string, float>();
        static GameObject _poiRoot;

        internal static bool TryLandedSiteMapPosition(string siteId, out Vector2 position)
        {
            position = default;
            if (!TryLandedSiteWorldPosition(siteId, out var world)) return false;
            position = new Vector2(world.x, world.z);
            return true;
        }

        public static bool TryLandedSiteWorldPosition(string siteId, out Vector3 world)
        {
            world = default;
            var root = TonysMoonPlanetForgeHook.CloseUpRoot;
            if (root == null || !IsOnSurface || !TonysMoonWorld.TrySurfaceDir(siteId, out var localDir)) return false;
            var direction = root.transform.rotation * localDir;
            world = root.transform.position + direction * SampledSurfaceRadius(direction);
            if ((world - TonysMoonLandedFrame.ShipContactWorld).sqrMagnitude > 1500f * 1500f) return false;
            return true;
        }

        /// <summary>World position of a POI (moon-frame direction <paramref name="localDir"/>) on the live surface:
        /// close-up = live displaced radius (collider + GetLocalPoint), far = the impostor's current radius.</summary>
        public static bool TryPoiWorld(string id, Vector3 localDir, SpaceAnchor farAnchor, out Vector3 world, out Vector3 centre)
        {
            world = default;
            centre = default;
            if (farAnchor == null || localDir.sqrMagnitude < 1e-8f) return false;
            var worldDir = (MoonFrameRotation(farAnchor) * localDir).normalized;
            var root = TonysMoonApproach.IsClose ? TonysMoonPlanetForgeHook.CloseUpRoot : null;
            if (root == null)
            {
                centre = farAnchor.transform.position;
                world = centre + worldDir * (farAnchor.radius * farAnchor.ImpostorFactor);
                return true;
            }
            if (root != _poiRoot) { _poiRoot = root; _poiRadius.Clear(); _poiAt.Clear(); }
            string key = id ?? "";
            float now = Time.unscaledTime;
            if (!_poiRadius.TryGetValue(key, out float rad) || !_poiAt.TryGetValue(key, out float at) || now - at > 0.5f)
            {
                rad = SampledSurfaceRadius(worldDir);
                _poiRadius[key] = rad;
                _poiAt[key] = now;
            }
            centre = root.transform.position;
            world = centre + worldDir * rad;
            return true;
        }

        static void SurfaceCoord(Vector3 dir, out float lat, out float lon)
        {
            dir = dir.normalized;
            // Inverse of Quaternion.Euler(-lat, lon, 0) * Vector3.forward
            lat = Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) * Mathf.Rad2Deg;
            lon = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
        }

        IEnumerator Fade(float target)
        {
            EnsureFade();
            if (_fade == null) yield break;
            float start = _fade.color.a;
            float dur = 0.4f, t = 0f;
            _fade.raycastTarget = target > 0.5f;
            while (t < 1f)
            {
                t += Time.unscaledDeltaTime / dur;
                var c = _fade.color;
                c.a = Mathf.Lerp(start, target, Mathf.Clamp01(t));
                _fade.color = c;
                yield return null;
            }
            var end = _fade.color;
            end.a = target;
            _fade.color = end;
            _fade.raycastTarget = target > 0.5f;
        }

        void EnsureFade()
        {
            if (_fade != null) return;
            var go = new GameObject("[Tony's Moon Fade]");
            DontDestroyOnLoad(go);
            _fadeCanvas = go.AddComponent<Canvas>();
            _fadeCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _fadeCanvas.sortingOrder = 32000;
            go.AddComponent<CanvasScaler>().uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            var img = new GameObject("Fade", typeof(Image));
            img.transform.SetParent(go.transform, false);
            var rt = img.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            _fade = img.GetComponent<Image>();
            _fade.color = new Color(0f, 0f, 0f, 0f);
            _fade.raycastTarget = false;
        }


        static void RememberShuttleSeat(SpaceFloatingOrigin o, SpaceAnchor anchor, Vector3 up, Quaternion rot)
        {
            if (o == null || anchor == null) return;
            float surface = FootprintSurfaceRadius(up, rot);
            if (surface < 100f) return;
            _shuttleSeatedClearance = Mathf.Max(0.05f, (float)((o.Focus - anchor.position).Magnitude - surface));
        }

        static bool SettleTouchedCraft(SpaceFloatingOrigin o, SpaceFlightDirector d, SpaceAnchor anchor, Vector3 up, Quaternion rot, bool shuttleCraft)
        {
            if (o == null || d == null || d.Builder == null || anchor == null) return false;
            var model = d.Builder.ShipModel;
            if (model == null) return false;
            if (up.sqrMagnitude < 1e-8f) return false;
            up.Normalize();
            Physics.SyncTransforms();
            if (!ShuttleFootSettle.TryMeasureMinGap(model, up, out float minGap, out _, out _))
                return false;
            float delta = minGap - ShuttleFootSettle.ContactEpsilon;
            if (Mathf.Abs(delta) <= 0.005f)
            {
                if (shuttleCraft) RememberShuttleSeat(o, anchor, up, rot);
                return true;
            }
            delta = Mathf.Clamp(delta, -ShuttleFootSettle.MaxLift, ShuttleFootSettle.MaxDrop);
            o.Focus = o.Focus - SpaceVector3d.From(up * delta);
            o.FocusRotation = rot;
            d.StoreShipPose();
            d.Builder.EnsureShipModel(SpaceFlightSettings.Active);
            d.Builder.ShowShipModel(true);
            d.Builder.PoseShipModel(o.FocusWorld, rot, Quaternion.identity);
            Physics.SyncTransforms();
            if (shuttleCraft) RememberShuttleSeat(o, anchor, up, rot);
            Debug.Log($"[Shuttle] Touchdown focus adjusted {-delta:+0.000;-0.000} m along up (min pad gap was {minGap:0.000} m).");
            return true;
        }


        void LateUpdate()
        {
            // After touchdown, visual LOD can still refine upward. Keep the ship (and therefore the 1P
            // helm / SpaceCamera, which is posed from Focus) on or above the rendered surface.
            // Also runs on foot: if finer LOD refines upward under the parked ship it is lifted onto the new surface.
            if (!AnyTouchedDown || _busy) return;
            if (TonysMoonLandedFrame.IsShuttleMode) return;   // t1052u: on foot beside the shuttle the focus (and the saved parked pose) stay frozen
            // 1 s: nine authoritative samples per check; LOD no longer changes the surface height, so this is only a
            // safety net.
            if (Time.unscaledTime < _nextClamp) return;
            _nextClamp = Time.unscaledTime + 1f;
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null || d.Builder == null) return;
            if (!d.Builder.TryGetBodyPosition(TonysMoonApproach.ActiveBodyId, out var centre, out _)) return;
            var o = d.Origin;
            var radial = o.Focus - centre;
            if (radial.SqrMagnitude < 1.0) return;
            var dir = radial.Normalized;
            var up = dir.ToVector3();
            var rot = o.FocusRotation;
            var fwd = Vector3.ProjectOnPlane(rot * Vector3.forward, up);
            if (!_naturalLanding && Vector3.Angle(rot * Vector3.up, up) > 0.2f && IsTouchedDown && !ShuttleTouchedDown)
                return; // Restored sloped landing: the landed frame seats the gear against live collision.
            if (!_naturalLanding && fwd.sqrMagnitude > 1e-4f)
                rot = Quaternion.LookRotation(fwd.normalized, up);
            float surface = FootprintSurfaceRadius(up, rot);
            if (surface > 1000f) LandingSurfaceRadius = Mathf.Max(LandingSurfaceRadius, surface);
            double min = TouchdownRadius(up, rot);
            if (radial.Magnitude + 0.05 >= min) return;
            var pos = centre + dir * min;
            o.Focus = pos;
            d.StoreShipPose();
            if (d.Builder != null)
            {
                o.FocusRotation = rot;
                d.Builder.EnsureShipModel(SpaceFlightSettings.Active);
                d.Builder.ShowShipModel(true);
                d.Builder.PoseShipModel(o.FocusWorld, rot, Quaternion.identity);
            }
        }
    }
}
