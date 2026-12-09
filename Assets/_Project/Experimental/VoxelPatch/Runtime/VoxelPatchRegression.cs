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
