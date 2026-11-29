// Xenoarch Mega Decal: hand-written URP Decal Projector shader (DBuffer + screen-space + emissive).
// Albedo / normal / metal-AO-smoothness / emission, projector-box edge fade and procedural wear breakup.
// Use on a URP Decal Projector (renderer has the Decal feature). Enable "GPU Instancing" on the material.
Shader "Xenoarch/Mega Decal"
{
    Properties
    {
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1,1,1,1)
        _DecalOpacity("Opacity", Range(0, 1)) = 1
        [NoScaleOffset][Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        _NormalStrength("Normal Strength", Range(0, 2)) = 1
        _NormalBlend("Normal Opacity", Range(0, 1)) = 1
        [NoScaleOffset] _MaskMap("Mask Map (R metal, G AO, A smooth)", 2D) = "white" {}
        _Metallic("Metallic", Range(0, 1)) = 0
        _Smoothness("Smoothness", Range(0, 1)) = 0.5
        _OcclusionStrength("Occlusion Strength", Range(0, 1)) = 1
        _MAOSOpacity("Metal/AO/Smoothness Opacity", Range(0, 1)) = 1
        [HDR] _EmissionColor("Emission", Color) = (0,0,0,1)
        [NoScaleOffset] _EmissionMap("Emission Map", 2D) = "white" {}
        _EdgeFade("Box Edge Fade", Range(0.001, 0.5)) = 0.05
        _WearBreakup("Wear Breakup", Range(0, 1)) = 0
        _WearBreakupScale("Wear Breakup Scale", Float) = 12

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
            #pragma vertex XMDecalVertex
            #pragma fragment XMDecalDBufferFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _DBUFFER_MRT1 _DBUFFER_MRT2 _DBUFFER_MRT3
            #pragma shader_feature_local_fragment _MATERIAL_AFFECTS_NORMAL
            #define XM_DECAL_DBUFFER 1
            #include "XenoMegaDecalPass.hlsl"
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
            #pragma vertex XMDecalVertex
            #pragma fragment XMDecalScreenSpaceFragment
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
            #define XM_DECAL_SCREENSPACE 1
            #include "XenoMegaDecalPass.hlsl"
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
            #pragma vertex XMDecalVertex
            #pragma fragment XMDecalEmissiveFragment
            #pragma multi_compile_instancing
            #define _MATERIAL_AFFECTS_EMISSION 1
            #define XM_DECAL_EMISSIVE 1
            #include "XenoMegaDecalPass.hlsl"
            ENDHLSL
        }
    }

    CustomEditor "Xenoarch.Shaders.Editor.XenoMegaDecalGUI"
}
