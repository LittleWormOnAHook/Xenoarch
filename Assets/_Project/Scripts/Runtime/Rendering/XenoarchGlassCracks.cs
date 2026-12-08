using System;
using UnityEngine;

namespace DMI.Xenoarch.Rendering
{
    /// <summary>Tunables for the self-healing impact cracks on the Plexstone Glass. Lives on <see cref="XenoarchGlassFX"/>.</summary>
    [Serializable]
    public sealed class GlassCrackSettings
    {
        public bool enabled = true;
        [Tooltip("Cracks that can be on the glass at once (shader supports 8). A new impact recycles the most-healed slot, then the oldest, when full.")]
        [Range(1, 8)] public int maxActive = 8;

        [Header("Impact rate (impacts per minute at full hazard and full speed)")]
        [Tooltip("Storm-class weather: wind, blowing dust, ashfall, hail-like rain; stronger on dense atmospheres.")]
        [Min(0f)] public float stormImpactsPerMinute = 18f;
        [Tooltip("Asteroid belt / belt field (BeltFieldDirector). Needs ship speed.")]
        [Min(0f)] public float beltImpactsPerMinute = 36f;
        [Tooltip("Ring debris (PlanetRingDebris). Needs ship speed.")]
        [Min(0f)] public float ringImpactsPerMinute = 24f;
        [Tooltip("Fast flight through a thick atmosphere.")]
        [Min(0f)] public float atmosphereFlightImpactsPerMinute = 8f;
        [Tooltip("Ship speed (m/s) at which belt / ring / atmosphere impacts reach their full rate.")]
        [Min(1f)] public float speedForFullRate = 180f;

        [Header("Spawn (wide ranges; existing ships pick these up as new fields)")]
        [Tooltip("Scales every hazard rate above. 4 = four times the per-minute numbers.")]
        [Range(0f, 10f)] public float impactRateScale = 4f;
        [Tooltip("Shortest time between automatic impacts (seconds).")]
        [Range(0f, 2f)] public float minInterval = 0.12f;
        [Tooltip("Chance a due automatic impact actually appears.")]
        [Range(0f, 1f)] public float spawnChance = 1f;
        [Tooltip("Minimum share of the full belt/ring/atmosphere rate at low speed. 0 = parked ships get none.")]
        [Range(0f, 1f)] public float minSpeedFactor = 0.4f;

        [Header("Crack look")]
        [Tooltip("Crack radius range in metres (scaled by impact strength).")]
        public Vector2 sizeMeters = new Vector2(0.55f, 2.0f);
        [Tooltip("Spider-web ring share per crack (min, max). 0 = radial arms only.")]
        public Vector2 webMix = new Vector2(0.15f, 0.55f);
        [Tooltip("How visible the cracks are from the cockpit (inner pane). The outer pane always shows them fully.")]
        [Range(0f, 1f)] public float innerVisibility = 0.9f;
        public Color crackColor = new Color(0.9f, 0.95f, 1f, 1f);
        [ColorUsage(false, true)] public Color shimmerColor = new Color(0.4f, 0.9f, 1f, 1f);
        [Tooltip("Width of the crack lines (metres).")]
        [Range(0.002f, 0.08f)] public float lineWidth = 0.014f;
        [Range(0f, 4f)] public float shimmerStrength = 1.5f;

        [Header("Star shape")]
        [Tooltip("Jagged rays per crack (clamped to 5-9).")]
        public Vector2Int rayCount = new Vector2Int(5, 9);

        [Header("Timing (seconds)")]
        [Min(0.02f)] public float growSeconds = 0.18f;
        [Tooltip("Pause after the crack has formed, before it starts to heal.")]
        [Min(0f)] public float healDelay = 4f;
        [Tooltip("Time the crack takes to heal completely (with the shimmer front).")]
        [Min(0.2f)] public float healDuration = 6f;

        [Header("Audio (empty slot = a simple generated clip)")]
        public AudioClip impactClip;
        public AudioClip healClip;
        [Range(0f, 1f)] public float impactVolume = 0.8f;
        [Range(0f, 1f)] public float healVolume = 0.35f;
        [Tooltip("0 = 2D (heard evenly in the cabin), 1 = fully positional at the impact point.")]
        [Range(0f, 1f)] public float spatialBlend = 0.45f;
        public Vector2 pitchRange = new Vector2(0.9f, 1.1f);
    }

