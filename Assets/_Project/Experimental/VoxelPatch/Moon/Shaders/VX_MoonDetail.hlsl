// Experimental (Anthony, 9 Dec 2026): pit ground shaded like the moon surface around it. A copy of XA_ApplyCloseUpDetail (the moon's
// close-up lunar detail, XA_LandscapeCloseUpDetail*.shader, t783) for the Mega Lit DigClip pit shader: the same two triplanar layers
// (rock medium tile, regolith fine tile) in the same moon-fixed frame, so the texture pattern and brightness carry straight across the
// clip edge. Globals only, copied from the moon material every frame by VoxelPatchMoonDigField (_VXM_DetailFade.z = 0 turns it off).
// Needs XenoMegaCommon.hlsl (for sampler_XMTrilinearRepeat) included first.
#ifndef VX_MOON_DETAIL_INCLUDED
#define VX_MOON_DETAIL_INCLUDED

TEXTURE2D(_VXM_DetailAlbedo);
TEXTURE2D(_VXM_DetailNormal);
TEXTURE2D(_VXM_RockAlbedo);
TEXTURE2D(_VXM_RockNormal);
float4   _VXM_DetailAnchor;
float4x4 _VXM_DetailBasis;
float4   _VXM_DetailTiles;
float4   _VXM_DetailFade;
float4   _VXM_DetailStrength;

float3 VXM_UnpackN(float4 t)
{
    float2 xy = t.xy * 2.0 - 1.0;
    return float3(xy, sqrt(saturate(1.0 - dot(xy, xy))));
}

void VXM_Tri(TEXTURE2D_PARAM(albedoTex, albedoSmp), TEXTURE2D_PARAM(normalTex, normalSmp), float3 p, float3 dpx, float3 dpy, float tile,
    float3 n, float3 w, out float lum, out float3 nOut)
{
    float s = 1.0 / tile;
    float2 uvX = p.zy * s, uvY = p.xz * s, uvZ = p.xy * s;
    float2 xX = dpx.zy * s, yX = dpy.zy * s;
    float2 xY = dpx.xz * s, yY = dpy.xz * s;
    float2 xZ = dpx.xy * s, yZ = dpy.xy * s;
    const float3 L = float3(0.299, 0.587, 0.114);
    lum = dot(SAMPLE_TEXTURE2D_GRAD(albedoTex, albedoSmp, uvX, xX, yX).rgb, L) * w.x
        + dot(SAMPLE_TEXTURE2D_GRAD(albedoTex, albedoSmp, uvY, xY, yY).rgb, L) * w.y
        + dot(SAMPLE_TEXTURE2D_GRAD(albedoTex, albedoSmp, uvZ, xZ, yZ).rgb, L) * w.z;
    float3 tX = VXM_UnpackN(SAMPLE_TEXTURE2D_GRAD(normalTex, normalSmp, uvX, xX, yX));
    float3 tY = VXM_UnpackN(SAMPLE_TEXTURE2D_GRAD(normalTex, normalSmp, uvY, xY, yY));
    float3 tZ = VXM_UnpackN(SAMPLE_TEXTURE2D_GRAD(normalTex, normalSmp, uvZ, xZ, yZ));
    tX = float3(tX.xy + n.zy, n.x);
    tY = float3(tY.xy + n.xz, n.y);
    tZ = float3(tZ.xy + n.xy, n.z);
    nOut = normalize(tX.zyx * w.x + tY.xzy * w.y + tZ.xyz * w.z);
}

void VX_ApplyMoonDetail(float3 wpos, inout half3 albedo, inout float3 normalWS)
{
    if (_VXM_DetailFade.z < 0.5) return;
    float3x3 basis = (float3x3)_VXM_DetailBasis;
    float3 p   = mul(basis, wpos - _VXM_DetailAnchor.xyz);
    float3 dpx = ddx(p);
    float3 dpy = ddy(p);
    float3 ng  = cross(dpy, dpx);
    float  ngl = length(ng);
    float3 w   = ngl > 1e-12 ? abs(ng / ngl) : float3(0, 1, 0);
    w = w * w; w = w * w;
    w /= max(1e-5, w.x + w.y + w.z);
    float dist = distance(wpos, _WorldSpaceCameraPos);
    float fade = (1.0 - smoothstep(_VXM_DetailFade.x, _VXM_DetailFade.y, dist)) * _VXM_DetailFade.z;
    UNITY_BRANCH
    if (fade > 0.001)
    {
        float3 n0 = mul(basis, normalWS);
        float lumM, lumF;
        float3 nM, nF;
        VXM_Tri(TEXTURE2D_ARGS(_VXM_RockAlbedo, sampler_XMTrilinearRepeat), TEXTURE2D_ARGS(_VXM_RockNormal, sampler_XMTrilinearRepeat),
            p, dpx, dpy, _VXM_DetailTiles.y, n0, w, lumM, nM);
        float3 n1 = normalize(lerp(n0, nM, saturate(_VXM_DetailStrength.w * fade)));
        VXM_Tri(TEXTURE2D_ARGS(_VXM_DetailAlbedo, sampler_XMTrilinearRepeat), TEXTURE2D_ARGS(_VXM_DetailNormal, sampler_XMTrilinearRepeat),
            p, dpx, dpy, _VXM_DetailTiles.x, n1, w, lumF, nF);
        float3 n2 = normalize(lerp(n1, nF, saturate(_VXM_DetailStrength.y * fade)));
        float rM = clamp(lumM / max(0.02, _VXM_DetailTiles.w), 0.45, 1.7);
        float rF = clamp(lumF / max(0.02, _VXM_DetailTiles.z), 0.4, 1.8);
        albedo *= (half)lerp(1.0, rM, saturate(_VXM_DetailStrength.z * fade));
        albedo *= (half)lerp(1.0, rF, saturate(_VXM_DetailStrength.x * fade));
        normalWS = normalize(mul(n2, basis));
    }
}

#endif
