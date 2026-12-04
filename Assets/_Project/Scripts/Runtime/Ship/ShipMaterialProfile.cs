using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace DMI.Xenoarch.Ship
{
    /// <summary>Binds a profile field to a shader property name. The field type decides how it is read and written (float, bool, Color, Vector4).</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class ShaderPropAttribute : Attribute
    {
        public readonly string property;
        public ShaderPropAttribute(string property) { this.property = property; }
    }

    /// <summary>
    /// One place to tune every shader setting of the ship's materials (Xenoarch/Lit Detail Full and the shared URP Lit properties).
    /// Holds the colour sets (Navy / Rust / Olive Dynamic materials, plus the stock vendor originals), the one material currently in use,
    /// and a value for each shader property, grouped as Colors, Specular / Smoothness, Wear, Edge Wear and Other.
    ///
    /// Rules: values are CAPTURED from the active material when it is selected (or Capture is pressed). A material is never written until
    /// <see cref="Apply"/> (or <see cref="ApplyLive"/> with Live Apply on). Apply only writes values that differ from the material, so
    /// untouched properties are never rewritten. In the Editor, Apply records Undo, marks the material dirty and saves it, so it works in
    /// edit mode. At runtime it sets the values on the material (no Editor calls).
    /// </summary>
    [CreateAssetMenu(menuName = "Xenoarch/Ship Material Profile", fileName = "ShipMaterialProfile")]
    public sealed class ShipMaterialProfile : ScriptableObject
    {
        // ---------------------------------------------------------------------------------------------- data
        [Serializable]
        public sealed class ColorSet
        {
            public string name = "Set";
            [Tooltip("Materials in this colour set. Referenced in place; nothing is copied or rewritten until Apply.")]
            public List<Material> materials = new List<Material>();
            [Min(0)] public int activeIndex;
            public Material Active => materials != null && activeIndex >= 0 && activeIndex < materials.Count ? materials[activeIndex] : null;
        }

        [Serializable]
        public sealed class ColorsGroup
        {
            [ShaderProp("_BaseColor"), Tooltip("Base colour (_BaseColor).")] public Color baseColor = Color.white;
            [ShaderProp("_XTint"), Tooltip("Colour tint (_XTint).")] public Color tint = Color.white;
            [ShaderProp("_SpecColor"), Tooltip("Specular colour (_SpecColor).")] public Color specularColor = new Color(0.2f, 0.2f, 0.2f, 1f);
            [ShaderProp("_EmissionColor"), ColorUsage(false, true), Tooltip("Emission colour, HDR (_EmissionColor).")] public Color emissionColor = Color.black;
            [ShaderProp("_XEmissionIntensity"), Range(0f, 10f)] public float emissionIntensity = 1f;
        }

        [Serializable]
        public sealed class SpecularGroup
        {
            [ShaderProp("_Smoothness"), Range(0f, 1f)] public float smoothness = 0.5f;
            [ShaderProp("_Metallic"), Range(0f, 1f)] public float metallic;
            [ShaderProp("_SpecularHighlights")] public bool specularHighlights = true;
            [ShaderProp("_EnvironmentReflections")] public bool environmentReflections = true;
            [ShaderProp("_XMetalRemapMin"), Range(0f, 1f)] public float metalRemapMin;
            [ShaderProp("_XMetalRemapMax"), Range(0f, 1f)] public float metalRemapMax = 1f;
            [ShaderProp("_XSmoothRemapMin"), Range(0f, 1f)] public float smoothRemapMin;
            [ShaderProp("_XSmoothRemapMax"), Range(0f, 1f)] public float smoothRemapMax = 1f;
            [ShaderProp("_XDetailMetalStrength"), Range(0f, 1f)] public float detailMetalStrength = 0.35f;
            [ShaderProp("_XDetailSmoothStrength"), Range(0f, 1f)] public float detailSmoothStrength = 0.5f;
            [ShaderProp("_OcclusionStrength"), Range(0f, 1f)] public float occlusionStrength = 1f;
        }

        [Serializable]
        public sealed class WearGroup
        {
            [ShaderProp("_XWearEnable"), Tooltip("Turns the shader wear system on (_XWearEnable / keyword _XWEAR).")] public bool wearEnabled;
            [ShaderProp("_XWearLevel"), Range(0f, 3f), Tooltip("0 Clean, 1 Light, 2 Medium, 3 Heavy.")] public float wearLevel;
            [ShaderProp("_XWearBaked"), Range(0f, 3f), Tooltip("Wear tier already baked into the assigned maps.")] public float wearBaked;
            [ShaderProp("_XWearAmount"), Range(0f, 2f)] public float wearAmount = 1f;
            [ShaderProp("_XWearProcedural"), Tooltip("Procedural wear from AO / normal (no mask).")] public bool wearProcedural;
            [ShaderProp("_XGrimeStrength"), Range(0f, 2f)] public float grimeStrength = 1f;
            [ShaderProp("_XStainStrength"), Range(0f, 2f)] public float stainStrength = 1f;
            [ShaderProp("_XScratchStrength"), Range(0f, 2f)] public float scratchStrength = 1f;
            [ShaderProp("_XScratchDepth"), Range(0f, 4f)] public float scratchDepth = 1f;
            [ShaderProp("_XGrimeColor")] public Color grimeColor = new Color(0.075f, 0.06f, 0.045f, 1f);
        }

        [Serializable]
        public sealed class EdgeWearGroup
        {
            [ShaderProp("_XEdgeWear"), Range(0f, 2f)] public float edgeWear = 1f;
            [ShaderProp("_XEdgeColor"), Tooltip("Bare metal colour shown where the edges wear through.")] public Color edgeColor = new Color(0.6f, 0.61f, 0.63f, 1f);
        }

        [Serializable]
        public sealed class OtherGroup
        {
            [ShaderProp("_BumpScale")] public float normalScale = 1f;
            [ShaderProp("_Parallax"), Range(0.005f, 0.08f)] public float parallax = 0.005f;
            [ShaderProp("_DetailAlbedoMapScale"), Range(0f, 2f)] public float detailAlbedoScale = 1f;
            [ShaderProp("_DetailNormalMapScale"), Range(0f, 2f)] public float detailNormalScale = 1f;
            [ShaderProp("_XDetailAOStrength"), Range(0f, 1f)] public float detailAOStrength = 1f;
            [ShaderProp("_XDetailTiling"), Range(0.25f, 16f)] public float detailTiling = 1f;
            [ShaderProp("_Cutoff"), Range(0f, 1f)] public float alphaCutoff = 0.5f;
            [ShaderProp("_ReceiveShadows")] public bool receiveShadows = true;
        }

        [Header("Colour sets")]
        public List<ColorSet> colorSets = new List<ColorSet>();
        [Min(0), Tooltip("Index into Color Sets of the set whose active material the profile edits.")] public int activeSet;

        [Header("Behaviour")]
        [Tooltip("Push every edit to the active material straight away (Undo + dirty, saved with the project). Off by default: a material is only written by Apply.")]
        public bool liveApply;

        [Header("Shader settings of the active material")]
        public ColorsGroup colors = new ColorsGroup();
        public SpecularGroup specular = new SpecularGroup();
        public WearGroup wear = new WearGroup();
        public EdgeWearGroup edgeWear = new EdgeWearGroup();
        public OtherGroup other = new OtherGroup();

        // ---------------------------------------------------------------------------------------------- selection
        public static readonly string[] GroupNames = { "Colors", "Specular / Smoothness", "Wear", "Edge Wear", "Other" };

        public object GetGroup(int i)
        {
            switch (i) { case 0: return colors; case 1: return specular; case 2: return wear; case 3: return edgeWear; default: return other; }
        }

        public ColorSet CurrentSet => colorSets != null && activeSet >= 0 && activeSet < colorSets.Count ? colorSets[activeSet] : null;
        public Material ActiveMaterial { get { var s = CurrentSet; return s != null ? s.Active : null; } }

        /// <summary>Make (set, index) the material in use and CAPTURE its current values. Returns false for an invalid pick.</summary>
        public bool SelectMaterial(int set, int index)
        {
            if (colorSets == null || set < 0 || set >= colorSets.Count) return false;
            var s = colorSets[set];
            if (s.materials == null || index < 0 || index >= s.materials.Count || s.materials[index] == null) return false;
            activeSet = set;
            s.activeIndex = index;
            Capture();
            return true;
        }

        // ---------------------------------------------------------------------------------------------- reflection helpers
        public struct Binding
        {
            public int group;
            public object owner;
            public FieldInfo field;
            public string property;
            public string Label => ShipMaterialProfile.Nicify(field.Name);
        }

        static readonly Dictionary<Type, List<(FieldInfo f, string prop)>> s_fields = new Dictionary<Type, List<(FieldInfo, string)>>();

        static List<(FieldInfo f, string prop)> FieldsOf(Type t)
        {
            if (s_fields.TryGetValue(t, out var l)) return l;
            l = new List<(FieldInfo, string)>();
            foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                var a = f.GetCustomAttribute<ShaderPropAttribute>();
                if (a != null) l.Add((f, a.property));
            }
            s_fields[t] = l;
            return l;
        }

        /// <summary>Every profile field with its group and shader property, in display order.</summary>
        public List<Binding> Bindings()
        {
            var list = new List<Binding>();
            for (int g = 0; g < GroupNames.Length; g++)
            {
                var owner = GetGroup(g);
                foreach (var (f, prop) in FieldsOf(owner.GetType()))
                    list.Add(new Binding { group = g, owner = owner, field = f, property = prop });
            }
            return list;
        }

        public static string Nicify(string camel)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < camel.Length; i++)
            {
                char c = camel[i];
                if (i == 0) sb.Append(char.ToUpperInvariant(c));
                else { if (char.IsUpper(c)) sb.Append(' '); sb.Append(c); }
            }
            return sb.ToString();
        }

        static bool Has(Material m, string prop) => m != null && m.HasProperty(prop);

        /// <summary>True when the material's shader has the property this field is bound to (otherwise Apply skips it).</summary>
        public static bool IsOnMaterial(Material m, string prop) => Has(m, prop);

        static object ReadValue(Material m, Binding b)
        {
            var t = b.field.FieldType;
            if (t == typeof(Color)) return m.GetColor(b.property);
            if (t == typeof(Vector4)) return m.GetVector(b.property);
            if (t == typeof(bool)) return m.GetFloat(b.property) > 0.5f;
            return m.GetFloat(b.property);
        }

        static bool Same(object a, object b)
        {
            if (a is float fa && b is float fb) return Mathf.Abs(fa - fb) <= 1e-6f;
            if (a is Color ca && b is Color cb) return Mathf.Abs(ca.r - cb.r) <= 1e-6f && Mathf.Abs(ca.g - cb.g) <= 1e-6f && Mathf.Abs(ca.b - cb.b) <= 1e-6f && Mathf.Abs(ca.a - cb.a) <= 1e-6f;
            return Equals(a, b);
        }

        // ---------------------------------------------------------------------------------------------- capture / compare / apply
        /// <summary>Read the active material's values into the profile. Never writes the material. Returns how many fields were read.</summary>
        public int Capture() => Capture(ActiveMaterial);

        public int Capture(Material m)
        {
            if (m == null) return 0;
            int n = 0;
            foreach (var b in Bindings())
            {
                if (!Has(m, b.property)) continue;
                b.field.SetValue(b.owner, ReadValue(m, b));
                n++;
            }
            return n;
        }

        /// <summary>Number of profile fields whose value differs from the active material (what Apply would write).</summary>
        public int PendingChangeCount() => PendingChangeCount(ActiveMaterial);

        public int PendingChangeCount(Material m)
        {
            if (m == null) return 0;
            int n = 0;
            foreach (var b in Bindings())
                if (Has(m, b.property) && !Same(b.field.GetValue(b.owner), ReadValue(m, b))) n++;
            return n;
        }

        /// <summary>Names (shader property) of the fields that differ from the active material.</summary>
        public List<string> PendingChanges(Material m = null)
        {
            m = m != null ? m : ActiveMaterial;
            var list = new List<string>();
            if (m == null) return list;
            foreach (var b in Bindings())
                if (Has(m, b.property) && !Same(b.field.GetValue(b.owner), ReadValue(m, b))) list.Add(b.property);
            return list;
        }

        /// <summary>Write the profile to the active material and (in the Editor, outside Play) save it. Returns the number of properties written.</summary>
        public int Apply() => ApplyTo(ActiveMaterial, true);

        /// <summary>Write the profile to the active material without saving the asset (used by Live Apply).</summary>
        public int ApplyLive() => liveApply ? ApplyTo(ActiveMaterial, false) : 0;

        public int ApplyTo(Material m, bool save)
        {
            if (m == null) return 0;
            var pending = new List<Binding>();
            foreach (var b in Bindings())
                if (Has(m, b.property) && !Same(b.field.GetValue(b.owner), ReadValue(m, b))) pending.Add(b);
            if (pending.Count == 0) return 0;
#if UNITY_EDITOR
            bool editorEdit = !Application.isPlaying;
            if (editorEdit) UnityEditor.Undo.RecordObject(m, "Apply Ship Material Profile");
#endif
            foreach (var b in pending)
            {
                var v = b.field.GetValue(b.owner);
                if (v is Color c) { m.SetColor(b.property, c); if (b.property == "_EmissionColor") ApplyEmissionKeyword(m, c); }
                else if (v is Vector4 v4) m.SetVector(b.property, v4);
                else if (v is bool on) { m.SetFloat(b.property, on ? 1f : 0f); ApplyToggleKeyword(m, b.property, on); }
                else m.SetFloat(b.property, (float)v);
            }
#if UNITY_EDITOR
            if (editorEdit)
            {
                UnityEditor.EditorUtility.SetDirty(m);
                if (save && UnityEditor.AssetDatabase.Contains(m)) UnityEditor.AssetDatabase.SaveAssetIfDirty(m);
            }
#endif
            return pending.Count;
        }

        /// <summary>
        /// Float toggles also drive shader keywords, which the Material Inspector normally switches: [Toggle(KW)] / [ToggleOff(KW)] attributes plus the
        /// URP Lit ones (_ReceiveShadows, _SpecularHighlights, _EnvironmentReflections) and _EMISSION for the emission colour.
        /// </summary>
        static void ApplyToggleKeyword(Material m, string prop, bool on)
        {
            var sh = m.shader;
            if (sh == null) return;
            switch (prop)
            {
                case "_ReceiveShadows": SetKeyword(m, "_RECEIVE_SHADOWS_OFF", !on); break;
                case "_SpecularHighlights": SetKeyword(m, "_SPECULARHIGHLIGHTS_OFF", !on); break;
                case "_EnvironmentReflections": SetKeyword(m, "_ENVIRONMENTREFLECTIONS_OFF", !on); break;
            }
            int idx = sh.FindPropertyIndex(prop);
            if (idx < 0) return;
            foreach (var a in sh.GetPropertyAttributes(idx))
            {
                bool off = a.StartsWith("ToggleOff(", StringComparison.Ordinal);
                if (!off && !a.StartsWith("Toggle(", StringComparison.Ordinal)) continue;
                string kw = a.Substring(off ? 10 : 7).TrimEnd(')');
                if (!string.IsNullOrEmpty(kw)) SetKeyword(m, kw, off ? !on : on);
            }
        }

        static void SetKeyword(Material m, string kw, bool on)
        {
            if (on) m.EnableKeyword(kw); else m.DisableKeyword(kw);
        }

        static void ApplyEmissionKeyword(Material m, Color c)
        {
            bool emissive = c.maxColorComponent > 0f;
            SetKeyword(m, "_EMISSION", emissive);
            m.globalIlluminationFlags = emissive
                ? m.globalIlluminationFlags & ~MaterialGlobalIlluminationFlags.EmissiveIsBlack
                : m.globalIlluminationFlags | MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        }
    }
}