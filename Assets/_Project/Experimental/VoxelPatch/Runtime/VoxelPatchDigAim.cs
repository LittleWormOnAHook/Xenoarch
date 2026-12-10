using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Where a free-dig stroke goes for a camera-ray hit, shared by the dig field, its preview and the tests.
    /// <para>Dig size vs distance (Anthony, 9 Dec 2026: "it dug smaller sizes further away, up close it's a huge dig"). Measured in edit mode
    /// (VoxelPatchDigSizeBench): one stroke always removed the same volume, but a held button re-aimed every stroke at the bottom of the
    /// hole it had just dug, so the dig tunnelled about 1 m further along the view ray per stroke. Up close that ran down to the solid
    /// floor (12.5 m3 in a 1 s hold); far away the hole bottom soon fell past the 14 m reach and the hold stopped after 1 to 4 strokes
    /// (1.25 to 5 m3). A press now keeps its strokes on the surface it started on (<see cref="VoxelPatchDigPress"/>), so holding still digs
    /// the preview sphere and stops, and dragging cuts a trench at that depth, at any distance. Click again to dig deeper.</para>
    /// </summary>
    public static class VoxelPatchDigAim
    {
        /// <summary>The dig sphere's centre sits this fraction of the radius under the aimed surface.</summary>
        public const float SinkFraction = 0.35f;
        /// <summary>Stroke strength. Digger raises each voxel by strength x (r - distance), voxel values clamped to one voxel height, so at
        /// strength 1 a single tap dug only 1.25 m3 of the 2.7 m3 a held press reaches for r 1 m (40 %, depth 0.9 of 1.35 m). Measured
        /// (VoxelPatchDigSizeBench, 6 m standing): strength 2 = 1.94, 3 = 2.33, 4 = 2.39 m3. 3: a tap digs about the preview sphere.</summary>
        public const float DigIntensity = 3f;
        /// <summary>Strokes of one press at the same spot after which further strokes there change nothing (the sphere is dug); skipped.</summary>
        public const int MaxRepeatsAtSpot = 4;

        /// <summary>
        /// Tool strength (Anthony, 9 Dec 2026: "Shift + mouse scroll increases amounts ... start with 10%"). Strength 0..1 is the share
        /// of the full stroke's material; the Digger intensity is looked up so that ONE anchored stroke removes about that share of the
        /// full stroke (intensity 3). Measured in edit mode (VoxelPatchDigSizeBench, intensity calibration, r 1 m, 0.25 m voxels): the
        /// removed volume is strongly non-linear in intensity (0.3 -> 0.031 m3, 0.5 -> 0.359, 1 -> 1.25, 3 -> 2.328 m3), so a linear
        /// intensity would make 10% remove about 1%. Knots: intensity, measured one-stroke dig volume.
        /// </summary>
        public const float FullDigIntensity = 3f, FullAddIntensity = 1f;
        static readonly float[] KnotIntensity = { 0.25f, 0.30f, 0.35f, 0.40f, 0.45f, 0.50f, 0.60f, 0.70f, 0.80f, 0.90f, 1.00f, 1.25f, 1.50f, 2.00f, 2.50f, 3.00f };
        static readonly float[] KnotVolume =    { 0f,    0.031f,0.094f,0.219f,0.297f,0.359f,0.797f,0.859f,1.000f,1.125f,1.250f,1.500f,1.750f,1.938f,2.078f,2.328f };
        public const float FullTapVolume = 2.328f;

        /// <summary>Digger intensity for a dig stroke at <paramref name="strength01"/> (0..1): inverse of the measured curve.</summary>
        public static float DigIntensityFor(float strength01)
        {
            float s = Mathf.Clamp01(strength01);
            if (s <= 0f) return 0f;
            if (s >= 1f) return FullDigIntensity;
            float target = s * FullTapVolume;
            for (int i = 1; i < KnotVolume.Length; i++)
            {
                if (target > KnotVolume[i]) continue;
                float v0 = KnotVolume[i - 1], v1 = KnotVolume[i];
                float u = v1 > v0 ? (target - v0) / (v1 - v0) : 0f;
                return Mathf.Lerp(KnotIntensity[i - 1], KnotIntensity[i], u);
            }
            return FullDigIntensity;
        }

        /// <summary>Add strokes: intensity scales linearly with strength (full = 1). Measured one-stroke add volume has a floor of about
        /// 0.70 m3 (44 % of the full 1.61 m3) for any intensity up to 0.45, so low add strengths are coarser than the setting.</summary>
        public static float AddIntensityFor(float strength01) => FullAddIntensity * Mathf.Clamp01(strength01);

        /// <summary>Strokes one press may repeat at the same spot: 4 at full strength (the sphere is dug), more as the strength drops so a
        /// held press keeps applying at that strength (40 at 10 %), capped at 120.</summary>
        public static int MaxRepeatsFor(float strength01) => Mathf.Clamp(Mathf.CeilToInt(MaxRepeatsAtSpot / Mathf.Max(0.01f, strength01)), MaxRepeatsAtSpot, 120);

        /// <summary>Shift + scroll steps the strength: 5 % steps, 1 % below 10 % (and from 10 % down).</summary>
        public static int StepStrengthPercent(int percent, int dir)
        {
            if (dir > 0) return percent < 10 ? Mathf.Min(10, percent + 1) : Mathf.Min(100, percent + 5);
            return percent <= 10 ? Mathf.Max(0, percent - 1) : Mathf.Max(10, percent - 5);
        }
        public static Vector3 Centre(Vector3 surface, Vector3 normal, float radius) => surface - normal * (radius * SinkFraction);
        /// <summary>Radius of the circle where a sphere sunk by <paramref name="sinkFraction"/> x r meets a flat surface.</summary>
        public static float RimRadius(float radius, float sinkFraction) => radius * Mathf.Sqrt(Mathf.Max(0f, 1f - sinkFraction * sinkFraction));
    }

    /// <summary>
    /// One held dig press. The first stroke digs at the ray hit. While the button stays down, a hit inside the hole this press dug
    /// (within the brush radius plus a voxel of the last stroke centre) is replaced by the point where the ray meets the surface plane
    /// the press is digging along, so strokes stay on the original ground instead of following the ray into the hole. A hit on ground
    /// the press has not dug (the aim moved on) re-anchors the plane there. Pure maths, no allocation.
    /// </summary>
    public struct VoxelPatchDigPress
    {
        public bool active;
        public Vector3 point, normal, lastCentre;
        public int strokes, onPlane, repeats;
        /// <summary>Repeat cap for this press (0 = <see cref="VoxelPatchDigAim.MaxRepeatsAtSpot"/>); int.MaxValue = uncapped (bench).</summary>
        public int maxRepeats;
        /// <summary>The last Resolve was skipped because the press had already dug its sphere at that spot.</summary>
        public bool Saturated;

        public void End() { active = false; strokes = 0; onPlane = 0; repeats = 0; Saturated = false; }

        /// <summary>Pure: the surface point and normal the next stroke would use (see <see cref="Resolve"/>).</summary>
        public bool Peek(Ray ray, bool hitOk, Vector3 hit, Vector3 hitNormal, float radius, float maxDistance, out Vector3 at, out Vector3 n, out bool usedPlane)
        {
            usedPlane = false; at = hit; n = hitNormal;
            if (!active) return hitOk;
            bool inHole = !hitOk || (hit - lastCentre).magnitude <= radius + 0.3f;
            if (!inHole) return true;
            float den = Vector3.Dot(ray.direction, normal);
            if (den > -1e-3f) return false;   // looking along or away from the plane: nothing sensible to dig
            float t = Vector3.Dot(point - ray.origin, normal) / den;
            if (t < 0f || t > maxDistance) return false;
            at = ray.origin + ray.direction * t; n = normal; usedPlane = true;
            return true;
        }

        /// <summary>Surface point and normal for this stroke, and records it. <paramref name="hitOk"/> false = the ray found nothing within
        /// reach (allowed while a press is active: the plane point is used). False = nothing to dig (or the sphere there is already dug).</summary>
        public bool Resolve(Ray ray, bool hitOk, Vector3 hit, Vector3 hitNormal, float radius, float maxDistance, out Vector3 at, out Vector3 n, out bool usedPlane)
        {
            Saturated = false;
            if (!Peek(ray, hitOk, hit, hitNormal, radius, maxDistance, out at, out n, out usedPlane)) return false;
            var c = VoxelPatchDigAim.Centre(at, n, radius);
            if (!active) { active = true; strokes = 0; onPlane = 0; repeats = 0; }
            else if ((c - lastCentre).magnitude < 0.05f) { if (++repeats > (maxRepeats > 0 ? maxRepeats : VoxelPatchDigAim.MaxRepeatsAtSpot)) { Saturated = true; return false; } }
            else repeats = 0;
            if (!usedPlane) { point = at; normal = n.normalized; }
            else onPlane++;
            lastCentre = c;
            strokes++;
            return true;
        }
    }
}