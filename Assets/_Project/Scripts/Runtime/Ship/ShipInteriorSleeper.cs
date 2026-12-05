using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.SpaceFlight;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Runtime-only sleep for the unoccupied Mark_1_StandMode interior while the player is in the shuttle
    /// or on foot from the shuttle. The prefab, FBX and Ship_Starter are never edited. Everything is
    /// restored before the player is placed back aboard (dock, recall, Return to Ship, load).
    /// Does not sleep when the mothership itself is landed and the player is on the ramp or deck.
    /// Prefab static counts (Mark_1_StandMode.prefab): 987 MeshRenderers, 59 Lights, 10 ParticleSystems,
    /// 576 colliders (520 box, 48 mesh, 8 sphere), 106 MonoBehaviours, 9 AudioSources, 1677 GameObjects.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(250)]   // after ShipSeatedFlightMode (-400), so 1P helm trim cannot un-hide the cabin
    public sealed class ShipInteriorSleeper : MonoBehaviour
    {
        struct RendRec { public Renderer r; public bool forceOff; public ShadowCastingMode shadows; public bool enabled; }
        struct LightRec { public Light l; public bool enabled; }
        struct BehRec { public Behaviour b; public bool enabled; }
        struct PartRec { public ParticleSystem ps; public bool playing; }
        struct ColRec { public Collider c; public bool enabled; }

        readonly List<RendRec> _rends = new List<RendRec>(1024);
        readonly List<LightRec> _lights = new List<LightRec>(64);
        readonly List<BehRec> _probes = new List<BehRec>(8);
        readonly List<PartRec> _particles = new List<PartRec>(16);
        readonly List<BehRec> _audio = new List<BehRec>(16);
        readonly List<BehRec> _scripts = new List<BehRec>(128);
        readonly List<ColRec> _cols = new List<ColRec>(640);

        Transform _ship;
        bool _sleeping, _deep;   // deep = colliders + non-essential scripts as well as visuals
        static ShipInteriorSleeper _inst;
        static bool _forceAwake;  // set around a return-to-ship so a same-frame Tick cannot re-sleep

        public static bool Sleeping => _inst != null && _inst._sleeping;

        public static ShipInteriorSleeper Ensure()
        {
            if (_inst != null) return _inst;
            var go = new GameObject("[Ship Interior Sleeper]");
            Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.DontSave;
            _inst = go.AddComponent<ShipInteriorSleeper>();
            return _inst;
        }

        /// <summary>Call before the player is placed back aboard so the cabin is fully on when the fade comes up.</summary>
        public static void Wake(string why = null)
        {
            _forceAwake = true;
            var s = Ensure();
            s.Restore(why ?? "wake");
        }

        public static void ClearForceAwake() { _forceAwake = false; }

        void OnDisable() { Restore("sleeper disabled"); }

        void LateUpdate() { Tick(); }

        public static void Tick()
        {
            var s = Ensure();
            if (_forceAwake) { s.Restore(null); return; }
            bool want = ShouldSleep(out bool deep);
            if (!want) { s.Restore(null); return; }
            s.Sleep(deep);
        }

        static bool ShouldSleep(out bool deep)
        {
            deep = false;
            if (TonysMoonLanding.IsTouchedDown) return false;                                    // mothership landed: ramp / deck
            if (TonysMoonLandedFrame.IsActive && !TonysMoonLandedFrame.IsShuttleMode) return false;
            bool flown = ShuttleFlight.IsFlownCraft;
            bool onFootFromShuttle = TonysMoonLandedFrame.IsShuttleMode;
            if (!flown && !onFootFromShuttle) return false;
            // The posed moon sits ~800 m above Mark_1. If the player is already at the ship (bay / deck / cabin), stay awake.
            var player = PlayerRigLocator.Find();
            var ship = CachedShip();
            if (player != null && player.Root != null && ship != null
                && Vector3.Distance(player.Root.position, ship.position) < 200f)
                return false;
            // Seated at the (hidden) helm: visuals only, keep seat / floor / player physics.
            // On foot on the posed moon: also sleep colliders and non-essential cabin scripts.
            deep = onFootFromShuttle && (player is FirstPersonController p && !p.Seated);
            return true;
        }

        static Transform s_ship;
        static float s_nextShipLookup;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _inst = null; _forceAwake = false; s_ship = null; s_nextShipLookup = 0f; }

        /// <summary>Mark_1 lookup, cached until destroyed. Ticked every frame while the shuttle is out, so a miss
        /// (e.g. a scene without Mark_1) is retried at most once a second; the fallback walks every Transform.</summary>
        static Transform CachedShip()
        {
            if (s_ship != null) return s_ship;
            float now = Time.unscaledTime;
            if (now < s_nextShipLookup) return null;
            s_nextShipLookup = now + 1f;
            var t = TonysMoonLandedFrame.FindShip();
            if (t == null)
            {
                var gos = Object.FindObjectsByType<Transform>(FindObjectsInactive.Include);
                for (int i = 0; i < gos.Length; i++)
                {
                    var g = gos[i];
                    if (g != null && g.name == "Mark_1_StandMode") { t = g; break; }
                }
            }
            s_ship = t;
            return t;
        }

        Transform FindShip() => CachedShip();

        void Sleep(bool deep)
        {
            var ship = FindShip();
            if (ship == null) { Restore("no ship"); return; }
            if (_sleeping && _ship == ship && _deep == deep) return;
            if (_sleeping) Restore("rebind");
            _ship = ship;
            _deep = deep;
            var player = PlayerRigLocator.Find();
            Transform playerRoot = player != null ? player.Root : null;
            var seat = CockpitSeat.Occupied;

            var rends = ship.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rends.Length; i++)
            {
                var r = rends[i];
                if (r == null || KeepTransform(r.transform, playerRoot, seat)) continue;
                _rends.Add(new RendRec { r = r, forceOff = r.forceRenderingOff, shadows = r.shadowCastingMode, enabled = r.enabled });
                r.forceRenderingOff = true;
                r.shadowCastingMode = ShadowCastingMode.Off;
            }
            var lights = ship.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
            {
                var l = lights[i];
                if (l == null || KeepTransform(l.transform, playerRoot, seat)) continue;
                _lights.Add(new LightRec { l = l, enabled = l.enabled });
                l.enabled = false;
            }
            var probes = ship.GetComponentsInChildren<ReflectionProbe>(true);
            for (int i = 0; i < probes.Length; i++)
            {
                var b = probes[i];
                if (b == null || KeepTransform(b.transform, playerRoot, seat)) continue;
                _probes.Add(new BehRec { b = b, enabled = b.enabled });
                b.enabled = false;
            }
            var groups = ship.GetComponentsInChildren<LightProbeGroup>(true);
            for (int i = 0; i < groups.Length; i++)
            {
                var b = groups[i];
                if (b == null || KeepTransform(b.transform, playerRoot, seat)) continue;
                _probes.Add(new BehRec { b = b, enabled = b.enabled });
                b.enabled = false;
            }
            var parts = ship.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < parts.Length; i++)
            {
                var ps = parts[i];
                if (ps == null || KeepTransform(ps.transform, playerRoot, seat)) continue;
                _particles.Add(new PartRec { ps = ps, playing = ps.isPlaying || ps.emission.enabled });
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
            var aud = ship.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < aud.Length; i++)
            {
                var a = aud[i];
                if (a == null || KeepTransform(a.transform, playerRoot, seat)) continue;
                _audio.Add(new BehRec { b = a, enabled = a.enabled });
                a.enabled = false;
            }

            if (deep)
            {
                var cols = ship.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < cols.Length; i++)
                {
                    var c = cols[i];
                    if (c == null || KeepTransform(c.transform, playerRoot, seat)) continue;
                    _cols.Add(new ColRec { c = c, enabled = c.enabled });
                    c.enabled = false;
                }
                var behs = ship.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < behs.Length; i++)
                {
                    var b = behs[i];
                    if (b == null || !b.enabled) continue;
                    if (KeepBehaviour(b, playerRoot, seat)) continue;
                    _scripts.Add(new BehRec { b = b, enabled = true });
                    b.enabled = false;
                }
            }

            _sleeping = true;
            Debug.Log($"[Sleeper] Mark_1 slept ({(deep ? "visuals+physics" : "visuals")}) under {ship.name}: " +
                      $"{_rends.Count} renderers, {_lights.Count} lights, {_probes.Count} probes, {_particles.Count} particles, " +
                      $"{_audio.Count} audio, {_cols.Count} colliders, {_scripts.Count} scripts.");
        }

        void Restore(string why)
        {
            if (!_sleeping && _rends.Count == 0 && _lights.Count == 0) return;
            int n = _rends.Count + _lights.Count + _cols.Count;
            for (int i = 0; i < _rends.Count; i++)
            {
                var rec = _rends[i];
                if (rec.r == null) continue;
                rec.r.forceRenderingOff = rec.forceOff;
                rec.r.shadowCastingMode = rec.shadows;
                rec.r.enabled = rec.enabled;
            }
            for (int i = 0; i < _lights.Count; i++)
                if (_lights[i].l != null) _lights[i].l.enabled = _lights[i].enabled;
            for (int i = 0; i < _probes.Count; i++)
                if (_probes[i].b != null) _probes[i].b.enabled = _probes[i].enabled;
            for (int i = 0; i < _particles.Count; i++)
            {
                var rec = _particles[i];
                if (rec.ps != null && rec.playing) rec.ps.Play(true);
            }
            for (int i = 0; i < _audio.Count; i++)
                if (_audio[i].b != null) _audio[i].b.enabled = _audio[i].enabled;
            for (int i = 0; i < _cols.Count; i++)
                if (_cols[i].c != null) _cols[i].c.enabled = _cols[i].enabled;
            for (int i = 0; i < _scripts.Count; i++)
                if (_scripts[i].b != null) _scripts[i].b.enabled = _scripts[i].enabled;
            _rends.Clear(); _lights.Clear(); _probes.Clear(); _particles.Clear();
            _audio.Clear(); _cols.Clear(); _scripts.Clear();
            _sleeping = false; _ship = null; _deep = false;
            if (!string.IsNullOrEmpty(why))
                Debug.Log($"[Sleeper] Mark_1 woke ({why}), restored {n} recorded items.");
        }

        static bool KeepTransform(Transform t, Transform playerRoot, CockpitSeat seat)
        {
            if (t == null) return true;
            // Only the player rig and the occupied helm seat — not their Mark_1 ancestors.
            if (playerRoot != null && (t == playerRoot || t.IsChildOf(playerRoot))) return true;
            if (seat != null && (t == seat.transform || t.IsChildOf(seat.transform))) return true;
            return false;
        }

        static bool KeepBehaviour(MonoBehaviour b, Transform playerRoot, CockpitSeat seat)
        {
            if (b == null) return true;
            if (b is ShipInteriorSleeper) return true;
            // Name check so we don't hard-depend on ShipSeatedFlightMode if that file is mid-edit.
            if (b.GetType().Name == "ShipSeatedFlightMode") return true;
            if (b is CockpitSeat || b is PlayerSpawnPoint) return true;
            if (KeepTransform(b.transform, playerRoot, seat)) return true;
            return false;
        }
    }
}
