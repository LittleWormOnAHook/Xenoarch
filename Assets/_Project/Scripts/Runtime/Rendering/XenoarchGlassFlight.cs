using System;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.Weather;
using UnityEngine;

namespace DMI.Xenoarch.Rendering
{
    /// <summary>Nearest-body snapshot gathered by <see cref="XenoarchGlassFX"/> a few times a second and handed to the flight sensor.</summary>
    public struct GlassBodyInfo
    {
        public bool valid;
        public bool airless;
        /// <summary>Metres above the nearest body's surface (+Infinity when unknown).</summary>
        public float altitude;
        /// <summary>Altitude where the visible atmosphere starts (0 = airless).</summary>
        public float ceiling;
        /// <summary>0..1 atmosphere thickness (surface pressure / ~101 kPa, doubled and clamped, 0.5 when no profile).</summary>
        public float density01;
        public float outsideC;
        public Color lookColor;
        public string lookLabel;
    }

    /// <summary>Tunables for wiring the Plexstone Glass into flight (ZEN-107). Lives on <see cref="XenoarchGlassFX"/>.</summary>
    [Serializable]
    public sealed class GlassFlightSettings
    {
        public bool enabled = true;
        [Header("Atmospheric plasma visual")]
        [Tooltip("Show a lightweight plasma glow around the exterior windshield during atmospheric entry.")]
        public bool entryPlasmaVisual = true;
        [Range(0f, 2f)] public float entryPlasmaIntensity = 0.8f;
        [Range(0.25f, 3f)] public float entryPlasmaSize = 1f;

        [Header("Atmosphere entry heat / plasma")]
        [Tooltip("Ship speed (m/s) at which a dense atmosphere gives full heat (heat grows with speed squared and air density).")]
        [Min(50f)] public float entryHeatFullSpeed = 900f;
        [Min(0.1f)] public float entryHeatGain = 4f;
        [ColorUsage(false, true)] public Color plasmaColor = new Color(1.6f, 0.62f, 0.2f, 1f);
        [Tooltip("How much of the body's own entry-veil colour is mixed into the plasma.")]
        [Range(0f, 1f)] public float plasmaBodyTint = 0.3f;
        [Tooltip("Plasma streaks along the glass at full heat (reuses the speed-streak layer).")]
        [Range(0f, 1f)] public float plasmaStreaks = 0.55f;
        [Tooltip("How fast the heat builds / cools off (per second).")]
        public Vector2 heatRiseFall = new Vector2(1.5f, 0.35f);
        [Tooltip("Heat boils water off and melts frost: 0 = no effect, 1 = fully dry / thawed at full heat.")]
        [Range(0f, 1f)] public float heatDriesRain = 0.85f;
        [Range(0f, 1f)] public float heatMeltsFrost = 0.95f;

        [Header("Sol heat zone")]
        [ColorUsage(false, true)] public Color solarColor = new Color(1.5f, 0.78f, 0.35f, 1f);
        [Range(0f, 1f)] public float solarHeatGain = 0.9f;

        [Header("Speed / warp streaks")]
        [Tooltip("Master switch for the glass warp / sublight / ion / FTL / plasma streak layer in Play. OFF by default (the game has its own sublight effect). Turn on to bring the old streaks back; nothing is deleted.")]
        public bool warpStreaksEnabled = false;
        [ColorUsage(false, true)] public Color ionBoostColor = new Color(0.7f, 0.9f, 1.3f, 1f);
        [ColorUsage(false, true)] public Color sublightColor = new Color(1.3f, 1f, 0.45f, 1f);
        [ColorUsage(false, true)] public Color ftlColor = new Color(0.5f, 0.75f, 2f, 1f);
        [Range(0f, 1f)] public float ionBoostStreaks = 0.22f;
        [Range(0f, 1f)] public float sublightStreaks = 0.55f;
        [Range(0f, 1f)] public float ftlWindupStreaks = 0.4f;
        [Range(0f, 1f)] public float ftlSpoolStreaks = 0.6f;
        [Range(0f, 1f)] public float ftlJumpStreaks = 1f;
        [Min(0.2f)] public float ftlDropFadeSeconds = 2.5f;
        [Tooltip("Streak build / fade rates (per second).")]
        public Vector2 warpRiseFall = new Vector2(2f, 1.2f);
        [Tooltip("Ion / sublight streaks fade out inside an atmosphere (the plasma takes over).")]
        public bool fadeSpaceStreaksInAtmosphere = true;

