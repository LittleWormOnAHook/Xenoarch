// TEMPORARY - Zeno3 2026-12-13. Material validation + heightmap detail benchmark probe (read-only).
// Armed only by Temp/zeno3_probe.trigger (content: any of "shader", "tex", "bench"). Writes Logs/zeno3_probe_<mode>.txt.
// Modifies no assets, scenes or settings; never enters Play Mode. DELETE this folder once the material baseline is accepted.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering; using UnityEngine.Experimental.Rendering;
using Debug = UnityEngine.Debug;

namespace DMI.Xenoarch.EditorTools.Zeno3Temp
{
    [InitializeOnLoad]
    static class Zeno3MaterialProbe
    {
        const string Trigger = "Temp/zeno3_probe.trigger";

        static Zeno3MaterialProbe() { EditorApplication.update += Tick; }

        static void Tick()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (!File.Exists(Trigger)) return;
            string mode = File.ReadAllText(Trigger).Trim().ToLowerInvariant();
            File.Delete(Trigger);
            foreach (var m in new[] { "tex", "bench", "shader" })
            {
                if (!mode.Contains(m)) continue;
                var sb = new StringBuilder();
                var sw = Stopwatch.StartNew();
                try
                {
                    if (m == "tex") Textures(sb);
                    else if (m == "bench") Bench(sb);
                    else Shaders(sb);
                }
                catch (Exception e) { sb.AppendLine("EXCEPTION " + e); }
                sb.AppendLine($"(probe '{m}' took {sw.Elapsed.TotalSeconds:0.0} s)");
                File.WriteAllText($"Logs/zeno3_probe_{m}.txt", sb.ToString());
                Debug.Log($"[Zeno3Probe] {m} done -> Logs/zeno3_probe_{m}.txt");
            }
        }

        // ------------------------------------------------------------------ shaders
        static void Shaders(StringBuilder sb)
        {
            foreach (var name in new[] { "Xenoarch/Landscape Close-Up Detail", "Xenoarch/Experimental/Landscape Close-Up Detail DigClip" })
            {
                var sh = Shader.Find(name);
                if (sh == null) { sb.AppendLine("MISSING SHADER " + name); continue; }
                var msgs = ShaderUtil.GetShaderMessages(sh);
                sb.AppendLine($"== {name}  ShaderHasError={ShaderUtil.ShaderHasError(sh)} importMessages={msgs.Length} supported={sh.isSupported}");
                foreach (var m in msgs) sb.AppendLine($"   import {m.severity} [{m.platform}] {m.file}:{m.line} {m.message}");
                var data = ShaderUtil.GetShaderData(sh);
                int ok = 0, fail = 0, warn = 0;
                var seen = new HashSet<string>();
                for (int s = 0; s < data.SubshaderCount; s++)
                {
                    var rp = sh.FindSubshaderTagValue(s, new ShaderTagId("RenderPipeline")).name;
                    if (rp != "UniversalPipeline") { sb.AppendLine($"   subshader {s} RenderPipeline='{rp}' skipped (project is URP)"); continue; }
                    var sub = data.GetSerializedSubshader(s);
                    for (int p = 0; p < sub.PassCount; p++)
                    {
                        var pass = sub.GetPass(p);
                        foreach (var st in new[] { ShaderType.Vertex, ShaderType.Fragment })
                        {
                            if (!pass.HasShaderStage(st)) continue;
                            var all = ShaderUtil.GetPassKeywords(sh, new PassIdentifier((uint)s, (uint)p), st);
                            var max = new List<string> { "_SGT_SHAPE_SPHERE" };
                            foreach (var k in all) if (k.name.StartsWith("_SGT_") && !k.name.StartsWith("_SGT_SHAPE_")) max.Add(k.name);
                            var sets = new List<string[]> { new[] { "_SGT_SHAPE_SPHERE" }, max.ToArray(),
                                new[] { "_SGT_SHAPE_SPHERE", "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT", "_ADDITIONAL_LIGHTS", "_SCREEN_SPACE_OCCLUSION" } };
                            for (int k = 0; k < sets.Count; k++)
                            {
                                var info = pass.CompileVariant(st, sets[k], ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64, false);
                                int e = 0, w = 0;
                                foreach (var m in info.Messages)
                                {
                                    if (m.severity == ShaderCompilerMessageSeverity.Error) e++; else w++;
                                    string key = m.severity + m.message;
                                    if (seen.Add(key)) sb.AppendLine($"   {m.severity} pass {p} '{pass.Name}' {st} set{k}: {m.file}:{m.line} {m.message} {m.messageDetails}");
                                }
                                if (info.Success && e == 0) ok++; else fail++;
                                warn += w;
                                if (k == 1) sb.AppendLine($"   pass {p,2} '{pass.Name}' {st,-8} set{k}({sets[k].Length} kw) success={info.Success} {Stat(info.ShaderData)}");
                            }
                        }
                    }
                }
                sb.AppendLine($"   variants compiled OK={ok} FAILED={fail} warnings={warn}");
            }
        }

