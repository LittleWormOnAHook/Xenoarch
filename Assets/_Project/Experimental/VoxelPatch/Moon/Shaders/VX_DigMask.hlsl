// Experimental dig-anywhere mask (Anthony, 9 Dec 2026). Shared by the two experimental shader copies:
//   Xenoarch/Experimental/Landscape Close-Up Detail DigClip  - the moon's SGT surface, hidden only well inside dug ground
//   Xenoarch/Experimental/Mega Lit DigClip                    - the voxel pit ground, drawn only around dug ground
// Globals only (set by VoxelPatchMoonDigField); none of these names may appear in a Properties block. With _VX_DigMaskSlotOn all
// zero (the default) nothing is clipped anywhere.
//
// Pit edges "match and blend" (rim fix, 9 Dec 2026). Atlas: RG8, (2 * cells) square (320 x 320 for 40 m sites at 0.25 m), read with explicit bilinear (4 texel fetches). Slot s (0..3)
// owns the cells x cells quadrant (160 x 160) at ((s & 1) * cells, (s >> 1) * cells); texel (i, j) is the 0.25 m cell [i, i+1] x [j, j+1] of that site's patch
// (patch-local x, z). Both channels are encoded signed distances in cells (VoxelPatchDigLayout.EncodeSd: v = 0.5 - sd / (2 * range)):
//   R = cut  : distance to cells whose ground really moved. The moon is kept where sd > -erode, dithered away over a short `band` of cells inside
//              (screen-pixel interleaved-gradient noise in the colour passes only; shadow, depth, depth-normals, motion and meta passes use one
//              hard threshold at the middle of the band, so shadows never show the pattern and the two shaders agree there).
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
float4 _VX_DigMaskParams;                       // x = cells per metre (4), y = cells per slot side (160), z = 1 / atlas size, w = unused
float4 _VX_DigMaskHeight;                       // x, y = site-local height range the mask applies in (keeps the prism off the far side)
float4 _VX_DigRim;                              // x = erode (cells), y = dither band (cells), z = show dilate (cells), w = field range (cells)
float4 _VX_DigRim2;                             // x = tuck (m), y = extra skirt drop at the show edge (m), z = dither cell (screen pixels), w = unused

static int g_VX_DigSlot = 0;                     // PFF C42: slot index of the nearest site, set by VX_DigNearest (read by the ground-match blend)
float4 _VX_DigRim3;                              // x = hide depth (m): how far the voxel ground sinks under the moon outside the cut, y = ramp length (cells),
                                                 // z = margin (cells) past the moon's always-drawn edge before the sink starts (no slot at the join)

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
            if (d.y < sd.y) { sd = d; upWS = normalize(_VX_DigMaskWorldToSite[s][1].xyz); g_VX_DigSlot = s; }
        }
    }
}

