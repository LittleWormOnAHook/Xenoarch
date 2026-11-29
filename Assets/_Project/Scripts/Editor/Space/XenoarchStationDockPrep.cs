using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DMI.Xenoarch.SpaceFlight;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Approved by Anthony (t481u): ADDS docking children to the space station prefabs (settings.stations.stationPrefabs)
    /// where they are missing. Never moves, rescales or removes anything.
    ///  - "Airlock": beside the LandingX pad, just in front of the nearest wall toward the station (clickable at runtime).
    ///  - "Port": on the side face (±X / ±Z) with the most clear space outward (sideways dock).
    ///  - "PlayerSpawn": a floor point inside (ceiling above, capsule clear), nearest the airlock.
    /// Idempotent: a prefab that already has one keeps it. Trigger: Temp/space_stationprep.trigger. Log: Logs/xenoarch_space_stationprep.txt.
    /// </summary>
    public static class XenoarchStationDockPrep
    {
        public const string Trigger = "Temp/space_stationprep.trigger";
        const string LogPath = "Logs/xenoarch_space_stationprep.txt";

        [MenuItem("Tools/Xenoarch/Space/Add Station Dock Objects (Airlock, Port, PlayerSpawn)")]
        public static void Run()
        {
            var log = new StringBuilder($"[Space] Station dock prep {System.DateTime.Now:yyyy-MM-dd HH:mm:ss}\n");
            var s = AssetDatabase.LoadAssetAtPath<SpaceFlightSettings>(XenoarchSpaceSetup.SettingsPath);
            if (s == null) { log.AppendLine("  ERROR no settings asset"); File.WriteAllText(LogPath, log.ToString()); return; }
            foreach (var prefab in s.stations.stationPrefabs)
            {
                if (prefab == null) continue;
                string path = AssetDatabase.GetAssetPath(prefab);
                try { Prep(path, s, log); }
                catch (System.Exception e) { log.AppendLine($"  ERROR {path}: {e}"); }
            }
            File.WriteAllText(LogPath, log.ToString());
            Debug.Log(log.ToString());
        }

        static void Prep(string path, SpaceFlightSettings s, StringBuilder log)
        {
            var root = PrefabUtility.LoadPrefabContents(path);
            bool changed = false;
            try
            {
                var rt = root.transform;
                var all = root.GetComponentsInChildren<Transform>(true);
                var pads = all.Where(t => SpaceFlightMath.IsLandingPad(t.name, s)).ToList();
                bool hasPort = all.Any(t => SpaceFlightMath.IsDockPort(t.name, s));
                bool hasSpawn = all.Any(t => SpaceFlightMath.IsPlayerSpawn(t.name, s));
                var airlocks = all.Where(t => SpaceFlightMath.IsAirlock(t.name, s)).ToList();
                var ps = root.scene.GetPhysicsScene();
                Physics.SyncTransforms();
                int colliders = root.GetComponentsInChildren<Collider>(true).Count(c => c.enabled && !c.isTrigger);
                var b = Bounds(root);
                var up = rt.up;
                log.AppendLine($"  {root.name}: pads {pads.Count}, port {hasPort}, spawn {hasSpawn}, airlocks {airlocks.Count}, solid colliders {colliders}, size {b.size}");
                var pad = pads.FirstOrDefault();
                int layer = pad != null ? pad.gameObject.layer : root.layer;

                // ---- Airlock beside the pad
                Transform airlock = airlocks.FirstOrDefault();
                if (airlock == null && pad != null)
                {
                    var toCentre = Vector3.ProjectOnPlane(b.center - pad.position, up);
                    var central = toCentre.sqrMagnitude > 0.01f ? toCentre.normalized : rt.forward;
                    var origin = pad.position + up * 1.6f;
                    log.AppendLine($"    pad {pad.name} local {rt.InverseTransformPoint(pad.position)}");
                    // 16 horizontal directions: nearest wall with floor in front of it; prefer the station-ward side on ties.
                    Vector3 pos = default, dir = central; string how = null; float bestScore = float.MaxValue;
                    float noFloorBest = float.MaxValue;
                    for (int k = 0; k < 16; k++)
                    {
                        var d = Quaternion.AngleAxis(k * 22.5f, up) * central;
                        if (!ps.Raycast(origin, d, out var hit, 120f, ~0, QueryTriggerInteraction.Ignore)) continue;
                        if (Mathf.Abs(Vector3.Dot(hit.normal, up)) > 0.5f || hit.distance < 2f) continue;
                        var cand = hit.point - d * 0.8f;
                        float score = hit.distance + (1f - Vector3.Dot(d, central)) * 5f;
                        bool floor = ps.Raycast(cand, -up, out var fh, 3.5f, ~0, QueryTriggerInteraction.Ignore);
                        if (floor && score < bestScore) { bestScore = score; pos = cand; dir = d; how = $"wall {hit.distance:0.#} m from the pad, floor {fh.distance:0.#} m below"; }
                        if (!floor && score < noFloorBest) noFloorBest = score;
                    }
                    if (how == null)
                    {
                        pos = pad.position + up * 1.3f + central * 5f; dir = central;
                        how = noFloorBest < float.MaxValue ? $"walls found only without floor in front (nearest {noFloorBest:0.#}); placed on the pad edge 5 m toward the station" : "no wall within 120 m; placed on the pad edge 5 m toward the station";
                    }
                    var go = new GameObject("Airlock");
                    go.layer = layer;
                    go.transform.SetParent(rt, true);
                    go.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(-dir, up));
                    var box = go.AddComponent<BoxCollider>();
                    box.isTrigger = true;   // click target only, never blocks walking
                    box.size = new Vector3(1.6f, 2.6f, 0.5f);
                    airlock = go.transform;
                    changed = true;
                    log.AppendLine($"    + Airlock local {rt.InverseTransformPoint(pos)} ({how}; facing the pad)");
                }

                // ---- Port on the clearest side face
                if (!hasPort)
                {
                    var dirs = new[] { rt.right, -rt.right, rt.forward, -rt.forward };
                    var buf = new Collider[1024];
                    float best = float.MaxValue; Vector3 bestPos = default, bestDir = default; string bestHow = null;
                    float reach = b.extents.magnitude + 100f;
                    foreach (var dir in dirs)
                    {
                        Vector3 surface = default; bool found = false;
                        var side = Vector3.Cross(up, dir).normalized;
                        float sideExt = Vector3.Scale(b.extents, Abs(side)).magnitude;
                        foreach (float hk in new[] { 0f, 0.1f, -0.1f, 0.2f, -0.2f, 0.3f, -0.3f })
                        {
                            foreach (float sk in new[] { 0f, 0.1f, -0.1f, 0.2f, -0.2f, 0.3f, -0.3f })
                            {
                                var o = b.center + up * (b.extents.y * hk * 2f) + side * (sideExt * sk * 2f) + dir * reach;
                                if (ps.Raycast(o, -dir, out var hit, reach * 2f, ~0, QueryTriggerInteraction.Ignore)) { surface = hit.point; found = true; break; }
                            }
                            if (found) break;
                        }
                        if (!found) surface = b.center + dir * Vector3.Scale(b.extents, Abs(dir)).magnitude;
                        // Approach corridor 40 x 40 x 80 m straight out from the face.
                        int blockers = ps.OverlapBox(surface + dir * 42f, new Vector3(20f, 20f, 40f), buf, Quaternion.LookRotation(dir, up), ~0, QueryTriggerInteraction.Ignore);
                        if (ps.Raycast(surface + dir * 1f, dir, out _, 300f, ~0, QueryTriggerInteraction.Ignore)) blockers += 500;   // something sits right in the approach line
                        float padPenalty = pad != null ? -Vector3.Distance(Vector3.ProjectOnPlane(surface - pad.position, up), Vector3.zero) * 0.01f : 0f;
                        float score = blockers * 100f + padPenalty;
                        if (score < best) { best = score; bestPos = surface + dir * 0.5f; bestDir = dir; bestHow = $"{(found ? "hull face" : "bounds face")}, {blockers} colliders in the approach space"; }
                        log.AppendLine($"      port candidate local dir {rt.InverseTransformDirection(dir)}: {(found ? "hull" : "bounds")} face, blockers {blockers}");
                    }
                    var go = new GameObject("Port");
                    go.layer = layer;
                    go.transform.SetParent(rt, true);
                    go.transform.SetPositionAndRotation(bestPos, Quaternion.LookRotation(bestDir, up));   // forward = outward
                    changed = true;
                    log.AppendLine($"    + Port local {rt.InverseTransformPoint(bestPos)} facing local {rt.InverseTransformDirection(bestDir)} ({bestHow})");
                }

                // ---- PlayerSpawn inside
                if (!hasSpawn)
                {
                    var target = airlock != null ? airlock.position : b.center;
                    var hits = new RaycastHit[32];
                    var buf = new Collider[8];
                    Vector3? bestP = null; float bestD = float.MaxValue;
                    int n = 40, cands = 0;
                    for (int ix = 0; ix <= n; ix++)
                    for (int iz = 0; iz <= n; iz++)
                    {
                        var xz = new Vector3(Mathf.Lerp(b.min.x, b.max.x, ix / (float)n), b.max.y + 2f, Mathf.Lerp(b.min.z, b.max.z, iz / (float)n));
                        int c = ps.Raycast(xz, Vector3.down, hits, b.size.y + 4f, ~0, QueryTriggerInteraction.Ignore);
                        for (int i = 0; i < c; i++)
                        {
                            var h = hits[i];
                            if (h.normal.y < 0.75f) continue;
                            var p = h.point;
                            if (!ps.Raycast(p + Vector3.up * 0.1f, Vector3.up, out var ceil, 8f, ~0, QueryTriggerInteraction.Ignore) || ceil.distance < 2.1f) continue;   // inside: ceiling 2.2-8 m up
                            if (ps.OverlapCapsule(p + Vector3.up * 0.45f, p + Vector3.up * 1.65f, 0.35f, buf, ~0, QueryTriggerInteraction.Ignore) > 0) continue;
                            float d = Vector3.Distance(p, target);
                            cands++;
                            if (d < bestD) { bestD = d; bestP = p; }
                        }
                    }
                    Vector3 sp; string how;
                    if (bestP.HasValue) { sp = bestP.Value + Vector3.up * 0.05f; how = $"floor under a ceiling, capsule clear, {bestD:0.#} m from the airlock; {cands} enclosed floor points found"; }
                    else if (pad != null) { sp = pad.position + up * 0.1f; how = "no enclosed floor found: on the landing pad"; }
                    else { sp = b.center; how = "fallback: bounds centre"; }
                    var go = new GameObject("PlayerSpawn");
                    go.layer = layer;
                    go.transform.SetParent(rt, true);
                    var face = airlock != null ? Vector3.ProjectOnPlane(sp - airlock.position, up) : rt.forward;
                    go.transform.SetPositionAndRotation(sp, Quaternion.LookRotation(face.sqrMagnitude > 0.01f ? face.normalized : rt.forward, up));
                    changed = true;
                    log.AppendLine($"    + PlayerSpawn local {rt.InverseTransformPoint(sp)} ({how})");
                }

                if (changed) { PrefabUtility.SaveAsPrefabAsset(root, path); log.AppendLine($"    saved {path}"); }
                else log.AppendLine("    nothing to add");
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

        static Bounds Bounds(GameObject go)
        {
            var rs = go.GetComponentsInChildren<Renderer>(true);
            if (rs.Length == 0) return new Bounds(go.transform.position, Vector3.one);
            var b = rs[0].bounds;
            foreach (var r in rs) b.Encapsulate(r.bounds);
            return b;
        }
    }
}
