using System;
using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// One lazily loaded slice of a <see cref="ShipSkinSet"/> (e.g. Ship_Navy_Heavy, Ship_Rust_Dynamic, Ship_Screen_A):
    /// original (vendor) material -> reworked variant. Lives under Resources/ShipSkins so a variant's textures are only
    /// pulled in when that palette / wear is actually requested, instead of every variant loading together with the set.
    /// Built by the Xenoarch/Ship Skins tools; data only.
    /// </summary>
    public sealed class ShipSkinBucket : ScriptableObject
    {
        [Serializable]
        public struct Item
        {
            public Material original;
            public Material material;
        }

        public List<Item> items = new List<Item>();

        Dictionary<Material, Material> _map;

        void OnEnable() { _map = null; }

        public Material Get(Material original)
        {
            if (original == null) return null;
            if (_map == null)
            {
                _map = new Dictionary<Material, Material>();
                foreach (var i in items) if (i.original != null && i.material != null) _map[i.original] = i.material;
            }
            return _map.TryGetValue(original, out var m) ? m : null;
        }
    }
}