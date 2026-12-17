using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.Inventory;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.Vehicles;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.UI
{
    /// <summary>
    /// PLACEHOLDER HUD (UI Toolkit, Resources/UI/Hud.uxml): crosshair, interaction prompt + hold bar, inventory strip,
    /// control hints. Reads state only; gameplay does not depend on it.
    /// t170u: with the helmet visor up, all 8 hotbar slots are shown, split 4 lower-left and 4 lower-right inside the
    /// dark mask corners (names kept when they fit). pt1586u/t1587u: with the visor off the same 4+4 clusters,
    /// slot size and positions are used, inset to the shared HUD side margin so they line up with the objectives panel.
    /// </summary>
    public sealed class InteractionPromptHud : MonoBehaviour
    {
        public const string Uxml = "UI/Hud";
        [SerializeField] private Interactor interactor;
        [SerializeField] private int maxStripSlots = 8;
        const string HintText = "WASD move   Shift sprint   Space jump   E interact   F helmet lamps   F5 quick save   F9 quick load";

        /// <summary>Shown in the E popup when nothing is targeted (e.g. "Stand up" while seated). Null = hidden.</summary>
        public static string IdlePrompt;
        /// <summary>When true, IdlePrompt is shown even if an interactable is under the reticle (cockpit seated).</summary>
        public static bool ForceIdlePrompt;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void ResetStatics() { IdlePrompt = null; ForceIdlePrompt = false; }

        VisualElement _root, _crosshair, _prompt, _holdTrack, _holdFill, _bottom;
        VisualElement _helmetLeft, _helmetRight, _helmetLeftStrip, _helmetRightStrip;
        VisualElement _keyWrap;
        HoldRing _holdRing;
        Label _promptText, _hints, _helmetHints, _holdHint;
        InventoryModel _boundInventory; Hotbar _boundHotbar;
        bool _stripDirty = true;

        void Awake() { if (interactor == null) interactor = FindAnyObjectByType<Interactor>(); }

        void OnEnable()
        {
            var doc = XenoarchUI.CreateDocument(gameObject, Uxml, 10);
            if (doc == null) { enabled = false; return; }
            var r = doc.rootVisualElement;
            _root = r.Q("hud-root");
            _crosshair = r.Q("crosshair");
            _prompt = r.Q("prompt");
            _promptText = r.Q<Label>("prompt-text");
            _holdTrack = r.Q("hold-track");
            _holdFill = r.Q("hold-fill");
            EnsureHoldPrompt(r);
            _bottom = r.Q("bottom");
            _hints = r.Q<Label>("hints");
            if (_hints != null) _hints.text = HintText;
            EnsureHelmetBars();
            IgnorePicking(_root);
            _stripDirty = true;
        }

        void EnsureHelmetBars()
        {
            if (_root == null || _helmetLeft != null) return;
            _helmetLeft = MakeCluster("helmet-hotbar-left");
            _helmetLeftStrip = MakeStrip();
            _helmetHints = new Label(HintText) { pickingMode = PickingMode.Ignore, name = "helmet-hints" };
            _helmetHints.AddToClassList("xa-hints");
            _helmetHints.style.whiteSpace = WhiteSpace.Normal;
            _helmetLeft.Add(_helmetLeftStrip);
            _helmetLeft.Add(_helmetHints);
            _helmetRight = MakeCluster("helmet-hotbar-right");
            _helmetRightStrip = MakeStrip();
            _helmetRight.Add(_helmetRightStrip);
            _root.Add(_helmetLeft);
            _root.Add(_helmetRight);
            XenoarchUI.Show(_helmetLeft, false);
            XenoarchUI.Show(_helmetRight, false);
        }

        static VisualElement MakeCluster(string name)
        {
            var e = new VisualElement { name = name, pickingMode = PickingMode.Ignore };
            e.style.position = Position.Absolute;
            e.style.flexDirection = FlexDirection.Column;
            return e;
        }

        static VisualElement MakeStrip()
        {
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            e.AddToClassList("xa-strip");
            e.style.marginBottom = 4;
            return e;
        }

        void OnDisable()
        {
            if (_boundInventory != null) _boundInventory.Changed -= MarkDirty;
            _boundInventory = null;
            if (_boundHotbar != null) _boundHotbar.Changed -= MarkDirty;
            _boundHotbar = null;
        }

        void MarkDirty() => _stripDirty = true;

        void Update()
        {
            if (_root == null) return;
            XenoarchUI.Show(_root, !UIState.IsOpen(Panels.Loading));

            string prompt = interactor != null ? interactor.Prompt : null;
            bool targeted = !string.IsNullOrEmpty(prompt);
            // Seated in a cockpit: always show "Stand up · Hold Alt to use screens", even if the helm is under the reticle.
            if (ForceIdlePrompt && !string.IsNullOrEmpty(IdlePrompt) && !UIState.BlocksGameplay && !UIState.ConsoleCursor)
            {
                prompt = IdlePrompt;
                targeted = false;
            }
            else if (!targeted && !UIState.BlocksGameplay && !UIState.ConsoleCursor && !RoverVehicle.AnySeated) prompt = IdlePrompt; // hidden while Alt is held / a screen is focused / a menu is open
            bool hasPrompt = !string.IsNullOrEmpty(prompt);
            if (_prompt != null)
            {
                var seat = DMI.Xenoarch.Ship.CockpitSeat.Occupied;
                _prompt.style.opacity = seat != null && !targeted && prompt != null && prompt.StartsWith(seat.SeatHint) ? seat.SeatHintOpacity : 1f;
            }
            // Idle / control hints (flight keys, seat hints, take controls, autopilot) go to the bulleted list under the objective tracker;
            // the centre box stays for targeted "E: interact" prompts and their hold ring.
            bool toHints = hasPrompt && !targeted && ControlHintsHud.Publish(prompt, _prompt != null ? _prompt.style.opacity.value : 1f);
            XenoarchUI.Show(_prompt, hasPrompt && !toHints);
            _crosshair?.EnableInClassList("xa-crosshair--target", targeted);
            // Hide the on-foot white circle+dot crosshair while at the helm so it does not sit on the flight reticle.
            XenoarchUI.Show(_crosshair, !Piloting);
            if (hasPrompt && _promptText != null) _promptText.text = prompt;
            float hold = targeted ? interactor.HoldProgress01 : 0f;
            bool tapHold = targeted && interactor.Target is ITapHoldInteractable;
            if (_holdRing != null)
            {
                _holdRing.style.display = tapHold ? DisplayStyle.Flex : DisplayStyle.None;
                _holdRing.Progress = tapHold ? hold : 0f;
            }
            if (_holdHint != null)
            {
                var hint = tapHold && interactor.Target is ITapHoldInteractable th ? th.HoldHint : null;
                _holdHint.text = hint ?? "";
                XenoarchUI.Show(_holdHint, tapHold && !string.IsNullOrEmpty(hint));
            }
            // Linear bar is the fallback for other holds; lift consoles use the radial around E.
            XenoarchUI.Show(_holdTrack, hold > 0f && !tapHold);
            if (_holdFill != null) _holdFill.style.width = Length.Percent(hold * 100f);

            bool helmet = HelmetHud.Visible;
            ApplyLayout(helmet);

            var inv = XenoarchRuntime.Session?.Inventory;
            if (inv != _boundInventory)
            {
                if (_boundInventory != null) _boundInventory.Changed -= MarkDirty;
                _boundInventory = inv;
                if (inv != null) inv.Changed += MarkDirty;
                _stripDirty = true;
            }
            var bar = XenoarchRuntime.Session?.Hotbar;
            if (bar != _boundHotbar)
            {
                if (_boundHotbar != null) _boundHotbar.Changed -= MarkDirty;
                _boundHotbar = bar;
                if (bar != null) bar.Changed += MarkDirty;
                _stripDirty = true;
            }
            if (_stripDirty) { RebuildStrip(); IgnorePicking(_root); }
        }

        /// <summary>The HUD never takes pointer events, so it can never eat a click meant for a console menu.</summary>
        static void IgnorePicking(VisualElement e)
        {
            if (e == null) return;
            e.pickingMode = PickingMode.Ignore;
            foreach (var c in e.Children()) IgnorePicking(c);
        }

        static bool Piloting
        {
            get
            {
                var d = SpaceFlightDirector.Instance;
                return d != null && d.Pilot != null && d.Pilot.Controlling;
            }
        }

        void ApplyLayout(bool helmet)
        {
            EnsureHelmetBars();
            bool piloting = Piloting || RoverVehicle.AnyOccupied || ShuttleFlight.HoldsSeat || DMI.Xenoarch.Ship.CockpitSeat.Occupied != null;
            if (_bottom != null)
            {
                // pt1586u: helmet off now uses the same 4+4 corner clusters, so the old single-row strip is hidden.
                // The bottom bar stays only for the control hints with the helmet off (hidden on the visor, t169u,
                // and while piloting so nothing overlaps INTEGRITY / RESERVES, t647u).
                // On-foot key line goes to the bulleted hint list under the objective tracker (bottom-centre line hidden).
                bool footInList = !helmet && !piloting && !UIState.BlocksGameplay && ControlHintsHud.PublishFootHints(HintText);
                XenoarchUI.Show(_bottom, !helmet && !piloting && !footInList);
                var oldStrip = _bottom.Q("inventory-strip");
                if (oldStrip != null) XenoarchUI.Show(oldStrip, false);
                _bottom.style.bottom = 0;
                _bottom.style.paddingLeft = new StyleLength(StyleKeyword.Null);
                // Centre the hints in the gap between the two corner clusters.
                if (_hints != null) { _hints.style.unityTextAlign = TextAnchor.MiddleCenter; _hints.style.alignSelf = Align.Center; }
            }
            if (_helmetLeft == null) return;
            XenoarchUI.Show(_helmetLeft, !piloting);
            XenoarchUI.Show(_helmetRight, !piloting);
            if (piloting) return;
            var g = HudLayout.HelmetHotbar();
            // Anchor both clusters to the bottom corners so they stay inside the dark crescent.
            // Helmet off: same spots, but inset to HudLayout.Margin (objectives panel side margin) (t1587u).
            float edgeX = helmet ? g.xLeft : Mathf.Max(g.xLeft, HudLayout.Margin);
            _helmetLeft.style.left = edgeX;
            _helmetLeft.style.right = StyleKeyword.Auto;
            _helmetLeft.style.bottom = g.padEdge;
            _helmetLeft.style.top = StyleKeyword.Auto;
            _helmetLeft.style.width = g.width + 12f + g.hintMaxWidth;
            _helmetLeft.style.height = g.height;
            _helmetRight.style.left = StyleKeyword.Auto;
            _helmetRight.style.right = helmet ? g.padEdge : Mathf.Max(g.padEdge, HudLayout.Margin);
            _helmetRight.style.bottom = g.padEdge;
            _helmetRight.style.top = StyleKeyword.Auto;
            _helmetRight.style.width = g.width;
            _helmetRight.style.height = g.height;
            if (_helmetHints != null)
            {
                // The helmet hints sit in the visor crescent; keep them hidden when the visor is off.
                bool helmetInList = helmet && ControlHintsHud.PublishFootHints(HintText);
                XenoarchUI.Show(_helmetHints, helmet && !helmetInList);
                _helmetHints.style.position = Position.Absolute;
                _helmetHints.style.left = g.width + 10f;
                _helmetHints.style.bottom = 0;
                _helmetHints.style.top = StyleKeyword.Auto;
                _helmetHints.style.width = g.hintMaxWidth;
                _helmetHints.style.marginLeft = 0;
            }
        }

        void RebuildStrip()
        {
            _stripDirty = false;
            var s = XenoarchRuntime.Session;
            // pt1586u: same 4+4 clusters, slot size and styling with or without the helmet.
            var g = HudLayout.HelmetHotbar();
            FillStrip(_helmetLeftStrip, s, 0, 4, true, g);
            FillStrip(_helmetRightStrip, s, 4, 4, true, g);
        }

        void FillStrip(VisualElement strip, GameSession s, int start, int count, bool showEmpty, HudLayout.CornerHotbar g)
        {
            if (strip == null) return;
            strip.Clear();
            if (s == null) return;
            for (int i = 0; i < count; i++)
            {
                int k = start + i;
                if (k >= Hotbar.Size || k >= maxStripSlots) break;
                string id = s.Hotbar.At(k);
                if (id == null && !showEmpty) continue;
                strip.Add(MakeSlot(s, k, id, true, g));
            }
        }

        VisualElement MakeSlot(GameSession s, int k, string id, bool helmet, HudLayout.CornerHotbar g)
        {
            var cell = new VisualElement(); cell.AddToClassList("xa-slot");
            // Square slot box for helmet and desktop hotbars (t205u / t211u); names sit above, not inside the cell.
            float slotPx = helmet ? g.slot : 88f;
            float nameH = helmet ? (g.showNames ? Mathf.Round(g.slot * 0.40f) : 0f) : 18f;
            cell.style.width = slotPx;
            cell.style.height = slotPx;
            cell.style.paddingTop = cell.style.paddingBottom = 0;
            cell.style.paddingLeft = cell.style.paddingRight = 0;
            cell.style.alignItems = Align.Center;
            cell.style.justifyContent = Justify.Center;
            cell.style.marginRight = 0;
            var icon = new VisualElement(); icon.AddToClassList("xa-slot__icon");
            float iconPx = Mathf.Max(24f, slotPx - 8f);
            icon.style.width = iconPx; icon.style.height = iconPx;
            icon.style.marginTop = icon.style.marginBottom = 0;
            string name = id;
            int count = 0;
            if (!string.IsNullOrEmpty(id) && s != null)
            {
                count = s.Inventory.Count(id);
                if (s.Items.TryGetItem(id, out var def))
                {
                    name = def.DisplayNameOrId;
                    if (def.icon != null) XenoarchIcons.ApplyItem(icon, def);
                }
                if (count <= 0) cell.style.opacity = 0.4f;
                cell.tooltip = count > 0 ? $"{k + 1}: {name}" : $"{k + 1}: {name} (not owned yet)";
            }
            else
            {
                cell.style.opacity = 0.35f;
                cell.tooltip = $"{k + 1}: empty";
                name = "";
            }
            cell.Add(icon);
            var key = new Label((k + 1).ToString()); key.AddToClassList("xa-slot__count"); key.style.left = 3; key.style.right = StyleKeyword.Auto; key.style.top = 1; key.style.bottom = StyleKeyword.Auto; cell.Add(key);
            if (count > 1) { var c = new Label("x" + count); c.AddToClassList("xa-slot__count"); cell.Add(c); }
            var wrap = new VisualElement();
            wrap.style.flexDirection = FlexDirection.Column;
            wrap.style.alignItems = Align.Center;
            wrap.style.width = slotPx;
            wrap.style.marginRight = helmet ? (k == 3 || k == 7 ? 0 : g.gap) : 8f;
            if (nameH > 0)
            {
                var n = new Label(string.IsNullOrEmpty(name) ? " " : name); n.AddToClassList("xa-slot__name");
                n.style.width = slotPx;
                n.style.fontSize = helmet ? Mathf.Clamp(Mathf.Round(g.slot * 0.16f), 8f, 11f) : 10f;
                n.style.height = nameH;
                n.style.overflow = Overflow.Hidden;
                n.style.whiteSpace = WhiteSpace.NoWrap;
                n.style.textOverflow = TextOverflow.Ellipsis;
                n.style.unityTextAlign = TextAnchor.MiddleCenter;
                n.style.marginBottom = 1;
                wrap.Add(n);
            }
            wrap.Add(cell);
            return wrap;
        }

        void EnsureHoldPrompt(VisualElement root)
        {
            var key = root.Q<Label>("prompt-key");
            if (key == null || _holdRing != null) return;
            var parent = key.parent;
            if (parent == null) return;
            int i = parent.IndexOf(key);
            _keyWrap = new VisualElement { name = "prompt-key-wrap", pickingMode = PickingMode.Ignore };
            _keyWrap.style.width = 52;
            _keyWrap.style.height = 52;
            _keyWrap.style.justifyContent = Justify.Center;
            _keyWrap.style.alignItems = Align.Center;
            _keyWrap.style.marginRight = 8;
            _keyWrap.style.flexShrink = 0;
            _holdRing = new HoldRing { name = "hold-ring", pickingMode = PickingMode.Ignore };
            _holdRing.style.position = Position.Absolute;
            _holdRing.style.left = 0;
            _holdRing.style.top = 0;
            _holdRing.style.right = 0;
            _holdRing.style.bottom = 0;
            _holdRing.style.display = DisplayStyle.None;
            _keyWrap.Add(_holdRing);
            parent.Insert(i, _keyWrap);
            key.style.marginRight = 0;
            _keyWrap.Add(key);

            if (_promptText != null && _promptText.parent != null)
            {
                var textParent = _promptText.parent;
                int ti = textParent.IndexOf(_promptText);
                var col = new VisualElement { name = "prompt-text-col", pickingMode = PickingMode.Ignore };
                col.style.flexDirection = FlexDirection.Column;
                col.style.justifyContent = Justify.Center;
                col.style.flexGrow = 1;
                textParent.Insert(ti, col);
                col.Add(_promptText);
                _holdHint = new Label("") { name = "prompt-hold-hint", pickingMode = PickingMode.Ignore };
                _holdHint.style.fontSize = 13;
                _holdHint.style.color = new Color(255 / 255f, 209 / 255f, 69 / 255f);
                _holdHint.style.marginTop = 2;
                _holdHint.style.display = DisplayStyle.None;
                col.Add(_holdHint);
            }
        }

        /// <summary>Radial hold track drawn around the E key chip (lift consoles, 0.4 s).</summary>
        sealed class HoldRing : VisualElement
        {
            float _p;
            public float Progress
            {
                get => _p;
                set { if (!Mathf.Approximately(_p, value)) { _p = value; MarkDirtyRepaint(); } }
            }

            public HoldRing()
            {
                generateVisualContent += OnGenerate;
                pickingMode = PickingMode.Ignore;
            }

            void OnGenerate(MeshGenerationContext ctx)
            {
                var r = contentRect;
                if (r.width < 4f || r.height < 4f) return;
                var painter = ctx.painter2D;
                var c = r.center;
                float radius = Mathf.Min(r.width, r.height) * 0.5f - 3f;
                painter.lineCap = LineCap.Butt;
                painter.lineWidth = 4f;
                painter.strokeColor = new Color(89 / 255f, 219 / 255f, 255 / 255f, 0.28f);
                painter.BeginPath();
                painter.Arc(c, radius, 0f, 360f);
                painter.Stroke();
                if (_p > 0.001f)
                {
                    painter.strokeColor = new Color(89 / 255f, 219 / 255f, 255 / 255f, 1f);
                    painter.BeginPath();
                    painter.Arc(c, radius, -90f, -90f + 360f * Mathf.Clamp01(_p));
                    painter.Stroke();
                }
            }
        }
    }
}
