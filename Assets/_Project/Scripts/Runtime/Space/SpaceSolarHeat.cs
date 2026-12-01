using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Heat danger around the local star while flying: temperature, shield drain, HUD warning,
    /// 3P nose glow, 1P reddish-orange vignette, and a looping buzzer until you leave the zone.
    /// Runtime hookups only; no scene or prefab saves. No kill path — hull is a warning only.
    /// </summary>
    [DefaultExecutionOrder(250)]
    public sealed class SpaceSolarHeat : MonoBehaviour
    {
        public static SpaceSolarHeat Instance { get; private set; }

        public float HullTempC { get; private set; }
        public float Heat01 { get; private set; }
        public float DistanceAU { get; private set; }
        public bool InWarning { get; private set; }
        public bool InDanger { get; private set; }

        Volume _heatVol;
        Vignette _vig;
        AudioSource _buzzer;
        AudioClip _clip;
        Transform _glow;
        Material _glowMat;
        float _regenTimer;
        bool _warned, _critical, _hullNoted;
        float _toastCooldown;

        const string AlarmPath = "Assets/Pro Sound Collection v4.26 Audio/ProSoundCollectionMONO/SciFi/Wavs/sci-fi_alarm_warning_loop_01.wav";
        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        void OnEnable() { Instance = this; }
        void OnDisable()
        {
            if (Instance == this) Instance = null;
            StopBuzzer();
            if (_heatVol != null) _heatVol.enabled = false;
            if (_glow != null) _glow.gameObject.SetActive(false);
        }

        void LateUpdate()
        {
            var d = SpaceFlightDirector.Instance;
            var s = SpaceFlightSettings.Active;
            var h = s != null ? s.solarHeat : null;
            var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
            bool flying = d != null && d.Pilot != null && d.Pilot.Controlling && d.Builder != null && d.Origin != null
                          && d.Builder.Star != null && d.Mode != SpaceFlightMode.Parked && d.Mode != SpaceFlightMode.Docked
                          && d.Mode != SpaceFlightMode.FtlJump;

            float nominal = h != null ? h.nominalTempC : 22f;
            float maxT = h != null ? Mathf.Max(nominal + 1f, h.maxTempC) : 1800f;
            float warnAU = h != null ? Mathf.Max(0.001f, h.warningRadiusAU) : 0.4f;
            float dangAU = h != null ? Mathf.Max(0.0005f, h.dangerRadiusAU) : 0.12f;
            if (dangAU > warnAU) dangAU = warnAU;

            // Scale the zone with the star's luminosity so a bright star warns sooner.
            var sys = x != null ? x.CurrentSystem : (d != null && d.Builder != null ? d.Builder.StarSystem : null);
            float lum = Mathf.Max(0.0001f, StarPhysics.LuminositySolar(sys));
            float scale = Mathf.Sqrt(lum);
            warnAU *= scale;
            dangAU *= scale;

            float distAU = warnAU * 4f;
            if (flying)
            {
                float mAU = Mathf.Max(1f, s.scale.metersPerAU);
                distAU = (float)((d.Origin.Focus - d.Builder.Star.position).Magnitude / mAU);
            }
            DistanceAU = distAU;

            float heat = 0f;
            if (flying && distAU < warnAU)
            {
                if (distAU <= dangAU) heat = 1f;
                else heat = 1f - Mathf.InverseLerp(dangAU, warnAU, distAU);
                heat = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(heat));
            }
            Heat01 = Mathf.MoveTowards(Heat01, heat, Time.deltaTime * (heat > Heat01 ? 1.8f : 0.7f));
            HullTempC = Mathf.Lerp(nominal, maxT, Heat01);
            InWarning = flying && distAU < warnAU && distAU > dangAU;
            InDanger = flying && distAU <= dangAU;

            UpdateShields(x, s, h);
            UpdateWarningToasts(h);
            UpdateBuzzer(h);
            UpdateVignette(d, h);
            UpdateNoseGlow(d, h);
        }

        public void DelayShieldRegen()
        {
            var s = SpaceFlightSettings.Active;
            _regenTimer = s != null ? s.shields.regenDelaySeconds : 3f;
        }

        void UpdateShields(ExplorationService x, SpaceFlightSettings s, SpaceFlightSettings.SolarHeatSettings h)
        {
            if (x == null || x.Ship == null || s == null) return;
            float cap = Mathf.Max(1f, s.shields.capacity);
            float dmg = Mathf.Max(0f, x.Ship.shieldDamage);
            bool changed = false;
            if (InDanger || InWarning)
            {
                _regenTimer = s.shields.regenDelaySeconds;
                float rate = h != null ? h.shieldDrainPerSecond : 12f;
                if (InWarning && !InDanger) rate *= 0.35f;
                if (rate > 0f && dmg < cap)
                {
                    dmg = Mathf.Min(cap, dmg + rate * Time.deltaTime);
                    x.Ship.shieldDamage = dmg;
                    changed = true;
                }
                if (InDanger && dmg >= cap - 0.01f && !_hullNoted)
                {
                    _hullNoted = true;
                    Toast.Show("HULL TEMP CRITICAL  ·  shields failed", 4f);
                }
            }
            else
            {
                _hullNoted = false;
                if (_regenTimer > 0f) _regenTimer -= Time.deltaTime;
                else if (s.shields.regenPerSecond > 0f && dmg > 0f)
                {
                    dmg = Mathf.Max(0f, dmg - s.shields.regenPerSecond * Time.deltaTime);
                    x.Ship.shieldDamage = dmg;
                    changed = true;
                }
            }
            if (changed) x.NotifyChanged();
        }

        void UpdateWarningToasts(SpaceFlightSettings.SolarHeatSettings h)
        {
            _toastCooldown = Mathf.Max(0f, _toastCooldown - Time.deltaTime);
            if (InDanger)
            {
                if (!_critical || _toastCooldown <= 0f)
                {
                    Toast.Show("HULL TEMP CRITICAL", 3f);
                    _critical = true;
                    _warned = true;
                    _toastCooldown = 18f;
                }
            }
            else if (InWarning)
            {
                if (!_warned)
                {
                    Toast.Show("STAR PROXIMITY WARNING", 3f);
                    _warned = true;
                    _toastCooldown = 12f;
                }
                _critical = false;
            }
            else
            {
                _warned = false;
                _critical = false;
            }
        }

        void UpdateBuzzer(SpaceFlightSettings.SolarHeatSettings h)
        {
            bool want = (InDanger || InWarning) && (h == null || h.buzzerEnabled);
            if (!want) { StopBuzzer(); return; }
            EnsureBuzzer(h);
            if (_buzzer == null || _buzzer.clip == null) return;
            _buzzer.volume = Mathf.Lerp(0.25f, 0.7f, InDanger ? 1f : 0.45f + Heat01 * 0.4f);
            if (!_buzzer.isPlaying) _buzzer.Play();
        }

        void StopBuzzer()
        {
            if (_buzzer != null && _buzzer.isPlaying) _buzzer.Stop();
        }

        void EnsureBuzzer(SpaceFlightSettings.SolarHeatSettings h)
        {
            if (_clip == null)
            {
                if (h != null && h.buzzerClip != null) _clip = h.buzzerClip;
#if UNITY_EDITOR
                if (_clip == null) _clip = AssetDatabase.LoadAssetAtPath<AudioClip>(AlarmPath);
#endif
            }
            if (_clip == null) return;
            if (_buzzer == null)
            {
                _buzzer = gameObject.GetComponent<AudioSource>();
                if (_buzzer == null) _buzzer = gameObject.AddComponent<AudioSource>();
                _buzzer.playOnAwake = false;
                _buzzer.loop = true;
                _buzzer.spatialBlend = 0f;
                _buzzer.priority = 80;
            }
            if (_buzzer.clip != _clip) _buzzer.clip = _clip;
        }

        void UpdateVignette(SpaceFlightDirector d, SpaceFlightSettings.SolarHeatSettings h)
        {
            bool firstPerson = d != null && d.Pilot != null && d.Pilot.Controlling && !SpaceShipPilot.ThirdPerson;
            float w = firstPerson ? Heat01 * (h != null ? h.vignetteMax : 0.42f) : 0f;
            if (w < 0.01f)
            {
                if (_heatVol != null) _heatVol.weight = 0f;
                return;
            }
            EnsureHeatVolume();
            if (_vig != null)
            {
                _vig.intensity.Override(w);
                _vig.color.Override(h != null ? h.vignetteColor : new Color(1f, 0.32f, 0.08f, 1f));
                _vig.smoothness.Override(0.45f);
            }
            if (_heatVol != null) { _heatVol.enabled = true; _heatVol.weight = 1f; }
        }

        void EnsureHeatVolume()
        {
            if (_heatVol != null) return;
            EnableCameraPost();
            var go = new GameObject("[Star Heat Volume]");
            go.transform.SetParent(transform, false);
            _heatVol = go.AddComponent<Volume>();
            _heatVol.isGlobal = true;
            _heatVol.priority = 50f;
            var p = ScriptableObject.CreateInstance<VolumeProfile>();
            p.name = "VP_StarHeat (runtime)";
            p.hideFlags = HideFlags.HideAndDontSave;
            _vig = p.Add<Vignette>(true);
            _vig.intensity.Override(0f);
            _vig.smoothness.Override(0.45f);
            _vig.rounded.Override(false);
            _vig.color.Override(new Color(1f, 0.32f, 0.08f, 1f));
            _heatVol.sharedProfile = p;
        }

        void UpdateNoseGlow(SpaceFlightDirector d, SpaceFlightSettings.SolarHeatSettings h)
        {
            bool third = d != null && d.Pilot != null && d.Pilot.Controlling && SpaceShipPilot.ThirdPerson
                         && d.Builder != null && d.Builder.ShipModel != null && d.Builder.ShipModel.gameObject.activeInHierarchy;
            float k = third ? Heat01 : 0f;
            if (k < 0.02f)
            {
                if (_glow != null) _glow.gameObject.SetActive(false);
                return;
            }
            EnsureGlow(d);
            if (_glow == null) return;
            _glow.gameObject.SetActive(true);
            var ship = d.Builder.ShipModel;
            // Nose is along the ship's forward (root pose). Sit the glow just ahead of the bounds centre.
            Vector3 centre = ship.TransformPoint(d.Builder.ShipModelCenter);
            float radius = d.Builder.ShipModelRadius;
            _glow.position = centre + ship.forward * (radius * 0.72f);
            _glow.rotation = Quaternion.LookRotation(ship.forward, ship.up);
            float size = Mathf.Max(2f, radius * 0.35f);
            _glow.localScale = new Vector3(size, size, size * 1.6f);
            if (_glowMat != null)
            {
                Color c = (h != null ? h.noseGlowColor : new Color(1f, 0.18f, 0.04f, 1f)) * (0.35f + 2.4f * k);
                c.a = 1f;
                if (_glowMat.HasProperty(ColorId)) _glowMat.SetColor(ColorId, c);
                if (_glowMat.HasProperty(BaseColorId)) _glowMat.SetColor(BaseColorId, c);
            }
        }

        void EnsureGlow(SpaceFlightDirector d)
        {
            if (_glow != null) return;
            var sh = Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            if (sh == null) return;
            var go = new GameObject("[Star Heat Nose Glow]");
            go.transform.SetParent(d.Builder.ShipModel, false);
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = GlowMesh();
            var mr = go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _glowMat = new Material(sh) { name = "Star Heat Nose (runtime)", hideFlags = HideFlags.HideAndDontSave };
            if (_glowMat.HasProperty("_Surface")) _glowMat.SetFloat("_Surface", 1f);
            if (_glowMat.HasProperty("_Blend")) _glowMat.SetFloat("_Blend", 2f); // additive if supported
            _glowMat.SetInt("_SrcBlend", (int)BlendMode.One);
            _glowMat.SetInt("_DstBlend", (int)BlendMode.One);
            _glowMat.SetInt("_ZWrite", 0);
            _glowMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            _glowMat.renderQueue = 3000;
            mr.sharedMaterial = _glowMat;
            _glow = go.transform;
        }

        static Mesh _glowMesh;
        static Mesh GlowMesh()
        {
            if (_glowMesh != null) return _glowMesh;
            // Unit sphere is fine as a soft nose blob once scaled.
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _glowMesh = go.GetComponent<MeshFilter>().sharedMesh;
            Destroy(go);
            return _glowMesh;
        }


        static void EnableCameraPost()
        {
            var d = SpaceFlightDirector.Instance;
            var rig = d != null ? d.CameraRig : null;
            if (rig != null && rig.SpaceCamera != null)
            {
                var sd = rig.SpaceCamera.GetUniversalAdditionalCameraData();
                if (sd != null) sd.renderPostProcessing = true;
            }
            DMI.Xenoarch.Galaxy.XenoarchPostStack.EnableCameraPost();
        }

        void OnDestroy()
        {
            if (_glowMat != null) Destroy(_glowMat);
            if (_heatVol != null && _heatVol.sharedProfile != null) Destroy(_heatVol.sharedProfile);
        }
    }
}
