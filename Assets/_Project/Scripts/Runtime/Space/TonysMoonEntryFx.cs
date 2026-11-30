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

        Canvas _canvas;
        Image _haze;
        Volume _vol;
        Vignette _vig;
        float _shake, _hazeA, _vigA;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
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
            seconds = Mathf.Max(0.8f, seconds);
            Ensure();
            float half = seconds * 0.55f;
            float t = 0f;
            while (t < seconds)
            {
                t += Time.unscaledDeltaTime;
                float u = Mathf.Clamp01(t / half);
                float down = t < half ? u : 1f - Mathf.Clamp01((t - half) / Mathf.Max(0.1f, seconds - half));
                // Peak in the middle of the descent so the swap is covered, then clear for touchdown.
                if (t < half) Set(Mathf.SmoothStep(0f, 1f, u), 1.1f);
                else Set(Mathf.SmoothStep(0f, 1f, down), 0.7f);
                yield return null;
            }
            Set(0f, 0f);
        }

        public IEnumerator PlayAirlessLift(float seconds)
        {
            seconds = Mathf.Max(0.4f, seconds);
            Ensure();
            float t = 0f;
            while (t < seconds)
            {
                t += Time.unscaledDeltaTime;
                float u = Mathf.Clamp01(t / seconds);
                float a = u < 0.45f ? u / 0.45f : 1f - (u - 0.45f) / 0.55f;
                Set(Mathf.Clamp01(a) * 0.55f, 0.5f);
                yield return null;
            }
            Set(0f, 0f);
        }

        void Set(float amount, float shakeDeg)
        {
            _hazeA = amount;
            _vigA = amount * 0.35f;
            _shake = amount * shakeDeg;
            if (_haze != null)
            {
                // Dust/haze, not a hard black cut. Pale tan, denser in the middle of the pass.
                _haze.color = new Color(0.55f, 0.48f, 0.38f, Mathf.Clamp01(amount * 0.82f));
                _haze.raycastTarget = amount > 0.6f;
            }
            if (_vig != null)
            {
                _vig.intensity.Override(_vigA);
                _vig.color.Override(new Color(0.72f, 0.48f, 0.28f, 1f));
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
