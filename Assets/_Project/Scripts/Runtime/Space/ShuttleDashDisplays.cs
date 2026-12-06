using DMI.Xenoarch.Core;
using DMI.Xenoarch.UI;
using System.Collections;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Mark_2 shuttle dash. Live UITK readout on the glass named Screen_Main (Anthony saved it as
    /// Screen_main under P_Panel_Screen_04, the upper-center panel). Bound by that name, case-insensitive.
    /// Static plates, from the cockpit (pilot facing the nose at -Z; local +X is the pilot's left):
    /// PROCEDURES lower-left (P_Panel_Screen_02), IDENT lower-right (P_Panel_Screen_03),
    /// TETHER / SYS lower-center (P_Panel_Screen_01).
    ///
    /// All four glasses share Assets/_Project/Materials/ShuttleDash/ShuttleDash_Atlas.mat (Xenoarch/Lit
    /// Detail Full). A per-instance atlas RenderTexture holds the four regions; only the live region is
    /// redrawn. Per-renderer MaterialPropertyBlock sets _BaseMap_ST (and _EmissionMap_ST, which this
    /// shader samples with the same UV as the base map) plus an optional brightness multiplier.
    /// Inspector tweaks on the shared material apply live. If the material asset is missing, falls back
    /// to runtime material copies. Applied on the flown copy, the parked stand-in, the recall flyer,
    /// and the bay shuttle (found by ShuttleBayShuttle).
    ///
    /// Atlas 3072×1920, Unity UV origin bottom-left:
    ///   live (Screen_main, 1576×960)        at (0, 960)
    ///   IDENT (P_Panel_Screen_03, lower right, 1432×960) at (1576, 960)
    ///   SYS (P_Panel_Screen_01, lower center, 1497×960)  at (0, 0)
    ///   PROCEDURES (P_Panel_Screen_02, lower left, 1432×960) at (1576, 0)
    /// Each glass has a ShuttleDashScreenRegion so the crop is visible in the editor too.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ShuttleDashDisplays : MonoBehaviour
    {
        const int TexH = 960;
        const int TexWMain = 1576;          // upper-center Screen_Main, aspect 1.6413
        const int AtlasW = 3072;
        const int AtlasH = 1920;
        const float S = 1.6f;
        const float DefaultRefresh = 0.22f;   // ~4.5 Hz in flight
        const float BayRefresh = 1f;         // docked / idle in the bay
        const float BayVisibleMeters = 20f;

        const string ResIdent = "ShuttleDash/ident";
        const string ResProcedures = "ShuttleDash/procedures";
        const string ResSystems = "ShuttleDash/systems";
        const string AtlasMatPath = "Assets/_Project/Materials/ShuttleDash/ShuttleDash_Atlas.mat";
        const string AtlasMatName = "ShuttleDash_Atlas";

        // Pixel rects, y = 0 at the bottom (Unity / RenderTexture).
        static readonly RectInt LiveRect = new RectInt(0, 960, TexWMain, TexH);
        static readonly RectInt IdentRect = new RectInt(1576, 960, 1432, TexH);
        static readonly RectInt SystemsRect = new RectInt(0, 0, 1497, TexH);
        static readonly RectInt ProceduresRect = new RectInt(1576, 0, 1432, TexH);

        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        static readonly int BaseMapStId = Shader.PropertyToID("_BaseMap_ST");
        static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        static readonly int EmissionMapStId = Shader.PropertyToID("_EmissionMap_ST");
        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int EmissionIntensityId = Shader.PropertyToID("_XEmissionIntensity");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        static readonly int MainTexStId = Shader.PropertyToID("_MainTex_ST");
        static readonly Color Emission = new Color(1.4f, 1.6f, 1.8f);

        static class K
        {
            public static readonly Color Bg = new Color(0.02f, 0.055f, 0.12f, 1f);
            public static readonly Color BgDeep = new Color(0.016f, 0.047f, 0.1f);
            public static readonly Color Cyan = new Color(0.35f, 0.86f, 1f);
            public static readonly Color CyanMid = new Color(0.24f, 0.7f, 0.86f);
            public static readonly Color CyanDim = new Color(0.16f, 0.47f, 0.63f);
            public static readonly Color White = new Color(0.86f, 0.96f, 1f);
            public static readonly Color Yellow = new Color(1f, 0.82f, 0.27f);
            public static readonly Color Green = new Color(0.31f, 0.9f, 0.55f);
            public static readonly Color Orange = new Color(1f, 0.55f, 0.2f);
            public static readonly Color Label = new Color(0.27f, 0.59f, 0.71f);
            public static readonly Color Grid = new Color(0.07f, 0.2f, 0.31f);
            public static readonly Color BarBg = new Color(0.04f, 0.11f, 0.19f);
            public static readonly Color WarnBg = new Color(0.16f, 0.06f, 0.04f, 1f);
            public static readonly Color OkBg = new Color(0.031f, 0.086f, 0.071f, 1f);
        }

        sealed class Face
        {
            public MeshRenderer renderer;
            public MeshFilter filter;
            public Material original, instance;
            public RenderTexture rt;
            public PanelSettings panelSettings;
            public UIDocument doc;
            public bool built, seen, live;
            public bool flipU, flipV;
            public bool atlas;
        }

        sealed class StaticFace
        {
            public MeshRenderer renderer;
            public Material original, instance;
            public bool flipU, flipV;
            public bool atlas;
            public RectInt rect;
            public float brightness;
        }

        [Tooltip("Seconds between live Screen_Main updates while the glass is visible in first person.")]
        [Range(0.05f, 2f)] public float refreshSeconds = DefaultRefresh;
        [Tooltip("Pause the live readout in third person (the screens cannot be seen).")]
        public bool pauseInThirdPerson = true;
        [Tooltip("Per-screen brightness multiplier on top of the shared atlas material (emission and base colour).")]
        [Range(0f, 3f)] public float liveBrightness = 1f;
        [Range(0f, 3f)] public float identBrightness = 1f;
        [Range(0f, 3f)] public float proceduresBrightness = 1f;
        [Range(0f, 3f)] public float systemsBrightness = 1f;

        Face _main;
        readonly StaticFace[] _statics = new StaticFace[3];
        float _nextBind, _nextUpdate;
        int _bindTries;
        bool _paused, _force;
        bool _bayIdle;   // visual-only bay copy: docked readout, 1 Hz, only when the interior camera can see it

        Material _atlasMat;
        Texture _atlasBaked;
        RenderTexture _atlasRt;
        bool _usingAtlas;
        bool _copyLive;
        Coroutine _copyCo;

        // live labels (dirty-checked)
        Label _status, _warn;
        Label _speed, _speedUnit, _speedSub;
        Label _alt, _altUnit, _altSub;
        Label _range, _rangeUnit, _rangeSub;
        Label _att;
        Label _mainFuel, _mainNote, _resFuel, _resNote;
        VisualElement _mainBarFill, _resBarFill, _o2BarFill, _hullBarFill;
        Label _o2, _o2Unit, _hull, _hullUnit, _gear, _gearNote;

        public static ShuttleDashDisplays Bind(Transform root)
        {
            if (root == null) return null;
            var c = root.GetComponent<ShuttleDashDisplays>();
            if (c == null) c = root.gameObject.AddComponent<ShuttleDashDisplays>();
            c.TryBind();
            return c;
        }

        /// <summary>Bind the docked dash on every ShuttleBayShuttle in the loaded scenes (the bay object, whatever its name or path).</summary>
        public static void EnsureBay()
        {
            if (ShuttleFlight.BayShuttleHidden) return;
            var bays = Object.FindObjectsByType<DMI.Xenoarch.Ship.ShuttleBayShuttle>(FindObjectsInactive.Include);
            for (int i = 0; i < bays.Length; i++)
            {
                var bay = bays[i];
                if (bay == null) continue;
                var c = bay.GetComponent<ShuttleDashDisplays>();
                if (c == null) c = Bind(bay.transform);
                if (c == null) continue;
                c._bayIdle = true;
                c.refreshSeconds = BayRefresh;
                c.pauseInThirdPerson = false;
            }
        }

        void OnDestroy()
        {
            RestoreMain();
            for (int i = 0; i < _statics.Length; i++) RestoreStatic(_statics[i]);
            ReleaseAtlas();
        }

        void Update()
        {
            if (_bayIdle)
            {
                TickBay();
                return;
            }
            if (_main == null || _main.renderer == null)
            {
                float now = Time.unscaledTime;
                if (now >= _nextBind && _bindTries < 40) { _nextBind = now + 1.5f; _bindTries++; TryBind(); }
            }
            BuildReady();

            bool pause = pauseInThirdPerson && SpaceShipPilot.ThirdPerson;
            if (pause)
            {
                _paused = true;
                if (_main != null) _main.seen = false;
                return;
            }
            if (_paused) { _paused = false; _force = true; }

            if (_main == null || !_main.built) return;
            bool vis = Visible(_main);
            if (!vis) { _main.seen = false; return; }
            float t = Time.unscaledTime;
            if (_force || !_main.seen || t >= _nextUpdate)
            {
                _nextUpdate = t + Mathf.Max(0.05f, refreshSeconds);
                _force = false;
                RefreshMain();
                QueueLiveCopy();
            }
            if (_usingAtlas) ApplyAllBlocks();
            _main.seen = true;
        }

        void TickBay()
        {
            if (ShuttleFlight.BayShuttleHidden || DMI.Xenoarch.Ship.ShipInteriorSleeper.Sleeping)
            {
                _paused = true;
                if (_main != null) _main.seen = false;
                return;
            }
            if (!gameObject.activeInHierarchy) return;
            if (_main == null || _main.renderer == null)
            {
                float now = Time.unscaledTime;
                if (now >= _nextBind && _bindTries < 40) { _nextBind = now + 1.5f; _bindTries++; TryBind(); }
            }
            BuildReady();
            if (_main == null || !_main.built) return;
            if (!BayScreenVisible())
            {
                _paused = true;
                _main.seen = false;
                return;
            }
            if (_paused) { _paused = false; _force = true; }
            float t = Time.unscaledTime;
            if (_force || !_main.seen || t >= _nextUpdate)
            {
                _nextUpdate = t + Mathf.Max(0.5f, refreshSeconds);
                _force = false;
                RefreshDocked();
                QueueLiveCopy();
            }
            if (_usingAtlas) ApplyAllBlocks();
            _main.seen = true;
        }

        bool BayScreenVisible()
        {
            if (!Visible(_main)) return false;
            var cam = Camera.main;
            if (cam == null) return false;
            float d = Vector3.Distance(cam.transform.position, _main.renderer.bounds.center);
            return d <= BayVisibleMeters;
        }

        static bool Visible(Face f) => f != null && f.renderer != null && f.renderer.enabled && f.renderer.isVisible;

        void TryBind()
        {
            var rs = GetComponentsInChildren<MeshRenderer>(true);
            // Cockpit view (pilot facing the nose at -Z): Screen_02 is lower-left, Screen_03 is lower-right.
            MeshRenderer main = null, procedures = null, ident = null, lower = null;
            for (int i = 0; i < rs.Length; i++)
            {
                var r = rs[i];
                if (r == null) continue;
                if (IsNamedMain(r.name)) main = r;
                else if (IsScreen(r.transform, "P_Panel_Screen_02")) procedures = r;
                else if (IsScreen(r.transform, "P_Panel_Screen_03")) ident = r;
                else if (IsScreen(r.transform, "P_Panel_Screen_01")) lower = r;
            }

            EnsureAtlas(main ?? procedures ?? ident ?? lower);
            EnsureRegion(main, ShuttleDashScreenRegion.Kind.Live, liveBrightness);
            EnsureRegion(procedures, ShuttleDashScreenRegion.Kind.Procedures, proceduresBrightness);
            EnsureRegion(ident, ShuttleDashScreenRegion.Kind.Ident, identBrightness);
            EnsureRegion(lower, ShuttleDashScreenRegion.Kind.Systems, systemsBrightness);

            if (main != null && _main == null)
            {
                _main = BindLive(main);
                if (_main != null)
                    Debug.Log($"[ShuttleDash] live readout bound to {PathOf(main.transform)} ({TexWMain}x{TexH}, name={main.name}, atlas={_usingAtlas}).");
            }

            BindStatic(ref _statics[0], procedures, ResProcedures, "procedures (lower left, Screen_02)", ShuttleDashScreenRegion.ProceduresRect, proceduresBrightness);
            BindStatic(ref _statics[1], ident, ResIdent, "ident (lower right, Screen_03)", ShuttleDashScreenRegion.IdentRect, identBrightness);
            BindStatic(ref _statics[2], lower, ResSystems, "tether/sys (lower center)", ShuttleDashScreenRegion.SystemsRect, systemsBrightness);
            if (_usingAtlas) ApplyAllBlocks();
        }

        static bool IsNamedMain(string name) =>
            !string.IsNullOrEmpty(name) && name.Equals("Screen_Main", System.StringComparison.OrdinalIgnoreCase);

        static bool IsScreen(Transform t, string panel)
        {
            if (t == null) return false;
            // Static glasses stay named Screen. Screen_Main is handled separately so a rename cannot steal a static plate.
            if (t.name != "Screen") return false;
            for (var p = t; p != null; p = p.parent)
                if (p.name == panel) return true;
            return false;
        }

        static string PathOf(Transform t)
        {
            string s = t.name;
            for (var p = t.parent; p != null && p.parent != null; p = p.parent) s = p.name + "/" + s;
            return s;
        }

        static Material FindAtlasMaterial(Renderer hint)
        {
            if (hint != null && hint.sharedMaterial != null && hint.sharedMaterial.name.StartsWith(AtlasMatName))
                return hint.sharedMaterial;
            return null;
        }

        void EnsureAtlas(Renderer hint)
        {
            if (_atlasRt != null) return;
            _atlasMat = FindAtlasMaterial(hint);
            if (_atlasMat == null)
            {
                _usingAtlas = false;
                return;
            }
            _atlasBaked = _atlasMat.HasProperty(BaseMapId) ? _atlasMat.GetTexture(BaseMapId) : null;
            _atlasRt = new RenderTexture(AtlasW, AtlasH, 0, RenderTextureFormat.ARGB32)
            {
                name = "Shuttle_DashAtlasRT",
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                anisoLevel = 4
            };
            _atlasRt.Create();
            if (_atlasBaked != null) Graphics.Blit(_atlasBaked, _atlasRt);
            else
            {
                var prev = RenderTexture.active;
                RenderTexture.active = _atlasRt;
                GL.Clear(true, true, K.Bg);
                RenderTexture.active = prev;
            }
            BlitResource(ResIdent, IdentRect);
            BlitResource(ResProcedures, ProceduresRect);
            BlitResource(ResSystems, SystemsRect);
            _usingAtlas = true;
        }

        void BlitResource(string resource, RectInt dest)
        {
            var tex = Resources.Load<Texture2D>(resource);
            if (tex == null || _atlasRt == null) return;
            if (tex.width == dest.width && tex.height == dest.height)
                Graphics.CopyTexture(tex, 0, 0, 0, 0, dest.width, dest.height, _atlasRt, 0, 0, dest.x, dest.y);
            else
                BlitToRect(tex, _atlasRt, dest);
        }

        static void BlitToRect(Texture src, RenderTexture dst, RectInt dest)
        {
            var tmp = RenderTexture.GetTemporary(dest.width, dest.height, 0, dst.format);
            Graphics.Blit(src, tmp);
            Graphics.CopyTexture(tmp, 0, 0, 0, 0, dest.width, dest.height, dst, 0, 0, dest.x, dest.y);
            RenderTexture.ReleaseTemporary(tmp);
        }

        Face BindLive(MeshRenderer r)
        {
            var f = new Face { renderer = r, filter = r.GetComponent<MeshFilter>(), original = r.sharedMaterial, live = true };
            f.rt = new RenderTexture(TexWMain, TexH, 0, RenderTextureFormat.ARGB32)
            {
                name = "Shuttle_DashMainRT", filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp, useMipMap = false, anisoLevel = 4
            };
            f.rt.Create();

            var src = XenoarchUI.LoadPanelSettings();
            f.panelSettings = src != null ? Instantiate(src) : ScriptableObject.CreateInstance<PanelSettings>();
            f.panelSettings.targetTexture = f.rt;
            f.panelSettings.scaleMode = PanelScaleMode.ConstantPixelSize;
            f.panelSettings.scale = 1f;
            f.panelSettings.clearDepthStencil = true;
            f.panelSettings.colorClearValue = K.Bg;

            var go = new GameObject("Shuttle Dash Main Panel");
            go.transform.SetParent(transform, false);
            f.doc = go.AddComponent<UIDocument>();
            f.doc.panelSettings = f.panelSettings;
            f.doc.sortingOrder = 0;
            f.panelSettings.SetScreenToPanelSpaceFunction(_ => new Vector2(float.NaN, float.NaN));

            if (f.filter != null && f.filter.sharedMesh != null)
                DeriveUvOrientation(f.filter.sharedMesh, r.transform, ViewerHint(r.transform), out f.flipU, out f.flipV);

            if (_usingAtlas)
            {
                f.atlas = true;
            }
            else
            {
                f.instance = f.original != null
                    ? new Material(f.original) { name = f.original.name + " (Shuttle Dash RT)" }
                    : new Material(Shader.Find("Xenoarch/Lit Detail Full") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Unlit/Texture"));
                AssignTex(f.instance, f.rt);
                if (f.instance.HasProperty(EmissionColorId))
                {
                    f.instance.EnableKeyword("_EMISSION");
                    f.instance.SetColor(EmissionColorId, Emission);
                    if (f.instance.HasProperty(EmissionMapId)) f.instance.SetTexture(EmissionMapId, f.rt);
                }
                ApplySt(f.instance, BaseMapId, f.flipU, f.flipV);
                if (f.instance.HasProperty(MainTexId)) ApplySt(f.instance, MainTexId, f.flipU, f.flipV);
                if (f.instance.HasProperty(EmissionMapId)) ApplySt(f.instance, EmissionMapId, f.flipU, f.flipV);
                r.sharedMaterial = f.instance;
            }
            return f;
        }

        void BindStatic(ref StaticFace slot, MeshRenderer r, string resource, string tag, RectInt rect, float brightness)
        {
            if (r == null || slot != null) return;
            var tex = Resources.Load<Texture2D>(resource);
            if (tex == null)
            {
                Debug.LogWarning($"[ShuttleDash] missing Resources/{resource} for {tag}.");
                return;
            }
            var s = new StaticFace { renderer = r, original = r.sharedMaterial, rect = rect, brightness = brightness };
            var filter = r.GetComponent<MeshFilter>();
            if (filter != null && filter.sharedMesh != null)
                DeriveUvOrientation(filter.sharedMesh, r.transform, ViewerHint(r.transform), out s.flipU, out s.flipV);

            if (_usingAtlas)
            {
                s.atlas = true;
            }
            else
            {
                s.instance = s.original != null
                    ? new Material(s.original) { name = s.original.name + " (Shuttle Dash static)" }
                    : new Material(Shader.Find("Xenoarch/Lit Detail Full") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Unlit/Texture"));
                AssignTex(s.instance, tex);
                if (s.instance.HasProperty(EmissionColorId))
                {
                    s.instance.EnableKeyword("_EMISSION");
                    s.instance.SetColor(EmissionColorId, Emission);
                    if (s.instance.HasProperty(EmissionMapId)) s.instance.SetTexture(EmissionMapId, tex);
                }
                ApplySt(s.instance, BaseMapId, s.flipU, s.flipV);
                if (s.instance.HasProperty(MainTexId)) ApplySt(s.instance, MainTexId, s.flipU, s.flipV);
                if (s.instance.HasProperty(EmissionMapId)) ApplySt(s.instance, EmissionMapId, s.flipU, s.flipV);
                r.sharedMaterial = s.instance;
            }
            slot = s;
            Debug.Log($"[ShuttleDash] static {tag} bound to {PathOf(r.transform)} ({tex.width}x{tex.height}, atlas={_usingAtlas}).");
        }

        static ShuttleDashScreenRegion EnsureRegion(MeshRenderer r, ShuttleDashScreenRegion.Kind kind, float brightness)
        {
            if (r == null) return null;
            var c = r.GetComponent<ShuttleDashScreenRegion>();
            if (c == null)
            {
                c = r.gameObject.AddComponent<ShuttleDashScreenRegion>();
                c.region = kind;
                c.brightness = brightness;
            }
            return c;
        }

        void ApplyAllBlocks()
        {
            if (!_usingAtlas || _atlasRt == null || _atlasMat == null) return;
            var regs = GetComponentsInChildren<ShuttleDashScreenRegion>(true);
            if (regs != null && regs.Length > 0)
            {
                for (int i = 0; i < regs.Length; i++)
                    if (regs[i] != null) regs[i].ApplyBlock(_atlasRt, _atlasMat);
                return;
            }
            if (_main != null && _main.atlas && _main.renderer != null)
                ApplyBlock(_main.renderer, _atlasMat, _atlasRt, ShuttleDashScreenRegion.LiveRect, _main.flipU, _main.flipV, liveBrightness);
            if (_statics[0] != null && _statics[0].atlas)
                ApplyBlock(_statics[0].renderer, _atlasMat, _atlasRt, ShuttleDashScreenRegion.ProceduresRect, _statics[0].flipU, _statics[0].flipV, proceduresBrightness);
            if (_statics[1] != null && _statics[1].atlas)
                ApplyBlock(_statics[1].renderer, _atlasMat, _atlasRt, ShuttleDashScreenRegion.IdentRect, _statics[1].flipU, _statics[1].flipV, identBrightness);
            if (_statics[2] != null && _statics[2].atlas)
                ApplyBlock(_statics[2].renderer, _atlasMat, _atlasRt, ShuttleDashScreenRegion.SystemsRect, _statics[2].flipU, _statics[2].flipV, systemsBrightness);
        }

        static void ApplyBlock(MeshRenderer r, Material mat, Texture atlas, RectInt rect, bool flipU, bool flipV, float brightness)
        {
            if (r == null || mat == null || atlas == null) return;
            brightness = Mathf.Max(0f, brightness);
            float sx = rect.width / (float)AtlasW;
            float sy = rect.height / (float)AtlasH;
            float ox = rect.x / (float)AtlasW;
            float oy = rect.y / (float)AtlasH;
            if (flipU) { ox += sx; sx = -sx; }
            if (flipV) { oy += sy; sy = -sy; }
            var st = new Vector4(sx, sy, ox, oy);
            var block = new MaterialPropertyBlock();
            r.GetPropertyBlock(block, 0);
            block.SetTexture(BaseMapId, atlas);
            block.SetVector(BaseMapStId, st);
            if (mat.HasProperty(MainTexId))
            {
                block.SetTexture(MainTexId, atlas);
                block.SetVector(MainTexStId, st);
            }
            if (mat.HasProperty(EmissionMapId))
            {
                block.SetTexture(EmissionMapId, atlas);
                block.SetVector(EmissionMapStId, st);
            }
            if (mat.HasProperty(BaseColorId))
            {
                Color c = mat.GetColor(BaseColorId);
                c.r *= brightness; c.g *= brightness; c.b *= brightness;
                block.SetColor(BaseColorId, c);
            }
            if (mat.HasProperty(EmissionColorId))
            {
                Color c = mat.GetColor(EmissionColorId);
                c.r *= brightness; c.g *= brightness; c.b *= brightness;
                block.SetColor(EmissionColorId, c);
            }
            if (mat.HasProperty(EmissionIntensityId))
                block.SetFloat(EmissionIntensityId, mat.GetFloat(EmissionIntensityId) * brightness);
            r.SetPropertyBlock(block, 0);
        }

        void QueueLiveCopy()
        {
            if (!_usingAtlas || _main == null || _main.rt == null || _atlasRt == null) return;
            if (_copyCo != null) return;
            _copyCo = StartCoroutine(CopyLiveEndOfFrame());
        }

        IEnumerator CopyLiveEndOfFrame()
        {
            yield return new WaitForEndOfFrame();
            _copyCo = null;
            if (_main == null || _main.rt == null || _atlasRt == null) yield break;
            if (_main.rt.IsCreated() && _atlasRt.IsCreated())
                Graphics.CopyTexture(_main.rt, 0, 0, 0, 0, TexWMain, TexH, _atlasRt, 0, 0, LiveRect.x, LiveRect.y);
        }

        void RestoreMain()
        {
            if (_main == null) return;
            if (_copyCo != null) { StopCoroutine(_copyCo); _copyCo = null; }
            if (_main.renderer != null)
            {
                if (_main.atlas)
                {
                    var reg = _main.renderer.GetComponent<ShuttleDashScreenRegion>();
                    if (reg != null) reg.ClearBlock();
                    else _main.renderer.SetPropertyBlock(null, 0);
                }
                else if (_main.original != null) _main.renderer.sharedMaterial = _main.original;
            }
            if (_main.instance != null) Destroy(_main.instance);
            if (_main.rt != null) { _main.rt.Release(); Destroy(_main.rt); }
            if (_main.panelSettings != null) Destroy(_main.panelSettings);
            if (_main.doc != null) Destroy(_main.doc.gameObject);
            _main = null;
        }

        static void RestoreStatic(StaticFace s)
        {
            if (s == null) return;
            if (s.renderer != null)
            {
                if (s.atlas)
                {
                    var reg = s.renderer.GetComponent<ShuttleDashScreenRegion>();
                    if (reg != null) reg.ClearBlock();
                    else s.renderer.SetPropertyBlock(null, 0);
                }
                else if (s.original != null) s.renderer.sharedMaterial = s.original;
            }
            if (s.instance != null) Destroy(s.instance);
        }

        void ReleaseAtlas()
        {
            if (_atlasRt != null) { _atlasRt.Release(); Destroy(_atlasRt); _atlasRt = null; }
            _atlasMat = null;
            _atlasBaked = null;
            _usingAtlas = false;
        }

        static void AssignTex(Material m, Texture tex)
        {
            if (m.HasProperty(BaseMapId)) m.SetTexture(BaseMapId, tex);
            if (m.HasProperty(MainTexId)) m.SetTexture(MainTexId, tex);
        }

        static void ApplySt(Material m, int id, bool flipU, bool flipV)
        {
            if (!m.HasProperty(id)) return;
            m.SetTextureScale(id, new Vector2(flipU ? -1f : 1f, flipV ? -1f : 1f));
            m.SetTextureOffset(id, new Vector2(flipU ? 1f : 0f, flipV ? 1f : 0f));
        }

        static Vector3 ViewerHint(Transform screen)
        {
            // Prefer the cockpit: slightly behind the glass, toward the seats (parent chain up).
            var displays = screen.GetComponentInParent<ShuttleDashDisplays>();
            var frame = displays != null ? displays.transform : screen.root;
            return screen.position + screen.TransformDirection(Vector3.back) + frame.up * 0.2f;
        }

        // Same UV orientation derivation as RoverDisplays / HelmAuxDisplays.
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

            var displays = t.GetComponentInParent<ShuttleDashDisplays>();
            var frame = displays != null ? displays.transform : t.root;
            Vector3 upHint = frame.up;
            Vector3 up = Vector3.ProjectOnPlane(upHint, n);
            if (up.sqrMagnitude < 1e-6f) up = Vector3.ProjectOnPlane(frame.forward, n);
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
        // ------------------------------------------------------------------ UITK
        static float P(float v) => v * S;

        void BuildReady()
        {
            if (_main == null || _main.built || _main.doc == null) return;
            var root = _main.doc.rootVisualElement;
            if (root == null) return;
            _main.built = true;
            BuildMain(root);
            _force = true;
        }

        void BuildMain(VisualElement root)
        {
            XenoarchUI.FillRoot(root);
            root.pickingMode = PickingMode.Ignore;
            root.style.backgroundColor = K.Bg;
            root.style.paddingLeft = P(22); root.style.paddingRight = P(22);
            root.style.paddingTop = P(14); root.style.paddingBottom = P(10);
            root.style.flexDirection = FlexDirection.Column;

            var head = Row(root, P(36));
            head.style.alignItems = Align.Center;
            var left = Row(head); left.style.alignItems = Align.Center;
            var xeno = Lbl(left, "XENO", P(26), K.Cyan, true); xeno.style.marginRight = P(12);
            Lbl(left, "MK-2  SHUTTLE", P(18), K.White, true);
            var role = Lbl(head, "FLIGHT  /  SYSTEMS", P(22), K.Yellow, true);
            role.style.unityTextAlign = TextAnchor.MiddleRight; role.style.flexGrow = 1;
            Rule(root);

            _status = Bar(root, "ION FLIGHT  ·  GEAR UP", K.Green);
            _warn = WarnBar(root, "NO CAUTIONS    ·    MAIN LOW AT 10%    ·    CABIN O2 FROM SHIP TANK", K.Green, K.OkBg);

            Section(root, "FLIGHT", "LIVE");
            var flight = Row(root, P(132));
            flight.style.marginBottom = P(10);
            var cSpeed = Cell(flight, 0.28f);
            Lbl(cSpeed, "SPEED", P(13), K.Label, false).style.marginLeft = P(14);
            var speedRow = Row(cSpeed); speedRow.style.marginLeft = P(14); speedRow.style.alignItems = Align.FlexEnd; speedRow.style.flexGrow = 1;
            _speed = Lbl(speedRow, "—", P(64), K.Cyan, true);
            _speedUnit = Lbl(speedRow, "m/s", P(22), K.CyanMid, true); _speedUnit.style.marginLeft = P(12); _speedUnit.style.marginBottom = P(10);
            _speedSub = Lbl(cSpeed, "HDG  —", P(16), K.Label, false); _speedSub.style.marginLeft = P(14); _speedSub.style.marginBottom = P(8);

            var cAlt = Cell(flight, 0.28f);
            Lbl(cAlt, "ALTITUDE  AGL", P(13), K.Label, false).style.marginLeft = P(14);
            var altRow = Row(cAlt); altRow.style.marginLeft = P(14); altRow.style.alignItems = Align.FlexEnd; altRow.style.flexGrow = 1;
            _alt = Lbl(altRow, "—", P(64), K.Cyan, true);
            _altUnit = Lbl(altRow, "", P(22), K.CyanMid, true); _altUnit.style.marginLeft = P(12); _altUnit.style.marginBottom = P(10);
            _altSub = Lbl(cAlt, "VS   —", P(16), K.Label, false); _altSub.style.marginLeft = P(14); _altSub.style.marginBottom = P(8);

            var cRng = Cell(flight, 0.24f);
            Lbl(cRng, "MOTHERSHIP", P(13), K.Label, false).style.marginLeft = P(14);
            var rngRow = Row(cRng); rngRow.style.marginLeft = P(14); rngRow.style.alignItems = Align.FlexEnd; rngRow.style.flexGrow = 1;
            _range = Lbl(rngRow, "—", P(64), K.White, true);
            _rangeUnit = Lbl(rngRow, "", P(22), K.CyanMid, true); _rangeUnit.style.marginLeft = P(12); _rangeUnit.style.marginBottom = P(10);
            _rangeSub = Lbl(cRng, "TETHER  —", P(16), K.White, false); _rangeSub.style.marginLeft = P(14); _rangeSub.style.marginBottom = P(8);

            var cAtt = Cell(flight, 0.20f);
            Lbl(cAtt, "ATTITUDE", P(13), K.Label, false).style.unityTextAlign = TextAnchor.MiddleCenter;
            _att = Lbl(cAtt, "P  —     —     R  —", P(16), K.White, true);
            _att.style.unityTextAlign = TextAnchor.MiddleCenter;
            _att.style.flexGrow = 1;
            _att.style.whiteSpace = WhiteSpace.Normal;

            Section(root, "FUEL", "MAIN  40 u    ·    RESERVE  100 u");
            var fuel = Row(root, P(84));
            fuel.style.marginBottom = P(10);
            var fMain = Cell(fuel, 0.5f);
            var fmTop = Row(fMain); fmTop.style.marginLeft = P(14); fmTop.style.marginRight = P(14); fmTop.style.marginTop = P(8);
            Lbl(fmTop, "MAIN  (FLIGHT)", P(13), K.Label, false);
            _mainNote = Lbl(fmTop, "LOW AT 10%", P(12), K.Label, false);
            _mainNote.style.flexGrow = 1; _mainNote.style.unityTextAlign = TextAnchor.MiddleRight;
            _mainFuel = Lbl(fMain, "—", P(28), K.White, true); _mainFuel.style.marginLeft = P(14);
            _mainBarFill = BarTrack(fMain);

            var fRes = Cell(fuel, 0.5f);
            var frTop = Row(fRes); frTop.style.marginLeft = P(14); frTop.style.marginRight = P(14); frTop.style.marginTop = P(8);
            Lbl(frTop, "RESERVE  (ROVER)", P(13), K.Label, false);
            _resNote = Lbl(frTop, "", P(12), K.Label, false);
            _resNote.style.flexGrow = 1; _resNote.style.unityTextAlign = TextAnchor.MiddleRight;
            _resFuel = Lbl(fRes, "—", P(28), K.White, true); _resFuel.style.marginLeft = P(14);
            _resBarFill = BarTrack(fRes);

            Section(root, "CONDITION", "CABIN");
            var cond = Row(root, P(88));
            var cO2 = Cell(cond, 0.34f);
            var o2Top = Row(cO2); o2Top.style.marginLeft = P(14); o2Top.style.marginRight = P(12); o2Top.style.marginTop = P(8);
            Lbl(o2Top, "CABIN  O2", P(12), K.Label, false);
            var o2Note = Lbl(o2Top, "OF  20 MIN  TANK", P(11), K.Label, false);
            o2Note.style.flexGrow = 1; o2Note.style.unityTextAlign = TextAnchor.MiddleRight;
            var o2Row = Row(cO2); o2Row.style.marginLeft = P(14); o2Row.style.alignItems = Align.FlexEnd; o2Row.style.flexGrow = 1;
            _o2 = Lbl(o2Row, "—", P(32), K.Cyan, true);
            _o2Unit = Lbl(o2Row, "min", P(16), K.CyanMid, true); _o2Unit.style.marginLeft = P(8); _o2Unit.style.marginBottom = P(4);
            _o2BarFill = BarTrack(cO2);

            var cHull = Cell(cond, 0.33f);
            var hTop = Row(cHull); hTop.style.marginLeft = P(14); hTop.style.marginRight = P(12); hTop.style.marginTop = P(8);
            Lbl(hTop, "HULL", P(12), K.Label, false);
            var hNote = Lbl(hTop, "INTEGRITY", P(11), K.Label, false);
            hNote.style.flexGrow = 1; hNote.style.unityTextAlign = TextAnchor.MiddleRight;
            var hRow = Row(cHull); hRow.style.marginLeft = P(14); hRow.style.alignItems = Align.FlexEnd; hRow.style.flexGrow = 1;
            _hull = Lbl(hRow, "—", P(32), K.Green, true);
            _hullUnit = Lbl(hRow, "%", P(16), K.CyanMid, true); _hullUnit.style.marginLeft = P(8); _hullUnit.style.marginBottom = P(4);
            _hullBarFill = BarTrack(cHull);

            var cGear = Cell(cond, 0.33f);
            var gTop = Row(cGear); gTop.style.marginLeft = P(14); gTop.style.marginRight = P(12); gTop.style.marginTop = P(8);
            Lbl(gTop, "GEAR  /  STATE", P(12), K.Label, false);
            _gearNote = Lbl(gTop, "FLIGHT", P(11), K.Label, false);
            _gearNote.style.flexGrow = 1; _gearNote.style.unityTextAlign = TextAnchor.MiddleRight;
            _gear = Lbl(cGear, "UP", P(32), K.White, true); _gear.style.marginLeft = P(14); _gear.style.flexGrow = 1;
        }

        void RefreshDocked()
        {
            var sh = ShuttleFlight.Instance;
            var s = SpaceFlightSettings.Active;
            var shuttle = s != null ? s.shuttle : null;

            Txt(_status, "DOCKED IN BAY  ·  GEAR STOWED  ·  SHIP");

            float main = ShuttleTanks.Main, mainCap = ShuttleTanks.MainCapacity;
            float res = ShuttleTanks.Reserve, resCap = ShuttleTanks.ReserveCapacity;
            float main01 = mainCap > 0.001f ? main / mainCap : 0f;
            float res01 = resCap > 0.001f ? res / resCap : 0f;
            bool mainLow = ShuttleTanks.IsLow01(main01);
            bool resLow = ShuttleTanks.IsLow01(res01);
            bool mainEmpty = main <= 0.001f;

            float o2MinCap = shuttle != null ? Mathf.Max(0.1f, shuttle.oxygenMinutes) : 20f;
            float o201 = 1f;
            if (sh != null && sh.Mission != null) o201 = Mathf.Clamp01(sh.Mission.oxygen01);
            float o2Min = o201 * o2MinCap;
            bool o2Low = o201 <= 0.10f;

            string warn;
            Color warnCol, warnBg;
            if (mainEmpty) { warn = "MAIN TANK EMPTY"; warnCol = K.Orange; warnBg = K.WarnBg; }
            else if (mainLow) { warn = "LOW MAIN FUEL"; warnCol = K.Orange; warnBg = K.WarnBg; }
            else if (o2Low) { warn = "LOW CABIN O2"; warnCol = K.Orange; warnBg = K.WarnBg; }
            else if (resLow) { warn = "LOW RESERVE"; warnCol = K.Yellow; warnBg = K.WarnBg; }
            else { warn = "NO CAUTIONS    ·    DOCKED IN BAY"; warnCol = K.Green; warnBg = K.OkBg; }
            Txt(_warn, warn);
            TxtColor(_warn, warnCol);
            if (_warn != null && _warn.parent != null) _warn.parent.style.backgroundColor = warnBg;

            Txt(_speed, "0"); Txt(_speedUnit, "m/s"); Txt(_speedSub, "HDG  —");
            Txt(_alt, "—"); Txt(_altUnit, ""); Txt(_altSub, "VS   —");
            Txt(_range, "DOCKED"); Txt(_rangeUnit, ""); Txt(_rangeSub, "TETHER  —");
            TxtColor(_rangeSub, K.Label);
            Txt(_att, "P  0.0°     —     R  0.0°");

            Txt(_mainFuel, $"{main:0} / {mainCap:0} u");
            TxtColor(_mainFuel, mainLow || mainEmpty ? K.Orange : K.White);
            Txt(_mainNote, mainEmpty ? "EMPTY" : mainLow ? "LOW" : "LOW AT 10%");
            TxtColor(_mainNote, mainLow || mainEmpty ? K.Orange : K.Label);
            SetFill(_mainBarFill, main01, mainLow || mainEmpty ? K.Orange : K.Cyan);

            Txt(_resFuel, $"{res:0} / {resCap:0} u");
            TxtColor(_resFuel, resLow ? K.Orange : K.White);
            Txt(_resNote, resLow ? "LOW" : res01 > 0.98f ? "FULL" : "");
            TxtColor(_resNote, resLow ? K.Orange : K.Label);
            SetFill(_resBarFill, res01, resLow ? K.Orange : K.Green);

            Txt(_o2, o2Min.ToString("0.0"));
            TxtColor(_o2, o2Low ? K.Orange : K.Cyan);
            SetFill(_o2BarFill, o201, o2Low ? K.Orange : K.Cyan);

            float hull = ShuttleTanks.Hull, hullCap = ShuttleTanks.HullCapacity;
            float hull01 = hullCap > 0.001f ? hull / hullCap : 1f;
            Txt(_hull, $"{hull01 * 100f:0}");
            TxtColor(_hull, hull01 < 0.5f ? K.Orange : K.Green);
            SetFill(_hullBarFill, hull01, hull01 < 0.5f ? K.Orange : K.Green);

            Txt(_gear, "STOWED");
            Txt(_gearNote, "DOCKED");
        }

        void RefreshMain()
        {
            var d = SpaceFlightDirector.Instance;
            var cap = SpaceFlightReadout.Capture();
            var sh = ShuttleFlight.Instance;
            var s = SpaceFlightSettings.Active;
            var shuttle = s != null ? s.shuttle : null;

            bool landed = TonysMoonLanding.ShuttleTouchedDown
                          || (sh != null && sh.CurrentPhase == ShuttleFlight.Phase.Landed);
            string gear = landed ? "DOWN" : "UP";
            string state = landed ? "LANDED" : "ION FLIGHT";

            float agl = float.PositiveInfinity;
            bool hasAgl = d != null && LandingHeightZone.TryAgl(d, out agl) && !float.IsInfinity(agl) && !float.IsNaN(agl);
            string body = "OPEN SPACE";
            if (hasAgl) body = "TONY'S MOON";
            Txt(_status, $"{state}  ·  GEAR {gear}  ·  {body}");

            float main = ShuttleTanks.Main, mainCap = ShuttleTanks.MainCapacity;
            float res = ShuttleTanks.Reserve, resCap = ShuttleTanks.ReserveCapacity;
            float main01 = mainCap > 0.001f ? main / mainCap : 0f;
            float res01 = resCap > 0.001f ? res / resCap : 0f;
            bool mainLow = ShuttleTanks.IsLow01(main01);
            bool resLow = ShuttleTanks.IsLow01(res01);
            bool mainEmpty = main <= 0.001f;
            bool resEmpty = res <= 0.001f;

            float o2MinCap = shuttle != null ? Mathf.Max(0.1f, shuttle.oxygenMinutes) : 20f;
            float o201 = 1f;
            if (sh != null && sh.Mission != null) o201 = Mathf.Clamp01(sh.Mission.oxygen01);
            else if (d != null)
            {
                // Fallback: some paths keep oxygen on the same mission record via ShuttleFlight even when Instance is mid-teardown.
            }
            float o2Min = o201 * o2MinCap;
            bool o2Low = o201 <= 0.10f;

            bool tetherWarn = sh != null && sh.InTetherWarning;
            bool outside = sh != null && sh.OutsideTether;

            string warn;
            Color warnCol, warnBg;
            if (mainEmpty) { warn = "MAIN TANK EMPTY"; warnCol = K.Orange; warnBg = K.WarnBg; }
            else if (outside) { warn = "OUTSIDE TETHER  ·  RETURN TO THE SHIP"; warnCol = K.Orange; warnBg = K.WarnBg; }
            else if (mainLow) { warn = "LOW MAIN FUEL"; warnCol = K.Orange; warnBg = K.WarnBg; }
            else if (o2Low) { warn = "LOW CABIN O2"; warnCol = K.Orange; warnBg = K.WarnBg; }
            else if (tetherWarn) { warn = "TETHER WARNING  ·  APPROACHING RANGE LIMIT"; warnCol = K.Yellow; warnBg = K.WarnBg; }
            else if (resLow && !resEmpty) { warn = "LOW RESERVE"; warnCol = K.Yellow; warnBg = K.WarnBg; }
            else { warn = "NO CAUTIONS    ·    MAIN LOW AT 10%    ·    CABIN O2 FROM SHIP TANK"; warnCol = K.Green; warnBg = K.OkBg; }
            Txt(_warn, warn);
            TxtColor(_warn, warnCol);
            if (_warn.parent != null) _warn.parent.style.backgroundColor = warnBg;

            Txt(_speed, string.IsNullOrEmpty(cap.speedText) ? $"{cap.speedMps:0}" : cap.speedText);
            Txt(_speedUnit, string.IsNullOrEmpty(cap.speedUnit) ? "m/s" : cap.speedUnit);
            Txt(_speedSub, $"HDG  {cap.headingDeg:000.0}°");

            if (hasAgl)
            {
                FormatAlt(agl, out string an, out string au);
                Txt(_alt, an); Txt(_altUnit, au);
                float vs = VerticalSpeed(d);
                Txt(_altSub, $"VS   {vs:+0.0;-0.0;0.0} m/s");
            }
            else
            {
                Txt(_alt, "—"); Txt(_altUnit, ""); Txt(_altSub, "VS   —");
            }

            double dist = sh != null ? sh.DistanceToMothership : 0;
            FormatRange((float)dist, out string rn, out string ru);
            Txt(_range, rn); Txt(_rangeUnit, ru);
            float tetherR = sh != null ? sh.TetherRadiusMeters : 0f;
            string tetherTxt = tetherR > 1f ? $"TETHER  {Mathf.Clamp01((float)(dist / tetherR)) * 100f:0}%" : "TETHER  —";
            if (outside) tetherTxt = "TETHER  OUT";
            Txt(_rangeSub, tetherTxt);
            TxtColor(_rangeSub, outside || tetherWarn ? K.Orange : K.White);

            float pitch = 0f, roll = 0f;
            if (d != null && d.Origin != null)
            {
                var q = d.Origin.FocusRotation;
                var fwd = q * Vector3.forward;
                pitch = Mathf.Asin(Mathf.Clamp(fwd.y, -1f, 1f)) * Mathf.Rad2Deg;
                roll = Vector3.SignedAngle(Vector3.up, q * Vector3.up, fwd);
            }
            Txt(_att, $"P {pitch:+0.0;-0.0;0.0}°    {cap.headingDeg:000}°    R {roll:+0.0;-0.0;0.0}°");

            Txt(_mainFuel, $"{main:0} / {mainCap:0} u");
            TxtColor(_mainFuel, mainLow || mainEmpty ? K.Orange : K.White);
            Txt(_mainNote, mainEmpty ? "EMPTY" : mainLow ? "LOW" : "LOW AT 10%");
            TxtColor(_mainNote, mainLow || mainEmpty ? K.Orange : K.Label);
            SetFill(_mainBarFill, main01, mainLow || mainEmpty ? K.Orange : K.Cyan);

            Txt(_resFuel, $"{res:0} / {resCap:0} u");
            TxtColor(_resFuel, resLow || resEmpty ? K.Orange : K.White);
            Txt(_resNote, resEmpty ? "EMPTY" : resLow ? "LOW" : res01 > 0.98f ? "FULL" : "");
            TxtColor(_resNote, resLow || resEmpty ? K.Orange : K.Label);
            SetFill(_resBarFill, res01, resLow || resEmpty ? K.Orange : K.Green);

            Txt(_o2, o2Min >= 10f ? o2Min.ToString("0.0") : o2Min.ToString("0.0"));
            TxtColor(_o2, o2Low ? K.Orange : K.Cyan);
            SetFill(_o2BarFill, o201, o2Low ? K.Orange : K.Cyan);

            float hull = ShuttleTanks.Hull, hullCap = ShuttleTanks.HullCapacity;
            float hull01 = hullCap > 0.001f ? hull / hullCap : 1f;
            Txt(_hull, $"{hull01 * 100f:0}");
            TxtColor(_hull, hull01 < 0.5f ? K.Orange : K.Green);
            SetFill(_hullBarFill, hull01, hull01 < 0.5f ? K.Orange : K.Green);

            Txt(_gear, gear);
            Txt(_gearNote, state);
        }

        static float VerticalSpeed(SpaceFlightDirector d)
        {
            if (d == null || d.Pilot == null) return 0f;
            var v = d.Pilot.Velocity;
            Vector3 up = Vector3.up;
            if (d.Origin != null) up = d.Origin.FocusRotation * Vector3.up;
            return Vector3.Dot(v, up);
        }

        static void FormatAlt(float metres, out string n, out string u)
        {
            if (metres >= 1000f) { n = (metres / 1000f).ToString(metres >= 10000f ? "0" : "0.00"); u = "km"; }
            else { n = metres.ToString("0"); u = "m"; }
        }

        static void FormatRange(float metres, out string n, out string u)
        {
            if (metres >= 1.0e6f) { n = (metres / 1000f).ToString("0"); u = "km"; }
            else if (metres >= 1000f) { n = (metres / 1000f).ToString("0.0"); u = "km"; }
            else { n = metres.ToString("0"); u = "m"; }
        }

        static void SetFill(VisualElement fill, float t01, Color col)
        {
            if (fill == null) return;
            fill.style.flexGrow = Mathf.Clamp01(t01);
            fill.style.backgroundColor = col;
            fill.style.display = t01 > 0.001f ? DisplayStyle.Flex : DisplayStyle.None;
        }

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

        static void Txt(Label l, string s) { if (l != null && !string.Equals(l.text, s)) l.text = s; }
        static void TxtColor(Label l, Color c) { if (l != null && l.style.color != new StyleColor(c)) l.style.color = c; }

        static void Rule(VisualElement parent)
        {
            var e = Div(parent);
            e.style.height = 2; e.style.backgroundColor = K.Grid;
            e.style.marginBottom = P(8);
        }

        static void Section(VisualElement parent, string title, string right)
        {
            var row = Row(parent, P(28));
            row.style.alignItems = Align.Center;
            row.style.backgroundColor = new Color(0.03f, 0.125f, 0.227f);
            row.style.marginBottom = P(6);
            var bar = Div(row); bar.style.width = P(4); bar.style.height = P(28); bar.style.backgroundColor = K.Cyan;
            var t = Lbl(row, title, P(13), K.Cyan, true); t.style.marginLeft = P(10);
            if (!string.IsNullOrEmpty(right))
            {
                var r = Lbl(row, right, P(13), K.Yellow, true);
                r.style.flexGrow = 1; r.style.unityTextAlign = TextAnchor.MiddleRight; r.style.marginRight = P(10);
            }
        }

        static Label Bar(VisualElement parent, string text, Color col)
        {
            var row = Row(parent, P(28));
            row.style.alignItems = Align.Center;
            row.style.backgroundColor = new Color(0.07f, 0.2f, 0.12f);
            row.style.marginBottom = P(6);
            var l = Lbl(row, text, P(13), col, false); l.style.marginLeft = P(12);
            return l;
        }

        static Label WarnBar(VisualElement parent, string text, Color col, Color bg)
        {
            var row = Row(parent, P(28));
            row.style.alignItems = Align.Center;
            row.style.backgroundColor = bg;
            row.style.marginBottom = P(10);
            Border(row, K.Grid, 1);
            var l = Lbl(row, text, P(13), col, false); l.style.marginLeft = P(14);
            return l;
        }

        static VisualElement Cell(VisualElement parent, float grow)
        {
            var e = Div(parent);
            e.style.flexGrow = grow;
            e.style.flexDirection = FlexDirection.Column;
            e.style.backgroundColor = K.BgDeep;
            e.style.marginRight = P(8);
            Border(e, K.Grid, 1);
            var accent = Div(e);
            accent.style.position = Position.Absolute;
            accent.style.left = 0; accent.style.top = 0; accent.style.bottom = 0;
            accent.style.width = P(4); accent.style.backgroundColor = K.Cyan;
            return e;
        }

        static VisualElement BarTrack(VisualElement parent)
        {
            var track = Div(parent);
            track.style.height = P(10);
            track.style.marginLeft = P(14); track.style.marginRight = P(14);
            track.style.marginTop = 4; track.style.marginBottom = P(8);
            track.style.backgroundColor = K.BarBg;
            track.style.flexDirection = FlexDirection.Row;
            Border(track, K.CyanDim, 1);
            var fill = Div(track);
            fill.style.height = Length.Percent(100);
            fill.style.flexGrow = 0;
            fill.style.backgroundColor = K.Cyan;
            return fill;
        }
    }
}
