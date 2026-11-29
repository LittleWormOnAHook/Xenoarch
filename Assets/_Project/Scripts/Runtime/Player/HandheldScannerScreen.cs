using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.UI;

namespace DMI.Xenoarch.Player
{
    /// <summary>
    /// Runtime live-readings display for the Handheld Scanner's Screen plane. Applied on the spawned
    /// instance only; the prefab asset is not edited. Driven by <see cref="SurfaceScannerTool"/> pulse
    /// and sweep data, drawn in the XenoarchPalette.
    /// </summary>
    public sealed class HandheldScannerScreen : MonoBehaviour
    {
        const int RtWidth = 512;
        const int RtHeight = 288;
        const float RefreshHz = 12f;

        RenderTexture _rt;
        Material _mat;
        Texture2D _page;
        Color32[] _pixels;
        Font _font;
        float _nextDraw;
        Renderer _screen;

        static readonly Color32 Bg = C(XenoarchPalette.PanelDeep);
        static readonly Color32 Ink = C(XenoarchPalette.Text);
        static readonly Color32 Dim = C(XenoarchPalette.SecondaryText);
        static readonly Color32 Accent = C(XenoarchPalette.Highlight);
        static readonly Color32 Title = C(XenoarchPalette.Primary);
        static readonly Color32 Warn = C(XenoarchPalette.WarnText);
        static readonly Color32 BarBg = C(XenoarchPalette.PanelDark);
        static readonly Color32 Frame = C(XenoarchPalette.Frame);

        static Color32 C(Color c) => new Color32(
            (byte)Mathf.RoundToInt(c.r * 255f),
            (byte)Mathf.RoundToInt(c.g * 255f),
            (byte)Mathf.RoundToInt(c.b * 255f),
            255);

        public void Attach(GameObject heldRoot)
        {
            _screen = FindScreen(heldRoot != null ? heldRoot.transform : transform);
            if (_screen == null) return;
            BuildMaterial();
        }

        void OnDestroy()
        {
            if (_rt != null) { _rt.Release(); Destroy(_rt); }
            if (_mat != null) Destroy(_mat);
            if (_page != null) Destroy(_page);
        }

        void LateUpdate()
        {
            if (_screen == null || _page == null) return;
            if (Time.unscaledTime < _nextDraw) return;
            _nextDraw = Time.unscaledTime + 1f / RefreshHz;
            Draw();
        }

