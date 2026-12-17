Shader "Hidden/Xenoarch/SurfaceVolumeFog"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            ZWrite Off ZTest Always Cull Off
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D_X(_FogDepth); SAMPLER(sampler_FogDepth);
            float4 _FogCenterRadius, _FogTint;
            float _FogDensity, _FogHeight;
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };
            Varyings Vert(uint id : SV_VertexID)
            {
                Varyings o; o.positionCS = GetFullScreenTriangleVertexPosition(id);
                o.uv = GetFullScreenTriangleTexCoord(id); return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                float depth = SAMPLE_TEXTURE2D_X(_FogDepth, sampler_FogDepth, i.uv).r;
                #if !UNITY_REVERSED_Z
                depth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, depth);
                #endif
                float3 cameraPosition = GetCameraPositionWS();
                float3 worldPoint = ComputeWorldSpacePosition(i.uv, depth, UNITY_MATRIX_I_VP);
                float3 delta = worldPoint - cameraPosition;
                float distance = min(length(delta), 2500.0);
                float3 direction = normalize(delta);
                float stepLength = distance / 12.0, amount = 0;
                [unroll] for (int s = 0; s < 12; s++)
                {
                    float3 samplePosition = cameraPosition + direction * ((s + 0.5) * stepLength);
                    float altitude = max(0, length(samplePosition - _FogCenterRadius.xyz) - _FogCenterRadius.w);
                    float fogHeight = _FogHeight > 1.0 ? _FogHeight : 180.0;
                    float falloff = exp(-altitude / fogHeight) * (1.0 - smoothstep(fogHeight * 3.9, fogHeight * 7.8, altitude));
                    // Slow, world-space variation gives the fog depth without moving it with the camera.
                    float variation = 0.8 + 0.2 * sin(dot(samplePosition, float3(0.0031, 0.0023, 0.0027)) + _Time.y * 0.03);
                    amount += falloff * variation * stepLength;
                }
                return half4(_FogTint.rgb, saturate(1.0 - exp(-amount * _FogDensity)));
            }
            ENDHLSL
        }
    }
}
