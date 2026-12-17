// EXPERIMENTAL COPY (Anthony, 9 Dec 2026) of Assets/_Project/Shaders/Mega/XenoMegaSurface.hlsl for Xenoarch/Experimental/Mega Lit DigClip only.
// Changes: XMClip (called by every pass: forward, shadow, depth, depth-normals, motion, meta) first discards the fragment unless it lies in
// a dug 0.25 m cell (VX_DigClipVoxel, VX_DigMask.hlsl); includes point at the production originals. Regenerate if the original changes.
// Xenoarch Mega shader - surface assembly (base, mapping modes, parallax/POM, detail, wear, coverage, wetness, dissolve, rim).
#ifndef VX_MEGA_SURFACE_INCLUDED
#define VX_MEGA_SURFACE_INCLUDED

#include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_MegaCommon.hlsl"
#define VX_DIGMASK_LOAD
#include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_DigMask.hlsl"
#include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_MoonDetail.hlsl"
#include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_SeamMatch.hlsl"
#include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_GeoSurface.hlsl"   // 14 Dec 2026: pit ground = the current slope-layer terrain material
#include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_StrataTex.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ParallaxMapping.hlsl"

struct XMFragInput
{
    float2 uv;
    float3 positionWS;
    float3 normalWS;     // interpolated geometric normal (normalized, flipped for back faces if requested)
    float4 tangentWS;    // xyz tangent, w sign
    half4  color;
    float3 viewDirWS;
#if defined(_VX_STRATA)
    float4 strataLo;     // experimental: geology class weights 0..3 (Digger splat control 1)
    float4 strataHi;     // experimental: .x = geology class 4, iron ore
#endif
};

struct XMSurface
{
    half3  albedo;
    half   alpha;
    half   metallic;
    half3  specular;
    half   smoothness;
    half   occlusion;
    half3  emission;
    float3 normalWS;
    float3 tangentWS;
    half   thickness;
    half   clearCoatMask;
    half   clearCoatSmoothness;
};

// ---------------------------------------------------------------- clip helpers (also used by shadow / depth passes)
half XMSampleBaseAlpha(float2 uv, float3 positionWS, float3 normalWS)
{
#if defined(_XM_TRIPLANAR)
    XMTriplanar tri = XMGetTriplanar(positionWS, normalWS);
    return XM_TRI_SAMPLE(_BaseMap, sampler_BaseMap, tri).a * _BaseColor.a;
#else
    return SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv).a * _BaseColor.a;
#endif
}

half XMDissolveNoise(float2 uv, float3 positionWS)
{
    half n = SAMPLE_TEXTURE2D(_DissolveNoise, sampler_XMTrilinearRepeat, uv * _DissolveNoise_ST.xy + _DissolveNoise_ST.zw).r;
    if (_DissolveWorldScale > 0.0)
    {
        float3 p = positionWS * _DissolveWorldScale;
        n = (XMValueNoise(p.xz + p.y * 0.71) * 0.65 + XMValueNoise(p.xy * 2.1 - p.z) * 0.35);
    }
    return n;
}

// Discards for alpha test / dissolve. Shared so shadows and depth match the lit surface exactly.
void XMClip(float2 uv, float3 positionWS, float3 normalWS)
{
    VX_SeamClipVoxel(positionWS);   // experimental: voxel ground draws only in dug cells (every pass calls XMClip); same as VX_DigClipVoxel, and remembers the mask distances for the seam blend
#if defined(_ALPHATEST_ON)
    clip(XMSampleBaseAlpha(uv, positionWS, normalWS) - _Cutoff);
#endif
#if defined(_XM_DISSOLVE)
    clip(XMDissolveNoise(uv, positionWS) - _Dissolve);
#endif
}

// ---------------------------------------------------------------- parallax occlusion mapping
float2 XMParallaxOcclusion(float2 uv, half3 viewDirTS)
{
    float steps = lerp(max(_POMSteps, 4.0), 4.0, saturate(viewDirTS.z));   // fewer steps when viewed head-on
    int n = (int)steps;
    float layer = 1.0 / n;
    float2 delta = viewDirTS.xy / max(viewDirTS.z, 0.2) * _Parallax * layer;
    float2 dx = ddx(uv), dy = ddy(uv);
    float2 cur = uv;
    float depth = 0.0;
    float mapDepth = 1.0 - SAMPLE_TEXTURE2D_GRAD(_ParallaxMap, sampler_ParallaxMap, cur, dx, dy).g;
    float prevMapDepth = mapDepth;
    [loop] for (int i = 0; i < 64; i++)
    {
        if (i >= n || depth >= mapDepth) break;
        cur -= delta;
        depth += layer;
        prevMapDepth = mapDepth;
        mapDepth = 1.0 - SAMPLE_TEXTURE2D_GRAD(_ParallaxMap, sampler_ParallaxMap, cur, dx, dy).g;
    }
    // linear refinement between the last two layers
    float after = mapDepth - depth;
    float before = prevMapDepth - (depth - layer);
    float w = after / min(after - before, -1e-4);
    return lerp(cur, cur + delta, saturate(w));
}

