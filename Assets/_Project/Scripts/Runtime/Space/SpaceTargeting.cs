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
    ///  - Tag (T): bodies and systems = ExplorationService.PlotCourse (same state as the Nav terminal / helm), stations
    ///    and asteroids = a local sublight target. T on the tagged target clears the tag.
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
        public int StarPointCount { get; private set; }
        public IReadOnlyList<SpaceTarget> Candidates => _cands;

        readonly List<SpaceTarget> _cands = new List<SpaceTarget>();
        SpaceSystemBuilder _builtFor; string _builtSystem; float _rebuildAt;
        SpaceTarget _dwellTarget; float _dwell;
        ParticleSystem _stars; ParticleSystem.Particle[] _starBuf = new ParticleSystem.Particle[0];
        Material _starMat;

        static SpaceFlightSettings S => SpaceFlightSettings.Active;
        static ExplorationService X => XenoarchRuntime.Session?.Exploration;

        public void ResetState() { Hovered = Locked = null; _dwellTarget = null; _dwell = 0f; LockProgress = 0f; TaggedLocal = null; }

        void LateUpdate()
        {
            var d = SpaceFlightDirector.Instance; var s = S;
            var b = d != null ? d.Builder : null;
            if (b == null || d.Origin == null || s == null) { _cands.Clear(); _builtFor = null; Hovered = Locked = null; LockProgress = 0f; return; }
            var x = X;
            if (b != _builtFor || (x != null && x.Ship.currentSystemId != _builtSystem) || Time.unscaledTime >= _rebuildAt) Rebuild(b, x, s);

            var p = d.Pilot;
            var rig = d.CameraRig;
            var cam = rig != null ? rig.SpaceCamera : null;
            DrawStars(cam, s);

            bool flying = p != null && p.Controlling;
            if (!flying) { Hovered = null; LockProgress = 0f; _dwellTarget = null; return; }

            // Aim: nose in the cockpit, view direction in the chase camera.
            var aim = rig != null && rig.ThirdPerson && cam != null ? cam.transform.forward : d.ShipRotation * Vector3.forward;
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

            if (Locked != null && (!_cands.Contains(Locked) || Locked.angle > t.lockBreakConeDeg)) Locked = null;
            if (best != null && best != Locked && (Locked == null || Locked.angle > t.lockConeDeg))
            {
                if (best == _dwellTarget) _dwell += Time.deltaTime; else { _dwellTarget = best; _dwell = 0f; }
                LockProgress = t.lockDwellSeconds > 0f ? Mathf.Clamp01(_dwell / t.lockDwellSeconds) : 1f;
                if (LockProgress >= 1f) { Locked = best; _dwellTarget = null; _dwell = 0f; LockProgress = 0f; }
            }
            else { _dwellTarget = null; _dwell = 0f; LockProgress = 0f; }

            var kb = Keyboard.current;
            if (kb != null && s.keys.tagTarget != Key.None && kb[s.keys.tagTarget].wasPressedThisFrame && !p.AutopilotActive) ToggleTag(Locked ?? Hovered);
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

        void Rebuild(SpaceSystemBuilder b, ExplorationService x, SpaceFlightSettings s)
        {
            _builtFor = b; _builtSystem = x != null ? x.Ship.currentSystemId : null; _rebuildAt = Time.unscaledTime + 2f;
            var keepLocked = Locked != null ? Locked.id : null; var keepTag = TaggedLocal != null ? TaggedLocal.id : null;
            _cands.Clear();
            var galaxy = x != null ? x.Galaxy : null;
            foreach (var kv in b.Bodies)
            {
                if (kv.Value == null) continue;
                var def = galaxy != null ? galaxy.FindBody(kv.Key) : null;
                if (def != null && def.kind == CelestialKind.Star) continue;
                _cands.Add(new SpaceTarget { type = SpaceTarget.Type.Body, id = kv.Key, name = def != null ? def.displayName : kv.Value.displayName, anchor = kv.Value, body = def });
            }
            foreach (var dk in b.Stations) if (dk != null) _cands.Add(new SpaceTarget { type = SpaceTarget.Type.Station, id = dk.stationId, name = dk.displayName, anchor = dk.GetComponent<SpaceAnchor>(), dock = dk });
            foreach (var dk in b.LandableDocks) if (dk != null) _cands.Add(new SpaceTarget { type = SpaceTarget.Type.LandableAsteroid, id = dk.stationId, name = dk.displayName, anchor = dk.GetComponent<SpaceAnchor>(), dock = dk });
            foreach (var a in b.AsteroidFields) if (a != null) _cands.Add(new SpaceTarget { type = SpaceTarget.Type.AsteroidField, id = a.id, name = a.displayName, anchor = a });

            var here = x != null ? x.CurrentSystem : null;
            if (galaxy != null && here != null && s.targeting.showStarPoints)
                foreach (var sys in galaxy.AllSystems)
                {
                    if (sys == null || sys == here || !x.IsSystemKnown(sys)) continue;
                    var dir = sys.galacticPosition - here.galacticPosition;
                    if (dir.sqrMagnitude < 1e-6f) continue;
                    _cands.Add(new SpaceTarget { type = SpaceTarget.Type.System, id = sys.Id, name = sys.displayName, system = sys, direction = dir.normalized, systemUnlocked = x.IsNavSystemUnlocked(sys.Id) });
                }
            Locked = keepLocked != null ? _cands.Find(c => c.id == keepLocked) : null;
            TaggedLocal = keepTag != null ? _cands.Find(c => c.id == keepTag) : null;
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
                var col = SpaceSystemBuilder.StarColor(c.system.stellarClass) * t.starPointBrightness;
                if (!c.systemUnlocked) col = Color.Lerp(col, new Color(0.55f, 0.55f, 0.6f), 0.8f) * t.lockedStarDim;
                col.a = 1f;
                float deg = t.starPointSizeDeg * (c == Locked ? 1.6f : c.system == plottedSys ? 1.4f : 1f);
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
            if (c == null) { Toast.Show("Nothing locked to tag.", 2f); return; }
            if (c.IsLocal)
            {
                if (TaggedLocal == c) { TaggedLocal = null; Toast.Show($"Tag cleared: {c.name}.", 2.5f); return; }
                TaggedLocal = c; Toast.Show($"Tagged {c.name} (sublight target).", 3f); return;
            }
            if (x == null) return;
            var body = c.type == SpaceTarget.Type.System ? ProceduralGalaxy.ArrivalBody(c.system) : c.body;
            if (body == null) { Toast.Show($"{c.name}: no destination data.", 3f); return; }
            if (x.PlottedBody == body) { x.ClearCourse(); Toast.Show($"Course cleared: {c.name}.", 2.5f); return; }
            if (x.PlotCourse(body, out var reason)) { TaggedLocal = null; Toast.Show($"Destination tagged: {DestName(c, body)}.", 3f); }
            else Toast.Show($"Can't tag {c.name}: {reason}.", 3.5f);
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

        /// <summary>Prompt-line fragment: lock progress, the locked target's popup facts and the tag hint; else the tag.</summary>
        public string PromptFragment()
        {
            var s = S; var x = X;
            if (s == null) return null;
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
    }
}