// Interleaved gradient noise (Jimenez), one value per `dither cell` screen pixels. Static (no time term), so the edge does not crawl.
float VX_DigScreenNoise(float2 screenUV)
{
    float2 pixel = floor(screenUV * _ScreenParams.xy / max(_VX_DigRim2.z, 1.0));
    return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

// The one hard threshold: the middle of the dither band. Used by every non-colour pass of the moon shader (shadow caster, depth, depth
// normals, motion, meta, picking), so shadows and the depth texture see a clean, consistent edge. The voxel ground never dithers: it draws
// wherever sd.y < dilate in every pass, which always covers everything this threshold clips.
float VX_DigKeepLandscapeHard(float3 positionWS)
{
    if (!VX_DigAnySlot()) return 1.0;
    float2 sd; float3 up;
    VX_DigNearest(positionWS, sd, up);
    return sd.x > -(_VX_DigRim.x + 0.5 * _VX_DigRim.y) ? 1.0 : 0.0;
}

// Moon surface, called from SSS_Frag in every pass. Colour passes (forward, gbuffer, built-in forward / deferred) dither the clip with
// screen-pixel noise across the band; all other passes use the hard threshold above.
void VX_DigLandscapeSurface(inout float alpha, float3 positionWS, float2 screenUV)
{
    if (!VX_DigAnySlot()) return;
#if defined(_SSS_PASS_UNIVERSAL_FORWARD) || defined(_SSS_PASS_GBUFFER) || defined(_SSS_PASS_BUILTIN_FORWARD) || defined(_SSS_PASS_BUILTIN_FORWARDADD) || defined(_SSS_PASS_BUILTIN_DEFERRED)
    float2 sd; float3 up;
    VX_DigNearest(positionWS, sd, up);
    alpha *= sd.x > -(_VX_DigRim.x + _VX_DigRim.y * VX_DigScreenNoise(screenUV)) ? 1.0 : 0.0;
#else
    alpha *= VX_DigKeepLandscapeHard(positionWS);
#endif
}
// Voxel pit ground: discard everywhere except around altered cells (untouched voxels never draw, in any pass).
void VX_DigClipVoxel(float3 positionWS)
{
    if (!VX_DigAnySlot()) { clip(-1.0); return; }
    float2 sd; float3 up;
    VX_DigNearest(positionWS, sd, up);
    clip(_VX_DigRim.z - sd.y);
}

// Voxel pit ground, vertex stage (visual only, colliders untouched). Inside the moon's cut the voxel ground is the real pit surface and is
// not moved. Outside it the voxel ground must stay hidden under the moon: a small constant tuck where the moon is drawn, then a shallow
// extra sink (`hide`, default 12 cm over `ramp` cells) that starts only `margin` cells past the moon's always-drawn edge, plus a short skirt
// over the last cell of the drawn area. History: the 4:4x PM fix sank 1 m right at the moon's edge to hide a plate caused by seeding from an
// unsettled SGT LOD mesh; a deep sink right at the join can open a see-through slot under the moon's edge at grazing angles, so (5:24 PM) the
// seeding waits for a settled LOD instead (flush ground) and the sink is shallow and starts past the join.
float3 VX_DigTuckWS(float3 positionWS)
{
    if (!VX_DigAnySlot()) return positionWS;
    float2 sd; float3 up;
    VX_DigNearest(positionWS, sd, up);
    float erode = _VX_DigRim.x, band = max(_VX_DigRim.y, 1e-3), dilate = _VX_DigRim.z;
    float kept = saturate((sd.x + erode + band) / band);
    float skirt = saturate(sd.y - (dilate - 1.0));
    float deep = saturate((sd.x + erode - _VX_DigRim3.z) / max(_VX_DigRim3.y, 1e-3));
    deep = deep * deep * (3.0 - 2.0 * deep);
    return positionWS - up * (_VX_DigRim2.x * kept + _VX_DigRim2.y * skirt + _VX_DigRim3.x * deep);
}

// Moon cutout lip (11 Dec 2026, Ceti polish B): within ~0.3 m outside the moon's clip edge (and just inside it) the moon surface is
// curved smoothly down, up to ~6 cm at the edge, so its rim dips into the voxel pit wall and hides the thin dark seam along the rim.
// Visual only; terrain farther than the band from any dug edge is untouched. Called from SSS_Vert in every pass.
float3 VX_DigLipDipWS(float3 positionWS)
{
    if (!VX_DigAnySlot()) return positionWS;
    float2 sd; float3 up;
    VX_DigNearest(positionWS, sd, up);
    float cpm = max(_VX_DigMaskParams.x, 1e-3);            // cells per metre (4)
    float edge = -(_VX_DigRim.x + 0.5 * _VX_DigRim.y);     // the hard clip edge (middle of the dither band), cells
    float wOut = 0.30 * cpm, wIn = 0.20 * cpm;
    float d = sd.x - edge;                                 // > 0 outside the cut
    float t = d >= 0.0 ? saturate(1.0 - d / wOut) : saturate(1.0 + d / wIn);
    t = t * t * (3.0 - 2.0 * t);
    return positionWS - up * (0.06 * t);
}
#endif

