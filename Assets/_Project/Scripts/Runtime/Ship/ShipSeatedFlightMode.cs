using System.Collections;
using System.Collections.Generic;
using System.Text;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.SpaceFlight;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Seated flight mode. While the pilot has the helm (seated and flying), the cabin is trimmed at runtime so the GPU and
    /// the physics scene stop paying for things nobody can see or touch. Nothing is saved: the Mark_1_StandMode prefab / FBX,
    /// the Ship_Starter scene data and Assets/Plugins/CW are never edited, and every change is undone exactly when the pilot
    /// lets go of the helm (before the player can stand or walk).
    /// <list type="bullet">
    /// <item><b>3P chase camera</b> (the interior camera draws nothing in 3P, but the cabin's renderers, shadow casters, lights
    /// and prop scripts still sit in the culling / shadow / light lists): every ship renderer, light and
    /// listed prop script is switched off (<c>Renderer.forceRenderingOff</c>, <c>Light.enabled</c>, <c>Behaviour.enabled</c>).
    /// Baked reflection probes on the live ship are left alone (toggling them from the render loop crashed Unity after the Ship_Starter bake).</item>
    /// <item><b>1P cockpit</b>: exterior renderers stay. Interior renderers are kept only when the seat camera can see them: a
    /// one-off line-of-sight pass from the seat eye (bounds sample points, <c>Physics.RaycastNonAlloc</c>, spread over frames)
    /// plus a view-angle test, with manual keep / hide lists. Lights that cannot touch a kept renderer are switched off.</item>
    /// <item><b>Colliders</b> (ship controlled in free flight only, never landed / docked / mid-landing / shuttle out): interior
    /// non-trigger colliders are disabled; triggers, landing gear, interactables, the pilot seat and its console, and simple hull
    /// primitives are kept. If fewer than <see cref="minKeptHullColliders"/> hull colliders remain, a thin box shell around the
    /// hull bounds is built at runtime.</item>
    /// </list>
    /// Everything it changes is recorded and restored one-for-one. Counters (triangles, vertices, SetPass, draw calls, frame
    /// time) and an optional ON/OFF A/B test show the effect live in the Studio "Seated Flight Mode" tab.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-400)]
    public sealed class ShipSeatedFlightMode : MonoBehaviour
    {
        public enum TrimTrigger { ControllingShip, SeatedAtHelm }
        public enum ColliderTrim { Off, InteriorOnly, InteriorAndHullMesh }
        public enum HullProxyMode { Off, WhenNeeded, Always }

        // ------------------------------------------------------------------ settings (all live-editable in Studio)

        [Header("Master")]
        [Tooltip("Master switch. Off restores everything immediately.")]
        public bool seatedModeEnabled = true;
        [Tooltip("ControllingShip: trim while seated AND the controls are taken (R). SeatedAtHelm: trim renderers as soon as the player sits (colliders are only ever trimmed while controlling).")]
        public TrimTrigger trigger = TrimTrigger.ControllingShip;

        [Header("Renderers: 3P chase view")]
        [Tooltip("3P: hide interior renderers (the chase camera shows the separate exterior copy; the real hull is never hidden).")]
        public bool thirdPersonHideAll = true;
        [Tooltip("3P: also switch off every light under the ship.")]
        public bool thirdPersonDisableLights = true;
        // Kept for Studio, but ignored at runtime. Mark_1 has a baked probe after the Ship_Starter bake;
        // disabling it from OnBeginContext (inside TickRealtimeProbes) crashed Unity. The 3P copy is made probe-free at clone time.
        [Tooltip("Ignored at runtime. Never toggle the live ship's baked reflection probes (Mark_1 has one after the Ship_Starter bake; disabling it from the render loop crashed Unity). The 3P exterior copy strips its cloned probe at spawn.")]
        public bool thirdPersonDisableProbes = true;

        [Header("Renderers: 1P cockpit view")]
        [Tooltip("1P: hide interior renderers the seat camera cannot see (line-of-sight pass from the seat eye).")]
        public bool firstPersonCullInterior = true;
        [Tooltip("1P: also hide exterior hull renderers (normally visible through the windows; leave off).")]
        public bool firstPersonHideExterior = false;
        [Tooltip("1P: anything farther than this angle (deg) from the seat facing is treated as unseen. The pilot can look 80 deg either way plus half the FOV, so keep this large.")]
        [Range(40f, 180f)] public float viewHalfAngleDeg = 140f;
        [Tooltip("Sample points per renderer for the line-of-sight pass: 1 = centre, 9 = centre + 8 corners, 15 = also the six face centres. More = fewer wrongly hidden props, slower pass.")]
        [Range(1, 15)] public int visibilitySamplePoints = 9;
        [Tooltip("Corner sample points are pulled this fraction toward the bounds centre.")]
        [Range(0f, 0.5f)] public float boundsShrink = 0.1f;
        [Tooltip("A hit this close (m) to the sample point, or on a collider whose (expanded) bounds contain the point, does not count as blocking.")]
        [Range(0.01f, 1f)] public float occluderIgnoreDistance = 0.15f;
        [Tooltip("Collider or hit names containing any of these words never block line of sight (glass, doors, hologram).")]
        public string losTransparentNames = "Glass,Door,Window,Grid,Holo";
        [Tooltip("Line casts per frame while the pass runs in the background after sitting (the pass is finished synchronously if the helm is taken before it ends).")]
        [Range(50, 5000)] public int maxLinecastsPerFrame = 800;
        [Tooltip("Comma separated: renderers whose ship path contains any of these are never hidden, in 1P or 3P (Glass keeps the Plexstone glass FX capture's own hide / show untouched).")]
        public string alwaysKeepNames = "Glass";
        [Tooltip("Comma separated: renderers whose ship path contains any of these are always hidden in 1P (manual exclude list).")]
        public string alwaysHideNames = "";
        [Tooltip("Lights are kept in 1P when their range (x this) reaches a kept renderer; others are switched off.")]
        [Range(0.2f, 3f)] public float lightRangeScale = 1f;
        [Tooltip("1P: switch off interior lights that cannot reach any kept renderer.")]
        public bool firstPersonDisableUnseenLights = true;

        [Header("Exterior / interior split")]
        [Tooltip("A ship renderer is exterior when its ship path contains one of these (same idea as ShipSkinSwitcher)...")]
        public string exteriorKeywords = "Spaceship_Constellation_Body_1,P_Ext_";
        [Tooltip("Name of the hull group directly under the ship root (its simple colliders are kept, its detailed mesh colliders are trimmed).")]
        public string hullRootName = "Spaceship_Constellation_Body_1";
        [Tooltip("...unless it also contains one of these.")]
        public string interiorKeywords = "Interior,Cockpit";

        [Header("Prop scripts")]
        [Tooltip("Switch off per-frame prop scripts on hidden props (spinning holograms, billboards).")]
        public bool disableInteriorBehaviours = true;
        [Tooltip("Comma separated script class names to switch off while hidden (restored exactly).")]
        public string behaviourTypeNames = "Turn_Move,RotateObject,ObjectFacingCamera";

        [Header("Colliders")]
        [Tooltip("Off / InteriorOnly (hull untouched) / InteriorAndHullMesh (also the detailed hull mesh colliders; simple hull primitives always stay).")]
        public ColliderTrim colliderTrim = ColliderTrim.InteriorAndHullMesh;
        [Tooltip("Never disable colliders under interactables or any DMI.Xenoarch script below the ship's top level (doors, lift, terminals, helm, seat).")]
        public bool protectInteractables = true;
        [Tooltip("Keep simple (box / sphere / capsule) hull colliders.")]
        public bool keepHullPrimitives = true;
        [Tooltip("Comma separated: colliders whose ship path contains any of these always stay (landing gear first).")]
        public string colliderKeepNames = "Gear_,Ramp,Airlock,Shuttle Platform";
        [Tooltip("Seconds the free-flight conditions must hold before colliders are switched off (landing / docking / shuttle checks always restore at once).")]
        [Range(0f, 10f)] public float colliderDelaySeconds = 1f;
        [Tooltip("WhenNeeded: build a runtime box shell around the hull if fewer than minKeptHullColliders hull colliders stay. Always: always build it. Off: never.")]
        public HullProxyMode hullProxy = HullProxyMode.WhenNeeded;
        [Range(0, 32)] public int minKeptHullColliders = 3;
        [Tooltip("Thickness (m) of the runtime hull shell slabs. The slabs sit just outside the hull bounds, never inside the cabin.")]
        [Range(0.05f, 5f)] public float proxyThickness = 0.5f;

        [Header("Measurement")]
        [Tooltip("Read Triangles / Vertices / SetPass / Draw Calls through ProfilerRecorder (cheap counters, Editor and development builds only; no deep profiling).")]
        public bool measureCounters = true;
        [Tooltip("A/B test: while at the helm, alternate the mode ON and OFF every A/B Seconds and show averaged counters for each side in the readout.")]
        public bool abTest = false;
        [Range(1f, 60f)] public float abSeconds = 6f;
        [Range(0, 300)] public int abSettleFrames = 45;
        public bool verboseLog = true;

        [Header("Readout (written by the component)")]
        public string readout = "idle";
        public string abReadout = "";

        // ------------------------------------------------------------------ public state

        public static ShipSeatedFlightMode Instance { get; private set; }
        /// <summary>Renderers are currently trimmed (1P or 3P).</summary>
        public static bool IsActive => Instance != null && Instance._render != RenderState.None;
        /// <summary>The whole cabin is hidden (3P chase view at the helm). Display scripts may skip refreshes while this is true.</summary>
        public static bool InteriorHidden => Instance != null && Instance._render == RenderState.Third;
        /// <summary>Interior colliders are currently switched off.</summary>
        public static bool CollidersTrimmed => Instance != null && Instance._collidersOff;

        enum RenderState { None, First, Third }

        sealed class Cache
        {
            public Transform ship;
            public CockpitSeat seat;
            public readonly List<Renderer> interior = new List<Renderer>(1024);
            public readonly List<Renderer> exterior = new List<Renderer>(64);
            public readonly List<string> interiorPath = new List<string>(1024);
            public readonly List<Light> lights = new List<Light>(64);
            public readonly List<bool> lightExterior = new List<bool>(64);
            public readonly List<ReflectionProbe> probes = new List<ReflectionProbe>(4);
            public readonly List<Behaviour> behaviours = new List<Behaviour>(16);
            public readonly List<Collider> colliders = new List<Collider>(512);
            public int hullKept;
            public int solidTotal;
            public Transform keepRoot;                 // seat console prop root (never hidden)
            public readonly HashSet<Renderer> keep = new HashSet<Renderer>();
            public bool pvsReady;
            public float pvsMs;
            public int pvsCasts;
        }

        Cache _cache;
        RenderState _render = RenderState.None;
        bool _collidersOff;
        float _colWantSince = -1f;
        bool _abOffPhase;

        readonly List<Renderer> _hiddenR = new List<Renderer>(1024);
        readonly List<Bounds> _keepBounds = new List<Bounds>(256);
        readonly List<Light> _offL = new List<Light>(64);
        readonly List<ReflectionProbe> _offP = new List<ReflectionProbe>(4);
        readonly List<Behaviour> _offB = new List<Behaviour>(16);
        readonly List<Collider> _offC = new List<Collider>(512);
        GameObject _proxy;
        Coroutine _pvsCo;

        // csv caches
        string _csvKeepSrc, _csvHideSrc, _csvExtSrc, _csvIntSrc, _csvTransSrc, _csvBehSrc, _csvColSrc;
        string[] _csvKeep = new string[0], _csvHide = new string[0], _csvExt = new string[0], _csvInt = new string[0], _csvTrans = new string[0], _csvBeh = new string[0], _csvCol = new string[0];

        // stats
        float _applyMs, _restoreMs, _colApplyMs, _colRestoreMs;
        int _nHiddenR, _nTotalR, _nOffL, _nOffB, _nOffC, _nTotalC;
        RenderState _lastLoggedState = RenderState.None;

        // counters
        ProfilerRecorder _rTris, _rVerts, _rSet, _rDraw, _rPhys;
        bool _recOn;
        float _ctr, _cvr, _cset, _cdraw, _cphys, _cfps;
        float _nextReadout;
        // A/B
        bool _abRunning, _abPhaseOn;
        float _abT; int _abFrames;
        double _aTris, _aVerts, _aSet, _aDraw, _aMs; int _aN;
        string _abOnSummary = "", _abOffSummary = "";

        // PVS scratch
        readonly RaycastHit[] _hits = new RaycastHit[48];
        readonly Vector3[] _pts = new Vector3[15];
        readonly Dictionary<EntityId, bool> _transCache = new Dictionary<EntityId, bool>(256);

        // ------------------------------------------------------------------ boot

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Instance = null; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (Instance != null) return;
            var go = new GameObject("[Xenoarch Seated Flight Mode]");   // visible to Studio's scene lookup (no DontSave / hide flags)
            DontDestroyOnLoad(go);
            go.AddComponent<ShipSeatedFlightMode>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        void OnEnable()
        {
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            RenderPipelineManager.beginContextRendering += OnBeginContext;
        }

        void OnDisable()
        {
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            RenderPipelineManager.beginContextRendering -= OnBeginContext;
            RestoreAll("disabled");
            StopCounters();
            if (Instance == this) Instance = null;
        }

        void OnSceneUnloaded(Scene s) { if (_cache != null && _cache.ship == null) DropState("scene unloaded"); }

        // Evaluated three times a frame on purpose: Update (before the seat / pilot logic), LateUpdate (catches a release that happened
        // this frame, so colliders are back before anything can stand up) and right before rendering (catches the 1P / 3P switch that
        // the pilot makes in its own LateUpdate, so there is never a frame with the wrong cabin state on screen).
        void Update() { Evaluate(); Precompute(); TickCounters(); TickAb(); UpdateReadout(); }
        void LateUpdate() { Evaluate(); }
        void OnBeginContext(ScriptableRenderContext ctx, List<Camera> cams) { Evaluate(); }

        // ------------------------------------------------------------------ decision

        void Evaluate()
        {
            var seat = CockpitSeat.Occupied;
            var dir = SpaceFlightDirector.Instance;
            var pilot = dir != null ? dir.Pilot : null;
            bool controlling = pilot != null && pilot.Controlling;

            if (_cache != null && (_cache.ship == null || seat == null || _cache.seat != seat))
                RestoreAll(seat == null ? "helm released" : "seat changed");

            bool want = seatedModeEnabled && !_abOffPhase && seat != null && !seat.Transitioning
                        && (trigger == TrimTrigger.SeatedAtHelm || controlling);

            RenderState wantRender = RenderState.None;
            var rig = dir != null ? dir.CameraRig : null;
            bool visualThird = rig != null && rig.ThirdPerson;
            if (visualThird && thirdPersonHideAll && seatedModeEnabled && !_abOffPhase)
                wantRender = RenderState.Third;   // hold the cabin hidden until the view blend swaps back to 1P
            else if (want)
            {
                if (firstPersonCullInterior || firstPersonHideExterior) wantRender = RenderState.First;
            }

            bool wantCol = want && trigger == TrimTrigger.ControllingShip && controlling && colliderTrim != ColliderTrim.Off && FreeFlight(dir);
            if (!wantCol) _colWantSince = -1f;
            else if (_colWantSince < 0f) _colWantSince = Time.unscaledTime;
            bool colReady = wantCol && Time.unscaledTime - _colWantSince >= colliderDelaySeconds;

            // restore first (colliders before renderers), then apply
            if (_collidersOff && !colReady) RevertColliders();
            bool pvsJustReady = wantRender == RenderState.First && _render == RenderState.First && _waitingPvs && _cache != null && _cache.pvsReady;
            if (_render != wantRender || pvsJustReady || (wantRender != RenderState.None && _renderStaleKey != StaleKey())) { RevertRender(); if (wantRender != RenderState.None) ApplyRender(wantRender, seat); }
            if (!_collidersOff && colReady && _cache != null) ApplyColliders();
            else if (!_collidersOff && colReady) { if (EnsureCache(seat)) ApplyColliders(); }
        }

        int _renderStaleKey;
        int _pvsKey;
        bool _waitingPvs;

        // Any setting that changes what a render state does: when it changes the state is reverted and applied again with the new values.
        int StaleKey()
        {
            var h = new System.HashCode();
            h.Add(firstPersonHideExterior); h.Add(firstPersonCullInterior); h.Add(thirdPersonDisableLights); h.Add(thirdPersonDisableProbes);
            h.Add(firstPersonDisableUnseenLights); h.Add(disableInteriorBehaviours); h.Add(thirdPersonHideAll); h.Add(lightRangeScale);
            h.Add(alwaysKeepNames); h.Add(alwaysHideNames); h.Add(behaviourTypeNames);
            return h.ToHashCode();
        }

        // Settings that change the line-of-sight result.
        int PvsKey()
        {
            var h = new System.HashCode();
            h.Add(viewHalfAngleDeg); h.Add(visibilitySamplePoints); h.Add(boundsShrink); h.Add(occluderIgnoreDistance); h.Add(losTransparentNames);
            h.Add(alwaysKeepNames); h.Add(exteriorKeywords); h.Add(interiorKeywords);
            return h.ToHashCode();
        }

        static bool FreeFlight(SpaceFlightDirector dir)
        {
            if (dir == null) return false;
            switch (dir.Mode)
            {
                case SpaceFlightMode.Flying:
                case SpaceFlightMode.SublightCruise:
                case SpaceFlightMode.FtlSpool:
                case SpaceFlightMode.FtlJump:
                case SpaceFlightMode.Coasting:
                    break;
                default: return false;                       // Parked / Docking / Docked: landing and docking keep every collider
            }
            if (dir.Docking != null && dir.Docking.Approaching) return false;
            if (ShuttleFlight.HoldsSeat) return false;       // bay shuttle out: its return raycasts the bay floor
            if (TonysMoonLanding.AnyTouchedDown || TonysMoonLanding.IsDescending || TonysMoonLandedFrame.IsActive) return false;
            var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
            if (x != null && (x.Ship.landed || x.Ship.docked)) return false;
            return true;
        }

        // ------------------------------------------------------------------ cache

        bool EnsureCache(CockpitSeat seat)
        {
            if (seat == null) return false;
            if (_cache != null && _cache.ship != null && _cache.seat == seat) return true;
            var ship = ResolveShip(seat);
            if (ship == null) return false;
            BuildCache(seat, ship);
            return true;
        }

        static Transform ResolveShip(CockpitSeat seat)
        {
            Transform exact = null, any = null;
            for (var p = seat.transform; p != null; p = p.parent)
            {
                if (p.name == ShipRampGeometry.ShipName) { exact = p; break; }
                if (p.name.StartsWith("Mark_1")) any = p;
            }
            if (exact != null) return exact;
            if (any != null) return any;
            var f = ShipRampGeometry.FindShip();
            return f != null ? f : seat.transform.root;
        }

        void RefreshCsv()
        {
            Csv(alwaysKeepNames, ref _csvKeepSrc, ref _csvKeep);
            Csv(alwaysHideNames, ref _csvHideSrc, ref _csvHide);
            Csv(exteriorKeywords, ref _csvExtSrc, ref _csvExt);
            Csv(interiorKeywords, ref _csvIntSrc, ref _csvInt);
            Csv(losTransparentNames, ref _csvTransSrc, ref _csvTrans);
            Csv(behaviourTypeNames, ref _csvBehSrc, ref _csvBeh);
            Csv(colliderKeepNames, ref _csvColSrc, ref _csvCol);
        }

        static void Csv(string src, ref string cachedSrc, ref string[] arr)
        {
            if (ReferenceEquals(src, cachedSrc) || src == cachedSrc) return;
            cachedSrc = src;
            var parts = (src ?? "").Split(',');
            var list = new List<string>(parts.Length);
            foreach (var p in parts) { var t = p.Trim(); if (t.Length > 0) list.Add(t); }
            arr = list.ToArray();
        }

        static bool HasAny(string s, string[] words)
        {
            for (int i = 0; i < words.Length; i++) if (s.IndexOf(words[i], System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static string PathOf(Transform t, Transform root)
        {
            var sb = new StringBuilder(t.name);
            for (var p = t.parent; p != null && p != root; p = p.parent) sb.Insert(0, p.name + "/");
            return sb.ToString();
        }

        static int DepthOf(Transform t, Transform root)
        {
            int d = 0;
            for (var p = t; p != null && p != root; p = p.parent) d++;
            return d;
        }

        static Transform AncestorAtDepth(Transform t, Transform root, int depth)
        {
            int d = DepthOf(t, root);
            var p = t;
            while (p != null && d > depth) { p = p.parent; d--; }
            return p;
        }

        void BuildCache(CockpitSeat seat, Transform ship)
        {
            var sw = Stopwatch.StartNew();
            RefreshCsv();
            var c = new Cache { ship = ship, seat = seat };

            // protected owners (colliders below these are never disabled)
            var prot = new HashSet<Transform>();
            prot.Add(seat.transform);
            if (seat.console != null)
            {
                var pr = AncestorAtDepth(seat.console.transform, ship, 2);
                if (pr != null) { prot.Add(pr); c.keepRoot = pr; }
            }
            if (protectInteractables)
            {
                foreach (var mb in ship.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null) continue;
                    var t = mb.transform;
                    if (DepthOf(t, ship) < 2) continue;      // ship root and top-level groups (hull, _Interior, _Props) never protect their whole subtree
                    var ns = mb.GetType().Namespace;
                    if (mb is IInteractable || (ns != null && ns.StartsWith("DMI.Xenoarch"))) prot.Add(t);
                }
            }

            foreach (var r in ship.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                string path = PathOf(r.transform, ship);
                if (IsExterior(path)) c.exterior.Add(r);
                else { c.interior.Add(r); c.interiorPath.Add(path); }
            }
            foreach (var l in ship.GetComponentsInChildren<Light>(true))
            {
                if (l == null || !l.enabled || !l.gameObject.activeInHierarchy) continue;
                c.lights.Add(l);
                c.lightExterior.Add(IsExterior(PathOf(l.transform, ship)));
            }
            foreach (var p in ship.GetComponentsInChildren<ReflectionProbe>(true)) if (p != null && p.enabled && p.gameObject.activeInHierarchy) c.probes.Add(p);
            if (_csvBeh.Length > 0)
                foreach (var b in ship.GetComponentsInChildren<Behaviour>(true))
                    if (b != null && b.enabled && b.gameObject.activeInHierarchy && System.Array.IndexOf(_csvBeh, b.GetType().Name) >= 0) c.behaviours.Add(b);

            foreach (var col in ship.GetComponentsInChildren<Collider>(true))
            {
                if (col == null || !col.enabled || !col.gameObject.activeInHierarchy) continue;
                if (col.isTrigger) continue;                                   // triggers (interactable hit volumes, screen click colliders) always stay
                c.solidTotal++;
                bool hull = DepthOf(col.transform, ship) >= 1 && AncestorAtDepth(col.transform, ship, 1).name == hullRootName;
                bool keepIt = false;
                if (hull && (colliderTrim == ColliderTrim.InteriorOnly || (keepHullPrimitives && !(col is MeshCollider)))) keepIt = true;
                if (!keepIt)
                {
                    string path = PathOf(col.transform, ship);
                    if (_csvCol.Length > 0 && HasAny(path, _csvCol)) keepIt = true;
                    else
                        for (var p = col.transform; p != null && p != ship; p = p.parent)
                            if (prot.Contains(p)) { keepIt = true; break; }
                }
                if (keepIt) { if (hull) c.hullKept++; continue; }
                c.colliders.Add(col);
            }

            _cache = c;
            if (verboseLog)
                Debug.Log($"[SeatedFlight] cache for {ship.name}: {c.interior.Count} interior + {c.exterior.Count} exterior renderers, {c.lights.Count} lights, {c.probes.Count} probes, {c.behaviours.Count} prop scripts, {c.colliders.Count}/{c.solidTotal} solid colliders trimmable ({c.hullKept} hull kept) in {sw.Elapsed.TotalMilliseconds:0.0} ms.");
        }

        bool IsExterior(string path)
        {
            // Docked bay shuttle is parented to Spaceship_Constellation_Body_1 (an exterior keyword). Treat it as cabin.
            if (ShuttleBayShuttle.IsUnderDockedShuttle(path)) return false;
            if (!HasAny(path, _csvExt)) return false;
            return !HasAny(path, _csvInt);
        }

        // ------------------------------------------------------------------ renderers

        void ApplyRender(RenderState state, CockpitSeat seat)
        {
            if (!EnsureCache(seat)) return;
            var c = _cache;
            var sw = Stopwatch.StartNew();
            RefreshCsv();
            _renderStaleKey = StaleKey();
            int pk = PvsKey();
            if (pk != _pvsKey) { _pvsKey = pk; c.pvsReady = false; c.keep.Clear(); }
            _hiddenR.Clear(); _offL.Clear(); _offP.Clear(); _offB.Clear();

            _waitingPvs = false;
            if (state == RenderState.Third)
            {
                // Never finish the line-of-sight pass synchronously here: up to ~875 renderers x 9 casts hitch the 1P->3P
                // toggle. Kick it into the background so 3P->1P later can use it if it finishes in time.
                if (firstPersonCullInterior && !c.pvsReady) EnsurePvs(c, false);
                HideAll(c.interior, c.interiorPath);
                // Never hide exterior hull renderers. 3P flight draws a separate stripped copy; hiding the real hull
                // also fights the glass capture (shared glass materials) and can flash the copy if the two overlap.
                if (thirdPersonDisableLights)
                {
                    for (int i = 0; i < c.lights.Count; i++)
                    {
                        var l = c.lights[i];
                        if (l == null) continue;
                        if (i < c.lightExterior.Count && c.lightExterior[i]) continue;   // hull alert lights stay
                        DisableLight(l);
                    }
                }
                // Do not toggle live-ship reflection probes (thirdPersonDisableProbes is ignored). See the field comment.
                if (disableInteriorBehaviours) for (int i = 0; i < c.behaviours.Count; i++) DisableBehaviour(c.behaviours[i]);
                var dir = SpaceFlightDirector.Instance;
                if (dir != null && dir.Builder != null) ShuttleBayShuttle.HideInExteriorCopy(dir.Builder.ShipModel);
            }
            else
            {
                if (firstPersonCullInterior && !c.pvsReady)
                {
                    EnsurePvs(c, false);
                    if (!c.pvsReady)
                    {
                        // Show the whole cabin this frame rather than stall on thousands of linecasts; re-apply when ready.
                        _waitingPvs = true;
                        _render = state;
                        _nHiddenR = 0; _nTotalR = c.interior.Count + c.exterior.Count; _nOffL = 0; _nOffB = 0;
                        _applyMs = (float)sw.Elapsed.TotalMilliseconds;
                        if (verboseLog && _lastLoggedState != state)
                            Debug.Log($"[SeatedFlight] 1P ON: waiting for background line-of-sight ({_applyMs:0.00} ms).");
                        _lastLoggedState = state;
                        return;
                    }
                }
                _keepBounds.Clear();
                for (int i = 0; i < c.exterior.Count; i++)
                {
                    var r = c.exterior[i];
                    if (r == null) continue;
                    if (firstPersonHideExterior && !HasAny(PathOf(r.transform, c.ship), _csvKeep)) Hide(r);
                    else _keepBounds.Add(r.bounds);
                }
                for (int i = 0; i < c.interior.Count; i++)
                {
                    var r = c.interior[i];
                    if (r == null) continue;
                    bool force = _csvHide.Length > 0 && HasAny(c.interiorPath[i], _csvHide);
                    bool keep = !force && (!firstPersonCullInterior || c.keep.Contains(r));
                    if (keep) _keepBounds.Add(r.bounds); else Hide(r);
                }
                if (firstPersonDisableUnseenLights)
                {
                    for (int i = 0; i < c.lights.Count; i++)
                    {
                        var l = c.lights[i];
                        if (l == null || !l.enabled) continue;
                        if (l.type == LightType.Directional || LightTouches(l, _keepBounds)) continue;
                        DisableLight(l);
                    }
                }
                if (disableInteriorBehaviours)
                {
                    for (int i = 0; i < c.behaviours.Count; i++)
                    {
                        var b = c.behaviours[i];
                        if (b == null || !b.enabled) continue;
                        bool anyVisible = false, any = false;
                        foreach (var r in b.GetComponentsInChildren<Renderer>(true)) { any = true; if (!r.forceRenderingOff) { anyVisible = true; break; } }
                        if (any && !anyVisible) DisableBehaviour(b);
                    }
                }
            }
            _render = state;
            _nHiddenR = _hiddenR.Count; _nTotalR = c.interior.Count + c.exterior.Count; _nOffL = _offL.Count; _nOffB = _offB.Count;
            _applyMs = (float)sw.Elapsed.TotalMilliseconds;
            if (_lastLoggedState != state)
                Debug.Log($"[SeatedFlight] {(state == RenderState.Third ? "3P" : "1P")} ON: hid {_nHiddenR}/{_nTotalR} renderers, {_nOffL}/{c.lights.Count} lights, {_offP.Count} probes, {_nOffB} prop scripts in {_applyMs:0.00} ms (line-of-sight pass {c.pvsMs:0.0} ms, {c.pvsCasts} casts).");
            _lastLoggedState = state;
        }

        void Hide(Renderer r)
        {
            if (r == null || r.forceRenderingOff) return;       // already hidden by someone else (ShipPocketInterior): not ours to restore
            r.forceRenderingOff = true;
            _hiddenR.Add(r);
        }

        void HideAll(List<Renderer> list, List<string> paths)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r == null) continue;
                if (_csvKeep.Length > 0 && HasAny(paths != null ? paths[i] : PathOf(r.transform, _cache.ship), _csvKeep)) continue;
                Hide(r);
            }
        }

        void DisableLight(Light l)
        {
            if (l == null || !l.enabled) return;
            l.enabled = false;
            _offL.Add(l);
        }

        void DisableBehaviour(Behaviour b)
        {
            if (b == null || !b.enabled) return;
            b.enabled = false;
            _offB.Add(b);
        }

        bool LightTouches(Light l, List<Bounds> bounds)
        {
            float rr = l.range * lightRangeScale;
            rr *= rr;
            var p = l.transform.position;
            for (int i = 0; i < bounds.Count; i++) if (bounds[i].SqrDistance(p) <= rr) return true;
            return false;
        }

        void RevertRender()
        {
            if (_render == RenderState.None && _hiddenR.Count == 0 && _offL.Count == 0 && _offB.Count == 0 && _offP.Count == 0) return;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < _hiddenR.Count; i++) if (_hiddenR[i] != null) _hiddenR[i].forceRenderingOff = false;
            for (int i = 0; i < _offL.Count; i++) if (_offL[i] != null) _offL[i].enabled = true;
            // Safety only: ApplyRender no longer disables probes, so _offP stays empty.
            for (int i = 0; i < _offP.Count; i++) if (_offP[i] != null) _offP[i].enabled = true;
            for (int i = 0; i < _offB.Count; i++) if (_offB[i] != null) _offB[i].enabled = true;
            int r = _hiddenR.Count, l = _offL.Count;
            _hiddenR.Clear(); _offL.Clear(); _offP.Clear(); _offB.Clear();
            bool was = _render != RenderState.None;
            _render = RenderState.None;
            _nHiddenR = _nOffL = _nOffB = 0;
            _restoreMs = (float)sw.Elapsed.TotalMilliseconds;
            if (was) Debug.Log($"[SeatedFlight] renderers restored ({r} renderers, {l} lights) in {_restoreMs:0.00} ms.");
            if (was && _lastLoggedState != RenderState.None) _lastLoggedState = RenderState.None;
        }

        // ------------------------------------------------------------------ colliders

        void ApplyColliders()
        {
            var c = _cache;
            if (c == null) return;
            var sw = Stopwatch.StartNew();
            _offC.Clear();
            for (int i = 0; i < c.colliders.Count; i++)
            {
                var col = c.colliders[i];
                if (col == null || !col.enabled) continue;
                col.enabled = false;
                _offC.Add(col);
            }
            _nOffC = _offC.Count; _nTotalC = c.solidTotal;
            bool proxy = hullProxy == HullProxyMode.Always || (hullProxy == HullProxyMode.WhenNeeded && c.hullKept < minKeptHullColliders);
            if (proxy) BuildHullProxy(c);
            _collidersOff = true;
            _colApplyMs = (float)sw.Elapsed.TotalMilliseconds;
            if (verboseLog)
                Debug.Log($"[SeatedFlight] colliders trimmed: {_nOffC} of {c.solidTotal} solid colliders off ({c.hullKept} hull kept, hull shell {(_proxy != null ? "built" : "not needed")}) in {_colApplyMs:0.00} ms.");
        }

        void RevertColliders()
        {
            if (!_collidersOff && _offC.Count == 0) return;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < _offC.Count; i++) if (_offC[i] != null) _offC[i].enabled = true;
            int n = _offC.Count;
            _offC.Clear();
            if (_proxy != null) { Destroy(_proxy); _proxy = null; }
            _collidersOff = false;
            _nOffC = 0;
            _colRestoreMs = (float)sw.Elapsed.TotalMilliseconds;
            if (verboseLog) Debug.Log($"[SeatedFlight] colliders restored ({n}) in {_colRestoreMs:0.00} ms.");
        }

        void BuildHullProxy(Cache c)
        {
            if (_proxy != null) return;
            bool any = false; Bounds b = new Bounds();
            var inv = c.ship.worldToLocalMatrix;
            foreach (var r in c.exterior)
            {
                if (r == null) continue;
                var lb = r.localBounds; var m = inv * r.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var corner = lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var v = m.MultiplyPoint3x4(corner);
                    if (!any) { b = new Bounds(v, Vector3.zero); any = true; } else b.Encapsulate(v);
                }
            }
            if (!any) return;
            _proxy = new GameObject("[Seated Flight Hull Shell]") { hideFlags = HideFlags.DontSave };
            _proxy.layer = c.ship.gameObject.layer;
            _proxy.transform.SetParent(c.ship, false);
            float t = proxyThickness;
            Vector3 mn = b.min, mx = b.max, sz = b.size, ce = b.center;
            Slab(new Vector3(mn.x - t * 0.5f, ce.y, ce.z), new Vector3(t, sz.y + 2f * t, sz.z + 2f * t));
            Slab(new Vector3(mx.x + t * 0.5f, ce.y, ce.z), new Vector3(t, sz.y + 2f * t, sz.z + 2f * t));
            Slab(new Vector3(ce.x, mn.y - t * 0.5f, ce.z), new Vector3(sz.x, t, sz.z + 2f * t));
            Slab(new Vector3(ce.x, mx.y + t * 0.5f, ce.z), new Vector3(sz.x, t, sz.z + 2f * t));
            Slab(new Vector3(ce.x, ce.y, mn.z - t * 0.5f), new Vector3(sz.x, sz.y, t));
            Slab(new Vector3(ce.x, ce.y, mx.z + t * 0.5f), new Vector3(sz.x, sz.y, t));
        }

        void Slab(Vector3 center, Vector3 size)
        {
            var bc = _proxy.AddComponent<BoxCollider>();
            bc.center = center; bc.size = size;
        }

        // ------------------------------------------------------------------ line-of-sight pass (1P)

        void EnsurePvs(Cache c, bool synchronous)
        {
            if (c.pvsReady) return;
            if (_pvsCo != null) { StopCoroutine(_pvsCo); _pvsCo = null; }
            var it = ComputePvs(c, !synchronous);
            if (synchronous) { while (it.MoveNext()) { } }
            else { _pvsCo = StartCoroutine(it); if (c.pvsReady) _pvsCo = null; }
        }

        /// <summary>Called while seated (before the controls are taken) so the pass is finished by the time it is needed.</summary>
        void Precompute()
        {
            var seat = CockpitSeat.Occupied;
            if (seat == null || seat.Transitioning || !seatedModeEnabled || !firstPersonCullInterior) return;
            if (_cache != null && _cache.seat == seat && (_cache.pvsReady || _pvsCo != null)) return;
            if (!EnsureCache(seat)) return;
            RefreshCsv();
            EnsurePvs(_cache, false);
        }

        IEnumerator ComputePvs(Cache c, bool budgeted)
        {
            var sw = Stopwatch.StartNew();
            double acc = 0.0;
            RefreshCsv();
            c.keep.Clear();
            c.pvsCasts = 0;
            var seat = c.seat;
            var rig = PlayerRigLocator.Find();
            Vector3 eye;
            Vector3 fwd;
            Transform playerRoot = rig != null ? rig.Root : null;
            seat.GetSeatPose(playerRoot != null ? playerRoot.position.y : seat.transform.position.y, out Vector3 seatPos, out float yaw);
            // The live view camera is the true eye while it sits at the seat; in the 3P chase view (or before it arrives) estimate it from the seat pose.
            if (rig != null && rig.ViewCamera != null && (rig.ViewCamera.transform.position - seatPos).sqrMagnitude < 4f) eye = rig.ViewCamera.transform.position;
            else eye = seatPos + Vector3.up * 1.15f;
            fwd = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            _transCache.Clear();
            int budget = Mathf.Max(50, maxLinecastsPerFrame);
            int castsThisFrame = 0;
            for (int i = 0; i < c.interior.Count; i++)
            {
                var r = c.interior[i];
                if (r == null) continue;
                bool visible = ForceKeep(c, r, c.interiorPath[i]) || IsVisible(r, eye, fwd, c, playerRoot, ref castsThisFrame);
                if (visible) c.keep.Add(r);
                if (budgeted && castsThisFrame >= budget) { castsThisFrame = 0; acc += sw.Elapsed.TotalMilliseconds; yield return null; sw.Restart(); if (c.ship == null) yield break; }
            }
            c.pvsReady = true;
            c.pvsMs = (float)(acc + sw.Elapsed.TotalMilliseconds);   // compute time only (waits between background slices excluded)
            _pvsCo = null;
            if (verboseLog)
                Debug.Log($"[SeatedFlight] line-of-sight pass: {c.keep.Count}/{c.interior.Count} interior renderers visible from the seat ({c.pvsCasts} casts, {(budgeted ? "background" : "synchronous")}).");
        }

        bool ForceKeep(Cache c, Renderer r, string path)
        {
            if (_csvKeep.Length > 0 && HasAny(path, _csvKeep)) return true;
            if (r.transform.IsChildOf(c.seat.transform)) return true;
            if (c.keepRoot != null && r.transform.IsChildOf(c.keepRoot)) return true;
            return false;
        }

        bool IsVisible(Renderer r, Vector3 eye, Vector3 fwd, Cache c, Transform playerRoot, ref int casts)
        {
            var b = r.bounds;
            if (b.Contains(eye)) return true;
            Vector3 to = b.center - eye;
            float d = to.magnitude;
            if (d > 0.01f)
            {
                float ang = Vector3.Angle(fwd, to);
                float rad = Mathf.Atan2(b.extents.magnitude, d) * Mathf.Rad2Deg;
                if (ang - rad > viewHalfAngleDeg) return false;
            }
            int n = FillSamplePoints(b);
            for (int i = 0; i < n; i++)
                if (LineClear(eye, _pts[i], c, playerRoot, ref casts)) return true;
            return false;
        }

        int FillSamplePoints(Bounds b)
        {
            int want = Mathf.Clamp(visibilitySamplePoints, 1, 15);
            var ce = b.center; var ex = b.extents;
            _pts[0] = ce;
            if (want < 9 || ex.sqrMagnitude < 1e-6f) return 1;
            float k = 1f - Mathf.Clamp(boundsShrink, 0f, 0.5f);
            int n = 1;
            for (int i = 0; i < 8; i++)
                _pts[n++] = ce + Vector3.Scale(ex * k, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
            if (want >= 15)
            {
                _pts[n++] = ce + new Vector3(ex.x * k, 0, 0); _pts[n++] = ce - new Vector3(ex.x * k, 0, 0);
                _pts[n++] = ce + new Vector3(0, ex.y * k, 0); _pts[n++] = ce - new Vector3(0, ex.y * k, 0);
                _pts[n++] = ce + new Vector3(0, 0, ex.z * k); _pts[n++] = ce - new Vector3(0, 0, ex.z * k);
            }
            return n;
        }

        bool LineClear(Vector3 eye, Vector3 p, Cache c, Transform playerRoot, ref int casts)
        {
            Vector3 v = p - eye;
            float dist = v.magnitude;
            if (dist < 0.05f) return true;
            int n = Physics.RaycastNonAlloc(eye, v / dist, _hits, dist, Physics.AllLayers, QueryTriggerInteraction.Ignore);
            casts++; c.pvsCasts++;
            if (n >= _hits.Length) return true;                 // too many hits to judge: assume visible (never wrongly hide)
            float ign = occluderIgnoreDistance;
            for (int i = 0; i < n; i++)
            {
                var h = _hits[i];
                var col = h.collider;
                if (col == null) continue;
                if (h.distance >= dist - ign) continue;
                if (col is CharacterController) continue;
                var ct = col.transform;
                if (ct.IsChildOf(c.seat.transform)) continue;
                if (playerRoot != null && ct.IsChildOf(playerRoot)) continue;
                if (IsTransparent(col)) continue;
                var cb = col.bounds; cb.Expand(ign * 2f);
                if (cb.Contains(p)) continue;                   // target sits inside / against this collider (buttons in a console)
                return false;
            }
            return true;
        }

        bool IsTransparent(Collider col)
        {
            var id = col.GetEntityId();
            if (_transCache.TryGetValue(id, out bool t)) return t;
            t = _csvTrans.Length > 0 && (HasAny(col.name, _csvTrans) || (col.transform.parent != null && HasAny(col.transform.parent.name, _csvTrans)));
            _transCache[id] = t;
            return t;
        }

        // ------------------------------------------------------------------ restore / drop

        void RestoreAll(string why)
        {
            RevertColliders();
            RevertRender();
            if (_pvsCo != null) { StopCoroutine(_pvsCo); _pvsCo = null; }
            _cache = null;
            _colWantSince = -1f;
            _lastLoggedState = RenderState.None;
        }

        void DropState(string why)
        {
            // objects of an unloaded scene are gone; restore whatever survived and forget the cache
            RestoreAll(why);
        }

        // ------------------------------------------------------------------ counters, A/B, readout

        void StartCounters()
        {
            if (_recOn) return;
            _rTris = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            _rVerts = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Vertices Count");
            _rSet = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            _rDraw = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            _rPhys = ProfilerRecorder.StartNew(ProfilerCategory.Physics, "Physics.Simulate");
            _recOn = true;
        }

        void StopCounters()
        {
            if (!_recOn) return;
            _rTris.Dispose(); _rVerts.Dispose(); _rSet.Dispose(); _rDraw.Dispose(); _rPhys.Dispose();
            _recOn = false;
        }

        static float Last(ProfilerRecorder r) => r.Valid ? (float)r.LastValue : -1f;

        void TickCounters()
        {
            if (measureCounters && !_recOn) StartCounters();
            else if (!measureCounters && _recOn) StopCounters();
            if (!_recOn) return;
            float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime * 2f);
            float t = Last(_rTris), v = Last(_rVerts), s = Last(_rSet), d = Last(_rDraw), p = Last(_rPhys);
            _ctr = Mathf.Lerp(_ctr, Mathf.Max(0f, t), k); _cvr = Mathf.Lerp(_cvr, Mathf.Max(0f, v), k);
            _cset = Mathf.Lerp(_cset, Mathf.Max(0f, s), k); _cdraw = Mathf.Lerp(_cdraw, Mathf.Max(0f, d), k);
            _cphys = p < 0f ? -1f : Mathf.Lerp(Mathf.Max(0f, _cphys), p / 1000000f, k);   // ns -> ms
            _cfps = Mathf.Lerp(_cfps, Time.unscaledDeltaTime * 1000f, k);
        }

        void TickAb()
        {
            bool helm = seatedModeEnabled && CockpitSeat.Occupied != null && !CockpitSeat.Occupied.Transitioning
                        && (trigger == TrimTrigger.SeatedAtHelm || (SpaceFlightDirector.Instance != null && SpaceFlightDirector.Instance.Pilot != null && SpaceFlightDirector.Instance.Pilot.Controlling));
            if (!abTest || !helm || !_recOn)
            {
                if (_abRunning) { _abRunning = false; _abOffPhase = false; abReadout = "A/B stopped."; }
                return;
            }
            if (!_abRunning) { _abRunning = true; _abPhaseOn = true; _abOffPhase = false; ResetAcc(); _abT = 0f; _abFrames = 0; _abOnSummary = _abOffSummary = ""; }
            _abT += Time.unscaledDeltaTime; _abFrames++;
            if (_abFrames > abSettleFrames)
            {
                _aTris += Mathf.Max(0f, Last(_rTris)); _aVerts += Mathf.Max(0f, Last(_rVerts)); _aSet += Mathf.Max(0f, Last(_rSet)); _aDraw += Mathf.Max(0f, Last(_rDraw));
                _aMs += Time.unscaledDeltaTime * 1000.0; _aN++;
            }
            if (_abT >= abSeconds)
            {
                string s = _aN > 0 ? $"tris {_aTris / _aN / 1000.0:0.0}k  verts {_aVerts / _aN / 1000.0:0.0}k  setpass {_aSet / _aN:0}  draws {_aDraw / _aN:0}  frame {_aMs / _aN:0.00} ms  ({_aN} frames)" : "no samples";
                if (_abPhaseOn) _abOnSummary = s; else _abOffSummary = s;
                abReadout = $"A/B  ON : {_abOnSummary}   |   OFF: {_abOffSummary}";
                if (verboseLog && _abOnSummary.Length > 0 && _abOffSummary.Length > 0) Debug.Log("[SeatedFlight] " + abReadout);
                _abPhaseOn = !_abPhaseOn;
                _abOffPhase = !_abPhaseOn;       // OFF phase: Evaluate() restores everything
                ResetAcc(); _abT = 0f; _abFrames = 0;
            }
        }

        void ResetAcc() { _aTris = _aVerts = _aSet = _aDraw = _aMs = 0; _aN = 0; }

        void UpdateReadout()
        {
            if (Time.unscaledTime < _nextReadout) return;
            _nextReadout = Time.unscaledTime + 0.5f;
            string state = _render == RenderState.Third ? "3P cabin hidden" : _render == RenderState.First ? "1P cabin trimmed" : "off";
            var sb = new StringBuilder(160);
            sb.Append(state);
            if (_render != RenderState.None) sb.Append($" | renderers hidden {_nHiddenR}/{_nTotalR} | lights off {_nOffL} | scripts off {_nOffB} | apply {_applyMs:0.00} ms");
            if (_cache != null && _cache.pvsReady) sb.Append($" | LOS pass {_cache.pvsMs:0.0} ms, {_cache.keep.Count}/{_cache.interior.Count} interior visible");
            sb.Append(_collidersOff ? $" | colliders off {_nOffC}/{_nTotalC} (apply {_colApplyMs:0.00} ms)" : " | colliders on");
            if (_recOn) sb.Append($" || live: tris {_ctr / 1000f:0.0}k verts {_cvr / 1000f:0.0}k setpass {_cset:0} draws {_cdraw:0} frame {_cfps:0.0} ms" + (_cphys >= 0f ? $" physics-step {_cphys:0.000} ms" : ""));
            readout = sb.ToString();
        }
    }
}
