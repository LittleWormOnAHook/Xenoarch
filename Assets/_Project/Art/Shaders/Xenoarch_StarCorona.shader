// Additive corona / prominence shell around the 3D star. Fresnel glow plus a few animated
// angular lobes. Cheap at distance via _Lod (the mesh is hidden by script when tiny).
Shader "Xenoarch/StarCorona"
{
    Properties
    {
        [HDR] _Color ("Colour (HDR)", Color) = (8, 6, 3, 1)
        _Glow ("Glow", Range(0, 8)) = 1.4
        _Lod ("Distance LOD (0=near)", Range(0, 1)) = 0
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
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _Color; float _Glow; float _Lod;
            CBUFFER_END
            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 nWS : TEXCOORD0; float3 posWS : TEXCOORD1; float3 posOS : TEXCOORD2; };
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
                return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
            }
            half4 frag(Varyings i) : SV_Target
            {
                float3 n = normalize(i.nWS);
                float3 v = normalize(GetCameraPositionWS() - i.posWS);
                float ndv = saturate(dot(n, v));
                float fres = pow(1.0 - ndv, 2.2);
                float lod = saturate(_Lod);
                float3 p = normalize(i.posOS);
                float ang = atan2(p.z, p.x);
                float t = _Time.y;
                float lobe = pow(saturate(VNoise(float2(ang * 1.3 + t * 0.15, t * 0.2)) * 1.35), 3.0);
                lobe *= 1.0 - lod;
                // Spikes slightly beyond the limb (low ndv), quiet on the face.
                float limb = saturate(1.0 - abs(ndv - 0.15) / 0.4);
                float glow = fres * 0.85 + lobe * limb * 1.6;
                float3 c = _Color.rgb * _Glow * glow * (1.0 - lod * 0.65);
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
