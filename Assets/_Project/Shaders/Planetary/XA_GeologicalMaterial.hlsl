#ifndef XA_GEOLOGICAL_MATERIAL_INCLUDED
#define XA_GEOLOGICAL_MATERIAL_INCLUDED
// Multilayer geological terrain material (Zeno3, 2026-12-13).
// Shared by XA_LandscapeCloseUpDetail.shader (SGT close-up / orbit landscape) and the DigClip excavation shader,
// so the surface and the excavation swap compute identical layers from the same uniforms.
// Layers: sediment/regolith, scree/weathered rock, bedrock (+ altitude strata). Weights come from the SGT relief
// normal (DataN, not the undisplaced sphere vertex normal), planet-relative elevation and body-fixed regional noise,
// refined by texture height blending. Textures are triplanar in the body frame around the snapped detail anchor,
// so mapping is stable under floating origin and LOD changes and does not stretch on cliffs.
float4 _XA_GeoPlanet;   // world centre and base radius
float4 _XA_GeoParams;   // enable, scree min, scree max, rock min   (Gaia slope metric: 1 - cos(angle from radial up))
float4 _XA_GeoSlope2;   // rock max, rock noise patchiness, rock noise size (m), always-rock slope
float4 _XA_GeoCap;      // cap strength, patches-from elevation (m), full elevation (m), cap gone at slope
float4 _XA_GeoCapColor;
float4 _XA_GeoMix;      // palette strength, regional variation, elevation start, elevation range
float4 _XA_GeoSediment;
float4 _XA_GeoScree;
float4 _XA_GeoBedrock;
float4 _XA_GeoStrata;   // strength, band spacing (m), contrast, warp (m); x = 0 disables
float4 _XA_GeoTiles;    // x sediment tile (m), y scree tile (m), z bedrock tile (m), w macro tile (m); powers of two dividing the 256 m anchor grid
float4 _XA_GeoLayer;    // x texture strength (0 = palette only), y texture normal strength, z height-blend depth, w regional mask strength
float4 _XA_GeoTexFade;  // x full texture distance (m), y texture gone distance (m), z textures bound (0/1), w macro anti-tiling strength
float4 _XA_GeoTexMean;  // mean albedo luminance: x sediment, y scree, z bedrock, w cap
float4 _XA_GeoDebug;    // x diagnostic view (0 off)
Texture2D _XA_SedAlbedo;
Texture2D _XA_SedNormal;
Texture2D _XA_ScrAlbedo;
Texture2D _XA_ScrNormal;
Texture2D _XA_BedAlbedo;
Texture2D _XA_BedNormal;
Texture2D _XA_CapAlbedo;
Texture2D _XA_CapNormal;
SamplerState xa_geo_trilinear_repeat_aniso8_sampler;

float XA_GeoHash(float3 p)
{
    p = frac(p * 0.3183099 + 0.1);
    p *= 17.0;
    return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float XA_GeoNoise(float3 x)
{
    float3 i = floor(x);
    float3 f = frac(x);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(lerp(XA_GeoHash(i), XA_GeoHash(i + float3(1, 0, 0)), f.x),
                     lerp(XA_GeoHash(i + float3(0, 1, 0)), XA_GeoHash(i + float3(1, 1, 0)), f.x), f.y),
                lerp(lerp(XA_GeoHash(i + float3(0, 0, 1)), XA_GeoHash(i + float3(1, 0, 1)), f.x),
                     lerp(XA_GeoHash(i + float3(0, 1, 1)), XA_GeoHash(i + float3(1, 1, 1)), f.x), f.y), f.z);
}

float3 XA_GeoUnpack(float4 t)
{
    float2 xy = t.xy * 2.0 - 1.0;
    return float3(xy, sqrt(saturate(1.0 - dot(xy, xy))));
}

