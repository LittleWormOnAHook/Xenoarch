using SpaceGraphicsToolkit.Landscape;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Integrations.PlanetForge
{
    // Versioned, direction-based refinement of Proto's existing continental geography.
    // Keeping the existing macro height preserves coastlines and saved site coordinates.
    public static class ProtoGeographyV1
    {
        public const int Version = 5;

        public static float3 FindRangeCenter(Texture2D height, int seed)
        {
            float best = -1f;
            float3 center = new float3(1f, 0f, 0f);
            // A bounded deterministic search chooses a dry continental interior.
            for (int y = 3; y <= 13; y++)
            for (int x = 0; x < 32; x++)
            {
                float u = ((x + (seed & 31)) % 32 + 0.5f) / 32f;
                float v = y / 16f;
                float h = height.GetPixelBilinear(u, v).r;
                if (h <= best) continue;
                best = h;
                center = DirectionForUv(u, v);
            }
            return center;
        }

        public static float3 DirectionForUv(float u, float v)
        {
            // SGT uses a polynomial asin approximation for its height UVs.
            float lo = -1f, hi = 1f;
            for (int n = 0; n < 20; n++)
            {
                float m = (lo + hi) * 0.5f;
                float m2 = m * m;
                float mapped = (m + m * m2 / 6f + 3f * m * m2 * m2 / 40f) / math.PI + 0.5f;
                if (mapped < v) lo = m; else hi = m;
            }
            float dy = (lo + hi) * 0.5f;
            float ring = math.sqrt(math.max(0f, 1f - dy * dy));
            float lon = (u - 0.5f) * (2f * math.PI);
            return new float3(ring * math.cos(lon), dy, ring * math.sin(lon));
        }

        // All scales are evaluated from body-relative direction; no texture resolution limits this function.
        public static float AdditionalHeight(float3 direction, float baseHeight, float relief, float3 center, int seed, float mountainRelief, float altitudeCeiling)
        {
            var east = math.normalizesafe(math.cross(new float3(0f, 1f, 0f), center), new float3(0f, 0f, 1f));
            var north = math.cross(center, east);
            float along = math.dot(direction, east);
            float across = math.dot(direction, north);
            float facing = math.dot(direction, center);
            float2 p = new float2(along, across);
            float offset = seed * 0.001f;
            float warp = 0.024f * noise.snoise(p * 9f + new float2(offset, 3.7f));
            float width = math.abs(across - warp);
            float extent = math.smoothstep(0.22f, 0.03f, math.abs(along));
            float region = math.smoothstep(0.16f, 0.01f, width) * extent * math.smoothstep(0.85f, 0.98f, facing);
            // Never raise submerged terrain: old coastlines and dry-site classification remain valid.
            float land = math.smoothstep(relief * 0.05f, relief * 0.085f, baseHeight);
            if (land <= 0f) return 0f;
            if (region <= 0f && (math.abs(along + 0.12f) > 0.13f || math.abs(across + 0.105f) > 0.11f)) return 0f;
            float coarse = noise.snoise(p * 18f + new float2(offset, 1.7f));
            float medium = noise.snoise(p * 47f + new float2(6.1f, offset));
            float fine = noise.snoise(p * 145f + new float2(offset, -4.8f));
            float branches = math.abs(across - warp - 0.035f * coarse);
            float spine = math.exp(-math.pow(branches / 0.044f, 1.25f));
            float summits = math.saturate(0.64f + 0.26f * coarse + 0.18f * medium + 0.08f * fine);
            float foothills = 0.24f * (1f - spine) * math.saturate(0.8f + 0.2f * medium + 0.08f * fine);
            // Directionally stretched ridged noise carves uneven drainage channels in the flanks.
            float channels = 1f - math.abs(noise.snoise(new float2(along * 93f + across * 38f, across * 23f) + offset));
            float gullies = 1f - 0.42f * math.pow(math.saturate(channels), 5f) * math.smoothstep(0.005f, 0.055f, width);
            float mountain = region * (spine * summits + foothills) * gullies;
            // A separate, gently warped mesa has a steep but continuous edge; blend it
            // into the foothills rather than imposing cliffs across the whole planet.
            float plateauX = (along + 0.12f) / 0.095f;
            float plateauY = (across + 0.105f + 0.015f * coarse) / 0.065f;
            float plateauDistance = math.sqrt(plateauX * plateauX + plateauY * plateauY);
            float plateau = 0.27f * math.smoothstep(1.12f, 0.78f, plateauDistance) * math.smoothstep(0.85f, 0.98f, facing);
            float added = math.max(0f, mountainRelief) * land * math.min(1f, mountain + plateau);
            return math.min(added, math.max(0f, altitudeCeiling - baseHeight));
        }
    }

    // SGT invokes the same feature for visual vertices and its public point-query jobs.
    public sealed class ProtoGeographyFeature : SgtLandscapeFeature
    {
        public float3 center;
        public float relief;
        public float mountainRelief;
        public float altitudeCeiling;
        public int seed;
        /// <summary>Phase A terrain types (ProtoTerrainTypesV1). Evaluated in this feature's own job right after the mountain
        /// height, so the order mountain → terrain types is guaranteed (SGT orders features by GetComponentsInChildren,
        /// which Unity does not document as stable) and pad flattening (a later SGT child) still runs afterwards.
        /// False = the original GeographyJob runs unchanged (bit-identical output).</summary>
        public bool terrainTypesEnabled;
        public ProtoTerrainTypesV1.Params terrainTypes;
        /// <summary>The live Proto feature (Studio "rebuild now" and diagnostics).</summary>
        public static ProtoGeographyFeature Active { get; private set; }
        protected override void OnEnable() { base.OnEnable(); if (Application.isPlaying) Active = this; }
        protected override void OnDisable() { if (Active == this) Active = null; base.OnDisable(); }
        public override void RegisterTextures() { }
        public override void Prepare() { }
        public override void Dispose() { }
        public override void ScheduleCpu(SgtLandscape.PendingPoints pending)
        {
            if (terrainTypesEnabled)
            {
                pending.Handle = new GeographyTypesJob { directions = pending.Directions, heights = pending.Heights,
                    center = center, relief = relief, seed = seed, mountainRelief = mountainRelief, altitudeCeiling = altitudeCeiling,
                    types = terrainTypes }.Schedule(pending.Handle);
                return;
            }
            pending.Handle = new GeographyJob { directions = pending.Directions, heights = pending.Heights,
                center = center, relief = relief, seed = seed, mountainRelief = mountainRelief, altitudeCeiling = altitudeCeiling }.Schedule(pending.Handle);
        }

#if UNITY_EDITOR
        // Bounded diagnostic: sample the actual SGT height source a row per frame.
        System.Collections.IEnumerator Start()
        {
            if (!Application.isPlaying) yield break;
            var source = GetComponentInParent<SgtPlanetHeightSource>();
            if (source == null) yield break;
            float deadline = Time.realtimeSinceStartup + 20f;
            while (!source.IsReady && Time.realtimeSinceStartup < deadline) yield return null;
            if (!source.IsReady) { Debug.LogWarning("[Planetary] Proto geography diagnostic: SGT height source did not become ready."); yield break; }
            var east = math.normalizesafe(math.cross(new float3(0, 1, 0), center), new float3(0, 0, 1));
            var north = math.cross(center, east);
            double min = double.MaxValue, max = double.MinValue;
            float minAdded = float.MaxValue, maxAdded = float.MinValue;
            int count = 0;
            for (int z = -5; z <= 5; z++)
            {
                var dirs = new NativeArray<double3>(11, Allocator.TempJob);
                var radii = new NativeArray<double>(11, Allocator.TempJob);
                for (int x = -5; x <= 5; x++)
                    dirs[x + 5] = (double3)math.normalize(center + east * (x * 0.035f) + north * (z * 0.02f));
                if (source.SampleSurfaceRadii(dirs, radii))
                {
                    for (int i = 0; i < dirs.Length; i++)
                    {
                        float3 d = (float3)dirs[i];
                        float u = math.atan2(d.z, d.x) / (2f * math.PI) + 0.5f;
                        float dy2 = d.y * d.y;
                        float v = (d.y + d.y * dy2 / 6f + 3f * d.y * dy2 * dy2 / 40f) / math.PI + 0.5f;
                        float baseline = (source.landscape.HeightTex.GetPixelBilinear(u, v).r - 0.5f) * relief;
                        float actual = (float)(radii[i] - source.BaseRadius);
                        float added = actual - baseline;
                        min = math.min(min, actual); max = math.max(max, actual);
                        minAdded = math.min(minAdded, added); maxAdded = math.max(maxAdded, added);
                        count++;
                    }
                }
                dirs.Dispose(); radii.Dispose();
                yield return null;
            }
            Debug.Log($"[Planetary] Proto geography v{ProtoGeographyV1.Version} SGT samples={count} elevation above base min={min:0.0} m max={max:0.0} m; estimated added displacement min={minAdded:0.0} m max={maxAdded:0.0} m (baseline texture interpolation may differ). SGT child active={isActiveAndEnabled && transform.parent == source.landscape.transform}.");
        }
#endif

        [BurstCompile]
        struct GeographyJob : IJob
        {
            [ReadOnly] public NativeArray<double3> directions;
            public NativeArray<double> heights;
            public float3 center;
            public float relief;
            public float mountainRelief;
            public float altitudeCeiling;
            public int seed;
            public void Execute()
            {
                for (int i = 0; i < heights.Length; i++)
                    heights[i] += ProtoGeographyV1.AdditionalHeight((float3)directions[i], (float)heights[i], relief, center, seed, mountainRelief, altitudeCeiling);
            }
        }

        /// <summary>Mountain height (identical expression to <see cref="GeographyJob"/>), then the Phase A terrain types.</summary>
        [BurstCompile]
        struct GeographyTypesJob : IJob
        {
            [ReadOnly] public NativeArray<double3> directions;
            public NativeArray<double> heights;
            public float3 center;
            public float relief;
            public float mountainRelief;
            public float altitudeCeiling;
            public int seed;
            public ProtoTerrainTypesV1.Params types;
            public void Execute()
            {
                for (int i = 0; i < heights.Length; i++)
                {
                    float3 dir = (float3)directions[i];
                    float baseHeight = (float)heights[i];
                    heights[i] += ProtoGeographyV1.AdditionalHeight(dir, baseHeight, relief, center, seed, mountainRelief, altitudeCeiling);
                    float d = ProtoTerrainTypesV1.Delta(dir, baseHeight, (float)heights[i], types);
                    if (d != 0f) heights[i] += d;
                }
            }
        }
    }
}
