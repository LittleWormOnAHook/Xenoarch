// PFFoundation Phase 3 (2026-12-15, worktree only): fix + validation for the first-descent weather-audio stall (section 1).
// Profiled cause: SgtCloudSound assigns its rain/thunderstorm AudioClip to an AudioSource only when the camera first meets weather
// inside the cloud layer; the CW clips import as DecompressOnLoad, preload off, loadInBackground off, so FMOD decodes them
// synchronously on the main thread (Audio/SoundManager.LoadFMODSound 959-1000 ms inside LateBehaviourUpdate at 6.6-7.1 km, Bryndor).
// Modes (-pff-audio <mode>; default "copy" in PFF3_* scenes, "prewarm" with -pff-audioprewarm):
//   none     stock behaviour (control)
//   prewarm  AudioClip.LoadAudioData on the CW clips at scene start (moves the decode to load time; still synchronous)
//   copy     assign project-owned copies (Resources/PffAudio, SOURCES.md): Thunderstorm = Streaming + background,
//            Rain = CompressedInMemory + preload + background. Assigned through SgtCloudSound's public setters.
//   copycim  both copies CompressedInMemory + background (comparison)
// CW assets and their import settings are never touched. Monitor: weather AudioSources (clip, isPlaying, volume, loadState),
// silent gaps (volume>0 but not playing), audio/system memory. -pff-approaches N: N automated descents 25 km -> 300 m -> 25 km
// at 500 m/s over the start point with frame-time stats per pass. Results: runs\pff_audio_<tag>_<stamp>.txt
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using SpaceGraphicsToolkit.Cloud;
using SpaceGraphicsToolkit.Ocean;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PffAudioPrewarm : MonoBehaviour
    {
        public static string Report = "not run";
        static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
        string _mode, _setup = ""; float _sceneT; SgtCloudSound[] _cs;
        ProfilerRecorder _audioMem, _sysMem, _gcMem;
        // monitor
        int _samples, _gapSamples, _playSamples; float _firstPlayT = -1; double _firstPlayAlt = double.NaN; string _firstPlayClip = "";
        float _maxVol; long _audioMemMax, _sysMemMax; string _lastState = "";

        IEnumerator Start()
        {
            _sceneT = Time.realtimeSinceStartup;
            bool p3 = gameObject.scene.name.StartsWith("PFF3_");
            _mode = PffArgs.Get("audio", PffArgs.Has("audioprewarm") ? "prewarm" : p3 ? "copy" : "none");
            _audioMem = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "Audio Used Memory");
            _sysMem = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "System Used Memory");
            _gcMem = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Used Memory");
            _cs = FindObjectsByType<SgtCloudSound>(FindObjectsInactive.Include);
            var sw = Stopwatch.StartNew(); var sb = new StringBuilder();
            if (_mode == "prewarm")
            {
                foreach (var s in _cs) { Load(s.RainClip, sb); Load(s.ThunderstormClip, sb); }
                foreach (var o in FindObjectsByType<SgtOceanSound>(FindObjectsInactive.Include))
                    foreach (var p in o.GetType().GetProperties()) if (p.PropertyType == typeof(AudioClip) && p.CanRead) Load(p.GetValue(o) as AudioClip, sb);
            }
            else if (_mode == "copy" || _mode == "copycim")
            {
                var thunder = Resources.Load<AudioClip>(_mode == "copy" ? "PffAudio/PFF_Thunderstorm_Stream" : "PffAudio/PFF_Thunderstorm_CIM");
                var rain = Resources.Load<AudioClip>("PffAudio/PFF_Rain_CIM");
                foreach (var s in _cs) { if (thunder != null && s.ThunderstormClip != null) s.ThunderstormClip = thunder; if (rain != null && s.RainClip != null) s.RainClip = rain; }
                Describe(thunder, sb); Describe(rain, sb);
                if (rain != null && rain.loadState == AudioDataLoadState.Unloaded) rain.LoadAudioData(); // background (loadInBackground=1)
                if (_mode == "copycim" && thunder != null && thunder.loadState == AudioDataLoadState.Unloaded) thunder.LoadAudioData();
            }
            double ms = sw.Elapsed.TotalMilliseconds;
            float t = 0; bool pending = true;
            while (pending && t < 30f) { pending = false; yield return null; t += Time.unscaledDeltaTime; foreach (var s in _cs) { if (s.RainClip != null && s.RainClip.loadState == AudioDataLoadState.Loading) pending = true; if (s.ThunderstormClip != null && s.ThunderstormClip.loadState == AudioDataLoadState.Loading) pending = true; } }
            _setup = "mode=" + _mode + " cloud_sounds=" + _cs.Length + " setup_main_ms=" + ms.ToString("0.0", Ci) + " bg_wait_s=" + t.ToString("0.00", Ci) + " scene_start_t=" + _sceneT.ToString("0.00", Ci) + " | " + sb;
            UnityEngine.Debug.Log("[PFF audio] " + _setup);
            StartCoroutine(Monitor());
            int n = (int)PffArgs.F("approaches", 0); if (n > 0) StartCoroutine(Approaches(n));
        }

        void OnDestroy() { _audioMem.Dispose(); _sysMem.Dispose(); _gcMem.Dispose(); }

        static void Describe(AudioClip c, StringBuilder sb) { if (c == null) { sb.Append("copy MISSING "); return; } sb.Append(c.name).Append(" (").Append(c.loadType).Append(", bg=").Append(c.loadInBackground).Append(", preload=").Append(c.preloadAudioData).Append(", ").Append(c.length.ToString("0.0", Ci)).Append(" s, ").Append(c.loadState).Append(") "); }
        static void Load(AudioClip c, StringBuilder sb)
        {
            if (c == null) return;
            if (c.loadState == AudioDataLoadState.Loaded) { sb.Append(c.name).Append(" already loaded "); return; }
            var sw = Stopwatch.StartNew(); c.LoadAudioData();
            sb.Append(c.name).Append(" (").Append(c.loadType).Append(", bg=").Append(c.loadInBackground).Append(", ").Append(c.length.ToString("0.0", Ci)).Append(" s, LoadAudioData ").Append(sw.Elapsed.TotalMilliseconds.ToString("0.0", Ci)).Append(" ms) ");
        }

        IEnumerator Monitor()
        {
            var wait = new WaitForSecondsRealtime(0.25f);
            while (true)
            {
                _samples++; var st = new StringBuilder();
                foreach (var s in _cs)
                {
                    if (s == null) continue;
                    foreach (var a in s.GetComponents<AudioSource>())
                    {
                        if (a.clip == null) continue;
                        bool want = a.volume > 0.001f;
                        if (want && a.isPlaying) { _playSamples++; if (_firstPlayT < 0) { _firstPlayT = Time.realtimeSinceStartup; _firstPlayClip = a.clip.name; _firstPlayAlt = PffNav.Land != null && PffNav.Cam != null ? PffNav.AltitudeSea() : double.NaN; } }
                        if (want && !a.isPlaying) _gapSamples++;
                        if (a.volume > _maxVol) _maxVol = a.volume;
                        st.Append(a.clip.name).Append(':').Append(a.isPlaying ? "play" : "stop").Append(" v=").Append(a.volume.ToString("0.00", Ci)).Append(' ').Append(a.clip.loadState).Append("; ");
                    }
                }
                _lastState = st.ToString();
                if (_audioMem.Valid && _audioMem.CurrentValue > _audioMemMax) _audioMemMax = _audioMem.CurrentValue;
                if (_sysMem.Valid && _sysMem.CurrentValue > _sysMemMax) _sysMemMax = _sysMem.CurrentValue;
                Report = "audio " + _setup + " || monitor samples=" + _samples + " playing_samples=" + _playSamples + " silent_gap_samples=" + _gapSamples
                    + " first_play_t=" + _firstPlayT.ToString("0.00", Ci) + " first_play_alt_m=" + _firstPlayAlt.ToString("0", Ci) + " first_clip=" + _firstPlayClip + " max_vol=" + _maxVol.ToString("0.00", Ci)
                    + " audio_mem_max_MB=" + (_audioMem.Valid ? (_audioMemMax / 1048576.0).ToString("0.0", Ci) : "n/a") + " sys_mem_max_MB=" + (_sysMem.Valid ? (_sysMemMax / 1048576.0).ToString("0", Ci) : "n/a")
                    + " gc_mem_MB=" + (_gcMem.Valid ? (_gcMem.CurrentValue / 1048576.0).ToString("0", Ci) : "n/a") + " | last: " + _lastState;
                yield return wait;
            }
        }

        IEnumerator Approaches(int n)
        {
            float w = 0; while (!PffNav.Ready() && w < 120f) { w += Time.unscaledDeltaTime; yield return null; }
            var log = new StringBuilder("PFF audio approaches | scene " + gameObject.scene.name + " | " + PffArgs.All() + "\n");
            float readyT = Time.realtimeSinceStartup;
            log.Append("startup: scene_start_t=").Append(_sceneT.ToString("0.00", Ci)).Append(" nav_ready_t=").Append(readyT.ToString("0.00", Ci)).Append('\n');
            yield return new WaitForSecondsRealtime(3f);
            PffNav.Driving = true;
            var dir = math.normalize(PffNav.ReadCamLocal()); double sc = PffNav.Scale; double r = PffNav.SurfaceR(dir);
            var tr = PffNav.Land.transform;
            log.Append("pass | dir | frames | worst_ms | worst_alt_m | frames>50ms | frames>33ms | avg_ms | audio_state_after\n");
            for (int i = 0; i < n; i++)
            {
                for (int leg = 0; leg < 2; leg++)
                {
                    double from = leg == 0 ? 25000 : 300, to = leg == 0 ? 300 : 25000; double alt = from;
                    int frames = 0, f50 = 0, f33 = 0; float worst = 0, sum = 0; double worstAlt = 0;
                    PffNav.Place(dir * (r + alt / sc)); yield return null;
                    while (leg == 0 ? alt > to : alt < to)
                    {
                        float dt = Time.unscaledDeltaTime; float ms = dt * 1000f; frames++; sum += ms; if (ms > 50) f50++; if (ms > 33.4f) f33++; if (ms > worst) { worst = ms; worstAlt = alt; }
                        alt += (leg == 0 ? -1 : 1) * 500.0 * math.min(dt, 0.1f);
                        PffNav.Place(dir * (r + alt / sc));
                        PffNav.Look(-dir + PffNav.Tangent(dir, new double3(0, 1, 0)) * 0.3, PffNav.Tangent(dir, new double3(0, 1, 0)));
                        yield return null;
                    }
                    if (leg == 0) yield return new WaitForSecondsRealtime(3f);
                    log.Append(i + 1).Append(leg == 0 ? " down" : " up").Append(" | ").Append(frames).Append(" | ").Append(worst.ToString("0.0", Ci)).Append(" | ").Append(worstAlt.ToString("0", Ci))
                       .Append(" | ").Append(f50).Append(" | ").Append(f33).Append(" | ").Append((sum / math.max(1, frames)).ToString("0.00", Ci)).Append(" | ").Append(_lastState).Append('\n');
                }
                yield return new WaitForSecondsRealtime(2f);
            }
            PffNav.Driving = false;
            log.Append("final ").Append(Report).Append('\n');
            string dirOut = PffArgs.Get("out", Application.persistentDataPath);
            try { Directory.CreateDirectory(dirOut); File.WriteAllText(Path.Combine(dirOut, "pff_audio_" + PffArgs.Get("run", "x") + "_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"), log.ToString()); } catch (System.Exception e) { UnityEngine.Debug.LogWarning("[PFF audio] write failed " + e.Message); }
            if (PffArgs.Has("quit")) Application.Quit();
        }
    }
}