// Triplanar albedo (rgb) + smoothness (a), body frame.
float4 XA_GeoTriA(Texture2D t, float3 p, float3 dpx, float3 dpy, float3 w, float tile)
{
    float s = 1.0 / max(tile, 0.01);
    return t.SampleGrad(xa_geo_trilinear_repeat_aniso8_sampler, p.zy * s, dpx.zy * s, dpy.zy * s) * w.x
         + t.SampleGrad(xa_geo_trilinear_repeat_aniso8_sampler, p.xz * s, dpx.xz * s, dpy.xz * s) * w.y
         + t.SampleGrad(xa_geo_trilinear_repeat_aniso8_sampler, p.xy * s, dpx.xy * s, dpy.xy * s) * w.z;
}

// Triplanar UDN normal blend around the body-frame surface normal n.
float3 XA_GeoTriN(Texture2D t, float3 p, float3 dpx, float3 dpy, float3 w, float tile, float3 n)
{
    float s = 1.0 / max(tile, 0.01);
    float3 tX = XA_GeoUnpack(t.SampleGrad(xa_geo_trilinear_repeat_aniso8_sampler, p.zy * s, dpx.zy * s, dpy.zy * s));
    float3 tY = XA_GeoUnpack(t.SampleGrad(xa_geo_trilinear_repeat_aniso8_sampler, p.xz * s, dpx.xz * s, dpy.xz * s));
    float3 tZ = XA_GeoUnpack(t.SampleGrad(xa_geo_trilinear_repeat_aniso8_sampler, p.xy * s, dpx.xy * s, dpy.xy * s));
    tX = float3(tX.xy + n.zy, n.x);
    tY = float3(tY.xy + n.xz, n.y);
    tZ = float3(tZ.xy + n.xy, n.z);
    return normalize(tX.zyx * w.x + tY.xzy * w.y + tZ.xyz * w.z);
}

