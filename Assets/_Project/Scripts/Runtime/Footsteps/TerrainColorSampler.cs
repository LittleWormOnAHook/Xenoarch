using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.Footsteps
{
    /// <summary>
    /// Cached average colors for terrain layers and mesh materials. Used to tint boot prints
    /// so they match the ground they sit on. One-time blit/readback per unique texture; no
    /// per-frame allocations after the cache is warm.
    /// </summary>
    public static class TerrainColorSampler
    {
        static readonly Dictionary<int, Color> Cache = new Dictionary<int, Color>(32);
        static Texture2D _readback;
        static readonly Color Fallback = new Color(0.45f, 0.40f, 0.35f, 1f);

        public static void Clear()
        {
            Cache.Clear();
        }

        public static Color FromAlphamap(Terrain terrain, float[,,] splat, Color fallback)
        {
            if (terrain == null || terrain.terrainData == null || splat == null) return fallback;
            var layers = terrain.terrainData.terrainLayers;
            if (layers == null || layers.Length == 0) return fallback;
            int count = Mathf.Min(layers.Length, splat.GetLength(2));
            Color acc = Color.black;
            float w = 0f;
            for (int i = 0; i < count; i++)
            {
                float a = splat[0, 0, i];
                if (a < 0.04f) continue;
                acc += LayerColor(layers[i], fallback) * a;
                w += a;
            }
            if (w < 0.01f) return fallback;
            acc /= w;
            acc.a = 1f;
            return acc;
        }

        public static Color FromRenderer(Renderer renderer, Color fallback)
        {
            if (renderer == null) return fallback;
            var mat = renderer.sharedMaterial;
            if (mat == null) return fallback;
            int id = mat.GetEntityId().GetHashCode();
            if (Cache.TryGetValue(id, out var cached)) return cached;

            Color c = Color.white;
            if (mat.HasProperty("_BaseColor")) c = mat.GetColor("_BaseColor");
            else if (mat.HasProperty("_Color")) c = mat.GetColor("_Color");
            Texture tex = null;
            if (mat.HasProperty("_BaseMap")) tex = mat.GetTexture("_BaseMap");
            if (tex == null) tex = mat.mainTexture;
            if (tex != null) c *= Average(tex);
            c.a = 1f;
            Cache[id] = c;
            return c;
        }

        public static Color LayerColor(TerrainLayer layer, Color fallback)
        {
            if (layer == null) return fallback;
            int id = layer.GetEntityId().GetHashCode();
            if (Cache.TryGetValue(id, out var cached)) return cached;
            Color c = Average(layer.diffuseTexture);
            var remap = layer.diffuseRemapMax;
            c.r *= remap.x;
            c.g *= remap.y;
            c.b *= remap.z;
            c.a = 1f;
            if (c.maxColorComponent < 0.02f) c = fallback;
            Cache[id] = c;
            return c;
        }

        public static Color Average(Texture tex)
        {
            if (tex == null) return Fallback;
            int id = tex.GetEntityId().GetHashCode();
            if (Cache.TryGetValue(id, out var cached)) return cached;
            Color c = AverageUncached(tex);
            Cache[id] = c;
            return c;
        }

        static Color AverageUncached(Texture tex)
        {
            if (tex is Texture2D t2d && t2d.isReadable)
                return AveragePixels(t2d.GetPixels());

            int w = Mathf.Clamp(tex.width, 1, 16);
            int h = Mathf.Clamp(tex.height, 1, 16);
            // Downsample to at most 16x16 for the average; keeps the readback cheap.
            if (tex.width > 16 || tex.height > 16)
            {
                w = 16;
                h = 16;
            }
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var prev = RenderTexture.active;
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                if (_readback == null || _readback.width != w || _readback.height != h)
                    _readback = new Texture2D(w, h, TextureFormat.RGBA32, false, false) { name = "XA_TerrainColorReadback", hideFlags = HideFlags.HideAndDontSave };
                _readback.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                _readback.Apply(false, false);
                return AveragePixels(_readback.GetPixels());
            }
            catch (System.Exception)
            {
                return Fallback;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        static Color AveragePixels(Color[] px)
        {
            if (px == null || px.Length == 0) return Fallback;
            float r = 0f, g = 0f, b = 0f, w = 0f;
            for (int i = 0; i < px.Length; i++)
            {
                float a = px[i].a;
                if (a < 0.05f) continue;
                r += px[i].r * a;
                g += px[i].g * a;
                b += px[i].b * a;
                w += a;
            }
            if (w < 0.01f) return Fallback;
            return new Color(r / w, g / w, b / w, 1f);
        }
    }
}
