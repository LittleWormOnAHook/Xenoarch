using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Removes the console's built-in screen-well triangles that sit coplanar under the live helm screens (Anthony, voice call 12:37 PM).
    /// Triggers (all skipped in Play / while compiling), report Logs/xenoarch_screenfaces.txt:
    ///   Temp/xenoarch_screenfaces_report.trigger : DRY RUN. Lists the triangles that would be removed. Writes nothing.
    ///   Temp/xenoarch_screenfaces_apply.trigger  : builds Assets/_Project/Models/Generated/Cockpit_Tech_01_NoScreens.asset (a copy of the
    ///       FBX mesh minus those triangles; every other triangle, submesh slot, UV, normal, tangent and colour is kept) and assigns it to
    ///       Cockpit_Tech_01's MeshFilter (and MeshCollider if it uses the same mesh) in Mark_1_StandMode.prefab. The FBX is never edited.
    ///   Temp/xenoarch_screenfaces_scenediff.trigger : saves a COPY of each open scene into _AgentBackups and diffs it against the file on disk,
    ///       so pending unsaved scene changes can be listed. Never saves the real scene.
    /// Screen_1..Screen_4, Screen_A/C and HUD_* are not touched.
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchCockpitScreenFaces
    {
        const string ReportTrigger = "Temp/xenoarch_screenfaces_report.trigger";
        const string ApplyTrigger = "Temp/xenoarch_screenfaces_apply.trigger";
        const string DiffTrigger = "Temp/xenoarch_screenfaces_scenediff.trigger";
        const string LogPath = "Logs/xenoarch_screenfaces.txt";
        const string PrefabPath = "Assets/_Project/Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab";
        const string ConsolePath = "Mark_1_StandMode/_Props/P_Cockpit_Tech_02/Cockpit_Tech_01";
        const string OutDir = "Assets/_Project/Models/Generated";
        const string OutAsset = OutDir + "/Cockpit_Tech_01_NoScreens.asset";
        const float PlaneTolM = 0.005f;      // 5 mm
        const float NormalDot = 0.97f;
        const float FootprintMargin = 0.03f;

        static double _next;
        static XenoarchCockpitScreenFaces()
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
            string mode = null;
            if (File.Exists(ReportTrigger)) { File.Delete(ReportTrigger); mode = "report"; }
            else if (File.Exists(ApplyTrigger)) { File.Delete(ApplyTrigger); mode = "apply"; }
            else if (File.Exists(DiffTrigger)) { File.Delete(DiffTrigger); mode = "diff"; }
            if (mode == null) return;
            try
            {
                if (mode == "diff") RunDiff();
                else Run(mode == "apply");
            }
            catch (Exception e)
            {
                Directory.CreateDirectory("Logs");
                File.WriteAllText(LogPath, "EXCEPTION " + e);
                Debug.LogError("[ScreenFaces] " + e);
            }
        }

        static readonly StringBuilder Sb = new StringBuilder();
        static void L(string s) { Sb.AppendLine(s); }
        static string V3(Vector3 v) => string.Format("({0:F4}, {1:F4}, {2:F4})", v.x, v.y, v.z);

        static Transform Find(Transform root, string path)
        {
            // path starts with the root's own name
            var parts = path.Split('/');
            if (root.name != parts[0]) return null;
            var t = root;
            for (int i = 1; i < parts.Length; i++) { t = t.Find(parts[i]); if (t == null) return null; }
            return t;
        }

        struct Plane3
        {
            public Vector3 c, n, u, v;
            public float minU, maxU, minV, maxV;
        }

        static bool BuildPlane(Transform screen, out Plane3 p)
        {
            p = default;
            var mf = screen.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null || !mesh.isReadable) return false;
            var lv = mesh.vertices;
            var w = new Vector3[lv.Length];
            for (int i = 0; i < lv.Length; i++) w[i] = screen.TransformPoint(lv[i]);
            var tris = mesh.triangles;
            Vector3 n = Vector3.zero;
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                var a = w[tris[i]]; var b = w[tris[i + 1]]; var d = w[tris[i + 2]];
                n += Vector3.Cross(b - a, d - a);
            }
            if (n.sqrMagnitude < 1e-12f) return false;
            n.Normalize();
            Vector3 c = Vector3.zero;
            for (int i = 0; i < w.Length; i++) c += w[i];
            c /= w.Length;
            var vAxis = Vector3.ProjectOnPlane(Vector3.up, n);
            if (vAxis.sqrMagnitude < 1e-6f) vAxis = Vector3.ProjectOnPlane(Vector3.right, n);
            vAxis.Normalize();
            var uAxis = Vector3.Cross(vAxis, n).normalized;
            float minU = 1e9f, maxU = -1e9f, minV = 1e9f, maxV = -1e9f;
            for (int i = 0; i < w.Length; i++)
            {
                float u = Vector3.Dot(w[i] - c, uAxis), v = Vector3.Dot(w[i] - c, vAxis);
                if (u < minU) minU = u; if (u > maxU) maxU = u;
                if (v < minV) minV = v; if (v > maxV) maxV = v;
            }
            p = new Plane3 { c = c, n = n, u = uAxis, v = vAxis, minU = minU, maxU = maxU, minV = minV, maxV = maxV };
            return true;
        }

        static void Run(bool apply)
        {
            Sb.Length = 0;
            L("Cockpit screen-well face removal  " + (apply ? "APPLY" : "DRY RUN") + "  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            var root = PrefabUtility.LoadPrefabContents(PrefabPath);
            bool save = false;
            try
            {
                var console = Find(root.transform, ConsolePath);
                if (console == null) { L("ERROR: " + ConsolePath + " not found."); return; }
                var mf = console.GetComponent<MeshFilter>();
                var srcMesh = mf != null ? mf.sharedMesh : null;
                if (srcMesh == null) { L("ERROR: no mesh on console."); return; }
                L("Console mesh: " + srcMesh.name + "  asset=" + AssetDatabase.GetAssetPath(srcMesh) + "  readable=" + srcMesh.isReadable
                  + "  verts=" + srcMesh.vertexCount + "  submeshes=" + srcMesh.subMeshCount);
                if (!srcMesh.isReadable) { L("ERROR: mesh not readable."); return; }
                var rend = console.GetComponent<MeshRenderer>();
                var mats = rend != null ? rend.sharedMaterials : new Material[0];
                var mc = console.GetComponent<MeshCollider>();
                L("MeshCollider on console: " + (mc != null ? ("yes, mesh=" + (mc.sharedMesh != null ? mc.sharedMesh.name : "null") + " enabled=" + mc.enabled) : "none"));

                var verts = srcMesh.vertices;
                var worldV = new Vector3[verts.Length];
                for (int i = 0; i < verts.Length; i++) worldV[i] = console.TransformPoint(verts[i]);

                int sub = srcMesh.subMeshCount;
                var subTris = new List<int[]>(sub);
                for (int s = 0; s < sub; s++) subTris.Add(srcMesh.GetTriangles(s));
                var remove = new List<HashSet<int>>(sub);   // triangle indices (start offset / 3) per submesh
                for (int s = 0; s < sub; s++) remove.Add(new HashSet<int>());
                for (int s = 0; s < sub; s++)
                    L(string.Format("  submesh {0}: {1} tris  mat={2}", s, subTris[s].Length / 3, s < mats.Length && mats[s] != null ? mats[s].name : "?"));

                var names = new[] { "Screen_1", "Screen_2", "Screen_3", "Screen_4" };
                int totalRemoved = 0;
                var claimed = new HashSet<long>();
                foreach (var nm in names)
                {
                    var st = console.Find(nm);
                    L("");
                    L("---- " + nm + " ----");
                    if (st == null) { L("  not found"); continue; }
                    if (!BuildPlane(st, out var pl)) { L("  could not build plane"); continue; }
                    L("  plane center=" + V3(pl.c) + " normal=" + V3(pl.n) + string.Format("  footprint U[{0:F3}..{1:F3}] V[{2:F3}..{3:F3}]", pl.minU, pl.maxU, pl.minV, pl.maxV));
                    var perSub = new int[sub];
                    var perSubArea = new float[sub];
                    int diagN = 0; int partial = 0, outsideCoplanar = 0; float outsideArea = 0f;
                    float remMinU = 1e9f, remMaxU = -1e9f, remMinV = 1e9f, remMaxV = -1e9f;
                    for (int s = 0; s < sub; s++)
                    {
                        var t = subTris[s];
                        for (int ti = 0; ti + 2 < t.Length; ti += 3)
                        {
                            var a = worldV[t[ti]]; var b = worldV[t[ti + 1]]; var c = worldV[t[ti + 2]];
                            float da = Vector3.Dot(a - pl.c, pl.n), db = Vector3.Dot(b - pl.c, pl.n), dc = Vector3.Dot(c - pl.c, pl.n);
                            if (Mathf.Min(Mathf.Abs(da), Mathf.Min(Mathf.Abs(db), Mathf.Abs(dc))) <= 0.03f && (InFoot(a, pl) || InFoot(b, pl) || InFoot(c, pl)) && diagN++ < 40)
                            {
                                var crd = Vector3.Cross(b - a, c - a); float ar = crd.magnitude * 0.5f; float nd = ar > 1e-10f ? Vector3.Dot(crd.normalized, pl.n) : 0f;
                                L(string.Format("    diag sub{0} tri{1} d(mm)=[{2:F1},{3:F1},{4:F1}] nDot={5:F3} area={6:F5} uv=({7:F3},{8:F3}) ({9:F3},{10:F3}) ({11:F3},{12:F3})", s, ti / 3, da * 1000, db * 1000, dc * 1000, nd, ar,
                                    Vector3.Dot(a - pl.c, pl.u), Vector3.Dot(a - pl.c, pl.v), Vector3.Dot(b - pl.c, pl.u), Vector3.Dot(b - pl.c, pl.v), Vector3.Dot(c - pl.c, pl.u), Vector3.Dot(c - pl.c, pl.v)));
                            }                            bool planar = Mathf.Abs(da) <= PlaneTolM && Mathf.Abs(db) <= PlaneTolM && Mathf.Abs(dc) <= PlaneTolM;
                            if (!planar)
                            {
                                // one or two verts within the tolerance only: report as partial (not removed)
                                if (Mathf.Abs(da) <= PlaneTolM || Mathf.Abs(db) <= PlaneTolM || Mathf.Abs(dc) <= PlaneTolM)
                                {
                                    if (InFoot(a, pl) || InFoot(b, pl) || InFoot(c, pl)) partial++;
                                }
                                continue;
                            }
                            var cr = Vector3.Cross(b - a, c - a);
                            float area = cr.magnitude * 0.5f;
                            if (area < 1e-10f) continue;
                            if (Mathf.Abs(Vector3.Dot(cr.normalized, pl.n)) < NormalDot) continue;
                            var cen = (a + b + c) / 3f;
                            float cu = Vector3.Dot(cen - pl.c, pl.u), cv = Vector3.Dot(cen - pl.c, pl.v);
                            bool inside = cu >= pl.minU - FootprintMargin && cu <= pl.maxU + FootprintMargin && cv >= pl.minV - FootprintMargin && cv <= pl.maxV + FootprintMargin;
                            if (!inside) { outsideCoplanar++; outsideArea += area; continue; }
                            long key = ((long)s << 40) | (long)(ti / 3);
                            if (!claimed.Add(key)) continue;   // already taken by another screen
                            remove[s].Add(ti / 3);
                            perSub[s]++; perSubArea[s] += area;
                            foreach (var q in new[] { a, b, c })
                            {
                                float u = Vector3.Dot(q - pl.c, pl.u), v = Vector3.Dot(q - pl.c, pl.v);
                                if (u < remMinU) remMinU = u; if (u > remMaxU) remMaxU = u;
                                if (v < remMinV) remMinV = v; if (v > remMaxV) remMaxV = v;
                            }
                        }
                    }
                    int n = 0; for (int s = 0; s < sub; s++) n += perSub[s];
                    totalRemoved += n;
                    for (int s = 0; s < sub; s++)
                        if (perSub[s] > 0)
                            L(string.Format("  would remove {0} tri(s) from submesh {1} ({2}), area {3:F4} m2", perSub[s], s, s < mats.Length && mats[s] != null ? mats[s].name : "?", perSubArea[s]));
                    if (n > 0) L(string.Format("  removed-face extents U[{0:F3}..{1:F3}] V[{2:F3}..{3:F3}] (screen footprint U[{4:F3}..{5:F3}] V[{6:F3}..{7:F3}])", remMinU, remMaxU, remMinV, remMaxV, pl.minU, pl.maxU, pl.minV, pl.maxV));
                    L("  not removed: coplanar but centroid outside footprint+3cm: " + outsideCoplanar + " tri(s), area " + outsideArea.ToString("F4") + " m2; partially-planar (1-2 verts in tolerance) in footprint: " + partial);
                    L("  TOTAL for " + nm + ": " + n + " tri(s)");
                }
                L("");
                int allTris = 0; for (int s = 0; s < sub; s++) allTris += subTris[s].Length / 3;
                L("GRAND TOTAL removed: " + totalRemoved + " of " + allTris + " triangles");

                if (!apply) { L("(dry run: nothing written)"); return; }
                if (totalRemoved == 0) { L("Nothing to remove: not applying."); return; }

                // ---- build the cleaned mesh copy
                if (!AssetDatabase.IsValidFolder("Assets/_Project/Models")) AssetDatabase.CreateFolder("Assets/_Project", "Models");
                if (!AssetDatabase.IsValidFolder(OutDir)) AssetDatabase.CreateFolder("Assets/_Project/Models", "Generated");
                var m = new Mesh { name = "Cockpit_Tech_01_NoScreens" };
                m.indexFormat = srcMesh.indexFormat;
                m.vertices = srcMesh.vertices;
                m.normals = srcMesh.normals;
                m.tangents = srcMesh.tangents;
                m.colors = srcMesh.colors;
                for (int ch = 0; ch < 8; ch++)
                {
                    var uvs = new List<Vector4>();
                    srcMesh.GetUVs(ch, uvs);
                    if (uvs.Count > 0) m.SetUVs(ch, uvs);
                }
                m.subMeshCount = sub;
                for (int s = 0; s < sub; s++)
                {
                    var keep = new List<int>(subTris[s].Length);
                    var t = subTris[s];
                    for (int ti = 0; ti + 2 < t.Length; ti += 3)
                        if (!remove[s].Contains(ti / 3)) { keep.Add(t[ti]); keep.Add(t[ti + 1]); keep.Add(t[ti + 2]); }
                    m.SetTriangles(keep, s, false);
                }
                m.bounds = srcMesh.bounds;   // keep the original bounds (culling / lightmap probes unchanged)
                AssetDatabase.DeleteAsset(OutAsset);
                AssetDatabase.CreateAsset(m, OutAsset);
                AssetDatabase.SaveAssets();
                var saved = AssetDatabase.LoadAssetAtPath<Mesh>(OutAsset);
                L("Created " + OutAsset + "  verts=" + saved.vertexCount + "  submeshes=" + saved.subMeshCount);
                for (int s = 0; s < sub; s++) L(string.Format("  submesh {0}: {1} -> {2} tris", s, subTris[s].Length / 3, saved.GetTriangles(s).Length / 3));

                mf.sharedMesh = saved;
                L("Assigned to MeshFilter on " + ConsolePath);
                if (mc != null && mc.sharedMesh == srcMesh) { mc.sharedMesh = saved; L("Assigned to MeshCollider as well (it used the same mesh)."); }
                else if (mc != null) L("MeshCollider kept as is (different mesh).");
                save = true;
            }
            finally
            {
                if (save) PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
                PrefabUtility.UnloadPrefabContents(root);
                Directory.CreateDirectory("Logs");
                File.WriteAllText(LogPath, Sb.ToString());
                Debug.Log("[ScreenFaces] " + (apply ? "apply" : "report") + " done: " + LogPath + (save ? " (prefab saved)" : ""));
            }
        }

        static bool InFoot(Vector3 p, Plane3 pl)
        {
            float u = Vector3.Dot(p - pl.c, pl.u), v = Vector3.Dot(p - pl.c, pl.v);
            return u >= pl.minU - FootprintMargin && u <= pl.maxU + FootprintMargin && v >= pl.minV - FootprintMargin && v <= pl.maxV + FootprintMargin;
        }

        static void RunDiff()
        {
            Sb.Length = 0;
            L("Open-scene pending-change check " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  (copies only; scenes are NOT saved)");
            string dir = Path.Combine("_AgentBackups", "scenediff_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.CreateDirectory(dir);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                if (!sc.IsValid() || !sc.isLoaded || string.IsNullOrEmpty(sc.path)) continue;
                L("Scene " + sc.path + "  isDirty=" + sc.isDirty);
                string copy = Path.Combine(dir, Path.GetFileName(sc.path));
                // SaveScene(saveAsCopy) writes a copy and leaves the open scene / dirty flag / path alone.
                bool ok = EditorSceneManager.SaveScene(sc, copy.Replace('\\', '/'), true);
                L("  copy saved=" + ok + " -> " + copy);
                if (!ok || !File.Exists(copy)) continue;
                var a = File.ReadAllLines(sc.path);
                var b = File.ReadAllLines(copy);
                L("  on-disk lines=" + a.Length + "  in-memory lines=" + b.Length);
                int diff = 0, shown = 0;
                var setA = new Dictionary<string, int>();
                foreach (var l in a) { setA.TryGetValue(l, out int c); setA[l] = c + 1; }
                var onlyB = new List<string>();
                foreach (var l in b)
                {
                    if (setA.TryGetValue(l, out int c) && c > 0) setA[l] = c - 1;
                    else onlyB.Add(l);
                }
                var onlyA = new List<string>();
                foreach (var kv in setA) for (int k = 0; k < kv.Value; k++) onlyA.Add(kv.Key);
                diff = onlyA.Count + onlyB.Count;
                L("  differing lines (multiset): onDiskOnly=" + onlyA.Count + " inMemoryOnly=" + onlyB.Count);
                foreach (var l in onlyA) { if (shown++ > 60) break; L("   - " + l); }
                foreach (var l in onlyB) { if (shown++ > 120) break; L("   + " + l); }
                if (diff == 0) L("  => in-memory scene is identical to the file on disk: nothing pending.");
            }
            Directory.CreateDirectory("Logs");
            File.WriteAllText(LogPath.Replace(".txt", "_scenediff.txt"), Sb.ToString());
            Debug.Log("[ScreenFaces] scene diff written");
        }
    }
}