        // DXBC STAT chunk: instruction counts of the compiled D3D11 blob.
        static string Stat(byte[] b)
        {
            if (b == null) return "no blob";
            for (int i = 0; i + 32 < b.Length; i++)
            {
                if (b[i] != 'D' || b[i + 1] != 'X' || b[i + 2] != 'B' || b[i + 3] != 'C') continue;
                int count = BitConverter.ToInt32(b, i + 28);
                for (int c = 0; c < count && c < 32; c++)
                {
                    int off = i + BitConverter.ToInt32(b, i + 32 + c * 4);
                    if (off + 8 > b.Length) break;
                    if (b[off] == 'S' && b[off + 1] == 'T' && b[off + 2] == 'A' && b[off + 3] == 'T')
                    {
                        int d = off + 8;
                        int U(int k) => d + k * 4 + 4 <= b.Length ? BitConverter.ToInt32(b, d + k * 4) : -1;
                        return $"instr={U(0)} temps={U(1)} dynFlow={U(8)} texSample={U(14)} texLoad={U(15)} texCmp={U(16)} texBias={U(17)} texGrad={U(18)}";
                    }
                }
                return "DXBC without STAT";
            }
            return "no DXBC";
        }

        // ------------------------------------------------------------------ textures
        static void Textures(StringBuilder sb)
        {
            long total = 0;
            var albedos = new List<Texture2D>();
            foreach (var path in Directory.GetFiles("Assets/_Project/Resources/XenoGeo"))
            {
                if (path.EndsWith(".meta")) continue;
                string p = path.Replace('\\', '/');
                var ti = AssetImporter.GetAtPath(p) as TextureImporter;
                var t = AssetDatabase.LoadAssetAtPath<Texture2D>(p);
                if (t == null || ti == null) { sb.AppendLine("NOT A TEXTURE " + p); continue; }
                long gpu = 0; int w = t.width, h = t.height;
                float bpp = GraphicsFormatUtility.GetBlockSize(t.graphicsFormat) * 8f / (GraphicsFormatUtility.GetBlockWidth(t.graphicsFormat) * GraphicsFormatUtility.GetBlockHeight(t.graphicsFormat));
                for (int m = 0; m < t.mipmapCount; m++) { gpu += (long)Mathf.Ceil(Mathf.Max(1, w >> m) * Mathf.Max(1, h >> m) * bpp / 8f); }
                total += gpu;
                var src = new FileInfo(path).Length;
                sb.AppendLine($"{Path.GetFileName(p),-28} {w}x{h} {t.format} ({t.graphicsFormat}) mips={t.mipmapCount} sRGB={ti.sRGBTexture} max={ti.maxTextureSize} comp={ti.textureCompression} aniso={t.anisoLevel} filter={t.filterMode} wrap={t.wrapMode} readable={t.isReadable} gpuBytes={gpu / 1048576f:0.00} MB profilerRuntime={Profiler.GetRuntimeMemorySizeLong(t) / 1048576f:0.00} MB sourceFile={src / 1048576f:0.0} MB");
                if (!ti.sRGBTexture) continue;
                albedos.Add(t);
            }
            sb.AppendLine($"TOTAL GPU (computed from format x mips): {total / 1048576f:0.00} MB");
            // Same downsample + readback as the runtime binder's MeanLuminance (cost and values).
            foreach (var t in albedos)
            {
                var sw = Stopwatch.StartNew();
                float mean = MeanLuminance(t);
                sb.AppendLine($"MeanLuminance {t.name}: {mean:0.000} in {sw.Elapsed.TotalMilliseconds:0.00} ms (editor, includes GPU sync)");
            }
        }

