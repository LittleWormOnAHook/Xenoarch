using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.SpaceFlight;
using SpaceGraphicsToolkit.Landscape;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>Marks temporary planetary excavation roots for editor cleanup on any generated body.</summary>
    public sealed class PlanetaryExcavationTransient : MonoBehaviour { }
    /// <summary>
    /// Ceti Beta Moon (11 Dec 2026, main-game step 3): runs the hybrid voxel dig field (VoxelPatchMoonDigField) on the game's own close-up moon
    /// in Ship_Starter. Nothing is placed in a scene: a hidden host (made at boot) watches the landing state and spawns / removes two runtime
    /// objects, a <see cref="VoxelPatchMoonSite"/> in adopt mode (it adopts <see cref="TonysMoonPlanetForgeHook.CloseUpRoot"/> instead of building
    /// a copy, anchored at the player's feet) and the dig field bound to it.
    /// <list type="bullet">
    /// <item>Live when the player is on foot on the moon (airlock visit, or off the ship in the landed frame). The moon's frame is already posed
    /// by the game (local up = world +Y), so gravity, camera, layers, the walking collider and the ground probe stay the game's.</item>
    /// <item>The field is only switched off (kept, so pits stay) while the player is aboard or the helm is in F2 3P.</item>
    /// <item>Removed (pits, cutouts, LOD observers, FX, clip shader all restored) when the landed state ends (takeoff, shuttle recall), the close-up
    /// is swapped out, or the moon's pose in the world changes (airlock visit re-aligning it): pits are runtime only, they are not saved yet.</item>
    /// <item>Digger is suppressed for the time (<see cref="TonysMoonDiggerHook.Suppressed"/>) so the two never fight.</item>
    /// </list>
    /// No test-scene scaffolding is used (no test ship / vehicles / vendor / loadout / menu button). The test moon scene is untouched: this host does
    /// nothing there because the landing state never starts.
    /// </summary>
    public sealed class CetiBetaVoxelDigHost : MonoBehaviour
    {
        public static CetiBetaVoxelDigHost Instance { get; private set; }
        /// <summary>The voxel dig field currently exists on the landed moon.</summary>
        public static bool Active => Instance != null && Instance._field != null;
        /// <summary>The adopted site (anchor, landscape, heights, collider) while <see cref="Active"/>, else null. Step 4 (buried objects, LiDAR) reads it.</summary>
        public static VoxelPatchMoonSite Site => Instance != null ? Instance._site : null;
        public static VoxelPatchMoonDigField Field => Instance != null ? Instance._field : null;
        /// <summary>Step 4: buried ores / artifacts / ruins and the moon's live LiDAR 6 provider while <see cref="Active"/>, else null.</summary>
        public static CetiBetaBuriedField Buried => Instance != null ? Instance._buried : null;
        CetiBetaBuriedField _buried;

        const string AssetFolder = "Assets/_Project/Experimental/VoxelPatch";

        GameObject _siteGo, _fieldGo, _root;
        VoxelPatchMoonSite _site;
        VoxelPatchMoonDigField _field;
        Transform _landT;
        Vector3 _landPos; Quaternion _landRot;
        float _nextTry, _spawnedAt;
        const float StablePoseSeconds = 0.5f;
        Transform _settlingLandscape;
        Vector3 _settlingPosition;
        Quaternion _settlingRotation;
        float _stableSince;
        bool _noMaterialWarned;
        bool _exteriorSuspended;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Instance = null; TonysMoonDiggerHook.Suppressed = false; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (Instance != null) return;
            var go = new GameObject("[Ceti Beta Voxel Dig Host]") { hideFlags = HideFlags.HideAndDontSave };
            go.AddComponent<PlanetaryExcavationTransient>();
            DontDestroyOnLoad(go);
            go.AddComponent<CetiBetaVoxelDigHost>();
        }

        void Awake() { Instance = this; }
        void OnEnable() => UnityEngine.SceneManagement.SceneManager.activeSceneChanged += OnSceneChanged;
        void OnDisable() => UnityEngine.SceneManagement.SceneManager.activeSceneChanged -= OnSceneChanged;
        void OnSceneChanged(UnityEngine.SceneManagement.Scene oldScene, UnityEngine.SceneManagement.Scene newScene)
        {
            if (newScene.name == DMI.Xenoarch.Core.SceneNames.MainMenu) Teardown("returned to main menu");
        }
        void OnDestroy() { if (Instance == this) { Teardown("host destroyed"); Instance = null; } }

        void Update()
        {
            bool landed = TonysMoonLanding.AnyTouchedDown && (TonysMoonLandedFrame.IsActive || TonysMoonVisit.IsActive);
            if (_siteGo == null)
            {
                if (!landed || TonysMoonLanding.IsDescending)
                {
                    _settlingLandscape = null;
                    return;
                }
                // Ceti polish A (11 Dec 2026): once landed (player still aboard) anchor the site under the ship's gear and prewarm the pit
                // (Mega Lit DigClip) shader then, so neither the site anchor nor the first compile happens at the moment of ship exit.
                if (Time.unscaledTime >= _nextTry && LandingPoseReady())
                {
                    TrySpawn();
                }
                return;
            }
            var close = TonysMoonPlanetForgeHook.CloseUpRoot;
            if (!landed) { Teardown("landing ended (takeoff or recall)"); return; }
            if (close == null || close != _root) { Teardown("close-up moon swapped out"); return; }
            if (!TonysMoonLandedFrame.IsAttached && !TonysMoonVisit.IsActive)
            {
                if (!_exteriorSuspended)
                {
                    _exteriorSuspended = true;
                    _field.SuspendForExteriorView();
                }
                return;
            }
            if (_landT == null || (_landT.position - _landPos).sqrMagnitude > 0.01f || Quaternion.Angle(_landT.rotation, _landRot) > 0.1f)
            {
                Teardown("the moon was re-posed in the world (pits would be misaligned)");
                _nextTry = Time.unscaledTime + 1f;
                return;
            }
            if (_exteriorSuspended)
            {
                _exteriorSuspended = false;
                Debug.Log("[CetiBeta Voxel] kept the dig field across the landed view switch.");
            }
            if (!_site.Ready && Time.unscaledTime - _spawnedAt > 45f)
            {
                Debug.LogWarning("[CetiBeta Voxel] the moon site did not become ready in 45 s (" + _site.Status + "); voxel digging is off for now.");
                Teardown("adopt timeout");
                _nextTry = Time.unscaledTime + 30f;
                return;
            }
            // On foot on the moon = digging on; aboard or helm 3P = off (pits stay, nothing ticks).
            bool on = TonysMoonLanding.IsOnSurface && (TonysMoonVisit.IsActive || TonysMoonLandedFrame.IsAttached);
            if (_field != null) _field.AllowDigging = on;
        }

        bool LandingPoseReady()
        {
            var root = TonysMoonPlanetForgeHook.CloseUpRoot;
            if ((!TonysMoonVisit.IsActive && !TonysMoonLandedFrame.IsGroundSeated) || root == null)
            {
                _settlingLandscape = null;
                return false;
            }

            var landscape = root.GetComponentInChildren<SgtSphereLandscape>();
            if (landscape == null)
            {
                _settlingLandscape = null;
                return false;
            }
            var pose = landscape.transform;
            float now = Time.unscaledTime;
            if (_settlingLandscape != pose || (pose.position - _settlingPosition).sqrMagnitude > 0.0004f ||
                Quaternion.Angle(pose.rotation, _settlingRotation) > 0.02f)
            {
                _settlingLandscape = pose;
                _settlingPosition = pose.position;
                _settlingRotation = pose.rotation;
                _stableSince = now;
                return false;
            }
            return now - _stableSince >= StablePoseSeconds;
        }

        void TrySpawn()
        {
            double start = Time.realtimeSinceStartupAsDouble;
            _nextTry = Time.unscaledTime + 0.5f;
            var close = TonysMoonPlanetForgeHook.CloseUpRoot;
            var rig = PlayerRigLocator.Find();
            if (close == null || rig == null || rig.Root == null) return;
            if (FindAnyObjectByType<VoxelPatchMoonSite>() != null) return;   // another site (the test moon scene) already owns the field
            var land = close.GetComponentInChildren<SgtSphereLandscape>();
            if (land == null) return;

            var feet = rig.Root.position;
            var cc = rig.Root.GetComponent<CharacterController>();
            if (cc != null) feet = rig.Root.TransformPoint(cc.center) - Vector3.up * (cc.height * 0.5f * Mathf.Abs(rig.Root.lossyScale.y));

            _siteGo = new GameObject("[Ceti Beta Voxel Site]") { hideFlags = HideFlags.DontSave };
            _siteGo.AddComponent<PlanetaryExcavationTransient>();
            _siteGo.SetActive(false);
            if (!TonysMoonLanding.IsOnSurface && TryGearAnchor(out var gear)) feet = gear;   // spawned while still aboard: anchor under the ship, not the cabin
            _siteGo.transform.SetPositionAndRotation(feet, Quaternion.Euler(0f, rig.Root.eulerAngles.y, 0f));
            _site = _siteGo.AddComponent<VoxelPatchMoonSite>();
            _site.adoptGameCloseUp = true;
            AssignAssets(_site);
            if (_site.groundMaterial == null)
            {
                if (!_noMaterialWarned) Debug.LogWarning("[CetiBeta Voxel] pit ground material / shader not found: voxel digging is unavailable in this build.");
                _noMaterialWarned = true;
                Destroy(_siteGo); _siteGo = null; _site = null;
                _nextTry = Time.unscaledTime + 60f;
                return;
            }
            _fieldGo = new GameObject("[Ceti Beta Voxel Dig Field]") { hideFlags = HideFlags.DontSave };
            _fieldGo.AddComponent<PlanetaryExcavationTransient>();
            _fieldGo.SetActive(false);
            _field = _fieldGo.AddComponent<VoxelPatchMoonDigField>();
            _field.site = _site;
            // Match the stable height source used for the buried finds and rolling ground collider.
            _field.seedFromRenderedMoon = false;
            // Give the fade a wider strip of level voxel mesh before the visual sink begins.
            _field.rimBandCells = 1f;
            _field.rimShowDilateCells = 4f;
            _field.rimTuckMeters = 0f;
            _field.rimHideMarginCells = 2f;
            _field.rimHideMeters = 0.12f;
            _field.lodSettleProbeRadius = 4f;
            _field.AllowDigging = TonysMoonLanding.IsOnSurface;
            _field.grantAllTools = false;   // the real inventory and hotbar are used: no test loadout, test ship or vendor
            _field.showReadout = false;     // no debug overlay
            _siteGo.SetActive(true);
            _fieldGo.SetActive(true);
            _buried = CetiBetaBuriedField.Create(_site, _field);   // step 4: buried objects + LiDAR provider (spawns once the site is ready)

            _root = close; _landT = land.transform; _landPos = _landT.position; _landRot = _landT.rotation;
            _spawnedAt = Time.unscaledTime;
            TonysMoonDiggerHook.Suppressed = true;
            Debug.Log($"[CetiBeta Voxel] hybrid voxel dig field started after a stable landing pose (anchor {feet.ToString("0.0")}, setup {(Time.realtimeSinceStartupAsDouble - start) * 1000.0:0.0} ms); Digger is suppressed.");
        }

        /// <summary>Ship's gear contact point in world space (landed frame contact), so the dig anchor sits on the moon under the ship.</summary>
        static bool TryGearAnchor(out Vector3 anchor)
        {
            anchor = default;
            var f = TonysMoonLandedFrame.Instance;
            if (f == null || !TonysMoonLandedFrame.IsAttached) return false;
            var contact = TonysMoonLandedFrame.ShipContactWorld;
            var up = TonysMoonLandedFrame.UpWorld.normalized;
            var local = TonysMoonPlanetForgeHook.LocalCollider;
            if (local != null && local.Ready && local.RaycastPatches(new Ray(contact + up * 60f, -up), 160f, out var hit)) contact = hit.point;
            anchor = contact;
            return true;
        }

        static void AssignAssets(VoxelPatchMoonSite site)
        {
#if UNITY_EDITOR
            site.groundMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(AssetFolder + "/Scenes/VoxelPatch_Moon_DigGround.mat");
            site.landscapeClipShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(AssetFolder + "/Moon/Shaders/XA_LandscapeCloseUpDetail_DigClip.shader");
            site.regolithAlbedo = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/_Project/Art/Terrain/SolPBR/Moon_Regolith/Moon_Regolith_Albedo.jpg");
#endif
            if (site.groundMaterial == null)
            {
                var sh = Shader.Find("Xenoarch/Experimental/Mega Lit DigClip");
                if (sh != null) site.groundMaterial = new Material(sh) { name = "Ceti Beta pit ground (runtime)", hideFlags = HideFlags.DontSave };
            }
        }

        void Teardown(string why)
        {
            if (_siteGo == null && _fieldGo == null) return;
            if (_buried != null) Destroy(_buried.gameObject);   // buried objects + LiDAR provider (unregisters) go first
            _buried = null;
            if (_fieldGo != null) Destroy(_fieldGo);   // first: removes pits, cutouts, LOD observers, FX
            if (_siteGo != null) Destroy(_siteGo);     // then restores the moon's own shader
            _fieldGo = _siteGo = null; _field = null; _site = null; _root = null; _landT = null;
            _settlingLandscape = null;
            _exteriorSuspended = false;
            TonysMoonDiggerHook.Suppressed = false;
            Debug.Log("[CetiBeta Voxel] hybrid voxel dig field removed: " + why + ".");
        }
    }
}
