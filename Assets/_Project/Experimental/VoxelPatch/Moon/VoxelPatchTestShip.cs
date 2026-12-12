using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.UI;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// Test moon landed ship (10 Dec 2026, Anthony: "spawn the ship on the planet as if landed ... walk off and use everything onboard,
    /// it just can't take off"; "save it as a separate prefab"). Test mode only (saves suppressed), Editor only (the prefab is loaded
    /// through the AssetDatabase, like the TEST: MOON DIG button).
    /// <para>Prefab: <see cref="PrefabPath"/>, a full copy of Mark_1_StandMode.prefab (the walk-in ship of Ship_Starter) with the flight /
    /// travel components disabled. The original prefab and Ship_Starter are never touched.</para>
    /// <para>Reuses the game's own runtime systems: <see cref="ShipConsoleBootstrap"/>'s hookup (Engineering Hub on P_Holo_Table_02 with
    /// Refining / Crafting / Research / Upgrades / Storage tabs, comms, bridge stations, lift; called through reflection because it is private
    /// and normally runs on scene load) and <see cref="ShipBoardingRamp.Install"/> / <see cref="ShipRampHinge"/> for the ramp. The ramp's game
    /// console only works while touched down through the real landing, so its E action is replaced by a test toggle on the same hinge.</para>
    /// <para>Aboard (same rule as TonysMoonLandedFrame: inside the hull footprint, above the touchdown point and clear of the terrain, 0.35 s
    /// hold): ship gravity 9.81 m/s², and ship-workshop recipes count as aboard (CraftingService.AboardShip). Off the deck: moon gravity.</para>
    /// <para>Takeoff is blocked: CockpitHelm, NavigationTerminal, ShipFtlSequence, SceneTravelInteractable and ShipAirlockInteractable are
    /// removed from the instance before it wakes; their objects answer E with "Flight locked (test moon)". PlayerSpawnPoints are removed.</para>
    /// </summary>
    public sealed class VoxelPatchTestShip : MonoBehaviour
    {
        public const string PrefabPath = "Assets/_Project/Experimental/VoxelPatch/Moon/Prefabs/Ship_Landed_Test.prefab";
        const float RampClearMeters = 10f;   // hull edge to the player: ramp length plus room to walk

        static bool _tried;
        public static VoxelPatchTestShip Instance { get; private set; }
        /// <summary>The player is aboard the landed test ship.</summary>
        public static bool Aboard => Instance != null && Instance._aboard;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _tried = false; Instance = null; }

        VoxelPatchMoonSite _site;
        Transform _ship;
        Bounds _hull;
        Vector3 _contact, _up;
        FirstPersonController _fpc;
        CharacterController _cc;
        bool _aboard, _placed;
        float _nextFlip;
        DMI.Xenoarch.Crafting.CraftingService _craftHooked;

        public static void TrySpawn(VoxelPatchMoonSite site)
        {
            if (_tried) return;
            _tried = true;
            if (!XenoarchRuntime.SuppressSaves || site == null) return;
            var go = new GameObject("[VoxelPatch] Test landed ship");
            var c = go.AddComponent<VoxelPatchTestShip>();
            c._site = site;
        }

        IEnumerator Start()
        {
            Instance = this;
            yield return null;
            GameObject prefab = null;
#if UNITY_EDITOR
            prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
#endif
            var rig = PlayerRigLocator.Find();
            if (prefab == null || rig == null || rig.Root == null)
            {
                Debug.LogWarning($"[VoxelPatch TestShip] not spawned ({(prefab == null ? "prefab missing (Editor only): " + PrefabPath : "no player")}); vendor goes beside the player instead.");
                VoxelPatchTestVendor.TrySpawn();
                yield break;
            }
            var player = rig.Root;
            _up = _site.transform.up;
            Vector3 fwd = Vector3.ProjectOnPlane(player.forward, _up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(_site.transform.forward, _up);
            fwd.Normalize();

            // 1. Instantiate under an inactive holder so the flight components can be removed before anything on the ship wakes.
            var holder = new GameObject("[VoxelPatch] ship holder");
            holder.SetActive(false);
            var ship = Instantiate(prefab, holder.transform);
            ship.name = ShipRampGeometry.ShipName;   // the game's lookups (ramp, Engineering Hub) find the walk-in ship by this name
            int stripped = Strip(ship);

            // 2. Wake it upright far above the site, measure it there (hull, plate side, gear feet), then set it down.
            ship.transform.SetParent(null, false);
            Destroy(holder);
            _ship = ship.transform;
            _ship.SetPositionAndRotation(player.position + _up * 500f, Quaternion.LookRotation(Vector3.ProjectOnPlane(_site.transform.forward, _up).normalized, _up));
            Physics.SyncTransforms();
            var hull0 = ShipRampGeometry.HullBounds(_ship);
            var plate = FindChild(_ship, ShipRampGeometry.PlateName);
            Vector3 a = plate != null ? _ship.InverseTransformPoint(plate.position) : Vector3.left;
            a.y = 0f; if (a.sqrMagnitude < 1e-4f) a = Vector3.left; a.Normalize();   // ship-local direction of the ramp
            float reach = 0f;   // hull extent along the ramp direction from the ship origin
            var lc = _ship.InverseTransformPoint(hull0.center); var ext = hull0.extents;
            for (int i = 0; i < 8; i++)
            {
                var corner = lc + new Vector3((i & 1) == 0 ? -ext.x : ext.x, 0f, (i & 2) == 0 ? -ext.z : ext.z);
                reach = Mathf.Max(reach, Vector3.Dot(corner, a));
            }
            if (!ShipRampGeometry.TryFeet(_ship, out var feet0)) feet0 = new Vector3(hull0.center.x, hull0.min.y, hull0.center.z);
            Vector3 contactLocal = _ship.InverseTransformPoint(feet0);

            // Ramp side faces the player: ship forward = (direction to the player) turned back by the ramp's angle from ship forward.
            float theta = Mathf.Atan2(a.x, a.z) * Mathf.Rad2Deg;
            Vector3 toPlayer = -fwd;
            var rot = Quaternion.LookRotation(Quaternion.AngleAxis(-theta, _up) * toPlayer, _up);
            Vector3 centre = player.position + fwd * (reach + RampClearMeters);
            Vector3 g0 = Ground(centre);
            _ship.SetPositionAndRotation(g0 - rot * contactLocal, rot);
            Physics.SyncTransforms();
            // Uneven ground: lift so no landing foot is buried.
            var feet = new List<Vector3>();
            float lift = 0f;
            if (ShipRampGeometry.GearFeet(_ship, feet) > 0)
                foreach (var f in feet) lift = Mathf.Max(lift, Vector3.Dot(Ground(f) - f, _up));
            if (lift > 0f) { _ship.position += _up * lift; Physics.SyncTransforms(); }
            if (!ShipRampGeometry.TryFeet(_ship, out _contact)) _contact = g0;
            _hull = ShipRampGeometry.HullBounds(_ship);
            _placed = true;
            yield return null;

            // 3. The game's own ship hookups (normally run on Ship_Starter's scene load).
            var boot = FindAnyObjectByType<ShipConsoleBootstrap>();
            var hook = typeof(ShipConsoleBootstrap).GetMethod("Hookup", BindingFlags.Instance | BindingFlags.NonPublic);
            if (boot != null && hook != null) hook.Invoke(boot, null);
            else Debug.LogWarning("[VoxelPatch TestShip] ShipConsoleBootstrap.Hookup not found; ship consoles / Engineering Hub not hooked.");
            ShipBoardingRamp.Install();
            var hinge = ShipRampHinge.Instance;
            foreach (var r in _ship.GetComponentsInChildren<ShipBoardingRamp>(true))
            {
                var host = r.gameObject;
                DestroyImmediate(r);
                if (host.GetComponent<VoxelPatchTestRampToggle>() == null) host.AddComponent<VoxelPatchTestRampToggle>().hinge = hinge;
            }
            InteractableColliderBootstrap.FixAll();
            if (hinge != null) { hinge.Retarget(); hinge.SetOpen(true); }

            // 4. Vendor on the ground beside the ramp foot, facing the ramp.
            Vector3 rampDir = rot * a;
            Vector3 edge = _ship.position + rampDir * reach;
            Vector3 side = Vector3.Cross(_up, rampDir).normalized;
            Vector3 vendorAt = Ground(edge + rampDir * (RampClearMeters - 2f) + side * 4f);
            if (VoxelPatchTestVendor.SpawnAt(vendorAt, edge + rampDir * 3f, _up) == null) { }

            // 5. Rover + flyable shuttle parked beside the ship; test moon counts as a seamless surface (VoxelPatchTestVehicles).
            VoxelPatchTestVehicles.Setup(_site, _ship, rampDir, side, reach);

            Debug.Log($"[VoxelPatch TestShip] landed '{PrefabPath}' at {_ship.position} (ramp toward the player, {reach + RampClearMeters:0.0} m out; lift {lift:0.00} m); removed {stripped} flight/travel components; ramp {(hinge != null ? "lowering" : "NOT installed")}.");
            Toast.Show("Test moon: ship landed nearby (ramp down). Takeoff is locked in test mode.", 6f);
        }

        void Update()
        {
            if (!_placed || _ship == null) return;
            var s = XenoarchRuntime.Session;
            if (s?.Crafting != null && s.Crafting != _craftHooked)
            {
                _craftHooked = s.Crafting;
                var orig = s.Crafting.AboardShip;
                s.Crafting.AboardShip = () => _aboard || (orig != null && orig());
            }
            UpdateAboard();
        }

        void UpdateAboard()
        {
            if (_fpc == null) { _fpc = FindAnyObjectByType<FirstPersonController>(); _cc = _fpc != null ? _fpc.GetComponent<CharacterController>() : null; }
            if (_fpc == null) return;
            var p = _fpc.transform.position;
            float feetY = _cc != null ? _cc.bounds.min.y : p.y;
            bool insideXZ = p.x >= _hull.min.x && p.x <= _hull.max.x && p.z >= _hull.min.z && p.z <= _hull.max.z;
            bool aboard = _fpc.Seated;
            if (!aboard && insideXZ && feetY >= _contact.y + 0.4f && p.y <= _hull.max.y + 1f)
            {
                float gap = Vector3.Dot(new Vector3(p.x, feetY, p.z) - Ground(p), _up);
                aboard = gap > (_aboard ? 0.5f : 1.0f);
            }
            if (aboard == _aboard || Time.unscaledTime < _nextFlip) return;
            _nextFlip = Time.unscaledTime + 0.35f;
            _aboard = aboard;
            if (_site == null || !_site.moonGravity) return;
            float g = aboard ? 9.81f : Mathf.Max(0.4f, TonysMoonIds.GravityG * 9.81f);
            _fpc.gravity = g;
            Physics.gravity = -_up * g;
        }

        void OnDestroy() { if (Instance == this) Instance = null; }

        /// <summary>Authoritative moon surface under a world point (the game's height function); raycast fallback.</summary>
        Vector3 Ground(Vector3 p)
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
            if (_site != null && _site.GroundBelow(p + _up * 50f, -_up, 200f, out var g)) return g;
            return p;
        }

        static readonly string[] FlightTypes = { "CockpitHelm", "NavigationTerminal", "ShipFtlSequence", "SceneTravelInteractable", "ShipAirlockInteractable", "PlayerSpawnPoint" };

        static int Strip(GameObject ship)
        {
            int n = 0;
            var lockHosts = new HashSet<GameObject>();
            foreach (var mb in ship.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                string t = mb.GetType().Name;
                if (System.Array.IndexOf(FlightTypes, t) < 0) continue;
                if (mb is IInteractable) lockHosts.Add(mb.gameObject);
                DestroyImmediate(mb);
                n++;
            }
            foreach (var go in lockHosts)
                if (go != null && go.GetComponent<IInteractable>() == null) go.AddComponent<VoxelPatchFlightLocked>();
            return n;
        }

        static Transform FindChild(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name) return t;
            return null;
        }
    }

    /// <summary>Test moon: stands in for the removed helm / navigation / travel devices on the landed test ship.</summary>
    public sealed class VoxelPatchFlightLocked : MonoBehaviour, IInteractable
    {
        public Transform InteractionTransform => transform;
        public float GetPriority(in InteractionContext c) => 0.5f;
        public string GetPrompt(in InteractionContext c) => "Flight locked (test moon)";
        public float GetHoldDuration(in InteractionContext c) => 0f;
        public bool TryInteract(in InteractionContext c) { Toast.Show("Takeoff and travel are locked on the test moon.", 3f); return true; }
    }

    /// <summary>Test moon: E on the ramp console / plate raises or lowers the landed test ship's ramp (the game's hinge).</summary>
    public sealed class VoxelPatchTestRampToggle : MonoBehaviour, IInteractable
    {
        public ShipRampHinge hinge;
        public Transform InteractionTransform => transform;
        public float GetPriority(in InteractionContext c) => hinge != null ? 1f : -1f;
        public string GetPrompt(in InteractionContext c)
        {
            if (hinge == null) return "Ramp";
            if (hinge.Moving) return hinge.Opening ? "Ramp lowering…" : "Ramp raising…";
            return hinge.IsOpen ? "Raise Ramp" : "Lower Ramp";
        }
        public float GetHoldDuration(in InteractionContext c) => 0f;
        public bool TryInteract(in InteractionContext c)
        {
            if (hinge == null || hinge.Moving) return false;
            if (!hinge.IsOpen) hinge.Retarget();
            hinge.SetOpen(!hinge.IsOpen);
            return true;
        }
    }
}