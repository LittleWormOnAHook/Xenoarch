using System;
using System.Collections.Generic;
using System.IO;
using DMI.Xenoarch.Audio;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.Editor
{
    /// <summary>
    /// Finds Ancient Empires Music Pack clips and writes them into BackgroundMusicCatalog
    /// (Resources/Audio) as thematic per-context playlists. Does not copy or move vendor files.
    /// </summary>
    [InitializeOnLoad]
    public static class BackgroundMusicCatalogBuilder
    {
        const string PackRoot = "Assets/AncientEmpiresMusicPack";
        const string IntroPath = "Assets/_Project/Audio/Music/MainMenu_Intro.mp3";
        const string ResourcesAudio = "Assets/_Project/Resources/Audio";
        public const string CatalogPath = ResourcesAudio + "/BackgroundMusicCatalog.asset";
        const string PopulateTrigger = "Temp/xenoarch_populate_bgmusic.trigger";

        static BackgroundMusicCatalogBuilder()
        {
            EditorApplication.delayCall += RunTriggerIfPresent;
        }

        static void RunTriggerIfPresent()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!File.Exists(PopulateTrigger)) return;
            File.Delete(PopulateTrigger);
            Populate();
        }

        [MenuItem("Xenoarch/Audio/Populate Background Music Catalog")]
        public static void PopulateMenu()
        {
            int n = Populate();
            if (n > 0)
                Debug.Log($"[Xenoarch] Background music catalog populated with {n} Ancient Empires tracks across all contexts.");
            else
                Debug.LogWarning("[Xenoarch] Background music catalog written, but no Ancient Empires clips were found under " + PackRoot + ". The director will stay silent until the pack is imported and this menu is run again.");
        }

        public static int Populate()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return 0;
            EnsureFolders();

            var clips = IndexPack();
            var cat = LoadOrCreate();
            cat.baseVolume = 0.55f;
            cat.crossfadeDuration = 3f;
            cat.trackEndFade = 2.5f;
            cat.defaultSilenceGap = 7f;
            cat.mainMenuSilenceGap = 0f;
            cat.shuffleWithoutImmediateRepeat = true;
            cat.ruinsRadius = 90f;
            cat.playlists = BuildPlaylists(clips);
            cat.bodyOverrides = BuildOverrides(clips);
            EditorUtility.SetDirty(cat);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            return CountAssigned(cat);
        }

        static void EnsureFolders()
        {
            if (!AssetDatabase.IsValidFolder("Assets/_Project/Resources"))
                AssetDatabase.CreateFolder("Assets/_Project", "Resources");
            if (!AssetDatabase.IsValidFolder(ResourcesAudio))
                AssetDatabase.CreateFolder("Assets/_Project/Resources", "Audio");
        }

        static BackgroundMusicCatalog LoadOrCreate()
        {
            var cat = AssetDatabase.LoadAssetAtPath<BackgroundMusicCatalog>(CatalogPath);
            if (cat != null) return cat;
            cat = ScriptableObject.CreateInstance<BackgroundMusicCatalog>();
            AssetDatabase.CreateAsset(cat, CatalogPath);
            return cat;
        }

        static Dictionary<string, AudioClip> IndexPack()
        {
            var map = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
            if (!AssetDatabase.IsValidFolder(PackRoot)) return map;
            foreach (var guid in AssetDatabase.FindAssets("t:AudioClip", new[] { PackRoot }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                if (clip == null) continue;
                var name = Path.GetFileNameWithoutExtension(path);
                if (!map.ContainsKey(name)) map[name] = clip;
            }
            return map;
        }

        static AudioClip[] Tracks(Dictionary<string, AudioClip> clips, params string[] names)
        {
            var list = new List<AudioClip>(names.Length);
            for (int i = 0; i < names.Length; i++)
            {
                if (clips.TryGetValue(names[i], out var c) && c != null && !list.Contains(c))
                    list.Add(c);
            }
            return list.ToArray();
        }

        static BackgroundMusicCatalog.Playlist List(
            MusicContext context, float gap, Dictionary<string, AudioClip> clips, params string[] names)
        {
            return new BackgroundMusicCatalog.Playlist
            {
                context = context,
                silenceGap = gap,
                tracks = Tracks(clips, names)
            };
        }

        static AudioClip LoadIntro()
        {
            var intro = AssetDatabase.LoadAssetAtPath<AudioClip>(IntroPath);
            if (intro != null) return intro;
            if (!AssetDatabase.IsValidFolder("Assets/_Project/Audio/Music")) return null;
            foreach (var guid in AssetDatabase.FindAssets("t:AudioClip", new[] { "Assets/_Project/Audio/Music" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                if (clip != null && clip.name == BackgroundMusicCatalog.IntroClipName) return clip;
            }
            return null;
        }

        static BackgroundMusicCatalog.Playlist MenuOrFallback(MusicContext context, Dictionary<string, AudioClip> clips)
        {
            var fallback = new[]
            {
                "Ephesus the Golden City", "Via dei Fori Imperiali", "Tempel of Baalbek",
                "Temple of Horus", "Ancient Delphi"
            };
            var intro = LoadIntro();
            var list = new System.Collections.Generic.List<AudioClip>();
            if (intro != null) list.Add(intro);
            var rest = Tracks(clips, fallback);
            for (int i = 0; i < rest.Length; i++)
                if (rest[i] != null && !list.Contains(rest[i])) list.Add(rest[i]);
            return new BackgroundMusicCatalog.Playlist
            {
                context = context,
                silenceGap = 0f,
                tracks = list.ToArray()
            };
        }

        static BackgroundMusicCatalog.Playlist[] BuildPlaylists(Dictionary<string, AudioClip> clips)
        {
            return new[]
            {
                MenuOrFallback(MusicContext.MainMenu, clips),
                List(MusicContext.ShipInterior, 8f, clips,
                    "The Secret of the Cathedral", "Ancient Delphi", "The Amberd Fortress",
                    "Shadows of Angkor Wat", "The Monasteries of Meteora", "Via dei Fori Imperiali"),
                List(MusicContext.SpaceFlight, 6f, clips,
                    "The Monasteries of Meteora", "Summit of Mount Nemrut", "Tiger's Nest",
                    "The Amberd Fortress", "Ancient Delphi", "Ephesus the Golden City"),
                List(MusicContext.Station, 3f, clips,
                    "Via dei Fori Imperiali", "Ephesus the Golden City", "Tempel of Baalbek",
                    "The Secret of the Cathedral", "The Amberd Fortress"),
                List(MusicContext.Rover, 5f, clips,
                    "Urubamba", "Sacred Valley of the Incas", "Summit of Mount Nemrut",
                    "Rhythm of the Desert Nights", "Kuelap", "The Sound of the Jungle"),
                List(MusicContext.SurfaceDesert, 8f, clips,
                    "Rhythm of the Desert Nights", "Valley of the Kings", "Temple of Horus",
                    "The Tomb of Ramses II", "Urubamba", "Sacred Valley of the Incas"),
                List(MusicContext.SurfaceIce, 8f, clips,
                    "Tiger's Nest", "The Monasteries of Meteora", "Summit of Mount Nemrut",
                    "Kuelap", "Sacred Valley of the Incas", "The Amberd Fortress"),
                List(MusicContext.SurfaceVolcanic, 8f, clips,
                    "Shadows of Angkor Wat", "Cave Temples of Badami", "Treasures of the Ellora caves",
                    "The Tomb of Ramses II", "Temple of Horus", "Summit of Mount Nemrut"),
                List(MusicContext.SurfaceRocky, 8f, clips,
                    "Sacred Valley of the Incas", "Urubamba", "Kuelap",
                    "Summit of Mount Nemrut", "Ancient Delphi", "The Amberd Fortress"),
                List(MusicContext.SurfaceBarren, 8f, clips,
                    "Cave Temples of Badami", "Treasures of the Ellora caves", "Valley of the Kings",
                    "Summit of Mount Nemrut", "The Tomb of Ramses II", "Ancient Delphi"),
                List(MusicContext.SurfaceAncientRuins, 6f, clips,
                    "Shadows of Angkor Wat", "Cave Temples of Badami", "Treasures of the Ellora caves",
                    "The Tomb of Ramses II", "Temple of Horus", "Ancient Delphi",
                    "Tempel of Baalbek", "Tiger's Nest"),
                MenuOrFallback(MusicContext.LoadingScreen, clips),
            };
        }

        static BackgroundMusicCatalog.BodyOverride Ov(
            string bodyId, string scene, MusicContext context, Dictionary<string, AudioClip> clips, params string[] names)
        {
            return new BackgroundMusicCatalog.BodyOverride
            {
                bodyId = bodyId,
                sceneName = scene,
                context = context,
                tracks = names != null && names.Length > 0 ? Tracks(clips, names) : Array.Empty<AudioClip>()
            };
        }

        static BackgroundMusicCatalog.BodyOverride[] BuildOverrides(Dictionary<string, AudioClip> clips)
        {
            return new[]
            {
                Ov("body.sol.moon", "Moon_Excavation_01", MusicContext.SurfaceBarren, clips),
                Ov("body.sol.mars", "Mars_Excavation_01", MusicContext.SurfaceDesert, clips),
                // Tony's Moon: a slightly more wondrous barren mix for the first landable prototype.
                Ov("body.sol.tonys_moon", "TonysMoon_Surface", MusicContext.SurfaceBarren, clips,
                    "Ancient Delphi", "Summit of Mount Nemrut", "Cave Temples of Badami",
                    "Tiger's Nest", "Treasures of the Ellora caves"),
                Ov("body.sol.mercury", "Mercury_Excavation_01", MusicContext.SurfaceBarren, clips),
                Ov("body.sol.venus", "Venus_Excavation_01", MusicContext.SurfaceVolcanic, clips),
                Ov("body.sol.ceres", "Ceres_Excavation_01", MusicContext.SurfaceIce, clips),
                Ov("body.sol.vesta", "Vesta_Excavation_01", MusicContext.SurfaceRocky, clips),
                Ov("body.sol.psyche", "Psyche_Excavation_01", MusicContext.SurfaceBarren, clips),
                // Io: darker volcanic mix.
                Ov("body.sol.io", "Io_Excavation_01", MusicContext.SurfaceVolcanic, clips,
                    "Shadows of Angkor Wat", "Cave Temples of Badami", "Treasures of the Ellora caves",
                    "The Tomb of Ramses II", "Summit of Mount Nemrut"),
                Ov("body.sol.europa", "Europa_Excavation_01", MusicContext.SurfaceIce, clips),
                Ov("body.sol.ganymede", "Ganymede_Excavation_01", MusicContext.SurfaceIce, clips),
                Ov("body.sol.callisto", "Callisto_Excavation_01", MusicContext.SurfaceIce, clips),
                // Titan: hydrocarbon flats — desert palette with a hazy, slightly colder edge.
                Ov("body.sol.titan", "Titan_Excavation_01", MusicContext.SurfaceDesert, clips,
                    "Rhythm of the Desert Nights", "Valley of the Kings", "Sacred Valley of the Incas",
                    "Kuelap", "The Sound of the Jungle"),
                Ov("body.sol.enceladus", "Enceladus_Excavation_01", MusicContext.SurfaceIce, clips),
                Ov("body.sol.miranda", "Miranda_Excavation_01", MusicContext.SurfaceIce, clips),
                Ov("body.sol.triton", "Triton_Excavation_01", MusicContext.SurfaceIce, clips),
                Ov("body.sol.pluto", "Pluto_Excavation_01", MusicContext.SurfaceIce, clips),
            };
        }

        static int CountAssigned(BackgroundMusicCatalog cat)
        {
            var seen = new HashSet<AudioClip>();
            if (cat.playlists != null)
                foreach (var p in cat.playlists)
                    if (p?.tracks != null)
                        foreach (var c in p.tracks)
                            if (c != null) seen.Add(c);
            if (cat.bodyOverrides != null)
                foreach (var o in cat.bodyOverrides)
                    if (o?.tracks != null)
                        foreach (var c in o.tracks)
                            if (c != null) seen.Add(c);
            return seen.Count;
        }
    }
}
