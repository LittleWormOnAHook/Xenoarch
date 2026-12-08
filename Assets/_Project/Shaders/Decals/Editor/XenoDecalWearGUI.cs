using UnityEditor;
using UnityEngine;

namespace Xenoarch.Shaders.Editor
{
    /// <summary>Inspector for "Xenoarch/Decals/Wear" (URP Decal Projector): per-channel affect toggles, sections, presets.</summary>
    public class XenoDecalWearGUI : ShaderGUI
    {
        public const string ShaderName = "Xenoarch/Decals/Wear";
        static bool _fColor = true, _fNormal = true, _fMaos = true, _fEmission = true, _fHeat, _fReveal, _fProj = true;

        public override void OnGUI(MaterialEditor editor, MaterialProperty[] props)
        {
            MaterialProperty P(string n) => FindProperty(n, props, false);
            void Prop(string n) { var p = P(n); if (p != null) editor.ShaderProperty(p, p.displayName); }
            void Toggle(string n, string label)
            {
                var p = P(n); if (p == null) return;
                EditorGUI.BeginChangeCheck();
                bool v = EditorGUILayout.Toggle(label, p.floatValue > 0.5f);
                if (EditorGUI.EndChangeCheck()) p.floatValue = v ? 1 : 0;
            }
            bool Fold(ref bool state, string title) { state = EditorGUILayout.BeginFoldoutHeaderGroup(state, title); return state; }

            EditorGUI.BeginChangeCheck();

            EditorGUILayout.LabelField("Affects (per channel)", EditorStyles.boldLabel);
            Toggle("_AffectAlbedo", "Base Color");
            Toggle("_AffectNormal", "Normal");
            Toggle("_AffectMAOS", "Metal / AO / Smoothness (DBuffer Surface Data = Albedo Normal MAOS)");
            Toggle("_AffectEmission", "Emission");
            Toggle("_ChannelMaskOn", "Use packed Channel Mask (R colour, G normal, B MAOS)");
            if (P("_ChannelMaskOn").floatValue > 0.5f)
                editor.TexturePropertySingleLine(new GUIContent("Channel Mask"), P("_ChannelMask"));

            if (Fold(ref _fColor, "Colour"))
            {
                editor.TexturePropertySingleLine(new GUIContent("Albedo (RGB) + Mask (A)"), P("_BaseMap"), P("_BaseColor"));
                editor.TextureScaleOffsetProperty(P("_BaseMap"));
                Prop("_TintStrength"); Prop("_TintReplace"); Prop("_ColorBoost");
                Prop("_Opacity"); Prop("_AlphaContrast"); Prop("_AlphaBias");
            }
            EditorGUILayout.EndFoldoutHeaderGroup();

            if (P("_AffectNormal").floatValue > 0.5f && Fold(ref _fNormal, "Normal"))
            {
                editor.TexturePropertySingleLine(new GUIContent("Normal Map"), P("_BumpMap"), P("_NormalStrength"));
                Prop("_NormalBlend");
            }
            if (P("_AffectNormal").floatValue > 0.5f) EditorGUILayout.EndFoldoutHeaderGroup();

            if (P("_AffectMAOS").floatValue > 0.5f && Fold(ref _fMaos, "Metal / AO / Smoothness"))
            {
                editor.TexturePropertySingleLine(new GUIContent("Mask Map (R metal G AO A smooth)"), P("_MaskMap"));
                Prop("_Metallic"); Prop("_Smoothness"); Prop("_OcclusionStrength"); Prop("_MAOSOpacity");
            }
            if (P("_AffectMAOS").floatValue > 0.5f) EditorGUILayout.EndFoldoutHeaderGroup();

            if (P("_AffectEmission").floatValue > 0.5f && Fold(ref _fEmission, "Emission"))
            {
                Prop("_EmissionSource");
                editor.TexturePropertySingleLine(new GUIContent("Emission Mask / Color"), P("_EmissionMap"), P("_EmissionColor"));
                Prop("_EmissionIntensity");
                Prop("_EmissionAnim");
                if (P("_EmissionAnim").floatValue > 0.5f)
                {
                    Prop("_AnimSpeed"); Prop("_AnimDepth"); Prop("_AnimPhase"); Prop("_AnimDesync");
                    if (P("_EmissionAnim").floatValue > 3.5f) { Prop("_AnimChaseCount"); Prop("_AnimChaseAxis"); }
                }
            }
            if (P("_AffectEmission").floatValue > 0.5f) EditorGUILayout.EndFoldoutHeaderGroup();

            if (Fold(ref _fHeat, "Heat Tint (blued titanium)"))
            {
                Prop("_HeatAmount"); Prop("_HeatLevel"); Prop("_HeatAngle"); Prop("_HeatSharpness"); Prop("_HeatNoise"); Prop("_HeatGlow");
            }
            EditorGUILayout.EndFoldoutHeaderGroup();

            if (Fold(ref _fReveal, "Damage Reveal"))
            {
                Prop("_Reveal"); Prop("_RevealNoiseScale"); Prop("_RevealSoftness"); Prop("_RevealEdgeColor"); Prop("_RevealEdgeWidth"); Prop("_Seed");
            }
            EditorGUILayout.EndFoldoutHeaderGroup();

            if (Fold(ref _fProj, "Projection"))
            {
                Prop("_AngleFadeOn");
                if (P("_AngleFadeOn").floatValue > 0.5f) { Prop("_AngleFadeStart"); Prop("_AngleFadeEnd"); }
                Prop("_EdgeFade"); Prop("_UVRotate"); Prop("_DrawOrder");
                editor.EnableInstancingField();
            }
            EditorGUILayout.EndFoldoutHeaderGroup();

            if (EditorGUI.EndChangeCheck())
                foreach (var t in editor.targets) SetupMaterial((Material)t);

            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Reset to defaults"))
                    foreach (var t in editor.targets) ResetToDefaults((Material)t);
                if (GUILayout.Button("EXTREME preset"))
                    foreach (var t in editor.targets) ApplyExtreme((Material)t);
            }
            EditorGUILayout.HelpBox("EXTREME pushes tint, normal, emission, heat, reveal and angle fade to their limits so you can see what breaks. Textures are kept.", MessageType.None);
        }

