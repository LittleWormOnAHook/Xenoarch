using UnityEngine;

namespace DMI.Xenoarch.Planetary
{
    /// <summary>
    /// Stage 1C: end-of-frame half of <see cref="PlanetaryLocalCollider"/>'s frame split. Runs after SGT's LateUpdate
    /// (execution order 1000), so a generation scheduled here overlaps rendering and is completed at the start of the next
    /// frame (PlanetaryLocalCollider.Update, order -200) or, if the provider disposes its data first, from its
    /// DataDisposing event. Added automatically next to the collider.
    /// </summary>
    [DefaultExecutionOrder(2000)]
    [AddComponentMenu("")]
    public sealed class PlanetaryLocalColliderLate : MonoBehaviour
    {
        internal PlanetaryLocalCollider owner;

        void LateUpdate()
        {
            if (owner != null && owner.isActiveAndEnabled) owner.LateTick();
        }
    }
}
