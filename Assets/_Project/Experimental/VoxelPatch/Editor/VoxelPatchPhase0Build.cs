using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.EditorTools
{
    /// <summary>
    /// Builds ONLY the Phase 0 test scene as a Development player into _AgentBuilds/VoxelPatchPhase0, without touching
    /// Build Settings or the active build profile's scene list. Prepared for Phase 0; run only with Anthony's OK (it ties
    /// up the editor). Run the result with -voxelpatchbench to benchmark and quit.
    /// </summary>
    static class VoxelPatchPhase0Build
    {
        public const string Output = "_AgentBuilds/VoxelPatchPhase0/VoxelPatchPhase0.exe";

        [MenuItem("Tools/Xenoarch/Experimental/Voxel Patch Phase 0/Build Test Scene Player (Development)")]
        public static void Build()
        {
            if (!File.Exists(VoxelPatchPhase0Tool.ScenePath)) { Debug.LogError("[VoxelPatch] Test scene missing: " + VoxelPatchPhase0Tool.ScenePath); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(Output));
            var options = new BuildPlayerOptions
            {
                scenes = new[] { VoxelPatchPhase0Tool.ScenePath },
                locationPathName = Output,
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.Development
            };
            var report = BuildPipeline.BuildPlayer(options);
            Debug.Log($"[VoxelPatch] Test scene build: {report.summary.result}, {report.summary.totalErrors} errors, {report.summary.totalWarnings} warnings, output {Output}");
        }
    }
}