// ---------------------------------------------------------------- main surface
void XMBuildSurface(XMFragInput fi, out XMSurface s)
{
    float3 geomN = fi.normalWS;
    float3 T = fi.tangentWS.xyz;
    float3 B = cross(geomN, T) * fi.tangentWS.w;
    half3x3 tbn = half3x3(T, B, geomN);
    float2 uv = fi.uv;

    // ---- parallax (UV-mapped modes only)
#if !defined(_XM_TRIPLANAR) && (defined(_XM_PARALLAX) || defined(_XM_POM))
    half3 viewTS = half3(dot(fi.viewDirWS, T), dot(fi.viewDirWS, B), dot(fi.viewDirWS, geomN));
    #if defined(_XM_POM)
        uv = XMParallaxOcclusion(uv, normalize(viewTS));
    #else
        half h = SAMPLE_TEXTURE2D(_ParallaxMap, sampler_ParallaxMap, uv).g;
        uv += ParallaxOffset1Step(h, _Parallax, normalize(viewTS));
    #endif
#endif

    XMClip(uv, fi.positionWS, geomN);

    // ---- base sampling for the chosen mapping mode
    half4 base, mask = half4(0, 1, 1, 1), specGloss = half4(_SpecColor.rgb, 1), emissionTex = 1;
    half3 normalTS = half3(0, 0, 1);
    float3 normalWS = geomN;
#if defined(_XM_TRIPLANAR)
    XMTriplanar tri = XMGetTriplanar(fi.positionWS, geomN);
    base = XM_TRI_SAMPLE(_BaseMap, sampler_BaseMap, tri);
    #if defined(_MASKMAP)
        mask = XM_TRI_SAMPLE(_MaskMap, sampler_MaskMap, tri);
    #endif
    #if defined(_SPECGLOSSMAP)
        specGloss = XM_TRI_SAMPLE(_SpecGlossMap, sampler_XMTrilinearRepeat, tri);
    #endif
    #if defined(_EMISSION)
        emissionTex = XM_TRI_SAMPLE(_EmissionMap, sampler_XMTrilinearRepeat, tri);
    #endif
    #if defined(_NORMALMAP)
        normalWS = XMTriplanarNormal(TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap), tri, geomN, _BumpScale);
    #endif
    // dominant-axis UV for cheap single-tap layers (detail / wear)
    float2 layerUV = tri.weights.y > max(tri.weights.x, tri.weights.z) ? tri.uvY : (tri.weights.x > tri.weights.z ? tri.uvX : tri.uvZ);
#elif defined(_XM_STOCHASTIC)
    XMStochastic sto = XMGetStochastic(uv);
    base = XM_STO_SAMPLE(_BaseMap, sampler_BaseMap, sto);
    #if defined(_MASKMAP)
        mask = XM_STO_SAMPLE(_MaskMap, sampler_MaskMap, sto);
    #endif
    #if defined(_SPECGLOSSMAP)
        specGloss = XM_STO_SAMPLE(_SpecGlossMap, sampler_XMTrilinearRepeat, sto);
    #endif
    #if defined(_EMISSION)
        emissionTex = XM_STO_SAMPLE(_EmissionMap, sampler_XMTrilinearRepeat, sto);
    #endif
    #if defined(_NORMALMAP)
        normalTS = UnpackNormalScale(XM_STO_SAMPLE(_BumpMap, sampler_BumpMap, sto), _BumpScale);
    #endif
    float2 layerUV = uv;
#else
    base = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv);
    #if defined(_MASKMAP)
        mask = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, uv);
    #endif
    #if defined(_SPECGLOSSMAP)
        specGloss = SAMPLE_TEXTURE2D(_SpecGlossMap, sampler_XMTrilinearRepeat, uv);
    #endif
    #if defined(_EMISSION)
        emissionTex = SAMPLE_TEXTURE2D(_EmissionMap, sampler_XMTrilinearRepeat, uv);
    #endif
    #if defined(_NORMALMAP)
        normalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, uv), _BumpScale);
    #endif
    float2 layerUV = uv;
#endif

    s.albedo = base.rgb * _BaseColor.rgb * lerp(1.0, fi.color.rgb, _VertexColorTint);
    s.alpha = base.a * _BaseColor.a;
