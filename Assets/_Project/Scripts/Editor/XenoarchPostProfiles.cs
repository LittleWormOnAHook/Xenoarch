using DMI.Xenoarch.SpaceFlight;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Creates editable 1P Helm and 3P Space URP Volume Profiles (if missing) and wires them, plus a
    /// reference to the authored interior profile, onto <see cref="SpaceFlightSettings"/>.
    /// Never modifies VP_CC_Profile_A_2018 or any scene.
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchPostProfiles
    {
        public const string Folder = "Assets/_Project/Settings/PostProcessing";
        public const string HelmPath = Folder + "/VP_Ship_1PHelm.asset";
        public const string SpacePath = Folder + "/VP_Ship_3PSpace.asset";
        public const string InteriorPath = "Assets/_Project/Data/Rendering/VP_CC_Profile_A_2018.asset";
        public const string SettingsPath = "Assets/_Project/Resources/Space/SpaceFlightSettings.asset";

        const string SessionKey = "xa.startup.postprofiles.flight";
        static int _tries;

        static XenoarchPostProfiles()
        {
            if (SessionState.GetBool(SessionKey, false)) return;
            SessionState.SetBool(SessionKey, true);
            _tries = 0;
            EditorApplication.update += Tick;
        }

        static void Tick()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorApplication.update -= Tick;
                return;
            }
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                if (++_tries > 2000) EditorApplication.update -= Tick;
                return;
            }
            EditorApplication.update -= Tick;
            Ensure(false);
        }

        [MenuItem("Xenoarch/Post-Processing/Ensure Default Profiles")]
        static void Menu() => Ensure(true);

        public static void Ensure(bool verbose)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;

            EnsureFolder("Assets/_Project", "Settings");
            EnsureFolder("Assets/_Project/Settings", "PostProcessing");

            var interior = AssetDatabase.LoadAssetAtPath<VolumeProfile>(InteriorPath);
            var helm = CreateOrLoad(HelmPath, FillHelm1P, verbose);
            var space = CreateOrLoad(SpacePath, FillSpace3P, verbose);

            var settings = AssetDatabase.LoadAssetAtPath<SpaceFlightSettings>(SettingsPath);
            if (settings == null)
            {
                if (verbose) Debug.LogWarning($"[Xenoarch] SpaceFlightSettings not found at {SettingsPath}.");
                return;
            }

            if (settings.postProcess == null) settings.postProcess = new SpaceFlightSettings.PostProcessSettings();
            var p = settings.postProcess;
            bool dirty = false;
            if (p.interiorVolumeProfile == null && interior != null)
            {
                p.interiorVolumeProfile = interior;
                dirty = true;
            }
            if (p.helm1PVolumeProfile == null && helm != null)
            {
                p.helm1PVolumeProfile = helm;
                dirty = true;
            }
            if (p.space3PVolumeProfile == null && space != null)
            {
                p.space3PVolumeProfile = space;
                dirty = true;
            }
            if (dirty)
            {
                EditorUtility.SetDirty(settings);
                AssetDatabase.SaveAssets();
                if (verbose) Debug.Log("[Xenoarch] Wired Interior / 1P Helm / 3P Space profiles onto SpaceFlightSettings.");
            }
            else if (verbose)
            {
                Debug.Log("[Xenoarch] Post-processing profile slots already wired on SpaceFlightSettings.");
            }
        }

        static void EnsureFolder(string parent, string name)
        {
            string path = parent + "/" + name;
            if (!AssetDatabase.IsValidFolder(path))
                AssetDatabase.CreateFolder(parent, name);
        }

        static VolumeProfile CreateOrLoad(string path, System.Action<VolumeProfile> fill, bool verbose)
        {
            var existing = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
            if (existing != null)
            {
                if (verbose) Debug.Log($"[Xenoarch] Volume profile already exists: {path} (kept)");
                return existing;
            }

            var vp = ScriptableObject.CreateInstance<VolumeProfile>();
            vp.name = System.IO.Path.GetFileNameWithoutExtension(path);
            fill(vp);
            AssetDatabase.CreateAsset(vp, path);
            foreach (var c in vp.components)
            {
                c.hideFlags = HideFlags.HideInInspector | HideFlags.HideInHierarchy;
                AssetDatabase.AddObjectToAsset(c, vp);
            }
            EditorUtility.SetDirty(vp);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Xenoarch] Volume profile created: {path}");
            return AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
        }

        /// <summary>Matches the current runtime 1P helm bloom-protect look. Extra overrides start off so they can be enabled in the Inspector.</summary>
        static void FillHelm1P(VolumeProfile p)
        {
            var tm = p.Add<Tonemapping>(true);
            tm.mode.Override(TonemappingMode.ACES);

            var bl = p.Add<Bloom>(true);
            bl.threshold.Override(1.8f);
            bl.intensity.Override(0.28f);
            bl.scatter.Override(0.55f);
            bl.clamp.Override(12f);
            bl.highQualityFiltering.Override(true);

            var ca = p.Add<ColorAdjustments>(true);
            ca.postExposure.overrideState = false;
            ca.contrast.overrideState = false;
            ca.saturation.overrideState = false;
            ca.colorFilter.overrideState = false;
            ca.hueShift.overrideState = false;

            var vg = p.Add<Vignette>(true);
            vg.intensity.overrideState = false;
            vg.smoothness.overrideState = false;
            vg.color.overrideState = false;

            var gr = p.Add<FilmGrain>(true);
            gr.intensity.Override(0f);
            gr.active = false;
        }

        /// <summary>Matches the current runtime 3P chase cinematic grade.</summary>
        static void FillSpace3P(VolumeProfile p)
        {
            var tm = p.Add<Tonemapping>(true);
            tm.mode.Override(TonemappingMode.ACES);

            var bl = p.Add<Bloom>(true);
            bl.intensity.Override(1.15f);
            bl.threshold.Override(0.85f);
            bl.scatter.Override(0.72f);
            bl.highQualityFiltering.Override(true);

            var ca = p.Add<ColorAdjustments>(true);
            ca.postExposure.Override(0.12f);
            ca.contrast.Override(14f);
            ca.saturation.Override(10f);
            ca.colorFilter.Override(new Color(1f, 0.97f, 0.93f));

            var vg = p.Add<Vignette>(true);
            vg.intensity.Override(0.16f);
            vg.smoothness.Override(0.45f);
            vg.color.Override(new Color(0.05f, 0.02f, 0.04f));

            var gr = p.Add<FilmGrain>(true);
            gr.intensity.Override(0.08f);
        }
    }
}