void XA_ApplyGeologicalMaterial(inout SSS_SurfaceData o, SSS_FragmentData d)
{
#if defined(_SSS_PASS_UNIVERSAL_FORWARD) || defined(_SSS_PASS_GBUFFER) || defined(_SSS_PASS_DEPTHNORMALS) || defined(_SSS_PASS_BUILTIN_FORWARD) || defined(_SSS_PASS_BUILTIN_FORWARDADD) || defined(_SSS_PASS_BUILTIN_DEFERRED)
    // Gradients first (outside any dynamic branch).
    float3x3 basis = (float3x3)_XA_DetailBasis;
    float3 wpos = d.worldSpacePosition;
    float3 p    = mul(basis, wpos - _XA_DetailAnchor.xyz);
    float3 dpx  = ddx(p);
    float3 dpy  = ddy(p);
    UNITY_BRANCH
    if (_XA_GeoParams.x > 0.5)
    {
        const float3 L = float3(0.299, 0.587, 0.114);
        float3 radial = wpos - _XA_GeoPlanet.xyz;
        float radius = max(length(radial), 0.001);
        float3 up = radial / radius;
        // SGT's relief normal (from DataN, already in o.Normal) - the vertex normal is the smooth sphere normal.
        float3 nW = normalize(mul(o.Normal, d.TBNMatrix));
        float3 n0 = mul(basis, nW);
        float slope = 1.0 - saturate(dot(nW, up));
        float3 bodyDir = mul(basis, up);
        float3 bp = bodyDir * _XA_GeoPlanet.w;          // body-fixed metres (stable under floating origin)
        float elevM = radius - _XA_GeoPlanet.w;
        float elevation = saturate((elevM - _XA_GeoMix.z) / max(1.0, _XA_GeoMix.w));

        // Regional masks: ~2 km, ~500 m and ~120 m body-fixed patches.
        float rLarge = XA_GeoNoise(bp / 2200.0);
        float rMid   = XA_GeoNoise(bp / 520.0 + 17.3);
        float rSmall = XA_GeoNoise(bp / 120.0 + 41.7);
        float region = rLarge * 0.55 + rMid * 0.3 + rSmall * 0.15;
        float regS = saturate(_XA_GeoLayer.w);
        // Genesis/Gaia texture rules: smoothstep(min, max, 1 - cos) per layer, later rules painted over earlier ones
        // (Sand base -> Gravel ramp -> noise-patched Stone/cliff rock), thresholds jittered by the regional mask.
        float jitter = (region - 0.5) * 0.04 * regS;
        float sScree = smoothstep(_XA_GeoParams.y + jitter, max(_XA_GeoParams.y + jitter + 1e-4, _XA_GeoParams.z + jitter), slope);
        float sRockSlope = smoothstep(_XA_GeoParams.w + jitter, max(_XA_GeoParams.w + jitter + 1e-4, _XA_GeoSlope2.x + jitter), slope);
        float rockPatch = smoothstep(0.45, 0.55, XA_GeoNoise(bp / max(1.0, _XA_GeoSlope2.z) + 5.3));
        float rockForce = smoothstep(_XA_GeoSlope2.w * 0.8, _XA_GeoSlope2.w, slope);
        float sRock = sRockSlope * max(lerp(1.0, rockPatch, saturate(_XA_GeoSlope2.y)), rockForce);
        float3 wt;
        wt.z = sRock;
        wt.y = sScree * (1.0 - sRock);
        wt.x = saturate(1.0 - wt.y - wt.z);
        float field = smoothstep(0.62, 0.8, rMid * 0.6 + rSmall * 0.4) * regS * 0.6; // boulder fields on flats
        wt.y += wt.x * field;
        wt.x *= 1.0 - field;
        // Gaia 'Snow Cover': full above capFull, noise patches between capStart and capFull, minus a linear slope fade.
        float cap = 0.0;
        UNITY_BRANCH
        if (_XA_GeoCap.x > 0.001)
        {
            float rampW = max(1.0, (_XA_GeoCap.z - _XA_GeoCap.y) * 0.13);
            float capNoise = smoothstep(0.393, 0.6, XA_GeoNoise(bp / 29.08 + 11.1));
            cap = saturate(smoothstep(_XA_GeoCap.z - rampW, _XA_GeoCap.z, elevM) + capNoise) * smoothstep(_XA_GeoCap.y - rampW, _XA_GeoCap.y, elevM);
            cap = saturate(cap - smoothstep(0.0, max(1e-4, _XA_GeoCap.w), slope)) * _XA_GeoCap.x;
        }

        float dist = distance(wpos, _WorldSpaceCameraPos);
        float texT = saturate(_XA_GeoLayer.x) * saturate(_XA_GeoTexFade.z) * (1.0 - smoothstep(_XA_GeoTexFade.x, max(_XA_GeoTexFade.x + 1.0, _XA_GeoTexFade.y), dist));
        float baseLum = dot(o.Albedo, L);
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
            UNITY_BRANCH if (wt.x > 0.01) { aS = XA_GeoTriA(_XA_SedAlbedo, p, dpx, dpy, tw, _XA_GeoTiles.x); nS = XA_GeoTriN(_XA_SedNormal, p, dpx, dpy, tw, _XA_GeoTiles.x, n0); h.x = dot(aS.rgb, L) / mean.x * 0.5; }
            UNITY_BRANCH if (wt.y > 0.01) { aC = XA_GeoTriA(_XA_ScrAlbedo, p, dpx, dpy, tw, _XA_GeoTiles.y); nC = XA_GeoTriN(_XA_ScrNormal, p, dpx, dpy, tw, _XA_GeoTiles.y, n0); h.y = dot(aC.rgb, L) / mean.y * 0.5; }
            UNITY_BRANCH if (wt.z > 0.01) { aB = XA_GeoTriA(_XA_BedAlbedo, p, dpx, dpy, tw, _XA_GeoTiles.z); nB = XA_GeoTriN(_XA_BedNormal, p, dpx, dpy, tw, _XA_GeoTiles.z, n0); h.z = dot(aB.rgb, L) / mean.z * 0.5; }
            float4 aK = float4(_XA_GeoCapColor.rgb, 0.4);
            float3 nK = n0;
            UNITY_BRANCH if (cap > 0.01) { aK = XA_GeoTriA(_XA_CapAlbedo, p, dpx, dpy, tw, _XA_GeoTiles.x); nK = XA_GeoTriN(_XA_CapNormal, p, dpx, dpy, tw, _XA_GeoTiles.x, n0); }
            capTex = aK; capN = nK;
            // Macro anti-tiling: low-frequency luminance from the bedrock texture on the dominant plane.
            float sM = 1.0 / max(_XA_GeoTiles.w, 1.0);
            float2 uvM = tw.x > tw.y && tw.x > tw.z ? p.zy : (tw.y > tw.z ? p.xz : p.xy);
            float2 gxM = tw.x > tw.y && tw.x > tw.z ? dpx.zy : (tw.y > tw.z ? dpx.xz : dpx.xy);
            float2 gyM = tw.x > tw.y && tw.x > tw.z ? dpy.zy : (tw.y > tw.z ? dpy.xz : dpy.xy);
            float mL = dot(_XA_BedAlbedo.SampleGrad(xa_geo_trilinear_repeat_aniso8_sampler, uvM * sM + 0.37, gxM * sM, gyM * sM).rgb, L) / mean.z;
            macro = lerp(1.0, clamp(mL, 0.6, 1.4), saturate(_XA_GeoTexFade.w) * texT);
            // Height blend (texture luminance as height proxy): rocks poke through sediment instead of a linear fade.
            float depth = max(_XA_GeoLayer.z, 0.01);
            float3 a = wt + saturate(h) * depth;
            float m = max(a.x, max(a.y, a.z)) - depth;
            float3 hb = max(a - m, 0.0) * step(0.0001, wt);
            hb /= max(1e-4, hb.x + hb.y + hb.z);
            wt = lerp(wt, hb, texT);
        }

        float tint = saturate(_XA_GeoMix.x);
        // Per-layer colour: far = palette shaded by SGT macro luminance; near = texture, tinted toward the palette.
        float3 cS = lerp(lerp(aS.rgb, _XA_GeoSediment.rgb * (dot(aS.rgb, L) / mean.x), tint), _XA_GeoSediment.rgb * macroVar, 1.0 - texT);
        float3 cC = lerp(lerp(aC.rgb, _XA_GeoScree.rgb    * (dot(aC.rgb, L) / mean.y), tint), _XA_GeoScree.rgb    * macroVar, 1.0 - texT);
        float3 cB = lerp(lerp(aB.rgb, _XA_GeoBedrock.rgb  * (dot(aB.rgb, L) / mean.z), tint), _XA_GeoBedrock.rgb  * macroVar, 1.0 - texT);

        // Strata: altitude bands on bedrock (and partly scree), warped, variable thickness, laterally interrupted.
        float strataMask = saturate(wt.z + wt.y * 0.35) * saturate(_XA_GeoStrata.x);
        float strataVis = 0.0, strataTone = 1.0;
        UNITY_BRANCH
        if (strataMask > 0.001)
        {
            float spacing = max(_XA_GeoStrata.y, 0.25);
            float contrast = saturate(_XA_GeoStrata.z);
            float warp = ((XA_GeoNoise(bp / 900.0 + 3.1) - 0.5) * 2.0 + (XA_GeoNoise(bp / 230.0 + 9.7) - 0.5) * 0.6) * _XA_GeoStrata.w;
            float hh = (elevM + warp) / spacing;
            hh += 0.35 * sin(hh * 2.3248 + rLarge * 6.0);
            float bandId = floor(hh);
            float band = hh - bandId;
            float bandHash = frac(sin(bandId * 12.9898 + 78.233) * 43758.5453);
            float hash2 = frac(bandHash * 7.31 + 0.13);
            float seam = smoothstep(0.0, 0.07, band) * (1.0 - smoothstep(0.93, 1.0, band));
            float fine = sin((hh * 3.0 + bandHash) * 6.2831853);
            strataTone = lerp(1.0 - contrast, 1.0 + contrast, bandHash) * lerp(1.0 - contrast * 0.7, 1.0, seam) * (1.0 + fine * contrast * 0.2);
            strataVis = smoothstep(0.25, 0.55, XA_GeoNoise(bp / 180.0 + bandId * 1.7)) * 0.7 + 0.3;
            float3 bandColor = lerp(_XA_GeoBedrock.rgb, _XA_GeoSediment.rgb, step(0.62, bandHash) * 0.6);
            bandColor = lerp(bandColor, _XA_GeoBedrock.rgb * 0.55, step(0.8, hash2) * 0.7);
            float3 bandTex = bandColor / max(0.02, dot(_XA_GeoBedrock.rgb, L));
            float s = saturate(_XA_GeoStrata.x) * strataVis;
            cB = lerp(cB, lerp(cB, bandTex * dot(cB, L), 0.45) * strataTone, s);
            cC = lerp(cC, lerp(cC, bandTex * dot(cC, L), 0.45) * strataTone, s * 0.35);
        }

        float3 albedo = (cS * wt.x + cC * wt.y + cB * wt.z) * macro;
        albedo *= 1.0 + (region - 0.5) * 2.0 * _XA_GeoMix.y + elevation * 0.08;
        // Cap settles in crevices first (low texture height) - height-aware cover over the rock/sediment mix.
        float hUnder = dot(saturate(h), wt);
        float capW = saturate(cap + (0.5 - hUnder) * _XA_GeoLayer.z * texT * cap * 2.0);
        float3 cK = lerp(lerp(capTex.rgb, _XA_GeoCapColor.rgb * (dot(capTex.rgb, L) / max(0.02, _XA_GeoTexMean.w)), tint), _XA_GeoCapColor.rgb * macroVar, 1.0 - texT);
        albedo = lerp(albedo, cK, capW);
        float farMix = tint;                                  // far field keeps some of SGT's baked colour when strength < 1
        o.Albedo = clamp(lerp(lerp(o.Albedo, albedo, farMix), albedo, texT), 0.0, 0.9);   // 14 Dec 2026: no real ground is brighter than 0.9 albedo; guards a bad normaliser from clipping to white

        UNITY_BRANCH
        if (texT > 0.001)
        {
            float3 nBlend = normalize(lerp(nS * wt.x + nC * wt.y + nB * wt.z, capN, capW));
            float3 n = normalize(lerp(n0, nBlend, saturate(texT * _XA_GeoLayer.y)));
            o.Normal = normalize(mul(d.TBNMatrix, mul(n, basis)));
            float sm = lerp((aS.a * wt.x + aC.a * wt.y) * 0.6 + 0.18 * wt.z, capTex.a * 0.8, capW);
            o.Smoothness = lerp(o.Smoothness, saturate(sm), texT);
        }

        int mode = (int)(_XA_GeoDebug.x + 0.5);
        UNITY_BRANCH
        if (mode > 0)
        {
            float3 c = 0;
            if (mode == 1) c = wt.x;
            else if (mode == 2) c = wt.y;
            else if (mode == 3) c = wt.z;
            else if (mode == 4) c = float3(1.0, 0.55, 0.2) * strataMask * strataVis * saturate(strataTone * 0.5);
            else if (mode == 5) c = lerp(float3(wt.z, wt.x, wt.y), 1.0, capW);
            else if (mode == 6) c = lerp(float3(0, 0.2, 1), float3(1, 0.1, 0), saturate(slope / 0.134));
            else if (mode == 7) c = lerp(float3(0, 0, 0.3), float3(1, 1, 1), elevation);
            else if (mode == 8) c = float3(0.0, texT, 1.0 - texT);
            else if (mode == 9) c = region;
            else c = capW;
            o.Albedo = c;
            o.Emission = c * 0.5;
            o.Smoothness = 0.0;
        }
    }
#endif
}
#endif

