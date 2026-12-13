using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Ship;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// t766: one shared frame for the landed ship. While the ship is touched down on Tony's Moon (and the helm view is
    /// not in F2 3P) the close-up moon, with its PlanetaryLocalCollider patches, is re-posed into Ship_Starter world so
    /// that the landing contact point sits under Mark_1_StandMode's landing feet. The interior/player camera then draws
    /// the moon, the real ship and the player together. Origin.Focus is never warped.
    /// <para>Mapping: the SpaceCameraRig poses the space camera with R = FocusRotation · interiorBasisInv about the helm,
    /// so a space-world direction maps into the interior with R⁻¹. Moon rotation = R⁻¹ · close-up rotation; the cabin
    /// sun (URP main light) = R⁻¹ · StarLight rotation and lights the walk layer, so moon and Mark_1 share one sun.</para>
    /// The duplicate 3P ShipModel is hidden while attached. Gravity switches to the moon's when the player leaves the
    /// ship's deck, and back when they step aboard. Nothing is saved into Ship_Starter or the Mark_1 prefab.
    /// </summary>
    [DefaultExecutionOrder(250)]
    public sealed class TonysMoonLandedFrame : MonoBehaviour
    {
        public static TonysMoonLandedFrame Instance { get; private set; }
        /// <summary>Landed frame exists (ship touched down on Tony's Moon).</summary>
        public static bool IsActive => Instance != null;
        /// <summary>The moon is currently posed into Ship_Starter world (false while the helm view is in F2 3P).</summary>
        public static bool IsAttached => Instance != null && Instance._attached;
        public static bool IsGroundSeated => IsAttached && Instance._grounded;
        /// <summary>The walking player is off the ship's deck (on the ramp's lower half or on the ground).</summary>
        public static bool PlayerOffShip => Instance != null && Instance._offShip;
        /// <summary>Ship_Starter-world point under Mark_1's landing feet (centre of the gear, feet height).</summary>
        public static Vector3 ShipContactWorld => Instance != null ? Instance._contact : Vector3.zero;
        /// <summary>Local 'up' (away from the moon centre) in Ship_Starter world; +Y while the frame is aligned.</summary>
        public static Vector3 UpWorld => Instance != null ? Instance._up : Vector3.up;

        /// <summary>t778: height (world Y) of the baked PlanetaryLocalCollider patch under a Ship_Starter-world point, or false
        /// when no patch covers it yet. The ramp uses it to land its tip flush with the real collision ground.</summary>
        public static bool TryGroundHeight(Vector3 world, out float y)
        {
            y = 0f;
            var f = Instance;
            if (f == null || f._local == null || !f._local.Ready) return false;
            var up = f._up;
            if (!f._local.RaycastPatches(new Ray(world + up * 40f, -up), 120f, out var hit)) return false;
            y = hit.point.y;
            return true;
        }

        // ---------------------------------------------------------------- t1052u: the flown SHUTTLE on foot
        // The mothership frame (Begin) poses the moon under Mark_1's landing feet, which made the mothership look landed whenever the
        // shuttle touched down. The shuttle gets its own mode of the same machinery: the moon is posed into the Ship_Starter world under a
        // VIRTUAL contact point above the mothership interior (the interior is buried, never clips the terrain), the shuttle is a visual
        // stand-in at its parked body-local pose, and the walking player stands beside it. Local up = +Y (the touchdown levelled the shuttle).
        bool _shuttle;
        bool _shuttleFeetSettled;
        /// <summary>The frame is serving the flown shuttle on foot (not the mothership).</summary>
        public static bool IsShuttleMode => Instance != null && Instance._shuttle;
        const string ExitAnchor = "shuttle-exit";

        /// <summary>Starts the shuttle's on-foot frame (moon into the ship scene under a virtual contact point). False with a reason if it can't.</summary>
        public static bool BeginShuttle(float dropMetres, out string why)
        {
            why = null;
            if (Instance != null)
            {
                if (Instance._shuttle) return true;
                why = "the mothership's landed frame is active";
                return false;
            }
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null || d.Builder == null || d.CameraRig == null) { why = "the space view isn't ready"; return false; }
            if (TonysMoonPlanetForgeHook.CloseUpRoot == null) { why = "the moon surface isn't loaded"; return false; }
            var fpc = Object.FindAnyObjectByType<FirstPersonController>();
            if (fpc == null) { why = "no player rig"; return false; }
            var ship = FindShip();
            var refPos = ship != null ? ship.position : fpc.transform.position;
            var go = new GameObject("[Tony's Moon Shuttle Frame]");
            go.hideFlags = HideFlags.DontSave;
            var f = go.AddComponent<TonysMoonLandedFrame>();
            f._shuttle = true;
            f._ship = ship;
            f._fpc = fpc;
            var s = SpaceFlightSettings.Active;
            if (s != null) f._spaceLayer = s.general.spaceLayer;
            f._walkLayer = f.ChooseWalkLayer();
            f._contact = refPos + Vector3.up * Mathf.Max(100f, dropMetres);
            f._feet.Clear();
            f._feet.Add(f._contact);
            f._hull = new Bounds(new Vector3(1e6f, 1e6f, 1e6f), Vector3.zero);   // never "aboard Mark_1": gravity is the moon's the moment the player stands
            f._deckY = f._contact.y;
            Instance = f;
            f.Attach();
            if (!f._attached)
            {
                End();
                why = "the moon couldn't be posed into the scene";
                return false;
            }
            Debug.Log($"[Shuttle] Surface frame up: virtual contact {f._contact} ({dropMetres:0} m above the mothership interior), walk layer {f._walkLayer}.");
            return true;
        }

        /// <summary>Collision under the shuttle's site is baked and the moon is seated on it (the frame's ground snap has run).</summary>
        public static bool ShuttleSiteReady()
        {
            var f = Instance;
            if (f == null || !f._shuttle || !f._attached || f._local == null || !f._local.Ready) return false;
            if (!f._grounded) return false;
            f._snaps = Mathf.Max(f._snaps, 6);   // freeze the moon: it must not be re-seated under a stand-in or the player
            return true;
        }

        /// <summary>The shuttle surface frame is up but collision or the ground snap is still cooking — keep waiting rather than reseating.</summary>
        public static bool ShuttleSiteStillLoading()
        {
            var f = Instance;
            if (f == null || !f._shuttle || !f._attached) return false;
            if (f._local == null || !f._local.Ready) return true;
            return !f._grounded;
        }

        /// <summary>Ground under a Ship_Starter-world point (cooks a collision patch there first). <paramref name="slope"/> = normal·up.</summary>
        public static bool TryGroundAt(Vector3 world, out Vector3 ground, out float slope)
        {
            ground = default; slope = 0f;
            var f = Instance;
            if (f == null || !f._attached || f._local == null) return false;
            if (!f._local.EnsureGroundNow(world, ExitAnchor)) return false;
            if (!f._local.Ready) return false;
            var up = f._up;
            if (!f._local.RaycastPatches(new Ray(world + up * 40f, -up), 120f, out var hit)) return false;
            ground = hit.point;
            slope = Vector3.Dot(hit.normal, up);
            return true;
        }

        /// <summary>Metres from the feet down to the collision patch below (+ = above it). False when no patch is under the feet.</summary>
        public static bool FeetGap(Vector3 feet, out float gap)
        {
            gap = 0f;
            var f = Instance;
            if (f == null || !f._attached || f._local == null || !f._local.Ready) return false;
            if (!f._local.RaycastPatches(new Ray(feet + f._up * 3f, -f._up), 60f, out var hit)) return false;
            gap = Vector3.Dot(feet - hit.point, f._up);
            return true;
        }

        const string SiteAnchor = "ship-site";
        const float ExtraFarClip = 12000f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Instance = null; }

        Transform _ship;
        Vector3 _contact;
        // t776: vertical correction (metres along local up) that seats the gear on the baked collision patch.
        float _groundOffset;
        Vector3 _up = Vector3.up;
        float _nextGuard;
        float _lightReportAt = -1f;
        bool _lightReported;
        // t783: per-frame ground probe registered on the FirstPersonController while the player is off the ship.
        bool _probeOn;
        float _nextDiag;
        // Coverage-gap tracking (no enabled patch under the feet): start time of the current gap, -1 = covered.
        float _gapSince = -1f;
        float _lastGap;
        float _nextBackstop;
        float _nextGapLog;
        int _gapEpisodes;
        int _corrections;
        float _correctedM;
        float _nextCorrectionLog;
        float _surfaceR;
        float _nextSnap;
        int _snaps;
        bool _grounded;
        readonly List<Vector3> _feet = new List<Vector3>(4);
        Bounds _hull;
        float _deckY;
        bool _attached;
        bool _offShip;
        GameObject _closeUp;
        Quaternion _closeUpSpaceRot;
        Behaviour _follower;
        PlanetaryLocalCollider _local;
        int _walkLayer;
        int _spaceLayer = 30;
        float _nextStamp;
        readonly Dictionary<GameObject, int> _layerWas = new Dictionary<GameObject, int>();
        readonly List<Transform> _scratch = new List<Transform>(256);

        Light _sun;
        Quaternion _sunRot;
        float _sunIntensity;
        LightShadows _sunShadows;
        int _sunMask;
        int _sunLayers;
        Color _sunColor;
        bool _sunTaken;
        UnityEngine.Rendering.AmbientMode _ambientModeBefore;
        Color _ambientBefore;
        bool _ambientTaken;

        Camera _viewCam;
        float _farBefore;
        FirstPersonController _fpc;
        float _fpcGravityBefore;
        Vector3 _gravityBefore;
        bool _gravitySwapped;

        /// <summary>Start the landed frame (called at touchdown). Safe to call twice.</summary>
        public static bool Begin()
        {
            if (Instance != null) return true;
            var ship = FindShip();
            if (ship == null)
            {
                Debug.LogWarning("[Xenoarch] Landed frame: Mark_1_StandMode not found in the loaded scenes; the moon stays in the space view.");
                return false;
            }
            var go = new GameObject("[Tony's Moon Landed Frame]");
            go.hideFlags = HideFlags.DontSave;
            var f = go.AddComponent<TonysMoonLandedFrame>();
            if (!f.Init(ship)) { Destroy(go); return false; }
            Instance = f;
            f.Attach();
            return true;
        }

        /// <summary>Restore everything (called at takeoff, or when the landing is abandoned).</summary>
        public static void End()
        {
            var f = Instance;
            if (f == null) return;
            Instance = null;
            if (f._shuttle)
            {
                ShuttleFlight.DestroySurfaceStandIn();
                var dd = SpaceFlightDirector.Instance;
                if (dd != null && dd.Builder != null) dd.Builder.ShowShipModel(true);   // the shuttle's 3P model returns with the space view
                Debug.Log("[Shuttle] Surface frame ended.");
            }
            f.Detach();
            f.RestoreGravity();
            if (f._local != null) f._local.RemoveAnchor(SiteAnchor);
            Destroy(f.gameObject);
        }

        /// <summary>Mark_1_StandMode (the ship the player walks in), searched in the loaded scenes.</summary>
        public static Transform FindShip() => ShipRampGeometry.FindShip();

        bool Init(Transform ship)
        {
            _ship = ship;
            if (!ShipRampGeometry.TryFeet(ship, out _contact)) return false;
            ShipRampGeometry.GearFeet(ship, _feet);
            if (_feet.Count == 0) _feet.Add(_contact);
            _hull = ShipRampGeometry.HullBounds(ship);
            var plate = ShipRampGeometry.FindPlate();
            var plateBox = plate != null ? plate.GetComponent<BoxCollider>() : null;
            _deckY = ShipRampHinge.Instance != null ? ShipRampHinge.Instance.closedTopY
                : plateBox != null ? plateBox.bounds.max.y : _hull.center.y;
            var s = SpaceFlightSettings.Active;
            if (s != null) _spaceLayer = s.general.spaceLayer;
            _fpc = Object.FindAnyObjectByType<FirstPersonController>();
            _walkLayer = ChooseWalkLayer();
            Debug.Log($"[Xenoarch] Landed frame: ship '{ship.name}', feet contact {_contact}, deck y {_deckY:0.00}, walk layer {_walkLayer}.");
            return true;
        }

        /// <summary>
        /// t849: the walk layer (moon visuals + collision patches). Re-chosen on every attach, which only happens in 1P.
        /// Touchdown with the helm view in F2 3P used to pick it in Begin() while SpaceCameraRig had zeroed the interior
        /// camera's culling mask, so "the camera can't see layer 29" fell back to Default (0) for that whole landing
        /// (Editor.log: walk layer 29 on one landing, 0 on the next).
        /// </summary>
        int ChooseWalkLayer()
        {
            var s = SpaceFlightSettings.Active;
            var dk = s != null ? s.docking : null;
            if (dk == null) return 0;
            int l = dk.visitLayer;
            var cam = _fpc != null && _fpc.ViewCamera != null ? _fpc.ViewCamera : Camera.main;
            // A zero mask is the 3P helm view hiding the interior, not a real "this camera can't see the layer".
            if (cam != null && cam.cullingMask != 0 && (cam.cullingMask & (1 << l)) == 0) l = 0;
            if (_fpc != null && Physics.GetIgnoreLayerCollision(_fpc.gameObject.layer, l)) l = 0;
            if (l == _spaceLayer) l = 0;
            return l;
        }

        void Attach()
        {
            if (_attached) return;
            double attachStart = Time.realtimeSinceStartupAsDouble;
            var d = SpaceFlightDirector.Instance;
            _closeUp = TonysMoonPlanetForgeHook.CloseUpRoot;
            if (d == null || d.Origin == null || d.Builder == null || d.CameraRig == null || _closeUp == null) return;
            var nextLocal = TonysMoonPlanetForgeHook.LocalCollider;
            if (_local != null && _local != nextLocal) _local.RemoveAnchor(SiteAnchor);
            if (_fpc == null) _fpc = Object.FindAnyObjectByType<FirstPersonController>();
            int layer = ChooseWalkLayer();
            if (layer != _walkLayer) { Debug.Log($"[Xenoarch] Landed frame: walk layer {_walkLayer} -> {layer} (re-chosen in 1P)."); _walkLayer = layer; }
            _closeUpSpaceRot = _closeUp.transform.rotation;
            _follower = _closeUp.GetComponent<TonysMoonApproach.CloseUpFollower>();
            if (_follower != null) _follower.enabled = false;
            _attached = true;
            Place();
            Stamp(force: true);
            double placedAt = Time.realtimeSinceStartupAsDouble;
            _local = nextLocal;
            if (_local != null)
            {
                _local.CollisionLayer = _walkLayer;
                // t789: the patches must live in the PLAYER's physics scene (the space scene has its own), or the
                // CharacterController / Physics.Raycast can never touch them.
                var physScene = _fpc != null ? _fpc.gameObject.scene : _ship != null ? _ship.gameObject.scene : UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                double hostStart = Time.realtimeSinceStartupAsDouble;
                _local.HostPatchesInScene(physScene);
                Debug.Log($"[Xenoarch] Landed frame: collision patches hosted in physics scene '{physScene.name}' (planet frame scene '{(_local.Frame != null ? _local.Frame.gameObject.scene.name : "?")}').");
                if (_fpc != null)
                    Debug.Log($"[Xenoarch] Landed frame: collision patches on layer {_walkLayer}; player layer {_fpc.gameObject.layer} ignores it: {Physics.GetIgnoreLayerCollision(_fpc.gameObject.layer, _walkLayer)}.");
                Physics.SyncTransforms();
                double groundStart = Time.realtimeSinceStartupAsDouble;
                // Pre-cook the ground under the feet now (normally already warm from the 1P ship anchor in descent).
                bool groundReady = _local.EnsureGroundNow(_contact, SiteAnchor);
                double groundEnd = Time.realtimeSinceStartupAsDouble;
                Debug.Log($"[Xenoarch] Landed collision handoff: host + sync {(groundStart - hostStart) * 1000.0:0.0} ms; ensure ground {(groundEnd - groundStart) * 1000.0:0.0} ms, ready={groundReady}.");
                _local.SetPinned(SiteAnchor, _contact);
                if (_fpc != null) _local.SetAnchor(PlanetaryLocalCollider.PlayerAnchor, _fpc.transform);
            }
            double lightingStart = Time.realtimeSinceStartupAsDouble;
            TakeSun();
            _viewCam = _fpc != null && _fpc.ViewCamera != null ? _fpc.ViewCamera : Camera.main;
            if (_viewCam != null)
            {
                _farBefore = _viewCam.farClipPlane;
                if (_viewCam.farClipPlane < ExtraFarClip) _viewCam.farClipPlane = ExtraFarClip;
            }
            d.Builder.ShowShipModel(false);
            double attachedAt = Time.realtimeSinceStartupAsDouble;
            Debug.Log($"[Xenoarch] Cabin handoff CPU: pose and layers {(placedAt - attachStart) * 1000.0:0.0} ms, " +
                      $"collision stage {(lightingStart - placedAt) * 1000.0:0.0} ms, lighting and view {(attachedAt - lightingStart) * 1000.0:0.0} ms.");
            PlanetaryPerfTelemetry.Marker("landed frame attached");
        }

        void Detach(bool keepLandingPatch = false)
        {
            SetProbe(false);
            if (!_attached) return;
            _attached = false;
            RestoreLayers();
            if (_closeUp != null) _closeUp.transform.rotation = _closeUpSpaceRot;
            if (_follower != null) _follower.enabled = true;
            if (_local != null)
            {
                _local.UnhostPatches();
                _local.CollisionLayer = -1;
                _local.RemoveAnchor(PlanetaryLocalCollider.PlayerAnchor);
                if (!keepLandingPatch) _local.RemoveAnchor(SiteAnchor);
                _local.RemoveAnchor(ExitAnchor);
            }
            RestoreSun();
            if (_viewCam != null) { _viewCam.farClipPlane = _farBefore; _viewCam = null; }
            Physics.SyncTransforms();
        }

        /// <summary>Space-world → Ship_Starter-world rotation (inverse of the camera rig's interior → space mapping).</summary>
        static Quaternion SpaceToInterior(SpaceFlightDirector d)
        {
            var r = d.Origin.FocusRotation * d.CameraRig.InteriorBasisInverse;
            return Quaternion.Inverse(r);
        }

        void Place()
        {
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null || d.Builder == null || _closeUp == null) return;
            if (!d.Builder.TryGetBodyPosition(TonysMoonApproach.ActiveBodyId, out var centre, out _)) return;
            var o = d.Origin;
            var radial = o.Focus - centre;
            if (radial.SqrMagnitude < 1.0) return;
            var dir = radial.Normalized.ToVector3();
            // Radius frozen at attach: the landing clamp may raise LandingSurfaceRadius later, which would re-open a gap
            // after the ground snap below has seated the gear.
            if (_surfaceR < 1000f)
                _surfaceR = TonysMoonLanding.LandingSurfaceRadius > 1000f
                    ? TonysMoonLanding.LandingSurfaceRadius
                    : TonysMoonLanding.SampledSurfaceRadius(dir);
            var inv = SpaceToInterior(d);
            var t = _closeUp.transform;
            var up = inv * dir;
            _up = up.normalized;
            var pos = _contact - up * _surfaceR + up * _groundOffset;
            var rot = inv * _closeUpSpaceRot;
            // t783: only real changes re-pose the moon (float noise in the double->float chain used to nudge it, and every
            // collision patch with it, by a few mm each frame), and PhysX gets the new pose before the next
            // CharacterController.Move (autoSyncTransforms is off).
            if ((t.position - pos).sqrMagnitude > 4e-6f || Quaternion.Angle(t.rotation, rot) > 1e-3f)
            {
                t.SetPositionAndRotation(pos, rot);
                if (_local != null) _local.SyncHostedPose();
                Physics.SyncTransforms();
            }
        }

        void LateUpdate()
        {
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.CameraRig == null) return;
            if (_shuttle)
            {
                if (!TonysMoonLanding.ShuttleTouchedDown) { End(); return; }
            }
            else if (!TonysMoonLanding.IsTouchedDown && !TonysMoonLanding.IsDescending) { End(); return; }
            // F2 3P at the helm draws the space layer only: hand the moon back to the space view until 1P returns.
            // The shuttle's frame only exists while the player is on foot beside it, so it stays attached.
            bool want = _shuttle || !d.CameraRig.ThirdPerson;
            // A camera change is temporary. Keep the baked landing patch in the space scene
            // so returning to the cabin can rehost it without rebuilding the pinned ground.
            if (want != _attached) { if (want) Attach(); else Detach(keepLandingPatch: true); }
            if (!_attached) { UpdateGravity(); return; }
            if (TonysMoonPlanetForgeHook.CloseUpRoot != _closeUp) { Detach(); Attach(); if (!_attached) return; }
            Place();
            // The player's rolling patch must exist for the whole landed stay. Attach() registers it only if the
            // FirstPersonController was already found, and nothing re-registered it afterwards. Idempotent per frame.
            if (_local != null && _fpc != null && !_fpc.Seated) _local.SetAnchor(PlanetaryLocalCollider.PlayerAnchor, _fpc.transform);
            SnapToGround();
            if (_shuttle) TickShuttleFootSettle();
            GroundGuard();
            Stamp();
            AimSun();
            if (!_lightReported && _lightReportAt < 0f) _lightReportAt = Time.unscaledTime + 6f;
            if (_lightReportAt > 0f && Time.unscaledTime >= _lightReportAt) { _lightReportAt = -1f; _lightReported = true; LandedLightingReport.Log(); }
            if (d.Builder != null) d.Builder.ShowShipModel(false);
            UpdateGravity();
            // t788: the ground probe runs whenever the player is on foot (not only "off ship"): standing on the deck or ramp
            // it is a no-op (the feet are well above the terrain), and it must never be switched off by the aboard test.
            SetProbe(_local != null && _fpc != null && !_fpc.Seated);
        }

        // ---------------------------------------------------------------- t783: solid footing on the collision patches

        void SetProbe(bool on)
        {
            if (on == _probeOn) return;
            _probeOn = on;
            if (on)
            {
                FirstPersonController.ExternalGround = Probe;
                FirstPersonController.ExternalGroundCorrected += OnCorrected;
            }
            else
            {
                if (FirstPersonController.ExternalGround == (FirstPersonController.GroundProbe)Probe) FirstPersonController.ExternalGround = null;
                FirstPersonController.ExternalGroundCorrected -= OnCorrected;
            }
        }

        /// <summary>Ground height of the baked collision patch under the player's feet (excavation cutouts excluded, so digs
        /// stay open). Called by the FirstPersonController after every move while the player is off the ship.</summary>
        static bool Probe(Vector3 feet, out float groundY)
        {
            groundY = 0f;
            var f = Instance;
            if (f == null || !f._attached || f._local == null || !f._local.Ready) return false;
            var frame = f._local.Frame;
            if (frame == null) return false;
            var lf = (Unity.Mathematics.double3)(Unity.Mathematics.float3)frame.InverseTransformPoint(feet);
            double r = Unity.Mathematics.math.length(lf);
            if (r < 1.0) return false;
            if (PlanetaryCutoutRegistry.Contains(f._local.Source.BodyId, lf / r, f._local.Source.BaseRadius, 1.0)) return false;
            var up = f._up;
            // t788: start 3 m above the feet (was 1.6 m): a capsule that slipped further than 1.6 m under the patch was
            // invisible to the probe and fell on for ~2 s until the 3 m GroundGuard caught it (the "fall through, then reset").
            if (f._local.RaycastPatches(new Ray(feet + up * 3f, -up), 8f, out var hit))
            {
                f._gapSince = -1f;
                groundY = hit.point.y;
                return true;
            }
            // t789: no patch under the feet: fall back to the authoritative surface for this frame, AND get a real patch
            // here. Before, the fallback silently held the capsule up with no collider under it (every frame: fall, lift =
            // the jitter past the ship) while nothing asked the collider to cover the spot.
            double sr = f._local.SurfaceRadiusAt(feet);
            float delta = (float)(sr - r);
            if (Mathf.Abs(delta) > 60f) return false;
            // Only a gap when the feet are actually at ground level (not on the deck / ramp, metres above the terrain).
            if (delta > -2f) f.OnCoverageGap(feet);
            groundY = (feet + up * delta).y;
            return true;
        }

        /// <summary>t788: metres between the feet and the collision patch straight below (along up); +inf if no patch is hit.</summary>
        float GapAboveTerrain(Vector3 feet)
        {
            if (_local == null || !_local.Ready) return float.PositiveInfinity;
            if (!_local.RaycastPatches(new Ray(feet + _up * 3f, -_up), 40f, out var hit)) return float.PositiveInfinity;
            return Vector3.Dot(feet - hit.point, _up);
        }

        float _nextFlip;

        /// <summary>No enabled patch under the feet. Ask for a top-priority (non-blocking) patch at once; if the gap
        /// outlives ~0.3 s, cook one synchronously (backstop, max 1/s) so a gap can never persist.</summary>
        void OnCoverageGap(Vector3 feet)
        {
            if (_local == null) return;
            float now = Time.unscaledTime;
            if (_gapSince < 0f || now - _lastGap > 0.2f) { _gapSince = now; _gapEpisodes++; }
            _lastGap = now;
            if (_fpc != null && !_local.HasAnchor(PlanetaryLocalCollider.PlayerAnchor))
                _local.SetAnchor(PlanetaryLocalCollider.PlayerAnchor, _fpc.transform);
            _local.RequestCoverage(PlanetaryLocalCollider.PlayerAnchor);
            if (now - _gapSince > 0.3f && now >= _nextBackstop)
            {
                _nextBackstop = now + 1f;
                if (now >= _nextGapLog)
                {
                    _nextGapLog = now + 20f;
                    Debug.LogWarning($"[Xenoarch] Landed frame: coverage gap under the feet for {now - _gapSince:0.00} s (episode {_gapEpisodes}); cooking a patch now. {_local.DescribeCoverage(feet)}");
                }
                _local.EnsureGroundNow(feet, PlanetaryLocalCollider.PlayerAnchor);
                Physics.SyncTransforms();
                PlanetaryPerfTelemetry.Marker("ground gap backstop");
            }
        }

        void OnCorrected(FirstPersonController fpc, float lifted)
        {
            _corrections++;
            _correctedM += lifted;
            if (lifted > 0.03f && Time.unscaledTime >= _nextDiag) { _nextDiag = Time.unscaledTime + 20f; DiagnoseFootContact(fpc); }
            if (Time.unscaledTime >= _nextCorrectionLog)
            {
                _nextCorrectionLog = Time.unscaledTime + 10f;
                Debug.Log($"[Xenoarch] Landed frame: ground probe kept the player on the collision patch ({_corrections} corrections, {_correctedM:0.00} m total so far).");
            }
        }

        /// <summary>One-shot report of why the CharacterController was under the patch (layer matrix, scene query, frame
        /// handedness, overlap), so the next play test shows the real cause in Editor.log.</summary>
        void DiagnoseFootContact(FirstPersonController fpc)
        {
            var cc = fpc.GetComponent<CharacterController>();
            var pos = fpc.transform.position;
            var sb = new System.Text.StringBuilder("[Xenoarch] Foot-contact diagnostic: ");
            Collider patch = null;
            if (_local.RaycastPatches(new Ray(pos + _up * 1.6f, -_up), 4f, out var ph)) patch = ph.collider;
            if (patch != null)
            {
                var m = patch.transform.localToWorldMatrix;
                sb.Append($"patch '{patch.name}' layer {patch.gameObject.layer} enabled {patch.enabled} trigger {patch.isTrigger}");
                if (patch is MeshCollider mc) sb.Append($" convex {mc.convex} mesh {(mc.sharedMesh != null ? mc.sharedMesh.vertexCount : 0)}v");
                sb.Append($", matrix det {m.determinant:0.###}, player layer {fpc.gameObject.layer} ignores {Physics.GetIgnoreLayerCollision(fpc.gameObject.layer, patch.gameObject.layer)}");
                sb.Append($", patch hit normal·up {Vector3.Dot(ph.normal, _up):0.00}");
                bool scene = Physics.Raycast(pos + _up * 1.6f, -_up, out var sh, 4f, ~0, QueryTriggerInteraction.Ignore);
                sb.Append($", scene raycast hits {(scene ? sh.collider.name : "nothing")}");
            }
            else
            {
                sb.Append("no patch under the feet");
                // Where IS the surface? A long two-sided search tells a hole (nothing) from a capsule that sank below it.
                if (_local.RaycastPatches(new Ray(pos + _up * 60f, -_up), 160f, out var far))
                    sb.Append($" (patch '{far.collider.name}' found {Vector3.Dot(far.point - pos, _up):+0.00;-0.00} m along up from the player)");
                bool scene = Physics.Raycast(pos + _up * 60f, -_up, out var sh2, 160f, ~0, QueryTriggerInteraction.Ignore);
                sb.Append($", scene raycast hits {(scene ? $"{sh2.collider.name} at {Vector3.Dot(sh2.point - pos, _up):+0.00;-0.00} m" : "nothing")}");
            }
            if (cc != null)
            {
                sb.Append($"; CC enabled {cc.enabled} grounded {cc.isGrounded} flags {cc.collisionFlags} skin {cc.skinWidth:0.000} include {cc.includeLayers.value} exclude {cc.excludeLayers.value}");
                if (patch != null)
                {
                    float s = Mathf.Abs(fpc.transform.lossyScale.y);
                    var c = fpc.transform.TransformPoint(cc.center);
                    float rad = cc.radius * s, half = Mathf.Max(0f, cc.height * 0.5f * s - rad);
                    var hits = Physics.OverlapCapsule(c - Vector3.up * half, c + Vector3.up * half, rad + 0.05f, 1 << patch.gameObject.layer, QueryTriggerInteraction.Ignore);
                    bool touches = false;
                    foreach (var h in hits) if (h == patch) { touches = true; break; }
                    sb.Append($", capsule overlaps patch {touches}");
                }
            }
            sb.Append($"; queriesHitBackfaces {Physics.queriesHitBackfaces}; coverage: {_local.DescribeCoverage(pos)}.");
            Debug.LogWarning(sb.ToString());
        }

        /// <summary>t776: seat Mark_1's landing gear on the actual baked PlanetaryLocalCollider patch. Rays go down from
        /// each gear foot; the highest ground (relative to its own foot) is moved to exactly foot height, so no foot is
        /// buried and the gap under the others is only the terrain's own slope. Polls quickly until the patch under the
        /// feet exists, then re-checks a few times. Patches are children of the moon frame, so they move with it.</summary>
        void SnapToGround()
        {
            if (_local == null || _closeUp == null || Time.unscaledTime < _nextSnap) return;
            if (_grounded && _snaps >= 6) return;
            // Never re-seat the moon once the ramp is moving / down or the player has left: it would lift the ground under
            // (or drop it away from) the ramp tip that was just set against it.
            var rh = ShipRampHinge.Instance;
            if (_grounded && ((rh != null && !rh.IsClosed) || _offShip)) return;
            _nextSnap = Time.unscaledTime + (_grounded ? 2f : 0.25f);
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null || d.Builder == null) return;
            if (!d.Builder.TryGetBodyPosition(TonysMoonApproach.ActiveBodyId, out var centre, out _)) return;
            var radial = d.Origin.Focus - centre;
            if (radial.SqrMagnitude < 1.0) return;
            var up = (SpaceToInterior(d) * radial.Normalized.ToVector3()).normalized;
            float best = float.NegativeInfinity;
            int hits = 0;
            for (int i = 0; i < _feet.Count; i++)
            {
                var f = _feet[i];
                if (_local.RaycastPatches(new Ray(f + up * 60f, -up), 160f, out var hit))
                {
                    hits++;
                    best = Mathf.Max(best, Vector3.Dot(hit.point - f, up));
                }
            }
            if (hits == 0)
            {
                if (!_grounded) _local.EnsureGroundNow(_contact, SiteAnchor);
                return;
            }
            _snaps++;
            if (Mathf.Abs(best) > 0.02f && Mathf.Abs(best) < 500f)
            {
                _groundOffset -= best;
                Place();
                Physics.SyncTransforms();
                Debug.Log($"[Xenoarch] Landed frame: gear seated on the collision patch ({hits}/{_feet.Count} feet hit, moved the moon {-best:+0.00;-0.00} m, total {_groundOffset:+0.00;-0.00} m).");
            }
            _grounded = true;
        }

        internal static bool TrySettleSurfaceShuttle(Transform shuttle, Vector3 up)
        {
            var frame = Instance;
            if (frame == null || !frame._shuttle || !frame._grounded || frame._local == null) return false;
            frame._shuttleFeetSettled = ShuttleFootSettle.TrySettle(shuttle, up, out _, frame._local);
            return frame._shuttleFeetSettled;
        }

        void TickShuttleFootSettle()
        {
            if (_shuttleFeetSettled || !_grounded) return;
            if (!ShuttleFlight.TryGetParkedSurfaceShuttle(out var model) || model == null) return;
            var up = _up.sqrMagnitude > 0.01f ? _up.normalized : Vector3.up;
            TrySettleSurfaceShuttle(model, up);
        }

        /// <summary>t778: safety net for the ramp-and-walk flow (the old EmergencyClamp only ran in the airlock-era TonysMoonVisit).
        /// While the player is off the ship: (1) feet more than the clamp depth (3 m) below the authoritative surface, or
        /// (2) feet more than 0.6 m under the baked collision patch, are lifted back onto the ground. Excavation cutouts are
        /// exempt, same as the original clamp.</summary>
        void GroundGuard()
        {
            if (!_offShip || _fpc == null || _fpc.Seated || _local == null || !_local.Ready) return;
            if (Time.unscaledTime < _nextGuard) return;
            _nextGuard = Time.unscaledTime + 0.1f;
            var frame = _local.Frame;
            if (frame == null) return;
            var cc = _fpc.GetComponent<CharacterController>();
            var pos = _fpc.transform.position;
            var feet = cc != null ? new Vector3(pos.x, cc.bounds.min.y, pos.z) : pos;
            var localFeet = (Unity.Mathematics.double3)(Unity.Mathematics.float3)frame.InverseTransformPoint(feet);
            double feetR = Unity.Mathematics.math.length(localFeet);
            if (feetR < 1.0) return;
            var unit = localFeet / feetR;
            if (PlanetaryCutoutRegistry.Contains(_local.Source.BodyId, unit, _local.Source.BaseRadius, 1.0)) return;

            float lift = 0f;
            string why = null;
            if (_local.RaycastPatches(new Ray(feet + _up * 40f, -_up), 80f, out var hit))
            {
                float under = Vector3.Dot(hit.point - feet, _up);
                // t783: backstop only; the per-frame ground probe keeps the feet on the patch, so this fires only if the
                // probe is missing (1.5 m, not 0.6 m: it used to fight the free fall every ~1.9 s = the "skipping").
                if (under > 1.5f) { lift = under + 0.15f; why = $"{under:0.0} m under the collision patch"; }
            }
            if (why == null)
            {
                double surfaceR = _local.Source.SampleSurfaceRadius(unit);
                double depth = _local.settings != null ? _local.settings.emergencyClampDepthMeters : 3.0;
                if (feetR < surfaceR - depth) { lift = (float)(surfaceR - feetR) + 0.3f; why = $"{surfaceR - feetR:0.0} m below the authoritative surface"; }
            }
            if (why == null) return;
            _local.EnsureGroundNow(feet + _up * lift, PlanetaryLocalCollider.PlayerAnchor);
            _fpc.Teleport(pos + _up * lift, _fpc.transform.rotation);
            Physics.SyncTransforms();
            Debug.LogWarning($"[Xenoarch] Landed frame: player feet were {why}; lifted {lift:0.00} m back onto the ground.");
            PlanetaryPerfTelemetry.Marker("ground guard lift");
        }

        void UpdateGravity()
        {
            if (_fpc == null) _fpc = Object.FindAnyObjectByType<FirstPersonController>();
            if (_fpc == null) return;
            var p = _fpc.transform.position;
            bool insideXZ = p.x >= _hull.min.x && p.x <= _hull.max.x && p.z >= _hull.min.z && p.z <= _hull.max.z;
            // Aboard = on the deck, or on the ramp above its last ~0.4 m (ship gravity keeps the walk down the ramp
            // grounded); off = the bottom of the ramp, under the belly or anywhere outside the hull footprint.
            // t788: the hull footprint test alone called the player "aboard" whenever terrain inside the footprint rose more
            // than 0.4 m above the touchdown point, flipping ship gravity (9.8) on, the ground probe off and letting the
            // capsule fall through the patch; it also flapped every few frames at the ramp foot. Now: aboard additionally
            // needs real clearance above the terrain (hysteresis 0.5 / 1.0 m) and the state holds for at least 0.35 s.
            bool geomAboard = insideXZ && p.y >= _contact.y + 0.4f && p.y <= _hull.max.y + 1f;
            // t847u: seated in a surface vehicle (rover) is still outside: moon gravity, helmet, surface systems stay on.
            // t861u: the whole board / drive / get-out sequence (AnyOccupied), not only Driving (AnySeated). The player is
            // Seated while gliding in and out, so "Seated && !AnySeated" called them aboard the SHIP for ~1.5-2.5 s: ship
            // gravity (9.8) replaced moon gravity under the rover's wheel colliders, the 978-renderer cabin was restored and
            // the surface systems switched off, right while the rover changed between parked and driving physics.
            bool inRover = DMI.Xenoarch.Vehicles.RoverVehicle.AnyOccupied;
            bool aboard = _fpc.Seated && !inRover;
            if (!aboard && !inRover && geomAboard)
            {
                var cc0 = _fpc.GetComponent<CharacterController>();
                var feet0 = cc0 != null ? new Vector3(p.x, cc0.bounds.min.y, p.z) : p;
                float gap = GapAboveTerrain(feet0);
                aboard = gap > (_offShip ? 1.0f : 0.5f);
            }
            bool off = !aboard;
            if (off == _offShip) return;
            if (!_fpc.Seated && Time.unscaledTime < _nextFlip) return;
            _nextFlip = Time.unscaledTime + 0.35f;
            _offShip = off;
            if (off)
            {
                float g = Mathf.Max(0.4f, TonysMoonIds.GravityG * 9.81f);
                _fpcGravityBefore = _fpc.gravity;
                _gravityBefore = Physics.gravity;
                _fpc.gravity = g;
                Physics.gravity = new Vector3(0f, -g, 0f);
                _gravitySwapped = true;
                PlanetaryPerfTelemetry.SetPhase("on-foot");
                PlanetaryPerfTelemetry.Marker("left ship via ramp");
            }
            else
            {
                RestoreGravity();
                PlanetaryPerfTelemetry.SetPhase("landed");
                PlanetaryPerfTelemetry.Marker("returned aboard");
            }
        }

        void RestoreGravity()
        {
            if (!_gravitySwapped) return;
            _gravitySwapped = false;
            _offShip = false;
            if (_fpc != null) _fpc.gravity = _fpcGravityBefore;
            Physics.gravity = _gravityBefore;
        }

        void Stamp(bool force = false)
        {
            if (_closeUp == null) return;
            if (!force && Time.unscaledTime < _nextStamp) return;
            _nextStamp = Time.unscaledTime + 0.5f;
            _closeUp.GetComponentsInChildren(true, _scratch);
            for (int i = 0; i < _scratch.Count; i++)
            {
                var go = _scratch[i].gameObject;
                if (go.layer == _walkLayer) continue;
                if (!_layerWas.ContainsKey(go)) _layerWas[go] = go.layer;
                go.layer = _walkLayer;
            }
            _scratch.Clear();
        }

        void RestoreLayers()
        {
            if (_closeUp == null) { _layerWas.Clear(); return; }
            _closeUp.GetComponentsInChildren(true, _scratch);
            for (int i = 0; i < _scratch.Count; i++)
            {
                var go = _scratch[i].gameObject;
                go.layer = _layerWas.TryGetValue(go, out int was) ? was : _spaceLayer;
            }
            _scratch.Clear();
            _layerWas.Clear();
        }

        void TakeSun()
        {
            if (!TonysMoonVisit.IsActive)
            {
                _ambientModeBefore = RenderSettings.ambientMode;
                _ambientBefore = RenderSettings.ambientLight;
                _ambientTaken = true;
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = TonysMoonVisit.SurfaceAmbient;
            }
            var sd = SunDirector.Instance;
            var l = sd != null && sd.SunLight != null ? sd.SunLight : RenderSettings.sun;
            if (l == null || l.type != LightType.Directional) return;
            _sun = l;
            _sunRot = l.transform.rotation;
            _sunIntensity = l.intensity;
            _sunShadows = l.shadows;
            _sunMask = l.cullingMask;
            _sunLayers = l.renderingLayerMask;
            _sunColor = l.color;
            _sunTaken = true;
            l.shadows = LightShadows.Soft;
            l.intensity = Mathf.Max(l.intensity, 1.6f);
            // Lights both the moon (walk layer) and Mark_1 / the player (their own layers stay in the mask).
            l.cullingMask = _sunMask | (1 << _walkLayer);
            l.renderingLayerMask = _sunLayers | SpaceSystemBuilder.SpaceLitRenderingLayer | 1;
            var b = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Builder : null;
            if (b != null && b.StarLight != null) l.color = b.StarLight.color;
            AimSun();
        }

        void AimSun()
        {
            if (!_sunTaken || _sun == null) return;
            var d = SpaceFlightDirector.Instance;
            var star = d != null && d.Builder != null ? d.Builder.StarLight : null;
            if (star == null || d.Origin == null || d.CameraRig == null) return;
            _sun.transform.rotation = SpaceToInterior(d) * star.transform.rotation;
        }

        void RestoreSun()
        {
            if (_ambientTaken)
            {
                RenderSettings.ambientMode = _ambientModeBefore;
                RenderSettings.ambientLight = _ambientBefore;
                _ambientTaken = false;
            }
            if (_sunTaken && _sun != null)
            {
                _sun.transform.rotation = _sunRot;
                _sun.intensity = _sunIntensity;
                _sun.shadows = _sunShadows;
                _sun.cullingMask = _sunMask;
                _sun.renderingLayerMask = _sunLayers;
                _sun.color = _sunColor;
            }
            _sunTaken = false;
            _sun = null;
        }

        void OnDestroy()
        {
            SetProbe(false);
            if (Instance == this) { Instance = null; Detach(); RestoreGravity(); }
            if (_local != null)
            {
                _local.RemoveAnchor(SiteAnchor);
                _local.UnhostPatches();
            }
        }
    }
}
