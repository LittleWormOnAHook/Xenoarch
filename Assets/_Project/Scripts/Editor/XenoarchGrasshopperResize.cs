using System;
using System.IO;
using System.Linq;
using DMI.Xenoarch.Vehicles;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// t974u-t977u: set the Grasshopper root scale to (0.5, 0.5, 0.5), fit seat / eye height,
    /// chassis and DoorInside, and retune drive. Prefab asset only; never saves a scene.
    /// Trigger: Temp/xenoarch_grasshopper_resize.trigger  Log: Logs/xenoarch_grasshopper_resize.txt
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchGrasshopperResize
    {
        const string Trigger = "Temp/xenoarch_grasshopper_resize.trigger";
        const string LogFile = "Logs/xenoarch_grasshopper_resize.txt";
        const string GrasshopperGuid = "73a3d6dceb2a6f747b43ee02c5144d36";
        const string ProfilePath = "Assets/_Project/Resources/Vehicles/RoverPhysics_Grasshopper.asset";
        const float TargetScale = 0.5f;
        const float PlayerHeight = 1.8f;
        const float PlayerRadius = 0.3f;
        const float StandingEye = 1.62f;
        const float NaturalSeatedEye = 0.78f; // spacesuit hip-to-eye
        const float HelmetAboveEye = 0.16f;

        static XenoarchGrasshopperResize() => EditorApplication.update += Poll;

        static double _next;
        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 0.5;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
            if (!File.Exists(Trigger)) return;
            File.Delete(Trigger);
            try { Run(); }
            catch (Exception e) { Log("FAILED " + e); }
        }

        [MenuItem("Xenoarch/Setup/Rover: Resize Grasshopper 0.5 + Drive Tune", priority = 64)]
        public static void Run()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Log("abort: exit Play Mode first");
                return;
            }

            string path = AssetDatabase.GUIDToAssetPath(GrasshopperGuid);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                Log("abort: Grasshopper prefab not found for guid " + GrasshopperGuid);
                return;
            }

            GameObject contents = null;
            try
            {
                contents = PrefabUtility.LoadPrefabContents(path);
                var rv = contents.GetComponent<RoverVehicle>();
                if (rv == null) { Log("abort: no RoverVehicle on prefab root"); return; }

                var root = contents.transform;
                Log($"start: path {path}");
                Log($"before: root scale {V(root.localScale)} pos {V(root.localPosition)} seatedEye {rv.seatedEyeHeight:0.000} mass {rv.mass:0.##} accel {rv.acceleration:0.##} maxSpeed {rv.maxSpeed:0.##} m/s maxSteer {rv.maxSteer:0.##} highSpeedSteer {rv.highSpeedSteer:0.##} suspension {rv.suspension:0.###}");
                Measure("before", contents, rv);

                // Anthony chose (0.5, 0.5, 0.5). Keep it exact even if the cabin is tight.
                root.localScale = new Vector3(TargetScale, TargetScale, TargetScale);
                Physics.SyncTransforms();

                FitSeatAndEye(rv, root);
                rv.FitChassis();
                LowerDoorInside(rv, root);
                Physics.SyncTransforms();

                // Prefab inspector values (Play still reads the physics profile).
                rv.acceleration = 8.25f;
                rv.brakeDecel = 12f;
                rv.maxSpeed = 48f / 3.6f;     // 13.333 m/s
                rv.boostSpeed = 96f / 3.6f;   // 26.667 m/s
                rv.maxSteer = 39f;
                rv.highSpeedSteer = 9.4f;

                Log($"after scale applied: root scale {V(root.localScale)} seatedEye {rv.seatedEyeHeight:0.000}");
                Measure("after", contents, rv);

                PrefabUtility.SaveAsPrefabAsset(contents, path, out bool ok);
                Log($"prefab saved {ok}; scene NOT saved");
            }
            finally
            {
                if (contents != null) PrefabUtility.UnloadPrefabContents(contents);
            }

            TuneProfile();
            AssetDatabase.SaveAssets();
            Log("done");
        }

        static void TuneProfile()
        {
            var p = AssetDatabase.LoadAssetAtPath<RoverPhysicsProfile>(ProfilePath);
            if (p == null) { Log("profile: MISSING " + ProfilePath); return; }

            Log($"profile before: mass {p.mass:0.##} accel {p.acceleration:0.##} maxSpeedKph {p.maxSpeedKph:0.##} boostSpeedKph {p.boostSpeedKph:0.##} maxSteer {p.maxSteer:0.##} highSpeedSteer {p.highSpeedSteer:0.##} bodyScale {p.bodyScale:0.###} wheelScale {p.wheelScale:0.###} comDown {p.comDown:0.###} antiFlip {p.antiFlip:0.##} antiPitch {p.antiPitch:0.##} travel {p.travel:0.###} softTravel {p.softTravel:0.###} softSusp {p.softSuspension} extraDownforceG {p.extraDownforceG:0.###}");

            // bodyScale was 0.75 on a prefab already at 0.5, so Play was 0.375. Set 1 so Play matches the 0.5 root.
            Undo.RecordObject(p, "Tune Grasshopper rover physics");
            p.acceleration = 8.25f;          // +50% (mid of +40-60%) for small hills
            p.maxSpeedKph = 48f;             // +20%
            p.boostSpeedKph = 96f;           // +20%
            p.maxSteer = 39f;                // +18% of 33
            p.highSpeedSteer = 9.4f;         // +18% of 8
            p.bodyScale = 1f;
            // comDown 0.55 m stays: a low COM under the axle midpoint resists rollover at the new speed/steer.
            // antiFlip +19% (16 -> 19) adds a little uprighting margin for sharper turns.
            p.antiFlip = 19f;
            EditorUtility.SetDirty(p);

            Log($"profile after:  mass {p.mass:0.##} (unchanged) accel {p.acceleration:0.##} maxSpeedKph {p.maxSpeedKph:0.##} boostSpeedKph {p.boostSpeedKph:0.##} maxSteer {p.maxSteer:0.##} highSpeedSteer {p.highSpeedSteer:0.##} bodyScale {p.bodyScale:0.###} wheelScale {p.wheelScale:0.###} comDown {p.comDown:0.###} (unchanged) antiFlip {p.antiFlip:0.##} antiPitch {p.antiPitch:0.##} (unchanged) softTravel {p.softTravel:0.###} (unchanged, world metres)");
            Log("profile note: motorTorque = mass * acceleration * wheelRadius / wheels, so force (and hill climb) follows acceleration and does not need a separate radius compensation. Wheel world radius will rise with bodyScale 0.75 -> 1 (prefab stays 0.5).");
        }

        static void FitSeatAndEye(RoverVehicle rv, Transform root)
        {
            if (rv.seat == null) { Log("seat: MISSING marker"); return; }

            Bounds chairB = rv.driverChair != null
                ? BoundsOf(rv.driverChair)
                : new Bounds(rv.seat.position, Vector3.one * 0.4f);

            // Sitting surface: lower portion of the chair mesh (seat pan, not the backrest top).
            float cushionLift = Mathf.Clamp(chairB.size.y * 0.32f, 0.10f, 0.50f);
            float cushionY = chairB.min.y + cushionLift;
            var old = rv.seat.position;
            var xz = rv.driverChair != null ? new Vector3(chairB.center.x, 0f, chairB.center.z) : new Vector3(old.x, 0f, old.z);
            rv.seat.position = new Vector3(xz.x, cushionY, xz.z);

            float floorY = FloorAt(rv, root, rv.seat.position, cushionY);
            float roofY = RoofAt(rv, root, new Vector3(rv.seat.position.x, cushionY + 0.04f, rv.seat.position.z), cushionY + 3f);
            float aboveCushion = roofY - cushionY;
            float naturalHead = NaturalSeatedEye + HelmetAboveEye;
            float eye;
            string fit;
            if (aboveCushion >= naturalHead + 0.08f)
            {
                eye = NaturalSeatedEye;
                fit = "natural";
            }
            else
            {
                eye = Mathf.Max(0.35f, aboveCushion - HelmetAboveEye - 0.05f);
                fit = aboveCushion < PlayerRadius * 2f + 0.2f ? "TOO TIGHT" : "crouched to clear the roof";
            }
            float oldEye = rv.seatedEyeHeight;
            rv.seatedEyeHeight = eye;
            float headTop = cushionY + eye + HelmetAboveEye;
            Log($"seat: marker {V(old)} -> {V(rv.seat.position)} (cushion lift {cushionLift:0.000} from chair min); chair size {V(chairB.size)} chair y {chairB.min.y:0.000}..{chairB.max.y:0.000}");
            Log($"seat: floorY {floorY:0.000} roofY {roofY:0.000} cushion->roof {aboveCushion:0.000} m; seatedEye {oldEye:0.000} -> {eye:0.000} ({fit}); head top {headTop:0.000} (clearance {roofY - headTop:0.000} m); hips at cushion, eyes {eye:0.000} m above seat");
        }

        static void LowerDoorInside(RoverVehicle rv, Transform root)
        {
            if (rv.doorInside == null) { Log("door: MISSING DoorInside"); return; }
            var di = rv.doorInside.position;
            float fy = rv.FloorBelow(di + Vector3.up * 0.9f, float.NaN, 4f);
            if (float.IsNaN(fy))
            {
                fy = FloorAt(rv, root, di, di.y);
                Log($"door: FloorBelow missed; fallback floor {fy:0.000}");
            }
            var next = new Vector3(di.x, fy, di.z);
            rv.doorInside.position = next;
            Log($"door: DoorInside {V(di)} -> {V(next)} (drop {di.y - fy:0.000} m); root-local {V(root.InverseTransformPoint(next))}");
        }

        static void Measure(string tag, GameObject inst, RoverVehicle rv)
        {
            var tr = inst.transform;
            Physics.SyncTransforms();

            var rends = inst.GetComponentsInChildren<Renderer>(true)
                .Where(r => r != null && !(r is ParticleSystemRenderer) && !(r is TrailRenderer) && !(r is LineRenderer))
                .ToArray();
            Bounds body = BoundsOf(rends);
            Log($"{tag}: body size {V(body.size)} min {V(body.min)} max {V(body.max)} lossyScale {V(tr.lossyScale)}");

            float wheelR = 0f; int wn = 0;
            if (rv.wheels != null)
            {
                foreach (var w in rv.wheels)
                {
                    if (w == null || w.collider == null) continue;
                    var s = w.collider.transform.lossyScale;
                    float sc = Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z), 1e-4f);
                    float wr = w.collider.radius * sc;
                    wheelR += wr; wn++;
                    float wy = w.collider.transform.position.y;
                    Log($"{tag}: wheel {(w.front ? "front" : "rear")} radius {wr:0.000} (col r {w.collider.radius:0.000} x scale {sc:0.000}) y {wy:0.000} suspDist {w.collider.suspensionDistance:0.000}");
                }
            }
            if (wn > 0) Log($"{tag}: avg wheel radius {wheelR / wn:0.000} m; axle mid y ~ see wheels");

            if (rv.chassis != null)
            {
                var b = rv.chassis;
                var worldSize = Vector3.Scale(b.size, b.transform.lossyScale);
                var worldCentre = b.transform.TransformPoint(b.center);
                Log($"{tag}: chassis world size {V(worldSize)} centre {V(worldCentre)} enabled {b.enabled}");
            }

            if (rv.com != null)
                Log($"{tag}: COM marker {V(rv.com.position)} root-local {V(tr.InverseTransformPoint(rv.com.position))}");

            if (rv.seat != null)
            {
                var s = rv.seat.position;
                float floorY = FloorAt(rv, tr, s, s.y);
                float roofY = RoofAt(rv, tr, new Vector3(s.x, floorY + 0.05f, s.z), floorY + 8f);
                float cabin = roofY - floorY;
                float headTop = s.y + rv.seatedEyeHeight + HelmetAboveEye;
                Log($"{tag}: seat marker {V(s)} floorY {floorY:0.000} roofY {roofY:0.000} cabin floor->roof {cabin:0.000} m; seated eye y {s.y + rv.seatedEyeHeight:0.000} head top {headTop:0.000} roof clearance {roofY - headTop:0.000}");
                Log($"{tag}: player capsule {PlayerHeight:0.00} m x r {PlayerRadius:0.00}, standing eye {StandingEye:0.00}; standing does {(cabin + 0.001f >= PlayerHeight ? "FIT" : "NOT FIT")} this cabin ({cabin:0.00} vs {PlayerHeight:0.00})");
            }

            if (rv.doorInside != null)
            {
                var di = rv.doorInside.position;
                Vector3 fwd = Forward(rv, tr);
                Vector3 right = Vector3.Cross(Vector3.up, fwd);
                float fy = FloorAt(rv, tr, di, di.y);
                float roof = RoofAt(rv, tr, new Vector3(di.x, fy + 0.05f, di.z), fy + 8f);
                float h = roof - fy;
                var mid = new Vector3(di.x, fy + Mathf.Clamp(h * 0.5f, 0.3f, 1.2f), di.z);
                float a = Cast(rv, tr, mid, -right, 5f, out var lw);
                float b = Cast(rv, tr, mid, right, 5f, out var rw);
                float width = a + b;
                bool standFitsH = h + 0.001f >= PlayerHeight;
                bool standFitsW = width + 0.001f >= PlayerRadius * 2f + 0.05f;
                Log($"{tag}: doorway at DoorInside {V(di)} floor {fy:0.000} height {h:0.000} m width {width:0.000} m (L {a:0.00} {lw} / R {b:0.00} {rw}); standing capsule {(standFitsH && standFitsW ? "FITS" : "does NOT FIT")} (need h {PlayerHeight:0.00} w {PlayerRadius * 2f:0.00})");
                if (rv.door != null)
                {
                    var db = BoundsOf(rv.door);
                    Log($"{tag}: door renderer size {V(db.size)} min {V(db.min)} max {V(db.max)}");
                }
            }

            Log($"{tag}: player standing eye {StandingEye:0.00}; rover seatedEyeHeight {rv.seatedEyeHeight:0.000}");
        }

        static Vector3 Forward(RoverVehicle rv, Transform tr)
        {
            Vector3 fwd = rv.rig != null ? rv.rig.forward : tr.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-6f) fwd = tr.forward;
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

        static float Cast(RoverVehicle rv, Transform root, Vector3 origin, Vector3 dir, float max, out string what)
        {
            what = "none";
            float best = max;
            foreach (var h in Physics.RaycastAll(origin, dir, max, ~0, QueryTriggerInteraction.Ignore))
            {
                if (!Mine(rv, root, h.collider) || h.distance >= best) continue;
                best = h.distance;
                what = h.collider.transform.name;
            }
            return best;
        }

        static float FloorAt(RoverVehicle rv, Transform root, Vector3 p, float fallback)
        {
            float y = rv.FloorBelow(p + Vector3.up * 0.9f, float.NaN, 4f);
            if (!float.IsNaN(y)) return y;
            float d = Cast(rv, root, p + Vector3.up * 0.9f, Vector3.down, 4f, out _);
            return d < 4f ? p.y + 0.9f - d : fallback;
        }

        static float RoofAt(RoverVehicle rv, Transform root, Vector3 from, float fallbackY)
        {
            float d = Cast(rv, root, from, Vector3.up, Mathf.Max(0.2f, fallbackY - from.y), out _);
            float max = Mathf.Max(0.2f, fallbackY - from.y);
            return d < max ? from.y + d : fallbackY;
        }

        static Bounds BoundsOf(Transform t) => BoundsOf(t.GetComponentsInChildren<Renderer>(true));

        static Bounds BoundsOf(Renderer[] rs)
        {
            bool any = false;
            var b = new Bounds();
            foreach (var r in rs)
            {
                if (r == null || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            return any ? b : new Bounds(Vector3.zero, Vector3.zero);
        }

        static string V(Vector3 v) => $"({v.x:0.000}, {v.y:0.000}, {v.z:0.000})";

        static void Log(string s)
        {
            Debug.Log("[Xenoarch] Grasshopper resize: " + s);
            try
            {
                Directory.CreateDirectory("Logs");
                File.AppendAllText(LogFile, $"{DateTime.Now:HH:mm:ss} {s}{Environment.NewLine}");
            }
            catch { }
        }
    }
}