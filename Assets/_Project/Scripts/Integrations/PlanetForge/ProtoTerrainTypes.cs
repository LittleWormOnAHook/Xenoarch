using DMI.Xenoarch.Galaxy;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Integrations.PlanetForge
{
    /// <summary>
    /// Phase A terrain-type generator (Docs/Proto_Heightmap_Detail_Architecture.md, approved 2026-12-14). A seeded region
    /// map over the whole sphere (jittered cells, warped borders, smooth exponential blending) assigns five moderate
    /// terrain types: plains and basins, rolling hills, moderate valleys, plateaus with cliff bands, eroded badlands.
    /// Pure function of (body seed, unit direction, settings): no textures, no state, Burst-safe. It is evaluated inside
    /// <see cref="ProtoGeographyFeature"/>'s job right after the mountain height, so the SGT mesh, SgtPlanetHeightSource
    /// (collision, landing, hull/camera guards, anchors, excavation, lidar) and the orbit mesh all see one function.
    /// Never changes the base height, never touches ground below the fixed sea level, never pushes land below it, and
    /// returns exactly 0 inside protected-site radii.
    /// </summary>
    public static class ProtoTerrainTypesV1
    {
        public const int Version = 1;
        /// <summary>Lowering stops this far above the fixed sea level (m).</summary>
        const float SeaMarginMeters = 1f;

        public struct Params
        {
            public int seed;
            public float radius;
            public float seaLevel, landLo, landHi, ceiling;
            public float cellFreq, blend, warp;
            public float4 cum;               // cumulative type thresholds (plains, hills, valleys, plateaus); badlands = rest
            public float basinDepth;
            public float2 hill; public float hillLen;
            public float2 valley; public float valleyHalfWidth, valleyLen;
            public float2 plateau; public int2 steps; public float2 cliffTan; public float quantum;
            public float badlands, gullyLen;
            public float protectIn, protectOut;   // metres
            public FixedList4096Bytes<float3> sites;
            public float3 o0, o1, o2, o3, o4, ow;
        }

        /// <summary>Builds the job parameters. <paramref name="relief"/> = maxReliefMeters (sea level = 5 % of it, the
        /// fixed 0.55 height-texture threshold); <paramref name="sites"/> are protected unit directions (landscape frame).</summary>
        public static Params Build(PlanetTerrainTypeSettings s, int seed, float radius, float relief, float ceiling, System.Collections.Generic.IList<Vector3> sites)
        {
            var p = new Params();
            p.seed = seed;
            p.radius = radius;
            p.seaLevel = relief * 0.05f;
            // Same land mask as ProtoGeographyV1 (on the macro base height): coasts and dry-site classification stay valid.
            p.landLo = relief * 0.05f; p.landHi = relief * 0.085f;
            p.ceiling = ceiling;
            p.cellFreq = radius / math.max(100f, s.regionSizeMeters);
            // Exponential soft-Voronoi: weight = exp(-(d - dmin) / k). A transition of width regionBlend (fraction of the region
            // size) across the border needs k = regionBlend / 2.3 (weight 0.5 -> 0.05 over that width).
            p.blend = math.max(0.01f, s.regionBlend / 2.3f);
            p.warp = math.max(0f, s.regionWarp);
            float w0 = math.max(0f, s.plainsWeight), w1 = math.max(0f, s.hillsWeight), w2 = math.max(0f, s.valleysWeight),
                  w3 = math.max(0f, s.plateausWeight), w4 = math.max(0f, s.badlandsWeight);
            float sum = w0 + w1 + w2 + w3 + w4;
            if (sum <= 1e-5f) { w0 = 1f; sum = 1f; }
            p.cum = new float4(w0, w0 + w1, w0 + w1 + w2, w0 + w1 + w2 + w3) / sum;
            p.basinDepth = math.max(0f, s.basinDepthMeters);
            p.hill = new float2(math.max(0f, math.min(s.hillMinMeters, s.hillMaxMeters)), math.max(0f, s.hillMaxMeters));
            p.hillLen = math.max(50f, s.hillWavelengthMeters);
            p.valley = new float2(math.max(0f, math.min(s.valleyMinMeters, s.valleyMaxMeters)), math.max(0f, s.valleyMaxMeters));
            p.valleyHalfWidth = math.max(20f, s.valleyWidthMeters * 0.5f);
            p.valleyLen = p.valleyHalfWidth * 7f;
            p.plateau = new float2(math.max(0f, math.min(s.plateauMinMeters, s.plateauMaxMeters)), math.max(0f, s.plateauMaxMeters));
            int st0 = math.clamp(math.min(s.plateauMinSteps, s.plateauMaxSteps), 1, 3), st1 = math.clamp(math.max(s.plateauMinSteps, s.plateauMaxSteps), 1, 3);
            p.steps = new int2(st0, st1);
            float a0 = math.clamp(math.min(s.cliffMinDegrees, s.cliffMaxDegrees), 20f, 85f), a1 = math.clamp(math.max(s.cliffMinDegrees, s.cliffMaxDegrees), 20f, 85f);
            p.cliffTan = new float2(math.tan(math.radians(a0)), math.tan(math.radians(a1)));
            p.quantum = math.max(0.5f, s.cliffStepQuantumMeters);
            p.badlands = math.max(0f, s.badlandsMeters);
            p.gullyLen = math.max(20f, s.badlandsGullyMeters);
            p.protectIn = math.max(0f, s.protectRadiusMeters);
            p.protectOut = p.protectIn + math.max(1f, s.protectFalloffMeters);
            p.sites = new FixedList4096Bytes<float3>();
            if (sites != null)
                for (int i = 0; i < sites.Count && p.sites.Length < p.sites.Capacity; i++)
                    if (sites[i].sqrMagnitude > 0.25f) p.sites.Add(math.normalize((float3)sites[i]));
            p.o0 = Offset(seed, 11); p.o1 = Offset(seed, 23); p.o2 = Offset(seed, 37);
            p.o3 = Offset(seed, 41); p.o4 = Offset(seed, 53); p.ow = Offset(seed, 67);
            return p;
        }

        static float3 Offset(int seed, int salt)
        {
            uint h = math.hash(new int2(seed, salt));
            uint h2 = math.hash(new int2(salt, seed));
            uint h3 = math.hash(new int3(seed, salt, 7));
            return new float3(h & 0xFFFF, h2 & 0xFFFF, h3 & 0xFFFF) * (97f / 65535f);
        }

        static float Rand(int3 c, int seed, int salt) => (math.hash(new int4(c, seed * 31 + salt)) & 0xFFFFFF) * (1f / 16777216f);

        static float SmoothMinPositive(float a, float b, float k)
        {
            float h = math.max(k - math.abs(a - b), 0f) / k;
            return math.max(0f, math.min(a, b) - h * h * k * 0.25f);
        }

        /// <summary>Protection factor: exactly 0 inside the protected radius of any site, 1 far away.</summary>
        public static float Protection(float3 dir, in Params p)
        {
            float f = 1f;
            for (int i = 0; i < p.sites.Length; i++)
            {
                float c = math.dot(dir, p.sites[i]);
                float arc = math.acos(math.clamp(c, -1f, 1f)) * p.radius;
                if (arc >= p.protectOut) continue;
                if (arc <= p.protectIn) return 0f;
                f *= math.smoothstep(p.protectIn, p.protectOut, arc);
            }
            return f;
        }

        /// <summary>Region map weights of the five types at a direction (diagnostics / material bake).</summary>
        public static void TypeWeights(float3 dir, in Params p, out float4 w0123, out float w4)
        {
            w0123 = 0f; w4 = 0f;
            float3 q = Warp(dir, p);
            int3 cell = (int3)math.floor(q);
            float dmin = float.MaxValue;
            for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
                dmin = math.min(dmin, math.distance(q, Jitter(cell + new int3(x, y, z), p.seed)));
            float total = 0f;
            for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
            {
                int3 c = cell + new int3(x, y, z);
                float w = CellWeight(math.distance(q, Jitter(c, p.seed)), dmin, p.blend);
                int t = TypeOf(c, p);
                if (t == 0) w0123.x += w; else if (t == 1) w0123.y += w; else if (t == 2) w0123.z += w; else if (t == 3) w0123.w += w; else w4 += w;
                total += w;
            }
            if (total < 1e-6f) { w0123 = new float4(1f, 0f, 0f, 0f); w4 = 0f; return; }
            w0123 /= total; w4 /= total;
        }

        static float3 Warp(float3 dir, in Params p)
        {
            float3 q = dir * p.cellFreq;
            if (p.warp > 0f)
            {
                float3 s = q * 0.55f + p.ow;
                q += p.warp * new float3(noise.snoise(s), noise.snoise(s + 31.7f), noise.snoise(s - 17.3f));
            }
            return q;
        }

        /// <summary>Soft-Voronoi weight. Cells outside the 3x3x3 window always lie at distance >= 1.15 (jitter 0.15..0.85),
        /// so the window fade to 0 at 1.15 keeps the blend continuous when the window moves.</summary>
        static float CellWeight(float d, float dmin, float k) => math.exp(-(d - dmin) / k) * (1f - math.smoothstep(1.0f, 1.15f, d));

        static float3 Jitter(int3 c, int seed)
        {
            uint h = math.hash(new int4(c, seed));
            float3 r = new float3(h & 0x3FF, (h >> 10) & 0x3FF, (h >> 20) & 0x3FF) * (1f / 1023f);
            return (float3)c + 0.15f + 0.7f * r;
        }

        static int TypeOf(int3 c, in Params p)
        {
            float r = Rand(c, p.seed, 101);
            return r < p.cum.x ? 0 : r < p.cum.y ? 1 : r < p.cum.z ? 2 : r < p.cum.w ? 3 : 4;
        }

        /// <summary>
        /// Height change (m) to add after the mountain feature. <paramref name="baseHeight"/> is the macro height-texture
        /// height (before mountains), <paramref name="height"/> the height after mountains.
        /// </summary>
        public static float Delta(float3 dir, float baseHeight, float height, in Params p)
        {
            float land = math.smoothstep(p.landLo, p.landHi, baseHeight);
            if (land <= 0f || height < p.seaLevel) return 0f;
            float prot = Protection(dir, p);
            if (prot <= 0f) return 0f;

            // ---- region map: soft (exponential) Voronoi over jittered cells, warped borders
            float3 q = Warp(dir, p);
            int3 cell = (int3)math.floor(q);
            float dmin = float.MaxValue;
            for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
                dmin = math.min(dmin, math.distance(q, Jitter(cell + new int3(x, y, z), p.seed)));

            var cells = new FixedList512Bytes<int4>();   // significant cells: xyz cell, w = weight bits
            float total = 0f;
            float4 tw = 0f; float tw4 = 0f;
            for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
            {
                int3 c = cell + new int3(x, y, z);
                float w = CellWeight(math.distance(q, Jitter(c, p.seed)), dmin, p.blend);
                total += w;
                if (w < 1e-3f || cells.Length >= cells.Capacity) continue;
                cells.Add(new int4(c, math.asint(w)));
                int t = TypeOf(c, p);
                if (t == 0) tw.x += w; else if (t == 1) tw.y += w; else if (t == 2) tw.z += w; else if (t == 3) tw.w += w; else tw4 += w;
            }

            if (total < 1e-6f) return 0f;   // every jittered point beyond the window (practically never)
            float3 P = dir * p.radius;   // metres on the base sphere (body frame)

            // ---- per-type fields, evaluated only when the type is present here
            // Valleys and plateaus place their walls on contour lines of a noise field; the wall width in metres uses the local
            // field gradient per metre (chain rule through the domain warp), so wall slopes follow the requested angles.
            float basin = 0f, hill = 0f, valleyN = 1f, valleyG = 1f, plateauF = -1f, plateauG = 1f, bad = 0f;
            if (tw.x > 0f && p.basinDepth > 0f)
                basin = math.smoothstep(0.05f, 0.75f, noise.snoise(P / 1400f + p.o0));
            if (tw.y > 0f)
            {
                float3 h0 = P / p.hillLen + p.o1;
                float n = 0.65f * noise.snoise(h0) + 0.35f * noise.snoise(h0 * 2.03f + 7.1f);
                hill = math.smoothstep(0f, 1f, math.saturate(n * 0.65f + 0.5f));
            }
            if (tw.z > 0f)
            {
                float3 v0 = P / p.valleyLen + p.o2;
                float ws = noise.snoise(v0 * 0.45f + 5.3f, out float3 gs);
                float n = noise.snoise(v0 + 0.35f * ws, out float3 g);
                float3 gv = g + (0.35f * 0.45f) * (g.x + g.y + g.z) * gs;
                float3 gt = gv - math.dot(gv, dir) * dir;
                valleyN = math.abs(n);
                valleyG = math.max(math.length(gt), 0.5f) / p.valleyLen;   // per metre; the floor only widens (softens) walls
            }
            if (tw.w > 0f)
            {
                const float len = 900f;
                float3 m0 = P / len + p.o3;
                float ws = noise.snoise(m0 * 2.1f + 3.3f, out float3 gs);   // irregular mesa outlines (diagonal warp)
                float f = noise.snoise(m0 + 0.22f * ws, out float3 g);
                float3 gf = g + (0.22f * 2.1f) * (g.x + g.y + g.z) * gs;
                float3 gt = gf - math.dot(gf, dir) * dir;
                plateauF = f - 0.15f;                                     // > 0 inside the mesa
                plateauG = math.max(math.length(gt), 0.35f) / len;        // per metre
            }
            if (tw4 > 0f)
            {
                float3 b0 = P / p.gullyLen + p.o4;
                b0 += 0.3f * noise.snoise(b0 * 0.37f - 2.9f);
                // Ridged gullies with a rounded crest (soft |n|) so ridge tops are not knife-edged.
                float n1 = noise.snoise(b0), n2 = noise.snoise(b0 * 2.3f + 11.7f);
                float g1 = 1.08f - math.sqrt(n1 * n1 + 0.0064f);
                float g2 = 1.08f - math.sqrt(n2 * n2 + 0.0064f);
                bad = math.saturate(0.65f * g1 * g1 + 0.35f * g2 * g2);
            }

            // ---- per-cell shapes (per-cell amplitudes keep neighbouring regions distinct), blended by region weight
            float delta = 0f;
            for (int i = 0; i < cells.Length; i++)
            {
                int3 c = cells[i].xyz;
                float w = math.asfloat(cells[i].w);
                int t = TypeOf(c, p);
                float a = Rand(c, p.seed, 211), b = Rand(c, p.seed, 307), k = Rand(c, p.seed, 401);
                float s;
                if (t == 0)
                    s = -p.basinDepth * math.lerp(0.4f, 1f, a) * basin;
                else if (t == 1)
                    s = math.lerp(p.hill.x, p.hill.y, a) * hill;
                else if (t == 2)
                {
                    float u = math.saturate(1f - valleyN / (valleyG * p.valleyHalfWidth));
                    s = -math.lerp(p.valley.x, p.valley.y, a) * u * u * (3f - 2f * u);
                }
                else if (t == 3)
                {
                    int n = math.clamp((int)math.floor(math.lerp(p.steps.x, p.steps.y + 0.999f, b)), p.steps.x, p.steps.y);
                    float H = math.lerp(p.plateau.x, p.plateau.y, a);
                    float stepCap = math.max(p.quantum, math.floor(p.plateau.y / n / p.quantum) * p.quantum);   // n steps never exceed the max height
                    float step = math.clamp(math.round(H / n / p.quantum) * p.quantum, p.quantum, stepCap);
                    float tanA = math.lerp(p.cliffTan.x, p.cliffTan.y, k);
                    float riser = 1.5f * step / tanA;            // smoothstep peak slope = tan(angle)
                    float levels = math.lerp(0.08f, 0.14f, b);   // field spacing between cliff bands (benches widen where the field is flat)
                    float width = plateauG * riser;
                    s = 0f;
                    for (int j = 0; j < n; j++)
                    {
                        float f0 = j * levels;
                        s += step * math.smoothstep(f0, f0 + width, plateauF);
                    }
                }
                else
                {
                    float amp = p.badlands * math.lerp(0.6f, 1f, a);
                    float tt = bad * amp / p.quantum;
                    float fl = math.floor(tt);
                    // Soft strata benches (35 %) on the gully relief (65 %); wide smoothstep so benches never form thin spikes.
                    s = (fl + math.smoothstep(0.15f, 0.85f, tt - fl)) * p.quantum * 0.35f + bad * amp * 0.65f;
                }
                delta += w * s;
            }
            delta = delta / total * land * prot;

            if (delta > 0f) delta = math.min(delta, math.max(0f, p.ceiling - height));
            else if (delta < 0f) delta = -SmoothMinPositive(-delta, math.max(0f, height - (p.seaLevel + SeaMarginMeters)), 3f);
            return delta;
        }
    }
}
