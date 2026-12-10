using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Experimental.VoxelPatch.Moon
{
    /// <summary>
    /// "Tool calibrating..." card for the dig-anywhere warm-up (Anthony, 9 Dec 2026). Same look as the game's own notices: built with the
    /// public XenoarchUI / XenoarchIcons / MUI helpers and the Xenoarch.uss toast classes (xa-m-toast*), no production file changed. The
    /// production Toast has no way to hide a card early, so this one is shown and hidden explicitly by the dig field. Created on first use.
    /// </summary>
    public sealed class VoxelPatchCalibratingHud : MonoBehaviour
    {
        public const string Text = "Tool calibrating\u2026";
        VisualElement _card;
        bool _built, _visible;

        public static VoxelPatchCalibratingHud Create(Transform parent)
        {
            var go = new GameObject("VoxelPatch calibrating HUD (runtime)") { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(parent, false);
            return go.AddComponent<VoxelPatchCalibratingHud>();
        }

        void Build()
        {
            _built = true;
            var doc = gameObject.AddComponent<UIDocument>();
            doc.panelSettings = XenoarchUI.LoadPanelSettings();
            doc.sortingOrder = 59;   // just under the game's toasts (60)
            var root = doc.rootVisualElement;
            if (root == null) return;
            XenoarchUI.FillRoot(root);
            root.pickingMode = PickingMode.Ignore;
            XenoarchIcons.EnsureStyles(root);
            var stack = new VisualElement { pickingMode = PickingMode.Ignore };
            stack.AddToClassList("xa-m-toast-stack");
            stack.style.top = 150f;   // below the game's own notices (top 40 px), so both can show at once
            root.Add(stack);
            _card = new VisualElement { pickingMode = PickingMode.Ignore };
            _card.AddToClassList("xa-m-toast");
            _card.Add(XenoarchIcons.Glyph("ui-info", "xa-m-toast__icon"));
            var col = new VisualElement { pickingMode = PickingMode.Ignore };
            col.style.flexGrow = 1; col.style.flexShrink = 1;
            MUI.L(col, Text, "xa-m-toast__text");
            _card.Add(col);
            foreach (var ve in _card.Query<VisualElement>().ToList()) ve.pickingMode = PickingMode.Ignore;
            stack.Add(_card);
            _card.style.display = DisplayStyle.None;
        }

        public bool Visible => _visible;

        public void SetVisible(bool on)
        {
            if (!_built) { if (!on) return; Build(); }
            if (on == _visible) return;
            _visible = on;
            if (_card != null) _card.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}