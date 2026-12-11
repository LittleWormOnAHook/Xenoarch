// EXPERIMENTAL COPY (Anthony, 9 Dec 2026) of Assets/_Project/Shaders/Mega/XenoMegaPasses.hlsl for the dig-anywhere test scene only (Xenoarch/Experimental/Mega Lit DigClip).
// Only change: includes point at the experimental copies / production originals; see VX_MegaSurface.hlsl for the clip.
// Xenoarch Mega shader - pass programs. Define ONE of XM_PASS_FORWARD / _SHADOW / _DEPTH / _DEPTHNORMALS / _MOTION / _META
// before including. Every pass runs the same vertex deformation (wind, and tessellation displacement in the tess shader)
// so shadows, depth, SSAO normals and motion vectors line up with the lit surface.
#ifndef VX_MEGA_PASSES_INCLUDED
#define VX_MEGA_PASSES_INCLUDED

#include "VX_MegaLighting.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif

void XMApplyFacing(inout float3 normalWS, bool isFrontFace)
{
    if (!isFrontFace && _DoubleSidedNormalMode > 0.5) normalWS = -normalWS;
}

// =====================================================================================================================
#if defined(XM_PASS_FORWARD)

struct Varyings
{
    float2 uv                   : TEXCOORD0;
    float3 positionWS           : TEXCOORD1;
    float3 normalWS             : TEXCOORD2;
    half4  tangentWS            : TEXCOORD3;
    half4  color                : TEXCOORD4;
#ifdef _ADDITIONAL_LIGHTS_VERTEX
    half4  fogFactorAndVertexLight : TEXCOORD5;
#else
    half   fogFactor            : TEXCOORD5;
#endif
#if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
    float4 shadowCoord          : TEXCOORD6;
#endif
    DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 7);
#ifdef DYNAMICLIGHTMAP_ON
    float2 dynamicLightmapUV    : TEXCOORD8;
#endif
#ifdef USE_APV_PROBE_OCCLUSION
    float4 probeOcclusion       : TEXCOORD9;
#endif
    float4 positionCS           : SV_POSITION;
#if defined(_VX_STRATA)
    float4 strataLo             : TEXCOORD10;   // experimental: geology class weights 0..3
    float4 strataHi             : TEXCOORD11;   // experimental: .x = geology class 4
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

Varyings XMForwardVertex(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    VertexNormalInputs normalInput = GetVertexNormalInputs(input.normalOS, input.tangentOS);
    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
    positionWS = XMDeformWS(positionWS, input.positionOS.xyz, normalInput.normalWS, input.color, _TimeParameters.x);
    positionWS = VX_DigTuckWS(positionWS);   // experimental: pit ground tucked a few cm under the moon at the rim (VX_DigMask.hlsl)
    float4 positionCS = TransformWorldToHClip(positionWS);

    half fogFactor = 0;
#if !defined(_FOG_FRAGMENT)
    fogFactor = ComputeFogFactor(positionCS.z);
#endif
    output.uv = XM_TRANSFORM_UV(input.texcoord);
    output.positionWS = positionWS;
    output.normalWS = normalInput.normalWS;
    output.tangentWS = half4(normalInput.tangentWS, input.tangentOS.w * GetOddNegativeScale());
    output.color = input.color;
#if defined(_VX_STRATA)
    output.strataLo = input.dynamicLightmapUV;
    output.strataHi = input.strataHi;
#endif

    OUTPUT_LIGHTMAP_UV(input.staticLightmapUV, unity_LightmapST, output.staticLightmapUV);
#ifdef DYNAMICLIGHTMAP_ON
    output.dynamicLightmapUV = input.dynamicLightmapUV.xy * unity_DynamicLightmapST.xy + unity_DynamicLightmapST.zw;
#endif
    OUTPUT_SH4(positionWS, output.normalWS.xyz, GetWorldSpaceNormalizeViewDir(positionWS), output.vertexSH, output.probeOcclusion);
#ifdef _ADDITIONAL_LIGHTS_VERTEX
    output.fogFactorAndVertexLight = half4(fogFactor, VertexLighting(positionWS, normalInput.normalWS));
#else
    output.fogFactor = fogFactor;
#endif
#if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
    output.shadowCoord = TransformWorldToShadowCoord(positionWS);
#endif
    output.positionCS = positionCS;
    return output;
}

