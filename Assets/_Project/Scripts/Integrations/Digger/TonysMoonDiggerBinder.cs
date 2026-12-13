using System.IO;
using Digger.Modules.Runtime.Sources;
using DMI.Xenoarch.SpaceFlight;
using UnityEngine;

namespace DMI.Xenoarch.Integrations.Digger
{
    /// <summary>Wires Tony's Moon landing patches to DiggerMasterRuntime without the Runtime assembly referencing Digger.</summary>
    public static class TonysMoonDiggerBinder
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Bind()
        {
            TonysMoonDiggerHook.Attach = Attach;
            TonysMoonDiggerHook.Persist = Persist;
        }

        static void Attach(Terrain terrain, string key)
        {
            if (terrain == null || TonysMoonDiggerHook.Suppressed) return;
            var master = Object.FindAnyObjectByType<DiggerMasterRuntime>();
            if (master == null)
            {
                Debug.LogWarning("[Xenoarch] Tony's Moon: no DiggerMasterRuntime in a loaded scene. Digging on this patch is disabled.");
                return;
            }
            string prefix = Path.Combine(Application.persistentDataPath, "Digger", key ?? "tonys_moon");
            master.SetPersistenceDataPathPrefix(prefix);
            master.enablePersistence = true;
            master.SetupRuntimeTerrain(terrain, key);
            var surface = terrain.GetComponent<DiggerExcavationSurface>();
            if (surface == null) surface = terrain.gameObject.AddComponent<DiggerExcavationSurface>();
        }

        static void Persist()
        {
            if (TonysMoonDiggerHook.Suppressed) return;
            var master = Object.FindAnyObjectByType<DiggerMasterRuntime>();
            try { master?.PersistAll(); }
            catch (System.Exception e) { Debug.LogWarning("[Xenoarch] Tony's Moon: PersistAll failed: " + e.Message); }
        }
    }
}
