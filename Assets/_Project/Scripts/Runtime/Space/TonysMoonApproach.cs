using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Far-small / near-large swap for Tony's Moon. The system-map impostor stays at the cheap planetScale size.
    /// When the ship enters the approach shell, a large close-up sphere (Planet Forge when the binder is present,
    /// otherwise a high-segment SpacePlanetMesh) replaces it, hidden by the light airless entry effect.
    /// Listed lore radius stays 280 km; the close-up flight radius is <see cref="SpaceFlightSettings.ApproachScaleSettings.closeUpRadiusKm"/>.
    /// </summary>
    public sealed class TonysMoonApproach : MonoBehaviour
    {
        public static TonysMoonApproach Instance { get; private set; }
        public static bool IsClose { get; private set; }
        public static string CloseUpSource { get; private set; }

        public static float CloseUpRadiusMeters
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float km = s != null && s.approachScale != null ? s.approachScale.closeUpRadiusKm : 500f;
                return Mathf.Max(1000f, km * 1000f);
            }
        }

        public static float ApproachShellAltitudeMeters
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float km = s != null && s.approachScale != null ? s.approachScale.approachShellAltitudeKm : 25f;
                return Mathf.Max(1000f, km * 1000f);
            }
        }

        /// <summary>Centre-distance at which the far impostor swaps to the close-up sphere (close-up radius + surface altitude).</summary>
        public static float ApproachShellMeters => CloseUpRadiusMeters + ApproachShellAltitudeMeters;

        /// <summary>Leave the close-up shell (and play the exit cue) once altitude exceeds this. Slightly above the entry altitude so the swap does not flicker.</summary>
        public static float ApproachExitAltitudeMeters => ApproachShellAltitudeMeters * 1.25f;

        static float _capFrom, _capUntil, _capBlend;

        /// <summary>Ion speed cap (m/s) inside the close-up shell. 0 = no extra cap (open space). During entry this ramps down from space speed to planetary cruise.</summary>
        public static float IonSpeedLimit
        {
            get
            {
                if (!IsClose) return 0f;
                var s = SpaceFlightSettings.Active;
                float cruise = s != null && s.approachScale != null ? s.approachScale.planetaryCruiseSpeed : 80f;
                cruise = Mathf.Max(10f, cruise);
                if (_capBlend > 0.01f && Time.time < _capUntil)
                {
                    float u = 1f - Mathf.Clamp01((_capUntil - Time.time) / _capBlend);
                    return Mathf.Lerp(_capFrom, cruise, Mathf.SmoothStep(0f, 1f, u));
                }
                return cruise;
            }
        }

        static void BeginSpeedBlend(float fromSpeed, float seconds)
        {
            var s = SpaceFlightSettings.Active;
            float cruise = s != null && s.approachScale != null ? s.approachScale.planetaryCruiseSpeed : 80f;
            cruise = Mathf.Max(10f, cruise);
            _capFrom = Mathf.Max(fromSpeed, cruise);
            _capBlend = Mathf.Max(0.4f, seconds);
            _capUntil = Time.time + _capBlend;
        }

        static void ClearSpeedBlend()
        {
            _capFrom = _capUntil = _capBlend = 0f;
        }

        static DMI.Xenoarch.Galaxy.CelestialBodyDefinition BodyDef()
        {
            var x = DMI.Xenoarch.Core.XenoarchRuntime.Session?.Exploration;
            return x != null && x.Galaxy != null ? x.Galaxy.FindBody(TonysMoonIds.BodyId) : null;
        }

        static float EntryDuration
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                return s != null && s.approachScale != null ? Mathf.Max(1f, s.approachScale.entryDurationSeconds) : 5f;
            }
        }

        static float ExitDuration
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                return s != null && s.approachScale != null ? Mathf.Max(0.4f, s.approachScale.exitDurationSeconds) : 1.4f;
            }
        }

        public static float SublightDropAltitudeMeters
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float km = s != null && s.approachScale != null ? s.approachScale.dropAltitudeKm : 80f;
                float alt = Mathf.Max(2000f, km * 1000f);
                return Mathf.Max(alt, ApproachShellAltitudeMeters + 10000f);
            }
        }

        /// <summary>Radius used for drop, park, and landing math. Tony's Moon always uses the close-up radius so arrival is sized for the large sphere.</summary>
        public static float NavigationRadius(string bodyId, float farRadius)
        {
            if (!TonysMoonIds.IsBody(bodyId)) return farRadius;
            return CloseUpRadiusMeters;
        }

        public static float NavigationRadius(SpaceAnchor a)
        {
            if (a == null) return 0f;
            return NavigationRadius(a.id, a.radius);
        }

        /// <summary>Max drive drop-out altitude (metres): 0.1 AU, and never inside the close-up entry shell.</summary>
        public static float DriveDropAltitudeMeters
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float au = s != null ? s.scale.metersPerAU : 2000000f;
                float cap = Mathf.Max(1000f, 0.1f * au); // 0.1 AU
                float floor = ApproachShellAltitudeMeters + 10000f; // stay outside the 25 km entry veil
                float want = TonysMoonIds.IsBody(TonysMoonIds.BodyId) ? SublightDropAltitudeMeters : cap;
                return Mathf.Clamp(want, floor, cap);
            }
        }

        public static float SublightDropDistance(string bodyId, float farRadius, SpaceFlightSettings s)
        {
            float r = NavigationRadius(bodyId, farRadius);
            float au = s != null ? s.scale.metersPerAU : 2000000f;
            float cap = Mathf.Max(1000f, 0.1f * au);
            if (TonysMoonIds.IsBody(bodyId))
                return r + DriveDropAltitudeMeters;
            // Cap large planets (r * 6 radii can be several AU) so drop-out is at most 0.1 AU from the surface.
            float byRadii = r * (s != null ? s.sublight.dropRadiusBodyRadii : 6f);
            return Mathf.Min(byRadii, r + cap);
        }

        public static float SublightDropDistance(SpaceAnchor a, SpaceFlightSettings s)
        {
            if (a == null) return 0f;
            return SublightDropDistance(a.id, a.radius, s);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (Instance != null) return;
            var host = SpaceFlightDirector.Instance != null
                ? SpaceFlightDirector.Instance.gameObject
                : new GameObject("[Tony's Moon Approach]");
            if (host.GetComponent<TonysMoonApproach>() == null)
                host.AddComponent<TonysMoonApproach>();
        }

        SpaceAnchor _anchor;
        GameObject _closeRoot;
        CloseUpFollower _follower;
        float _farRadius = -1f;
        bool _swapFx;
        Renderer[] _farRenderers;
        bool[] _farWasEnabled;
        Behaviour[] _farLods;
        bool[] _farLodWasEnabled;

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        void OnDisable()
        {
            if (IsClose) RestoreFar(playFx: false);
            if (Instance == this) Instance = null;
        }

        void LateUpdate()
        {
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Builder == null || d.Origin == null) return;
            if (!d.Builder.Bodies.TryGetValue(TonysMoonIds.BodyId, out var a) || a == null)
            {
                if (IsClose) RestoreFar(playFx: false);
                return;
            }
            _anchor = a;
            double dist = SpaceVector3d.Distance(d.Origin.Focus, a.position);
            double alt = dist - CloseUpRadiusMeters;
            if (!IsClose && dist <= ApproachShellMeters) EnterClose();
            else if (IsClose && alt > ApproachExitAltitudeMeters) RestoreFar(playFx: true);
        }

        public void EnsureClose(bool playFx = true)
        {
            if (!IsClose) EnterClose(playFx);
        }

        void EnterClose(bool playFx = true)
        {
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Builder == null) return;
            if (_anchor == null && d.Builder.Bodies.TryGetValue(TonysMoonIds.BodyId, out var a)) _anchor = a;
            if (_anchor == null) return;

            IsClose = true;
            if (_farRadius < 0f) _farRadius = _anchor.radius;
            _anchor.radius = CloseUpRadiusMeters;
            HideFar(true);

            var parent = d.Builder.transform;
            _closeRoot = TryCreatePlanetForge(parent, CloseUpRadiusMeters);
            if (_closeRoot == null) _closeRoot = CreateFallbackMesh(parent, CloseUpRadiusMeters);
            if (_closeRoot == null)
            {
                Debug.LogWarning("[Xenoarch] Tony's Moon: close-up sphere could not be created. Keeping the far impostor.");
                HideFar(false);
                _anchor.radius = _farRadius;
                IsClose = false;
                CloseUpSource = "failed";
                return;
            }
            _closeRoot.name = "Tony's Moon Close-Up";
            _follower = _closeRoot.GetComponent<CloseUpFollower>();
            if (_follower == null) _follower = _closeRoot.AddComponent<CloseUpFollower>();
            _follower.body = _anchor;

            // Landing must never replay the entry veil. Mark the swap consumed even when playFx is false.
            if (!_swapFx)
            {
                _swapFx = true;
                if (playFx)
                {
                    float dur = EntryDuration;
                    var fx = TonysMoonEntryFx.Instance;
                    var look = AtmosphereEntryCatalog.ForBody(BodyDef());
                    if (fx != null) StartCoroutine(fx.Play(look, dur));
                    var p = d.Pilot;
                    BeginSpeedBlend(p != null ? p.Speed : 0f, dur);
                }
                else ClearSpeedBlend();
            }
            Debug.Log($"[Xenoarch] Tony's Moon: swapped to close-up ({CloseUpSource}, radius {CloseUpRadiusMeters:0} m).");
        }

        void RestoreFar(bool playFx)
        {
            if (_closeRoot != null)
            {
                Destroy(_closeRoot);
                _closeRoot = null;
                _follower = null;
            }
            HideFar(false);
            if (_anchor != null && _farRadius > 0f) _anchor.radius = _farRadius;
            _farRadius = -1f;
            IsClose = false;
            CloseUpSource = null;
            ClearSpeedBlend();
            if (playFx)
            {
                var fx = TonysMoonEntryFx.Instance;
                var look = AtmosphereEntryCatalog.ExitForBody(BodyDef());
                if (fx != null) StartCoroutine(fx.PlayExit(look, ExitDuration));
            }
            _swapFx = false;
        }

        GameObject TryCreatePlanetForge(Transform parent, float radius)
        {
            if (!TonysMoonPlanetForgeHook.Ready) return null;
            try
            {
                var go = TonysMoonPlanetForgeHook.Create(parent, radius);
                if (go != null) { CloseUpSource = "planet-forge"; return go; }
                if (!string.IsNullOrEmpty(TonysMoonPlanetForgeHook.LastError))
                    Debug.LogWarning("[Xenoarch] Tony's Moon Planet Forge: " + TonysMoonPlanetForgeHook.LastError);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Xenoarch] Tony's Moon Planet Forge failed: " + e.Message);
            }
            return null;
        }

        GameObject CreateFallbackMesh(Transform parent, float radius)
        {
            var go = new GameObject("Tony's Moon Close-Up (mesh fallback)");
            go.layer = parent != null ? parent.gameObject.layer : 0;
            go.transform.SetParent(parent, false);
            var sphere = new GameObject("Sphere");
            sphere.layer = go.layer;
            sphere.transform.SetParent(go.transform, false);
            sphere.transform.localScale = Vector3.one * (radius * 2f);
            var mf = sphere.AddComponent<MeshFilter>();
            mf.sharedMesh = SpacePlanetMesh.Get(384);
            var mr = sphere.AddComponent<MeshRenderer>();
            mr.sharedMaterial = FarMaterial() ?? BodyFallbackMaterial();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            CloseUpSource = "mesh-fallback";
            return go;
        }

        Material FarMaterial()
        {
            if (_anchor == null) return null;
            var mr = _anchor.GetComponentInChildren<MeshRenderer>(true);
            return mr != null ? mr.sharedMaterial : null;
        }

        static Material BodyFallbackMaterial()
        {
            var m = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Sprites/Default"));
            m.name = "Tony's Moon Close-Up (fallback)";
            m.color = new Color(0.72f, 0.62f, 0.52f, 1f);
            m.hideFlags = HideFlags.HideAndDontSave;
            return m;
        }

        void HideFar(bool hide)
        {
            if (_anchor == null) return;
            if (hide)
            {
                _farRenderers = _anchor.GetComponentsInChildren<Renderer>(true);
                _farWasEnabled = new bool[_farRenderers.Length];
                for (int i = 0; i < _farRenderers.Length; i++)
                {
                    _farWasEnabled[i] = _farRenderers[i] != null && _farRenderers[i].enabled;
                    if (_farRenderers[i] != null) _farRenderers[i].enabled = false;
                }
                _farLods = _anchor.GetComponentsInChildren<SpacePlanetLod>(true);
                _farLodWasEnabled = new bool[_farLods.Length];
                for (int i = 0; i < _farLods.Length; i++)
                {
                    _farLodWasEnabled[i] = _farLods[i] != null && _farLods[i].enabled;
                    if (_farLods[i] != null) _farLods[i].enabled = false;
                }
            }
            else
            {
                if (_farRenderers != null)
                {
                    for (int i = 0; i < _farRenderers.Length; i++)
                    {
                        if (_farRenderers[i] != null) _farRenderers[i].enabled = _farWasEnabled != null && i < _farWasEnabled.Length && _farWasEnabled[i];
                    }
                }
                if (_farLods != null)
                {
                    for (int i = 0; i < _farLods.Length; i++)
                    {
                        if (_farLods[i] != null) _farLods[i].enabled = _farLodWasEnabled != null && i < _farLodWasEnabled.Length && _farLodWasEnabled[i];
                    }
                }
                _farRenderers = null;
                _farWasEnabled = null;
                _farLods = null;
                _farLodWasEnabled = null;
            }
        }

        /// <summary>Places the close-up sphere at the body's double-precision position, using impostor placement only while the surface is farther than the impostor plane.</summary>
        [DefaultExecutionOrder(101)]
        public sealed class CloseUpFollower : MonoBehaviour
        {
            public SpaceAnchor body;

            void LateUpdate()
            {
                if (body == null) return;
                var o = SpaceFloatingOrigin.Instance;
                if (o == null) return;
                var s = SpaceFlightSettings.Active;
                var rel = body.position - o.Focus;
                double dist = rel.Magnitude;
                double radius = CloseUpRadiusMeters;
                double plane = s != null ? s.scale.impostorDistance : 50000.0;
                Vector3 off;
                float k;
                if (dist - radius > plane * 0.5)
                    SpaceFlightMath.ImpostorPlacement(rel, plane, out off, out k);
                else
                {
                    off = rel.ToVector3();
                    k = 1f;
                }
                transform.position = o.FocusWorld + off;
                transform.localScale = Vector3.one * k;
            }
        }
    }
}
