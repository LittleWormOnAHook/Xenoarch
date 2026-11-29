using System;
using DMI.Xenoarch.Excavation;
using UnityEngine;

namespace DMI.Xenoarch.Player
{
    /// <summary>One held visual and its grip pose. Upgrade variants share an item id and differ by Mk range.</summary>
    [Serializable]
    public sealed class HeldToolEntry
    {
        [Tooltip("Inventory item id, e.g. item.tool.handheld_scanner.")]
        public string itemId;
        [Tooltip("Lowest upgrade Mk (1-4) this prefab is used from.")]
        public int mkFrom = 1;
        [Tooltip("Highest Mk this prefab is used through. 0 means no upper cap (this row and every higher Mk).")]
        public int mkThrough;
        public GameObject prefab;
        [Tooltip("Local position on HandSlot_R. Edit these on this asset in Play; the values are kept when you leave Play.")]
        public Vector3 slotPosition = new Vector3(0.03f, 0.012f, 0.04f);
        [Tooltip("Local euler angles on HandSlot_R.")]
        public Vector3 slotEuler = new Vector3(0f, 90f, 90f);
        [Tooltip("Local scale on HandSlot_R.")]
        public Vector3 slotScale = Vector3.one;

        public bool Matches(string id, int mk)
        {
            if (string.IsNullOrEmpty(id) || id != itemId || prefab == null) return false;
            if (mk < Mathf.Max(1, mkFrom)) return false;
            if (mkThrough > 0 && mk > mkThrough) return false;
            return true;
        }

        public void ApplyTo(Transform t)
        {
            if (t == null) return;
            t.localPosition = slotPosition;
            t.localRotation = Quaternion.Euler(slotEuler);
            t.localScale = slotScale == Vector3.zero ? Vector3.one : slotScale;
        }

        public void CopyFrom(Transform t)
        {
            if (t == null) return;
            slotPosition = t.localPosition;
            slotEuler = t.localEulerAngles;
            slotScale = t.localScale;
        }
    }

    /// <summary>Maps inventory tool ids to first-person held prefabs and per-tool grip poses. Lives at Resources/Tools/HeldToolCatalog.</summary>
    [CreateAssetMenu(menuName = "Xenoarch/Player/Held Tool Catalog", fileName = "HeldToolCatalog")]
    public sealed class HeldToolCatalog : ScriptableObject
    {
        [Tooltip("One row per visual. For upgrade swaps (Sonic Blaster Mk I vs Mk II), add two rows with the same item id and different mkFrom/mkThrough.")]
        public HeldToolEntry[] entries;

        public GameObject probeWand;
        public GameObject scannerPistol;
        public GameObject entrenchingShovel;
        public GameObject precisionDual;
        public GameObject brushStubby;
        public GameObject rockDrill;

        public static int MkFor(string itemId)
        {
            var kind = SonicTools.KindOf(itemId);
            return kind == SonicToolKind.None ? 1 : SonicTools.Mk(kind);
        }

        public HeldToolEntry EntryFor(string itemId, int mk = 1)
        {
            HeldToolEntry best = null;
            var list = entries;
            if (list == null) return null;
            for (int i = 0; i < list.Length; i++)
            {
                var e = list[i];
                if (e == null || !e.Matches(itemId, mk)) continue;
                if (best == null || e.mkFrom > best.mkFrom) best = e;
            }
            return best;
        }

        public GameObject PrefabFor(string itemId) => PrefabFor(itemId, MkFor(itemId));

        public GameObject PrefabFor(string itemId, int mk)
        {
            var e = EntryFor(itemId, mk);
            if (e != null && e.prefab != null) return e.prefab;
            return itemId switch
            {
                HeldToolMeshFactory.ProbeId => probeWand,
                HeldToolMeshFactory.ScannerId => scannerPistol,
                HeldToolMeshFactory.ShovelId => entrenchingShovel,
                HeldToolMeshFactory.PrecisionId => precisionDual,
                HeldToolMeshFactory.BrushId => brushStubby,
                HeldToolMeshFactory.DrillId => rockDrill,
                _ => null
            };
        }

        public static HeldToolCatalog Load() => Resources.Load<HeldToolCatalog>(HeldToolMeshFactory.CatalogResource);
    }
}
