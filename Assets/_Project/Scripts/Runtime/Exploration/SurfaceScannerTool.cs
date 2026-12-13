using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Excavation.Lidar;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Exploration
{
    /// <summary>
    /// Handheld surface scanner (on the player). Tap 1 / D-pad up to equip; tap 1 again to put it away; hold 1
    /// to toggle refined scan at a fenced dig site (releasing after a hold does not put it away). Pulse with LMB / RT. A pulse reads the strongest archaeological signal within range and depth (stats from
    /// <see cref="SurfaceScannerDefinition"/>): strength, approx. distance and bearing, depth; accuracy adds error.
    /// Detected sites reach "surface signal"; within the pinpoint radius they are pinpointed and marked (persisted).
    /// </summary>
    public sealed class SurfaceScannerTool : MonoBehaviour
    {
        [SerializeField] private FirstPersonArms arms;
        [SerializeField] private Hand hand = Hand.Right;

        public bool Equipped { get; private set; }
        public string LastReading { get; private set; }
        public float LastSignal01 { get; private set; }
        public float LastDistanceM { get; private set; }
        public float LastBearingRel { get; private set; }
        public float LastDepthM { get; private set; }
        public bool HasLastFix { get; private set; }
        /// <summary>True during a sweep or while a pulse reading is still on screen.</summary>
        public bool Using => Equipped && (Sweeping || _clearAt > Time.time);
        /// <summary>The equipped handheld scanner, if any. Used by the detector HUD.</summary>
        public static SurfaceScannerTool Active { get; private set; }

        /// <summary>True while the refined-mode hold-LMB metal-detector sweep is running.</summary>
        public bool Sweeping => _sweeping;
        public float SweepSignal { get; private set; }
        public float SweepDistance { get; private set; }
        public bool SweepAimed { get; private set; }

        public readonly struct SweepBlip
        {
            public readonly float headingDeg; // 0 = camera forward, +right, -left
            public readonly float rangeM;     // horizontal distance from the player
            public readonly float signal01;   // 1 at the aim point, 0 at detectRadius
            public readonly bool inBeam;      // within detectRadius of the current aim
            public readonly bool closest;
            public SweepBlip(float headingDeg, float rangeM, float signal01, bool inBeam, bool closest)
            { this.headingDeg = headingDeg; this.rangeM = rangeM; this.signal01 = signal01; this.inBeam = inBeam; this.closest = closest; }
        }
        readonly List<SweepBlip> _blips = new List<SweepBlip>(16);
        public IReadOnlyList<SweepBlip> SweepBlips => _blips;

        float _cooldownUntil, _pulseT = -1f;
        UIDocument _doc;
        VisualElement _panel, _pulse;
        Label _text;
        AudioSource _audio;
        AudioClip _beep, _lock;
        int _pulseCount;

        const float GuideSeconds = 10f;
        const float GuideArrowScale = 4f;
        readonly List<LidarAnomaly> _guideAnomalies = new List<LidarAnomaly>(16);
        readonly List<(int key, Vector3 ground, Vector3 up)> _guidePoints = new List<(int, Vector3, Vector3)>(8);
        readonly List<VisualElement> _guideArrows = new List<VisualElement>(8);
        readonly RaycastHit[] _guideHits = new RaycastHit[16];
        VisualElement _guideLayer;
        float _guideUntil;
        int _guideShownScan;

        static SurfaceScannerDefinition Def => XenoarchRuntime.Session?.Config.surfaceScanner;

        bool HasItem
        {
            get
            {
                var s = XenoarchRuntime.Session; var d = Def;
                return s != null && d != null && s.Inventory.Count(d.itemId) > 0;
            }
        }

        void Awake()
        {
            if (arms == null) arms = GetComponentInChildren<FirstPersonArms>(true);
            _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false; _audio.spatialBlend = 0f; _audio.volume = 0.35f;
            _beep = MakeBeep();
        }

        void Start() => BuildUi();

        void OnEnable() { Active = this; }
        void OnDisable()
        {
            if (Equipped) SetEquipped(false);
            StopSweep();
            if (Active == this) Active = null;
        }


        bool OtherToolEquipped()
        {
            var dig = GetComponent<DMI.Xenoarch.Excavation.DigTool>();
            if (dig != null && dig.Equipped >= 0) return true;
            var probe = GetComponent<DMI.Xenoarch.Excavation.DepthProbeTool>();
            if (probe != null && probe.Equipped) return true;
            var light = GetComponent<DMI.Xenoarch.Lighting.PlayerLighting>() ?? GetComponentInParent<DMI.Xenoarch.Lighting.PlayerLighting>();
            if (light != null && light.FlashlightEquipped) return true;
            return false;
        }
        /// <summary>Hands over from any other tool before the scanner comes up (same pattern as DepthProbeTool.SetEquipped). Without this the
        /// scanner popped up for a frame and was holstered again by OtherToolEquipped() in Update, or the dig tool's Holster() lowered the arm
        /// after the scanner had raised it, depending on which Update ran first.</summary>
        void HolsterOtherTools()
        {
            var dig = GetComponent<DMI.Xenoarch.Excavation.DigTool>();
            if (dig != null && dig.Equipped >= 0) dig.Holster();
            var probe = GetComponent<DMI.Xenoarch.Excavation.DepthProbeTool>();
            if (probe != null && probe.Equipped) probe.SetEquipped(false);
            var light = GetComponent<DMI.Xenoarch.Lighting.PlayerLighting>() ?? GetComponentInParent<DMI.Xenoarch.Lighting.PlayerLighting>();
            if (light != null && light.FlashlightEquipped) light.SetFlashlightEquipped(false);
        }

        public void SetEquipped(bool on)
        {
            bool wasEquipped = Equipped;
            if (on && !wasEquipped && HasItem) HolsterOtherTools();
            Equipped = on && HasItem;
            if (!Equipped)
            {
                Refined = false;
                StopSweep();
                _guideUntil = 0f;
                XenoarchUI.Show(_guideLayer, false);
            }
            else if (!wasEquipped && _guideShownScan != LidarPois.GuideScan)
            {
                ShowLidarGuide();
            }
            if (arms != null) arms.SetHeld(hand, Equipped);
            XenoarchUI.Show(_panel, Equipped && !_sweeping);
            if (Equipped && string.IsNullOrEmpty(LastReading)) SetText(ReadyText, false);
        }

        void LateUpdate()
        {
            TickLidarGuide();
            // Stack under the minimap (top-right column) instead of overlapping it.
            if (_panel != null)
            {
                XenoarchUI.Show(_panel, Equipped && !_sweeping && !UIState.BlocksGameplay);
                if (_panel.resolvedStyle.display == DisplayStyle.Flex)
                { _panel.style.top = StyleKeyword.Auto; _panel.style.bottom = UI.HudLayout.ScannerBottom; _panel.style.right = UI.HudLayout.ScannerRight; _panel.style.width = UI.HudLayout.ScannerWidth; }
            }
        }

        void Update()
        {
            if (Equipped && !HasItem) SetEquipped(false);
            if (Equipped && OtherToolEquipped()) SetEquipped(false);
            if (_pulseT >= 0f) AnimatePulse();
            if (_clearAt > 0f && Time.time >= _clearAt) SetText(ReadyText, false);
            // Driving the Grasshopper: its console scanner (RoverDisplays -> PulseFromVehicle) owns the pulse, so the handheld
            // is holstered and ignores 1 / LMB / RT; one click can never fire both.
            if (DMI.Xenoarch.Vehicles.RoverVehicle.AnyOccupied) { if (Equipped) SetEquipped(false); _keyDownAt = -1f; return; }
            if (UIState.BlocksGameplay) { _keyDownAt = -1f; return; }
            var kb = Keyboard.current; var gp = Gamepad.current; var mouse = Mouse.current;
            // Tap 1 equips the scanner; tap 1 again puts it away (both on release). Hold 1 toggles refined scan
            // and its release leaves the scanner in hand (11 Dec 2026, Anthony; the Nov 29 / Dec 6 "tap again = pulse" is undone).
            // Switching to another tool holsters it. LMB / RT still pulse while equipped.
            if ((kb != null && kb.digit1Key.wasPressedThisFrame) || (gp != null && gp.dpad.up.wasPressedThisFrame)) { _keyDownAt = Time.time; _holdHandled = false; }
            bool keyHeld = (kb != null && kb.digit1Key.isPressed) || (gp != null && gp.dpad.up.isPressed);
            if (_keyDownAt >= 0f && keyHeld && !_holdHandled && Time.time - _keyDownAt >= RefineHoldSeconds) { _holdHandled = true; ToggleRefined(); }
            if (_keyDownAt >= 0f && !keyHeld)
            {
                if (!_holdHandled)
                {
                    if (!HasItem && !Equipped)
                    {
                        Debug.Log("[Xenoarch] No handheld scanner in inventory");
                        Toast.Show("You don't have a handheld scanner in inventory.", 3f);
                    }
                    else
                    {
                        bool wasEquipped = Equipped;
                        if (!wasEquipped) SetEquipped(true);
                        if (wasEquipped && Equipped) SetEquipped(false);   // short tap while in hand: put it away
                    }
                }
                _keyDownAt = -1f;
            }
            if (!Equipped || !Refined) StopSweep();
            if (!Equipped) return;
            if (Refined) { UpdateDetector(mouse, gp); return; }
            bool fire = (mouse != null && mouse.leftButton.wasPressedThisFrame) || (gp != null && gp.rightTrigger.wasPressedThisFrame);
            if (fire && Time.time >= _cooldownUntil) Pulse();
        }

        // ------------------------------------------------------------------ detector sweep (ZEN-26)
        // Refined mode only. Tap LMB / RT = the refined pulse (pinpoint + red flag) on release; hold it past
        // SweepHoldSeconds = metal-detector sweep at the aim point: buried finds of the fenced site within detectRadius of
        // the aim glow faintly through the ground (Xenoarch/XRayGlow, ZTest Always) and a tick repeats faster and higher
        // the closer the aim is. Release stops it. DetectorSweepHud (t169u/t170u) shows the half-disc while sweeping.
        public const float SweepHoldSeconds = 0.35f;
        /// <summary>Sweep signal (1 = right over it) at which a find is flagged automatically (0.6 = within 1 m at 2.5 m radius).</summary>
        public const float SweepFlagSignal = 0.6f;
        [Header("Detector sweep (refined mode, hold LMB)")]
        [Tooltip("Aim reach of the sweep (m).")] public float sweepReach = 10f;
        [Tooltip("Finds within this horizontal distance of the aim point are detected (m).")] public float detectRadius = 2.5f;
        float _lmbDownAt = -1f, _nextTick, _sweepText;
        bool _sweeping;
        readonly System.Collections.Generic.List<DMI.Xenoarch.Excavation.BuriedArtifact> _sweepTargets = new System.Collections.Generic.List<DMI.Xenoarch.Excavation.BuriedArtifact>();
        static Material _glowMat; static AudioClip _tick, _close;
        MaterialPropertyBlock _glowProps;
        Camera _cam;
        static readonly RaycastHit[] _sweepHits = new RaycastHit[12];

        void UpdateDetector(Mouse mouse, Gamepad gp)
        {
            bool down = (mouse != null && mouse.leftButton.wasPressedThisFrame) || (gp != null && gp.rightTrigger.wasPressedThisFrame);
            bool held = (mouse != null && mouse.leftButton.isPressed) || (gp != null && gp.rightTrigger.isPressed);
            if (down) { _lmbDownAt = Time.time; }
            if (_lmbDownAt >= 0f && held && !_sweeping && Time.time - _lmbDownAt >= SweepHoldSeconds) StartSweep();
            if (_sweeping && held)
            {
                if (HasCetiSubsurface())
                {
                    SweepSubsurface();
                }
                else Sweep();
            }
            if (_lmbDownAt >= 0f && !held)
            {
                if (!_sweeping && Time.time >= _cooldownUntil) Pulse();   // tap: refined pulse, flags the find
                else if (!_sweeping) { SetText($"Scanner recharging: tap again in {Mathf.Max(0.1f, _cooldownUntil - Time.time):0.0} s."); Beep(0.6f, 1); }
                StopSweep();
                _lmbDownAt = -1f;
            }
        }

        void StartSweep()
        {
            if (HasCetiSubsurface()) { _sweeping = true; return; }
            var site = RefinedSite();
            if (site == null) { Refined = false; SetText("Left the fenced site: back to normal scanning."); Beep(0.5f, 1); _lmbDownAt = -1f; return; }
            _sweeping = true; _nextTick = 0f; _sweepText = 0f;
            _sweepTargets.Clear();
            foreach (var a in FindObjectsByType<DMI.Xenoarch.Excavation.BuriedArtifact>(FindObjectsInactive.Exclude))
                if (a != null && a.Site == site && a.Grid != null && !a.Grid.recovered) _sweepTargets.Add(a);
            if (_glowMat == null) _glowMat = Resources.Load<Material>("Excavation/XRayGlow");
            if (_tick == null) _tick = Resources.Load<AudioClip>("Audio/Scanner/detector_tick");
            if (_close == null) _close = Resources.Load<AudioClip>("Audio/Scanner/detector_close");
            _glowProps ??= new MaterialPropertyBlock();
            if (arms != null) arms.RaiseTemporarily(hand, 0.5f);
            _blips.Clear(); SweepSignal = 0f; SweepDistance = 0f; SweepAimed = false;
            SetText("DETECTOR SWEEP: move the aim over the ground. The tick speeds up near a find.", false);
        }

        void StopSweep()
        {
            if (!_sweeping) return;
            _sweeping = false;
            _sweepTargets.Clear();
            _blips.Clear(); SweepSignal = 0f; SweepDistance = 0f; SweepAimed = false;
            SetText(ReadyText, false);
        }

        void SweepSubsurface()
        {
            if (_cam == null) _cam = PlayerRigLocator.Find()?.ViewCamera ?? Camera.main;
            if (_cam == null) return;
            var provider = DMI.Xenoarch.Excavation.Lidar.LidarSubsurfaceRegistry.For(_cam.transform.position);
            if (provider == null) return;
            var cam = _cam.transform;
            var up = provider.Up(cam.position).normalized;
            if (up.sqrMagnitude < 0.5f) up = Vector3.up;
            var fwd = Vector3.ProjectOnPlane(cam.forward, up).normalized;
            if (fwd.sqrMagnitude < 0.5f) fwd = Vector3.ProjectOnPlane(cam.up, up).normalized;
            int n = Physics.RaycastNonAlloc(cam.position, cam.forward, _sweepHits, sweepReach, ~0, QueryTriggerInteraction.Ignore);
            float hitDistance = float.MaxValue; Vector3 aim = default;
            for (int i = 0; i < n; i++)
            {
                var hit = _sweepHits[i];
                if (hit.collider == null || hit.distance >= hitDistance || hit.transform.IsChildOf(transform.root)) continue;
                hitDistance = hit.distance; aim = hit.point;
            }
            SweepAimed = hitDistance < float.MaxValue;
            _subAnoms.Clear(); _blips.Clear();
            float range = Mathf.Max(1f, refinedRange);
            float depth = ScannerStats.HandheldMaxDepth();
            provider.EnumerateAnomalies(new Bounds(cam.position, Vector3.one * (range + depth + 12f) * 2f), _subAnoms);
            float best = 0f, bestDistance = 0f; int closest = -1;
            for (int i = 0; i < _subAnoms.Count; i++)
            {
                var anomaly = _subAnoms[i];
                var to = Vector3.ProjectOnPlane(anomaly.position - cam.position, up);
                float distance = to.magnitude;
                if (distance > range || Mathf.Max(0f, -Vector3.Dot(anomaly.position - cam.position, up) - 1.3f - anomaly.size.y * 0.5f) > depth + 1f) continue;
                float aimDistance = SweepAimed ? Vector3.ProjectOnPlane(anomaly.position - aim, up).magnitude : float.PositiveInfinity;
                bool inBeam = aimDistance <= detectRadius;
                float signal = inBeam ? Mathf.Clamp01(1f - aimDistance / Mathf.Max(0.01f, detectRadius)) * Mathf.Clamp01(anomaly.strength) : 0f;
                if (signal > best) { best = signal; bestDistance = aimDistance; closest = _blips.Count; }
                _blips.Add(new SweepBlip(Vector3.SignedAngle(fwd, to, up), distance, signal, inBeam, false));
            }
            if (closest >= 0)
            {
                var b = _blips[closest];
                _blips[closest] = new SweepBlip(b.headingDeg, b.rangeM, b.signal01, b.inBeam, true);
            }
            SweepSignal = best; SweepDistance = bestDistance;
            if (best > 0f && Time.time >= _nextTick && _audio != null)
            {
                _nextTick = Time.time + Mathf.Lerp(0.8f, 0.07f, best);
                _audio.pitch = Mathf.Lerp(0.9f, 1.8f, best);
                var clip = best > 0.85f && _close != null ? _close : (_tick != null ? _tick : _beep);
                if (clip != null) _audio.PlayOneShot(clip, Mathf.Lerp(0.5f, 1f, best));
            }
        }

        void Sweep()
        {
            if (_cam == null) _cam = PlayerRigLocator.Find()?.ViewCamera ?? Camera.main;
            if (_cam == null) return;
            // Aim point: nearest hit that is not the player, a trigger or a buried find.
            int n = Physics.RaycastNonAlloc(_cam.transform.position, _cam.transform.forward, _sweepHits, sweepReach, ~0, QueryTriggerInteraction.Ignore);
            float bd = float.MaxValue; Vector3 aim = default;
            for (int i = 0; i < n; i++)
            {
                var h = _sweepHits[i];
                if (h.collider == null || h.distance >= bd || h.collider.transform.IsChildOf(transform.root)) continue;
                if (h.collider.GetComponentInParent<DMI.Xenoarch.Excavation.BuriedArtifact>() != null) continue;
                bd = h.distance; aim = h.point;
            }
            bool aimed = bd < float.MaxValue;
            float best = 0f; DMI.Xenoarch.Excavation.BuriedArtifact nearest = null; float nearestD = 0f;
            float pulse = 0.75f + 0.25f * Mathf.Sin(Time.time * 6f);
            _blips.Clear();
            var cam = _cam.transform;
            var fwd = cam.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.0001f) fwd = cam.right; // fallback
            Vector3 origin = cam.position; origin.y = 0f;
            int closestIdx = -1;
            for (int i = _sweepTargets.Count - 1; i >= 0; i--)
            {
                var a = _sweepTargets[i];
                if (a == null || a.Grid == null || a.Grid.recovered) { _sweepTargets.RemoveAt(i); continue; }
                var world = a.transform.position;
                var to = world - cam.position; to.y = 0f;
                float range = to.magnitude;
                float heading = Vector3.SignedAngle(fwd, to, Vector3.up);
                float signal = 0f; bool inBeam = false;
                if (aimed)
                {
                    var d = world - aim; d.y = 0f;
                    float dist = d.magnitude;
                    if (dist <= detectRadius)
                    {
                        inBeam = true;
                        signal = 1f - dist / detectRadius;
                        if (signal > best) { best = signal; nearest = a; nearestD = dist; closestIdx = _blips.Count; }
                        DrawGlow(a, Mathf.Lerp(0.12f, 0.5f, signal) * pulse);
                    }
                }
                _blips.Add(new SweepBlip(heading, range, signal, inBeam, false));
            }
            if (closestIdx >= 0)
            {
                var b = _blips[closestIdx];
                _blips[closestIdx] = new SweepBlip(b.headingDeg, b.rangeM, b.signal01, b.inBeam, true);
            }
            // t178u: holding the sweep on a find (aim within ~1 m) flags it too, like a tap.
            var flags = DMI.Xenoarch.Excavation.DigSiteFlags.Instance;
            if (nearest != null && best >= SweepFlagSignal && flags != null && flags.TryFlag(nearest.Site, nearest.Grid, out var fmap, out var fspot))
            {
                if (_audio != null) { _audio.pitch = 1.2f; _audio.PlayOneShot(_lock ??= MakeLock(), 0.9f); }
                SetText($"FIND FLAGGED: {fmap.SpotCode(fspot)}. Red flag placed; marked on the dig site map (N).", false);
                _sweepText = Time.time + 1.5f;
            }
            SweepAimed = aimed;
            SweepSignal = best;
            SweepDistance = nearestD;
            // Tick: interval 0.8 s at the edge of the radius down to 0.07 s right over it; pitch rises with it.
            if (nearest != null && Time.time >= _nextTick && _audio != null)
            {
                _nextTick = Time.time + Mathf.Lerp(0.8f, 0.07f, best);
                _audio.pitch = Mathf.Lerp(0.9f, 1.8f, best);
                var clip = best > 0.85f && _close != null ? _close : (_tick != null ? _tick : _beep);
                _audio.PlayOneShot(clip, Mathf.Lerp(0.5f, 1f, best));
            }
            if (Time.time >= _sweepText)
            {
                _sweepText = Time.time + 0.2f;
                SetText(nearest != null
                    ? $"DETECTOR: signal {Mathf.RoundToInt(best * 100f)}%   ~{nearestD:0.0} m from the aim point\nHold the aim over it (or tap LMB / RT) to flag it."
                    : aimed ? "DETECTOR SWEEP: no signal here. Sweep the aim over the ground." : "DETECTOR SWEEP: aim at the ground (within " + sweepReach.ToString("0") + " m).", false);
            }
        }

        void DrawGlow(DMI.Xenoarch.Excavation.BuriedArtifact a, float alpha)
        {
            if (_glowMat == null) return;
            _glowProps.SetFloat("_Alpha", Mathf.Clamp01(alpha));
            var rp = new RenderParams(_glowMat) { matProps = _glowProps, layer = 0, shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = false };
            foreach (var mf in a.GetComponentsInChildren<MeshFilter>(true))
                if (mf != null && mf.sharedMesh != null) Graphics.RenderMesh(rp, mf.sharedMesh, 0, mf.transform.localToWorldMatrix);
        }

        // ------------------------------------------------------------------ refined scanner (ZEN-9B)
        public const float RefineHoldSeconds = 0.6f;
        [Tooltip("Refined scan reach (m, horizontal) for pinpointing buried finds inside a fenced dig site.")] public float refinedRange = 8f;
        /// <summary>Refined mode: pulses pinpoint individual finds of the fenced site you stand in and flag them.</summary>
        public bool Refined { get; private set; }
        float _keyDownAt = -1f; bool _holdHandled;
        string ReadyText => Refined ? "REFINED SCAN ready. Tap LMB / RT: pinpoint + flag the nearest find. Hold LMB / RT: sweep like a metal detector. Hold 1 for normal scan." : "Ready. Pulse to scan (LMB / RT). Hold 1 at a fenced site: refined scan.";

        /// <summary>The fenced (marked) major dig site the player stands in or next to (6 m), if any.</summary>
        DMI.Xenoarch.Excavation.ExcavationSite RefinedSite()
        {
            Vector3 me = transform.position;
            DMI.Xenoarch.Excavation.ExcavationSite best = null; float bd = 6f;
            foreach (var site in DMI.Xenoarch.Excavation.ExcavationSite.Active)
            {
                if (site == null || site.IsCache || !site.BorderVisible) continue;
                var l = site.transform.InverseTransformPoint(me);
                float dx = Mathf.Max(0f, -l.x, l.x - site.Grid.SizeX), dz = Mathf.Max(0f, -l.z, l.z - site.Grid.SizeZ);
                float d = Mathf.Sqrt(dx * dx + dz * dz);
                if (d <= bd) { bd = d; best = site; }
            }
            return best;
        }

        void ToggleRefined()
        {
            if (Refined) { Refined = false; SetText(ReadyText, false); Beep(0.8f, 1); return; }
            if (!HasItem) { Debug.Log("[Xenoarch] No handheld scanner in inventory"); return; }
            var site = RefinedSite();
            if (!Equipped) SetEquipped(true);
            if (HasCetiSubsurface())
            {
                Refined = true;
                SetText($"REFINED SCAN: tap or hold LMB / RT to pinpoint buried finds within {refinedRange:0} m.", false);
                Beep(1.6f, 2);
                return;
            }
            if (site == null) { SetText("Refined scan needs a marked, fenced dig site. Scan to pinpoint a site, then stand inside its fence."); Beep(0.5f, 1); return; }
            Refined = true;
            var map = XenoarchRuntime.Session.DigMaps.Find(site.Definition.Id);
            SetText($"REFINED SCAN: {(map != null ? map.Code + " " : "")}{site.Definition.displayName}\nPulse to pinpoint buried finds within {refinedRange:0} m; each gets a red flag and a spot code.", false);
            Beep(1.6f, 2);
        }

        void RefinedPulse()
        {
            var site = RefinedSite();
            if (HasCetiSubsurface())
            {
                if (!SubsurfaceReading(transform.position, refinedRange, ScannerStats.HandheldMaxDepth(), null, refined: true))
                    SetText($"No buried find within {refinedRange:0} m.");
                return;
            }
            if (site == null) { Refined = false; SetText("Left the fenced site: back to normal scanning."); Beep(0.5f, 1); return; }
            var flags = DMI.Xenoarch.Excavation.DigSiteFlags.Instance;
            if (flags != null && flags.TryPinpoint(site, transform.position, refinedRange, out var map, out var spot, out var find))
            {
                var c = site.CellCentre(find.x, find.y, find.z);
                float ground = DMI.Xenoarch.Excavation.ExcavationSite.GroundAt(c, site.transform.position.y);
                var to = c - transform.position; to.y = 0f;
                float rel = Mathf.DeltaAngle(ViewYaw(), Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg);
                float depth = Mathf.Max(0f, ground - c.y);
                SetText($"FIND PINPOINTED: {map.SpotCode(spot)}\n~{to.magnitude:0.0} m {Direction(rel)}, about {depth:0.0} m down. Red flag placed; marked on the dig site map (N).");
                HasLastFix = true;
                LastSignal01 = 1f;
                LastDistanceM = to.magnitude;
                LastBearingRel = rel;
                LastDepthM = depth;
                if (_audio != null) { _audio.pitch = 1.2f; _audio.PlayOneShot(_lock ??= MakeLock(), 0.9f); }
                return;
            }
            int left = 0;
            var m = XenoarchRuntime.Session.DigMaps.Find(site.Definition.Id);
            foreach (var a in site.Grid.artifacts) if (!a.recovered && (m == null || m.SpotFor(a.index) == null)) left++;
            SetText(left == 0 ? $"No unflagged finds left in {(m != null ? m.Code : "this site")}." : $"No unflagged find within {refinedRange:0} m. {left} more buried in this site: move around and pulse again.");
            Beep(0.7f, 1);
        }

        /// <summary>Raised after each normal (non-refined) pulse has resolved. ScannerEdgeArrows uses it to flash edge arrows toward known targets.</summary>
        public static event System.Action PulseFired;

        /// <summary>Seconds until the next pulse is allowed (0 = ready).</summary>
        public float CooldownRemaining => Mathf.Max(0f, _cooldownUntil - Time.time);
        /// <summary>Absolute heading (deg from north) the last normal pulse was measured against; add <see cref="LastBearingRel"/> for the bearing to the fix.</summary>
        public float LastPulseYaw { get; private set; }
        float _yawOverride = float.NaN;

        /// <summary>
        /// The one shared pulse path for a vehicle console (Grasshopper). Works with the handheld holstered or not owned.
        /// <paramref name="yawDeg"/> is the scan reference heading (rover forward in third person); NaN uses the look ray, as the handheld does.
        /// Returns false while recharging, gated by UI, or with no session.
        /// </summary>
        public bool PulseFromVehicle(float yawDeg)
        {
            if (XenoarchRuntime.Session == null || Def == null || UIState.BlocksGameplay) return false;
            if (Time.time < _cooldownUntil) { Beep(0.6f, 1); return false; }
            Refined = false;
            _yawOverride = yawDeg;
            try { Pulse(); }
            finally { _yawOverride = float.NaN; }
            return true;
        }

        public void Pulse()
        {
            bool refined = Refined;
            if (!refined) LastPulseYaw = ViewYaw();
            PulseCore();
            if (!refined) PulseFired?.Invoke();
        }

        void PulseCore()
        {
            var s = XenoarchRuntime.Session; var d = Def;
            if (s == null || d == null) return;
            _cooldownUntil = Time.time + d.cooldown;
            _pulseT = 0f; _pulseCount++;
            if (arms != null) arms.RaiseTemporarily(hand, 0.5f);
            if (Equipped) ShowLidarGuide();
            if (Refined) { RefinedPulse(); return; }

            var x = s.Exploration;
            string scene = SceneManager.GetActiveScene().name;
            ScanTriangulation.ResetIfSceneChanged(scene);
            Vector3 me = transform.position;
            float range = ScannerStats.HandheldRange(), maxDepth = ScannerStats.HandheldMaxDepth();
            ArchaeologicalSiteDefinition best = null; float bestScore = 0f, bestDist = 0f;
            Vector3 bestPosition = default;
            string cacheLine = CacheReading(me, range);
            bool protoSurface = DMI.Xenoarch.SpaceFlight.TonysMoonLanding.IsOnSurface &&
                DMI.Xenoarch.SpaceFlight.TonysMoonLanding.IsBody(DMI.Xenoarch.SpaceFlight.TonysMoonApproach.ActiveBodyId);
            var candidates = protoSurface ? x.SitesOnBody(DMI.Xenoarch.SpaceFlight.TonysMoonApproach.ActiveBodyId) : x.SitesInScene(scene);
            foreach (var site in candidates)
            {
                var position = site.position;
                if (protoSurface && !DMI.Xenoarch.SpaceFlight.TonysMoonLanding.TryLandedSiteWorldPosition(site.Id, out position)) continue;
                Vector3 flat = position - me; flat.y = 0f;
                float dist = flat.magnitude;
                // Standing on a site always gives a (weak) reading, even past the scanner's depth rating: deep sites
                // used to read "No signal" right on top of them, so they never got marked or fenced (ZEN-8).
                bool onSite = dist <= site.radius;
                if (dist > range + site.radius || (site.depth > maxDepth && !onSite)) continue;
                if (!string.IsNullOrEmpty(site.gateFact) && x.Gate != null && !x.Gate(site.gateFact)) continue; // chain-gated sites stay hidden
                if (DMI.Xenoarch.Excavation.ExcavationSite.IsCleared(site)) continue;                            // ZEN-26: all finds recovered
                float score = site.signalStrength * (1f - Mathf.Clamp01(dist / (range + site.radius))) * Mathf.Max(0.15f, 1f - 0.5f * site.depth / Mathf.Max(0.1f, maxDepth));
                if (score > bestScore) { best = site; bestScore = score; bestDist = dist; bestPosition = position; }
            }

            // ZEN-186: no authored dig site in this scene (Ceti Beta Moon is flown to in Ship_Starter, its authored sites live in TonysMoon_Surface):
            // read the live LiDAR subsurface providers instead, so the handheld finds buried anomalies and logs approximate compass / edge-arrow marks.
            if (best == null && SubsurfaceReading(me, range, maxDepth, cacheLine)) return;

            if (best == null)
            {
                HasLastFix = false;
                LastSignal01 = LastDistanceM = LastBearingRel = LastDepthM = 0f;
                SetText(cacheLine ?? $"No signal within {range:0} m (max depth {maxDepth:0.#} m).");
                Beep(cacheLine != null ? 1.8f : 0.6f, cacheLine != null ? 2 : 1);
                return;
            }

            // Triangulation: distinct scan positions (and the angle between them) tighten every estimate.
            bool wasPinned = x.Site(best.Id).revealLevel >= (int)SiteRevealLevel.Pinpointed;
            var fix = ScanTriangulation.Observe(best.Id, me, bestPosition);
            var rng = new System.Random(best.seed ^ (_pulseCount * 7919));
            float err = (1f - ScannerStats.HandheldAccuracy()) * ScanTriangulation.ErrorScale(fix.quality);
            float distErr = bestDist * err * 0.5f;
            float distShown = Mathf.Max(0f, bestDist + distErr * ((float)rng.NextDouble() * 2f - 1f));
            Vector3 to = bestPosition - me; to.y = 0f;
            float bearing = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg + err * ((float)rng.NextDouble() * 2f - 1f) * 40f;
            float rel = Mathf.DeltaAngle(ViewYaw(), bearing);
            float depthErr = best.depth * err * 0.4f;
            float depthShown = best.depth + depthErr * ((float)rng.NextDouble() * 2f - 1f);

            bool close = bestDist <= d.pinpointRadius + best.radius * 0.25f;
            bool triangulated = fix.quality >= ScanTriangulation.PinpointFix;
            bool pin = close || triangulated;
            x.Site(best.Id).surfaceScanned = true;
            x.Reveal(best.Id, pin ? (int)SiteRevealLevel.Pinpointed : (int)SiteRevealLevel.SurfaceSignal);
            if (pin) { SiteMarkerDirector.Instance?.Refresh(); SiteMarkerDirector.Instance?.Ping(best.Id); }

            HasLastFix = true;
            LastSignal01 = Mathf.Clamp01(bestScore);
            LastDistanceM = distShown;
            LastBearingRel = rel;
            LastDepthM = depthShown;
            string fixLine = $"Fix {Mathf.RoundToInt(fix.quality * 100f)}%  {ScanTriangulation.Advice(fix)}";
            string body = pin
                ? $"PINPOINTED{(triangulated && !close ? " (triangulated)" : "")}: {best.displayName}\n~{distShown:0} m {Direction(rel)}   depth {depthShown:0.0} m ±{Mathf.Max(0.1f, depthErr):0.0}\n{(wasPinned ? "Site already marked." : "Site marked.")}"
                : $"Signal {Mathf.RoundToInt(bestScore * 100f)}%   ~{distShown:0} m ±{Mathf.Max(1f, distErr):0} {Direction(rel)}\nDepth ~{depthShown:0.0} m ±{Mathf.Max(0.1f, depthErr):0.0}\n{fixLine}";
            SetText(body + (cacheLine != null ? "\n" + cacheLine : ""));
            if (_pulse != null) _pulse.style.borderTopColor = _pulse.style.borderBottomColor = _pulse.style.borderLeftColor = _pulse.style.borderRightColor = pin ? XenoarchPalette.Bar : XenoarchPalette.Highlight;
            // Audio: pitch rises with signal and fix; a pinpoint lock plays a quick rising triple.
            if (pin && !wasPinned && _audio != null) { _audio.pitch = 1f; _audio.PlayOneShot(_lock ??= MakeLock(), 0.9f); }
            else Beep(1f + bestScore * 1.2f + fix.quality * 0.6f, pin ? 2 : 1 + Mathf.RoundToInt(bestScore * 3f));
        }

        static readonly List<DMI.Xenoarch.Excavation.Lidar.LidarAnomaly> _subAnoms = new List<DMI.Xenoarch.Excavation.Lidar.LidarAnomaly>(16);
        struct SubHit { public Vector3 pos; public float score, flat, depth; public int key; }
        static readonly List<SubHit> _subHits = new List<SubHit>(16);

        /// <summary>
        /// ZEN-186 (11 Dec 2026): handheld pulse over the LiDAR subsurface registry, both directions. Pre-LiDAR: buried anomalies within the handheld's
        /// range and depth rating give an approximate, non-spoilery SUBSURFACE SIGNAL and are logged to <see cref="DMI.Xenoarch.Excavation.Lidar.LidarPois"/>
        /// (low confidence, keyed by the anomaly so a later LiDAR 6 scan refines the same marker) for the compass, edge arrows and the scanner screen.
        /// Post-LiDAR: LiDAR 6 returns already logged on this body are read back here when no fresh contact is in range. False = nothing to report.
        /// </summary>
        bool HasCetiSubsurface() =>
            DMI.Xenoarch.SpaceFlight.TonysMoonLanding.IsBody(
                DMI.Xenoarch.Excavation.Lidar.LidarSubsurfaceRegistry.For(transform.position)?.BodyId);

        bool SubsurfaceReading(Vector3 me, float range, float maxDepth, string cacheLine, bool refined = false)
        {
            var prov = DMI.Xenoarch.Excavation.Lidar.LidarSubsurfaceRegistry.For(me);
            if (prov == null) return false;
            Vector3 up = prov.Up(me); if (up.sqrMagnitude < 0.5f) up = Vector3.up;
            string body = prov.BodyId ?? "";
            float reach = refined ? range : range + 2f, vert = maxDepth + 12f;
            _subAnoms.Clear(); _subHits.Clear();
            try { prov.EnumerateAnomalies(new Bounds(me, new Vector3(reach * 2f, vert * 2f, reach * 2f)), _subAnoms); }
            catch (System.Exception e) { Debug.LogWarning("[Scanner] subsurface provider failed: " + e.Message); }
            float acc = Mathf.Clamp01(ScannerStats.HandheldAccuracy());
            for (int i = 0; i < _subAnoms.Count; i++)
            {
                var a = _subAnoms[i];
                var d = a.position - me;
                float flat = Vector3.ProjectOnPlane(d, up).magnitude;
                if (flat > reach) continue;
                float depth = Mathf.Max(0f, -Vector3.Dot(d, up) - 1.3f - a.size.y * 0.5f);   // tool is ~1.3 m above the feet
                if (depth > maxDepth + 1f) continue;
                float score = Mathf.Clamp01(a.strength) * (1f - Mathf.Clamp01(flat / reach)) * Mathf.Max(0.15f, 1f - 0.5f * depth / Mathf.Max(0.1f, maxDepth));
                if (score < 0.03f) continue;
                // Approximate position: stable hashed offset per object, shrinking with accuracy and closeness (never the exact spot).
                uint h = (uint)a.seed * 2654435761u; h ^= h >> 15;
                float ang = (h & 0xFFFF) / 65536f * Mathf.PI * 2f;
                float rad = (1.5f + (1f - acc) * flat * 0.35f) * (0.5f + 0.5f * ((h >> 16) / 65536f));
                var ax = Vector3.ProjectOnPlane(Vector3.right, up); if (ax.sqrMagnitude < 1e-4f) ax = Vector3.ProjectOnPlane(Vector3.forward, up);
                ax.Normalize(); var az = Vector3.Cross(up, ax);
                var p = refined ? a.position : a.position + ax * (Mathf.Cos(ang) * rad) + az * (Mathf.Sin(ang) * rad);
                _subHits.Add(new SubHit { pos = p, score = score, flat = Vector3.ProjectOnPlane(p - me, up).magnitude, depth = depth, key = a.seed });
            }
            _subHits.Sort((x, y) => y.score.CompareTo(x.score));
            int marked = 0;
            for (int i = 0; i < _subHits.Count && i < 4; i++)
                if (DMI.Xenoarch.Excavation.Lidar.LidarPois.Mark(_subHits[i].key, body, _subHits[i].pos, up, refined ? 1f : 0.2f * _subHits[i].score)) marked++;

            bool fromLidar = false;
            SubHit best = default;
            if (_subHits.Count > 0) best = _subHits[0];
            else
            {
                if (refined) return false;
                // Post-LiDAR: nearest LiDAR 6 return already logged on this body (the compass and arrows show it too).
                var pois = DMI.Xenoarch.Excavation.Lidar.LidarPois.All; float bd = range * 1.5f;
                for (int i = 0; i < pois.Count; i++)
                {
                    var q = pois[i];
                    if (!string.IsNullOrEmpty(body) && !string.IsNullOrEmpty(q.bodyId) && q.bodyId != body) continue;
                    float f = Vector3.ProjectOnPlane(q.pos - me, up).magnitude;
                    if (f < bd) { bd = f; best = new SubHit { pos = q.pos, score = Mathf.Clamp01(q.confidence), flat = f, depth = -1f, key = q.key }; fromLidar = true; }
                }
                if (!fromLidar) return false;
            }

            var to = best.pos - me; to = Vector3.ProjectOnPlane(to, up);
            float bearing = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
            float rel = Mathf.DeltaAngle(ViewYaw(), bearing);
            HasLastFix = true;
            LastSignal01 = Mathf.Clamp01(best.score);
            LastDistanceM = best.flat;
            LastBearingRel = rel;
            LastDepthM = Mathf.Max(0f, best.depth);
            string text = refined ? $"REFINED RETURN {best.flat:0.0} m {Direction(rel)}\nDepth ~{best.depth:0.0} m. Marked on compass and minimap." : fromLidar
                ? $"LIDAR RETURN ~{best.flat:0} m {Direction(rel)}\nLogged by LiDAR 6 ({Mathf.RoundToInt(best.score * 100f)}% confidence). Dig there."
                : $"SUBSURFACE SIGNAL {Mathf.RoundToInt(best.score * 100f)}%   ~{best.flat:0} m {Direction(rel)}\nDepth ~{best.depth:0.0} m. {_subHits.Count} contact{(_subHits.Count == 1 ? "" : "s")}{(marked > 0 ? ", marked on compass" : "")}. Narrow it down with LiDAR 6.";
            SetText(text + (cacheLine != null ? "\n" + cacheLine : ""));
            Beep(1f + best.score * 1.2f, 1 + Mathf.RoundToInt(best.score * 3f));
            return true;
        }

        /// <summary>Random valuable caches: a pulse reveals the nearest uncollected cache within the scan radius (marked
        /// with a gold border, dig it out with the shovel).</summary>
        string CacheReading(Vector3 me, float range)
        {
            var dir = DMI.Xenoarch.Valuables.ValuableSiteDirector.Instance;
            if (dir == null || !dir.Nearest(me, range, false, out var v, out float dist)) return null;
            bool isNew = !XenoarchRuntime.Session.Valuables.IsRevealed(v.id);
            dir.Reveal(v);
            var to = v.position - me; to.y = 0f;
            float rel = Mathf.DeltaAngle(ViewYaw(), Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg);
            return $"VALUABLE SIGNATURE ~{dist:0} m {Direction(rel)}{(isNew ? ". Marked." : "")}";
        }

        static string Direction(float rel)
        {
            float a = Mathf.Abs(rel);
            if (a < 20f) return "ahead";
            if (a > 150f) return "behind";
            return (rel > 0 ? "right" : "left") + (a < 70f ? ", ahead" : a > 110f ? ", behind" : "");
        }

        /// <summary>Scan readings clear after this many seconds (the pinpointed site keeps its square border).</summary>
        public const float ReadingSeconds = 5f;
        float _clearAt = -1f;

        void SetText(string t, bool timed = true)
        {
            LastReading = t; if (_text != null) _text.text = t;
            _clearAt = timed ? Time.time + ReadingSeconds : -1f;
        }

        void Beep(float pitch, int count)
        {
            if (_audio == null || _beep == null) return;
            _audio.pitch = pitch;
            for (int i = 0; i < count; i++) _audio.PlayOneShot(_beep, 1f / (1 + i * 0.3f));
        }

        void AnimatePulse()
        {
            _pulseT += Time.deltaTime;
            float t = _pulseT / 0.9f;
            if (_pulse == null) return;
            if (t >= 1f) { _pulseT = -1f; XenoarchUI.Show(_pulse, false); return; }
            XenoarchUI.Show(_pulse, true);
            float size = Mathf.Lerp(40f, 900f, t);
            _pulse.style.width = size; _pulse.style.height = size;
            _pulse.style.marginLeft = -size / 2; _pulse.style.marginTop = -size / 2;
            _pulse.style.opacity = 1f - t;
        }

        void BuildUi()
        {
            var host = new GameObject("Surface Scanner UI");
            host.transform.SetParent(transform, false);
            _doc = host.AddComponent<UIDocument>();
            _doc.panelSettings = XenoarchUI.LoadPanelSettings();
            _doc.sortingOrder = 5;
            var root = _doc.rootVisualElement; DMI.Xenoarch.UI.XenoarchUI.FillRoot(root);
            if (root == null) return;
            var uss = Resources.Load<StyleSheet>("UI/Xenoarch"); if (uss != null) root.styleSheets.Add(uss);
            root.pickingMode = PickingMode.Ignore;
            var fill = new VisualElement(); fill.AddToClassList("xa-fill"); fill.pickingMode = PickingMode.Ignore; root.Add(fill);
            _pulse = new VisualElement(); _pulse.AddToClassList("xa-scan__pulse"); _pulse.pickingMode = PickingMode.Ignore; fill.Add(_pulse);
            XenoarchUI.Show(_pulse, false);
            _panel = new VisualElement(); _panel.AddToClassList("xa-scan"); _panel.pickingMode = PickingMode.Ignore; fill.Add(_panel);
            var title = new Label("SURFACE SCANNER"); title.AddToClassList("xa-scan__title"); _panel.Add(title);
            _text = new Label(); _text.AddToClassList("xa-scan__text"); _panel.Add(_text);
            var hint = new Label("LMB/RT: pulse   scan from different spots to triangulate   tap 1/D-pad up: put away   hold 1: refined scan"); hint.AddToClassList("xa-hint"); _panel.Add(hint);
            XenoarchUI.Show(_panel, false);
            _guideLayer = new VisualElement { pickingMode = PickingMode.Ignore };
            _guideLayer.AddToClassList("xa-fill");
            fill.Add(_guideLayer);
            XenoarchUI.Show(_guideLayer, false);
        }

        void ShowLidarGuide()
        {
            _guidePoints.Clear();
            _guideUntil = 0f;
            var provider = LidarPois.GuideProvider;
            if (provider == null || LidarPois.GuideKeys.Count == 0 ||
                LidarSubsurfaceRegistry.For(transform.position) != provider) return;

            // Read the same scanned area again so recovered objects drop out of the guide.
            _guideAnomalies.Clear();
            provider.EnumerateAnomalies(LidarPois.GuideBounds, _guideAnomalies);
            foreach (var anomaly in _guideAnomalies)
            {
                if (!LidarPois.GuideKeys.Contains(anomaly.seed)) continue;
                var up = provider.Up(anomaly.position).normalized;
                if (up.sqrMagnitude < 0.5f) continue;
                var above = anomaly.position + up * (LidarPois.GuideBounds.extents.x + 2f);
                int count = Physics.RaycastNonAlloc(above, -up, _guideHits, LidarPois.GuideBounds.extents.x + 3f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                float nearest = float.PositiveInfinity;
                Vector3 ground = default;
                for (int i = 0; i < count; i++)
                {
                    var hit = _guideHits[i];
                    if (hit.distance >= nearest || hit.transform.IsChildOf(transform)) continue;
                    nearest = hit.distance;
                    ground = hit.point;
                }
                if (!float.IsInfinity(nearest)) _guidePoints.Add((anomaly.seed, ground, up));
            }

            _guideShownScan = LidarPois.GuideScan;
            if (_guidePoints.Count > 0) _guideUntil = Time.time + GuideSeconds;
        }

        void TickLidarGuide()
        {
            if (_guideLayer?.panel == null) return;
            float remaining = _guideUntil - Time.time;
            bool visible = Equipped && remaining > 0f && !UIState.BlocksGameplay &&
                _guideShownScan == LidarPois.GuideScan && LidarPois.GuideKeys.Count > 0;
            XenoarchUI.Show(_guideLayer, visible);
            if (!visible) return;

            var cam = ScannerViewCamera();
            if (cam == null) { XenoarchUI.Show(_guideLayer, false); return; }
            _guideLayer.style.opacity = Mathf.Clamp01(remaining / 1.5f);
            float hover = 0.05f;
            int used = 0;
            foreach (var point in _guidePoints)
            {
                if (!LidarPois.GuideKeys.Contains(point.key)) continue;
                var world = point.ground + point.up * hover;
                var viewport = cam.WorldToViewportPoint(world);
                if (viewport.z <= 0f || viewport.x < 0f || viewport.x > 1f || viewport.y < 0f || viewport.y > 1f) continue;

                if (used == _guideArrows.Count)
                {
                    var arrow = new VisualElement { pickingMode = PickingMode.Ignore };
                    arrow.style.position = Position.Absolute;
                    arrow.style.width = 16f * GuideArrowScale;
                    arrow.style.height = 22f * GuideArrowScale;
                    arrow.generateVisualContent += PaintGuideArrow;
                    _guideArrows.Add(arrow);
                    _guideLayer.Add(arrow);
                }

                var marker = _guideArrows[used++];
                Vector2 position = _guideLayer.WorldToLocal(RuntimePanelUtils.CameraTransformWorldToPanel(_guideLayer.panel, world, cam));
                marker.style.left = position.x - 8f * GuideArrowScale;
                marker.style.top = position.y - 20f * GuideArrowScale;
                XenoarchUI.Show(marker, true);
            }
            for (int i = used; i < _guideArrows.Count; i++) XenoarchUI.Show(_guideArrows[i], false);
        }

        static void PaintGuideArrow(MeshGenerationContext context)
        {
            var p = context.painter2D;
            p.fillColor = new Color(1f, 0.72f, 0.2f);
            p.strokeColor = new Color(0.15f, 0.08f, 0.02f);
            p.lineWidth = 0.2f * GuideArrowScale;
            p.BeginPath();
            p.MoveTo(new Vector2(7f, 2f) * GuideArrowScale);
            p.LineTo(new Vector2(9f, 2f) * GuideArrowScale);
            p.LineTo(new Vector2(9f, 12f) * GuideArrowScale);
            p.LineTo(new Vector2(13f, 12f) * GuideArrowScale);
            p.LineTo(new Vector2(8f, 20f) * GuideArrowScale);
            p.LineTo(new Vector2(3f, 12f) * GuideArrowScale);
            p.LineTo(new Vector2(7f, 12f) * GuideArrowScale);
            p.ClosePath();
            p.Fill();
            p.Stroke();
        }

        Camera _viewCam;

        Camera ScannerViewCamera()
        {
            if (_viewCam == null || !_viewCam.isActiveAndEnabled)
            {
                var rig = PlayerRigLocator.Find();
                _viewCam = rig != null && rig.ViewCamera != null ? rig.ViewCamera : Camera.main;
            }
            return _viewCam;
        }

        /// <summary>Heading (deg) the player is looking, from the view camera's flattened forward. Uses the camera's up
        /// vector when looking almost straight down (scanning the ground), where Euler yaw is unreliable.</summary>
        float ViewYaw()
        {
            if (!float.IsNaN(_yawOverride)) return _yawOverride;
            var cam = ScannerViewCamera();
            var t = cam != null ? cam.transform : transform;
            var f = t.forward; f.y = 0f;
            if (f.sqrMagnitude < 0.04f) { f = t.up; f.y = 0f; }
            if (f.sqrMagnitude < 1e-6f) return transform.eulerAngles.y;
            return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }

        /// <summary>Nearest revealable dig site in this scene (gated chain sites stay hidden), with its flat distance.</summary>
        public static ArchaeologicalSiteDefinition NearestSite(Vector3 from, float maxDist, out float dist)
        {
            dist = 0f;
            var x = XenoarchRuntime.Session?.Exploration;
            if (x == null) return null;
            ArchaeologicalSiteDefinition best = null; float bd = maxDist;
            foreach (var site in x.SitesInScene(SceneManager.GetActiveScene().name))
            {
                if (!string.IsNullOrEmpty(site.gateFact) && x.Gate != null && !x.Gate(site.gateFact)) continue;
                if (DMI.Xenoarch.Excavation.ExcavationSite.IsCleared(site)) continue;   // ZEN-26
                var f = site.position - from; f.y = 0f;
                float d = f.magnitude;
                if (d < bd) { bd = d; best = site; }
            }
            dist = bd;
            return best;
        }

        /// <summary>Pinpoint lock: three quick rising tones.</summary>
        static AudioClip MakeLock()
        {
            const int rate = 22050; int seg = rate / 14, n = seg * 3;
            var data = new float[n]; float[] f = { 990f, 1320f, 1760f };
            for (int i = 0; i < n; i++) { int k = i / seg; float t = (i % seg) / (float)rate; data[i] = Mathf.Sin(2f * Mathf.PI * f[k] * t) * Mathf.Exp(-t * 30f) * 0.55f; }
            var clip = AudioClip.Create("ScannerLock", n, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        static AudioClip MakeBeep()
        {
            const int rate = 22050; int n = rate / 12;
            var data = new float[n];
            for (int i = 0; i < n; i++) { float t = i / (float)rate; data[i] = Mathf.Sin(2f * Mathf.PI * 880f * t) * Mathf.Exp(-t * 40f) * 0.6f; }
            var clip = AudioClip.Create("ScannerBeep", n, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
