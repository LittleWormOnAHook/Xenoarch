using System.Collections.Generic;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.SpaceFlight;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Foundation Phase 1B - Pocket Interior v2 (ramp zone). Stops the ship cabin (the ship's <c>_Interior</c> and <c>_Props</c>
    /// subtrees: on Mark_1 about 1,400 renderers and 66+ lights) from rendering and lighting while nobody can see it.
    /// It uses <c>Renderer.forceRenderingOff</c> and <c>Light.enabled</c> only, so colliders, interactables, audio and scripts keep
    /// working, and it restores exactly the renderers / lights it changed. Runtime only (no prefab or scene edits).
    ///
    /// <para><b>When it loads.</b> While the player walks on the moon (<see cref="TonysMoonLandedFrame.PlayerOffShip"/>) the cabin is
    /// driven by the PLAYER's position (not the camera) against two ship-local boxes built every 0.2 s from the ramp plate's
    /// collider in its current (open or closed) pose: a small LOAD box (the ramp plus a few metres around it) and a larger UNLOAD
    /// box (hysteresis). Aboard / seated / not landed / airlock-exit visit keep the old behaviour (everything visible at once, or
    /// culled at once for the visit).</para>
    ///
    /// <para><b>Staging.</b> Stage 1 (entering the load box): the cabin renderers come back. Stage 2: the cabin fill lights fade in
    /// over <see cref="LightFadeInSeconds"/> once the player is past the hinge end of the ramp, or <see cref="LightDelaySeconds"/>
    /// after stage 1, whichever is first. Unload runs the other way: lights fade out first, then the renderers are hidden.</para>
    ///
    /// <para><b>Interior-only light layer.</b> Once the ship is landed, every cabin light (everything under the ship root except the
    /// player's own lights and the two exterior "Flood Light" spots on the hull node) is moved to rendering layer
    /// <see cref="InteriorLightLayerBit"/> only, and the cabin / interior renderers get that bit added on top of Default, so the sun
    /// still lights them but the cabin fills no longer reach the outer hull (the pink / magenta hull). Originals are restored on
    /// disable / ship change.</para>
    /// </summary>
    [DefaultExecutionOrder(900)]
    public sealed class ShipPocketInterior : MonoBehaviour
    {
        // ---------------------------------------------------------------- tunables
        /// <summary>Metres the LOAD box extends past the ramp tip (the end that touches the ground).</summary>
        public static float RampMarginTip = 2.5f;
        /// <summary>Metres the LOAD box extends past the hinge end of the ramp (toward the deck).</summary>
        public static float RampMarginHinge = 1.0f;
        /// <summary>Metres the LOAD box extends past the ramp's long sides.</summary>
        public static float RampMarginSide = 1.5f;
        /// <summary>The UNLOAD box is the load box grown by this much on every horizontal side (hysteresis).</summary>
        public static float UnloadExtraMeters = 3f;
        /// <summary>Vertical slack below / above the ramp plate (m) for both boxes.</summary>
        public static float ZoneBelowMeters = 3f, ZoneAboveMeters = 8f;
        /// <summary>Stage 2 starts this long after stage 1 even if the player has not passed the hinge yet.</summary>
        public static float LightDelaySeconds = 1.5f;
        public static float LightFadeInSeconds = 1.25f;
        public static float LightFadeOutSeconds = 0.35f;
        /// <summary>Within this distance (m) of the hinge end the player counts as "past the hinge".</summary>
        public static float PastHingeMeters = 0.75f;
        /// <summary>Rendering-layer bit for the cabin fills (bit 6 = "Light Layer 6"; 0x1 is Default, 0x20 is SpaceLit).</summary>
        public static uint InteriorLightLayerBit = 1u << 6;
        /// <summary>Master switch for the interior-only light layer.</summary>
        public static bool UseInteriorLightLayer = true;
        /// <summary>Master switch (false = never cull; restores immediately).</summary>
        public static bool Enabled = true;
        /// <summary>Keep the cabin visible regardless of state (e.g. a future cutscene or debug view).</summary>
        public static bool ForceVisible;

        /// <summary>Direct children of the ship root whose renderers are hidden when the cabin is culled.</summary>
        public static readonly string[] CabinRoots = { "_Interior", "_Props" };
        /// <summary>The hull node (direct child of the ship root). Its lights are cabin lights, its renderers are hull.</summary>
        public const string BodyRoot = "Spaceship_Constellation_Body_1";
        /// <summary>Explicit list: names of direct children of <see cref="BodyRoot"/> whose lights are EXTERIOR and stay on
        /// Default / always on (Mark_1_StandMode/Spaceship_Constellation_Body_1/Flood Light, two of them).</summary>
        public static readonly string[] BodyExteriorLightRoots = { "Flood Light" };
        /// <summary>Hull-node renderers under an ancestor whose name contains one of these are interior surfaces: they get the
        /// interior light bit too (floor underside, cockpit pieces, the docked shuttle) so the cabin fills still light them.</summary>
        public static readonly string[] BodyInteriorKeywords = { "Interior", "Cockpit", "Mark_2 Shuttle", "Plate_Form" };
        /// <summary>...except under these (the boarding ramp's plate / pistons are outside surfaces).</summary>
        public static readonly string[] BodyInteriorExclude = { "Pneumatic_Door" };

        public static ShipPocketInterior Instance { get; private set; }
        /// <summary>True while the cabin renderers are hidden (lights are already off by then).</summary>
        public static bool IsCulled => Instance != null && Instance._rendHidden;

        enum LightPhase { On, FadingIn, Off, FadingOut }

        struct LightRec { public Light l; public float baseI; public float written; public bool skip; }
        struct RendLayer { public Renderer r; public uint orig; }
        struct LightLayer { public Light l; public uint orig; }

        // renderer culling
        readonly List<Renderer> _scanR = new List<Renderer>(1024);
        readonly List<Light> _scanL = new List<Light>(128);
        readonly List<Renderer> _offR = new List<Renderer>(1024);
        bool _rendHidden;

        // light staging
        readonly List<LightRec> _held = new List<LightRec>(128);
        LightPhase _lightPhase = LightPhase.On;
        float _fade = 1f;
        float _shownAt;
        bool _zoneLoaded = true;

        // interior light layer bookkeeping
        readonly List<RendLayer> _layerR = new List<RendLayer>(2048);
        readonly List<LightLayer> _layerL = new List<LightLayer>(128);
        Transform _layerShip;
        int _layerHier = -1;
        float _nextLayerCheck;

        // ship / zone cache
        Transform _ship;
        float _nextShipLookup;
        float _nextZone;
        bool _zoneValid;
        Vector3 _loadMin, _loadMax, _unloadMin, _unloadMax, _plateMin, _plateMax;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Instance = null; Enabled = true; ForceVisible = false; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (Instance != null) return;
            var go = new GameObject("[Xenoarch Ship Pocket Interior]") { hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<ShipPocketInterior>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        void OnEnable() => SceneManager.sceneUnloaded += OnUnloaded;

        void OnDisable()
        {
            SceneManager.sceneUnloaded -= OnUnloaded;
            LightsOnNow();
            ShowRenderers("disabled");
            ReleaseLayers();
            if (Instance == this) Instance = null;
        }

        void OnUnloaded(Scene s)
        {
            // The ship's scene went away: everything we recorded is destroyed or about to be; put back what is still alive.
            LightsOnNow();
            ShowRenderers("scene unloaded");
            if (_ship == null) { _ship = null; _zoneValid = false; }
            if (_layerShip == null) { _layerR.Clear(); _layerL.Clear(); _layerShip = null; _layerHier = -1; }
        }

        // ---------------------------------------------------------------- per frame

        void LateUpdate()
        {
            float now = Time.unscaledTime;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);

            if (UseInteriorLightLayer && Enabled && TonysMoonLandedFrame.IsAttached && now >= _nextLayerCheck) EnsureLayers(now);

            bool wantRend, wantLights, immediate;
            Decide(now, out wantRend, out wantLights, out immediate);

            if (immediate)
            {
                if (wantRend) { ShowRenderers("visible"); LightsOnNow(); }
                else { LightsOffNow(); HideRenderers(); }
                return;
            }

            // staged: stage 1 renderers, stage 2 lights (in), lights first then renderers (out)
            if (wantRend)
            {
                if (_rendHidden) { ShowRenderers("ramp zone: stage 1"); _shownAt = now; }
                if (_lightPhase == LightPhase.FadingOut) BeginFadeIn();
                else if (_lightPhase == LightPhase.Off && wantLights) BeginFadeIn();
            }
            else
            {
                if (_lightPhase == LightPhase.On) BeginFadeOut();
                else if (_lightPhase == LightPhase.FadingIn) _lightPhase = LightPhase.FadingOut;
                else if (_lightPhase == LightPhase.Off && !_rendHidden) HideRenderers();
            }
            AdvanceFade(dt);
        }

        /// <summary>What the cabin should be doing this frame. <paramref name="immediate"/> = apply at once, no staging.</summary>
        void Decide(float now, out bool wantRend, out bool wantLights, out bool immediate)
        {
            wantRend = true; wantLights = true; immediate = true;
            if (!Enabled || ForceVisible) { _zoneLoaded = true; return; }
            if (TonysMoonVisit.IsActive)                     // out via the airlock: the return trip is a teleport
            {
                wantRend = false; wantLights = false; _zoneLoaded = false;
                return;
            }
            if (!TonysMoonLandedFrame.IsAttached || !TonysMoonLandedFrame.PlayerOffShip)
            {
                _zoneLoaded = true;                          // aboard / seated / spawn inside / not landed: everything on, now
                return;
            }

            // Off the ship, walking: drive the cabin from the player's position vs the ramp zone.
            var ship = GetShip(now);
            var player = PlayerRigLocator.Find();
            if (ship == null || player == null || player.Root == null || !UpdateZone(ship, now)) { _zoneLoaded = true; return; }
            Vector3 lp = ship.InverseTransformPoint(player.Root.position);
            bool inLoad = Inside(lp, _loadMin, _loadMax);
            bool inUnload = Inside(lp, _unloadMin, _unloadMax);
            _zoneLoaded = _zoneLoaded ? inUnload : inLoad;

            immediate = false;
            wantRend = _zoneLoaded;
            float s = ShipRampHinge.HingeSideShipLocal.x;
            bool pastHinge = s < 0f ? lp.x <= _plateMin.x + PastHingeMeters : lp.x >= _plateMax.x - PastHingeMeters;
            wantLights = pastHinge || now - _shownAt >= LightDelaySeconds;
        }

        static bool Inside(Vector3 p, Vector3 mn, Vector3 mx) =>
            p.x >= mn.x && p.x <= mx.x && p.y >= mn.y && p.y <= mx.y && p.z >= mn.z && p.z <= mx.z;

        // ---------------------------------------------------------------- ship / zone

        Transform GetShip(float now)
        {
            if (_ship != null) return _ship;
            if (now < _nextShipLookup) return null;
            _nextShipLookup = now + 0.5f;
            _ship = ShipRampGeometry.FindShip();
            return _ship;
        }

        /// <summary>Rebuilds the ship-local load / unload boxes from the ramp plate's collider (0.2 s cache). False = no ramp to anchor on.</summary>
        bool UpdateZone(Transform ship, float now)
        {
            if (_zoneValid && now < _nextZone) return true;
            _nextZone = now + 0.2f;
            var hinge = ShipRampHinge.Instance;
            var plate = hinge != null && hinge.plate != null ? hinge.plate : ShipRampGeometry.FindPlate();
            var box = plate != null ? plate.GetComponent<BoxCollider>() : null;
            if (box == null) { _zoneValid = false; return false; }

            var c = box.center; var h = box.size * 0.5f;
            var mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var mx = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            var t = box.transform;
            for (int i = 0; i < 8; i++)
            {
                var local = new Vector3(c.x + ((i & 1) == 0 ? -h.x : h.x), c.y + ((i & 2) == 0 ? -h.y : h.y), c.z + ((i & 4) == 0 ? -h.z : h.z));
                var p = ship.InverseTransformPoint(t.TransformPoint(local));
                mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p);
            }
            _plateMin = mn; _plateMax = mx;

            // Hinge end = ship-local HingeSideShipLocal (the deck end); the tip end (touching the ground) is the opposite side.
            float hingeMin = ShipRampHinge.HingeSideShipLocal.x < 0f ? RampMarginHinge : RampMarginTip;
            float hingeMax = ShipRampHinge.HingeSideShipLocal.x < 0f ? RampMarginTip : RampMarginHinge;
            _loadMin = new Vector3(mn.x - hingeMin, mn.y - ZoneBelowMeters, mn.z - RampMarginSide);
            _loadMax = new Vector3(mx.x + hingeMax, mx.y + ZoneAboveMeters, mx.z + RampMarginSide);
            var grow = new Vector3(UnloadExtraMeters, 0f, UnloadExtraMeters);
            _unloadMin = _loadMin - grow;
            _unloadMax = _loadMax + grow;
            _zoneValid = true;
            return true;
        }

        // ---------------------------------------------------------------- stage 1: renderers

        void HideRenderers()
        {
            if (_rendHidden) return;
            var ship = _ship != null ? _ship : ShipRampGeometry.FindShip();
            if (ship == null) return;                                    // no ship in the loaded scenes: nothing to cull
            _ship = ship;
            _offR.Clear();
            for (int c = 0; c < ship.childCount; c++)
            {
                var child = ship.GetChild(c);
                if (System.Array.IndexOf(CabinRoots, child.name) < 0) continue;
                child.GetComponentsInChildren(true, _scanR);
                for (int i = 0; i < _scanR.Count; i++)
                {
                    var r = _scanR[i];
                    if (r == null || r.forceRenderingOff) continue;
                    r.forceRenderingOff = true;
                    _offR.Add(r);
                }
            }
            _scanR.Clear();
            _rendHidden = true;
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[Xenoarch] Pocket Interior: cabin culled ({0} renderers, {1} lights).", _offR.Count, _held.Count);
        }

        void ShowRenderers(string why)
        {
            if (!_rendHidden) return;
            for (int i = 0; i < _offR.Count; i++) if (_offR[i] != null) _offR[i].forceRenderingOff = false;
            int r = _offR.Count;
            _offR.Clear();
            _rendHidden = false;
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[Xenoarch] Pocket Interior: cabin restored ({0} renderers; {1}).", r, why);
        }

        // ---------------------------------------------------------------- stage 2: lights

        /// <summary>Every cabin light under the ship root (all lights except the player's own and the exterior flood lights).</summary>
        void CollectCabinLights(Transform ship, List<Light> dst)
        {
            dst.Clear();
            var player = PlayerRigLocator.Find();
            Transform playerRoot = player != null ? player.Root : null;
            for (int c = 0; c < ship.childCount; c++)
            {
                var child = ship.GetChild(c);
                bool body = child.name == BodyRoot;
                child.GetComponentsInChildren(true, _scanL);
                for (int i = 0; i < _scanL.Count; i++)
                {
                    var l = _scanL[i];
                    if (l == null) continue;
                    if (playerRoot != null && l.transform.IsChildOf(playerRoot)) continue;   // helmet lamp / handheld
                    if (body && IsExteriorBodyLight(l.transform, child)) continue;
                    dst.Add(l);
                }
            }
            _scanL.Clear();
        }

        static bool IsExteriorBodyLight(Transform t, Transform body)
        {
            // Walk up to the direct child of the hull node that holds this light and compare its name with the explicit list.
            var a = t;
            while (a != null && a.parent != body) a = a.parent;
            return a != null && System.Array.IndexOf(BodyExteriorLightRoots, a.name) >= 0;
        }

        /// <summary>Remember the cabin lights that are on right now (their intensity too), so they can be faded and restored exactly.</summary>
        void CaptureLights()
        {
            _held.Clear();
            var ship = _ship != null ? _ship : ShipRampGeometry.FindShip();
            if (ship == null) return;
            _ship = ship;
            var lights = new List<Light>(128);
            CollectCabinLights(ship, lights);
            for (int i = 0; i < lights.Count; i++)
            {
                var l = lights[i];
                if (l == null || !l.enabled || !l.gameObject.activeInHierarchy) continue;
                _held.Add(new LightRec { l = l, baseI = l.intensity, written = l.intensity });
            }
        }

        void BeginFadeOut()
        {
            CaptureLights();
            if (_held.Count == 0) { _lightPhase = LightPhase.Off; _fade = 0f; return; }
            _fade = 1f;
            _lightPhase = LightPhase.FadingOut;
        }

        void BeginFadeIn()
        {
            if (_lightPhase == LightPhase.Off)
            {
                for (int i = 0; i < _held.Count; i++)
                {
                    var rec = _held[i];
                    if (rec.l == null) continue;
                    // Someone else (ConsolePower) changed the intensity while we held the light off: adopt it as the target.
                    if (!Mathf.Approximately(rec.l.intensity, rec.written)) rec.baseI = rec.l.intensity;
                    rec.l.intensity = 0f;
                    rec.written = 0f;
                    rec.skip = false;
                    rec.l.enabled = true;
                    _held[i] = rec;
                }
                _fade = 0f;
                Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[Xenoarch] Pocket Interior: cabin lights fading in ({0} lights, {1:0.0} s).", _held.Count, LightFadeInSeconds);
            }
            _lightPhase = LightPhase.FadingIn;
        }

        void AdvanceFade(float dt)
        {
            if (_lightPhase == LightPhase.FadingIn)
            {
                _fade = Mathf.Min(1f, _fade + dt / Mathf.Max(0.05f, LightFadeInSeconds));
                if (_fade >= 1f) { FinishOn(); return; }
                WriteFade();
            }
            else if (_lightPhase == LightPhase.FadingOut)
            {
                _fade = Mathf.Max(0f, _fade - dt / Mathf.Max(0.05f, LightFadeOutSeconds));
                if (_fade <= 0f) { LightsOffNow(); return; }
                WriteFade();
            }
        }

        void WriteFade()
        {
            float k = Mathf.SmoothStep(0f, 1f, _fade);
            for (int i = 0; i < _held.Count; i++)
            {
                var rec = _held[i];
                if (rec.l == null || rec.skip) continue;
                // Intensity changed by another system since our last write: it owns this light now, stop touching it.
                if (!Mathf.Approximately(rec.l.intensity, rec.written)) { rec.skip = true; _held[i] = rec; continue; }
                float v = rec.baseI * k;
                rec.l.intensity = v;
                rec.written = v;
                _held[i] = rec;
            }
        }

        /// <summary>Fade-in finished (or immediate restore): lights on at their own intensity, nothing held any more.</summary>
        void FinishOn()
        {
            for (int i = 0; i < _held.Count; i++)
            {
                var rec = _held[i];
                if (rec.l == null) continue;
                if (!rec.l.enabled) rec.l.enabled = true;
                if (!rec.skip && Mathf.Approximately(rec.l.intensity, rec.written)) rec.l.intensity = rec.baseI;
            }
            bool logged = _lightPhase != LightPhase.On;
            int n = _held.Count;
            _held.Clear();
            _lightPhase = LightPhase.On;
            _fade = 1f;
            if (logged) Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[Xenoarch] Pocket Interior: cabin lights on ({0} lights).", n);
        }

        void LightsOnNow()
        {
            if (_lightPhase == LightPhase.On) return;
            FinishOn();
        }

        /// <summary>Lights off now (they are disabled and given back their own intensity). Renderers are hidden by the caller afterwards.</summary>
        void LightsOffNow()
        {
            if (_lightPhase == LightPhase.On) CaptureLights();
            for (int i = 0; i < _held.Count; i++)
            {
                var rec = _held[i];
                if (rec.l == null) continue;
                if (rec.l.enabled) rec.l.enabled = false;
                if (!rec.skip && Mathf.Approximately(rec.l.intensity, rec.written)) rec.l.intensity = rec.baseI;
                rec.written = rec.l.intensity;
                _held[i] = rec;
            }
            _lightPhase = LightPhase.Off;
            _fade = 0f;
        }

        // ---------------------------------------------------------------- interior-only light layer

        void EnsureLayers(float now)
        {
            _nextLayerCheck = now + 1f;
            if (_layerShip != null && _ship != null && _layerShip != _ship) ReleaseLayers();
            var ship = GetShip(now);
            if (ship == null) return;
            // Player and first-person tool renderers are created independently of the ship hierarchy.
            // Cabin lights use only the interior bit, so include those renderers as they appear.
            var player = PlayerRigLocator.Find();
            if (player != null && player.Root != null)
            {
                player.Root.GetComponentsInChildren(true, _scanR);
                foreach (var r in _scanR)
                {
                    if (r == null || (r.renderingLayerMask & InteriorLightLayerBit) != 0) continue;
                    _layerR.Add(new RendLayer { r = r, orig = r.renderingLayerMask });
                    r.renderingLayerMask |= InteriorLightLayerBit;
                }
                _scanR.Clear();
            }
            int hc = ship.hierarchyCount;
            if (ship == _layerShip && hc == _layerHier) return;
            _layerShip = ship;
            _layerHier = hc;
            BindLayers(ship);
        }

        void BindLayers(Transform ship)
        {
            uint bit = InteriorLightLayerBit;
            var player = PlayerRigLocator.Find();
            Transform playerRoot = player != null ? player.Root : null;
            int nr = 0, nl = 0;
            for (int c = 0; c < ship.childCount; c++)
            {
                var child = ship.GetChild(c);
                bool body = child.name == BodyRoot;

                child.GetComponentsInChildren(true, _scanR);
                for (int i = 0; i < _scanR.Count; i++)
                {
                    var r = _scanR[i];
                    if (r == null || (r.renderingLayerMask & bit) != 0) continue;
                    if (playerRoot != null && r.transform.IsChildOf(playerRoot)) continue;
                    if (body && !IsBodyInteriorRenderer(r.transform, child)) continue;   // outer hull stays Default only
                    _layerR.Add(new RendLayer { r = r, orig = r.renderingLayerMask });
                    r.renderingLayerMask |= bit;
                    nr++;
                }
                _scanR.Clear();

                child.GetComponentsInChildren(true, _scanL);
                for (int i = 0; i < _scanL.Count; i++)
                {
                    var l = _scanL[i];
                    if (l == null) continue;
                    if (playerRoot != null && l.transform.IsChildOf(playerRoot)) continue;
                    if (body && IsExteriorBodyLight(l.transform, child)) continue;        // hull flood lights stay on Default
                    var ld = l.GetUniversalAdditionalLightData();
                    if (ld == null || ld.renderingLayers == bit) continue;
                    _layerL.Add(new LightLayer { l = l, orig = ld.renderingLayers });
                    ld.renderingLayers = bit;
                    l.renderingLayerMask = (int)bit;
                    nl++;
                }
                _scanL.Clear();
            }
            if (nr > 0 || nl > 0)
                Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[Xenoarch] Pocket Interior: interior light layer 0x{0:X} bound: +{1} cabin renderers, {2} cabin lights moved off Default (totals {3} / {4}).", bit, nr, nl, _layerR.Count, _layerL.Count);
        }

        static bool IsBodyInteriorRenderer(Transform t, Transform bodyRoot)
        {
            bool keyword = false;
            for (var p = t; p != null && p != bodyRoot; p = p.parent)
            {
                string n = p.name;
                if (ContainsAny(n, BodyInteriorExclude)) return false;
                if (!keyword && ContainsAny(n, BodyInteriorKeywords)) keyword = true;
            }
            return keyword;
        }

        static bool ContainsAny(string name, string[] keys)
        {
            for (int i = 0; i < keys.Length; i++) if (name.IndexOf(keys[i], System.StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>Put back every rendering-layer mask this component changed (only the ones that still exist).</summary>
        void ReleaseLayers()
        {
            int n = 0;
            for (int i = 0; i < _layerR.Count; i++) { var e = _layerR[i]; if (e.r != null) { e.r.renderingLayerMask = e.orig; n++; } }
            for (int i = 0; i < _layerL.Count; i++)
            {
                var e = _layerL[i];
                if (e.l == null) continue;
                var ld = e.l.GetUniversalAdditionalLightData();
                if (ld != null) ld.renderingLayers = e.orig;
                e.l.renderingLayerMask = (int)e.orig;
                n++;
            }
            bool had = _layerR.Count > 0 || _layerL.Count > 0;
            _layerR.Clear(); _layerL.Clear();
            _layerShip = null; _layerHier = -1;
            if (had) Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[Xenoarch] Pocket Interior: interior light layer released ({0} objects restored).", n);
        }
    }
}
