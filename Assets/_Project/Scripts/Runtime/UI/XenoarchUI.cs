using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// UI Toolkit helpers shared by the placeholder screens. All UXML/USS/PanelSettings live in Resources/UI so screens
    /// can be created from code on any GameObject (scenes only carry the screen component).
    /// </summary>
    public static class XenoarchUI
    {
        public const string PanelSettingsResource = "UI/XenoarchPanelSettings";
        static PanelSettings _fallback;

        public static PanelSettings LoadPanelSettings()
        {
            var ps = Resources.Load<PanelSettings>(PanelSettingsResource);
            if (ps != null) return ps;
            if (_fallback == null)
            {
                Debug.LogWarning($"[Xenoarch] UI: Resources/{PanelSettingsResource} missing (run Xenoarch/Setup); using a runtime PanelSettings");
                _fallback = ScriptableObject.CreateInstance<PanelSettings>();
                _fallback.scaleMode = PanelScaleMode.ScaleWithScreenSize;
                _fallback.referenceResolution = new Vector2Int(1920, 1080);
                _fallback.match = 0.5f;
            }
            return _fallback;
        }

        /// <summary>Adds (or reuses) a UIDocument on <paramref name="host"/> showing Resources/<paramref name="uxmlResource"/>.</summary>
        public static UIDocument CreateDocument(GameObject host, string uxmlResource, float sortingOrder)
        {
            var tree = Resources.Load<VisualTreeAsset>(uxmlResource);
            if (tree == null) { Debug.LogError($"[Xenoarch] UI: UXML Resources/{uxmlResource} not found"); return null; }
            if (!host.TryGetComponent(out UIDocument doc)) doc = host.AddComponent<UIDocument>();
            doc.panelSettings = LoadPanelSettings();
            doc.sortingOrder = sortingOrder;
            doc.visualTreeAsset = tree;
            var root = doc.rootVisualElement;
            if (root != null)
            {
                FillRoot(root);
                root.pickingMode = PickingMode.Ignore;
            }
            return doc;
        }

        /// <summary>Make a UIDocument root fill the whole panel. Without this a code-built document root (no UXML) can
        /// end up 0 px tall, so anything centred inside it sits at the top edge, half off-screen.</summary>
        public static void FillRoot(VisualElement root)
        {
            if (root == null) return;
            root.style.position = Position.Absolute;
            root.style.left = 0; root.style.top = 0; root.style.right = 0; root.style.bottom = 0;
            DMI.Xenoarch.Audio.UISoundBind.Attach(root);
            UIClickKit.Attach(root);
        }

        public static void Show(VisualElement e, bool visible)
        {
            if (e != null) e.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }
    
        const string BgLayerName = "xa-term-bg-layer";
        const string VeilName = "xa-term-veil";
        static readonly System.Collections.Generic.Dictionary<VisualElement, Texture2D> LoadedBackgrounds = new System.Collections.Generic.Dictionary<VisualElement, Texture2D>();

        /// <summary>Full-screen themed background + veil as the first children of <paramref name="root"/>.
        /// Loads Resources/UI/Backgrounds/&lt;name&gt; (or an explicit resource path). Unload with
        /// <see cref="ClearBackground"/> when the window closes; also unloads if the root leaves the panel.</summary>
        public static void SetBackground(VisualElement root, string resource, bool softVeil = false)
        {
            if (root == null || string.IsNullOrEmpty(resource)) return;
            if (resource.IndexOf('/') < 0) resource = "UI/Backgrounds/" + resource;
            var tex = Resources.Load<Texture2D>(resource);
            if (tex == null) { Debug.LogWarning($"[Xenoarch] UI: background Resources/{resource} not found"); return; }

            if (!root.ClassListContains("xa-term-bg"))
            {
                root.AddToClassList("xa-term-bg");
                root.RegisterCallback<DetachFromPanelEvent>(OnBackgroundRootDetached);
            }

            var layer = root.Q<VisualElement>(BgLayerName);
            if (layer == null)
            {
                layer = new VisualElement { name = BgLayerName, pickingMode = PickingMode.Ignore };
                layer.AddToClassList("xa-term-bg-layer");
                root.Insert(0, layer);
            }
            else if (root.IndexOf(layer) > 0) layer.PlaceBehind(root[0]);

            var veil = root.Q<VisualElement>(VeilName);
            if (veil == null)
            {
                veil = new VisualElement { name = VeilName, pickingMode = PickingMode.Ignore };
                veil.AddToClassList("xa-term-veil");
                root.Insert(1, veil);
            }
            else if (root.IndexOf(veil) != 1) { veil.RemoveFromHierarchy(); root.Insert(1, veil); }
            if (softVeil) veil.AddToClassList("xa-term-veil--soft");
            else veil.RemoveFromClassList("xa-term-veil--soft");

            if (LoadedBackgrounds.TryGetValue(root, out var prev) && prev != null && prev != tex)
            {
                layer.style.backgroundImage = StyleKeyword.None;
                Resources.UnloadAsset(prev);
            }
            LoadedBackgrounds[root] = tex;
            layer.style.backgroundImage = new StyleBackground(tex);
        }

        public static void ClearBackground(VisualElement root)
        {
            if (root == null) return;
            if (!LoadedBackgrounds.TryGetValue(root, out var tex)) return;
            LoadedBackgrounds.Remove(root);
            var layer = root.Q<VisualElement>(BgLayerName);
            if (layer != null) layer.style.backgroundImage = StyleKeyword.None;
            if (tex != null) Resources.UnloadAsset(tex);
        }

        static void OnBackgroundRootDetached(DetachFromPanelEvent ev) => ClearBackground(ev.currentTarget as VisualElement);
    }
}
