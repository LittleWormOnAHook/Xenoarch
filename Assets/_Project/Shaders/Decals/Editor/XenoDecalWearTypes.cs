using System;
using System.Collections.Generic;
using UnityEngine;
using static Xenoarch.Shaders.Editor.WearMath;

namespace Xenoarch.Shaders.Editor
{
    public enum WearType
    {
        Scratches, RustSpots, ChippedPaint, ScorchBurn, GrimeStreaks, DentsImpacts, EdgeWear,   // surface wear
        PanelGlowLines, HazardStripes, StencilMarkings, RunningLights, HeatTint                  // emissive / marking / heat
    }

    public struct WearParams
    {
        public int n, seed;
        public float amount;     // density / coverage multiplier (1 = default)
        public bool extreme;     // push counts and sizes to the limit
    }

    /// <summary>Procedural generators for each wear type. Pure CPU, deterministic for a given seed.</summary>
    internal static class WearTypes
    {
        public static bool IsEmissive(WearType t) =>
            t == WearType.PanelGlowLines || t == WearType.HazardStripes || t == WearType.StencilMarkings || t == WearType.RunningLights;

        /// <summary>Default normal-map strength per type (height maps are authored in a small 0..1 range).</summary>
        public static float DefaultNormalStrength(WearType t)
        {
            switch (t)
            {
                case WearType.Scratches: return 2.2f;
                case WearType.RustSpots: return 1.6f;
                case WearType.ChippedPaint: return 2.4f;
                case WearType.ScorchBurn: return 1.4f;
                case WearType.GrimeStreaks: return 0.6f;
                case WearType.DentsImpacts: return 2.6f;
                case WearType.EdgeWear: return 1.8f;
                case WearType.PanelGlowLines: return 1.6f;
                case WearType.HazardStripes: return 1.0f;
                case WearType.StencilMarkings: return 1.2f;
                case WearType.RunningLights: return 2.0f;
                default: return 0.6f; // HeatTint
            }
        }

        public static WearMaps Build(WearType t, WearParams p)
        {
            switch (t)
            {
                case WearType.Scratches: return Scratches(p);
                case WearType.RustSpots: return Rust(p);
                case WearType.ChippedPaint: return Chipped(p);
                case WearType.ScorchBurn: return Scorch(p);
                case WearType.GrimeStreaks: return Grime(p);
                case WearType.DentsImpacts: return Dents(p);
                case WearType.EdgeWear: return EdgeWear(p);
                case WearType.PanelGlowLines: return PanelGlow(p);
                case WearType.HazardStripes: return Hazard(p);
                case WearType.StencilMarkings: return Stencil(p);
                case WearType.RunningLights: return Lights(p);
                default: return Heat(p);
            }
        }

        static System.Random Rng(WearParams p, int salt) => new System.Random(p.seed * 7919 + salt * 104729 + 13);
        static float Rf(System.Random r) => (float)r.NextDouble();
        static float Amt(WearParams p) => Mathf.Max(0.05f, p.amount) * (p.extreme ? 3f : 1f);

        // ------------------------------------------------------------------------------------------ scratches
        static WearMaps Scratches(WearParams p)
        {
            int n = p.n; float k = n / 1024f; var m = new WearMaps(n) { tileable = true };
            var rng = Rng(p, 1); float amt = Amt(p);
            m.FillColor(0.80f, 0.82f, 0.86f);
            float main = Rf(rng) * Mathf.PI, spread = p.extreme ? Mathf.PI * 0.5f : 0.45f;
            int count = Mathf.RoundToInt(150 * amt);
            // a few wide faint scuffs first, so fine scratches sit on top
            for (int i = 0; i < Mathf.RoundToInt(8 * amt); i++)
            {
                float ang = main + (Rf(rng) - 0.5f) * 0.6f, len = n * (0.2f + Rf(rng) * 0.5f), w = (10 + Rf(rng) * 22) * k;
                float x0 = Rf(rng) * n, y0 = Rf(rng) * n; float faint = 0.10f + Rf(rng) * 0.14f;
                Segment(n, true, x0, y0, x0 + Mathf.Cos(ang) * len, y0 + Mathf.Sin(ang) * len, w, (idx, d, t) =>
                {
                    float c = Sm(w, 0f, d) * Mathf.Sin(Mathf.PI * t);
                    m.a[idx] = Mathf.Max(m.a[idx], c * faint);
                    m.h[idx] -= c * 0.02f;
                });
            }
            int cell = Mathf.Max(1, n / 8);
            for (int i = 0; i < count; i++)
            {
                bool hair = Rf(rng) < 0.6f;
                float ang = Rf(rng) < 0.18f ? Rf(rng) * Mathf.PI : main + (Rf(rng) - 0.5f) * 2f * spread;
                float len = n * (0.04f + Mathf.Pow(Rf(rng), 2.2f) * 0.5f);
                float w = (hair ? 0.5f + Rf(rng) * 0.7f : 1.2f + Rf(rng) * 2.2f) * k;
                float depth = (hair ? 0.25f : 0.6f) * (0.5f + Rf(rng) * 0.5f);
                float bright = hair ? 0.45f + Rf(rng) * 0.4f : 0.75f + Rf(rng) * 0.25f;
                float x0 = Rf(rng) * n, y0 = Rf(rng) * n, x1 = x0 + Mathf.Cos(ang) * len, y1 = y0 + Mathf.Sin(ang) * len;
                Segment(n, true, x0, y0, x1, y1, w * 2.4f + 1f, (idx, d, t) =>
                {
                    float taper = Mathf.Pow(Mathf.Max(0f, Mathf.Sin(Mathf.PI * t)), 0.6f);
                    float core = Sm(w, w * 0.3f, d) * taper;
                    float ridge = Mathf.Max(0f, Sm(w * 2.4f, w, d) * taper - core);
                    int x = idx % n, y = idx / n;
                    float nz = 0.7f + 0.3f * PNoise(x / (float)n, y / (float)n, cell, cell, 5);
                    m.a[idx] = Mathf.Max(m.a[idx], core * bright * nz);
                    m.h[idx] += -core * depth + ridge * depth * 0.4f;
                });
            }
            return m;
        }

