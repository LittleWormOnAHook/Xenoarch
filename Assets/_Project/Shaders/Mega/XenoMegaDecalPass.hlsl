// Xenoarch Mega Decal - URP Decal Projector passes (DBuffer, screen-space, forward emissive), hand-written.
// Projection maths follows URP 17.4 ShaderPassDecal.hlsl / DecalPass.template so it works with DecalProjector.
#ifndef XENO_MEGA_DECAL_PASS_INCLUDED
#define XENO_MEGA_DECAL_PASS_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DecalInput.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_ST;
    half4 _BaseColor;
    half4 _EmissionColor;
    half _DecalOpacity;
    half _NormalStrength;
    half _NormalBlend;
    half _Metallic;
    half _Smoothness;
    half _OcclusionStrength;
    half _MAOSOpacity;
    half _WearBreakup;
    half _WearBreakupScale;
    half _EdgeFade;
    float _DrawOrder;
    float _DecalMeshBiasType;
    float _DecalMeshDepthBias;
    float _DecalMeshViewBias;
CBUFFER_END

UNITY_INSTANCING_BUFFER_START(Decal)
    UNITY_DEFINE_INSTANCED_PROP(half4x4, _NormalToWorld)
    UNITY_DEFINE_INSTANCED_PROP(float, _DecalLayerMaskFromDecal)
UNITY_INSTANCING_BUFFER_END(Decal)

TEXTURE2D(_BaseMap);      SAMPLER(sampler_BaseMap);
TEXTURE2D(_BumpMap);
TEXTURE2D(_MaskMap);      // R metal, G AO, A smoothness
TEXTURE2D(_EmissionMap);

float XMDecalHash(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

float XMDecalNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(XMDecalHash(i), XMDecalHash(i + float2(1, 0)), u.x),
                lerp(XMDecalHash(i + float2(0, 1)), XMDecalHash(i + float2(1, 1)), u.x), u.y);
}

struct Attributes
{
    float4 positionOS : POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct Varyings
{
    float4 positionCS : SV_POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

Varyings XMDecalVertex(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
    return output;
}

// Reconstructs the receiving surface from the depth buffer, clips to the projector box and builds the decal surface.
void XMDecalSurface(float4 positionCS, out DecalSurfaceData sd, out float3 positionWS)
{
#if UNITY_REVERSED_Z
    float depth = LoadSceneDepth(positionCS.xy);
#else
    float depth = lerp(UNITY_NEAR_CLIP_VALUE, 1, LoadSceneDepth(positionCS.xy));
#endif
    float2 positionSS = positionCS.xy * _ScreenSize.zw;
    positionWS = ComputeWorldSpacePosition(positionSS, depth, UNITY_MATRIX_I_VP);

    float3 positionDS = TransformWorldToObject(positionWS) * float3(1.0, -1.0, 1.0);
    clip(0.5 - Max3(abs(positionDS.x), abs(positionDS.y), abs(positionDS.z)));

    half4x4 normalToWorld = UNITY_ACCESS_INSTANCED_PROP(Decal, _NormalToWorld);
    half fade = saturate(normalToWorld[0][3]);
    float2 uv = (positionDS.xz + 0.5) * float2(normalToWorld[3][0], normalToWorld[3][1]) + float2(normalToWorld[3][2], normalToWorld[3][3]);
    float2 boxUV = positionDS.xz + 0.5;
    uv = uv * _BaseMap_ST.xy + _BaseMap_ST.zw;

    half4 base = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv) * _BaseColor;
    half alpha = base.a * _DecalOpacity * fade;
    // soft fade near the box faces (projection depth and sides) so decals do not end in a hard line
    half3 edge = saturate((0.5 - abs(positionDS)) / max(_EdgeFade, 1e-3));
    alpha *= edge.x * edge.y * edge.z;
    // procedural wear breakup: erodes the decal like old paint / stencils
    half n = XMDecalNoise(boxUV * _WearBreakupScale) * 0.7 + XMDecalNoise(boxUV * _WearBreakupScale * 3.7) * 0.3;
    alpha *= smoothstep(_WearBreakup, _WearBreakup + 0.15, n * 0.85 + 0.15);

    ZERO_INITIALIZE(DecalSurfaceData, sd);
    sd.baseColor = half4(base.rgb, alpha);
#if defined(_MATERIAL_AFFECTS_NORMAL)
    half3 nTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BaseMap, uv), _NormalStrength);
    sd.normalWS = half4(normalize(mul((half3x3)normalToWorld, nTS)), alpha * _NormalBlend);
