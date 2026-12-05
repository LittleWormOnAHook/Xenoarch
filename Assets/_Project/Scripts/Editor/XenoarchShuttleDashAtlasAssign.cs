using System.IO;
using System.Text;
using DMI.Xenoarch.SpaceFlight;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// One-shot: assign ShuttleDash_Atlas.mat to the four dash glasses on Mark_2 Shuttle.prefab
    /// (material slot 0 only). Does not edit Mark_1_StandMode or Ship_Starter. Triggered by
    /// Temp/xenoarch_shuttle_dash_atlas.trigger when the Editor is not in Play mode.
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchShuttleDashAtlasAssign
    {
        public const string Trigger = "Temp/xenoarch_shuttle_dash_atlas.trigger";
        public const string RegionTrigger = "Temp/xenoarch_shuttle_dash_regions.trigger";
        public const string Log = "Logs/xenoarch_shuttle_dash_atlas.txt";
        const string PrefabPath = "Assets/_Project/Prefabs/Vehicles and Ships/Mark_2 Shuttle.prefab";
        const string MatPath = "Assets/_Project/Materials/ShuttleDash/ShuttleDash_Atlas.mat";

        static XenoarchShuttleDashAtlasAssign() => EditorApplication.delayCall += TryRun;

        internal static void TryRun()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            bool run = false;
            if (File.Exists(Trigger)) { File.Delete(Trigger); run = true; }
            if (File.Exists(RegionTrigger)) { File.Delete(RegionTrigger); run = true; }
            if (run) Run();
        }

        [MenuItem("Xenoarch/Assign Shuttle Dash Atlas Material")]
        static void Run()
        {
            var sb = new StringBuilder();
            void L(string s) { sb.AppendLine(s); Debug.Log("[ShuttleDashAtlas] " + s); }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                L("skipped: Editor is in Play mode");
                Flush(sb);
                return;
            }

            var mat = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
            if (mat == null)
            {
                L("FAILED: missing " + MatPath);
                Flush(sb);
                return;
            }

            var contents = PrefabUtility.LoadPrefabContents(PrefabPath);
            if (contents == null)
            {
                L("FAILED: could not load " + PrefabPath);
                Flush(sb);
                return;
            }

            try
            {
                int assigned = 0;
                var renderers = contents.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    var r = renderers[i];
                    if (r == null) continue;
                    if (!IsDashGlass(r)) continue;
                    var mats = r.sharedMaterials;
                    if (mats == null || mats.Length == 0)
                    {
                        r.sharedMaterial = mat;
                    }
                    else
                    {
                        // Touch only slot 0 (the glass itself; these four renderers have a single slot).
                        mats[0] = mat;
                        r.sharedMaterials = mats;
                    }
                    assigned++;
                    var filter = r.GetComponent<MeshFilter>();
                    string uv = "uv n/a";
                    if (filter != null && filter.sharedMesh != null && filter.sharedMesh.isReadable && filter.sharedMesh.uv != null && filter.sharedMesh.uv.Length > 0)
                    {
                        var uvs = filter.sharedMesh.uv;
                        float minU = float.PositiveInfinity, minV = float.PositiveInfinity, maxU = float.NegativeInfinity, maxV = float.NegativeInfinity;
                        for (int k = 0; k < uvs.Length; k++)
                        {
                            if (uvs[k].x < minU) minU = uvs[k].x;
                            if (uvs[k].y < minV) minV = uvs[k].y;
                            if (uvs[k].x > maxU) maxU = uvs[k].x;
                            if (uvs[k].y > maxV) maxV = uvs[k].y;
                        }
                        uv = $"uv U[{minU:0.###}..{maxU:0.###}] V[{minV:0.###}..{maxV:0.###}] verts={uvs.Length}";
                    }
                    else if (filter != null && filter.sharedMesh != null)
                        uv = "uv not readable (mesh " + filter.sharedMesh.name + ")";
                    L($"assigned slot 0 on {PathOf(r.transform)} materials={r.sharedMaterials.Length} {uv}");
                    var kind = ShuttleDashScreenRegion.KindFromCockpitPanel(r.transform);
                    var reg = r.GetComponent<ShuttleDashScreenRegion>();
                    if (reg == null) reg = r.gameObject.AddComponent<ShuttleDashScreenRegion>();
                    reg.region = kind;
                    if (reg.brightness <= 0f) reg.brightness = 1f;
                    L($"region {kind} on {PathOf(r.transform)}");

                }
                PrefabUtility.SaveAsPrefabAsset(contents, PrefabPath);
                L($"saved {PrefabPath} ({assigned} glasses)");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
            Flush(sb);
        }

        static bool IsDashGlass(MeshRenderer r)
        {
            if (r == null) return false;
            if (r.name.Equals("Screen_Main", System.StringComparison.OrdinalIgnoreCase)) return true;
            if (r.name != "Screen") return false;
            for (var p = r.transform; p != null; p = p.parent)
            {
                if (p.name == "P_Panel_Screen_01" || p.name == "P_Panel_Screen_02" || p.name == "P_Panel_Screen_03")
                    return true;
            }
            return false;
        }

        static string PathOf(Transform t)
        {
            string s = t.name;
            for (var p = t.parent; p != null; p = p.parent) s = p.name + "/" + s;
            return s;
        }

        static void Flush(StringBuilder sb)
        {
            try
            {
                Directory.CreateDirectory("Logs");
                File.WriteAllText(Log, sb.ToString());
            }
            catch { /* tooling only */ }
        }
    }
}