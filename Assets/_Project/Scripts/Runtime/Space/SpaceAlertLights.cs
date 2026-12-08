using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Runtime emission on the two ship meshes named "Alert Light": white when stopped, blue during
    /// ion acceleration, yellow in sublight, red in FTL. Uses a MaterialPropertyBlock plus an instanced
    /// material so the prefab / scene assets are never dirtied.
    /// </summary>
    [DefaultExecutionOrder(200)]
    public sealed class SpaceAlertLights : MonoBehaviour
    {
        const string LightName = "Alert Light";
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        const string EmissionKw = "_EMISSION";

        Renderer[] _renderers = System.Array.Empty<Renderer>();
        MaterialPropertyBlock _block;
        Color _last;
        float _findAt;
        bool _instanced;
        bool _scanned;        // t1218u: scan the loaded scenes once, then only after a scene load/unload
        bool _sceneDirty;

        void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneChanged;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneChanged;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
        }

        void OnSceneChanged(Scene s, LoadSceneMode m) => _sceneDirty = true;
        void OnSceneUnloaded(Scene s) => _sceneDirty = true;

        bool AllAlive()
        {
            for (int i = 0; i < _renderers.Length; i++) if (_renderers[i] == null) return false;
            return _renderers.Length > 0;
        }

        void LateUpdate()
        {
            // t1218u: the old code re-walked every transform of every loaded scene every 2 s (t.name allocates per
            // transform, ~1.9 MB / 37k allocs and ~215 ms per rescan) and reset the instancing, so it also re-instanced
            // the alert-light materials every 2 s. Now: one scan, rescanned only when a scene loads/unloads or a cached
            // renderer is gone (and no more often than every 2 s while nothing is found).
            if (!_scanned || _sceneDirty || (!AllAlive() && Time.unscaledTime >= _findAt)) FindLights();
            if (_renderers.Length == 0) return;
            var s = SpaceFlightSettings.Active;
            var lights = s != null ? s.alertLights : null;
            Color col = lights != null ? lights.stopped : Color.white;
            float intensity = lights != null ? lights.stoppedIntensity : 1.2f;

            var d = SpaceFlightDirector.Instance;
            var p = d != null ? d.Pilot : null;
            var seq = DMI.Xenoarch.Ship.ShipFtlSequence.Active;
            bool ftl = (seq != null && seq.Running) || (d != null && (d.Drive == SpaceDrive.Ftl || d.Mode == SpaceFlightMode.FtlSpool || d.Mode == SpaceFlightMode.FtlJump));
            if (ftl)
            {
                col = lights != null ? lights.ftl : new Color(1f, 0.12f, 0.08f);
                intensity = lights != null ? lights.ftlIntensity : 4f;
            }
            else if (p != null && (p.SublightEngaged || p.SublightLevel > 0.02f || d.Drive == SpaceDrive.Sublight || d.Mode == SpaceFlightMode.SublightCruise))
            {
                col = lights != null ? lights.sublight : new Color(1f, 0.82f, 0.15f);
                intensity = lights != null ? lights.sublightIntensity : 3f;
            }
            else if (p != null && p.Controlling && (p.Boost > 0.05f || p.Thrust.sqrMagnitude > 0.0025f))
            {
                col = lights != null ? lights.ionAccel : new Color(0.15f, 0.45f, 1f);
                intensity = lights != null ? lights.ionIntensity : 2.5f;
            }

            var hdr = col * intensity;
            var dlt = hdr - _last;
            if (dlt.r*dlt.r + dlt.g*dlt.g + dlt.b*dlt.b + dlt.a*dlt.a < 0.0001f && _instanced) return;
            _last = hdr;
            if (_block == null) _block = new MaterialPropertyBlock();
            EnsureInstanced();
            _block.SetColor(EmissionId, hdr);
            for (int i = 0; i < _renderers.Length; i++)
            {
                var r = _renderers[i];
                if (r == null) continue;
                r.SetPropertyBlock(_block);
            }
        }

        void EnsureInstanced()
        {
            if (_instanced) return;
            _instanced = true;
            for (int i = 0; i < _renderers.Length; i++)
            {
                var r = _renderers[i];
                if (r == null) continue;
                var mats = r.materials; // runtime instances; do not write back to the prefab
                for (int m = 0; m < mats.Length; m++)
                {
                    var mat = mats[m];
                    if (mat == null) continue;
                    mat.EnableKeyword(EmissionKw);
                    if (mat.HasProperty(EmissionMapId) && mat.GetTexture(EmissionMapId) == null)
                        mat.SetTexture(EmissionMapId, Texture2D.whiteTexture);
                    mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                }
                r.materials = mats;
            }
        }

        void FindLights()
        {
            _findAt = Time.unscaledTime + 2f;
            _scanned = true;
            _sceneDirty = false;
            var prev = _renderers;
            var found = new System.Collections.Generic.List<Renderer>(2);
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.IsValid() || !scene.isLoaded) continue;
                var roots = scene.GetRootGameObjects();
                for (int i = 0; i < roots.Length; i++) Walk(roots[i].transform, found);
            }
            var arr = found.ToArray();
            bool same = arr.Length == prev.Length;
            if (same) for (int i = 0; i < arr.Length; i++) if (arr[i] != prev[i]) { same = false; break; }
            _renderers = arr;
            if (same) return;   // same lights: keep the instanced materials and the last colour (no re-instancing)
            _instanced = false;
            _last = new Color(-1f, -1f, -1f, 0f);
        }

        static void Walk(Transform t, System.Collections.Generic.List<Renderer> found)
        {
            if (IsAlertLight(t.name))
            {
                var rs = t.GetComponents<Renderer>();
                for (int i = 0; i < rs.Length; i++)
                    if (rs[i] != null && !found.Contains(rs[i])) found.Add(rs[i]);
            }
            for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), found);
        }

        static bool IsAlertLight(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (name == LightName) return true;
            return name.StartsWith(LightName, System.StringComparison.OrdinalIgnoreCase)
                   || string.Equals(name.Trim(), LightName, System.StringComparison.OrdinalIgnoreCase);
        }
    }
}
