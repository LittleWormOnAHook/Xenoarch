using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.Weather;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Rendering
{
    /// <summary>
    /// Runtime controller for the "Xenoarch/Glass" shader (player-facing name: Plexstone Glass). Put it on the cockpit glass object (or its parent); it finds the
    /// child renderers that use the shader and drives them through MaterialPropertyBlocks, so the shared materials
    /// (M_Plexstone_Glass, or the legacy M_Xenoarch_Glass_Inner / _Outer) are never modified.
    ///
    /// ONE double-sided pane is the normal setup now: the Glass_Interior mesh with M_Plexstone_Glass (Pane Mode = Single Double Sided
    /// Pane, Cull Off). Frost, rain, dirt, dust, heat, warp and cracks all go to that one pane (the shader shows them from both sides,
    /// moisture from the inside only), and its live reflection is the cabin while the player is aboard and the exterior when they
    /// are outside. A separate Glass_Outer next to a Glass_Interior (two panes) is still tolerated as a fallback.
    ///
    /// Edit mode leaves every effect slider on the shared materials alone (no property-block amounts), so you can set the
    /// look visually. In Play, every effect starts at 0; the material value is the peak when that effect is fully triggered
    /// (weather, entry heat, warp, landing dust, impacts, etc.) and it fades back to 0. "Preview overrides" is an opt-in
    /// that replaces the material sliders with the component values (default off).
    /// Wetness and Cold triggers come from the per-body climate, fade in on arrival and out on departure, and can also be
    /// set through <see cref="Wetness"/>, <see cref="Cold"/> or <see cref="SetClimate"/>.
    /// Also owns the self-healing impact cracks (<see cref="GlassImpactCracks"/>, <see cref="Impact"/>) and the flight wiring
    /// (<see cref="GlassFlightSensor"/>: atmosphere-entry heat and plasma, FTL / sublight / boost streaks, Sol heat, descent rain
    /// and condensation, landing and take-off dust, belt / ring / storm hazards).
    /// Nothing here touches Glass.mat, Ship_Starter.unity or the Mark_1 prefab.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Xenoarch/Plexstone Glass FX")]
    public sealed class XenoarchGlassFX : MonoBehaviour
    {
        const string ShaderName = "Xenoarch/Glass";

        static readonly int IdIntensity = Shader.PropertyToID("_EffectsIntensity");
        static readonly int IdWetness = Shader.PropertyToID("_Wetness");
        static readonly int IdCold = Shader.PropertyToID("_Cold");
        static readonly int IdAirflow = Shader.PropertyToID("_Airflow");
        static readonly int IdAirflowWS = Shader.PropertyToID("_AirflowWS");
        static readonly int IdGravityWS = Shader.PropertyToID("_GravityDirWS");
        static readonly int IdEdgeMode = Shader.PropertyToID("_EdgeMode");
        static readonly int IdBoundsCenter = Shader.PropertyToID("_BoundsCenter");
        static readonly int IdBoundsExtents = Shader.PropertyToID("_BoundsExtents");
        static readonly int IdMoisture = Shader.PropertyToID("_Moisture");
        static readonly int IdDirt = Shader.PropertyToID("_Dirt");
        static readonly int IdDust = Shader.PropertyToID("_Dust");
        static readonly int IdScratches = Shader.PropertyToID("_Scratches");
        static readonly int IdHeatColor = Shader.PropertyToID("_HeatColor");
        static readonly int IdWarp = Shader.PropertyToID("_Warp");
        static readonly int IdWarpColor = Shader.PropertyToID("_WarpColor");
        static readonly int IdHud = Shader.PropertyToID("_Hud");
        static readonly int IdHeat = Shader.PropertyToID("_Heat");
        static readonly int IdReflSource = Shader.PropertyToID("_ReflectionSource");
        static readonly int IdReflCube = Shader.PropertyToID("_ReflectionCube");
        static readonly int IdReflCubeHdr = Shader.PropertyToID("_ReflectionCube_HDR");
        static readonly int IdPaneMode = Shader.PropertyToID("_PaneMode");
        static readonly int IdReflProbePos = Shader.PropertyToID("_ReflProbePos");
        static readonly int IdReflBoxCenter = Shader.PropertyToID("_ReflBoxCenter");
        static readonly int IdReflBoxHalf = Shader.PropertyToID("_ReflBoxHalf");
        static readonly int IdReflBoxW2L = Shader.PropertyToID("_ReflBoxW2L");

        public enum GravitySource { World, Cabin }

        [Header("Profile (Xenoarch Studio)")]
        [Tooltip("Optional settings asset edited in Xenoarch Studio. When set, it drives this component in Play mode (climate, cracks, flight wiring, live reflections, condensation). Edit mode keeps using the fields below.")]
        public XenoarchGlassProfile profile;

        [Header("Targets")]
        [Tooltip("Glass renderers to drive. Empty = every child renderer whose material uses Xenoarch/Glass.")]
        public List<Renderer> renderers = new List<Renderer>();
        public bool autoFindChildGlass = true;
        [Tooltip("Use each mesh's object bounds as the pane edge (more reliable than UVs). Off = the material's own Edge Source.")]
        public bool useObjectBoundsForEdges = true;

        [Header("Master")]
        [Range(0f, 1f)] public float effectsIntensity = 1f;

        [Header("Climate (Wetness = rain on outer glass, Cold = ice crystals)")]
        [Tooltip("Read the nearest body's climate automatically (temperature, pressure, rain, altitude).")]
        public bool autoFromBody = true;
        [Tooltip("Manual / external wetness (0-1). The effective value is the larger of this and the body-driven one.")]
        [Range(0f, 1f)] public float wetness;
        [Tooltip("Manual / external cold (0-1). The effective value is the larger of this and the body-driven one.")]
        [Range(0f, 1f)] public float cold;
        [Tooltip("Manual airflow (0-1) across the canopy; the effective value is the larger of this and the speed-driven one.")]
        [Range(0f, 1f)] public float airflow;
        [Min(0.1f)] public float fadeInSeconds = 6f;
        [Min(0.1f)] public float fadeOutSeconds = 10f;
        [Tooltip("Temperature (C) where frost starts to form and where it is at full strength.")]
        public Vector2 coldRangeC = new Vector2(5f, -70f);
        [Tooltip("How far above an airless cold body (m) ice can still build up on the glass.")]
        [Min(100f)] public float airlessColdReachMeters = 20000f;
        [Tooltip("Ship speed (m/s) at which the airflow across the canopy is at full strength, in an atmosphere.")]
        [Min(1f)] public float airflowFullSpeed = 150f;

        [Header("Impact cracks (self-healing, outer pane, seen from the cockpit)")]
        public GlassCrackSettings cracks = new GlassCrackSettings();

        [Header("Flight wiring (ZEN-107)")]
        public GlassFlightSettings flight = new GlassFlightSettings();

        [Header("Inner pane (two-pane fallback only; ignored for the single double-sided pane)")]
        [Tooltip("Two separate panes only: rain and rolling water run on the OUTER pane, ice crystals may also creep onto the inner pane (0 = outer only, 1 = same as outer). A single double-sided pane (M_Plexstone_Glass) shows frost on both faces at full strength.")]
        [Range(0f, 1f)] public float innerFrost = 0.5f;

        [Header("Flow")]
        [Tooltip("World = Physics.gravity (drops run along world down projected onto the glass, also when the ship is pitched). Cabin = the Gravity Local direction below.")]
        public GravitySource gravitySource = GravitySource.World;

        [Header("Live reflections (Play mode only; Edit mode keeps the material's gradient)")]
        public GlassLiveReflectionSettings liveReflection = new GlassLiveReflectionSettings();
        [Tooltip("In the ship scene the player counts as outside beyond this distance (m) from the glass; other scenes count as outside whenever the player is not seated.")]
        [Min(5f)] public float outsideDistanceInShipScene = 40f;

        [Header("Directions (local to this object)")]
        [Tooltip("Cabin down: where drops, drips and dirt streaks run.")]
        public Vector3 gravityLocal = new Vector3(0f, -1f, 0f);
        [Tooltip("Direction the outside air moves across the canopy when the ship flies forward (usually toward the tail).")]
        public Vector3 airflowLocal = new Vector3(0f, 0f, -1f);

        [Header("Cabin condensation (inner glass)")]
        [Tooltip("Drive Moisture from the cabin / outside temperature difference.")]
        public bool moistureFromTemperature;
        public float cabinTemperatureC = 21f;
        [Range(0f, 1f)] public float cabinHumidity = 0.6f;
        [Tooltip("Outside temperature when no body is near (C).")]
        public float fallbackOutsideC = -20f;

        [Header("Preview overrides (opt-in; default off)")]
        [Tooltip("When on, the component sliders below replace the material effect amounts (edit or Play). When off, Edit mode leaves the materials alone, and Play starts every effect at 0 and ramps to the material peak only when triggered.")]
        public bool driveEffects;
        [Range(0f, 1f)] public float moisture;
        [Range(0f, 1f)] public float dirt;
        [Range(0f, 1f)] public float dust;
        [Range(0f, 1f)] public float scratches;
        [Range(0f, 1f)] public float warp;
        [Range(0f, 1f)] public float hud;
        [Range(0f, 1f)] public float heat;

        // ---- public API --------------------------------------------------------------------------------------
        /// <summary>External wetness target (0-1). Per-body or per-event code can set this.</summary>
        public float Wetness { get => wetness; set => wetness = Mathf.Clamp01(value); }
        /// <summary>External cold target (0-1).</summary>
        public float Cold { get => cold; set => cold = Mathf.Clamp01(value); }
        /// <summary>Smoothed values currently sent to the shader.</summary>
        public float CurrentWetness => _curWet;
        public float CurrentCold => _curCold;
        public float CurrentAirflow => _curAir;
        public float CurrentMoisture => _curMoisture;

        /// <summary>Number of cracks currently on the glass (0-4).</summary>
        public int ActiveCracks => _cracks != null ? _cracks.ActiveCount : 0;
        /// <summary>The flight sensor (null until Play mode): current heat, warp, dust, hazards.</summary>
        public GlassFlightSensor Flight => _flightSensor;

        /// <summary>Hit the outer pane at the glass point closest to <paramref name="worldPoint"/>. Strength 0.05-2 scales the crack size and sound.
        /// The crack grows, holds for the heal delay, then heals with a shimmer. Play mode only.</summary>
        public bool Impact(Vector3 worldPoint, float strength = 1f)
        {
            if (!Application.isPlaying || !cracks.enabled) return false;
            var outer = OuterRenderer();
            if (outer == null) return false;
            if (_cracks == null) _cracks = new GlassImpactCracks(cracks);
            return _cracks.ImpactWorld(outer, worldPoint, strength);
        }

        /// <summary>Random impact on the outer pane, biased toward the way the ship is travelling.</summary>
        public bool ImpactRandom(float strength = 1f)
        {
            if (!Application.isPlaying || !cracks.enabled) return false;
            var outer = OuterRenderer();
            if (outer == null) return false;
            if (_cracks == null) _cracks = new GlassImpactCracks(cracks);
            return _cracks.ImpactRandom(outer, strength, TravelDirWorld());
        }

        Vector3 TravelDirWorld()
        {
            Vector3 l = _flightSensor != null ? _flightSensor.TravelLocal : Vector3.zero;
            if (l.sqrMagnitude < 0.01f) l = -airflowLocal;
            return transform.TransformDirection(l).normalized;
        }

        /// <summary>The pane that takes rain, cracks and the exterior reflection: the single double-sided pane, else the outer pane of a two-pane set.</summary>
        Renderer OuterRenderer()
        {
            Renderer first = null;
            for (int i = 0; i < renderers.Count; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                if (first == null) first = r;
                if (!IsInnerPane(r)) return r;
            }
            return first;
        }

        /// <summary>True when this renderer is the one double-sided pane: its material is in Pane Mode "Single Double Sided Pane",
        /// or it is the only glass renderer under this component.</summary>
        bool IsSinglePane(Renderer r)
        {
            if (r == null) return false;
            var m = r.sharedMaterial;
            if (m != null && m.HasProperty(IdPaneMode) && m.GetFloat(IdPaneMode) > 0.5f) return true;
            int n = 0;
            for (int i = 0; i < renderers.Count; i++) if (renderers[i] != null) n++;
            return n == 1;
        }

        /// <summary>Cabin-facing pane of a TWO-pane set (never true for the single double-sided pane).</summary>
        bool IsInnerPane(Renderer r) => !IsSinglePane(r) && IsInner(r);

        public void SetClimate(float wetness01, float cold01, float airflow01 = 0f)
        {
            Wetness = wetness01; Cold = cold01; airflow = Mathf.Clamp01(airflow01);
        }

        /// <summary>Fills <see cref="renderers"/> from child meshes that use the Xenoarch/Glass shader.
        /// Names (Glass_Interior, or the older Glass_Outer / Glass) are not required; the shader finds the panes, and one pane is the normal case.</summary>
        public void RefreshTargets()
        {
            if (!autoFindChildGlass) return;
            renderers.Clear();
            var all = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < all.Length; i++)
            {
                var r = all[i];
                if (r == null) continue;
                var mats = r.sharedMaterials;
                for (int m = 0; m < mats.Length; m++)
                    if (mats[m] != null && mats[m].shader != null && mats[m].shader.name == ShaderName) { renderers.Add(r); break; }
            }
        }

        // ---- state ---------------------------------------------------------------------------------------------
        float _curWet, _curCold, _curAir, _curMoisture;
        float _bodyWet, _bodyCold, _bodyAir, _bodyOutsideC = float.NaN;
        float _nextBodySample;
        MaterialPropertyBlock _mpb;
        GlassLiveReflection _live;
        GlassImpactCracks _cracks;
        GlassFlightSensor _flightSensor;
        GlassEntryPlasma _entryPlasma;
        GlassBodyInfo _body;
        float _impactCooldown;
        bool _flightLive;
        Renderer[] _glassArr = new Renderer[0];
        CockpitHelm _helm;
        float _nextHelmFind, _nextOutsideCheck;
        bool _outside, _outsideOverrideSet, _outsideOverride;

        /// <summary>Override the automatic "player is outside the ship" test (null = automatic).</summary>
        public void SetPlayerOutside(bool? outside) { _outsideOverrideSet = outside.HasValue; _outsideOverride = outside ?? false; }
        public bool PlayerOutside => _outside;

        void OnEnable()
        {
            if (renderers.Count == 0) RefreshTargets();
            _nextBodySample = 0f;
        }

        /// <summary>Play mode: take the settings from <see cref="profile"/> (shares its nested settings objects, so Studio edits are live).</summary>
        void ApplyProfile()
        {
            var p = profile;
            if (!ReferenceEquals(cracks, p.cracks) || !ReferenceEquals(flight, p.flight) || !ReferenceEquals(liveReflection, p.liveReflection))
            {
                cracks = p.cracks ?? new GlassCrackSettings();
                flight = p.flight ?? new GlassFlightSettings();
                liveReflection = p.liveReflection ?? new GlassLiveReflectionSettings();
                if (_cracks != null) { _cracks.Dispose(); _cracks = null; }
                if (_flightSensor != null) { _flightSensor.Reset(); _flightSensor = null; }
                _flightLive = false;
                DisposeLive();
            }
            effectsIntensity = p.effectsIntensity; autoFromBody = p.autoFromBody;
            fadeInSeconds = p.fadeInSeconds; fadeOutSeconds = p.fadeOutSeconds; coldRangeC = p.coldRangeC;
            airlessColdReachMeters = p.airlessColdReachMeters; airflowFullSpeed = p.airflowFullSpeed;
            innerFrost = p.innerFrost; gravitySource = p.gravitySource; outsideDistanceInShipScene = p.outsideDistanceInShipScene;
            moistureFromTemperature = p.moistureFromTemperature; cabinTemperatureC = p.cabinTemperatureC;
            cabinHumidity = p.cabinHumidity; fallbackOutsideC = p.fallbackOutsideC;
        }

        void OnDisable()
        {
            if (_mpb == null) _mpb = new MaterialPropertyBlock();
            _mpb.Clear();
            DisposeLive();
            if (_cracks != null) { _cracks.Dispose(); _cracks = null; }
            if (_flightSensor != null) { _flightSensor.Reset(); _flightSensor = null; }
            if (_entryPlasma != null) { _entryPlasma.Dispose(); _entryPlasma = null; }
            _flightLive = false;
            for (int i = 0; i < renderers.Count; i++)
                if (renderers[i] != null) renderers[i].SetPropertyBlock(null);
        }

        void LateUpdate()
        {
            bool play = Application.isPlaying;
            if (play && profile != null) ApplyProfile();
            float dt = play ? Time.unscaledDeltaTime : 0f;

            float tgtWet = wetness, tgtCold = cold, tgtAir = airflow;
            bool flightOn = play && flight.enabled;
            bool needSensor = play && (flight.enabled || cracks.enabled);
            if (play && (autoFromBody || needSensor) && Time.unscaledTime >= _nextBodySample)
            {
                _nextBodySample = Time.unscaledTime + 0.25f;
                SampleBody();
            }
            if (needSensor)
            {
                if (_flightSensor == null) _flightSensor = new GlassFlightSensor(flight);
                _flightSensor.Tick(dt, _body);
            }
            else if (_flightSensor != null) { _flightSensor.Reset(); _flightSensor = null; }
            _flightLive = flightOn && _flightSensor != null;
            if (play && _flightLive && flight.entryPlasmaVisual)
            {
                if (_entryPlasma == null) _entryPlasma = new GlassEntryPlasma();
                _entryPlasma.Tick(OuterRenderer(), _flightSensor.EntryPlasma * flight.entryPlasmaIntensity,
                    _flightSensor.HeatColor, flight.entryPlasmaSize);
            }
            else if (_entryPlasma != null) { _entryPlasma.Dispose(); _entryPlasma = null; }

            if (play && cracks.enabled) TickCracks(dt);
            else if (_cracks != null) { _cracks.Dispose(); _cracks = null; }

            if (play && autoFromBody)
            {
                tgtWet = Mathf.Max(tgtWet, _bodyWet);
                tgtCold = Mathf.Max(tgtCold, _bodyCold);
                tgtAir = Mathf.Max(tgtAir, _bodyAir);
            }
            if (_flightLive)
            {
                tgtWet = Mathf.Max(tgtWet, _flightSensor.CloudWet);
                tgtAir = Mathf.Max(tgtAir, _flightSensor.Wind);
            }

            if (play)
            {
                _curWet = Fade(_curWet, tgtWet, dt);
                _curCold = Fade(_curCold, tgtCold, dt);
                _curAir = Fade(_curAir, tgtAir, dt * 3f);
            }
            else { _curWet = tgtWet; _curCold = tgtCold; _curAir = tgtAir; }

            float moistTarget = 0f;
            if (driveEffects) moistTarget = moisture;
            else if (moistureFromTemperature)
            {
                float outside = !float.IsNaN(_bodyOutsideC) && play && autoFromBody ? _bodyOutsideC : fallbackOutsideC;
                moistTarget = Mathf.Clamp01(Mathf.InverseLerp(2f, 40f, cabinTemperatureC - outside)) * cabinHumidity;
            }
            _curMoisture = play && moistureFromTemperature ? Fade(_curMoisture, moistTarget, dt * 0.5f) : moistTarget;
            _effMoisture = _flightLive ? Mathf.Max(_curMoisture, _flightSensor.Condense) : _curMoisture;

            if (play) UpdateLive(dt); else DisposeLive();
            Apply();
        }

        float _effMoisture;

        bool _legacyCrackBump;

        void ApplyLegacyCrackDefaults()
        {
            if (_legacyCrackBump) return;
            _legacyCrackBump = true;
            // Existing serialized components still have the old 4-slot cap; raise it in Play without touching the prefab.
            if (cracks.maxActive == 4) cracks.maxActive = 8;
        }

        void TickCracks(float dt)
        {
            ApplyLegacyCrackDefaults();
            if (_cracks == null) _cracks = new GlassImpactCracks(cracks);
            _cracks.Tick(dt);
            if (_flightSensor == null) return;
            _impactCooldown -= dt;
            if (_impactCooldown > 0f) return;
            float rate = _flightSensor.ImpactRate(cracks);
            if (rate <= 0f) return;
            if (UnityEngine.Random.value < rate * dt && UnityEngine.Random.value <= cracks.spawnChance)
            {
                ImpactRandom(_flightSensor.RollStrength(cracks));
                _impactCooldown = Mathf.Max(0f, cracks.minInterval);
            }
        }

        void DisposeLive() { if (_live != null) { _live.Dispose(); _live = null; } }

        void UpdateLive(float dt)
        {
            var ls = liveReflection;
            if (ls == null || (!ls.innerLive && !ls.outerLive) || renderers.Count == 0) { DisposeLive(); return; }
            if (_live == null) _live = new GlassLiveReflection(ls);
            if (_glassArr.Length != renderers.Count) _glassArr = renderers.ToArray();

            if (Time.unscaledTime >= _nextOutsideCheck) { _nextOutsideCheck = Time.unscaledTime + 0.25f; _outside = EvaluateOutside(); }
            if (_helm == null && Time.unscaledTime >= _nextHelmFind) { _nextHelmFind = Time.unscaledTime + 2f; _helm = FindAnyObjectByType<CockpitHelm>(); }

            Bounds ib = default, ob = default; bool hi = false, ho = false;
            for (int i = 0; i < renderers.Count; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                if (IsInnerPane(r)) { if (hi) ib.Encapsulate(r.bounds); else { ib = r.bounds; hi = true; } }
                else { if (ho) ob.Encapsulate(r.bounds); else { ob = r.bounds; ho = true; } }
            }
            if (!hi) ib = ho ? ob : new Bounds(transform.position, Vector3.one);
            if (!ho) ob = ib;
            Vector3? helmPoint = _helm != null ? _helm.transform.position : (Vector3?)null;
            var fsn = _flightSensor;
            bool flying = fsn != null && (fsn.Speed > 5f || fsn.AtmoFlight > 0.01f || fsn.InFtl);
            _live.Tick(dt, transform, _glassArr, ib, ob, helmPoint, _outside, flying);
        }

        bool EvaluateOutside()
        {
            if (_outsideOverrideSet) return _outsideOverride;
            var ls = liveReflection;
            if (ls.forcePlayerInside) return false;
            if (ls.forcePlayerOutside) return true;
            var rig = PlayerRigLocator.Find();
            if (rig == null || rig.Root == null) return false;
            if (rig is IPlayerSeat seat && seat.Seated) return false;
            if (SceneManager.GetActiveScene().name != SceneNames.ShipStarter) return true;
            Vector3 c = _glassArr.Length > 0 && _glassArr[0] != null ? _glassArr[0].bounds.center : transform.position;
            return (rig.Root.position - c).sqrMagnitude > outsideDistanceInShipScene * outsideDistanceInShipScene;
        }

        float Fade(float cur, float target, float dt)
        {
            float secs = target > cur ? fadeInSeconds : fadeOutSeconds;
            return Mathf.MoveTowards(cur, target, dt / Mathf.Max(0.05f, secs));
        }

        void Apply()
        {
            if (renderers.Count == 0) return;
            if (_mpb == null) _mpb = new MaterialPropertyBlock();

            bool play = Application.isPlaying;
            bool preview = driveEffects;
            Vector3 grav = ComputeGravity();
            Vector3 air = ComputeAirflow();
            var fs = _flightLive ? _flightSensor : null;
            float heat01 = fs != null ? fs.Heat : 0f;
            float dryMul = 1f - heat01 * (fs != null ? flight.heatDriesRain : 0f);
            float thawMul = 1f - heat01 * (fs != null ? flight.heatMeltsFrost : 0f);
            float master = Mathf.Clamp01(effectsIntensity);

            for (int i = 0; i < renderers.Count; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                _mpb.Clear();
                bool inner = IsInnerPane(r);       // two-pane fallback only
                bool single = IsSinglePane(r);     // the one double-sided pane: every effect lands here, the shader picks the face
                var mat = r.sharedMaterial;

                // Bounds and flow directions only: not effect amounts, so Edit-mode material sliders still show.
                ApplyInfrastructure(_mpb, r, grav, air);

                if (preview)
                {
                    _mpb.SetFloat(IdIntensity, effectsIntensity);
                    _mpb.SetFloat(IdWetness, inner ? 0f : wetness);
                    _mpb.SetFloat(IdCold, inner ? cold * innerFrost : cold);
                    _mpb.SetFloat(IdAirflow, airflow);
                    _mpb.SetFloat(IdMoisture, inner || single ? moisture : 0f);
                    _mpb.SetFloat(IdDirt, dirt);
                    _mpb.SetFloat(IdDust, dust);
                    _mpb.SetFloat(IdScratches, scratches);
                    _mpb.SetFloat(IdHud, hud);
                    _mpb.SetFloat(IdHeat, heat);
                    _mpb.SetFloat(IdWarp, warp);
                }
                else if (play)
                {
                    // Material slider = peak look when the trigger is at 1. Zero on the material uses a fallback peak.
                    float trigWet = _curWet * dryMul;
                    float trigCold = _curCold * thawMul;
                    float trigMoist = _effMoisture;
                    float trigDirt = fs != null ? fs.Dirt : 0f;
                    float trigDust = fs != null ? fs.Dust : 0f;
                    float trigHeat = heat01;
                    float trigWarp = fs != null ? fs.Warp : 0f;

                    _mpb.SetFloat(IdWetness, inner ? 0f : Peak(mat, IdWetness, 0.8f) * trigWet * master);
                    _mpb.SetFloat(IdCold, Peak(mat, IdCold, 0.85f) * (inner ? innerFrost : 1f) * trigCold * master);
                    _mpb.SetFloat(IdAirflow, _curAir);
                    _mpb.SetFloat(IdMoisture, inner || single ? Peak(mat, IdMoisture, 0.8f) * trigMoist * master : 0f);
                    _mpb.SetFloat(IdDirt, inner ? 0f : Peak(mat, IdDirt, 0.6f) * trigDirt * master);
                    _mpb.SetFloat(IdDust, inner ? 0f : Peak(mat, IdDust, 0.5f) * trigDust * master);
                    // Scratches and HUD tint have no gameplay trigger yet, so they stay at 0 in Play.
                    _mpb.SetFloat(IdScratches, 0f);
                    _mpb.SetFloat(IdHud, 0f);
                    _mpb.SetFloat(IdHeat, Peak(mat, IdHeat, 0.85f) * trigHeat * (inner ? 0.35f : 1f) * master);
                    _mpb.SetFloat(IdWarp, inner ? 0f : Peak(mat, IdWarp, 1f) * trigWarp * master);
                }

                if (play && _cracks != null && cracks.enabled)
                {
                    _cracks.Fill(r, inner, _mpb);
                    float peakCrack = Peak(mat, Shader.PropertyToID("_CrackStrength"), 1f);
                    _mpb.SetFloat(Shader.PropertyToID("_CrackStrength"), peakCrack * (inner ? cracks.innerVisibility : 1f));
                }
                if (play) ApplyReflection(_mpb, r, inner, single);
                r.SetPropertyBlock(_mpb);
            }
        }

        /// <summary>Object-space pane edges and world flow directions. Does not write effect amounts.</summary>
        void ApplyInfrastructure(MaterialPropertyBlock mpb, Renderer r, Vector3 grav, Vector3 air)
        {
            mpb.SetVector(IdAirflowWS, air);
            mpb.SetVector(IdGravityWS, grav);
            if (!useObjectBoundsForEdges) return;
            var b = r.localBounds;
            mpb.SetFloat(IdEdgeMode, 3f);
            mpb.SetVector(IdBoundsCenter, b.center);
            mpb.SetVector(IdBoundsExtents, b.extents);
        }

        /// <summary>Material effect slider as the Play-mode peak. If the slider is 0, <paramref name="fallback"/> is used.</summary>
        static float Peak(Material m, int id, float fallback)
        {
            float v = MatFloat(m, id);
            return v > 0.0001f ? Mathf.Clamp01(v) : fallback;
        }

        static float MatFloat(Material m, int id) => m != null && m.HasProperty(id) ? m.GetFloat(id) : 0f;

        Vector3 ComputeGravity()
        {
            if (gravitySource == GravitySource.World)
            {
                var g = Physics.gravity;
                if (g.sqrMagnitude > 1e-4f) return g.normalized;
            }
            return transform.TransformDirection(gravityLocal).normalized;
        }

        /// <summary>Direction the outside air moves across the glass: opposite the ship's velocity relative to the cabin. At rest it is only a fallback (the shader's airflow amount is 0).</summary>
        Vector3 ComputeAirflow()
        {
            if (Application.isPlaying)
            {
                var d = SpaceFlightDirector.Instance;
                if (d != null && d.Pilot != null)
                {
                    var v = d.Pilot.Velocity;
                    if (v.sqrMagnitude > 0.25f)
                        return transform.TransformDirection(Quaternion.Inverse(d.ShipRotation) * (-v)).normalized;
                }
                if (_flightSensor != null && _flightSensor.Wind > 0.02f && _flightSensor.WindDirection.sqrMagnitude > 1e-4f)
                {
                    var w = _flightSensor.WindDirection;   // hovering / landed: the surface wind carries the rain
                    return new Vector3(w.x, 0f, w.y).normalized;
                }
            }
            return transform.TransformDirection(airflowLocal).normalized;
        }

        void ApplyReflection(MaterialPropertyBlock mpb, Renderer r, bool inner, bool single)
        {
            var m = r.sharedMaterial;
            float baseSrc = m != null && m.HasProperty(IdReflSource) ? m.GetFloat(IdReflSource) : 1f;
            // Single pane: the cabin capture while the player is aboard, the exterior capture while they are outside.
            // Two panes: the inner pane always gets the cabin capture, the outer pane the exterior one.
            bool cabinCube = single ? !_outside : inner;
            Texture tex = _live != null ? (cabinCube ? _live.InnerTexture : _live.OuterTexture) : null;
            if (tex == null)
            {
                mpb.SetFloat(IdReflSource, baseSrc);
                mpb.SetVector(IdReflProbePos, Vector4.zero);
                return;
            }
            mpb.SetFloat(IdReflSource, 2f);
            mpb.SetTexture(IdReflCube, tex);
            mpb.SetVector(IdReflCubeHdr, new Vector4(1f, 1f, 0f, 0f));
            if (cabinCube)
            {
                var p = _live.InnerProbePos;
                mpb.SetVector(IdReflProbePos, new Vector4(p.x, p.y, p.z, 1f));
                var c = _live.InnerBoxCenter;
                mpb.SetVector(IdReflBoxCenter, new Vector4(c.x, c.y, c.z, 0f));
                var h = _live.InnerBoxHalf;
                mpb.SetVector(IdReflBoxHalf, new Vector4(h.x, h.y, h.z, 0f));
                mpb.SetMatrix(IdReflBoxW2L, _live.InnerBoxW2L);
            }
            else mpb.SetVector(IdReflProbePos, Vector4.zero);   // exterior: infinite environment, no box
        }

        /// <summary>Cabin-facing pane. Prefers the material or object name (Inner / Interior) so cull mode can be
        /// Back or Front depending on the mesh normals. Glass_Outer / "Outer" is never inner. Cull Front remains a last fallback.</summary>
        static bool IsInner(Renderer r)
        {
            if (r == null) return false;
            string n = r.name;
            if (!string.IsNullOrEmpty(n))
            {
                if (n.IndexOf("Outer", System.StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (n.IndexOf("Interior", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            var m = r.sharedMaterial;
            if (m != null)
            {
                string mn = m.name;
                if (!string.IsNullOrEmpty(mn))
                {
                    if (mn.IndexOf("Outer", System.StringComparison.OrdinalIgnoreCase) >= 0) return false;
                    if (mn.IndexOf("Inner", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
                if (m.HasProperty("_Cull")) return Mathf.Approximately(m.GetFloat("_Cull"), (float)UnityEngine.Rendering.CullMode.Front);
            }
            return false;
        }

        // ---- body climate hook ---------------------------------------------------------------------------------
        void SampleBody()
        {
            _bodyWet = _bodyCold = _bodyAir = 0f;
            _bodyOutsideC = float.NaN;
            _body = default;
            _body.altitude = float.PositiveInfinity;
            _body.outsideC = float.NaN;
            _body.lookColor = new Color(0.7f, 0.74f, 0.8f, 1f);

            var session = XenoarchRuntime.Session;
            var x = session != null ? session.Exploration : null;
            if (x == null) return;

            CelestialBodyDefinition body = x.CurrentBody;
            float altitude = float.PositiveInfinity;

            var d = SpaceFlightDirector.Instance;
            if (d != null && d.Origin != null && d.Builder != null)
            {
                double best = double.PositiveInfinity;
                SpaceAnchor bestAnchor = null;
                string bestId = null;
                var focus = d.Origin.Focus;
                foreach (var kv in d.Builder.Bodies)
                {
                    var a = kv.Value;
                    if (a == null || a.radius <= 0f) continue;
                    if (a.kind != SpaceAnchor.Kind.Body && a.kind != SpaceAnchor.Kind.LandableAsteroid) continue;
                    double dist = SpaceVector3d.Distance(focus, a.position);
                    if (dist < best) { best = dist; bestAnchor = a; bestId = kv.Key; }
                }
                if (bestAnchor != null)
                {
                    altitude = (float)(best - bestAnchor.radius);
                    var nb = x.Galaxy != null ? x.Galaxy.FindBody(bestId) : null;
                    if (nb != null) body = nb;
                }
            }
            else if (x.Ship != null && (x.Ship.landed || x.Ship.docked))
            {
                altitude = 0f;   // no space scene: landed or docked on the current body
            }

            if (body == null) return;

            var env = body.environment;
            var cat = WeatherCatalog.Load();
            var profile = cat != null ? cat.Find(body.Id) : null;
            float tempC = profile != null ? profile.temperatureC : (env != null ? env.surfaceTemperatureC : 15f);
            bool airless = AtmosphereEntryCatalog.IsAirless(body);
            float ceiling = AtmosphereEntryCatalog.AtmosphereCeilingMeters(body);
            _bodyOutsideC = tempC;
            var entryLook = AtmosphereEntryCatalog.ForBody(body);
            _body.valid = true;
            _body.airless = airless;
            _body.altitude = altitude;
            _body.ceiling = ceiling;
            _body.outsideC = tempC;
            _body.density01 = airless ? 0f : (profile != null ? Mathf.Clamp01(profile.Density01 * 2f) : 0.5f);
            _body.lookColor = entryLook.vignetteColor;
            _body.lookLabel = entryLook.label;

            // Ice: forms on any cold body near the ship, airless ones included (Europa).
            float coldReach = Mathf.Max(ceiling, airlessColdReachMeters);
            float nearCold = 1f - Mathf.Clamp01(Mathf.InverseLerp(coldReach * 0.5f, coldReach, altitude));
            _bodyCold = Mathf.Clamp01(Mathf.InverseLerp(coldRangeC.x, coldRangeC.y, tempC)) * nearCold;

            if (!airless)
            {
                float inAtmo = 1f - Mathf.Clamp01(Mathf.InverseLerp(ceiling * 0.7f, ceiling, altitude));
                float density = profile != null ? Mathf.Clamp01(profile.Density01 * 2f) : 0.5f;

                float rainMax = 0f;
                if (profile != null && profile.presets != null)
                    for (int i = 0; i < profile.presets.Count; i++)
                        if (profile.presets[i] != null) rainMax = Mathf.Max(rainMax, profile.presets[i].rain);
                float wet = rainMax * 0.6f * density;
                var wd = WeatherDirector.Instance;
                if (wd != null && wd.Active) wet = Mathf.Max(wet, wd.Current.rain);
                _bodyWet = Mathf.Clamp01(wet) * inAtmo;

                float speed = d != null && d.Pilot != null ? d.Pilot.Velocity.magnitude : 0f;
                _bodyAir = Mathf.Clamp01(speed / Mathf.Max(1f, airflowFullSpeed)) * inAtmo * density;
            }
        }

        // ---- inspector presets -----------------------------------------------------------------------------------
        [ContextMenu("Preset/Clear")]
        void PresetClear() { wetness = cold = airflow = 0f; moisture = dirt = dust = scratches = hud = heat = warp = 0f; }
        [ContextMenu("Preset/Rainy canopy")]
        void PresetRain() { PresetClear(); wetness = 0.8f; airflow = 0.3f; }
        [ContextMenu("Preset/Rain at speed")]
        void PresetRainFast() { PresetClear(); wetness = 0.8f; airflow = 1f; }
        [ContextMenu("Preset/Frozen moon")]
        void PresetFrost() { PresetClear(); cold = 0.85f; }
        [ContextMenu("Preset/Humid cabin")]
        void PresetHumid() { PresetClear(); driveEffects = true; moisture = 0.8f; }
        [ContextMenu("Preset/Hot entry")]
        void PresetHot() { PresetClear(); driveEffects = true; heat = 0.85f; warp = 0.5f; }
        [ContextMenu("Preset/FTL streaks")]
        void PresetWarp() { PresetClear(); driveEffects = true; warp = 1f; }
        [ContextMenu("Cracks/Test impact (Play mode)")]
        void TestImpact() { if (!ImpactRandom(1f)) Debug.Log("Plexstone Glass: impacts only run in Play mode with cracks enabled."); }
        [ContextMenu("Cracks/Test 4 impacts (Play mode)")]
        void TestImpacts() { for (int i = 0; i < 8; i++) ImpactRandom(0.5f + 0.15f * i); }
        [ContextMenu("Preset/Dirty outer")]
        void PresetDirty() { PresetClear(); driveEffects = true; dirt = 0.6f; dust = 0.5f; scratches = 0.4f; }

        void OnValidate()
        {
            fadeInSeconds = Mathf.Max(0.1f, fadeInSeconds);
            fadeOutSeconds = Mathf.Max(0.1f, fadeOutSeconds);
        }
    }
}
