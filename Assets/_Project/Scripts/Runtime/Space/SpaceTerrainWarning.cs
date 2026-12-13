using DMI.Xenoarch.UI;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>Warning only: predicts a damaging radial impact for the currently flown ship or shuttle.</summary>
    public sealed class SpaceTerrainWarning : MonoBehaviour
    {
        AudioSource _audio;
        AudioClip _tone;
        float _nextCheck, _nextBeep, _nextToast;

        void Update()
        {
            if (Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 0.1f;
            var d = SpaceFlightDirector.Instance;
            var p = d != null ? d.Pilot : null;
            if (d == null || p == null || !p.Controlling || p.AutopilotActive || d.Mode != SpaceFlightMode.Flying ||
                d.Builder == null || d.Origin == null || TonysMoonLanding.AnyTouchedDown || TonysMoonLanding.IsDescending) return;
            foreach (var pair in d.Builder.Bodies)
            {
                var body = pair.Value;
                if (body == null || body.kind != SpaceAnchor.Kind.Body || body.radius <= 0f) continue;
                var radial = d.Origin.Focus - body.position;
                if (radial.SqrMagnitude < 1.0) continue;
                var up = radial.Normalized.ToVector3();
                float inward = -Vector3.Dot(p.Velocity, up);
                if (inward < 12f) continue;
                float surface = body.radius;
                if (TonysMoonApproach.IsClose && body.id == TonysMoonApproach.ActiveBodyId)
                    surface = TonysMoonLanding.SampledSurfaceRadius(up);
                float clearance = (float)radial.Magnitude - surface - Mathf.Clamp(d.Builder.ShipModelBottom, 0.5f, 12f);
                float warningDistance = Mathf.Clamp(inward * 3f, 50f, 1200f);
                if (clearance > warningDistance) continue;
                if (Time.unscaledTime >= _nextToast)
                {
                    _nextToast = Time.unscaledTime + 3f;
                    Toast.Show("TERRAIN AHEAD  ·  PULL UP", 2f);
                }
                if (Time.unscaledTime >= _nextBeep)
                {
                    _nextBeep = Time.unscaledTime + (clearance < inward * 1.5f ? 0.35f : 0.75f);
                    PlayBeep();
                }
                return;
            }
        }

        void PlayBeep()
        {
            if (_audio == null)
            {
                _audio = gameObject.AddComponent<AudioSource>();
                _audio.playOnAwake = false; _audio.spatialBlend = 0f; _audio.volume = 0.25f;
            }
            if (_tone == null)
            {
                const int rate = 22050, length = 2646;
                var samples = new float[length];
                for (int i = 0; i < length; i++)
                {
                    float t = i / (float)rate;
                    float envelope = Mathf.Min(1f, i / 100f) * Mathf.Min(1f, (length - 1 - i) / 200f);
                    samples[i] = Mathf.Sin(2f * Mathf.PI * 660f * t) * envelope * 0.5f;
                }
                _tone = AudioClip.Create("Terrain proximity warning", length, 1, rate, false);
                _tone.SetData(samples, 0);
            }
            _audio.PlayOneShot(_tone);
        }

        void OnDestroy() { if (_tone != null) Destroy(_tone); }
    }
}
