using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// While piloting, hold F (keys.ftlJump) for ftl.holdSeconds (default 3) to jump to the plotted
    /// or T-tagged body. Releasing early cancels the charge. The committed jump starts the travel and effects sequence.
    /// </summary>
    [DefaultExecutionOrder(160)]
    public sealed class SpaceFtlPilotJump : MonoBehaviour
    {
        public bool Winding { get; private set; }
        public float Windup01 { get; private set; }

        float _held;
        FtlEngageHud _hud;
        bool _started;
        AudioSource _windupWhoosh, _windupHum;
        GameObject _windupAudio;

        static SpaceFlightSettings S => SpaceFlightSettings.Active;
        static SpaceFlightDirector D => SpaceFlightDirector.Instance;

        void Awake() { _hud = FtlEngageHud.Ensure(transform); }

        void Update()
        {
            var s = S; var d = D;
            if (s == null || d == null || d.Pilot == null) { Cancel(false); return; }
            var p = d.Pilot;
            var kb = Keyboard.current;
            var key = s.keys.ftlJump;
            bool held = p.Controlling && !p.AutopilotActive && kb != null && key != Key.None && kb[key].isPressed;
            var seq = ShipFtlSequence.Active;
            if (seq != null && seq.Running) { Cancel(false); return; }

            if (!held)
            {
                if (_started) Cancel(true);
                _held = 0f;
                _started = false;
                return;
            }

            if (!_started)
            {
                if (ShuttleFlight.IsFlownCraft)
                {
                    if (kb[key].wasPressedThisFrame) ShuttleFlight.DeniesDrive("FTL");   // flyable shuttle: ion only
                    return;
                }
                var xFuel = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
                if (xFuel != null && xFuel.Ship != null && ShuttleTanks.IsEmpty(xFuel.Ship.fuel))
                {
                    if (kb[key].wasPressedThisFrame) Toast.Show("FTL needs fuel.", 3f);
                    return;
                }
                if (!TryGetDestination(out _))
                {
                    // Don't start a windup we can't finish; tell the player once on press.
                    if (kb[key].wasPressedThisFrame)
                        Toast.Show("FTL needs a plotted course or a T-tagged destination.", 3f);
                    return;
                }
                _started = true;
                _held = 0f;
                StartWindupAudio();
                d.SetMode(SpaceFlightMode.FtlSpool);
                d.SetDrive(SpaceDrive.Ftl);
                var dest = NameOf(out var to) ? to.displayName : "destination";
                if (_hud != null && s.ftl.engageHud) _hud.Begin(dest.ToUpperInvariant(), key.ToString());   // text-only readout under the objective tracker
                else Toast.Show($"FTL winding up: {dest}. Hold {s.ftl.holdSeconds:0.#} s (release to cancel).", 2.5f);
                if (s.ftl.engageBoom) FtlEngageBoom.Warm();   // build the clip now so nothing hitches when it plays
            }

            _held += Time.unscaledDeltaTime;
            float need = Mathf.Max(0.5f, s.ftl.holdSeconds);
            Windup01 = Mathf.Clamp01(_held / need);
            if (_hud != null) _hud.Progress(Windup01);
            Winding = true;
            _windupWhoosh.volume = 0.15f + Windup01 * 0.7f;
            _windupWhoosh.pitch = 0.7f + Windup01 * 0.7f;
            _windupHum.volume = 0.1f + Windup01 * 0.45f;
            _windupHum.pitch = 0.8f + Windup01 * 0.5f;

            if (_held >= need)
            {
                _started = false;
                _held = 0f;
                Commit();
            }
        }

        bool NameOf(out CelestialBodyDefinition to) => TryGetDestination(out to);

        static bool TryGetDestination(out CelestialBodyDefinition to)
        {
            to = null;
            var x = XenoarchRuntime.Session?.Exploration;
            if (x == null) return false;
            to = x.PlottedBody;
            if (to != null)
            {
                if (x.CanTravel(to, out var plottedWhy)) return true;
                Toast.Show(plottedWhy ?? "Can't jump there.", 3f);
                to = null;
                return false;
            }
            // A locked (but not yet plotted) body can be plotted now.
            var tg = D != null ? D.Targeting : null;
            var locked = tg != null ? tg.Locked : null;
            var body = locked != null ? locked.body : null;
            if (body == null) return false;
            if (!x.PlotCourse(body, out var why))
            {
                Toast.Show(why ?? "Can't plot that course.", 3f);
                return false;
            }
            to = x.PlottedBody;
            if (to == null)
            {
                Toast.Show("Can't jump there.", 3f);
                return false;
            }
            if (x.CanTravel(to, out var lockWhy)) return true;
            Toast.Show(lockWhy ?? "Can't jump there.", 3f);
            to = null;
            return false;
        }

        void Cancel(bool toast)
        {
            if (!Winding && !_started) return;
            Winding = false; Windup01 = 0f; _started = false; _held = 0f;
            StopWindupAudio();
            var d = D;
            if (d != null && (d.Mode == SpaceFlightMode.FtlSpool))
            {
                d.SetMode(SpaceFlightMode.Flying);
                d.SetDrive(SpaceDrive.Ion);
            }
            var sc = S;
            if (toast)
            {
                if (_hud != null && sc != null && sc.ftl.engageHud) _hud.Cancelled();
                else Toast.Show("FTL cancelled.", 2f);
            }
            else if (_hud != null) _hud.Hide();
        }

        void Commit()
        {
            if (!TryGetDestination(out var to))
            {
                Cancel(false);
                return;
            }
            Winding = false; Windup01 = 1f;
            StopWindupAudio();
            var d = D;
            var p = d != null ? d.Pilot : null;
            if (p != null && p.SublightEngaged) p.DropSublightForFtl();

            var helm = Object.FindAnyObjectByType<CockpitHelm>(FindObjectsInactive.Include);
            bool ok = false;
            if (helm != null) ok = helm.Engage(fromPilotHold: true);
            else
            {
                // No helm in the loaded scenes: still run the sequence on a temporary host.
                var host = d != null ? d.gameObject : gameObject;
                var seq = host.GetComponent<ShipFtlSequence>() ?? host.AddComponent<ShipFtlSequence>();
                var rig = PlayerRigLocator.Find();
                var dir = rig != null ? rig.ViewCamera.transform.forward : Vector3.forward;
                ok = seq.Play(rig, to, dir, skipSpool: true, playBoom: true);
            }
            if (ok)
            {
                // The 3 s hold completed: flash the meter and play the deep reverberating boom exactly once.
                if (_hud != null) _hud.Engaged();
                var sc = S;
                if (sc != null && sc.ftl.engageBoom) FtlEngageBoom.Play(sc.ftl.engageBoomVolume);
            }
            if (!ok)
            {
                if (_hud != null) _hud.Hide();
                if (d != null) { d.SetMode(SpaceFlightMode.Flying); d.SetDrive(SpaceDrive.Ion); }
                Toast.Show("The helm couldn't engage. Use the ship console or map JUMP.", 4f);
            }
        }


        void StartWindupAudio()
        {
            _windupAudio = new GameObject("[FTL Pilot Windup]");
            _windupAudio.transform.SetParent(transform, false);
            _windupWhoosh = PlayWindupLoop(_windupAudio, FtlPilotSfx.WhooshOrSynth(), 0.15f, 0.7f);
            _windupHum = PlayWindupLoop(_windupAudio, FtlPilotSfx.HumOrSynth(), 0.1f, 0.8f);
        }

        static AudioSource PlayWindupLoop(GameObject root, AudioClip clip, float volume, float pitch)
        {
            var source = root.AddComponent<AudioSource>();
            source.clip = clip;
            source.loop = true;
            source.spatialBlend = 0f;
            source.volume = volume;
            source.pitch = pitch;
            source.Play();
            return source;
        }

        void StopWindupAudio()
        {
            if (_windupAudio != null) Destroy(_windupAudio);
            _windupAudio = null;
        }

        void OnDisable() => Cancel(false);
    }
}
