using System.Collections.Generic;
using System.Reflection;
using System.Text;
using SpaceGraphicsToolkit.Landscape;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;

namespace DMI.Xenoarch.Integrations.PlanetForge
{
    /// <summary>
    /// Zeno3 2026-12-14 (FTL arrival terrain hitch diagnosis). Lightweight hitch attribution, no deep profiling:
    /// a handful of ProfilerRecorders on built-in player/editor loop markers plus SGT landscape counters (visual chunk
    /// count, pending chunk jobs, rebuild flag, feature-child transform hash: the editor-only SGT check that triggers
    /// a full synchronous Rebuild()). Logs one <c>[TerrainHitch]</c> line per frame slower than <see cref="HitchMs"/>.
    /// Read-only: never touches SGT state. Editor / development builds only. Disable with <see cref="Enabled"/>.
    /// </summary>
    [DefaultExecutionOrder(-32000)]
    public sealed class TerrainHitchProbe : MonoBehaviour
    {
        public static bool Enabled = true;
        public static float HitchMs = 150f;

        static readonly string[] MarkerNames =
        {
            "PlayerLoop", "EditorLoop",
            "Update.ScriptRunBehaviourUpdate", "PreLateUpdate.ScriptRunBehaviourLateUpdate",
            "FixedUpdate.ScriptRunBehaviourFixedUpdate", "FixedUpdate.PhysicsFixedUpdate",
            "Update.ScriptRunDelayedDynamicFrameRate", "GC.Collect", "GC.Alloc",
            "Shader.CreateGPUProgram", "CreateGPUProgram", "Shader.Parse",
            "Physics.BakeCollisionMeshes", "Mesh.Bake Scaled Mesh PhysX CollisionData", "Physics.UpdateBodies",
            "JobHandle.Complete", "Loading.ReadObject", "Loading.AwakeFromLoad",
            "Gfx.WaitForPresentOnGfxThread", "Gfx.WaitForGfxCommandsFromMainThread", "Gfx.UploadTexture",
            "Mesh.UploadMeshData", "Texture2D.Apply", "PostLateUpdate.FinishFrameRendering",
            "RenderPipelineManager.DoRenderLoop_Internal()", "Inl_UniversalRenderPipeline.RenderSingleCameraInternal",
            "UIElementsUpdatePanels", "PostLateUpdate.UpdateAllRenderers", "Semaphore.WaitForSignal",
        };

        static TerrainHitchProbe s_instance;
        readonly List<(string name, ProfilerRecorder rec)> _recs = new List<(string, ProfilerRecorder)>();
        readonly List<SgtLandscape> _lands = new List<SgtLandscape>();
        readonly Dictionary<SgtLandscape, int> _childHash = new Dictionary<SgtLandscape, int>();
        readonly Dictionary<SgtLandscape, string> _childChange = new Dictionary<SgtLandscape, string>();
        readonly StringBuilder _sb = new StringBuilder(512);
        float _nextScan;
        int _visualsAtStart, _gcAtStart, _rebuildFlagged;
        string _rebuildWhy;
        static FieldInfo s_markForRebuild, s_pending;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { s_instance = null; Enabled = true; HitchMs = 150f; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (!Application.isEditor && !Debug.isDebugBuild) return;
            if (s_instance != null) return;
            var go = new GameObject("[Terrain Hitch Probe]");
            go.hideFlags = HideFlags.DontSave;
            DontDestroyOnLoad(go);
            s_instance = go.AddComponent<TerrainHitchProbe>();
            go.AddComponent<TerrainHitchProbeLate>().probe = s_instance;
        }

        void OnEnable()
        {
            var t = typeof(SgtLandscape);
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.NonPublic;
            s_markForRebuild = s_markForRebuild ?? t.GetField("markForRebuild", bf);
            s_pending = s_pending ?? t.GetField("pendingTriangles", bf);
            var wanted = new HashSet<string>(MarkerNames);
            var handles = new List<ProfilerRecorderHandle>();
            ProfilerRecorderHandle.GetAvailable(handles);
            foreach (var h in handles)
            {
                var d = ProfilerRecorderHandle.GetDescription(h);
                if (d.Name == null || !wanted.Remove(d.Name)) continue;
                _recs.Add((d.Name, ProfilerRecorder.StartNew(d.Category, d.Name, 2)));
            }
        }

        void OnDisable()
        {
            for (int i = 0; i < _recs.Count; i++) _recs[i].rec.Dispose();
            _recs.Clear();
        }

        void Rescan()
        {
            _lands.Clear();
            _lands.AddRange(FindObjectsByType<SgtLandscape>(FindObjectsInactive.Exclude));
        }

