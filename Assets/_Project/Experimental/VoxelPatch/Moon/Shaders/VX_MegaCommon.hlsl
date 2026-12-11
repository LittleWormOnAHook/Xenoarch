// EXPERIMENTAL COPY (strata textures, 10 Dec 2026) of Assets/_Project/Shaders/Mega/XenoMegaCommon.hlsl for Xenoarch/Experimental/Mega Lit DigClip only.
// Only change: the Digger mesh stores the geology class one-hot in TEXCOORD2 (classes 0..3) and TEXCOORD3 (class 4 = iron ore), so the
// vertex input reads them there (dynamicLightmapUV becomes float4 and is read as .xy; strataHi is TEXCOORD3). Regenerate if the original changes.
#ifndef VX_MEGA_COMMON_INCLUDED
#define VX_MEGA_COMMON_INCLUDED

#include "Assets/_Project/Shaders/Mega/XenoMegaInput.hlsl"

// One vertex input for every pass (unused streams cost nothing; Unity feeds defaults for missing ones).
struct Attributes
{
    float4 positionOS        : POSITION;
    float3 normalOS          : NORMAL;
    float4 tangentOS         : TANGENT;
    float2 texcoord          : TEXCOORD0;
    float2 staticLightmapUV  : TEXCOORD1;
    float4 dynamicLightmapUV : TEXCOORD2;   // experimental: Digger splat control 1 = geology classes 0..3
    float4 strataHi          : TEXCOORD3;   // experimental: Digger splat control 2, .x = geology class 4 (iron ore)
    half4  color             : COLOR;
    float3 positionOld       : TEXCOORD4;   // skinned/previous position, motion vectors only
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

// ---------------------------------------------------------------- hashing / noise
float XMHash12(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

float2 XMHash22(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.xx + p3.yz) * p3.zy);
}

float XMValueNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = XMHash12(i);
    float b = XMHash12(i + float2(1, 0));
    float c = XMHash12(i + float2(0, 1));
    float d = XMHash12(i + float2(1, 1));
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}

// ---------------------------------------------------------------- wind (foliage / cloth / cables)
// Returns a world-space offset. 'time' lets motion vectors evaluate last frame with _LastTimeParameters.
float3 XMWindOffset(float3 positionWS, float3 positionOS, float3 normalWS, half4 vertexColor, float3 pivotWS, float time)
{
    float3 windDir = _WindDirection.xyz + _XenoWind.xyz;
    windDir = (dot(windDir, windDir) > 1e-5) ? normalize(windDir) : float3(1, 0, 0);
    float strength = _WindStrength * (1.0 + _XenoWind.w);

    // Height mask: base stays planted, tips move. Optional vertex colour R as an artist mask.
    float h = saturate(positionOS.y * _WindHeightScale);
    float mask = h * h * lerp(1.0, vertexColor.r, _WindVertexMask);

    float phase = dot(pivotWS, float3(0.13, 0.0, 0.17));
    float t = time * _WindSpeed;
    float sway = sin(t + phase) * 0.6 + sin(t * 2.31 + phase * 1.7) * 0.25 + 0.35;   // biased so it leans downwind
    float gust = XMValueNoise(pivotWS.xz * 0.05 + windDir.xz * t * 0.2);
    float3 offset = windDir * (sway + gust * 0.8) * strength * mask;

    // Leaf / panel flutter along the normal, high frequency, per-vertex phase.
    float flutter = sin(t * _WindFrequency + dot(positionWS, float3(1.7, 2.3, 1.1)));
    offset += normalWS * flutter * _WindFlutter * strength * mask * 0.1;

    // Interaction: push away from the player / rover position (global set by script).
    if (_XenoInteractor.w > 0.0)
    {
        float3 d = positionWS - _XenoInteractor.xyz;
        float dist = length(d.xz);
        float push = saturate(1.0 - dist / _XenoInteractor.w);
        offset += float3(d.x, -0.5 * dist, d.z) / max(dist, 1e-3) * push * push * _InteractionStrength * mask;
    }
    return offset;
}

float3 XMObjectPivotWS()     { return float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23); }

// Applies vertex animation (wind) to a world position. Used identically by every pass so shadows/depth match.
float3 XMDeformWS(float3 positionWS, float3 positionOS, float3 normalWS, half4 color, float time)
{
#if defined(_XM_WIND)
    positionWS += XMWindOffset(positionWS, positionOS, normalWS, color, XMObjectPivotWS(), time);
#endif
    return positionWS;
}

// ---------------------------------------------------------------- triplanar
struct XMTriplanar
{
    float2 uvX, uvY, uvZ;
    float3 weights;
};

XMTriplanar XMGetTriplanar(float3 positionWS, float3 normalWS)
{
    XMTriplanar t;
    float3 p = positionWS * _TriplanarScale;
    t.uvX = p.zy; t.uvY = p.xz; t.uvZ = p.xy;
    float3 w = pow(abs(normalWS), max(_TriplanarSharpness, 1.0));
    t.weights = w / max(dot(w, 1.0), 1e-4);
    return t;
}

