// 14 Dec 2026 (Zeno3, pit edge fix): the voxel pit ground takes the CURRENT terrain material - the slope-layer geological material
// (XA_GeologicalMaterial.hlsl: sediment on flats, scree, cliff rock by slope, strata, snow cap) - instead of the depth-class strata textures and the
// seam blend toward the old baked Moon_Albedo_8k colour, which no longer matches the surface since the material overhaul.
// Same formulas as XA_ApplyGeologicalMaterial, evaluated on the pit's own geometric normal. Globals only (copied from the moon material every frame by
// VoxelPatchMoonDigField.CopyMoonDetail); _VXG_On.x = 0 (default) leaves the old pit look untouched. Included by VX_MegaSurface.hlsl.
#ifndef VX_GEO_SURFACE_INCLUDED
#define VX_GEO_SURFACE_INCLUDED

float4 _VXG_On;        // x = 1 when the moon material has the geological material enabled and its textures bound
float4 _XA_GeoPlanet;
float4 _XA_GeoParams;
float4 _XA_GeoSlope2;
float4 _XA_GeoCap;
float4 _XA_GeoCapColor;
float4 _XA_GeoMix;
float4 _XA_GeoSediment;
float4 _XA_GeoScree;
float4 _XA_GeoBedrock;
float4 _XA_GeoStrata;
float4 _XA_GeoTiles;
float4 _XA_GeoLayer;
float4 _XA_GeoTexFade;
float4 _XA_GeoTexMean;
Texture2D _XA_SedAlbedo;
Texture2D _XA_SedNormal;
Texture2D _XA_ScrAlbedo;
Texture2D _XA_ScrNormal;
Texture2D _XA_BedAlbedo;
Texture2D _XA_BedNormal;
Texture2D _XA_CapAlbedo;
Texture2D _XA_CapNormal;
SamplerState vxg_trilinear_repeat_sampler;

float VXG_Hash(float3 p)
{
    p = frac(p * 0.3183099 + 0.1);
    p *= 17.0;
    return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float VXG_Noise(float3 x)
{
    float3 i = floor(x);
    float3 f = frac(x);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(lerp(VXG_Hash(i), VXG_Hash(i + float3(1, 0, 0)), f.x),
                     lerp(VXG_Hash(i + float3(0, 1, 0)), VXG_Hash(i + float3(1, 1, 0)), f.x), f.y),
                lerp(lerp(VXG_Hash(i + float3(0, 0, 1)), VXG_Hash(i + float3(0, 1, 1)), f.x),
                     lerp(VXG_Hash(i + float3(0, 1, 1)), VXG_Hash(i + float3(1, 1, 1)), f.x), f.y), f.z);
}

float3 VXG_Unpack(float4 t)
{
    float2 xy = t.xy * 2.0 - 1.0;
    return float3(xy, sqrt(saturate(1.0 - dot(xy, xy))));
}

float4 VXG_TriA(Texture2D t, float3 p, float3 dpx, float3 dpy, float3 w, float tile)
{
    float s = 1.0 / max(tile, 0.01);
    return t.SampleGrad(vxg_trilinear_repeat_sampler, p.zy * s, dpx.zy * s, dpy.zy * s) * w.x
         + t.SampleGrad(vxg_trilinear_repeat_sampler, p.xz * s, dpx.xz * s, dpy.xz * s) * w.y
         + t.SampleGrad(vxg_trilinear_repeat_sampler, p.xy * s, dpx.xy * s, dpy.xy * s) * w.z;
}

float3 VXG_TriN(Texture2D t, float3 p, float3 dpx, float3 dpy, float3 w, float tile, float3 n)
{
    float s = 1.0 / max(tile, 0.01);
    float3 tX = VXG_Unpack(t.SampleGrad(vxg_trilinear_repeat_sampler, p.zy * s, dpx.zy * s, dpy.zy * s));
    float3 tY = VXG_Unpack(t.SampleGrad(vxg_trilinear_repeat_sampler, p.xz * s, dpx.xz * s, dpy.xz * s));
    float3 tZ = VXG_Unpack(t.SampleGrad(vxg_trilinear_repeat_sampler, p.xy * s, dpx.xy * s, dpy.xy * s));
    tX = float3(tX.xy + n.zy, n.x);
    tY = float3(tY.xy + n.xz, n.y);
    tZ = float3(tZ.xy + n.xy, n.z);
    return normalize(tX.zyx * w.x + tY.xzy * w.y + tZ.xyz * w.z);
}

