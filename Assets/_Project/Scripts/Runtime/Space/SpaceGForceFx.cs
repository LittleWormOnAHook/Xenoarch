using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// t816: high-G vision on top of the existing UITK G-LOC overlay. A dedicated volume (vignette + chromatic
    /// aberration) adds the outer-edge smear / tunnel without touching cabin or landed-exterior colour grades.
    /// Eyelid blink and the fade live in <see cref="SpaceFlightHud"/>; this only drives the volume weights.
    /// </summary>
    [DefaultExecutionOrder(250)]
    public sealed class SpaceGForceFx : MonoBehaviour
    {
        Volume _vol;
        VolumeProfile _prof;
        Vignette _vignette;
        ChromaticAberration _chroma;
        float _shown;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (FindAnyObjectByType<SpaceGForceFx>() != null) return;
            var go = new GameObject("[G-Force Vision]");
            Object.DontDestroyOnLoad(go);
            go.AddComponent<SpaceGForceFx>();
        }

        void LateUpdate()
        {
            var s = SpaceFlightSettings.Active;
            var h = s != null ? s.hud : null;
            float start = h != null && h.gVignetteStartG > 0.1f ? h.gVignetteStartG : 3f;
            float full = h != null && h.gVignetteFullG > start ? h.gVignetteFullG : 6f;
            float vmax = h != null && h.gVignetteMax > 0.01f ? h.gVignetteMax : 0.62f;
            float bmax = h != null && h.gBlurMax > 0.01f ? h.gBlurMax : 0.55f;
            float g = SpaceFlightMeters.CurrentGForce;
            // Only while the flight HUD is up: landing / leaving the helm / autoland hide it, and the vision must ease out then.
            float target = SpaceFlightHud.Visible ? Mathf.Clamp01((g - start) / Mathf.Max(0.1f, full - start)) : 0f;
            _shown = Mathf.MoveTowards(_shown, target, Time.unscaledDeltaTime * 6f);
            Ensure();
            if (_vol == null) return;
            bool on = _shown > 0.01f;
            _vol.enabled = on;
            if (!on) return;
            if (_vignette != null) { _vignette.intensity.Override(_shown * vmax); _vignette.smoothness.Override(0.45f); _vignette.rounded.Override(true); }
            if (_chroma != null) _chroma.intensity.Override(_shown * bmax);
        }

        void Ensure()
        {
            if (_vol != null) return;
            var go = new GameObject("[G-Force Volume]");
            go.transform.SetParent(transform, false);
            _vol = go.AddComponent<Volume>();
            _vol.isGlobal = true;
            _vol.priority = 40f; // above helm / landed-exterior grades, below Tony''s Moon entry FX
            _vol.weight = 1f;
            _prof = ScriptableObject.CreateInstance<VolumeProfile>();
            _prof.name = "VP_GForceVision (runtime)";
            _prof.hideFlags = HideFlags.HideAndDontSave;
            _vignette = _prof.Add<Vignette>(true);
            _vignette.color.Override(Color.black);
            _vignette.center.Override(new Vector2(0.5f, 0.5f));
            _chroma = _prof.Add<ChromaticAberration>(true);
            _vol.sharedProfile = _prof;
            _vol.enabled = false;
        }

        void OnDestroy()
        {
            if (_prof != null) Destroy(_prof);
        }
    }
}