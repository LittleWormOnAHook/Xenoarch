// Sun disc + animated plasma / corona for SunDirector: an additive camera-facing quad 10 disc
// diameters wide, placed far along the sun direction (depth-tested, so the hull / terrain hides it).
// Limb-darkened HDR disc with scrolling granulation and a few prominence lobes so bloom picks it up.
// Cheap when the disc is small on screen (fwidth LOD).
Shader "Xenoarch/SunDisc"
{
    Properties
    {
        [HDR] _Color ("Colour (HDR)", Color) = (24, 23, 21, 1)
        _Glow ("Corona strength", Range(0, 4)) = 1
        _Granulation ("Granulation", Range(0, 2)) = 1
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
                float4 _Color; float _Glow; float _Granulation;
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

            half4 frag(Varyings i) : SV_Target
            {
                float r = length(i.uv - 0.5) * 10.0;            // in disc radii (quad = 10 diameters -> edge at r = 5)
                float edge = fwidth(r) + 0.02;
                float lod = saturate(fwidth(r) * 6.0);          // 1 = tiny on screen
                float disc = 1 - smoothstep(1 - edge, 1 + edge, r);
                float mu = sqrt(saturate(1 - r * r));
                float limb = 1 - 0.55 * (1 - mu);

                float t = _Time.y;
                float gran = 1;
                if (disc > 0.001 && lod < 0.95)
                {
                    float2 p = (i.uv - 0.5) * lerp(22.0, 8.0, lod);
                    float n1 = Fbm(p + float2(t * 0.06, t * 0.028));
                    float n2 = lod < 0.65 ? Fbm(p * 2.3 - float2(t * 0.09, -t * 0.04)) : 0.5;
                    gran = lerp(0.72, 1.22, n1) * lerp(0.92, 1.12, n2);
                    gran = lerp(1, gran, _Granulation * (1 - lod));
                }

                // Prominence lobes just outside the limb (skip when the disc is a pinpoint).
                float pr = 0;
                if (lod < 0.75 && r > 0.9 && r < 2.4)
                {
                    float ang = atan2(i.uv.y - 0.5, i.uv.x - 0.5);
                    float lobe = pow(saturate(Fbm(float2(ang * 1.15 + t * 0.12, t * 0.18)) * 1.25), 3.2);
                    lobe *= lerp(0.35, 1.0, VNoise(float2(ang * 2.7 - t * 0.35, floor(t * 0.4))));
                    float reach = lerp(0.05, 0.55, lobe);
                    float along = saturate(1 - abs(r - (1.0 + reach * 0.55)) / (reach * 1.1 + 0.04));
                    pr = along * lobe * _Glow * (1 - lod);
                }

                float corona = (exp(-max(r - 1, 0) * 2.6) * 0.05 + exp(-r * 0.8) * 0.012) * _Glow * saturate((5 - r) / 1.5);
                float3 c = _Color.rgb * (disc * limb * gran + corona * (1 - disc) + pr * float3(1.1, 0.7, 0.25) * (1 - disc));
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