void XMForwardFragment(
    Varyings input
    , FRONT_FACE_TYPE frontFace : FRONT_FACE_SEMANTIC
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    XMFragInput fi;
    fi.uv = input.uv;
    fi.positionWS = input.positionWS;
    fi.normalWS = normalize(input.normalWS);
    XMApplyFacing(fi.normalWS, IS_FRONT_VFACE(frontFace, true, false));
    fi.tangentWS = float4(normalize(input.tangentWS.xyz), input.tangentWS.w);
    fi.color = input.color;
    fi.viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
#if defined(_VX_STRATA)
    fi.strataLo = input.strataLo;
    fi.strataHi = input.strataHi;
#endif

    XMSurface xs;
    XMBuildSurface(fi, xs);

#ifdef LOD_FADE_CROSSFADE
    LODFadeCrossFade(input.positionCS);
#endif

    InputData inputData = (InputData)0;
    inputData.positionWS = input.positionWS;
    inputData.normalWS = xs.normalWS;
    inputData.viewDirectionWS = fi.viewDirWS;
#if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
    inputData.shadowCoord = input.shadowCoord;
#elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
    inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
#else
    inputData.shadowCoord = float4(0, 0, 0, 0);
#endif
#ifdef _ADDITIONAL_LIGHTS_VERTEX
    inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactorAndVertexLight.x);
    inputData.vertexLighting = input.fogFactorAndVertexLight.yzw;
#else
    inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
#endif
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);

    SurfaceData surfaceData = (SurfaceData)0;
    surfaceData.albedo = xs.albedo;
    surfaceData.specular = xs.specular;
    surfaceData.metallic = xs.metallic;
    surfaceData.smoothness = xs.smoothness;
    surfaceData.normalTS = half3(0, 0, 1);
    surfaceData.emission = xs.emission;
    surfaceData.occlusion = xs.occlusion;
    surfaceData.alpha = xs.alpha;
    surfaceData.clearCoatMask = xs.clearCoatMask;
    surfaceData.clearCoatSmoothness = xs.clearCoatSmoothness;

#if defined(_DBUFFER)
    ApplyDecalToSurfaceData(input.positionCS, surfaceData, inputData);
#endif

    // Baked GI: screen-space irradiance, lightmaps, Adaptive Probe Volumes (per-pixel) or legacy SH probes.
#if defined(_SCREEN_SPACE_IRRADIANCE)
    inputData.bakedGI = SAMPLE_GI(_ScreenSpaceIrradiance, input.positionCS.xy);
#elif defined(DYNAMICLIGHTMAP_ON)
    inputData.bakedGI = SAMPLE_GI(input.staticLightmapUV, input.dynamicLightmapUV, input.vertexSH, inputData.normalWS);
    inputData.shadowMask = SAMPLE_SHADOWMASK(input.staticLightmapUV);
#elif !defined(LIGHTMAP_ON) && (defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2))
    inputData.bakedGI = SAMPLE_GI(input.vertexSH, GetAbsolutePositionWS(inputData.positionWS), inputData.normalWS,
                                  inputData.viewDirectionWS, input.positionCS.xy, input.probeOcclusion, inputData.shadowMask);
#else
    inputData.bakedGI = SAMPLE_GI(input.staticLightmapUV, input.vertexSH, inputData.normalWS);
    inputData.shadowMask = SAMPLE_SHADOWMASK(input.staticLightmapUV);
#endif

    half4 color = XMFragmentPBR(inputData, surfaceData, xs);
    color.rgb = MixFog(color.rgb, inputData.fogCoord);
    color.a = OutputAlpha(color.a, IsSurfaceTypeTransparent(_Surface));
    outColor = color;

#ifdef _WRITE_RENDERING_LAYERS
    outRenderingLayers = EncodeMeshRenderingLayer();
#endif
}

#define XM_PASS_VARYINGS Varyings
#define XM_PASS_VERTEX   XMForwardVertex

// =====================================================================================================================
#elif defined(XM_PASS_SHADOW) || defined(XM_PASS_DEPTH)

struct Varyings
{
    float2 uv          : TEXCOORD0;
    float3 positionWS  : TEXCOORD1;
    float3 normalWS    : TEXCOORD2;
    float4 positionCS  : SV_POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

#if defined(XM_PASS_SHADOW)
float3 _LightDirection;
float3 _LightPosition;
#endif

Varyings XMDepthShadowVertex(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
    positionWS = XMDeformWS(positionWS, input.positionOS.xyz, normalWS, input.color, _TimeParameters.x);
    positionWS = VX_DigTuckWS(positionWS);   // experimental: pit ground tucked a few cm under the moon at the rim (VX_DigMask.hlsl)
    output.uv = XM_TRANSFORM_UV(input.texcoord);
    output.positionWS = positionWS;
    output.normalWS = normalWS;
#if defined(XM_PASS_SHADOW)
    #if _CASTING_PUNCTUAL_LIGHT_SHADOW
        float3 lightDirectionWS = normalize(_LightPosition - positionWS);
    #else
        float3 lightDirectionWS = _LightDirection;
    #endif
    output.positionCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS)));
