using System;
using System.Collections;
using System.IO;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Scenes;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using GSC = UnityEngine.Experimental.Rendering.GraphicsStateCollection;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace DMI.Xenoarch.SpaceFlight
{
    public enum SpaceWarmMode { Off = 0, HiddenRender = 1, PsoCollection = 2, Both = 3 }
    public enum SpacePsoSource { Auto = 0, GraphicsStateCollection = 1, ShaderVariantCollection = 2 }

    /// <summary>Startup warmup for the first 1P -> 3P switch (D3D12 PSO / shader-variant compile + the 3P copy build).
    /// Lives on SpaceFlightSettings.warmup.</summary>
    [Serializable]
    public sealed class SpaceWarmupSettings
    {
        [Tooltip("Master switch. Off = no warmup, no gate on the loading screen, no PSO playback (tracing still follows its own toggle).")]
        public bool enabled = true;
        [Tooltip("HiddenRender: build the 3P ship copy and draw it once, hidden, under the loading screen with the 3P lighting state (star as main light + shadows, fill light).  PsoCollection: replay a recorded .graphicsstate asset at boot (async).  Both = both.")]
        public SpaceWarmMode mode = SpaceWarmMode.Both;
        [Tooltip("Frames the hidden render block runs (the copy is shown, drawn to a tiny RenderTexture and hidden again inside one frame, so nothing is ever visible).")]
        [Range(1, 30)] public int warmFrames = 2;
        [Tooltip("Camera renders per frame in the hidden block.")]
        [Range(1, 6)] public int rendersPerFrame = 1;
        [Tooltip("Width (px) of the hidden render target (16:9). Tiny is fine: PSOs depend on formats and MSAA, not size.")]
        [Range(32, 1024)] public int renderTextureWidth = 192;
        [Tooltip("Also simulate the copy's particle systems (thruster FX) for a moment so their materials draw once.")]
        public bool warmParticles = true;
        [Tooltip("On: the hidden warm runs only behind the loading screen (ship scene load). The first R still runs it as a safety net if it has not happened yet.")]
        public bool onlyBehindLoadingScreen = true;
        [Tooltip("Longest the loading screen is held for the warmup (s). Bounded so it can never hang a load.")]
        [Range(1f, 60f)] public float maxWaitSeconds = 15f;
        [Tooltip("Logs [SpaceWarm] timings (copy build, each hidden block, PSO warm, first real 3P switch frames).")]
        public bool logTimings = true;

        [Header("Extreme (stress / Studio pass)")]
        [Tooltip("Use the extreme values below instead of the normal ones.")]
        public bool useExtreme = false;
        [Range(1, 30)] public int extremeWarmFrames = 12;
        [Range(1, 6)] public int extremeRendersPerFrame = 3;
        [Range(32, 1024)] public int extremeRenderTextureWidth = 640;

        [Header("PSO collection (GraphicsStateCollection)")]
        [Tooltip("Auto: use the recorded .graphicsstate for this graphics API if it exists, else the ShaderVariantCollection fallback.")]
        public SpacePsoSource psoSource = SpacePsoSource.Auto;
        [Tooltip("Base name. The asset is Resources/Shaders/<name>_<GraphicsAPI>.graphicsstate (for example XenoarchSpaceViews_Direct3D12).")]
        public string collectionName = "XenoarchSpaceViews";
        [Tooltip("Warm the collection on worker threads (WarmUp returns a JobHandle) instead of blocking.")]
        public bool psoWarmAsync = true;
        [Tooltip("DEV: record PSOs this session into the collection file (appends to an existing one). Editor also has Tools > Xenoarch > Rendering > Record Space PSO Trace. Dev builds only outside the Editor.")]
        public bool psoTrace = false;
        [Tooltip("EDITOR: when no .graphicsstate exists yet for this graphics API, record one automatically this Play session (saved on stop). Off = only the toggle / psoTrace record.")]
        public bool autoTraceWhenMissing = true;

        public int EffectiveFrames => useExtreme ? extremeWarmFrames : warmFrames;
        public int EffectiveRenders => useExtreme ? extremeRendersPerFrame : rendersPerFrame;
        public int EffectiveRtWidth => useExtreme ? extremeRenderTextureWidth : renderTextureWidth;
        public bool HasHidden => enabled && ((int)mode & (int)SpaceWarmMode.HiddenRender) != 0;
        public bool HasPso => enabled && ((int)mode & (int)SpaceWarmMode.PsoCollection) != 0;
    }

    /// <summary>
    /// Kills the first-use hitch of the 3P chase view. The space scene, the 3P ship copy, the star light and the fill light
    /// do not exist until the first flight, so the first V used to pay for: Instantiate + cabin strip of the copy, the first
    /// draw of every copy material / thruster FX (D3D12 compiles a PSO per variant + render state), the star's shadow pass
    /// with the star as the main light, and the fill point light's additional-light variants.
    /// (1) Hidden render: behind the ship scene's loading screen the space view is briefly built (dev preview path), the copy is
    ///     built, then shown + lit exactly like 3P and drawn to a tiny RenderTexture by a throwaway camera, all inside one frame,
    ///     then everything is restored and the space view dropped again. Never visible. Falls back to the same hidden draw at the
    ///     first R if the load-time pass did not run.
    /// (2) PSO collection: replays a recorded Resources/Shaders/*.graphicsstate at boot (async), or a ShaderVariantCollection.
    ///     A dev trace mode records that file.
    /// Nothing is saved to the game; no scenes or prefabs are touched.
    /// </summary>
    public sealed class SpaceViewWarmup : MonoBehaviour
    {
        const string TraceEditorPref = "xa.space.psoTrace";
        const string SvcResource = "Shaders/XenoarchSpaceVariants";

        static SpaceViewWarmup _inst;
        static bool s_hiddenDone;
        static SpaceFlightSettings S => SpaceFlightSettings.Active;
        static SpaceFlightDirector D => SpaceFlightDirector.Instance;

        bool _running; float _runStart; int _attempts;
        float _wantSince = -1f;

        JobHandle _psoHandle; bool _psoStarted, _psoDone; float _psoStart; GSC _psoColl;
        ShaderVariantCollection _svc; bool _svcActive;

        GSC _trace; string _tracePath;

        GameObject _camGo; Camera _cam; RenderTexture _rt;

        bool _vSeen; int _vFrames; float _vWorst;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _inst = null; s_hiddenDone = false; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (_inst != null) return;
            var go = new GameObject("[Xenoarch Space View Warmup]");
            DontDestroyOnLoad(go);
            go.AddComponent<SpaceViewWarmup>();
        }

        void Awake()
        {
            if (_inst != null && _inst != this) { Destroy(gameObject); return; }
            _inst = this;
            if (!SceneLoader.ReadyGates.Contains(BusyStatus)) SceneLoader.ReadyGates.Add(BusyStatus);
            var s = S;
            var w = s != null ? s.warmup : null;
            if (w == null) return;
            if (TraceWanted(w)) StartTrace(w);
            else if (w.HasPso) StartPsoPlayback(w);
        }

        void OnDestroy() { if (_inst == this) _inst = null; DisposeWarmCamera(); }

        void OnApplicationQuit() { SaveTrace(false); }

        // ------------------------------------------------------------------ gate (loading screen)

        static string BusyStatus() => _inst != null ? _inst.GateStatus() : null;

        string GateStatus()
        {
            var s = S; var w = s != null ? s.warmup : null;
            if (w == null || !w.enabled) return null;
            if (_psoStarted && !_psoDone && Time.realtimeSinceStartup - _psoStart < w.maxWaitSeconds) return "Warming graphics states";
            if (_running && Time.realtimeSinceStartup - _runStart < w.maxWaitSeconds + 5f) return "Warming ship exterior view";
            if (WantsLoadWarm(w))
            {
                if (_wantSince < 0f) _wantSince = Time.realtimeSinceStartup;
                if (Time.realtimeSinceStartup - _wantSince < w.maxWaitSeconds) return "Preparing ship exterior view";
            }
            return null;
        }

        bool WantsLoadWarm(SpaceWarmupSettings w)
        {
            if (!w.HasHidden || s_hiddenDone || _running || _attempts >= 2) return false;
            var d = D; var session = XenoarchRuntime.Session;
            if (d == null || session == null || !session.AboardShip || !SceneLoader.Busy) return false;
            return SceneManager.GetActiveScene().name == SceneNames.ShipStarter && !d.SpaceViewShown;
        }

        // ------------------------------------------------------------------ per frame

        void Update()
        {
            var s = S; var w = s != null ? s.warmup : null;
            TickPso(w);
            TickFirstSwitch(w);
            if (w == null || !w.HasHidden || _running || s_hiddenDone) return;
            var d = D;
            if (d == null) return;
            if (WantsLoadWarm(w)) { _wantSince = -1f; StartCoroutine(RunAtLoad(d, s, w)); return; }
            // Safety net: the space view is up for real (first R) and the copy was never warmed: do it now, before any V.
            var rig = d.CameraRig;
            if (d.SpaceViewShown && rig != null && rig.Bound && d.Origin != null && _attempts < 2)
            {
                if (rig.ThirdPerson || rig.ViewBlending) { s_hiddenDone = true; return; }   // already paying for it for real
                StartCoroutine(RunInPlace(d, s, w));
            }
        }

        // ------------------------------------------------------------------ hidden render

        IEnumerator RunAtLoad(SpaceFlightDirector d, SpaceFlightSettings s, SpaceWarmupSettings w)
        {
            _running = true; _runStart = Time.realtimeSinceStartup; _attempts++;
            bool prevPreview = d.PreviewSpaceView;
            d.PreviewSpaceView = true;   // dev preview path: builds the space view without touching the saved ship state
            float t0 = Time.realtimeSinceStartup;
            while (!(d.SpaceViewShown && d.CameraRig != null && d.CameraRig.Bound && d.Origin != null))
            {
                if (Time.realtimeSinceStartup - t0 > w.maxWaitSeconds) { Log(w, "space view did not come up in time; load-time warm skipped."); d.PreviewSpaceView = prevPreview; _running = false; yield break; }
                yield return null;
            }
            yield return null;   // let Park + the rig's first LateUpdate settle
            yield return DoWarm(d, s, w);
            d.PreviewSpaceView = prevPreview;   // Director.Update drops the space view again next frame if nothing else wants it
            _running = false;
        }

        IEnumerator RunInPlace(SpaceFlightDirector d, SpaceFlightSettings s, SpaceWarmupSettings w)
        {
            _running = true; _runStart = Time.realtimeSinceStartup; _attempts++;
            yield return DoWarm(d, s, w);
            _running = false;
        }

        IEnumerator DoWarm(SpaceFlightDirector d, SpaceFlightSettings s, SpaceWarmupSettings w)
        {
            var total = Stopwatch.StartNew();
            var b = d.Builder;
            if (b == null) yield break;
            var sw = Stopwatch.StartNew();
            Transform copy = null;
            try { copy = b.EnsureShipModel(s); } catch (Exception e) { Debug.LogException(e); }
            double buildMs = sw.Elapsed.TotalMilliseconds;
            if (copy == null) { Log(w, "no 3P ship prefab; hidden warm skipped."); yield break; }
            Log(w, $"3P copy ready in {buildMs:0.0} ms (built before any V).");
            yield return null;   // spread: the copy build gets its own frame

            int frames = Mathf.Max(1, w.EffectiveFrames);
            int ok = 0;
            for (int f = 0; f < frames; f++)
            {
                d = D; if (d == null || d.Builder != b) break;
                sw.Restart();
                bool done = false;
                try { done = WarmBlock(d, s, w); } catch (Exception e) { Debug.LogException(e); }
                if (!done) break;
                ok++;
                Log(w, $"hidden render block {f + 1}/{frames} x{w.EffectiveRenders} in {sw.Elapsed.TotalMilliseconds:0.0} ms.");
                yield return null;
            }
            DisposeWarmCamera();
            // Editor: give the async shader compiler time to finish what those draws asked for (bounded).
            float t0 = Time.realtimeSinceStartup;
            while (ShaderPrewarm.AnythingCompiling && Time.realtimeSinceStartup - t0 < w.maxWaitSeconds) yield return null;
            if (ok > 0) s_hiddenDone = true;
            Log(w, $"hidden warm done: {ok}/{frames} blocks, total {total.Elapsed.TotalMilliseconds:0} ms (compiler idle: {!ShaderPrewarm.AnythingCompiling}).");
        }

        /// <summary>One synchronous block: show the copy, set the 3P lighting state, render a throwaway camera to a tiny RT, restore. Never spans a frame.</summary>
        bool WarmBlock(SpaceFlightDirector d, SpaceFlightSettings s, SpaceWarmupSettings w)
        {
            var b = d.Builder; var rig = d.CameraRig; var o = d.Origin;
            if (b == null || rig == null || o == null || rig.SpaceCamera == null || b.ShipModel == null) return false;
            var copy = b.ShipModel;
            if (rig.ThirdPerson || rig.ViewBlending || copy.gameObject.activeSelf) return false;   // the real 3P is using it
            if (!EnsureWarmCamera(rig, s, w)) return false;

            var cam3 = s.cameras;
            var star = b.StarLight;
            var sunBefore = RenderSettings.sun;
            Light fill = null; bool fillBefore = false;
            var fillT = copy.Find("Exterior Fill Light");
            if (fillT != null) { fill = fillT.GetComponent<Light>(); if (fill != null) fillBefore = fill.enabled; }

            // pose the copy where the real chase camera would see it
            b.PoseShipModel(o.FocusWorld, o.FocusRotation, Quaternion.identity);
            var shipRot = o.FocusRotation;
            var pivot = o.FocusWorld + shipRot * b.ShipViewCenter;
            float r = Mathf.Max(1f, b.ShipViewRadius);
            var steps = cam3.thirdPersonZoomSteps;
            float dist = steps != null && steps.Length > 0 ? steps[Mathf.Clamp(cam3.thirdPersonStartStep, 0, steps.Length - 1)] : r * 2.5f;
            dist = Mathf.Clamp(dist, 1.3f * r, Mathf.Max(8f * r, 1.3f * r));
            var camRot = shipRot * Quaternion.Euler(cam3.thirdPersonPitch, 0f, 0f);
            var camPos = pivot + camRot * new Vector3(0f, dist * cam3.thirdPersonHeight, -dist);
            _cam.transform.SetPositionAndRotation(camPos, Quaternion.LookRotation(pivot - camPos, shipRot * Vector3.up));
            _cam.fieldOfView = cam3.thirdPersonFov;
            _cam.nearClipPlane = rig.SpaceCamera.nearClipPlane;
            _cam.farClipPlane = rig.SpaceCamera.farClipPlane;

            try
            {
                copy.gameObject.SetActive(true);
                if (star != null) RenderSettings.sun = star;                       // star = main light (no shadows)
                if (fill != null) fill.enabled = true;                              // additional-light variants
                if (w.warmParticles)
                    foreach (var ps in copy.GetComponentsInChildren<ParticleSystem>(true))
                        if (ps != null) ps.Simulate(0.5f, true, true, false);
                int n = Mathf.Max(1, w.EffectiveRenders);
                for (int i = 0; i < n; i++) SubmitWarmRender();
            }
            finally
            {
                if (w.warmParticles)
                    foreach (var ps in copy.GetComponentsInChildren<ParticleSystem>(true))
                        if (ps != null) ps.Clear(true);
                if (fill != null) fill.enabled = fillBefore;
                RenderSettings.sun = sunBefore;
                copy.gameObject.SetActive(false);
            }
            return true;
        }

        void SubmitWarmRender()
        {
            var req = new UniversalRenderPipeline.SingleCameraRequest { destination = _rt };
            if (RenderPipeline.SupportsRenderRequest(_cam, req)) RenderPipeline.SubmitRenderRequest(_cam, req);
            else _cam.Render();
        }

        bool EnsureWarmCamera(SpaceCameraRig rig, SpaceFlightSettings s, SpaceWarmupSettings w)
        {
            if (_cam != null && _rt != null) return true;
            DisposeWarmCamera();
            var src = rig.SpaceCamera;
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            int width = Mathf.Clamp(w.EffectiveRtWidth, 32, 1024);
            int height = Mathf.Max(18, Mathf.RoundToInt(width * 9f / 16f));
            int msaa = asset != null ? Mathf.Max(1, asset.msaaSampleCount) : 1;
            _rt = new RenderTexture(width, height, 24, src.allowHDR ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default)
            { name = "SpaceWarmRT", hideFlags = HideFlags.DontSave, antiAliasing = msaa };
            _rt.Create();
            _camGo = new GameObject("[Xenoarch Space Warm Camera]") { hideFlags = HideFlags.HideAndDontSave };
            _camGo.layer = src.gameObject.layer;
            _cam = _camGo.AddComponent<Camera>();
            _cam.enabled = false;                                   // only ever rendered by request, never by the loop
            _cam.cullingMask = 1 << s.general.spaceLayer;
            _cam.clearFlags = CameraClearFlags.Skybox;
            _cam.allowHDR = src.allowHDR;
            _cam.allowMSAA = src.allowMSAA;
            _cam.targetTexture = _rt;
            var sky = _camGo.AddComponent<Skybox>();
            var milky = SpaceCameraRig.ResolveMilkyWaySky();
            if (milky != null) sky.material = milky;
            var data = _cam.GetUniversalAdditionalCameraData();
            var srcData = src.GetUniversalAdditionalCameraData();
            data.renderType = CameraRenderType.Base;
            data.renderPostProcessing = true;
            data.renderShadows = false;                             // the real 3P camera has no exterior shadows (t1208u)
            if (srcData != null) { data.volumeLayerMask = srcData.volumeLayerMask; data.volumeTrigger = srcData.volumeTrigger != null ? srcData.volumeTrigger : src.transform; }
            return true;
        }

        void DisposeWarmCamera()
        {
            if (_cam != null) _cam.targetTexture = null;
            if (_camGo != null) Destroy(_camGo);
            if (_rt != null) { _rt.Release(); Destroy(_rt); }
            _camGo = null; _cam = null; _rt = null;
        }

        // ------------------------------------------------------------------ PSO playback

        void StartPsoPlayback(SpaceWarmupSettings w)
        {
            string api = SystemInfo.graphicsDeviceType.ToString();
            bool modern = SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal;
            GSC coll = null;
            if (w.psoSource != SpacePsoSource.ShaderVariantCollection) coll = LoadCollection(w);
            if (coll != null && (modern || w.psoSource == SpacePsoSource.GraphicsStateCollection))
            {
                _psoColl = coll; _psoStart = Time.realtimeSinceStartup; _psoStarted = true;
                try
                {
                    _psoHandle = coll.WarmUp();
                    if (!w.psoWarmAsync) { _psoHandle.Complete(); _psoDone = true; Log(w, $"PSO collection warmed (sync) in {(Time.realtimeSinceStartup - _psoStart) * 1000f:0} ms."); }
                    else Log(w, $"PSO collection warm-up started (async): {coll.variantCount} variants, {coll.totalGraphicsStateCount} graphics states ({api}).");
                }
                catch (Exception e) { Debug.LogException(e); _psoDone = true; }
                return;
            }
            var svc = Resources.Load<ShaderVariantCollection>(SvcResource);
            if (svc != null && w.psoSource != SpacePsoSource.GraphicsStateCollection)
            {
                _svc = svc; _svcActive = true; _psoStarted = true; _psoStart = Time.realtimeSinceStartup;
                Log(w, $"no .graphicsstate for {api}; warming ShaderVariantCollection '{SvcResource}' ({svc.variantCount} variants) progressively.");
                return;
            }
            Log(w, $"no recorded PSO collection for {api} (record one: Tools > Xenoarch > Rendering > Record Space PSO Trace); hidden render warm only.");
        }

        GSC LoadCollection(SpaceWarmupSettings w)
        {
            string name = CollectionFileName(w);
            try
            {
                var asset = Resources.Load<GSC>("Shaders/" + name);
                if (asset != null) return asset;
                string p = Path.Combine(Application.streamingAssetsPath, name + ".graphicsstate");
                if (File.Exists(p)) return new GSC(p);
            }
            catch (Exception e) { Debug.LogException(e); }
            return null;
        }

        void TickPso(SpaceWarmupSettings w)
        {
            if (_psoStarted && !_psoDone)
            {
                if (_psoColl != null)
                {
                    if (_psoHandle.IsCompleted)
                    {
                        _psoHandle.Complete(); _psoDone = true;
                        if (w != null) Log(w, $"PSO collection warmed in {(Time.realtimeSinceStartup - _psoStart) * 1000f:0} ms ({_psoColl.completedWarmupCount} states).");
                    }
                }
                else if (_svcActive && _svc != null)
                {
                    if (_svc.isWarmedUp) { _psoDone = true; if (w != null) Log(w, "ShaderVariantCollection warmed."); }
                    else _svc.WarmUpProgressively(SceneLoader.Busy ? 16 : 4);
                }
                else _psoDone = true;
            }
        }

        // ------------------------------------------------------------------ first real 3P switch telemetry

        // t1216u: both directions are measured over a 1.5 s window (the blend swaps the views ~0.2 s in), plus a hitch log.
        bool _bSeen, _bDone; int _bFrames; float _bWorst, _vStart, _bStart; int _vGc0, _bGc0;
        const float SwitchWindow = 1.5f, HitchMs = 200f;

        void TickFirstSwitch(SpaceWarmupSettings w)
        {
            var d = D; var rig = d != null ? d.CameraRig : null;
            if (rig == null) return;
            float dt = Time.unscaledDeltaTime, now = Time.realtimeSinceStartup;
            bool third = rig.ThirdPerson || (rig.ViewBlending && rig.BlendToThird);
            if (d.SpaceViewShown && dt * 1000f >= HitchMs && w != null && w.logTimings)
                Log(w, $"hitch {dt * 1000f:0} ms (3P={rig.ThirdPerson} blending={rig.ViewBlending} toThird={rig.BlendToThird} compiling={ShaderPrewarm.AnythingCompiling} gc0={GC.CollectionCount(0)} frame={Time.frameCount}).");
            if (third && !_vSeen) { _vSeen = true; _vFrames = 0; _vWorst = 0f; _vStart = now; _vGc0 = GC.CollectionCount(0); }
            if (_vSeen && _vFrames >= 0)
            {
                _vFrames++; _vWorst = Mathf.Max(_vWorst, dt);
                if (_vFrames >= 10 && now - _vStart >= SwitchWindow)
                {
                    if (w != null) Log(w, $"first real 3P switch: worst frame {_vWorst * 1000f:0.0} ms over {_vFrames} frames / {(now - _vStart):0.0} s (hidden warm {(s_hiddenDone ? "ran" : "did NOT run")}, gc0 +{GC.CollectionCount(0) - _vGc0}).");
                    _vFrames = -1;   // done
                }
                return;
            }
            if (_vSeen && !_bSeen && !rig.BlendToThird && (rig.ViewBlending || !rig.ThirdPerson)) { _bSeen = true; _bFrames = 0; _bWorst = 0f; _bStart = now; _bGc0 = GC.CollectionCount(0); }
            if (_bSeen && !_bDone)
            {
                _bFrames++; _bWorst = Mathf.Max(_bWorst, dt);
                if (_bFrames >= 10 && now - _bStart >= SwitchWindow)
                {
                    _bDone = true;
                    if (w != null) Log(w, $"first real 3P->1P switch: worst frame {_bWorst * 1000f:0.0} ms over {_bFrames} frames / {(now - _bStart):0.0} s (gc0 +{GC.CollectionCount(0) - _bGc0}).");
                }
            }
        }

        // ------------------------------------------------------------------ PSO tracing (dev)

        public static bool TraceActive => _inst != null && _inst._trace != null;

        static string CollectionFileName(SpaceWarmupSettings w) => $"{(string.IsNullOrEmpty(w.collectionName) ? "XenoarchSpaceViews" : w.collectionName)}_{SystemInfo.graphicsDeviceType}";

        static bool TraceWanted(SpaceWarmupSettings w)
        {
#if UNITY_EDITOR
            if (w.psoTrace || UnityEditor.EditorPrefs.GetBool(TraceEditorPref, false)) return true;
            return w.autoTraceWhenMissing && !File.Exists(Path.Combine(Application.dataPath, "_Project/Resources/Shaders", CollectionFileName(w) + ".graphicsstate"));
#else
            return w.psoTrace && Debug.isDebugBuild;
#endif
        }

        void StartTrace(SpaceWarmupSettings w)
        {
            try
            {
                string name = CollectionFileName(w);
#if UNITY_EDITOR
                _tracePath = Path.Combine(Application.dataPath, "_Project/Resources/Shaders", name + ".graphicsstate");
                Directory.CreateDirectory(Path.GetDirectoryName(_tracePath));
#else
                _tracePath = Path.Combine(Application.persistentDataPath, name + ".graphicsstate");
#endif
                _trace = File.Exists(_tracePath) ? new GSC(_tracePath) : new GSC();
                _trace.BeginTrace();
                Debug.Log($"[SpaceWarm] PSO TRACE ON ({SystemInfo.graphicsDeviceType}): tracing={_trace.isTracing}; saves to {_tracePath} when you stop Play / quit (or Tools > Xenoarch > Rendering > Save Space PSO Trace Now). Play through 1P cabin, V to 3P and back, boost, sublight, FTL, shuttle, landing.");
            }
            catch (Exception e) { Debug.LogException(e); _trace = null; }
        }

        /// <summary>Saves the running trace to its .graphicsstate file. Returns the path (or null when not tracing).</summary>
        public static string SaveTraceNow() => _inst != null ? _inst.SaveTrace(true) : null;

        string SaveTrace(bool resume)
        {
            if (_trace == null || string.IsNullOrEmpty(_tracePath)) return null;
            try
            {
                _trace.EndTrace();
                int variants = _trace.variantCount, states = _trace.totalGraphicsStateCount;
                _trace.SaveToFile(_tracePath);
                Debug.Log($"[SpaceWarm] PSO trace saved: {variants} variants, {states} graphics states -> {_tracePath}" + (variants == 0 ? "  (0 variants: tracing may need a Development Build; see the recording steps)" : ""));
#if UNITY_EDITOR
                string rel = "Assets" + _tracePath.Substring(Application.dataPath.Length).Replace('\\', '/');
                UnityEditor.EditorApplication.delayCall += () => UnityEditor.AssetDatabase.ImportAsset(rel, UnityEditor.ImportAssetOptions.ForceUpdate);
#else
                try { if (UnityEngine.Networking.PlayerConnection.PlayerConnection.instance.isConnected) _trace.SendToEditor(CollectionFileName(S.warmup)); } catch { }
#endif
                if (resume) _trace.BeginTrace(); else _trace = null;
                return _tracePath;
            }
            catch (Exception e) { Debug.LogException(e); return null; }
        }

        static void Log(SpaceWarmupSettings w, string msg) { if (w == null || w.logTimings) Debug.Log("[SpaceWarm] " + msg); }
    }
}
