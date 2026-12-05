using DMI.Xenoarch.Player;
using UnityEngine;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Hanging-chain sway and player push for PFB_Chains_2. Idle motion is a damped pendulum
    /// with a small sine/Perlin drive and a shared ship-drift lean. Walking into a chain adds an
    /// impulse so it swings out of the way and settles back. No Rigidbody, joints, or per-frame
    /// allocations. Camera-distance and visibility gated, except a nearby player always updates
    /// the chains they can reach.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Xenoarch/Ship/Hanging Sway")]
    public sealed class HangingSway : MonoBehaviour
    {
        const string PivotPrefix = "Pivot_";
        const string ChainNamePrefix = "SM_LChainD1";

        [System.Serializable]
        public struct Chain
        {
            public Transform pivot;
            public Renderer renderer;
        }

        [Header("Sway")]
        [Tooltip("Peak lean from each chain's own idle drive, in degrees.")]
        [Range(0f, 25f)] public float amplitude = 2.2f;

        [Tooltip("Period of the primary idle swing, in seconds.")]
        [Range(0.4f, 20f)] public float period = 5.5f;

        [Tooltip("Shared lean every chain takes together, as if the ship is drifting. Degrees.")]
        [Range(0f, 15f)] public float shipDrift = 1f;

        [Tooltip("Period of the shared ship-drift lean, in seconds.")]
        [Range(1f, 40f)] public float shipDriftPeriod = 8f;

        [Tooltip("How much each chain's phase and frequency wander. 0 = lock-step, 1 = typical, 2 = wild.")]
        [Range(0f, 2f)] public float randomness = 1f;

        [Header("Pendulum")]
        [Tooltip("Restoring gravity in m/s^2. Higher returns to hanging faster.")]
        [Range(0.5f, 25f)] public float gravity = 9.81f;

        [Tooltip("Velocity damping (1/s). About 2.5 settles a push in 2-4 seconds.")]
        [Range(0.1f, 12f)] public float damping = 2.5f;

        [Tooltip("Maximum swing from vertical, in degrees.")]
        [Range(5f, 80f)] public float maxAngle = 40f;

        [Header("Player push")]
        [Tooltip("How hard a walking player knocks the chain (deg/s per m/s, scaled by lever).")]
        [Range(0f, 40f)] public float pushStrength = 10f;

        [Tooltip("Chain thickness used for the player-overlap test, in meters.")]
        [Range(0.02f, 0.6f)] public float chainRadius = 0.12f;

        [Header("Performance")]
        [Tooltip("Skip updates when the camera is farther than this, in meters, unless the player is in reach. 0 = never cull by distance.")]
        [Range(0f, 200f)] public float maxDistance = 40f;

        [Tooltip("Hanging meshes and the top pivots they swing from. Filled by the setup menu; rebuilt at play if empty.")]
        public Chain[] chains;

        struct Live
        {
            public float phaseX1, phaseX2, phaseZ1, phaseZ2, freqMul, noiseSeed;
            public Quaternion rest;
            public bool hasRest;
            public float angX, angZ, velX, velZ, length;
        }

        Live[] _live;
        Camera _cam;
        FirstPersonController _player;
        CharacterController _cc;
        float _nextCamSearch, _nextPlayerSearch;
        bool _bound;

        [ContextMenu("Apply Subtle Defaults")]
        public void ApplySubtleDefaults()
        {
            amplitude = 2.2f;
            period = 5.5f;
            shipDrift = 1f;
            shipDriftPeriod = 8f;
            randomness = 1f;
            gravity = 9.81f;
            damping = 2.5f;
            maxAngle = 40f;
            pushStrength = 10f;
            chainRadius = 0.12f;
            maxDistance = 40f;
        }

        [ContextMenu("Apply Extreme Preset")]
        public void ApplyExtremePreset()
        {
            amplitude = 18f;
            period = 1.6f;
            shipDrift = 8f;
            shipDriftPeriod = 3f;
            randomness = 1.6f;
            gravity = 6f;
            damping = 1.0f;
            maxAngle = 70f;
            pushStrength = 20f;
            chainRadius = 0.16f;
            maxDistance = 80f;
        }

        void Awake()
        {
            // Chains are visual only: nothing here may block or wedge the player.
            DisableChainColliders(transform);
        }

        /// <summary>
        /// Turns off every solid (non-trigger) collider under <paramref name="root"/>. Chain collision proxies
        /// (MeshColliders on the links and mounts) can pin a CharacterController; the chains swing out of the
        /// way instead. Safe to call on any copy of the prop. Returns how many colliders were disabled.
        /// </summary>
        public static int DisableChainColliders(Transform root)
        {
            if (root == null) return 0;
            var cols = root.GetComponentsInChildren<Collider>(true);
            int off = 0;
            for (int i = 0; i < cols.Length; i++)
            {
                var c = cols[i];
                if (c == null || c.isTrigger || !c.enabled) continue;
                c.enabled = false;
                off++;
            }
            return off;
        }
        void OnEnable()
        {
            _bound = false;
        }

        void OnDisable()
        {
            RestoreRest();
            _bound = false;
        }

        void OnValidate()
        {
            period = Mathf.Max(0.05f, period);
            shipDriftPeriod = Mathf.Max(0.05f, shipDriftPeriod);
            gravity = Mathf.Max(0.01f, gravity);
            damping = Mathf.Max(0.01f, damping);
            maxAngle = Mathf.Max(1f, maxAngle);
        }

        void Start()
        {
            EnsureBound(allowCreatePivots: true);
        }

        void LateUpdate()
        {
            if (!_bound) EnsureBound(allowCreatePivots: true);
            if (!_bound) return;
            Tick(Time.time, Time.deltaTime);
        }

        void EnsureBound(bool allowCreatePivots)
        {
            if (chains == null || chains.Length == 0)
                chains = Discover(allowCreatePivots);

            int n = chains != null ? chains.Length : 0;
            if (n == 0)
            {
                _live = System.Array.Empty<Live>();
                _bound = false;
                return;
            }

            if (allowCreatePivots) RepairMissing();
            if (allowCreatePivots) AttachMainPivots();

            n = chains != null ? chains.Length : 0;
            if (n == 0)
            {
                _live = System.Array.Empty<Live>();
                _bound = false;
                return;
            }

            _live = new Live[n];
            for (int i = 0; i < n; i++)
                Seed(ref _live[i], chains[i], i);
            _bound = true;
        }

        const string MainPivotPrefix = "Pivot_Main";

        static bool IsMainObjectName(string name)
        {
            return !string.IsNullOrEmpty(name)
                   && name.Equals("Main", System.StringComparison.OrdinalIgnoreCase);
        }

        static bool IsMainPivot(Transform t)
        {
            return t != null && t.name.StartsWith(MainPivotPrefix, System.StringComparison.Ordinal);
        }

        /// <summary>
        /// Variant PFB_Chains_2 2 names the long hanging-chain meshes Main. Those sit inside
        /// nested mount prefabs, so a prefab-asset reparent does not persist. At play we wrap
        /// each Main's group (the "Hanging Chains" parent) with a pivot at the top of Main.
        /// Existing per-strand Pivot_SM_LChainD1 entries stay and still sway locally.
        /// No-op when no Main objects are present (other chain prefabs are unchanged).
        /// </summary>
        void AttachMainPivots()
        {
            var all = GetComponentsInChildren<Transform>(true);
            var mains = new System.Collections.Generic.List<Transform>(8);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i] != transform && IsMainObjectName(all[i].name))
                    mains.Add(all[i]);
            }
            if (mains.Count == 0) return;

            // Drop leftover empty Pivot_Main objects from a failed prefab-edit attempt.
            for (int i = all.Length - 1; i >= 0; i--)
            {
                var t = all[i];
                if (!IsMainPivot(t)) continue;
                bool hasMain = false;
                for (int m = 0; m < mains.Count; m++)
                {
                    if (mains[m] != null && mains[m].IsChildOf(t)) { hasMain = true; break; }
                }
                if (hasMain) continue;
                if (Application.isPlaying) Destroy(t.gameObject);
                else DestroyImmediate(t.gameObject);
            }

            var groups = new System.Collections.Generic.List<Transform>(8);
            for (int i = 0; i < mains.Count; i++)
            {
                if (mains[i] == null) continue;
                var g = mains[i].parent;
                while (g != null && g.parent != null && g.parent != transform && !IsMainPivot(g.parent))
                    g = g.parent;
                if (g == null || g == transform) g = mains[i];
                if (!groups.Contains(g)) groups.Add(g);
            }

            var extra = new System.Collections.Generic.List<Chain>(groups.Count);
            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                if (g == null) continue;
                Transform pivot;
                if (IsMainPivot(g.parent))
                {
                    pivot = g.parent;
                }
                else
                {
                    Transform mainInGroup = null;
                    for (int m = 0; m < mains.Count; m++)
                    {
                        if (mains[m] == null) continue;
                        if (mains[m] == g || mains[m].IsChildOf(g)) { mainInGroup = mains[m]; break; }
                    }
                    Vector3 worldTop = CombinedWorldTop(mainInGroup != null ? mainInGroup : g);
                    var parent = g.parent;
                    int index = g.GetSiblingIndex();
                    string pname = groups.Count == 1 ? MainPivotPrefix : (MainPivotPrefix + (i == 0 ? "" : " (" + i + ")"));
                    var go = new GameObject(pname);
                    pivot = go.transform;
                    pivot.SetParent(parent, false);
                    Quaternion prot = parent != null ? parent.rotation : Quaternion.identity;
                    pivot.SetPositionAndRotation(worldTop, prot);
                    g.SetParent(pivot, true);
                    pivot.SetSiblingIndex(index);
                }

                bool listed = false;
                if (chains != null)
                {
                    for (int c = 0; c < chains.Length; c++)
                    {
                        if (chains[c].pivot == pivot) { listed = true; break; }
                    }
                }
                if (listed) continue;
                extra.Add(new Chain { pivot = pivot, renderer = LowestRenderer(pivot) });
            }

            if (extra.Count == 0) return;
            int old = chains != null ? chains.Length : 0;
            var merged = new Chain[old + extra.Count];
            if (old > 0) System.Array.Copy(chains, merged, old);
            for (int i = 0; i < extra.Count; i++) merged[old + i] = extra[i];
            chains = merged;
        }

        static Vector3 CombinedWorldTop(Transform t)
        {
            var rends = t.GetComponentsInChildren<Renderer>(true);
            bool any = false;
            Bounds b = default;
            for (int i = 0; i < rends.Length; i++)
            {
                if (rends[i] == null) continue;
                if (!any) { b = rends[i].bounds; any = true; }
                else b.Encapsulate(rends[i].bounds);
            }
            if (any) return new Vector3(b.center.x, b.max.y, b.center.z);
            return TopPoint(t);
        }

        static Renderer LowestRenderer(Transform t)
        {
            var rends = t.GetComponentsInChildren<Renderer>(true);
            Renderer best = null;
            float minY = float.MaxValue;
            for (int i = 0; i < rends.Length; i++)
            {
                if (rends[i] == null) continue;
                float y = rends[i].bounds.min.y;
                if (best == null || y < minY) { best = rends[i]; minY = y; }
            }
            return best;
        }

        Chain[] Discover(bool allowCreatePivots)
        {
            var found = new System.Collections.Generic.List<Transform>(8);
            CollectHangings(transform, found);
            var list = new System.Collections.Generic.List<Chain>(found.Count);
            for (int i = 0; i < found.Count; i++)
            {
                var hanging = found[i];
                if (IsPivot(hanging.parent))
                    list.Add(Make(hanging.parent, hanging));
                else if (allowCreatePivots)
                    list.Add(Make(Wrap(hanging), hanging));
            }
            return list.ToArray();
        }

        void RepairMissing()
        {
            for (int i = 0; i < chains.Length; i++)
            {
                var c = chains[i];
                if (c.pivot != null) continue;
                if (c.renderer == null) continue;
                var hanging = c.renderer.transform;
                if (IsPivot(hanging.parent))
                    c.pivot = hanging.parent;
                else
                    c.pivot = Wrap(hanging);
                chains[i] = c;
            }
        }

        /// <summary>
        /// Recurses the hierarchy for hanging meshes (they may sit under ceiling mounts, not the prefab root).
        /// </summary>
        public static void CollectHangings(Transform t, System.Collections.Generic.List<Transform> list)
        {
            if (t == null) return;
            if (IsPivot(t))
            {
                var hanging = FindHangingUnder(t);
                if (hanging != null) list.Add(hanging);
                return;
            }
            if (IsHangingName(t.name))
            {
                list.Add(t);
                return;
            }
            int count = t.childCount;
            for (int i = 0; i < count; i++)
                CollectHangings(t.GetChild(i), list);
        }

        static Chain Make(Transform pivot, Transform hanging)
        {
            return new Chain
            {
                pivot = pivot,
                renderer = hanging != null ? hanging.GetComponent<Renderer>() : null
            };
        }

        static bool IsPivot(Transform t)
        {
            return t != null && t.name.StartsWith(PivotPrefix, System.StringComparison.Ordinal);
        }

        public static bool IsHangingName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (name[0] == 'C') return false;
            if (name == ChainNamePrefix) return true;
            return name.StartsWith(ChainNamePrefix + " ", System.StringComparison.Ordinal);
        }

        static Transform FindHangingUnder(Transform pivot)
        {
            int count = pivot.childCount;
            for (int i = 0; i < count; i++)
            {
                var c = pivot.GetChild(i);
                if (IsHangingName(c.name)) return c;
            }
            return count > 0 ? pivot.GetChild(0) : null;
        }

        /// <summary>
        /// Places an identity-rotation pivot at the mesh's top (local max Y) and reparents the hanging
        /// object, preserving its world pose.
        /// </summary>
        public static Transform Wrap(Transform hanging)
        {
            var parent = hanging.parent;
            int index = hanging.GetSiblingIndex();
            var go = new GameObject(PivotPrefix + hanging.name);
            var pivot = go.transform;
            pivot.SetParent(parent, false);
            Quaternion rot = parent != null ? parent.rotation : Quaternion.identity;
            pivot.SetPositionAndRotation(TopPoint(hanging), rot);
            hanging.SetParent(pivot, true);
            pivot.SetSiblingIndex(index);
            return pivot;
        }

        /// <summary>
        /// World-space attach point at the top of the hanging mesh (mesh-local max Y, x/z at the bounds centre).
        /// Falls back to the renderer's world AABB max Y when no mesh is present.
        /// </summary>
        public static Vector3 TopPoint(Transform hanging)
        {
            var mf = hanging.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                Bounds b = mf.sharedMesh.bounds;
                var localTop = new Vector3(b.center.x, b.max.y, b.center.z);
                return hanging.TransformPoint(localTop);
            }
            var rend = hanging.GetComponent<Renderer>();
            if (rend != null)
            {
                Bounds b = rend.bounds;
                return new Vector3(b.center.x, b.max.y, b.center.z);
            }
            return hanging.position;
        }

        void Seed(ref Live live, Chain chain, int index)
        {
            var pivot = chain.pivot;
            live.rest = Quaternion.identity;
            live.hasRest = pivot != null;
            if (pivot != null) live.rest = pivot.localRotation;
            live.angX = live.angZ = live.velX = live.velZ = 0f;
            live.length = MeasureLength(chain);
            float r = Mathf.Clamp(randomness, 0f, 2f);
            live.phaseX1 = index * 2.3999632f;
            live.phaseX2 = index * 2.0943951f + 0.70f;
            live.phaseZ1 = index * 1.3241076f + 1.31f;
            live.phaseZ2 = index * 2.7113148f + 2.09f;
            live.freqMul = 1f + (Hash01(index * 17 + 3) - 0.5f) * 0.35f * r;
            live.noiseSeed = Hash01(index * 31 + 9) * 16f;
        }

        static float MeasureLength(Chain chain)
        {
            if (chain.pivot == null) return 1f;
            if (chain.renderer != null)
            {
                Bounds b = chain.renderer.bounds;
                var bottom = new Vector3(b.center.x, b.min.y, b.center.z);
                return Mathf.Max(0.15f, Vector3.Distance(chain.pivot.position, bottom));
            }
            if (chain.pivot.childCount > 0)
                return Mathf.Max(0.15f, Vector3.Distance(chain.pivot.position, chain.pivot.GetChild(0).position) + 0.3f);
            return 1f;
        }

        static float Hash01(int i)
        {
            float x = i * 0.128381287f + 0.6180339887f;
            return x - Mathf.Floor(x);
        }

        void Tick(float time, float dt)
        {
            if (dt <= 0f) return;
            if (dt > 0.05f) dt = 0.05f;

            bool playerNear = CachePlayer() && PlayerInReach();
            if (!playerNear && !WithinRange()) return;

            float driftW = (2f * Mathf.PI) / shipDriftPeriod;
            float driftX = shipDrift * Mathf.Sin(time * driftW);
            float driftZ = shipDrift * 0.7f * Mathf.Sin(time * driftW * 0.73f + 1.17f);

            float amp = amplitude;
            float baseW = (2f * Mathf.PI) / period;
            float rand = randomness;
            float k = gravity; // used with length as omega^2 = g / L
            float damp = damping;
            float maxA = maxAngle;
            bool havePlayer = _cc != null && _cc.enabled && _cc.gameObject.activeInHierarchy;

            Vector3 capBottom = default, capTop = default, move = default;
            float capRadius = 0.3f, speed = 0f;
            if (havePlayer)
            {
                BuildCapsule(_cc, out capBottom, out capTop, out capRadius);
                if (_player != null)
                {
                    move = _player.PlanarVelocity;
                    speed = _player.PlanarSpeed;
                }
                else
                {
                    move = _cc.velocity;
                    move.y = 0f;
                    speed = move.magnitude;
                }
            }

            int n = chains.Length;
            for (int i = 0; i < n; i++)
            {
                var c = chains[i];
                if (c.pivot == null) continue;

                ref var live = ref _live[i];
                if (!live.hasRest)
                {
                    live.rest = c.pivot.localRotation;
                    live.hasRest = true;
                }
                if (live.length < 0.15f) live.length = MeasureLength(c);

                bool pushed = false;
                if (havePlayer)
                    pushed = TryPush(ref live, c, capBottom, capTop, capRadius, move, speed);

                bool visible = c.renderer == null || c.renderer.isVisible;
                if (!visible && !pushed && !playerNear) continue;

                float w = baseW * live.freqMul;
                float idleX = amp * (
                    0.62f * Mathf.Sin(time * w + live.phaseX1) +
                    0.23f * Mathf.Sin(time * w * 1.71f + live.phaseX2) +
                    0.15f * rand * (Mathf.PerlinNoise(time * 0.17f * live.freqMul, live.noiseSeed) * 2f - 1f));
                float idleZ = amp * (
                    0.54f * Mathf.Sin(time * w * 0.91f + live.phaseZ1) +
                    0.20f * Mathf.Sin(time * w * 1.37f + live.phaseZ2) +
                    0.15f * rand * (Mathf.PerlinNoise(live.noiseSeed + 3.1f, time * 0.13f * live.freqMul) * 2f - 1f));
                idleX += driftX;
                idleZ += driftZ;

                // Gravity restores toward vertical; a weaker term tracks the idle lean.
                float omega2 = k / live.length; // rad/s^2
                const float Rad2Deg = Mathf.Rad2Deg;
                float accX = -omega2 * Mathf.Sin(live.angX * Mathf.Deg2Rad) * Rad2Deg
                             - damp * live.velX
                             + omega2 * (idleX - live.angX) * 0.35f;
                float accZ = -omega2 * Mathf.Sin(live.angZ * Mathf.Deg2Rad) * Rad2Deg
                             - damp * live.velZ
                             + omega2 * (idleZ - live.angZ) * 0.35f;

                live.velX += accX * dt;
                live.velZ += accZ * dt;
                live.angX += live.velX * dt;
                live.angZ += live.velZ * dt;

                if (live.angX > maxA) { live.angX = maxA; if (live.velX > 0f) live.velX = 0f; }
                else if (live.angX < -maxA) { live.angX = -maxA; if (live.velX < 0f) live.velX = 0f; }
                if (live.angZ > maxA) { live.angZ = maxA; if (live.velZ > 0f) live.velZ = 0f; }
                else if (live.angZ < -maxA) { live.angZ = -maxA; if (live.velZ < 0f) live.velZ = 0f; }

                c.pivot.localRotation = live.rest * Quaternion.Euler(live.angX, 0f, live.angZ);
            }
        }

        bool TryPush(ref Live live, Chain chain, Vector3 capBottom, Vector3 capTop, float capRadius, Vector3 move, float speed)
        {
            Vector3 top = chain.pivot.position;
            Vector3 down = chain.pivot.rotation * Vector3.down;
            Vector3 bottom = top + down * live.length;
            Vector3 closestSeg, closestCap;
            ClosestPointsOnSegments(top, bottom, capBottom, capTop, out closestSeg, out closestCap);
            float dist = Vector3.Distance(closestSeg, closestCap);
            float reach = capRadius + chainRadius;
            if (dist >= reach) return false;

            Vector3 away = move;
            away.y = 0f;
            if (away.sqrMagnitude < 0.0001f)
            {
                away = closestSeg - closestCap;
                away.y = 0f;
            }
            if (away.sqrMagnitude < 1e-8f) return false;
            away.Normalize();

            // Prefer swinging away from the player, even if they back up.
            Vector3 fromPlayer = closestSeg - closestCap;
            fromPlayer.y = 0f;
            if (fromPlayer.sqrMagnitude > 1e-8f)
            {
                fromPlayer.Normalize();
                away = (away + fromPlayer).normalized;
            }

            Vector3 r = closestSeg - top;
            if (r.sqrMagnitude < 1e-6f) r = down * (live.length * 0.5f);
            Vector3 worldTorque = Vector3.Cross(r, away);
            var parent = chain.pivot.parent;
            Quaternion worldToLocal = parent != null ? Quaternion.Inverse(parent.rotation) : Quaternion.identity;
            Vector3 localTorque = worldToLocal * worldTorque;

            float depth = 1f - dist / reach;
            if (depth < 0f) depth = 0f;
            float inertia = live.length * live.length;
            float impulse = pushStrength * (speed + 0.6f) * (0.35f + 0.65f * depth) / inertia;
            live.velX += localTorque.x * impulse;
            live.velZ += localTorque.z * impulse;
            return true;
        }

        static void BuildCapsule(CharacterController cc, out Vector3 bottom, out Vector3 top, out float radius)
        {
            radius = cc.radius;
            float height = Mathf.Max(cc.height, radius * 2f);
            Vector3 worldCenter = cc.transform.TransformPoint(cc.center);
            Vector3 up = cc.transform.up;
            float half = height * 0.5f - radius;
            if (half < 0f) half = 0f;
            bottom = worldCenter - up * half;
            top = worldCenter + up * half;
        }

        static void ClosestPointsOnSegments(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1, out Vector3 pa, out Vector3 pb)
        {
            Vector3 A = a1 - a0;
            Vector3 B = b1 - b0;
            Vector3 r = a0 - b0;
            float aa = Vector3.Dot(A, A);
            float bb = Vector3.Dot(B, B);
            float ab = Vector3.Dot(A, B);
            float ra = Vector3.Dot(r, A);
            float rb = Vector3.Dot(r, B);
            const float Eps = 1e-8f;
            float s, t;
            if (aa < Eps && bb < Eps)
            {
                pa = a0; pb = b0; return;
            }
            if (aa < Eps)
            {
                s = 0f;
                t = Mathf.Clamp01(rb / bb);
            }
            else if (bb < Eps)
            {
                t = 0f;
                s = Mathf.Clamp01(-ra / aa);
            }
            else
            {
                float denom = aa * bb - ab * ab;
                if (denom < Eps) s = 0f;
                else s = Mathf.Clamp01((ab * rb - ra * bb) / denom);
                t = (ab * s + rb) / bb;
                if (t < 0f)
                {
                    t = 0f;
                    s = Mathf.Clamp01(-ra / aa);
                }
                else if (t > 1f)
                {
                    t = 1f;
                    s = Mathf.Clamp01((ab - ra) / aa);
                }
            }
            pa = a0 + A * s;
            pb = b0 + B * t;
        }

        bool PlayerInReach()
        {
            if (_cc == null) return false;
            Vector3 p = _cc.transform.position;
            // Cheap first test against the prefab root, then the chain tops.
            float pad = 3f + _cc.radius;
            if ((p - transform.position).sqrMagnitude <= (maxDistance > 0f ? maxDistance * maxDistance : 40f * 40f))
            {
                // Tight test: any chain segment within a generous reach of the capsule.
                BuildCapsule(_cc, out var capBottom, out var capTop, out var capRadius);
                float reach = capRadius + chainRadius + 0.75f;
                float reachSq = reach * reach;
                int n = chains.Length;
                for (int i = 0; i < n; i++)
                {
                    var c = chains[i];
                    if (c.pivot == null) continue;
                    Vector3 top = c.pivot.position;
                    float len = (_live != null && i < _live.Length && _live[i].length > 0.15f) ? _live[i].length : 2f;
                    Vector3 bottom = top + c.pivot.rotation * Vector3.down * len;
                    ClosestPointsOnSegments(top, bottom, capBottom, capTop, out var ps, out var pc);
                    if ((ps - pc).sqrMagnitude <= reachSq) return true;
                }
            }
            return false;
        }

        bool CachePlayer()
        {
            if (_player != null && _cc != null && _cc.enabled) return true;
            if (Time.unscaledTime < _nextPlayerSearch) return _cc != null;
            _nextPlayerSearch = Time.unscaledTime + 0.5f;
            _player = FindAnyObjectByType<FirstPersonController>();
            if (_player != null) _cc = _player.GetComponent<CharacterController>();
            else _cc = FindAnyObjectByType<CharacterController>();
            return _cc != null;
        }

        bool WithinRange()
        {
            if (maxDistance <= 0f) return true;
            var cam = CachedCamera();
            if (cam == null) return true;
            float maxSq = maxDistance * maxDistance;
            return (cam.transform.position - transform.position).sqrMagnitude <= maxSq;
        }

        Camera CachedCamera()
        {
            if (_cam != null && _cam.isActiveAndEnabled) return _cam;
            if (Time.unscaledTime < _nextCamSearch) return _cam;
            _nextCamSearch = Time.unscaledTime + 1f;
            _cam = Camera.main;
            if (_cam != null && _cam.isActiveAndEnabled) return _cam;
            var all = Camera.allCameras;
            for (int i = 0; i < all.Length; i++)
            {
                var c = all[i];
                if (c != null && c.isActiveAndEnabled)
                {
                    _cam = c;
                    return _cam;
                }
            }
            _cam = null;
            return null;
        }

        void RestoreRest()
        {
            if (chains == null || _live == null) return;
            int n = chains.Length < _live.Length ? chains.Length : _live.Length;
            for (int i = 0; i < n; i++)
            {
                if (chains[i].pivot != null && _live[i].hasRest)
                    chains[i].pivot.localRotation = _live[i].rest;
            }
        }

        void OnDrawGizmosSelected()
        {
            if (chains == null) return;
            Gizmos.color = new Color(0.45f, 0.85f, 1f, 0.9f);
            for (int i = 0; i < chains.Length; i++)
            {
                var c = chains[i];
                if (c.pivot == null) continue;
                Vector3 p = c.pivot.position;
                Gizmos.DrawWireSphere(p, 0.04f);
                if (c.renderer != null)
                    Gizmos.DrawLine(p, c.renderer.bounds.center);
                else if (c.pivot.childCount > 0)
                    Gizmos.DrawLine(p, c.pivot.GetChild(0).position);
            }
        }
    }
}
