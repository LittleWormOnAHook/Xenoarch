// Experimental dig-anywhere mask (Anthony, 9 Dec 2026). Shared by the two experimental shader copies:
//   Xenoarch/Experimental/Landscape Close-Up Detail DigClip  - the moon's SGT surface, hidden only well inside dug ground
//   Xenoarch/Experimental/Mega Lit DigClip                    - the voxel pit ground, drawn only around dug ground
// Globals only (set by VoxelPatchMoonDigField); none of these names may appear in a Properties block. With _VX_DigMaskSlotOn all
// zero (the default) nothing is clipped anywhere.
//
// Pit edges "match and blend" (rim fix, 9 Dec 2026). Atlas: RG8, 256 x 256, read with explicit bilinear (4 texel fetches). Slot s (0..3)
// owns the 128 x 128 quadrant at ((s & 1) * 128, (s >> 1) * 128); texel (i, j) is the 0.25 m cell [i, i+1] x [j, j+1] of that site's patch
// (patch-local x, z). Both channels are encoded signed distances in cells (VoxelPatchDigLayout.EncodeSd: v = 0.5 - sd / (2 * range)):
//   R = cut  : distance to cells whose ground really moved. The moon is kept where sd > -erode, dithered away over `band` cells inside.
//   G = show : distance to every altered cell. The voxel ground draws where sd < dilate (always past the moon's clip edge), and is
//              tucked a few cm under the moon wherever the moon is still drawn (plus a deeper skirt at its outer edge), so the two
//              surfaces overlap instead of butting together: no black gap, no visible step.
#ifndef VX_DIG_MASK_INCLUDED
#define VX_DIG_MASK_INCLUDED

#if defined(VX_DIGMASK_LOAD)
Texture2D<float2> _VX_DigMaskAtlas;             // read with Load (no sampler slot used)
#else
sampler2D _VX_DigMaskAtlas;                     // read with tex2Dlod at texel centres
#endif
float4x4 _VX_DigMaskWorldToSite[4];             // world -> site patch-local metres (x, z across, y up from the patch bottom)
float4 _VX_DigMaskSlotOn;                       // 1 = slot active
float4 _VX_DigMaskParams;                       // x = cells per metre (4), y = cells per slot side (128), z = 1 / atlas size, w = unused
float4 _VX_DigMaskHeight;                       // x, y = site-local height range the mask applies in (keeps the prism off the far side)
float4 _VX_DigRim;                              // x = erode (cells), y = dither band (cells), z = show dilate (cells), w = field range (cells)
float4 _VX_DigRim2;                             // x = tuck (m), y = extra skirt drop at the show edge (m), z = dither cell (m), w = unused

float2 VX_DigFetch(float2 texel)
{
#if defined(VX_DIGMASK_LOAD)
    return _VX_DigMaskAtlas.Load(int3((int)texel.x, (int)texel.y, 0));
#else
    return tex2Dlod(_VX_DigMaskAtlas, float4((texel + 0.5) * _VX_DigMaskParams.z, 0.0, 0.0)).rg;
#endif
}

// Signed distances (cells): x = cut, y = show. Far outside (+range) when the point is off this site.
float2 VX_DigSlotSd(float4x4 worldToSite, float2 quadrant, float3 positionWS)
{
    float range = _VX_DigRim.w;
    float3 p = mul(worldToSite, float4(positionWS, 1.0)).xyz;
    if (p.y < _VX_DigMaskHeight.x || p.y > _VX_DigMaskHeight.y) return float2(range, range);
    float n = _VX_DigMaskParams.y;
    float2 f = p.xz * _VX_DigMaskParams.x - 0.5;
    if (f.x < -1.0 || f.y < -1.0 || f.x > n || f.y > n) return float2(range, range);
    float2 i0 = floor(f);
    float2 t = f - i0;
    float2 a = clamp(i0, 0.0, n - 1.0), b = clamp(i0 + 1.0, 0.0, n - 1.0);
    float2 o = quadrant * n;
    float2 v00 = VX_DigFetch(o + float2(a.x, a.y)), v10 = VX_DigFetch(o + float2(b.x, a.y));
    float2 v01 = VX_DigFetch(o + float2(a.x, b.y)), v11 = VX_DigFetch(o + float2(b.x, b.y));
    float2 v = lerp(lerp(v00, v10, t.x), lerp(v01, v11, t.x), t.y);
    return (0.5 - v) * 2.0 * range;
}

bool VX_DigAnySlot() { return dot(_VX_DigMaskSlotOn, _VX_DigMaskSlotOn) > 0.25; }

// Nearest site (smallest show distance): sd pair and that site's up vector in world space.
void VX_DigNearest(float3 positionWS, out float2 sd, out float3 upWS)
{
    float range = _VX_DigRim.w;
    sd = float2(range, range);
    upWS = float3(0.0, 1.0, 0.0);
    [unroll] for (int s = 0; s < 4; s++)
    {
        if (_VX_DigMaskSlotOn[s] > 0.5)
        {
            float2 q = float2(s & 1, s >> 1);
            float2 d = VX_DigSlotSd(_VX_DigMaskWorldToSite[s], q, positionWS);
            if (d.y < sd.y) { sd = d; upWS = normalize(_VX_DigMaskWorldToSite[s][1].xyz); }
        }
    }
}

float VX_DigNoise(float3 positionWS)
{
    float3 q = floor(positionWS / max(_VX_DigRim2.z, 1e-3));
    q = frac(q * 0.1031);
    q += dot(q, q.zyx + 31.32);
    return frac((q.x + q.y) * q.z);
}

// Moon surface: multiply its alpha by this (0 well inside dug ground, dithered across the rim band, 1 elsewhere).
float VX_DigKeepLandscape(float3 positionWS)
{
    if (!VX_DigAnySlot()) return 1.0;
    float2 sd; float3 up;
    VX_DigNearest(positionWS, sd, up);
    float threshold = -(_VX_DigRim.x + _VX_DigRim.y * VX_DigNoise(positionWS));
    return sd.x > threshold ? 1.0 : 0.0;
}

// Voxel pit ground: discard everywhere except around altered cells (untouched voxels never draw, in any pass).
void VX_DigClipVoxel(float3 positionWS)
{
    if (!VX_DigAnySlot()) { clip(-1.0); return; }
    float2 sd; float3 up;
    VX_DigNearest(positionWS, sd, up);
    clip(_VX_DigRim.z - sd.y);
}

// Voxel pit ground, vertex stage: tuck the surface under the moon wherever the moon is still drawn (0 where the moon is fully cut away,
// the full tuck where it is always kept), plus a deeper skirt over the last cell of the drawn area. Visual only: colliders are untouched.
float3 VX_DigTuckWS(float3 positionWS)
{
    if (!VX_DigAnySlot()) return positionWS;
    float2 sd; float3 up;
    VX_DigNearest(positionWS, sd, up);
    float erode = _VX_DigRim.x, band = max(_VX_DigRim.y, 1e-3), dilate = _VX_DigRim.z;
    float kept = saturate((sd.x + erode + band) / band);
    float skirt = saturate(sd.y - (dilate - 1.0));
    return positionWS - up * (_VX_DigRim2.x * kept + _VX_DigRim2.y * skirt);
}

#endif
