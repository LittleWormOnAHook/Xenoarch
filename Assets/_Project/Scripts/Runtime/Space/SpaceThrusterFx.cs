using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Drives the 3P ship copy's thruster particles (Mark_1_StandMode: Particle_Afterburner_Big Center / Variant x4, inactive
    /// in the prefab) from the pilot's throttle and boost. Lives on the [Ship Exterior] wrapper, not inside the copy.
    /// Scales the authored emission rate, start speed, start size, lifetime (flame length) and stretched-billboard length.
    /// Idle = low flicker; reverse / no forward thrust = mains throttled down; boost = flare.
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
        readonly List<ParticleSystem.MinMaxGradient> _baseColors = new List<ParticleSystem.MinMaxGradient>();
        float _appliedBrightness = -1f;
        static Material s_fallback;
        SpaceFlightSettings.ThrusterFxSettings _cfg;
        float _level, _seed;

        public int BurnerCount => _burners.Count;
        /// <summary>Current smoothed thruster level (0 = off, 1 = full thrust, before boost flare).</summary>
        public float Level => _level;

        public void Bind(GameObject shipCopy, SpaceFlightSettings.ThrusterFxSettings cfg)
        {
            _cfg = cfg;
            _burners.Clear();
            _seed = Random.value * 100f;
            if (shipCopy == null || cfg == null || !cfg.enabled || string.IsNullOrEmpty(cfg.nameContains)) return;
            foreach (var t in shipCopy.GetComponentsInChildren<Transform>(true))
            {
                if (!t.name.Contains(cfg.nameContains)) continue;
                if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);   // inactive in the prefab (copy only)
                foreach (var ps in t.GetComponentsInChildren<ParticleSystem>(true))
                {
                    if (!ps.gameObject.activeSelf) ps.gameObject.SetActive(true);
                    var main = ps.main; var em = ps.emission;
                    var r = ps.GetComponent<ParticleSystemRenderer>();
                    if (r != null)
                    {
                        // Copy only: swap the vendor Lit/gradient material for a soft additive flame and cap on-screen size.
                        var mat = cfg.material != null ? cfg.material : FallbackMaterial();
                        if (mat != null) r.sharedMaterial = mat;
                        r.maxParticleSize = cfg.maxScreenSize;
                        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        r.receiveShadows = false;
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
            _baseColors.Clear();
            foreach (var b in _burners) _baseColors.Add(b.ps.main.startColor);
            _appliedBrightness = -1f;
            _level = cfg.idleLevel;
            Apply(_level, 0f);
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
            Apply(Mathf.Max(0f, _level), p.Boost);
        }

        void Apply(float level, float boost)
        {
            var c = _cfg;
            float flare = Mathf.Lerp(1f, c.boostFlare, boost);
            if (!Mathf.Approximately(_appliedBrightness, c.brightness)) ApplyBrightness(c.brightness);
            float emit = level * c.emissionAtFull * Mathf.Lerp(1f, c.boostEmission, boost);
            float size = Mathf.Lerp(c.sizeAtIdle, 1f, Mathf.Clamp01(level)) * flare;
            float speed = Mathf.Lerp(c.speedAtIdle, 1f, Mathf.Clamp01(level)) * flare;
            float length = Mathf.Lerp(c.lengthAtIdle, 1f, Mathf.Clamp01(level)) * flare;
            foreach (var b in _burners)
            {
                if (b.ps == null) continue;
                var main = b.ps.main; var em = b.ps.emission;
                em.rateOverTimeMultiplier = b.rate * emit;
                em.rateOverDistanceMultiplier = b.rateDist * emit;
                main.startSpeedMultiplier = b.speed * speed;
                main.startSizeMultiplier = b.size * size * c.sizeScale;
                main.startLifetimeMultiplier = b.life * length;
                if (b.r != null) b.r.maxParticleSize = c.maxScreenSize;
                if (b.r != null && b.r.renderMode == ParticleSystemRenderMode.Stretch) { b.r.lengthScale = b.length * length; b.r.velocityScale = b.velScale * length; }
                if (!b.ps.isPlaying) b.ps.Play(false);
            }
        }

        // Brightness scales the authored start colour (cached once in Bind, never compounded).
        void ApplyBrightness(float k)
        {
            _appliedBrightness = k;
            for (int i = 0; i < _burners.Count && i < _baseColors.Count; i++)
            {
                if (_burners[i].ps == null) continue;
                var g = _baseColors[i];
                var main = _burners[i].ps.main;
                if (g.mode == ParticleSystemGradientMode.Color) main.startColor = new ParticleSystem.MinMaxGradient(g.color * k);
                else if (g.mode == ParticleSystemGradientMode.TwoColors) main.startColor = new ParticleSystem.MinMaxGradient(g.colorMin * k, g.colorMax * k);
                else main.startColor = g;   // gradients: leave as authored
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
