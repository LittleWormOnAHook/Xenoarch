// PFFoundation Phase 3 (2026-12-15, worktree only): adds the Phase 3 test components to the existing "PFF Rig" at runtime, so
// the Phase 2 benchmark scenes stay byte-identical. Flags: -pff-stall (stall profiler), -pff-bridge / -pff-fastarrival
// (collision readiness). Scenes named PFF3_* always get the Phase 3 set.
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public static class PffPhase3Hook
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Init()
        {
            SceneManager.sceneLoaded -= OnLoaded; SceneManager.sceneLoaded += OnLoaded;
            OnLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
        }

        static T Ensure<T>(GameObject go) where T : Component { var c = go.GetComponent<T>(); return c != null ? c : go.AddComponent<T>(); }

        static void OnLoaded(Scene s, LoadSceneMode m)
        {
            var rig = GameObject.Find("PFF Rig"); if (rig == null) return;
            bool p3 = s.name.StartsWith("PFF3_"); bool p3s = p3 && !PffArgs.Has("nosites"); // C22: -pff-nogrounded/-pff-noaudio/-pff-nosites isolate Phase 3 per-frame cost
            if (PffArgs.Has("stall")) Ensure<PffStallProbe>(rig);
            if (PffArgs.Has("nativeprobe")) Ensure<PffNativeProbe>(rig); // C22: native PF collision/gravity probe, no controller
            if (PffArgs.Has("bridge") || PffArgs.Has("fastarrival")) Ensure<PffCollisionBridge>(rig); // C21: no longer on by default in PFF3 scenes (demo scaffolding; no rolling collider - Anthony t84u)
            if (PffArgs.Has("fastarrival")) Ensure<PffFastArrival>(rig);
            if ((p3 && !PffArgs.Has("nogrounded")) || PffArgs.Has("grounded") || PffArgs.Has("flythrough")) Ensure<PffGroundedFlight>(rig);
            if (PffArgs.Has("flythrough")) Ensure<PffFlyThrough>(rig);
            if (PffArgs.Has("quit")) Ensure<PffFailSafe>(rig);
            if ((p3 && !PffArgs.Has("noaudio")) || PffArgs.Has("audioprewarm") || PffArgs.Has("audio") || PffArgs.Has("approaches")) Ensure<PffAudioPrewarm>(rig);
            bool test = PffArgs.Has("sitetest") || PffArgs.Has("digtest");
            if ((p3s || test || PffArgs.Has("sites")) && !PffArgs.Has("noclip")) Ensure<PffDigClip>(rig); // before the manager: it picks the pit material
            if (p3s || test || PffArgs.Has("sites")) Ensure<PffSiteManager>(rig);
            if (test) Ensure<PffSiteTest>(rig);
            if (p3s || PffArgs.Has("walk") || PffArgs.Has("walktest")) { if (!p3s) Ensure<PffDigClip>(rig); Ensure<PffSiteManager>(rig); Ensure<PffWalker>(rig); }
        }
    }
}








