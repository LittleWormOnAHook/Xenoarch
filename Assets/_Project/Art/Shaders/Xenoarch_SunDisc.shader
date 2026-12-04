// Sun for SunDirector (parked / surface view, where the 3D star is not drawn): an additive camera-facing quad
// (_QuadScale disc radii half-width) with a limb-darkened white-hot HDR disc, mottled granulation, then the same
// smooth analytic corona and looping prominence arches as Xenoarch/StarCorona. Depth-tested, so hull / terrain
// hides it. The corona carries its own brightness (the cockpit grade clamps bloom). _Color is the HDR disc colour.
Shader "Xenoarch/SunDisc"
{
    Properties
    {
        [HDR] _Color ("Colour (HDR)", Color) = (24, 23, 21, 1)
        _Glow ("Corona strength", Range(0, 4)) = 1
        _Granulation ("Granulation", Range(0, 2)) = 1
        _QuadScale ("Quad half-width in disc radii", Range(2, 20)) = 7
    }
    SubShader
    {
        Tags { "Queue"="Transparent-50" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Blend One One
        ZWrite Off
        Cull Off
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _Color; float _Glow; float _Granulation; float _QuadScale;
            CBUFFER_END
            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };
            Varyings vert(Attributes i) { Varyings o; o.positionCS = TransformObjectToHClip(i.positionOS.xyz); o.uv = i.uv; return o; }

            float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float VNoise(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash(i), b = Hash(i + float2(1, 0)), c = Hash(i + float2(0, 1)), d = Hash(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }
            float Fbm(float2 p)
            {
                float s = 0, a = 0.5;
                [unroll] for (int n = 0; n < 4; n++) { s += VNoise(p) * a; p = p * 2.03 + 17.1; a *= 0.5; }
                return s;
            }
            // Cool stars stay yellow / red, hot stars stay blue: only the red-heavy ones shift toward orange.
            float3 WarmShift(float3 tint)
            {
                return lerp(float3(1, 1, 1), float3(1.0, 0.82, 0.28), saturate((tint.r - tint.b) * 2.0 + 0.15));
            }
            // Smooth, always-positive radial glow (r in star radii). Chromosphere + inner glow + wide corona.
            float GlowProfile(float u)
            {
                u = max(u, 0.0);
                return exp(-u * 9.0) + exp(-u * 2.4) * 0.5 + exp(-u * 0.6) * 0.12;
            }
            // One ring of looping prominence arches rising off the limb and falling back.
            // ang: angle around the star, u: height above the limb (star radii), thMin: min line width (pixel footprint).
            float Arcs(float ang, float u, float t, float S, float hMin, float hMax, float seed, float rot, float thMin)
            {
                float cellW = 6.2831853 / S;
                float a = ang + t * rot;
                float baseCell = floor(a / cellW);
                float acc = 0.0;
                [unroll] for (int j = -1; j <= 1; j++)
                {
                    float k = baseCell + j;
                    float kk = fmod(k + S * 8.0, S);
                    float h1 = Hash(float2(kk, seed));
                    float h2 = Hash(float2(kk * 1.7 + 3.1, seed + 5.3));
                    float ph = t / lerp(16.0, 34.0, h2) + h1;
                    float epoch = floor(ph);
                    float phase = frac(ph);
                    float2 sd = float2(kk + epoch * 13.37, seed + 17.0);
                    float present = step(0.3, Hash(sd));
                    float hh = lerp(hMin, hMax, Hash(sd + 7.7));
                    float hw = lerp(0.55, 0.95, Hash(sd + 3.3)) * hh + 0.05;
                    float center = (k + 0.5) * cellW + (Hash(sd + 9.1) - 0.5) * 0.6 * cellW;
                    float xn = (a - center) / hw;
                    float life = pow(saturate(sin(3.14159265 * phase)), 1.3);
                    float hcur = hh * lerp(0.3, 1.0, smoothstep(0.0, 0.55, phase));
                    float ridge = pow(saturate(1.0 - xn * xn), 0.7) * hcur * (1.0 + 0.07 * sin(xn * 8.0 + t * 0.6 + h1 * 6.0));
                    float th = max(0.028 + 0.10 * hcur, thMin);
                    float d = u - ridge;
                    float core = exp(-(d * d) / (th * th));
                    float d2 = d - 0.035 * hcur * (0.5 + 0.5 * sin(xn * 5.0 + h1 * 9.0));
                    float strand = exp(-(d2 * d2) / (th * th * 0.6)) * 0.6;
                    float sheet = exp(-(d * d) / (th * th * 40.0)) * 0.18;
                    float env = 0.55 + 0.45 * (1.0 - xn * xn);
                    float edge = 1.0 - smoothstep(0.85, 1.0, abs(xn));
                    acc += present * life * env * edge * (core + strand + sheet);
                }
                return acc;
            }

            // Short, thicker flame tongues at the limb. They lean and whip over time, then taper out.
            float Tails(float ang, float u, float t, float S, float hMin, float hMax, float seed, float rot, float thMin)
            {
                float cellW = 6.2831853 / S;
                float a = ang + t * rot;
                float baseCell = floor(a / cellW);
                float acc = 0.0;
                [unroll] for (int j = -1; j <= 1; j++)
                {
                    float k = baseCell + j;
                    float kk = fmod(k + S * 8.0, S);
                    float h1 = Hash(float2(kk, seed));
                    float h2 = Hash(float2(kk * 1.7 + 3.1, seed + 5.3));
                    float ph = t / lerp(6.0, 14.0, h2) + h1;
                    float epoch = floor(ph);
                    float phase = frac(ph);
                    float2 sd = float2(kk + epoch * 13.37, seed + 17.0);
                    float present = step(0.22, Hash(sd));
                    float hh = lerp(hMin, hMax, Hash(sd + 7.7));
                    float lean = 0.35 * sin(t * 3.1 + h1 * 6.2831853);
                    float center = (k + 0.5) * cellW + (Hash(sd + 9.1) - 0.5) * 0.45 * cellW;
                    float hw = lerp(0.35, 0.7, Hash(sd + 3.3)) * hh + 0.03;
                    float xn = (a - center) / hw + lean * saturate(u / max(hh, 1e-4));
                    float life = pow(saturate(sin(3.14159265 * phase)), 0.85);
                    float hcur = hh * lerp(0.45, 1.0, smoothstep(0.0, 0.4, phase));
                    float shape = saturate(1.0 - abs(xn));
                    float ridge = hcur * pow(shape, 0.55) * (1.0 + 0.18 * sin(t * 5.5 + h1 * 8.0));
                    float along = saturate(1.0 - u / max(ridge, 1e-4));
                    float th = max(0.040 + 0.14 * hcur * along, thMin);
                    float core = exp(-pow(max(u, 0.0) / max(ridge, 1e-4), 1.6) * 3.2) * shape;
                    float tip = exp(-pow(abs(u - ridge), 2.0) / (th * th)) * 0.7 * shape;
                    acc += present * life * along * (core + tip);
                }
                return acc;
            }
            half4 frag(Varyings i) : SV_Target
            {
                float2 q = i.uv - 0.5;
                float r = length(q) * 2.0 * _QuadScale;           // in disc radii; the quad edge is r = _QuadScale
                float u = r - 1.0;
                float pxr = fwidth(r);
                float edge = pxr + 0.02;
                float lod = saturate(pxr * 6.0);                  // 1 = tiny on screen
                float disc = 1.0 - smoothstep(1.0 - edge, 1.0 + edge, r);
                float mu = sqrt(saturate(1.0 - r * r));
                float limb = 1.0 - 0.55 * (1.0 - mu);

                float intensity = max(max(_Color.r, _Color.g), max(_Color.b, 1e-3));
                float3 tint = _Color.rgb / intensity;
                float3 warm = tint * WarmShift(tint);
                float3 hot = lerp(tint, float3(1, 1, 1), 0.65);

                float t = _Time.y;
                float gran = 1.0;
                if (disc > 0.001 && lod < 0.95)
                {
                    float2 p = q * 2.0 * _QuadScale * lerp(11.0, 4.0, lod);
                    float n1 = Fbm(p + float2(t * 0.06, t * 0.028));
                    float n2 = lod < 0.65 ? Fbm(p * 2.3 - float2(t * 0.09, -t * 0.04)) : 0.5;
                    gran = lerp(0.72, 1.22, n1) * lerp(0.92, 1.12, n2);
                    gran = lerp(1.0, gran, _Granulation * (1.0 - lod));
                }
                // White-hot centre, yellow-orange limb.
                float3 discCol = lerp(warm, hot, pow(mu, 1.4)) * intensity * limb * gran;

                float glow = _Glow * 3.2;
                float fade = 1.0 - smoothstep(_QuadScale * 0.45, _QuadScale, r);
                float3 col = lerp(hot, warm, saturate(max(u, 0.0) * 1.6));
                float3 halo = col * GlowProfile(u) * fade * glow;

                float arcAmt = 1.0 - smoothstep(0.08, 0.25, pxr);
                if (arcAmt > 0.001 && u > -0.05 && u < 0.6)
                {
                    float ang = atan2(q.y, q.x);
                                        float thMin = pxr * 0.8;
                    float loops = Arcs(ang, u, t, 8.0, 0.06, 0.32, 1.0, 0.004, thMin);
                    float tails = Tails(ang, u, t, 14.0, 0.04, 0.16, 3.0, 0.018, thMin);
                    float loopFade = 1.0 - smoothstep(0.38, 0.55, u);
                    float tailFade = 1.0 - smoothstep(0.18, 0.28, u);
                    halo += warm * (loops * 0.7 * loopFade + tails * 1.15 * tailFade) * glow * 0.9 * arcAmt * fade;
                }
                float3 c = discCol * disc + halo * (1.0 - disc);
                c *= 1.0 + (Hash(i.positionCS.xy) - 0.5) * 0.04;
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
