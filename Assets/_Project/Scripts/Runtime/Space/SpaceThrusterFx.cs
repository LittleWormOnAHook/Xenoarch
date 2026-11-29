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
                main.startSizeMultiplier = b.size * size;
                main.startLifetimeMultiplier = b.life * length;
                if (b.r != null && b.r.renderMode == ParticleSystemRenderMode.Stretch) { b.r.lengthScale = b.length * length; b.r.velocityScale = b.velScale * length; }
                if (!b.ps.isPlaying) b.ps.Play(false);
            }
        }
    }
}
