using System.Collections;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.UI;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Shared shield / hull integrity for flight hazards (star heat already writes shieldDamage).
    /// Terrain impacts drain Shield first, then Hull. Hull 0 starts a short wreck sequence and
    /// returns to the Main Menu without writing the destroyed state to any save slot.
    /// </summary>
    [DefaultExecutionOrder(260)]
    public sealed class SpaceShipIntegrity : MonoBehaviour
    {
        public static SpaceShipIntegrity Instance { get; private set; }
        public static bool WreckInProgress { get; private set; }
        /// <summary>0–1 camera / HUD jolt from the most recent impact, decaying over a fraction of a second.</summary>
        public static float ImpactJolt { get; private set; }

        public static void ClearWreckFlag()
        {
            WreckInProgress = false;
            ImpactJolt = 0f;
            _impactGraceUntil = 0f;
            if (Instance != null)
            {
                Instance._wreckStarted = false;
                Instance._nextImpact = -999f;
            }
        }

        /// <summary>Skip terrain-impact damage until this unscaled time (used after a Sublight drop-out clamp).</summary>
        static float _impactGraceUntil;

        /// <summary>Grant a short window where keep-out may still push the ship off a body without applying crash damage.</summary>
        public static void GrantTerrainImpactGrace(float seconds = 0.5f)
        {
            _impactGraceUntil = Mathf.Max(_impactGraceUntil, Time.unscaledTime + Mathf.Max(0f, seconds));
        }

        const float SafeImpactSpeed = 12f;
        const float ImpactCooldown = 0.35f;
        const float WreckSeconds = 1.7f;

        float _nextImpact = -999f;
        bool _wreckStarted;
        Canvas _flashCanvas;
        Image _flash;
        Transform _burst;
        Material _burstMat;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (Instance != null) return;
            var host = SpaceFlightDirector.Instance != null
                ? SpaceFlightDirector.Instance.gameObject
                : new GameObject("[Ship Integrity]");
            if (host.GetComponent<SpaceShipIntegrity>() == null)
                host.AddComponent<SpaceShipIntegrity>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (_burstMat != null) Destroy(_burstMat);
        }

        void LateUpdate()
        {
            if (WreckInProgress) return;
            ImpactJolt = Mathf.MoveTowards(ImpactJolt, 0f, Time.unscaledDeltaTime * 3.2f);
        }

        /// <summary>
        /// Apply a terrain impact when the ship is forced back out of the visual surface during free flight.
        /// Returns true when damage (or a bounce) was applied. Gentle grazes under ~12 m/s are ignored.
        /// Skipped during auto-landing / touchdown so G-landing never blows the ship up.
        /// </summary>
        public static bool TryTerrainImpact(float inwardSpeedMps, out float bounceMps)
        {
            bounceMps = 0f;
            if (WreckInProgress) return false;
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Pilot == null) return false;
            if (d.Pilot.AutopilotActive || TonysMoonLanding.AnyTouchedDown || TonysMoonLanding.IsDescending)
                return false;
            if (Time.unscaledTime < _impactGraceUntil) return false;
            if (d.Mode != SpaceFlightMode.Flying) return false;
            if (inwardSpeedMps < SafeImpactSpeed) return false;
            var self = Instance;
            if (self == null) { Boot(); self = Instance; }
            if (self == null) return false;
            if (Time.unscaledTime < self._nextImpact) return false;
            self._nextImpact = Time.unscaledTime + ImpactCooldown;
            SpaceSolarHeat.Instance?.DelayShieldRegen();

            float over = inwardSpeedMps - SafeImpactSpeed;
            float dmg = Mathf.Clamp(5f + over * 0.35f + over * over * 0.0025f, 5f, 220f);
            bounceMps = Mathf.Clamp(inwardSpeedMps * 0.22f + 3f, 3f, 28f);
            ImpactJolt = Mathf.Clamp01(0.35f + over / 180f);
            ApplyDamage(dmg, inwardSpeedMps);
            return true;
        }

        public static void ApplyDamage(float amount, float impactSpeedMps)
        {
            if (WreckInProgress || amount <= 0f) return;
            var x = XenoarchRuntime.Session?.Exploration;
            var s = SpaceFlightSettings.Active;
            if (x?.Ship == null || s == null) return;

            float shieldCap = Mathf.Max(1f, s.shields.capacity);
            float hullCap = Mathf.Max(1f, s.hull.capacity);
            float shieldLeft = Mathf.Max(0f, shieldCap - Mathf.Max(0f, x.Ship.shieldDamage));
            float absorbed = Mathf.Min(shieldLeft, amount);
            x.Ship.shieldDamage = Mathf.Min(shieldCap, Mathf.Max(0f, x.Ship.shieldDamage) + absorbed);
            float leftover = amount - absorbed;
            if (leftover > 0.01f)
                x.Ship.hullDamage = Mathf.Min(hullCap, Mathf.Max(0f, x.Ship.hullDamage) + leftover);
            x.NotifyChanged();

            float hullLeft = Mathf.Max(0f, hullCap - x.Ship.hullDamage);
            if (leftover > 0.01f)
                Toast.Show($"TERRAIN IMPACT  ·  {impactSpeedMps:0} m/s  ·  HULL {hullLeft:0}/{hullCap:0}", 2.5f);
            else
                Toast.Show($"TERRAIN IMPACT  ·  {impactSpeedMps:0} m/s  ·  SHIELD", 2f);

            if (hullLeft <= 0.01f)
            {
                var self = Instance;
                if (self == null) { Boot(); self = Instance; }
                self?.BeginWreck();
            }
        }

        void BeginWreck()
        {
            if (_wreckStarted || WreckInProgress) return;
            _wreckStarted = true;
            WreckInProgress = true;
            StartCoroutine(WreckRoutine());
        }

        IEnumerator WreckRoutine()
        {
            var d = SpaceFlightDirector.Instance;
            var p = d != null ? d.Pilot : null;
            if (p != null)
            {
                p.HaltMotion();
                p.BeginAutopilot();
                p.ReleaseControls();
            }
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            Toast.Show("HULL CRITICAL  ·  ship destroyed", 3f);
            SpawnBurst(d);
            EnsureFlash();
            float t = 0f;
            while (t < WreckSeconds)
            {
                t += Time.unscaledDeltaTime;
                float u = Mathf.Clamp01(t / WreckSeconds);
                if (_flash != null)
                {
                    float a = u < 0.18f ? Mathf.Lerp(0.15f, 0.92f, u / 0.18f) : Mathf.Lerp(0.92f, 1f, (u - 0.18f) / 0.82f);
                    _flash.color = new Color(1f, 0.82f, 0.55f, a);
                }
                if (_burst != null)
                {
                    float s = Mathf.Lerp(8f, 90f, u);
                    _burst.localScale = new Vector3(s, s, s);
                }
                yield return null;
            }
            var rt = XenoarchRuntime.Instance;
            if (rt != null) rt.ReturnToMainMenu();
            else
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            ClearWreckFlag();
        }

        void SpawnBurst(SpaceFlightDirector d)
        {
            var cam = d != null && d.CameraRig != null ? d.CameraRig.SpaceCamera : Camera.main;
            Vector3 pos = d != null && d.Origin != null ? d.Origin.FocusWorld : (cam != null ? cam.transform.position + cam.transform.forward * 20f : Vector3.zero);
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = "Ship Wreck Burst (runtime)";
            Object.Destroy(go.GetComponent<Collider>());
            go.transform.position = pos;
            go.transform.localScale = Vector3.one * 8f;
            var mr = go.GetComponent<MeshRenderer>();
            var sh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
            if (sh != null && mr != null)
            {
                _burstMat = new Material(sh) { name = "Ship Wreck Burst (runtime)", hideFlags = HideFlags.HideAndDontSave };
                if (_burstMat.HasProperty("_BaseColor")) _burstMat.SetColor("_BaseColor", new Color(1f, 0.7f, 0.25f, 0.85f));
                if (_burstMat.HasProperty("_Color")) _burstMat.SetColor("_Color", new Color(1f, 0.7f, 0.25f, 0.85f));
                mr.sharedMaterial = _burstMat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            if (d != null && d.Builder != null) d.Builder.ShowShipModel(false);
            _burst = go.transform;
            Object.Destroy(go, WreckSeconds + 0.3f);
        }

        void EnsureFlash()
        {
            if (_flash != null) return;
            var go = new GameObject("Ship Wreck Flash (runtime)");
            _flashCanvas = go.AddComponent<Canvas>();
            _flashCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _flashCanvas.sortingOrder = 32000;
            go.AddComponent<CanvasScaler>();
            var imgGo = new GameObject("Flash");
            imgGo.transform.SetParent(go.transform, false);
            _flash = imgGo.AddComponent<Image>();
            _flash.color = new Color(1f, 0.85f, 0.6f, 0.2f);
            var rt = _flash.rectTransform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            Object.DontDestroyOnLoad(go);
            Object.Destroy(go, WreckSeconds + 1.5f);
        }
    }
}
