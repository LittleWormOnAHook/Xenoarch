// LiDAR 6 point cloud (11 Dec 2026): camera-facing additive dots expanded in view space from one mesh (4 verts per point,
// uv.xy = corner, uv.z = size multiplier). uv.z = 0 draws plain vertex-coloured lines / quads (bounding box, sweep curtain).
Shader "Xenoarch/LidarCloud"
{
    Properties
    {
        _PointSize ("Point size (m)", Float) = 0.05
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Unlit"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha One
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
            float _PointSize;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float4 color : COLOR; float3 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float4 color : COLOR; float3 uv : TEXCOORD0; };

            Varyings vert(Attributes i)
            {
                Varyings o;
                float3 ws = TransformObjectToWorld(i.positionOS.xyz);
                float3 vs = TransformWorldToView(ws);
                vs.xy += i.uv.xy * (_PointSize * i.uv.z);
                o.positionCS = TransformWViewToHClip(vs);
                o.color = i.color;
                o.uv = i.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float r = length(i.uv.xy);
                float a = i.uv.z > 0 ? saturate((1.0 - r) * 2.0) : 1.0;
                return half4(i.color.rgb, i.color.a * a);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
