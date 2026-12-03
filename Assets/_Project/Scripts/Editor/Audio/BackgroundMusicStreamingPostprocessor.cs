using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.Editor
{
    /// <summary>
    /// Foundation Phase 1B: import catalog music as Streaming + Vorbis (quality 0.7), no preload, load in background.
    /// Applies to every <see cref="AudioClip"/> referenced by <c>Resources/Audio/BackgroundMusicCatalog</c> (the 20
    /// Ancient Empires WAVs and the local Main Menu intro). Vendor audio files stay byte-identical; only Unity
    /// import metadata changes. Idempotent: a clip is reimported only when its importer settings do not already match.
    /// </summary>
    public sealed class BackgroundMusicStreamingPostprocessor : AssetPostprocessor
    {
        public const string CatalogAssetPath = "Assets/_Project/Resources/Audio/BackgroundMusicCatalog.asset";
        public const float VorbisQuality = 0.7f;
        const string StandalonePlatform = "Standalone";
        const string MenuPath = "Tools/Xenoarch/Audio/Apply Music Streaming";

        static readonly Regex ClipGuid = new Regex(@"fileID: 8300000, guid: ([0-9a-f]{32})", RegexOptions.Compiled);
        static HashSet<string> s_paths;
        static bool s_applyQueued;

        [InitializeOnLoadMethod]
        static void AutoApplyOnReload()
        {
            // One check after domain reload. Skips Play Mode and batchmode; only reimports clips that do not already match.
            if (Application.isBatchMode) return;
            EditorApplication.delayCall += RunAutoApply;
        }

        static void RunAutoApply()
        {
            if (Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += RunAutoApply;
                return;
            }
            Apply(interactive: false);
        }

        [MenuItem(MenuPath)]
        static void MenuApply() => Apply(interactive: true);

        [MenuItem(MenuPath, true)]
        static bool MenuApplyValidate() => !EditorApplication.isPlayingOrWillChangePlaymode && !Application.isBatchMode;

        /// <summary>Reimport catalog clips whose importer settings do not already match Streaming + Vorbis + no preload.</summary>
        public static int Apply(bool interactive)
        {
            if (s_applyQueued) return 0;
            var pending = new List<string>();
            foreach (var path in CatalogClipPaths())
            {
                var ai = AssetImporter.GetAtPath(path) as AudioImporter;
                if (ai == null) continue;
                if (!Matches(ai)) pending.Add(path);
            }
            if (pending.Count == 0)
            {
                if (interactive)
                    EditorUtility.DisplayDialog("Music streaming",
                        "All " + CatalogClipPaths().Count + " catalog music clip(s) already use Streaming + Vorbis (0.7), no preload, load in background. Nothing to reimport.",
                        "OK");
                return 0;
            }

            s_applyQueued = true;
            try
            {
                Debug.Log("[Xenoarch] Music streaming: reimporting " + pending.Count + " catalog clip(s) as Streaming + Vorbis (this can take a few minutes)...");
                AssetDatabase.StartAssetEditing();
                try
                {
                    for (int i = 0; i < pending.Count; i++)
                    {
                        var ai = AssetImporter.GetAtPath(pending[i]) as AudioImporter;
                        if (ai == null || Matches(ai)) continue;
                        ApplySettings(ai);
                        ai.SaveAndReimport();
                    }
                }
                finally
                {
                    AssetDatabase.StopAssetEditing();
                }
                Debug.Log("[Xenoarch] Music streaming: finished reimporting " + pending.Count + " catalog clip(s).");
                if (interactive)
                    EditorUtility.DisplayDialog("Music streaming",
                        "Reimported " + pending.Count + " catalog clip(s) as Streaming + Vorbis (0.7), no preload, load in background.",
                        "OK");
                return pending.Count;
            }
            finally
            {
                s_applyQueued = false;
            }
        }

        void OnPreprocessAudio()
        {
            var path = Normalize(assetPath);
            if (string.IsNullOrEmpty(path) || !CatalogClipPaths().Contains(path)) return;
            var ai = (AudioImporter)assetImporter;
            if (Matches(ai)) return;
            ApplySettings(ai);
        }

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] movedTo, string[] movedFrom)
        {
            if (Touched(imported) || Touched(deleted) || Touched(movedTo) || Touched(movedFrom))
                s_paths = null;
        }

        static bool Touched(string[] paths)
        {
            if (paths == null) return false;
            for (int i = 0; i < paths.Length; i++)
                if (Normalize(paths[i]) == CatalogAssetPath) return true;
            return false;
        }

        // ---------------------------------------------------------------- settings

        public static bool Matches(AudioImporter ai)
        {
            if (ai == null || !ai.loadInBackground) return false;
            if (!MatchesSettings(ai.defaultSampleSettings)) return false;
            if (ai.ContainsSampleSettingsOverride(StandalonePlatform) &&
                !MatchesSettings(ai.GetOverrideSampleSettings(StandalonePlatform)))
                return false;
            return true;
        }

        static bool MatchesSettings(AudioImporterSampleSettings st)
        {
            return st.loadType == AudioClipLoadType.Streaming
                && st.compressionFormat == AudioCompressionFormat.Vorbis
                && !st.preloadAudioData
                && Mathf.Abs(st.quality - VorbisQuality) <= 0.02f;
        }

        static void ApplySettings(AudioImporter ai)
        {
            ai.defaultSampleSettings = Desired(ai.defaultSampleSettings);
            ai.loadInBackground = true;
            if (ai.ContainsSampleSettingsOverride(StandalonePlatform))
                ai.SetOverrideSampleSettings(StandalonePlatform, Desired(ai.GetOverrideSampleSettings(StandalonePlatform)));
        }

        static AudioImporterSampleSettings Desired(AudioImporterSampleSettings st)
        {
            st.loadType = AudioClipLoadType.Streaming;
            st.compressionFormat = AudioCompressionFormat.Vorbis;
            st.quality = VorbisQuality;
            st.preloadAudioData = false;
            return st;
        }

        // ---------------------------------------------------------------- catalog paths (YAML + GUID, so we never load the 865 MB of clips)

        public static HashSet<string> CatalogClipPaths()
        {
            if (s_paths != null) return s_paths;
            var set = new HashSet<string>();
            if (File.Exists(CatalogAssetPath))
            {
                string yaml = File.ReadAllText(CatalogAssetPath);
                foreach (Match m in ClipGuid.Matches(yaml))
                {
                    string path = AssetDatabase.GUIDToAssetPath(m.Groups[1].Value);
                    if (string.IsNullOrEmpty(path)) continue;
                    if (AssetImporter.GetAtPath(path) is AudioImporter)
                        set.Add(Normalize(path));
                }
            }
            s_paths = set;
            return s_paths;
        }

        static string Normalize(string path) => string.IsNullOrEmpty(path) ? path : path.Replace('\\', '/');
    }
}