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
    /// READ-ONLY overlap / z-fight audit of Mark_1 helm Screen_1..Screen_4 (Anthony t1173u).
    /// Trigger: Temp/xenoarch_screenoverlap.trigger. Report: Logs/xenoarch_screenoverlap.txt.
    /// Never saves the prefab or any scene. Loads prefab contents and unloads them unsaved; also
    /// reads the open-scene Mark_1_StandMode instance if one is present (no dirty, no save).
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchCockpitScreenOverlap
    {
        const string Trigger = "Temp/xenoarch_screenoverlap.trigger";
        const string LogPath = "Logs/xenoarch_screenoverlap.txt";
        const string PrefabPath = "Assets/_Project/Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab";
        const float OverlapPad = 0.08f;          // bounds pad (m) to count a nearby renderer
        const float InFrontMm = 5f;              // z-fight threshold
        const float CloseMm = 20f;

        static double _next;
        static XenoarchCockpitScreenOverlap()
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
            if (!File.Exists(Trigger)) return;
            File.Delete(Trigger);
            try { Run(); }
            catch (Exception e)
            {
                File.WriteAllText(LogPath, "EXCEPTION " + e);
                Debug.LogError("[ScreenOverlap] " + e);
            }
        }

        static readonly StringBuilder Sb = new StringBuilder();
        static void L(string s) { Sb.AppendLine(s); }

        static void Run()
        {
            Sb.Length = 0;
            L("Xenoarch cockpit screen overlap audit  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            L("READ-ONLY. Prefab is loaded then unloaded unsaved. Open scenes are not dirtied or saved.");
            L("Z-fight candidate: another surface within ~5 mm along the screen normal, overlapping the screen footprint.");
            L("");

            var prefab = PrefabUtility.LoadPrefabContents(PrefabPath);
            try
            {
                L("========== PREFAB  " + PrefabPath + " ==========");
                AuditRoot(prefab, "prefab");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(prefab);
            }

            Transform sceneRoot = FindSceneMark1();
            if (sceneRoot != null)
            {
                L("");
                L("========== OPEN SCENE INSTANCE  " + sceneRoot.gameObject.scene.path + " / " + PathOf(sceneRoot) + " ==========");
                AuditRoot(sceneRoot.gameObject, "scene");
            }
            else L("\nNo Mark_1_StandMode instance in an open scene (skipped Mark_1_Fake).");

            Directory.CreateDirectory("Logs");
            File.WriteAllText(LogPath, Sb.ToString());
            Debug.Log("[ScreenOverlap] wrote " + LogPath + " (" + Sb.Length + " chars)");
        }

        static Transform FindSceneMark1()
        {
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.IsValid() || !scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                {
                    var t = FindMark1(root.transform);
                    if (t != null) return t;
                }
            }
            return null;
        }

        static Transform FindMark1(Transform t)
        {
            if (t == null) return null;
            if (t.name == "Mark_1_Fake") return null;
            if (t.name == "Mark_1_StandMode") return t;
            for (int i = 0; i < t.childCount; i++)
            {
                var c = FindMark1(t.GetChild(i));
                if (c != null) return c;
            }
            return null;
        }

        static void AuditRoot(GameObject root, string source)
        {
            var screens = new List<Renderer>();
            CollectScreens(root.transform, screens);
            L("Found " + screens.Count + " object(s) named Screen_1..Screen_4 under " + root.name + ".");
            if (screens.Count == 0) return;

            var all = root.GetComponentsInChildren<Renderer>(true);
            L("Renderers under root (including inactive): " + all.Length);
            L("");

            // Sibling / idle-face inventory once (from the first screen's parent).
            var parent = screens[0].transform.parent;
            if (parent != null)
            {
                L("--- Helm parent '" + PathOf(parent) + "'  active=" + parent.gameObject.activeSelf + "/" + parent.gameObject.activeInHierarchy + " ---");
                for (int i = 0; i < parent.childCount; i++)
                {
                    var c = parent.GetChild(i);
                    var r = c.GetComponent<Renderer>();
                    var lod = c.GetComponent<LODGroup>() ?? c.GetComponentInParent<LODGroup>();
                    L(string.Format("  child {0,-16} active={1}/{2}  {3}",
                        c.name, c.gameObject.activeSelf, c.gameObject.activeInHierarchy,
                        r != null ? RendererLine(r, lod) : "(no renderer)"));
                }
                var pLod = parent.GetComponent<LODGroup>();
                if (pLod != null) L("  parent has LODGroup with " + pLod.lodCount + " lod(s).");
                else L("  parent has no LODGroup.");
                L("");
            }

            var names = new[] { "Screen_1", "Screen_2", "Screen_3", "Screen_4" };
            foreach (var name in names)
            {
                Renderer screen = null;
                foreach (var r in screens) if (r != null && r.name == name) { screen = r; break; }
                L("========== " + name + " (" + source + ") ==========");
                if (screen == null) { L("  NOT FOUND"); L(""); continue; }
                AuditOne(screen, all);
                L("");
            }

            L("--- Runtime note ---");
            L("CockpitFtlDisplays / HelmAuxDisplays do not spawn a second quad. They swap a RenderTexture material onto Screen_1..4");
            L("and create off-screen UIDocument objects under [Cockpit FTL Displays] / [Helm Aux Displays]. AtlasScreenRegion.YieldToLive");
            L("clears the atlas crop block when the live material is assigned. FindObjectsInactive.Exclude means inactive Screen_A / Screen_C");
            L("are not bound as live faces. Nothing in those scripts calls SetActive on the idle twins.");
        }

        static void CollectScreens(Transform t, List<Renderer> list)
        {
            if (t.name == "Mark_1_Fake") return;
            if (t.name == "Screen_1" || t.name == "Screen_2" || t.name == "Screen_3" || t.name == "Screen_4")
            {
                var r = t.GetComponent<Renderer>();
                if (r != null) list.Add(r);
            }
            for (int i = 0; i < t.childCount; i++) CollectScreens(t.GetChild(i), list);
        }

        struct Face
        {
            public Vector3 center, normal, axisU, axisV;
            public float minU, maxU, minV, maxV;
            public Vector3[] worldVerts;
            public int[] tris;
            public bool readable;
        }

        static void AuditOne(Renderer screen, Renderer[] all)
        {
            var t = screen.transform;
            L("  path: " + PathOf(t));
            L("  active=" + t.gameObject.activeSelf + "/" + t.gameObject.activeInHierarchy
              + "  renderer.enabled=" + screen.enabled
              + "  forceRenderingOff=" + screen.forceRenderingOff);
            L("  localPos=" + V3(t.localPosition) + "  localScale=" + V3(t.localScale) + "  worldPos=" + V3(t.position));
            L("  " + RendererLine(screen, screen.GetComponentInParent<LODGroup>()));
            var atlas = screen.GetComponent("AtlasScreenRegion");
            if (atlas != null) L("  AtlasScreenRegion present, component enabled=" + ((Behaviour)atlas).enabled);

            if (!BuildFace(screen, out var face))
            {
                L("  ERROR: could not build a screen plane (no mesh).");
                return;
            }
            L(string.Format("  plane center={0}  normal={1}  readable={2}  verts={3}  footprint U[{4:F3}..{5:F3}] V[{6:F3}..{7:F3}] m",
                V3(face.center), V3(face.normal), face.readable, face.worldVerts != null ? face.worldVerts.Length : 0,
                face.minU, face.maxU, face.minV, face.maxV));
            L("  world bounds " + B(screen.bounds));

            var hits = new List<(float absMin, string line, bool zfight, bool close, bool screenish, bool active)>();
            var screenBounds = screen.bounds;
            screenBounds.Expand(OverlapPad * 2f);

            foreach (var r in all)
            {
                if (r == null || r == screen) continue;
                if (!screenBounds.Intersects(r.bounds)) continue;

                DescribeOther(screen, face, r, out float minAbsMm, out float minSignedMm, out float maxSignedMm,
                    out int over, out int tested, out string line, out bool screenish);

                bool zfight = over > 0 && minAbsMm <= InFrontMm;
                bool close = over > 0 && minAbsMm <= CloseMm;
                hits.Add((minAbsMm, line + string.Format("  over={0}/{1}  signed=[{2:F1} .. {3:F1}] mm  |min|={4:F1} mm{5}{6}",
                    over, tested, minSignedMm, maxSignedMm, minAbsMm,
                    zfight ? "  ** Z-FIGHT CANDIDATE **" : close ? "  ** CLOSE (<20 mm) **" : "",
                    screenish ? "  [SCREEN MATERIAL]" : ""), zfight, close, screenish, r.gameObject.activeInHierarchy));
            }

            hits.Sort((a, b) => a.absMin.CompareTo(b.absMin));
            if (hits.Count == 0) L("  No overlapping renderers within " + (OverlapPad * 1000f).ToString("0") + " mm bounds pad.");
            else
            {
                L("  Overlapping / nearby surfaces (" + hits.Count + "):");
                foreach (var h in hits) L("   - " + h.line);
            }

            int zOn = 0, zOff = 0, closeOn = 0;
            foreach (var h in hits)
            {
                if (h.zfight && h.active) zOn++;
                if (h.zfight && !h.active) zOff++;
                if (h.close && h.active) closeOn++;
            }
            L("  VERDICT: " + Verdict(zOn, zOff, closeOn, hits));
        }

        static string Verdict(int zOn, int zOff, int closeOn, List<(float absMin, string line, bool zfight, bool close, bool screenish, bool active)> hits)
        {
            if (zOn > 0) return "YES — an ACTIVE surface sits within 5 mm of this screen (z-fight). " + zOn + " hit(s).";
            if (zOff > 0) return "TWIN PRESENT but currently INACTIVE (would z-fight if enabled). " + zOff + " inactive hit(s). No active surface within 5 mm.";
            if (closeOn > 0) return "No strict z-fight (<5 mm) with an active surface, but " + closeOn + " active surface(s) within 20 mm — a double-layer / ghost is possible.";
            if (hits.Count > 0) return "Nearby bezels/body meshes overlap the bounds, but none are within 20 mm along the screen normal in the footprint.";
            return "No overlapping surfaces found.";
        }

        static void DescribeOther(Renderer screen, Face face, Renderer r, out float minAbsMm, out float minSignedMm, out float maxSignedMm,
            out int over, out int tested, out string line, out bool screenish)
        {
            var pts = SamplePoints(r);
            tested = pts.Count;
            over = 0;
            minSignedMm = float.PositiveInfinity;
            maxSignedMm = float.NegativeInfinity;
            float minAbs = float.PositiveInfinity;
            for (int i = 0; i < pts.Count; i++)
            {
                var p = pts[i];
                float su = Vector3.Dot(p - face.center, face.axisU);
                float sv = Vector3.Dot(p - face.center, face.axisV);
                // 2 cm margin around the screen footprint
                if (su < face.minU - 0.02f || su > face.maxU + 0.02f || sv < face.minV - 0.02f || sv > face.maxV + 0.02f) continue;
                float sd = Vector3.Dot(p - face.center, face.normal); // metres, + = along normal (typically toward cabin)
                float mm = sd * 1000f;
                over++;
                if (mm < minSignedMm) minSignedMm = mm;
                if (mm > maxSignedMm) maxSignedMm = mm;
                float a = Mathf.Abs(mm);
                if (a < minAbs) minAbs = a;
            }
            if (over == 0)
            {
                // No vertex in the footprint: still report bounds-overlap, using bounds corners unsigned to the plane.
                minSignedMm = maxSignedMm = 0f;
                minAbs = float.PositiveInfinity;
                var b = r.bounds;
                var corners = Corners(b);
                for (int i = 0; i < corners.Length; i++)
                {
                    float mm = Vector3.Dot(corners[i] - face.center, face.normal) * 1000f;
                    if (mm < minSignedMm) minSignedMm = mm;
                    if (mm > maxSignedMm) maxSignedMm = mm;
                    float a = Mathf.Abs(mm);
                    if (a < minAbs) minAbs = a;
                }
                minAbsMm = minAbs;
            }
            else minAbsMm = minAbs;

            var lod = r.GetComponentInParent<LODGroup>();
            screenish = IsScreenish(r);
            string active = r.gameObject.activeSelf + "/" + r.gameObject.activeInHierarchy;
            line = PathOf(r.transform)
                + "  active=" + active
                + "  " + RendererLine(r, lod)
                + (over == 0 ? "  (bounds overlap only; no sample in screen footprint)" : "");
        }

        static List<Vector3> SamplePoints(Renderer r)
        {
            var list = new List<Vector3>(64);
            var mf = r.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : null;
            if (r is SkinnedMeshRenderer smr) mesh = smr.sharedMesh;
            if (mesh != null && mesh.isReadable && mesh.vertexCount > 0)
            {
                var verts = mesh.vertices;
                var tr = r.transform;
                // Subsample very large meshes (console body) but keep all of small ones.
                int step = verts.Length > 4000 ? verts.Length / 2000 : 1;
                for (int i = 0; i < verts.Length; i += step) list.Add(tr.TransformPoint(verts[i]));
                return list;
            }
            // Fallback: 8 local-bounds corners.
            var corners = CornersLocal(r);
            for (int i = 0; i < corners.Length; i++) list.Add(corners[i]);
            return list;
        }

        static bool BuildFace(Renderer r, out Face face)
        {
            face = default;
            var mf = r.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null) return false;
            var tr = r.transform;
            Vector3 n = Vector3.zero;
            Vector3 c = Vector3.zero;
            int nCount = 0;
            Vector3[] world;
            int[] tris = null;
            bool readable = mesh.isReadable && mesh.vertexCount >= 3;
            if (readable)
            {
                var lv = mesh.vertices;
                world = new Vector3[lv.Length];
                for (int i = 0; i < lv.Length; i++) world[i] = tr.TransformPoint(lv[i]);
                tris = mesh.triangles;
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    var a = world[tris[i]]; var b = world[tris[i + 1]]; var d = world[tris[i + 2]];
                    var cr = Vector3.Cross(b - a, d - a);
                    float area = cr.magnitude;
                    if (area < 1e-12f) continue;
                    n += cr;
                    c += (a + b + d) * (area / 3f);
                    nCount++;
                }
                // area-weighted centroid was accumulated with area, need to divide by total area (= |n| once we finish, actually we added cr which has length=2*area for a triangle? Cross magnitude is 2x area of triangle... we used area = cr.magnitude and (a+b+d)*(area/3), and n += cr. Average center = c / sum(area). sum(area) = |n| if we added cr. Yes if all triangles face the same way.
                // recompute tot from n? For mixed winding it fails. Use accumulated: we didn't store tot separately.
            }
            else
            {
                var lb = r.localBounds;
                var ext = lb.extents;
                int axis = 0;
                if (ext.y <= ext.x && ext.y <= ext.z) axis = 1;
                else if (ext.z <= ext.x && ext.z <= ext.y) axis = 2;
                var ln = axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;
                n = tr.TransformDirection(ln);
                c = tr.TransformPoint(lb.center);
                world = CornersLocal(r);
                readable = false;
            }
            if (n.sqrMagnitude < 1e-10f) n = tr.forward;
            n.Normalize();
            // Face the cabin: helm seats sit at less-negative Z than these screens (normal in the prefab is +Y/+Z).
            // Flip so the normal points toward the parent's (console) origin projected, or toward +parent.up.
            if (r.transform.parent != null)
            {
                var toParent = (r.transform.parent.TransformPoint(Vector3.zero + Vector3.up) - c);
                // Prefer pointing generally toward parent.up / cabin.
                var hint = r.transform.parent.TransformDirection(Vector3.up + Vector3.back);
                if (Vector3.Dot(n, hint) < 0f) n = -n;
            }
            if (readable)
            {
                // area-weighted center: average of world verts (good enough for these 8-12 vert panels)
                c = Vector3.zero;
                for (int i = 0; i < world.Length; i++) c += world[i];
                c /= world.Length;
            }
            // Orthonormal basis in the plane
            var upHint = Vector3.up;
            var axisV = Vector3.ProjectOnPlane(upHint, n);
            if (axisV.sqrMagnitude < 1e-6f) axisV = Vector3.ProjectOnPlane(Vector3.right, n);
            axisV.Normalize();
            var axisU = Vector3.Cross(axisV, n).normalized;
            float minU = float.PositiveInfinity, maxU = float.NegativeInfinity, minV = float.PositiveInfinity, maxV = float.NegativeInfinity;
            for (int i = 0; i < world.Length; i++)
            {
                float u = Vector3.Dot(world[i] - c, axisU);
                float v = Vector3.Dot(world[i] - c, axisV);
                if (u < minU) minU = u; if (u > maxU) maxU = u;
                if (v < minV) minV = v; if (v > maxV) maxV = v;
            }
            face = new Face { center = c, normal = n, axisU = axisU, axisV = axisV, minU = minU, maxU = maxU, minV = minV, maxV = maxV, worldVerts = world, tris = tris, readable = readable };
            return true;
        }

        static Vector3[] Corners(Bounds b)
        {
            var e = b.extents; var c = b.center;
            var a = new Vector3[8];
            for (int i = 0; i < 8; i++)
                a[i] = c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
            return a;
        }

        static Vector3[] CornersLocal(Renderer r)
        {
            var b = r.localBounds;
            var e = b.extents; var c = b.center;
            var t = r.transform;
            var a = new Vector3[8];
            for (int i = 0; i < 8; i++)
                a[i] = t.TransformPoint(c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z));
            return a;
        }

        static bool IsScreenish(Renderer r)
        {
            if (r.GetComponent("AtlasScreenRegion") != null) return true;
            string n = r.name;
            if (n.IndexOf("screen", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (n.IndexOf("HUD", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (n.IndexOf("display", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            var mats = r.sharedMaterials;
            if (mats == null) return false;
            for (int i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                if (m == null) continue;
                if (m.name.IndexOf("screen", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (m.name.IndexOf("display", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (m.name.IndexOf("HUD", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (m.HasProperty("_EmissionColor") && m.GetColor("_EmissionColor").maxColorComponent > 0.05f) return true;
            }
            return false;
        }

        static string RendererLine(Renderer r, LODGroup lod)
        {
            var mf = r.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : (r is SkinnedMeshRenderer smr ? smr.sharedMesh : null);
            var sb = new StringBuilder();
            sb.Append("mesh=").Append(mesh != null ? mesh.name : "(none)");
            if (mesh != null) sb.Append(" submeshes=").Append(mesh.subMeshCount).Append(" verts=").Append(mesh.vertexCount).Append(" readable=").Append(mesh.isReadable);
            sb.Append(" shadows=").Append(r.shadowCastingMode).Append("/recv=").Append(r.receiveShadows);
            sb.Append(" probes=").Append(r.reflectionProbeUsage);
            sb.Append(" mats=[");
            var mats = r.sharedMaterials;
            if (mats != null)
            {
                for (int i = 0; i < mats.Length; i++)
                {
                    if (i > 0) sb.Append(" | ");
                    var m = mats[i];
                    if (m == null) { sb.Append("(null)"); continue; }
                    sb.Append(m.name);
                    if (m.shader != null) sb.Append(" (").Append(m.shader.name).Append(")");
                    if (m.HasProperty("_EmissionColor"))
                    {
                        var e = m.GetColor("_EmissionColor");
                        if (e.maxColorComponent > 0.01f) sb.Append(" emis=").Append(e.maxColorComponent.ToString("0.00"));
                    }
                    if (m.HasProperty("_Smoothness")) sb.Append(" smooth=").Append(m.GetFloat("_Smoothness").ToString("0.00"));
                }
            }
            sb.Append("]");
            if (lod != null) sb.Append(" LOD=").Append(lod.name).Append("/").Append(lod.lodCount);
            return sb.ToString();
        }

        static string PathOf(Transform t)
        {
            var s = t.name;
            while (t.parent != null) { t = t.parent; s = t.name + "/" + s; }
            return s;
        }

        static string V3(Vector3 v) => string.Format("({0:F4}, {1:F4}, {2:F4})", v.x, v.y, v.z);
        static string B(Bounds b) => string.Format("c={0} s={1}", V3(b.center), V3(b.size));
    }
}
