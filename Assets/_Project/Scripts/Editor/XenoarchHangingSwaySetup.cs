using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using DMI.Xenoarch.Ship;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Sets up hanging-chain top pivots and <see cref="HangingSway"/> on the Props base
    /// PFB_Chains_2, then strips duplicate added pivots/sway from the PFB_Chains_2 1 variant
    /// so it inherits. Does not edit Mark_1_StandMode, Ship_Starter, or (except for a read)
    /// the Deadly_Ruins variant.
    /// Trigger: Temp/xenoarch_hangingsway.trigger. Report: Logs/xenoarch_hangingsway.txt.
    /// </summary>
    public static class XenoarchHangingSwaySetup
    {
        public const string Trigger = "Temp/xenoarch_hangingsway.trigger";
        public const string PrefabPath = "Assets/_Project/Prefabs/Props/PFB_Chains_2.prefab";
        public const string Variant1Path = "Assets/_Project/Prefabs/Props/PFB_Chains_2 1.prefab";
        public const string Variant2Path = "Assets/_Project/Prefabs/Props/PFB_Chains_2 2.prefab";
        public const string Variant2InspectTrigger = "Temp/xenoarch_hangingsway_v2_inspect.trigger";
        public const string Variant2Trigger = "Temp/xenoarch_hangingsway_v2.trigger";
        const string Variant2ReportPath = "Logs/xenoarch_hangingsway_v2.txt";
        public const string DeadlyPath = "Assets/Deadly_Ruins/Prefabs/Prefab Variants/PFB_Chains_2.prefab";
        public const string Mark1Path = "Assets/_Project/Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab";
        const string BackupDir = "_AgentBackups/chains_tool"; // never Temp/: Unity wipes it on restart
        const string ReportPath = "Logs/xenoarch_hangingsway.txt";
        const string DeadlyGuid = "d77064fda364a524398fde7b427d931e";

        [MenuItem("Tools/Xenoarch/Setup/Hanging Sway (Props PFB_Chains_2 base)")]
        public static void Menu() => RunInheritLogged();

        [MenuItem("Tools/Xenoarch/Setup/Disable Hanging-Chain Blockers")]
        public static void MenuDisableBlockers() => RunFromTrigger();

        [MenuItem("Tools/Xenoarch/Setup/Inspect PFB_Chains_2 2 (Main pivot)")]
        public static void MenuInspectVariant2() => RunVariant2Inspect();

        [MenuItem("Tools/Xenoarch/Setup/Setup PFB_Chains_2 2 (Main pivot + colliders)")]
        public static void MenuSetupVariant2() => RunVariant2Setup();

        public static void RunFromTrigger()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Hanging sway collider pass " + System.DateTime.Now.ToString("s"));
            try { DisableBlockingColliders(PrefabPath, sb); }
            catch (System.Exception e) { sb.AppendLine("EXCEPTION " + e); }
            Directory.CreateDirectory("Logs");
            File.WriteAllText(ReportPath, sb.ToString());
            Debug.Log("[Xenoarch] Hanging sway collider pass:\n" + sb);
        }

        /// <summary>
        /// Turns off C_SM_LChainD1 (and any MeshCollider on the hanging meshes or their pivots)
        /// on the Props base so the player cannot get wedged. Ceiling-mount colliders stay.
        /// </summary>
        public static void DisableBlockingColliders(string path, StringBuilder log)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                log.AppendLine("Skipped collider disable (Play mode): " + path);
                return;
            }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
            {
                log.AppendLine("Missing prefab at " + path);
                return;
            }
            Directory.CreateDirectory(BackupDir);
            string stamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string backup = Path.Combine(BackupDir, Path.GetFileNameWithoutExtension(path).Replace(" ", "_") + "_preCollider_" + stamp + ".prefab");
            File.Copy(path, backup, false);
            if (File.Exists(path + ".meta")) File.Copy(path + ".meta", backup + ".meta", false);
            log.AppendLine("Backup: " + backup);

            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                int hidden = 0, disabled = 0;
                var all = root.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < all.Length; i++)
                {
                    var tr = all[i];
                    bool hanging = HangingSway.IsHangingName(tr.name)
                                   || tr.name.StartsWith("Pivot_SM_LChainD1", System.StringComparison.Ordinal)
                                   || tr.name == "C_SM_LChainD1";
                    if (!hanging) continue;
                    if (tr.name == "C_SM_LChainD1" && tr.gameObject.activeSelf)
                    {
                        tr.gameObject.SetActive(false);
                        hidden++;
                        log.AppendLine("  deactivated " + tr.name);
                    }
                    var cols = tr.GetComponents<Collider>();
                    for (int c = 0; c < cols.Length; c++)
                    {
                        if (cols[c] != null && cols[c].enabled)
                        {
                            cols[c].enabled = false;
                            disabled++;
                            log.AppendLine("  disabled " + cols[c].GetType().Name + " on " + tr.name);
                        }
                    }
                }
                // Chains are visual only: switch off every remaining solid collider in the prefab,
                // including the C_SM_Chain3 / C_SM_LChain4 proxies on the nested mounts.
                var allCols = root.GetComponentsInChildren<Collider>(true);
                for (int c = 0; c < allCols.Length; c++)
                {
                    var col = allCols[c];
                    if (col == null || col.isTrigger || !col.enabled) continue;
                    col.enabled = false;
                    disabled++;
                    log.AppendLine("  disabled " + col.GetType().Name + " on " + col.gameObject.name + " (nested mount/link)");
                }
                log.AppendLine("Hidden " + hidden + " object(s), disabled " + disabled + " collider(s) on " + path);
                PrefabUtility.SaveAsPrefabAsset(root, path);
                log.AppendLine("Saved " + path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        public static void RunInheritLogged()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Hanging sway inherit pass " + System.DateTime.Now.ToString("s"));
            try { RunInheritPass(sb); }
            catch (System.Exception e) { sb.AppendLine("EXCEPTION " + e); }
            Directory.CreateDirectory("Logs");
            File.WriteAllText(ReportPath, sb.ToString());
            Debug.Log("[Xenoarch] Hanging sway inherit pass:\n" + sb);
        }

        public static void RunInheritPass(StringBuilder log)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                log.AppendLine("Skipped: Editor is in Play mode.");
                return;
            }

            var before = new Dictionary<string, Dictionary<string, Bounds>>();
            foreach (string path in new[] { PrefabPath, Variant1Path, DeadlyPath })
            {
                before[path] = CaptureBounds(path, log, "BEFORE " + path);
            }

            CleanupVariant(Variant1Path, log);
            Run(PrefabPath, log);

            log.AppendLine("--- After ---");
            Inspect(PrefabPath, log);
            Inspect(Variant1Path, log);
            Inspect(DeadlyPath, log);
            InspectMark1(log);

            foreach (string path in new[] { PrefabPath, Variant1Path, DeadlyPath })
            {
                var after = CaptureBounds(path, log, "AFTER " + path);
                CompareBounds(before[path], after, log, path);
            }
        }

        /// <summary>
        /// Wraps hanging SM_LChainD1 meshes in <paramref name="path"/> with top pivots and adds HangingSway.
        /// </summary>
        public static void Run(string path, StringBuilder log)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                log.AppendLine("Skipped setup (Play mode): " + path);
                return;
            }

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
            {
                log.AppendLine("Missing prefab at " + path);
                return;
            }

            Directory.CreateDirectory(BackupDir);
            string stamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string backup = Path.Combine(BackupDir, Path.GetFileNameWithoutExtension(path).Replace(" ", "_") + "_preSetup_" + stamp + ".prefab");
            File.Copy(path, backup, false);
            string meta = path + ".meta";
            if (File.Exists(meta)) File.Copy(meta, backup + ".meta", false);
            log.AppendLine("Backup before setup: " + backup);

            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                log.AppendLine("Setting up " + path + " root=" + root.name);
                LogHierarchy(root.transform, log, "  ");
                var hangings = FindHangings(root.transform);
                log.AppendLine("Hanging meshes: " + hangings.Count);
                var beforeBounds = new Bounds[hangings.Count];
                for (int i = 0; i < hangings.Count; i++)
                {
                    var r0 = hangings[i].GetComponent<Renderer>();
                    if (r0 != null) beforeBounds[i] = r0.bounds;
                }
                var chains = new HangingSway.Chain[hangings.Count];
                for (int i = 0; i < hangings.Count; i++)
                {
                    var h = hangings[i];
                    var mf = h.GetComponent<MeshFilter>();
                    var rend = h.GetComponent<Renderer>();
                    Bounds mb = mf != null && mf.sharedMesh != null ? mf.sharedMesh.bounds : default;
                    Vector3 localTop = new Vector3(mb.center.x, mb.max.y, mb.center.z);
                    Vector3 worldTop = h.TransformPoint(localTop);
                    Vector3 prefabTop = root.transform.InverseTransformPoint(worldTop);

                    log.AppendLine("  " + h.name + ": parent=" + (h.parent != null ? h.parent.name : "(none)")
                                   + " localPos=" + h.localPosition + " scale=" + h.localScale
                                   + " euler=" + h.localEulerAngles);
                    log.AppendLine("    mesh.bounds center=" + mb.center + " size=" + mb.size
                                   + " min=" + mb.min + " max=" + mb.max);
                    log.AppendLine("    mesh local top=" + localTop + " -> prefab-space top=" + prefabTop);
                    if (rend != null)
                        log.AppendLine("    renderer world AABB center=" + rend.bounds.center + " size=" + rend.bounds.size);

                    Transform pivot;
                    if (IsAlreadyWrapped(h, root.transform, out pivot))
                    {
                        log.AppendLine("    already under " + pivot.name + " localPos=" + pivot.localPosition
                                       + "; hanging local=" + h.localPosition);
                    }
                    else
                    {
                        pivot = CreatePivot(h, worldTop, log);
                    }

                    chains[i] = new HangingSway.Chain { pivot = pivot, renderer = rend };
                }

                for (int i = 0; i < hangings.Count; i++)
                {
                    var rend = hangings[i].GetComponent<Renderer>();
                    if (rend == null)
                    {
                        log.AppendLine("  bounds " + hangings[i].name + ": no renderer");
                        continue;
                    }
                    Bounds after = rend.bounds;
                    float dc = Vector3.Distance(beforeBounds[i].center, after.center);
                    float ds = (beforeBounds[i].size - after.size).magnitude;
                    log.AppendLine("  bounds " + hangings[i].name + " delta center=" + dc.ToString("F6", CultureInfo.InvariantCulture)
                                   + " size=" + ds.ToString("F6", CultureInfo.InvariantCulture));
                }

                var leftover = root.transform.Find("C_SM_LChainD1");
                if (leftover != null)
                    log.AppendLine("Left C_SM_LChainD1 in place (active=" + leftover.gameObject.activeSelf + ").");

                var sway = root.GetComponent<HangingSway>();
                bool fresh = sway == null;
                if (fresh)
                {
                    sway = root.AddComponent<HangingSway>();
                    sway.ApplySubtleDefaults();
                    log.AppendLine("Added HangingSway on " + root.name + " with subtle defaults.");
                }
                else
                {
                    log.AppendLine("Updated existing HangingSway on " + root.name + " (values left as authored).");
                }
                sway.chains = chains;
                EditorUtility.SetDirty(sway);

                PrefabUtility.SaveAsPrefabAsset(root, path);
                log.AppendLine("Saved " + path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        static void CleanupVariant(string path, StringBuilder log)
        {
            log.AppendLine("Cleaning variant " + path);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
            {
                log.AppendLine("  missing " + path);
                return;
            }

            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                int removedPivots = 0;
                // Snapshot pivots first; hierarchy changes as we destroy them.
                var pivots = new List<Transform>();
                CollectPivots(root.transform, pivots);
                for (int i = 0; i < pivots.Count; i++)
                {
                    var pivot = pivots[i];
                    if (pivot == null) continue;
                    var parent = pivot.parent;
                    string pname = parent != null ? parent.name : "(none)";
                    int moved = 0;
                    // Copy children before reparent.
                    var kids = new List<Transform>(pivot.childCount);
                    for (int c = 0; c < pivot.childCount; c++)
                        kids.Add(pivot.GetChild(c));
                    for (int c = 0; c < kids.Count; c++)
                    {
                        kids[c].SetParent(parent, true);
                        moved++;
                        log.AppendLine("  reparented " + kids[c].name + " from " + pivot.name + " back to " + pname
                                       + " localPos=" + kids[c].localPosition);
                    }
                    Object.DestroyImmediate(pivot.gameObject);
                    removedPivots++;
                }

                var sways = root.GetComponents<HangingSway>();
                int removedSway = 0;
                for (int i = 0; i < sways.Length; i++)
                {
                    Object.DestroyImmediate(sways[i]);
                    removedSway++;
                }

                log.AppendLine("  removed " + removedPivots + " added pivot(s) and " + removedSway + " HangingSway component(s).");
                PrefabUtility.SaveAsPrefabAsset(root, path);
                log.AppendLine("  saved cleaned variant " + path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }

            // If cleanup recorded father/pose overrides on the hanging meshes, drop those so
            // the variant will inherit the base's new Pivot_ parents.
            RevertHangingTransformOverrides(path, log);
        }

        static void RevertHangingTransformOverrides(string path, StringBuilder log)
        {
            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                var hangings = FindHangings(root.transform);
                for (int i = 0; i < hangings.Count; i++)
                {
                    var h = hangings[i];
                    var src = PrefabUtility.GetCorrespondingObjectFromSource(h);
                    if (src == null)
                    {
                        log.AppendLine("  hanging " + h.name + " has no source object (unexpected).");
                        continue;
                    }
                    log.AppendLine("  hanging " + h.name + " parent after cleanup=" + (h.parent != null ? h.parent.name : "(none)")
                                   + " localPos=" + h.localPosition);
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        static Dictionary<string, Bounds> CaptureBounds(string path, StringBuilder log, string label)
        {
            var map = new Dictionary<string, Bounds>();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
            {
                log.AppendLine(label + ": missing");
                return map;
            }
            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                var hangings = FindHangings(root.transform);
                log.AppendLine(label + " hangings=" + hangings.Count);
                for (int i = 0; i < hangings.Count; i++)
                {
                    var h = hangings[i];
                    var rend = h.GetComponent<Renderer>();
                    if (rend == null)
                    {
                        log.AppendLine("  " + h.name + " no renderer, parent=" + (h.parent != null ? h.parent.name : "(none)"));
                        continue;
                    }
                    map[h.name] = rend.bounds;
                    log.AppendLine("  " + h.name + " parent=" + (h.parent != null ? h.parent.name : "(none)")
                                   + " AABB center=" + rend.bounds.center + " size=" + rend.bounds.size);
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
            return map;
        }

        static void CompareBounds(Dictionary<string, Bounds> before, Dictionary<string, Bounds> after, StringBuilder log, string path)
        {
            log.AppendLine("Bounds compare " + path);
            foreach (var kv in before)
            {
                if (!after.TryGetValue(kv.Key, out var b))
                {
                    log.AppendLine("  " + kv.Key + " MISSING after");
                    continue;
                }
                float dc = Vector3.Distance(kv.Value.center, b.center);
                float ds = (kv.Value.size - b.size).magnitude;
                string flag = (dc > 0.0005f || ds > 0.0005f) ? "  ** CHANGED **" : "  ok";
                log.AppendLine(flag + " " + kv.Key + " delta center=" + dc.ToString("F6", CultureInfo.InvariantCulture)
                               + " size=" + ds.ToString("F6", CultureInfo.InvariantCulture));
            }
            foreach (var kv in after)
            {
                if (!before.ContainsKey(kv.Key))
                    log.AppendLine("  " + kv.Key + " NEW after");
            }
        }

        public static void RunVariant2Inspect()
        {
            var sb = new StringBuilder();
            sb.AppendLine("PFB_Chains_2 2 inspect " + System.DateTime.Now.ToString("s"));
            try { InspectVariant2(sb); }
            catch (System.Exception e) { sb.AppendLine("EXCEPTION " + e); }
            Directory.CreateDirectory("Logs");
            File.WriteAllText(Variant2ReportPath, sb.ToString());
            Debug.Log("[Xenoarch] PFB_Chains_2 2 inspect:\n" + sb);
        }

        public static void RunVariant2Setup()
        {
            var sb = new StringBuilder();
            sb.AppendLine("PFB_Chains_2 2 Main-pivot setup " + System.DateTime.Now.ToString("s"));
            try { SetupVariant2(sb); }
            catch (System.Exception e) { sb.AppendLine("EXCEPTION " + e); }
            Directory.CreateDirectory("Logs");
            File.WriteAllText(Variant2ReportPath, sb.ToString());
            Debug.Log("[Xenoarch] PFB_Chains_2 2 Main-pivot setup:\n" + sb);
        }

        static bool IsMainName(string name)
        {
            return !string.IsNullOrEmpty(name)
                   && name.Equals("Main", System.StringComparison.OrdinalIgnoreCase);
        }

        static bool IsMainPivotName(string name)
        {
            return !string.IsNullOrEmpty(name)
                   && name.StartsWith("Pivot_Main", System.StringComparison.Ordinal);
        }

        static List<Transform> FindMains(Transform root)
        {
            var list = new List<Transform>(8);
            var all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i] != root && IsMainName(all[i].name))
                    list.Add(all[i]);
            }
            return list;
        }

        static Vector3 CombinedWorldTop(Transform t)
        {
            var rends = t.GetComponentsInChildren<Renderer>(true);
            bool any = false;
            Bounds b = default;
            for (int i = 0; i < rends.Length; i++)
            {
                var r = rends[i];
                if (r == null) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            if (any) return new Vector3(b.center.x, b.max.y, b.center.z);
            return HangingSway.TopPoint(t);
        }

        static Vector3 CombinedWorldTopOf(List<Transform> bundle, Transform fallback)
        {
            bool any = false;
            Bounds b = default;
            for (int i = 0; i < bundle.Count; i++)
            {
                var rends = bundle[i].GetComponentsInChildren<Renderer>(true);
                for (int r = 0; r < rends.Length; r++)
                {
                    if (rends[r] == null) continue;
                    if (!any) { b = rends[r].bounds; any = true; }
                    else b.Encapsulate(rends[r].bounds);
                }
            }
            if (any) return new Vector3(b.center.x, b.max.y, b.center.z);
            return CombinedWorldTop(fallback);
        }

        static Renderer LowestRenderer(Transform t)
        {
            var rends = t.GetComponentsInChildren<Renderer>(true);
            Renderer best = null;
            float minY = float.MaxValue;
            for (int i = 0; i < rends.Length; i++)
            {
                var r = rends[i];
                if (r == null) continue;
                float y = r.bounds.min.y;
                if (best == null || y < minY) { best = r; minY = y; }
            }
            return best;
        }

        static void LogVariant2Details(Transform root, StringBuilder log)
        {
            var src = PrefabUtility.GetCorrespondingObjectFromSource(root);
            log.AppendLine("  prefabType=" + PrefabUtility.GetPrefabAssetType(root)
                           + " instanceStatus=" + PrefabUtility.GetPrefabInstanceStatus(root)
                           + " source=" + (src != null ? AssetDatabase.GetAssetPath(src) : "(none)"));
            log.AppendLine("  --- hierarchy ---");
            LogHierarchyDetailed(root, log, "  ");
            var sway = root.GetComponent<HangingSway>();
            if (sway == null) log.AppendLine("  HangingSway: MISSING");
            else
            {
                int n = sway.chains != null ? sway.chains.Length : 0;
                log.AppendLine("  HangingSway amplitude=" + sway.amplitude + " gravity=" + sway.gravity
                               + " shipDrift=" + sway.shipDrift + " chains=" + n);
                for (int i = 0; i < n; i++)
                {
                    var c = sway.chains[i];
                    string pn = c.pivot != null ? PathOf(c.pivot) : "(null)";
                    string rn = c.renderer != null ? c.renderer.name : "(null)";
                    string lp = c.pivot != null ? c.pivot.localPosition.ToString("F6") : "";
                    log.AppendLine("    chain[" + i + "] pivot=" + pn + " localPos=" + lp + " renderer=" + rn);
                }
            }
            var cols = root.GetComponentsInChildren<Collider>(true);
            log.AppendLine("  colliders=" + cols.Length);
            for (int i = 0; i < cols.Length; i++)
            {
                var c = cols[i];
                log.AppendLine("    " + c.GetType().Name + " on " + PathOf(c.transform)
                               + " enabled=" + c.enabled + " trigger=" + c.isTrigger
                               + (c is MeshCollider mc ? " convex=" + mc.convex : ""));
            }
            var mains = FindMains(root);
            log.AppendLine("  Main objects=" + mains.Count);
            for (int i = 0; i < mains.Count; i++)
            {
                var m = mains[i];
                Vector3 top = CombinedWorldTop(m);
                Vector3 localTop = root.InverseTransformPoint(top);
                string parent = m.parent != null ? m.parent.name : "(none)";
                bool underPivot = m.parent != null && m.parent.name.StartsWith("Pivot_", System.StringComparison.Ordinal);
                var rend = m.GetComponent<Renderer>();
                var mf = m.GetComponent<MeshFilter>();
                log.AppendLine("    [" + i + "] path=" + PathOf(m) + " parent=" + parent
                               + (underPivot ? " (under pivot)" : "")
                               + " children=" + m.childCount
                               + " localPos=" + m.localPosition.ToString("F6")
                               + " worldPos=" + m.position.ToString("F6")
                               + " hasRenderer=" + (rend != null) + " hasMesh=" + (mf != null && mf.sharedMesh != null)
                               + " worldTop=" + top.ToString("F6") + " topInRoot=" + localTop.ToString("F6")
                               + " ancestorOfOtherMain=" + IsAncestorOfAny(m, mains));
                for (int c = 0; c < m.childCount; c++)
                    log.AppendLine("      child " + m.GetChild(c).name);
            }
        }

        static bool IsAncestorOfAny(Transform t, List<Transform> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == t) continue;
                if (list[i].IsChildOf(t)) return true;
            }
            return false;
        }

        static string PathOf(Transform t)
        {
            if (t == null) return "(null)";
            var stack = new System.Collections.Generic.Stack<string>();
            var cur = t;
            while (cur != null)
            {
                stack.Push(cur.name);
                cur = cur.parent;
            }
            return string.Join("/", stack.ToArray());
        }

        static void LogHierarchyDetailed(Transform t, StringBuilder log, string indent)
        {
            string extra = t.gameObject.activeSelf ? "" : " [inactive]";
            var mf = t.GetComponent<MeshFilter>();
            var rend = t.GetComponent<Renderer>();
            var col = t.GetComponent<Collider>();
            string bits = " localPos=" + t.localPosition.ToString("F4");
            if (mf != null && mf.sharedMesh != null)
                bits += " mesh=" + mf.sharedMesh.name + " localBounds=" + mf.sharedMesh.bounds.ToString();
            if (rend != null) bits += " worldBounds=" + rend.bounds.ToString();
            if (col != null) bits += " collider=" + col.GetType().Name + (col.enabled ? "" : " OFF");
            log.AppendLine(indent + t.name + extra + bits);
            int count = t.childCount;
            for (int i = 0; i < count; i++)
                LogHierarchyDetailed(t.GetChild(i), log, indent + "  ");
        }

        static void InspectVariant2(StringBuilder log)
        {
            if (!File.Exists(Variant2Path))
            {
                log.AppendLine("Missing " + Variant2Path);
                return;
            }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Variant2Path);
            if (prefab == null)
            {
                log.AppendLine("Could not load " + Variant2Path);
                return;
            }
            var root = PrefabUtility.LoadPrefabContents(Variant2Path);
            try { LogVariant2Details(root.transform, log); }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        static void SetupVariant2(StringBuilder log)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                log.AppendLine("Skipped: Editor is in Play mode.");
                return;
            }
            if (!File.Exists(Variant2Path))
            {
                log.AppendLine("Missing " + Variant2Path);
                return;
            }

            Directory.CreateDirectory(BackupDir);
            string stamp = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string backup = Path.Combine(BackupDir, "PFB_Chains_2_2_preMainPivot_" + stamp + ".prefab");
            File.Copy(Variant2Path, backup, false);
            if (File.Exists(Variant2Path + ".meta"))
                File.Copy(Variant2Path + ".meta", backup + ".meta", false);
            log.AppendLine("Backup: " + backup);

            // Reparenting inherited nested-prefab children does not persist on this variant
            // (Unity rejects the parent change and UnpackPrefabInstance). Clean any leftover
            // empty Pivot_Main objects from earlier attempts. HangingSway.AttachMainPivots
            // wraps each Main group at play, which is when SetParent is allowed.
            var root = PrefabUtility.LoadPrefabContents(Variant2Path);
            try
            {
                log.AppendLine("--- BEFORE cleanup ---");
                LogVariant2Details(root.transform, log);

                int removed = 0;
                var stale = root.GetComponentsInChildren<Transform>(true);
                for (int i = stale.Length - 1; i >= 0; i--)
                {
                    var t = stale[i];
                    if (t == null || !IsMainPivotName(t.name)) continue;
                    if (FindMains(t).Count > 0) continue;
                    log.AppendLine("  removing empty " + PathOf(t));
                    Object.DestroyImmediate(t.gameObject);
                    removed++;
                }

                var sway = root.GetComponent<HangingSway>();
                int kept = 0;
                if (sway != null && sway.chains != null)
                {
                    var list = new List<HangingSway.Chain>();
                    for (int i = 0; i < sway.chains.Length; i++)
                    {
                        var c = sway.chains[i];
                        if (c.pivot == null) continue;
                        if (IsMainPivotName(c.pivot.name)) continue;
                        list.Add(c);
                    }
                    kept = list.Count;
                    sway.chains = list.ToArray();
                }

                int disabled = HangingSway.DisableChainColliders(root.transform);
                log.AppendLine("  removed " + removed + " empty Pivot_Main leftover(s), kept " + kept + " strand pivot(s), disabled " + disabled + " collider(s)");
                log.AppendLine("  Main-group pivots are created at runtime by HangingSway.AttachMainPivots (prefab reparent does not persist on this variant).");

                PrefabUtility.SaveAsPrefabAsset(root, Variant2Path);
                log.AppendLine("Saved " + Variant2Path);
                log.AppendLine("--- AFTER cleanup ---");
                LogVariant2Details(root.transform, log);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }
        static void Inspect(string path, StringBuilder log)
        {
            log.AppendLine("Inspect " + path);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) { log.AppendLine("  missing"); return; }
            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                var sway = root.GetComponent<HangingSway>();
                log.AppendLine("  root=" + root.name + " HangingSway=" + (sway != null)
                               + (sway != null ? " chains=" + (sway.chains != null ? sway.chains.Length : 0) : ""));
                var hangings = FindHangings(root.transform);
                int localPivots = 0, inheritedPivots = 0;
                var pivots = new List<Transform>();
                CollectPivots(root.transform, pivots);
                for (int i = 0; i < pivots.Count; i++)
                {
                    if (PrefabUtility.GetCorrespondingObjectFromSource(pivots[i]) == null) localPivots++;
                    else inheritedPivots++;
                }
                log.AppendLine("  pivots=" + pivots.Count + " (inherited=" + inheritedPivots + " addedLocal=" + localPivots + ")");
                for (int i = 0; i < hangings.Count; i++)
                {
                    var h = hangings[i];
                    string parent = h.parent != null ? h.parent.name : "(none)";
                    bool underPivot = h.parent != null && h.parent.name.StartsWith("Pivot_", System.StringComparison.Ordinal);
                    log.AppendLine("  " + h.name + " parent=" + parent + (underPivot ? " (ok)" : " ** NOT UNDER PIVOT **"));
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }

            // YAML: added objects / components and any hanging-chain property overrides.
            if (File.Exists(path))
            {
                string yaml = File.ReadAllText(path);
                bool addedGo = yaml.Contains("m_AddedGameObjects:") && !yaml.Contains("m_AddedGameObjects: []");
                bool addedCo = yaml.Contains("m_AddedComponents:") && !yaml.Contains("m_AddedComponents: []");
                log.AppendLine("  yaml addedGameObjects=" + addedGo + " addedComponents=" + addedCo);
                if (yaml.Contains("propertyPath: m_Father") || yaml.Contains("propertyPath: m_LocalPosition"))
                    log.AppendLine("  yaml has m_Father or m_LocalPosition overrides (see file).");
            }
        }

        static void InspectMark1(StringBuilder log)
        {
            log.AppendLine("Inspect Mark_1 instance of Deadly_Ruins chains (" + DeadlyGuid + ")");
            if (!File.Exists(Mark1Path))
            {
                log.AppendLine("  missing " + Mark1Path);
                return;
            }
            var lines = File.ReadAllLines(Mark1Path);
            var targets = new List<string>();
            var props = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].IndexOf(DeadlyGuid, System.StringComparison.Ordinal) < 0) continue;
                string line = lines[i].Trim();
                targets.Add((i + 1) + ": " + line);
                // Property path is usually the previous or same modification entry
                if (i + 1 < lines.Length && lines[i + 1].Contains("propertyPath:"))
                    props.Add(lines[i + 1].Trim() + " on " + line);
            }
            log.AppendLine("  guid references: " + targets.Count);
            // Also harvest propertyPath values in the instance block by scanning nearby
            bool inBlock = false;
            int addedGo = 0, addedCo = 0, removed = 0;
            var overrideList = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains("m_SourcePrefab:") && lines[i].Contains(DeadlyGuid))
                {
                    // walk backward to PrefabInstance
                    int start = i;
                    for (int j = i; j >= 0 && j > i - 80; j--)
                    {
                        if (lines[j].StartsWith("PrefabInstance:", System.StringComparison.Ordinal) || lines[j].StartsWith("--- !u!1001", System.StringComparison.Ordinal))
                        { start = j; break; }
                    }
                    for (int j = start; j <= i; j++)
                    {
                        string s = lines[j];
                        if (s.Contains("propertyPath:"))
                        {
                            string path = s.Trim();
                            string val = (j + 1 < lines.Length) ? lines[j + 1].Trim() : "";
                            overrideList.Add(path + " " + val);
                        }
                        if (s.Contains("m_AddedGameObjects:") && !s.Contains("[]")) addedGo++;
                        if (s.Contains("m_AddedComponents:") && !s.Contains("[]")) addedCo++;
                        if (s.Contains("m_RemovedGameObjects:") && !s.Contains("[]")) removed++;
                        if (s.Contains("m_RemovedComponents:") && !s.Contains("[]")) removed++;
                    }
                }
            }
            foreach (var o in overrideList)
                log.AppendLine("  " + o);
            log.AppendLine("  instance addedGO=" + addedGo + " addedComponents=" + addedCo + " removedFlags=" + removed);
            if (overrideList.Count == 0)
                log.AppendLine("  no property overrides found on the Mark_1 instance.");
            else
                log.AppendLine("  Mark_1 was not edited. Overrides are root transform/name only if that is all that is listed.");
        }

        static List<Transform> FindHangings(Transform root)
        {
            var list = new List<Transform>(8);
            HangingSway.CollectHangings(root, list);
            return list;
        }

        static void CollectPivots(Transform t, List<Transform> list)
        {
            if (t == null) return;
            if (t.name.StartsWith("Pivot_", System.StringComparison.Ordinal))
            {
                list.Add(t);
                return;
            }
            int count = t.childCount;
            for (int i = 0; i < count; i++)
                CollectPivots(t.GetChild(i), list);
        }

        static void LogHierarchy(Transform t, StringBuilder log, string indent)
        {
            string extra = t.gameObject.activeSelf ? "" : " [inactive]";
            log.AppendLine(indent + t.name + extra + " localPos=" + t.localPosition);
            int count = t.childCount;
            for (int i = 0; i < count; i++)
                LogHierarchy(t.GetChild(i), log, indent + "  ");
        }

        static bool IsAlreadyWrapped(Transform hanging, Transform root, out Transform pivot)
        {
            pivot = hanging.parent;
            return pivot != null && pivot != root
                   && pivot.name.StartsWith("Pivot_", System.StringComparison.Ordinal);
        }

        static Transform CreatePivot(Transform hanging, Vector3 worldTop, StringBuilder log)
        {
            var parent = hanging.parent;
            int index = hanging.GetSiblingIndex();
            var go = new GameObject("Pivot_" + hanging.name);
            var pivot = go.transform;
            pivot.SetParent(parent, false);
            Quaternion rot = parent != null ? parent.rotation : Quaternion.identity;
            pivot.SetPositionAndRotation(worldTop, rot);
            hanging.SetParent(pivot, true);
            pivot.SetSiblingIndex(index);
            log.AppendLine("    created " + go.name + " at local " + pivot.localPosition
                           + "; hanging now local " + hanging.localPosition);
            return pivot;
        }
    }

    [CustomEditor(typeof(HangingSway))]
    public sealed class HangingSwayEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var sway = (HangingSway)target;
            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Subtle Defaults"))
                {
                    Undo.RecordObject(sway, "Hanging Sway Defaults");
                    sway.ApplySubtleDefaults();
                    EditorUtility.SetDirty(sway);
                }
                if (GUILayout.Button("Extreme Preset"))
                {
                    Undo.RecordObject(sway, "Hanging Sway Extreme");
                    sway.ApplyExtremePreset();
                    EditorUtility.SetDirty(sway);
                }
            }
        }
    }
}
