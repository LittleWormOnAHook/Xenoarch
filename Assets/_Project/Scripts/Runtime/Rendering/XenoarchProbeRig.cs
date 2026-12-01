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
        float _nextShipRefresh, _nextSurfaceRefresh;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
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
            if (s.name == SceneNames.ShipStarter) RefreshShip(force: true);
            else ClearSurface();
        }

        void LateUpdate()
        {
            if (Time.unscaledTime >= _nextShipRefresh) RefreshShip(force: false);
            // Surface probe is rendered once on attach (landing). Do not refresh every frame — that hitching
            // was noticeable after the close-up transition.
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

        void RefreshShip(bool force)
        {
            var scene = SceneManager.GetActiveScene();
            if (scene.name != SceneNames.ShipStarter)
            {
                SetShipEnabled(false);
                return;
            }
            SetShipEnabled(true);

            var helm = FindAnyObjectByType<CockpitHelm>();
            var cockpit = helm != null ? helm.transform : FindNamed("Bridge") ?? FindNamed("Cockpit_Console");
            var airlock = FindNamed("Airlock");
            var cabinA = FindNamed("CabinLight_Fwd");
            var cabinB = FindNamed("CabinLight_Aft");

            _cockpit = EnsureProbe(_cockpit, "Cockpit Reflection Probe", 10f, 0.15f, 24f, 128);
            PlaceFollow(_cockpit, cockpit, Vector3.up * 1.2f);

            _airlock = EnsureProbe(_airlock, "Airlock Reflection Probe", 6f, 0.1f, 16f, 128);
            PlaceFollow(_airlock, airlock, Vector3.up * 1.1f);

            _cabin = EnsureProbe(_cabin, "Cabin Reflection Probe", 16f, 0.2f, 28f, 128);
            Transform cabinAnchor = cabinA != null ? cabinA : cabinB;
            if (cabinA != null && cabinB != null)
            {
                _cabin.transform.position = Vector3.Lerp(cabinA.position, cabinB.position, 0.5f) + Vector3.up * 1.2f;
                float span = Vector3.Distance(cabinA.position, cabinB.position) + 8f;
                _cabin.size = new Vector3(Mathf.Max(12f, span), 6f, Mathf.Max(10f, span * 0.5f));
            }
            else PlaceFollow(_cabin, cabinAnchor, Vector3.up * 1.2f);

            if (force || Time.unscaledTime >= _nextShipRefresh)
            {
                RenderIfReady(_cockpit, ref _nextShipRefresh, 8f);
                float dummy = 0f;
                RenderIfReady(_airlock, ref dummy, 8f);
                RenderIfReady(_cabin, ref dummy, 8f);
            }
        }

        static void PlaceFollow(ReflectionProbe probe, Transform target, Vector3 localOffset)
        {
            if (probe == null || target == null) return;
            probe.transform.position = target.TransformPoint(localOffset);
        }

        void SetShipEnabled(bool on)
        {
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
        public static void ApplyRealtimeAmbient(EnvironmentProfile env, bool shipInterior)
        {
            if (env == null) return;
            Color c = env.ambientColor;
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
