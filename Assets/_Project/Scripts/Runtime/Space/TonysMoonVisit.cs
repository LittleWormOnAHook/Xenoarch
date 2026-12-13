using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.UI;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// On-foot disembark onto the real Planet Forge moon beside the landed 3P ship. No temporary
    /// Unity Terrain pad is created. The close-up landscape is briefly aligned so the landing radial
    /// is world +Y (CharacterController is world-Y), then restored when the player re-boards.
    /// Ground is the rolling Burst collision patch (<see cref="PlanetaryLocalCollider"/>): the player is only placed
    /// once that patch is cooked and a downward ray hits it. The radius clamp is an emergency safeguard only.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public sealed class TonysMoonVisit : MonoBehaviour
    {
        /// <summary>On-foot Sol intensity (matches the space StarLight).</summary>
        const float SurfaceSunIntensity = 1.6f;
        /// <summary>Flat ambient fill so the night side / shadows stay readable (linear colour).</summary>
        internal static readonly Color SurfaceAmbient = new Color(0.07f, 0.072f, 0.08f, 1f);

        public static TonysMoonVisit Active { get; private set; }
        public static bool IsActive => Active != null;
        public static void EndIfActive() { if (Active != null) Active.Leave(silent: true); }

        Vector3 _returnPos;
        Quaternion _returnRot;
        Vector3 _gravityBefore;
        bool _haveGravity;

        GameObject _closeUp;
        Quaternion _closeUpRotBefore;
        SpaceVector3d _focusBefore;
        Quaternion _focusRotBefore;
        bool _aligned;

        int _walkLayer;
        int _spaceLayer = 30;
        readonly Dictionary<GameObject, int> _layerWas = new Dictionary<GameObject, int>(256);
        readonly List<Transform> _stampScratch = new List<Transform>(512);
        float _nextStamp;
        PlanetaryLocalCollider _local;
        float _fpcGravityBefore;
        bool _haveFpcGravity;
        Camera _viewCam;
        float _farClipBefore;
        GameObject _hullBlocker;
        GameObject _beacon;
        Vector3 _shipPosAtBlocker;
        float _nextPlayerClamp;
        float _enteredAt = -10f;
        /// <summary>Stepped out a moment ago: the return beacon ignores the very key press that opened the hatch.</summary>
        public bool JustEntered => Time.unscaledTime - _enteredAt < 0.75f;

        // Surface environment taken over while on foot (restored on Leave).
        Light _sun;
        Quaternion _sunRot;
        float _sunIntensity;
        LightShadows _sunShadows;
        int _sunMask;
        int _sunLayers;
        Color _sunColor;
        bool _sunTaken;
        Material _skyBefore;
        bool _skySwapped;
        UnityEngine.Rendering.AmbientMode _ambModeBefore;
        Color _ambBefore;
        bool _ambSwapped;

        static FirstPersonController Player() => Object.FindAnyObjectByType<FirstPersonController>();

        public static bool Enter()
        {
            if (Active != null || !TonysMoonLanding.IsTouchedDown) return false;
            var fpc = Player();
            if (fpc == null) { Toast.Show("Leave the seat first.", 3f); return false; }
            var go = new GameObject("[Tony's Moon Visit]");
            var v = go.AddComponent<TonysMoonVisit>();
            try
            {
                if (!v.Build(fpc)) { Object.Destroy(go); return false; }
                return true;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Xenoarch] Tony's Moon airlock failed: " + e.Message);
                try { v.Leave(silent: true); } catch { /* best effort */ }
                if (go != null) Object.Destroy(go);
                Toast.Show("Airlock couldn't open onto the surface. Try again.", 5f);
                return false;
            }
        }

        bool Build(FirstPersonController fpc)
        {
            var s = SpaceFlightSettings.Active;
            var dk = s != null ? s.docking : null;
            _walkLayer = 0;
            if (dk != null)
            {
                _walkLayer = dk.visitLayer;
                var cam = fpc.ViewCamera != null ? fpc.ViewCamera : Camera.main;
                if (cam != null && (cam.cullingMask & (1 << _walkLayer)) == 0) _walkLayer = 0;
                if (Physics.GetIgnoreLayerCollision(fpc.gameObject.layer, _walkLayer)) _walkLayer = 0;
                if (s != null && _walkLayer == s.general.spaceLayer) _walkLayer = 0;
            }
            if (s != null) _spaceLayer = s.general.spaceLayer;

            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null || d.Builder == null) return false;
            if (!d.Builder.TryGetBodyPosition(TonysMoonApproach.ActiveBodyId, out var centre, out _)) return false;

            TonysMoonPlanetForgeHook.PrepareSurfaceQuery?.Invoke();

            _closeUp = TonysMoonPlanetForgeHook.CloseUpRoot;
            var o = d.Origin;
            var radial = o.Focus - centre;
            if (radial.SqrMagnitude < 1.0) return false;
            var up = radial.Normalized.ToVector3();
            var align = Quaternion.FromToRotation(up, Vector3.up);

            _focusBefore = o.Focus;
            _focusRotBefore = o.FocusRotation;
            if (_closeUp != null) _closeUpRotBefore = _closeUp.transform.rotation;
            if (align != Quaternion.identity)
            {
                if (_closeUp != null) _closeUp.transform.rotation = align * _closeUp.transform.rotation;
                o.Focus = centre + SpaceVector3d.From(align * radial.ToVector3());
                o.FocusRotation = align * o.FocusRotation;
                _aligned = true;
            }

            d.StoreShipPose();
            d.Builder.EnsureShipModel(s);
            d.Builder.ShowShipModel(true);
            d.Builder.PoseShipModel(o.FocusWorld, o.FocusRotation, Quaternion.identity);

            StampWalkLayer(force: true);
            _local = TonysMoonPlanetForgeHook.LocalCollider;
            if (_local != null) _local.CollisionLayer = _walkLayer;
            // The alignment rotated the planet frame (and its cooked patches): push the poses to PhysX before raycasts.
            Physics.SyncTransforms();

            // Gravity only changes once ground is confirmed under the exit.
            if (!TryPlaceExit(fpc, out var feet, out var look, out var beaconAt))
            {
                if (_local != null) { _local.RemoveAnchor("exit"); _local.CollisionLayer = -1; }
                RestoreAlignment();
                RestoreLayers();
                Toast.Show("Surface collision isn't ready yet — try the airlock again.", 4f);
                return false;
            }

            _gravityBefore = Physics.gravity;
            _haveGravity = true;
            float g = Mathf.Max(0.4f, TonysMoonIds.GravityG * 9.81f);
            Physics.gravity = new Vector3(0f, -g, 0f);
            _fpcGravityBefore = fpc.gravity;
            _haveFpcGravity = true;
            fpc.gravity = g;
            // The moon is drawn by the overlay view camera on foot: see the horizon and the surrounding terrain.
            _viewCam = fpc.ViewCamera;
            if (_viewCam != null)
            {
                _farClipBefore = _viewCam.farClipPlane;
                if (_viewCam.farClipPlane < 12000f) _viewCam.farClipPlane = 12000f;
            }

            _hullBlocker = MakeHullBlocker();
            _shipPosAtBlocker = d.Builder.ShipModel != null ? d.Builder.ShipModel.position : o.FocusWorld;
            _beacon = MakeBeacon(beaconAt, look);
            TakeSurfaceEnvironment();

            _returnPos = fpc.transform.position;
            _returnRot = fpc.transform.rotation;
            UIState.FlightInputCaptured = false;
            fpc.Teleport(feet, look);
            if (_local != null) _local.SetAnchor(PlanetaryLocalCollider.PlayerAnchor, fpc.transform);
            PlanetaryPerfTelemetry.SetPhase("airlock-exit", 3f, "on-foot");
            PlanetaryPerfTelemetry.Marker("airlock exit placed");
            Active = this;
            _enteredAt = Time.unscaledTime;
            Toast.Show(ShuttleFlight.Active
                ? $"Out on {TonysMoonApproach.ActiveBodyName}. Aim at the shuttle (or the beacon) and press E to board."
                : $"Out on {TonysMoonApproach.ActiveBodyName}. Use Return to Ship when you're done.", 6f);
            return true;
        }

        bool TryPlaceExit(FirstPersonController fpc, out Vector3 feet, out Quaternion look, out Vector3 beaconAt)
        {
            feet = Vector3.zero;
            look = Quaternion.identity;
            beaconAt = Vector3.zero;
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null || d.Builder == null) return false;
            if (!d.Builder.TryGetBodyPosition(TonysMoonApproach.ActiveBodyId, out var centre, out _)) return false;

            d.Builder.EnsureShipModel(SpaceFlightSettings.Active);
            var ship = d.Builder.ShipModel;
            var shipPos = ship != null ? ship.position : d.Origin.FocusWorld;
            var shipRot = ship != null ? ship.rotation : d.Origin.FocusRotation;
            var up = Vector3.up;
            var right = Vector3.ProjectOnPlane(shipRot * Vector3.right, up);
            var fwd = Vector3.ProjectOnPlane(shipRot * Vector3.forward, up);
            if (right.sqrMagnitude < 1e-6f) right = Vector3.right;
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.forward;
            right.Normalize();
            fwd.Normalize();

            float starboard = 2f, port = 2f, fore = 2f, aft = 2f;
            if (ship != null)
            {
                foreach (var r in ship.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null || !r.enabled) continue;
                    var b = r.bounds;
                    var pts = new[]
                    {
                        new Vector3(b.min.x, b.min.y, b.min.z), new Vector3(b.min.x, b.min.y, b.max.z),
                        new Vector3(b.min.x, b.max.y, b.min.z), new Vector3(b.min.x, b.max.y, b.max.z),
                        new Vector3(b.max.x, b.min.y, b.min.z), new Vector3(b.max.x, b.min.y, b.max.z),
                        new Vector3(b.max.x, b.max.y, b.min.z), new Vector3(b.max.x, b.max.y, b.max.z)
                    };
                    for (int i = 0; i < pts.Length; i++)
                    {
                        var delta = pts[i] - shipPos;
                        float alongRight = Vector3.Dot(delta, right);
                        float alongFwd = Vector3.Dot(delta, fwd);
                        if (alongRight > starboard) starboard = alongRight;
                        if (-alongRight > port) port = -alongRight;
                        if (alongFwd > fore) fore = alongFwd;
                        if (-alongFwd > aft) aft = -alongFwd;
                    }
                }
            }
            else
            {
                float halfW = Mathf.Clamp(d.Builder.ShipModelHalfWidth, 2f, 40f);
                float halfL = Mathf.Clamp(d.Builder.ShipModelRadius * 0.65f, halfW, 50f);
                starboard = port = halfW;
                fore = aft = halfL;
            }

            const float clear = 4f;
            // Starboard first, then port, then aft / bow — always outside the horizontal hull footprint.
            var offsets = new[]
            {
                right * (starboard + clear),
                -right * (port + clear),
                -fwd * (aft + clear),
                fwd * (fore + clear)
            };
            var faces = new[] { -right, right, fwd, -fwd };

            TonysMoonPlanetForgeHook.PrepareSurfaceQuery?.Invoke();
            var centreWorld = d.Origin.FocusWorld - (d.Origin.Focus - centre).ToVector3();
            float ccSkin = 0.08f;
            if (fpc != null)
            {
                var cc = fpc.GetComponent<CharacterController>();
                if (cc != null) ccSkin = Mathf.Max(cc.skinWidth, 0.08f);
            }

            var lc = TonysMoonPlanetForgeHook.LocalCollider;
            for (int i = 0; i < offsets.Length; i++)
            {
                var probe = shipPos + offsets[i];
                var dir = (probe - centreWorld).sqrMagnitude > 1f ? (probe - centreWorld).normalized : up;
                float surfaceR = TonysMoonLanding.SampledSurfaceRadius(dir);
                if (surfaceR < 100f) continue;
                var ground = centreWorld + dir * surfaceR;
                if (lc != null)
                {
                    // Cook (or reuse) the collision patch at this exit, then require a real downward hit on it.
                    if (!lc.EnsureGroundNow(ground, "exit")) continue;
                    if (!lc.RaycastPatches(new Ray(ground + dir * 60f, -dir), 160f, out var hit)) continue;
                    ground = hit.point;
                }
                else if (TryLandscapeHit(centreWorld, dir, surfaceR, out var hitPoint))
                {
                    float live = Vector3.Distance(centreWorld, hitPoint);
                    if (live > surfaceR - 50f) ground = hitPoint;
                }
                else continue;
                // 0.5–1.0 m above the real surface so the capsule is never inside the collider.
                float hover = Mathf.Clamp(0.7f + ccSkin, 0.5f, 1.0f);
                feet = ground + dir * hover;
                look = Quaternion.LookRotation(faces[i], Vector3.up);
                // Beacon sits next to the exit, still clear of the hull, slightly toward the airlock.
                beaconAt = ground + dir * 0.9f - offsets[i].normalized * 1.2f;
                var beaconDir = (beaconAt - centreWorld).normalized;
                float beaconR = TonysMoonLanding.SampledSurfaceRadius(beaconDir);
                if (beaconR > 100f) beaconAt = centreWorld + beaconDir * beaconR + Vector3.up * 0.9f;
                return true;
            }
            return false;
        }

        GameObject MakeBeacon(Vector3 at, Quaternion look)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "Return to Ship";
            go.layer = _walkLayer;
            go.transform.SetPositionAndRotation(at, Quaternion.LookRotation(look * Vector3.forward, Vector3.up));
            go.transform.localScale = new Vector3(0.35f, 0.9f, 0.35f);
            var r = go.GetComponent<Renderer>();
            if (r != null)
            {
                var c = new Color(1f, 0.75f, 0.25f);
                var mpb = new MaterialPropertyBlock();
                mpb.SetColor("_BaseColor", c);
                mpb.SetColor("_Color", c);
                r.SetPropertyBlock(mpb);
            }
            var col = go.GetComponent<Collider>();
            if (col != null) col.isTrigger = true;
            go.AddComponent<TonysMoonReturnInteractable>().Init(this);
            return go;
        }

        GameObject MakeHullBlocker()
        {
            var d = SpaceFlightDirector.Instance;
            var ship = d != null && d.Builder != null ? d.Builder.ShipModel : null;
            if (ship == null) return null;
            var b = new Bounds(ship.position, Vector3.zero);
            bool any = false;
            foreach (var r in ship.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || !r.enabled) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            if (!any) return null;
            var go = new GameObject("Landed Hull Blocker");
            go.layer = _walkLayer;
            go.transform.SetPositionAndRotation(b.center, Quaternion.identity);
            // Inset the bottom slightly so the blocker rests on, not through, the terrain.
            var box = go.AddComponent<BoxCollider>();
            box.size = new Vector3(Mathf.Max(1f, b.size.x), Mathf.Max(0.5f, b.size.y - 0.4f), Mathf.Max(1f, b.size.z));
            box.center = new Vector3(0f, 0.2f, 0f);
            if (ShuttleFlight.Active) go.AddComponent<TonysMoonReturnInteractable>().Init(this);   // E on the parked shuttle itself boards
            return go;
        }

        /// <summary>Puts the close-up (and chunks SGT spawned since) on the walk layer. Throttled to 0.5 s and
        /// allocation-free (reused list); keyed by GameObject (no GetInstanceID).</summary>
        void StampWalkLayer(bool force = false)
        {
            if (_closeUp == null) return;
            if (!force && Time.unscaledTime < _nextStamp) return;
            _nextStamp = Time.unscaledTime + 0.5f;
            _closeUp.GetComponentsInChildren(true, _stampScratch);
            for (int i = 0; i < _stampScratch.Count; i++)
            {
                var go = _stampScratch[i].gameObject;
                if (go.layer == _walkLayer) continue;
                if (!_layerWas.ContainsKey(go)) _layerWas[go] = go.layer;
                go.layer = _walkLayer;
            }
            _stampScratch.Clear();
        }

        void RestoreLayers()
        {
            if (_closeUp == null) { _layerWas.Clear(); return; }
            _closeUp.GetComponentsInChildren(true, _stampScratch);
            for (int i = 0; i < _stampScratch.Count; i++)
            {
                var go = _stampScratch[i].gameObject;
                go.layer = _layerWas.TryGetValue(go, out int was) ? was : _spaceLayer;
            }
            _stampScratch.Clear();
            _layerWas.Clear();
        }

        void RestoreAlignment()
        {
            if (!_aligned) return;
            var d = SpaceFlightDirector.Instance;
            if (_closeUp != null) _closeUp.transform.rotation = _closeUpRotBefore;
            if (d != null && d.Origin != null)
            {
                d.Origin.Focus = _focusBefore;
                d.Origin.FocusRotation = _focusRotBefore;
                if (d.Builder != null)
                {
                    d.Builder.ShowShipModel(true);
                    d.Builder.PoseShipModel(d.Origin.FocusWorld, _focusRotBefore, Quaternion.identity);
                }
                d.StoreShipPose();
            }
            _aligned = false;
        }

        void LateUpdate()
        {
            if (Active != this) return;
            // SGT LOD can spawn new chunks after the initial stamp; keep them walkable and collide-able.
            StampWalkLayer();
            AimSun();
            FollowShip();
            if (Time.unscaledTime >= _nextPlayerClamp)
            {
                _nextPlayerClamp = Time.unscaledTime + 0.5f;
                ClampPlayer();
            }
        }

        /// <summary>Highest landscape-collider hit along <paramref name="dir"/> from above (ignores hull, beacon, player).</summary>
        static bool TryLandscapeHit(Vector3 centreWorld, Vector3 dir, float aroundR, out Vector3 point)
        {
            point = default;
            var root = TonysMoonPlanetForgeHook.CloseUpRoot;
            if (root == null) return false;
            var from = centreWorld + dir * (aroundR + 120f);
            var hits = Physics.RaycastAll(from, -dir, 400f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            bool any = false;
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.collider == null || !h.collider.transform.IsChildOf(root.transform)) continue;
                if (h.distance < best) { best = h.distance; point = h.point; any = true; }
            }
            return any;
        }

        /// <summary>Emergency safeguard only: if the player is well below the authoritative surface (a physics
        /// failure) and not inside an excavation cutout, put them back on top. Never fights normal contact or digging.</summary>
        void ClampPlayer()
        {
            if (_local != null && _local.Ready)
            {
                EmergencyClamp();
                return;
            }
            var fpc = Player();
            var d = SpaceFlightDirector.Instance;
            if (fpc == null || d == null || d.Origin == null || d.Builder == null) return;
            if (!d.Builder.TryGetBodyPosition(TonysMoonApproach.ActiveBodyId, out var centre, out _)) return;
            var centreWorld = d.Origin.FocusWorld - (d.Origin.Focus - centre).ToVector3();
            var pos = fpc.transform.position;
            var dir = pos - centreWorld;
            if (dir.sqrMagnitude < 1f) return;
            float r = dir.magnitude;
            dir /= r;
            var cc = fpc.GetComponent<CharacterController>();
            var feet = cc != null ? new Vector3(pos.x, cc.bounds.min.y, pos.z) : pos;
            if (!TryLandscapeHit(centreWorld, dir, r, out var ground)) return;
            float groundR = Vector3.Distance(centreWorld, ground);
            float feetR = Vector3.Distance(centreWorld, feet);
            if (feetR >= groundR - 0.25f) return;
            fpc.Teleport(pos + dir * (groundR - feetR + 0.3f), fpc.transform.rotation);
        }

        void EmergencyClamp()
        {
            var fpc = Player();
            if (fpc == null) return;
            var cc = fpc.GetComponent<CharacterController>();
            var pos = fpc.transform.position;
            var feet = cc != null ? new Vector3(pos.x, cc.bounds.min.y, pos.z) : pos;
            var frame = _local.Frame;
            var localFeet = (Unity.Mathematics.double3)(Unity.Mathematics.float3)frame.InverseTransformPoint(feet);
            double feetR = Unity.Mathematics.math.length(localFeet);
            if (feetR < 1.0) return;
            var unit = localFeet / feetR;
            double surfaceR = _local.Source.SampleSurfaceRadius(unit);
            double depth = _local.settings != null ? _local.settings.emergencyClampDepthMeters : 3.0;
            if (feetR >= surfaceR - depth) return;
            if (PlanetaryCutoutRegistry.Contains(_local.Source.BodyId, unit, _local.Source.BaseRadius, 1.0)) return;
            var dir = frame.TransformDirection((Vector3)(Unity.Mathematics.float3)unit).normalized;
            var ground = frame.TransformPoint((Vector3)(Unity.Mathematics.float3)(unit * surfaceR));
            _local.EnsureGroundNow(ground, PlanetaryLocalCollider.PlayerAnchor);
            fpc.Teleport(ground + dir * 1.0f + (pos - feet), fpc.transform.rotation);
            Debug.LogWarning($"[Planetary] Emergency clamp: player was {(surfaceR - feetR):0.0} m below the surface; re-seated.");
            PlanetaryPerfTelemetry.Marker("emergency clamp");
        }

        /// <summary>Keep the hull blocker on the parked ship when the landing clamp lifts it onto refined ground.</summary>
        void FollowShip()
        {
            var d = SpaceFlightDirector.Instance;
            var ship = d != null && d.Builder != null ? d.Builder.ShipModel : null;
            if (ship == null) return;
            var delta = ship.position - _shipPosAtBlocker;
            if (delta.sqrMagnitude < 1e-6f) return;
            _shipPosAtBlocker = ship.position;
            if (_hullBlocker != null) _hullBlocker.transform.position += delta;
        }

        /// <summary>Real Sol lighting on foot: the cabin sun (URP main, shadowed) is re-aimed along Sol's light, the
        /// moon gets a soft flat ambient fill and the deep-space Milky Way sky (not a painted planet sky).</summary>
        void TakeSurfaceEnvironment()
        {
            var sd = DMI.Xenoarch.Galaxy.SunDirector.Instance;
            var l = sd != null && sd.SunLight != null ? sd.SunLight : RenderSettings.sun;
            if (l != null && l.type == LightType.Directional)
            {
                _sun = l;
                _sunRot = l.transform.rotation;
                _sunIntensity = l.intensity;
                _sunShadows = l.shadows;
                _sunMask = l.cullingMask;
                _sunLayers = l.renderingLayerMask;
                _sunColor = l.color;
                _sunTaken = true;
                l.shadows = LightShadows.Soft;
                l.intensity = SurfaceSunIntensity;
                l.cullingMask = _sunMask | (1 << _walkLayer);
                l.renderingLayerMask = _sunLayers | SpaceSystemBuilder.SpaceLitRenderingLayer | 1;
                var star = SpaceFlightDirector.Instance != null && SpaceFlightDirector.Instance.Builder != null
                    ? SpaceFlightDirector.Instance.Builder.StarLight : null;
                if (star != null) l.color = star.color;
                AimSun();
            }

            _ambModeBefore = RenderSettings.ambientMode;
            _ambBefore = RenderSettings.ambientLight;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = SurfaceAmbient;
            _ambSwapped = true;

            var milky = SpaceCameraRig.ResolveMilkyWaySky();
            if (milky != null && RenderSettings.skybox != milky)
            {
                _skyBefore = RenderSettings.skybox;
                RenderSettings.skybox = milky;
                _skySwapped = true;
            }
            DynamicGI.UpdateEnvironment();
        }

        void AimSun()
        {
            if (!_sunTaken || _sun == null) return;
            var b = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Builder : null;
            var star = b != null ? b.StarLight : null;
            // StarLight points from Sol to the ship (same frame as the visible star and the aligned close-up).
            if (star != null) _sun.transform.rotation = star.transform.rotation;
        }

        void RestoreSurfaceEnvironment()
        {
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
            if (_ambSwapped)
            {
                RenderSettings.ambientMode = _ambModeBefore;
                RenderSettings.ambientLight = _ambBefore;
                _ambSwapped = false;
            }
            if (_skySwapped)
            {
                if (_skyBefore != null) RenderSettings.skybox = _skyBefore;
                _skySwapped = false;
                _skyBefore = null;
            }
            DynamicGI.UpdateEnvironment();
        }

        public void Leave(bool silent = false, bool teleport = true)
        {
            Persist();
            RestoreSurfaceEnvironment();
            DMI.Xenoarch.Rendering.XenoarchProbeRig.DetachSurface();
            if (_beacon != null) Destroy(_beacon);
            if (_hullBlocker != null) Destroy(_hullBlocker);
            if (_local != null)
            {
                _local.RemoveAnchor(PlanetaryLocalCollider.PlayerAnchor);
                _local.RemoveAnchor("exit");
                _local.CollisionLayer = -1;
            }
            RestoreLayers();
            RestoreAlignment();
            var fpc = Player();
            if (teleport && fpc != null) fpc.Teleport(_returnPos, _returnRot);
            if (fpc != null && _haveFpcGravity) fpc.gravity = _fpcGravityBefore;
            _haveFpcGravity = false;
            if (_viewCam != null) _viewCam.farClipPlane = _farClipBefore;
            _viewCam = null;
            if (_haveGravity) Physics.gravity = _gravityBefore;
            _haveGravity = false;
            PlanetaryPerfTelemetry.SetPhase("landed");
            Active = null;
            if (!silent) Toast.Show(ShuttleFlight.Active ? "Back in the shuttle. Press Space to take off when you're ready." : "Back aboard. Press R to take the helm, then Space to take off when you're ready.", 5f);
            if (gameObject != null) Destroy(gameObject);
        }

        void Persist()
        {
            try { TonysMoonDiggerHook.Persist?.Invoke(); }
            catch (System.Exception e) { Debug.LogWarning("[Xenoarch] Tony's Moon: PersistAll failed: " + e.Message); }
        }

        void OnDestroy()
        {
            if (Active == this) Active = null;
            if (_haveGravity) Physics.gravity = _gravityBefore;
            _haveGravity = false;
            if (_viewCam != null) { _viewCam.farClipPlane = _farClipBefore; _viewCam = null; }
            if (_sunTaken || _ambSwapped || _skySwapped) RestoreSurfaceEnvironment();
        }
    }

    /// <summary>Hold-to-use beacon next to the airlock exit that returns the player to the ship interior.</summary>
    public sealed class TonysMoonReturnInteractable : MonoBehaviour, IInteractable
    {
        TonysMoonVisit _visit;
        public void Init(TonysMoonVisit visit) => _visit = visit;
        public float GetPriority(in InteractionContext c) => _visit != null && !_visit.JustEntered && !DMI.Xenoarch.Vehicles.RoverShuttleRefuel.Busy ? 1f : -1f;
        public string GetPrompt(in InteractionContext c) => ShuttleFlight.Active ? "Board shuttle" : "Return to Ship";
        public float GetHoldDuration(in InteractionContext c) => ShuttleFlight.Active ? 0f : 0.5f;   // shuttle: tap E
        public Transform InteractionTransform => transform;
        public bool TryInteract(in InteractionContext c)
        {
            bool shuttle = ShuttleFlight.Active;
            _visit?.Leave(silent: false);
            if (shuttle) ShuttleFlight.BoardFromSurface();   // sit at the helm again and take the controls
            return true;
        }
    }
}
