using DMI.Xenoarch.Core;
using DMI.Xenoarch.Excavation.Lidar;
using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Excavation
{
    /// <summary>
    /// LiDAR 6 (player-facing name since 11 Dec 2026; internal ids stay "depth probe" for saves and hotbars: item.tool.depth_probe,
    /// upgrade scanner.depth_probe, Ship.depthProbeLevel). Equip from its hotbar key (default 6). One action: LMB on the ground ahead
    /// runs a ~1.2 s teal sweep, a short PROCESSING card while the subsurface is sampled over a few frames, then a centred 3D
    /// point-cloud viewer (LMB orbit, wheel zoom, RMB / Esc / 6 close). Works on any landable surface through
    /// <see cref="LidarSubsurfaceRegistry"/>; never names what it finds. Needs Crafting Level 3 to operate (bypassed in Test All /
    /// God mode). Replaces the old pulse readout and DepthProbeHologram.
    /// </summary>
    public sealed class DepthProbeTool : MonoBehaviour
    {
        public const string ViewerPanel = "lidar6_viewer";
        public bool Equipped { get; private set; }
        /// <summary>A scan is sweeping / processing or its viewer is open.</summary>
        public bool Using => _phase != Phase.Idle;
        public bool ViewerOpen => _phase == Phase.Viewing;
        enum Phase { Idle, Scanning, Viewing }
        Phase _phase;

        DepthProbeDefinition _def;
        IPlayerRig _rig;
        DigTool _dig;
        SurfaceScannerTool _scanner;
        FirstPersonArms _arms;
        UIDocument _doc; VisualElement _panel; Label _head, _body;
        VisualElement _proc, _procFill; Label _procLabel;
        readonly LidarScan _scan = new LidarScan();
        LidarSweepFx _sweep; Material _sweepMat;
        LidarViewer _viewer;
        float _scanStart;

        static readonly Key[] SlotKeys = { Key.Digit2, Key.Digit3, Key.Digit4, Key.Digit5, Key.Digit6, Key.Digit7, Key.Digit8 };

        /// <summary>Add the tool to the player (next to DigTool); idempotent.</summary>
        public static void Ensure(Transform root)
        {
            if (root != null && root.GetComponent<DepthProbeTool>() == null) root.gameObject.AddComponent<DepthProbeTool>();
        }

        SurfaceScannerTool Scanner => _scanner != null ? _scanner : (_scanner = GetComponentInChildren<SurfaceScannerTool>(true));

        void Awake()
        {
            _def = DepthProbeDefinition.Load();
            _rig = GetComponentInParent<IPlayerRig>() ?? PlayerRigLocator.Find();
            _dig = GetComponent<DigTool>();
            _scanner = GetComponentInChildren<SurfaceScannerTool>(true);
            _arms = GetComponentInChildren<FirstPersonArms>(true);
        }

        void OnDisable() => SetEquipped(false);

        bool HasItem => XenoarchRuntime.Session != null && XenoarchRuntime.Session.Inventory.Count(_def.itemId) > 0;
        int Level => XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Exploration.Ship.depthProbeLevel : 0;

        /// <summary>Test All / God mode (the test moon uses it) skips the crafting-level gate.</summary>
        static bool GodMode
        {
            get { var s = XenoarchRuntime.Session; return s != null && s.Cargo != null && s.Cargo.State != null && s.Cargo.State.testAll; }
        }

        /// <summary>Owning LiDAR 6 is ungated (buy any time); operating it needs Crafting Level <see cref="DepthProbeDefinition.requiredCraftLevel"/>.</summary>
        public bool CanOperate
        {
            get
            {
                if (GodMode) return true;
                var s = XenoarchRuntime.Session;
                int lvl = s != null && s.CraftProgress != null ? s.CraftProgress.Level : 1;
                return lvl >= _def.requiredCraftLevel;
            }
        }

        string GateText => $"Requires Crafting Level {_def.requiredCraftLevel} to operate {_def.displayName}";
        string IdleHint => "LMB: scan the ground ahead";

        public void SetEquipped(bool on)
        {
            if (on && HasItem && !CanOperate) { Toast.Show(GateText, 3f); on = false; }
            on = on && HasItem;
            if (on == Equipped) return;
            Equipped = on;
            if (!on) CancelScan();
            if (on)
            {
                if (_dig != null) _dig.Holster();
                if (Scanner != null && Scanner.Equipped) Scanner.SetEquipped(false);
                EnsureUi();
                SetText($"{_def.displayName} {_def.Tier(Level).label}", IdleHint);
            }
            if (_arms != null) _arms.SetHeld(Hand.Right, Equipped);
            if (_panel != null) XenoarchUI.Show(_panel, on);
        }

        bool SlotKeyPressed(Keyboard kb, GameSession s)
        {
            for (int k = 0; k < SlotKeys.Length && k + 1 < DMI.Xenoarch.Inventory.Hotbar.Size; k++)
                if (kb[SlotKeys[k]].wasPressedThisFrame && s.Hotbar.At(k + 1) == _def.itemId) return true;
            return false;
        }

        void Update()
        {
            var s = XenoarchRuntime.Session;
            if (s == null) return;
            var kb = Keyboard.current; var mouse = Mouse.current; var gp = Gamepad.current;

            if (_phase == Phase.Viewing)
            {
                _viewer?.Tick();
                bool close = (kb != null && (kb.escapeKey.wasPressedThisFrame || kb.digit6Key.wasPressedThisFrame || SlotKeyPressed(kb, s)))
                             || (mouse != null && mouse.rightButton.wasPressedThisFrame) || (gp != null && gp.buttonEast.wasPressedThisFrame);
                if (close || !Equipped) CloseViewer();
                return;
            }

            if (!UIState.BlocksGameplay && kb != null)
            {
                for (int k = 0; k < SlotKeys.Length && k + 1 < DMI.Xenoarch.Inventory.Hotbar.Size; k++)
                {
                    if (!kb[SlotKeys[k]].wasPressedThisFrame) continue;
                    if (s.Hotbar.At(k + 1) == _def.itemId) { if (!Equipped && !HasItem) Toast.Show(DigTool.NotOwnedText(_def.displayName), 3f); else SetEquipped(!Equipped); }
                    else if (Equipped) SetEquipped(false);
                }
            }
            if (!Equipped) return;
            if (_dig == null) _dig = GetComponent<DigTool>();
            if (!HasItem || (_dig != null && _dig.Equipped >= 0) || (Scanner != null && Scanner.Equipped)) { SetEquipped(false); return; }

            if (_phase == Phase.Scanning) { TickScan(); return; }
            if (UIState.BlocksGameplay) return;
            bool pressed = (mouse != null && mouse.leftButton.wasPressedThisFrame) || (gp != null && gp.rightTrigger.wasPressedThisFrame);
            if (pressed) StartScan();
        }

        // ---------------------------------------------------------------- scan sequence
        void StartScan()
        {
            var cam = _rig?.ViewCamera != null ? _rig.ViewCamera : Camera.main;
            if (cam == null) return;
            var root = _rig != null ? _rig.Root : transform;
            var ray = new Ray(cam.transform.position, cam.transform.forward);
            var hits = Physics.RaycastAll(ray, Mathf.Max(_def.reach, _def.scanReach), ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue; Vector3 p = default;
            foreach (var h in hits) { if (root != null && h.transform.IsChildOf(root)) continue; if (h.distance < best) { best = h.distance; p = h.point; } }
            if (best == float.MaxValue) { SetText($"{_def.displayName} {_def.Tier(Level).label}", "No ground in reach. Aim at the ground ahead."); return; }

            var provider = LidarSubsurfaceRegistry.For(p);
            var up = provider.Up(p);
            int level = Level; var tier = _def.Tier(level);
            float foot = _def.Footprint(level), depth = _def.ScanDepth(level);
            _scan.Begin(provider, p, up, cam.transform.forward, foot, depth, _def.pointBudget, _def.columnsPerSide, tier.noise,
                _def.MaxLevel > 0 ? level / (float)_def.MaxLevel : 1f, root);
            if (_sweep == null) { _sweepMat = LidarViewer.NewMaterial("LiDAR6 Sweep"); _sweep = new LidarSweepFx(_sweepMat); }
            _sweep.Begin(p, _scan.up, _scan.rot, foot);
            _scanStart = Time.time;
            _phase = Phase.Scanning;
            SetText($"{_def.displayName} {tier.label}", "Scanning...");
        }

        void TickScan()
        {
            float t = Time.time - _scanStart;
            float sweep = Mathf.Max(0.1f, _def.sweepSeconds), proc = Mathf.Max(0f, _def.processingSeconds);
            _scan.Step(_def.columnsPerFrame);
            _sweep?.Tick(t / sweep);
            if (t >= sweep)
            {
                ShowProcessing(true, Mathf.Min(_scan.Progress, proc > 0f ? (t - sweep) / proc : 1f));
                if (t >= sweep + proc && _scan.Done) { ShowProcessing(false, 1f); _sweep?.Hide(); OpenViewer(); }
            }
        }

        void CancelScan()
        {
            if (_phase == Phase.Viewing) CloseViewer();
            _phase = Phase.Idle;
            _sweep?.Hide();
            ShowProcessing(false, 0f);
        }

        void OpenViewer()
        {
            EnsureUi();
            if (_viewer == null) { _viewer = new LidarViewer(); _viewer.Build(_doc.rootVisualElement); }
            var tier = _def.Tier(Level);
            var knowledge = PlanetKnowledge.Current.Interpretation(_scan.bodyId);
            int n = _scan.returns.Count;
            string telemetry = $"FOOTPRINT {_scan.footprint:0.0} x {_scan.footprint:0.0} m     DEPTH {_scan.depth:0.0} m     POINTS {_scan.count:N0}     RETURNS {n}     INTERPRETATION {(knowledge > 0.5f ? "INFORMED" : "UNTRAINED")}";
            string status, detail = "";
            Color statusColor;
            if (n == 0) { status = "NO ANOMALIES DETECTED"; statusColor = XenoarchPalette.Highlight; detail = "Clean return: natural strata only within the scanned volume."; }
            else
            {
                float peak = _scan.returns[0].confidence;
                status = $"{n} ANOMALOUS RETURN{(n > 1 ? "S" : "")}  ·  PEAK CONFIDENCE {peak * 100f:0}%";
                statusColor = XenoarchPalette.Primary;
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < n && i < 4; i++)
                {
                    var r = _scan.returns[i];
                    string grade = r.confidence >= 0.7f ? "high-confidence structural return" : r.confidence >= 0.35f ? "partially obscured return" : "weak, ambiguous return";
                    string where = r.local.z >= 0f ? "ahead" : "behind";
                    string side = r.local.x > 0.3f ? " right" : r.local.x < -0.3f ? " left" : "";
                    if (i > 0) sb.Append('\n');
                    sb.Append((char)('A' + i)).Append("   ~").Append(r.depth.ToString("0.0")).Append(" m below, ").Append(Mathf.Sqrt(r.local.x * r.local.x + r.local.z * r.local.z).ToString("0.0")).Append(" m ").Append(where).Append(side)
                      .Append("   ·   ~").Append(r.across.ToString("0.0")).Append(" m across   ·   ").Append((r.confidence * 100f).ToString("0")).Append("%   ·   ").Append(grade).Append("   ·   UNIDENTIFIED");
                    if (r.depth < _def.veryClose) sb.Append("   VERY CLOSE: brush or Fine focus");
                }
                detail = sb.ToString();
            }
            // Hand-off: log each return as an approximate LIDAR RETURN on the compass and scanner edge arrows (never says what it is).
            int marked = LidarPois.Report(_scan, _def.poiMinConfidence, _def.poiApproxRadius, _def.poiMaxPerBody);
            if (marked > 0) detail += (detail.Length > 0 ? "\n" : "") + $"LIDAR RETURN logged: {marked} approximate position{(marked > 1 ? "s" : "")} on the compass and scanner arrows.";
            _viewer.Open(_scan, "LIDAR 6  ·  SUBSURFACE IMAGING", tier.label.ToUpperInvariant(), telemetry, status, statusColor, detail, LidarViewer.StrataLine(_scan));
            UIState.SetOpen(ViewerPanel, true);
            _phase = Phase.Viewing;
            SetText($"{_def.displayName} {tier.label}", IdleHint);
        }

        void CloseViewer()
        {
            _viewer?.Close();
            UIState.SetOpen(ViewerPanel, false);
            _phase = Phase.Idle;
        }

        void OnDestroy()
        {
            if (_phase == Phase.Viewing) UIState.SetOpen(ViewerPanel, false);
            _viewer?.Dispose();
            _sweep?.Dispose();
            if (_sweepMat != null) Destroy(_sweepMat);
            if (_doc != null) Destroy(_doc.gameObject);
        }

        // ---------------------------------------------------------------- HUD
        void EnsureUi()
        {
            if (_doc != null) return;
            var host = new GameObject("LiDAR 6 UI");
            host.transform.SetParent(transform, false);
            _doc = host.AddComponent<UIDocument>();
            _doc.panelSettings = XenoarchUI.LoadPanelSettings();
            _doc.sortingOrder = 12;
            var root = _doc.rootVisualElement; XenoarchUI.FillRoot(root); root.pickingMode = PickingMode.Ignore;
            var uss = Resources.Load<StyleSheet>("UI/Xenoarch"); if (uss != null) root.styleSheets.Add(uss);
            _panel = new VisualElement { pickingMode = PickingMode.Ignore };
            _panel.style.position = Position.Absolute; _panel.style.left = HudLayout.Margin; _panel.style.bottom = 200;
            _panel.style.width = 420; _panel.style.paddingLeft = 14; _panel.style.paddingRight = 14; _panel.style.paddingTop = 10; _panel.style.paddingBottom = 10;
            _panel.style.backgroundColor = new Color(0.05f, 0.06f, 0.07f, 0.78f);
            _panel.style.borderLeftWidth = 3; _panel.style.borderLeftColor = XenoarchPalette.Highlight;
            _head = new Label { pickingMode = PickingMode.Ignore }; _head.style.fontSize = 14; _head.style.color = XenoarchPalette.Highlight; _head.style.unityFontStyleAndWeight = FontStyle.Bold;
            _body = new Label { pickingMode = PickingMode.Ignore }; _body.style.fontSize = 15; _body.style.color = XenoarchPalette.Text; _body.style.whiteSpace = WhiteSpace.Normal; _body.style.marginTop = 4;
            _panel.Add(_head); _panel.Add(_body);
            root.Add(_panel);
            XenoarchUI.Show(_panel, false);

            // PROCESSING card (centred).
            var wrap = new VisualElement { pickingMode = PickingMode.Ignore };
            wrap.style.position = Position.Absolute; wrap.style.left = 0; wrap.style.right = 0; wrap.style.top = 0; wrap.style.bottom = 0; wrap.style.alignItems = Align.Center; wrap.style.justifyContent = Justify.Center;
            _proc = new VisualElement { pickingMode = PickingMode.Ignore };
            _proc.style.width = 420; _proc.style.paddingLeft = 18; _proc.style.paddingRight = 18; _proc.style.paddingTop = 14; _proc.style.paddingBottom = 14;
            var bg = XenoarchPalette.PanelDeep; bg.a = 0.94f; _proc.style.backgroundColor = bg;
            _proc.style.borderLeftWidth = 2; _proc.style.borderRightWidth = 2; _proc.style.borderTopWidth = 2; _proc.style.borderBottomWidth = 2;
            _proc.style.borderLeftColor = XenoarchPalette.Frame; _proc.style.borderRightColor = XenoarchPalette.Frame; _proc.style.borderTopColor = XenoarchPalette.Frame; _proc.style.borderBottomColor = XenoarchPalette.Frame;
            _procLabel = new Label("PROCESSING SUBSURFACE RETURN...") { pickingMode = PickingMode.Ignore };
            _procLabel.style.fontSize = 16; _procLabel.style.color = XenoarchPalette.Highlight; _procLabel.style.unityFontStyleAndWeight = FontStyle.Bold; _procLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            var track = new VisualElement { pickingMode = PickingMode.Ignore }; track.style.height = 4; track.style.marginTop = 10; track.style.backgroundColor = XenoarchPalette.PanelDark;
            _procFill = new VisualElement { pickingMode = PickingMode.Ignore }; _procFill.style.height = 4; _procFill.style.backgroundColor = XenoarchPalette.Bar; _procFill.style.width = new Length(0, LengthUnit.Percent);
            track.Add(_procFill); _proc.Add(_procLabel); _proc.Add(track); wrap.Add(_proc); root.Add(wrap);
            XenoarchUI.Show(_proc, false);
        }

        void ShowProcessing(bool on, float progress)
        {
            if (_proc == null) return;
            XenoarchUI.Show(_proc, on);
            if (on) _procFill.style.width = new Length(Mathf.Clamp01(progress) * 100f, LengthUnit.Percent);
        }

        void SetText(string head, string body, bool warn = false)
        {
            if (_head == null) return;
            _head.text = head.ToUpperInvariant();
            _body.text = body;
            _body.style.color = warn ? XenoarchPalette.WarnText : XenoarchPalette.Text;
        }
    }
}
