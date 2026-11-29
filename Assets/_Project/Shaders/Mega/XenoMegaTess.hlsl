// Xenoarch Mega shader - tessellation stages. Include AFTER XenoMegaPasses.hlsl; wraps XM_PASS_VERTEX so every pass
// (forward, shadow, depth, depth-normals, motion vectors) gets the same subdivided + displaced geometry.
// Distance-based factors: full density inside _TessMinDistance, fading to 1 (no subdivision) at _TessMaxDistance.
#ifndef XENO_MEGA_TESS_INCLUDED
#define XENO_MEGA_TESS_INCLUDED

struct XMTessControl
{
    float4 positionOS        : INTERNALTESSPOS;
    float3 normalOS          : NORMAL;
    float4 tangentOS         : TANGENT;
    float2 texcoord          : TEXCOORD0;
    float2 staticLightmapUV  : TEXCOORD1;
    float2 dynamicLightmapUV : TEXCOORD2;
    half4  color             : COLOR;
    float3 positionOld       : TEXCOORD4;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct XMTessFactors
{
    float edge[3] : SV_TessFactor;
    float inside  : SV_InsideTessFactor;
};

XMTessControl XMTessVertex(Attributes input)
{
    XMTessControl o;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, o);
    o.positionOS = input.positionOS;
    o.normalOS = input.normalOS;
    o.tangentOS = input.tangentOS;
    o.texcoord = input.texcoord;
    o.staticLightmapUV = input.staticLightmapUV;
    o.dynamicLightmapUV = input.dynamicLightmapUV;
    o.color = input.color;
    o.positionOld = input.positionOld;
    return o;
}

float XMTessDistanceFactor(float3 positionWS)
{
    float d = distance(positionWS, GetCameraPositionWS());
    float f = saturate((_TessMaxDistance - d) / max(_TessMaxDistance - _TessMinDistance, 1e-3));
    return max(1.0, f * _TessFactor);
}

XMTessFactors XMPatchConstant(InputPatch<XMTessControl, 3> patch)
{
    UNITY_SETUP_INSTANCE_ID(patch[0]);
    float3 p0 = TransformObjectToWorld(patch[0].positionOS.xyz);
    float3 p1 = TransformObjectToWorld(patch[1].positionOS.xyz);
    float3 p2 = TransformObjectToWorld(patch[2].positionOS.xyz);
    XMTessFactors f;
    // edge factor = average of its two vertices -> crack-free between neighbouring patches
    float f0 = XMTessDistanceFactor(p0), f1 = XMTessDistanceFactor(p1), f2 = XMTessDistanceFactor(p2);
    f.edge[0] = 0.5 * (f1 + f2);
    f.edge[1] = 0.5 * (f2 + f0);
    f.edge[2] = 0.5 * (f0 + f1);
    f.inside = (f0 + f1 + f2) / 3.0;
    return f;
}

[domain("tri")]
[partitioning("fractional_odd")]
[outputtopology("triangle_cw")]
[patchconstantfunc("XMPatchConstant")]
[outputcontrolpoints(3)]
XMTessControl XMHull(InputPatch<XMTessControl, 3> patch, uint id : SV_OutputControlPointID)
{
    return patch[id];
}

#define XM_BARY(field) (patch[0].field * bary.x + patch[1].field * bary.y + patch[2].field * bary.z)

[domain("tri")]
XM_PASS_VARYINGS XMDomain(XMTessFactors factors, OutputPatch<XMTessControl, 3> patch, float3 bary : SV_DomainLocation)
{
    Attributes a = (Attributes)0;
    UNITY_TRANSFER_INSTANCE_ID(patch[0], a);
    a.positionOS = XM_BARY(positionOS);
    a.normalOS = normalize(XM_BARY(normalOS));
    a.tangentOS = float4(normalize(XM_BARY(tangentOS.xyz)), patch[0].tangentOS.w);
    a.texcoord = XM_BARY(texcoord);
    a.staticLightmapUV = XM_BARY(staticLightmapUV);
    a.dynamicLightmapUV = XM_BARY(dynamicLightmapUV);
    a.color = XM_BARY(color);
    a.positionOld = XM_BARY(positionOld);

    // Phong tessellation: rounds silhouettes of low-poly meshes.
    if (_TessPhong > 0.0)
    {
        float3 pp[3];
        [unroll] for (int i = 0; i < 3; i++)
        {
            float3 n = normalize(patch[i].normalOS);
            pp[i] = a.positionOS.xyz - n * dot(a.positionOS.xyz - patch[i].positionOS.xyz, n);
        }
        float3 phong = pp[0] * bary.x + pp[1] * bary.y + pp[2] * bary.z;
        a.positionOS.xyz = lerp(a.positionOS.xyz, phong, _TessPhong);
    }

    // Height displacement along the normal (same height map as parallax/POM, G channel).
    float2 uv = XM_TRANSFORM_UV(a.texcoord);
    float h = SAMPLE_TEXTURE2D_LOD(_ParallaxMap, sampler_ParallaxMap, uv, 0).g;
    float3 disp = a.normalOS * ((h - _DisplacementMid) * _DisplacementStrength);
    a.positionOS.xyz += disp;
    a.positionOld += disp;

    return XM_PASS_VERTEX(a);
}

#endif
