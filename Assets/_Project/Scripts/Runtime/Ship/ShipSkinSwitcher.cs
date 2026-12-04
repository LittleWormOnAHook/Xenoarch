using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Swaps a vehicle's materials to a ShipSkinSet palette at runtime. Exterior renderers (path contains an exterior
    /// keyword and no interior keyword) get <see cref="exteriorWear"/>; everything else gets <see cref="interiorWear"/>.
    /// Only touches Renderer.sharedMaterials on this instance; remembers the originals so Stock restores them.
    /// Edit mode: the Apply button / context menu records Undo and marks the scene or prefab dirty so the change is saved, and the originals are found again
    /// from the skin set after a script reload (a fresh component used to forget them, which made Apply and Restore Stock do nothing).
    /// The per-renderer wear level (useShaderWear) is a property block and is not saved by Unity; set the material's own Wear Level in the Ship Material Profile for a saved value.
    /// </summary>
    public sealed class ShipSkinSwitcher : MonoBehaviour
    {
        public ShipSkinSet skinSet;
        public ShipSkinSet.Palette palette = ShipSkinSet.Palette.Navy;
        public ShipSkinSet.Wear exteriorWear = ShipSkinSet.Wear.Heavy;
        public ShipSkinSet.Wear interiorWear = ShipSkinSet.Wear.Light;
        [Tooltip("Use the Dynamic (Clean maps + shader wear) materials and drive the shader's Wear Level per renderer instead of the baked tiers.")]
        public bool useShaderWear = false;
        [Range(0f, 3f)] public float exteriorWearLevel = 3f;
        [Range(0f, 3f)] public float interiorWearLevel = 1f;
        public ShipSkinSet.ScreenDetail screenDetail = ShipSkinSet.ScreenDetail.None;
        [Tooltip("A renderer whose hierarchy path contains one of these counts as exterior...")]
        public string[] exteriorPathKeywords = { "Spaceship_Constellation_Body_1", "P_Ext_" };
        [Tooltip("...unless the path also contains one of these.")]
        public string[] interiorPathKeywords = { "Interior", "Cockpit", "Glass_Interior" };
        public bool applyOnEnable = true;

        readonly Dictionary<Renderer, Material[]> _originals = new Dictionary<Renderer, Material[]>();
        static readonly int WearLevelId = Shader.PropertyToID("_XWearLevel");
        MaterialPropertyBlock _mpb;

        void OnEnable() { if (applyOnEnable && Application.isPlaying) Apply(); }

        public void SetPalette(ShipSkinSet.Palette p) { palette = p; Apply(); }

        [ContextMenu("Apply")]
        public void Apply()
        {
            if (skinSet == null) return;
            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                if (!_originals.TryGetValue(r, out var orig)) { orig = OriginalsOf(r.sharedMaterials); _originals[r] = orig; }
                bool ext = IsExterior(r.transform);
                var wear = ext ? exteriorWear : interiorWear;
                var current = r.sharedMaterials;
                var mats = new Material[orig.Length];
                bool changed = current.Length != orig.Length;
                for (int i = 0; i < orig.Length; i++)
                {
                    var m = skinSet.ResolveScreen(orig[i], screenDetail)
                            ?? (useShaderWear ? skinSet.ResolveDynamic(orig[i], palette) : null)
                            ?? skinSet.Resolve(orig[i], palette, wear) ?? orig[i];
                    mats[i] = m;
                    if (!changed && current[i] != m) changed = true;
                }
                if (changed)
                {
#if UNITY_EDITOR
                    if (!Application.isPlaying) UnityEditor.Undo.RecordObject(r, "Apply Ship Skin");
#endif
                    r.sharedMaterials = mats;
#if UNITY_EDITOR
                    if (!Application.isPlaying) MarkDirty(r);
#endif
                }
                if (useShaderWear)
                {
                    // per-renderer wear level without duplicating materials (note: property blocks opt out of SRP batching)
                    _mpb ??= new MaterialPropertyBlock();
                    r.GetPropertyBlock(_mpb);
                    _mpb.SetFloat(WearLevelId, ext ? exteriorWearLevel : interiorWearLevel);
                    r.SetPropertyBlock(_mpb);
                }
                else if (r.HasPropertyBlock()) { r.SetPropertyBlock(null); }
            }
        }

        /// <summary>Stock materials for a renderer's current slots: through the skin set when it knows them, else unchanged.</summary>
        Material[] OriginalsOf(Material[] current)
        {
            if (skinSet == null) return current;
            var o = new Material[current.Length];
            for (int i = 0; i < current.Length; i++) o[i] = skinSet.OriginalOf(current[i]);
            return o;
        }

#if UNITY_EDITOR
        void MarkDirty(Renderer r)
        {
            UnityEditor.EditorUtility.SetDirty(r);
            if (UnityEditor.PrefabUtility.IsPartOfPrefabInstance(r)) UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(r);
            var sc = r.gameObject.scene;
            if (sc.IsValid() && sc.isLoaded && !UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(sc)) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(sc);
        }
#endif

        [ContextMenu("Restore Stock")]
        public void Restore()
        {
#if UNITY_EDITOR
            if (_originals.Count == 0 && !Application.isPlaying && skinSet != null)
            {
                // fresh component after a script reload: rebuild the originals from the skin set
                foreach (var r in GetComponentsInChildren<Renderer>(true))
                {
                    var cur = r.sharedMaterials; var orig = OriginalsOf(cur);
                    if (orig.Length == cur.Length && !System.Linq.Enumerable.SequenceEqual(cur, orig))
                    {
                        UnityEditor.Undo.RecordObject(r, "Restore Stock Ship Materials");
                        r.sharedMaterials = orig;
                        MarkDirty(r);
                    }
                    r.SetPropertyBlock(null);
                }
                return;
            }
#endif
            foreach (var kv in _originals) if (kv.Key != null) { kv.Key.sharedMaterials = kv.Value; kv.Key.SetPropertyBlock(null); }
            _originals.Clear();
        }

        bool IsExterior(Transform t)
        {
            var sb = new StringBuilder();
            for (var x = t; x != null && x != transform; x = x.parent) sb.Insert(0, "/" + x.name);
            string path = sb.ToString();
            bool ext = false;
            foreach (var k in exteriorPathKeywords) if (!string.IsNullOrEmpty(k) && path.Contains(k)) { ext = true; break; }
            if (!ext) return false;
            foreach (var k in interiorPathKeywords) if (!string.IsNullOrEmpty(k) && path.Contains(k)) return false;
            return true;
        }
    }
}
