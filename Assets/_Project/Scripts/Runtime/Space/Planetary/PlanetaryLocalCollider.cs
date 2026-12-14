using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace DMI.Xenoarch.Planetary
{
    /// <summary>
    /// Rolling local planetary collision (NMS-style): instead of cooking colliders for the whole planet, each anchor
    /// (landing ship, player on foot, rover, equipment) gets one small tangent-plane MeshCollider patch generated from the
    /// planet's authoritative <see cref="IPlanetHeightSource"/>, so physics matches the rendered terrain anywhere on the
    /// sphere.
    /// <para>Pipeline per patch: Burst grid directions → provider's height jobs → Burst vertices / cutout-masked indices
    /// (completed in LateUpdate before the provider can rebuild) → mesh upload → off-thread <c>Physics.BakeMesh</c> job →
    /// swap. Every anchor owns two slots (A/B): the active collider stays enabled until the standby one is generated,
    /// uploaded, cooked and assigned, so there is never a frame without ground.</para>
    /// </summary>
    [DefaultExecutionOrder(-200)]
    public sealed class PlanetaryLocalCollider : MonoBehaviour
    {
        public const string ShipAnchor = "ship";
        public const string PlayerAnchor = "player";
        public const string SiteAnchor = "site";

        public PlanetaryCollisionSettings settings = new PlanetaryCollisionSettings();

        static readonly List<PlanetaryLocalCollider> s_all = new List<PlanetaryLocalCollider>();
        public static IReadOnlyList<PlanetaryLocalCollider> All => s_all;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_all.Clear();

        IPlanetHeightSource _source;
        Transform _patchRoot;
        int _layerOverride = -1;
        int _cutoutVersion = -1;
        readonly Dictionary<object, Stream> _streams = new Dictionary<object, Stream>();
        readonly List<Stream> _streamList = new List<Stream>();
        readonly List<object> _scratchKeys = new List<object>();

        // Reused job buffers (sized for one patch).
        int _allocVerts = -1, _allocIndices = -1;
        NativeArray<double3> _dirs;
        NativeArray<double> _radii;
        NativeArray<float3> _verts;
        NativeArray<byte> _cut;
        NativeArray<int> _indices;
        NativeArray<int> _count;
        NativeArray<float3> _bounds;
        NativeArray<double4> _cones;
        int _coneCount;

        Gen _gen;
        static readonly VertexAttributeDescriptor[] s_layout = { new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3) };
        const MeshUpdateFlags UploadFlags = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds |
                                            MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds;

        sealed class Slot
        {
            public GameObject go;
            public Mesh mesh;
            public MeshCollider col;
            public double3 centreDir;
            public bool hasMesh;
            public bool baking;
            public JobHandle bake;
            public NativeArray<long> bakeTicks;
        }

        sealed class Stream
        {
            public object key;
            public Transform anchor;           // null = pinned at a fixed planet-relative point
            public Slot a, b;
            public Slot active;
            public bool hasPatch;
            public double3 patchDir;
            public double3 pinnedDir;
            public bool havePinned;
            public double3 lastLocal;
            public double3 velocity;
            public bool haveLast;
            public bool dirty;
            public bool urgent;               // a consumer saw no patch under this anchor: regenerate at the anchor now
            public bool gateOpen;             // time-to-touchdown gate state (hysteresis)
            public float nextUrgent;          // throttle for urgent requests (unscaled time)
            public Slot Standby => active == a ? b : a;
        }

        struct Gen
        {
            public bool running;
            public Stream stream;
            public Slot slot;
            public double3 centre;
            public JobHandle handle;
            public IDisposable scratch;
            public long startTicks;
            public long scheduleTicks;      // main-thread cost of StartGeneration
        }

        // ---------------------------------------------------------------- setup

        public IPlanetHeightSource Source => _source;
        public Transform Frame => _source != null ? _source.Frame : null;
        public bool Ready => _source != null && _source.IsReady && _source.Frame != null;

        /// <summary>Read-only status for the opt-in landing trace; does not schedule or complete work.</summary>
        public string DescribeLandingState()
        {
            int patches = 0, baking = 0;
            foreach (var stream in _streamList)
            {
                if (stream.hasPatch) patches++;
                if (stream.a != null && stream.a.baking) baking++;
                if (stream.b != null && stream.b.baking) baking++;
            }
            return $"source={(_source != null ? _source.BodyId : "none")} sourceReady={(_source != null && _source.IsReady)} frame={(_source != null && _source.Frame != null)} streams={_streamList.Count} patches={patches} generating={_gen.running} baking={baking}";
        }

        /// <summary>Physics layer for every patch (-1 = the planet frame's layer).</summary>
        public int CollisionLayer
        {
            get => _layerOverride >= 0 ? _layerOverride : (Frame != null ? Frame.gameObject.layer : gameObject.layer);
            set
            {
                _layerOverride = value;
                int l = CollisionLayer;
                foreach (var s in _streamList) { SetLayer(s.a, l); SetLayer(s.b, l); }
            }
        }

        public void Init(IPlanetHeightSource source, PlanetaryCollisionSettings s)
        {
            if (_source != null) _source.DataDisposing -= OnSourceDisposing;
            _source = source;
            if (_source != null) _source.DataDisposing += OnSourceDisposing;
            if (s != null) settings = s.Clone();
            settings.Sanitize();
            _latticeValid = false;
            if (_patchRoot == null)
            {
                var go = new GameObject("Planetary Collision Patches");
                go.layer = gameObject.layer;
                _patchRoot = go.transform;
                _patchRoot.SetParent(source != null && source.Frame != null ? source.Frame : transform, false);
                _patchRoot.localPosition = Vector3.zero;
                _patchRoot.localRotation = Quaternion.identity;
                _patchRoot.localScale = Vector3.one;
            }
        }

        void OnEnable() { if (!s_all.Contains(this)) s_all.Add(this); }

        /// <summary>Stage 1C: the provider is about to rebuild / release its data: finish the in-flight generation now.</summary>
        void OnSourceDisposing()
        {
            if (_gen.running) FinishGeneration(syncBake: false);
        }

        void OnDisable()
        {
            s_all.Remove(this);
            CompleteEverything();
        }

        void OnDestroy()
        {
            if (_source != null) _source.DataDisposing -= OnSourceDisposing;
            CompleteEverything();
            if (_hosted && _patchRoot != null) Destroy(_patchRoot.gameObject);
            foreach (var s in _streamList) { DestroySlot(s.a); DestroySlot(s.b); }
            _streamList.Clear();
            _streams.Clear();
            DisposeBuffers();
        }

        // ---------------------------------------------------------------- physics scene hosting (t789)

        bool _hosted;
        Scene _hostScene;

        /// <summary>True while the patch colliders live in another scene (see <see cref="HostPatchesInScene"/>).</summary>
        public bool PatchesHosted => _hosted;

        /// <summary>
        /// t789: the space world (this planet, and so its patch colliders) lives in the "Space_System" scene, which is created
        /// with its OWN Physics3D scene. A CharacterController, rigidbody or Physics.Raycast in the ship / player scene
        /// (the default physics scene) can therefore never touch a patch: that is why scene raycasts and the capsule
        /// saw nothing while Collider.Raycast (which ignores physics scenes) hit, and why the player only stayed up through
        /// the per-frame ground probe. This moves the patch root into <paramref name="scene"/> (the player's) and keeps it
        /// posed on the planet frame (<see cref="SyncHostedPose"/>), so every collider query in that scene hits the patches natively.
        /// </summary>
        public void HostPatchesInScene(Scene scene)
        {
            if (_patchRoot == null || Frame == null) return;
            if (!scene.IsValid() || !scene.isLoaded) { UnhostPatches(); return; }
            if (_hosted && _hostScene == scene) { SyncHostedPose(); return; }
            var f = Frame;
            if (_hosted) UnhostPatches();
            _patchRoot.SetParent(null, false);
            _patchRoot.SetPositionAndRotation(f.position, f.rotation);
            _patchRoot.localScale = f.lossyScale;
            SceneManager.MoveGameObjectToScene(_patchRoot.gameObject, scene);
            _hosted = true;
            _hostScene = scene;
        }

        /// <summary>Put the patch root back under the planet frame (space scene).</summary>
        public void UnhostPatches()
        {
            if (!_hosted) return;
            _hosted = false;
            var f = Frame;
            if (_patchRoot == null)
            {
                // The hosting scene was unloaded under us: its patches are gone. Drop the dead slots and start a fresh root.
                if (_gen.running) FinishGeneration(syncBake: false);
                foreach (var s in _streamList) { DestroySlot(s.a); DestroySlot(s.b); }
                _streamList.Clear();
                _streams.Clear();
                if (f != null) MakeRoot(f);
                return;
            }
            if (f == null) { Destroy(_patchRoot.gameObject); _patchRoot = null; return; }
            SceneManager.MoveGameObjectToScene(_patchRoot.gameObject, f.gameObject.scene);
            _patchRoot.SetParent(f, false);
            _patchRoot.localPosition = Vector3.zero;
            _patchRoot.localRotation = Quaternion.identity;
            _patchRoot.localScale = Vector3.one;
        }

        /// <summary>Re-pose a hosted patch root on the planet frame. Call right after the frame moves (before PhysX sync).</summary>
        public void SyncHostedPose()
        {
            if (!_hosted) return;
            if (_patchRoot == null) { UnhostPatches(); return; }
            var f = Frame;
            if (f == null) return;
            if ((_patchRoot.position - f.position).sqrMagnitude > 1e-8f || Quaternion.Angle(_patchRoot.rotation, f.rotation) > 1e-4f)
                _patchRoot.SetPositionAndRotation(f.position, f.rotation);
        }

        void MakeRoot(Transform parent)
        {
            var go = new GameObject("Planetary Collision Patches");
            go.layer = gameObject.layer;
            _patchRoot = go.transform;
            _patchRoot.SetParent(parent, false);
            _patchRoot.localPosition = Vector3.zero;
            _patchRoot.localRotation = Quaternion.identity;
            _patchRoot.localScale = Vector3.one;
        }

        // ---------------------------------------------------------------- anchors

        /// <summary>Track <paramref name="anchor"/> with its own rolling patch (null removes it).</summary>
        public void SetAnchor(object key, Transform anchor)
        {
            if (key == null) return;
            if (anchor == null) { RemoveAnchor(key); return; }
            var s = GetOrCreate(key);
            if (s.anchor != anchor) { s.anchor = anchor; s.haveLast = false; s.havePinned = false; }
        }

        /// <summary>Keep a patch pinned at a fixed planet-relative point (parked ship, deployed equipment, dig site).</summary>
        public void SetPinned(object key, Vector3 worldPoint)
        {
            if (key == null || Frame == null) return;
            var s = GetOrCreate(key);
            s.anchor = null;
            var dir = math.normalizesafe((double3)(float3)Frame.InverseTransformPoint(worldPoint), new double3(0, 1, 0));
            if (!s.havePinned || math.dot(dir, s.pinnedDir) < 0.9999999) s.dirty = true;
            s.pinnedDir = dir;
            s.havePinned = true;
        }

        public void RemoveAnchor(object key)
        {
            if (key == null || !_streams.TryGetValue(key, out var s)) return;
            if (_gen.running && _gen.stream == s) FinishGeneration(syncBake: false);
            CompleteBake(s.a); CompleteBake(s.b);
            DestroySlot(s.a); DestroySlot(s.b);
            _streams.Remove(key);
            _streamList.Remove(s);
        }

        public bool HasAnchor(object key) => key != null && _streams.ContainsKey(key);

        /// <summary>
        /// A consumer (ground probe) found no enabled patch under this anchor. The stream regenerates centred on the anchor
        /// with top priority on the next free generation (non-blocking; throttled to 4 Hz per stream so a point that is
        /// legitimately inside an excavation cutout cannot spin the generator).
        /// </summary>
        public void RequestCoverage(object key)
        {
            if (key == null || !_streams.TryGetValue(key, out var s) || s.anchor == null) return;
            float now = Time.unscaledTime;
            if (now < s.nextUrgent) return;
            s.nextUrgent = now + 0.25f;
            s.urgent = true;
        }

        /// <summary>t778: the height function changed under existing patches (landing-pad flatten): regenerate every patch
        /// from the new function (the active collider stays until its replacement is cooked, so there is no gap).</summary>
        public void InvalidateAll()
        {
            foreach (var s in _streamList) s.dirty = true;
        }

        Stream GetOrCreate(object key)
        {
            if (_streams.TryGetValue(key, out var s)) return s;
            s = new Stream { key = key };
            s.a = CreateSlot(key + " A");
            s.b = CreateSlot(key + " B");
            s.active = s.b; // first generation goes into A
            _streams[key] = s;
            _streamList.Add(s);
            return s;
        }

        Slot CreateSlot(string name)
        {
            var go = new GameObject("Collision Patch " + name);
            go.layer = CollisionLayer;
            go.transform.SetParent(_patchRoot != null ? _patchRoot : transform, false);
            var mesh = new Mesh { name = "Planetary Collision Patch " + name, hideFlags = HideFlags.DontSave };
            mesh.MarkDynamic();
            var col = go.AddComponent<MeshCollider>();
            col.cookingOptions = settings.cookingOptions;
            col.enabled = false;
            return new Slot { go = go, mesh = mesh, col = col, bakeTicks = new NativeArray<long>(1, Allocator.Persistent) };
        }

        static void SetLayer(Slot s, int layer) { if (s != null && s.go != null) s.go.layer = layer; }

        void DestroySlot(Slot s)
        {
            if (s == null) return;
            CompleteBake(s);
            if (s.bakeTicks.IsCreated) s.bakeTicks.Dispose();
            if (s.col != null) s.col.sharedMesh = null;
            if (s.mesh != null) Destroy(s.mesh);
            if (s.go != null) Destroy(s.go);
            s.mesh = null; s.go = null; s.col = null; s.hasMesh = false;
        }

        // ---------------------------------------------------------------- frame loop

        /// <summary>
        /// Stage 1C frame split (non-blocking): a generation is scheduled at the END of frame N (<see cref="LateUpdate"/>
        /// of the late-order <see cref="PlanetaryLocalColliderLate"/> host, after SGT's own LateUpdate, the only place SGT can
        /// rebuild / dispose its height data) and completed at the START of frame N+1 (here, execution order -200, before
        /// any SGT code runs). The Burst height / vertex / index jobs therefore overlap rendering instead of stalling the
        /// main thread in LateUpdate, and SGT can never dispose data under a running job. The previous collider stays
        /// enabled until the replacement is cooked and swapped (A/B), so coverage never drops.
        /// </summary>
        void Update()
        {
            if (_source == null) return;
            if (_gen.running) FinishGeneration(syncBake: false);
            PollBakes();
        }

        /// <summary>End-of-frame half of the frame split: pick the most urgent stream and schedule its generation.</summary>
        internal void LateTick()
        {
            if (_source == null) return;
            if (!Ready || _gen.running) return;
            if (PlanetaryCutoutRegistry.Version != _cutoutVersion)
            {
                _cutoutVersion = PlanetaryCutoutRegistry.Version;
                foreach (var s in _streamList) s.dirty = true;
            }

            // One patch generation in flight per planet; the most urgent anchor (no ground yet, then farthest off-centre) wins.
            Stream best = null;
            double bestScore = 0;
            double3 bestDir = default;
            foreach (var s in _streamList)
            {
                if (!TryWantedCentre(s, out var dir, out double score)) continue;
                if (s.Standby.baking) continue;
                if (best == null || score > bestScore) { best = s; bestScore = score; bestDir = dir; }
            }
            if (best != null) StartGeneration(best, bestDir);
        }

        void LateUpdate()
        {
            SyncHostedPose();
            EnsureLateHost();
        }

        PlanetaryLocalColliderLate _late;

        void EnsureLateHost()
        {
            if (_late != null) return;
            _late = GetComponent<PlanetaryLocalColliderLate>();
            if (_late == null) _late = gameObject.AddComponent<PlanetaryLocalColliderLate>();
            _late.owner = this;
        }

        /// <summary>Where this stream's patch should be; false if no new patch is needed now.</summary>
        bool TryWantedCentre(Stream s, out double3 dir, out double score)
        {
            dir = default;
            score = 0;
            var frame = Frame;
            if (s.anchor == null)
            {
                if (!s.havePinned) return false;
                dir = s.pinnedDir;
                // Patch centres are lattice-snapped (up to ~0.7 cell from the pin), so "already there" = within one cell.
                if (s.hasPatch && !s.dirty
                    && math.acos(math.clamp(math.dot(dir, s.patchDir), -1.0, 1.0)) * _source.BaseRadius < settings.patchSizeMeters / settings.gridResolution)
                    return false;
                score = s.hasPatch ? 1.0 : 1e6;
                return true;
            }

            var local = (double3)(float3)frame.InverseTransformPoint(s.anchor.position);
            double r = math.length(local);
            if (r < 1.0) return false;
            float dt = Mathf.Max(Time.deltaTime, 1e-4f);
            if (s.haveLast)
            {
                var v = (local - s.lastLocal) / dt;
                // Teleports, realignment and floating-origin snaps are not motion.
                if (math.lengthsq(v) > 2000.0 * 2000.0) v = double3.zero;
                s.velocity = math.lerp(s.velocity, v, 0.35);
            }
            s.lastLocal = local;
            s.haveLast = true;

            double half = settings.patchSizeMeters * 0.5;
            var lead = s.velocity * settings.predictiveLeadSeconds;
            // Only the tangential part moves the patch; vertical speed (descent) does not.
            var up = local / r;
            double radialSpeed = math.dot(s.velocity, up);
            double surfaceSpeed = math.length(s.velocity - up * radialSpeed);
            lead -= up * math.dot(lead, up);
            double leadLen = math.length(lead);
            double maxLead = half * settings.maxLeadFraction;
            if (leadLen > maxLead) lead *= maxLead / leadLen;
            dir = math.normalize(local + lead);

            double alt = r - (_source.BaseRadius + _source.MaxReliefMeters);
            if (alt > settings.enableThresholdAglMeters) { s.gateOpen = false; return false; }

            // Stage 1C time-to-touchdown gate. alt is measured above the HIGHEST possible ground, so an anchor with
            // alt > gate cannot touch terrain within touchdownLeadSeconds at its current descent rate: no (re)builds while
            // a fast ship crosses the band above the terrain (the old 1.5 km gate rebuilt every 20 m there). The existing
            // patch is kept. 30% hysteresis so the gate does not flap.
            double gate = math.max(settings.minActiveAglMeters, math.max(0.0, -radialSpeed) * settings.touchdownLeadSeconds);
            if (s.gateOpen) gate *= 1.3;
            s.gateOpen = alt <= gate;
            if (!s.gateOpen) return false;

            if (!s.hasPatch) { score = 1e6; return true; }
            // Coverage guard (zero-gap rule): measured from the anchor's ACTUAL position, not the lead-predicted one. If the
            // anchor is within a quarter patch of the active patch's edge (or a consumer reported no patch under it), the
            // patch is regenerated on the anchor at top priority whatever the predictive recenter logic decided.
            double actualOff = math.acos(math.clamp(math.dot(local / r, s.patchDir), -1.0, 1.0)) * _source.BaseRadius;
            if (s.urgent || actualOff > half * 0.75)
            {
                if (s.urgent) dir = math.normalize(local); // the anchor is uncovered right now: centre on it, no lead
                score = 1e6 + actualOff;
                return true;
            }
            double off = math.acos(math.clamp(math.dot(dir, s.patchDir), -1.0, 1.0)) * _source.BaseRadius;
            // Stage 1C: speed-scaled recenter (smoothed velocity), capped so lead + recenter stays inside the patch.
            double recenter = math.clamp(settings.recenterDistanceMeters + surfaceSpeed * settings.recenterSpeedSeconds,
                settings.recenterDistanceMeters, half * 0.45);
            if (!s.dirty && off < recenter) return false;
            score = s.dirty ? 1e5 + off : off;
            return true;
        }

        bool StartGeneration(Stream s, double3 centre)
        {
            settings.Sanitize();
            EnsureBuffers();
            var slot = s.Standby;
            if (slot.baking) return false;

            int n = settings.gridResolution;
            int n1 = n + 1;
            double R = _source.BaseRadius;
            double half = settings.patchSizeMeters * 0.5;
            double cell = settings.patchSizeMeters / n;
            // t849: every patch of this planet samples ONE shared lattice (fixed origin + tangent basis, centre snapped to
            // whole cells). Before, each patch built its own grid around its (lead-predicted) centre, so two patches sampled
            // the terrain at different points and their triangles disagreed by centimetres to decimetres on rough ground.
            // Each recentre of the player's patch then moved the ground under the feet (the "hiccup past the landing area",
            // where no pinned ship patch overlaps): the capsule sank and the ground probe lifted it back. Now overlapping
            // patches (player, ship, site, rover) are vertex-identical, so a swap or a hand-over changes nothing underfoot.
            SnapToLattice(ref centre, cell, out var ta, out var tb, out var latticeOrigin, out double offA, out double offB);

            long t0 = Stopwatch.GetTimestamp();
            new PlanetaryCollisionJobs.BuildDirectionsJob
            {
                Centre = latticeOrigin, TangentA = ta, TangentB = tb, BaseRadius = R,
                HalfSize = half, Cell = cell, OffsetA = offA, OffsetB = offB, VertsPerEdge = n1, Directions = _dirs
            }.Run(n1 * n1);

            if (!_source.TryScheduleSurfaceRadii(_dirs, _radii, out var heights, out var scratch))
                return false;

            FillCones();
            var vh = new PlanetaryCollisionJobs.BuildVerticesJob
            {
                Directions = _dirs, Radii = _radii, CutoutCones = _cones, CutoutCount = _coneCount,
                Origin = centre * R, Vertices = _verts, Cut = _cut
            }.Schedule(n1 * n1, 128, heights);
            var ih = new PlanetaryCollisionJobs.BuildIndicesJob
            {
                Cells = n, Cut = _cut, Vertices = _verts, Indices = _indices, Count = _count, Bounds = _bounds
            }.Schedule(vh);
            JobHandle.ScheduleBatchedJobs();

            _gen = new Gen { running = true, stream = s, slot = slot, centre = centre, handle = ih, scratch = scratch, startTicks = t0, scheduleTicks = Stopwatch.GetTimestamp() - t0 };
            s.dirty = false;
            s.urgent = false;
            return true;
        }

        // ---------------------------------------------------------------- shared sampling lattice (t849)

        bool _latticeValid;
        double3 _latOrigin, _latA, _latB;

        /// <summary>Lattice origin is re-anchored beyond this arc (gnomonic stretch stays under ~0.5 %); patches near a
        /// re-anchor may differ once, which is the same as the old behaviour on every recentre.</summary>
        double LatticeMaxArc => math.min(20000.0 / math.max(1.0, _source.BaseRadius), 0.1);

        void SnapToLattice(ref double3 centre, double cell, out double3 ta, out double3 tb, out double3 origin, out double offA, out double offB)
        {
            double R = _source.BaseRadius;
            if (!_latticeValid || math.dot(centre, _latOrigin) < math.cos(LatticeMaxArc))
            {
                if (_latticeValid) UnityEngine.Debug.Log($"[Planetary] collision lattice re-anchored ({math.acos(math.clamp(math.dot(centre, _latOrigin), -1.0, 1.0)) * R / 1000.0:0.0} km from the old origin).");
                var helper = math.abs(centre.y) < 0.95 ? new double3(0, 1, 0) : new double3(1, 0, 0);
                _latOrigin = centre;
                _latA = math.normalize(math.cross(helper, centre));
                _latB = math.cross(centre, _latA); // cross(ta, tb) == origin → outward triangle winding
                _latticeValid = true;
            }
            ta = _latA; tb = _latB; origin = _latOrigin;
            // Gnomonic projection of the wanted centre onto the origin's tangent plane, snapped to whole cells.
            var p = centre / math.dot(centre, _latOrigin) - _latOrigin;
            offA = math.round(math.dot(p, _latA) * R / cell) * cell;
            offB = math.round(math.dot(p, _latB) * R / cell) * cell;
            centre = math.normalize(_latOrigin * R + _latA * offA + _latB * offB);
        }

        void FinishGeneration(bool syncBake)
        {
            if (!_gen.running) return;
            var g = _gen;
            _gen = default;
            long t0 = Stopwatch.GetTimestamp();
            g.handle.Complete();
            long t1 = Stopwatch.GetTimestamp();
            try { g.scratch?.Dispose(); } catch (Exception e) { Debug.LogWarning("[Planetary] height scratch dispose: " + e.Message); }
            // Stage 1C: "gen" = main-thread cost (schedule + any wait); the jobs now run across the frame boundary, so the
            // wall time from schedule to completion includes rendering and is not a cost.
            PlanetaryPerfTelemetry.ReportGeneration(PlanetaryPerfTelemetry.TicksToMs(g.scheduleTicks + (t1 - t0)), PlanetaryPerfTelemetry.TicksToMs(t1 - t0));

            var slot = g.slot;
            if (slot == null || slot.mesh == null || !_streamList.Contains(g.stream)) return;
            int vcount = settings.VertexCount;
            int icount = _count[0];
            if (icount < 3)
            {
                // Entirely inside cutouts: no ground here on purpose.
                SwapTo(g.stream, slot, g.centre, empty: true);
                return;
            }

            long u0 = Stopwatch.GetTimestamp();
            slot.col.enabled = false;
            slot.col.sharedMesh = null; // never edit a mesh a collider is using (forces a main-thread re-cook)
            var mesh = slot.mesh;
            mesh.SetVertexBufferParams(vcount, s_layout);
            mesh.SetVertexBufferData(_verts, 0, 0, vcount, 0, UploadFlags);
            mesh.SetIndexBufferParams(icount, IndexFormat.UInt32);
            mesh.SetIndexBufferData(_indices, 0, 0, icount, UploadFlags);
            var b = new Bounds();
            b.SetMinMax(_bounds[0], _bounds[1]);
            mesh.subMeshCount = 1;
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, icount) { vertexCount = vcount, bounds = b }, UploadFlags);
            mesh.bounds = b;
            slot.go.transform.localPosition = (Vector3)(float3)(g.centre * _source.BaseRadius);
            slot.go.transform.localRotation = Quaternion.identity;
            slot.centreDir = g.centre;
            slot.hasMesh = true;
            PlanetaryPerfTelemetry.ReportUpload(PlanetaryPerfTelemetry.TicksToMs(Stopwatch.GetTimestamp() - u0));

            var job = new PlanetaryCollisionJobs.BakeMeshJob { Mesh = mesh.GetEntityId(), Options = settings.cookingOptions, ElapsedTicks = slot.bakeTicks };
            if (syncBake)
            {
                job.Execute();
                PlanetaryPerfTelemetry.ReportBake(PlanetaryPerfTelemetry.TicksToMs(slot.bakeTicks[0]));
                SwapTo(g.stream, slot, g.centre, empty: false);
            }
            else
            {
                slot.bake = job.Schedule();
                slot.baking = true;
                JobHandle.ScheduleBatchedJobs();
            }
        }

        void PollBakes()
        {
            for (int i = 0; i < _streamList.Count; i++)
            {
                var s = _streamList[i];
                var slot = s.Standby;
                if (!slot.baking || !slot.bake.IsCompleted) continue;
                slot.bake.Complete();
                slot.baking = false;
                PlanetaryPerfTelemetry.ReportBake(PlanetaryPerfTelemetry.TicksToMs(slot.bakeTicks[0]));
                SwapTo(s, slot, slot.centreDir, empty: false);
            }
        }

        void SwapTo(Stream s, Slot slot, double3 centre, bool empty)
        {
            long t0 = Stopwatch.GetTimestamp();
            var old = s.active;
            if (!empty)
            {
                slot.col.cookingOptions = settings.cookingOptions; // must match the bake to reuse the cooked data
                slot.col.sharedMesh = slot.mesh;
                slot.go.layer = CollisionLayer;
                slot.col.enabled = true;
            }
            else
            {
                slot.col.enabled = false;
            }
            if (old != null && old != slot && old.col != null) old.col.enabled = false;
            s.active = slot;
            s.patchDir = centre;
            s.hasPatch = true;
            PlanetaryPerfTelemetry.ReportSwap(PlanetaryPerfTelemetry.TicksToMs(Stopwatch.GetTimestamp() - t0));
        }

        void CompleteBake(Slot s)
        {
            if (s == null || !s.baking) return;
            s.bake.Complete();
            s.baking = false;
        }

        void CompleteEverything()
        {
            if (_gen.running) FinishGeneration(syncBake: false);
            foreach (var s in _streamList)
            {
                if (s.Standby.baking)
                {
                    s.Standby.bake.Complete();
                    s.Standby.baking = false;
                    SwapTo(s, s.Standby, s.Standby.centreDir, empty: false);
                }
                CompleteBake(s.a); CompleteBake(s.b);
            }
        }

        // ---------------------------------------------------------------- synchronous ground (airlock exit, spawn)

        /// <summary>
        /// Guarantees a cooked, enabled patch under <paramref name="worldPoint"/> right now (one patch generated and baked
        /// synchronously if no active patch covers it). Returns false if the height source is not ready.
        /// </summary>
        public bool EnsureGroundNow(Vector3 worldPoint, object key)
        {
            if (!Ready || key == null) return false;
            if (Covers(worldPoint, settings.patchSizeMeters * 0.25f)) return true;
            if (_gen.running) FinishGeneration(syncBake: false);
            var s = GetOrCreate(key);
            if (s.anchor == null)
            {
                s.pinnedDir = math.normalizesafe((double3)(float3)Frame.InverseTransformPoint(worldPoint), new double3(0, 1, 0));
                s.havePinned = true;
            }
            var standby = s.Standby;
            if (standby.baking)
            {
                standby.bake.Complete();
                standby.baking = false;
                SwapTo(s, standby, standby.centreDir, empty: false);
                if (Covers(worldPoint, settings.patchSizeMeters * 0.25f)) return true;
            }
            var dir = math.normalizesafe((double3)(float3)Frame.InverseTransformPoint(worldPoint), new double3(0, 1, 0));
            PlanetaryPerfTelemetry.Marker("collider-sync-patch");
            if (!StartGeneration(s, dir)) return false;
            FinishGeneration(syncBake: true);
            return s.active != null && s.active.col != null && s.active.col.enabled;
        }

        /// <summary>True if an enabled patch contains the point (with <paramref name="marginMeters"/> from its edge).</summary>
        public bool Covers(Vector3 worldPoint, float marginMeters = 0f)
        {
            if (Frame == null) return false;
            var dir = math.normalizesafe((double3)(float3)Frame.InverseTransformPoint(worldPoint), new double3(0, 1, 0));
            double reach = settings.patchSizeMeters * 0.5 - marginMeters;
            if (reach <= 0) return false;
            foreach (var s in _streamList)
            {
                var a = s.active;
                if (a == null || a.col == null || !a.col.enabled || !a.hasMesh) continue;
                double off = math.acos(math.clamp(math.dot(dir, a.centreDir), -1.0, 1.0)) * _source.BaseRadius;
                if (off <= reach) return true;
            }
            return false;
        }

        /// <summary>Raycast against this planet's enabled collision patches only.</summary>
        public bool RaycastPatches(Ray ray, float maxDistance, out RaycastHit hit)
        {
            hit = default;
            bool any = false;
            float best = float.MaxValue;
            foreach (var s in _streamList)
            {
                var a = s.active;
                if (a == null || a.col == null || !a.col.enabled) continue;
                if (a.col.Raycast(ray, out var h, maxDistance) && h.distance < best) { best = h.distance; hit = h; any = true; }
            }
            return any;
        }

        /// <summary>One-line state of every stream relative to <paramref name="worldPoint"/> (diagnostics only; allocates).</summary>
        public string DescribeCoverage(Vector3 worldPoint)
        {
            var sb = new System.Text.StringBuilder(256);
            sb.Append($"ready {Ready} hosted {_hosted} genRunning {_gen.running} streams {_streamList.Count}");
            if (Frame == null || _source == null) return sb.ToString();
            var dir = math.normalizesafe((double3)(float3)Frame.InverseTransformPoint(worldPoint), new double3(0, 1, 0));
            double R = _source.BaseRadius;
            foreach (var s in _streamList)
            {
                var a = s.active;
                double off = a != null && a.hasMesh ? math.acos(math.clamp(math.dot(dir, a.centreDir), -1.0, 1.0)) * R : -1;
                double pOff = s.hasPatch ? math.acos(math.clamp(math.dot(dir, s.patchDir), -1.0, 1.0)) * R : -1;
                sb.Append($" | '{s.key}' {(s.anchor != null ? "anchor " + s.anchor.name : s.havePinned ? "pinned" : "none")}");
                sb.Append($" active {(a != null && a.col != null && a.col.enabled ? "on" : "off")} mesh {(a != null && a.hasMesh)}");
                if (a != null && a.go != null) sb.Append($" scene {a.go.scene.name} layer {a.go.layer}");
                sb.Append($" pointToActive {off:0.0}m pointToPatchDir {pOff:0.0}m standbyBaking {s.Standby.baking} dirty {s.dirty} urgent {s.urgent}");
            }
            return sb.ToString();
        }

        public bool IsPatchCollider(Collider c)
        {
            if (c == null) return false;
            foreach (var s in _streamList) if ((s.a != null && s.a.col == c) || (s.b != null && s.b.col == c)) return true;
            return false;
        }

        /// <summary>Authoritative surface radius (m) under a world point; falls back to the base radius.</summary>
        public double SurfaceRadiusAt(Vector3 worldPoint)
        {
            if (!Ready) return _source != null ? _source.BaseRadius : 0.0;
            var dir = math.normalizesafe((double3)(float3)Frame.InverseTransformPoint(worldPoint), new double3(0, 1, 0));
            return _source.SampleSurfaceRadius(dir);
        }

        /// <summary>Planet-frame unit direction of a world point (stable planet-relative coordinate).</summary>
        public double3 PlanetDirection(Vector3 worldPoint) =>
            Frame == null ? new double3(0, 1, 0) : math.normalizesafe((double3)(float3)Frame.InverseTransformPoint(worldPoint), new double3(0, 1, 0));

        // ---------------------------------------------------------------- buffers

        void EnsureBuffers()
        {
            int v = settings.VertexCount, ix = settings.MaxIndexCount;
            if (v == _allocVerts && ix == _allocIndices && _dirs.IsCreated) return;
            DisposeBuffers();
            _dirs = new NativeArray<double3>(v, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            _radii = new NativeArray<double>(v, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            _verts = new NativeArray<float3>(v, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            _cut = new NativeArray<byte>(v, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            _indices = new NativeArray<int>(ix, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            _count = new NativeArray<int>(1, Allocator.Persistent);
            _bounds = new NativeArray<float3>(2, Allocator.Persistent);
            _allocVerts = v;
            _allocIndices = ix;
        }

        void FillCones()
        {
            var list = PlanetaryCutoutRegistry.Get(_source.BodyId);
            int need = Mathf.Max(1, list.Count);
            if (!_cones.IsCreated || _cones.Length < need)
            {
                if (_cones.IsCreated) _cones.Dispose();
                _cones = new NativeArray<double4>(Mathf.NextPowerOfTwo(need), Allocator.Persistent);
            }
            double R = _source.BaseRadius;
            for (int i = 0; i < list.Count; i++) _cones[i] = list[i].ToCone(R);
            _coneCount = list.Count;
        }

        void DisposeBuffers()
        {
            if (_gen.running) { _gen.handle.Complete(); _gen.scratch?.Dispose(); _gen = default; }
            if (_dirs.IsCreated) _dirs.Dispose();
            if (_radii.IsCreated) _radii.Dispose();
            if (_verts.IsCreated) _verts.Dispose();
            if (_cut.IsCreated) _cut.Dispose();
            if (_indices.IsCreated) _indices.Dispose();
            if (_count.IsCreated) _count.Dispose();
            if (_bounds.IsCreated) _bounds.Dispose();
            if (_cones.IsCreated) _cones.Dispose();
            _allocVerts = _allocIndices = -1;
        }
    }
}
