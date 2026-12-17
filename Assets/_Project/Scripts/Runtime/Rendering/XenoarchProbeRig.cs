using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Ship;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Rendering
{
    /// <summary>
    /// Runtime light and reflection probes. Does not open or modify Ship_Starter.unity or any landable scene.
    /// URP 17.4 has no Enlighten realtime GI; this supplies OnDemand reflection probes (specular / metals) and a
    /// realtime ambient SH probe (diffuse fill) so interiors and land-anywhere patches are not black without a bake.
    /// </summary>
    public sealed class XenoarchProbeRig : MonoBehaviour
    {
        public static XenoarchProbeRig Instance { get; private set; }

        const string HostName = "[Xenoarch Probe Rig]";
        const HideFlags Flags = HideFlags.DontSave | HideFlags.HideInHierarchy;

        ReflectionProbe _cockpit, _cabin, _airlock, _surface;
        float _nextSurfaceRefresh;

        // Ship probes are rendered on scene load and then only when the ship lighting signature changes (checked at 1 Hz) and the
        // player is near the ship. They used to re-render all three (18 cube faces of the whole interior) every 8 s, even
        // outdoors, and re-walked the scene hierarchy by name each time; anchors are now resolved once per scene and cached.
        const float ShipCheckInterval = 1f;
        const float ShipMinRenderGap = 3f;
        const float ShipNearMeters = 45f;
        const int AnchorMaxTries = 12;
        const float AnchorRetrySeconds = 2f;
        CockpitHelm _helm;
        Transform _tCockpit, _tAirlock, _tCabinA, _tCabinB;
        UnityEngine.SceneManagement.Scene _anchorScene; int _anchorTries;
        float _nextAnchorTry, _nextShipCheck, _nextShipRender;
        bool _shipDirty = true;
        bool? _shipEnabled;
        int _lightSig;

        /// <summary>Ask for one ship probe re-render (e.g. after a scripted lighting change). Honoured when the player is near the ship.</summary>
        public static void MarkShipDirty() { if (Instance != null) Instance._shipDirty = true; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            QualitySettings.realtimeReflectionProbes = true;
            if (Instance != null) return;
            var go = new GameObject(HostName);
            DontDestroyOnLoad(go);
            go.hideFlags = Flags;
            go.AddComponent<XenoarchProbeRig>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        void OnEnable() => SceneManager.sceneLoaded += OnSceneLoaded;
        void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            if (Instance == this) Instance = null;
        }

        void Start() => RefreshShip(force: true);

        void OnSceneLoaded(Scene s, LoadSceneMode mode)
        {
            if (s.name == SceneNames.ShipStarter)
            {
                _anchorScene = default; _shipDirty = true; _nextShipRender = 0f;
                RefreshShip(force: true);
            }
            else ClearSurface();
        }

        void LateUpdate()
        {
            // Surface probe is rendered once on attach (landing). Do not refresh every frame — that hitching
            // was noticeable after the close-up transition.
            if (Time.unscaledTime >= _nextShipCheck)
            {
                _nextShipCheck = Time.unscaledTime + ShipCheckInterval;
                RefreshShip(force: false);
            }
        }

        /// <summary>Place or move the landable-area probe around a runtime patch (Tony's Moon first; reusable for any body).</summary>
        public static void AttachSurface(Transform root, float sizeMeters)
        {
            if (Instance == null) Boot();
            Instance.AttachSurfaceInternal(root, sizeMeters);
        }

        public static void DetachSurface() => Instance?.ClearSurface();

        void AttachSurfaceInternal(Transform root, float sizeMeters)
        {
            if (root == null) return;
            float size = Mathf.Clamp(sizeMeters, 32f, 2048f);
            _surface = EnsureProbe(_surface, "Surface Reflection Probe", size, near: 0.5f, far: Mathf.Max(80f, size * 1.2f), res: 128);
            _surface.transform.SetParent(root, false);
            _surface.transform.localPosition = Vector3.up * 6f;
            _surface.enabled = true;
            RenderIfReady(_surface, ref _nextSurfaceRefresh, 0.4f);
            _nextSurfaceRefresh = float.PositiveInfinity; // once on landing
            ApplyReceiveProbes(root);
        }

        void ClearSurface()
        {
            if (_surface != null) _surface.enabled = false;
        }

        bool AnchorsComplete => _tCockpit != null && _tAirlock != null && (_tCabinA != null || _tCabinB != null);
        bool AnchorsSettled => AnchorsComplete || _anchorTries >= AnchorMaxTries;

        void RefreshShip(bool force)
        {
            var scene = SceneManager.GetActiveScene();
            if (scene.name != SceneNames.ShipStarter)
            {
                SetShipEnabled(false);
                return;
            }
            SetShipEnabled(true);

            bool changed = ResolveAnchors(scene);
            int sig = LightingSignature();
            if (sig != _lightSig) { _lightSig = sig; changed = true; }
            if (changed) _shipDirty = true;
            if (!_shipDirty) return;
            if (!force)
            {
                if (Time.unscaledTime < _nextShipRender) return;
                if (!AnchorsSettled) return;        // ship still spawning: wait for the anchors instead of capturing from the origin
                if (!NearShip()) return;            // away from the ship: stay dirty, capture once when back
            }

            _cockpit = EnsureProbe(_cockpit, "Cockpit Reflection Probe", 10f, 0.15f, 24f, 128);
            PlaceFollow(_cockpit, _tCockpit, Vector3.up * 1.2f);

            _airlock = EnsureProbe(_airlock, "Airlock Reflection Probe", 6f, 0.1f, 16f, 128);
            PlaceFollow(_airlock, _tAirlock, Vector3.up * 1.1f);

            _cabin = EnsureProbe(_cabin, "Cabin Reflection Probe", 16f, 0.2f, 28f, 128);
            Transform cabinAnchor = _tCabinA != null ? _tCabinA : _tCabinB;
            if (_tCabinA != null && _tCabinB != null)
            {
                _cabin.transform.position = Vector3.Lerp(_tCabinA.position, _tCabinB.position, 0.5f) + Vector3.up * 1.2f;
                float span = Vector3.Distance(_tCabinA.position, _tCabinB.position) + 8f;
                _cabin.size = new Vector3(Mathf.Max(12f, span), 6f, Mathf.Max(10f, span * 0.5f));
            }
            else PlaceFollow(_cabin, cabinAnchor, Vector3.up * 1.2f);

            RenderNow(_cockpit);
            RenderNow(_airlock);
            RenderNow(_cabin);
            _shipDirty = false;
            _nextShipRender = Time.unscaledTime + ShipMinRenderGap;
        }

        /// <summary>Resolves the helm / airlock / cabin anchors once per scene (a few retries while the ship spawns). True when something changed.</summary>
        bool ResolveAnchors(Scene scene)
        {
            bool changed = false;
            if (_anchorScene != scene)
            {
                _anchorScene = scene; _anchorTries = 0; _nextAnchorTry = 0f;
                _helm = null; _tCockpit = _tAirlock = _tCabinA = _tCabinB = null;
                changed = true;
            }
            if (AnchorsComplete || _anchorTries >= AnchorMaxTries || Time.unscaledTime < _nextAnchorTry) return changed;
            _anchorTries++;
            _nextAnchorTry = Time.unscaledTime + AnchorRetrySeconds;
            bool hadCockpit = _tCockpit != null, hadAirlock = _tAirlock != null, hadA = _tCabinA != null, hadB = _tCabinB != null;
            if (_helm == null) _helm = FindAnyObjectByType<CockpitHelm>();
            if (_tCockpit == null) _tCockpit = _helm != null ? _helm.transform : FindNamed("Bridge") ?? FindNamed("Cockpit_Console");
            if (_tAirlock == null) _tAirlock = FindNamed("Airlock");
            if (_tCabinA == null) _tCabinA = FindNamed("CabinLight_Fwd");
            if (_tCabinB == null) _tCabinB = FindNamed("CabinLight_Aft");
            return changed || hadCockpit != (_tCockpit != null) || hadAirlock != (_tAirlock != null) || hadA != (_tCabinA != null) || hadB != (_tCabinB != null);
        }

        /// <summary>Within ~45 m of the ship's cockpit / airlock (or no player rig to measure from).</summary>
        bool NearShip()
        {
            var anchor = _tCockpit != null ? _tCockpit : _tAirlock;
            if (anchor == null) return true;
            var rig = DMI.Xenoarch.Player.PlayerRigLocator.Find();
            if (rig == null || rig.Root == null) return true;
            return (rig.Root.position - anchor.position).sqrMagnitude <= ShipNearMeters * ShipNearMeters;
        }

        /// <summary>Cheap hash of what the ship probes actually capture: ambient and the sun light (quantised, so slow drift does not retrigger every check).</summary>
        static int LightingSignature()
        {
            unchecked
            {
                int h = 17;
                var a = RenderSettings.ambientLight;
                h = h * 31 + Mathf.RoundToInt(a.r * 40f); h = h * 31 + Mathf.RoundToInt(a.g * 40f); h = h * 31 + Mathf.RoundToInt(a.b * 40f);
                h = h * 31 + Mathf.RoundToInt(RenderSettings.ambientIntensity * 20f);
                h = h * 31 + (int)RenderSettings.ambientMode;
                var sun = RenderSettings.sun;
                if (sun != null && sun.isActiveAndEnabled)
                {
                    var f = sun.transform.forward;
                    h = h * 31 + Mathf.RoundToInt(f.x * 20f); h = h * 31 + Mathf.RoundToInt(f.y * 20f); h = h * 31 + Mathf.RoundToInt(f.z * 20f);
                    h = h * 31 + Mathf.RoundToInt(sun.intensity * 10f);
                    h = h * 31 + Mathf.RoundToInt(sun.color.r * 20f); h = h * 31 + Mathf.RoundToInt(sun.color.g * 20f); h = h * 31 + Mathf.RoundToInt(sun.color.b * 20f);
                }
                return h;
            }
        }

        static void RenderNow(ReflectionProbe probe)
        {
            if (probe == null || !probe.enabled || !QualitySettings.realtimeReflectionProbes) return;
            probe.RenderProbe();
        }
        static void PlaceFollow(ReflectionProbe probe, Transform target, Vector3 localOffset)
        {
            if (probe == null || target == null) return;
            probe.transform.position = target.TransformPoint(localOffset);
        }

        void SetShipEnabled(bool on)
        {
            if (_shipEnabled == on) return;
            _shipEnabled = on;
            if (_cockpit != null) _cockpit.enabled = on;
            if (_cabin != null) _cabin.enabled = on;
            if (_airlock != null) _airlock.enabled = on;
        }

        ReflectionProbe EnsureProbe(ReflectionProbe existing, string name, float size, float near, float far, int res)
        {
            if (existing != null) return existing;
            var go = new GameObject(name);
            go.hideFlags = Flags;
            go.transform.SetParent(transform, false);
            var p = go.AddComponent<ReflectionProbe>();
            p.mode = ReflectionProbeMode.Realtime;
            p.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            p.timeSlicingMode = ReflectionProbeTimeSlicingMode.IndividualFaces;
            p.resolution = res;
            p.hdr = true;
            p.boxProjection = true;
            p.intensity = 1f;
            p.nearClipPlane = near;
            p.farClipPlane = far;
            p.size = Vector3.one * size;
            // Solid colour, no space layer: capturing the Milky Way / HDR sun (or the space-scene star
            // light) would brighten every cabin metal the moment the space view starts at the helm.
            p.clearFlags = ReflectionProbeClearFlags.SolidColor;
            p.backgroundColor = new Color(0.02f, 0.02f, 0.025f, 1f);
            int spaceLayer = 30;
            var fs = DMI.Xenoarch.SpaceFlight.SpaceFlightSettings.Active;
            if (fs != null) spaceLayer = fs.general.spaceLayer;
            p.cullingMask = ~(1 << spaceLayer);
            p.enabled = true;
            return p;
        }

        static void RenderIfReady(ReflectionProbe probe, ref float next, float interval)
        {
            if (probe == null || !probe.enabled || !QualitySettings.realtimeReflectionProbes) { next = Time.unscaledTime + interval; return; }
            probe.RenderProbe();
            next = Time.unscaledTime + interval;
        }

        static Transform FindNamed(string name)
        {
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) return null;
            foreach (var root in scene.GetRootGameObjects())
            {
                var t = FindNamedUnder(root.transform, name);
                if (t != null) return t;
            }
            return null;
        }

        static Transform FindNamedUnder(Transform root, string name)
        {
            if (root.name == name) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                var f = FindNamedUnder(root.GetChild(i), name);
                if (f != null) return f;
            }
            return null;
        }

        /// <summary>Runtime patches have no lightmaps; make sure they sample probes instead of empty baked GI.</summary>
        public static void ApplyReceiveProbes(Transform root)
        {
            if (root == null) return;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                r.lightProbeUsage = LightProbeUsage.BlendProbes;
                r.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
            }
            foreach (var t in root.GetComponentsInChildren<Terrain>(true))
            {
                // Terrain uses light probes when no lightmap is present; keep it realtime-lit.
                var td = t.drawInstanced;
                t.drawInstanced = td;
            }
        }

        /// <summary>
        /// Realtime ambient for URP 17.4 (no Enlighten). Trilight + a guaranteed SH fill so a dark space skybox
        /// cannot crush surfaces after DynamicGI.UpdateEnvironment.
        /// </summary>
        public static void ApplyRealtimeAmbient(EnvironmentProfile env, bool shipInterior, float ambientScale = 1f)
        {
            if (env == null) return;
            Color c = env.ambientColor;
            if (ambientScale != 1f) c = new Color(c.r * ambientScale, c.g * ambientScale, c.b * ambientScale, c.a); // Phase 3 per-body ambient scale (1 = unchanged)
            if (shipInterior)
            {
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = c;
            }
            else
            {
                if (c.maxColorComponent < 0.22f)
                    c = Color.Lerp(c, new Color(0.28f, 0.28f, 0.30f), 0.55f);
                RenderSettings.ambientMode = AmbientMode.Trilight;
                RenderSettings.ambientSkyColor = c * 1.1f;
                RenderSettings.ambientEquatorColor = c;
                RenderSettings.ambientGroundColor = c * 0.45f;
                RenderSettings.ambientIntensity = 1f;
                RenderSettings.ambientLight = c;
            }
            DynamicGI.UpdateEnvironment();
            var sh = RenderSettings.ambientProbe;
            sh.AddAmbientLight(c);
            RenderSettings.ambientProbe = sh;
        }
    }
}
