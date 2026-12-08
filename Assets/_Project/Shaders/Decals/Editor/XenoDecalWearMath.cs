using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Xenoarch.Shaders.Editor
{
    /// <summary>Float maps for one generated wear texture (all arrays are n*n, y = 0 at the bottom).</summary>
    internal sealed class WearMaps
    {
        public readonly int n;
        public readonly float[] a, h, r, g, b, e;   // alpha/mask, height, albedo rgb, emission mask
        public bool hasEmission, tileable;
        public WearMaps(int n)
        {
            this.n = n; int c = n * n;
            a = new float[c]; h = new float[c]; r = new float[c]; g = new float[c]; b = new float[c]; e = new float[c];
        }
        public void FillColor(float cr, float cg, float cb)
        {
            for (int i = 0; i < r.Length; i++) { r[i] = cr; g[i] = cg; b[i] = cb; }
        }
        public void Set(int i, float cr, float cg, float cb) { r[i] = cr; g[i] = cg; b[i] = cb; }
    }

    internal static class WearMath
    {
        public static float Sm(float e0, float e1, float x)
        {
            float d = e1 - e0;
            if (Mathf.Abs(d) < 1e-6f) return x < e0 ? 0f : 1f;
            float t = Mathf.Clamp01((x - e0) / d);
            return t * t * (3f - 2f * t);
        }
        public static float Lerp(float a, float b, float t) => a + (b - a) * t;
        public static int Mod(int x, int m) { int r = x % m; return r < 0 ? r + m : r; }

        public static float Hash(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / 16777215f;
            }
        }

        /// <summary>Periodic value noise with px x py lattice cells over [0,1) x [0,1).</summary>
        public static float PNoise(float u, float v, int px, int py, int seed)
        {
            float x = u * px, y = v * py;
            int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y);
            float fx = x - xi, fy = y - yi;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
            int x0 = Mod(xi, px), x1 = Mod(xi + 1, px), y0 = Mod(yi, py), y1 = Mod(yi + 1, py);
            float a = Hash(x0, y0, seed), b = Hash(x1, y0, seed), c = Hash(x0, y1, seed), d = Hash(x1, y1, seed);
            return Lerp(Lerp(a, b, fx), Lerp(c, d, fx), fy);
        }

        public static float Fbm(float u, float v, int px, int py, int oct, int seed)
        {
            float sum = 0, amp = 0.5f, norm = 0;
            for (int o = 0; o < oct; o++)
            {
                sum += amp * PNoise(u, v, px << o, py << o, seed + o * 31);
                norm += amp; amp *= 0.5f;
            }
            return sum / norm;
        }

        /// <summary>Periodic fbm map (px, py = base lattice cells). Anisotropic when px != py.</summary>
        public static float[] NoiseMap(int n, int px, int py, int oct, int seed)
        {
            var map = new float[n * n];
            Parallel.For(0, n, y =>
            {
                float v = (y + 0.5f) / n;
                for (int x = 0; x < n; x++) map[y * n + x] = Fbm((x + 0.5f) / n, v, px, py, oct, seed);
            });
            return map;
        }

        /// <summary>Periodic 1D value noise in [0,1] with 'period' lattice cells (t is in cells).</summary>
        public static float Noise1(float t, int period, int seed)
        {
            int i = Mathf.FloorToInt(t); float f = t - i; f = f * f * (3f - 2f * f);
            return Lerp(Hash(Mod(i, period), 7, seed), Hash(Mod(i + 1, period), 7, seed), f);
        }

        /// <summary>Visits every pixel within 'reach' of the segment (pixel coordinates). plot(index, distance, t along 0..1).</summary>
        public static void Segment(int n, bool wrap, float x0, float y0, float x1, float y1, float reach, Action<int, float, float> plot)
        {
            int ix0 = Mathf.FloorToInt(Mathf.Min(x0, x1) - reach), ix1 = Mathf.CeilToInt(Mathf.Max(x0, x1) + reach);
            int iy0 = Mathf.FloorToInt(Mathf.Min(y0, y1) - reach), iy1 = Mathf.CeilToInt(Mathf.Max(y0, y1) + reach);
            float dx = x1 - x0, dy = y1 - y0, len2 = dx * dx + dy * dy;
            for (int y = iy0; y <= iy1; y++)
            {
                if (!wrap && (y < 0 || y >= n)) continue;
                int yy = wrap ? Mod(y, n) : y;
                for (int x = ix0; x <= ix1; x++)
                {
                    if (!wrap && (x < 0 || x >= n)) continue;
                    int xx = wrap ? Mod(x, n) : x;
                    float px = x + 0.5f - x0, py = y + 0.5f - y0;
                    float t = len2 > 1e-6f ? Mathf.Clamp01((px * dx + py * dy) / len2) : 0f;
                    float cx = px - t * dx, cy = py - t * dy;
                    float d = Mathf.Sqrt(cx * cx + cy * cy);
                    if (d <= reach) plot(yy * n + xx, d, t);
                }
            }
        }

        public static void Blur3(float[] src, int n, bool wrap)
        {
            var tmp = new float[src.Length];
            for (int pass = 0; pass < 2; pass++)
            {
                var from = pass == 0 ? src : tmp; var to = pass == 0 ? tmp : src;
                Parallel.For(0, n, y =>
                {
                    for (int x = 0; x < n; x++)
                    {
                        float s = 0;
                        for (int k = -1; k <= 1; k++)
                        {
                            int xx = pass == 0 ? x + k : x, yy = pass == 0 ? y : y + k;
                            if (wrap) { xx = Mod(xx, n); yy = Mod(yy, n); } else { xx = Mathf.Clamp(xx, 0, n - 1); yy = Mathf.Clamp(yy, 0, n - 1); }
                            s += from[yy * n + xx];
                        }
                        to[y * n + x] = s / 3f;
                    }
                });
            }
        }


        /// <summary>Single 3x3 box blur for a non-square map (clamped edges).</summary>
        public static void BlurWH(float[] src, int w, int h)
        {
            var tmp = new float[src.Length];
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    float s = 0;
                    for (int k = -1; k <= 1; k++) s += src[y * w + Mathf.Clamp(x + k, 0, w - 1)];
                    tmp[y * w + x] = s / 3f;
                }
            });
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    float s = 0;
                    for (int k = -1; k <= 1; k++) s += tmp[Mathf.Clamp(y + k, 0, h - 1) * w + x];
                    src[y * w + x] = s / 3f;
                }
            });
        }

        /// <summary>Tangent-space normal map (Unity / OpenGL convention) from a height map. Slopes are normalised to a 1024px texture.</summary>
        public static Color32[] NormalFromHeight(float[] hgt, int w, int hh, float strength, bool wrap)
        {
            var px = new Color32[w * hh];
            float scale = strength * (w / 1024f);
            Parallel.For(0, hh, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    float hl = H(hgt, w, hh, x - 1, y, wrap), hr = H(hgt, w, hh, x + 1, y, wrap);
                    float hd = H(hgt, w, hh, x, y - 1, wrap), hu = H(hgt, w, hh, x, y + 1, wrap);
                    float nx = -(hr - hl) * 0.5f * scale * 8f, ny = -(hu - hd) * 0.5f * scale * 8f, nz = 1f;
                    float inv = 1f / Mathf.Sqrt(nx * nx + ny * ny + nz * nz);
                    px[y * w + x] = new Color32(B(nx * inv * 0.5f + 0.5f), B(ny * inv * 0.5f + 0.5f), B(nz * inv * 0.5f + 0.5f), 255);
                }
            });
            return px;
        }
        static float H(float[] a, int w, int h, int x, int y, bool wrap)
        {
            if (wrap) { x = Mod(x, w); y = Mod(y, h); } else { x = Mathf.Clamp(x, 0, w - 1); y = Mathf.Clamp(y, 0, h - 1); }
            return a[y * w + x];
        }
        public static byte B(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        public static Color32[] Albedo(WearMaps m)
        {
            var px = new Color32[m.n * m.n];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(B(ToSrgb(m.r[i])), B(ToSrgb(m.g[i])), B(ToSrgb(m.b[i])), B(m.a[i]));
            return px;
        }
        public static Color32[] Emission(WearMaps m)
        {
            var px = new Color32[m.n * m.n];
            for (int i = 0; i < px.Length; i++) { byte v = B(m.e[i]); px[i] = new Color32(v, v, v, 255); }
            return px;
        }
        // Colours below are authored as perceptual (sRGB-ish) values already, so they are stored as-is.
        static float ToSrgb(float v) => Mathf.Clamp01(v);
    }
}
