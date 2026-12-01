using DMI.Xenoarch.Core;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Walkable landing patch for Tony's Moon, in a temporary main-physics scene (same pattern as
    /// <see cref="SpaceStationVisit"/>). The Digger template scene stays loaded so SetupRuntimeTerrain has an
    /// edit-time terrain to copy from. Persistence is keyed by body + quantized lat/lon + worldSeed.
    /// </summary>
    public sealed class TonysMoonVisit : MonoBehaviour
    {
        public static TonysMoonVisit Active { get; private set; }
        public static bool IsActive => Active != null;
        public static void EndIfActive() { if (Active != null) Active.Leave(silent: true); }

        Scene _scene, _template;
        TonysMoonPatch.Result _tile;
        Vector3 _returnPos;
        Quaternion _returnRot;
        Vector3 _gravityBefore;
        bool _haveGravity;

        static FirstPersonController Player() => Object.FindAnyObjectByType<FirstPersonController>();

        public static bool Enter()
        {
            if (Active != null || !TonysMoonLanding.IsTouchedDown) return false;
            var fpc = Player();
            if (fpc == null) { Toast.Show("Leave the seat first.", 3f); return false; }
            var go = new GameObject("[Tony's Moon Visit]");
            var v = go.AddComponent<TonysMoonVisit>();
            try
            {
                if (!v.Build(fpc)) { Object.Destroy(go); return false; }
                return true;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Xenoarch] Tony's Moon airlock failed: " + e.Message);
                try { v.Leave(silent: true); } catch { /* best effort */ }
                if (go != null) Object.Destroy(go);
                Toast.Show("Airlock couldn't open onto the surface. Try again.", 5f);
                return false;
            }
        }

        bool Build(FirstPersonController fpc)
        {
            var s = SpaceFlightSettings.Active;
            var dk = s != null ? s.docking : null;
            Vector3 origin = dk != null ? dk.visitOffset : new Vector3(0f, 8000f, 0f);
            int layer = 0;
            if (dk != null)
            {
                layer = dk.visitLayer;
                var cam = Camera.main;
                if (cam != null && (cam.cullingMask & (1 << layer)) == 0) layer = 0;
                if (Physics.GetIgnoreLayerCollision(fpc.gameObject.layer, layer)) layer = 0;
                if (s != null && layer == s.general.spaceLayer) layer = 0;
            }

            _scene = SceneManager.CreateScene("TonysMoon_Visit_" + Time.frameCount);
            SceneManager.MoveGameObjectToScene(gameObject, _scene);

            // Dig sites / Digger template are on hold this pass: the patch is walkable only.
            var rot = Quaternion.identity; // visit scene is Y-up, like other surfaces
            int seed = WorldSeedState.Current;
            float lat = TonysMoonLanding.LandingLatitude;
            float lon = TonysMoonLanding.LandingLongitude;
            _tile = TonysMoonPatch.Build(transform, origin, rot, lat, lon, seed, layer);
            DMI.Xenoarch.Rendering.XenoarchProbeRig.AttachSurface(transform, 1024f);
            // Terrain is parented to this visit root (already moved into _scene). Do not MoveGameObjectToScene
            // a child — Unity throws "Gameobject is not a root in a scene" (that was the airlock no-op).

            PlaceMarkers(layer);
            AddSun(layer, s);
            AddReturnConsole(layer);

            _gravityBefore = Physics.gravity;
            _haveGravity = true;
            float g = TonysMoonIds.GravityG * 9.81f;
            Physics.gravity = new Vector3(0f, -Mathf.Max(0.4f, g), 0f);

            _returnPos = fpc.transform.position;
            _returnRot = fpc.transform.rotation;
            UIState.FlightInputCaptured = false;
            // Stand beside the landed hull, not inside it and not 1.2 m above an empty pad.
            var stand = _tile.shipStand + _tile.east * 10f + _tile.up * 1.2f;
            fpc.Teleport(stand, Quaternion.LookRotation(-_tile.east, _tile.up));
            Active = this;
            Toast.Show($"Out on {TonysMoonIds.DisplayName}. Use Return to Ship when you're done.", 6f);
            return true;
        }

        void LoadTemplate()
        {
            // If the template is already in build settings, load it additively and hide it.
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                if (sc.name == TonysMoonIds.SceneName) { _template = sc; HideTemplate(); return; }
            }
            try
            {
                SceneManager.LoadScene(TonysMoonIds.SceneName, LoadSceneMode.Additive);
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var sc = SceneManager.GetSceneAt(i);
                    if (sc.name != TonysMoonIds.SceneName) continue;
                    _template = sc;
                    HideTemplate();
                    break;
                }
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Xenoarch] Tony's Moon: could not load the Digger template scene (" + e.Message + "). Digging may be unavailable until the template is in Build Settings.");
            }
        }

        void HideTemplate()
        {
            if (!_template.IsValid() || !_template.isLoaded) return;
            foreach (var go in _template.GetRootGameObjects())
            {
                if (go == null) continue;
                // Keep Digger masters active (they must exist); hide renderers so the baked tile isn't visible.
                foreach (var r in go.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
                foreach (var t in go.GetComponentsInChildren<Terrain>(true)) t.drawHeightmap = false;
                foreach (var c in go.GetComponentsInChildren<Collider>(true))
                    if (c.GetComponent<Terrain>() == null && c.GetComponentInParent<Terrain>() == null)
                        c.enabled = false;
            }
        }

        void AttachDigger(int worldSeed, float lat, float lon)
        {
            if (_tile.terrain == null) return;
            string key = TonysMoonPatch.PersistKey(worldSeed, lat, lon);
            if (TonysMoonDiggerHook.Attach == null)
            {
                Debug.LogWarning("[Xenoarch] Tony's Moon: Digger hook is not bound. The patch is walkable but not diggable yet.");
                return;
            }
            try { TonysMoonDiggerHook.Attach(_tile.terrain, key); }
            catch (System.Exception e) { Debug.LogWarning("[Xenoarch] Tony's Moon: SetupRuntimeTerrain failed: " + e.Message); }
        }


        void PlaceMarkers(int layer)
        {
            if (_tile.terrain == null) return;
            float half = TonysMoonIds.TileSize * 0.5f - 8f;
            foreach (var p in TonysMoonWorld.Pois)
            {
                TonysMoonPatch.Enu(_tile.visualRadius, TonysMoonLanding.LandingLatitude, TonysMoonLanding.LandingLongitude,
                    p.latitude, p.longitude, out float e, out float n);
                if (Mathf.Abs(e) > half || Mathf.Abs(n) > half) continue;
                var at = _tile.origin + _tile.east * e + _tile.north * n;
                if (Physics.Raycast(at + Vector3.up * 80f, Vector3.down, out var hit, 160f, ~0, QueryTriggerInteraction.Ignore))
                    at = hit.point;
                var pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                pole.name = "POI " + p.label;
                pole.layer = layer;
                SceneManager.MoveGameObjectToScene(pole, _scene);
                pole.transform.SetPositionAndRotation(at + Vector3.up * 1.6f, Quaternion.identity);
                pole.transform.localScale = new Vector3(0.25f, 1.6f, 0.25f);
                var col = pole.GetComponent<Collider>();
                if (col != null) col.enabled = false;
                var r = pole.GetComponent<Renderer>();
                if (r != null)
                {
                    var c = p.isCache ? new Color(0.95f, 0.78f, 0.2f) : p.isDigSite ? new Color(0.3f, 0.85f, 0.75f) : new Color(0.7f, 0.8f, 1f);
                    var mpb = new MaterialPropertyBlock();
                    mpb.SetColor("_BaseColor", c);
                    mpb.SetColor("_Color", c);
                    r.SetPropertyBlock(mpb);
                }
            }

            PlaceLandedShip(layer);
        }

        void PlaceLandedShip(int layer)
        {
            var s = SpaceFlightSettings.Active;
            var prefab = s != null && s.cameras != null ? s.cameras.thirdPersonShipPrefab : null;
            GameObject hull;
            Quaternion rot = _tile.shipRot;
            if (prefab != null)
            {
                hull = Object.Instantiate(prefab);
                hull.name = "Landed Ship";
                float sc = s.cameras.thirdPersonShipScale > 0.01f ? s.cameras.thirdPersonShipScale : 1f;
                hull.transform.localScale = Vector3.one * sc;
                rot = _tile.shipRot * Quaternion.Euler(0f, s.cameras.thirdPersonShipYawOffset, 0f);
                foreach (var mb in hull.GetComponentsInChildren<MonoBehaviour>(true))
                    if (mb != null) Object.Destroy(mb);
                foreach (var rb in hull.GetComponentsInChildren<Rigidbody>(true))
                    if (rb != null) Object.Destroy(rb);
                foreach (var col in hull.GetComponentsInChildren<Collider>(true))
                    if (col != null) col.enabled = false;
            }
            else
            {
                hull = GameObject.CreatePrimitive(PrimitiveType.Cube);
                hull.name = "Landed Ship (stand-in)";
                hull.transform.localScale = new Vector3(6f, 3.2f, 14f);
                var hc = hull.GetComponent<Collider>();
                if (hc != null) hc.enabled = false;
            }
            hull.layer = layer;
            foreach (var t in hull.GetComponentsInChildren<Transform>(true))
                t.gameObject.layer = layer;
            SceneManager.MoveGameObjectToScene(hull, _scene);
            hull.transform.SetPositionAndRotation(_tile.shipStand, rot);
            // Sit the belly on the pad.
            var b = new Bounds(hull.transform.position, Vector3.zero);
            bool any = false;
            foreach (var r in hull.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || !r.enabled) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            if (any)
            {
                float bottom = Vector3.Dot(b.min - _tile.shipStand, _tile.up);
                // b.min is world AABB, not along local up — use closest point on the bounds along -up.
                var bottomPt = b.ClosestPoint(_tile.shipStand - _tile.up * 1000f);
                float sink = Vector3.Dot(bottomPt - _tile.shipStand, _tile.up);
                hull.transform.position = _tile.shipStand - _tile.up * sink;
            }
        }

        void AddSun(int layer, SpaceFlightSettings s)
        {
            var star = SpaceFlightDirector.Instance != null && SpaceFlightDirector.Instance.Builder != null
                ? SpaceFlightDirector.Instance.Builder.StarLight : null;
            var sunGo = new GameObject("Visit Sun");
            SceneManager.MoveGameObjectToScene(sunGo, _scene);
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.1f;
            sun.shadows = LightShadows.Soft;
            sun.color = star != null ? star.color : new Color(1f, 0.95f, 0.88f);
            sun.cullingMask = layer == 0 ? ~0 : (1 << layer);
            if (s != null) sun.cullingMask &= ~(1 << s.general.spaceLayer);
            Vector3 dir = new Vector3(-0.25f, -0.85f, 0.4f);
            if (star != null)
                dir = star.type == LightType.Directional ? star.transform.forward : Vector3.down;
            sunGo.transform.rotation = Quaternion.LookRotation(dir.normalized);
        }

        void AddReturnConsole(int layer)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "Return to Ship";
            go.layer = layer;
            SceneManager.MoveGameObjectToScene(go, _scene);
            var stand = _tile.shipStand + _tile.east * 4.5f + Vector3.up * 1f;
            go.transform.SetPositionAndRotation(stand, Quaternion.LookRotation(-_tile.east, Vector3.up));
            go.transform.localScale = new Vector3(0.6f, 1.8f, 0.3f);
            var r = go.GetComponent<Renderer>();
            if (r != null)
            {
                var c = new Color(1f, 0.75f, 0.25f);
                var mpb = new MaterialPropertyBlock();
                mpb.SetColor("_BaseColor", c); mpb.SetColor("_Color", c);
                r.SetPropertyBlock(mpb);
            }
            go.AddComponent<TonysMoonReturnInteractable>().Init(this);
        }

        public void Leave(bool silent = false)
        {
            Persist();
            DMI.Xenoarch.Rendering.XenoarchProbeRig.DetachSurface();
            var fpc = Player();
            if (fpc != null) fpc.Teleport(_returnPos, _returnRot);
            if (_haveGravity) Physics.gravity = _gravityBefore;
            Active = null;
            if (_template.IsValid() && _template.isLoaded)
                SceneManager.UnloadSceneAsync(_template);
            if (_scene.IsValid() && _scene.isLoaded)
                SceneManager.UnloadSceneAsync(_scene);
            if (!silent) Toast.Show("Back aboard. Press G to take off when you're ready.", 5f);
            if (gameObject != null) Destroy(gameObject);
        }

        void Persist()
        {
            try { TonysMoonDiggerHook.Persist?.Invoke(); }
            catch (System.Exception e) { Debug.LogWarning("[Xenoarch] Tony's Moon: PersistAll failed: " + e.Message); }
        }


        void OnDestroy()
        {
            if (Active == this) Active = null;
            if (_haveGravity) Physics.gravity = _gravityBefore;
        }
    }

    /// <summary>Hold-to-use console on the landing patch that returns the player to the ship interior.</summary>
    public sealed class TonysMoonReturnInteractable : MonoBehaviour, IInteractable
    {
        TonysMoonVisit _visit;
        public void Init(TonysMoonVisit visit) => _visit = visit;
        public float GetPriority(in InteractionContext c) => _visit != null ? 1f : -1f;
        public string GetPrompt(in InteractionContext c) => "Return to Ship";
        public float GetHoldDuration(in InteractionContext c) => 0.5f;
        public Transform InteractionTransform => transform;
        public bool TryInteract(in InteractionContext c)
        {
            _visit?.Leave(silent: false);
            return true;
        }
    }
}
