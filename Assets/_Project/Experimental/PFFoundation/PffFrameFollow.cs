// PFFoundation Phase 3 C33 (2026-12-15, worktree only): keeps a scene-root voxel site frame posed on its landscape in double
// precision after every Update (floating-origin snaps, planet rotation). See PffVoxelSite.SyncFrame.
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [DefaultExecutionOrder(30000)]
    public sealed class PffFrameFollow : MonoBehaviour
    {
        public PffVoxelSite Site;
        void LateUpdate() { Site?.SyncFrame(); }
    }
}
