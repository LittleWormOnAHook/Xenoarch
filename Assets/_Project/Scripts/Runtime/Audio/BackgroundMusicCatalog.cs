using System;
using UnityEngine;

namespace DMI.Xenoarch.Audio
{
    /// <summary>Named playlists the background music director can switch between.</summary>
    public enum MusicContext
    {
        MainMenu = 0,
        ShipInterior = 1,
        SpaceFlight = 2,
        Station = 3,
        Rover = 4,
        SurfaceDesert = 5,
        SurfaceIce = 6,
        SurfaceVolcanic = 7,
        SurfaceRocky = 8,
        SurfaceBarren = 9,
        SurfaceAncientRuins = 10,
        LoadingScreen = 11
    }

    /// <summary>
    /// Data-driven playlists and mix settings for <see cref="BackgroundMusicDirector"/>.
    /// Loaded from Resources so it works without scene or prefab edits. Vendor clip refs may be
    /// missing on a fresh clone that does not have Ancient Empires Music Pack; the director skips them.
    /// Main menu / loading screens prefer a local <c>MainMenu_Intro</c> clip when present, and fall
    /// back to the Ancient Empires menu tracks if that file is missing.
    /// </summary>
    [CreateAssetMenu(menuName = "Xenoarch/Audio/Background Music Catalog", fileName = "BackgroundMusicCatalog")]
    public sealed class BackgroundMusicCatalog : ScriptableObject
    {
        public const string ResourcesPath = "Audio/BackgroundMusicCatalog";

        [Serializable]
        public sealed class Playlist
        {
            public MusicContext context;
            public AudioClip[] tracks = Array.Empty<AudioClip>();
            [Tooltip("Seconds of silence between tracks. Negative = use the catalog default for this context.")]
            public float silenceGap = -1f;
        }

        [Serializable]
        public sealed class BodyOverride
        {
            [Tooltip("Celestial body id, e.g. body.sol.mars. Empty = match scene only.")]
            public string bodyId;
            [Tooltip("Scene name, e.g. Mars_Excavation_01. Empty = match body id only.")]
            public string sceneName;
            [Tooltip("Context used when Tracks is empty, and for silence-gap defaults when Tracks is set.")]
            public MusicContext context;
            [Tooltip("Optional custom playlist for this body. When empty, the context playlist is used.")]
            public AudioClip[] tracks = Array.Empty<AudioClip>();
        }

        public Playlist[] playlists = Array.Empty<Playlist>();
        public BodyOverride[] bodyOverrides = Array.Empty<BodyOverride>();

        [Header("Mix")]
        [Range(0f, 1f)] public float baseVolume = 0.55f;
        [Min(0.1f)] public float crossfadeDuration = 3f;
        [Min(0f)] public float trackEndFade = 2.5f;
        [Tooltip("Default silence between tracks on exploration / surface contexts.")]
        [Min(0f)] public float defaultSilenceGap = 7f;
        [Tooltip("Silence between tracks on the main menu and loading screens (usually none).")]
        [Min(0f)] public float mainMenuSilenceGap = 0f;
        public bool shuffleWithoutImmediateRepeat = true;
        [Tooltip("How close (metres) the player must be to a ruin object to switch to the Ancient Ruins playlist.")]
        public float ruinsRadius = 90f;

        public static BackgroundMusicCatalog Load() =>
            Resources.Load<BackgroundMusicCatalog>(ResourcesPath);

        public Playlist GetPlaylist(MusicContext context)
        {
            if (playlists == null) return null;
            for (int i = 0; i < playlists.Length; i++)
                if (playlists[i] != null && playlists[i].context == context) return playlists[i];
            return null;
        }

        public BodyOverride FindOverride(string bodyId, string sceneName)
        {
            if (bodyOverrides == null) return null;
            BodyOverride sceneHit = null;
            for (int i = 0; i < bodyOverrides.Length; i++)
            {
                var o = bodyOverrides[i];
                if (o == null) continue;
                if (!string.IsNullOrEmpty(bodyId) && string.Equals(o.bodyId, bodyId, StringComparison.OrdinalIgnoreCase))
                    return o;
                if (sceneHit == null && !string.IsNullOrEmpty(sceneName) &&
                    string.Equals(o.sceneName, sceneName, StringComparison.OrdinalIgnoreCase))
                    sceneHit = o;
            }
            return sceneHit;
        }

        public float SilenceGap(MusicContext context)
        {
            var p = GetPlaylist(context);
            if (p != null && p.silenceGap >= 0f) return p.silenceGap;
            return IsMenuOrLoading(context) ? mainMenuSilenceGap : defaultSilenceGap;
        }

        public static bool IsMenuOrLoading(MusicContext context) =>
            context == MusicContext.MainMenu || context == MusicContext.LoadingScreen;

        public const string IntroClipName = "MainMenu_Intro";

        /// <summary>
        /// When a local MainMenu_Intro clip is present, use only that clip so the menu theme
        /// is not shuffled with Ancient Empires fallbacks. If it is missing, keep every valid track.
        /// </summary>
        public static int CollectMenuTracks(AudioClip[] source, AudioClip[] buffer)
        {
            if (buffer == null) return 0;
            AudioClip intro = null;
            if (source != null)
            {
                for (int i = 0; i < source.Length; i++)
                {
                    var c = source[i];
                    if (c != null && c.name == IntroClipName) { intro = c; break; }
                }
            }
            if (intro != null)
            {
                buffer[0] = intro;
                return 1;
            }
            return CollectValid(source, buffer);
        }

        public static bool IsIntroClip(AudioClip clip) =>
            clip != null && clip.name == IntroClipName;

        /// <summary>Copies present (non-null) clips from a playlist or override into <paramref name="buffer"/>.</summary>
        public static int CollectValid(AudioClip[] source, AudioClip[] buffer)
        {
            if (buffer == null) return 0;
            int n = 0;
            if (source == null) return 0;
            for (int i = 0; i < source.Length && n < buffer.Length; i++)
                if (source[i] != null) buffer[n++] = source[i];
            return n;
        }
    }
}
