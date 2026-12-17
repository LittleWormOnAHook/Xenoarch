#if UNITY_EDITOR
using System.Collections;
using System.Reflection;
using System.Text;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Scenes;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// DEV / TESTING (t798, editor only): armed only by Temp/xenoarch_lighting_playtest.trigger (XenoarchLightingPlaytest),
    /// which sets SessionState <see cref="Key"/>. Starts a throw-away Test All session aboard the ship at Tony's Moon (no
    /// saves), drops the ship a few hundred metres above the surface, runs the real auto-landing, waits for the landed
    /// lighting report, logs the Scene view's render settings next to it, then stops Play through the stop trigger.
    /// </summary>
    public sealed class XenoarchDevLightingRun : MonoBehaviour
    {
        public const string Key = "Xenoarch.DevLighting";
        bool _prevRunInBackground;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (UnityEditor.SessionState.GetString(Key, "") != "1") return;
            UnityEditor.SessionState.SetString(Key, "");   // one shot
            var go = new GameObject("[XenoarchDevLightingRun]");
            DontDestroyOnLoad(go);
            var r = go.AddComponent<XenoarchDevLightingRun>();
            r._prevRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            r.StartCoroutine(r.Run());
        }

        void OnDestroy() { Application.runInBackground = _prevRunInBackground; }

        static void Say(string s) => Debug.Log("[DevLighting] " + s);

        void Stop(string why)
        {
            Say("STOP: " + why);
            try { System.IO.File.WriteAllText("Temp/xenoarch_stopplay.trigger", "lighting playtest done"); } catch { UnityEditor.EditorApplication.isPlaying = false; }
            enabled = false;
        }

        IEnumerator Run()
        {
            float t0 = Time.realtimeSinceStartup;
            bool Late(float s) => Time.realtimeSinceStartup - t0 > s;
            while ((XenoarchRuntime.Instance == null || XenoarchRuntime.Session == null || SceneLoader.Busy
                    || SceneManager.GetActiveScene().name != SceneNames.MainMenu) && !Late(90f)) yield return null;
            var rt = XenoarchRuntime.Instance;
            if (rt == null) { Stop("no XenoarchRuntime"); yield break; }
            string info = ""; bool started = false;
            for (int i = 0; i < 12 && !started; i++)
            {
                yield return new WaitForSecondsRealtime(1.5f);
                while (SceneLoader.Busy) yield return null;
                yield return new WaitForSecondsRealtime(0.5f);
                if (SceneLoader.Busy) continue;
                started = rt.DevStartAboard(TonysMoonIds.BodyId, out info);
            }
            Say("start aboard: " + started + " " + info);
            if (!started) { Stop("DevStartAboard failed"); yield break; }
            yield return new WaitForSecondsRealtime(1f);
            while (SceneLoader.Busy && !Late(180f)) yield return null;

            SpaceFlightDirector d = null;
            while (!Late(200f))
            {
                d = SpaceFlightDirector.Instance;
                if (d != null && d.Builder == null) d.OnFtlDropped();   // show the space view parked at the body
                if (d != null && d.Builder != null && d.Origin != null && d.Builder.Bodies.ContainsKey(TonysMoonIds.BodyId)) break;
                yield return new WaitForSecondsRealtime(0.5f);
            }
            if (d == null || d.Builder == null) { Stop("space view never built"); yield break; }
            var anchor = d.Builder.Bodies[TonysMoonIds.BodyId];
            var body = XenoarchRuntime.Session.Exploration.Galaxy.FindBody(TonysMoonIds.BodyId);

            // Into the close-up shell, then hold just above the auto-land ceiling until Planet Forge has a surface.
            var dir = (d.Origin.Focus - anchor.position).Normalized;
            d.Origin.ResetTo(anchor.position + dir * (TonysMoonApproach.CloseUpRadiusMeters + 2000.0));
            d.StoreShipPose();
            float tc = Time.realtimeSinceStartup;
            while (!TonysMoonApproach.IsClose && Time.realtimeSinceStartup - tc < 40f) yield return null;
            Say("close-up: " + TonysMoonApproach.IsClose);
            yield return new WaitForSecondsRealtime(8f);
            for (int i = 0; i < 6; i++)
            {
                float surf = TonysMoonLanding.SampledSurfaceRadius(dir.ToVector3());
                d.Origin.ResetTo(anchor.position + dir * (surf + 250.0));
                d.StoreShipPose();
                yield return new WaitForSecondsRealtime(1f);
            }
            bool began = false;
            for (int i = 0; i < 10 && !began; i++)
            {
                began = TonysMoonLanding.BeginDescent(body, anchor);
                if (!began) yield return new WaitForSecondsRealtime(1f);
            }
            Say("descent started: " + began);
            if (!began) { Stop("BeginDescent refused"); yield break; }
            float tl = Time.realtimeSinceStartup;
            while (!TonysMoonLanding.IsTouchedDown && Time.realtimeSinceStartup - tl < 60f) yield return null;
            Say("touched down: " + TonysMoonLanding.IsTouchedDown);
            // The landed frame writes its lighting report ~6 s after attaching; add our Scene view side next to it.
            yield return new WaitForSecondsRealtime(9f);
            LandedLightingReport.Log();
            LogSceneView();
            yield return new WaitForSecondsRealtime(1f);
            Stop("done");
        }

        static void LogSceneView()
        {
            var sb = new StringBuilder("[DevLighting] Scene view state:\n");
            var sv = UnityEditor.SceneView.lastActiveSceneView;
            if (sv == null && UnityEditor.SceneView.sceneViews.Count > 0) sv = UnityEditor.SceneView.sceneViews[0] as UnityEditor.SceneView;
            if (sv == null) { Debug.Log(sb.Append("  no Scene view open").ToString()); return; }
            sb.Append($"  sceneLighting {sv.sceneLighting} drawMode {sv.cameraMode.drawMode} in2D {sv.in2DMode} orthographic {sv.orthographic}\n");
            var st = sv.sceneViewState;
            if (st != null)
            {
                sb.Append("  state:");
                foreach (var f in st.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) sb.Append($" {f.Name}={f.GetValue(st)}");
                foreach (var p in st.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    if (p.CanRead && p.GetIndexParameters().Length == 0) { try { sb.Append($" {p.Name}={p.GetValue(st)}"); } catch { } }
                sb.Append('\n');
            }
            var c = sv.camera;
            if (c != null)
            {
                var ud = c.GetUniversalAdditionalCameraData();
                sb.Append($"  camera hdr {c.allowHDR} post {(ud != null && ud.renderPostProcessing)} aa {(ud != null ? ud.antialiasing.ToString() : "?")} volMask {(ud != null ? ud.volumeLayerMask.value : 0)} far {c.farClipPlane:0} mask {c.cullingMask}\n");
            }
            Debug.Log(sb.ToString());
        }
    }
}
#endif