// PFF C43: Planet Forge surface material on the voxel ground. A port (read-only source: Assets/Plugins/CW/.../SgtFeature.cginc + SgtSphereLandscape.shader) of the
// colour part of SGT's per-chunk bake (CW_ContributeColorFeatures): planet albedo map -> global colour features (gradient / mask atlases) -> global texture
// features (albedo atlas by height, slope, mask, with the same noise-hash tiling). The inputs are PF's own: PffPfSurface copies them from the landscape's blit
// material to globals named _PfCw* (same data, no copy of any colour). Per site slot, PffPfSurface publishes the planet coordinates linearised around the patch
// centre in doubles (_PfS0..7), so the 40 m patch gets full precision texture coordinates. Not ported: local features, pole blend beyond pole2.
// C50: global topology detail ported (PF_Topology, defined below before its use): the undug top gets PF's own shading normal and the colour uses its slope / strata.
#ifndef VX_PF_SURFACE_INCLUDED
#define VX_PF_SURFACE_INCLUDED

#define PF_FEATURES 128
float4 _PfCwFeatureRangeColor;      // x/y global colour features, z/w local (unused)
float4 _PfCwFeatureRangeTexture;
float4 _PfCwFeatureDataA[PF_FEATURES]; float4 _PfCwFeatureDataB[PF_FEATURES]; float4 _PfCwFeatureDataC[PF_FEATURES];
float4 _PfCwFeatureDataD[PF_FEATURES]; float4 _PfCwFeatureDataE[PF_FEATURES];
// C44: no samplers of our own. The voxel shader already sits at the D3D11 ps_5_0 limit of 16 samplers, and the 8 extra samplers of the first C43 version
// made ForwardLit fail ("maximum ps_5_0 sampler register index (16) exceeded"), which drew the patch magenta. Every PF texture is sampled through the
// voxel shader's existing sampler_XMTrilinearRepeat.
Texture2DArray _PfCwAlbedoAtlas;
Texture2DArray _PfCwNormalAtlas;
Texture2DArray _PfCwGradientAtlas;
Texture2DArray _PfCwDetailAtlas;
Texture2DArray _PfCwMaskTopologyAtlas;
Texture2D _PfCwNoiseTex;
Texture2D _PfCwAlbedo;
Texture2D _PfCwTopology;
#define PF_S sampler_XMTrilinearRepeat
float4 _PfCwTopologyData;            // x,y gradient scale, z strata scale
float4 _PfCwTopologyRange;          // x,y height decode (unused: height comes from the voxel position)
float4 _PfOcclusion;                   // C51: x = landscape material _SGT_Occlusion (native terrain occlusion)
float4 _PfOn;                          // x = landscape inputs published
// per slot (0..3): planet coordinates around the patch centre (20, 20): value = S[s] + Sx[s] * (p.x - 20) + Sz[s] * (p.z - 20)
float4 _PfS0[4]; float4 _PfS1[4]; float4 _PfS2[4];   // globalCoord (u, v, u, v/2) base, d/dx, d/dz
float4 _PfS3[4]; float4 _PfS4[4]; float4 _PfS5[4];   // textureCoord (detail coords x tiling, frac) base, d/dx, d/dz
float4 _PfS6[4];                                       // x = patch height of sea level R at the centre (m), y = patch metres per planet unit, z = angle1, w = ready
float4 _PfS7[4];                                       // xy = pole2, z = globalOffset.y

// C50 topology detail inputs (PffPfSurface)
Texture2DArray _PfCwHeightTopologyAtlas;
float4 _PfCwHeightTopologyAtlasSize;
float4 _PfCwFeatureRangeDetail;                       // x/y global detail features (clamped to PF_DCAP)
#define PF_DCAP 16
float4 _PfDK[PF_DCAP];                                // x = tiled coords per untiled detail coord (dot(GlobalTiling, layer) * tile)
float4 _PfD0[4 * PF_DCAP];                            // per slot and feature: frac of the tiled detail coords at the patch centre
float4 _PfDX[4]; float4 _PfDZ[4];                     // untiled detail coords per patch metre along x / z
float4 _PfDir[4];                                     // site direction (planet-local)
float4 _PfTE[4]; float4 _PfTB[4]; float4 _PfTN[4];    // PF tangent frame in patch axes: -cross(Y, radial), cross(radial, tangent), radial

