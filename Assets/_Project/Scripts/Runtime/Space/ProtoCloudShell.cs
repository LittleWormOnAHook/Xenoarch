using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>A single inexpensive procedural cloud shell. Visual only: no collision or volumetric simulation.</summary>
    public static class ProtoCloudShell
    {
        static Material _material;
        static Material _protoMaterial;
        static Material _waterMaterial;

        public static void RefreshProtoOpacity()
        {
            if (_protoMaterial != null)
                _protoMaterial.SetColor("_BaseColor", new Color(1f, 1f, 1f, DMI.Xenoarch.Galaxy.ProtoB2130.Settings.cloudOpacity));
        }

        public static void Attach(Transform parent, float radius, float altitudeMeters = -1f)
        {
            if (parent == null || radius <= 0f) return;
            var material = Material();
            if (material == null) return;
            if (altitudeMeters >= 0f)
            {
                if (_protoMaterial == null)
                {
                    _protoMaterial = new Material(material) { name = "Proto clouds subtle (runtime)", hideFlags = HideFlags.HideAndDontSave };
                    _protoMaterial.SetColor("_BaseColor", new Color(1f, 1f, 1f, DMI.Xenoarch.Galaxy.ProtoB2130.Settings.cloudOpacity));
                }
                material = _protoMaterial;
            }
            var go = new GameObject("Proto cloud shell") { layer = parent.gameObject.layer, hideFlags = HideFlags.DontSave };
            go.transform.SetParent(parent, false);
            float shellRadius = altitudeMeters >= 0f ? radius + altitudeMeters : radius * 1.02f;
            go.transform.localScale = Vector3.one * (shellRadius * 2f);
            go.AddComponent<MeshFilter>().sharedMesh = SpacePlanetMesh.Get(96);
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            SpaceSystemBuilder.MarkSpaceLit(go);
        }

        /// <summary>Temporary sea-level visual only. Landing and collision continue to use the terrain height source.</summary>
        public static void AttachWater(Transform parent, float radius)
        {
            if (parent == null || radius <= 0f) return;
            if (_waterMaterial == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Unlit");
                if (shader == null) return;
                _waterMaterial = new Material(shader) { name = "Proto water (runtime)", hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent - 10 };
                _waterMaterial.SetColor("_BaseColor", new Color(0.025f, 0.22f, 0.36f, 0.64f));
                _waterMaterial.SetFloat("_Surface", 1f);
                _waterMaterial.SetFloat("_Blend", 0f);
                _waterMaterial.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                _waterMaterial.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                _waterMaterial.SetFloat("_ZWrite", 0f);
                // The player can descend below sea level; render the inner face too so the water remains visible.
                _waterMaterial.SetFloat("_Cull", (float)CullMode.Off);
                _waterMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                _waterMaterial.SetOverrideTag("RenderType", "Transparent");
            }
            var go = new GameObject("Proto water shell") { layer = parent.gameObject.layer, hideFlags = HideFlags.DontSave };
            go.transform.SetParent(parent, false);
            go.transform.localScale = Vector3.one * (radius * 2f);
            go.AddComponent<MeshFilter>().sharedMesh = SpacePlanetMesh.Get(192);
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _waterMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            SpaceSystemBuilder.MarkSpaceLit(go);
        }

        static Material Material()
        {
            if (_material != null) return _material;
            var shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) return null;
            const int w = 256, h = 128;
            var texture = new Texture2D(w, h, TextureFormat.RGBA32, true) { name = "Proto procedural clouds", wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
            var pixels = new Color[w * h];
            float seed = DMI.Xenoarch.Galaxy.ProtoB2130.Settings.seed * 0.017f;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float lat = (y / (float)(h - 1) - 0.5f) * Mathf.PI, lon = x / (float)(w - 1) * Mathf.PI * 2f;
                float a = Mathf.Cos(lat) * Mathf.Cos(lon), b = Mathf.Sin(lat), c = Mathf.Cos(lat) * Mathf.Sin(lon);
                float n = (Mathf.PerlinNoise(seed + a * 5f, seed + b * 5f) + Mathf.PerlinNoise(seed + b * 5f, seed + c * 5f) + Mathf.PerlinNoise(seed + c * 5f, seed + a * 5f)) / 3f;
                float alpha = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.52f, 0.7f, n)) * 0.62f;
                pixels[x + y * w] = new Color(0.9f, 0.94f, 1f, alpha);
            }
            texture.SetPixels(pixels); texture.Apply(true, true);
            _material = new Material(shader) { name = "Proto clouds (runtime)", hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent };
            _material.SetTexture("_BaseMap", texture);
            _material.SetColor("_BaseColor", Color.white);
            _material.SetFloat("_Surface", 1f);
            _material.SetFloat("_Blend", 0f);
            _material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            _material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            _material.SetFloat("_ZWrite", 0f);
            _material.SetFloat("_Cull", (float)CullMode.Off);
            _material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            _material.SetOverrideTag("RenderType", "Transparent");
            return _material;
        }
    }
}
