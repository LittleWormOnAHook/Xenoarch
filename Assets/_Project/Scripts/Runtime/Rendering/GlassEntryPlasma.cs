using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.Rendering
{
    /// <summary>Transient, bounded exterior plasma sprites attached to the active windshield.</summary>
    public sealed class GlassEntryPlasma
    {
        GameObject _root;
        ParticleSystem _particles;
        Material _material;
        Texture2D _texture;
        Renderer _pane;

        public void Tick(Renderer pane, float strength, Color color, float size)
        {
            if (pane == null || strength <= 0.005f)
            {
                if (_particles != null && _particles.isEmitting) _particles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                return;
            }
            if (_pane != pane || _particles == null) { Dispose(); Create(pane); }
            if (_particles == null) return;
            float amount = Mathf.Clamp01(strength);
            var main = _particles.main;
            main.startColor = new Color(color.r, color.g, color.b, Mathf.Lerp(0.08f, 0.26f, amount));
            main.startSizeMultiplier = Mathf.Clamp(size, 0.25f, 3f);
            var emission = _particles.emission;
            emission.rateOverTime = 8f + amount * 30f;
            if (!_particles.isPlaying) _particles.Play();
        }

        void Create(Renderer pane)
        {
            if (pane == null) return;
            var shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (shader == null) return;
            _pane = pane;
            _root = new GameObject("[Xenoarch] Entry plasma") { hideFlags = HideFlags.DontSave, layer = pane.gameObject.layer };
            _root.transform.SetParent(pane.transform, false);
            var bounds = pane.localBounds;
            _root.transform.localPosition = bounds.center;
            _particles = _root.AddComponent<ParticleSystem>();
            var main = _particles.main;
            main.playOnAwake = false; main.loop = true; main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.maxParticles = 32; main.startLifetime = new ParticleSystem.MinMaxCurve(0.35f, 0.75f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.15f, 0.6f);
            float scale = Mathf.Max(0.2f, Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)) * 0.18f);
            main.startSize = new ParticleSystem.MinMaxCurve(scale * 0.7f, scale * 1.5f);
            var shape = _particles.shape; shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(Mathf.Max(0.05f, bounds.size.x), Mathf.Max(0.05f, bounds.size.y), Mathf.Max(0.05f, bounds.size.z));
            var colorLife = _particles.colorOverLifetime; colorLife.enabled = true;
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(1f, 0.3f, 0.08f), 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.65f, 0.25f), new GradientAlphaKey(0f, 1f) });
            colorLife.color = new ParticleSystem.MinMaxGradient(gradient);
            var renderer = _root.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false;
            _texture = MakeTexture();
            _material = new Material(shader) { name = "Entry plasma (runtime)", hideFlags = HideFlags.HideAndDontSave, renderQueue = (int)RenderQueue.Transparent };
            _material.SetTexture("_BaseMap", _texture); _material.SetColor("_BaseColor", Color.white);
            _material.SetFloat("_Surface", 1f); _material.SetFloat("_Blend", 2f);
            _material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); _material.SetFloat("_DstBlend", (float)BlendMode.One);
            _material.SetFloat("_ZWrite", 0f); _material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            _material.EnableKeyword("_ALPHAADDITIVE_ON"); _material.SetOverrideTag("RenderType", "Transparent");
            renderer.sharedMaterial = _material;
            _particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        static Texture2D MakeTexture()
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "Entry plasma sprite", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
                float envelope = Mathf.Clamp01(1f - Mathf.Sqrt(u * u * 1.7f + v * v * 0.7f));
                float noise = Mathf.PerlinNoise(x * 0.13f + 2.3f, y * 0.1f + 7.1f);
                float alpha = envelope * envelope * Mathf.Clamp01((noise - 0.25f) * 1.8f);
                pixels[y * size + x] = new Color(1f, 0.8f, 0.45f, alpha);
            }
            tex.SetPixels32(pixels); tex.Apply(false, true); return tex;
        }

        public void Dispose()
        {
            if (_root != null) Object.Destroy(_root);
            if (_material != null) Object.Destroy(_material);
            if (_texture != null) Object.Destroy(_texture);
            _root = null; _particles = null; _material = null; _texture = null; _pane = null;
        }
    }
}
