// Xenoarch: tessellation stages for "Xenoarch/Lit Detail Full Tessellated".
// Include AFTER the URP pass file. Before including, define exactly one of
//   XTESS_PASS_FULL (ForwardLit/GBuffer), XTESS_PASS_SHADOW, XTESS_PASS_DEPTH, XTESS_PASS_DEPTHNORMALS
// and XTESS_VERTEX_FN (the pass's vertex function). Then: #pragma vertex XTessVert / hull XTessHull / domain XTessDomain.
// Keyword _XTESS_ON: off = factor 1 and no displacement (pass-through), on = distance-based subdivision + phong + height.
#ifndef XENOARCH_LIT_TESS_INCLUDED
#define XENOARCH_LIT_TESS_INCLUDED

TEXTURE2D(_XHeightMap); SAMPLER(sampler_XHeightMap);

struct XTessAppData
{
    float4 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    float4 tangentOS  : TANGENT;
    float2 uv0        : TEXCOORD0;
    float2 uv1        : TEXCOORD1;
    float2 uv2        : TEXCOORD2;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct XTessCP
{
    float4 positionOS : INTERNALTESSPOS;
    float3 normalOS   : NORMAL;
    float4 tangentOS  : TANGENT;
    float2 uv0        : TEXCOORD0;
    float2 uv1        : TEXCOORD1;
    float2 uv2        : TEXCOORD2;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct XTessFactors
{
    float edge[3] : SV_TessFactor;
    float inside  : SV_InsideTessFactor;
};

XTessCP XTessVert(XTessAppData v)
{
    XTessCP o;
    UNITY_SETUP_INSTANCE_ID(v);
    UNITY_TRANSFER_INSTANCE_ID(v, o);
    o.positionOS = v.positionOS; o.normalOS = v.normalOS; o.tangentOS = v.tangentOS;
    o.uv0 = v.uv0; o.uv1 = v.uv1; o.uv2 = v.uv2;
    return o;
}

float XTessDistanceFactor(float3 positionOS)
{
    float3 positionWS = TransformObjectToWorld(positionOS);
    float d = distance(positionWS, GetCameraPositionWS());
    float t = saturate((_XTessMaxDist - d) / max(_XTessMaxDist - _XTessMinDist, 1e-3));
    return max(1.0, lerp(1.0, _XTessMaxFactor, t));
}

XTessFactors XTessPatch(InputPatch<XTessCP, 3> p)
{
    XTessFactors f;
#if defined(_XTESS_ON)
    float f0 = XTessDistanceFactor(p[0].positionOS.xyz);
    float f1 = XTessDistanceFactor(p[1].positionOS.xyz);
    float f2 = XTessDistanceFactor(p[2].positionOS.xyz);
    f.edge[0] = 0.5 * (f1 + f2);
    f.edge[1] = 0.5 * (f2 + f0);
    f.edge[2] = 0.5 * (f0 + f1);
    f.inside  = (f0 + f1 + f2) / 3.0;
#else
    f.edge[0] = 1.0; f.edge[1] = 1.0; f.edge[2] = 1.0; f.inside = 1.0;
#endif
    return f;
}

[domain("tri")]
[partitioning("fractional_odd")]
[outputtopology("triangle_cw")]
[patchconstantfunc("XTessPatch")]
[outputcontrolpoints(3)]
XTessCP XTessHull(InputPatch<XTessCP, 3> p, uint id : SV_OutputControlPointID)
{
    return p[id];
}

// height in 0..1: source 0 = _XHeightMap (R, base UV), 1 = Detail Mask Map G (detail AO used as height, detail UV)
float XTessSampleHeight(float2 uv0)
{
    float2 baseUv = uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
    float2 detailUv = baseUv * _DetailAlbedoMap_ST.xy * _XDetailTiling + _DetailAlbedoMap_ST.zw;
    float hMap = SAMPLE_TEXTURE2D_LOD(_XHeightMap, sampler_XHeightMap, baseUv, 0).r;
    float hDet = SAMPLE_TEXTURE2D_LOD(_XDetailMaskMap, sampler_DetailAlbedoMap, detailUv, 0).g;
    return _XHeightSource > 0.5 ? hDet : hMap;
}

Attributes XTessToAttributes(XTessCP v)
{
    Attributes a = (Attributes)0;
#if defined(XTESS_PASS_FULL)
    a.positionOS = v.positionOS; a.normalOS = v.normalOS; a.tangentOS = v.tangentOS;
    a.texcoord = v.uv0; a.staticLightmapUV = v.uv1; a.dynamicLightmapUV = v.uv2;
#elif defined(XTESS_PASS_SHADOW)
    a.positionOS = v.positionOS; a.normalOS = v.normalOS; a.texcoord = v.uv0;
#elif defined(XTESS_PASS_DEPTH)
    a.position = v.positionOS; a.texcoord = v.uv0;
#elif defined(XTESS_PASS_DEPTHNORMALS)
    a.positionOS = v.positionOS; a.tangentOS = v.tangentOS; a.texcoord = v.uv0; a.normal = v.normalOS;
#endif
    UNITY_TRANSFER_INSTANCE_ID(v, a);
    return a;
}

[domain("tri")]
Varyings XTessDomain(XTessFactors f, OutputPatch<XTessCP, 3> p, float3 bc : SV_DomainLocation)
{
    XTessCP v;
    UNITY_TRANSFER_INSTANCE_ID(p[0], v);
    #define XTESS_BARY(fld) v.fld = p[0].fld * bc.x + p[1].fld * bc.y + p[2].fld * bc.z
    XTESS_BARY(positionOS); XTESS_BARY(normalOS); XTESS_BARY(tangentOS);
    XTESS_BARY(uv0); XTESS_BARY(uv1); XTESS_BARY(uv2);
    v.normalOS = normalize(v.normalOS);
#if defined(_XTESS_ON)
    // phong tessellation: project onto each corner's tangent plane, blend by _XTessPhong
    float3 pp = v.positionOS.xyz;
    float3 q0 = pp - dot(pp - p[0].positionOS.xyz, p[0].normalOS) * p[0].normalOS;
    float3 q1 = pp - dot(pp - p[1].positionOS.xyz, p[1].normalOS) * p[1].normalOS;
    float3 q2 = pp - dot(pp - p[2].positionOS.xyz, p[2].normalOS) * p[2].normalOS;
    float3 phong = q0 * bc.x + q1 * bc.y + q2 * bc.z;
    pp = lerp(pp, phong, _XTessPhong);
    // height displacement along the normal (offset recentres the map; -0.5 = mid-grey stays put)
    float h = XTessSampleHeight(v.uv0);
    pp += v.normalOS * (h + _XDisplacementOffset) * _XDisplacement;
    v.positionOS.xyz = pp;
#endif
    Attributes a = XTessToAttributes(v);
    return XTESS_VERTEX_FN(a);
}

#endif // XENOARCH_LIT_TESS_INCLUDED
