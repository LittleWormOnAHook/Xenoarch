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
    /// Tony's Moon hybrid landing: G lands the ship where it currently is (raycast onto the moon sphere), a short
    /// auto-descent and fade, then a Digger patch under the feet. The airlock walks the player out onto that patch.
    /// Takeoff reverses the fade and unloads the patch. Does not use the shuttle or a fixed pad.
    /// </summary>
    public sealed class TonysMoonLanding : MonoBehaviour
    {
        public static TonysMoonLanding Instance { get; private set; }
        public static bool IsTouchedDown { get; private set; }
        public static bool IsOnSurface => TonysMoonVisit.IsActive;
        public static bool IsDescending => Instance != null && Instance._busy;
        public static float LandingLatitude { get; private set; }
        public static float LandingLongitude { get; private set; }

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
            TonysMoonApproach.Instance?.EnsureClose();
            float R = TonysMoonApproach.CloseUpRadiusMeters;
            // Lat/lon from the current ship position, not a fixed pad.
            SurfaceCoord(dir.ToVector3(), out float lat, out float lon);
            LandingLatitude = lat;
            LandingLongitude = lon;
            TonysMoonWorld.Ensure();

            var up = dir.ToVector3();
            var fwd = Vector3.ProjectOnPlane(fromRot * Vector3.forward, up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(fromRot * Vector3.right, up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.Cross(up, Vector3.right);
            var landRot = Quaternion.LookRotation(fwd.normalized, up);
            double hover = R + TonysMoonIds.ShipHover + 24.0;
            double touch = R + TonysMoonIds.ShipHover;
            var hoverPos = centre + dir * hover;
            var touchPos = centre + dir * touch;

            p.BeginAutopilot();
            d.SetMode(SpaceFlightMode.Docking);
            Toast.Show($"Landing on {TonysMoonIds.DisplayName}…", 3f);

            float dur = Mathf.Clamp((float)SpaceVector3d.Distance(from, hoverPos) / 80f + 3f, 4f, 14f);
            yield return Fly(o, p, d, from, fromRot, hoverPos, landRot, dur * 0.7f);
            var fx = TonysMoonEntryFx.Instance;
            if (fx != null) StartCoroutine(fx.PlayAirlessEntry(Mathf.Max(2.2f, dur * 0.45f)));
            else yield return StartCoroutine(Fade(1f));
            yield return Fly(o, p, d, o.Focus, o.FocusRotation, touchPos, landRot, Mathf.Max(1.4f, dur * 0.35f));

            d.CaptureOrbit(body);
            var x = XenoarchRuntime.Session?.Exploration;
            x?.SetLanded(true, false);
            if (x != null && body != null)
            {
                x.Body(body.Id).visited = true;
                XenoarchRuntime.Session?.Survey?.NoteLanded(body.Id);
            }
            IsTouchedDown = true;
            p.EndAutopilot();
            p.ReleaseControls();
            d.SetMode(SpaceFlightMode.Docked);
            d.StoreShipPose();
            Toast.Show($"Touchdown on {TonysMoonIds.DisplayName}. Use the airlock to go outside, or press R then G to take off.", 6f);
            if (TonysMoonEntryFx.Instance == null) yield return StartCoroutine(Fade(0f));
            _busy = false;
        }

        IEnumerator Takeoff()
        {
            _busy = true;
            var d = SpaceFlightDirector.Instance;
            var o = d.Origin;
            var p = d.Pilot;
            var fx = TonysMoonEntryFx.Instance;
            if (fx != null) StartCoroutine(fx.PlayAirlessLift(1.6f));
            else yield return StartCoroutine(Fade(1f));

            TonysMoonVisit.EndIfActive();
            var from = o != null ? o.Focus : default;
            var fromRot = o != null ? o.FocusRotation : Quaternion.identity;
            SpaceVector3d hover = from;
            Quaternion look = fromRot;
            if (o != null && d.Builder != null && d.Builder.TryGetBodyPosition(TonysMoonIds.BodyId, out var centre, out float r))
            {
                var dir = SurfaceDir(LandingLatitude, LandingLongitude);
                float R = TonysMoonApproach.CloseUpRadiusMeters;
                // Short automatic lift, then the player takes over.
                hover = centre + SpaceVector3d.From(dir * (R + 140f));
                var fwd = Vector3.Cross(dir, Vector3.up);
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.Cross(dir, Vector3.right);
                look = Quaternion.LookRotation(fwd.normalized, dir);
            }

            p.BeginAutopilot();
            d.SetMode(SpaceFlightMode.Docking);
            yield return Fly(o, p, d, from, fromRot, hover, look, 2.2f);

            IsTouchedDown = false;
            var x = XenoarchRuntime.Session?.Exploration;
            x?.SetLanded(false, false);
            p.HaltMotion();
            p.EndAutopilot();
            d.SetMode(SpaceFlightMode.Flying);
            d.StoreShipPose();
            Toast.Show($"You're clear of {TonysMoonIds.DisplayName}. You have the controls.", 4f);
            if (fx == null) yield return StartCoroutine(Fade(0f));
            _busy = false;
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
    }
}
