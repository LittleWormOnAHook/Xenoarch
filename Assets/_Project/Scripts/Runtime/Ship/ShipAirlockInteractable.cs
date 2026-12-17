using System.Collections;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.SpaceFlight;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Ship airlock / shuttle bay. Planets and moons: "Take Shuttle" opens the shuttle console (the ship stays in orbit).
    /// Stations and hubs: exit through this door to the pad / PlayerSpawn of the runtime station copy — never the legacy
    /// TradeHub_Sol scene. The authored airlock (Door_Left / Door_Right) is hooked up at runtime; nothing in the scene is
    /// moved or saved.
    /// </summary>
    public sealed class ShipAirlockInteractable : MonoBehaviour, IInteractable
    {
        public Transform InteractionTransform => transform;

        static ExplorationService X => XenoarchRuntime.Session?.Exploration;
        ShuttleLaunchWindow _window;
        XenoarchDoor _door;
        bool _busy;
        static bool _hookedThisScene;
        static bool _sceneHooked;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (_sceneHooked) return;
            _sceneHooked = true;
            SceneManager.sceneLoaded += OnSceneLoaded;
            EnsureInLoadedScenes();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            _hookedThisScene = false;
            EnsureInLoadedScenes();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            _hookedThisScene = false;
            _sceneHooked = false;
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        static void EnsureInLoadedScenes()
        {
            if (SceneManager.GetActiveScene().name != SceneNames.ShipStarter) return;
            HookShipAirlock();
        }

        void Awake() => HookShipAirlock();
        void OnEnable()
        {
            HookShipAirlock();
            if (_door != null && gameObject.scene.name == SceneNames.ShipStarter)
                _door.ForceClose();
        }

        /// <summary>Finds the placed ship airlock (prefers Door_Left/Door_Right under a name containing Airlock) and wires interact + door motion.</summary>
        public static void HookShipAirlock()
        {
            if (_hookedThisScene) return;
            if (SceneManager.GetActiveScene().name != SceneNames.ShipStarter) return;

            Transform best = null;
            int bestScore = int.MinValue;
            var all = Object.FindObjectsByType<Transform>(FindObjectsInactive.Include);
            for (int i = 0; i < all.Length; i++)
            {
                var t = all[i];
                if (t == null || t.gameObject.scene.name != SceneNames.ShipStarter) continue;
                if (t.name.IndexOf("Airlock", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                int score = 0;
                if (t.gameObject.activeInHierarchy) score += 20;
                if (FindChild(t, "Door_Left") != null && FindChild(t, "Door_Right") != null) score += 100;
                if (HasName(t, "Mark_1")) score += 50;
                if (HasName(t, "InteractionTestRing") || HasName(t, "DEBUG")) score -= 80;
                if (t.GetComponent<ShipAirlockInteractable>() != null) score += 10;
                if (score > bestScore) { bestScore = score; best = t; }
            }
            if (best == null) return;
            _hookedThisScene = true;

            var interact = best.GetComponent<ShipAirlockInteractable>();
            if (interact == null) interact = best.gameObject.AddComponent<ShipAirlockInteractable>();
            interact.EnsureDoor();

            for (int i = 0; i < all.Length; i++)
            {
                var t = all[i];
                if (t == null || t == best) continue;
                if (t.gameObject.scene.name != SceneNames.ShipStarter) continue;
                if (t.name.IndexOf("Airlock", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                var other = t.GetComponent<ShipAirlockInteractable>();
                if (other != null) other.enabled = false;
            }

            DisableShipSceneTravels();
            Debug.Log($"[Xenoarch] Ship airlock hooked: {PathOf(best)} (Door_Left/Door_Right slide Z)");
        }

        static bool HasName(Transform t, string part)
        {
            for (var c = t; c != null; c = c.parent)
                if (c.name.IndexOf(part, System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static Transform FindChild(Transform root, string name)
        {
            if (root.name == name) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                var f = FindChild(root.GetChild(i), name);
                if (f != null) return f;
            }
            return null;
        }

        static string PathOf(Transform t)
        {
            string p = t.name;
            for (var c = t.parent; c != null; c = c.parent) p = c.name + "/" + p;
            return p;
        }

        static bool StationMatches(SpaceDockPoints p, string bodyId)
        {
            if (p == null || string.IsNullOrEmpty(bodyId)) return false;
            if (p.stationId == bodyId) return true;
            var a = p.Anchor;
            return a != null && a.id == bodyId;
        }

        void EnsureDoor()
        {
            if (_door == null) _door = GetComponent<XenoarchDoor>();
            var left = FindChild(transform, "Door_Left");
            var right = FindChild(transform, "Door_Right");
            if (left != null && right != null)
            {
                if (_door == null) _door = gameObject.AddComponent<XenoarchDoor>();
                _door.doorL = left;
                _door.doorR = right;
                _door.motion = XenoarchDoor.Motion.Slide;
                _door.axis = XenoarchDoor.Axis.Z;
                _door.speed = 2f;
                _door.openAmount = 1.1f;
                _door.powered = true;
                _door.locked = false;
                _door.playerOnly = true;
            }

            bool hasTrigger = false;
            foreach (var col in GetComponents<Collider>())
                if (col != null && col.isTrigger) { hasTrigger = true; break; }
            if (!hasTrigger)
            {
                var box = gameObject.AddComponent<BoxCollider>();
                box.isTrigger = true;
                var b = LocalRendererBounds();
                box.center = b.center;
                box.size = Vector3.Max(b.size, new Vector3(1.6f, 2.4f, 1.6f)) + new Vector3(0.6f, 0.4f, 0.8f);
            }
        }

        Bounds LocalRendererBounds()
        {
            var rs = GetComponentsInChildren<Renderer>(true);
            var b = new Bounds(Vector3.zero, new Vector3(1.6f, 2.4f, 1.2f));
            bool any = false;
            for (int i = 0; i < rs.Length; i++)
            {
                var wb = rs[i].bounds;
                var c = transform.InverseTransformPoint(wb.center);
                var e = transform.InverseTransformVector(wb.extents);
                e = new Vector3(Mathf.Abs(e.x), Mathf.Abs(e.y), Mathf.Abs(e.z));
                var lb = new Bounds(c, e * 2f);
                if (!any) { b = lb; any = true; }
                else b.Encapsulate(lb);
            }
            return b;
        }

        static void DisableShipSceneTravels()
        {
            var travels = Object.FindObjectsByType<SceneTravelInteractable>(FindObjectsInactive.Include);
            for (int i = 0; i < travels.Length; i++)
            {
                var t = travels[i];
                if (t == null || t.gameObject.scene.name != SceneNames.ShipStarter) continue;
                t.enabled = false;
                Debug.Log($"[Xenoarch] Disabled ship SceneTravelInteractable on '{t.name}' (runtime stations use the airlock / PlayerSpawn).");
            }
        }

        static SpaceDockPoints DockedSpaceStation()
        {
            var d = SpaceFlightDirector.Instance;
            return d != null && d.Docking != null && !SpaceStationVisit.IsActive ? d.Docking.DockedStation : null;
        }

        static SpaceDockPoints RuntimeStationForCurrentBody()
        {
            var body = X?.CurrentBody;
            if (body == null) return null;
            var b = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Builder : null;
            if (b == null) return null;
            SpaceDockPoints Find(System.Collections.Generic.List<SpaceDockPoints> list)
            {
                if (list == null) return null;
                for (int i = 0; i < list.Count; i++)
                    if (StationMatches(list[i], body.Id)) return list[i];
                return null;
            }
            return Find(b.Stations) ?? Find(b.LandableDocks);
        }

        public float GetPriority(in InteractionContext c) => enabled && X != null && (_window == null || !_window.IsOpen) && !_busy ? 1f : -1f;

        public string GetPrompt(in InteractionContext c)
        {
            var sd = DockedSpaceStation() ?? ((X != null && X.Ship.docked) ? RuntimeStationForCurrentBody() : null);
            if (sd != null) return $"Exit to {sd.displayName}";
            // t766: on Tony's Moon the boarding ramp replaces the airlock exit.
            if (DMI.Xenoarch.SpaceFlight.TonysMoonLanding.IsTouchedDown)
                return "Airlock sealed. Use the Ramp console to go outside";
            var x = X; var b = x?.CurrentBody;
            if (b == null) return "Airlock";
            if (ShipTravel.UsesShuttle(b)) return $"Take Shuttle to {b.displayName}";
            if (x.Ship.docked) return $"Disembark: {b.displayName}";
            if (b.kind == CelestialKind.Station && b.HasLanding) return $"Airlock sealed. Dock at {b.displayName} via the Navigation Terminal";
            return $"Airlock sealed ({ShipTravel.LocationText(x)}). No landing zone";
        }

        public float GetHoldDuration(in InteractionContext c)
        {
            if (DockedSpaceStation() != null) return 0.5f;
            if (DMI.Xenoarch.SpaceFlight.TonysMoonLanding.IsTouchedDown) return 0f;
            var x = X;
            if (x != null && x.Ship.docked && RuntimeStationForCurrentBody() != null) return 0.5f;
            return x != null && x.Ship.docked && !ShipTravel.UsesShuttle(x.CurrentBody) ? 0.5f : 0f;
        }

        public bool TryInteract(in InteractionContext c)
        {
            if (!enabled || _busy) return false;
            if (DMI.Xenoarch.SpaceFlight.TonysMoonLanding.IsTouchedDown)
            {
                DMI.Xenoarch.UI.Toast.Show("Airlock sealed on the surface. Use the Ramp console to lower the boarding ramp.", 4f);
                return false;
            }
            StartCoroutine(OpenThenExit());
            return true;
        }

        IEnumerator OpenThenExit()
        {
            _busy = true;
            EnsureDoor();
            if (_door != null)
            {
                _door.ForceOpen();
                float until = Time.unscaledTime + 1.6f;
                while (Time.unscaledTime < until && !_door.IsFullyOpen) yield return null;
            }

            bool ok = Exit();
            _busy = false;
            if (!ok && _door != null) _door.ForceClose();
        }

        bool Exit()
        {
            var dk = SpaceFlightDirector.Instance != null ? SpaceFlightDirector.Instance.Docking : null;
            var points = dk != null && dk.DockedStation != null ? dk.DockedStation : RuntimeStationForCurrentBody();
            var pad = dk != null ? dk.DockedPoint : null;
            if (points != null && !SpaceStationVisit.IsActive)
                return SpaceStationVisit.Enter(points, pad);

            if (DMI.Xenoarch.SpaceFlight.TonysMoonLanding.TryExitAirlock()) return true;
            var x = X;
            if (x == null) return false;
            if (ShipTravel.UsesShuttle(x.CurrentBody))
            {
                if (_window == null)
                {
                    var go = new GameObject("Shuttle Bay Console");
                    go.transform.SetParent(transform, false);
                    _window = go.AddComponent<ShuttleLaunchWindow>();
                    _window.terminalName = "Shuttle Bay";
                }
                _window.Open();
                return _window.IsOpen;
            }
            if (!x.Ship.docked) return false;
            if (!ShipTravel.Disembark(out var reason)) { Debug.Log($"[Xenoarch] Airlock: {reason}"); return false; }
            return true;
        }
    }
}
