// Xenoarch Decal Wear - URP Decal Projector passes (DBuffer, screen-space, forward emissive), hand-written.
// Projection maths follows URP 17.4 ShaderPassDecal.hlsl so it works with DecalProjector.
#ifndef XENO_DECAL_WEAR_PASS_INCLUDED
#define XENO_DECAL_WEAR_PASS_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DecalInput.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_ST;
    half4 _BaseColor;
    half4 _EmissionColor;
    half4 _RevealEdgeColor;
    float _TintStrength;
    float _TintReplace;
    float _ColorBoost;
    float _Opacity;
    float _AlphaContrast;
    float _AlphaBias;
    float _NormalStrength;
    float _NormalBlend;
    float _Metallic;
    float _Smoothness;
    float _OcclusionStrength;
    float _MAOSOpacity;
    float _ChannelMaskOn;
    float _EmissionIntensity;
    float _EmissionSource;
    float _EmissionAnim;
    float _AnimSpeed;
    float _AnimDepth;
    float _AnimChaseCount;
    float _AnimChaseAxis;
    float _AnimPhase;
    float _AnimDesync;
    float _HeatAmount;
    float _HeatLevel;
    float _HeatAngle;
    float _HeatSharpness;
    float _HeatNoise;
    float _HeatGlow;
    float _Reveal;
    float _RevealNoiseScale;
    float _RevealSoftness;
    float _RevealEdgeWidth;
    float _Seed;
    float _AngleFadeOn;
    float _AngleFadeStart;
    float _AngleFadeEnd;
    float _EdgeFade;
    float _UVRotate;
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
TEXTURE2D(_ChannelMask);  // R colour + emission, G normal, B metal/AO/smoothness
TEXTURE2D(_EmissionMap);

float XDWHash(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

float XDWNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(XDWHash(i), XDWHash(i + float2(1, 0)), u.x),
                lerp(XDWHash(i + float2(0, 1)), XDWHash(i + float2(1, 1)), u.x), u.y);
}

float XDWFbm(float2 p)
{
    float v = 0, a = 0.5;
    [unroll] for (int i = 0; i < 3; i++) { v += a * XDWNoise(p); p = p * 2.03 + 17.1; a *= 0.5; }
    return saturate(v / 0.875);
}

// Temper colours of heated steel / titanium: steel -> straw -> bronze -> purple -> blue -> pale blue -> charred.
float3 XDWTemper(float t)
{
    float3 c = float3(0.55, 0.56, 0.60);
    c = lerp(c, float3(0.86, 0.70, 0.34), smoothstep(0.00, 0.20, t));
    c = lerp(c, float3(0.62, 0.33, 0.12), smoothstep(0.20, 0.38, t));
    c = lerp(c, float3(0.38, 0.14, 0.46), smoothstep(0.38, 0.55, t));
    c = lerp(c, float3(0.09, 0.22, 0.68), smoothstep(0.55, 0.75, t));
    c = lerp(c, float3(0.34, 0.48, 0.62), smoothstep(0.75, 0.95, t));
    c = lerp(c, float3(0.10, 0.10, 0.11), smoothstep(0.95, 1.25, t));
    return pow(abs(c), 2.2);
}

