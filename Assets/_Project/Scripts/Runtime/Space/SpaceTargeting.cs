using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>One thing the pilot can lock: an in-system anchor (body, station, asteroid) or a distant star system.</summary>
    public sealed class SpaceTarget
    {
        public enum Type { Body, Station, LandableAsteroid, AsteroidField, System }
        public Type type;
        public string id, name;
        public SpaceAnchor anchor;                 // in-system targets
        public SpaceDockPoints dock;               // stations / landable asteroids
        public CelestialBodyDefinition body;       // bodies
        public StarSystemDefinition system;        // star points
        public Vector3 direction;                  // star points: fixed sky direction
        public bool systemUnlocked;
        /// <summary>Last measured angle (deg) from the aim direction and distance (m, 0 for star points).</summary>
        public float angle; public double distance;
        public bool IsLocal => type == Type.Station || type == Type.LandableAsteroid || type == Type.AsteroidField;
    }

    /// <summary>
    /// F4: star points + aim soft-lock + interim popup (prompt line) + T tag.
    ///  - Star points: every known system other than the current one, drawn as one particle system on the space layer at
    ///    the sky distance (direction from galactic positions), coloured by stellar class; locked (no nav data) = dim grey.
    ///  - Aim: the candidate with the smallest angle to the ship's nose (cockpit) or the chase camera's view (3P) within
    ///    lockConeDeg, held for lockDwellSeconds, locks; the lock holds inside lockBreakConeDeg.
    ///  - Tag (T): toggle. With no lock/tag, T tags the target under the reticle (bodies/systems = PlotCourse,
    ///    stations/asteroids = local sublight tag). T on the current lock, T-tag, or course clears all three
    ///    (HUD lock, local tag, and course) so sublight alignment releases. A short window blocks instant re-dwell.
    ///  - The popup is text on the existing prompt line until the HUD mockup is approved (F7 visuals).
    /// </summary>
    [DefaultExecutionOrder(210)]
    public sealed class SpaceTargeting : MonoBehaviour
    {
        public SpaceTarget Hovered { get; private set; }
        public SpaceTarget Locked { get; private set; }
        /// <summary>0..1 dwell progress toward locking <see cref="Hovered"/>.</summary>
        public float LockProgress { get; private set; }
        /// <summary>Tagged station / asteroid (sublight target). Bodies and systems use ExplorationService.PlottedBody.</summary>
        public SpaceTarget TaggedLocal { get; private set; }
        /// <summary>Drops the station / asteroid tag. Body and system courses live on ExplorationService.PlottedBody.</summary>
        public void ClearLocalTag() { TaggedLocal = null; }
        public int StarPointCount { get; private set; }
        public IReadOnlyList<SpaceTarget> Candidates => _cands;

        readonly List<SpaceTarget> _cands = new List<SpaceTarget>();
        // B3: targets are kept by (type, id) and reused across rebuilds, so a lock / dwell in progress survives them.
        readonly Dictionary<(SpaceTarget.Type, string), SpaceTarget> _byKey = new Dictionary<(SpaceTarget.Type, string), SpaceTarget>();
        readonly HashSet<SpaceTarget> _live = new HashSet<SpaceTarget>();
        readonly List<(SpaceTarget.Type, string)> _drop = new List<(SpaceTarget.Type, string)>();
        int _signature;
        SpaceSystemBuilder _builtFor; string _builtSystem; float _rebuildAt;

        /// <summary>Bumps whenever Hovered / Locked / TaggedLocal change (lets the prompt line skip rebuilding text).</summary>
        public int StateStamp { get; private set; }
        SpaceTarget _seenHovered, _seenLocked, _seenTagged;
        void StampState()
        {
            if (_seenHovered == Hovered && _seenLocked == Locked && _seenTagged == TaggedLocal) return;
            _seenHovered = Hovered; _seenLocked = Locked; _seenTagged = TaggedLocal;
            StateStamp = (StateStamp + 1) & 0xFFFFF;
        }
        SpaceTarget _dwellTarget; float _dwell;
        float _tagUnlockUntil;   // after a manual T-clear, ignore dwell-lock so the HUD lock cannot snap back
        ParticleSystem _stars; ParticleSystem.Particle[] _starBuf = new ParticleSystem.Particle[0];
        Material _starMat;

        static SpaceFlightSettings S => SpaceFlightSettings.Active;
        static ExplorationService X => XenoarchRuntime.Session?.Exploration;

        public void ResetState() { Hovered = Locked = null; _dwellTarget = null; _dwell = 0f; LockProgress = 0f; TaggedLocal = null; _pendingLockId = null; }

        string _pendingLockId;

        /// <summary>Put the lock brackets on a local body (used after arriving at a destination).</summary>
        public void ForceLockBody(string bodyId)
        {
            if (string.IsNullOrEmpty(bodyId)) return;
            _pendingLockId = bodyId;
            TryApplyPendingLock();
        }

        void TryApplyPendingLock()
        {
            if (string.IsNullOrEmpty(_pendingLockId)) return;
            foreach (var c in _live)
            {
                if (c == null) continue;
                bool match = c.id == _pendingLockId
                    || (c.body != null && c.body.Id == _pendingLockId)
                    || (c.anchor != null && c.anchor.id == _pendingLockId);
                if (!match) continue;
                Locked = c;
                Hovered = c;
                LockProgress = 0f;
                _dwellTarget = null;
                _dwell = 0f;
                _pendingLockId = null;
                StampState();
                return;
            }
        }

        void LateUpdate()
        {
            var d = SpaceFlightDirector.Instance; var s = S;
            var b = d != null ? d.Builder : null;
            if (b == null || d.Origin == null || s == null) { _cands.Clear(); _byKey.Clear(); _live.Clear(); _builtFor = null; Hovered = Locked = null; LockProgress = 0f; StampState(); return; }
            var x = X;
            if (b != _builtFor || (x != null && x.Ship.currentSystemId != _builtSystem)) Rebuild(b, x, s, true);
            else if (Time.unscaledTime >= _rebuildAt) Rebuild(b, x, s, false);   // periodic: only rebuilds when the content signature changed

            var p = d.Pilot;
            var rig = d.CameraRig;
            var cam = rig != null ? rig.SpaceCamera : null;
            DrawStars(cam, s);

            bool flying = p != null && p.Controlling;
            if (!flying) { Hovered = null; LockProgress = 0f; _dwellTarget = null; StampState(); return; }

            // Aim: nose in the cockpit (and the shuttle cockpit eye). In the 3P chase view use the lead reticle (nose + mouse
            // lead), not the chase camera's forward: the chase camera is pitched ~11 deg down to frame the hull, which put
            // every target ahead of the nose outside the 3 deg lock cone, so nothing could be locked in 3P.
            var aim = d.ShipRotation * Vector3.forward;
            if (rig != null && rig.ThirdPerson && !rig.ChaseFirstPerson && p != null) aim = p.LeadAimDirection;
            var t = s.targeting;
            double maxDist = t.maxLockDistanceAU * (double)s.scale.metersPerAU;
            var plotted = x != null ? x.PlottedBody : null;
            SpaceTarget best = null; float bestScore = float.MaxValue;
            foreach (var c in _cands)
            {
                if (!Measure(c, d, aim)) { c.angle = 999f; continue; }
                if (c.type != SpaceTarget.Type.System && c.distance > maxDist) { c.angle = 999f; continue; }
                bool tagged = c == TaggedLocal || (plotted != null && c.body == plotted);
                float score = c.angle - (tagged ? t.taggedBiasDeg : 0f) - (c.type != SpaceTarget.Type.System ? t.inSystemBiasDeg : 0f);
                if (c.angle <= t.lockConeDeg && score < bestScore) { bestScore = score; best = c; }
            }
            Hovered = best;

            if (Time.unscaledTime < _tagUnlockUntil)
            {
                Locked = null;
                _dwellTarget = null;
                _dwell = 0f;
                LockProgress = 0f;
            }
            else
            {
                if (Locked != null && (!_live.Contains(Locked) || Locked.angle > t.lockBreakConeDeg)) Locked = null;
                if (best != null && best != Locked && (Locked == null || Locked.angle > t.lockConeDeg))
                {
                    if (best == _dwellTarget) _dwell += Time.deltaTime; else { _dwellTarget = best; _dwell = 0f; }
                    LockProgress = t.lockDwellSeconds > 0f ? Mathf.Clamp01(_dwell / t.lockDwellSeconds) : 1f;
                    if (LockProgress >= 1f) { Locked = best; _dwellTarget = null; _dwell = 0f; LockProgress = 0f; }
                }
                else { _dwellTarget = null; _dwell = 0f; LockProgress = 0f; }
            }

            var kb = Keyboard.current;
            if (kb != null && s.keys.tagTarget != Key.None && kb[s.keys.tagTarget].wasPressedThisFrame && !p.AutopilotActive) ToggleTag(Locked ?? Hovered);
            StampState();
        }

        /// <summary>
        /// Render distance (m) from <paramref name="originWorld"/> to the lock / hover / tag the aim ray is pointing at (within 25 deg),
        /// else <paramref name="fallback"/>. Anchors are drawn at their impostor position, so the HUD needs the aim point at that depth
        /// to land on the lock brackets (see SpaceShipPilot.TryGetReticleScreen).
        /// </summary>
        public float AimDepthMeters(Vector3 originWorld, Vector3 aimDir, float fallback)
        {
            float bestAngle = 25f, depth = fallback;
            void Consider(SpaceTarget c)
            {
                if (c == null || c.type == SpaceTarget.Type.System || c.anchor == null) return;
                var off = c.anchor.transform.position - originWorld;
                float m = off.magnitude;
                if (m < 1f) return;
                float ang = Vector3.Angle(aimDir, off);
                if (ang < bestAngle) { bestAngle = ang; depth = m; }
            }
            Consider(Locked); Consider(Hovered); Consider(TaggedTarget());
            return depth;
        }

        bool Measure(SpaceTarget c, SpaceFlightDirector d, Vector3 aim)
        {
            Vector3 dir;
            if (c.type == SpaceTarget.Type.System) { dir = c.direction; c.distance = 0; }
            else
            {
                if (c.anchor == null) return false;
                var off = c.anchor.position - d.Origin.Focus;
                c.distance = off.Magnitude;
                if (c.distance < System.Math.Max(1.0, c.anchor.radius * 1.1)) return false;   // we're at / inside it
                dir = off.Normalized.ToVector3();
            }
            c.angle = Vector3.Angle(aim, dir);
            return true;
        }

        /// <summary>Cheap fingerprint of what the candidate list is built from; the periodic check rebuilds only on change.</summary>
        int Signature(SpaceSystemBuilder b, ExplorationService x, SpaceFlightSettings s)
        {
            unchecked
            {
                int h = b.GetEntityId().GetHashCode();
                h = h * 31 + b.Bodies.Count; h = h * 31 + b.Stations.Count; h = h * 31 + b.LandableDocks.Count; h = h * 31 + b.AsteroidFields.Count;
                h = h * 31 + (s.targeting.showStarPoints ? 1 : 0);
                var galaxy = x != null ? x.Galaxy : null; var here = x != null ? x.CurrentSystem : null;
                h = h * 31 + (here != null && here.Id != null ? here.Id.GetHashCode() : 0);
                if (galaxy != null && here != null && s.targeting.showStarPoints)
                    foreach (var sys in galaxy.AllSystems)
                    {
                        if (sys == null || sys == here || !x.IsSystemKnown(sys)) continue;
                        h = h * 31 + (sys.Id != null ? sys.Id.GetHashCode() : 0);
                        h = h * 3 + (x.IsNavSystemUnlocked(sys.Id) ? 1 : 0);
                    }
                return h;
            }
        }

        SpaceTarget Upsert(SpaceTarget.Type type, string id)
        {
            var key = (type, id ?? "");
            if (!_byKey.TryGetValue(key, out var t)) { t = new SpaceTarget { type = type, id = id }; _byKey[key] = t; }
            if (_live.Add(t)) _cands.Add(t);
            return t;
        }

        void Rebuild(SpaceSystemBuilder b, ExplorationService x, SpaceFlightSettings s, bool force)
        {
            _rebuildAt = Time.unscaledTime + 2f;
            int sig = Signature(b, x, s);
            if (!force && sig == _signature && b == _builtFor) return;
            _signature = sig;
            _builtFor = b; _builtSystem = x != null ? x.Ship.currentSystemId : null;
            _cands.Clear(); _live.Clear();
            var galaxy = x != null ? x.Galaxy : null;
            foreach (var kv in b.Bodies)
            {
                if (kv.Value == null) continue;
                var def = galaxy != null ? galaxy.FindBody(kv.Key) : null;
                if (def != null && def.kind == CelestialKind.Star) continue;
                var t = Upsert(SpaceTarget.Type.Body, kv.Key);
                t.name = def != null ? def.displayName : kv.Value.displayName; t.anchor = kv.Value; t.body = def;
            }
            foreach (var dk in b.Stations) if (dk != null) { var t = Upsert(SpaceTarget.Type.Station, dk.stationId); t.name = dk.displayName; t.anchor = dk.Anchor; t.dock = dk; }
            foreach (var dk in b.LandableDocks) if (dk != null) { var t = Upsert(SpaceTarget.Type.LandableAsteroid, dk.stationId); t.name = dk.displayName; t.anchor = dk.Anchor; t.dock = dk; }
            foreach (var a in b.AsteroidFields) if (a != null) { var t = Upsert(SpaceTarget.Type.AsteroidField, a.id); t.name = a.displayName; t.anchor = a; }

            var here = x != null ? x.CurrentSystem : null;
            if (galaxy != null && here != null && s.targeting.showStarPoints)
                foreach (var sys in galaxy.AllSystems)
                {
                    if (sys == null || sys == here || !x.IsSystemKnown(sys)) continue;
                    var dir = sys.galacticPosition - here.galacticPosition;
                    if (dir.sqrMagnitude < 1e-6f) continue;
                    var t = Upsert(SpaceTarget.Type.System, sys.Id);
                    t.name = sys.displayName; t.system = sys; t.direction = dir.normalized; t.systemUnlocked = x.IsNavSystemUnlocked(sys.Id);
                }

            // Forget targets that are gone (same objects otherwise, so Locked / TaggedLocal / dwell carry over untouched).
            if (_byKey.Count != _live.Count)
            {
                _drop.Clear();
                foreach (var kv in _byKey) if (!_live.Contains(kv.Value)) _drop.Add(kv.Key);
                foreach (var k in _drop) _byKey.Remove(k);
            }
            if (Locked != null && !_live.Contains(Locked)) Locked = null;
            TryApplyPendingLock();
            if (TaggedLocal != null && !_live.Contains(TaggedLocal)) TaggedLocal = null;
            if (Hovered != null && !_live.Contains(Hovered)) Hovered = null;
            if (_dwellTarget != null && !_live.Contains(_dwellTarget)) { _dwellTarget = null; _dwell = 0f; LockProgress = 0f; }
        }

        // ---------------------------------------------------------------- star points

        void DrawStars(Camera cam, SpaceFlightSettings s)
        {
            int n = 0;
            foreach (var c in _cands) if (c.type == SpaceTarget.Type.System) n++;
            StarPointCount = n;
            if (cam == null || n == 0 || !s.targeting.showStarPoints) { if (_stars != null) _stars.gameObject.SetActive(false); return; }
            EnsureStars(s);
            if (_stars == null) return;
            if (!_stars.gameObject.activeSelf) _stars.gameObject.SetActive(true);
            if (_starBuf.Length < n) _starBuf = new ParticleSystem.Particle[n];
            float r = cam.farClipPlane * 0.95f;
            var cp = cam.transform.position;
            var t = s.targeting;
            var x = X; var plotted = x != null ? x.PlottedBody : null;
            var plottedSys = plotted != null && x.Galaxy != null ? x.Galaxy.SystemOf(plotted.Id) : null;
            int i = 0;
            foreach (var c in _cands)
            {
                if (c.type != SpaceTarget.Type.System) continue;
                // Distant systems are brighter pinpoints than the Milky Way backdrop, placed by galactic direction.
                float bright = Mathf.Max(2.8f, t.starPointBrightness * 1.85f);
                var col = SpaceSystemBuilder.StarColor(c.system.stellarClass) * bright;
                if (!c.systemUnlocked) col = Color.Lerp(col, new Color(0.55f, 0.55f, 0.6f), 0.8f) * t.lockedStarDim;
                int hid = c.id != null ? c.id.GetHashCode() : i;
                float tw = 0.88f + 0.12f * Mathf.Sin(Time.time * (1.6f + (hid & 7) * 0.17f) + (hid & 31));
                col *= tw;
                col.a = 1f;
                float deg = t.starPointSizeDeg * 1.35f * (c == Locked ? 1.6f : c.system == plottedSys ? 1.4f : 1f);
                ref var pt = ref _starBuf[i++];
                pt.position = cp + c.direction * r;
                pt.startSize = StarPointSize(r, deg);
                pt.startColor = col;
                pt.startLifetime = pt.remainingLifetime = 1000f;
                pt.rotation = 0f; pt.velocity = Vector3.zero;
            }
            _stars.SetParticles(_starBuf, n);
        }

        /// <summary>World size of a billboard at distance <paramref name="r"/> that spans <paramref name="deg"/> degrees.</summary>
        public static float StarPointSize(float r, float deg) => 2f * r * Mathf.Tan(Mathf.Clamp(deg, 0.001f, 30f) * 0.5f * Mathf.Deg2Rad);

        void EnsureStars(SpaceFlightSettings s)
        {
            if (_stars != null && _stars.transform.parent == _builtFor.transform) return;
            var go = new GameObject("[Star Points]");
            go.layer = _builtFor.gameObject.layer;
            go.transform.SetParent(_builtFor.transform, false);   // lives in the space scene, dies with it
            _stars = go.AddComponent<ParticleSystem>();
            _stars.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = _stars.main; main.loop = false; main.playOnAwake = false; main.maxParticles = 512; main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = 1000f; main.startSpeed = 0f;
            var em = _stars.emission; em.enabled = false;
            var sh = _stars.shape; sh.enabled = false;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.maxParticleSize = 1f; r.minParticleSize = 0f;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
            if (_starMat == null)
            {
                var src = s.thrusters.material != null ? s.thrusters.material : SpaceThrusterFx.FallbackMaterial();
                if (src != null) { _starMat = new Material(src) { name = "Space Star Points (runtime)", hideFlags = HideFlags.DontSave }; _starMat.SetColor("_BaseColor", Color.white); }
            }
            if (_starMat != null) r.sharedMaterial = _starMat;
            _stars.Play();
            _stars.Pause();   // particles are written each frame, never simulated
        }

        // ---------------------------------------------------------------- tag

        public void ToggleTag(SpaceTarget c)
        {
            var x = X;
            // T on the current HUD lock / T-tag / plotted course (or T with a live lock and nothing under the reticle) clears all of them.
            if (c == null)
            {
                if (HasActiveLockOrTag()) { ClearLockAndTag("T with no reticle target"); return; }
                Toast.Show("Nothing locked to tag.", 2f);
                Debug.Log("[Space] T: nothing under the reticle to tag.");
                return;
            }
            if (IsCurrentLockOrTag(c)) { ClearLockAndTag($"T on {c.name}"); return; }
            if (c.IsLocal)
            {
                TaggedLocal = c;
                Toast.Show($"Tagged {c.name} (sublight target).", 3f);
                Debug.Log($"[Space] T: tagged local {c.name}.");
                return;
            }
            if (x == null) return;
            var body = c.type == SpaceTarget.Type.System ? ProceduralGalaxy.ArrivalBody(c.system) : c.body;
            if (body == null) { Toast.Show($"{c.name}: no destination data.", 3f); return; }
            if (x.PlotCourse(body, out var reason)) { TaggedLocal = null; Toast.Show($"Destination tagged: {DestName(c, body)}.", 3f); Debug.Log($"[Space] T: tagged destination {DestName(c, body)}."); }
            else Toast.Show($"Can't tag {c.name}: {reason}.", 3.5f);
        }

        bool HasActiveLockOrTag()
        {
            if (TaggedLocal != null || Locked != null) return true;
            var x = X;
            return x != null && x.PlottedBody != null;
        }

        bool IsCurrentLockOrTag(SpaceTarget c)
        {
            if (c == null) return false;
            if (c == Locked || c == TaggedLocal || IsTagged(c)) return true;
            var pb = X != null ? X.PlottedBody : null;
            if (pb == null) return false;
            if (c.body != null && c.body.Id == pb.Id) return true;
            if (c.type == SpaceTarget.Type.System && c.system != null && X.Galaxy != null)
                return X.Galaxy.SystemOf(pb.Id) == c.system;
            return false;
        }

        void ClearLockAndTag(string why)
        {
            var x = X;
            string name = TaggedLocal != null ? TaggedLocal.name
                : (Locked != null ? Locked.name
                : (x != null && x.PlottedBody != null ? x.PlottedBody.displayName : "target"));
            bool hadCourse = x != null && x.PlottedBody != null;
            TaggedLocal = null;
            Locked = null;
            _dwellTarget = null;
            _dwell = 0f;
            LockProgress = 0f;
            _pendingLockId = null;
            var s = S;
            float dwell = s != null ? s.targeting.lockDwellSeconds : 0.6f;
            _tagUnlockUntil = Time.unscaledTime + Mathf.Max(0.75f, dwell + 0.25f);
            if (hadCourse) x.ClearCourse();
            Toast.Show($"Lock cleared: {name}.", 2.5f);
            Debug.Log($"[Space] T: cleared {name} ({why}).");
        }

        static string DestName(SpaceTarget c, CelestialBodyDefinition body) => c.type == SpaceTarget.Type.System ? $"{c.name} ({body.displayName})" : body.displayName;

        /// <summary>Position / radius of the tagged local target (stations, asteroids) for the sublight gold route.</summary>
        public bool TryGetTaggedLocal(out SpaceVector3d p, out float radius, out string name)
        {
            p = SpaceVector3d.Zero; radius = 0f; name = null;
            if (TaggedLocal == null || TaggedLocal.anchor == null) return false;
            p = TaggedLocal.anchor.position; radius = TaggedLocal.anchor.radius; name = TaggedLocal.name; return true;
        }

        // ---------------------------------------------------------------- interim popup (prompt line text)

        public static string FormatDistance(double m, SpaceFlightSettings s)
        {
            if (m < 1000.0) return $"{m:0} m";
            if (m < 0.01 * s.scale.metersPerAU) return $"{m / 1000.0:0.#} km";
            return $"{m / s.scale.metersPerAU:0.00} AU";
        }

        /// <summary>F4 visuals: set by <see cref="SpaceTargetHud"/> while it draws the popup / brackets / tag marker, so the
        /// prompt line drops the interim lock text (the Land / Dock prompt stays on the line).</summary>
        public static bool HudActive;

        /// <summary>Prompt-line fragment: lock progress, the locked target's popup facts and the tag hint; else the tag.</summary>
        public string PromptFragment()
        {
            var s = S; var x = X;
            if (s == null || HudActive) return null;
            string key = s.keys.tagTarget == Key.None ? null : s.keys.tagTarget.ToString();
            if (Locked != null) return Popup(Locked, s, x, key);
            if (Hovered != null && LockProgress > 0f) return $"LOCKING {Hovered.name} {LockProgress * 100f:0}%";
            var tag = TagSummary(s, x);
            return tag != null ? $"TAG {tag}" : null;
        }

        string TagSummary(SpaceFlightSettings s, ExplorationService x)
        {
            if (TaggedLocal != null) return $"{TaggedLocal.name} {FormatDistance(TaggedLocal.distance, s)}";
            var pb = x != null ? x.PlottedBody : null;
            if (pb == null) return null;
            var c = _cands.Find(k => k.body == pb);
            if (c != null) return $"{pb.displayName} {FormatDistance(c.distance, s)}";
            var sys = x.Galaxy != null ? x.Galaxy.SystemOf(pb.Id) : null;
            return sys != null && x.IsInterstellar(pb) ? $"{sys.displayName} {x.DistanceLy(pb):0.0} ly" : pb.displayName;
        }

        string Popup(SpaceTarget c, SpaceFlightSettings s, ExplorationService x, string key)
        {
            var parts = new List<string> { $"[LOCK] {c.name}" };
            bool tagged = false;
            switch (c.type)
            {
                case SpaceTarget.Type.System:
                {
                    var arr = ProceduralGalaxy.ArrivalBody(c.system);
                    float ly = x != null ? Vector3.Distance(x.CurrentSystem != null ? x.CurrentSystem.galacticPosition : Vector3.zero, c.system.galacticPosition) : 0f;
                    parts.Add($"{c.system.stellarClass} system");
                    parts.Add($"{ly:0.0} ly");
                    if (!c.systemUnlocked) parts.Add("LOCKED: no nav data");
                    else if (x != null && arr != null)
                    {
                        tagged = x.PlottedBody == arr;
                        if (x.CanTravel(arr, out var why)) parts.Add($"fuel {x.FuelCost(arr):0.#}"); else parts.Add(why);
                    }
                    break;
                }
                case SpaceTarget.Type.Body:
                {
                    parts.Add(c.body != null ? c.body.kind.ToString().ToLowerInvariant() : "body");
                    parts.Add(FormatDistance(c.distance, s));
                    if (x != null && c.body != null)
                    {
                        tagged = x.PlottedBody == c.body;
                        if (x.CanTravel(c.body, out var why)) parts.Add($"fuel {x.FuelCost(c.body):0.#}"); else parts.Add(why);
                        parts.Add(c.body.HasLanding ? "landable" : "orbit only");
                    }
                    break;
                }
                case SpaceTarget.Type.Station:
                case SpaceTarget.Type.LandableAsteroid:
                {
                    parts.Add(c.type == SpaceTarget.Type.Station ? "station" : "landable asteroid");
                    parts.Add(FormatDistance(c.distance, s));
                    if (c.dock != null)
                    {
                        var dockable = new List<string>();
                        if (c.dock.CanLand) dockable.Add($"{c.dock.landingPads.Count} pad{(c.dock.landingPads.Count == 1 ? "" : "s")}");
                        if (c.dock.CanDock) dockable.Add($"{c.dock.ports.Count} port{(c.dock.ports.Count == 1 ? "" : "s")}");
                        if (dockable.Count > 0) parts.Add(string.Join(" + ", dockable));
                        var svc = new List<string>();
                        if (c.dock.hasVendors) svc.Add("vendors"); if (c.dock.hasFuel) svc.Add("fuel"); if (c.dock.hasAgxa) svc.Add("AGXA");
                        if (svc.Count > 0) parts.Add(string.Join(", ", svc));
                    }
                    tagged = TaggedLocal == c;
                    break;
                }
                case SpaceTarget.Type.AsteroidField:
                    parts.Add("asteroid field"); parts.Add(FormatDistance(c.distance, s)); tagged = TaggedLocal == c; break;
            }
            if (key != null) parts.Add(tagged ? $"{key}: untag" : $"{key}: tag");
            return string.Join(" · ", parts);
        }

        // ---------------------------------------------------------------- F4 visuals helpers (SpaceTargetHud)

        public enum Reach { None, InRange, Sublight, Locked, OutOfReach }

        /// <summary>The tagged destination as a candidate: the tagged station / asteroid, else the plotted body (or its
        /// system's star point when the plotted body is in another system).</summary>
        public SpaceTarget TaggedTarget()
        {
            if (TaggedLocal != null) return TaggedLocal;
            var x = X; var pb = x != null ? x.PlottedBody : null;
            if (pb == null) return null;
            foreach (var c in _cands) if (c.type == SpaceTarget.Type.Body && c.body == pb) return c;
            var sys = x.Galaxy != null ? x.Galaxy.SystemOf(pb.Id) : null;
            if (sys != null) foreach (var c in _cands) if (c.type == SpaceTarget.Type.System && c.system == sys) return c;
            return null;
        }

        public bool IsTagged(SpaceTarget c)
        {
            if (c == null) return false;
            if (c == TaggedLocal) return true;
            var x = X; var pb = x != null ? x.PlottedBody : null;
            if (pb == null) return false;
            if (c.type == SpaceTarget.Type.Body) return c.body == pb;
            if (c.type == SpaceTarget.Type.System) return x.Galaxy != null && x.Galaxy.SystemOf(pb.Id) == c.system;
            return false;
        }

        /// <summary>Reach chip (the F6 route colours): InRange = FTL / dock now, Sublight = gold route, Locked = no nav
        /// data, OutOfReach = blocked (reason).</summary>
        public Reach ReachOf(SpaceTarget c, out string reason)
        {
            reason = null;
            var x = X; var d = SpaceFlightDirector.Instance;
            if (c == null) return Reach.None;
            switch (c.type)
            {
                case SpaceTarget.Type.System:
                {
                    if (!c.systemUnlocked) { reason = "no nav data"; return Reach.Locked; }
                    var arr = ProceduralGalaxy.ArrivalBody(c.system);
                    if (x == null || arr == null) { reason = "no destination data"; return Reach.OutOfReach; }
                    return x.CanTravel(arr, out reason) ? Reach.InRange : Reach.OutOfReach;
                }
                case SpaceTarget.Type.Body:
                    if (x != null && c.body != null && x.CanTravel(c.body, out reason)) return Reach.InRange;
                    return Reach.Sublight;   // same system: the gold route is always open
                default:
                {
                    var dk = d != null ? d.Docking : null;
                    if (dk != null && dk.Candidate.kind != SpaceDocking.TargetKind.None && c.dock != null && dk.Candidate.dock == c.dock) return Reach.InRange;
                    return Reach.Sublight;
                }
            }
        }

        /// <summary>True when the Land / Dock prompt (G) currently points at this target.</summary>
        public bool CanLandOrDockNow(SpaceTarget c)
        {
            var d = SpaceFlightDirector.Instance; var dk = d != null ? d.Docking : null;
            if (dk == null || c == null) return false;
            if (c.body != null && TonysMoonLanding.IsBody(c.body)) return false;
            var k = dk.Candidate;
            if (k.kind == SpaceDocking.TargetKind.None) return false;
            return (c.dock != null && k.dock == c.dock) || (c.body != null && k.body == c.body) || (c.anchor != null && k.anchor == c.anchor);
        }

        /// <summary>Sublight ETA (s) to an in-system target: the live one while cruising there, else the gold-route estimate
        /// (bodies: FTL jump time x the sublight multiplier; stations / asteroids: distance at cruise speed). -1 = n/a.</summary>
        public float EtaSeconds(SpaceTarget c)
        {
            var s = S; var d = SpaceFlightDirector.Instance;
            if (c == null || s == null || d == null || c.type == SpaceTarget.Type.System || c.distance <= 1.0) return -1f;
            var p = d.Pilot;
            if (p != null && p.SublightEngaged && p.SublightTargetName == c.name && p.SublightEta >= 0f) return p.SublightEta;
            double cruise = System.Math.Max(s.sublight.cruiseAUPerMinute * s.scale.metersPerAU / 60.0, s.ion.maxSpeed * 2.0);
            if (c.type == SpaceTarget.Type.Body)
            {
                float au = (float)(c.distance / System.Math.Max(1.0, s.scale.metersPerAU));
                var ftl = DMI.Xenoarch.Ship.ShipFtlSequence.Active;
                float jump = ftl != null ? ftl.JumpSecondsFor(au) : Mathf.Lerp(5f, 15f, Mathf.Clamp01(au / 30f));
                double v = System.Math.Max(SpaceFlightMath.SublightCruiseSpeed(c.distance, jump, d.SublightMultiplier), s.ion.maxSpeed * 2.0);
                return (float)(c.distance / System.Math.Max(1.0, v));
            }
            return (float)(c.distance / System.Math.Max(1.0, cruise));
        }

        public static string FormatEta(float sec)
        {
            if (sec < 0f) return "-";
            if (sec < 90f) return $"{sec:0} s";
            if (sec < 5400f) return $"{sec / 60f:0} min";
            return $"{sec / 3600f:0.#} h";
        }
    }
}