float2 PF_Hash12(float x) { return frac(sin(float2(x, x + 1.618)) * float2(43758.5453, 22578.1459)); }

float4 PF_SampleArrayGrad(Texture2DArray t, float2 uv, float index, float2 uvx, float2 uvy, float tile, float noise01)
{
    float v = noise01 * 8.0; float i = floor(v); float f = frac(v);
    float4 a = t.SampleGrad(PF_S, float3(uv * tile + PF_Hash12(i + 0.0), index), uvx * tile, uvy * tile);
    float4 b = t.SampleGrad(PF_S, float3(uv * tile + PF_Hash12(i + 1.0), index), uvx * tile, uvy * tile);
    return lerp(a, b, smoothstep(0.2, 0.8, f));
}

float PF_MaskW(float4 globalCoord, float2 globalOffset, float maskIndex, float maskInvert, float maskSharpness, float maskShift, float detailIndex, float2 detailTiling, float maskDetailOffset)
{
    float4 m = float4(0.0, 0.0, 1.0, 1.0);
    if (maskIndex >= 0.0)
    {
        float detail = 1.0;
        if (detailIndex >= 0.0)
        {
            detail = _PfCwDetailAtlas.SampleLevel(PF_S, float3(globalCoord.zw * detailTiling, detailIndex), 0).x;
            globalCoord.x += sin(detail * 6.2831853) * maskDetailOffset;
            globalCoord.y += cos(detail * 6.2831853) * maskDetailOffset;
        }
        m = _PfCwMaskTopologyAtlas.SampleLevel(PF_S, float3(globalCoord.xy + globalOffset * maskShift, maskIndex), 0);
        m.w = m.w * 2.0 - 1.0;
        m.w = sign(m.w) * (1 - pow(abs(1 - abs(m.w)), max(1, 1.0 + maskSharpness * detail)));
        m.w = m.w * 0.5 + 0.5;
        m.xy *= m.w;
        m.xyw = lerp(m.xyw, 1.0 - m.xyw, maskInvert);
    }
    return m.w;
}

float PF_RockStrata(float h)
{
    float3 s = (h * 2 + 23) / float3(10.0, 3.0, 0.7);
    float3 i = floor(s); float3 f = smoothstep(0.3, 0.7, frac(s));
    float3 a = frac(sin((i + 0.0) * float3(127.1, 269.5, 419.2)) * 53758.5453);
    float3 b = frac(sin((i + 1.0) * float3(127.1, 269.5, 419.2)) * 53758.5453);
    float v = dot(lerp(a, b, f), float3(0.5, 0.35, 0.15));
    return lerp(0.5, 1.5, v);
}

float2 PF_Rotate(float2 v, float a) { float sa = sin(a), ca = cos(a); return float2(v.x * ca - v.y * sa, v.x * sa + v.y * ca); }

