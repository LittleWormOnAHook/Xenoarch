using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using Digger.Modules.Core.Sources;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Excavation;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Profiling;
using Debug = UnityEngine.Debug;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Playtest
{
    /// <summary>
    /// Hands-on editor playtest host (Anthony, 9 Dec 2026). Lives only in VoxelPatch_Playtest.unity. It owns one experimental voxel patch
    /// (flat ground, so the game's cell-grid dig tools line up), stands the game's real on-foot player on it, and plugs the patch into the
    /// game's own tools through <see cref="VoxelPatchExcavationSurface"/>:
    ///   scan:  key 1 (handheld scanner). Walk to the orange fence and hold 1 inside it for the refined scan, tap LMB to pinpoint and flag
    ///          the buried find, or hold LMB for the detector sweep.
    ///   dig:   keys 2-5 (the real sonic excavator, fine focus, brush, burster), LMB. The site's cell grid decides what is removed and mirrors it
    ///          into the voxel patch. Limited to the fenced 12 x 12 m site and about 3 m deep.
    ///   free dig (experimental tool, active when no real tool is out): hold LMB dig, hold RMB add, wheel or [ ] brush size, F2 reset,
    ///          F3 shaft + tunnel demo, F4 stand-in scan. Works anywhere on the 32 x 32 x 16 m patch.
    /// No production file is edited; production types are only read or driven through their public API.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public sealed class VoxelPatchPlaytestHost : MonoBehaviour
    {
        [Header("Patch")]
        public VoxelPatchConfig config = new VoxelPatchConfig();
        public Material material;
        [Tooltip("Flat ground so the game's dig-site grid (flat by design) matches the surface exactly.")]
        public bool flatGround = true;

        [Header("Player")]
        [Tooltip("Spawn point in patch-local metres (x, z).")] public Vector2 spawnLocal = new Vector2(10f, 13f);
        public float spawnYaw = 0f;

        [Header("Real-tool dig site (the game's own ExcavationSite, driven into the patch)")]
        public bool createDigSite = true;
        [Tooltip("Site centre in patch-local metres (x, z).")] public Vector2 siteCenterLocal = new Vector2(8f, 24f);
        public float siteRadius = 6f;
        public float siteDepth = 3f;
        public string artifactId = "artifact.mars_bead_string";
        [Tooltip("Buried find cell: x, layer down, z (0.25 m cells from the site's min corner).")] public Vector3Int artifactCell = new Vector3Int(14, 6, 14);
        [Tooltip("Run the game's New Test All loadout once the session starts (every tool, scanner, flashlight).")] public bool grantAllTools = true;

        [Header("Free dig (experimental tool)")]
        public float strokesPerSecond = 15f;
        public float brushRadius = 1.0f;
        public float minBrush = 0.3f, maxBrush = 3.0f;
        public float reach = 14f;

        [Header("Buffer ring (no dig or add right around the player)")]
        public bool bufferRingEnabled = true;
        [Tooltip("Metres beyond the player's capsule where strokes are clipped. One voxel (0.25 m) keeps it tight.")]
        [Min(0f)] public float bufferRingMeters = 0.25f;

        [Header("Directional free add (RMB)")]
        [Tooltip("Follow the pointer: while RMB is held, each add after the first is placed at the previous stroke tip plus the direction the pointer moved, not at the ray hit (which creeps back toward the player).")]
        public bool directionalAdd = true;
        [Tooltip("Distance between consecutive add spheres, as a fraction of the brush radius.")]
        [Range(0.1f, 1.5f)] public float addStepFraction = 0.5f;
        [Tooltip("Smoothing of the growth direction (seconds to catch up with the pointer motion). 0 = no smoothing.")]
        [Range(0f, 1f)] public float addDirectionSmoothing = 0.15f;
        [Tooltip("Pointer motion (pixels since the last stroke) below this counts as 'still': the stroke then grows along the surface normal.")]
        [Min(0f)] public float addStillPixels = 1.0f;

        [Header("Safety net")]
        [Tooltip("If the player ends up below the patch floor or outside the patch, put him back on the surface and log a missing-ground event.")]
        public bool recoverPlayer = true;

        [Header("Hosting (Phase 1: the patch seated in a planet)")]
        [Tooltip("Off: the patch builds itself in Awake (playtest scene). On: another component (the moon site) samples the ground first and calls BuildExternal.")]
        public bool externalBuild;
        [Tooltip("On: the ground around the patch is real ground (a planet), so walking off the patch is normal; the safety net only acts under the patch floor or far below it.")]
        public bool offPatchIsGround;
        [Tooltip("First line of the on-screen readout.")]
        public string title = "VOXEL PATCH PLAYTEST";
        /// <summary>Optional extra readout line (the moon site's status). Called at most 4 times a second.</summary>
        public System.Func<string> extraReadout;

        // ---- state ----
        public VoxelPatch Patch { get; private set; }
        public Transform PatchRoot { get; private set; }
        public VoxelPatchExcavationSurface Surface { get; private set; }
        public ExcavationSite Site { get; private set; }
        public float GroundWorldY => PatchRoot != null ? PatchRoot.position.y + config.baseHeight : 0f;
        public bool Ready { get; private set; }
        public string Status { get; private set; } = "starting";
        public double GenerateMs { get; private set; }
        public double LastLatencyMs { get; private set; } = -1;
        public ulong Hash { get; private set; }
        public bool HashFresh { get; private set; }
        public int GcFramesAfterWarmup { get; private set; }
        public int StrokesIssued { get; private set; }
        public bool GrantedTools { get; private set; }
        public int Resets { get; private set; }
        /// <summary>Times the safety net had to rescue the player from below the floor or off the patch.</summary>
        public int MissingGroundEvents { get; private set; }
        /// <summary>Times a finished mesh swap left the player's capsule inside the ground and he was lifted out.</summary>
        public int PushOutEvents { get; private set; }
        public EditResult AimResult { get; private set; }
        public float AimRadius { get; private set; }

        IPlayerRig _rig;
        CharacterController _cc;
        readonly Collider[] _overlap = new Collider[16];
        Vector3 _lastSafe; bool _haveSafe;
        int _seenBatches;
        float _clipFlashUntil;

        // directional add stroke state (no allocation)
        VoxelPatchAddStroke _add;
        Vector2 _mouseAccum;
        bool _smokeAddOverride; bool _smokeHeld; Vector2 _smokeDelta; int _smokeExtrudeSteps;
        DigTool _digTool;
        DepthProbeTool _probe;
        int _siteSerial;
        Recorder _gc;
        int _seenCompleted;
        float _nextStroke, _lastStrokeAt = -10f;
        bool _resetPending;
        readonly List<VoxelEdit> _demo = new List<VoxelEdit>(256);
        int _demoNext;
        float _nextDemo;
        GameObject _preview;
        Material _previewMat;
        GameObject _fallbackMarker;
        readonly StringBuilder _sb = new StringBuilder(512);
        string _readout = "";
        float _readoutAt;
        string _scanText = "";
        float _scanUntil;
        GUIStyle _style;
        Texture2D _bg;
        RaycastHit _aim; bool _aimed;

        void Awake()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            XenoarchRuntime.SuppressSaves = true; // this scene's throw-away session must never touch real save slots
#endif
            if (flatGround && !externalBuild) { config.largeAmplitude = 0f; config.smallAmplitude = 0f; }
            if (!externalBuild) BuildPatch(null, 0, 0, 0f);
            _gc = Recorder.Get("GC.Alloc");
            _gc.enabled = false;
            BuildPreview();
#if UNITY_EDITOR
            // Scripted smoke test (editor tool only): present when Temp/xenoarch_voxelpatch_smoke.flag exists. Never active in normal play.
            if (System.IO.File.Exists("Temp/xenoarch_voxelpatch_smoke.flag")) gameObject.AddComponent<VoxelPatchPlaytestSmoke>();
#endif
        }

        /// <summary>
        /// Phase 1: builds the patch on a sampled ground (patch-local heights, row-major iz * resX + ix, every <paramref name="spacing"/> m).
        /// The host's own transform is the site frame: the patch is centred on it and config.baseHeight lands on its origin.
        /// Blocks once while the patch generates (like a loading screen). Does not move the player.
        /// </summary>
        public void BuildExternal(float[] heights, int resX, int resZ, float spacing)
        {
            if (Patch != null) return;
            BuildPatch(heights, resX, resZ, spacing);
        }

        void BuildPatch(float[] heights, int resX, int resZ, float spacing)
        {
            var go = new GameObject("VoxelPatch Playtest Ground");
            go.transform.SetParent(transform, false);
            // Centre the 32 x 32 m patch on the host (the world origin in the playtest scene) with config.baseHeight at the host's origin.
            go.transform.localPosition = new Vector3(-config.sizeMeters.x * 0.5f, -config.baseHeight, -config.sizeMeters.z * 0.5f);
            go.transform.localRotation = Quaternion.identity;
            PatchRoot = go.transform;
            if (material == null)
            {
                var sh = Shader.Find("Universal Render Pipeline/Lit");
                material = new Material(sh) { name = "VoxelPatch Playtest Ground (runtime)", color = new Color(0.55f, 0.5f, 0.45f) };
            }
            Patch = new VoxelPatch(config, PatchRoot, material, withRenderers: true);
            if (heights != null) Patch.SetHeightGrid(heights, resX, resZ, spacing);
            var sw = Stopwatch.StartNew();
            Patch.BeginGenerate();
            // One-off load wait (like a loading screen): the player must not spawn over missing collision. Strokes never wait.
            while (!Patch.Idle && sw.Elapsed.TotalSeconds < 60)
            {
                Patch.Tick();
                System.Threading.Thread.Sleep(1);
            }
            Physics.SyncTransforms();
            GenerateMs = sw.Elapsed.TotalMilliseconds;
            Ready = Patch.Idle;
            Status = Ready ? "ready" : "patch generation timed out";
            Surface = gameObject.AddComponent<VoxelPatchExcavationSurface>();
            Surface.Bind(Patch);
            Hash = Patch.ComputeVoxelHash(); HashFresh = true;
        }

        void Start()
        {
            _rig = PlayerRigLocator.Find();
            PlacePlayer();
        }

        public Vector3 LocalToWorld(float x, float y, float z) => PatchRoot.TransformPoint(new Vector3(x, y, z));

        public void PlacePlayer()
        {
            if (_rig == null || Patch == null) return;
            var from = LocalToWorld(spawnLocal.x, config.baseHeight + 4f, spawnLocal.y);
            float y = GroundWorldY;
            if (Patch.Raycast(new Ray(from, Vector3.down), 12f, out var h)) y = h.point.y;
            _rig.Teleport(new Vector3(from.x, y + 0.08f, from.z), Quaternion.Euler(0f, spawnYaw, 0f));
        }

        void SetupRealTools()
        {
            var rt = XenoarchRuntime.Instance;
            var session = XenoarchRuntime.Session;
            if (rt == null || session == null || !rt.SessionActive) return;
            _rig = _rig ?? PlayerRigLocator.Find();
            if (_rig == null) return;
            if (grantAllTools && !GrantedTools)
            {
                session.ApplyTestAllLoadout();
                GrantedTools = true;
            }
            if (createDigSite && Site == null) CreateSite(session);
            _setupDone = Site != null || !createDigSite;
        }
        bool _setupDone;
        float _setupGiveUpAt = -1f;

        void CreateSite(DMI.Xenoarch.Core.GameSession session)
        {
            if (session.Artifacts == null || session.Artifacts.Definition(artifactId) == null)
            {
                Status = $"site skipped: artifact '{artifactId}' not found in the item registry";
                Debug.LogWarning("[VoxelPatch Playtest] " + Status);
                CreateFallbackMarker();
                createDigSite = false;
                return;
            }
            var def = ScriptableObject.CreateInstance<ArchaeologicalSiteDefinition>();
            def.hideFlags = HideFlags.DontSave;
            def.SetIdForTooling($"site.voxelpatch_playtest.{++_siteSerial}");
            def.displayName = "Voxel Patch Test Site";
            def.bodyId = "voxelpatch_playtest";
            def.sceneName = gameObject.scene.name;
            var c = LocalToWorld(siteCenterLocal.x, config.baseHeight, siteCenterLocal.y);
            def.position = new Vector3(c.x, GroundWorldY, c.z);
            def.radius = siteRadius;
            def.depth = siteDepth;
            def.cellSize = 0.25f;
            def.difficulty = 1;
            def.artifacts = new List<SiteArtifactSpawn> { new SiteArtifactSpawn { artifactId = artifactId, cell = artifactCell, footprint = 1 } };
            // Start already fenced (pinpointed) so the refined scan works at once: the normal orbital/surface pulse needs galaxy data this scene doesn't have.
            var st = session.Exploration.Site(def.Id);
            st.revealLevel = (int)SiteRevealLevel.Pinpointed;
            st.surfaceScanned = true;
            Site = ExcavationSite.Create(def, GroundWorldY, gameObject.scene);
            Status = $"ready ({(Site.MirrorsToSurface ? "game dig tools mirror into the patch" : "WARNING: site did not bind the patch surface")})";
        }

        void CreateFallbackMarker()
        {
            if (_fallbackMarker != null) return;
            _fallbackMarker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _fallbackMarker.name = "Stand-in deposit marker";
            Destroy(_fallbackMarker.GetComponent<Collider>());
            _fallbackMarker.transform.localScale = Vector3.one * 0.5f;
            _fallbackMarker.transform.position = DepositWorld();
            var m = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { color = new Color(1f, 0.8f, 0.2f) };
            _fallbackMarker.GetComponent<Renderer>().sharedMaterial = m;
        }

        /// <summary>World position of the buried test deposit (the game's find if the site exists, else the stand-in marker spot).</summary>
        public Vector3 DepositWorld()
        {
            if (Site != null && Site.Grid != null)
                foreach (var a in Site.Grid.artifacts) return Site.CellCentre(a.x, a.y, a.z);
            var corner = LocalToWorld(siteCenterLocal.x - siteRadius, config.baseHeight, siteCenterLocal.y - siteRadius);
            return new Vector3(corner.x + (artifactCell.x + 0.5f) * 0.25f, GroundWorldY - (artifactCell.y + 0.5f) * 0.25f, corner.z + (artifactCell.z + 0.5f) * 0.25f);
        }

        bool DepositRecovered()
        {
            if (Site != null && Site.Grid != null) foreach (var a in Site.Grid.artifacts) return a.recovered;
            return false;
        }

        // ------------------------------------------------------------------ frame

        void Update()
        {
            if (Patch == null) return;
            var kb = Keyboard.current; var mouse = Mouse.current;
            if (!_setupDone) { if (_setupGiveUpAt < 0f) _setupGiveUpAt = Time.unscaledTime + 60f; SetupRealTools(); if (!_setupDone && Time.unscaledTime > _setupGiveUpAt) { _setupDone = true; Status = "game session did not start: free dig + stand-in scan only"; CreateFallbackMarker(); } }
            if (_rig != null && _cc == null) _cc = _rig.Root.GetComponent<CharacterController>();
            if (_rig != null && _digTool == null) { _digTool = _rig.Root.GetComponent<DigTool>(); _probe = _rig.Root.GetComponent<DepthProbeTool>(); }

            bool ui = UIState.BlocksGameplay;
            if (!ui && kb != null)
            {
                if (kb.f2Key.wasPressedThisFrame) RequestReset();
                if (kb.f3Key.wasPressedThisFrame) StartDemo();
                if (kb.f4Key.wasPressedThisFrame) StandInScan();
                if (kb.leftBracketKey.wasPressedThisFrame) brushRadius = Mathf.Max(minBrush, brushRadius - 0.1f);
                if (kb.rightBracketKey.wasPressedThisFrame) brushRadius = Mathf.Min(maxBrush, brushRadius + 0.1f);
            }
            if (!ui && mouse != null)
            {
                float sc = mouse.scroll.ReadValue().y;
                if (sc > 0.01f) brushRadius = Mathf.Min(maxBrush, brushRadius + 0.1f);
                else if (sc < -0.01f) brushRadius = Mathf.Max(minBrush, brushRadius - 0.1f);
            }

            bool realToolOut = (_digTool != null && _digTool.Equipped >= 0) || (_probe != null && _probe.Equipped)
                               || (SurfaceScannerTool.Active != null && SurfaceScannerTool.Active.Equipped);
            AimUpdate(realToolOut || ui);
            if (mouse != null && !_smokeAddOverride) _mouseAccum += mouse.delta.ReadValue();

            // ---- measured region: stroke issue + pipeline tick (the experimental code's per-frame main-thread work) ----
            _gc.FilterToCurrentThread();
            _gc.enabled = true;
            if (_resetPending && Patch.Idle) DoReset();
            UpdateProtectZone();
            bool issued = false;
            if (!ui && !realToolOut && !_resetPending && _aimed && (mouse != null || _smokeAddOverride) && Time.unscaledTime >= _nextStroke)
            {
                bool dig = !_smokeAddOverride && mouse != null && mouse.leftButton.isPressed, add = _smokeAddOverride ? _smokeHeld : mouse != null && mouse.rightButton.isPressed;
                if (dig != add)
                {
                    var n = _aim.normal;
                    var p = (Vector3)_aim.point;
                    if (dig) issued = Patch.Dig(PatchRoot.InverseTransformPoint(p - n * (brushRadius * 0.35f)), brushRadius);
                    else issued = AddStroke(p, n);
                    if (Patch.LastEditResult != EditResult.Applied) _clipFlashUntil = Time.unscaledTime + 1.2f;
                    _nextStroke = Time.unscaledTime + 1f / Mathf.Max(1f, strokesPerSecond);
                }
                if (!add) _add.End();
            }
            else
            {
                bool held = _smokeAddOverride ? _smokeHeld : mouse != null && mouse.rightButton.isPressed;
                if (!held || ui || realToolOut) _add.End();
                // The ray can miss once the sculpture sticks out past the patch's silhouette: keep extruding from the tip while RMB is held.
                else if (_add.Active && directionalAdd && !_resetPending && Time.unscaledTime >= _nextStroke)
                {
                    var camT = _rig != null && _rig.ViewCamera != null ? _rig.ViewCamera.transform : null;
                    if (camT != null && (_add.Tip - camT.position).magnitude < reach + 2f)
                    {
                        if (ExtrudeAdd()) issued = true;
                        if (Patch.LastEditResult != EditResult.Applied) _clipFlashUntil = Time.unscaledTime + 1.2f;
                        _nextStroke = Time.unscaledTime + 1f / Mathf.Max(1f, strokesPerSecond);
                    }
                }
            }
            if (_demoNext < _demo.Count && Time.unscaledTime >= _nextDemo && !_resetPending)
            {
                var e = _demo[_demoNext++];
                e.requestTimestamp = Stopwatch.GetTimestamp();
                Patch.Enqueue(e);
                issued = true;
                _nextDemo = Time.unscaledTime + 1f / Mathf.Max(1f, strokesPerSecond);
            }
            if (issued) { StrokesIssued++; _lastStrokeAt = Time.unscaledTime; HashFresh = false; }
            Patch.Tick();
            _gc.enabled = false;
            _gc.CollectFromAllThreads();
            int allocs = _gc.sampleBlockCount;
            SafetyNet(); // outside the measured region: rescue events log a string, which is a one-off allocation, not part of the stroke path
            if (allocs > 0 && StrokesIssued > 5) GcFramesAfterWarmup++;

            // Real-tool strokes are counted by the adapter; keep the "dig activity" clock honest for the hash timing.
            if (Surface != null && Surface.StrokesApplied + Surface.StrokesRefused > _seenSurfaceStrokes) { _seenSurfaceStrokes = Surface.StrokesApplied + Surface.StrokesRefused; _lastStrokeAt = Time.unscaledTime; HashFresh = false; }

            // latency of the most recent finished stroke
            if (Patch.CompletedCount > _seenCompleted) { LastLatencyMs = Patch.CompletedLatencyMs[Patch.CompletedCount - 1]; _seenCompleted = Patch.CompletedCount; }
            if (Patch.CompletedCount > 8000) { Patch.CompletedCount = 0; _seenCompleted = 0; }

            // hash once per burst, when the pipeline is idle and no stroke arrived for half a second
            if (!HashFresh && Patch.Idle && Time.unscaledTime - _lastStrokeAt > 0.5f) { Hash = Patch.ComputeVoxelHash(); HashFresh = true; }

            UpdatePreview(realToolOut || ui);
        }
        long _seenSurfaceStrokes;

        void AimUpdate(bool suppressed)
        {
            _aimed = false;
            if (suppressed || _rig == null || _rig.ViewCamera == null) return;
            var cam = _rig.ViewCamera.transform;
            _aimed = Patch.Raycast(new Ray(cam.position, cam.forward), reach, out _aim);
        }

        // ------------------------------------------------------------------ directional free add (RMB)

        /// <summary>One add stroke tick. The first add of a stroke lands at the ray hit (20% sunk). Later adds continue from the stroke tip
        /// in the direction the pointer moved (camera right/up x mouse delta), or along the surface normal when the pointer is still.</summary>
        bool AddStroke(Vector3 hitWorld, Vector3 hitNormal)
        {
            if (!_add.Active || !directionalAdd)
            {
                _add.Begin(hitWorld, hitNormal);
                _mouseAccum = Vector2.zero;
                return Patch.AddAtSurface(PatchRoot.InverseTransformPoint(hitWorld), PatchRoot.InverseTransformDirection(_add.HitNormal), brushRadius);
            }
            return ExtrudeAdd();
        }

        /// <summary>Place the next add sphere at tip + growth direction * step, where the growth direction comes from the pointer motion.</summary>
        bool ExtrudeAdd()
        {
            Vector2 d = _smokeAddOverride ? _smokeDelta : _mouseAccum;
            _mouseAccum = Vector2.zero;
            var camT = _rig != null && _rig.ViewCamera != null ? _rig.ViewCamera.transform : null;
            if (camT == null) return false;
            _smokeExtrudeSteps++;
            _add.Advance(d, camT.right, camT.up, camT.forward, addStillPixels, brushRadius, addStepFraction, 1f / Mathf.Max(1f, strokesPerSecond), addDirectionSmoothing);
            return Patch.Add(PatchRoot.InverseTransformPoint(_add.Tip), brushRadius);
        }

        

        /// <summary>Smoke test only: pretend RMB is held and the pointer moved by <paramref name="pointerDelta"/> pixels.</summary>
        public void SmokeAddInput(bool overrideInput, bool held, Vector2 pointerDelta)
        {
            _smokeAddOverride = overrideInput; _smokeHeld = held; _smokeDelta = pointerDelta; _mouseAccum = Vector2.zero;
        }
        /// <summary>Smoke test only: run the free-add stroke code directly at a known surface point (no camera aim, no UI state needed), through the
        /// same AddStroke / ExtrudeAdd path the RMB input uses. pointerDelta is the pointer motion in pixels since the previous stroke.</summary>
        public bool SmokeAddStrokeAt(Vector3 hitWorld, Vector3 hitNormal) => AddStroke(hitWorld, hitNormal);
        public bool SmokeExtrudeAdd() => ExtrudeAdd();
        public int SmokeExtrudeSteps => _smokeExtrudeSteps;

        public bool AddStrokeActive => _add.Active;
        public Vector3 AddTipWorld => _add.Tip;
        
        // ------------------------------------------------------------------ reset / demo / scan

        public void RequestReset() { _resetPending = true; _demo.Clear(); _demoNext = 0; }

        void DoReset()
        {
            _resetPending = false;
            Resets++;
            PlacePlayer();                       // out of any pit before the ground is rebuilt
            Patch.BeginGenerate();               // async: old colliders stay until the new ones swap in
            Hash = 0; HashFresh = false; _lastStrokeAt = Time.unscaledTime;
            if (Site != null)
            {
                Destroy(Site.gameObject);
                Site = null;
                if (createDigSite && XenoarchRuntime.Session != null) CreateSite(XenoarchRuntime.Session);
            }
            _scanText = "Patch reset. New buried find placed in the fenced site.";
            _scanUntil = Time.unscaledTime + 4f;
        }

        public void StartDemo()
        {
            if (_resetPending || Patch == null) return;
            _demo.Clear(); _demoNext = 0;
            var L = VoxelPatchScenario.MakeLayout(config);
            AddLine(L.shaftTop, L.shaftBottom, L.shaftRadius, L.step, ActionType.Dig);
            AddLine(L.tunnelStart, L.tunnelEnd, L.tunnelRadius, L.step, ActionType.Dig);
            foreach (var f in L.footholds)
                _demo.Add(new VoxelEdit { center = f, radius = L.footholdRadius, intensity = 1f, action = ActionType.Add, brush = BrushType.Sphere });
            _nextDemo = Time.unscaledTime;
            _scanText = $"Demo: digging a 1.5 m radius shaft at patch centre ({_demo.Count} strokes), then a tunnel along +X. Walk to the patch centre.";
            _scanUntil = Time.unscaledTime + 6f;
        }

        void AddLine(Vector3 a, Vector3 b, float r, float step, ActionType action)
        {
            int n = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(a, b) / step));
            for (int i = 0; i <= n; i++)
                _demo.Add(new VoxelEdit { center = Vector3.Lerp(a, b, i / (float)n), radius = r, intensity = 1f, action = action, brush = BrushType.Sphere });
        }

        /// <summary>Stand-in scanner (used when the real handheld scanner isn't available): range, bearing and depth to the buried test deposit.</summary>
        public void StandInScan()
        {
            if (_rig == null) { _scanText = "STAND-IN SCAN: no player."; _scanUntil = Time.unscaledTime + 4f; return; }
            if (DepositRecovered()) { _scanText = "STAND-IN SCAN: the test deposit is recovered."; _scanUntil = Time.unscaledTime + 4f; return; }
            var d = DepositWorld();
            var me = _rig.Root.position;
            var to = d - me;
            float horiz = new Vector2(to.x, to.z).magnitude;
            float depth = Mathf.Max(0f, GroundWorldY - d.y);
            float yaw = _rig.ViewCamera != null ? _rig.ViewCamera.transform.eulerAngles.y : _rig.Root.eulerAngles.y;
            float rel = Mathf.DeltaAngle(yaw, Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg);
            string dir = Mathf.Abs(rel) < 20f ? "ahead" : Mathf.Abs(rel) > 160f ? "behind" : rel > 0f ? (rel < 70f ? "ahead-right" : rel < 110f ? "right" : "behind-right") : (rel > -70f ? "ahead-left" : rel > -110f ? "left" : "behind-left");
            float signal = Mathf.Clamp01(1f - to.magnitude / 25f);
            _scanText = $"STAND-IN SCAN: deposit {horiz:0.0} m {dir}, about {depth:0.0} m down, signal {Mathf.RoundToInt(signal * 100f)}%";
            _scanUntil = Time.unscaledTime + 6f;
        }

        // ------------------------------------------------------------------ brush preview + readout

        void BuildPreview()
        {
            _preview = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _preview.name = "Free dig brush preview";
            Destroy(_preview.GetComponent<Collider>());
            var sh = Shader.Find("Sprites/Default");
            _previewMat = new Material(sh) { color = new Color(0.25f, 0.9f, 1f, 0.3f) };
            var r = _preview.GetComponent<Renderer>();
            r.sharedMaterial = _previewMat; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
            _preview.transform.SetParent(transform, false);
            _preview.SetActive(false);
        }

        void UpdatePreview(bool suppressed)
        {
            bool add = false;
            var mouse = Mouse.current;
            if (_smokeAddOverride) add = _smokeHeld; else if (mouse != null) add = mouse.rightButton.isPressed;
            // While a directional add stroke is running, the preview sits at the stroke tip (where the next sphere goes), not at the ray hit.
            bool atTip = add && directionalAdd && _add.Active && !suppressed;
            bool show = !suppressed && (_aimed || atTip);
            if (_preview.activeSelf != show) _preview.SetActive(show);
            if (!show) { AimResult = EditResult.Applied; return; }
            var n = _aimed ? _aim.normal : _add.HitNormal;
            var hit = _aimed ? (Vector3)_aim.point : _add.Tip;
            Vector3 where = atTip ? _add.Tip : hit;
            // What the guard would do to the stroke aimed at (same maths as the real stroke).
            // the first add of a stroke is sunk 20%; continuation spheres are centred on the tip
            Vector3 c = add && !_add.Active ? hit - n * (brushRadius * VoxelPatch.AddSinkFraction)
                      : add ? where : hit - n * (brushRadius * 0.35f);
            var e = new VoxelEdit { center = PatchRoot.InverseTransformPoint(c), radius = brushRadius, intensity = 1f, action = add ? ActionType.Add : ActionType.Dig, brush = BrushType.Sphere };
            var res = Patch.Guard(ref e);
            AimResult = res; AimRadius = e.radius;
            _preview.transform.position = where;
            float shown = res == EditResult.Clipped ? e.radius : brushRadius;
            _preview.transform.localScale = Vector3.one * (shown * 2f);
            Color col = res == EditResult.Rejected ? new Color(1f, 0.2f, 0.2f, 0.4f)
                      : res == EditResult.Clipped ? new Color(1f, 0.65f, 0.1f, 0.45f)
                      : add ? new Color(0.4f, 1f, 0.4f, 0.3f) : new Color(0.25f, 0.9f, 1f, 0.3f);
            _previewMat.color = col;
        }

        // ------------------------------------------------------------------ buffer ring + safety net

        /// <summary>Tells the patch where the player's capsule is: strokes are clipped to stay outside it plus the ring.</summary>
        void UpdateProtectZone()
        {
            if (!bufferRingEnabled || _cc == null || !_cc.enabled) { Patch.ClearProtectZone(); return; }
            CapsuleEnds(_cc, 0f, out var a, out var b, out float r);
            Patch.SetProtectZone(a, b, r + bufferRingMeters);
        }

        static void CapsuleEnds(CharacterController cc, float shrink, out Vector3 a, out Vector3 b, out float r)
        {
            var t = cc.transform; var ls = t.lossyScale;
            float rs = cc.radius * Mathf.Max(Mathf.Abs(ls.x), Mathf.Abs(ls.z));
            float hs = cc.height * Mathf.Abs(ls.y);
            var centre = t.TransformPoint(cc.center);
            float half = Mathf.Max(0f, hs * 0.5f - rs);
            var up = t.up;
            a = centre - up * half; b = centre + up * half; r = rs - shrink;
        }

        void SafetyNet()
        {
            if (!recoverPlayer || _rig == null || _cc == null || !_cc.enabled || Patch == null || !Ready || _resetPending) return;
            var pos = _rig.Root.position;
            var l = PatchRoot.InverseTransformPoint(pos);
            var size = config.sizeMeters;
            bool outside = l.x < -1f || l.x > size.x + 1f || l.z < -1f || l.z > size.z + 1f;
            bool below = offPatchIsGround
                // On a planet: under the patch floor while over the patch, or far below the site anywhere (the planet's own ground failed).
                ? (!outside && l.y < Mathf.Max(0.25f, config.solidFloorMeters - 0.25f)) || l.y < -20f
                : l.y < Mathf.Max(0.25f, config.solidFloorMeters - 0.25f) || (outside && l.y < config.baseHeight - 2f);
            if (below) { RecoverPlayer(pos); return; }
            if (!outside && _cc.isGrounded) { _lastSafe = pos; _haveSafe = true; }
            if (Patch.BatchesCompleted != _seenBatches) { _seenBatches = Patch.BatchesCompleted; PushOutIfBuried(); }
        }

        /// <summary>Missing-ground event: he is under the floor or off the patch. Put him back on the surface at his last safe spot.</summary>
        void RecoverPlayer(Vector3 from)
        {
            MissingGroundEvents++;
            Vector3 target = _haveSafe ? _lastSafe : LocalToWorld(spawnLocal.x, config.baseHeight, spawnLocal.y);
            var top = new Vector3(target.x, PatchRoot.position.y + config.sizeMeters.y + 4f, target.z);
            Vector3 dest;
            if (Patch.Raycast(new Ray(top, Vector3.down), config.sizeMeters.y + 8f, out var h)) dest = h.point + Vector3.up * 0.08f;
            else
            {
                var sp = LocalToWorld(spawnLocal.x, config.baseHeight + 4f, spawnLocal.y);
                dest = Patch.Raycast(new Ray(sp, Vector3.down), 12f, out var h2) ? h2.point + Vector3.up * 0.08f : new Vector3(sp.x, GroundWorldY + 0.08f, sp.z);
            }
            _rig.Teleport(dest, _rig.Root.rotation);
            Debug.LogWarning($"[VoxelPatch Playtest] MISSING GROUND event #{MissingGroundEvents}: player was at world {from} (patch-local y {PatchRoot.InverseTransformPoint(from).y:0.00} m); put back on the surface at {dest}.");
            _scanText = $"Missing ground detected (event #{MissingGroundEvents}): you were put back on the surface.";
            _scanUntil = Time.unscaledTime + 5f;
        }

        /// <summary>After a mesh swap, if the new ground overlaps his capsule (a stroke that finished after he walked into it), lift him out.</summary>
        void PushOutIfBuried()
        {
            CapsuleEnds(_cc, 0.02f, out var a, out var b, out float r);
            float lifted = 0f;
            for (int i = 0; i < 30; i++)
            {
                int n = Physics.OverlapCapsuleNonAlloc(a, b, r, _overlap, ~0, QueryTriggerInteraction.Ignore);
                bool hit = false;
                for (int k = 0; k < n && !hit; k++) if (Patch.Owns(_overlap[k])) hit = true;
                if (!hit) break;
                a += Vector3.up * 0.1f; b += Vector3.up * 0.1f; lifted += 0.1f;
            }
            if (lifted > 0f)
            {
                PushOutEvents++;
                _rig.Teleport(_rig.Root.position + Vector3.up * lifted, _rig.Root.rotation);
                Debug.LogWarning($"[VoxelPatch Playtest] player capsule was inside the new ground after a mesh swap; lifted {lifted:0.0} m (push-out #{PushOutEvents}).");
            }
        }

        void OnGUI()
        {
            if (Patch == null) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label) { fontSize = 13, richText = false, wordWrap = false };
                _style.normal.textColor = Color.white;
                _bg = new Texture2D(1, 1); _bg.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.55f)); _bg.Apply();
            }
            if (Time.unscaledTime - _readoutAt > 0.25f)
            {
                _readoutAt = Time.unscaledTime;
                _sb.Clear();
                _sb.Append(title).Append("   ").Append(Status).Append('\n');
                _sb.Append("Free dig: LMB dig, RMB add, wheel or [ ] size ").Append(brushRadius.ToString("0.0")).Append(" m   F2 reset   F3 shaft+tunnel demo   F4 stand-in scan\n");
                _sb.Append("Real tools: 1 scanner (hold 1 in the fence = refined), 2-5 dig tools (inside the fence), F lamp. Free dig works when no tool is out.\n");
                _sb.Append("Last stroke to mesh+collider: ").Append(LastLatencyMs < 0 ? "n/a" : LastLatencyMs.ToString("0.0")).Append(" ms   voxel hash ")
                   .Append(HashFresh ? Hash.ToString("X16") : "(updating)").Append("   GC frames after warm-up: ").Append(GcFramesAfterWarmup)
                   .Append("   pending ").Append(Patch.PendingEdits).Append('\n');
                _sb.Append("Buffer ring ").Append(bufferRingEnabled ? "on (+" + bufferRingMeters.ToString("0.00") + " m)" : "OFF")
                   .Append("   strokes clipped ").Append(Patch.ClippedEdits).Append(", refused ").Append(Patch.RejectedEdits)
                   .Append("   missing-ground events ").Append(MissingGroundEvents).Append("   push-outs ").Append(PushOutEvents);
                if (Time.unscaledTime < _clipFlashUntil || AimResult != EditResult.Applied)
                    _sb.Append(AimResult == EditResult.Rejected ? "   [aimed stroke blocked: too close to you]" : AimResult == EditResult.Clipped ? "   [aimed stroke clipped to r " + AimRadius.ToString("0.00") + " m]" : "");
                _sb.Append('\n');
                if (extraReadout != null) { string x = null; try { x = extraReadout(); } catch (System.Exception) { } if (!string.IsNullOrEmpty(x)) _sb.Append(x).Append('\n'); }
                if (Time.unscaledTime < _scanUntil) _sb.Append(_scanText);
                _readout = _sb.ToString();
            }
            float hgt = extraReadout != null ? 126f : 108f;
            var r = new Rect(10, 10, 980, hgt);
            GUI.DrawTexture(r, _bg);
            GUI.Label(new Rect(16, 12, 970, hgt - 2f), _readout, _style);
        }

        void OnDestroy()
        {
            if (_gc != null) _gc.enabled = false;
            if (Patch != null) { Patch.Dispose(); Patch = null; }
        }

        // ------------------------------------------------------------------ smoke test API (editor harness)

        public int ReadinessFlags => (Ready ? 1 : 0) | (_setupDone ? 2 : 0) | (Site != null ? 4 : 0) | (GrantedTools ? 8 : 0);
        public bool SetupDone => _setupDone;
        public IPlayerRig Rig => _rig;
        public bool FreeDigStrokeAt(Vector3 worldPoint, Vector3 normal, float radius, bool add)
        {
            bool ok = add
                ? Patch.AddAtSurface(PatchRoot.InverseTransformPoint(worldPoint), PatchRoot.InverseTransformDirection(normal), radius)
                : Patch.Dig(PatchRoot.InverseTransformPoint(worldPoint - normal * (radius * 0.35f)), radius);
            if (ok) { StrokesIssued++; _lastStrokeAt = Time.unscaledTime; HashFresh = false; }
            return ok;
        }
    }
}