        // ------------------------------------------------------------------------------------------ rust
        static WearMaps Rust(WearParams p)
        {
            int n = p.n; var m = new WearMaps(n) { tileable = true };
            var rng = Rng(p, 2); float amt = Amt(p);
            var warp = NoiseMap(n, 10, 10, 4, p.seed + 11);
            var n2 = NoiseMap(n, 28, 28, 3, p.seed + 12);
            var cl = NoiseMap(n, 5, 5, 2, p.seed + 13);
            var field = new float[n * n];
            for (int i = 0; i < field.Length; i++) field[i] = -1f;
            int spots = Mathf.RoundToInt(34 * amt);
            for (int s = 0; s < spots; s++)
            {
                float cx = Rf(rng) * n, cy = Rf(rng) * n, r = n * (0.018f + Mathf.Pow(Rf(rng), 2f) * 0.085f) * (p.extreme ? 1.3f : 1f);
                int reach = (int)(r * 1.9f) + 2;
                for (int y = (int)cy - reach; y <= (int)cy + reach; y++)
                    for (int x = (int)cx - reach; x <= (int)cx + reach; x++)
                    {
                        float dx = x + 0.5f - cx, dy = y + 0.5f - cy, dd = Mathf.Sqrt(dx * dx + dy * dy) / r;
                        if (dd > 1.9f) continue;
                        int idx = Mod(y, n) * n + Mod(x, n);
                        float v = 1f - dd + (warp[idx] - 0.5f) * 0.95f;
                        if (v > field[idx]) field[idx] = v;
                    }
            }
            for (int i = 0; i < field.Length; i++)
            {
                float f = field[i];
                float alpha = Sm(0f, 0.16f, f);
                float freck = Mathf.Clamp01(Sm(0.80f, 0.86f, n2[i]) * Sm(0.35f, 0.7f, cl[i]) * (p.extreme ? 1.6f : 1f));
                alpha = Mathf.Max(alpha, freck * 0.85f);
                float core = Sm(0.22f, 0.75f, f);
                float cr = Lerp(0.82f, 0.56f, Sm(0f, 0.4f, f)), cg = Lerp(0.40f, 0.23f, Sm(0f, 0.4f, f)), cb = Lerp(0.10f, 0.06f, Sm(0f, 0.4f, f));
                float dk = Sm(0.45f, 0.9f, f) * (0.6f + 0.4f * n2[i]);
                cr = Lerp(cr, 0.20f, dk); cg = Lerp(cg, 0.07f, dk); cb = Lerp(cb, 0.03f, dk);
                float vary = 0.8f + 0.4f * n2[i];
                if (f < -0.5f) { cr = 0.6f; cg = 0.25f; cb = 0.07f; }
                m.Set(i, cr * vary, cg * vary, cb * vary);
                m.a[i] = alpha;
                float rim = Sm(0f, 0.12f, f) * (1f - Sm(0.12f, 0.3f, f)) * 0.25f;
                m.h[i] = -(core * 0.55f + n2[i] * 0.35f * alpha) + rim;
            }
            return m;
        }

        // ------------------------------------------------------------------------------------------ chipped paint
        static WearMaps Chipped(WearParams p)
        {
            int n = p.n; var m = new WearMaps(n) { tileable = true };
            var rng = Rng(p, 3); float amt = Amt(p);
            int K = p.extreme ? 56 : 28;
            var jx = new float[K * K]; var jy = new float[K * K]; var cr = new float[K * K]; var cr2 = new float[K * K];
            for (int i = 0; i < K * K; i++) { jx[i] = 0.15f + 0.7f * Rf(rng); jy[i] = 0.15f + 0.7f * Rf(rng); cr[i] = Rf(rng); cr2[i] = Rf(rng); }
            var warpU = NoiseMap(n, 6, 6, 3, p.seed + 21); var warpV = NoiseMap(n, 6, 6, 3, p.seed + 22);
            var cluster = NoiseMap(n, 4, 4, 3, p.seed + 23); var fleckN = NoiseMap(n, 96, 96, 2, p.seed + 24);
            float coverage = Mathf.Clamp(0.28f * amt, 0.02f, 1f);
            System.Threading.Tasks.Parallel.For(0, n, y =>
            {
                for (int x = 0; x < n; x++)
                {
                    int i = y * n + x;
                    float u = (x + 0.5f) / n + (warpU[i] - 0.5f) * 0.05f, v = (y + 0.5f) / n + (warpV[i] - 0.5f) * 0.05f;
                    float gx = u * K, gy = v * K; int cxi = Mathf.FloorToInt(gx), cyi = Mathf.FloorToInt(gy);
                    float f1 = 1e9f, f2 = 1e9f; int best = 0;
                    for (int oy = -1; oy <= 1; oy++)
                        for (int ox = -1; ox <= 1; ox++)
                        {
                            int ccx = cxi + ox, ccy = cyi + oy; int wx = Mod(ccx, K), wy = Mod(ccy, K); int ci = wy * K + wx;
                            float dx = gx - (ccx + jx[ci]), dy = gy - (ccy + jy[ci]); float d = Mathf.Sqrt(dx * dx + dy * dy);
                            if (d < f1) { f2 = f1; f1 = d; best = ci; } else if (d < f2) f2 = d;
                        }
                    float cover = Mathf.Clamp01(coverage * Sm(0.3f, 0.75f, cluster[i]) * 1.6f);
                    bool chip = cr[best] < cover;
                    float edgeD = f2 - f1;
                    float shape = chip ? Sm(0.02f, 0.10f, edgeD) : 0f;
                    float fleck = Sm(0.83f, 0.87f, fleckN[i]) * Sm(0.3f, 0.8f, cluster[i]);
                    m.a[i] = Mathf.Max(shape, fleck * 0.9f);
                    m.h[i] = -(shape * Sm(0.02f, 0.22f, edgeD)) - fleck * 0.4f;
                    float bev = shape * (1f - Sm(0.1f, 0.3f, edgeD));
                    bool rusty = cr2[best] < 0.3f;
                    float mr = rusty ? 0.38f : 0.34f, mg = rusty ? 0.22f : 0.35f, mb = rusty ? 0.12f : 0.37f;
                    m.Set(i, Lerp(mr, 0.66f, bev * 0.8f), Lerp(mg, 0.66f, bev * 0.8f), Lerp(mb, 0.68f, bev * 0.8f));
                }
            });
            return m;
        }

