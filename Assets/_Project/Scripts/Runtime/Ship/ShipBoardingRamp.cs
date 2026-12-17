using System.Collections.Generic;
using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// t766: the Ramp console. Attached at runtime to the scene object named "Ramp" (placed next to the boarding ramp
    /// in Ship_Starter). Lowers / raises Mark_1_StandMode's Plate_Form_Ext_01 like a chest lid on a runtime hinge
    /// (<see cref="ShipRampHinge"/>). Only works while touched down on Tony's Moon; in space it reports
    /// "Locked in Space — Land to Open". Nothing is saved into the scene or the prefab.
    /// </summary>
    public sealed class ShipBoardingRamp : MonoBehaviour, IInteractable
    {
        public const string ConsoleName = "Ramp";
        public ShipRampHinge hinge;

        static bool s_hooked;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { s_hooked = false; ShipRampGeometry.ClearCache(); }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (!s_hooked) { SceneManager.sceneLoaded += (s, m) => Install(); s_hooked = true; }
            Install();
        }

        /// <summary>Find Plate_Form_Ext_01 and the "Ramp" console in the loaded scenes and wire them. Idempotent.</summary>
        public static void Install()
        {
            ShipRampGeometry.ClearCache();
            var plate = ShipRampGeometry.FindPlate();
            if (plate == null) return;
            var console = FindConsole(plate);
            var h = ShipRampHinge.Instance != null ? ShipRampHinge.Instance : ShipRampHinge.Create(plate, console);
            if (h == null) return;
            if (console != null)
            {
                var r = console.GetComponent<ShipBoardingRamp>();
                if (r == null) r = console.gameObject.AddComponent<ShipBoardingRamp>();
                r.hinge = h;
                Debug.Log($"[Xenoarch] Boarding ramp: console '{console.name}' bound to {plate.name} (hinge {h.Summary}).");
            }
            else
            {
                // No console in the scene (not placed / not saved): the plate itself answers E so the ramp still works.
                var r = plate.GetComponent<ShipBoardingRamp>();
                if (r == null) r = plate.gameObject.AddComponent<ShipBoardingRamp>();
                r.hinge = h;
                Debug.LogWarning($"[Xenoarch] Boarding ramp: no GameObject named '{ConsoleName}' in the loaded scenes; E on the ramp plate controls it instead.");
            }
            InteractableColliderBootstrap.FixAll();
        }

        static Transform FindConsole(Transform plate)
        {
            Transform best = null;
            float bestD = float.MaxValue;
            var stack = new List<Transform>(256);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                if (!sc.isLoaded) continue;
                foreach (var root in sc.GetRootGameObjects())
                {
                    stack.Clear();
                    root.GetComponentsInChildren(true, stack);
                    foreach (var t in stack)
                    {
                        if (!string.Equals(t.name.Trim(), ConsoleName, System.StringComparison.OrdinalIgnoreCase)) continue;
                        if (!t.gameObject.activeInHierarchy || t.IsChildOf(plate)) continue;
                        float d = (t.position - plate.position).sqrMagnitude + (sc == plate.gameObject.scene ? 0f : 1e8f);
                        if (d < bestD) { bestD = d; best = t; }
                    }
                }
            }
            return best;
        }

        public Transform InteractionTransform => transform;

        public float GetPriority(in InteractionContext c) => enabled && hinge != null ? 1f : -1f;

        public string GetPrompt(in InteractionContext c)
        {
            if (hinge == null) return "Ramp";
            if (hinge.Moving) return hinge.Opening ? "Ramp lowering…" : "Ramp raising…";
            if (!TonysMoonLanding.IsTouchedDown) return "Locked in Space — Land to Open";
            if (TonysMoonLanding.IsDescending) return "Ramp locked during takeoff";
            return hinge.IsOpen ? "Raise Ramp" : "Lower Ramp";
        }

        public float GetHoldDuration(in InteractionContext c) => 0f;

        public bool TryInteract(in InteractionContext c)
        {
            if (hinge == null || hinge.Moving) return false;
            if (!TonysMoonLanding.IsTouchedDown)
            {
                Toast.Show("Ramp locked in space — land to open.", 3f);
                return false;
            }
            if (TonysMoonLanding.IsDescending) { Toast.Show("Ramp locked during takeoff.", 3f); return false; }
            if (!hinge.IsOpen)
            {
                if (!TonysMoonLandedFrame.IsActive && !TonysMoonLandedFrame.Begin())
                {
                    Toast.Show("Surface link isn't ready — try again in a moment.", 3f);
                    return false;
                }
                hinge.Retarget();
                hinge.SetOpen(true);
                Toast.Show($"Lowering the ramp onto {TonysMoonApproach.ActiveBodyName}…", 3f);
            }
            else
            {
                hinge.SetOpen(false);
                Toast.Show("Raising the ramp…", 2.5f);
            }
            return true;
        }
    }

    /// <summary>
    /// Runtime hinge for Plate_Form_Ext_01: a pivot on the plate's inner top edge, the plate re-parented under it (closed
    /// pose kept exactly). Opening tilts the far edge down until its top surface reaches the landing-feet height; when a
    /// plain hinge would be steeper than the player can walk, the plate is also stretched along its length so the slope
    /// stays walkable. The BoxCollider moves with it. Static-batched plates get a moving visual clone.
    /// </summary>
    public sealed class ShipRampHinge : MonoBehaviour
    {
        public static ShipRampHinge Instance { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Instance = null; }

        public const float Seconds = 2.6f;
        public const float MaxWalkSlopeDeg = 40f;

        public Transform plate;
        public float openAngleDeg;
        public float openStretch = 1f;
        public float hingeY;
        public float feetY;
        public float plateLength;
        public float closedTopY;
        public float plateWidth = 5f;
        public float maxSlopeDeg = MaxWalkSlopeDeg;
        /// <summary>Top-surface point of the tip edge, in the plate's own local space.</summary>
        Vector3 _tipTopLocal;
        /// <summary>Tip top surface rests this far (m) above the collision ground (never buried).</summary>
        public const float TipClearance = 0.05f;
        bool _reported = true;

        public bool IsOpen => _target > 0.5f;
        public bool IsClosed => _t <= 0f && _target <= 0f;
        public bool Moving => !Mathf.Approximately(_t, _target);
        public bool Opening => _target > _t;
        public string Summary => $"angle {openAngleDeg:0.0}°, stretch {openStretch:0.000}, drop {hingeY - feetY:0.00} m, length {plateLength * openStretch:0.00} m";

        float _t, _target;
        float _sign = 1f;
        Quaternion _closedRot;
        Renderer[] _pistons;
        AudioSource _audio;

        public static ShipRampHinge Create(Transform plate, Transform console = null)
        {
            if (plate == null) return null;
            var ship = ShipRampGeometry.ShipOf(plate);
            if (ship == null || !ShipRampGeometry.TryFeet(ship, out var feet)) { Debug.LogWarning("[Xenoarch] Boarding ramp: landing feet not found."); return null; }
            var box = plate.GetComponent<BoxCollider>();
            Vector3 c, size;
            if (box != null) { c = box.center; size = box.size; }
            else
            {
                var mf = plate.GetComponent<MeshFilter>();
                var b = mf != null && mf.sharedMesh != null ? mf.sharedMesh.bounds : new Bounds(Vector3.zero, new Vector3(6f, 0.22f, 5f));
                c = b.center; size = b.size;
            }

            // t783: pinned. The hinge sits on the plate's open-walkway edge: Mark_1's ship-local -X side (the side the Ramp
            // console and the Up Console stand on, between the railing posts; the +Z edge carries the railing, red floor
            // stripe and crates). The ramp tips toward ship +X, so the player stands at the walkway gap, presses E and walks
            // straight down. (t776 hinged the -Z edge, ad23ae6 the +Z railing edge: both wrong.)
            var tipLocal = PinnedTipLocal(plate, ship);
            string pick = $"pinned to the open-walkway edge (ship-local {(HingeSideShipLocal.x < 0f ? "-X" : "+X")})";
            if (console != null)
            {
                var d = plate.InverseTransformPoint(console.position) - c;
                pick += $"; Ramp console at plate-local ({d.x:0.00}, {d.z:0.00})";
            }
            bool alongX = Mathf.Abs(tipLocal.x) > 0.5f;
            float spanLocal = alongX ? size.x : size.z;
            float widthLocal = alongX ? size.z : size.x;
            float spanScale = alongX ? Mathf.Abs(plate.lossyScale.x) : Mathf.Abs(plate.lossyScale.z);
            float widthScale = alongX ? Mathf.Abs(plate.lossyScale.z) : Mathf.Abs(plate.lossyScale.x);
            // Hinge = top edge on the side opposite the tip.
            var hingeLocal = c - tipLocal * (spanLocal * 0.5f) + new Vector3(0f, size.y * 0.5f, 0f);
            var go = new GameObject("[Ramp Hinge]");
            go.hideFlags = HideFlags.DontSave;
            var pivot = go.transform;
            pivot.SetParent(plate.parent, false);
            // Pivot frame: +Z = tip direction (horizontal in the plate's own frame), +Y = plate up, +X = hinge axis.
            pivot.SetPositionAndRotation(plate.TransformPoint(hingeLocal), plate.rotation * Quaternion.LookRotation(tipLocal, Vector3.up));
            pivot.localScale = Vector3.one;
            var h = go.AddComponent<ShipRampHinge>();
            h.plate = plate;
            h._closedRot = pivot.localRotation;
            h.hingeY = pivot.position.y;
            h.closedTopY = h.hingeY;
            h.feetY = feet.y;
            h.plateLength = Mathf.Abs(spanLocal * spanScale);
            h.plateWidth = Mathf.Abs(widthLocal * widthScale);
            h._tipTopLocal = c + tipLocal * (spanLocal * 0.5f) + new Vector3(0f, size.y * 0.5f, 0f);

            // Tip down: rotating about the pivot's +X tilts its +Z downward when the plate is upright.
            var tipDir = pivot.forward;
            var tilted = pivot.TransformDirection(Quaternion.AngleAxis(10f, Vector3.right) * Vector3.forward);
            h._sign = tilted.y < tipDir.y ? 1f : -1f;

            // t776: the first build bound an inactive look-alike ship (Mark_1_Fake) whose feet measured 4 mm below the
            // hinge, so the "ramp" opened 1.1°. A real boarding ramp drops metres: refuse to install a no-op hinge.
            if (h.hingeY - h.feetY < 1f)
            {
                Debug.LogWarning($"[Xenoarch] Boarding ramp: feet y {h.feetY:0.00} is not below the hinge y {h.hingeY:0.00} on '{ship.name}'; ramp not installed.");
                Destroy(go);
                return null;
            }
            float maxSlope = MaxWalkSlopeDeg;
            var fpc = Object.FindAnyObjectByType<DMI.Xenoarch.Player.FirstPersonController>();
            var cc = fpc != null ? fpc.GetComponent<CharacterController>() : null;
            if (cc != null) maxSlope = Mathf.Min(maxSlope, cc.slopeLimit - 10f);
            h.maxSlopeDeg = Mathf.Clamp(maxSlope, 15f, 60f);
            h.Solve(Mathf.Max(0.3f, h.hingeY - h.feetY - TipClearance));

            plate.SetParent(pivot, true);
            h.MakeMovableVisual();
            var pistons = new List<Renderer>(2);
            for (var t = pivot.parent; t != null && t.name.StartsWith("Cylinder"); t = t.parent)
            {
                var r = t.GetComponent<Renderer>();
                if (r != null) pistons.Add(r);
            }
            h._pistons = pistons.ToArray();
            h._audio = go.AddComponent<AudioSource>();
            h._audio.playOnAwake = false;
            h._audio.spatialBlend = 1f;
            h._audio.minDistance = 3f;
            h._audio.maxDistance = 40f;
            h._audio.clip = ServoClip();
            Instance = h;
            // Ship-local directions, for the log (ship +Z = forward, +X = right).
            var tipShip = ship.InverseTransformDirection(pivot.forward);
            string side = Mathf.Abs(tipShip.x) >= Mathf.Abs(tipShip.z)
                ? (tipShip.x >= 0f ? "toward the ship's RIGHT (+X)" : "toward the ship's LEFT (-X)")
                : (tipShip.z >= 0f ? "toward the ship's FRONT (+Z)" : "toward the ship's REAR (-Z)");
            Debug.Log($"[Xenoarch] Boarding ramp hinge: {pick}; ramp descends {side} (ship-local dir {tipShip.x:0.00}, {tipShip.z:0.00}). hinge y {h.hingeY:0.000}, feet y {h.feetY:0.000}, span {h.plateLength:0.00} m x {h.plateWidth:0.00} m, open {h.openAngleDeg:0.0}° stretch {h.openStretch:0.000} (walk limit {h.maxSlopeDeg:0}°).");
            return h;
        }

        /// <summary>t783: ship-local side of the plate that carries the hinge (the open walkway without a railing).</summary>
        public static readonly Vector3 HingeSideShipLocal = Vector3.left;

        /// <summary>Tip direction in the plate's own frame: the plate axis closest to ship-local -HingeSide (ship +X).</summary>
        static Vector3 PinnedTipLocal(Transform plate, Transform ship)
        {
            var w = ship != null ? ship.TransformDirection(-HingeSideShipLocal) : plate.parent != null ? plate.parent.TransformDirection(-HingeSideShipLocal) : -HingeSideShipLocal;
            var l = plate.InverseTransformDirection(w);
            l.y = 0f;
            if (l.sqrMagnitude < 1e-6f) return Vector3.right;
            return Mathf.Abs(l.x) >= Mathf.Abs(l.z) ? new Vector3(Mathf.Sign(l.x), 0f, 0f) : new Vector3(0f, 0f, Mathf.Sign(l.z));
        }

        /// <summary>Open angle / stretch that put the tip's top surface <paramref name="drop"/> metres under the hinge while
        /// staying within the walkable slope (a plain hinge when it fits, otherwise the max slope plus a lengthwise stretch).</summary>
        void Solve(float drop)
        {
            float len = Mathf.Max(0.1f, plateLength);
            float sinPure = drop / len;
            if (sinPure <= Mathf.Sin(maxSlopeDeg * Mathf.Deg2Rad))
            {
                openAngleDeg = Mathf.Asin(Mathf.Clamp01(sinPure)) * Mathf.Rad2Deg;
                openStretch = 1f;
            }
            else
            {
                openAngleDeg = maxSlopeDeg;
                openStretch = Mathf.Min(3f, drop / (len * Mathf.Sin(maxSlopeDeg * Mathf.Deg2Rad)));
            }
        }

        /// <summary>t778: just before lowering, measure the real collision ground at the tip (centre and both corners) and
        /// solve the angle/stretch so the tip's top surface ends TipClearance (5 cm) above the highest of those samples, never
        /// buried. Falls back to the landing-feet height when no collision patch covers the tip yet.</summary>
        public void Retarget()
        {
            if (!IsClosed) return;
            var up = TonysMoonLandedFrame.UpWorld;
            var rotW = (transform.parent != null ? transform.parent.rotation : Quaternion.identity) * _closedRot;
            var fwd = Vector3.ProjectOnPlane(rotW * Vector3.forward, up);
            if (fwd.sqrMagnitude < 1e-6f) return;
            fwd.Normalize();
            var right = Vector3.Cross(up, fwd);
            var hinge = transform.position;
            float ground = feetY;
            bool sampled = false;
            for (int it = 0; it < 4; it++)
            {
                float drop = Mathf.Max(0.3f, hingeY - (ground + TipClearance));
                Solve(drop);
                float reach = plateLength * openStretch * Mathf.Cos(openAngleDeg * Mathf.Deg2Rad);
                var tip = hinge + fwd * reach;
                float best = float.NegativeInfinity;
                int hits = 0;
                for (int k = -1; k <= 1; k++)
                {
                    if (TonysMoonLandedFrame.TryGroundHeight(tip + right * (k * plateWidth * 0.5f), out float gy)) { hits++; best = Mathf.Max(best, gy); }
                }
                if (hits == 0) break;
                sampled = true;
                bool settled = Mathf.Abs(best - ground) < 0.01f;
                ground = best;
                if (settled) break;
            }
            Solve(Mathf.Max(0.3f, hingeY - (ground + TipClearance)));
            Debug.Log($"[Xenoarch] Boarding ramp: tip ground {(sampled ? "sampled from the collision patch" : "NOT sampled (using landing-feet height)")} at y {ground:0.000} (feet y {feetY:0.000}); tip top will sit {TipClearance:0.00} m above it. Opening {openAngleDeg:0.0}°, stretch {openStretch:0.000}, length {plateLength * openStretch:0.00} m.");
        }

        /// <summary>After the swing: report the tip's real clearance over the collision ground and any gear contact.</summary>
        void ReportOpened()
        {
            PlanetaryPerfTelemetry.Marker("ramp finished opening");
            var tipW = plate.TransformPoint(_tipTopLocal);
            if (TonysMoonLandedFrame.TryGroundHeight(tipW, out float gy))
                Debug.Log($"[Xenoarch] Boarding ramp opened: tip top y {tipW.y:0.000}, collision ground y {gy:0.000}, clearance {tipW.y - gy:+0.000;-0.000} m (target +{TipClearance:0.00}).");
            else
                Debug.Log($"[Xenoarch] Boarding ramp opened: tip top y {tipW.y:0.000}; no collision patch under the tip to compare.");
            var box = plate.GetComponent<BoxCollider>();
            if (box == null) return;
            var ship = ShipRampGeometry.ShipOf(plate);
            var hits = Physics.OverlapBox(box.transform.TransformPoint(box.center), Vector3.Scale(box.size * 0.5f, box.transform.lossyScale) * 0.98f, box.transform.rotation, ~0, QueryTriggerInteraction.Ignore);
            foreach (var h in hits)
            {
                if (h == null || h == box || ship == null || !h.transform.IsChildOf(ship) || h.transform.IsChildOf(plate)) continue;
                if (h.name.StartsWith("Gear_")) Debug.LogWarning($"[Xenoarch] Boarding ramp: the lowered ramp overlaps landing gear '{h.name}'.");
            }
        }

        /// <summary>Static-batched meshes don't follow their transform: hide the batched renderer and draw a child clone.</summary>
        void MakeMovableVisual()
        {
            var mr = plate.GetComponent<MeshRenderer>();
            var mf = plate.GetComponent<MeshFilter>();
            if (mr == null || !mr.isPartOfStaticBatch) return;
            Mesh mesh = null;
#if UNITY_EDITOR
            var src = UnityEditor.PrefabUtility.GetCorrespondingObjectFromOriginalSource(mf);
            if (src != null && src.sharedMesh != null && !src.sharedMesh.name.StartsWith("Combined Mesh")) mesh = src.sharedMesh;
            if (mesh == null)
            {
                var path = UnityEditor.AssetDatabase.GUIDToAssetPath("f580a0bb69387ac4cabc5d806613234d");
                if (!string.IsNullOrEmpty(path))
                    foreach (var a in UnityEditor.AssetDatabase.LoadAllAssetsAtPath(path))
                        if (a is Mesh m && UnityEditor.AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m, out _, out long id) && id == 4300050) { mesh = m; break; }
            }
#endif
            if (mesh == null) mesh = BoxMesh(plate.GetComponent<BoxCollider>());
            var vis = new GameObject("Ramp Visual");
            vis.hideFlags = HideFlags.DontSave;
            vis.layer = plate.gameObject.layer;
            vis.transform.SetParent(plate, false);
            vis.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = vis.AddComponent<MeshRenderer>();
            r.sharedMaterials = mr.sharedMaterials;
            r.shadowCastingMode = mr.shadowCastingMode;
            r.receiveShadows = mr.receiveShadows;
            r.renderingLayerMask = mr.renderingLayerMask;
            mr.enabled = false;
            Debug.Log($"[Xenoarch] Boarding ramp: plate is static-batched; drawing a moving clone ({mesh.name}).");
        }

        static Mesh BoxMesh(BoxCollider box)
        {
            var tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var m = Object.Instantiate(tmp.GetComponent<MeshFilter>().sharedMesh);
            Object.Destroy(tmp);
            var c = box != null ? box.center : Vector3.zero;
            var s = box != null ? box.size : new Vector3(6f, 0.22f, 5f);
            var v = m.vertices;
            for (int i = 0; i < v.Length; i++) v[i] = c + Vector3.Scale(v[i], s);
            m.vertices = v;
            m.RecalculateBounds();
            m.name = "Ramp Box";
            return m;
        }

        static AudioClip ServoClip()
        {
            const int rate = 22050;
            int n = (int)(rate * Seconds);
            var data = new float[n];
            var rng = new System.Random(766);
            float lp = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)rate;
                float env = Mathf.Clamp01(t / 0.15f) * Mathf.Clamp01((Seconds - t) / 0.3f);
                lp += ((float)rng.NextDouble() * 2f - 1f - lp) * 0.08f;
                float hum = Mathf.Sin(2f * Mathf.PI * 62f * t) * 0.5f + Mathf.Sin(2f * Mathf.PI * 124f * t) * 0.2f;
                data[i] = (hum + lp * 0.6f) * 0.35f * env;
            }
            var clip = AudioClip.Create("Ramp Servo", n, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        public void SetOpen(bool open)
        {
            float target = open ? 1f : 0f;
            if (Mathf.Approximately(target, _target)) return;
            _target = target;
            _reported = !open;
            if (_audio != null && _audio.clip != null) _audio.Play();
            SetPistons(false);
            PlanetaryPerfTelemetry.Marker(open ? "ramp started opening" : "ramp started closing");
        }

        /// <summary>Snap shut (takeoff fallback).</summary>
        public void CloseNow()
        {
            _target = 0f; _t = 0f;
            Apply();
            SetPistons(true);
        }

        void SetPistons(bool on)
        {
            if (_pistons == null) return;
            foreach (var r in _pistons) if (r != null) r.enabled = on;
        }

        void Update()
        {
            if (!Moving) return;
            _t = Mathf.MoveTowards(_t, _target, Time.deltaTime / Seconds);
            Apply();
            if (!Moving && _t <= 0f) SetPistons(true);
            if (!Moving && _t >= 1f && !_reported) { _reported = true; ReportOpened(); }
        }

        void Apply()
        {
            float e = Mathf.SmoothStep(0f, 1f, _t);
            // Stretch late in the swing so the extension doesn't poke into the hull while the plate is near flat.
            float s = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.35f, 1f, _t));
            transform.localRotation = _closedRot * Quaternion.AngleAxis(_sign * openAngleDeg * e, Vector3.right);
            transform.localScale = new Vector3(1f, 1f, Mathf.Lerp(1f, openStretch, s));
        }

        void OnDestroy() { if (Instance == this) Instance = null; }
    }

    /// <summary>Read-only lookups on Mark_1_StandMode in the loaded scene.</summary>
    public static class ShipRampGeometry
    {
        public const string PlateName = "Plate_Form_Ext_01";
        public const string ShipName = "Mark_1_StandMode";
        static Transform s_plate;

        public static void ClearCache() { s_plate = null; }

        /// <summary>The walkable ship's boarding plate. Only ACTIVE plates count (t776: Ship_Starter also holds an inactive
        /// Mark_1_Fake copy whose plate was picked first); one under Mark_1_StandMode wins over any other Mark_1 copy.</summary>
        public static Transform FindPlate()
        {
            if (s_plate != null && s_plate.gameObject.activeInHierarchy) return s_plate;
            s_plate = null;
            Transform fallback = null;
            var list = new List<Transform>(1024);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                if (!sc.isLoaded) continue;
                foreach (var root in sc.GetRootGameObjects())
                {
                    if (!root.activeInHierarchy) continue;
                    list.Clear();
                    root.GetComponentsInChildren(false, list);
                    foreach (var t in list)
                    {
                        if (t.name != PlateName || !t.gameObject.activeInHierarchy) continue;
                        for (var p = t.parent; p != null; p = p.parent)
                        {
                            if (p.name == ShipName) { s_plate = t; return t; }
                            if (fallback == null && p.name.StartsWith("Mark_1")) fallback = t;
                        }
                    }
                }
            }
            s_plate = fallback;
            return s_plate;
        }

        /// <summary>Mark_1_StandMode above the plate (exact name first, then the outermost Mark_1* ancestor).</summary>
        public static Transform ShipOf(Transform plate)
        {
            if (plate == null) return null;
            Transform any = null;
            for (var p = plate.parent; p != null; p = p.parent)
            {
                if (p.name == ShipName) return p;
                if (p.name.StartsWith("Mark_1")) any = p;
            }
            return any != null ? any : plate.root;
        }

        public static Transform FindShip()
        {
            var plate = FindPlate();
            if (plate != null) return ShipOf(plate);
            var go = GameObject.Find(ShipName);
            return go != null ? go.transform : null;
        }

        /// <summary>Bottom-centre of every active landing-gear collider (Gear_*), in world space.</summary>
        public static int GearFeet(Transform ship, List<Vector3> feet)
        {
            feet.Clear();
            if (ship == null) return 0;
            foreach (var col in ship.GetComponentsInChildren<Collider>(false))
            {
                if (!col.name.StartsWith("Gear_") || !col.enabled || col.isTrigger) continue;
                var b = col.bounds;
                if (b.size.sqrMagnitude < 1e-6f) continue;
                feet.Add(new Vector3(b.center.x, b.min.y, b.center.z));
            }
            return feet.Count;
        }

        /// <summary>World point under the landing gear: XZ = centre of the gear colliders, Y = their lowest point.</summary>
        public static bool TryFeet(Transform ship, out Vector3 contact)
        {
            contact = Vector3.zero;
            if (ship == null) return false;
            float minY = float.MaxValue;
            Vector3 sum = Vector3.zero;
            int n = 0;
            foreach (var col in ship.GetComponentsInChildren<Collider>(false))
            {
                if (!col.name.StartsWith("Gear_") || !col.enabled || col.isTrigger) continue;
                var b = col.bounds;
                if (b.size.sqrMagnitude < 1e-6f) continue;
                minY = Mathf.Min(minY, b.min.y);
                sum += b.center;
                n++;
            }
            if (n == 0)
            {
                bool any = false;
                var all = new Bounds();
                foreach (var col in ship.GetComponentsInChildren<Collider>())
                {
                    if (!col.enabled || col.isTrigger) continue;
                    if (!any) { all = col.bounds; any = true; } else all.Encapsulate(col.bounds);
                }
                if (!any) return false;
                contact = new Vector3(all.center.x, all.min.y, all.center.z);
                return true;
            }
            var mid = sum / n;
            contact = new Vector3(mid.x, minY, mid.z);
            return true;
        }

        public static Bounds HullBounds(Transform ship)
        {
            bool any = false;
            var all = new Bounds(ship.position, Vector3.one);
            foreach (var r in ship.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                if (!any) { all = r.bounds; any = true; } else all.Encapsulate(r.bounds);
            }
            return all;
        }
    }
}
