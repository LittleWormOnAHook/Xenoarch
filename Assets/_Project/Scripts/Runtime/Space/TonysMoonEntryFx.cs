using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// First-pass airless entry: a thin dust/haze veil, a mild amber vignette, and a light camera shake that
    /// hides the orbit-sphere to surface-patch swap. Atmospheric worlds can later swap this for a cloud punch-through
    /// and a stronger plasma/heat pass (reusing <see cref="SpaceSolarHeat"/> glow and vignette colours).
    /// </summary>
    public sealed class TonysMoonEntryFx : MonoBehaviour
    {
        public static TonysMoonEntryFx Instance { get; private set; }

        /// <summary>Current strength (0..1) of the entry veil. Read by the glass FX (heat / haze on the Plexstone Glass).</summary>
        public float Amount01 => _hazeA;
        /// <summary>Look of the entry veil that is playing (or played last).</summary>
        public AtmosphereEntryLook CurrentLook => _look;

        Canvas _canvas;
        Image _haze;
        Volume _vol;
        Vignette _vig;
        float _shake, _hazeA, _vigA;
        AtmosphereEntryLook _look = AtmosphereEntryCatalog.AirlessLight;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (Instance != null) return;
            var host = SpaceFlightDirector.Instance != null
                ? SpaceFlightDirector.Instance.gameObject
                : new GameObject("[Tony's Moon Entry FX]");
            if (host.GetComponent<TonysMoonEntryFx>() == null)
                host.AddComponent<TonysMoonEntryFx>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        void LateUpdate()
        {
            if (_shake <= 0.001f) return;
            var o = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Origin : null;
            if (o == null) return;
            float t = Time.unscaledTime * 17f;
            var j = Quaternion.Euler(Mathf.Sin(t) * _shake, Mathf.Sin(t * 1.37f) * _shake, Mathf.Sin(t * 0.71f) * _shake * 0.4f);
            o.FocusRotation = o.FocusRotation * j;
        }

        public IEnumerator PlayAirlessEntry(float seconds)
        {
            return Play(AtmosphereEntryCatalog.AirlessLight, seconds);
        }

        public IEnumerator PlayAirlessLift(float seconds)
        {
            return Play(AtmosphereEntryCatalog.AirlessLight, Mathf.Max(0.4f, seconds), 0.55f, 0.5f);
        }

        /// <summary>Brief boundary flash when leaving the close-up shell back into space.</summary>
        public IEnumerator PlayExit(AtmosphereEntryLook look, float seconds)
        {
            return Play(look, Mathf.Max(0.4f, seconds), 1f, 0.45f);
        }

        /// <summary>Sharp, short camera bob used at the instant of touchdown. No veil.</summary>
        public IEnumerator PlayTouchdownThud(float seconds = 0.22f, float shakeDeg = 1.6f)
        {
            seconds = Mathf.Clamp(seconds, 0.08f, 0.6f);
            Ensure();
            float t = 0f;
            while (t < seconds)
            {
                t += Time.unscaledDeltaTime;
                float k = 1f - Mathf.Clamp01(t / seconds);
                k *= k; // crisp decay
                _shake = shakeDeg * k;
                _hazeA = 0f;
                _vigA = 0f;
                if (_haze != null)
                {
                    var c = _haze.color;
                    _haze.color = new Color(c.r, c.g, c.b, 0f);
                    _haze.raycastTarget = false;
                }
                if (_vig != null) _vig.intensity.Override(0f);
                yield return null;
            }
            _shake = 0f;
        }

        /// <summary>Play a composition-driven entry veil. <paramref name="peakMul"/> scales the peak (1 = the profile's authored strength; keep Tony's Moon at 1, light).</summary>
        public IEnumerator Play(AtmosphereEntryLook look, float seconds, float peakMul = 1f, float shakeDeg = 1.1f)
        {
            _look = look;
            seconds = Mathf.Max(0.8f, seconds);
            peakMul = Mathf.Max(0.05f, peakMul);
            Ensure();
            float half = seconds * 0.55f;
            float t = 0f;
            while (t < seconds)
            {
                t += Time.unscaledDeltaTime;
                float u = Mathf.Clamp01(t / half);
                float down = t < half ? u : 1f - Mathf.Clamp01((t - half) / Mathf.Max(0.1f, seconds - half));
                float amount = (t < half ? Mathf.SmoothStep(0f, 1f, u) : Mathf.SmoothStep(0f, 1f, down)) * peakMul;
                Set(amount, t < half ? shakeDeg : shakeDeg * 0.64f);
                yield return null;
            }
            Set(0f, 0f);
        }

        void Set(float amount, float shakeDeg)
        {
            _hazeA = amount;
            _vigA = amount * _look.vignetteIntensity;
            _shake = amount * shakeDeg * _look.shakeScale;
            if (_haze != null)
            {
                var c = _look.veilColor;
                _haze.color = new Color(c.r, c.g, c.b, Mathf.Clamp01(amount * _look.veilAlpha));
                _haze.raycastTarget = amount > 0.6f;
            }
            if (_vig != null)
            {
                _vig.intensity.Override(_vigA);
                _vig.color.Override(_look.vignetteColor);
            }
        }

        void Ensure()
        {
            if (_haze == null)
            {
                var go = new GameObject("[Tony's Moon Haze]");
                DontDestroyOnLoad(go);
                _canvas = go.AddComponent<Canvas>();
                _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                _canvas.sortingOrder = 31900;
                go.AddComponent<CanvasScaler>().uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                var img = new GameObject("Haze", typeof(Image));
                img.transform.SetParent(go.transform, false);
                var rt = img.GetComponent<RectTransform>();
                rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
                _haze = img.GetComponent<Image>();
                _haze.color = new Color(0.55f, 0.48f, 0.38f, 0f);
                _haze.raycastTarget = false;
            }
            if (_vol == null)
            {
                var go = new GameObject("[Tony's Moon Entry Volume]");
                DontDestroyOnLoad(go);
                _vol = go.AddComponent<Volume>();
                _vol.isGlobal = true;
                _vol.priority = 80f;
                _vol.weight = 1f;
                var p = ScriptableObject.CreateInstance<VolumeProfile>();
                p.hideFlags = HideFlags.HideAndDontSave;
                _vol.sharedProfile = p;
                _vig = p.Add<Vignette>(true);
                _vig.intensity.Override(0f);
                _vig.smoothness.Override(0.45f);
            }
        }
    }
}
