using UnityEngine;

namespace DMI.Xenoarch.Player
{
    /// <summary>
    /// Local pose applied when this tool is parented to HandSlot_R (identity child of hand_r).
    /// Prefer editing the matching row on HeldToolCatalog — those values are the source of truth
    /// and survive leaving Play. This component is a starting grip on older prefabs, and a
    /// runtime mirror of the catalog row on spawned instances.
    /// </summary>
    public sealed class HeldToolAlign : MonoBehaviour
    {
        [Tooltip("Local position on HandSlot_R.")]
        public Vector3 slotPosition = new Vector3(0.03f, 0.01f, 0.04f);
        [Tooltip("Local euler angles on HandSlot_R. Tool +Z is the working end.")]
        public Vector3 slotEuler = new Vector3(0f, 90f, 90f);
        [Tooltip("Local scale on HandSlot_R.")]
        public Vector3 slotScale = Vector3.one;

        public void ApplyTo(Transform t)
        {
            if (t == null) return;
            t.localPosition = slotPosition;
            t.localRotation = Quaternion.Euler(slotEuler);
            t.localScale = slotScale == Vector3.zero ? Vector3.one : slotScale;
        }

        public void CopyFrom(HeldToolEntry entry)
        {
            if (entry == null) return;
            slotPosition = entry.slotPosition;
            slotEuler = entry.slotEuler;
            slotScale = entry.slotScale == Vector3.zero ? Vector3.one : entry.slotScale;
        }

        public void CopyFrom(Transform t)
        {
            if (t == null) return;
            slotPosition = t.localPosition;
            slotEuler = t.localEulerAngles;
            slotScale = t.localScale;
        }

        public void ApplyPreset(string itemId)
        {
            // Shaft tools and pistol tools share one grip so they all sit in the same fist.
            // Pistol grips hang along -Y in tool space, which becomes "down out of the palm" after this rotation.
            slotPosition = new Vector3(0.03f, 0.012f, 0.04f);
            slotEuler = new Vector3(0f, 90f, 90f);
            slotScale = Vector3.one;
            switch (itemId)
            {
                case HeldToolMeshFactory.ScannerId:
                case HeldToolMeshFactory.DrillId:
                case DMI.Xenoarch.Lighting.PlayerLighting.FlashlightId:
                    slotPosition = new Vector3(0.025f, 0.008f, 0.035f);
                    break;
                case HeldToolMeshFactory.ShovelId:
                    slotPosition = new Vector3(0.03f, 0.01f, 0.045f);
                    break;
                case HeldToolMeshFactory.ProbeId:
                    slotPosition = new Vector3(0.028f, 0.01f, 0.038f);
                    break;
            }
        }
    }
}
