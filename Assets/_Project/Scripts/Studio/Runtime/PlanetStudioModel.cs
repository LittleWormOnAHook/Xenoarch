using System;
using System.Collections.Generic;
using System.Diagnostics;
using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.Studio
{
    /// <summary>Tab ids of the condensed Planets &amp; Terrain section (2026-12-14, merge of Planet and Moon Studio into Xenoarch Studio).</summary>
    public static class PlanetStudioTabs
    {
        public const string Category = "Planets & Terrain";
        public const string Terrain = "Planets&Terrain/Terrain";
        public const string Materials = "Planets&Terrain/MaterialsTextures";
        public const string Water = "Planets&Terrain/Water";
        public const string Publish = "Planets&Terrain/SavePublish";
    }

    // Draft catalogue (ProjectSettings/XenoarchPlanetStudioDrafts.json). Same field names as the old Planet and Moon Studio
    // window's private classes, so existing draft files load and re-save unchanged. Runtime-side so an in-game panel can reuse it.
    [Serializable] public sealed class PlanetDraftBody { public string id, name, parentId, orbitParentId; public bool moon; public float orbitAU; public PlanetCreatorSettings settings; }
    [Serializable] public sealed class PlanetDraftSystem { public string id, name, stellarClass; public Vector3 position; public List<PlanetDraftBody> bodies = new List<PlanetDraftBody>(); }
    [Serializable] public sealed class PlanetDraftLibrary
    {
        public List<PlanetDraftSystem> systems = new List<PlanetDraftSystem>();
        public List<PlanetDraftBody> bodies = new List<PlanetDraftBody>();
        public PlanetDraftLibrary Normalize()
        {
            if (systems == null) systems = new List<PlanetDraftSystem>();
            if (bodies == null) bodies = new List<PlanetDraftBody>();
            return this;
        }
    }

    /// <summary>
    /// Debounced auto-save of Proto's live values (materials, haze, terrain types), moved out of the Planet and Moon Studio
    /// window unchanged: any change marks the values dirty and <see cref="ProtoB2130.SaveLive"/> runs 0.8 s after the last
    /// change (editor only; in players SaveLive is a no-op). The editor ticks it every update, in Edit and Play mode.
    /// </summary>
    public static class ProtoLiveAutoSave
    {
        public const double DelaySeconds = 0.8;
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static double _dueAt;
        public static bool Pending { get; private set; }
        static double Now => Clock.Elapsed.TotalSeconds;

        public static void MarkChanged() { Pending = true; _dueAt = Now + DelaySeconds; }
        public static void Tick() { if (Pending && Now >= _dueAt) SaveNow(); }
        /// <summary>Writes the live values now (the "Save now" button). Returns false if the write failed (stays pending).</summary>
        public static bool SaveNow() { if (ProtoB2130.SaveLive()) { Pending = false; return true; } return false; }
        public static void FlushIfPending() { if (Pending) SaveNow(); }
        public static void Cancel() { Pending = false; }
    }

    /// <summary>The fixed sea level (Anthony 2026-12-14): radius + 5 % of the relief, height-texture value 0.55. Mirrors
    /// TonysMoonPlanetForgeBinder (ProtoCloudShell.AttachWater(radius + relief * 0.05)); display only.</summary>
    public static class PlanetStudioWater
    {
        public const float SeaLevelReliefFraction = 0.05f;
        public const float SeaLevelHeightTexture = 0.55f;
        public static float SeaLevelRadius(float radiusMeters, float reliefMeters) => radiusMeters + reliefMeters * SeaLevelReliefFraction;
        public static float SeaLevelAboveBase(float reliefMeters) => reliefMeters * SeaLevelReliefFraction;
    }
}
