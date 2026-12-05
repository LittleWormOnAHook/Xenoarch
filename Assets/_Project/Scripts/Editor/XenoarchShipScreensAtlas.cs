using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DMI.Xenoarch.Ship;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Ship screens atlas (Anthony t1103u/t1104u). Two triggered steps, both skipped in Play mode, both log to Logs/xenoarch_ship_screens.txt:
    ///   Temp/xenoarch_shipscreens_report.trigger : READ-ONLY inventory of every screen-looking renderer in Mark_1_StandMode (path, materials,
    ///       textures, UV bounds, nested-instance flag, and whether it would be converted or excluded and why). Writes nothing.
    ///   Temp/xenoarch_shipscreens_build.trigger  : imports the packed atlas PNG, creates/updates ShipScreens_Atlas.mat (Xenoarch/Lit Detail Full),
    ///       and in Mark_1_StandMode.prefab ONLY swaps the screen renderers' material slot to the atlas material and adds an AtlasScreenRegion to
    ///       each. Nothing else in the prefab is touched. Vendor materials, the FBX, Ship_Starter and everything else are left alone.
    /// The atlas PNG + ShipScreens_Atlas_Layout.json are produced beforehand by a packer script (static images at native resolution scaled to fit 4096).
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchShipScreensAtlas
    {
        const string ReportTrigger = "Temp/xenoarch_shipscreens_report.trigger";
        const string BuildTrigger = "Temp/xenoarch_shipscreens_build.trigger";
        const string GeomTrigger = "Temp/xenoarch_shipscreens_geom.trigger";
        const string GeomOut = "Logs/xenoarch_ship_screens_geom.json";
        const string RegionsTrigger = "Temp/xenoarch_shipscreens_regions.trigger";
        const string SourceDir = "Assets/_Project/Art/ShipScreens/Source";
        const string LogPath = "Logs/xenoarch_ship_screens.txt";
        const string PrefabPath = "Assets/_Project/Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab";
        const string Dir = "Assets/_Project/Materials/ShipScreens";
        const string AtlasPngPath = Dir + "/ShipScreens_Atlas.png";
        const string LayoutPath = Dir + "/ShipScreens_Atlas_Layout.json";
        const string MatPath = Dir + "/ShipScreens_Atlas.mat";
        const string ShaderName = "Xenoarch/Lit Detail Full";
        const string ShaderGuid = "9ec849e464da4f7fa81d559953ffb9a4";

        [Serializable] class Img { public string key, source, legacyImage, pathContains, objectName; public int srcW, srcH, x, y, w, h; public float smoothness; public float scaleVsDesign; }
        [Serializable] class Layout { public int atlasW, atlasH, gutter; public float scale; public Img[] images; }

        static double _next;
        static XenoarchShipScreensAtlas()
        {
            EditorApplication.update += Poll;
            EditorApplication.delayCall += TryRun;
        }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            TryRun();
        }

        static void TryRun()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (File.Exists(RegionsTrigger))
            {
                File.Delete(RegionsTrigger);
                try { RunRegions(); } catch (Exception e) { Append("REGIONS EXCEPTION " + e); Debug.LogError("[ShipScreens] " + e); }
                return;
            }
            if (File.Exists(GeomTrigger))
            {
                File.Delete(GeomTrigger);
                try { RunGeom(); } catch (Exception e) { Append("GEOM EXCEPTION " + e); Debug.LogError("[ShipScreens] " + e); }
                return;
            }
            bool rep = File.Exists(ReportTrigger), build = File.Exists(BuildTrigger);
            if (!rep && !build) return;
            if (rep) File.Delete(ReportTrigger);
            if (build) File.Delete(BuildTrigger);
            try { Run(build); }
            catch (Exception e) { Append("EXCEPTION " + e); Debug.LogError("[ShipScreens] " + e); }
        }

        static readonly StringBuilder Sb = new StringBuilder();
        static void L(string s) { Sb.AppendLine(s); }
        static void Append(string s) { try { Directory.CreateDirectory("Logs"); File.AppendAllText(LogPath, s + "\n"); } catch { } }
        static void Flush() { try { Directory.CreateDirectory("Logs"); File.AppendAllText(LogPath, Sb.ToString()); } catch { } Sb.Clear(); }

        static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        static bool LiveBoundName(string n) => n == "Screen_1" || n == "Screen_2" || n == "Screen_3" || n == "Screen_4";

        // Screen-looking material names (inventory). Conversion uses the layout keys instead.
        static bool LooksLikeScreenMat(string n) =>
            n.IndexOf("Screen", StringComparison.OrdinalIgnoreCase) >= 0 || n.StartsWith("Computer_0", StringComparison.Ordinal)
            || n.StartsWith("HUD_", StringComparison.Ordinal) || n.IndexOf("Display", StringComparison.OrdinalIgnoreCase) >= 0;

        static string TexName(Material m, string prop) => m != null && m.HasProperty(prop) && m.GetTexture(prop) != null ? m.GetTexture(prop).name : "-";

        static bool UvBounds(MeshFilter mf, int slot, out Vector2 min, out Vector2 max, out string note)
        {
            min = max = Vector2.zero; note = "";
            var mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null) { note = "no mesh"; return false; }
            var uvs = new List<Vector2>();
            try { mesh.GetUVs(0, uvs); } catch (Exception e) { note = "uv read failed: " + e.Message; return false; }
            if (uvs.Count == 0) { note = "no UV0"; return false; }
            int[] idx = null;
            if (slot >= 0 && slot < mesh.subMeshCount) idx = mesh.GetIndices(slot);
            min = new Vector2(float.MaxValue, float.MaxValue); max = new Vector2(float.MinValue, float.MinValue);
            if (idx != null && idx.Length > 0) { foreach (int i in idx) { var u = uvs[i]; min = Vector2.Min(min, u); max = Vector2.Max(max, u); } }
            else foreach (var u in uvs) { min = Vector2.Min(min, u); max = Vector2.Max(max, u); }
            note = $"submesh {(slot < mesh.subMeshCount ? slot : -1)}/{mesh.subMeshCount}, {uvs.Count} verts, readable={mesh.isReadable}";
            return true;
        }

        static bool UvInUnitBox(Vector2 min, Vector2 max) =>
            min.x >= -0.001f && min.y >= -0.001f && max.x <= 1.001f && max.y <= 1.001f;


        // READ-ONLY: per converted screen, the mesh UV layout and the real world size along U and V, so mockups can be authored at the right aspect/shape.
        static void RunGeom()
        {
            var contents = PrefabUtility.LoadPrefabContents(PrefabPath);
            if (contents == null) { Append("GEOM FAILED load"); return; }
            try
            {
                var sb = new StringBuilder();
                sb.Append("[");
                bool first = true;
                var rootInv = contents.transform.worldToLocalMatrix;
                foreach (var reg in contents.GetComponentsInChildren<AtlasScreenRegion>(true))
                {
                    var r = reg.GetComponent<MeshRenderer>();
                    var mf = reg.GetComponent<MeshFilter>();
                    var mesh = mf != null ? mf.sharedMesh : null;
                    if (mesh == null) continue;
                    var uvs = new List<Vector2>(); mesh.GetUVs(0, uvs);
                    var verts = mesh.vertices; var tris = mesh.GetIndices(Mathf.Clamp(reg.materialSlot, 0, mesh.subMeshCount - 1));
                    var t = reg.transform;
                    // world length per unit U and per unit V: average |dP/du|, |dP/dv| over triangles (affine UV map per triangle)
                    double sumU = 0, sumV = 0, wsum = 0, area = 0;
                    Vector3 nrm = Vector3.zero;
                    for (int i = 0; i + 2 < tris.Length; i += 3)
                    {
                        int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                        Vector3 pa = t.TransformPoint(verts[a]), pb = t.TransformPoint(verts[b]), pc = t.TransformPoint(verts[c]);
                        Vector2 ua = uvs[a], ub = uvs[b], uc = uvs[c];
                        Vector3 e1 = pb - pa, e2 = pc - pa; Vector2 d1 = ub - ua, d2 = uc - ua;
                        float det = d1.x * d2.y - d1.y * d2.x;
                        float ar = Vector3.Cross(e1, e2).magnitude * 0.5f;
                        nrm += Vector3.Cross(e1, e2);
                        if (Mathf.Abs(det) < 1e-9f || ar < 1e-12f) continue;
                        Vector3 dPdu = (e1 * d2.y - e2 * d1.y) / det;
                        Vector3 dPdv = (e2 * d1.x - e1 * d2.x) / det;
                        sumU += dPdu.magnitude * ar; sumV += dPdv.magnitude * ar; wsum += ar; area += ar;
                    }
                    double mu = wsum > 0 ? sumU / wsum : 0, mv = wsum > 0 ? sumV / wsum : 0;
                    var wc = rootInv.MultiplyPoint3x4(r.bounds.center);
                    var wn = rootInv.MultiplyVector(nrm.normalized);
                    if (!first) sb.Append(","); first = false;
                    sb.Append("\n{\"path\":\"").Append(PathOf(t).Replace("\\", "/").Replace("\"", "'")).Append("\"");
                    sb.Append(",\"image\":\"").Append(reg.imageName).Append("\"");
                    sb.Append(",\"mesh\":\"").Append(mesh.name).Append("\"");
                    sb.Append(",\"worldPerU\":").Append(mu.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture));
                    sb.Append(",\"worldPerV\":").Append(mv.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture));
                    sb.Append(",\"meshArea\":").Append(area.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture));
                    sb.Append(",\"centerInShip\":[").Append(wc.x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(",").Append(wc.y.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(",").Append(wc.z.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append("]");
                    sb.Append(",\"normalInShip\":[").Append(wn.x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(",").Append(wn.y.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(",").Append(wn.z.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append("]");
                    sb.Append(",\"verts\":").Append(verts.Length).Append(",\"tris\":").Append(tris.Length / 3);
                    sb.Append(",\"uv\":[");
                    for (int i = 0; i < uvs.Count; i++) { if (i > 0) sb.Append(","); sb.Append(uvs[i].x.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)).Append(",").Append(uvs[i].y.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)); }
                    sb.Append("],\"idx\":[");
                    for (int i = 0; i < tris.Length; i++) { if (i > 0) sb.Append(","); sb.Append(tris[i]); }
                    sb.Append("]}");
                }
                foreach (var r in contents.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (!LiveBoundName(r.name)) continue;
                    if (r.GetComponent<AtlasScreenRegion>() != null) continue;
                    var mf = r.GetComponent<MeshFilter>();
                    var mesh = mf != null ? mf.sharedMesh : null;
                    if (mesh == null) continue;
                    var uvs = new List<Vector2>(); mesh.GetUVs(0, uvs);
                    var verts = mesh.vertices; var tris = mesh.GetIndices(0);
                    var t = r.transform;
                    double sumU = 0, sumV = 0, wsum = 0, area = 0;
                    Vector3 nrm = Vector3.zero;
                    for (int i = 0; i + 2 < tris.Length; i += 3)
                    {
                        int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                        Vector3 pa = t.TransformPoint(verts[a]), pb = t.TransformPoint(verts[b]), pc = t.TransformPoint(verts[c]);
                        Vector2 ua = uvs[a], ub = uvs[b], uc = uvs[c];
                        Vector3 e1 = pb - pa, e2 = pc - pa; Vector2 d1 = ub - ua, d2 = uc - ua;
                        float det = d1.x * d2.y - d1.y * d2.x;
                        float ar = Vector3.Cross(e1, e2).magnitude * 0.5f;
                        nrm += Vector3.Cross(e1, e2);
                        if (Mathf.Abs(det) < 1e-9f || ar < 1e-12f) continue;
                        Vector3 dPdu = (e1 * d2.y - e2 * d1.y) / det;
                        Vector3 dPdv = (e2 * d1.x - e1 * d2.x) / det;
                        sumU += dPdu.magnitude * ar; sumV += dPdv.magnitude * ar; wsum += ar; area += ar;
                    }
                    double mu = wsum > 0 ? sumU / wsum : 0, mv = wsum > 0 ? sumV / wsum : 0;
                    var wc = rootInv.MultiplyPoint3x4(r.bounds.center);
                    var wn = rootInv.MultiplyVector(nrm.normalized);
                    if (!first) sb.Append(","); first = false;
                    sb.Append("\n{\"path\":\"").Append(PathOf(t).Replace("\\", "/").Replace("\"", "'")).Append("\"");
                    sb.Append(",\"image\":\"").Append(r.name).Append("\"");
                    sb.Append(",\"mesh\":\"").Append(mesh.name).Append("\"");
                    sb.Append(",\"worldPerU\":").Append(mu.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture));
                    sb.Append(",\"worldPerV\":").Append(mv.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture));
                    sb.Append(",\"meshArea\":").Append(area.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture));
                    sb.Append(",\"centerInShip\":[").Append(wc.x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(",").Append(wc.y.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(",").Append(wc.z.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append("]");
                    sb.Append(",\"normalInShip\":[").Append(wn.x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(",").Append(wn.y.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append(",").Append(wn.z.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append("]");
                    sb.Append(",\"verts\":").Append(verts.Length).Append(",\"tris\":").Append(tris.Length / 3);
                    sb.Append(",\"uv\":[");
                    for (int i = 0; i < uvs.Count; i++) { if (i > 0) sb.Append(","); sb.Append(uvs[i].x.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)).Append(",").Append(uvs[i].y.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)); }
                    sb.Append("],\"idx\":[");
                    for (int i = 0; i < tris.Length; i++) { if (i > 0) sb.Append(","); sb.Append(tris[i]); }
                    sb.Append("]}");
                }
                sb.Append("\n]");
                Directory.CreateDirectory("Logs");
                File.WriteAllText(GeomOut, sb.ToString());
                Append("GEOM written " + GeomOut);
            }
            finally { PrefabUtility.UnloadPrefabContents(contents); }
        }
        // v2 (Anthony t1108u): new designs. Re-imports the rebuilt atlas PNG, sets import settings on the Source/ PNGs, and in Mark_1_StandMode updates ONLY
        // AtlasScreenRegion data, restores any slot that lost the atlas material, and adds idle tiles + regions on Screen_1..4.
        static void RunRegions()
        {
            Sb.Clear();
            L($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ship screens REGIONS v2 ====");
            var layout = JsonUtility.FromJson<Layout>(File.ReadAllText(LayoutPath));
            L($"layout: {layout.atlasW}x{layout.atlasH}, {layout.images.Length} tiles, gutter {layout.gutter}, multiplier {layout.scale}");
            // Source PNGs: atlas input only (never referenced at runtime): no mips, uncompressed, small footprint.
            foreach (var im in layout.images)
            {
                if (!File.Exists(im.source)) { L("MISSING source " + im.source); continue; }
                AssetDatabase.ImportAsset(im.source, ImportAssetOptions.ForceSynchronousImport);
                var si = AssetImporter.GetAtPath(im.source) as TextureImporter;
                if (si == null) continue;
                si.textureType = TextureImporterType.Default; si.sRGBTexture = true; si.alphaSource = TextureImporterAlphaSource.None;
                si.mipmapEnabled = false; si.streamingMipmaps = false; si.isReadable = false; si.wrapMode = TextureWrapMode.Clamp;
                si.npotScale = TextureImporterNPOTScale.None; si.maxTextureSize = 2048; si.textureCompression = TextureImporterCompression.Uncompressed;
                si.SaveAndReimport();
            }
            AssetDatabase.ImportAsset(AtlasPngPath, ImportAssetOptions.ForceSynchronousImport);
            var imp = (TextureImporter)AssetImporter.GetAtPath(AtlasPngPath);
            imp.textureType = TextureImporterType.Default; imp.sRGBTexture = true; imp.alphaSource = TextureImporterAlphaSource.None; imp.alphaIsTransparency = false;
            imp.mipmapEnabled = true; imp.streamingMipmaps = false; imp.isReadable = false; imp.wrapMode = TextureWrapMode.Clamp; imp.filterMode = FilterMode.Trilinear;
            imp.anisoLevel = 8; imp.npotScale = TextureImporterNPOTScale.None; imp.maxTextureSize = 4096;
            imp.textureCompression = TextureImporterCompression.CompressedHQ; imp.crunchedCompression = false;
            imp.SaveAndReimport();
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(AtlasPngPath);
            L($"atlas texture: {tex.width}x{tex.height} format={tex.format} mips={tex.mipmapCount} runtimeMem={UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(tex) / 1048576.0:0.0} MB");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
            if (mat != null && mat.GetTexture("_BaseMap") != tex)
            {
                mat.SetTexture("_BaseMap", tex); mat.SetTexture("_MainTex", tex); mat.SetTexture("_EmissionMap", tex);
                EditorUtility.SetDirty(mat); AssetDatabase.SaveAssets(); L("material texture re-linked");
            }
            else L("material still references the atlas texture: " + (mat != null));

            var contents = PrefabUtility.LoadPrefabContents(PrefabPath);
            if (contents == null) { L("FAILED load prefab"); Flush(); return; }
            try
            {
                int n = 0, bad = 0;
                foreach (var reg in contents.GetComponentsInChildren<AtlasScreenRegion>(true))
                {
                    string path = PathOf(reg.transform);
                    string cur = reg.imageName ?? "";
                    Img pick = null;
                    foreach (var im in layout.images)
                    {
                        bool nameOk = im.legacyImage == cur || Path.GetFileName(im.source) == cur;
                        if (!nameOk) continue;
                        if (!string.IsNullOrEmpty(im.pathContains)) { if (path.Contains(im.pathContains)) { pick = im; break; } }
                        else if (pick == null) pick = im;
                    }
                    if (pick == null) { L("NO TILE for " + path + " (imageName=" + cur + ")"); bad++; continue; }
                    // world aspect of this mesh (area-weighted over the submesh) for the deviation check
                    float aspect = 0f;
                    var mf = reg.GetComponent<MeshFilter>(); var mesh = mf != null ? mf.sharedMesh : null;
                    if (mesh != null)
                    {
                        var uvs = new List<Vector2>(); mesh.GetUVs(0, uvs); var verts = mesh.vertices; var tris = mesh.GetIndices(Mathf.Clamp(reg.materialSlot, 0, mesh.subMeshCount - 1));
                        double sU = 0, sV = 0, ws = 0; var t = reg.transform;
                        for (int i = 0; i + 2 < tris.Length; i += 3)
                        {
                            int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                            Vector3 pa = t.TransformPoint(verts[a]), pb = t.TransformPoint(verts[b]), pc = t.TransformPoint(verts[c]);
                            Vector2 d1 = uvs[b] - uvs[a], d2 = uvs[c] - uvs[a]; Vector3 e1 = pb - pa, e2 = pc - pa;
                            float det = d1.x * d2.y - d1.y * d2.x; float ar = Vector3.Cross(e1, e2).magnitude * 0.5f;
                            if (Mathf.Abs(det) < 1e-9f || ar < 1e-12f) continue;
                            sU += ((e1 * d2.y - e2 * d1.y) / det).magnitude * ar; sV += ((e2 * d1.x - e1 * d2.x) / det).magnitude * ar; ws += ar;
                        }
                        if (ws > 0 && sV > 0) aspect = (float)(sU / sV);
                    }
                    float tileAspect = pick.w / (float)pick.h;
                    reg.regionSt = new Vector4(pick.w / (float)layout.atlasW, pick.h / (float)layout.atlasH, pick.x / (float)layout.atlasW, pick.y / (float)layout.atlasH);
                    reg.imageName = Path.GetFileName(pick.source);
                    reg.smoothnessScale = Mathf.Clamp01(pick.smoothness);
                    reg.brightness = 1f;
                    EditorUtility.SetDirty(reg);
                    n++;
                    L($"  {path} [{cur}] -> {pick.key} tile {pick.w}x{pick.h} at ({pick.x},{pick.y}) tileAspect={tileAspect:0.000} meshAspect={aspect:0.000} dev={(aspect > 0 ? (tileAspect / aspect - 1f) * 100f : 0f):+0.0;-0.0}%");
                }
                L($"updated {n} regions, {bad} unmapped");

                // Fix any converted screen whose slot is no longer the atlas material (two consoles had been left on the shuttle/rover atlases).
                int fixedMats = 0;
                foreach (var reg in contents.GetComponentsInChildren<AtlasScreenRegion>(true))
                {
                    var rr = reg.GetComponent<MeshRenderer>();
                    if (rr == null || mat == null) continue;
                    var mats = rr.sharedMaterials;
                    if (reg.materialSlot < 0 || reg.materialSlot >= mats.Length) continue;
                    if (mats[reg.materialSlot] != null && mats[reg.materialSlot].name == mat.name) continue;
                    string was = mats[reg.materialSlot] != null ? mats[reg.materialSlot].name : "null";
                    mats[reg.materialSlot] = mat;
                    rr.sharedMaterials = mats;
                    EditorUtility.SetDirty(rr);
                    fixedMats++;
                    L($"  FIXED MATERIAL {PathOf(rr.transform)} was {was} -> {mat.name}");
                }
                L($"fixed {fixedMats} off-atlas material slot(s)");

                // Helm idle faces Screen_1..4: same atlas + region, live scripts take over at runtime and restore this material on unbind.
                int helm = 0, helmBad = 0;
                foreach (var r in contents.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (!LiveBoundName(r.name)) continue;
                    Img pick = null;
                    foreach (var im in layout.images)
                    {
                        if (im.objectName == r.name || im.key == "Helm_" + r.name || Path.GetFileNameWithoutExtension(im.source ?? "") == "Helm_" + r.name)
                        { pick = im; break; }
                    }
                    if (pick == null) { L("NO HELM TILE for " + PathOf(r.transform)); helmBad++; continue; }
                    var mats = r.sharedMaterials;
                    int slot = 0;
                    if (mats.Length == 0) { L("NO SLOT " + PathOf(r.transform)); helmBad++; continue; }
                    mats[slot] = mat;
                    r.sharedMaterials = mats;
                    var comp = r.GetComponent<AtlasScreenRegion>() ?? r.gameObject.AddComponent<AtlasScreenRegion>();
                    comp.atlasMaterialName = mat.name;
                    comp.materialSlot = slot;
                    comp.regionSt = new Vector4(pick.w / (float)layout.atlasW, pick.h / (float)layout.atlasH, pick.x / (float)layout.atlasW, pick.y / (float)layout.atlasH);
                    comp.imageName = Path.GetFileName(pick.source);
                    comp.smoothnessScale = Mathf.Clamp01(pick.smoothness);
                    comp.brightness = 1f;
                    EditorUtility.SetDirty(r);
                    EditorUtility.SetDirty(comp);
                    helm++;
                    L($"  HELM {PathOf(r.transform)} -> {pick.key} tile {pick.w}x{pick.h} at ({pick.x},{pick.y})");
                }
                L($"helm idle applied {helm}, {helmBad} unmapped");

                if (bad == 0 && helmBad == 0) { PrefabUtility.SaveAsPrefabAsset(contents, PrefabPath); L("saved " + PrefabPath); }
                else L("NOT saved (unmapped regions)");
            }
            finally { PrefabUtility.UnloadPrefabContents(contents); }
            Flush();
            Debug.Log("[ShipScreens] regions v2 done, see " + LogPath);
        }

        static void Run(bool build)
        {
            Sb.Clear();
            L($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ship screens {(build ? "BUILD" : "REPORT (read-only)")} ====");
            string layoutText = File.Exists(LayoutPath) ? File.ReadAllText(LayoutPath) : null;
            var layout = layoutText != null ? JsonUtility.FromJson<Layout>(layoutText) : null;
            var byKey = new Dictionary<string, Img>();
            if (layout != null) foreach (var im in layout.images) byKey[im.key] = im;
            L($"layout: {(layout != null ? $"{layout.atlasW}x{layout.atlasH}, {layout.images.Length} images, scale {layout.scale}, gutter {layout.gutter}" : "MISSING")}");

            Material atlasMat = null;
            if (build)
            {
                if (layout == null || !File.Exists(AtlasPngPath)) { L("FAILED: atlas PNG or layout missing"); Flush(); return; }
                AssetDatabase.ImportAsset(AtlasPngPath, ImportAssetOptions.ForceSynchronousImport);
                var imp = (TextureImporter)AssetImporter.GetAtPath(AtlasPngPath);
                imp.textureType = TextureImporterType.Default;
                imp.sRGBTexture = true;
                imp.alphaSource = TextureImporterAlphaSource.None;
                imp.alphaIsTransparency = false;
                imp.mipmapEnabled = true;
                imp.streamingMipmaps = false;
                imp.isReadable = false;
                imp.wrapMode = TextureWrapMode.Clamp;
                imp.filterMode = FilterMode.Trilinear;
                imp.anisoLevel = 8;
                imp.npotScale = TextureImporterNPOTScale.None;
                imp.maxTextureSize = 4096;
                imp.textureCompression = TextureImporterCompression.CompressedHQ;
                imp.crunchedCompression = false;
                imp.SaveAndReimport();
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(AtlasPngPath);
                L($"atlas texture: {tex.width}x{tex.height} format={tex.format} mips={tex.mipmapCount} runtimeMem={UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(tex) / 1048576.0:0.0} MB (editor, platform-compressed)");

                var shader = Shader.Find(ShaderName) ?? AssetDatabase.LoadAssetAtPath<Shader>(AssetDatabase.GUIDToAssetPath(ShaderGuid));
                if (shader == null) { L("FAILED: shader " + ShaderName + " not found"); Flush(); return; }
                atlasMat = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
                bool created = atlasMat == null;
                if (created) { atlasMat = new Material(shader) { name = "ShipScreens_Atlas" }; AssetDatabase.CreateAsset(atlasMat, MatPath); }
                atlasMat.shader = shader;
                if (created)
                {
                    atlasMat.SetColor("_BaseColor", Color.white);
                    atlasMat.SetColor("_Color", Color.white);
                    atlasMat.SetColor("_EmissionColor", new Color(2f, 2f, 2f, 1f));   // the vendor screens used (2,2,2)
                    atlasMat.SetFloat("_XEmissionIntensity", 1f);
                    atlasMat.SetFloat("_Smoothness", 1f);                              // master; per-screen AtlasScreenRegion.smoothnessScale restores the matte ones
                    atlasMat.SetFloat("_Metallic", 0f);
                    atlasMat.SetFloat("_Surface", 0f);
                    atlasMat.SetFloat("_Cull", 2f);
                    atlasMat.EnableKeyword("_EMISSION");
                    atlasMat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                }
                atlasMat.SetTexture("_BaseMap", tex);
                atlasMat.SetTexture("_MainTex", tex);
                atlasMat.SetTexture("_EmissionMap", tex);
                foreach (var n in new[] { "_BaseMap", "_MainTex", "_EmissionMap" }) { atlasMat.SetTextureScale(n, Vector2.one); atlasMat.SetTextureOffset(n, Vector2.zero); }
                EditorUtility.SetDirty(atlasMat);
                AssetDatabase.SaveAssets();
                L($"material {(created ? "created" : "updated")}: {MatPath} (shader {atlasMat.shader.name})");
            }

            var contents = PrefabUtility.LoadPrefabContents(PrefabPath);
            if (contents == null) { L("FAILED: cannot load " + PrefabPath); Flush(); return; }
            try
            {
                int total = 0, screenish = 0, converted = 0, excluded = 0, nestedConverted = 0;
                var matsBefore = new HashSet<string>();
                var matsAfter = new HashSet<string>();
                var reasons = new List<string>();
                var perMat = new SortedDictionary<string, int>();
                var keptTex = new HashSet<Texture>();
                foreach (var r in contents.GetComponentsInChildren<MeshRenderer>(true))
                {
                    total++;
                    var mats = r.sharedMaterials;
                    bool any = false;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        var m = mats[i];
                        if (m == null) continue;
                        bool inLayout = byKey.ContainsKey(m.name);
                        bool vendorPath = AssetDatabase.GetAssetPath(m).Replace('\\', '/').Contains("/Meshes/Materials/");
                        if (!(inLayout || LooksLikeScreenMat(m.name))) continue;
                        if (m.name.StartsWith("ShuttleDash_") || m.name.StartsWith("RoverDisplays_")) continue;
                        any = true;
                        screenish++;
                        matsBefore.Add(m.name);
                        bool nested = PrefabUtility.IsPartOfPrefabInstance(r.gameObject);
                        string kind = LiveBoundName(r.name) ? "LIVE (bound at runtime by HelmAuxDisplays/CockpitFtlDisplays via name Screen_1..4)" : "static";
                        UvBounds(r.GetComponent<MeshFilter>(), i, out var umin, out var umax, out var unote);
                        string line = $"{PathOf(r.transform)} [slot {i}] mat={m.name} shader={m.shader.name} base={TexName(m, "_BaseMap")} emis={TexName(m, "_EmissionMap")} surface={(m.HasProperty("_Surface") ? m.GetFloat("_Surface") : -1)} smooth={(m.HasProperty("_Smoothness") ? m.GetFloat("_Smoothness") : -1):0.###} UV[{umin.x:0.###}..{umax.x:0.###}, {umin.y:0.###}..{umax.y:0.###}] ({unote}) nestedInstance={nested} {kind}";
                        string decision;
                        if (!inLayout) decision = "EXCLUDED (not an opaque static screen image: " + (m.HasProperty("_Surface") && m.GetFloat("_Surface") > 0.5f ? "transparent" : "has detail layer / other look") + ")";
                        else if (!vendorPath) decision = "EXCLUDED (material is not the vendor one in /Meshes/Materials)";
                        else if (LiveBoundName(r.name)) decision = "EXCLUDED (live screen, keeps its runtime RT material)";
                        else if (!UvInUnitBox(umin, umax)) decision = "EXCLUDED (UVs outside 0-1)";
                        else if (mats.Length != 1) decision = "EXCLUDED (multi-slot renderer)";
                        else decision = "CONVERT -> region " + m.name;
                        L("  " + line + "  => " + decision);
                        if (decision.StartsWith("CONVERT"))
                        {
                            var im = byKey[m.name];
                            perMat[m.name] = perMat.TryGetValue(m.name, out var c) ? c + 1 : 1;
                            if (build)
                            {
                                mats[i] = atlasMat;
                                r.sharedMaterials = mats;
                                var comp = r.GetComponent<AtlasScreenRegion>() ?? r.gameObject.AddComponent<AtlasScreenRegion>();
                                comp.atlasMaterialName = atlasMat.name;
                                comp.materialSlot = i;
                                comp.regionSt = new Vector4(im.w / (float)layout.atlasW, im.h / (float)layout.atlasH, im.x / (float)layout.atlasW, im.y / (float)layout.atlasH);
                                comp.imageName = Path.GetFileName(im.source);
                                comp.brightness = 1f;
                                comp.smoothnessScale = Mathf.Clamp01(im.smoothness);
                                EditorUtility.SetDirty(comp);
                            }
                            converted++;
                            if (nested) nestedConverted++;
                        }
                        else
                        {
                            excluded++; reasons.Add(PathOf(r.transform) + " -> " + decision);
                            matsAfter.Add(m.name);
                        }
                    }
                    if (!any) continue;
                }
                L($"summary: renderers scanned={total}, screen-material slots={screenish}, converted={converted} (nested-instance overrides={nestedConverted}), excluded={excluded}");
                foreach (var kv in perMat) L($"  converted {kv.Value} x {kv.Key}");
                L("distinct screen materials BEFORE (this prefab, incl. excluded): " + matsBefore.Count + " -> " + string.Join(", ", matsBefore));
                matsAfter.Add("ShipScreens_Atlas");
                L("distinct screen materials AFTER: " + matsAfter.Count + " -> " + string.Join(", ", matsAfter) + (build ? "" : "  (projected; includes live Screen_1..4 materials as excluded)"));
                if (build)
                {
                    PrefabUtility.SaveAsPrefabAsset(contents, PrefabPath);
                    L("saved " + PrefabPath);
                }
                else L("report only: nothing written");
            }
            finally { PrefabUtility.UnloadPrefabContents(contents); }
            Flush();
            Debug.Log("[ShipScreens] done, see " + LogPath);
        }
    }
}

