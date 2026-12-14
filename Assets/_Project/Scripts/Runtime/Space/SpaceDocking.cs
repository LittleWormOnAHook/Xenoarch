using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// F3 landing / docking. While flying on ion, finds the nearest LandingX pad or Port (stations, landable asteroids)
    /// within popup range, or a planet / moon / data station within orbitPromptRadii, and offers it on the existing
    /// prompt line plus a centered HUD popup (Press [G] to Dock / Land). Land / Dock key (G) starts a smooth automatic
    /// approach (hover point, then the final move):
    ///  - Pad: belly down on the pad. Port: sideways, the chosen side of the ship against the port.
    ///  - Planet / moon: orbit capture (the ship now orbits it; the existing shuttle flow takes you down).
    ///  - Data stations (CelestialKind.Station, e.g. a trade hub with its own scene): orbit, then the existing
    ///    ShipLanding docking countdown; the ship airlock's Disembark loads its scene as before.
    /// Docked at a runtime station, the ship airlock boards it via <see cref="SpaceStationVisit"/>. Taking the controls
    /// again lifts off to the hover point first.
    /// </summary>
    [DefaultExecutionOrder(155)]
    public sealed class SpaceDocking : MonoBehaviour
    {
        public enum TargetKind { None, Pad, Port, Orbit, DataStation }

        public struct Target
        {
            public TargetKind kind;
            public string name;
            public double distance;
            public SpaceDockPoints dock;
            public Transform point;
            public CelestialBodyDefinition body;
            public SpaceAnchor anchor;
        }

        public Target Candidate { get; private set; }
        /// <summary>Flyable shuttle within dock range of the mothership: G docks (takes priority over every other target).</summary>
        public bool MothershipDock { get; private set; }
        /// <summary>In-range target even when G is blocked (sublight still on / winding down). kind None if nothing nearby.</summary>
        public Target Nearby { get; private set; }
        /// <summary>True when <see cref="Nearby"/> is in range but G is blocked only because sublight is engaged or still slowing.</summary>
        public bool SublightBlocking { get; private set; }
        /// <summary>Runtime station / asteroid the ship is sitting on (pad or port), else null.</summary>
        public SpaceDockPoints DockedStation { get; private set; }
        public Transform DockedPoint { get; private set; }
        public TargetKind DockedKind { get; private set; }
        public bool Approaching => _active;
        public string ApproachLabel { get; private set; }

        // Tony's Moon proximity auto-land (replaces G): see TickProximityLanding.
        string _autoLandHint;
        float _lowSince = -1f, _autoLandRetryAt;
        [Tooltip("Diagnostic only: log nearby landing gates and state transitions. Off by default; enable in Xenoarch Studio > Space > Landing Diagnostics during Play.")]
        public bool landingDiagnostics;
        float _landingDiagnosticAt;

        /// <summary>Opt-in trace only; does not affect landing, collision, or player state.</summary>
        public void TraceLandingEvent(string reason, bool periodic = false, float altitude = float.NaN, float radial = float.NaN, float horizontal = float.NaN, float trigger = float.NaN)
        {
            if (!landingDiagnostics) return;
            if (periodic && Time.unscaledTime < _landingDiagnosticAt) return;
            if (periodic) _landingDiagnosticAt = Time.unscaledTime + 3f;
            var director = D;
            var local = TonysMoonPlanetForgeHook.LocalCollider;
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null,
                "[LandingDiag] {0} body={1} craft={2} agl={3:0.0}m radial={4:0.0}m/s sideways={5:0.0}m/s trigger={6:0.0}m armed={7} mode={8} helm={9} close={10} colliderReady={11} groundedFrame={12} playerOutside={13} shipDown={14} shuttleDown={15} descent={16}",
                reason, TonysMoonApproach.ActiveBodyId, ShuttleFlight.IsFlownCraft ? "shuttle" : "ship", altitude, radial, horizontal,
                trigger, TonysMoonLanding.AutoLandArmed, director != null ? director.Mode.ToString() : "none",
                director != null && director.Pilot != null && director.Pilot.Controlling, TonysMoonApproach.IsClose,
                local != null && local.Ready, TonysMoonLandedFrame.IsGroundSeated, TonysMoonLanding.IsOnSurface,
                TonysMoonLanding.IsTouchedDown, TonysMoonLanding.ShuttleTouchedDown, TonysMoonLanding.IsDescending);
            string approach = TonysMoonApproach.Instance != null ? TonysMoonApproach.Instance.DescribeLandingState() : "approach=none";
            string collision = local != null ? local.DescribeLandingState() : "collider=none";
            string separation = director != null && director.Origin != null && local != null && local.Frame != null
                ? Vector3.Distance(director.Origin.FocusWorld, local.Frame.position).ToString("0.0") : "unknown";
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[LandingDiag] detail {0} {1} focusToFrame={2}m", approach, collision, separation);
        }

        bool _active, _undock;
        Target _target;
        SpaceVector3d _p0, _hover, _goal, _prev;
        Quaternion _r0, _rGoal;
        float _t, _dur, _split;

        static SpaceFlightSettings S => SpaceFlightSettings.Active;
        static SpaceFlightDirector D => SpaceFlightDirector.Instance;

        /// <summary>Prompt fragment for the pilot's prompt line ("G: Land at ...").</summary>
        public string PromptFragment()
        {
            if (_active) return ApproachLabel;
            if (MothershipDock && ShuttleFlight.Instance != null)
                return $"{KeyName(S.keys.landOrDock)}: Dock with the {ShuttleFlight.MothershipName} ({Dist(ShuttleFlight.Instance.DistanceToMothership)})";
            var c = Candidate;
            if (c.kind == TargetKind.None) return _autoLandHint;
            string key = KeyName(S.keys.landOrDock);
            string dist = Dist(c.distance);
            switch (c.kind)
            {
                case TargetKind.Pad: return $"{key}: Land at {c.name} ({dist})";
                case TargetKind.Port: return $"{key}: Dock at {c.name} port ({dist})";
                case TargetKind.DataStation: return $"{key}: Dock at {c.name} ({dist})";
                default:
                    if (ShuttleFlight.IsFlownCraft) return $"{key}: Shuttle descent to {c.name} ({dist})";
                    return $"{key}: Enter orbit of {c.name}{(c.body != null && ShipTravel.UsesShuttle(c.body) ? " (shuttle down)" : "")} ({dist})";
            }
        }

        static string Dist(double m) => m >= 1.0e6 ? $"{m / 1000.0:0} km" : m >= 1000.0 ? $"{m / 1000.0:0.0} km" : $"{m:0} m";
        static string KeyName(Key k) => k == Key.None ? "-" : k.ToString();
        static string Verb(TargetKind k) => k == TargetKind.Port || k == TargetKind.DataStation ? "Dock" : "Land";

        /// <summary>Centered HUD text. null when nothing should show (no nearby target, or auto-approach running). dim = sublight is the only blocker.</summary>
        public string HudPopupText(out bool dim)
        {
            dim = false;
            if (_active) return null;
            if (TonysMoonLanding.AnyTouchedDown && !TonysMoonLanding.IsOnSurface && D != null && D.Mode == SpaceFlightMode.Docked)
            {
                if (D.Pilot != null && D.Pilot.Controlling)
                    return $"Press [{KeyName(S.keys.moveUp)}] to take off from {TonysMoonApproach.ActiveBodyName}";
                return $"Press [{KeyName(S.keys.takeControls)}] to take the helm, then [{KeyName(S.keys.moveUp)}] to take off";
            }
            if (MothershipDock)
                return $"Press [{KeyName(S.keys.landOrDock)}] to dock — {ShuttleFlight.MothershipName}";
            if (Candidate.kind != TargetKind.None && ShuttleFlight.IsFlownCraft && !(Candidate.body != null && TonysMoonLanding.IsBody(Candidate.body)))
                return $"Press [{KeyName(S.keys.landOrDock)}] to land the shuttle — {Candidate.name}";
            if (Candidate.kind != TargetKind.None)
            {
                return $"Press [{KeyName(S.keys.landOrDock)}] to {Verb(Candidate.kind)} — {Candidate.name}";
            }
            if (_autoLandHint != null) return _autoLandHint;
            if (ShuttleFlight.CanRecall(out _) && !ShuttleFlight.IsFlownCraft)
            {
                Key rk = S != null ? S.keys.recallShuttle : Key.None;
                return rk != Key.None
                    ? $"Press [{KeyName(rk)}] to recall the parked shuttle"
                    : "Recall Shuttle from Inventory (EMERGENCY CALLS)";
            }
            if (SublightBlocking && Nearby.kind != TargetKind.None)
            {
                dim = true;
                return $"Drop out of sublight to {Verb(Nearby.kind)}";
            }
            return null;
        }

        void Update()
        {
            var d = D; var s = S;
            _autoLandHint = null;
            if (d == null || s == null) return;
            var p = d.Pilot; var o = d.Origin; var b = d.Builder;
            MothershipDock = false;
            if (p == null || o == null || b == null) { Candidate = default; Nearby = default; SublightBlocking = false; return; }

            if (_active) { Candidate = default; Nearby = default; SublightBlocking = false; Step(d, p, o, s); return; }

            // Lost the docked station (system rebuilt, FTL, scene change) = no longer docked.
            if (DockedStation == null && DockedKind != TargetKind.None) ClearDocked();

            Candidate = default; Nearby = default; SublightBlocking = false;
            var kbTakeoff = Keyboard.current;
            bool blockedTakeoff = UIState.BlocksGameplay || UIState.ConsoleCursor;
            if (d.Mode == SpaceFlightMode.Docked && TonysMoonLanding.AnyTouchedDown && kbTakeoff != null && !blockedTakeoff)
            {
                // Space (move-up) lifts off while the helm is held (R). Seated without the helm, Space still stands you up.
                // Presses within TakeoffCooldownSeconds of touchdown are ignored so a held / tapped key never bounces the craft back up.
                bool spaceTakeoff = p.Controlling && s.keys.moveUp != Key.None && kbTakeoff[s.keys.moveUp].wasPressedThisFrame
                    && !TonysMoonLanding.IsDescending && !TonysMoonLanding.IsOnSurface && TonysMoonLanding.TakeoffCooldownOver;
                bool gTakeoff = s.keys.landOrDock != Key.None && kbTakeoff[s.keys.landOrDock].wasPressedThisFrame;   // legacy fallback
                if (spaceTakeoff || gTakeoff)
                {
                    TonysMoonLanding.BeginTakeoff();
                    return;
                }
            }
            if (!p.Controlling || d.Mode != SpaceFlightMode.Flying || ShipLanding.Running || TonysMoonLanding.IsDescending)
            {
                if (TonysMoonApproach.IsClose) TraceLandingEvent("flight state blocks proximity check", true);
                return;
            }
            // The surface landing control must remain available even when the mothership is nearby.
            if (TickProximityLanding(d, p, o, b, s)) return;
            if (ShuttleFlight.IsFlownCraft)
            {
                // Flyable shuttle: G docks near the mothership; elsewhere it lands as before (Tony's Moon auto-land,
                // or the shuttle descent scene on the mothership's planet). No pads / ports / orbit capture.
                var sf = ShuttleFlight.Instance;
                if (sf.MothershipInDockRange)
                {
                    MothershipDock = true;
                    var kbDock = Keyboard.current;
                    if (kbDock != null && !(UIState.BlocksGameplay || UIState.ConsoleCursor) && s.keys.landOrDock != Key.None && kbDock[s.keys.landOrDock].wasPressedThisFrame)
                        sf.BeginDock();
                    return;
                }
            }
            var found = Find(d, o, b, s);
            if (ShuttleFlight.IsFlownCraft && !ShuttleCanLand(found)) found = default;
            if (found.kind == TargetKind.None) return;
            Nearby = found;
            if (p.SublightEngaged || p.SublightSpeed > 0f) { SublightBlocking = true; return; }
            Candidate = found;
            var kb = Keyboard.current;
            bool blocked = UIState.BlocksGameplay || UIState.ConsoleCursor;
            if (Candidate.kind != TargetKind.None && kb != null && !blocked && s.keys.landOrDock != Key.None && kb[s.keys.landOrDock].wasPressedThisFrame)
            {
                if (Candidate.kind == TargetKind.Orbit && TonysMoonLanding.IsBody(Candidate.body))
                    TonysMoonLanding.BeginDescent(Candidate.body, Candidate.anchor);
                else if (ShuttleFlight.IsFlownCraft)
                    ShuttleFlight.Instance.LandAtPlanet(Candidate.body);
                else
                    Begin(Candidate, d, p, o, b, s);
            }
        }

        /// <summary>Flyable shuttle (v1): Tony's Moon auto-land, or the descent scene on the mothership's own planet / moon.</summary>
        static bool ShuttleCanLand(Target t)
        {
            if (t.kind != TargetKind.Orbit || t.body == null) return false;
            if (TonysMoonLanding.IsBody(t.body)) return true;
            var m = ShuttleFlight.Instance != null ? ShuttleFlight.Instance.Mission : null;
            return ShipTravel.UsesShuttle(t.body) && m != null && t.body.Id == m.bodyId;
        }

        /// <summary>Tony's Moon, main ship and flown shuttle alike: descending (move-down held, or sinking) with the lowest skid
        /// within <see cref="TonysMoonLanding.AutoLandClearanceM"/> of the rendered surface, slower than
        /// <see cref="TonysMoonLanding.AutoLandMaxHorizontalMps"/> sideways, and armed (climbed clear since the last touchdown /
        /// takeoff) for a quarter second starts the existing <see cref="TonysMoonLanding.BeginDescent"/>. No key press. Uses the same
        /// surface altitude as the AGL gauge (TonysMoonLanding.TryAltitude). Returns true when the landing started.</summary>
        bool TickProximityLanding(SpaceFlightDirector d, SpaceShipPilot p, SpaceFloatingOrigin o, SpaceSystemBuilder b, SpaceFlightSettings s)
        {
            if (!TonysMoonApproach.IsClose || TonysMoonLanding.AnyTouchedDown || TonysMoonLanding.IsDescending || ShipLanding.Running
                || p.SublightEngaged || p.SublightSpeed > 0f
                || !b.Bodies.TryGetValue(TonysMoonApproach.ActiveBodyId, out var a) || a == null
                || !TonysMoonLanding.TryAltitude(a, out float alt))
            {
                _lowSince = -1f;
                if (TonysMoonApproach.IsClose) TraceLandingEvent("proximity prerequisites unavailable or blocked", true);
                return false;
            }
            float trigger = TonysMoonLanding.AutoLandTriggerPivotAglM;
            if (alt >= TonysMoonLanding.AutoLandRearmPivotAglM) TonysMoonLanding.AutoLandArmed = true;
            if (alt > trigger + 40f) { _lowSince = -1f; return false; }

            var kb = Keyboard.current;
            var k = s.keys;
            bool downHeld = kb != null && k.moveDown != Key.None && kb[k.moveDown].isPressed;
            bool downTapped = kb != null && k.moveDown != Key.None && kb[k.moveDown].wasPressedThisFrame;
            bool upHeld = kb != null && k.moveUp != Key.None && kb[k.moveUp].isPressed;
            var up = (o.Focus - a.position).Normalized.ToVector3();
            var vel = p.Velocity;
            float vRad = Vector3.Dot(vel, up);
            float horiz = (vel - up * vRad).magnitude;
            bool descending = !upHeld && (downHeld || vRad <= -TonysMoonLanding.AutoLandMinDescentMps);
            bool slow = horiz <= TonysMoonLanding.AutoLandMaxHorizontalMps;
            if (landingDiagnostics)
            {
                string reason = !TonysMoonLanding.AutoLandArmed ? "waiting for rearm" : !slow ? "sideways speed too high" :
                    upHeld ? "up input held" : !downTapped && alt > trigger ? "above trigger" :
                    !downTapped && !descending ? "not descending" : Time.unscaledTime < _autoLandRetryAt ? "retry cooldown" : "eligible or settling";
                TraceLandingEvent(reason, true, alt, vRad, horiz, trigger);
            }
            if (alt <= trigger + 40f && TonysMoonLanding.AutoLandArmed)
                _autoLandHint = !slow ? $"Slow down to auto-land (under {TonysMoonLanding.AutoLandMaxHorizontalMps:0} m/s sideways)"
                    : $"Tap [{k.moveDown}] to auto-land";

            if (!TonysMoonLanding.AutoLandArmed || !slow || upHeld) { _lowSince = -1f; return false; }
            if (!downTapped)
            {
                if (!(alt <= trigger && descending)) { _lowSince = -1f; return false; }
                if (_lowSince < 0f) _lowSince = Time.unscaledTime;
                if (Time.unscaledTime - _lowSince < 0.25f) return false;
            }
            if (Time.unscaledTime < _autoLandRetryAt) return false;
            var x = XenoarchRuntime.Session?.Exploration;
            var def = x != null && x.Galaxy != null ? x.Galaxy.FindBody(a.id) : null;
            if (def == null || !TonysMoonLanding.IsBody(def)) { TraceLandingEvent("body missing or not spherical", true, alt, vRad, horiz, trigger); return false; }
            _lowSince = -1f;
            _autoLandRetryAt = Time.unscaledTime + 4f;
            TraceLandingEvent("attempting descent", false, alt, vRad, horiz, trigger);
            return TonysMoonLanding.BeginDescent(def, a, true);
        }

        // ---------------------------------------------------------------- candidate search

        static bool HasRuntimeDocks(SpaceSystemBuilder b, string bodyId)
        {
            if (b == null || string.IsNullOrEmpty(bodyId)) return false;
            bool In(System.Collections.Generic.List<SpaceDockPoints> list)
            {
                if (list == null) return false;
                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    if (p == null) continue;
                    if (p.stationId == bodyId) return true;
                    var a = p.Anchor;
                    if (a != null && a.id == bodyId) return true;
                }
                return false;
            }
            return In(b.Stations) || In(b.LandableDocks);
        }

        Target Find(SpaceFlightDirector d, SpaceFloatingOrigin o, SpaceSystemBuilder b, SpaceFlightSettings s)
        {
            var ship = o.Focus;
            var best = default(Target); best.distance = double.MaxValue;
            void Docks(System.Collections.Generic.List<SpaceDockPoints> list, bool skipSpherical)
            {
                foreach (var dk in list)
                {
                    if (dk == null) continue;
                    if (skipSpherical && dk.Anchor != null && TonysMoonLanding.IsBody(dk.Anchor.id)) continue;
                    foreach (var pad in dk.landingPads) Consider(dk, pad, TargetKind.Pad);
                    foreach (var port in dk.ports) Consider(dk, port, TargetKind.Port);
                }
            }
            void Consider(SpaceDockPoints dk, Transform t, TargetKind kind)
            {
                if (t == null) return;
                double dist = SpaceVector3d.Distance(o.ToSpace(t.position), ship);
                if (dist > s.docking.popupRange || dist >= best.distance) return;
                best = new Target { kind = kind, name = dk.displayName, distance = dist, dock = dk, point = t };
            }
            Docks(b.Stations, false);
            Docks(b.LandableDocks, true);
            if (best.kind == TargetKind.None)
            {
                // Sublight drops out ~6 km out; pads may sit outside popupRange. Still prefer LandingX / Port over a data scene.
                float saved = s.docking.popupRange;
                s.docking.popupRange = Mathf.Max(saved, Mathf.Max(20000f, s.sublight.stationDropDistance * 4f));
                Docks(b.Stations, false);
                Docks(b.LandableDocks, true);
                s.docking.popupRange = saved;
            }
            if (best.kind != TargetKind.None) return best;

            var x = XenoarchRuntime.Session?.Exploration;
            foreach (var kv in b.Bodies)
            {
                var a = kv.Value;
                if (a == null || a.kind != SpaceAnchor.Kind.Body || a.radius <= 0f) continue;
                if (HasRuntimeDocks(b, a.id)) continue; // TradeHub etc: never load body.sceneName (TradeHub_Sol)
                double dist = SpaceVector3d.Distance(a.position, ship);
                var def = x != null && x.Galaxy != null ? x.Galaxy.FindBody(a.id) : null;
                if (TonysMoonLanding.IsBody(a.id) || TonysMoonLanding.IsBody(def))
                {
                    // Tony's Moon lands by proximity (TickProximityLanding), never through a G prompt.
                    continue;
                }
                if (dist > a.radius * s.docking.orbitPromptRadii) continue;
                double surf = dist - a.radius;
                if (surf >= best.distance) continue;
                bool station = def != null && def.kind == CelestialKind.Station && def.HasLanding;
                best = new Target { kind = station ? TargetKind.DataStation : TargetKind.Orbit, name = def != null ? def.displayName : a.displayName, distance = surf, body = def, anchor = a };
            }
            if (best.kind == TargetKind.None) best.distance = 0;
            return best;
        }

        // ---------------------------------------------------------------- approach

        void Begin(Target c, SpaceFlightDirector d, SpaceShipPilot p, SpaceFloatingOrigin o, SpaceSystemBuilder b, SpaceFlightSettings s)
        {
            var dk = s.docking;
            b.EnsureShipModel(s);   // measures belly depth / half width (stays hidden in 1P)
            _p0 = o.Focus; _r0 = o.FocusRotation;
            float hoverH = dk.approachHeight > 0f ? dk.approachHeight : Mathf.Max(40f, b.ShipModelRadius * 1.2f);
            Vector3 goalW, outward;
            switch (c.kind)
            {
                case TargetKind.Pad:
                {
                    var up = c.point.up;
                    var centre = c.dock.instanceRoot != null ? c.dock.instanceRoot.position : c.dock.transform.position;
                    if (Vector3.Dot(up, c.point.position - centre) < -0.01f && c.dock.instanceRoot != null) up = -up;
                    SpaceFlightMath.PadLandPose(c.point.position, up, _r0 * Vector3.forward, b.ShipModelBottom, dk.padClearance, out goalW, out _rGoal);
                    outward = up;
                    break;
                }
                case TargetKind.Port:
                {
                    var centre = c.dock.instanceRoot != null ? c.dock.instanceRoot.position : c.dock.transform.position;
                    var up = c.dock.transform.up;
                    outward = c.point.forward;
                    var radial = Vector3.ProjectOnPlane(c.point.position - centre, up);
                    if (radial.sqrMagnitude > 1e-4f && Vector3.Dot(outward, radial) < 0f) outward = -outward;
                    if (Mathf.Abs(Vector3.Dot(outward.normalized, up)) > 0.95f) outward = radial.sqrMagnitude > 1e-4f ? radial : c.point.right;
                    SpaceFlightMath.PortDockPose(c.point.position, outward, up, b.ShipModelHalfWidth, dk.portClearance, dk.dockRightSide, out goalW, out _rGoal);
                    outward = Vector3.ProjectOnPlane(outward, up).normalized;
                    break;
                }
                default:
                {
                    var a = c.anchor;
                    var dir = (_p0 - a.position).Normalized;
                    if (dir.SqrMagnitude < 0.5) dir = new SpaceVector3d(1, 0, 0);
                    _goal = a.position + dir * (a.radius * s.scale.parkOrbitRadii);
                    var toBody = (a.position - _goal).Normalized.ToVector3();
                    var upRef = _r0 * Vector3.up;
                    _rGoal = Quaternion.LookRotation(Vector3.ProjectOnPlane(toBody, upRef).sqrMagnitude > 1e-4f ? Vector3.Slerp(toBody, Vector3.Cross(upRef, toBody).normalized, 0.6f) : toBody, upRef);
                    _hover = _goal; _split = 1f;
                    _dur = dk.orbitApproachSeconds;
                    goalW = default; outward = default;
                    break;
                }
            }
            if (c.kind == TargetKind.Pad || c.kind == TargetKind.Port)
            {
                _goal = o.ToSpace(goalW);
                _hover = _goal + SpaceVector3d.From(outward.normalized * hoverH);
                _split = 0.72f;
                double dist = SpaceVector3d.Distance(_p0, _hover);
                _dur = Mathf.Max(dk.autoApproachSeconds, (float)(dist / Mathf.Max(1f, dk.approachSpeed)) + dk.autoApproachSeconds * 0.4f);
            }
            _target = c; _t = 0f; _active = true; _undock = false; _prev = _p0;
            ApproachLabel = c.kind switch
            {
                TargetKind.Pad => $"AUTO-LANDING: {c.name}",
                TargetKind.Port => $"AUTO-DOCKING: {c.name}",
                TargetKind.DataStation => $"APPROACH: {c.name}",
                _ => $"ORBIT CAPTURE: {c.name}",
            };
            p.BeginAutopilot();
            d.SetMode(SpaceFlightMode.Docking);
            Toast.Show(ApproachLabel, 4f);
            if (s.general.verboseLog) Debug.Log($"[Space] F3 {c.kind} → {c.name}, {_dur:0.#}s approach");
        }

        /// <summary>Taking the controls while docked at a runtime station: lift back to the hover point, then free flight.</summary>
        public bool BeginUndock()
        {
            var d = D; var s = S;
            if (d == null || d.Origin == null || d.Pilot == null || DockedStation == null || DockedPoint == null) return false;
            var o = d.Origin; var p = d.Pilot;
            SpaceStationVisit.EndIfActive();
            var b = d.Builder;
            float hoverH = s.docking.approachHeight > 0f ? s.docking.approachHeight : Mathf.Max(40f, (b != null ? b.ShipModelRadius : 30f) * 1.2f);
            Vector3 outward = DockedKind == TargetKind.Port ? (o.FocusWorld - DockedPoint.position) : DockedPoint.up;
            outward = outward.sqrMagnitude > 1e-4f ? outward.normalized : Vector3.up;
            _p0 = o.Focus; _r0 = o.FocusRotation;
            _goal = _p0 + SpaceVector3d.From(outward * hoverH);
            _hover = _goal; _rGoal = _r0; _split = 1f;
            _dur = s.docking.undockSeconds; _t = 0f; _prev = _p0;
            _active = true; _undock = true;
            _target = new Target { kind = DockedKind, name = DockedStation.displayName, dock = DockedStation, point = DockedPoint };
            ApproachLabel = $"LIFT-OFF: {DockedStation.displayName}";
            ClearDocked();
            p.BeginAutopilot();
            d.SetMode(SpaceFlightMode.Docking);
            return true;
        }

        void Step(SpaceFlightDirector d, SpaceShipPilot p, SpaceFloatingOrigin o, SpaceFlightSettings s)
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            _t = Mathf.Min(1f, _t + dt / Mathf.Max(0.1f, _dur));
            SpaceVector3d pos;
            if (_t < _split) pos = SpaceVector3d.Lerp(_p0, _hover, Mathf.SmoothStep(0f, 1f, _t / _split));
            else pos = SpaceVector3d.Lerp(_hover, _goal, Mathf.SmoothStep(0f, 1f, (_t - _split) / Mathf.Max(0.0001f, 1f - _split)));
            var rot = Quaternion.Slerp(_r0, _rGoal, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(_t / Mathf.Max(0.05f, _split))));
            var vel = ((pos - _prev) / dt).ToVector3();
            _prev = pos;
            o.Focus = pos; o.FocusRotation = rot;
            p.SetExternalMotion(vel, rot);
            d.StoreShipPose();
            if (_t >= 1f) Finish(d, p, s);
        }

        void Finish(SpaceFlightDirector d, SpaceShipPilot p, SpaceFlightSettings s)
        {
            _active = false;
            p.EndAutopilot();
            var c = _target;
            if (_undock)
            {
                d.SetMode(SpaceFlightMode.Flying);
                Toast.Show($"Clear of {c.name}. Free flight.", 3f);
                return;
            }
            switch (c.kind)
            {
                case TargetKind.Pad:
                case TargetKind.Port:
                    DockedStation = c.dock; DockedPoint = c.point; DockedKind = c.kind;
                    d.SetMode(SpaceFlightMode.Docked);
                    p.ReleaseControls();
                    Toast.Show(c.kind == TargetKind.Pad
                        ? $"Landed at {c.name}. Leave the seat and use the airlock to go out onto the pad."
                        : $"Docked at {c.name}. Leave the seat and use the airlock to board.", 6f);
                    break;
                case TargetKind.DataStation:
                    d.CaptureOrbit(c.body);
                    p.ReleaseControls();
                    if (!ShipLanding.Begin(c.body, true, true)) Toast.Show($"In orbit of {c.name}. Dock from the Navigation Terminal.", 5f);
                    break;
                default:
                    d.CaptureOrbit(c.body);
                    p.ReleaseControls();
                    if (c.body != null && ShipTravel.UsesShuttle(c.body)) Toast.Show($"In orbit of {c.name}. Take the shuttle from the shuttle bay to go down.", 6f);
                    else Toast.Show($"In orbit of {c.name}.{(c.body != null && !c.body.HasLanding ? " No surveyed landing zone." : "")}", 5f);
                    break;
            }
            if (s.general.verboseLog) Debug.Log($"[Space] F3 {c.kind} complete: {c.name}");
        }

        public void ClearDocked()
        {
            DockedStation = null; DockedPoint = null; DockedKind = TargetKind.None;
            SpaceStationVisit.EndIfActive();
        }

        /// <summary>System rebuilt / view hidden: drop any approach and docked state.</summary>
        public void ResetState()
        {
            if (_active && D != null && D.Pilot != null) D.Pilot.EndAutopilot();
            _active = false; Candidate = default; Nearby = default; SublightBlocking = false; _lowSince = -1f; _autoLandHint = null;
            ClearDocked();
        }
    }
}
