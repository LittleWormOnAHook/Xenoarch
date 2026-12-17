using System;
using System.IO;
using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>First PCG planet-creator preset.  Kept in code so the prototype has no authored planet assets.</summary>
    public static class ProtoB2130
    {
        public const string SystemId = "sys.proto_b2130";
        public const string StarId = "body.proto_b2130.star";
        public const string BodyId = "body.proto_b2130.earthlike";
        public const string DisplayName = "Proto B2130";
        public const string SystemDisplayName = "Praxus";
        public const string StarDisplayName = "Praxus";
        public const int Seed = 2130;

        public static PlanetCreatorSettings Settings { get; } = ApplySavedLive(new PlanetCreatorSettings
        {
            seed = Seed,
            radiusMeters = 10000f,
            waterCoverage = 0.75f,
            continentalness = 0.56f,
            maxReliefMeters = 620f,
            hillReliefMeters = 130f,
            cloudOpacity = 0.32f,
            surfaceFogStrength = 0.5f,
            surfaceFogBaseDensity = 0.0008f,
            surfaceFogHeightMeters = 220f,
            polarIceCoverage = 0.12f,
            desertCoverage = 0.18f,
            forestCoverage = 0.46f,
            grassCoverage = 0.64f,
            treesPerTerrainPatch = 2,
            grassDensity = 7,
            treeLod0Distance = 55f,
            treeLod1Distance = 140f,
            foliageDrawDistance = 240f,
            maxDetailBuildsPerFrame = 1,
        });

        /// <summary>The Proto values tuned live in Planet and Moon Studio. Saved automatically (editor only) and loaded
        /// over the code defaults whenever the Proto settings are first read (edit mode and Play Mode).</summary>
        [Serializable]
        public sealed class LiveValues
        {
            public GeologicalMaterialSettings geo = new GeologicalMaterialSettings();
            /// <summary>Phase A terrain types. Missing from older saved files: JsonUtility keeps these code defaults (off).</summary>
            public PlanetTerrainTypeSettings terrain = new PlanetTerrainTypeSettings();
            public float cloudOpacity = 0.32f, surfaceFogStrength = 0.5f, surfaceFogBaseDensity = 0.0008f, surfaceFogHeightMeters = 220f;
        }

        public const string LiveSettingsPath = "ProjectSettings/XenoarchProtoLiveSettings.json";
        static LiveValues _codeDefaults;

        static LiveValues Capture(PlanetCreatorSettings s) => new LiveValues
        {
            geo = (s.geologicalMaterial ?? new GeologicalMaterialSettings()).Clone(),
            terrain = (s.terrainTypes ?? new PlanetTerrainTypeSettings()).Clone(),
            cloudOpacity = s.cloudOpacity, surfaceFogStrength = s.surfaceFogStrength,
            surfaceFogBaseDensity = s.surfaceFogBaseDensity, surfaceFogHeightMeters = s.surfaceFogHeightMeters,
        };

        static void Apply(PlanetCreatorSettings s, LiveValues v)
        {
            if (v == null) return;
            if (v.geo != null) s.geologicalMaterial = v.geo.Clone();
            if (v.terrain != null) s.terrainTypes = v.terrain.Clone();
            s.cloudOpacity = Mathf.Clamp01(v.cloudOpacity);
            s.surfaceFogStrength = Mathf.Clamp01(v.surfaceFogStrength);
            s.surfaceFogBaseDensity = Mathf.Clamp(v.surfaceFogBaseDensity, 0f, 0.004f);
            s.surfaceFogHeightMeters = Mathf.Clamp(v.surfaceFogHeightMeters, 20f, 1000f);
        }

        static PlanetCreatorSettings ApplySavedLive(PlanetCreatorSettings s)
        {
            _codeDefaults = Capture(s);
#if UNITY_EDITOR
            try
            {
                if (File.Exists(LiveSettingsPath)) Apply(s, JsonUtility.FromJson<LiveValues>(File.ReadAllText(LiveSettingsPath)));
            }
            catch (Exception e) { Debug.LogWarning("[Proto] Saved live values could not be loaded; using code defaults: " + e.Message); }
#endif
            return s;
        }

        /// <summary>Editor only: writes the current live values so they persist past Play Mode and become the next session's defaults.</summary>
        public static bool SaveLive()
        {
#if UNITY_EDITOR
            try
            {
                string tmp = LiveSettingsPath + ".tmp";
                File.WriteAllText(tmp, JsonUtility.ToJson(Capture(Settings), true));
                if (File.Exists(LiveSettingsPath)) File.Delete(LiveSettingsPath);
                File.Move(tmp, LiveSettingsPath);
                return true;
            }
            catch (Exception e) { Debug.LogWarning("[Proto] Could not save live values: " + e.Message); return false; }
#else
            return false;
#endif
        }

        /// <summary>Editor only: restores the code defaults live and removes the saved file.</summary>
        public static void ResetLive()
        {
            Apply(Settings, _codeDefaults);
#if UNITY_EDITOR
            try { if (File.Exists(LiveSettingsPath)) File.Delete(LiveSettingsPath); } catch (Exception) { }
#endif
        }

        public static StarSystemDefinition CreateSystem()
        {
            var system = ScriptableObject.CreateInstance<StarSystemDefinition>();
            system.hideFlags = HideFlags.DontSave;
            system.SetIdForTooling(SystemId);
            system.name = SystemId;
            system.displayName = SystemDisplayName;
            system.stellarClass = "G2V";
            system.seed = Seed;
            system.knownByDefault = true;
            system.navDestination = true;
            system.galacticPosition = new Vector3(2.13f, 0.3f, -1.2f);
            system.generatedBodies = new System.Collections.Generic.List<CelestialBodyDefinition>();

            var star = ScriptableObject.CreateInstance<CelestialBodyDefinition>();
            star.hideFlags = HideFlags.DontSave;
            star.SetIdForTooling(StarId);
            star.name = StarId;
            star.displayName = StarDisplayName;
            star.kind = CelestialKind.Star;
            star.seed = Seed;
            star.radiusKm = 696000f;
            star.mapColor = new Color(1f, 0.91f, 0.72f);

            var planet = ScriptableObject.CreateInstance<CelestialBodyDefinition>();
            planet.hideFlags = HideFlags.DontSave;
            planet.SetIdForTooling(BodyId);
            planet.name = BodyId;
            planet.displayName = DisplayName;
            planet.kind = CelestialKind.Planet;
            planet.seed = Seed;
            planet.orbitAU = 1.03f;
            planet.orbitPeriodDays = 381f;
            planet.radiusKm = Settings.radiusMeters / 1000f;
            planet.gravityG = 1f;
            planet.discoveredByDefault = true;
            planet.mapColor = new Color(0.18f, 0.43f, 0.67f);
            planet.description = "Seed 2130 procedural Earth-like prototype. Terrain, water distribution, biomes and future scatter are generated from its body settings.";
            system.generatedBodies.Add(star);
            system.generatedBodies.Add(planet);
            return system;
        }
    }
}
