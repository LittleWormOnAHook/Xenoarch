using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Scenes;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.UI;
using DMI.Xenoarch.Vehicles;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Audio
{
    /// <summary>
    /// Persistent dual-deck background music player. Bootstraps itself after the first scene load
    /// (no scene or prefab edits). Picks a playlist from <see cref="BackgroundMusicCatalog"/> by
    /// gameplay context, crossfades between tracks and contexts, and respects
    /// <see cref="GameSettings.MusicVolume"/> / mute on top of master <see cref="AudioListener"/> volume.
    /// </summary>
    public sealed class BackgroundMusicDirector : MonoBehaviour
    {
        const string HostName = "[Xenoarch BackgroundMusic]";
        const float PollInterval = 0.5f;
        const float VolumeLerpSpeed = 4f;
        const int ClipBufferSize = 24;

        static BackgroundMusicDirector _i;
        static BackgroundMusicCatalog _catalog;
        static bool _looked;
        static bool _quitting;

        AudioSource _a;
        AudioSource _b;
        int _front; // 0 = _a, 1 = _b
        float _fade; // 0 = all front, 1 = all back (during a swap this goes 0→1)
        float _fadeDur;
        bool _fading;
        bool _ending; // fading out the current track at end, before a silence gap
        float _gapUntil;
        bool _inGap;
        AudioClip _lastClip;
        MusicContext _context;
        bool _hasContext;
        AudioClip[] _activeTracks = System.Array.Empty<AudioClip>();
        readonly AudioClip[] _scratch = new AudioClip[ClipBufferSize];
        float _nextPoll;
        float _targetGain;
        float _appliedGain;
        bool _gainInit;
        readonly List<Transform> _ruins = new List<Transform>(32);
        string _ruinScene;
        float _nextRuinScan;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            _i = null;
            _catalog = null;
            _looked = false;
            _quitting = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            Application.quitting -= OnQuitting;
            Application.quitting += OnQuitting;
            Instance();
        }

        static void OnQuitting() => _quitting = true;

        public static BackgroundMusicCatalog Catalog
        {
            get
            {
                if (!_looked)
                {
                    _looked = true;
                    _catalog = BackgroundMusicCatalog.Load();
                }
                return _catalog;
            }
        }

        public static BackgroundMusicDirector Instance()
        {
            if (!Application.isPlaying || _quitting) return null;
            if (_i != null) return _i;
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) return null;
            var go = new GameObject(HostName);
            Object.DontDestroyOnLoad(go);
            _i = go.AddComponent<BackgroundMusicDirector>();
            return _i;
        }

        public static MusicContext CurrentContext => _i != null && _i._hasContext ? _i._context : MusicContext.MainMenu;

        public static float Volume
        {
            get => GameSettings.MusicVolume;
            set { GameSettings.MusicVolume = value; GameSettings.Apply(); }
        }

        public static bool Muted
        {
            get => GameSettings.MusicMuted;
            set { GameSettings.MusicMuted = value; GameSettings.Apply(); }
        }

        public static void SetVolume(float volume) => Volume = volume;
        public static void SetMuted(bool muted) => Muted = muted;

        void Awake()
        {
            if (_i != null && _i != this) { Destroy(this); return; }
            _i = this;
            if (transform.parent == null) DontDestroyOnLoad(gameObject);
            _a = MakeDeck("music-a");
            _b = MakeDeck("music-b");
            _targetGain = ComputeGain();
            _appliedGain = _targetGain;
            _gainInit = true;
            ApplyDeckVolumes();
            GameSettings.Applied -= OnSettingsApplied;
            GameSettings.Applied += OnSettingsApplied;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            Evaluate(force: true);
        }

        void OnDestroy()
        {
            if (_i == this) _i = null;
            GameSettings.Applied -= OnSettingsApplied;
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        void OnSettingsApplied() => _targetGain = ComputeGain();

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            _ruinScene = null;
            Evaluate(force: false);
        }

        AudioSource MakeDeck(string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(transform, false);
            var s = child.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.spatialBlend = 0f;
            s.loop = false;
            s.dopplerLevel = 0f;
            s.priority = 80;
            s.ignoreListenerPause = true;
            s.outputAudioMixerGroup = null;
            s.volume = 0f;
            return s;
        }

        AudioSource Front => _front == 0 ? _a : _b;
        AudioSource Back => _front == 0 ? _b : _a;

        void SwapFront()
        {
            _front = 1 - _front;
            _fade = 0f;
            _fading = false;
        }

        static float ComputeGain()
        {
            var cat = Catalog;
            float baseVol = cat != null ? Mathf.Clamp01(cat.baseVolume) : 0.55f;
            if (GameSettings.MusicMuted) return 0f;
            return baseVol * Mathf.Clamp01(GameSettings.MusicVolume);
        }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt < 0f) dt = 0f;

            _targetGain = ComputeGain();
            if (!_gainInit) { _appliedGain = _targetGain; _gainInit = true; }
            else _appliedGain = Mathf.MoveTowards(_appliedGain, _targetGain, VolumeLerpSpeed * dt);

            if (Time.unscaledTime >= _nextPoll)
            {
                _nextPoll = Time.unscaledTime + PollInterval;
                Evaluate(force: false);
            }

            TickPlayback(dt);
            ApplyDeckVolumes();
        }

        void TickPlayback(float dt)
        {
            var cat = Catalog;
            if (cat == null) return;

            if (_fading)
            {
                _fadeDur = Mathf.Max(0.05f, cat.crossfadeDuration);
                _fade = Mathf.MoveTowards(_fade, 1f, dt / _fadeDur);
                if (_fade >= 1f)
                {
                    var outgoing = Front;
                    if (outgoing.isPlaying) outgoing.Stop();
                    outgoing.clip = null;
                    bool wasEnding = _ending;
                    SwapFront();
                    _ending = false;
                    if (wasEnding)
                    {
                        _fading = false;
                        BeginGap(cat.SilenceGap(_context));
                    }
                }
                return;
            }

            var src = Front;
            if (_inGap)
            {
                if (Time.unscaledTime >= _gapUntil) StartTrack(PickNext(_activeTracks), fade: true);
                return;
            }

            if (src == null || src.clip == null || !src.isPlaying)
            {
                if (_hasContext && _activeTracks != null && _activeTracks.Length > 0 && !_ending)
                {
                    // Natural end (or missing clip): honour the silence gap.
                    BeginGap(cat.SilenceGap(_context));
                }
                return;
            }

            float fadeOut = Mathf.Max(0f, cat.trackEndFade);
            float remain = src.clip.length - src.time;
            if (float.IsNaN(remain) || remain < 0f) remain = 0f;
            if (fadeOut > 0f && remain <= fadeOut && !_ending)
            {
                var next = PickNext(_activeTracks);
                // Menu / loading: crossfade into the next (often the same) clip with no dead air.
                if (next != null && cat.SilenceGap(_context) <= 0.01f)
                {
                    StartFadeTo(next);
                    return;
                }
                _ending = true;
                // Fade to silence on the front deck, then gap, then the next track.
                if (!StartFadeTo(null))
                    BeginGap(cat.SilenceGap(_context));
            }
        }

        void BeginGap(float seconds)
        {
            _ending = false;
            _inGap = seconds > 0.01f;
            _gapUntil = Time.unscaledTime + Mathf.Max(0f, seconds);
            var src = Front;
            if (src.isPlaying) src.Stop();
            src.clip = null;
            if (!_inGap) StartTrack(PickNext(_activeTracks), fade: true);
        }

        /// <summary>Starts a crossfade from the front deck to <paramref name="clip"/> (null = fade to silence).</summary>
        bool StartFadeTo(AudioClip clip)
        {
            var cat = Catalog;
            float dur = cat != null ? Mathf.Max(0.05f, cat.crossfadeDuration) : 3f;
            var back = Back;
            if (clip == null)
            {
                // Fade front to 0, leave back silent.
                back.Stop();
                back.clip = null;
                _fade = 0f;
                _fadeDur = _ending ? Mathf.Max(0.05f, Mathf.Min(dur, Remaining(Front))) : dur;
                _fading = true;
                _inGap = false;
                return true;
            }

            if (!PlayOn(back, clip)) return false;
            _fade = 0f;
            _fadeDur = dur;
            _fading = true;
            _inGap = false;
            _ending = false;
            return true;
        }

        static float Remaining(AudioSource s)
        {
            if (s == null || s.clip == null) return 0f;
            float r = s.clip.length - s.time;
            return r > 0f ? r : 0f;
        }

        void StartTrack(AudioClip clip, bool fade)
        {
            _inGap = false;
            _ending = false;
            if (clip == null) return;
            if (fade && Front.clip != null && Front.isPlaying)
            {
                if (!StartFadeTo(clip)) return;
                return;
            }
            if (!PlayOn(Front, clip)) return;
            Back.Stop();
            Back.clip = null;
            _fade = 0f;
            _fading = false;
        }

        bool PlayOn(AudioSource src, AudioClip clip)
        {
            if (src == null || clip == null || clip.loadState == AudioDataLoadState.Failed) return false;
            src.Stop();
            src.clip = clip;
            src.time = 0f;
            src.loop = false;
            src.spatialBlend = 0f;
            src.Play();
            if (!src.isPlaying && clip.loadState == AudioDataLoadState.Failed) return false;
            _lastClip = clip;
            return true;
        }

        AudioClip PickNext(AudioClip[] tracks)
        {
            int n = 0;
            if (tracks != null)
                for (int i = 0; i < tracks.Length; i++)
                    if (tracks[i] != null) n++;
            if (n == 0) return null;
            var cat = Catalog;
            bool skipLast = cat == null || cat.shuffleWithoutImmediateRepeat;
            if (n == 1 || !skipLast || _lastClip == null)
                return PickAt(tracks, Random.Range(0, n));

            int choices = 0;
            for (int i = 0; i < tracks.Length; i++)
                if (tracks[i] != null && tracks[i] != _lastClip) choices++;
            if (choices <= 0) return _lastClip;
            int pick = Random.Range(0, choices);
            for (int i = 0; i < tracks.Length; i++)
            {
                if (tracks[i] == null || tracks[i] == _lastClip) continue;
                if (pick == 0) return tracks[i];
                pick--;
            }
            return PickAt(tracks, 0);
        }

        static AudioClip PickAt(AudioClip[] tracks, int index)
        {
            int n = 0;
            for (int i = 0; i < tracks.Length; i++)
            {
                if (tracks[i] == null) continue;
                if (n == index) return tracks[i];
                n++;
            }
            return null;
        }

        void ApplyDeckVolumes()
        {
            float g = Mathf.Clamp01(_appliedGain);
            if (_fading)
            {
                float t = Mathf.Clamp01(_fade);
                // Smoothstep the crossfade so the handover has no corner.
                t = t * t * (3f - 2f * t);
                Front.volume = (1f - t) * g;
                Back.volume = t * g;
            }
            else if (_inGap || Front.clip == null)
            {
                Front.volume = 0f;
                Back.volume = 0f;
            }
            else
            {
                Front.volume = g;
                Back.volume = 0f;
            }
        }

        void Evaluate(bool force)
        {
            var cat = Catalog;
            if (cat == null) return;

            Resolve(cat, out var ctx, out var tracks);
            bool sameList = SameTracks(_activeTracks, tracks);
            bool sameCtx = _hasContext && ctx == _context;
            if (!force && sameCtx && sameList) return;

            // If the current (or incoming) clip already belongs to the new playlist, keep it
            // and just retarget — so MainMenu_Intro continues through MainMenu <-> LoadingScreen.
            var current = PlayingClip();
            bool keep = current != null && Contains(tracks, current) && !_ending && !_inGap;
            _context = ctx;
            _hasContext = true;
            _activeTracks = tracks ?? System.Array.Empty<AudioClip>();

            if (keep) return;

            if (_activeTracks.Length == 0)
            {
                if (Front.isPlaying || Back.isPlaying) StartFadeTo(null);
                return;
            }

            var next = PickNext(_activeTracks);
            if (next == null) return;
            if (Front.clip == null && !Back.isPlaying) StartTrack(next, fade: false);
            else StartTrack(next, fade: true);
        }

        static bool SameTracks(AudioClip[] a, AudioClip[] b)
        {
            int na = CountValid(a), nb = CountValid(b);
            if (na != nb) return false;
            if (na == 0) return true;
            for (int i = 0; i < na; i++)
                if (!Contains(b, a[i])) return false;
            return true;
        }

        static int CountValid(AudioClip[] a)
        {
            if (a == null) return 0;
            int n = 0;
            for (int i = 0; i < a.Length; i++) if (a[i] != null) n++;
            return n;
        }

        static bool Contains(AudioClip[] tracks, AudioClip clip)
        {
            if (tracks == null || clip == null) return false;
            for (int i = 0; i < tracks.Length; i++)
                if (tracks[i] == clip) return true;
            return false;
        }

        void Resolve(BackgroundMusicCatalog cat, out MusicContext context, out AudioClip[] tracks)
        {
            context = DetectContext(cat, out var overrideTracks);
            AudioClip[] source = overrideTracks;
            if (source == null)
            {
                var p = cat.GetPlaylist(context);
                source = p != null ? p.tracks : null;
            }
            int n = BackgroundMusicCatalog.IsMenuOrLoading(context)
                ? BackgroundMusicCatalog.CollectMenuTracks(source, _scratch)
                : BackgroundMusicCatalog.CollectValid(source, _scratch);
            if (n == 0) { tracks = System.Array.Empty<AudioClip>(); return; }
            var copy = new AudioClip[n];
            for (int i = 0; i < n; i++) copy[i] = _scratch[i];
            tracks = copy;
        }

        MusicContext DetectContext(BackgroundMusicCatalog cat, out AudioClip[] overrideTracks)
        {
            overrideTracks = null;
            var scene = SceneManager.GetActiveScene();
            string sceneName = scene.name ?? "";

            if (LoadingVisible())
                return MusicContext.LoadingScreen;

            if (sceneName == SceneNames.MainMenu || sceneName == SceneNames.Bootstrap)
                return MusicContext.MainMenu;

            var rover = RoverDirector.Instance != null ? RoverDirector.Instance.Current : null;
            if (rover != null && rover.Occupied)
                return MusicContext.Rover;

            if (SpaceStationVisit.IsActive)
                return MusicContext.Station;
            if (IsStationScene(sceneName))
                return MusicContext.Station;

            var exploration = XenoarchRuntime.Session?.Exploration;
            var ship = exploration != null ? exploration.Ship : null;
            var body = exploration != null ? exploration.CurrentBody : null;
            var flight = SpaceFlightDirector.Instance;

            bool aboard = sceneName == SceneNames.ShipStarter ||
                          (XenoarchRuntime.Session != null && XenoarchRuntime.Session.AboardShip);
            bool piloting = flight != null && flight.Pilot != null && flight.Pilot.Controlling;
            bool flyingMode = flight != null && IsFlyingMode(flight.Mode);
            bool landed = ship != null && ship.landed;
            bool docked = ship != null && ship.docked;
            bool onTonysSurface = TonysMoonLanding.IsOnSurface;
            bool descending = TonysMoonLanding.IsDescending;

            if (docked && body != null && body.kind == CelestialKind.Station)
                return MusicContext.Station;

            bool onFootOnSurface = onTonysSurface || (landed && !aboard && !IsStationScene(sceneName));
            if (!onFootOnSurface && (piloting || flyingMode || descending))
                return MusicContext.SpaceFlight;

            if (aboard && !onTonysSurface)
                return MusicContext.ShipInterior;

            // Planet / moon surface (Tony's Moon, Sol excavation, baked exoplanets, Surface_Procedural).
            if (NearRuins(cat))
                return MusicContext.SurfaceAncientRuins;

            string bodyId = body != null ? body.Id : (ship != null ? ship.currentBodyId : null);
            var ov = cat.FindOverride(bodyId, sceneName);
            if (ov != null)
            {
                int n = BackgroundMusicCatalog.CollectValid(ov.tracks, _scratch);
                if (n > 0)
                {
                    var copy = new AudioClip[n];
                    for (int i = 0; i < n; i++) copy[i] = _scratch[i];
                    overrideTracks = copy;
                }
                return ov.context;
            }

            return InferSurface(body, bodyId, sceneName);
        }

        static bool LoadingVisible()
        {
            if (SceneLoader.Busy) return true;
            if (UIState.IsOpen(Panels.Loading)) return true;
            var scenes = XenoarchRuntime.Scenes;
            return scenes != null && scenes.IsLoading;
        }

        AudioClip PlayingClip()
        {
            if (_fading && Back.clip != null && Back.isPlaying) return Back.clip;
            if (Front.clip != null && (Front.isPlaying || _fading)) return Front.clip;
            return null;
        }

        static bool IsStationScene(string sceneName)
        {
            if (string.IsNullOrEmpty(sceneName)) return false;
            if (sceneName == SceneNames.TradeHubSol) return true;
            return sceneName.IndexOf("TradeHub", System.StringComparison.OrdinalIgnoreCase) >= 0
                || sceneName.IndexOf("Station", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool IsFlyingMode(SpaceFlightMode mode) =>
            mode == SpaceFlightMode.Flying || mode == SpaceFlightMode.SublightCruise ||
            mode == SpaceFlightMode.FtlSpool || mode == SpaceFlightMode.FtlJump ||
            mode == SpaceFlightMode.Coasting || mode == SpaceFlightMode.Docking;

        static MusicContext InferSurface(CelestialBodyDefinition body, string bodyId, string sceneName)
        {
            var rec = !string.IsNullOrEmpty(bodyId) ? ProceduralGalaxy.Recipe(bodyId) : null;
            if (rec != null) return FromPlanetType(rec.type);

            if (TryKeywords(bodyId, out var fromId)) return fromId;
            if (body != null && TryKeywords(body.displayName, out var fromName)) return fromName;
            if (TryKeywords(sceneName, out var fromScene)) return fromScene;
            if (body != null && body.environment != null)
            {
                string env = (body.environment.Id ?? "") + " " + (body.environment.displayName ?? "") + " " + body.environment.name;
                if (TryKeywords(env, out var fromEnv)) return fromEnv;
            }

            if (!string.IsNullOrEmpty(sceneName) &&
                (sceneName.IndexOf("Excavation", System.StringComparison.OrdinalIgnoreCase) >= 0
                 || sceneName == SceneNames.ProceduralSurface
                 || sceneName == TonysMoonIds.SceneName
                 || sceneName.IndexOf("Surface", System.StringComparison.OrdinalIgnoreCase) >= 0))
                return MusicContext.SurfaceBarren;

            return MusicContext.SurfaceBarren;
        }

        static MusicContext FromPlanetType(ProceduralPlanetType type) => type switch
        {
            ProceduralPlanetType.Desert => MusicContext.SurfaceDesert,
            ProceduralPlanetType.Ice => MusicContext.SurfaceIce,
            ProceduralPlanetType.Volcanic => MusicContext.SurfaceVolcanic,
            ProceduralPlanetType.Rocky => MusicContext.SurfaceRocky,
            ProceduralPlanetType.Barren => MusicContext.SurfaceBarren,
            _ => MusicContext.SurfaceBarren
        };

        static bool TryKeywords(string text, out MusicContext context)
        {
            context = MusicContext.SurfaceBarren;
            if (string.IsNullOrEmpty(text)) return false;
            string s = text.ToLowerInvariant();
            if (Has(s, "volcanic", "sulphur", "sulfur", "venus", "lava", "magma") || Token(s, "io")) { context = MusicContext.SurfaceVolcanic; return true; }
            if (Has(s, "desert", "mars", "dune", "titan", "dust")) { context = MusicContext.SurfaceDesert; return true; }
            if (Has(s, "ice", "icy", "europa", "enceladus", "ganymede", "callisto", "miranda", "triton", "pluto", "ceres", "frost", "glacier")) { context = MusicContext.SurfaceIce; return true; }
            if (Has(s, "rocky", "vesta") || Token(s, "rock")) { context = MusicContext.SurfaceRocky; return true; }
            if (Has(s, "barren", "moon", "mercury", "psyche", "airless")) { context = MusicContext.SurfaceBarren; return true; }
            return false;
        }

        static bool Has(string s, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
                if (s.IndexOf(keys[i], System.StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>Whole-token match so short keys like "io" do not hit "bio" or "heliocentric".</summary>
        static bool Token(string s, string token)
        {
            int i = 0;
            while (true)
            {
                int at = s.IndexOf(token, i, System.StringComparison.Ordinal);
                if (at < 0) return false;
                bool startOk = at == 0 || !char.IsLetterOrDigit(s[at - 1]);
                int end = at + token.Length;
                bool endOk = end >= s.Length || !char.IsLetterOrDigit(s[end]);
                if (startOk && endOk) return true;
                i = at + 1;
            }
        }

        bool NearRuins(BackgroundMusicCatalog cat)
        {
            var p = cat.GetPlaylist(MusicContext.SurfaceAncientRuins);
            if (p == null || BackgroundMusicCatalog.CollectValid(p.tracks, _scratch) == 0) return false;

            var scene = SceneManager.GetActiveScene();
            if (_ruinScene != scene.name || Time.unscaledTime >= _nextRuinScan)
                RescanRuins(scene);

            if (_ruins.Count == 0) return false;
            var ear = ListenOrigin();
            if (ear == null) return false;
            float r = Mathf.Max(1f, cat.ruinsRadius);
            float r2 = r * r;
            var pos = ear.position;
            for (int i = _ruins.Count - 1; i >= 0; i--)
            {
                var t = _ruins[i];
                if (t == null) { _ruins.RemoveAt(i); continue; }
                if ((t.position - pos).sqrMagnitude <= r2) return true;
            }
            return false;
        }

        void RescanRuins(Scene scene)
        {
            _ruins.Clear();
            _ruinScene = scene.name;
            _nextRuinScan = Time.unscaledTime + 8f;
            // Cheap name filter over loaded transforms; ruin packs are not always tagged yet.
            var roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
                CollectRuins(roots[i].transform);
        }

        void CollectRuins(Transform t)
        {
            if (t == null) return;
            if (IsRuinName(t.name)) _ruins.Add(t);
            for (int i = 0; i < t.childCount; i++) CollectRuins(t.GetChild(i));
        }

        static bool IsRuinName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("ruin", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static Transform ListenOrigin()
        {
            var listeners = FindObjectsByType<AudioListener>(FindObjectsInactive.Exclude);
            if (listeners != null && listeners.Length > 0 && listeners[0] != null) return listeners[0].transform;
            var cam = Camera.main;
            return cam != null ? cam.transform : null;
        }
    }
}
