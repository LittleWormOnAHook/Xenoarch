using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Pure logic of the dig-anywhere aim warm-up (Anthony, 9 Dec 2026), kept free of scene objects so it is edit-mode tested
    /// (<see cref="VoxelPatchRegression"/>): the steady-aim timer with a dead zone, the grace timer of an unused standby patch, the one queued
    /// first stroke with its cancel rules, generation ids (a late completion of an older target can never take a newer target's click) and the
    /// first-stroke gate (handoff confirmed, then a short delay).
    /// </summary>
    public sealed class VoxelPatchAimWarmup
    {
        public struct Queued
        {
            public bool active;
            public int gen;
            public bool add;
            public Vector3 point;
            public float at;
        }

        /// <summary>The one queued first stroke (dig or add) waiting for its new pit.</summary>
        public Queued Q;

        int _gen;
        Vector3 _anchor;
        float _anchorSince = -1f;
        bool _consumed;
        float _awaySince = -1f;

        public int CurrentGen => _gen;
        /// <summary>A new warm target (hover or click) gets the next generation.</summary>
        public int NextGen() => ++_gen;

        /// <summary>True while the aim has stayed within <paramref name="deadZone"/> m of one anchor for <paramref name="steadySeconds"/>
        /// and that anchor has not been used yet (<see cref="ConsumeSteady"/>). Moving past the dead zone starts a new anchor.</summary>
        public bool StepAim(float now, bool valid, Vector3 point, float steadySeconds, float deadZone)
        {
            if (!valid) { _anchorSince = -1f; return false; }
            if (_anchorSince < 0f || (point - _anchor).sqrMagnitude > deadZone * deadZone)
            {
                _anchor = point; _anchorSince = now; _consumed = false;
            }
            return !_consumed && now - _anchorSince >= steadySeconds;
        }

        /// <summary>The current anchor started a warm-up: it does not fire again until the aim moves to a new anchor.</summary>
        public void ConsumeSteady() => _consumed = true;

        /// <summary>True once the aim has been off the warm target for <paramref name="graceSeconds"/> (then the timer resets).</summary>
        public bool StepGrace(float now, bool aimedAtTarget, float graceSeconds)
        {
            if (aimedAtTarget) { _awaySince = -1f; return false; }
            if (_awaySince < 0f) _awaySince = now;
            if (now - _awaySince >= graceSeconds) { _awaySince = -1f; return true; }
            return false;
        }

        public void ResetGrace() => _awaySince = -1f;

        /// <summary>Queues one first stroke for the target of generation <paramref name="gen"/>. False if one is already queued.</summary>
        public bool Queue(int gen, bool add, Vector3 point, float now)
        {
            if (Q.active) return false;
            Q = new Queued { active = true, gen = gen, add = add, point = point, at = now };
            return true;
        }

        public void ClearQueue() => Q = default;

        /// <summary>The queued stroke is cancelled when the tool is stowed (or UI opens), the aim is lost (nothing in reach) or the aim
        /// moved more than <paramref name="cancelMeters"/> from where the click was made.</summary>
        public bool ShouldCancel(bool stowed, bool aimed, Vector3 aim, float cancelMeters) =>
            Q.active && (stowed || !aimed || (aim - Q.point).sqrMagnitude > cancelMeters * cancelMeters);

        /// <summary>True only for the target the click was queued for (generation match).</summary>
        public bool QueueFor(int gen) => Q.active && Q.gen == gen;

        /// <summary>First-stroke gate: the collider handoff was confirmed at <paramref name="confirmedAt"/> (negative = not yet) and the
        /// delay has passed since.</summary>
        public static bool FirstStrokeDue(float now, float confirmedAt, float delaySeconds) => confirmedAt >= 0f && now - confirmedAt >= delaySeconds;

        // ---- refused warm-up backoff (fall-through fix pass, 9 Dec 2026)
        bool _refused; Vector3 _refusePoint; int _refuseVersion;

        /// <summary>A hover warm-up at <paramref name="point"/> was refused (cap, placement or slots) while the pits were at <paramref name="version"/>.</summary>
        public void Refuse(Vector3 point, int version) { _refused = true; _refusePoint = point; _refuseVersion = version; }

        /// <summary>True while hover warm-up must not retry: the aim is still within <paramref name="meters"/> of the refused spot and no pit was
        /// added, removed or committed since. Either change clears the backoff for good.</summary>
        public bool Blocked(Vector3 aim, int version, float meters)
        {
            if (!_refused) return false;
            if (version != _refuseVersion || (aim - _refusePoint).sqrMagnitude > meters * meters) { _refused = false; return false; }
            return true;
        }

        public enum CutStep { Wait, Cut, Retry, Abort }

        /// <summary>Moon cut gate: cut only when the pit ground is verified; one forced collider re-sync after <paramref name="retryAfter"/> s;
        /// give up (pit cancelled, the moon never cut) after <paramref name="abortAfter"/> s.</summary>
        public static CutStep CutDecision(bool verified, float sinceLive, bool retried, float retryAfter, float abortAfter)
        {
            if (verified) return CutStep.Cut;
            if (sinceLive >= abortAfter) return CutStep.Abort;
            if (!retried && sinceLive >= retryAfter) return CutStep.Retry;
            return CutStep.Wait;
        }
    }
}