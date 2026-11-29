using UnityEditor;
using UnityEngine;

namespace Xenoarch.Shaders.Editor
{
    /// <summary>Inspector for "Xenoarch/Mega Unlit".</summary>
    public class XenoMegaUnlitGUI : ShaderGUI
    {
        static readonly string[] SurfaceNames = { "Opaque", "Transparent" };
        static readonly string[] BlendNames = { "Alpha", "Premultiply", "Additive", "Multiply" };
        static readonly string[] CullNames = { "Off (two sided)", "Front", "Back" };

        public override void OnGUI(MaterialEditor editor, MaterialProperty[] props)
        {
            MaterialProperty P(string n) => FindProperty(n, props, false);
            void Prop(string n) { var p = P(n); if (p != null) editor.ShaderProperty(p, p.displayName); }
            void Popup(string n, string label, string[] names)
            {
                var p = P(n); if (p == null) return;
                EditorGUI.BeginChangeCheck();
                int v = EditorGUILayout.Popup(label, (int)p.floatValue, names);
                if (EditorGUI.EndChangeCheck()) p.floatValue = v;
            }
            void Toggle(string n, string label)
            {
                var p = P(n); if (p == null) return;
                EditorGUI.BeginChangeCheck();
                bool v = EditorGUILayout.Toggle(label, p.floatValue > 0.5f);
                if (EditorGUI.EndChangeCheck()) p.floatValue = v ? 1 : 0;
            }

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.LabelField("Surface", EditorStyles.boldLabel);
            Popup("_Surface", "Surface Type", SurfaceNames);
            if (P("_Surface").floatValue > 0.5f) Popup("_Blend", "Blend Mode", BlendNames);
            Popup("_Cull", "Render Face", CullNames);
            Toggle("_AlphaClip", "Alpha Clipping");
            if (P("_AlphaClip").floatValue > 0.5f) Prop("_Cutoff");
            Toggle("_CastShadows", "Cast Shadows");

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Inputs", EditorStyles.boldLabel);
            editor.TexturePropertySingleLine(new GUIContent("Base Map"), P("_BaseMap"), P("_BaseColor"));
            editor.TexturePropertySingleLine(new GUIContent("Emission"), P("_EmissionMap"), P("_EmissionColor"));
            editor.TextureScaleOffsetProperty(P("_BaseMap"));
            Prop("_VertexColorTint"); Prop("_UVScroll");

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Features", EditorStyles.boldLabel);
            Toggle("_UVMode", "Triplanar (world)");
            if (P("_UVMode").floatValue > 0.5f) { Prop("_TriplanarScale"); Prop("_TriplanarSharpness"); }
            Toggle("_RimEnabled", "Fresnel Rim / Hologram Edge");
            if (P("_RimEnabled").floatValue > 0.5f) { Prop("_RimColor"); Prop("_RimPower"); }
            Toggle("_SoftFadeEnabled", "Soft Depth Fade (transparent)");
            if (P("_SoftFadeEnabled").floatValue > 0.5f) Prop("_SoftFadeDistance");
            Toggle("_DissolveEnabled", "Dissolve");
            if (P("_DissolveEnabled").floatValue > 0.5f)
            {
                editor.TexturePropertySingleLine(new GUIContent("Noise"), P("_DissolveNoise"));
                Prop("_Dissolve"); Prop("_DissolveEdgeWidth"); Prop("_DissolveEdgeColor"); Prop("_DissolveWorldScale");
            }
            Toggle("_WindEnabled", "Wind");
            if (P("_WindEnabled").floatValue > 0.5f)
            {
                Prop("_WindDirection"); Prop("_WindStrength"); Prop("_WindSpeed"); Prop("_WindFrequency"); Prop("_WindFlutter");
                Prop("_WindHeightScale"); Prop("_WindVertexMask"); Prop("_InteractionStrength");
            }

            EditorGUILayout.Space();
            Prop("_QueueOffset");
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
            bool transparent = F(m, "_Surface") > 0.5f;
            XenoMegaLitGUI.SetupSurface(m, transparent, (int)F(m, "_Blend"), F(m, "_AlphaClip") > 0.5f, F(m, "_QueueOffset"));
            m.SetShaderPassEnabled("ShadowCaster", F(m, "_CastShadows") > 0.5f);
            Color e = m.HasProperty("_EmissionColor") ? m.GetColor("_EmissionColor") : Color.black;
            Kw(m, "_EMISSION", e.maxColorComponent > 0.0001f);
            Kw(m, "_XM_TRIPLANAR", F(m, "_UVMode") > 0.5f);
            Kw(m, "_XM_RIM", F(m, "_RimEnabled") > 0.5f);
            Kw(m, "_XM_SOFTFADE", transparent && F(m, "_SoftFadeEnabled") > 0.5f);
            Kw(m, "_XM_DISSOLVE", F(m, "_DissolveEnabled") > 0.5f);
            bool wind = F(m, "_WindEnabled") > 0.5f;
            Kw(m, "_XM_WIND", wind);
            m.SetShaderPassEnabled("MotionVectors", wind);
        }
    }
}
