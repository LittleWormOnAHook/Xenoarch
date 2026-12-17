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
    /// <para>The moon is never converted to voxels. The first stroke at a new spot creates a <b>dig site</b>: one 40 x 40 x 16 m voxel patch
    /// (0.25 m voxels) in that spot's own tangent frame, its ground sampled from the moon's authoritative height function. Its middle 34 x 34 m
    /// is diggable; the outer 3 m ring is collider-only (edge wall: no dig or add stroke reaches it). Preparation is invisible: every chunk is meshed (that mesh is the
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
    /// Controls (the equipped hotbar dig tool; 10 Dec 2026: no free dig, slot 2 Sonic Excavator is the default): hold LMB dig, wheel or [ ] brush size; with no tool in hand nothing digs.
    /// </summary>
    [DefaultExecutionOrder(-40)]
    public sealed class VoxelPatchMoonDigField : MonoBehaviour
    {
        public const float SiteSize = 40f, SiteHeight = 16f, RingMeters = 3f, InnerHalf = SiteSize * 0.5f - RingMeters;
        // 40 m sites with a 3 m collider-only ring (Anthony, 9 Dec 2026: "make it 40m and 3m ring"): 34 x 34 m diggable, 0.25 m voxels,
        // 160 cells = 5 chunks of 32 per side. The pit atlas holds 2 x 2 slots of Cells x Cells.
        const int Cells = 160, AtlasSize = 2 * Cells, MaxSlots = 4, MaxCutoutTilesPerSide = 9;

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
        [Tooltip("Single-cone cutout radius = diggable half-diagonal + this, used when that one circle (plus one moon collider cell) stays inside the voxel square.")]
        public float cutoutMarginMeters = 0.5f;
        [Tooltip("When one circle would reach past the voxel square (34 m diggable inside 40 m), the diggable square is tiled n x n (n odd) and each tile cone is its half-diagonal + this.")]
        public float cutoutTileMarginMeters = 0.25f;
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
        [Range(0f, 10f)] public float lodObserverSpacingMeters = 10f;   // 40 m sites: corner observers at (+-10, +-10) keep every diggable point within 14.1 m of one
        [Tooltip("Observer height above the ground (m).")]
        [Range(0.2f, 5f)] public float lodObserverHeightMeters = 1f;
        [Tooltip("Probes within this radius (m) of the dig spot must keep the same drawn LOD depth this long before seeding.")]
        [Range(1f, 10f)] public float lodSettleProbeRadius = 5f;
        public float lodSettleHoldSeconds = 0.5f;
        [Tooltip("If the finest depth is never reached near the spot, seed once nothing changed for this long.")]
        public float lodSettleFallbackSeconds = 2f;
        [Tooltip("Seed anyway after this long (with a warning).")]
        public float lodSettleMaxWaitSeconds = 6f;

        [Header("Geology (Phase 2, 10 Dec 2026)")]
        [Tooltip("Stored geology class per voxel (regolith, sediment, basalt, iron ore). Data only; digging is unchanged. Takes effect for pits created after the change.")]
        public bool geology = true;
        [Tooltip("Debug view: draw the pit ground in strata colours (grey spoil, tan regolith, brown sediment, dark-blue basalt, orange iron ore). F10 toggles it in Play.")]
        public bool strataView = false;
        bool _strataApplied;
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
        [Tooltip("Hold-to-repeat (Anthony, 10 Dec 2026): while LMB or RMB is held and the brush is not moving, strokes repeat this many times a second, each re-anchored on the current surface under the aim point. A tap is one stroke; dragging keeps the normal cadence.")]
        [Min(0.5f)] public float holdRepeatsPerSecond = VoxelPatchHoldRepeat.DefaultRate;
        public float brushRadius = 1.0f;
        [Tooltip("Tool strength in % (Anthony, 9 Dec 2026): Ctrl + mouse scroll steps it (5 % steps, 1 % below 10 %). The share of the full stroke's material one stroke removes or adds; the sphere preview gets fainter as it drops.")]
        [Range(0, 100)] public int brushStrengthPercent = 10;
        float Strength01 => Mathf.Clamp01(brushStrengthPercent / 100f);
        public float minBrush = 0.3f, maxBrush = 3.0f;
        [Header("Hardness and tools (Phase 3, 10 Dec 2026)")]
        [Tooltip("Hardness rating of the free-dig brush when no tool is held (debug). 0 = no hardness (the old behaviour), 2 = like the Sonic Excavator (sediment yes, basalt barely), 4 = like the Sonic Burster (cuts basalt).")]
        [Range(0f, 4f)] public float freeDigRating = 2f;
        VoxelToolProfile _tool = VoxelToolProfile.Free(2f);
        float _r = 1f;   // brush radius in use: the player's size, limited by the held tool's head
        public float reach = 14f;
        [Min(0f)] public float bufferRingMeters = 0.25f;
        public bool directionalAdd = true;
        [Range(0.1f, 1.5f)] public float addStepFraction = 0.5f;
        [Range(0f, 1f)] public float addDirectionSmoothing = 0.15f;
        [Min(0f)] public float addStillPixels = 1.0f;

        [Header("Aim warm-up (Anthony, 9 Dec 2026)")]
        [Tooltip("With the free dig tool out, a steady aim at fresh ground starts the new pit's settle and build in the background: an invisible standby patch (no collision, no cutout, the moon untouched). The first dig or add stroke commits it.")]
        public bool warmOnAim = true;
        [Tooltip("The aim must stay on one spot (inside the dead zone) this long before the warm-up starts.")]
        [Range(0.05f, 1f)] public float warmSteadySeconds = 0.25f;
        [Tooltip("Aim movement (m) that still counts as the same spot for the steady-aim timer.")]
        [Range(0.1f, 3f)] public float warmDeadZoneMeters = 0.75f;
        [Tooltip("An unused standby (or settling spot) is dropped, and its observers released, once the aim has been off it this long. Aiming back sooner reuses it.")]
        [Range(0.5f, 10f)] public float standbyGraceSeconds = 2.5f;
        [Tooltip("A click queued before the new pit is ready is cancelled if the aim moves more than this (m) from where it was made.")]
        [Range(0.5f, 6f)] public float queueCancelMeters = 2f;
        [Tooltip("At a NEW pit only: after it is committed and its collider handoff and moon cut are confirmed, wait this long before the queued first stroke digs. Digging in a live pit is always instant.")]
        [Range(0f, 0.5f)] public float firstStrokeDelaySeconds = 0.1f;
        [Tooltip("If the moon cut can't be confirmed this long after the handoff, the first stroke goes ahead anyway (warning).")]
        [Range(0.2f, 5f)] public float cutConfirmMaxWaitSeconds = 1.5f;
        [Tooltip("Show the 'Tool calibrating...' card at a new spot: while it warms up (when you aim at it) and while a click waits, until the first stroke digs.")]
        public bool calibratingPopup = true;

        [Header("Ground match under the player (hop fix, 9 Dec 2026)")]
        [Tooltip("Seed the patch ground from the moon's walking collider (instead of the drawn mesh) around the player's feet, so both colliders agree where he stands at the handoff.")]
        public bool matchMoonColliderNearPlayer = true;
        [Tooltip("Full match within this radius (m) of the feet...")]
        [Range(0.3f, 3f)] public float heightMatchInnerMeters = 0.75f;
        [Tooltip("...blending back to the drawn-moon seed by this radius (m).")]
        [Range(0.5f, 5f)] public float heightMatchOuterMeters = 1.75f;
        [Tooltip("At commit: if the patch ground and the moon collider under the capsule differ by more than this (m), the ground under the player is re-matched (one quick rebuild) before the handoff.")]
        [Range(0.002f, 0.1f)] public float heightMatchToleranceMeters = 0.015f;
        [Tooltip("Fallback push-out after a swap: the exact penetration plus this skin (m), instead of the old fixed 0.1 m steps.")]
        [Range(0f, 0.05f)] public float pushOutSkinMeters = 0.005f;

        [Header("Fall-through safety (9 Dec 2026 playtest)")]
        [Tooltip("The moon cut waits until the pit's colliders are verified under the player; if they can't be verified for this long the pit is cancelled and the moon keeps its ground.")]
        [Range(0.2f, 3f)] public float cutVerifyAbortSeconds = 1f;
        [Tooltip("If the player's ground is still off by more than this (m) after re-matching (outside the pit's height range, e.g. a steep crater wall), the commit is refused and nothing changes.")]
        [Range(0.05f, 2f)] public float largeMismatchRefuseMeters = 0.3f;
        [Tooltip("After a hover warm-up is refused (cap, placement or slots), don't retry it until the aim moves this far (m) or a pit is added, removed or committed.")]
        [Range(1f, 20f)] public float warmRefuseBackoffMeters = 6f;
        [Tooltip("Last-resort net: falling inside a live pit with no ground within 2 m and no pit collider below removes that pit so the moon's ground returns (logged as an error).")]
        public bool fallRescue = true;
        [Range(1f, 10f)] public float fallSpeedMetersPerSecond = 3f;

        enum SiteState { Preparing, Standby, Live, Removing }   // Standby = built, uncommitted: no collision, no cutout, no mask

        sealed class DigSite
        {
            public int id, slot;
            public GameObject frame;
            public Transform root;
            public VoxelPatch patch;
            public SiteState state;
            public int liveFrame;
            public bool coneAdded;
            public PlanetaryCutout cone;                               // centre tile (cut check ray, logs)
            public readonly List<PlanetaryCutout> cones = new List<PlanetaryCutout>();   // every cone this site put in the registry
            public int coneTiles = 1;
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
            public double prepareMs, sampleMs, buildMs;
            public int gen, genMark;                 // aim warm-up: generation id; BatchesCompleted when the current build started
            public bool committed, autoCommit, rematched, cutBlocked, verifyRetried;
            public float readyAt = -1f, liveAt = -1f;
            public float height = SiteHeight;   // 14 Dec 2026: vertical size of this site's patch (grows with the relief so steep ground is not clamped flat)
            public float[] seedHeights; public int seedRes; public float seedLo, seedHi;   // the clamped seed grid (re-match under the player)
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
            public int gen; public bool quiet, autoCommit;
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
        VoxelPatchHoldRepeat _hold;
        GameObject _preview; Material _previewMat;
        // Ground ring (Anthony, 9 Dec 2026): a thin line lying on the ground where the brush sphere meets it, in the preview's state colour.
        const int RingSegments = 40;
        LineRenderer _ring; Material _ringMat;
        readonly Vector3[] _ringPts = new Vector3[RingSegments];
        readonly RaycastHit[] _ringHits = new RaycastHit[8];
        // Dig press (dig size fix, 9 Dec 2026): a held press digs on the surface it started on instead of following the ray into its hole.
        VoxelPatchDigPress _press; DigSite _pressSite;
        float _lastStrokeAt = -1f;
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
        // Aim warm-up / standby / queued first stroke (Anthony, 9 Dec 2026)
        readonly VoxelPatchAimWarmup _warm = new VoxelPatchAimWarmup();
        DigSite _standby;          // the one uncommitted patch (building or ready)
        DigSite _queuedSite;       // the new pit whose first stroke is waiting for its handoff
        float _cutSeenAt = -1f;
        bool _onWarm, _cancelledThisPress;
        string _refuseReason;
        FirstPersonController _fpc;
        public int FallRescues { get; private set; }
        VoxelPatchCalibratingHud _hud;
        public bool CalibratingShown => _hud != null && _hud.Visible;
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
            VoxelPatchSeamMatch.Clear();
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
            Shader.SetGlobalVector(IdHeight, new Vector4(-2f, 400f, 0f, 0f));   // 14 Dec 2026: tall enough for sites whose patch grew with the relief (was SiteHeight + 2)
            for (int i = 0; i < MaxSlots; i++) _matrices[i] = Matrix4x4.identity;
            Shader.SetGlobalMatrixArray(IdMatrices, _matrices);
            Shader.SetGlobalVector(IdSlotOn, Vector4.zero);
            PushRimGlobals();
            BuildPreview();
        }

        // ------------------------------------------------------------------ frame

        [Header("Test scene mode (10 Dec 2026)")]
        [Tooltip("Start like the main menu's New Test All: the game's own TestAllLoadout (everything unlocked, all tools on the hotbar). Only in a throw-away session (XenoarchRuntime.SuppressSaves, set by the TEST: MOON DIG button), so a real save is never touched.")]
        public bool grantAllTools = true;
        bool _granted;
        [Tooltip("The debug readout overlay (OnGUI). Off in the main game (CetiBetaVoxelDigHost).")] public bool showReadout = true;

        [Header("Tool effects (10 Dec 2026)")]
        [Tooltip("The main game's sonic tool effects on the moon: beam / line fans, dust and chunks, sounds (VoxelPatchToolFx).")] public bool toolEffects = true;
        [Tooltip("Strokes spend the game's suit energy and heat (SonicTools.Spend); an overheated emitter or empty suit stops digging, like in the main game. Power Cells (X) recharge.")] public bool useEnergyHeat = true;
        readonly VoxelPatchToolFx _fx = new VoxelPatchToolFx();
        bool _fxBound, _fxHeld; string _fxBlock;

        void GrantTestLoadout()
        {
            var rt = DMI.Xenoarch.Core.XenoarchRuntime.Instance; var s = DMI.Xenoarch.Core.XenoarchRuntime.Session;
            if (rt == null || s == null || !rt.SessionActive) return;
            _granted = true;
#if UNITY_EDITOR
            // 10 Dec 2026: Play started straight in this experimental scene (no menu) is also test mode. XenoarchRuntime.Start already made a fresh
            // in-memory New Game for direct Play; saves are switched off first so the test loadout can never be written to a slot. Editor only, this scene only.
            if (!DMI.Xenoarch.Core.XenoarchRuntime.SuppressSaves && gameObject.scene.name == "VoxelPatch_TonysMoon")
            {
                DMI.Xenoarch.Core.XenoarchRuntime.SuppressSaves = true;
                Debug.Log("[VoxelPatch DigField] direct Play in the test moon scene: saves suppressed for this session, applying test mode.");
            }
#endif
            if (!DMI.Xenoarch.Core.XenoarchRuntime.SuppressSaves) { Debug.Log("[VoxelPatch DigField] test loadout skipped: saves are not suppressed (start from the TEST: MOON DIG menu button for a throw-away session)."); return; }
            Debug.Log("[VoxelPatch DigField] test scene mode: New Test All loadout applied (all tools, slots and stock), " + VoxelPatchTestLoadout.Apply(s));
        }

        bool _allowDigging = true;
        internal bool AllowDigging
        {
            get => _allowDigging;
            set
            {
                if (_allowDigging && !value && _fxBound) _fx.HideAll();
                _allowDigging = value;
            }
        }

        internal bool HasEditedGroundNear(Vector3 point, float margin)
        {
            var pit = AllowDigging ? SiteContaining(point, margin) : null;
            return pit != null && pit.state == SiteState.Live && pit.patch.AlteredColumnsVersion > 0;
        }

        internal void SuspendForExteriorView()
        {
            AllowDigging = false;
            CancelQueue("returned to the helm");
            Shader.SetGlobalVector(IdSlotOn, Vector4.zero);
        }

        void Update()
        {
            if (grantAllTools && !_granted) GrantTestLoadout();
            if (site == null || !site.Ready) return;
            if (!_init) Init();
            PushRimGlobals();   // two vectors per frame: lets the rim sliders and the gap tint toggle apply live in the inspector
            TickPitWarm();
            if (!AllowDigging) return;
            TickPending();
            UpdateBackdrops();
            if (_rig == null) _rig = site.Rig ?? PlayerRigLocator.Find();
            if (_rig != null && _cc == null) _cc = _rig.Root.GetComponent<CharacterController>();
            if (grantAllTools && _granted && _rig != null && _cc != null && _cc.enabled && site.GroundConfirmed) VoxelPatchTestShip.TrySpawn(site);   // test mode: landed ship + vendor by the ramp (once)
            if (_rig != null && _digTool == null) { _digTool = _rig.Root.GetComponent<DigTool>(); _probe = _rig.Root.GetComponent<DepthProbeTool>(); }
            TryEquipDefaultTool();   // test mode: hotbar slot 2 (Sonic Excavator) in hand at start, once
            var kb = Keyboard.current; var mouse = Mouse.current;
            NoteSlot2Press(kb);      // before the DigTool reads the key: slot 2 = the big Sonic Excavator (leaves Fine focus)
            ApplyStrataView();

            bool ui = UIState.BlocksGameplay;
            if (!ui && kb != null)
            {
                if (kb.leftBracketKey.wasPressedThisFrame) brushRadius = Mathf.Max(minBrush, brushRadius - 0.1f);
                if (kb.rightBracketKey.wasPressedThisFrame) brushRadius = Mathf.Min(maxBrush, brushRadius + 0.1f);
                if (kb.f10Key.wasPressedThisFrame) strataView = !strataView;
                if (kb.f1Key.wasPressedThisFrame) { VoxelPatchSeamMatch.Enabled = !VoxelPatchSeamMatch.Enabled; Say(VoxelPatchSeamMatch.Describe() + "   (F1)", 3f); }   // seam material match on / off (old look = off)
            }
            if (!ui && mouse != null)
            {
                float sc = mouse.scroll.ReadValue().y;
                bool ctrl = kb != null && (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed);   // Ctrl + wheel = tool strength (Shift is sprint only)
                if (ctrl)
                {
                    if (sc > 0.01f) brushStrengthPercent = VoxelPatchDigAim.StepStrengthPercent(brushStrengthPercent, 1);
                    else if (sc < -0.01f) brushStrengthPercent = VoxelPatchDigAim.StepStrengthPercent(brushStrengthPercent, -1);
                }
                else if (sc > 0.01f) brushRadius = Mathf.Min(maxBrush, brushRadius + 0.1f);
                else if (sc < -0.01f) brushRadius = Mathf.Max(minBrush, brushRadius - 0.1f);
            }
            // Phase 3: a held dig tool (read only) digs with its own profile (power, hardness rating, head limit); the free-dig brush is the fallback when no tool is held.
            _tool = ResolveTool();
            bool toolOut = _tool.kind != VoxelToolKind.FreeBrush;
            bool suppressed = ui || !_tool.Digs || !toolOut;   // 10 Dec 2026 (Anthony): no free dig / default brush; with no hotbar tool in hand nothing digs and no sphere shows
            if (toolEffects && !_fxBound && _digTool != null) _fxBound = _fx.Bind(_rig.Root);
            _fxBlock = toolEffects && useEnergyHeat ? _fx.Blocked(_tool) : null;
            _fxHeld = !suppressed && mouse != null && mouse.leftButton.isPressed;
            if (_fxBlock != null) _fx.NoteBlocked(_tool, _fxBlock, _fxHeld);
            _r = Mathf.Min(brushRadius, _tool.maxRadius);   // every tool, and the free dig (excavator feel), has a head limit
            AimUpdate(suppressed);
            WarmUpdate(suppressed);
            if (mouse != null) { var md = mouse.delta.ReadValue(); _mouseAccum += md; _hold.NoteMove(md.magnitude, 1f); }

            UpdateProtectZones();
            Strokes(mouse, suppressed || _fxBlock != null);
            for (int i = 0; i < _sites.Count; i++) _sites[i].patch.Tick();
            Advance();
            QueueUpdate(suppressed);
            UpdateMask();
            UpdateGroundProbe();
            SafetyNet();
            GroundGuard();
            UpdatePreview(suppressed, mouse);
            UpdateHud();
        }

        void LateUpdate()
        {
            if (!AllowDigging) return;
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
            ApplySlot2Press();       // after the DigTool handled the key
            SyncToolAfterKeys();     // the DigTool reads the slot keys after this component's Update: re-read the hand and stop the old tool's FX on holster / swap
            if (toolEffects && _fxBound && _rig != null && _rig.ViewCamera != null)
                _fx.Frame(_tool, _aimed, _aimed && _aim.distance <= reach, _fxHeld && _aimed && _fxBlock == null, _fxBlock != null, _aim.point, _aim.normal, _r, _rig.ViewCamera, Strength01);
            // Tool popup HARDNESS bar = the Ctrl+wheel amount on the test moon (11 Dec 2026, Anthony).
            DMI.Xenoarch.Excavation.SonicHud.Hardness01Override = Strength01;
            DMI.Xenoarch.Excavation.SonicHud.HardnessTextOverride = brushStrengthPercent + "%";
            VoxelPatchStrataTextures.EnsureBound();   // geology class texture arrays (globals for the pit shader)
            if (_atlasDirty) { _atlas.SetPixelData(_atlasBytes, 0); _atlas.Apply(false, false); _atlasDirty = false; }
        }

        // ------------------------------------------------------------------ aim + strokes

        void AimUpdate(bool suppressed)
        {
            _aimed = false; _aimSite = null;
            if (suppressed || _rig == null || _rig.ViewCamera == null) return;
            var cam = _rig.ViewCamera.transform;
            // While a dig press is held the ray may need to reach the bottom of the hole it is digging (up to about 1.4 r below the surface).
            float maxD = _press.active ? reach + 2.5f * _r : reach;
            int n = Physics.RaycastNonAlloc(new Ray(cam.position, cam.forward), _hits, maxD, ~0, QueryTriggerInteraction.Ignore);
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
                if (!_sites[i].committed) continue;   // a standby patch owns no ground until its first stroke commits it
                var l = _sites[i].root.InverseTransformPoint(world);
                if (l.x >= -margin && l.x <= SiteSize + margin && l.z >= -margin && l.z <= SiteSize + margin) return _sites[i];
            }
            return null;
        }

        void Strokes(Mouse mouse, bool suppressed)
        {
            bool dig = !suppressed && mouse != null && (mouse.leftButton.isPressed || mouse.leftButton.wasPressedThisFrame);   // a tap counts
            bool add = !suppressed && _tool.kind == VoxelToolKind.Excavator && mouse != null && (mouse.rightButton.isPressed || mouse.rightButton.wasPressedThisFrame);
            if (!dig && !add) { _cancelledThisPress = false; _hold.Release(); }
            if (!add) { _add.End(); _addSite = null; }
            if (!dig) { _press.End(); _pressSite = null; }
            if (dig == add) return;
            bool still = _hold.IsStill;
            if (still)
            {
                // Hold with the brush still: repeat at the steady hold rate, once the last stroke has been meshed, re-anchored on the surface under the aim.
                if (!_hold.Due(Time.unscaledTime)) return;
                var held = add && _addSite != null ? _addSite : _aimSite;
                if (held != null && held.state == SiteState.Live && !held.patch.Idle) return;
                if (add) { _add.End(); _addSite = null; } else { _press.End(); _pressSite = null; }
            }
            else if (Time.unscaledTime < _nextStroke) return;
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
                _hold.Note(Time.unscaledTime, holdRepeatsPerSecond);
                return;
            }
            if (!_aimed) return;
            _nextStroke = Time.unscaledTime + 1f / Mathf.Max(1f, strokesPerSecond);
            _hold.Note(Time.unscaledTime, holdRepeatsPerSecond);
            var target = add && _add.Active && _addSite != null ? _addSite : _aimSite;
            if (target == null) { QueueFirstStroke(add); return; }   // fresh ground: one stroke is queued for the new pit (tap or hold)
            if (target == _queuedSite) return;                       // a new pit's first stroke waits for its handoff (QueueUpdate)
            if (target.state == SiteState.Preparing) { Say($"Preparing pit #{target.id} (invisible): digging starts in a moment."); return; }
            if (target.state == SiteState.Removing) { Say($"Pit #{target.id} is being removed."); return; }
            ApplyStroke(target, add);
        }

        void ApplyStroke(DigSite target, bool add)
        {
            var p = target.root;
            bool ok;
            var n = _aim.normal;
            if (!add)
            {
                var camT = _rig != null && _rig.ViewCamera != null ? _rig.ViewCamera.transform : null;
                if (camT == null) return;
                if (_pressSite != target) { _press.End(); _pressSite = target; }
                _press.maxRepeats = VoxelPatchDigAim.MaxRepeatsFor(Strength01 * _tool.power);
                var ray = new Ray(camT.position, camT.forward);
                if (!_press.Resolve(ray, true, _aim.point, n, _r, reach + 2.5f * _r, out var at, out var an, out bool onPlane))
                {
                    VoxelPatchHandoffProbe.OnStrokeDetail($"site #{target.id} dig stroke skipped: {(_press.Saturated ? "the press already dug its sphere here (hold still = one sphere; click again to dig deeper)" : "the ray does not meet the press's surface")}");
                    return;
                }
                var cw = VoxelPatchDigAim.Centre(at, an, _r);
                float digK = VoxelPatchDigAim.DigIntensityFor(Strength01 * _tool.power);
                var e = new VoxelEdit { center = p.InverseTransformPoint(cw), radius = _r, intensity = digK, action = ActionType.Dig, brush = BrushType.Sphere };
                var g = target.patch.Guard(ref e);
                ok = digK > 0f && target.patch.Dig(p.InverseTransformPoint(cw), _r, digK, BrushType.Sphere, _tool.rating, _tool.hardMin, _tool.hardMax);
                if (ok && _tool.rating > 0f && _tool.rating < VoxelPatchGeology.HardnessOf(VoxelPatchGeology.Basalt)) HintHardRock(target);
                DigDiag(target, g, _r, e.radius, cw, ok);
                if (ok && toolEffects && _fxBound) _fx.OnStroke(_tool, target.patch, p, at, an, _r, strokesPerSecond, useEnergyHeat);
                float now = Time.unscaledTime, rate = _lastStrokeAt > 0f && now - _lastStrokeAt < 1f ? 1f / Mathf.Max(1e-3f, now - _lastStrokeAt) : 0f;
                _lastStrokeAt = now;
                float view = Vector3.Angle(-camT.forward, n);
                VoxelPatchHandoffProbe.OnStrokeDetail(
                    $"site #{target.id} dig stroke {_press.strokes}: aim {_aim.distance:0.00} m on {(target.patch.Owns(_aim.collider) ? "patch" : "moon/other")} " +
                    $"(normal vs view {view:0} deg), {(onPlane ? "on the press surface (ray hit inside its own hole)" : "at the ray hit")}, centre {(cw - _aim.point).magnitude:0.00} m from the hit, " +
                    $"r {_r:0.00} -> {(g == EditResult.Rejected ? "refused" : e.radius.ToString("0.00"))} m ({g}), amount {brushStrengthPercent} % (intensity {digK:0.00}, {_tool.label} rating {_tool.rating:0.#}), {rate:0.0} strokes/s");
            }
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
                return s.patch.AddAtSurface(s.root.InverseTransformPoint(hitWorld), s.root.InverseTransformDirection(_add.HitNormal), brushRadius, VoxelPatchDigAim.AddIntensityFor(Strength01));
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
            return _addSite.patch.Add(_addSite.root.InverseTransformPoint(_add.Tip), brushRadius, VoxelPatchDigAim.AddIntensityFor(Strength01));
        }

        static DigToolSpec _fineSpec; static bool _fineSpecLoaded;
        /// <summary>The Fine focus asset (DigTool_precision is disabled in game since it merged into the excavator's Fine focus; its numbers are still the Fine focus's rating and strength).</summary>
        static DigToolSpec FineSpec()
        {
            if (_fineSpecLoaded) return _fineSpec;
            _fineSpecLoaded = true; _fineSpec = DigTools.Precision;
            foreach (var d in Resources.LoadAll<DigToolDefinition>(DigTools.ResourceFolder)) if (d != null && d.spec.itemId == SonicTools.LegacyPrecisionId) _fineSpec = d.spec;
            return _fineSpec;
        }

        /// <summary>Read only: which tool the player holds, as a dig profile. Power from the DigTool_* removal (relative to the shovel), rating from maxHardness.</summary>
        VoxelToolProfile ResolveTool()
        {
            if (_probe != null && _probe.Equipped) return VoxelToolProfile.NoDig("LiDAR 6");
            if (SurfaceScannerTool.Active != null && SurfaceScannerTool.Active.Equipped) return VoxelToolProfile.NoDig("Handheld Surface tool");
            if (_digTool == null || _digTool.Equipped < 0) return VoxelToolProfile.Free(freeDigRating);
            var all = DigTools.All; int idx = _digTool.Equipped;
            if (idx >= all.Length) return VoxelToolProfile.NoDig("unknown tool");
            var spec = all[idx]; var kind = VoxelToolKind.Excavator;
            if (spec.itemId == SonicTools.BursterId) kind = VoxelToolKind.Burster;
            else if (spec.itemId == SonicTools.BrushId) kind = VoxelToolKind.Brush;
            else if (spec.itemId == SonicTools.LegacyPrecisionId) kind = VoxelToolKind.FineFocus;
            else if (spec.itemId == SonicTools.ExcavatorId && SonicTools.Focus == SonicFocus.Fine) kind = VoxelToolKind.FineFocus;
            // The main game's own dials and upgrades shape the stroke: Mk level (burster rating), Power (removal, rating), Focus (Wide/Mid/Tight/Fine). The old precision item keeps its asset numbers.
            spec = spec.itemId == SonicTools.LegacyPrecisionId ? FineSpec() : SonicTools.Effective(spec);
            var t = VoxelToolProfile.TuningFor(kind);   // per-tool retune table (power scale, head limit, hardness window)
            return new VoxelToolProfile
            {
                kind = kind, label = kind == VoxelToolKind.FineFocus ? "Excavator Fine Focus" : spec.name,
                power = VoxelToolProfile.PowerFor(spec.removal, DigTools.Shovel.removal) * t.powerScale, rating = spec.maxHardness, maxRadius = t.maxRadius * HeadScale(kind), hardMin = t.hardMin, hardMax = t.hardMax, rate = spec.rate
            };
        }

        // Slot 2 / 3 (10 Dec 2026, Anthony): slot 3 is the excavator in Fine focus (the hotbar's legacy precision item sets SonicTools.Focus = Fine), and the game's
        // slot 2 key never leaves Fine, so slot 2 kept digging as the small Fine Focus. Slot 2 now always means the big excavator.
        bool _slot2Pressed, _slot2WasOut, _slot2WasFine;
        static bool Slot2IsExcavator()
        {
            var bar = DMI.Xenoarch.Core.XenoarchRuntime.Session?.Hotbar;
            return bar != null && bar.At(1) == SonicTools.ExcavatorId;
        }
        int ExcavatorIndex()
        {
            var all = DigTools.All;
            for (int i = 0; i < all.Length; i++) if (all[i].itemId == SonicTools.ExcavatorId) return i;
            return -1;
        }
        bool ExcavatorOut() { int i = ExcavatorIndex(); return i >= 0 && _digTool != null && _digTool.Equipped == i; }
        void NoteSlot2Press(Keyboard kb)
        {
            _slot2Pressed = kb != null && !UIState.BlocksGameplay && kb.digit2Key.wasPressedThisFrame && _digTool != null && Slot2IsExcavator();
            if (!_slot2Pressed) return;
            _slot2WasOut = ExcavatorOut();
            _slot2WasFine = SonicTools.Focus == SonicFocus.Fine;
        }
        void ApplySlot2Press()
        {
            if (!_slot2Pressed) return;
            _slot2Pressed = false;
            if (SonicTools.Focus != SonicFocus.Fine) return;          // not in Fine: the game's own slot 2 behaviour (equip, or holster if it was out)
            SonicTools.SetFocus(SonicFocus.Wide);
            if (_slot2WasOut && _slot2WasFine && !ExcavatorOut())
            {
                // it was out in Fine: the game holstered it as "same tool again"; bring the big excavator out instead
                int i = ExcavatorIndex();
                if (i >= 0 && _digTool.Equipped < 0) _digTool.Equip(i);
            }
        }

        int _handSig = int.MinValue;
        /// <summary>Signature of what is in hand: dig tool index, excavator focus, depth probe, scanner.</summary>
        int HandSignature()
        {
            int e = _digTool != null ? _digTool.Equipped : -1;
            int f = e >= 0 ? (int)SonicTools.Focus : 0;
            int p = _probe != null && _probe.Equipped ? 1 : 0;
            int s = SurfaceScannerTool.Active != null && SurfaceScannerTool.Active.Equipped ? 1 : 0;
            return ((e + 2) * 16) + f * 4 + p * 2 + s;
        }
        /// <summary>Runs in LateUpdate, after the DigTool's Update read the hotbar keys. The game's DigTool has no equip / holster event, so the hand is
        /// compared once per frame here; when it changed (holster, swap, Fine toggle) the previous tool's beam, head ghost, fans and loop are stopped,
        /// and the dig profile is re-read so nothing of the old tool stays on screen.</summary>
        void SyncToolAfterKeys()
        {
            int sig = HandSignature();
            if (sig == _handSig) return;
            bool first = _handSig == int.MinValue;
            _handSig = sig;
            if (!first && toolEffects && _fxBound) _fx.HideAll();
            _tool = ResolveTool();
            bool toolOut = _tool.kind != VoxelToolKind.FreeBrush;
            if (!toolOut || !_tool.Digs) { _fxHeld = false; _press.End(); _pressSite = null; _aimed = false; }
        }

        bool _defaultEquipDone;
        /// <summary>Test mode only (10 Dec 2026, Anthony): once, when the player is ready, put hotbar slot 2 (the Sonic Excavator by default) in hand
        /// through the game's own DigTool.Equip, unless something is already in hand. Same key again still holsters, and then nothing digs.</summary>
        void TryEquipDefaultTool()
        {
            if (_defaultEquipDone || !grantAllTools || !_granted || _digTool == null || _rig == null || _cc == null || !_cc.enabled) return;
            var s = DMI.Xenoarch.Core.XenoarchRuntime.Session;
            if (s == null || s.Hotbar == null || !DMI.Xenoarch.Core.XenoarchRuntime.SuppressSaves) return;
            _defaultEquipDone = true;
            if (_digTool.Equipped >= 0 || (_probe != null && _probe.Equipped) || (SurfaceScannerTool.Active != null && SurfaceScannerTool.Active.Equipped)) return;
            if (Slot2IsExcavator() && SonicTools.Focus == SonicFocus.Fine) SonicTools.SetFocus(SonicFocus.Wide);   // slot 2 = the big excavator
            string id = s.Hotbar.At(1); if (string.IsNullOrEmpty(id)) id = SonicTools.ExcavatorId;
            var all = DigTools.All;
            for (int i = 0; i < all.Length; i++)
                if (all[i].itemId == id || (id == SonicTools.LegacyPrecisionId && all[i].itemId == SonicTools.ExcavatorId)) { _digTool.Equip(i); Debug.Log($"[VoxelPatch DigField] test mode: default tool in hand = {all[i].name} (hotbar slot 2)"); return; }
        }

        /// <summary>Head size per upgrade level, from the game's existing stats: excavator SizeMaxNow (Mk), brush SpreadMaxNow (Mk), relative to Mk I. Others do not grow.</summary>
        static float HeadScale(VoxelToolKind k) => k == VoxelToolKind.Excavator ? SonicTools.SizeMaxNow / SonicTools.SizeMax : k == VoxelToolKind.Brush ? SonicTools.SpreadMaxNow / SonicTools.SpreadMax : 1f;

        void Say(string m, float seconds = 3f) { _msg = m; _msgUntil = Time.unscaledTime + seconds; }

        // 14 Dec 2026 (shallow-dig report): basalt is hardness 3 and the Sonic Excavator / Fine Focus / Brush are rated below it, so a stroke removes only a sliver there
        // (VoxelPatchHardness.Resist). Say so once the dig reaches it, instead of leaving the hole looking stuck. Read-only: same geology column the LiDAR reads; no digging rule changes.
        readonly DMI.Xenoarch.Excavation.Lidar.LidarColumn _hardHintCol = new DMI.Xenoarch.Excavation.Lidar.LidarColumn();
        float _nextHardHint;
        // 14 Dec 2026 diagnostic (shallow dig near the landed ship): one Editor.log line per 0.75 s of digging saying what the stroke met - guard result, depth under the seeded surface,
        // height above the solid floor, distance to the patch edge and to the ship contact, what the aim ray hit, the ground class and basalt top. Read-only; changes nothing.
        float _nextDigDiag;
        void DigDiag(DigSite s, EditResult g, float requestedR, float guardedR, Vector3 centreWorld, bool ok)
        {
            if (Time.unscaledTime < _nextDigDiag || s == null || s.root == null) return;
            _nextDigDiag = Time.unscaledTime + 0.75f;
            var l = s.root.InverseTransformPoint(centreWorld);
            float seedY = float.NaN;
            if (s.seedHeights != null && s.seedRes > 1)
            {
                int ix = Mathf.Clamp(Mathf.RoundToInt(l.x / 0.25f), 0, s.seedRes - 1), iz = Mathf.Clamp(Mathf.RoundToInt(l.z / 0.25f), 0, s.seedRes - 1);
                seedY = s.seedHeights[iz * s.seedRes + ix];
            }
            float edge = Mathf.Min(Mathf.Min(l.x, SiteSize - l.x), Mathf.Min(l.z, SiteSize - l.z));
            string ship = DMI.Xenoarch.SpaceFlight.TonysMoonLandedFrame.IsAttached ? (centreWorld - DMI.Xenoarch.SpaceFlight.TonysMoonLandedFrame.ShipContactWorld).magnitude.ToString("0.0") + " m" : "n/a";
            string ground = "?", basalt = "none within 6 m";
            if (site != null && s.frame != null && VoxelPatchMoonLidarSubsurface.SampleSiteColumn(site, _aim.point, s.frame.transform.up, 6f, _hardHintCol))
            {
                if (_hardHintCol.count > 0) ground = _hardHintCol.bands[0].material.ToString();
                for (int i = 0; i < _hardHintCol.count; i++) if (_hardHintCol.bands[i].material == DMI.Xenoarch.Excavation.Lidar.LidarMaterial.Basalt) { basalt = _hardHintCol.bands[i].top.ToString("0.0") + " m below the current ground"; break; }
            }
            string hit = _aimed && _aim.collider != null ? _aim.collider.name + (s.patch.Owns(_aim.collider) ? " (this pit)" : " (NOT this pit)") + " at " + _aim.distance.ToString("0.0") + " m" : "nothing";
            Debug.Log($"[DigDiag] pit #{s.id} {_tool.label} rating {_tool.rating:0.#} window {_tool.hardMin:0.#}-{_tool.hardMax:0.#}: guard {g}, r {requestedR:0.00} -> {guardedR:0.00}, dug {(ok ? "yes" : "NO")}; stroke {(float.IsNaN(seedY) ? 0f : seedY - l.y):0.00} m under the seeded surface, " +
                      $"{l.y - solidFloorMeters:0.00} m above the solid floor, {edge:0.0} m from the patch edge, {ship} from the ship contact; aim hit {hit}; ground here {ground}, basalt top {basalt}");
        }

        void HintHardRock(DigSite s)
        {
            if (Time.unscaledTime < _nextHardHint || site == null || s == null || s.frame == null) return;
            _nextHardHint = Time.unscaledTime + 1f;
            if (!VoxelPatchMoonLidarSubsurface.SampleSiteColumn(site, _aim.point, s.frame.transform.up, 3f, _hardHintCol)) return;
            for (int i = 0; i < _hardHintCol.count; i++)
            {
                var band = _hardHintCol.bands[i];
                if (band.material != DMI.Xenoarch.Excavation.Lidar.LidarMaterial.Basalt || band.top > 0.4f) continue;
                Say($"Basalt (hardness 3) at this depth: the {_tool.label} only chips it. Equip the Sonic Burster [5] to break through.", 4f);
                _nextHardHint = Time.unscaledTime + 6f;
                return;
            }
        }

        // ------------------------------------------------------------------ sites

        float PlayerDistance(DigSite s)
        {
            if (_rig == null || _rig.Root == null) return 0f;
            return Vector3.Distance(_rig.Root.position, s.frame.transform.position);
        }

        int ActiveCount() { int n = 0; foreach (var s in _sites) if (s.state != SiteState.Removing && s.committed) n++; return n; }   // committed pits (a standby does not count)

        // First stroke at a new spot. With the LOD hold on, the spot first waits (invisible, moon intact) until the drawn moon over it has
        // settled at full detail (TickPending), then CreateSiteNow seeds the site from that mesh.
        /// <summary>Old click path (and the play harness): warm up here and commit as soon as the patch is built.</summary>
        bool TryCreateSite(Vector3 hit) => StartWarm(hit, false, true);

        /// <summary>Starts the one warm target at <paramref name="hit"/>: LOD hold, settle, then an invisible standby patch.</summary>
        bool StartWarm(Vector3 hit, bool quiet, bool autoCommit)
        {
            if (!holdLodAtPits || site.Landscape == null) { _settleNote = "LOD hold off"; int g0 = _warm.NextGen(); VoxelPatchHandoffProbe.OnClick(0, 0, quiet, g0); return CreateSiteNow(hit, g0, quiet, autoCommit); }
            if (_pending != null) { if (!quiet) Say("Settling the moon's ground detail at the new pit..."); return true; }
            float fromAnchor = Vector3.Distance(hit, site.AnchorWorld);
            if (fromAnchor > digCapMeters)
            {
                _refuseReason = "beyond the dig cap"; if (!quiet) Say($"Dig cap: no new pits more than {digCapMeters:0} m from the landing anchor (this spot is {fromAnchor:0} m out). Fixed gravity, the moon is not re-posed.", 4f);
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
            var pnd = new PendingSite { hit = hit, maxPossible = _lodHold.MaxDepth, gen = _warm.NextGen(), quiet = quiet, autoCommit = autoCommit };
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
            VoxelPatchHandoffProbe.OnClick(pnd.uncovered == 0 ? pnd.minDepth : -1, pnd.maxPossible, quiet, pnd.gen);   // handoff probe (measurement only)
            if (!quiet) Say("New pit: settling the moon's ground detail (invisible)...", 2f);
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
            _refuseReason = null;
            int before = _sites.Count;
            bool ok = CreateSiteNow(pnd.hit, pnd.gen, pnd.quiet, pnd.autoCommit);
            if (ok && _sites.Count > before)
            {
                var s = _sites[_sites.Count - 1];
                foreach (var t in pnd.observers) { t.SetParent(s.frame.transform, true); s.lodObservers.Add(t); }
            }
            else
            {
                foreach (var t in pnd.observers) if (t != null) Destroy(t.gameObject);
                if (_warm.QueueFor(pnd.gen)) CancelQueue("no pit can start here");
                string why = string.IsNullOrEmpty(_refuseReason) ? "unknown" : _refuseReason;
                VoxelPatchHandoffProbe.OnDrop(pnd.gen, -1, "site creation refused: " + why);
                if (pnd.quiet)
                {
                    _warm.Refuse(pnd.hit, SitesVersion());
                    Debug.Log($"[VoxelPatch DigField] hover warm-up refused here ({why}); not retried at this spot until the aim moves {warmRefuseBackoffMeters:0} m away or a pit is added, removed or committed.");
                }
            }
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

        // ------------------------------------------------------------------ aim warm-up, standby patch, queued first stroke (Anthony, 9 Dec 2026)

        bool StandbyCovers(DigSite s, Vector3 world)
        {
            var l = s.frame.transform.InverseTransformPoint(world);
            return Mathf.Abs(l.x) <= InnerHalf && Mathf.Abs(l.z) <= InnerHalf;
        }

        bool PendingCovers(Vector3 world)
        {
            if (_pending == null) return false;
            Vector3 up = site.Landscape != null ? (_pending.hit - site.Landscape.transform.position).normalized : Vector3.up;
            return Vector3.ProjectOnPlane(world - _pending.hit, up).magnitude <= InnerHalf - 1.5f;
        }

        bool FreeSlotAvailable()
        {
            for (int k = 0; k < MaxSlots; k++)
            {
                bool used = false;
                foreach (var x in _sites) if (x.slot == k) used = true;
                if (!used) return true;
            }
            return false;
        }

        /// <summary>One warm target at a time: a settling spot (<see cref="_pending"/>) or an uncommitted standby patch. A steady aim at fresh
        /// ground starts it, the grace period drops it when unused, a click elsewhere replaces it (<see cref="QueueFirstStroke"/>).</summary>
        void WarmUpdate(bool suppressed)
        {
            float now = Time.unscaledTime;
            _onWarm = false;
            bool aimedFresh = !suppressed && _aimed && _aimSite == null;
            Vector3 p = _aim.point;
            if (aimedFresh) _onWarm = (_standby != null && StandbyCovers(_standby, p)) || PendingCovers(p);
            bool haveWarm = _standby != null || _pending != null;
            bool auto = (_standby != null && _standby.autoCommit) || (_pending != null && _pending.autoCommit);
            if (haveWarm && !auto && !_warm.Q.active)
            {
                if (_warm.StepGrace(now, _onWarm, standbyGraceSeconds)) DropWarm($"unused for {standbyGraceSeconds:0.0} s (the aim left the spot)");
            }
            else _warm.ResetGrace();
            bool eligible = warmOnAim && aimedFresh && !_onWarm && site.Landscape != null && Vector3.Distance(p, site.AnchorWorld) <= digCapMeters
                            && !_warm.Blocked(p, SitesVersion(), warmRefuseBackoffMeters);
            bool steady = _warm.StepAim(now, eligible, p, warmSteadySeconds, warmDeadZoneMeters);
            if (steady && _pending == null && _standby == null && !_warm.Q.active && FreeSlotAvailable())
            {
                _warm.ConsumeSteady();
                StartWarm(p, quiet: true, autoCommit: false);
            }
        }

        /// <summary>A tap or hold on fresh ground queues ONE first stroke for the new pit there: the warm target under the aim, or a new one
        /// (a click takes priority over hover work). It is applied once the pit is committed, handed off, and the short delay has passed.</summary>
        void QueueFirstStroke(bool add)
        {
            if (_warm.Q.active || _cancelledThisPress) return;
            var p = _aim.point;
            int gen;
            if (_standby != null && StandbyCovers(_standby, p)) gen = _standby.gen;
            else if (_pending != null && PendingCovers(p)) gen = _pending.gen;
            else
            {
                DropWarm("a click on another spot");
                if (!StartWarm(p, quiet: false, autoCommit: false)) return;
                if (_pending != null) gen = _pending.gen;
                else if (_standby != null) gen = _standby.gen;
                else return;
            }
            _warm.Queue(gen, add, p, Time.unscaledTime);
            _cutSeenAt = -1f;
            VoxelPatchHandoffProbe.OnQueued(gen, add);
        }

        /// <summary>Drives the queued first stroke: commit the ready standby, wait for the handoff (patch colliders on, moon cut confirmed), wait
        /// <see cref="firstStrokeDelaySeconds"/>, then apply the stroke once. Cancelled on aiming away, losing the aim or stowing the tool.</summary>
        void QueueUpdate(bool suppressed)
        {
            if (!_warm.Q.active) { _queuedSite = null; return; }
            float now = Time.unscaledTime;
            if (_warm.ShouldCancel(suppressed, _aimed, _aim.point, queueCancelMeters))
            {
                CancelQueue(suppressed ? "tool put away (or a menu opened)" : !_aimed ? "nothing in reach under the aim" : "aimed away from the spot");
                return;
            }
            DigSite t = null;
            foreach (var s in _sites) if (s.gen == _warm.Q.gen && s.state != SiteState.Removing) { t = s; break; }
            if (t == null)
            {
                if (_pending == null || _pending.gen != _warm.Q.gen) CancelQueue("its new pit is gone");
                return;   // still settling
            }
            _queuedSite = t;
            if (!t.committed)
            {
                if (t.state == SiteState.Standby && !Commit(t)) CancelQueue("the new pit could not be committed");
                return;
            }
            if (t.state != SiteState.Live) return;   // re-matched ground still building
            if (_cutSeenAt < 0f)
            {
                bool cut = t.coneAdded && MoonCutApplied(t);
                bool late = t.coneAdded && now - t.liveAt > cutConfirmMaxWaitSeconds;   // never before the verified cut request
                if (!cut && !late) return;
                _cutSeenAt = now;
                if (!cut) Debug.LogWarning($"[VoxelPatch DigField] pit #{t.id}: moon cut not confirmed {cutConfirmMaxWaitSeconds:0.0} s after the handoff; the first stroke goes ahead.");
            }
            if (!VoxelPatchAimWarmup.FirstStrokeDue(now, _cutSeenAt, firstStrokeDelaySeconds)) return;
            bool add = _warm.Q.add;
            _warm.ClearQueue(); _queuedSite = null; _cutSeenAt = -1f;
            if (_aimed) ApplyStroke(t, add);
            _nextStroke = now + 1f / Mathf.Max(1f, strokesPerSecond);   // a hold carries on at the normal cadence
        }

        void CancelQueue(string reason)
        {
            if (!_warm.Q.active) return;
            int g = _warm.Q.gen;
            _warm.ClearQueue(); _queuedSite = null; _cutSeenAt = -1f;
            var m = Mouse.current;
            if (m != null && (m.leftButton.isPressed || m.rightButton.isPressed)) _cancelledThisPress = true;   // a held button needs a new press
            VoxelPatchHandoffProbe.OnQueueCancel(g, reason);
        }

        void DropWarm(string reason)
        {
            if (_pending != null)
            {
                int g = _pending.gen;
                foreach (var t in _pending.observers) if (t != null) Destroy(t.gameObject);
                _pending = null;
                if (_warm.QueueFor(g)) CancelQueue("its spot was dropped");
                VoxelPatchHandoffProbe.OnDrop(g, -1, reason);
            }
            if (_standby != null) DropStandby(_standby, reason);
            _warm.ResetGrace();
        }

        void DropStandby(DigSite s, string reason)
        {
            if (_warm.QueueFor(s.gen)) CancelQueue("its standby was dropped");
            if (_standby == s) _standby = null;
            _sites.Remove(s);
            ClearSlot(s.slot);
            int id = s.id, gen = s.gen;
            Dispose(s);   // releases the observers and frees the patch (it never had collision, a cutout or a mask)
            VoxelPatchHandoffProbe.OnDrop(gen, id, reason);
            Debug.Log($"[VoxelPatch DigField] standby pit #{id} dropped: {reason}");
        }

        /// <summary>The first stroke commits a ready standby. Order (fall-through fix, 9 Dec 2026): check the two collision surfaces under the
        /// capsule; if they disagree, re-match the ground under the player on the height grid and re-check BEFORE anything changes. If the
        /// player's ground is still off by more than <see cref="largeMismatchRefuseMeters"/> (outside the pit's height range: steep slope,
        /// crater wall) the commit is refused and the moon stays as it is. Only then evict, commit, and rebuild hidden (the moon keeps its
        /// ground through the rebuild; it is only cut once the new colliders are verified under the player, see <see cref="TryCut"/>).</summary>
        bool Commit(DigSite s)
        {
            if (s.committed) return true;
            if (s.state != SiteState.Standby || !s.patch.Idle) return false;
            float worst = UnderCapsuleMismatch(s, out bool near);
            bool rematch = near && matchMoonColliderNearPlayer && Mathf.Abs(worst) > heightMatchToleranceMeters && !s.rematched && s.seedHeights != null;
            float[] h2 = null; int n = 0; float maxChange = 0f, residual = worst;
            if (rematch)
            {
                h2 = (float[])s.seedHeights.Clone();
                n = MatchMoonColliderNearPlayer(s, h2, s.seedRes, 0.25f, s.seedLo, s.seedHi, out maxChange);
                s.patch.SetHeightGrid(h2, s.seedRes, s.seedRes, 0.25f);   // idle: changes only the ground model (GroundHeightAt) and the next build
                residual = UnderCapsuleMismatch(s, out _);
            }
            if (near && Mathf.Abs(residual) > largeMismatchRefuseMeters)
            {
                if (rematch) s.patch.SetHeightGrid(s.seedHeights, s.seedRes, s.seedRes, 0.25f);   // back to what the standby was built from
                VoxelPatchHandoffProbe.OnNote(s.id, $"COMMIT REFUSED: under the capsule moon-patch {worst:+0.000;-0.000} m, {residual:+0.000;-0.000} m after re-matching " +
                                                    $"(limit {largeMismatchRefuseMeters:0.00} m): the player's ground is outside the pit's height range; the moon is left intact");
                Debug.LogWarning($"[VoxelPatch DigField] pit #{s.id}: commit refused, the ground under the player is {residual * 100f:+0;-0} cm off the pit's range " +
                                 $"(before re-match {worst * 100f:+0;-0} cm). The moon keeps its ground.");
                Say("The ground where you stand is outside this pit's range (steep slope or crater wall): step toward the spot and dig again.", 3f);
                return false;
            }
            if (ActiveCount() >= maxSites)
            {
                DigSite evict = null; float far = -1f;
                foreach (var x in _sites) if (x.state != SiteState.Removing && x.committed) { float d = PlayerDistance(x); if (d > far) { far = d; evict = x; } }
                if (evict == null || far < SiteSize * 1.5f)
                {
                    if (rematch) s.patch.SetHeightGrid(s.seedHeights, s.seedRes, s.seedRes, 0.25f);
                    Say($"Already {maxSites} pits close to you: dig inside one of them, or walk away from the others first.");
                    return false;
                }
                BeginRemove(evict);
            }
            s.committed = true;
            if (_standby == s) _standby = null;
            _warm.ResetGrace();
            VoxelPatchHandoffProbe.OnCommit(s.id, worst, near, rematch);
            if (!rematch) { Activate(s); return true; }
            s.rematched = true;
            s.seedHeights = h2;
            s.genMark = s.patch.BatchesCompleted;
            s.patch.BeginGenerate();
            s.state = SiteState.Preparing;   // committed: Advance hands it off when the rebuild is done; the moon is untouched until TryCut verifies
            Debug.Log($"[VoxelPatch DigField] pit #{s.id}: ground under the player was {worst * 100f:+0.0;-0.0} cm off the moon collider (moon - patch); " +
                      $"re-matched {n} grid points (max change {maxChange * 100f:0.0} cm, {residual * 100f:+0.0;-0.0} cm left), rebuilding before the handoff.");
            return true;
        }

        /// <summary>Moon cut gate (fall-through fix): the cutout is only requested once the pit's own colliders are verified under the
        /// player's footprint and the pit centre. One forced collider re-sync is tried; if it still fails the pit is cancelled and the moon
        /// keeps its ground. Returns true if the pit was cancelled (the caller disposes it).</summary>
        bool TryCut(DigSite s)
        {
            float since = Time.unscaledTime - s.liveAt;
            bool ok = VerifyGround(s, out string why);
            var step = VoxelPatchAimWarmup.CutDecision(ok, since, s.verifyRetried, 0.05f, cutVerifyAbortSeconds);
            switch (step)
            {
                case VoxelPatchAimWarmup.CutStep.Cut:
                    if (s.verifyRetried) Debug.Log($"[VoxelPatch DigField] pit #{s.id}: ground verified after the collider re-sync ({since * 1000f:0} ms after the handoff); cutting the moon.");
                    AddCone(s);
                    return false;
                case VoxelPatchAimWarmup.CutStep.Retry:
                {
                    s.verifyRetried = true;
                    int on = s.patch.RefreshColliders(true);
                    Physics.SyncTransforms();
                    VoxelPatchHandoffProbe.OnNote(s.id, $"GROUND CHECK FAILED ({why}); re-synced the patch colliders ({on} on), the moon keeps its ground");
                    Debug.LogWarning($"[VoxelPatch DigField] pit #{s.id}: ground check before the moon cut failed ({why}); re-synced {on} chunk colliders, moon cut held.");
                    return false;
                }
                case VoxelPatchAimWarmup.CutStep.Abort:
                    VoxelPatchHandoffProbe.OnNote(s.id, $"GROUND CHECK FAILED for {since:0.00} s ({why}): pit cancelled, the moon was never cut");
                    Debug.LogError($"[VoxelPatch DigField] pit #{s.id}: its colliders could not be verified under the player for {since:0.00} s ({why}); " +
                                   $"pit cancelled, the moon was never cut. {PatchState(s)}");
                    if (_warm.QueueFor(s.gen)) CancelQueue("its new pit failed the ground check");
                    if (_addSite == s) { _add.End(); _addSite = null; }
                    ClearSlot(s.slot);
                    Say("This spot couldn't be calibrated safely, so no pit was made. Dig again to retry.", 3f);
                    return true;
                default:
                    return false;
            }
        }

        string PatchState(DigSite s) =>
            $"state {s.state}, committed {s.committed}, re-matched {s.rematched}, cut {(s.coneAdded ? "on" : "off")}, colliders suspended {s.patch.CollidersSuspended}, " +
            $"{s.patch.EnabledColliderCount} enabled, {s.patch.EmptyColliderMeshes} empty, {s.patch.StaleColliderMeshes} stale, batches {s.patch.BatchesCompleted}";

        /// <summary>The pit's colliders are on, none is empty or stale, and they are under the pit centre and (if he stands on the patch)
        /// under the feet and 4 points on the capsule radius.</summary>
        bool VerifyGround(DigSite s, out string why)
        {
            why = null;
            var p = s.patch;
            if (p.CollidersSuspended) { why = "colliders still suspended"; return false; }
            if (p.EnabledColliderCount == 0) { why = "no chunk collider enabled"; return false; }
            int empty = p.EmptyColliderMeshes, stale = p.StaleColliderMeshes;
            if (empty > 0 || stale > 0) { why = $"{empty} enabled colliders with an empty mesh, {stale} on a stale mesh"; return false; }
            var root = s.root; var up = root.up;
            if (!p.Raycast(new Ray(root.TransformPoint(new Vector3(SiteSize * 0.5f, s.height + 4f, SiteSize * 0.5f)), -up), s.height + 8f, out _))
            { why = "no patch ground under the pit centre"; return false; }
            if (_cc == null || !_cc.enabled) return true;
            var feet = Feet(); var fl = root.InverseTransformPoint(feet);
            if (fl.x < -0.5f || fl.z < -0.5f || fl.x > SiteSize + 0.5f || fl.z > SiteSize + 0.5f) return true;
            Vector3 fwd = Vector3.ProjectOnPlane(_cc.transform.forward, up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = root.forward;
            fwd.Normalize();
            Vector3 right = Vector3.Cross(up, fwd);
            float rad = _cc.radius * Mathf.Max(Mathf.Abs(_cc.transform.lossyScale.x), Mathf.Abs(_cc.transform.lossyScale.z));
            for (int k = 0; k < 5; k++)
            {
                Vector3 pt = k == 0 ? feet : k == 1 ? feet + right * rad : k == 2 ? feet - right * rad : k == 3 ? feet + fwd * rad : feet - fwd * rad;
                var pl = root.InverseTransformPoint(pt);
                pl.x = Mathf.Clamp(pl.x, 0.01f, SiteSize - 0.01f); pl.z = Mathf.Clamp(pl.z, 0.01f, SiteSize - 0.01f);
                if (!p.Raycast(new Ray(root.TransformPoint(new Vector3(pl.x, s.height + 4f, pl.z)), -up), s.height + 8f, out _))
                { why = $"no patch ground under the player (point {k})"; return false; }
            }
            return true;
        }

        /// <summary>Last-resort net (fall-through fix): the player is falling inside a live pit's square with no ground within 2 m and no patch
        /// collider anywhere below him (a healthy pit always has its solid floor below). Logged loudly with the full state, and the pit is
        /// removed so the moon's own collision comes back under him. A fall into a dug shaft never triggers it (the pit floor is below).</summary>
        bool FallRescue(DigSite s, Vector3 l)
        {
            if (!fallRescue || !s.coneAdded || _cc == null || _cc.isGrounded) return false;
            if (_fpc == null) _fpc = _rig.Root.GetComponent<FirstPersonController>();
            if (_fpc == null || _fpc.VerticalVelocity > -fallSpeedMetersPerSecond) return false;
            var up = s.root.up; var feet = Feet();
            if (Physics.Raycast(feet + up * 0.05f, -up, 2.05f, ~0, QueryTriggerInteraction.Ignore)) return false;
            if (s.patch.Raycast(new Ray(feet + up * 0.5f, -up), s.height + 6f, out _)) return false;
            FallRescues++;
            string state = $"pit #{s.id} {PatchState(s)}; player patch-local ({l.x:0.00}, {l.y:0.00}, {l.z:0.00}), vertical speed {_fpc.VerticalVelocity:0.00} m/s, " +
                           $"moon ground below {(site.LocalCollider != null && site.LocalCollider.Ready && site.LocalCollider.RaycastPatches(new Ray(feet + up * 0.5f, -up), 40f, out _) ? "yes" : "no")}";
            VoxelPatchHandoffProbe.OnNote(s.id, "FALL-THROUGH RESCUE: " + state);
            Debug.LogError("[VoxelPatch DigField] FALL-THROUGH RESCUE #" + FallRescues + ": falling with no ground under him inside a live pit; removing the pit so the moon's ground returns. " + state);
            BeginRemove(s);
            Say("Ground lost under you: that pit was removed and the moon's ground restored.", 4f);
            return true;
        }

        /// <summary>Changes when a pit is added, removed or committed (the refused-warm-up backoff waits for this or for the aim to move).</summary>
        /// <summary>LiDAR 6 (11 Dec 2026): changes whenever a pit is added/removed or any pit's ground is dug or added to.</summary>
        public int LidarVersion { get { int v = SitesVersion(); for (int i = 0; i < _sites.Count; i++) if (_sites[i].patch != null) v += _sites[i].patch.AlteredColumnsVersion * 7; return v; } }
        int SitesVersion() => _nextId * 1000 + _sites.Count * 10 + ActiveCount();
        void Activate(DigSite s)
        {
            s.patch.CollidersSuspended = false;   // every chunk collider on in this call (meshes were cooked by the build)
            s.state = SiteState.Live;
            s.liveFrame = Time.frameCount;
            s.liveAt = Time.unscaledTime;
            Physics.SyncTransforms();
            VoxelPatchHandoffProbe.OnPatchLive(s.id);
            if (!_warm.QueueFor(s.gen)) Say($"Pit #{s.id} ready: dig.", 1.5f);
        }

        /// <summary>The moon's rolling collision has no ground left under the pit centre (its cutout has been applied).</summary>
        bool MoonCutApplied(DigSite s)
        {
            var local = site.LocalCollider;
            if (local == null || !local.Ready) return true;
            var ft = s.frame.transform; var up = ft.up;
            return !local.RaycastPatches(new Ray(ft.position + up * 30f, -up), 60f, out _);
        }

        Vector3 Feet()
        {
            float sc = Mathf.Abs(_cc.transform.lossyScale.y);
            return _cc.transform.TransformPoint(_cc.center) - Vector3.up * (_cc.height * 0.5f * sc);
        }

        /// <summary>Signed worst difference (m), moon collider minus patch ground, along the pit's up at the feet and 4 points on the capsule
        /// radius. <paramref name="near"/> = the player stands on the patch footprint.</summary>
        float UnderCapsuleMismatch(DigSite s, out bool near)
        {
            near = false;
            var local = site.LocalCollider;
            if (_cc == null || !_cc.enabled || local == null || !local.Ready || s.patch == null) return 0f;
            var root = s.root; var feet = Feet(); var fl = root.InverseTransformPoint(feet);
            if (fl.x < -0.5f || fl.z < -0.5f || fl.x > SiteSize + 0.5f || fl.z > SiteSize + 0.5f) return 0f;
            near = true;
            var up = root.up;
            Vector3 fwd = Vector3.ProjectOnPlane(_cc.transform.forward, up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = root.forward;
            fwd.Normalize();
            Vector3 right = Vector3.Cross(up, fwd);
            float rad = _cc.radius * Mathf.Max(Mathf.Abs(_cc.transform.lossyScale.x), Mathf.Abs(_cc.transform.lossyScale.z));
            float worst = 0f;
            for (int k = 0; k < 5; k++)
            {
                Vector3 pt = k == 0 ? feet : k == 1 ? feet + right * rad : k == 2 ? feet - right * rad : k == 3 ? feet + fwd * rad : feet - fwd * rad;
                if (!local.RaycastPatches(new Ray(pt + up * 3f, -up), 8f, out var hit)) continue;
                var pl = root.InverseTransformPoint(pt);
                float d = root.InverseTransformPoint(hit.point).y - s.patch.GroundHeightAt(pl.x, pl.z);
                if (Mathf.Abs(d) > Mathf.Abs(worst)) worst = d;
            }
            return worst;
        }

        /// <summary>Hop fix: the patch ground is seeded from the DRAWN moon (so pit edges match what you see) but the player stands on the moon's
        /// walking collider, built from the height function; the two differ by a few cm to decimetres. Around the feet (full inside
        /// <see cref="heightMatchInnerMeters"/>, blended out by <see cref="heightMatchOuterMeters"/>) the seed takes the collider's height, so at the
        /// handoff the new ground is exactly where he already stands. Returns the grid points changed.</summary>
        int MatchMoonColliderNearPlayer(DigSite s, float[] h, int res, float sp, float lo, float hi, out float maxDelta)
        {
            maxDelta = 0f;
            var local = site.LocalCollider;
            if (!matchMoonColliderNearPlayer || h == null || _cc == null || !_cc.enabled || local == null || !local.Ready) return 0;
            var root = s.root;
            var fl = root.InverseTransformPoint(Feet());
            float rin = heightMatchInnerMeters, rout = Mathf.Max(rin + 0.25f, heightMatchOuterMeters);
            if (fl.x < -rout || fl.z < -rout || fl.x > SiteSize + rout || fl.z > SiteSize + rout) return 0;
            int x0 = Mathf.Max(0, Mathf.FloorToInt((fl.x - rout) / sp)), x1 = Mathf.Min(res - 1, Mathf.CeilToInt((fl.x + rout) / sp));
            int z0 = Mathf.Max(0, Mathf.FloorToInt((fl.z - rout) / sp)), z1 = Mathf.Min(res - 1, Mathf.CeilToInt((fl.z + rout) / sp));
            var up = root.up;
            int n = 0;
            for (int iz = z0; iz <= z1; iz++)
            for (int ix = x0; ix <= x1; ix++)
            {
                float x = ix * sp, z = iz * sp;
                float d = Mathf.Sqrt((x - fl.x) * (x - fl.x) + (z - fl.z) * (z - fl.z));
                if (d > rout) continue;
                var o = root.TransformPoint(new Vector3(x, s.height + 4f, z));
                if (!local.RaycastPatches(new Ray(o, -up), s.height + 12f, out var hit)) continue;
                float y = Mathf.Clamp(root.InverseTransformPoint(hit.point).y, lo, hi);
                float w = d <= rin ? 1f : 1f - Mathf.SmoothStep(0f, 1f, (d - rin) / (rout - rin));
                int i = iz * res + ix;
                float nv = Mathf.Lerp(h[i], y, w);
                maxDelta = Mathf.Max(maxDelta, Mathf.Abs(nv - h[i]));
                h[i] = nv;
                n++;
            }
            return n;
        }

        bool CapsuleHitsPatch(DigSite s, Vector3 a, Vector3 b, float r)
        {
            int n = Physics.OverlapCapsuleNonAlloc(a, b, r, _overlap, ~0, QueryTriggerInteraction.Ignore);
            for (int k = 0; k < n; k++) if (s.patch.Owns(_overlap[k])) return true;
            return false;
        }

        /// <summary>Smallest lift (m) along <paramref name="up"/> that clears the capsule of the patch colliders (doubling, then 8 halvings: under
        /// 1 cm off for lifts up to 1.6 m); 0 if it is already clear; 3 m ceiling as before.</summary>
        float MinimumLift(DigSite s, Vector3 a, Vector3 b, float r, Vector3 up)
        {
            if (!CapsuleHitsPatch(s, a, b, r)) return 0f;
            float lo = 0f, hi = 0.05f;
            while (CapsuleHitsPatch(s, a + up * hi, b + up * hi, r)) { lo = hi; hi *= 2f; if (hi > 3f) return 3f; }
            for (int i = 0; i < 8; i++)
            {
                float mid = (lo + hi) * 0.5f;
                if (CapsuleHitsPatch(s, a + up * mid, b + up * mid, r)) lo = mid; else hi = mid;
            }
            return hi;
        }

        /// <summary>"Tool calibrating..." at a new spot only: while it warms up and you aim at it, and while a click waits for its first stroke.
        /// Hidden once a standby is ready with no click, and never for a live pit.</summary>
        void UpdateHud()
        {
            bool building = _pending != null || (_standby != null && _standby.state == SiteState.Preparing);
            bool show = calibratingPopup && (_warm.Q.active || (_onWarm && building));
            if (!show && _hud == null) return;
            if (_hud == null) _hud = VoxelPatchCalibratingHud.Create(transform);
            _hud.SetVisible(show);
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
        bool[] _passSkip;
        int _nextPitPass;
        float _compilerIdleSince = -1f;
        public int PitPassesSkipped { get; private set; }
        bool PassesCompiled(Material m, bool busy, float now)
        {
#if UNITY_EDITOR
            if (_passSkip == null || _passSkip.Length != m.passCount)
            {
                _passSkip = new bool[m.passCount];
                _nextPitPass = 0;
            }
            while (_nextPitPass < m.passCount)
            {
                int pass = _nextPitPass++;
                if (UnityEditor.ShaderUtil.IsPassCompiled(m, pass)) continue;
                UnityEditor.ShaderUtil.CompilePass(m, pass, false);
                return false;
            }
            bool all = true;
            for (int i = 0; i < m.passCount; i++)
            {
                if (_passSkip[i] || UnityEditor.ShaderUtil.IsPassCompiled(m, i)) continue;
                all = false;
            }
            if (all || busy) { _compilerIdleSince = -1f; return all; }
            if (_compilerIdleSince < 0f) _compilerIdleSince = now;
            if (now - _compilerIdleSince < 2f) return false;
            for (int i = 0; i < m.passCount; i++)
                if (!_passSkip[i] && !UnityEditor.ShaderUtil.IsPassCompiled(m, i)) { _passSkip[i] = true; PitPassesSkipped++; }
#endif
            return true;
        }

        // Strata debug view (Phase 2; folded into the pit shader 10 Dec 2026): F10 shows the flat geology debug colours on the pit ground.
        void ApplyStrataView()
        {
            if (strataView == _strataApplied) return;
            // Strata textures (10 Dec 2026): the pit shader itself paints the F10 debug colours (global _VX_StrataParams.y), no material swap.
            VoxelPatchStrataTextures.SetDebugView(strataView);
            _strataApplied = strataView;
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

        bool CreateSiteNow(Vector3 hit, int gen, bool quiet, bool autoCommit)
        {
            float fromAnchor = Vector3.Distance(hit, site.AnchorWorld);
            if (fromAnchor > digCapMeters)
            {
                _refuseReason = "beyond the dig cap"; if (!quiet) Say($"Dig cap: no new pits more than {digCapMeters:0} m from the landing anchor (this spot is {fromAnchor:0} m out). Fixed gravity, the moon is not re-posed.", 4f);
                return false;
            }
            int free = -1;
            for (int s = 0; s < MaxSlots && free < 0; s++)
            {
                bool used = false;
                foreach (var x in _sites) if (x.slot == s) used = true;
                if (!used) free = s;
            }
            if (free < 0) { _refuseReason = "no free pit slot (one is still being removed)"; if (!quiet) Say("Still removing an old pit: try again in a second."); return false; }

            // Place the new site's square clear of every existing one (same orientation convention, so the test is per axis). Pits being
            // removed are ignored. Evicting the farthest pit (limit maxSites) now happens when the new pit is committed (Commit), not here.
            Vector3 centre = hit;
            if (_sites.Count > 0)
            {
                var offs = new Vector2[_sites.Count];
                DigSite refSite = null;
                for (int i = 0; i < _sites.Count; i++)
                {
                    if (_sites[i].state == SiteState.Removing) { offs[i] = new Vector2(1e6f, 1e6f); continue; }
                    if (refSite == null) refSite = _sites[i];
                    var l = _sites[i].frame.transform.InverseTransformPoint(centre);
                    offs[i] = new Vector2(l.x, l.z);
                }
                if (!VoxelPatchDigLayout.ResolveCentre(offs, offs.Length, SiteSize, 0.5f, InnerHalf - 1.5f, out var shift))
                {
                    _refuseReason = "too close to an existing pit's edge";
                    if (!quiet) Say("Too close to an existing pit's edge: dig inside that pit, or step about 10 m further away to start a new one.");
                    return false;
                }
                if (shift != Vector2.zero && refSite != null) centre += refSite.frame.transform.TransformDirection(new Vector3(shift.x, 0f, shift.y));
            }
            var sw = Stopwatch.StartNew();
            var lt = site.Landscape.transform;
            float scale = site.MoonScale;
            Vector3 moonC = lt.position;
            Vector3 up = (centre - moonC).normalized;
            Vector3 fwd = Vector3.ProjectOnPlane(site.transform.forward, up);
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.ProjectOnPlane(site.transform.right, up);
            var rot = Quaternion.LookRotation(fwd.normalized, up);
            Vector3 basePoint = moonC + up * (float)(site.Landscape.Radius * scale);

            var s2 = new DigSite { id = _nextId++, slot = free, state = SiteState.Preparing, gen = gen, autoCommit = autoCommit };
            s2.frame = new GameObject($"VoxelPatch Dig Site #{s2.id} (runtime)") { hideFlags = HideFlags.DontSave };
            s2.frame.AddComponent<PlanetaryExcavationTransient>();
            s2.frame.transform.SetParent(transform, false);
            s2.frame.transform.SetPositionAndRotation(basePoint, rot);

            // Moon heights over the footprint, from the authoritative height function (radial through each grid point).
            const float sp = 0.25f;
            int res = Cells + 1;
            var h = SampleHeights(s2.frame.transform, res, sp, lt, scale);
            if (h == null) { _refuseReason = "height sampling failed"; Destroy(s2.frame); if (!quiet) Say("Height sampling failed: no pit here."); return false; }
            s2.sampleMs = sw.Elapsed.TotalMilliseconds;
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
            // 14 Dec 2026 (pit edge flaps): the patch is 16 m tall, so ground with more than ~12.5 m of relief across the 40 m site was clamped flat at the top and
            // bottom of the volume (log: relief 31.62 m, 13724 samples clamped) and the clamped voxel ground stood out as flat pale flaps around the pit.
            // Grow this site's patch vertically (8 m steps) and sink its bottom so the whole relief fits with the same margins. Unchanged when nothing would clamp.
            float siteH = SiteHeight, above = surfaceAboveBottomMeters;
            {
                float loN = solidFloorMeters + 1f;
                float top = (mx - mn) * 0.5f + above, bot = above - (mx - mn) * 0.5f;
                if (top > SiteHeight - 1f || bot < loN)
                {
                    above = Mathf.Max(above, (mx - mn) * 0.5f + surfaceAboveBottomMeters);   // lowest ground keeps the flat-site dig depth (surfaceAboveBottom - solid floor)
                    siteH = Mathf.Max(SiteHeight, Mathf.Ceil(((mx - mn) * 0.5f + above + 1.5f) / 8f) * 8f);
                }
            }
            s2.height = siteH;
            float bottom = (mn + mx) * 0.5f - above;
            float lo = solidFloorMeters + 1f, hi = siteH - 1f;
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
            int matched = MatchMoonColliderNearPlayer(s2, h, res, sp, lo, hi, out float matchMax);
            if (matched > 0) s2.seedNote += $"; {matched} grid points within {heightMatchOuterMeters:0.0} m of the player matched to the moon collider (max change {matchMax * 100f:0.0} cm)";
            var cfg = new VoxelPatchConfig
            {
                voxelSize = sp, sizeMeters = new Vector3(SiteSize, siteH, SiteSize), chunkCells = 32,
                meshBuffers = meshBuffersPerSite, maxChunksPerBatch = 8, baseHeight = above,
                solidFloorMeters = solidFloorMeters, edgeWallMeters = RingMeters
            };
            cfg.geology = geology;
            // Planet-space origin of the patch (moon-local metres, double): world offset from the moon centre, un-rotated by the moon.
            { var o = Quaternion.Inverse(lt.rotation) * (rootGo.transform.position - moonC); cfg.planetOrigin = new Unity.Mathematics.double3(o.x, o.y, o.z); }
            var mat = site.GroundMaterialInstance != null ? site.GroundMaterialInstance : site.groundMaterial;
            s2.patch = new VoxelPatch(cfg, s2.root, mat, withRenderers: true, objectFlags: HideFlags.DontSave);
            _strataApplied = false;   // re-apply the strata view to the new pit
            s2.patch.RenderOnlyEditedChunks = true;   // before anything can render: preparation stays invisible
            s2.patch.ReleaseBackMeshes = true;
            s2.patch.EnableAlteredColumnTracking();
            s2.patch.CollidersSuspended = true;   // standby: built, but no collision until the first stroke commits it
            s2.patch.SetHeightGrid(h, res, res, sp);
            s2.seedHeights = h; s2.seedRes = res; s2.seedLo = lo; s2.seedHi = hi;
            s2.patch.BeginGenerate();
            s2.frameLocalPos = lt.InverseTransformPoint(basePoint);
            s2.frameLocalRot = Quaternion.Inverse(lt.rotation) * rot;
            s2.prepareMs = sw.Elapsed.TotalMilliseconds;
            s2.buildMs = s2.prepareMs - s2.sampleMs;
            _sites.Add(s2);
            _standby = s2;
            VoxelPatchHandoffProbe.OnSiteCreated(this, s2.id, s2.gen, s2.prepareMs, s2.sampleMs, s2.frame.transform, s2.patch);
            ClearSlot(s2.slot);
            SitesCreated++;
            if (!quiet) Say($"New pit #{s2.id} {fromAnchor:0} m from the anchor: calibrating (invisible)...", 2f);
            Debug.Log($"[VoxelPatch DigField] site #{s2.id} slot {s2.slot} at {fromAnchor:0.0} m from the anchor, relief {s2.relief:0.00} m, " +
                      $"{s2.clamped} samples clamped, setup {s2.prepareMs:0.0} ms (height sampling {s2.sampleMs:0.0} ms, patch objects + generate start {s2.buildMs:0.0} ms), " +
                      $"{(quiet ? "hover warm-up" : "click")}, standby (no collision) until the first stroke commits it");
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
                if (s.state == SiteState.Preparing && s.patch.Idle && s.patch.BatchesCompleted > s.genMark)
                {
                    if (s.committed) Activate(s);   // re-matched ground rebuilt: hand off now
                    else
                    {
                        s.state = SiteState.Standby;   // built; colliders suspended, no cutout, no mask: the moon is untouched
                        s.readyAt = Time.unscaledTime;
                        VoxelPatchHandoffProbe.OnStandbyReady(s.id);
                        if (s.autoCommit) Commit(s);
                    }
                }
                else if (s.state == SiteState.Live && !s.coneAdded && !s.cutBlocked && Time.frameCount > s.liveFrame)
                {
                    if (TryCut(s)) { Dispose(s); _sites.RemoveAt(i); continue; }   // ground never verified: pit cancelled, moon never cut
                }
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
            var ft = s.frame.transform;
            var dl = lt.InverseTransformDirection(ft.up).normalized;
            var al = lt.InverseTransformDirection(ft.right).normalized;
            var bl = lt.InverseTransformDirection(ft.forward).normalized;
            float ms = site.MoonScale;
            double baseR = site.Landscape.Radius;
            // The moon's rolling collider drops every cell with a corner inside a cone, so the removed collision reaches up to one collider
            // cell diagonal past each cone. All of it must stay inside the voxel square (else the player stands over no ground). At 32 m /
            // 8 m ring one circle around the diggable square fits; at 40 m / 3 m ring that circle would reach 24.5 m, past the 20 m
            // half-side, so the diggable square is tiled n x n (n odd, so the centre ray of the cut check falls inside the centre tile).
            float cell = 1f;
            var ls = site.LocalCollider != null ? site.LocalCollider.settings : null;
            if (ls != null && ls.gridResolution > 0) cell = ls.patchSizeMeters / ls.gridResolution * ms;
            float slack = cell * 1.41421356f + 0.25f, half = SiteSize * 0.5f;
            int n; float margin;
            if (VoxelPatchDigLayout.CutoutTileExtent(InnerHalf, 1, cutoutMarginMeters) + slack <= half) { n = 1; margin = cutoutMarginMeters; }
            else
            {
                margin = cutoutTileMarginMeters;
                n = VoxelPatchDigLayout.CutoutTiles(InnerHalf, half, margin, slack, MaxCutoutTilesPerSide);
                if (n == 0)
                {
                    n = MaxCutoutTilesPerSide;
                    Debug.LogWarning($"[VoxelPatch DigField] site #{s.id}: no cutout tiling up to {n} x {n} keeps the removed moon collision inside the voxel square " +
                                     $"(ring {RingMeters:0.0} m, moon collider cell {cell:0.00} m); using {n} x {n}, the moon collision may open past the pit edge.");
                }
            }
            float rt = VoxelPatchDigLayout.CutoutTileRadius(InnerHalf, n, margin);
            double depth = cutoutDepthMeters / ms;
            s.cones.Clear();
            s.coneTiles = n;
            for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                var c = VoxelPatchDigLayout.CutoutTileCentre(InnerHalf, n, i, j);
                var d = math.normalize(new double3(dl.x, dl.y, dl.z) * baseR + (new double3(al.x, al.y, al.z) * c.x + new double3(bl.x, bl.y, bl.z) * c.y) / ms);
                s.cones.Add(new PlanetaryCutout(d, rt / ms, depth));
            }
            s.cone = s.cones[(n / 2) * n + n / 2];
            string body = BodyId;
            if (string.IsNullOrEmpty(body))
            {
                CutoutFailures++;
                Debug.LogWarning("[VoxelPatch DigField] the moon's height source has no body id: no collision cutout, the moon collider will cover the pit.");
                return;
            }
            var all = new List<PlanetaryCutout>(PlanetaryCutoutRegistry.Get(body));
            all.AddRange(s.cones);
            PlanetaryCutoutRegistry.SetAll(body, all);   // one registry version bump for the whole tiling
            VoxelPatchHandoffProbe.OnConeAdded(s.id);
            double eff = VoxelPatchDigLayout.EffectiveCutRadius(s.cone.ToCone(baseR), baseR) * ms;
            float reach = InnerHalf - InnerHalf / n + (float)eff + cell * 1.41421356f;
            Debug.Log($"[VoxelPatch DigField] site #{s.id} cutout on '{body}': {n} x {n} cone(s), each requested r {rt:0.00} m, the collision patch removes r {eff:0.00} m; " +
                      $"farthest removed collision {reach:0.00} m from the centre along an axis (incl. one {cell:0.00} m collider cell diagonal) vs voxel square half-side {half:0.0} m, " +
                      $"diggable half-side {InnerHalf:0.0} m");
        }

        void RemoveCone(DigSite s)
        {
            if (!s.coneAdded) return;
            s.coneAdded = false;
            string body = BodyId;
            if (string.IsNullOrEmpty(body) || s.cones.Count == 0) return;
            var keep = new List<PlanetaryCutout>();
            var mine = new List<PlanetaryCutout>(s.cones);
            int removed = 0;
            foreach (var c in PlanetaryCutoutRegistry.Get(body))
            {
                int k = mine.FindIndex(m => m.direction.Equals(c.direction) && m.radiusMeters == c.radiusMeters);
                if (k >= 0) { mine.RemoveAt(k); removed++; continue; }
                keep.Add(c);
            }
            if (removed > 0) PlanetaryCutoutRegistry.SetAll(body, keep);
            s.cones.Clear();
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
            if (_standby == s) _standby = null;
            if (_queuedSite == s) _queuedSite = null;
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
            if (FallRescue(s, l)) return;
            if (l.y < solidFloorMeters - 0.25f)
            {
                Recoveries++;
                var up = s.root.up;
                Vector3 dest = _haveSafe ? _lastSafe : pos;
                if (site.GroundBelow(s.root.TransformPoint(new Vector3(l.x, s.height + 4f, l.z)), -up, s.height + 10f, out var g)) dest = g + up * 0.08f;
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
                var up = s.root.up;
                float lifted = MinimumLift(s, a, b, r, up);
                if (lifted > 0f)
                {
                    lifted += pushOutSkinMeters;
                    PushOuts++;
                    VoxelPatchHandoffProbe.OnPushOut(lifted);
                    // Fallback only (the ground under the player is matched before the handoff): the minimum safe lift, moving the root the way
                    // the controller's own ground snap does, so his speed and grounding carry on (the old fixed 0.1 m Teleport steps overshot and reset both).
                    _rig.Root.position += up * lifted;
                    Physics.SyncTransforms();
                    Debug.LogWarning($"[VoxelPatch DigField] capsule inside new ground after a swap; lifted {lifted:0.000} m (minimum safe lift, push-out #{PushOuts}).");
                }            }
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

        // 14 Dec 2026 (pit edge fix): publish the moon material's geological-material uniforms and layer textures as globals for the pit shader (VX_GeoSurface.hlsl).
        // _VXG_On.x = 0 (pit keeps its old look) unless the moon material has the geology enabled and all 8 layer textures.
        static readonly int IdVxgOn = Shader.PropertyToID("_VXG_On");
        static readonly string[] GeoVecNames = { "_XA_GeoPlanet", "_XA_GeoParams", "_XA_GeoSlope2", "_XA_GeoCap", "_XA_GeoMix", "_XA_GeoStrata", "_XA_GeoTiles", "_XA_GeoLayer", "_XA_GeoTexFade", "_XA_GeoTexMean" };
        static readonly string[] GeoColNames = { "_XA_GeoCapColor", "_XA_GeoSediment", "_XA_GeoScree", "_XA_GeoBedrock" };
        static readonly string[] GeoTexNames = { "_XA_SedAlbedo", "_XA_SedNormal", "_XA_ScrAlbedo", "_XA_ScrNormal", "_XA_BedAlbedo", "_XA_BedNormal", "_XA_CapAlbedo", "_XA_CapNormal" };
        static readonly int[] GeoVecIds = System.Array.ConvertAll(GeoVecNames, Shader.PropertyToID);
        static readonly int[] GeoColIds = System.Array.ConvertAll(GeoColNames, Shader.PropertyToID);
        static readonly int[] GeoTexIds = System.Array.ConvertAll(GeoTexNames, Shader.PropertyToID);
        void PushGeoGlobals(Material m)
        {
            bool on = m != null && m.HasProperty(GeoVecIds[1]) && m.GetVector(GeoVecIds[1]).x > 0.5f;
            if (on)
                for (int i = 0; i < GeoTexIds.Length; i++)
                {
                    var tex = m.HasProperty(GeoTexIds[i]) ? m.GetTexture(GeoTexIds[i]) : null;
                    if (tex == null) { on = false; break; }
                    Shader.SetGlobalTexture(GeoTexIds[i], tex);
                }
            if (on)
            {
                for (int i = 0; i < GeoVecIds.Length; i++) if (m.HasProperty(GeoVecIds[i])) Shader.SetGlobalVector(GeoVecIds[i], m.GetVector(GeoVecIds[i]));
                for (int i = 0; i < GeoColIds.Length; i++) if (m.HasProperty(GeoColIds[i])) Shader.SetGlobalColor(GeoColIds[i], m.GetColor(GeoColIds[i]));
            }
            Shader.SetGlobalVector(IdVxgOn, new Vector4(on ? 1f : 0f, 0f, 0f, 0f));
        }

        void CopyMoonDetail()
        {
            var m = pitMoonDetail && site != null && site.Landscape != null ? site.Landscape.Material : null;
            if (m == null || !m.HasProperty(IdXaFade) || !m.HasProperty(IdXa[0]))
            {
                Shader.SetGlobalVector(IdVxmFade, Vector4.zero);
                Shader.SetGlobalVector(IdVxgOn, Vector4.zero);
                VoxelPatchSeamMatch.Push(null, Vector3.zero, null, 0f);
                return;
            }
            for (int i = 0; i < IdXa.Length; i++)
            {
                var t = m.HasProperty(IdXa[i]) ? m.GetTexture(IdXa[i]) : null;
                if (t == null) { Shader.SetGlobalVector(IdVxmFade, Vector4.zero); VoxelPatchSeamMatch.Push(null, Vector3.zero, null, 0f); return; }
                Shader.SetGlobalTexture(IdVxm[i], t);
            }
            Shader.SetGlobalVector(IdVxmAnchor, m.GetVector(IdXaAnchor));
            Shader.SetGlobalMatrix(IdVxmBasis, m.GetMatrix(IdXaBasis));
            Shader.SetGlobalVector(IdVxmTiles, m.GetVector(IdXaTiles));
            Shader.SetGlobalVector(IdVxmFade, m.GetVector(IdXaFade));
            Shader.SetGlobalVector(IdVxmStrength, m.GetVector(IdXaStrength));
            // Seam material match (11 Dec 2026): the same anchor / frame the pit shader uses for the moon detail, plus the moon's colour map; only touches globals when something changed.
            VoxelPatchSeamMatch.Push(site.Landscape.transform, m.GetVector(IdXaAnchor), site.Landscape.AlbedoTex, (float)Cells / SiteSize);
            PushGeoGlobals(m);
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
            var rg = new GameObject("Free dig brush ground ring") { hideFlags = HideFlags.DontSave };
            rg.transform.SetParent(transform, false);
            _ring = rg.AddComponent<LineRenderer>();
            _ringMat = new Material(Shader.Find("Sprites/Default")) { hideFlags = HideFlags.DontSave };
            _ring.sharedMaterial = _ringMat;
            _ring.useWorldSpace = true; _ring.loop = true; _ring.positionCount = RingSegments;
            _ring.numCapVertices = 0; _ring.numCornerVertices = 0; _ring.alignment = LineAlignment.View;
            _ring.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; _ring.receiveShadows = false;
            _ring.enabled = false;
        }

        const float PreviewMinAlpha = 0.08f;

        void UpdatePreview(bool suppressed, Mouse mouse)
        {
            if (_preview == null) return;
            bool add = mouse != null && mouse.rightButton.isPressed;
            bool atTip = add && directionalAdd && _add.Active && _addSite != null && !suppressed;
            bool show = false;   // 10 Dec 2026 (Anthony): the free-dig sphere is gone; the equipped hotbar tool draws its own head ghost / fan
            if (_preview.activeSelf != show) _preview.SetActive(show);
            if (!show) { AimResult = EditResult.Applied; if (_ring != null && _ring.enabled) _ring.enabled = false; return; }
            var n = _aimed ? _aim.normal : _add.HitNormal;
            var hit = _aimed ? _aim.point : _add.Tip;
            Vector3 where = atTip ? _add.Tip : hit;
            var target = atTip ? _addSite : _aimSite;
            if (target == null && !atTip && _standby != null && _standby.state == SiteState.Standby && StandbyCovers(_standby, hit)) target = _standby;   // built: ready to dig
            Color col;
            float shown = _r;
            // Where the stroke will really go: a held dig press stays on its surface (VoxelPatchDigPress), so the preview follows it.
            Vector3 surf = hit, sn = n;
            if (!add && _press.active && _pressSite == target && _rig != null && _rig.ViewCamera != null)
            {
                var ct = _rig.ViewCamera.transform;
                if (_press.Peek(new Ray(ct.position, ct.forward), true, hit, n, _r, reach + 2.5f * _r, out var ps, out var pn, out _)) { surf = ps; sn = pn; }
            }
            Vector3 c = add && !_add.Active ? surf - sn * (_r * VoxelPatch.AddSinkFraction) : add ? where : VoxelPatchDigAim.Centre(surf, sn, _r);
            if (target == null)
            {
                // No pit here yet: the first stroke prepares one (or the cap refuses it).
                bool capped = Vector3.Distance(hit, site.AnchorWorld) > digCapMeters;
                AimResult = capped ? EditResult.Rejected : EditResult.Applied;
                col = capped ? new Color(1f, 0.2f, 0.2f, 0.4f) : new Color(1f, 1f, 1f, 0.25f);
            }
            else if ((target.state != SiteState.Live && target.state != SiteState.Standby) || target.patch == null || target.root == null)
            {
                // (also a site released this frame, e.g. one whose ground check failed: no patch to guard against; seen in Play 9 Dec 2026)
                AimResult = EditResult.Applied;
                col = new Color(1f, 1f, 1f, 0.25f);
            }
            else
            {
                var e = new VoxelEdit { center = target.root.InverseTransformPoint(c), radius = _r, intensity = 1f, action = add ? ActionType.Add : ActionType.Dig, brush = BrushType.Sphere };
                var res = target.patch.Guard(ref e);
                AimResult = res; AimRadius = e.radius;
                if (res == EditResult.Clipped) shown = e.radius;
                col = res == EditResult.Rejected ? new Color(1f, 0.2f, 0.2f, 0.4f)
                    : res == EditResult.Clipped ? new Color(1f, 0.65f, 0.1f, 0.45f)
                    : add ? new Color(0.4f, 1f, 0.4f, 0.3f) : new Color(0.25f, 0.9f, 1f, 0.3f);
            }
            // The sphere sits where the stroke goes (it used to sit on the hit point, 0.35 r above the dug sphere's centre).
            _preview.transform.position = atTip ? where : c;
            _preview.transform.localScale = Vector3.one * (shown * 2f);
            // Tool strength (Anthony, 9 Dec 2026): the sphere gets fainter as the strength drops, never below a visible minimum.
            col.a = Mathf.Lerp(PreviewMinAlpha, col.a, Strength01);
            _previewMat.color = col;
            UpdateRing(!atTip, surf, sn, VoxelPatchDigAim.RimRadius(shown, add ? VoxelPatch.AddSinkFraction : VoxelPatchDigAim.SinkFraction), col);
        }

        /// <summary>Thin ring on the ground where the brush sphere meets it: <see cref="RingSegments"/> points around the surface point in
        /// its tangent plane, each dropped onto whatever ground is under it (so it follows bumps and pit walls), lifted 3 cm. No allocation.</summary>
        void UpdateRing(bool want, Vector3 centre, Vector3 normal, float radius, Color col)
        {
            if (_ring == null) return;
            if (!want || radius < 0.05f) { if (_ring.enabled) _ring.enabled = false; return; }
            var up = normal.sqrMagnitude > 1e-6f ? normal.normalized : Vector3.up;
            var t1 = Vector3.Cross(up, Mathf.Abs(up.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            var t2 = Vector3.Cross(up, t1);
            var root = _rig != null ? _rig.Root : null;
            float lift = radius + 1.5f;
            for (int i = 0; i < RingSegments; i++)
            {
                float a = i * (Mathf.PI * 2f / RingSegments);
                var q = centre + (t1 * Mathf.Cos(a) + t2 * Mathf.Sin(a)) * radius;
                int hn = Physics.RaycastNonAlloc(new Ray(q + up * lift, -up), _ringHits, lift * 2f, ~0, QueryTriggerInteraction.Ignore);
                float best = float.MaxValue; var pt = q;
                for (int k = 0; k < hn; k++)
                {
                    var hc = _ringHits[k].collider;
                    if (hc == null || (root != null && hc.transform.IsChildOf(root))) continue;
                    if (_ringHits[k].distance < best) { best = _ringHits[k].distance; pt = _ringHits[k].point; }
                }
                _ringPts[i] = pt + up * 0.03f;
            }
            _ring.SetPositions(_ringPts);
            var cam = _rig != null && _rig.ViewCamera != null ? _rig.ViewCamera.transform : null;
            float dist = cam != null ? Vector3.Distance(cam.position, centre) : 5f;
            _ring.widthMultiplier = Mathf.Max(0.025f, 0.0022f * dist);   // about 2 px at any distance, never thicker than a few cm
            col.a = 0.85f;
            _ring.startColor = col; _ring.endColor = col;
            if (!_ring.enabled) _ring.enabled = true;
        }

        readonly StringBuilder _sb = new StringBuilder(768);
        string _readout = "";
        float _readoutAt;
        GUIStyle _style;
        Texture2D _bg;

        void OnGUI()
        {
            if (!showReadout || site == null) return;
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
                _sb.Append("Tool: ").Append(_tool.label).Append(_tool.Digs ? $" (hardness rating {_tool.rating:0.#}{(_tool.hardMin > 0f ? $", only hardness >= {_tool.hardMin:0.#}" : "")}{(_tool.hardMax > 0f ? $", only hardness <= {_tool.hardMax:0.#}" : "")}, power {_tool.power:P0}, head max {(_tool.maxRadius > 99f ? "any" : _tool.maxRadius.ToString("0.0"))} m)" : " (does not dig)").Append('\n');
                _sb.Append(_tool.kind != VoxelToolKind.FreeBrush && _tool.Digs ? "LMB dig" : "No dig tool in hand: press 2-5 for a dig tool").Append(", wheel or [ ] size ").Append(brushRadius.ToString("0.0")).Append(" m, Ctrl+wheel amount ").Append(brushStrengthPercent.ToString()).Append("%  (a pit is " + (2f * InnerHalf).ToString("0") + " x " + (2f * InnerHalf).ToString("0") + " m diggable)\n");
                long data = 0, mesh = 0, pool = 0;
                _sb.Append("Pits ").Append(ActiveCount()).Append('/').Append(maxSites).Append(':');
                if (_sites.Count == 0) _sb.Append(_pending != null ? " settling the moon's ground detail at the new pit..." : " none yet - aim at the ground and dig");
                foreach (var s in _sites)
                {
                    var m = s.patch.Memory();
                    data += m.PersistentData; mesh += m.frontMeshBytes + m.backMeshBytes; pool += m.PooledWorking;
                    _sb.Append("  [#").Append(s.id).Append(' ').Append(s.state == SiteState.Live ? (s.hidden ? "far: plain moon" : "live") : s.state == SiteState.Preparing ? (s.committed ? "preparing" : "warming up") : s.state == SiteState.Standby ? "standby (ready)" : "removing")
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

        void OnDisable() { if (_fxBound) _fx.HideAll(); }   // switched off (back aboard): stop the beam and its loop

        void OnDestroy()
        {
            foreach (var s in _sites) Dispose(s);
            _sites.Clear();
            _lodHold?.Apply(new List<Transform>());   // give the moon's SGT observers back to the game (pit observers are gone)
            Shader.SetGlobalVector(IdSlotOn, Vector4.zero);
            Shader.SetGlobalVector(IdVxmFade, Vector4.zero);
            VoxelPatchSeamMatch.Clear();
            VoxelPatchStrataTextures.Release();
            RemoveGroundProbe();
            if (_atlas != null) Destroy(_atlas);
            if (_warmQuad != null) Destroy(_warmQuad);
            if (_previewMat != null) Destroy(_previewMat);
            if (_ringMat != null) Destroy(_ringMat);
            if (_bg != null) Destroy(_bg);
            DMI.Xenoarch.Excavation.SonicHud.Hardness01Override = null; DMI.Xenoarch.Excavation.SonicHud.HardnessTextOverride = null;
        }
    }
}
