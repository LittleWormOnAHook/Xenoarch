// Camera-facing glow billboard for the in-system 3D star (SpaceStarVisual). Analytic radial falloff that
// reaches exactly zero at the quad edge (no shell edge, no banding), a white-hot HDR core fading to a warm
// orange corona, and procedural looping prominence arches. Carries its own HDR brightness so it reads without
// bloom (the cockpit grade clamps bloom). Radius is measured by view-ray impact parameter, so the glow lines
// up with the photosphere sphere's silhouette even from close up. Tinted by the star colour (_Color).
Shader "Xenoarch/StarCorona"
{
    Properties
    {
        _Color ("Star tint", Color) = (1, 0.93, 0.8, 1)
        _Glow ("Glow strength (HDR)", Range(0, 12)) = 3.2
        _Prominence ("Prominence arches", Range(0, 3)) = 1
        _QuadScale ("Quad half-width in star radii", Range(2, 20)) = 7
    }
    SubShader
    {
        Tags { "Queue"="Transparent-40" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Blend One One
        ZWrite Off
        ZTest LEqual
        Cull Off
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _Color; float _Glow; float _Prominence; float _QuadScale;
            CBUFFER_END
            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 posWS : TEXCOORD1; };
            Varyings vert(Attributes i)
            {
                Varyings o;
                VertexPositionInputs vp = GetVertexPositionInputs(i.positionOS.xyz);
                o.positionCS = vp.positionCS;
                o.posWS = vp.positionWS;
                o.uv = i.uv;
                return o;
            }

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
                float rPlane = length(q) * 2.0 * _QuadScale;
                float4x4 m = GetObjectToWorldMatrix();
                float3 center = float3(m._m03, m._m13, m._m23);
                float effR = max(length(float3(m._m00, m._m10, m._m20)) / (2.0 * _QuadScale), 1e-5);
                float3 cam = GetCameraPositionWS();
                float3 toC = center - cam;
                float d = max(length(toC), 1e-5);
                float3 vdir = normalize(i.posWS - cam);
                float cosT = dot(vdir, toC / d);
                float r = d * sqrt(saturate(1.0 - cosT * cosT)) / effR;   // impact parameter in star radii
                float u = r - 1.0;

                float3 tint = _Color.rgb;
                float3 warm = tint * WarmShift(tint);
                float3 hot = lerp(tint, float3(1, 1, 1), 0.65);
                float fade = 1.0 - smoothstep(_QuadScale * 0.45, _QuadScale, rPlane);
                float3 col = lerp(hot, warm, saturate(max(u, 0.0) * 1.6));
                float3 c = col * GlowProfile(u) * fade * _Glow;

                float pxr = fwidth(r);
                float arcAmt = 1.0 - smoothstep(0.08, 0.25, pxr);
                if (arcAmt > 0.001 && u > -0.05 && u < 0.6)
                {
                    float ang = atan2(q.y, q.x);
                    float t = _Time.y;
                                        float thMin = pxr * 0.8;
                    float loops = Arcs(ang, u, t, 8.0, 0.06, 0.32, 1.0, 0.004, thMin);
                    float tails = Tails(ang, u, t, 14.0, 0.04, 0.16, 3.0, 0.018, thMin);
                    float loopFade = 1.0 - smoothstep(0.38, 0.55, u);
                    float tailFade = 1.0 - smoothstep(0.18, 0.28, u);
                    c += warm * (loops * 0.7 * loopFade + tails * 1.15 * tailFade) * _Prominence * _Glow * 0.9 * arcAmt * fade;
                }
                c *= 1.0 + (Hash(i.positionCS.xy) - 0.5) * 0.04;
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
