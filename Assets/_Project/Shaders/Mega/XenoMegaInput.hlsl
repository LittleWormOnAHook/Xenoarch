// Xenoarch Mega shader - material inputs (shared by every pass so the SRP Batcher sees one UnityPerMaterial layout).
#ifndef XENO_MEGA_INPUT_INCLUDED
#define XENO_MEGA_INPUT_INCLUDED

#if defined(_XM_CLEARCOAT)
    #define _CLEARCOAT 1
#endif

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonMaterial.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceData.hlsl"

// NOTE: never #ifdef anything inside the CBUFFER - the SRP Batcher needs an identical layout in every variant/pass.
CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_ST;
    float4 _DetailMap_ST;
    float4 _WearMap_ST;
    float4 _DissolveNoise_ST;
    float4 _WindDirection;      // xyz dir (world), w unused
    float4 _UVScroll;           // xy base-UV scroll per second (conveyors, screens, holograms)
    half4 _BaseColor;
    half4 _SpecColor;
    half4 _EmissionColor;
    half4 _WearColor;
    half4 _GrimeColor;
    half4 _CoverageColor;
    float4 _CoverageDirection;  // xyz world dir
    half4 _DissolveEdgeColor;
    half4 _RimColor;
    half4 _SSSColor;
    half _Cutoff;
    half _Smoothness;
    half _Metallic;
    half _BumpScale;
    half _OcclusionStrength;
    half _Surface;
    half _VertexColorTint;
    half _DoubleSidedNormalMode;
    half _SoftFadeDistance;     // Mega Unlit soft-particle style depth fade (metres)
    // parallax / POM
    half _Parallax;
    half _POMSteps;
    // mapping
    half _TriplanarScale;
    half _TriplanarSharpness;
    half _StochasticContrast;
    // detail
    half _DetailAlbedoScale;
    half _DetailNormalScale;
    half _DetailMetalStrength;
    half _DetailSmoothStrength;
    half _DetailAOStrength;
    // wear (0 clean, 1 light, 2 medium, 3 heavy - continuous)
    half _WearLevel;
    half _EdgeWear;
    half _Grime;
    half _ScratchStrength;
    half _GrimeStreaks;
    // coverage (snow / dust / sand / moss)
    half _CoverageAmount;
    half _CoverageSharpness;
    half _CoverageSmoothness;
    half _CoverageNormalBlend;
    half _CoverageNoiseScale;
    half _CoverageVertexMask;
    // wetness / rain
    half _Wetness;
    half _WetDarkening;
    half _PuddleAmount;
    half _RainRipples;
    half _RippleScale;
    half _RippleSpeed;
    // dissolve
    half _Dissolve;
    half _DissolveEdgeWidth;
    half _DissolveWorldScale;
    // rim
    half _RimPower;
    // material models
    half _ClearCoatMask;
    half _ClearCoatSmoothness;
    half _Anisotropy;
    half _AnisotropyRotation;
    half _IridescenceStrength;
    half _IridescenceThickness;
    half _IridescenceShift;
    half _SSSStrength;
    half _SSSDistortion;
    half _SSSPower;
    half _SSSAmbient;
    half _SSSShadowSoftness;
    // wind / foliage
    half _WindStrength;
    half _WindSpeed;
    half _WindFrequency;
    half _WindFlutter;
    half _WindHeightScale;
    half _WindVertexMask;
    half _InteractionStrength;
    // tessellation
    half _TessFactor;
    half _TessMinDistance;
    half _TessMaxDistance;
    half _TessPhong;
    half _DisplacementStrength;
    half _DisplacementMid;
CBUFFER_END

// DOTS instancing (GPU Resident Drawer / BatchRendererGroup). Per-instance overrides for the most useful values.
#ifdef UNITY_DOTS_INSTANCING_ENABLED
UNITY_DOTS_INSTANCING_START(MaterialPropertyMetadata)
    UNITY_DOTS_INSTANCED_PROP(float4, _BaseColor)
    UNITY_DOTS_INSTANCED_PROP(float4, _EmissionColor)
    UNITY_DOTS_INSTANCED_PROP(float , _Cutoff)
    UNITY_DOTS_INSTANCED_PROP(float , _Smoothness)
    UNITY_DOTS_INSTANCED_PROP(float , _Metallic)
    UNITY_DOTS_INSTANCED_PROP(float , _Surface)
    UNITY_DOTS_INSTANCED_PROP(float , _WearLevel)
    UNITY_DOTS_INSTANCED_PROP(float , _Wetness)
    UNITY_DOTS_INSTANCED_PROP(float , _CoverageAmount)
    UNITY_DOTS_INSTANCED_PROP(float , _Dissolve)
