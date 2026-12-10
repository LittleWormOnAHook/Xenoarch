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
    /// cells around ground that was actually altered, while the moon's experimental clip shader hides the moon only well inside ground whose
    /// surface really moved. So there is one surface everywhere: the moon's own, except inside the dug footprint, where it is the voxel pit.</para>
    /// <para>Pit edges "match and blend" (9 Dec 2026): the site's ground is seeded from the radii the moon is DRAWN at
    /// (<see cref="VoxelPatchMoonRenderedHeights"/>), not the raw height function, so undug voxel ground lies on the visible moon. The mask is
    /// two signed-distance fields (<see cref="VoxelPatchDigLayout.BuildRimFields(byte[],byte[],int,int,byte[],byte[])"/>): the moon is cut only
    /// inside surface-changed cells, shrunk by <see cref="rimErodeCells"/> and dithered over the short <see cref="rimBandCells"/> (screen-pixel noise in colour passes, one hard cut in shadow and depth passes); the voxel ground draws
    /// <see cref="rimShowDilateCells"/> past every altered cell and is tucked a few cm under the moon wherever the moon still draws, so the two
    /// surfaces overlap instead of butting (no black gaps, no raised cells). The pit ground also gets the moon's own close-up detail.</para>
    /// <para>Ground safety outside the pits (9 Dec 2026): the game's landed frame gives the player a per-move ground probe and a ground guard on
    /// the moon's rolling collision patch; this scene has no landed frame, so this component stands in for both (see
    /// <see cref="installGroundProbe"/>). Without them the player could drop through the single-sided patch when it was swapped or regenerated.</para>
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

        [Header("Pit edges (match and blend)")]
        [Tooltip("The moon stays drawn this many 0.25 m cells inside the edge of ground whose surface really moved.")]
        [Range(0f, 2f)] public float rimErodeCells = 0.25f;
        [Tooltip("Beyond the erode, the moon is dithered away over this many cells (a short soft edge that follows the dug shape). Shadow and depth passes use a hard cut at the middle of this band.")]
        [Range(0.05f, 3f)] public float rimBandCells = 0.35f;
        [Tooltip("The voxel ground draws this many cells past every altered cell, so it always reaches under the moon's clip edge.")]
        [Range(1f, 6f)] public float rimShowDilateCells = 3f;
        [Tooltip("Where the moon still draws, the voxel ground is drawn this far (m) under it (visual only, colliders unchanged).")]
        [Range(0f, 0.2f)] public float rimTuckMeters = 0.04f;
        [Tooltip("Outside the moon's cut the voxel ground sinks this far (m) under the moon over `rimHideRampCells`, so the overlap strip stays hidden even where the drawn moon (an SGT LOD mesh) sits well away from the height the site was seeded from. Visual only.")]
        [Range(0f, 2f)] public float rimHideMeters = 0.12f;
        [Tooltip("Cells (0.25 m) over which the hide sink grows, counted from the end of the margin below.")]
        [Range(0.5f, 4f)] public float rimHideRampCells = 1.5f;
        [Tooltip("Tear fix (9 Dec 2026): the hide sink starts only this many cells past the moon's always-drawn edge; up to there the voxel ground stays at the tuck just under the moon, so no see-through slot can open under the moon's edge.")]
        [Range(0f, 3f)] public float rimHideMarginCells = 1f;
        [Tooltip("Extra drop (m) over the last drawn cell of the voxel ground: a skirt tucked under the moon.")]
        [Range(0f, 0.5f)] public float rimSkirtMeters = 0.15f;
        [Tooltip("Size (screen pixels) of one dither cell of the moon clip edge: 1 = pixel fine (interleaved gradient noise in screen space). Only the colour passes dither.")]
        [Range(1, 4)] public int rimDitherPixels = 1;
        [Tooltip("Debug (off by default): a flat unlit magenta sheet under each live pit (below its solid floor). Any magenta on screen is a pixel where neither the moon nor the voxel ground drew: a real see-through gap, not shadow. Nothing else in the rendering changes.")]
        public bool debugGapTint = false;
        [Tooltip("Seed the site's ground from the radii the moon is drawn at (its LOD mesh) instead of the raw height function.")]
        public bool seedFromRenderedMoon = true;
        [Tooltip("Shade the pit ground with the moon surface's own close-up detail (same textures, frame and fade).")]
        public bool pitMoonDetail = true;

        [Header("LOD hold (lip fix, Anthony 9 Dec 2026 5:24 PM)")]
        [Tooltip("Keep the moon's drawn mesh at full detail around each live pit (extra SGT observers), and seed a new site only after that mesh has settled.")]
        public bool holdLodAtPits = true;
        [Tooltip("Observers per pit: one at the centre and four at (+-spacing, +-spacing) m in the pit's tangent plane.")]
        [Range(0f, 10f)] public float lodObserverSpacingMeters = 6f;
        [Tooltip("Observer height above the ground (m).")]
        [Range(0.2f, 5f)] public float lodObserverHeightMeters = 1f;
        [Tooltip("Probes within this radius (m) of the dig spot must keep the same drawn LOD depth this long before seeding.")]
        [Range(1f, 10f)] public float lodSettleProbeRadius = 4f;
        public float lodSettleHoldSeconds = 0.5f;
        [Tooltip("If the finest depth is never reached near the spot, seed once nothing changed for this long.")]
        public float lodSettleFallbackSeconds = 2f;
        [Tooltip("Seed anyway after this long (with a warning).")]
        public float lodSettleMaxWaitSeconds = 6f;

        [Header("Pit shader warm-up (cyan wash fix, 9 Dec 2026)")]
        [Tooltip("From load, draw the pit material once per frame on a tiny hidden quad in front of the camera (scene lighting) until its shader has compiled, and keep pits hidden (moon intact) until then. The Editor draws a flat cyan, unclipped placeholder while a shader variant compiles asynchronously.")]
        public bool warmPitShader = true;
        [Tooltip("If the shader compiler is still busy (other shaders) this long after the pit passes report compiled, treat the pit shader as ready.")]
        public float pitShaderBusyGraceSeconds = 10f;
        [Tooltip("Hard cap (s): pits show after this even if the compiler is still busy (warning).")]
        public float pitShaderWaitCapSeconds = 30f;

        [Header("Ground safety outside pits (stands in for the game's landed frame)")]
        [Tooltip("Install a per-move ground probe on the moon's rolling collision (FirstPersonController.ExternalGround), as the game's landed frame does.")]
        public bool installGroundProbe = true;
        [Tooltip("Every 0.1 s: a player this far (m) under the rolling collision patch, outside pits and cutouts, is put back on it.")]
        public float guardPatchDepthMeters = 1.5f;
        [Tooltip("... or this far (m) under the authoritative moon surface where no patch is found.")]
        public float guardSurfaceDepthMeters = 3f;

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
            public readonly byte[] cut = new byte[Cells * Cells];
            public readonly byte[] show = new byte[Cells * Cells];
            public int seenVersion = -1, markedCells, alteredCells, clamped, seenBatches, seenCompleted;
            public string seedNote = "";
            public bool hidden;
            public GameObject backdrop;   // debug gap tint: magenta unlit sheet under the pit
            public readonly List<Transform> lodObservers = new List<Transform>();   // LOD hold: SGT observers at this pit
            public bool renderHidden;
            public float firstShownAt = -1f;
            public float removeAt, relief;
            public double prepareMs;
        }

        readonly List<DigSite> _sites = new List<DigSite>(MaxSlots);

        // LOD hold: a dig spot waits here (observers placed) until the drawn moon over it has settled, then the site is created and seeded.
        sealed class PendingSite
        {
            public Vector3 hit;
            public readonly List<Transform> observers = new List<Transform>();
            public VoxelPatchLodSettle settle;
            public double3[] probes;
            public double3 centreDir;
            public int shownBefore, minDepth, maxDepth, uncovered, maxPossible;
        }
        PendingSite _pending;
        VoxelPatchMoonLodHold _lodHold;
        readonly List<Transform> _holdList = new List<Transform>(16);
        string _settleNote = "";
        public string LastSettleNote { get; private set; } = "";
        public bool SitePending => _pending != null;

        // Pit shader warm-up state.
        GameObject _warmQuad; float _warmStart = -1f, _passesCompiledAt = -1f; int _warmFrames; bool _pitShaderReady;
        public bool PitShaderReady => _pitShaderReady;
        public float PitWarmStartedAt => _warmStart;
        public float PitShaderReadyAt { get; private set; } = -1f;
        public string PitWarmNote { get; private set; } = "not started";
        readonly float[] _fieldA = new float[Cells * Cells], _fieldB = new float[Cells * Cells];
        readonly bool[] _fieldMember = new bool[Cells * Cells];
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
        static readonly int IdRim = Shader.PropertyToID("_VX_DigRim");
        static readonly int IdRim2 = Shader.PropertyToID("_VX_DigRim2");
        static readonly int IdRim3 = Shader.PropertyToID("_VX_DigRim3");
        // Moon close-up detail (XA_LandscapeCloseUpDetail, t783) copied onto the pit shader's globals (VX_MoonDetail.hlsl).
        static readonly int[] IdXa =
        {
            Shader.PropertyToID("_XA_DetailAlbedo"), Shader.PropertyToID("_XA_DetailNormal"), Shader.PropertyToID("_XA_RockAlbedo"), Shader.PropertyToID("_XA_RockNormal"),
        };
        static readonly int[] IdVxm =
        {
            Shader.PropertyToID("_VXM_DetailAlbedo"), Shader.PropertyToID("_VXM_DetailNormal"), Shader.PropertyToID("_VXM_RockAlbedo"), Shader.PropertyToID("_VXM_RockNormal"),
        };
        static readonly int IdXaAnchor = Shader.PropertyToID("_XA_DetailAnchor"), IdXaBasis = Shader.PropertyToID("_XA_DetailBasis"),
            IdXaTiles = Shader.PropertyToID("_XA_DetailTiles"), IdXaFade = Shader.PropertyToID("_XA_DetailFade"), IdXaStrength = Shader.PropertyToID("_XA_DetailStrength");
        static readonly int IdVxmAnchor = Shader.PropertyToID("_VXM_DetailAnchor"), IdVxmBasis = Shader.PropertyToID("_VXM_DetailBasis"),
            IdVxmTiles = Shader.PropertyToID("_VXM_DetailTiles"), IdVxmFade = Shader.PropertyToID("_VXM_DetailFade"), IdVxmStrength = Shader.PropertyToID("_VXM_DetailStrength");

        void Awake()
        {
            if (site == null) site = FindAnyObjectByType<VoxelPatchMoonSite>();
            Shader.SetGlobalVector(IdSlotOn, Vector4.zero);   // nothing clipped until a pit exists
            Shader.SetGlobalVector(IdVxmFade, Vector4.zero);  // no moon detail on the pit shader until the moon material is read
            Shader.SetGlobalTexture(IdAtlas, Texture2D.blackTexture);   // valid neutral mask from the first frame (black = far outside every pit)
            PushRimGlobals();
        }

        void PushRimGlobals()
        {
            Shader.SetGlobalVector(IdRim, new Vector4(rimErodeCells, Mathf.Max(0.1f, rimBandCells), Mathf.Max(1f, rimShowDilateCells), VoxelPatchDigLayout.RimFieldRangeCells));
            Shader.SetGlobalVector(IdRim2, new Vector4(rimTuckMeters, rimSkirtMeters, Mathf.Max(1, rimDitherPixels), 0f));
            Shader.SetGlobalVector(IdRim3, new Vector4(rimHideMeters, Mathf.Max(0.5f, rimHideRampCells), Mathf.Max(0f, rimHideMarginCells), 0f));
        }

        void Init()
        {
            _init = true;
            _atlasBytes = new byte[AtlasSize * AtlasSize * 2];   // RG8: R = cut field, G = show field (0 = far outside)
            _atlas = new Texture2D(AtlasSize, AtlasSize, TextureFormat.RG16, false, true)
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
            PushRimGlobals();
            BuildPreview();
        }

        // ------------------------------------------------------------------ frame

        void Update()
        {
            if (site == null || !site.Ready) return;
            if (!_init) Init();
            PushRimGlobals();   // two vectors per frame: lets the rim sliders and the gap tint toggle apply live in the inspector
            TickPitWarm();
            TickPending();
            UpdateBackdrops();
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
            UpdateGroundProbe();
            SafetyNet();
            GroundGuard();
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
                if (s.state == SiteState.Live && !s.hidden && _pitShaderReady)
                {
                    on[s.slot] = 1f;
                    if (s.firstShownAt < 0f)
                    {
                        s.firstShownAt = Time.realtimeSinceStartup;
                        Debug.Log($"[VoxelPatch DigField] site #{s.id} first drawn at {s.firstShownAt:0.0} s (pit shader {PitWarmNote})");
                    }
                }
            }
            ApplyLodHold();
            Shader.SetGlobalMatrixArray(IdMatrices, _matrices);
            Shader.SetGlobalVector(IdSlotOn, on);
            PushRimGlobals();
            CopyMoonDetail();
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
            if (ok) { StrokesIssued++; VoxelPatchHandoffProbe.OnStroke(target.id); }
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

        // First stroke at a new spot. With the LOD hold on, the spot first waits (invisible, moon intact) until the drawn moon over it has
        // settled at full detail (TickPending), then CreateSiteNow seeds the site from that mesh.
        bool TryCreateSite(Vector3 hit)
        {
            if (!holdLodAtPits || site.Landscape == null) { _settleNote = "LOD hold off"; VoxelPatchHandoffProbe.OnClick(0, 0); return CreateSiteNow(hit); }
            if (_pending != null) { Say("Settling the moon's ground detail at the new pit..."); return true; }
            float fromAnchor = Vector3.Distance(hit, site.AnchorWorld);
            if (fromAnchor > digCapMeters)
            {
                Say($"Dig cap: no new pits more than {digCapMeters:0} m from the landing anchor (this spot is {fromAnchor:0} m out). Fixed gravity, the moon is not re-posed.", 4f);
                return false;
            }
            if (_lodHold == null) _lodHold = new VoxelPatchMoonLodHold(site.Landscape);
            var lt = site.Landscape.transform;
            Vector3 moonC = lt.position;
            Vector3 up = (hit - moonC).normalized;
            Vector3 fwd = Vector3.ProjectOnPlane(site.transform.forward, up);
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.ProjectOnPlane(site.transform.right, up);
            fwd.Normalize();
            Vector3 right = Vector3.Cross(up, fwd);
            var pnd = new PendingSite { hit = hit, maxPossible = _lodHold.MaxDepth };
            float sp = lodObserverSpacingMeters;
            var offs = sp > 0.01f ? new[] { Vector2.zero, new Vector2(sp, sp), new Vector2(-sp, sp), new Vector2(sp, -sp), new Vector2(-sp, -sp) } : new[] { Vector2.zero };
            foreach (var o in offs)
            {
                var go = new GameObject("VoxelPatch LOD hold observer (runtime)") { hideFlags = HideFlags.DontSave };
                go.transform.SetParent(transform, false);
                go.transform.position = hit + right * o.x + fwd * o.y + up * lodObserverHeightMeters;
                pnd.observers.Add(go.transform);
            }
            // Probes: a disk of radius lodSettleProbeRadius around the spot, every 0.5 m.
            var probes = new List<double3>();
            float pr = lodSettleProbeRadius;
            for (float z = -pr; z <= pr + 1e-3f; z += 0.5f)
            for (float x = -pr; x <= pr + 1e-3f; x += 0.5f)
            {
                if (x * x + z * z > pr * pr) continue;
                var w = hit + right * x + fwd * z;
                var ld = lt.InverseTransformDirection((w - moonC).normalized).normalized;
                probes.Add(new double3(ld.x, ld.y, ld.z));
            }
            pnd.probes = probes.ToArray();
            var cl = lt.InverseTransformDirection(up).normalized;
            pnd.centreDir = new double3(cl.x, cl.y, cl.z);
            VoxelPatchMoonRenderedHeights.DepthOver(site.Landscape, pnd.centreDir, pr / Mathf.Max(1e-4f, site.MoonScale), pnd.probes,
                out pnd.minDepth, out pnd.maxDepth, out pnd.uncovered, out _, out pnd.shownBefore);
            _pending = pnd;
            VoxelPatchHandoffProbe.OnClick(pnd.uncovered == 0 ? pnd.minDepth : -1, pnd.maxPossible);   // handoff probe (measurement only)
            Say("New pit: settling the moon's ground detail (invisible)...", 2f);
            Debug.Log($"[VoxelPatch DigField] LOD hold: {pnd.observers.Count} observers at the new dig spot; depth there now {pnd.minDepth}-{pnd.maxDepth} " +
                      $"(finest possible {pnd.maxPossible}), {pnd.uncovered}/{pnd.probes.Length} probes without a shown triangle, {pnd.shownBefore} shown SGT triangles");
            return true;
        }

        void TickPending()
        {
            var pnd = _pending;
            if (pnd == null) return;
            VoxelPatchMoonRenderedHeights.DepthOver(site.Landscape, pnd.centreDir, lodSettleProbeRadius / Mathf.Max(1e-4f, site.MoonScale), pnd.probes,
                out int mnD, out int mxD, out int unc, out int hash, out int shown);
            VoxelPatchHandoffProbe.OnLodPoll(mnD, pnd.maxPossible, unc);
            float now = Time.realtimeSinceStartup;
            var res = pnd.settle.Step(now, hash, unc == 0, mnD >= pnd.maxPossible, lodSettleHoldSeconds, lodSettleFallbackSeconds, lodSettleMaxWaitSeconds);
            if (res == VoxelPatchLodSettle.Result.Waiting) return;
            VoxelPatchHandoffProbe.OnSettled(res == VoxelPatchLodSettle.Result.Settled);
            float waited = now - pnd.settle.startedAt;
            _settleNote = $"LOD {(res == VoxelPatchLodSettle.Result.Settled ? "settled" : "NOT settled (timed out)")} after {waited:0.00} s: depth near the spot " +
                          $"{mnD}-{mxD} (finest possible {pnd.maxPossible}, before the hold {pnd.minDepth}-{pnd.maxDepth}), stable {pnd.settle.StableFor(now):0.00} s, " +
                          $"{unc} uncovered probes, shown SGT triangles {pnd.shownBefore} -> {shown}";
            LastSettleNote = _settleNote;
            if (res == VoxelPatchLodSettle.Result.TimedOut) Debug.LogWarning("[VoxelPatch DigField] " + _settleNote + " - seeding anyway");
            else Debug.Log("[VoxelPatch DigField] " + _settleNote);
            _pending = null;
            int before = _sites.Count;
            bool ok = CreateSiteNow(pnd.hit);
            if (ok && _sites.Count > before)
            {
                var s = _sites[_sites.Count - 1];
                foreach (var t in pnd.observers) { t.SetParent(s.frame.transform, true); s.lodObservers.Add(t); }
            }
            else foreach (var t in pnd.observers) if (t != null) Destroy(t.gameObject);
        }

        void ApplyLodHold()
        {
            if (_lodHold == null) return;
            _holdList.Clear();
            if (holdLodAtPits)
            {
                if (_pending != null) _holdList.AddRange(_pending.observers);
                foreach (var s in _sites) if (s.state != SiteState.Removing && !s.hidden) _holdList.AddRange(s.lodObservers);
            }
            _lodHold.Apply(_holdList);
        }

        // ------------------------------------------------------------------ pit shader warm-up (cyan wash fix)

        static bool EditorShaderCompiling()
        {
#if UNITY_EDITOR
            return UnityEditor.ShaderUtil.anythingCompiling;
#else
            return false;
#endif
        }

        // Passes of the material's own variant (Editor). Passes that never compile in this pipeline (built-in-only passes of the copied shader)
        // are skipped once the compiler has been idle for 2 s with them still pending, as the game's loading screen does.
        bool[] _passSkip; float _compilerIdleSince = -1f; public int PitPassesSkipped { get; private set; }
        bool PassesCompiled(Material m, bool busy, float now)
        {
#if UNITY_EDITOR
            if (_passSkip == null || _passSkip.Length != m.passCount) _passSkip = new bool[m.passCount];
            bool all = true;
            for (int i = 0; i < m.passCount; i++)
            {
                if (_passSkip[i] || UnityEditor.ShaderUtil.IsPassCompiled(m, i)) continue;
                all = false;
                UnityEditor.ShaderUtil.CompilePass(m, i, false);
            }
            if (all || busy) { _compilerIdleSince = -1f; return all; }
            if (_compilerIdleSince < 0f) _compilerIdleSince = now;
            if (now - _compilerIdleSince < 2f) return false;
            for (int i = 0; i < m.passCount; i++)
                if (!_passSkip[i] && !UnityEditor.ShaderUtil.IsPassCompiled(m, i)) { _passSkip[i] = true; PitPassesSkipped++; }
#endif
            return true;
        }

        void TickPitWarm()
        {
            if (_pitShaderReady) return;
            float now = Time.realtimeSinceStartup;
            if (!warmPitShader) { MarkPitReady(now, "warm-up off"); return; }
            var mat = site.GroundMaterialInstance != null ? site.GroundMaterialInstance : site.groundMaterial;
            if (mat == null) { MarkPitReady(now, "no pit material"); return; }
            var cam = Camera.main != null ? Camera.main : (_rig != null ? _rig.ViewCamera : null);
            if (cam == null) return;
            if (_warmQuad == null)
            {
                _warmQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
                _warmQuad.name = "VoxelPatch pit shader warm-up (runtime, hidden)";
                _warmQuad.hideFlags = HideFlags.DontSave;
                var col = _warmQuad.GetComponent<Collider>(); if (col != null) Destroy(col);
                _warmQuad.layer = gameObject.layer;
                var r = _warmQuad.GetComponent<MeshRenderer>();
                r.sharedMaterial = mat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                r.receiveShadows = true;
                _warmStart = now;
                PitWarmNote = "warming";
                Debug.Log($"[VoxelPatch DigField] pit shader warm-up started at {now:0.0} s (hidden draw of '{mat.name}' in front of '{cam.name}'; the pit shader discards every pixel while no pit exists)");
            }
            var qt = _warmQuad.transform;
            if (qt.parent != cam.transform)
            {
                qt.SetParent(cam.transform, false);
                qt.localPosition = new Vector3(0f, 0f, cam.nearClipPlane + 0.5f);
                qt.localRotation = Quaternion.Euler(0f, 180f, 0f);
                qt.localScale = Vector3.one * 0.05f;
            }
            _warmFrames++;
            bool busy = EditorShaderCompiling();
            bool passes = PassesCompiled(mat, busy, now);
            if (passes && _passesCompiledAt < 0f) _passesCompiledAt = now;
            if (_warmFrames >= 3 && passes && !busy) MarkPitReady(now, $"compiled {now - _warmStart:0.0} s after the warm-up started");
            else if (_warmFrames >= 3 && passes && now - _passesCompiledAt >= pitShaderBusyGraceSeconds)
                MarkPitReady(now, $"pit passes compiled; shader compiler still busy (other shaders) after {pitShaderBusyGraceSeconds:0} s grace");
            else if (now - _warmStart >= pitShaderWaitCapSeconds)
            {
                MarkPitReady(now, $"wait cap {pitShaderWaitCapSeconds:0} s reached (passes compiled {passes}, compiler busy {busy})");
                Debug.LogWarning("[VoxelPatch DigField] pit shader warm-up: " + PitWarmNote);
            }
        }

        void MarkPitReady(float now, string note)
        {
            _pitShaderReady = true;
            PitShaderReadyAt = now;
            PitWarmNote = $"ready at {now:0.0} s ({note}; {PitPassesSkipped} passes never compile in this pipeline, skipped)";
            if (_warmQuad != null) { Destroy(_warmQuad); _warmQuad = null; }
            Debug.Log("[VoxelPatch DigField] pit shader " + PitWarmNote);
        }

        bool CreateSiteNow(Vector3 hit)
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
            if (_lastSeedValid)
            {
                s2.seedNote = $"ground on the drawn moon {_lastSeed.rendered}/{_lastSeed.samples}, max |drawn - function| {_lastSeed.maxAbs * scale:0.000} m, seed depth {_lastSeed.minDepth}-{_lastSeed.maxDepth}; {_settleNote}";
                Debug.Log($"[VoxelPatch DigField] site #{s2.id} ground seeded from the drawn moon: {_lastSeed}");
                if (_lastSeed.fallback > _lastSeed.samples / 10)
                    Debug.LogWarning($"[VoxelPatch DigField] site #{s2.id}: {_lastSeed.fallback} of {_lastSeed.samples} ground samples had no drawn moon triangle over them " +
                                     "and use the raw height function (their pit edges may show a small step).");
            }
            else s2.seedNote = "ground from the height function (rendered seeding off); " + _settleNote;
            _settleNote = "";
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
            VoxelPatchHandoffProbe.OnSiteCreated(this, s2.id, s2.prepareMs, s2.frame.transform, s2.patch);
            ClearSlot(s2.slot);
            SitesCreated++;
            Say($"New pit #{s2.id} {fromAnchor:0} m from the anchor: preparing (invisible)...", 2f);
            Debug.Log($"[VoxelPatch DigField] site #{s2.id} slot {s2.slot} at {fromAnchor:0.0} m from the anchor, relief {s2.relief:0.00} m, " +
                      $"{s2.clamped} samples clamped, setup {s2.prepareMs:0.0} ms");
            return true;
        }

        VoxelPatchMoonRenderedHeights.Stats _lastSeed; bool _lastSeedValid;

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
                _lastSeed = default; _lastSeedValid = false;
                if (seedFromRenderedMoon)
                {
                    var cd = lt.InverseTransformDirection((o - centre).normalized).normalized;
                    double foot = SiteSize * 0.7072 / Mathf.Max(1e-4f, scale);
                    _lastSeed = VoxelPatchMoonRenderedHeights.Resolve(site.Landscape, site.Heights, new double3(cd.x, cd.y, cd.z), foot, dirs, radii);
                    _lastSeedValid = true;
                }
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

        // Debug gap tint: one flat unlit magenta sheet at the bottom of each live, shown pit (below its solid floor, so every real ground
        // surface hides it). Magenta on screen = nothing drew there. Created on demand, hidden (not destroyed) when the tint is off.
        Material _backdropMat;
        void UpdateBackdrops()
        {
            foreach (var s in _sites)
            {
                bool want = debugGapTint && s.state == SiteState.Live && !s.hidden && s.root != null;
                if (want && s.backdrop == null)
                {
                    if (_backdropMat == null)
                    {
                        var sh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Hidden/Internal-Colored");
                        if (sh == null) { debugGapTint = false; Debug.LogWarning("[VoxelPatch DigField] gap tint: no unlit shader found"); return; }
                        _backdropMat = new Material(sh) { name = "VX gap tint (runtime)", hideFlags = HideFlags.DontSave };
                        if (_backdropMat.HasProperty("_BaseColor")) _backdropMat.SetColor("_BaseColor", Color.magenta);
                        if (_backdropMat.HasProperty("_Color")) _backdropMat.SetColor("_Color", Color.magenta);
                        if (_backdropMat.HasProperty("_Cull")) _backdropMat.SetFloat("_Cull", 0f);
                    }
                    var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    q.name = "VX gap tint sheet";
                    q.hideFlags = HideFlags.DontSave;
                    var col = q.GetComponent<Collider>(); if (col != null) Destroy(col);
                    q.layer = s.root.gameObject.layer;
                    q.transform.SetParent(s.root, false);
                    q.transform.localPosition = new Vector3(SiteSize * 0.5f, 0.1f, SiteSize * 0.5f);
                    q.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                    q.transform.localScale = new Vector3(SiteSize + 2f, SiteSize + 2f, 1f);
                    var r = q.GetComponent<MeshRenderer>();
                    r.sharedMaterial = _backdropMat; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
                    s.backdrop = q;
                }
                if (s.backdrop != null && s.backdrop.activeSelf != want) s.backdrop.SetActive(want);
            }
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
                    VoxelPatchHandoffProbe.OnPatchLive(s.id);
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
                    if (hide != s.hidden) s.hidden = hide;
                    bool rHide = s.hidden || !_pitShaderReady;   // cyan wash fix: no pit pixels until the pit shader has compiled
                    if (rHide != s.renderHidden) { s.renderHidden = rHide; s.patch.RenderersHidden = rHide; }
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
            VoxelPatchHandoffProbe.OnConeAdded(s.id);
            double baseR = site.Landscape.Radius;
            double eff = VoxelPatchDigLayout.EffectiveCutRadius(s.cone.ToCone(baseR), baseR) * site.MoonScale;
            Debug.Log($"[VoxelPatch DigField] site #{s.id} cutout on '{body}': requested r {r * site.MoonScale:0.00} m, the collision patch removes r {eff:0.00} m " +
                      $"(diggable square half-diagonal {InnerHalf * 1.41421356f:0.00} m, voxel square half-side {SiteSize * 0.5f:0.0} m)");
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
            foreach (var t in s.lodObservers) if (t != null) Destroy(t.gameObject);
            s.lodObservers.Clear();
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
                s.markedCells = VoxelPatchDigLayout.BuildRimFields(s.patch.AlteredColumns, s.patch.SurfaceChangedColumns, Cells, Cells,
                    s.cut, s.show, _fieldA, _fieldB, _fieldMember);
                int altered = 0;
                for (int k = 0; k < _fieldMember.Length; k++) if (_fieldMember[k]) altered++;
                s.alteredCells = altered;
                int ox = (s.slot & 1) * Cells, oy = (s.slot >> 1) * Cells;
                for (int j = 0; j < Cells; j++)
                {
                    int row = ((oy + j) * AtlasSize + ox) * 2, src = j * Cells;
                    for (int q = 0; q < Cells; q++) { _atlasBytes[row + q * 2] = s.cut[src + q]; _atlasBytes[row + q * 2 + 1] = s.show[src + q]; }
                }
                _atlasDirty = true;
            }
        }

        void ClearSlot(int slot)
        {
            if (_atlasBytes == null) return;
            int ox = (slot & 1) * Cells, oy = (slot >> 1) * Cells;
            for (int j = 0; j < Cells; j++) System.Array.Clear(_atlasBytes, ((oy + j) * AtlasSize + ox) * 2, Cells * 2);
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
                    VoxelPatchHandoffProbe.OnPushOut(lifted);
                    _rig.Teleport(_rig.Root.position + up * lifted, _rig.Root.rotation);
                    Debug.LogWarning($"[VoxelPatch DigField] capsule inside new ground after a swap; lifted {lifted:0.0} m (push-out #{PushOuts}).");
                }
            }
        }

        // ------------------------------------------------------------------ ground probe + guard (stand-in for the landed frame)

        FirstPersonController.GroundProbe _probeFn;
        bool _probeInstalled;
        float _gapSince = -1f, _lastGap, _nextBackstop, _nextGapLog, _nextGuard, _nextGuardLog, _nextProbeLog;
        public int ProbeCorrections { get; private set; }
        public int GapBackstops { get; private set; }
        public int GuardRescues { get; private set; }
        float _probeLifted;

        void UpdateGroundProbe()
        {
            bool want = installGroundProbe && site != null && site.GroundConfirmed && site.LocalCollider != null && site.LocalCollider.Ready;
            if (want && !_probeInstalled)
            {
                if (FirstPersonController.ExternalGround != null) return;   // someone else (the real landed frame) already owns it
                if (_probeFn == null) _probeFn = Probe;
                FirstPersonController.ExternalGround = _probeFn;
                FirstPersonController.ExternalGroundCorrected += OnProbeCorrected;
                _probeInstalled = true;
                Debug.Log("[VoxelPatch DigField] ground probe installed on the moon's rolling collision (stand-in for the game's landed frame).");
            }
            else if (!want && _probeInstalled) RemoveGroundProbe();
        }

        void RemoveGroundProbe()
        {
            if (!_probeInstalled) return;
            _probeInstalled = false;
            if (FirstPersonController.ExternalGround == _probeFn) FirstPersonController.ExternalGround = null;
            FirstPersonController.ExternalGroundCorrected -= OnProbeCorrected;
        }

        void OnProbeCorrected(FirstPersonController fpc, float lifted)
        {
            ProbeCorrections++;
            _probeLifted += lifted;
            if (Time.unscaledTime >= _nextProbeLog)
            {
                _nextProbeLog = Time.unscaledTime + 10f;
                Debug.Log($"[VoxelPatch DigField] ground probe kept the player on the moon's collision ({ProbeCorrections} corrections, {_probeLifted:0.00} m total so far).");
            }
        }

        /// <summary>True where the moon's rolling collision must not hold the player up: inside a dig site's square (its voxel colliders own
        /// that ground, pits stay open) or a collision cutout.</summary>
        bool InsidePitGround(Vector3 world, PlanetaryLocalCollider local, out double r, out double3 lf)
        {
            lf = default; r = 0;
            var inSite = SiteContaining(world, 0.5f);
            if (inSite != null && inSite.state == SiteState.Live) return true;
            var frame = local.Frame;
            if (frame == null) return true;
            var l = frame.InverseTransformPoint(world);
            lf = new double3(l.x, l.y, l.z);
            r = math.length(lf);
            if (r < 1.0) return true;
            string body = local.Source != null ? local.Source.BodyId : null;
            return !string.IsNullOrEmpty(body) && PlanetaryCutoutRegistry.Contains(body, lf / r, local.Source.BaseRadius, 1.0);
        }

        /// <summary>Same contract as the landed frame's t783 probe: the patch height under the feet; where no patch is found, the
        /// authoritative surface for this move plus an urgent patch request (and a synchronous cook if the gap outlives 0.3 s).</summary>
        bool Probe(Vector3 feet, out float groundY)
        {
            groundY = 0f;
            if (this == null || site == null) return false;
            var local = site.LocalCollider;
            if (local == null || !local.Ready) return false;
            if (InsidePitGround(feet, local, out double r, out _)) return false;
            Vector3 up = Vector3.up;   // fixed world gravity in this scene (the FirstPersonController probes along world Y)
            if (local.RaycastPatches(new Ray(feet + up * 3f, -up), 8f, out var hit))
            {
                _gapSince = -1f;
                groundY = hit.point.y;
                return true;
            }
            double sr = local.SurfaceRadiusAt(feet);
            float delta = (float)(sr - r) * site.MoonScale;
            if (Mathf.Abs(delta) > 60f) return false;
            if (delta > -2f) OnCoverageGap(local, feet);
            groundY = feet.y + delta;
            return true;
        }

        void OnCoverageGap(PlanetaryLocalCollider local, Vector3 feet)
        {
            float now = Time.unscaledTime;
            if (_gapSince < 0f || now - _lastGap > 0.2f) _gapSince = now;
            _lastGap = now;
            if (_rig != null && !local.HasAnchor(PlanetaryLocalCollider.PlayerAnchor)) local.SetAnchor(PlanetaryLocalCollider.PlayerAnchor, _rig.Root);
            local.RequestCoverage(PlanetaryLocalCollider.PlayerAnchor);
            if (now - _gapSince > 0.3f && now >= _nextBackstop)
            {
                _nextBackstop = now + 1f;
                GapBackstops++;
                if (now >= _nextGapLog)
                {
                    _nextGapLog = now + 20f;
                    Debug.LogWarning($"[VoxelPatch DigField] coverage gap under the feet for {now - _gapSince:0.00} s (backstop #{GapBackstops}); cooking a patch now. {local.DescribeCoverage(feet)}");
                }
                local.EnsureGroundNow(feet, PlanetaryLocalCollider.PlayerAnchor);
                Physics.SyncTransforms();
            }
        }

        /// <summary>Every 0.1 s, outside pits and cutouts: a player well under the moon's surface is put back on top (the landed frame's
        /// GroundGuard, t788). Logs every rescue (rate-limited), so a fall-through shows up in Editor.log with its cause.</summary>
        void GroundGuard()
        {
            if (!installGroundProbe || _rig == null || _cc == null || !_cc.enabled || site == null || !site.GroundConfirmed) return;
            if (Time.unscaledTime < _nextGuard) return;
            _nextGuard = Time.unscaledTime + 0.1f;
            var local = site.LocalCollider;
            if (local == null || !local.Ready) return;
            float s = Mathf.Abs(_cc.transform.lossyScale.y);
            var feet = _cc.transform.TransformPoint(_cc.center) - Vector3.up * (_cc.height * 0.5f * s);
            if (InsidePitGround(feet, local, out double r, out _)) return;
            var up = Vector3.up;
            Vector3 dest; float depth; string what;
            if (local.RaycastPatches(new Ray(feet + up * 40f, -up), 80f, out var hit))
            {
                depth = Vector3.Dot(hit.point - feet, up);
                if (depth <= guardPatchDepthMeters) return;
                dest = hit.point + up * 0.1f; what = $"patch '{hit.collider.name}'";
            }
            else
            {
                depth = (float)(local.SurfaceRadiusAt(feet) - r) * site.MoonScale;
                if (depth <= guardSurfaceDepthMeters || depth > 200f) return;
                dest = feet + up * (depth + 0.1f); what = "authoritative surface (no patch under the feet)";
                local.EnsureGroundNow(dest, PlanetaryLocalCollider.PlayerAnchor);
            }
            GuardRescues++;
            var offset = _rig.Root.position - feet;
            _rig.Teleport(dest + offset, _rig.Root.rotation);
            Physics.SyncTransforms();
            if (Time.unscaledTime >= _nextGuardLog)
            {
                _nextGuardLog = Time.unscaledTime + 5f;
                Debug.LogWarning($"[VoxelPatch DigField] GROUND GUARD #{GuardRescues}: player {depth:0.00} m under the {what} outside the pits; put back on top. {local.DescribeCoverage(feet)}");
            }
            Say($"Ground guard: you were {depth:0.0} m under the moon's surface and were put back on top (#{GuardRescues}).", 5f);
        }

        // ------------------------------------------------------------------ pit shading: the moon's close-up detail

        void CopyMoonDetail()
        {
            var m = pitMoonDetail && site != null && site.Landscape != null ? site.Landscape.Material : null;
            if (m == null || !m.HasProperty(IdXaFade) || !m.HasProperty(IdXa[0]))
            {
                Shader.SetGlobalVector(IdVxmFade, Vector4.zero);
                return;
            }
            for (int i = 0; i < IdXa.Length; i++)
            {
                var t = m.HasProperty(IdXa[i]) ? m.GetTexture(IdXa[i]) : null;
                if (t == null) { Shader.SetGlobalVector(IdVxmFade, Vector4.zero); return; }
                Shader.SetGlobalTexture(IdVxm[i], t);
            }
            Shader.SetGlobalVector(IdVxmAnchor, m.GetVector(IdXaAnchor));
            Shader.SetGlobalMatrix(IdVxmBasis, m.GetMatrix(IdXaBasis));
            Shader.SetGlobalVector(IdVxmTiles, m.GetVector(IdXaTiles));
            Shader.SetGlobalVector(IdVxmFade, m.GetVector(IdXaFade));
            Shader.SetGlobalVector(IdVxmStrength, m.GetVector(IdXaStrength));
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
                if (_sites.Count == 0) _sb.Append(_pending != null ? " settling the moon's ground detail at the new pit..." : " none yet - aim at the ground and dig");
                foreach (var s in _sites)
                {
                    var m = s.patch.Memory();
                    data += m.PersistentData; mesh += m.frontMeshBytes + m.backMeshBytes; pool += m.PooledWorking;
                    _sb.Append("  [#").Append(s.id).Append(' ').Append(s.state == SiteState.Live ? (s.hidden ? "far: plain moon" : "live") : s.state == SiteState.Preparing ? "preparing" : "removing")
                       .Append(", ").Append(PlayerDistance(s).ToString("0")).Append(" m, ").Append(s.markedCells).Append(" dug / ").Append(s.alteredCells).Append(" altered cells, cutout ")
                       .Append(s.coneAdded ? "on" : "off");
                    if (s.clamped > 0) _sb.Append(", ").Append(s.clamped).Append(" clamped");
                    _sb.Append(']');
                }
                _sb.Append("\nMemory: voxels+heights ").Append(Mb(data)).Append(" MB, meshes ").Append(Mb(mesh)).Append(" MB, mesh buffers ").Append(Mb(pool))
                   .Append(" MB   last stroke to mesh+collider ").Append(LastLatencyMs < 0 ? "n/a" : LastLatencyMs.ToString("0.0") + " ms")
                   .Append("   cutouts on moon ").Append(string.IsNullOrEmpty(BodyId) ? "n/a" : PlanetaryCutoutRegistry.Get(BodyId).Count.ToString())
                   .Append("   recoveries ").Append(Recoveries).Append("   push-outs ").Append(PushOuts);
                if (CutoutFailures > 0) _sb.Append("   CUTOUT FAILED x").Append(CutoutFailures);
                _sb.Append("\nGround: probe ").Append(_probeInstalled ? "on" : (installGroundProbe ? "waiting" : "off")).Append(" (").Append(ProbeCorrections).Append(" corrections)   gap backstops ")
                   .Append(GapBackstops).Append("   guard rescues ").Append(GuardRescues);
                if (_sites.Count > 0) _sb.Append("   newest pit: ").Append(_sites[_sites.Count - 1].seedNote);
                float out_ = _rig != null && _rig.Root != null ? Vector3.Distance(_rig.Root.position, site.AnchorWorld) : 0f;
                _sb.Append("\nDig cap: new pits within ").Append(digCapMeters.ToString("0")).Append(" m of the landing anchor (you are ").Append(out_.ToString("0"))
                   .Append(" m out)   pits farther than ").Append(revertDistanceMeters.ToString("0")).Append(" m show the plain moon");
                if (Time.unscaledTime < _clipFlashUntil || AimResult != EditResult.Applied)
                    _sb.Append(AimResult == EditResult.Rejected ? "   [aimed stroke blocked]" : AimResult == EditResult.Clipped ? "   [aimed stroke clipped to r " + AimRadius.ToString("0.00") + " m]" : "");
                _sb.Append('\n').Append(site.Readout());
                if (Time.unscaledTime < _msgUntil) _sb.Append('\n').Append(_msg);
                _readout = _sb.ToString();
            }
            var r = new Rect(10, 10, 1100, 146);
            if (_bg != null) GUI.DrawTexture(r, _bg);
            GUI.Label(new Rect(16, 12, 1090, 144), _readout, _style);
        }

        static string Mb(long b) => (b / (1024.0 * 1024.0)).ToString("0.0");

        void OnDestroy()
        {
            foreach (var s in _sites) Dispose(s);
            _sites.Clear();
            Shader.SetGlobalVector(IdSlotOn, Vector4.zero);
            Shader.SetGlobalVector(IdVxmFade, Vector4.zero);
            RemoveGroundProbe();
            if (_atlas != null) Destroy(_atlas);
            if (_previewMat != null) Destroy(_previewMat);
            if (_bg != null) Destroy(_bg);
        }
    }
}
