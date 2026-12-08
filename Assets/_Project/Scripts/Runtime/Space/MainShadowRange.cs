using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// t1212u: owns the runtime URP main-light shadow distance. The old exterior-shadow code wrote the shared URP asset in memory and
    /// its restore got lost across a reload, which left PC_RPAsset at 349 m (disk says 50) for the whole Editor session. This helper
    /// remembers the baseline once, restores it on exit, and (Editor only) heals a stale in-memory value from the file on disk at the
    /// start of every Play. The asset on disk is never edited.
    /// </summary>
    static class MainShadowRange
    {
        static UniversalRenderPipelineAsset _asset;
        static float _baseline;
        static bool _applied;

        public static void Apply(float meters)
        {
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (asset == null) return;
            if (_applied && asset != _asset) Restore();
            if (!_applied) { _asset = asset; _baseline = asset.shadowDistance; _applied = true; }
            float want = Mathf.Max(1f, meters);
            if (!Mathf.Approximately(asset.shadowDistance, want)) asset.shadowDistance = want;
        }

        public static void Restore()
        {
            if (!_applied) return;
            _applied = false;
            if (_asset != null && !Mathf.Approximately(_asset.shadowDistance, _baseline)) _asset.shadowDistance = _baseline;
            _asset = null;
        }

#if UNITY_EDITOR
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void EditorReset()
        {
            _applied = false; _asset = null;
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (asset == null) return;
            string path = UnityEditor.AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path) || UnityEditor.EditorUtility.IsDirty(asset)) return;
            try
            {
                var m = System.Text.RegularExpressions.Regex.Match(System.IO.File.ReadAllText(path), @"m_ShadowDistance:\s*([-0-9.eE+]+)");
                if (m.Success && float.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float disk)
                    && !Mathf.Approximately(asset.shadowDistance, disk))
                {
                    Debug.Log($"[Xenoarch] URP '{asset.name}' shadow distance healed {asset.shadowDistance:0} -> {disk:0} m (stale in-memory value; file on disk unchanged).");
                    asset.shadowDistance = disk;
                }
            }
            catch { /* tooling only */ }
        }
#endif
    }
}