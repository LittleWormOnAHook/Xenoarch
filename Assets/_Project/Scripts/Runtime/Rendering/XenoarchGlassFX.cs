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
    /// Runtime controller for the "Xenoarch/Glass" shader. Put it on the cockpit glass object (or its parent); it finds the
    /// child renderers that use the shader and drives them through MaterialPropertyBlocks, so the shared materials
    /// (M_Xenoarch_Glass_Inner / _Outer) are never modified.
    ///
    /// It always drives: gravity / airflow directions, Wetness (rain on the outer glass), Cold (ice crystals) and the
    /// master effects intensity. Wetness and Cold come from the per-body climate (WeatherProfile temperature, pressure
    /// and rain, or the body's EnvironmentProfile) near the nearest body, fade in on arrival and out on departure, and can
    /// also be set by anything else through <see cref="Wetness"/>, <see cref="Cold"/> or <see cref="SetClimate"/>.
    /// Optional: cabin-temperature condensation, and a preview group that overrides the per-material sliders.
    /// Nothing here touches Glass.mat, Ship_Starter.unity or the Mark_1 prefab.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Xenoarch/Glass FX")]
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
        static readonly int IdCrack = Shader.PropertyToID("_Crack");
        static readonly int IdHud = Shader.PropertyToID("_Hud");
        static readonly int IdHeat = Shader.PropertyToID("_Heat");
        static readonly int IdReflSource = Shader.PropertyToID("_ReflectionSource");
        static readonly int IdReflCube = Shader.PropertyToID("_ReflectionCube");
        static readonly int IdReflCubeHdr = Shader.PropertyToID("_ReflectionCube_HDR");
        static readonly int IdReflProbePos = Shader.PropertyToID("_ReflProbePos");
        static readonly int IdReflBoxCenter = Shader.PropertyToID("_ReflBoxCenter");
        static readonly int IdReflBoxHalf = Shader.PropertyToID("_ReflBoxHalf");
        static readonly int IdReflBoxW2L = Shader.PropertyToID("_ReflBoxW2L");

        public enum GravitySource { World, Cabin }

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

        [Header("Inner pane (Glass_Interior)")]
        [Tooltip("Rain and rolling water only ever run on the OUTER pane (they are seen through the cabin glass). Ice crystals may also creep onto the inner pane: 0 = outer only, 1 = same as outer.")]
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

        [Header("Preview overrides (replace the material sliders while on)")]
        public bool driveEffects;
        [Range(0f, 1f)] public float moisture;
        [Range(0f, 1f)] public float dirt;
        [Range(0f, 1f)] public float dust;
        [Range(0f, 1f)] public float scratches;
        [Range(0f, 1f)] public float crack;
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

        public void SetClimate(float wetness01, float cold01, float airflow01 = 0f)
        {
            Wetness = wetness01; Cold = cold01; airflow = Mathf.Clamp01(airflow01);
        }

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

        void OnDisable()
        {
            if (_mpb == null) _mpb = new MaterialPropertyBlock();
            _mpb.Clear();
            DisposeLive();
            for (int i = 0; i < renderers.Count; i++)
                if (renderers[i] != null) renderers[i].SetPropertyBlock(null);
        }

        void LateUpdate()
        {
            bool play = Application.isPlaying;
            float dt = play ? Time.unscaledDeltaTime : 0f;

            float tgtWet = wetness, tgtCold = cold, tgtAir = airflow;
            if (play && autoFromBody)
            {
                if (Time.unscaledTime >= _nextBodySample)
                {
                    _nextBodySample = Time.unscaledTime + 0.25f;
                    SampleBody();
                }
                tgtWet = Mathf.Max(tgtWet, _bodyWet);
                tgtCold = Mathf.Max(tgtCold, _bodyCold);
                tgtAir = Mathf.Max(tgtAir, _bodyAir);
            }

            if (play)
            {
                _curWet = Fade(_curWet, tgtWet, dt);
                _curCold = Fade(_curCold, tgtCold, dt);
                _curAir = Fade(_curAir, tgtAir, dt * 3f);
            }
            else { _curWet = tgtWet; _curCold = tgtCold; _curAir = tgtAir; }

            float moistTarget = moisture;
            if (moistureFromTemperature)
            {
                float outside = !float.IsNaN(_bodyOutsideC) && play && autoFromBody ? _bodyOutsideC : fallbackOutsideC;
                moistTarget = Mathf.Clamp01(Mathf.InverseLerp(2f, 40f, cabinTemperatureC - outside)) * cabinHumidity;
            }
            _curMoisture = play && (moistureFromTemperature) ? Fade(_curMoisture, moistTarget, dt * 0.5f) : moistTarget;

            if (play) UpdateLive(dt); else DisposeLive();
            Apply();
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
                if (IsInner(r)) { if (hi) ib.Encapsulate(r.bounds); else { ib = r.bounds; hi = true; } }
                else { if (ho) ob.Encapsulate(r.bounds); else { ob = r.bounds; ho = true; } }
            }
            if (!hi) ib = ho ? ob : new Bounds(transform.position, Vector3.one);
            if (!ho) ob = ib;
            Vector3? helmPoint = _helm != null ? _helm.transform.position : (Vector3?)null;
            _live.Tick(dt, transform, _glassArr, ib, ob, helmPoint, _outside);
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

            Vector3 grav = ComputeGravity();
            Vector3 air = ComputeAirflow();

            for (int i = 0; i < renderers.Count; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                r.GetPropertyBlock(_mpb);
                _mpb.SetFloat(IdIntensity, effectsIntensity);
                bool inner = IsInner(r);
                _mpb.SetFloat(IdWetness, inner ? 0f : _curWet);
                _mpb.SetFloat(IdCold, inner ? _curCold * innerFrost : _curCold);
                _mpb.SetFloat(IdAirflow, _curAir);
                _mpb.SetVector(IdAirflowWS, air);
                _mpb.SetVector(IdGravityWS, grav);
                if (useObjectBoundsForEdges)
                {
                    var b = r.localBounds;
                    _mpb.SetFloat(IdEdgeMode, 3f);
                    _mpb.SetVector(IdBoundsCenter, b.center);
                    _mpb.SetVector(IdBoundsExtents, b.extents);
                }
                if (driveEffects || moistureFromTemperature)
                    _mpb.SetFloat(IdMoisture, inner ? _curMoisture : 0f);   // condensation and edge fog: inner pane only
                if (driveEffects)
                {
                    _mpb.SetFloat(IdDirt, dirt);
                    _mpb.SetFloat(IdDust, dust);
                    _mpb.SetFloat(IdScratches, scratches);
                    _mpb.SetFloat(IdCrack, crack);
                    _mpb.SetFloat(IdHud, hud);
                    _mpb.SetFloat(IdHeat, heat);
                }
                ApplyReflection(_mpb, r, inner);
                r.SetPropertyBlock(_mpb);
            }
        }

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
            }
            return transform.TransformDirection(airflowLocal).normalized;
        }

        void ApplyReflection(MaterialPropertyBlock mpb, Renderer r, bool inner)
        {
            var m = r.sharedMaterial;
            float baseSrc = m != null && m.HasProperty(IdReflSource) ? m.GetFloat(IdReflSource) : 1f;
            Texture tex = _live != null ? (inner ? _live.InnerTexture : _live.OuterTexture) : null;
            if (tex == null)
            {
                mpb.SetFloat(IdReflSource, baseSrc);
                mpb.SetVector(IdReflProbePos, Vector4.zero);
                return;
            }
            mpb.SetFloat(IdReflSource, 2f);
            mpb.SetTexture(IdReflCube, tex);
            mpb.SetVector(IdReflCubeHdr, new Vector4(1f, 1f, 0f, 0f));
            if (inner)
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

        /// <summary>The cabin-facing pane: its material culls front faces (M_Xenoarch_Glass_Inner) or the mesh is named Interior.</summary>
        static bool IsInner(Renderer r)
        {
            var m = r.sharedMaterial;
            if (m != null && m.HasProperty("_Cull")) return Mathf.Approximately(m.GetFloat("_Cull"), (float)UnityEngine.Rendering.CullMode.Front);
            return r.name.IndexOf("Interior", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ---- body climate hook ---------------------------------------------------------------------------------
        void SampleBody()
        {
            _bodyWet = _bodyCold = _bodyAir = 0f;
            _bodyOutsideC = float.NaN;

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
        void PresetClear() { wetness = cold = airflow = 0f; moisture = dirt = dust = scratches = crack = hud = heat = 0f; }
        [ContextMenu("Preset/Rainy canopy")]
        void PresetRain() { PresetClear(); wetness = 0.8f; airflow = 0.3f; }
        [ContextMenu("Preset/Rain at speed")]
        void PresetRainFast() { PresetClear(); wetness = 0.8f; airflow = 1f; }
        [ContextMenu("Preset/Frozen moon")]
        void PresetFrost() { PresetClear(); cold = 0.85f; }
        [ContextMenu("Preset/Humid cabin")]
        void PresetHumid() { PresetClear(); driveEffects = true; moisture = 0.8f; }
        [ContextMenu("Preset/Dirty outer")]
        void PresetDirty() { PresetClear(); driveEffects = true; dirt = 0.6f; dust = 0.5f; scratches = 0.4f; }

        void OnValidate()
        {
            fadeInSeconds = Mathf.Max(0.1f, fadeInSeconds);
            fadeOutSeconds = Mathf.Max(0.1f, fadeOutSeconds);
        }
    }
}
