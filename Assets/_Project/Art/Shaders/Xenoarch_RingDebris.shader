// Ring debris (ice / rock chunks): GPU-instanced, flat-ish shaded by the URP main light, darkened inside the planet's
// shadow. Instances are drawn with Graphics.RenderMeshInstanced by PlanetRingDebris; colour comes from the material
// (separate ice and rock materials). _PlanetPos (world xyz) / radius (w) are set per frame for the shadow test.
Shader "Xenoarch/Space/RingDebris"
{
    Properties
    {
        _Color ("Tint", Color) = (0.5, 0.5, 0.5, 1)
        _Ambient ("Ambient", Range(0, 0.2)) = 0.025
        _Exposure ("Exposure", Range(0, 4)) = 1.3
        _Rough ("Surface grain", Range(0, 1)) = 0.5
        _PlanetPos ("Planet centre (ws) + radius", Vector) = (0, 0, 0, 1)
        _ShadowSoft ("Shadow softness (planet radii)", Range(0.001, 0.1)) = 0.02
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Name "Debris"
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Color; float _Ambient; float _Exposure; float _Rough; float4 _PlanetPos; float _ShadowSoft;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float3 nWS : TEXCOORD0; float3 posWS : TEXCOORD1; float3 posOS : TEXCOORD2; UNITY_VERTEX_INPUT_INSTANCE_ID };

            Varyings vert(Attributes i)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                VertexPositionInputs p = GetVertexPositionInputs(i.positionOS.xyz);
                o.positionCS = p.positionCS; o.posWS = p.positionWS; o.posOS = i.positionOS.xyz;
                o.nWS = TransformObjectToWorldNormal(i.normalOS);
                return o;
            }

            float hash13(float3 p) { p = frac(p * 0.1031); p += dot(p, p.zyx + 31.32); return frac((p.x + p.y) * p.z); }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                float3 n = normalize(i.nWS);
                Light L = GetMainLight();
                float3 l = normalize(L.direction);
                float grain = lerp(1, 0.7 + 0.6 * hash13(floor(i.posOS * 9.0)), _Rough);
                float ndl = saturate(dot(n, l));
                // planet shadow (world space sphere test)
                float3 c = _PlanetPos.xyz;
                float R = max(_PlanetPos.w, 1e-3);
                float3 q = i.posWS - c;
                float b = dot(q, l);
                float closest = sqrt(max(dot(q, q) - b * b, 0));
                float shadow = b < 0 ? smoothstep(R * (1 - _ShadowSoft), R * (1 + _ShadowSoft), closest) : 1;
                float3 col = _Color.rgb * grain * (ndl * shadow * L.color * _Exposure + _Ambient);
                return half4(col, 1);
            }
            ENDHLSL
        }
    }
}