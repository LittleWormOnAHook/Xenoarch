// Planet Forge native demo copy - runtime compatibility shim (Priority Zero, 2026-12-14).
// Lives only in Assets/_Project/Experimental/PlanetForgeNativeDemo/. Delete that folder to revert everything.
// 1) The CW demo prefab ships a legacy StandaloneInputModule. This project uses the new Input System only
//    (activeInputHandler = 1), so in a player build that module throws every frame. CwDemo only upgrades it in the Editor.
//    We swap it for InputSystemUIInputModule at runtime.
// 3) Xenoarch auto-bootstrappers (RuntimeInitializeOnLoadMethod) are disabled at Start so no Xenoarch system runs in the demo.
// 2) GPU Resident Drawer is enabled in the PC URP asset. Xenoarch already found SGT Landscape renderers throw
//    BatchDrawCommand errors under it, so we opt landscape MeshRenderers out (same approach as TonysMoonPlanetForgeBinder).
//    Toggle with G to compare. Whether the errors appear without this is UNTESTED here.
using System.Collections.Generic;
using System.Reflection;
using SpaceGraphicsToolkit.Landscape;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;

namespace DMI.Xenoarch.Experimental.PlanetForgeNativeDemo
{
    [DefaultExecutionOrder(-1000)]
    public sealed class PfDemoBootstrap : MonoBehaviour
    {
        public static bool GpuGuardEnabled = true;
        public static int GpuGuardRenderersTouched;
        public static int LegacyModulesReplaced;
        public static int XenoarchAutoObjectsDisabled;
        public static string XenoarchAutoObjectNames = "";
        public bool disableXenoarchAutoSystems = true;

        float _next;
        PropertyInfo _prop;
        bool _resolved;
        readonly List<MeshRenderer> _scratch = new List<MeshRenderer>(256);
        SgtLandscape _landscape;

        void Awake()
        {
            // Replace legacy input module(s).
            var legacy = FindObjectsByType<StandaloneInputModule>(FindObjectsInactive.Include);
            for (int i = 0; i < legacy.Length; i++)
            {
                var go = legacy[i].gameObject;
                Destroy(legacy[i]);
                if (go.GetComponent<InputSystemUIInputModule>() == null)
                {
                    var m = go.AddComponent<InputSystemUIInputModule>();
                    m.AssignDefaultActions();
                }
                LegacyModulesReplaced++;
            }
        }

        void Start()
        {
            // 3) The project has many [RuntimeInitializeOnLoadMethod] bootstrappers (XenoarchRuntime, music director, player tools,
            //    benchmark harness, terrain hitch probe, voxel dig host...) that spawn DontDestroyOnLoad objects in ANY scene, including
            //    this one and a build of it. This demo must contain no Xenoarch systems, so disable any such object before its first Update.
            if (!disableXenoarchAutoSystems) return;
            var all = Resources.FindObjectsOfTypeAll<MonoBehaviour>();
            var names = new System.Text.StringBuilder();
            var seen = new HashSet<GameObject>();
            for (int i = 0; i < all.Length; i++)
            {
                var mb = all[i];
                if (mb == null) continue;
                var t = mb.GetType();
                if (t.Namespace == null || !t.Namespace.StartsWith("DMI.Xenoarch") || t.Namespace.StartsWith("DMI.Xenoarch.Experimental.PlanetForgeNativeDemo")) continue;
                var go = mb.gameObject;
                if (!go.scene.IsValid()) continue; // prefab / asset, not a live object
                if (!seen.Add(go)) continue;
                names.Append(go.name).Append(" (").Append(t.Name).Append("); ");
                go.SetActive(false);
                XenoarchAutoObjectsDisabled++;
            }
            XenoarchAutoObjectNames = names.ToString();
            if (XenoarchAutoObjectsDisabled > 0) Debug.Log("[PFDemo] Disabled " + XenoarchAutoObjectsDisabled + " auto-spawned Xenoarch object(s): " + XenoarchAutoObjectNames);
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.gKey.wasPressedThisFrame)
            {
                GpuGuardEnabled = !GpuGuardEnabled;
                Debug.Log("[PFDemo] GPU-driven-rendering guard " + (GpuGuardEnabled ? "ON" : "OFF (new renderers only; already opted-out ones stay opted-out)"));
            }
            if (!GpuGuardEnabled || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            if (_landscape == null) _landscape = FindAnyObjectByType<SgtLandscape>();
            if (_landscape == null) return;
            if (!_resolved)
            {
                const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                _prop = typeof(MeshRenderer).GetProperty("allowGPUDrivenRendering", f) ?? typeof(Renderer).GetProperty("allowGPUDrivenRendering", f);
                _resolved = true;
            }
            if (_prop == null) return;
            _scratch.Clear();
            _landscape.GetComponentsInChildren(true, _scratch);
            for (int i = 0; i < _scratch.Count; i++)
            {
                var r = _scratch[i];
                if (r == null) continue;
                if ((bool)_prop.GetValue(r, null)) { _prop.SetValue(r, false, null); GpuGuardRenderersTouched++; }
            }
        }
    }
}