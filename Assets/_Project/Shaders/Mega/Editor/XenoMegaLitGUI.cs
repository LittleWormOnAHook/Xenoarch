using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Xenoarch.Shaders.Editor
{
    /// <summary>
    /// Inspector for "Xenoarch/Mega Lit" and "Xenoarch/Mega Lit Tessellated". Feature foldouts drive
    /// shader_feature_local keywords (only enabled features cost anything), render states and pass toggles.
    /// </summary>
    public class XenoMegaLitGUI : ShaderGUI
    {
        public const string LitShader = "Xenoarch/Mega Lit";
        public const string TessShader = "Xenoarch/Mega Lit Tessellated";

        static readonly string[] SurfaceNames = { "Opaque", "Transparent" };
        static readonly string[] BlendNames = { "Alpha", "Premultiply", "Additive", "Multiply" };
        static readonly string[] CullNames = { "Off (two sided)", "Front", "Back" };
        static readonly string[] WorkflowNames = { "Specular", "Metallic" };
        static readonly string[] UVModeNames = { "UV", "Triplanar (world)", "Stochastic (anti-tiling)" };
        static readonly string[] ParallaxNames = { "Off", "Parallax offset", "Parallax occlusion (POM)" };
        static readonly string[] ModelNames = { "Standard", "Clear coat", "Anisotropic", "Iridescent (thin film)", "Subsurface / translucent" };

        MaterialEditor _editor;
        MaterialProperty[] _props;

        MaterialProperty P(string name) => FindProperty(name, _props, false);

        void Prop(string name, string label = null)
        {
            var p = P(name);
            if (p != null) _editor.ShaderProperty(p, label ?? p.displayName);
        }

        void Tex(string tex, string label, string extra = null)
        {
            var t = P(tex);
            if (t == null) return;
            var e = extra != null ? P(extra) : null;
            _editor.TexturePropertySingleLine(new GUIContent(label), t, e);
        }

        static bool Foldout(string key, string title, bool defaultOpen = false)
        {
            string k = "XenoMegaGUI." + key;
            bool open = EditorPrefs.GetBool(k, defaultOpen);
            bool now = EditorGUILayout.BeginFoldoutHeaderGroup(open, title);
            if (now != open) EditorPrefs.SetBool(k, now);
            EditorGUILayout.EndFoldoutHeaderGroup();
            return now;
        }

        bool FeatureFoldout(string key, string title, string toggleProp)
        {
            var t = P(toggleProp);
            bool on = t != null && t.floatValue > 0.5f;
            EditorGUILayout.BeginHorizontal();
            bool open = Foldout(key, title + (on ? "  (on)" : ""));
            EditorGUI.BeginChangeCheck();
            bool newOn = EditorGUILayout.ToggleLeft("Enabled", on, GUILayout.Width(80));
            if (EditorGUI.EndChangeCheck() && t != null) t.floatValue = newOn ? 1 : 0;
            EditorGUILayout.EndHorizontal();
            return open && newOn;
        }

        void Popup(string prop, string label, string[] names)
        {
            var p = P(prop);
            if (p == null) return;
            EditorGUI.showMixedValue = p.hasMixedValue;
            EditorGUI.BeginChangeCheck();
            int v = EditorGUILayout.Popup(label, (int)p.floatValue, names);
            if (EditorGUI.EndChangeCheck()) { _editor.RegisterPropertyChangeUndo(label); p.floatValue = v; }
            EditorGUI.showMixedValue = false;
        }

        void Toggle(string prop, string label)
        {
            var p = P(prop);
            if (p == null) return;
            EditorGUI.BeginChangeCheck();
            bool v = EditorGUILayout.Toggle(label, p.floatValue > 0.5f);
            if (EditorGUI.EndChangeCheck()) p.floatValue = v ? 1 : 0;
        }

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            _editor = materialEditor;
            _props = properties;
            var mat = (Material)materialEditor.target;

            EditorGUI.BeginChangeCheck();

            if (Foldout("presets", "Presets"))
            {
                EditorGUILayout.HelpBox("Presets only change feature toggles and a few values; textures stay.", MessageType.None);
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Foliage")) ApplyPreset(materialEditor, "foliage");
                if (GUILayout.Button("Rock / terrain")) ApplyPreset(materialEditor, "rock");
                if (GUILayout.Button("Worn hull metal")) ApplyPreset(materialEditor, "metal");
                if (GUILayout.Button("Clear all")) ApplyPreset(materialEditor, "clear");
                EditorGUILayout.EndHorizontal();
            }

            if (Foldout("surface", "Surface Options", true))
            {
                Popup("_WorkflowMode", "Workflow", WorkflowNames);
                Popup("_Surface", "Surface Type", SurfaceNames);
                if (P("_Surface").floatValue > 0.5f) Popup("_Blend", "Blend Mode", BlendNames);
                Popup("_Cull", "Render Face", CullNames);
                Toggle("_AlphaClip", "Alpha Clipping");
                if (P("_AlphaClip").floatValue > 0.5f) Prop("_Cutoff");
                Toggle("_CastShadows", "Cast Shadows");
                Toggle("_ReceiveShadows", "Receive Shadows");
                Prop("_DoubleSidedNormalMode", "Back-face Normals (0 none, 1 flip)");
            }

            if (Foldout("inputs", "Surface Inputs", true))
            {
                Tex("_BaseMap", "Base Map", "_BaseColor");
                bool spec = P("_WorkflowMode").floatValue < 0.5f;
                if (spec) Tex("_SpecGlossMap", "Specular (RGB) Smooth (A)", "_SpecColor");
                else Prop("_Metallic");
                Prop("_Smoothness");
                Tex("_MaskMap", spec ? "Mask Map (G AO, B detail mask)" : "Mask Map (R metal G AO B mask A smooth)");
                Prop("_OcclusionStrength");
                Tex("_BumpMap", "Normal Map", "_BumpScale");
                Tex("_EmissionMap", "Emission", "_EmissionColor");
                Prop("_VertexColorTint");
                Prop("_UVScroll");
                materialEditor.TextureScaleOffsetProperty(P("_BaseMap"));
            }

            if (Foldout("mapping", "Mapping"))
            {
                Popup("_UVMode", "Mapping Mode", UVModeNames);
                int m = (int)P("_UVMode").floatValue;
                if (m == 1) { Prop("_TriplanarScale"); Prop("_TriplanarSharpness"); }
                if (m == 2) Prop("_StochasticContrast");
                Popup("_ParallaxMode", "Parallax", ParallaxNames);
                if (P("_ParallaxMode").floatValue > 0.5f || mat.shader.name == TessShader)
                {
                    Tex("_ParallaxMap", "Height Map (G)");
                    Prop("_Parallax");
                    if (P("_ParallaxMode").floatValue > 1.5f) Prop("_POMSteps");
                    if (m == 1) EditorGUILayout.HelpBox("Parallax is skipped in triplanar mode.", MessageType.Info);
                }
            }

            if (FeatureFoldout("detail", "Detail Layer", "_DetailEnabled"))
            {
                Tex("_DetailMap", "Detail Albedo x2");
                Tex("_DetailNormalMap", "Detail Normal");
                Tex("_DetailMaskMap", "Detail Mask Map (MODS, 0.5 neutral)");
                materialEditor.TextureScaleOffsetProperty(P("_DetailMap"));
                Prop("_DetailAlbedoScale"); Prop("_DetailNormalScale");
                Prop("_DetailMetalStrength"); Prop("_DetailSmoothStrength"); Prop("_DetailAOStrength");
            }

            if (FeatureFoldout("wear", "Wear & Grime", "_WearEnabled"))
            {
                Tex("_WearMap", "Wear Map (R edges G cavity B scratches)");
                materialEditor.TextureScaleOffsetProperty(P("_WearMap"));
                Prop("_WearLevel"); Prop("_EdgeWear"); Prop("_Grime"); Prop("_GrimeStreaks"); Prop("_ScratchStrength");
                Prop("_WearColor"); Prop("_GrimeColor");
            }

            if (Foldout("model", "Material Model"))
            {
                Popup("_MaterialModel", "Model", ModelNames);
                switch ((int)P("_MaterialModel").floatValue)
                {
                    case 1: Prop("_ClearCoatMask"); Prop("_ClearCoatSmoothness"); break;
                    case 2: Prop("_Anisotropy"); Prop("_AnisotropyRotation"); break;
                    case 3: Prop("_IridescenceStrength"); Prop("_IridescenceThickness"); Prop("_IridescenceShift"); break;
                    case 4:
                        Prop("_SSSColor"); Tex("_ThicknessMap", "Thickness (R, black = thin)");
                        Prop("_SSSStrength"); Prop("_SSSDistortion"); Prop("_SSSPower"); Prop("_SSSAmbient"); Prop("_SSSShadowSoftness");
                        break;
                }
            }

            if (FeatureFoldout("wind", "Foliage Wind", "_WindEnabled"))
            {
                Prop("_WindDirection"); Prop("_WindStrength"); Prop("_WindSpeed"); Prop("_WindFrequency"); Prop("_WindFlutter");
                Prop("_WindHeightScale"); Prop("_WindVertexMask"); Prop("_InteractionStrength");
                EditorGUILayout.HelpBox("Global wind / interactor come from XenoMegaShaderGlobals (optional). Motion vectors pass is enabled automatically.", MessageType.None);
            }

            if (FeatureFoldout("coverage", "Coverage (snow / dust / sand / moss)", "_CoverageEnabled"))
            {
                Tex("_CoverageMap", "Coverage Albedo", "_CoverageColor");
                Prop("_CoverageDirection"); Prop("_CoverageAmount"); Prop("_CoverageSharpness"); Prop("_CoverageSmoothness");
                Prop("_CoverageNormalBlend"); Prop("_CoverageNoiseScale"); Prop("_CoverageVertexMask");
            }

            if (FeatureFoldout("wet", "Wetness & Rain", "_WetnessEnabled"))
            {
                Prop("_Wetness"); Prop("_WetDarkening"); Prop("_PuddleAmount"); Prop("_RainRipples"); Prop("_RippleScale"); Prop("_RippleSpeed");
            }

            if (FeatureFoldout("dissolve", "Dissolve", "_DissolveEnabled"))
            {
                Tex("_DissolveNoise", "Noise");
                materialEditor.TextureScaleOffsetProperty(P("_DissolveNoise"));
                Prop("_Dissolve"); Prop("_DissolveEdgeWidth"); Prop("_DissolveEdgeColor"); Prop("_DissolveWorldScale");
            }

            if (FeatureFoldout("rim", "Fresnel Rim", "_RimEnabled"))
            {
                Prop("_RimColor"); Prop("_RimPower");
            }

            if (Foldout("tess", "Tessellation"))
            {
                bool isTess = mat.shader.name == TessShader;
                EditorGUILayout.HelpBox(isTess
                    ? "Tessellated shader in use (falls back to Mega Lit on GPUs without tessellation). Displacement uses the Height Map (G)."
                    : "Switch to the tessellated variant for close-up displacement (rocks, regolith, hull rivets). Costs extra GPU time; use on hero surfaces.", MessageType.Info);
                if (GUILayout.Button(isTess ? "Switch to Mega Lit (no tessellation)" : "Switch to Mega Lit Tessellated"))
                {
                    foreach (var t in materialEditor.targets)
                    {
                        var m = (Material)t;
                        Undo.RecordObject(m, "Switch tessellation");
                        m.shader = Shader.Find(isTess ? LitShader : TessShader);
                        SetupMaterial(m);
                    }
                    GUIUtility.ExitGUI();
                }
                if (isTess)
                {
                    Tex("_ParallaxMap", "Height Map (G)");
                    Prop("_TessFactor"); Prop("_TessMinDistance"); Prop("_TessMaxDistance"); Prop("_TessPhong");
                    Prop("_DisplacementStrength"); Prop("_DisplacementMid");
                }
            }

            if (Foldout("advanced", "Advanced"))
            {
                Toggle("_SpecularHighlights", "Specular Highlights");
                Toggle("_EnvironmentReflections", "Environment Reflections");
                Prop("_QueueOffset", "Sorting Priority");
                materialEditor.EnableInstancingField();
                materialEditor.DoubleSidedGIField();
                materialEditor.LightmapEmissionProperty();
            }

            if (EditorGUI.EndChangeCheck())
                foreach (var t in materialEditor.targets) SetupMaterial((Material)t);
        }

        void ApplyPreset(MaterialEditor editor, string preset)
        {
            foreach (var t in editor.targets)
            {
                var m = (Material)t;
                Undo.RecordObject(m, "Mega preset");
                void F(string n, float v) { if (m.HasProperty(n)) m.SetFloat(n, v); }
                switch (preset)
                {
                    case "foliage":
                        F("_AlphaClip", 1); F("_Cull", 0); F("_DoubleSidedNormalMode", 1); F("_MaterialModel", 4); F("_WindEnabled", 1); F("_Smoothness", 0.3f);
                        break;
                    case "rock":
                        F("_UVMode", 1); F("_CoverageEnabled", 1); F("_Metallic", 0); F("_Smoothness", 0.25f);
                        break;
                    case "metal":
                        F("_DetailEnabled", 1); F("_WearEnabled", 1); F("_WearLevel", 1); F("_Metallic", 1);
                        break;
                    case "clear":
                        foreach (var n in new[] { "_DetailEnabled", "_WearEnabled", "_CoverageEnabled", "_WetnessEnabled", "_DissolveEnabled", "_RimEnabled", "_WindEnabled", "_UVMode", "_ParallaxMode", "_MaterialModel" }) F(n, 0);
                        break;
                }
                SetupMaterial(m);
                EditorUtility.SetDirty(m);
            }
        }

        public override void ValidateMaterial(Material material) => SetupMaterial(material);

        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            // Note: URP Lit's separate _MetallicGlossMap / _OcclusionMap are not carried over - Mega uses a packed _MaskMap.
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            SetupMaterial(material);
        }

        static void Kw(Material m, string kw, bool on)
        {
            if (on) m.EnableKeyword(kw); else m.DisableKeyword(kw);
        }

        static float F(Material m, string n, float def = 0) => m.HasProperty(n) ? m.GetFloat(n) : def;
        static bool Has(Material m, string tex) => m.HasProperty(tex) && m.GetTexture(tex) != null;

        /// <summary>Derives keywords, blend state, queue and pass toggles from the material's properties.</summary>
        public static void SetupMaterial(Material m)
        {
            if (m == null) return;
            SetupSurface(m, F(m, "_Surface") > 0.5f, (int)F(m, "_Blend"), F(m, "_AlphaClip") > 0.5f, F(m, "_QueueOffset"));
            m.SetShaderPassEnabled("ShadowCaster", F(m, "_CastShadows", 1) > 0.5f);

            bool spec = F(m, "_WorkflowMode", 1) < 0.5f;
            Kw(m, "_SPECULAR_SETUP", spec);
            Kw(m, "_SPECGLOSSMAP", spec && Has(m, "_SpecGlossMap"));
            Kw(m, "_MASKMAP", Has(m, "_MaskMap"));
            Kw(m, "_NORMALMAP", Has(m, "_BumpMap"));
            Kw(m, "_RECEIVE_SHADOWS_OFF", F(m, "_ReceiveShadows", 1) < 0.5f);
            Kw(m, "_SPECULARHIGHLIGHTS_OFF", F(m, "_SpecularHighlights", 1) < 0.5f);
            Kw(m, "_ENVIRONMENTREFLECTIONS_OFF", F(m, "_EnvironmentReflections", 1) < 0.5f);

            if (m.HasProperty("_EmissionColor"))
            {
                Color e = m.GetColor("_EmissionColor");
                bool emissive = e.maxColorComponent > 0.0001f;
                Kw(m, "_EMISSION", emissive);
                m.globalIlluminationFlags = emissive
                    ? (m.globalIlluminationFlags & ~MaterialGlobalIlluminationFlags.EmissiveIsBlack)
                    : (m.globalIlluminationFlags | MaterialGlobalIlluminationFlags.EmissiveIsBlack);
            }

            int uv = (int)F(m, "_UVMode");
            Kw(m, "_XM_TRIPLANAR", uv == 1);
            Kw(m, "_XM_STOCHASTIC", uv == 2);
            int px = Has(m, "_ParallaxMap") ? (int)F(m, "_ParallaxMode") : 0;
            Kw(m, "_XM_PARALLAX", px == 1);
            Kw(m, "_XM_POM", px == 2);
            Kw(m, "_XM_DETAIL", F(m, "_DetailEnabled") > 0.5f);
            Kw(m, "_XM_WEAR", F(m, "_WearEnabled") > 0.5f);
            Kw(m, "_XM_COVERAGE", F(m, "_CoverageEnabled") > 0.5f);
            Kw(m, "_XM_WETNESS", F(m, "_WetnessEnabled") > 0.5f);
            Kw(m, "_XM_DISSOLVE", F(m, "_DissolveEnabled") > 0.5f);
            Kw(m, "_XM_RIM", F(m, "_RimEnabled") > 0.5f);
            int model = (int)F(m, "_MaterialModel");
            Kw(m, "_XM_CLEARCOAT", model == 1);
            Kw(m, "_XM_ANISO", model == 2);
            Kw(m, "_XM_IRIDESCENCE", model == 3);
            Kw(m, "_XM_SSS", model == 4);
            bool wind = F(m, "_WindEnabled") > 0.5f;
            Kw(m, "_XM_WIND", wind);
            // Vertex animation needs per-object motion vectors (same rule URP uses for SpeedTree wind).
            m.SetShaderPassEnabled("MotionVectors", wind);
        }

        /// <summary>Shared surface/blend setup (also used by the Unlit GUI).</summary>
        public static void SetupSurface(Material m, bool transparent, int blend, bool alphaClip, float queueOffset)
        {
            Kw(m, "_SURFACE_TYPE_TRANSPARENT", transparent);
            Kw(m, "_ALPHATEST_ON", alphaClip);
            Kw(m, "_ALPHAPREMULTIPLY_ON", transparent && blend == 1);
            BlendMode src = BlendMode.One, dst = BlendMode.Zero, srcA = BlendMode.One, dstA = BlendMode.Zero;
            if (transparent)
            {
                switch (blend)
                {
                    case 0: src = BlendMode.SrcAlpha; dst = BlendMode.OneMinusSrcAlpha; dstA = BlendMode.OneMinusSrcAlpha; break;
                    case 1: src = BlendMode.One; dst = BlendMode.OneMinusSrcAlpha; dstA = BlendMode.OneMinusSrcAlpha; break;
                    case 2: src = BlendMode.SrcAlpha; dst = BlendMode.One; srcA = BlendMode.Zero; dstA = BlendMode.One; break;
                    case 3: src = BlendMode.DstColor; dst = BlendMode.Zero; srcA = BlendMode.Zero; dstA = BlendMode.One; break;
                }
            }
            void S(string n, float v) { if (m.HasProperty(n)) m.SetFloat(n, v); }
            S("_SrcBlend", (float)src); S("_DstBlend", (float)dst); S("_SrcBlendAlpha", (float)srcA); S("_DstBlendAlpha", (float)dstA);
            S("_ZWrite", transparent ? 0 : 1);
            S("_AlphaToMask", 0);
            m.SetOverrideTag("RenderType", transparent ? "Transparent" : (alphaClip ? "TransparentCutout" : "Opaque"));
            int queue = transparent ? (int)RenderQueue.Transparent : (alphaClip ? (int)RenderQueue.AlphaTest : (int)RenderQueue.Geometry);
            m.renderQueue = queue + (int)queueOffset;
            m.SetShaderPassEnabled("DepthOnly", !transparent);
            m.SetShaderPassEnabled("DepthNormalsOnly", !transparent);
        }
    }
}
