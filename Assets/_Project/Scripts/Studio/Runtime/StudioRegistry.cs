using System;
using System.Collections.Generic;
using System.Linq;

namespace DMI.Xenoarch.Studio
{
    /// <summary>All Studio tabs. Built-ins register on first access; other code can call <see cref="Register"/>.</summary>
    public static class StudioRegistry
    {
        static readonly List<StudioTab> Tabs = new List<StudioTab>();
        static bool _builtins;

        public static IReadOnlyList<StudioTab> All
        {
            get { EnsureBuiltins(); return Tabs; }
        }

        public static void Register(StudioTab tab)
        {
            if (tab == null || string.IsNullOrEmpty(tab.Id)) return;
            Tabs.RemoveAll(t => t.Id == tab.Id);
            Tabs.Add(tab);
            Tabs.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
        }

        public static StudioTab Find(string id) => All.FirstOrDefault(t => t.Id == id);

        /// <summary>Categories in tab order (first tab of each category decides the category's position).</summary>
        public static List<string> Categories() => All.Select(t => t.Category).Distinct().ToList();

        public static void Reset() { Tabs.Clear(); _builtins = false; StudioFieldBuilder.ClearCache(); }

        static void EnsureBuiltins()
        {
            if (_builtins) return;
            _builtins = true;
            StudioBuiltinTabs.RegisterAll();
        }
    }
}
