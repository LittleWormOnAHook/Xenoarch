// PFFoundation Phase 3 (2026-12-15) GENERATED COPY of Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/XenoMegaLit_DigClip.shader (name + include path only).
// EXPERIMENTAL COPY (Anthony, 9 Dec 2026) of Assets/_Project/Shaders/Mega/XenoMegaLit.shader for the dig-anywhere test scene only (Xenoarch/Experimental/Mega Lit DigClip).
// Only change: includes point at the experimental copies / production originals; see VX_MegaSurface.hlsl for the clip.
// Xenoarch Mega Lit: one URP 17 shader for most opaque/cutout/transparent surfaces in the game.
// Hand-written HLSL, keyword-toggled features (shader_feature_local, only used combos get compiled).
// SRP Batcher + DOTS instancing (GPU Resident Drawer) compatible. See README.md for the feature guide.
Shader "Xenoarch/Experimental/PFF Mega Lit DigClip"
{
    Properties
    {
        [HideInInspector] _WorkflowMode("Workflow (0 specular, 1 metallic)", Float) = 1.0
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1,1,1,1)
        _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        _Smoothness("Smoothness", Range(0.0, 1.0)) = 0.5
        _Metallic("Metallic", Range(0.0, 1.0)) = 0.0
        _SpecColor("Specular", Color) = (0.2, 0.2, 0.2, 1)
        [NoScaleOffset] _SpecGlossMap("Specular (RGB) Smoothness (A)", 2D) = "white" {}
        [NoScaleOffset] _MaskMap("Mask Map (R metal, G AO, B detail mask, A smooth)", 2D) = "white" {}
        _OcclusionStrength("Occlusion Strength", Range(0.0, 1.0)) = 1.0
        [NoScaleOffset][Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        _BumpScale("Normal Scale", Float) = 1.0
        [HDR] _EmissionColor("Emission Color", Color) = (0,0,0,1)
        [NoScaleOffset] _EmissionMap("Emission Map", 2D) = "white" {}
        _VertexColorTint("Vertex Colour Tint", Range(0, 1)) = 0
        _DoubleSidedNormalMode("Back-face Normals (0 none, 1 flip)", Float) = 0
        _UVScroll("UV Scroll (xy per second)", Vector) = (0, 0, 0, 0)

        [NoScaleOffset] _ParallaxMap("Height Map (G)", 2D) = "gray" {}
        _Parallax("Parallax / POM Depth", Range(0.0, 0.15)) = 0.02
        _POMSteps("POM Max Steps", Range(4, 64)) = 16

        _TriplanarScale("Triplanar Tiles per Metre", Float) = 0.5
        _TriplanarSharpness("Triplanar Blend Sharpness", Range(1, 16)) = 4
        _StochasticContrast("Stochastic Blend Contrast", Range(1, 8)) = 3

        _DetailMap("Detail Albedo x2", 2D) = "linearGrey" {}
        [NoScaleOffset][Normal] _DetailNormalMap("Detail Normal", 2D) = "bump" {}
        [NoScaleOffset] _DetailMaskMap("Detail Mask Map (R metal, G AO, A smooth; 0.5 = neutral)", 2D) = "linearGrey" {}
        _DetailAlbedoScale("Detail Albedo Strength", Range(0, 2)) = 1
        _DetailNormalScale("Detail Normal Strength", Range(0, 2)) = 1
        _DetailMetalStrength("Detail Metal Strength", Range(0, 1)) = 0.35
        _DetailSmoothStrength("Detail Smoothness Strength", Range(0, 1)) = 0.5
        _DetailAOStrength("Detail AO Strength", Range(0, 1)) = 1

        _WearMap("Wear Map (R edges, G cavity, B scratches)", 2D) = "black" {}
        _WearLevel("Wear Level (0 clean, 1 light, 2 medium, 3 heavy)", Range(0, 3)) = 1
        _EdgeWear("Edge Wear", Range(0, 1)) = 0.6
        _Grime("Grime", Range(0, 1)) = 0.5
        _GrimeStreaks("Grime Streaks", Range(0, 1)) = 0.3
        _ScratchStrength("Scratches", Range(0, 1)) = 0.5
        _WearColor("Exposed Material (RGB, A metallic)", Color) = (0.62, 0.6, 0.58, 1)
        _GrimeColor("Grime Tint", Color) = (0.45, 0.4, 0.35, 1)

        _CoverageColor("Coverage Colour", Color) = (0.72, 0.42, 0.28, 1)
        [NoScaleOffset] _CoverageMap("Coverage Albedo (world top projection)", 2D) = "white" {}
        _CoverageDirection("Coverage Direction (world)", Vector) = (0, 1, 0, 0)
        _CoverageAmount("Coverage Amount", Range(0, 1)) = 0.3
        _CoverageSharpness("Coverage Sharpness", Range(1, 32)) = 8
        _CoverageSmoothness("Coverage Smoothness", Range(0, 1)) = 0.2
        _CoverageNormalBlend("Coverage Flattens Normal", Range(0, 1)) = 0.6
        _CoverageNoiseScale("Coverage Noise Scale", Float) = 0.5
        _CoverageVertexMask("Vertex Colour G Masks Coverage", Range(0, 1)) = 0

        _Wetness("Wetness", Range(0, 1)) = 0.5
        _WetDarkening("Wet Darkening", Range(0, 1)) = 0.6
        _PuddleAmount("Puddles", Range(0, 1)) = 0.3
        _RainRipples("Rain Ripples", Range(0, 1)) = 0.5
        _RippleScale("Ripple Scale", Float) = 2
        _RippleSpeed("Ripple Speed", Float) = 1.2

        _DissolveNoise("Dissolve Noise", 2D) = "gray" {}
        _Dissolve("Dissolve", Range(0, 1)) = 0
        _DissolveEdgeWidth("Dissolve Edge Width", Range(0.001, 0.3)) = 0.05
        [HDR] _DissolveEdgeColor("Dissolve Edge Colour", Color) = (4, 1.6, 0.4, 1)
        _DissolveWorldScale("Dissolve World Noise Scale (0 = use texture)", Float) = 0

        [HDR] _RimColor("Rim Colour", Color) = (0.3, 0.7, 1.0, 1)
        _RimPower("Rim Power", Range(0.5, 16)) = 4

        _ClearCoatMask("Clear Coat", Range(0, 1)) = 1
        _ClearCoatSmoothness("Clear Coat Smoothness", Range(0, 1)) = 0.95
        _Anisotropy("Anisotropy", Range(-1, 1)) = 0.7
        _AnisotropyRotation("Anisotropy Rotation", Range(0, 1)) = 0
        _IridescenceStrength("Iridescence", Range(0, 1)) = 0.8
        _IridescenceThickness("Film Thickness", Range(0, 4)) = 1.2
        _IridescenceShift("Film Shift", Range(0, 1)) = 0
        _SSSColor("Subsurface Colour", Color) = (0.55, 0.85, 0.3, 1)
        [NoScaleOffset] _ThicknessMap("Thickness (R, black = thin)", 2D) = "black" {}
        _SSSStrength("Subsurface Strength", Range(0, 4)) = 1
        _SSSDistortion("Subsurface Normal Distortion", Range(0, 1)) = 0.3
        _SSSPower("Subsurface Falloff", Range(0.5, 16)) = 4
        _SSSAmbient("Subsurface Ambient", Range(0, 1)) = 0.2
        _SSSShadowSoftness("Subsurface Shadow Softness", Range(0, 1)) = 0.5

        _WindDirection("Wind Direction (world)", Vector) = (1, 0, 0.3, 0)
        _WindStrength("Wind Strength", Range(0, 2)) = 0.15
        _WindSpeed("Wind Speed", Range(0, 10)) = 1.5
        _WindFrequency("Flutter Frequency", Range(0, 20)) = 8
        _WindFlutter("Flutter Amount", Range(0, 2)) = 0.5
        _WindHeightScale("Wind Height Falloff (1/m)", Float) = 1
        _WindVertexMask("Vertex Colour R Masks Wind", Range(0, 1)) = 0
        _InteractionStrength("Interaction Push", Range(0, 2)) = 0.5

        _TessFactor("Tessellation Factor", Range(1, 32)) = 8
        _TessMinDistance("Tessellation Full Detail Distance", Float) = 5
        _TessMaxDistance("Tessellation Fade Distance", Float) = 30
        _TessPhong("Phong Smoothing", Range(0, 1)) = 0
        _DisplacementStrength("Displacement (m)", Float) = 0.05
        _DisplacementMid("Displacement Mid-level", Range(0, 1)) = 0.5

        // feature toggles (the GUI turns these into keywords)
        [HideInInspector] _UVMode("__uvmode", Float) = 0
        [HideInInspector] _SoftFadeDistance("__softfade (Unlit only)", Float) = 0.5
        [HideInInspector] _ParallaxMode("__parallax", Float) = 0
        [HideInInspector] _MaterialModel("__model", Float) = 0
        [HideInInspector] _DetailEnabled("__detail", Float) = 0
        [HideInInspector] _WearEnabled("__wear", Float) = 0
        [HideInInspector] _CoverageEnabled("__coverage", Float) = 0
        [HideInInspector] _WetnessEnabled("__wet", Float) = 0
        [HideInInspector] _DissolveEnabled("__dissolve", Float) = 0
        [HideInInspector] _RimEnabled("__rim", Float) = 0
        [HideInInspector] _WindEnabled("__wind", Float) = 0
        [HideInInspector] _CastShadows("__castshadows", Float) = 1

        [ToggleOff] _SpecularHighlights("Specular Highlights", Float) = 1.0
        [ToggleOff] _EnvironmentReflections("Environment Reflections", Float) = 1.0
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
        [HideInInspector] _ReceiveShadows("Receive Shadows", Float) = 1.0
        [HideInInspector] _QueueOffset("Queue offset", Float) = 0.0

        [HideInInspector][NoScaleOffset]unity_Lightmaps("unity_Lightmaps", 2DArray) = "" {}
        [HideInInspector][NoScaleOffset]unity_LightmapsInd("unity_LightmapsInd", 2DArray) = "" {}
        [HideInInspector][NoScaleOffset]unity_ShadowMasks("unity_ShadowMasks", 2DArray) = "" {}
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "UniversalMaterialType" = "Lit"
            "IgnoreProjector" = "True"
        }
        LOD 300

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Blend [_SrcBlend][_DstBlend], [_SrcBlendAlpha][_DstBlendAlpha]
            ZWrite [_ZWrite]
            Cull [_Cull]
            AlphaToMask [_AlphaToMask]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex XMForwardVertex
            #pragma fragment XMForwardFragment

            // material features
            #pragma shader_feature_local_fragment _NORMALMAP
            #pragma shader_feature_local _VX_STRATA   // experimental: geology class textures on the pit ground (both stages: the vertex stage must write the class interpolants)
            #pragma shader_feature_local_fragment _MASKMAP
            #pragma shader_feature_local_fragment _SPECGLOSSMAP
            #pragma shader_feature_local_fragment _SPECULAR_SETUP
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SURFACE_TYPE_TRANSPARENT
            #pragma shader_feature_local_fragment _ALPHAPREMULTIPLY_ON
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma shader_feature_local_fragment _SPECULARHIGHLIGHTS_OFF
            #pragma shader_feature_local_fragment _ENVIRONMENTREFLECTIONS_OFF
            #pragma shader_feature_local_fragment _ _XM_PARALLAX _XM_POM
            #pragma shader_feature_local_fragment _ _XM_TRIPLANAR _XM_STOCHASTIC
            #pragma shader_feature_local_fragment _XM_DETAIL
            #pragma shader_feature_local_fragment _XM_WEAR
            #pragma shader_feature_local_fragment _XM_COVERAGE
            #pragma shader_feature_local_fragment _XM_WETNESS
            #pragma shader_feature_local_fragment _XM_DISSOLVE
            #pragma shader_feature_local_fragment _XM_RIM
            #pragma shader_feature_local_fragment _ _XM_CLEARCOAT _XM_ANISO _XM_IRIDESCENCE _XM_SSS
            #pragma shader_feature_local_vertex _XM_WIND

            // URP 17.4 pipeline keywords (Forward+ cluster loop, APV, light layers, decals, SSAO, cookies)
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
            #pragma multi_compile_fragment _ _DBUFFER_MRT1 _DBUFFER_MRT2 _DBUFFER_MRT3
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile_fragment _ LIGHTMAP_BICUBIC_SAMPLING
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #pragma multi_compile _ DYNAMICLIGHTMAP_ON
            #pragma multi_compile _ USE_LEGACY_LIGHTMAPS
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"
            #pragma instancing_options renderinglayer
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define XM_PASS_FORWARD 1
            #include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_MegaPasses.hlsl"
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
            #include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_MegaPasses.hlsl"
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
            #include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_MegaPasses.hlsl"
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
            #pragma shader_feature_local_fragment _NORMALMAP
            #pragma shader_feature_local _VX_STRATA   // experimental: geology class textures on the pit ground (both stages: the vertex stage must write the class interpolants)
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _ _XM_PARALLAX _XM_POM
            #pragma shader_feature_local_fragment _ _XM_TRIPLANAR _XM_STOCHASTIC
            #pragma shader_feature_local_fragment _XM_DETAIL
            #pragma shader_feature_local_fragment _XM_COVERAGE
            #pragma shader_feature_local_fragment _XM_WETNESS
            #pragma shader_feature_local_fragment _XM_DISSOLVE
            #pragma shader_feature_local_vertex _XM_WIND
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #define XM_PASS_DEPTHNORMALS 1
            #include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_MegaPasses.hlsl"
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
            #include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_MegaPasses.hlsl"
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
            #pragma shader_feature_local_fragment _SPECULAR_SETUP
            #pragma shader_feature_local_fragment _MASKMAP
            #pragma shader_feature_local_fragment _SPECGLOSSMAP
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _ _XM_TRIPLANAR _XM_STOCHASTIC
            #pragma shader_feature_local_fragment _XM_DETAIL
            #pragma shader_feature_local_fragment _XM_WEAR
            #pragma shader_feature_local_fragment _XM_COVERAGE
            #pragma shader_feature EDITOR_VISUALIZATION

            #define XM_PASS_META 1
            #include "Assets/_Project/Experimental/VoxelPatch/Moon/Shaders/VX_MegaPasses.hlsl"
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
    CustomEditor "Xenoarch.Shaders.Editor.XenoMegaLitGUI"
}