        static float MeanLuminance(Texture2D tex)
        {
            const int N = 32;
            var rt = RenderTexture.GetTemporary(N, N, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var prev = RenderTexture.active;
            Graphics.Blit(tex, rt);
            RenderTexture.active = rt;
            var read = new Texture2D(N, N, TextureFormat.RGBA32, false, true);
            read.ReadPixels(new Rect(0, 0, N, N), 0, 0, false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            var px = read.GetPixels();
            UnityEngine.Object.DestroyImmediate(read);
            double sum = 0;
            for (int i = 0; i < px.Length; i++) sum += px[i].r * 0.299 + px[i].g * 0.587 + px[i].b * 0.114;
            return (float)(sum / px.Length);
        }

        // ------------------------------------------------------------------ heightmap benchmark
        const string MarsDir = "Assets/_Creepy_Cat/_3D Scifi Kit Vol 3/Prefabs/Props/_Update 1.15-New Mars Terrain/";
        const string MoonDir = "Assets/_Creepy_Cat/_3D Scifi Kit Vol 3/Prefabs/Props/_Update 1.14-New Moon Terrain/";

        static void Bench(StringBuilder sb)
        {
            foreach (var a in new[] { MarsDir + "Seamless_Mars_Surface.asset", MarsDir + "Seamless_Mars_Surface_B.asset", MarsDir + "Seamless_Mars_Surface_Big.asset", MoonDir + "Moon_Closed_A.asset" })
            {
                var td = AssetDatabase.LoadAssetAtPath<TerrainData>(a);
                if (td == null) { sb.AppendLine("no TerrainData " + a); continue; }
                sb.AppendLine($"TerrainData {Path.GetFileName(a)}: size={td.size} heightmapRes={td.heightmapResolution} texel={td.size.x / (td.heightmapResolution - 1):0.###} m layers={td.terrainLayers.Length}");
            }
            BenchRaw(sb, MarsDir + "Seamless_Mars_A_Height_4K.raw", "Mars");
            BenchRaw(sb, MoonDir + "Moon_Closed_A_Height_4K.raw", "Moon");

            // Baseline: the existing procedural mountain function (managed, not Burst), per sample.
            var dirRng = new System.Random(7);
            var center = new Unity.Mathematics.float3(1, 0, 0);
            var sw = Stopwatch.StartNew();
            float acc = 0; const int NP = 1000000;
            for (int i = 0; i < NP; i++)
            {
                var d = Unity.Mathematics.math.normalize(new Unity.Mathematics.float3(1f, (float)dirRng.NextDouble() * 0.2f - 0.1f, (float)dirRng.NextDouble() * 0.2f - 0.1f));
                acc += DMI.Xenoarch.Integrations.PlanetForge.ProtoGeographyV1.AdditionalHeight(d, 200f, 620f, center, 2130, 370f, 1000f);
            }
            sb.AppendLine($"Existing ProtoGeographyV1.AdditionalHeight (managed Mono, editor): {sw.Elapsed.TotalMilliseconds * 1e6 / NP:0.0} ns/sample over {NP:N0} (checksum {acc:0})");
        }

        static void BenchRaw(StringBuilder sb, string path, string label)
        {
            if (!File.Exists(path)) { sb.AppendLine("missing " + path); return; }
            long gc0 = GC.GetTotalMemory(true);
            var sw = Stopwatch.StartNew();
            var bytes = File.ReadAllBytes(path);
            int n = (int)Math.Sqrt(bytes.Length / 2);
            var h = new float[n * n];
            for (int i = 0; i < n * n; i++) h[i] = (bytes[2 * i] | (bytes[2 * i + 1] << 8)) / 65535f;
            bytes = null;
            sb.AppendLine($"== {label} raw {n}x{n} 16-bit: load+convert {sw.Elapsed.TotalMilliseconds:0} ms, float array {(long)n * n * 4 / 1048576f:0.0} MB (16-bit storage would be {(long)n * n * 2 / 1048576f:0.0} MB)");

            // Seam test (tileability): wrap-edge step vs interior neighbour step.
            double interiorX = 0, wrapX = 0, interiorY = 0, wrapY = 0;
            for (int y = 0; y < n; y++) { wrapX += Math.Abs(h[y * n + n - 1] - h[y * n]); interiorX += Math.Abs(h[y * n + n / 2] - h[y * n + n / 2 + 1]); }
            for (int x = 0; x < n; x++) { wrapY += Math.Abs(h[(n - 1) * n + x] - h[x]); interiorY += Math.Abs(h[(n / 2) * n + x] - h[(n / 2 + 1) * n + x]); }
            sb.AppendLine($"   seam: wrap-edge mean step X={wrapX / n * 65535:0.0} Y={wrapY / n * 65535:0.0} vs interior X={interiorX / n * 65535:0.0} Y={interiorY / n * 65535:0.0} (raw units; similar = tileable)");
            float mn = float.MaxValue, mx = float.MinValue; double mean = 0;
            for (int i = 0; i < h.Length; i++) { mn = Math.Min(mn, h[i]); mx = Math.Max(mx, h[i]); mean += h[i]; }
            sb.AppendLine($"   range {mn:0.0000}..{mx:0.0000} (of 0..1) mean {mean / h.Length:0.0000}");

            // Detail spectrum: RMS of (h - blur_R) for several radii; and build the R=32 high-pass patch.
            float[] detail = null;
            foreach (int r in new[] { 2, 8, 32, 128 })
            {
                sw.Restart();
                var blur = Blur(h, n, r);
                double ss = 0; for (int i = 0; i < h.Length; i++) { double v = h[i] - blur[i]; ss += v * v; }
                sb.AppendLine($"   high-pass R={r,3} texels: RMS={Math.Sqrt(ss / h.Length):0.00000} (of full range) build {sw.Elapsed.TotalMilliseconds:0} ms");
                if (r == 32) { detail = new float[h.Length]; for (int i = 0; i < h.Length; i++) detail[i] = h[i] - blur[i]; }
            }
            long gc1 = GC.GetTotalMemory(false);
            sb.AppendLine($"   managed heap growth during {label} build: {(gc1 - gc0) / 1048576f:0.0} MB");

            // Sampling cost (wrap addressing), deterministic random positions.
            const int N = 4000000;
            var rng = new System.Random(1234);
            var us = new float[N]; var vs = new float[N];
            for (int i = 0; i < N; i++) { us[i] = (float)rng.NextDouble() * n; vs[i] = (float)rng.NextDouble() * n; }
            sw.Restart(); double acc = 0;
            for (int i = 0; i < N; i++) acc += Bilinear(detail, n, us[i], vs[i]);
            double biNs = sw.Elapsed.TotalMilliseconds * 1e6 / N;
            sw.Restart(); double acc2 = 0;
            for (int i = 0; i < N; i++) acc2 += Bicubic(detail, n, us[i], vs[i]);
            double bcNs = sw.Elapsed.TotalMilliseconds * 1e6 / N;
            sb.AppendLine($"   sampling {N:N0}: bilinear {biNs:0.0} ns/sample, Catmull-Rom bicubic {bcNs:0.0} ns/sample (managed Mono editor; checksum {acc:0.0}/{acc2:0.0})");
            // 16-bit quantised 2048 crop of the detail (what a shipped patch would hold).
            int c = 2048; var patch = new ushort[c * c];
            float dmn = float.MaxValue, dmx = float.MinValue;
            for (int y = 0; y < c; y++) for (int x = 0; x < c; x++) { float v = detail[y * n + x]; dmn = Math.Min(dmn, v); dmx = Math.Max(dmx, v); }
            for (int y = 0; y < c; y++) for (int x = 0; x < c; x++) patch[y * c + x] = (ushort)Mathf.RoundToInt(Mathf.InverseLerp(dmn, dmx, detail[y * n + x]) * 65535f);
            sb.AppendLine($"   2048^2 16-bit detail patch: {(long)c * c * 2 / 1048576f:0.0} MB, detail range {dmn:0.0000}..{dmx:0.0000} of full range");
        }

        static float[] Blur(float[] src, int n, int r)
        {
            var a = (float[])src.Clone(); var tmp = new float[a.Length];
            for (int pass = 0; pass < 3; pass++) { BoxX(a, tmp, n, r); BoxY(tmp, a, n, r); }
            return a;
        }
        static void BoxX(float[] s, float[] d, int n, int r)
        {
            float inv = 1f / (2 * r + 1);
            for (int y = 0; y < n; y++)
            {
                int row = y * n; double sum = 0;
                for (int k = -r; k <= r; k++) sum += s[row + ((k % n) + n) % n];
                for (int x = 0; x < n; x++)
                {
                    d[row + x] = (float)(sum * inv);
                    sum += s[row + (x + r + 1) % n] - s[row + ((x - r) % n + n) % n];
                }
            }
        }
        static void BoxY(float[] s, float[] d, int n, int r)
        {
            float inv = 1f / (2 * r + 1);
            for (int x = 0; x < n; x++)
            {
                double sum = 0;
                for (int k = -r; k <= r; k++) sum += s[(((k % n) + n) % n) * n + x];
                for (int y = 0; y < n; y++)
                {
                    d[y * n + x] = (float)(sum * inv);
                    sum += s[((y + r + 1) % n) * n + x] - s[(((y - r) % n + n) % n) * n + x];
                }
            }
        }
        static float Bilinear(float[] h, int n, float u, float v)
        {
            int x0 = (int)u, y0 = (int)v; float fx = u - x0, fy = v - y0;
            int x1 = (x0 + 1) % n, y1 = (y0 + 1) % n; x0 %= n; y0 %= n;
            float a = h[y0 * n + x0] + (h[y0 * n + x1] - h[y0 * n + x0]) * fx;
            float b = h[y1 * n + x0] + (h[y1 * n + x1] - h[y1 * n + x0]) * fx;
            return a + (b - a) * fy;
        }
        static float Cr(float p0, float p1, float p2, float p3, float t) => p1 + 0.5f * t * (p2 - p0 + t * (2f * p0 - 5f * p1 + 4f * p2 - p3 + t * (3f * (p1 - p2) + p3 - p0)));
        static float Bicubic(float[] h, int n, float u, float v)
        {
            int x = (int)u, y = (int)v; float fx = u - x, fy = v - y;
            Span<float> col = stackalloc float[4];
            for (int j = -1; j <= 2; j++)
            {
                int row = ((y + j) % n + n) % n * n;
                col[j + 1] = Cr(h[row + ((x - 1) % n + n) % n], h[row + x % n], h[row + (x + 1) % n], h[row + (x + 2) % n], fx);
            }
            return Cr(col[0], col[1], col[2], col[3], fy);
        }
    }
}
