using DMI.Xenoarch.SpaceFlight;
using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Stopwatch = System.Diagnostics.Stopwatch;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Vehicles
{
    /// <summary>
    /// Live console screens for the Grasshopper. Bound by renderer name on the rover prefab (Screen_A..Screen_D), same
    /// technique as <c>HelmAuxDisplays</c>: a UITK panel renders to a RenderTexture; the four screens share ONE atlas RenderTexture
    /// and ONE material asset (RoverDisplays_Atlas.mat), each screen showing its own region through a per-renderer _BaseMap_ST (MaterialPropertyBlock).
    ///   A = SCAN / SURFACE   scope + readings (feeds from the shared <see cref="SurfaceScannerTool"/> pulse path; LMB pulses from the seat)
    ///   B = SPEED / DRIVE    speed, heading, attitude, throttle, fuel and boost
    ///   C = MAP / LOCAL      near field, heading up: a tilted 3D wire terrain (dedicated camera + procedural line mesh -> RT) with floating POI markers
    ///   D = MAP / REGION     north-up chart of the landing region with POIs
    /// Cost model: every text is dirty-checked, each face has its own refresh interval (idle vs driving), and a face is
    /// skipped while its renderer is not visible to any camera or the console is unpowered.
    /// </summary>
    [DisallowMultipleComponent]
    [ExecuteAlways]   // edit mode only runs OnEnable/OnDisable/OnValidate: it puts each screen's atlas region on the screen mesh (a MaterialPropertyBlock, never saved)
    public sealed class RoverDisplays : MonoBehaviour
    {
        public const string NameA = "Screen_A", NameB = "Screen_B", NameC = "Screen_C", NameD = "Screen_D";
        const int TexH = 960;
        const int TexWAD = 1065;   // A and D (aspect 1.109 after the cockpit's Y scale)
        const int TexWBC = 1051;   // B and C (aspect 1.095)
        // ---- one shared atlas RenderTexture + ONE material (RoverDisplays_Atlas.mat) for all four screens.
        // Each screen keeps its own panel RT (UITK always renders a whole target), then only the screen that updated is copied
        // into its region of the atlas (Graphics.CopyTexture, GPU only, never a whole-atlas clear). Regions are origin bottom-left (UV space), 16 px gutters.
        public const int AtlasW = 2132, AtlasH = 1936, AtlasGutter = 16;
        public static readonly RectInt RegionA = new RectInt(0, 976, TexWAD, TexH);       // top-left
        public static readonly RectInt RegionB = new RectInt(1081, 976, TexWBC, TexH);    // top-right
        public static readonly RectInt RegionC = new RectInt(1081, 0, TexWBC, TexH);      // bottom-right
        public static readonly RectInt RegionD = new RectInt(0, 0, TexWAD, TexH);         // bottom-left
        public const string AtlasMaterialName = "RoverDisplays_Atlas";
        static readonly int BaseMapStId = Shader.PropertyToID("_BaseMap_ST");
        static readonly int MainTexStId = Shader.PropertyToID("_MainTex_ST");
        static readonly int EmissionIntensityId = Shader.PropertyToID("_XEmissionIntensity");
        const float S = 1.6f;      // layout authored at 800x600 (approved mockups), scaled to the 960 px texture

        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");

        [Header("Scanner (Screen A) and input")]
        [Tooltip("LMB (or gamepad X) pulses the rover's own scanner while seated and powered. Off = the screen only mirrors the handheld.")]
        public bool scanFromSeat = true;
        [Tooltip("Seconds between scanner-screen updates while driving (also refreshes at once on every pulse and while the cooldown ticks).")]
        [Range(0.05f, 60f)] public float scannerLiveSeconds = 0.5f;

        [Header("Refresh (seconds)")]
        [Tooltip("Seconds between updates of every screen while parked with the console on. 5 s = calm and nearly free.")]
        [Range(0.05f, 60f)] public float idleRefreshSeconds = 5f;
        [Tooltip("Speed screen (B) while driving.")]
        [Range(0.05f, 60f)] public float speedLiveSeconds = 0.25f;
        [Tooltip("Local map (C) while driving.")]
        [Range(0.05f, 60f)] public float localMapLiveSeconds = 0.5f;
        [Tooltip("Region map (D) while driving.")]
        [Range(0.05f, 60f)] public float regionMapLiveSeconds = 1f;

        [Header("Atlas material (RoverDisplays_Atlas.mat)")]
        [Tooltip("Per-screen brightness on top of the material's Emission Intensity (1 = as the material). Applied live through a per-renderer property block.")]
        [Range(0f, 3f)] public float brightnessA = 1f, brightnessB = 1f, brightnessC = 1f, brightnessD = 1f;

        [Header("Pause")]
        [Tooltip("Third person: the screens cannot be seen, so every screen texture update, the map camera and the map rebuilds pause (the seated scanner keeps working). Resumes with a fresh frame on switching back to first person.")]
        public bool pauseInThirdPerson = true;

        [Header("Screen C cost")]
        [Tooltip("Widest render texture (px) of the 3D wire map. The UI stretches it to the screen, so smaller = cheaper.")]
        [Range(256, 1600)] public int wireMaxWidth = 768;
        [Tooltip("READ-ONLY (written by the screen): CPU ms of the last / average / worst wire-mesh rebuild (terrain sampling + mesh upload), and how many have run.")]
        public float wireRebuildMsLast, wireRebuildMsAvg, wireRebuildMsMax;
        public int wireRebuilds;
        [Tooltip("READ-ONLY: CPU ms to submit the map camera render (not GPU time), last / average / worst, and the render count.")]
        public float wireRenderMsLast, wireRenderMsAvg, wireRenderMsMax;
        public int wireRenders;
        [Tooltip("READ-ONLY: average CPU ms to project the markers / rings and update the map overlay.")]
        public float wireOverlayMsAvg;

        [Header("Maps")]
        [Tooltip("Radius (m) of the outer ring on the local map (C). The status line shows twice this.")]
        [Range(25f, 5000f)] public float localRangeMeters = 200f;
        [Tooltip("Width (m) of the chart when the body has no landing-region map; centred on the rover.")]
        [Range(200f, 20000f)] public float regionFallbackSpanMeters = 2000f;
        [Tooltip("Brightness of the relief image on the region map (D).")]
        [Range(0.2f, 3f)] public float reliefBrightness = 1f;
        [Tooltip("Size of the POI markers on the maps.")]
        [Range(0.5f, 3f)] public float markerScale = 1f;

        // ------------------------------------------------------------------ palette (ship console style)
        static class K
        {
            public static readonly Color Bg = new Color(0.02f, 0.055f, 0.12f, 1f);
            public static readonly Color BgDeep = new Color(0.016f, 0.047f, 0.1f);
            public static readonly Color Section = new Color(0.03f, 0.125f, 0.227f);
            public static readonly Color BarBg = new Color(0.04f, 0.11f, 0.19f);
            public static readonly Color StatusGreen = new Color(0.07f, 0.2f, 0.12f);
            public static readonly Color StatusBlue = new Color(0.07f, 0.16f, 0.23f);
            public static readonly Color Cyan = new Color(0.35f, 0.86f, 1f);
            public static readonly Color CyanMid = new Color(0.24f, 0.7f, 0.86f);
            public static readonly Color CyanDim = new Color(0.16f, 0.47f, 0.63f);
            public static readonly Color White = new Color(0.86f, 0.96f, 1f);
            public static readonly Color Yellow = new Color(1f, 0.82f, 0.27f);
            public static readonly Color Green = new Color(0.31f, 0.9f, 0.55f);
            public static readonly Color Orange = new Color(1f, 0.55f, 0.2f);
            public static readonly Color Label = new Color(0.27f, 0.59f, 0.71f);
            public static readonly Color Grid = new Color(0.07f, 0.2f, 0.31f);
            public static readonly Color SiteRed = new Color(0.95f, 0.2f, 0.15f);
            public static readonly Color Landing = new Color(0.35f, 1f, 0.55f);
            public static readonly Color Amber = new Color(1f, 0.66f, 0.4f);
        }

        sealed class Face
        {
            public MeshRenderer renderer;
            public MeshFilter filter;
            public Material original;
            public char id;                 // 'A'..'D'
            public RectInt region;          // pixels in the atlas (bottom-left origin)
            public Vector4 st;              // _BaseMap_ST that maps the screen mesh UVs onto the region
            public int matIndex;            // material slot that holds the atlas material
            public int copyFrames;          // panel RT -> atlas copies still to do (UITK repaints a frame or two after a change)
            public float lastBrightness = -1f;
            public RenderTexture rt;        // this screen's UITK target (staging); the atlas is what the material shows
            public PanelSettings panelSettings;
            public UIDocument doc;
            public bool built, seen;
            public float next;
        }

        RoverVehicle _rover;
        Face _a, _b, _c, _d;
        RenderTexture _atlas;
        Material _atlasMat;             // the shared asset when the prefab has it, else a runtime fallback (destroyed on OnDestroy)
        bool _atlasMatIsFallback, _warnedCopy;
        MaterialPropertyBlock _mpb;
        float _nextSync, _lastMatIntensity = -1f;
        float _nextBind;
        int _bindTries;
        bool _subscribed;
        bool _warnedNoScanner;

        // scan snapshot (the scanner clears its own text after 5 s, so keep our own)
        bool _pulsed, _snapFix;
        float _snapSignal, _snapDist, _snapRel, _snapDepth, _snapAbs, _snapRange = 40f;
        string _snapText;
        bool _forceA;

        // map data
        string _bodyScene;
        CelestialBodyDefinition _body;
        readonly List<Poi> _pois = new List<Poi>(32);
        float _poiNext;
        WireTerrain _wire;
        IRoverTerrainHeightSource _heightSource;
        string _heightSourceScene;
        bool _tp, _paused;
        float _tpNext;

        enum PoiKind { Site, Shuttle, Base, Waypoint, Cache }
        struct Poi { public Vector2 xz; public PoiKind kind; public string label; public bool dim; }

        // ------------------------------------------------------------------ lifecycle
        void Awake()
        {
            _rover = GetComponent<RoverVehicle>();
        }

        void OnDestroy()
        {
            if (_subscribed) SurfaceScannerTool.PulseFired -= OnPulse;
            if (!Application.isPlaying) return;      // edit mode: OnDisable already cleaned the preview blocks
            Restore(_a); Restore(_b); Restore(_c); Restore(_d);
            _a = _b = _c = _d = null;
            if (_wire != null) { _wire.Dispose(); _wire = null; }
            if (_atlas != null) { _atlas.Release(); Destroy(_atlas); _atlas = null; }
            if (_atlasMat != null && _atlasMatIsFallback) Destroy(_atlasMat);
            _atlasMat = null;
        }

        void Update()
        {
            if (!Application.isPlaying) return;
            if (_rover == null || !_rover.Live) return;       // scene copies of the prefab stay inert
            if (!_subscribed) { SurfaceScannerTool.PulseFired += OnPulse; _subscribed = true; }

            if (_a == null || _b == null || _c == null || _d == null)
            {
                float now = Time.unscaledTime;
                if (now >= _nextBind && _bindTries < 40) { _nextBind = now + 1.5f; _bindTries++; TryBind(); }
            }
            BuildReady(_a, BuildA); BuildReady(_b, BuildB); BuildReady(_c, BuildC); BuildReady(_d, BuildD);
            SyncBlocks();

            TickScanInput();

            bool on = _rover.ConsolePowered;
            bool pause = !on || (pauseInThirdPerson && ThirdPersonNow());
            if (pause)
            {
                // Nothing is drawn: no screen texture updates, no map camera, no rebuilds. (TickScanInput above still runs.)
                if (!_paused) { _paused = true; if (_wire != null) _wire.SetActive(false); }
                MarkUnseen();
                return;
            }
            if (_paused)
            {
                // Back in first person (or powered): resume with a fresh frame on every screen.
                _paused = false;
                _forceA = true;
                if (_wire != null) { _wire.SetActive(true); _wire.Invalidate(); }
            }
            CopyToAtlas();
            bool live = _rover.IsDriving;
            float t = Time.unscaledTime;
            float idle = Mathf.Max(0.05f, idleRefreshSeconds);

            if (Visible(_a))
            {
                var sc = SurfaceScannerTool.Active;
                bool cooling = sc != null && sc.CooldownRemaining > 0.02f;
                float iv = cooling ? 0.25f : (live ? Mathf.Max(0.05f, scannerLiveSeconds) : idle);
                if (_forceA || !_a.seen || t >= _a.next) { _a.next = t + iv; _forceA = false; UpdateA(sc); _a.copyFrames = CopyFrames; }
                _a.seen = true;
            }
            else if (_a != null) _a.seen = false;

            if (Visible(_b))
            {
                if (!_b.seen || t >= _b.next) { _b.next = t + (live ? Mathf.Max(0.05f, speedLiveSeconds) : idle); UpdateB(); _b.copyFrames = CopyFrames; }
                _b.seen = true;
            }
            else if (_b != null) _b.seen = false;

            if (Visible(_c))
            {
                if (!_c.seen || t >= _c.next) { _c.next = t + (live ? Mathf.Max(0.05f, localMapLiveSeconds) : idle); UpdateC(); _c.copyFrames = CopyFrames; }
                _c.seen = true;
            }
            else if (_c != null) _c.seen = false;

            if (Visible(_d))
            {
                if (!_d.seen || t >= _d.next) { _d.next = t + (live ? Mathf.Max(0.05f, regionMapLiveSeconds) : idle); UpdateD(); _d.copyFrames = CopyFrames; }
                _d.seen = true;
            }
            else if (_d != null) _d.seen = false;
        }

        bool ThirdPersonNow()
        {
            // RoverVehicle.ThirdPerson reads PlayerPrefs: sample it a few times a second, not every frame.
            if (Time.unscaledTime >= _tpNext) { _tpNext = Time.unscaledTime + 0.1f; _tp = RoverVehicle.ThirdPerson; }
            return _tp;
        }

        [ContextMenu("Reset wire cost timers")]
        void ResetWireTimers()
        {
            wireRebuildMsLast = wireRebuildMsAvg = wireRebuildMsMax = wireRenderMsLast = wireRenderMsAvg = wireRenderMsMax = wireOverlayMsAvg = 0f;
            wireRebuilds = wireRenders = 0;
            if (_wire != null) _wire.ResetStats();
        }

        void MarkUnseen()
        {
            if (_a != null) _a.seen = false;
            if (_b != null) _b.seen = false;
            if (_c != null) _c.seen = false;
            if (_d != null) _d.seen = false;
        }

        static bool Visible(Face f) => f != null && f.built && f.renderer != null && f.renderer.enabled && f.renderer.isVisible;

        // ------------------------------------------------------------------ scanner: one shared pulse path
        void TickScanInput()
        {
            if (!scanFromSeat || !_rover.DriverInputOpen) return;
            var mouse = Mouse.current; var gp = Gamepad.current;
            // Gamepad RT is the rover throttle, so the pad scans with X (buttonWest).
            bool fire = (mouse != null && mouse.leftButton.wasPressedThisFrame) || (gp != null && gp.buttonWest.wasPressedThisFrame);
            if (!fire) return;
            var sc = SurfaceScannerTool.Active;
            if (sc == null)
            {
                if (!_warnedNoScanner) { _warnedNoScanner = true; Debug.LogWarning("[RoverDisplays] No SurfaceScannerTool on the player rig: the rover scanner cannot pulse."); }
                return;
            }
            // Third person: scan along the rover's forward. First person: the look ray (NaN = the scanner's own camera yaw).
            float yaw = RoverVehicle.ThirdPerson ? _rover.HeadingDeg : float.NaN;
            sc.PulseFromVehicle(yaw);
        }

        void OnPulse()
        {
            var sc = SurfaceScannerTool.Active;
            if (sc == null) return;
            _pulsed = true;
            _snapText = sc.LastReading;
            _snapFix = sc.HasLastFix;
            _snapSignal = sc.LastSignal01;
            _snapDist = sc.LastDistanceM;
            _snapRel = sc.LastBearingRel;
            _snapDepth = sc.LastDepthM;
            _snapAbs = Mathf.Repeat(sc.LastPulseYaw + sc.LastBearingRel, 360f);
            _snapRange = Mathf.Max(10f, ScannerStats.HandheldRange());
            _forceA = true;
        }

        // ------------------------------------------------------------------ binding
        void TryBind()
        {
            var rs = GetComponentsInChildren<MeshRenderer>(true);
            foreach (var r in rs)
            {
                if (r == null) continue;
                string n = r.name;
                if (_a == null && n == NameA) _a = BindFace(r, 'A', "Rover Scan Panel", "Rover_ScanRT", RegionA);
                else if (_b == null && n == NameB) _b = BindFace(r, 'B', "Rover Speed Panel", "Rover_SpeedRT", RegionB);
                else if (_c == null && n == NameC) _c = BindFace(r, 'C', "Rover Local Map Panel", "Rover_LocalMapRT", RegionC);
                else if (_d == null && n == NameD) _d = BindFace(r, 'D', "Rover Region Map Panel", "Rover_RegionMapRT", RegionD);
            }
        }

        Face BindFace(MeshRenderer r, char id, string panelName, string rtName, RectInt region)
        {
            var f = new Face { renderer = r, filter = r.GetComponent<MeshFilter>(), original = r.sharedMaterial, id = id, region = region };
            if (f.filter == null || f.filter.sharedMesh == null) return null;

            EnsureAtlas();
            // This screen's own UITK target (staging). No mips: only the atlas is sampled by the material.
            f.rt = new RenderTexture(region.width, region.height, 0, RenderTextureFormat.ARGB32) { name = rtName, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, useMipMap = false };
            f.rt.Create();

            var src = XenoarchUI.LoadPanelSettings();
            f.panelSettings = src != null ? Instantiate(src) : ScriptableObject.CreateInstance<PanelSettings>();
            f.panelSettings.targetTexture = f.rt;
            f.panelSettings.scaleMode = PanelScaleMode.ConstantPixelSize;
            f.panelSettings.scale = 1f;
            f.panelSettings.clearDepthStencil = true;
            f.panelSettings.colorClearValue = K.Bg;

            var go = new GameObject(panelName);
            go.transform.SetParent(transform, false);
            f.doc = go.AddComponent<UIDocument>();
            f.doc.panelSettings = f.panelSettings;
            f.doc.sortingOrder = 0;
            // Draw to texture only: do not let this panel map the Game view onto itself and steal clicks / hover.
            f.panelSettings.SetScreenToPanelSpaceFunction(_ => new Vector2(float.NaN, float.NaN));

            // One shared material: the prefab's RoverDisplays_Atlas asset when present (Inspector tweaks apply live), else one runtime fallback.
            if (_atlasMat == null)
            {
                if (IsAtlasAsset(f.original)) { _atlasMat = f.original; _atlasMatIsFallback = false; }
                else
                {
                    _atlasMat = CreateFallbackMaterial(); _atlasMatIsFallback = true;
                    Debug.LogWarning("[RoverDisplays] " + AtlasMaterialName + ".mat is not on the screen renderers; using a runtime fallback material.");
                }
            }
            if (r.sharedMaterial != _atlasMat) r.sharedMaterial = _atlasMat;
            f.matIndex = 0;

            DeriveUvOrientation(f.filter.sharedMesh, r.transform, ViewerHint(r.transform), out bool flipU, out bool flipV);
            f.st = RegionSt(region, f.filter.sharedMesh, flipU, flipV);
            ApplyBlock(f);
            Debug.Log($"[RoverDisplays] {r.name} -> atlas region {region} flipU={flipU} flipV={flipV}");
            return f;
        }

        static bool IsAtlasAsset(Material m) => m != null && m.name == AtlasMaterialName;

        void EnsureAtlas()
        {
            _mpb ??= new MaterialPropertyBlock();
            if (_atlas != null) return;
            _atlas = new RenderTexture(AtlasW, AtlasH, 0, RenderTextureFormat.ARGB32) { name = "Rover_DisplaysAtlasRT", filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp, useMipMap = true, autoGenerateMips = false, anisoLevel = 4 };
            _atlas.Create();
            // The only whole-atlas write, once: the panel background colour, so no region (or gutter) ever shows garbage.
            var prev = RenderTexture.active;
            RenderTexture.active = _atlas;
            GL.Clear(false, true, K.Bg);
            RenderTexture.active = prev;
            _atlas.GenerateMips();
        }

        static Material CreateFallbackMaterial()
        {
            var sh = Shader.Find("Xenoarch/Lit Detail Full") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture");
            var m = new Material(sh) { name = AtlasMaterialName + " (runtime fallback)", hideFlags = HideFlags.HideAndDontSave };
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.white);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.5f);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
            if (m.HasProperty(EmissionColorId)) { m.EnableKeyword("_EMISSION"); m.SetColor(EmissionColorId, new Color(1.4f, 1.6f, 1.8f)); }
            return m;
        }

        /// <summary>_BaseMap_ST (x = scale u, y = scale v, z = offset u, w = offset v) that maps the screen mesh's UV box onto <paramref name="px"/> of the atlas, with the same flips the old per-screen textures used.</summary>
        static Vector4 RegionSt(RectInt px, Mesh mesh, bool flipU, bool flipV)
        {
            float u0 = 0f, u1 = 1f, v0 = 0f, v1 = 1f;
            if (mesh != null && mesh.isReadable && mesh.vertexCount >= 3)
            {
                var uvs = mesh.uv;
                if (uvs != null && uvs.Length > 0)
                {
                    u0 = v0 = float.MaxValue; u1 = v1 = float.MinValue;
                    for (int i = 0; i < uvs.Length; i++)
                    {
                        if (uvs[i].x < u0) u0 = uvs[i].x; if (uvs[i].x > u1) u1 = uvs[i].x;
                        if (uvs[i].y < v0) v0 = uvs[i].y; if (uvs[i].y > v1) v1 = uvs[i].y;
                    }
                    if (u1 - u0 < 1e-4f) { u0 = 0f; u1 = 1f; }
                    if (v1 - v0 < 1e-4f) { v0 = 0f; v1 = 1f; }
                }
            }
            float rw = px.width / (float)AtlasW, rh = px.height / (float)AtlasH;
            float sx = rw / (u1 - u0) * (flipU ? -1f : 1f), sy = rh / (v1 - v0) * (flipV ? -1f : 1f);
            float ox = (flipU ? (px.x + px.width) / (float)AtlasW : px.x / (float)AtlasW) - sx * u0;
            float oy = (flipV ? (px.y + px.height) / (float)AtlasH : px.y / (float)AtlasH) - sy * v0;
            return new Vector4(sx, sy, ox, oy);
        }

        float Brightness(Face f) => Mathf.Max(0f, f.id == 'A' ? brightnessA : f.id == 'B' ? brightnessB : f.id == 'C' ? brightnessC : brightnessD);

        /// <summary>Per-renderer block: the atlas RT as base + emission map, this screen's region, and the brightness. Reads the block first, so ConsolePower's emission / base-colour dimming (same slot) is kept.</summary>
        void ApplyBlock(Face f)
        {
            if (f == null || f.renderer == null || _atlasMat == null || _atlas == null) return;
            _mpb ??= new MaterialPropertyBlock();
            f.renderer.GetPropertyBlock(_mpb, f.matIndex);
            _mpb.SetTexture(BaseMapId, _atlas);
            _mpb.SetTexture(EmissionMapId, _atlas);
            _mpb.SetTexture(MainTexId, _atlas);
            _mpb.SetVector(BaseMapStId, f.st);
            _mpb.SetVector(MainTexStId, f.st);
            f.lastBrightness = Brightness(f);
            if (_atlasMat.HasProperty(EmissionIntensityId)) _mpb.SetFloat(EmissionIntensityId, _atlasMat.GetFloat(EmissionIntensityId) * f.lastBrightness);
            f.renderer.SetPropertyBlock(_mpb, f.matIndex);
        }

        void SyncFace(Face f, float matIntensity)
        {
            if (f == null || f.renderer == null) return;
            bool need = !Mathf.Approximately(f.lastBrightness, Brightness(f)) || !Mathf.Approximately(matIntensity, _lastMatIntensity);
            if (!need)
            {
                // Something (a ConsolePower re-attach) may have cleared the block: put it back.
                f.renderer.GetPropertyBlock(_mpb, f.matIndex);
                need = !_mpb.HasVector(BaseMapStId);
            }
            if (need) ApplyBlock(f);
        }

        /// <summary>A few times a second: follow live Inspector tweaks of the material's Emission Intensity and the per-screen brightness, and restore a cleared block.</summary>
        void SyncBlocks()
        {
            if (_atlasMat == null || _atlas == null || Time.unscaledTime < _nextSync) return;
            _nextSync = Time.unscaledTime + 0.25f;
            float mi = _atlasMat.HasProperty(EmissionIntensityId) ? _atlasMat.GetFloat(EmissionIntensityId) : 1f;
            SyncFace(_a, mi); SyncFace(_b, mi); SyncFace(_c, mi); SyncFace(_d, mi);
            _lastMatIntensity = mi;
        }

        const int CopyFrames = 3;   // UITK repaints the panel a frame or two after we change it: copy for a few frames after every update

        /// <summary>Copies only the screens that just updated into their atlas regions (GPU copy), then rebuilds the atlas mips once.</summary>
        void CopyToAtlas()
        {
            if (_atlas == null) return;
            bool any = CopyFace(_a);
            any |= CopyFace(_b); any |= CopyFace(_c); any |= CopyFace(_d);
            if (any) _atlas.GenerateMips();
        }

        bool CopyFace(Face f)
        {
            if (f == null || f.copyFrames <= 0 || f.rt == null || !f.rt.IsCreated()) return false;
            f.copyFrames--;
            if (SystemInfo.copyTextureSupport == CopyTextureSupport.None)
            {
                if (!_warnedCopy) { _warnedCopy = true; Debug.LogWarning("[RoverDisplays] Graphics.CopyTexture is not supported on this device: the rover screens cannot update."); }
                return false;
            }
            Graphics.CopyTexture(f.rt, 0, 0, 0, 0, f.region.width, f.region.height, _atlas, 0, 0, f.region.x, f.region.y);
            return true;
        }