        // ------------------------------------------------------------------------------------------ scorch / carbon burn
        static WearMaps Scorch(WearParams p)
        {
            int n = p.n; var m = new WearMaps(n) { tileable = true };
            var rng = Rng(p, 4); float amt = Amt(p);
            var warp = NoiseMap(n, 8, 8, 4, p.seed + 31); var crack = NoiseMap(n, 22, 22, 4, p.seed + 32); var soot2 = NoiseMap(n, 40, 40, 3, p.seed + 33);
            int blasts = Mathf.Max(1, Mathf.RoundToInt(3 * amt));
            var bx = new float[blasts]; var by = new float[blasts]; var br = new float[blasts]; var bs = new float[blasts]; var bc = new float[blasts]; var be = new float[blasts];
            for (int i = 0; i < blasts; i++)
            {
                bx[i] = Rf(rng) * n; by[i] = Rf(rng) * n; br[i] = n * (0.14f + Rf(rng) * 0.16f) * (p.extreme ? 1.25f : 1f);
                float a = Rf(rng) * Mathf.PI; bs[i] = Mathf.Sin(a); bc[i] = Mathf.Cos(a); be[i] = 1f + Rf(rng) * 1.4f;
            }
            System.Threading.Tasks.Parallel.For(0, n, y =>
            {
                for (int x = 0; x < n; x++)
                {
                    int i = y * n + x; float field = -1f;
                    for (int b = 0; b < blasts; b++)
                    {
                        float dx = x + 0.5f - bx[b], dy = y + 0.5f - by[b];
                        dx -= n * Mathf.Round(dx / n); dy -= n * Mathf.Round(dy / n);
                        float lx = dx * bc[b] + dy * bs[b], ly = -dx * bs[b] + dy * bc[b];
                        float d = Mathf.Sqrt((lx / be[b]) * (lx / be[b]) + ly * ly) / br[b];
                        float v = 1f - d + (warp[i] - 0.5f) * 0.85f;
                        if (v > field) field = v;
                    }
                    float alpha = Mathf.Pow(Sm(0f, 0.85f, field), 1.3f) * 0.96f;
                    alpha = Mathf.Max(alpha, Sm(-0.25f, 0.1f, field) * 0.18f);
                    float core = Sm(0.5f, 0.95f, field);
                    float mix = Sm(0.1f, 0.5f, field);
                    float r = Lerp(0.22f, 0.07f, mix), g = Lerp(0.14f, 0.055f, mix), bl = Lerp(0.08f, 0.045f, mix);
                    r = Lerp(r, 0.015f, core); g = Lerp(g, 0.014f, core); bl = Lerp(bl, 0.013f, core);
                    float ring = Mathf.Exp(-Mathf.Pow((field - 0.08f) / 0.07f, 2f));
                    float ring2 = Mathf.Exp(-Mathf.Pow((field - 0.20f) / 0.06f, 2f));
                    r = Lerp(r, 0.16f, ring * 0.5f); g = Lerp(g, 0.20f, ring * 0.5f); bl = Lerp(bl, 0.38f, ring * 0.5f);
                    r = Lerp(r, 0.42f, ring2 * 0.3f); g = Lerp(g, 0.30f, ring2 * 0.3f); bl = Lerp(bl, 0.10f, ring2 * 0.3f);
                    m.Set(i, r, g, bl); m.a[i] = alpha;
                    float ridged = 1f - Mathf.Abs(2f * crack[i] - 1f);
                    m.h[i] = -Sm(0.9f, 0.96f, ridged) * core * 0.55f + soot2[i] * core * 0.18f;
                }
            });
            return m;
        }