#else
    output.positionCS = TransformWorldToHClip(positionWS);
#endif
    return output;
}

half4 XMDepthShadowFragment(Varyings input) : SV_TARGET
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    XMClip(input.uv, input.positionWS, normalize(input.normalWS));
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif
    return input.positionCS.z;
}

#define XM_PASS_VARYINGS Varyings
#define XM_PASS_VERTEX   XMDepthShadowVertex

// =====================================================================================================================
#elif defined(XM_PASS_DEPTHNORMALS)

struct Varyings
{
    float2 uv          : TEXCOORD0;
    float3 positionWS  : TEXCOORD1;
    float3 normalWS    : TEXCOORD2;
    half4  tangentWS   : TEXCOORD3;
    half4  color       : TEXCOORD4;
#if defined(_VX_STRATA)
    float4 strataLo    : TEXCOORD10;
    float4 strataHi    : TEXCOORD11;
#endif
    float4 positionCS  : SV_POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

Varyings XMDepthNormalsVertex(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    VertexNormalInputs normalInput = GetVertexNormalInputs(input.normalOS, input.tangentOS);
    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
    positionWS = XMDeformWS(positionWS, input.positionOS.xyz, normalInput.normalWS, input.color, _TimeParameters.x);
    positionWS = VX_DigTuckWS(positionWS);   // experimental: pit ground tucked a few cm under the moon at the rim (VX_DigMask.hlsl)
    output.uv = XM_TRANSFORM_UV(input.texcoord);
    output.positionWS = positionWS;
    output.normalWS = normalInput.normalWS;
    output.tangentWS = half4(normalInput.tangentWS, input.tangentOS.w * GetOddNegativeScale());
    output.color = input.color;
#if defined(_VX_STRATA)
    output.strataLo = input.dynamicLightmapUV;
    output.strataHi = input.strataHi;
#endif
    output.positionCS = TransformWorldToHClip(positionWS);
    return output;
}

void XMDepthNormalsFragment(
    Varyings input
    , FRONT_FACE_TYPE frontFace : FRONT_FACE_SEMANTIC
    , out half4 outNormalWS : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    XMFragInput fi;
    fi.uv = input.uv;
    fi.positionWS = input.positionWS;
    fi.normalWS = normalize(input.normalWS);
    XMApplyFacing(fi.normalWS, IS_FRONT_VFACE(frontFace, true, false));
    fi.tangentWS = float4(normalize(input.tangentWS.xyz), input.tangentWS.w);
    fi.color = input.color;
    fi.viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
#if defined(_VX_STRATA)
    fi.strataLo = input.strataLo;
    fi.strataHi = input.strataHi;
#endif
    XMSurface xs;
    XMBuildSurface(fi, xs);     // the compiler strips everything that does not feed the normal / clip

#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif

#if defined(_GBUFFER_NORMALS_OCT)
    float2 octNormalWS = PackNormalOctQuadEncode(xs.normalWS);
    float2 remappedOctNormalWS = saturate(octNormalWS * 0.5 + 0.5);
    outNormalWS = half4(PackFloat2To888(remappedOctNormalWS), 0.0);
#else
    outNormalWS = half4(xs.normalWS, 0.0);
#endif
#ifdef _WRITE_RENDERING_LAYERS
    outRenderingLayers = EncodeMeshRenderingLayer();
#endif
}

#define XM_PASS_VARYINGS Varyings
#define XM_PASS_VERTEX   XMDepthNormalsVertex

// =====================================================================================================================
#elif defined(XM_PASS_MOTION)

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MotionVectorsCommon.hlsl"

struct Varyings
{
    float4 positionCS                 : SV_POSITION;
    float4 positionCSNoJitter         : TEXCOORD0;
    float4 previousPositionCSNoJitter : TEXCOORD1;
    float2 uv                         : TEXCOORD2;
    float3 positionWS                 : TEXCOORD3;
    float3 normalWS                   : TEXCOORD4;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

Varyings XMMotionVertex(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
    positionWS = XMDeformWS(positionWS, input.positionOS.xyz, normalWS, input.color, _TimeParameters.x);
    positionWS = VX_DigTuckWS(positionWS);   // experimental: pit ground tucked a few cm under the moon at the rim (VX_DigMask.hlsl)
    output.positionCS = TransformWorldToHClip(positionWS);
    output.positionCSNoJitter = mul(_NonJitteredViewProjMatrix, float4(positionWS, 1.0));

    float3 prevOS = (unity_MotionVectorsParams.x == 1) ? input.positionOld : input.positionOS.xyz;
    float3 prevWS = mul(UNITY_PREV_MATRIX_M, float4(prevOS, 1.0)).xyz;
#if defined(_XM_WIND)
    float3 prevPivot = float3(UNITY_PREV_MATRIX_M._m03, UNITY_PREV_MATRIX_M._m13, UNITY_PREV_MATRIX_M._m23);
    prevWS += XMWindOffset(prevWS, prevOS, normalWS, input.color, prevPivot, _LastTimeParameters.x);
#endif
    prevWS = VX_DigTuckWS(prevWS);
    output.previousPositionCSNoJitter = mul(_PrevViewProjMatrix, float4(prevWS, 1.0));
    output.uv = XM_TRANSFORM_UV(input.texcoord);
    output.positionWS = positionWS;
    output.normalWS = normalWS;
    return output;
}

float4 XMMotionFragment(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    XMClip(input.uv, input.positionWS, normalize(input.normalWS));
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif
    return float4(CalcNdcMotionVectorFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter), 0, 0);
}

#define XM_PASS_VARYINGS Varyings
#define XM_PASS_VERTEX   XMMotionVertex

// =====================================================================================================================
#elif defined(XM_PASS_META)

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MetaInput.hlsl"

struct Varyings
{
    float4 positionCS  : SV_POSITION;
    float2 uv          : TEXCOORD0;
    float3 positionWS  : TEXCOORD1;
    float3 normalWS    : TEXCOORD2;
    half4  tangentWS   : TEXCOORD3;
#ifdef EDITOR_VISUALIZATION
    float2 VizUV       : TEXCOORD4;
    float4 LightCoord  : TEXCOORD5;
#endif
};

Varyings XMMetaVertex(Attributes input)
{
    Varyings output = (Varyings)0;
    output.positionCS = UnityMetaVertexPosition(input.positionOS.xyz, input.staticLightmapUV, input.dynamicLightmapUV.xy);
    output.uv = XM_TRANSFORM_UV(input.texcoord);
    VertexNormalInputs n = GetVertexNormalInputs(input.normalOS, input.tangentOS);
    output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
    output.normalWS = n.normalWS;
    output.tangentWS = half4(n.tangentWS, input.tangentOS.w);
#ifdef EDITOR_VISUALIZATION
    UnityEditorVizData(input.positionOS.xyz, input.texcoord, input.staticLightmapUV, input.dynamicLightmapUV.xy, output.VizUV, output.LightCoord);
#endif
    return output;
}

half4 XMMetaFragment(Varyings input) : SV_Target
{
    XMFragInput fi;
    fi.uv = input.uv;
    fi.positionWS = input.positionWS;
    fi.normalWS = normalize(input.normalWS);
    fi.tangentWS = float4(normalize(input.tangentWS.xyz), input.tangentWS.w);
    fi.color = 1;
#if defined(_VX_STRATA)
    fi.strataLo = 0; fi.strataHi = 0;   // meta pass: no class data, keep the material's own look
#endif
    fi.viewDirWS = fi.normalWS;
    XMSurface xs;
    XMBuildSurface(fi, xs);

    BRDFData brdfData;
    half alpha = xs.alpha;
    InitializeBRDFData(xs.albedo, xs.metallic, xs.specular, xs.smoothness, alpha, brdfData);
    MetaInput metaInput = (MetaInput)0;
    metaInput.Albedo = brdfData.diffuse + brdfData.specular * brdfData.roughness * 0.5;
    metaInput.Emission = xs.emission;
#ifdef EDITOR_VISUALIZATION
    metaInput.VizUV = input.VizUV;
    metaInput.LightCoord = input.LightCoord;
#endif
    return UnityMetaFragment(metaInput);
}

#define XM_PASS_VARYINGS Varyings
#define XM_PASS_VERTEX   XMMetaVertex

#endif // pass select
#endif