#else
    sd.normalWS = half4(normalize(normalToWorld[2].xyz), 0.0);
#endif
    half4 m = SAMPLE_TEXTURE2D(_MaskMap, sampler_BaseMap, uv);
    sd.metallic = m.r * _Metallic;
    sd.occlusion = lerp(1.0, m.g, _OcclusionStrength);
    sd.smoothness = m.a * _Smoothness;
    sd.MAOSAlpha = alpha * _MAOSOpacity;
#if defined(_MATERIAL_AFFECTS_EMISSION)
    sd.emissive = SAMPLE_TEXTURE2D(_EmissionMap, sampler_BaseMap, uv).rgb * _EmissionColor.rgb * fade;
#endif
}

// ------------------------------------------------------------------------------------------------ DBuffer
#if defined(XM_DECAL_DBUFFER)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DBuffer.hlsl"

void XMDecalDBufferFragment(Varyings input, OUTPUT_DBUFFER(outDBuffer))
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    DecalSurfaceData sd; float3 positionWS;
    XMDecalSurface(input.positionCS, sd, positionWS);
    ENCODE_INTO_DBUFFER(sd, outDBuffer);
}
#endif

// ------------------------------------------------------------------------------------------------ Screen space (lit)
#if defined(XM_DECAL_SCREENSPACE)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/NormalReconstruction.hlsl"

half4 XMDecalScreenSpaceFragment(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    DecalSurfaceData sd; float3 positionWS;
    XMDecalSurface(input.positionCS, sd, positionWS);

    half3 normalWS = ReconstructNormalDerivative(input.positionCS.xy);
#if defined(_MATERIAL_AFFECTS_NORMAL)
    normalWS = normalize(lerp(normalWS, sd.normalWS.xyz, sd.normalWS.w));
#endif
    InputData inputData = (InputData)0;
    inputData.positionWS = positionWS;
    inputData.normalWS = normalWS;
    inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(positionWS);
    inputData.shadowCoord = TransformWorldToShadowCoord(positionWS);
    inputData.fogCoord = InitializeInputDataFog(float4(positionWS, 1.0), ComputeFogFactor(TransformWorldToHClip(positionWS).z));
    inputData.bakedGI = SampleSH(normalWS);
    inputData.normalizedScreenSpaceUV = input.positionCS.xy * _ScreenSize.zw;
    inputData.shadowMask = half4(1, 1, 1, 1);

    SurfaceData s = (SurfaceData)0;
    s.albedo = sd.baseColor.rgb;
    s.metallic = saturate(sd.metallic);
    s.smoothness = saturate(sd.smoothness);
    s.occlusion = sd.occlusion;
    s.emission = sd.emissive;
    s.alpha = saturate(sd.baseColor.a);
    s.normalTS = half3(0, 0, 1);
    s.clearCoatSmoothness = 1;

    half4 color = UniversalFragmentPBR(inputData, s);
    color.rgb = MixFog(color.rgb, inputData.fogCoord);
    return half4(color.rgb, s.alpha);
}
#endif

// ------------------------------------------------------------------------------------------------ Forward emissive
#if defined(XM_DECAL_EMISSIVE)
half4 XMDecalEmissiveFragment(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    DecalSurfaceData sd; float3 positionWS;
    XMDecalSurface(input.positionCS, sd, positionWS);
    return half4(sd.emissive * GetCurrentExposureMultiplier(), sd.baseColor.a);
}
#endif

#endif
