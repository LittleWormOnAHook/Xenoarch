using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Variable engine sound while flying (both views). Three looping layers, all 2D:
    /// engine (low idle hum that rises in volume and pitch with thrust), thrust (hiss / roar following the throttle;
    /// reverse and strafe quieter) and boost (louder, higher layer), plus a one-shot when boost kicks in.
    /// Cockpit view low-passes everything (hull muffle). Every number is in SpaceFlightSettings.thrusterAudio.
    /// </summary>
    [DefaultExecutionOrder(170)]
    public sealed class SpaceThrusterAudio : MonoBehaviour
    {
        sealed class Layer
        {
            public AudioSource src; public AudioLowPassFilter lp; public float vol, pitch = 1f;
        }

        Layer _engine, _thrust, _boost, _oneShot;
        Layer[] _all;
        float _fade, _cutoff = 22000f, _lastBoostStart = -99f;
        bool _wasBoosting;

        public float EngineVolume => _engine != null && _engine.src != null ? _engine.src.volume : 0f;

        Layer Make(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var l = new Layer { src = go.AddComponent<AudioSource>(), lp = go.AddComponent<AudioLowPassFilter>() };
            l.src.playOnAwake = false; l.src.loop = true; l.src.spatialBlend = 0f; l.src.priority = 40; l.src.volume = 0f;
            l.src.dopplerLevel = 0f;
            l.lp.cutoffFrequency = 22000f;
            return l;
        }

        void Awake()
        {
            _engine = Make("ThrusterAudio_Engine");
            _thrust = Make("ThrusterAudio_Thrust");
            _boost = Make("ThrusterAudio_Boost");
            _oneShot = Make("ThrusterAudio_OneShot");
            _oneShot.src.loop = false;
            _all = new[] { _engine, _thrust, _boost, _oneShot };
        }

        static void Loop(Layer l, AudioClip clip, SpaceFlightSettings.ThrusterAudioSettings c)
        {
            if (l.src.clip != clip) { l.src.Stop(); l.src.clip = clip; }
            l.src.outputAudioMixerGroup = c.mixerGroup;
            if (clip == null) return;
            if (l.src.volume > 0.0005f) { if (!l.src.isPlaying) { l.src.time = Random.Range(0f, clip.length * 0.9f); l.src.Play(); } }
            else if (l.src.isPlaying) l.src.Stop();
        }

        void Update()
        {
            var s = SpaceFlightSettings.Active;
            var d = SpaceFlightDirector.Instance;
            var p = d != null ? d.Pilot : null;
            if (s == null || p == null) return;
            var c = s.thrusterAudio;
            float dt = Time.unscaledDeltaTime;
            bool on = c.enabled && p.Controlling && Time.timeScale > 0f;
            _fade = Mathf.MoveTowards(_fade, on ? 1f : 0f, dt / Mathf.Max(0.01f, c.fadeSeconds));

            var t = p.Thrust;
            float fwd = Mathf.Clamp01(t.z), rev = Mathf.Clamp01(-t.z);
            float lat = Mathf.Max(Mathf.Abs(t.x), Mathf.Abs(t.y));
            float turn = Mathf.Clamp01(p.AngularVelocity.magnitude / Mathf.Max(1f, s.ion.yawRate));
            float drive = Mathf.Clamp01(fwd + rev * c.reverseScale + lat * c.strafeScale + turn * c.turnScale);
            float boost = p.Boost;

            bool third = SpaceShipPilot.ThirdPerson;
            float viewVol = third ? 1f : c.cockpitVolume;
            float master = c.masterVolume * viewVol * _fade;

            float k = 1f - Mathf.Exp(-dt / Mathf.Max(0.01f, c.blendSeconds));
            Blend(_engine, Mathf.Lerp(c.idleVolume, c.engineVolume, drive) * master,
                Mathf.Lerp(c.enginePitchIdle, c.enginePitchFull, drive) + c.boostEnginePitchAdd * boost, k);
            Blend(_thrust, c.thrustVolume * drive * master, Mathf.Lerp(c.thrustPitchMin, c.thrustPitchMax, drive), k);
            Blend(_boost, c.boostVolume * boost * master, Mathf.Lerp(c.boostPitchMin, c.boostPitchMax, boost), k);

            float wantCut = third ? c.thirdPersonCutoffHz : (c.cockpitMuffle ? c.cockpitCutoffHz : 22000f);
            _cutoff = Mathf.Lerp(_cutoff, wantCut, k);
            foreach (var l in _all) l.lp.cutoffFrequency = _cutoff;

            Loop(_engine, c.engineLoop, c);
            Loop(_thrust, c.thrustLoop, c);
            Loop(_boost, c.boostLoop, c);

            bool boosting = (p.BoostHeld || p.SublightEngaged) && on;   // boost or sublight spool kicks in
            if (boosting && !_wasBoosting && c.boostStart != null && Time.unscaledTime - _lastBoostStart >= c.boostStartCooldown)
            {
                _oneShot.src.outputAudioMixerGroup = c.mixerGroup;
                _oneShot.src.PlayOneShot(c.boostStart, c.boostStartVolume * c.masterVolume * viewVol);
                _lastBoostStart = Time.unscaledTime;
            }
            _wasBoosting = boosting;
        }

        static void Blend(Layer l, float vol, float pitch, float k)
        {
            l.vol = Mathf.Lerp(l.vol, vol, k);
            l.pitch = Mathf.Lerp(l.pitch, pitch, k);
            l.src.volume = l.vol < 0.0005f ? 0f : l.vol;
            l.src.pitch = Mathf.Max(0.01f, l.pitch);
        }
    }
}
