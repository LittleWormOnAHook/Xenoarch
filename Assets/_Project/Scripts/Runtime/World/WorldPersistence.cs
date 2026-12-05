using System;
using System.Collections.Generic;
using DMI.Xenoarch.Save;
using UnityEngine;

namespace DMI.Xenoarch.World
{
    /// <summary>
    /// Player-caused changes to authored/generated world content, keyed by stable world-object ids.
    /// Phase 1A: "consumed" objects (picked-up items) never respawn. Later phases add site/excavation state sections
    /// alongside this rather than inside scene objects.
    /// </summary>
    public sealed class WorldPersistence : ISaveSection
    {
        [Serializable]
        sealed class Data { public List<string> consumed = new List<string>(); public List<PlacedEntry> placed = new List<PlacedEntry>(); }

        /// <summary>Something the player left behind on a landable body (Anthony, 4 Dec 2026, t1029u): replayed on scene
        /// load like excavation, keyed by surface scene + body id. Older saves have no list = nothing placed.</summary>
        [Serializable]
        public sealed class PlacedEntry
        {
            public string id;        // "pl.<guid>"
            public string kind;      // spawner key, e.g. "fuelCrate", "droppedItem"
            public string bodyId;
            public string scene;     // separate-scene key (ship interior etc.); ignored when bodyLocal
            [Tooltip("True: keyed by bodyId on a seamless landable body; position/rotation are planet-frame local.")] public bool bodyLocal;
            public Vector3 position; // planet-frame local when bodyLocal, else scene world
            public float heightAboveSurface; // bodyLocal: re-seated on the live surface height on restore
            public Quaternion rotation = Quaternion.identity;
            public string payload;   // small kind-specific string (item id, instance id)
            public int count;
        }

        readonly List<PlacedEntry> _placed = new List<PlacedEntry>();
        public IReadOnlyList<PlacedEntry> Placed => _placed;

        /// <summary>Low-level: records a left-behind object. Prefer PlacedWorldDirector.PlaceHere (chooses body vs scene keying).</summary>
        public PlacedEntry Place(string kind, string bodyId, string scene, Vector3 position, Quaternion rotation, string payload, int count)
        {
            var e = new PlacedEntry { id = "pl." + Guid.NewGuid().ToString("N"), kind = kind, bodyId = bodyId, scene = scene,
                position = position, rotation = rotation, payload = payload, count = count };
            _placed.Add(e);
            return e;
        }

        public PlacedEntry FindPlaced(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var e in _placed) if (e.id == id) return e;
            return null;
        }

        public void SetPlacedCount(string id, int count) { var e = FindPlaced(id); if (e != null) e.count = count; }

        /// <summary>The object was taken / used up: forget it.</summary>
        public bool Unplace(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            return _placed.RemoveAll(e => e.id == id) > 0;
        }

        readonly HashSet<string> _consumed = new HashSet<string>();
        public string Key { get; }
        public int RestoreOrder { get; }
        public event Action<string> Consumed;

        public WorldPersistence(string key, int restoreOrder) { Key = key; RestoreOrder = restoreOrder; }

        public bool IsConsumed(string worldId) => !string.IsNullOrEmpty(worldId) && _consumed.Contains(worldId);

        /// <summary>Returns false if it was already consumed (callers must then not grant rewards again).</summary>
        public bool MarkConsumed(string worldId)
        {
            if (string.IsNullOrEmpty(worldId) || !_consumed.Add(worldId)) return false;
            Consumed?.Invoke(worldId);
            return true;
        }

        public int ConsumedCount => _consumed.Count;

        public string CaptureJson()
        {
            var d = new Data();
            d.consumed.AddRange(_consumed);
            d.consumed.Sort(StringComparer.Ordinal);
            d.placed.AddRange(_placed);
            return JsonUtility.ToJson(d);
        }

        public void RestoreJson(string json)
        {
            _consumed.Clear();
            var d = JsonUtility.FromJson<Data>(json);
            if (d?.consumed != null) foreach (var id in d.consumed) if (!string.IsNullOrEmpty(id)) _consumed.Add(id);
            _placed.Clear();
            if (d?.placed != null) foreach (var e in d.placed) if (e != null && !string.IsNullOrEmpty(e.id) && !string.IsNullOrEmpty(e.kind)) _placed.Add(e);
        }

        public void ResetToNewGame() { _consumed.Clear(); _placed.Clear(); }
    }
}