// Replaces the pit albedo / normal / smoothness with the terrain's slope-layer look. Returns true when it ran.
bool VX_ApplyGeoSurface(float3 wpos, float3 geomN, inout half3 albedo, inout float3 normalWS, inout half smoothness)
{
    if (_VXG_On.x < 0.5 || _XA_GeoParams.x < 0.5) return false;
    const float3 L = float3(0.299, 0.587, 0.114);
    float3x3 basis = (float3x3)_VXM_DetailBasis;
    float3 p    = mul(basis, wpos - _VXM_DetailAnchor.xyz);
    float3 dpx  = ddx(p);
    float3 dpy  = ddy(p);
    float3 radial = wpos - _XA_GeoPlanet.xyz;
    float radius = max(length(radial), 0.001);
    float3 up = radial / radius;
    float3 nW = normalize(geomN);
    float3 n0 = mul(basis, nW);
    float slope = 1.0 - saturate(dot(nW, up));
    float3 bodyDir = mul(basis, up);
    float3 bp = bodyDir * _XA_GeoPlanet.w;
    float elevM = radius - _XA_GeoPlanet.w;
    float elevation = saturate((elevM - _XA_GeoMix.z) / max(1.0, _XA_GeoMix.w));

    float rLarge = VXG_Noise(bp / 2200.0);
    float rMid   = VXG_Noise(bp / 520.0 + 17.3);
    float rSmall = VXG_Noise(bp / 120.0 + 41.7);
    float region = rLarge * 0.55 + rMid * 0.3 + rSmall * 0.15;
    float regS = saturate(_XA_GeoLayer.w);
    float jitter = (region - 0.5) * 0.04 * regS;
    float sScree = smoothstep(_XA_GeoParams.y + jitter, max(_XA_GeoParams.y + jitter + 1e-4, _XA_GeoParams.z + jitter), slope);
    float sRockSlope = smoothstep(_XA_GeoParams.w + jitter, max(_XA_GeoParams.w + jitter + 1e-4, _XA_GeoSlope2.x + jitter), slope);
    float rockPatch = smoothstep(0.45, 0.55, VXG_Noise(bp / max(1.0, _XA_GeoSlope2.z) + 5.3));
    float rockForce = smoothstep(_XA_GeoSlope2.w * 0.8, _XA_GeoSlope2.w, slope);
    float sRock = sRockSlope * max(lerp(1.0, rockPatch, saturate(_XA_GeoSlope2.y)), rockForce);
    float3 wt;
    wt.z = sRock;
    wt.y = sScree * (1.0 - sRock);
    wt.x = saturate(1.0 - wt.y - wt.z);
    float field = smoothstep(0.62, 0.8, rMid * 0.6 + rSmall * 0.4) * regS * 0.6;
    wt.y += wt.x * field;
    wt.x *= 1.0 - field;
    float cap = 0.0;
    UNITY_BRANCH
    if (_XA_GeoCap.x > 0.001)
    {
        float rampW = max(1.0, (_XA_GeoCap.z - _XA_GeoCap.y) * 0.13);
        float capNoise = smoothstep(0.393, 0.6, VXG_Noise(bp / 29.08 + 11.1));
        cap = saturate(smoothstep(_XA_GeoCap.z - rampW, _XA_GeoCap.z, elevM) + capNoise) * smoothstep(_XA_GeoCap.y - rampW, _XA_GeoCap.y, elevM);
        cap = saturate(cap - smoothstep(0.0, max(1e-4, _XA_GeoCap.w), slope)) * _XA_GeoCap.x;
    }

    float dist = distance(wpos, _WorldSpaceCameraPos);
    float texT = saturate(_XA_GeoLayer.x) * saturate(_XA_GeoTexFade.z) * (1.0 - smoothstep(_XA_GeoTexFade.x, max(_XA_GeoTexFade.x + 1.0, _XA_GeoTexFade.y), dist));
    float baseLum = dot((float3)albedo, L);
    float macroVar = lerp(0.75, 1.25, saturate(baseLum));
    float3 mean = max(_XA_GeoTexMean.xyz, 0.02);

    float4 aS = float4(_XA_GeoSediment.rgb, 0.2), aC = float4(_XA_GeoScree.rgb, 0.2), aB = float4(_XA_GeoBedrock.rgb, 0.2);
    float3 nS = n0, nC = n0, nB = n0;
    float3 h = 0.5;
    float macro = 1.0;
    float4 capTex = float4(_XA_GeoCapColor.rgb, 0.4);
    float3 capN = n0;
    UNITY_BRANCH
    if (texT > 0.001)
    {
        float3 tw = abs(n0); tw *= tw; tw *= tw;
        tw /= max(1e-5, tw.x + tw.y + tw.z);
        UNITY_BRANCH if (wt.x > 0.01) { aS = VXG_TriA(_XA_SedAlbedo, p, dpx, dpy, tw, _XA_GeoTiles.x); nS = VXG_TriN(_XA_SedNormal, p, dpx, dpy, tw, _XA_GeoTiles.x, n0); h.x = dot(aS.rgb, L) / mean.x * 0.5; }
        UNITY_BRANCH if (wt.y > 0.01) { aC = VXG_TriA(_XA_ScrAlbedo, p, dpx, dpy, tw, _XA_GeoTiles.y); nC = VXG_TriN(_XA_ScrNormal, p, dpx, dpy, tw, _XA_GeoTiles.y, n0); h.y = dot(aC.rgb, L) / mean.y * 0.5; }
        UNITY_BRANCH if (wt.z > 0.01) { aB = VXG_TriA(_XA_BedAlbedo, p, dpx, dpy, tw, _XA_GeoTiles.z); nB = VXG_TriN(_XA_BedNormal, p, dpx, dpy, tw, _XA_GeoTiles.z, n0); h.z = dot(aB.rgb, L) / mean.z * 0.5; }
        float4 aK = float4(_XA_GeoCapColor.rgb, 0.4);
        float3 nK = n0;
        UNITY_BRANCH if (cap > 0.01) { aK = VXG_TriA(_XA_CapAlbedo, p, dpx, dpy, tw, _XA_GeoTiles.x); nK = VXG_TriN(_XA_CapNormal, p, dpx, dpy, tw, _XA_GeoTiles.x, n0); }
        capTex = aK; capN = nK;
        float sM = 1.0 / max(_XA_GeoTiles.w, 1.0);
        float2 uvM = tw.x > tw.y && tw.x > tw.z ? p.zy : (tw.y > tw.z ? p.xz : p.xy);
        float2 gxM = tw.x > tw.y && tw.x > tw.z ? dpx.zy : (tw.y > tw.z ? dpx.xz : dpx.xy);
        float2 gyM = tw.x > tw.y && tw.x > tw.z ? dpy.zy : (tw.y > tw.z ? dpy.xz : dpy.xy);
        float mL = dot(_XA_BedAlbedo.SampleGrad(vxg_trilinear_repeat_sampler, uvM * sM + 0.37, gxM * sM, gyM * sM).rgb, L) / mean.z;
        macro = lerp(1.0, clamp(mL, 0.6, 1.4), saturate(_XA_GeoTexFade.w) * texT);
        float depth = max(_XA_GeoLayer.z, 0.01);
        float3 a = wt + saturate(h) * depth;
        float m = max(a.x, max(a.y, a.z)) - depth;
        float3 hb = max(a - m, 0.0) * step(0.0001, wt);
        hb /= max(1e-4, hb.x + hb.y + hb.z);
        wt = lerp(wt, hb, texT);
    }

    float tint = saturate(_XA_GeoMix.x);
    float3 cS = lerp(lerp(aS.rgb, _XA_GeoSediment.rgb * (dot(aS.rgb, L) / mean.x), tint), _XA_GeoSediment.rgb * macroVar, 1.0 - texT);
    float3 cC = lerp(lerp(aC.rgb, _XA_GeoScree.rgb    * (dot(aC.rgb, L) / mean.y), tint), _XA_GeoScree.rgb    * macroVar, 1.0 - texT);
    float3 cB = lerp(lerp(aB.rgb, _XA_GeoBedrock.rgb  * (dot(aB.rgb, L) / mean.z), tint), _XA_GeoBedrock.rgb  * macroVar, 1.0 - texT);

    float strataMask = saturate(wt.z + wt.y * 0.35) * saturate(_XA_GeoStrata.x);
    float strataVis = 0.0, strataTone = 1.0;
    UNITY_BRANCH
    if (strataMask > 0.001)
    {
        float spacing = max(_XA_GeoStrata.y, 0.25);
        float contrast = saturate(_XA_GeoStrata.z);
        float warp = ((VXG_Noise(bp / 900.0 + 3.1) - 0.5) * 2.0 + (VXG_Noise(bp / 230.0 + 9.7) - 0.5) * 0.6) * _XA_GeoStrata.w;
        float hh = (elevM + warp) / spacing;
        hh += 0.35 * sin(hh * 2.3248 + rLarge * 6.0);
        float bandId = floor(hh);
        float band = hh - bandId;
        float bandHash = frac(sin(bandId * 12.9898 + 78.233) * 43758.5453);
        float hash2 = frac(bandHash * 7.31 + 0.13);
        float seam = smoothstep(0.0, 0.07, band) * (1.0 - smoothstep(0.93, 1.0, band));
        float fine = sin((hh * 3.0 + bandHash) * 6.2831853);
        strataTone = lerp(1.0 - contrast, 1.0 + contrast, bandHash) * lerp(1.0 - contrast * 0.7, 1.0, seam) * (1.0 + fine * contrast * 0.2);
        strataVis = smoothstep(0.25, 0.55, VXG_Noise(bp / 180.0 + bandId * 1.7)) * 0.7 + 0.3;
        float3 bandColor = lerp(_XA_GeoBedrock.rgb, _XA_GeoSediment.rgb, step(0.62, bandHash) * 0.6);
        bandColor = lerp(bandColor, _XA_GeoBedrock.rgb * 0.55, step(0.8, hash2) * 0.7);
        float3 bandTex = bandColor / max(0.02, dot(_XA_GeoBedrock.rgb, L));
        float s = saturate(_XA_GeoStrata.x) * strataVis;
        cB = lerp(cB, lerp(cB, bandTex * dot(cB, L), 0.45) * strataTone, s);
        cC = lerp(cC, lerp(cC, bandTex * dot(cC, L), 0.45) * strataTone, s * 0.35);
    }

    float3 alb = (cS * wt.x + cC * wt.y + cB * wt.z) * macro;
    alb *= 1.0 + (region - 0.5) * 2.0 * _XA_GeoMix.y + elevation * 0.08;
    float hUnder = dot(saturate(h), wt);
    float capW = saturate(cap + (0.5 - hUnder) * _XA_GeoLayer.z * texT * cap * 2.0);
    float3 cK = lerp(lerp(capTex.rgb, _XA_GeoCapColor.rgb * (dot(capTex.rgb, L) / max(0.02, _XA_GeoTexMean.w)), tint), _XA_GeoCapColor.rgb * macroVar, 1.0 - texT);
    alb = lerp(alb, cK, capW);
    albedo = (half3)clamp(alb, 0.0, 0.9);

    UNITY_BRANCH
    if (texT > 0.001)
    {
        float3 nBlend = normalize(lerp(nS * wt.x + nC * wt.y + nB * wt.z, capN, capW));
        float3 n = normalize(lerp(n0, nBlend, saturate(texT * _XA_GeoLayer.y)));
        normalWS = normalize(mul(n, basis));
        float sm = lerp((aS.a * wt.x + aC.a * wt.y) * 0.6 + 0.18 * wt.z, capTex.a * 0.8, capW);
        smoothness = (half)lerp((float)smoothness, saturate(sm), texT);
    }
    return true;
}

#endif
