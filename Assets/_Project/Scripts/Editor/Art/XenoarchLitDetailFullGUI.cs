using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.EditorTools.Art
{
    /// <summary>
    /// Inspector for "Xenoarch/Lit Detail Full". Draws the property list and keeps a few keywords in step when you edit
    /// the matching setting (maps, workflow, surface type, shadows). Existing keyword state is the intended baked look:
    /// many ship materials have a leftover detail normal or a white emission color with those features intentionally OFF.
    /// Emission and detail keywords are therefore never turned on by Sync, and are only turned on during a session if you
    /// actually edit the emission color / assign an emission map, or newly assign a detail map.
    /// </summary>
    public class XenoarchLitDetailFullGUI : ShaderGUI
    {
        static readonly string[] EmissionProps = { "_EmissionColor", "_EmissionMap" };
        static readonly string[] NormalProps = { "_BumpMap" };
        static readonly string[] MetalProps = { "_MetallicGlossMap", "_SpecGlossMap", "_WorkflowMode" };
        static readonly string[] SmoothProps = { "_SmoothnessTextureChannel", "_Surface" };
        static readonly string[] OcclusionProps = { "_OcclusionMap" };
        static readonly string[] HeightProps = { "_ParallaxMap" };
        static readonly string[] DetailProps =
        {
            "_DetailAlbedoMap", "_DetailNormalMap", "_DetailAlbedoMapScale", "_DetailNormalMapScale", "_DetailMask", "_XDetailMaskMap",
            "_XDetailMetalStrength", "_XDetailSmoothStrength", "_XDetailAOStrength", "_XDetailTiling"
        };
        static readonly string[] ShadowProps = { "_ReceiveShadows" };
        static readonly string[] SurfaceProps = { "_Surface", "_Blend", "_AlphaClip", "_QueueOffset", "_BlendModePreserveSpecular" };

        static readonly List<string> Watched = BuildWatched();
        static List<string> BuildWatched()
        {
            var l = new List<string>();
            foreach (var arr in new[] { EmissionProps, NormalProps, MetalProps, SmoothProps, OcclusionProps, HeightProps, DetailProps, ShadowProps, SurfaceProps })
                foreach (var n in arr) if (!l.Contains(n)) l.Add(n);
            return l;
        }

        bool _advanced;

        public override void OnGUI(MaterialEditor ed, MaterialProperty[] props)
        {
            var targets = ed.targets;
            var before = new Dictionary<string, string>[targets.Length];
            for (int i = 0; i < targets.Length; i++) before[i] = Snapshot(targets[i] as Material);

            EditorGUI.BeginChangeCheck();
            base.OnGUI(ed, props);
            bool changed = EditorGUI.EndChangeCheck();

            if (changed)
            {
                for (int i = 0; i < targets.Length; i++)
                {
                    var m = targets[i] as Material;
                    if (m == null) continue;
                    var after = Snapshot(m);
                    var touched = new HashSet<string>();
                    foreach (var kv in after) if (before[i].TryGetValue(kv.Key, out var old) && old != kv.Value) touched.Add(kv.Key);
                    if (touched.Count == 0) continue;
                    if (Touched(touched, EmissionProps)) SyncEmissionOnEdit(m, touched, before[i], after);
                    if (Touched(touched, NormalProps)) SyncNormal(m);
                    if (Touched(touched, MetalProps)) SyncMetal(m);
                    if (Touched(touched, SmoothProps)) SyncSmoothness(m);
                    if (Touched(touched, OcclusionProps)) SyncOcclusion(m);
                    if (Touched(touched, HeightProps)) SyncHeight(m);
                    if (Touched(touched, DetailProps)) SyncDetailOnEdit(m, touched, before[i], after);
                    if (Touched(touched, ShadowProps)) SyncShadows(m);
                    if (Touched(touched, SurfaceProps)) SyncSurface(m);
                    EditorUtility.SetDirty(m);
                }
            }

            EditorGUILayout.Space();
            ed.RenderQueueField();
            ed.EnableInstancingField();
            ed.DoubleSidedGIField();

            DrawDiagnostics(ed);
        }

        void DrawDiagnostics(MaterialEditor ed)
        {
            var m = ed.target as Material;
            if (m == null) return;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Xenoarch checks", EditorStyles.boldLabel);

            var notes = new StringBuilder();
            if (m.IsKeywordEnabled("_METALLICSPECGLOSSMAP") && !m.IsKeywordEnabled("_SPECULAR_SETUP"))
                notes.AppendLine("• Metallic slider is ignored while a Metallic Map is assigned (Metal = map R, shaped by Metal Remap Min/Max). Clear the map to use the slider.");
            if (!m.IsKeywordEnabled("_NORMALMAP") && m.GetTexture("_BumpMap") == null)
                notes.AppendLine("• Normal Scale, Wear normal relief and the wear scratch depth need a Normal Map assigned.");
            if (m.GetFloat("_AlphaClip") < 0.5f && Mathf.Abs(m.GetFloat("_Cutoff") - 0.5f) > 0.001f)
                notes.AppendLine("• Alpha Cutoff only applies while Alpha Clip is on.");
            if (!m.IsKeywordEnabled("_XWEAR") && m.GetFloat("_XWearLevel") > 0f)
                notes.AppendLine("• Wear settings only apply while Enable Wear is on.");
            if (notes.Length > 0) EditorGUILayout.HelpBox(notes.ToString().TrimEnd(), MessageType.Info);

            _advanced = EditorGUILayout.Foldout(_advanced, "Advanced keyword tools", true);
            if (!_advanced) return;

            EditorGUILayout.HelpBox(
                "Existing keywords are the intended look. Sync never turns Emission or Detail on (a leftover white emission color or an unused detail normal would wash the material out). Use this only for maps, workflow, shadows and surface type.",
                MessageType.None);

            if (!GUILayout.Button(new GUIContent("Preview and sync keywords…", "Shows the exact keyword changes per material, then applies them with Undo.")))
                return;

            var mats = new List<Material>();
            foreach (var t in ed.targets) if (t is Material mat) mats.Add(mat);
            var plan = new StringBuilder();
            int n = 0;
            foreach (var mat in mats)
            {
                var changes = PlannedSyncChanges(mat);
                if (changes.Count == 0) continue;
                n += changes.Count;
                plan.AppendLine(mat.name + ":");
                foreach (var c in changes) plan.AppendLine("  • " + c);
            }
            if (n == 0)
            {
                EditorUtility.DisplayDialog("Sync keywords", "No keyword changes needed on the selected material(s). Emission and Detail are left as they are.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Sync keywords",
                "Apply these keyword changes? This registers Undo (Ctrl+Z).\n\n" + plan,
                "Apply", "Cancel"))
                return;

            Undo.RecordObjects(mats.ToArray(), "Sync Lit Detail Full keywords");
            foreach (var mat in mats)
            {
                SyncNormal(mat); SyncMetal(mat); SyncSmoothness(mat); SyncOcclusion(mat); SyncHeight(mat); SyncShadows(mat); SyncSurface(mat);
                EditorUtility.SetDirty(mat);
            }
        }

        // Planned changes for the dialog. Emission and Detail are never included.
        static List<string> PlannedSyncChanges(Material m)
        {
            var list = new List<string>();
            void expect(string kw, bool on, string why)
            {
                if (m.IsKeywordEnabled(kw) == on) return;
                list.Add(kw + (on ? " ON" : " OFF") + "  (" + why + ")");
            }
            expect("_NORMALMAP", m.GetTexture("_BumpMap") != null, "Normal Map slot");
            bool spec = m.GetFloat("_WorkflowMode") < 0.5f;
            expect("_SPECULAR_SETUP", spec, "Workflow Mode");
            expect("_METALLICSPECGLOSSMAP", (spec ? m.GetTexture("_SpecGlossMap") : m.GetTexture("_MetallicGlossMap")) != null, "Metallic/Specular map");
            expect("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A", m.GetFloat("_SmoothnessTextureChannel") > 0.5f && m.GetFloat("_Surface") < 0.5f, "Smoothness Source");
            expect("_OCCLUSIONMAP", m.GetTexture("_OcclusionMap") != null, "Occlusion Map slot");
            expect("_PARALLAXMAP", m.GetTexture("_ParallaxMap") != null, "Height Map slot");
            expect("_RECEIVE_SHADOWS_OFF", m.GetFloat("_ReceiveShadows") < 0.5f, "Receive Shadows");
            expect("_ALPHATEST_ON", m.GetFloat("_AlphaClip") > 0.5f, "Alpha Clip");
            expect("_SURFACE_TYPE_TRANSPARENT", m.GetFloat("_Surface") > 0.5f, "Surface Type");
            bool transparent = m.GetFloat("_Surface") > 0.5f;
            int blend = Mathf.RoundToInt(m.GetFloat("_Blend"));
            expect("_ALPHAPREMULTIPLY_ON", PreserveSpecular(m, transparent, blend), "Preserve Specular (Alpha/Additive)");
            expect("_ALPHAMODULATE_ON", transparent && blend == 3, "Blending Mode");
            return list;
        }

        // Emission: only enable if the user edited the color this session (and it is not black) or newly assigned a map.
        // A leftover white color never enables it by itself.
        static void SyncEmissionOnEdit(Material m, HashSet<string> touched, Dictionary<string, string> before, Dictionary<string, string> after)
        {
            bool colorEdited = touched.Contains("_EmissionColor");
            bool mapEdited = touched.Contains("_EmissionMap");
            bool hasMap = m.GetTexture("_EmissionMap") != null;
            bool hadMap = before.TryGetValue("_EmissionMap", out var oldMap) && oldMap != "0";
            bool colorOn = m.GetColor("_EmissionColor").maxColorComponent > 0f;

            if (colorEdited)
            {
                SetKw(m, "_EMISSION", colorOn);
                MaterialEditor.FixupEmissiveFlag(m);
                return;
            }
            if (mapEdited && hasMap && !hadMap)
            {
                SetKw(m, "_EMISSION", true);
                MaterialEditor.FixupEmissiveFlag(m);
                return;
            }
            if (mapEdited && !hasMap && !colorOn)
            {
                SetKw(m, "_EMISSION", false);
                MaterialEditor.FixupEmissiveFlag(m);
            }
        }

        // Detail: only enable if a detail albedo or normal was newly assigned this session (and a scale is > 0).
        // An already-present leftover detail normal never enables it, including from Sync or from slider tweaks.
        static void SyncDetailOnEdit(Material m, HashSet<string> touched, Dictionary<string, string> before, Dictionary<string, string> after)
        {
            bool assignedNew = NewlyAssigned(before, after, "_DetailAlbedoMap") || NewlyAssigned(before, after, "_DetailNormalMap");
            bool hasAny = m.GetTexture("_DetailAlbedoMap") != null || m.GetTexture("_DetailNormalMap") != null;
            bool cleared = !hasAny && (touched.Contains("_DetailAlbedoMap") || touched.Contains("_DetailNormalMap"));
            if (cleared)
            {
                SetKw(m, "_DETAIL_MULX2", false);
                SetKw(m, "_DETAIL_SCALED", false);
                return;
            }
            if (!assignedNew) return;
            bool scaled = !Mathf.Approximately(m.GetFloat("_DetailAlbedoMapScale"), 1f);
            SetKw(m, "_DETAIL_MULX2", !scaled);
            SetKw(m, "_DETAIL_SCALED", scaled);
        }

        static bool NewlyAssigned(Dictionary<string, string> before, Dictionary<string, string> after, string name)
        {
            after.TryGetValue(name, out var now);
            before.TryGetValue(name, out var old);
            return !string.IsNullOrEmpty(now) && now != "0" && (string.IsNullOrEmpty(old) || old == "0");
        }

        static void SyncNormal(Material m) { SetKw(m, "_NORMALMAP", m.GetTexture("_BumpMap") != null); }
        static void SyncMetal(Material m)
        {
            bool spec = m.GetFloat("_WorkflowMode") < 0.5f;
            SetKw(m, "_SPECULAR_SETUP", spec);
            SetKw(m, "_METALLICSPECGLOSSMAP", (spec ? m.GetTexture("_SpecGlossMap") : m.GetTexture("_MetallicGlossMap")) != null);
        }
        static void SyncSmoothness(Material m)
        {
            SetKw(m, "_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A", m.GetFloat("_SmoothnessTextureChannel") > 0.5f && m.GetFloat("_Surface") < 0.5f);
        }
        static void SyncOcclusion(Material m) { SetKw(m, "_OCCLUSIONMAP", m.GetTexture("_OcclusionMap") != null); }
        static void SyncHeight(Material m) { SetKw(m, "_PARALLAXMAP", m.GetTexture("_ParallaxMap") != null); }
        static void SyncShadows(Material m) { SetKw(m, "_RECEIVE_SHADOWS_OFF", m.GetFloat("_ReceiveShadows") < 0.5f); }

        static void SyncSurface(Material m)
        {
            bool transparent = m.GetFloat("_Surface") > 0.5f;
            bool clip = m.GetFloat("_AlphaClip") > 0.5f;
            int blend = Mathf.RoundToInt(m.GetFloat("_Blend"));
            int offset = Mathf.RoundToInt(m.GetFloat("_QueueOffset"));

            SetKw(m, "_ALPHATEST_ON", clip);
            SetKw(m, "_SURFACE_TYPE_TRANSPARENT", transparent);
            // Same rule as URP Lit (BaseShaderGUI.SetupMaterialBlendModeInternal): _ALPHAPREMULTIPLY_ON means "Preserve
            // Specular" (diffuse is multiplied by alpha in the shader, src blend becomes One), only for Alpha/Additive.
            // Premultiply mode itself uses One/OneMinusSrcAlpha with no keyword (alpha is already in the colour).
            bool preserveSpec = PreserveSpecular(m, transparent, blend);
            SetKw(m, "_ALPHAPREMULTIPLY_ON", preserveSpec);
            SetKw(m, "_ALPHAMODULATE_ON", transparent && blend == 3);

            BlendMode src = BlendMode.One, dst = BlendMode.Zero, srcA = BlendMode.One, dstA = BlendMode.Zero;
            int zwrite = 1;
            int queue;
            string renderType;
            if (!transparent)
            {
                queue = clip ? (int)RenderQueue.AlphaTest : (int)RenderQueue.Geometry;
                renderType = clip ? "TransparentCutout" : "Opaque";
            }
            else
            {
                zwrite = 0;
                queue = (int)RenderQueue.Transparent;
                renderType = "Transparent";
                switch (blend)
                {
                    case 1: src = BlendMode.One; dst = BlendMode.OneMinusSrcAlpha; srcA = BlendMode.One; dstA = BlendMode.OneMinusSrcAlpha; break;
                    case 2: src = BlendMode.SrcAlpha; dst = BlendMode.One; srcA = BlendMode.One; dstA = BlendMode.One; break;
                    case 3: src = BlendMode.DstColor; dst = BlendMode.Zero; srcA = BlendMode.Zero; dstA = BlendMode.One; break;
                    default: src = BlendMode.SrcAlpha; dst = BlendMode.OneMinusSrcAlpha; srcA = BlendMode.One; dstA = BlendMode.OneMinusSrcAlpha; break;
                }
                if (preserveSpec) src = BlendMode.One;
            }
            // URP Lit: alpha-to-coverage for opaque alpha-clipped surfaces only.
            if (m.HasProperty("_AlphaToMask")) m.SetFloat("_AlphaToMask", !transparent && clip ? 1f : 0f);
            m.SetFloat("_SrcBlend", (float)src);
            m.SetFloat("_DstBlend", (float)dst);
            m.SetFloat("_SrcBlendAlpha", (float)srcA);
            m.SetFloat("_DstBlendAlpha", (float)dstA);
            m.SetFloat("_ZWrite", zwrite);
            m.SetOverrideTag("RenderType", renderType);
            // Keep Unity's "use shader default" queue (-1) for ordinary opaque so Sync does not dirty the material.
            m.renderQueue = (!transparent && !clip && offset == 0) ? -1 : queue + offset;
            m.SetShaderPassEnabled("DepthOnly", zwrite == 1);
            m.SetShaderPassEnabled("DepthNormals", zwrite == 1);
            SyncSmoothness(m);
        }

        /// <summary>URP's Preserve Specular: transparent Alpha or Additive with _BlendModePreserveSpecular on (default on).</summary>
        static bool PreserveSpecular(Material m, bool transparent, int blend)
        {
            return transparent && blend != 1 && blend != 3
                && m.HasProperty("_BlendModePreserveSpecular") && m.GetFloat("_BlendModePreserveSpecular") > 0f;
        }

        static bool Touched(HashSet<string> touched, string[] group)
        {
            foreach (var g in group) if (touched.Contains(g)) return true;
            return false;
        }

        static void SetKw(Material m, string kw, bool on)
        {
            if (on) m.EnableKeyword(kw); else m.DisableKeyword(kw);
        }

        static Dictionary<string, string> Snapshot(Material m)
        {
            var d = new Dictionary<string, string>();
            if (m == null || m.shader == null) return d;
            foreach (var n in Watched)
            {
                int idx = m.shader.FindPropertyIndex(n);
                if (idx < 0) continue;
                switch (m.shader.GetPropertyType(idx))
                {
                    case ShaderPropertyType.Texture: { var t = m.GetTexture(n); d[n] = t ? t.GetEntityId().ToString() : "0"; break; }
                    case ShaderPropertyType.Color: d[n] = m.GetColor(n).ToString("F4"); break;
                    default: d[n] = m.GetFloat(n).ToString("R"); break;
                }
            }
            return d;
        }
    }
}
