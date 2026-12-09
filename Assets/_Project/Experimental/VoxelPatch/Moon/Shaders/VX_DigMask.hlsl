// Experimental dig-anywhere mask (Anthony, 9 Dec 2026). Shared by the two experimental shader copies:
//   Xenoarch/Experimental/Landscape Close-Up Detail DigClip  - the moon's SGT surface, hidden where a pit is dug
//   Xenoarch/Experimental/Mega Lit DigClip                    - the voxel pit ground, shown ONLY where a pit is dug
// so exactly one of the two surfaces draws in every 0.25 m cell. Globals only (set by VoxelPatchMoonDigField); none of these
// names may appear in a Properties block. With _VX_DigMaskSlotOn all zero (the default) nothing is clipped anywhere.
//
// Atlas: R8, 256 x 256, point filtered. Slot s (0..3) owns the 128 x 128 quadrant at ((s & 1) * 128, (s >> 1) * 128); texel (i, j)
// of a slot is the 0.25 m cell [i, i+1] x [j, j+1] of that dig site's patch (patch-local x, z), 255 = dug.
#ifndef VX_DIG_MASK_INCLUDED
#define VX_DIG_MASK_INCLUDED

#if defined(VX_DIGMASK_LOAD)
Texture2D<float> _VX_DigMaskAtlas;              // read with Load (no sampler slot used)
#else
sampler2D _VX_DigMaskAtlas;                     // read with tex2Dlod at the texel centre (point filtered)
#endif
float4x4 _VX_DigMaskWorldToSite[4];             // world -> site patch-local metres (x, z across, y up from the patch bottom)
float4 _VX_DigMaskSlotOn;                       // 1 = slot active
float4 _VX_DigMaskParams;                       // x = cells per metre (4), y = cells per slot side (128), z = 1 / atlas size, w = unused
float4 _VX_DigMaskHeight;                       // x, y = site-local height range the mask applies in (keeps the prism off the far side)

float VX_DigMaskSlot(float4x4 worldToSite, float2 quadrant, float3 positionWS)
{
    float3 p = mul(worldToSite, float4(positionWS, 1.0)).xyz;
    if (p.y < _VX_DigMaskHeight.x || p.y > _VX_DigMaskHeight.y) return 0.0;
    float2 t = floor(p.xz * _VX_DigMaskParams.x);
    if (t.x < 0.0 || t.y < 0.0 || t.x >= _VX_DigMaskParams.y || t.y >= _VX_DigMaskParams.y) return 0.0;
    float2 atlas = t + quadrant * _VX_DigMaskParams.y;
#if defined(VX_DIGMASK_LOAD)
    return _VX_DigMaskAtlas.Load(int3((int)atlas.x, (int)atlas.y, 0));
#else
    return tex2Dlod(_VX_DigMaskAtlas, float4((atlas + 0.5) * _VX_DigMaskParams.z, 0.0, 0.0)).r;
#endif
}

// 1 if this world position lies in a dug cell of any active dig site, else 0.
float VX_DigMasked(float3 positionWS)
{
    float m = 0.0;
    if (_VX_DigMaskSlotOn.x > 0.5) m = max(m, VX_DigMaskSlot(_VX_DigMaskWorldToSite[0], float2(0.0, 0.0), positionWS));
    if (_VX_DigMaskSlotOn.y > 0.5) m = max(m, VX_DigMaskSlot(_VX_DigMaskWorldToSite[1], float2(1.0, 0.0), positionWS));
    if (_VX_DigMaskSlotOn.z > 0.5) m = max(m, VX_DigMaskSlot(_VX_DigMaskWorldToSite[2], float2(0.0, 1.0), positionWS));
    if (_VX_DigMaskSlotOn.w > 0.5) m = max(m, VX_DigMaskSlot(_VX_DigMaskWorldToSite[3], float2(1.0, 1.0), positionWS));
    return m > 0.5 ? 1.0 : 0.0;
}

// Moon surface: multiply its alpha by this (0 in dug cells, so the alpha test discards it).
float VX_DigKeepLandscape(float3 positionWS) { return 1.0 - VX_DigMasked(positionWS); }

// Voxel pit ground: discard everywhere except dug cells (untouched voxels never draw, in any pass).
void VX_DigClipVoxel(float3 positionWS) { clip(VX_DigMasked(positionWS) - 0.5); }

#endif
