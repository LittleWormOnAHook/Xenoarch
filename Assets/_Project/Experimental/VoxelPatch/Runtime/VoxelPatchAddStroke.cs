using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Directional free add (Anthony, 9 Dec 2026, t1329u): while RMB is held, every add after the first continues from the previous
    /// stroke tip in the direction the POINTER moved, instead of landing on the ray hit of the newly raised surface (which creeps back
    /// toward the player). Pure maths, no allocation; the playtest host feeds it the pointer motion.
    /// </summary>
    public struct VoxelPatchAddStroke
    {
        public bool Active;
        public Vector3 Tip;
        public Vector3 HitNormal;
        public Vector3 SmoothDir;

        /// <summary>First add of a stroke: the tip is the ray hit.</summary>
        public void Begin(Vector3 hitWorld, Vector3 hitNormal)
        {
            Active = true;
            Tip = hitWorld;
            HitNormal = hitNormal.sqrMagnitude > 1e-6f ? hitNormal.normalized : Vector3.up;
            SmoothDir = Vector3.zero;
        }

        public void End() { Active = false; }

        /// <summary>
        /// Growth direction from the pointer motion since the last stroke. pointerDelta is in screen pixels (x right, y up).
        /// Below <paramref name="stillPixels"/> the pointer counts as still and the stroke grows along the surface normal.
        /// Any component back along the view ray toward the camera is removed, so the tip never creeps toward the player.
        /// </summary>
        public static Vector3 RawDirection(Vector2 pointerDelta, Vector3 camRight, Vector3 camUp, Vector3 camForward, Vector3 surfaceNormal, float stillPixels)
        {
            Vector3 raw;
            if (pointerDelta.magnitude >= stillPixels && pointerDelta.sqrMagnitude > 0f)
                raw = (camRight * pointerDelta.x + camUp * pointerDelta.y).normalized;
            else
                raw = surfaceNormal.sqrMagnitude > 1e-6f ? surfaceNormal.normalized : Vector3.up;
            float toward = Vector3.Dot(raw, -camForward);
            if (toward > 0f) raw += camForward * toward;
            if (raw.sqrMagnitude < 1e-6f)
            {
                // Nothing left (e.g. still pointer on a wall facing the player): use world up, projected into the view plane.
                raw = Vector3.up - camForward * Vector3.Dot(Vector3.up, camForward);
                if (raw.sqrMagnitude < 1e-6f) raw = camUp;   // looking straight up or down
            }
            return raw.normalized;
        }

        /// <summary>Advance the tip one stroke. dt = seconds since the previous stroke, smoothing = seconds to catch up (0 = none).</summary>
        public Vector3 Advance(Vector2 pointerDelta, Vector3 camRight, Vector3 camUp, Vector3 camForward, float stillPixels, float radius, float stepFraction, float dt, float smoothing)
        {
            Vector3 raw = RawDirection(pointerDelta, camRight, camUp, camForward, HitNormal, stillPixels);
            float a = smoothing > 0f ? 1f - Mathf.Exp(-dt / smoothing) : 1f;
            SmoothDir = SmoothDir.sqrMagnitude < 1e-6f ? raw : Vector3.Slerp(SmoothDir, raw, a).normalized;
            Tip += SmoothDir * (radius * stepFraction);
            return Tip;
        }
    }
}
