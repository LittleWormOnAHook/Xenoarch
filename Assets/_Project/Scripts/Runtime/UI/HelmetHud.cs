using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Vehicles;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    [System.Serializable]
    public sealed class HelmetHudSettings
    {
        public bool breathingFog = true;
        [Range(0f, 1f)] public float fogOpacity = 0.13f;
        [Range(0.1f, 1f)] public float fogSize = 0.48f;
        public bool visorDroplets = true;
        [Range(0f, 1f)] public float dropletOpacity = 0.24f;
        [Range(0, 100)] public int dropletCount = 30;
        [Range(0.5f, 4f)] public float dropletSize = 1.4f;
        public bool breathingAudio = true;
        [Range(0f, 1f)] public float breathingVolume = 0.08f;
        [Range(0.5f, 2f)] public float breathingRate = 1f;
    }
    /// <summary>
    /// Space-helmet visor overlay (t108u). Base art: Resources/UI/Helmet_Visor.png (from the reference image Anthony
    /// supplied; its baked bars were removed so live bars sit in the same places). Edges only: the centre is clear.
    /// Pods: top-left OXYGEN + NITROGEN, top-right ENVIRONMENT + CO2, bottom-centre SUIT INTEGRITY.
    /// On by default outdoors where the air is not breathable, off aboard the ship; [H] toggles it.
    /// While visible it pushes the top-right HUD column and the hotbar clear of the pods (HudLayout insets).
    /// Readings are display-only for now (no suffocation/damage): O2/N2 drain slowly outside and refill aboard the
    /// ship, CO2 rises with exertion, suit integrity stays 100% until a damage system exists.
    /// </summary>
    public sealed class HelmetHud : MonoBehaviour
    {
        public const string TextureResource = "UI/Helmet Mask";
        const float W = 1672f, H = 941f; // texture size: pod rectangles below are in its pixels

        [Tooltip("Minutes of suit O2 outdoors at a walk (display only).")] public float o2Minutes = 45f;
        [Tooltip("Helmet visor on when outdoors on airless/hostile bodies (toggle [H]).")] public bool helmetOn = true;
        readonly HelmetHudSettings _fallbackSettings = new HelmetHudSettings();
        HelmetHudSettings Settings => XenoarchRuntime.Session?.Config?.helmetHud ?? _fallbackSettings;

        public static float O2 { get; private set; } = 1f;
        public static float N2 { get; private set; } = 1f;
        public static float CO2 { get; private set; } = 0.1f;
        public static float SuitIntegrity { get; private set; } = 1f;
        public static bool Visible { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { O2 = 1f; N2 = 1f; CO2 = 0.1f; SuitIntegrity = 1f; Visible = false; }

        UIDocument _doc;
        VisualElement _root;
        VisualElement _fog, _drops;
        Texture2D _fogTexture;
        AudioSource _breathSource;
        AudioClip _breathClip;
        float _breathClock;
        Bar _o2, _n2, _co2, _suit;
        Label _env;
        bool _built;
        FirstPersonController _fpc;

        sealed class Bar
        {
            public VisualElement track, fill; public Label value; public bool reverse;
            public void Set(float v01, string text, bool warnHigh)
            {
                v01 = Mathf.Clamp01(v01);
                fill.style.width = Length.Percent(v01 * 100f);
                bool warn = warnHigh ? v01 > 0.6f : v01 < 0.25f;
                fill.style.backgroundColor = warn ? XenoarchPalette.WarnText : (warnHigh ? new Color(0.95f, 0.68f, 0.25f) : new Color(0.3f, 0.85f, 1f));
                if (!ReferenceEquals(value.text, text)) value.text = text;
            }
        }

        void Start()
        {
            var go = new GameObject("[Helmet HUD]");
            go.transform.SetParent(transform, false);
            _doc = go.AddComponent<UIDocument>();
            _doc.panelSettings = XenoarchUI.LoadPanelSettings();
            _doc.sortingOrder = 5; // under the regular HUD (10) and the minimap (40)
            _breathSource = gameObject.AddComponent<AudioSource>();
            _breathSource.playOnAwake = false; _breathSource.loop = true; _breathSource.spatialBlend = 0f;
            _breathClip = MakeBreathClip(); _breathSource.clip = _breathClip;
            _fogTexture = MakeFogTexture();
        }

        void Build()
        {
            var r = _doc != null ? _doc.rootVisualElement : null;
            if (r == null) return;
            XenoarchUI.FillRoot(r); r.pickingMode = PickingMode.Ignore;
            var tex = Resources.Load<Texture2D>(TextureResource);
            _root = new VisualElement { pickingMode = PickingMode.Ignore };
            _root.style.position = Position.Absolute; _root.style.left = 0; _root.style.top = 0; _root.style.right = 0; _root.style.bottom = 0;
            r.Add(_root);
            _fog = Place(new VisualElement { pickingMode = PickingMode.Ignore }, 0, 0, W, H);
            _fog.style.backgroundImage = new StyleBackground(_fogTexture);
            _fog.style.backgroundSize = new BackgroundSize(Length.Percent(100f), Length.Percent(100f));
            _fog.style.transformOrigin = new TransformOrigin(Length.Percent(50f), Length.Percent(68f));
            var visor = Place(new VisualElement { pickingMode = PickingMode.Ignore }, 0, 0, W, H);
            if (tex != null) { visor.style.backgroundImage = new StyleBackground(tex); visor.style.backgroundSize = new BackgroundSize(Length.Percent(100f), Length.Percent(100f)); }
            else Debug.LogWarning($"[Xenoarch] Helmet: Resources/{TextureResource} not found (overlay readings only)");
            _drops = Place(new VisualElement { pickingMode = PickingMode.Ignore }, 0, 0, W, H);
            _drops.generateVisualContent += PaintDroplets;
            _o2 = MakeBar(189, 124, 331, 136, false);
            _n2 = MakeBar(137, 195, 253, 207, false);
            _co2 = MakeBar(1424, 196, 1535, 207, true);
            _suit = MakeBar(765, 866, 945, 878, false);
            _env = Place(new Label { pickingMode = PickingMode.Ignore }, 1300, 116, 1500, 133);
            _env.style.fontSize = 11; _env.style.color = new Color(0.75f, 0.92f, 1f); _env.style.unityTextAlign = TextAnchor.MiddleRight;
            _env.style.overflow = Overflow.Hidden; _env.style.whiteSpace = WhiteSpace.NoWrap; _env.style.textOverflow = TextOverflow.Ellipsis;
            _env.style.paddingLeft = _env.style.paddingRight = 0; _env.style.marginLeft = _env.style.marginRight = 0;
            _built = true;
        }

        T Place<T>(T e, float x0, float y0, float x1, float y1) where T : VisualElement
        {
            e.style.position = Position.Absolute;
            e.style.left = Length.Percent(x0 / W * 100f); e.style.top = Length.Percent(y0 / H * 100f);
            e.style.width = Length.Percent((x1 - x0) / W * 100f); e.style.height = Length.Percent((y1 - y0) / H * 100f);
            _root.Add(e);
            return e;
        }

        Bar MakeBar(float x0, float y0, float x1, float y1, bool valueLeft)
        {
            var b = new Bar { reverse = valueLeft };
            b.track = Place(new VisualElement { pickingMode = PickingMode.Ignore }, x0, y0, x1, y1);
            b.track.style.backgroundColor = new Color(0.04f, 0.07f, 0.09f, 0.85f);
            b.track.style.borderTopWidth = b.track.style.borderBottomWidth = b.track.style.borderLeftWidth = b.track.style.borderRightWidth = 1;
            var bc = new Color(0.3f, 0.85f, 1f, 0.45f);
            b.track.style.borderTopColor = b.track.style.borderBottomColor = b.track.style.borderLeftColor = b.track.style.borderRightColor = bc;
            b.fill = new VisualElement { pickingMode = PickingMode.Ignore };
            b.fill.style.position = Position.Absolute; b.fill.style.top = 0; b.fill.style.bottom = 0;
            if (valueLeft) b.fill.style.right = 0; else b.fill.style.left = 0;
            b.track.Add(b.fill);
            float w = 70f;
            b.value = valueLeft ? Place(new Label { pickingMode = PickingMode.Ignore }, x0 - w - 6f, y0 - 5f, x0 - 6f, y1 + 5f)
                                : Place(new Label { pickingMode = PickingMode.Ignore }, x1 + 6f, y0 - 5f, x1 + w + 6f, y1 + 5f);
            b.value.style.fontSize = 11; b.value.style.color = new Color(0.85f, 0.95f, 1f);
            b.value.style.unityTextAlign = valueLeft ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
            b.value.style.paddingLeft = b.value.style.paddingRight = b.value.style.paddingTop = b.value.style.paddingBottom = 0;
            b.value.style.marginLeft = b.value.style.marginRight = b.value.style.marginTop = b.value.style.marginBottom = 0;
            return b;
        }

        static bool Outdoors(out EnvironmentProfile env)
        {
            env = null;
            // t847u: seamless landing (the ship scene stays loaded): outdoors = off the ship on that body. Inside the
            // cabin, on the deck / upper ramp, at the helm or in space flight this stays false.
            if (SpaceFlight.SeamlessSurface.Landed)
            {
                if (!SpaceFlight.SeamlessSurface.PlayerOutside) return false;
                env = SpaceFlight.SeamlessSurface.Body != null ? SpaceFlight.SeamlessSurface.Body.environment : null;
                return env == null || !env.breathable;   // no profile = airless body (Tony's Moon)
            }
            var s = SceneManager.GetActiveScene().name;
            if (s == SceneNames.Bootstrap || s == SceneNames.MainMenu || s == SceneNames.ShipStarter) return false;
            var body = XenoarchRuntime.Session?.Exploration?.Galaxy?.FindBodyByScene(s);
            if (body != null && body.kind == CelestialKind.Station) return false; // pressurised interior
            env = Object.FindAnyObjectByType<EnvironmentDirector>()?.Current;
            return env != null && !env.breathable;
        }

        void Update()
        {
            if (_doc == null) return;
            if (_built && (_root == null || _root.panel == null)) { _built = false; _root?.RemoveFromHierarchy(); } // detached (t139u): rebuild
            if (!_built) Build();
            if (!_built) return;

            var kb = Keyboard.current;
            bool outdoors = Outdoors(out var env);
            if (kb != null && kb.hKey.wasPressedThisFrame && outdoors && !UIState.BlocksGameplay)
            {
                helmetOn = !helmetOn;
                Toast.Show(helmetOn ? "Helmet visor on  [H]" : "Helmet visor off  [H]", 2f);
            }

            Simulate(outdoors);
            bool show = outdoors && helmetOn && !RoverVehicle.AnySeated && !UIState.IsOpen(Panels.Loading) && !UIState.BlocksGameplay && !DMI.Xenoarch.Scenes.SceneLoader.Busy;
            Visible = show;
            XenoarchUI.Show(_root, show);
            UpdateBreathing(show);
            // Keep other HUD out of the pods while the visor is up.
            HudLayout.TopInset = show ? 0.27f : 0f;
            HudLayout.BottomInset = show ? 0.105f : 0f;
            if (!show) return;

            // Stage 1C (GC): strings are rebuilt only when the displayed value changes.
            if (_o2Txt.Stale(HudText.Q(O2 * 100f, 1))) _o2Txt.Text = $"{O2 * 100f:0}%";
            if (_n2Txt.Stale(HudText.Q(N2 * 100f, 1))) _n2Txt.Text = $"{N2 * 100f:0}%";
            if (_co2Txt.Stale(HudText.Q(CO2 * 2.5f, 10))) _co2Txt.Text = $"{CO2 * 2.5f:0.0}%";
            if (_suitTxt.Stale(HudText.Q(SuitIntegrity * 100f, 1))) _suitTxt.Text = $"{SuitIntegrity * 100f:0}%";
            _o2.Set(O2, _o2Txt.Text, false);
            _n2.Set(N2, _n2Txt.Text, false);
            _co2.Set(CO2, _co2Txt.Text, true);   // scrubber load shown as cabin CO2 %, 0-2.5
            _suit.Set(SuitIntegrity, _suitTxt.Text, false);
            if (env != null)
            {
                long k = HudText.Q(env.surfaceTemperatureC, 1) * 100003L + HudText.Q(env.gravity / 9.81f, 100);
                if (_envTxt.Stale(k) || !ReferenceEquals(_envAtmo, env.atmosphere) && !Equals(_envAtmo, env.atmosphere))
                {
                    _envAtmo = env.atmosphere;
                    _envTxt.Text = $"{env.surfaceTemperatureC:0}\u00B0C   {env.gravity / 9.81f:0.00} g   {env.atmosphere}";
                }
                if (!ReferenceEquals(_env.text, _envTxt.Text)) _env.text = _envTxt.Text;
            }
            else if (SpaceFlight.SeamlessSurface.Landed)
            {
                // Seamless body without an environment profile: airless; gravity from the body definition.
                var b = SpaceFlight.SeamlessSurface.Body;
                float gg = b != null ? b.gravityG : 0f;
                if (_envTxt.Stale(-1L - HudText.Q(gg, 1000))) _envTxt.Text = $"Vacuum   {gg:0.000} g";
                if (!ReferenceEquals(_env.text, _envTxt.Text)) _env.text = _envTxt.Text;
            }
        }

        HudText _o2Txt, _n2Txt, _co2Txt, _suitTxt, _envTxt;
        object _envAtmo;

        void Simulate(bool outdoors)
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            if (_fpc == null && Time.frameCount % 30 == 0) _fpc = Object.FindAnyObjectByType<FirstPersonController>();
            var fpc = _fpc;
            bool sprint = fpc != null && fpc.IsSprinting;
            if (outdoors)
            {
                float use = dt / Mathf.Max(1f, o2Minutes * 60f) * (sprint ? 1.6f : 1f);
                O2 = Mathf.Max(0f, O2 - use);
                N2 = Mathf.Max(0f, N2 - use * 0.25f);
                CO2 = Mathf.MoveTowards(CO2, sprint ? 0.55f : 0.16f, dt * (sprint ? 0.05f : 0.03f));
            }
            else
            {
                O2 = Mathf.MoveTowards(O2, 1f, dt * 0.05f);
                N2 = Mathf.MoveTowards(N2, 1f, dt * 0.05f);
                CO2 = Mathf.MoveTowards(CO2, 0.08f, dt * 0.05f);
            }
        }

        void UpdateBreathing(bool show)
        {
            if (_breathSource == null) return;
            var s = Settings;
            bool active = show && Time.timeScale > 0f;
            if (!active) { if (_breathSource.isPlaying) _breathSource.Pause(); return; }
            _breathClock = Mathf.Repeat(_breathClock + Time.deltaTime * Mathf.Max(0.5f, s.breathingRate), 3.6f);
            if (s.breathingAudio && s.breathingVolume > 0f)
            {
                _breathSource.volume = s.breathingVolume; _breathSource.pitch = Mathf.Max(0.5f, s.breathingRate);
                if (!_breathSource.isPlaying) { _breathSource.time = _breathClock; _breathSource.Play(); }
            }
            else if (_breathSource.isPlaying) _breathSource.Pause();
            float phase = _breathClock;
            float puff = phase < 0.18f ? phase / 0.18f : phase < 1.0f ? 1f - (phase - 0.18f) / 0.82f : 0f;
            _fog.style.opacity = s.breathingFog ? Mathf.Clamp01(puff * s.fogOpacity) : 0f;
            float fogScale = Mathf.Clamp(s.fogSize, 0.1f, 1f) / 0.48f;
            _fog.style.scale = new Scale(new Vector2(fogScale, fogScale));
            _drops.style.opacity = s.visorDroplets ? 1f : 0f;
            _drops.MarkDirtyRepaint();
        }

        static Texture2D MakeFogTexture()
        {
            const int width = 512, height = 256;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
                { name = "Helmet breathing fog", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float u = x / (float)(width - 1), v = y / (float)(height - 1);
                    float dx = (u - 0.5f) / 0.46f, dy = (v - 0.32f) / 0.53f;
                    float broad = Mathf.PerlinNoise(u * 5f + 1.2f, v * 5f + 2.1f);
                    float medium = Mathf.PerlinNoise(u * 12f + 7.4f, v * 12f + 3.6f);
                    float fine = Mathf.PerlinNoise(u * 28f + 4.1f, v * 28f + 9.3f);
                    float distance = Mathf.Sqrt(dx * dx + dy * dy) + (broad - 0.5f) * 0.32f + (medium - 0.5f) * 0.12f;
                    float falloff = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(distance));
                    float cloud = Mathf.Clamp01(0.32f + broad * 0.58f + medium * 0.32f + (fine - 0.5f) * 0.18f);
                    pixels[y * width + x] = new Color32(209, 230, 242, (byte)Mathf.RoundToInt(255f * falloff * cloud));
                }
            }
            texture.SetPixels32(pixels); texture.Apply(false, true);
            return texture;
        }

        void PaintDroplets(MeshGenerationContext ctx)
        {
            var r = ctx.visualElement.contentRect; var p = ctx.painter2D;
            var s = Settings;
            int count = Mathf.Clamp(s.dropletCount, 0, 100);
            for (int i = 0; i < count; i++)
            {
                float x = Mathf.Repeat(i * 0.618034f + 0.13f, 1f);
                float y = Mathf.Repeat(i * 0.414214f + 0.19f, 1f);
                x = x < 0.5f ? 0.035f + x * 0.42f : 0.965f - (1f - x) * 0.42f;
                float radius = Mathf.Max(0.3f, s.dropletSize) * (0.55f + Mathf.Repeat(i * 0.37f, 1f));
                var c = new Vector2(x * r.width, (0.24f + y * 0.48f) * r.height);
                p.strokeColor = new Color(0.72f, 0.88f, 0.95f, Mathf.Clamp01(s.dropletOpacity)); p.lineWidth = 0.7f;
                p.BeginPath(); p.Arc(c, radius, 0f, 360f); p.Stroke();
            }
        }

        static AudioClip MakeBreathClip()
        {
            const int rate = 22050; const float duration = 3.6f;
            var samples = new float[(int)(rate * duration)]; var rng = new System.Random(6432); float filtered = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float t = i / (float)rate;
                float exhale = t < 1.05f ? Mathf.Sin(Mathf.PI * t / 1.05f) : 0f;
                float inhale = t > 1.65f && t < 2.8f ? Mathf.Sin(Mathf.PI * (t - 1.65f) / 1.15f) * 0.45f : 0f;
                filtered = Mathf.Lerp(filtered, (float)(rng.NextDouble() * 2.0 - 1.0), 0.16f);
                samples[i] = filtered * (exhale + inhale) * 0.32f;
            }
            var clip = AudioClip.Create("Helmet Breathing (procedural)", samples.Length, 1, rate, false);
            clip.SetData(samples, 0); return clip;
        }

        void OnDisable() { HudLayout.TopInset = 0f; HudLayout.BottomInset = 0f; Visible = false; if (_breathSource != null) _breathSource.Stop(); }
        void OnDestroy() { if (_breathClip != null) Destroy(_breathClip); if (_fogTexture != null) Destroy(_fogTexture); }
    }
}