    /// <summary>
    /// Runtime for the impact cracks: picks impact points on the outer pane's mesh (random, weighted toward the surfaces facing the
    /// direction of travel, or the closest point to a world position), animates grow -> hold -> heal, plays the sounds, and packs the
    /// per-pane shader arrays. Owned by <see cref="XenoarchGlassFX"/>.
    /// </summary>
    public sealed class GlassImpactCracks : IDisposable
    {
        static readonly int IdA = Shader.PropertyToID("_CrackA");
        static readonly int IdB = Shader.PropertyToID("_CrackB");
        static readonly int IdC = Shader.PropertyToID("_CrackC");
        static readonly int IdStrength = Shader.PropertyToID("_CrackStrength");
        static readonly int IdColor = Shader.PropertyToID("_CrackColor");
        static readonly int IdShimmerColor = Shader.PropertyToID("_CrackShimmerColor");
        static readonly int IdShimmer = Shader.PropertyToID("_CrackShimmer");
        static readonly int IdLineWidth = Shader.PropertyToID("_CrackLineWidth");

        struct Slot
        {
            public bool active;
            public Vector3 localPoint, localNormal;   // in the outer pane's space
            public float size, seed, web, arms, age, healDelay, healDur, strength;
            public bool healSounded;
        }

        const int Max = 8;
        readonly GlassCrackSettings _s;
        readonly Slot[] _slots = new Slot[Max];
        readonly Vector4[] _a = new Vector4[Max], _b = new Vector4[Max], _c = new Vector4[Max];

        Transform _outer;
        Vector3[] _verts; int[] _tris; float[] _cum; float _totalArea;
        bool _meshTried, _meshOk;
        Bounds _fallbackBounds;

        AudioSource _impactSrc, _healSrc;
        GameObject _audioGo;
        AudioClip _genImpact, _genHeal;

        public GlassImpactCracks(GlassCrackSettings s) { _s = s; }

        public int ActiveCount { get { int n = 0; for (int i = 0; i < Max; i++) if (_slots[i].active) n++; return n; } }

        // ------------------------------------------------------------------------------------------------ mesh
        void EnsureMesh(Renderer outer)
        {
            if (_outer != outer.transform) { _outer = outer.transform; _meshTried = false; _meshOk = false; }
            _fallbackBounds = outer.bounds;
            if (_meshTried) return;
            _meshTried = true;
            var mf = outer.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null || !mesh.isReadable) return;
            _verts = mesh.vertices; _tris = mesh.triangles;
            int nt = _tris.Length / 3;
            if (nt == 0) return;
            _cum = new float[nt]; _totalArea = 0f;
            for (int i = 0; i < nt; i++)
            {
                _totalArea += TriArea(_verts[_tris[i * 3]], _verts[_tris[i * 3 + 1]], _verts[_tris[i * 3 + 2]]);
                _cum[i] = _totalArea;
            }
            _meshOk = _totalArea > 1e-6f;
        }

        static float TriArea(Vector3 a, Vector3 b, Vector3 c) => Vector3.Cross(b - a, c - a).magnitude * 0.5f;

        int PickTriangle(float r)
        {
            int lo = 0, hi = _cum.Length - 1;
            float target = r * _totalArea;
            while (lo < hi) { int mid = (lo + hi) >> 1; if (_cum[mid] < target) lo = mid + 1; else hi = mid; }
            return lo;
        }

        void TriNormal(int t, out Vector3 n)
        {
            var a = _verts[_tris[t * 3]]; var b = _verts[_tris[t * 3 + 1]]; var c = _verts[_tris[t * 3 + 2]];
            n = Vector3.Cross(b - a, c - a).normalized;
        }

