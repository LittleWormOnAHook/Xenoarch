using DMI.Xenoarch.Artifacts;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.UI;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// One buried object of the Ceti Beta field (11 Dec 2026, step 4): an artifact or a resource (ore / crystal / salts) hidden in the voxel strata,
    /// or a ruin structure (LiDAR silhouette only, not collectable). Exposure is measured against the live ground: rays down onto the current
    /// surface (moon collision + voxel pit meshes) over its footprint; at 50 % it can be taken (hold E), like <see cref="DMI.Xenoarch.Excavation.BuriedArtifact"/>
    /// (prying before 90 % costs artifact condition). Taken objects are recorded in WorldPersistence so they never respawn.
    /// </summary>
    public sealed class CetiBetaBuriedObject : MonoBehaviour, IInteractable
    {
        public enum Kind { Artifact, Resource, Structure }
        public const float MinExposure = 0.5f, SafeExposure = 0.9f;

        public Kind kind;
        public string worldId;
        public string sourceSiteId;
        public ArtifactDefinition artifact;
        public string itemId;
        public int units = 1;
        public bool ore;
        /// <summary>Visual bounds in this transform's local space.</summary>
        public Bounds localBounds;
        public CetiBetaBuriedField owner;
        public bool Collected { get; private set; }

        public Transform InteractionTransform => transform;
        public float MaxInteractDistance => 3f;

        public Vector3 Centre => transform.TransformPoint(localBounds.center);
        public Vector3 Size => Vector3.Scale(localBounds.size, transform.lossyScale);
        Vector3 Up => owner != null ? owner.Up(Centre) : Vector3.up;
        /// <summary>Half height of the oriented bounds along local planet up.</summary>
        public float HalfHeight => HalfHeightAlong(Up);

        internal float HalfHeightAlong(Vector3 up)
        {
            var e = localBounds.extents;
            return Mathf.Abs(Vector3.Dot(transform.TransformVector(Vector3.right * e.x), up))
                + Mathf.Abs(Vector3.Dot(transform.TransformVector(Vector3.up * e.y), up))
                + Mathf.Abs(Vector3.Dot(transform.TransformVector(Vector3.forward * e.z), up));
        }

        float _expAt = -1f, _exp;
        static readonly RaycastHit[] _hits = new RaycastHit[16];

        Renderer[] _buriedRenderers;
        bool _hiddenUntilExcavated;
        float _nextRevealProbe;

        internal void HideUntilExcavated()
        {
            _buriedRenderers = GetComponentsInChildren<Renderer>();
            _hiddenUntilExcavated = true;
            foreach (var renderer in _buriedRenderers) renderer.forceRenderingOff = true;
        }

        public float Exposure
        {
            get
            {
                if (Collected || _hiddenUntilExcavated) return 0f;
                // Once fully excavated and released, contact with the pit floor must not make it buried again.
                // The interaction ray still has to reach its collider, so terrain continues to block pickup.
                if (_released) return 1f;
                if (_expAt >= 0f && Time.time - _expAt < 0.25f) return _exp;
                _expAt = Time.time; _exp = MeasureExposure();
                return _exp;
            }
        }

        float MeasureExposure()
        {
            var up = Up; var c = Centre; float half = Mathf.Max(0.05f, HalfHeight);
            var ax = Vector3.ProjectOnPlane(transform.right, up); if (ax.sqrMagnitude < 1e-4f) ax = Vector3.ProjectOnPlane(transform.forward, up);
            ax.Normalize(); var az = Vector3.Cross(up, ax);
            var sz = Size; float hx = Mathf.Max(0.05f, (ore ? half : sz.x * 0.5f) * 0.6f), hz = Mathf.Max(0.05f, (ore ? half : sz.z * 0.5f) * 0.6f);
            var rig = DMI.Xenoarch.Player.PlayerRigLocator.Find();
            var root = rig != null ? rig.Root : null;
            float sum = 0f;
            for (int k = 0; k < 5; k++)
            {
                var o = k == 0 ? Vector3.zero : ax * (k == 1 || k == 2 ? hx : -hx) + az * (k == 1 || k == 3 ? hz : -hz);
                var from = c + o + up * (half + 10f);
                float dist = 10f + half * 2f + 30f;
                int n = Physics.RaycastNonAlloc(from, -up, _hits, dist, ~0, QueryTriggerInteraction.Ignore);
                float best = float.MaxValue; Vector3 hp = default;
                for (int i = 0; i < n; i++)
                {
                    var col = _hits[i].collider;
                    if (col == null || col.transform.IsChildOf(transform) || (root != null && col.transform.IsChildOf(root))) continue;
                    if (col.GetComponentInParent<CetiBetaBuriedObject>() != null) continue;   // another buried object / ruin, not ground
                    if (_hits[i].distance < best) { best = _hits[i].distance; hp = _hits[i].point; }
                }
                if (best == float.MaxValue) continue; // A missing collider sample cannot confirm exposure.
                float ground = Vector3.Dot(hp - c, up);                   // ground height relative to the centre
                sum += Mathf.Clamp01((half - ground) / (2f * half));
            }
            return sum / 5f;
        }

        // ---- dug-up fall (11 Dec 2026, Ceti polish B): a pickable item (ore / resource / artifact, never a ruin structure) that is completely
        // dug up waits 0.5 s, then is released to physics and drops onto the pit floor. Kinematic (no Rigidbody) while buried or during the pause.
        public const float DugUpExposure = 0.95f, FallPause = 0.5f;
        float _dugUpSince = -1f;
        bool _released;
        public bool Released => _released;

        void Update()
        {
            if (_released || Collected) return;
            bool editedNearby = owner == null || owner.HasEditedGroundNear(Centre, Size.magnitude);
            if (_hiddenUntilExcavated && editedNearby && Time.time >= _nextRevealProbe)
            {
                _nextRevealProbe = Time.time + 0.25f;
                float exposure = MeasureExposure();
                if (exposure > 0.01f)
                {
                    _hiddenUntilExcavated = false;
                    _expAt = Time.time;
                    _exp = exposure;
                    foreach (var renderer in _buriedRenderers)
                        if (renderer != null) renderer.forceRenderingOff = false;
                    _buriedRenderers = null;
                }
            }
            if (kind == Kind.Structure) return;
            if (!editedNearby)
            {
                _dugUpSince = -1f;
                return;
            }
            if (Exposure < DugUpExposure) { _dugUpSince = -1f; return; }
            if (_dugUpSince < 0f) { _dugUpSince = Time.time; return; }
            if (Time.time - _dugUpSince < FallPause) return;
            if (!FloorBelow()) return;   // ground-hit guard: wait until solid ground (pit floor / moon) is under it
            Release();
        }

        /// <summary>Solid, non-trigger ground within 30 m straight down from the item's bottom (its own and other buried objects' colliders ignored).</summary>
        bool FloorBelow()
        {
            var up = Up;
            var from = Centre - up * Mathf.Max(0f, HalfHeight - 0.02f);
            int n = Physics.RaycastNonAlloc(from, -up, _hits, 30f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var col = _hits[i].collider;
                if (col == null || col.transform.IsChildOf(transform)) continue;
                if (col.GetComponentInParent<CetiBetaBuriedObject>() != null) continue;
                return true;
            }
            return false;
        }

        void Release()
        {
            _released = true;
            var solid = gameObject.AddComponent<BoxCollider>();   // the existing trigger box stays for the pickup interaction
            solid.isTrigger = false; solid.center = localBounds.center; solid.size = Vector3.Max(localBounds.size * 0.9f, Vector3.one * 0.08f);
            var rb = gameObject.AddComponent<Rigidbody>();
            var sz = Size;
            rb.mass = Mathf.Clamp(sz.x * sz.y * sz.z * 1500f, 0.5f, 200f);
            rb.linearDamping = 0.3f; rb.angularDamping = 0.8f;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.isKinematic = false; rb.useGravity = true;   // Physics.gravity is the moon's gravity while on the surface
            rb.angularVelocity = Random.insideUnitSphere * 0.6f;
            Debug.Log($"[CetiBeta Buried] {name} dug up ({Exposure:P0}): released to gravity after {FallPause:0.0} s");
        }

        public float GetPriority(in InteractionContext c)
        {
            if (Collected || kind == Kind.Structure || c.Session == null) return -1f;
            return Exposure >= MinExposure ? 2f : -1f;
        }

        string ItemName(in InteractionContext c)
        {
            if (kind == Kind.Artifact) return artifact != null ? artifact.unidentifiedName : "object";
            return c.Session != null && c.Session.Items != null && c.Session.Items.TryGetItem(itemId, out var d) ? d.DisplayNameOrId : itemId;
        }

        float PryLoss(float e) => artifact == null || e >= SafeExposure ? 0f : 0.25f * artifact.fragility * (SafeExposure - e) / (SafeExposure - MinExposure);

        public string GetPrompt(in InteractionContext c)
        {
            float e = Exposure; string name = ItemName(c);
            if (kind == Kind.Resource) return e >= SafeExposure ? $"Collect {name} x{units}" : $"Pry loose {name} x{units} ({e:P0} exposed)";
            if (e >= SafeExposure) return $"Recover {name}";
            return $"Pry out {name} ({e:P0} exposed, about -{PryLoss(e):P0} condition; Ultrasonic Brush to {SafeExposure:P0} for a clean lift)";
        }

        public float GetHoldDuration(in InteractionContext c)
        {
            if (kind == Kind.Resource) return 0.8f;
            return 1.2f + 1.3f * Mathf.Clamp01((SafeExposure - Exposure) / (SafeExposure - MinExposure));
        }

        public bool TryInteract(in InteractionContext c)
        {
            var s = c.Session;
            if (s == null || Collected || kind == Kind.Structure) return false;
            float e = Exposure;
            if (e < MinExposure) return false;
            string body = owner != null && !string.IsNullOrEmpty(owner.BodyId) ? owner.BodyId : TonysMoonIds.BodyId;
            if (kind == Kind.Artifact)
            {
                if (artifact == null) return false;
                if (s.Inventory.FreeSlots <= 0) { Toast.Show("Backpack is full. Make room (or send items to the ship) to recover this find."); return false; }
                float cond = Mathf.Max(0.05f, artifact.buriedCondition - PryLoss(e));
                string siteId = !string.IsNullOrEmpty(sourceSiteId) ? sourceSiteId : (TonysMoonIds.IsBody(body) ? TonysMoonIds.DigSiteId : null);
                var inst = s.Artifacts.Recover(artifact, cond, siteId, body);
                if (inst == null || !s.Inventory.AddInstance(artifact.Id, inst.instanceId)) { Debug.LogWarning("[CetiBeta Buried] recovery failed (inventory)"); return false; }
                string quality = cond >= 0.9f ? "pristine" : cond >= 0.7f ? "good" : cond >= 0.4f ? "worn" : "badly damaged";
                Toast.Show($"RECOVERED: {artifact.unidentifiedName} ({quality}, condition {cond:P0}). Research it in the ship's lab.", 5f);
                Debug.Log($"[CetiBeta Buried] recovered {artifact.Id} ({name}) as {inst.instanceId} at {e:P0} exposure");
                Finish(s);
                return true;
            }
            string label = ItemName(c);
            int left = s.Inventory.Add(itemId, units, body, worldId, 0f);
            if (left == units)
            {
                OverflowPrompt.OfferWorld(itemId, units, body, worldId,
                    $"Backpack is full. Send {label} x{units} to the ship, or stash it in a nearby shuttle or rover.",
                    sent =>
                    {
                        if (this == null || sent <= 0) return;
                        units -= sent;
                        if (units <= 0) Finish(XenoarchRuntimeSession());
                    });
                return false;
            }
            int got = units - left;
            if (left > 0)
            {
                units = left;
                Toast.Show($"Collected {label} x{got}; {left} remain here. Make room to collect the rest.");
                return true;
            }
            Toast.Show($"Collected {label} x{got}. Refine it in the ship's refiner.");
            Finish(s);
            return true;
        }

        static DMI.Xenoarch.Core.GameSession XenoarchRuntimeSession() => DMI.Xenoarch.Core.XenoarchRuntime.Session;

        void Finish(DMI.Xenoarch.Core.GameSession s)
        {
            Collected = true;
            if (owner != null && !string.IsNullOrEmpty(worldId))
                DMI.Xenoarch.Excavation.Lidar.LidarPois.Remove(owner.BodyId, DMI.Xenoarch.Excavation.Lidar.LidarMaterials.StableHash(worldId));
            if (s != null && s.World != null && !string.IsNullOrEmpty(worldId)) s.World.MarkConsumed(worldId);
            if (owner != null) owner.NotifyChanged();
            Destroy(gameObject);
        }
    }
}
