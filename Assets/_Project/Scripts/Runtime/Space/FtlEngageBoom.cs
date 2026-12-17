using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Original, fully procedural "engage" boom for the 3 s piloted FTL hold (no audio assets). A deep sub-bass sweep (about 68 to 28 Hz) with a
    /// soft low-passed noise burst and thump, run through a Freeverb-style comb / all-pass reverb baked into a stereo AudioClip, so the boom
    /// rings out for about 3 s. Played 2D (always audible) through the normal AudioListener volume. Built once and cached; SpaceFtlPilotJump
    /// warms it when the hold starts so there is no hitch at the moment it plays.
    /// </summary>
    public static class FtlEngageBoom
    {
        static AudioClip _clip;
        public static float LastPlayedAt = -999f;

        /// <summary>True for a few seconds after the engage boom played; ShipFtlSequence then skips its own delayed jump boom so there is one boom per jump.</summary>
        public static bool RecentlyPlayed => Time.unscaledTime - LastPlayedAt < 8f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _clip = null; LastPlayedAt = -999f; }

        public static void Warm() { if (_clip == null) _clip = Synth(); }

        public static void Play(float volume)
        {
            if (_clip == null) _clip = Synth();
            var go = new GameObject("[FTL Engage Boom]");
            Object.DontDestroyOnLoad(go);
            var src = go.AddComponent<AudioSource>();
            src.clip = _clip;
            src.loop = false;
            src.spatialBlend = 0f;           // 2D: always audible
            src.volume = Mathf.Clamp01(volume);
            src.priority = 0;
            src.dopplerLevel = 0f;
            src.bypassReverbZones = true;
            src.ignoreListenerPause = true;
            src.Play();
            Object.Destroy(go, _clip.length + 0.5f);
            LastPlayedAt = Time.unscaledTime;
        }

        static AudioClip Synth()
        {
            const int rate = 44100;
            const float seconds = 5.2f;
            int n = Mathf.RoundToInt(rate * seconds);
            int nDry = Mathf.RoundToInt(rate * 2.6f);
            var dry = new float[n];

            double phase = 0.0;
            float lp = 0f;
            uint seed = 0x9E3779B9u;
            for (int i = 0; i < nDry; i++)
            {
                float t = i / (float)rate;
                float f = 28f + 40f * Mathf.Exp(-t * 2.6f);                       // 68 Hz down to 28 Hz
                phase += 2.0 * System.Math.PI * f / rate;
                float atk = Mathf.Clamp01(t / 0.006f);
                float env = atk * Mathf.Exp(-t * 1.35f);
                float body = (float)System.Math.Sin(phase) + 0.35f * (float)System.Math.Sin(phase * 2.0 + 0.3) * Mathf.Exp(-t * 3f);
                seed = seed * 1664525u + 1013904223u;
                float white = ((seed >> 8) / 8388607.5f) - 1f;
                lp += (white - lp) * 0.06f;                                       // dark noise (rumble / air)
                float noise = lp * 2.2f * Mathf.Exp(-t * 7f);
                float thump = Mathf.Sin(2f * Mathf.PI * 95f * t) * Mathf.Exp(-t * 30f) * 0.5f;
                float s = body * env * 0.9f + noise + thump;
                dry[i] = (float)System.Math.Tanh(s * 1.6f) * 0.8f;
            }

            var left = Reverb(dry, 0);
            var right = Reverb(dry, 23);
            var data = new float[n * 2];
            float peak = 0.0001f;
            for (int i = 0; i < n; i++)
            {
                float l = dry[i] * 0.8f + left[i] * 1.1f;
                float r = dry[i] * 0.8f + right[i] * 1.1f;
                l = (float)System.Math.Tanh(l * 1.2f); r = (float)System.Math.Tanh(r * 1.2f);
                data[2 * i] = l; data[2 * i + 1] = r;
                peak = Mathf.Max(peak, Mathf.Max(Mathf.Abs(l), Mathf.Abs(r)));
            }
            float norm = 0.95f / peak;
            int fade = Mathf.RoundToInt(rate * 0.7f);
            for (int i = 0; i < n; i++)
            {
                float g = norm;
                if (i > n - fade) g *= 0.5f + 0.5f * Mathf.Cos(Mathf.PI * (i - (n - fade)) / fade);
                data[2 * i] *= g; data[2 * i + 1] *= g;
            }
            var clip = AudioClip.Create("FTL Engage Boom", n, 2, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        // Freeverb tunings (44.1 kHz): 8 damped feedback combs in parallel, then 4 all-passes in series. spread offsets the right channel.
        static readonly int[] CombTunings = { 1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617 };
        static readonly int[] AllpassTunings = { 556, 441, 341, 225 };

        static float[] Reverb(float[] input, int spread)
        {
            int n = input.Length;
            var outp = new float[n];
            const float feedback = 0.90f, damp = 0.30f, inGain = 0.06f;
            for (int c = 0; c < CombTunings.Length; c++)
            {
                int len = CombTunings[c] + spread;
                var buf = new float[len];
                int idx = 0;
                float store = 0f;
                for (int i = 0; i < n; i++)
                {
                    float y = buf[idx];
                    store = y * (1f - damp) + store * damp;
                    buf[idx] = input[i] * inGain + store * feedback;
                    if (++idx >= len) idx = 0;
                    outp[i] += y;
                }
            }
            for (int a = 0; a < AllpassTunings.Length; a++)
            {
                int len = AllpassTunings[a] + spread;
                var buf = new float[len];
                int idx = 0;
                for (int i = 0; i < n; i++)
                {
                    float bufout = buf[idx];
                    float x = outp[i];
                    outp[i] = -x + bufout;
                    buf[idx] = x + bufout * 0.5f;
                    if (++idx >= len) idx = 0;
                }
            }
            return outp;
        }
    }
}
