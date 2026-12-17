using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Two extra helm screens, bound at runtime by object name so neither the ship scene nor the ship prefab is edited:
    /// "Screen_1" = SPEED / DRIVE (speed, active engine ION / SUB / FTL, throttle) and "Screen_2" = GALAXY / CHART
    /// (slowly rotating stylised galaxy with the authored star systems). Same technique as <see cref="CockpitFtlDisplays"/>:
    /// UITK panel to a RenderTexture on an instanced copy of the screen material (emission), never touching the vendor
    /// assets. NAV / FTL and SYSTEMS / SCAN bind to Screen_3 and Screen_4 (left = NAV, right = SYSTEMS) via <see cref="HelmScreenBinder"/>, not to these faces.
    /// Cost model: every text/value is dirty-checked (strings are only built when the displayed value changes), the speed
    /// face ticks at ~6 Hz, the galaxy face repaints at ~10 Hz, and both skip all work while the cabin is culled by
    /// <see cref="ShipPocketInterior"/> or the screen is not visible to any camera.
    /// </summary>
    public sealed class HelmAuxDisplays : MonoBehaviour
    {
        public const string SpeedScreenName = HelmScreenBinder.SpeedName;   // Screen_1
        public const string GalaxyScreenName = HelmScreenBinder.GalaxyName; // Screen_2
        public const int TexWidth = 1280;
        public const int TexHeight = 960;
        const float S = 1.6f;                 // layout is authored at 800x600 (approved mockup) and scaled to the 1280x960 texture
        const float LyPerAu = 1f / 63241f;
        const float SecondsPerYear = 31557600f;
        const float GalaxyDegPerSec = 2.5f;
        const float MaxLy = 14f;
        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");

        static readonly string[] Pct = BuildPct(false);
        static readonly string[] PctSign = BuildPct(true);
        static string[] BuildPct(bool sign)
        {
            var a = new string[101];
            for (int i = 0; i <= 100; i++) a[i] = sign ? i + "%" : i.ToString();
            return a;
        }

        public static HelmAuxDisplays Instance { get; private set; }

        public static void Ensure()
        {
            if (Instance != null) return;
            var host = new GameObject("[Helm Aux Displays]");
            SceneManager.MoveGameObjectToScene(host, SceneManager.GetActiveScene());
            host.AddComponent<HelmAuxDisplays>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Instance = null; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void HookScene()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            if (LooksLikeShip(SceneManager.GetActiveScene().name)) Ensure();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode _)
        {
            if (LooksLikeShip(scene.name)) Ensure();
        }

        static bool LooksLikeShip(string name) =>
            name == SceneNames.ShipStarter || (!string.IsNullOrEmpty(name) && name.IndexOf("Ship", System.StringComparison.OrdinalIgnoreCase) >= 0);

        // ------------------------------------------------------------------ palette (same values as CockpitFtlDisplays)
        static class K
        {
            public static readonly Color Bg = new Color(0.02f, 0.055f, 0.12f, 1f);
            public static readonly Color BgDeep = new Color(0.016f, 0.047f, 0.1f);
            public static readonly Color Section = new Color(0.03f, 0.125f, 0.227f);
            public static readonly Color BarBg = new Color(0.04f, 0.11f, 0.19f);
            public static readonly Color PillOn = new Color(0.07f, 0.27f, 0.35f);
            public static readonly Color StatusGreen = new Color(0.07f, 0.2f, 0.12f);
            public static readonly Color StatusBlue = new Color(0.07f, 0.16f, 0.23f);
            public static readonly Color Cyan = new Color(0.35f, 0.86f, 1f);
            public static readonly Color CyanMid = new Color(0.24f, 0.7f, 0.86f);
            public static readonly Color CyanDim = new Color(0.16f, 0.47f, 0.63f);
            public static readonly Color White = new Color(0.86f, 0.96f, 1f);
            public static readonly Color Yellow = new Color(1f, 0.82f, 0.27f);
            public static readonly Color Green = new Color(0.31f, 0.9f, 0.55f);
            public static readonly Color Orange = new Color(1f, 0.55f, 0.2f);
            public static readonly Color Label = new Color(0.27f, 0.59f, 0.71f);
            public static readonly Color Grid = new Color(0.07f, 0.2f, 0.31f);
        }

        sealed class Face
        {
            public MeshRenderer renderer;
            public MeshFilter filter;
            public Material original, instance;
            public RenderTexture rt;
            public ScreenMipMirror mirror;   // mipmapped copy the material samples (sparkle-free when the view sways)
            public ScreenMatte.State matte = new ScreenMatte.State();
            public PanelSettings panelSettings;
            public UIDocument doc;
            public VisualElement root;
            public bool flipU, flipV;
        }

        [Header("Console refresh (SPEED + GALAXY screens)")]
        [Tooltip("Seconds between speed-screen updates. Also refreshes at once when the screen comes into view.")]
        [Range(0.05f, 60f)] public float speedRefreshSeconds = 1f;
        [Tooltip("Seconds between galaxy-map updates (the map rotation steps at this rate). 5 s = calm, almost free.")]
        [Range(0.05f, 60f)] public float galaxyRefreshSeconds = 5f;

        [Tooltip("Live screens are pure emissive displays: no gloss, no probe reflection, no shadows. Stops lighting changes from shimmering across the picture. Untick to A/B test.")]
        public bool matteScreens = true;
        bool _matteSeen = true;

        Face _speed, _gal;
        bool _speedBuilt, _galBuilt, _speedSeen, _galSeen;
        float _nextBind, _nextSpeed, _nextGal;
        int _bindTries;

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        void OnDestroy()
        {
            Restore(_speed);
            Restore(_gal);
            if (Instance == this) Instance = null;
        }

        void Update()
        {
            if (_speed == null || _gal == null)
            {
                float now = Time.unscaledTime;
                if (now >= _nextBind && _bindTries < 40)
                {
                    _nextBind = now + 1.5f;
                    _bindTries++;
                    TryBind();
                }
            }
            float t = Time.unscaledTime;
            if (_matteSeen != matteScreens)
            {
                _matteSeen = matteScreens;
                if (_speed != null) ScreenMatte.Set(_speed.matte, _speed.instance, _speed.renderer, matteScreens);
                if (_gal != null) ScreenMatte.Set(_gal.matte, _gal.instance, _gal.renderer, matteScreens);
            }
            if (_speed != null && !_speedBuilt) TryBuildSpeed();
            if (_gal != null && !_galBuilt) TryBuildGalaxy();
            if (ShipPocketInterior.IsCulled) { _speedSeen = _galSeen = false; return; }
            bool vs = _speedBuilt && Visible(_speed), vg = _galBuilt && Visible(_gal);
            if (vs && (t >= _nextSpeed || !_speedSeen)) { _nextSpeed = t + Mathf.Max(0.05f, speedRefreshSeconds); UpdateSpeed(false); }
            if (vg && (t >= _nextGal || !_galSeen)) { _nextGal = t + Mathf.Max(0.05f, galaxyRefreshSeconds); UpdateGalaxy(false); }
            _speedSeen = vs; _galSeen = vg;
            if (_speed != null && _speed.mirror != null) _speed.mirror.Tick(Visible(_speed));
            if (_gal != null && _gal.mirror != null) _gal.mirror.Tick(Visible(_gal));
        }

        static bool Visible(Face f) => f != null && f.renderer != null && f.renderer.enabled && f.renderer.isVisible;

        // ------------------------------------------------------------------ binding
        void TryBind()
        {
            if (!HelmScreenBinder.TryResolve(out var sp, out _, out _, out var ga))
                return;
            if (_speed == null && sp != null) _speed = BindFace(sp, "Helm Speed Panel", "Helm_SpeedRT");
            if (_gal == null && ga != null) _gal = BindFace(ga, "Helm Galaxy Panel", "Helm_GalaxyRT");
        }

        Face BindFace(MeshRenderer r, string panelName, string rtName)
        {
            var f = new Face { renderer = r, filter = r.GetComponent<MeshFilter>(), original = r.sharedMaterial };
            if (f.filter == null || f.filter.sharedMesh == null) return null;

            f.rt = new RenderTexture(TexWidth, TexHeight, 0, RenderTextureFormat.ARGB32) { name = rtName, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, useMipMap = false, autoGenerateMips = false };
            f.rt.Create();
            f.mirror = ScreenMipMirror.Create(f.rt, rtName + "_Mip");

            var src = XenoarchUI.LoadPanelSettings();
            f.panelSettings = src != null ? Instantiate(src) : ScriptableObject.CreateInstance<PanelSettings>();
            f.panelSettings.targetTexture = f.rt;
            f.panelSettings.scaleMode = PanelScaleMode.ConstantPixelSize;
            f.panelSettings.scale = 1f;
            f.panelSettings.clearDepthStencil = true;
            f.panelSettings.colorClearValue = K.Bg;

            var go = new GameObject(panelName);
            go.transform.SetParent(transform, false);
            f.doc = go.AddComponent<UIDocument>();
            f.doc.panelSettings = f.panelSettings;
            f.doc.sortingOrder = 0;
            // Draw to texture only: do not let this panel map the Game view onto itself and steal clicks / hover.
            f.panelSettings.SetScreenToPanelSpaceFunction(_ => new Vector2(float.NaN, float.NaN));

            var screenShader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture");
            f.instance = screenShader != null ? new Material(screenShader) { name = "Helm live screen (runtime)" }
                : new Material(f.original) { name = f.original.name + " (Helm RT)" };
            AssignTex(f.instance, f.mirror != null ? (Texture)f.mirror.Shown : f.rt);
            if (f.instance.HasProperty(EmissionColorId))
            {
                f.instance.EnableKeyword("_EMISSION");
                f.instance.SetColor(EmissionColorId, new Color(1.4f, 1.6f, 1.8f));
                if (f.instance.HasProperty(EmissionMapId)) f.instance.SetTexture(EmissionMapId, f.mirror != null ? (Texture)f.mirror.Shown : f.rt);
            }
            DeriveUvOrientation(f.filter.sharedMesh, r.transform, ViewerHint(r.transform), out f.flipU, out f.flipV);
            ApplySt(f.instance, BaseMapId, f.flipU, f.flipV);
            if (f.instance.HasProperty(MainTexId)) ApplySt(f.instance, MainTexId, f.flipU, f.flipV);
            if (f.instance.HasProperty(EmissionMapId)) ApplySt(f.instance, EmissionMapId, f.flipU, f.flipV);
            r.sharedMaterial = f.instance;
            AtlasScreenRegion.YieldToLive(r);
            ScreenMatte.Set(f.matte, f.instance, r, matteScreens);
            r.GetComponentInParent<ConsolePower>()?.BindLiveScreen(r);
            Debug.Log($"[HelmScreen] {r.name} bound flipU={f.flipU} flipV={f.flipV}");
            return f;
        }

        static void AssignTex(Material m, Texture tex)
        {
            if (m.HasProperty(BaseMapId)) m.SetTexture(BaseMapId, tex);
            if (m.HasProperty(MainTexId)) m.SetTexture(MainTexId, tex);
        }

        static void ApplySt(Material m, int id, bool flipU, bool flipV)
        {
            m.SetTextureScale(id, new Vector2(flipU ? -1f : 1f, flipV ? -1f : 1f));
            m.SetTextureOffset(id, new Vector2(flipU ? 1f : 0f, flipV ? 1f : 0f));
        }

        static Vector3 ViewerHint(Transform screen)
        {
            var seats = FindObjectsByType<CockpitSeat>(FindObjectsInactive.Exclude);
            Transform best = null;
            float bd = float.MaxValue;
            if (seats != null)
                foreach (var s in seats)
                {
                    if (s == null) continue;
                    float d = (s.transform.position - screen.position).sqrMagnitude;
                    if (d < bd) { bd = d; best = s.transform; }
                }
            return best != null ? best.position : screen.position + screen.TransformDirection(Vector3.back);
        }

        // Same UV orientation derivation as CockpitFtlDisplays so these faces read upright and un-mirrored.
        static void DeriveUvOrientation(Mesh mesh, Transform t, Vector3 viewFrom, out bool flipU, out bool flipV)
        {
            flipU = false;
            flipV = false;
            if (mesh == null || t == null || !mesh.isReadable || mesh.vertexCount < 3) return;
            var verts = mesh.vertices;
            var uvs = mesh.uv;
            var tris = mesh.triangles;
            if (uvs == null || uvs.Length < verts.Length || tris == null || tris.Length < 3) return;

            Vector3 n = Vector3.zero, c = Vector3.zero;
            float areaSum = 0f;
            for (int i = 0; i < tris.Length; i += 3)
            {
                Vector3 a = t.TransformPoint(verts[tris[i]]);
                Vector3 b = t.TransformPoint(verts[tris[i + 1]]);
                Vector3 d = t.TransformPoint(verts[tris[i + 2]]);
                Vector3 cr = Vector3.Cross(b - a, d - a);
                float area = cr.magnitude;
                if (area < 1e-12f) continue;
                n += cr;
                c += (a + b + d) * (area / 3f);
                areaSum += area;
            }
            if (areaSum < 1e-12f) return;
            c /= areaSum;
            n.Normalize();
            if (Vector3.Dot(n, viewFrom - c) < 0f) n = -n;

            Vector3 upHint = t.root != null ? t.root.up : Vector3.up;
            Vector3 up = Vector3.ProjectOnPlane(upHint, n);
            if (up.sqrMagnitude < 1e-6f) up = Vector3.ProjectOnPlane(Vector3.up, n);
            if (up.sqrMagnitude < 1e-6f) return;
            up.Normalize();
            Vector3 right = Vector3.Cross(n, up);
            if (right.sqrMagnitude < 1e-6f) return;
            right.Normalize();

            float sumS = 0f, sumT = 0f, sumU = 0f, sumV = 0f, sumSU = 0f, sumTV = 0f;
            int count = 0;
            for (int i = 0; i < verts.Length && i < uvs.Length; i++)
            {
                Vector3 w = t.TransformPoint(verts[i]);
                float s = Vector3.Dot(w - c, right);
                float vt = Vector3.Dot(w - c, up);
                float u = uvs[i].x, v = uvs[i].y;
                sumS += s; sumT += vt; sumU += u; sumV += v;
                sumSU += s * u; sumTV += vt * v;
                count++;
            }
            if (count < 2) return;
            float inv = 1f / count;
            flipU = (sumSU * inv - (sumS * inv) * (sumU * inv)) < 0f;
            flipV = (sumTV * inv - (sumT * inv) * (sumV * inv)) < 0f;
        }

        static void Restore(Face f)
        {
            if (f == null) return;
            if (f.renderer != null) ScreenMatte.Set(f.matte, null, f.renderer, false);
            if (f.renderer != null && f.original != null) f.renderer.sharedMaterial = f.original;
            if (f.renderer != null) AtlasScreenRegion.RestoreFromLive(f.renderer);
            if (f.instance != null) Destroy(f.instance);
            if (f.mirror != null) { f.mirror.Release(); f.mirror = null; }
            if (f.rt != null) { f.rt.Release(); Destroy(f.rt); }
            if (f.panelSettings != null) Destroy(f.panelSettings);
        }

        // ------------------------------------------------------------------ UITK helpers
        static float P(float v) => v * S;

        static VisualElement Div(VisualElement parent)
        {
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            parent?.Add(e);
            return e;
        }

        static VisualElement Row(VisualElement parent, float h = -1f)
        {
            var e = Div(parent);
            e.style.flexDirection = FlexDirection.Row;
            if (h > 0f) e.style.height = h;
            return e;
        }

        static VisualElement Col(VisualElement parent)
        {
            var e = Div(parent);
            e.style.flexDirection = FlexDirection.Column;
            return e;
        }

        static Label Lbl(VisualElement parent, string text, float size, Color color, bool bold)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            l.style.color = color;
            l.style.fontSize = size;
            l.style.marginTop = l.style.marginBottom = l.style.marginLeft = l.style.marginRight = 0;
            l.style.paddingTop = l.style.paddingBottom = l.style.paddingLeft = l.style.paddingRight = 0;
            if (bold) l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.overflow = Overflow.Hidden;
            l.style.whiteSpace = WhiteSpace.NoWrap;
            parent?.Add(l);
            return l;
        }

        static void Border(VisualElement e, Color c, float w)
        {
            e.style.borderLeftColor = e.style.borderRightColor = e.style.borderTopColor = e.style.borderBottomColor = c;
            e.style.borderLeftWidth = e.style.borderRightWidth = e.style.borderTopWidth = e.style.borderBottomWidth = w;
        }

        static void Radius(VisualElement e, float r)
        {
            e.style.borderTopLeftRadius = e.style.borderTopRightRadius = e.style.borderBottomLeftRadius = e.style.borderBottomRightRadius = r;
        }

        static void Txt(Label l, string s)
        {
            if (l != null && !string.Equals(l.text, s)) l.text = s;
        }

        static void StyleRoot(VisualElement root)
        {
            XenoarchUI.FillRoot(root);
            root.pickingMode = PickingMode.Ignore;
            root.style.backgroundColor = K.Bg;
            root.style.paddingLeft = P(22); root.style.paddingRight = P(22); root.style.paddingTop = P(14); root.style.paddingBottom = P(10);
            root.style.flexDirection = FlexDirection.Column;
        }

        static void Header(VisualElement parent, string model, string role)
        {
            var row = Row(parent, P(36));
            row.style.alignItems = Align.Center;
            row.style.marginBottom = P(4);
            var left = Row(row);
            left.style.alignItems = Align.Center;
            var b = Lbl(left, "XENO", P(26), K.Cyan, true); b.style.marginRight = P(12);
            Lbl(left, model, P(18), K.White, true);
            var r = Lbl(row, role, P(22), K.Yellow, true);
            r.style.unityTextAlign = TextAnchor.MiddleRight;
            r.style.flexGrow = 1;
        }

        static Label StatusBar(VisualElement parent, Color bg, string text)
        {
            var bar = Div(parent);
            bar.style.height = P(28); bar.style.backgroundColor = bg; bar.style.marginBottom = P(8);
            bar.style.justifyContent = Justify.Center; bar.style.paddingLeft = P(12);
            return Lbl(bar, text, P(13), K.Green, false);
        }

        static Label Section(VisualElement parent, string title, string right)
        {
            var row = Row(parent, P(26));
            row.style.backgroundColor = K.Section;
            row.style.marginTop = P(2); row.style.marginBottom = P(8);
            row.style.alignItems = Align.Center;
            var accent = Div(row); accent.style.width = P(4); accent.style.height = Length.Percent(100); accent.style.backgroundColor = K.Cyan;
            var t = Lbl(row, title, P(15), K.Cyan, true); t.style.paddingLeft = P(10); t.style.flexGrow = 1;
            var r = Lbl(row, right, P(12), K.Yellow, false); r.style.paddingRight = P(10);
            return r;
        }

        // ------------------------------------------------------------------ SPEED / DRIVE face
        static readonly string[] SpeedStatus =
        {
            "STANDBY   \u00b7   DRIVE IDLE   \u00b7   BUS STABLE",
            "ION CRUISE   \u00b7   NOMINAL   \u00b7   BUS STABLE",
            "ION BOOST   \u00b7   OUTPUT HIGH   \u00b7   BUS STABLE",
            "SUBLIGHT SPOOL   \u00b7   CHARGING   \u00b7   BUS STABLE",
            "SUBLIGHT CRUISE   \u00b7   NOMINAL   \u00b7   BUS STABLE",
            "FTL SPOOL   \u00b7   CHARGING   \u00b7   BUS STABLE",
            "FTL JUMP   \u00b7   DRIVE ONLINE   \u00b7   BUS STABLE",
        };
        static readonly string[] SpeedSub =
        {
            "STANDBY", "ION CRUISE", "ION BOOST", "SUBLIGHT SPOOL", "SUBLIGHT CRUISE", "FTL SPOOL", "FTL JUMP",
        };

        Label _sStatus, _sSpeed, _sUnit, _sSub, _sHeading, _sBoost, _sThrPct;
        VisualElement _sThrFill;
        readonly VisualElement[] _pill = new VisualElement[3];
        readonly VisualElement[] _pillAcc = new VisualElement[3];
        readonly Label[] _pillLbl = new Label[3];
        readonly Label[] _capA = new Label[3];
        readonly Label[] _capB = new Label[3];
        ArcGauge _g0, _g1, _g2;
        int _sStatusIdx = -1, _sDrive = -1, _sSpeedKey = int.MinValue, _sHeadKey = int.MinValue, _sThrKey = -1, _sBoostOn = -1;

        bool TryBuildSpeed()
        {
            if (_speed.doc == null || _speed.doc.rootVisualElement == null) return false;
            var root = _speed.root = _speed.doc.rootVisualElement;
            StyleRoot(root);

            Header(root, "RD-X2  V3", "SPEED  /  DRIVE");
            _sStatus = StatusBar(root, K.StatusGreen, SpeedStatus[0]);
            Section(root, "VELOCITY", "LIVE");

            var box = Row(root, P(96));
            box.style.backgroundColor = K.BgDeep; Border(box, K.Grid, 1f); box.style.marginBottom = P(10);
            var acc = Div(box); acc.style.width = P(4); acc.style.height = Length.Percent(100); acc.style.backgroundColor = K.Cyan;
            var left = Col(box); left.style.flexGrow = 1; left.style.justifyContent = Justify.Center; left.style.paddingLeft = P(18);
            Lbl(left, "CURRENT SPEED", P(13), K.Label, false);
            var srow = Row(left); srow.style.alignItems = Align.FlexEnd;
            _sSpeed = Lbl(srow, "0", P(56), K.Cyan, true);
            var uc = Col(srow); uc.style.paddingLeft = P(16); uc.style.paddingBottom = P(10);
            _sUnit = Lbl(uc, "m/s", P(22), K.CyanMid, true);
            _sSub = Lbl(uc, SpeedSub[0], P(13), K.White, false);
            var right = Col(box); right.style.justifyContent = Justify.Center; right.style.alignItems = Align.FlexEnd; right.style.paddingRight = P(18);
            Lbl(right, "HEADING", P(12), K.Label, false);
            _sHeading = Lbl(right, "--", P(22), K.White, true);
            _sBoost = Lbl(right, "BOOST  OFF", P(13), K.Label, false);

            Section(root, "ACTIVE DRIVE", "SELECTED");
            var prow = Row(root);
            prow.style.marginBottom = P(10);
            string[] names = { "ION", "SUB", "FTL" };
            string[] capsA = { "CHEMICAL ION", "SUBLIGHT", "FASTER-THAN-LIGHT" };
            string[] capsB = { "0 \u2013 2 km/s", "in-system hop", "c  \u00b7  ly/hr" };
            for (int i = 0; i < 3; i++)
            {
                var col = Col(prow);
                col.style.flexGrow = 1; col.style.flexBasis = 0;
                if (i < 2) col.style.marginRight = P(12);
                var pill = Div(col);
                pill.style.height = P(56); pill.style.justifyContent = Justify.Center; pill.style.alignItems = Align.Center;
                Radius(pill, P(6));
                var pa = Div(pill); pa.style.position = Position.Absolute; pa.style.left = P(8); pa.style.right = P(8); pa.style.top = P(3); pa.style.height = P(3);
                pa.style.backgroundColor = i == 2 ? K.Yellow : K.Cyan;
                var pl = Lbl(pill, names[i], P(22), K.Label, false);
                var cc = Col(col); cc.style.alignItems = Align.Center; cc.style.marginTop = P(6);
                _capA[i] = Lbl(cc, capsA[i], P(11), K.Label, false);
                _capB[i] = Lbl(cc, capsB[i], P(11), K.Label, false);
                _pill[i] = pill; _pillAcc[i] = pa; _pillLbl[i] = pl;
            }

            _sThrPct = Section(root, "THROTTLE  /  OUTPUT", "0%");
            var barHost = Div(root);
            barHost.style.height = P(18); barHost.style.backgroundColor = K.BarBg; Border(barHost, K.CyanDim, 1f);
            _sThrFill = Div(barHost); _sThrFill.style.height = Length.Percent(100); _sThrFill.style.width = Length.Percent(0); _sThrFill.style.backgroundColor = K.Cyan;
            var ticks = Row(root); ticks.style.justifyContent = Justify.SpaceBetween; ticks.style.marginTop = P(3); ticks.style.marginBottom = P(6);
            Lbl(ticks, "0", P(11), K.Label, false); Lbl(ticks, "50", P(11), K.Label, false); Lbl(ticks, "100", P(11), K.Label, false);

            Section(root, "DRIVE GAUGES", "RD-X2");
            var grow = Row(root);
            _g0 = new ArcGauge("THR", K.Cyan); _g1 = new ArcGauge("FUEL", K.Green); _g2 = new ArcGauge("HEAT", K.Orange);
            grow.Add(_g0); grow.Add(_g1); grow.Add(_g2);

            _speedBuilt = true;
            UpdateSpeed(true);
            return true;
        }

        void SetDriveHighlight(int idx)
        {
            if (idx == _sDrive) return;
            _sDrive = idx;
            for (int i = 0; i < 3; i++)
            {
                bool on = i == idx;
                var col = i == 2 ? K.Yellow : K.Cyan;
                _pill[i].style.backgroundColor = on ? K.PillOn : K.BgDeep;
                Border(_pill[i], on ? col : K.Grid, on ? 2f : 1f);
                _pillLbl[i].style.color = on ? K.White : K.Label;
                _pillLbl[i].style.unityFontStyleAndWeight = on ? FontStyle.Bold : FontStyle.Normal;
                _pillAcc[i].style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
                _capA[i].style.color = on ? K.White : K.Label;
            }
        }

        void UpdateSpeed(bool force)
        {
            var d = SpaceFlightDirector.Instance;
            var p = d != null ? d.Pilot : null;
            var seq = ShipFtlSequence.Active;
            bool seqRun = seq != null && seq.Running;
            bool ftlJump = seqRun && (seq.CurrentPhase == ShipFtlSequence.Phase.Jump || seq.CurrentPhase == ShipFtlSequence.Phase.Drop);
            bool ftlSpool = seqRun && seq.CurrentPhase == ShipFtlSequence.Phase.Spool;
            bool sublight = p != null && (p.SublightEngaged || p.SublightLevel > 0.02f);
            bool parked = d == null || d.Mode == SpaceFlightMode.Parked || d.Mode == SpaceFlightMode.Docked;
            float boost = p != null ? p.Boost : 0f;
            float mps = p != null ? (p.SublightEngaged || p.SublightSpeed > 1f ? p.SublightSpeed : p.ForwardSpeed) : 0f;

            int drive, status;
            if (ftlJump) { drive = 2; status = 6; }
            else if (ftlSpool) { drive = 2; status = 5; }
            else if (sublight || (d != null && d.Drive == SpaceDrive.Sublight))
            {
                drive = 1;
                status = p != null && (p.CruiseLocked || (p.SublightCharge >= 0.99f && Mathf.Abs(mps) > 1f)) ? 4 : 3;
            }
            else
            {
                drive = 0;
                status = parked && Mathf.Abs(mps) < 0.5f ? 0 : (boost > 0.05f ? 2 : 1);
            }
            SetDriveHighlight(drive);
            if (status != _sStatusIdx)
            {
                _sStatusIdx = status;
                Txt(_sStatus, SpeedStatus[status]);
                Txt(_sSub, SpeedSub[status]);
            }

            // Speed value + unit (same units as the flight HUD: m/s, km/s, and c / ly/hr for FTL).
            if (ftlJump)
            {
                float totalLy = seq.InterstellarJump ? seq.DistanceLy : seq.DistanceAU * LyPerAu;
                float lyPerSec = totalLy / Mathf.Max(0.001f, seq.JumpDuration);
                float c = lyPerSec * SecondsPerYear;
                int key = 2000000000 - (int)Mathf.Min(c * 100f, 1.0e8f);
                if (force || key != _sSpeedKey)
                {
                    _sSpeedKey = key;
                    Txt(_sSpeed, c >= 1000f ? c.ToString("N0") : c >= 10f ? c.ToString("0.0") : c.ToString("0.00"));
                    Txt(_sUnit, "c  \u00b7  " + (lyPerSec * 3600f).ToString("0.0") + " ly/hr");
                }
            }
            else if (ftlSpool)
            {
                if (force || _sSpeedKey != int.MaxValue)
                {
                    _sSpeedKey = int.MaxValue;
                    Txt(_sSpeed, "SPOOL");
                    Txt(_sUnit, "FTL drive");
                }
            }
            else
            {
                float a = Mathf.Abs(mps);
                int key = a >= 1000f ? 1000000 + (int)(a / 100f) : (int)(a + 0.5f);
                if (mps < -0.5f) key = -key - 1;
                if (force || key != _sSpeedKey)
                {
                    _sSpeedKey = key;
                    string txt = a >= 1000f ? (a / 1000f).ToString(a >= 10000f ? "0" : "0.0") : ((int)(a + 0.5f)).ToString();
                    if (mps < -0.5f) txt = "\u2212" + txt;
                    Txt(_sSpeed, txt);
                    Txt(_sUnit, a >= 1000f ? "km/s" : "m/s");
                }
            }

            // Heading.
            if (d != null && d.Origin != null)
            {
                var fwd = d.Origin.FocusRotation * Vector3.forward;
                float deg = Mathf.Repeat(Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg, 360f);
                int hk = (int)(deg * 10f);
                if (force || hk != _sHeadKey)
                {
                    _sHeadKey = hk;
                    Txt(_sHeading, deg.ToString("000.0") + "\u00b0");
                }
            }
            else if (_sHeadKey != -1)
            {
                _sHeadKey = -1;
                Txt(_sHeading, "--");
            }

            // Boost flag.
            int boostOn = boost > 0.05f ? 1 : 0;
            if (boostOn != _sBoostOn)
            {
                _sBoostOn = boostOn;
                Txt(_sBoost, boostOn == 1 ? "BOOST  ON" : "BOOST  OFF");
                _sBoost.style.color = boostOn == 1 ? K.Yellow : K.Label;
            }

            // Throttle / output.
            float thr = p != null ? Mathf.Clamp01(Mathf.Abs(p.Thrust.z)) : 0f;
            if (boost > 0.05f) thr = Mathf.Max(thr, boost);
            if (p != null && p.SublightEngaged) thr = Mathf.Max(thr, Mathf.Clamp01(p.SublightLevel));
            if (ftlJump) thr = 1f;
            int tp = Mathf.Clamp(Mathf.RoundToInt(thr * 100f), 0, 100);
            if (force || tp != _sThrKey)
            {
                _sThrKey = tp;
                Txt(_sThrPct, PctSign[tp]);
                _sThrFill.style.width = Length.Percent(tp);
                _g0.Set(tp * 0.01f);
            }

            var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
            if (x != null && x.Ship != null) _g1.Set(x.Ship.fuel / Mathf.Max(0.001f, x.Ship.fuelCapacity));
            var heat = SpaceSolarHeat.Instance;
            _g2.Set(heat != null ? heat.Heat01 : 0f);
        }

        // Semi-circular gauge (270 degrees) with value and name. Repaints only when the whole-percent value changes.
        sealed class ArcGauge : VisualElement
        {
            readonly Color _accent;
            readonly Label _val;
            int _pct = -1;
            float _v01;

            public ArcGauge(string name, Color accent)
            {
                _accent = accent;
                pickingMode = PickingMode.Ignore;
                style.flexGrow = 1; style.flexBasis = 0; style.height = P(140);
                style.alignItems = Align.Center; style.justifyContent = Justify.Center;
                generateVisualContent += Paint;
                _val = Lbl(this, "0", P(28), K.White, true);
                Lbl(this, name, P(13), K.CyanMid, false);
            }

            public void Set(float v01)
            {
                int pct = Mathf.Clamp(Mathf.RoundToInt(v01 * 100f), 0, 100);
                if (pct == _pct) return;
                _pct = pct; _v01 = pct * 0.01f;
                _val.text = Pct[pct];
                MarkDirtyRepaint();
            }

            void Paint(MeshGenerationContext ctx)
            {
                var r = contentRect;
                if (r.width < 8f || r.height < 8f) return;
                var p = ctx.painter2D;
                var c = r.center;
                float rad = Mathf.Min(r.width, r.height) * 0.5f - P(12);
                p.lineCap = LineCap.Round;
                p.lineWidth = P(10);
                p.strokeColor = new Color(0.08f, 0.2f, 0.31f);
                ArcPath(p, c, rad, 135f, 405f);
                p.Stroke();
                if (_v01 > 0.005f)
                {
                    p.strokeColor = _accent;
                    ArcPath(p, c, rad, 135f, 135f + 270f * _v01);
                    p.Stroke();
                }
            }
        }

        static void ArcPath(Painter2D p, Vector2 c, float rad, float a0, float a1)
        {
            int seg = Mathf.Max(2, Mathf.CeilToInt(Mathf.Abs(a1 - a0) / 6f));
            p.BeginPath();
            for (int i = 0; i <= seg; i++)
            {
                float a = Mathf.Lerp(a0, a1, i / (float)seg) * Mathf.Deg2Rad;
                var pt = new Vector2(c.x + Mathf.Cos(a) * rad, c.y + Mathf.Sin(a) * rad);
                if (i == 0) p.MoveTo(pt); else p.LineTo(pt);
            }
        }

        static void CirclePath(Painter2D p, float cx, float cy, float rad, int seg)
        {
            p.BeginPath();
            for (int i = 0; i < seg; i++)
            {
                float a = i * (Mathf.PI * 2f / seg);
                var pt = new Vector2(cx + Mathf.Cos(a) * rad, cy + Mathf.Sin(a) * rad);
                if (i == 0) p.MoveTo(pt); else p.LineTo(pt);
            }
            p.ClosePath();
        }

        // ------------------------------------------------------------------ GALAXY / CHART face
        sealed class SysNode
        {
            public string id, shortName;
            public float gx, gy;
            public bool known, current, core;
            public Label label;
            public float px, py, lx, ly;
            public bool leftSide;
            public int curLx = int.MinValue, curLy = int.MinValue;
        }

        readonly List<SysNode> _nodes = new List<SysNode>(16);
        GalaxyBackdrop _backdrop;
        GalaxyMap _map;
        Label _gStatus, _gSysName, _gBodyName, _gCoords, _gCount;
        GalaxyDefinition _gDef;
        int _gDefCount = -1;
        int _gStatusKey = -1, _gCoordKey = int.MinValue, _gKnownMask = -1, _gTick;
        string _gCurSysId = "", _gBodyShown = "", _gSysShown = "";

        bool TryBuildGalaxy()
        {
            if (_gal.doc == null || _gal.doc.rootVisualElement == null) return false;
            var root = _gal.root = _gal.doc.rootVisualElement;
            StyleRoot(root);

            Header(root, "RT-X4  V2", "GALAXY  /  CHART");
            _gStatus = StatusBar(root, K.StatusBlue, "SOL FRAME   \u00b7   LOCAL NEIGHBORHOOD   \u00b7   LIVE TRACE");
            Section(root, "MILKY WAY  /  KNOWN SYSTEMS", "ROTATING");

            var mapHost = Div(root);
            mapHost.style.height = P(360); mapHost.style.backgroundColor = K.BgDeep; Border(mapHost, K.Grid, 1f);
            mapHost.style.marginBottom = P(8);
            mapHost.style.overflow = Overflow.Hidden;

            _backdrop = new GalaxyBackdrop();
            mapHost.Add(_backdrop);
            _map = new GalaxyMap();
            mapHost.Add(_map);

            // Legend + "you are here" (top-left).
            var legend = Col(mapHost);
            legend.style.position = Position.Absolute; legend.style.left = P(14); legend.style.top = P(12);
            Lbl(legend, "LEGEND", P(11), K.Label, true).style.marginBottom = P(5);
            LegendRow(legend, K.Yellow, "CURRENT SYSTEM", K.Yellow);
            LegendRow(legend, K.Cyan, "CORE  (NAV)", K.White);
            LegendRow(legend, K.CyanMid, "CHARTED", K.Label);
            var here = Lbl(legend, "YOU ARE HERE", P(10), K.Label, false); here.style.marginTop = P(10);
            _gSysName = Lbl(legend, "--", P(16), K.Yellow, true);
            _gBodyName = Lbl(legend, "", P(11), K.White, false);

            Section(root, "GALACTIC FIX  (ly, Sol frame)", "SOL");
            var frow = Row(root); frow.style.justifyContent = Justify.SpaceBetween; frow.style.alignItems = Align.Center;
            _gCoords = Lbl(frow, "X  0.00       Y  0.00       Z  0.00", P(16), K.White, false);
            _gCount = Lbl(frow, "", P(13), K.CyanMid, false);

            _galBuilt = true;
            UpdateGalaxy(true);
            return true;
        }

        static void LegendRow(VisualElement parent, Color dot, string text, Color textColor)
        {
            var row = Row(parent); row.style.alignItems = Align.Center; row.style.marginBottom = P(4);
            var d = Div(row); d.style.width = P(9); d.style.height = P(9); d.style.backgroundColor = dot; Radius(d, P(5)); d.style.marginRight = P(7);
            Lbl(row, text, P(11), textColor, false);
        }

        static string ShortName(string display)
        {
            if (string.IsNullOrEmpty(display)) return "--";
            string u = display.ToUpperInvariant();
            switch (u)
            {
                case "PROXIMA CENTAURI": return "PROXIMA CEN";
                case "ALPHA CENTAURI": return "ALPHA CEN";
                case "EPSILON ERIDANI": return "EPS ERIDANI";
                case "BARNARD'S STAR": return "BARNARD'S";
                default: return u.Length > 14 ? u.Substring(0, 14) : u;
            }
        }

        void GatherSystems(ExplorationService x)
        {
            foreach (var n in _nodes) if (n.label != null) n.label.RemoveFromHierarchy();
            _nodes.Clear();
            _gDef = x.Galaxy;
            if (_gDef == null) return;
            foreach (var s in _gDef.AllSystems)
            {
                if (_nodes.Count >= 14) break;
                var gp = s.galacticPosition;
                if (new Vector2(gp.x, gp.y).magnitude > MaxLy * 1.02f) continue;
                var n = new SysNode { id = s.Id, gx = gp.x, gy = gp.y, shortName = ShortName(s.displayName), core = ExplorationService.IsCoreNavSystem(s.Id) };
                var l = Lbl(_map, n.shortName, P(12), K.White, true);
                l.style.position = Position.Absolute;
                l.style.width = P(96);
                l.style.height = P(18);
                l.style.unityTextAlign = TextAnchor.MiddleLeft;
                n.label = l;
                _nodes.Add(n);
            }
            _gDefCount = (_gDef.systems != null ? _gDef.systems.Count : 0) + (_gDef.generatedSystems != null ? _gDef.generatedSystems.Count : 0);
            _gKnownMask = -1;
            _gCurSysId = "";
        }

        void RefreshNodeStates(ExplorationService x, bool force)
        {
            string cur = x.Ship != null ? x.Ship.currentSystemId : "";
            int mask = 0, known = 0;
            for (int i = 0; i < _nodes.Count; i++)
            {
                var sys = _gDef.FindSystem(_nodes[i].id);
                bool k = sys != null && x.IsSystemKnown(sys);
                if (k) { mask |= 1 << i; known++; }
            }
            if (!force && mask == _gKnownMask && string.Equals(cur, _gCurSysId)) return;
            _gKnownMask = mask;
            _gCurSysId = cur ?? "";
            for (int i = 0; i < _nodes.Count; i++)
            {
                var n = _nodes[i];
                n.known = (mask & (1 << i)) != 0;
                n.current = n.id == _gCurSysId;
                Txt(n.label, n.known ? n.shortName : "UNKNOWN");
                n.label.style.color = n.current ? K.Yellow : n.known ? (n.core ? K.White : K.Label) : K.CyanDim;
            }
            Txt(_gCount, _nodes.Count + " SYSTEMS  \u00b7  " + known + " CHARTED");
            _map.Nodes = _nodes;
        }

        void UpdateGalaxy(bool force)
        {
            var x = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration : null;
            if (x != null && x.Galaxy != null)
            {
                int cnt = (x.Galaxy.systems != null ? x.Galaxy.systems.Count : 0) + (x.Galaxy.generatedSystems != null ? x.Galaxy.generatedSystems.Count : 0);
                if (force || _gDef != x.Galaxy || cnt != _gDefCount) { GatherSystems(x); RefreshNodeStates(x, true); }
                else if ((_gTick++ % 10) == 0) RefreshNodeStates(x, false);
            }

            // Rotation (derived from time, so pausing the updates never drifts it).
            float t = Time.unscaledTime;
            _map.RotDeg = t * GalaxyDegPerSec;
            _map.SweepDeg = t * 28f;
            _map.MarkDirtyRepaint();
            PlaceLabels();

            // Status, you-are-here, coordinates.
            var seq = ShipFtlSequence.Active;
            bool jumping = seq != null && seq.Running;
            int sk = (jumping ? 1 : 0) + (_gCurSysId.GetHashCode() << 1);
            if (force || sk != _gStatusKey)
            {
                _gStatusKey = sk;
                string sysName = "--";
                foreach (var n in _nodes) if (n.current) { sysName = n.shortName; break; }
                Txt(_gStatus, jumping ? "FTL IN TRANSIT   \u00b7   SOL FRAME   \u00b7   LIVE TRACE"
                    : sysName + " SYSTEM   \u00b7   LOCAL NEIGHBORHOOD   \u00b7   LIVE TRACE");
                if (!string.Equals(_gSysShown, sysName)) { _gSysShown = sysName; Txt(_gSysName, sysName); }
            }
            string body = x != null && x.CurrentBody != null ? x.CurrentBody.displayName : "";
            if (!string.Equals(body, _gBodyShown)) { _gBodyShown = body; Txt(_gBodyName, body.ToUpperInvariant()); }

            Vector3 gal = Vector3.zero;
            if (jumping)
            {
                float prog = seq.CurrentPhase == ShipFtlSequence.Phase.Jump ? seq.JumpProgress : seq.CurrentPhase == ShipFtlSequence.Phase.Drop ? 1f : 0f;
                var o = seq.OriginSystem != null ? seq.OriginSystem.galacticPosition : Vector3.zero;
                var de = seq.DestinationSystem != null ? seq.DestinationSystem.galacticPosition : Vector3.zero;
                gal = Vector3.Lerp(o, de, prog);
            }
            else
            {
                foreach (var n in _nodes) if (n.current) { gal = new Vector3(n.gx, n.gy, 0f); break; }
                var cs = x != null ? x.CurrentSystem : null;
                if (cs != null) gal = cs.galacticPosition;
            }
            int ck = ((int)(gal.x * 100f) * 73856093) ^ ((int)(gal.y * 100f) * 19349663) ^ ((int)(gal.z * 100f) * 83492791);
            if (force || ck != _gCoordKey)
            {
                _gCoordKey = ck;
                Txt(_gCoords, "X  " + gal.x.ToString("0.00") + "       Y  " + gal.y.ToString("0.00") + "       Z  " + gal.z.ToString("0.00"));
            }
        }

        // Label placement: right of the marker (left of it for the left half), stacked when two labels would overlap.
        void PlaceLabels()
        {
            var r = _map.contentRect;
            if (r.width < 8f || r.height < 8f) return;
            GalaxyGeo.Compute(r, out float cx, out float cy, out float rad);
            float rot = _map.RotDeg * Mathf.Deg2Rad;
            float cr = Mathf.Cos(rot), sr = Mathf.Sin(rot);
            float h = P(18), w = P(96), off = P(11);
            for (int i = 0; i < _nodes.Count; i++)
            {
                var n = _nodes[i];
                float ux = (n.gx * cr - n.gy * sr) / MaxLy;
                float uy = -(n.gx * sr + n.gy * cr) / MaxLy;
                n.px = cx + ux * rad; n.py = cy + uy * rad;
                n.leftSide = n.px < cx - 2f;
                n.lx = n.leftSide ? n.px - off - w : n.px + off;
                n.ly = n.py - h * 0.5f - (n.current ? P(10) : 0f);
            }
            for (int pass = 0; pass < 2; pass++)
                for (int i = 1; i < _nodes.Count; i++)
                    for (int j = 0; j < i; j++)
                    {
                        var a = _nodes[i]; var b = _nodes[j];
                        if (Mathf.Abs(a.lx - b.lx) < w && Mathf.Abs(a.ly - b.ly) < h) a.ly = b.ly + h;
                    }
            for (int i = 0; i < _nodes.Count; i++)
            {
                var n = _nodes[i];
                int ix = Mathf.RoundToInt(n.lx), iy = Mathf.RoundToInt(n.ly);
                if (ix != n.curLx) { n.curLx = ix; n.label.style.left = ix; }
                if (iy != n.curLy) { n.curLy = iy; n.label.style.top = iy; }
                n.label.style.unityTextAlign = n.leftSide ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
            }
        }

        static class GalaxyGeo
        {
            public static void Compute(Rect r, out float cx, out float cy, out float rad)
            {
                cx = r.width * 0.5f;
                cy = r.height * 0.5f;
                rad = Mathf.Min(r.width, r.height) * 0.44f;
            }
        }

        // Static layer: soft disk, range rings, crosshair, outer ring and labels. Painted once (and on resize).
        sealed class GalaxyBackdrop : VisualElement
        {
            readonly List<(Label l, float ang, float frac, float dx, float dy)> _marks = new List<(Label, float, float, float, float)>();

            public GalaxyBackdrop()
            {
                pickingMode = PickingMode.Ignore;
                style.position = Position.Absolute; style.left = 0; style.top = 0; style.right = 0; style.bottom = 0;
                generateVisualContent += Paint;
                AddMark("5 ly", 0f, 5f / MaxLy, P(5), -P(8));
                AddMark("10 ly", 0f, 10f / MaxLy, P(5), -P(8));
                AddMark("14 ly", 0f, 1f, P(5), -P(8));
                AddMark("Y", 270f, 1.09f, -P(4), -P(8));
                AddMark("\u2212Y", 90f, 1.09f, -P(6), -P(8));
                AddMark("X", 0f, 1.12f, 0f, -P(8));
                RegisterCallback<GeometryChangedEvent>(_ => { Place(); MarkDirtyRepaint(); });
            }

            void AddMark(string text, float angDeg, float frac, float dx, float dy)
            {
                var l = Lbl(this, text, P(10), K.Label, false);
                l.style.position = Position.Absolute;
                _marks.Add((l, angDeg, frac, dx, dy));
            }

            void Place()
            {
                var r = contentRect;
                if (r.width < 8f) return;
                GalaxyGeo.Compute(r, out float cx, out float cy, out float rad);
                foreach (var m in _marks)
                {
                    float a = m.ang * Mathf.Deg2Rad;
                    m.l.style.left = cx + Mathf.Cos(a) * rad * m.frac + m.dx;
                    m.l.style.top = cy + Mathf.Sin(a) * rad * m.frac + m.dy;
                }
            }

            void Paint(MeshGenerationContext ctx)
            {
                var r = contentRect;
                if (r.width < 8f || r.height < 8f) return;
                var p = ctx.painter2D;
                GalaxyGeo.Compute(r, out float cx, out float cy, out float rad);
                for (int i = 16; i >= 1; i--)
                {
                    float rr = rad * i / 16f;
                    p.fillColor = new Color(0.08f, 0.27f, 0.43f, 0.07f * Mathf.Pow(i / 16f, 1.4f) + 0.012f);
                    CirclePath(p, cx, cy, rr, 56);
                    p.Fill();
                }
                p.lineWidth = 1f;
                p.strokeColor = K.Grid;
                foreach (float ly in new[] { 5f, 10f })
                {
                    CirclePath(p, cx, cy, rad * ly / MaxLy, 64);
                    p.Stroke();
                }
                p.BeginPath(); p.MoveTo(new Vector2(cx - rad, cy)); p.LineTo(new Vector2(cx + rad, cy));
                p.MoveTo(new Vector2(cx, cy - rad)); p.LineTo(new Vector2(cx, cy + rad)); p.Stroke();
                p.lineWidth = 2f;
                p.strokeColor = K.CyanDim;
                CirclePath(p, cx, cy, rad, 96);
                p.Stroke();
            }
        }

        // Dynamic layer (~10 Hz): spiral arms, starfield, radar sweep and system markers, all rotated about the centre.
        sealed class GalaxyMap : VisualElement
        {
            const int ArmPoints = 90;
            const int StarCount = 220;
            public float RotDeg, SweepDeg;
            public List<SysNode> Nodes;
            readonly float[][] _armX = new float[4][];
            readonly float[][] _armY = new float[4][];
            readonly int[] _armN = new int[4];
            readonly float[][] _sx = new float[3][];
            readonly float[][] _sy = new float[3][];
            readonly int[] _sn = new int[3];
            static readonly Color[] StarCol =
            {
                new Color(0.45f, 0.62f, 0.95f, 0.45f), new Color(0.6f, 0.8f, 1f, 0.7f), new Color(0.85f, 0.95f, 1f, 0.95f),
            };

            public GalaxyMap()
            {
                pickingMode = PickingMode.Ignore;
                style.position = Position.Absolute; style.left = 0; style.top = 0; style.right = 0; style.bottom = 0;
                generateVisualContent += Paint;

                float[] phases = { 0f, Mathf.PI, 0.55f, Mathf.PI + 0.55f };
                for (int a = 0; a < 4; a++)
                {
                    _armX[a] = new float[ArmPoints]; _armY[a] = new float[ArmPoints];
                    int n = 0;
                    for (int i = 0; i < ArmPoints; i++)
                    {
                        float t = i / (float)(ArmPoints - 1) * 2.15f * Mathf.PI * 2f;
                        float ru = 8f * Mathf.Exp(0.22f * t) / 158f * 1.05f;
                        if (ru > 0.97f) break;
                        float ang = t + phases[a];
                        _armX[a][n] = ru * Mathf.Cos(ang); _armY[a][n] = ru * Mathf.Sin(ang);
                        n++;
                    }
                    _armN[a] = n;
                }
                var rng = new System.Random(42);
                for (int b = 0; b < 3; b++) { _sx[b] = new float[StarCount]; _sy[b] = new float[StarCount]; }
                for (int i = 0; i < StarCount; i++)
                {
                    float ang = (float)rng.NextDouble() * Mathf.PI * 2f;
                    float ru = Mathf.Pow((float)rng.NextDouble(), 0.55f) * 0.95f;
                    double q = rng.NextDouble();
                    int b = q < 0.55 ? 0 : q < 0.88 ? 1 : 2;
                    _sx[b][_sn[b]] = ru * Mathf.Cos(ang); _sy[b][_sn[b]] = ru * Mathf.Sin(ang); _sn[b]++;
                }
            }

            void Paint(MeshGenerationContext ctx)
            {
                var r = contentRect;
                if (r.width < 8f || r.height < 8f) return;
                var p = ctx.painter2D;
                GalaxyGeo.Compute(r, out float cx, out float cy, out float rad);
                float rot = RotDeg * Mathf.Deg2Rad;
                float cr = Mathf.Cos(rot), sr = Mathf.Sin(rot);

                // Spiral arms.
                p.lineCap = LineCap.Round; p.lineJoin = LineJoin.Round;
                p.lineWidth = P(4f);
                p.strokeColor = new Color(0.31f, 0.7f, 0.86f, 0.32f);
                for (int a = 0; a < 4; a++)
                {
                    int n = _armN[a];
                    if (n < 2) continue;
                    p.BeginPath();
                    for (int i = 0; i < n; i++)
                    {
                        float ux = _armX[a][i] * cr - _armY[a][i] * sr;
                        float uy = _armX[a][i] * sr + _armY[a][i] * cr;
                        var pt = new Vector2(cx + ux * rad, cy + uy * rad);
                        if (i == 0) p.MoveTo(pt); else p.LineTo(pt);
                    }
                    p.Stroke();
                }

                // Stars: one path per brightness bucket.
                for (int b = 0; b < 3; b++)
                {
                    float sz = P(b == 2 ? 2.2f : 1.4f);
                    p.fillColor = StarCol[b];
                    p.BeginPath();
                    for (int i = 0; i < _sn[b]; i++)
                    {
                        float ux = _sx[b][i] * cr - _sy[b][i] * sr;
                        float uy = _sx[b][i] * sr + _sy[b][i] * cr;
                        float x = cx + ux * rad, y = cy + uy * rad;
                        p.MoveTo(new Vector2(x - sz, y - sz)); p.LineTo(new Vector2(x + sz, y - sz));
                        p.LineTo(new Vector2(x + sz, y + sz)); p.LineTo(new Vector2(x - sz, y + sz)); p.ClosePath();
                    }
                    p.Fill();
                }

                // Radar sweep wedge.
                for (int i = 0; i < 10; i++)
                {
                    float a0 = (SweepDeg - i * 4f) * Mathf.Deg2Rad, a1 = (SweepDeg - i * 4f + 4.4f) * Mathf.Deg2Rad;
                    p.fillColor = new Color(0.35f, 0.86f, 1f, 0.2f * (1f - i / 10f));
                    p.BeginPath();
                    p.MoveTo(new Vector2(cx, cy));
                    p.LineTo(new Vector2(cx + Mathf.Cos(a0) * rad, cy + Mathf.Sin(a0) * rad));
                    p.LineTo(new Vector2(cx + Mathf.Cos((a0 + a1) * 0.5f) * rad, cy + Mathf.Sin((a0 + a1) * 0.5f) * rad));
                    p.LineTo(new Vector2(cx + Mathf.Cos(a1) * rad, cy + Mathf.Sin(a1) * rad));
                    p.ClosePath();
                    p.Fill();
                }

                // System markers.
                if (Nodes == null) return;
                for (int i = 0; i < Nodes.Count; i++)
                {
                    var n = Nodes[i];
                    float ux = (n.gx * cr - n.gy * sr) / MaxLy, uy = -(n.gx * sr + n.gy * cr) / MaxLy;
                    float x = cx + ux * rad, y = cy + uy * rad;
                    if (n.current)
                    {
                        p.fillColor = new Color(1f, 0.82f, 0.27f, 0.22f);
                        CirclePath(p, x, y, P(15), 20); p.Fill();
                        p.lineWidth = P(2f); p.strokeColor = K.Yellow;
                        CirclePath(p, x, y, P(9), 20); p.Stroke();
                        p.fillColor = K.Yellow;
                        CirclePath(p, x, y, P(4), 14); p.Fill();
                    }
                    else
                    {
                        p.fillColor = n.known ? (n.core ? K.Cyan : K.CyanMid) : K.CyanDim;
                        CirclePath(p, x, y, P(n.known ? 4f : 3f), 14); p.Fill();
                    }
                }
            }
        }
    }
}
