#ifndef XA_GEOLOGICAL_MATERIAL_INCLUDED
#define XA_GEOLOGICAL_MATERIAL_INCLUDED
float4 _XA_GeoPlanet; // world centre and base radius
float4 _XA_GeoParams; // enable, scree slope, rock slope, transition (1 - cosine)
float4 _XA_GeoMix; // strength, regional variation, elevation start, elevation range
float4 _XA_GeoSediment;
float4 _XA_GeoScree;
float4 _XA_GeoBedrock;

void XA_ApplyGeologicalMaterial(inout SSS_SurfaceData o, SSS_FragmentData d)
{
#if defined(_SSS_PASS_UNIVERSAL_FORWARD) || defined(_SSS_PASS_GBUFFER) || defined(_SSS_PASS_BUILTIN_FORWARD) || defined(_SSS_PASS_BUILTIN_DEFERRED)
    if (_XA_GeoParams.x > 0.5)
    {
        float3 radial = d.worldSpacePosition - _XA_GeoPlanet.xyz;
        float radius = max(length(radial), 0.001);
        float3 up = radial / radius;
        float slope = 1.0 - saturate(dot(normalize(d.worldSpaceNormal), up));
        float width = max(_XA_GeoParams.w, 0.001);
        float scree = smoothstep(_XA_GeoParams.y - width, _XA_GeoParams.y + width, slope);
        float rock = smoothstep(_XA_GeoParams.z - width, _XA_GeoParams.z + width, slope);
        float3 bodyDir = mul((float3x3)_XA_DetailBasis, up);
        float regional = sin(dot(bodyDir, float3(41.3, 29.1, 57.7))) * sin(dot(bodyDir, float3(17.9, -31.7, 23.3)));
        float elevation = saturate((radius - _XA_GeoPlanet.w - _XA_GeoMix.z) / max(1.0, _XA_GeoMix.w));
        float3 palette = lerp(_XA_GeoSediment.rgb, _XA_GeoScree.rgb, scree);
        palette = lerp(palette, _XA_GeoBedrock.rgb, rock);
        palette *= 1.0 + regional * _XA_GeoMix.y + elevation * 0.08;
        float value = dot(o.Albedo, float3(0.299, 0.587, 0.114));
        o.Albedo = lerp(o.Albedo, palette * lerp(0.75, 1.25, saturate(value)), saturate(_XA_GeoMix.x));
    }
#endif
}
#endif
