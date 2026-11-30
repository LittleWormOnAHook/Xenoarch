using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Licensed Pro Sound Collection clips for the piloted FTL hold, assigned at Play by the Editor hook.
    /// If a clip is missing, a short procedural stand-in is synthesized (pitch-warped layers).
    /// </summary>
    public static class FtlPilotSfx
    {
        public static AudioClip WindupWhoosh;
        public static AudioClip WindupHum;
        public static AudioClip Boom;
        public static AudioClip WarpBlip;

        public static AudioClip BoomOrSynth() => Boom != null ? Boom : (_boomSynth ??= SynthBoom());
        public static AudioClip WhooshOrSynth() => WindupWhoosh != null ? WindupWhoosh : (_whooshSynth ??= SynthWhoosh());
        public static AudioClip HumOrSynth() => WindupHum != null ? WindupHum : (_humSynth ??= SynthHum());

        static AudioClip _boomSynth, _whooshSynth, _humSynth;

        static AudioClip SynthBoom()
        {
            const int rate = 44100;
            int n = Mathf.RoundToInt(rate * 1.35f);
            var d = new float[n];
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)rate;
                float env = Mathf.Exp(-t * 2.8f) * (1f - t / 1.35f);
                float warp = Mathf.Lerp(90f, 28f, Mathf.Clamp01(t / 0.45f));
                float sub = Mathf.Sin(2f * Mathf.PI * (38f + t * 12f) * t);
                float body = Mathf.Sin(2f * Mathf.PI * warp * t);
                float noise = (Hash(i) * 2f - 1f) * Mathf.Exp(-t * 8f) * 0.35f;
                d[i] = Mathf.Clamp(env * (0.7f * body + 0.55f * sub + noise), -1f, 1f);
            }
            var c = AudioClip.Create("FTL Boom Synth", n, 1, rate, false);
            c.SetData(d, 0);
            return c;
        }

        static AudioClip SynthWhoosh()
        {
            const int rate = 44100;
            int n = rate * 3;
            var d = new float[n];
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)rate;
                float k = t / 3f;
                float env = Mathf.SmoothStep(0f, 1f, k);
                float f = Mathf.Lerp(80f, 420f, k * k);
                float tone = Mathf.Sin(2f * Mathf.PI * f * t);
                float air = (Hash(i + 17) * 2f - 1f) * env * 0.2f;
                d[i] = Mathf.Clamp((tone * 0.35f + air) * env, -1f, 1f);
            }
            var c = AudioClip.Create("FTL Windup Synth", n, 1, rate, false);
            c.SetData(d, 0);
            return c;
        }

        static AudioClip SynthHum()
        {
            const int rate = 44100;
            int n = rate * 2;
            var d = new float[n];
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)rate;
                float a = 0.35f * Mathf.Sin(2f * Mathf.PI * 55f * t);
                float b = 0.2f * Mathf.Sin(2f * Mathf.PI * 110f * t + 0.4f);
                float cyc = 0.12f * Mathf.Sin(2f * Mathf.PI * 0.5f * t);
                d[i] = Mathf.Clamp((a + b) * (0.85f + cyc), -1f, 1f);
            }
            var c = AudioClip.Create("FTL Hum Synth", n, 1, rate, false);
            c.SetData(d, 0);
            return c;
        }

        static float Hash(int i)
        {
            uint x = (uint)(i * 16777619) ^ 2166136261u;
            x ^= x >> 13; x *= 1274126177u; x ^= x >> 16;
            return (x & 0xFFFFFF) / 16777215f;
        }
    }
}
