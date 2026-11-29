using System;
using UnityEngine;

namespace DMI.Xenoarch.Galaxy
{
    /// <summary>References the Creepy Cat asteroid prefabs and density settings for the belt arrival view. Runtime only; never written into Ship_Starter.</summary>
    [CreateAssetMenu(menuName = "Xenoarch/Galaxy/Belt Field Profile", fileName = "BeltFieldProfile")]
    public sealed class BeltFieldProfile : ScriptableObject
    {
        public const string ResourcePath = "Galaxy/BeltFieldProfile";

        [Serializable]
        public sealed class Lod
        {
            public Mesh mesh;
            public Material material;
            [Min(1)] public int count = 80;
            public Vector2 scale = new Vector2(4f, 18f);
            public bool shadows;
        }

        [Tooltip("Bodies that show a dense tumbling field (the belt itself).")]
        public string[] denseBodyIds = { "body.sol.asteroid_belt" };
        [Tooltip("Named asteroids get a sparser field so the destination still reads.")]
        public string[] sparseBodyIds = { "body.sol.ceres", "body.sol.vesta", "body.sol.psyche" };
        public Lod[] lods;
        public float innerRadius = 80f;
        public float outerRadius = 420f;
        public float sparseScale = 0.45f;
        public float tumbleDegPerSec = 4f;
        [Min(1)] public int cap = 500;

        public int DensityFor(string bodyId)
        {
            if (string.IsNullOrEmpty(bodyId)) return 0;
            if (Contains(denseBodyIds, bodyId)) return 2;
            if (Contains(sparseBodyIds, bodyId)) return 1;
            return 0;
        }

        static bool Contains(string[] ids, string id)
        {
            if (ids == null) return false;
            for (int i = 0; i < ids.Length; i++) if (ids[i] == id) return true;
            return false;
        }
    }
}
