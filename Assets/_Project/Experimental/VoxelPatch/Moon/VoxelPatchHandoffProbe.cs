using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using DMI.Xenoarch.Planetary;
using DMI.Xenoarch.Player;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// MEASUREMENT ONLY (Anthony, 9 Dec 2026, "handoff probe"). Changes no behaviour. Editor and Development builds only (the hook calls compile away elsewhere).
    /// <para>One summary line per new dig patch (console + <c>Logs/VoxelPatch/handoff_yyyyMMdd.log</c>), with separate times in ms since the click that
    /// started the pit: LOD 19 reached, settle window done, voxel seed (sync part), patch collider ready (voxel generate + mesh + bake + swap), patch live,
    /// moon-collider cut requested and the moon cut actually applied (first frame the moon's rolling collision no longer has ground under the pit centre).
    /// The first dig stroke is a separate event line.</para>
    /// <para>Handoff capture (only when the player is within <see cref="NearMeters"/> of the patch square): the physics tick before the patch
    /// collider turned on, the first two ticks after, and the first tick after the moon cut applied. Each sample: support collider (name, type, moon or
    /// patch), capsule feet along the pit's local up, vertical velocity along it, grounded flags, and the signed height difference moon collider minus patch
    /// collider (along the pit's local up) under the capsule (centre + 4 points on the capsule radius) and at 3 points on the diggable-square rim nearest the player.
    /// A "tick" is one FixedUpdate call; a change made in Update is reported as the NEXT tick (the first physics step that contains it).</para>
    /// Cost: nothing runs while idle. While a pit is preparing or just went live (about a second) it does 1 + 16 raycasts per physics tick and one raycast per frame.
    /// </summary>
    [DefaultExecutionOrder(-30)]
    public sealed class VoxelPatchHandoffProbe : MonoBehaviour
    {
        public const float NearMeters = 3f;
        const float Half = VoxelPatchMoonDigField.SiteSize * 0.5f, InnerHalf = VoxelPatchMoonDigField.InnerHalf;
        const double CutTimeoutMs = 4000.0;
        const int MaxRecs = 48, Points = 8;   // 5 under the capsule (centre + 4 on its radius), 3 on the rim

        sealed class Sample
        {
            public bool valid;
            public string label;
            public long tick;
            public int frame;
            public double ms;
            public Collider support;
            public int kind;   // 0 none, 1 moon rolling patch, 2 voxel patch, 3 other
            public float feetUp, velUp, px, pz;
            public bool fpcGrounded, ccGrounded;
            public readonly float[] moonH = new float[Points], patchH = new float[Points];
        }

        sealed class Rec
        {
            public int id;
            public VoxelPatchMoonDigField field;
            public Transform frame;
            public VoxelPatch patch;
            public CharacterController cc;
            public FirstPersonController fpc;
            public double click, lod = -1, settled = -1, created, ready = -1, live = -1, cone = -1, cut = -1, firstDig = -1;
            public bool settledOk = true, near, done, cutSampled;
            public double seedMs, sampleMs, buildMs, commit = -1, queuedAt = -1; public int gen; public bool hover, commitNear, rematch; public float commitWorst;
            public long tickReady, tickLive, tickCone, tickCut;
            public int postN;
            public float pushOutM; public double pushOutAt = -1;
            public readonly Sample pre = new Sample(), cutS = new Sample();
            public readonly Sample[] post = { new Sample(), new Sample() };
            public float lx, lz;
        }

        // The click that is waiting for its site (LOD hold phase).
        sealed class Click { public double t, lod = -1, settled = -1, queuedAt = -1; public bool settledOk = true, hover; public int gen; }

        static VoxelPatchHandoffProbe _inst;
        static readonly List<Rec> _recs = new List<Rec>(MaxRecs);
        static Click _click;
        static long _tick;
        static string _logPath;
        static readonly RaycastHit[] _hits = new RaycastHit[16];
        static readonly StringBuilder _sb = new StringBuilder(1024);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _inst = null; _recs.Clear(); _click = null; _tick = 0; _logPath = null; _queuedAt = -1; _queuedGen = -1; }

        static double Now => Time.realtimeSinceStartupAsDouble * 1000.0;

        // ------------------------------------------------------------------ hooks (called from VoxelPatchMoonDigField; removed from release builds)

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnClick(int minDepth, int maxDepth, bool hover, int gen)
        {
            double t = Now;
            _click = new Click { t = t, hover = hover, gen = gen };
            if (maxDepth <= 0 || minDepth >= maxDepth) _click.lod = t;   // already at the finest depth when the warm-up started
            if (_queuedGen == gen && _queuedAt >= 0) _click.queuedAt = _queuedAt;
            Emit($"[HandoffProbe] warm-up start gen {gen} ({(hover ? "hover: steady aim" : "click")})");
        }
        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnLodPoll(int minDepthNow, int maxPossible, int uncoveredProbes)
        {
            if (_click != null && _click.lod < 0 && minDepthNow >= maxPossible && uncoveredProbes == 0) _click.lod = Now;
        }

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnSettled(bool settledOk)
        {
            if (_click == null) return;
            _click.settled = Now; _click.settledOk = settledOk;
        }

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnSiteCreated(VoxelPatchMoonDigField field, int id, int gen, double prepareMs, double sampleMs, Transform frame, VoxelPatch patch)
        {
            Ensure();
            double now = Now;
            var c = _click; _click = null;
            var r = new Rec { id = id, field = field, frame = frame, patch = patch, created = now, seedMs = prepareMs, gen = gen, sampleMs = sampleMs, buildMs = prepareMs - sampleMs };
            if (c != null) { r.hover = c.hover; r.queuedAt = c.queuedAt; }
            r.click = c != null ? c.t : now; r.lod = c != null ? c.lod : -1; r.settled = c != null ? c.settled : now; r.settledOk = c == null || c.settledOk;
            var rig = field.site != null ? field.site.Rig : null;
            if (rig != null && rig.Root != null) { r.cc = rig.Root.GetComponent<CharacterController>(); r.fpc = rig.Root.GetComponent<FirstPersonController>(); }
            if (_recs.Count >= MaxRecs) _recs.RemoveAt(0);
            _recs.Add(r);
        }

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnPatchLive(int id)
        {
            var r = Find(id); if (r == null) return;
            r.live = Now; r.tickLive = _tick + 1;
            r.near = Near(r, out r.lx, out r.lz);
        }

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnConeAdded(int id)
        {
            var r = Find(id); if (r == null) return;
            r.cone = Now; r.tickCone = _tick + 1;
        }

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnStroke(int id)
        {
            var r = Find(id);
            if (r == null || r.firstDig >= 0 || r.live < 0) return;
            r.firstDig = Now;
            Emit($"[HandoffProbe] site #{id} FIRST STROKE applied: +{r.firstDig - r.click:0} ms since warm-up start, " +
                 (r.queuedAt >= 0 ? $"+{r.firstDig - r.queuedAt:0} ms after the queued click, " : "") +
                 (r.commit >= 0 ? $"+{r.firstDig - r.commit:0} ms after commit, " : "") + $"+{r.firstDig - r.live:0} ms after patch live");
        }

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnPushOut(float lifted)
        {
            if (_recs.Count == 0) return;
            var r = _recs[_recs.Count - 1];
            r.pushOutM += lifted; r.pushOutAt = Now;
            if (r.done) Emit($"[HandoffProbe] site #{r.id} push-out of {lifted:0.00} m (after the summary), +{r.pushOutAt - r.live:0} ms after live");
        }

        static double _queuedAt = -1; static int _queuedGen = -1;

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnQueued(int gen, bool add)
        {
            _queuedAt = Now; _queuedGen = gen;
            for (int i = _recs.Count - 1; i >= 0; i--) if (_recs[i].gen == gen) { if (_recs[i].queuedAt < 0) _recs[i].queuedAt = _queuedAt; break; }
            if (_click != null && _click.gen == gen && _click.queuedAt < 0) _click.queuedAt = _queuedAt;
            Emit($"[HandoffProbe] click queued ({(add ? "add" : "dig")}) for gen {gen}");
        }

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnQueueCancel(int gen, string reason) => Emit($"[HandoffProbe] queued click for gen {gen} CANCELLED: {reason}");

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnStandbyReady(int id)
        {
            var r = Find(id); if (r == null) return;
            r.ready = Now;
            Emit($"[HandoffProbe] site #{id} STANDBY READY: +{r.ready - r.click:0} ms since warm-up start ({(r.hover ? "hover" : "click")}); main-thread seed {r.seedMs:0} ms " +
                 $"(height sampling {r.sampleMs:0} ms + patch objects/generate start {r.buildMs:0} ms); voxel build {(r.patch != null ? r.patch.LastGenerateWallMs : 0):0} ms wall");
        }

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnCommit(int id, float worstMoonMinusPatch, bool near, bool rematch)
        {
            var r = Find(id); if (r == null) return;
            r.commit = Now; r.commitWorst = worstMoonMinusPatch; r.commitNear = near; r.rematch = rematch;
            if (Near(r, out _, out _)) Capture(r, r.pre, "pre");   // the last state before the collider handoff
            Emit($"[HandoffProbe] site #{id} COMMIT: +{r.commit - r.click:0} ms since warm-up start" + (r.ready >= 0 ? $", +{r.commit - r.ready:0} ms after standby ready" : ", before standby ready") +
                 (near ? $"; under the capsule moon-patch worst {worstMoonMinusPatch:+0.000;-0.000} m" + (rematch ? " -> re-matching the ground under the player (rebuild)" : " (within tolerance)") : "; player not on the patch"));
        }

        /// <summary>A free-text event line for site <paramref name="id"/> (ground checks, refused commits, fall rescues).</summary>
        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnNote(int id, string text) => Emit($"[HandoffProbe] site #{id} {text}");

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void OnDrop(int gen, int id, string reason)
        {
            var r = id >= 0 ? Find(id) : null;
            if (r != null) r.done = true;
            Emit($"[HandoffProbe] warm target gen {gen}{(id >= 0 ? $" (site #{id})" : " (still settling)")} DROPPED: {reason}");
        }

        static Rec Find(int id)
        {
            for (int i = _recs.Count - 1; i >= 0; i--) if (_recs[i].id == id) return _recs[i];
            return null;
        }

        static void Ensure()
        {
            if (_inst != null) return;
            var go = new GameObject("VoxelPatch handoff probe (runtime)") { hideFlags = HideFlags.DontSave };
            _inst = go.AddComponent<VoxelPatchHandoffProbe>();
            _recs.Clear();
        }

        // ------------------------------------------------------------------ per frame / per physics tick

        void FixedUpdate()
        {
            _tick++;
            for (int i = 0; i < _recs.Count; i++)
            {
                var r = _recs[i];
                if (r.done || r.field == null) continue;
                if (r.live < 0)
                {
                    // Preparing: keep overwriting, so "pre" ends up as the last physics tick before the patch collider turned on.
                    if (r.commit >= 0 && Near(r, out _, out _)) Capture(r, r.pre, "pre");   // committed, re-matched ground still building
                    continue;
                }
                if (!r.near) continue;
                if (r.postN < 2) { Capture(r, r.post[r.postN], r.postN == 0 ? "post1" : "post2"); r.postN++; }
                if (r.cut >= 0 && !r.cutSampled) { r.cutSampled = true; Capture(r, r.cutS, "cut"); }
            }
        }

        void Update()
        {
            double now = Now;
            for (int i = 0; i < _recs.Count; i++)
            {
                var r = _recs[i];
                if (r.done) continue;
                if (r.field == null || r.patch == null) { r.done = true; continue; }
                if (r.cone >= 0 && r.cut == -1)
                {
                    var local = r.field.site != null ? r.field.site.LocalCollider : null;
                    if (local != null && local.Ready)
                    {
                        // The moon's cut is applied once the rolling collision has no ground left under the pit centre.
                        Vector3 up = r.frame.up;
                        if (!local.RaycastPatches(new Ray(r.frame.position + up * 30f, -up), 60f, out _)) { r.cut = now; r.tickCut = _tick + 1; }
                        else if (now - r.cone > CutTimeoutMs) r.cut = -2;
                    }
                    else if (now - r.cone > CutTimeoutMs) r.cut = -2;
                }
                bool captured = !r.near || (r.postN >= 2 && (r.cutSampled || r.cut == -2));
                if (r.live >= 0 && r.cut != -1 && captured) { Summarize(r); r.done = true; }
            }
        }

        // ------------------------------------------------------------------ sampling

        static bool Near(Rec r, out float lx, out float lz)
        {
            lx = lz = 0f;
            if (r.cc == null || r.frame == null) return false;
            var l = r.frame.InverseTransformPoint(Feet(r.cc));
            lx = l.x; lz = l.z;
            return Mathf.Abs(l.x) <= Half + NearMeters && Mathf.Abs(l.z) <= Half + NearMeters;
        }

        static Vector3 Feet(CharacterController cc)
        {
            var t = cc.transform;
            return t.TransformPoint(cc.center) - t.up * (cc.height * 0.5f * Mathf.Abs(t.lossyScale.y));
        }

        static void Capture(Rec r, Sample s, string label)
        {
            s.valid = false;
            if (r.cc == null || r.frame == null || r.field == null || r.field.site == null) return;
            var local = r.field.site.LocalCollider;
            Vector3 up = r.frame.up, basePos = r.frame.position, feet = Feet(r.cc);
            var root = r.cc.transform;
            s.label = label; s.tick = _tick; s.frame = Time.frameCount; s.ms = Now;
            s.feetUp = Vector3.Dot(feet - basePos, up);
            if (r.fpc != null)
            {
                Vector3 vel = r.fpc.PlanarVelocity + Vector3.up * r.fpc.VerticalVelocity;
                s.velUp = Vector3.Dot(vel, up);
                s.fpcGrounded = r.fpc.IsGrounded;
            }
            s.ccGrounded = r.cc.isGrounded;
            var lf = r.frame.InverseTransformPoint(feet);
            s.px = lf.x; s.pz = lf.z;

            // Support collider: nearest thing under the feet that is not the player.
            s.support = null; s.kind = 0;
            int n = Physics.RaycastNonAlloc(new Ray(feet + up * 0.5f, -up), _hits, 1.5f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                var c = _hits[i].collider;
                if (c == null || c.transform.IsChildOf(root)) continue;
                if (_hits[i].distance < best) { best = _hits[i].distance; s.support = c; }
            }
            if (s.support != null) s.kind = local != null && local.IsPatchCollider(s.support) ? 1 : r.patch.Owns(s.support) ? 2 : 3;

            // Points: 0 = feet, 1..4 = capsule radius around them, 5..7 = on the diggable square's rim nearest the player.
            Vector3 fwd = Vector3.ProjectOnPlane(root.forward, up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(r.frame.forward, up);
            fwd.Normalize();
            Vector3 right = Vector3.Cross(up, fwd);
            float rad = r.cc.radius * Mathf.Max(Mathf.Abs(root.lossyScale.x), Mathf.Abs(root.lossyScale.z));
            Probe(r, local, s, 0, feet + up * 3f, up, 8f, basePos);
            Probe(r, local, s, 1, feet + right * rad + up * 3f, up, 8f, basePos);
            Probe(r, local, s, 2, feet - right * rad + up * 3f, up, 8f, basePos);
            Probe(r, local, s, 3, feet + fwd * rad + up * 3f, up, 8f, basePos);
            Probe(r, local, s, 4, feet - fwd * rad + up * 3f, up, 8f, basePos);
            float cx = Mathf.Clamp(lf.x, -InnerHalf, InnerHalf), cz = Mathf.Clamp(lf.z, -InnerHalf, InnerHalf);
            if (Mathf.Approximately(cx, lf.x) && Mathf.Approximately(cz, lf.z))
            {
                // Inside the diggable square: go to the nearest edge.
                if (InnerHalf - Mathf.Abs(lf.x) < InnerHalf - Mathf.Abs(lf.z)) cx = Mathf.Sign(lf.x == 0f ? 1f : lf.x) * InnerHalf;
                else cz = Mathf.Sign(lf.z == 0f ? 1f : lf.z) * InnerHalf;
            }
            bool onXEdge = Mathf.Abs(cx) >= InnerHalf - 1e-3f && Mathf.Abs(cz) < InnerHalf - 1e-3f;
            Vector2 tan = onXEdge ? new Vector2(0f, 1f) : new Vector2(1f, 0f);
            for (int k = 0; k < 3; k++)
            {
                float d = k == 0 ? 0f : k == 1 ? 3f : -3f;
                float x = Mathf.Clamp(cx + tan.x * d, -InnerHalf, InnerHalf), z = Mathf.Clamp(cz + tan.y * d, -InnerHalf, InnerHalf);
                Probe(r, local, s, 5 + k, r.frame.TransformPoint(new Vector3(x, 0f, z)) + up * 25f, up, 50f, basePos);
            }
            s.valid = true;
        }

        static void Probe(Rec r, PlanetaryLocalCollider local, Sample s, int i, Vector3 origin, Vector3 up, float len, Vector3 basePos)
        {
            var ray = new Ray(origin, -up);
            s.moonH[i] = local != null && local.RaycastPatches(ray, len, out var hm) ? Vector3.Dot(hm.point - basePos, up) : float.NaN;
            s.patchH[i] = r.patch.Raycast(ray, len, out var hp) ? Vector3.Dot(hp.point - basePos, up) : float.NaN;
        }

        // ------------------------------------------------------------------ output

        static void Summarize(Rec r)
        {
            double c = r.click;
            _sb.Clear();
            _sb.Append("[HandoffProbe] site #").Append(r.id).Append(" ACTIVATION, ms since warm-up start (").Append(r.hover ? "hover" : "click").Append("): ");
            _sb.Append("lod19=").Append(r.lod >= 0 ? (r.lod - c).ToString("0") : "n/a");
            _sb.Append(" | settleDone=").Append((r.settled - c).ToString("0"));
            if (r.lod >= 0) _sb.Append(" (settle window ").Append((r.settled - r.lod).ToString("0")).Append(r.settledOk ? ")" : ", TIMED OUT)");
            _sb.Append(" | seedDone=").Append((r.created - c).ToString("0")).Append(" (main thread ").Append(r.seedMs.ToString("0")).Append(" ms: sampling ").Append(r.sampleMs.ToString("0"))
               .Append(" + patch ").Append(r.buildMs.ToString("0")).Append(")");
            var p = r.patch;
            _sb.Append(" | standbyReady=").Append(r.ready >= 0 ? (r.ready - c).ToString("0") : "n/a");
            if (p != null) _sb.Append(" (last build ").Append(p.LastGenerateWallMs.ToString("0")).Append(" ms wall)");
            _sb.Append(" | queuedClick=").Append(r.queuedAt >= 0 ? (r.queuedAt - c).ToString("0") : "none");
            _sb.Append(" | commit=").Append(r.commit >= 0 ? (r.commit - c).ToString("0") : "n/a");
            if (r.commitNear) _sb.Append(" (moon-patch under capsule ").Append(r.commitWorst.ToString("+0.000;-0.000")).Append(r.rematch ? " m, RE-MATCHED)" : " m)");
            _sb.Append(" | patchLive=").Append((r.live - c).ToString("0"));
            _sb.Append(" | moonCutRequested=").Append(r.cone >= 0 ? (r.cone - c).ToString("0") : "n/a");
            if (r.cut >= 0) _sb.Append(" | moonCutApplied=").Append((r.cut - c).ToString("0")).Append(" (live+").Append((r.cut - r.live).ToString("0")).Append(" ms)");
            else _sb.Append(" | moonCutApplied=NOT SEEN within ").Append(CutTimeoutMs.ToString("0")).Append(" ms");
            _sb.Append(" | first physics tick with: patchCollider=").Append(r.tickLive).Append(" moonCutRequested=").Append(r.tickCone).Append(" moonCutApplied=").Append(r.cut >= 0 ? r.tickCut.ToString() : "n/a");
            _sb.Append(" | firstStroke=").Append(r.firstDig >= 0 ? "+" + (r.firstDig - c).ToString("0") : "pending (separate event)");
            if (r.pushOutAt >= 0) _sb.Append(" | PUSH-OUT lifted ").Append(r.pushOutM.ToString("0.000")).Append(" m at +").Append((r.pushOutAt - r.live).ToString("0")).Append(" ms after live");
            else _sb.Append(" | no push-out");
            if (r.near) _sb.Append(" | player near, patch-local x=").Append(r.lx.ToString("0.0")).Append(" z=").Append(r.lz.ToString("0.0")).Append(" (diggable square +-").Append(InnerHalf.ToString("0")).Append(", patch +-").Append(Half.ToString("0")).Append(")");
            else _sb.Append(" | player not near (x=").Append(r.lx.ToString("0.0")).Append(" z=").Append(r.lz.ToString("0.0")).Append(")");
            Emit(_sb.ToString());
            if (!r.near) return;
            Emit(Format(r, r.pre)); Emit(Format(r, r.post[0])); Emit(Format(r, r.post[1])); Emit(Format(r, r.cutS));
        }
        static string Format(Rec r, Sample s)
        {
            if (!s.valid) return $"    {(s.label ?? "?"),-5} (no sample)";
            var sb = new StringBuilder(512);
            string name = s.support == null ? "none" : s.support.name, type = s.support == null ? "-" : s.support.GetType().Name;
            string kind = s.kind == 1 ? "MOON rolling patch" : s.kind == 2 ? "VOXEL patch chunk" : s.kind == 3 ? "other" : "no support";
            sb.Append("    ").Append(s.label.PadRight(5)).Append(" tick ").Append(s.tick).Append(" f ").Append(s.frame).Append(" +").Append((s.ms - r.click).ToString("0")).Append(" ms | support='").Append(name).Append("' (").Append(type).Append(", ").Append(kind)
              .Append(") | feetUp=").Append(s.feetUp.ToString("+0.000;-0.000")).Append(" velUp=").Append(s.velUp.ToString("+0.00;-0.00")).Append(" grounded fpc=").Append(s.fpcGrounded ? 1 : 0).Append(" cc=").Append(s.ccGrounded ? 1 : 0)
              .Append(" | heights centre moon=").Append(H(s.moonH[0])).Append(" patch=").Append(H(s.patchH[0]))
              .Append(" | moon-patch under capsule: ").Append(D(s, 0)).Append(" [").Append(D(s, 1)).Append(' ').Append(D(s, 2)).Append(' ').Append(D(s, 3)).Append(' ').Append(D(s, 4))
              .Append("] rim: ").Append(D(s, 5)).Append(' ').Append(D(s, 6)).Append(' ').Append(D(s, 7));
            return sb.ToString();
        }

        static string H(float v) => float.IsNaN(v) ? "none" : v.ToString("+0.000;-0.000");

        // Signed difference moon minus patch along local up; "m-only" / "p-only" when only one collider answered, "-" when neither did.
        static string D(Sample s, int i)
        {
            bool m = !float.IsNaN(s.moonH[i]), p = !float.IsNaN(s.patchH[i]);
            if (m && p) return (s.moonH[i] - s.patchH[i]).ToString("+0.000;-0.000");
            return m ? "m-only" : p ? "p-only" : "-";
        }

        /// <summary>Per-stroke detail (dig size investigation, 9 Dec 2026): written to the handoff log file only, never to the Console.</summary>
        public static void OnStrokeDetail(string line) => WriteFile("[HandoffProbe] " + line);

        static void Emit(string line)
        {
            Debug.Log(line);
            WriteFile(line);
        }

        static void WriteFile(string line)
        {
            try
            {
                if (_logPath == null)
                {
                    string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "VoxelPatch"));
                    Directory.CreateDirectory(dir);
                    _logPath = Path.Combine(dir, $"handoff_{DateTime.Now:yyyyMMdd}.log");
                }
                File.AppendAllText(_logPath, DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + "\n");
            }
            catch (Exception) { /* logging must never affect the game */ }
        }
    }
}