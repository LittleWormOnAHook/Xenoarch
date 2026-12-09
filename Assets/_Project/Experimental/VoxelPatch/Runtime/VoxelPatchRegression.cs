using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using Digger.Modules.Core.Sources;
using Unity.Mathematics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace DMI.Xenoarch.Experimental.VoxelPatch
{
    /// <summary>
    /// Regression checks for the hand-test failures of 9 Dec 2026 (t1326u, t1327u, t1328u): (1) the ground opening up into a hole you
    /// can fall through, (2) the player stuck against added terrain, (3) the buffer ring around the player. Edit-mode only: the harness
    /// (VoxelPatchPhase0Tool, mode "regress") supplies fresh patches through <see cref="Make"/>. No rendering, no scene content.
    /// </summary>
    public sealed class VoxelPatchRegression
    {
        public Func<VoxelPatchConfig, VoxelPatch> Make;
        public Action<VoxelPatch> Release;

        public readonly List<string> Lines = new List<string>();
        public int Passed, Failed;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static string F(float v) => float.IsNaN(v) || float.IsInfinity(v) ? "none" : v.ToString("0.00", Inv);

        void Check(bool ok, string what) { Lines.Add((ok ? "PASS " : "FAIL ") + what); if (ok) Passed++; else Failed++; }
        void Info(string what) { Lines.Add("INFO " + what); }

        static VoxelPatchConfig Flat(float floor = 1.5f, float edge = 1f)
        {
            var c = new VoxelPatchConfig { largeAmplitude = 0f, smallAmplitude = 0f, solidFloorMeters = floor, edgeWallMeters = edge };
            return c;
        }

        static void Pump(VoxelPatch p, double timeoutSec = 90)
        {
            var sw = Stopwatch.StartNew();
            p.Tick();
            while (!p.Idle && sw.Elapsed.TotalSeconds < timeoutSec) { p.Tick(); Thread.Sleep(2); }
            p.Tick();
            Physics.SyncTransforms();
        }

        static VoxelPatch Generate(Func<VoxelPatchConfig, VoxelPatch> make, VoxelPatchConfig cfg)
        {
            var p = make(cfg);
            p.BeginGenerate();
            Pump(p);
            return p;
        }

        /// <summary>Local y of the first collider under (x, z) looking down from above the patch; NaN if there is none.</summary>
        static float GroundAt(VoxelPatch p, float x, float z)
        {
            float top = p.Config.sizeMeters.y + 5f;
            var o = p.Root.TransformPoint(new Vector3(x, top, z));
            return p.Raycast(new Ray(o, Vector3.down), top + 5f, out var h) ? p.Root.InverseTransformPoint(h.point).y : float.NaN;
        }

        public void RunAll()
        {
            ShaftToBottom();
            Fuzz();
            BufferRing();
            MoundsAndWalking();
            DirectionalAdd();
            HeadShapes();
            DigRate();
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 7. Dig rate: big heads should sink more slowly (Anthony t1345u). Simulates the mirrored shovel stroke: one full-strength
        //    sphere per stroke centred 0.9 r above the pit floor it makes (ExcavationSite.CarveStroke), 5.6 strokes per second.
        // ---------------------------------------------------------------------------------------------------------------
        const float RefRadius = 0.45f, MaxRadius = 0.6f, StrengthAtMax = 0.12f, RateScale = 1f, ShovelRate = 5.6f;

        /// <summary>Depth (m) of the pit floor below the original flat surface at (x, z), from the voxel sign.</summary>
        static float PitDepth(VoxelPatch p, float x, float z, float ground)
        {
            float g = GroundAt(p, x, z);   // collider surface
            return float.IsNaN(g) ? float.NaN : ground - g;
        }

        void DigRate()
        {
            var cfg = Flat();
            float ground = cfg.baseHeight;
            const float gridBite = 0.5f;   // shovel removal 2.0 cell fractions x 0.25 m cell, soft soil, per stroke
            foreach (float r in new[] { 0.3f, 0.45f, 0.6f, 0.8f })
            {
                float before = 0f, after = 0f;
                for (int mode = 0; mode < 2; mode++)
                {
                    var p = Generate(Make, cfg);
                    try
                    {
                        float factor = mode == 0 ? 1f : VoxelPatchDigRate.StrengthFactor(r, RefRadius, MaxRadius, StrengthAtMax, RateScale);
                        for (int i = 1; i <= 11; i++)   // about 2 s at 5.6 strokes/s; grid floor stays above the solid floor
                        {
                            float gridFloor = ground - gridBite * i;
                            // ExcavationSite.CarveStroke: centre 0.9 r above the grid floor, radius = the head radius
                            p.Enqueue(new VoxelEdit { center = new Vector3(16f, gridFloor + 0.9f * r, 16f), radius = r, intensity = factor, action = ActionType.Dig, brush = BrushType.Sphere });
                            Pump(p);
                        }
                        float d = PitDepth(p, 16f, 16f, ground) / (11f / ShovelRate);
                        if (mode == 0) before = d; else after = d;
                    }
                    finally { Release(p); }
                }
                float f = VoxelPatchDigRate.StrengthFactor(r, RefRadius, MaxRadius, StrengthAtMax, RateScale);
                Info($"head r {F(r)} m: visible pit depth per second before {F(before)} m/s, after {F(after)} m/s (strength factor {f:0.00}, {ShovelRate} strokes/s, grid bite {gridBite} m per stroke)");
                if (r <= RefRadius + 0.001f)
                    Check(Mathf.Abs(after - before) < 0.03f && Mathf.Abs(f - 1f) < 0.001f, $"small head r {F(r)} m unchanged: {F(before)} -> {F(after)} m/s");
                else
                    Check(after < before * 0.75f, $"big head r {F(r)} m digs clearly slower: {F(before)} -> {F(after)} m/s");
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 6. Swappable heads: Sphere, Disc, Cube, Cone carve distinctly.
        // ---------------------------------------------------------------------------------------------------------------
        /// <summary>Signed voxel value (negative = solid) at patch-local metres, nearest voxel.</summary>
        static float V(VoxelPatch p, Vector3 local)
        {
            float vs = p.Config.voxelSize;
            return p.VoxelValueAt(new int3((int)math.round(local.x / vs), (int)math.round(local.y / vs), (int)math.round(local.z / vs)));
        }

        void HeadShapes()
        {
            var cfg = Flat();
            var hashes = new System.Collections.Generic.Dictionary<VoxelHead, ulong>();
            var depth = new System.Collections.Generic.Dictionary<VoxelHead, float>();
            var width = new System.Collections.Generic.Dictionary<VoxelHead, float>();
            float r = 1.5f;
            foreach (VoxelHead head in System.Enum.GetValues(typeof(VoxelHead)))
            {
                var p = Generate(Make, cfg);
                try
                {
                    // Dig with the head centred on the flat ground (surface at y = baseHeight).
                    var e = new VoxelEdit { center = new Vector3(16f, cfg.baseHeight, 16f), radius = r, intensity = 1f, action = ActionType.Dig };
                    VoxelHeads.Shape(ref e, head);
                    p.Enqueue(e);
                    Pump(p);
                    hashes[head] = p.ComputeVoxelHash();
                    // depth of the pit straight below the centre, from the original surface
                    float d = 0f;
                    for (float y = cfg.baseHeight; y > 0.2f; y -= 0.05f) { if (V(p, new Vector3(16f, y, 16f)) < 0f) break; d = cfg.baseHeight - y; }
                    depth[head] = d;
                    // horizontal width of the pit at 0.15 m below the original surface (along +x)
                    float w = 0f;
                    for (float x = 0f; x < 4f; x += 0.05f) { if (V(p, new Vector3(16f + x, cfg.baseHeight - 0.15f, 16f)) < 0f) break; w = x; }
                    width[head] = w;
                }
                finally { Release(p); }
            }
            foreach (var h in hashes) Info($"head {h.Key}: pit depth below surface {F(depth[h.Key])} m, half-width at 0.15 m down {F(width[h.Key])} m, hash {h.Value:X16}");
            var keys = new System.Collections.Generic.List<VoxelHead>(hashes.Keys);
            int distinct = 0;
            for (int i = 0; i < keys.Count; i++) { bool dup = false; for (int j = 0; j < i; j++) if (hashes[keys[j]] == hashes[keys[i]]) dup = true; if (!dup) distinct++; }
            Check(distinct == 4, $"four heads give four different voxel results ({distinct} distinct hashes)");
            Check(width[VoxelHead.Disc] > depth[VoxelHead.Disc] * 1.8f, $"Disc is flat and wide: half-width {F(width[VoxelHead.Disc])} m vs depth {F(depth[VoxelHead.Disc])} m");
            Check(Mathf.Abs(depth[VoxelHead.Sphere] - width[VoxelHead.Sphere]) < 0.35f, $"Sphere is round: depth {F(depth[VoxelHead.Sphere])} m vs half-width {F(width[VoxelHead.Sphere])} m");
            Check(depth[VoxelHead.Cone] > depth[VoxelHead.Sphere] * 0.9f && depth[VoxelHead.Cone] > width[VoxelHead.Cone], $"Cone is a deep narrow bite: depth {F(depth[VoxelHead.Cone])} m vs half-width {F(width[VoxelHead.Cone])} m");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 5. Directional free add: the stroke tip follows the pointer, not the ray hit (which creeps back toward the player).
        // ---------------------------------------------------------------------------------------------------------------
        void DirectionalAdd()
        {
            // Player eye at the origin looking along +Z and 30 degrees down onto the ground 6 m ahead (as when building in front of you).
            var camRot = Quaternion.Euler(0f, 0f, 0f);   // level view: screen up = world up
            Vector3 fwd = camRot * Vector3.forward, right = camRot * Vector3.right, up = camRot * Vector3.up;
            Vector3 camPos = Vector3.zero;
            float radius = 1f, step = 0.5f, still = 1f, dt = 1f / 15f;
            Vector3 hit = camPos + fwd * 6f;   // first add of the stroke lands here
            Vector3 normal = Vector3.up;

            // (a) pointer still: grows along the surface normal
            {
                var st = new VoxelPatchAddStroke(); st.Begin(hit, normal);
                for (int i = 0; i < 20; i++) st.Advance(Vector2.zero, right, up, fwd, still, radius, step, dt, 0f);
                Vector3 d = st.Tip - hit;
                float tc = -Vector3.Dot(d, fwd);
                Check(d.y > 5f && tc < 0.05f, $"pointer still on flat ground: 20 adds grow up and away along the surface normal projected off the view ray, tip moved up {F(d.y)} m, toward the camera {F(tc)} m");
            }
            // (b) sweeping the pointer UP: tip rises much more than it moves toward the camera
            {
                var st = new VoxelPatchAddStroke(); st.Begin(hit, normal);
                for (int i = 0; i < 20; i++) st.Advance(new Vector2(0f, 12f), right, up, fwd, still, radius, step, dt, 0f);
                Vector3 d = st.Tip - hit;
                float towardCam = -Vector3.Dot(d, fwd);
                Check(d.y > 5f && towardCam < 0.5f && d.y > 5f * Mathf.Max(towardCam, 0.01f),
                    $"pointer swept up: tip rose {F(d.y)} m, moved toward the camera {F(towardCam)} m (rise should dominate)");
            }
            // (c) sweeping sideways
            {
                var st = new VoxelPatchAddStroke(); st.Begin(hit, normal);
                for (int i = 0; i < 20; i++) st.Advance(new Vector2(12f, 0f), right, up, fwd, still, radius, step, dt, 0f);
                Vector3 d = st.Tip - hit;
                Check(d.x > 9f && Mathf.Abs(d.y) < 0.1f && Mathf.Abs(Vector3.Dot(d, fwd)) < 0.1f, $"pointer swept right: tip moved +X {F(d.x)} m, up {F(d.y)} m, along the view ray {F(Vector3.Dot(d, fwd))} m");
            }
            // (d) a surface normal that points back at the camera (a wall facing the player) must not pull the tip toward him
            {
                var st = new VoxelPatchAddStroke(); st.Begin(hit, -fwd);
                for (int i = 0; i < 10; i++) st.Advance(Vector2.zero, right, up, fwd, still, radius, step, dt, 0f);
                Vector3 d = st.Tip - hit;
                Check(-Vector3.Dot(d, fwd) < 0.01f, $"still pointer on a wall facing the player: tip moved toward the camera {F(-Vector3.Dot(d, fwd))} m (must be ~0)");
            }
            // (e) physical check: extrude upward and see that the built column is a vertical tower, not a lump toward the camera
            {
                var cfg = Flat();
                var p = Generate(Make, cfg);
                try
                {
                    var st = new VoxelPatchAddStroke();
                    Vector3 baseP = new Vector3(16f, cfg.baseHeight, 16f);
                    st.Begin(baseP, Vector3.up);
                    p.AddAtSurface(baseP, Vector3.up, radius);
                    for (int i = 0; i < 12; i++) { var t = st.Advance(new Vector2(0f, 12f), right, up, fwd, still, radius, step, dt, 0f); p.Add(t, radius); }
                    Pump(p);
                    // Highest solid voxel in the column over the start point, and the horizontal reach of raised material.
                    float top = float.NaN;
                    for (float y = cfg.sizeMeters.y - 0.05f; y > cfg.baseHeight - 0.5f; y -= 0.1f)
                        if (V(p, new Vector3(16f, y, 16f)) < 0f) { top = y; break; }
                    Check(!float.IsNaN(top) && top - cfg.baseHeight > 4f, $"upward sweep built a tower {F(top - cfg.baseHeight)} m tall over the start point (12 adds, step 0.5 m)");
                    float toward = 0f, away = 0f;   // camera looks +Z, so the camera side is -Z
                    for (float dz = 0.25f; dz < 6f; dz += 0.25f)
                    {
                        if (V(p, new Vector3(16f, cfg.baseHeight + 1.5f, 16f - dz)) < 0f) toward = dz;
                        if (V(p, new Vector3(16f, cfg.baseHeight + 1.5f, 16f + dz)) < 0f) away = dz;
                    }
                    Check(toward <= 1.5f && away <= 1.5f, $"the tower stays over its base: solid material 1.5 m up reaches {F(toward)} m toward the camera side and {F(away)} m on the far side");
                }
                finally { Release(p); }
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 1. Digging straight down opens the bottom of the volume.
        // ---------------------------------------------------------------------------------------------------------------
        void ShaftToBottom()
        {
            for (int pass = 0; pass < 2; pass++)
            {
                bool guarded = pass == 1;
                var cfg = Flat(guarded ? 1.5f : 0f, guarded ? 1f : 0f);
                var p = Generate(Make, cfg);
                try
                {
                    float ground = cfg.baseHeight;
                    // Hold LMB in one spot: the brush walks down about 0.3 m per stroke, far faster than the 310 ms rebuild, so strokes pile up.
                    for (float y = ground - 0.35f; y > -1f; y -= 0.3f) p.Dig(new Vector3(16f, y, 16f), 1.0f);
                    Pump(p);
                    float floor = GroundAt(p, 16f, 16f);
                    if (!guarded)
                        Info($"repro, guard OFF: a shaft dug straight down leaves {(float.IsNaN(floor) ? "NO collider under the shaft (open bottom, you fall out of the world)" : "a floor at y " + F(floor) + " m")}");
                    else
                        Check(!float.IsNaN(floor) && floor >= 1.4f && floor <= 3.2f,
                            $"shaft dug straight down to the limit keeps a solid floor: collider y {F(floor)} m (patch bottom 0, solid floor 1.5 m)");
                    Check(p.VisualPhysicsMismatches() == 0, $"{(guarded ? "guard on" : "guard off")}: render/collider agree after the shaft");
                    if (guarded) Check(p.ClippedEdits > 0, $"the guard clipped {p.ClippedEdits} of the shaft strokes at the floor (rest of each stroke still applied)");
                }
                finally { Release(p); }
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 2. Seeded random digging and adding at burst speed: ground must exist in every column.
        // ---------------------------------------------------------------------------------------------------------------
        void Fuzz()
        {
            for (int pass = 0; pass < 2; pass++)
            {
                bool guarded = pass == 1;
                var cfg = Flat(guarded ? 1.5f : 0f, guarded ? 1f : 0f);
                var p = Generate(Make, cfg);
                try
                {
                    var rng = new System.Random(20261209);
                    int strokes = 1500;
                    for (int i = 0; i < strokes; i++)
                    {
                        float r = 0.3f + (float)rng.NextDouble() * 2.7f;
                        var c = new Vector3(1f + (float)rng.NextDouble() * 30f, 1f + (float)rng.NextDouble() * 12f, 1f + (float)rng.NextDouble() * 30f);
                        var brush = rng.Next(4) == 0 ? BrushType.RoundedCube : BrushType.Sphere;
                        bool dig = rng.Next(100) < 70;
                        var e = new VoxelEdit { center = c, radius = r, intensity = 1f, action = dig ? ActionType.Dig : ActionType.Add, brush = brush };
                        p.Enqueue(e);
                        if (i % 40 == 39) { p.Tick(); Thread.Sleep(3); }   // keep issuing while batches are still in flight
                    }
                    Pump(p, 180);
                    int missing = 0, probes = 0;
                    for (float x = 1f; x < 31f; x += 0.5f)
                        for (float z = 1f; z < 31f; z += 0.5f) { probes++; if (float.IsNaN(GroundAt(p, x, z))) missing++; }
                    int bad = p.SharedBoundaryMismatches(out int pairs);
                    string tag = guarded ? "guard on" : "guard OFF";
                    if (guarded)
                    {
                        Check(missing == 0, $"{tag}: random fuzz ({strokes} dig/add strokes, spheres and cubes r 0.3-3 m): {missing} of {probes} ground columns have no collider");
                        Check(bad == 0 && pairs > 0, $"{tag}: fuzz chunk boundaries: {bad} mismatching shared voxels over {pairs} pairs");
                        Check(p.VisualPhysicsMismatches() == 0, $"{tag}: fuzz render/collider mismatches 0");
                        Check(p.OverflowChunks == 0, $"{tag}: fuzz overflowing chunks {p.OverflowChunks}");
                    }
                    else Info($"{tag}: same fuzz leaves {missing} of {probes} ground columns without a collider, {bad} boundary mismatches, {p.OverflowChunks} overflowing chunks, mismatches {p.VisualPhysicsMismatches()}");
                }
                finally { Release(p); }
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 3. Buffer ring: no stroke changes a single voxel inside the zone; the rest of the stroke still applies.
        // ---------------------------------------------------------------------------------------------------------------
        void BufferRing()
        {
            var cfg = Flat();
            var p = Generate(Make, cfg);
            try
            {
                float ground = cfg.baseHeight;
                var feet = new Vector3(16f, ground, 16f);
                float capR = 0.3f, ring = 0.25f, zoneR = capR + ring;
                var a = feet + Vector3.up * capR;
                var b = feet + Vector3.up * (1.8f - capR);
                p.SetProtectZone(p.Root.TransformPoint(a), p.Root.TransformPoint(b), zoneR);
                float vs = cfg.voxelSize;
                // Snapshot every voxel whose centre is inside the zone.
                var snap = new List<(int3, float)>();
                int3 lo = (int3)math.floor((float3)(a - Vector3.one * (zoneR + 0.5f)) / vs), hi = (int3)math.ceil((float3)(b + Vector3.one * (zoneR + 0.5f)) / vs);
                for (int x = lo.x; x <= hi.x; x++) for (int y = lo.y; y <= hi.y; y++) for (int z = lo.z; z <= hi.z; z++)
                {
                    var pos = new Vector3(x, y, z) * vs;
                    float t = Mathf.Clamp01(Vector3.Dot(pos - a, b - a) / (b - a).sqrMagnitude);
                    if ((pos - Vector3.Lerp(a, b, t)).magnitude <= zoneR) snap.Add((new int3(x, y, z), p.VoxelValueAt(new int3(x, y, z))));
                }
                // Strokes aimed at, beside and under the player, dig and add, spheres and cubes.
                int accepted = 0, rejected = 0, clipped = 0;
                void S(Vector3 c, float r, ActionType act, BrushType br)
                {
                    long before = p.ClippedEdits;
                    bool ok = p.Enqueue(new VoxelEdit { center = c, radius = r, intensity = 1f, action = act, brush = br });
                    if (ok) accepted++; else rejected++;
                    if (p.ClippedEdits > before) clipped++;
                }
                foreach (var act in new[] { ActionType.Dig, ActionType.Add })
                    foreach (var br in new[] { BrushType.Sphere, BrushType.RoundedCube })
                    {
                        S(feet + Vector3.up * 0.9f, 1.0f, act, br);             // inside the capsule: nothing left to apply
                        S(feet, 1.2f, act, br);                                 // at the feet
                        S(feet + new Vector3(1.0f, 0f, 0f), 1.0f, act, br);     // beside him, overlaps the ring
                        S(feet + new Vector3(0f, -0.9f, 0.6f), 1.5f, act, br);  // under the feet
                        S(feet + new Vector3(0.4f, 1.8f, 0f), 1.0f, act, br);   // head height
                        p.Tick();
                    }
                Pump(p);
                int changed = 0;
                foreach (var (v, val) in snap) if (math.asuint(p.VoxelValueAt(v)) != math.asuint(val)) changed++;
                Check(snap.Count > 50 && changed == 0, $"buffer ring (capsule r {F(capR)} + {F(ring)} m): {changed} of {snap.Count} protected voxels changed by 20 strokes aimed at the player");
                Check(clipped > 0, $"strokes overlapping the ring are clipped, not rejected: {clipped} clipped, {rejected} rejected, {accepted} accepted");
                // A clipped stroke still applies outside the ring.
                float h0 = GroundAt(p, 17.9f, 16f);
                var q = new VoxelEdit { center = feet + new Vector3(1.5f, -0.2f, 0f), radius = 1.5f, intensity = 1f, action = ActionType.Dig, brush = BrushType.Sphere };
                var qq = q; var res = p.Guard(ref qq);
                Check(res == EditResult.Clipped && qq.radius > 0.2f && qq.radius < q.radius, $"stroke 1.5 m from the player: {res}, radius {F(q.radius)} -> {F(qq.radius)} m");
                var far = new VoxelEdit { center = feet + new Vector3(6f, -0.2f, 0f), radius = 1.5f, intensity = 1f, action = ActionType.Dig, brush = BrushType.Sphere };
                var ff = far; Check(p.Guard(ref ff) == EditResult.Applied && ff.radius == far.radius, "stroke 6 m away is untouched by the ring");
                p.Dig(far.center, far.radius); Pump(p);
                Check(GroundAt(p, 22f, 16f) < ground - 0.8f, $"a far stroke still digs: ground {F(GroundAt(p, 22f, 16f))} m (was {F(ground)})");
                p.ClearProtectZone();
                var cc = p.ClippedEdits; p.Dig(feet, 1f); Check(p.ClippedEdits == cc, "with the zone cleared the same stroke is not clipped");
                Pump(p);
            }
            finally { Release(p); }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // 4. Added terrain: surface slope and a CharacterController with the player's real settings walking over it.
        // ---------------------------------------------------------------------------------------------------------------
        public enum AddStyle { OldSphereAbove, AddAtSurface }

        /// <summary>Max slope (degrees) of the top surface along +x from the mound centre, measured over 0.25 m (the voxel size).</summary>
        static float MaxSlopeDeg(VoxelPatch p, float cx, float cz, float span, out float height)
        {
            float prev = GroundAt(p, cx - 0.01f, cz); float max = 0f; height = float.NegativeInfinity;
            var hs = new List<float>(); var xs = new List<float>();
            for (float x = cx - 0.01f; x < cx + span; x += 0.05f) { hs.Add(GroundAt(p, x, cz)); xs.Add(x); }
            for (int i = 0; i < hs.Count; i++) if (!float.IsNaN(hs[i]) && hs[i] > height) height = hs[i];
            int w = 5; // 0.25 m
            for (int i = 0; i + w < hs.Count; i++)
            {
                float a = hs[i], b = hs[i + w];
                if (float.IsNaN(a) || float.IsNaN(b)) continue;
                float ang = Mathf.Atan2(Mathf.Abs(a - b), 0.25f) * Mathf.Rad2Deg;
                if (ang > max) max = ang;
            }
            return max;
        }

        public static void ApplyAdd(VoxelPatch p, AddStyle style, Vector3 groundPoint, float r)
        {
            switch (style)
            {
                case AddStyle.OldSphereAbove: p.Add(groundPoint + Vector3.up * (r * 0.5f), r); break;
                default: p.AddAtSurface(groundPoint, Vector3.up, r); break;
            }
        }

        /// <summary>Walks a CharacterController (player settings) along +x over the origin; returns how far it got (metres), or NaN if the controller can't run here.</summary>
        static float WalkAcross(VoxelPatch p, float startX, float z, float distance, out bool controlOk)
        {
            var go = new GameObject("[VoxelPatchWalkTest]") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var cc = go.AddComponent<CharacterController>();
                cc.height = 1.8f; cc.radius = 0.3f; cc.center = new Vector3(0f, 0.9f, 0f); cc.slopeLimit = 50f; cc.stepOffset = 0.35f; cc.skinWidth = 0.03f; cc.minMoveDistance = 0.001f;
                float gy = GroundAt(p, startX, z);
                cc.enabled = false;
                go.transform.position = p.Root.TransformPoint(new Vector3(startX, gy + 0.05f, z));
                cc.enabled = true;
                Physics.SyncTransforms();
                float startWorldX = go.transform.position.x;
                for (int i = 0; i < 900; i++)
                {
                    cc.Move(new Vector3(0.04f, -0.08f, 0f));   // about 2.4 m/s at 60 Hz, with gravity pull
                    if (go.transform.position.x - startWorldX >= distance) break;
                }
                controlOk = true;
                return go.transform.position.x - startWorldX;
            }
            catch (Exception e) { Debug.LogWarning("[VoxelPatch regression] CharacterController walk unavailable: " + e.Message); controlOk = false; return float.NaN; }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        void MoundsAndWalking()
        {
            float r = 1.0f;
            // Control: flat ground must be walkable, otherwise the walk checks are meaningless in this host.
            {
                var p0 = Generate(Make, Flat());
                try
                {
                    float d = WalkAcross(p0, 8f, 16f, 4f, out bool ok);
                    Check(ok && d >= 3.9f, $"control: CharacterController (player settings: height 1.8, radius 0.3, slope 50, step 0.35, skin 0.03) walks {F(d)} m of 4 m across flat patch ground");
                }
                finally { Release(p0); }
            }
            foreach (AddStyle style in Enum.GetValues(typeof(AddStyle)))
            {
                var cfg = Flat();
                var p = Generate(Make, cfg);
                try
                {
                    var gp = new Vector3(16f, cfg.baseHeight, 16f);
                    ApplyAdd(p, style, gp, r);
                    Pump(p);
                    float slope = MaxSlopeDeg(p, 16f, 16f, 2.5f, out float top);
                    // Walk from x = 12 straight through the mound centre to x = 20.
                    float d = WalkAcross(p, 12f, 16f, 8f, out bool ok);
                    string name = style.ToString();
                    if (style == AddStyle.OldSphereAbove) Check(!(ok && d >= 7.9f), $"repro of the first playtest (sphere centred above the ground): the controller is blocked ({F(d)} of 8 m)");
                    Info($"add style {name}: mound top {F(top - cfg.baseHeight)} m above ground, steepest 0.25 m slope {F(slope)} deg (controller limit 50), controller walked {F(d)} of 8 m through it");
                    if (style == AddStyle.AddAtSurface)
                    {
                        Check(slope <= 50f, $"free add (AddAtSurface): steepest 0.25 m slope {F(slope)} deg is within the player's 50 deg slope limit");
                        Check(ok && d >= 7.9f, $"free add (AddAtSurface): the player's controller walks over the added mound ({F(d)} of 8 m)");
                    }
                }
                finally { Release(p); }
            }
        }

        public string Markdown()
        {
            var sb = new StringBuilder();
            sb.Append($"Regression: {Passed} passed, {Failed} failed.\n\n");
            foreach (var l in Lines) sb.Append("- ").Append(l).Append('\n');
            return sb.ToString();
        }
    }
}