// C50: port of SgtSphereLandscape.shader's topology path (planet topology texel -> CW_ContributeTopologyFeatures global detail -> distortion -> normalize).
// Returns xyz = PF shading normal in PF's tangent frame, w = height (unused). finalStrata = PF's strata after the detail features.
float4 PF_Topology(int s, float2 dp, float3 pdx, float3 pdy, float4 gc, float4 topoTex, float2 pole2, out float finalStrata)
{
    float3 dir = _PfDir[s].xyz;
    float lxz = max(length(dir.xz), 1e-5);
    float4 t = topoTex;
    finalStrata = _PfCwTopologyData.z * t.w;
    float2 td = _PfCwTopologyData.xy; td = float2(abs(td.x) < 1e-6 ? 1.0 : td.x, abs(td.y) < 1e-6 ? 1.0 : td.y);
    t.xy -= 0.5; t.x /= lxz; t.xy /= td; t.w = 0.0;
    float2 globalOffset = float2(0.0, _PfS7[s].z);
    float4 dD = _PfDX[s] * dp.x + _PfDZ[s] * dp.y;
    float4 dX = _PfDX[s] * pdx.x + _PfDZ[s] * pdx.z;
    float4 dY = _PfDX[s] * pdy.x + _PfDZ[s] * pdy.z;
    float ang1 = _PfS6[s].z;
    int i0 = (int)_PfCwFeatureRangeDetail.x;
    int cnt = min((int)_PfCwFeatureRangeDetail.y - i0, PF_DCAP);
    [loop] for (int f = 0; f < cnt; f++)
    {
        int i = i0 + f; float k = _PfDK[f].x;
        float4 tc = _PfD0[s * PF_DCAP + f] + dD * k + _PfCwHeightTopologyAtlasSize.zwzw * 0.5;
        float4 gx = dX * k, gy = dY * k;
        float heightIndex = _PfCwFeatureDataB[i].y;
        float4 h = _PfCwHeightTopologyAtlas.SampleGrad(PF_S, float3(tc.xy, heightIndex), gx.xy, gy.xy); h.xy -= 0.5;
        if (pole2.y > 0.001)
        {
            float4 b = _PfCwHeightTopologyAtlas.SampleGrad(PF_S, float3(tc.zw, heightIndex), gx.zw, gy.zw); b.xy -= 0.5; b.xy = PF_Rotate(b.xy, ang1);
            h = h * pole2.x + b * pole2.y;
        }
        float mask = PF_MaskW(gc, globalOffset, _PfCwFeatureDataC[i].x, _PfCwFeatureDataC[i].w, _PfCwFeatureDataC[i].y, _PfCwFeatureDataC[i].z, _PfCwFeatureDataD[i].x, _PfCwFeatureDataD[i].yz, _PfCwFeatureDataD[i].w);
        float replace = _PfCwFeatureDataE[i].x;
        finalStrata = lerp(finalStrata, 0.0, replace * mask) + _PfCwFeatureDataB[i].x * h.w * mask;
        h.xy *= _PfCwFeatureDataA[i].x * _PfCwHeightTopologyAtlasSize.xy * 0.5;
        h.w = _PfCwFeatureDataB[i].z + _PfCwFeatureDataB[i].w * h.w;
        t = lerp(t, 0.0, replace * mask) + h * mask;
    }
    float4 distortion = 1.0;
    distortion.x /= lxz;
    distortion.zw = float2(length(dir.yz * 1.6), length(dir.xy * 1.6));
    distortion.w *= dir.y > 0.0 ? 1.0 : -1.0;
    t.xy *= distortion.xy * pole2.x + distortion.zw * pole2.y;
    return float4(normalize(float3(t.xy, 1.0)), t.w);
}

void PF_ApplyColor(int i, float4 maskCoord, float2 globalOffset, float n, inout float4 finalAlbedo, inout float finalSmoothness, float finalStrata)
{
    float variation = _PfCwFeatureDataA[i].x, occlusion = _PfCwFeatureDataA[i].y, strata = _PfCwFeatureDataA[i].z, gradientIndex = _PfCwFeatureDataA[i].w;
    float blur = _PfCwFeatureDataB[i].x, offset = _PfCwFeatureDataB[i].y, smoothnessStr = _PfCwFeatureDataB[i].z;
    float maskIndex = _PfCwFeatureDataC[i].x, maskSharpness = _PfCwFeatureDataC[i].y, maskShift = _PfCwFeatureDataC[i].z, maskInvert = _PfCwFeatureDataC[i].w;
    float maskDetailIndex = _PfCwFeatureDataD[i].x; float2 maskDetailTiling = _PfCwFeatureDataD[i].yz; float maskDetailOffset = _PfCwFeatureDataD[i].w;
    float smoothnessMid = _PfCwFeatureDataE[i].x, smoothnessPow = _PfCwFeatureDataE[i].y;
    float v = finalStrata * strata * 0.125;
    float ao = pow(abs(1.0 - n), occlusion);
    float mask = PF_MaskW(maskCoord, globalOffset, maskIndex, maskInvert, maskSharpness, maskShift, maskDetailIndex, maskDetailTiling, maskDetailOffset);
    float4 detailAlbedo = _PfCwGradientAtlas.SampleLevel(PF_S, float3(variation, offset + v, gradientIndex), blur) * ao;
    float luminosity = dot(detailAlbedo.xyz, float3(0.2126, 0.7152, 0.0722));
    float smoothnessWeight = saturate(pow(abs(1.0 - abs(luminosity - smoothnessMid)), smoothnessPow));
    finalAlbedo.xyz = lerp(finalAlbedo.xyz, detailAlbedo.xyz, mask);
    finalSmoothness = lerp(finalSmoothness, smoothnessStr, mask * smoothnessWeight);
}