        // ------------------------------------------------------------------------------------------------ spawning
        /// <summary>Random impact on the pane, biased toward surfaces facing <paramref name="travelDirWorld"/> (the way the ship is going).</summary>
        public bool ImpactRandom(Renderer outer, float strength, Vector3 travelDirWorld)
        {
            if (!_s.enabled || outer == null) return false;
            EnsureMesh(outer);
            Vector3 p, n;
            if (_meshOk)
            {
                Vector3 travelLocal = _outer.InverseTransformDirection(travelDirWorld).normalized;
                float bestScore = -1f; int best = 0; Vector3 bestN = Vector3.up;
                int tries = Mathf.Max(8, Mathf.Min(16, _cum.Length));
                for (int k = 0; k < tries; k++)
                {
                    int t = PickTriangle(UnityEngine.Random.value);
                    TriNormal(t, out var tn);
                    float face = Mathf.Max(0f, Vector3.Dot(tn, travelLocal));
                    // strongly prefer the surfaces facing the way the ship is going (the windshield)
                    float score = (0.08f + face * face * face) * (0.5f + UnityEngine.Random.value);
                    if (score > bestScore) { bestScore = score; best = t; bestN = tn; }
                }
                float u = UnityEngine.Random.value, v = UnityEngine.Random.value;
                if (u + v > 1f) { u = 1f - u; v = 1f - v; }
                var a = _verts[_tris[best * 3]]; var b = _verts[_tris[best * 3 + 1]]; var c = _verts[_tris[best * 3 + 2]];
                p = a + (b - a) * u + (c - a) * v;
                n = bestN;
            }
            else
            {
                var bnd = _fallbackBounds;
                Vector3 dir = (travelDirWorld + UnityEngine.Random.insideUnitSphere * 0.7f).normalized;
                Vector3 wp = bnd.center + Vector3.Scale(dir, bnd.extents);
                p = _outer.InverseTransformPoint(wp);
                n = _outer.InverseTransformDirection(dir).normalized;
            }
            Spawn(p, n, strength);
            return true;
        }

        /// <summary>Impact at the glass point closest to a world position (collisions, scripted hits).</summary>
        public bool ImpactWorld(Renderer outer, Vector3 worldPoint, float strength)
        {
            if (!_s.enabled || outer == null) return false;
            EnsureMesh(outer);
            Vector3 lp = _outer.InverseTransformPoint(worldPoint);
            if (_meshOk)
            {
                float bestD = float.MaxValue; Vector3 bestP = lp; int bestT = 0;
                int nt = _tris.Length / 3;
                for (int t = 0; t < nt; t++)
                {
                    var q = ClosestOnTriangle(lp, _verts[_tris[t * 3]], _verts[_tris[t * 3 + 1]], _verts[_tris[t * 3 + 2]]);
                    float d = (q - lp).sqrMagnitude;
                    if (d < bestD) { bestD = d; bestP = q; bestT = t; }
                }
                TriNormal(bestT, out var n);
                Spawn(bestP, n, strength);
            }
            else
            {
                Vector3 c = _outer.InverseTransformPoint(_fallbackBounds.center);
                Spawn(lp, (lp - c).normalized, strength);
            }
            return true;
        }

        int PickSlot(int max)
        {
            int free = -1, best = -1, activeN = 0;
            float bestHeal = -1f, bestAge = -1f;
            for (int i = 0; i < Max; i++)
            {
                if (!_slots[i].active) { if (free < 0) free = i; continue; }
                activeN++;
                float heal = Heal01(_slots[i]);
                if (heal > bestHeal + 1e-4f || (Mathf.Abs(heal - bestHeal) <= 1e-4f && _slots[i].age > bestAge))
                { bestHeal = heal; bestAge = _slots[i].age; best = i; }
            }
            if (free >= 0 && activeN < max) return free;
            return best >= 0 ? best : (free >= 0 ? free : 0);
        }

        void Spawn(Vector3 localPoint, Vector3 localNormal, float strength)
        {
            strength = Mathf.Clamp(strength, 0.05f, 2f);
            int max = Mathf.Clamp(_s.maxActive, 1, Max);
            int idx = PickSlot(max);
            int lo = Mathf.Clamp(_s.rayCount.x, 5, 9);
            int hi = Mathf.Clamp(_s.rayCount.y, 5, 9);
            if (hi < lo) { int t = lo; lo = hi; hi = t; }
            var sl = new Slot
            {
                active = true,
                localPoint = localPoint,
                localNormal = localNormal,
                size = Mathf.Lerp(_s.sizeMeters.x, _s.sizeMeters.y, Mathf.Clamp01(strength * 0.6f + UnityEngine.Random.value * 0.4f)),
                seed = UnityEngine.Random.value,
                web = Mathf.Lerp(_s.webMix.x, _s.webMix.y, UnityEngine.Random.value),
                arms = UnityEngine.Random.Range(lo, hi + 1),
                age = 0f,
                healDelay = _s.healDelay * Mathf.Lerp(0.8f, 1.2f, UnityEngine.Random.value),
                healDur = _s.healDuration * Mathf.Lerp(0.85f, 1.15f, UnityEngine.Random.value),
                strength = strength,
                healSounded = false,
            };
            _slots[idx] = sl;
            if (_outer != null) PlayImpact(_outer.TransformPoint(localPoint), strength);
        }