        public override void ValidateMaterial(Material material) => SetupMaterial(material);

        static float F(Material m, string n, float def = 0) => m.HasProperty(n) ? m.GetFloat(n) : def;
        static void Kw(Material m, string kw, bool on) { if (on) m.EnableKeyword(kw); else m.DisableKeyword(kw); }

        public static void SetupMaterial(Material m)
        {
            if (m == null) return;
            bool albedo = F(m, "_AffectAlbedo", 1) > 0.5f, normal = F(m, "_AffectNormal", 1) > 0.5f;
            bool maos = F(m, "_AffectMAOS") > 0.5f, emission = F(m, "_AffectEmission") > 0.5f;
            Kw(m, "_MATERIAL_AFFECTS_NORMAL", normal);
            Kw(m, "_MATERIAL_AFFECTS_EMISSION", emission);
            Kw(m, "_DECALWEAR_ANGLEFADE", F(m, "_AngleFadeOn") > 0.5f);
            Kw(m, "_DECALWEAR_CHANNELMASK", F(m, "_ChannelMaskOn") > 0.5f);
            m.SetFloat("_DecalColorMask0", albedo ? 15 : 0);   // RGBA
            m.SetFloat("_DecalColorMask1", normal ? 15 : 0);
            m.SetFloat("_DecalColorMask2", maos ? 15 : 0);
            m.SetShaderPassEnabled("DecalProjectorForwardEmissive", emission);
            m.SetShaderPassEnabled("DBufferProjector", albedo || normal || maos);
            m.SetShaderPassEnabled("DecalScreenSpaceProjector", albedo || normal || maos);
            m.enableInstancing = true;
            if (m.HasProperty("_DrawOrder")) m.renderQueue = 2000 + (int)m.GetFloat("_DrawOrder");
        }

        static readonly string[] TexProps = { "_BaseMap", "_BumpMap", "_MaskMap", "_ChannelMask", "_EmissionMap" };

        public static void ResetToDefaults(Material m)
        {
            Undo.RecordObject(m, "Reset Decal Wear");
            var keep = new Texture[TexProps.Length];
            for (int i = 0; i < TexProps.Length; i++) keep[i] = m.HasProperty(TexProps[i]) ? m.GetTexture(TexProps[i]) : null;
            var tmp = new Material(m.shader);
            m.CopyPropertiesFromMaterial(tmp);
            Object.DestroyImmediate(tmp);
            for (int i = 0; i < TexProps.Length; i++) if (m.HasProperty(TexProps[i])) m.SetTexture(TexProps[i], keep[i]);
            SetupMaterial(m);
            EditorUtility.SetDirty(m);
        }

        /// <summary>Every tunable pushed hard; keeps textures and the affect toggles.</summary>
        public static void ApplyExtreme(Material m)
        {
            Undo.RecordObject(m, "Decal Wear EXTREME");
            void S(string n, float v) { if (m.HasProperty(n)) m.SetFloat(n, v); }
            void C(string n, Color c) { if (m.HasProperty(n)) m.SetColor(n, c); }
            S("_TintStrength", 1); S("_TintReplace", 1); S("_ColorBoost", 3f);
            C("_BaseColor", new Color(1f, 0.15f, 0.05f, 1f));
            S("_Opacity", 1.6f); S("_AlphaContrast", 4f);
            S("_NormalStrength", 6f); S("_NormalBlend", 1f);
            S("_Metallic", 1f); S("_Smoothness", 1f); S("_MAOSOpacity", 1f);
            S("_AffectEmission", 1f); S("_AffectMAOS", 1f);
            C("_EmissionColor", new Color(1f, 0.35f, 0.05f, 1f)); S("_EmissionIntensity", 40f);
            S("_EmissionAnim", 1f); S("_AnimSpeed", 6f); S("_AnimDepth", 1f);
            S("_HeatAmount", 1f); S("_HeatLevel", 1.8f); S("_HeatNoise", 0.8f); S("_HeatGlow", 40f);
            S("_Reveal", 0.55f); S("_RevealSoftness", 0.2f); S("_RevealEdgeWidth", 0.15f);
            C("_RevealEdgeColor", new Color(6f, 1.6f, 0.2f, 1f));
            S("_AngleFadeOn", 1f); S("_AngleFadeStart", 20f); S("_AngleFadeEnd", 60f);
            SetupMaterial(m);
            EditorUtility.SetDirty(m);
        }
    }
}
