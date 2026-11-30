// HDR unlit photosphere for the in-system 3D star (SpaceSystemBuilder). Scrolling granulation,
// limb darkening, and a distance LOD so a distant star stays a cheap bright disc.
Shader "Xenoarch/StarPlasma"
{
    Properties
    {
        [HDR] _Color ("Colour (HDR)", Color) = (8, 7.2, 5.5, 1)
        _Brightness ("Brightness", Range(0.1, 40)) = 8
        _Granulation ("Granulation", Range(0, 2)) = 1
        _Lod ("Distance LOD (0=near)", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        ZWrite On
        Cull Back
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _Color; float _Brightness; float _Granulation; float _Lod;
            CBUFFER_END
            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 posOS : TEXCOORD0; float3 nWS : TEXCOORD1; float3 posWS : TEXCOORD2; };
            Varyings vert(Attributes i)
            {
                Varyings o;
                o.posOS = i.positionOS.xyz;
                VertexPositionInputs vp = GetVertexPositionInputs(i.positionOS.xyz);
                o.positionCS = vp.positionCS;
                o.posWS = vp.positionWS;
                o.nWS = TransformObjectToWorldNormal(i.normalOS);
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
                [unroll] for (int n = 0; n < 3; n++) { s += VNoise(p) * a; p = p * 2.05 + 11.3; a *= 0.5; }
                return s;
            }
            half4 frag(Varyings i) : SV_Target
            {
                float3 n = normalize(i.nWS);
                float3 v = normalize(GetCameraPositionWS() - i.posWS);
                float mu = saturate(dot(n, v));
                float limb = 0.45 + 0.55 * mu;

                float gran = 1;
                float lod = saturate(_Lod);
                if (lod < 0.92)
                {
                    float3 p = normalize(i.posOS);
                    float t = _Time.y;
                    // Slow wrap around the sphere, plus a second layer when close.
                    float2 uv = float2(atan2(p.z, p.x) * 1.59155 + t * 0.018, p.y * 6.0 + t * 0.01);
                    float n1 = Fbm(uv * lerp(3.5, 1.2, lod));
                    gran = lerp(0.7, 1.25, n1);
                    if (lod < 0.55)
                    {
                        float n2 = Fbm(uv * 7.0 - t * 0.04);
                        gran *= lerp(0.9, 1.14, n2);
                    }
                    gran = lerp(1, gran, _Granulation * (1 - lod));
                }
                float3 c = _Color.rgb * _Brightness * limb * gran;
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