// Emission animation multiplier (1 = steady).
float XDWAnim(float2 boxUV)
{
    int mode = (int)(_EmissionAnim + 0.5);
    if (mode == 0) return 1.0;
    float phase = _AnimPhase;
    if (_AnimDesync > 0.5)
    {
        float3 o = GetObjectToWorldMatrix()._m03_m13_m23;
        phase += XDWHash(o.xz * 0.37 + o.y * 1.7);
    }
    float t = _Time.y * _AnimSpeed + phase;
    float d = saturate(_AnimDepth);
    float m = 1.0;
    if (mode == 1)       // pulse
        m = 0.5 + 0.5 * sin(t * 6.2831853);
    else if (mode == 2)  // blink
        m = step(frac(t), 0.5);
    else if (mode == 3)  // flicker (stepped noise with smooth edges)
    {
        float k = t * 14.0;
        float n0 = XDWHash(float2(floor(k), phase * 91.7));
        float n1 = XDWHash(float2(floor(k) + 1.0, phase * 91.7));
        m = smoothstep(0.15, 0.85, lerp(n0, n1, smoothstep(0.0, 1.0, frac(k))));
    }
    else                 // chase: running light along U or V
    {
        float c = (_AnimChaseAxis > 0.5) ? boxUV.y : boxUV.x;
        float s = frac(c * _AnimChaseCount - t);
        float q = saturate(1.0 - s);
        m = q * q * q;
    }
    return lerp(1.0, m, d);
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

Varyings XDWVertex(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
    return output;
}

// Reconstructs the receiving surface from the depth buffer, clips to the projector box and builds the decal surface.
void XDWSurface(float4 positionCS, out DecalSurfaceData sd, out float3 positionWS)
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
    float fade = saturate(normalToWorld[0][3]);

    // UVs: optional rotation about the decal centre, then the Decal Projector's atlas scale/bias, then material tiling.
    float2 boxUV = positionDS.xz + 0.5;
    float2 ruv = boxUV;
    if (abs(_UVRotate) > 0.01)
    {
        float sn, cs;
        sincos(radians(_UVRotate), sn, cs);
        float2 q = boxUV - 0.5;
        ruv = float2(q.x * cs - q.y * sn, q.x * sn + q.y * cs) + 0.5;
    }
    float2 uv = ruv * float2(normalToWorld[3][0], normalToWorld[3][1]) + float2(normalToWorld[3][2], normalToWorld[3][3]);
    uv = uv * _BaseMap_ST.xy + _BaseMap_ST.zw;

    half4 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv);
    float3 chan = float3(1, 1, 1);
#if defined(_DECALWEAR_CHANNELMASK)
    chan = SAMPLE_TEXTURE2D(_ChannelMask, sampler_BaseMap, uv).rgb;
#endif

    // ---- mask / opacity ----
    float baseA = saturate((tex.a - 0.5) * _AlphaContrast + 0.5 + _AlphaBias);
    float alpha = baseA * _BaseColor.a * _Opacity * fade;
    // soft fade near the box faces so the decal never ends in a hard line
    float3 edge = saturate((0.5 - abs(positionDS)) / max(_EdgeFade, 1e-3));
    alpha *= edge.x * edge.y * edge.z;

    // angle fade: surface normal from depth derivatives vs the projector axis (stops stretching on steep surfaces)
    float angleFactor = 1.0;
#if defined(_DECALWEAR_ANGLEFADE)
    {
        float3 sn = normalize(cross(ddy(positionWS), ddx(positionWS)) + 1e-12);
        float3 axis = normalize(float3(normalToWorld[0].z, normalToWorld[1].z, normalToWorld[2].z));
        float dotA = abs(dot(sn, axis));
        float cStart = cos(radians(min(_AngleFadeStart, _AngleFadeEnd - 0.01)));
        float cEnd = cos(radians(_AngleFadeEnd));
        angleFactor = smoothstep(0.0, 1.0, saturate((dotA - cEnd) / max(cStart - cEnd, 1e-4)));
        alpha *= angleFactor;
    }
