using System;
using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// t770/t771: holds the FTL / sublight arrival effect until the destination body has actually loaded, for Tony's
    /// Moon and any future planet or moon. A body that streams a close-up (Planet Forge / SGT landscape) registers a
    /// <see cref="CloseUpProvider"/>; it is "ready" once its close-up exists and its built-geometry count has stayed
    /// within 3% for <see cref="SpaceFlightSettings.ArrivalHoldSettings.readySettleSeconds"/> (the initial LOD is on screen). A body
    /// without a close-up is ready as soon as the destination system is built. Every wait has a hard cap, so an arrival
    /// can never hang.
    /// </summary>
    [DefaultExecutionOrder(300)]
    public sealed class SpaceArrivalGate : MonoBehaviour
    {
        /// <summary>Close-up streaming for one kind of body. Register from the body's director (see TonysMoonApproach).</summary>
        public sealed class CloseUpProvider
        {
            /// <summary>True when this provider streams a close-up for the body id.</summary>
            public Func<string, bool> handles;
            /// <summary>True when the body's close-up should be up at the ship's current position (inside its swap shell).</summary>
            public Func<string, bool> expected;
            /// <summary>How much of the close-up is built (e.g. SGT landscape visuals); 0 while it isn't.</summary>
            public Func<string, int> loaded;
            /// <summary>Start streaming now and keep it for this many seconds even outside the swap shell. Return false when
            /// the ship is too far for a true-scale close-up to be visible (the far impostor stays).</summary>
            public Func<string, float, bool> prewarm;
        }

        static readonly List<CloseUpProvider> s_providers = new List<CloseUpProvider>();
        static SpaceArrivalGate s_instance;

        /// <summary>FTL: the destination system is being built behind the tunnel (space layer hidden).</summary>
        public static bool FtlPreloadActive { get; private set; }
        /// <summary>The space camera draws nothing but the sky (FTL preload behind the tunnel).</summary>
        public static bool HideSpaceLayer { get; private set; }
        /// <summary>Sublight drop: keep the star tracers streaming until the destination is ready (capped).</summary>
        public static bool TracerHoldActive => s_instance != null && s_instance._tracerHoldUntil > Time.unscaledTime;

        string _waitId;
        float _waitStart;
        int _windowCount = -1;
        float _stableFor;
        bool _ready;
        float _tracerHoldMin, _tracerHoldUntil;
        string _tracerId;
        string _prewarmedId;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_providers.Clear();
            s_instance = null;
            FtlPreloadActive = false;
            HideSpaceLayer = false;
        }

        static SpaceFlightSettings.ArrivalHoldSettings Cfg
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                if (s.arrivalHold == null) s.arrivalHold = new SpaceFlightSettings.ArrivalHoldSettings();
                return s.arrivalHold;
            }
        }

        static SpaceArrivalGate Ensure()
        {
            if (s_instance != null) return s_instance;
            var go = new GameObject("[Space Arrival Gate]");
            go.hideFlags = HideFlags.DontSave;
            DontDestroyOnLoad(go);
            s_instance = go.AddComponent<SpaceArrivalGate>();
            return s_instance;
        }

        public static void Register(CloseUpProvider p)
        {
            if (p != null && !s_providers.Contains(p)) s_providers.Add(p);
        }

        static CloseUpProvider ProviderFor(string bodyId)
        {
            if (string.IsNullOrEmpty(bodyId)) return null;
            for (int i = 0; i < s_providers.Count; i++)
            {
                var p = s_providers[i];
                if (p != null && p.handles != null && p.handles(bodyId)) return p;
            }
            return null;
        }

        /// <summary>Start streaming the destination's close-up now (no-op for bodies without one).</summary>
        public static bool Prewarm(string bodyId, float seconds)
        {
            var p = ProviderFor(bodyId);
            if (p == null || p.prewarm == null) return false;
            bool ok = p.prewarm(bodyId, Mathf.Max(0.5f, seconds));
            var g = Ensure();
            if (ok && g._waitId != bodyId) g.BeginWait(bodyId);
            if (ok && g._prewarmedId != bodyId)
            {
                g._prewarmedId = bodyId;
                Debug.Log($"[Xenoarch] Arrival: pre-warming the {bodyId} close-up.");
            }
            return ok;
        }

        // ------------------------------------------------------------------ FTL

        /// <summary>FTL midpoint (after CommitTravel): build the destination system behind the tunnel.</summary>
        public static void BeginFtlPreload(string bodyId)
        {
            if (!Cfg.enabled) return;
            var g = Ensure();
            FtlPreloadActive = true;
            HideSpaceLayer = true;
            g.BeginWait(bodyId);
        }

        /// <summary>FTL drop-out starts: the space view is revealed under the flash.</summary>
        public static void RevealFtlPreload() { HideSpaceLayer = false; }

        /// <summary>FTL finished or aborted.</summary>
        public static void EndFtlPreload()
        {
            FtlPreloadActive = false;
            HideSpaceLayer = false;
            if (s_instance != null) s_instance._waitId = null;
        }

        /// <summary>Seconds the FTL drop-out should still be held (0 = release now). Call once per frame while holding.</summary>
        public static bool FtlHoldDone(string bodyId, float heldSeconds)
        {
            var c = Cfg;
            if (!c.enabled) return true;
            if (heldSeconds < c.ftlMinExtraHoldSeconds) return false;
            if (heldSeconds >= c.ftlMaxWaitSeconds)
            {
                var docking = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Docking : null;
                if (docking != null && docking.landingDiagnostics)
                    docking.TraceLandingEvent("arrival hold timed out for " + bodyId + " after " + heldSeconds.ToString("0.00") + "s");
                Debug.LogWarning($"[Xenoarch] Arrival: {bodyId} not fully loaded after {heldSeconds:0.0} s; releasing the FTL drop-out (cap).");
                return true;
            }
            return IsDestinationReady(bodyId);
        }

        // ------------------------------------------------------------------ sublight

        /// <summary>Sublight drop at a body: hold the star tracers (min..max) only if its close-up isn't ready yet.</summary>
        public static void OnSublightDrop(string bodyId)
        {
            var c = Cfg;
            if (!c.enabled || ProviderFor(bodyId) == null) return;
            var g = Ensure();
            Prewarm(bodyId, c.sublightHoldMaxSeconds + 2f);
            if (g._waitId != bodyId) g.BeginWait(bodyId);
            if (g._ready) return; // pre-warmed during the ETA countdown and already settled: zero extra hold
            g._tracerId = bodyId;
            g._tracerHoldMin = Time.unscaledTime + c.sublightHoldMinSeconds;
            g._tracerHoldUntil = Time.unscaledTime + c.sublightHoldMaxSeconds;
            Debug.Log($"[Xenoarch] Arrival: holding the sublight drop-out for the {bodyId} close-up (max {c.sublightHoldMaxSeconds:0.0} s).");
        }

        // ------------------------------------------------------------------ readiness

        /// <summary>True when the body (and its close-up, if it streams one) is built and has settled.</summary>
        public static bool IsDestinationReady(string bodyId)
        {
            var g = Ensure();
            if (g._waitId != bodyId) g.BeginWait(bodyId);
            // Do not return a cached ready result after its surface was destroyed this frame.
            if (ProviderFor(bodyId) != null) return g.Evaluate(immediate: true);
            return g._ready;
        }

        void BeginWait(string bodyId)
        {
            _waitId = bodyId;
            _waitStart = Time.unscaledTime;
            _windowCount = -1;
            _stableFor = 0f;
            _ready = false;
        }

        void LateUpdate()
        {
            // Keep tracking a little while after "ready" so a later drop at the same body sees a live answer; then forget.
            if (_waitId != null)
            {
                if (Time.unscaledTime - _waitStart > 60f && _tracerId == null && !FtlPreloadActive) _waitId = null;
                else if (!_ready || ProviderFor(_waitId) != null) Evaluate(immediate: false);
            }
            if (_tracerId != null)
            {
                float now = Time.unscaledTime;
                bool done = now >= _tracerHoldUntil || (now >= _tracerHoldMin && IsDestinationReady(_tracerId));
                if (done)
                {
                    if (now >= _tracerHoldUntil && !_ready) Debug.LogWarning($"[Xenoarch] Arrival: {_tracerId} close-up still loading after the {Cfg.sublightHoldMaxSeconds:0.0} s sublight hold (cap).");
                    _tracerHoldUntil = 0f;
                    _tracerId = null;
                }
            }
        }

        bool Evaluate(bool immediate)
        {
            float waited = Time.unscaledTime - _waitStart;
            var d = SpaceFlightDirector.Instance;
            // Nothing to wait for: no space view (not aboard / disabled) or the body isn't part of the built system.
            if (d == null || !d.SpaceViewShown || d.Builder == null)
                return _ready = ProviderFor(_waitId) == null && waited > 0.5f;
            if (!d.Builder.Bodies.TryGetValue(_waitId, out var anchor) || anchor == null)
                return _ready = ProviderFor(_waitId) == null && waited > 0.5f;

            int count;
            var p = ProviderFor(_waitId);
            if (p != null && p.expected != null && p.expected(_waitId))
                count = p.loaded != null ? p.loaded(_waitId) : 1;
            else
            {
                count = CountMeshes(anchor.gameObject);
                if (count == 0) count = 1; // a body drawn without renderers (e.g. star) is as loaded as it gets
            }

            if (count <= 0) { _windowCount = 0; _stableFor = 0f; return _ready = false; }
            // LOD keeps refining for a while; "settled" = the count moved less than 3% over the settle window.
            int tol = Mathf.Max(2, Mathf.CeilToInt(_windowCount * 0.03f));
            if (_windowCount > 0 && Mathf.Abs(count - _windowCount) <= tol) _stableFor += immediate ? 0f : Time.unscaledDeltaTime;
            else { _windowCount = count; _stableFor = 0f; }
            bool was = _ready;
            _ready = was || _stableFor >= Cfg.readySettleSeconds;   // sticky until the close-up goes away
            if (_ready && !was) Debug.Log($"[Xenoarch] Arrival: {_waitId} ready after {waited:0.00} s ({count} chunks).");
            return _ready;
        }

        static readonly List<MeshRenderer> s_mr = new List<MeshRenderer>(64);

        /// <summary>Visible mesh renderers with geometry under a body anchor (far impostor spheres / LODs).</summary>
        static int CountMeshes(GameObject root)
        {
            int n = 0;
            root.GetComponentsInChildren(false, s_mr);
            for (int i = 0; i < s_mr.Count; i++)
            {
                var r = s_mr[i];
                if (!r.enabled) continue;
                var mf = r.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null && mf.sharedMesh.vertexCount > 0) n++;
            }
            s_mr.Clear();
            return n;
        }

        void OnDestroy() { if (s_instance == this) s_instance = null; }
    }
}
