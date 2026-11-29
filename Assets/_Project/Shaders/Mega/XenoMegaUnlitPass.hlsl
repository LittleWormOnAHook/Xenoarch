// Xenoarch Mega Unlit - forward pass. Shares XenoMegaInput (same UnityPerMaterial layout as Mega Lit, so it batches
// with the SRP Batcher and supports DOTS instancing) and reuses the Mega Lit shadow / depth / motion / meta passes.
#ifndef XENO_MEGA_UNLIT_PASS_INCLUDED
#define XENO_MEGA_UNLIT_PASS_INCLUDED

#include "XenoMegaSurface.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ShaderVariablesFunctions.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif
#if defined(_XM_SOFTFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#endif

struct Varyings
{
    float2 uv          : TEXCOORD0;
    float3 positionWS  : TEXCOORD1;
    float3 normalWS    : TEXCOORD2;
    half4  color       : TEXCOORD3;
    half   fogFactor   : TEXCOORD4;
    float4 positionCS  : SV_POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

Varyings XMUnlitVertex(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
    positionWS = XMDeformWS(positionWS, input.positionOS.xyz, normalWS, input.color, _TimeParameters.x);
    output.positionCS = TransformWorldToHClip(positionWS);
    output.uv = XM_TRANSFORM_UV(input.texcoord);
    output.positionWS = positionWS;
    output.normalWS = normalWS;
    output.color = input.color;
#if !defined(_FOG_FRAGMENT)
    output.fogFactor = ComputeFogFactor(output.positionCS.z);
#endif
    return output;
}

void XMUnlitFragment(
    Varyings input
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    float3 normalWS = normalize(input.normalWS);
    XMClip(input.uv, input.positionWS, normalWS);
#ifdef LOD_FADE_CROSSFADE
    LODFadeCrossFade(input.positionCS);
#endif

#if defined(_XM_TRIPLANAR)
    XMTriplanar tri = XMGetTriplanar(input.positionWS, normalWS);
    half4 base = XM_TRI_SAMPLE(_BaseMap, sampler_BaseMap, tri);
#else
    half4 base = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
#endif
    half3 color = base.rgb * _BaseColor.rgb * lerp(1.0, input.color.rgb, _VertexColorTint);
    half alpha = base.a * _BaseColor.a * lerp(1.0, input.color.a, _VertexColorTint);

#if defined(_EMISSION)
    color += SAMPLE_TEXTURE2D(_EmissionMap, sampler_XMTrilinearRepeat, input.uv).rgb * _EmissionColor.rgb;
#endif
    half3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
#if defined(_XM_RIM)
    half rim = pow(1.0 - saturate(abs(dot(normalWS, viewDirWS))), max(_RimPower, 0.01));
    color += _RimColor.rgb * rim;
    alpha = saturate(alpha + rim * _RimColor.a);
#endif
#if defined(_XM_DISSOLVE)
    half dn = XMDissolveNoise(input.uv, input.positionWS);
    color += _DissolveEdgeColor.rgb * (1.0 - saturate((dn - _Dissolve) / max(_DissolveEdgeWidth, 1e-3))) * step(0.001, _Dissolve);
#endif
#if defined(_XM_SOFTFADE)
    {
        float2 ssuv = GetNormalizedScreenSpaceUV(input.positionCS);
        float sceneEye = LinearEyeDepth(SampleSceneDepth(ssuv), _ZBufferParams);
        float fragEye = LinearEyeDepth(input.positionCS.z, _ZBufferParams);
        alpha *= saturate((sceneEye - fragEye) / max(_SoftFadeDistance, 1e-3));
    }
#endif
#if defined(_ALPHAPREMULTIPLY_ON)
    color *= alpha;
#endif

    float fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
    color = MixFog(color, fogCoord);
    outColor = half4(color, OutputAlpha(alpha, IsSurfaceTypeTransparent(_Surface)));
#ifdef _WRITE_RENDERING_LAYERS
    outRenderingLayers = EncodeMeshRenderingLayer();
#endif
}

#endif
