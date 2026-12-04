using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// One-shot Editor helper for the single double-sided glass pane (Glass_Interior + M_Plexstone_Glass).
    /// Drop <c>Temp/glass_single_audit.trigger</c> to log the Glass_Interior mesh facing (Logs/xenoarch_glass_audit.txt), and
    /// <c>Temp/glass_single_setup.trigger</c> to (1) copy the two legacy glass materials into Materials/Legacy Glass (new GUIDs,
    /// originals untouched), (2) create M_Plexstone_Glass from the clear-glass preset, and (3) point the Mark_1_StandMode prefab's
    /// Glass_Interior MeshRenderer at it (text edit of that one material slot only). Never runs in Play mode, never saves scenes.
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchGlassSinglePaneSetup
    {
        const string AuditTrigger = "Temp/glass_single_audit.trigger";
        const string SetupTrigger = "Temp/glass_single_setup.trigger";
        const string AuditLog = "Logs/xenoarch_glass_audit.txt";
        const string SetupLog = "Logs/xenoarch_glass_single.txt";
        const string MatDir = "Assets/_Project/Shaders/Glass/Materials";
        const string LegacyDir = MatDir + "/Legacy Glass";
        const string InnerMat = MatDir + "/M_Xenoarch_Glass_Inner.mat";
        const string OuterMat = MatDir + "/M_Xenoarch_Glass_Outer.mat";
        const string NewMat = MatDir + "/M_Plexstone_Glass.mat";
        const string PrefabPath = "Assets/_Project/Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab";
        const string InteriorRendererFileId = "1528362238424005357";

        static double _next;

        static XenoarchGlassSinglePaneSetup() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (!Directory.Exists("Temp")) return;
            if (File.Exists(AuditTrigger)) { File.Delete(AuditTrigger); Safe(() => RunAudit(null), AuditLog); }
            else if (File.Exists(SetupTrigger)) { File.Delete(SetupTrigger); Safe(RunSetup, SetupLog); }
        }

        static void Safe(Action a, string log)
        {
            try { a(); }
            catch (Exception e) { Append(log, "EXCEPTION: " + e); Debug.LogError("[GlassSingle] " + e.Message); }
        }

        static void Append(string log, string line)
        {
            Directory.CreateDirectory("Logs");
            File.AppendAllText(log, line + "\n");
        }

        // ------------------------------------------------------------------------------------------------ audit
        struct MeshReport
        {
            public string name; public int verts, tris; public Bounds worldBounds;
            public float windingOutShip, windingOutOwn, normalOutShip, windingAgreesWithNormals, boundaryEdgeFraction;
            public Vector3 scale, localPos;
        }

        static Transform FindDeep(Transform t, string name)
        {
            if (t.name == name) return t;
            for (int i = 0; i < t.childCount; i++) { var f = FindDeep(t.GetChild(i), name); if (f != null) return f; }
            return null;
        }

        static MeshReport Analyze(Transform t, Vector3 shipCentre)
        {
            var r = new MeshReport { name = t.name, scale = t.lossyScale, localPos = t.localPosition };
            var mf = t.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null) return r;
            var v = mesh.vertices; var n = mesh.normals; var idx = mesh.triangles;
            r.verts = v.Length; r.tris = idx.Length / 3;
            var m = t.localToWorldMatrix;
            float det = Vector3.Dot(Vector3.Cross(m.GetColumn(0), m.GetColumn(1)), m.GetColumn(2));
            float sign = det < 0f ? -1f : 1f;
            var w = new Vector3[v.Length];
            var wb = new Bounds(m.MultiplyPoint3x4(v[0]), Vector3.zero);
            for (int i = 0; i < v.Length; i++) { w[i] = m.MultiplyPoint3x4(v[i]); wb.Encapsulate(w[i]); }
            r.worldBounds = wb;
            var own = wb.center;
            double areaSum = 0, sShip = 0, sOwn = 0, agree = 0, nOut = 0;
            var edges = new Dictionary<long, int>();
            Func<Vector3, long> key = p => ((long)Mathf.RoundToInt(p.x * 2000f) & 0x1FFFFF) | (((long)Mathf.RoundToInt(p.y * 2000f) & 0x1FFFFF) << 21) | (((long)Mathf.RoundToInt(p.z * 2000f) & 0x1FFFFF) << 42);
            for (int i = 0; i < idx.Length; i += 3)
            {
                Vector3 a = w[idx[i]], b = w[idx[i + 1]], c = w[idx[i + 2]];
                Vector3 av = 0.5f * sign * Vector3.Cross(b - a, c - a);   // Unity front-face normal (area weighted)
                float area = av.magnitude;
                if (area < 1e-9f) continue;
                Vector3 ctr = (a + b + c) / 3f;
                areaSum += area;
                sShip += Vector3.Dot(av, (ctr - shipCentre).normalized);
                sOwn += Vector3.Dot(av, (ctr - own).normalized);
                if (n != null && n.Length == v.Length)
                {
                    Vector3 nw = m.MultiplyVector(n[idx[i]] + n[idx[i + 1]] + n[idx[i + 2]]).normalized;
                    agree += Vector3.Dot(av.normalized, nw) > 0f ? area : 0f;
                    nOut += Vector3.Dot(nw, (ctr - shipCentre).normalized) * area;
                }
                long ka = key(a), kb = key(b), kc = key(c);
                foreach (var e in new[] { (ka, kb), (kb, kc), (kc, ka) })
                {
                    long lo = Math.Min(e.Item1, e.Item2), hi = Math.Max(e.Item1, e.Item2);
                    long ek = lo * 31 + hi;
                    edges.TryGetValue(ek, out int cnt); edges[ek] = cnt + 1;
                }
            }
            int boundary = 0; foreach (var kv in edges) if (kv.Value == 1) boundary++;
            if (areaSum > 0)
            {
                r.windingOutShip = (float)(sShip / areaSum);
                r.windingOutOwn = (float)(sOwn / areaSum);
                r.windingAgreesWithNormals = (float)(agree / areaSum);
                r.normalOutShip = (float)(nOut / areaSum);
            }
            r.boundaryEdgeFraction = edges.Count > 0 ? boundary / (float)edges.Count : 0f;
            return r;
        }

        static void Report(string log, MeshReport r)
        {
            Append(log, $"  {r.name}: verts={r.verts} tris={r.tris} localPos={r.localPos} lossyScale={r.scale}");
            Append(log, $"    world bounds centre={r.worldBounds.center} size={r.worldBounds.size}");
            Append(log, $"    winding (front-face) normal outward vs SHIP centre = {r.windingOutShip:F3}  vs own bounds centre = {r.windingOutOwn:F3}   (+1 = faces away from centre)");
            Append(log, $"    stored vertex normals outward vs SHIP centre = {r.normalOutShip:F3};  winding agrees with vertex normals on {r.windingAgreesWithNormals * 100f:F1}% of area");
            Append(log, $"    open (boundary) edge fraction = {r.boundaryEdgeFraction:F3}  (0 = closed solid, >0.02 = open sheet)");
        }

        /// <returns>Winding outward value vs ship centre for Glass_Interior (0 if not found).</returns>
        static float RunAudit(string appendTo)
        {
            string log = appendTo ?? AuditLog;
            if (appendTo == null) File.WriteAllText(log, "Glass single-pane audit " + DateTime.Now.ToString("s") + "\n");
            var root = PrefabUtility.LoadPrefabContents(PrefabPath);
            float result = 0f;
            try
            {
                Bounds hull = default; bool has = false;
                foreach (var rend in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (rend.name.StartsWith("Glass", StringComparison.Ordinal)) continue;
                    if (has) hull.Encapsulate(rend.bounds); else { hull = rend.bounds; has = true; }
                }
                Vector3 centre = has ? hull.center : root.transform.position;
                Append(log, $"Ship (non-glass renderers) centre={centre} size={(has ? hull.size : Vector3.zero)}");
                foreach (string nm in new[] { "Glass_Interior", "Glass_Outer", "Glass" })
                {
                    var t = FindDeep(root.transform, nm);
                    if (t == null) { Append(log, $"  {nm}: not in prefab"); continue; }
                    var rep = Analyze(t, centre);
                    Report(log, rep);
                    if (nm == "Glass_Interior") result = rep.windingOutShip;
                }
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
            return result;
        }

        // ------------------------------------------------------------------------------------------------ setup
        static void CompileCheck(string log, Shader shader)
        {
            bool prev = EditorSettings.asyncShaderCompilation;
            EditorSettings.asyncShaderCompilation = false;
            var m = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            int bad = 0, total = 0;
            try
            {
                string[][] sets = { new string[0], new[] { "_XGLASS_FX" }, new[] { "_XGLASS_FX", "_SCENECOLOR" }, new[] { "_XGLASS_FX", "_SCENECOLOR", "_NORMALMAP" } };
                foreach (string gk in new[] { "", "_ADDITIONAL_LIGHTS" })
                {
                    if (gk.Length > 0) Shader.EnableKeyword(gk);
                    foreach (var set in sets)
                    {
                        foreach (string k in new[] { "_XGLASS_FX", "_SCENECOLOR", "_NORMALMAP" }) m.DisableKeyword(k);
                        foreach (string k in set) m.EnableKeyword(k);
                        for (int p = 0; p < 2; p++)
                        {
                            total++;
                            if (!m.SetPass(p)) { bad++; Append(log, $"  shader pass {p} did NOT compile for [{gk}] [{string.Join(",", set)}]"); }
                        }
                    }
                    if (gk.Length > 0) Shader.DisableKeyword(gk);
                }
            }
            finally { EditorSettings.asyncShaderCompilation = prev; UnityEngine.Object.DestroyImmediate(m); }
            Append(log, $"shader compile check: {total - bad}/{total} pass/keyword combos OK");
        }

        static float Max(Material a, Material b, string prop)
        {
            float x = a != null && a.HasProperty(prop) ? a.GetFloat(prop) : 0f;
            float y = b != null && b.HasProperty(prop) ? b.GetFloat(prop) : 0f;
            return Mathf.Max(x, y);
        }

        static void RunSetup()
        {
            File.WriteAllText(SetupLog, "Glass single-pane setup " + DateTime.Now.ToString("s") + "\n");
            var shader = Shader.Find("Xenoarch/Glass");
            if (shader == null) { Append(SetupLog, "ABORT: shader Xenoarch/Glass not found"); return; }
            var probe = new Material(shader);
            bool hasPane = probe.HasProperty("_PaneMode");
            UnityEngine.Object.DestroyImmediate(probe);
            if (!hasPane) { Append(SetupLog, "ABORT: shader has no _PaneMode (not compiled yet?)"); return; }

            // 1. backups (new GUIDs); flush only these two materials if Unity holds unsaved edits
            var inner = AssetDatabase.LoadAssetAtPath<Material>(InnerMat);
            var outer = AssetDatabase.LoadAssetAtPath<Material>(OuterMat);
            if (inner == null || outer == null) { Append(SetupLog, "ABORT: legacy materials not found"); return; }
            AssetDatabase.SaveAssetIfDirty(inner);
            AssetDatabase.SaveAssetIfDirty(outer);
            if (!AssetDatabase.IsValidFolder(LegacyDir)) AssetDatabase.CreateFolder(MatDir, "Legacy Glass");
            foreach (var src in new[] { InnerMat, OuterMat })
            {
                string dst = LegacyDir + "/" + Path.GetFileName(src);
                if (AssetDatabase.LoadAssetAtPath<Material>(dst) != null) { Append(SetupLog, "backup exists, kept: " + dst); continue; }
                bool ok = AssetDatabase.CopyAsset(src, dst);
                Append(SetupLog, (ok ? "backed up: " : "BACKUP FAILED: ") + src + " -> " + dst);
            }

            // 2. audit -> default for Flip Outside Face
            float wind = RunAudit(SetupLog);
            float flip = wind < 0f ? 1f : 0f;
            Append(SetupLog, $"Flip Outside Face default = {flip} (winding outward value {wind:F3}; negative means the mesh winding faces inward)");

            // 2b. force-compile the shader variants now (a shader error would otherwise only show up when the glass first renders)
            CompileCheck(SetupLog, shader);

            // 3. material
            var mat = AssetDatabase.LoadAssetAtPath<Material>(NewMat);
            bool created = mat == null;
            if (created)
            {
                mat = new Material(shader) { name = "M_Plexstone_Glass" };
                // clear glass: almost no body, visible reflection on both faces
                mat.SetColor("_BaseColor", new Color(0.86f, 0.94f, 1f, 1f));
                mat.SetFloat("_Opacity", 0.03f);
                mat.SetFloat("_AbsorptionDensity", 3f);
                mat.SetFloat("_Thickness", 0.012f);
                mat.SetColor("_SpecColor", new Color(0.04f, 0.04f, 0.04f, 1f));
                mat.SetFloat("_Specular", 1f);
                mat.SetFloat("_Smoothness", 0.97f);
                mat.SetFloat("_ReflectionStrength", 1.3f);
                mat.SetFloat("_FresnelOpacity", 0.1f);
                mat.SetFloat("_FresnelPower", 5f);
                mat.SetFloat("_FresnelMin", 0f);
                mat.SetFloat("_FresnelMax", 1f);
                mat.SetFloat("_TintStrength", 2f);
                mat.SetFloat("_TintBody", 0.5f);
                mat.SetFloat("_LightClamp", 3f);
                mat.SetFloat("_ReflectionSource", 1f);          // gradient sky in Edit mode; live cabin / exterior cube in Play
                mat.SetFloat("_ReflectionMax", 2f);
                mat.SetFloat("_Cull", 0f);                      // double sided
                mat.SetFloat("_ZWrite", 0f);
                mat.SetFloat("_PaneMode", 1f);
                mat.SetFloat("_FlipOutsideFace", flip);
                mat.SetColor("_OutsideTint", Color.white);
                mat.SetColor("_InsideTint", Color.white);
                mat.SetFloat("_OutsideReflection", 1f);
                mat.SetFloat("_InsideReflection", 1f);
                // effect layers ON; peaks (Play) / Edit-mode look from Anthony's legacy materials where they were set
                mat.SetFloat("_FxEnabled", 1f); mat.EnableKeyword("_XGLASS_FX");
                mat.SetFloat("_UseSceneColor", 1f); mat.EnableKeyword("_SCENECOLOR");   // PC URP asset has Opaque Texture on
                mat.SetFloat("_EffectsIntensity", 1f);
                mat.SetFloat("_EffectEmission", outer.HasProperty("_EffectEmission") ? outer.GetFloat("_EffectEmission") : 0.3f);
                foreach (string p in new[] { "_Wetness", "_Cold", "_Dirt", "_Dust", "_Moisture", "_Heat", "_Scratches", "_Warp", "_Hud" })
                    if (mat.HasProperty(p)) mat.SetFloat(p, Max(inner, outer, p));
                mat.renderQueue = 3000;
                AssetDatabase.CreateAsset(mat, NewMat);
                Append(SetupLog, "created " + NewMat);
            }
            else Append(SetupLog, "M_Plexstone_Glass already exists, values kept");
            AssetDatabase.SaveAssets();
            string guid = AssetDatabase.AssetPathToGUID(NewMat);
            Append(SetupLog, "M_Plexstone_Glass guid=" + guid);

            // 4. prefab: Glass_Interior MeshRenderer material slot only (text edit of that one component block)
            string pf = File.ReadAllText(PrefabPath);
            int at = pf.IndexOf("--- !u!23 &" + InteriorRendererFileId, StringComparison.Ordinal);
            if (at < 0) { Append(SetupLog, "prefab: Glass_Interior MeshRenderer block not found; slot NOT assigned"); return; }
            int end = pf.IndexOf("\n--- ", at + 10, StringComparison.Ordinal);
            if (end < 0) end = pf.Length;
            string block = pf.Substring(at, end - at);
            int mi = block.IndexOf("m_Materials:", StringComparison.Ordinal);
            if (mi < 0) { Append(SetupLog, "prefab: m_Materials not found; slot NOT assigned"); return; }
            int ls = block.IndexOf("- {fileID:", mi, StringComparison.Ordinal);
            int le = block.IndexOf('\n', ls);
            string oldLine = block.Substring(ls, le - ls).TrimEnd('\r');
            string newLine = "- {fileID: 2100000, guid: " + guid + ", type: 2}";
            if (oldLine == newLine) { Append(SetupLog, "prefab slot already assigned"); return; }
            string nb = block.Substring(0, ls) + newLine + block.Substring(ls + oldLine.Length);
            File.WriteAllText(PrefabPath, pf.Substring(0, at) + nb + pf.Substring(end), new UTF8Encoding(false));
            AssetDatabase.ImportAsset(PrefabPath, ImportAssetOptions.ForceUpdate);
            Append(SetupLog, "prefab Glass_Interior slot: " + oldLine + "  ->  " + newLine);
            Append(SetupLog, "DONE");
        }
    }
}