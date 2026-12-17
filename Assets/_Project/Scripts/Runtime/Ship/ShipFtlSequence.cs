using System.Collections;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// In-ship FTL jump. Spool (the player turns to face the window, the swirl tunnel fades in), jump (swirling streak
    /// tunnel, skewed star streaks and dust rushing past the window, lens distortion, chromatic aberration, bloom, FOV
    /// kick; length scales with distance, min 5 s), arrival at the midpoint (fuel spent,
    /// sky swapped to the destination's orbit sky), drop-out flash. Then an autosave. Everything is runtime-only and
    /// cleaned up afterwards.
    /// </summary>
    public sealed class ShipFtlSequence : MonoBehaviour
    {
        public float spoolSeconds = 1.4f;
        public float dropSeconds = 0.9f;
        const float HoldTunnelLevel = 0.55f;
        public string autosaveSlot = "auto";

        [Header("Jump duration (scales with distance)")]
        [Tooltip("Jump time for a hop of ~0 AU (e.g. Earth to the Moon). Never shorter than this.")] public float minJumpSeconds = 5f;
        [Tooltip("Jump time at farDistanceAU and beyond.")] public float maxJumpSeconds = 15f;
        [Tooltip("Distance (AU) that gets maxJumpSeconds.")] public float farDistanceAU = 30f;
        [Tooltip("Maps distance (0 = here, 1 = farDistanceAU) to duration (0 = min, 1 = max).")]
        public AnimationCurve durationCurve = new AnimationCurve(new Keyframe(0f, 0f, 0f, 4f), new Keyframe(0.1f, 0.35f, 1.5f, 1.5f), new Keyframe(1f, 1f, 0.4f, 0f));

        [Header("Star streaks")]
        public float streakSpeed = 220f;
        [Tooltip("Sideways (orbital) speed of the streaks around the view axis, radians/sec. 0 = purely radial; higher = more skewed, curving with the tunnel swirl.")]
        [Range(0f, 3f)] public float streakSwirl = 1.2f;
        [Tooltip("Streak stretch: length multiplier on the particle velocity.")] [Range(0.02f, 0.3f)] public float streakStretch = 0.11f;

        [Header("Swirl tunnel")]
        public bool tunnel = true;
        [Tooltip("Also show the ship's ftlDustPrefab (Creepy Cat Particle_Dust_Space: huge grey nebula sprites). Off by default: it washes the tunnel out grey.")]
        public bool vendorDust = false;
        [Tooltip("How fast the tunnel streaks rush toward the window (texture repeats/sec).")] public float tunnelRushSpeed = 1.6f;
        [Tooltip("How fast the tunnel rotates around the view axis (turns/sec). Same direction as the star streak swirl.")] public float tunnelSpin = 0.12f;
        [Range(0f, 4f)] public float tunnelBrightness = 1.6f;
        [Tooltip("Bright cyan-white core with a violet / blue inner ring at the tunnel's vanishing point.")] public bool tunnelCore = true;
        [Range(0f, 8f)] public float coreBrightness = 3.2f;

        /// <summary>Jump (hyperspace) seconds for a given distance: min at 0 AU, max at farDistanceAU, never below 5 s.</summary>
        public float JumpSecondsFor(float au)
        {
            float k = Mathf.Clamp01(au / Mathf.Max(0.01f, farDistanceAU));
            float c = durationCurve != null && durationCurve.length > 0 ? Mathf.Clamp01(durationCurve.Evaluate(k)) : k;
            return Mathf.Max(5f, Mathf.Lerp(minJumpSeconds, Mathf.Max(minJumpSeconds, maxJumpSeconds), c));
        }

        [Header("Interstellar jump (t186u: a longer version of the same sequence)")]
        [Tooltip("Spool multiplier for a jump to another star system.")] public float interstellarSpoolScale = 2.5f;
        [Tooltip("Jump time for the nearest star systems.")] public float interstellarMinSeconds = 25f;
        [Tooltip("Jump time at interstellarFarLy and beyond.")] public float interstellarMaxSeconds = 45f;
        public float interstellarFarLy = 15f;

        /// <summary>Hyperspace seconds for a jump between star systems (always longer than any in-system hop).</summary>
        public float InterstellarSecondsFor(float ly) =>
            Mathf.Lerp(interstellarMinSeconds, Mathf.Max(interstellarMinSeconds, interstellarMaxSeconds), Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(ly / Mathf.Max(0.1f, interstellarFarLy))));

        public bool Running { get; private set; }
        public const string PanelId = "ftl";

        public enum Phase { Idle, Spool, Jump, Drop }
        public static ShipFtlSequence Active { get; private set; }
        public Phase CurrentPhase { get; private set; }
        public float JumpElapsed { get; private set; }
        public float JumpDuration { get; private set; }
        public float JumpProgress => JumpDuration > 0.001f ? Mathf.Clamp01(JumpElapsed / JumpDuration) : 0f;
        public bool HideDepartureView { get; private set; }
        /// <summary>Visual-only apparent travel of system anchors during the FTL departure.</summary>
        public Vector3 DepartureVisualOffset { get; private set; }
        public float DistanceLy { get; private set; }
        public float DistanceAU { get; private set; }
        public bool InterstellarJump { get; private set; }
        public float ReservedFuel { get; private set; }
        public CelestialBodyDefinition OriginBody { get; private set; }
        public CelestialBodyDefinition DestinationBody { get; private set; }
        public StarSystemDefinition OriginSystem { get; private set; }
        public StarSystemDefinition DestinationSystem { get; private set; }

        public bool Play(IPlayerRig rig, CelestialBodyDefinition to, Vector3 windowDir, bool skipSpool = false, bool playBoom = true)
        {
            if (Running || rig == null || to == null) return false;
            StartCoroutine(Run(rig, to, windowDir, skipSpool, playBoom));
            return true;
        }

        // t788: effect handles the safety teardown needs even if the sequence throws, is stopped, or the scene unloads.
        GameObject _fxRoot;
        Material _fxTun, _fxInner, _fxCore;
        bool _runCompleted;

        /// <summary>Runs the sequence and guarantees the tunnel, volume, flash and audio are torn down afterwards, whatever happens inside.</summary>
        IEnumerator Run(IPlayerRig rig, CelestialBodyDefinition to, Vector3 windowDir, bool skipSpool, bool playBoom)
        {
            _runCompleted = false;
            CancelWindupPreview(); // a pilot F-hold preview from any ShipFtlSequence instance must never outlive the jump
            var inner = RunCore(rig, to, windowDir, skipSpool, playBoom);
            try
            {
                while (true)
                {
                    bool more;
                    try { more = inner.MoveNext(); }
                    catch (System.Exception e) { Debug.LogException(e); break; }
                    if (!more) break;
                    yield return inner.Current;
                }
            }
            finally
            {
                TeardownFx(!_runCompleted);
            }
        }

        /// <summary>Idempotent. Destroys every FTL effect object and restores camera / input / sun / flight state.</summary>
        void TeardownFx(bool interrupted)
        {
            if (_fxTun != null) Destroy(_fxTun);
            if (_fxInner != null) Destroy(_fxInner);
            if (_fxCore != null) Destroy(_fxCore);
            _fxTun = _fxInner = _fxCore = null;
            if (_fxRoot != null) Destroy(_fxRoot);
            _fxRoot = null;
            CancelWindupPreview();
            AbortFtlSideEffects();
            Running = false;
            DepartureVisualOffset = Vector3.zero;
            CurrentPhase = Phase.Idle;
            if (Active == this) Active = null;
            if (interrupted)
            {
                Debug.LogWarning("[Xenoarch] FTL: sequence ended early; effects torn down.");
                try { var dir = SpaceFlightDirector.Instance; if (dir != null) dir.OnFtlDropped(); }
                catch (System.Exception e) { Debug.LogException(e); }
            }
        }

        IEnumerator RunCore(IPlayerRig rig, CelestialBodyDefinition to, Vector3 windowDir, bool skipSpool, bool playBoom)
        {
            Running = true;
            Active = this;
            CurrentPhase = Phase.Spool;
            HideDepartureView = false;
            DepartureVisualOffset = Vector3.zero;
            JumpElapsed = 0f;
            var session = XenoarchRuntime.Session;
            var x = session.Exploration;
            var shipDef = x.ShipDefinition;
            var cam = rig.ViewCamera;
            windowDir.y = 0f;
            if (windowDir.sqrMagnitude < 0.01f) windowDir = cam.transform.forward;
            windowDir.y = 0f; windowDir.Normalize();

            OriginBody = x.CurrentBody;
            OriginSystem = x.CurrentSystem;
            DestinationBody = to;
            DestinationSystem = x.Galaxy != null ? x.Galaxy.SystemOf(to.Id) : null;
            InterstellarJump = x.IsInterstellar(to);
            DistanceAU = x.DistanceAU(x.CurrentBody, to);
            DistanceLy = InterstellarJump ? x.DistanceLy(to) : 0f;
            ReservedFuel = x.FuelCost(to);
            bool interstellar = InterstellarJump;
            float au = DistanceAU, ly = DistanceLy;
            float jumpSeconds = interstellar ? InterstellarSecondsFor(ly) : JumpSecondsFor(au);
            JumpDuration = jumpSeconds;
            float spool = interstellar ? spoolSeconds * Mathf.Max(1f, interstellarSpoolScale) : spoolSeconds;
            Debug.Log(interstellar ? $"[Xenoarch] FTL: interstellar {ly:0.##} ly -> {jumpSeconds:0.0}s jump" : $"[Xenoarch] FTL: {au:0.###} AU -> {jumpSeconds:0.0}s jump");

            // Don't lock the seat. Only disable input while a standing player is turned to face the window.
            bool startedSeated = rig is IPlayerSeat st0 && st0.Seated;
            bool disabledInput = false;
            if (!startedSeated) { rig.SetInputEnabled(false); disabledInput = true; }
            var root = new GameObject("[FTL Sequence]");
            _fxRoot = root;
            SceneManager.MoveGameObjectToScene(root, gameObject.scene);
            Vector3 eye = cam.transform.position;

            // Effects
            var streaks = BuildStreaks(root.transform, eye, windowDir, shipDef != null ? shipDef.ftlStreakMaterial : null);
            GameObject dust = null;
            if (vendorDust && shipDef != null && shipDef.ftlDustPrefab != null)
            {
                dust = Instantiate(shipDef.ftlDustPrefab, eye + windowDir * 25f, Quaternion.LookRotation(-windowDir), root.transform);
                dust.SetActive(false);
            }
            // (The old spool glow, Creepy Cat Particle_Afterburner_Small, is no longer used: its Flare material is URP/Lit with
            // no texture, so it drew as small grey quads in the middle of the window.)
            Material tunnelMat = tunnel ? BuildTunnel(root.transform, eye, windowDir, 1f, TunnelTexture(), "FTL Tunnel") : null;
            // inner layer: a narrower violet / blue tube spinning faster -> thick, layered vortex
            Material innerMat = tunnel ? BuildTunnel(root.transform, eye, windowDir, 0.42f, TunnelTexture(true), "FTL Tunnel Inner") : null;
            if (innerMat != null) innerMat.SetTextureScale("_BaseMap", new Vector2(2f, 4f));
            Material coreMat = tunnel && tunnelCore ? BuildCore(root.transform, eye, windowDir) : null;
            _fxTun = tunnelMat; _fxInner = innerMat; _fxCore = coreMat;
            float tunnelSpinSign = -1f; // matches the streak orbit direction as seen from the cockpit
            var vol = BuildVolume(root, out var lens, out var ca, out var bloom);
            var audio = root.AddComponent<AudioSource>();
            audio.clip = shipDef != null && shipDef.ftlAudio != null ? shipDef.ftlAudio : MakeRumble();
            audio.loop = true; audio.volume = 0f; audio.spatialBlend = 0f; audio.Play();
            var flash = BuildFlash(root);
            float baseFov = cam.fieldOfView;
            _ftlCam = cam; _ftlBaseFov = baseFov; _ftlRig = rig;
            AttachFxRootToView(root, eye, windowDir);

            // Spool: turn to face the window, engines wind up. A piloted F-hold already did a 3 s windup, so skip it.
            var startRot = rig.Root.rotation;
            var faceRot = Quaternion.LookRotation(windowDir, Vector3.up);
            if (!skipSpool)
            {
                for (float t = 0f; t < spool; t += Time.deltaTime)
                {
                    float k = t / spool;
                    bool seatedNow = rig is IPlayerSeat st && st.Seated;
                    // Don't Teleport a seated player: Teleport calls EndSeat(). Re-check each frame so a mid-spool sit sticks.
                    if (!seatedNow) rig.Teleport(rig.Root.position, Quaternion.Slerp(startRot, faceRot, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(k * 1.5f))));
                    audio.volume = k * 0.35f; audio.pitch = 0.6f + k * 0.3f;
                    vol.weight = k * 0.25f;
                    TunnelTick(tunnelMat, Mathf.Clamp01((k - 0.4f) / 0.6f) * 0.35f, tunnelSpinSign, 0.4f);
                    TunnelTick(innerMat, Mathf.Clamp01((k - 0.6f) / 0.4f) * 0.25f, tunnelSpinSign * 1.8f, 0.5f, InnerTint);
                    CoreTick(coreMat, Mathf.Clamp01((k - 0.5f) / 0.5f) * 0.3f, t);
                    yield return null;
                }
            }

            if (disabledInput) { rig.SetInputEnabled(true); disabledInput = false; }

            // Jump — input stays enabled so the player can stand up or sit back down mid-flight.
            CurrentPhase = Phase.Jump;
            var d = SpaceFlightDirector.Instance;
            if (d != null) { d.SetMode(SpaceFlightMode.FtlJump); d.SetDrive(SpaceDrive.Ftl); }
            var origin = d != null ? d.Origin : null;
            var launchPosition = origin != null ? origin.Focus : default;
            Vector3 departureForward = origin != null ? origin.FocusRotation * Vector3.forward : windowDir;
            bool useDepartureMotion = skipSpool && origin != null && d.Pilot != null && !x.Ship.landed && !x.Ship.docked;
            if (useDepartureMotion)
            {
                var direction = origin.FocusRotation * Vector3.forward;
                if (d.Builder != null && d.Builder.TryGetBodyPosition(to.Id, out var target, out _))
                {
                    var toward = (target - launchPosition).Normalized.ToVector3();
                    if (toward.sqrMagnitude > 0.5f) direction = toward;
                }
                // Let normal pilot integration move the ship and enforce body clearance.
                float speed = Mathf.Max(40f, Vector3.Dot(d.Pilot.Velocity, direction));
                d.Pilot.SetExternalMotion(direction * speed, origin.FocusRotation);
            }
            float boomLen = Mathf.Clamp(SpaceFlightSettings.Active != null ? SpaceFlightSettings.Active.ftl.boomSeconds : 1.25f, 1f, 1.5f);
            AudioSource boomSrc = null;
            if (playBoom)
            {
                var boomGo = new GameObject("FTL Boom");
                boomGo.transform.SetParent(root.transform, false);
                boomSrc = boomGo.AddComponent<AudioSource>();
                boomSrc.clip = FtlPilotSfx.BoomOrSynth();
                boomSrc.loop = false; boomSrc.spatialBlend = 0f;
                boomSrc.pitch = 0.82f; // slight warp
                boomSrc.volume = 0.95f;
                if (!skipSpool) boomSrc.Play();
                audio.volume = 0f; audio.pitch = 0.85f;
            }
            var hud = CountdownHud.Show(interstellar ? $"INTERSTELLAR JUMP: {to.displayName}" : $"FTL: {to.displayName}", jumpSeconds, hum: false); // arrival countdown (beeps + chime)
            bool visualsStarted = !skipSpool;
            if (visualsStarted)
            {
                streaks.Play();
                DMI.Xenoarch.Galaxy.SunDirector.Hidden = true;
                if (dust != null) dust.SetActive(true);
            }
            float movedAt = useDepartureMotion ? -1f : 0f;
            bool arrived = false;
            var holdCfg = DMI.Xenoarch.SpaceFlight.SpaceFlightSettings.Active.arrivalHold;
            bool holdArrival = holdCfg != null && holdCfg.enabled;
            float holdLevel = 0f;   // tunnel level the jump eases to (0 = old fade-out; set at CommitTravel)
            for (float t = 0f; t < jumpSeconds; t += Time.deltaTime)
            {
                JumpElapsed = t;
                float k = t / jumpSeconds;
                if (!arrived)
                {
                    float departure = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / 1.5f));
                    DepartureVisualOffset = -departureForward * (400000f * departure);
                    if (!skipSpool && departure >= 0.999f) HideDepartureView = true;
                }
                if (movedAt < 0f && (origin.Focus - launchPosition).SqrMagnitude > 0.01)
                    movedAt = t;
                float opening = movedAt < 0f ? 0f : t - movedAt;
                float audioIn = skipSpool ? Mathf.SmoothStep(0f, 1f, opening / 0.85f) : 1f;
                float visualIn = skipSpool ? Mathf.SmoothStep(0f, 1f, (opening - 0.25f) / 0.85f) : 1f;
                if (!visualsStarted && visualIn > 0f)
                {
                    visualsStarted = true;
                    var emission = streaks.emission;
                    emission.rateOverTime = 0f;
                    streaks.Play();
                }
                if (skipSpool && !HideDepartureView && visualIn >= 0.99f)
                {
                    HideDepartureView = true;
                    DMI.Xenoarch.Galaxy.SunDirector.Hidden = true;
                    if (dust != null) dust.SetActive(true);
                    if (boomSrc != null && !FtlEngageBoom.RecentlyPlayed) boomSrc.Play();   // the pilot hold already played its own engage boom
                }
                float env = Mathf.Sin(Mathf.Clamp01(k) * Mathf.PI); // 0 -> 1 -> 0
                vol.weight = (0.25f + 0.75f * env) * visualIn;
                lens.intensity.value = -0.55f * env;
                ca.intensity.value = env;
                bloom.intensity.value = 2f + 5f * env;
                if (!CockpitFtlDisplays.ZoomBusy) cam.fieldOfView = baseFov + 14f * env * visualIn;
                float loopVol = 0.35f + 0.45f * env;
                float loopPitch = 0.9f + 0.5f * env;
                if (skipSpool)
                {
                    audio.volume = loopVol * audioIn;
                    audio.pitch = Mathf.Lerp(0.7f, loopPitch, audioIn);
                    if (boomSrc != null && HideDepartureView)
                        boomSrc.volume = 0.95f * (1f - Mathf.SmoothStep(0f, 1f, (opening - 1.1f) / boomLen));
                }
                else if (playBoom)
                {
                    float b = Mathf.Clamp01(t / Mathf.Max(0.05f, boomLen));
                    audio.volume = Mathf.Lerp(0f, loopVol, b);
                    audio.pitch = Mathf.Lerp(0.82f, loopPitch, b);
                    if (boomSrc != null) boomSrc.volume = 0.95f * (1f - Mathf.SmoothStep(0f, 1f, b));
                }
                else { audio.volume = loopVol; audio.pitch = loopPitch; }
                var em = streaks.emission; em.rateOverTime = Mathf.Lerp(600f, 5200f, env) * visualIn;
                if (hud != null) hud.Tick(t);
                // t770: with the arrival hold the tunnel eases to a held level instead of out, so it can stay up while the
                // destination streams in; the drop-out flash below takes it from there.
                float tin = Mathf.Clamp01(t / 0.8f), tout = Mathf.Lerp(holdLevel, 1f, Mathf.Clamp01((jumpSeconds - t) / 0.5f));
                float tunnelA = Mathf.Lerp(0.35f, 1f, tin) * Mathf.Lerp(0.7f, 1f, env) * tout * visualIn;
                TunnelTick(tunnelMat, tunnelA, tunnelSpinSign, 0.4f + 0.6f * tin);
                TunnelTick(innerMat, tunnelA * 0.9f, tunnelSpinSign * 1.8f, 0.6f + 0.9f * tin, InnerTint);
                CoreTick(coreMat, Mathf.Lerp(0.3f, 1f, tin) * Mathf.Lerp(0.75f, 1f, env) * tout * visualIn, t);
                if (!arrived && k >= 0.5f)
                {
                    arrived = true;
                    DepartureVisualOffset = Vector3.zero;
                    if (!x.CommitTravel(to, out var why)) Debug.LogWarning($"[Xenoarch] FTL: arrival failed ({why})");
                    else if (holdArrival)
                    {
                        // Build the destination system (planet, Park, close-up) now, culled behind the tunnel.
                        DMI.Xenoarch.SpaceFlight.SpaceArrivalGate.BeginFtlPreload(to.Id);
                        holdLevel = HoldTunnelLevel;
                    }
                    EnvironmentDirector.ApplySky(session, gameObject.scene.name);
                    DMI.Xenoarch.Galaxy.SunDirector.Refresh();       // new star distance / size / light
                    DMI.Xenoarch.Galaxy.OrbitViewDirector.Refresh(); // planet outside the window (if any)
                    Debug.Log($"[Xenoarch] FTL: arrived at {to.displayName} (fuel {x.Ship.fuel:0.#})");
                }
                yield return null;
            }

            JumpElapsed = jumpSeconds;

            // t770/t771: arrival hold. Keep the tunnel up (at least ftlMinExtraHoldSeconds, at most ftlMaxWaitSeconds)
            // until the destination planet / moon close-up has loaded and settled, then drop out.
            if (holdLevel > 0f && DMI.Xenoarch.SpaceFlight.SpaceArrivalGate.FtlPreloadActive)
            {
                float held = 0f;
                var emH = streaks.emission; emH.rateOverTime = 1500f;
                while (!DMI.Xenoarch.SpaceFlight.SpaceArrivalGate.FtlHoldDone(to.Id, held))
                {
                    float tj = jumpSeconds + held;
                    float holdA = 0.7f * holdLevel;
                    TunnelTick(tunnelMat, holdA, tunnelSpinSign, 1f);
                    TunnelTick(innerMat, holdA * 0.9f, tunnelSpinSign * 1.8f, 1.5f, InnerTint);
                    CoreTick(coreMat, 0.75f * holdLevel, tj);
                    audio.volume = Mathf.MoveTowards(audio.volume, 0.3f, Time.deltaTime * 0.5f);
                    yield return null;
                    held += Time.deltaTime;
                }
                Debug.Log($"[Xenoarch] FTL: held the drop-out {held:0.00} s for {to.displayName} to load.");
            }
            DMI.Xenoarch.SpaceFlight.SpaceArrivalGate.RevealFtlPreload();
            CurrentPhase = Phase.Drop;
            Vector3 arrivalDirection = Vector3.zero;
            var arrivalDirector = SpaceFlightDirector.Instance;
            if (arrivalDirector != null && arrivalDirector.Origin != null && arrivalDirector.Builder != null &&
                arrivalDirector.Builder.TryGetBodyPosition(to.Id, out var arrivalTarget, out _))
                arrivalDirection = (arrivalTarget - arrivalDirector.Origin.Focus).Normalized.ToVector3();

            // Drop-out flash
            if (hud != null) hud.Finish($"Arrived: {to.displayName}");
            streaks.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            if (dust != null) dust.SetActive(false);
            for (float t = 0f; t < dropSeconds; t += Time.deltaTime)
            {
                float k = t / dropSeconds;
                DepartureVisualOffset = arrivalDirection * (120000f * (1f - Mathf.SmoothStep(0f, 1f, k)));
                TunnelTick(tunnelMat, 0f, tunnelSpinSign, 0f);
                TunnelTick(innerMat, 0f, tunnelSpinSign * 1.8f, 0f, InnerTint);
                CoreTick(coreMat, 0f, t);
                if (k > 0.25f) DMI.Xenoarch.Galaxy.SunDirector.Hidden = false;
                if (flash != null) flash.style.opacity = Mathf.Clamp01(1f - k * 1.4f) * 0.85f;
                audio.volume = (1f - k) * 0.4f;
                if (!CockpitFtlDisplays.ZoomBusy) cam.fieldOfView = Mathf.Lerp(cam.fieldOfView, baseFov, k);
                vol.weight = (1f - k) * 0.3f;
                yield return null;
            }

            if (!CockpitFtlDisplays.ZoomBusy) cam.fieldOfView = baseFov;
            DepartureVisualOffset = Vector3.zero;
            if (tunnelMat != null) Destroy(tunnelMat);
            if (innerMat != null) Destroy(innerMat);
            if (coreMat != null) Destroy(coreMat);
            DMI.Xenoarch.Galaxy.SunDirector.Hidden = false;
            DMI.Xenoarch.SpaceFlight.SpaceArrivalGate.EndFtlPreload();
            Destroy(root);
            if (disabledInput) rig.SetInputEnabled(true);
            Running = false;
            CurrentPhase = Phase.Idle;
            if (Active == this) Active = null;
            _ftlCam = null; _ftlRig = null;
            var dir = SpaceFlightDirector.Instance;
            if (dir != null) dir.OnFtlDropped();
            var rt = XenoarchRuntime.Instance;
            _runCompleted = true;
            if (rt != null && !string.IsNullOrEmpty(autosaveSlot)) rt.SaveGame(autosaveSlot);
        }

        Camera _ftlCam;
        IPlayerRig _ftlRig;
        float _ftlBaseFov;

        void OnDisable() => AbortFtlSideEffects();

        void AbortFtlSideEffects()
        {
            // Disabled / destroyed mid-jump: the coroutine dies with the component, so remove its effects here.
            if (_fxRoot != null) { Destroy(_fxRoot); _fxRoot = null; }
            if (_fxTun != null) { Destroy(_fxTun); _fxTun = null; }
            if (_fxInner != null) { Destroy(_fxInner); _fxInner = null; }
            if (_fxCore != null) { Destroy(_fxCore); _fxCore = null; }
            if (_ftlCam != null)
            {
                if (!CockpitFtlDisplays.ZoomBusy) _ftlCam.fieldOfView = _ftlBaseFov;
                _ftlCam = null;
            }
            if (_ftlRig != null)
            {
                _ftlRig.SetInputEnabled(true);
                _ftlRig = null;
            }
            DMI.Xenoarch.Galaxy.SunDirector.Hidden = false;
            DMI.Xenoarch.SpaceFlight.SpaceArrivalGate.EndFtlPreload();
            if (!Running) return;
            Running = false;
            CurrentPhase = Phase.Idle;
            if (Active == this) Active = null;
        }

        ParticleSystem BuildStreaks(Transform parent, Vector3 eye, Vector3 dir, Material mat)
        {
            var go = new GameObject("FTL Streaks");
            go.transform.SetParent(parent, false);
            float spawnDist = 140f, killDist = 6f;
            go.transform.SetPositionAndRotation(eye + dir * spawnDist, Quaternion.LookRotation(-dir));
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false; main.loop = true; main.duration = 1f;
            main.startSpeed = streakSpeed;
            main.startLifetime = (spawnDist - killDist) / streakSpeed;
            main.startSize = new ParticleSystem.MinMaxCurve(0.06f, 0.2f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.9f, 0.95f, 1f), new Color(1f, 0.97f, 0.9f)); // white star streaks
            main.maxParticles = 14000;
            main.simulationSpace = ParticleSystemSimulationSpace.Local; // orbital velocity spins around this emitter's view axis
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Circle; shape.radius = 30f; shape.radiusThickness = 0.9f; shape.arc = 360f;
            var em = ps.emission; em.rateOverTime = 600f;
            if (streakSwirl > 0f)
            {
                // Tangential (orbital) speed around the view axis so streaks curve with the tunnel swirl instead of running
                // purely radially. The streaks stretch along their velocity, so this also angles them.
                var vel = ps.velocityOverLifetime;
                vel.enabled = true; vel.space = ParticleSystemSimulationSpace.Local;
                vel.x = 0f; vel.y = 0f; vel.z = 0f;
                // All three orbital curves must share one mode (TwoConstants), else Unity warns every frame.
                vel.orbitalX = new ParticleSystem.MinMaxCurve(0f, 0f); vel.orbitalY = new ParticleSystem.MinMaxCurve(0f, 0f);
                vel.orbitalZ = new ParticleSystem.MinMaxCurve(streakSwirl * 0.75f, streakSwirl * 1.25f);
                vel.radial = -streakSwirl * 3f; // a little inward pull keeps the spiral from flinging out of the window
            }
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.velocityScale = streakStretch; r.lengthScale = 2.6f;
            r.sharedMaterial = mat != null ? mat : RuntimeAdditive();
            return ps;
        }


        // ---------- 3P view binding ----------
        // 1P: the tunnel sits at the cockpit eye, on the default layer, and ship walls occlude it so it only
        // shows through the windows. 3P: the same rig is reparented to the chase camera on the space layer so
        // it fills the screen around the visible ship. 1P placement is unchanged when the chase view is off.

        static bool FtlFxThirdPerson()
        {
            var d = SpaceFlightDirector.Instance;
            var rig = d != null ? d.CameraRig : null;
            return rig != null && rig.ThirdPerson && rig.SpaceCamera != null && rig.SpaceCamera.enabled;
        }

        static void AttachFxRootToView(GameObject root, Vector3 builtEye, Vector3 builtDir)
        {
            if (root == null) return;
            if (!root.TryGetComponent<FtlFxFollowView>(out var follow)) follow = root.AddComponent<FtlFxFollowView>();   // not ??: a missing component is a fake null in the Editor
            follow.builtEye = builtEye;
            follow.builtDir = builtDir.sqrMagnitude > 0.01f ? builtDir.normalized : Vector3.forward;
            follow.thirdPerson = FtlFxThirdPerson();
            follow.Apply(forceRetarget: true);
        }

        sealed class FtlFxFollowView : MonoBehaviour
        {
            public bool thirdPerson;
            public Vector3 builtEye;
            public Vector3 builtDir = Vector3.forward;
            bool _localized;

            public void LateUpdate() => Apply(forceRetarget: false);

            public void Apply(bool forceRetarget)
            {
                if (!thirdPerson)
                {
                    if (transform.parent != null) transform.SetParent(null, true);
                    return;
                }
                var d = SpaceFlightDirector.Instance;
                var sc = d != null && d.CameraRig != null ? d.CameraRig.SpaceCamera : null;
                if (sc == null) return;
                if (!_localized)
                {
                    LocalizeChildren();
                    _localized = true;
                }
                if (forceRetarget || transform.parent != sc.transform)
                {
                    int layer = sc.gameObject.layer;
                    SetLayerRecurse(transform, layer);
                    transform.SetParent(sc.transform, false);
                    transform.localPosition = Vector3.zero;
                    transform.localRotation = Quaternion.identity;
                    transform.localScale = Vector3.one;
                }
            }

            void LocalizeChildren()
            {
                var dir = builtDir.sqrMagnitude > 0.01f ? builtDir.normalized : Vector3.forward;
                var inv = Quaternion.Inverse(Quaternion.LookRotation(dir, Vector3.up));
                var locals = new System.Collections.Generic.List<(Transform t, Vector3 p, Quaternion r, Vector3 s)>();
                for (int i = 0; i < transform.childCount; i++)
                {
                    var t = transform.GetChild(i);
                    locals.Add((t, inv * (t.position - builtEye), inv * t.rotation, t.lossyScale));
                }
                for (int i = 0; i < locals.Count; i++)
                {
                    var e = locals[i];
                    e.t.localPosition = e.p;
                    e.t.localRotation = e.r;
                    e.t.localScale = e.s;
                }
            }

            static void SetLayerRecurse(Transform t, int layer)
            {
                t.gameObject.layer = layer;
                for (int i = 0; i < t.childCount; i++) SetLayerRecurse(t.GetChild(i), layer);
            }
        }

        // ---------- Swirl tunnel ----------
        // Two cone-shaped tubes along the view axis (wide near the window, narrowing to the vanishing point), drawn from the
        // inside with procedural additive streak textures: the outer vortex mostly orange / gold, a narrower inner layer
        // cyan / blue / violet spinning faster. They scroll toward the viewer and rotate around the axis, and a bright
        // cyan-white core with a violet ring sits at the far end (BuildCore). HDR tints so bloom makes it glow. Ship walls
        // occlude it, so it only shows through the windows.
        const float TunnelLength = 320f, TunnelNearRadius = 46f, TunnelFarRadius = 2.5f;
        static readonly Color InnerTint = new Color(0.9f, 0.95f, 1.25f); // inner layer a touch cooler / brighter

        Material BuildTunnel(Transform parent, Vector3 eye, Vector3 dir, float radiusScale, Texture2D tex, string name)
        {
            var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (sh == null) return null;
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(dir, Vector3.up));
            go.transform.localScale = new Vector3(radiusScale, radiusScale, 1f);
            go.AddComponent<MeshFilter>().sharedMesh = TunnelMesh();
            var mr = go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off; mr.receiveShadows = false;
            var m = new Material(sh) { name = name + " (runtime)" };
            m.SetFloat("_Surface", 1f); m.SetFloat("_Blend", 2f);
            m.SetOverrideTag("RenderType", "Transparent");
            m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha); m.SetInt("_DstBlend", (int)BlendMode.One); m.SetInt("_ZWrite", 0);
            m.SetFloat("_Cull", 0f); m.SetInt("_Cull", 0);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); m.EnableKeyword("_BLENDMODE_ADD");
            m.renderQueue = radiusScale < 1f ? 2991 : 2990; // behind the streaks
            m.SetTexture("_BaseMap", tex); m.mainTexture = tex;
            m.SetTextureScale("_BaseMap", new Vector2(3f, 3f));
            m.SetColor("_BaseColor", new Color(1f, 1f, 1f, 0f));
            mr.sharedMaterial = m;
            return m;
        }

        void TunnelTick(Material m, float alpha, float spinSign, float speedK) => TunnelTick(m, alpha, spinSign, speedK, Color.white);

        void TunnelTick(Material m, float alpha, float spinSign, float speedK, Color tint)
        {
            if (m == null) return;
            var off = m.GetTextureOffset("_BaseMap");
            off.y += tunnelRushSpeed * speedK * Time.deltaTime;          // rush toward the window
            off.x += tunnelSpin * spinSign * Mathf.Max(0.25f, speedK) * Time.deltaTime; // swirl
            off.x -= Mathf.Floor(off.x); off.y -= Mathf.Floor(off.y);
            m.SetTextureOffset("_BaseMap", off);
            var c = m.GetColor("_BaseColor");
            // ease toward the target so fade-out at drop is smooth rather than a pop
            // alpha = fade (<= 1); brightness goes into HDR rgb so bloom makes it glow
            c.a = Mathf.MoveTowards(c.a, Mathf.Clamp01(alpha), Time.deltaTime * 2.5f);
            c.r = tint.r * tunnelBrightness; c.g = tint.g * tunnelBrightness; c.b = tint.b * tunnelBrightness;
            m.SetColor("_BaseColor", c);
        }

        static Mesh _tunnelMesh;
        static Mesh TunnelMesh()
        {
            if (_tunnelMesh != null) return _tunnelMesh;
            const int around = 64, along = 48;
            var v = new Vector3[(around + 1) * (along + 1)];
            var uv = new Vector2[v.Length];
            var col = new Color[v.Length];
            var tri = new int[around * along * 6];
            for (int j = 0; j <= along; j++)
            {
                float s = j / (float)along;
                float z = 4f + s * TunnelLength;
                float r = Mathf.Lerp(TunnelNearRadius, TunnelFarRadius, Mathf.Pow(s, 0.55f));
                // fade in from the window, full in the middle, fade to black at the vanishing point (no bright core)
                float a = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(s / 0.06f)) * (1f - 0.55f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((s - 0.55f) / 0.45f)));
                for (int i = 0; i <= around; i++)
                {
                    float u = i / (float)around;
                    float ang = u * Mathf.PI * 2f;
                    int k = j * (around + 1) + i;
                    v[k] = new Vector3(Mathf.Cos(ang) * r, Mathf.Sin(ang) * r, z);
                    uv[k] = new Vector2(u, s * 2.2f);
                    col[k] = new Color(1f, 1f, 1f, a);
                }
            }
            int t = 0;
            for (int j = 0; j < along; j++)
                for (int i = 0; i < around; i++)
                {
                    int a0 = j * (around + 1) + i, a1 = a0 + 1, b0 = a0 + around + 1, b1 = b0 + 1;
                    tri[t++] = a0; tri[t++] = b0; tri[t++] = a1;
                    tri[t++] = a1; tri[t++] = b0; tri[t++] = b1;
                }
            _tunnelMesh = new Mesh { name = "FTL Tunnel" };
            _tunnelMesh.vertices = v; _tunnelMesh.uv = uv; _tunnelMesh.colors = col; _tunnelMesh.triangles = tri;
            _tunnelMesh.RecalculateBounds();
            _tunnelMesh.bounds = new Bounds(new Vector3(0f, 0f, TunnelLength * 0.5f), new Vector3(TunnelNearRadius * 2f, TunnelNearRadius * 2f, TunnelLength + 10f));
            return _tunnelMesh;
        }

        static Texture2D _tunnelTex, _tunnelTexInner;
        static Texture2D TunnelTexture() => TunnelTexture(false);
        /// <param name="inner">false = the outer vortex (mostly orange / gold, some cyan and purple); true = the inner
        /// layer (cyan / blue / violet) that frames the core.</param>
        static Texture2D TunnelTexture(bool inner)
        {
            if (!inner && _tunnelTex != null) return _tunnelTex;
            if (inner && _tunnelTexInner != null) return _tunnelTexInner;
            const int W = 512, H = 256; // x = around the tube, y = along it
            var acc = new Color[W * H];
            var rng = new System.Random(inner ? 4242 : 1337);
            var palette = inner ? new[]
            {
                new Color(0.25f, 0.85f, 1f), new Color(0.35f, 0.6f, 1f), new Color(0.55f, 0.35f, 1f),
                new Color(0.7f, 0.4f, 1f), new Color(0.8f, 0.95f, 1f),
            } : new[]
            {
                new Color(1f, 0.62f, 0.18f), new Color(1f, 0.78f, 0.3f), new Color(1f, 0.45f, 0.12f), // orange / gold
                new Color(1f, 0.70f, 0.22f), new Color(1f, 0.55f, 0.15f), new Color(1f, 0.85f, 0.45f), // (weighted: mostly gold)
                new Color(0.25f, 0.85f, 1f), new Color(0.35f, 0.6f, 1f),                               // cyan / blue
                new Color(0.65f, 0.3f, 1f), new Color(0.85f, 0.35f, 0.95f),                            // purple / magenta
            };
            const float skew = 0.35f; // streaks lean around the tube (pixels in x per pixel in y) -> spiral
            for (int n = 0; n < 1500; n++)
            {
                var c = palette[rng.Next(palette.Length)];
                float bright = 0.35f + (float)rng.NextDouble() * 0.65f;
                float x0 = (float)rng.NextDouble() * W, y0 = (float)rng.NextDouble() * H;
                int len = 25 + rng.Next(110);
                float width = 0.8f + (float)rng.NextDouble() * 2.2f;
                for (int d = 0; d < len; d++)
                {
                    float f = d / (float)len;
                    float inten = bright * Mathf.Sin(f * Mathf.PI) * (0.4f + 0.6f * f); // brighter toward the head
                    float cx = x0 + d * skew;
                    int yy = ((int)(y0 + d) % H + H) % H;
                    for (int dx = -3; dx <= 3; dx++)
                    {
                        float fall = Mathf.Exp(-(dx * dx) / (width * width));
                        if (fall < 0.02f) continue;
                        int xx = (((int)cx + dx) % W + W) % W;
                        acc[yy * W + xx] += c * (inten * fall);
                    }
                }
            }
            for (int i = 0; i < acc.Length; i++)
            {
                var c = acc[i];
                float m = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                if (m > 1f) c /= m; // keep hue, avoid white-out where streaks overlap
                c.a = Mathf.Clamp01(m);
                acc[i] = c;
            }
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, true) { name = inner ? "FTL Tunnel Streaks Inner" : "FTL Tunnel Streaks", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, anisoLevel = 4 };
            tex.SetPixels(acc);
            tex.Apply(true, true);
            if (inner) _tunnelTexInner = tex; else _tunnelTex = tex;
            return tex;
        }

        // ---------- Core ----------
        // Camera-facing additive disc deep in the tunnel: a white-cyan centre, a violet / blue ring around it and a soft
        // halo. HDR, so bloom turns it into the bright vanishing point of the vortex.
        Material BuildCore(Transform parent, Vector3 eye, Vector3 dir)
        {
            var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (sh == null) return null;
            var go = new GameObject("FTL Core");
            go.transform.SetParent(parent, false);
            float d = TunnelLength * 0.7f;
            go.transform.SetPositionAndRotation(eye + dir * d, Quaternion.LookRotation(dir, Vector3.up));
            float size = 2f * d * Mathf.Tan(13f * Mathf.Deg2Rad); // ~26 degrees across incl. halo
            go.transform.localScale = new Vector3(size, size, 1f);
            var q = new Mesh { name = "FTL Core Quad" };
            q.vertices = new[] { new Vector3(-0.5f, -0.5f, 0), new Vector3(0.5f, -0.5f, 0), new Vector3(-0.5f, 0.5f, 0), new Vector3(0.5f, 0.5f, 0) };
            q.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
            q.triangles = new[] { 0, 2, 1, 2, 3, 1, 0, 1, 2, 2, 1, 3 }; // both sides
            q.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = q;
            var mr = go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off; mr.receiveShadows = false;
            var m = new Material(sh) { name = "FTL Core (runtime)" };
            m.SetFloat("_Surface", 1f); m.SetFloat("_Blend", 2f);
            m.SetOverrideTag("RenderType", "Transparent");
            m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha); m.SetInt("_DstBlend", (int)BlendMode.One); m.SetInt("_ZWrite", 0);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); m.EnableKeyword("_BLENDMODE_ADD");
            m.renderQueue = 2992;
            var tex = CoreTexture();
            m.SetTexture("_BaseMap", tex); m.mainTexture = tex;
            m.SetColor("_BaseColor", new Color(1f, 1f, 1f, 0f));
            mr.sharedMaterial = m;
            return m;
        }

        void CoreTick(Material m, float alpha, float time)
        {
            if (m == null) return;
            var c = m.GetColor("_BaseColor");
            c.a = Mathf.MoveTowards(c.a, Mathf.Clamp01(alpha), Time.deltaTime * 2.5f);
            float pulse = 1f + 0.12f * Mathf.Sin(time * 7.3f) + 0.06f * Mathf.Sin(time * 17.1f);
            c.r = c.g = c.b = coreBrightness * pulse;
            m.SetColor("_BaseColor", c);
        }

        static Texture2D _coreTex;
        static Texture2D CoreTexture()
        {
            if (_coreTex != null) return _coreTex;
            const int N = 256;
            var px = new Color[N * N];
            var white = new Color(0.92f, 1f, 1f); var cyan = new Color(0.35f, 0.9f, 1f);
            var violet = new Color(0.55f, 0.3f, 1f); var blue = new Color(0.25f, 0.4f, 1f);
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    float dx = (x + 0.5f) / N * 2f - 1f, dy = (y + 0.5f) / N * 2f - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ang = Mathf.Atan2(dy, dx);
                    float core = Mathf.Exp(-r * r / 0.006f);                       // white-hot centre
                    float glow = Mathf.Exp(-r * r / 0.035f);                       // cyan glow
                    float ringR = 0.30f + 0.015f * Mathf.Sin(ang * 9f);            // slightly wavy violet ring
                    float ring = Mathf.Exp(-(r - ringR) * (r - ringR) / 0.0025f);
                    float halo = Mathf.Exp(-r * r / 0.22f) * 0.35f;                // soft blue halo
                    var c = white * core * 1.0f + cyan * glow * 0.8f + violet * ring * 0.75f + blue * halo;
                    float m = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                    float a = Mathf.Clamp01(m) * Mathf.Clamp01((1f - r) / 0.25f);
                    if (m > 1f) c /= m;
                    c.a = a;
                    px[y * N + x] = c;
                }
            _coreTex = new Texture2D(N, N, TextureFormat.RGBA32, true) { name = "FTL Core", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            _coreTex.SetPixels(px);
            _coreTex.Apply(true, true);
            return _coreTex;
        }

        static Material _additive;
        static Material RuntimeAdditive()
        {
            if (_additive != null) return _additive;
            var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (sh == null) return null;
            _additive = new Material(sh) { name = "FTL Streak (runtime)" };
            _additive.SetFloat("_Surface", 1f); _additive.SetFloat("_Blend", 2f); // transparent, additive
            _additive.SetOverrideTag("RenderType", "Transparent");
            _additive.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha); _additive.SetInt("_DstBlend", (int)BlendMode.One); _additive.SetInt("_ZWrite", 0);
            _additive.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); _additive.EnableKeyword("_BLENDMODE_ADD");
            _additive.renderQueue = 3000;
            _additive.SetColor("_BaseColor", new Color(1f, 1f, 1f, 0.9f));
            return _additive;
        }

        static Volume BuildVolume(GameObject root, out LensDistortion lens, out ChromaticAberration ca, out Bloom bloom)
        {
            var vol = root.AddComponent<Volume>();
            vol.isGlobal = true; vol.priority = 100f; vol.weight = 0f;
            var p = ScriptableObject.CreateInstance<VolumeProfile>();
            lens = p.Add<LensDistortion>(true); lens.intensity.Override(0f); lens.scale.Override(1f);
            ca = p.Add<ChromaticAberration>(true); ca.intensity.Override(0f);
            bloom = p.Add<Bloom>(true); bloom.intensity.Override(1.5f); bloom.threshold.Override(0.9f);
            var mb = p.Add<MotionBlur>(true); mb.intensity.Override(0.6f);
            vol.profile = p;
            return vol;
        }

        static VisualElement BuildFlash(GameObject root)
        {
            var doc = root.AddComponent<UIDocument>();
            doc.panelSettings = XenoarchUI.LoadPanelSettings();
            doc.sortingOrder = 60;
            var r = doc.rootVisualElement; DMI.Xenoarch.UI.XenoarchUI.FillRoot(r);
            if (r == null) return null;
            r.pickingMode = PickingMode.Ignore;
            var f = new VisualElement { pickingMode = PickingMode.Ignore };
            f.style.position = Position.Absolute; f.style.left = 0; f.style.top = 0; f.style.right = 0; f.style.bottom = 0;
            f.style.backgroundColor = new Color(0.85f, 0.92f, 1f);
            f.style.opacity = 0f;
            r.Add(f);
            return f;
        }


        // t788: static. The pilot F-hold preview is built on the director's ShipFtlSequence, but the helm's own instance runs the
        // jump; per-instance state meant the preview (frozen at full strength) was never cancelled and the tunnel stayed up.
        static GameObject _windupRoot;
        static Material _wTun, _wInner, _wCore;
        static Volume _wVol;
        static LensDistortion _wLens;
        static ChromaticAberration _wCa;
        static Bloom _wBloom;
        const float _wSpin = -1f;

        /// <summary>Lightweight FTL tunnel / volume preview while the pilot holds F. Does not set <see cref="Running"/>.</summary>
        public void BeginWindupPreview(IPlayerRig rig)
        {
            CancelWindupPreview();
            if (rig == null || rig.ViewCamera == null) return;
            var cam = rig.ViewCamera;
            var dir = cam.transform.forward; dir.y = 0f;
            if (dir.sqrMagnitude < 0.01f) dir = Vector3.forward;
            dir.Normalize();
            var root = new GameObject("[FTL Windup]");
            SceneManager.MoveGameObjectToScene(root, gameObject.scene);
            Vector3 eye = cam.transform.position;
            _wTun = tunnel ? BuildTunnel(root.transform, eye, dir, 1f, TunnelTexture(), "FTL Windup Tunnel") : null;
            _wInner = tunnel ? BuildTunnel(root.transform, eye, dir, 0.42f, TunnelTexture(true), "FTL Windup Inner") : null;
            if (_wInner != null) _wInner.SetTextureScale("_BaseMap", new Vector2(2f, 4f));
            _wCore = tunnel && tunnelCore ? BuildCore(root.transform, eye, dir) : null;
            _wVol = BuildVolume(root, out _wLens, out _wCa, out _wBloom);
            _windupRoot = root;
            AttachFxRootToView(root, eye, dir);
        }

        public void TickWindupPreview(float k)
        {
            if (_windupRoot == null) return;
            k = Mathf.Clamp01(k);
            if (_wVol != null) _wVol.weight = k * 0.5f;
            if (_wLens != null) _wLens.intensity.value = -0.3f * k;
            if (_wCa != null) _wCa.intensity.value = 0.45f * k;
            if (_wBloom != null) _wBloom.intensity.value = 1f + 3.5f * k;
            TunnelTick(_wTun, k * 0.6f, _wSpin, 0.3f + 0.8f * k);
            TunnelTick(_wInner, k * 0.5f, _wSpin * 1.8f, 0.4f + 0.9f * k, InnerTint);
            CoreTick(_wCore, k * 0.55f, Time.unscaledTime);
        }

        public void CancelWindupPreview()
        {
            if (_wTun != null) { Destroy(_wTun); _wTun = null; }
            if (_wInner != null) { Destroy(_wInner); _wInner = null; }
            if (_wCore != null) { Destroy(_wCore); _wCore = null; }
            _wVol = null; _wLens = null; _wCa = null; _wBloom = null;
            if (_windupRoot != null) { Destroy(_windupRoot); _windupRoot = null; }
        }

        static AudioClip _rumble;
        static AudioClip MakeRumble()
        {
            if (_rumble != null) return _rumble;
            const int rate = 22050; int n = rate * 2;
            var d = new float[n]; var rng = new System.Random(7); float lp = 0f;
            for (int i = 0; i < n; i++)
            {
                lp += ((float)rng.NextDouble() * 2f - 1f - lp) * 0.05f;
                float t = i / (float)rate;
                d[i] = lp * 2.2f + Mathf.Sin(2f * Mathf.PI * 55f * t) * 0.15f;
            }
            _rumble = AudioClip.Create("FTL Rumble", n, 1, rate, false);
            _rumble.SetData(d, 0);
            return _rumble;
        }
    }
}
