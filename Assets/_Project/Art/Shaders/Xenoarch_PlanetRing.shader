// Planetary rings (Saturn style): a flat annulus in the planet's equatorial plane, shaded per pixel from a 1D radial
// profile texture (rgb = albedo, a = opacity: C/B/A rings, Cassini division, Encke gap). Lit by the URP main light (the
// space star): reflected light on the sunward face, transmitted + forward-scattered light on the far face (backlit rings
// glow), the planet's shadow falls across the rings (analytic sphere test in ring space, soft penumbra). Alpha blended,
// no depth write, so the planet occludes the rings correctly. Object space = ring space (origin = planet centre, XZ plane).
Shader "Xenoarch/Space/PlanetRing"
{
    Properties
    {
        [NoScaleOffset] _RingTex ("Ring profile (rgb albedo, a opacity)", 2D) = "white" {}
        _PlanetRadius ("Planet radius (ring-space units)", Float) = 1000
        _InnerRadius ("Ring inner radius", Float) = 1240
        _OuterRadius ("Ring outer radius", Float) = 2430
        _Exposure ("Exposure", Range(0, 4)) = 1.35
        _Transmit ("Transmitted light", Range(0, 2)) = 0.55
        _Scatter ("Forward scatter", Range(0, 2)) = 0.9
        _ScatterG ("Scatter anisotropy", Range(0, 0.95)) = 0.62
        _Ambient ("Planet-shine ambient", Range(0, 0.1)) = 0.012
        _ShadowSoft ("Shadow softness (planet radii)", Range(0.001, 0.1)) = 0.02
        _Ripple ("Fine ringlet amount", Range(0, 0.6)) = 0.22
        _RippleFreq ("Fine ringlet frequency", Float) = 700
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Name "Ring"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_RingTex); SAMPLER(sampler_RingTex);
            CBUFFER_START(UnityPerMaterial)
                float _PlanetRadius; float _InnerRadius; float _OuterRadius; float _Exposure; float _Transmit; float _Scatter;
                float _ScatterG; float _Ambient; float _ShadowSoft; float _Ripple; float _RippleFreq;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 posOS : TEXCOORD0; float3 posWS : TEXCOORD1; };

            Varyings vert(Attributes i)
            {
                Varyings o;
                VertexPositionInputs p = GetVertexPositionInputs(i.positionOS.xyz);
                o.positionCS = p.positionCS; o.posWS = p.positionWS; o.posOS = i.positionOS.xyz;
                return o;
            }

            float hash11(float x) { x = frac(x * 0.1031); x *= x + 33.33; x *= x + x; return frac(x); }
            float vnoise(float x) { float i = floor(x); float f = frac(x); f = f * f * (3 - 2 * f); return lerp(hash11(i), hash11(i + 1), f); }

            float henyey(float c, float g) { float g2 = g * g; return (1 - g2) / (4 * PI * pow(max(1 + g2 - 2 * g * c, 1e-3), 1.5)); }

            half4 frag(Varyings i) : SV_Target
            {
                float3 pOS = i.posOS;
                float r = length(pOS.xz);
                float u = saturate((r - _InnerRadius) / max(_OuterRadius - _InnerRadius, 1e-3));
                float4 prof = SAMPLE_TEXTURE2D_LOD(_RingTex, sampler_RingTex, float2(u, 0.5), 0);

                // fine ringlets, faded out where they would alias
                float f = u * _RippleFreq;
                float aa = saturate(1 - fwidth(f) * 0.9);
                float rip = (vnoise(f) * 0.6 + vnoise(f * 3.7 + 11.0) * 0.4 - 0.5) * 2 * aa;
                float opacity = saturate(prof.a * (1 + rip * _Ripple));
                float3 albedo = prof.rgb * (1 + rip * _Ripple * 0.5);

                float3 N = normalize(mul((float3x3)unity_ObjectToWorld, float3(0, 1, 0)));
                Light L = GetMainLight();
                float3 l = normalize(L.direction);
                float3 v = normalize(GetWorldSpaceViewDir(i.posWS));
                float nl = dot(N, l), nv = dot(N, v);
                float anl = max(abs(nl), 0.03), anv = max(abs(nv), 0.03);

                // planet shadow: is the planet between this point and the sun? (ring space, soft penumbra)
                float3 lOS = normalize(mul((float3x3)unity_WorldToObject, l));
                float b = dot(pOS, lOS);
                float closest = sqrt(max(dot(pOS, pOS) - b * b, 0));
                float shadow = b < 0 ? smoothstep(_PlanetRadius * (1 - _ShadowSoft), _PlanetRadius * (1 + _ShadowSoft), closest) : 1;

                float tau = opacity * 2.4;
                float hg = henyey(dot(-l, v), _ScatterG) * 4 * PI;       // 1 = isotropic
                float dust = opacity * (1 - 0.5 * opacity);
                float3 col;
                if (nl * nv > 0)
                {
                    // sunward face: Lommel-Seeliger reflection + faint back-scatter
                    col = albedo * (anl / (anl + anv)) * 2.0 * (0.85 + 0.15 * hg) ;
                }
                else
                {
                    // far face: light that made it through the ring + forward scatter (the backlit glow)
                    float trans = exp(-tau / anl);
                    col = albedo * (_Transmit * trans + _Scatter * dust * hg * 0.16);
                }
                col = col * L.color * _Exposure * shadow + albedo * _Ambient;
                return half4(col, opacity);
            }
            ENDHLSL
        }
    }
}