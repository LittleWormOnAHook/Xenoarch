using System.Collections.Generic;
using DMI.Xenoarch.Core;
using UnityEngine;

namespace DMI.Xenoarch.Excavation.Lidar
{
    /// <summary>What a LiDAR 6 return is made of (drives penetration and point colour). Phase 2 moves the numbers to a tunable asset.</summary>
    public enum LidarMaterial : byte { Air, Regolith, Sediment, Rock, Basalt, Ore, Ice, Void }

    /// <summary>Physical kind of a buried anomaly. The scanner never shows this to the player in Phase 1 (interpretation is separate).</summary>
    public enum LidarAnomalyKind : byte { Unknown, Artifact, Cache, Structure, Deposit, Cavity }

    /// <summary>One depth band of a sampled column; depths in metres below the CURRENT ground surface (dug ground already removed).</summary>
    public struct LidarBand { public float top, bottom; public LidarMaterial material; public float reflectivity, attenuation; }

    /// <summary>Reusable, allocation-free result of <see cref="ILidarSubsurface.SampleColumn"/>.</summary>
    public sealed class LidarColumn
    {
        public const int MaxBands = 8;
        public readonly LidarBand[] bands = new LidarBand[MaxBands];
        public int count;
        /// <summary>How far the current surface lies below the original (undug) surface here (m).</summary>
        public float dugDepth;
        public void Clear() { count = 0; dugDepth = 0f; }
        public void Add(float top, float bottom, LidarMaterial m)
        {
            top = Mathf.Max(0f, top);
            if (count >= MaxBands || bottom <= top) return;
            bands[count++] = new LidarBand { top = top, bottom = bottom, material = m, reflectivity = LidarMaterials.Reflectivity(m), attenuation = LidarMaterials.Attenuation(m) };
        }
        public LidarMaterial At(float depth)
        {
            for (int i = 0; i < count; i++) if (depth >= bands[i].top && depth < bands[i].bottom) return bands[i].material;
            return count > 0 ? bands[count - 1].material : LidarMaterial.Rock;
        }
        /// <summary>Summed attenuation (nepers) of the ground between the surface and a depth.</summary>
        public float AttenuationTo(float depth)
        {
            float a = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = bands[i].top, b = Mathf.Min(bands[i].bottom, depth);
                if (b > t) a += (b - t) * bands[i].attenuation;
            }
            return a;
        }
    }

    /// <summary>A buried object or void as it physically exists (detectability, not interpretation).</summary>
    public struct LidarAnomaly
    {
        public Vector3 position;     // world centre
        public Vector3 size;         // metres (x, height, z) in its own rotation
        public Quaternion rotation;
        [Tooltip("Physical detectability 0-1 before the ground in between is taken into account.")] public float strength;
        public LidarAnomalyKind kind;
        public int seed;
        public string id;
    }

    /// <summary>Phase 1 material constants (Phase 2: tunable asset in Studio).</summary>
    public static class LidarMaterials
    {
        public static float Reflectivity(LidarMaterial m)
        {
            switch (m) { case LidarMaterial.Regolith: return 0.45f; case LidarMaterial.Sediment: return 0.4f; case LidarMaterial.Rock: return 0.6f; case LidarMaterial.Basalt: return 0.7f; case LidarMaterial.Ore: return 0.85f; case LidarMaterial.Ice: return 0.3f; default: return 0f; }
        }
        /// <summary>Attenuation per metre of ground (higher = harder to see through).</summary>
        public static float Attenuation(LidarMaterial m)
        {
            switch (m) { case LidarMaterial.Regolith: return 0.12f; case LidarMaterial.Sediment: return 0.18f; case LidarMaterial.Rock: return 0.32f; case LidarMaterial.Basalt: return 0.45f; case LidarMaterial.Ore: return 0.7f; case LidarMaterial.Ice: return 0.08f; default: return 0f; }
        }
        public static string Name(LidarMaterial m)
        {
            switch (m) { case LidarMaterial.Regolith: return "Regolith"; case LidarMaterial.Sediment: return "Sediment"; case LidarMaterial.Rock: return "Rock"; case LidarMaterial.Basalt: return "Basalt"; case LidarMaterial.Ore: return "Dense mineral"; case LidarMaterial.Ice: return "Ice"; case LidarMaterial.Void: return "Void"; default: return "Air"; }
        }
        /// <summary>Material of a strata item id (StrataBand.itemId) by name.</summary>
        public static LidarMaterial FromItemId(string id)
        {
            if (string.IsNullOrEmpty(id)) return LidarMaterial.Sediment;
            id = id.ToLowerInvariant();
            if (id.Contains("regolith") || id.Contains("dust") || id.Contains("sand")) return LidarMaterial.Regolith;
            if (id.Contains("ice")) return LidarMaterial.Ice;
            if (id.Contains("ore") || id.Contains("iron") || id.Contains("gold") || id.Contains("plat") || id.Contains("metal") || id.Contains("copper") || id.Contains("titan")) return LidarMaterial.Ore;
            if (id.Contains("basalt")) return LidarMaterial.Basalt;
            if (id.Contains("rock") || id.Contains("stone") || id.Contains("granite")) return LidarMaterial.Rock;
            return LidarMaterial.Sediment;
        }
        public static int StableHash(string s)
        {
            unchecked { uint h = 2166136261u; if (s != null) foreach (char c in s) { h ^= c; h *= 16777619u; } return (int)h; }
        }
    }

    /// <summary>
    /// LiDAR 6 subsurface data source (11 Dec 2026). The scanner only talks to this interface, so the main game (ExcavationSite,
    /// BuriedArtifact, StrataProfile, ValuableSiteDirector) and experimental worlds (VoxelPatch test moon) plug in without the
    /// Runtime depending on them. Works anywhere on a landable surface; providers never announce dig sites.
    /// </summary>
    public interface ILidarSubsurface
    {
        /// <summary>Changes whenever the ground or the buried set changes (dig, add, recover).</summary>
        int Version { get; }
        /// <summary>Higher wins when several providers cover a point.</summary>
        int Priority { get; }
        string BodyId { get; }
        bool Covers(Vector3 worldPos);
        /// <summary>Local planet up at a world point.</summary>
        Vector3 Up(Vector3 worldPos);
        /// <summary>Fills the bands below a CURRENT ground surface point down to maxDepth. False = no data here.</summary>
        bool SampleColumn(Vector3 surfacePoint, Vector3 up, float maxDepth, LidarColumn column);
        /// <summary>Appends anomalies whose centre lies in the world AABB. Must not clear the list.</summary>
        void EnumerateAnomalies(Bounds worldBounds, List<LidarAnomaly> outList);
    }

    /// <summary>Future planetary intelligence hook (orbital surveys, contracts, research). Phase 1: stub that knows nothing.</summary>
    public interface IPlanetKnowledge
    {
        /// <summary>0 = no knowledge of this body, 1 = expert interpretation.</summary>
        float Interpretation(string bodyId);
        /// <summary>Whether the player can tell this kind of anomaly from natural geology on this body.</summary>
        bool Recognises(string bodyId, LidarAnomalyKind kind);
    }

    public static class PlanetKnowledge
    {
        sealed class None : IPlanetKnowledge
        {
            public float Interpretation(string bodyId) => 0f;
            public bool Recognises(string bodyId, LidarAnomalyKind kind) => false;
        }
        static IPlanetKnowledge _current;
        public static IPlanetKnowledge Current { get => _current ?? (_current = new None()); set => _current = value; }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void ResetStatics() => _current = null;
    }

    /// <summary>Providers register here (on enable / disable). The main-game provider is the always-on fallback.</summary>
    public static class LidarSubsurfaceRegistry
    {
        static readonly List<ILidarSubsurface> All = new List<ILidarSubsurface>();
        static ILidarSubsurface _fallback;
        public static ILidarSubsurface Fallback => _fallback ?? (_fallback = new MainGameLidarSubsurface());

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { All.Clear(); _fallback = null; }

        public static void Register(ILidarSubsurface p) { if (p != null && !All.Contains(p)) All.Add(p); }
        public static void Unregister(ILidarSubsurface p) { if (p != null) All.Remove(p); }

        public static ILidarSubsurface For(Vector3 worldPos)
        {
            ILidarSubsurface best = null;
            for (int i = 0; i < All.Count; i++)
            {
                var p = All[i];
                if (p == null || (p is Object o && o == null)) continue;
                if (!p.Covers(worldPos)) continue;
                if (best == null || p.Priority > best.Priority) best = p;
            }
            return best ?? Fallback;
        }
    }

    /// <summary>
    /// Main-game provider: strata from the body's StrataProfile (dug depth from the ExcavationSite under the point), buried finds
    /// from the BuriedArtifact registry (no per-scan FindObjectsByType) and uncollected valuable caches. Covers every surface.
    /// </summary>
    public sealed class MainGameLidarSubsurface : ILidarSubsurface
    {
        string _profileBody; DMI.Xenoarch.Materials.StrataProfile _profile;

        public int Version => BuriedArtifact.RegistryVersion * 31 + ExcavationSite.Active.Count;
        public int Priority => -1000;
        public string BodyId => XenoarchRuntime.Session?.Exploration?.Ship?.currentBodyId ?? "";
        public bool Covers(Vector3 worldPos) => true;
        public Vector3 Up(Vector3 worldPos) => DMI.Xenoarch.SpaceFlight.SeamlessSurface.Landed ? DMI.Xenoarch.SpaceFlight.SeamlessSurface.Up : Vector3.up;

        DMI.Xenoarch.Materials.StrataProfile Profile()
        {
            var s = XenoarchRuntime.Session;
            string body = BodyId;
            if (body == _profileBody) return _profile;
            _profileBody = body;
            _profile = s != null && s.Config != null ? DMI.Xenoarch.Materials.StrataProfile.For(s.Config.strata, body) : null;
            return _profile;
        }

        public bool SampleColumn(Vector3 surfacePoint, Vector3 up, float maxDepth, LidarColumn col)
        {
            col.Clear();
            float dug = 0f;
            var site = ExcavationSite.At(surfacePoint);
            if (site != null && site.Grid != null) { site.LayerAtPoint(surfacePoint, out float d, out _); dug = Mathf.Max(0f, d); }
            col.dugDepth = dug;
            var prof = Profile();
            float covered = 0f;
            if (prof != null && prof.bands != null && prof.bands.Count > 0)
            {
                foreach (var b in prof.bands)
                {
                    if (b == null) continue;
                    float t = b.minDepth - dug, bt = b.maxDepth - dug;
                    if (bt <= 0f || t >= maxDepth) continue;
                    if (t < covered) t = covered;
                    col.Add(t, Mathf.Min(bt, maxDepth + 1f), LidarMaterials.FromItemId(b.itemId));
                    covered = Mathf.Max(covered, bt);
                }
            }
            else
            {
                col.Add(0f - dug, 0.6f - dug, LidarMaterial.Regolith);
                col.Add(0.6f - dug, 2.4f - dug, LidarMaterial.Sediment);
                covered = 2.4f - dug;
            }
            if (covered < maxDepth) col.Add(Mathf.Max(0f, covered), maxDepth + 1f, LidarMaterial.Rock);
            return true;
        }

        public void EnumerateAnomalies(Bounds b, List<LidarAnomaly> list)
        {
            var all = BuriedArtifact.All;
            for (int i = 0; i < all.Count; i++)
            {
                var a = all[i];
                if (a == null || a.Definition == null) continue;
                var p = a.transform.position;
                if (!b.Contains(p)) continue;
                var e = BuriedArtifact.Extents(a.Definition) * a.transform.lossyScale.y;
                list.Add(new LidarAnomaly { position = p, size = e, rotation = a.transform.rotation, kind = LidarAnomalyKind.Artifact, id = a.Definition.Id,
                    seed = LidarMaterials.StableHash(a.name), strength = Mathf.Clamp01(0.55f + 0.4f * Mathf.Max(e.x, Mathf.Max(e.y, e.z))) });
            }
            var vd = DMI.Xenoarch.Valuables.ValuableSiteDirector.Instance;
            var s = XenoarchRuntime.Session;
            if (vd != null && s != null)
                foreach (var c in vd.Sites)
                {
                    if (s.Valuables != null && s.Valuables.IsCollected(c.id)) continue;
                    float ground = ExcavationSite.TerrainHeight(c.position) ?? c.position.y;
                    var p = new Vector3(c.position.x, ground - c.depth - 0.25f, c.position.z);
                    if (!b.Contains(p)) continue;
                    list.Add(new LidarAnomaly { position = p, size = new Vector3(0.6f, 0.5f, 0.5f), rotation = Quaternion.identity, kind = LidarAnomalyKind.Cache, id = c.id, seed = LidarMaterials.StableHash(c.id), strength = 0.7f });
                }
        }
    }
}