        // ------------------------------------------------------------------------------------------------ update
        public void Tick(float dt)
        {
            for (int i = 0; i < Max; i++)
            {
                if (!_slots[i].active) continue;
                _slots[i].age += dt;
                float heal = Heal01(_slots[i]);
                if (heal > 0f && !_slots[i].healSounded)
                {
                    _slots[i].healSounded = true;
                    if (_outer != null) PlayHeal(_outer.TransformPoint(_slots[i].localPoint), _slots[i].strength);
                }
                if (heal >= 1f) _slots[i].active = false;
            }
        }

        float Heal01(in Slot s) => Mathf.Clamp01((s.age - _s.growSeconds - s.healDelay) / Mathf.Max(0.2f, s.healDur));

        /// <summary>Writes the crack arrays and colours for one pane into the property block.</summary>
        public void Fill(Renderer r, bool inner, MaterialPropertyBlock mpb)
        {
            Transform rt = r.transform;
            Vector3 scale = rt.lossyScale;
            for (int i = 0; i < Max; i++)
            {
                var sl = _slots[i];
                if (!sl.active || _outer == null) { _a[i] = Vector4.zero; _b[i] = new Vector4(0, 1, 0, 0); _c[i] = Vector4.zero; continue; }
                Vector3 world = _outer.TransformPoint(sl.localPoint);
                Vector3 lp = rt.InverseTransformPoint(world);
                Vector3 ln = rt.InverseTransformDirection(_outer.TransformDirection(sl.localNormal)).normalized;
                _a[i] = new Vector4(lp.x * Mathf.Abs(scale.x), lp.y * Mathf.Abs(scale.y), lp.z * Mathf.Abs(scale.z), sl.size);
                _b[i] = new Vector4(ln.x, ln.y, ln.z, sl.seed);
                float growth = Mathf.Clamp01(sl.age / Mathf.Max(0.02f, _s.growSeconds));
                _c[i] = new Vector4(Mathf.Max(growth, 0.002f), Heal01(sl), sl.web, sl.arms);
            }
            mpb.SetVectorArray(IdA, _a);
            mpb.SetVectorArray(IdB, _b);
            mpb.SetVectorArray(IdC, _c);
            mpb.SetFloat(IdStrength, inner ? _s.innerVisibility : 1f);
            mpb.SetColor(IdColor, _s.crackColor);
            mpb.SetColor(IdShimmerColor, _s.shimmerColor);
            mpb.SetFloat(IdShimmer, _s.shimmerStrength);
            mpb.SetFloat(IdLineWidth, _s.lineWidth);
        }

        // ------------------------------------------------------------------------------------------------ audio
        void EnsureAudio()
        {
            if (_audioGo != null) return;
            _audioGo = new GameObject("Plexstone Glass Audio") { hideFlags = HideFlags.HideAndDontSave };
            _impactSrc = _audioGo.AddComponent<AudioSource>();
            _healSrc = _audioGo.AddComponent<AudioSource>();
            foreach (var a in new[] { _impactSrc, _healSrc })
            {
                a.playOnAwake = false; a.loop = false;
                a.rolloffMode = AudioRolloffMode.Linear; a.minDistance = 4f; a.maxDistance = 80f;
            }
        }

        void PlayImpact(Vector3 world, float strength)
        {
            if (!Application.isPlaying || _s.impactVolume <= 0f) return;
            EnsureAudio();
            var clip = _s.impactClip != null ? _s.impactClip : (_genImpact != null ? _genImpact : (_genImpact = BuildCrackle()));
            _impactSrc.transform.position = world;
            _impactSrc.spatialBlend = _s.spatialBlend;
            _impactSrc.pitch = UnityEngine.Random.Range(_s.pitchRange.x, _s.pitchRange.y);
            _impactSrc.PlayOneShot(clip, _s.impactVolume * Mathf.Lerp(0.55f, 1f, Mathf.Clamp01(strength)));
        }