void PF_ApplyTexture(int i, float4 maskCoord, float2 globalOffset, float height, float slope, float noiseX, float noiseY, float4 tc, float4 tcX, float4 tcY, float2 pole2,
    inout float4 finalAlbedo, inout float finalOcclusion, inout float finalSmoothness, inout float textureHeight)
{
    float albedoIndex = _PfCwFeatureDataA[i].x, minHeight = _PfCwFeatureDataA[i].y, minHeightFalloff = _PfCwFeatureDataA[i].z, maxHeight = _PfCwFeatureDataA[i].w;
    float maxHeightFalloff = _PfCwFeatureDataB[i].x, minSlope = _PfCwFeatureDataB[i].y, minSlopeFalloff = _PfCwFeatureDataB[i].z, maxSlope = _PfCwFeatureDataB[i].w;
    float maxSlopeFalloff = _PfCwFeatureDataC[i].x, maskIndex = _PfCwFeatureDataC[i].y, maskSharpness = _PfCwFeatureDataC[i].z, maskInvert = _PfCwFeatureDataC[i].w;
    float maskDetailIndex = _PfCwFeatureDataD[i].x; float2 maskDetailTiling = _PfCwFeatureDataD[i].yz; float maskDetailOffset = _PfCwFeatureDataD[i].w;
    float maskShift = _PfCwFeatureDataE[i].x, normalIndex = _PfCwFeatureDataE[i].y, strataWeight = _PfCwFeatureDataE[i].z;

    float mask = PF_MaskW(maskCoord, globalOffset, maskIndex, maskInvert, maskSharpness, maskShift, maskDetailIndex, maskDetailTiling, maskDetailOffset);
    float minH = saturate((height - minHeight) / minHeightFalloff), maxH = saturate((maxHeight - height) / maxHeightFalloff);
    float minS = saturate((slope - minSlope) / minSlopeFalloff), maxS = saturate((maxSlope - slope) / maxSlopeFalloff);
    mask *= lerp(1.0, minH, step(0.0, minHeight)) * lerp(1.0, maxH, step(0.0, maxHeight));
    mask *= lerp(1.0, minS, step(0.0, minSlope)) * lerp(1.0, maxS, step(0.0, maxSlope));
    if (mask < 0.01) return;

    float tile = 32.0;
    float4 albedoA = PF_SampleArrayGrad(_PfCwAlbedoAtlas, tc.xy, albedoIndex, tcX.xy, tcY.xy, tile, noiseX);
    float4 albedoB = PF_SampleArrayGrad(_PfCwAlbedoAtlas, tc.zw, albedoIndex, tcX.zw, tcY.zw, tile, noiseX);
    float4 albedo = albedoA * pole2.x + albedoB * pole2.y;
    float4 normalA = PF_SampleArrayGrad(_PfCwNormalAtlas, tc.xy, normalIndex, tcX.xy, tcY.xy, tile, noiseX);
    float4 normalB = PF_SampleArrayGrad(_PfCwNormalAtlas, tc.zw, normalIndex, tcX.zw, tcY.zw, tile, noiseX);
    float4 normal = normalA * pole2.x + normalB * pole2.y;

    float strata = lerp(1.0, PF_RockStrata(height + noiseY * 0.5), strataWeight);
    albedo.xyz = saturate(albedo.xyz * lerp(0.8, 1.2, noiseX) * strata);
    float layerHeight = normal.w;
    float heightBias = (layerHeight - textureHeight) * 0.3;
    mask = saturate(mask + heightBias);
    if (mask < 0.01) return;
    mask = pow(mask, 3);
    finalAlbedo.xyz = lerp(finalAlbedo.xyz, albedo.xyz, mask);
    finalOcclusion = lerp(finalOcclusion, albedo.w, mask);
    finalSmoothness = lerp(finalSmoothness, normal.z, mask);
    textureHeight = lerp(textureHeight, layerHeight, mask);
}

