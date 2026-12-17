// PFFoundation (Phase 2, worktree only, 2026-12-15). Native Planet Forge test scenes: shared helpers.
// Everything in Assets/_Project/Experimental/PFFoundation is experimental. Delete the folder to revert.
using System;
using System.Collections.Generic;
using System.Globalization;
using SpaceGraphicsToolkit.Landscape;
using Unity.Mathematics;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    /// <summary>Command line: -pff-run TAG -pff-route full|none -pff-quit -pff-set k=v,k=v -pff-holelab -pff-out DIR -pff-scene NAME</summary>
    public static class PffArgs
    {
        static Dictionary<string, string> _a;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void ResetArgs() { _a = null; } // C28: re-read per Play session (domain reload may be off)
        static void Parse()
        {
            if (_a != null) return;
            _a = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var args = Environment.GetCommandLineArgs();
            // C28: editor Play Mode test runs (PffPlayTrigger) pass their -pff- args through Temp/pff3_play_args.txt
            if (Application.isEditor && System.IO.File.Exists("Temp/pff3_play_args.txt"))
            { var l = new List<string>(args); l.AddRange(System.IO.File.ReadAllText("Temp/pff3_play_args.txt").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)); args = l.ToArray(); }
            for (int i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("-pff-")) continue;
                string v = (i + 1 < args.Length && !args[i + 1].StartsWith("-")) ? args[i + 1] : "1";
                _a[args[i].Substring(5)] = v;
            }
            string set; if (_a.TryGetValue("set", out set))
                foreach (var kv in set.Split(','))
                { var p = kv.Split('='); if (p.Length == 2) _a["set." + p[0].Trim()] = p[1].Trim(); }
        }
        public static bool Has(string k) { Parse(); return _a.ContainsKey(k); }
        public static string Get(string k, string d = null) { Parse(); string v; return _a.TryGetValue(k, out v) ? v : d; }
        public static void Override(string k, string v) { Parse(); _a[k] = v; } // P4A-09b: runtime override for this Play session only (PfPlanetBrowser isolated cache)
        public static float F(string k, float d) { var s = Get(k); float f; return s != null && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? f : d; }
        public static string All() { Parse(); var sb = new System.Text.StringBuilder(); foreach (var kv in _a) sb.Append(kv.Key).Append('=').Append(kv.Value).Append(' '); return sb.ToString(); }
    }

    /// <summary>Planet-relative navigation. Positions are kept as planet-local double3 and the camera is moved by small
    /// frame deltas, so precision stays good on a 5,000 km planet and CW floating-origin snaps are harmless.</summary>
    public static class PffNav
    {
        public static SgtSphereLandscape Land;
        public static Transform Cam;
        public static double3 CamLocal;           // planet-local camera position (landscape local units)
        public static string Phase = "idle";
        public static double LastSurfaceR;
        public static bool Driving;

        public static bool Ready() { if (Land == null) Land = UnityEngine.Object.FindAnyObjectByType<SgtSphereLandscape>(); return Land != null && Land.IsActivated && Cam != null; }
        public static double Scale => Land.transform.lossyScale.x;
        public static double SurfaceR(double3 dir) { var p = Land.GetLocalPoint(math.normalize(dir) * Land.Radius); return math.length(p); }
        public static double3 ReadLocal(SgtSphereLandscape l, Vector3 w) { var v = l.transform.InverseTransformPoint(w); return new double3(v.x, v.y, v.z); }
        public static double ReliefMinM, ReliefMaxM;
        public static double3 ReadCamLocal() { var v = Land.transform.InverseTransformPoint(Cam.position); return new double3(v.x, v.y, v.z); }
        public static void Place(double3 local) { CamLocal = local; Cam.position = Land.transform.TransformPoint((float3)local); }
        /// <summary>Move the camera to a new planet-local position using a small world-space delta.</summary>
        public static void MoveTo(double3 local)
        {
            double3 d = local - CamLocal; CamLocal = local;
            Cam.position += Land.transform.TransformVector((float3)d);
        }
        public static void Look(double3 forwardLocal, double3 upLocal)
        {
            var f = Land.transform.TransformDirection((float3)math.normalizesafe(forwardLocal));
            var u = Land.transform.TransformDirection((float3)math.normalizesafe(upLocal));
            if (f.sqrMagnitude > 0.5f) Cam.rotation = Quaternion.LookRotation(f, u);
        }
        public static double AltitudeSea() => (math.length(ReadCamLocal()) - Land.Radius) * Scale;
        /// <summary>Deterministic land site: direction among a fixed Fibonacci set whose surface is in the given height percentile.</summary>
        public static double3 PickSite(float percentile, int salt)
        {
            int n = 96; var list = new List<KeyValuePair<double, double3>>(n);
            for (int i = 0; i < n; i++)
            {
                double y = 1 - (i + 0.5) / n * 2, r = math.sqrt(1 - y * y), th = i * 2.399963229728653 + salt * 0.7;
                var d = new double3(math.cos(th) * r, y * 0.8, math.sin(th) * r); d = math.normalize(d);
                list.Add(new KeyValuePair<double, double3>(SurfaceR(d), d));
            }
            list.Sort((a, b) => a.Key.CompareTo(b.Key));
            ReliefMinM = (list[0].Key - Land.Radius) * Scale; ReliefMaxM = (list[n - 1].Key - Land.Radius) * Scale;
            return list[Mathf.Clamp((int)(percentile * (n - 1)), 0, n - 1)].Value;
        }
        public static double3 Tangent(double3 dir, double3 hint) { var t = math.cross(math.cross(dir, hint), dir); if (math.lengthsq(t) < 1e-12) t = math.cross(dir, new double3(1, 0, 0)); return math.normalize(t); }
        public static double3 Rotate(double3 dir, double3 tangent, double angleRad) => math.normalize(dir * math.cos(angleRad) + tangent * math.sin(angleRad));
    }
}

