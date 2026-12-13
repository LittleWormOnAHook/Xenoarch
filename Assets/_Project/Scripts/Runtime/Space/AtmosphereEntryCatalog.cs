using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Per-planet atmosphere-entry look, keyed off <see cref="DMI.Xenoarch.Galaxy.EnvironmentProfile.atmosphere"/>.
    /// Airless or near-airless bodies stay at a thin dust/haze; thicker atmospheres get a brighter or tinted veil.
    /// Tony's Moon is always the thin airless look (do not thicken until it has been seen in Play).
    /// </summary>
    public struct AtmosphereEntryLook
    {
        public Color veilColor;
        public float veilAlpha;
        public Color vignetteColor;
        public float vignetteIntensity;
        public float shakeScale;
        public string label;
    }

    public static class AtmosphereEntryCatalog
    {
        static readonly System.Collections.Generic.Dictionary<string, Material> _shells = new System.Collections.Generic.Dictionary<string, Material>();

        /// <summary>Subtle art-directed haze colour; this is visual and does not imply a breathable atmosphere.</summary>
        public static Color VisualTint(DMI.Xenoarch.Galaxy.CelestialBodyDefinition body)
        {
            if (body == null) return new Color(0.55f, 0.64f, 0.75f);
            switch (body.Id)
            {
                case "body.sol.mars": return new Color(0.78f, 0.42f, 0.25f);
                case "body.sol.titan": return new Color(0.91f, 0.57f, 0.24f);
                case "body.sol.earth": return new Color(0.39f, 0.65f, 0.94f);
                case "body.sol.venus": return new Color(0.88f, 0.72f, 0.43f);
                case "body.sol.moon": return new Color(0.60f, 0.60f, 0.62f);
            }
            return Color.Lerp(new Color(0.55f, 0.61f, 0.68f), body.mapColor, 0.5f);
        }

        public static Material VisualShell(DMI.Xenoarch.Galaxy.CelestialBodyDefinition body, Material existing)
        {
            if (body == null || IsAirless(body)) return null;
            string key = body.Id ?? "";
            if (_shells.TryGetValue(key, out var cached) && cached != null) return cached;
            var shader = Shader.Find("Xenoarch/Space/PlanetAtmosphere");
            if (existing == null && shader == null) return null;
            // Use the shared URP shell so all bodies respond to the same scattering controls.
            var material = shader != null ? new Material(shader) : new Material(existing);
            material.name = "Planet atmosphere " + key + " (runtime)";
            material.hideFlags = HideFlags.HideAndDontSave;
            var tint = VisualTint(body);
            if (material.HasProperty("_Highatmospherecolor")) material.SetColor("_Highatmospherecolor", Color.Lerp(tint, Color.white, 0.25f));
            if (material.HasProperty("_Lowatmospherecolor")) material.SetColor("_Lowatmospherecolor", tint);
            if (material.HasProperty("_Inneratmosphere")) material.SetColor("_Inneratmosphere", tint);
            var look = ForBody(body);
            float density = look.label == "thin-co2" ? 0.22f : look.label == "dense-co2" ? 0.65f : look.label == "methane" ? 0.52f : 0.38f;
            if (material.HasProperty("_Outeratmopsheredensity")) material.SetFloat("_Outeratmopsheredensity", density);
            if (material.HasProperty("_Inneratmopsheredensity")) material.SetFloat("_Inneratmopsheredensity", density * 0.10f);
            float clouds = body.Id == "body.sol.venus" ? 0.85f : body.Id == "body.sol.titan" ? 0.6f :
                body.Id == "body.sol.earth" || body.Id == DMI.Xenoarch.Galaxy.ProtoB2130.BodyId ? 0.5f : 0f;
            if (material.HasProperty("_CloudDensity")) material.SetFloat("_CloudDensity", clouds);
            if (material.HasProperty("_CloudSeed")) material.SetFloat("_CloudSeed", (body.seed & 65535) * 0.01f);
            _shells[key] = material;
            return material;
        }
        /// <summary>Thin dust/haze used for Tony's Moon and other airless or near-airless bodies. First-pass, kept light.</summary>
        public static AtmosphereEntryLook AirlessLight => new AtmosphereEntryLook
        {
            veilColor = new Color(0.55f, 0.48f, 0.38f, 1f),
            veilAlpha = 0.82f,
            vignetteColor = new Color(0.72f, 0.48f, 0.28f, 1f),
            vignetteIntensity = 0.35f,
            shakeScale = 1f,
            label = "airless-light"
        };

        public static AtmosphereEntryLook Default => new AtmosphereEntryLook
        {
            veilColor = new Color(0.70f, 0.74f, 0.80f, 1f),
            veilAlpha = 0.90f,
            vignetteColor = new Color(0.35f, 0.42f, 0.55f, 1f),
            vignetteIntensity = 0.40f,
            shakeScale = 1f,
            label = "default"
        };

        public static AtmosphereEntryLook StandardN2O2 => new AtmosphereEntryLook
        {
            veilColor = new Color(0.55f, 0.70f, 0.92f, 1f),
            veilAlpha = 0.95f,
            vignetteColor = new Color(0.20f, 0.40f, 0.75f, 1f),
            vignetteIntensity = 0.42f,
            shakeScale = 1.1f,
            label = "n2-o2"
        };

        public static AtmosphereEntryLook ThinCo2 => new AtmosphereEntryLook
        {
            veilColor = new Color(0.82f, 0.62f, 0.42f, 1f),
            veilAlpha = 0.88f,
            vignetteColor = new Color(0.70f, 0.40f, 0.22f, 1f),
            vignetteIntensity = 0.38f,
            shakeScale = 1f,
            label = "thin-co2"
        };

        public static AtmosphereEntryLook DenseCo2 => new AtmosphereEntryLook
        {
            veilColor = new Color(0.90f, 0.78f, 0.40f, 1f),
            veilAlpha = 1.05f,
            vignetteColor = new Color(0.75f, 0.55f, 0.15f, 1f),
            vignetteIntensity = 0.50f,
            shakeScale = 1.2f,
            label = "dense-co2"
        };

        public static AtmosphereEntryLook Methane => new AtmosphereEntryLook
        {
            veilColor = new Color(0.85f, 0.60f, 0.28f, 1f),
            veilAlpha = 0.98f,
            vignetteColor = new Color(0.80f, 0.45f, 0.12f, 1f),
            vignetteIntensity = 0.45f,
            shakeScale = 1.1f,
            label = "methane"
        };

        public static AtmosphereEntryLook HydrogenHelium => new AtmosphereEntryLook
        {
            veilColor = new Color(0.85f, 0.92f, 1f, 1f),
            veilAlpha = 1.05f,
            vignetteColor = new Color(0.55f, 0.72f, 0.95f, 1f),
            vignetteIntensity = 0.40f,
            shakeScale = 1.15f,
            label = "h2-he"
        };

        /// <summary>Subtle bright/clear boundary flash when leaving an airless body back into space.</summary>
        public static AtmosphereEntryLook AirlessExit => new AtmosphereEntryLook
        {
            veilColor = new Color(0.92f, 0.90f, 0.86f, 1f),
            veilAlpha = 0.42f,
            vignetteColor = new Color(0.88f, 0.84f, 0.76f, 1f),
            vignetteIntensity = 0.16f,
            shakeScale = 0.28f,
            label = "airless-exit"
        };

        public static AtmosphereEntryLook ForBody(DMI.Xenoarch.Galaxy.CelestialBodyDefinition body)
        {
            if (body != null && DMI.Xenoarch.Galaxy.TonysMoonIds.IsBody(body))
                return AirlessLight;
            if (body != null && body.Id == "body.sol.mars") return ThinCo2;
            if (body != null && body.Id == "body.sol.titan") return Methane;
            if (body != null && body.Id == DMI.Xenoarch.Galaxy.ProtoB2130.BodyId) return StandardN2O2;
            return ForAtmosphere(body != null && body.environment != null ? body.environment.atmosphere : null);
        }

        /// <summary>True when the body has no atmosphere (or only a trace / vacuum). Entry/exit veils stay off.</summary>
        public static bool IsAirless(DMI.Xenoarch.Galaxy.CelestialBodyDefinition body)
        {
            if (body != null && DMI.Xenoarch.Galaxy.TonysMoonIds.IsBody(body)) return true;
            var look = ForBody(body);
            return look.label == AirlessLight.label || look.label == AirlessExit.label;
        }

        /// <summary>
        /// Altitude (metres above the surface) where a descending ship first enters a visible atmosphere.
        /// 0 = airless, never play the entry effect. Kept below the ~18 km sublight/FTL drop so the veil
        /// is not confused with drive drop-out.
        /// </summary>
        public static float AtmosphereCeilingMeters(DMI.Xenoarch.Galaxy.CelestialBodyDefinition body)
        {
            if (IsAirless(body)) return 0f;
            var look = ForBody(body);
            switch (look.label)
            {
                case "thin-co2": return 8000f;
                case "dense-co2": return 16000f;
                case "h2-he": return 16000f;
                case "methane": return 12000f;
                case "n2-o2": return 12000f;
                default: return 12000f;
            }
        }

        /// <summary>Exit-boundary look. Airless bodies stay a brief bright/clear cue; atmospheric worlds get a brighter cloud/flash of their entry colour.</summary>
        public static AtmosphereEntryLook ExitForBody(DMI.Xenoarch.Galaxy.CelestialBodyDefinition body)
        {
            var entry = ForBody(body);
            if (entry.label == AirlessLight.label || entry.label == AirlessExit.label)
                return AirlessExit;
            return new AtmosphereEntryLook
            {
                veilColor = Color.Lerp(entry.veilColor, Color.white, 0.55f),
                veilAlpha = Mathf.Min(1.2f, entry.veilAlpha * 1.15f),
                vignetteColor = Color.Lerp(entry.vignetteColor, Color.white, 0.4f),
                vignetteIntensity = entry.vignetteIntensity * 0.7f,
                shakeScale = entry.shakeScale * 0.45f,
                label = entry.label + "-exit"
            };
        }

        public static AtmosphereEntryLook ForAtmosphere(string atmosphere)
        {
            string a = atmosphere != null ? atmosphere.Trim() : "";
            if (a.Length == 0) return AirlessLight;
            string l = a.ToLowerInvariant();
            if (l.Contains("none") || l.Contains("vacuum") || l.Contains("trace") || l.Contains("tenuous"))
                return AirlessLight;
            if (l.Contains("ship") || l.Contains("station"))
                return Default;
            if (l.Contains("methane"))
                return Methane;
            if (l.Contains("sulfuric") || (l.Contains("dense") && l.Contains("co2")))
                return DenseCo2;
            if (l.Contains("h2") || l.Contains("helium") || ContainsHeGas(l))
                return HydrogenHelium;
            if (l.Contains("thin") || l.Contains("co2"))
                return ThinCo2;
            if (l.Contains("n2") || l.Contains("o2") || l.Contains("oxygen") || l.Contains("nitrogen"))
                return StandardN2O2;
            return Default;
        }

        static bool ContainsHeGas(string l)
        {
            if (l.Contains("helium")) return true;
            // "He" as a composition token, not the letters inside "the" / "when".
            if (l.Contains("/he") || l.StartsWith("he/") || l.Contains(" he ") || l == "he") return true;
            return false;
        }
    }
}