// p = patch-local position (m), pdx/pdy = its screen derivatives (taken by the caller in uniform flow), geomN = geometric normal, up = site up. Returns albedo (linear), smoothness, occlusion.
bool VX_PfSurface(int s, float3 p, float3 pdx, float3 pdy, float3 geomN, float3 up, out float3 albedoOut, out float smoothOut, out float occOut, out float3 normalP)
{
    albedoOut = 0.5; smoothOut = 0.1; occOut = 1.0; normalP = up;
    if (_PfOn.x < 0.5 || _PfS6[s].w < 0.5) return false;
    float2 dp = p.xz - 20.0;
    float4 gc = _PfS0[s] + _PfS1[s] * dp.x + _PfS2[s] * dp.y;
    float4 tc = _PfS3[s] + _PfS4[s] * dp.x + _PfS5[s] * dp.y;
    float4 tcX = _PfS4[s] * pdx.x + _PfS5[s] * pdx.z;
    float4 tcY = _PfS4[s] * pdy.x + _PfS5[s] * pdy.z;
    float2 pole2 = _PfS7[s].xy; float2 globalOffset = float2(0.0, _PfS7[s].z);

    float height = (p.y - _PfS6[s].x) / max(_PfS6[s].y, 1e-6);   // planet units above the sea-level sphere

    float4 albedo = float4(_PfCwAlbedo.SampleLevel(PF_S, gc.xy, 0).xyz, 1.0);
    float occlusion = 1.0, smoothness = 0.0;
    float4 topo = _PfCwTopology.SampleLevel(PF_S, gc.xy, 0);
    float pfStrata;
    float4 pft = PF_Topology(s, dp, pdx, pdy, gc, topo, pole2, pfStrata);   // C50: native topology (planet texel + detail features)
    float nTopo = length(pft.xy);                                           // as CW_ContributeColorFeatures: n = |topology.xy|
    // C54: as CW_ContributeColorFeatures, the texture features' slope comes from PF's topology normal (incl. detail features), not the voxel mesh normal
    float slope = degrees(atan(nTopo));
    normalP = normalize(_PfTE[s].xyz * pft.x + _PfTB[s].xyz * pft.y + _PfTN[s].xyz * pft.z);   // patch-space PF shading normal

    int i;
    int c0 = (int)_PfCwFeatureRangeColor.x, c1 = min((int)_PfCwFeatureRangeColor.y, PF_FEATURES);
    [loop] for (i = c0; i < c1; i++) PF_ApplyColor(i, gc, globalOffset, nTopo, albedo, smoothness, pfStrata);

    float4 noise01 = _PfCwNoiseTex.SampleGrad(PF_S, tc.xy, tcX.xy, tcY.xy);
    float height2 = height + pfStrata;   // C54: SGT uses finalStrata (after the detail features), which varies the height bands locally (shore mixture)
    float textureHeight = -1.0;
    int t0 = (int)_PfCwFeatureRangeTexture.x, t1 = min((int)_PfCwFeatureRangeTexture.y, PF_FEATURES);
    [loop] for (i = t0; i < t1; i++) PF_ApplyTexture(i, gc, globalOffset, height2, slope, noise01.x, noise01.y, tc, tcX, tcY, pole2, albedo, occlusion, smoothness, textureHeight);

    albedoOut = albedo.xyz * occlusion;
    smoothOut = smoothness; occOut = _PfOcclusion.x;   // C51: same occlusion as the native terrain material
    return true;
}

#endif

