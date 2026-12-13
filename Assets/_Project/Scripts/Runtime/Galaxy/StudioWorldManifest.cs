using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    [Serializable] public sealed class StudioBodyRecord
    {
        public string id, name, parentId, orbitParentId;
        public bool moon;
        public float orbitAU;
        public PlanetCreatorSettings settings;
    }
    [Serializable] public sealed class StudioSystemRecord
    {
        public string id, name, stellarClass;
        public Vector3 position;
    }
    [Serializable] public sealed class StudioWorldManifest
    {
        public List<StudioSystemRecord> systems = new List<StudioSystemRecord>();
        public List<StudioBodyRecord> bodies = new List<StudioBodyRecord>();
        public const string FileName = "XenoarchPlanetStudioDrafts.json";
        public static StudioWorldManifest Load()
        {
            string path = Path.Combine(Application.streamingAssetsPath, FileName);
            if (!File.Exists(path)) return null;
            try { return JsonUtility.FromJson<StudioWorldManifest>(File.ReadAllText(path)); }
            catch (Exception e) { Debug.LogWarning("Planet studio manifest could not be loaded: " + e.Message); return null; }
        }
    }
}
