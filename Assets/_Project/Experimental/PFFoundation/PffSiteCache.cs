// PFFoundation Phase 3 (2026-12-15, worktree only): persistent excavation-site cache ("generate once, load when needed, modify
// locally, save permanently"). The existing save architecture (ExcavationGrid in the save + replay) is not replaced; this adds a
// per-site on-disk store beside it:
//   sites_<body>.json  - the designated-site registry (stable site ids, planet-relative directions, seeds). Written ONCE when a
//                        body is first visited and only read afterwards: sites are never regenerated.
//   <body>/<site>.xps  - header (magic, format version, terrain key = body|radius|preset, site id, seed) + Deflate-compressed
//                        player modifications (the exact VoxelEdit stream, replayed on the deterministic initial voxels, which
//                        are cheap to rebuild from PF heights + strata seed) + artifact discovery/recovery state.
// All disk I/O runs on thread-pool tasks; the main thread only copies the edit list. A terrain-key mismatch never silently
// regenerates a modified site: the file is kept, the site is flagged Stale and nothing is replayed.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using DMI.Xenoarch.Experimental.VoxelPatch;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [Serializable] public sealed class PffSiteDef { public string id; public double x, y, z; public uint seed; public float holeRadius = 12f; public double3 Dir => math.normalize(new double3(x, y, z)); }
    [Serializable] public sealed class PffSiteRegistry { public int format = 1; public string body; public string terrainKey; public string created; public List<PffSiteDef> sites = new List<PffSiteDef>(); }

    public sealed class PffSiteRecord
    {
        public string SiteId; public uint Seed; public string TerrainKey;
        public readonly List<VoxelEdit> Edits = new List<VoxelEdit>();
        public readonly HashSet<int> Discovered = new HashSet<int>(), Recovered = new HashSet<int>();
        public bool Dirty, Stale; public string Note = "";
    }

    public static class PffSiteCache
    {
        public const int FormatVersion = 1; const uint Magic = 0x33465058; // "XPF3"
        public static string Root => PffArgs.Get("cache", Path.Combine(Application.persistentDataPath, "PFF3Cache"));
        public static long BytesWritten, BytesRead; public static double LastWriteMs, LastReadMs; public static int Writes, Reads;
        static string Safe(string s) { foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_'); return s; }
        public static string SiteFile(string body, string site) => Path.Combine(Root, Safe(body), Safe(site) + ".xps");

        public static PffSiteRegistry LoadOrCreateRegistry(string body, string terrainKey, Func<List<PffSiteDef>> generate, out bool created)
        {
            Directory.CreateDirectory(Root); string f = Path.Combine(Root, "sites_" + Safe(body) + ".json"); created = false;
            if (File.Exists(f)) { var r = JsonUtility.FromJson<PffSiteRegistry>(File.ReadAllText(f)); if (r != null && r.sites != null && r.sites.Count > 0) return r; }
            var reg = new PffSiteRegistry { body = body, terrainKey = terrainKey, created = DateTime.Now.ToString("s"), sites = generate() };
            File.WriteAllText(f, JsonUtility.ToJson(reg, true)); created = true; return reg; // registry is tiny: written once at first visit
        }

        public static Task<PffSiteRecord> LoadAsync(string body, string site, uint seed, string terrainKey)
        {
            string f = SiteFile(body, site);
            return Task.Run(() =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var rec = new PffSiteRecord { SiteId = site, Seed = seed, TerrainKey = terrainKey };
                if (!File.Exists(f)) { rec.Note = "new (no file)"; return rec; }
                try
                {
                    var bytes = File.ReadAllBytes(f); BytesRead += bytes.Length; Reads++;
                    using (var br = new BinaryReader(new MemoryStream(bytes)))
                    {
                        if (br.ReadUInt32() != Magic) { rec.Stale = true; rec.Note = "bad magic"; return rec; }
                        int ver = br.ReadInt32(); string key = br.ReadString(); string id = br.ReadString(); uint sd = br.ReadUInt32();
                        if (ver != FormatVersion || key != terrainKey || sd != seed) { rec.Stale = true; rec.Note = "STALE (format " + ver + ", key '" + key + "' vs '" + terrainKey + "'): kept, not replayed, not regenerated"; return rec; }
                        using (var ds = new DeflateStream(br.BaseStream, CompressionMode.Decompress))
                        using (var r = new BinaryReader(ds))
                        {
                            int n = r.ReadInt32();
                            for (int i = 0; i < n; i++)
                            {
                                var e = new VoxelEdit { center = new float3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), radius = r.ReadSingle(), intensity = r.ReadSingle(), action = (Digger.Modules.Core.Sources.ActionType)r.ReadByte(), brush = (Digger.Modules.Core.Sources.BrushType)r.ReadByte(), heightRatio = r.ReadSingle(), upsideDown = r.ReadBoolean(), rating = r.ReadSingle(), hardMin = r.ReadSingle(), hardMax = r.ReadSingle() };
                                rec.Edits.Add(e);
                            }
                            int d = r.ReadInt32(); for (int i = 0; i < d; i++) rec.Discovered.Add(r.ReadInt32());
                            int q = r.ReadInt32(); for (int i = 0; i < q; i++) rec.Recovered.Add(r.ReadInt32());
                        }
                    }
                    rec.Note = "loaded " + rec.Edits.Count + " edits, " + rec.Discovered.Count + " discovered, " + rec.Recovered.Count + " recovered, " + bytes.Length + " bytes";
                }
                catch (Exception ex) { rec.Stale = true; rec.Note = "read error " + ex.Message; }
                LastReadMs = sw.Elapsed.TotalMilliseconds; return rec;
            });
        }

        /// <summary>Snapshot on the main thread (list copy only), compress + write on a worker. Atomic replace (tmp + move).</summary>
        public static Task SaveAsync(string body, PffSiteRecord rec)
        {
            if (rec.Stale) return Task.CompletedTask;
            var edits = rec.Edits.ToArray(); var disc = new List<int>(rec.Discovered); var recov = new List<int>(rec.Recovered);
            string f = SiteFile(body, rec.SiteId), key = rec.TerrainKey, id = rec.SiteId; uint seed = rec.Seed; rec.Dirty = false;
            return Task.Run(() =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                var ms = new MemoryStream();
                using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) { bw.Write(Magic); bw.Write(FormatVersion); bw.Write(key); bw.Write(id); bw.Write(seed); }
                using (var ds = new DeflateStream(ms, System.IO.Compression.CompressionLevel.Optimal, true))
                using (var w = new BinaryWriter(ds))
                {
                    w.Write(edits.Length);
                    foreach (var e in edits) { w.Write(e.center.x); w.Write(e.center.y); w.Write(e.center.z); w.Write(e.radius); w.Write(e.intensity); w.Write((byte)e.action); w.Write((byte)e.brush); w.Write(e.heightRatio); w.Write(e.upsideDown); w.Write(e.rating); w.Write(e.hardMin); w.Write(e.hardMax); }
                    w.Write(disc.Count); foreach (var d in disc) w.Write(d);
                    w.Write(recov.Count); foreach (var d in recov) w.Write(d);
                }
                var bytes = ms.ToArray(); string tmp = f + ".tmp"; File.WriteAllBytes(tmp, bytes);
                if (File.Exists(f)) File.Delete(f); File.Move(tmp, f);
                BytesWritten += bytes.Length; Writes++; LastWriteMs = sw.Elapsed.TotalMilliseconds;
            });
        }
    }
}

