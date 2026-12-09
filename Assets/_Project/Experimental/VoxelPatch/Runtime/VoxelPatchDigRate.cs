using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// <summary>
    /// Dig-rate limiter for the game's dig tools mirrored into the voxel patch (Anthony, 9 Dec 2026, t1345u: the shovel digs too fast,
    /// especially with a big head). Pure maths, no allocation.
    ///
    /// The site's cell grid decides how much soil a stroke removes and mirrors ONE full-strength sphere per stroke into the surface.
    /// Measured in edit mode (VoxelPatchRegression.DigRateProbe): the visible pit follows the grid floor at about 2.7 m/s for any head
    /// while the stroke strength is at or above roughly 0.3 (0.45 m head) to 0.3+ (0.8 m head); below about 0.1-0.3 the visible pit
    /// nearly stops (0.01-0.06 m/s). So strength is not a smooth dial: the usable band is narrow and depends on head size.
    /// The factor for heads larger than <see cref="referenceRadius"/> is interpolated in log space between 1 at the reference radius and
    /// <see cref="strengthAtMax"/> at <see cref="maxRadius"/>. Heads at or below the reference keep today's feel.
    /// </summary>
    public static class VoxelPatchDigRate
    {
        /// <summary>Strength multiplier for a mirrored dig stroke of the given (applied) radius.</summary>
        public static float StrengthFactor(float radius, float referenceRadius, float maxRadius, float strengthAtMax, float digRateScale)
        {
            float f = Mathf.Max(0.01f, digRateScale);
            if (radius > referenceRadius && referenceRadius > 0f && maxRadius > referenceRadius)
            {
                float t = Mathf.Clamp01(Mathf.Log(radius / referenceRadius) / Mathf.Log(maxRadius / referenceRadius));
                f *= Mathf.Pow(Mathf.Clamp(strengthAtMax, 0.01f, 1f), t);
            }
            return Mathf.Clamp01(f);
        }
    }
}
