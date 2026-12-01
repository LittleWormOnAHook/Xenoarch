using System.Collections;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Ship;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.UI;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Tony's Moon hybrid landing: G auto-lands only when the ship is within autoLandMaxAltitudeM of the rendered
    /// surface (default 500 m AGL). Descent samples the Planet Forge / close-up height so the belly sits a few metres
    /// above the visual ground. The entry veil is not replayed. The airlock walks the player out onto a surface patch.
    /// Takeoff lifts off that same surface. Does not use the shuttle or a fixed pad.
    /// </summary>
    public sealed class TonysMoonLanding : MonoBehaviour
    {
        public static TonysMoonLanding Instance { get; private set; }
        public static bool IsTouchedDown { get; private set; }
        public static bool IsOnSurface => TonysMoonVisit.IsActive;
        public static bool IsDescending => Instance != null && Instance._busy;
        public static float LandingLatitude { get; private set; }
        public static float LandingLongitude { get; private set; }
        /// <summary>Rendered surface radius (metres) at the touchdown point, including Planet Forge displacement.</summary>
        public static float LandingSurfaceRadius { get; private set; }

        public static float AutoLandMaxAltitudeM
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float m = s != null && s.approachScale != null ? s.approachScale.autoLandMaxAltitudeM : 500f;
                return Mathf.Max(5f, m);
            }
        }

        public static float TouchdownClearanceM
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float m = s != null && s.approachScale != null ? s.approachScale.touchdownClearanceM : 3f;
                return Mathf.Clamp(m, 0.5f, 20f);
            }
        }

        public static float TakeoffHoverHeightM
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                float m = s != null && s.approachScale != null ? s.approachScale.takeoffHoverHeightM : 12f;
                return Mathf.Clamp(m, 4f, 80f);
            }
        }

        static float TakeoffSeconds
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                return s != null && s.approachScale != null ? Mathf.Clamp(s.approachScale.takeoffSeconds, 0.5f, 6f) : 1.8f;
            }
        }

        static float TouchdownSeconds
        {
            get
            {
                var s = SpaceFlightSettings.Active;
                return s != null && s.approachScale != null ? Mathf.Clamp(s.approachScale.touchdownSeconds, 1f, 6f) : 2.5f;
            }
        }

        /// <summary>Displaced close-up surface radius along a direction from the moon's centre, in metres.</summary>
        public static float SampledSurfaceRadius(Vector3 dirFromCentre)
        {
            if (dirFromCentre.sqrMagnitude < 1e-8f) dirFromCentre = Vector3.up;
            var sample = TonysMoonPlanetForgeHook.SampleSurfaceRadius;
            if (sample != null)
            {
                float r = sample(dirFromCentre.normalized);
                if (r > 100f) return r;
            }
            return TonysMoonApproach.CloseUpRadiusMeters;
        }

        /// <summary>Altitude of the ship above the rendered lunar surface, in metres (negative if below).</summary>
        public static bool TryAltitude(SpaceAnchor anchor, out float altitudeM)
        {
            altitudeM = float.PositiveInfinity;
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null || anchor == null) return false;
            var radial = d.Origin.Focus - anchor.position;
            if (radial.SqrMagnitude < 1.0) return false;
            float surface = SampledSurfaceRadius(radial.Normalized.ToVector3());
            altitudeM = (float)(radial.Magnitude - surface);
            return true;
        }

        public static bool IsWithinAutoLandRange(SpaceAnchor anchor) =>
            TryAltitude(anchor, out float alt) && alt <= AutoLandMaxAltitudeM;

        public static bool IsBody(CelestialBodyDefinition b) => TonysMoonIds.IsBody(b);
        public static bool IsBody(string bodyId) => TonysMoonIds.IsBody(bodyId);

        bool _busy;
        Canvas _fadeCanvas;
        Image _fade;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (Instance != null) return;
            var host = SpaceFlightDirector.Instance != null
                ? SpaceFlightDirector.Instance.gameObject
                : new GameObject("[Tony's Moon Landing]");
            if (host.GetComponent<TonysMoonLanding>() == null)
                host.AddComponent<TonysMoonLanding>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
        }

        public static bool BeginDescent(CelestialBodyDefinition body, SpaceAnchor anchor)
        {
            if (!IsBody(body) || anchor == null) return false;
            var self = Instance;
            if (self == null)
            {
                Boot();
                self = Instance;
            }
            if (self == null || self._busy || IsTouchedDown) return false;
            if (ShipLanding.Running) return false;
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null || d.Pilot == null) return false;
            var block = BodyGates.LandingBlock(XenoarchRuntime.Session, body);
            if (block != null) { Toast.Show(block, 5f); return false; }
            if (!TryAltitude(anchor, out float alt) || alt > AutoLandMaxAltitudeM)
            {
                Toast.Show($"Descend below {AutoLandMaxAltitudeM:0} m to land", 4f);
                return false;
            }
            self.StartCoroutine(self.Descent(body, anchor));
            return true;
        }

        public static bool BeginTakeoff()
        {
            var self = Instance;
            if (self == null || self._busy || !IsTouchedDown) return false;
            if (IsOnSurface)
            {
                Toast.Show("Return to the ship before takeoff.", 4f);
                return false;
            }
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Pilot == null || !d.Pilot.Controlling)
            {
                Toast.Show("Press R to take the helm, then G to take off.", 4f);
                return false;
            }
            self.StartCoroutine(self.Takeoff());
            return true;
        }

        public static bool TryExitAirlock()
        {
            if (!IsTouchedDown || !IsBody(XenoarchRuntime.Session?.Exploration?.CurrentBody)) return false;
            if (IsOnSurface) return false;
            return TonysMoonVisit.Enter();
        }

        IEnumerator Descent(CelestialBodyDefinition body, SpaceAnchor anchor)
        {
            _busy = true;
            var d = SpaceFlightDirector.Instance;
            var o = d.Origin;
            var p = d.Pilot;
            var from = o.Focus;
            var fromRot = o.FocusRotation;
            var centre = anchor.position;
            var radial = (from - centre);
            if (radial.SqrMagnitude < 1.0) radial = new SpaceVector3d(0, 1, 0);
            var dir = radial.Normalized;
            // Already inside the close-up shell when G is allowed; never replay the atmosphere/entry veil.
            TonysMoonApproach.Instance?.EnsureClose(playFx: false);
            // Let CloseUpFollower place the sphere and let SGT build high-LOD collider/visuals at this site
            // before we sample height. A stale / coarse collider would park the ship under the ridges.
            var prepare = TonysMoonPlanetForgeHook.PrepareSurfaceQuery;
            if (prepare != null) prepare();
            yield return null;
            yield return null;
            if (prepare != null) prepare();
            // Lat/lon from the current ship position, not a fixed pad.
            SurfaceCoord(dir.ToVector3(), out float lat, out float lon);
            LandingLatitude = lat;
            LandingLongitude = lon;
            float surfaceR = SampledSurfaceRadius(dir.ToVector3());
            LandingSurfaceRadius = surfaceR;
            TonysMoonWorld.Ensure();

            var up = dir.ToVector3();
            var fwd = Vector3.ProjectOnPlane(fromRot * Vector3.forward, up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(fromRot * Vector3.right, up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.Cross(up, Vector3.right);
            var landRot = Quaternion.LookRotation(fwd.normalized, up);
            if (d.Builder != null) d.Builder.EnsureShipModel(SpaceFlightSettings.Active);
            // Clamp the belly: raw prefab bounds can include exhaust/lights and park the ship hundreds of metres up.
            float belly = d.Builder != null ? Mathf.Clamp(d.Builder.ShipModelBottom, 0.5f, 12f) : TonysMoonIds.ShipHover;
            double touch = surfaceR + belly + TouchdownClearanceM;
            var touchPos = centre + dir * touch;

            p.BeginAutopilot();
            p.HaltMotion();
            d.SetMode(SpaceFlightMode.Docking);
            Toast.Show($"Landing on {TonysMoonIds.DisplayName}…", 3f);

            // Kill forward drift, auto-level pitch/roll in place, then descend straight down onto the surface.
            yield return Fly(o, p, d, from, fromRot, from, landRot, 0.45f);
            yield return Fly(o, p, d, o.Focus, landRot, touchPos, landRot, TouchdownSeconds);
            yield return TouchdownSettle(o, p, d, touchPos, landRot, up);

            d.CaptureOrbit(body);
            var x = XenoarchRuntime.Session?.Exploration;
            x?.SetLanded(true, false);
            if (x != null && body != null)
            {
                x.Body(body.Id).visited = true;
                XenoarchRuntime.Session?.Survey?.NoteLanded(body.Id);
            }
            IsTouchedDown = true;
            // Keep the 3P hull posed tangent to the surface (up = radial) even after leaving the seat,
            // so the landed ship isn't left world-upright at a stale chase pose.
            if (d.Builder != null && o != null)
            {
                d.Builder.EnsureShipModel(SpaceFlightSettings.Active);
                d.Builder.ShowShipModel(true);
                d.Builder.PoseShipModel(o.FocusWorld, landRot, Quaternion.identity);
            }
            p.EndAutopilot();
            p.ReleaseControls();
            d.SetMode(SpaceFlightMode.Docked);
            d.StoreShipPose();
            Toast.Show($"Touchdown on {TonysMoonIds.DisplayName}. Use the airlock to go outside, or press R then G to take off.", 6f);
            _busy = false;
        }

        IEnumerator Takeoff()
        {
            _busy = true;
            var d = SpaceFlightDirector.Instance;
            var o = d.Origin;
            var p = d.Pilot;
            TonysMoonVisit.EndIfActive();
            var from = o != null ? o.Focus : default;
            var fromRot = o != null ? o.FocusRotation : Quaternion.identity;
            SpaceVector3d hover = from;
            Quaternion look = fromRot;
            if (o != null && d.Builder != null && d.Builder.TryGetBodyPosition(TonysMoonIds.BodyId, out var centre, out float r))
            {
                var dir = SurfaceDir(LandingLatitude, LandingLongitude);
                float R = LandingSurfaceRadius > 1000f ? LandingSurfaceRadius : SampledSurfaceRadius(dir);
                // Straight up, 0° pitch, about two to three ship heights, then the player takes over.
                float lift = Mathf.Max(TakeoffHoverHeightM, (d.Builder.ShipModelBottom + TouchdownClearanceM) + 2f);
                hover = centre + SpaceVector3d.From(dir * (R + lift));
                var fwd = Vector3.ProjectOnPlane(fromRot * Vector3.forward, dir);
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(fromRot * Vector3.right, dir);
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.Cross(dir, Vector3.right);
                look = Quaternion.LookRotation(fwd.normalized, dir);
            }

            p.BeginAutopilot();
            p.HaltMotion();
            d.SetMode(SpaceFlightMode.Docking);
            yield return Fly(o, p, d, from, fromRot, hover, look, TakeoffSeconds);

            IsTouchedDown = false;
            LandingSurfaceRadius = 0f;
            var x = XenoarchRuntime.Session?.Exploration;
            x?.SetLanded(false, false);
            p.HaltMotion();
            p.EndAutopilot();
            d.SetMode(SpaceFlightMode.Flying);
            d.StoreShipPose();
            Toast.Show("You have the controls.", 3f);
            _busy = false;
        }

        IEnumerator TouchdownSettle(SpaceFloatingOrigin o, SpaceShipPilot p, SpaceFlightDirector d,
            SpaceVector3d pos, Quaternion rot, Vector3 up)
        {
            var fx = TonysMoonEntryFx.Instance;
            if (fx != null) StartCoroutine(fx.PlayTouchdownThud());
            if (o == null || p == null) yield break;
            const float dur = 0.22f;
            const float amp = 0.22f;
            float t = 0f;
            while (t < dur)
            {
                t += Time.deltaTime;
                float y = -Mathf.Sin(Mathf.Clamp01(t / dur) * Mathf.PI) * amp;
                o.Focus = pos + SpaceVector3d.From(up * y);
                o.FocusRotation = rot;
                p.SetExternalMotion(Vector3.zero, rot);
                if (d != null) d.StoreShipPose();
                yield return null;
            }
            o.Focus = pos;
            o.FocusRotation = rot;
            p.HaltMotion();
            if (d != null) d.StoreShipPose();
        }

        IEnumerator Fly(SpaceFloatingOrigin o, SpaceShipPilot p, SpaceFlightDirector d,
            SpaceVector3d a, Quaternion ra, SpaceVector3d b, Quaternion rb, float seconds)
        {
            seconds = Mathf.Max(0.2f, seconds);
            float t = 0f;
            var prev = a;
            while (t < 1f)
            {
                float dt = Time.deltaTime;
                t = Mathf.Min(1f, t + dt / seconds);
                float s = Mathf.SmoothStep(0f, 1f, t);
                var pos = SpaceVector3d.Lerp(a, b, s);
                var rot = Quaternion.Slerp(ra, rb, s);
                var vel = dt > 1e-5f ? ((pos - prev) / dt).ToVector3() : Vector3.zero;
                prev = pos;
                o.Focus = pos;
                o.FocusRotation = rot;
                p.SetExternalMotion(vel, rot);
                d.StoreShipPose();
                yield return null;
            }
        }

        static Vector3 SurfaceDir(float lat, float lon) => TonysMoonWorld.Dir(lat, lon);

        static void SurfaceCoord(Vector3 dir, out float lat, out float lon)
        {
            dir = dir.normalized;
            // Inverse of Quaternion.Euler(-lat, lon, 0) * Vector3.forward
            lat = Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) * Mathf.Rad2Deg;
            lon = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
        }

        IEnumerator Fade(float target)
        {
            EnsureFade();
            if (_fade == null) yield break;
            float start = _fade.color.a;
            float dur = 0.4f, t = 0f;
            _fade.raycastTarget = target > 0.5f;
            while (t < 1f)
            {
                t += Time.unscaledDeltaTime / dur;
                var c = _fade.color;
                c.a = Mathf.Lerp(start, target, Mathf.Clamp01(t));
                _fade.color = c;
                yield return null;
            }
            var end = _fade.color;
            end.a = target;
            _fade.color = end;
            _fade.raycastTarget = target > 0.5f;
        }

        void EnsureFade()
        {
            if (_fade != null) return;
            var go = new GameObject("[Tony's Moon Fade]");
            DontDestroyOnLoad(go);
            _fadeCanvas = go.AddComponent<Canvas>();
            _fadeCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _fadeCanvas.sortingOrder = 32000;
            go.AddComponent<CanvasScaler>().uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            var img = new GameObject("Fade", typeof(Image));
            img.transform.SetParent(go.transform, false);
            var rt = img.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            _fade = img.GetComponent<Image>();
            _fade.color = new Color(0f, 0f, 0f, 0f);
            _fade.raycastTarget = false;
        }

        void LateUpdate()
        {
            // After touchdown, visual LOD can still refine upward. Keep the ship (and therefore the 1P
            // helm / SpaceCamera, which is posed from Focus) on or above the rendered surface.
            if (!IsTouchedDown || _busy) return;
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null || d.Builder == null) return;
            if (!d.Builder.TryGetBodyPosition(TonysMoonIds.BodyId, out var centre, out _)) return;
            var o = d.Origin;
            var radial = o.Focus - centre;
            if (radial.SqrMagnitude < 1.0) return;
            var dir = radial.Normalized;
            float surface = SampledSurfaceRadius(dir.ToVector3());
            if (surface > 1000f) LandingSurfaceRadius = Mathf.Max(LandingSurfaceRadius, surface);
            float belly = d.Builder != null ? Mathf.Clamp(d.Builder.ShipModelBottom, 0.5f, 12f) : TonysMoonIds.ShipHover;
            double min = surface + belly + TouchdownClearanceM;
            if (radial.Magnitude + 0.05 >= min) return;
            var up = dir.ToVector3();
            var pos = centre + dir * min;
            o.Focus = pos;
            d.StoreShipPose();
            if (d.Builder != null)
            {
                var rot = o.FocusRotation;
                var fwd = Vector3.ProjectOnPlane(rot * Vector3.forward, up);
                if (fwd.sqrMagnitude > 1e-4f)
                    rot = Quaternion.LookRotation(fwd.normalized, up);
                o.FocusRotation = rot;
                d.Builder.EnsureShipModel(SpaceFlightSettings.Active);
                d.Builder.ShowShipModel(true);
                d.Builder.PoseShipModel(o.FocusWorld, rot, Quaternion.identity);
            }
        }
    }
}
