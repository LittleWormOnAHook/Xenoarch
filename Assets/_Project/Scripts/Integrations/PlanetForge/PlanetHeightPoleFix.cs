using UnityEngine;

namespace DMI.Xenoarch.Integrations.PlanetForge
{
    /// <summary>
    /// Offline / runtime pole correction for equirectangular planet heightmaps. Longitude texels pinch at the
    /// poles into radial spikes; this horizontally smooths each polar row in proportion to 1/cos(latitude),
    /// then gently rounds the last few degrees of each cap toward a single height. Mid-latitude rows are
    /// copied unchanged so the rest of the terrain is bit-identical.
    /// </summary>
    public static class PlanetHeightPoleFix
    {
        public const string OutputPath = "Assets/_Project/Art/Space/Sol/TonysMoon_Height_PolesFixed.png";
        public const string NameTag = "PolesFixed";
        /// <summary>Rows at or above this |latitude| are smoothed; below it they are copied verbatim.</summary>
        public const float StartLatitudeDeg = 70f;
        /// <summary>Above this |latitude| the row also blends toward the cap mean (rounded polar cap).</summary>
        public const float CapLatitudeDeg = 84f;
        public const float BlurScale = 0.0042f;

        public static bool IsCorrected(Texture2D t) => t != null && !string.IsNullOrEmpty(t.name) && t.name.IndexOf(NameTag, System.StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Returns <paramref name="src"/> if already tagged, otherwise a new readable R8 texture. Never mutates src.</summary>
        public static Texture2D Apply(Texture2D src)
        {
            if (src == null) return null;
            if (IsCorrected(src) && src.isReadable) return src;
            int w = src.width, h = src.height;
            if (w < 8 || h < 8) return src;
            var srcPx = ReadHeights(src, out w, out h);
            if (srcPx == null) return src;
            var dstPx = Apply(srcPx, w, h);
            var dst = new Texture2D(w, h, TextureFormat.R8, false, true);
            dst.name = string.IsNullOrEmpty(src.name) ? "Height_" + NameTag : src.name + "_" + NameTag;
            dst.wrapMode = TextureWrapMode.Repeat;
            dst.filterMode = FilterMode.Bilinear;
            dst.hideFlags = HideFlags.HideAndDontSave;
            var cols = new Color[w * h];
            for (int i = 0; i < cols.Length; i++) { float s = dstPx[i]; cols[i] = new Color(s, s, s, 1f); }
            dst.SetPixels(cols);
            dst.Apply(false, false);
            return dst;
        }

        /// <summary>In-place pole fix on a packed row-major [y * width + x] height in 0..1. Mid-latitude rows stay identical.</summary>
        public static float[] Apply(float[] src, int width, int height)
        {
            var dst = new float[src.Length];
            System.Array.Copy(src, dst, src.Length);
            float start = StartLatitudeDeg * Mathf.Deg2Rad;
            float cap = CapLatitudeDeg * Mathf.Deg2Rad;
            float cosStart = Mathf.Cos(start);

            for (int y = 0; y < height; y++)
            {
                float lat = ((y + 0.5f) / height - 0.5f) * Mathf.PI;
                float absLat = Mathf.Abs(lat);
                if (absLat < start) continue;
                float cos = Mathf.Max(0.02f, Mathf.Cos(absLat));
                float radius = Mathf.Max(0.6f, (1f / cos - 1f / cosStart) * width * BlurScale);
                BlurRow(src, dst, width, y, radius);
            }

            // Cap means from the already-blurred poles, then blend the last few degrees toward that height.
            float north = CapMean(dst, width, height, true, cap);
            float south = CapMean(dst, width, height, false, cap);
            for (int y = 0; y < height; y++)
            {
                float lat = ((y + 0.5f) / height - 0.5f) * Mathf.PI;
                float absLat = Mathf.Abs(lat);
                if (absLat < cap) continue;
                float blend = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(cap, Mathf.PI * 0.5f, absLat));
                float mean = lat >= 0f ? north : south;
                int row = y * width;
                for (int x = 0; x < width; x++) dst[row + x] = Mathf.Lerp(dst[row + x], mean, blend);
            }
            return dst;
        }

        static void BlurRow(float[] src, float[] dst, int w, int y, float radius)
        {
            int r = Mathf.Clamp(Mathf.CeilToInt(radius), 1, w / 2);
            float sigma = Mathf.Max(0.5f, radius * 0.5f);
            float inv2s2 = 1f / (2f * sigma * sigma);
            // Gaussian weights
            var wts = new float[r + 1];
            float sum = 0f;
            for (int i = 0; i <= r; i++) { wts[i] = Mathf.Exp(-i * i * inv2s2); sum += i == 0 ? wts[i] : wts[i] * 2f; }
            float inv = 1f / sum;
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                float acc = src[row + x] * wts[0];
                for (int i = 1; i <= r; i++)
                {
                    int xl = x - i; if (xl < 0) xl += w;
                    int xr = x + i; if (xr >= w) xr -= w;
                    acc += (src[row + xl] + src[row + xr]) * wts[i];
                }
                dst[row + x] = acc * inv;
            }
        }

        static float CapMean(float[] px, int w, int h, bool north, float capLat)
        {
            double acc = 0; int n = 0;
            for (int y = 0; y < h; y++)
            {
                float lat = ((y + 0.5f) / h - 0.5f) * Mathf.PI;
                if (north && lat < capLat) continue;
                if (!north && lat > -capLat) continue;
                int row = y * w;
                for (int x = 0; x < w; x += 4) { acc += px[row + x]; n++; }
            }
            return n > 0 ? (float)(acc / n) : 0.5f;
        }

        public static float[] ReadHeights(Texture2D src, out int w, out int h)
        {
            w = src.width; h = src.height;
            Color[] cols = null;
            if (src.isReadable)
            {
                cols = src.GetPixels();
            }
            else
            {
                var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
                Graphics.Blit(src, rt);
                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                var tmp = new Texture2D(w, h, TextureFormat.RFloat, false, true);
                tmp.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                tmp.Apply(false, false);
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                cols = tmp.GetPixels();
                if (Application.isPlaying) Object.Destroy(tmp); else Object.DestroyImmediate(tmp);
            }
            if (cols == null || cols.Length != w * h) { w = h = 0; return null; }
            var hgt = new float[cols.Length];
            for (int i = 0; i < cols.Length; i++) hgt[i] = cols[i].grayscale;
            return hgt;
        }
    }
}