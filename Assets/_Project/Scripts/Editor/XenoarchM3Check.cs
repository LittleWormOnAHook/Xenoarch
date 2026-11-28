using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Materials;
using DMI.Xenoarch.Save;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Phase 2 M3 focused code-level check (Edit Mode only: no Play Mode, no scenes, in-memory saves). Covers resource
    /// profiles built from the materials/strata data, generated material tables on their own stream, determinism (double
    /// builds + galaxy snapshot compare against the committed baseline), survey levels, compare data, overlay data and
    /// save/load of survey.records (current version and older saves without the key).
    /// Menu Xenoarch/Validate/Run Phase 2 M3 Check, or trigger file Temp/xenoarch_m3check.trigger. Report: Logs/xenoarch_m3_check.txt.
    /// </summary>
    [InitializeOnLoad]
    public static class XenoarchM3Check
    {
        public const string Trigger = "Temp/xenoarch_m3check.trigger";
        public const string ReportPath = "Logs/xenoarch_m3_check.txt";
        const string Moon = "body.sol.moon", Mars = "body.sol.mars";
        static int _pass, _fail;
        static readonly StringBuilder Report = new StringBuilder();
        static double _next;

        static XenoarchM3Check() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || !File.Exists(Trigger)) return;
            try { File.Delete(Trigger); } catch { return; }
            Run();
        }

        static void Check(bool ok, string what) { if (ok) _pass++; else _fail++; Report.AppendLine($"{(ok ? "PASS" : "FAIL")}  {what}"); }
        static void Section(string title) => Report.AppendLine($"--- {title}");
        static void Info(string line) => Report.AppendLine("      " + line);

        [MenuItem("Xenoarch/Validate/Run Phase 2 M3 Check", priority = 103)]
        public static bool Run()
        {
            _pass = _fail = 0; Report.Clear();
            Report.AppendLine($"Xenoarch Phase 2 M3 check {System.DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}, Unity {Application.unityVersion}");
            XenoarchConfig config = null;
            try { config = AssetDatabase.LoadAssetAtPath<XenoarchConfig>(XenoarchSetup.ConfigPath); RunAll(config); }
            catch (System.Exception e) { Check(false, "Unexpected exception: " + e); }
            finally
            {
                ResourceProfiles.ClearCache(); GeneratedMaterialTable.ClearCache();
                if (config != null && config.galaxy != null) ProceduralGalaxy.ResetForTooling(config.galaxy); // leave nothing generated behind
            }
            Report.AppendLine($"SUMMARY: {_pass} passed, {_fail} failed");
            Directory.CreateDirectory("Logs");
            File.WriteAllText(ReportPath, Report.ToString());
            Debug.Log($"[Xenoarch] Phase 2 M3 check: {_pass} passed, {_fail} failed ({ReportPath})");
            return _fail == 0;
        }

        static readonly System.Text.RegularExpressions.Regex Vec3 = new System.Text.RegularExpressions.Regex(@"\((-?[\d.]+), (-?[\d.]+), (-?[\d.]+)\)");
        static readonly System.Text.RegularExpressions.Regex Relief = new System.Text.RegularExpressions.Regex(@"relief=[\d.]+");
        static readonly System.Text.RegularExpressions.Regex SceneName = new System.Text.RegularExpressions.Regex(@"scene=\S+");
        static string Structural(string line)
        {
            line = Vec3.Replace(line, m => $"({m.Groups[1].Value}, y, {m.Groups[3].Value})");
            line = Relief.Replace(line, "relief=r");
            return SceneName.Replace(line, "scene=s");
        }

        static IEnumerable<CelestialBodyDefinition> AllBodies(GalaxyDefinition g)
        {
            foreach (var s in g.AllSystems) if (s != null) foreach (var b in s.AllBodies) if (b != null) yield return b;
        }

        static void RunAll(XenoarchConfig config)
        {
            Check(config != null && config.itemRegistry != null && config.galaxy != null, "Config, item registry and galaxy");
            if (config == null || config.itemRegistry == null || config.galaxy == null) return;
            var reg = config.itemRegistry;
            var s = new GameSession(config, reg, new MemorySaveStorage());
            var x = s.Exploration;
            var g = config.galaxy;

            // ---------------------------------------------------------------- authored bodies from the same data
            Section("Resource profiles: Moon and Mars from MaterialDefinition.bodies + StrataProfile");
            foreach (var bodyId in new[] { Moon, Mars })
            {
                var body = g.FindBody(bodyId);
                Check(body != null, $"{bodyId} exists");
                if (body == null) continue;
                var p = ResourceProfiles.Build(config, body, x.SitesOnBody(bodyId));
                var nodeMats = reg.Entries.OfType<MaterialDefinition>().Where(m => !m.refined && m.bodies != null && m.bodies.Contains(bodyId)).Select(m => m.Id).OrderBy(i => i).ToList();
                var profNodes = p.entries.Where(e => (e.source & ResourceSource.SurfaceNodes) != 0).Select(e => e.itemId).OrderBy(i => i).ToList();
                Check(nodeMats.SequenceEqual(profNodes), $"{bodyId}: node materials match MaterialsDirector's list [{string.Join(", ", profNodes)}]");
                var strata = StrataProfile.For(config.strata, bodyId);
                var strataIds = strata != null ? strata.bands.Where(b => b != null && !string.IsNullOrEmpty(b.itemId)).Select(b => b.itemId).Distinct().OrderBy(i => i).ToList() : new List<string>();
                var profStrata = p.entries.Where(e => (e.source & ResourceSource.Strata) != 0).Select(e => e.itemId).OrderBy(i => i).ToList();
                Check(strata != null && strataIds.SequenceEqual(profStrata), $"{bodyId}: strata materials match {(strata != null ? strata.name : "(none)")} [{string.Join(", ", profStrata)}]");
                Check(p.entries.All(e => e.abundance > 0f && e.abundance <= 1f), $"{bodyId}: abundance in (0, 1] for all {p.entries.Count} entries");
                Check(!p.generated && p.regions.Count > 0, $"{bodyId}: authored profile with {p.regions.Count} region(s)");
                foreach (var e in p.entries) Info($"{bodyId} {e.itemId}: {e.abundance:0.000} {ResourceProfiles.BandText(e.Band)} src={e.source} nodes={e.nodeCount}");
            }

            // ---------------------------------------------------------------- generated tables
            Section("Generated planets: material table first, own stream, strata unchanged");
            int gen = 0, genOk = 0, giants = 0, empties = 0;
            foreach (var b in AllBodies(g))
            {
                if (!ProceduralGalaxy.IsGenerated(b.Id)) continue;
                gen++;
                var rec = ProceduralGalaxy.Recipe(b.Id);
                var t1 = GeneratedMaterialTable.Build(config, b.Id, g.seed);
                var t2 = GeneratedMaterialTable.Build(config, b.Id, g.seed);
                bool ok = t1 != null && t2 != null
                          && ReferenceEquals(t1.strata, StrataProfile.For(config.strata, b.Id))
                          && t1.nodes.Count > 0 && t1.fields.Count >= 2
                          && t1.nodes.Select(n => n.itemId + n.count).SequenceEqual(t2.nodes.Select(n => n.itemId + n.count))
                          && t1.fields.Select(f => f.id + f.centre + f.radius + string.Join(",", f.itemIds)).SequenceEqual(t2.fields.Select(f => f.id + f.centre + f.radius + string.Join(",", f.itemIds)))
                          && t1.nodes.All(n => t1.FieldsFor(n.itemId).Count > 0)
                          && t1.fields.All(f => Mathf.Abs(f.centre.x) + f.radius <= ProceduralGalaxy.TerrainSize * 0.5f && Mathf.Abs(f.centre.y) + f.radius <= ProceduralGalaxy.TerrainSize * 0.5f);
                if (ok) genOk++;
                else Info($"table problem on {b.Id} ({rec?.type})");
            }
            foreach (var b in AllBodies(g))
            {
                var rec = ProceduralGalaxy.Recipe(b.Id);
                bool noGround = b.kind == CelestialKind.Star || b.kind == CelestialKind.Station || !b.HasLanding;
                if (!noGround) continue;
                giants++;
                if (ResourceProfiles.Build(config, b, x.SitesOnBody(b.Id)).entries.Count == 0) empties++;
            }
            Check(gen > 0 && genOk == gen, $"Generated planets with a valid, repeatable table (strata = type profile, nodes in fields, fields on the terrain): {genOk}/{gen}");
            Check(empties == giants, $"Stars, stations and orbit-only bodies have empty profiles: {empties}/{giants}");
            Check(ProceduralGalaxy.Stream("body.x", GeneratedMaterialTable.StreamName, 1337).Next() != ProceduralGalaxy.Stream("body.x", GeneratedMaterialTable.FieldStreamName, 1337).Next(), "Node and field streams are independent");

            // ---------------------------------------------------------------- determinism
            Section("Determinism");
            var sig1 = new StringBuilder(); var sig2 = new StringBuilder();
            foreach (var b in AllBodies(g)) sig1.Append(ResourceProfiles.Build(config, b, x.SitesOnBody(b.Id)).Signature());
            ResourceProfiles.ClearCache(); GeneratedMaterialTable.ClearCache();
            foreach (var b in AllBodies(g)) sig2.Append(ResourceProfiles.For(config, b, x.SitesOnBody(b.Id)).Signature());
            Check(sig1.Length > 0 && sig1.ToString() == sig2.ToString(), $"Every body's profile is identical across builds ({sig1.Length} chars, hash {MaterialsDirector.StableHash(sig1.ToString()):X8})");
            Directory.CreateDirectory("Logs");
            File.WriteAllText("Logs/xenoarch_resource_profiles.txt", sig1.ToString());
            bool snap = XenoarchGalaxySnapshot.Compare();
            // Strict compare also sees terrain heights, which come from baked height profiles / baked scenes (committed
            // after the baseline was recorded). The structural compare ignores only heights, relief and scene names:
            // ids, seeds, types, x/z positions, counts, pool and site lists must be identical.
            int strictDiff = 0, structDiff = 0;
            if (File.Exists(XenoarchGalaxySnapshot.BaselinePath) && File.Exists(XenoarchGalaxySnapshot.SnapshotPath))
            {
                var ba = File.ReadAllLines(XenoarchGalaxySnapshot.BaselinePath).Where(l => !l.StartsWith("#")).ToList();
                var cu = File.ReadAllLines(XenoarchGalaxySnapshot.SnapshotPath).Where(l => !l.StartsWith("#")).ToList();
                structDiff = System.Math.Abs(ba.Count - cu.Count);
                for (int i = 0; i < System.Math.Min(ba.Count, cu.Count); i++)
                {
                    if (ba[i] == cu[i]) continue;
                    strictDiff++;
                    if (Structural(ba[i]) != Structural(cu[i])) { structDiff++; if (structDiff <= 5) Info($"structural diff: {cu[i].Trim()}"); }
                }
            }
            else structDiff = -1;
            Info($"Strict galaxy snapshot compare: {(snap ? "PASS" : "FAIL")} ({strictDiff} line(s) differ, see Logs/xenoarch_galaxy_compare.txt)");
            Check(snap, $"Galaxy snapshot strict compare vs committed baseline (re-recorded with the M3 wiring): ids, seeds, types, positions, heights, sites and pool unchanged ({strictDiff} differing line(s), {structDiff} structural)");
            // The snapshot tool rebuilt the galaxy: profiles must not change because of that either.
            ResourceProfiles.ClearCache(); GeneratedMaterialTable.ClearCache();
            var s2 = new GameSession(config, reg, new MemorySaveStorage());
            var sig3 = new StringBuilder();
            foreach (var b in AllBodies(g)) sig3.Append(ResourceProfiles.Build(config, b, s2.Exploration.SitesOnBody(b.Id)).Signature());
            Check(sig3.ToString() == sig1.ToString(), "Profiles identical after the galaxy is regenerated");
            s = s2; x = s.Exploration;

            // ---------------------------------------------------------------- survey levels
            Section("Survey records (levels derived from orbital passes / landing)");
            var sv = s.Survey;
            Check(sv != null, "GameSession.Survey exists");
            if (sv == null) return;
            int recorded = 0; sv.Recorded += (id, l) => recorded++;
            x.Ship.currentBodyId = Moon; x.Ship.landed = false; x.Ship.docked = false;
            if (sv.State.records.Count > 0) Info($"New Game start already recorded {sv.State.records.Count} body(ies) (landed start); cleared for the test");
            sv.State.records.Clear();
            Check(sv.Level(Moon) == SurveyLevel.None && sv.VisibleRegions(Moon).Count == 0, "Moon starts unsurveyed with no visible regions");
            x.SetLanded(true, false);
            Check(sv.Level(Moon) == SurveyLevel.Sampled && !sv.AbundanceKnown(Moon), "Landing on the Moon records Sampled (materials, no amounts)");
            x.SetLanded(false, false);
            Check(sv.Level(Moon) == SurveyLevel.Sampled, "Taking off keeps the record");
            x.OrbitalScanPass();
            Check(sv.Level(Moon) == SurveyLevel.Surveyed && sv.AbundanceKnown(Moon), "First orbital pass: Surveyed (abundance)");
            x.Ship.scannerLevel = Mathf.Max(1, x.Ship.scannerLevel);
            x.OrbitalScanPass();
            var vis = sv.VisibleRegions(Moon); var shapes = sv.Overlay(Moon);
            Check(sv.Level(Moon) == SurveyLevel.Mapped && shapes.Count == vis.Count, $"Second pass: Mapped; overlay shapes = visible regions ({shapes.Count})");
            Check(recorded == 3, $"Recorded raised once per new level ({recorded}/3)");
            Check(s.Log.HasId($"survey:{Moon}:3") && s.Log.HasId($"survey:{Moon}:2") && s.Log.HasId($"survey:{Moon}:1"), "Each new level is posted through NotificationService (deduped Captain's Log entries survey:<body>:<level>)");
            x.Body(Moon).orbitalScanPasses = 0; sv.Sync(Moon);
            Check(sv.Level(Moon) == SurveyLevel.Mapped, "A record never goes down");
            var mp = sv.Profile(Moon);
            string firstMat = mp != null && mp.entries.Count > 0 ? mp.entries[0].itemId : null;
            Check(firstMat == null || sv.Overlay(Moon, firstMat).All(sh => sv.Profile(Moon).regions.First(r => r.id == sh.regionId).itemIds.Contains(firstMat)), $"Overlay filter by material ({firstMat})");

            // ---------------------------------------------------------------- compare
            Section("Nav compare data");
            Check(sv.Pin(Moon), "Pin a surveyed body");
            Check(!sv.Pin(Mars), "Unsurveyed body cannot be pinned");
            x.Body(Mars).orbitalScanPasses = 1; sv.Sync(Mars, false);
            Check(sv.Pin(Mars) && !sv.Pin(Mars), "Pin Mars once surveyed (no duplicates)");
            var rows = sv.Compare(new[] { Moon, Mars, "body.unknown" });
            var reg1 = rows.FirstOrDefault(r => r.itemId == "material.regolith");
            Check(reg1 != null && reg1.cells.Count == 3 && reg1.cells[0] != "?" && reg1.cells[1] != "?" && reg1.cells[2] == "?", $"Regolith row: {(reg1 != null ? string.Join(" | ", reg1.cells) : "missing")}");
            var he = rows.FirstOrDefault(r => r.itemId == "material.helium3");
            Check(he == null || he.cells[1] == "-", "Helium-3 (Moon only) shows '-' for Mars");
            foreach (var r in rows) Info($"{r.name}: {string.Join(" | ", r.cells)}");

            // ---------------------------------------------------------------- overlay presentation data
            Section("Overlay data used by the scanner map (Moon, Mapped)");
            var all = sv.Overlay(Moon); var ghosts = sv.GhostOverlay(Moon);
            Check(all.Count > 0 && all.All(sh => sh.itemIds != null && sh.tints != null && sh.itemIds.Count == sh.tints.Count && sh.itemIds.Count > 0 && !sh.ghost), $"Overlay shapes carry matching material ids and tints ({all.Count} shape(s))");
            Check(ghosts.All(sh => sh.ghost) && all.Count + ghosts.Count <= sv.Profile(Moon).regions.Count, $"Out-of-coverage regions are ghosts without detail ({ghosts.Count} ghost(s))");
            var strataOnly = sv.Overlay(Moon, ResourceSurveyService.StrataFilter);
            Check(strataOnly.All(sh => sh.kind == ResourceRegionKind.DigSiteStrata), $"Strata filter yields only strata regions ({strataOnly.Count})");
            Check(sv.ShowOverlay, "Overlay is shown by default");
            sv.ShowOverlay = false; var offState = JsonUtility.ToJson(sv.State); sv.ShowOverlay = true;
            Check(offState.Contains("\"hideOverlay\":true") && sv.ShowOverlay, "Overlay toggle is part of the survey state (persisted)");
            Check(all.All(sh => !string.IsNullOrEmpty(sv.RegionTitle(sv.Profile(Moon).regions.First(r => r.id == sh.regionId)))), "Every visible region has a player-facing title");

            // ---------------------------------------------------------------- save / load
            Section("Save/load of survey.records (no migration: CurrentVersion stays " + SaveService.CurrentVersion + ")");
            Check(SaveService.CurrentVersion == 1, "SaveService.CurrentVersion unchanged (1)");
            int recCount = sv.State.records.Count; var pins = sv.State.compare.ToList();
            Check(s.Saves.Save("m3"), "Save");
            s.StartNewGame();
            Check(sv.Level(Mars) == SurveyLevel.None && sv.Level(Moon) <= SurveyLevel.Sampled && sv.State.compare.Count == 0, $"New Game clears records and pins ({sv.State.records.Count} start record(s) from a landed start)");
            int recordedBeforeLoad = recorded;
            for (int i = 0; i < 2; i++) { Check(s.Saves.TryRead("m3", out var f, out var err), $"Read (pass {i + 1}) {err}"); s.Saves.Apply(f); }
            Check(recorded == recordedBeforeLoad && !s.Saves.Applying, $"Loading a save raises no survey records / toasts (SaveService.Applying suppresses them; {recorded - recordedBeforeLoad} raised)");
            Check(sv.State.records.Count == recCount && sv.Level(Moon) == SurveyLevel.Mapped && sv.Level(Mars) == SurveyLevel.Surveyed && sv.State.compare.SequenceEqual(pins),
                $"Records ({sv.State.records.Count}/{recCount}), levels and pins [{string.Join(", ", sv.State.compare)}] restored");

            // Older save: same file without the new key -> starts empty, back-filled from the orbital passes it holds.
            Check(s.Saves.TryRead("m3", out var old, out _), "Read for the old-save test");
            old.sections.RemoveAll(sec => sec.key == ResourceSurveyService.Key);
            x.Body(Mars).orbitalScanPasses = 1;
            s.Saves.Apply(old);
            Check(sv.Level(Mars) == SurveyLevel.Surveyed && sv.State.compare.Count == 0 && sv.State.records.All(r => r.firstAt < 0f),
                $"Save without survey.records: back-filled from orbital passes ({sv.State.records.Count} record(s), times unknown), no pins");
            var before = JsonUtility.ToJson(sv.State); s.Saves.Apply(old);
            Check(JsonUtility.ToJson(sv.State) == before, "Back-fill is idempotent");

            // Shuttle descents never set Ship.landed: ShipTravel calls NoteLanded, which must record Sampled on its own.
            sv.State.records.Clear(); x.Ship.landed = false; x.Ship.docked = false; x.Ship.currentBodyId = Moon; x.Body(Moon).orbitalScanPasses = 0;
            int rc = recorded;
            Check(sv.Level(Moon) == SurveyLevel.None && sv.NoteLanded(Moon) && sv.Level(Moon) == SurveyLevel.Sampled && recorded == rc + 1, "NoteLanded records Sampled without Ship.landed (shuttle descent)");
            Check(!sv.NoteLanded(Moon) && recorded == rc + 1, "NoteLanded is idempotent (no second Recorded)");
        }
    }
}
