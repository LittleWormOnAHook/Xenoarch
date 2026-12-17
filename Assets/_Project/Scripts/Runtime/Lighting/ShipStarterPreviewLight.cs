using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Lighting
{
    /// <summary>
    /// Ship_Starter keeps a root "Directional Light" so the ship is visible in the editor. Turn that
    /// light off in Play and in builds; leave it on in edit mode. Does not edit the scene. The runtime
    /// cabin sun is created by <see cref="SunDirector"/> once this preview light is no longer a candidate.
    /// </summary>
    static class ShipStarterPreviewLight
    {
        const string PreviewName = "Directional Light";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Hook()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AfterFirstScene()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            DisablePreviewLight();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name == SceneNames.ShipStarter)
                DisablePreviewLight();
        }

        static void DisablePreviewLight()
        {
            if (!Application.isPlaying) return;

            int count = SceneManager.sceneCount;
            for (int s = 0; s < count; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.isLoaded || scene.name != SceneNames.ShipStarter) continue;

                var roots = scene.GetRootGameObjects();
                for (int i = 0; i < roots.Length; i++)
                {
                    var go = roots[i];
                    if (go == null || go.name != PreviewName) continue;
                    if (!go.TryGetComponent<Light>(out var light) || light.type != LightType.Directional) continue;

                    if (light.enabled)
                    {
                        light.enabled = false;
                        Debug.Log("[PreviewLight] disabled " + go.name);
                    }

                    if (RenderSettings.sun == light)
                        RenderSettings.sun = null;

                    var sun = SunDirector.Instance;
                    if (sun != null && sun.SunLight == light)
                        SunDirector.Refresh();
                }
            }
        }
    }
}