#endif

    // damage reveal: noise erodes the decal; optional hot edge at the reveal front
    float edgeBand = 0.0;
    if (_Reveal < 0.999)
    {
        float rn = XDWFbm(boxUV * _RevealNoiseScale + _Seed * 17.3);
        float x = _Reveal * (1.0 + _RevealSoftness) - rn;
        alpha *= saturate(x / max(_RevealSoftness, 1e-3));
        float w = max(_RevealEdgeWidth, 1e-3);
        edgeBand = saturate(x / w) * (1.0 - saturate((x - w) / w));
    }
    alpha = saturate(alpha);

    // ---- colour: tint, recolour, brightness, heat ----
    float lumLin = dot(tex.rgb, float3(0.299, 0.587, 0.114));
    float lumPerc = pow(saturate(lumLin), 0.4545);
    float3 col = tex.rgb;
    float3 multiplied = col * _BaseColor.rgb;
    float3 recoloured = _BaseColor.rgb * lumPerc;
    col = lerp(col, lerp(multiplied, recoloured, _TintReplace), _TintStrength) * _ColorBoost;

    float3 heatGlow = float3(0, 0, 0);
    if (_HeatAmount > 0.001)
    {
        float sa, ca;
        sincos(radians(_HeatAngle), sa, ca);
        float g = saturate(dot(boxUV - 0.5, float2(ca, sa)) + 0.5);
        float n = XDWFbm(boxUV * 6.0 + _Seed * 7.1);
        float h = max(0.0, pow(g, _HeatSharpness) * _HeatLevel + (n - 0.5) * _HeatNoise * 1.5);
        float3 tc = XDWTemper(h) * (0.4 + 0.6 * lumPerc);
        col = lerp(col, tc, _HeatAmount * smoothstep(0.0, 0.08, h));
        heatGlow = float3(1.0, 0.36, 0.07) * smoothstep(1.1, 1.6, h) * _HeatGlow * _HeatAmount;
    }

    ZERO_INITIALIZE(DecalSurfaceData, sd);
    sd.baseColor = half4((half3)col, (half)(alpha * chan.r));

#if defined(_MATERIAL_AFFECTS_NORMAL)
    half3 nTS = UnpackNormal(SAMPLE_TEXTURE2D(_BumpMap, sampler_BaseMap, uv));
    nTS.xy *= _NormalStrength;
    nTS = normalize(nTS);
    sd.normalWS = half4(normalize(mul((half3x3)normalToWorld, nTS)), (half)(alpha * _NormalBlend * chan.g));
#else
    sd.normalWS = half4(normalize(normalToWorld[2].xyz), 0.0);
#endif

    half4 m = SAMPLE_TEXTURE2D(_MaskMap, sampler_BaseMap, uv);
    sd.metallic = m.r * _Metallic;
    sd.occlusion = lerp(1.0, m.g, _OcclusionStrength);
    sd.smoothness = m.a * _Smoothness;
    sd.MAOSAlpha = (half)(alpha * _MAOSOpacity * chan.b);

#if defined(_MATERIAL_AFFECTS_EMISSION)
    float3 emMask;
    if (_EmissionSource < 0.5) emMask = SAMPLE_TEXTURE2D(_EmissionMap, sampler_BaseMap, uv).rgb;
    else if (_EmissionSource < 1.5) emMask = baseA.xxx;
    else emMask = (lumPerc * baseA).xxx;
    float3 em = emMask * _EmissionColor.rgb * _EmissionIntensity * XDWAnim(boxUV) * chan.r;
    em += heatGlow;
    em += _RevealEdgeColor.rgb * edgeBand * baseA;
    sd.emissive = (half3)(em * fade * angleFactor);
#endif
}

// ------------------------------------------------------------------------------------------------ DBuffer
#if defined(XDW_DBUFFER)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DBuffer.hlsl"

void XDWDBufferFragment(Varyings input, OUTPUT_DBUFFER(outDBuffer))
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    DecalSurfaceData sd; float3 positionWS;
    XDWSurface(input.positionCS, sd, positionWS);
    ENCODE_INTO_DBUFFER(sd, outDBuffer);
}
#endif

// ------------------------------------------------------------------------------------------------ Screen space (lit)
#if defined(XDW_SCREENSPACE)
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/NormalReconstruction.hlsl"

half4 XDWScreenSpaceFragment(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    DecalSurfaceData sd; float3 positionWS;
    XDWSurface(input.positionCS, sd, positionWS);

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
#if defined(XDW_EMISSIVE)
half4 XDWEmissiveFragment(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    DecalSurfaceData sd; float3 positionWS;
    XDWSurface(input.positionCS, sd, positionWS);
    return half4(sd.emissive * GetCurrentExposureMultiplier(), sd.baseColor.a);
}
#endif

#endif
