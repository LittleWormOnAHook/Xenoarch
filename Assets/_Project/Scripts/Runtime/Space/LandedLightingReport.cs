using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>t794: one-shot Editor.log report of everything that can make the Game view lighter than the Scene view while
    /// landed on Tony's Moon: ambient, lights and shadow strength, the cameras' post flags and volume masks, every Volume, the
    /// resolved post stack for the Game camera and the URP shadow settings. Nothing here changes the scene.</summary>
    public static class LandedLightingReport
    {
        public static void Log()
        {
            var sb = new StringBuilder("[Xenoarch] Landed lighting report:\n");
            sb.Append($"  ambient mode {RenderSettings.ambientMode} flat {Fmt(RenderSettings.ambientLight)} sky {Fmt(RenderSettings.ambientSkyColor)} equator {Fmt(RenderSettings.ambientEquatorColor)} ground {Fmt(RenderSettings.ambientGroundColor)} intensity {RenderSettings.ambientIntensity:0.##} probeL0 {Fmt(new Color(RenderSettings.ambientProbe[0, 0], RenderSettings.ambientProbe[1, 0], RenderSettings.ambientProbe[2, 0]))} reflIntensity {RenderSettings.reflectionIntensity:0.##} reflMode {RenderSettings.defaultReflectionMode} sky '{(RenderSettings.skybox != null ? RenderSettings.skybox.name : "none")}' fog {RenderSettings.fog}\n");
            foreach (var l in Object.FindObjectsByType<Light>())
            {
                if (!l.isActiveAndEnabled || l.intensity <= 0.001f) continue;
                if (l.type != LightType.Directional && l.intensity < 0.5f) continue;
                sb.Append($"  light '{l.name}' {l.type} intensity {l.intensity:0.##} color {Fmt(l.color)} shadows {l.shadows} strength {l.shadowStrength:0.##} mask {l.cullingMask} layers {l.renderingLayerMask}\n");
            }
            var cam = Camera.main;
            var all = Camera.allCameras;
            foreach (var c in all)
            {
                var d = c.GetUniversalAdditionalCameraData();
                sb.Append($"  camera '{c.name}' {(d != null ? d.renderType.ToString() : "?")} depth {c.depth:0.#} post {(d != null && d.renderPostProcessing)} volMask {(d != null ? d.volumeLayerMask.value : 0)} volTrigger '{(d != null && d.volumeTrigger != null ? d.volumeTrigger.name : c.name)}' hdr {c.allowHDR} msaa {c.allowMSAA} far {c.farClipPlane:0} mask {c.cullingMask} enabled {c.enabled}\n");
            }
            foreach (var v in Object.FindObjectsByType<Volume>())
                if (v.isActiveAndEnabled) sb.Append($"  volume '{v.name}' global {v.isGlobal} priority {v.priority:0.#} weight {v.weight:0.##} profile '{(v.sharedProfile != null ? v.sharedProfile.name : "none")}'\n");
            if (cam != null)
            {
                var d = cam.GetUniversalAdditionalCameraData();
                var stack = VolumeManager.instance.CreateStack();
                VolumeManager.instance.Update(stack, d != null && d.volumeTrigger != null ? d.volumeTrigger : cam.transform, d != null ? d.volumeLayerMask : (LayerMask)(-1));
                var ca = stack.GetComponent<ColorAdjustments>();
                var bl = stack.GetComponent<Bloom>();
                var tm = stack.GetComponent<Tonemapping>();
                var smh = stack.GetComponent<ShadowsMidtonesHighlights>();
                var lgg = stack.GetComponent<LiftGammaGain>();
                var vg = stack.GetComponent<Vignette>();
                if (ca != null) sb.Append($"  stack ColorAdjustments active {ca.active} postExposure {ca.postExposure.value:0.##} contrast {ca.contrast.value:0.#} saturation {ca.saturation.value:0.#} filter {Fmt(ca.colorFilter.value)}\n");
                if (bl != null) sb.Append($"  stack Bloom active {bl.active} threshold {bl.threshold.value:0.##} intensity {bl.intensity.value:0.##} scatter {bl.scatter.value:0.##}\n");
                if (tm != null) sb.Append($"  stack Tonemapping {tm.mode.value}\n");
                if (smh != null) sb.Append($"  stack SMH active {smh.active} shadows {smh.shadows.value} shadowsEnd {smh.shadowsEnd.value:0.##}\n");
                if (lgg != null) sb.Append($"  stack LiftGammaGain active {lgg.active} lift {lgg.lift.value} gamma {lgg.gamma.value} gain {lgg.gain.value}\n");
                if (vg != null) sb.Append($"  stack Vignette active {vg.active} intensity {vg.intensity.value:0.##}\n");
                VolumeManager.instance.DestroyStack(stack);
            }
            var urp = UniversalRenderPipeline.asset;
            if (urp != null) sb.Append($"  URP shadowDistance {urp.shadowDistance:0} cascades {urp.shadowCascadeCount} softShadows {urp.supportsSoftShadows} hdr {urp.supportsHDR} msaa {urp.msaaSampleCount}\n");
            Debug.Log(sb.ToString());
        }

        static string Fmt(Color c) => $"({c.r:0.###},{c.g:0.###},{c.b:0.###})";
    }
}