using System.Collections;
using DMI.Xenoarch.Planetary;
using System.Collections.Generic;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Press E to sit in a cockpit chair. The player glides into the seat (root to the chair's centre, camera lowered to
    /// seated eye height, turned to face the console), locomotion stops and look is clamped. Mouse look stays on in every
    /// seat; hold Alt and click a screen to open it in a view-only panel. Press E while looking at the
    /// console to open the Ship Console, or look to either side (past <see cref="standYaw"/>) and press E
    /// (or Space) to stand back up where you sat down from. Nothing on the chair is moved: the anchor is computed
    /// from the chair's renderer bounds at runtime, or taken from <see cref="seatAnchor"/> if set.
    /// The Kade rig has no sit animation, so the body is hidden while seated (first-person view only).
    /// </summary>
    public sealed class CockpitSeat : MonoBehaviour, IInteractable
    {
        [Tooltip("Optional: exact seated root position/facing. Empty = chair bounds centre, facing the console.")]
        public Transform seatAnchor;
        [Tooltip("Console the seat faces (set by Setup/9). Empty = the chair's forward.")]
        public CockpitHelm console;
        [Tooltip("Camera height above the floor while seated (m).")]
        public float eyeHeight = 1.3f;
        [Tooltip("Shift of the seated position from the chair centre, along the facing (negative = back into the seat).")]
        public float depthOffset = -0.05f;
        public float transitionSeconds = 0.65f;
        [Range(20f, 170f)] public float yawRange = 80f;
        [Range(10f, 80f)] public float pitchDown = 55f;
        [Range(10f, 80f)] public float pitchUp = 60f;
        [Tooltip("Look this far left or right (degrees from the seat facing) and press E to stand up. Looking more forward, E opens the Ship Console.")]
        [Range(20f, 90f)] public float standYaw = 60f;
        [Tooltip("Optional: helm yoke/steering wheel the seated look is centered on. Empty = nearest steering wheel in front of this seat.")]
        public Transform yoke;
        [Tooltip("How far (m) to search for a steering wheel when Yoke is empty.")]
        public float yokeSearchRadius = 5f;

        public static CockpitSeat Occupied { get; private set; }
        public bool IsOccupied => Occupied == this;
        public bool Transitioning { get; private set; }

        FirstPersonController _player;
        Interactor _interactor;
        IInteractionInput _input;
        readonly List<(Renderer r, bool on)> _hidden = new List<(Renderer, bool)>();
        float _seatedAt;
        float _hintUntil;
        public void ShowSeatHint() => _hintUntil = Time.unscaledTime + 5f;
        public float SeatHintOpacity => IsOccupied ? Mathf.Clamp01((_hintUntil - Time.unscaledTime) / 0.7f) : 0f;
        public string SeatHint => LookingAside ? PromptAside : PromptForward;
        ConsolePower _power;
        CockpitHelm _helm;

        /// <summary>Console power controller for this seat (added at runtime to the faced console; nothing saved).</summary>
        public ConsolePower Power => _power;

        void Start()
        {
            var c = console;
            if (c == null)
            { // no console assigned: the nearest helm console
                float best = 6f;
                foreach (var h in FindObjectsByType<CockpitHelm>())
                { float d = Vector3.Distance(h.transform.position, transform.position); if (d < best) { best = d; c = h; } }
            }
            if (c == null) return;
            _helm = c;
            // power the whole console (buttons, panels, screens), not just the helm mesh; never dim the seat itself
            var root = ConsolePower.ResolveRoot(c.transform);
            _power = ConsolePower.Attach(root.gameObject, root != c.transform && transform.IsChildOf(root) ? transform : null); // starts dark
            CockpitFtlDisplays.Ensure();
        }

        /// <summary>Seated: reach a hand to the console and press (click), then the displays blink on.</summary>
        void PowerUpConsole()
        {
            if (_power == null || _player == null) return;
            var arms = _player.GetComponentInChildren<FirstPersonArms>();
            var helm = _helm;
            Vector3 target = helm != null && _player.ViewCamera != null ? helm.PressPointFor(_player.ViewCamera.transform.position) : _power.transform.position;
            if (arms != null) arms.Reach(target, () => { if (IsOccupied) _power.PowerOn(); });
            else _power.PowerOn();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void ResetStatics() => Occupied = null;

        public Transform InteractionTransform => transform;

        public float GetPriority(in InteractionContext c)
        {
            if (Occupied != null || Transitioning || !(c.Rig is FirstPersonController)) return -1f;
            return 1f;
        }

        public string GetPrompt(in InteractionContext c) => "Sit";
        public float GetHoldDuration(in InteractionContext c) => 0f;

        public bool TryInteract(in InteractionContext c) => c.Rig is FirstPersonController f && Sit(f);

        /// <summary>Sit down (smooth transition). Optional callback when seated.</summary>
        public bool Sit(FirstPersonController player, System.Action onSeated = null)
        {
            if (player == null || Occupied != null || Transitioning || player.Seated) return false;
            Occupied = this;
            _player = player;
            _interactor = player.GetComponentInChildren<Interactor>();
            _input = player.GetComponentInChildren<IInteractionInput>();
            StartCoroutine(SitRoutine(onSeated));
            return true;
        }

        public void Stand()
        {
            if (!IsOccupied || Transitioning || _player == null) return;
            StartCoroutine(StandRoutine());
        }

        /// <summary>Seated root position and yaw (world). Computed, never written to the chair.
        /// Yaw is the direction from the seat to the helm yoke (projected onto the floor plane) so
        /// mouse-look limits stay even left and right of the wheel. Position is unchanged.</summary>
        public void GetSeatPose(float floorY, out Vector3 pos, out float yaw)
        {
            if (seatAnchor != null)
            {
                pos = seatAnchor.position; pos.y = floorY;
                yaw = seatAnchor.eulerAngles.y;
            }
            else
            {
                var b = ChairBounds();
                Vector3 face = transform.forward;
                if (console != null)
                {
                    var cb = Bounds(console.transform);
                    face = cb.center - b.center;
                }
                face.y = 0f;
                if (face.sqrMagnitude < 1e-4f) face = Vector3.forward;
                face.Normalize();
                pos = new Vector3(b.center.x, floorY, b.center.z) + face * depthOffset;
                yaw = Quaternion.LookRotation(face, Vector3.up).eulerAngles.y;
            }
            if (TryYokeYaw(pos, out float yokeYaw)) yaw = yokeYaw;
        }

        public Bounds ChairBounds() => Bounds(transform);

        static Bounds Bounds(Transform t)
        {
            var rs = t.GetComponentsInChildren<Renderer>();
            if (rs.Length == 0) return new Bounds(t.position, Vector3.one * 0.5f);
            var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
            return b;
        }

        /// <summary>World yaw from the seated root toward the yoke, flattened to the floor plane.</summary>
        bool TryYokeYaw(Vector3 seatPos, out float yaw)
        {
            yaw = 0f;
            var t = yoke != null ? yoke : FindNearestYoke(seatPos);
            if (t == null) return false;
            Vector3 face = Bounds(t).center - seatPos;
            face.y = 0f;
            if (face.sqrMagnitude < 1e-4f) return false;
            yaw = Quaternion.LookRotation(face.normalized, Vector3.up).eulerAngles.y;
            return true;
        }

        Transform FindNearestYoke(Vector3 seatPos)
        {
            Transform search = transform.root;
            if (console != null)
            {
                var a = console.transform;
                while (a != null && !transform.IsChildOf(a)) a = a.parent;
                if (a != null) search = a;
            }
            else if (transform.parent != null) search = transform.parent;

            Vector3 fwd = transform.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            else fwd.Normalize();

            float radius = Mathf.Max(0.5f, yokeSearchRadius);
            Transform best = null;
            float bestDist = radius;
            foreach (var tr in search.GetComponentsInChildren<Transform>(true))
            {
                if (tr == null || !IsYokeName(tr.name)) continue;
                Vector3 d = Bounds(tr).center - seatPos;
                d.y = 0f;
                float dist = d.magnitude;
                if (dist > radius || dist < 1e-4f) continue;
                if (Vector3.Dot(d / dist, fwd) < 0.05f) continue;
                if (dist < bestDist) { bestDist = dist; best = tr; }
            }
            return best;
        }

        static bool IsYokeName(string n) =>
            !string.IsNullOrEmpty(n) && (n.IndexOf("Steering_Wheel", System.StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("Yoke", System.StringComparison.OrdinalIgnoreCase) >= 0);

        IEnumerator SitRoutine(System.Action onSeated)
        {
            Transitioning = true;
            var p = _player;
            Vector3 startPos = p.Root.position;
            float startYaw = p.Root.eulerAngles.y, startPitch = p.Pitch, startEye = p.StandingEyeHeight;
            p.BeginSeat(startPos);
            GetSeatPose(startPos.y, out var seatPos, out var seatYaw);
            HideBody(p, true);
            for (float t = 0f; t < transitionSeconds; t += Time.deltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / transitionSeconds);
                p.SetSeatPose(Vector3.Lerp(startPos, seatPos, k), Mathf.LerpAngle(startYaw, seatYaw, k), Mathf.Lerp(startPitch, 8f, k), Mathf.Lerp(startEye, eyeHeight, k));
                yield return null;
            }
            p.SetSeatPose(seatPos, seatYaw, 8f, eyeHeight);
            p.EnableSeatLook(seatYaw, yawRange, pitchDown, pitchUp);
            Transitioning = false;
            _seatedAt = Time.unscaledTime;
            ShowSeatHint();
            InteractionPromptHud.IdlePrompt = PromptForward;
            InteractionPromptHud.ForceIdlePrompt = true;
            UIState.ConsoleCursor = false;
            PowerUpConsole();
            onSeated?.Invoke();
        }

        readonly Collider[] _exitOverlap = new Collider[16];

        IEnumerator StandRoutine()
        {
            PlanetaryPerfTelemetry.Marker("cockpit stand started");
            Transitioning = true;
            var p = _player;
            InteractionPromptHud.IdlePrompt = null;
            InteractionPromptHud.ForceIdlePrompt = false;
            CockpitFtlDisplays.CancelZoom(true);
            UIState.ConsoleCursor = false;
            if (_power != null) _power.PowerOff();
            Vector3 from = p.Root.position, to = SafeExit(p);
            float yaw = p.Root.eulerAngles.y, pitch = p.Pitch;
            for (float t = 0f; t < transitionSeconds; t += Time.deltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / transitionSeconds);
                p.SetSeatPose(Vector3.Lerp(from, to, k), yaw, Mathf.Lerp(pitch, 0f, k), Mathf.Lerp(eyeHeight, p.StandingEyeHeight, k));
                yield return null;
            }
            p.SetSeatPose(to, yaw, 0f, p.StandingEyeHeight);
            p.EndSeat();
            Release();
            PlanetaryPerfTelemetry.Marker("cockpit stand finished");
        }

        /// <summary>Where you sat down from, if the capsule fits there; else beside the chair.</summary>
        Vector3 SafeExit(FirstPersonController p)
        {
            var cc = p.GetComponent<CharacterController>();
            float r = cc != null ? cc.radius : 0.3f, h = cc != null ? cc.height : 1.8f;
            bool Fits(Vector3 pos)
            {
                Vector3 a = pos + Vector3.up * (r + 0.05f), b = pos + Vector3.up * (h - r);
                int count = Physics.OverlapCapsuleNonAlloc(a, b, r * 0.95f, _exitOverlap, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                    if (!_exitOverlap[i].transform.IsChildOf(p.Root)) return false;

                // A full buffer may have missed another collider. Check all hits before accepting the exit.
                if (count == _exitOverlap.Length)
                    foreach (var col in Physics.OverlapCapsule(a, b, r * 0.95f, ~0, QueryTriggerInteraction.Ignore))
                        if (!col.transform.IsChildOf(p.Root)) return false;
                return true;
            }
            var exit = p.SeatExitPosition;
            if (Fits(exit)) return exit;
            var bnd = ChairBounds();
            var c = new Vector3(bnd.center.x, exit.y, bnd.center.z);
            float d = Mathf.Max(bnd.extents.x, bnd.extents.z) + r + 0.15f;
            foreach (var dir in new[] { -p.Root.forward, p.Root.right, -p.Root.right, p.Root.forward })
                if (Fits(c + dir * d)) return c + dir * d;
            return exit;
        }

        void Update()
        {
            if (!IsOccupied || _player == null) return;
            if (!Transitioning && !_player.Seated) { Release(); return; } // stood up by a teleport/load
            if (!Transitioning)
            {
                // Default: locked cursor and seated mouse look. Hold Alt to click screens; stay free while a panel is open (ZoomBusy is unused, kept for callers).
                bool alt = Application.isFocused && Keyboard.current != null && (Keyboard.current.leftAltKey.isPressed || Keyboard.current.rightAltKey.isPressed); // not focused (Alt+Tab): never stay stuck on a free cursor
                if (alt && FlyingWithAltLook()) alt = false;   // Flight uses Alt for camera look, not screen interaction.
                UIState.ConsoleCursor = alt || CockpitFtlDisplays.ZoomBusy;
                if (!UIState.FlightInputCaptured)
                {
                    InteractionPromptHud.IdlePrompt = SeatHintOpacity > 0f ? SeatHint : null;
                    InteractionPromptHud.ForceIdlePrompt = SeatHintOpacity > 0f;
                }
            }
            // Flyable shuttle out: the player is "in the shuttle" (this seat is hidden behind the shuttle view); no standing, no console. Landed: ShuttleFlight handles E / Space (exit).
            if (!Transitioning && DMI.Xenoarch.SpaceFlight.ShuttleFlight.HoldsSeat) { InteractionPromptHud.IdlePrompt = DMI.Xenoarch.SpaceFlight.ShuttleFlight.SeatPrompt; return; }
            if (Transitioning || !_player.InputEnabled || UIState.BlocksGameplay || UIState.FlightInputCaptured || Time.unscaledTime - _seatedAt < 0.35f) return;
            bool space = Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame;
            bool e = _input != null && _input.InteractPressed;
            if (space || (e && LookingAside)) Stand();
            else if (e) OpenConsole();
        }

        static bool FlyingWithAltLook()
        {
            var d = DMI.Xenoarch.SpaceFlight.SpaceFlightDirector.Instance;
            var p = d != null ? d.Pilot : null;
            return p != null && p.Controlling;
        }

        const string PromptForward = "E: Ship Console  ·  Hold Alt + click: screens";
        const string PromptAside = "E: Stand up";

        /// <summary>True when the seat camera is turned past <see cref="standYaw"/> left or right of the console.</summary>
        public bool LookingAside => _player != null && Mathf.Abs(_player.SeatYawOffset) >= standYaw;

        /// <summary>E while looking at the console: open the Ship Console menu.</summary>
        void OpenConsole()
        {
            if (_helm == null || _helm.IsOpen || _helm.Busy) return;
            _helm.Open();
        }

        void OnDisable() { if (IsOccupied && _player != null && _player.Seated) { _player.EndSeat(); } if (IsOccupied) Release(); }

        void Release()
        {
            CockpitFtlDisplays.CancelZoom(true);
            UIState.ConsoleCursor = false;
            if (_power != null) _power.PowerOff();
            HideBody(_player, false);
            if (Occupied == this) Occupied = null;
            InteractionPromptHud.IdlePrompt = null;
            InteractionPromptHud.ForceIdlePrompt = false;
            Transitioning = false;
            _player = null;
        }

        void HideBody(FirstPersonController p, bool hide)
        {
            if (hide)
            {
                _hidden.Clear();
                var body = p != null ? p.GetComponentInChildren<PlayerBody>(true) : null;
                if (body == null) return;
                foreach (var r in body.GetComponentsInChildren<Renderer>(true)) { _hidden.Add((r, r.enabled)); r.enabled = false; }
            }
            else
            {
                foreach (var (r, on) in _hidden) if (r != null) r.enabled = on;
                _hidden.Clear();
            }
        }
    }
}
