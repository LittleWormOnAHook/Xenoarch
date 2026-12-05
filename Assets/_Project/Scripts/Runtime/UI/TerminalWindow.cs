using System;
using DMI.Xenoarch.Audio;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Interaction;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// Base for in-world terminals: an interactable that opens a full-screen UI Toolkit window (built in code, styled by
    /// Resources/UI/Xenoarch.uss). Opening registers a UIState panel, which frees the cursor and blocks gameplay input.
    /// </summary>
    public abstract class TerminalWindow : MonoBehaviour, IInteractable
    {
        public string terminalName = "Terminal";
        [Tooltip("Optional point the interaction raycast/prompt uses (defaults to this transform).")]
        public Transform interactionPoint;
        [Tooltip("How close (m) you must be to the device (eye to its geometry) to use it, and you must be looking at it.")]
        [Range(0.5f, 6f)] public float interactDistance = 2f;
        public virtual float MaxInteractDistance => interactDistance;

        protected VisualElement Body { get; private set; }
        DragDrop _drag;
        /// <summary>Drag and drop for this window (lazy; lives on the window root so the ghost is never clipped).</summary>
        protected DragDrop Drag => _drag ??= new DragDrop(_root);
        protected Label Status { get; private set; }
        protected Label Hint { get; private set; }
        /// <summary>The panel frame (.xa-term) and the full-screen root it sits in; for open/close animations.</summary>
        protected VisualElement Window { get; private set; }
        protected VisualElement Root => _root;
        protected GameSession Session => XenoarchRuntime.Session;
        public bool IsOpen { get; private set; }
        protected abstract string PanelId { get; }
        /// <summary>Resources path (or file name under UI/Backgrounds) for the window backdrop. Null means none.</summary>
        protected virtual string BackgroundResource => null;

        protected UIDocument _doc;
        protected VisualElement _root;
        Label _title;
        protected Label TitleLabel => _title;
        protected float _openedAt;

        public Transform InteractionTransform => interactionPoint != null ? interactionPoint : transform;
        /// <summary>True when this terminal is hosted inside another window (the Engineering Hub) and must not be an E-target.</summary>
        public bool PanelHosted { get; set; }
        /// <summary>True when the host is showing this terminal's tab, so Tick/keys/Refresh apply to the host panel.</summary>
        public bool PanelActive { get; set; }
        /// <summary>Host refresh callback used instead of rebuilding this window's own body.</summary>
        public Action PanelRefresh;

        public virtual float GetPriority(in InteractionContext c) => (IsOpen || PanelHosted) ? -1f : 1f;
        public virtual string GetPrompt(in InteractionContext c) => $"Use {terminalName}";
        public float GetHoldDuration(in InteractionContext c) => 0f;
        public virtual bool TryInteract(in InteractionContext c)
        {
            if (PanelHosted) return false;
            Open();
            return IsOpen;
        }

        /// <summary>Subscribe to job events without opening this window's own UI (hub host).</summary>
        public void BindPanel() { PanelHosted = true; OnOpened(); }
        public void UnbindPanel() { if (PanelHosted) OnClosed(); }
        public void TickPanel() { Tick(); }
        /// <summary>Build this terminal's contents into a host panel. Status/Hint are
        /// given dummy labels so Build() does not NRE when this window has no chrome.</summary>
        public void BuildPanel(VisualElement body)
        {
            if (Status == null) Status = new Label();
            if (Hint == null) Hint = new Label();
            Build(body);
        }
        /// <summary>Use the host window's UITK root so drag-ghosts and overlays work.</summary>
        public void ShareHostRoot(VisualElement root)
        {
            if (root == null) return;
            _root = root;
            _drag = null;
        }

        public void Open()
        {
            if (IsOpen || Session == null) return;
            EnsureUi();
            if (_root == null) return;
            IsOpen = true;
            _openedAt = Time.unscaledTime;
            _title.text = terminalName.ToUpperInvariant();
            XenoarchUI.Show(_root, true);
            XenoarchUI.SetBackground(_root, BackgroundResource);
            UIState.SetOpen(PanelId, true);
            UISound.Play(UISoundEvent.TerminalPowerOn);
            OnOpened();
            Refresh();
        }

        public virtual void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            XenoarchUI.ClearBackground(_root);
            XenoarchUI.Show(_root, false);
            UIState.SetOpen(PanelId, false);
            UISound.Play(UISoundEvent.WindowClose);
            OnClosed();
        }

        /// <summary>Rebuild the window contents from state.</summary>
        public void Refresh()
        {
            if (PanelActive && PanelRefresh != null)
            {
                PanelRefresh.Invoke();
                return;
            }
            if (!IsOpen || Body == null) return;
            Body.Clear();
            Build(Body);
        }

        protected abstract void Build(VisualElement body);
        protected virtual void OnOpened() { }
        protected virtual void OnClosed() { }
        protected virtual void Tick() { }

        protected virtual void Update()
        {
            if (!IsOpen) return;
            Tick();
            if (Time.unscaledTime - _openedAt < 0.2f || JournalReader.Blocking) return; // a note open on top handles its own keys
            if (ItemInspector.IsOpen || ItemInspector.ClosedThisFrame || OverflowPrompt.IsOpen) return;
            var kb = Keyboard.current; var gp = Gamepad.current;
            if ((kb != null && (kb.escapeKey.wasPressedThisFrame || kb.tabKey.wasPressedThisFrame)) || (gp != null && gp.buttonEast.wasPressedThisFrame)) Close();
        }

        protected virtual void OnDisable() { if (IsOpen) Close(); }

        protected virtual void EnsureUi()
        {
            if (_doc != null) return;
            var host = new GameObject($"{terminalName} UI");
            host.transform.SetParent(transform, false);
            _doc = host.AddComponent<UIDocument>();
            _doc.panelSettings = XenoarchUI.LoadPanelSettings();
            _doc.sortingOrder = 45; // above the HUD/minimap/tool wheel (40) so they can never take a window's clicks
            var docRoot = _doc.rootVisualElement;
            if (docRoot == null) { Debug.LogError($"[Xenoarch] {terminalName}: UIDocument has no root"); return; }
            XenoarchUI.FillRoot(docRoot); docRoot.pickingMode = PickingMode.Ignore; // full-screen root so the window centres
            var uss = Resources.Load<StyleSheet>("UI/Xenoarch");
            if (uss != null) docRoot.styleSheets.Add(uss);

            _root = new VisualElement(); _root.AddToClassList("xa-fill"); _root.AddToClassList("xa-term-root");
            docRoot.Add(_root);
            var win = new VisualElement(); win.AddToClassList("xa-term"); _root.Add(win); Window = win;
            var header = new VisualElement(); header.AddToClassList("xa-term__header"); win.Add(header);
            _title = new Label(); _title.AddToClassList("xa-term__title"); header.Add(_title);
            Status = new Label(); Status.AddToClassList("xa-term__status"); header.Add(Status);
            Body = new VisualElement(); Body.AddToClassList("xa-term__body"); Body.style.minHeight = 0; Body.style.overflow = Overflow.Hidden; win.Add(Body);
            var footer = new VisualElement(); footer.AddToClassList("xa-term__footer"); win.Add(footer);
            var keys = MUI.Legend(footer, ("Esc", "Close")); keys.style.marginRight = 18; // t246u key legend
            Hint = new Label("Esc / Tab / B: close"); Hint.AddToClassList("xa-term__hint"); footer.Add(Hint);
            var close = Btn("Close", Close); close.AddToClassList("xa-term__btn--ghost"); close.style.width = 140; footer.Add(close);
            XenoarchUI.Show(_root, false);
        }

        // ---------------------------------------------------------------- small builders
        protected static VisualElement Col(VisualElement parent, bool wide = false)
        {
            var c = new VisualElement(); c.AddToClassList("xa-term__col"); if (wide) c.AddToClassList("xa-term__col--wide");
            parent.Add(c); return c;
        }

        readonly System.Collections.Generic.Dictionary<int, ScrollView> _scrolls = new System.Collections.Generic.Dictionary<int, ScrollView>();

        /// <summary>A column whose content scrolls vertically; keeps its scroll position across <see cref="Refresh"/>.</summary>
        protected VisualElement ScrollCol(VisualElement parent, int slot, bool wide = false)
        {
            var col = Col(parent, wide);
            col.style.minHeight = 0; col.style.overflow = Overflow.Hidden;
            var sv = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            sv.style.flexGrow = 1; sv.style.minHeight = 0;
            col.Add(sv);
            if (_scrolls.TryGetValue(slot, out var old) && old != null && old.scrollOffset.y > 0.5f)
            {
                var off = old.scrollOffset;
                EventCallback<GeometryChangedEvent> restore = null;
                restore = _ => { sv.scrollOffset = off; sv.contentContainer.UnregisterCallback(restore); };
                sv.contentContainer.RegisterCallback(restore);
            }
            _scrolls[slot] = sv;
            return sv.contentContainer;
        }

        /// <summary>Marks the column holding <paramref name="inCol"/> (a Col or ScrollCol content) as a wider list column.</summary>
        protected static void ListCol(VisualElement inCol)
        {
            for (var e = inCol; e != null; e = e.parent) if (e.ClassListContains("xa-term__col")) { e.AddToClassList("xa-term__col--list"); return; }
        }

        protected static Label Text(VisualElement parent, string text, string cls = "xa-term__text")
        {
            var l = new Label(text); l.AddToClassList(cls); parent.Add(l); return l;
        }

        protected static Button Btn(string text, Action onClick, bool enabled = true)
        {
            var b = new Button(onClick) { text = text };
            b.AddToClassList("xa-term__btn");
            b.style.whiteSpace = WhiteSpace.Normal; // long labels wrap instead of running off the panel
            b.SetEnabled(enabled);
            return b;
        }

        protected static Button Btn(VisualElement parent, string text, Action onClick, bool enabled = true)
        {
            var b = Btn(text, onClick, enabled); parent.Add(b); return b;
        }

        protected static VisualElement Bar(VisualElement parent, float fill01)
        {
            var bar = new VisualElement(); bar.AddToClassList("xa-term__bar");
            var f = new VisualElement(); f.AddToClassList("xa-term__bar-fill"); f.style.width = Length.Percent(Mathf.Clamp01(fill01) * 100f);
            bar.Add(f); parent.Add(bar); return f;
        }
    }
}