        [Header("Rain, condensation and wind on descent")]
        [Tooltip("Fog / cloud passage adds wetness to the outer pane.")]
        [Range(0f, 1f)] public float cloudWetness = 0.6f;
        [Tooltip("Cabin glass fogs when a cold hull drops into a thick atmosphere (inner pane condensation).")]
        [Range(0f, 1f)] public float descentCondensation = 0.55f;
        [Tooltip("Surface wind adds airflow across the glass (and its direction while hovering).")]
        [Range(0f, 1f)] public float windAirflow = 0.5f;

        [Header("Dust and debris kick-up")]
        [Tooltip("Height above the ground where thruster blast starts to throw dust and debris at the glass (m).")]
        [Min(5f)] public float kickRangeMeters = 90f;
        [Tooltip("Distance under which the effect is at full strength (m).")]
        [Min(0f)] public float kickFullMeters = 8f;
        [Range(0f, 1f)] public float kickStrength = 0.85f;
        [Tooltip("Extra burst when the landing gear touches down / the ship lifts off.")]
        [Range(0f, 1f)] public float touchdownBurst = 1f;
        [Min(0.5f)] public float burstSeconds = 5f;
        [Tooltip("Seconds for the dust to settle / fall off the glass after the blast.")]
        [Min(1f)] public float settleSeconds = 14f;
        [Tooltip("Wet ground (rain) throws mud smears instead of dry dust.")]
        [Range(0f, 1f)] public float mudWhenRaining = 0.8f;
    }

    /// <summary>
    /// Polls the existing flight systems (pilot, FTL sequence / wind-up, solar heat, landing, weather, belt fields and rings)
    /// and turns them into smoothed glass effect levels. Cheap: a handful of static reads per frame, no allocation.
    /// </summary>
    public sealed class GlassFlightSensor
    {
        readonly GlassFlightSettings _s;
        public GlassFlightSensor(GlassFlightSettings s) { _s = s; }

        // ---- outputs ---------------------------------------------------------------------------------------------
        public float Heat { get; private set; }
        public float EntryPlasma { get; private set; }
        public Color HeatColor { get; private set; } = Color.white;
        public float Warp { get; private set; }
        public Color WarpColor { get; private set; } = Color.white;
        public float Dust { get; private set; }
        public float Dirt { get; private set; }
        /// <summary>Extra outer-pane wetness from clouds / fog.</summary>
        public float CloudWet { get; private set; }
        /// <summary>Extra inner-pane condensation from descending into a thick atmosphere.</summary>
        public float Condense { get; private set; }
        /// <summary>Surface wind across the glass, 0..1.</summary>
        public float Wind { get; private set; }
        public Vector2 WindDirection { get; private set; }

        // hazards for the impact system
        public float Storm { get; private set; }
        public float Belt { get; private set; }
        public float Ring { get; private set; }
        public float AtmoFlight { get; private set; }
        public float Speed { get; private set; }
        public float SpeedFactor { get; private set; }
        /// <summary>Direction of travel in the ship's local frame (zero when stationary).</summary>
        public Vector3 TravelLocal { get; private set; }
        public bool InFtl { get; private set; }

        // ---- state -----------------------------------------------------------------------------------------------
        float _ftlT, _ftlWarp, _burst;
        ShipFtlSequence.Phase _lastPhase = ShipFtlSequence.Phase.Idle;
        bool _lastTouched, _lastBusy;
        SpaceFtlPilotJump _jump; float _nextJumpFind;

        public void Reset()
        {
            Heat = EntryPlasma = Warp = Dust = Dirt = CloudWet = Condense = Wind = Storm = Belt = Ring = AtmoFlight = Speed = SpeedFactor = 0f;
            _ftlT = _ftlWarp = _burst = 0f; InFtl = false; TravelLocal = Vector3.zero;
        }

