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
    /// or T-tagged body. Releasing early cancels the windup. On completion a warped boom crossfades
    /// into the existing FTL warp loop and <see cref="CockpitHelm.Engage"/> runs the usual travel sequence.
    /// </summary>
    [DefaultExecutionOrder(160)]
    public sealed class SpaceFtlPilotJump : MonoBehaviour
    {
        public bool Winding { get; private set; }
        public float Windup01 { get; private set; }

        float _held;
        bool _started;
        AudioSource _whoosh, _hum;
        GameObject _audioRoot;

        static SpaceFlightSettings S => SpaceFlightSettings.Active;
        static SpaceFlightDirector D => SpaceFlightDirector.Instance;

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
                BeginAudio();
                EnsureSeq().BeginWindupPreview(PlayerRigLocator.Find());
                d.SetMode(SpaceFlightMode.FtlSpool);
                d.SetDrive(SpaceDrive.Ftl);
                var dest = NameOf(out var to) ? to.displayName : "destination";
                Toast.Show($"FTL winding up: {dest}. Hold {s.ftl.holdSeconds:0.#} s (release to cancel).", 2.5f);
            }

            _held += Time.unscaledDeltaTime;
            float need = Mathf.Max(0.5f, s.ftl.holdSeconds);
            Windup01 = Mathf.Clamp01(_held / need);
            Winding = true;
            TickAudio(Windup01);
            EnsureSeq().TickWindupPreview(Windup01);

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

        void BeginAudio()
        {
            StopAudio();
            _audioRoot = new GameObject("[FTL Pilot Windup]");
            Object.DontDestroyOnLoad(_audioRoot);
            _whoosh = _audioRoot.AddComponent<AudioSource>();
            _whoosh.clip = FtlPilotSfx.WhooshOrSynth();
            _whoosh.loop = true; _whoosh.spatialBlend = 0f; _whoosh.volume = 0f; _whoosh.pitch = 0.7f;
            _whoosh.Play();
            var humGo = new GameObject("hum");
            humGo.transform.SetParent(_audioRoot.transform, false);
            _hum = humGo.AddComponent<AudioSource>();
            _hum.clip = FtlPilotSfx.HumOrSynth();
            _hum.loop = true; _hum.spatialBlend = 0f; _hum.volume = 0f; _hum.pitch = 0.8f;
            _hum.Play();
        }

        void TickAudio(float k)
        {
            if (_whoosh != null) { _whoosh.volume = 0.15f + 0.7f * k; _whoosh.pitch = 0.7f + 0.7f * k; }
            if (_hum != null) { _hum.volume = 0.1f + 0.45f * k; _hum.pitch = 0.8f + 0.5f * k; }
        }

        void StopAudio()
        {
            if (_audioRoot != null) Object.Destroy(_audioRoot);
            _audioRoot = null; _whoosh = null; _hum = null;
        }

        void Cancel(bool toast)
        {
            if (!Winding && !_started) return;
            Winding = false; Windup01 = 0f; _started = false; _held = 0f;
            StopAudio();
            var d = D;
            if (d != null && (d.Mode == SpaceFlightMode.FtlSpool))
            {
                d.SetMode(SpaceFlightMode.Flying);
                d.SetDrive(SpaceDrive.Ion);
            }
            var seqCancel = ShipFtlSequence.Active ?? Object.FindAnyObjectByType<ShipFtlSequence>();
            if (seqCancel != null) seqCancel.CancelWindupPreview();
            if (toast) Toast.Show("FTL cancelled.", 2f);
        }

        void Commit()
        {
            Winding = false; Windup01 = 1f;
            // Leave windup audio running a moment; Engage starts the warp loop and boom.
            if (!TryGetDestination(out var to))
            {
                Cancel(false);
                return;
            }
            var d = D;
            var p = d != null ? d.Pilot : null;
            if (p != null && p.SublightEngaged) p.DropSublightForFtl();
            var seqEnd = ShipFtlSequence.Active ?? Object.FindAnyObjectByType<ShipFtlSequence>();
            if (seqEnd != null) seqEnd.CancelWindupPreview();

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
            StopAudio();
            if (!ok)
            {
                if (d != null) { d.SetMode(SpaceFlightMode.Flying); d.SetDrive(SpaceDrive.Ion); }
                Toast.Show("The helm couldn't engage. Use the ship console or map JUMP.", 4f);
            }
        }


        ShipFtlSequence EnsureSeq()
        {
            var d = D;
            var host = d != null ? d.gameObject : gameObject;
            var seq = host.GetComponent<ShipFtlSequence>() ?? host.AddComponent<ShipFtlSequence>();
            return seq;
        }

        void OnDisable() => Cancel(false);
    }
}
