// Additive corona / prominence shell around the 3D star. Soft radial halo, streaming coronal
// rays, and animated limb flames. Cheap at distance via _Lod (the mesh is hidden by script when tiny).
// _InnerRatio is photosphere radius / this shell's radius so one shader can drive the inner flame
// shell and the outer streamer shell.
Shader "Xenoarch/StarCorona"
{
    Properties
    {
        [HDR] _Color ("Colour (HDR)", Color) = (8, 6, 3, 1)
        _Glow ("Glow", Range(0, 8)) = 1.4
        _Lod ("Distance LOD (0=near)", Range(0, 1)) = 0
        _InnerRatio ("Photosphere / shell radius", Range(0.2, 0.95)) = 0.645
        _Prominence ("Prominences / flames", Range(0, 3)) = 1
        _Streamers ("Coronal streamers", Range(0, 3)) = 1
    }
    SubShader
    {
        Tags { "Queue"="Transparent-40" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Blend One One
        ZWrite Off
        ZTest LEqual
        Cull Off
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _Color; float _Glow; float _Lod; float _InnerRatio; float _Prominence; float _Streamers;
            CBUFFER_END
            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 nWS : TEXCOORD0; float3 posWS : TEXCOORD1; float3 posOS : TEXCOORD2; };
            Varyings vert(Attributes i)
            {
                Varyings o;
                o.posOS = i.positionOS.xyz;
                VertexPositionInputs vp = GetVertexPositionInputs(i.positionOS.xyz);
                o.positionCS = vp.positionCS;
                o.posWS = vp.positionWS;
                o.nWS = TransformObjectToWorldNormal(i.normalOS);
                return o;
            }
            float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            float VNoise(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
            }
            float Fbm(float2 p)
            {
                float s = 0, a = 0.5;
                [unroll] for (int n = 0; n < 4; n++) { s += VNoise(p) * a; p = p * 2.07 + 13.1; a *= 0.5; }
                return s;
            }
            half4 frag(Varyings i) : SV_Target
            {
                float lod = saturate(_Lod);
                float3 center = mul(GetObjectToWorldMatrix(), float4(0, 0, 0, 1)).xyz;
                float shellR = length(mul(GetObjectToWorldMatrix(), float4(0.5, 0, 0, 0)).xyz);
                float photoR = max(shellR * _InnerRatio, 1e-5);

                float3 cam = GetCameraPositionWS();
                float3 toCam = cam - center;
                float dist = length(toCam);
                float3 viewZ = toCam / max(dist, 1e-5);
                float3 offset = i.posWS - center;
                float3 perp = offset - viewZ * dot(offset, viewZ);
                float rad = length(perp) / photoR;

                // Keep the photosphere face clear; fade in at the limb.
                float face = saturate((rad - 0.96) / 0.04);
                if (face <= 0.0) return half4(0, 0, 0, 1);

                float t = _Time.y;
                float3 p = normalize(i.posOS);
                float ang = atan2(p.z, p.x);
                float u = max(rad - 1.0, 0.0);

                // Soft volumetric halo outside the limb.
                float halo = exp(-u * 3.2) * 0.85 + exp(-u * 1.15) * 0.28 + exp(-u * 0.45) * 0.08;

                // Radial streamers: structured in angle, stretched in radius.
                float stream = 0;
                if (lod < 0.9 && _Streamers > 0.01)
                {
                    float n1 = Fbm(float2(ang * 1.8 + t * 0.04, u * 0.65 - t * 0.06));
                    float n2 = Fbm(float2(ang * 4.0 - t * 0.03, u * 1.1 + t * 0.05));
                    stream = pow(saturate(n1 * 1.15), 2.2) * lerp(0.35, 1.0, n2);
                    stream *= exp(-u * 0.85) * _Streamers * (1.0 - lod);
                }

                // Animated prominence / flame tongues just outside the limb.
                float pr = 0;
                if (lod < 0.8 && _Prominence > 0.01 && rad > 0.98 && rad < 1.7)
                {
                    float lobe = pow(saturate(Fbm(float2(ang * 2.0 + t * 0.13, t * 0.22)) * 1.25), 2.8);
                    float erupt = pow(saturate(VNoise(float2(ang * 1.15 - t * 0.08, floor(t * 0.45))) * 1.1), 5.0);
                    float reach = lerp(0.06, 0.42, lobe) + erupt * 0.38;
                    float along = saturate(1.0 - abs(rad - (1.0 + reach * 0.55)) / (reach * 0.85 + 0.04));
                    pr = along * along * (lobe * 1.1 + erupt * 1.6) * _Prominence * (1.0 - lod);
                }

                float chroma = saturate(1.0 - abs(rad - 1.0) / 0.06) * 0.55 * (1.0 - lod * 0.5);
                float3 flameCol = float3(1.25, 0.55, 0.18);
                float3 streamCol = lerp(_Color.rgb, float3(1.05, 0.82, 0.6), 0.35);
                float3 c = _Color.rgb * _Glow * (halo * (0.55 + stream * 1.3) + chroma)
                         + streamCol * stream * _Glow * 1.1
                         + _Color.rgb * flameCol * pr * _Glow * 1.8;
                c *= (1.0 - lod * 0.55) * face;
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