        int Visuals()
        {
            int n = 0;
            for (int i = 0; i < _lands.Count; i++) { var l = _lands[i]; if (l != null && l.visuals != null) n += l.visuals.Count; }
            return n;
        }

        static int FeatureHash(Transform t, ref string firstName)
        {
            int h = 0;
            for (int i = 0; i < t.childCount; i++)
            {
                var c = t.GetChild(i);
                if (c.GetComponent<SgtLandscapeFeature>() == null) continue;
                h = h * 31 + c.localPosition.GetHashCode();
                h = h * 31 + c.localRotation.GetHashCode();
                h = h * 31 + c.localScale.GetHashCode();
                if (firstName == null) firstName = c.name;
            }
            return h;
        }

        // Early LateUpdate (order -32000): before SGT's LateUpdate runs this frame.
        void LateUpdate()
        {
            if (!Enabled) return;
            if (Time.unscaledTime >= _nextScan) { _nextScan = Time.unscaledTime + 1f; Rescan(); }
            _visualsAtStart = Visuals();
            _gcAtStart = System.GC.CollectionCount(0);
            _rebuildFlagged = 0; _rebuildWhy = null;
            for (int i = 0; i < _lands.Count; i++)
            {
                var l = _lands[i];
                if (l == null) continue;
                if (s_markForRebuild != null && s_markForRebuild.GetValue(l) is bool b && b) { _rebuildFlagged++; _rebuildWhy = "MarkForRebuild"; }
                string first = null;
                int h = FeatureHash(l.transform, ref first);
                if (_childHash.TryGetValue(l, out var old) && old != h) { _rebuildFlagged++; _rebuildWhy = "feature child transform changed (SGT editor rebuild)"; }
                _childHash[l] = h;
            }
        }

        internal void Late()
        {
            if (!Enabled) return;
            double frameMs = Time.unscaledDeltaTime * 1000.0;
            if (frameMs < HitchMs || Time.frameCount < 3) return;
            int pending = 0;
            for (int i = 0; i < _lands.Count; i++)
            {
                var l = _lands[i];
                if (l != null && s_pending != null && s_pending.GetValue(l) is System.Collections.ICollection c) pending += c.Count;
            }
            _sb.Clear();
            _sb.Append("[TerrainHitch] frame ").Append(frameMs.ToString("0")).Append(" ms (frame ").Append(Time.frameCount).Append(')');
            _sb.Append(" | sgt landscapes=").Append(_lands.Count).Append(" visuals ").Append(_visualsAtStart).Append("->").Append(Visuals())
               .Append(" pendingJobs=").Append(pending).Append(" rebuildThisFrame=").Append(_rebuildFlagged > 0 ? _rebuildWhy : "no");
            _sb.Append(" | gc0 ").Append(System.GC.CollectionCount(0) - _gcAtStart);
            _sb.Append(" | markers(prev frame, ms):");
            // ProfilerRecorder values lag one frame: the hitch frame shows up in the NEXT frame's line too, so log both.
            for (int i = 0; i < _recs.Count; i++)
            {
                var r = _recs[i].rec;
                if (!r.Valid || r.Count == 0) continue;
                double ms = r.LastValue * 1e-6;
                if (ms < 5.0) continue;
                _sb.Append(' ').Append(_recs[i].name).Append('=').Append(ms.ToString("0"));
            }
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", _sb.ToString());
            _pendingFollowUp = 2;
        }

        int _pendingFollowUp;
        void Update()
        {
            // Marker samples for the hitch frame land one or two frames later: log them once more.
            if (_pendingFollowUp <= 0 || !Enabled) return;
            _pendingFollowUp--;
            _sb.Clear();
            _sb.Append("[TerrainHitch] follow-up markers (frame ").Append(Time.frameCount).Append(", ms):");
            for (int i = 0; i < _recs.Count; i++)
            {
                var r = _recs[i].rec;
                if (!r.Valid || r.Count == 0) continue;
                double max = 0;
                for (int k = 0; k < r.Count; k++) max = System.Math.Max(max, r.GetSample(k).Value * 1e-6);
                if (max < 20.0) continue;
                _sb.Append(' ').Append(_recs[i].name).Append('=').Append(max.ToString("0"));
            }
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", _sb.ToString());
        }
    }

    [DefaultExecutionOrder(32000)]
    sealed class TerrainHitchProbeLate : MonoBehaviour
    {
        public TerrainHitchProbe probe;
        void LateUpdate() { if (probe != null) probe.Late(); }
    }
}