        static Renderer FindScreen(Transform root)
        {
            if (root == null) return null;
            var t = FindNamed(root, "Screen");
            if (t != null)
            {
                var r = t.GetComponent<Renderer>();
                if (r != null) return r;
            }
            // Fallback: a lone added Plane/Quad under the tool (Unity built-in plane mesh).
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null || mf.sharedMesh == null) continue;
                if (mf.sharedMesh.name == "Plane" || mf.sharedMesh.name == "Quad")
                {
                    var r = mf.GetComponent<Renderer>();
                    if (r != null) return r;
                }
            }
            return null;
        }

        static Transform FindNamed(Transform t, string name)
        {
            if (t.name == name) return t;
            for (int i = 0; i < t.childCount; i++)
            {
                var f = FindNamed(t.GetChild(i), name);
                if (f != null) return f;
            }
            return null;
        }

        void BuildMaterial()
        {
            _rt = new RenderTexture(RtWidth, RtHeight, 0, RenderTextureFormat.ARGB32)
            {
                name = "HeldScannerScreen",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _rt.Create();
            _page = new Texture2D(RtWidth, RtHeight, TextureFormat.RGBA32, false)
            {
                name = "HeldScannerScreenPage",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            _pixels = new Color32[RtWidth * RtHeight];

            var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture") ?? Shader.Find("Sprites/Default");
            _mat = new Material(shader) { name = "HeldScannerScreenLive", hideFlags = HideFlags.HideAndDontSave };
            if (_mat.HasProperty("_BaseMap")) _mat.SetTexture("_BaseMap", _rt);
            if (_mat.HasProperty("_MainTex")) _mat.SetTexture("_MainTex", _rt);
            if (_mat.HasProperty("_BaseColor")) _mat.SetColor("_BaseColor", Color.white);
            if (_mat.HasProperty("_EmissionMap"))
            {
                _mat.EnableKeyword("_EMISSION");
                _mat.SetTexture("_EmissionMap", _rt);
                _mat.SetColor("_EmissionColor", Color.white * 1.4f);
            }
            _screen.sharedMaterial = _mat;
            _screen.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _screen.receiveShadows = false;

            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf")
                    ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
            Draw();
        }

        void Draw()
        {
            Fill(Bg);
            FrameRect(0, 0, RtWidth, RtHeight, 3, Frame);

            var scan = SurfaceScannerTool.Active;
            bool on = scan != null && scan.Equipped;
            string mode = !on ? "STANDBY" : scan.Sweeping ? "SWEEP" : scan.Refined ? "REFINED" : "SCAN";
            Color32 modeCol = !on ? Dim : scan.Sweeping || scan.Refined ? Accent : Title;
            Text(16, RtHeight - 36, "SCANNER", Title, 18);
            Text(RtWidth - 170, RtHeight - 36, mode, modeCol, 18);
            HLine(10, RtHeight - 46, RtWidth - 20, Frame);

            if (!on)
            {
                Text(16, RtHeight - 90, "No unit equipped.", Dim, 16);
                Blit();
                return;
            }

            float signal = 0f, range = 0f, bearing = 0f, depth = 0f;
            bool hasRange = false, hasBearing = false, hasDepth = false, hasSignal = false;
            string status;

            if (scan.Sweeping)
            {
                signal = scan.SweepSignal;
                hasSignal = true;
                if (scan.SweepAimed && scan.SweepDistance > 0f) { range = scan.SweepDistance; hasRange = true; }
                var blips = scan.SweepBlips;
                if (blips != null)
                {
                    for (int i = 0; i < blips.Count; i++)
                    {
                        if (!blips[i].closest) continue;
                        bearing = blips[i].headingDeg;
                        hasBearing = true;
                        range = blips[i].rangeM;
                        hasRange = true;
                        break;
                    }
                }
                status = hasSignal && signal > 0.01f
                    ? $"Aim signal {Mathf.RoundToInt(signal * 100f)}%"
                    : scan.SweepAimed ? "No signal at aim point." : "Aim at the ground.";
            }
            else
            {
                if (scan.HasLastFix)
                {
                    signal = scan.LastSignal01;
                    range = scan.LastDistanceM;
                    bearing = scan.LastBearingRel;
                    depth = scan.LastDepthM;
                    hasSignal = hasRange = hasBearing = hasDepth = true;
                }
                status = string.IsNullOrEmpty(scan.LastReading) ? "Ready. Pulse LMB." : FirstLines(scan.LastReading, 2);
            }

            Text(16, RtHeight - 78, "SIG", Dim, 16);
            Bar(70, RtHeight - 84, RtWidth - 170, 22, signal, hasSignal);
            Text(RtWidth - 90, RtHeight - 78, hasSignal ? $"{Mathf.RoundToInt(signal * 100f)}%" : "--", hasSignal ? Accent : Dim, 16);

            Text(16, RtHeight - 116, "RNG", Dim, 16);
            Text(70, RtHeight - 116, hasRange ? $"{range:0.0} m" : "--", Ink, 16);

            Text(16, RtHeight - 148, "BRG", Dim, 16);
            Text(70, RtHeight - 148, hasBearing ? BearingText(bearing) : "--", Ink, 16);

            Text(16, RtHeight - 180, "DEP", Dim, 16);
            Text(70, RtHeight - 180, hasDepth ? $"{Mathf.Max(0f, depth):0.0} m" : "--", Ink, 16);

            HLine(10, 88, RtWidth - 20, Frame);
            Text(16, 56, status, status != null && status.IndexOf("No signal") >= 0 ? Warn : Dim, 15);

            Blit();
        }

        static string FirstLines(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int cut = 0, lines = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] != '\n') continue;
                lines++;
                if (lines >= n) { cut = i; break; }
            }
            if (cut <= 0) return s.Length > 90 ? s.Substring(0, 90) : s;
            return s.Substring(0, cut);
        }

        static string BearingText(float rel)
        {
            float a = Mathf.Abs(rel);
            if (a < 12f) return "AHEAD";
            if (a > 150f) return "BEHIND";
            string side = rel > 0f ? "R" : "L";
            return $"{a:0} deg {side}";
        }

        void Fill(Color32 c)
        {
            for (int i = 0; i < _pixels.Length; i++) _pixels[i] = c;
        }

        void FrameRect(int x, int y, int w, int h, int t, Color32 c)
        {
            Box(x, y, w, t, c);
            Box(x, y + h - t, w, t, c);
            Box(x, y, t, h, c);
            Box(x + w - t, y, t, h, c);
        }

        void HLine(int x, int y, int w, Color32 c) => Box(x, y, w, 2, c);

        void Bar(int x, int y, int w, int h, float t01, bool on)
        {
            Box(x, y, w, h, BarBg);
            FrameRect(x, y, w, h, 1, Frame);
            if (!on) return;
            int fill = Mathf.Clamp(Mathf.RoundToInt((w - 4) * Mathf.Clamp01(t01)), 0, w - 4);
            if (fill > 0) Box(x + 2, y + 2, fill, h - 4, t01 >= 0.6f ? Title : Accent);
        }

        void Box(int x, int y, int w, int h, Color32 c)
        {
            int x0 = Mathf.Max(0, x), y0 = Mathf.Max(0, y);
            int x1 = Mathf.Min(RtWidth, x + w), y1 = Mathf.Min(RtHeight, y + h);
            for (int py = y0; py < y1; py++)
            {
                int row = py * RtWidth;
                for (int px = x0; px < x1; px++) _pixels[row + px] = c;
            }
        }

        void Text(int x, int y, string s, Color32 color, int size)
        {
            if (_font == null || string.IsNullOrEmpty(s)) return;
            // y is top of the line in texture space (0 = bottom). Font pixels are y-up from a baseline.
            _font.RequestCharactersInTexture(s, size, FontStyle.Normal);
            int cx = x;
            int baseline = y - size + 4;
            for (int i = 0; i < s.Length; i++)
            {
                if (!_font.GetCharacterInfo(s[i], out var ch, size, FontStyle.Normal)) continue;
                BlitGlyph(ch, cx, baseline, color);
                cx += ch.advance;
                if (cx >= RtWidth - 8) break;
            }
        }

        void BlitGlyph(CharacterInfo ch, int ox, int oy, Color32 color)
        {
            var tex = _font.material != null ? _font.material.mainTexture as Texture2D : null;
            if (tex == null) return;
            int gw = ch.glyphWidth, gh = ch.glyphHeight;
            if (gw <= 0 || gh <= 0) return;
            // CharacterInfo uv is bottom-left origin in the font atlas.
            float u0 = ch.uvBottomLeft.x, v0 = ch.uvBottomLeft.y;
            float u1 = ch.uvTopRight.x, v1 = ch.uvTopRight.y;
            int minX = ox + ch.minX, minY = oy + ch.minY;
            for (int gy = 0; gy < gh; gy++)
            {
                float tv = gh == 1 ? v0 : Mathf.Lerp(v0, v1, (gy + 0.5f) / gh);
                int py = minY + gy;
                if (py < 0 || py >= RtHeight) continue;
                int row = py * RtWidth;
                for (int gx = 0; gx < gw; gx++)
                {
                    float tu = gw == 1 ? u0 : Mathf.Lerp(u0, u1, (gx + 0.5f) / gw);
                    int px = minX + gx;
                    if (px < 0 || px >= RtWidth) continue;
                    var s = tex.GetPixelBilinear(tu, tv);
                    if (s.a < 0.12f) continue;
                    byte a = (byte)Mathf.RoundToInt(s.a * 255f);
                    var d = _pixels[row + px];
                    _pixels[row + px] = new Color32(
                        (byte)((color.r * a + d.r * (255 - a)) / 255),
                        (byte)((color.g * a + d.g * (255 - a)) / 255),
                        (byte)((color.b * a + d.b * (255 - a)) / 255),
                        255);
                }
            }
        }

        void Blit()
        {
            _page.SetPixels32(_pixels);
            _page.Apply(false, false);
            Graphics.Blit(_page, _rt);
        }
    }
}
