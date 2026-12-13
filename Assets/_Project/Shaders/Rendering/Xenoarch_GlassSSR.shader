Shader "Hidden/Xenoarch/GlassSSR"
{
    Properties
    {
        _SSRIntensity ("Intensity", Range(0, 2)) = 0.65
        _SSRMaxSteps ("Max Steps", Range(8, 64)) = 24
        _SSRThickness ("Thickness", Range(0.05, 2)) = 0.35
        _SSRMaxDistance ("Max Distance", Range(1, 80)) = 24
        _SSREdgeFade ("Edge Fade", Range(0.01, 0.4)) = 0.12
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+10" "RenderType"="Transparent" }
        Pass
        {
            Name "GlassSSR"
            Tags { "LightMode"="UniversalForward" }
            ZWrite Off
            ZTest LEqual
            Cull [_Cull]
            Blend One OneMinusSrcAlpha
            ColorMask RGB

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D_X(_XenoSSRColor);
            SAMPLER(sampler_XenoSSRColor);
            TEXTURE2D_X(_XenoSSRDepth);
            SAMPLER(sampler_XenoSSRDepth);

            CBUFFER_START(UnityPerMaterial)
                float _SSRIntensity;
                float _SSRMaxSteps;
                float _SSRThickness;
                float _SSRMaxDistance;
                float _SSREdgeFade;
                float _Cull;
            CBUFFER_END

            struct Attr
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct V2F
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            V2F Vert(Attr v)
            {
                V2F o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            float3 SampleSSRColor(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X_LOD(_XenoSSRColor, sampler_XenoSSRColor, uv, 0).rgb;
            }

            float SampleSSRDepth(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X_LOD(_XenoSSRDepth, sampler_XenoSSRDepth, uv, 0).r;
            }

            float2 ClipToUV(float4 clip)
            {
                float3 ndc = clip.xyz * rcp(max(clip.w, 1e-6));
                return ndc.xy * 0.5 + 0.5;
            }

            float EdgeFade(float2 uv, float fade)
            {
                float2 d = abs(uv * 2.0 - 1.0);
                float m = max(d.x, d.y);
                return 1.0 - smoothstep(1.0 - fade, 1.0, m);
            }

            half4 Frag(V2F i, float facing : VFACE) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 n = normalize(i.normalWS) * (facing >= 0.0 ? 1.0 : -1.0);
                float3 v = normalize(GetCameraPositionWS() - i.positionWS);
                float ndv = saturate(dot(n, v));
                float fresnel = 0.04 + 0.96 * pow(1.0 - ndv, 5.0);
                float3 refl = reflect(-v, n);

                int steps = (int)max(_SSRMaxSteps, 8);
                float thickness = max(_SSRThickness, 0.05);
                float maxDist = max(_SSRMaxDistance, 1.0);
                float stepWorld = maxDist / (float)steps;
                float3 pos = i.positionWS + refl * (0.04 + stepWorld * 0.25);

                float3 hitCol = 0;
                float hitW = 0;
                [loop] for (int s = 0; s < 64; s++)
                {
                    if (s >= steps) break;
                    pos += refl * stepWorld;
                    float travelled = distance(pos, i.positionWS);
                    if (travelled > maxDist) break;

                    float4 clip = TransformWorldToHClip(pos);
                    if (clip.w <= 0.0) break;
                    float2 uv = ClipToUV(clip);
                    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) break;

                    float rawDepth = SampleSSRDepth(uv);
                    if (rawDepth <= 1e-5 || rawDepth >= 0.999999) continue;

                    float sceneEye = LinearEyeDepth(rawDepth, _ZBufferParams);
                    float3 viewPos = TransformWorldToView(pos);
                    float rayEye = -viewPos.z;
                    float delta = rayEye - sceneEye;
                    if (delta > 0.0 && delta < thickness)
                    {
                        hitCol = SampleSSRColor(uv);
                        hitW = EdgeFade(uv, _SSREdgeFade);
                        break;
                    }
                    if (delta > thickness * 2.0) break;
                    stepWorld *= 1.045;
                }

                float w = saturate(fresnel * _SSRIntensity) * hitW;
                return half4(hitCol * w, w);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
