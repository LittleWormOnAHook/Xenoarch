// EXPERIMENTAL (strata textures, 10 Dec 2026). Real textures for the voxel geology classes on the pit ground, inside
// Xenoarch/Experimental/Mega Lit DigClip (material keyword _VX_STRATA, on VoxelPatch_Moon_DigGround.mat only).
// Class weights come from the Digger mesh: TEXCOORD2 = classes 0..3 (0 spoil, 1 regolith, 2 sediment, 3 basalt), TEXCOORD3.x = class 4
// (iron ore), see VoxelPatchGeology. Three Texture2DArrays (albedo sRGB, normal, HDRP mask: R metallic, G AO, B height unused, A smoothness),
// 5 slices in class order, built at runtime from the Genesis textures by VoxelPatchStrataTextures. Triplanar in world space with the
// material's _TriplanarScale / _TriplanarSharpness. Only classes whose weight is above VX_STRATA_MIN are sampled (usually one, two at a
// boundary). Global _VX_StrataParams: x = 1 textures ready, y = 1 F10 debug colours (the old VX_StrataLit view), z = class blend
// contrast (1 = linear blend, higher = sharper boundaries).
#ifndef VX_STRATA_TEX_INCLUDED
#define VX_STRATA_TEX_INCLUDED

TEXTURE2D_ARRAY(_VX_StrataAlbedoArray);
TEXTURE2D_ARRAY(_VX_StrataNormalArray);
TEXTURE2D_ARRAY(_VX_StrataMaskArray);
SAMPLER(sampler_VX_StrataLinearRepeat);
float4 _VX_StrataParams;

#define VX_STRATA_MIN 0.02

// One class, triplanar: albedo, HDRP mask, whiteout-blended world normal.
void VX_StrataSampleClass(float slice, XMTriplanar tri, float3 geomN, out half3 albedo, out half4 mask, out float3 nWS)
{
    float3 bw = tri.weights;
    albedo = SAMPLE_TEXTURE2D_ARRAY(_VX_StrataAlbedoArray, sampler_VX_StrataLinearRepeat, tri.uvX, slice).rgb * bw.x
           + SAMPLE_TEXTURE2D_ARRAY(_VX_StrataAlbedoArray, sampler_VX_StrataLinearRepeat, tri.uvY, slice).rgb * bw.y
           + SAMPLE_TEXTURE2D_ARRAY(_VX_StrataAlbedoArray, sampler_VX_StrataLinearRepeat, tri.uvZ, slice).rgb * bw.z;
    mask   = SAMPLE_TEXTURE2D_ARRAY(_VX_StrataMaskArray, sampler_VX_StrataLinearRepeat, tri.uvX, slice) * bw.x
           + SAMPLE_TEXTURE2D_ARRAY(_VX_StrataMaskArray, sampler_VX_StrataLinearRepeat, tri.uvY, slice) * bw.y
           + SAMPLE_TEXTURE2D_ARRAY(_VX_StrataMaskArray, sampler_VX_StrataLinearRepeat, tri.uvZ, slice) * bw.z;
    half3 nX = UnpackNormal(SAMPLE_TEXTURE2D_ARRAY(_VX_StrataNormalArray, sampler_VX_StrataLinearRepeat, tri.uvX, slice));
    half3 nY = UnpackNormal(SAMPLE_TEXTURE2D_ARRAY(_VX_StrataNormalArray, sampler_VX_StrataLinearRepeat, tri.uvY, slice));
    half3 nZ = UnpackNormal(SAMPLE_TEXTURE2D_ARRAY(_VX_StrataNormalArray, sampler_VX_StrataLinearRepeat, tri.uvZ, slice));
    nX = half3(nX.xy + geomN.zy, abs(nX.z) * geomN.x);
    nY = half3(nY.xy + geomN.xz, abs(nY.z) * geomN.y);
    nZ = half3(nZ.xy + geomN.xy, abs(nZ.z) * geomN.z);
    nWS = normalize(nX.zyx * bw.x + nY.xzy * bw.y + nZ.xyz * bw.z);
}

// Replaces albedo / metallic / occlusion / smoothness / normal with the geology blend where the vertex carries class data.
void VX_ApplyStrata(float4 classLo, float4 classHi, float3 positionWS, float3 geomN,
                    inout half3 albedo, inout half metallic, inout half occlusion, inout half smoothness, inout float3 normalWS)
{
    float4 wLo = max(classLo, 0.0);
    float wHi = max(classHi.x, 0.0);
    float sum = dot(wLo, 1.0) + wHi;

    if (_VX_StrataParams.y > 0.5)
    {
        // F10 debug colours: 0 spoil grey, 1 regolith tan, 2 sediment brown, 3 basalt blue-black, 4 iron ore orange, no class = magenta.
        float3 c0 = float3(0.50, 0.50, 0.52), c1 = float3(0.85, 0.72, 0.45), c2 = float3(0.52, 0.30, 0.17),
               c3 = float3(0.10, 0.14, 0.26), c4 = float3(1.00, 0.35, 0.05);
        float3 dbg = (wLo.x * c0 + wLo.y * c1 + wLo.z * c2 + wLo.w * c3 + wHi * c4) / max(sum, 1e-4);
        albedo = sum < 0.5 ? float3(1, 0, 1) : dbg;
        metallic = 0; smoothness = 0.05; occlusion = 1;
        normalWS = geomN;
        return;
    }
    if (_VX_StrataParams.x < 0.5 || !(sum >= 0.5)) return;   // arrays not built yet, rim vertex without class (or NaN class data): keep the material's own look

    float k = max(_VX_StrataParams.z, 1.0);
    wLo = pow(abs(wLo / sum), k);
    wHi = pow(abs(wHi / sum), k);
    float norm = max(dot(wLo, 1.0) + wHi, 1e-4);
    wLo /= norm; wHi /= norm;

    // Seam match sub-toggle: uvs in the moon-fixed frame (VX_SeamMatch.hlsl); otherwise the world-space triplanar as before.
    bool planet = VX_SeamPlanetStrata();
    float3 geomQ = geomN;
    XMTriplanar tri;
    if (planet) tri = VX_SeamStrataTriplanar(positionWS, geomN, geomQ);
    else tri = XMGetTriplanar(positionWS, geomN);
    half3 aAlb = 0; half4 aMask = 0; float3 aN = 0; float wsum = 0;
    float ws[5] = { wLo.x, wLo.y, wLo.z, wLo.w, wHi };
    UNITY_UNROLL
    for (int c = 0; c < 5; c++)
    {
        UNITY_BRANCH
        if (ws[c] > VX_STRATA_MIN)
        {
            half3 a; half4 m; float3 n;
            VX_StrataSampleClass(c, tri, geomQ, a, m, n);
            aAlb += a * ws[c]; aMask += m * ws[c]; aN += n * ws[c]; wsum += ws[c];
        }
    }
    if (!(wsum > 1e-4)) return;   // nothing sampled: keep the material's own look instead of writing a zero normal
    float inv = 1.0 / wsum;
    albedo = aAlb * inv;
    metallic = saturate(aMask.r * inv);
    occlusion = lerp(1.0, saturate(aMask.g * inv), _OcclusionStrength);
    smoothness = saturate(aMask.a * inv);
    normalWS = normalize(aN);
    if (planet) normalWS = normalize(mul(normalWS, (float3x3)_VX_SeamStrataM));   // back from the moon-fixed frame
}

#endif