using System.Collections;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Vehicles
{
    /// <summary>
    /// Grasshopper Refuel (Anthony, 4 Dec 2026). Called from the Inventory window's EMERGENCY CALLS. The automated
    /// shuttle takes off from its surface park (or, if it is in the bay, appears high above the landed ship / the rover),
    /// flies to the Grasshopper, hovers, drops a runtime hose and pumps from the shuttle's rover reserve
    /// (<see cref="ShuttleTanks"/>), then reels in and returns to its park (or climbs away into the ship).
    /// While it runs the rover is locked (no driving, no boarding; getting out is allowed) and shows REFUELING.
    /// Riding: board-before-call only. "Confirm and ride along" next to the parked shuttle seats the player in it (1P, V = 3P chase)
    /// until it is back on its park. The Grasshopper prefab is never edited: hose ends are computed at runtime.
    /// Settings: SpaceFlightSettings.roverRefuel (Studio: Ship & Flight / Grasshopper Refuel).
    /// </summary>
    public sealed class RoverShuttleRefuel : MonoBehaviour
    {
        public enum Stage { Idle, Inbound, Attaching, Pumping, Detaching, Returning }

        public static RoverShuttleRefuel Instance { get; private set; }
        public static bool Busy => Instance != null && Instance._stage != Stage.Idle;
        public Stage CurrentStage => _stage;
        public float Pumped => _pumped;
        public bool Riding => _rider != null;

        /// <summary>The rover is locked from the call until the hose is reeled in.</summary>
        public static bool Locks(RoverVehicle rover) => Instance != null && rover != null && Instance._lockRover && Instance._rover == rover;
        public static bool LocksAny => Instance != null && Instance._lockRover;
        /// <summary>True for the parked shuttle while a run is using it (its own "return / send back" prompt is suppressed).</summary>
        public static bool UsesShuttle(GameObject go) => Busy && go != null && Instance._ship != null && (go.transform == Instance._ship || go.transform.IsChildOf(Instance._ship));

        static SpaceFlightSettings.RoverRefuelSettings R
        {
            get { var s = SpaceFlightSettings.Active; return s != null && s.roverRefuel != null ? s.roverRefuel : (_fallback ??= new SpaceFlightSettings.RoverRefuelSettings()); }
        }
        static SpaceFlightSettings.RoverRefuelSettings _fallback;

        public static float HoverHeight => R.extremePreset ? R.extremeHoverHeight : R.hoverHeight;
        public static float PumpRate => R.extremePreset ? R.extremePumpUnitsPerSecond : R.pumpUnitsPerSecond;
        public static float RoverBurnMultiplier => R.extremePreset ? Mathf.Max(0f, R.extremeRoverBurnMultiplier) : 1f;

        Stage _stage = Stage.Idle;
        bool _lockRover, _cancel, _spawned, _borrowed, _thirdPerson;
        RoverVehicle _rover;
        Transform _ship; Rigidbody _rb; bool _rbHad; bool _rbInterpWas; RigidbodyInterpolation _rbInterp;
        Vector3 _parkPos; Quaternion _parkRot;
        Vector3 _up = Vector3.up;
        Vector3 _hoseTopLocal, _hoseEndLocal, _seatLocal;
        float _hose01, _pumped, _burnAcc;
        LineRenderer _hose; Material _hoseMat;
        FirstPersonController _rider;
        Transform _cam; Vector3 _camLocalPos; Quaternion _camLocalRot; bool _camSaved; Vector3 _camVel; bool _chaseInit;
        readonly System.Collections.Generic.List<(Renderer r, bool on)> _hidden = new System.Collections.Generic.List<(Renderer, bool)>();
        readonly System.Collections.Generic.List<(Renderer r, bool on)> _bayRend = new System.Collections.Generic.List<(Renderer, bool)>();
        readonly System.Collections.Generic.List<(Collider c, bool on)> _bayCol = new System.Collections.Generic.List<(Collider, bool)>();
        readonly System.Collections.Generic.List<(Behaviour b, bool on)> _bayBeh = new System.Collections.Generic.List<(Behaviour, bool)>();
        bool _bayHidden;
        Coroutine _run;

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        void Start() => ReleaseInterruptedRun();

        void OnDestroy() { if (Instance == this) Instance = null; }

        void OnDisable() { if (_stage != Stage.Idle) Abort("disabled"); }

        // ================================================================== availability

        /// <summary>Short reason for the button label ("tank full", "reserve empty", ...) and a sentence for toasts.</summary>
        public bool CanCall(out string shortWhy, out string why)
        {
            shortWhy = null; why = null;
            var d = RoverDirector.Instance;
            var rover = d != null ? d.Current : null;
            if (Busy) { shortWhy = "already refueling"; why = "A Grasshopper refuel is already under way."; return false; }
            if (d == null || rover == null) { shortWhy = "no rover"; why = "No Grasshopper is deployed."; return false; }
            if (!rover.isActiveAndEnabled || rover.gameObject.scene != SceneManager.GetActiveScene()) { shortWhy = "other planet"; why = "The Grasshopper is on another planet."; return false; }
            if (d.Fuel >= d.FuelCapacity - 0.5f) { shortWhy = "tank full"; why = "The Grasshopper's tank is full."; return false; }
            if (ShuttleTanks.Reserve < 0.5f) { shortWhy = "reserve empty"; why = "The shuttle's rover reserve is empty. Dock the shuttle with the ship to refill it."; return false; }
            if (ShuttleFlight.HoldsSeat && !ShuttleFlight.ParkedOnSurface) { shortWhy = "shuttle in flight"; why = "The shuttle is out flying."; return false; }
            if (ShuttleTanks.IsEmpty(ShuttleTanks.Main) || ShuttleTanks.Main < EstimateMainBurn(rover)) { shortWhy = "main tank low"; why = $"The shuttle's main tank is too low for the round trip (needs about {EstimateMainBurn(rover):0.#} u)."; return false; }
            if (!HaveSource(rover)) { shortWhy = "unavailable"; why = "No shuttle is available."; return false; }
            return true;
        }

        /// <summary>Units of rover fuel this call would pump now (room in the rover tank, limited by the reserve).</summary>
        public static float UnitsToPump()
        {
            var d = RoverDirector.Instance; if (d == null) return 0f;
            return Mathf.Max(0f, Mathf.Min(d.FuelCapacity - d.Fuel, ShuttleTanks.Reserve));
        }

        /// <summary>The player can ride: on foot within the cargo range of the parked shuttle (board before the call).</summary>
        public static bool CanRide()
        {
            var t = ParkedShuttle();
            if (t == null) return false;
            var p = FindAnyObjectByType<FirstPersonController>();
            return p != null && !p.Seated && Vector3.Distance(p.transform.position, t.position) <= Mathf.Max(DMI.Xenoarch.Inventory.VehicleCargo.NearbyRange, ShuttleFootprint() * 0.5f + 6f);
        }

        static Transform ParkedShuttle()
        {
            if (ShuttleFlight.TryGetParkedSurfaceShuttle(out var flown) && flown != null) return flown;
            var sd = ShuttleDirector.Instance;
            var sh = sd != null ? sd.Shuttle : null;
            return sh != null && sh.activeInHierarchy ? sh.transform : null;
        }

        static float ShuttleFootprint()
        {
            var def = XenoarchRuntime.Session?.Config?.starterShip;
            return def != null && def.shuttleFootprint > 0f ? def.shuttleFootprint : 12f;
        }

        static bool HaveSource(RoverVehicle rover)
        {
            if (ShuttleFlight.ParkedOnSurface) return true;
            var t = ParkedShuttle();
            if (t != null && t.gameObject.scene == rover.gameObject.scene) return true;
            var def = XenoarchRuntime.Session?.Config?.starterShip;
            return def != null && def.shuttlePrefab != null;
        }

        /// <summary>Conservative main-tank need for the out-and-back flight plus the pump time.</summary>
        public static float EstimateMainBurn(RoverVehicle rover)
        {
            float perMin = ShuttleTanks.MainBurnPerMinute;
            if (perMin <= 0f || rover == null) return 0f;
            var r = R;
            var t = ParkedShuttle();
            Vector3 from = t != null ? t.position : rover.transform.position + Vector3.up * r.spawnHeight;
            float dist = Vector3.Distance(from, rover.transform.position);
            float vertical = (r.cruiseClearance + HoverHeight) * 2f;
            float seconds = 2f * (dist / Mathf.Max(1f, r.cruiseSpeed) + vertical / Mathf.Max(0.5f, r.verticalSpeed) + r.hoseSeconds + 4f)
                + UnitsToPump() / Mathf.Max(0.1f, PumpRate);
            return perMin / 60f * seconds;
        }

        // ================================================================== call / cancel

        public bool TryCall(bool ride, out string message)
        {
            if (!CanCall(out _, out message)) return false;
            var rover = RoverDirector.Instance.Current;
            FirstPersonController rider = null;
            if (ride)
            {
                if (!CanRide()) { message = "Stand next to the parked shuttle to ride along."; return false; }
                rider = FindAnyObjectByType<FirstPersonController>();
            }
            _rover = rover;
            _cancel = false; _pumped = 0f; _hose01 = 0f; _burnAcc = 0f;
            _up = SeamlessSurface.Landed ? SeamlessSurface.Up : Vector3.up;
            if (!AcquireShuttle(rover, rider != null)) { _rover = null; message = "No shuttle is available."; return false; }
            _lockRover = true;
            if (rider != null) BeginRide(rider);
            SetBayAway(true);
            SetStage(Stage.Inbound, _spawned ? "spawned above the ship" : "lifting off from park");
            _run = StartCoroutine(Run());
            float est = UnitsToPump();
            message = _spawned
                ? $"Grasshopper Refuel: shuttle launching from the ship ({est:0} u from the reserve). The rover is locked until the hose is in."
                : $"Grasshopper Refuel: shuttle lifting off ({est:0} u from the reserve). The rover is locked until the hose is in.";
            Debug.Log($"[GrassRefuel] call ride={rider != null} spawned={_spawned} reserve={ShuttleTanks.Reserve:0.#} main={ShuttleTanks.Main:0.#} rover={RoverDirector.Instance.Fuel:0.#}/{RoverDirector.Instance.FuelCapacity:0}");
            return true;
        }

        /// <summary>Stops pumping (or turns back): the hose reels in and the shuttle returns.</summary>
        public void Cancel()
        {
            if (_stage == Stage.Idle || _stage == Stage.Detaching || _stage == Stage.Returning) return;
            _cancel = true;
        }

        public string StageLabel()
        {
            switch (_stage)
            {
                case Stage.Inbound: return "Shuttle inbound";
                case Stage.Attaching: return "Hose dropping";
                case Stage.Pumping: return $"Pumping · {_pumped:0.#} u";
                case Stage.Detaching: return "Reeling in hose";
                case Stage.Returning: return _spawned ? "Shuttle returning to the ship" : "Shuttle returning to its park";
                default: return "";
            }
        }

        // ================================================================== shuttle

        bool AcquireShuttle(RoverVehicle rover, bool needParked)
        {
            _borrowed = false;
            if (ShuttleFlight.ParkedOnSurface)
            {
                var standIn = ShuttleFlight.BorrowParkedForRefuel(rover.gameObject.scene);
                if (standIn == null) return false;
                _ship = standIn; _spawned = false; _borrowed = true;
                _parkPos = standIn.position; _parkRot = standIn.rotation;
            }
            else if (ParkedShuttle() is Transform t && t.gameObject.scene == rover.gameObject.scene)
            {
                _ship = t; _spawned = false;
                _parkPos = t.position; _parkRot = t.rotation;
            }
            else
            {
                if (needParked) return false;
                var def = XenoarchRuntime.Session?.Config?.starterShip;
                if (def == null || def.shuttlePrefab == null) return false;
                Vector3 above;
                if (SeamlessSurface.Landed && TonysMoonLandedFrame.IsActive) above = TonysMoonLandedFrame.ShipContactWorld + _up * R.spawnHeight;
                else above = rover.transform.position + _up * R.spawnHeight - Vector3.ProjectOnPlane(rover.transform.forward, _up).normalized * R.spawnHeight * 0.5f;
                var holder = new GameObject("Shuttle (Grasshopper refuel)");
                if (holder.scene != rover.gameObject.scene) SceneManager.MoveGameObjectToScene(holder, rover.gameObject.scene);
                holder.SetActive(false);
                var inst = Instantiate(def.shuttlePrefab, holder.transform, false);
                inst.name = def.shuttlePrefab.name;
                if (inst.transform.localPosition.magnitude >= 50f) { inst.transform.localPosition = Vector3.zero; inst.transform.localRotation = Quaternion.identity; }
                if (def.shuttleScale > 0.01f) inst.transform.localScale = Vector3.one * def.shuttleScale;
                foreach (var c in holder.GetComponentsInChildren<Collider>(true)) c.enabled = false;   // visual only: never shoves the rover or player
                foreach (var b in holder.GetComponentsInChildren<Rigidbody>(true)) { b.isKinematic = true; b.detectCollisions = false; b.constraints = RigidbodyConstraints.None; }
                foreach (var bay in holder.GetComponentsInChildren<ShuttleBayShuttle>(true)) Destroy(bay);
                foreach (var si in holder.GetComponentsInChildren<ShuttleInteractable>(true)) Destroy(si);
                foreach (var mb in holder.GetComponentsInChildren<MonoBehaviour>(true))
                    if (mb != null && mb is not ShuttleThrusters) mb.enabled = false;
                var frame = SeamlessSurface.Active != null ? SeamlessSurface.Active.Collider?.Frame : null;
                if (frame != null) holder.transform.SetParent(frame, true);
                float yaw = Quaternion.LookRotation(Vector3.ProjectOnPlane(rover.transform.position - above, _up).sqrMagnitude > 0.01f
                    ? Vector3.ProjectOnPlane(rover.transform.position - above, _up) : Vector3.forward, _up).eulerAngles.y;
                holder.transform.SetPositionAndRotation(above, Quaternion.Euler(0f, yaw, 0f));
                holder.SetActive(true);
                _ship = holder.transform; _spawned = true;
                _parkPos = above; _parkRot = holder.transform.rotation;
            }
            _rb = _ship.GetComponent<Rigidbody>();
            _rbHad = _rb != null;
            if (_rb == null) _rb = _ship.gameObject.AddComponent<Rigidbody>();
            // Anthony, 4 Dec 2026 (t1047u): FreezeAll made MovePosition a no-op, so the spawned copy hung above the ship.
            _rb.isKinematic = true; _rb.useGravity = false; _rb.detectCollisions = false;
            _rb.constraints = RigidbodyConstraints.None;
            _rbInterp = _rb.interpolation; _rbInterpWas = true;
            _rb.interpolation = RigidbodyInterpolation.Interpolate;
            MeasureAnchors(rover);
            return true;
        }

        void MeasureAnchors(RoverVehicle rover)
        {
            // Hose top: bottom centre of the shuttle's renderers; seat: a little below their centre (cabin).
            var b = WorldBounds(_ship);
            var inv = Quaternion.Inverse(_ship.rotation);
            float below = Vector3.Dot(b.center - _ship.position, _up) - b.extents.y;
            _hoseTopLocal = inv * (Vector3.ProjectOnPlane(b.center - _ship.position, _up) + _up * (below + 0.3f));
            _seatLocal = inv * (b.center - _ship.position - _up * Mathf.Min(1.2f, b.extents.y * 0.4f));
            // Hose end: top centre of the rover's renderers (fuel point at runtime, prefab untouched).
            var rb = WorldBounds(rover.transform);
            var rinv = Quaternion.Inverse(rover.transform.rotation);
            _hoseEndLocal = rinv * (rb.center + _up * rb.extents.y - rover.transform.position);
        }

        static Bounds WorldBounds(Transform t)
        {
            bool any = false; Bounds b = new Bounds(t.position, Vector3.one);
            foreach (var r in t.GetComponentsInChildren<Renderer>())
            {
                if (r is ParticleSystemRenderer || r is LineRenderer || r is TrailRenderer || !r.enabled) continue;
                if (any) b.Encapsulate(r.bounds); else { b = r.bounds; any = true; }
            }
            return b;
        }

        Vector3 HoverPoint()
        {
            var rp = _rover != null ? _rover.transform.TransformPoint(_hoseEndLocal) : _parkPos;
            var top = _ship.rotation * _hoseTopLocal;   // offset from the shuttle origin to the hose top
            return rp + _up * HoverHeight - top;
        }

        float Height(Vector3 p) => Vector3.Dot(p, _up);
        Vector3 WithHeight(Vector3 p, float h) => p + _up * (h - Height(p));

        // ================================================================== run

        IEnumerator Run()
        {
            var r = R;
            RefreshUp();
            var thr = ShuttleThrusters.For(_ship);
            if (thr != null) { thr.enabled = true; thr.Ignite(); }
            // ---- inbound: climb to cruise, cruise over the rover (tracking it), descend to hover
            float cruiseH = Mathf.Max(Height(_ship.position), Height(HoverPoint())) + r.cruiseClearance;
            Debug.Log($"[RoverRefuel] climb to {cruiseH:0} m along local up, then cruise to the rover (hover {HoverHeight:0} m)");
            yield return MoveTo(() => WithHeight(_ship.position, cruiseH), r.verticalSpeed, false);
            if (Broken()) { Abort("lost rover or shuttle"); yield break; }
            yield return MoveTo(() => WithHeight(HoverPoint(), cruiseH), r.cruiseSpeed, true);
            if (Broken()) { Abort("lost rover or shuttle"); yield break; }
            yield return MoveTo(HoverPoint, r.verticalSpeed, false);
            if (Broken()) { Abort("lost rover or shuttle"); yield break; }

            if (!_cancel)
            {
                // ---- attach: drop the hose
                SetStage(Stage.Attaching, "drop hose");
                EnsureHose();
                for (float t = 0f; t < r.hoseSeconds && !_cancel; t += Time.fixedDeltaTime)
                {
                    if (Broken()) { Abort("lost rover or shuttle"); yield break; }
                    _hose01 = Mathf.Clamp01(t / Mathf.Max(0.05f, r.hoseSeconds));
                    yield return Hover();
                }
                _hose01 = 1f;
                // ---- pump from the reserve
                if (!_cancel)
                {
                    SetStage(Stage.Pumping);
                    Toast.Show("Hose connected. Refueling the Grasshopper.", 3f);
                    while (!_cancel)
                    {
                        if (Broken()) { Abort("lost rover or shuttle"); yield break; }
                        var d = RoverDirector.Instance;
                        float room = d.FuelCapacity - d.Fuel;
                        if (room <= 0.05f) { Toast.Show($"Grasshopper full. Pumped {_pumped:0.#} u.", 3.5f); break; }
                        if (ShuttleTanks.Reserve <= 0.01f) { Toast.Show($"Shuttle reserve empty. Pumped {_pumped:0.#} u.", 4f); break; }
                        float u = ShuttleTanks.TakeReserve(Mathf.Min(PumpRate * Time.fixedDeltaTime, room));
                        float took = d.AddFuel(u);
                        _pumped += took;
                        yield return Hover();
                    }
                }
                if (_cancel) Toast.Show($"Grasshopper Refuel cancelled. Pumped {_pumped:0.#} u.", 3.5f);
            }
            else Toast.Show("Grasshopper Refuel cancelled.", 3f);

            // ---- detach: reel in
            SetStage(Stage.Detaching, "reel in");
            float from = _hose01;
            for (float t = 0f; t < r.hoseSeconds * from; t += Time.fixedDeltaTime)
            {
                if (Broken()) { Abort("lost rover or shuttle"); yield break; }
                _hose01 = Mathf.Clamp01(from - t / Mathf.Max(0.05f, r.hoseSeconds));
                yield return Hover();
            }
            _hose01 = 0f;
            DestroyHose();
            _lockRover = false;   // the rover is free once the hose is in

            // ---- return
            SetStage(Stage.Returning, _spawned ? "back to the ship" : "back to park");
            if (_ship == null) { Finish(); yield break; }
            cruiseH = Mathf.Max(Height(_ship.position), Height(SpawnReturn())) + r.cruiseClearance;
            if (_spawned)
            {
                yield return MoveTo(() => WithHeight(_ship.position, Mathf.Max(cruiseH, Height(SpawnReturn()))), r.verticalSpeed, false);
                yield return MoveTo(SpawnReturn, r.cruiseSpeed, true);
                ShuttleTanks.RefillFromShip("refuel run returned to the ship");
            }
            else
            {
                yield return MoveTo(() => WithHeight(_ship.position, cruiseH), r.verticalSpeed, false);
                yield return MoveTo(() => WithHeight(_parkPos, cruiseH), r.cruiseSpeed, true);
                yield return MoveTo(() => _parkPos, r.verticalSpeed, false, _parkRot);
            }
            if (thr != null && _ship != null) thr.Cut();
            Finish();
        }

        bool Broken()
        {
            var d = RoverDirector.Instance;
            return _ship == null || _rover == null || d == null || d.Current != _rover;
        }

        /// <summary>Hold the hover point (tracks a sliding rover) for one physics step and burn main fuel.</summary>
        IEnumerator Hover()
        {
            yield return new WaitForFixedUpdate();
            if (_ship == null) yield break;
            RefreshUp();
            var want = HoverPoint();
            var from = _rb != null ? _rb.position : _ship.position;
            var p = Vector3.Lerp(from, want, 1f - Mathf.Exp(-Time.fixedDeltaTime * 3f));
            Drive(p);
            Burn(Time.fixedDeltaTime);
        }

        /// <summary>Accelerate / cruise / brake toward a (possibly moving) target; optional yaw toward travel.</summary>
        IEnumerator MoveTo(System.Func<Vector3> target, float maxSpeed, bool faceTravel, Quaternion? finalRot = null)
        {
            float v = 0f, accel = Mathf.Max(2f, maxSpeed / 2.5f);
            var startRot = _rb != null ? _rb.rotation : Quaternion.identity;
            float t0 = Time.time;
            while (_ship != null && _rb != null)
            {
                yield return new WaitForFixedUpdate();
                if (_ship == null) yield break;
                RefreshUp();
                if (_stage != Stage.Returning && Broken()) yield break;
                if (_cancel && _stage == Stage.Inbound) yield break;   // turned back before arrival
                float dt = Time.fixedDeltaTime;
                var pos = _rb != null ? _rb.position : _ship.position;
                var to = target();
                float dist = Vector3.Distance(pos, to);
                if (dist < 0.05f) { Drive(to, finalRot); break; }
                float want = Mathf.Min(maxSpeed, Mathf.Sqrt(2f * accel * dist) + 0.25f);
                v = Mathf.MoveTowards(v, want, accel * dt);
                var next = Vector3.MoveTowards(pos, to, v * dt);
                Quaternion? rot = null;
                var cur = _rb != null ? _rb.rotation : _ship.rotation;
                if (faceTravel)
                {
                    var flat = Vector3.ProjectOnPlane(to - pos, _up);
                    if (flat.sqrMagnitude > 4f) rot = Quaternion.RotateTowards(cur, Quaternion.LookRotation(flat.normalized, _up), 45f * dt);
                }
                else if (finalRot.HasValue)
                    rot = Quaternion.RotateTowards(cur, finalRot.Value, 45f * dt);
                Drive(next, rot);
                Burn(dt);
                if (Time.time - t0 > 600f) { Debug.LogWarning("[RoverRefuel] MoveTo timed out after 600 s"); break; }
            }
            if (finalRot.HasValue) Drive(target(), finalRot);
        }

        void Burn(float dt)
        {
            _burnAcc += ShuttleTanks.MainBurnPerMinute / 60f * dt;
            if (_burnAcc >= 0.05f) { ShuttleTanks.BurnMain(_burnAcc); _burnAcc = 0f; }
        }

        // ================================================================== hose

        void EnsureHose()
        {
            if (_hose != null) return;
            var go = new GameObject("Grasshopper refuel hose");
            if (_ship != null && go.scene != _ship.gameObject.scene) SceneManager.MoveGameObjectToScene(go, _ship.gameObject.scene);
            _hose = go.AddComponent<LineRenderer>();
            _hose.positionCount = 16;
            _hose.useWorldSpace = true;
            _hose.numCapVertices = 2;
            _hose.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            var sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            if (sh != null)
            {
                _hoseMat = new Material(sh);
                var c = R.hoseColor;
                if (_hoseMat.HasProperty("_BaseColor")) _hoseMat.SetColor("_BaseColor", c);
                if (_hoseMat.HasProperty("_Color")) _hoseMat.SetColor("_Color", c);
                if (_hoseMat.HasProperty("_Smoothness")) _hoseMat.SetFloat("_Smoothness", 0.35f);
                _hose.sharedMaterial = _hoseMat;
            }
        }

        void DestroyHose()
        {
            if (_hose != null) Destroy(_hose.gameObject);
            if (_hoseMat != null) Destroy(_hoseMat);
            _hose = null; _hoseMat = null;
        }

        void LateUpdate()
        {
            if (_stage == Stage.Idle) return;
            if (_hose != null && _ship != null && _rover != null)
            {
                var r = R;
                _hose.startWidth = _hose.endWidth = r.hoseWidth;
                var a = _ship.position + _ship.rotation * _hoseTopLocal;
                var end = _rover.transform.TransformPoint(_hoseEndLocal);
                var b = Vector3.Lerp(a, end, Mathf.SmoothStep(0f, 1f, _hose01));
                float sag = r.hoseSag * Mathf.Clamp01(_hose01 * 1.5f);
                int n = _hose.positionCount;
                for (int i = 0; i < n; i++)
                {
                    float u = i / (float)(n - 1);
                    var p = Vector3.Lerp(a, b, u) - _up * (sag * 4f * u * (1f - u));
                    _hose.SetPosition(i, p);
                }
            }
            if (_rider != null) TickRider();
        }

        // ================================================================== rider (board before the call)

        void BeginRide(FirstPersonController p)
        {
            _rider = p;
            p.BeginSeat(p.transform.position);
            float yaw = _ship.eulerAngles.y;
            p.SetSeatPose(_ship.position + _ship.rotation * _seatLocal, yaw, 0f, p.StandingEyeHeight);
            p.EnableSeatLook(yaw, 170f, 60f, 60f);
            HideBody(p, true);
            _thirdPerson = false;
            Toast.Show("Riding the shuttle. V camera. You step off when it is back on its park.", 4f);
        }

        void TickRider()
        {
            var p = _rider;
            if (p == null || !p.Seated || _ship == null) { EndRide(false); return; }
            p.SetSeatFrame(_ship.position + _ship.rotation * _seatLocal, _ship.eulerAngles.y);
            var kb = Keyboard.current;
            if (p.InputEnabled && !UIState.BlocksGameplay && ((kb != null && kb.vKey.wasPressedThisFrame) || (Gamepad.current != null && Gamepad.current.buttonNorth.wasPressedThisFrame)))
            {
                _thirdPerson = !_thirdPerson;
                if (!_thirdPerson) RestoreCamera();
                _chaseInit = false;
            }
            if (_thirdPerson) ChaseCamera(p);
        }

        void ChaseCamera(FirstPersonController p)
        {
            var cam = p.ViewCamera;
            if (cam == null) return;
            if (!_camSaved || _cam != cam.transform) { _cam = cam.transform; _camLocalPos = _cam.localPosition; _camLocalRot = _cam.localRotation; _camSaved = true; _chaseInit = false; }
            var r = R;
            var dir = Quaternion.Euler(0f, p.transform.eulerAngles.y, 0f) * Vector3.forward;
            var centre = WorldBounds(_ship).center;
            float lift = Mathf.Clamp(p.Pitch, -30f, 50f) / 50f;
            var want = centre - dir * r.riderChaseDistance + _up * (r.riderChaseHeight + lift * 6f);
            if (!_chaseInit) { _cam.position = want; _camVel = Vector3.zero; _chaseInit = true; }
            else _cam.position = Vector3.SmoothDamp(_cam.position, want, ref _camVel, 0.12f);
            _cam.rotation = Quaternion.LookRotation(centre + dir * 4f - _cam.position, _up);
        }

        void RestoreCamera()
        {
            if (_camSaved && _cam != null) { _cam.localPosition = _camLocalPos; _cam.localRotation = _camLocalRot; }
            _camSaved = false; _chaseInit = false;
        }

        void EndRide(bool placeBeside)
        {
            var p = _rider;
            _rider = null;
            RestoreCamera();
            if (p == null) return;
            HideBody(p, false);
            if (p.Seated)
            {
                Vector3 spot = p.transform.position;
                if (placeBeside && _ship != null)
                {
                    var side = _ship.right * (ShuttleFootprint() * 0.5f + 2.5f);
                    spot = _ship.position + side;
                    var hits = Physics.RaycastAll(spot + _up * 40f, -_up, 120f, ~0, QueryTriggerInteraction.Ignore);
                    float best = float.MaxValue;
                    foreach (var h in hits)
                    {
                        if (h.collider.transform.IsChildOf(_ship) || h.collider.transform.IsChildOf(p.transform)) continue;
                        if (h.distance < best) { best = h.distance; spot = h.point; }
                    }
                }
                p.SetSeatPose(spot, p.transform.eulerAngles.y, 0f, p.StandingEyeHeight);
                p.EndSeat();
            }
        }

        void HideBody(FirstPersonController p, bool hide)
        {
            if (hide)
            {
                _hidden.Clear();
                var body = p != null ? p.GetComponentInChildren<PlayerBody>(true) : null;
                if (body == null) return;
                foreach (var r in body.GetComponentsInChildren<Renderer>(true)) { _hidden.Add((r, r.enabled)); r.enabled = false; }
            }
            else
            {
                foreach (var (r, on) in _hidden) if (r != null) r.enabled = on;
                _hidden.Clear();
            }
        }

        // ================================================================== end

        void Finish()
        {
            Debug.Log($"[GrassRefuel] done pumped={_pumped:0.#} reserve={ShuttleTanks.Reserve:0.#} main={ShuttleTanks.Main:0.#} spawned={_spawned}");
            if (_rider != null) EndRide(true);
            if (_ship != null)
            {
                if (_borrowed) { ShuttleFlight.ReturnParkedFromRefuel(_ship.position, _ship.rotation); _ship = null; }
                else if (_spawned) Destroy(_ship.gameObject);
                else
                {
                    _ship.SetPositionAndRotation(_parkPos, _parkRot);
                    if (_rb != null)
                    {
                        _rb.position = _parkPos; _rb.rotation = _parkRot;
                        if (_rbInterpWas) _rb.interpolation = _rbHad ? _rbInterp : RigidbodyInterpolation.None;
                        if (!_rbHad) Destroy(_rb);
                    }
                    Physics.SyncTransforms();
                }
            }
            ClearRun();
        }

        void Abort(string why)
        {
            Debug.Log($"[GrassRefuel] abort: {why} (pumped {_pumped:0.#} u)");
            if (_run != null) { StopCoroutine(_run); _run = null; }
            DestroyHose();
            if (_rider != null) EndRide(true);
            if (_ship != null)
            {
                var thr = ShuttleThrusters.For(_ship);
                if (thr != null) thr.Cut();
                if (_borrowed) { ShuttleFlight.ReturnParkedFromRefuel(_parkPos, _parkRot); _ship = null; }
                else if (_spawned) Destroy(_ship.gameObject);
                else
                {
                    // never leave the parked shuttle hanging in the air
                    _ship.SetPositionAndRotation(_parkPos, _parkRot);
                    if (_rb != null) { _rb.position = _parkPos; _rb.rotation = _parkRot; _rb.interpolation = _rbHad ? _rbInterp : RigidbodyInterpolation.None; if (!_rbHad) Destroy(_rb); }
                    Physics.SyncTransforms();
                }
            }
            ClearRun();
        }

        void ClearRun()
        {
            SetBayAway(false);
            _stage = Stage.Idle; _lockRover = false; _cancel = false;
            _ship = null; _rb = null; _rover = null; _spawned = false; _borrowed = false; _rbInterpWas = false;
            _run = null;
        }

        void SetStage(Stage s, string extra = null)
        {
            _stage = s;
            Debug.Log($"[RoverRefuel] {s}{(string.IsNullOrEmpty(extra) ? "" : " · " + extra)} spawned={_spawned} hover={HoverHeight:0} m");
        }

        void RefreshUp()
        {
            var u = SeamlessSurface.Landed ? SeamlessSurface.Up : Vector3.up;
            if (u.sqrMagnitude > 0.01f) _up = u.normalized;
        }

        /// <summary>Live return point for a bay-launched copy (the parked world pose can drift on a seamless body).</summary>
        Vector3 SpawnReturn()
        {
            RefreshUp();
            if (SeamlessSurface.Landed && TonysMoonLandedFrame.IsActive) return TonysMoonLandedFrame.ShipContactWorld + _up * R.spawnHeight;
            return _parkPos;
        }

        /// <summary>Moves the visual shuttle. Sets the transform as well as the rigidbody so a frozen or missing body cannot leave it hanging (t1047u).</summary>
        void Drive(Vector3 pos, Quaternion? rot = null)
        {
            if (_ship == null) return;
            if (rot.HasValue)
            {
                _ship.SetPositionAndRotation(pos, rot.Value);
                if (_rb != null) { _rb.position = pos; _rb.rotation = rot.Value; }
            }
            else
            {
                _ship.position = pos;
                if (_rb != null) _rb.MovePosition(pos);
            }
        }

        static ShuttleMissionState Mission
        {
            get
            {
                var x = XenoarchRuntime.Session?.Exploration;
                if (x == null || x.Ship == null) return null;
                if (x.Ship.shuttleMission == null) x.Ship.shuttleMission = new ShuttleMissionState();
                return x.Ship.shuttleMission;
            }
        }

        /// <summary>Bay shuttle is 'out' for a bay-launched (and also a parked) run: hide renderers, disable
        /// colliders and interactables so the player can't board the one in the bay (t1048u). Restored when the copy
        /// despawns, on cancel, and on a save-load if the run cannot resume.</summary>
        void SetBayAway(bool away)
        {
            var m = Mission;
            if (m != null) m.grasshopperRefuelAway = away;
            if (away) HideBay(); else RestoreBay();
        }

        void HideBay()
        {
            if (_bayHidden) return;
            _bayRend.Clear(); _bayCol.Clear(); _bayBeh.Clear();
            foreach (var bay in FindObjectsByType<ShuttleBayShuttle>(FindObjectsInactive.Include))
            {
                if (bay == null) continue;
                if (_ship != null && (bay.transform == _ship || bay.transform.IsChildOf(_ship))) continue;
                foreach (var r in bay.GetComponentsInChildren<Renderer>(true)) { _bayRend.Add((r, r.enabled)); r.enabled = false; }
                foreach (var c in bay.GetComponentsInChildren<Collider>(true)) { _bayCol.Add((c, c.enabled)); c.enabled = false; }
                foreach (var b in bay.GetComponentsInChildren<Behaviour>(true))
                    if (b != null && b is IInteractable) { _bayBeh.Add((b, b.enabled)); b.enabled = false; }
            }
            _bayHidden = true;
            if (_bayRend.Count > 0) Debug.Log($"[RoverRefuel] bay shuttle hidden ({_bayRend.Count} renderers)");
        }

        void RestoreBay()
        {
            if (!_bayHidden) return;
            bool keepHidden = ShuttleFlight.BayShuttleHidden;
            if (!keepHidden)
            {
                foreach (var (r, on) in _bayRend) if (r != null) r.enabled = on;
                foreach (var (c, on) in _bayCol) if (c != null) c.enabled = on;
                foreach (var (b, on) in _bayBeh) if (b != null) b.enabled = on;
            }
            _bayRend.Clear(); _bayCol.Clear(); _bayBeh.Clear();
            _bayHidden = false;
            var m = Mission; if (m != null) m.grasshopperRefuelAway = false;
        }

        /// <summary>A save made mid-run cannot resume the copy, so the bay shuttle is shown again and the lock is cleared.</summary>
        public static void ReleaseInterruptedRun()
        {
            var m = XenoarchRuntime.Session?.Exploration?.Ship?.shuttleMission;
            if (m == null || !m.grasshopperRefuelAway) return;
            if (Busy) return;
            m.grasshopperRefuelAway = false;
            if (m.parkedOut)
            {
                Debug.Log("[RoverRefuel] mid-run save/load: parked shuttle stays on the surface (the flight cannot resume)");
                Toast.Show("Grasshopper Refuel was interrupted. The shuttle is still parked where you left it.", 4f);
                return;
            }
            if (Instance != null) Instance.RestoreBay();
            Debug.Log("[RoverRefuel] mid-run save/load: bay shuttle restored (the flight cannot resume)");
            Toast.Show("Grasshopper Refuel was interrupted. The shuttle is back in the bay.", 4f);
        }
    }
}
