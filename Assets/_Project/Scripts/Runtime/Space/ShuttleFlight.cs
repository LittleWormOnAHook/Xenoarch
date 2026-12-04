using System.Collections;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Flyable bay shuttle, Phases 1 + 2 (plan: shuttle-flight-plan.md, decisions 4 Dec 2026).
    /// E on the bay shuttle while the ship holds orbit (Parked near its current body: the park pose or a sublight
    /// drop-out hold) covers the screen with the normal loading screen, stashes where the player stood, keeps the
    /// mothership at its held pose (a static exterior copy in the space scene), and spawns the shuttle below it toward
    /// the body. The player sits at the helm seat (hidden) and flies the shuttle through the same pilot, cameras and
    /// targeting as the ship, 3P chase only, on the shuttle's own ion profile (SpaceFlightSettings.shuttle).
    /// G within dock range of the mothership docks: reverse load screen, the mothership pose comes back and the player
    /// stands exactly where they were. G elsewhere lands as before (Tony's Moon auto-land; shuttle descent scene on
    /// planets with landing zones). Sublight / FTL answer ACCESS DENIED.
    /// Phase 3 hooks (not acting yet): <see cref="TetherRadiusMeters"/>, <see cref="DistanceToMothership"/>,
    /// <see cref="OutsideTether"/>, mission oxygen, <see cref="OxygenDepleted"/>.
    /// </summary>
    [DefaultExecutionOrder(150)]
    public sealed class ShuttleFlight : MonoBehaviour
    {
        public enum Phase { InShip = 0, Launching = 1, Piloting = 2, Landed = 3, Docking = 4 }

        public static ShuttleFlight Instance { get; private set; }
        /// <summary>The flyable shuttle is out (from the end of the launch swap to the start of the dock swap).</summary>
        public static bool Active => Instance != null && Instance._active;
        /// <summary>Launch or dock swap is running behind the load screen.</summary>
        public static bool Busy => Instance != null && Instance._busy;
        /// <summary>The player stays in the (hidden) helm seat while the shuttle is out or swapping.</summary>
        public static bool HoldsSeat => Active || Busy;
        public static string MothershipName
        {
            get { var def = X != null ? X.ShipDefinition : null; return def != null && !string.IsNullOrEmpty(def.displayName) ? def.displayName : "mothership"; }
        }

        static SpaceFlightSettings S => SpaceFlightSettings.Active;
        static SpaceFlightDirector D => SpaceFlightDirector.Instance;
        static ExplorationService X => XenoarchRuntime.Session?.Exploration;

        bool _active, _busy, _useShuttleModel, _motherStored;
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
        }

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
            yaw = s.shuttle.modelYawOffset;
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

        /// <summary>R while flying the shuttle: no walkable cabin in space, so the helm stays taken. True = blocked.</summary>
        public static bool BlocksHelmRelease()
        {
            if (!Active) return false;
            if (Time.unscaledTime >= Instance._helmToastAt)
            {
                Instance._helmToastAt = Time.unscaledTime + 2f;
                Toast.Show($"Shuttle: fly back to the {MothershipName} and press [{S.keys.landOrDock}] to dock.", 4f);
            }
            return true;
        }

        // v1 saves "as docked": the mothership pose and no mission; the player is saved at the seat exit (= where they stood).
        bool _saveSwap;
        bool _sHasPose, _sLanded, _sDocked, _sDeployed; double _sx, _sy, _sz; Quaternion _sRot; int _sMode, _sPhase; string _sBody;

        public static void BeginSave()
        {
            var me = Instance; var x = X;
            if (me == null || x == null || !me._active) return;
            var sh = x.Ship; var m = me.Mission;
            me._saveSwap = true;
            me._sHasPose = sh.hasSpacePose; me._sLanded = sh.landed; me._sDocked = sh.docked; me._sMode = sh.spaceMode; me._sBody = sh.currentBodyId;
            me._sx = sh.spacePosX; me._sy = sh.spacePosY; me._sz = sh.spacePosZ; me._sRot = sh.spaceRotation;
            me._sDeployed = m.deployed; me._sPhase = m.phase;
            sh.hasSpacePose = m.motherHadSpacePose;
            sh.spacePosX = m.motherX; sh.spacePosY = m.motherY; sh.spacePosZ = m.motherZ; sh.spaceRotation = m.motherRotation;
            sh.landed = false; sh.docked = false; sh.spaceMode = (int)SpaceFlightMode.Parked;
            if (!string.IsNullOrEmpty(m.bodyId)) sh.currentBodyId = m.bodyId;
            m.deployed = false; m.phase = (int)Phase.InShip;
        }

        public static void EndSave()
        {
            var me = Instance; var x = X;
            if (me == null || x == null || !me._saveSwap) return;
            me._saveSwap = false;
            var sh = x.Ship; var m = me.Mission;
            sh.hasSpacePose = me._sHasPose; sh.landed = me._sLanded; sh.docked = me._sDocked; sh.spaceMode = me._sMode; sh.currentBodyId = me._sBody;
            sh.spacePosX = me._sx; sh.spacePosY = me._sy; sh.spacePosZ = me._sz; sh.spaceRotation = me._sRot;
            m.deployed = me._sDeployed; m.phase = me._sPhase;
        }

        // ---------------------------------------------------------------- launch

        /// <summary>E on the bay shuttle is legal: the ship holds orbit at a body, nobody has the helm, nothing is loading.</summary>
        public bool CanLaunch(out string reason)
        {
            reason = null;
            var s = S; var x = X; var d = D;
            if (!s.general.enabled || s.shuttle == null || !s.shuttle.enabled) { reason = "flyable shuttle is off (Studio: Shuttle Flight)"; return false; }
            if (_active || _busy) { reason = "already out"; return false; }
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
            d.StoreShipPose();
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
            d.StoreShipPose();
            d.Pilot.TakeControls();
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
            RestoreMothership(d);
            if (m != null && S.shuttle.refillOnDock) m.oxygen01 = 1f;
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
                d.StoreShipPose();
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
            if (m != null) { m.deployed = false; m.phase = (int)Phase.InShip; m.autoReturnLeft = 0f; m.outsideSeconds = 0f; }
            if (d != null && d.Builder != null) d.Builder.DiscardShipModel();
            DestroyMother();
            x?.NotifyChanged();
        }

        // ---------------------------------------------------------------- per frame

        void Update()
        {
            var x = X;
            if (x != null && x.Ship != _seenShip)
            {
                _seenShip = x.Ship;
                // New game / load while a mission was live in memory, or an older state that still says deployed: complete to the ship.
                if (_active && !_busy) { _active = false; _useShuttleModel = false; DestroyMother(); HideBay(false); }
                var m = Mission;
                if (m != null && m.deployed && !_active && !_busy)
                {
                    x.Ship.spacePosX = m.motherX; x.Ship.spacePosY = m.motherY; x.Ship.spacePosZ = m.motherZ; x.Ship.spaceRotation = m.motherRotation;
                    x.Ship.hasSpacePose = m.motherHadSpacePose;
                    m.deployed = false; m.phase = (int)Phase.InShip;
                }
            }
            if (!_active || _busy) return;
            var session = XenoarchRuntime.Session;
            bool aboard = session != null && session.AboardShip && SceneManager.GetActiveScene().name == SceneNames.ShipStarter;
            var d = D;
            if (!aboard || d == null)
            {
                // Left the ship scene some other way (menu, load): put the mothership back and end quietly.
                RestoreMothership(d);
                EndMission(d);
                return;
            }
            var mm = Mission;
            if (mm != null)
            {
                var want = TonysMoonLanding.IsTouchedDown ? Phase.Landed : Phase.Piloting;
                if (mm.phase != (int)want && mm.phase != (int)Phase.Docking) mm.phase = (int)want;
            }
        }

        void LateUpdate()
        {
            if (!_active) return;
            var d = D;
            if (d == null || d.Origin == null || d.Builder == null) return;
            if (_mother == null) SpawnMother(d, S);
            if (_motherAnchor != null)
            {
                _motherAnchor.position = MothershipPosition;
                _motherAnchor.Place();
                var m = Mission;
                if (m != null) _mother.transform.rotation = m.motherRotation;
            }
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
        }

        void DestroyMother()
        {
            if (_mother != null) Destroy(_mother);
            _mother = null; _motherAnchor = null;
        }

        readonly System.Collections.Generic.List<Renderer> _hiddenBayRenderers = new System.Collections.Generic.List<Renderer>();

        /// <summary>The bay shuttle is "out": its renderers are hidden (colliders and the interactable stay; nobody is in the bay).</summary>
        void HideBay(bool hide)
        {
            if (hide)
            {
                if (_hiddenBay == null) _hiddenBay = FindAnyObjectByType<ShuttleBayShuttle>();
                if (_hiddenBay == null || _hiddenBayRenderers.Count > 0) return;
                foreach (var r in _hiddenBay.GetComponentsInChildren<Renderer>(false))
                    if (r != null && r.enabled) { r.enabled = false; _hiddenBayRenderers.Add(r); }
            }
            else
            {
                foreach (var r in _hiddenBayRenderers) if (r != null) r.enabled = true;
                _hiddenBayRenderers.Clear();
                _hiddenBay = null;
            }
        }
    }
}
