// Xenoarch/Glass : single-pass URP transparent specular glass with optional, cheap, runtime-drivable effect layers.
//
//  - Surface: tint, base opacity + thickness absorption (grazing edges get denser), Specular Color + Specular
//    (direct glints) + Reflection (environment, including edges) + smoothness. Own lighting; default reflections
//    are Gradient Sky (no URP probe sampling). Optional (weak) normal map.
//  - Effects (keyword _XGLASS_FX, everything inside is skipped when off; each layer also skips itself at amount 0):
//      Moisture (inner)   : fog + droplets + slow drips near the pane edges, animated fade (single pane: seen from inside only)
//      Dirt / dust        : procedural grime with streaks (or a texture), dust specks that catch the light
//      Rain (outer)       : rolling + beaded drops driven by Wetness; streak back with Airflow
//      Ice crystals       : dendritic frost growing in from the edges, driven by Cold; sparkles in the sun
//      Scratches / crack  : micro scratches that glint (anisotropic), impact crack + chip
//      HUD / heat         : subtle HUD projection tint + scanline, thermal tint and shimmer
//  - Optional _SCENECOLOR keyword: blur / refraction of _CameraOpaqueTexture behind fogged, frosted or wet pixels.
//
// Pane Mode "Single Double Sided Pane" (Cull Off): ONE mesh is both the cabin glass and the outer glass. SV_IsFrontFace picks the
//  face being looked at (Flip Outside Face if the mesh winding points inward): Inside / Outside Tint and Inside / Outside Reflection
//  apply per face, reflections and specular show on both faces, frost / dirt / dust / rain / heat / warp / cracks are drawn from
//  surface-space coordinates so they read the same, once, from either side (the far side sees them mirrored), and moisture only
//  shows from the inside. Pane Mode "Separate Panes" keeps the old Glass_Interior + Glass_Outer behaviour.
//
// All parameters live in UnityPerMaterial and are MaterialPropertyBlock friendly (XenoarchGlassFX drives them).
// No grab pass, no shadow caster, one forward pass.
Shader "Xenoarch/Glass"
{
    Properties
    {
        [Header(Surface)]
        _BaseColor("Tint (alpha = clarity)", Color) = (0.82, 0.93, 1.0, 1)
        _Opacity("Base Opacity", Range(0, 1)) = 0.04
        _AbsorptionDensity("Absorption Density", Range(0, 30)) = 3
        _Thickness("Thickness (m)", Range(0, 0.2)) = 0.012
        _SpecColor("Specular Color", Color) = (0.04, 0.04, 0.04, 1)
        _Specular("Specular", Range(0, 8)) = 1
        _Smoothness("Smoothness", Range(0, 1)) = 0.96
        _ReflectionStrength("Reflection", Range(0, 8)) = 1
        _FresnelOpacity("Edge Opacity (body only)", Range(0, 1)) = 0.1
        _FresnelPower("Fresnel Power", Range(1, 8)) = 5
        _FresnelMin("Fresnel Facing", Range(0, 1)) = 0
        _FresnelMax("Fresnel Grazing", Range(0, 1)) = 1
        _TintStrength("Tint Absorption Strength", Range(0, 16)) = 4
        _TintBody("Tint Body Color", Range(0, 3)) = 1
        _LightClamp("Direct Light Max Brightness", Range(0.5, 16)) = 3

        [Header(Reflection Source)]
        [Enum(Scene Probes, 0, Gradient Sky, 1, Custom Cubemap, 2)] _ReflectionSource("Reflection Source", Float) = 1
        _ReflectionCube("Custom Cubemap", Cube) = "" {}
        _ReflectTop("Gradient Zenith", Color) = (0.30, 0.42, 0.62, 1)
        _ReflectHorizon("Gradient Horizon", Color) = (0.55, 0.65, 0.78, 1)
        _ReflectBottom("Gradient Ground", Color) = (0.10, 0.11, 0.13, 1)
        _ReflectionMax("Reflection Max Brightness", Range(0, 8)) = 2
        _BackFaceReflection("Reflection Seen From Behind (legacy outer pane)", Range(0, 1)) = 0

        [Header(Single Double Sided Pane)]
        [Enum(Separate Panes Legacy, 0, Single Double Sided Pane, 1)] _PaneMode("Pane Mode", Float) = 0
        [Toggle] _FlipOutsideFace("Flip Outside Face (tick if the outside effects show from inside only)", Float) = 0
        _OutsideTint("Outside Tint (rgb x tint, a x opacity)", Color) = (1, 1, 1, 1)
        _InsideTint("Inside Tint (rgb x tint, a x opacity)", Color) = (1, 1, 1, 1)
        _OutsideReflection("Outside Reflection", Range(0, 4)) = 1
        _InsideReflection("Inside Reflection", Range(0, 4)) = 1

        [Header(Normal Map Optional And Weak)]
        [Toggle(_NORMALMAP)] _UseNormalMap("Use Normal Map", Float) = 0
        [NoScaleOffset] _BumpMap("Normal Map", 2D) = "bump" {}
        _BumpScale("Normal Strength", Range(0, 1)) = 0.05

        [Header(Rendering)]
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull (Inner = Back if interior normals point in, else Front; Outer = Off)", Float) = 2
        [Enum(Off, 0, On, 1)] _ZWrite("ZWrite", Float) = 0

        [Header(Effects)]
        [Enum(Surface Axis No UV Stretch, 0, Legacy Normal Frame, 1)] _ProjectMode("Effect Projection", Float) = 0
        [Toggle(_XGLASS_FX)] _FxEnabled("Enable Effect Layers", Float) = 0
        _EffectsIntensity("Effects Intensity", Range(0, 1)) = 1
        [Toggle(_SCENECOLOR)] _UseSceneColor("Blur / Refraction (needs Opaque Texture)", Float) = 0
        _EffectEmission("Effect Self-Light", Range(0, 1)) = 0.3

        [Header(Pane Edge Mask)]
        [Enum(UV Edge, 0, Vertex Color R, 1, Mask Texture, 2, Object Bounds, 3)] _EdgeMode("Edge Source", Float) = 3
        [NoScaleOffset] _EdgeMaskTex("Edge Mask (R = edge)", 2D) = "black" {}
        _BoundsCenter("Bounds Center (object space)", Vector) = (0, 0, 0, 0)
        _BoundsExtents("Bounds Half Size (object space)", Vector) = (0, 0, 0, 0)

        [Header(Flow Set By XenoarchGlassFX)]
        _GravityDirWS("Gravity Dir (world)", Vector) = (0, -1, 0, 0)
        _AirflowWS("Airflow Dir (world)", Vector) = (0, 0, -1, 0)
        _Airflow("Airflow 0-1", Range(0, 1)) = 0

        [Header(Moisture Inner Glass)]
        _Moisture("Moisture", Range(0, 1)) = 0
        _MoistureEdgeWidth("Edge Width", Range(0.05, 0.9)) = 0.3
        _MoistureFog("Fog Density", Range(0, 1)) = 0.55
        _MoistureOpacity("Fog Opacity", Range(0, 1)) = 0.6
        _MoistureDropOpacity("Droplet Opacity", Range(0, 1)) = 0.6
        [HDR] _MoistureColor("Fog Tint", Color) = (0.86, 0.93, 1, 1)
        [HDR] _MoistureDropColor("Droplet Color", Color) = (0.93, 0.965, 1, 1)
        [HDR] _MoistureTrailColor("Drip Trail Color", Color) = (0.93, 0.965, 1, 1)
        _MoistureDropVariation("Droplet Size Variation", Range(0, 1)) = 0.5
        _MoistureDropScale("Droplets Per Meter", Range(2, 60)) = 14
        _MoistureDropSize("Droplet Size", Range(0.2, 1.2)) = 0.6
        _MoistureDrip("Drips", Range(0, 1)) = 0.35
        _MoistureDripSpeed("Drip Speed", Range(0, 2)) = 0.15
        _MoistureAnim("Animated Fade", Range(0, 1)) = 0.25
        _MoistureBlur("Fog Blur (px)", Range(0, 8)) = 2.5

        [Header(Droplet Textures Real Water Shapes)]
        [NoScaleOffset] _DropAtlas("Drop Sprites 2x2 (R mask, GB slope, A height)", 2D) = "black" {}
        [NoScaleOffset] _StreakTex("Running Streak (R mask, GB slope)", 2D) = "black" {}
        [NoScaleOffset] _MicroDropTex("Micro Droplets (R mask, GB slope)", 2D) = "black" {}
        _DropTexBlend("Textured Drops (0 = procedural fallback)", Range(0, 1)) = 0
        _DropTexNormal("Textured Drop Normal Strength", Range(0, 2)) = 1
        _StreakTexTiling("Streak Texture Repeats Per Roll", Range(0.5, 8)) = 2
        _MicroDropBlend("Micro Droplets Amount", Range(0, 1)) = 0
        _MicroDropScale("Micro Droplet Tiles Per m", Range(0.2, 12)) = 1.6
        _MicroDropStrength("Micro Droplet Normal Strength", Range(0, 2)) = 0.6

        [Header(Dirt)]
        _Dirt("Dirt", Range(0, 1)) = 0
        [HDR] _DirtColor("Dirt Color", Color) = (0.2, 0.17, 0.12, 1)
        [HDR] _DirtStreakColor("Dirt Streak Color", Color) = (0.2, 0.17, 0.12, 1)
        _DirtScale("Dirt Scale (per m)", Range(0.3, 30)) = 5
        _DirtEdgeBias("Edge Bias", Range(-1, 1)) = 0.4
        _DirtStreaks("Streaks", Range(0, 1)) = 0.5
        _DirtStreakLength("Streak Length", Range(0.5, 20)) = 5
        _DirtMap("Dirt Texture (R)", 2D) = "black" {}
        _DirtMapStrength("Dirt Texture Strength", Range(0, 1)) = 0
        _DirtOpacity("Dirt Opacity", Range(0, 1)) = 0.7
        [Enum(Whole Pane, 0, Near Edges Only, 1, Away From Edges, 2)] _DirtEdgeMode("Dirt Edge Mode", Float) = 0
        _DirtEdgeWidth("Dirt Edge Width", Range(0.02, 1)) = 0.4
        _DirtEdgeSoft("Dirt Edge Softness", Range(0.01, 1)) = 0.3

        [Header(Dust)]
        _Dust("Dust Specks", Range(0, 1)) = 0
        _DustScale("Dust Density (per m)", Range(20, 200)) = 70
        _DustOpacity("Dust Opacity", Range(0, 1)) = 0.8
        [HDR] _DustColor("Dust Color", Color) = (0.92, 0.9, 0.85, 1)
        [Enum(Whole Pane, 0, Near Edges Only, 1, Away From Edges, 2)] _DustEdgeMode("Dust Edge Mode", Float) = 0
        _DustEdgeWidth("Dust Edge Width", Range(0.02, 1)) = 0.4
        _DustEdgeSoft("Dust Edge Softness", Range(0.01, 1)) = 0.3

        [Header(Rain Outer Glass)]
        _Wetness("Wetness", Range(0, 1)) = 0
        _RainScale("Drops Per Meter", Range(3, 60)) = 16
        _RainDropSize("Drop Size", Range(0.2, 1.2)) = 0.7
        _RainSpeed("Roll Speed", Range(0, 3)) = 1
        _RainStreakAirflow("Streak Length With Airflow", Range(0, 12)) = 6
        _RainRefraction("Drop Refraction (needs Scene Color)", Range(0, 1)) = 0.6
        _RainOpacity("Rain Opacity", Range(0, 1)) = 0.6
        [HDR] _RainColor("Rain Drop Color", Color) = (0.85, 0.93, 1, 1)
        [HDR] _RainTrailColor("Rain Streak Color", Color) = (0.85, 0.93, 1, 1)
        _RainSizeVariation("Drop Size Variation", Range(0, 1)) = 0.5
        [Enum(Whole Pane, 0, Near Edges Only, 1, Away From Edges, 2)] _RainEdgeMode("Rain Edge Mode", Float) = 0
        _RainEdgeWidth("Rain Edge Width", Range(0.02, 1)) = 0.4
        _RainEdgeSoft("Rain Edge Softness", Range(0.01, 1)) = 0.3

        [Header(Ice Crystals)]
        _Cold("Cold", Range(0, 1)) = 0
        _FrostScale("Crystals Per Meter", Range(3, 120)) = 16
        _FrostEdgeReach("Edge Reach", Range(0, 1)) = 0.6
        [HDR] _FrostColor("Frost Color", Color) = (0.86, 0.94, 1, 1)
        _FrostOpacity("Frost Opacity", Range(0, 1)) = 0.7
        _FrostSparkle("Sparkle", Range(0, 6)) = 1.5
        _FrostBlur("Frost Blur (px)", Range(0, 8)) = 3
        [Enum(Whole Pane, 0, Near Edges Only, 1, Away From Edges, 2)] _FrostEdgeMode("Frost Edge Mode", Float) = 0
        _FrostEdgeWidth("Frost Edge Width", Range(0.02, 1)) = 0.4
        _FrostEdgeSoft("Frost Edge Softness", Range(0.01, 1)) = 0.3

        [Header(Scratches)]
        _Scratches("Scratches", Range(0, 1)) = 0
        _ScratchScale("Scratch Density (per m)", Range(2, 80)) = 14
        _ScratchGlint("Glint Strength", Range(0, 10)) = 2.5
        _ScratchOpacity("Scratch Opacity", Range(0, 1)) = 0.5
        [HDR] _ScratchColor("Scratch Color", Color) = (0.9, 0.95, 1, 1)
        [Enum(Whole Pane, 0, Near Edges Only, 1, Away From Edges, 2)] _ScratchEdgeMode("Scratch Edge Mode", Float) = 0
        _ScratchEdgeWidth("Scratch Edge Width", Range(0.02, 1)) = 0.4
        _ScratchEdgeSoft("Scratch Edge Softness", Range(0.01, 1)) = 0.3

        [Header(Impact Crack)]
        _CrackStrength("Crack Visibility (driven per pane by XenoarchGlassFX)", Range(0, 1)) = 1
        _CrackLineWidth("Crack Line Width (m)", Range(0.002, 0.05)) = 0.01
        [HDR] _CrackShimmerColor("Heal Shimmer Color", Color) = (0.4, 0.9, 1, 1)
        _CrackShimmer("Heal Shimmer Strength", Range(0, 4)) = 1.5
        _CrackOpacity("Crack Opacity", Range(0, 1)) = 0.9
        [HDR] _CrackColor("Crack Color", Color) = (0.9, 0.95, 1, 1)

        [Header(HUD Projection)]
        _Hud("HUD Tint", Range(0, 1)) = 0
        [HDR] _HudColor("HUD Color", Color) = (0.2, 0.9, 1, 1)
        _HudRect("HUD Area (pane UV x y w h)", Vector) = (0.2, 0.15, 0.6, 0.45)
        _HudScan("Scanline Shimmer", Range(0, 1)) = 0.4
        _HudLines("Scanline Count", Range(20, 400)) = 140
        _HudOpacity("HUD Opacity", Range(0, 1)) = 0.4

        [Header(Warp And Speed Streaks)]
        _Warp("Warp / Speed Streaks", Range(0, 1)) = 0
        [HDR] _WarpColor("Streak Color", Color) = (0.45, 0.75, 1, 1)
        _WarpOpacity("Streak Opacity", Range(0, 1)) = 0.35
        _WarpGlow("Streak Glow", Range(0, 6)) = 1.5
        _WarpStreakScale("Streaks Per Meter", Range(2, 60)) = 16

        [Header(Heat)]
        _Heat("Heat Haze", Range(0, 1)) = 0
        [HDR] _HeatColor("Heat Tint", Color) = (1, 0.45, 0.15, 1)
        _HeatDistort("Heat Distortion", Range(0, 1)) = 0.35
        _HeatOpacity("Heat Opacity", Range(0, 1)) = 0.3
        [Enum(Whole Pane, 0, Near Edges Only, 1, Away From Edges, 2)] _HeatEdgeMode("Heat Edge Mode", Float) = 0
        _HeatEdgeWidth("Heat Edge Width", Range(0.02, 1)) = 0.4
        _HeatEdgeSoft("Heat Edge Softness", Range(0.01, 1)) = 0.3
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }
        LOD 300

        // Pass 0: multiplicative transmission tint (glass absorbs the colours it is not). Drawn first so only
        // what is behind the pane is tinted, never the reflections and highlights added by the lit pass below.
        Pass
        {
            Name "TintTransmit"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend DstColor Zero
            ZWrite Off
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertT
            #pragma fragment FragT
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float  _TintStrength, _TintBody, _BackFaceReflection, _Cull;
                float  _Opacity, _AbsorptionDensity, _Thickness;
                float4 _SpecColor;
                float  _Smoothness, _ReflectionStrength, _Specular, _FresnelOpacity, _FresnelPower, _FresnelMin, _FresnelMax, _LightClamp;
                float  _ReflectionSource, _ReflectionMax;
                float4 _ReflectTop, _ReflectHorizon, _ReflectBottom;
                float4 _ReflectionCube_HDR;
                float  _MoistureOpacity, _MoistureDropOpacity, _DirtOpacity, _DustOpacity, _RainOpacity;
                float  _ScratchOpacity, _CrackOpacity, _HudOpacity, _HeatOpacity;
                float  _BumpScale;
                float  _EffectsIntensity, _EffectEmission;
                float  _EdgeMode;
                float4 _BoundsCenter, _BoundsExtents;
                float4 _GravityDirWS, _AirflowWS;
                float  _Airflow;
                float  _Moisture, _MoistureEdgeWidth, _MoistureFog;
                float4 _MoistureColor;
                float  _MoistureDropScale, _MoistureDropSize, _MoistureDrip, _MoistureDripSpeed, _MoistureAnim, _MoistureBlur;
                float  _Dirt;
                float4 _DirtColor;
                float  _DirtScale, _DirtEdgeBias, _DirtStreaks, _DirtStreakLength;
                float4 _DirtMap_ST;
                float  _DirtMapStrength;
                float  _Dust, _DustScale;
                float  _Wetness, _RainScale, _RainDropSize, _RainSpeed, _RainStreakAirflow, _RainRefraction;
                float  _Cold, _FrostScale, _FrostEdgeReach;
                float4 _FrostColor;
                float  _FrostOpacity, _FrostSparkle, _FrostBlur;
                float  _Scratches, _ScratchScale, _ScratchGlint;
                float  _CrackStrength, _CrackLineWidth, _CrackShimmer;
                float  _Warp, _WarpOpacity, _WarpGlow, _WarpStreakScale;
                float4 _WarpColor;
                float4 _CrackShimmerColor;
                
                float  _Hud;
                float4 _HudColor, _HudRect;
                float  _HudScan, _HudLines;
                float  _Heat;
                float4 _HeatColor;
                float  _HeatDistort;
                float4 _MoistureDropColor, _MoistureTrailColor, _DirtStreakColor, _DustColor, _RainColor, _RainTrailColor, _ScratchColor, _CrackColor;
                float  _MoistureDropVariation, _RainSizeVariation, _ProjectMode;
                float  _DirtEdgeMode, _DirtEdgeWidth, _DirtEdgeSoft, _DustEdgeMode, _DustEdgeWidth, _DustEdgeSoft;
                float  _RainEdgeMode, _RainEdgeWidth, _RainEdgeSoft, _FrostEdgeMode, _FrostEdgeWidth, _FrostEdgeSoft;
                float  _ScratchEdgeMode, _ScratchEdgeWidth, _ScratchEdgeSoft, _HeatEdgeMode, _HeatEdgeWidth, _HeatEdgeSoft;
                float  _DropTexBlend, _DropTexNormal, _StreakTexTiling, _MicroDropBlend, _MicroDropScale, _MicroDropStrength;
                float4 _ReflProbePos, _ReflBoxCenter, _ReflBoxHalf;
                float4x4 _ReflBoxW2L;
                float  _PaneMode, _FlipOutsideFace, _InsideReflection, _OutsideReflection;
                float4 _InsideTint, _OutsideTint;
            CBUFFER_END

            struct AttributesT
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct VaryingsT
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            VaryingsT VertT(AttributesT IN)
            {
                VaryingsT OUT = (VaryingsT)0;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);
                OUT.positionWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(OUT.positionWS);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                return OUT;
            }

            half4 FragT(VaryingsT i, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                float3 V = SafeNormalize(GetWorldSpaceViewDir(i.positionWS));
                float ndv = abs(dot(SafeNormalize(i.normalWS), V));
                float path = _Thickness / max(ndv, 0.15);
                // Single double-sided pane: tint multiplier for the face being looked through (outside / inside).
                bool viewOutside = IS_FRONT_VFACE(facing, true, false);
                if (_FlipOutsideFace > 0.5) viewOutside = !viewOutside;
                float4 sideTint = _PaneMode > 0.5 ? (viewOutside ? _OutsideTint : _InsideTint) : float4(1, 1, 1, 1);
                float3 bodyRgb = saturate(_BaseColor.rgb * sideTint.rgb);
                float bodyA = saturate(_BaseColor.a * sideTint.a);
                float k = _TintStrength * bodyA * (_Opacity * 3.0 + path * 10.0);
                float3 T = exp(-(1.0 - bodyRgb) * k);
                return half4(T, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            // Premultiplied alpha: lit color already carries the reflection; background is attenuated by (1 - alpha).
            Blend One OneMinusSrcAlpha
            ZWrite [_ZWrite]
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local_fragment _XGLASS_FX
            #pragma shader_feature_local_fragment _SCENECOLOR

            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer

            // Specular workflow, premultiplied alpha (diffuse is multiplied by alpha, reflection stays full strength).
            #define _SPECULAR_SETUP 1
            #define _ALPHAPREMULTIPLY_ON 1

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #if defined(_SCENECOLOR)
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #endif

            TEXTURE2D(_BumpMap);      SAMPLER(sampler_BumpMap);
            TEXTURECUBE(_ReflectionCube); SAMPLER(sampler_ReflectionCube);
            float XG_P4(float x) { float s = x * x; return s * s; }
            TEXTURE2D(_DirtMap);      SAMPLER(sampler_DirtMap);
            TEXTURE2D(_EdgeMaskTex);  SAMPLER(sampler_EdgeMaskTex);
            TEXTURE2D(_DropAtlas);    SAMPLER(sampler_DropAtlas);
            TEXTURE2D(_StreakTex);    SAMPLER(sampler_StreakTex);
            TEXTURE2D(_MicroDropTex); SAMPLER(sampler_MicroDropTex);
            float4 _CrackA[8];   // xyz impact point (object axes, metres), w radius
            float4 _CrackB[8];   // xyz impact normal (object space), w seed
            float4 _CrackC[8];   // x growth, y heal progress, z web mix, w ray count (5-9)

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float  _TintStrength, _TintBody, _BackFaceReflection, _Cull;
                float  _Opacity, _AbsorptionDensity, _Thickness;
                float4 _SpecColor;
                float  _Smoothness, _ReflectionStrength, _Specular, _FresnelOpacity, _FresnelPower, _FresnelMin, _FresnelMax, _LightClamp;
                float  _ReflectionSource, _ReflectionMax;
                float4 _ReflectTop, _ReflectHorizon, _ReflectBottom;
                float4 _ReflectionCube_HDR;
                float  _MoistureOpacity, _MoistureDropOpacity, _DirtOpacity, _DustOpacity, _RainOpacity;
                float  _ScratchOpacity, _CrackOpacity, _HudOpacity, _HeatOpacity;
                float  _BumpScale;
                float  _EffectsIntensity, _EffectEmission;
                float  _EdgeMode;
                float4 _BoundsCenter, _BoundsExtents;
                float4 _GravityDirWS, _AirflowWS;
                float  _Airflow;
                float  _Moisture, _MoistureEdgeWidth, _MoistureFog;
                float4 _MoistureColor;
                float  _MoistureDropScale, _MoistureDropSize, _MoistureDrip, _MoistureDripSpeed, _MoistureAnim, _MoistureBlur;
                float  _Dirt;
                float4 _DirtColor;
                float  _DirtScale, _DirtEdgeBias, _DirtStreaks, _DirtStreakLength;
                float4 _DirtMap_ST;
                float  _DirtMapStrength;
                float  _Dust, _DustScale;
                float  _Wetness, _RainScale, _RainDropSize, _RainSpeed, _RainStreakAirflow, _RainRefraction;
                float  _Cold, _FrostScale, _FrostEdgeReach;
                float4 _FrostColor;
                float  _FrostOpacity, _FrostSparkle, _FrostBlur;
                float  _Scratches, _ScratchScale, _ScratchGlint;
                float  _CrackStrength, _CrackLineWidth, _CrackShimmer;
                float  _Warp, _WarpOpacity, _WarpGlow, _WarpStreakScale;
                float4 _WarpColor;
                float4 _CrackShimmerColor;
                
                float  _Hud;
                float4 _HudColor, _HudRect;
                float  _HudScan, _HudLines;
                float  _Heat;
                float4 _HeatColor;
                float  _HeatDistort;
                float4 _MoistureDropColor, _MoistureTrailColor, _DirtStreakColor, _DustColor, _RainColor, _RainTrailColor, _ScratchColor, _CrackColor;
                float  _MoistureDropVariation, _RainSizeVariation, _ProjectMode;
                float  _DirtEdgeMode, _DirtEdgeWidth, _DirtEdgeSoft, _DustEdgeMode, _DustEdgeWidth, _DustEdgeSoft;
                float  _RainEdgeMode, _RainEdgeWidth, _RainEdgeSoft, _FrostEdgeMode, _FrostEdgeWidth, _FrostEdgeSoft;
                float  _ScratchEdgeMode, _ScratchEdgeWidth, _ScratchEdgeSoft, _HeatEdgeMode, _HeatEdgeWidth, _HeatEdgeSoft;
                float  _DropTexBlend, _DropTexNormal, _StreakTexTiling, _MicroDropBlend, _MicroDropScale, _MicroDropStrength;
                float4 _ReflProbePos, _ReflBoxCenter, _ReflBoxHalf;
                float4x4 _ReflBoxW2L;
                float  _PaneMode, _FlipOutsideFace, _InsideReflection, _OutsideReflection;
                float4 _InsideTint, _OutsideTint;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
                float4 color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS   : TEXCOORD2;
                float4 tangentWS  : TEXCOORD3;
                float3 positionOS : TEXCOORD4;
                float3 normalOS   : TEXCOORD5;
                float4 color      : TEXCOORD6;
                float  fogFactor  : TEXCOORD7;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes IN)
            {
                Varyings OUT = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                VertexPositionInputs vp = GetVertexPositionInputs(IN.positionOS.xyz);
                VertexNormalInputs vn = GetVertexNormalInputs(IN.normalOS, IN.tangentOS);
                OUT.positionCS = vp.positionCS;
                OUT.positionWS = vp.positionWS;
                OUT.normalWS = vn.normalWS;
                OUT.tangentWS = float4(vn.tangentWS, IN.tangentOS.w * GetOddNegativeScale());
                OUT.positionOS = IN.positionOS.xyz;
                OUT.normalOS = IN.normalOS;
                OUT.uv = IN.uv;
                OUT.color = IN.color;
                OUT.fogFactor = ComputeFogFactor(vp.positionCS.z);
                return OUT;
            }

        #if defined(_XGLASS_FX)
            // ------------------------------------------------------------------ noise
            float XG_H21(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }
            float2 XG_H22(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.xx + p3.yz) * p3.zy);
            }
            float XG_VNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = XG_H21(i);
                float b = XG_H21(i + float2(1, 0));
                float c = XG_H21(i + float2(0, 1));
                float d = XG_H21(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }
            float XG_Fbm(float2 p)
            {
                float v = 0.0;
                float a = 0.5;
                [unroll] for (int k = 0; k < 4; k++)
                {
                    v += a * XG_VNoise(p);
                    p = p * 2.03 + 17.1;
                    a *= 0.5;
                }
                return v;
            }
            float2 XG_Rot(float2 p, float a)
            {
                float s = sin(a);
                float c = cos(a);
                return float2(c * p.x - s * p.y, s * p.x + c * p.y);
            }

            // ------------------------------------------------------------------ water
            // Static beads. p in cell units, +y = flow direction. Returns (slope.xy, mask, 0).
            float4 XG_Beads(float2 p, float time, float fill, float sizeMul, float vary)
            {
                float2 id = floor(p);
                float2 f = frac(p);
                float2 r = XG_H22(id * 1.37 + 7.1);
                float rr = XG_H21(id + 3.7);
                float life = frac(time * 0.025 * (0.5 + r.x) + rr);
                float grow = smoothstep(0.0, 0.18, life) * smoothstep(1.0, 0.8, life);
                float2 c = 0.3 + 0.4 * r;
                float vs = lerp(1.0, 0.4 + 1.5 * pow(XG_H21(id + 5.5), 2.0), vary);
                float rad = (0.09 + 0.15 * XG_H21(id + 9.3)) * sizeMul * grow * vs;
                rad = min(rad, min(min(c.x, 1.0 - c.x), min(c.y, 1.0 - c.y)));
                float present = step(XG_H21(id + 1.9), fill);
                float2 d = f - c;
                float dd = length(d);
                float m = (1.0 - smoothstep(rad * 0.8, rad, dd)) * present * step(0.005, rad);
                float4 res = float4(d / max(rad, 1e-3) * m, m, 0.0);
                [branch] if (_DropTexBlend > 0.001)
                {
                    float2 su = d / max(rad * 1.12, 1e-3) * 0.5 + 0.5;
                    float inside = step(0.0, su.x) * step(su.x, 1.0) * step(0.0, su.y) * step(su.y, 1.0);
                    float variant = floor(XG_H21(id + 12.7) * 2.0);
                    float2 auv = (clamp(su, 0.002, 0.998) + float2(variant, 0.0)) * 0.5;
                    float4 tx = SAMPLE_TEXTURE2D_LOD(_DropAtlas, sampler_DropAtlas, auv, 0);
                    float tm = tx.r * inside * present * step(0.005, rad);
                    res = lerp(res, float4((tx.gb * 2.0 - 1.0) * (_DropTexNormal * tm), tm, 0.0), _DropTexBlend);
                }
                return res;
            }

            // Rolling drop with a thin wet trail. p in cell units, +y = flow direction.
            // tall = cell height in cell widths (long cells = long rolls), stretch elongates the drop along the flow.
            // Returns (slope.xy, drop mask, trail mask).
            float4 XG_Rolling(float2 p, float time, float fill, float speedMul, float tall, float sizeMul, float stretch, float vary)
            {
                float2 q = float2(p.x, p.y / tall);
                float2 id = floor(q);
                float2 f = frac(q);
                float colR = XG_H21(float2(id.x, 11.3));
                float cellR = XG_H21(id + 4.2);
                float present = step(cellR, fill);
                float spd = (0.12 + 0.2 * colR) * speedMul;
                float ph = frac(time * spd + cellR * 7.1);
                float prog = saturate(ph + 0.05 * sin(ph * 18.0 + cellR * 30.0));
                float x = 0.5 + (colR - 0.5) * 0.4 + 0.06 * sin(prog * 14.0 + cellR * 20.0);
                float2 head = float2(x, prog);
                float2 d = (f - head) * float2(1.0, tall);
                d.y /= (1.0 + stretch);
                float rad = (0.12 + 0.05 * cellR) * sizeMul * lerp(1.0, 0.45 + 1.1 * XG_H21(id + 6.6), vary);
                float fade = smoothstep(0.0, 0.06, ph) * smoothstep(1.0, 0.9, ph);
                float dist = length(d);
                float m = (1.0 - smoothstep(rad * 0.8, rad, dist)) * present * fade;
                float behind = head.y - f.y;
                float tw = rad * 0.3 * (1.0 - 0.5 * saturate(behind));
                float tr = (1.0 - smoothstep(tw * 0.6, tw, abs(f.x - x)))
                         * smoothstep(0.0, 0.02, behind) * saturate(1.0 - behind * 1.4) * present * fade;
                float4 res = float4(d / max(rad, 1e-3) * m, m, tr);
                [branch] if (_DropTexBlend > 0.001)
                {
                    float2 su = d / max(rad * 1.12, 1e-3) * 0.5 + 0.5;
                    float inside = step(0.0, su.x) * step(su.x, 1.0) * step(0.0, su.y) * step(su.y, 1.0);
                    float variant = floor(XG_H21(id + 12.7) * 2.0);
                    float2 auv = (clamp(su, 0.002, 0.998) + float2(variant, 1.0)) * 0.5;
                    float4 tx = SAMPLE_TEXTURE2D_LOD(_DropAtlas, sampler_DropAtlas, auv, 0);
                    float tm = tx.r * inside * present * fade * step(0.005, rad);
                    float2 ts = (tx.gb * 2.0 - 1.0) * (_DropTexNormal * tm);
                    float cx = (f.x - x) / max(tw * 5.0, 1e-4) * 0.5 + 0.5;
                    float inX = step(0.0, cx) * step(cx, 1.0);
                    float4 st = SAMPLE_TEXTURE2D_LOD(_StreakTex, sampler_StreakTex, float2(clamp(cx, 0.002, 0.998), f.y * _StreakTexTiling + cellR * 5.3), 0);
                    float env = smoothstep(0.0, 0.02, behind) * saturate(1.0 - behind * 1.4) * present * fade;
                    float trm = st.r * inX * env;
                    float2 trs = float2((st.g * 2.0 - 1.0) * trm * _DropTexNormal, 0.0);
                    res = lerp(res, float4(ts + trs, tm, trm), _DropTexBlend);
                }
                return res;
            }

            void XG_AddWater(float4 b, float3 Aw, float3 Bw, inout float3 nOff, inout float mass, inout float rim, inout float trail)
            {
                nOff += (Aw * b.x + Bw * b.y) * 0.9;
                mass = max(mass, b.z);
                rim = max(rim, b.z * smoothstep(0.55, 1.0, length(b.xy)));
                trail = max(trail, b.w);
            }

            // Fine droplets from a real (CC0) droplet texture, filled in as the layer's wetness rises.
            float4 XG_Micro(float2 p, float fill, float lod)
            {
                float4 tx = SAMPLE_TEXTURE2D_LOD(_MicroDropTex, sampler_MicroDropTex, p, lod);
                float thr = 0.04 + 0.5 * (1.0 - saturate(fill));
                float m = smoothstep(thr, thr + 0.12, tx.r) * step(0.001, fill) * _MicroDropBlend;
                return float4((tx.gb * 2.0 - 1.0) * (_DropTexNormal * m * _MicroDropStrength), m, 0.0);
            }

            // ------------------------------------------------------------------ ice
            // Dendritic crystals on a voronoi grid. Returns (crystal mask, glint).
            float2 XG_Crystals(float2 p, float grow, float3 N, float3 H, float t)
            {
                float2 ip = floor(p);
                float2 fp = frac(p);
                float cry = 0.0;
                float glint = 0.0;
                [unroll] for (int y = -1; y <= 1; y++)
                {
                    [unroll] for (int x = -1; x <= 1; x++)
                    {
                        float2 g = float2(x, y);
                        float2 id = ip + g;
                        float2 o = XG_H22(id);
                        float2 r = fp - (g + o);               // from crystal centre to pixel
                        float rr = length(r);
                        float size = (0.5 + 0.4 * XG_H21(id + 2.2)) * grow;
                        float k = saturate(1.0 - rr / max(size, 1e-3));
                        float a = atan2(r.y, r.x) + XG_H21(id + 5.1) * 6.2831853;
                        float arms = pow(abs(cos(a * 3.0)), 14.0);
                        float twigs = pow(abs(cos(a * 6.0 + rr * 18.0)), 22.0);
                        float c = (arms * k + twigs * k * k * k * 1.2) * step(0.01, size);
                        cry = max(cry, c);
                        float fid = XG_H21(id + 8.8);
                        float3 fn = normalize(N + float3(XG_H21(id + 1.1) - 0.5, XG_H21(id + 2.7) - 0.5, XG_H21(id + 4.4) - 0.5) * 1.4);
                        float tw = 0.55 + 0.45 * sin(t * 1.7 + fid * 40.0);
                        glint = max(glint, c * pow(saturate(dot(H, fn)), 48.0) * tw * step(0.55, fid));
                    }
                }
                return float2(saturate(cry), glint);
            }

            // ------------------------------------------------------------------ scratches / crack
            // Returns (line mask, anisotropic glint).
            float2 XG_Scratch(float2 p, float3 AsW, float3 BsW, float3 H)
            {
                float ln = 0.0;
                float gl = 0.0;
                [unroll] for (int l = 0; l < 2; l++)
                {
                    float rot = 0.6 + l * 1.9;
                    float2 pp = XG_Rot(p + l * 17.3, rot);
                    float2 id = floor(pp);
                    float2 f = frac(pp);
                    float2 h = XG_H22(id + l * 3.1);
                    float h3 = XG_H21(id + 9.7);
                    float ang = h.x * 3.14159265;
                    float2 dir = float2(cos(ang), sin(ang));
                    float2 v = f - (0.25 + 0.5 * h.yx);
                    float along = dot(v, dir);
                    float across = dot(v, float2(-dir.y, dir.x));
                    float m = smoothstep(0.012, 0.0, abs(across)) * smoothstep(0.32, 0.2, abs(along)) * step(h3, 0.45);
                    float2 dp = XG_Rot(dir, -rot);
                    float3 dW = normalize(AsW * dp.x + BsW * dp.y);
                    float dh = dot(dW, H);
                    gl = max(gl, m * pow(saturate(1.0 - dh * dh), 36.0));
                    ln = max(ln, m);
                }
                return float2(ln, gl);
            }

            // One procedural impact crack (radial arms + spider-web rings), laid out on the glass surface around the impact point,
            // independent of any UV. Returns (coverage, heal glow, 0).
            float3 XG_ImpactCrack(float3 pM, float pix, float4 a, float4 b, float4 c)
            {
                float3 n = normalize(b.xyz);
                float3 d = pM - a.xyz;
                float3 tp = d - n * dot(d, n);
                float r = length(tp);
                float R = max(a.w, 1e-3);
                float u = r / R;
                float growth = saturate(c.x);
                float h = saturate(c.y);
                float seed = b.w;
                float3 refv = abs(n.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0);
                float3 tA = normalize(cross(refv, n));
                float3 tB = cross(n, tA);
                // per-hit spin so two cracks never sit on the same rays
                float rot = frac(seed * 17.13) * 6.2831853;
                float ang = atan2(dot(tp, tB), dot(tp, tA)) + rot;
                // 5-9 jagged rays (c.w holds the count)
                float arms = clamp(floor(c.w + 0.5), 5.0, 9.0);

                float aj = ang / 6.2831853 * arms;
                float armId = floor(aj);
                float f = frac(aj) - 0.5;
                float jag = (XG_VNoise(float2(ang * 3.2 + seed * 40.0, u * 11.0)) - 0.5);
                float jag2 = (XG_VNoise(float2(u * 16.0, armId + seed * 11.0)) - 0.5);
                // wider near the pit, tapering and slightly irregular toward the tips
                float w = max(_CrackLineWidth * (1.25 - 0.75 * u) * (1.0 + jag2 * 0.7), pix * 0.9);
                float lat = abs(f) * (6.2831853 * r / arms) + jag * 0.04 * R;
                float armLen = lerp(0.58, 1.0, XG_H21(float2(armId, seed * 13.7)));
                float reach = smoothstep(armLen * growth * 0.9, armLen * growth + 1e-3, u);
                float radial = smoothstep(w, w * 0.18, lat) * (1.0 - reach);

                // bright impact pit at the star centre
                float pitR = R * lerp(0.05, 0.11, frac(seed * 5.9));
                float pit = 1.0 - smoothstep(0.0, pitR + pix, r);
                float pitRim = smoothstep(pitR * 0.55, pitR, r) * (1.0 - smoothstep(pitR, pitR * 1.7 + pix, r));
                float chip = (pit * 1.0 + pitRim * 0.4) * smoothstep(0.0, 0.22, growth);

                // optional faint, broken concentric rings
                float rings = 2.0 + floor(frac(seed * 3.3) * 2.0);
                float ringU = u * rings + (XG_VNoise(float2(ang * arms, seed * 5.0)) - 0.5) * 0.22;
                float ringId = floor(ringU);
                float ringLat = abs(frac(ringU) - 0.5) * (R / rings);
                float wr = max(_CrackLineWidth * 0.4 * (1.0 - 0.4 * u), pix * 0.7);
                float seg = step(0.3, XG_H21(float2(ringId + seed * 17.0, armId)));
                float ringOn = step((ringId + 0.5) / rings, growth * 0.9) * step(0.0, ringId);
                float web = smoothstep(wr, wr * 0.2, ringLat) * seg * ringOn * c.z * 0.45;

                float lines = max(radial, web) * step(u, 1.02);
                float cov = saturate(lines + chip);

                // self-heal: retreats from the tips toward the pit; a glowing band travels with the front
                float front = 1.15 * (1.0 - h);
                float remain = (1.0 - smoothstep(front - 0.1, front + 0.02, u)) * (1.0 - smoothstep(0.88, 1.0, h));
                float t = (u - front) / 0.07;
                float band = exp(-t * t) * step(0.001, h);
                float glow = (band + 0.3 * sin(h * 3.14159265) * remain) * cov;
                glow += pit * (0.55 + 0.45 * (1.0 - h)) * growth * remain;
                return float3(cov * remain, glow, 0.0);
            }

            // ------------------------------------------------------------------ pane helpers
            void XG_Frame(float3 dirOS, float3 nOS, float3 fallbackB, out float3 A, out float3 B)
            {
                float3 d = dirOS - nOS * dot(dirOS, nOS);
                float l = length(d);
                B = l > 0.05 ? d / l : fallbackB;
                A = normalize(cross(B, nOS));
            }

            // World direction projected onto the actual surface (object space): drops follow this, never a screen axis.
            float3 XG_SurfDir(float3 dirWS, float3 nOS)
            {
                float3 d = TransformWorldToObjectDir(dirWS);
                return d - nOS * dot(d, nOS);
            }

            // 0 = pane centre, 1 = pane edge. paneUV = 0..1 across the pane.
            float XG_Edge(Varyings i, out float2 paneUV)
            {
                paneUV = i.uv;
                float e = 0.0;
                if (_EdgeMode < 0.5)
                {
                    float d = min(min(i.uv.x, 1.0 - i.uv.x), min(i.uv.y, 1.0 - i.uv.y)) * 2.0;
                    e = 1.0 - saturate(d);
                }
                else if (_EdgeMode < 1.5)
                {
                    e = saturate(i.color.r);
                }
                else if (_EdgeMode < 2.5)
                {
                    e = saturate(SAMPLE_TEXTURE2D_LOD(_EdgeMaskTex, sampler_EdgeMaskTex, i.uv, 0).r);
                }
                else
                {
                    float3 ext = max(_BoundsExtents.xyz, 1e-4);
                    float3 n = (i.positionOS - _BoundsCenter.xyz) / ext;
                    bool tx = ext.x <= ext.y && ext.x <= ext.z;
                    bool ty = !tx && ext.y <= ext.z;
                    float2 nn = tx ? n.yz : (ty ? n.xz : n.xy);
                    paneUV = saturate(nn * 0.5 + 0.5);
                    e = (max(_BoundsExtents.x, max(_BoundsExtents.y, _BoundsExtents.z)) > 1e-3)
                        ? saturate(max(abs(nn.x), abs(nn.y))) : 0.0;
                }
                return e;
            }

            struct FxOut
            {
                float3 nOff;       // world-space normal perturbation
                float  alphaAdd;
                float3 tint;       // accumulated tint colour (weighted)
                float  tintW;
                float  smoothMul;
                float  wetSmooth;  // weight pushing smoothness toward water
                float3 emission;
                float  sceneW;
                float  blur;
                float2 refr;
            };


            // One effect layer: coverage * its own opacity is added on top of the base glass alpha, tints the pane
            // and self-lights a little so the layer stays readable in a dark cabin.
            // Per-layer edge confinement: mode 0 whole pane, 1 near the edges only, 2 away from the edges.
            float XG_EdgeMask(float e, float mode, float width, float soft)
            {
                float lo = 1.0 - width;
                float band = smoothstep(lo - soft * 0.5, lo + soft * 0.5 + 1e-4, e);
                return mode < 0.5 ? 1.0 : (mode < 1.5 ? band : 1.0 - band);
            }

            void XG_Layer(inout FxOut fx, float cov, float opacity, float3 col, float lit)
            {
                float a = saturate(cov) * opacity;
                fx.alphaAdd += a;
                fx.tint += col * a;
                fx.tintW += a;
                fx.emission += col * (a * lit * _EffectEmission);
            }

        #endif

            // Direct lighting split so body (diffuse, already * alpha) and specular stay separate.
            // Specular is never multiplied by body opacity.
            void XG_Direct(BRDFData brdf, Light light, float3 N, float3 V, float specK, inout float3 diffL, inout float3 specL)
            {
                float ndl = saturate(dot(N, light.direction));
                float3 radiance = light.color * (light.distanceAttenuation * light.shadowAttenuation * ndl);
                diffL += radiance * brdf.diffuse;
                specL += radiance * DirectBRDFSpecular(brdf, N, light.direction, V) * brdf.specular * specK;
            }

            // Box projection for the live cabin cubemap: the probe sits at _ReflProbePos, the cabin box is an oriented box
            // (_ReflBoxW2L rotates world into box space, _ReflBoxHalf = half size in metres).
            float3 XG_BoxProject(float3 posWS, float3 dirWS)
            {
                float3 pL = mul((float3x3)_ReflBoxW2L, posWS - _ReflBoxCenter.xyz);
                float3 dL = mul((float3x3)_ReflBoxW2L, dirWS);
                float3 hs = max(_ReflBoxHalf.xyz, 0.01);
                pL = clamp(pL, -hs * 0.97, hs * 0.97);
                dL = float3(abs(dL.x) < 1e-4 ? 1e-4 : dL.x, abs(dL.y) < 1e-4 ? 1e-4 : dL.y, abs(dL.z) < 1e-4 ? 1e-4 : dL.z);
                float3 t1 = (hs - pL) / dL;
                float3 t2 = (-hs - pL) / dL;
                float3 tf = max(t1, t2);
                float dist = max(min(min(tf.x, tf.y), tf.z), 0.0);
                float3 hitL = pL + dL * dist;
                float3 hitW = mul(transpose((float3x3)_ReflBoxW2L), hitL);
                return hitW + _ReflBoxCenter.xyz - _ReflProbePos.xyz;
            }

            half4 Frag(Varyings i, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float3 Nraw = normalize(i.normalWS);
                float3 V = GetWorldSpaceNormalizeViewDir(i.positionWS);
                float flip = dot(Nraw, V) < 0.0 ? -1.0 : 1.0;
                float3 N = Nraw * flip;

                // Single double-sided pane (Pane Mode 1, Cull Off): which face is the viewer looking at?
                // SV_IsFrontFace is the winding side; Flip Outside Face swaps it when the mesh winding points inward.
                const bool singlePane = _PaneMode > 0.5;
                bool viewOutside = IS_FRONT_VFACE(facing, true, false);
                if (_FlipOutsideFace > 0.5) viewOutside = !viewOutside;
                const float4 sideTint = singlePane ? (viewOutside ? _OutsideTint : _InsideTint) : float4(1, 1, 1, 1);
                const float sideRefl = singlePane ? (viewOutside ? _OutsideReflection : _InsideReflection) : 1.0;

            #if defined(_NORMALMAP)
                {
                    half3 nTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, i.uv), _BumpScale);
                    float3 T = i.tangentWS.xyz;
                    bool hasT = dot(T, T) > 1e-4;
                    float3 ref0 = abs(Nraw.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0);
                    T = hasT ? normalize(T) : normalize(cross(ref0, Nraw));
                    float sgn = (hasT && abs(i.tangentWS.w) > 0.5) ? i.tangentWS.w : 1.0;
                    float3 B = sgn * cross(Nraw, T);
                    N = normalize(nTS.x * T + nTS.y * B + nTS.z * Nraw) * flip;
                }
            #endif

                float ndv = saturate(dot(N, V));
                float absorb = 1.0 - exp(-_AbsorptionDensity * _Thickness / max(ndv, 0.15));
                float baseA = saturate(_BaseColor.a * sideTint.a);
                float alpha = saturate(_Opacity * baseA + min(absorb, 0.3) * baseA + XG_P4(1.0 - ndv) * _FresnelOpacity * baseA);
                alpha = min(alpha, 0.95);
                float bodyA = alpha;
                float3 albedo = saturate(_BaseColor.rgb * sideTint.rgb);
                float smoothness = _Smoothness;
                float3 emission = albedo * (saturate(bodyA * 3.0) * baseA * _TintBody);

            #if defined(_SCENECOLOR) && defined(_XGLASS_FX)
                float sceneW = 0.0;
                float sceneBlur = 0.0;
                float2 sceneRefr = 0.0;
                float3 sceneTint = 1.0;
            #endif

            #if defined(_XGLASS_FX)
                {
                    const float I = _EffectsIntensity;
                    const float t = _Time.y;
                    Light mainLight = GetMainLight();
                    float3 lightCol = mainLight.color * mainLight.distanceAttenuation;
                    float3 H = SafeNormalize(mainLight.direction + V);

                    float2 paneUV;
                    float e = XG_Edge(i, paneUV);

                    float3 objScale = float3(length(unity_ObjectToWorld._m00_m10_m20),
                                             length(unity_ObjectToWorld._m01_m11_m21),
                                             length(unity_ObjectToWorld._m02_m12_m22));
                    float3 pM = i.positionOS * objScale;
                    float3 nOS = normalize(i.normalOS);
                    float3 pN = nOS;
                    if (_ProjectMode < 0.5)
                    {
                        float3 aN = abs(nOS);
                        pN = (aN.x >= aN.y && aN.x >= aN.z) ? float3(nOS.x < 0.0 ? -1.0 : 1.0, 0, 0)
                           : ((aN.y >= aN.z) ? float3(0, nOS.y < 0.0 ? -1.0 : 1.0, 0) : float3(0, 0, nOS.z < 0.0 ? -1.0 : 1.0));
                    }
                    float3 ref1 = abs(pN.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0);
                    float3 As = normalize(cross(ref1, pN));
                    float3 Bs = cross(pN, As);
                    float2 pcS = float2(dot(pM, As), dot(pM, Bs));
                    float pix = length(fwidth(pM));
                    float microLod = max(0.0, log2(max(max(length(ddx(pcS)), length(ddy(pcS))), 1e-6) * _MicroDropScale * 1024.0));
                    float3 AsW = TransformObjectToWorldDir(As);
                    float3 BsW = TransformObjectToWorldDir(Bs);

                    // gravity frame (cabin down) and rain frame (gravity blended toward the airflow)
                    float3 gravWS = SafeNormalize(_GravityDirWS.xyz);
                    float3 airWS = SafeNormalize(_AirflowWS.xyz);
                    float air = saturate((_Airflow - 0.03) / 0.97);   // below ~3 % airflow the flow is exactly gravity
                    float3 Ag, Bg;
                    XG_Frame(XG_SurfDir(gravWS, nOS), pN, Bs, Ag, Bg);
                    float2 qg = float2(dot(pM, Ag), dot(pM, Bg));
                    float3 AgW = TransformObjectToWorldDir(Ag);
                    float3 BgW = TransformObjectToWorldDir(Bg);

                    FxOut fx = (FxOut)0;
                    fx.smoothMul = 1.0;

                    // ---------------- moisture / condensation (inner glass)
                    // Condensation lives on the cabin side: seen from the inside only when the pane is a single double-sided one.
                    float M = _Moisture * I * step(0.001, _MoistureOpacity + _MoistureDropOpacity) * ((singlePane && viewOutside) ? 0.0 : 1.0);
                    if (M > 0.001)
                    {
                        float edgeN = e + (XG_Fbm(pcS * 3.1) - 0.5) * 0.25;
                        float edgeM = smoothstep(1.0 - _MoistureEdgeWidth, 1.0, edgeN) * M;
                        float breath = 1.0 + _MoistureAnim * 0.3 * sin(t * 0.3 + XG_Fbm(pcS * 1.7) * 6.2832);
                        float fine = XG_Fbm(pcS * 9.0 + float2(0.0, t * 0.004));
                        float fog = saturate(edgeM * breath * (0.5 + fine)) * _MoistureFog;
                        float3 nW = 0; float mass = 0; float rim = 0; float trail = 0;
                        XG_AddWater(XG_Beads(qg * _MoistureDropScale, t, edgeM * 0.9, _MoistureDropSize, _MoistureDropVariation), AgW, BgW, nW, mass, rim, trail);
                        XG_AddWater(XG_Beads(qg * _MoistureDropScale * 2.3 + 4.7, t * 1.3, edgeM * 1.2, _MoistureDropSize * 0.7, _MoistureDropVariation), AgW, BgW, nW, mass, rim, trail);
                        XG_AddWater(XG_Rolling(qg * _MoistureDropScale * 0.55, t, edgeM * _MoistureDrip, _MoistureDripSpeed, 2.5, _MoistureDropSize, 0.0, _MoistureDropVariation), AgW, BgW, nW, mass, rim, trail);
                        [branch] if (_MicroDropBlend > 0.001)
                            XG_AddWater(XG_Micro(pcS * _MicroDropScale, edgeM, microLod), AgW, BgW, nW, mass, rim, trail);
                        fog *= 1.0 - saturate(trail * 0.9 + mass * 0.7);
                        fx.nOff += nW * 0.35;
                        XG_Layer(fx, fog, _MoistureOpacity, _MoistureColor.rgb, 1.0);
                        XG_Layer(fx, rim * 0.9 + mass * 0.7, _MoistureDropOpacity, _MoistureDropColor.rgb, 1.0);
                        XG_Layer(fx, trail * 0.4, _MoistureDropOpacity, _MoistureTrailColor.rgb, 1.0);
                        fx.smoothMul *= 1.0 - fog * 0.85;
                        fx.wetSmooth = max(fx.wetSmooth, saturate(mass + trail * 0.5));
                        float3 vOff = mul((float3x3)UNITY_MATRIX_V, nW);
                    #if defined(_SCENECOLOR)
                        float moistureScene = saturate(max(fog * 0.9, mass));
                        if (moistureScene > sceneW) sceneTint = lerp(_MoistureColor.rgb, _MoistureDropColor.rgb, saturate(mass));
                        sceneW = max(sceneW, moistureScene);
                        sceneBlur = max(sceneBlur, fog * _MoistureBlur);
                        sceneRefr += -vOff.xy * 0.04 * mass;
                    #endif
                    }

                    // ---------------- dirt + dust
                    float D = _Dirt * I * XG_EdgeMask(e, _DirtEdgeMode, _DirtEdgeWidth, _DirtEdgeSoft);
                    if (D > 0.001)
                    {
                        float blobs = XG_Fbm(pcS * _DirtScale + 3.1);
                        float streakN = XG_Fbm(float2(qg.x * _DirtScale * 3.0, qg.y * _DirtScale / max(_DirtStreakLength, 0.1)) + 9.2);
                        float dirt = lerp(blobs, blobs * (0.4 + 1.2 * streakN), _DirtStreaks);
                        dirt = smoothstep(0.32, 0.85, dirt + _DirtEdgeBias * e * e);
                        if (_DirtMapStrength > 0.001)
                        {
                            float2 duv = i.uv * _DirtMap_ST.xy + _DirtMap_ST.zw;
                            dirt = saturate(dirt + SAMPLE_TEXTURE2D_LOD(_DirtMap, sampler_DirtMap, duv, 0).r * _DirtMapStrength);
                        }
                        dirt *= D;
                        XG_Layer(fx, dirt, _DirtOpacity * _DirtColor.a, lerp(_DirtColor.rgb, _DirtStreakColor.rgb, saturate(_DirtStreaks * streakN)), 0.3);
                        fx.smoothMul *= 1.0 - dirt * 0.8;
                    }
                    float DU = _Dust * I * XG_EdgeMask(e, _DustEdgeMode, _DustEdgeWidth, _DustEdgeSoft);
                    if (DU > 0.001)
                    {
                        float2 dp = pcS * _DustScale;
                        float2 did = floor(dp);
                        float2 dr = XG_H22(did + 31.7);
                        float present = step(XG_H21(did + 2.2), DU * 0.5);
                        float spot = (1.0 - smoothstep(0.05, 0.14 + 0.1 * dr.x, length(frac(dp) - (0.25 + 0.5 * dr)))) * present;
                        float scat = 0.15 + pow(saturate(dot(mainLight.direction, -V)), 4.0) * 2.0;
                        XG_Layer(fx, spot, _DustOpacity, _DustColor.rgb, 0.5);
                        fx.emission += lightCol * _DustColor.rgb * spot * scat * 0.6;
                        fx.smoothMul *= 1.0 - spot * 0.5;
                    }

                    // ---------------- rain (outer glass)
                    float W = _Wetness * I * step(0.001, _RainOpacity) * XG_EdgeMask(e, _RainEdgeMode, _RainEdgeWidth, _RainEdgeSoft);
                    if (W > 0.001)
                    {
                        float3 flowWS = SafeNormalize(lerp(gravWS, airWS, air));
                        float3 Aq, Bq;
                        XG_Frame(XG_SurfDir(flowWS, nOS), pN, Bs, Aq, Bq);
                        float2 qf = float2(dot(pM, Aq), dot(pM, Bq));
                        float3 AqW = TransformObjectToWorldDir(Aq);
                        float3 BqW = TransformObjectToWorldDir(Bq);
                        float tall = 1.5 + air * _RainStreakAirflow;
                        float spd = _RainSpeed * (1.0 + air * 6.0);
                        float beadFill = W * (1.0 - air * 0.75);
                        float3 nW = 0; float mass = 0; float rim = 0; float trail = 0;
                        XG_AddWater(XG_Beads(qf * _RainScale, t, beadFill * 0.85, _RainDropSize, _RainSizeVariation), AqW, BqW, nW, mass, rim, trail);
                        XG_AddWater(XG_Beads(qf * _RainScale * 3.1 + 11.3, t * 0.7, beadFill * 1.1, _RainDropSize * 0.5, _RainSizeVariation), AqW, BqW, nW, mass, rim, trail);
                        XG_AddWater(XG_Rolling(qf * _RainScale * 0.8, t, W * (0.45 + air * 0.5), spd, tall, _RainDropSize, air * 2.5, _RainSizeVariation), AqW, BqW, nW, mass, rim, trail);
                        XG_AddWater(XG_Rolling(qf * _RainScale * 1.35 + 5.7, t, W * (0.35 + air * 0.5), spd * 1.3, tall * 0.8, _RainDropSize * 0.8, air * 2.5, _RainSizeVariation), AqW, BqW, nW, mass, rim, trail);
                        [branch] if (_MicroDropBlend > 0.001)
                            XG_AddWater(XG_Micro(pcS * _MicroDropScale, beadFill * 0.8, microLod), AqW, BqW, nW, mass, rim, trail);
                        fx.nOff += nW * 0.45;
                        XG_Layer(fx, rim * 0.9 + mass * 0.7 + W * 0.05, _RainOpacity, _RainColor.rgb, 0.8);
                        XG_Layer(fx, trail * 0.4, _RainOpacity, _RainTrailColor.rgb, 0.8);
                        fx.wetSmooth = max(fx.wetSmooth, saturate(mass + trail * 0.6 + W * 0.3));
                    #if defined(_SCENECOLOR)
                        float3 vOff = mul((float3x3)UNITY_MATRIX_V, nW);
                        float rainScene = saturate(mass);
                        if (rainScene > sceneW) sceneTint = lerp(_RainColor.rgb, _RainTrailColor.rgb, saturate(trail));
                        sceneW = max(sceneW, rainScene);
                        sceneRefr += -vOff.xy * 0.05 * _RainRefraction * mass;
                    #endif
                    }

                    // ---------------- ice crystals / frost
                    float C = _Cold * I;
                    if (C > 0.001)
                    {
                        float gn = XG_Fbm(pcS * 4.0 + 2.0);
                        float s = e + (gn - 0.5) * 0.5;
                        float front0 = 1.15 - C * (0.4 + _FrostEdgeReach * 1.2);
                        float cover = smoothstep(front0, front0 + 0.15, s) * smoothstep(0.0, 0.08, C) * XG_EdgeMask(e, _FrostEdgeMode, _FrostEdgeWidth, _FrostEdgeSoft);
                        float haze = cover * (0.35 + 0.65 * XG_Fbm(pcS * 40.0));
                        float2 cg = XG_Crystals(pcS * _FrostScale, saturate(C * 1.4), N, H, t);
                        float cry = cg.x * smoothstep(0.0, 0.5, cover);
                        float frost = saturate(haze * 0.6 + cry);
                        XG_Layer(fx, frost, _FrostOpacity, _FrostColor.rgb, 1.0);
                        fx.smoothMul *= 1.0 - haze * 0.7;
                        fx.emission += lightCol * _FrostColor.rgb * cg.y * cover * _FrostSparkle;
                        float3 fN = (AsW * (XG_Fbm(pcS * 55.0) - 0.5) + BsW * (XG_Fbm(pcS * 55.0 + 9.0) - 0.5)) * haze * 0.6;
                        fx.nOff += fN;
                    #if defined(_SCENECOLOR)
                        float frostScene = saturate(haze * 0.85);
                        if (frostScene > sceneW) sceneTint = _FrostColor.rgb;
                        sceneW = max(sceneW, frostScene);
                        sceneBlur = max(sceneBlur, haze * _FrostBlur);
                    #endif
                    }

                    // ---------------- scratches (anisotropic glint)
                    float SC = _Scratches * I * XG_EdgeMask(e, _ScratchEdgeMode, _ScratchEdgeWidth, _ScratchEdgeSoft);
                    if (SC > 0.001)
                    {
                        float2 sg = XG_Scratch(pcS * _ScratchScale, AsW, BsW, H);
                        XG_Layer(fx, sg.x * SC, _ScratchOpacity, _ScratchColor.rgb, 0.6);
                        fx.emission += lightCol * _ScratchColor.rgb * sg.y * _ScratchGlint * SC;
                    }

                    // ---------------- impact cracks: up to 4 at once, procedural, self-healing (driven by XenoarchGlassFX)
                    [unroll] for (int ci = 0; ci < 8; ci++)
                    {
                        float4 cc = _CrackC[ci];
                        [branch] if (cc.x > 0.001)
                        {
                            float3 ck = XG_ImpactCrack(pM, pix, _CrackA[ci], _CrackB[ci], cc);
                            float vis = _CrackStrength * I;
                            XG_Layer(fx, ck.x * vis, _CrackOpacity, _CrackColor.rgb, 0.8);
                            fx.emission += lightCol * _CrackColor.rgb * ck.x * (0.1 * vis);
                            fx.emission += _CrackShimmerColor.rgb * (ck.y * _CrackShimmer * vis);
                        }
                    }

                    // ---------------- HUD projection tint
                    float HU = _Hud * I;
                    if (HU > 0.001)
                    {
                        float2 hr = (paneUV - _HudRect.xy) / max(_HudRect.zw, 1e-3);
                        float box = smoothstep(0.0, 0.08, hr.x) * smoothstep(1.0, 0.92, hr.x) * smoothstep(0.0, 0.08, hr.y) * smoothstep(1.0, 0.92, hr.y);
                        float scan = 0.5 + 0.5 * sin(paneUV.y * _HudLines - t * 2.0);
                        float shimmer = 0.6 + 0.4 * XG_VNoise(float2(paneUV.y * 18.0, t * 2.5));
                        float level = box * HU * (0.35 + _HudScan * scan * shimmer);
                        fx.emission += _HudColor.rgb * level * 0.12;
                        XG_Layer(fx, box * HU, _HudOpacity, _HudColor.rgb, 0.5);
                    }

                    // ---------------- heat haze / thermal tint
                    float HE = _Heat * I * XG_EdgeMask(e, _HeatEdgeMode, _HeatEdgeWidth, _HeatEdgeSoft);
                    if (HE > 0.001)
                    {
                        float hm = HE * (0.3 + 0.7 * e) * (0.6 + 0.4 * XG_Fbm(pcS * 5.0 + float2(0.0, -t * 0.6)));
                        fx.emission += _HeatColor.rgb * hm * 0.15;
                        XG_Layer(fx, hm, _HeatOpacity, _HeatColor.rgb, 0.5);
                    #if defined(_SCENECOLOR)
                        float2 hq = float2(XG_Fbm(pcS * 9.0 + t * 0.5), XG_Fbm(pcS * 9.0 - t * 0.43 + 7.0)) - 0.5;
                        float heatScene = saturate(hm * 1.2);
                        if (heatScene > sceneW) sceneTint = _HeatColor.rgb;
                        sceneW = max(sceneW, heatScene);
                        sceneRefr += hq * _HeatDistort * 0.03 * hm;
                    #endif
                    }

                    // ---------------- warp / speed / plasma streaks
                    float WA = _Warp * I;
                    if (WA > 0.001)
                    {
                        float3 Aw, Bw;
                        XG_Frame(XG_SurfDir(airWS, nOS), pN, Bs, Aw, Bw);
                        float2 wq = float2(dot(pM, Aw), dot(pM, Bw));
                        float wsp = 3.0 + 14.0 * WA;
                        float n1 = XG_VNoise(float2(wq.x * _WarpStreakScale, wq.y * 0.6 - t * wsp));
                        float n2 = XG_VNoise(float2(wq.x * _WarpStreakScale * 2.3 + 7.0, wq.y * 0.35 - t * wsp * 1.7));
                        float streak = smoothstep(0.62, 0.95, n1 * 0.6 + n2 * 0.5);
                        float ew = lerp(0.35, 1.0, e);
                        float wl = streak * WA * ew;
                        XG_Layer(fx, wl * 0.5, _WarpOpacity, _WarpColor.rgb, 1.0);
                        fx.emission += _WarpColor.rgb * (wl * _WarpGlow + WA * ew * 0.04);
                    #if defined(_SCENECOLOR)
                        float warpScene = saturate(WA * ew * 0.6);
                        if (warpScene > sceneW) sceneTint = _WarpColor.rgb;
                        sceneW = max(sceneW, warpScene);
                        sceneRefr += float2(sin(wq.y * 5.0 - t * wsp), cos(wq.y * 4.0 - t * wsp * 0.8)) * (0.012 * WA * ew);
                    #endif
                    }

                    // ---------------- combine
                    alpha = saturate(alpha + fx.alphaAdd);
                    float tw = saturate(fx.tintW);
                    float3 tintCol = fx.tint / max(fx.tintW, 1e-3);
                    albedo = lerp(albedo, tintCol, tw);
                    smoothness = lerp(smoothness * fx.smoothMul, 0.99, saturate(fx.wetSmooth));
                    emission += fx.emission;
                    float3 nOffT = fx.nOff - N * dot(fx.nOff, N);
                    N = normalize(N + nOffT);
                }
            #endif

                float3 specColor = _SpecColor.rgb;
                // Double sided outer pane (Cull Off) seen from the cabin: show its effects only, no reflection of the cabin.
                // Single pane (Pane Mode 1) shows reflections on both faces, scaled by Inside / Outside Reflection instead.
                float behindK = (!singlePane && (_Cull < 0.5) && (flip < 0.0)) ? _BackFaceReflection : 1.0;
                float specK = _Specular * behindK;
                float reflK = _ReflectionStrength * behindK * sideRefl;

                InputData inputData = (InputData)0;
                inputData.positionWS = i.positionWS;
                inputData.normalWS = N;
                inputData.viewDirectionWS = V;
                inputData.shadowCoord = float4(0, 0, 0, 0);
                inputData.fogCoord = i.fogFactor;
                inputData.vertexLighting = half3(0, 0, 0);
                inputData.bakedGI = SampleSHPixel(half3(0, 0, 0), N);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                inputData.shadowMask = half4(1, 1, 1, 1);

                // Own lighting: diffuse is premultiplied by body alpha; specular / environment are not.
                half alphaB = alpha;
                BRDFData brdf;
                InitializeBRDFData(albedo, 0.0, specColor, saturate(smoothness), alphaB, brdf);

                float3 directDiff = 0, directSpec = 0;
                XG_Direct(brdf, GetMainLight(), N, V, specK, directDiff, directSpec);
            #if defined(_ADDITIONAL_LIGHTS)
                uint pixelLightCount = GetAdditionalLightsCount();
                #if USE_CLUSTER_LIGHT_LOOP
                [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
                {
                    CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
                    Light dl = GetAdditionalLight(lightIndex, i.positionWS);
                    XG_Direct(brdf, dl, N, V, specK, directDiff, directSpec);
                }
                #endif
                LIGHT_LOOP_BEGIN(pixelLightCount)
                    Light al = GetAdditionalLight(lightIndex, i.positionWS);
                    XG_Direct(brdf, al, N, V, specK, directDiff, directSpec);
                LIGHT_LOOP_END
            #endif
                {
                    float3 dirSum = directDiff + directSpec;
                    float3 dirClamped = min(dirSum, _LightClamp.xxx);
                    float3 dirScale = dirSum > 1e-5 ? dirClamped / max(dirSum, 1e-5) : 1;
                    directDiff *= dirScale;
                    directSpec *= dirScale;
                }

                float3 rv = reflect(-V, N);
                float3 env;
                [branch] if (_ReflectionSource < 0.5)
                {
                    env = GlossyEnvironmentReflection(half3(rv), i.positionWS, brdf.perceptualRoughness, 1.0h, inputData.normalizedScreenSpaceUV);
                }
                else if (_ReflectionSource < 1.5)
                {
                    float up = rv.y;
                    float3 sky = up > 0.0 ? lerp(_ReflectHorizon.rgb, _ReflectTop.rgb, saturate(sqrt(up)))
                                          : lerp(_ReflectHorizon.rgb, _ReflectBottom.rgb, saturate(-up * 3.0));
                    env = lerp(sky, _ReflectHorizon.rgb, brdf.perceptualRoughness * 0.5);
                }
                else
                {
                    float3 rvc = rv;
                    [branch] if (_ReflProbePos.w > 0.5) rvc = XG_BoxProject(i.positionWS, rv);
                    half4 ec = SAMPLE_TEXTURECUBE_LOD(_ReflectionCube, sampler_ReflectionCube, rvc, PerceptualRoughnessToMipmapLevel(brdf.perceptualRoughness));
                    env = DecodeHDREnvironment(ec, _ReflectionCube_HDR);
                }
                env = min(env, _ReflectionMax.xxx);
                // Schlick Fresnel: F0 is Specular Color, grazing is tinted F90. Power / Facing / Grazing are controllable.
                // Environment and specular are added unattenuated (not multiplied by Base Opacity). Blend is
                // One OneMinusSrcAlpha, so nearly-zero body alpha still shows clear reflections, stronger at the edges.
                float specLum = max(specColor.r, max(specColor.g, specColor.b));
                float3 specHue = specLum > 1e-5 ? specColor / specLum : 0;
                float presence = saturate(specLum / 0.04);
                float3 F90 = specHue * presence * saturate(smoothness + specLum);
                half fresSchlick = pow(1.0h - saturate(dot(N, V)), _FresnelPower);
                half fresT = lerp(_FresnelMin, _FresnelMax, fresSchlick);
                float surfaceReduction = 1.0 / (brdf.roughness2 + 1.0);
                float3 F = lerp(specColor, F90, fresT);
                float3 envBRDF = surfaceReduction * F;
                float3 indirectDiff = inputData.bakedGI * brdf.diffuse;
                float3 indirectSpec = env * envBRDF * reflK;

                half4 color = half4(directDiff + indirectDiff + emission + directSpec + indirectSpec, alpha);

            #if defined(_SCENECOLOR) && defined(_XGLASS_FX)
                if (sceneW > 0.01)
                {
                    float2 suv = inputData.normalizedScreenSpaceUV + sceneRefr;
                    float2 texel = _CameraOpaqueTexture_TexelSize.xy;
                    float ign = frac(52.9829189 * frac(dot(i.positionCS.xy, float2(0.06711056, 0.00583715))));
                    float3 sc = 0;
                    float spread = sceneBlur * 3.0;
                    [unroll] for (int k = 0; k < 8; k++)
                    {
                        float ang = (k + ign) * 2.3999632;
                        float rad = sqrt((k + 0.5) / 8.0) * spread;
                        float2 uvk = suv + float2(cos(ang), sin(ang)) * rad * texel;
                        uvk = ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(uvk), _CameraOpaqueTexture_TexelSize.xy);
                        sc += SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, uvk, 0).rgb;
                    }
                    sc *= 0.125;
                    float w = saturate(sceneW);
                    color.rgb += (1.0 - color.a) * w * sc * lerp(1.0, sceneTint, 0.65);
                    color.a = color.a + w * (1.0 - color.a);
                }
            #endif

                // premultiplied output: the fog colour only covers what the glass itself covers
                half fogI = ComputeFogIntensity(i.fogFactor);
                color.rgb = color.rgb * fogI + unity_FogColor.rgb * ((1.0h - fogI) * color.a);
                return color;
            }
            ENDHLSL
        }
    }
    FallBack Off
}
