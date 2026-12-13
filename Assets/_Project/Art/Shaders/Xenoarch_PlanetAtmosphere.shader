// URP port of PlanetPack02 "Custom/Planets_Atmosphere": a slightly larger shell around the planet, alpha-blended,
// coloured from inner to outer atmosphere by view angle and faded out on the night side (URP main light).
Shader "Xenoarch/Space/PlanetAtmosphere"
{
    Properties
    {
        _Highatmospherecolor ("High atmosphere colour", Color) = (0.14, 0.21, 0.94, 0)
        _Lowatmospherecolor ("Low atmosphere colour", Color) = (0.26, 0.48, 1, 1)
        _Inneratmosphere ("Inner atmosphere", Color) = (0.56, 0.67, 1, 1)
        _Outeratmospherelimit ("Outer atmosphere limit", Range(0, 1)) = 0.735
        _Outeratmopsheredensity ("Outer atmosphere density", Range(0, 1)) = 1
        _Inneratmopsheredensity ("Inner atmosphere density", Range(0, 1)) = 0.19
        _Innerouterlimit ("Inner outer limit", Range(0, 1)) = 0.665
        _Inneroutersmoothness ("Inner outer smoothness", Range(0, 1)) = 0.43
        _Brightness ("Brightness", Range(0, 4)) = 1.2
        _CloudDensity ("Cloud density", Range(0, 1)) = 0
        _CloudSeed ("Cloud seed", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _Highatmospherecolor; float4 _Lowatmospherecolor; float4 _Inneratmosphere;
                float _Outeratmospherelimit; float _Outeratmopsheredensity; float _Inneratmopsheredensity;
                float _Innerouterlimit; float _Inneroutersmoothness; float _Brightness;
                float _CloudDensity; float _CloudSeed;
            CBUFFER_END
            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 posWS : TEXCOORD0; float3 nWS : TEXCOORD1; float3 posOS : TEXCOORD2; };
            Varyings vert(Attributes i)
            {
                Varyings o;
                o.posWS = TransformObjectToWorld(i.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.posWS);
                o.nWS = TransformObjectToWorldNormal(i.normalOS);
                o.posOS = i.positionOS.xyz;
                return o;
            }
            float hash31(float3 p) { return frac(sin(dot(p, float3(127.1, 311.7, 74.7))) * 43758.5453); }
            float noise3(float3 p)
            {
                float3 i = floor(p), f = frac(p); f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(lerp(hash31(i), hash31(i + float3(1,0,0)), f.x), lerp(hash31(i + float3(0,1,0)), hash31(i + float3(1,1,0)), f.x), f.y),
                            lerp(lerp(hash31(i + float3(0,0,1)), hash31(i + float3(1,0,1)), f.x), lerp(hash31(i + float3(0,1,1)), hash31(i + float3(1,1,1)), f.x), f.y), f.z);
            }
            half4 frag(Varyings i, bool frontFace : SV_IsFrontFace) : SV_Target
            {
                // The mesh is a sphere of radius 0.5; integrate from the camera through its atmosphere.
                float3 origin = TransformWorldToObject(GetCameraPositionWS());
                if ((length(origin) > 0.5 && !frontFace) || (length(origin) <= 0.5 && frontFace)) discard;
                float3 ray = normalize(i.posOS - origin);
                float b = dot(origin, ray), c = dot(origin, origin) - 0.25;
                float disc = b * b - c;
                if (disc <= 0) discard;
                float start = max(0, -b - sqrt(disc)), end = -b + sqrt(disc);
                // Stop at the opaque planetary surface rather than accumulating its far atmosphere.
                float inner = 0.5 / 1.12;
                float ground = b * b - (dot(origin, origin) - inner * inner);
                if (ground > 0) { float hit = -b - sqrt(ground); if (hit > start) end = min(end, hit); }
                float stepSize = max(0, end - start) / 12.0;
                float optical = 0, cloud = 0;
                Light L = GetMainLight();
                float3 lightOS = normalize(TransformWorldToObjectDir(L.direction));
                [unroll] for (int s = 0; s < 12; s++)
                {
                    float3 p = origin + ray * (start + (s + 0.5) * stepSize);
                    float height = saturate((length(p) - inner) / (0.5 - inner));
                    float edge = 1.0 - smoothstep(0.65, 1.0, height);
                    float day = saturate(dot(normalize(p), lightOS) * 2.0 + 0.25);
                    optical += exp(-height * 3.5) * edge * day * stepSize;
                    if (_CloudDensity > 0.001)
                    {
                        float band = smoothstep(0.05, 0.22, height) * (1.0 - smoothstep(0.35, 0.65, height));
                        float n = noise3(normalize(p) * 7.0 + _CloudSeed) * 0.7 + noise3(normalize(p) * 17.0 + _CloudSeed) * 0.3;
                        cloud += smoothstep(0.48, 0.7, n) * band * day * stepSize;
                    }
                }
                float alpha = saturate(1.0 - exp(-optical * _Outeratmopsheredensity * 38.0 - cloud * _CloudDensity * 55.0));
                float cloudWeight = saturate(cloud * _CloudDensity * 18.0);
                float phase = 0.75 * (1.0 + pow(dot(-ray, lightOS), 2.0));
                float3 color = lerp(_Lowatmospherecolor.rgb * phase, float3(0.95, 0.96, 1.0), cloudWeight) * L.color * _Brightness;
                return half4(color, alpha);
            }
            ENDHLSL
        }
    }
}
