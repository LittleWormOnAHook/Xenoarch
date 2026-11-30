#if UNITY_EDITOR
using System.IO;
using System.Text;
using DMI.Xenoarch.SpaceFlight;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Editor-only Tony's Moon review stills. Does not enter Play, does not save any scene, and does not move
    /// objects in an open scene. Trigger: Temp/xenoarch_tonys_moon_preview.trig. Output: Temp/tonys_moon_review/.
    /// </summary>
    [InitializeOnLoad]
    public static class XenoarchTonysMoonPreview
    {
        public const string Trigger = "Temp/xenoarch_tonys_moon_preview.trig";
        public const string LogFile = "Logs/xenoarch_tonys_moon_preview.txt";
        public const string OutDir = "Temp/tonys_moon_review";

        static double _next;

        static XenoarchTonysMoonPreview() => EditorApplication.update += Tick;

        static void Tick()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 0.5;
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (!File.Exists(Trigger)) return;
            File.Delete(Trigger);
            Run();
        }

        [MenuItem("Tools/Xenoarch/Tony's Moon/Capture review stills (editor, no Play)")]
        public static void MenuRun() => Run();

        public static void Run()
        {
            var log = new StringBuilder();
            log.AppendLine("Tony's Moon preview " + System.DateTime.Now.ToString("o"));
            log.AppendLine("Editor only: no Play, no scene saves, no moved scene objects.");
            Directory.CreateDirectory(OutDir);
            try
            {
                CaptureDistance(log);
                CaptureCurvature(log);
                CaptureEntryHaze(log);
                CaptureFirstPerson(log);
                CaptureThirdPerson(log);
                log.AppendLine("DONE");
                Flush(log, true);
            }
            catch (System.Exception e)
            {
                log.AppendLine("ERROR " + e);
                Flush(log, false);
            }
        }

        static void CaptureDistance(StringBuilder log)
        {
            // Far impostor: 5.6 km visual radius (280 km * planetScale 0.02). Camera ~90 km out so the moon is small.
            float radius = 5600f;
            var p = NewPreview(60f, 400000f);
            try
            {
                var moon = AddMoon(p, radius, 72, new Color(0.72f, 0.62f, 0.52f), bakedUnlit: true, lightDir: new Vector3(-0.35f, 0.25f, 0.9f));
                var cam = new Vector3(0f, 0f, -radius * 10f);
                p.camera.transform.position = cam;
                p.camera.transform.LookAt(Vector3.zero);
                p.camera.aspect = 1920f / 1080f;
                Save(p, "01_distance_approach.png", log, "Far/cheap small Tony's Moon (5.6 km visual radius) from 56 km, as if approaching from space.");
                Object.DestroyImmediate(moon);
            }
            finally
            {
                p.Cleanup();
            }
        }

        static void CaptureCurvature(StringBuilder log)
        {
            float radius = 280000f;
            var p = NewPreview(70f, 400000f);
            try
            {
                var moon = AddMoon(p, radius, 384, new Color(0.72f, 0.62f, 0.52f), bakedUnlit: false);
                float alt = 4000f;
                var cam = new Vector3(0f, radius + alt, 0f);
                var look = cam + new Vector3(0f, -900f, 14000f);
                p.camera.transform.position = cam;
                p.camera.transform.LookAt(look, cam.normalized);
                Save(p, "02_closeup_curvature.png", log, "Large close-up Tony's Moon (280 km flight radius) from 4 km altitude, showing curvature.");
                Object.DestroyImmediate(moon);
            }
            finally
            {
                p.Cleanup();
            }
        }

        static void CaptureEntryHaze(StringBuilder log)
        {
            // Apparent size of the 280 km close-up at the 5-radius approach shell (1,400 km): same angle as a 16 km sphere at 80 km.
            // The dust/haze is an editor composite of TonysMoonEntryFx / AirlessLight at mid-pass peak — not a Play capture.
            // The runtime veil is a Screen Space Overlay canvas plus a URP vignette, so it only exists while playing.
            float radius = 16000f;
            var p = NewPreview(70f, 400000f);
            try
            {
                var moon = AddMoon(p, radius, 384, new Color(0.72f, 0.62f, 0.52f), bakedUnlit: true, lightDir: new Vector3(-0.35f, 0.25f, 0.9f));
                p.camera.transform.position = new Vector3(0f, 0f, -80000f);
                p.camera.transform.LookAt(Vector3.zero);
                p.camera.aspect = 1920f / 1080f;
                var look = AtmosphereEntryCatalog.AirlessLight;
                var tex = Render(p);
                CompositeVeil(tex, look, 1f);
                SaveTex(tex, "03_atmosphere_entry_haze.png", log,
                    "EDITOR COMPOSITE (not Play): mid-swap view of the large close-up at the approach-shell apparent size, with the AirlessLight veil color/alpha and vignette at peak. The real effect is a runtime overlay and cannot be captured without Play.");
                Object.DestroyImmediate(moon);
            }
            finally
            {
                p.Cleanup();
            }
        }

        static void CaptureFirstPerson(StringBuilder log)
        {
            log.AppendLine("SKIP 04_first_person_cockpit.png: the 1P cockpit lives in Ship_Starter.unity and is not a prefab. This preview does not open or save that scene, so a real cockpit-looking-out still cannot be rendered editor-side.");
        }

        static void CaptureThirdPerson(StringBuilder log)
        {
            var settings = AssetDatabase.LoadAssetAtPath<SpaceFlightSettings>("Assets/_Project/Resources/Space/SpaceFlightSettings.asset");
            var prefab = settings != null ? settings.cameras.thirdPersonShipPrefab : null;
            if (prefab == null)
            {
                log.AppendLine("SKIP 05_third_person_ship.png: thirdPersonShipPrefab is not assigned on SpaceFlightSettings.");
                return;
            }
            float radius = 280000f;
            var p = NewPreview(65f, 400000f);
            try
            {
                var moon = AddMoon(p, radius, 384, new Color(0.72f, 0.62f, 0.52f), bakedUnlit: false);
                float alt = 8000f;
                var shipPos = new Vector3(0f, radius + alt, 0f);
                var ship = Object.Instantiate(prefab);
                ship.name = "Tony's Moon preview ship (temp)";
                ship.hideFlags = HideFlags.HideAndDontSave;
                ship.transform.position = shipPos;
                var lookFwd = Vector3.forward;
                ship.transform.rotation = Quaternion.LookRotation(lookFwd, shipPos.normalized);
                p.AddSingleGO(ship);
                var back = -lookFwd * 220f + shipPos.normalized * 40f;
                p.camera.transform.position = shipPos + back;
                p.camera.transform.LookAt(shipPos + lookFwd * 80f, shipPos.normalized);
                Save(p, "05_third_person_ship.png", log, "Third-person: visual copy of the 3P ship prefab near the large close-up Tony's Moon (8 km altitude). Prefab was not modified.");
                Object.DestroyImmediate(ship);
                Object.DestroyImmediate(moon);
            }
            finally
            {
                p.Cleanup();
            }
        }

        static PreviewRenderUtility NewPreview(float fov, float far)
        {
            var p = new PreviewRenderUtility();
            p.camera.fieldOfView = fov;
            p.camera.nearClipPlane = 0.3f;
            p.camera.farClipPlane = far;
            p.camera.clearFlags = CameraClearFlags.SolidColor;
            p.camera.backgroundColor = new Color(0.015f, 0.016f, 0.03f, 1f);
            p.camera.allowHDR = true;
            p.camera.allowMSAA = true;
            p.lights[0].enabled = true;
            p.lights[0].intensity = 1.6f;
            p.lights[0].color = new Color(1f, 0.96f, 0.88f);
            p.ambientColor = new Color(0.12f, 0.12f, 0.14f);
            return p;
        }

        static GameObject AddMoon(PreviewRenderUtility p, float radius, int segments, Color color, bool bakedUnlit = true, Vector3? lightDir = null)
        {
            var go = new GameObject("Tony's Moon preview");
            go.hideFlags = HideFlags.HideAndDontSave;
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = SpacePlanetMesh.Get(segments);
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = bakedUnlit
                ? MakeMoonMaterial(color, lightDir ?? new Vector3(-0.35f, 0.25f, 0.9f))
                : MakeLitMoonMaterial(color);
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            go.transform.localScale = Vector3.one * (radius * 2f);
            p.AddSingleGO(go);
            return go;
        }

        static Material MakeLitMoonMaterial(Color albedo)
        {
            var sh = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
            var mat = new Material(sh);
            mat.hideFlags = HideFlags.HideAndDontSave;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", albedo);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", albedo);
            mat.color = albedo;
            if (mat.HasProperty("_EmissionColor"))
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", albedo * 0.35f);
            }
            return mat;
        }

        static Material MakeMoonMaterial(Color albedo, Vector3 light)
        {
            var sh = Shader.Find("Unlit/Texture")
                     ?? Shader.Find("Universal Render Pipeline/Unlit")
                     ?? Shader.Find("Unlit/Color")
                     ?? Shader.Find("Sprites/Default");
            var mat = new Material(sh);
            mat.hideFlags = HideFlags.HideAndDontSave;
            var tex = MakeMoonShadeTex(albedo, light);
            if (mat.HasProperty("_MainTex")) mat.mainTexture = tex;
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            mat.color = Color.white;
            return mat;
        }

        static Texture2D MakeMoonShadeTex(Color albedo, Vector3 light)
        {
            const int size = 512;
            var tex = new Texture2D(size, size, TextureFormat.RGB24, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            light = light.normalized;
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float v = 1f - (y + 0.5f) / size;
                float lat = (v - 0.5f) * Mathf.PI;
                float cy = Mathf.Sin(lat);
                float cr = Mathf.Cos(lat);
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    float lon = (u - 0.5f) * 2f * Mathf.PI;
                    var n = new Vector3(cr * Mathf.Cos(lon), cy, cr * Mathf.Sin(lon));
                    float ndl = Mathf.Clamp01(Vector3.Dot(n, light));
                    float shade = 0.06f + 0.94f * ndl;
                    float grain = 0.92f + 0.08f * Mathf.PerlinNoise(u * 18f, v * 9f);
                    px[y * size + x] = new Color(albedo.r * shade * grain, albedo.g * shade * grain, albedo.b * shade * grain, 1f);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        static Texture2D Render(PreviewRenderUtility p)
        {
            var rect = new Rect(0, 0, 1920, 1080);
            p.BeginPreview(rect, GUIStyle.none);
            p.Render(true);
            var tex = p.EndPreview() as Texture2D;
            if (tex == null)
            {
                // EndPreview may return a RenderTexture in some versions.
                var rt = RenderTexture.active;
                // Fallback: blit from camera target
            }
            var outTex = new Texture2D(1920, 1080, TextureFormat.RGBA32, false);
            RenderTexture captured = null;
            if (tex != null)
            {
                var tmp = RenderTexture.GetTemporary(1920, 1080, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(tex, tmp);
                captured = tmp;
            }
            else if (p.camera.targetTexture != null)
            {
                captured = p.camera.targetTexture;
            }
            if (captured != null)
            {
                var prev = RenderTexture.active;
                RenderTexture.active = captured;
                outTex.ReadPixels(new Rect(0, 0, 1920, 1080), 0, 0, false);
                outTex.Apply(false, false);
                RenderTexture.active = prev;
                if (captured != p.camera.targetTexture) RenderTexture.ReleaseTemporary(captured);
            }
            return outTex;
        }

        static void CompositeVeil(Texture2D tex, AtmosphereEntryLook look, float amount)
        {
            if (tex == null) return;
            var px = tex.GetPixels();
            float a = Mathf.Clamp01(amount * look.veilAlpha);
            var v = look.veilColor;
            // Soft center-weighted veil plus a mild edge darkening to stand in for the runtime URP vignette.
            int w = tex.width, h = tex.height;
            for (int i = 0; i < px.Length; i++)
            {
                int x = i % w, y = i / w;
                float nx = (x / (float)(w - 1) - 0.5f) * 2f;
                float ny = (y / (float)(h - 1) - 0.5f) * 2f;
                float r2 = nx * nx + ny * ny;
                float vig = Mathf.Clamp01(1f - r2 * look.vignetteIntensity);
                var c = px[i];
                c.r = Mathf.Lerp(c.r, v.r, a * 0.85f) * Mathf.Lerp(1f, vig, 0.65f);
                c.g = Mathf.Lerp(c.g, v.g, a * 0.85f) * Mathf.Lerp(1f, vig, 0.65f);
                c.b = Mathf.Lerp(c.b, v.b, a * 0.85f) * Mathf.Lerp(1f, vig, 0.65f);
                px[i] = c;
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
        }

        static void Save(PreviewRenderUtility p, string file, StringBuilder log, string note)
        {
            var tex = Render(p);
            SaveTex(tex, file, log, note);
        }

        static void SaveTex(Texture2D tex, string file, StringBuilder log, string note)
        {
            if (tex == null)
            {
                log.AppendLine("FAIL " + file + ": render produced no pixels. " + note);
                return;
            }
            string path = Path.Combine(OutDir, file).Replace('\\', '/');
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            log.AppendLine("OK " + path + " — " + note);
        }

        static void Flush(StringBuilder log, bool ok)
        {
            log.AppendLine(ok ? "RESULT=OK" : "RESULT=FAIL");
            Directory.CreateDirectory("Logs");
            File.WriteAllText(LogFile, log.ToString());
            Debug.Log("[Xenoarch] Tony's Moon preview " + (ok ? "OK" : "FAIL") + " (" + LogFile + ")");
        }
    }
}
#endif