#if defined(_SPECULAR_SETUP)
    s.metallic = 0;
    #if defined(_SPECGLOSSMAP)
        s.specular = specGloss.rgb * _SpecColor.rgb;
        s.smoothness = specGloss.a * _Smoothness;
    #else
        s.specular = _SpecColor.rgb;
        s.smoothness = _Smoothness;
    #endif
#else
    s.specular = 0;
    #if defined(_MASKMAP)
        s.metallic = mask.r * _Metallic;
        s.smoothness = mask.a * _Smoothness;
    #else
        s.metallic = _Metallic;
        s.smoothness = _Smoothness;
    #endif
#endif
    s.occlusion = lerp(1.0, mask.g, _OcclusionStrength);
    half detailMask = mask.b;
#if defined(_EMISSION)
    s.emission = emissionTex.rgb * _EmissionColor.rgb;
#else
    s.emission = 0;
#endif

    // ---- detail layer (colour x2, normal, metal/AO/smoothness overlay - neutral at 0.5 grey)
#if defined(_XM_DETAIL)
    {
        float2 duv = layerUV * _DetailMap_ST.xy + _DetailMap_ST.zw;
        half3 dAlb = SAMPLE_TEXTURE2D(_DetailMap, sampler_DetailMap, duv).rgb;
    #if defined(UNITY_COLORSPACE_GAMMA)
        dAlb *= 2.0;
    #else
        dAlb *= 4.59479380;
    #endif
        s.albedo *= LerpWhiteTo(dAlb, detailMask * _DetailAlbedoScale);
        half4 dm = SAMPLE_TEXTURE2D(_DetailMaskMap, sampler_XMTrilinearRepeat, duv);
        half m = detailMask;
        s.metallic = saturate(s.metallic + (dm.r - 0.5) * 2.0 * _DetailMetalStrength * m);
        s.occlusion *= lerp(1.0, saturate(dm.g * 2.0), _DetailAOStrength * m);
        s.smoothness = saturate(s.smoothness + (dm.a - 0.5) * 2.0 * _DetailSmoothStrength * m);
    #if !defined(_XM_TRIPLANAR)
        half3 dN = UnpackNormalScale(SAMPLE_TEXTURE2D(_DetailNormalMap, sampler_DetailNormalMap, duv), _DetailNormalScale);
        normalTS = lerp(normalTS, BlendNormalRNM(normalTS, dN), m);
    #endif
    }
#endif

    // ---- wear: edge wear, grime/cavity, scratches, gravity streaks (driven by one 0..3 level slider)
#if defined(_XM_WEAR)
    {
        half lvl = saturate(_WearLevel / 3.0);
        half4 wm = SAMPLE_TEXTURE2D(_WearMap, sampler_WearMap, layerUV * _WearMap_ST.xy + _WearMap_ST.zw);
        half n = XMValueNoise(layerUV * _WearMap_ST.xy * 23.0);
        half edgeT = 1.0 - lvl * _EdgeWear;
        half edge = smoothstep(edgeT, edgeT + 0.12, wm.r + (n - 0.5) * 0.25) * step(0.001, lvl);
        s.albedo = lerp(s.albedo, _WearColor.rgb, edge);
        s.metallic = lerp(s.metallic, _WearColor.a, edge);
        s.specular = lerp(s.specular, half3(0.6, 0.6, 0.6), edge * _WearColor.a);
        s.smoothness = lerp(s.smoothness, 0.55, edge);
        s.emission *= 1.0 - edge * 0.5;     // emissive panels only get light nicks

        half streak = XMValueNoise(float2((fi.positionWS.x + fi.positionWS.z) * 4.0, fi.positionWS.y * 0.35)) * (1.0 - saturate(geomN.y)) * _GrimeStreaks;
        half grime = saturate((saturate((1.0 - s.occlusion) * 1.5 + wm.g) + streak) * lvl * _Grime);
        s.albedo = lerp(s.albedo, s.albedo * _GrimeColor.rgb, grime);
        s.smoothness *= 1.0 - grime * 0.7;

        half scratch = wm.b * lvl * _ScratchStrength;
        s.smoothness = lerp(s.smoothness, s.smoothness * 0.4 + 0.25, scratch);
    }
#endif

#if !defined(_XM_TRIPLANAR)
    normalWS = TransformTangentToWorld(normalTS, tbn);
#endif
    normalWS = NormalizeNormalPerPixel(normalWS);
#if defined(_VX_STRATA)
    // experimental: geology class textures (skipped in the F10 debug view, which is painted after the moon detail below)
    if (_VX_StrataParams.y < 0.5)
        VX_ApplyStrata(fi.strataLo, fi.strataHi, fi.positionWS, geomN, s.albedo, s.metallic, s.occlusion, s.smoothness, normalWS);