        public void Tick(float dt, in GlassBodyInfo b)
        {
            var d = SpaceFlightDirector.Instance;
            var pilot = d != null ? d.Pilot : null;
            Vector3 vel = pilot != null ? pilot.Velocity : Vector3.zero;
            Speed = vel.magnitude;
            SpeedFactor = Mathf.Clamp01(Speed / Mathf.Max(1f, 300f));
            TravelLocal = Speed > 0.5f && d != null ? (Quaternion.Inverse(d.ShipRotation) * vel).normalized : Vector3.zero;

            bool air = b.valid && !b.airless;
            float depth = air ? 1f - Mathf.Clamp01(b.altitude / Mathf.Max(1f, b.ceiling)) : 0f;
            float density = air ? b.density01 : 0f;

            // ---------------- heat: entry plasma, entry event, Sol heat zone
            float entry = 0f;
            if (air && depth > 0f)
            {
                float densityAt = density * Mathf.Pow(depth, 1.5f);
                float r = Speed / Mathf.Max(50f, _s.entryHeatFullSpeed);
                entry = Mathf.Clamp01(densityAt * r * r * _s.entryHeatGain);
            }
            var fx = TonysMoonEntryFx.Instance;
            float entryEvent = 0f, entryHaze = 0f;
            Color evtColor = b.lookColor;
            if (fx != null && fx.Amount01 > 0.001f)
            {
                var look = fx.CurrentLook;
                bool airlessLook = look.label == AtmosphereEntryCatalog.AirlessLight.label || look.label == AtmosphereEntryCatalog.AirlessExit.label;
                if (airlessLook) entryHaze = fx.Amount01 * 0.3f;
                else { entryEvent = Mathf.Clamp01(fx.Amount01) * 0.6f; evtColor = look.vignetteColor; }
            }
            float solar = 0f;
            var sh = SpaceSolarHeat.Instance;
            if (sh != null) solar = Mathf.Clamp01(sh.Heat01) * _s.solarHeatGain;

            float plasma = Mathf.Max(entry, entryEvent);
            EntryPlasma = Mathf.MoveTowards(EntryPlasma, plasma, dt * (plasma > EntryPlasma ? _s.heatRiseFall.x : _s.heatRiseFall.y));
            float heatTarget = Mathf.Max(plasma, solar);
            Heat = Mathf.MoveTowards(Heat, heatTarget, dt * (heatTarget > Heat ? _s.heatRiseFall.x : _s.heatRiseFall.y));
            Color plasmaCol = Color.Lerp(_s.plasmaColor, new Color(evtColor.r * 1.5f, evtColor.g * 1.5f, evtColor.b * 1.5f, 1f), _s.plasmaBodyTint);
            HeatColor = solar > plasma ? _s.solarColor : plasmaCol;

            // ---------------- warp streaks
            float ion = pilot != null ? Mathf.Clamp01(pilot.Boost) * _s.ionBoostStreaks : 0f;
            float sub = pilot != null && pilot.SublightEngaged ? Mathf.Clamp01(Mathf.Max(0.25f, pilot.SublightLevel)) * _s.sublightStreaks : 0f;
            if (_s.fadeSpaceStreaksInAtmosphere) { float vac = 1f - Mathf.Clamp01(depth * 3f * Mathf.Max(0.3f, density)); ion *= vac; sub *= vac; }
            float ftl = TickFtl(dt, d);
            float plasmaStreak = Mathf.Max(entry, entryEvent) * _s.plasmaStreaks;

            float sum = ion + sub + ftl + plasmaStreak;
            float warpTarget = Mathf.Clamp01(Mathf.Max(Mathf.Max(ion, sub), Mathf.Max(ftl, plasmaStreak)));
            if (!_s.warpStreaksEnabled) { warpTarget = 0f; sum = 0f; Warp = 0f; }
            else Warp = Mathf.MoveTowards(Warp, warpTarget, dt * (warpTarget > Warp ? _s.warpRiseFall.x : _s.warpRiseFall.y));
            if (sum > 1e-4f)
            {
                Vector4 c = (Vector4)_s.ionBoostColor * ion + (Vector4)_s.sublightColor * sub + (Vector4)_s.ftlColor * ftl + (Vector4)plasmaCol * plasmaStreak;
                c /= sum;
                WarpColor = new Color(c.x, c.y, c.z, 1f);
            }

            // ---------------- weather: wind, clouds, condensation
            var wd = WeatherDirector.Instance;
            float wind = 0f, fog = 0f, dustW = 0f, ash = 0f, devils = 0f, rain = 0f;
            Vector2 wdir = Vector2.zero;
            if (wd != null && wd.Active && air)
            {
                var st = wd.Current;
                wind = Mathf.Clamp01(st.wind); fog = Mathf.Clamp01(st.fog); dustW = Mathf.Clamp01(st.dust);
                ash = Mathf.Clamp01(st.ashfall); devils = Mathf.Clamp01(st.devils); rain = Mathf.Clamp01(st.rain);
                wdir = wd.WindDirection;
                Storm = Mathf.Clamp01(Mathf.Max(Mathf.Max(wind * 0.8f, dustW), Mathf.Max(ash, devils)) * (0.4f + 0.6f * density) + wd.Gust01 * 0.25f * wind);
            }
            else Storm = 0f;
            Wind = wind * _s.windAirflow;
            WindDirection = wdir;
            CloudWet = Mathf.Clamp01(fog * _s.cloudWetness * (air ? depth * 2f : 0f) * density * 2f);

            // condensation: cold hull + thick, humid air
            float coldSoak = Mathf.Clamp01(Mathf.InverseLerp(2f, 40f, 21f - (float.IsNaN(b.outsideC) ? 0f : b.outsideC)));
            float condTarget = air ? Mathf.Clamp01(depth * 2f) * density * (0.5f + 0.5f * Mathf.Max(fog, rain)) * (1f - coldSoak * 0.4f) * _s.descentCondensation : 0f;
            // a freezing outside leaves frost, not fog; condensation needs it to be at least not extreme
            if (b.outsideC < -40f) condTarget *= 0.3f;
            Condense = Mathf.MoveTowards(Condense, condTarget, dt * (condTarget > Condense ? 0.08f : 0.03f));

            // ---------------- landing / take-off dust and debris
            TickDust(dt, d, pilot, b, wd, dustW, rain, entryHaze);

            // ---------------- impact hazards
            int tier = BeltFieldDirector.ActiveDensity;
            Belt = tier <= 0 ? 0f : (tier >= 2 ? 1f : 0.5f);
            Ring = PlanetRingDebris.Proximity01;
            AtmoFlight = air ? depth * density * SpeedFactor : 0f;
        }

