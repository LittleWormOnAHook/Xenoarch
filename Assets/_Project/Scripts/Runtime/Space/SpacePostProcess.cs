using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Weather;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Runtime URP Volume stack (no package install, nothing saved into scenes). Switches by view and location:
    /// Inside the ship, 1P walking and 1P helm both use Ship_Starter's authored volume (VP_CC_Profile_A_2018)
    /// unless <see cref="SpaceFlightSettings.PostProcessSettings.spaceCockpitClear"/> is explicitly enabled.
    /// 3P chase turns the stack up; surfaces keep existing environment volumes and weather fog, with a light
    /// fallback fog only on worlds that warrant an atmosphere and don't already have one.
    /// The star-heat vignette is a separate higher-priority volume owned by <see cref="SpaceSolarHeat"/>.
    /// </summary>
    [DefaultExecutionOrder(240)]
    public sealed class SpacePostProcess : MonoBehaviour
    {
        public static SpacePostProcess Instance { get; private set; }

        Volume _view, _cabinProtect, _landedExterior, _bloomGuard;
        VolumeProfile _cockpit, _chase, _surface, _protect, _landedProf, _bloomGuardProf;
        bool _fogOurs;
        bool _savedFog;
        float _savedDensity;
        Color _savedColor;
        FogMode _savedMode;
        enum View { Off, Cockpit, Chase, Surface }
        View _current = View.Off;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (Instance != null) return;
            if (FindAnyObjectByType<SpacePostProcess>() != null) return;
            var go = new GameObject("[View Post Process]");
            DontDestroyOnLoad(go);
            go.AddComponent<SpacePostProcess>();
        }

        void OnEnable()
        {
            Instance = this;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        void OnDisable()
        {
            if (Instance == this) Instance = null;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            RestoreFogIfOurs();
        }

        void OnSceneLoaded(Scene s, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single) return;
            RestoreFogIfOurs();
            _current = View.Off;
        }

        void LateUpdate()
        {
            var s = SpaceFlightSettings.Active;
            var p = s != null ? s.postProcess : null;
            if (p != null && !p.enabled)
            {
                if (_view != null) _view.enabled = false;
                if (_cabinProtect != null) _cabinProtect.enabled = false;
                if (_landedExterior != null) _landedExterior.enabled = false;
                RestoreFogIfOurs();
                _current = View.Off;
                return;
            }

            EnableCameraPost();

            var d = SpaceFlightDirector.Instance;
            bool flying = d != null && d.SpaceViewShown && d.CameraRig != null && d.CameraRig.Bound
                          && d.CameraRig.SpaceCamera != null && d.CameraRig.SpaceCamera.enabled
                          && SceneManager.GetActiveScene().name == SceneNames.ShipStarter;
            bool third = flying && d.Pilot != null && d.Pilot.Controlling && SpaceShipPilot.ThirdPerson;
            bool surface = !flying && IsSurfaceScene();

            // 1P cockpit (and walking aboard) stay on the authored ship volume. The runtime
            // VP_SpaceCockpit override is opt-in via spaceCockpitClear and is off by default
            // so taking the helm no longer jumps brightness. 3P chase and surfaces are unchanged.
            View want = View.Off;
            if (flying && third && (p == null || p.spaceChaseCinematic)) want = View.Chase;
            else if (flying && p != null && p.spaceCockpitClear) want = View.Cockpit;
            else if (surface) want = View.Surface;

            // 1P helm: the authored cabin volume (bloom threshold 0.8, intensity 1.2) is now applied
            // to the stacked space+interior image. HDR sun/star pixels bloom into the cabin and make
            // the whole helm view jump bright. A high-priority bloom clamp keeps the cabin grade and
            // leaves 3P chase / surfaces on their existing profiles.
            bool cabinProtect = flying && !third && (p == null || !p.spaceCockpitClear);
            EnsureCabinProtect(cabinProtect, p);
            EnsureBloomGuard(cabinProtect);
            // t794: on foot outside the landed ship the 1P helm grade (bloom 0.82, scatter 0.55, contrast 0) still applied,
            // because the space camera stays on. The big sunlit regolith area blooms into a grey veil over the whole frame and
            // lifts the shadow under the hull. Outside, use a tight bloom and the interior grade's contrast instead.
            EnsureLandedExterior(flying && TonysMoonLanding.AnyTouchedDown && TonysMoonLanding.IsOnSurface, p);

            EnsureViewVolume();
            if (want == View.Off)
            {
                if (_view != null) _view.enabled = false;
                RestoreFogIfOurs();
                _current = View.Off;
                return;
            }

            if (_view != null)
            {
                _view.enabled = true;
                _view.weight = 1f;
                VolumeProfile prof;
                if (want == View.Chase)
                    prof = (p != null && p.space3PVolumeProfile != null) ? p.space3PVolumeProfile : ChaseProfile();
                else if (want == View.Cockpit)
                    prof = CockpitProfile();
                else
                    prof = SurfaceProfile();
                if (_view.sharedProfile != prof) _view.sharedProfile = prof;
                if (want == View.Chase && p != null) _view.priority = p.space3PPriority;
                else _view.priority = 10f;
            }

            if (want == View.Surface) ApplySurfaceFogFallback(p);
            else RestoreFogIfOurs();

            _current = want;
        }

        static bool IsSurfaceScene()
        {
            var session = XenoarchRuntime.Session;
            if (session == null) return false;
            string scene = SceneManager.GetActiveScene().name;
            if (scene == SceneNames.ShipStarter || scene == SceneNames.Bootstrap || scene == SceneNames.MainMenu) return false;
            var body = session.Config != null && session.Config.galaxy != null ? session.Config.galaxy.FindBodyByScene(scene) : null;
            return body != null && body.HasLanding;
        }

        void ApplySurfaceFogFallback(SpaceFlightSettings.PostProcessSettings p)
        {
            if (p != null && !p.surfaceFogFallback) { RestoreFogIfOurs(); return; }
            var session = XenoarchRuntime.Session;
            string scene = SceneManager.GetActiveScene().name;
            var env = EnvironmentDirector.Resolve(session != null ? session.Config : null, scene);
            var body = session != null && session.Config != null && session.Config.galaxy != null
                ? session.Config.galaxy.FindBodyByScene(scene) : null;

            // Respect authored environment fog and any weather already driving fog.
            if (env != null && env.fog) { RestoreFogIfOurs(); return; }
            var weather = WeatherDirector.Instance;
            if (weather != null && RenderSettings.fog && !_fogOurs) { RestoreFogIfOurs(); return; }
            if (RenderSettings.fog && !_fogOurs) { RestoreFogIfOurs(); return; }

            if (!WarrantsAtmosphere(body, env)) { RestoreFogIfOurs(); return; }

            if (!_fogOurs)
            {
                _savedFog = RenderSettings.fog;
                _savedDensity = RenderSettings.fogDensity;
                _savedColor = RenderSettings.fogColor;
                _savedMode = RenderSettings.fogMode;
                _fogOurs = true;
            }
            Color tint;
            float density;
            FogFor(body, env, out tint, out density);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = tint;
            RenderSettings.fogDensity = density;
        }

        void RestoreFogIfOurs()
        {
            if (!_fogOurs) return;
            RenderSettings.fog = _savedFog;
            RenderSettings.fogDensity = _savedDensity;
            RenderSettings.fogColor = _savedColor;
            RenderSettings.fogMode = _savedMode;
            _fogOurs = false;
        }

        static bool WarrantsAtmosphere(CelestialBodyDefinition body, EnvironmentProfile env)
        {
            if (env != null)
            {
                if (env.fog) return true;
                string atmo = env.atmosphere;
                if (!string.IsNullOrEmpty(atmo) && !atmo.Equals("None", System.StringComparison.OrdinalIgnoreCase)
                    && !atmo.Equals("None / vacuum", System.StringComparison.OrdinalIgnoreCase)
                    && !atmo.Equals("Vacuum", System.StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            if (body == null) return false;
            string id = body.Id != null ? body.Id.ToLowerInvariant() : "";
            string name = body.displayName != null ? body.displayName.ToLowerInvariant() : "";
            // Known Sol atmospheres (and similar exoplanet names). Airless moons stay clear.
            return id.Contains("venus") || id.Contains("titan") || id.Contains("mars") || id.Contains("earth") && !id.Contains("moon")
                || name == "venus" || name == "titan" || name == "mars" || name == "earth";
        }

        static void FogFor(CelestialBodyDefinition body, EnvironmentProfile env, out Color tint, out float density)
        {
            string id = body != null && body.Id != null ? body.Id.ToLowerInvariant() : "";
            if (id.Contains("venus")) { tint = new Color(0.85f, 0.72f, 0.42f); density = 0.018f; }
            else if (id.Contains("titan")) { tint = new Color(0.72f, 0.52f, 0.28f); density = 0.012f; }
            else if (id.Contains("mars")) { tint = new Color(0.70f, 0.45f, 0.28f); density = 0.0045f; }
            else if (id.Contains("earth") && !id.Contains("moon")) { tint = new Color(0.62f, 0.72f, 0.82f); density = 0.0035f; }
            else if (env != null && env.fogColor.a > 0f) { tint = env.fogColor; density = Mathf.Max(0.003f, env.fogDensity); }
            else { tint = new Color(0.65f, 0.68f, 0.72f); density = 0.004f; }
        }

        void EnsureViewVolume()
        {
            if (_view != null) return;
            var go = new GameObject("[View Post Volume]");
            go.transform.SetParent(transform, false);
            _view = go.AddComponent<Volume>();
            _view.isGlobal = true;
            _view.priority = 10f;
        }

        void EnsureCabinProtect(bool on, SpaceFlightSettings.PostProcessSettings p)
        {
            if (on && _cabinProtect == null)
            {
                var go = new GameObject("[Cabin Bloom Protect]");
                go.transform.SetParent(transform, false);
                _cabinProtect = go.AddComponent<Volume>();
                _cabinProtect.isGlobal = true;
                // Above the authored ship volume (priority 1), below chase/cockpit (10) if those are on.
                _cabinProtect.priority = 5f;
                _cabinProtect.weight = 1f;
            }
            if (_cabinProtect != null)
            {
                if (on)
                {
                    var prof = (p != null && p.helm1PVolumeProfile != null) ? p.helm1PVolumeProfile : ProtectProfile();
                    if (_cabinProtect.sharedProfile != prof) _cabinProtect.sharedProfile = prof;
                    _cabinProtect.priority = p != null ? p.helm1PPriority : 5f;
                }
                _cabinProtect.enabled = on;
            }
        }


        /// <summary>Caps 1P helm bloom so HDR sun/corona pixels cannot wash the glass and cabin.
        /// Overrides VP_Ship_1PHelm intensity (0.82) without editing that asset or VP_CC_Profile_A_2018.</summary>
        void EnsureBloomGuard(bool on)
        {
            if (on && _bloomGuard == null)
            {
                var go = new GameObject("[Cabin Bloom Guard]");
                go.transform.SetParent(transform, false);
                _bloomGuard = go.AddComponent<Volume>();
                _bloomGuard.isGlobal = true;
                _bloomGuard.weight = 1f;
                _bloomGuardProf = ScriptableObject.CreateInstance<VolumeProfile>();
                _bloomGuardProf.name = "VP_CabinBloomGuard (runtime)";
                _bloomGuardProf.hideFlags = HideFlags.HideAndDontSave;
                var bl = _bloomGuardProf.Add<Bloom>(true);
                bl.threshold.Override(1.8f);
                bl.intensity.Override(0.3f);
                bl.scatter.Override(0.45f);
                bl.clamp.Override(8f);
                bl.tint.Override(Color.white);
                bl.highQualityFiltering.Override(true);
                _bloomGuard.sharedProfile = _bloomGuardProf;
            }
            if (_bloomGuard != null)
            {
                _bloomGuard.priority = 6f; // above helm 1P (5)
                _bloomGuard.enabled = on;
            }
        }

        void EnsureLandedExterior(bool on, SpaceFlightSettings.PostProcessSettings p)
        {
            if (on && _landedExterior == null)
            {
                var go = new GameObject("[Landed Exterior Grade]");
                go.transform.SetParent(transform, false);
                _landedExterior = go.AddComponent<Volume>();
                _landedExterior.isGlobal = true;
                _landedExterior.weight = 1f;
                _landedExterior.sharedProfile = LandedExteriorProfile();
            }
            if (_landedExterior == null) return;
            // Above the helm grade (and the authored ship volume), below the 3P chase / cockpit views (10) and entry FX.
            if (on) _landedExterior.priority = Mathf.Max(6f, (p != null ? p.helm1PPriority : 5f) + 1f);
            _landedExterior.enabled = on;
        }

        VolumeProfile LandedExteriorProfile()
        {
            if (_landedProf != null) return _landedProf;
            _landedProf = ScriptableObject.CreateInstance<VolumeProfile>();
            _landedProf.name = "VP_LandedExterior (runtime)";
            _landedProf.hideFlags = HideFlags.HideAndDontSave;
            var bl = _landedProf.Add<Bloom>(true);
            bl.threshold.Override(1.8f);
            bl.intensity.Override(0.12f);
            bl.scatter.Override(0.45f);
            bl.clamp.Override(12f);
            bl.highQualityFiltering.Override(true);
            var ca = _landedProf.Add<ColorAdjustments>(true);
            ca.postExposure.Override(0f);
            ca.contrast.Override(12f);
            ca.hueShift.overrideState = false; ca.saturation.overrideState = false; ca.colorFilter.overrideState = false;
            // ACES in Game view lifts the shadow floor vs an untonemapped Scene view; pull the lows back down.
            var smh = _landedProf.Add<ShadowsMidtonesHighlights>(true);
            smh.shadows.Override(new Vector4(1f, 1f, 1f, -0.18f));
            smh.midtones.Override(new Vector4(1f, 1f, 1f, 0f));
            smh.highlights.Override(new Vector4(1f, 1f, 1f, 0f));
            smh.shadowsEnd.Override(0.28f);
            return _landedProf;
        }

        VolumeProfile ProtectProfile()
        {
            if (_protect != null) return _protect;
            _protect = ScriptableObject.CreateInstance<VolumeProfile>();
            _protect.name = "VP_CabinBloomProtect (runtime)";
            _protect.hideFlags = HideFlags.HideAndDontSave;
            var bl = _protect.Add<Bloom>(true);
            // Authored VP_CC_Profile_A_2018 uses threshold 0.8 / intensity 1.2, which is fine in a dark
            // cabin but washes the cockpit once HDR space (sun disc ~24) is in the same buffer.
            bl.threshold.Override(1.8f);
            bl.intensity.Override(0.28f);
            bl.scatter.Override(0.55f);
            bl.clamp.Override(12f);
            bl.highQualityFiltering.Override(true);
            return _protect;
        }

        VolumeProfile CockpitProfile()
        {
            if (_cockpit != null) return _cockpit;
            _cockpit = ScriptableObject.CreateInstance<VolumeProfile>();
            _cockpit.name = "VP_SpaceCockpit (runtime)";
            _cockpit.hideFlags = HideFlags.HideAndDontSave;
            var tm = _cockpit.Add<Tonemapping>(true); tm.mode.Override(TonemappingMode.ACES);
            var bl = _cockpit.Add<Bloom>(true);
            bl.intensity.Override(0.12f); bl.threshold.Override(1.25f); bl.scatter.Override(0.55f); bl.highQualityFiltering.Override(true);
            var ca = _cockpit.Add<ColorAdjustments>(true);
            ca.postExposure.Override(0f); ca.contrast.Override(4f); ca.saturation.Override(0f);
            ca.colorFilter.overrideState = false; ca.hueShift.overrideState = false;
            var vg = _cockpit.Add<Vignette>(true);
            vg.intensity.Override(0f); vg.smoothness.Override(0.4f);
            var gr = _cockpit.Add<FilmGrain>(true);
            gr.intensity.Override(0f); gr.active = false;
            return _cockpit;
        }

        VolumeProfile ChaseProfile()
        {
            if (_chase != null) return _chase;
            _chase = ScriptableObject.CreateInstance<VolumeProfile>();
            _chase.name = "VP_SpaceChase (runtime)";
            _chase.hideFlags = HideFlags.HideAndDontSave;
            var tm = _chase.Add<Tonemapping>(true); tm.mode.Override(TonemappingMode.ACES);
            var bl = _chase.Add<Bloom>(true);
            bl.intensity.Override(1.15f); bl.threshold.Override(0.85f); bl.scatter.Override(0.72f); bl.highQualityFiltering.Override(true);
            var ca = _chase.Add<ColorAdjustments>(true);
            ca.postExposure.Override(0.12f); ca.contrast.Override(14f); ca.saturation.Override(10f);
            ca.colorFilter.Override(new Color(1f, 0.97f, 0.93f));
            var vg = _chase.Add<Vignette>(true);
            vg.intensity.Override(0.16f); vg.smoothness.Override(0.45f); vg.color.Override(new Color(0.05f, 0.02f, 0.04f));
            var gr = _chase.Add<FilmGrain>(true);
            gr.intensity.Override(0.08f);
            return _chase;
        }

        VolumeProfile SurfaceProfile()
        {
            if (_surface != null) return _surface;
            _surface = ScriptableObject.CreateInstance<VolumeProfile>();
            _surface.name = "VP_Surface (runtime)";
            _surface.hideFlags = HideFlags.HideAndDontSave;
            var tm = _surface.Add<Tonemapping>(true); tm.mode.Override(TonemappingMode.ACES);
            var bl = _surface.Add<Bloom>(true);
            bl.intensity.Override(0.4f); bl.threshold.Override(1.05f); bl.scatter.Override(0.6f); bl.highQualityFiltering.Override(true);
            var ca = _surface.Add<ColorAdjustments>(true);
            ca.postExposure.Override(0.05f); ca.contrast.Override(8f); ca.saturation.Override(4f);
            var vg = _surface.Add<Vignette>(true);
            vg.intensity.Override(0.08f); vg.smoothness.Override(0.4f);
            var gr = _surface.Add<FilmGrain>(true);
            gr.intensity.Override(0f); gr.active = false;
            return _surface;
        }

        /// <summary>Turns on URP post-processing for the space base camera, its interior overlay's base when unbound,
        /// and Camera.main on surfaces. Overlay cameras do not also run post, so the stack is not applied twice.</summary>
        public static void EnableCameraPost()
        {
            var d = SpaceFlightDirector.Instance;
            var rig = d != null ? d.CameraRig : null;
            if (rig != null && rig.SpaceCamera != null)
            {
                var sd = rig.SpaceCamera.GetUniversalAdditionalCameraData();
                if (sd != null) sd.renderPostProcessing = true;
                if (rig.Interior != null)
                {
                    var id = rig.Interior.GetUniversalAdditionalCameraData();
                    // Overlay: post is applied by the base camera over the stacked result.
                    if (id != null && id.renderType == CameraRenderType.Overlay) id.renderPostProcessing = false;
                }
            }
            var main = Camera.main;
            if (main != null)
            {
                var md = main.GetUniversalAdditionalCameraData();
                if (md != null && md.renderType == CameraRenderType.Base && !md.renderPostProcessing)
                    md.renderPostProcessing = true;
            }
        }

        void OnDestroy()
        {
            if (_cockpit != null) Destroy(_cockpit);
            if (_chase != null) Destroy(_chase);
            if (_surface != null) Destroy(_surface);
            if (_protect != null) Destroy(_protect);
            if (_landedProf != null) Destroy(_landedProf);
            if (_bloomGuardProf != null) Destroy(_bloomGuardProf);
        }
    }
}
