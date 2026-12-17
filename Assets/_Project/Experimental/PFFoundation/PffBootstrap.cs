// PFFoundation bootstrap: input-module fix, SGT GPU-driven-rendering opt-out (guard), safety net for Xenoarch auto-objects
// (XenoarchBootGate should leave none), and one-at-a-time native feature toggles for measurements (-pff-set k=v,...).
using System.Collections.Generic;
using System.Reflection;
using SpaceGraphicsToolkit.Cloud;
using SpaceGraphicsToolkit.Gravity;
using SpaceGraphicsToolkit.Landscape;
using SpaceGraphicsToolkit.Ocean;
using SpaceGraphicsToolkit.Sky;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [DefaultExecutionOrder(-1000)]
    public sealed class PffBootstrap : MonoBehaviour
    {
        [Header("Native components missing from some PF scenes (one at a time is measured with -pff-set)")]
        public bool addCollider;
        public bool addGravity;
        public float colliderMinTriangle = 0.5f; // Alythar Surface value

        public static bool GpuGuard = true;
        public static int GuardTouched, LegacyModules, SafetyNetDisabled;
        public static string SafetyNetNames = "", Applied = "";
        static PropertyInfo _gpuProp;
        readonly List<MeshRenderer> _scratch = new List<MeshRenderer>(512);
        float _next;
        SgtSphereLandscape _land;
        readonly List<KeyValuePair<ScriptableRendererFeature, bool>> _featureRestore = new List<KeyValuePair<ScriptableRendererFeature, bool>>();
        object _grdRestore; PropertyInfo _grdProp; Object _grdAsset;

        void Awake()
        {
            foreach (var m in FindObjectsByType<StandaloneInputModule>(FindObjectsInactive.Include))
            { var go = m.gameObject; Destroy(m); if (go.GetComponent<InputSystemUIInputModule>() == null) go.AddComponent<InputSystemUIInputModule>().AssignDefaultActions(); LegacyModules++; }
            GpuGuard = PffArgs.Get("set.guard", "1") != "0";
            var vs = PffArgs.Get("set.vsync"); if (vs != null) QualitySettings.vSyncCount = vs == "1" ? 1 : 0;
            if (PffArgs.Get("set.vsync", "0") == "0") Application.targetFrameRate = -1;
            var grd = PffArgs.Get("set.grd");
            if (grd != null) SetGrd(grd != "0");
            var feats = PffArgs.Get("set.features"); // e.g. ScreenSpaceAmbientOcclusion:0|XenoarchGlassSSRFeature:0
            if (feats != null) foreach (var f in feats.Split('|')) { var p = f.Split(':'); if (p.Length == 2) SetFeature(p[0], p[1] != "0"); }
        }

        void SetGrd(bool on)
        {
            var rp = GraphicsSettings.currentRenderPipeline; if (rp == null) return;
            _grdProp = rp.GetType().GetProperty("gpuResidentDrawerMode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_grdProp == null || !_grdProp.CanWrite) { Applied += "grd:unsupported "; return; }
            _grdAsset = rp; _grdRestore = _grdProp.GetValue(rp);
            var t = _grdProp.PropertyType; _grdProp.SetValue(rp, System.Enum.ToObject(t, on ? 1 : 0));
            Applied += "grd=" + _grdProp.GetValue(rp) + " ";
        }

        void SetFeature(string typeName, bool on)
        {
            var rp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset; if (rp == null) return;
            var fi = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", BindingFlags.Instance | BindingFlags.NonPublic);
            var list = fi != null ? fi.GetValue(rp) as ScriptableRendererData[] : null; if (list == null) return;
            foreach (var d in list) if (d != null) foreach (var f in d.rendererFeatures)
                        if (f != null && f.GetType().Name.Contains(typeName)) { _featureRestore.Add(new KeyValuePair<ScriptableRendererFeature, bool>(f, f.isActive)); f.SetActive(on); Applied += f.GetType().Name + "=" + on + " "; }
        }

        void OnDestroy()
        {
            foreach (var kv in _featureRestore) if (kv.Key != null) kv.Key.SetActive(kv.Value); // matters in the Editor (assets persist)
            if (_grdProp != null && _grdAsset != null) _grdProp.SetValue(_grdAsset, _grdRestore);
        }

        void Start()
        {
            // Safety net: the gate should already have stopped every Xenoarch auto-spawn in PFFoundation scenes.
            var sb = new System.Text.StringBuilder(); var seen = new HashSet<GameObject>();
            foreach (var mb in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
            {
                if (mb == null) continue; var ns = mb.GetType().Namespace;
                if (ns == null || !ns.StartsWith("DMI.Xenoarch") || ns.StartsWith("DMI.Xenoarch.Experimental.PFFoundation")) continue;
                var go = mb.gameObject; if (!go.scene.IsValid() || !seen.Add(go)) continue;
                sb.Append(go.name).Append(" (").Append(mb.GetType().Name).Append("); "); go.SetActive(false); SafetyNetDisabled++;
            }
            SafetyNetNames = sb.ToString();
            Debug.Log("[PFF] gate suppressed " + DMI.Xenoarch.Core.XenoarchBootGate.SuppressedCount + " auto-spawns; safety net disabled " + SafetyNetDisabled + " " + SafetyNetNames);

            _land = FindAnyObjectByType<SgtSphereLandscape>();
            ApplyNative();
        }

        static string S(string k) => PffArgs.Get("set." + k);
        static bool On(string k, bool def) { var v = S(k); return v == null ? def : v != "0"; }

        void ApplyNative()
        {
            if (_land == null) return;
            float v;
            if (float.TryParse(S("detail") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) _land.Detail = v;
            if (float.TryParse(S("lodBudget") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) _land.LodBudget = v;
            if (float.TryParse(S("lodSteps") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) _land.LodSteps = (int)v;
            if (float.TryParse(S("minTri") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) _land.MinimumTriangleSize = v;
            if (float.TryParse(S("boost") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) _land.BoostMultiplier = v;
            float cmt = PffArgs.F("set.colliderMinTri", colliderMinTriangle);

            var existing = _land.GetComponentInChildren<SgtLandscapeCollider>(true);
            bool wantCollider = On("collider", existing != null || addCollider);
            if (existing != null) { if (existing.enabled && PffArgs.Get("set.colliderMinTri") != null) existing.enabled = false; existing.MinimumTriangleSize = cmt; existing.enabled = wantCollider; }
            else if (wantCollider)
            {
                // SgtLandscapeCollider has [RequireComponent(typeof(SgtLandscape))]: it must sit on the landscape GameObject itself (a child GameObject fails: SgtLandscape is abstract).
                var c = _land.gameObject.AddComponent<SgtLandscapeCollider>(); c.enabled = false; c.MinimumTriangleSize = cmt; c.enabled = true; existing = c;
            }
            var grav = _land.GetComponentInChildren<SgtGravitySphere>(true); if (grav == null) grav = FindAnyObjectByType<SgtGravitySphere>(FindObjectsInactive.Include); // Alythar keeps its gravity sphere on another GameObject
            bool wantGrav = On("gravity", grav != null || addGravity);
            if (grav != null) grav.enabled = wantGrav; else if (wantGrav) _land.gameObject.AddComponent<SgtGravitySphere>();

            if (S("clouds") != null) foreach (var c in FindObjectsByType<SgtCloud>(FindObjectsInactive.Include)) c.gameObject.SetActive(On("clouds", true));
            if (S("weather") != null)
            {
                bool w = On("weather", true);
                foreach (var c in FindObjectsByType<SgtCloudPrecipitation>(FindObjectsInactive.Include)) c.enabled = w;
                foreach (var c in FindObjectsByType<SgtCloudLightning>(FindObjectsInactive.Include)) c.enabled = w;
                foreach (var c in FindObjectsByType<SgtCloudSound>(FindObjectsInactive.Include)) c.enabled = w;
            }
            if (S("ocean") != null) foreach (var c in FindObjectsByType<SgtOcean>(FindObjectsInactive.Include)) c.gameObject.SetActive(On("ocean", true));
            if (S("sky") != null) foreach (var c in FindObjectsByType<SgtSky>(FindObjectsInactive.Include)) c.enabled = On("sky", true);
            if (S("spawners") != null)
            {
                bool w = On("spawners", true);
                foreach (var c in FindObjectsByType<SgtLandscapeStaticSpawner>(FindObjectsInactive.Include)) c.enabled = w;
                foreach (var c in FindObjectsByType<SgtLandscapePrefabSpawner>(FindObjectsInactive.Include)) c.enabled = w;
            }
            if (S("terrainShadows") != null) _land.CastShadows = On("terrainShadows", true);
            if (S("shadows") != null)
            {
                var sun = RenderSettings.sun; if (sun == null) foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.type == LightType.Directional) { sun = l; break; }
                if (sun != null) sun.shadows = On("shadows", false) ? LightShadows.Soft : LightShadows.None;
                float sd; if (float.TryParse(S("shadowDistance") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sd))
                { var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset; if (urp != null) urp.shadowDistance = sd; }
            }
            Applied += "landscape detail=" + _land.Detail + " lodBudget=" + _land.LodBudget + " lodSteps=" + _land.LodSteps + " minTri=" + _land.MinimumTriangleSize +
                       " collider=" + wantCollider + " gravity=" + wantGrav + " radius=" + _land.Radius;
            Debug.Log("[PFF] applied: " + Applied + " | args: " + PffArgs.All());
        }

        void Update()
        {
            if (!GpuGuard || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.5f;
            if (_land == null) return;
            if (_gpuProp == null) _gpuProp = typeof(MeshRenderer).GetProperty("allowGPUDrivenRendering", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) ?? typeof(Renderer).GetProperty("allowGPUDrivenRendering", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_gpuProp == null) return;
            _scratch.Clear(); _land.GetComponentsInChildren(true, _scratch);
            foreach (var r in _scratch) if (r != null && (bool)_gpuProp.GetValue(r, null)) { _gpuProp.SetValue(r, false, null); GuardTouched++; }
        }
    }
}
