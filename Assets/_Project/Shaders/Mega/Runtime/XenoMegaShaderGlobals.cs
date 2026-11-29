using UnityEngine;

namespace Xenoarch.Shaders
{
    /// <summary>
    /// Optional: feeds the Mega shader's global wind, foliage interaction and rain values. Put one in a scene (or on
    /// the player/rover for the interactor). Nothing needs it - with no instance the materials use their own settings.
    /// </summary>
    [ExecuteAlways]
    public class XenoMegaShaderGlobals : MonoBehaviour
    {
        static readonly int WindId = Shader.PropertyToID("_XenoWind");
        static readonly int InteractorId = Shader.PropertyToID("_XenoInteractor");
        static readonly int RainId = Shader.PropertyToID("_XenoRainIntensity");

        [Tooltip("Extra wind direction added to each material's own direction (world space).")]
        public Vector3 windDirection = Vector3.zero;
        [Tooltip("Strength multiplier added to 1 (0 = material values, 1 = double, -1 = calm).")]
        [Range(-1f, 4f)] public float windStrength = 0f;
        [Tooltip("Pushes foliage away from this transform (player, rover). Leave empty to disable.")]
        public Transform interactor;
        [Min(0f)] public float interactorRadius = 1.5f;
        [Tooltip("0 = each material's own ripple amount, >0 scales rain ripples on wet materials.")]
        [Range(0f, 1f)] public float rainIntensity = 0f;

        void Update()
        {
            Shader.SetGlobalVector(WindId, new Vector4(windDirection.x, windDirection.y, windDirection.z, windStrength));
            Shader.SetGlobalVector(InteractorId, interactor != null
                ? new Vector4(interactor.position.x, interactor.position.y, interactor.position.z, interactorRadius)
                : Vector4.zero);
            Shader.SetGlobalFloat(RainId, rainIntensity);
        }

        void OnDisable()
        {
            Shader.SetGlobalVector(WindId, Vector4.zero);
            Shader.SetGlobalVector(InteractorId, Vector4.zero);
            Shader.SetGlobalFloat(RainId, 0f);
        }
    }
}