        // ------------------------------------------------------------------------------------------ grime / streaks
        static WearMaps Grime(WearParams p)
        {
            int n = p.n; float k = n / 1024f; var m = new WearMaps(n) { tileable = true };
            var rng = Rng(p, 5); float amt = Amt(p);
            var streak = NoiseMap(n, 48, 3, 3, p.seed + 41); var cloud = NoiseMap(n, 4, 4, 3, p.seed + 42);
            var drip = new float[n * n];
            int drips = Mathf.RoundToInt(40 * amt);
            for (int i = 0; i < drips; i++)
            {
                float x0 = Rf(rng) * n, y0 = n * (0.4f + Rf(rng) * 0.6f), len = n * (0.15f + Rf(rng) * 0.55f), w = (1.2f + Rf(rng) * 2.8f) * k;
                Segment(n, true, x0, y0, x0 + (Rf(rng) - 0.5f) * 6f * k, y0 - len, w * 2f, (idx, d, t) =>
                {
                    float c = Sm(w, w * 0.2f, d) * Mathf.Pow(1f - t, 0.7f);
                    if (c > drip[idx]) drip[idx] = c;
                });
            }
            float gain = Mathf.Clamp(amt, 0.2f, 1.6f);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int i = y * n + x; float v = (y + 0.5f) / n;
                    float g = Sm(0.42f, 0.78f, streak[i] * (0.55f + 0.9f * cloud[i]));
                    float grad = 0.35f + 0.65f * Sm(0f, 0.9f, v);
                    float a = Mathf.Clamp01(Mathf.Max(g * 0.7f * grad, drip[i] * 0.9f) * gain);
                    m.a[i] = a;
                    float dust = Sm(0.6f, 0.1f, a);
                    m.Set(i, Lerp(0.045f, 0.20f, dust), Lerp(0.04f, 0.17f, dust), Lerp(0.035f, 0.12f, dust));
                    m.h[i] = a * 0.06f;
                }
            return m;
        }

        // ------------------------------------------------------------------------------------------ dents and impact marks
        static WearMaps Dents(WearParams p)
        {
            int n = p.n; var m = new WearMaps(n) { tileable = true };
            var rng = Rng(p, 6); float amt = Amt(p);
            var n1 = NoiseMap(n, 16, 16, 3, p.seed + 51);
            m.FillColor(0.4f, 0.4f, 0.42f);
            void Impact(float cx, float cy, float r, float depth, int rays, float phase)
            {
                int reach = (int)(r * 2.2f) + 2;
                for (int y = (int)cy - reach; y <= (int)cy + reach; y++)
                    for (int x = (int)cx - reach; x <= (int)cx + reach; x++)
                    {
                        float dx = x + 0.5f - cx, dy = y + 0.5f - cy, d = Mathf.Sqrt(dx * dx + dy * dy) / r;
                        if (d > 2.2f) continue;
                        int idx = Mod(y, n) * n + Mod(x, n);
                        float bowl = d < 1f ? (1f - d * d) : 0f; bowl *= bowl;
                        float rim = Mathf.Exp(-Mathf.Pow((d - 1.08f) / 0.2f, 2f));
                        float ang = Mathf.Atan2(dy, dx);
                        float rn = Noise1(ang / (2f * Mathf.PI) * rays + phase, rays, p.seed + 3);
                        float ray = Sm(0.72f, 0.95f, rn) * Sm(2.1f, 0.7f, d) * Sm(0.15f, 0.5f, d);
                        m.h[idx] += -bowl * depth + rim * depth * 0.35f - ray * depth * 0.22f;
                        float halo = Sm(2.0f, 0.9f, d) * 0.5f * (0.6f + 0.4f * n1[idx]);
                        float center = Sm(1.05f, 0.7f, d) * 0.92f;
                        float contrib = Mathf.Max(halo, center);
                        if (contrib > m.a[idx])
                        {
                            m.a[idx] = contrib; float t = Sm(1.2f, 0.55f, d);
                            m.Set(idx, Lerp(0.07f, 0.68f, t), Lerp(0.07f, 0.69f, t), Lerp(0.08f, 0.72f, t));
                        }
                    }
            }
            int big = Mathf.RoundToInt(6 * amt);
            for (int i = 0; i < big; i++)
                Impact(Rf(rng) * n, Rf(rng) * n, n * (0.018f + Rf(rng) * 0.057f) * (p.extreme ? 1.4f : 1f), 0.6f + Rf(rng) * 0.4f, 7 + rng.Next(8), Rf(rng) * 10f);
            int small = Mathf.RoundToInt(90 * amt);
            for (int i = 0; i < small; i++)
                Impact(Rf(rng) * n, Rf(rng) * n, n * (0.003f + Rf(rng) * 0.006f), 0.5f, 6, Rf(rng) * 10f);
            return m;
        }