        float TickFtl(float dt, SpaceFlightDirector d)
        {
            float target = 0f;
            var seq = ShipFtlSequence.Active;
            if (seq != null && seq.Running)
            {
                InFtl = true;
                if (seq.CurrentPhase != _lastPhase) { _lastPhase = seq.CurrentPhase; _ftlT = 0f; }
                _ftlT += dt;
                switch (seq.CurrentPhase)
                {
                    case ShipFtlSequence.Phase.Spool: target = Mathf.Lerp(_s.ftlWindupStreaks, _s.ftlSpoolStreaks, Mathf.Clamp01(_ftlT / 3f)); break;
                    case ShipFtlSequence.Phase.Jump: target = Mathf.Lerp(_s.ftlSpoolStreaks, _s.ftlJumpStreaks, Mathf.Clamp01(_ftlT / 1.5f)); break;
                    case ShipFtlSequence.Phase.Drop: target = _s.ftlJumpStreaks * (1f - Mathf.Clamp01(_ftlT / _s.ftlDropFadeSeconds)); break;
                }
            }
            else
            {
                InFtl = false; _lastPhase = ShipFtlSequence.Phase.Idle; _ftlT = 0f;
                if (_jump == null && Time.unscaledTime >= _nextJumpFind) { _nextJumpFind = Time.unscaledTime + 2f; _jump = UnityEngine.Object.FindAnyObjectByType<SpaceFtlPilotJump>(); }
                if (_jump != null && _jump.Winding) target = _jump.Windup01 * _s.ftlWindupStreaks;
            }
            _ftlWarp = Mathf.MoveTowards(_ftlWarp, target, dt * 3f);
            return _ftlWarp;
        }

