// EXPERIMENTAL COPY (Anthony, 9 Dec 2026) of Assets/_Project/Shaders/Mega/XenoMegaLighting.hlsl for the dig-anywhere test scene only (Xenoarch/Experimental/Mega Lit DigClip).
// Only change: includes point at the experimental copies / production originals; see VX_MegaSurface.hlsl for the clip.
// Xenoarch Mega shader - lighting: URP PBR (Forward / Forward+ cluster loop) plus anisotropy, thin-film iridescence,
// clear coat (URP's) and cheap subsurface / translucency.
#ifndef VX_MEGA_LIGHTING_INCLUDED
#define VX_MEGA_LIGHTING_INCLUDED

// Surface (-> Input -> Core.hlsl) must come first so UNITY_DOTS_INSTANCING_ENABLED is known before the lightmap /
// shadowmask macros in EntityLighting / Shadows are chosen (texture-array lightmaps under the GPU Resident Drawer).
#include "VX_MegaSurface.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/BSDF.hlsl"

// Thin-film interference approximation: phase shift per wavelength (R,G,B ~ 650/530/450 nm).
half3 XMThinFilm(half NdotV)
{
    half d = _IridescenceThickness * (2.0 - NdotV) + _IridescenceShift;
    return 0.5 + 0.5 * cos(6.2831853 * d * half3(1.0 / 0.65, 1.0 / 0.53, 1.0 / 0.45));
}

half3 XMDirectLight(BRDFData brdfData, BRDFData brdfDataClearCoat, Light light, InputData inputData, XMSurface xs,
                    half clearCoatMask, bool specularHighlightsOff)
{
    half3 N = inputData.normalWS;
    half3 V = inputData.viewDirectionWS;
    half3 color;

#if defined(_XM_ANISO)
    {
        half3 L = light.direction;
        half NdotL = saturate(dot(N, L));
        half3 radiance = light.color * (light.distanceAttenuation * light.shadowAttenuation * NdotL);
        half sn, cs; sincos(_AnisotropyRotation * PI, sn, cs);
        half3 T0 = normalize(xs.tangentWS - N * dot(xs.tangentWS, N));
        half3 B0 = cross(N, T0);
        half3 T = T0 * cs + B0 * sn;
        half3 Bt = cross(N, T);
        half3 H = SafeNormalize(L + V);
        half NdotV = max(dot(N, V), 1e-4);
        half roughT, roughB;
        ConvertAnisotropyToClampRoughness(brdfData.perceptualRoughness, _Anisotropy, roughT, roughB);
        half partLambdaV = GetSmithJointGGXAnisoPartLambdaV(dot(T, V), dot(Bt, V), NdotV, roughT, roughB);
        half DV = DV_SmithJointGGXAniso(dot(T, H), dot(Bt, H), saturate(dot(N, H)), NdotV,
                                        dot(T, L), dot(Bt, L), NdotL, roughT, roughB, partLambdaV);
        half3 F = F_Schlick(brdfData.specular, saturate(dot(L, H)));
        half3 spec = specularHighlightsOff ? 0 : F * DV * PI;   // URP light units carry the PI
        color = (brdfData.diffuse + spec) * radiance;
    }
#else
    color = LightingPhysicallyBased(brdfData, brdfDataClearCoat, light, N, V, clearCoatMask, specularHighlightsOff);
#endif

#if defined(_XM_SSS)
    {
        // Back-lit translucency (view through the surface toward the light) + soft wrap term.
        half3 L = light.direction;
        half3 Ls = L + N * _SSSDistortion;
        half back = pow(saturate(dot(V, -Ls)), max(_SSSPower, 0.1));
        half NdotL = dot(N, L);
        half wrap = saturate((NdotL + 0.5) / 1.5) - saturate(NdotL);
        half shadow = lerp(light.shadowAttenuation, 1.0, _SSSShadowSoftness);
        color += xs.albedo * _SSSColor.rgb * light.color * (light.distanceAttenuation * shadow) *
                 (back + wrap * 0.5) * _SSSStrength * (1.0 - xs.thickness);
    }
#endif
    return color;
}

half4 XMFragmentPBR(InputData inputData, SurfaceData surfaceData, XMSurface xs)
{
#if defined(_SPECULARHIGHLIGHTS_OFF)
    bool specularHighlightsOff = true;
#else
    bool specularHighlightsOff = false;
#endif
    BRDFData brdfData;
    InitializeBRDFData(surfaceData, brdfData);

#if defined(_XM_IRIDESCENCE)
    {
        half NdotV = saturate(dot(inputData.normalWS, inputData.viewDirectionWS));
        half3 film = XMThinFilm(NdotV) * max(Max3(brdfData.specular.r, brdfData.specular.g, brdfData.specular.b), 0.25);
        brdfData.specular = lerp(brdfData.specular, film, _IridescenceStrength);
    }
#endif

    BRDFData brdfDataClearCoat = CreateClearCoatBRDFData(surfaceData, brdfData);
    half4 shadowMask = CalculateShadowMask(inputData);
    AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(inputData, surfaceData);
    uint meshRenderingLayers = GetMeshRenderingLayer();
    Light mainLight = GetMainLight(inputData, shadowMask, aoFactor);
    MixRealtimeAndBakedGI(mainLight, inputData.normalWS, inputData.bakedGI);

    LightingData lightingData = CreateLightingData(inputData, surfaceData);
    lightingData.giColor = GlobalIllumination(brdfData, brdfDataClearCoat, surfaceData.clearCoatMask,
                                              inputData.bakedGI, aoFactor.indirectAmbientOcclusion, inputData.positionWS,
                                              inputData.normalWS, inputData.viewDirectionWS, inputData.normalizedScreenSpaceUV);
#if defined(_XM_SSS)
    lightingData.giColor += xs.albedo * _SSSColor.rgb * inputData.bakedGI * _SSSAmbient * (1.0 - xs.thickness) * aoFactor.indirectAmbientOcclusion;
#endif

#ifdef _LIGHT_LAYERS
    if (IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers))
#endif
    {
        lightingData.mainLightColor = XMDirectLight(brdfData, brdfDataClearCoat, mainLight, inputData, xs,
                                                    surfaceData.clearCoatMask, specularHighlightsOff);
    }

#if defined(_ADDITIONAL_LIGHTS)
    uint pixelLightCount = GetAdditionalLightsCount();

    #if USE_CLUSTER_LIGHT_LOOP
    [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
    {
        CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
        Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
    #ifdef _LIGHT_LAYERS
        if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
    #endif
        {
            lightingData.additionalLightsColor += XMDirectLight(brdfData, brdfDataClearCoat, light, inputData, xs,
                                                                surfaceData.clearCoatMask, specularHighlightsOff);
        }
    }
    #endif

    LIGHT_LOOP_BEGIN(pixelLightCount)
        Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
    #ifdef _LIGHT_LAYERS
        if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
    #endif
        {
            lightingData.additionalLightsColor += XMDirectLight(brdfData, brdfDataClearCoat, light, inputData, xs,
                                                                surfaceData.clearCoatMask, specularHighlightsOff);
        }
    LIGHT_LOOP_END
#endif

#if defined(_ADDITIONAL_LIGHTS_VERTEX)
    lightingData.vertexLightingColor += inputData.vertexLighting * brdfData.diffuse;
#endif

#if REAL_IS_HALF
    return min(CalculateFinalColor(lightingData, surfaceData.alpha), HALF_MAX);
#else
    return CalculateFinalColor(lightingData, surfaceData.alpha);
#endif
}

#endif
