using System;
using System.Collections;
using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.SpaceFlight;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.World
{
    /// <summary>
    /// Replays <see cref="WorldPersistence.Placed"/> entries (Anthony, 4 Dec 2026, t1029u/t1030u: anything left on any
    /// landable body stays there, like digging).
    /// - Seamless landable bodies (Tony's Moon today, future spherical bodies; they live inside Ship_Starter, no surface
    ///   scene): entries are keyed by body id and stored in the body's planet frame (PlanetaryLocalCollider.Frame) plus
    ///   height above the live surface. Restored objects are parented to the planet frame, so they move with the body.
    ///   Restore runs when that body's ground becomes ready (checked once a second, nothing per frame).
    /// - Real separate scenes (ship interior, legacy surface scenes): keyed by scene name, restored on scene load.
    /// Removed authored objects keep using WorldObjectId + WorldPersistence.MarkConsumed.
    /// </summary>
    public sealed class PlacedWorldDirector : MonoBehaviour
    {
        /// <summary>Builds the object for an entry (pose and parent are applied by the director). Return null to skip.</summary>
        public delegate GameObject Spawner(WorldPersistence.PlacedEntry entry);

        static readonly Dictionary<string, Spawner> Spawners = new Dictionary<string, Spawner>();
        static PlacedWorldDirector _instance;
        string _restoredBody;

        public static void Register(string kind, Spawner spawn) { if (!string.IsNullOrEmpty(kind) && spawn != null) Spawners[kind] = spawn; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _instance = null; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (_instance != null) return;
            var go = new GameObject("PlacedWorldDirector");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<PlacedWorldDirector>();
        }

        static WorldPersistence World => XenoarchRuntime.Session?.World;

        /// <summary>Seamless body whose ground is live now (id + collider with its planet frame and height source).</summary>
        public static bool TryBody(out string bodyId, out PlanetaryLocalCollider col)
        {
            bodyId = null; col = null;
            if (!SeamlessSurface.GroundReady) return false;
            var a = SeamlessSurface.Active;
            col = a?.Collider;
            bodyId = SeamlessSurface.Body?.Id;
            return col != null && col.Ready && col.Frame != null && col.Source != null && !string.IsNullOrEmpty(bodyId);
        }

        /// <summary>Records <paramref name="go"/> as left behind where it is now: body-keyed + planet-local on a seamless
        /// body (and parents it to the planet frame), else scene-keyed. Tags the object with the entry id.</summary>
        public static WorldPersistence.PlacedEntry PlaceHere(string kind, GameObject go, string payload, int count)
        {
            var w = World;
            if (w == null || go == null) return null;
            WorldPersistence.PlacedEntry e;
            if (TryBody(out var body, out var col))
            {
                var frame = col.Frame;
                e = w.Place(kind, body, null, frame.InverseTransformPoint(go.transform.position),
                    Quaternion.Inverse(frame.rotation) * go.transform.rotation, payload, count);
                e.bodyLocal = true;
                e.heightAboveSurface = (float)(math.length((double3)(float3)e.position) - col.Source.SampleSurfaceRadius(col.PlanetDirection(go.transform.position)));
                go.transform.SetParent(frame, true);
            }
            else
            {
                e = w.Place(kind, null, go.scene.name, go.transform.position, go.transform.rotation, payload, count);
            }
            PlacedWorldObject.Tag(go, e.id);
            return e;
        }

        void OnEnable() => SceneManager.sceneLoaded += OnLoaded;
        void OnDisable() => SceneManager.sceneLoaded -= OnLoaded;
        void OnLoaded(Scene s, LoadSceneMode m) { _restoredBody = null; ReplayScene(s); }
        IEnumerator Start()
        {
            ReplayScene(SceneManager.GetActiveScene());
            var wait = new WaitForSecondsRealtime(1f);
            while (true)
            {
                yield return wait;
                if (TryBody(out var body, out var col)) { if (_restoredBody != body) { _restoredBody = body; ReplayBody(body, col); } }
                else _restoredBody = null;   // left the surface: restore again on the next landing
            }
        }

        /// <summary>After a save load while already on a surface.</summary>
        public static void ReplayActive()
        {
            if (_instance == null) return;
            _instance._restoredBody = null;
            _instance.ReplayScene(SceneManager.GetActiveScene());
        }

        static HashSet<string> LiveIds()
        {
            var live = new HashSet<string>();
            foreach (var p in PlacedWorldObject.Live) if (p != null) live.Add(p.EntryId);
            return live;
        }

        void ReplayScene(Scene scene)
        {
            var w = World;
            if (w == null || !scene.IsValid()) return;
            var live = LiveIds();
            int n = 0;
            foreach (var e in w.Placed)
            {
                if (e.bodyLocal || e.scene != scene.name || live.Contains(e.id)) continue;
                if (!string.IsNullOrEmpty(e.bodyId)) continue;   // pre-body-keying entry (only written by the 4 Dec build): migrated in ReplayBody on landing
                var go = Spawn(e); if (go == null) continue;
                SceneManager.MoveGameObjectToScene(go, scene);
                go.transform.SetPositionAndRotation(e.position, e.rotation);
                n++;
            }
            if (n > 0) Debug.Log($"[Xenoarch] Restored {n} left-behind object(s) in scene {scene.name}");
        }

        void ReplayBody(string body, PlanetaryLocalCollider col)
        {
            var w = World;
            if (w == null) return;
            var frame = col.Frame;
            var live = LiveIds();
            int n = 0, migrated = 0;
            string activeScene = SceneManager.GetActiveScene().name;
            foreach (var e in w.Placed)
            {
                if (e.bodyId != body || live.Contains(e.id)) continue;
                if (!e.bodyLocal)
                {
                    // Migration (entries written before body keying, 4 Dec 2026): world pose in the shared scene -> planet frame.
                    if (e.scene != activeScene) continue;
                    var wp = e.position;
                    e.position = frame.InverseTransformPoint(wp);
                    e.rotation = Quaternion.Inverse(frame.rotation) * e.rotation;
                    e.heightAboveSurface = (float)(math.length((double3)(float3)e.position) - col.Source.SampleSurfaceRadius(col.PlanetDirection(wp)));
                    e.bodyLocal = true; e.scene = null; migrated++;
                }
                var go = Spawn(e); if (go == null) continue;
                double3 dir = math.normalizesafe((double3)(float3)e.position, new double3(0, 1, 0));
                double r = col.Source.SampleSurfaceRadius(dir) + e.heightAboveSurface;
                go.transform.SetParent(frame, false);
                go.transform.SetPositionAndRotation(frame.TransformPoint((Vector3)(float3)(dir * r)), frame.rotation * e.rotation);
                n++;
            }
            if (n > 0 || migrated > 0) Debug.Log($"[Xenoarch] Restored {n} left-behind object(s) on {body} ({migrated} migrated from scene keys)");
        }

        static GameObject Spawn(WorldPersistence.PlacedEntry e)
        {
            if (!Spawners.TryGetValue(e.kind, out var spawn)) return null;
            try
            {
                var go = spawn(e);
                if (go != null) PlacedWorldObject.Tag(go, e.id);
                return go;
            }
            catch (Exception ex) { Debug.LogException(ex); return null; }
        }
    }

    /// <summary>Marker on a restored / placed object: its WorldPersistence entry id.</summary>
    public sealed class PlacedWorldObject : MonoBehaviour
    {
        public static readonly HashSet<PlacedWorldObject> Live = new HashSet<PlacedWorldObject>();
        public string EntryId;
        // Tracked while the object exists (not only while enabled): a deactivated left-behind object must not be respawned as a duplicate.
        void OnEnable() => Live.Add(this);
        void OnDestroy() => Live.Remove(this);

        public static PlacedWorldObject Tag(GameObject go, string entryId)
        {
            if (!go.TryGetComponent<PlacedWorldObject>(out var p)) p = go.AddComponent<PlacedWorldObject>();   // not ??: fake null in the Editor
            p.EntryId = entryId;
            Live.Add(p);   // AddComponent on an inactive object does not run OnEnable
            return p;
        }
    }
}