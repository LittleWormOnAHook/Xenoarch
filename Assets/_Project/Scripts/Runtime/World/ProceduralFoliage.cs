using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.World
{
    /// <summary>
    /// Terrain-native, asset-free foliage for planet-creator recipes.  Detail grass uses Unity Terrain's culling and
    /// patching; trees use deterministic Terrain tree instances and an LODGroup prefab generated once per landing.
    /// </summary>
    public static class ProceduralFoliage
    {
        public static void Apply(Terrain terrain, ProceduralPlanetRecipe recipe)
        {
            if (terrain == null || recipe?.creator == null || recipe.creator.grassCoverage <= 0f) return;
            var settings = recipe.creator;
            var data = terrain.terrainData;
            terrain.detailObjectDistance = settings.foliageDrawDistance;
            terrain.detailObjectDensity = 1f;
            terrain.treeDistance = settings.foliageDrawDistance;
            terrain.treeBillboardDistance = settings.treeLod1Distance;
            terrain.treeCrossFadeLength = 8f;

            AddGrass(data, recipe, settings);
            AddTrees(data, recipe, settings);
        }

        static void AddGrass(TerrainData data, ProceduralPlanetRecipe recipe, PlanetCreatorSettings settings)
        {
            var blade = new Texture2D(8, 16, TextureFormat.RGBA32, true)
            {
                name = "Proto B2130 procedural grass", hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Clamp
            };
            var px = new Color[8 * 16];
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 8; x++)
                {
                    float u = (x + 0.5f) / 8f, v = (y + 0.5f) / 16f;
                    float width = Mathf.Lerp(0.12f, 0.48f, v);
                    float alpha = Mathf.Abs(u - 0.5f) < width * 0.5f ? Mathf.SmoothStep(0f, 0.25f, v) : 0f;
                    px[x + y * 8] = new Color(0.20f + v * 0.08f, 0.38f + v * 0.20f, 0.12f, alpha);
                }
            blade.SetPixels(px); blade.Apply(true, true);
            data.detailPrototypes = new[]
            {
                new DetailPrototype { prototypeTexture = blade, renderMode = DetailRenderMode.GrassBillboard,
                    healthyColor = new Color(0.30f, 0.55f, 0.20f), dryColor = new Color(0.62f, 0.55f, 0.24f),
                    minWidth = 0.45f, maxWidth = 0.85f, minHeight = 0.55f, maxHeight = 1.2f, noiseSpread = 0.45f }
            };
            const int resolution = 256;
            data.SetDetailResolution(resolution, 16);
            var layer = new int[resolution, resolution];
            var rng = new System.Random(recipe.seed ^ 0x61A55);
            for (int z = 0; z < resolution; z++)
                for (int x = 0; x < resolution; x++)
                {
                    float nx = (x + 0.5f) / resolution, nz = (z + 0.5f) / resolution;
                    float moisture = Mathf.PerlinNoise(recipe.seed * 0.013f + nx * 5.1f, nz * 5.1f);
                    layer[z, x] = moisture < 1f - settings.grassCoverage || rng.NextDouble() > 0.86 ? 0 : settings.grassDensity;
                }
            data.SetDetailLayer(0, 0, 0, layer);
        }

        static void AddTrees(TerrainData data, ProceduralPlanetRecipe recipe, PlanetCreatorSettings settings)
        {
            if (settings.treesPerTerrainPatch <= 0 || settings.forestCoverage <= 0f) return;
            var prefab = CreateTreePrefab(settings);
            data.treePrototypes = new[] { new TreePrototype { prefab = prefab, bendFactor = 0.18f } };
            var rng = new System.Random(recipe.seed ^ 0xB2130);
            const int cells = 22;
            var trees = new System.Collections.Generic.List<TreeInstance>(cells * cells);
            for (int z = 0; z < cells; z++)
                for (int x = 0; x < cells; x++)
                {
                    if (rng.NextDouble() > settings.forestCoverage) continue;
                    float u = (x + 0.2f + (float)rng.NextDouble() * 0.6f) / cells;
                    float v = (z + 0.2f + (float)rng.NextDouble() * 0.6f) / cells;
                    // Keep the deterministic arrival/landing pad clear.
                    if ((new Vector2(u - 0.5f, v - 0.46f)).sqrMagnitude < 0.012f) continue;
                    trees.Add(new TreeInstance { prototypeIndex = 0, position = new Vector3(u, 0f, v), widthScale = 0.75f + (float)rng.NextDouble() * 0.55f,
                        heightScale = 0.8f + (float)rng.NextDouble() * 0.65f, rotation = (float)rng.NextDouble() * Mathf.PI * 2f, color = Color.white, lightmapColor = Color.white });
                }
            data.treeInstances = trees.ToArray();
        }

        static GameObject CreateTreePrefab(PlanetCreatorSettings settings)
        {
            var root = new GameObject("Proto B2130 procedural tree") { hideFlags = HideFlags.DontSave };
            var lod0 = MakePart("Near", PrimitiveType.Capsule, root.transform, new Vector3(0f, 2.7f, 0f), new Vector3(1.2f, 4.8f, 1.2f), new Color(0.16f, 0.35f, 0.13f));
            var lod1 = MakePart("Far", PrimitiveType.Sphere, root.transform, new Vector3(0f, 2.7f, 0f), new Vector3(2.5f, 3.2f, 2.5f), new Color(0.18f, 0.32f, 0.14f));
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.42f, new[] { lod0.GetComponent<Renderer>() }), new LOD(0.08f, new[] { lod1.GetComponent<Renderer>() }) });
            group.RecalculateBounds();
            return root;
        }

        static GameObject MakePart(string name, PrimitiveType type, Transform parent, Vector3 position, Vector3 scale, Color color)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name; go.hideFlags = HideFlags.DontSave; go.transform.SetParent(parent, false); go.transform.localPosition = position; go.transform.localScale = scale;
            Object.Destroy(go.GetComponent<Collider>());
            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = color, hideFlags = HideFlags.DontSave };
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }
    }
}
