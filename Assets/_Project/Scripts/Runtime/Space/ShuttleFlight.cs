using System.Collections;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Scenes;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.UI;
using DMI.Xenoarch.World;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Flyable bay shuttle, Phases 1 + 2 (plan: shuttle-flight-plan.md, decisions 4 Dec 2026).
    /// E on the bay shuttle while the ship holds orbit (Parked near its current body: the park pose or a sublight
    /// drop-out hold) covers the screen with the normal loading screen, stashes where the player stood, keeps the
    /// mothership at its held pose (a static exterior copy in the space scene), and spawns the shuttle below it toward
    /// the body. The player sits at the helm seat (hidden) and flies the shuttle through the same pilot, cameras and
    /// targeting as the ship, in the 3P chase view or the cockpit view (V, remembered), on the shuttle's own ion profile
    /// (SpaceFlightSettings.shuttle).
    /// G within dock range of the mothership docks: reverse load screen, the mothership pose comes back and the player
    /// stands exactly where they were. G elsewhere lands as before (Tony's Moon auto-land; shuttle descent scene on
    /// planets with landing zones). Sublight / FTL answer ACCESS DENIED.
    /// Landed (Tony's Moon auto-land): R takes / hands back the controls, E or Space leaves the seat onto clear ground
    /// beside the shuttle (<see cref="TonysMoonVisit"/>, local up), E on the shuttle (or its beacon) boards again and takes the
    /// controls so G lifts off. The bay shuttle stays hidden for the whole mission (no duplicate while it is parked out).
    /// Phase 3 hooks (not acting yet): <see cref="TetherRadiusMeters"/>, <see cref="DistanceToMothership"/>,
    /// <see cref="OutsideTether"/>, mission oxygen, <see cref="OxygenDepleted"/>.
    /// </summary>
    [DefaultExecutionOrder(150)]
    public sealed partial class ShuttleFlight : MonoBehaviour
    {
        public enum Phase { InShip = 0, Launching = 1, Piloting = 2, Landed = 3, Docking = 4 }

        public static ShuttleFlight Instance { get; private set; }
        /// <summary>The flyable shuttle is out (from the end of the launch swap to the start of the dock swap).</summary>
        public static bool Active => Instance != null && Instance._active;
        /// <summary>t1052u: the shuttle owns the space focus (flying, landed, or being restored). While true the focus pose is the SHUTTLE's, so
        /// <see cref="SpaceFlightDirector.StoreShipPose"/> / CaptureOrbit must not write it onto the mothership's ShipState.</summary>
        public static bool OwnsFocus => Instance != null && (Instance._restoring || (Instance._active && Instance._useShuttleModel));
        /// <summary>Launch or dock swap is running behind the load screen.</summary>
        public static bool Busy => Instance != null && Instance._busy;
        /// <summary>The player is in the shuttle seat (flying or landed). False on foot and aboard the mothership with the shuttle parked out, so walking and Grasshopper Refuel stay legal.</summary>
        public static bool HoldsSeat => Busy || InSeat;

        /// <summary>Authored nose of the Mark_2 shuttle prefab is -Z (cockpit glass and dash at -Z, tail fins and rear gear at +Z).
        /// The flown copy is turned this far about Y so its real nose is the flight forward (+Z); Studio modelYawOffset adds to it.</summary>
        public const float PrefabNoseYaw = 180f;
        /// <summary>Engine nozzle objects of the Mark_2 prefab (inactive there; the 3P copy runs and re-aims them).</summary>
        public const string NozzleName = "Afterburner";

        const string FirstPersonPref = "xa.shuttle.firstPerson";
        static int s_firstPerson = -1;   // cached PlayerPrefs value (-1 = not read yet)
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void ResetStatics() => s_firstPerson = -1;

        /// <summary>Cockpit (first person) view in the shuttle, toggled with V; the last view is remembered across flights and sessions.</summary>
        public static bool FirstPerson
        {
            get { if (s_firstPerson < 0) s_firstPerson = PlayerPrefs.GetInt(FirstPersonPref, 0) == 1 ? 1 : 0; return s_firstPerson == 1; }
            set { s_firstPerson = value ? 1 : 0; PlayerPrefs.SetInt(FirstPersonPref, s_firstPerson); PlayerPrefs.Save(); }
        }

        /// <summary>The player is seated at the helm seat of an active shuttle mission (flying or landed, not out on foot).</summary>
        public static bool InSeat => Active && CockpitSeat.Occupied != null && !TonysMoonVisit.IsActive;

        /// <summary>The shuttle has touched down on a surface body (Tony's Moon). Its model is <see cref="SpaceSystemBuilder.ShipModel"/>, or a refuel stand-in while borrowed.</summary>
        public static bool ParkedOnSurface
        {
            get
            {
                var me = Instance;
                if (me != null && me._useShuttleModel && TonysMoonLanding.ShuttleTouchedDown) return true;
                return me != null && me.Mission != null && me.Mission.parkedOut && PlayerOnFootNearParked(40f);
            }
        }

        /// <summary>Hook for the Grasshopper Refuel surface-park path: the parked shuttle's model (a visual copy in the space scene) while it
        /// sits on a surface body. False when no shuttle is parked out.</summary>
        public static bool TryGetParkedSurfaceShuttle(out Transform model)
        {
            model = null;
            var me = Instance;
            var d = D;
            if (me != null && me._recallFlyer != null) { model = me._recallFlyer.transform; return true; }
            if (me != null && me._surfaceStandIn != null) { model = me._surfaceStandIn.transform; return true; }   // on foot beside it: the stand-in in the ship scene
            if (me != null && me._refuelStandIn != null) { model = me._refuelStandIn.transform; return true; }
            if (me != null && me._useShuttleModel && TonysMoonLanding.ShuttleTouchedDown)
            {
                model = d != null && d.Builder != null ? d.Builder.ShipModel : null;
                return model != null;
            }
            return false;
        }

        /// <summary>The bay shuttle must not be shown while the flyable one is out (flying, parked on a surface, or swapping).</summary>
        public static bool BayShuttleHidden
        {
            get
            {
                if (Active || Busy) return true;
                var m = Instance != null ? Instance.Mission : XenoarchRuntime.Session?.Exploration?.Ship?.shuttleMission;
                return m != null && m.parkedOut;
            }
        }

        const string ParkedKind = "parkedShuttle";

        /// <summary>Seat prompt while the shuttle holds the seat (the pilot appends "R: Take the controls").</summary>
        public static string SeatPrompt
        {
            get
            {
                if (ParkedOnSurface && !TonysMoonVisit.IsActive && !Busy) return "E: Exit shuttle";
                return null;
            }
        }
        public static string MothershipName
        {
            get { var def = X != null ? X.ShipDefinition : null; return def != null && !string.IsNullOrEmpty(def.displayName) ? def.displayName : "mothership"; }
        }

        static SpaceFlightSettings S => SpaceFlightSettings.Active;
        static SpaceFlightDirector D => SpaceFlightDirector.Instance;
        static ExplorationService X => XenoarchRuntime.Session?.Exploration;

        bool _active, _busy, _useShuttleModel, _motherStored, _restoring, _restoreTried, _refuelBorrowed;
        GameObject _refuelStandIn;
        GameObject _mother;
        SpaceAnchor _motherAnchor;
        float _motherRadius = 40f;
        ShuttleBayShuttle _hiddenBay;
        float _denyToastAt, _helmToastAt;
        ShipState _seenShip;

        public Phase CurrentPhase => Mission != null ? (Phase)Mission.phase : Phase.InShip;
        public ShuttleMissionState Mission
        {
            get
            {
                var x = X; if (x == null) return null;
                if (x.Ship.shuttleMission == null) x.Ship.shuttleMission = new ShuttleMissionState();
                return x.Ship.shuttleMission;
            }
        }

        public SpaceVector3d MothershipPosition { get { var m = Mission; return m != null ? new SpaceVector3d(m.motherX, m.motherY, m.motherZ) : SpaceVector3d.Zero; } }
        public double DistanceToMothership
        {
            get { var d = D; return Active && d != null && d.Origin != null ? SpaceVector3d.Distance(d.Origin.Focus, MothershipPosition) : 0.0; }
        }
        public bool MothershipInDockRange => Active && !_busy && CurrentPhase == Phase.Piloting && DistanceToMothership <= S.shuttle.dockRangeMeters;
        /// <summary>Tether wall radius (m) around the mothership, fixed at launch. Phase 3 acts on it.</summary>
        public float TetherRadiusMeters => Mission != null ? Mission.tetherRadiusMeters : 0f;
        public bool InTetherWarning => Active && TetherRadiusMeters > 0f && DistanceToMothership >= TetherRadiusMeters * S.shuttle.tetherWarnFraction;
        public bool OutsideTether => Active && TetherRadiusMeters > 0f && DistanceToMothership > TetherRadiusMeters;

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
            if (!SceneLoader.ReadyGates.Contains(RestoreBusyStatus)) SceneLoader.ReadyGates.Add(RestoreBusyStatus);
            PlacedWorldDirector.Register(ParkedKind, SpawnParkedVisual);
        }

        static string RestoreBusyStatus() => Instance != null && Instance._restoring ? "Restoring parked shuttle" : null;

        void OnDestroy() { if (Instance == this) Instance = null; }

        // ---------------------------------------------------------------- hooks used by the pilot / docking / saves

        /// <summary>The ion profile in use: the shuttle's while it is out, else the ship's.</summary>
        public static SpaceFlightSettings.IonSettings Ion(SpaceFlightSettings s)
            => Active && s.shuttle != null && s.shuttle.ion != null ? s.shuttle.ion : s.ion;

        /// <summary>3P model swap for <see cref="SpaceSystemBuilder.EnsureShipModel"/>.</summary>
        public static bool FlownPrefab(SpaceFlightSettings s, out GameObject prefab, out float scale, out float yaw)
        {
            prefab = null; scale = 1f; yaw = 0f;
            if (Instance == null || !Instance._useShuttleModel || s == null || s.shuttle == null) return false;
            var def = X != null ? X.ShipDefinition : null;
            prefab = s.shuttle.shuttlePrefabOverride != null ? s.shuttle.shuttlePrefabOverride : def != null ? def.shuttlePrefab : null;
            if (prefab == null) return false;
            scale = s.shuttle.modelScale > 0.001f ? s.shuttle.modelScale : def != null && def.shuttleScale > 0.01f ? def.shuttleScale : 1f;
            yaw = PrefabNoseYaw + s.shuttle.modelYawOffset;
            return true;
        }

        /// <summary>Sublight / FTL while the shuttle is out: ACCESS DENIED (ion only). True = denied.</summary>
        public static bool DeniesDrive(string drive)
        {
            if (!Active) return false;
            if (Time.unscaledTime >= Instance._denyToastAt)
            {
                Instance._denyToastAt = Time.unscaledTime + 1.5f;
                Toast.Show($"ACCESS DENIED  ·  {drive}: shuttle is ion only", 3f);
            }
            return true;
        }

        /// <summary>R while flying the shuttle: no walkable cabin in space, so the helm stays taken. True = blocked.
        /// Touched down on a surface body, R is free: it hands the controls back and E leaves the seat.</summary>
        public static bool BlocksHelmRelease()
        {
            if (!Active) return false;
            if (TonysMoonLanding.ShuttleTouchedDown && !Busy) return false;
            if (Time.unscaledTime >= Instance._helmToastAt)
            {
                Instance._helmToastAt = Time.unscaledTime + 2f;
                Toast.Show($"Shuttle: fly back to the {MothershipName} and press [{S.keys.landOrDock}] to dock.", 4f);
            }
            return true;
        }

        // Mid-flight saves "as docked": mothership pose, shuttle back in the bay, player where they stood aboard.
        // Parked-on-surface saves keep the shuttle on the body (body-local pose, tanks, bay empty) and the player where they were.
        bool _saveSwap, _sLocSwap;
        Vector3 _sLocPos; float _sLocYaw;
        bool _sHasPose, _sLanded, _sDocked, _sDeployed; double _sx, _sy, _sz; Quaternion _sRot; int _sMode, _sPhase; string _sBody;

        public static void BeginSave()
        {
            var me = Instance; var x = X;
            if (me == null || x == null) return;
            var sh = x.Ship; var m = me.Mission;
            if (m == null) return;
            bool recalling = me._recalling;
            bool parked = !recalling && (m.parkedOut || (me._active && me._useShuttleModel && TonysMoonLanding.ShuttleTouchedDown));
            if (!me._active && !parked && !recalling) return;
            me._saveSwap = true;
            var loc = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Location : null;
            me._sParkedOut = m.parkedOut;
            me._sParkedBodyId = m.parkedBodyId;
            me._sParkedPlaceId = m.parkedPlaceId;
            me._sParkedSeated = m.parkedSeated;
            me._sHasParkedPlayerPose = m.hasParkedPlayerPose;
            if (recalling)
            {
                // A save mid-recall resolves to docked in the bay.
                if (loc != null && m.hasReturnPose)
                {
                    me._sLocSwap = true; me._sLocPos = loc.position; me._sLocYaw = loc.yaw;
                    loc.position = m.returnPosition; loc.yaw = m.returnYaw;
                }
                m.parkedOut = false;
                m.parkedSeated = false;
                m.hasParkedPlayerPose = false;
                m.parkedPlaceId = null;
            }
            else if (parked)
            {
                if (me._useShuttleModel && !TonysMoonLandedFrame.IsAttached) me.CaptureParkedPose();   // on foot the pose is frozen (space and ship worlds differ)
                m.parkedOut = true;
                m.deployed = true;
                m.phase = (int)Phase.Landed;
                m.parkedSeated = me._useShuttleModel && InSeat && !TonysMoonVisit.IsActive;
                if (TonysMoonVisit.IsActive || TonysMoonLandedFrame.IsShuttleMode) me.CapturePlayerSurfacePose();
                else if (!me._useShuttleModel) { /* already aboard the mothership: keep the player's ship-side pose */ }
                else m.hasParkedPlayerPose = false;
                if (m.parkedSeated && loc != null && D != null && D.Origin != null)
                {
                    me._sLocSwap = true; me._sLocPos = loc.position; me._sLocYaw = loc.yaw;
                    loc.position = D.Origin.FocusWorld; loc.yaw = D.Origin.FocusRotation.eulerAngles.y;
                }
                else if (TonysMoonLandedFrame.IsShuttleMode && loc != null && me._haveSeatPos)
                {
                    // On foot beside the shuttle the player stands in the surface frame (far above the ship interior): save the seat as the
                    // fallback location so a failed surface restore can never drop them into the void.
                    me._sLocSwap = true; me._sLocPos = loc.position; me._sLocYaw = loc.yaw;
                    loc.position = me._seatPos; loc.yaw = me._seatRot.eulerAngles.y;
                }
            }
            else
            {
                if (loc != null && m.hasReturnPose)
                {
                    me._sLocSwap = true; me._sLocPos = loc.position; me._sLocYaw = loc.yaw;
                    loc.position = m.returnPosition; loc.yaw = m.returnYaw;
                }
                m.parkedOut = false;
                m.parkedSeated = false;
                m.hasParkedPlayerPose = false;
                m.parkedPlaceId = null;
            }
            me._sHasPose = sh.hasSpacePose; me._sLanded = sh.landed; me._sDocked = sh.docked; me._sMode = sh.spaceMode; me._sBody = sh.currentBodyId;
            me._sx = sh.spacePosX; me._sy = sh.spacePosY; me._sz = sh.spacePosZ; me._sRot = sh.spaceRotation;
            me._sDeployed = m.deployed; me._sPhase = m.phase;
            bool swapShipToMother = recalling || (!parked && me._active) || (parked && me._useShuttleModel);
            if (recalling) swapShipToMother = false;   // already aboard the mothership
            if (parked && !me._useShuttleModel) swapShipToMother = false;
            if (swapShipToMother)
            {
                sh.hasSpacePose = m.motherHadSpacePose;
                sh.spacePosX = m.motherX; sh.spacePosY = m.motherY; sh.spacePosZ = m.motherZ; sh.spaceRotation = m.motherRotation;
                sh.landed = false; sh.docked = false; sh.spaceMode = (int)SpaceFlightMode.Parked;
                if (!string.IsNullOrEmpty(m.bodyId)) sh.currentBodyId = m.bodyId;
            }
            if (recalling || !parked) { m.deployed = false; m.phase = (int)Phase.InShip; }
        }

        public static void EndSave()
        {
            var me = Instance; var x = X;
            if (me == null || x == null || !me._saveSwap) return;
            me._saveSwap = false;
            if (me._sLocSwap)
            {
                me._sLocSwap = false;
                var loc = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Location : null;
                if (loc != null) { loc.position = me._sLocPos; loc.yaw = me._sLocYaw; }
            }
            var sh = x.Ship; var m = me.Mission;
            sh.hasSpacePose = me._sHasPose; sh.landed = me._sLanded; sh.docked = me._sDocked; sh.spaceMode = me._sMode; sh.currentBodyId = me._sBody;
            sh.spacePosX = me._sx; sh.spacePosY = me._sy; sh.spacePosZ = me._sz; sh.spaceRotation = me._sRot;
            m.deployed = me._sDeployed; m.phase = me._sPhase;
            m.parkedOut = me._sParkedOut;
            m.parkedBodyId = me._sParkedBodyId;
            m.parkedPlaceId = me._sParkedPlaceId;
            m.parkedSeated = me._sParkedSeated;
            m.hasParkedPlayerPose = me._sHasParkedPlayerPose;
        }

        // ---------------------------------------------------------------- launch

        /// <summary>E on the bay shuttle is legal: the ship holds orbit at a body, nobody has the helm, nothing is loading.</summary>
        public bool CanLaunch(out string reason)
        {
            reason = null;
            var s = S; var x = X; var d = D;
            if (!s.general.enabled || s.shuttle == null || !s.shuttle.enabled) { reason = "flyable shuttle is off (Studio: Shuttle Flight)"; return false; }
            if (_active || _busy) { reason = "already out"; return false; }
            if (Mission != null && Mission.parkedOut) { reason = "the shuttle is parked on the surface — Recall it from Inventory"; return false; }
            var session = XenoarchRuntime.Session;
            if (x == null || session == null || !session.AboardShip || SceneManager.GetActiveScene().name != SceneNames.ShipStarter) { reason = "board the ship first"; return false; }
            if (Scenes.SceneLoader.Busy) { reason = "busy"; return false; }
            var ftl = ShipFtlSequence.Active;
            if (ftl != null && ftl.Running) { reason = "FTL in progress"; return false; }
            if (d == null || d.Pilot == null) { reason = "flight systems offline"; return false; }
            if (x.Ship.landed || x.Ship.docked || TonysMoonLanding.IsTouchedDown) { reason = "the ship must be holding orbit, not landed or docked"; return false; }
            var body = x.CurrentBody;
            if (body == null) { reason = "hold orbit at a planet or moon first"; return false; }
            if (body.kind == CelestialKind.Station) { reason = "the shuttle does not fly from stations"; return false; }
            if (d.Pilot.Controlling || CockpitSeat.Occupied != null) { reason = "leave the helm seat first"; return false; }
            if (d.Mode != SpaceFlightMode.Parked) { reason = "the ship must be holding orbit (park it or drop out at a body)"; return false; }
            if (x.Ship.hasSpacePose && d.Origin != null && d.Builder != null && d.Builder.TryGetBodyPosition(body.Id, out var bp, out float r))
            {
                double dist = SpaceVector3d.Distance(d.Origin.Focus, bp);
                double limit = ParkDistance(body.Id, r, s) * Mathf.Max(1f, s.shuttle.orbitHoldParkMultiple);
                if (dist > limit) { reason = $"not in an orbit hold at {body.displayName} ({dist / 1000.0:0} km out, hold within {limit / 1000.0:0} km)"; return false; }
            }
            return true;
        }

        /// <summary>Centre distance of the ship's park pose at a body (same rule as SpaceFlightDirector.Park).</summary>
        public static double ParkDistance(string bodyId, float farRadius, SpaceFlightSettings s)
        {
            float navR = TonysMoonApproach.NavigationRadius(bodyId, farRadius);
            float cap = Mathf.Max(1000f, 0.1f * s.scale.metersPerAU);
            float alt = TonysMoonIds.IsBody(bodyId) ? TonysMoonApproach.DriveDropAltitudeMeters : navR * (s.scale.parkOrbitRadii - 1f);
            alt = Mathf.Min(Mathf.Max(alt, 1000f), cap);
            return navR + alt;
        }

        public bool Launch()
        {
            if (!CanLaunch(out var why)) { Toast.Show($"Shuttle: {why}.", 4f); return false; }
            var loader = XenoarchRuntime.Scenes;
            var player = PlayerRigLocator.Find() as FirstPersonController;
            var seat = FindHelmSeat();
            if (loader == null || player == null || seat == null)
            {
                Toast.Show(seat == null ? "Shuttle: no helm seat found aboard." : "Shuttle: no player.", 4f);
                return false;
            }
            _busy = true;
            var body = X.CurrentBody;
            bool ok = loader.CoverWhile("Shuttle launch", $"Shuttle away below the {MothershipName}{(body != null ? $"  ·  {body.displayName}" : "")}",
                () => LaunchRoutine(player, seat), S.shuttle.loadScreenMinSeconds);
            if (!ok) { _busy = false; Toast.Show("Shuttle: busy.", 3f); }
            return ok;
        }

        static CockpitSeat FindHelmSeat()
        {
            CockpitSeat any = null;
            foreach (var c in FindObjectsByType<CockpitSeat>(FindObjectsInactive.Exclude))
            {
                if (c == null || !c.isActiveAndEnabled) continue;
                if (c.console != null) return c;
                if (any == null) any = c;
            }
            return any;
        }

        IEnumerator LaunchRoutine(FirstPersonController player, CockpitSeat seat)
        {
            var x = X; var d = D; var s = S; var m = Mission;
            if (x == null || d == null || m == null) { Abort(player, "no session"); yield break; }
            m.phase = (int)Phase.Launching;
            m.deployed = true;
            m.oxygen01 = 1f;
            m.outsideSeconds = 0f; m.autoReturnLeft = 0f;
            m.hasReturnPose = true;
            m.returnPosition = player.Root.position;
            m.returnYaw = player.Root.eulerAngles.y;
            m.bodyId = x.Ship.currentBodyId;
            m.motherHadSpacePose = x.Ship.hasSpacePose;

            // Space view at the mothership's held pose (classic park when it had none); the stored pose keeps it shown.
            if (!d.SpaceViewShown) d.ShowSpaceView();
            d.StoreShipPose(true);   // the mothership's held pose (the focus is still the mothership here)
            yield return null;
            var o = d.Origin;
            if (o == null || d.Builder == null) { Abort(player, "space view unavailable"); yield break; }
            var mp = o.Focus; var mr = o.FocusRotation;
            m.motherX = mp.x; m.motherY = mp.y; m.motherZ = mp.z; m.motherRotation = mr;
            _motherStored = true;

            _active = true;
            _useShuttleModel = true;
            SpawnMother(d, s);
            d.Builder.DiscardShipModel();
            var model = d.Builder.EnsureShipModel(s);
            float shuttleR = model != null ? d.Builder.ShipModelRadius : 10f;

            // Below = toward the body centre (else the ship's own down).
            Vector3 down = mr * Vector3.down;
            float bodyR = 0f;
            bool haveBody = d.Builder.TryGetBodyPosition(m.bodyId, out var bp, out bodyR);
            if (haveBody) { var to = bp - mp; if (to.Magnitude > 1.0) down = to.Normalized.ToVector3(); }
            double gap = _motherRadius + shuttleR + s.shuttle.spawnGapMeters;
            d.Pilot.HaltMotion();
            o.ResetTo(mp + SpaceVector3d.From(down) * gap);
            o.FocusRotation = mr;

            // Tether wall around the mothership: its altitude above the surface + margin (Auto), else the Studio radius.
            float alt = haveBody ? (float)(SpaceVector3d.Distance(mp, bp) - TonysMoonApproach.NavigationRadius(m.bodyId, bodyR)) : 0f;
            m.tetherRadiusMeters = s.shuttle.tetherAuto && haveBody
                ? Mathf.Max(500f, alt + s.shuttle.tetherMarginMeters)
                : Mathf.Max(500f, s.shuttle.tetherRadiusMeters);
            Debug.Log($"[Shuttle] Launch at {m.bodyId}: mothership {alt:0} m above the {(haveBody ? TonysMoonApproach.NavigationRadius(m.bodyId, bodyR) : 0f):0} m surface radius; " +
                      $"shuttle {gap:0} m below; tether {m.tetherRadiusMeters:0} m ({(s.shuttle.tetherAuto ? "auto" : "Studio")}); shuttle ion cap {Ion(s).maxSpeed:0} m/s");

            HideBay(true);

            bool seated = seat.IsOccupied;
            if (!seated && !seat.Sit(player, () => seated = true)) { Abort(player, "the helm seat is taken"); yield break; }
            for (float t = 0f; !seated && t < 5f; t += Time.unscaledDeltaTime) yield return null;
            if (!seated) { Abort(player, "could not sit at the helm"); yield break; }
            d.Pilot.TakeControls();   // (no StoreShipPose: the focus is the shuttle now, the mothership pose stays at its orbit hold)
            if (!d.Pilot.Controlling) { Abort(player, "flight controls unavailable"); yield break; }
            m.phase = (int)Phase.Piloting;
            x.NotifyChanged();
            _busy = false;
            Toast.Show($"Shuttle away: ion only. Fly back to the {MothershipName} and press [{s.keys.landOrDock}] to dock.", 6f);
        }

        void Abort(FirstPersonController player, string why)
        {
            Debug.LogWarning($"[Shuttle] Launch aborted: {why}");
            var d = D;
            RestoreMothership(d);
            if (player != null) ReturnPlayer(player, null);
            EndMission(d);
            Toast.Show($"Shuttle: launch aborted ({why}).", 5f);
        }

        // ---------------------------------------------------------------- dock / land / oxygen

        /// <summary>G within dock range of the mothership: reverse load screen, exact pose back aboard.</summary>
        public void BeginDock() => BeginReturn("Docking", $"{MothershipName} shuttle bay", false);

        /// <summary>Phase 3 hook: zero oxygen = the player dies and respawns on the ship (Anthony, 4 Dec 2026).</summary>
        public void OxygenDepleted()
        {
            if (S.shuttle.zeroOxygen == SpaceFlightSettings.ShuttleZeroOxygen.WarnOnly) { Toast.Show("Shuttle oxygen empty.", 4f); return; }
            BeginReturn("Oxygen depleted", $"You blacked out. Recovered aboard the {MothershipName}.", true);
        }

        void BeginReturn(string title, string subtitle, bool respawn)
        {
            if (!_active || _busy) return;
            var loader = XenoarchRuntime.Scenes;
            if (loader == null) return;
            _busy = true;
            if (!loader.CoverWhile(title, subtitle, () => ReturnRoutine(respawn), S.shuttle.loadScreenMinSeconds)) _busy = false;
        }

        IEnumerator ReturnRoutine(bool respawn)
        {
            var d = D; var m = Mission;
            if (m != null) m.phase = (int)Phase.Docking;
            yield return null;
            if (d != null && d.Pilot != null) { d.Pilot.HaltMotion(); d.Pilot.ReleaseControls(); }
            DMI.Xenoarch.Ship.ShipInteriorSleeper.Wake("dock");
            RestoreMothership(d);
            if (m != null && S.shuttle.refillOnDock) m.oxygen01 = 1f;
            ShuttleTanks.RefillFromShip("dock");   // Anthony, 4 Dec 2026: main first, then the rover reserve, 1:1 from the ship tank
            var player = PlayerRigLocator.Find() as FirstPersonController;
            ReturnPlayer(player, respawn ? ShipTravel.ShipSpawnShuttleBay : null);
            EndMission(d);
            yield return null;
        }

        /// <summary>G at the mothership's planet (one with landing zones): the shuttle descent scene as before.</summary>
        public void LandAtPlanet(CelestialBodyDefinition body)
        {
            if (!_active || _busy || body == null) return;
            var x = X; var d = D;
            var gate = BodyGates.LandingBlock(XenoarchRuntime.Session, body);
            if (gate != null) return;   // shown as a toast
            if (d != null && d.Pilot != null) { d.Pilot.HaltMotion(); d.Pilot.ReleaseControls(); }
            RestoreMothership(d);
            ReturnPlayer(PlayerRigLocator.Find() as FirstPersonController, null);
            EndMission(d);
            string site = x != null ? x.Ship.shuttleSiteId : "";
            if (!ShipTravel.TakeShuttle(site, out var why)) Toast.Show($"Shuttle: {why}.", 4f);
        }

        void RestoreMothership(SpaceFlightDirector d)
        {
            var x = X; var m = Mission;
            if (x == null || m == null || !m.deployed) return;
            if (!_motherStored) { x.Ship.hasSpacePose = m.motherHadSpacePose; return; }   // aborted before the pose was taken
            if (!string.IsNullOrEmpty(m.bodyId)) x.Ship.currentBodyId = m.bodyId;
            if (x.Ship.landed || x.Ship.docked) x.SetLanded(false, false);
            if (d != null && d.Origin != null)
            {
                d.Origin.ResetTo(MothershipPosition);
                d.Origin.FocusRotation = m.motherRotation;
                d.StoreShipPose(true);
            }
            else
            {
                x.Ship.spacePosX = m.motherX; x.Ship.spacePosY = m.motherY; x.Ship.spacePosZ = m.motherZ;
                x.Ship.spaceRotation = m.motherRotation;
            }
            x.Ship.hasSpacePose = m.motherHadSpacePose;
            if (d != null)
            {
                if (d.Mode != SpaceFlightMode.Parked) d.SetMode(SpaceFlightMode.Parked);
                d.SetDrive(SpaceDrive.Ion);
                if (d.Docking != null) d.Docking.ResetState();
            }
        }

        void ReturnPlayer(FirstPersonController player, string spawnId)
        {
            HideBay(false);
            if (player == null) return;
            var m = Mission;
            if (!string.IsNullOrEmpty(spawnId))
            {
                var sp = PlayerSpawnPoint.Find(spawnId);
                if (sp != null) { player.Teleport(sp.transform.position, Quaternion.Euler(0f, sp.transform.eulerAngles.y, 0f)); return; }
            }
            if (m != null && m.hasReturnPose) { player.Teleport(m.returnPosition, Quaternion.Euler(0f, m.returnYaw, 0f)); return; }
            var bay = PlayerSpawnPoint.Find(ShipTravel.ShipSpawnShuttleBay) ?? PlayerSpawnPoint.Find(ShipTravel.ShipSpawnAirlock);
            if (bay != null) player.Teleport(bay.transform.position, Quaternion.Euler(0f, bay.transform.eulerAngles.y, 0f));
        }

        void EndMission(SpaceFlightDirector d)
        {
            var m = Mission; var x = X;
            _active = false; _useShuttleModel = false; _busy = false; _motherStored = false;
            _recalling = false; _returning = false;
            DestroyRecallFlyer();
            _boarding = false; _exiting = false; _haveSeatPos = false; _gearModel = null; _gearApplied = -1; _gear.Clear();
            DestroySurfaceStandIn();
            if (TonysMoonLanding.ShuttleTouchedDown) TonysMoonLanding.ClearTouchedDown();
            if (m != null)
            {
                m.deployed = false; m.phase = (int)Phase.InShip; m.autoReturnLeft = 0f; m.outsideSeconds = 0f;
                ClearParkedRecord(m);
            }
            if (d != null && d.Builder != null) d.Builder.DiscardShipModel();
            DestroyMother();
            x?.NotifyChanged();
        }

        // ---------------------------------------------------------------- per frame

        void Update()
        {
            TickRecallInput();
            var x = X;
            if (x != null && x.Ship != _seenShip)
            {
                _seenShip = x.Ship;
                // New game / load: drop any live copy, then restore a parked shuttle or complete a mid-flight leftover to the ship.
                if (_active && !_busy) { _active = false; _useShuttleModel = false; DestroyMother(); }
                var m = Mission;
                _restoreTried = false;
                RepairMothershipLanded(x, m);
                if (m != null && m.parkedOut) BeginRestoreParked();
                else
                {
                    HideBay(false);
                    if (m != null && m.deployed && !_active && !_busy)
                    {
                        x.Ship.spacePosX = m.motherX; x.Ship.spacePosY = m.motherY; x.Ship.spacePosZ = m.motherZ; x.Ship.spaceRotation = m.motherRotation;
                        x.Ship.hasSpacePose = m.motherHadSpacePose;
                        m.deployed = false; m.phase = (int)Phase.InShip;
                    }
                }
            }
            if (_restoring) return;
            if (!_active || _busy)
            {
                var pending = Mission;
                if (pending != null && pending.parkedOut && !_restoring && !_restoreTried) BeginRestoreParked();
                return;
            }
            var session = XenoarchRuntime.Session;
            bool aboard = session != null && session.AboardShip && SceneManager.GetActiveScene().name == SceneNames.ShipStarter;
            var d = D;
            if (!aboard || d == null)
            {
                // Left the ship scene: keep a parked-out record (the shuttle stays on the body), otherwise end the mission.
                var left = Mission;
                if (left != null && left.parkedOut)
                {
                    if (_useShuttleModel && !TonysMoonLandedFrame.IsAttached) CaptureParkedPose();
                    if (TonysMoonLanding.ShuttleTouchedDown) TonysMoonLanding.ClearTouchedDown();
                    DestroySurfaceStandIn();
                    _active = false; _useShuttleModel = false;
                    DestroyMother();
                    if (d != null && d.Builder != null) d.Builder.DiscardShipModel();
                    HideBay(true);
                    return;
                }
                RestoreMothership(d);
                EndMission(d);
                return;
            }
            var mm = Mission;
            if (mm != null && mm.parkedOut && !_useShuttleModel)
            {
                // Aboard the mothership with the shuttle still parked on a body: don't treat this as a takeoff.
                HideBay(true);
                return;
            }
            if (mm != null)
            {
                var want = TonysMoonLanding.ShuttleTouchedDown ? Phase.Landed : Phase.Piloting;
                if (mm.phase == (int)Phase.Landed && want == Phase.Piloting && mm.phase != (int)Phase.Docking) ClearParkedRecord(mm);
                if (mm.phase != (int)want && mm.phase != (int)Phase.Docking) mm.phase = (int)want;
            }
            TickLanded();
        }

        void LateUpdate()
        {
            DMI.Xenoarch.Ship.ShipInteriorSleeper.Tick();
            if (!_active) return;
            var d = D;
            if (d == null || d.Origin == null || d.Builder == null) return;
            if (_useShuttleModel && _mother == null) SpawnMother(d, S);
            if (_motherAnchor != null)
            {
                _motherAnchor.position = MothershipPosition;
                _motherAnchor.Place();
                var m = Mission;
                if (m != null) _mother.transform.rotation = m.motherRotation;
            }
            if (_useShuttleModel) ShuttleWings.TickFlown();
        }

        // ---------------------------------------------------------------- landed: gear, exit, re-board (Anthony, 4 Dec 2026)

        bool _boarding;
        int _gearApplied = -1;
        Transform _gearModel;
        readonly System.Collections.Generic.List<Transform> _gear = new System.Collections.Generic.List<Transform>();
        FirstPersonController _exitInputOwner;
        IInteractionInput _exitInput;

        bool _exiting, _haveSeatPos, _standingOk, _surfaceStoodOnce;
        float _exitStartedAt;
        Vector3 _seatPos; Quaternion _seatRot;
        GameObject _surfaceStandIn, _surfaceBlocker;
        float _noGroundSince = -1f, _nextSurfaceWatch, _surfaceWatchArmedAt = -1f;
        static float s_surfaceEntryAt = -10f;
        /// <summary>Stepping out / re-boarding is running (fade, surface load, seat swap).</summary>
        public static bool Exiting => Instance != null && (Instance._exiting || Instance._boarding);
        /// <summary>Just stepped out: the board prompt ignores the very key press that opened the hatch.</summary>
        public static bool JustSteppedOut => Time.unscaledTime - s_surfaceEntryAt < 0.75f;
        /// <summary>The shuttle's on-foot surface frame has the stand-in up (the player may be outside).</summary>
        public static bool SurfaceStandInUp => Instance != null && Instance._surfaceStandIn != null;

        /// <summary>A mothership ShipState saved while the shuttle touched down (before the shuttle/mothership separation) can say "the ship is
        /// landed here" with the ship pose equal to the shuttle's. A real mothership landing is at least land-near-min metres from the parked
        /// shuttle, so a ship pose on top of the shuttle means the shuttle's touchdown was written onto the mothership. Put it back in its orbit hold.</summary>
        const double ShuttleSiteRadiusM = 15.0;
        void RepairMothershipLanded(ExplorationService x, ShuttleMissionState m)
        {
            if (x == null || m == null || !m.parkedOut) return;
            var sh = x.Ship;
            if (sh == null || !sh.landed) return;
            if (m.parkedX == 0d && m.parkedY == 0d && m.parkedZ == 0d) return;
            var shipPos = new SpaceVector3d(sh.spacePosX, sh.spacePosY, sh.spacePosZ);
            var parkedPos = new SpaceVector3d(m.parkedX, m.parkedY, m.parkedZ);
            double dist = SpaceVector3d.Distance(shipPos, parkedPos);
            if (!sh.hasSpacePose || dist > ShuttleSiteRadiusM) return;
            bool haveMother = m.motherHadSpacePose && !(m.motherX == 0d && m.motherY == 0d && m.motherZ == 0d);
            Debug.LogWarning($"[Shuttle] Repairing a save: the mothership was marked landed {dist:0.0} m from the parked shuttle (the shuttle's touchdown leaked onto the ship). " +
                             $"Clearing landed/docked; mothership pose {(haveMother ? "restored from the launch record" : "cleared (orbit hold)")}.");
            sh.landed = false; sh.docked = false;
            if (haveMother)
            {
                sh.hasSpacePose = true;
                sh.spacePosX = m.motherX; sh.spacePosY = m.motherY; sh.spacePosZ = m.motherZ;
                sh.spaceRotation = m.motherRotation;
            }
            else sh.hasSpacePose = false;
            sh.spaceMode = (int)SpaceFlightMode.Parked;
            if (!string.IsNullOrEmpty(m.bodyId)) sh.currentBodyId = m.bodyId;
            x.NotifyChanged();
        }

        void TickLanded()
        {
            var d = D;
            if (d == null || d.Builder == null) return;
            bool touched = TonysMoonLanding.ShuttleTouchedDown;
            if (_exiting && Time.unscaledTime - _exitStartedAt > 90f)
            {
                // Failsafe: a step-out that never finished must not leave the screen black or the controls locked.
                Debug.LogWarning("[Shuttle] Exit watchdog: the step-out ran past 90 s; resetting.");
                _exiting = false;
                StartCoroutine(FadeScreen(0f));
            }
            SetGear(touched || TonysMoonLanding.IsDescending);
            // The parked pose is the space-world pose at touchdown. It is frozen while the moon is posed into the ship scene (on foot).
            if (touched && _useShuttleModel && !_refuelBorrowed && !_exiting && !TonysMoonLanding.IsDescending && !TonysMoonLandedFrame.IsAttached && Time.unscaledTime >= _nextParkedCaptureAt)
            {
                _nextParkedCaptureAt = Time.unscaledTime + 2f;
                CaptureParkedPose();
            }
            if (touched && _useShuttleModel) TickSurfaceWatch();
            if (!touched || !_useShuttleModel || _boarding || _exiting || _restoring || _refuelBorrowed || TonysMoonVisit.IsActive || TonysMoonLanding.IsDescending) return;
            // At touchdown E exits from either camera view; Space remains takeoff while controlling.
            var p = d.Pilot; var seat = CockpitSeat.Occupied;
            if (p == null || seat == null || seat.Transitioning) return;
            if (UIState.BlocksGameplay || UIState.ConsoleCursor) return;
            var player = PlayerRigLocator.Find() as FirstPersonController;
            if (player == null || !player.Seated) return;
            if (_exitInputOwner != player) { _exitInputOwner = player; _exitInput = player.GetComponentInChildren<IInteractionInput>(); }
            var kb = Keyboard.current;
            bool space = !p.Controlling && kb != null && kb.spaceKey.wasPressedThisFrame;
            bool e = (kb != null && kb.eKey.wasPressedThisFrame) || (_exitInput != null && _exitInput.InteractPressed);
            if (space || e) ExitShuttle();
        }

        /// <summary>Leave the seat onto the surface beside the landed shuttle. Works the same in the chase and the cockpit view: it never goes
        /// through the mothership's ramp / airlock. The moon's collision is brought up under the hatch first (behind a fade); the player is only
        /// released onto confirmed ground, otherwise they stay in the seat.</summary>
        void ExitShuttle()
        {
            if (_exiting || _boarding || _restoring) return;
            _exitStartedAt = Time.unscaledTime;
            StartCoroutine(ExitRoutine());
        }

        IEnumerator FadeScreen(float target)
        {
            var loader = XenoarchRuntime.Scenes;
            float secs = S != null && S.shuttle != null ? Mathf.Max(0f, S.shuttle.surfaceFadeSeconds) : 0.5f;
            if (loader == null || secs < 0.05f) yield break;
            float saved = loader.fadeDuration;
            loader.fadeDuration = secs;
            yield return loader.FadeTo(target);
            loader.fadeDuration = saved;
        }

        IEnumerator ExitRoutine()
        {
            _exiting = true;
            var d = D; var x = X; var cfg = S != null ? S.shuttle : null;
            var player = PlayerRigLocator.Find() as FirstPersonController;
            var seat = FindHelmSeat();
            float wait = cfg != null ? Mathf.Max(1f, cfg.exitGroundWaitSeconds) : 20f;
            float drop = cfg != null ? cfg.surfaceFrameDropMeters : 800f;
            if (d == null || d.Origin == null || player == null)
            {
                _exiting = false;
                Toast.Show("Shuttle: couldn't open the hatch (no player or space view). Try again.", 4f);
                yield break;
            }
            Debug.Log($"[Shuttle] Exit requested ({(FirstPerson ? "cockpit" : "chase")} view): shuttle touched down={TonysMoonLanding.ShuttleTouchedDown}, " +
                      $"mothership landed={x?.Ship.landed} (touched down={TonysMoonLanding.IsTouchedDown}).");
            if (d.Pilot != null && d.Pilot.Controlling) d.Pilot.ReleaseControls();
            _seatPos = player.Root.position; _seatRot = player.Root.rotation; _haveSeatPos = true;
            CaptureParkedPose();   // freeze the parked pose now: the space and ship worlds are still the same view
            yield return FadeScreen(1f);

            // Stand up (clean seat state), then bring the moon's surface up under the hatch.
            if (seat != null && seat.IsOccupied && !seat.Transitioning) seat.Stand();
            for (float t = 0f; (CockpitSeat.Occupied != null || (seat != null && seat.Transitioning)) && t < 3f; t += Time.unscaledDeltaTime) yield return null;
            if (CockpitSeat.Occupied != null && player.Seated) player.EndSeat();

            yield return null;
            yield return null;   // the pilot returns the camera rig to the interior view once the seat is empty (the walk layer is chosen from its mask)
            string why;
            if (!TonysMoonLandedFrame.BeginShuttle(drop, out why)) { yield return AbortExit($"couldn't bring the surface up ({why})"); yield break; }
            float t0 = Time.unscaledTime; bool ready = false;
            bool preparingToast = false;
            float deadline = wait;
            const float maxWait = 60f;
            while (Time.unscaledTime - t0 < deadline)
            {
                if (TonysMoonLandedFrame.ShuttleSiteReady()) { ready = true; break; }
                if (!preparingToast && Time.unscaledTime - t0 >= 2f)
                {
                    Toast.Show("Preparing surface...", 4f);
                    preparingToast = true;
                }
                // Extend while collision patches / the ground snap are still in flight.
                if (TonysMoonLandedFrame.ShuttleSiteStillLoading() && deadline < maxWait && (deadline - (Time.unscaledTime - t0)) < 1f)
                    deadline = Mathf.Min(maxWait, deadline + 5f);
                yield return null;
            }
            if (!ready) { yield return AbortExit("the surface under the hatch isn't ready yet"); yield break; }
            Debug.Log($"[Shuttle] Ground ready under the hatch after {Time.unscaledTime - t0:0.00} s (wait budget {deadline:0.0} s). parkedBodyLocal={Mission != null && Mission.parkedBodyLocal}.");
            if (!BuildSurfaceStandIn(out why)) { yield return AbortExit(why); yield break; }

            Vector3 feet = default; Quaternion look = Quaternion.identity; bool placed = false;
            float t1 = Time.unscaledTime;
            while (Time.unscaledTime - t1 < wait)
            {
                if (TryPickExitSpot(out feet, out look)) { placed = true; break; }
                yield return new WaitForSecondsRealtime(0.15f);
            }
            if (!placed) { yield return AbortExit("no clear ground beside the shuttle"); yield break; }
            player.Teleport(feet, look);
            UIState.FlightInputCaptured = false;
            yield return VerifyStanding(player, wait);
            if (!_standingOk) { yield return AbortExit("no ground detected under you"); yield break; }
            s_surfaceEntryAt = Time.unscaledTime;
            _surfaceStoodOnce = true;
            _surfaceWatchArmedAt = Time.unscaledTime;
            Debug.Log($"[Shuttle] Exit complete: on foot at {feet} (gap to collision confirmed), mothership landed={x?.Ship.landed}.");
            _exiting = false;
            yield return FadeScreen(0f);
            Toast.Show($"Out on {TonysMoonApproach.ActiveBodyName}. Aim at the shuttle and press E to board.", 6f);
        }

        IEnumerator AbortExit(string reason)
        {
            Debug.LogWarning($"[Shuttle] Exit aborted: {reason}. Putting the player back in the seat.");
            yield return BoardRoutine($"Shuttle: couldn't step out ({reason}). You're back in the seat. Try again in a moment.", false, true, endSurface: false);
        }

        IEnumerator VerifyStanding(FirstPersonController player, float wait)
        {
            _standingOk = false;
            float stable = 0f, t0 = Time.unscaledTime;
            while (Time.unscaledTime - t0 < wait)
            {
                yield return null;
                if (player == null) yield break;
                if (TonysMoonLandedFrame.FeetGap(player.Root.position, out float gap) && gap > -0.5f && gap < 1.5f)
                {
                    stable += Time.unscaledDeltaTime;
                    if (stable >= 0.3f) { _standingOk = true; yield break; }
                }
                else stable = 0f;
            }
        }

        /// <summary>Clear ground beside the stand-in (starboard, port, aft, bow), on collision that exists, not steep.</summary>
        bool TryPickExitSpot(out Vector3 feet, out Quaternion look)
        {
            feet = default; look = Quaternion.identity;
            if (_surfaceStandIn == null || !TryStandInBounds(out var b)) return false;
            var up = TonysMoonLandedFrame.UpWorld;
            var rot = _surfaceStandIn.transform.rotation;
            var right = Vector3.ProjectOnPlane(rot * Vector3.right, up);
            var fwd = Vector3.ProjectOnPlane(rot * Vector3.forward, up);
            if (right.sqrMagnitude < 1e-6f) right = Vector3.right;
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.forward;
            right.Normalize(); fwd.Normalize();
            float reach = Mathf.Max(2f, Mathf.Max(b.extents.x, b.extents.z)) + 4f;
            var offsets = new[] { right * reach, -right * reach, -fwd * reach, fwd * reach };
            for (int i = 0; i < offsets.Length; i++)
            {
                var probe = b.center + offsets[i];
                if (!TonysMoonLandedFrame.TryGroundAt(probe, out var ground, out float slope) || slope < 0.7f) continue;
                feet = ground + up * 0.8f;
                var toShuttle = Vector3.ProjectOnPlane(b.center - feet, up);
                look = toShuttle.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(toShuttle.normalized, up) : Quaternion.identity;
                return true;
            }
            return false;
        }

        bool TryStandInBounds(out Bounds b)
        {
            b = default;
            if (_surfaceStandIn == null) return false;
            bool any = false;
            foreach (var r in _surfaceStandIn.GetComponentsInChildren<Renderer>(false))
            {
                if (r == null || !r.enabled) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            return any;
        }

        /// <summary>A visual of the parked shuttle in the ship scene on the posed moon (its body-local parked pose), with a collision blocker
        /// the player can aim at to board.</summary>
        bool TryResolveStandInPose(out Vector3 pos, out Quaternion rot, out string why)
        {
            why = null; pos = default; rot = Quaternion.identity;
            var m = Mission;
            if (m == null) { why = "no parked shuttle pose"; return false; }

            PlanetaryLocalCollider col = null;
            bool haveCol = PlacedWorldDirector.TryBody(out _, out col) && col != null && col.Frame != null && col.Source != null;
            if (!haveCol)
            {
                col = TonysMoonPlanetForgeHook.LocalCollider;
                haveCol = col != null && col.Frame != null && col.Source != null;
            }

            if (haveCol && m.parkedBodyLocal)
            {
                var dir = Unity.Mathematics.math.normalizesafe((Unity.Mathematics.double3)(Unity.Mathematics.float3)m.parkedLocalPosition, new Unity.Mathematics.double3(0, 1, 0));
                double r = col.Source.SampleSurfaceRadius(dir) + m.parkedHeightAboveSurface;
                pos = col.Frame.TransformPoint((Vector3)(Unity.Mathematics.float3)(dir * r));
                rot = col.Frame.rotation * m.parkedLocalRotation;
                return true;
            }

            // t1068u: the shuttle surface frame's virtual contact IS the landing site (the moon was posed under the parked Focus).
            // Use that when body-local was never captured (TryBody needs GroundReady, which is only true after the frame is up).
            if (TonysMoonLandedFrame.IsShuttleMode)
            {
                pos = TonysMoonLandedFrame.ShipContactWorld;
                var up = TonysMoonLandedFrame.UpWorld;
                var fwd = Vector3.ProjectOnPlane(m.parkedRotation * Vector3.forward, up);
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(m.parkedRotation * Vector3.right, up);
                rot = fwd.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(fwd.normalized, up) : Quaternion.LookRotation(Vector3.forward, up);
                if (haveCol)
                {
                    var local = col.Frame.InverseTransformPoint(pos);
                    m.parkedLocalPosition = local;
                    m.parkedLocalRotation = Quaternion.Inverse(col.Frame.rotation) * rot;
                    m.parkedBodyLocal = true;
                    if (string.IsNullOrEmpty(m.parkedBodyId)) m.parkedBodyId = !string.IsNullOrEmpty(m.bodyId) ? m.bodyId : TonysMoonIds.BodyId;
                    double rr = Unity.Mathematics.math.length((Unity.Mathematics.double3)(Unity.Mathematics.float3)local);
                    m.parkedHeightAboveSurface = (float)(rr - col.Source.SampleSurfaceRadius(col.PlanetDirection(pos)));
                    UpsertParkedEntry(m);
                    Debug.Log($"[Shuttle] Parked body-local pose filled from the surface-frame contact at {pos}.");
                }
                return true;
            }

            why = "no parked shuttle pose";
            return false;
        }

        bool BuildSurfaceStandIn(out string why)
        {
            why = null;
            DestroyStandInInternal();
            if (!TryResolveStandInPose(out var pos, out var rot, out why)) return false;
            var go = BuildParkedCopy(SceneManager.GetActiveScene(), pos, rot);
            if (go == null) { why = "the shuttle model isn't available"; return false; }
            _surfaceStandIn = go;
            var up = TonysMoonLandedFrame.UpWorld;
            if (up.sqrMagnitude < 0.01f) up = Vector3.up;
            TonysMoonLandedFrame.TrySettleSurfaceShuttle(go.transform, up);
            if (TryStandInBounds(out var b))
            {
                _surfaceBlocker = new GameObject("Landed Shuttle Blocker");
                _surfaceBlocker.transform.SetPositionAndRotation(b.center, Quaternion.identity);
                var box = _surfaceBlocker.AddComponent<BoxCollider>();
                box.size = new Vector3(Mathf.Max(1f, b.size.x), Mathf.Max(0.5f, b.size.y - 0.4f), Mathf.Max(1f, b.size.z));
                box.center = new Vector3(0f, 0.2f, 0f);
                _surfaceBlocker.AddComponent<ShuttleSurfaceBoard>();
            }
            var parkedM = Mission; Debug.Log($"[Shuttle] Surface stand-in up at {pos} (body-local pose, {(parkedM != null ? parkedM.parkedHeightAboveSurface : 0f):0.0} m above the surface).");
            return true;
        }

        void DestroyStandInInternal()
        {
            if (_refuelStandIn != null && _refuelStandIn == _surfaceStandIn) { _refuelStandIn = null; _refuelBorrowed = false; }
            if (_surfaceStandIn != null) Object.Destroy(_surfaceStandIn);
            if (_surfaceBlocker != null) Object.Destroy(_surfaceBlocker);
            _surfaceStandIn = null; _surfaceBlocker = null;
        }

        public static void DestroySurfaceStandIn()
        {
            var me = Instance;
            if (me != null) me.DestroyStandInInternal();
        }

        /// <summary>The refuel run moved the stand-in: keep the new spot as the parked pose (body-local) and move the blocker with it.</summary>
        void ReparkSurfaceStandIn(Vector3 worldPos, Quaternion worldRot)
        {
            var m = Mission;
            if (m != null && PlacedWorldDirector.TryBody(out _, out var col))
            {
                var frame = col.Frame;
                var local = frame.InverseTransformPoint(worldPos);
                m.parkedLocalPosition = local;
                m.parkedLocalRotation = Quaternion.Inverse(frame.rotation) * worldRot;
                double rr = Unity.Mathematics.math.length((Unity.Mathematics.double3)(Unity.Mathematics.float3)local);
                m.parkedHeightAboveSurface = (float)(rr - col.Source.SampleSurfaceRadius(col.PlanetDirection(worldPos)));
                m.parkedBodyLocal = true;
                UpsertParkedEntry(m);
            }
            if (_surfaceBlocker != null && TryStandInBounds(out var b)) _surfaceBlocker.transform.position = b.center;
        }

        /// <summary>Safety net while on foot beside the shuttle: if no ground is found under the player for a few seconds (the moon isn't there,
        /// or the collision is gone) they go back to the seat with a toast instead of free-falling.</summary>
        void TickSurfaceWatch()
        {
            if (!TonysMoonLandedFrame.IsShuttleMode || _exiting || _boarding || _restoring || _refuelBorrowed
                || DMI.Xenoarch.Vehicles.RoverShuttleRefuel.Busy || DMI.Xenoarch.Vehicles.RoverVehicle.AnyOccupied) { _noGroundSince = -1f; return; }
            var player = PlayerRigLocator.Find() as FirstPersonController;
            if (player == null || player.Seated || !_surfaceStoodOnce) { _noGroundSince = -1f; return; }
            if (Time.unscaledTime < _nextSurfaceWatch) return;
            _nextSurfaceWatch = Time.unscaledTime + 0.2f;
            var pos = player.Root.position;
            var up = TonysMoonLandedFrame.UpWorld;
            bool ground = TonysMoonLandedFrame.FeetGap(pos, out float gap) && gap > -3f;
            if (!ground) ground = Physics.Raycast(pos + up * 0.5f, -up, 6f, ~0, QueryTriggerInteraction.Ignore);   // a dug floor / object still counts
            if (ground)
            {
                if (_surfaceWatchArmedAt < 0f) _surfaceWatchArmedAt = Time.unscaledTime;
                _noGroundSince = -1f;
                return;
            }
            // Grace after the first confirmed stand so a late patch swap cannot bounce them back into the seat.
            if (_surfaceWatchArmedAt < 0f || Time.unscaledTime - _surfaceWatchArmedAt < 0.5f) { _noGroundSince = -1f; return; }
            if (_noGroundSince < 0f) { _noGroundSince = Time.unscaledTime; return; }
            float limit = S != null && S.shuttle != null ? Mathf.Max(0.5f, S.shuttle.surfaceLostGroundSeconds) : 2f;
            if (Time.unscaledTime - _noGroundSince < limit) return;
            _noGroundSince = -1f;
            Debug.LogWarning($"[Shuttle] No ground under the player for {limit:0.0} s at {pos}: returning them to the seat.");
            StartCoroutine(BoardRoutine("Shuttle: lost the ground under you. You're back in the seat. Try stepping out again.", true, true));
        }

        /// <summary>After a load with the player on foot beside the parked shuttle: raise the surface, stand the player where they were (on
        /// confirmed ground), or leave them in the seat. Runs behind the load screen.</summary>
        IEnumerator RestoreOnFootRoutine(ShuttleMissionState m)
        {
            var player = PlayerRigLocator.Find() as FirstPersonController;
            var cfg = S != null ? S.shuttle : null;
            float wait = cfg != null ? Mathf.Max(1f, cfg.exitGroundWaitSeconds) : 20f;
            float drop = cfg != null ? cfg.surfaceFrameDropMeters : 800f;
            if (player == null) yield break;
            _seatPos = player.Root.position; _seatRot = player.Root.rotation; _haveSeatPos = true;
            string why = "the surface didn't finish loading";
            bool ok = false;
            if (TonysMoonLandedFrame.BeginShuttle(drop, out var beginWhy))
            {
                float t0 = Time.unscaledTime; bool ready = false;
                bool preparingToast = false;
                float deadline = wait;
                const float maxWait = 60f;
                while (Time.unscaledTime - t0 < deadline)
                {
                    if (TonysMoonLandedFrame.ShuttleSiteReady()) { ready = true; break; }
                    if (!preparingToast && Time.unscaledTime - t0 >= 2f)
                    {
                        Toast.Show("Preparing surface...", 4f);
                        preparingToast = true;
                    }
                    if (TonysMoonLandedFrame.ShuttleSiteStillLoading() && deadline < maxWait && (deadline - (Time.unscaledTime - t0)) < 1f)
                        deadline = Mathf.Min(maxWait, deadline + 5f);
                    yield return null;
                }
                if (ready)
                {
                    Debug.Log($"[Shuttle] Restore: ground ready after {Time.unscaledTime - t0:0.00} s.");
                    if (BuildSurfaceStandIn(out why) && PlacedWorldDirector.TryBody(out _, out var col))
                    {
                        var saved = col.Frame.TransformPoint(m.parkedPlayerLocal);
                        float t1 = Time.unscaledTime;
                        while (Time.unscaledTime - t1 < wait)
                        {
                            if (TonysMoonLandedFrame.TryGroundAt(saved, out var ground, out float slope) && slope > 0.5f)
                            {
                                var up = TonysMoonLandedFrame.UpWorld;
                                float above = Vector3.Dot(saved - ground, up);
                                var feet = above > -0.5f && above < 3f ? saved + up * 0.1f : ground + up * 0.8f;
                                player.Teleport(feet, Quaternion.Euler(0f, m.parkedPlayerYaw, 0f));
                                UIState.FlightInputCaptured = false;
                                ok = true;
                                break;
                            }
                            yield return new WaitForSecondsRealtime(0.15f);
                        }
                        if (ok)
                        {
                            yield return VerifyStanding(player, wait);
                            ok = _standingOk;
                            if (!ok) why = "no ground detected under the saved position";
                        }
                        else why = "no ground under the saved position";
                    }
                }
            }
            else why = beginWhy;
            if (ok)
            {
                s_surfaceEntryAt = Time.unscaledTime;
                _surfaceStoodOnce = true;
                _surfaceWatchArmedAt = Time.unscaledTime;
                Debug.Log("[Shuttle] Restore on foot: player placed on confirmed ground beside the parked shuttle.");
                yield break;
            }
            Debug.LogWarning($"[Shuttle] Restore on foot failed: {why}. Player goes to the seat.");
            yield return BoardRoutine($"Shuttle: the surface wasn't ready ({why}). You're in the seat. Press E to step out.", false, false);
        }

        /// <summary>"Board shuttle" (E on the parked shuttle) calls this: fade, put the moon back in the space view, sit at the helm again and
        /// take the controls so G lifts off.</summary>
        public static void BoardFromSurface()
        {
            var me = Instance;
            if (me == null || !me._active || me._boarding || me._exiting) return;
            me.StartCoroutine(me.BoardRoutine(null, true, true));
        }

        IEnumerator BoardRoutine(string toast, bool fadeOut, bool fadeIn, bool endSurface = true)
        {
            _boarding = true;
            if (fadeOut) yield return FadeScreen(1f);
            Debug.Log($"[Shuttle] Board: {(string.IsNullOrEmpty(toast) ? "player boarded from the surface" : toast)} (endSurface={endSurface})");
            if (endSurface)
            {
                TonysMoonLandedFrame.End();   // moon back to the space view, stand-in gone, gravity restored
                DestroyStandInInternal();
                _surfaceStoodOnce = false;
                _surfaceWatchArmedAt = -1f;
            }
            yield return null;
            var player = PlayerRigLocator.Find() as FirstPersonController;
            var seat = FindHelmSeat();
            if (player == null || seat == null)
            {
                _boarding = false; _exiting = false;
                if (fadeIn) yield return FadeScreen(0f);
                yield break;
            }
            if (_haveSeatPos) player.Teleport(_seatPos, _seatRot);
            yield return null;
            for (float t = 0f; (CockpitSeat.Occupied != null || seat.Transitioning) && t < 2f; t += Time.unscaledDeltaTime) yield return null;
            bool seated = false;
            if (!seat.Sit(player, () => seated = true))
            {
                _boarding = false; _exiting = false;
                if (fadeIn) yield return FadeScreen(0f);
                Toast.Show("Shuttle: couldn't take the seat. Press E at the helm seat.", 5f);
                yield break;
            }
            for (float t = 0f; !seated && t < 5f; t += Time.unscaledDeltaTime) yield return null;
            var d = D;
            bool controls = false;
            if (seated && d != null && d.Pilot != null && TonysMoonLanding.ShuttleTouchedDown) { d.Pilot.TakeControls(); controls = d.Pilot.Controlling; }
            Debug.Log($"[Shuttle] Board complete: seated={seated}, controls={controls}, mothership landed={X?.Ship.landed}.");
            _boarding = false; _exiting = false;
            if (fadeIn) yield return FadeScreen(0f);
            if (!string.IsNullOrEmpty(toast)) Toast.Show(toast, 5f);
        }


        /// <summary>The Mark_2 gear nodes are inactive in the prefab (and the skid offset counts them): out for the descent and while
        /// touched down, in once the shuttle has lifted off.</summary>
        void SetGear(bool deployed)
        {
            var model = D.Builder.ShipModel;
            if (model == null) return;
            if (_gearModel != model)
            {
                _gearModel = model; _gearApplied = -1; _gear.Clear();
                var def = X != null ? X.ShipDefinition : null;
                var names = def != null ? def.shuttleGearNames : null;
                if (names != null)
                    foreach (var t in model.GetComponentsInChildren<Transform>(true))
                        foreach (var n in names) if (t.name == n) { _gear.Add(t); break; }
            }
            int want = deployed ? 1 : 0;
            if (want == _gearApplied) return;
            _gearApplied = want;
            foreach (var g in _gear) if (g != null) g.gameObject.SetActive(deployed);
        }

        // ---------------------------------------------------------------- parked-on-surface persistence (Anthony, 4 Dec 2026, t1028-t1031)

        float _nextParkedCaptureAt;

        void CaptureParkedPose()
        {
            var m = Mission; var d = D;
            if (m == null || d == null || d.Origin == null) return;
            var o = d.Origin;
            m.parkedOut = true;
            m.parkedX = o.Focus.x; m.parkedY = o.Focus.y; m.parkedZ = o.Focus.z;
            m.parkedRotation = o.FocusRotation;
            if (string.IsNullOrEmpty(m.parkedBodyId)) m.parkedBodyId = m.bodyId;
            // t1068u: TryBody requires SeamlessSurface.GroundReady, which is only true after the shuttle frame is attached.
            // Capture body-local from the close-up frame while it is still in the same space as the 3P model (before BeginShuttle).
            PlanetaryLocalCollider col = null;
            string body = null;
            if (PlacedWorldDirector.TryBody(out body, out col) && col != null && col.Frame != null) { }
            else
            {
                col = TonysMoonPlanetForgeHook.LocalCollider;
                body = !string.IsNullOrEmpty(m.parkedBodyId) ? m.parkedBodyId : TonysMoonIds.BodyId;
                if (col == null || col.Frame == null || TonysMoonLandedFrame.IsAttached) col = null;
            }
            if (col != null && col.Frame != null && col.Source != null)
            {
                var model = d.Builder != null ? d.Builder.ShipModel : null;
                var pos = model != null ? model.position : o.FocusWorld;
                var rot = model != null ? model.rotation : o.FocusRotation;
                var frame = col.Frame;
                var local = frame.InverseTransformPoint(pos);
                m.parkedBodyId = body;
                m.parkedBodyLocal = true;
                m.parkedLocalPosition = local;
                m.parkedLocalRotation = Quaternion.Inverse(frame.rotation) * rot;
                double r = Unity.Mathematics.math.length((Unity.Mathematics.double3)(Unity.Mathematics.float3)local);
                m.parkedHeightAboveSurface = (float)(r - col.Source.SampleSurfaceRadius(col.PlanetDirection(pos)));
                UpsertParkedEntry(m);
                Debug.Log($"[Shuttle] Parked pose captured body-local on {body}, {m.parkedHeightAboveSurface:0.0} m above the surface.");
            }
            else
                Debug.Log($"[Shuttle] Parked pose captured in space only (body-local deferred until the surface frame is up).");
        }

        void CapturePlayerSurfacePose()
        {
            var m = Mission;
            var player = PlayerRigLocator.Find() as FirstPersonController;
            if (m == null || player == null) return;
            if (!PlacedWorldDirector.TryBody(out _, out var col)) { m.hasParkedPlayerPose = false; return; }
            m.hasParkedPlayerPose = true;
            m.parkedPlayerLocal = col.Frame.InverseTransformPoint(player.Root.position);
            m.parkedPlayerYaw = player.Root.eulerAngles.y;
        }

        static void ClearParkedRecord(ShuttleMissionState m)
        {
            if (m == null) return;
            if (!string.IsNullOrEmpty(m.parkedPlaceId))
            {
                XenoarchRuntime.Session?.World?.Unplace(m.parkedPlaceId);
                m.parkedPlaceId = null;
            }
            m.parkedOut = false;
            m.parkedSeated = false;
            m.hasParkedPlayerPose = false;
            m.parkedBodyLocal = false;
            m.parkedBodyId = null;
        }

        void UpsertParkedEntry(ShuttleMissionState m)
        {
            var w = XenoarchRuntime.Session?.World;
            if (w == null || m == null || !m.parkedBodyLocal) return;
            var e = w.FindPlaced(m.parkedPlaceId);
            if (e == null)
            {
                e = w.Place(ParkedKind, m.parkedBodyId, null, m.parkedLocalPosition, m.parkedLocalRotation, null, 1);
                m.parkedPlaceId = e.id;
            }
            e.kind = ParkedKind;
            e.bodyId = m.parkedBodyId;
            e.bodyLocal = true;
            e.scene = null;
            e.position = m.parkedLocalPosition;
            e.rotation = m.parkedLocalRotation;
            e.heightAboveSurface = m.parkedHeightAboveSurface;
        }

        void BeginRestoreParked()
        {
            var m = Mission;
            if (m == null || !m.parkedOut || _restoring || _busy || _restoreTried) return;
            _restoreTried = true;
            _restoring = true;
            HideBay(true);
            StartCoroutine(RestoreParkedRoutine());
        }

        IEnumerator RestoreParkedRoutine()
        {
            _restoring = true;
            HideBay(true);
            var m = Mission; var x = X;
            if (m == null || x == null) { _restoring = false; yield break; }
            // Wait for the ship scene and the space view (the load screen stays up via ReadyGates).
            float wait = 0f;
            while (wait < 20f)
            {
                var session = XenoarchRuntime.Session;
                bool scene = session != null && SceneManager.GetActiveScene().name == SceneNames.ShipStarter;
                var d = D;
                if (scene && d != null)
                {
                    if (!d.SpaceViewShown) d.ShowSpaceView();
                    if (d.Origin != null && d.Builder != null) break;
                }
                wait += Time.unscaledDeltaTime;
                yield return null;
            }
            var dir = D;
            if (dir == null || dir.Origin == null || dir.Builder == null) { _restoring = false; yield break; }

            bool withShuttle = m.parkedSeated || m.hasParkedPlayerPose;
            if (!withShuttle)
            {
                // Player is aboard the mothership: keep the ship in orbit, bay empty, shuttle parked on the body.
                _active = true;
                _useShuttleModel = false;
                _motherStored = true;
                m.deployed = true;
                m.phase = (int)Phase.Landed;
                HideBay(true);
                _restoring = false;
                yield break;
            }

            // Put the flown shuttle on the parked pose and re-enter the landed state.
            if (!TryApplyParkedFocus(m, dir))
            {
                // Body frame may not be ready yet: wait a little, then use the space-pose fallback.
                float g = 0f;
                while (g < 8f && !PlacedWorldDirector.TryBody(out _, out _)) { g += Time.unscaledDeltaTime; yield return null; }
                if (!TryApplyParkedFocus(m, dir)) { _restoring = false; Toast.Show("Shuttle: couldn't restore the parked shuttle.", 5f); yield break; }
            }
            _active = true;
            _useShuttleModel = true;
            _motherStored = true;
            m.deployed = true;
            m.phase = (int)Phase.Landed;
            dir.Builder.DiscardShipModel();
            dir.Builder.EnsureShipModel(S);
            dir.Builder.ShowShipModel(true);
            dir.Builder.PoseShipModel(dir.Origin.FocusWorld, dir.Origin.FocusRotation, Quaternion.identity);
            SpawnMother(dir, S);
            HideBay(true);
            SetGear(true);
            if (!TonysMoonLanding.RestoreTouchedDown(shuttle: true))
            {
                _restoring = false;
                Toast.Show("Shuttle: couldn't restore the landing.", 5f);
                yield break;
            }
            yield return null;
            if (m.parkedSeated)
            {
                var player = PlayerRigLocator.Find() as FirstPersonController;
                var seat = FindHelmSeat();
                if (player != null && seat != null)
                {
                    bool seated = false;
                    if (CockpitSeat.Occupied == null) seat.Sit(player, () => seated = true);
                    for (float t = 0f; !seated && CockpitSeat.Occupied == null && t < 4f; t += Time.unscaledDeltaTime) yield return null;
                }
            }
            else if (m.hasParkedPlayerPose)
            {
                yield return RestoreOnFootRoutine(m);
            }
            _restoring = false;
        }

        static bool TryApplyParkedFocus(ShuttleMissionState m, SpaceFlightDirector d)
        {
            var o = d.Origin;
            if (o == null) return false;
            if (m.parkedBodyLocal && PlacedWorldDirector.TryBody(out var body, out var col)
                && (string.IsNullOrEmpty(m.parkedBodyId) || m.parkedBodyId == body))
            {
                var dir = Unity.Mathematics.math.normalizesafe((Unity.Mathematics.double3)(Unity.Mathematics.float3)m.parkedLocalPosition, new Unity.Mathematics.double3(0, 1, 0));
                double r = col.Source.SampleSurfaceRadius(dir) + m.parkedHeightAboveSurface;
                var world = col.Frame.TransformPoint((Vector3)(Unity.Mathematics.float3)(dir * r));
                o.ResetTo(o.ToSpace(world));
                o.FocusRotation = col.Frame.rotation * m.parkedLocalRotation;
                // (the mothership pose is not written: the focus is the shuttle)
                return true;
            }
            if (m.parkedX == 0d && m.parkedY == 0d && m.parkedZ == 0d && m.parkedRotation == Quaternion.identity) return false;
            o.ResetTo(new SpaceVector3d(m.parkedX, m.parkedY, m.parkedZ));
            o.FocusRotation = m.parkedRotation.x == 0f && m.parkedRotation.y == 0f && m.parkedRotation.z == 0f && m.parkedRotation.w == 0f
                ? Quaternion.identity : m.parkedRotation;
            // (the mothership pose is not written: the focus is the shuttle)
            return true;
        }

        /// <summary>Hides the flown parked shuttle and returns a same-scene stand-in the Grasshopper Refuel run can fly. Null if none is parked.</summary>
        public static Transform BorrowParkedForRefuel(Scene scene)
        {
            var me = Instance;
            if (me == null || me._refuelBorrowed) return null;
            var m = me.Mission;
            if ((m == null || !m.parkedOut) && !ParkedOnSurface) return null;
            if (me._surfaceStandIn != null)
            {
                // t1052u: on foot beside the shuttle: the visual stand-in is already in the ship scene on the posed moon.
                me._refuelStandIn = me._surfaceStandIn;
                me._refuelBorrowed = true;
                if (me._surfaceBlocker != null) me._surfaceBlocker.SetActive(false);
                Debug.Log("[Shuttle] Grasshopper Refuel borrowed the surface stand-in.");
                return me._surfaceStandIn.transform;
            }
            var d = D;
            Vector3 pos; Quaternion rot;
            bool hideFlown = me._useShuttleModel && d != null && d.Builder != null && d.Builder.ShipModel != null;
            if (hideFlown)
            {
                pos = d.Builder.ShipModel.position;
                rot = d.Builder.ShipModel.rotation;
            }
            else if (!TryGetParkedWorldPose(out pos, out rot, out _)) return null;
            var copy = me.BuildParkedCopy(scene, pos, rot);
            if (copy == null) return null;
            me._refuelStandIn = copy;
            me._refuelBorrowed = true;
            if (hideFlown) d.Builder.ShowShipModel(false);
            if (!string.IsNullOrEmpty(m != null ? m.parkedPlaceId : null))
            {
                XenoarchRuntime.Session?.World?.Unplace(m.parkedPlaceId);
                m.parkedPlaceId = null;
            }
            return copy.transform;
        }

        /// <summary>Ends a Grasshopper Refuel borrow: destroys the stand-in and puts the flown shuttle back at the returned pose.</summary>
        public static void ReturnParkedFromRefuel(Vector3 worldPos, Quaternion worldRot)
        {
            var me = Instance;
            if (me == null) return;
            if (me._surfaceStandIn != null && me._refuelStandIn == me._surfaceStandIn)
            {
                me._refuelStandIn = null;
                me._refuelBorrowed = false;
                me._surfaceStandIn.transform.SetPositionAndRotation(worldPos, worldRot);
                me.ReparkSurfaceStandIn(worldPos, worldRot);
                if (me._surfaceBlocker != null) me._surfaceBlocker.SetActive(true);
                Debug.Log("[Shuttle] Grasshopper Refuel returned the surface stand-in.");
                return;
            }
            if (me._refuelStandIn != null) Object.Destroy(me._refuelStandIn);
            me._refuelStandIn = null;
            me._refuelBorrowed = false;
            var d = D;
            if (me._useShuttleModel)
            {
                if (d == null || d.Origin == null || d.Builder == null) return;
                d.Origin.ResetTo(d.Origin.ToSpace(worldPos));
                d.Origin.FocusRotation = worldRot;
                d.StoreShipPose();
                d.Builder.ShowShipModel(true);
                d.Builder.PoseShipModel(d.Origin.FocusWorld, worldRot, Quaternion.identity);
                me.SetGear(true);
                me.CaptureParkedPose();
                return;
            }
            var m = me.Mission;
            if (m != null && d != null && d.Origin != null)
            {
                var space = d.Origin.ToSpace(worldPos);
                m.parkedX = space.x; m.parkedY = space.y; m.parkedZ = space.z;
                m.parkedRotation = worldRot;
                m.parkedOut = true;
                me.UpsertParkedEntry(m);
            }
        }

        GameObject BuildParkedCopy(Scene scene, Vector3 worldPos, Quaternion worldRot)
        {
            var s = S; var def = X != null ? X.ShipDefinition : null;
            var prefab = s != null && s.shuttle != null && s.shuttle.shuttlePrefabOverride != null
                ? s.shuttle.shuttlePrefabOverride : def != null ? def.shuttlePrefab : null;
            if (prefab == null) return null;
            float scale = s != null && s.shuttle != null && s.shuttle.modelScale > 0.001f
                ? s.shuttle.modelScale : def != null && def.shuttleScale > 0.01f ? def.shuttleScale : 1f;
            var holder = new GameObject("Shuttle (parked / refuel)");
            if (scene.IsValid() && holder.scene != scene) SceneManager.MoveGameObjectToScene(holder, scene);
            holder.SetActive(false);
            var inst = Object.Instantiate(prefab, holder.transform, false);
            inst.name = prefab.name;
            inst.transform.localPosition = Vector3.zero;
            inst.transform.localRotation = Quaternion.Euler(0f, PrefabNoseYaw + (s != null && s.shuttle != null ? s.shuttle.modelYawOffset : 0f), 0f);
            inst.transform.localScale = Vector3.one * scale;
            var names = def != null ? def.shuttleGearNames : null;
            if (names != null)
                foreach (var tr in holder.GetComponentsInChildren<Transform>(true))
                    foreach (var n in names) if (tr.name == n) tr.gameObject.SetActive(true);
            foreach (var bay in holder.GetComponentsInChildren<ShuttleBayShuttle>(true)) Object.Destroy(bay);
            foreach (var si in holder.GetComponentsInChildren<ShuttleInteractable>(true)) Object.Destroy(si);
            foreach (var mb in holder.GetComponentsInChildren<MonoBehaviour>(true))
                if (mb != null && mb is not DMI.Xenoarch.Exploration.ShuttleThrusters) mb.enabled = false;
            foreach (var c in holder.GetComponentsInChildren<Collider>(true)) c.enabled = false;
            foreach (var b in holder.GetComponentsInChildren<Rigidbody>(true)) { b.isKinematic = true; b.detectCollisions = false; }
            var rs = inst.GetComponentsInChildren<Renderer>(true);
            Bounds? hull = null;
            foreach (var r in rs)
            {
                if (!ShuttleFootSettle.IsHullRenderer(r, requireActive: false)) continue;
                if (hull == null) hull = r.bounds;
                else { var bb = hull.Value; bb.Encapsulate(r.bounds); hull = bb; }
            }
            if (hull != null)
                inst.transform.localPosition -= holder.transform.InverseTransformPoint(hull.Value.center);
            var frame = PlacedWorldDirector.TryBody(out _, out var col) ? col.Frame : null;
            if (frame != null) holder.transform.SetParent(frame, true);
            holder.transform.SetPositionAndRotation(worldPos, worldRot);
            holder.SetActive(true);
            ShuttleWings.Bind(holder.transform, forceVertical: true);
            ShuttleDashDisplays.Bind(holder.transform);
            return holder;
        }

        /// <summary>PlacedWorldDirector spawner: a visual of the parked shuttle when the flown model is not already showing it (player is aboard the mothership).</summary>
        static GameObject SpawnParkedVisual(WorldPersistence.PlacedEntry e)
        {
            var me = Instance;
            if (me != null && me._useShuttleModel && me._active) return null;   // the flown 3P model is already the shuttle
            if (me == null || e == null) return null;
            Vector3 pos = e.position; Quaternion rot = e.rotation;
            if (e.bodyLocal && PlacedWorldDirector.TryBody(out _, out var col))
            {
                var dir = Unity.Mathematics.math.normalizesafe((Unity.Mathematics.double3)(Unity.Mathematics.float3)e.position, new Unity.Mathematics.double3(0, 1, 0));
                double r = col.Source.SampleSurfaceRadius(dir) + e.heightAboveSurface;
                pos = col.Frame.TransformPoint((Vector3)(Unity.Mathematics.float3)(dir * r));
                rot = col.Frame.rotation * e.rotation;
            }
            return me.BuildParkedCopy(SceneManager.GetActiveScene(), pos, rot);
        }

        // ---------------------------------------------------------------- mothership exterior + bay shuttle

        void SpawnMother(SpaceFlightDirector d, SpaceFlightSettings s)
        {
            DestroyMother();
            var prefab = s.cameras.thirdPersonShipPrefab;
            if (d == null || d.Builder == null || prefab == null || !d.SpaceScene.IsValid()) return;
            var go = new GameObject("[Mothership (held orbit)]");
            SceneManager.MoveGameObjectToScene(go, d.SpaceScene);
            go.layer = s.general.spaceLayer;
            _motherAnchor = go.AddComponent<SpaceAnchor>();
            _motherAnchor.id = "shuttle.mothership";
            _motherAnchor.displayName = MothershipName;
            _motherAnchor.kind = SpaceAnchor.Kind.Other;
            _motherAnchor.impostor = false;
            _motherAnchor.position = MothershipPosition;
            var inst = d.Builder.SpawnPrefab(prefab, go.transform, Vector3.zero, Quaternion.Euler(0f, s.cameras.thirdPersonShipYawOffset, 0f),
                s.cameras.thirdPersonShipScale, SpaceSystemBuilder.StripScripts.All, stripColliders: true);
            if (inst != null)
            {
                if (SpaceSystemBuilder.StripThirdPersonInterior) SpaceSystemBuilder.StripCabin(inst, null, false);
                var rs = inst.GetComponentsInChildren<Renderer>(true);
                if (rs.Length > 0)
                {
                    var b = rs[0].bounds;
                    foreach (var r in rs) { r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; b.Encapsulate(r.bounds); }
                    _motherRadius = Mathf.Max(5f, b.extents.magnitude);
                }
            }
            _motherAnchor.radius = _motherRadius;
            _mother = go;
            var m = Mission;
            if (m != null) go.transform.rotation = m.motherRotation;
            _motherAnchor.Place();
            ShuttleBayShuttle.HideInExteriorCopy(go.transform);
        }

        void DestroyMother()
        {
            if (_mother != null) Destroy(_mother);
            _mother = null; _motherAnchor = null;
        }

        readonly System.Collections.Generic.List<Renderer> _hiddenBayRenderers = new System.Collections.Generic.List<Renderer>();
        readonly System.Collections.Generic.List<(Collider c, bool on)> _hiddenBayColliders = new System.Collections.Generic.List<(Collider, bool)>();
        readonly System.Collections.Generic.List<(Behaviour b, bool on)> _hiddenBayBehaviours = new System.Collections.Generic.List<(Behaviour, bool)>();

        /// <summary>The bay shuttle is out: hide its renderers, colliders (t1059u leftover collision) and interactables. Restore on dock.</summary>
        void HideBay(bool hide)
        {
            if (hide)
            {
                if (_hiddenBay == null) _hiddenBay = FindAnyObjectByType<ShuttleBayShuttle>();
                if (_hiddenBay == null || _hiddenBayRenderers.Count > 0 || _hiddenBayColliders.Count > 0) return;
                foreach (var r in _hiddenBay.GetComponentsInChildren<Renderer>(true))
                    if (r != null && r.enabled) { r.enabled = false; _hiddenBayRenderers.Add(r); }
                foreach (var c in _hiddenBay.GetComponentsInChildren<Collider>(true))
                    if (c != null) { _hiddenBayColliders.Add((c, c.enabled)); c.enabled = false; }
                foreach (var b in _hiddenBay.GetComponentsInChildren<Behaviour>(true))
                    if (b != null && b is IInteractable) { _hiddenBayBehaviours.Add((b, b.enabled)); b.enabled = false; }
            }
            else
            {
                foreach (var r in _hiddenBayRenderers) if (r != null) r.enabled = true;
                foreach (var (c, on) in _hiddenBayColliders) if (c != null) c.enabled = on;
                foreach (var (b, on) in _hiddenBayBehaviours) if (b != null) b.enabled = on;
                _hiddenBayRenderers.Clear();
                _hiddenBayColliders.Clear();
                _hiddenBayBehaviours.Clear();
                _hiddenBay = null;
                ShuttleDashDisplays.EnsureBay();
            }
        }
    }

    /// <summary>"Board shuttle": aim at the parked shuttle (or its blocker) on foot beside it and press E.</summary>
    public sealed class ShuttleSurfaceBoard : MonoBehaviour, IInteractable
    {
        public float GetPriority(in InteractionContext c) => !ShuttleFlight.JustSteppedOut && !ShuttleFlight.Exiting && !DMI.Xenoarch.Vehicles.RoverShuttleRefuel.Busy ? 1f : -1f;
        public string GetPrompt(in InteractionContext c) => "Board shuttle";
        public float GetHoldDuration(in InteractionContext c) => 0f;   // tap E
        public Transform InteractionTransform => transform;
        public bool TryInteract(in InteractionContext c)
        {
            ShuttleFlight.BoardFromSurface();
            return true;
        }
    }
}