#if UNITY_EDITOR
        // Edit mode: show each screen's own atlas region on its mesh (the material's preview PNG is the whole atlas). Property blocks are never saved.
        void OnEnable() { if (!Application.isPlaying) EditorPreview(true); }
        void OnDisable() { if (!Application.isPlaying) EditorPreview(false); }
        void OnValidate() { if (!Application.isPlaying && isActiveAndEnabled) EditorPreview(true); }

        void EditorPreview(bool on)
        {
            var mpb = new MaterialPropertyBlock();
            var rs = GetComponentsInChildren<MeshRenderer>(true);
            foreach (var r in rs)
            {
                if (r == null) continue;
                RectInt region;
                if (r.name == NameA) region = RegionA;
                else if (r.name == NameB) region = RegionB;
                else if (r.name == NameC) region = RegionC;
                else if (r.name == NameD) region = RegionD;
                else continue;
                var mats = r.sharedMaterials;
                int idx = -1;
                for (int i = 0; i < mats.Length; i++) if (IsAtlasAsset(mats[i])) { idx = i; break; }
                if (idx < 0) continue;
                if (!on) { r.SetPropertyBlock(null, idx); continue; }
                var mf = r.GetComponent<MeshFilter>();
                var mesh = mf != null ? mf.sharedMesh : null;
                DeriveUvOrientation(mesh, r.transform, r.transform.position + r.transform.TransformDirection(Vector3.back), out bool fu, out bool fv);
                r.GetPropertyBlock(mpb, idx);
                var st = RegionSt(region, mesh, fu, fv);
                mpb.SetVector(BaseMapStId, st);
                mpb.SetVector(MainTexStId, st);
                r.SetPropertyBlock(mpb, idx);
            }
        }