        void PlayHeal(Vector3 world, float strength)
        {
            if (!Application.isPlaying || _s.healVolume <= 0f) return;
            EnsureAudio();
            var clip = _s.healClip != null ? _s.healClip : (_genHeal != null ? _genHeal : (_genHeal = BuildHeal()));
            _healSrc.transform.position = world;
            _healSrc.spatialBlend = _s.spatialBlend;
            _healSrc.pitch = UnityEngine.Random.Range(_s.pitchRange.x, _s.pitchRange.y);
            _healSrc.PlayOneShot(clip, _s.healVolume * Mathf.Lerp(0.6f, 1f, Mathf.Clamp01(strength)));
        }

        /// <summary>Glass splinter: a sharp broadband crack followed by a decaying scatter of tiny ticks.</summary>
        static AudioClip BuildCrackle()
        {
            const int sr = 44100; int n = (int)(sr * 0.7f);
            var d = new float[n]; var rng = new System.Random(7919);
            float prev = 0f;
            for (int i = 0; i < 700 && i < n; i++)   // initial crack burst
            {
                float env = Mathf.Exp(-i / 140f);
                float nz = (float)(rng.NextDouble() * 2 - 1);
                d[i] += (nz - prev * 0.5f) * env * 0.9f; prev = nz;
            }
            float t = 0.02f;
            while (t < 0.68f)
            {
                int s0 = (int)(t * sr);
                float amp = Mathf.Exp(-t * 4.5f) * (0.25f + (float)rng.NextDouble() * 0.5f);
                int len = 40 + rng.Next(160);
                float pv = 0f;
                for (int k = 0; k < len && s0 + k < n; k++)
                {
                    float nz = (float)(rng.NextDouble() * 2 - 1);
                    d[s0 + k] += (nz - pv * 0.6f) * amp * Mathf.Exp(-k / (len * 0.25f)); pv = nz;
                }
                t += 0.004f + (float)rng.NextDouble() * (0.012f + t * 0.12f);
            }
            return Finish("PlexstoneGlass_Crackle", d, sr, 0.8f);
        }

        /// <summary>Soft healing chime: a few slow, shimmering sine partials with a gentle swell.</summary>
        static AudioClip BuildHeal()
        {
            const int sr = 44100; int n = (int)(sr * 2.2f);
            var d = new float[n];
            float[] freqs = { 523.25f, 659.25f, 783.99f, 1046.5f, 1318.5f };
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)sr;
                float swell = Mathf.Sin(Mathf.PI * Mathf.Clamp01(t / 2.2f)); swell *= swell;
                float v = 0f;
                for (int k = 0; k < freqs.Length; k++)
                {
                    float f = freqs[k] * (1f + 0.012f * Mathf.Sin(t * (3f + k) + k));
                    float on = Mathf.Clamp01((t - k * 0.18f) * 4f) * Mathf.Exp(-Mathf.Max(0f, t - k * 0.18f - 0.3f) * 1.3f);
                    v += Mathf.Sin(2f * Mathf.PI * f * t) * on * (0.5f / (1 + k * 0.5f));
                }
                d[i] = v * swell;
            }
            return Finish("PlexstoneGlass_Heal", d, sr, 0.5f);
        }

        static AudioClip Finish(string name, float[] d, int sr, float peak)
        {
            float m = 1e-5f; for (int i = 0; i < d.Length; i++) m = Mathf.Max(m, Mathf.Abs(d[i]));
            float g = peak / m; for (int i = 0; i < d.Length; i++) d[i] *= g;
            var clip = AudioClip.Create(name, d.Length, 1, sr, false);
            clip.SetData(d, 0);
            clip.hideFlags = HideFlags.HideAndDontSave;
            return clip;
        }

        static void DestroyObj(UnityEngine.Object o) { if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); }

        // ------------------------------------------------------------------------------------------------ geometry
        static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return a;
            Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
            Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
            float denom = 1f / (va + vb + vc);
            return a + ab * (vb * denom) + ac * (vc * denom);
        }

        public void Dispose()
        {
            for (int i = 0; i < Max; i++) _slots[i].active = false;
            if (_audioGo != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(_audioGo); else UnityEngine.Object.DestroyImmediate(_audioGo); _audioGo = null; }
            if (_genImpact != null) { DestroyObj(_genImpact); _genImpact = null; }
            if (_genHeal != null) { DestroyObj(_genHeal); _genHeal = null; }
        }
    }
}