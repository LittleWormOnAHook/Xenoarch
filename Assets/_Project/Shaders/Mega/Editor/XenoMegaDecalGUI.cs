using UnityEditor;
using UnityEngine;

namespace Xenoarch.Shaders.Editor
{
    /// <summary>Inspector for "Xenoarch/Mega Decal" (URP Decal Projector).</summary>
    public class XenoMegaDecalGUI : ShaderGUI
    {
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

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.LabelField("Affects", EditorStyles.boldLabel);
            Toggle("_AffectAlbedo", "Base Color");
            Toggle("_AffectNormal", "Normal");
            Toggle("_AffectMAOS", "Metal / AO / Smoothness (needs DBuffer, Surface Data = Albedo Normal MAOS)");
            Toggle("_AffectEmission", "Emission");

            EditorGUILayout.Space();
            editor.TexturePropertySingleLine(new GUIContent("Base Map"), P("_BaseMap"), P("_BaseColor"));
            editor.TextureScaleOffsetProperty(P("_BaseMap"));
            Prop("_DecalOpacity");
            if (P("_AffectNormal").floatValue > 0.5f)
            {
                editor.TexturePropertySingleLine(new GUIContent("Normal Map"), P("_BumpMap"), P("_NormalStrength"));
                Prop("_NormalBlend");
            }
            if (P("_AffectMAOS").floatValue > 0.5f)
            {
                editor.TexturePropertySingleLine(new GUIContent("Mask Map (R metal G AO A smooth)"), P("_MaskMap"));
                Prop("_Metallic"); Prop("_Smoothness"); Prop("_OcclusionStrength"); Prop("_MAOSOpacity");
            }
            if (P("_AffectEmission").floatValue > 0.5f)
                editor.TexturePropertySingleLine(new GUIContent("Emission"), P("_EmissionMap"), P("_EmissionColor"));
            EditorGUILayout.Space();
            Prop("_EdgeFade"); Prop("_WearBreakup"); Prop("_WearBreakupScale");
            Prop("_DrawOrder");
            editor.EnableInstancingField();

            if (EditorGUI.EndChangeCheck())
                foreach (var t in editor.targets) SetupMaterial((Material)t);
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
            m.SetFloat("_DecalColorMask0", albedo ? 15 : 0);   // RGBA
            m.SetFloat("_DecalColorMask1", normal ? 15 : 0);
            m.SetFloat("_DecalColorMask2", maos ? 15 : 0);
            m.SetShaderPassEnabled("DecalProjectorForwardEmissive", emission);
            m.SetShaderPassEnabled("DBufferProjector", albedo || normal || maos);
            m.SetShaderPassEnabled("DecalScreenSpaceProjector", albedo || normal || maos);
            m.enableInstancing = true;
            if (m.HasProperty("_DrawOrder")) m.renderQueue = 2000 + (int)m.GetFloat("_DrawOrder");
        }
    }
}
