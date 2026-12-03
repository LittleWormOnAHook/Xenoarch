using System.Collections.Generic;
using DMI.Xenoarch.SpaceFlight;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Foundation Phase 1B - Pocket Interior v1. Stops the ship cabin (the ship's <c>_Interior</c> and <c>_Props</c> subtrees:
    /// on Mark_1 about 970 renderers and 40 lights) from rendering and lighting while nobody can see it: on foot via the
    /// airlock teleport (<see cref="TonysMoonVisit"/>), or off the deck of the landed ship (<see cref="TonysMoonLandedFrame"/>)
    /// with the camera beyond <see cref="SightlineMeters"/> of the ship. It uses <c>Renderer.forceRenderingOff</c> and
    /// <c>Light.enabled</c> only, so colliders, interactables, audio and scripts keep working, and it restores exactly the
    /// renderers / lights it changed. Runtime only (no prefab or scene edits). The per-frame check reads a few statics and one
    /// squared distance and allocates nothing; work happens only on a state change. Not tied to a specific body: any
    /// landed-frame / airlock context feeds the same rule.
    /// </summary>
    [DefaultExecutionOrder(900)]
    public sealed class ShipPocketInterior : MonoBehaviour
    {
        /// <summary>Camera distance (m) from the landed ship's contact point beyond which the cabin is culled while off the deck.</summary>
        public static float SightlineMeters = 40f;
        /// <summary>The cabin comes back once the camera is this much (m) inside the sightline (avoids toggling at the edge).</summary>
        public static float HysteresisMeters = 6f;
        /// <summary>Master switch (false = never cull; restores immediately).</summary>
        public static bool Enabled = true;
        /// <summary>Keep the cabin visible regardless of state (e.g. a future cutscene or debug view).</summary>
        public static bool ForceVisible;
        /// <summary>Direct children of the ship root that hold the cabin.</summary>
        public static readonly string[] CabinRoots = { "_Interior", "_Props" };

        public static ShipPocketInterior Instance { get; private set; }
        public static bool IsCulled => Instance != null && Instance._culled;

        readonly List<Renderer> _scanR = new List<Renderer>(1024);
        readonly List<Light> _scanL = new List<Light>(64);
        readonly List<Renderer> _offR = new List<Renderer>(1024);
        readonly List<Light> _offL = new List<Light>(64);
        bool _culled;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Instance = null; Enabled = true; ForceVisible = false; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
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
            Restore("disabled");
            if (Instance == this) Instance = null;
        }

        void OnUnloaded(Scene s) { if (_culled) Restore("scene unloaded"); }

        void LateUpdate()
        {
            bool want = Enabled && !ForceVisible && WantCulled();
            if (want == _culled) return;
            if (want) Cull(); else Restore("visible");
        }

        bool WantCulled()
        {
            if (TonysMoonVisit.IsActive) return true;                    // out via the airlock: the return trip is a teleport
            if (!TonysMoonLandedFrame.IsAttached || !TonysMoonLandedFrame.PlayerOffShip) return false;
            var cam = Camera.main;
            if (cam == null) return false;
            float limit = _culled ? Mathf.Max(0f, SightlineMeters - HysteresisMeters) : SightlineMeters;
            return (cam.transform.position - TonysMoonLandedFrame.ShipContactWorld).sqrMagnitude > limit * limit;
        }

        void Cull()
        {
            var ship = ShipRampGeometry.FindShip();
            if (ship == null) return;                                    // no ship in the loaded scenes: nothing to cull
            _offR.Clear(); _offL.Clear();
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
                child.GetComponentsInChildren(true, _scanL);
                for (int i = 0; i < _scanL.Count; i++)
                {
                    var l = _scanL[i];
                    if (l == null || !l.enabled) continue;
                    l.enabled = false;
                    _offL.Add(l);
                }
            }
            _scanR.Clear(); _scanL.Clear();
            _culled = true;
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[Xenoarch] Pocket Interior: cabin culled ({0} renderers, {1} lights).", _offR.Count, _offL.Count);
        }

        void Restore(string why)
        {
            if (!_culled) return;
            for (int i = 0; i < _offR.Count; i++) if (_offR[i] != null) _offR[i].forceRenderingOff = false;
            for (int i = 0; i < _offL.Count; i++) if (_offL[i] != null) _offL[i].enabled = true;
            int r = _offR.Count, l = _offL.Count;
            _offR.Clear(); _offL.Clear();
            _culled = false;
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "[Xenoarch] Pocket Interior: cabin restored ({0} renderers, {1} lights; {2}).", r, l, why);
        }
    }
}