        // ------------------------------------------------------------------------------------------ edge wear
        static WearMaps EdgeWear(WearParams p)
        {
            int n = p.n; var m = new WearMaps(n);
            float amt = Amt(p);
            var wob = NoiseMap(n, 24, 24, 4, p.seed + 61); var fl = NoiseMap(n, 64, 64, 3, p.seed + 62); var brush = NoiseMap(n, 128, 4, 3, p.seed + 63);
            float w = 0.055f * Mathf.Clamp(amt, 0.2f, 3f);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int i = y * n + x; float u = (x + 0.5f) / n, v = (y + 0.5f) / n;
                    float dist = Mathf.Min(Mathf.Min(u, 1f - u), Mathf.Min(v, 1f - v));
                    float m1 = 1f - Sm(0f, w * (0.25f + 1.5f * wob[i]), dist);
                    float fleck = Sm(0.70f, 0.76f, fl[i]) * (1f - Sm(0f, w * 3.5f, dist));
                    float mask = Mathf.Max(m1, fleck * 0.9f);
                    m.a[i] = mask;
                    float br = 0.82f + 0.3f * brush[i];
                    m.Set(i, 0.72f * br, 0.73f * br, 0.76f * br);
                    m.h[i] = -mask * 0.45f + Sm(0.3f, 0.6f, mask) * (1f - Sm(0.6f, 0.95f, mask)) * 0.12f;
                }
            return m;
        }

        // ------------------------------------------------------------------------------------------ panel glow lines
        struct Seg { public float x0, y0, x1, y1; }
        struct RectF { public float x, y, w, h; }

        static WearMaps PanelGlow(WearParams p)
        {
            int n = p.n; float k = n / 1024f; var m = new WearMaps(n) { hasEmission = true };
            var rng = Rng(p, 7); float amt = Amt(p);
            m.FillColor(0.03f, 0.035f, 0.04f);
            var rects = new List<RectF> { new RectF { x = 0, y = 0, w = 1, h = 1 } };
            var segs = new List<Seg>();
            int splits = Mathf.Max(4, Mathf.RoundToInt(14 * amt));
            for (int s = 0; s < splits; s++)
            {
                int bi = 0; float bv = -1;
                for (int i = 0; i < rects.Count; i++) { float v = rects[i].w * rects[i].h * (0.5f + Rf(rng) * 0.5f); if (v > bv) { bv = v; bi = i; } }
                var r = rects[bi];
                bool vert = r.w > r.h * Lerp(0.8f, 1.2f, Rf(rng));
                float pos = Lerp(0.3f, 0.7f, Rf(rng));
                if ((vert ? r.w : r.h) < 0.12f) continue;
                if (vert)
                {
                    float sx = r.x + r.w * pos;
                    segs.Add(new Seg { x0 = sx, y0 = r.y, x1 = sx, y1 = r.y + r.h });
                    rects[bi] = new RectF { x = r.x, y = r.y, w = r.w * pos, h = r.h };
                    rects.Add(new RectF { x = sx, y = r.y, w = r.w * (1f - pos), h = r.h });
                }
                else
                {
                    float sy = r.y + r.h * pos;
                    segs.Add(new Seg { x0 = r.x, y0 = sy, x1 = r.x + r.w, y1 = sy });
                    rects[bi] = new RectF { x = r.x, y = r.y, w = r.w, h = r.h * pos };
                    rects.Add(new RectF { x = r.x, y = sy, w = r.w, h = r.h * (1f - pos) });
                }
            }
            float wg = 1.1f * k;
            foreach (var s in segs)   // seams
                Segment(n, false, s.x0 * n, s.y0 * n, s.x1 * n, s.y1 * n, wg * 3f, (idx, d, t) =>
                {
                    float core = Sm(wg, wg * 0.3f, d), lip = Mathf.Max(0f, Sm(wg * 3f, wg, d) - core);
                    m.a[idx] = Mathf.Max(m.a[idx], core * 0.85f);
                    m.h[idx] += -core * 0.8f + lip * 0.25f;
                });
            float wgl = 2.0f * k;
            foreach (var s in segs)   // glowing runs
            {
                if (Rf(rng) > 0.55f + (p.extreme ? 0.4f : 0f)) continue;
                int parts = Rf(rng) < 0.25f ? 2 : 1;
                float t0 = Rf(rng) * 0.3f, t1 = 0.55f + Rf(rng) * 0.45f;
                for (int q = 0; q < parts; q++)
                {
                    float a0 = parts == 1 ? t0 : (q == 0 ? t0 : 0.55f + Rf(rng) * 0.1f), a1 = parts == 1 ? t1 : (q == 0 ? 0.45f : t1);
                    float x0 = Lerp(s.x0, s.x1, a0) * n, y0 = Lerp(s.y0, s.y1, a0) * n, x1 = Lerp(s.x0, s.x1, a1) * n, y1 = Lerp(s.y0, s.y1, a1) * n;
                    Segment(n, false, x0, y0, x1, y1, wgl * 4f, (idx, d, t) =>
                    {
                        float core = Sm(wgl, wgl * 0.2f, d), halo = Sm(wgl * 4f, 0f, d) * 0.5f;
                        m.e[idx] = Mathf.Max(m.e[idx], Mathf.Max(core, halo * 0.5f));
                        m.a[idx] = Mathf.Max(m.a[idx], Mathf.Max(core, halo * 0.35f));
                    });
                    foreach (var end in new[] { new Vector2(x0, y0), new Vector2(x1, y1) })
                    {
                        float rad = (4.5f + Rf(rng) * 2.5f) * k;
                        Segment(n, false, end.x, end.y, end.x, end.y, rad * 2f, (idx, d, t) =>
                        {
                            float ring = Sm(rad, rad * 0.8f, d), lens = Sm(rad * 0.55f, rad * 0.4f, d), halo = Sm(rad * 2f, 0f, d) * 0.4f;
                            m.a[idx] = Mathf.Max(m.a[idx], Mathf.Max(ring, halo * 0.5f));
                            m.e[idx] = Mathf.Max(m.e[idx], Mathf.Max(lens, halo));
                            m.h[idx] += ring * 0.15f;
                        });
                    }
                }
            }
            return m;
        }

        // ------------------------------------------------------------------------------------------ hazard stripes
        static WearMaps Hazard(WearParams p)
        {
            int n = p.n; var m = new WearMaps(n) { hasEmission = true };
            float amt = Amt(p);
            var big = NoiseMap(n, 16, 16, 5, p.seed + 71); var fine = NoiseMap(n, 80, 80, 2, p.seed + 72); var dirt = NoiseMap(n, 12, 12, 4, p.seed + 73);
            int stripes = p.extreme ? 28 : 10;
            float wear = Mathf.Clamp01(0.45f * amt);
            float margin = 0.045f, frameW = 0.03f, aa = 1.5f / n, aaS = aa * stripes * 1.4f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int i = y * n + x; float u = (x + 0.5f) / n, v = (y + 0.5f) / n;
                    float dist = Mathf.Min(Mathf.Min(u, 1f - u), Mathf.Min(v, 1f - v));
                    float fr = Sm(margin - aa, margin + aa, dist);
                    float frame = fr * (1f - Sm(margin + frameW - aa, margin + frameW + aa, dist));
                    float sf = ((u + v) * stripes) % 1f;
                    float yellow = Sm(0f, aaS, sf) * (1f - Sm(0.5f - aaS, 0.5f + aaS, sf));
                    yellow *= 1f - frame;
                    float loss = Sm(0.58f - 0.2f * wear, 0.72f - 0.2f * wear, big[i]);
                    loss = Mathf.Max(loss, Sm(0.8f, 0.85f, fine[i]) * wear);
                    loss *= wear > 0.001f ? 1f : 0f;
                    float alpha = fr * (1f - loss * 0.92f);
                    float dr = 0.82f + 0.2f * dirt[i];
                    m.Set(i, Lerp(0.02f, 0.93f, yellow) * dr, Lerp(0.02f, 0.70f, yellow) * dr, Lerp(0.022f, 0.04f, yellow) * dr);
                    m.a[i] = alpha;
                    m.e[i] = yellow * (1f - loss) * fr;
                    m.h[i] = alpha * 0.15f;
                }
            Blur3(m.h, n, false);
            return m;
        }

        // ------------------------------------------------------------------------------------------ stencil text / serials
        static readonly Dictionary<char, string[]> Font = BuildFont();
        static Dictionary<char, string[]> BuildFont()
        {
            var f = new Dictionary<char, string[]>();
            void G(char c, params string[] rows) { f[c] = rows; }
            G('A', ".###.", "#...#", "#...#", "#####", "#...#", "#...#", "#...#");
            G('B', "####.", "#...#", "#...#", "####.", "#...#", "#...#", "####.");
            G('C', ".###.", "#...#", "#....", "#....", "#....", "#...#", ".###.");
            G('D', "####.", "#...#", "#...#", "#...#", "#...#", "#...#", "####.");
            G('E', "#####", "#....", "#....", "####.", "#....", "#....", "#####");
            G('F', "#####", "#....", "#....", "####.", "#....", "#....", "#....");
            G('G', ".###.", "#...#", "#....", "#.###", "#...#", "#...#", ".###.");
            G('H', "#...#", "#...#", "#...#", "#####", "#...#", "#...#", "#...#");
            G('I', ".###.", "..#..", "..#..", "..#..", "..#..", "..#..", ".###.");
            G('J', "..###", "...#.", "...#.", "...#.", "...#.", "#..#.", ".##..");
            G('K', "#...#", "#..#.", "#.#..", "##...", "#.#..", "#..#.", "#...#");
            G('L', "#....", "#....", "#....", "#....", "#....", "#....", "#####");
            G('M', "#...#", "##.##", "#.#.#", "#.#.#", "#...#", "#...#", "#...#");
            G('N', "#...#", "##..#", "##..#", "#.#.#", "#..##", "#..##", "#...#");
            G('O', ".###.", "#...#", "#...#", "#...#", "#...#", "#...#", ".###.");
            G('P', "####.", "#...#", "#...#", "####.", "#....", "#....", "#....");
            G('Q', ".###.", "#...#", "#...#", "#...#", "#.#.#", "#..#.", ".##.#");
            G('R', "####.", "#...#", "#...#", "####.", "#.#..", "#..#.", "#...#");
            G('S', ".####", "#....", "#....", ".###.", "....#", "....#", "####.");
            G('T', "#####", "..#..", "..#..", "..#..", "..#..", "..#..", "..#..");
            G('U', "#...#", "#...#", "#...#", "#...#", "#...#", "#...#", ".###.");
            G('V', "#...#", "#...#", "#...#", "#...#", "#...#", ".#.#.", "..#..");
            G('W', "#...#", "#...#", "#...#", "#.#.#", "#.#.#", "##.##", "#...#");
            G('X', "#...#", "#...#", ".#.#.", "..#..", ".#.#.", "#...#", "#...#");
            G('Y', "#...#", "#...#", ".#.#.", "..#..", "..#..", "..#..", "..#..");
            G('Z', "#####", "....#", "...#.", "..#..", ".#...", "#....", "#####");
            G('0', ".###.", "#...#", "#..##", "#.#.#", "##..#", "#...#", ".###.");
            G('1', "..#..", ".##..", "..#..", "..#..", "..#..", "..#..", ".###.");
            G('2', ".###.", "#...#", "....#", "...#.", "..#..", ".#...", "#####");
            G('3', "####.", "....#", "....#", ".###.", "....#", "....#", "####.");
            G('4', "...#.", "..##.", ".#.#.", "#..#.", "#####", "...#.", "...#.");
            G('5', "#####", "#....", "####.", "....#", "....#", "#...#", ".###.");
            G('6', ".###.", "#....", "#....", "####.", "#...#", "#...#", ".###.");
            G('7', "#####", "....#", "...#.", "..#..", ".#...", ".#...", ".#...");
            G('8', ".###.", "#...#", "#...#", ".###.", "#...#", "#...#", ".###.");
            G('9', ".###.", "#...#", "#...#", ".####", "....#", "....#", ".###.");
            G('-', ".....", ".....", ".....", "#####", ".....", ".....", ".....");
            G('>', "#....", ".#...", "..#..", "...#.", "..#..", ".#...", "#....");
            G('.', ".....", ".....", ".....", ".....", ".....", ".##..", ".##..");
            G('/', "....#", "....#", "...#.", "..#..", ".#...", "#....", "#....");
            G(' ', ".....", ".....", ".....", ".....", ".....", ".....", ".....");
            return f;
        }

        static void FillRect(float[] mask, int n, float x, float y, float w, float h)
        {
            int ix0 = Mathf.Max(0, Mathf.FloorToInt(x)), ix1 = Mathf.Min(n - 1, Mathf.CeilToInt(x + w) - 1);
            int iy0 = Mathf.Max(0, Mathf.FloorToInt(y)), iy1 = Mathf.Min(n - 1, Mathf.CeilToInt(y + h) - 1);
            for (int py = iy0; py <= iy1; py++)
            {
                float oy = Mathf.Clamp01(Mathf.Min(py + 1f, y + h) - Mathf.Max(py, y));
                for (int px = ix0; px <= ix1; px++)
                {
                    float ox = Mathf.Clamp01(Mathf.Min(px + 1f, x + w) - Mathf.Max(px, x));
                    int i = py * n + px; mask[i] = Mathf.Max(mask[i], ox * oy);
                }
            }
        }

        // s = pixels per font pixel; cx = centre x; yTop = top edge (image y grows upward)
        static void DrawText(float[] mask, int n, string text, float cx, float yTop, float s)
        {
            float total = text.Length * 6f * s - s, x0 = cx - total * 0.5f;
            for (int i = 0; i < text.Length; i++)
            {
                if (!Font.TryGetValue(char.ToUpperInvariant(text[i]), out var g)) continue;
                for (int r = 0; r < 7; r++)
                    for (int c = 0; c < 5; c++)
                        if (g[r][c] == '#') FillRect(mask, n, x0 + (i * 6 + c) * s, yTop - (r + 1) * s, s, s);
            }
        }

        static readonly string[] Phrases =
        {
            "NO STEP", "CAUTION", "HIGH VOLTAGE", "FUEL", "HATCH 03", "EVA ONLY", "KEEP CLEAR", "COOLANT", "CONSTELLATION",
            "PRESSURE", "DOCKING", "LIFT HERE", "VENT", "BATTERY", "AIRLOCK"
        };

        static WearMaps Stencil(WearParams p)
        {
            int n = p.n; float k = n / 1024f; var m = new WearMaps(n) { hasEmission = true };
            var rng = Rng(p, 8); float amt = Amt(p);
            var mask = new float[n * n];
            string serial = "CNS-" + rng.Next(0, 10000).ToString("0000");
            string p1 = Phrases[rng.Next(Phrases.Length)], p2 = Phrases[rng.Next(Phrases.Length)];
            float Fit(string txt, float max) => Mathf.Min(max, n * 0.86f / (txt.Length * 6f));
            float s1 = Fit(serial, n * 0.05f), s2 = Fit(p1, n * 0.045f), s3 = Fit(p2, n * 0.035f), s4 = n * 0.03f;
            float y1 = n * 0.92f, y2 = n * 0.66f, y3 = n * 0.43f, y4 = n * 0.22f;
            DrawText(mask, n, serial, n * 0.5f, y1, s1);
            // box around the serial
            float bw = (serial.Length * 6f * s1) + s1 * 2.5f, bh = 7f * s1 + s1 * 2.5f, bx = n * 0.5f - bw * 0.5f, by = y1 - bh + s1 * 1.25f, bt = Mathf.Max(2f, s1 * 0.5f);
            FillRect(mask, n, bx, by, bw, bt); FillRect(mask, n, bx, by + bh - bt, bw, bt); FillRect(mask, n, bx, by, bt, bh); FillRect(mask, n, bx + bw - bt, by, bt, bh);
            DrawText(mask, n, p1, n * 0.5f, y2, s2);
            DrawText(mask, n, p2, n * 0.5f, y3, s3);
            DrawText(mask, n, ">> >> >> >>", n * 0.5f, y4, s4);
            // soften corners a little, then re-threshold so the paint edge is clean but slightly rounded
            Blur3(mask, n, false);
            for (int i = 0; i < mask.Length; i++) mask[i] = Sm(0.3f, 0.7f, mask[i]);

            var big = NoiseMap(n, 32, 32, 4, p.seed + 81); var dirt = NoiseMap(n, 10, 10, 4, p.seed + 82); var yellowN = NoiseMap(n, 6, 6, 3, p.seed + 83);
            var erase = new float[n * n];
            int scr = Mathf.RoundToInt(40 * amt);
            for (int i = 0; i < scr; i++)
            {
                float x0 = Rf(rng) * n, y0 = Rf(rng) * n, ang = Rf(rng) * Mathf.PI, len = n * (0.05f + Rf(rng) * 0.2f), w = (0.6f + Rf(rng) * 1.2f) * k;
                Segment(n, false, x0, y0, x0 + Mathf.Cos(ang) * len, y0 + Mathf.Sin(ang) * len, w * 1.5f, (idx, d, tt) => erase[idx] = Mathf.Max(erase[idx], Sm(w, w * 0.3f, d) * 0.85f));
            }
            float wear = Mathf.Clamp01(0.4f * amt);
            for (int i = 0; i < mask.Length; i++)
            {
                float loss = Sm(0.55f - 0.2f * wear, 0.75f - 0.2f * wear, big[i]) * wear;
                float a = mask[i] * (1f - loss * 0.9f) * (1f - erase[i]);
                m.a[i] = a;
                float dr = 0.85f + 0.2f * dirt[i], yel = yellowN[i] * 0.4f;
                m.Set(i, Lerp(0.86f, 0.75f, yel) * dr, Lerp(0.87f, 0.70f, yel) * dr, Lerp(0.83f, 0.50f, yel) * dr);
                m.e[i] = a; m.h[i] = a * 0.1f;
            }
            Blur3(m.h, n, false);
            return m;
        }

        // ------------------------------------------------------------------------------------------ running lights
        static WearMaps Lights(WearParams p)
        {
            int n = p.n; var m = new WearMaps(n) { hasEmission = true };
            int count = Mathf.Clamp(Mathf.RoundToInt(12 * Mathf.Clamp(p.amount, 0.5f, 2f) * (p.extreme ? 2f : 1f)), 4, 64);
            float margin = 0.04f, cellW = (1f - 2f * margin) / count;
            float lampHalf = Mathf.Min(cellW * n * 0.3f, n * 0.1f), bezelT = lampHalf * 0.28f, railHalf = lampHalf * 1.35f, rad = lampHalf * 0.45f;
            m.FillColor(0.06f, 0.065f, 0.07f);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int i = y * n + x; float u = (x + 0.5f) / n;
                    float lu = (u - margin) / cellW; int ci = Mathf.Clamp(Mathf.FloorToInt(lu), 0, count - 1);
                    float cxp = (margin + (ci + 0.5f) * cellW) * n, cyp = n * 0.5f;
                    float px = x + 0.5f - cxp, py = y + 0.5f - cyp;
                    float qx = Mathf.Abs(px) - lampHalf + rad, qy = Mathf.Abs(py) - lampHalf + rad;
                    float sdf = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) + Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f)) + Mathf.Min(Mathf.Max(qx, qy), 0f) - rad;
                    bool inRail = u > margin * 0.5f && u < 1f - margin * 0.5f && Mathf.Abs(py) < railHalf;
                    float rail = inRail ? Sm(railHalf, railHalf - 1.5f, Mathf.Abs(py)) : 0f;
                    float bezel = Sm(0.75f, -0.75f, sdf);
                    float lens = Sm(-bezelT + 0.75f, -bezelT - 0.75f, sdf);
                    float dome = Mathf.Clamp01(-sdf / lampHalf);
                    float a = Mathf.Max(rail * 0.95f, bezel);
                    m.a[i] = a;
                    float hl = Sm(-1.5f, 0f, sdf) * (1f - lens) * 0.5f;     // bright bezel lip
                    float cr = Lerp(0.06f, 0.14f, bezel), cg = Lerp(0.065f, 0.15f, bezel), cb = Lerp(0.07f, 0.16f, bezel);
                    cr = Lerp(cr, 0.30f, hl); cg = Lerp(cg, 0.31f, hl); cb = Lerp(cb, 0.33f, hl);
                    cr = Lerp(cr, 0.30f, lens); cg = Lerp(cg, 0.32f, lens); cb = Lerp(cb, 0.35f, lens);
                    m.Set(i, cr, cg, cb);
                    m.e[i] = lens * (0.55f + 0.45f * Sm(0f, 0.9f, dome * lampHalf / Mathf.Max(1f, lampHalf - bezelT)));
                    m.h[i] = rail * 0.1f + bezel * 0.35f + lens * (0.2f * dome - 0.15f);
                }
            Blur3(m.h, n, false);
            return m;
        }

        // ------------------------------------------------------------------------------------------ heat tint mask
        static WearMaps Heat(WearParams p)
        {
            int n = p.n; var m = new WearMaps(n);
            float amt = Mathf.Clamp(Amt(p), 0.2f, 3f);
            var streak = NoiseMap(n, 4, 96, 3, p.seed + 91); var cloud = NoiseMap(n, 6, 6, 4, p.seed + 92);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int i = y * n + x; float u = (x + 0.5f) / n, v = (y + 0.5f) / n;
                    float hw = (0.18f + 0.28f * u) * Mathf.Min(1.4f, 0.7f + 0.3f * amt);
                    float vEnv = Sm(hw, hw * 0.35f, Mathf.Abs(v - 0.5f));
                    float uEnv = Sm(0f, 0.35f, u);
                    float mm = vEnv * uEnv;
                    mm *= 0.55f + 0.8f * (cloud[i] - 0.5f) + 0.5f * (streak[i] - 0.5f);
                    float a = Mathf.Clamp01(mm * 1.1f * Mathf.Min(1.5f, amt));
                    m.a[i] = a;
                    float lum = 0.50f + 0.20f * streak[i] + 0.1f * cloud[i];
                    m.Set(i, lum, lum * 1.01f, lum * 1.05f);
                    m.h[i] = (streak[i] - 0.5f) * 0.12f * a;
                }
            return m;
        }
    }
}
