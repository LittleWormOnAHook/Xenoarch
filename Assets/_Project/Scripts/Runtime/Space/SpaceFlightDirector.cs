using System;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// F0/F1: owner of space flight state. Created automatically (DontDestroyOnLoad). Holds the flight mode / drive
    /// (saved on <see cref="ShipState"/>), and shows or hides the runtime <c>Space_System</c> scene (own physics scene)
    /// with its floating origin and camera stack. With the default settings (spaceViewWhileParked off) it only idles,
    /// so gameplay is unchanged until F2; <see cref="PreviewSpaceView"/> (Tools/Xenoarch/Space/Toggle Space View) shows
    /// the space view in Play for checking. It never changes how XenoarchRuntime travel or ShipTravel work.
    /// </summary>
    public sealed class SpaceFlightDirector : MonoBehaviour
    {
        public const string SpaceSceneName = "Space_System";
        public static SpaceFlightDirector Instance { get; private set; }
        public static SpaceFlightSettings Settings => SpaceFlightSettings.Active;

        /// <summary>Dev preview of the space view while parked, independent of the setting. Not saved.</summary>
        public bool PreviewSpaceView { get; set; }
        public bool SpaceViewShown => _builder != null;
        public SpaceSystemBuilder Builder => _builder;
        public SpaceFloatingOrigin Origin => _origin;
        public SpaceCameraRig CameraRig => _rig;

        /// <summary>(old, new) mode.</summary>
        public event Action<SpaceFlightMode, SpaceFlightMode> ModeChanged;

        Scene _scene;
        SpaceSystemBuilder _builder;
        SpaceFloatingOrigin _origin;
        SpaceCameraRig _rig;
        string _builtSystemId, _parkedBodyId;
        GameObject _hiddenOrbitView;
        // t1225u: the star system is built hidden (inactive, DontDestroyOnLoad) while the boarding load screen is up, so taking
        // the helm only activates it instead of building it (that build was a ~0.65 s hitch at the helm sit).
        SpaceSystemBuilder _prebuilt;
        string _prebuiltSystemId;

        static ExplorationService X => XenoarchRuntime.Session?.Exploration;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (Instance != null) return;
            var go = new GameObject("[Space Flight]");
            DontDestroyOnLoad(go);
            go.AddComponent<SpaceFlightDirector>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
            Pilot = gameObject.AddComponent<SpaceShipPilot>();
            gameObject.AddComponent<SpaceThrusterAudio>();
            Docking = gameObject.AddComponent<SpaceDocking>();
            Targeting = gameObject.AddComponent<SpaceTargeting>();
            gameObject.AddComponent<SpaceTargetHud>();   // F4 visuals
            gameObject.AddComponent<SpaceFlightHud>();    // F7 survey suite
            gameObject.AddComponent<SpaceStarMapHud>();   // in-flight galaxy / system map
            gameObject.AddComponent<SpaceAlertLights>();  // "Alert Light" emission by drive state
            gameObject.AddComponent<SpaceFtlPilotJump>(); // hold F while piloting to jump
            gameObject.AddComponent<SpaceEmergencyFuel>(); // H: emergency fuel freighter
            gameObject.AddComponent<SpaceSolarHeat>();     // star proximity heat, shields, buzzer
            gameObject.AddComponent<SpaceTerrainWarning>(); // closing too fast on a planetary surface
            gameObject.AddComponent<SpaceStarTracers>();   // 1P helm star streaks
            gameObject.AddComponent<ShuttleFlight>();      // flyable bay shuttle (E in the bay while holding orbit, G docks)
        }

        /// <summary>F4: star points, aim soft-lock, tag (T).</summary>
        public SpaceTargeting Targeting { get; private set; }

        /// <summary>F2: ion flight and the 1P / 3P cameras.</summary>
        public SpaceShipPilot Pilot { get; private set; }
        /// <summary>F3: Land / Dock prompt, automatic approach, docked state.</summary>
        public SpaceDocking Docking { get; private set; }
        public Scene SpaceScene => _scene;
        void OnDestroy()
        {
            if (Instance != this) return;
            if (_rig != null) _rig.Unbind();   // restore the interior camera; Unity unloads the runtime scene itself on exit
            if (_hiddenOrbitView != null) _hiddenOrbitView.SetActive(true);
            Instance = null;
        }

        // ---------------------------------------------------------------- mode / drive (saved)

        public SpaceFlightMode Mode => X != null ? (SpaceFlightMode)X.Ship.spaceMode : SpaceFlightMode.Parked;
        public SpaceDrive Drive => X != null ? (SpaceDrive)X.Ship.spaceDrive : SpaceDrive.Ion;

        public void SetMode(SpaceFlightMode mode)
        {
            var x = X; if (x == null) return;
            var old = (SpaceFlightMode)x.Ship.spaceMode;
            if (old == mode) return;
            x.Ship.spaceMode = (int)mode;
            x.NotifyChanged();
            ModeChanged?.Invoke(old, mode);
        }

        public void SetDrive(SpaceDrive drive) { var x = X; if (x == null) return; x.Ship.spaceDrive = (int)drive; x.NotifyChanged(); }

        /// <summary>Ship position in system space: the saved free-flight pose, else parked at the current body.</summary>
        public SpaceVector3d ShipPosition => _origin != null ? _origin.Focus : SpaceVector3d.Zero;
        public Quaternion ShipRotation => _origin != null ? _origin.FocusRotation : Quaternion.identity;

        /// <summary>Sublight time multiplier for the ship's current sublight tier (10× → 4×).</summary>
        public float SublightMultiplier => SpaceFlightMath.SublightMultiplier(Settings, X != null ? X.Ship.sublightTier : 0);

        // ---------------------------------------------------------------- space view

        string _seenSystemId, _seenBodyId;
        ShipState _seenShip;
        // After an FTL arrival, keep the space view up at the destination even if the player is not at the helm.
        bool _showSpaceAfterArrival;

        void Update()
        {
            var s = Settings;
            var session = XenoarchRuntime.Session;
            bool aboard = session != null && session.AboardShip && SceneManager.GetActiveScene().name == SceneNames.ShipStarter;
            var ftl = DMI.Xenoarch.Ship.ShipFtlSequence.Active;
            bool ftlRunning = ftl != null && ftl.Running;
            var x = session != null ? session.Exploration : null;

            // Arrival somewhere else (FTL drop, shuttle, load): the ship is parked at the new body again.
            if (x != null)
            {
                if (x.Ship != _seenShip) { _seenShip = x.Ship; _seenSystemId = null; _builtSystemId = null; DiscardPrebuilt(); if (Pilot != null) Pilot.ResetMotion(); }   // new game / load: keep the loaded pose
                if (_seenSystemId != null && (x.Ship.currentSystemId != _seenSystemId || x.Ship.currentBodyId != _seenBodyId))
                {
                    x.Ship.hasSpacePose = false;
                    if (ftlRunning) _showSpaceAfterArrival = true;
                    else if (Mode != SpaceFlightMode.Parked) SetMode(SpaceFlightMode.Parked);
                    if (Pilot != null) Pilot.ResetMotion();
                    if (Docking != null) Docking.ResetState();
                }
                _seenSystemId = x.Ship.currentSystemId; _seenBodyId = x.Ship.currentBodyId;
                if (x.Ship.landed || x.Ship.docked) _showSpaceAfterArrival = false;
            }
            if (!aboard) _showSpaceAfterArrival = false;

            bool flying = x != null && (x.Ship.hasSpacePose || (Pilot != null && Pilot.Controlling) || _showSpaceAfterArrival);
            // 1P FTL still hides the space view so the tunnel only shows through the windows. 3P must keep the
            // chase camera and the exterior ship model up for the whole spool / jump / drop-out.
            bool thirdPerson = Pilot != null && Pilot.Controlling && SpaceShipPilot.ThirdPerson;
            bool hideDeparture = ftlRunning && ftl.HideDepartureView && s.general.hideDuringFtlSequence && !SpaceArrivalGate.FtlPreloadActive && !thirdPerson;
            bool want = x != null && s.general.enabled && aboard && (s.general.spaceViewWhileParked || PreviewSpaceView || flying) && !hideDeparture;
            // t770: from the FTL midpoint the destination system is built (space layer culled, tunnel in front) so its
            // planets / close-ups are loaded by the time the drop-out flash reveals them.

            if (!want)
            {
                if (SpaceViewShown) HideSpaceView();
                if (!aboard || x == null || !s.general.enabled) DiscardPrebuilt();
                else if (_prebuilt == null && DMI.Xenoarch.Scenes.SceneLoader.Busy) Prebuild(x);
                return;
            }
            if (!SpaceViewShown || x.Ship.currentSystemId != _builtSystemId) ShowSpaceView();
            else if (!x.Ship.hasSpacePose && x.Ship.currentBodyId != _parkedBodyId) Park();

            // The orbit-view planet sphere (interior scene) would double up with the real planet: hide it while shown.
            var ov = OrbitViewDirector.Root;   // cached reference (was a per-frame GameObject.Find)
            if (ov != null && ov.activeSelf) { ov.SetActive(false); _hiddenOrbitView = ov; }
        }

        /// <summary>F3 orbit capture: the ship now orbits <paramref name="body"/> (no fuel, no scene load) and keeps its
        /// current flight pose, so the existing shuttle / dock flow works from here.</summary>
        public void CaptureOrbit(CelestialBodyDefinition body)
        {
            var x = X; if (x == null || body == null) return;
            // t1052u: the flown shuttle never puts the MOTHERSHIP into an orbit capture / landed state (it holds its own orbit).
            if (ShuttleFlight.OwnsFocus) { Debug.Log($"[Shuttle] CaptureOrbit({body.displayName}) ignored: the shuttle owns the focus, the mothership keeps its orbit hold."); return; }
            StoreShipPose();
            x.ArriveInOrbit(body);
            _seenBodyId = x.Ship.currentBodyId; _seenSystemId = x.Ship.currentSystemId;
            _parkedBodyId = x.Ship.currentBodyId;
            if (Mode != SpaceFlightMode.Parked) SetMode(SpaceFlightMode.Parked);
            SetDrive(SpaceDrive.Ion);
            if (Settings.general.verboseLog) Debug.Log($"[Space] Orbit capture: {body.displayName}");
        }

        /// <summary>Saves the current flight pose on ShipState (double position + rotation) and marks it as free flight.
        /// t1052u: ShipState is the MOTHERSHIP. While the flyable shuttle owns the focus (flying, landed, restoring) the focus is the
        /// shuttle, so this is a no-op unless <paramref name="force"/> (used by the paths that put the mothership pose back).</summary>
        public void StoreShipPose(bool force = false)
        {
            var x = X; if (x == null || _origin == null) return;
            if (!force && ShuttleFlight.OwnsFocus) return;
            var p = _origin.Focus;
            x.Ship.hasSpacePose = true;
            x.Ship.spacePosX = p.x; x.Ship.spacePosY = p.y; x.Ship.spacePosZ = p.z;
            x.Ship.spaceRotation = _origin.FocusRotation;
        }

        public void ShowSpaceView()
        {
            var x = X; if (x == null) return;
            var s = Settings;
            if (!_scene.IsValid() || !_scene.isLoaded)
            {
                var existing = SceneManager.GetSceneByName(SpaceSceneName);
                _scene = existing.IsValid() && existing.isLoaded ? existing
                    : SceneManager.CreateScene(SpaceSceneName, new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            }
            // The close-up is parented to the builder, while its controller outlives it.
            // Release ownership before Unity's deferred destruction removes the old surface.
            if (_builder != null)
            {
                if (TonysMoonApproach.Instance != null) TonysMoonApproach.Instance.ReleaseForSpaceViewRebuild();
                Destroy(_builder.gameObject);
            }
            if (_origin == null)
            {
                var root = new GameObject("[Space Origin]");
                SceneManager.MoveGameObjectToScene(root, _scene);
                root.layer = s.general.spaceLayer;
                _origin = root.AddComponent<SpaceFloatingOrigin>();
            }
            if (_rig == null)
                _rig = SpaceCameraRig.Create(_origin.transform, s.general.spaceLayer);
            if (_prebuilt != null && _prebuiltSystemId == x.Ship.currentSystemId && _prebuilt.StarSystem == x.CurrentSystem)
            {
                _builder = _prebuilt; _prebuilt = null; _prebuiltSystemId = null;
                SceneManager.MoveGameObjectToScene(_builder.gameObject, _scene);
                _builder.RefreshOrbitPositions();
                _builder.gameObject.SetActive(true);
                if (s.general.verboseLog) Debug.Log($"[Space] Space view: using the system prebuilt during load ({x.Ship.currentSystemId})");
            }
            else
            {
                DiscardPrebuilt();
                _builder = SpaceSystemBuilder.Create(_scene, x.CurrentSystem, s);
            }
            _builtSystemId = x.Ship.currentSystemId;
            if (x.Ship.hasSpacePose)
            {
                var q = x.Ship.spaceRotation;
                if (q.x == 0f && q.y == 0f && q.z == 0f && q.w == 0f) q = Quaternion.identity;
                _origin.ResetTo(new SpaceVector3d(x.Ship.spacePosX, x.Ship.spacePosY, x.Ship.spacePosZ));
                _origin.FocusRotation = q;
                _parkedBodyId = x.Ship.currentBodyId;
            }
            else Park();
            if (s.general.verboseLog) Debug.Log($"[Space] Space view shown ({SpaceSceneName}, system {_builtSystemId}, body {_parkedBodyId})");
        }

        /// <summary>Called when an FTL sequence finishes dropping out. Shows the destination immediately, whether or
        /// not the player is still holding the helm. If they are, restore ion / flying; otherwise park in orbit.</summary>
        public void OnFtlDropped()
        {
            var x = X; if (x == null) return;
            _showSpaceAfterArrival = true;
            if (Pilot != null && Pilot.Controlling)
            {
                if (Mode == SpaceFlightMode.FtlJump || Mode == SpaceFlightMode.FtlSpool || Mode == SpaceFlightMode.Parked)
                    SetMode(SpaceFlightMode.Flying);
                SetDrive(SpaceDrive.Ion);
            }
            else
            {
                if (Mode != SpaceFlightMode.Parked) SetMode(SpaceFlightMode.Parked);
                SetDrive(SpaceDrive.Ion);
            }
        }

        void Prebuild(ExplorationService x)
        {
            var sys = x.CurrentSystem;
            if (sys == null) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var b = SpaceSystemBuilder.Create(SceneManager.GetActiveScene(), sys, Settings);
            b.gameObject.SetActive(false);   // before any LateUpdate / render: nothing of it runs or draws while hidden
            DontDestroyOnLoad(b.gameObject);
            _prebuilt = b; _prebuiltSystemId = x.Ship.currentSystemId;
            Debug.Log($"[Space] star system prebuilt hidden under the load screen ({_prebuiltSystemId}) in {sw.ElapsedMilliseconds} ms");
        }

        void DiscardPrebuilt()
        {
            if (_prebuilt != null) Destroy(_prebuilt.gameObject);
            _prebuilt = null; _prebuiltSystemId = null;
        }

        public void HideSpaceView()
        {
            if (Docking != null) Docking.ResetState();
            if (_rig != null) _rig.Unbind();
            if (_scene.IsValid() && _scene.isLoaded) SceneManager.UnloadSceneAsync(_scene);
            _scene = default; _builder = null; _origin = null; _rig = null; _builtSystemId = null; _parkedBodyId = null;
            if (_hiddenOrbitView != null) { _hiddenOrbitView.SetActive(true); _hiddenOrbitView = null; }
        }

        /// <summary>
        /// Puts the ship in orbit of the current body: on the day side, <c>parkOrbitRadii</c> out, turned so the planet
        /// sits where the orbit view framed it (its window offset). In memory only: F1 writes nothing to the save.
        /// </summary>
        /// <summary>After a sublight / FTL drop at a body: snap into a close day-side park, face the body, and lock it
        /// so arrival puts the world in view instead of empty sky.</summary>
        public void ArriveInView(string bodyId)
        {
            var x = X;
            if (string.IsNullOrEmpty(bodyId) || _builder == null || x == null) return;
            var body = x.Galaxy != null ? x.Galaxy.FindBody(bodyId) : null;
            if (body == null && _builder.StarSystem != null) body = _builder.StarSystem.FindBody(bodyId);
            if (body == null) return;
            if (!_builder.TryGetBodyPosition(bodyId, out var bodyPos, out float r)) return;
            // Already flying free near this body (or inside Tony's Moon close-up): update the orbit
            // record but do not Park() / ResetTo, which would yank the ship out to the arrival orbit
            // (and make the moon appear to jump tens of AU away).
            bool alreadyNear = TonysMoonApproach.IsClose && bodyId == TonysMoonApproach.ActiveBodyId;
            if (!alreadyNear && _origin != null)
            {
                var s = Settings;
                float parkR = TonysMoonApproach.NavigationRadius(bodyId, r);
                float parkMul = DMI.Xenoarch.Galaxy.TonysMoonIds.IsBody(bodyId) && s.approachScale != null
                    ? s.approachScale.parkOrbitRadii
                    : s.scale.parkOrbitRadii;
                double dist = SpaceVector3d.Distance(_origin.Focus, bodyPos);
                alreadyNear = x.Ship.hasSpacePose && dist < parkR * Mathf.Max(1.6f, parkMul) * 2.0;
            }
            if (Pilot != null) Pilot.HaltMotion();
            CaptureOrbit(body);
            if (!alreadyNear) Park();
            if (Pilot != null && Pilot.Controlling) SetMode(SpaceFlightMode.Flying);
            if (Targeting != null) Targeting.ForceLockBody(bodyId);
            StoreShipPose();
        }

        public void Park()
        {
            var x = X; if (x == null || _builder == null || _origin == null) return;
            var s = Settings;
            _parkedBodyId = x.Ship.currentBodyId;
            if (!_builder.TryGetBodyPosition(_parkedBodyId, out var body, out float r))
            {
                // Last resort: if the named body is missing, try Tony's Moon / any body, never a 1 AU default
                // that left the ship ~2.9 AU from a 3.05 AU moon.
                foreach (var kv in _builder.Bodies)
                {
                    if (kv.Value == null || kv.Value.kind == SpaceAnchor.Kind.Star) continue;
                    if (DMI.Xenoarch.Galaxy.TonysMoonIds.IsBody(kv.Key) || body.Magnitude < 1.0)
                    {
                        body = kv.Value.position; r = kv.Value.radius; _parkedBodyId = kv.Key;
                        if (DMI.Xenoarch.Galaxy.TonysMoonIds.IsBody(kv.Key)) break;
                    }
                }
            }
            if (r <= 0f || body.Magnitude < 1.0 && r <= 0f)
            {
                var p = new SpaceVector3d(s.scale.metersPerAU, 0, 0);
                _origin.ResetTo(p);
                _origin.FocusRotation = Quaternion.LookRotation((SpaceVector3d.Zero - p).Normalized.ToVector3());
                return;
            }
            int seed = x.Ship.arrivalSeed != 0 ? x.Ship.arrivalSeed : SpaceFlightMath.StableHash(_parkedBodyId);
            var toStar = (SpaceVector3d.Zero - body).Normalized.ToVector3();
            if (toStar.sqrMagnitude < 0.5f) toStar = Vector3.right;
            var dir = Quaternion.Euler(0f, 25f + (seed & 0x3F), 0f) * toStar;
            float parkR = TonysMoonApproach.NavigationRadius(_parkedBodyId, r);
            float cap = Mathf.Max(1000f, 0.1f * s.scale.metersPerAU);
            float parkAlt = DMI.Xenoarch.Galaxy.TonysMoonIds.IsBody(_parkedBodyId)
                ? TonysMoonApproach.DriveDropAltitudeMeters
                : parkR * (s.scale.parkOrbitRadii - 1f);
            parkAlt = Mathf.Min(Mathf.Max(parkAlt, 1000f), cap);
            var pos = body + SpaceVector3d.From(dir) * (parkR + parkAlt);
            var toBody = (body - pos).Normalized.ToVector3();
            var def = x.CurrentBody != null ? x.CurrentBody.orbitView : null;
            var offset = def != null ? def.windowOffsetDeg : new Vector2(-18f, -32f);
            _origin.ResetTo(pos);
            _origin.FocusRotation = Quaternion.LookRotation(toBody, Vector3.up) * Quaternion.Inverse(Quaternion.Euler(-offset.y, offset.x, 0f));
        }
    }
}
