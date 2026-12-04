using System;
using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Maps each stock (vendor) material used by a vehicle to its reworked variants: colour palette x wear level,
    /// plus optional display-screen materials with a full detail layer (Xenoarch/Lit Detail Full).
    /// Built by Xenoarch/Ship Skins/Build Ship Skin Set (editor) or the texture pipeline. Data only.
    /// </summary>
    [CreateAssetMenu(menuName = "Xenoarch/Ship Skin Set", fileName = "ShipSkinSet")]
    public sealed class ShipSkinSet : ScriptableObject
    {
        public enum Palette { Stock = 0, Navy = 1, Rust = 2, Olive = 3 }
        public enum Wear { Clean = 0, Light = 1, Medium = 2, Heavy = 3 }
        public enum ScreenDetail { None = 0, A = 1, B = 2, C = 3 }

        [Serializable]
        public sealed class Variant
        {
            public Palette palette;
            public Wear wear;
            public Material material;
        }

        [Serializable]
        public sealed class Entry
        {
            public Material original;
            public List<Variant> variants = new List<Variant>();
            [Tooltip("Per-palette materials on the Clean maps with the shader wear system on (Xenoarch/Lit Detail Full): wear is set by _XWearLevel 0-3.")]
            public List<DynamicVariant> dynamic = new List<DynamicVariant>();
        }

        [Serializable]
        public sealed class DynamicVariant
        {
            public Palette palette;
            public Material material;
        }

        [Serializable]
        public sealed class ScreenEntry
        {
            public Material original;
            public Material detailA;
            public Material detailB;
            public Material detailC;
        }

        [Tooltip("Which vehicle these clones belong to (Ship, Shuttle, Rover).")]
        public string vehicle = "Ship";
        public List<Entry> entries = new List<Entry>();
        public List<ScreenEntry> screens = new List<ScreenEntry>();

        [Tooltip("Resources folder holding this set's lazily loaded variant buckets (<vehicle>_<palette>_<wear>, <vehicle>_<palette>_Dynamic, <vehicle>_Screen_<A|B|C>). " +
                 "Empty = variants are referenced directly by the lists above (all load with the set).")]
        public string bucketFolder = "";

        Dictionary<Material, Entry> _byOriginal;
        Dictionary<Material, ScreenEntry> _screenByOriginal;
        Dictionary<Material, Material> _variantToOriginal;

        void OnEnable() { _byOriginal = null; _screenByOriginal = null; _variantToOriginal = null; }

        static readonly Dictionary<string, ShipSkinBucket> s_buckets = new Dictionary<string, ShipSkinBucket>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetBuckets() => s_buckets.Clear();

        /// <summary>Editor tooling: forget cached buckets / indexes after the set or its buckets were rebuilt.</summary>
        public void InvalidateCaches() { _byOriginal = null; _screenByOriginal = null; _variantToOriginal = null; s_buckets.Clear(); }

        ShipSkinBucket Bucket(string suffix)
        {
            if (string.IsNullOrEmpty(bucketFolder)) return null;
            string key = bucketFolder + "/" + vehicle + "_" + suffix;
            if (!s_buckets.TryGetValue(key, out var b))
            {
                b = Resources.Load<ShipSkinBucket>(key);
                s_buckets[key] = b;   // null is cached too: a missing bucket is not re-probed every Apply
            }
            return b;
        }

        /// <summary>
        /// The stock (vendor) material a skin variant (baked tier, dynamic or screen detail) was made from. Returns the material itself when it is
        /// already an original or is not part of this set. Lets the Skin Switcher find the originals again after a script reload in edit mode.
        /// </summary>
        public Material OriginalOf(Material m)
        {
            if (m == null) return null;
            if (_byOriginal == null) Index();
            if (_byOriginal.ContainsKey(m) || _screenByOriginal.ContainsKey(m)) return m;
            if (_variantToOriginal == null) BuildVariantIndex();
            return _variantToOriginal.TryGetValue(m, out var o) ? o : m;
        }

        void BuildVariantIndex()
        {
            var map = new Dictionary<Material, Material>();
            foreach (var e in entries)
            {
                if (e == null || e.original == null) continue;
                if (e.variants != null) foreach (var v in e.variants) if (v != null && v.material != null) map[v.material] = e.original;
                if (e.dynamic != null) foreach (var d in e.dynamic) if (d != null && d.material != null) map[d.material] = e.original;
            }
            foreach (var s in screens)
            {
                if (s == null || s.original == null) continue;
                if (s.detailA != null) map[s.detailA] = s.original;
                if (s.detailB != null) map[s.detailB] = s.original;
                if (s.detailC != null) map[s.detailC] = s.original;
            }
            if (!string.IsNullOrEmpty(bucketFolder))
            {
                foreach (Palette pal in Enum.GetValues(typeof(Palette)))
                {
                    if (pal == Palette.Stock) continue;
                    foreach (Wear w in Enum.GetValues(typeof(Wear))) AddBucket(map, Bucket(pal + "_" + w));
                    AddBucket(map, Bucket(pal + "_Dynamic"));
                }
                foreach (ScreenDetail d in Enum.GetValues(typeof(ScreenDetail)))
                    if (d != ScreenDetail.None) AddBucket(map, Bucket("Screen_" + d));
            }
            _variantToOriginal = map;
        }

        static void AddBucket(Dictionary<Material, Material> map, ShipSkinBucket b)
        {
            if (b == null) return;
            foreach (var i in b.items) if (i.material != null && i.original != null) map[i.material] = i.original;
        }
        void Index()
        {
            _byOriginal = new Dictionary<Material, Entry>();
            foreach (var e in entries) if (e != null && e.original != null) _byOriginal[e.original] = e;
            _screenByOriginal = new Dictionary<Material, ScreenEntry>();
            foreach (var s in screens) if (s != null && s.original != null) _screenByOriginal[s.original] = s;
        }

        /// <summary>Baked variant for (palette, wear); falls back Heavy -> Medium -> Light -> Clean. Null if none / Stock.</summary>
        public Material Resolve(Material original, Palette palette, Wear wear)
        {
            if (original == null || palette == Palette.Stock) return null;
            if (_byOriginal == null) Index();
            if (!_byOriginal.TryGetValue(original, out var e)) return null;
            for (int w = (int)wear; w >= 0; w--)
                foreach (var v in e.variants)
                    if (v.palette == palette && (int)v.wear == w && v.material != null) return v.material;
            if (!string.IsNullOrEmpty(bucketFolder))
                for (int w = (int)wear; w >= 0; w--)
                {
                    var m = Bucket(palette + "_" + (Wear)w)?.Get(original);
                    if (m != null) return m;
                }
            return null;
        }

        /// <summary>Clean-map material whose wear is driven by the shader's Wear Level slider. Null if none / Stock.</summary>
        public Material ResolveDynamic(Material original, Palette palette)
        {
            if (original == null || palette == Palette.Stock) return null;
            if (_byOriginal == null) Index();
            if (!_byOriginal.TryGetValue(original, out var e)) return null;
            if (e.dynamic != null)
                foreach (var d in e.dynamic) if (d.palette == palette && d.material != null) return d.material;
            return Bucket(palette + "_Dynamic")?.Get(original);
        }

        public Material ResolveScreen(Material original, ScreenDetail detail)
        {
            if (original == null || detail == ScreenDetail.None) return null;
            if (_screenByOriginal == null) Index();
            if (!_screenByOriginal.TryGetValue(original, out var s)) return null;
            var direct = detail == ScreenDetail.A ? s.detailA : detail == ScreenDetail.B ? s.detailB : s.detailC;
            return direct != null ? direct : Bucket("Screen_" + detail)?.Get(original);
        }
    }
}
