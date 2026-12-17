using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// Control hints shown as plain bulleted text directly under the objective tracker: same left edge, 440 px layout width, 0.75 scale and
    /// Jost style as ObjectiveHud, no background box. Keys are bold in the heading colour. Sources, in order:
    ///  1. the idle / control prompt (flight keys, seat hints, "take the controls", autopilot status), published every frame by InteractionPromptHud;
    ///  2. the Land / Dock / take-off / auto-land banner (SpaceTargetHud dock banner: "Press [Space] to take off ...", "Tap [LeftCtrl] to auto-land");
    ///  3. the touchdown message (TonysMoonLanding toast), turned into bullets for its original 6 s;
    ///  4. the on-foot key line (InteractionPromptHud bottom / helmet hints).
    /// Show / hide conditions and timing stay with the publishing system; nothing about when hints appear changes.
    /// </summary>
    public sealed class ControlHintsHud : MonoBehaviour
    {
        const float PanelScale = 0.75f;   // same as ObjectiveHud's panel scale
        float _scale = PanelScale;        // PanelScale * hints scale (SpaceFlightSettings.ftl.controlHintsScale, default 1 = objective-panel size)

        static float HintsScale()
        {
            var s = DMI.Xenoarch.SpaceFlight.SpaceFlightSettings.Active;
            return s != null && s.ftl != null ? Mathf.Clamp(s.ftl.controlHintsScale, 0.5f, 2f) : 1f;
        }

        /// <summary>Scale the list relative to the objective panel's 0.75 (font, dots, spacing, padding and width all scale together).</summary>
        void ApplyScale()
        {
            float k = PanelScale * HintsScale();
            if (Mathf.Approximately(k, _scale) && _box.resolvedStyle.scale.value.x == k) return;
            _scale = k;
            _box.style.scale = new Scale(new Vector2(k, k));
        }

        static ControlHintsHud _instance;
        static string _text;
        static float _opacity = 1f;
        static int _frame = -10;
        static string _banner;
        static int _bannerFrame = -10;
        static string _foot;
        static int _footFrame = -10;
        static string[] _timed;
        static float _timedUntil = -1f;

        /// <summary>Height (reference px) the hint list takes under the objective tracker, 0 while hidden.</summary>
        public static float ReservedHeight { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            _instance = null; _text = null; _opacity = 1f; _frame = -10;
            _banner = null; _bannerFrame = -10; _foot = null; _footFrame = -10; _timed = null; _timedUntil = -1f;
            ReservedHeight = 0f;
        }

        static bool EnsureInstance()
        {
            if (_instance != null) return true;
            var rt = DMI.Xenoarch.Core.XenoarchRuntime.Instance;
            if (rt == null) return false;
            var go = new GameObject("[Control Hints HUD]");
            go.transform.SetParent(rt.transform, false);
            go.AddComponent<ControlHintsHud>();
            return _instance != null;
        }

        /// <summary>Called every frame by InteractionPromptHud with the prompt text it would show in its centre box. Returns true when this list
        /// shows it, so the centre box can be hidden.</summary>
        public static bool Publish(string text, float opacity)
        {
            if (string.IsNullOrEmpty(text) || UIState.BlocksGameplay) return false;
            if (!EnsureInstance()) return false;
            _text = text;
            _opacity = Mathf.Clamp01(opacity);
            _frame = Time.frameCount;
            return true;
        }

        /// <summary>Land / Dock / take-off / auto-land banner text. Called every frame while the banner would show; returns true when the list shows it.</summary>
        public static bool PublishBanner(string text)
        {
            if (string.IsNullOrEmpty(text) || UIState.BlocksGameplay) return false;
            if (!EnsureInstance()) return false;
            _banner = text;
            _bannerFrame = Time.frameCount;
            return true;
        }

        /// <summary>On-foot key line ("WASD move   Shift sprint ..."). Called every frame while that line would show; returns true when the list shows it.</summary>
        public static bool PublishFootHints(string text)
        {
            if (string.IsNullOrEmpty(text) || UIState.BlocksGameplay) return false;
            if (!EnsureInstance()) return false;
            _foot = text;
            _footFrame = Time.frameCount;
            return true;
        }

        /// <summary>A timed hint (touchdown): shown for <paramref name="seconds"/>, then hidden. Items are split on the middle dot.</summary>
        public static void ShowTimed(string text, float seconds)
        {
            if (string.IsNullOrEmpty(text) || !Application.isPlaying) return;
            if (!EnsureInstance()) return;
            _timed = Split(text);
            _timedUntil = Time.unscaledTime + seconds;
        }

        static string[] Split(string text)
        {
            var list = new List<string>();
            foreach (var raw in text.Split(new[] { "  \u00b7  ", " \u00b7 ", "\u00b7" }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                var s = raw.Trim();
                if (s.Length > 0) list.Add(s);
            }
            return list.ToArray();
        }

        UIDocument _doc;
        VisualElement _box;
        string _shown;
        int _count;

        void OnEnable()
        {
            _instance = this;
            var host = new GameObject("[Control Hints Document]");
            host.transform.SetParent(transform, false);
            _doc = host.AddComponent<UIDocument>();
            _doc.panelSettings = XenoarchUI.LoadPanelSettings();
            _doc.sortingOrder = 19;
            var r = _doc.rootVisualElement;
            r.Clear();
            XenoarchUI.FillRoot(r);
            r.pickingMode = PickingMode.Ignore;
            var uss = Resources.Load<StyleSheet>("UI/Xenoarch");
            if (uss != null && !r.styleSheets.Contains(uss)) r.styleSheets.Add(uss);

            _box = new VisualElement { pickingMode = PickingMode.Ignore };
            _box.style.position = Position.Absolute;
            _box.style.left = HudLayout.Margin;
            _box.style.top = HudLayout.Margin;
            _box.style.width = 440f;
            _box.style.paddingLeft = 18f; _box.style.paddingRight = 16f;   // 2 px edge + 16 px padding like .xa-obj
            _box.style.scale = new Scale(new Vector2(PanelScale, PanelScale));
            _box.style.transformOrigin = new TransformOrigin(0, 0);
            _box.style.display = DisplayStyle.None;
            r.Add(_box);
        }

        void OnDisable()
        {
            if (_instance == this) _instance = null;
            ReservedHeight = 0f;
        }

        void Update()
        {
            if (_box == null) return;
            int f = Time.frameCount;
            bool blocked = UIState.BlocksGameplay;
            // stale if the publisher stopped publishing (disabled, or nothing to show)
            bool mainOn = _text != null && f - _frame <= 1 && _opacity > 0.01f;
            bool bannerOn = false;   // the Land / Dock / take-off / auto-land banner is shown centred on screen again (SpaceTargetHud), not in this list
            bool footOn = _foot != null && f - _footFrame <= 1;
            bool timedOn = _timed != null && Time.unscaledTime < _timedUntil;
            if (blocked || !(mainOn || bannerOn || footOn || timedOn))
            {
                if (_box.style.display != DisplayStyle.None) _box.style.display = DisplayStyle.None;
                ReservedHeight = 0f;
                return;
            }

            var items = new List<string>();
            if (mainOn) items.AddRange(Split(_text));
            if (bannerOn) foreach (var b in BannerItems(_banner)) if (!Contains(items, b)) items.Add(b);
            if (timedOn) foreach (var t in _timed) if (!Contains(items, t)) items.Add(t);
            if (footOn) foreach (var raw in Regex.Split(_foot.Trim(), @"\s{2,}")) { var s = raw.Trim(); if (s.Length > 0 && !Contains(items, s)) items.Add(s); }

            string key = string.Join("\n", items);
            if (key != _shown) { _shown = key; Rebuild(items); }

            ApplyScale();
            FitToObjectivePanel();
            _box.style.display = DisplayStyle.Flex;
            _box.style.opacity = mainOn && !(bannerOn || footOn || timedOn) ? _opacity : 1f;
            float top = Mathf.Max(ObjectiveHud.Bottom, HudLayout.TopInset > 0f ? HudLayout.TopStart : HudLayout.Margin) + HudLayout.Gap * 0.6f;
            _box.style.top = top;
            // never run off the bottom of the screen
            float panelH = _box.parent != null ? _box.parent.layout.height : 0f;
            if (float.IsNaN(panelH) || panelH < 10f) panelH = HudLayout.RefHeight;
            _box.style.maxHeight = Mathf.Max(40f, (panelH - top - HudLayout.Margin) / Mathf.Max(0.01f, _scale));
            _box.style.overflow = Overflow.Hidden;
            float h = _box.resolvedStyle.height;
            if (float.IsNaN(h) || h < 1f) h = 24f * _count;
            ReservedHeight = h * _scale + HudLayout.Gap;   // scaled height, so the dock banner slot below stacks under the taller list
        }

        /// <summary>Left edge and width follow the objective panel's actual rect, so the list is left-aligned with it and never wider.</summary>
        void FitToObjectivePanel()
        {
            var pr = ObjectiveHud.PanelRect;
            float left = HudLayout.Margin, visW = 440f * PanelScale;
            if (pr.width > 10f && !float.IsNaN(pr.width)) { left = pr.xMin; visW = pr.width; }
            _box.style.left = left;
            _box.style.width = visW / Mathf.Max(0.01f, _scale);
            _box.style.paddingLeft = 2f; _box.style.paddingRight = 4f;
        }

        static bool Contains(List<string> list, string s)
        {
            foreach (var x in list) if (string.Equals(x, s, System.StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static readonly Regex BracketPrompt = new Regex(
            @"^(?<verb>Press|Tap|Hold)\s+\[\s*(?<key>[^\]]+?)\s*\]\s+(?:to\s+)?(?<rest>.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex ThenKey = new Regex(
            @",?\s+then\s+\[\s*(?<key>[^\]]+?)\s*\]\s+(?:to\s+)?(?<rest>.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

        /// <summary>"Press [Space] to take off from X" -> "Space: Take off from X"; "Press [R] to take the helm, then [Space] to take off" -> two bullets.</summary>
        static IEnumerable<string> BannerItems(string text)
        {
            var m = BracketPrompt.Match(text.Trim());
            if (!m.Success) { yield return text.Trim(); yield break; }
            string verb = m.Groups["verb"].Value, key = m.Groups["key"].Value.Trim(), rest = m.Groups["rest"].Value.Trim();
            var then = ThenKey.Match(rest);
            string first = then.Success ? rest.Substring(0, then.Index).Trim().TrimEnd(',') : rest;
            bool plain = verb.Equals("Press", System.StringComparison.OrdinalIgnoreCase);
            yield return key + ": " + (plain ? "" : verb + " to ") + Cap(first);
            if (then.Success) yield return then.Groups["key"].Value.Trim() + ": " + Cap(then.Groups["rest"].Value.Trim());
        }

        static readonly Regex KeyLead = new Regex(
            @"^(?<k>(?:(?:Hold|Tap|Press)\s+)?(?:WASD|W/S|A/D|Q/E|Z/X|F\d{1,2}|Left\s?Ctrl|Right\s?Ctrl|Left\s?Shift|Right\s?Shift|Left\s?Alt|Right\s?Alt|[A-Z]\d?(?:/[A-Z]\d?)?|Space|Shift|Ctrl|Alt|Mouse|Wheel|RMB|LMB)(?:\s*\+\s*(?:click|[A-Z]\d?))?(?:\s+then\s+(?:[A-Z]\d?|Space))?)(?<sep>:|\s)(?<rest>.*)$",
            RegexOptions.Compiled);
        static readonly Regex BracketKey = new Regex(@"\[\s*([^\]]+?)\s*\]", RegexOptions.Compiled);

        void Rebuild(List<string> items)
        {
            _box.Clear();
            _count = items.Count;
            string keyCol = "#" + ColorUtility.ToHtmlStringRGB(XenoarchPalette.Heading);
            foreach (var item in items)
            {
                var row = new VisualElement { pickingMode = PickingMode.Ignore };
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.FlexStart;
                row.style.marginBottom = 2f;

                var dot = new Label("\u2022") { pickingMode = PickingMode.Ignore };
                dot.AddToClassList("xa-obj__line");
                dot.style.color = XenoarchPalette.Highlight;
                dot.style.width = 12f;
                dot.style.marginLeft = 0f; dot.style.marginRight = 5f; dot.style.paddingLeft = 0f;
                dot.style.flexShrink = 0;
                dot.style.unityFontStyleAndWeight = FontStyle.Bold;
                row.Add(dot);

                var lab = new Label(Format(item, keyCol)) { pickingMode = PickingMode.Ignore, enableRichText = true };
                lab.AddToClassList("xa-obj__line");
                lab.style.marginLeft = 0f; lab.style.paddingLeft = 0f;   // sit right beside the bullet (the USS class indents lines by 28 px)
                lab.style.whiteSpace = WhiteSpace.Normal;
                lab.style.flexShrink = 1;
                row.Add(lab);
                _box.Add(row);
            }
        }

        static string Esc(string s) => s.Replace("<", "\u003c").Replace(">", "\u003e");

        /// <summary>"E: Stand up" / "V: chase view" / "W/S thrust" / "Mouse: pitch": the key part in the heading colour, bold.
        /// Any "[Key]" inside the text is highlighted too.</summary>
        static string Format(string item, string keyCol)
        {
            string outp;
            var m = KeyLead.Match(item);
            if (!m.Success) outp = Esc(item);
            else
            {
                string k = Esc(m.Groups["k"].Value), sep = m.Groups["sep"].Value, rest = Esc(m.Groups["rest"].Value);
                outp = "<color=" + keyCol + "><b>" + k + "</b></color>" + (sep == ":" ? ":" : " ") + rest;
            }
            return BracketKey.Replace(outp, mm => "<color=" + keyCol + "><b>" + mm.Groups[1].Value + "</b></color>");
        }
    }
}
