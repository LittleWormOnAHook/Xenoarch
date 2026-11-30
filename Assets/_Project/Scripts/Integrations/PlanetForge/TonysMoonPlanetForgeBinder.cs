using DMI.Xenoarch.SpaceFlight;
using SpaceGraphicsToolkit;
using SpaceGraphicsToolkit.Landscape;
using UnityEngine;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace DMI.Xenoarch.Integrations.PlanetForge
{
    /// <summary>
    /// Builds a Tony's Moon close-up sphere with Planet Forge / SGT Landscape at runtime. Does not modify
    /// Assets/Plugins/CW. No ocean, clouds, or sky are added (the moon is airless).
    /// </summary>
    public static class TonysMoonPlanetForgeBinder
    {
        const string PrefabPath = "Assets/Plugins/CW/Planet Forge/Prefabs/PlanetForge.prefab";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Bind()
        {
            TonysMoonPlanetForgeHook.LastError = null;
            TonysMoonPlanetForgeHook.Create = Create;
        }

        static GameObject Create(Transform parent, float radius)
        {
            TonysMoonPlanetForgeHook.LastError = null;
            try
            {
                if (radius < 100f)
                {
                    TonysMoonPlanetForgeHook.LastError = "radius too small";
                    return null;
                }

                int layer = parent != null ? parent.gameObject.layer : 0;
                var root = new GameObject("Tony's Moon Close-Up (Planet Forge)");
                root.layer = layer;
                if (parent != null) root.transform.SetParent(parent, false);
                root.transform.localPosition = Vector3.zero;
                root.transform.localRotation = Quaternion.identity;
                root.transform.localScale = Vector3.one;

                var landscape = SgtSphereLandscape.Create(layer, root.transform);
                landscape.Radius = radius;
                Texture2D height = LoadExampleHeightmap();
                bool ownedHeight = false;
                if (height == null)
                {
                    height = MakeProceduralHeight();
                    ownedHeight = true;
                }
                landscape.HeightTex = height;
                landscape.HeightMidpoint = 0.5f;
                landscape.HeightRange = Mathf.Clamp(radius * 0.008f, 400f, 4000f);

                var biome = SgtLandscapeBiome.Create(layer, landscape.transform);
                biome.Color = true;
                biome.Variation = 0.28f;
                biome.Layers.Add(new SgtLandscapeBiome.SgtLandscapeBiomeLayer
                {
                    Enabled = true,
                    Displace = true,
                    HeightTexture = height,
                    HeightMidpoint = 0.5f,
                    HeightRange = landscape.HeightRange,
                    GlobalSize = Mathf.Max(1000f, radius / 280f * 1000f),
                    LocalTiling = new Vector2(1f, 1f),
                    Strata = 1f
                });

                if (ownedHeight)
                {
                    var hold = root.AddComponent<OwnedTexture>();
                    hold.texture = height;
                }

                return root;
            }
            catch (System.Exception e)
            {
                TonysMoonPlanetForgeHook.LastError = e.Message;
                return null;
            }
        }

        static Texture2D LoadExampleHeightmap()
        {
#if UNITY_EDITOR
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (prefab != null)
            {
                var pf = prefab.GetComponent<SgtPlanetForge>();
                if (pf != null && pf.ExampleHeightmap != null) return pf.ExampleHeightmap;
            }
#endif
            return null;
        }

        static Texture2D MakeProceduralHeight()
        {
            const int size = 512;
            var t = new Texture2D(size, size, TextureFormat.RGB24, false, true);
            t.name = "Tony's Moon Height (runtime)";
            t.wrapMode = TextureWrapMode.Repeat;
            t.filterMode = FilterMode.Bilinear;
            t.hideFlags = HideFlags.HideAndDontSave;
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float n = Mathf.PerlinNoise(x * 0.015f, y * 0.015f) * 0.55f
                              + Mathf.PerlinNoise(x * 0.06f + 12.4f, y * 0.06f) * 0.30f
                              + Mathf.PerlinNoise(x * 0.18f, y * 0.18f + 4.1f) * 0.15f;
                    px[y * size + x] = new Color(n, n, n, 1f);
                }
            }
            t.SetPixels(px);
            t.Apply(false, false);
            return t;
        }

        sealed class OwnedTexture : MonoBehaviour
        {
            public Texture2D texture;
            void OnDestroy()
            {
                if (texture != null) Destroy(texture);
            }
        }
    }
}
