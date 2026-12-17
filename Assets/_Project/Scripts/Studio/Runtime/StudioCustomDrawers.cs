using System;
using System.Collections.Generic;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Studio
{
    /// <summary>
    /// Drawers for custom Studio tabs, keyed by tab id. The tab is registered in <see cref="StudioBuiltinTabs"/> (runtime
    /// assembly, so it survives <see cref="StudioRegistry.Reset"/>); the drawing code registers itself here. Today the editor
    /// (PlanetStudioDrawers) fills it; a future in-game panel can register its own drawers for the same ids.
    /// </summary>
    public static class StudioCustomDrawers
    {
        static readonly Dictionary<string, Action<VisualElement>> Map = new Dictionary<string, Action<VisualElement>>();

        public static void Set(string tabId, Action<VisualElement> draw)
        {
            if (string.IsNullOrEmpty(tabId)) return;
            if (draw == null) Map.Remove(tabId); else Map[tabId] = draw;
        }

        public static bool Has(string tabId) => tabId != null && Map.ContainsKey(tabId);

        /// <summary>Draws the tab into <paramref name="root"/>; shows a short note when no drawer is registered.</summary>
        public static void Draw(string tabId, VisualElement root)
        {
            if (root == null) return;
            if (tabId != null && Map.TryGetValue(tabId, out var d) && d != null) { d(root); return; }
            var l = new Label("No drawer is registered for this panel here (the Planets & Terrain panels are drawn by the editor Studio).");
            l.style.whiteSpace = WhiteSpace.Normal;
            root.Add(l);
        }
    }
}
