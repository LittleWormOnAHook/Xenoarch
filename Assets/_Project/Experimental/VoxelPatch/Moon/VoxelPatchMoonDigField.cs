using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using Digger.Modules.Core.Sources;
using DMI.Xenoarch.Excavation;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.UI;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using Debug = UnityEngine.Debug;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// Dig-anywhere step 1 (Anthony, 9 Dec 2026): walk anywhere on the Tony's Moon copy and dig. Lives only in VoxelPatch_TonysMoon.unity.
    /// <para>The moon is never converted to voxels. The first stroke at a new spot creates a <b>dig site</b>: one 32 x 32 x 16 m voxel patch
    /// (0.25 m voxels) in that spot's own tangent frame, its ground sampled from the moon's authoritative height function. Its middle 16 x 16 m
    /// is diggable; the outer 8 m chunk ring is collider-only (edge wall). Preparation is invisible: every chunk is meshed (that mesh is the
    /// walking collider) but no chunk renders until a stroke touches it, and even then the experimental pit shader draws only the 0.25 m
    /// cells whose voxels were actually altered, while the moon's experimental clip shader hides exactly those cells. So there is one
    /// surface everywhere: the moon's own, except inside dug cells, where it is the voxel pit.</para>
    /// <para>Collision hand-off: once a site's voxel colliders are live (first swap), the next frame adds one cone cutout to the moon's rolling
    /// collider (PlanetaryCutoutRegistry, radius = the diggable square's half-diagonal + margin), so there is never a frame without ground.
    /// Removing a site removes its cone first, keeps its colliders a second, then frees it.</para>
    /// <para>Limits for now (Anthony): at most <see cref="maxSites"/> sites (a new one replaces the farthest), sites farther than
    /// <see cref="revertDistanceMeters"/> from the player show the plain moon (pit hidden, kept), and no new site beyond
    /// <see cref="digCapMeters"/> from the landing anchor (gravity is fixed and the moon is never re-posed). No MarkForRebuild, no SGT
    /// holes or flatten, no production code changed.</para>
    /// Controls (free dig, active when no real tool is out): hold LMB dig, hold RMB add (directional), wheel or [ ] brush size.
    /// </summary>
    [DefaultExecutionOrder(-40)]
    public sealed class VoxelPatchMoonDigField : MonoBehaviour
    {
        public const float SiteSize = 32f, SiteHeight = 16f, RingMeters = 8f, InnerHalf = SiteSize * 0.5f - RingMeters;
        const int Cells = 128, AtlasSize = 256, MaxSlots = 4;

        [Header("Moon")]
        public VoxelPatchMoonSite site;

        [Header("Dig sites")]
        [Tooltip("Sites alive at once (each about 10 MB voxels + up to ~17 MB meshes + pooled mesh buffers). A new site beyond this replaces the one farthest from you.")]
        [Range(1, 3)] public int maxSites = 2;
        [Range(1, 4)] public int meshBuffersPerSite = 2;
        [Tooltip("The patch bottom sits this far (m) under the middle of the site's height range: dig depth is this minus the solid floor.")]
        public float surfaceAboveBottomMeters = 9f;
        public float solidFloorMeters = 1.5f;

        [Header("Limits (Anthony, 9 Dec 2026)")]
        [Tooltip("No new dig site farther than this from the landing anchor (gravity is a fixed world vector; the moon is never re-posed).")]
        [Range(1000f, 2000f)] public float digCapMeters = 1500f;
        [Tooltip("Sites farther than this from the player show the plain moon surface (pit hidden, not lost).")]
        [Range(50f, 500f)] public float revertDistanceMeters = 200f;

        [Header("Collision hand-off")]
        [Tooltip("Cutout radius = diggable half-diagonal (11.3 m) + this.")]
        public float cutoutMarginMeters = 0.5f;
        public float cutoutDepthMeters = 12f;
        [Tooltip("When a site is removed its colliders stay this long after its cutout is gone, while the moon's rolling collider refills.")]
        public float removeHoldSeconds = 1f;

        [Header("Free dig (experimental tool)")]
        public float strokesPerSecond = 15f;
        public float brushRadius = 1.0f;
        public float minBrush = 0.3f, maxBrush = 3.0f;
        public float reach = 14f;
        [Min(0f)] public float bufferRingMeters = 0.25f;
        public bool directionalAdd = true;
        [Range(0.1f, 1.5f)] public float addStepFraction = 0.5f;
        [Range(0f, 1f)] public float addDirectionSmoothing = 0.15f;
        [Min(0f)] public float addStillPixels = 1.0f;

        enum SiteState { Preparing, Live, Removing }

        sealed class DigSite
        {
            public int id, slot;
            public GameObject frame;
            public Transform root;
            public VoxelPatch patch;
            public SiteState state;
            public int liveFrame;
            public bool coneAdded;
            public PlanetaryCutout cone;
            public Vector3 frameLocalPos;
            public Quaternion frameLocalRot;
            public readonly byte[] cells = new byte[Cells * Cells];
            public int seenVersion = -1, markedCells, clamped, seenBatches, seenCompleted;
            public bool hidden;
            public float removeAt, relief;
            public double prepareMs;
        }

        readonly List<DigSite> _sites = new List<DigSite>(MaxSlots);
        int _nextId = 1;
        Texture2D _atlas;
        byte[] _atlasBytes;
        bool _atlasDirty;
        readonly Matrix4x4[] _matrices = new Matrix4x4[MaxSlots];
        bool _init;

        IPlayerRig _rig;
        CharacterController _cc;
        DigTool _digTool;
        DepthProbeTool _probe;
        RaycastHit _aim; bool _aimed; DigSite _aimSite;
        readonly RaycastHit[] _hits = new RaycastHit[32];
        readonly Collider[] _overlap = new Collider[16];
        VoxelPatchAddStroke _add; DigSite _addSite;
        Vector2 _mouseAccum;
        float _nextStroke;
        GameObject _preview; Material _previewMat;
        public EditResult AimResult { get; private set; }
        public float AimRadius { get; private set; }
        public double LastLatencyMs { get; private set; } = -1;
        public int StrokesIssued { get; private set; }
        public int SitesCreated { get; private set; }
        public int SitesRemoved { get; private set; }
        public int Recoveries { get; private set; }
        public int PushOuts { get; private set; }
        public int CutoutFailures { get; private set; }
        public int LiveSites { get { int n = 0; foreach (var s in _sites) if (s.state == SiteState.Live) n++; return n; } }
        string _msg = ""; float _msgUntil;
        float _clipFlashUntil;
        Vector3 _lastSafe; bool _haveSafe;

        static readonly int IdAtlas = Shader.PropertyToID("_VX_DigMaskAtlas");
        static readonly int IdMatrices = Shader.PropertyToID("_VX_DigMaskWorldToSite");
        static readonly int IdSlotOn = Shader.PropertyToID("_VX_DigMaskSlotOn");
        static readonly int IdParams = Shader.PropertyToID("_VX_DigMaskParams");
        static readonly int IdHeight = Shader.PropertyToID("_VX_DigMaskHeight");

        void Awake()
        {
            if (site == null) site = FindAnyObjectByType<VoxelPatchMoonSite>();
            Shader.SetGlobalVector(IdSlotOn, Vector4.zero);   // nothing clipped until a pit exists
        }

        void Init()
        {
            _init = true;
            _atlasBytes = new byte[AtlasSize * AtlasSize];
            _atlas = new Texture2D(AtlasSize, AtlasSize, TextureFormat.R8, false, true)
            {
                name = "VoxelPatch Dig Mask Atlas (runtime)", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave
            };
            _atlas.SetPixelData(_atlasBytes, 0);
            _atlas.Apply(false, false);
            Shader.SetGlobalTexture(IdAtlas, _atlas);
            Shader.SetGlobalVector(IdParams, new Vector4(Cells / SiteSize, Cells, 1f / AtlasSize, 0f));
            Shader.SetGlobalVector(IdHeight, new Vector4(-2f, SiteHeight + 2f, 0f, 0f));
            for (int i = 0; i < MaxSlots; i++) _matrices[i] = Matrix4x4.identity;
            Shader.SetGlobalMatrixArray(IdMatrices, _matrices);
            Shader.SetGlobalVector(IdSlotOn, Vector4.zero);
            BuildPreview();
        }

        // ------------------------------------------------------------------ frame

        void Update()
        {
            if (site == null || !site.Ready) return;
            if (!_init) Init();
            if (_rig == null) _rig = site.Rig ?? PlayerRigLocator.Find();
            if (_rig != null && _cc == null) _cc = _rig.Root.GetComponent<CharacterController>();
            if (_rig != null && _digTool == null) { _digTool = _rig.Root.GetComponent<DigTool>(); _probe = _rig.Root.GetComponent<DepthProbeTool>(); }
            var kb = Keyboard.current; var mouse = Mouse.current;

            bool ui = UIState.BlocksGameplay;
            if (!ui && kb != null)
            {
                if (kb.leftBracketKey.wasPressedThisFrame) brushRadius = Mathf.Max(minBrush, brushRadius - 0.1f);
                if (kb.rightBracketKey.wasPressedThisFrame) brushRadius = Mathf.Min(maxBrush, brushRadius + 0.1f);
            }
            if (!ui && mouse != null)
            {
                float sc = mouse.scroll.ReadValue().y;
                if (sc > 0.01f) brushRadius = Mathf.Min(maxBrush, brushRadius + 0.1f);
                else if (sc < -0.01f) brushRadius = Mathf.Max(minBrush, brushRadius - 0.1f);
            }
            bool realToolOut = (_digTool != null && _digTool.Equipped >= 0) || (_probe != null && _probe.Equipped)
                               || (SurfaceScannerTool.Active != null && SurfaceScannerTool.Active.Equipped);
            bool suppressed = ui || realToolOut;
            AimUpdate(suppressed);
            if (mouse != null) _mouseAccum += mouse.delta.ReadValue();

            UpdateProtectZones();
            Strokes(mouse, suppressed);
            for (int i = 0; i < _sites.Count; i++) _sites[i].patch.Tick();
            Advance();
            UpdateMask();
            SafetyNet();
            UpdatePreview(suppressed, mouse);
        }

        void LateUpdate()
        {
            // Keep the sites on the moon if it is ever re-posed (static in this scene), then push the mask frames for this frame's render.
            if (!_init) return;
            var lt = site.Landscape != null ? site.Landscape.transform : null;
            var on = Vector4.zero;
            for (int i = 0; i < _sites.Count; i++)
            {
                var s = _sites[i];
                if (lt != null)
                {
                    var p = lt.TransformPoint(s.frameLocalPos);
                    var r = lt.rotation * s.frameLocalRot;
                    var ft = s.frame.transform;
                    if ((ft.position - p).sqrMagnitude > 1e-6f || Quaternion.Angle(ft.rotation, r) > 0.01f) ft.SetPositionAndRotation(p, r);
                }
                _matrices[s.slot] = s.root.worldToLocalMatrix;
                if (s.state == SiteState.Live && !s.hidden) on[s.slot] = 1f;
            }
            Shader.SetGlobalMatrixArray(IdMatrices, _matrices);
            Shader.SetGlobalVector(IdSlotOn, on);
            if (_atlasDirty) { _atlas.SetPixelData(_atlasBytes, 0); _atlas.Apply(false, false); _atlasDirty = false; }
        }

        // ------------------------------------------------------------------ aim + strokes

        void AimUpdate(bool suppressed)
        {
            _aimed = false; _aimSite = null;
            if (suppressed || _rig == null || _rig.ViewCamera == null) return;
            var cam = _rig.ViewCamera.transform;
            int n = Physics.RaycastNonAlloc(new Ray(cam.position, cam.forward), _hits, reach, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            var root = _rig.Root;
            for (int i = 0; i < n; i++)
            {
                var c = _hits[i].collider;
                if (c == null || (root != null && c.transform.IsChildOf(root))) continue;
                if (_hits[i].distance < best) { best = _hits[i].distance; _aim = _hits[i]; _aimed = true; }
            }
            if (!_aimed) return;
            for (int i = 0; i < _sites.Count && _aimSite == null; i++) if (_sites[i].patch.Owns(_aim.collider)) _aimSite = _sites[i];
            if (_aimSite == null) _aimSite = SiteContaining(_aim.point, 0f);
        }

        DigSite SiteContaining(Vector3 world, float margin)
        {
            for (int i = 0; i < _sites.Count; i++)
            {
                var l = _sites[i].root.InverseTransformPoint(world);
                if (l.x >= -margin && l.x <= SiteSize + margin && l.z >= -margin && l.z <= SiteSize + margin) return _sites[i];
            }
            return null;
        }

        void Strokes(Mouse mouse, bool suppressed)
        {
            bool dig = !suppressed && mouse != null && mouse.leftButton.isPressed;
            bool add = !suppressed && mouse != null && mouse.rightButton.isPressed;
            if (!add) { _add.End(); _addSite = null; }
            if (dig == add || Time.unscaledTime < _nextStroke) return;
            if (add && _add.Active && _addSite != null && directionalAdd && !_aimed)
            {
                // The ray can miss once the sculpture sticks out past the silhouette: keep extruding from the tip while RMB is held.
                var camT = _rig != null && _rig.ViewCamera != null ? _rig.ViewCamera.transform : null;
                if (camT != null && (_add.Tip - camT.position).magnitude < reach + 2f && _addSite.state == SiteState.Live)
                {
                    if (ExtrudeAdd()) StrokesIssued++;
                    if (_addSite.patch.LastEditResult != EditResult.Applied) _clipFlashUntil = Time.unscaledTime + 1.2f;
                }
                _nextStroke = Time.unscaledTime + 1f / Mathf.Max(1f, strokesPerSecond);
                return;
            }
            if (!_aimed) return;
            _nextStroke = Time.unscaledTime + 1f / Mathf.Max(1f, strokesPerSecond);
            var target = add && _add.Active && _addSite != null ? _addSite : _aimSite;
            if (target == null) { TryCreateSite(_aim.point); return; }
            if (target.state == SiteState.Preparing) { Say($"Preparing pit #{target.id} (invisible): digging starts in a moment."); return; }
            if (target.state == SiteState.Removing) { Say($"Pit #{target.id} is being removed."); return; }
            var p = target.root;
            bool ok;
            var n = _aim.normal;
            if (dig) ok = target.patch.Dig(p.InverseTransformPoint(_aim.point - n * (brushRadius * 0.35f)), brushRadius);
            else ok = AddStroke(target, _aim.point, n);
            if (ok) StrokesIssued++;
            if (target.patch.LastEditResult != EditResult.Applied) _clipFlashUntil = Time.unscaledTime + 1.2f;
        }

        bool AddStroke(DigSite s, Vector3 hitWorld, Vector3 hitNormal)
        {
            if (!_add.Active || !directionalAdd || _addSite != s)
            {
                _add.Begin(hitWorld, hitNormal);
                _addSite = s;
                _mouseAccum = Vector2.zero;
                return s.patch.AddAtSurface(s.root.InverseTransformPoint(hitWorld), s.root.InverseTransformDirection(_add.HitNormal), brushRadius);
            }
            return ExtrudeAdd();
        }

        bool ExtrudeAdd()
        {
            Vector2 d = _mouseAccum;
            _mouseAccum = Vector2.zero;
            var camT = _rig != null && _rig.ViewCamera != null ? _rig.ViewCamera.transform : null;
            if (camT == null || _addSite == null) return false;
            _add.Advance(d, camT.right, camT.up, camT.forward, addStillPixels, brushRadius, addStepFraction, 1f / Mathf.Max(1f, strokesPerSecond), addDirectionSmoothing);
            return _addSite.patch.Add(_addSite.root.InverseTransformPoint(_add.Tip), brushRadius);
        }

        void Say(string m, float seconds = 3f) { _msg = m; _msgUntil = Time.unscaledTime + seconds; }

        // ------------------------------------------------------------------ sites

        float PlayerDistance(DigSite s)
        {
            if (_rig == null || _rig.Root == null) return 0f;
            return Vector3.Distance(_rig.Root.position, s.frame.transform.position);
        }

        int ActiveCount() { int n = 0; foreach (var s in _sites) if (s.state != SiteState.Removing) n++; return n; }

        bool TryCreateSite(Vector3 hit)
        {
            float fromAnchor = Vector3.Distance(hit, site.AnchorWorld);
            if (fromAnchor > digCapMeters)
            {
                Say($"Dig cap: no new pits more than {digCapMeters:0} m from the landing anchor (this spot is {fromAnchor:0} m out). Fixed gravity, the moon is not re-posed.", 4f);
                return false;
            }
            int free = -1;
            for (int s = 0; s < MaxSlots && free < 0; s++)
            {
                bool used = false;
                foreach (var x in _sites) if (x.slot == s) used = true;
                if (!used) free = s;
            }
            DigSite evict = null;
            if (ActiveCount() >= maxSites)
            {
                float far = -1f;
                foreach (var x in _sites) if (x.state != SiteState.Removing) { float d = PlayerDistance(x); if (d > far) { far = d; evict = x; } }
                if (evict == null || far < SiteSize * 1.5f)
                {
                    Say($"Already {maxSites} pits close to you: dig inside one of them, or walk away from the others first.");
                    return false;
                }
            }
            if (free < 0) { Say("Still removing an old pit: try again in a second."); return false; }

            // Place the new site's square clear of every existing one (same orientation convention, so the test is per axis).
            Vector3 centre = hit;
            if (_sites.Count > 0)
            {
                var offs = new Vector2[_sites.Count];
                for (int i = 0; i < _sites.Count; i++)
                {
                    if (_sites[i] == evict) { offs[i] = new Vector2(1e6f, 1e6f); continue; }
                    var l = _sites[i].frame.transform.InverseTransformPoint(centre);
                    offs[i] = new Vector2(l.x, l.z);
                }
                if (!VoxelPatchDigLayout.ResolveCentre(offs, offs.Length, SiteSize, 0.5f, InnerHalf - 1.5f, out var shift))
                {
                    Say("Too close to an existing pit's edge: dig inside that pit, or step about 10 m further away to start a new one.");
                    return false;
                }
                if (shift != Vector2.zero)
                {
                    var refFrame = _sites[0] == evict && _sites.Count > 1 ? _sites[1].frame.transform : _sites[0].frame.transform;
                    centre += refFrame.TransformDirection(new Vector3(shift.x, 0f, shift.y));
                }
            }
            if (evict != null) BeginRemove(evict);

            var sw = Stopwatch.StartNew();
            var lt = site.Landscape.transform;
            float scale = site.MoonScale;
            Vector3 moonC = lt.position;
            Vector3 up = (centre - moonC).normalized;
            Vector3 fwd = Vector3.ProjectOnPlane(site.transform.forward, up);
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.ProjectOnPlane(site.transform.right, up);
            var rot = Quaternion.LookRotation(fwd.normalized, up);
            Vector3 basePoint = moonC + up * (float)(site.Landscape.Radius * scale);

            var s2 = new DigSite { id = _nextId++, slot = free, state = SiteState.Preparing };
            s2.frame = new GameObject($"VoxelPatch Dig Site #{s2.id} (runtime)") { hideFlags = HideFlags.DontSave };
            s2.frame.transform.SetParent(transform, false);
            s2.frame.transform.SetPositionAndRotation(basePoint, rot);

            // Moon heights over the footprint, from the authoritative height function (radial through each grid point).
            const float sp = 0.25f;
            int res = Cells + 1;
            var h = SampleHeights(s2.frame.transform, res, sp, lt, scale);
            if (h == null) { Destroy(s2.frame); Say("Height sampling failed: no pit here."); return false; }
            float mn = float.MaxValue, mx = float.MinValue;
            for (int i = 0; i < h.Length; i++) { if (h[i] < mn) mn = h[i]; if (h[i] > mx) mx = h[i]; }
            s2.relief = mx - mn;
            float bottom = (mn + mx) * 0.5f - surfaceAboveBottomMeters;
            float lo = solidFloorMeters + 1f, hi = SiteHeight - 1f;
            for (int i = 0; i < h.Length; i++)
            {
                float v = h[i] - bottom;
                if (v < lo || v > hi) { s2.clamped++; v = Mathf.Clamp(v, lo, hi); }
                h[i] = v;
            }
            var rootGo = new GameObject("Patch") { hideFlags = HideFlags.DontSave };
            rootGo.layer = gameObject.layer;
            rootGo.transform.SetParent(s2.frame.transform, false);
            rootGo.transform.localPosition = new Vector3(-SiteSize * 0.5f, bottom, -SiteSize * 0.5f);
            rootGo.transform.localRotation = Quaternion.identity;
            s2.root = rootGo.transform;
            var cfg = new VoxelPatchConfig
            {
                voxelSize = sp, sizeMeters = new Vector3(SiteSize, SiteHeight, SiteSize), chunkCells = 32,
                meshBuffers = meshBuffersPerSite, maxChunksPerBatch = 8, baseHeight = surfaceAboveBottomMeters,
                solidFloorMeters = solidFloorMeters, edgeWallMeters = RingMeters
            };
            var mat = site.GroundMaterialInstance != null ? site.GroundMaterialInstance : site.groundMaterial;
            s2.patch = new VoxelPatch(cfg, s2.root, mat, withRenderers: true, objectFlags: HideFlags.DontSave);
            s2.patch.RenderOnlyEditedChunks = true;   // before anything can render: preparation stays invisible
            s2.patch.ReleaseBackMeshes = true;
            s2.patch.EnableAlteredColumnTracking();
            s2.patch.SetHeightGrid(h, res, res, sp);
            s2.patch.BeginGenerate();
            s2.frameLocalPos = lt.InverseTransformPoint(basePoint);
            s2.frameLocalRot = Quaternion.Inverse(lt.rotation) * rot;
            s2.prepareMs = sw.Elapsed.TotalMilliseconds;
            _sites.Add(s2);
            ClearSlot(s2.slot);
            SitesCreated++;
            Say($"New pit #{s2.id} {fromAnchor:0} m from the anchor: preparing (invisible)...", 2f);
            Debug.Log($"[VoxelPatch DigField] site #{s2.id} slot {s2.slot} at {fromAnchor:0.0} m from the anchor, relief {s2.relief:0.00} m, " +
                      $"{s2.clamped} samples clamped, setup {s2.prepareMs:0.0} ms");
            return true;
        }

        float[] SampleHeights(Transform frame, int res, float sp, Transform lt, float scale)
        {
            int n = res * res;
            var dirs = new NativeArray<double3>(n, Allocator.TempJob);
            var radii = new NativeArray<double>(n, Allocator.TempJob);
            var worldDirs = new Vector3[n];
            Vector3 centre = lt.position, o = frame.position, up = frame.up;
            try
            {
                for (int iz = 0; iz < res; iz++)
                for (int ix = 0; ix < res; ix++)
                {
                    int i = iz * res + ix;
                    var w = frame.TransformPoint(new Vector3(ix * sp - SiteSize * 0.5f, 0f, iz * sp - SiteSize * 0.5f));
                    var wd = (w - centre).normalized;
                    worldDirs[i] = wd;
                    var ld = lt.InverseTransformDirection(wd).normalized;
                    dirs[i] = new double3(ld.x, ld.y, ld.z);
                }
                if (!site.Heights.SampleSurfaceRadii(dirs, radii)) return null;
                var h = new float[n];
                for (int i = 0; i < n; i++)
                {
                    var p = centre + worldDirs[i] * (float)(radii[i] * scale);
                    h[i] = Vector3.Dot(p - o, up);
                }
                return h;
            }
            finally { dirs.Dispose(); radii.Dispose(); }
        }

        void Advance()
        {
            for (int i = _sites.Count - 1; i >= 0; i--)
            {
                var s = _sites[i];
                if (s.state == SiteState.Preparing && s.patch.Idle && s.patch.BatchesCompleted > 0)
                {
                    s.state = SiteState.Live;      // voxel colliders were enabled by the swap this frame
                    s.liveFrame = Time.frameCount;
                    Physics.SyncTransforms();
                    Say($"Pit #{s.id} ready: dig.", 1.5f);
                }
                else if (s.state == SiteState.Live && !s.coneAdded && Time.frameCount > s.liveFrame) AddCone(s);
                else if (s.state == SiteState.Removing && Time.unscaledTime >= s.removeAt) { Dispose(s); _sites.RemoveAt(i); continue; }

                if (s.state == SiteState.Live)
                {
                    if (s.patch.CompletedCount > s.seenCompleted) { LastLatencyMs = s.patch.CompletedLatencyMs[s.patch.CompletedCount - 1]; s.seenCompleted = s.patch.CompletedCount; }
                    if (s.patch.CompletedCount > 8000) { s.patch.CompletedCount = 0; s.seenCompleted = 0; }
                    float d = PlayerDistance(s);
                    bool hide = s.hidden ? d > revertDistanceMeters - 10f : d > revertDistanceMeters;
                    if (hide != s.hidden) { s.hidden = hide; s.patch.RenderersHidden = hide; }
                }
            }
        }

        string BodyId => site.Heights != null ? site.Heights.BodyId : null;

        void AddCone(DigSite s)
        {
            s.coneAdded = true;
            var lt = site.Landscape.transform;
            var dl = lt.InverseTransformDirection(s.frame.transform.up).normalized;
            float r = VoxelPatchDigLayout.CutoutRadius(InnerHalf, cutoutMarginMeters) / site.MoonScale;
            s.cone = new PlanetaryCutout(new double3(dl.x, dl.y, dl.z), r, cutoutDepthMeters / site.MoonScale);
            string body = BodyId;
            if (string.IsNullOrEmpty(body))
            {
                CutoutFailures++;
                Debug.LogWarning("[VoxelPatch DigField] the moon's height source has no body id: no collision cutout, the moon collider will cover the pit.");
                return;
            }
            PlanetaryCutoutRegistry.Add(body, s.cone);
        }

        void RemoveCone(DigSite s)
        {
            if (!s.coneAdded) return;
            s.coneAdded = false;
            string body = BodyId;
            if (string.IsNullOrEmpty(body)) return;
            var keep = new List<PlanetaryCutout>();
            bool removed = false;
            foreach (var c in PlanetaryCutoutRegistry.Get(body))
            {
                if (!removed && c.direction.Equals(s.cone.direction) && c.radiusMeters == s.cone.radiusMeters) { removed = true; continue; }
                keep.Add(c);
            }
            if (removed) PlanetaryCutoutRegistry.SetAll(body, keep);
        }

        void BeginRemove(DigSite s)
        {
            if (s.state == SiteState.Removing) return;
            s.state = SiteState.Removing;
            s.removeAt = Time.unscaledTime + removeHoldSeconds;
            s.patch.RenderersHidden = true;     // the plain moon shows there again (slot off from this frame)
            RemoveCone(s);                      // the moon's collider refills while the voxel colliders hold for removeHoldSeconds
            ClearSlot(s.slot);
            if (_addSite == s) { _add.End(); _addSite = null; }
            SitesRemoved++;
            Say($"Pit #{s.id} removed (farthest from you, limit {maxSites}).", 3f);
        }

        void Dispose(DigSite s)
        {
            RemoveCone(s);
            if (s.patch != null) { s.patch.Dispose(); s.patch = null; }
            if (s.frame != null) Destroy(s.frame);
        }

        // ------------------------------------------------------------------ mask

        void UpdateMask()
        {
            for (int i = 0; i < _sites.Count; i++)
            {
                var s = _sites[i];
                if (s.state == SiteState.Removing || !s.patch.TracksAlteredColumns || s.patch.AlteredColumnsVersion == s.seenVersion) continue;
                s.seenVersion = s.patch.AlteredColumnsVersion;
                s.markedCells = VoxelPatchDigLayout.ColumnsToCells(s.patch.AlteredColumns, Cells, Cells, s.cells);
                int ox = (s.slot & 1) * Cells, oy = (s.slot >> 1) * Cells;
                for (int j = 0; j < Cells; j++) System.Buffer.BlockCopy(s.cells, j * Cells, _atlasBytes, (oy + j) * AtlasSize + ox, Cells);
                _atlasDirty = true;
            }
        }

        void ClearSlot(int slot)
        {
            if (_atlasBytes == null) return;
            int ox = (slot & 1) * Cells, oy = (slot >> 1) * Cells;
            for (int j = 0; j < Cells; j++) System.Array.Clear(_atlasBytes, (oy + j) * AtlasSize + ox, Cells);
            _atlasDirty = true;
        }

        // ------------------------------------------------------------------ player safety

        void UpdateProtectZones()
        {
            bool have = _cc != null && _cc.enabled;
            Vector3 a = default, b = default; float r = 0f;
            if (have) CapsuleEnds(_cc, 0f, out a, out b, out r);
            for (int i = 0; i < _sites.Count; i++)
            {
                var s = _sites[i];
                if (have && PlayerDistance(s) < SiteSize * 1.5f) s.patch.SetProtectZone(a, b, r + bufferRingMeters);
                else s.patch.ClearProtectZone();
            }
        }

        static void CapsuleEnds(CharacterController cc, float shrink, out Vector3 a, out Vector3 b, out float r)
        {
            var t = cc.transform; var ls = t.lossyScale;
            float rs = cc.radius * Mathf.Max(Mathf.Abs(ls.x), Mathf.Abs(ls.z));
            float hs = cc.height * Mathf.Abs(ls.y);
            var centre = t.TransformPoint(cc.center);
            float half = Mathf.Max(0f, hs * 0.5f - rs);
            var up = t.up;
            a = centre - up * half; b = centre + up * half; r = rs - shrink;
        }

        /// <summary>Under a live pit's solid floor: put him back on the ground. After a swap that buried his capsule: lift him out.</summary>
        void SafetyNet()
        {
            if (_rig == null || _cc == null || !_cc.enabled) return;
            var pos = _rig.Root.position;
            var s = SiteContaining(pos, 0f);
            if (s == null || s.state != SiteState.Live) { if (_cc.isGrounded) { _lastSafe = pos; _haveSafe = true; } return; }
            var l = s.root.InverseTransformPoint(pos);
            if (l.y < solidFloorMeters - 0.25f)
            {
                Recoveries++;
                var up = s.root.up;
                Vector3 dest = _haveSafe ? _lastSafe : pos;
                if (site.GroundBelow(s.root.TransformPoint(new Vector3(l.x, SiteHeight + 4f, l.z)), -up, SiteHeight + 10f, out var g)) dest = g + up * 0.08f;
                _rig.Teleport(dest, _rig.Root.rotation);
                Debug.LogWarning($"[VoxelPatch DigField] MISSING GROUND #{Recoveries}: player under pit #{s.id}'s floor (patch-local y {l.y:0.00} m); put back at {dest}.");
                Say($"Missing ground detected (#{Recoveries}): you were put back on the surface.", 5f);
                return;
            }
            if (_cc.isGrounded) { _lastSafe = pos; _haveSafe = true; }
            if (s.patch.BatchesCompleted != s.seenBatches)
            {
                s.seenBatches = s.patch.BatchesCompleted;
                CapsuleEnds(_cc, 0.02f, out var a, out var b, out float r);
                float lifted = 0f; var up = s.root.up;
                for (int i = 0; i < 30; i++)
                {
                    int n = Physics.OverlapCapsuleNonAlloc(a, b, r, _overlap, ~0, QueryTriggerInteraction.Ignore);
                    bool hit = false;
                    for (int k = 0; k < n && !hit; k++) if (s.patch.Owns(_overlap[k])) hit = true;
                    if (!hit) break;
                    a += up * 0.1f; b += up * 0.1f; lifted += 0.1f;
                }
                if (lifted > 0f)
                {
                    PushOuts++;
                    _rig.Teleport(_rig.Root.position + up * lifted, _rig.Root.rotation);
                    Debug.LogWarning($"[VoxelPatch DigField] capsule inside new ground after a swap; lifted {lifted:0.0} m (push-out #{PushOuts}).");
                }
            }
        }

        // ------------------------------------------------------------------ preview + readout

        void BuildPreview()
        {
            _preview = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _preview.name = "Free dig brush preview";
            _preview.hideFlags = HideFlags.DontSave;
            Destroy(_preview.GetComponent<Collider>());
            _previewMat = new Material(Shader.Find("Sprites/Default")) { color = new Color(0.25f, 0.9f, 1f, 0.3f), hideFlags = HideFlags.DontSave };
            var r = _preview.GetComponent<Renderer>();
            r.sharedMaterial = _previewMat; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
            _preview.transform.SetParent(transform, false);
            _preview.SetActive(false);
        }

        void UpdatePreview(bool suppressed, Mouse mouse)
        {
            if (_preview == null) return;
            bool add = mouse != null && mouse.rightButton.isPressed;
            bool atTip = add && directionalAdd && _add.Active && _addSite != null && !suppressed;
            bool show = !suppressed && (_aimed || atTip);
            if (_preview.activeSelf != show) _preview.SetActive(show);
            if (!show) { AimResult = EditResult.Applied; return; }
            var n = _aimed ? _aim.normal : _add.HitNormal;
            var hit = _aimed ? _aim.point : _add.Tip;
            Vector3 where = atTip ? _add.Tip : hit;
            var target = atTip ? _addSite : _aimSite;
            Color col;
            float shown = brushRadius;
            if (target == null)
            {
                // No pit here yet: the first stroke prepares one (or the cap refuses it).
                bool capped = Vector3.Distance(hit, site.AnchorWorld) > digCapMeters;
                AimResult = capped ? EditResult.Rejected : EditResult.Applied;
                col = capped ? new Color(1f, 0.2f, 0.2f, 0.4f) : new Color(1f, 1f, 1f, 0.25f);
            }
            else if (target.state != SiteState.Live)
            {
                AimResult = EditResult.Applied;
                col = new Color(1f, 1f, 1f, 0.25f);
            }
            else
            {
                Vector3 c = add && !_add.Active ? hit - n * (brushRadius * VoxelPatch.AddSinkFraction) : add ? where : hit - n * (brushRadius * 0.35f);
                var e = new VoxelEdit { center = target.root.InverseTransformPoint(c), radius = brushRadius, intensity = 1f, action = add ? ActionType.Add : ActionType.Dig, brush = BrushType.Sphere };
                var res = target.patch.Guard(ref e);
                AimResult = res; AimRadius = e.radius;
                if (res == EditResult.Clipped) shown = e.radius;
                col = res == EditResult.Rejected ? new Color(1f, 0.2f, 0.2f, 0.4f)
                    : res == EditResult.Clipped ? new Color(1f, 0.65f, 0.1f, 0.45f)
                    : add ? new Color(0.4f, 1f, 0.4f, 0.3f) : new Color(0.25f, 0.9f, 1f, 0.3f);
            }
            _preview.transform.position = where;
            _preview.transform.localScale = Vector3.one * (shown * 2f);
            _previewMat.color = col;
        }

        readonly StringBuilder _sb = new StringBuilder(768);
        string _readout = "";
        float _readoutAt;
        GUIStyle _style;
        Texture2D _bg;

        void OnGUI()
        {
            if (site == null) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label) { fontSize = 13, richText = false, wordWrap = false };
                _style.normal.textColor = Color.white;
            }
            // The backdrop is checked on its own: if it is ever missing (destroyed, or the style outlived it) recreate it instead
            // of passing null to GUI.DrawTexture, which logs a warning on every OnGUI event (the Dec 9 console spam).
            if (_bg == null)
            {
                _bg = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave, name = "VoxelPatchDigField_ReadoutBg" };
                _bg.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.55f)); _bg.Apply();
            }
            if (Time.unscaledTime - _readoutAt > 0.25f)
            {
                _readoutAt = Time.unscaledTime;
                _sb.Clear();
                _sb.Append("DIG ANYWHERE ON TONY'S MOON (experimental copy, step 1)\n");
                _sb.Append("Free dig: LMB dig, RMB add, wheel or [ ] size ").Append(brushRadius.ToString("0.0")).Append(" m  (works when no real tool is out; a pit is 16 x 16 m diggable)\n");
                long data = 0, mesh = 0, pool = 0;
                _sb.Append("Pits ").Append(ActiveCount()).Append('/').Append(maxSites).Append(':');
                if (_sites.Count == 0) _sb.Append(" none yet - aim at the ground and dig");
                foreach (var s in _sites)
                {
                    var m = s.patch.Memory();
                    data += m.PersistentData; mesh += m.frontMeshBytes + m.backMeshBytes; pool += m.PooledWorking;
                    _sb.Append("  [#").Append(s.id).Append(' ').Append(s.state == SiteState.Live ? (s.hidden ? "far: plain moon" : "live") : s.state == SiteState.Preparing ? "preparing" : "removing")
                       .Append(", ").Append(PlayerDistance(s).ToString("0")).Append(" m, ").Append(s.markedCells).Append(" cells, cutout ")
                       .Append(s.coneAdded ? "on" : "off");
                    if (s.clamped > 0) _sb.Append(", ").Append(s.clamped).Append(" clamped");
                    _sb.Append(']');
                }
                _sb.Append("\nMemory: voxels+heights ").Append(Mb(data)).Append(" MB, meshes ").Append(Mb(mesh)).Append(" MB, mesh buffers ").Append(Mb(pool))
                   .Append(" MB   last stroke to mesh+collider ").Append(LastLatencyMs < 0 ? "n/a" : LastLatencyMs.ToString("0.0") + " ms")
                   .Append("   cutouts on moon ").Append(string.IsNullOrEmpty(BodyId) ? "n/a" : PlanetaryCutoutRegistry.Get(BodyId).Count.ToString())
                   .Append("   recoveries ").Append(Recoveries).Append("   push-outs ").Append(PushOuts);
                if (CutoutFailures > 0) _sb.Append("   CUTOUT FAILED x").Append(CutoutFailures);
                float out_ = _rig != null && _rig.Root != null ? Vector3.Distance(_rig.Root.position, site.AnchorWorld) : 0f;
                _sb.Append("\nDig cap: new pits within ").Append(digCapMeters.ToString("0")).Append(" m of the landing anchor (you are ").Append(out_.ToString("0"))
                   .Append(" m out)   pits farther than ").Append(revertDistanceMeters.ToString("0")).Append(" m show the plain moon");
                if (Time.unscaledTime < _clipFlashUntil || AimResult != EditResult.Applied)
                    _sb.Append(AimResult == EditResult.Rejected ? "   [aimed stroke blocked]" : AimResult == EditResult.Clipped ? "   [aimed stroke clipped to r " + AimRadius.ToString("0.00") + " m]" : "");
                _sb.Append('\n').Append(site.Readout());
                if (Time.unscaledTime < _msgUntil) _sb.Append('\n').Append(_msg);
                _readout = _sb.ToString();
            }
            var r = new Rect(10, 10, 1100, 128);
            if (_bg != null) GUI.DrawTexture(r, _bg);
            GUI.Label(new Rect(16, 12, 1090, 126), _readout, _style);
        }

        static string Mb(long b) => (b / (1024.0 * 1024.0)).ToString("0.0");

        void OnDestroy()
        {
            foreach (var s in _sites) Dispose(s);
            _sites.Clear();
            Shader.SetGlobalVector(IdSlotOn, Vector4.zero);
            if (_atlas != null) Destroy(_atlas);
            if (_previewMat != null) Destroy(_previewMat);
            if (_bg != null) Destroy(_bg);
        }
    }
}
