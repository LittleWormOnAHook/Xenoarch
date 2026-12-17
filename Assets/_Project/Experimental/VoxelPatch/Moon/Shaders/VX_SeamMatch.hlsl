// Seam material match (Anthony, 11 Dec 2026, step 1 of the edge polish plan). Included by VX_MegaSurface.hlsl only (voxel pit ground), after
// VX_DigMask.hlsl / VX_MoonDetail.hlsl and before VX_StrataTex.hlsl. Globals only (set by VoxelPatchSeamMatch, no keyword, no material
// property, so there are no new shader variants); _VX_SeamParams.x = 0 (the default) leaves every pixel exactly as it was.
//
// Where the pit ground meets the moon surface the two materials used to differ (strata rock vs the moon's own colour), which made the dither dots and
// the rim the most visible thing on screen. Inside a band measured from the moon's clip edge, the voxel material is blended toward what the moon
// shader shows there:
//   weight  : 1 at the moon's clip edge (cut distance sd.x = -erode), falling smoothly to 0 `band` cells inside the dug / raised area. The cut distance is the
//             one the clip already fetched (VX_SeamClipVoxel remembers it), so there is no extra atlas read, and it follows the real dig / mound contour.
//   albedo  : the moon's colour source, Moon_Albedo_8k (the SgtSphereLandscape.AlbedoTex that SGT bakes into the surface), sampled equirectangularly in the
//             landscape-local direction exactly like SgtSphereLandscape.shader does (u = atan2(z, x) / 2 pi + 0.5, v = asin(y) / pi + 0.5). The moon's close-up
//             luminance ratios are then applied by VX_ApplyMoonDetail as before, so the colour lands where the moon's own pixel is.
//   normal  : the strata normal map fades back to the mesh normal (VX_ApplyMoonDetail then adds the same detail normal as the moon).
//   smooth  : metallic -> 0, occlusion -> 1, smoothness -> the moon's (SGT writes 0 unless a biome sets it).
// Steep walls keep their rock (weight scaled toward `wall` below ~70 degrees from the site up), since the 2D cut distance says nothing about depth there.
// Away from the band the weight is exactly 0 and none of this runs (UNITY_BRANCH), so the exposed rock detail is untouched.
#ifndef VX_SEAM_MATCH_INCLUDED
#define VX_SEAM_MATCH_INCLUDED

TEXTURE2D(_VX_SeamMoonAlbedo);
float4   _VX_SeamParams;       // x = on, y = band (cells, 0.25 m), z = strength 0..1, w = weight kept on steep walls 0..1
float4   _VX_SeamParams2;      // x = moon smoothness, y = planet-fixed strata uv on, z = moon albedo bound
float4x4 _VX_SeamW2L;          // world -> landscape local (rotation / scale part used)
float4   _VX_SeamAnchorW;      // xyz = anchor in world (the close-up detail's snapped anchor)
float4   _VX_SeamAnchorL;      // xyz = the same anchor in landscape-local units (exact multiples of the 256 m grid)
float4x4 _VX_SeamStrataM;      // rotation: world now -> the world frame at start (the moon-fixed frame the strata uvs live in)
float4   _VX_SeamStrataA;      // xyz = moon-fixed (start-frame) position of the anchor

// Cut / show distance (cells) and site up of the fragment, remembered by VX_SeamClipVoxel (XMClip, called first by every pass).
static float2 g_VX_SeamSd = float2(1e3, 1e3);
static float3 g_VX_SeamUp = float3(0.0, 1.0, 0.0);

// Same as VX_DigClipVoxel (VX_DigMask.hlsl), plus it keeps what the one mask lookup returned.
void VX_SeamClipVoxel(float3 positionWS)
{
    if (!VX_DigAnySlot()) { clip(-1.0); return; }
    float2 sd; float3 up;
    VX_DigNearest(positionWS, sd, up);
    g_VX_SeamSd = sd;
    g_VX_SeamUp = up;
    clip(_VX_DigRim.z - sd.y);
}

float VX_SeamWeight(float3 geomN)
{
    if (_VX_SeamParams.x < 0.5 || _VX_SeamParams2.z < 0.5) return 0.0;
    float inward = -(g_VX_SeamSd.x + _VX_DigRim.x);                       // cells inside the moon's clip edge (> 0 where the pit ground shows)
    float t = saturate(inward / max(_VX_SeamParams.y, 0.05));
    float w = 1.0 - t * t * (3.0 - 2.0 * t);
    float flatness = smoothstep(0.35, 0.8, dot(geomN, g_VX_SeamUp));
    return w * lerp(_VX_SeamParams.w, 1.0, flatness) * _VX_SeamParams.z;
}

