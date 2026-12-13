using System.Collections;
using System.Text;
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
    /// Dig-anywhere step 1 (Anthony, 9 Dec 2026): a copy of Tony's Moon as a real SGT body in its own Experimental scene
    /// (VoxelPatch_TonysMoon.unity), with the player standing on it. The moon is the game's own close-up, built at runtime through the
    /// public <see cref="TonysMoonPlanetForgeHook.Create"/> (same landscape, height function, textures and rolling collision as the game).
    /// Nothing is written back to Tony's Moon assets or scenes, and no production code is changed:
    /// <list type="bullet">
    /// <item>the moon is posed once so the landing anchor's local up is world +Y at this object's origin (gravity stays fixed; it is never
    /// re-posed while you walk, so digging is capped at 1-2 km from the anchor by <see cref="VoxelPatchMoonDigField"/>);</item>
    /// <item>the moon is left exactly as it is: no flatten, no sink, no levelled site, no MarkForRebuild. Its material only gets the
    /// experimental shader copy that can hide dug 0.25 m cells (<c>Xenoarch/Experimental/Landscape Close-Up Detail DigClip</c>), which
    /// clips nothing until a pit exists;</item>
    /// <item>the moon's rolling collision follows the player, so he walks on the moon everywhere.</item>
    /// </list>
    /// Pits come from <see cref="VoxelPatchMoonDigField"/>, which waits for <see cref="Ready"/>. Editor play only (the close-up's height map
    /// is loaded through the AssetDatabase in the Editor, as in the game's Editor runs).
    /// </summary>
    [DefaultExecutionOrder(-60)]
    public sealed class VoxelPatchMoonSite : MonoBehaviour
    {
        [Header("Landing anchor on Tony's Moon")]
        [Tooltip("Latitude (deg) of the landing anchor, Tony's Moon frame (same convention as TonysMoonWorld POIs).")]
        [Range(-80f, 80f)] public float latitude = 14f;
        [Tooltip("Longitude (deg) of the landing anchor.")]
        [Range(-180f, 180f)] public float longitude = 38f;
        [Tooltip("Search around the lat/lon for the flattest 32 m spot to land on (one batch of height samples at start). Off = use the lat/lon exactly.")]
        public bool pickFlattestNearby = true;
        [Min(0f)] public float searchRadiusMeters = 1500f;
        [Range(1, 64)] public int searchCandidates = 24;
        [Tooltip("Footprint (m) the flatness search measures.")]
        public float searchFootprintMeters = 32f;

        [Header("Moon surface clip (experimental shader copy, swapped on at runtime in this scene only)")]
        [Tooltip("Xenoarch/Experimental/Landscape Close-Up Detail DigClip. Empty = found by name.")]
        public Shader landscapeClipShader;

        [Header("Simulated landing (the game builds the walking collider while the ship lands; this scene has no ship)")]
        [Tooltip("The player is held floating at the spawn point at least this long (nothing is created). Production's descent lasts 2.5 s (TonysMoonLanding.TouchdownSeconds default, clamp 1-6 s); the collider is not released to him until it is confirmed under him, even after this window.")]
        [Min(0f)] public float landingWindowSeconds = 3f;
        [Tooltip("Ground counts as confirmed when a downward ray from above the spawn point hits a non-player collider within this distance (m) of the spawn height.")]
        public float groundConfirmToleranceMeters = 15f;

        [Header("Player")]
        [Tooltip("Spawn point in anchor metres (x east, z north) from the landing anchor.")]
        public Vector2 spawnOffset = new Vector2(0f, -6f);
        public float spawnYaw = 0f;
        [Tooltip("Use Tony's Moon gravity on foot (as the game's landed frame does: max(0.4, 0.045 g) m/s2). Restored when the scene ends.")]
        public bool moonGravity = true;
        [Tooltip("Raise the player camera's far clip to at least this (m) so the moon's horizon is drawn.")]
        public float minFarClip = 4000f;

        [Header("Pit ground look")]
        [Tooltip("Material for the voxel pit ground (Xenoarch/Experimental/Mega Lit DigClip). A tinted runtime copy is used.")]
        public Material groundMaterial;
        [Tooltip("Tint the pit ground so it matches the moon's colour at the anchor (Moon_Albedo_8k sampled there).")]
        public bool tintFromMoon = true;
        [Range(0f, 1.5f)] public float tintStrength = 1f;
        [Tooltip("Regolith detail texture on the pit material (used for the tint's mean colour).")]
        public Texture2D regolithAlbedo;

        [Header("Main game (Ceti Beta Moon)")]
        [Tooltip("Adopt the game's own close-up moon (TonysMoonPlanetForgeHook.CloseUpRoot, already posed by the landed frame / airlock visit with local up = world +Y) instead of building a copy. Set by CetiBetaVoxelDigHost before this starts; this object's transform is the anchor (feet on the ground, up = +Y). The game owns gravity, camera, layers and the landing: nothing is posed, held or changed here except the moon material's shader (restored on destroy).")]
        public bool adoptGameCloseUp;

        // ---- state (read by the dig field / readout) ----
        public string Status { get; private set; } = "starting";
        public bool Ready { get; private set; }
        public float MoonRadiusMeters { get; private set; }
        public float SiteSpreadMeters { get; private set; }
        public Color GroundTint { get; private set; } = Color.white;
        public Vector3 AnchorDirLocal { get; private set; }
        /// <summary>Height (m) of the moon's real surface at the anchor above its undisplaced base sphere; the moon is posed so this surface point is at the origin.</summary>
        public float SurfaceAboveBaseMeters { get; private set; }
        public bool Landing { get; private set; }
        public float LandingWaitedSeconds { get; private set; }
        public bool GroundConfirmed { get; private set; }
        public bool ClipShaderOn { get; private set; }
        public SgtSphereLandscape Landscape => _landscape;
        public SgtPlanetHeightSource Heights => _heights;
        public PlanetaryLocalCollider LocalCollider => _local;
        public IPlayerRig Rig => _rig;
        /// <summary>Tinted runtime copy of <see cref="groundMaterial"/> (null until <see cref="Ready"/>).</summary>
        public Material GroundMaterialInstance => _matInstance;
        /// <summary>World position of the landing anchor (the moon's base sphere under it; digging is capped by distance from here).</summary>
        public Vector3 AnchorWorld => transform.position;
        /// <summary>Landscape world-per-local scale (1 in practice).</summary>
        public float MoonScale => _landscape != null ? Mathf.Max(1e-4f, _landscape.transform.lossyScale.x) : 1f;
        public Vector3 MoonCentreWorld => _landscape != null ? _landscape.transform.position : Vector3.zero;

        GameObject _moonParent, _root;
        SgtSphereLandscape _landscape;
        SgtPlanetHeightSource _heights;
        PlanetaryLocalCollider _local;
        Material _matInstance;
        IPlayerRig _rig;
        bool _holding = true;
        Vector3 _holdPos;
        FirstPersonController _fpc;
        float _gravityBefore; Vector3 _physGravityBefore; bool _gravitySet;
        Camera _cam; float _farBefore = -1f;
        int _picked = -1;
        Material _swappedMat; Shader _origShader; string[] _origKeywords;
        bool _settingsApplied;

        void Awake()
        {
            _holdPos = transform.TransformPoint(new Vector3(spawnOffset.x, 3f, spawnOffset.y));
        }

        void Update()
        {
            if (_rig == null) _rig = PlayerRigLocator.Find();
            if (adoptGameCloseUp) return;   // the game moves the player: never held here
            // Until the moon exists the player is held in the air at the spawn point (Teleport zeroes his fall speed).
            if (_holding && _rig != null) _rig.Teleport(_holdPos, Quaternion.Euler(0f, spawnYaw, 0f));
        }

        IEnumerator Start()
        {
            if (adoptGameCloseUp) { yield return Adopt(); yield break; }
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
            PoseMoon(dir, _landscape.Radius);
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

            // 3. Optionally move the anchor to the flattest nearby spot (one batch of samples), then pose the moon there once.
            if (pickFlattestNearby && searchCandidates > 1) dir = PickFlattest(dir);
            else SiteSpreadMeters = Spread(dir);
            // Pose the moon so the REAL surface under the anchor (not the undisplaced base sphere) is at the origin, where the player stands.
            double surfR = _heights.SampleSurfaceRadius(new double3(dir.x, dir.y, dir.z));
            if (!(surfR > _landscape.Radius * 0.5)) surfR = _landscape.Radius;
            SurfaceAboveBaseMeters = (float)(surfR - _landscape.Radius);
            PoseMoon(dir, (float)surfR);
            AnchorDirLocal = dir;
            Physics.SyncTransforms();

            // 4. The moon material gets the experimental clip shader copy (same properties and keywords; clips nothing until a pit exists).
            SwapClipShader();
            PrepareMaterial(dir);

            // 5. Simulated landing: nothing is built, the player just hangs in the air (held by Update) while the moon's rolling collider
            //    builds around him, like it does during the ship's descent in the game. Released only when ground is confirmed under him.
            Landing = true;
            Status = "landing: wait, building the walking collider...";
            float t0 = Time.unscaledTime, nextSync = 0f;
            bool warned = false;
            while (true)
            {
                LandingWaitedSeconds = Time.unscaledTime - t0;
                if (_rig == null) _rig = PlayerRigLocator.Find();
                if (_rig != null && !_settingsApplied)
                {
                    if (_local != null) _local.SetAnchor(PlanetaryLocalCollider.PlayerAnchor, _rig.Root);
                    ApplyPlayerSettings();
                    _settingsApplied = true;
                }
                if (_rig != null && LandingWaitedSeconds >= landingWindowSeconds)
                {
                    var spawn = transform.TransformPoint(new Vector3(spawnOffset.x, 0f, spawnOffset.y));
                    if (_local != null && LandingWaitedSeconds >= nextSync && !_local.Covers(spawn))
                    {
                        // Backstop: the window is over and no patch covers the spawn yet: build one synchronously (what the airlock exit does).
                        nextSync = LandingWaitedSeconds + 2f;
                        _local.EnsureGroundNow(spawn, PlanetaryLocalCollider.PlayerAnchor);
                        Physics.SyncTransforms();
                    }
                    if (GroundBelow(spawn + transform.up * 20f, -transform.up, 60f, out var hit) && Mathf.Abs(Vector3.Dot(hit - spawn, transform.up)) <= groundConfirmToleranceMeters)
                    {
                        _rig.Teleport(hit + transform.up * 0.08f, Quaternion.LookRotation(Vector3.ProjectOnPlane(Quaternion.Euler(0f, spawnYaw, 0f) * Vector3.forward, transform.up), transform.up));
                        GroundConfirmed = true;
                        break;
                    }
                    if (!warned && LandingWaitedSeconds > landingWindowSeconds + 20f)
                    {
                        warned = true;
                        Status = "landing: STILL WAITING for ground under the spawn point (player stays held)";
                        Debug.LogWarning("[VoxelPatch Moon] no walking collider under the spawn point " + LandingWaitedSeconds.ToString("0") + " s after Play start; the player stays held. " + (_local != null ? _local.DescribeCoverage(spawn) : "no PlanetaryLocalCollider"));
                    }
                }
                yield return null;
            }
            _holding = false;
            Landing = false;
            Ready = true;
            Status = "ready";
            Debug.Log("[VoxelPatch Moon] ground confirmed after " + LandingWaitedSeconds.ToString("0.0") + " s. " + Readout());
        }

        /// <summary>Main game: bind to the close-up moon the game already built and posed (local up = world +Y at the anchor = this transform).</summary>
        IEnumerator Adopt()
        {
            _holding = false;
            Status = "adopting the game's close-up moon...";
            _root = TonysMoonPlanetForgeHook.CloseUpRoot;
            if (_root == null) { Fail("no close-up moon to adopt"); yield break; }
            _landscape = _root.GetComponentInChildren<SgtSphereLandscape>();
            _heights = _root.GetComponentInChildren<SgtPlanetHeightSource>();
            _local = TonysMoonPlanetForgeHook.LocalCollider != null ? TonysMoonPlanetForgeHook.LocalCollider : _root.GetComponentInChildren<PlanetaryLocalCollider>();
            if (_landscape == null || _heights == null || _local == null) { Fail("close-up has no SGT landscape / height source / rolling collider"); yield break; }
            MoonRadiusMeters = _landscape.Radius * MoonScale;
            float giveUp = Time.realtimeSinceStartup + 30f;
            while (!_heights.IsReady || !_local.Ready)
            {
                if (Time.realtimeSinceStartup > giveUp) { Fail("the close-up moon was not ready within 30 s"); yield break; }
                yield return null;
            }
            var dir = _landscape.transform.InverseTransformPoint(transform.position).normalized;
            AnchorDirLocal = dir;
            double surfR = _heights.SampleSurfaceRadius(new double3(dir.x, dir.y, dir.z));
            SurfaceAboveBaseMeters = surfR > _landscape.Radius * 0.5 ? (float)(surfR - _landscape.Radius) : 0f;
            // Ceti polish A (11 Dec 2026): in the Editor the swap makes the moon draw shader variants that were never compiled, and while
            // they compile Unity draws nothing for them (moon missing, stars below, on ship exit). Ask for those passes asynchronously on a
            // proxy copy while the moon keeps its own (compiled) shader, and swap only once they are compiled (or after a wait cap).
            yield return WaitClipShaderCompiled();
            if (_landscape == null || _root == null) { Fail("the close-up moon went away while its clip shader compiled"); yield break; }
            SwapClipShader();
            PrepareMaterial(dir);
            _rig = PlayerRigLocator.Find();
            GroundConfirmed = true;   // the game confirmed ground before the player walked out (airlock exit / ramp)
            Ready = true;
            Status = "ready (game close-up)";
            Debug.Log("[VoxelPatch Moon] adopted the game's close-up moon. " + Readout());
        }

        void Fail(string why)
        {
            Status = "FAILED: " + why;
            _holding = false;
            Debug.LogWarning("[VoxelPatch Moon] " + Status);
        }

        /// <summary>Editor: async-compile the clip shader passes of a proxy copy of the moon material (same properties / keywords as the
        /// swap) and wait until they are compiled, the compiler goes idle, or <see cref="ClipCompileWaitCapSeconds"/>. Build: returns at once.</summary>
        const float ClipCompileWaitCapSeconds = 40f;
        Material _clipProxy;

        IEnumerator WaitClipShaderCompiled()
        {
#if UNITY_EDITOR
            var sh = landscapeClipShader != null ? landscapeClipShader : Shader.Find("Xenoarch/Experimental/Landscape Close-Up Detail DigClip");
            var src = _landscape != null ? _landscape.Material : null;
            if (sh == null || !sh.isSupported || src == null || src.shader == sh) yield break;
            _clipProxy = new Material(src) { name = "Ceti Beta moon clip shader prewarm (proxy)", hideFlags = HideFlags.DontSave };
            var keywords = src.shaderKeywords;
            _clipProxy.shader = sh;
            _clipProxy.shaderKeywords = keywords;
            _clipProxy.EnableKeyword("_SGT_SHAPE_SPHERE");
            float t0 = Time.realtimeSinceStartup;
            int requested = 0;
            for (int i = 0; i < _clipProxy.passCount; i++)
            {
                if (UnityEditor.ShaderUtil.IsPassCompiled(_clipProxy, i)) continue;
                UnityEditor.ShaderUtil.CompilePass(_clipProxy, i, false);
                requested++;
                yield return null;
            }
            if (requested > 0)
            {
                yield return null;
                while (Time.realtimeSinceStartup - t0 < ClipCompileWaitCapSeconds)
                {
                    bool pending = false;
                    for (int i = 0; i < _clipProxy.passCount; i++)
                        if (!UnityEditor.ShaderUtil.IsPassCompiled(_clipProxy, i)) { pending = true; break; }
                    if (!pending) break;
                    yield return null;
                }
            }
            Debug.Log($"[VoxelPatch Moon] clip shader prewarm before the swap: {requested} pass(es) requested, {Time.realtimeSinceStartup - t0:0.0} s waited.");
            Destroy(_clipProxy);
            _clipProxy = null;
#else
            yield break;
#endif
        }

        void SwapClipShader()
        {
            var sh = landscapeClipShader != null ? landscapeClipShader : Shader.Find("Xenoarch/Experimental/Landscape Close-Up Detail DigClip");
            var m = _landscape.Material;
            if (sh == null || !sh.isSupported || m == null)
            {
                Debug.LogWarning("[VoxelPatch Moon] moon clip shader not available: the moon surface will show over dug pits.");
                return;
            }
            var keywords = m.shaderKeywords;
            if (adoptGameCloseUp) { _swappedMat = m; _origShader = m.shader; _origKeywords = keywords; }   // the game's own material: put it back on destroy
            m.shader = sh;
            m.shaderKeywords = keywords;
            m.EnableKeyword("_SGT_SHAPE_SPHERE");
            ClipShaderOn = true;
        }

        /// <summary>Pose the moon so the point at <paramref name="radiusLocal"/> along <paramref name="dirLocal"/> sits at this object's origin with the moon's local up on +Y.</summary>
        void PoseMoon(Vector3 dirLocal, float radiusLocal)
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
            Vector3 basePoint = lt.TransformPoint(dirLocal * radiusLocal);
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

        float Spread(Vector3 dirLocal) => SpreadOf(new[] { dirLocal })[0];

        /// <summary>Height spread (m) over a 5 x 5 grid covering the search footprint around each centre.</summary>
        float[] SpreadOf(Vector3[] centres)
        {
            float half = searchFootprintMeters * 0.5f;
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

        readonly RaycastHit[] _hits = new RaycastHit[32];

        /// <summary>Nearest ground hit along the ray, ignoring the player's own colliders (he is held in the air above the spawn point).</summary>
        public bool GroundBelow(Vector3 from, Vector3 dir, float dist, out Vector3 point)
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
                _fpc.gravity = g; Physics.gravity = -transform.up * g;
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
            if (groundMaterial == null) return;
            _matInstance = new Material(groundMaterial) { name = groundMaterial.name + " (moon tint, runtime)", hideFlags = HideFlags.DontSave };
            if (!tintFromMoon) return;
            try
            {
                var albedo = TonysMoonPlanetForgeHook.LoadMoonAlbedo != null ? TonysMoonPlanetForgeHook.LoadMoonAlbedo() : null;
                if (albedo == null || regolithAlbedo == null) return;
                // Same equirectangular UV the close-up uses for the macro map (landscape-local direction).
                float u = Mathf.Atan2(dirLocal.z, dirLocal.x) / (Mathf.PI * 2f) + 0.5f;
                float v = Mathf.Asin(Mathf.Clamp(dirLocal.y, -1f, 1f)) / Mathf.PI + 0.5f;
                var macroCentre = new Vector2(u, v);
                var macroSize = new Vector2(6f / albedo.width, 6f / albedo.height);
                var regolithCentre = new Vector2(0.5f, 0.5f);
                if (adoptGameCloseUp)
                {
                    if (!SystemInfo.supportsAsyncGPUReadback) return;
                    var material = _matInstance;
                    RequestAverageColour(albedo, macroCentre, macroSize, macro =>
                    {
                        if (this == null || material == null || !macro.HasValue) return;
                        RequestAverageColour(regolithAlbedo, regolithCentre, Vector2.one, mean =>
                        {
                            if (this != null && material != null && mean.HasValue)
                                ApplyGroundTint(material, macro.Value, mean.Value);
                        });
                    });
                    return;
                }
                ApplyGroundTint(_matInstance, AverageColour(albedo, macroCentre, macroSize), AverageColour(regolithAlbedo, regolithCentre, Vector2.one));
            }
            catch (System.Exception e) { Debug.LogWarning("[VoxelPatch Moon] ground tint skipped: " + e.Message); }
        }

        void ApplyGroundTint(Material material, Color macro, Color mean)
        {
            var tint = new Color(Ratio(macro.r, mean.r), Ratio(macro.g, mean.g), Ratio(macro.b, mean.b), 1f);
            GroundTint = Color.Lerp(Color.white, tint, tintStrength);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", material.GetColor("_BaseColor") * GroundTint);
        }

        static void RequestAverageColour(Texture source, Vector2 centre, Vector2 size, System.Action<Color?> complete)
        {
            var rt = RenderTexture.GetTemporary(8, 8, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var previous = RenderTexture.active;
            try
            {
                Graphics.Blit(source, rt, size, centre - size * 0.5f);
                UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32, request =>
                {
                    Color? result = null;
                    try
                    {
                        if (!request.hasError)
                        {
                            var pixels = request.GetData<Color32>();
                            var sum = Color.clear;
                            foreach (var pixel in pixels) sum += (Color)pixel;
                            if (pixels.Length > 0) result = sum / pixels.Length;
                        }
                    }
                    finally { RenderTexture.ReleaseTemporary(rt); }
                    complete(result);
                });
            }
            catch
            {
                RenderTexture.ReleaseTemporary(rt);
            }
            finally { RenderTexture.active = previous; }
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

        readonly StringBuilder _sb = new StringBuilder(256);

        public string Readout()
        {
            _sb.Clear();
            _sb.Append("Tony's Moon copy: ").Append(Status);
            if (MoonRadiusMeters > 0f) _sb.Append("   radius ").Append((MoonRadiusMeters / 1000f).ToString("0.0")).Append(" km");
            if (Ready || AnchorDirLocal != Vector3.zero)
            {
                if (adoptGameCloseUp)
                    _sb.Append("   touchdown lat ").Append(TonysMoonLanding.LandingLatitude.ToString("0.00"))
                        .Append(" lon ").Append(TonysMoonLanding.LandingLongitude.ToString("0.00"));
                else
                    _sb.Append("   anchor lat ").Append(latitude.ToString("0.0")).Append(" lon ").Append(longitude.ToString("0.0"));
                if (_picked > 0) _sb.Append(" (flattest of ").Append(searchCandidates).Append(" nearby, #").Append(_picked).Append(')');
                _sb.Append(", relief over 32 m ").Append(SiteSpreadMeters.ToString("0.0")).Append(" m");
            }
            if (Landing) _sb.Append("   WAIT ").Append(LandingWaitedSeconds.ToString("0.0")).Append(" s (landing window ").Append(landingWindowSeconds.ToString("0.0")).Append(" s, then ground must be confirmed)");
            if (Ready)
            {
                _sb.Append("   surface ").Append(SurfaceAboveBaseMeters.ToString("0.0")).Append(" m above base sphere at the anchor");
                _sb.Append("   moon clip shader ").Append(ClipShaderOn ? "on" : "MISSING");
                if (_gravitySet) _sb.Append("   gravity ").Append((-Physics.gravity.y).ToString("0.00")).Append(" m/s2");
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
            if (_clipProxy != null) { Destroy(_clipProxy); _clipProxy = null; }
            if (_swappedMat != null && _origShader != null) { _swappedMat.shader = _origShader; _swappedMat.shaderKeywords = _origKeywords; }
            if (_moonParent != null) Destroy(_moonParent);
            if (_matInstance != null) Destroy(_matInstance);
        }
    }
}