#define XM_TRI_SAMPLE(tex, samp, tri) \
    (SAMPLE_TEXTURE2D(tex, samp, tri.uvX) * tri.weights.x + \
     SAMPLE_TEXTURE2D(tex, samp, tri.uvY) * tri.weights.y + \
     SAMPLE_TEXTURE2D(tex, samp, tri.uvZ) * tri.weights.z)

// Whiteout-blended triplanar normal (returns world-space normal).
float3 XMTriplanarNormal(TEXTURE2D_PARAM(normalMap, samp), XMTriplanar t, float3 normalWS, half scale)
{
    half3 nX = UnpackNormalScale(SAMPLE_TEXTURE2D(normalMap, samp, t.uvX), scale);
    half3 nY = UnpackNormalScale(SAMPLE_TEXTURE2D(normalMap, samp, t.uvY), scale);
    half3 nZ = UnpackNormalScale(SAMPLE_TEXTURE2D(normalMap, samp, t.uvZ), scale);
    nX = half3(nX.xy + normalWS.zy, abs(nX.z) * normalWS.x);
    nY = half3(nY.xy + normalWS.xz, abs(nY.z) * normalWS.y);
    nZ = half3(nZ.xy + normalWS.xy, abs(nZ.z) * normalWS.z);
    return normalize(nX.zyx * t.weights.x + nY.xzy * t.weights.y + nZ.xyz * t.weights.z);
}

// ---------------------------------------------------------------- stochastic (anti-tiling) sampling
// Triangle-grid 3-tap stochastic sampling (Heitz/Neyret, simplified by Deliot & Heitz). Hides texture repetition on
// large surfaces (terrain rocks, regolith, hull plates) for ~3x the texture cost.
struct XMStochastic
{
    float2 uv1, uv2, uv3;
    float3 w;
    float2 dx, dy;
};

XMStochastic XMGetStochastic(float2 uv)
{
    XMStochastic s;
    const float2x2 gridToSkewed = float2x2(1.0, 0.0, -0.57735027, 1.15470054);
    float2 skewed = mul(gridToSkewed, uv * 3.464);
    float2 baseId = floor(skewed);
    float3 temp = float3(frac(skewed), 0);
    temp.z = 1.0 - temp.x - temp.y;
    float2 v1, v2, v3;
    if (temp.z > 0.0)
    {
        s.w = float3(temp.z, temp.y, temp.x);
        v1 = baseId; v2 = baseId + float2(0, 1); v3 = baseId + float2(1, 0);
    }
    else
    {
        s.w = float3(-temp.z, 1.0 - temp.y, 1.0 - temp.x);
        v1 = baseId + float2(1, 1); v2 = baseId + float2(1, 0); v3 = baseId + float2(0, 1);
    }
    // contrast: sharpen the blend weights so the mix does not wash out detail
    float3 w = pow(max(s.w, 0.0), max(_StochasticContrast, 1.0));
    s.w = w / max(dot(w, 1.0), 1e-4);
    s.uv1 = uv + XMHash22(v1) * 7.31;
    s.uv2 = uv + XMHash22(v2) * 7.31;
    s.uv3 = uv + XMHash22(v3) * 7.31;
    s.dx = ddx(uv); s.dy = ddy(uv);
    return s;
}

#define XM_STO_SAMPLE(tex, samp, sto) \
    (SAMPLE_TEXTURE2D_GRAD(tex, samp, sto.uv1, sto.dx, sto.dy) * sto.w.x + \
     SAMPLE_TEXTURE2D_GRAD(tex, samp, sto.uv2, sto.dx, sto.dy) * sto.w.y + \
     SAMPLE_TEXTURE2D_GRAD(tex, samp, sto.uv3, sto.dx, sto.dy) * sto.w.z)

// ---------------------------------------------------------------- procedural rain ripples
// Returns a tangent-plane (xz) normal perturbation for up-facing surfaces. Two offset cell layers.
float2 XMRippleLayer(float2 p, float time)
{
    float2 cell = floor(p);
    float2 f = frac(p) - 0.5;
    float2 rnd = XMHash22(cell);
    float2 c = f - (rnd - 0.5) * 0.6;
    float t = frac(time + rnd.x);
    float d = length(c);
    float ring = d - t * 0.5;
    float wave = sin(ring * 40.0) * saturate(1.0 - abs(ring) * 12.0) * (1.0 - t);
    return (d > 1e-4 ? c / d : 0) * wave;
}

float2 XMRainRipples(float2 posXZ, float time)
{
    return XMRippleLayer(posXZ, time) + XMRippleLayer(posXZ * 1.37 + 0.5, time * 1.13 + 0.37);
}

#endif
