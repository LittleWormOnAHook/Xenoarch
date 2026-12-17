using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>Optional per-system star override (Phase 3, 2026-12-14). Nothing here changes a look until a flag is set.</summary>
    [Serializable]
    public sealed class SystemLightingOverride
    {
        public string systemId;
        [Tooltip("Replace the colour derived from the star class.")] public bool overrideColor;
        public Color color = Color.white;
        [Tooltip("Multiplies every light this star makes (surface sun, cabin sun, in-system star light). 1 = derived value.")]
        public float brightnessScale = 1f;
        [Tooltip("Replace the in-system star light (space layer) intensity.")] public bool overrideStarLight;
        public float starLightIntensity = LightingProfiles.DefaultSpaceStarLight;
        public bool IsDefault => !overrideColor && !overrideStarLight && Mathf.Approximately(brightnessScale, 1f);
    }

    /// <summary>Optional per-body lighting override. Absolute values replace the computed ones; ambient is a multiplier.</summary>
    [Serializable]
    public sealed class BodyLightingOverride
    {
        public string bodyId;
        [Tooltip("Replace the landing-scene sun intensity (computed: surface constant x sqrt(flux) x system brightness).")] public bool overrideSurfaceSun;
        public float surfaceSun = 1.6f;
        [Tooltip("Replace the ship cabin sun intensity while the ship is at this body.")] public bool overrideShipSun;
        public float shipSun = 1.1f;
        [Tooltip("Multiplies the environment's ambient colour on this body's surface (only where the environment has Apply Lighting on). 1 = unchanged.")]
        public float ambientScale = 1f;
        public bool IsDefault => !overrideSurfaceSun && !overrideShipSun && Mathf.Approximately(ambientScale, 1f);
    }

    /// <summary>Global light constants. Each one defaults to today's number; an *Override flag is needed before the SunDirector inspector value is replaced.</summary>
    [Serializable]
    public sealed class GlobalLightingSettings
    {
        [Tooltip("In-system star light (space layer) intensity. Was hard-coded 1.6 in SpaceSystemBuilder.")] public float spaceStarLight = LightingProfiles.DefaultSpaceStarLight;
        public bool overrideSurfaceAtEarthFlux; public float surfaceAtEarthFlux = 1.6f;
        public bool overrideShipAtEarthFlux; public float shipAtEarthFlux = 1.1f;
        public bool IsDefault => Mathf.Approximately(spaceStarLight, LightingProfiles.DefaultSpaceStarLight) && !overrideSurfaceAtEarthFlux && !overrideShipAtEarthFlux;
    }

    [Serializable]
    public sealed class LightingProfileData
    {
        public int version = 1;
        public GlobalLightingSettings global = new GlobalLightingSettings();
        public List<SystemLightingOverride> systems = new List<SystemLightingOverride>();
        public List<BodyLightingOverride> bodies = new List<BodyLightingOverride>();
        public LightingProfileData Normalize()
        {
            if (global == null) global = new GlobalLightingSettings();
            if (systems == null) systems = new List<SystemLightingOverride>();
            if (bodies == null) bodies = new List<BodyLightingOverride>();
            return this;
        }
    }

    /// <summary>
    /// Lighting profile data and the resolvers the lights use (Phase 3, 2026-12-14). Stored in
    /// StreamingAssets/XenoarchLightingProfiles.json: read at runtime (editor and players); written only by the editor Studio,
    /// automatically ~0.8 s after the last edit. The file is not created until something is changed. With no file, or with
    /// every override off, every resolver returns exactly today's value (same operations as the code it replaced), so nothing
    /// changes visually. <see cref="Version"/> increments on every edit; SunDirector, SpaceSystemBuilder and EnvironmentDirector poll it
    /// and update live, so edits show in Play Mode at once.
    /// </summary>
    public static class LightingProfiles
    {
        public const string FileName = "XenoarchLightingProfiles.json";
        /// <summary>The in-system star light that SpaceSystemBuilder hard-coded before Phase 3.</summary>
        public const float DefaultSpaceStarLight = 1.6f;

        static LightingProfileData _data;
        public static int Version { get; private set; }
        static string FilePath => Path.Combine(Application.streamingAssetsPath, FileName);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _data = null; Version = 0; _dirty = false; }

        public static LightingProfileData Data
        {
            get
            {
                if (_data != null) return _data;
                _data = new LightingProfileData();
                try
                {
                    string p = FilePath;
                    if (File.Exists(p)) _data = (JsonUtility.FromJson<LightingProfileData>(File.ReadAllText(p)) ?? new LightingProfileData()).Normalize();
                }
                catch (Exception e) { Debug.LogWarning("[Lighting] profile file could not be read; using defaults: " + e.Message); _data = new LightingProfileData(); }
                return _data;
            }
        }

        public static SystemLightingOverride FindSystem(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var s in Data.systems) if (s != null && s.systemId == id) return s;
            return null;
        }

        public static BodyLightingOverride FindBody(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var b in Data.bodies) if (b != null && b.bodyId == id) return b;
            return null;
        }

        /// <summary>The editable record for a system (created on demand, not saved until it differs from the default).</summary>
        public static SystemLightingOverride EditSystem(string id)
        {
            var s = FindSystem(id);
            if (s == null) { s = new SystemLightingOverride { systemId = id }; Data.systems.Add(s); }
            return s;
        }

        public static BodyLightingOverride EditBody(string id)
        {
            var b = FindBody(id);
            if (b == null) { b = new BodyLightingOverride { bodyId = id }; Data.bodies.Add(b); }
            return b;
        }

        /// <summary>Call after changing any record (or <see cref="Data"/>.global): bumps <see cref="Version"/>, drops default records, schedules a save.</summary>
        public static void Changed()
        {
            Data.systems.RemoveAll(s => s == null || s.IsDefault);
            Data.bodies.RemoveAll(b => b == null || b.IsDefault);
            Version++;
            _dirty = true;
            _dueAt = Time.realtimeSinceStartupAsDouble + 0.8;
        }

        public static void ResetSystem(string id) { Data.systems.RemoveAll(s => s != null && s.systemId == id); Changed(); }
        public static void ResetBody(string id) { Data.bodies.RemoveAll(b => b != null && b.bodyId == id); Changed(); }
        public static void ResetGlobal() { Data.global = new GlobalLightingSettings(); Changed(); }

        // ---- resolvers (defaults reproduce the pre-Phase 3 numbers exactly) ------------------------------------------------
        /// <summary>Star colour: the override if set, else <paramref name="derived"/> unchanged.</summary>
        public static Color StarColor(string systemId, Color derived)
        {
            var s = FindSystem(systemId);
            return s != null && s.overrideColor ? new Color(s.color.r, s.color.g, s.color.b, derived.a) : derived;
        }

        public static float SystemBrightness(string systemId) { var s = FindSystem(systemId); return s != null ? Mathf.Max(0f, s.brightnessScale) : 1f; }

        /// <summary>In-system star light intensity (space layer): override, else global x system brightness (1.6 by default).</summary>
        public static float SpaceStarLight(string systemId)
        {
            var s = FindSystem(systemId);
            if (s != null && s.overrideStarLight) return Mathf.Max(0f, s.starLightIntensity);
            return Mathf.Max(0f, Data.global.spaceStarLight) * SystemBrightness(systemId);
        }

        /// <summary>Sun intensity at Earth-equivalent flux: the global override if set, else the SunDirector inspector value.</summary>
        public static float SurfaceAtEarthFlux(float inspectorValue) => Data.global.overrideSurfaceAtEarthFlux ? Mathf.Max(0f, Data.global.surfaceAtEarthFlux) : inspectorValue;
        public static float ShipAtEarthFlux(float inspectorValue) => Data.global.overrideShipAtEarthFlux ? Mathf.Max(0f, Data.global.shipAtEarthFlux) : inspectorValue;

        /// <summary>Landing-scene sun intensity. <paramref name="computed"/> is surface constant x sqrt(flux) (today's value).</summary>
        public static float SurfaceSun(string systemId, string bodyId, float computed)
        {
            var b = FindBody(bodyId);
            if (b != null && b.overrideSurfaceSun) return Mathf.Max(0f, b.surfaceSun);
            return computed * SystemBrightness(systemId);
        }

        /// <summary>Ship cabin sun intensity. <paramref name="computed"/> is ship constant x sqrt(flux) (today's value).</summary>
        public static float ShipSun(string systemId, string bodyId, float computed)
        {
            var b = FindBody(bodyId);
            if (b != null && b.overrideShipSun) return Mathf.Max(0f, b.shipSun);
            return computed * SystemBrightness(systemId);
        }

        public static float AmbientScale(string bodyId) { var b = FindBody(bodyId); return b != null ? Mathf.Max(0f, b.ambientScale) : 1f; }

        // ---- saving (editor only; the file is created on the first real edit) ----------------------------------------------
        static bool _dirty;
        static double _dueAt;
        public static bool SavePending => _dirty;

        /// <summary>Editor: writes the file once the debounce has elapsed. Called every editor update by the Studio.</summary>
        public static void TickSave() { if (_dirty && Time.realtimeSinceStartupAsDouble >= _dueAt) SaveNow(); }
        public static void FlushIfPending() { if (_dirty) SaveNow(); }

        public static bool SaveNow()
        {
#if UNITY_EDITOR
            try
            {
                string p = FilePath;
                bool nothing = Data.global.IsDefault && Data.systems.Count == 0 && Data.bodies.Count == 0;
                if (nothing) { if (File.Exists(p)) File.Delete(p); _dirty = false; return true; }
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                string tmp = p + ".tmp";
                File.WriteAllText(tmp, JsonUtility.ToJson(Data, true));
                if (File.Exists(p)) File.Delete(p);
                File.Move(tmp, p);
                _dirty = false;
                return true;
            }
            catch (Exception e) { Debug.LogWarning("[Lighting] could not save the profile: " + e.Message); return false; }
#else
            _dirty = false;
            return false;
#endif
        }
    }
}
