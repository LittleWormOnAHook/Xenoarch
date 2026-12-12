using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.UI;
using DMI.Xenoarch.Vehicles;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// Test moon vehicles (11 Dec 2026, Anthony: "unlocked rover on the moon and the shuttle ... set it next to it").
    /// The test moon is the game's close-up moon built by VoxelPatchMoonSite, but the game's "on a seamless surface" answer
    /// (SeamlessSurface) only turns on through the real Tony's Moon landing, so the inventory's rover Deploy / Emergency Rover Call
    /// said "Only on a planet or moon surface" and Emergency Shuttle Call had no surface to land on. This registers the test moon as a
    /// seamless surface (the same provider interface Tony's Moon uses), so the game's own rover deploy, rover rolling ground patch /
    /// ground guard, planet-up gravity and the seamless emergency shuttle call work unchanged. It also unlocks the Emergency Rover /
    /// Shuttle calls that the test loadout resets to level 0, parks the rover and a flyable shuttle beside the landed test ship, and
    /// makes E on the bay shuttle say "parked outside" instead of the orbit-only launch. Test mode only (SuppressSaves); runtime only.
    /// </summary>
    public sealed class VoxelPatchTestVehicles : MonoBehaviour
    {
        public static VoxelPatchTestVehicles Instance { get; private set; }
        static SurfaceProvider _provider;

        VoxelPatchMoonSite _site;
        Transform _ship;
        Vector3 _rampDir, _side;
        float _reach;
        bool _setup;
        float _nextUnlock;

        /// <summary>Called by VoxelPatchTestShip once the landed test ship is in place.</summary>
        public static void Setup(VoxelPatchMoonSite site, Transform ship, Vector3 rampDir, Vector3 side, float reach)
        {
            if (Instance != null || site == null || !XenoarchRuntime.SuppressSaves) return;
            var go = new GameObject("[VoxelPatch] Test moon vehicles");
            var v = go.AddComponent<VoxelPatchTestVehicles>();   // Awake runs here, before _site is set
            v._site = site;
            if (_provider != null) _provider.site = site;   // bind after _site is assigned (Awake saw null)
            v._ship = ship; v._rampDir = rampDir.normalized; v._side = side.normalized; v._reach = reach;
        }

        void Awake()
        {
            Instance = this;
            if (_provider == null) _provider = new SurfaceProvider();
            _provider.site = _site;
            SeamlessSurface.Register(_provider);
        }

        void OnDestroy()
        {
            if (_provider != null) { _provider.site = null; SeamlessSurface.Unregister(_provider); }
            if (Instance == this) Instance = null;
        }

        System.Collections.IEnumerator Start()
        {
            yield return null;
            Unlock();
            try { VoxelPatchMoonLidarSubsurface.Create(_site, _ship, _rampDir, _side, _reach); } catch (System.Exception e) { Debug.LogException(e); }   // LiDAR 6 test provider
            if (_ship != null)
            {
                try { SpawnRover(); } catch (System.Exception e) { Debug.LogException(e); }
                try { SpawnShuttle(); } catch (System.Exception e) { Debug.LogException(e); }
                HookBayShuttle();
            }
            _setup = true;
            Toast.Show("Test moon: rover and shuttle are parked beside the ship. Rover: E at the rear door. Shuttle: E to pilot.", 8f);
        }

        void Update()
        {
            if (_provider != null && _provider.site != _site) _provider.site = _site;   // keep the surface provider bound to this site
            if (!_setup || Time.unscaledTime < _nextUnlock) return;
            _nextUnlock = Time.unscaledTime + 1f;
            Unlock();
        }

        /// <summary>The test loadout resets emergencyShuttleLevel / emergencyRoverLevel to 0 (upgrades start at 0); keep both calls usable here.</summary>
        static void Unlock()
        {
            var ship = XenoarchRuntime.Session?.Exploration?.Ship;
            if (ship == null) return;
            if (ship.emergencyRoverLevel <= 0) ship.emergencyRoverLevel = 1;
            if (ship.emergencyShuttleLevel <= 0) ship.emergencyShuttleLevel = 1;
        }

        // ---------------------------------------------------------------- placement

        internal Vector3 Up(Vector3 p)
        {
            if (_site == null || _site.Landscape == null) return Vector3.up;
            Vector3 d = p - _site.MoonCentreWorld;
            return d.sqrMagnitude > 1f ? d.normalized : _site.transform.up;
        }

        internal Vector3 Ground(Vector3 p)
        {
            var land = _site != null ? _site.Landscape : null;
            var h = _site != null ? _site.Heights : null;
            if (land != null && h != null && h.IsReady)
            {
                var lt = land.transform;
                Vector3 d = lt.InverseTransformPoint(p).normalized;
                double r = h.SampleSurfaceRadius(new double3(d.x, d.y, d.z));
                if (r > 0.0) return lt.TransformPoint(d * (float)r);
            }
            if (_site != null && _site.GroundBelow(p + Up(p) * 50f, -Up(p), 200f, out var g)) return g;
            return p;
        }

        internal void EnsureGround(Vector3 p, object key)
        {
            var local = _site != null ? _site.LocalCollider : null;
            if (local == null || !local.Ready) return;
            local.EnsureGroundNow(p, key);
            Physics.SyncTransforms();
        }

        Vector3 SpotBesideShip(float outMeters, float sideMeters)
        {
            Vector3 edge = _ship.position + _rampDir * _reach;
            return Ground(edge + _rampDir * outMeters + _side * sideMeters);
        }

        const System.Reflection.BindingFlags Priv = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

        static void SetSpawningDeployed(bool v)
        {
            typeof(RoverVehicle).GetField("SpawningDeployed", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.SetValue(null, v);
        }

        void SpawnRover()
        {
            var dir = RoverDirector.Instance;
            if (dir == null) { Debug.LogWarning("[VoxelPatch Vehicles] no RoverDirector."); return; }
            if (dir.Current != null) return;
            var item = dir.OwnedRover();
            if (item == null || item.vehiclePrefab == null) { Debug.LogWarning("[VoxelPatch Vehicles] no Grasshopper rover in the backpack / crates."); return; }
            var t = typeof(RoverDirector);
            var fRover = t.GetField("_rover", Priv); var fItem = t.GetField("_itemId", Priv); var fSeam = t.GetField("_seamless", Priv);
            if (fRover == null || fItem == null || fSeam == null) { Debug.LogWarning("[VoxelPatch Vehicles] RoverDirector fields changed; deploy the rover from the inventory instead."); return; }

            Vector3 spot = SpotBesideShip(12f, -16f);
            Vector3 up = Up(spot);
            EnsureGround(spot, RoverDirector.RoverAnchorKey);

            var holder = new GameObject("[VoxelPatch] rover holder");
            holder.SetActive(false);
            GameObject go;
            SetSpawningDeployed(true);   // only a rover spawned this way is live (entry, driving); internal, so set by reflection
            go = Instantiate(item.vehiclePrefab, holder.transform);   // inactive holder: Awake runs on activation below
            go.name = item.vehiclePrefab.name.Trim() + " (deployed)";
            var rover = go.GetComponent<RoverVehicle>();
            if (rover == null)
            {
                rover = go.AddComponent<RoverVehicle>();
            }
            try { go.transform.SetParent(null, true); }   // activates it: Awake sees SpawningDeployed
            finally { SetSpawningDeployed(false); }
            Destroy(holder);
            SceneManager.MoveGameObjectToScene(go, gameObject.scene);
            // Rear door toward the ship.
            Vector3 face = Vector3.ProjectOnPlane(_side, up).normalized;
            if (face.sqrMagnitude < 0.5f) face = Vector3.ProjectOnPlane(_rampDir, up).normalized;
            go.transform.SetPositionAndRotation(spot + up * 1.5f, Quaternion.LookRotation(face, up));
            Physics.SyncTransforms();
            SettleByBounds(go.transform, spot, up, 0.1f);

            fRover.SetValue(dir, rover); fItem.SetValue(dir, item.Id); fSeam.SetValue(dir, true);
            SeamlessSurface.Track(RoverDirector.RoverAnchorKey, go.transform);
            EnsureGround(go.transform.position, RoverDirector.RoverAnchorKey);
            rover.SeamlessGroundGuard(true);
            Debug.Log("[VoxelPatch Vehicles] rover parked beside the ship at " + go.transform.position.ToString("F1"));
        }

        void SpawnShuttle()
        {
            var def = XenoarchRuntime.Session?.Config?.starterShip;
            if (def == null || def.shuttlePrefab == null) { Debug.LogWarning("[VoxelPatch Vehicles] ShipDefinition.shuttlePrefab not set; no test shuttle."); return; }
            Vector3 spot = SpotBesideShip(14f, 22f);
            Vector3 up = Up(spot);
            EnsureGround(spot, VoxelPatchTestShuttle.AnchorKey);

            var holder = new GameObject("[VoxelPatch] Test shuttle");
            SceneManager.MoveGameObjectToScene(holder, gameObject.scene);
            holder.SetActive(false);
            var inst = Instantiate(def.shuttlePrefab, holder.transform, false);
            inst.name = def.shuttlePrefab.name;
            if (inst.transform.localPosition.magnitude >= 50f) { inst.transform.localPosition = Vector3.zero; inst.transform.localRotation = Quaternion.identity; }   // vendor scene pose
            foreach (var bay in holder.GetComponentsInChildren<ShuttleBayShuttle>(true)) DestroyImmediate(bay);
            foreach (var mc in inst.GetComponentsInChildren<MeshCollider>(true)) if (mc.convex) mc.convex = false;
            foreach (var rb in inst.GetComponentsInChildren<Rigidbody>(true)) { rb.isKinematic = true; rb.useGravity = false; }
            if (def.shuttleScale > 0.01f) inst.transform.localScale = Vector3.one * def.shuttleScale;
            if (def.shuttleGearNames != null)
                foreach (var gn in def.shuttleGearNames)
                    foreach (var gt in inst.GetComponentsInChildren<Transform>(true))
                        if (gt.name == gn) gt.gameObject.SetActive(true);
            holder.SetActive(true);

            // Nose (Mark_2 authored nose is -Z) pointing away from the ship along the ramp direction.
            Vector3 nose = Vector3.ProjectOnPlane(_rampDir, up).normalized;
            holder.transform.SetPositionAndRotation(spot + up * 3f, Quaternion.LookRotation(-nose, up));
            Physics.SyncTransforms();
            SettleByBounds(holder.transform, spot, up, 0.05f);
            var fly = holder.AddComponent<VoxelPatchTestShuttle>();
            fly.owner = this;
            fly.Landed = true;
            Debug.Log("[VoxelPatch Vehicles] shuttle parked beside the ship at " + holder.transform.position.ToString("F1"));
        }

        /// <summary>Moves t along up so its lowest solid renderer bound rests gap metres above the ground point.</summary>
        internal static void SettleByBounds(Transform t, Vector3 ground, Vector3 up, float gap)
        {
            float low = LowestAlong(t, ground, up);
            if (low == float.MaxValue) return;
            t.position += up * (gap - low);
            Physics.SyncTransforms();
        }

        internal static float LowestAlong(Transform t, Vector3 origin, Vector3 up)
        {
            float low = float.MaxValue;
            foreach (var r in t.GetComponentsInChildren<Renderer>(false))
            {
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                var b = r.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    low = Mathf.Min(low, Vector3.Dot(c - origin, up));
                }
            }
            return low;
        }

        void HookBayShuttle()
        {
            foreach (var bay in _ship.GetComponentsInChildren<ShuttleBayShuttle>(true))
            {
                var host = bay.gameObject;
                DestroyImmediate(bay);
                if (host.GetComponent<VoxelPatchBayShuttleNote>() == null) host.AddComponent<VoxelPatchBayShuttleNote>();
            }
        }

        /// <summary>The test moon as a seamless surface for the game's rover / shuttle-call code.</summary>
        sealed class SurfaceProvider : SeamlessSurface.IProvider
        {
            public VoxelPatchMoonSite site;
            CelestialBodyDefinition _body;
            public bool Landed => site != null && site.GroundConfirmed;
            public bool GroundReady => Landed && site.LocalCollider != null && site.LocalCollider.Ready;
            public bool PlayerOutside => true;   // the test ship never flies: everyone on the test moon is on the surface
            public Vector3 UpWorld => site != null ? site.transform.up : Vector3.up;
            public PlanetaryLocalCollider Collider => site != null ? site.LocalCollider : null;
            public CelestialBodyDefinition Body
            {
                get
                {
                    if (_body == null) _body = XenoarchRuntime.Session?.Exploration?.Galaxy?.FindBody(TonysMoonIds.BodyId);
                    return _body;
                }
            }
        }
    }

    /// <summary>Test moon: the bay shuttle stays in the landed ship's bay; the flyable test shuttle is parked outside.</summary>
    public sealed class VoxelPatchBayShuttleNote : MonoBehaviour, IInteractable
    {
        public Transform InteractionTransform => transform;
        public float GetPriority(in InteractionContext c) => 0.5f;
        public string GetPrompt(in InteractionContext c) => "Bay shuttle (fly the shuttle parked outside)";
        public float GetHoldDuration(in InteractionContext c) => 0f;
        public bool TryInteract(in InteractionContext c) { Toast.Show("The bay shuttle only launches from orbit. The flyable shuttle is parked outside the ship.", 4f); return true; }
    }

    /// <summary>
    /// Test moon flyable shuttle. The game's flyable shuttle (ShuttleFlight) flies in the space view, which only exists while aboard
    /// Ship_Starter, so it cannot run in the test moon scene. This flies the same Mark_2 model over the test moon with the same keys:
    /// E pilots; W/S forward / back, A/D turn, Q/E strafe, Space up, Ctrl down, Shift boost, mouse steers.
    /// Landing: hold Ctrl down to within AutoLandMeters of the ground and it settles on its gear. Landed: Space takes off, F steps out.
    /// </summary>
    public sealed class VoxelPatchTestShuttle : MonoBehaviour, IInteractable
    {
        public const float AutoLandMeters = 8f;
        public const string AnchorKey = "test-shuttle";
        public VoxelPatchTestVehicles owner;

        public bool Landed { get; set; }
        bool _piloting;
        FirstPersonController _player;
        Transform _playerParent;
        Vector3 _exitPos; Quaternion _exitRot;
        Vector3 _vel;
        float _yawRate;
        float _bottomOffset;
        Camera _cam; Transform _camParent; Vector3 _camLocalPos; Quaternion _camLocalRot;

        public Transform InteractionTransform => transform;
        public float GetPriority(in InteractionContext c) => _piloting || !Landed ? -1f : 1f;
        public string GetPrompt(in InteractionContext c) => "Pilot shuttle";
        public float GetHoldDuration(in InteractionContext c) => 0f;

        public bool TryInteract(in InteractionContext c)
        {
            if (_piloting || !Landed) return false;
            var p = PlayerRigLocator.Find() as FirstPersonController;
            if (p == null || p.Seated) return false;
            Board(p);
            return true;
        }

        Vector3 Up => owner != null ? owner.Up(transform.position) : Vector3.up;
        /// <summary>Mark_2 authored nose is -Z.</summary>
        Vector3 Nose => -transform.forward;

        float Clearance(Vector3 up)
        {
            Vector3 ground = owner != null ? owner.Ground(transform.position) : transform.position;
            return Vector3.Dot(transform.position - ground, up) - _bottomOffset;
        }

        void Board(FirstPersonController p)
        {
            _player = p;
            Vector3 up = Up;
            float low = VoxelPatchTestVehicles.LowestAlong(transform, transform.position, up);
            _bottomOffset = low == float.MaxValue ? 0f : -low;
            _playerParent = p.transform.parent;
            _exitPos = p.transform.position; _exitRot = p.transform.rotation;
            p.BeginSeat(_exitPos);
            Transform chair = null;
            foreach (var t in GetComponentsInChildren<Transform>(true))
            {
                if (t.name == "P_Chair_04") { chair = t; break; }
                if (chair == null && t.name == "P_Chair_05") chair = t;
            }
            Vector3 seat = chair != null ? chair.position : transform.position + up * 1.5f;
            p.transform.SetParent(transform, true);
            Vector3 nose = Vector3.ProjectOnPlane(Nose, up).normalized;
            p.transform.SetPositionAndRotation(seat - up * 0.45f, Quaternion.LookRotation(nose, up));
            _piloting = true;
            _vel = Vector3.zero;
            Toast.Show("Shuttle: W/S forward/back, A/D turn, Q/E strafe, Space up, Ctrl down, Shift boost. Hold Ctrl down to ~8 m to land. Landed: Space take off, F step out.", 8f);
        }

        void StepOut()
        {
            if (_player == null) return;
            RestoreCamera();
            var p = _player;
            p.transform.SetParent(_playerParent, true);
            Vector3 up = Up;
            Vector3 side = Vector3.Cross(up, Vector3.ProjectOnPlane(Nose, up).normalized).normalized;
            Vector3 spot = transform.position + side * 9f;
            if (owner != null) { owner.EnsureGround(spot, AnchorKey); spot = owner.Ground(spot); }
            p.EndSeat();
            p.Teleport(spot + up * 0.3f, Quaternion.LookRotation(-side, up));
            _player = null;
            _piloting = false;
        }

        void Update()
        {
            if (!_piloting || _player == null) return;
            var kb = Keyboard.current;
            if (kb == null) return;
            if (UIState.BlocksGameplay || UIState.ConsoleCursor) { _vel = Vector3.zero; return; }
            float dt = Time.deltaTime;
            Vector3 up = Up;

            if (Landed)
            {
                RestoreCamera();
                if (kb.fKey.wasPressedThisFrame) { StepOut(); return; }
                if (kb.spaceKey.wasPressedThisFrame)
                {
                    Landed = false;
                    _vel = up * 5f;
                    Toast.Show("Shuttle: lifting off.", 2f);
                }
                return;
            }

            var mouse = Mouse.current;
            float yawIn = 0f;
            if (mouse != null) yawIn += mouse.delta.ReadValue().x * 0.08f;
            if (kb.aKey.isPressed) yawIn -= 55f * dt;
            if (kb.dKey.isPressed) yawIn += 55f * dt;
            _yawRate = yawIn;

            float fwd = (kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f);
            float strafe = (kb.eKey.isPressed ? 1f : 0f) - (kb.qKey.isPressed ? 1f : 0f);
            bool boost = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
            bool down = kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed;
            float climb = (kb.spaceKey.isPressed ? 1f : 0f) - (down ? 1f : 0f);
            float maxSpeed = boost ? 60f : 28f;

            Vector3 nose = Vector3.ProjectOnPlane(Nose, up).normalized;
            nose = Quaternion.AngleAxis(_yawRate, up) * nose;
            transform.rotation = Quaternion.LookRotation(-nose, up);

            Vector3 right = Vector3.Cross(up, nose);   // right-handed: nose x up = right? check: up=+Y, nose=+Z => Y x Z = X. Cross(up, nose) = right.
            Vector3 wish = nose * fwd * maxSpeed + right * strafe * maxSpeed * 0.5f + up * climb * (boost ? 20f : 10f);
            float clear = Clearance(up);
            bool landing = down && clear <= AutoLandMeters;
            if (landing) wish = Vector3.ProjectOnPlane(wish, up) * 0.3f - up * 3f;
            _vel = Vector3.Lerp(_vel, wish, 1f - Mathf.Exp(-dt * 2.2f));

            Vector3 next = transform.position + _vel * dt;
            if (owner != null) owner.EnsureGround(next, AnchorKey);
            transform.position = next;
            up = Up;
            clear = Clearance(up);
            const float ceiling = 1500f;
            if (clear > ceiling) { transform.position -= up * (clear - ceiling); _vel -= up * Mathf.Max(0f, Vector3.Dot(_vel, up)); }
            if (clear < 1.5f && !landing && !down)
            {
                // Keep a low hover from scraping unless the pilot is coming down to land.
                transform.position += up * (1.5f - clear);
                float vy = Vector3.Dot(_vel, up);
                if (vy < 0f) _vel -= up * vy;
                clear = 1.5f;
            }
            if (clear <= 0.1f || (landing && clear <= 0.4f))
            {
                transform.position += up * (0.05f - clear);
                _vel = Vector3.zero;
                Landed = true;
                nose = Vector3.ProjectOnPlane(Nose, up).normalized;
                transform.rotation = Quaternion.LookRotation(-nose, up);
                RestoreCamera();
                Toast.Show("Shuttle landed. Space: take off. F: step out.", 4f);
            }
        }

        void LateUpdate()
        {
            if (_piloting && !Landed) UpdateCamera();
        }

        void UpdateCamera()
        {
            if (_player == null) return;
            var cam = _player.ViewCamera;
            if (cam == null) return;
            if (_cam == null)
            {
                _cam = cam; _camParent = cam.transform.parent; _camLocalPos = cam.transform.localPosition; _camLocalRot = cam.transform.localRotation;
                cam.transform.SetParent(null, true);
            }
            Vector3 up = Up;
            Vector3 nose = Vector3.ProjectOnPlane(Nose, up).normalized;
            Vector3 focus = transform.position + up * (_bottomOffset + 3f);
            Vector3 pos = focus - nose * 26f + up * 8f;
            if (owner != null)
            {
                Vector3 g = owner.Ground(pos);
                float gap = Vector3.Dot(pos - g, up);
                if (gap < 2f) pos += up * (2f - gap);
            }
            cam.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(focus - pos, up));
        }

        void RestoreCamera()
        {
            if (_cam == null) return;
            _cam.transform.SetParent(_camParent, false);
            _cam.transform.localPosition = _camLocalPos;
            _cam.transform.localRotation = _camLocalRot;
            _cam = null;
        }

        void OnDestroy() { RestoreCamera(); }
    }
}
