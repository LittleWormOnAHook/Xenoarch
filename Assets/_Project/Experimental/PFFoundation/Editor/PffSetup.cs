// PFFoundation editor setup (worktree only): copies native PF scenes into this folder (originals untouched), adds the PFF rig,
// scales the Lunara copies, builds a Windows development player, and starts Editor play runs. Run in batchmode with -executeMethod.
using System.Collections.Generic;
using System.IO;
using DMI.Xenoarch.Experimental.PFFoundation;
using SpaceGraphicsToolkit.Landscape;
using SpaceGraphicsToolkit.Sky;
using SpaceGraphicsToolkit.Cloud;
using SpaceGraphicsToolkit.Ocean;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation.Editor
{
    public static class PffSetup
    {
        const string Src = "Assets/Plugins/CW/Planet Forge/Scenes/";
        const string Dst = "Assets/_Project/Experimental/PFFoundation/Scenes/";
        struct Spec { public string src, dst; public float scale; public bool collider, gravity, lab; }
        static readonly Spec[] Specs =
        {
            new Spec { src = "Alythar - Earth Sized (Surface)", dst = "PFF_Alythar_Surface", scale = 1, lab = true },
            new Spec { src = "Draxxor - Earth Sized (Surface)", dst = "PFF_Draxxor_Surface", scale = 1, collider = true, gravity = true },
            new Spec { src = "Bryndor - Earth Sized (Surface)", dst = "PFF_Bryndor_Surface", scale = 1, collider = true, gravity = true },
            new Spec { src = "Lunara - Earth Sized (Orbit)", dst = "PFF_Lunara_5000km", scale = 1, collider = true, gravity = true },
            new Spec { src = "Lunara - Earth Sized (Orbit)", dst = "PFF_Lunara_500km", scale = 0.1f, collider = true, gravity = true },
            new Spec { src = "Lunara - Earth Sized (Orbit)", dst = "PFF_Lunara_50km", scale = 0.01f, collider = true, gravity = true },
            new Spec { src = "Ophyria", dst = "PFF_Ophyria_Showcase", scale = 1 },
        };
        public static string[] ScenePaths()
        {
            var l = new List<string> { Dst + "PFF_Launcher.unity" }; foreach (var s in Specs) l.Add(Dst + s.dst + ".unity"); return l.ToArray();
        }

        [MenuItem("Xenoarch/Experimental/PF Foundation/Create Scenes")]
        public static void CreateAll()
        {
            Directory.CreateDirectory(Dst);
            var log = new System.Text.StringBuilder();
            // launcher
            var ls = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var cam = new GameObject("Main Camera", typeof(Camera)); cam.tag = "MainCamera";
            new GameObject("PFF Launcher", typeof(PffLauncher));
            EditorSceneManager.SaveScene(ls, Dst + "PFF_Launcher.unity");
            foreach (var s in Specs)
            {
                string dst = Dst + s.dst + ".unity";
                if (!File.Exists(dst)) { if (!AssetDatabase.CopyAsset(Src + s.src + ".unity", dst)) { log.AppendLine("COPY FAILED " + s.src); continue; } }
                var sc = EditorSceneManager.OpenScene(dst, OpenSceneMode.Single);
                var land = Object.FindAnyObjectByType<SgtSphereLandscape>();
                if (s.scale != 1f && land != null)
                {
                    float f = s.scale; land.Radius *= f;
                    foreach (var k in Object.FindObjectsByType<SgtSky>(FindObjectsSortMode.None)) { k.InnerMeshRadius *= f; k.Height *= f; }
                    foreach (var k in Object.FindObjectsByType<SgtCloud>(FindObjectsSortMode.None)) { k.OuterRadius *= f; k.InnerRadius *= f; }
                    foreach (var k in Object.FindObjectsByType<SgtOcean>(FindObjectsSortMode.None)) k.Radius *= f;
                    var c = Camera.main; if (c != null) { var lp = land.transform.position; var d = c.transform.position - lp; c.transform.position = lp + d.normalized * land.Radius * 3f; }
                    EditorUtility.SetDirty(land);
                }
                var old = GameObject.Find("PFF Rig"); if (old != null) Object.DestroyImmediate(old);
                var rig = new GameObject("PFF Rig");
                var b = rig.AddComponent<PffBootstrap>(); b.addCollider = s.collider; b.addGravity = s.gravity;
                rig.AddComponent<PffFlight>(); rig.AddComponent<PffPerf>(); rig.AddComponent<PffRoute>();
                if (s.lab) rig.AddComponent<PffHoleLab>();
                EditorSceneManager.MarkSceneDirty(sc); EditorSceneManager.SaveScene(sc);
                log.AppendLine(s.dst + " <- " + s.src + " radius=" + (land != null ? land.Radius : -1) + " collider=" + s.collider + " gravity=" + s.gravity + " lab=" + s.lab);
            }
            AssetDatabase.SaveAssets();
            File.WriteAllText("Logs/pff_setup.txt", log.ToString()); Debug.Log("[PFF] setup\n" + log);
        }

        public static void BuildDev()
        {
            var opt = new BuildPlayerOptions { scenes = ScenePaths(), locationPathName = "Builds/PFF/PFF.exe", target = BuildTarget.StandaloneWindows64, options = BuildOptions.Development };
            var r = BuildPipeline.BuildPlayer(opt);
            File.WriteAllText("Logs/pff_build.txt", r.summary.result + " size=" + r.summary.totalSize + " time=" + r.summary.totalTime + " errors=" + r.summary.totalErrors + " warnings=" + r.summary.totalWarnings);
            Debug.Log("[PFF] build " + r.summary.result);
            if (Application.isBatchMode) EditorApplication.Exit(r.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded ? 0 : 1);
        }

        public static void BuildDevScripts()
        {
            var opt = new BuildPlayerOptions { scenes = ScenePaths(), locationPathName = "Builds/PFF/PFF.exe", target = BuildTarget.StandaloneWindows64, options = BuildOptions.Development | BuildOptions.BuildScriptsOnly };
            var r = BuildPipeline.BuildPlayer(opt);
            File.WriteAllText("Logs/pff_build_scripts.txt", r.summary.result + " time=" + r.summary.totalTime + " errors=" + r.summary.totalErrors);
            if (Application.isBatchMode) EditorApplication.Exit(r.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded ? 0 : 1);
        }

        /// <summary>Editor play run: -executeMethod ...PffSetup.EditorPlay -pff-scene NAME (plus the usual -pff-* args).</summary>
        public static void EditorPlay()
        {
            string n = PffArgs.Get("scene", "PFF_Alythar_Surface");
            EditorSceneManager.OpenScene(Dst + n + ".unity", OpenSceneMode.Single);
            EditorApplication.isPlaying = true;
        }
    }
}
