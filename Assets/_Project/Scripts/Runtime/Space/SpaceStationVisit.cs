using DMI.Xenoarch.Economy;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// F3 runtime fallback for going aboard a docked runtime station (or landable asteroid) until the station prefabs get
    /// their own Airlock / PlayerSpawn objects (proposal). Builds a walkable copy of the station in a temporary scene
    /// (main physics) at settings.docking.visitOffset, far from the ship interior, lit by its own sun light, and moves the
    /// player out onto the pad the ship sits on. Next to the pad it places a clickable Station Airlock (or uses the
    /// prefab's own *Airlock* objects) which takes the player to PlayerSpawn (or keeps them at the pad when the prefab
    /// has none), plus a Return to Ship console. Nothing is saved; the copy is removed on return, lift-off or scene change.
    /// </summary>
    public sealed class SpaceStationVisit : MonoBehaviour
    {
        public const string SceneName = "Space_StationVisit";
        public static SpaceStationVisit Active { get; private set; }

        Scene _scene;
        SpaceDockPoints _dock;
        Vector3 _returnPos; Quaternion _returnRot;
        Transform _padCopy, _spawnCopy;
        string _stationName;

        public static bool IsActive => Active != null;
        public static void EndIfActive() { if (Active != null) Active.Leave(silent: true); }

        static FirstPersonController Player() => FindAnyObjectByType<FirstPersonController>();

        /// <summary>Called by the ship airlock while docked at a runtime station.</summary>
        public static bool Enter(SpaceDockPoints dock, Transform point)
        {
            if (Active != null || dock == null || dock.sourcePrefab == null || dock.instanceRoot == null || point == null) return false;
            var fpc = Player();
            if (fpc == null) return false;
            var go = new GameObject("[Station Visit]");
            var v = go.AddComponent<SpaceStationVisit>();
            if (!v.Build(dock, point, fpc)) { Destroy(go); return false; }
            return true;
        }

        bool Build(SpaceDockPoints dock, Transform point, FirstPersonController fpc)
        {
            var s = SpaceFlightSettings.Active;
            var dk = s.docking;
            _dock = dock; _stationName = dock.displayName;
            var cam = Camera.main;
            int layer = dk.visitLayer;
            if (cam != null && (cam.cullingMask & (1 << layer)) == 0) layer = 0;
            if (Physics.GetIgnoreLayerCollision(fpc.gameObject.layer, layer)) layer = 0;
            if (layer == s.general.spaceLayer) layer = 0;

            _scene = SceneManager.CreateScene(SceneName + "_" + Time.frameCount);
            SceneManager.MoveGameObjectToScene(gameObject, _scene);

            // Copy, prepared like the space copy: inactive while stripped (Awake never runs on game scripts).
            var holder = new GameObject("_visit"); holder.SetActive(false);
            SceneManager.MoveGameObjectToScene(holder, _scene);
            var inst = dock.instanceRoot;
            var copy = Instantiate(dock.sourcePrefab, holder.transform);
            copy.name = dock.sourcePrefab.name + " (walkable)";
            foreach (var c in copy.GetComponentsInChildren<Camera>(true)) c.enabled = false;
            foreach (var l in copy.GetComponentsInChildren<AudioListener>(true)) l.enabled = false;
            foreach (var li in copy.GetComponentsInChildren<Light>(true)) li.cullingMask = 1 << layer;
            SpaceSystemBuilder.StripBehaviours(copy, SpaceSystemBuilder.StripScripts.Project);
            SpaceSystemBuilder.DisableLegacyInputScripts(copy);
            // Fix 5b: prune far colliders while the copy is still inactive (no cooking for the ones we drop).
            if (dk.visitPruneColliders)
            {
                var sc = inst.lossyScale;
                float metersPerUnit = Mathf.Max(0.0001f, Mathf.Max(Mathf.Abs(sc.x), Mathf.Max(Mathf.Abs(sc.y), Mathf.Abs(sc.z))));
                int removed = PruneColliders(copy, inst.InverseTransformPoint(point.position), s, metersPerUnit, out int kept);
                if (s.general.verboseLog) Debug.Log($"[Space] station visit {dock.displayName}: colliders kept {kept}, pruned {removed}");
            }
            foreach (var t in copy.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
            foreach (var rb in copy.GetComponentsInChildren<Rigidbody>(true)) { rb.isKinematic = true; rb.useGravity = false; }   // loose props stay put (P_Space_Base_01 has 27)
            foreach (var au in copy.GetComponentsInChildren<AudioSource>(true)) { au.playOnAwake = false; au.enabled = false; }

            // Pose: pad up = world up, pad at visitOffset. The pad may not be part of the prefab (asteroid pad), so use
            // its pose relative to the spawned space copy.
            var relPos = inst.InverseTransformPoint(point.position);
            var relUp = inst.InverseTransformDirection(point.up);
            var relFwd = inst.InverseTransformDirection(point.forward);
            copy.transform.SetParent(null, false);
            // Walkable copy must be 1:1. The space instance is impostor-scaled when far; divide that factor back out.
            SceneManager.MoveGameObjectToScene(copy, _scene);
            {
                float k = 1f;
                var anchor = inst.GetComponent<SpaceAnchor>() ?? inst.GetComponentInParent<SpaceAnchor>();
                if (anchor != null && anchor.ImpostorFactor > 1e-5f) k = anchor.ImpostorFactor;
                copy.transform.localScale = inst.lossyScale / k;
            }
            copy.transform.rotation = inst.rotation;
            var upW = copy.transform.TransformDirection(relUp);
            var align = Quaternion.FromToRotation(upW, Vector3.up);
            copy.transform.rotation = align * inst.rotation;
            var padW = copy.transform.TransformPoint(relPos);
            copy.transform.position += dk.visitOffset - padW;
            Destroy(holder);

            var padGo = new GameObject("Pad (visit)");
            SceneManager.MoveGameObjectToScene(padGo, _scene);
            var fwd = Vector3.ProjectOnPlane(copy.transform.TransformDirection(relFwd), Vector3.up);
            padGo.transform.SetPositionAndRotation(dk.visitOffset, Quaternion.LookRotation(fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward, Vector3.up));
            _padCopy = padGo.transform;

            // PlayerSpawn in the copy (same name rule as SpaceDockPoints).
            foreach (var t in copy.GetComponentsInChildren<Transform>(true))
                if (SpaceFlightMath.IsPlayerSpawn(t.name, s)) { _spawnCopy = t; break; }

            // Sun: the star light's direction relative to the station, on the visit layer only.
            var star = SpaceFlightDirector.Instance != null && SpaceFlightDirector.Instance.Builder != null ? SpaceFlightDirector.Instance.Builder.StarLight : null;
            var sunGo = new GameObject("Visit Sun");
            SceneManager.MoveGameObjectToScene(sunGo, _scene);
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = dk.visitSunIntensity;
            sun.shadows = LightShadows.Soft;
            sun.color = star != null ? star.color : Color.white;
            sun.cullingMask = layer == 0 ? ~(1 << s.general.spaceLayer) : 1 << layer;
            Vector3 sunDir = new Vector3(-0.3f, -0.8f, 0.5f);
            if (star != null)
                sunDir = align * (star.type == LightType.Directional ? star.transform.forward : (inst.position - star.transform.position));
            if (sunDir.sqrMagnitude < 1e-4f || Vector3.Dot(sunDir.normalized, Vector3.down) < 0.15f) sunDir = Vector3.Lerp(sunDir.normalized, Vector3.down, 0.6f);
            sunGo.transform.rotation = Quaternion.LookRotation(sunDir.normalized);
            if (layer == 0) sun.intensity *= 0.6f;   // shared Default layer: keep it gentle if it reaches the interior

            // Floor under the pad (in case the pad marker has no geometry under it).
            Vector3 stand = dk.visitOffset + Vector3.up * 1.2f;
            if (Physics.Raycast(dk.visitOffset + Vector3.up * 6f, Vector3.down, out var hit, 30f, ~0, QueryTriggerInteraction.Ignore) && hit.collider.gameObject.scene == _scene)
                stand = hit.point + Vector3.up * 1.1f;
            else
            {
                var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
                floor.name = "Pad Floor (visit)";
                SceneManager.MoveGameObjectToScene(floor, _scene);
                floor.layer = layer;
                floor.transform.SetPositionAndRotation(dk.visitOffset - Vector3.up * 0.25f, _padCopy.rotation);
                floor.transform.localScale = new Vector3(14f, 0.5f, 14f);
                stand = dk.visitOffset + Vector3.up * 1.1f;
            }

            // Airlock: the prefab's own *Airlock* objects, else one placed by code beside the pad.
            int airlocks = 0;
            foreach (var t in copy.GetComponentsInChildren<Transform>(true))
            {
                if (!SpaceFlightMath.IsAirlock(t.name, s)) continue;
                if (t.GetComponentInChildren<Collider>() == null) t.gameObject.AddComponent<BoxCollider>();
                if (t.GetComponentInChildren<Renderer>() == null) AddMarker(t, new Color(0.25f, 0.8f, 1f));   // runtime copy only: a glowing panel so the airlock is visible
                t.gameObject.AddComponent<StationAirlockInteractable>().Init(this, StationAirlockInteractable.Action.EnterStation);
                airlocks++;
            }
            var right = _padCopy.right;
            if (airlocks == 0) MakeConsole("Station Airlock (fallback)", stand + right * 4.5f - Vector3.up * 0.1f, -right, new Color(0.25f, 0.8f, 1f), layer, StationAirlockInteractable.Action.EnterStation);
            MakeConsole("Return to Ship", stand - right * 4.5f - Vector3.up * 0.1f, right, new Color(1f, 0.75f, 0.25f), layer, StationAirlockInteractable.Action.ReturnToShip);
            if (_spawnCopy != null) MakeConsole("Airlock: back to the pad", _spawnCopy.position + _spawnCopy.right * 2f + Vector3.up * 0.2f, -_spawnCopy.right, new Color(0.25f, 0.8f, 1f), layer, StationAirlockInteractable.Action.BackToPad);

            int vendors = SpawnVendors(dock, copy, layer, s);

            _returnPos = fpc.transform.position; _returnRot = fpc.transform.rotation;
            UIState.FlightInputCaptured = false;
            fpc.Teleport(stand, _padCopy.rotation);
            Active = this;
            Toast.Show($"Out on the pad at {_stationName}. {(airlocks > 0 ? "Use the station airlock" : "Use the airlock beside the pad")} to go in, or Return to Ship.", 6f);
            if (s.general.verboseLog) Debug.Log($"[Space] F3 station visit: {_stationName} (layer {layer}, airlocks {airlocks}, vendors {vendors}, spawn {(_spawnCopy != null ? _spawnCopy.name : "none → pad")})");
            return true;
        }

        // ---------------------------------------------------------------- vendors (t496: TradeHub terminals in the visit copy)

        /// <summary>Vendors whose VendorDefinition.sceneName is the dock's vendor scene, in a stable order.</summary>
        public static System.Collections.Generic.List<VendorDefinition> VendorsFor(SpaceDockPoints dock)
        {
            var list = new System.Collections.Generic.List<VendorDefinition>();
            if (dock == null || string.IsNullOrEmpty(dock.vendorScene)) return list;
            foreach (var v in VendorDefinition.All()) if (v != null && v.sceneName == dock.vendorScene) list.Add(v);
            list.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            return list;
        }

        /// <summary>Settings layout for a station (station id or prefab name), or null.</summary>
        public static SpaceFlightSettings.VisitVendorLayout LayoutFor(string stationId, string prefabName, SpaceFlightSettings s)
        {
            var list = s != null ? s.docking.visitVendorLayouts : null;
            if (list == null) return null;
            foreach (var l in list)
                if (l != null && !string.IsNullOrEmpty(l.match) && (string.Equals(l.match, stationId, System.StringComparison.OrdinalIgnoreCase) || string.Equals(l.match, prefabName, System.StringComparison.OrdinalIgnoreCase))) return l;
            return null;
        }

        /// <summary>Terminal spots on the walkable floor near <paramref name="anchor"/> (PlayerSpawn): layout offsets or an arc in
        /// front of it; each spot is pulled back short of any wall between the anchor and the spot, then dropped onto the
        /// floor below (colliders of <paramref name="only"/>). <paramref name="onFloor"/> = spots that found a floor.</summary>
        public static System.Collections.Generic.List<Pose> VendorSpots(Transform anchor, int count, SpaceFlightSettings.VisitVendorLayout layout,
            SpaceFlightSettings s, PhysicsScene ps, Scene only, out int onFloor)
        {
            var spots = new System.Collections.Generic.List<Pose>();
            onFloor = 0;
            if (anchor == null || count <= 0) return spots;
            var dk = s.docking;
            var fwd = Vector3.ProjectOnPlane(anchor.forward, Vector3.up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            var yaw = Quaternion.LookRotation(fwd.normalized, Vector3.up);
            var origin = anchor.position + Vector3.up * 1f;
            for (int i = 0; i < count; i++)
            {
                Vector3 off;
                if (layout != null && layout.offsets != null && i < layout.offsets.Count) off = layout.offsets[i];
                else
                {
                    float ang = (i - (count - 1) * 0.5f) * dk.visitVendorArcDeg;
                    off = Quaternion.Euler(0f, ang, 0f) * Vector3.forward * dk.visitVendorDistance;
                }
                var target = origin + yaw * new Vector3(off.x, 0f, off.z);
                var d = target - origin; float len = d.magnitude;
                if (len > 0.01f && ps.Raycast(origin, d / len, out var wall, len, ~0, QueryTriggerInteraction.Ignore) && wall.collider.gameObject.scene == only)
                    target = origin + d / len * Mathf.Max(0.8f, wall.distance - 0.7f);
                Vector3 basePos = target - Vector3.up * 1f + Vector3.up * off.y;
                if (ps.Raycast(target + Vector3.up * 0.5f, Vector3.down, out var fl, 4f, ~0, QueryTriggerInteraction.Ignore) && fl.collider.gameObject.scene == only)
                { basePos = fl.point; onFloor++; }
                var face = Vector3.ProjectOnPlane(anchor.position - basePos, Vector3.up);
                spots.Add(new Pose(basePos, Quaternion.LookRotation(face.sqrMagnitude > 1e-4f ? face.normalized : -fwd, Vector3.up)));
            }
            return spots;
        }

        int SpawnVendors(SpaceDockPoints dock, GameObject copy, int layer, SpaceFlightSettings s)
        {
            if (!s.docking.visitVendors || dock == null || !dock.hasVendors) return 0;
            var vendors = VendorsFor(dock);
            if (vendors.Count == 0) return 0;
            var layout = LayoutFor(dock.stationId, dock.sourcePrefab != null ? dock.sourcePrefab.name : null, s);
            Transform anchor = _spawnCopy;
            if (layout != null && !string.IsNullOrEmpty(layout.anchorName))
                foreach (var t in copy.GetComponentsInChildren<Transform>(true)) if (t.name == layout.anchorName) { anchor = t; break; }
            if (anchor == null) anchor = _padCopy;   // no PlayerSpawn: beside the pad
            Physics.SyncTransforms();
            var spots = VendorSpots(anchor, vendors.Count, layout, s, Physics.defaultPhysicsScene, _scene, out int onFloor);
            for (int i = 0; i < vendors.Count; i++)
            {
                var v = vendors[i];
                // Same placeholder pillar as the TradeHub_Sol scene's vendor anchors (0.6 x 2 x 0.3 cube), no new visuals.
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = string.IsNullOrEmpty(v.anchorName) ? v.displayName : v.anchorName;
                SceneManager.MoveGameObjectToScene(go, _scene);
                go.layer = layer;
                go.transform.SetPositionAndRotation(spots[i].position + Vector3.up * 1f, spots[i].rotation);
                go.transform.localScale = new Vector3(0.6f, 2f, 0.3f);
                var r = go.GetComponent<Renderer>();
                if (r != null)
                {
                    var c = new Color(0.42f, 0.5f, 0.58f);
                    var mpb = new MaterialPropertyBlock(); mpb.SetColor("_BaseColor", c); mpb.SetColor("_Color", c);
                    r.SetPropertyBlock(mpb);
                }
                var term = go.AddComponent<VendorTerminal>();
                term.vendor = v; term.terminalName = v.displayName;
            }
            if (s.general.verboseLog) Debug.Log($"[Space] station visit vendors: {vendors.Count} at {anchor.name} ({onFloor} on a floor)");
            return vendors.Count;
        }

        /// <summary>Keeps colliders near the pad (the docked point), ports, airlocks and PlayerSpawns, and along the straight
        /// walk path pad → airlock → spawn; destroys the rest. All maths in the copy's local space (same frame as the space
        /// copy, so <paramref name="padLocal"/> carries over); radii are converted with the final scale.</summary>
        static int PruneColliders(GameObject copy, Vector3 padLocal, SpaceFlightSettings s, float metersPerUnit, out int kept)
        {
            var dk = s.docking;
            var root = copy.transform;
            var points = new System.Collections.Generic.List<Vector3> { padLocal };
            var spawns = new System.Collections.Generic.List<Vector3>();
            var locks = new System.Collections.Generic.List<Vector3>();
            foreach (var t in copy.GetComponentsInChildren<Transform>(true))
            {
                string n = t.name;
                var lp = root.InverseTransformPoint(t.position);
                if (SpaceFlightMath.IsLandingPad(n, s) || SpaceFlightMath.IsDockPort(n, s)) points.Add(lp);
                else if (SpaceFlightMath.IsPlayerSpawn(n, s)) spawns.Add(lp);
                if (SpaceFlightMath.IsAirlock(n, s)) locks.Add(lp);
            }
            points.AddRange(spawns); points.AddRange(locks);
            var path = new System.Collections.Generic.List<(Vector3 a, Vector3 b)>();
            foreach (var a in locks) { path.Add((padLocal, a)); foreach (var sp in spawns) path.Add((a, sp)); }
            if (locks.Count == 0) foreach (var sp in spawns) path.Add((padLocal, sp));

            float r = dk.visitKeepRadius / metersPerUnit, pr = dk.visitPathRadius / metersPerUnit;
            float r2 = r * r, pr2 = pr * pr;
            var w2l = root.worldToLocalMatrix;
            int removed = 0; kept = 0;
            foreach (var col in copy.GetComponentsInChildren<Collider>(true))
            {
                if (!LocalBounds(col, w2l, out var b)) { kept++; continue; }   // unknown shape (terrain, wheel): keep
                bool keep = false;
                foreach (var p in points) if (b.SqrDistance(p) <= r2) { keep = true; break; }
                if (!keep)
                    foreach (var seg in path)
                    {
                        float len = Vector3.Distance(seg.a, seg.b);
                        int steps = Mathf.Clamp(Mathf.CeilToInt(len / Mathf.Max(0.001f, pr)), 1, 400);
                        for (int i = 0; i <= steps && !keep; i++)
                            if (b.SqrDistance(Vector3.Lerp(seg.a, seg.b, i / (float)steps)) <= pr2) keep = true;
                        if (keep) break;
                    }
                if (keep) kept++;
                else { Object.DestroyImmediate(col); removed++; }
            }
            return removed;
        }

        /// <summary>Axis-aligned bounds of a collider's shape in the copy's local space (works while inactive).</summary>
        static bool LocalBounds(Collider col, Matrix4x4 w2l, out Bounds result)
        {
            result = default;
            Bounds lb;
            switch (col)
            {
                case BoxCollider bc: lb = new Bounds(bc.center, bc.size); break;
                case SphereCollider sc: lb = new Bounds(sc.center, Vector3.one * sc.radius * 2f); break;
                case CapsuleCollider cc:
                {
                    var size = Vector3.one * cc.radius * 2f;
                    size[Mathf.Clamp(cc.direction, 0, 2)] = Mathf.Max(cc.height, cc.radius * 2f);
                    lb = new Bounds(cc.center, size); break;
                }
                case MeshCollider mc when mc.sharedMesh != null: lb = mc.sharedMesh.bounds; break;
                default: return false;
            }
            var m = w2l * col.transform.localToWorldMatrix;
            var c = lb.center; var e = lb.extents;
            bool first = true;
            for (int i = 0; i < 8; i++)
            {
                var corner = m.MultiplyPoint3x4(c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z));
                if (first) { result = new Bounds(corner, Vector3.zero); first = false; } else result.Encapsulate(corner);
            }
            return true;
        }

        static void AddMarker(Transform t, Color color)
        {
            var m = GameObject.CreatePrimitive(PrimitiveType.Cube);
            m.name = "Airlock Marker";
            Object.Destroy(m.GetComponent<Collider>());
            m.layer = t.gameObject.layer;
            m.transform.SetParent(t, false);
            m.transform.localPosition = Vector3.zero;
            m.transform.localRotation = Quaternion.identity;
            m.transform.localScale = new Vector3(1.4f, 2.4f, 0.12f);
            var r = m.GetComponent<Renderer>();
            var mpb = new MaterialPropertyBlock();
            mpb.SetColor("_BaseColor", color); mpb.SetColor("_Color", color);
            mpb.SetColor("_EmissionColor", color * 1.5f);
            r.SetPropertyBlock(mpb);
        }

        void MakeConsole(string label, Vector3 pos, Vector3 facing, Color color, int layer, StationAirlockInteractable.Action action)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = label;
            SceneManager.MoveGameObjectToScene(go, _scene);
            go.layer = layer;
            go.transform.SetPositionAndRotation(pos + Vector3.up * 0.3f, Quaternion.LookRotation(Vector3.ProjectOnPlane(facing, Vector3.up).sqrMagnitude > 1e-4f ? Vector3.ProjectOnPlane(facing, Vector3.up) : Vector3.forward, Vector3.up));
            go.transform.localScale = new Vector3(1.4f, 2.4f, 0.3f);
            var r = go.GetComponent<Renderer>();
            if (r != null)
            {
                var mpb = new MaterialPropertyBlock();
                mpb.SetColor("_BaseColor", color); mpb.SetColor("_Color", color);
                mpb.SetColor("_EmissionColor", color * 1.5f);
                r.SetPropertyBlock(mpb);
            }
            go.AddComponent<StationAirlockInteractable>().Init(this, action, label);
        }

        public string StationName => _stationName;
        public bool HasSpawn => _spawnCopy != null;

        public void GoInside()
        {
            var fpc = Player(); if (fpc == null) return;
            if (_spawnCopy != null) { fpc.Teleport(_spawnCopy.position + Vector3.up * 0.1f, _spawnCopy.rotation); Toast.Show($"Aboard {_stationName}.", 3f); }
            else Toast.Show($"{_stationName} has no PlayerSpawn yet, so you stay on the pad (station interior is a proposal).", 6f);
        }

        public void BackToPad()
        {
            var fpc = Player(); if (fpc == null || _padCopy == null) return;
            fpc.Teleport(_padCopy.position + Vector3.up * 1.1f, _padCopy.rotation);
        }

        bool _left;

        public void Leave(bool silent = false)
        {
            if (_left) return;
            _left = true;
            var fpc = Player();
            if (fpc != null) fpc.Teleport(_returnPos, _returnRot);
            if (Active == this) Active = null;
            if (_scene.IsValid() && _scene.isLoaded) SceneManager.UnloadSceneAsync(_scene);
            else Destroy(gameObject);
            if (!silent) Toast.Show("Back aboard the ship.", 3f);
        }

        void OnDestroy() { if (Active == this) Active = null; }

        void Update()
        {
            // Leaving the ship scene (load, death, travel) or losing the dock: drop the visit.
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Docking == null || d.Docking.DockedStation != _dock) Leave(silent: true);
        }
    }

    /// <summary>Clickable airlock / console in a station visit (runtime fallback).</summary>
    public sealed class StationAirlockInteractable : MonoBehaviour, IInteractable
    {
        public enum Action { EnterStation, ReturnToShip, BackToPad }
        SpaceStationVisit _visit;
        Action _action;
        string _label;

        public void Init(SpaceStationVisit visit, Action action, string label = null) { _visit = visit; _action = action; _label = label; }
        public Transform InteractionTransform => transform;
        public float GetPriority(in InteractionContext c) => _visit != null ? 2f : -1f;
        public float GetHoldDuration(in InteractionContext c) => _action == Action.ReturnToShip ? 0.5f : 0f;
        public string GetPrompt(in InteractionContext c)
        {
            if (_visit == null) return null;
            return _action switch
            {
                Action.EnterStation => _visit.HasSpawn ? $"Airlock: enter {_visit.StationName}" : $"Airlock: {_visit.StationName} (no PlayerSpawn yet)",
                Action.BackToPad => "Airlock: back to the landing pad",
                _ => "Return to Ship",
            };
        }
        public bool TryInteract(in InteractionContext c)
        {
            if (_visit == null) return false;
            switch (_action)
            {
                case Action.EnterStation: _visit.GoInside(); break;
                case Action.BackToPad: _visit.BackToPad(); break;
                default: _visit.Leave(); break;
            }
            return true;
        }
    }
}