UNITY_DOTS_INSTANCING_END(MaterialPropertyMetadata)

static float4 unity_DOTS_Sampled_BaseColor;
static float4 unity_DOTS_Sampled_EmissionColor;
static float  unity_DOTS_Sampled_Cutoff;
static float  unity_DOTS_Sampled_Smoothness;
static float  unity_DOTS_Sampled_Metallic;
static float  unity_DOTS_Sampled_Surface;
static float  unity_DOTS_Sampled_WearLevel;
static float  unity_DOTS_Sampled_Wetness;
static float  unity_DOTS_Sampled_CoverageAmount;
static float  unity_DOTS_Sampled_Dissolve;

void SetupDOTSXenoMegaMaterialPropertyCaches()
{
    unity_DOTS_Sampled_BaseColor      = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float4, _BaseColor);
    unity_DOTS_Sampled_EmissionColor  = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float4, _EmissionColor);
    unity_DOTS_Sampled_Cutoff         = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _Cutoff);
    unity_DOTS_Sampled_Smoothness     = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _Smoothness);
    unity_DOTS_Sampled_Metallic       = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _Metallic);
    unity_DOTS_Sampled_Surface        = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _Surface);
    unity_DOTS_Sampled_WearLevel      = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _WearLevel);
    unity_DOTS_Sampled_Wetness        = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _Wetness);
    unity_DOTS_Sampled_CoverageAmount = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _CoverageAmount);
    unity_DOTS_Sampled_Dissolve       = UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(float , _Dissolve);
}

#undef UNITY_SETUP_DOTS_MATERIAL_PROPERTY_CACHES
#define UNITY_SETUP_DOTS_MATERIAL_PROPERTY_CACHES() SetupDOTSXenoMegaMaterialPropertyCaches()

#define _BaseColor          unity_DOTS_Sampled_BaseColor
#define _EmissionColor      unity_DOTS_Sampled_EmissionColor
#define _Cutoff             unity_DOTS_Sampled_Cutoff
#define _Smoothness         unity_DOTS_Sampled_Smoothness
#define _Metallic           unity_DOTS_Sampled_Metallic
#define _Surface            unity_DOTS_Sampled_Surface
#define _WearLevel          unity_DOTS_Sampled_WearLevel
#define _Wetness            unity_DOTS_Sampled_Wetness
#define _CoverageAmount     unity_DOTS_Sampled_CoverageAmount
#define _Dissolve           unity_DOTS_Sampled_Dissolve
#endif

#define XM_TRANSFORM_UV(uv) (TRANSFORM_TEX(uv, _BaseMap) + _UVScroll.xy * _TimeParameters.x)

// Global (non-material) values a script may set: wind and a player/vehicle interactor. Default 0 = no effect.
float4 _XenoWind;            // xyz extra wind direction, w strength multiplier (added to 1)
float4 _XenoInteractor;      // xyz world position, w radius (0 = off)
float  _XenoRainIntensity;   // 0..1 global rain (multiplies wetness ripples when > 0)

// Textures. Each sampler is owned by a texture that is always sampled with it in the same stage (Unity binds
// samplers by texture name per stage); secondary maps share an inline trilinear/repeat sampler. 8 samplers max.
TEXTURE2D(_BaseMap);            SAMPLER(sampler_BaseMap);
TEXTURE2D(_BumpMap);            SAMPLER(sampler_BumpMap);
TEXTURE2D(_MaskMap);            SAMPLER(sampler_MaskMap); // R metallic, G occlusion, B detail mask, A smoothness (HDRP-style "MODS")
TEXTURE2D(_SpecGlossMap);       // specular workflow: RGB specular, A smoothness
TEXTURE2D(_EmissionMap);
TEXTURE2D(_ParallaxMap);        SAMPLER(sampler_ParallaxMap); // G = height (POM + tessellation displacement)
TEXTURE2D(_DetailMap);          SAMPLER(sampler_DetailMap);
TEXTURE2D(_DetailNormalMap);    SAMPLER(sampler_DetailNormalMap);
TEXTURE2D(_DetailMaskMap);      // R metal, G AO, B mask, A smoothness (same packing as Lit Detail Full)
TEXTURE2D(_WearMap);            SAMPLER(sampler_WearMap); // R edge/curvature, G cavity/grime, B scratches
TEXTURE2D(_CoverageMap);        // optional albedo for coverage (world top projection)
TEXTURE2D(_DissolveNoise);
TEXTURE2D(_ThicknessMap);       // R = thickness (1 thick / opaque, 0 thin / translucent)
SAMPLER(sampler_XMTrilinearRepeat);  // inline sampler state for procedural/world-space lookups

#endif