// The moon's macro colour under this world position (linear), as SgtSphereLandscape.shader bakes it.
float3 VX_SeamMoonMacro(float3 positionWS)
{
    float3 pl = _VX_SeamAnchorL.xyz + mul((float3x3)_VX_SeamW2L, positionWS - _VX_SeamAnchorW.xyz);
    float3 d = pl * rsqrt(max(dot(pl, pl), 1e-12));
    float u = atan2(d.z, d.x) * 0.15915494 + 0.5;
    float v = asin(clamp(d.y, -1.0, 1.0)) * 0.31830989 + 0.5;
    return SAMPLE_TEXTURE2D_LOD(_VX_SeamMoonAlbedo, sampler_XMTrilinearRepeat, float2(u, v), 0).rgb;
}

// ---- PFF C43 Planet Forge surface on the undug voxel ground. The exposed ground inherits PF's own surface (planet albedo map + colour / texture features, see
// VX_PfSurface.hlsl; inputs published by PffPfSurface). Everything below ground and around real edits keeps the excavation strata: the weight is 0 within
// _PffGround.y dug-distance cells of any cell altered by a real edit (_PffDugAtlas, distance to altered columns only, no hole disc) and 1 beyond _PffGround.z.
#include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_PfSurface.hlsl"
sampler2D _PffDugAtlas;                         // R = distance (cells, VoxelPatchDigLayout encoding) to cells altered by real edits
float4 _PffGround;                              // x = on, y = dug distance (cells) where the PF surface starts, z = where it is complete

void VX_PffGroundBlend(float3 positionWS, float3 geomN, inout half3 albedo, inout half metallic, inout half occlusion, inout half smoothness, inout float3 normalWS)
{
    int s = g_VX_DigSlot;
    float3 p = mul(_VX_DigMaskWorldToSite[s], float4(positionWS, 1.0)).xyz;
    float3 pdx = ddx(p), pdy = ddy(p);          // uniform flow (before any branch)
    float n = _VX_DigMaskParams.y, cpm = _VX_DigMaskParams.x;
    float2 q = float2(s & 1, s >> 1);
    float2 cell = clamp(p.xz * cpm, 0.5, n - 0.5);
    float dug = (0.5 - tex2Dlod(_PffDugAtlas, float4((q * n + cell) * _VX_DigMaskParams.z, 0.0, 0.0)).r) * 2.0 * _VX_DigRim.w;
    float w = smoothstep(_PffGround.y, _PffGround.z, dug) * smoothstep(0.55, 0.85, dot(geomN, g_VX_SeamUp));
    if (w < 0.002) return;
    float3 col; float sm, oc; float3 nP;
    if (!VX_PfSurface(s, p, pdx, pdy, geomN, g_VX_SeamUp, col, sm, oc, nP)) return;
    albedo = (half3)lerp((float3)albedo, col, w);
    metallic = (half)lerp((float)metallic, 0.0, w);
    occlusion = (half)lerp((float)occlusion, oc, w);
    smoothness = (half)lerp((float)smoothness, sm, w);
    float3 nPF = normalize(mul(nP, (float3x3)_VX_DigMaskWorldToSite[s]));   // C50: PF's own shading normal (native topology), patch -> world
    normalWS = normalize(lerp(normalWS, nPF, w));
}

// Called after the strata and before VX_ApplyMoonDetail.
void VX_SeamBlend(float3 positionWS, float3 geomN, inout half3 albedo, inout half metallic, inout half occlusion, inout half smoothness, inout float3 normalWS)
{
    if (_PffGround.x > 0.5) { VX_PffGroundBlend(positionWS, geomN, albedo, metallic, occlusion, smoothness, normalWS); return; }
    float w = VX_SeamWeight(geomN);
    UNITY_BRANCH
    if (w > 0.002)
    {
        float3 macro = VX_SeamMoonMacro(positionWS);
        albedo = (half3)lerp((float3)albedo, macro, w);
        metallic = (half)lerp((float)metallic, 0.0, w);
        occlusion = (half)lerp((float)occlusion, 1.0, w);
        smoothness = (half)lerp((float)smoothness, _VX_SeamParams2.x, w);
        normalWS = normalize(lerp(normalWS, geomN, w));
    }
}

// Strata triplanar in the moon-fixed frame (the world frame at start, carried with the moon): the same crisp world-axis projection as before while the moon
// is where it started, and it cannot swim if the moon is ever re-posed. nQ = the surface normal in that frame; convert the result back with mul(n, M).
bool VX_SeamPlanetStrata() { return _VX_SeamParams.x > 0.5 && _VX_SeamParams2.y > 0.5; }

XMTriplanar VX_SeamStrataTriplanar(float3 positionWS, float3 normalWS, out float3 nQ)
{
    float3x3 M = (float3x3)_VX_SeamStrataM;
    float3 q = _VX_SeamStrataA.xyz + mul(M, positionWS - _VX_SeamAnchorW.xyz);
    nQ = mul(M, normalWS);
    XMTriplanar t;
    float3 p = q * _TriplanarScale;
    t.uvX = p.zy; t.uvY = p.xz; t.uvZ = p.xy;
    float3 w = pow(abs(nQ), max(_TriplanarSharpness, 1.0));
    t.weights = w / max(dot(w, 1.0), 1e-4);
    return t;
}

#endif
