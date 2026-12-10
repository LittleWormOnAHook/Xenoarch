using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace DMI.Xenoarch.Experimental.VoxelPatch.EditorTools
{
    /// <summary>
    /// Phase 0 editor tooling (t1302u). Never enters Play mode and never touches open or production scenes:
    /// - "bench": Edit-mode functional test and informational timing. Builds hidden (HideAndDontSave) patches far from
    ///   the scene origin, without renderers, runs the scripted scenario three times (run 1 = warm-up), verifies, and writes
    ///   Logs/VoxelPatch/phase0_editor_*.md. Editor numbers are informational; the Development player decides acceptance.
    /// - "scene": creates the standalone test scene and its material inside the experimental folder (new files only).
    /// Triggered by Temp/xenoarch_voxelpatch.trigger containing "bench" or "scene", or by the Tools menu.
    /// </summary>
    [InitializeOnLoad]
    static class VoxelPatchPhase0Tool
    {
        public const string Trigger = "Temp/xenoarch_voxelpatch.trigger";
        public const string Folder = "Assets/_Project/Experimental/VoxelPatch";
        public const string ScenePath = Folder + "/Scenes/VoxelPatch_Phase0.unity";
        public const string MaterialPath = Folder + "/Scenes/VoxelPatch_Phase0_Ground.mat";
        const string LogDir = "Logs/VoxelPatch";
        static double _next;

        static VoxelPatchPhase0Tool() { EditorApplication.update += Poll; }

        [MenuItem("Tools/Xenoarch/Experimental/Voxel Patch Phase 0/Run Edit-mode Test")]
        static void MenuBench() => RunBench();

        [MenuItem("Tools/Xenoarch/Experimental/Voxel Patch Phase 0/Create Test Scene")]
        static void MenuScene() => CreateScene();

        static bool Busy => EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                            EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer;

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (Busy || !File.Exists(Trigger)) return;
            string what = "";
            try { what = File.ReadAllText(Trigger).Trim().ToLowerInvariant(); File.Delete(Trigger); } catch { return; }
            if (what == "scene") CreateScene(); else if (what == "regress") RunRegress(); else if (what == "sizebench") RunSizeBench(); else if (what == "digsize") RunDigSize(); else if (what == "hardness") RunHardness(); else RunBench();
        }

        static void WriteResult(string line)
        {
            Directory.CreateDirectory(LogDir);
            File.WriteAllText(Path.Combine(LogDir, "last_result.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}\n");
        }

        static void RunBench()
        {
            if (Busy) { WriteResult("SKIPPED editor busy (Play mode, compiling or building)"); return; }
            var active = SceneManager.GetActiveScene();
            bool dirtyBefore = active.isDirty;
            const int Runs = 3;
            var hashes = new ulong[Runs];
            var report = new StringBuilder();
            int failed = 0, passed = 0;
            string err = null;
            for (int run = 0; run < Runs && err == null; run++)
            {
                GameObject rootGo = null;
                VoxelPatch patch = null;
                try
                {
                    rootGo = EditorUtility.CreateGameObjectWithHideFlags("[VoxelPatchPhase0Test]", HideFlags.HideAndDontSave);
                    rootGo.transform.position = new Vector3(5000f, -2000f, 5000f); // far from any scene content
                    var cfg = new VoxelPatchConfig();
                    patch = new VoxelPatch(cfg, rootGo.transform, null, withRenderers: false, objectFlags: HideFlags.HideAndDontSave,
                        createObject: n => EditorUtility.CreateGameObjectWithHideFlags(n, HideFlags.HideAndDontSave));
                    var sc = new VoxelPatchScenario(patch);
                    var clock = Stopwatch.StartNew();
                    sc.Start();
                    while (!sc.Finished && clock.Elapsed.TotalSeconds < 90)
                    {
                        sc.Frame(clock.Elapsed.TotalSeconds, 0);
                        System.Threading.Thread.Sleep(15); // ~60 Hz frame pacing; workers keep running
                    }
                    if (!sc.Finished) { err = $"run {run + 1} timed out in phase {sc.Current}"; break; }
                    sc.Verify();
                    hashes[run] = sc.Hash;
                    passed += sc.Passed; failed += sc.Failed;
                    string env = $"Edit mode (informational; no rendering, synthetic 15 ms frame pacing). {(run == 0 ? "Warm-up run (JIT, first Burst use)." : "Measured run.")} Unity {Application.unityVersion}, {SystemInfo.processorType}.";
                    report.Append(sc.Markdown($"Voxel patch Phase 0, Edit-mode run {run + 1}", env)).Append('\n');
                }
                catch (Exception e) { err = $"run {run + 1}: {e.GetType().Name}: {e.Message}"; Debug.LogException(e); }
                finally
                {
                    patch?.Dispose();
                    if (rootGo != null) Object.DestroyImmediate(rootGo);
                }
            }
            bool same = err == null && hashes[1] == hashes[0] && hashes[2] == hashes[0];
            bool dirtyAfter = SceneManager.GetActiveScene().isDirty;
            var head = new StringBuilder();
            head.Append($"# Voxel patch Phase 0, Edit-mode test ({DateTime.Now:yyyy-MM-dd HH:mm:ss})\n\n");
            head.Append(err != null ? $"ERROR: {err}\n\n" : "");
            head.Append($"Determinism: hashes {hashes[0]:X16}, {hashes[1]:X16}, {hashes[2]:X16} ({(same ? "identical" : "DIFFERENT")}).\n");
            head.Append($"Checks: {passed} passed, {failed} failed over {Runs} runs. Active scene '{active.name}' dirty before/after: {dirtyBefore}/{dirtyAfter}.\n\n");
            Directory.CreateDirectory(LogDir);
            string path = Path.Combine(LogDir, $"phase0_editor_{DateTime.Now:yyyyMMdd_HHmmss}.md");
            File.WriteAllText(path, head.ToString() + report, new UTF8Encoding(false));
            string line = $"{(err == null && failed == 0 && same ? "OK" : "FAIL")} checks {passed}/{passed + failed} hashes {(same ? "identical" : "different")} sceneDirty {dirtyBefore}->{dirtyAfter} report {path}{(err != null ? " error " + err : "")}";
            WriteResult(line);
            Debug.Log("[VoxelPatch] Edit-mode test: " + line);
        }

        /// <summary>Patch size bench (32 m vs 40 m dig patches, measured). Hidden patches only; never enters Play.</summary>
        static void RunDigSize()
        {
            if (Busy) { WriteResult("SKIPPED digsize: editor busy (Play mode, compiling or building)"); return; }
            bool dirtyBefore = SceneManager.GetActiveScene().isDirty;
            string err = null, md = "", summary = "";
            try { md = VoxelPatchDigSizeBench.RunAll(out summary); }
            catch (Exception e) { err = $"{e.GetType().Name}: {e.Message}"; Debug.LogException(e); }
            bool dirtyAfter = SceneManager.GetActiveScene().isDirty;
            Directory.CreateDirectory(LogDir);
            string path = Path.Combine(LogDir, $"digsize_{DateTime.Now:yyyyMMdd_HHmmss}.md");
            File.WriteAllText(path, (err != null ? "ERROR: " + err + "\n\n" : "") + md, new UTF8Encoding(false));
            WriteResult($"{(err == null ? "OK" : "FAIL")} digsize {summary} sceneDirty {dirtyBefore}->{dirtyAfter} report {path}{(err != null ? " error " + err : "")}");
        }

        /// <summary>Phase 3 hardness bench (held volumes per class x tool x strength, regolith deviation, edit-job ms). Hidden patches only; never enters Play.</summary>
        static void RunHardness()
        {
            if (Busy) { WriteResult("SKIPPED hardness: editor busy (Play mode, compiling or building)"); return; }
            bool dirtyBefore = SceneManager.GetActiveScene().isDirty;
            string err = null, md = "", summary = "";
            try { md = VoxelPatchHardnessBench.RunAll(out summary); }
            catch (Exception e) { err = $"{e.GetType().Name}: {e.Message}"; Debug.LogException(e); }
            bool dirtyAfter = SceneManager.GetActiveScene().isDirty;
            Directory.CreateDirectory(LogDir);
            string path = Path.Combine(LogDir, $"hardness_{DateTime.Now:yyyyMMdd_HHmmss}.md");
            File.WriteAllText(path, (err != null ? "ERROR: " + err + "\n\n" : "") + md, new UTF8Encoding(false));
            WriteResult($"{(err == null && !md.Contains("FAIL") ? "OK" : "FAIL")} hardness {summary} sceneDirty {dirtyBefore}->{dirtyAfter} report {path}{(err != null ? " error " + err : "")}");
        }

        static void RunSizeBench()
        {
            if (Busy) { WriteResult("SKIPPED sizebench: editor busy (Play mode, compiling or building)"); return; }
            bool dirtyBefore = SceneManager.GetActiveScene().isDirty;
            string err = null, md = "", summary = "";
            try { md = VoxelPatchSizeBench.RunAll(out summary); }
            catch (Exception e) { err = $"{e.GetType().Name}: {e.Message}"; Debug.LogException(e); }
            bool dirtyAfter = SceneManager.GetActiveScene().isDirty;
            Directory.CreateDirectory(LogDir);
            string path = Path.Combine(LogDir, $"sizebench_{DateTime.Now:yyyyMMdd_HHmmss}.md");
            File.WriteAllText(path, (err != null ? "ERROR: " + err + "\n\n" : "") + md, new UTF8Encoding(false));
            WriteResult($"{(err == null ? "OK" : "FAIL")} sizebench {summary} sceneDirty {dirtyBefore}->{dirtyAfter} report {path}{(err != null ? " error " + err : "")}");
        }

        [MenuItem("Tools/Xenoarch/Experimental/Voxel Patch Phase 0/Run Regression Checks")]
        static void MenuRegress() => RunRegress();

        /// <summary>Edit-mode regression checks for the hand-test failures (holes, stuck on added terrain, buffer ring). Hidden patches only.</summary>
        static void RunRegress()
        {
            if (Busy) { WriteResult("SKIPPED regress: editor busy (Play mode, compiling or building)"); return; }
            var made = new System.Collections.Generic.List<GameObject>();
            var reg = new VoxelPatchRegression();
            int n = 0;
            reg.Make = cfg =>
            {
                var go = EditorUtility.CreateGameObjectWithHideFlags("[VoxelPatchRegress]", HideFlags.HideAndDontSave);
                go.transform.position = new Vector3(5000f + 100f * n++, -2000f, 5000f);
                made.Add(go);
                return new VoxelPatch(cfg, go.transform, null, withRenderers: false, objectFlags: HideFlags.HideAndDontSave,
                    createObject: nm => EditorUtility.CreateGameObjectWithHideFlags(nm, HideFlags.HideAndDontSave));
            };
            reg.MakeRendered = cfg =>
            {
                var go = EditorUtility.CreateGameObjectWithHideFlags("[VoxelPatchRegress]", HideFlags.HideAndDontSave);
                go.transform.position = new Vector3(5000f + 100f * n++, -2000f, 5000f);
                made.Add(go);
                return new VoxelPatch(cfg, go.transform, null, withRenderers: true, objectFlags: HideFlags.HideAndDontSave,
                    createObject: nm => EditorUtility.CreateGameObjectWithHideFlags(nm, HideFlags.HideAndDontSave));
            };
            reg.Release = pt => { var root = pt.Root.gameObject; pt.Dispose(); if (root != null) Object.DestroyImmediate(root); };
            string err = null;
            var clock = Stopwatch.StartNew();
            try { reg.RunAll(); }
            catch (Exception e) { err = $"{e.GetType().Name}: {e.Message}"; Debug.LogException(e); }
            Directory.CreateDirectory(LogDir);
            string path = Path.Combine(LogDir, $"regress_{DateTime.Now:yyyyMMdd_HHmmss}.md");
            File.WriteAllText(path, $"# Voxel patch regression checks ({DateTime.Now:yyyy-MM-dd HH:mm:ss}, {clock.Elapsed.TotalSeconds:0.0} s, Unity {Application.unityVersion})\n\n" +
                (err != null ? "ERROR: " + err + "\n\n" : "") + reg.Markdown(), new UTF8Encoding(false));
            string line = $"{(err == null && reg.Failed == 0 ? "OK" : "FAIL")} regress {reg.Passed}/{reg.Passed + reg.Failed} report {path}{(err != null ? " error " + err : "")}";
            WriteResult(line);
            Debug.Log("[VoxelPatch] Regression: " + line);
        }

        static void CreateScene()
        {
            if (Busy) { WriteResult("SKIPPED scene: editor busy"); return; }
            if (File.Exists(ScenePath)) { WriteResult("scene exists already: " + ScenePath); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            var mat = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (mat == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Lit");
                mat = new Material(shader) { name = "VoxelPatch_Phase0_Ground", color = new Color(0.55f, 0.5f, 0.45f) };
                AssetDatabase.CreateAsset(mat, MaterialPath);
            }
            var previousActive = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                SceneManager.SetActiveScene(scene); // new objects go into the test scene, never the open scene
                var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
                var cam = camGo.AddComponent<Camera>();
                cam.farClipPlane = 500f;
                camGo.transform.position = new Vector3(-8f, 22f, -8f);
                camGo.transform.LookAt(new Vector3(16f, 6f, 16f));
                SceneManager.MoveGameObjectToScene(camGo, scene);
                var lightGo = new GameObject("Directional Light");
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.shadows = LightShadows.Soft;
                lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
                SceneManager.MoveGameObjectToScene(lightGo, scene);
                var runnerGo = new GameObject("VoxelPatchTestRunner");
                var runner = runnerGo.AddComponent<VoxelPatchTestRunner>();
                runner.material = mat;
                SceneManager.MoveGameObjectToScene(runnerGo, scene);
                EditorSceneManager.SaveScene(scene, ScenePath);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
                if (previousActive.IsValid()) SceneManager.SetActiveScene(previousActive);
            }
            AssetDatabase.SaveAssets();
            WriteResult("scene created: " + ScenePath);
        }
    }
}
