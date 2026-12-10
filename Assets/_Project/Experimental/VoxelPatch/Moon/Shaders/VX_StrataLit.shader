// EXPERIMENTAL (Phase 2 geology, 10 Dec 2026). Debug view of the voxel geology classes on the pit ground; replaces nothing.
// Digger's mesher turns each vertex's voxel texture bits (the geology class, VoxelPatchGeology) into one-hot "splat controls":
//   TEXCOORD2 = classes 0..3 (spoil, regolith, sediment, basalt), TEXCOORD3.x = class 4 (iron ore).
// Same clip and rim tuck as Xenoarch/Experimental/Mega Lit DigClip (VX_DigMask.hlsl), so it draws only on dug ground. Toggled by
// VoxelPatchMoonDigField (key F7 or the "strataView" field). No depth/shadow-caster pass: it is a debug view only.
Shader "Xenoarch/Experimental/VoxelPatch Strata"
{
    Properties
    {
        _Brightness("Brightness", Range(0.5, 2)) = 1
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #define VX_DIGMASK_LOAD
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_DigMask.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Brightness;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 classLo    : TEXCOORD2;   // weights of classes 0..3
                float4 classHi    : TEXCOORD3;   // weights of classes 4..7
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float4 classLo    : TEXCOORD2;
                float4 classHi    : TEXCOORD3;
            };

            Varyings Vert(Attributes i)
            {
                Varyings o;
                float3 pws = TransformObjectToWorld(i.positionOS);
                pws = VX_DigTuckWS(pws);
                o.positionWS = pws;
                o.positionCS = TransformWorldToHClip(pws);
                o.normalWS = TransformObjectToWorldNormal(i.normalOS);
                o.classLo = i.classLo;
                o.classHi = i.classHi;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                VX_DigClipVoxel(i.positionWS);
                // 0 spoil grey, 1 regolith tan, 2 sediment brown, 3 basalt blue-black, 4 iron ore orange.
                float3 c0 = float3(0.50, 0.50, 0.52), c1 = float3(0.85, 0.72, 0.45), c2 = float3(0.52, 0.30, 0.17),
                       c3 = float3(0.10, 0.14, 0.26), c4 = float3(1.00, 0.35, 0.05);
                float sum = dot(i.classLo, 1.0) + i.classHi.x;
                float3 albedo = (i.classLo.x * c0 + i.classLo.y * c1 + i.classLo.z * c2 + i.classLo.w * c3 + i.classHi.x * c4) / max(sum, 1e-4);
                if (sum < 0.5) albedo = float3(1, 0, 1);   // no class data on this vertex (undug terrain edge): magenta
                float3 n = normalize(i.normalWS);
                Light l = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                float3 lit = albedo * (l.color * (saturate(dot(n, l.direction)) * l.shadowAttenuation) + SampleSH(n));
                return half4(lit * _Brightness, 1);
            }
            ENDHLSL
        }
    }
}