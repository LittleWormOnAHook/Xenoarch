using System.Collections;
using System.Collections.Generic;
using DMI.Xenoarch.Excavation;
using DMI.Xenoarch.Excavation.Lidar;
using DMI.Xenoarch.Galaxy;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// Ceti Beta Moon buried objects + live LiDAR 6 provider (11 Dec 2026, main-game step 4). Made and destroyed by <see cref="CetiBetaVoxelDigHost"/>
    /// with the dig field. Once the adopted site is ready it places, deterministically per landing spot (Ceti Beta body seed x the landing anchor's
    /// 64 m cell on the moon), ores / resources, artifacts and half-buried ruin structures from <see cref="CetiBetaBuriedCatalog"/> in a ring around the
    /// landing, 0.8-4.5 m under the moon's surface (structures may break the surface). Ores get a random size, per-axis dimensions (0.65x-1.55x)
    /// and 3D rotation; everything else keeps natural scale, upright. While enabled it is the LiDAR subsurface provider for this moon
    /// (priority 200, above MainGameLidarSubsurface -1000): voxel strata + dug depth (VoxelPatchMoonLidarSubsurface.SampleSiteColumn, the
    /// geology the pits are built from) and every live buried object as an anomaly. Taken objects never respawn (WorldPersistence).
    /// </summary>
    public sealed class CetiBetaBuriedField : MonoBehaviour, ILidarSubsurface
    {
        public VoxelPatchMoonSite site;
        public VoxelPatchMoonDigField field;
        public readonly List<CetiBetaBuriedObject> Objects = new List<CetiBetaBuriedObject>(24);
        bool _spawned, _warned;
        int _version;
        int _lastViewDiagnostic = -1;

        public static CetiBetaBuriedField Create(VoxelPatchMoonSite site, VoxelPatchMoonDigField field)
        {
            var go = new GameObject("[Ceti Beta Buried Objects]") { hideFlags = HideFlags.DontSave };
            go.AddComponent<PlanetaryExcavationTransient>();
            // These are planetary objects, not ship-interior objects. Following the
            // landscape keeps their placement in the same frame through view reposes.
            if (site != null && site.Landscape != null)
                go.transform.SetParent(site.Landscape.transform, true);
            go.SetActive(false);
            var f = go.AddComponent<CetiBetaBuriedField>();
            f.site = site; f.field = field;
            go.SetActive(true);
            return f;
        }

        void OnEnable() => LidarSubsurfaceRegistry.Register(this);
        void OnDisable() => LidarSubsurfaceRegistry.Unregister(this);
        void OnDestroy()
        {
            LidarSubsurfaceRegistry.Unregister(this);
            for (int i = 0; i < Objects.Count; i++) if (Objects[i] != null) Destroy(Objects[i].gameObject);
            Objects.Clear();
        }

        void Update()
        {
            if (!_spawned && site != null && site.Ready && site.Landscape != null && site.Heights != null && site.Heights.IsReady)
                StartCoroutine(Spawn());
            var director = DMI.Xenoarch.SpaceFlight.SpaceFlightDirector.Instance;
            if (director != null && director.Docking != null && director.Docking.landingDiagnostics)
            {
                var rig = director.CameraRig;
                int view = DMI.Xenoarch.SpaceFlight.TonysMoonLanding.IsOnSurface ? 2 : rig != null && rig.ThirdPerson ? 1 : 0;
                if (view != _lastViewDiagnostic && Objects.Count > 0)
                {
                    _lastViewDiagnostic = view;
                    var obj = Objects.Find(o => o != null && o.kind == CetiBetaBuriedObject.Kind.Structure);
                    if (obj != null)
                        Debug.Log($"[LandingDiag] ruin frame body={BodyId} view={view} parent={transform.parent?.name ?? "none"} layer={obj.gameObject.layer} position={obj.transform.position} relativeInterior={(rig != null && rig.Interior != null ? obj.transform.position - rig.Interior.transform.position : Vector3.zero)} relativeSpace={(rig != null && rig.SpaceCamera != null ? obj.transform.position - rig.SpaceCamera.transform.position : Vector3.zero)} interiorMask={(rig != null && rig.Interior != null ? rig.Interior.cullingMask : 0)} spaceMask={(rig != null && rig.SpaceCamera != null ? rig.SpaceCamera.cullingMask : 0)}");
                }
            }
        }

        public void NotifyChanged() { _version++; }
        internal bool HasEditedGroundNear(Vector3 point, float margin) =>
            field != null && field.HasEditedGroundNear(point, margin);

        // ---------------- ILidarSubsurface ----------------
        public int Version => (field != null ? field.LidarVersion : 0) * 31 + _version;
        public int Priority => 200;
        public string BodyId => DMI.Xenoarch.SpaceFlight.TonysMoonApproach.ActiveBodyId;
        public bool Covers(Vector3 p) => site != null && site.Ready && site.Landscape != null && (p - site.AnchorWorld).sqrMagnitude < 450f * 450f;   // 450 m: covers the 50-200 m spread
        public Vector3 Up(Vector3 p)
        {
            if (site == null || site.Landscape == null) return Vector3.up;
            var d = p - site.MoonCentreWorld;
            return d.sqrMagnitude > 1f ? d.normalized : site.transform.up;
        }
        public bool SampleColumn(Vector3 surfacePoint, Vector3 up, float maxDepth, LidarColumn column) => VoxelPatchMoonLidarSubsurface.SampleSiteColumn(site, surfacePoint, up, maxDepth, column);
        public void EnumerateAnomalies(Bounds b, List<LidarAnomaly> list)
        {
            for (int i = 0; i < Objects.Count; i++)
            {
                var o = Objects[i];
                if (o == null || o.Collected || !o.gameObject.activeInHierarchy) continue;
                var c = o.Centre;
                if (!b.Contains(c)) continue;
                var sz = o.Size;
                LidarAnomalyKind k = o.kind == CetiBetaBuriedObject.Kind.Structure ? LidarAnomalyKind.Structure : o.kind == CetiBetaBuriedObject.Kind.Resource ? LidarAnomalyKind.Deposit : LidarAnomalyKind.Artifact;
                float big = Mathf.Max(sz.x, Mathf.Max(sz.y, sz.z));
                float strength = o.kind == CetiBetaBuriedObject.Kind.Structure ? 1f : Mathf.Clamp01(0.55f + 0.4f * big);
                list.Add(new LidarAnomaly { position = c, size = sz, rotation = o.transform.rotation, kind = k, id = o.worldId, seed = LidarMaterials.StableHash(o.worldId), strength = strength });
            }
        }

        // ---------------- placement ----------------
        struct Placed { public Vector3 p; public float r; }

        IEnumerator Spawn()
        {
            _spawned = true;
            var cat = CetiBetaBuriedCatalog.Load();
            if (cat == null) { if (!_warned) Debug.LogWarning("[CetiBeta Buried] no CetiBetaBuriedCatalog in Resources: nothing buried."); _warned = true; yield break; }
            var s = DMI.Xenoarch.Core.XenoarchRuntime.Session;
            var land = site.Landscape.transform;
            Vector3 centre = site.MoonCentreWorld, anchor = site.AnchorWorld;
            Vector3 upA = (anchor - centre).normalized;
            Vector3 fwd = Vector3.ProjectOnPlane(site.transform.forward, upA); if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.ProjectOnPlane(site.transform.right, upA);
            fwd.Normalize(); var right = Vector3.Cross(upA, fwd);

            // Landing cell (64 m on the moon's surface, in its own frame) x body seed: the same spot always buries the same things.
            Vector3 dl = land.InverseTransformPoint(anchor).normalized * (site.MoonRadiusMeters > 1f ? site.MoonRadiusMeters : TonysMoonIds.RadiusKm * 1000f);
            int cx = Mathf.RoundToInt(dl.x / 64f), cy = Mathf.RoundToInt(dl.y / 64f), cz = Mathf.RoundToInt(dl.z / 64f);
            int bodySeed = TonysMoonIds.BodySeed;
            if (BodyId != ProtoB2130.BodyId && !TonysMoonIds.IsBody(BodyId) &&
                SphericalBodyProfile.TryCreate(s?.Exploration?.Galaxy?.FindBody(BodyId), out var bodyProfile)) bodySeed = bodyProfile.seed;
            int seed; unchecked { seed = bodySeed * 73856093 ^ cx * 19349663 ^ cy * 83492791 ^ cz * 2654435; }
            var rng = new System.Random(seed);
            float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
            string cell = ((uint)seed).ToString("x8");

            var placed = new List<Placed>(24);
            var sb = new System.Text.StringBuilder($"[CetiBeta Buried] landing cell {cell}: ");
            int nOre = 0, nRes = 0, nArt = 0, nStr = 0, skipped = 0, idx = 0;
            int aligned = 0;
            float maxAlignment = 0f;

            var ores = new List<CetiBetaBuriedCatalog.ResourceEntry>(); var others = new List<CetiBetaBuriedCatalog.ResourceEntry>();
            foreach (var r in cat.resources)
            {
                if (r == null || r.prefab == null || string.IsNullOrEmpty(r.itemId)) continue;
                if (s != null && s.Items != null && !s.Items.TryGetItem(r.itemId, out _)) { Debug.LogWarning($"[CetiBeta Buried] unknown item id {r.itemId} for {r.prefab.name}: skipped."); continue; }
                (r.IsOre ? ores : others).Add(r);
            }

            bool Spot(float radius, float minSep, bool far, out Vector3 surf, out Vector3 up, out float yaw)
            {
                for (int tries = 0; tries < 32; tries++)
                {
                    // Spread (11 Dec 2026): a starter handful stays close (20-45 m), the majority goes out 50-200 m from the ship.
                    float rMin = far ? 50f : 20f, rMax = far ? 200f : Mathf.Max(21f, cat.maxRadius);
                    float ang = R(0f, Mathf.PI * 2f), rad = Mathf.Sqrt(R(0f, 1f)) * (rMax - rMin) + rMin;
                    var p0 = anchor + fwd * (Mathf.Cos(ang) * rad) + right * (Mathf.Sin(ang) * rad);
                    bool ok = true;
                    foreach (var q in placed) if (Vector3.ProjectOnPlane(q.p - p0, upA).magnitude < q.r + radius + minSep) { ok = false; break; }
                    if (!ok) continue;
                    var original = VoxelPatchMoonLidarSubsurface.OriginalSurface(site, p0);
                    up = Up(original);
                    surf = AlignToGround(original, up);
                    if (BodyId == ProtoB2130.BodyId || BodyId == "body.sol.earth")
                    {
                        float bodyRadius = site.MoonRadiusMeters;
                        float relief = BodyId == ProtoB2130.BodyId ? ProtoB2130.Settings.maxReliefMeters : Mathf.Clamp(bodyRadius / 300f, 160f, 240f);
                        if ((surf - centre).magnitude <= bodyRadius + relief * 0.05f) continue;
                    }
                    float correction = Vector3.Dot(original - surf, up);
                    if (correction > 0.02f) { aligned++; maxAlignment = Mathf.Max(maxAlignment, correction); }
                    yaw = R(0f, 360f);
                    placed.Add(new Placed { p = p0, r = radius });
                    return true;
                }
                surf = default; up = Vector3.up; yaw = 0f; return false;
            }

            CetiBetaBuriedObject Make(GameObject prefab, CetiBetaBuriedObject.Kind kind, string id, bool ore, out Bounds b, out GameObject go)
            {
                go = new GameObject($"[Ceti Beta Buried] {kind} {prefab.name}") { hideFlags = HideFlags.DontSave };
                go.transform.SetParent(transform, false);
                var o = go.AddComponent<CetiBetaBuriedObject>();
                o.kind = kind; o.worldId = id; o.owner = this; o.ore = ore;
                b = default;
                return o;
            }

            // Ores: random overall size, per-axis dimensions and 3D rotation (ore only).
            for (int i = 0; i < cat.oreCount && ores.Count > 0; i++, idx++)
            {
                var e = ores[rng.Next(ores.Count)];
                string id = $"cetibeta.buried.{cell}.{idx}";
                float uni = R(0.8f, 1.3f);
                var axis = new Vector3(R(0.65f, 1.55f), R(0.65f, 1.55f), R(0.65f, 1.55f)) * uni;
                var tumble = Quaternion.Euler(R(0f, 360f), R(0f, 360f), R(0f, 360f));
                if (!Spot(1f, 2.5f, i > 0, out var surf, out var up, out _)) continue;
                int units = rng.Next(e.unitsMin, Mathf.Max(e.unitsMin, e.unitsMax) + 1);
                float depthRoll = R(0f, 1f);
                if (s != null && s.World != null && s.World.IsConsumed(id)) { skipped++; continue; }
                var o = Make(e.prefab, CetiBetaBuriedObject.Kind.Resource, id, true, out _, out var go);
                go.transform.rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(fwd, up).normalized, up) * tumble;
                var b = PrefabVisuals.Attach(e.prefab, go.transform, 0f, axis, PrefabVisuals.Pivot.Centre, false, 0.3f, 1.8f);
                if (!Finish(o, b, e.itemId, units, surf, up, depthRoll)) continue;
                nOre++;
                yield return null;
            }
            // Other resources (crystal, salts): natural scale, upright.
            for (int i = 0; i < cat.otherResourceCount && others.Count > 0; i++, idx++)
            {
                var e = others[rng.Next(others.Count)];
                string id = $"cetibeta.buried.{cell}.{idx}";
                if (!Spot(0.8f, 2.5f, i > 0, out var surf, out var up, out float yaw)) continue;
                int units = rng.Next(e.unitsMin, Mathf.Max(e.unitsMin, e.unitsMax) + 1);
                float depthRoll = R(0f, 1f);
                if (s != null && s.World != null && s.World.IsConsumed(id)) { skipped++; continue; }
                var o = Make(e.prefab, CetiBetaBuriedObject.Kind.Resource, id, false, out _, out var go);
                go.transform.rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(fwd, up).normalized, up) * Quaternion.Euler(0f, yaw, 0f);
                var b = PrefabVisuals.Attach(e.prefab, go.transform, 0f, Vector3.one, PrefabVisuals.Pivot.Centre, false, 0.2f, 1.2f);
                if (!Finish(o, b, e.itemId, units, surf, up, depthRoll)) continue;
                nRes++;
                yield return null;
            }
            // Artifacts: natural scale (clamped to a readable 0.15-1.2 m), upright.
            var arts = cat.artifacts.FindAll(a => a != null && a.prefab != null && a.definition != null);
            for (int i = 0; i < cat.artifactCount && arts.Count > 0; i++, idx++)
            {
                var e = arts[rng.Next(arts.Count)];
                string id = $"cetibeta.buried.{cell}.{idx}";
                if (!Spot(0.8f, 3f, i > 0, out var surf, out var up, out float yaw)) continue;
                float depthRoll = R(0f, 1f);
                if (s != null && s.World != null && s.World.IsConsumed(id)) { skipped++; continue; }
                var o = Make(e.prefab, CetiBetaBuriedObject.Kind.Artifact, id, false, out _, out var go);
                o.artifact = e.definition;
                go.transform.rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(fwd, up).normalized, up) * Quaternion.Euler(0f, yaw, 0f);
                var b = PrefabVisuals.Attach(e.prefab, go.transform, 0f, Vector3.one, PrefabVisuals.Pivot.Centre, false, 0.15f, 1.2f);
                if (!Finish(o, b, null, 1, surf, up, depthRoll)) continue;
                nArt++;
                yield return null;
            }
            // Ruin structures: natural scale (clamped 1-9 m), upright, buried or breaking the surface; solid box colliders per mesh.
            var strs = cat.structures.FindAll(g => g != null);
            for (int i = 0; i < cat.structureCount && strs.Count > 0; i++, idx++)
            {
                var prefab = strs[rng.Next(strs.Count)];
                string id = $"cetibeta.ruin.{cell}.{idx}";
                var m = PrefabVisuals.Measure(prefab).size;
                bool proto = BodyId == ProtoB2130.BodyId;
                float longest = Mathf.Max(m.x, Mathf.Max(m.y, m.z));
                float scale = proto && longest > 0f ? Mathf.Clamp(longest, 12f, 20f) / longest : 1f;
                float foot = Mathf.Clamp(Mathf.Max(m.x, m.z) * scale * 0.5f, 1f, proto ? 10f : 6f);
                if (!Spot(foot, 4f, true, out var surf, out var up, out float yaw)) continue;
                var o = Make(prefab, CetiBetaBuriedObject.Kind.Structure, id, false, out _, out var go);
                go.transform.rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(fwd, up).normalized, up) * Quaternion.Euler(0f, yaw, 0f);
                var b = PrefabVisuals.Attach(prefab, go.transform, 0f, Vector3.one, PrefabVisuals.Pivot.Bottom, true, proto ? 12f : 1f, proto ? 20f : 9f);
                if (b.size.sqrMagnitude < 1e-6f) { Destroy(go); continue; }
                foreach (var mr in go.GetComponentsInChildren<MeshRenderer>(true))
                    if (mr.GetComponent<Collider>() == null) mr.gameObject.AddComponent<BoxCollider>();
                float h = b.size.y, bottomDepth;
                bool breaksSurface = R(0f, 1f) < 0.45f || h > 6f;
                if (proto) { breaksSurface = true; bottomDepth = h * R(0.1f, 0.3f); }
                else if (breaksSurface) bottomDepth = h * (1f - R(0.15f, 0.35f));
                else bottomDepth = R(cat.minDepth, 2f) + h;
                go.transform.position = surf - up * bottomDepth;
                o.localBounds = b;
                if (!breaksSurface) o.HideUntilExcavated();
                Objects.Add(o); nStr++;
                // Proto's temporary ruins are paused until its geography is accepted.
                // Keep their deterministic generation and all dig-site identities intact.
                if (proto) go.SetActive(false);
                sb.Append($"\n  ruin {prefab.name}: {b.size.x:0.0} x {b.size.y:0.0} x {b.size.z:0.0} m, bottom {bottomDepth:0.0} m down");
                yield return null;
            }
            // Proto-only prototype clusters. A separate stream keeps the existing landing-cell placements stable.
            if (BodyId == ProtoB2130.BodyId && strs.Count > 0 && arts.Count > 0 && ores.Count > 0)
            {
                var groupRng = new System.Random(seed ^ ProtoB2130.Settings.seed ^ 0x183a427);
                float G(float a, float b) => a + (float)groupRng.NextDouble() * (b - a);
                float sea = ProtoB2130.Settings.radiusMeters + ProtoB2130.Settings.maxReliefMeters * 0.05f;
                bool Dry(Vector3 p) => (p - centre).magnitude > sea + 2f;
                for (int group = 0; group < 2; group++)
                {
                    Vector3 groupGround = default, groupUp = default;
                    bool found = false;
                    for (int attempt = 0; attempt < 32; attempt++)
                    {
                        float angle = G(0f, Mathf.PI * 2f), distance = G(65f, 150f);
                        var candidate = anchor + fwd * (Mathf.Cos(angle) * distance) + right * (Mathf.Sin(angle) * distance);
                        var original = VoxelPatchMoonLidarSubsurface.OriginalSurface(site, candidate);
                        var u = Up(original);
                        var ground = AlignToGround(original, u);
                        if (!Dry(ground)) continue;
                        bool clear = true;
                        foreach (var q in placed) if (Vector3.ProjectOnPlane(q.p - ground, upA).magnitude < q.r + 18f) { clear = false; break; }
                        if (!clear) continue;
                        groupGround = ground; groupUp = u; found = true;
                        placed.Add(new Placed { p = ground, r = 18f });
                        break;
                    }
                    if (!found) continue;
                    var forward = Vector3.ProjectOnPlane(fwd, groupUp).normalized;
                    var side = Vector3.Cross(groupUp, forward).normalized;
                    Vector3 GroundAt(float x, float z)
                    {
                        var p = groupGround + side * x + forward * z;
                        var original = VoxelPatchMoonLidarSubsurface.OriginalSurface(site, p);
                        return AlignToGround(original, Up(original));
                    }
                    for (int piece = 0; piece < 2; piece++)
                    {
                        var p = GroundAt(piece == 0 ? -5f : 5f, 0f);
                        if (!Dry(p)) continue;
                        var up = Up(p);
                        var prefab = strs[groupRng.Next(strs.Count)];
                        string id = $"proto.ruin.{cell}.{group}.{piece}";
                        var o = Make(prefab, CetiBetaBuriedObject.Kind.Structure, id, false, out _, out var go);
                        go.transform.rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(forward, up).normalized, up) * Quaternion.Euler(G(-5f, 5f), G(0f, 360f), G(-5f, 5f));
                        var b = PrefabVisuals.Attach(prefab, go.transform, 0f, Vector3.one, PrefabVisuals.Pivot.Bottom, true, 8f, 14f);
                        if (b.size.sqrMagnitude < 1e-6f) { Destroy(go); continue; }
                        foreach (var mr in go.GetComponentsInChildren<MeshRenderer>(true))
                            if (mr.GetComponent<Collider>() == null) mr.gameObject.AddComponent<BoxCollider>();
                        go.transform.position = p - up * G(0.05f, 0.35f);
                        o.localBounds = b; Objects.Add(o); nStr++;
                        go.SetActive(false);
                        yield return null;
                    }
                    for (int find = 0; find < 3; find++)
                    {
                        var p = GroundAt((find - 1) * 2.5f, 5f);
                        if (!Dry(p)) continue;
                        var up = Up(p);
                        bool artifact = find == 0;
                        var a = artifact ? arts[groupRng.Next(arts.Count)] : null;
                        var resource = artifact ? null : ores[groupRng.Next(ores.Count)];
                        string id = $"proto.ruin.find.{cell}.{group}.{find}";
                        if (s != null && s.World != null && s.World.IsConsumed(id)) continue;
                        var o = Make(artifact ? a.prefab : resource.prefab, artifact ? CetiBetaBuriedObject.Kind.Artifact : CetiBetaBuriedObject.Kind.Resource, id, !artifact, out _, out var go);
                        o.artifact = artifact ? a.definition : null;
                        go.transform.rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(forward, up).normalized, up) * Quaternion.Euler(0f, G(0f, 360f), 0f);
                        var b = PrefabVisuals.Attach(artifact ? a.prefab : resource.prefab, go.transform, 0f, Vector3.one, PrefabVisuals.Pivot.Centre, false, 0.2f, 1.2f);
                        if (Finish(o, b, artifact ? null : resource.itemId, artifact ? 1 : resource.unitsMin, p, up, G(0f, 0.35f))) { if (artifact) nArt++; else nOre++; }
                        yield return null;
                    }
                }
            }
            _version++;
            if (!TonysMoonIds.IsBody(BodyId) && arts.Count > 0)
                yield return SpawnProtoSiteFinds(arts);
            sb.Insert(0, $"[CetiBeta Buried] buried {nOre} ores, {nRes} resources, {nArt} artifacts, {nStr} ruins ({skipped} already taken) around the landing. ");
            Debug.Log(sb.ToString());
            Debug.Log($"[CetiBeta Buried] surface alignment lowered {aligned} placements by up to {maxAlignment:0.00} m.");
        }

        // Instantiate nearby generated site content at the same spherical location used by the orbital marker.
        // This is landing-local streaming; the stable ID and item selection do not depend on the landing cell.
        IEnumerator SpawnProtoSiteFinds(List<CetiBetaBuriedCatalog.ArtifactEntry> artifacts)
        {
            while (site != null && !DMI.Xenoarch.SpaceFlight.TonysMoonLanding.IsOnSurface) yield return null;
            var session = DMI.Xenoarch.Core.XenoarchRuntime.Session;
            var exploration = session?.Exploration;
            if (site == null || exploration == null) yield break;
            string bodyId = BodyId;
            var body = exploration.Galaxy != null ? exploration.Galaxy.FindBody(bodyId) : null;
            if (!SphericalBodyProfile.TryCreate(body, out var profile)) yield break;
            foreach (var definition in exploration.SitesOnBody(bodyId))
            {
                if (definition == null || !DMI.Xenoarch.SpaceFlight.TonysMoonLanding.TryLandedSiteWorldPosition(definition.Id, out var world)) continue;
                if (Vector3.Distance(world, site.AnchorWorld) > 220f) continue;
                string id = definition.Id + ".proto.find.0";
                if (session.World != null && session.World.IsConsumed(id)) continue;
                int seed = DMI.Xenoarch.SpaceFlight.SpaceFlightMath.StableHash(id) ^ profile.seed;
                var rng = new System.Random(seed);
                var entry = artifacts[rng.Next(artifacts.Count)];
                var up = Up(world);
                var ground = AlignToGround(world, up);
                float sea = bodyId == ProtoB2130.BodyId
                    ? ProtoB2130.Settings.radiusMeters + ProtoB2130.Settings.maxReliefMeters * 0.05f
                    : profile.radiusMeters + Mathf.Clamp(profile.radiusMeters / 300f, 160f, 240f) * 0.05f;
                if ((bodyId == ProtoB2130.BodyId || bodyId == "body.sol.earth") && (ground - site.MoonCentreWorld).magnitude <= sea) continue;
                var forward = Vector3.ProjectOnPlane(site.transform.forward, up);
                if (forward.sqrMagnitude < 1e-6f) forward = Vector3.ProjectOnPlane(site.transform.right, up);
                var go = new GameObject("[Ceti Beta Buried] Artifact " + entry.prefab.name) { hideFlags = HideFlags.DontSave };
                go.transform.SetParent(transform, false);
                go.transform.rotation = Quaternion.LookRotation(forward.normalized, up);
                var o = go.AddComponent<CetiBetaBuriedObject>();
                o.kind = CetiBetaBuriedObject.Kind.Artifact; o.worldId = id; o.owner = this; o.artifact = entry.definition; o.sourceSiteId = definition.Id;
                var bounds = PrefabVisuals.Attach(entry.prefab, go.transform, 0f, Vector3.one, PrefabVisuals.Pivot.Centre, false, 0.15f, 1.2f);
                if (Finish(o, bounds, null, 1, ground, up, 0.15f)) _version++;
                yield return null;
            }
        }

        Vector3 AlignToGround(Vector3 original, Vector3 up)
        {
            var land = site.Landscape;
            var local = land.transform.InverseTransformPoint(original);
            float radius = local.magnitude;
            var direction = local.normalized;
            var unit = new double3(direction.x, direction.y, direction.z);
            var directions = new NativeArray<double3>(1, Allocator.Temp);
            var radii = new NativeArray<double>(1, Allocator.Temp);
            float drop;
            try
            {
                directions[0] = unit;
                radii[0] = radius;
                VoxelPatchMoonRenderedHeights.Resolve(land, site.Heights, unit, 2.0 / site.MoonScale, directions, radii);
                drop = Mathf.Max(0f, (radius - (float)radii[0]) * site.MoonScale);
            }
            finally
            {
                radii.Dispose();
                directions.Dispose();
            }
            var collision = site.LocalCollider;
            if (collision != null && collision.Ready &&
                collision.RaycastPatches(new Ray(original + up * 20f, -up), 40f, out var hit))
                drop = Mathf.Max(drop, Vector3.Dot(original - hit.point, up));
            return original - up * drop;
        }

        bool Finish(CetiBetaBuriedObject o, Bounds b, string itemId, int units, Vector3 surf, Vector3 up, float depthRoll)
        {
            var go = o.gameObject;
            if (b.size.sqrMagnitude < 1e-6f) { Debug.LogWarning("[CetiBeta Buried] " + go.name + " has no renderable mesh: skipped."); Destroy(go); return false; }
            o.itemId = itemId; o.units = Mathf.Max(1, units); o.localBounds = b;
            var box = go.AddComponent<BoxCollider>();
            box.isTrigger = true; box.center = b.center; box.size = Vector3.Max(b.size, Vector3.one * 0.2f);
            float half = o.HalfHeightAlong(up);
            var cat = CetiBetaBuriedCatalog.Load();
            float minD = cat != null ? cat.minDepth : 0.8f, maxD = cat != null ? cat.maxDepth : 4.5f;
            float top = Mathf.Lerp(minD, Mathf.Max(minD, maxD - half), depthRoll);
            go.transform.position = surf - up * (top + half) - go.transform.TransformVector(b.center);
            o.HideUntilExcavated();
            Objects.Add(o);
            return true;
        }
    }
}
