using DMI.Xenoarch.Core;
using DMI.Xenoarch.Economy;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Inventory;
using DMI.Xenoarch.Items;
using DMI.Xenoarch.Materials;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Save;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Vehicles
{
    /// <summary>
    /// t187u: deploys / recalls the rover from the inventory. Planet and moon surfaces only (never the ship, hub or a
    /// station). One rover at a time; it lives in the surface scene and goes away with it. The item stays in the
    /// inventory; if it leaves the inventory and the ship crates (sold, dropped) the rover is recalled.
    /// t206u: owns the persistent rover fuel tank (safe default: full) and refuel helpers shared by the rover menu,
    /// the ship refuelling vendor and the refiner.
    /// Lives on the XenoarchRuntime object.
    /// </summary>
    public sealed class RoverDirector : MonoBehaviour
    {
        public static RoverDirector Instance { get; private set; }

        public const string SaveKey = "rover";
        public const float DefaultTank = 50f;
        public float FuelCapacity
        {
            get
            {
                var p = RoverPhysicsProfile.LoadOrDefault();
                int lvl = 0;
                var session = XenoarchRuntime.Session;
                if (session != null) lvl = session.UpgradeLevel(GameSession.UpgradeRoverFuelTank);
                return p != null ? p.TankCapacityAt(lvl) : DefaultTank;
            }
        }
        /// <summary>Credits per rover fuel unit; matches Vendor_refuelling (4 cr).</summary>
        public const float DefaultFuelPricePerUnit = 4f;

        RoverVehicle _rover; string _itemId; float _nextCheck;
        float _fuel = DefaultTank;

        public RoverVehicle Current => _rover;
        public float Fuel => _fuel;
        public float Fuel01 => FuelCapacity > 0f ? Mathf.Clamp01(_fuel / FuelCapacity) : 0f;
        public bool IsDeployed(ItemDefinition item) => _rover != null && item != null && item.Id == _itemId;

        void Awake()
        {
            Instance = this;
            if (GetComponent<RoverShuttleRefuel>() == null) gameObject.AddComponent<RoverShuttleRefuel>();   // Grasshopper Refuel (4 Dec 2026)
            var saves = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Saves : null;
            saves?.Register(new JsonStateSection<RoverState>(SaveKey, 22,
                () => new RoverState { fuel = _fuel },
                s => { _fuel = s != null && s.fuel >= 0f ? Mathf.Clamp(s.fuel, 0f, FuelCapacity) : FuelCapacity; },
                () => new RoverState { fuel = FuelCapacity }));
        }

        void OnDestroy() { if (Instance == this) Instance = null; }

        public static bool OnPlanetSurface(out string why)
        {
            why = null;
            // t847u: seamless landing (no scene switch): the ship scene is also the surface while the player is outside.
            if (SpaceFlight.SeamlessSurface.Landed)
            {
                var sb = SpaceFlight.SeamlessSurface.Body;
                bool ok = SpaceFlight.SeamlessSurface.PlayerOutside && SpaceFlight.SeamlessSurface.GroundReady
                    && (sb == null || sb.kind == CelestialKind.Planet || sb.kind == CelestialKind.Moon || sb.kind == CelestialKind.DwarfPlanet);
                if (!ok) why = SpaceFlight.SeamlessSurface.PlayerOutside ? "The surface isn't ready yet." : "Step outside the ship first.";
                return ok;
            }
            var s = XenoarchRuntime.Session;
            string scene = SceneManager.GetActiveScene().name;
            var body = s != null && s.Exploration != null && s.Exploration.Galaxy != null ? s.Exploration.Galaxy.FindBodyByScene(scene) : null;
            bool surface = body != null && scene != SceneNames.ShipStarter && scene != SceneNames.TradeHubSol
                && (body.kind == CelestialKind.Planet || body.kind == CelestialKind.Moon || body.kind == CelestialKind.DwarfPlanet);
            if (!surface) why = "Only on a planet or moon surface.";
            return surface;
        }

        public bool CanDeploy(ItemDefinition item, out string why)
        {
            why = null;
            var vd = item as VehicleItemDefinition;
            if (vd == null || vd.vehiclePrefab == null) { why = "No vehicle prefab assigned."; return false; }
            if (!OnPlanetSurface(out why)) return false;
            if (_rover != null) { why = "A rover is already deployed."; return false; }
            var s = XenoarchRuntime.Session;
            var gateBody = SpaceFlight.SeamlessSurface.Landed && SpaceFlight.SeamlessSurface.Body != null ? SpaceFlight.SeamlessSurface.Body : s?.Exploration?.CurrentBody;
            var gate = s != null ? BodyGates.RoverBlock(s, gateBody, false) : null;
            if (gate != null) { why = gate; return false; }
            if (s == null || s.Inventory.Count(vd.Id) <= 0) { why = "Must be in your backpack."; return false; }
            var p = FindAnyObjectByType<FirstPersonController>();
            if (p == null || p.Seated) { why = "Stand on the ground first."; return false; }
            return true;
        }

        public bool Deploy(ItemDefinition item, out string why)
        {
            if (!CanDeploy(item, out why)) return false;
            var vd = (VehicleItemDefinition)item;
            var p = FindAnyObjectByType<FirstPersonController>();
            GameObject go;
            RoverVehicle.SpawningDeployed = true;
            try { go = Instantiate(vd.vehiclePrefab); }
            finally { RoverVehicle.SpawningDeployed = false; }
            go.name = vd.vehiclePrefab.name.Trim() + " (deployed)";
            SceneManager.MoveGameObjectToScene(go, SceneManager.GetActiveScene());
            var rover = go.GetComponent<RoverVehicle>();
            if (rover == null)
            {
                RoverVehicle.SpawningDeployed = true;
                try { rover = go.AddComponent<RoverVehicle>(); }
                finally { RoverVehicle.SpawningDeployed = false; }
            }
            bool seamless = SpaceFlight.SeamlessSurface.Landed;
            if (seamless)
            {
                // Spherical surface: make sure the collision patch covers the drop point before the ground ray (the
                // player's own patch normally does; this only cooks one if the spot is off its edge).
                var pf = p.transform.forward; pf.y = 0f; if (pf.sqrMagnitude < 0.01f) pf = Vector3.forward;
                SpaceFlight.SeamlessSurface.EnsureGround(p.transform.position + pf.normalized * vd.deployDistance, RoverAnchorKey);
                LogLayerContact(go);
            }
            if (!rover.PlaceNear(p.transform, vd.deployDistance)) { Destroy(go); why = "No flat ground in front of you."; return false; }
            _rover = rover; _itemId = vd.Id;
            _seamless = seamless;
            if (seamless)
            {
                // t861u: bind the rover's own rolling patch to it (Track now re-binds a stream EnsureGround created pinned),
                // make sure a patch covers where it actually ended up, and verify it sits on top of it.
                SpaceFlight.SeamlessSurface.Track(RoverAnchorKey, go.transform);
                SpaceFlight.SeamlessSurface.EnsureGround(go.transform.position, RoverAnchorKey);
                rover.SeamlessGroundGuard(true);
            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (RoverInclinometer.Enabled && go.GetComponent<RoverInclinometer>() == null) go.AddComponent<RoverInclinometer>();   // dev only, default off
#endif
            Debug.Log($"[Xenoarch] Rover: deployed {vd.Id} at {go.transform.position}");
            return true;
        }

        public void Recall()
        {
            if (_rover == null) return;
            if (_rover.Occupied) { UI.Toast.Show("Get out of the rover first."); return; }
            _rover.CancelAutopilot(false);
            Destroy(_rover.gameObject);
            _rover = null; _itemId = null;
            EndSeamlessRover();
        }

        // ---------------------------------------------------------------- seamless planets (t847u)

        /// <summary>Collision-patch anchor key for the deployed rover (its own rolling patch, so a parked rover keeps
        /// ground under it when the player walks away).</summary>
        public const string RoverAnchorKey = "rover";
        bool _seamless;
        Rigidbody _frozenBody;

        void EndSeamlessRover()
        {
            if (!_seamless) return;
            _seamless = false;
            _frozenBody = null;
            SpaceFlight.SeamlessSurface.Untrack(RoverAnchorKey);
        }

        /// <summary>Per frame while a rover is out on a seamless surface: keep its patch, hold it still while the patches
        /// are not in the physics scene (3P helm view), and send it home with the ship at liftoff.</summary>
        void SeamlessTick()
        {
            if (!_seamless) return;
            if (_rover == null) { EndSeamlessRover(); return; }
            if (!SpaceFlight.SeamlessSurface.Landed)
            {
                // Liftoff / landing abandoned: the rover rides home in the hold (the item never left the inventory).
                if (_rover.Occupied) return;
                Debug.Log("[Xenoarch] Rover: ship left the surface; rover stowed.");
                _rover.CancelAutopilot(false);
                Destroy(_rover.gameObject);
                _rover = null; _itemId = null;
                EndSeamlessRover();
                return;
            }
            SpaceFlight.SeamlessSurface.Track(RoverAnchorKey, _rover.transform);
            bool ground = SpaceFlight.SeamlessSurface.GroundReady;
            if (!ground && _frozenBody == null && !_rover.Occupied)
            {
                var rb = _rover.GetComponent<Rigidbody>();
                if (rb != null && !rb.isKinematic) { rb.isKinematic = true; _frozenBody = rb; }
            }
            else if (ground && _frozenBody != null)
            {
                // t861u: the patches were out of the physics scene; cook one under the rover before it simulates again.
                SpaceFlight.SeamlessSurface.EnsureGround(_rover.transform.position, RoverAnchorKey);
                _frozenBody.isKinematic = false;
                _frozenBody.WakeUp();
                _frozenBody = null;
                _rover.SeamlessGroundGuard(true);
            }
            // t861u: under-terrain recovery + coverage backstop, ~10 Hz (parked, driving or on autopilot).
            if (ground && _frozenBody == null && Time.unscaledTime >= _nextGroundGuard)
            {
                _nextGroundGuard = Time.unscaledTime + 0.1f;
                _rover.SeamlessGroundGuard(false);
            }
        }

        float _nextGroundGuard;

        static void LogLayerContact(GameObject rover)
        {
            var c = SpaceFlight.SeamlessSurface.Active?.Collider;
            if (c == null || rover == null) return;
            int ground = c.CollisionLayer;
            foreach (var col in rover.GetComponentsInChildren<Collider>(true))
            {
                if (col.isTrigger || !Physics.GetIgnoreLayerCollision(col.gameObject.layer, ground)) continue;
                Debug.LogWarning($"[Xenoarch] Rover: collider '{col.name}' on layer {col.gameObject.layer} ignores the surface patch layer {ground}; it will not touch the ground.");
                break;
            }
        }

        [Tooltip("Seconds between Emergency Rover Call uses.")]
        public float emergencyCooldown = 45f;
        [Tooltip("How close (metres) the player must be to refuel the rover from a Fuel Cell while on foot. Ignored when driving. Wide range is allowed.")]
        [Min(0.5f)]
        public float fuelCellRange = 6f;
        float _emergencyReadyAt;

        public float EmergencyCooldownRemaining => Mathf.Max(0f, _emergencyReadyAt - Time.unscaledTime);

        public VehicleItemDefinition OwnedRover()
        {
            var s = XenoarchRuntime.Session;
            if (s == null || s.Items == null) return null;
            VehicleItemDefinition Find(string id)
            {
                return !string.IsNullOrEmpty(id) && s.Items.TryGetItem(id, out var d) && d is VehicleItemDefinition v ? v : null;
            }
            if (!string.IsNullOrEmpty(_itemId)) { var known = Find(_itemId); if (known != null) return known; }
            if (s.Inventory != null)
                foreach (var st in s.Inventory.Slots)
                    if (st != null && !st.IsEmpty) { var v = Find(st.itemId); if (v != null) return v; }
            if (s.Hotbar != null)
            {
                for (int i = 0; i < Hotbar.Size; i++)
                {
                    var v = Find(s.Hotbar.At(i));
                    if (v != null) return v;
                    var st = s.Hotbar.StackAt(i);
                    if (st != null && !st.IsEmpty) { v = Find(st.itemId); if (v != null) return v; }
                }
            }
            return null;
        }

        /// <summary>Emergency call: deploy near the player, or drive a deployed rover over (fallback: recall and redeploy).</summary>
        public bool CallEmergency(out string message)
        {
            message = null;
            var s = XenoarchRuntime.Session;
            if (s == null) { message = "No session."; return false; }
            if (!s.EmergencyRoverUnlocked)
            {
                message = "Emergency Rover Call is locked. Craft the Emergency Rover Beacon at the ship workshop.";
                return false;
            }
            if (DMI.Xenoarch.Scenes.SceneLoader.Busy) { message = "Can't call the rover while a scene is loading."; return false; }
            float left = EmergencyCooldownRemaining;
            if (left > 0.5f) { message = $"Emergency rover call is cooling down ({left:0}s)."; return false; }
            if (!OnPlanetSurface(out var why)) { message = why; return false; }

            var player = FindAnyObjectByType<FirstPersonController>();
            if (player == null) { message = "Can't find your position."; return false; }
            if (_rover != null && _rover.Occupied)
            {
                message = player.Seated ? "You're already in the rover." : "The rover is occupied.";
                return false;
            }

            var item = OwnedRover();
            if (_rover == null)
            {
                if (item == null) { message = "No rover in your backpack."; return false; }
                if (!Deploy(item, out why)) { message = why; return false; }
                _emergencyReadyAt = Time.unscaledTime + Mathf.Max(0f, emergencyCooldown);
                message = $"{item.DisplayNameOrId} deployed near you. Rear door: E to open, E to enter.";
                return true;
            }

            float dist = Vector3.Distance(new Vector3(_rover.transform.position.x, 0f, _rover.transform.position.z),
                new Vector3(player.transform.position.x, 0f, player.transform.position.z));
            if (dist > RoverVehicle.AutoMaxDistance || !_rover.StartAutopilot(out why))
            {
                if (why != null && why.StartsWith("Rover is already nearby"))
                {
                    message = why;
                    return true;
                }
                if (!RedeployNearPlayer(item, out message)) return false;
                _emergencyReadyAt = Time.unscaledTime + Mathf.Max(0f, emergencyCooldown);
                return true;
            }

            _emergencyReadyAt = Time.unscaledTime + Mathf.Max(0f, emergencyCooldown);
            message = dist > 8f ? $"Rover is on its way ({dist:0} m)." : "Rover is coming to you.";
            return true;
        }

        bool RedeployNearPlayer(VehicleItemDefinition item, out string message)
        {
            message = null;
            if (item == null) item = OwnedRover();
            if (_rover != null && _rover.Occupied) { message = "The rover is occupied."; return false; }
            Recall();
            if (item == null) { message = "No rover in your backpack to redeploy."; return false; }
            if (!Deploy(item, out var why)) { message = "Couldn't redeploy near you: " + why; return false; }
            message = $"{item.DisplayNameOrId} recalled and deployed near you.";
            return true;
        }

        internal void OnAutopilotFailed(RoverVehicle rover, string reason)
        {
            if (rover == null || rover != _rover) return;
            var item = OwnedRover();
            if (RedeployNearPlayer(item, out var msg))
                UI.Toast.Show($"{reason} Recalled and deployed near you.", 4f);
            else
                UI.Toast.Show($"{reason} {msg}", 4f);
        }

        public void SpendFuel(float units) => _fuel = Mathf.Max(0f, _fuel - Mathf.Max(0f, units) * RoverShuttleRefuel.RoverBurnMultiplier);   // x1 unless the Grasshopper Refuel extreme preset is on

        /// <summary>Clamps stored fuel to the current (upgraded) tank capacity.</summary>
        public void ClampFuelToCapacity() => _fuel = Mathf.Clamp(_fuel, 0f, FuelCapacity);

        /// <summary>Fills the tank to the current (upgraded) capacity without spending items or credits.</summary>
        public void FillToCapacity() => _fuel = FuelCapacity;

        /// <summary>Adds fuel up to the cap; returns the amount actually accepted.</summary>
        public float AddFuel(float units)
        {
            ClampFuelToCapacity();
            float room = Mathf.Max(0f, FuelCapacity - _fuel);
            float a = Mathf.Min(room, Mathf.Max(0f, units));
            _fuel += a;
            return a;
        }

        /// <summary>Moves units from the ship tank into the rover (1:1, no credits). Returns the amount moved.</summary>
        public float TransferFromShip(float units)
        {
            var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
            if (x == null || x.Ship == null) return 0f;
            float u = Mathf.Min(Mathf.Max(0f, units), x.Ship.fuel, FuelCapacity - _fuel);
            if (u <= 0.01f) return 0f;
            x.ConsumeFuel(u);
            return AddFuel(u);
        }

        /// <summary>Buys rover fuel with credits at <see cref="DefaultFuelPricePerUnit"/> (same as the ship vendor).</summary>
        public bool BuyFuel(float units, out string message)
        {
            message = null;
            var s = XenoarchRuntime.Session;
            if (s == null || s.Economy == null) { message = "No session."; return false; }
            float room = Mathf.Max(0f, FuelCapacity - _fuel);
            float afford = DefaultFuelPricePerUnit > 0f ? s.Economy.Credits / DefaultFuelPricePerUnit : 0f;
            float u = Mathf.Floor(Mathf.Min(units, room, afford));
            if (u < 1f) { message = room < 1f ? "Tank is full." : "Not enough credits."; return false; }
            int cost = Mathf.CeilToInt(u * DefaultFuelPricePerUnit);
            if (!s.Economy.Spend(cost, "refuel", "rover", "fuel", (int)u)) { message = "Not enough credits."; return false; }
            AddFuel(u);
            message = $"Refuelled {u:0} units for {cost} cr.";
            return true;
        }

        /// <summary>Fills the rover from fuel items in cargo (same items as ship refuel).</summary>
        public float RefuelFromCargo()
        {
            var s = XenoarchRuntime.Session;
            if (s == null || s.Materials == null) return 0f;
            return s.Materials.RefuelCustom(AddFuel);
        }

        /// <summary>True when the player is driving the deployed rover, or on foot within <see cref="fuelCellRange"/> of it.</summary>
        public bool PlayerCanReachForRefuel(out string why)
        {
            why = null;
            if (_rover == null) { why = "No rover is deployed."; return false; }
            if (_rover.Occupied) return true;
            var p = FindAnyObjectByType<FirstPersonController>();
            if (p == null) { why = "Can't find your position."; return false; }
            float dist = Vector3.Distance(p.transform.position, _rover.transform.position);
            if (dist > fuelCellRange)
            {
                why = $"Move closer to the rover ({dist:0} m).";
                return false;
            }
            return true;
        }

        /// <summary>Spends up to <paramref name="maxCells"/> fuel items from the backpack (then hotbar) into the rover tank. Amount per cell is the item's fuelValue. Clamped to <see cref="FuelCapacity"/>.</summary>
        public bool RefuelFromInventory(string itemId, int maxCells, out string message)
        {
            message = null;
            if (!PlayerCanReachForRefuel(out message)) return false;
            var s = XenoarchRuntime.Session;
            if (s == null || s.Inventory == null || s.Items == null) { message = "No session."; return false; }
            if (!s.Items.TryGetItem(itemId, out var d) || d is not MaterialDefinition m || m.fuelValue <= 0f)
            { message = "That isn't rover fuel."; return false; }
            float room = Mathf.Max(0f, FuelCapacity - _fuel);
            if (room < 0.01f) { message = "Rover tank is full."; return false; }
            int have = s.Inventory.Count(itemId);
            if (have <= 0) { message = "No Fuel Cells in your backpack."; return false; }
            int need = Mathf.Max(1, Mathf.CeilToInt((room / m.fuelValue) - 0.001f));
            int use = Mathf.Min(Mathf.Max(0, maxCells), have, need);
            if (use <= 0) { message = "Rover tank is full."; return false; }
            int taken = s.Inventory.Remove(itemId, use);
            if (taken <= 0) { message = "Couldn't take a Fuel Cell."; return false; }
            float added = AddFuel(taken * m.fuelValue);
            message = taken == 1
                ? $"Rover refuelled {added:0.#} units."
                : $"Rover refuelled {added:0.#} units ({taken} Fuel Cells).";
            return true;
        }

        void Update()
        {
            SeamlessTick();
            ApronTick();
            if (_rover == null || Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 1f;
            var s = XenoarchRuntime.Session;
            if (s != null && !string.IsNullOrEmpty(_itemId) && s.Stock.Count(_itemId) <= 0 && !_rover.Occupied) Recall();
        }

        // ---------------------------------------------------------------- ship apron (Anthony, 4 Dec 2026)

        bool _apronFilling, _apronToastFill, _apronToastFull; float _apronAcc;
        /// <summary>True while the parked rover is drinking from the landed ship's tank this frame.</summary>
        public bool ApronFilling => _apronFilling;

        static SpaceFlight.SpaceFlightSettings.RoverRefuelSettings ApronSettings
            => SpaceFlight.SpaceFlightSettings.Active != null ? SpaceFlight.SpaceFlightSettings.Active.roverRefuel : null;

        /// <summary>The deployed rover is within the apron range of the landed ship (seamless landing). Fill-from-ship needs this.</summary>
        public bool InShipApron(out string why)
        {
            why = null;
            if (_rover == null) { why = "No rover is deployed."; return false; }
            var r = ApronSettings;
            if (r != null && !r.apronEnabled) { why = "Ship apron refuel is off."; return false; }
            if (!SpaceFlight.SeamlessSurface.Landed || !SpaceFlight.TonysMoonLandedFrame.IsActive) { why = "Fill from the ship only next to the landed ship."; return false; }
            float range = r != null ? r.apronRangeMeters : 40f;
            float dist = Vector3.Distance(_rover.transform.position, SpaceFlight.TonysMoonLandedFrame.ShipContactWorld);
            if (dist > range) { why = $"Drive within {range:0} m of the ship to fill from its tank ({dist:0} m away)."; return false; }
            return true;
        }

        void ApronTick()
        {
            _apronFilling = false;
            var r = ApronSettings;
            if (_rover == null || r == null || !r.apronEnabled || RoverShuttleRefuel.Busy) { _apronAcc = 0f; _apronToastFill = false; return; }
            if (!InShipApron(out _)) { _apronAcc = 0f; _apronToastFill = false; _apronToastFull = false; return; }
            if (_rover.SpeedKph / 3.6f > r.apronMaxSpeed) { _apronAcc = 0f; return; }
            if (_fuel >= FuelCapacity - 0.01f)
            {
                if (_apronToastFill && !_apronToastFull) { _apronToastFull = true; UI.Toast.Show("Grasshopper full (ship apron).", 2.5f); }
                return;
            }
            var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
            if (x == null || x.Ship == null || x.Ship.fuel <= 0.01f) return;
            _apronFilling = true;
            _apronAcc += Time.deltaTime;
            if (_apronAcc < 0.25f) return;   // batch: ConsumeFuel raises Changed
            float rate = r.extremePreset ? r.extremeApronUnitsPerSecond : r.apronUnitsPerSecond;
            float moved = TransferFromShip(rate * _apronAcc);
            _apronAcc = 0f;
            if (moved > 0f && !_apronToastFill) { _apronToastFill = true; _apronToastFull = false; UI.Toast.Show("Grasshopper filling from the ship tank (apron).", 3f); }
        }

        [System.Serializable]
        public sealed class RoverState
        {
            /// <summary>-1 in an unexpected payload means "unset"; restore then uses a full tank.</summary>
            public float fuel = DefaultTank;
        }
    }
}
