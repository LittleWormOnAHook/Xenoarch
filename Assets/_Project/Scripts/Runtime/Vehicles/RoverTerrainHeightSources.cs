using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.Vehicles
{
    /// <summary>
    /// Ground-height supplier for the rover's local wire map (Screen C of <see cref="RoverDisplays"/>). The map never knows how a
    /// planet stores its terrain: it asks the current source for heights, and only while rebuilding its mesh (about every 10 m),
    /// never per frame. To feed the map from another planet's real terrain later, implement this interface and call
    /// <see cref="RoverTerrainSources.Register"/>; nothing else changes.
    /// </summary>
    public interface IRoverTerrainHeightSource
    {
        /// <summary>True when this source can sample the terrain of <paramref name="body"/> / <paramref name="sceneName"/>. Checked when the scene changes.</summary>
        bool AppliesTo(CelestialBodyDefinition body, string sceneName);

        /// <summary>Start of one mesh rebuild: refresh any caches here. <paramref name="ignoreRoot"/> is the rover (skip its own colliders).</summary>
        void Begin(Vector3 center, float radius, Transform ignoreRoot);

        /// <summary>World-space ground height at (x, z), or NaN when unknown (the map substitutes the height under the rover). Called only between Begin and End.</summary>
        float Sample(float x, float z, float referenceY);

        /// <summary>End of the rebuild.</summary>
        void End();
    }

    /// <summary>Registry of <see cref="IRoverTerrainHeightSource"/> providers. The most recently registered source that applies wins; the Unity Terrain / raycast source is the fallback.</summary>
    public static class RoverTerrainSources
    {
        static readonly List<IRoverTerrainHeightSource> Sources = new List<IRoverTerrainHeightSource>(4);

        /// <summary>Unity Terrain (Digger terrain included), then a downward raycast (mesh / planet colliders), then unknown.</summary>
        public static readonly IRoverTerrainHeightSource Fallback = new UnityTerrainHeightSource();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Sources.Clear(); }

        public static void Register(IRoverTerrainHeightSource source)
        {
            if (source != null && !Sources.Contains(source)) Sources.Add(source);
        }

        public static void Unregister(IRoverTerrainHeightSource source) { Sources.Remove(source); }

        public static IRoverTerrainHeightSource Resolve(CelestialBodyDefinition body, string sceneName)
        {
            for (int i = Sources.Count - 1; i >= 0; i--)
                if (Sources[i].AppliesTo(body, sceneName)) return Sources[i];
            return Fallback;
        }
    }

    /// <summary>Default source: Unity Terrain heights where a terrain covers the point, else the highest non-rover collider under it, else NaN.</summary>
    public sealed class UnityTerrainHeightSource : IRoverTerrainHeightSource
    {
        readonly RaycastHit[] _hits = new RaycastHit[8];
        Terrain[] _terrains = System.Array.Empty<Terrain>();
        float _refreshAt = -1f;
        Transform _ignore;

        public bool AppliesTo(CelestialBodyDefinition body, string sceneName) => true;

        public void Begin(Vector3 center, float radius, Transform ignoreRoot)
        {
            _ignore = ignoreRoot;
            // Terrain.activeTerrains allocates a new array: refresh it only now and then, not on every rebuild.
            if (Time.unscaledTime >= _refreshAt) { _terrains = Terrain.activeTerrains; _refreshAt = Time.unscaledTime + 5f; }
        }

        public float Sample(float x, float z, float referenceY)
        {
            for (int i = 0; i < _terrains.Length; i++)
            {
                var t = _terrains[i];
                if (t == null || t.terrainData == null) continue;
                var tp = t.transform.position; var sz = t.terrainData.size;
                if (x >= tp.x && x <= tp.x + sz.x && z >= tp.z && z <= tp.z + sz.z)
                    return tp.y + t.SampleHeight(new Vector3(x, 0f, z));
            }
            int n = Physics.RaycastNonAlloc(new Vector3(x, referenceY + 300f, z), Vector3.down, _hits, 700f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float best = float.NegativeInfinity;
            for (int i = 0; i < n; i++)
            {
                var col = _hits[i].collider;
                if (col == null || (_ignore != null && col.transform.IsChildOf(_ignore))) continue;
                if (_hits[i].point.y > best) best = _hits[i].point.y;
            }
            return float.IsNegativeInfinity(best) ? float.NaN : best;
        }

        public void End() { _ignore = null; }
    }
}
