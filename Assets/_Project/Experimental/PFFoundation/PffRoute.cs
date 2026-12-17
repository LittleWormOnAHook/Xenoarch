// PFFoundation scripted route: one repeatable space -> orbit -> descent -> low flight -> surface -> climb -> re-approach -> departure
// flight, scaled to the planet radius. Used by the automated runs (-pff-route full) and by F2 in manual testing.
using System;
using System.Collections;
using SpaceGraphicsToolkit.Landscape;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PffRoute : MonoBehaviour
    {
        public static float RouteSpeed; public static bool Running, Finished;
        public static int ProbeSamples, ProbeMisses; public static double ProbeErrSum, ProbeErrMax;
        Coroutine _co; double3 _sDir; double _sR; float _sT = -1;

        void Start() { if (PffArgs.Get("route") == "full" && !PffArgs.Has("holelab")) _co = StartCoroutine(Auto()); }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f2Key.wasPressedThisFrame)
            {
                if (Running) { if (_co != null) StopCoroutine(_co); Running = false; PffNav.Driving = false; PffNav.Phase = "manual"; }
                else _co = StartCoroutine(Run());
            }
        }

        IEnumerator Auto()
        {
            yield return Run();
            Finished = true;
            if (PffArgs.Has("quit")) PffPerf.FinishAndQuit();
        }

        double Surface(double3 dir, bool force = false)
        {
            if (force || _sT < 0 || Time.unscaledTime - _sT > 0.1f || math.dot(dir, _sDir) < 0.9999999)
            { _sR = PffNav.SurfaceR(dir); _sDir = dir; _sT = Time.unscaledTime; }
            return _sR;
        }

        IEnumerator Fly(string phase, float T, Func<float, double3> dirAt, Func<float, double> aglAt, bool lookCenter)
        {
            PffNav.Phase = phase; PffPerf.MarkPhase(phase);
            double sc = PffNav.Scale; float t = 0f; double3 prev = PffNav.CamLocal;
            while (t < T)
            {
                t += Mathf.Min(Time.unscaledDeltaTime, 0.1f); float u = Mathf.Clamp01(t / T);
                double3 dir = math.normalize(dirAt(u)); double agl = aglAt(u);
                double surf = agl < 50000 ? Surface(dir) : PffNav.Land.Radius;
                double3 p = dir * (surf + agl / sc);
                PffNav.MoveTo(p);
                double3 mv = p - prev; prev = p;
                RouteSpeed = (float)(math.length(mv) * sc / Mathf.Max(Time.unscaledDeltaTime, 1e-4f));
                if (lookCenter) PffNav.Look(-dir, PffNav.Tangent(dir, new double3(0, 1, 0)));
                else
                {
                    double3 fwd = math.lengthsq(mv) > 1e-12 ? math.normalize(mv) : PffNav.Tangent(dir, new double3(0, 1, 0));
                    double3 flat = fwd - dir * math.dot(fwd, dir); if (math.lengthsq(flat) < 1e-9) flat = PffNav.Tangent(dir, new double3(0, 1, 0));
                    PffNav.Look(math.normalize(math.normalize(flat) * 0.85 + fwd * 0.15), dir);
                }
                if (phase == "surface") Probe(dir, agl);
                yield return null;
            }
        }

        void Probe(double3 dir, double agl)
        {
            var up = PffNav.Land.transform.TransformDirection((float3)dir);
            RaycastHit h; ProbeSamples++;
            if (Physics.Raycast(PffNav.Cam.position + up * 5f, -up, out h, 60f, ~0, QueryTriggerInteraction.Ignore))
            { double e = Math.Abs(h.distance - (5.0 + agl)); ProbeErrSum += e; if (e > ProbeErrMax) ProbeErrMax = e; }
            else ProbeMisses++;
        }

        static double Exp(double a, double b, float u) => a * Math.Pow(b / a, u);

        public IEnumerator Run()
        {
            Running = true;
            float w = 0; while (!PffNav.Ready() && w < 90f) { w += Time.unscaledDeltaTime; yield return null; }
            if (!PffNav.Ready()) { Debug.LogError("[PFF] route: landscape never activated"); Running = false; yield break; }
            PffNav.Driving = true;
            var L = PffNav.Land; double R = L.Radius, sc = PffNav.Scale, Rm = R * sc;
            double3 site = PffNav.PickSite(PffArgs.F("site", 0.72f), (int)PffArgs.F("salt", 1));
            double3 tan = PffNav.Tangent(site, new double3(0, 1, 0));
            Func<double, double3> along = a => PffNav.Rotate(site, tan, a);
            double lowSpeed = Math.Min(300.0, Rm * 0.002), walk = 6.0;
            double lowAng = lowSpeed * 30 / Rm, walkAng = walk * 15 / Rm;
            PffNav.Place(along(-0.6) * (R * 3));
            PffPerf.MarkApproach("start");
            yield return Fly("space", 8f, u => along(-0.6), u => Rm * 2, true);
            yield return Fly("orbit", 15f, u => along(-0.6 + 0.3 * u), u => Exp(Rm * 2, Rm * 0.5, u), true);
            yield return Fly("descent", 35f, u => along(-0.3 + 0.3 * u), u => Exp(Rm * 0.5, 2000, u), false);
            yield return Fly("lowflight", 30f, u => along(lowAng * u), u => 2000 + (150 - 2000) * Math.Min(1.0, u * 4), false);
            yield return Fly("surface", 15f, u => along(lowAng + walkAng * u), u => 150 + (2 - 150) * Math.Min(1.0, u * 6), false);
            yield return Fly("climb", 20f, u => along(lowAng + walkAng), u => Exp(2, Rm * 0.5, u), false);
            PffPerf.MarkApproach("reapproach");
            yield return Fly("reapproach", 25f, u => along(lowAng + walkAng - 0.05 * (1 - u)), u => Exp(Rm * 0.5, 300, u), false);
            yield return Fly("depart", 15f, u => along(lowAng + walkAng), u => Exp(300, Rm * 3, u), false);
            PffPerf.MarkApproach("end");
            PffNav.Driving = false; PffNav.Phase = "done"; Running = false;
        }
    }
}
