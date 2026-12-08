// Xenoarch Decal Wear: decal-only sub-shader for URP Decal Projectors (DBuffer, screen-space and forward emissive).
// Part of the Xenoarch shader set (Assets/_Project/Shaders/Decals). Sibling of "Xenoarch/Mega Decal", but built for
// layered ship wear: colour tint, per-channel affect toggles, HDR emission with animation, heat tint (blued titanium),
// angle fade, packed channel mask, and a damage-style reveal with a glowing edge.
// Use on a URP Decal Projector. Enable "GPU Instancing" on the material (the inspector does it).
Shader "Xenoarch/Decals/Wear"
{
    Properties
    {
        // ---- Colour ----
        [MainTexture] _BaseMap("Albedo (RGB) + Mask (A)", 2D) = "white" {}
        [MainColor] _BaseColor("Tint", Color) = (1,1,1,1)
        _TintStrength("Tint Strength", Range(0, 1)) = 1
        _TintReplace("Tint Recolour (0 multiply, 1 recolour by luminance)", Range(0, 1)) = 0
        _ColorBoost("Colour Brightness", Range(0, 8)) = 1
        _Opacity("Opacity", Range(0, 2)) = 1
        _AlphaContrast("Mask Contrast", Range(0.05, 12)) = 1
        _AlphaBias("Mask Bias", Range(-1, 1)) = 0

        // ---- Normal ----
        [NoScaleOffset][Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        _NormalStrength("Normal Strength", Range(0, 8)) = 1
        _NormalBlend("Normal Opacity", Range(0, 1)) = 1

        // ---- Metal / AO / Smoothness ----
        [NoScaleOffset] _MaskMap("Mask Map (R metal, G AO, A smooth)", 2D) = "white" {}
        _Metallic("Metallic", Range(0, 1)) = 0
        _Smoothness("Smoothness", Range(0, 1)) = 0.5
        _OcclusionStrength("Occlusion Strength", Range(0, 1)) = 1
        _MAOSOpacity("Metal/AO/Smoothness Opacity", Range(0, 1)) = 1

        // ---- Packed channel mask (R colour + emission, G normal, B metal/AO/smooth) ----
        [NoScaleOffset] _ChannelMask("Channel Mask (R colour, G normal, B MAOS)", 2D) = "white" {}
        [HideInInspector] _ChannelMaskOn("__chmask", Float) = 0

        // ---- Emission ----
        [HDR] _EmissionColor("Emission Color", Color) = (0,0,0,1)
        _EmissionIntensity("Emission Intensity", Range(0, 200)) = 1
        [NoScaleOffset] _EmissionMap("Emission Mask", 2D) = "white" {}
        [Enum(Emission Map, 0, Base Alpha, 1, Base Luminance, 2)] _EmissionSource("Emission Mask Source", Float) = 0
        [Enum(Off, 0, Pulse, 1, Blink, 2, Flicker, 3, Chase, 4)] _EmissionAnim("Animation", Float) = 0
        _AnimSpeed("Speed (cycles per second, negative reverses chase)", Range(-40, 40)) = 1
        _AnimDepth("Depth", Range(0, 1)) = 0.5
        _AnimChaseCount("Chase Count", Range(1, 128)) = 8
        [Enum(U, 0, V, 1)] _AnimChaseAxis("Chase Axis", Float) = 0
        _AnimPhase("Phase Offset", Range(0, 1)) = 0
        [Toggle] _AnimDesync("Desync Per Decal", Float) = 1

        // ---- Heat tint (blued titanium, scorched metal) ----
        _HeatAmount("Heat Tint Amount", Range(0, 1)) = 0
        _HeatLevel("Heat Level", Range(0, 3)) = 1
        _HeatAngle("Heat Direction (deg, hotter toward)", Range(0, 360)) = 90
        _HeatSharpness("Heat Falloff", Range(0.1, 8)) = 1
        _HeatNoise("Heat Noise", Range(0, 1)) = 0.3
        _HeatGlow("Heat Glow (needs Emission on)", Range(0, 100)) = 0

        // ---- Damage reveal (drive from script for damage-driven decals) ----
        _Reveal("Reveal (1 = whole decal, lower erodes)", Range(0, 1)) = 1
        _RevealNoiseScale("Reveal Noise Scale", Range(0.5, 96)) = 6
        _RevealSoftness("Reveal Softness", Range(0.001, 0.6)) = 0.08
        [HDR] _RevealEdgeColor("Reveal Edge Glow", Color) = (0,0,0,1)
        _RevealEdgeWidth("Reveal Edge Width", Range(0.001, 0.5)) = 0.05
        _Seed("Noise Seed", Range(0, 100)) = 0

        // ---- Projection ----
        [Toggle] _AngleFadeOn("Angle Fade", Float) = 0
        _AngleFadeStart("Angle Fade Start (deg)", Range(0, 90)) = 50
        _AngleFadeEnd("Angle Fade End (deg)", Range(0, 90)) = 80
        _EdgeFade("Box Edge Fade", Range(0.001, 0.5)) = 0.05
        _UVRotate("UV Rotation (deg)", Range(-180, 180)) = 0

        [HideInInspector] _AffectAlbedo("__albedo", Float) = 1
        [HideInInspector] _AffectNormal("__normal", Float) = 1
        [HideInInspector] _AffectMAOS("__maos", Float) = 0
        [HideInInspector] _AffectEmission("__emission", Float) = 0
        [HideInInspector] _DecalColorMask0("__cm0", Float) = 15
        [HideInInspector] _DecalColorMask1("__cm1", Float) = 15
        [HideInInspector] _DecalColorMask2("__cm2", Float) = 0
        [HideInInspector] _DrawOrder("Draw Order", Range(-50, 50)) = 0
        [HideInInspector][Enum(Depth Bias, 0, View Bias, 1)] _DecalMeshBiasType("DecalMesh BiasType", Float) = 0
        [HideInInspector] _DecalMeshDepthBias("DecalMesh DepthBias", Float) = 0
        [HideInInspector] _DecalMeshViewBias("DecalMesh ViewBias", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "PreviewType" = "Plane" "DisableBatching" = "False" }

        Pass
        {
            Name "DBufferProjector"
            Tags { "LightMode" = "DBufferProjector" }
            Cull Front
            ZTest Greater
            ZWrite Off
            Blend 0 SrcAlpha OneMinusSrcAlpha, Zero OneMinusSrcAlpha
            Blend 1 SrcAlpha OneMinusSrcAlpha, Zero OneMinusSrcAlpha
            Blend 2 SrcAlpha OneMinusSrcAlpha, Zero OneMinusSrcAlpha
            ColorMask [_DecalColorMask0]
            ColorMask [_DecalColorMask1] 1
            ColorMask [_DecalColorMask2] 2

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex XDWVertex
            #pragma fragment XDWDBufferFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _DBUFFER_MRT1 _DBUFFER_MRT2 _DBUFFER_MRT3
            #pragma shader_feature_local_fragment _MATERIAL_AFFECTS_NORMAL
            #pragma shader_feature_local_fragment _DECALWEAR_ANGLEFADE
            #pragma shader_feature_local_fragment _DECALWEAR_CHANNELMASK
            #define XDW_DBUFFER 1
            #include "XenoDecalWearPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DecalScreenSpaceProjector"
            Tags { "LightMode" = "DecalScreenSpaceProjector" }
            Cull Front
            ZTest Greater
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex XDWVertex
            #pragma fragment XDWScreenSpaceFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #pragma shader_feature_local_fragment _MATERIAL_AFFECTS_NORMAL
            #pragma shader_feature_local_fragment _MATERIAL_AFFECTS_EMISSION
            #pragma shader_feature_local_fragment _DECALWEAR_ANGLEFADE
            #pragma shader_feature_local_fragment _DECALWEAR_CHANNELMASK
            #define XDW_SCREENSPACE 1
            #include "XenoDecalWearPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DecalProjectorForwardEmissive"
            Tags { "LightMode" = "DecalProjectorForwardEmissive" }
            Cull Front
            ZTest Greater
            ZWrite Off
            Blend 0 SrcAlpha One

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex XDWVertex
            #pragma fragment XDWEmissiveFragment
            #pragma multi_compile_instancing
            #pragma shader_feature_local_fragment _DECALWEAR_ANGLEFADE
            #pragma shader_feature_local_fragment _DECALWEAR_CHANNELMASK
            #define _MATERIAL_AFFECTS_EMISSION 1
            #define XDW_EMISSIVE 1
            #include "XenoDecalWearPass.hlsl"
            ENDHLSL
        }
    }

    CustomEditor "Xenoarch.Shaders.Editor.XenoDecalWearGUI"
}
