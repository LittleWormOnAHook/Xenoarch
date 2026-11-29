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

        Dictionary<Material, Entry> _byOriginal;
        Dictionary<Material, ScreenEntry> _screenByOriginal;

        void OnEnable() { _byOriginal = null; _screenByOriginal = null; }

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
            return null;
        }

        /// <summary>Clean-map material whose wear is driven by the shader's Wear Level slider. Null if none / Stock.</summary>
        public Material ResolveDynamic(Material original, Palette palette)
        {
            if (original == null || palette == Palette.Stock) return null;
            if (_byOriginal == null) Index();
            if (!_byOriginal.TryGetValue(original, out var e) || e.dynamic == null) return null;
            foreach (var d in e.dynamic) if (d.palette == palette && d.material != null) return d.material;
            return null;
        }

        public Material ResolveScreen(Material original, ScreenDetail detail)
        {
            if (original == null || detail == ScreenDetail.None) return null;
            if (_screenByOriginal == null) Index();
            if (!_screenByOriginal.TryGetValue(original, out var s)) return null;
            return detail == ScreenDetail.A ? s.detailA : detail == ScreenDetail.B ? s.detailB : s.detailC;
        }
    }
}
