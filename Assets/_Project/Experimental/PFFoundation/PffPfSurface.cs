// PFF C43 (2026-12-15, worktree only): reuse Planet Forge's own surface material inputs on the voxel ground (no captured colour).
// Read-only use of the plugin: the landscape's bake material (SgtLandscape.blitMaterial, protected) already holds everything SGT's per-chunk colour bake reads
// (planet albedo map, colour / texture feature arrays, noise, atlases, tiling). They are copied to globals named _PfCw* for VX_PfSurface.hlsl, which ports the colour
// part of the bake. Per site slot the planet coordinates are linearised around the patch centre in doubles (texture / mask coordinates need more than float
// precision at planet scale) and published as _PfS0.._PfS7. Nothing in the plugin, the geometry, collision or the cached sites is touched.
using System.Reflection;
using Unity.Mathematics;
using SpaceGraphicsToolkit.Landscape;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public static class PffPfSurface
    {
        public static int Version; public static string Status = "off";
        const int Cap = 128; const float Half = 20f;
        static int _frame = -1000; static bool _ok; static string _lastLogged = "";
        static readonly Vector4[] S0 = new Vector4[4], S1 = new Vector4[4], S2 = new Vector4[4], S3 = new Vector4[4], S4 = new Vector4[4], S5 = new Vector4[4], S6 = new Vector4[4], S7 = new Vector4[4];
        static bool _dirty = true; static float _tiling = 1f;
        // C50: PF topology (port of CW_ContributeTopologyFeatures, global detail features) so the undug top is shaded with the landscape's own topology, as the
        // native surface is. Per detail feature: k = dot(GlobalTiling, featureLayer) * tile. Per slot: tiled detail coords frac'd in doubles at the patch centre
        // (planet-scale tile counts exceed float precision), their d/dx d/dz, and PF's tangent frame (cross(Y, radial), radial) in patch axes.
        const int DCap = 16;
        static readonly double[] _dk = new double[DCap]; static int _dn; static string _dkKey = "";
        static readonly Vector4[] D0 = new Vector4[4 * DCap], DK = new Vector4[DCap], DX = new Vector4[4], DZ = new Vector4[4], DIR = new Vector4[4], TE = new Vector4[4], TB = new Vector4[4], TN = new Vector4[4];
        static readonly string[] TexArr = { "_CwAlbedoAtlas", "_CwNormalAtlas", "_CwGradientAtlas", "_CwDetailAtlas", "_CwMaskTopologyAtlas" };
        static readonly string[] Letters = { "A", "B", "C", "D", "E" };

        static string Pf(string n) => "_Pf" + n.Substring(1);

        static FieldInfo Fld(object o, string name)
        {
            for (var ty = o.GetType(); ty != null; ty = ty.BaseType) { var f = ty.GetField(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly); if (f != null) return f; }
            return null;
        }
        static T Get<T>(object o, string name) where T : class { var f = Fld(o, name); return f != null ? f.GetValue(f.IsStatic ? null : o) as T : null; }
        static object Member(object o, string name)
        {
            var ty = o.GetType(); var f = ty.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public); if (f != null) return f.GetValue(o);
            var p = ty.GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public); return p != null ? p.GetValue(o) : null;
        }
        static Vector4 ToV4(object o)
        {
            if (o is float3 f3) return new Vector4(f3.x, f3.y, f3.z, 0f); if (o is double3 d3) return new Vector4((float)d3.x, (float)d3.y, (float)d3.z, 0f);
            if (o is Vector3 v3) return new Vector4(v3.x, v3.y, v3.z, 0f); if (o is Vector4 v4) return v4;
            if (o is float2 f2) return new Vector4(f2.x, f2.y, 0f, 0f); if (o is double2 d2) return new Vector4((float)d2.x, (float)d2.y, 0f, 0f);
            return Vector4.zero;
        }
        static Texture2DArray _dummy;
        static Texture2DArray Dummy() { if (_dummy == null) { _dummy = new Texture2DArray(1, 1, 1, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave }; _dummy.SetPixels32(new Color32[] { new Color32(0, 0, 0, 0) }, 0); _dummy.Apply(false, false); } return _dummy; }
        static Texture Atlas(string name)
        {
            var ty = typeof(SgtLandscape).Assembly.GetType("SpaceGraphicsToolkit.Landscape.SgtLandscapeTextures"); if (ty == null) return null;
            var f = ty.GetField(char.ToLowerInvariant(name[3]) + name.Substring(4), BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            return f != null ? f.GetValue(null) as Texture : null;
        }

        // Domain reload is off on entering Play Mode (EnterPlayModeOptions), so these statics survive from the previous Play session while Time.frameCount
        // restarts at 0. The 120-frame gate in Update then returned true with the previous session's globals: its CW atlases (RenderTextures rebuilt with
        // DestroyImmediate) and the old landscape's noise texture, all destroyed. The undug voxel top (shown over the whole cut disc once a spot commits)
        // then drew flat grey until frame (last refresh of the previous session + 120). Reset per Play session, as PffCore.ResetArgs and the original project do.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetSession() { _ok = false; _frame = -1000; _lastLogged = ""; _dkKey = ""; _dirty = true; Status = "off"; for (int i = 0; i < 4; i++) S6[i] = Vector4.zero; }

        /// <summary>Copies the landscape's material inputs to globals (every 120 frames). False while they are not available.</summary>
        public static bool Update(SgtSphereLandscape l)
        {
            if (l == null) { Status = "no landscape"; return false; }
            if (_ok && Time.frameCount - _frame < 120) return true;
            _frame = Time.frameCount;
            string miss = "", dummies = "";
            var noise = Get<Texture>(l, "noiseTex"); if (noise == null) miss += "noiseTex "; else Shader.SetGlobalTexture("_PfCwNoiseTex", noise);
            Shader.SetGlobalTexture("_PfCwAlbedo", l.AlbedoTex != null ? (Texture)l.AlbedoTex : Texture2D.whiteTexture);
            Texture topo = null; Vector4 topoData = Vector4.zero;
            try { var f = Fld(l, "topologyData"); if (f != null) { var o = f.GetValue(l); topo = Member(o, "Texture") as Texture; topoData = ToV4(Member(o, "Data")); } } catch (System.Exception) { }
            Shader.SetGlobalTexture("_PfCwTopology", topo != null ? topo : Texture2D.blackTexture); Shader.SetGlobalVector("_PfCwTopologyData", topoData);
            foreach (var n in TexArr) { var t = Atlas(n); if (t == null) { t = Dummy(); dummies += n + " "; } Shader.SetGlobalTexture(Pf(n), t); }
            foreach (var le in Letters)
            {
                var a = Get<Vector4[]>(l, "featureData" + le);
                if (a == null || a.Length == 0) { miss += "featureData" + le + " "; continue; }
                var c = new Vector4[Cap]; System.Array.Copy(a, c, Mathf.Min(a.Length, Cap)); Shader.SetGlobalVectorArray("_PfCwFeatureData" + le, c);
            }
            var fc = Fld(l, "featureRangeColor"); var ft = Fld(l, "featureRangeTexture");
            if (fc == null || ft == null) miss += "featureRange ";
            // C50 topology detail inputs (same landscape fields the bake reads)
            var hgt = Atlas("_CwHeightTopologyAtlas"); bool hgtOk = hgt != null; Shader.SetGlobalTexture("_PfCwHeightTopologyAtlas", hgtOk ? hgt : (Texture)Dummy());
            var hszF = typeof(SgtLandscape).Assembly.GetType("SpaceGraphicsToolkit.Landscape.SgtLandscapeTextures")?.GetField("heightTopologyAtlasSize", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Shader.SetGlobalVector("_PfCwHeightTopologyAtlasSize", hszF != null ? ToV4(hszF.GetValue(null)) : Vector4.zero);
            var fdF = Fld(l, "featureRangeDetail"); var rd = fdF != null ? ToV4(fdF.GetValue(l)) : Vector4.zero;
            var fl = Get<Vector4[]>(l, "featureLayer"); var fa = Get<Vector4[]>(l, "featureDataA"); var gtv = ToV4(l.GlobalTiling);
            int dI0 = (int)rd.x; _dn = (hgtOk && fl != null && fa != null) ? Mathf.Clamp((int)rd.y - dI0, 0, Mathf.Min(DCap, Mathf.Min(fl.Length, fa.Length) - dI0)) : 0;
            var key = new System.Text.StringBuilder();
            for (int f = 0; f < _dn; f++) { var ly = fl[dI0 + f]; _dk[f] = ((double)gtv.x * ly.x + (double)gtv.y * ly.y + (double)gtv.z * ly.z + (double)gtv.w * ly.w) * fa[dI0 + f].y; DK[f] = new Vector4((float)_dk[f], 0f, 0f, 0f); key.Append(_dk[f].ToString("R")).Append(','); }
            // C51: the landscape material's own ambient occlusion (SGT_Landscape: o.Occlusion = _SGT_Occlusion). Lunara's material has 0, Alythar's 1.
            var lm = l.Material; float occ = lm != null && lm.HasProperty("_SGT_Occlusion") ? lm.GetFloat("_SGT_Occlusion") : 1f; Shader.SetGlobalVector("_PfOcclusion", new Vector4(occ, 0f, 0f, 0f));
            Shader.SetGlobalVector("_PfCwFeatureRangeDetail", new Vector4(dI0, dI0 + _dn, 0f, 0f)); Shader.SetGlobalVectorArray("_PfDK", DK);
            bool dkChanged = key.ToString() != _dkKey; _dkKey = key.ToString();
            if (miss.Length > 0) { _ok = false; Status = "missing: " + miss; Log(); return false; }
            var rc = ToV4(fc.GetValue(l)); var rt = ToV4(ft.GetValue(l));
            Shader.SetGlobalVector("_PfCwFeatureRangeColor", rc); Shader.SetGlobalVector("_PfCwFeatureRangeTexture", rt);
            float tiling = l.GlobalTiling.y;
            if (!_ok || !Mathf.Approximately(tiling, _tiling) || dkChanged) { _tiling = tiling; Version++; }
            _ok = true;
            Status = "ok colour [" + rc.x + "," + rc.y + ") texture [" + rt.x + "," + rt.y + ") tiling.y " + tiling.ToString("0.#") + (rc.y > Cap || rt.y > Cap ? " CLAMPED to " + Cap : "") + " albedoMap=" + (l.AlbedoTex != null ? l.AlbedoTex.name : "none") + " topology=" + (topo != null) + " strata " + topoData.z.ToString("0.###") + " detail " + _dn + " occlusion " + occ.ToString("0.##") + (hgtOk ? "" : " heightAtlas=none") + (dummies.Length > 0 ? " unused atlases: " + dummies : "");
            Log();
            return true;
        }

        static void Log() { if (Status != _lastLogged) { _lastLogged = Status; Debug.Log("[PFF pf-surface] " + Status); } }

        static double CwAsin(double x) => x + (x * x * x / 6.0) + ((3.0 * x * x * x * x * x) / 40.0);

        // globalCoord (u, v, u, v/2) and the untiled detail coords (u1|u2, v/2, x/4, z/4) of SgtSphereLandscape.shader, for a unit direction
        static void Cs(double3 d, bool c1, out double4 g, out double4 t)
        {
            double u1 = math.atan2(d.z, d.x) / (2.0 * math.PI) + 0.5, vf = CwAsin(d.y) / math.PI + 0.5;
            g = new double4(u1, vf, u1, vf * 0.5);
            double u = c1 ? u1 : math.atan2(-d.z, -d.x) / (2.0 * math.PI);
            t = new double4(u, vf * 0.5, d.x * 0.25, d.z * 0.25);
        }

        static double4 Diff(double4 a, double4 b) { var d = a - b; if (d.x > 0.5) d.x -= 1.0; else if (d.x < -0.5) d.x += 1.0; if (d.z > 0.5) d.z -= 1.0; else if (d.z < -0.5) d.z += 1.0; return d; }
        static Vector4 V(double4 d) => new Vector4((float)d.x, (float)d.y, (float)d.z, (float)d.w);

        public static void PublishSlot(int i, PffVoxelSite v)
        {
            var land = PffNav.Land; if (land == null || v == null) return;
            double sc = land.transform.lossyScale.x;
            double3 d0 = v.DirAtPatch(Half, Half); bool c1 = d0.x > 0.0;
            double4 g0, t0, gxp, txp, gxm, txm, gzp, tzp, gzm, tzm;
            Cs(d0, c1, out g0, out t0); Cs(v.DirAtPatch(Half + 10f, Half), c1, out gxp, out txp); Cs(v.DirAtPatch(Half - 10f, Half), c1, out gxm, out txm);
            Cs(v.DirAtPatch(Half, Half + 10f), c1, out gzp, out tzp); Cs(v.DirAtPatch(Half, Half - 10f), c1, out gzm, out tzm);
            double ty = _tiling;
            S0[i] = V(g0); S1[i] = V(Diff(gxp, gxm) / 20.0); S2[i] = V(Diff(gzp, gzm) / 20.0);
            double4 tb = t0 * ty; tb = tb - math.floor(tb);
            S3[i] = V(tb); S4[i] = V(Diff(txp, txm) * ty / 20.0); S5[i] = V(Diff(tzp, tzm) * ty / 20.0);
            float pole = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((float)(math.abs(d0.y) - 0.7) * 30f));
            S6[i] = new Vector4(v.PatchHeight(d0, v.LandRadius), (float)sc, (float)math.atan2(-d0.x, -d0.z), 1f);
            S7[i] = new Vector4(1f - pole, pole, d0.y >= 0.0 ? 1f : -1f, 0f);
            // C50 topology detail: untiled detail coords t (u, v/2, x/4, z/4) per patch metre, the tiled base per feature frac'd in doubles, PF tangent frame in patch axes
            DX[i] = V(Diff(txp, txm) / 20.0); DZ[i] = V(Diff(tzp, tzm) / 20.0);
            for (int f = 0; f < DCap; f++) { if (f < _dn) { double4 q = t0 * _dk[f]; q -= math.floor(q); D0[i * DCap + f] = V(q); } else D0[i * DCap + f] = Vector4.zero; }
            double3 upP = d0, rr = v.DirAtPatch(Half + 10f, Half) - v.DirAtPatch(Half - 10f, Half);
            double3 rightP = math.normalize(rr - upP * math.dot(rr, upP)), fwdP = math.cross(rightP, upP);
            double3 tg = math.cross(new double3(0, 1, 0), upP); tg = math.lengthsq(tg) > 1e-20 ? math.normalize(tg) : new double3(1, 0, 0);
            double3 bt = math.cross(upP, tg);
            TE[i] = PA(-tg, rightP, upP, fwdP); TB[i] = PA(bt, rightP, upP, fwdP); TN[i] = PA(upP, rightP, upP, fwdP);
            DIR[i] = new Vector4((float)d0.x, (float)d0.y, (float)d0.z, 0f);
            _dirty = true;
            Debug.Log("[PFF pf-surface] slot " + i + " dir " + d0.x.ToString("0.0000") + "," + d0.y.ToString("0.0000") + "," + d0.z.ToString("0.0000") + " coords1=" + c1 + " seaLevelPatchY " + S6[i].x.ToString("0.00") + " sc " + sc.ToString("0.###") + " pole " + pole.ToString("0.00"));
        }

        static Vector4 PA(double3 a, double3 r, double3 u, double3 f) => new Vector4((float)math.dot(a, r), (float)math.dot(a, u), (float)math.dot(a, f), 0f);

        public static void ClearSlot(int i) { S6[i] = Vector4.zero; _dirty = true; }

        public static void Push()
        {
            Shader.SetGlobalVector("_PfOn", new Vector4(_ok ? 1f : 0f, 0f, 0f, 0f));
            if (!_dirty) return; _dirty = false;
            Shader.SetGlobalVectorArray("_PfS0", S0); Shader.SetGlobalVectorArray("_PfS1", S1); Shader.SetGlobalVectorArray("_PfS2", S2); Shader.SetGlobalVectorArray("_PfS3", S3);
            Shader.SetGlobalVectorArray("_PfS4", S4); Shader.SetGlobalVectorArray("_PfS5", S5); Shader.SetGlobalVectorArray("_PfS6", S6); Shader.SetGlobalVectorArray("_PfS7", S7);
            Shader.SetGlobalVectorArray("_PfD0", D0); Shader.SetGlobalVectorArray("_PfDX", DX); Shader.SetGlobalVectorArray("_PfDZ", DZ); Shader.SetGlobalVectorArray("_PfDir", DIR);
            Shader.SetGlobalVectorArray("_PfTE", TE); Shader.SetGlobalVectorArray("_PfTB", TB); Shader.SetGlobalVectorArray("_PfTN", TN);
        }
    }
}


