using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Matched-radius No Man's Sky swap for Tony's Moon: the far impostor and the Planet Forge close-up
    /// share the same close-up radius (default 60 km), so the swap is invisible and LOD only sharpens.
    /// When the ship enters the approach shell, a large close-up sphere (Planet Forge when the binder is present,
    /// otherwise a high-segment SpacePlanetMesh) replaces it, hidden by the light airless entry effect.
    /// Listed lore radius stays 280 km; the close-up flight radius is <see cref="SpaceFlightSettings.ApproachScaleSettings.closeUpRadiusKm"/>.
    /// </summary>
    public sealed class TonysMoonApproach : MonoBehaviour
    {
        public static TonysMoonApproach Instance { get; private set; }
        public static bool IsClose { get; private set; }
        public static string CloseUpSource { get; private set; }
        static int _bodySelectionFrame = -1;
        static string _selectedBodyId;
        public static string ActiveBodyName
        {
            get
            {
                var body = XenoarchRuntime.Session?.Exploration?.Galaxy?.FindBody(ActiveBodyId);
                return body != null && !string.IsNullOrWhiteSpace(body.displayName) ? body.displayName : "the surface";
            }
        }
        public static string ActiveBodyId
        {
            get
            {
                if (IsClose && Instance != null && Instance._anchor != null) return Instance._anchor.id;
                if (_bodySelectionFrame == Time.frameCount && !string.IsNullOrEmpty(_selectedBodyId)) return _selectedBodyId;
                _bodySelectionFrame = Time.frameCount;
                var director = SpaceFlightDirector.Instance;
                var builder = director != null ? director.Builder : null;
                var galaxy = XenoarchRuntime.Session?.Exploration?.Galaxy;
                double best = double.MaxValue;
                _selectedBodyId = null;
                if (builder != null && director.Origin != null && galaxy != null)
                {
                    foreach (var pair in builder.Bodies)
                    {
                        if (pair.Value == null || !SphericalBodyProfile.TryCreate(galaxy.FindBody(pair.Key), out var profile)) continue;
                        double altitude = SpaceVector3d.Distance(director.Origin.Focus, pair.Value.position) - profile.radiusMeters;
                        if (altitude >= best) continue;
                        best = altitude; _selectedBodyId = pair.Key;
                    }
                }
                return _selectedBodyId ?? (builder != null && builder.Bodies.ContainsKey(ProtoB2130.BodyId) ? ProtoB2130.BodyId : TonysMoonIds.BodyId);
            }
        }

        public static float CloseUpRadiusMeters
        {
            get
            {
                var body = XenoarchRuntime.Session?.Exploration?.Galaxy?.FindBody(ActiveBodyId);
                if (SphericalBodyProfile.TryCreate(body, out var profile)) return profile.radiusMeters;
                var s = SpaceFlightSettings.Active;
                float km = s != null && s.approachScale != null ? s.approachScale.closeUpRadiusKm : 60f;
                return Mathf.Max(1000f, km * 1000f);
            }
        }

        public static float ApproachShellAltitudeMeters
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float km = s != null && s.approachScale != null ? s.approachScale.approachShellAltitudeKm : 10f;
                return Mathf.Max(1000f, km * 1000f);
            }
        }

        /// <summary>Centre-distance at which the far impostor swaps to the close-up sphere (close-up radius + surface altitude).</summary>
        public static float ApproachShellMeters => CloseUpRadiusMeters + ApproachShellAltitudeMeters;

        /// <summary>Leave the close-up shell once altitude exceeds this (hysteresis above the swap shell, default ~260 km AGL).</summary>
        public static float ApproachExitAltitudeMeters
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float km = s != null && s.approachScale != null ? s.approachScale.approachExitAltitudeKm : 20f;
                float alt = Mathf.Max(0f, km * 1000f);
                return Mathf.Max(alt, ApproachShellAltitudeMeters + 10000f);
            }
        }

        /// <summary>Ion speed cap (m/s) near the surface. 0 = no extra cap (full ion max, 2 km/s). Only tapers below ~2 km AGL so the 15–20 km approach stays brisk.</summary>
        public static float IonSpeedLimit
        {
            get
            {
                if (!IsClose) return 0f;
                var s = SpaceFlightSettings.Active;
                float cruise = s != null && s.approachScale != null ? s.approachScale.planetaryCruiseSpeed : 400f;
                cruise = Mathf.Max(10f, cruise);
                float alt = CurrentAltitudeMeters();
                float taper = s != null && s.approachScale != null ? s.approachScale.approachSpeedTaperAltitudeM : 2000f;
                taper = Mathf.Max(200f, taper);
                if (alt > taper) return 0f;
                float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(alt / taper));
                float ionMax = s != null && s.ion != null ? s.ion.maxSpeed : 2000f;
                float floor = Mathf.Min(cruise, ionMax);
                return Mathf.Lerp(floor, ionMax, u);
            }
        }

        static float CurrentAltitudeMeters()
        {
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null || d.Builder == null) return float.PositiveInfinity;
            if (!d.Builder.TryGetBodyPosition(ActiveBodyId, out var centre, out _)) return float.PositiveInfinity;
            var radial = d.Origin.Focus - centre;
            if (radial.SqrMagnitude < 1.0) return float.PositiveInfinity;
            float surface = TonysMoonLanding.SampledSurfaceRadius(radial.Normalized.ToVector3());
            return (float)(radial.Magnitude - surface);
        }

        static DMI.Xenoarch.Galaxy.CelestialBodyDefinition BodyDef()
        {
            var x = DMI.Xenoarch.Core.XenoarchRuntime.Session?.Exploration;
            return x != null && x.Galaxy != null ? x.Galaxy.FindBody(ActiveBodyId) : null;
        }

        static float EntryDuration
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                return s != null && s.approachScale != null ? Mathf.Max(1f, s.approachScale.entryDurationSeconds) : 5f;
            }
        }

        static float ExitDuration
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                return s != null && s.approachScale != null ? Mathf.Max(0.4f, s.approachScale.exitDurationSeconds) : 1.4f;
            }
        }

        public static float SublightDropAltitudeMeters
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float km = s != null && s.approachScale != null ? s.approachScale.dropAltitudeKm : 18f;
                // Independent of the far close-up swap shell: drop stays tight (~18 km AGL) so the horizon fills the windshield.
                return Mathf.Max(2000f, km * 1000f);
            }
        }

        /// <summary>Radius used for drop, park, and landing math. Tony's Moon always uses the close-up radius so arrival is sized for the large sphere.</summary>
        public static float NavigationRadius(string bodyId, float farRadius)
        {
            var body = XenoarchRuntime.Session?.Exploration?.Galaxy?.FindBody(bodyId);
            return SphericalBodyProfile.TryCreate(body, out var profile) ? profile.radiusMeters : farRadius;
        }

        public static float NavigationRadius(SpaceAnchor a)
        {
            if (a == null) return 0f;
            return NavigationRadius(a.id, a.radius);
        }

        /// <summary>Max drive drop-out altitude (metres). Tight surface cap (~25 km) so arrivals are a short ion flight from touchdown, never the old 0.1 AU cruise.</summary>
        public static float DriveDropAltitudeMeters
        {
            get
            {
                float cap = 25000f;
                float want = TonysMoonIds.IsBody(TonysMoonIds.BodyId) ? SublightDropAltitudeMeters : cap;
                return Mathf.Clamp(want, 2000f, cap);
            }
        }

        public static float SublightDropDistance(string bodyId, float farRadius, SpaceFlightSettings s)
        {
            float r = NavigationRadius(bodyId, farRadius);
            if (TonysMoonIds.IsBody(bodyId))
                return r + DriveDropAltitudeMeters;
            // Tight surface-altitude cap (~25 km) so other bodies drop close-in, not 0.1 AU out.
            float byRadii = r * (s != null ? s.sublight.dropRadiusBodyRadii : 6f);
            return Mathf.Min(byRadii, r + DriveDropAltitudeMeters);
        }

        public static float SublightDropDistance(SpaceAnchor a, SpaceFlightSettings s)
        {
            if (a == null) return 0f;
            return SublightDropDistance(a.id, a.radius, s);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (Instance != null) return;
            var host = SpaceFlightDirector.Instance != null
                ? SpaceFlightDirector.Instance.gameObject
                : new GameObject("[Tony's Moon Approach]");
            if (host.GetComponent<TonysMoonApproach>() == null)
                host.AddComponent<TonysMoonApproach>();
        }

        SpaceAnchor _anchor;
        GameObject _closeRoot;
        CloseUpFollower _follower;
        float _farRadius = -1f;
        bool _swapFx;
        bool _entryFxPlayed;
        bool _havePrevAlt;
        float _prevAlt;
        Renderer[] _farRenderers;
        GameObject _transitionOverlay;
        Material _transitionMaterial;
        Coroutine _transitionRoutine;
        bool[] _farWasEnabled;
        Behaviour[] _farLods;
        bool[] _farLodWasEnabled;

        /// <summary>Read-only close-up ownership for opt-in landing diagnostics.</summary>
        public string DescribeLandingState()
        {
            string followerId = _follower != null && _follower.body != null ? _follower.body.id : "none";
            string anchorId = _anchor != null ? _anchor.id : "none";
            int chunks = TonysMoonPlanetForgeHook.CloseUpBuiltChunks != null ? TonysMoonPlanetForgeHook.CloseUpBuiltChunks() : -1;
            return $"selected={ActiveBodyId} anchor={anchorId} follower={followerId} root={(_closeRoot != null)} hookRoot={(TonysMoonPlanetForgeHook.CloseUpRoot != null)} source={CloseUpSource ?? "none"} chunks={chunks} error={TonysMoonPlanetForgeHook.LastError ?? "none"}";
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
            SpaceArrivalGate.Register(s_arrival);
        }

        // t770/t771: lets FTL / sublight arrivals wait for (and pre-stream) the Planet Forge close-up.
        static readonly SpaceArrivalGate.CloseUpProvider s_arrival = new SpaceArrivalGate.CloseUpProvider
        {
            handles = id => TonysMoonLanding.IsBody(id),
            expected = id => id == ActiveBodyId && (IsClose || (Instance != null && Instance.InsideShell())),
            loaded = id => !IsClose || id != ActiveBodyId || Instance == null || !Instance.SurfaceReady() ? 0
                : TonysMoonPlanetForgeHook.CloseUpBuiltChunks != null ? TonysMoonPlanetForgeHook.CloseUpBuiltChunks()
                : 0,
            prewarm = (id, seconds) => id == ActiveBodyId && Instance != null && Instance.Prewarm(seconds),
        };

        float _prewarmUntil;
        bool _assetsWarm;
        float _nextAssetStep;
        string _prewarmBodyId;

        /// <summary>Stage 1C: build the close-up's CPU assets one per step (0.25 s apart) while still in space flight, so
        /// the swap-shell / arrival frame only creates SGT objects instead of decoding and generating textures.</summary>
        void StepAssetPrewarm()
        {
            var bodyId = ActiveBodyId;
            if (_prewarmBodyId != bodyId) { _prewarmBodyId = bodyId; _assetsWarm = false; _nextAssetStep = 0f; }
            if (_assetsWarm || Time.unscaledTime < _nextAssetStep) return;
            var warm = TonysMoonPlanetForgeHook.PrewarmAssets;
            if (warm == null) return;
            _nextAssetStep = Time.unscaledTime + 0.25f;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            _assetsWarm = warm();
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (ms > 50.0) Debug.Log($"[Xenoarch] Tony's Moon asset prewarm step took {ms:0} ms (first build on this machine; cached for next sessions).");
            if (_assetsWarm) DMI.Xenoarch.Planetary.PlanetaryPerfTelemetry.Marker("close-up assets warm");
        }

        bool TryDistance(out SpaceFlightDirector d, out double dist)
        {
            d = SpaceFlightDirector.Instance;
            dist = double.MaxValue;
            if (d == null || d.Builder == null || d.Origin == null) return false;
            if (!d.Builder.Bodies.TryGetValue(ActiveBodyId, out var a) || a == null) return false;
            _anchor = a;
            dist = SpaceVector3d.Distance(d.Origin.Focus, a.position);
            return true;
        }

        bool InsideShell() => TryDistance(out _, out var dist) && dist <= ApproachShellMeters;

        bool SurfaceReady()
        {
            var collider = TonysMoonPlanetForgeHook.LocalCollider;
            return _closeRoot != null && _follower != null && _anchor != null && _follower.body == _anchor
                && TonysMoonPlanetForgeHook.CloseUpRoot == _closeRoot
                && TonysMoonPlanetForgeHook.SampleSurfaceRadius != null
                && collider != null && collider.Ready;
        }

        // A builder can be replaced without disabling this controller. Release the old
        // environment while its anchor and renderers still belong to that builder.
        public void ReleaseForSpaceViewRebuild()
        {
            if (IsClose) RestoreFar(playFx: false);
            _anchor = null;
            _bodySelectionFrame = -1;
        }

        /// <summary>Prepare assets ahead of arrival and stream the visible close-up once inside the approach shell.</summary>
        public bool Prewarm(float seconds)
        {
            if (!TryDistance(out var d, out var dist)) return false;
            float far = d.CameraRig != null && d.CameraRig.SpaceCamera != null ? d.CameraRig.SpaceCamera.farClipPlane : float.MaxValue;
            if (dist > ApproachShellMeters || dist > far)
            {
                if (!IsClose) StepAssetPrewarm();
                return false;
            }
            _prewarmUntil = Mathf.Max(_prewarmUntil, Time.unscaledTime + seconds);
            EnsureClose(playFx: false);
            return IsClose;
        }

        void OnDisable()
        {
            if (IsClose) RestoreFar(playFx: false);
            if (Instance == this) Instance = null;
        }

        void LateUpdate()
        {
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Builder == null || d.Origin == null) return;
            // Also recover if another owner destroyed the root outside the normal teardown.
            if (IsClose && (_closeRoot == null || _follower == null || _anchor == null))
            {
                RestoreFar(playFx: false);
                _anchor = null;
                _bodySelectionFrame = -1;
            }
            if (!d.Builder.Bodies.TryGetValue(ActiveBodyId, out var a) || a == null)
            {
                if (IsClose) RestoreFar(playFx: false);
                return;
            }
            _anchor = a;
            if (!IsClose) StepAssetPrewarm();
            double dist = SpaceVector3d.Distance(d.Origin.Focus, a.position);
            double alt = dist - CloseUpRadiusMeters;
            if (!IsClose && dist <= ApproachShellMeters) EnterClose();
            else if (IsClose && alt > ApproachExitAltitudeMeters && Time.unscaledTime >= _prewarmUntil) RestoreFar(playFx: true);
            MaybePlayAtmosphereEntry((float)alt, d);
        }

        public void EnsureClose(bool playFx = true)
        {
            if (!IsClose) EnterClose(playFx);
        }

        void EnterClose(bool playFx = true)
        {
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Builder == null) return;
            if (_anchor == null && d.Builder.Bodies.TryGetValue(ActiveBodyId, out var a)) _anchor = a;
            if (_anchor == null) return;

            IsClose = true;
            DMI.Xenoarch.Planetary.PlanetaryPerfTelemetry.SetPhase("approach");
            DMI.Xenoarch.Planetary.PlanetaryPerfTelemetry.Marker("Ceti close-up creation started");
            double closeStart = Time.realtimeSinceStartupAsDouble;
            if (_farRadius < 0f) _farRadius = _anchor.radius;
            _anchor.radius = CloseUpRadiusMeters;
            HideFar(true);

            var parent = d.Builder.transform;
            _closeRoot = TryCreatePlanetForge(parent, CloseUpRadiusMeters);
            if (_closeRoot == null && ActiveBodyId != ProtoB2130.BodyId) _closeRoot = CreateFallbackMesh(parent, CloseUpRadiusMeters);
            if (_closeRoot == null)
            {
                Debug.LogWarning("[Xenoarch] Tony's Moon: close-up sphere could not be created. Keeping the far impostor.");
                HideFar(false);
                _anchor.radius = _farRadius;
                IsClose = false;
                CloseUpSource = "failed";
                return;
            }
            _closeRoot.name = "Tony's Moon Close-Up";
            _follower = _closeRoot.GetComponent<CloseUpFollower>();
            if (_follower == null) _follower = _closeRoot.AddComponent<CloseUpFollower>();
            _follower.body = _anchor;
            BeginVisualCrossfade();
            double closeMs = (Time.realtimeSinceStartupAsDouble - closeStart) * 1000.0;
            DMI.Xenoarch.Planetary.PlanetaryPerfTelemetry.Marker($"Ceti close-up created ({closeMs:0.0} ms CPU)");

            // Close-up swap is not atmosphere entry. Never play the entry veil here — that used to fire
            // at the same moment as (or right after) a Sublight/FTL drop-out. Airless moons stay clear.
            if (!_swapFx)
            {
                _swapFx = true;
            }
            double altitude = SpaceVector3d.Distance(d.Origin.Focus, _anchor.position) - CloseUpRadiusMeters;
            Debug.Log($"[Xenoarch] Tony's Moon: swapped to close-up ({CloseUpSource}) at {altitude / 1000.0:0.00} km above base radius.");
        }

        void RestoreFar(bool playFx)
        {
            ClearVisualCrossfade();
            DMI.Xenoarch.Planetary.PlanetaryPerfTelemetry.Marker("Ceti close-up release");
            DMI.Xenoarch.Planetary.PlanetaryPerfTelemetry.SetPhase(null);
            if (_closeRoot != null)
            {
                // OnDestroy is deferred; only clear hooks still owned by this root.
                if (TonysMoonPlanetForgeHook.CloseUpRoot == _closeRoot)
                    TonysMoonPlanetForgeHook.ClearSurfaceQuery();
                Destroy(_closeRoot);
                _closeRoot = null;
            }
            _follower = null;
            HideFar(false);
            if (_anchor != null && _farRadius > 0f) _anchor.radius = _farRadius;
            _farRadius = -1f;
            IsClose = false;
            CloseUpSource = null;
            _entryFxPlayed = false;
            _havePrevAlt = false;
            // Exit cue only when leaving a real atmosphere, never for airless bodies or a plain close-up swap.
            if (playFx)
            {
                var body = BodyDef();
                if (!AtmosphereEntryCatalog.IsAirless(body))
                {
                    var fx = TonysMoonEntryFx.Instance;
                    var look = AtmosphereEntryCatalog.ExitForBody(body);
                    if (fx != null) StartCoroutine(fx.PlayExit(look, ExitDuration));
                }
            }
            _swapFx = false;
        }

        // A temporary transparent copy of the far globe covers the close-up as its first chunks build.
        // It only changes rendering; the authoritative height source and collision remain on the close-up.
        void BeginVisualCrossfade()
        {
            ClearVisualCrossfade();
            if (_farRenderers == null) return;
            MeshRenderer source = null;
            foreach (var r in _farRenderers)
                if (r is MeshRenderer mr && mr.name == "Sphere" && mr.GetComponent<MeshFilter>() != null) { source = mr; break; }
            if (source == null || source.sharedMaterial == null) return;
            var filter = source.GetComponent<MeshFilter>();
            var shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (filter.sharedMesh == null || shader == null) return;
            var original = source.sharedMaterial;
            Texture texture = original.HasProperty("_BaseMap") ? original.GetTexture("_BaseMap") : null;
            if (texture == null && original.HasProperty("_MainTex")) texture = original.GetTexture("_MainTex");
            if (texture == null && original.HasProperty("_Albedo")) texture = original.GetTexture("_Albedo");
            if (texture == null) return;

            _transitionMaterial = new Material(shader) { name = "Planet transition (runtime)", hideFlags = HideFlags.HideAndDontSave };
            _transitionMaterial.SetTexture("_BaseMap", texture);
            _transitionMaterial.SetColor("_BaseColor", Color.white);
            _transitionMaterial.SetFloat("_Surface", 1f);
            _transitionMaterial.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            _transitionMaterial.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            _transitionMaterial.SetFloat("_ZWrite", 0f);
            _transitionMaterial.SetOverrideTag("RenderType", "Transparent");
            _transitionMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            _transitionMaterial.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            _transitionOverlay = new GameObject("[Planet Transition Globe]") { hideFlags = HideFlags.DontSave, layer = source.gameObject.layer };
            var t = _transitionOverlay.transform;
            t.SetParent(source.transform, false);
            t.localScale = Vector3.one * 1.04f;
            _transitionOverlay.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            var renderer = _transitionOverlay.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _transitionMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            _transitionRoutine = StartCoroutine(FadeVisualCrossfade());
        }

        System.Collections.IEnumerator FadeVisualCrossfade()
        {
            float waited = 0f;
            while (_closeRoot != null && TonysMoonPlanetForgeHook.CloseUpBuiltChunks != null &&
                   TonysMoonPlanetForgeHook.CloseUpBuiltChunks() <= 0 && waited < 8f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
            for (float t = 0f; t < 1.2f && _transitionMaterial != null; t += Time.unscaledDeltaTime)
            {
                _transitionMaterial.SetColor("_BaseColor", new Color(1f, 1f, 1f, 1f - Mathf.SmoothStep(0f, 1f, t / 1.2f)));
                yield return null;
            }
            _transitionRoutine = null;
            ClearVisualCrossfade();
        }

        void ClearVisualCrossfade()
        {
            if (_transitionRoutine != null) { StopCoroutine(_transitionRoutine); _transitionRoutine = null; }
            if (_transitionOverlay != null) Destroy(_transitionOverlay);
            if (_transitionMaterial != null) Destroy(_transitionMaterial);
            _transitionOverlay = null; _transitionMaterial = null;
        }

        GameObject TryCreatePlanetForge(Transform parent, float radius)
        {
            if (!TonysMoonPlanetForgeHook.Ready) return null;
            try
            {
                var go = TonysMoonPlanetForgeHook.Create(parent, radius);
                if (go != null) { CloseUpSource = "planet-forge"; return go; }
                if (!string.IsNullOrEmpty(TonysMoonPlanetForgeHook.LastError))
                    Debug.LogWarning("[Xenoarch] Tony's Moon Planet Forge: " + TonysMoonPlanetForgeHook.LastError);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Xenoarch] Tony's Moon Planet Forge failed: " + e.Message);
            }
            return null;
        }

        GameObject CreateFallbackMesh(Transform parent, float radius)
        {
            var go = new GameObject("Tony's Moon Close-Up (mesh fallback)");
            go.layer = parent != null ? parent.gameObject.layer : 0;
            go.transform.SetParent(parent, false);
            var sphere = new GameObject("Sphere");
            sphere.layer = go.layer;
            sphere.transform.SetParent(go.transform, false);
            sphere.transform.localScale = Vector3.one * (radius * 2f);
            var mf = sphere.AddComponent<MeshFilter>();
            mf.sharedMesh = SpacePlanetMesh.Get(384);
            var mr = sphere.AddComponent<MeshRenderer>();
            mr.sharedMaterial = FarMaterial() ?? BodyFallbackMaterial();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            CloseUpSource = "mesh-fallback";
            return go;
        }

        Material FarMaterial()
        {
            if (_anchor == null) return null;
            var mr = _anchor.GetComponentInChildren<MeshRenderer>(true);
            return mr != null ? mr.sharedMaterial : null;
        }

        static Material BodyFallbackMaterial()
        {
            var m = new Material(DMI.Xenoarch.Scenes.XenoarchLitShader.Find() ?? Shader.Find("Sprites/Default"));
            m.name = "Tony's Moon Close-Up (fallback)";
            m.hideFlags = HideFlags.HideAndDontSave;
            TonysMoonPlanetForgeHook.ApplyMoonAlbedo?.Invoke(m);
            if (TonysMoonPlanetForgeHook.ApplyMoonAlbedo == null)
                m.color = new Color(0.72f, 0.62f, 0.52f, 1f);
            return m;
        }

        void HideFar(bool hide)
        {
            if (_anchor == null) return;
            if (hide)
            {
                _farRenderers = _anchor.GetComponentsInChildren<Renderer>(true);
                _farWasEnabled = new bool[_farRenderers.Length];
                for (int i = 0; i < _farRenderers.Length; i++)
                {
                    _farWasEnabled[i] = _farRenderers[i] != null && _farRenderers[i].enabled;
                    if (_farRenderers[i] != null) _farRenderers[i].enabled = false;
                }
                _farLods = _anchor.GetComponentsInChildren<SpacePlanetLod>(true);
                _farLodWasEnabled = new bool[_farLods.Length];
                for (int i = 0; i < _farLods.Length; i++)
                {
                    _farLodWasEnabled[i] = _farLods[i] != null && _farLods[i].enabled;
                    if (_farLods[i] != null) _farLods[i].enabled = false;
                }
            }
            else
            {
                if (_farRenderers != null)
                {
                    for (int i = 0; i < _farRenderers.Length; i++)
                    {
                        if (_farRenderers[i] != null) _farRenderers[i].enabled = _farWasEnabled != null && i < _farWasEnabled.Length && _farWasEnabled[i];
                    }
                }
                if (_farLods != null)
                {
                    for (int i = 0; i < _farLods.Length; i++)
                    {
                        if (_farLods[i] != null) _farLods[i].enabled = _farLodWasEnabled != null && i < _farLodWasEnabled.Length && _farLodWasEnabled[i];
                    }
                }
                _farRenderers = null;
                _farWasEnabled = null;
                _farLods = null;
                _farLodWasEnabled = null;
            }
        }

        void MaybePlayAtmosphereEntry(float altitudeM, SpaceFlightDirector d)
        {
            if (!IsClose) { _havePrevAlt = false; return; }
            if (!_havePrevAlt)
            {
                _prevAlt = altitudeM;
                _havePrevAlt = true;
                return;
            }
            float prev = _prevAlt;
            _prevAlt = altitudeM;
            if (_entryFxPlayed) return;
            // Never fire on Sublight / FTL drop-out or while those drives are still spooling down.
            if (d != null && d.Pilot != null && d.Pilot.SublightLevel > 0.01f) return;
            var ftl = DMI.Xenoarch.Ship.ShipFtlSequence.Active;
            if (ftl != null && ftl.Running) return;
            var body = BodyDef();
            if (AtmosphereEntryCatalog.IsAirless(body)) return;
            float ceiling = AtmosphereEntryCatalog.AtmosphereCeilingMeters(body);
            if (ceiling <= 0f) return;
            // Cross downward into the atmosphere shell.
            if (prev > ceiling && altitudeM <= ceiling && altitudeM < prev)
            {
                _entryFxPlayed = true;
                var fx = TonysMoonEntryFx.Instance;
                var look = AtmosphereEntryCatalog.ForBody(body);
                if (fx != null) StartCoroutine(fx.Play(look, EntryDuration));
            }
        }

        /// <summary>
        /// Places the close-up sphere at the body's true double-precision position at scale 1.
        /// Impostor compression is never applied here: the swap now happens ~300 km out, well inside
        /// float precision, and a compressed scale would shrink keep-out vs the visible mesh (landing under the surface).
        /// </summary>
        [DefaultExecutionOrder(101)]
        public sealed class CloseUpFollower : MonoBehaviour
        {
            public SpaceAnchor body;

            void LateUpdate()
            {
                if (body == null) return;
                var o = SpaceFloatingOrigin.Instance;
                if (o == null) return;
                var rel = body.position - o.Focus;
                transform.position = o.FocusWorld + rel.ToVector3();
                transform.localScale = Vector3.one;
            }
        }
    }
}
