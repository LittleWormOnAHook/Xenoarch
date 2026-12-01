using System.Reflection;
using UnityEngine;

namespace DMI.Xenoarch.Rendering
{
    /// <summary>
    /// Unity 6 MeshRenderer.allowGPUDrivenRendering, resolved by reflection so we compile even
    /// when the property is not visible to this assembly's compiler (it lives on the engine Renderer
    /// used by GPU Resident Drawer).
    /// </summary>
    public static class GpuDrivenRenderingUtil
    {
        static PropertyInfo _prop;
        static bool _resolved;

        public static void Disallow(Renderer renderer)
        {
            if (renderer == null) return;
            if (!_resolved)
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                _prop = typeof(MeshRenderer).GetProperty("allowGPUDrivenRendering", flags)
                    ?? typeof(Renderer).GetProperty("allowGPUDrivenRendering", flags);
                _resolved = true;
            }
            if (_prop != null) _prop.SetValue(renderer, false, null);
        }
    }
}
