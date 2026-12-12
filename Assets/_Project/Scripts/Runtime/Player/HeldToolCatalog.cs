using System;
using DMI.Xenoarch.Excavation;
using UnityEngine;

namespace DMI.Xenoarch.Player
{
    public enum HeldGripStyle { Default = 0, Pistol = 1, TwoHand = 2, None = 3 }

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
        [Tooltip("Pistol uses the pistol/stun-gun hand pose and skips the shovel-style reach swing.")]
        public HeldGripStyle gripStyle = HeldGripStyle.Default;
        [Tooltip("Local position on HandSlot_R. Edit these on this asset in Play; the values are kept when you leave Play.")]
        public Vector3 slotPosition = new Vector3(0.03f, 0.012f, 0.04f);
        [Tooltip("Local euler angles on HandSlot_R.")]
        public Vector3 slotEuler = new Vector3(0f, 90f, 90f);
        [Tooltip("Local scale on HandSlot_R. (The handheld scanner also has a built-in 2x on top of this.)")]
        public Vector3 slotScale = Vector3.one;
        [Tooltip("Handheld scanner row only. Off = the grip is computed at runtime (screen faces the camera, hand at its lower-right corner) and the pose above is ignored. Tick it to use slotPosition / slotEuler / slotScale instead, like every other tool.")]
        public bool manualGrip;
        [Tooltip("Sonic Excavator rows only. On = the excavator has a separate grip while Focus is Fine (the 'Fine focus' tool); off = Fine uses the pose above.")]
        public bool separateFineGrip = true;
        [Tooltip("Excavator in Fine focus: local position on HandSlot_R (used when separateFineGrip is on).")]
        public Vector3 finePosition = new Vector3(0.025f, 0.008f, 0.035f);
        [Tooltip("Excavator in Fine focus: local euler angles on HandSlot_R.")]
        public Vector3 fineEuler = new Vector3(0f, 90f, 90f);
        [Tooltip("Excavator in Fine focus: local scale on HandSlot_R.")]
        public Vector3 fineScale = Vector3.one;
        [Tooltip("Use-vibration travel in metres (0 = none). Typical 0.001–0.002 (1–2 mm). Range goes up to 5 cm so you can exaggerate it.")]
        [Range(0f, 0.05f)]
        public float vibrationAmplitude = 0.0015f;
        [Tooltip("Use-vibration frequency in Hz. Typical 12–24. Range goes up to 80.")]
        [Range(0f, 80f)]
        public float vibrationFrequency = 18f;

        public bool Matches(string id, int mk)
        {
            if (string.IsNullOrEmpty(id) || id != itemId || prefab == null) return false;
            if (mk < Mathf.Max(1, mkFrom)) return false;
            if (mkThrough > 0 && mk > mkThrough) return false;
            return true;
        }

        /// <summary>The grip actually used: the Fine-focus pose when <paramref name="fine"/> and separateFineGrip, else the main pose.</summary>
        public Vector3 PosFor(bool fine) => fine && separateFineGrip ? finePosition : slotPosition;
        public Vector3 EulerFor(bool fine) => fine && separateFineGrip ? fineEuler : slotEuler;
        public Vector3 ScaleFor(bool fine)
        {
            var s = fine && separateFineGrip ? fineScale : slotScale;
            return s == Vector3.zero ? Vector3.one : s;
        }

        public void ApplyTo(Transform t, bool fine = false)
        {
            if (t == null) return;
            t.localPosition = PosFor(fine);
            t.localRotation = Quaternion.Euler(EulerFor(fine));
            t.localScale = ScaleFor(fine);
        }

        public void CopyFrom(Transform t, bool fine = false)
        {
            if (t == null) return;
            if (fine && separateFineGrip) { finePosition = t.localPosition; fineEuler = t.localEulerAngles; fineScale = t.localScale; return; }
            slotPosition = t.localPosition;
            slotEuler = t.localEulerAngles;
            slotScale = t.localScale;
        }

        public bool IsPistol => gripStyle == HeldGripStyle.Pistol;
    }

    /// <summary>Maps inventory tool ids to first-person held prefabs and per-tool grip poses. Lives at Resources/Tools/HeldToolCatalog.</summary>
    [CreateAssetMenu(menuName = "Xenoarch/Player/Held Tool Catalog", fileName = "HeldToolCatalog")]
    public sealed class HeldToolCatalog : ScriptableObject
    {
        [Tooltip("One row per visual. For upgrade swaps (Sonic Blaster Mk I vs Mk II), add two rows with the same item id and different mkFrom/mkThrough.")]
        public HeldToolEntry[] entries;
        [Tooltip("Pistol-grip Held pose (copied from the FPS pack stun-gun idle). Assigned by Tools/Xenoarch/Player/Assign Held Tool Prefabs.")]
        public AnimationClip pistolHeldClip;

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

        /// <summary>Authored catalog rows only. Unmodified old Held_* placeholder prefabs are not used as a fallback.</summary>
        public GameObject PrefabFor(string itemId, int mk)
        {
            var e = EntryFor(itemId, mk);
            return e != null ? e.prefab : null;
        }

        public static HeldToolCatalog Load() => Resources.Load<HeldToolCatalog>(HeldToolMeshFactory.CatalogResource);
    }
}
