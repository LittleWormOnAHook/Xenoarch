using System;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Materials;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// Phase 2 M3: small UI Toolkit pieces shared by the Nav "Resource survey" view and the orbital scanner overlay
    /// panels. Classes (xa-svy__*) live in Resources/UI/Xenoarch.uss and use the Morpheus palette variables.
    /// </summary>
    public static class SurveyWidgets
    {
        /// <summary>Section header bar: title on the left, optional dim counter on the right (same look as .xa-term__h).</summary>
        public static VisualElement Head(VisualElement parent, string left, string right = null)
        {
            var h = new VisualElement(); h.AddToClassList("xa-m-head");
            var l = new Label(left.ToUpperInvariant()); l.AddToClassList("xa-m-head__title"); h.Add(l);
            if (!string.IsNullOrEmpty(right)) { var r = new Label(right.ToUpperInvariant()); r.AddToClassList("xa-m-head__right"); h.Add(r); }
            parent.Add(h); return h;
        }

        public static string LevelWord(SurveyLevel l) => l switch
        {
            SurveyLevel.Sampled => "Sampled", SurveyLevel.Surveyed => "Surveyed", SurveyLevel.Mapped => "Mapped", _ => "Unsurveyed",
        };

        public static string LevelClass(SurveyLevel l) => "xa-svy__chip--" + l.ToString().ToLowerInvariant();

        public static Label LevelChip(SurveyLevel l)
        {
            var c = new Label(LevelWord(l).ToUpperInvariant());
            c.AddToClassList("xa-svy__chip"); c.AddToClassList(LevelClass(l));
            return c;
        }

        public static string BandClass(AbundanceBand b) => b.ToString().ToLowerInvariant();

        /// <summary>Material icon straight from its definition (no accent corner), or an empty square.</summary>
        public static VisualElement MatIcon(string itemId, string cls = "xa-svy__matico")
        {
            var img = new VisualElement { pickingMode = PickingMode.Ignore }; img.AddToClassList(cls);
            var s = XenoarchRuntime.Session;
            if (s != null && !string.IsNullOrEmpty(itemId) && s.Items.TryGetItem(itemId, out var d) && d != null && d.icon != null)
                img.style.backgroundImage = new StyleBackground(d.icon);
            return img;
        }

        /// <summary>Abundance band word + thin bar. <paramref name="abundance01"/> = fill.</summary>
        public static VisualElement BandCell(AbundanceBand band, float abundance01)
        {
            var c = new VisualElement();
            var t = new Label(ResourceProfiles.BandText(band).ToUpperInvariant()); t.AddToClassList("xa-svy__band"); t.AddToClassList("xa-svy__band--" + BandClass(band)); c.Add(t);
            var bar = new VisualElement(); bar.AddToClassList("xa-svy__bar");
            var f = new VisualElement(); f.AddToClassList("xa-svy__bar-fill"); f.AddToClassList("xa-svy__bar-fill--" + BandClass(band));
            f.style.width = Length.Percent(Mathf.Clamp01(abundance01) * 100f);
            bar.Add(f); c.Add(bar);
            return c;
        }

        public static Label Plain(string text, params string[] classes)
        {
            var l = new Label(text);
            if (classes == null || classes.Length == 0) l.AddToClassList("xa-svy__none");
            else foreach (var c in classes) l.AddToClassList(c);
            return l;
        }

        /// <summary>72 px slot: material icon with an optional caption (band) in the corner.</summary>
        public static VisualElement Slot(string itemId, string caption)
        {
            var s = new VisualElement(); s.AddToClassList("xa-svy__slot");
            s.Add(MatIcon(itemId, "xa-svy__slot-ico"));
            if (!string.IsNullOrEmpty(caption)) { var c = new Label(caption); c.AddToClassList("xa-svy__slot-cap"); s.Add(c); }
            return s;
        }

        public static Button FilterChip(string text, bool on, Action click, string itemId = null)
        {
            var b = new Button(click) { text = "" }; b.AddToClassList("xa-svy__fchip");
            if (on) b.AddToClassList("xa-svy__fchip--on");
            if (!string.IsNullOrEmpty(itemId)) b.Add(MatIcon(itemId, "xa-svy__fchip-ico"));
            var l = new Label(text.ToUpperInvariant()); l.pickingMode = PickingMode.Ignore; b.Add(l);
            return b;
        }

        public static string Clock(float seconds)
        {
            int s = Mathf.Max(0, Mathf.FloorToInt(seconds));
            return $"{s / 3600}:{(s / 60) % 60:00}:{s % 60:00}";
        }
    }
}
