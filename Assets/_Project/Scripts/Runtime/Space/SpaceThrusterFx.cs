using System.Collections.Generic;
using UnityEngine;
using DMI.Xenoarch.Ship;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Drives the 3P ship copy's thruster particles (Mark_1_StandMode: Particle_Afterburner_Big Center / Variant x4, inactive
    /// in the prefab) from the pilot's throttle and boost. Lives on the [Ship Exterior] wrapper, not inside the copy.
    /// Scales the authored emission rate, start speed, start size, lifetime (flame length) and stretched-billboard length.
    /// Idle = low flicker; reverse / no forward thrust = mains throttled down; boost = flare.
    /// Exhaust tint follows the drive: Ion = warm amber, Sublight = electric cyan, FTL = violet plasma.
    /// </summary>
    [DefaultExecutionOrder(160)]
    public sealed class SpaceThrusterFx : MonoBehaviour
    {
        struct Burner
        {
            public ParticleSystem ps;
            public ParticleSystemRenderer r;
            public float rate, rateDist, speed, size, life, length, velScale;
        }

        readonly List<Burner> _burners = new List<Burner>();
        readonly List<Light> _lights = new List<Light>();
        Material _tintMat;
        Color _driveColor = IonColor;
        bool _haveDriveColor;
        static Material s_fallback;
        SpaceFlightSettings.ThrusterFxSettings _cfg;
        float _level, _seed;
        float _sizeMul = 1f;
        bool _shuttle;
        float _shuttleSublight;

        static readonly Color IonColor = new Color(1f, 0.55f, 0.18f, 1f);
        static readonly Color SublightColor = new Color(0.25f, 0.85f, 1f, 1f);
        static readonly Color FtlColor = new Color(0.72f, 0.45f, 1f, 1f);
        const float ColorBlendSeconds = 0.45f;

        public int BurnerCount => _burners.Count;
        /// <summary>Current smoothed thruster level (0 = off, 1 = full thrust, before boost flare).</summary>
        public float Level => _level;

        /// <param name="nameContainsOverride">Nozzle name to look for instead of the settings' (the shuttle's "Afterburner" nozzles).</param>
        /// <param name="sizeMul">Extra flame size scale on top of the settings' (the shuttle's smaller nozzles).</param>
        public void Bind(GameObject shipCopy, SpaceFlightSettings.ThrusterFxSettings cfg, string nameContainsOverride = null, float sizeMul = 1f)
        {
            _cfg = cfg;
            _shuttle = !string.IsNullOrEmpty(nameContainsOverride);
            _sizeMul = sizeMul > 0.001f ? sizeMul : 1f;
            string key = string.IsNullOrEmpty(nameContainsOverride) && cfg != null ? cfg.nameContains : nameContainsOverride;
            _burners.Clear();
            _lights.Clear();
            if (_tintMat != null) { Object.Destroy(_tintMat); _tintMat = null; }
            _haveDriveColor = false;
            _seed = Random.value * 100f;
            if (shipCopy == null || cfg == null || !cfg.enabled || string.IsNullOrEmpty(key)) return;
            foreach (var t in shipCopy.GetComponentsInChildren<Transform>(true))
            {
                if (!t.name.Contains(key)) continue;
                if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);   // inactive in the prefab (copy only)
                foreach (var ps in t.GetComponentsInChildren<ParticleSystem>(true))
                {
                    if (!ps.gameObject.activeSelf) ps.gameObject.SetActive(true);
                    var main = ps.main; var em = ps.emission;
                    // The shuttle's authored orange colour-over-life would otherwise mask its drive tint.
                    if (_shuttle) { var colors = ps.colorOverLifetime; colors.enabled = false; }
                    var r = ps.GetComponent<ParticleSystemRenderer>();
                    if (r != null)
                    {
                        // Copy only: swap the vendor Lit/gradient material for a soft additive flame and cap on-screen size.
                        var mat = cfg.material != null ? cfg.material : FallbackMaterial();
                        if (mat != null)
                        {
                            if (_tintMat == null)
                            {
                                _tintMat = new Material(mat) { name = mat.name + " (drive tint)", hideFlags = HideFlags.HideAndDontSave };
                            }
                            r.sharedMaterial = _tintMat;
                        }
                        r.maxParticleSize = cfg.maxScreenSize;
                        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        r.receiveShadows = false;
                    }
                    foreach (var li in t.GetComponentsInChildren<Light>(true))
                    {
                        if (li == null || _lights.Contains(li)) continue;
                        li.shadows = LightShadows.None;   // exhaust glows must not eat atlas slices
                        _lights.Add(li);
                    }
                    _burners.Add(new Burner
                    {
                        ps = ps, r = r,
                        rate = em.rateOverTimeMultiplier, rateDist = em.rateOverDistanceMultiplier,
                        speed = main.startSpeedMultiplier, size = main.startSizeMultiplier, life = main.startLifetimeMultiplier,
                        length = r != null ? r.lengthScale : 1f, velScale = r != null ? r.velocityScale : 0f,
                    });
                    main.playOnAwake = true;
                }
            }
            _level = cfg.idleLevel;
            Apply(_level, 0f, _shuttle ? new Color(0.35f, 0.4f, 1f) : IonColor);
        }

        void LateUpdate()
        {
            if (_cfg == null || _burners.Count == 0) return;
            var d = SpaceFlightDirector.Instance;
            var p = d != null ? d.Pilot : null;
            if (p == null) return;
            var c = _cfg;
            float fwd = Mathf.Clamp01(p.Thrust.z), rev = Mathf.Clamp01(-p.Thrust.z);
            float idle = c.idleLevel * (1f + c.idleFlicker * (Mathf.PerlinNoise(Time.time * c.flickerSpeed, _seed) - 0.5f) * 2f);
            float target = fwd > 0.001f ? Mathf.Lerp(idle, 1f, fwd) : Mathf.Lerp(idle, c.reverseLevel, rev);
            if (!p.Controlling) target = Mathf.Min(target, idle);
            _level = c.response > 0f ? Mathf.Lerp(_level, target, 1f - Mathf.Exp(-Time.deltaTime / c.response)) : target;
            Color want = DriveColor(p, d);
            _shuttleSublight = _shuttle ? Mathf.Clamp01(Mathf.Max(p.SublightLevel, (p.SublightEngaged || p.CruiseLocked) ? 1f : 0f)) : 0f;
            if (_shuttle) want = Color.Lerp(new Color(0.35f, 0.4f, 1f), new Color(1f, 0.24f, 0.05f), _shuttleSublight);
            float blend = ColorBlendSeconds > 0.05f ? 1f - Mathf.Exp(-Time.deltaTime / ColorBlendSeconds) : 1f;
            _driveColor = _haveDriveColor ? Color.Lerp(_driveColor, want, blend) : want;
            _haveDriveColor = true;
            Apply(Mathf.Max(0f, _level), p.Boost, _driveColor);
        }

        static Color DriveColor(SpaceShipPilot p, SpaceFlightDirector d)
        {
            var seq = ShipFtlSequence.Active;
            bool ftl = (seq != null && seq.Running) || (d != null && (d.Drive == SpaceDrive.Ftl
                || d.Mode == SpaceFlightMode.FtlSpool || d.Mode == SpaceFlightMode.FtlJump));
            if (ftl) return FtlColor;
            float sub = 0f;
            if (p != null)
                sub = Mathf.Clamp01(Mathf.Max(p.SublightLevel, (p.SublightEngaged || p.CruiseLocked) ? 1f : 0f));
            if (sub > 0.001f) return Color.Lerp(IonColor, SublightColor, sub);
            return IonColor;
        }

        void Apply(float level, float boost, Color drive)
        {
            var c = _cfg;
            float flare = Mathf.Lerp(1f, c.boostFlare, boost);
            ApplyDriveTint(drive, c.brightness);
            float emit = level * c.emissionAtFull * Mathf.Lerp(1f, c.boostEmission, boost);
            float size = Mathf.Lerp(c.sizeAtIdle, 1f, Mathf.Clamp01(level)) * flare;
            float speed = Mathf.Lerp(c.speedAtIdle, 1f, Mathf.Clamp01(level)) * flare;
            float length = Mathf.Lerp(c.lengthAtIdle, 1f, Mathf.Clamp01(level)) * flare;
            float stretch = length;
            if (_shuttle)
            {
                // Ion lengths are measured against the former unboosted flame; sublight retains the old tuning.
                float ion = Mathf.Lerp(0.5f, 0.75f, Mathf.Clamp01(boost));
                length = Mathf.Lerp(Mathf.Lerp(c.lengthAtIdle, 1f, Mathf.Clamp01(level)) * ion, length, _shuttleSublight);
                speed = Mathf.Lerp(Mathf.Lerp(c.speedAtIdle, 1f, Mathf.Clamp01(level)), speed, _shuttleSublight);
            }
            foreach (var b in _burners)
            {
                if (b.ps == null) continue;
                var main = b.ps.main; var em = b.ps.emission;
                em.rateOverTimeMultiplier = b.rate * emit;
                em.rateOverDistanceMultiplier = b.rateDist * emit;
                main.startSpeedMultiplier = b.speed * speed;
                main.startSizeMultiplier = b.size * size * c.sizeScale * _sizeMul;
                main.startLifetimeMultiplier = b.life * length;
                if (b.r != null) b.r.maxParticleSize = c.maxScreenSize;
                if (b.r != null && b.r.renderMode == ParticleSystemRenderMode.Stretch) { b.r.lengthScale = b.length * stretch; b.r.velocityScale = b.velScale * stretch; }
                if (!b.ps.isPlaying) b.ps.Play(false);
            }
        }

        void ApplyDriveTint(Color drive, float brightness)
        {
            var tint = drive * brightness;
            tint.a = 1f;
            var start = new ParticleSystem.MinMaxGradient(tint);
            for (int i = 0; i < _burners.Count; i++)
            {
                if (_burners[i].ps == null) continue;
                var main = _burners[i].ps.main;
                main.startColor = start;
            }
            if (_tintMat != null)
            {
                _tintMat.SetColor("_BaseColor", tint);
                if (_tintMat.HasProperty("_Color")) _tintMat.SetColor("_Color", tint);
            }
            for (int i = 0; i < _lights.Count; i++)
            {
                if (_lights[i] == null) continue;
                _lights[i].color = drive;
            }
        }

        /// <summary>Soft additive flame material built at runtime when the settings have none (URP Particles/Unlit).</summary>
        internal static Material FallbackMaterial()
        {
            if (s_fallback != null) return s_fallback;
            var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (sh == null) return null;
            s_fallback = new Material(sh) { name = "Space Afterburner (runtime)", hideFlags = HideFlags.DontSave };
            SetupAdditive(s_fallback, SoftTexture(128));
            return s_fallback;
        }

        /// <summary>URP Particles/Unlit, transparent additive, no depth write.</summary>
        public static void SetupAdditive(Material m, Texture2D tex)
        {
            m.SetFloat("_Surface", 1f); m.SetFloat("_Blend", 2f);
            m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.One);
            m.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
            m.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
            m.SetFloat("_ZWrite", 0f); m.SetFloat("_Cull", 0f);
            m.SetFloat("_ColorMode", 0f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON"); m.DisableKeyword("_ALPHAMODULATE_ON"); m.DisableKeyword("_ALPHATEST_ON");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            if (tex != null) { m.SetTexture("_BaseMap", tex); m.mainTexture = tex; }
            m.SetColor("_BaseColor", new Color(1f, 0.75f, 0.5f, 1f));   // warm tint over the authored blue-white-orange colour-over-life
        }

        /// <summary>White round sprite with a hot core and a smooth fade to zero alpha at the edge.</summary>
        public static Texture2D SoftTexture(int size)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = "Space Afterburner Soft" };
            var px = new Color32[size * size];
            float h = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float r = Mathf.Sqrt((x - h) * (x - h) + (y - h) * (y - h)) / h;
                float a = Mathf.Clamp01(1f - r);
                a = a * a * (3f - 2f * a);            // smoothstep falloff
                a = Mathf.Pow(a, 1.6f);
                px[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
            }
            t.SetPixels32(px); t.Apply(true);
            return t;
        }
    }
}
