using System;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Profiling;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Phase 0 Play-mode / Development-player benchmark for the isolated test scene only. Runs the scripted scenario
    /// <see cref="runs"/> times (fresh patch each time), frame by frame, verifies each run, compares voxel hashes, and writes a
    /// report to persistentDataPath/Benchmarks/voxelpatch_phase0_*.md. With -voxelpatchbench on the command line the player
    /// quits when done. No OnGUI while measuring (it would allocate).
    /// </summary>
    public class VoxelPatchTestRunner : MonoBehaviour
    {
        public VoxelPatchConfig config = new VoxelPatchConfig();
        public Material material;
        [Min(1)] public int runs = 3;
        public float strokesPerSecond = 15f;
        public bool runOnStart = true;

        VoxelPatch _patch;
        VoxelPatchScenario _scenario;
        int _run;
        bool _done;
        string _summary = "";
        readonly StringBuilder _report = new StringBuilder();
        readonly ulong[] _hashes = new ulong[16];
        ProfilerRecorder _gcFrame, _mainThread;
        readonly SampleBuffer _gcFrameBytes = new SampleBuffer(60000), _mainThreadMs = new SampleBuffer(60000);
        Transform _root;
        bool _quitWhenDone;

        void Start()
        {
            foreach (var a in Environment.GetCommandLineArgs())
                if (string.Equals(a, "-voxelpatchbench", StringComparison.OrdinalIgnoreCase)) _quitWhenDone = true;
            Application.runInBackground = true;
            _gcFrame = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            _mainThread = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 1);
            if (runOnStart || _quitWhenDone) BeginRun();
        }

        void BeginRun()
        {
            if (_root != null) Destroy(_root.gameObject);
            _root = new GameObject($"VoxelPatch_Run{_run + 1}").transform;
            _root.SetParent(transform, false);
            _patch = new VoxelPatch(config, _root, material, withRenderers: true);
            _scenario = new VoxelPatchScenario(_patch, strokesPerSecond);
            _scenario.Start();
        }

        void Update()
        {
            if (_done || _scenario == null) return;
            bool session = _scenario.Current != VoxelPatchScenario.Phase.Generate;
            _scenario.Frame(Time.realtimeSinceStartupAsDouble, Time.unscaledDeltaTime * 1000.0);
            if (session)
            {
                if (_gcFrame.Valid) _gcFrameBytes.Add(_gcFrame.LastValue);
                if (_mainThread.Valid) _mainThreadMs.Add(_mainThread.LastValue / 1e6);
            }
            if (!_scenario.Finished) return;

            _scenario.Verify();
            _hashes[Mathf.Min(_run, _hashes.Length - 1)] = _scenario.Hash;
            string env = $"Run {_run + 1} of {runs}. {(Application.isEditor ? "Editor Play mode" : (Debug.isDebugBuild ? "Development player" : "Release player"))}, Unity {Application.unityVersion}, {SystemInfo.processorType}, {SystemInfo.graphicsDeviceName}, {Screen.width}x{Screen.height}, vSync {QualitySettings.vSyncCount}.";
            _report.Append(_scenario.Markdown($"Voxel patch Phase 0, run {_run + 1}", env)).Append('\n');
            _report.Append(_gcFrameBytes.Row("Whole-frame GC allocated (ProfilerRecorder, all code)", "bytes")).Append('\n');
            _report.Append(_mainThreadMs.Row("Whole-frame main thread (ProfilerRecorder)")).Append("\n\n");
            _gcFrameBytes.Clear(); _mainThreadMs.Clear();
            _patch.Dispose();
            _patch = null;
            _run++;
            if (_run < runs) { BeginRun(); return; }
            Finish();
        }

        void Finish()
        {
            _done = true;
            bool same = true;
            for (int i = 1; i < runs && i < _hashes.Length; i++) same &= _hashes[i] == _hashes[0];
            var sb = new StringBuilder();
            sb.Append($"# Voxel patch Phase 0 benchmark ({DateTime.Now:yyyy-MM-dd HH:mm:ss})\n\nDeterminism: {runs} runs, hashes ");
            for (int i = 0; i < runs && i < _hashes.Length; i++) sb.Append(i > 0 ? ", " : "").Append(_hashes[i].ToString("X16"));
            sb.Append(same ? " (identical)\n\n" : " (DIFFERENT)\n\n");
            sb.Append(_report);
            string dir = Path.Combine(Application.persistentDataPath, "Benchmarks");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"voxelpatch_phase0_{DateTime.Now:yyyyMMdd_HHmmss}{(Application.isEditor ? "_editor" : "_player")}.md");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            _summary = $"Voxel patch Phase 0 done: {runs} runs, hashes {(same ? "identical" : "DIFFERENT")}. Report: {path}";
            Debug.Log("[VoxelPatch] " + _summary);
            if (_quitWhenDone && !Application.isEditor) Application.Quit();
        }

        void OnGUI()
        {
            if (!_done) return; // no GUI while measuring
            GUI.Label(new Rect(10, 10, 1400, 40), _summary);
        }

        void OnDestroy()
        {
            _patch?.Dispose();
            _gcFrame.Dispose();
            _mainThread.Dispose();
        }
    }
}
