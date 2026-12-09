using System.Collections;
using System.Text;
using DMI.Xenoarch.Experimental.VoxelPatch.Playtest;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Integrations.PlanetForge;
using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.SpaceFlight;
using SpaceGraphicsToolkit.Landscape;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// Phase 1 (Anthony, 9 Dec 2026): a copy of Tony's Moon as a real SGT body with a voxel dig patch seated at a landing site, in its own
    /// Experimental scene (VoxelPatch_TonysMoon.unity). The moon is the game's own close-up, built at runtime through the public
    /// <see cref="TonysMoonPlanetForgeHook.Create"/> (same landscape, height function, textures and rolling collision as the real game).
    /// Nothing is written back to Tony's Moon assets or scenes, and no production code is changed:
    /// <list type="bullet">
    /// <item>the moon is posed so the site's local up is world +Y (like the game's landed frame), site base point at this object's origin;</item>
    /// <item>the patch ground is sampled from the moon's authoritative height function (<see cref="SgtPlanetHeightSource"/>), the real-tool dig
    /// site is levelled (the game's cell grid is flat), and the voxel edge is tucked under the moon surface (<see cref="VoxelPatchSiteShaping"/>);</item>
    /// <item>the moon's own ground is sunk below the patch's solid floor with an SGT flatten feature (a square mask), so it never shows in a
    /// dug hole and its collision never catches the player; near the sides the moon and patch surfaces cross, so there is no lip or gap;</item>
    /// <item>the moon's rolling collision follows the player (and is pinned at the site), so walking off the patch is walking on the moon.</item>
    /// </list>
    /// Editor play only (the close-up's height map is loaded through the AssetDatabase in the Editor, as in the game's Editor runs).
    /// </summary>
    [DefaultExecutionOrder(-60)]
    public sealed class VoxelPatchMoonSite : MonoBehaviour
    {
        [Header("Patch host (the experimental voxel patch and the real-tool site)")]
        public VoxelPatchPlaytestHost host;

        [Header("Landing site on Tony's Moon")]
        [Tooltip("Latitude (deg) of the site, Tony's Moon frame (same convention as TonysMoonWorld POIs).")]
        [Range(-80f, 80f)] public float latitude = 14f;
        [Tooltip("Longitude (deg) of the site.")]
        [Range(-180f, 180f)] public float longitude = 38f;
        [Tooltip("Search around the lat/lon for the flattest 32 m spot (one batch of height samples at start). Off = use the lat/lon exactly.")]
        public bool pickFlattestNearby = true;
        [Min(0f)] public float searchRadiusMeters = 1500f;
        [Range(1, 64)] public int searchCandidates = 24;

        [Header("Seating the patch in the moon")]
        public VoxelPatchSiteShape shape = VoxelPatchSiteShape.Default;
        [Tooltip("Sink the moon's own ground (visual and collision) under the patch. Off = for comparison only: the moon then shows through dug holes.")]
        public bool sinkMoonUnderPatch = true;
        [Tooltip("Sink mask resolution (texels across the patch).")]
        [Range(64, 1024)] public int maskResolution = 256;

        [Header("Player")]
        [Tooltip("Spawn point in site metres (x, z) from the site centre. Default: 5 m off the patch's south edge, so the first steps cross from moon ground onto the patch.")]
        public Vector2 spawnOffset = new Vector2(0f, -21f);
        public float spawnYaw = 0f;
        [Tooltip("Use Tony's Moon gravity on foot (as the game's landed frame does: max(0.4, 0.045 g) m/s2). Restored when the scene ends.")]
        public bool moonGravity = true;
        [Tooltip("Raise the player camera's far clip to at least this (m) so the moon's horizon is drawn.")]
        public float minFarClip = 4000f;

        [Header("Ground look")]
        [Tooltip("Tint the patch's regolith so it matches the moon's colour at the site (Moon_Albedo_8k sampled there).")]
        public bool tintFromMoon = true;
        [Range(0f, 1.5f)] public float tintStrength = 1f;
        [Tooltip("Regolith detail texture on the patch material (used for the tint's mean colour).")]
        public Texture2D regolithAlbedo;

        // ---- state (read by the readout / tests) ----
        public string Status { get; private set; } = "starting";
        public bool Ready { get; private set; }
        public float MoonRadiusMeters { get; private set; }
        public float SiteSpreadMeters { get; private set; }
        public float SiteHeightMeters { get; private set; }
        public int ClampedSamples { get; private set; }
        public bool Sunk { get; private set; }
        public float SinkTargetMeters { get; private set; }
        public Color GroundTint { get; private set; } = Color.white;
        public Vector3 SiteDirLocal { get; private set; }

        const string SiteKey = "voxelpatch-site";
        GameObject _moonParent, _root;
        SgtSphereLandscape _landscape;
        SgtPlanetHeightSource _heights;
        PlanetaryLocalCollider _local;
        SgtLandscapeFlatten _sink;
        Texture2D _mask;
        Material _matInstance;
        IPlayerRig _rig;
        bool _holding = true;
        Vector3 _holdPos;
        FirstPersonController _fpc;
        float _gravityBefore; Vector3 _physGravityBefore; bool _gravitySet;
        Camera _cam; float _farBefore = -1f;
        Vector3 _siteLocalPos; Quaternion _siteLocalRot; bool _follow;
        int _picked = -1;

        void Awake()
        {
            if (host == null) host = FindAnyObjectByType<VoxelPatchPlaytestHost>();
            if (host != null)
            {
                host.externalBuild = true;
                host.offPatchIsGround = true;
                host.flatGround = false;
                host.title = "VOXEL PATCH ON TONY'S MOON (experimental copy)";
                host.extraReadout = Readout;
                // The moon is sunk under the side band as well: no dig stroke may open it.
                host.config.edgeWallMeters = Mathf.Max(host.config.edgeWallMeters, shape.sinkInnerMeters);
            }
            _holdPos = transform.TransformPoint(new Vector3(spawnOffset.x, 3f, spawnOffset.y));
        }

        void Update()
        {
            if (_rig == null) _rig = PlayerRigLocator.Find();
            // Until the ground exists the player is held in the air at the spawn point (Teleport zeroes his fall speed).
            if (_holding && _rig != null) _rig.Teleport(_holdPos, Quaternion.Euler(0f, spawnYaw, 0f));
        }

        IEnumerator Start()
        {
            if (host == null) { Fail("no VoxelPatchPlaytestHost in the scene"); yield break; }
            if (!TonysMoonPlanetForgeHook.Ready) { Fail("the Planet Forge binder is not bound (Integrations.PlanetForge did not load)"); yield break; }

            // 1. The real close-up moon (game code, public hook). Radius = the game's close-up flight radius.
            MoonRadiusMeters = TonysMoonApproach.CloseUpRadiusMeters;
            _moonParent = new GameObject("Tony's Moon (experimental copy, runtime only)");
            _moonParent.layer = gameObject.layer;
            _root = TonysMoonPlanetForgeHook.Create(_moonParent.transform, MoonRadiusMeters);
            if (_root == null) { Fail("Planet Forge close-up failed: " + (TonysMoonPlanetForgeHook.LastError ?? "unknown")); yield break; }
            _landscape = _root.GetComponentInChildren<SgtSphereLandscape>();
            _heights = _root.GetComponentInChildren<SgtPlanetHeightSource>();
            _local = _root.GetComponentInChildren<PlanetaryLocalCollider>();
            if (_landscape == null || _heights == null) { Fail("close-up has no SGT landscape / height source"); yield break; }
            var dir = TonysMoonWorld.Dir(latitude, longitude).normalized;
            PoseMoon(dir);
            Status = $"building Tony's Moon close-up (radius {MoonRadiusMeters / 1000f:0.0} km)...";

            // 2. Wait for SGT to activate (the authoritative height function needs its data).
            float giveUp = Time.realtimeSinceStartup + 60f;
            while (!_heights.IsReady)
            {
                if (Time.realtimeSinceStartup > giveUp) { Fail("SGT landscape did not activate within 60 s"); yield break; }
                yield return null;
            }
            yield return null;
            yield return null;

            // 3. Optionally move to the flattest nearby spot (one batch of samples).
            if (pickFlattestNearby && searchCandidates > 1) dir = PickFlattest(dir);
            else SiteSpreadMeters = Spread(dir);
            PoseMoon(dir);
            SiteDirLocal = dir;
            Physics.SyncTransforms();

            // 4. Ground look (before the patch builds: the host uses its material when it creates the chunk renderers).
            PrepareMaterial(dir);

            // 5. Sample the moon's surface over the footprint and build the patch on it.
            var cfg = host.config;
            float sp = cfg.voxelSize;
            var res = VoxelPatchSiteShaping.GridRes(cfg.sizeMeters, sp);
            var natural = SampleFootprint(res, sp, cfg.sizeMeters);
            if (natural == null) { Fail("height sampling failed"); yield break; }
            var siteCentre = host.siteCenterLocal;
            SiteHeightMeters = VoxelPatchSiteShaping.SiteMeanHeight(natural, res, sp, siteCentre, shape);
            var local = new float[natural.Length];
            ClampedSamples = VoxelPatchSiteShaping.PatchHeights(natural, res, sp, cfg.sizeMeters, siteCentre, SiteHeightMeters, cfg.baseHeight, shape,
                cfg.solidFloorMeters + 1f, cfg.sizeMeters.y - 1f, local);
            // The host's transform is the site frame: centred on the patch, levelled site height at its origin, +Y = the moon's local up.
            // (siteCentre is patch-local; the patch is centred on the host, so the levelled site lands at the host's height wherever it is.)
            host.transform.SetPositionAndRotation(transform.position + transform.up * SiteHeightMeters, transform.rotation);
            if (_matInstance != null) host.material = _matInstance;
            host.BuildExternal(local, res.x, res.y, sp);
            if (host.Patch == null || !host.Ready) { Fail("voxel patch did not build: " + host.Status); yield break; }
            var lt = _landscape.transform;
            _siteLocalPos = lt.InverseTransformPoint(host.transform.position);
            _siteLocalRot = Quaternion.Inverse(lt.rotation) * host.transform.rotation;
            _follow = true;

            // 6. Moon collision: pinned at the site, and a rolling patch under the player. Then stand him on the moon next to the patch.
            if (_rig == null) _rig = PlayerRigLocator.Find();
            if (_local != null)
            {
                _local.SetPinned(SiteKey, host.transform.position);
                if (_rig != null) _local.SetAnchor(PlanetaryLocalCollider.PlayerAnchor, _rig.Root);
            }
            ApplyPlayerSettings();
            PlacePlayer();
            _holding = false;
            yield return null;

            // 7. Sink the moon's own ground under the patch (visual + collision come from the same height function).
            if (sinkMoonUnderPatch) Sink();
            Ready = true;
            Status = "ready";
            Debug.Log("[VoxelPatch Moon] " + Readout());
        }

        void Fail(string why)
        {
            Status = "FAILED: " + why;
            _holding = false;
            Debug.LogWarning("[VoxelPatch Moon] " + Status);
            // Leave the player somewhere sensible: on the patch if there is one.
            if (host != null && host.Patch != null) host.PlacePlayer();
        }

        /// <summary>Pose the moon so the base-sphere point along <paramref name="dirLocal"/> sits at this object's origin with the moon's local up on +Y.</summary>
        void PoseMoon(Vector3 dirLocal)
        {
            var lt = _landscape.transform;
            var pt = _moonParent.transform;
            Vector3 north = Vector3.ProjectOnPlane(Vector3.up, dirLocal);
            if (north.sqrMagnitude < 1e-6f) north = Vector3.ProjectOnPlane(Vector3.forward, dirLocal);
            north.Normalize();
            // Desired landscape rotation: local up (dir) -> this.up, local north -> this.forward.
            Quaternion want = transform.rotation * Quaternion.Inverse(Quaternion.LookRotation(north, dirLocal));
            Quaternion rel = Quaternion.Inverse(pt.rotation) * lt.rotation;   // landscape relative to the parent (identity in practice)
            pt.rotation = want * Quaternion.Inverse(rel);
            Vector3 basePoint = lt.TransformPoint(dirLocal * _landscape.Radius);
            pt.position += transform.position - basePoint;
        }

        Vector3 TangentOffset(Vector3 dirLocal, float east, float north)
        {
            Vector3 n = Vector3.ProjectOnPlane(Vector3.up, dirLocal);
            if (n.sqrMagnitude < 1e-6f) n = Vector3.ProjectOnPlane(Vector3.forward, dirLocal);
            n.Normalize();
            Vector3 e = Vector3.Cross(dirLocal, n).normalized;
            return (dirLocal * _landscape.Radius + e * east + n * north).normalized;
        }

        /// <summary>Height spread (m) over a 5 x 5 grid covering the patch footprint around <paramref name="dirLocal"/>.</summary>
        float Spread(Vector3 dirLocal) => SpreadOf(new[] { dirLocal })[0];

        float[] SpreadOf(Vector3[] centres)
        {
            float half = host.config.sizeMeters.x * 0.5f;
            const int k = 5;
            int n = centres.Length * k * k;
            var dirs = new NativeArray<double3>(n, Allocator.TempJob);
            var radii = new NativeArray<double>(n, Allocator.TempJob);
            var spread = new float[centres.Length];
            try
            {
                int i = 0;
                foreach (var c in centres)
                    for (int a = 0; a < k; a++)
                    for (int b = 0; b < k; b++)
                    {
                        var d = TangentOffset(c, Mathf.Lerp(-half, half, a / (k - 1f)), Mathf.Lerp(-half, half, b / (k - 1f)));
                        dirs[i++] = new double3(d.x, d.y, d.z);
                    }
                if (!_heights.SampleSurfaceRadii(dirs, radii))
                    for (int j = 0; j < n; j++) radii[j] = _heights.SampleSurfaceRadius(dirs[j]);
                for (int c = 0; c < centres.Length; c++)
                {
                    double mn = double.MaxValue, mx = double.MinValue;
                    for (int j = 0; j < k * k; j++) { double r = radii[c * k * k + j]; if (r < mn) mn = r; if (r > mx) mx = r; }
                    spread[c] = (float)(mx - mn);
                }
            }
            finally { dirs.Dispose(); radii.Dispose(); }
            return spread;
        }

        Vector3 PickFlattest(Vector3 dirLocal)
        {
            int n = Mathf.Max(1, searchCandidates);
            var c = new Vector3[n];
            c[0] = dirLocal;
            const float golden = 2.39996323f;
            for (int i = 1; i < n; i++)
            {
                float dist = searchRadiusMeters * Mathf.Sqrt(i / (n - 1f));
                float ang = i * golden;
                c[i] = TangentOffset(dirLocal, Mathf.Cos(ang) * dist, Mathf.Sin(ang) * dist);
            }
            var s = SpreadOf(c);
            int best = 0;
            for (int i = 1; i < n; i++) if (s[i] < s[best] - 0.05f) best = i;
            _picked = best;
            SiteSpreadMeters = s[best];
            return c[best];
        }

        /// <summary>Natural moon heights (m above the site's base point, along +Y) over the footprint, row-major iz * res.x + ix.</summary>
        float[] SampleFootprint(int2 res, float sp, Vector3 size)
        {
            var lt = _landscape.transform;
            Vector3 centre = lt.position;
            float scale = Mathf.Max(1e-4f, lt.lossyScale.x);
            int n = res.x * res.y;
            var dirs = new NativeArray<double3>(n, Allocator.TempJob);
            var radii = new NativeArray<double>(n, Allocator.TempJob);
            var worldDirs = new Vector3[n];
            try
            {
                for (int iz = 0; iz < res.y; iz++)
                for (int ix = 0; ix < res.x; ix++)
                {
                    int i = iz * res.x + ix;
                    var w = transform.TransformPoint(new Vector3(ix * sp - size.x * 0.5f, 0f, iz * sp - size.z * 0.5f));
                    var wd = (w - centre).normalized;
                    worldDirs[i] = wd;
                    var ld = lt.InverseTransformDirection(wd).normalized;
                    dirs[i] = new double3(ld.x, ld.y, ld.z);
                }
                if (!_heights.SampleSurfaceRadii(dirs, radii)) return null;
                var h = new float[n];
                for (int i = 0; i < n; i++)
                {
                    var p = centre + worldDirs[i] * (float)(radii[i] * scale);
                    h[i] = Vector3.Dot(p - transform.position, transform.up);
                }
                return h;
            }
            finally { dirs.Dispose(); radii.Dispose(); }
        }

        void Sink()
        {
            var cfg = host.config;
            var lt = _landscape.transform;
            _mask = new Texture2D(maskResolution, maskResolution, TextureFormat.R8, false, true)
            {
                name = "VoxelPatch Moon Sink Mask (runtime)", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave
            };
            _mask.SetPixelData(VoxelPatchSiteShaping.SinkMaskPixels(maskResolution, cfg.sizeMeters, shape), 0);
            _mask.Apply(false, false);
            // Feature frame: XY = the patch footprint (X = site east, Y = site north), Z = the moon's local up. Centred on the base-sphere
            // point under the site (SGT's flatten tests the undisplaced sphere points).
            Vector3 baseLocal = SiteDirLocal * _landscape.Radius;
            Quaternion rotLocal = Quaternion.Inverse(lt.rotation) * Quaternion.LookRotation(host.transform.up, host.transform.forward);
            _sink = SgtLandscapeFlatten.Create(_landscape.gameObject.layer, lt, baseLocal, rotLocal, new Vector3(cfg.sizeMeters.x, cfg.sizeMeters.z, 40f));
            _sink.gameObject.name = "VoxelPatch Sink (runtime)";
            _sink.Space = SgtLandscapeFlatten.SpaceType.Local;
            _sink.MaskTexture = _mask;
            _sink.MaskInvert = false;
            // Height above the base radius of a point sinkAboveBottom metres over the patch bottom (below the patch's solid floor).
            var bottom = host.PatchRoot.position + host.transform.up * shape.sinkAboveBottomMeters;
            SinkTargetMeters = (float)((double)Vector3.Distance(lt.position, bottom) / Mathf.Max(1e-4f, lt.lossyScale.x) - _landscape.Radius);
            _sink.TargetHeight = SinkTargetMeters;
            _sink.FlattenHeight = 1f;
            _sink.TargetStrata = 0f;
            _sink.FlattenStrata = 0f;
            _sink.MarkForRebuild();
            if (_local != null) _local.InvalidateAll();
            Sunk = true;
        }

        void PlacePlayer()
        {
            if (_rig == null) { host.PlacePlayer(); return; }
            var up = host.transform.up;
            var p = host.transform.TransformPoint(new Vector3(spawnOffset.x, 0f, spawnOffset.y));
            if (_local != null) _local.EnsureGroundNow(p, PlanetaryLocalCollider.PlayerAnchor);
            Physics.SyncTransforms();
            if (GroundBelow(p + up * 40f, -up, 120f, out var hit))
                _rig.Teleport(hit + up * 0.08f, Quaternion.LookRotation(Vector3.ProjectOnPlane(Quaternion.Euler(0f, spawnYaw, 0f) * Vector3.forward, up), up));
            else
            {
                Debug.LogWarning("[VoxelPatch Moon] no moon ground under the spawn point yet; starting on the patch instead.");
                host.PlacePlayer();
            }
        }

        readonly RaycastHit[] _hits = new RaycastHit[32];

        /// <summary>Nearest ground hit along the ray, ignoring the player's own colliders (he is held in the air above the spawn point).</summary>
        bool GroundBelow(Vector3 from, Vector3 dir, float dist, out Vector3 point)
        {
            point = default;
            int n = Physics.RaycastNonAlloc(from, dir, _hits, dist, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            var root = _rig != null ? _rig.Root : null;
            for (int i = 0; i < n; i++)
            {
                var c = _hits[i].collider;
                if (c == null || (root != null && c.transform.IsChildOf(root))) continue;
                if (_hits[i].distance < best) { best = _hits[i].distance; point = _hits[i].point; }
            }
            return best < float.MaxValue;
        }

        void ApplyPlayerSettings()
        {
            if (_rig == null) return;
            _fpc = _rig.Root != null ? _rig.Root.GetComponent<FirstPersonController>() : null;
            if (moonGravity && _fpc != null && !_gravitySet)
            {
                float g = Mathf.Max(0.4f, TonysMoonIds.GravityG * 9.81f);
                _gravityBefore = _fpc.gravity; _physGravityBefore = Physics.gravity;
                _fpc.gravity = g; Physics.gravity = -host.transform.up * g;
                _gravitySet = true;
            }
            _cam = _rig.ViewCamera;
            if (_cam != null)
            {
                if (Camera.main == null) _cam.tag = "MainCamera";   // SGT LOD follows Camera.main when nothing else observes it
                if (_cam.farClipPlane < minFarClip) { _farBefore = _cam.farClipPlane; _cam.farClipPlane = minFarClip; }
            }
        }

        void PrepareMaterial(Vector3 dirLocal)
        {
            if (host.material == null) return;
            _matInstance = new Material(host.material) { name = host.material.name + " (moon tint, runtime)", hideFlags = HideFlags.DontSave };
            if (!tintFromMoon) return;
            try
            {
                var albedo = TonysMoonPlanetForgeHook.LoadMoonAlbedo != null ? TonysMoonPlanetForgeHook.LoadMoonAlbedo() : null;
                if (albedo == null || regolithAlbedo == null) return;
                // Same equirectangular UV the close-up uses for the macro map (landscape-local direction).
                float u = Mathf.Atan2(dirLocal.z, dirLocal.x) / (Mathf.PI * 2f) + 0.5f;
                float v = Mathf.Asin(Mathf.Clamp(dirLocal.y, -1f, 1f)) / Mathf.PI + 0.5f;
                var macro = AverageColour(albedo, new Vector2(u, v), new Vector2(6f / albedo.width, 6f / albedo.height));
                var mean = AverageColour(regolithAlbedo, new Vector2(0.5f, 0.5f), Vector2.one);
                var t = new Color(Ratio(macro.r, mean.r), Ratio(macro.g, mean.g), Ratio(macro.b, mean.b), 1f);
                GroundTint = Color.Lerp(Color.white, t, tintStrength);
                var baseCol = _matInstance.HasProperty("_BaseColor") ? _matInstance.GetColor("_BaseColor") : Color.white;
                _matInstance.SetColor("_BaseColor", new Color(baseCol.r * GroundTint.r, baseCol.g * GroundTint.g, baseCol.b * GroundTint.b, baseCol.a));
            }
            catch (System.Exception e) { Debug.LogWarning("[VoxelPatch Moon] ground tint skipped: " + e.Message); }
        }

        static float Ratio(float a, float b) => Mathf.Clamp(a / Mathf.Max(0.02f, b), 0.15f, 3f);

        /// <summary>Mean colour of a texture region (GPU blit to 8 x 8, mips do the averaging; gamma-space values).</summary>
        static Color AverageColour(Texture src, Vector2 uvCentre, Vector2 uvSize)
        {
            const int s = 8;
            var rt = RenderTexture.GetTemporary(s, s, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var prev = RenderTexture.active;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false, false);
            try
            {
                Graphics.Blit(src, rt, uvSize, uvCentre - uvSize * 0.5f);
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, s, s), 0, 0, false);
                tex.Apply(false, false);
                var px = tex.GetPixels();
                float r = 0, g = 0, b = 0;
                foreach (var c in px) { r += c.r; g += c.g; b += c.b; }
                return new Color(r / px.Length, g / px.Length, b / px.Length, 1f);
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                Destroy(tex);
            }
        }

        void LateUpdate()
        {
            // Keep the patch on the moon if the moon is ever re-posed (the game's landed frame moves it; static in this scene).
            if (!_follow || _landscape == null || host == null) return;
            var lt = _landscape.transform;
            var p = lt.TransformPoint(_siteLocalPos);
            var r = lt.rotation * _siteLocalRot;
            if ((host.transform.position - p).sqrMagnitude > 1e-6f || Quaternion.Angle(host.transform.rotation, r) > 0.01f)
                host.transform.SetPositionAndRotation(p, r);
        }

        readonly StringBuilder _sb = new StringBuilder(256);

        public string Readout()
        {
            _sb.Clear();
            _sb.Append("Tony's Moon copy: ").Append(Status);
            if (MoonRadiusMeters > 0f) _sb.Append("   radius ").Append((MoonRadiusMeters / 1000f).ToString("0.0")).Append(" km");
            if (Ready || SiteDirLocal != Vector3.zero)
            {
                _sb.Append("   site lat ").Append(latitude.ToString("0.0")).Append(" lon ").Append(longitude.ToString("0.0"));
                if (_picked > 0) _sb.Append(" (flattest of ").Append(searchCandidates).Append(" nearby, #").Append(_picked).Append(')');
                _sb.Append(", relief over 32 m ").Append(SiteSpreadMeters.ToString("0.0")).Append(" m");
            }
            if (Ready)
            {
                _sb.Append("   moon ground under patch: ").Append(Sunk ? "sunk " + (-SinkTargetMeters + SiteHeightMeters).ToString("0.0") + " m" : "NOT sunk");
                if (_gravitySet) _sb.Append("   gravity ").Append((-Physics.gravity.y).ToString("0.00")).Append(" m/s2");
                if (ClampedSamples > 0) _sb.Append("   WARNING ").Append(ClampedSamples).Append(" ground samples clamped");
            }
            return _sb.ToString();
        }

        void OnDestroy()
        {
            if (_gravitySet)
            {
                if (_fpc != null) _fpc.gravity = _gravityBefore;
                Physics.gravity = _physGravityBefore;
            }
            if (_cam != null && _farBefore > 0f) _cam.farClipPlane = _farBefore;
            if (_moonParent != null) Destroy(_moonParent);
            if (_mask != null) Destroy(_mask);
            if (_matInstance != null) Destroy(_matInstance);
        }
    }
}
