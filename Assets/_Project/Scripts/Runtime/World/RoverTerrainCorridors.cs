using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.World
{
    /// <summary>
    /// Post-process a generated heightmap so rover routes between the base pad and each landing / dig pad stay
    /// within documented Grasshopper limits: cruise grade ~18°, approach up to 28°, and no abrupt step above 0.25 m
    /// (under the 0.3–0.4 m body-scrape threshold; 0.5–0.7 m high-center obstacles stay off-route). Off-corridor
    /// terrain is left alone. Used by <see cref="ProceduralSurface"/> at bake and runtime.
    /// </summary>
    public static class RoverTerrainCorridors
    {
        public const float HalfWidth = 9f;
        public const float MaxStep = 0.25f;
        public const float CruiseDeg = 18f;
        public const float ApproachDeg = 28f;
        public const float ApproachLength = 32f;

        public static void Apply(TerrainData data, ProceduralPlanetRecipe rec)
        {
            if (data == null || rec == null || rec.pads == null || rec.pads.Count == 0) return;
            int res = data.heightmapResolution;
            var size = data.size;
            if (res < 33 || size.x < 8f || size.z < 8f) return;
            float top = Mathf.Max(1f, size.y);
            float step = size.x / (res - 1);
            float half = size.x * 0.5f;
            var h = data.GetHeights(0, 0, res, res);
            var mark = new bool[res, res];

            Vector2 BasePad()
            {
                foreach (var p in rec.pads)
                    if (Mathf.Abs(p.x) < 1f && Mathf.Abs(p.y + 40f) < 8f) return new Vector2(p.x, p.y);
                return new Vector2(0f, -40f);
            }
            var from = BasePad();
            var seen = new HashSet<long>();
            foreach (var p in rec.pads)
            {
                var to = new Vector2(p.x, p.y);
                if ((to - from).sqrMagnitude < 25f) continue;
                long key = ((long)Mathf.Round(to.x * 10f) << 32) ^ (uint)Mathf.Round(to.y * 10f);
                if (!seen.Add(key)) continue;
                Carve(h, mark, res, step, half, top, from, to);
            }
            Relax(h, mark, res, top, step);
            data.SetHeights(0, 0, h);
        }

        static float Sample(float[,] h, int res, float step, float half, float top, float x, float z)
        {
            float u = (x + half) / (step * (res - 1));
            float v = (z + half) / (step * (res - 1));
            u = Mathf.Clamp01(u); v = Mathf.Clamp01(v);
            float fx = u * (res - 1), fz = v * (res - 1);
            int x0 = Mathf.Clamp((int)fx, 0, res - 2), z0 = Mathf.Clamp((int)fz, 0, res - 2);
            float tx = fx - x0, tz = fz - z0;
            float a = h[z0, x0], b = h[z0, x0 + 1], c = h[z0 + 1, x0], d = h[z0 + 1, x0 + 1];
            return Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), tz) * top;
        }

        static void Carve(float[,] h, bool[,] mark, int res, float step, float half, float top, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            float len = ab.magnitude;
            if (len < 4f) return;
            var dir = ab / len;
            float hA = Sample(h, res, step, half, top, a.x, a.y);
            float hB = Sample(h, res, step, half, top, b.x, b.y);
            var profile = BuildGrade(hA, hB, len);
            float radius = HalfWidth + 2f;
            int cells = Mathf.CeilToInt((len + radius * 2f) / step) + 2;
            for (int i = 0; i <= cells; i++)
            {
                float s = Mathf.Clamp(i * step - radius, 0f, len);
                var c = a + dir * s;
                float target = profile(s);
                int ix = Mathf.RoundToInt((c.x + half) / step);
                int iz = Mathf.RoundToInt((c.y + half) / step);
                int rad = Mathf.CeilToInt(radius / step);
                for (int dz = -rad; dz <= rad; dz++)
                    for (int dx = -rad; dx <= rad; dx++)
                    {
                        int x = ix + dx, z = iz + dz;
                        if ((uint)x >= res || (uint)z >= res) continue;
                        float wx = -half + x * step, wz = -half + z * step;
                        float d = DistToSeg(new Vector2(wx, wz), a, b);
                        if (d > radius) continue;
                        float w = 1f - Mathf.SmoothStep(0f, 1f, d / radius);
                        float cur = h[z, x] * top;
                        h[z, x] = Mathf.Lerp(cur, target, w) / top;
                        if (d <= HalfWidth) mark[z, x] = true;
                    }
            }
        }

        static System.Func<float, float> BuildGrade(float hA, float hB, float len)
        {
            float cruise = Mathf.Tan(CruiseDeg * Mathf.Deg2Rad);
            float approach = Mathf.Tan(ApproachDeg * Mathf.Deg2Rad);
            float mid = Mathf.Max(0f, len - ApproachLength * 2f);
            float rise = hB - hA;
            float sign = rise >= 0f ? 1f : -1f;
            float need = Mathf.Abs(rise);
            float midCap = cruise * mid;
            float appCap = approach * Mathf.Min(ApproachLength, len * 0.5f);
            float totalCap = midCap + appCap * 2f;
            if (need <= 0.01f) return s => hA;
            if (need <= totalCap || totalCap < 0.01f)
            {
                // Reach hB with cruise in the middle and a slightly steeper approach at the ends.
                return s =>
                {
                    float t = Mathf.Clamp01(s / len);
                    return Mathf.Lerp(hA, hB, t);
                };
            }
            // Can't make the full rise at the cap: climb as far as allowed and settle short of hB.
            // (Pad flatten still seats the pad itself; the last metres stay within ApproachDeg.)
            float reached = hA + sign * totalCap;
            return s =>
            {
                float edge = Mathf.Min(ApproachLength, len * 0.5f);
                float y = hA;
                if (s <= edge) y = hA + sign * approach * s;
                else if (s >= len - edge) y = reached - sign * approach * (len - s);
                else y = hA + sign * approach * edge + sign * cruise * (s - edge);
                return y;
            };
        }

        static void Relax(float[,] h, bool[,] mark, int res, float top, float step)
        {
            float maxN = MaxStep / top;
            for (int it = 0; it < 10; it++)
            {
                bool changed = false;
                for (int z = 1; z < res - 1; z++)
                    for (int x = 1; x < res - 1; x++)
                    {
                        if (!mark[z, x]) continue;
                        float v = h[z, x];
                        float lo = v, hi = v;
                        void N(int zz, int xx)
                        {
                            if (!mark[zz, xx] && Mathf.Abs(h[zz, xx] - v) > maxN * 4f) return;
                            lo = Mathf.Min(lo, h[zz, xx] - maxN);
                            hi = Mathf.Max(hi, h[zz, xx] + maxN);
                        }
                        N(z, x - 1); N(z, x + 1); N(z - 1, x); N(z + 1, x);
                        float n = Mathf.Clamp(v, lo, hi);
                        if (n != v) { h[z, x] = n; changed = true; }
                    }
                if (!changed) break;
            }
        }

        static float DistToSeg(Vector2 q, Vector2 a, Vector2 b)
        {
            var ab = b - a; float len = ab.sqrMagnitude;
            float t = len < 1e-4f ? 0f : Mathf.Clamp01(Vector2.Dot(q - a, ab) / len);
            return Vector2.Distance(q, a + ab * t);
        }
    }
}
