// Xenoarch Mega Unlit: screens, signage, emissive strips, holograms, glow cards, unlit foliage cards.
// Same material inputs as Mega Lit (SRP Batcher + DOTS instancing compatible). Not for water / sky / UI / VFX.
Shader "Xenoarch/Mega Unlit"
{
    Properties
    {
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1,1,1,1)
        _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        [HDR] _EmissionColor("Emission Color", Color) = (0,0,0,1)
        [NoScaleOffset] _EmissionMap("Emission Map", 2D) = "white" {}
        _VertexColorTint("Vertex Colour Tint", Range(0, 1)) = 0
        _UVScroll("UV Scroll (xy per second)", Vector) = (0, 0, 0, 0)
        _TriplanarScale("Triplanar Tiles per Metre", Float) = 0.5
        _TriplanarSharpness("Triplanar Blend Sharpness", Range(1, 16)) = 4
        _SoftFadeDistance("Soft Depth Fade (m)", Float) = 0.5
        _DissolveNoise("Dissolve Noise", 2D) = "gray" {}
        _Dissolve("Dissolve", Range(0, 1)) = 0
        _DissolveEdgeWidth("Dissolve Edge Width", Range(0.001, 0.3)) = 0.05
        [HDR] _DissolveEdgeColor("Dissolve Edge Colour", Color) = (4, 1.6, 0.4, 1)
        _DissolveWorldScale("Dissolve World Noise Scale (0 = use texture)", Float) = 0
        [HDR] _RimColor("Rim Colour (A adds opacity)", Color) = (0.3, 0.7, 1.0, 0.5)
        _RimPower("Rim Power", Range(0.5, 16)) = 3
        _WindDirection("Wind Direction (world)", Vector) = (1, 0, 0.3, 0)
        _WindStrength("Wind Strength", Range(0, 2)) = 0.15
        _WindSpeed("Wind Speed", Range(0, 10)) = 1.5
        _WindFrequency("Flutter Frequency", Range(0, 20)) = 8
        _WindFlutter("Flutter Amount", Range(0, 2)) = 0.5
        _WindHeightScale("Wind Height Falloff (1/m)", Float) = 1
        _WindVertexMask("Vertex Colour R Masks Wind", Range(0, 1)) = 0
        _InteractionStrength("Interaction Push", Range(0, 2)) = 0.5

        [HideInInspector] _UVMode("__uvmode", Float) = 0
        [HideInInspector] _DissolveEnabled("__dissolve", Float) = 0
        [HideInInspector] _RimEnabled("__rim", Float) = 0
        [HideInInspector] _WindEnabled("__wind", Float) = 0
        [HideInInspector] _SoftFadeEnabled("__softfade", Float) = 0
        [HideInInspector] _CastShadows("__castshadows", Float) = 0
        [HideInInspector] _Surface("__surface", Float) = 0.0
        [HideInInspector] _Blend("__blend", Float) = 0.0
        [HideInInspector] _Cull("__cull", Float) = 2.0
        [HideInInspector] _AlphaClip("__clip", Float) = 0.0
        [HideInInspector] _SrcBlend("__src", Float) = 1.0
        [HideInInspector] _DstBlend("__dst", Float) = 0.0
        [HideInInspector] _SrcBlendAlpha("__srcA", Float) = 1.0
        [HideInInspector] _DstBlendAlpha("__dstA", Float) = 0.0
        [HideInInspector] _ZWrite("__zw", Float) = 1.0
        [HideInInspector] _AlphaToMask("__alphaToMask", Float) = 0.0
        [HideInInspector] _QueueOffset("Queue offset", Float) = 0.0

        // Shared CBUFFER members (unused by Unlit, declared so the SRP Batcher sees one consistent layout)
        [HideInInspector] _SpecColor("Specular", Color) = (0.2, 0.2, 0.2, 1)
        [HideInInspector] _WearColor("Exposed Material (RGB, A metallic)", Color) = (0.62, 0.6, 0.58, 1)
        [HideInInspector] _GrimeColor("Grime Tint", Color) = (0.45, 0.4, 0.35, 1)
        [HideInInspector] _CoverageColor("Coverage Colour", Color) = (0.72, 0.42, 0.28, 1)
        [HideInInspector] _CoverageDirection("Coverage Direction (world)", Vector) = (0, 1, 0, 0)
        [HideInInspector] _SSSColor("Subsurface Colour", Color) = (0.55, 0.85, 0.3, 1)
        [HideInInspector] _Smoothness("Smoothness", Range(0.0, 1.0)) = 0.5
        [HideInInspector] _Metallic("Metallic", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _BumpScale("Normal Scale", Float) = 1.0
        [HideInInspector] _OcclusionStrength("Occlusion Strength", Range(0.0, 1.0)) = 1.0
        [HideInInspector] _DoubleSidedNormalMode("Back-face Normals (0 none, 1 flip)", Float) = 0
        [HideInInspector] _Parallax("Parallax / POM Depth", Range(0.0, 0.15)) = 0.02
        [HideInInspector] _POMSteps("POM Max Steps", Range(4, 64)) = 16
        [HideInInspector] _StochasticContrast("Stochastic Blend Contrast", Range(1, 8)) = 3
        [HideInInspector] _DetailAlbedoScale("Detail Albedo Strength", Range(0, 2)) = 1
        [HideInInspector] _DetailNormalScale("Detail Normal Strength", Range(0, 2)) = 1
        [HideInInspector] _DetailMetalStrength("Detail Metal Strength", Range(0, 1)) = 0.35
        [HideInInspector] _DetailSmoothStrength("Detail Smoothness Strength", Range(0, 1)) = 0.5
        [HideInInspector] _DetailAOStrength("Detail AO Strength", Range(0, 1)) = 1
        [HideInInspector] _WearLevel("Wear Level (0 clean, 1 light, 2 medium, 3 heavy)", Range(0, 3)) = 1
        [HideInInspector] _EdgeWear("Edge Wear", Range(0, 1)) = 0.6
        [HideInInspector] _Grime("Grime", Range(0, 1)) = 0.5
        [HideInInspector] _ScratchStrength("Scratches", Range(0, 1)) = 0.5
        [HideInInspector] _GrimeStreaks("Grime Streaks", Range(0, 1)) = 0.3
        [HideInInspector] _CoverageAmount("Coverage Amount", Range(0, 1)) = 0.3
        [HideInInspector] _CoverageSharpness("Coverage Sharpness", Range(1, 32)) = 8
        [HideInInspector] _CoverageSmoothness("Coverage Smoothness", Range(0, 1)) = 0.2
        [HideInInspector] _CoverageNormalBlend("Coverage Flattens Normal", Range(0, 1)) = 0.6
        [HideInInspector] _CoverageNoiseScale("Coverage Noise Scale", Float) = 0.5
        [HideInInspector] _CoverageVertexMask("Vertex Colour G Masks Coverage", Range(0, 1)) = 0
        [HideInInspector] _Wetness("Wetness", Range(0, 1)) = 0.5
        [HideInInspector] _WetDarkening("Wet Darkening", Range(0, 1)) = 0.6
        [HideInInspector] _PuddleAmount("Puddles", Range(0, 1)) = 0.3
        [HideInInspector] _RainRipples("Rain Ripples", Range(0, 1)) = 0.5
        [HideInInspector] _RippleScale("Ripple Scale", Float) = 2
        [HideInInspector] _RippleSpeed("Ripple Speed", Float) = 1.2
        [HideInInspector] _ClearCoatMask("Clear Coat", Range(0, 1)) = 1
        [HideInInspector] _ClearCoatSmoothness("Clear Coat Smoothness", Range(0, 1)) = 0.95
        [HideInInspector] _Anisotropy("Anisotropy", Range(-1, 1)) = 0.7
        [HideInInspector] _AnisotropyRotation("Anisotropy Rotation", Range(0, 1)) = 0
        [HideInInspector] _IridescenceStrength("Iridescence", Range(0, 1)) = 0.8
        [HideInInspector] _IridescenceThickness("Film Thickness", Range(0, 4)) = 1.2
        [HideInInspector] _IridescenceShift("Film Shift", Range(0, 1)) = 0
        [HideInInspector] _SSSStrength("Subsurface Strength", Range(0, 4)) = 1
        [HideInInspector] _SSSDistortion("Subsurface Normal Distortion", Range(0, 1)) = 0.3
        [HideInInspector] _SSSPower("Subsurface Falloff", Range(0.5, 16)) = 4
        [HideInInspector] _SSSAmbient("Subsurface Ambient", Range(0, 1)) = 0.2
        [HideInInspector] _SSSShadowSoftness("Subsurface Shadow Softness", Range(0, 1)) = 0.5
        [HideInInspector] _TessFactor("Tessellation Factor", Range(1, 32)) = 8
        [HideInInspector] _TessMinDistance("Tessellation Full Detail Distance", Float) = 5
        [HideInInspector] _TessMaxDistance("Tessellation Fade Distance", Float) = 30
        [HideInInspector] _TessPhong("Phong Smoothing", Range(0, 1)) = 0
        [HideInInspector] _DisplacementStrength("Displacement (m)", Float) = 0.05
        [HideInInspector] _DisplacementMid("Displacement Mid-level", Range(0, 1)) = 0.5
        [HideInInspector] _DetailMap("Detail Albedo x2", 2D) = "linearGrey" {}
        [HideInInspector] _WearMap("Wear Map (R edges, G cavity, B scratches)", 2D) = "black" {}
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }
        LOD 100

        Pass
        {
            Name "Unlit"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Blend [_SrcBlend][_DstBlend], [_SrcBlendAlpha][_DstBlendAlpha]
            ZWrite [_ZWrite]
            Cull [_Cull]
            AlphaToMask [_AlphaToMask]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex XMUnlitVertex
            #pragma fragment XMUnlitFragment
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SURFACE_TYPE_TRANSPARENT
            #pragma shader_feature_local_fragment _ALPHAPREMULTIPLY_ON
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _XM_TRIPLANAR
            #pragma shader_feature_local_fragment _XM_DISSOLVE
            #pragma shader_feature_local_fragment _XM_RIM
            #pragma shader_feature_local_fragment _XM_SOFTFADE
            #pragma shader_feature_local_vertex _XM_WIND
            #include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "XenoMegaUnlitPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex XMDepthShadowVertex
            #pragma fragment XMDepthShadowFragment
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _XM_TRIPLANAR
            #pragma shader_feature_local_fragment _XM_DISSOLVE
            #pragma shader_feature_local_vertex _XM_WIND
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define XM_PASS_SHADOW 1
            #include "XenoMegaPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex XMDepthShadowVertex
            #pragma fragment XMDepthShadowFragment
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _XM_TRIPLANAR
            #pragma shader_feature_local_fragment _XM_DISSOLVE
            #pragma shader_feature_local_vertex _XM_WIND
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define XM_PASS_DEPTH 1
            #include "XenoMegaPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormalsOnly"
            Tags { "LightMode" = "DepthNormalsOnly" }
            ZWrite On
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex XMDepthNormalsVertex
            #pragma fragment XMDepthNormalsFragment
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _XM_TRIPLANAR
            #pragma shader_feature_local_fragment _XM_DISSOLVE
            #pragma shader_feature_local_vertex _XM_WIND
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define XM_PASS_DEPTHNORMALS 1
            #include "XenoMegaPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex XMMotionVertex
            #pragma fragment XMMotionFragment
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _XM_TRIPLANAR
            #pragma shader_feature_local_fragment _XM_DISSOLVE
            #pragma shader_feature_local_vertex _XM_WIND
            #include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define XM_PASS_MOTION 1
            #include "XenoMegaPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "Meta"
            Tags { "LightMode" = "Meta" }
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex XMMetaVertex
            #pragma fragment XMMetaFragment
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _XM_TRIPLANAR
            #pragma shader_feature EDITOR_VISUALIZATION
            #define XM_PASS_META 1
            #include "XenoMegaPasses.hlsl"
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
    CustomEditor "Xenoarch.Shaders.Editor.XenoMegaUnlitGUI"
}
