// Unlit vertex-colour shader for the Grasshopper local-map wire terrain (RoverDisplays, Screen C).
// Used twice by one mesh: a depth-writing dark fill (so hills hide the wire behind them) and the wire lines on top.
Shader "Xenoarch/RoverMapWire"
{
    Properties
    {
        _ZW ("ZWrite", Float) = 1
        _OffF ("Offset factor", Float) = 0
        _OffU ("Offset units", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "Unlit"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite [_ZW]
            ZTest LEqual
            Cull Off
            Offset [_OffF], [_OffU]

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float4 color : COLOR; };

            Varyings vert(Attributes i)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(i.positionOS.xyz);
                o.color = i.color;
                return o;
            }

            half4 frag(Varyings i) : SV_Target { return i.color; }
            ENDHLSL
        }
    }
    Fallback Off
}
