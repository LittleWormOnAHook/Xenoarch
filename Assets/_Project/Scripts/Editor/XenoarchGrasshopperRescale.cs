using System;
using System.IO;
using System.Linq;
using DMI.Xenoarch.Vehicles;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Dec 4 rover resize: set the Grasshopper prefab root scale (default 0.25, was 0.5) so the rover suits the 1.8 m player, and
    /// re-fit everything that is in world metres rather than relative to the model: seat / seated eye, chassis box, light ranges,
    /// the rear entry zone depth, the DoorOutside gap, the prefab chase fields, and the physics profile (suspension travel,
    /// COM drop, follow-cam distances). The [Rover Rig] child scales with the root on purpose (its markers, chassis box and wheel
    /// colliders are rig-local), so no rig change is needed. Prefab asset + profile asset only; never saves a scene; never touches
    /// materials, screens or the RoverDisplays component (they are preserved because the current prefab file is loaded and re-saved).
    /// Trigger: Temp/xenoarch_grasshopper_rescale.trigger (optional text = target root scale)  Log: Logs/xenoarch_grasshopper_rescale.txt
    /// Idempotent: a prefab already at the target scale is left alone (measure only).
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchGrasshopperRescale
    {
        const string Trigger = "Temp/xenoarch_grasshopper_rescale.trigger";
        const string LogFile = "Logs/xenoarch_grasshopper_rescale.txt";
        const string GrasshopperGuid = "73a3d6dceb2a6f747b43ee02c5144d36";
        const string ProfilePath = "Assets/_Project/Resources/Vehicles/RoverPhysics_Grasshopper.asset";
        const float DefaultTarget = 0.25f;
        const float PlayerHeight = 1.8f;
        const float PlayerRadius = 0.3f;
        const float StandingEye = 1.62f;
        const float NaturalSeatedEye = 0.78f;
        const float HelmetAboveEye = 0.16f;

        static XenoarchGrasshopperRescale() => EditorApplication.update += Poll;

        static double _next;
        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 0.5;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
            if (!File.Exists(Trigger)) return;
            string arg = "";
            try { arg = File.ReadAllText(Trigger).Trim(); } catch { }
            File.Delete(Trigger);
            float target = DefaultTarget;
            if (!string.IsNullOrEmpty(arg) && float.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) && t > 0.02f && t < 5f) target = t;
            try { Run(target); }
            catch (Exception e) { Log("FAILED " + e); }
        }

        [MenuItem("Xenoarch/Setup/Rover: Rescale Grasshopper (0.25) + Refit", priority = 65)]
        static void RunMenu() => Run(DefaultTarget);

        static void Run(float target)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { Log("abort: exit Play Mode first"); return; }
            string path = AssetDatabase.GUIDToAssetPath(GrasshopperGuid);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) { Log("abort: Grasshopper prefab not found for guid " + GrasshopperGuid); return; }

            GameObject contents = null;
            try
            {
                contents = PrefabUtility.LoadPrefabContents(path);
                var rv = contents.GetComponent<RoverVehicle>();
                if (rv == null) { Log("abort: no RoverVehicle on prefab root"); return; }
                var root = contents.transform;
                float cur = root.localScale.x;
                float ratio = target / Mathf.Max(1e-4f, cur);
                Log($"start: {path}; root scale {cur:0.####} -> {target:0.####} (ratio {ratio:0.####})");
                Measure("before", contents, rv);
                if (Mathf.Abs(ratio - 1f) < 1e-3f)
                {
                    Log("prefab already at the target scale: nothing changed");
                    return;
                }

                // Capture the rig-world values that must keep their WORLD size before the scale changes.
                Vector3 fwd = Forward(rv, root);
                root.localScale = new Vector3(target, target, target);
                Physics.SyncTransforms();

                // Door outside marker: keep the 1.1 m world gap from the end of the door (it shrank with the scale).
                if (rv.doorOutside != null)
                {
                    var before = rv.doorOutside.position;
                    rv.doorOutside.position = before - fwd * (1.1f * (1f - ratio));
                    Log($"doorOutside {V(before)} -> {V(rv.doorOutside.position)} (keeps the 1.1 m gap to the door)");
                }

                // Rear entry trigger zone: keep a 2.5 m world depth starting at the door plane.
                var zone = rv.rig != null ? rv.rig.Find("RearEntryZone") : null;
                var zb = zone != null ? zone.GetComponent<BoxCollider>() : null;
                if (zone != null && zb != null)
                {
                    float lossyZ = Mathf.Abs(zone.lossyScale.z);
                    float oldDepth = 2.5f * ratio;                        // what it is now, in world metres
                    var f = zone.forward;
                    zone.position += f * (oldDepth * 0.5f) - f * 1.25f;   // near plane stays on the door plane, centre 1.25 m behind it
                    var sz = zb.size; sz.z = 2.5f / Mathf.Max(1e-4f, lossyZ); zb.size = sz;
                    Log($"rearEntryZone: world depth {oldDepth:0.00} -> 2.50 m, centre {V(zone.position)}");
                }

                rv.chaseDistance *= ratio; rv.chaseHeight *= ratio; rv.suspension *= ratio;   // before FitChassis (it reads suspension)
                FitSeatAndEye(rv, root);
                rv.FitChassis();
                Physics.SyncTransforms();

                int lights = 0;
                foreach (var l in contents.GetComponentsInChildren<Light>(true)) { float was = l.range; l.range = was * ratio; lights++; Log($"light '{l.name}' range {was:0.##} -> {l.range:0.##}"); }

                // Prefab inspector fields (Play reads the physics profile; these are the fallbacks).
                Log($"prefab fields: chaseDistance {rv.chaseDistance:0.##} chaseHeight {rv.chaseHeight:0.##} suspension {rv.suspension:0.###} seatedEye {rv.seatedEyeHeight:0.###}; {lights} light(s) rescaled");
                Measure("after", contents, rv);

                PrefabUtility.SaveAsPrefabAsset(contents, path, out bool ok);
                Log($"prefab saved {ok}; scene NOT saved");
                if (ok) TuneProfile(ratio);
            }
            finally
            {
                if (contents != null) PrefabUtility.UnloadPrefabContents(contents);
            }
            AssetDatabase.SaveAssets();
            Log("done");
        }

        static void TuneProfile(float r)
        {
            var p = AssetDatabase.LoadAssetAtPath<RoverPhysicsProfile>(ProfilePath);
            if (p == null) { Log("profile: MISSING " + ProfilePath); return; }
            Log($"profile before: bodyScale {p.bodyScale:0.###} softTravel {p.softTravel:0.###} travel {p.travel:0.###} comDown {p.comDown:0.###} comForeAft {p.comForeAft:0.###} mass {p.mass:0.##} chase near/mid/far {p.chaseDistanceNear:0.#}/{p.chaseDistanceMid:0.#}/{p.chaseDistanceFar:0.#} heights {p.chaseHeightNear:0.#}/{p.chaseHeightMid:0.#}/{p.chaseHeightFar:0.#}");
            Undo.RecordObject(p, "Rescale Grasshopper rover physics");
            p.softTravel *= r; p.travel *= r;              // suspension travel in world metres: same fraction of the (smaller) wheel
            p.comDown *= r; p.comForeAft *= r;             // COM drop below the axle midpoint stays proportional to the wheel radius
            p.chaseDistanceNear *= r; p.chaseDistanceMid *= r; p.chaseDistanceFar *= r;
            p.chaseHeightNear *= r; p.chaseHeightMid *= r; p.chaseHeightFar *= r;
            p.bodyScale = 1f;                              // runtime multiplier on top of the new prefab scale (range 0.1 - 3)
            // Mass, spring rate, speeds, acceleration and steering are kept on purpose: mass 2800 kg is a believable crewed rover at this size,
            // damper is derived from the spring and sprung mass, wheel torque follows wheel radius (mass x accel x radius), speeds are gameplay m/s.
            EditorUtility.SetDirty(p);
            Log($"profile after:  bodyScale {p.bodyScale:0.###} softTravel {p.softTravel:0.###} travel {p.travel:0.###} comDown {p.comDown:0.###} chase near/mid/far {p.chaseDistanceNear:0.#}/{p.chaseDistanceMid:0.#}/{p.chaseDistanceFar:0.#} heights {p.chaseHeightNear:0.#}/{p.chaseHeightMid:0.#}/{p.chaseHeightFar:0.#}");
        }

        static void FitSeatAndEye(RoverVehicle rv, Transform root)
        {
            if (rv.seat == null) { Log("seat: MISSING marker"); return; }
            Bounds chairB = rv.driverChair != null ? BoundsOf(rv.driverChair) : new Bounds(rv.seat.position, Vector3.one * 0.4f);
            float cushionLift = Mathf.Clamp(chairB.size.y * 0.32f, 0.10f, 0.50f);
            float cushionY = chairB.min.y + cushionLift;
            var old = rv.seat.position;
            var xz = rv.driverChair != null ? new Vector3(chairB.center.x, 0f, chairB.center.z) : new Vector3(old.x, 0f, old.z);
            rv.seat.position = new Vector3(xz.x, cushionY, xz.z);

            float floorY = FloorAt(rv, root, rv.seat.position, cushionY);
            float roofY = RoofAt(rv, root, new Vector3(rv.seat.position.x, cushionY + 0.04f, rv.seat.position.z), cushionY + 4f);
            float aboveCushion = roofY - cushionY;
            float naturalHead = NaturalSeatedEye + HelmetAboveEye;
            float eye; string fit;
            if (aboveCushion >= naturalHead + 0.08f) { eye = NaturalSeatedEye; fit = "natural"; }
            else
            {
                eye = Mathf.Max(0.35f, aboveCushion - HelmetAboveEye - 0.05f);
                fit = aboveCushion < PlayerRadius * 2f + 0.2f ? "TOO TIGHT" : "crouched to clear the roof";
            }
            float oldEye = rv.seatedEyeHeight;
            rv.seatedEyeHeight = eye;
            Log($"seat: marker {V(old)} -> {V(rv.seat.position)}; chair size {V(chairB.size)}; floorY {floorY:0.000} roofY {roofY:0.000} cushion->roof {aboveCushion:0.000} m (probe cap 4 m); seatedEye {oldEye:0.000} -> {eye:0.000} ({fit}); head clearance {roofY - (cushionY + eye + HelmetAboveEye):0.000} m");
        }

        static void Measure(string tag, GameObject inst, RoverVehicle rv)
        {
            var tr = inst.transform;
            Physics.SyncTransforms();
            var rends = inst.GetComponentsInChildren<Renderer>(true)
                .Where(r => r != null && !(r is ParticleSystemRenderer) && !(r is TrailRenderer) && !(r is LineRenderer)).ToArray();
            Bounds body = BoundsOf(rends);
            Log($"{tag}: root scale {tr.localScale.x:0.###}; overall size W x H x L {V(new Vector3(body.size.x, body.size.y, body.size.z))} (x = width, y = height, z = length at yaw 0); player capsule {PlayerHeight:0.00} x r {PlayerRadius:0.00}");

            float groundY = float.MaxValue, wheelR = 0f; int wn = 0;
            foreach (var w in rv.wheels)
            {
                if (w == null || w.collider == null) continue;
                float sc = Mathf.Max(Mathf.Abs(w.collider.transform.lossyScale.x), Mathf.Abs(w.collider.transform.lossyScale.y), Mathf.Abs(w.collider.transform.lossyScale.z), 1e-4f);
                wheelR += w.collider.radius * sc; wn++;
                if (w.visual != null)
                    foreach (var r in w.visual.GetComponentsInChildren<Renderer>(true)) groundY = Mathf.Min(groundY, TightBounds(r).min.y);
            }
            if (groundY == float.MaxValue) groundY = body.min.y;
            if (wn > 0) Log($"{tag}: wheel radius {wheelR / wn:0.000} m (diameter {2f * wheelR / wn:0.000}); tyre-tread ground y {groundY:0.000}");

            if (rv.chassis != null)
            {
                var b = rv.chassis; var ws = Vector3.Scale(b.size, b.transform.lossyScale);
                Log($"{tag}: chassis box world size {V(ws)} (W x H x L), bottom above ground {(b.transform.TransformPoint(b.center).y - Mathf.Abs(ws.y) * 0.5f - groundY):0.000} m");
            }
            if (rv.door != null)
            {
                var db = BoundsOf(rv.door);
                Log($"{tag}: door leaf closed size {V(db.size)}; sill above ground {db.min.y - groundY:0.000} m, door top above ground {db.max.y - groundY:0.000} m");
            }
            if (rv.doorInside != null) Log($"{tag}: DoorInside floor above ground {rv.doorInside.position.y - groundY:0.000} m");
            if (rv.seat != null)
            {
                var s = rv.seat.position;
                Log($"{tag}: seat cushion above ground {s.y - groundY:0.000} m; seatedEyeHeight {rv.seatedEyeHeight:0.000} (eye above ground {s.y + rv.seatedEyeHeight - groundY:0.000} m); standing eye {StandingEye:0.00}");
            }
        }

        static Vector3 Forward(RoverVehicle rv, Transform tr)
        {
            Vector3 fwd = rv.rig != null ? rv.rig.forward : tr.forward;
            fwd.y = 0f;
            return fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.forward;
        }

        static bool Mine(RoverVehicle rv, Transform root, Collider c)
        {
            if (c == null || c.isTrigger || !c.transform.IsChildOf(root)) return false;
            if (rv.rig != null && c.transform.IsChildOf(rv.rig)) return false;
            if (rv.door != null && c.transform.IsChildOf(rv.door)) return false;
            return true;
        }

        static float Cast(RoverVehicle rv, Transform root, Vector3 origin, Vector3 dir, float max)
        {
            float best = max;
            foreach (var h in Physics.RaycastAll(origin, dir, max, ~0, QueryTriggerInteraction.Ignore))
                if (Mine(rv, root, h.collider) && h.distance < best) best = h.distance;
            return best;
        }

        static float FloorAt(RoverVehicle rv, Transform root, Vector3 p, float fallback)
        {
            float y = rv.FloorBelow(p + Vector3.up * 0.9f, float.NaN, 4f);
            if (!float.IsNaN(y)) return y;
            float d = Cast(rv, root, p + Vector3.up * 0.9f, Vector3.down, 4f);
            return d < 4f ? p.y + 0.9f - d : fallback;
        }

        static float RoofAt(RoverVehicle rv, Transform root, Vector3 from, float fallbackY)
        {
            float max = Mathf.Max(0.2f, fallbackY - from.y);
            float d = Cast(rv, root, from, Vector3.up, max);
            return d < max ? from.y + d : fallbackY;
        }

        static Bounds TightBounds(Renderer r)
        {
            var mf = r != null ? r.GetComponent<MeshFilter>() : null;
            var mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null || !mesh.isReadable) return r != null ? r.bounds : new Bounds();
            var m = mf.transform.localToWorldMatrix; var vs = mesh.vertices;
            if (vs.Length == 0) return r.bounds;
            var lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue); var hi = -lo;
            for (int i = 0; i < vs.Length; i++) { var v = m.MultiplyPoint3x4(vs[i]); lo = Vector3.Min(lo, v); hi = Vector3.Max(hi, v); }
            var b = new Bounds(); b.SetMinMax(lo, hi); return b;
        }

        static Bounds BoundsOf(Transform t) => BoundsOf(t.GetComponentsInChildren<Renderer>(true));

        static Bounds BoundsOf(Renderer[] rs)
        {
            bool any = false; var b = new Bounds();
            foreach (var r in rs)
            {
                if (r == null || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            return any ? b : new Bounds(Vector3.zero, Vector3.zero);
        }

        static string V(Vector3 v) => $"({v.x:0.000}, {v.y:0.000}, {v.z:0.000})";

        static void Log(string s)
        {
            Debug.Log("[Xenoarch] Grasshopper rescale: " + s);
            try { Directory.CreateDirectory("Logs"); File.AppendAllText(LogFile, $"{DateTime.Now:HH:mm:ss} {s}{Environment.NewLine}"); }
            catch { }
        }
    }
}