#endif
    // 14 Dec 2026: with the geological terrain material on, the pit ground (rim and walls) uses that material; the old seam blend toward the baked colour map is skipped.
    bool vxgOn = VX_ApplyGeoSurface(fi.positionWS, geomN, s.albedo, normalWS, s.smoothness);
    if (!vxgOn)
    VX_SeamBlend(fi.positionWS, geomN, s.albedo, s.metallic, s.occlusion, s.smoothness, normalWS);   // experimental: seam material match (weight 0 away from the moon's clip edge, and with the toggle off)
    VX_ApplyMoonDetail(fi.positionWS, s.albedo, normalWS);   // experimental: same close-up lunar detail as the moon surface
#if defined(_VX_STRATA)
    if (_VX_StrataParams.y > 0.5)
        VX_ApplyStrata(fi.strataLo, fi.strataHi, fi.positionWS, geomN, s.albedo, s.metallic, s.occlusion, s.smoothness, normalWS);
#endif

    // ---- coverage by world direction (snow, Mars dust, sand, moss)
#if defined(_XM_COVERAGE)
    {
        float3 dir = normalize(_CoverageDirection.xyz + float3(0, 1e-4, 0));
        half ndl = dot(lerp(geomN, normalWS, 0.5), dir);
        half amount = _CoverageAmount * lerp(1.0, fi.color.g, _CoverageVertexMask);
        half noise = XMValueNoise(fi.positionWS.xz * _CoverageNoiseScale * 4.0);
        half c = saturate((ndl - (1.0 - amount * 2.0) + (noise - 0.5) * 0.35) * _CoverageSharpness) * step(0.001, amount);
        half3 covAlb = _CoverageColor.rgb * SAMPLE_TEXTURE2D(_CoverageMap, sampler_XMTrilinearRepeat, fi.positionWS.xz * _CoverageNoiseScale).rgb;
        s.albedo = lerp(s.albedo, covAlb, c);
        s.metallic = lerp(s.metallic, 0.0, c);
        s.specular = lerp(s.specular, half3(0.04, 0.04, 0.04), c);
        s.smoothness = lerp(s.smoothness, _CoverageSmoothness, c);
        s.occlusion = lerp(s.occlusion, 1.0, c * 0.5);
        s.emission *= 1.0 - c;
        normalWS = normalize(lerp(normalWS, geomN, c * _CoverageNormalBlend));
    }
#endif

    // ---- wetness, puddles and rain ripples
#if defined(_XM_WETNESS)
    {
        half up = saturate(geomN.y);
        half wet = saturate(_Wetness);
        half puddle = saturate((up - 0.85) * 6.6) * saturate(_PuddleAmount * 2.0 - (1.0 - s.occlusion) - 0.5 * (1.0 - wet));
        half porosity = (1.0 - s.metallic) * _WetDarkening;
        s.albedo *= lerp(1.0, 0.35, max(wet, puddle) * porosity);
        s.smoothness = lerp(s.smoothness, 0.92, wet);
        s.smoothness = lerp(s.smoothness, 0.98, puddle);
        s.specular = lerp(s.specular, half3(0.02, 0.02, 0.02), puddle);
        normalWS = normalize(lerp(normalWS, geomN, puddle));
        half rain = _XenoRainIntensity > 0.0 ? _XenoRainIntensity : 1.0;
        if (_RainRipples > 0.0 && up > 0.5)
        {
            float2 r = XMRainRipples(fi.positionWS.xz * _RippleScale, _TimeParameters.x * _RippleSpeed);
            normalWS = normalize(normalWS + float3(r.x, 0, r.y) * _RainRipples * up * max(wet, puddle) * rain);
        }
    }
#endif

    // ---- dissolve edge glow (the clip happened above)
#if defined(_XM_DISSOLVE)
    {
        half dn = XMDissolveNoise(uv, fi.positionWS);
        half edge = 1.0 - saturate((dn - _Dissolve) / max(_DissolveEdgeWidth, 1e-3));
        s.emission += _DissolveEdgeColor.rgb * edge * step(0.001, _Dissolve);
    }
#endif

    // ---- fresnel rim (scanner highlight, holograms, alien glow)
#if defined(_XM_RIM)
    s.emission += _RimColor.rgb * pow(1.0 - saturate(dot(normalWS, fi.viewDirWS)), max(_RimPower, 0.01));
#endif

#if defined(_XM_SSS)
    s.thickness = SAMPLE_TEXTURE2D(_ThicknessMap, sampler_XMTrilinearRepeat, layerUV).r;
#else
    s.thickness = 1.0;
#endif
    s.clearCoatMask = _ClearCoatMask;
    s.clearCoatSmoothness = _ClearCoatSmoothness;
    s.normalWS = normalWS;
    s.tangentWS = T;
}

#endif