        void TickDust(float dt, SpaceFlightDirector d, SpaceShipPilot pilot, in GlassBodyInfo b, WeatherDirector wd, float dustWeather, float rain, float entryHaze)
        {
            bool touched = TonysMoonLanding.AnyTouchedDown;
            bool busy = TonysMoonLanding.IsDescending;
            if (touched && !_lastTouched) _burst = Mathf.Max(_burst, _s.touchdownBurst);                 // gear down
            if (busy && !_lastBusy && touched) _burst = Mathf.Max(_burst, _s.touchdownBurst * 0.9f);     // take-off start
            _lastTouched = touched; _lastBusy = busy;
            _burst = Mathf.Max(0f, _burst - dt / Mathf.Max(0.5f, _s.burstSeconds));

            float agl = float.PositiveInfinity;
            LandingHeightZone.Tick(dt);
            if (!float.IsInfinity(LandingHeightZone.AglMeters)) agl = LandingHeightZone.AglMeters;
            else if (busy && d != null && d.Builder != null && d.Builder.Bodies != null
                     && d.Builder.Bodies.TryGetValue(TonysMoonIds.BodyId, out var moon) && moon != null)
                TonysMoonLanding.TryAltitude(moon, out agl);

            float kick = 0f;
            if (!float.IsInfinity(agl) && agl < _s.kickRangeMeters)
            {
                float low = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(_s.kickFullMeters, _s.kickRangeMeters, agl));
                float thrust = pilot != null ? Mathf.Clamp01(pilot.Thrust.magnitude + pilot.Boost * 0.5f) : 0f;
                if (busy) thrust = Mathf.Max(thrust, 0.8f);
                kick = low * thrust * _s.kickStrength;
            }

            bool airless = !b.valid || b.airless;
            float dusty = airless ? 1f : Mathf.Clamp01(0.45f + dustWeather);
            float wet = (!airless && rain > 0.3f) ? _s.mudWhenRaining : 0f;
            float target = Mathf.Max(kick, _burst * 0.9f);
            float dustTarget = target * dusty * (1f - wet) + entryHaze;
            float dirtTarget = target * Mathf.Lerp(0.35f, 1f, wet) * 0.8f + entryHaze * 0.5f;
            float fall = 1f / Mathf.Max(1f, _s.settleSeconds);
            Dust = Mathf.MoveTowards(Dust, dustTarget, dt * (dustTarget > Dust ? 1.2f : fall));
            Dirt = Mathf.MoveTowards(Dirt, dirtTarget, dt * (dirtTarget > Dirt ? 1.0f : fall * 0.7f));
        }

        /// <summary>Impacts per second right now from the hazards around the ship (before the random roll).</summary>
        public float ImpactRate(GlassCrackSettings c)
        {
            float sp = Mathf.Clamp01(Speed / Mathf.Max(1f, c.speedForFullRate));
            float spFloor = Mathf.Max(sp, Mathf.Clamp01(c.minSpeedFactor));
            float perMin = Storm * c.stormImpactsPerMinute * (0.3f + 0.7f * spFloor)
                         + Belt * c.beltImpactsPerMinute * spFloor
                         + Ring * c.ringImpactsPerMinute * spFloor
                         + AtmoFlight * c.atmosphereFlightImpactsPerMinute;
            return perMin * Mathf.Max(0f, c.impactRateScale) / 60f;
        }

        /// <summary>0..2 impact strength for a random hazard hit.</summary>
        public float RollStrength(GlassCrackSettings c)
        {
            float hazard = Mathf.Max(Mathf.Max(Storm, Belt), Mathf.Max(Ring, AtmoFlight));
            float sp = Mathf.Clamp01(Speed / Mathf.Max(1f, c.speedForFullRate));
            return Mathf.Clamp(0.3f + hazard * 0.35f + sp * 0.5f + UnityEngine.Random.value * 0.35f, 0.15f, 1.6f);
        }
    }
}