#endif

        Vector3 ViewerHint(Transform screen)
        {
            if (_rover != null && _rover.seat != null) return _rover.seat.position + _rover.transform.up * 0.5f;
            return screen.position + screen.TransformDirection(Vector3.back);
        }

        // Same UV orientation derivation as CockpitFtlDisplays / HelmAuxDisplays so the faces read upright and un-mirrored.
        static void DeriveUvOrientation(Mesh mesh, Transform t, Vector3 viewFrom, out bool flipU, out bool flipV)
        {
            flipU = false;
            flipV = false;
            if (mesh == null || t == null || !mesh.isReadable || mesh.vertexCount < 3) return;
            var verts = mesh.vertices;
            var uvs = mesh.uv;
            var tris = mesh.triangles;
            if (uvs == null || uvs.Length < verts.Length || tris == null || tris.Length < 3) return;

            Vector3 n = Vector3.zero, c = Vector3.zero;
            float areaSum = 0f;
            for (int i = 0; i < tris.Length; i += 3)
            {
                Vector3 a = t.TransformPoint(verts[tris[i]]);
                Vector3 b = t.TransformPoint(verts[tris[i + 1]]);
                Vector3 d = t.TransformPoint(verts[tris[i + 2]]);
                Vector3 cr = Vector3.Cross(b - a, d - a);
                float area = cr.magnitude;
                if (area < 1e-12f) continue;
                n += cr;
                c += (a + b + d) * (area / 3f);
                areaSum += area;
            }
            if (areaSum < 1e-12f) return;
            c /= areaSum;
            n.Normalize();
            if (Vector3.Dot(n, viewFrom - c) < 0f) n = -n;

            Vector3 upHint = t.root != null ? t.root.up : Vector3.up;
            Vector3 up = Vector3.ProjectOnPlane(upHint, n);
            if (up.sqrMagnitude < 1e-6f) up = Vector3.ProjectOnPlane(Vector3.up, n);
            if (up.sqrMagnitude < 1e-6f) return;
            up.Normalize();
            Vector3 right = Vector3.Cross(n, up);
            if (right.sqrMagnitude < 1e-6f) return;
            right.Normalize();

            float sumS = 0f, sumT = 0f, sumU = 0f, sumV = 0f, sumSU = 0f, sumTV = 0f;
            int count = 0;
            for (int i = 0; i < verts.Length && i < uvs.Length; i++)
            {
                Vector3 w = t.TransformPoint(verts[i]);
                float s = Vector3.Dot(w - c, right);
                float vt = Vector3.Dot(w - c, up);
                float u = uvs[i].x, v = uvs[i].y;
                sumS += s; sumT += vt; sumU += u; sumV += v;
                sumSU += s * u; sumTV += vt * v;
                count++;
            }
            if (count < 2) return;
            float inv = 1f / count;
            flipU = (sumSU * inv - (sumS * inv) * (sumU * inv)) < 0f;
            flipV = (sumTV * inv - (sumT * inv) * (sumV * inv)) < 0f;
        }

        static void Restore(Face f)
        {
            if (f == null) return;
            if (f.renderer != null)
            {
                f.renderer.SetPropertyBlock(null, f.matIndex);          // our block (the rover is going away, so ConsolePower's goes with it)
                if (f.original != null) f.renderer.sharedMaterial = f.original;
            }
            if (f.rt != null) { f.rt.Release(); Destroy(f.rt); }
            if (f.panelSettings != null) Destroy(f.panelSettings);
        }

        static void BuildReady(Face f, System.Action<VisualElement> build)
        {
            if (f == null || f.built || f.doc == null) return;
            var root = f.doc.rootVisualElement;
            if (root == null) return;
            f.built = true;
            build(root);
        }

        // ------------------------------------------------------------------ UITK helpers
        static float P(float v) => v * S;

        static VisualElement Div(VisualElement parent)
        {
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            parent?.Add(e);
            return e;
        }

        static VisualElement Row(VisualElement parent, float h = -1f)
        {
            var e = Div(parent);
            e.style.flexDirection = FlexDirection.Row;
            if (h > 0f) e.style.height = h;
            return e;
        }

        static VisualElement Col(VisualElement parent)
        {
            var e = Div(parent);
            e.style.flexDirection = FlexDirection.Column;
            return e;
        }

        static Label Lbl(VisualElement parent, string text, float size, Color color, bool bold)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            l.style.color = color;
            l.style.fontSize = size;
            l.style.marginTop = l.style.marginBottom = l.style.marginLeft = l.style.marginRight = 0;
            l.style.paddingTop = l.style.paddingBottom = l.style.paddingLeft = l.style.paddingRight = 0;
            if (bold) l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.overflow = Overflow.Hidden;
            l.style.whiteSpace = WhiteSpace.NoWrap;
            parent?.Add(l);
            return l;
        }

        static void Border(VisualElement e, Color c, float w)
        {
            e.style.borderLeftColor = e.style.borderRightColor = e.style.borderTopColor = e.style.borderBottomColor = c;
            e.style.borderLeftWidth = e.style.borderRightWidth = e.style.borderTopWidth = e.style.borderBottomWidth = w;
        }

        static void Txt(Label l, string s)
        {
            if (l != null && !string.Equals(l.text, s)) l.text = s;
        }

        static void TxtColor(Label l, Color c)
        {
            if (l != null && l.style.color != new StyleColor(c)) l.style.color = c;
        }

        static void StyleRoot(VisualElement root)
        {
            XenoarchUI.FillRoot(root);
            root.pickingMode = PickingMode.Ignore;
            root.style.backgroundColor = K.Bg;
            root.style.paddingLeft = P(22); root.style.paddingRight = P(22); root.style.paddingTop = P(14); root.style.paddingBottom = P(10);
            root.style.flexDirection = FlexDirection.Column;
        }

        static void Header(VisualElement parent, string model, string role)
        {
            var row = Row(parent, P(36));
            row.style.alignItems = Align.Center;
            var left = Row(row);
            left.style.alignItems = Align.Center;
            var b = Lbl(left, "XENO", P(26), K.Cyan, true); b.style.marginRight = P(12);
            Lbl(left, model, P(18), K.White, true);
            var r = Lbl(row, role, P(22), K.Yellow, true);
            r.style.unityTextAlign = TextAnchor.MiddleRight;
            r.style.flexGrow = 1;
            var rule = Div(parent);
            rule.style.height = 2; rule.style.backgroundColor = K.Grid;
            rule.style.marginTop = P(4); rule.style.marginBottom = P(8);
        }

        static Label StatusBar(VisualElement parent, Color bg, string text, out VisualElement bar)
        {
            bar = Div(parent);
            bar.style.height = P(28); bar.style.backgroundColor = bg; bar.style.marginBottom = P(8);
            bar.style.justifyContent = Justify.Center; bar.style.paddingLeft = P(12);
            return Lbl(bar, text, P(13), K.Green, false);
        }

        static Label Section(VisualElement parent, string title, string right)
        {
            var row = Row(parent, P(26));
            row.style.backgroundColor = K.Section;
            row.style.marginBottom = P(8);
            row.style.alignItems = Align.Center;
            var accent = Div(row); accent.style.width = P(4); accent.style.height = Length.Percent(100); accent.style.backgroundColor = K.Cyan;
            var t = Lbl(row, title, P(15), K.Cyan, true); t.style.paddingLeft = P(10); t.style.flexGrow = 1;
            var r = Lbl(row, right, P(12), K.Yellow, false); r.style.paddingRight = P(10);
            return r;
        }

        /// <summary>Horizontal bar with a 0 / 50 / 100 tick row under it. Returns the fill element.</summary>
        static VisualElement BarWithTicks(VisualElement parent)
        {
            var bar = Div(parent);
            bar.style.height = P(18); bar.style.backgroundColor = K.BarBg;
            Border(bar, K.CyanDim, 1);
            var fill = Div(bar); fill.style.height = Length.Percent(100); fill.style.width = Length.Percent(0); fill.style.backgroundColor = K.Cyan;
            var ticks = Row(parent);
            ticks.style.justifyContent = Justify.SpaceBetween; ticks.style.marginTop = P(4); ticks.style.marginBottom = P(8);
            Lbl(ticks, "0", P(11), K.Label, false);
            Lbl(ticks, "50", P(11), K.Label, false);
            Lbl(ticks, "100", P(11), K.Label, false);
            return fill;
        }

        static void SetWidthPct(VisualElement e, float pct)
        {
            pct = Mathf.Clamp(pct, 0f, 100f);
            float cur = e.style.width.keyword == StyleKeyword.Undefined ? e.style.width.value.value : -1f;
            if (Mathf.Abs(cur - pct) > 0.4f) e.style.width = Length.Percent(pct);
        }

        // drawing helpers (Painter2D, polyline based like the ship screens)
        static void CirclePath(Painter2D p, float cx, float cy, float rad, int seg)
        {
            p.BeginPath();
            for (int i = 0; i < seg; i++)
            {
                float a = i * (Mathf.PI * 2f / seg);
                var pt = new Vector2(cx + Mathf.Cos(a) * rad, cy + Mathf.Sin(a) * rad);
                if (i == 0) p.MoveTo(pt); else p.LineTo(pt);
            }
            p.ClosePath();
        }

        static void ArcPath(Painter2D p, Vector2 c, float rad, float a0, float a1)
        {
            int seg = Mathf.Max(2, Mathf.CeilToInt(Mathf.Abs(a1 - a0) / 6f));
            p.BeginPath();
            for (int i = 0; i <= seg; i++)
            {
                float a = Mathf.Lerp(a0, a1, i / (float)seg) * Mathf.Deg2Rad;
                var pt = new Vector2(c.x + Mathf.Cos(a) * rad, c.y + Mathf.Sin(a) * rad);
                if (i == 0) p.MoveTo(pt); else p.LineTo(pt);
            }
        }

        static void Poly(Painter2D p, params Vector2[] pts)
        {
            p.BeginPath();
            for (int i = 0; i < pts.Length; i++) { if (i == 0) p.MoveTo(pts[i]); else p.LineTo(pts[i]); }
            p.ClosePath();
        }

        static void Line(Painter2D p, Vector2 a, Vector2 b)
        {
            p.BeginPath(); p.MoveTo(a); p.LineTo(b);
        }

        static Color A(Color c, float a) => new Color(c.r, c.g, c.b, a);

        // ================================================================== SCREEN A: SCAN / SURFACE
        Label _aStatus, _aSignalText;
        VisualElement _aSignalFill;
        ScopeView _aScope;
        Label _aBearing, _aRange, _aDepth, _aSignal, _aMode, _aCooldown;
        Label _aLine0, _aLine1, _aLine2, _aLine3;
        const string ReadyLine0 = "ROVER SCANNER ONLINE";
        const string ReadyLine1 = "Press LMB to pulse. The scan runs along the rover's forward.";
        const string ReadyLine2 = "Pulse from different spots to triangulate a signal.";

        sealed class ScopeView : VisualElement
        {
            public bool hasFix;
            public float bearingRelDeg, range01;

            public ScopeView()
            {
                pickingMode = PickingMode.Ignore;
                generateVisualContent += Paint;
            }

            public void Set(bool fix, float rel, float r01)
            {
                if (fix == hasFix && Mathf.Abs(rel - bearingRelDeg) < 0.05f && Mathf.Abs(r01 - range01) < 0.002f) return;
                hasFix = fix; bearingRelDeg = rel; range01 = r01;
                MarkDirtyRepaint();
            }

            void Paint(MeshGenerationContext ctx)
            {
                var r = contentRect;
                if (r.width < 8f || r.height < 8f) return;
                var p = ctx.painter2D;
                float cx = r.center.x, cy = r.center.y + 6f;
                float rad = Mathf.Min(r.width, r.height) * 0.42f;
                p.lineCap = LineCap.Round;
                // rings 33 / 66 / 100 %
                p.lineWidth = 1f; p.strokeColor = K.Grid;
                CirclePath(p, cx, cy, rad * 0.33f, 48); p.Stroke();
                CirclePath(p, cx, cy, rad * 0.66f, 48); p.Stroke();
                p.lineWidth = 2f; p.strokeColor = K.CyanDim;
                CirclePath(p, cx, cy, rad, 64); p.Stroke();
                // crosshair
                p.lineWidth = 1f; p.strokeColor = K.Grid;
                Line(p, new Vector2(cx - rad, cy), new Vector2(cx + rad, cy)); p.Stroke();
                Line(p, new Vector2(cx, cy - rad), new Vector2(cx, cy + rad)); p.Stroke();
                if (hasFix)
                {
                    float a = (bearingRelDeg - 90f) * Mathf.Deg2Rad;
                    // faint sweep fan (+-18 deg)
                    p.fillColor = A(K.Cyan, 0.11f);
                    p.BeginPath(); p.MoveTo(new Vector2(cx, cy));
                    for (int i = 0; i <= 15; i++)
                    {
                        float ang = (bearingRelDeg - 18f + 36f * i / 15f - 90f) * Mathf.Deg2Rad;
                        p.LineTo(new Vector2(cx + Mathf.Cos(ang) * rad, cy + Mathf.Sin(ang) * rad));
                    }
                    p.ClosePath(); p.Fill();
                    float br = rad * Mathf.Clamp(range01, 0.06f, 1f);
                    var blip = new Vector2(cx + Mathf.Cos(a) * br, cy + Mathf.Sin(a) * br);
                    p.lineWidth = 2f; p.strokeColor = K.Cyan;
                    Line(p, new Vector2(cx, cy), blip); p.Stroke();
                    p.fillColor = A(K.Yellow, 0.18f); CirclePath(p, blip.x, blip.y, 16f, 24); p.Fill();
                    p.fillColor = A(K.Yellow, 0.3f); CirclePath(p, blip.x, blip.y, 11f, 24); p.Fill();
                    p.fillColor = K.Yellow; CirclePath(p, blip.x, blip.y, 6f, 20); p.Fill();
                    p.lineWidth = 1f; p.strokeColor = K.White; CirclePath(p, blip.x, blip.y, 6f, 20); p.Stroke();
                }
                p.fillColor = K.Cyan; CirclePath(p, cx, cy, 3f, 12); p.Fill();
            }
        }

        void BuildA(VisualElement root)
        {
            StyleRoot(root);
            Header(root, "GH-01  GRASSHOPPER", "SCAN  /  SURFACE");
            _aStatus = StatusBar(root, K.StatusGreen, "STANDBY  \u00b7  LMB PULSE", out _);
            Section(root, "SENSOR", "LIVE");

            var row = Row(root, P(280));
            row.style.marginBottom = P(8);
            var scope = Div(row);
            scope.style.width = Length.Percent(58.6f); scope.style.backgroundColor = K.BgDeep; Border(scope, K.Grid, 1);
            _aScope = new ScopeView(); _aScope.style.position = Position.Absolute; _aScope.style.left = 0; _aScope.style.right = 0; _aScope.style.top = 0; _aScope.style.bottom = 0;
            scope.Add(_aScope);
            var cap = Lbl(scope, "AIM  \u00b7  LMB PULSE", P(11), K.Label, false);
            cap.style.position = Position.Absolute; cap.style.left = 0; cap.style.right = 0; cap.style.bottom = P(6);
            cap.style.unityTextAlign = TextAnchor.MiddleCenter;

            var stats = Col(row);
            stats.style.flexGrow = 1; stats.style.marginLeft = P(10); stats.style.backgroundColor = K.BgDeep; Border(stats, K.Grid, 1);
            stats.style.paddingLeft = P(20); stats.style.paddingRight = P(16); stats.style.paddingTop = P(8);
            var accent = Div(stats); accent.style.position = Position.Absolute; accent.style.left = 0; accent.style.top = 0; accent.style.bottom = 0; accent.style.width = P(4); accent.style.backgroundColor = K.Cyan;
            _aBearing = StatRow(stats, "BEARING", "--", K.White);
            _aRange = StatRow(stats, "RANGE", "--", K.White);
            _aDepth = StatRow(stats, "DEPTH", "--", K.White);
            _aSignal = StatRow(stats, "SIGNAL", "--", K.Yellow);
            _aMode = StatRow(stats, "MODE", "STANDBY", K.White);
            _aCooldown = StatRow(stats, "COOLDOWN", "READY", K.Green);

            _aSignalText = Section(root, "LAST READING", "SCREEN A");
            _aSignalFill = BarWithTicks(root);

            var box = Col(root);
            box.style.flexGrow = 1; box.style.backgroundColor = K.BgDeep; Border(box, K.Grid, 1);
            box.style.paddingLeft = P(18); box.style.paddingTop = P(12); box.style.paddingRight = P(10); box.style.overflow = Overflow.Hidden;
            box.style.marginBottom = P(8);
            var acc2 = Div(box); acc2.style.position = Position.Absolute; acc2.style.left = 0; acc2.style.top = 0; acc2.style.bottom = 0; acc2.style.width = P(4); acc2.style.backgroundColor = K.Cyan;
            _aLine0 = Lbl(box, ReadyLine0, P(16), K.White, true); _aLine0.style.marginBottom = P(6);
            _aLine1 = Lbl(box, ReadyLine1, P(15), A(K.White, 0.9f), false); _aLine1.style.marginBottom = P(4);
            _aLine2 = Lbl(box, ReadyLine2, P(15), A(K.White, 0.9f), false); _aLine2.style.marginBottom = P(4);
            _aLine3 = Lbl(box, "", P(15), A(K.White, 0.9f), false);
        }

        static Label StatRow(VisualElement parent, string key, string value, Color valueColor)
        {
            var row = Row(parent, P(42));
            row.style.alignItems = Align.Center;
            var sep = Div(row);
            sep.style.position = Position.Absolute; sep.style.left = 0; sep.style.right = 0; sep.style.bottom = 0; sep.style.height = 1; sep.style.backgroundColor = K.Grid;
            var k = Lbl(row, key, P(13), K.Label, false); k.style.flexGrow = 1;
            var v = Lbl(row, value, P(22), valueColor, true);
            v.style.unityTextAlign = TextAnchor.MiddleRight;
            return v;
        }

        void UpdateA(SurfaceScannerTool sc)
        {
            if (_aScope == null) return;
            bool lockOn = _pulsed && _snapFix;
            if (!_pulsed)
            {
                Txt(_aStatus, "STANDBY  \u00b7  LMB PULSE"); TxtColor(_aStatus, K.Green);
            }
            else if (lockOn)
            {
                Txt(_aStatus, "SIGNAL LOCK  \u00b7  " + Mathf.RoundToInt(_snapSignal * 100f) + "%"); TxtColor(_aStatus, K.Green);
            }
            else
            {
                Txt(_aStatus, "NO SIGNAL  \u00b7  MOVE AND PULSE AGAIN"); TxtColor(_aStatus, K.Orange);
            }
            _aScope.Set(lockOn, _snapRel, _snapRange > 0f ? _snapDist / _snapRange : 0f);

            Txt(_aBearing, lockOn ? _snapAbs.ToString("000.0") + "\u00b0" : "--");
            Txt(_aRange, lockOn ? Mathf.RoundToInt(_snapDist) + " m" : "--");
            Txt(_aDepth, lockOn ? _snapDepth.ToString("0.0") + " m" : "--");
            Txt(_aSignal, lockOn ? Mathf.RoundToInt(_snapSignal * 100f) + "%" : "--");
            Txt(_aMode, _pulsed ? "SCAN" : "STANDBY");
            float cd = sc != null ? sc.CooldownRemaining : 0f;
            if (cd > 0.05f) { Txt(_aCooldown, cd.ToString("0.0") + " s"); TxtColor(_aCooldown, K.Yellow); }
            else { Txt(_aCooldown, sc != null ? "READY" : "OFFLINE"); TxtColor(_aCooldown, sc != null ? K.Green : K.Orange); }

            SetWidthPct(_aSignalFill, lockOn ? _snapSignal * 100f : 0f);
            Txt(_aSignalText, lockOn ? Mathf.RoundToInt(_snapSignal * 100f) + "%" : "SCREEN A");

            if (!_pulsed || string.IsNullOrEmpty(_snapText))
            {
                Txt(_aLine0, ReadyLine0); Txt(_aLine1, ReadyLine1); Txt(_aLine2, ReadyLine2); Txt(_aLine3, "");
            }
            else
            {
                var lines = _snapText.Split('\n');
                Txt(_aLine0, lines.Length > 0 ? lines[0] : "");
                Txt(_aLine1, lines.Length > 1 ? lines[1] : "");
                Txt(_aLine2, lines.Length > 2 ? lines[2] : "");
                Txt(_aLine3, lines.Length > 3 ? lines[3] : "");
            }
        }

        // ================================================================== SCREEN B: SPEED / DRIVE
        Label _bStatus, _bSpeed, _bSub, _bHeading, _bBoost, _bPitch, _bRoll, _bCharge, _bThrPct, _bFoot;
        VisualElement _bThrFill;
        ArcGauge _bGThr, _bGFuel, _bGBoost;
        float _prevBoost = 1f;

        sealed class ArcGauge : VisualElement
        {
            readonly Color _accent;
            readonly Label _val;
            int _pct = -1;
            float _v01;

            public ArcGauge(string name, Color accent)
            {
                _accent = accent;
                pickingMode = PickingMode.Ignore;
                style.flexGrow = 1; style.flexBasis = 0; style.minHeight = P(90);
                style.alignItems = Align.Center; style.justifyContent = Justify.Center;
                generateVisualContent += Paint;
                _val = Lbl(this, "0%", P(28), K.White, true);
                Lbl(this, name, P(13), K.CyanMid, false);
            }

            public void Set(float v01)
            {
                int pct = Mathf.RoundToInt(Mathf.Clamp01(v01) * 100f);
                if (pct == _pct) return;
                _pct = pct; _v01 = pct * 0.01f;
                _val.text = pct + "%";
                MarkDirtyRepaint();
            }

            void Paint(MeshGenerationContext ctx)
            {
                var r = contentRect;
                if (r.width < 8f || r.height < 8f) return;
                var p = ctx.painter2D;
                var c = r.center;
                float rad = Mathf.Min(r.width, r.height) * 0.5f - P(12);
                p.lineCap = LineCap.Round;
                p.lineWidth = P(10);
                p.strokeColor = new Color(0.08f, 0.2f, 0.31f);
                ArcPath(p, c, rad, 135f, 405f);
                p.Stroke();
                if (_v01 > 0.005f)
                {
                    p.strokeColor = _accent;
                    ArcPath(p, c, rad, 135f, 135f + 270f * _v01);
                    p.Stroke();
                }
            }
        }

        void BuildB(VisualElement root)
        {
            StyleRoot(root);
            Header(root, "GH-01  GRASSHOPPER", "SPEED  /  DRIVE");
            _bStatus = StatusBar(root, K.StatusGreen, "CONSOLE ONLINE", out _);
            Section(root, "VELOCITY", "LIVE");

            var box = Row(root, P(96));
            box.style.backgroundColor = K.BgDeep; Border(box, K.Grid, 1);
            box.style.marginBottom = P(8); box.style.justifyContent = Justify.SpaceBetween;
            var left = Col(box);
            left.style.paddingLeft = P(22); left.style.paddingTop = P(10); left.style.paddingBottom = P(6); left.style.justifyContent = Justify.SpaceBetween;
            Lbl(left, "CURRENT SPEED", P(12), K.Label, false);
            var big = Row(left); big.style.alignItems = Align.FlexEnd;
            _bSpeed = Lbl(big, "0", P(56), K.Cyan, true); _bSpeed.style.marginRight = P(10);
            var uc = Col(big); uc.style.marginBottom = P(6);
            Lbl(uc, "km/h", P(22), K.CyanMid, true);
            _bSub = Lbl(uc, "STOPPED", P(13), K.White, false);
            var right = Col(box);
            right.style.paddingRight = P(16); right.style.paddingTop = P(10); right.style.paddingBottom = P(8);
            right.style.justifyContent = Justify.SpaceBetween; right.style.alignItems = Align.FlexEnd;
            var hl = Lbl(right, "HEADING", P(12), K.Label, false); hl.style.unityTextAlign = TextAnchor.MiddleRight;
            _bHeading = Lbl(right, "--", P(22), K.White, true); _bHeading.style.unityTextAlign = TextAnchor.MiddleRight;
            _bBoost = Lbl(right, "BOOST  OFF", P(13), K.Label, false); _bBoost.style.unityTextAlign = TextAnchor.MiddleRight;

            Section(root, "ATTITUDE  /  CHARGE", "RIG");
            var chips = Row(root, P(60));
            chips.style.marginBottom = P(8);
            _bPitch = Chip(chips, "PITCH", "+0.0\u00b0", K.White, false);
            _bRoll = Chip(chips, "ROLL", "+0.0\u00b0", K.White, true);
            _bCharge = Chip(chips, "BOOST CHARGE", "100%", K.Cyan, true);

            _bThrPct = Section(root, "THROTTLE  /  OUTPUT", "0%");
            _bThrFill = BarWithTicks(root);

            Section(root, "DRIVE GAUGES", "GH-01");
            var gauges = Row(root);
            gauges.style.flexGrow = 1; gauges.style.marginBottom = P(4);
            _bGThr = new ArcGauge("THR", K.Cyan); gauges.Add(_bGThr);
            _bGFuel = new ArcGauge("FUEL", K.Green); gauges.Add(_bGFuel);
            _bGBoost = new ArcGauge("BOOST", K.Yellow); gauges.Add(_bGBoost);
            _bFoot = Lbl(root, "", P(11), K.Label, false);
            _bFoot.style.unityTextAlign = TextAnchor.MiddleCenter;
        }

        static Label Chip(VisualElement parent, string key, string value, Color valueColor, bool gap)
        {
            var c = Div(parent);
            c.style.flexGrow = 1; c.style.flexBasis = 0; c.style.backgroundColor = K.BgDeep; Border(c, K.Grid, 1);
            c.style.justifyContent = Justify.SpaceBetween; c.style.paddingLeft = P(14); c.style.paddingTop = P(8); c.style.paddingBottom = P(6);
            if (gap) c.style.marginLeft = P(6);
            Lbl(c, key, P(11), K.Label, false);
            return Lbl(c, value, P(28), valueColor, false);
        }

        void UpdateB()
        {
            if (_bSpeed == null) return;
            bool driving = _rover.IsDriving;
            float kph = _rover.SpeedKph;
            int kphInt = Mathf.RoundToInt(kph);
            bool boosting = driving && _rover.Boost01 < _prevBoost - 0.0005f;
            _prevBoost = _rover.Boost01;
            var dir = RoverDirector.Instance;
            float fuel01 = dir != null ? Mathf.Clamp01(dir.Fuel01) : 0f;
            bool empty = dir != null && ShuttleTanks.IsEmpty(dir.Fuel);
            bool low = ShuttleTanks.IsLow01(fuel01);

            bool refueling = RoverShuttleRefuel.Locks(_rover);   // Grasshopper Refuel (4 Dec 2026)
            string status = refueling ? "REFUELING  \u00b7  SHUTTLE HOSE"
                : empty ? "FUEL EMPTY"
                : low ? (driving ? "SURFACE DRIVE  \u00b7  LOW FUEL" : "PARKED  \u00b7  LOW FUEL")
                : !driving ? "PARKED  \u00b7  CONSOLE ONLINE"
                : boosting ? "SURFACE DRIVE  \u00b7  BOOST"
                : "SURFACE DRIVE  \u00b7  NOMINAL";
            Txt(_bStatus, status); TxtColor(_bStatus, empty || refueling || low ? K.Orange : K.Green);

            Txt(_bSpeed, kphInt.ToString());
            Txt(_bSub, kphInt < 1 ? "STOPPED" : boosting ? "BOOST" : "CRUISE");
            Txt(_bHeading, _rover.HeadingDeg.ToString("000.0") + "\u00b0");
            Txt(_bBoost, boosting ? "BOOST  ON" : "BOOST  OFF");
            TxtColor(_bBoost, boosting ? K.Yellow : K.Label);

            _rover.GetAttitude(out float pitch, out float roll);
            Txt(_bPitch, Signed(pitch)); Txt(_bRoll, Signed(roll));
            Txt(_bCharge, Mathf.RoundToInt(_rover.Boost01 * 100f) + "%");

            float thr = _rover.Throttle01;
            SetWidthPct(_bThrFill, thr * 100f);
            Txt(_bThrPct, Mathf.RoundToInt(thr * 100f) + "%");
            _bGThr.Set(thr); _bGFuel.Set(fuel01); _bGBoost.Set(_rover.Boost01);

            string cap = Mathf.RoundToInt(_rover.maxSpeed * 3.6f) + " km/h  (boost " + Mathf.RoundToInt(_rover.boostSpeed * 3.6f) + ")";
            string fuelTxt = dir != null ? Mathf.RoundToInt(dir.Fuel) + " / " + Mathf.RoundToInt(dir.FuelCapacity) : "--";
            Txt(_bFoot, "FUEL  " + fuelTxt + "     \u00b7     CAP  " + cap + "     \u00b7     MASS  " + Mathf.RoundToInt(_rover.mass) + " kg     \u00b7     STEER  " + Mathf.RoundToInt(_rover.maxSteer) + "\u00b0");
        }

        static string Signed(float deg)
        {
            int tenth = Mathf.RoundToInt(deg * 10f);
            return (tenth >= 0 ? "+" : "\u2212") + (Mathf.Abs(tenth) / 10f).ToString("0.0") + "\u00b0";
        }

        // ================================================================== SCREEN C: MAP / LOCAL (3D wire terrain, heading up)
        Label _cStatus, _cRight;
        WireMap3D _cMap;
        string _cBodyLabel = "";

        void BuildC(VisualElement root)
        {
            StyleRoot(root);
            Header(root, "GH-01  GRASSHOPPER", "MAP  /  LOCAL");
            _cStatus = StatusBar(root, K.StatusBlue, "HEADING UP", out _);
            _cRight = Section(root, "NEAR FIELD", "HDG --");
            _cMap = new WireMap3D();
            _cMap.style.flexGrow = 1; _cMap.style.marginBottom = P(8);
            root.Add(_cMap);
            var lg = Row(root, P(60));
            LegendInto(lg);
        }

        void UpdateC()
        {
            if (_cStatus == null || _cMap == null) return;
            ResolveBody();
            GatherPois();
            float range = Mathf.Max(25f, localRangeMeters);
            Txt(_cStatus, "HEADING UP  \u00b7  3D WIRE  \u00b7  " + Mathf.RoundToInt(range * 2f) + " m  \u00b7  " + _cBodyLabel);
            Txt(_cRight, "HDG " + _rover.HeadingDeg.ToString("000.0") + "\u00b0");

            var size = _cMap.PixelSize;
            if (size.x < 64 || size.y < 64) return;                  // layout not resolved yet
            if (_wire == null) _wire = new WireTerrain(_rover.transform);
            if (_heightSource == null || _heightSourceScene != _bodyScene)
            {
                _heightSource = RoverTerrainSources.Resolve(_body, _bodyScene);
                _heightSourceScene = _bodyScene;
                _wire.Invalidate();
            }
            // Small render texture: capped width, same aspect as the screen slot.
            float k = size.x > wireMaxWidth ? wireMaxWidth / (float)size.x : 1f;
            if (!_wire.EnsureTarget(Mathf.RoundToInt(size.x * k), Mathf.RoundToInt(size.y * k), out bool newTarget)) return;
            if (newTarget) _cMap.SetTexture(_wire.Texture);
            var pos = _rover.transform.position;
            _wire.Tick(pos, _rover.HeadingDeg, range, _heightSource);
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            _cMap.SetOverlay(_wire, pos, _rover.HeadingDeg, range, _pois, markerScale);
            float ov = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000f / System.Diagnostics.Stopwatch.Frequency;
            wireOverlayMsAvg = wireOverlayMsAvg <= 0f ? ov : wireOverlayMsAvg * 0.9f + ov * 0.1f;
            wireRebuildMsLast = _wire.RebuildMsLast; wireRebuildMsAvg = _wire.RebuildMsAvg; wireRebuildMsMax = _wire.RebuildMsMax; wireRebuilds = _wire.Rebuilds;
            wireRenderMsLast = _wire.RenderMsLast; wireRenderMsAvg = _wire.RenderMsAvg; wireRenderMsMax = _wire.RenderMsMax; wireRenders = _wire.Renders;
        }

        // ================================================================== SCREEN D: MAP / REGION
        Label _dStatus, _dRight;
        RegionMap _dMap;

        void BuildD(VisualElement root)
        {
            StyleRoot(root);
            Header(root, "GH-01  GRASSHOPPER", "MAP  /  REGION");
            _dStatus = StatusBar(root, K.StatusBlue, "NORTH UP  \u00b7  LANDING REGION", out _);
            _dRight = Section(root, "SURFACE CHART", "--");
            _dMap = new RegionMap();
            _dMap.style.flexGrow = 1; _dMap.style.marginBottom = P(8);
            root.Add(_dMap);
            var lg = Row(root, P(60));
            LegendInto(lg);
        }

        void UpdateD()
        {
            if (_dMap == null) return;
            ResolveBody();
            GatherPois();
            var rover = new Vector2(_rover.transform.position.x, _rover.transform.position.z);
            bool relief = _body != null && _body.surfaceMap != null && _body.surfaceMapRect.width >= 10f;
            Rect rect = relief ? _body.surfaceMapRect : new Rect(rover.x - regionFallbackSpanMeters * 0.5f, rover.y - regionFallbackSpanMeters * 0.5f, regionFallbackSpanMeters, regionFallbackSpanMeters);
            _dMap.SetData(relief ? _body.surfaceMap : null, rect, rover, _rover.HeadingDeg, _pois, reliefBrightness, markerScale);
            Txt(_dStatus, "NORTH UP  \u00b7  LANDING REGION  \u00b7  " + _cBodyLabel);
            Txt(_dRight, FormatSpan(rect.width));
        }

        static string FormatSpan(float m) => m >= 1000f ? (m / 1000f).ToString(m >= 10000f ? "0" : "0.#") + " km" : Mathf.RoundToInt(m) + " m";

        // ------------------------------------------------------------------ shared map data
        void ResolveBody()
        {
            string scene = SceneManager.GetActiveScene().name;
            if (scene == _bodyScene && _body != null) return;
            _bodyScene = scene;
            var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
            _body = x != null && x.Galaxy != null ? x.Galaxy.FindBodyByScene(scene) : null;
            _cBodyLabel = _body != null ? _body.displayName.ToUpperInvariant() : "SURFACE";
        }

        void GatherPois()
        {
            if (Time.unscaledTime < _poiNext) return;
            _poiNext = Time.unscaledTime + 0.75f;
            _pois.Clear();
            var session = XenoarchRuntime.Session;
            if (session == null || _body == null) return;
            var x = session.Exploration;
            foreach (var k in KnownSites.OnBody(x, _body.Id))
                _pois.Add(new Poi { xz = k.Map, kind = PoiKind.Site, label = k.Label(), dim = k.Cleared });
            var vdir = DMI.Xenoarch.Valuables.ValuableSiteDirector.Instance;
            if (vdir != null && session.Valuables != null)
                foreach (var v in vdir.Sites)
                    if (session.Valuables.IsRevealed(v.id) && !session.Valuables.IsCollected(v.id))
                        _pois.Add(new Poi { xz = new Vector2(v.position.x, v.position.z), kind = PoiKind.Cache, label = "Cache" });
            if (session.Waypoints != null)
                foreach (var w in session.Waypoints.OnBody(_body.Id))
                    _pois.Add(new Poi { xz = w.Xz, kind = PoiKind.Waypoint, label = w.name });
            if (_body.hasBaseLanding)
                _pois.Add(new Poi { xz = new Vector2(_body.baseLanding.x, _body.baseLanding.z), kind = PoiKind.Base, label = "Base" });
            var shuttle = ShuttleDirector.Instance != null ? ShuttleDirector.Instance.Shuttle : null;
            if (shuttle != null)
                _pois.Add(new Poi { xz = new Vector2(shuttle.transform.position.x, shuttle.transform.position.z), kind = PoiKind.Shuttle, label = "Shuttle" });
            else if (ShuttleFlight.TryGetParkedWorldPose(out var parkedShuttle, out _, out _))
                _pois.Add(new Poi { xz = new Vector2(parkedShuttle.x, parkedShuttle.z), kind = PoiKind.Shuttle, label = "Shuttle" });
        }

        static void LegendInto(VisualElement row)
        {
            row.style.flexWrap = Wrap.Wrap; row.style.height = StyleKeyword.Auto; row.style.alignContent = Align.FlexStart;
            LegendItem(row, K.Cyan, "ROVER");
            LegendItem(row, K.SiteRed, "DIG SITE");
            LegendItem(row, K.Landing, "SHUTTLE / LZ");
            LegendItem(row, K.Amber, "WAYPOINT");
            LegendItem(row, K.Yellow, "CACHE");
            LegendItem(row, K.CyanMid, "BASE");
        }

        static void LegendItem(VisualElement row, Color dot, string text)
        {
            var it = Row(row);
            it.style.alignItems = Align.Center; it.style.marginRight = P(14); it.style.marginBottom = P(4);
            var d = Div(it); d.style.width = P(7); d.style.height = P(7); d.style.backgroundColor = dot; d.style.marginRight = P(6);
            d.style.borderTopLeftRadius = d.style.borderTopRightRadius = d.style.borderBottomLeftRadius = d.style.borderBottomRightRadius = P(4);
            Lbl(it, text, P(11), K.Label, false);
        }

        // ------------------------------------------------------------------ region map element
        sealed class RegionMap : VisualElement
        {
            readonly VisualElement _ground;
            readonly VisualElement _overlay;
            readonly List<Label> _labels = new List<Label>(24);
            readonly Label _scaleLbl;
            readonly Label[] _compass = new Label[4];
            Rect _world;
            Vector2 _rover;
            float _heading, _ms = 1f;
            readonly List<Poi> _poi = new List<Poi>(32);
            bool _has, _hasRelief;
            // layout cache (map -> px)
            Vector2 _origin, _center; float _scale;
            float _barPx;

            public RegionMap()
            {
                pickingMode = PickingMode.Ignore;
                style.backgroundColor = K.BgDeep; Border(this, K.Grid, 1);
                style.overflow = Overflow.Hidden;
                _ground = new VisualElement { pickingMode = PickingMode.Ignore };
                _ground.style.position = Position.Absolute;
                _ground.style.display = DisplayStyle.None;
                _ground.style.backgroundSize = new BackgroundSize(Length.Percent(100f), Length.Percent(100f));
                Add(_ground);
                _overlay = new VisualElement { pickingMode = PickingMode.Ignore };
                _overlay.style.position = Position.Absolute; _overlay.style.left = 0; _overlay.style.right = 0; _overlay.style.top = 0; _overlay.style.bottom = 0;
                _overlay.generateVisualContent += Paint;
                Add(_overlay);
                _scaleLbl = Lbl(_overlay, "", P(11), K.White, false);
                _scaleLbl.style.position = Position.Absolute;
                string[] cn = { "N", "E", "S", "W" };
                for (int i = 0; i < 4; i++)
                {
                    _compass[i] = Lbl(_overlay, cn[i], P(10), i == 0 ? K.Yellow : K.Label, i == 0);
                    _compass[i].style.position = Position.Absolute; _compass[i].style.width = 18; _compass[i].style.unityTextAlign = TextAnchor.MiddleCenter;
                }
                RegisterCallback<GeometryChangedEvent>(_ => { if (_has) Relayout(); });
            }

            public void SetData(Texture2D relief, Rect world, Vector2 rover, float headingDeg, List<Poi> pois, float brightness, float markerScale)
            {
                _world = world; _rover = rover; _heading = headingDeg; _ms = markerScale;
                _poi.Clear(); _poi.AddRange(pois);
                _has = true;
                _hasRelief = relief != null;
                if (relief != null)
                {
                    _ground.style.display = DisplayStyle.Flex;
                    _ground.style.backgroundImage = new StyleBackground(relief);
                    float b = Mathf.Clamp(brightness, 0.2f, 3f) * 0.8f;
                    _ground.style.unityBackgroundImageTintColor = new Color(Mathf.Min(1f, 0.55f * b), Mathf.Min(1f, 0.85f * b), Mathf.Min(1f, 1f * b), 1f);
                }
                else _ground.style.display = DisplayStyle.None;
                Relayout();
            }

            internal static float NiceLength(float m)
            {
                if (m <= 0f) return 1f;
                float pow = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(m)));
                float n = m / pow;
                float nice = n < 1.5f ? 1f : n < 3.5f ? 2f : n < 7.5f ? 5f : 10f;
                return nice * pow;
            }

            Vector2 ToPx(Vector2 w) => new Vector2(_origin.x + (w.x - _center.x) * _scale, _origin.y - (w.y - _center.y) * _scale);

            void Relayout()
            {
                var r = contentRect;
                if (r.width < 8f || r.height < 8f) return;
                bool relief = _hasRelief;
                _origin = new Vector2(r.width * 0.5f, r.height * 0.5f);
                if (relief)
                {
                    _scale = Mathf.Min(r.width / _world.width, r.height / _world.height);
                    _center = _world.center;
                    _ground.style.left = _origin.x - _world.width * 0.5f * _scale;
                    _ground.style.top = _origin.y - _world.height * 0.5f * _scale;
                    _ground.style.width = _world.width * _scale;
                    _ground.style.height = _world.height * _scale;
                }
                else
                {
                    _scale = Mathf.Min(r.width, r.height) / Mathf.Max(1f, _world.width);
                    _center = _rover;
                }
                float meters = NiceLength(r.width * 0.2f / _scale);
                _barPx = meters * _scale;
                float sx = 16f, sy = r.height - 22f;
                _scaleLbl.text = FormatSpan(meters);
                _scaleLbl.style.left = sx; _scaleLbl.style.top = sy - P(11) - 8f; _scaleLbl.style.width = _barPx;
                _scaleLbl.style.unityTextAlign = TextAnchor.MiddleCenter;
                // compass N / E / S / W at the top-right
                float ccx = r.width - 40f, ccy = 40f, cr = 28f - 9f;
                _compass[0].style.left = ccx - 9f; _compass[0].style.top = ccy - cr - 9f;
                _compass[1].style.left = ccx + cr - 9f; _compass[1].style.top = ccy - 9f;
                _compass[2].style.left = ccx - 9f; _compass[2].style.top = ccy + cr - 9f;
                _compass[3].style.left = ccx - cr - 9f; _compass[3].style.top = ccy - 9f;

                // marker labels
                int used = 0;
                for (int i = 0; i < _poi.Count && used < 24; i++)
                {
                    var p = _poi[i];
                    if (string.IsNullOrEmpty(p.label)) continue;
                    var px = ToPx(p.xz);
                    if (px.x < -30f || px.y < -30f || px.x > r.width + 30f || px.y > r.height + 30f) continue;
                    Label l;
                    if (used < _labels.Count) l = _labels[used];
                    else
                    {
                        l = Lbl(_overlay, "", P(12), K.White, false);
                        l.style.position = Position.Absolute; l.style.width = 160f; l.style.unityTextAlign = TextAnchor.UpperCenter;
                        _labels.Add(l);
                    }
                    used++;
                    l.style.display = DisplayStyle.Flex;
                    if (l.text != p.label) l.text = p.label;
                    l.style.color = p.kind == PoiKind.Site ? (p.dim ? K.Label : K.SiteRed) : K.White;
                    l.style.left = px.x - 80f; l.style.top = px.y + 20f * _ms;
                }
                for (int i = used; i < _labels.Count; i++) _labels[i].style.display = DisplayStyle.None;
                _overlay.MarkDirtyRepaint();
            }

            void Paint(MeshGenerationContext ctx)
            {
                var r = contentRect;
                if (!_has || r.width < 8f || r.height < 8f) return;
                var p = ctx.painter2D;
                p.lineCap = LineCap.Butt;
                // grid every nice step (about 6 columns)
                float step = NiceLength(r.width / 6f / _scale);
                float x0 = _center.x + (0f - _origin.x) / _scale, x1 = _center.x + (r.width - _origin.x) / _scale;
                float z1 = _center.y + _origin.y / _scale, z0 = _center.y - (r.height - _origin.y) / _scale;
                p.lineWidth = 1f; p.strokeColor = A(K.Grid, 0.55f);
                for (float gx = Mathf.Ceil(x0 / step) * step; gx <= x1; gx += step)
                { float px = ToPx(new Vector2(gx, 0f)).x; Line(p, new Vector2(px, 0f), new Vector2(px, r.height)); p.Stroke(); }
                for (float gz = Mathf.Ceil(z0 / step) * step; gz <= z1; gz += step)
                { float py = ToPx(new Vector2(0f, gz)).y; Line(p, new Vector2(0f, py), new Vector2(r.width, py)); p.Stroke(); }

                // scale bar
                float sx = 16f, sy = r.height - 22f;
                p.lineWidth = 2f; p.strokeColor = K.White;
                Line(p, new Vector2(sx, sy), new Vector2(sx + _barPx, sy)); p.Stroke();
                Line(p, new Vector2(sx, sy - 4f), new Vector2(sx, sy + 4f)); p.Stroke();
                Line(p, new Vector2(sx + _barPx, sy - 4f), new Vector2(sx + _barPx, sy + 4f)); p.Stroke();
                // compass ring
                p.lineWidth = 1f; p.strokeColor = K.CyanDim;
                CirclePath(p, r.width - 40f, 40f, 28f, 36); p.Stroke();

                // glow under bright markers
                for (int i = 0; i < _poi.Count; i++)
                {
                    var q = ToPx(_poi[i].xz);
                    if (q.x < -30f || q.y < -30f || q.x > r.width + 30f || q.y > r.height + 30f) continue;
                    Color g = MarkerColor(_poi[i].kind);
                    p.fillColor = A(g, 0.14f); CirclePath(p, q.x, q.y, 20f * _ms, 24); p.Fill();
                    p.fillColor = A(g, 0.22f); CirclePath(p, q.x, q.y, 13f * _ms, 20); p.Fill();
                }
                for (int i = 0; i < _poi.Count; i++)
                {
                    var q = ToPx(_poi[i].xz);
                    if (q.x < -30f || q.y < -30f || q.x > r.width + 30f || q.y > r.height + 30f) continue;
                    DrawMarker(p, q, _poi[i].kind, _poi[i].dim, _ms);
                }
                // rover (north-up chart: arrow rotates with heading)
                var rp = ToPx(_rover);
                p.fillColor = A(K.Cyan, 0.35f); CirclePath(p, rp.x, rp.y, 18f * _ms, 24); p.Fill();
                float ah = _heading * Mathf.Deg2Rad;
                var f = new Vector2(Mathf.Sin(ah), -Mathf.Cos(ah));
                var rt = new Vector2(-f.y, f.x);
                float sz = 18f * _ms;
                var tip = rp + f * sz;
                var l2 = rp - f * sz * 0.7f - rt * sz * 0.65f;
                var r2 = rp - f * sz * 0.7f + rt * sz * 0.65f;
                Poly(p, tip, l2, rp, r2);
                p.fillColor = K.Cyan; p.Fill();
                p.lineWidth = 1f; p.strokeColor = K.White; p.Stroke();
            }

            internal static Color MarkerColor(PoiKind k)
            {
                switch (k)
                {
                    case PoiKind.Site: return K.SiteRed;
                    case PoiKind.Shuttle: return K.Landing;
                    case PoiKind.Waypoint: return K.Amber;
                    case PoiKind.Cache: return K.Yellow;
                    default: return K.CyanMid;
                }
            }

            internal static void DrawMarker(Painter2D p, Vector2 q, PoiKind kind, bool dim, float m)
            {
                var c = MarkerColor(kind);
                if (dim) c = A(c, 0.5f);
                p.lineCap = LineCap.Butt;
                switch (kind)
                {
                    case PoiKind.Site:
                        p.lineWidth = 2f; p.strokeColor = c;
                        CirclePath(p, q.x, q.y, 11f * m, 24); p.Stroke();
                        p.fillColor = c; CirclePath(p, q.x, q.y, 4f * m, 12); p.Fill();
                        Line(p, q + new Vector2(-16f, 0f) * m, q + new Vector2(-11f, 0f) * m); p.Stroke();
                        Line(p, q + new Vector2(11f, 0f) * m, q + new Vector2(16f, 0f) * m); p.Stroke();
                        Line(p, q + new Vector2(0f, -16f) * m, q + new Vector2(0f, -11f) * m); p.Stroke();
                        Line(p, q + new Vector2(0f, 11f) * m, q + new Vector2(0f, 16f) * m); p.Stroke();
                        break;
                    case PoiKind.Shuttle:
                        Poly(p, q + new Vector2(0f, -10f) * m, q + new Vector2(8f, 8f) * m, q + new Vector2(-8f, 8f) * m);
                        p.fillColor = c; p.Fill(); p.lineWidth = 1f; p.strokeColor = K.White; p.Stroke();
                        break;
                    case PoiKind.Waypoint:
                        Poly(p, q + new Vector2(0f, -8f) * m, q + new Vector2(8f, 0f) * m, q + new Vector2(0f, 8f) * m, q + new Vector2(-8f, 0f) * m);
                        p.fillColor = c; p.Fill(); p.lineWidth = 1f; p.strokeColor = K.White; p.Stroke();
                        break;
                    case PoiKind.Cache:
                    {
                        var pts = new Vector2[8];
                        for (int i = 0; i < 8; i++)
                        {
                            float ang = (-90f + i * 45f) * Mathf.Deg2Rad;
                            float rr = (i % 2 == 0 ? 9f : 3.5f) * m;
                            pts[i] = q + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * rr;
                        }
                        Poly(p, pts);
                        p.fillColor = c; p.Fill(); p.lineWidth = 1f; p.strokeColor = K.White; p.Stroke();
                        break;
                    }
                    default:
                        Poly(p, q + new Vector2(-7f, -7f) * m, q + new Vector2(7f, -7f) * m, q + new Vector2(7f, 7f) * m, q + new Vector2(-7f, 7f) * m);
                        p.fillColor = c; p.Fill(); p.lineWidth = 1f; p.strokeColor = K.White; p.Stroke();
                        break;
                }
            }
        }

        // ------------------------------------------------------------------ Screen C: 3D wire terrain
        /// <summary>
        /// A tiny dedicated camera that renders a procedural wire terrain (41 x 41 grid, disc-masked) into a RenderTexture.
        /// The mesh is drawn with Graphics.DrawMesh restricted to that camera (nothing else in the world sees it) and is rebuilt
        /// only when the rover has moved one cell (about 10 m at the default 200 m radius). Heading-up is just the camera
        /// orbiting behind the rover. Ground heights come from Unity Terrain (Digger terrain included), then a downward raycast
        /// (meshes / planet colliders such as Tony's Moon), then flat.
        /// </summary>
        sealed class WireTerrain
        {
            const int Cells = 40;
            const int VN = Cells + 1;
            const float TiltDeg = 30f;
            static readonly int ZWriteId = Shader.PropertyToID("_ZW");
            static readonly int OffFId = Shader.PropertyToID("_OffF");
            static readonly int OffUId = Shader.PropertyToID("_OffU");

            readonly Transform _rover;
            readonly GameObject _go;
            readonly Camera _cam;
            readonly Mesh _mesh;
            readonly Material _fillMat, _lineMat;
            readonly int _layer;
            readonly float[] _h = new float[VN * VN];
            readonly bool[] _in = new bool[VN * VN];
            readonly Vector3[] _v = new Vector3[2 * VN * VN];
            readonly Color[] _c = new Color[2 * VN * VN];
            readonly List<int> _tri = new List<int>(Cells * Cells * 6);
            readonly List<int> _lines = new List<int>(Cells * Cells * 4);
            RenderTexture _rt;
            Vector3 _center;
            float _cell, _radius, _meanH;
            bool _built;

            public RenderTexture Texture => _rt;
            public float RebuildMsLast, RebuildMsAvg, RebuildMsMax, RenderMsLast, RenderMsAvg, RenderMsMax;
            public int Rebuilds, Renders;
            public float MeanHeight => _meanH;

            public WireTerrain(Transform rover)
            {
                _rover = rover;
                _layer = ResolveLayer();
                _go = new GameObject("Rover Map Camera (wire)");
                _cam = _go.AddComponent<Camera>();
                _cam.enabled = false;                          // rendered by hand at the screen's refresh rate
                _cam.clearFlags = CameraClearFlags.SolidColor;
                _cam.backgroundColor = K.BgDeep;
                _cam.cullingMask = 1 << _layer;
                _cam.fieldOfView = 36.87f;                     // vertical; matches the mockup framing (f = 1.5 x height)
                _cam.nearClipPlane = 1f;
                _cam.farClipPlane = 1000f;
                _cam.allowHDR = false;
                _cam.allowMSAA = true;
                _cam.useOcclusionCulling = false;
                _cam.depth = -50f;
                var ad = _cam.GetUniversalAdditionalCameraData();
                if (ad != null)
                {
                    ad.renderShadows = false;
                    ad.renderPostProcessing = false;
                    ad.requiresDepthOption = CameraOverrideOption.Off;
                    ad.requiresColorOption = CameraOverrideOption.Off;
                    ad.antialiasing = AntialiasingMode.None;
                }

                var sh = Resources.Load<Shader>("Shaders/Xenoarch_RoverMapWire");
                if (sh == null) sh = Shader.Find("Sprites/Default");
                _fillMat = new Material(sh) { name = "RoverMapWire Fill", hideFlags = HideFlags.HideAndDontSave };
                _fillMat.SetFloat(ZWriteId, 1f); _fillMat.SetFloat(OffFId, 1f); _fillMat.SetFloat(OffUId, 1f);
                _fillMat.renderQueue = 2000;
                _lineMat = new Material(sh) { name = "RoverMapWire Lines", hideFlags = HideFlags.HideAndDontSave };
                _lineMat.SetFloat(ZWriteId, 0f); _lineMat.SetFloat(OffFId, -1f); _lineMat.SetFloat(OffUId, -1f);
                _lineMat.renderQueue = 2100;

                _mesh = new Mesh { name = "RoverMapWire", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt16 };
                _mesh.MarkDynamic();
            }

            /// <summary>The first layer named RoverMapWire, else the highest unnamed layer. (No TagManager edit needed: DrawMesh is camera-restricted.)</summary>
            static int ResolveLayer()
            {
                int l = LayerMask.NameToLayer("RoverMapWire");
                if (l >= 0) return l;
                for (int i = 31; i >= 8; i--) if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) return i;
                return 31;
            }

            public bool EnsureTarget(int w, int h, out bool created)
            {
                created = false;
                w = Mathf.Clamp(w, 64, 1600); h = Mathf.Clamp(h, 64, 1200);
                if (_rt != null && Mathf.Abs(_rt.width - w) <= 8 && Mathf.Abs(_rt.height - h) <= 8) return true;
                if (_rt != null) { _cam.targetTexture = null; _rt.Release(); Destroy(_rt); _rt = null; }
                _rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { name = "Rover_LocalWireRT", antiAliasing = 4, filterMode = FilterMode.Bilinear, useMipMap = false, wrapMode = TextureWrapMode.Clamp };
                if (!_rt.Create()) { Destroy(_rt); _rt = null; return false; }
                _cam.targetTexture = _rt;
                created = true;
                return true;
            }

            static Color Lin(Color c) => QualitySettings.activeColorSpace == ColorSpace.Linear ? c.linear : c;

            void Rebuild(Vector3 p, float radius, IRoverTerrainHeightSource src)
            {
                long t0 = Stopwatch.GetTimestamp();
                _radius = radius; _cell = 2f * radius / Cells;
                src.Begin(p, radius, _rover);
                float g0 = src.Sample(p.x, p.z, p.y);
                if (float.IsNaN(g0)) g0 = p.y - 0.4f;
                _center = new Vector3(p.x, g0, p.z);
                double sum = 0; int cnt = 0;
                for (int j = 0; j < VN; j++)
                    for (int i = 0; i < VN; i++)
                    {
                        float dx = -radius + i * _cell, dz = -radius + j * _cell;
                        float h = src.Sample(p.x + dx, p.z + dz, p.y);
                        if (float.IsNaN(h)) h = g0;
                        int idx = j * VN + i;
                        _h[idx] = h;
                        _in[idx] = dx * dx + dz * dz <= radius * radius;
                        if (_in[idx]) { sum += h; cnt++; }
                    }
                _meanH = cnt > 0 ? (float)(sum / cnt) : g0;

                int off = VN * VN;
                float hScale = 0.18f * radius;
                for (int j = 0; j < VN; j++)
                    for (int i = 0; i < VN; i++)
                    {
                        int idx = j * VN + i;
                        float dx = -radius + i * _cell, dz = -radius + j * _cell;
                        float dist01 = Mathf.Sqrt(dx * dx + dz * dz) / radius;
                        float edge = Mathf.Max(0f, (dist01 - 0.55f) / 0.45f);
                        float hh = Mathf.Clamp01(0.5f + (_h[idx] - g0) / hScale);
                        var v = new Vector3(dx, _h[idx] - g0, dz);
                        _v[idx] = v; _v[off + idx] = v;
                        float glow = Mathf.Clamp01((0.85f + 0.35f * hh) * (1f - 0.88f * edge) * 0.62f);
                        _c[off + idx] = Lin(Color.Lerp(K.BgDeep, K.Cyan, glow));
                        _c[idx] = Lin(Color.Lerp(K.BgDeep, K.Section, 0.55f * (1f - edge) * (0.4f + 0.6f * hh)));
                    }

                _tri.Clear(); _lines.Clear();
                float r2 = radius * radius;
                for (int j = 0; j < Cells; j++)
                    for (int i = 0; i < Cells; i++)
                    {
                        float cx = -radius + (i + 0.5f) * _cell, cz = -radius + (j + 0.5f) * _cell;
                        if (cx * cx + cz * cz > r2) continue;
                        int a = j * VN + i, b = a + 1, c = a + VN, d = c + 1;
                        _tri.Add(a); _tri.Add(c); _tri.Add(b);
                        _tri.Add(b); _tri.Add(c); _tri.Add(d);
                    }
                for (int j = 0; j < VN; j++)
                    for (int i = 0; i < VN; i++)
                    {
                        int idx = j * VN + i;
                        if (!_in[idx]) continue;
                        if (i < Cells && _in[idx + 1]) { _lines.Add(off + idx); _lines.Add(off + idx + 1); }
                        if (j < Cells && _in[idx + VN]) { _lines.Add(off + idx); _lines.Add(off + idx + VN); }
                    }

                _mesh.Clear();
                _mesh.SetVertices(_v);
                _mesh.SetColors(_c);
                _mesh.subMeshCount = 2;
                _mesh.SetTriangles(_tri, 0, false);
                _mesh.SetIndices(_lines, MeshTopology.Lines, 1, false);
                _mesh.bounds = new Bounds(Vector3.zero, new Vector3(2f * radius + 20f, 4f * radius, 2f * radius + 20f));
                src.End();
                _built = true;
                Record(ref RebuildMsLast, ref RebuildMsAvg, ref RebuildMsMax, ref Rebuilds, Stopwatch.GetTimestamp() - t0);
            }

            static void Record(ref float last, ref float avg, ref float max, ref int count, long ticks)
            {
                float ms = ticks * 1000f / Stopwatch.Frequency;
                last = ms; if (ms > max) max = ms;
                avg = count == 0 ? ms : avg * 0.9f + ms * 0.1f;
                count++;
            }

            public void Invalidate() { _built = false; }

            public void SetActive(bool on) { if (_go != null && _go.activeSelf != on) _go.SetActive(on); }

            public void ResetStats() { RebuildMsLast = RebuildMsAvg = RebuildMsMax = RenderMsLast = RenderMsAvg = RenderMsMax = 0f; Rebuilds = Renders = 0; }

            /// <summary>Update the mesh if needed, place the camera behind the rover and render one frame into the RT.</summary>
            public void Tick(Vector3 p, float headingDeg, float radius, IRoverTerrainHeightSource src)
            {
                if (_rt == null) return;
                float dx = p.x - _center.x, dz = p.z - _center.z;
                if (!_built || !Mathf.Approximately(radius, _radius) || dx * dx + dz * dz > _cell * _cell) Rebuild(p, radius, src);

                long t0 = Stopwatch.GetTimestamp();
                float gy = Height(p.x, p.z);
                float h = headingDeg * Mathf.Deg2Rad;
                var fwd = new Vector3(Mathf.Sin(h), 0f, Mathf.Cos(h));
                var camPos = new Vector3(p.x, gy, p.z) - fwd * (1.2f * radius) + Vector3.up * (0.75f * radius);
                _cam.transform.SetPositionAndRotation(camPos, Quaternion.Euler(TiltDeg, headingDeg, 0f));
                _cam.nearClipPlane = Mathf.Max(1f, radius * 0.01f);
                _cam.farClipPlane = 4f * radius;

                var m = Matrix4x4.Translate(_center);
                Graphics.DrawMesh(_mesh, m, _fillMat, _layer, _cam, 0, null, ShadowCastingMode.Off, false);
                Graphics.DrawMesh(_mesh, m, _lineMat, _layer, _cam, 1, null, ShadowCastingMode.Off, false);
                _cam.Render();
                Record(ref RenderMsLast, ref RenderMsAvg, ref RenderMsMax, ref Renders, Stopwatch.GetTimestamp() - t0);
            }

            /// <summary>Ground height (world y) from the cached grid (bilinear, clamped to the grid).</summary>
            public float Height(float x, float z)
            {
                if (!_built) return _center.y;
                float fx = Mathf.Clamp((x - (_center.x - _radius)) / _cell, 0f, Cells - 0.001f);
                float fz = Mathf.Clamp((z - (_center.z - _radius)) / _cell, 0f, Cells - 0.001f);
                int i = (int)fx, j = (int)fz;
                float tx = fx - i, tz = fz - j;
                float h00 = _h[j * VN + i], h10 = _h[j * VN + i + 1], h01 = _h[(j + 1) * VN + i], h11 = _h[(j + 1) * VN + i + 1];
                return Mathf.Lerp(Mathf.Lerp(h00, h10, tx), Mathf.Lerp(h01, h11, tx), tz);
            }

            /// <summary>World point to RT pixels (y down). False when behind the camera.</summary>
            public bool Project(Vector3 world, out Vector2 px)
            {
                px = default;
                if (_rt == null) return false;
                var sp = _cam.WorldToScreenPoint(world);
                if (sp.z <= _cam.nearClipPlane) return false;
                px = new Vector2(sp.x, _rt.height - sp.y);
                return true;
            }

            public void Dispose()
            {
                if (_rt != null) { if (_cam != null) _cam.targetTexture = null; _rt.Release(); Destroy(_rt); _rt = null; }
                if (_mesh != null) Destroy(_mesh);
                if (_fillMat != null) Destroy(_fillMat);
                if (_lineMat != null) Destroy(_lineMat);
                if (_go != null) Destroy(_go);
            }
        }

        // ------------------------------------------------------------------ Screen C element: RT image + projected overlay
        sealed class WireMap3D : VisualElement
        {
            const int RingPts = 97;
            struct Mk { public Vector2 ground, top; public PoiKind kind; public bool dim; public string text; }
            static readonly System.Comparison<Mk> FarToNear = (a, b) => a.ground.y.CompareTo(b.ground.y);

            readonly VisualElement _image, _overlay;
            readonly List<Label> _marks = new List<Label>(24);
            readonly Label _info1, _info2, _scaleLbl, _northLbl, _hdgLbl, _compassN;
            readonly Vector2[][] _rings = { new Vector2[RingPts], new Vector2[RingPts], new Vector2[RingPts] };
            readonly List<Mk> _mk = new List<Mk>(32);
            readonly Vector2[] _arrow = new Vector2[4];
            Vector2 _roverGround, _northPx;
            bool _has, _hasArrow, _hasNorth;
            float _barPx, _ms = 1f;

            public Vector2Int PixelSize
            {
                get
                {
                    var r = _overlay.contentRect;
                    if (float.IsNaN(r.width) || float.IsNaN(r.height)) return Vector2Int.zero;
                    return new Vector2Int(Mathf.RoundToInt(r.width), Mathf.RoundToInt(r.height));
                }
            }

            public WireMap3D()
            {
                pickingMode = PickingMode.Ignore;
                style.backgroundColor = K.BgDeep; Border(this, K.Grid, 1);
                style.overflow = Overflow.Hidden;
                _image = new VisualElement { pickingMode = PickingMode.Ignore };
                _image.style.position = Position.Absolute; _image.style.left = 0; _image.style.right = 0; _image.style.top = 0; _image.style.bottom = 0;
                _image.style.backgroundSize = new BackgroundSize(Length.Percent(100f), Length.Percent(100f));
                Add(_image);
                _overlay = new VisualElement { pickingMode = PickingMode.Ignore };
                _overlay.style.position = Position.Absolute; _overlay.style.left = 0; _overlay.style.right = 0; _overlay.style.top = 0; _overlay.style.bottom = 0;
                _overlay.generateVisualContent += Paint;
                Add(_overlay);
                _info1 = AbsLabel("3D WIRE  \u00b7  TILT 30\u00b0", P(11), K.Label, false, 220f, TextAnchor.UpperLeft);
                _info2 = AbsLabel("", P(11), K.Label, false, 220f, TextAnchor.UpperLeft);
                _info1.style.left = 16f; _info1.style.top = 14f;
                _info2.style.left = 16f; _info2.style.top = 14f + P(14);
                _scaleLbl = AbsLabel("", P(11), K.White, false, 120f, TextAnchor.UpperCenter);
                _northLbl = AbsLabel("N", P(14), K.Yellow, true, 24f, TextAnchor.UpperCenter);
                _hdgLbl = AbsLabel("HDG", P(6), K.Label, false, 36f, TextAnchor.UpperCenter);
                _compassN = AbsLabel("N", P(8), K.Yellow, true, 18f, TextAnchor.UpperCenter);
                _northLbl.style.display = DisplayStyle.None;
            }

            Label AbsLabel(string text, float size, Color color, bool bold, float width, TextAnchor anchor)
            {
                var l = Lbl(_overlay, text, size, color, bold);
                l.style.position = Position.Absolute; l.style.width = width; l.style.unityTextAlign = anchor;
                return l;
            }

            public void SetTexture(RenderTexture rt)
            {
                _image.style.backgroundImage = new StyleBackground(Background.FromRenderTexture(rt));
            }

            static void Place(Label l, float cx, float top) { l.style.left = cx - l.style.width.value.value * 0.5f; l.style.top = top; }

            public void SetOverlay(WireTerrain wt, Vector3 rp, float heading, float radius, List<Poi> pois, float markerScale)
            {
                var rt = wt.Texture;
                var el = _overlay.contentRect;
                if (rt == null || el.width < 8f || el.height < 8f) return;
                _has = true; _ms = markerScale;
                float sx = el.width / rt.width, sy = el.height / rt.height;
                float hr = heading * Mathf.Deg2Rad;
                var fwd = new Vector3(Mathf.Sin(hr), 0f, Mathf.Cos(hr));
                var right = new Vector3(Mathf.Cos(hr), 0f, -Mathf.Sin(hr));
                float rg = wt.Height(rp.x, rp.z);

                // range rings draped on the terrain (R/4, R/2, R)
                for (int ri = 0; ri < 3; ri++)
                {
                    float rr = radius * (ri == 0 ? 0.25f : ri == 1 ? 0.5f : 1f);
                    for (int k = 0; k < RingPts; k++)
                    {
                        float a = k / (float)(RingPts - 1) * Mathf.PI * 2f;
                        float wx = rp.x + Mathf.Sin(a) * rr, wz = rp.z + Mathf.Cos(a) * rr;
                        if (wt.Project(new Vector3(wx, wt.Height(wx, wz) + 0.4f, wz), out var px)) _rings[ri][k] = new Vector2(px.x * sx, px.y * sy);
                        else _rings[ri][k] = new Vector2(float.NaN, float.NaN);
                    }
                }

                // POIs: stem + glyph floating above the wire terrain
                _mk.Clear();
                var roverXz = new Vector2(rp.x, rp.z);
                float lift = 30f * markerScale;
                for (int i = 0; i < pois.Count; i++)
                {
                    var poi = pois[i];
                    float dist = (poi.xz - roverXz).magnitude;
                    if (dist > radius * 1.25f) continue;
                    var g = new Vector3(poi.xz.x, wt.Height(poi.xz.x, poi.xz.y), poi.xz.y);
                    if (!wt.Project(g, out var gp)) continue;
                    gp = new Vector2(gp.x * sx, gp.y * sy);
                    string text = poi.label;
                    if (poi.kind == PoiKind.Site && !string.IsNullOrEmpty(text)) text += "  " + Mathf.RoundToInt(dist) + " m";
                    _mk.Add(new Mk { ground = gp, top = new Vector2(gp.x, gp.y - lift), kind = poi.kind, dim = poi.dim, text = text });
                }
                _mk.Sort(FarToNear);

                // rover arrow lying on the ground, pointing forward
                var rgv = new Vector3(rp.x, rg + 0.6f, rp.z);
                float k0 = radius / 200f;
                _hasArrow = wt.Project(rgv, out var rpx);
                _roverGround = new Vector2(rpx.x * sx, rpx.y * sy);
                if (_hasArrow)
                {
                    float[] ax = { 0f, -12f, 0f, 12f }, az = { 22f, -12f, -4f, -12f };
                    for (int i = 0; i < 4; i++)
                    {
                        var w = rgv + right * (ax[i] * k0) + fwd * (az[i] * k0);
                        if (wt.Project(w, out var ap)) _arrow[i] = new Vector2(ap.x * sx, ap.y * sy);
                        else { _hasArrow = false; break; }
                    }
                }

                // north tick on the rim
                float nz = rp.z + radius * 1.16f;
                _hasNorth = wt.Project(new Vector3(rp.x, wt.Height(rp.x, nz) + 0.4f, nz), out var np);
                _northPx = new Vector2(np.x * sx, np.y * sy);
                if (_hasNorth && (_northPx.x < 12f || _northPx.x > el.width - 12f || _northPx.y < 12f || _northPx.y > el.height - 12f)) _hasNorth = false;

                // scale bar: half the radius, measured across the rover's screen-right
                float meters = RegionMap.NiceLength(radius * 0.5f);
                bool a1 = wt.Project(rgv - right * (meters * 0.5f), out var pa), a2 = wt.Project(rgv + right * (meters * 0.5f), out var pb);
                _barPx = a1 && a2 ? Mathf.Abs(pb.x - pa.x) * sx : 0f;
                Txt(_scaleLbl, FormatSpan(meters));
                Place(_scaleLbl, 16f + _barPx * 0.5f, el.height - 22f - P(11) - 10f);

                // text
                float alt = rp.y - wt.MeanHeight;
                Txt(_info2, "ALT " + Signed(alt).Replace("\u00b0", " m"));
                if (_hasNorth) { _northLbl.style.display = DisplayStyle.Flex; Place(_northLbl, _northPx.x, _northPx.y - P(14) - 8f); }
                else _northLbl.style.display = DisplayStyle.None;
                float ccx = el.width - 40f, ccy = 40f, na = -hr;
                Place(_compassN, ccx + Mathf.Sin(na) * 19f, ccy - Mathf.Cos(na) * 19f - 8f);
                Place(_hdgLbl, ccx, ccy - 5f);

                // marker labels (pooled)
                int used = 0;
                for (int i = 0; i < _mk.Count && used < 24; i++)
                {
                    if (string.IsNullOrEmpty(_mk[i].text)) continue;
                    Label l;
                    if (used < _marks.Count) l = _marks[used];
                    else
                    {
                        l = AbsLabel("", P(12), K.White, false, 200f, TextAnchor.UpperCenter);
                        _marks.Add(l);
                    }
                    used++;
                    l.style.display = DisplayStyle.Flex;
                    Txt(l, _mk[i].text);
                    l.style.color = _mk[i].kind == PoiKind.Site ? (_mk[i].dim ? K.Label : K.SiteRed) : K.White;
                    l.style.left = _mk[i].top.x - 100f; l.style.top = _mk[i].top.y - 22f * markerScale - P(12) - 6f;
                }
                for (int i = used; i < _marks.Count; i++) _marks[i].style.display = DisplayStyle.None;
                _overlay.MarkDirtyRepaint();
            }

            static void EllipsePath(Painter2D p, float cx, float cy, float rx, float ry, int seg)
            {
                p.BeginPath();
                for (int i = 0; i < seg; i++)
                {
                    float a = i * (Mathf.PI * 2f / seg);
                    var pt = new Vector2(cx + Mathf.Cos(a) * rx, cy + Mathf.Sin(a) * ry);
                    if (i == 0) p.MoveTo(pt); else p.LineTo(pt);
                }
                p.ClosePath();
            }

            void Paint(MeshGenerationContext ctx)
            {
                var r = _overlay.contentRect;
                if (!_has || r.width < 8f || r.height < 8f) return;
                var p = ctx.painter2D;
                p.lineCap = LineCap.Round;

                // rings (50 / 100 / 200 m style): grid, dim cyan, mid cyan
                Color[] rc = { A(K.Grid, 0.9f), A(K.CyanDim, 0.8f), A(K.CyanMid, 0.65f) };
                float[] rw = { 1.5f, 2f, 2f };
                for (int ri = 0; ri < 3; ri++)
                {
                    p.lineWidth = rw[ri]; p.strokeColor = rc[ri];
                    bool open = false;
                    for (int k = 0; k < RingPts; k++)
                    {
                        var pt = _rings[ri][k];
                        if (float.IsNaN(pt.x)) { if (open) { p.Stroke(); open = false; } continue; }
                        if (!open) { p.BeginPath(); p.MoveTo(pt); open = true; } else p.LineTo(pt);
                    }
                    if (open) p.Stroke();
                }

                // glow pools and halos under the markers
                for (int i = 0; i < _mk.Count; i++)
                {
                    var m = _mk[i];
                    var g = RegionMap.MarkerColor(m.kind);
                    p.fillColor = A(g, 0.14f); EllipsePath(p, m.ground.x, m.ground.y, 16f * _ms, 5f * _ms, 20); p.Fill();
                    p.fillColor = A(g, 0.16f); CirclePath(p, m.top.x, m.top.y, 20f * _ms, 24); p.Fill();
                    p.fillColor = A(g, 0.22f); CirclePath(p, m.top.x, m.top.y, 13f * _ms, 20); p.Fill();
                }
                for (int i = 0; i < _mk.Count; i++)
                {
                    var m = _mk[i];
                    var g = RegionMap.MarkerColor(m.kind);
                    p.lineWidth = 2f; p.strokeColor = A(g, 0.8f);
                    Line(p, m.ground, m.top); p.Stroke();
                    p.lineWidth = 1f; p.strokeColor = A(g, 0.95f);
                    EllipsePath(p, m.ground.x, m.ground.y, 5f * _ms, 2f * _ms, 14); p.Stroke();
                    RegionMap.DrawMarker(p, m.top, m.kind, m.dim, _ms);
                }

                // rover
                if (_hasArrow)
                {
                    p.lineWidth = 1.5f; p.strokeColor = A(K.Cyan, 0.6f);
                    Line(p, _roverGround, _roverGround + new Vector2(0f, -46f)); p.Stroke();
                    p.fillColor = A(K.Cyan, 0.3f); CirclePath(p, _roverGround.x, _roverGround.y, 22f, 28); p.Fill();
                    Poly(p, _arrow[0], _arrow[1], _arrow[2], _arrow[3]);
                    p.fillColor = K.Cyan; p.Fill();
                    p.lineWidth = 1f; p.strokeColor = K.White; p.Stroke();
                }

                // north tick on the rim
                if (_hasNorth)
                {
                    Poly(p, _northPx, _northPx + new Vector2(-5f, 9f), _northPx + new Vector2(5f, 9f));
                    p.fillColor = K.Yellow; p.Fill();
                }

                // scale bar
                if (_barPx > 4f)
                {
                    float sx = 16f, sy = r.height - 22f;
                    p.lineWidth = 2f; p.strokeColor = K.White;
                    Line(p, new Vector2(sx, sy), new Vector2(sx + _barPx, sy)); p.Stroke();
                    Line(p, new Vector2(sx, sy - 4f), new Vector2(sx, sy + 4f)); p.Stroke();
                    Line(p, new Vector2(sx + _barPx, sy - 4f), new Vector2(sx + _barPx, sy + 4f)); p.Stroke();
                }
                // compass ring (heading up: N rotates with the heading)
                p.lineWidth = 1f; p.strokeColor = K.CyanDim;
                CirclePath(p, r.width - 40f, 40f, 28f, 36); p.Stroke();
            }
        }
    }
}
