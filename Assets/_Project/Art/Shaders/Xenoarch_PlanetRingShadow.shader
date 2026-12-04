// Soft ring shadow on the planet: a thin shell just above the planet surface that darkens points whose ray to the sun
// crosses the ring plane inside the ring (opacity read from the same radial profile texture). Object space = ring space
// (the shell is a child of the ring object, centred on the planet), so the ring plane is y = 0.
Shader "Xenoarch/Space/PlanetRingShadow"
{
    Properties
    {
        [NoScaleOffset] _RingTex ("Ring profile (rgb albedo, a opacity)", 2D) = "white" {}
        _PlanetRadius ("Planet radius (ring-space units)", Float) = 1000
        _InnerRadius ("Ring inner radius", Float) = 1240
        _OuterRadius ("Ring outer radius", Float) = 2430
        _Strength ("Shadow strength", Range(0, 1)) = 0.8
    }
    SubShader
    {
        Tags { "Queue"="Transparent-10" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Name "RingShadow"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_RingTex); SAMPLER(sampler_RingTex);
            CBUFFER_START(UnityPerMaterial)
                float _PlanetRadius; float _InnerRadius; float _OuterRadius; float _Strength;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 posOS : TEXCOORD0; float3 posWS : TEXCOORD1; };

            Varyings vert(Attributes i)
            {
                Varyings o;
                VertexPositionInputs p = GetVertexPositionInputs(i.positionOS.xyz);
                o.positionCS = p.positionCS; o.posWS = p.positionWS; o.posOS = i.positionOS.xyz;
                return o;
            }

            float RingOpacity(float r)
            {
                float u = (r - _InnerRadius) / max(_OuterRadius - _InnerRadius, 1e-3);
                if (u <= 0 || u >= 1) return 0;
                return SAMPLE_TEXTURE2D_LOD(_RingTex, sampler_RingTex, float2(u, 0.5), 0).a;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 n = normalize(i.posOS);                          // outward normal (sphere centred on the origin)
                float3 pR = n * _PlanetRadius;
                Light L = GetMainLight();
                float3 lOS = normalize(mul((float3x3)unity_WorldToObject, normalize(L.direction)));
                float ndl = dot(n, lOS);
                if (ndl <= 0 || abs(lOS.y) < 1e-4) return half4(0, 0, 0, 0);
                float t = -pR.y / lOS.y;                                // ray to the sun meets the ring plane
                if (t <= 0) return half4(0, 0, 0, 0);
                float3 hit = pR + t * lOS;
                float r = length(hit.xz);
                float soft = _PlanetRadius * 0.004;                     // blur the profile a little for a soft shadow edge
                float o = (RingOpacity(r) * 2 + RingOpacity(r - soft) + RingOpacity(r + soft)) * 0.25;
                float3 nWS = normalize(mul((float3x3)unity_ObjectToWorld, n));
                float3 v = normalize(GetWorldSpaceViewDir(i.posWS));
                float limb = smoothstep(0.06, 0.3, dot(nWS, v));        // no dark sliver at the planet's edge
                float a = o * _Strength * smoothstep(0.0, 0.25, ndl) * limb;
                return half4(0.01, 0.008, 0.006, a);
            }
            ENDHLSL
        }
    }
}