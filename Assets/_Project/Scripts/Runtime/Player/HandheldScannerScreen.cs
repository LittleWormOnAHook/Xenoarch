using DMI.Xenoarch.Exploration;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Player
{
    /// <summary>
    /// Live readings on the Handheld Scanner's Screen plane. Same process as the cockpit Hold-Alt screens:
    /// UITK draws into a RenderTexture, which is applied as an unlit/emissive material on the Screen mesh
    /// Anthony added. Runtime only; the prefab asset is not edited. Does not sample font textures.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public sealed class HandheldScannerScreen : MonoBehaviour
    {
        const int RtWidth = 512;
        const int RtHeight = 288;
        const float RefreshHz = 12f;

        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");

        RenderTexture _rt;
        PanelSettings _panelSettings;
        UIDocument _doc;
        Material _mat;
        Material _original;
        Renderer _screen;
        Transform _heldRoot;
        Transform _gripBone;
        Quaternion _gripRotation;
        Vector3 _gripOffset;
        bool _gripRotationReady;
        float _gripReadyAt;
        FirstPersonArms _arms;
        Quaternion _lastRelToCam;
        float _stableSince = -1f;
        HeldToolCatalog _catalog;
        Label _mode, _sigPct, _rng, _brg, _dep, _status;
        VisualElement _sigFill;
        float _nextDraw;

        public void Attach(GameObject heldRoot)
        {
            _heldRoot = heldRoot != null ? heldRoot.transform : transform;
            _screen = FindScreen(heldRoot != null ? heldRoot.transform : transform);
            if (_screen == null) return;
            var animator = _heldRoot.GetComponentInParent<Animator>();
            _gripBone = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.RightIndexProximal) : null;
            if (_gripBone == null) _gripBone = _heldRoot.parent;
            _arms = _heldRoot.GetComponentInParent<FirstPersonArms>(true);
            if (_arms == null) _arms = Object.FindAnyObjectByType<FirstPersonArms>(FindObjectsInactive.Include);
            ResetGripCapture();
            foreach (var col in _screen.GetComponentsInChildren<Collider>(true))
                col.enabled = false;
            Build();
        }

        void OnDestroy() => Teardown();

        // Every re-equip re-learns the grip (the tool is deactivated while holstered, so OnEnable fires on each equip).
        void OnEnable() { if (_screen != null) ResetGripCapture(); }

        void ResetGripCapture()
        {
            _gripRotationReady = false;
            _stableSince = -1f;
            _gripReadyAt = Time.unscaledTime + 0.4f;
            _graceEndsAt = Time.unscaledTime + 2f;
        }
        float _graceEndsAt;

        /// <summary>HeldToolEntry.manualGrip on the scanner's catalog row: skip the auto alignment and use the catalog pose like every other tool.</summary>
        bool ManualGrip()
        {
            if (_catalog == null) _catalog = HeldToolCatalog.Load();
            var e = _catalog != null ? _catalog.EntryFor(HeldToolMeshFactory.ScannerId, 1) : null;
            return e != null && e.manualGrip;
        }

        /// <summary>True once the arm is fully up and the finger bone has stopped moving relative to the camera, so the grip is learned from the
        /// finished held pose. It used to be learned 0.4 s after the tool was first spawned, whatever the arm/animator were doing (mid-raise,
        /// mid-blend into the pistol hold, or lowered), and then kept for the rest of the session: sometimes right, sometimes tilted or huge.</summary>
        bool GripPoseSettled(Camera cam)
        {
            float now = Time.unscaledTime;
            if (now < _gripReadyAt || _gripBone == null) return false;
            if (_arms != null && (!_arms.IsHeld(Hand.Right) || _arms.RaiseWeight(Hand.Right) < 0.999f)) { _stableSince = -1f; return false; }
            var rel = Quaternion.Inverse(cam.transform.rotation) * _gripBone.rotation;
            if (_stableSince < 0f || Quaternion.Angle(rel, _lastRelToCam) > 0.25f) _stableSince = now;
            _lastRelToCam = rel;
            return now - _stableSince >= 0.25f || now >= _graceEndsAt;
        }

        void Teardown()
        {
            if (_screen != null && _original != null) _screen.sharedMaterial = _original;
            if (_rt != null) { _rt.Release(); Destroy(_rt); _rt = null; }
            if (_mat != null) { Destroy(_mat); _mat = null; }
            if (_panelSettings != null) { Destroy(_panelSettings); _panelSettings = null; }
            if (_doc != null && _doc.gameObject != null) Destroy(_doc.gameObject);
            _doc = null;
        }

        void LateUpdate()
        {
            if (_screen == null || _doc == null) return;
            if (Time.unscaledTime >= _nextDraw)
            {
                _nextDraw = Time.unscaledTime + 1f / RefreshHz;
                Refresh();
            }
            AlignHeldScanner();
        }

        void Build()
        {
            _rt = new RenderTexture(RtWidth, RtHeight, 0, RenderTextureFormat.ARGB32)
            {
                name = "HeldScannerScreen",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _rt.Create();

            var src = XenoarchUI.LoadPanelSettings();
            _panelSettings = src != null ? Instantiate(src) : ScriptableObject.CreateInstance<PanelSettings>();
            _panelSettings.targetTexture = _rt;
            _panelSettings.scaleMode = PanelScaleMode.ConstantPixelSize;
            _panelSettings.scale = 1f;
            _panelSettings.clearDepthStencil = true;
            _panelSettings.colorClearValue = XenoarchPalette.PanelDeep;
            // Off-screen RT only: do not map game-view pixels onto this panel (would steal HUD clicks).
            _panelSettings.SetScreenToPanelSpaceFunction(_ => new Vector2(float.NaN, float.NaN));

            // Root-level on purpose: the player root carries a UIDocument (InteractionPromptHud), and Unity treats any
            // UIDocument below another one as a nested child that must share the parent's PanelSettings. Parenting
            // this panel under the held tool made `panelSettings = _panelSettings` assert (Clone != shared asset)
            // and left the screen blank. Lifetime is owned by Teardown/OnDestroy, not by the transform hierarchy.
            var go = new GameObject("Held Scanner Panel");
            go.hideFlags = HideFlags.HideAndDontSave;
            _doc = go.AddComponent<UIDocument>();
            _doc.panelSettings = _panelSettings;
            _doc.sortingOrder = 0;
            BuildUi(_doc.rootVisualElement);

            _original = _screen.sharedMaterial;
            var shader = Shader.Find("Universal Render Pipeline/Unlit")
                         ?? Shader.Find("Unlit/Texture")
                         ?? Shader.Find("Sprites/Default");
            _mat = new Material(shader) { name = "HeldScannerScreenLive", hideFlags = HideFlags.HideAndDontSave };
            AssignTex(_mat, _rt);
            if (_mat.HasProperty("_BaseColor")) _mat.SetColor("_BaseColor", Color.white);
            if (_mat.HasProperty("_Color")) _mat.SetColor("_Color", Color.white);
            if (_mat.HasProperty(EmissionColorId))
            {
                _mat.EnableKeyword("_EMISSION");
                _mat.SetColor(EmissionColorId, new Color(1.6f, 1.6f, 1.6f));
                if (_mat.HasProperty(EmissionMapId)) _mat.SetTexture(EmissionMapId, _rt);
            }
            if (_mat.HasProperty("_Cull")) _mat.SetFloat("_Cull", 0f);
            // The device is rotated in its own plane; leave V unflipped so the readout remains upright.
            _screen.sharedMaterial = _mat;
            _screen.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _screen.receiveShadows = false;
            Refresh();
        }

        static void AssignTex(Material m, Texture tex)
        {
            if (m.HasProperty(BaseMapId)) m.SetTexture(BaseMapId, tex);
            if (m.HasProperty(MainTexId)) m.SetTexture(MainTexId, tex);
        }

        /// <summary>Keep the complete scanner level to the view, with the hand at the screen's lower-right corner.</summary>
        void AlignHeldScanner()
        {
            if (_screen == null || _heldRoot == null || _heldRoot.parent == null) return;
            if (ManualGrip()) return;
            var rig = PlayerRigLocator.Find();
            var cam = rig != null && rig.ViewCamera != null && rig.ViewCamera.isActiveAndEnabled ? rig.ViewCamera : Camera.main;
            if (cam == null) return;
            var screenTransform = _screen.transform;
            var current = Quaternion.LookRotation(screenTransform.up, screenTransform.forward);
            if (_gripBone != null && _gripRotationReady)
                _heldRoot.rotation = _gripBone.rotation * _gripRotation;
            else
            {
                var desired = Quaternion.LookRotation(-cam.transform.forward, -cam.transform.up);
                _heldRoot.rotation = desired * Quaternion.Inverse(current) * _heldRoot.rotation;
                if (_gripBone != null && GripPoseSettled(cam))
                {
                    _gripRotation = Quaternion.Inverse(_gripBone.rotation) * _heldRoot.rotation;
                    _gripOffset = Quaternion.Inverse(_gripBone.rotation) * (cam.transform.forward * 0.08f - cam.transform.right * 0.13f + cam.transform.up * 0.06f);
                    _gripRotationReady = true;
                }
            }
            var filter = _screen.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) return;
            var bounds = filter.sharedMesh.bounds;
            // After the in-plane rotation, local -X is the viewer's right and +Z is down.
            var corner = screenTransform.TransformPoint(new Vector3(bounds.min.x, bounds.center.y, bounds.max.z));
            var gripTarget = _gripBone != null && _gripRotationReady
                ? _gripBone.position + _gripBone.rotation * _gripOffset
                : (_gripBone != null ? _gripBone.position : _heldRoot.parent.position)
                  + cam.transform.forward * 0.08f - cam.transform.right * 0.13f + cam.transform.up * 0.06f;
            _heldRoot.position += gripTarget - corner;
        }

        void BuildUi(VisualElement root)
        {
            if (root == null) return;
            root.Clear();
            root.pickingMode = PickingMode.Ignore;
            root.style.width = RtWidth;
            root.style.height = RtHeight;
            root.style.backgroundColor = XenoarchPalette.PanelDeep;
            root.style.paddingLeft = 16;
            root.style.paddingRight = 16;
            root.style.paddingTop = 12;
            root.style.paddingBottom = 10;
            root.style.borderTopWidth = root.style.borderBottomWidth = root.style.borderLeftWidth = root.style.borderRightWidth = 3;
            var frame = XenoarchPalette.Frame;
            root.style.borderTopColor = root.style.borderBottomColor = root.style.borderLeftColor = root.style.borderRightColor = frame;

            var head = Row();
            head.Add(Lab("SCANNER", 18, XenoarchPalette.Primary, FontStyle.Bold));
            _mode = Lab("STANDBY", 18, XenoarchPalette.SecondaryText, FontStyle.Bold);
            _mode.style.marginLeft = StyleKeyword.Auto;
            head.Add(_mode);
            root.Add(head);
            root.Add(HLine(frame));

            var sig = Row();
            sig.style.marginTop = 10;
            sig.Add(Lab("SIG", 16, XenoarchPalette.SecondaryText));
            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.style.flexGrow = 1;
            track.style.height = 22;
            track.style.marginLeft = 12;
            track.style.marginRight = 12;
            track.style.backgroundColor = XenoarchPalette.PanelDark;
            track.style.borderTopWidth = track.style.borderBottomWidth = track.style.borderLeftWidth = track.style.borderRightWidth = 1;
            track.style.borderTopColor = track.style.borderBottomColor = track.style.borderLeftColor = track.style.borderRightColor = frame;
            _sigFill = new VisualElement { pickingMode = PickingMode.Ignore };
            _sigFill.style.height = Length.Percent(100);
            _sigFill.style.width = 0;
            _sigFill.style.backgroundColor = XenoarchPalette.Highlight;
            track.Add(_sigFill);
            sig.Add(track);
            _sigPct = Lab("--", 16, XenoarchPalette.SecondaryText);
            _sigPct.style.width = 56;
            _sigPct.style.unityTextAlign = TextAnchor.MiddleRight;
            sig.Add(_sigPct);
            root.Add(sig);

            root.Add(Stat("RNG", out _rng));
            root.Add(Stat("BRG", out _brg));
            root.Add(Stat("DEP", out _dep));

            root.Add(HLine(frame));
            _status = Lab("Ready. Pulse LMB.", 15, XenoarchPalette.SecondaryText);
            _status.style.marginTop = 6;
            _status.style.whiteSpace = WhiteSpace.Normal;
            root.Add(_status);
        }

        static VisualElement Row()
        {
            var r = new VisualElement { pickingMode = PickingMode.Ignore };
            r.style.flexDirection = FlexDirection.Row;
            r.style.alignItems = Align.Center;
            return r;
        }

        static VisualElement HLine(Color c)
        {
            var l = new VisualElement { pickingMode = PickingMode.Ignore };
            l.style.height = 2;
            l.style.marginTop = 6;
            l.style.marginBottom = 4;
            l.style.backgroundColor = c;
            return l;
        }

        VisualElement Stat(string name, out Label value)
        {
            var r = Row();
            r.style.marginTop = 8;
            var n = Lab(name, 16, XenoarchPalette.SecondaryText);
            n.style.width = 52;
            r.Add(n);
            value = Lab("--", 16, XenoarchPalette.Text);
            r.Add(value);
            return r;
        }

        static Label Lab(string text, float size, Color color, FontStyle style = FontStyle.Normal)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            l.style.fontSize = size;
            l.style.color = color;
            l.style.unityFontStyleAndWeight = style;
            l.style.marginLeft = l.style.marginRight = l.style.marginTop = l.style.marginBottom = 0;
            l.style.paddingLeft = l.style.paddingRight = l.style.paddingTop = l.style.paddingBottom = 0;
            return l;
        }

        void Refresh()
        {
            if (_mode == null) return;
            var scan = SurfaceScannerTool.Active;
            bool on = scan != null && scan.Equipped;
            string mode = !on ? "STANDBY" : scan.Sweeping ? "SWEEP" : scan.Refined ? "REFINED" : "SCAN";
            _mode.text = mode;
            _mode.style.color = !on ? XenoarchPalette.SecondaryText
                : scan.Sweeping || scan.Refined ? XenoarchPalette.Highlight
                : XenoarchPalette.Primary;

            if (!on)
            {
                SetBar(0f, false);
                SetStat(_rng, "--");
                SetStat(_brg, "--");
                SetStat(_dep, "--");
                _status.text = "No unit equipped.";
                _status.style.color = XenoarchPalette.SecondaryText;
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

            SetBar(signal, hasSignal);
            SetStat(_rng, hasRange ? $"{range:0.0} m" : "--");
            SetStat(_brg, hasBearing ? BearingText(bearing) : "--");
            SetStat(_dep, hasDepth ? $"{Mathf.Max(0f, depth):0.0} m" : "--");
            _status.text = status;
            _status.style.color = status != null && status.IndexOf("No signal") >= 0
                ? XenoarchPalette.WarnText
                : XenoarchPalette.SecondaryText;
        }

        void SetBar(float t01, bool on)
        {
            _sigPct.text = on ? $"{Mathf.RoundToInt(t01 * 100f)}%" : "--";
            _sigPct.style.color = on ? XenoarchPalette.Highlight : XenoarchPalette.SecondaryText;
            _sigFill.style.width = on ? Length.Percent(Mathf.Clamp01(t01) * 100f) : 0;
            _sigFill.style.backgroundColor = t01 >= 0.6f ? XenoarchPalette.Primary : XenoarchPalette.Highlight;
        }

        static void SetStat(Label l, string text)
        {
            if (l != null) l.text = text;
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

        static Renderer FindScreen(Transform root)
        {
            if (root == null) return null;
            var t = FindNamed(root, "Screen");
            if (t != null)
            {
                var r = t.GetComponent<Renderer>();
                if (r != null) return r;
            }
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
    }
}
