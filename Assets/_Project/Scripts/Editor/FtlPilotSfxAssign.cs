#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.Editor
{
    /// <summary>Loads licensed Pro Sound Collection clips into <see cref="DMI.Xenoarch.SpaceFlight.FtlPilotSfx"/> when Play starts.</summary>
    [InitializeOnLoad]
    static class FtlPilotSfxAssign
    {
        const string Whoosh = "Assets/Pro Sound Collection v4.26 Audio/ProSoundCollection/CinematicSounds/Wavs/cinematic_buildup_reverse_whoosh_01.wav";
        const string Hum = "Assets/Pro Sound Collection v4.26 Audio/ProSoundCollection/SciFi/Wavs/sci-fi_deep_electric_hum_loop_01.wav";
        const string Boom = "Assets/Pro Sound Collection v4.26 Audio/ProSoundCollection/CinematicSounds/Wavs/cinematic_deep_boom_impact_01.wav";
        const string Warp = "Assets/Pro Sound Collection v4.26 Audio/ProSoundCollection/SciFi/Wavs/sci-fi_small_warp_machine_01.wav";
        const string BoomAlt = "Assets/Pro Sound Collection v4.26 Audio/ProSoundCollection/SciFi/Wavs/sci-fi_shield_power_deflect_boom_01.wav";
        const string Rumble = "Assets/Pro Sound Collection v4.26 Audio/ProSoundCollection/SciFi/Wavs/sci-fi_sub_bass_rumble_loop.wav";

        static FtlPilotSfxAssign()
        {
            EditorApplication.playModeStateChanged += OnPlay;
        }

        static void OnPlay(PlayModeStateChange s)
        {
            if (s == PlayModeStateChange.EnteredPlayMode) Load();
        }

        [InitializeOnEnterPlayMode]
        static void Load()
        {
            DMI.Xenoarch.SpaceFlight.FtlPilotSfx.WindupWhoosh = AssetDatabase.LoadAssetAtPath<AudioClip>(Whoosh);
            DMI.Xenoarch.SpaceFlight.FtlPilotSfx.WindupHum = AssetDatabase.LoadAssetAtPath<AudioClip>(Hum)
                ?? AssetDatabase.LoadAssetAtPath<AudioClip>(Rumble);
            DMI.Xenoarch.SpaceFlight.FtlPilotSfx.Boom = AssetDatabase.LoadAssetAtPath<AudioClip>(Boom)
                ?? AssetDatabase.LoadAssetAtPath<AudioClip>(BoomAlt);
            DMI.Xenoarch.SpaceFlight.FtlPilotSfx.WarpBlip = AssetDatabase.LoadAssetAtPath<AudioClip>(Warp);
        }
    }
}
#endif
