using System.Collections.Generic;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Lighting;
using DMI.Xenoarch.Excavation;
using DMI.Xenoarch.Exploration;
using UnityEngine;

namespace DMI.Xenoarch.Player
{
    /// <summary>
    /// Shows the matching first-person tool model on <see cref="FirstPersonArms.RightSlot"/> when a tool is
    /// equipped from the hotbar, and raises the arm via <see cref="FirstPersonArms.SetHeld"/>. Hidden on
    /// holster or tool switch. Authored prefabs come from <see cref="HeldToolCatalog"/> (preferred over the
    /// procedural sonic placeholder). Added by <see cref="PlayerToolsBootstrap"/>.
    /// </summary>
    public sealed class HeldToolVisuals : MonoBehaviour
    {
        FirstPersonArms _arms;
        DigTool _dig;
        DepthProbeTool _probe;
        SurfaceScannerTool _scanner;
        HeldToolCatalog _catalog;
        HeldToolMeshFactory.Materials _runtimeMats;
        readonly Dictionary<string, GameObject> _instances = new Dictionary<string, GameObject>();
        string _shownKey;
        bool _held;
        Vector3 _appliedPos, _appliedEuler, _appliedScale;
        Vector3 _catalogPos, _catalogEuler, _catalogScale;

        void Awake()
        {
            _arms = GetComponentInChildren<FirstPersonArms>(true);
            _dig = GetComponent<DigTool>();
            _probe = GetComponent<DepthProbeTool>();
            _scanner = GetComponentInChildren<SurfaceScannerTool>(true);
            _catalog = HeldToolCatalog.Load();
        }

        void OnDisable()
        {
            Show(null, 1);
            SetHeld(false);
            if (_arms != null) _arms.SetHeldOverride(null);
        }

        public bool HasTool => CurrentId() != null;

        public HeldToolEntry CurrentEntry
        {
            get
            {
                var id = CurrentId();
                if (id == null || _catalog == null) return null;
                return _catalog.EntryFor(id, HeldToolCatalog.MkFor(id));
            }
        }

        public GameObject CurrentInstance
        {
            get
            {
                if (_shownKey != null && _instances.TryGetValue(_shownKey, out var inst)) return inst;
                return null;
            }
        }

        /// <summary>True when the equipped tool is firing, sweeping or pulsing (drives use-vibration, not the shovel reach).</summary>
        public bool ToolInUse
        {
            get
            {
                if (_scanner != null && _scanner.Equipped) return _scanner.Using;
                if (_probe != null && _probe.Equipped) return _probe.Using;
                if (_dig != null) return _dig.Using;
                return false;
            }
        }

        public HeldToolEntry CaptureActivePose()
        {
            var inst = CurrentInstance;
            var entry = CurrentEntry;
            if (inst == null || entry == null) return null;
            // Prefer the instance's current local pose so a Scene-view drag (including while paused) is what gets saved.
            bool fine = IsFineGrip(CurrentId());
            entry.CopyFrom(inst.transform, fine);
            var align = inst.GetComponent<HeldToolAlign>();
            if (align != null) align.CopyFrom(entry, fine);
            entry.ApplyTo(inst.transform, fine);
            return entry;
        }

        void LateUpdate()
        {
            if (_arms == null) _arms = GetComponentInChildren<FirstPersonArms>(true);
            if (_dig == null) _dig = GetComponent<DigTool>();
            if (_probe == null) _probe = GetComponent<DepthProbeTool>();
            if (_scanner == null) _scanner = GetComponentInChildren<SurfaceScannerTool>(true);
            if (_arms != null && _arms.ForcedHidden)
            {
                Show(null, 1);
                foreach (var inst in _instances.Values) if (inst != null) inst.SetActive(false);
                return;
            }
            var id = CurrentId();
            int mk = id == null ? 1 : HeldToolCatalog.MkFor(id);
            Show(id, mk);
            CleanupOrphans();
            ApplyLivePose();
        }

        string CurrentId()
        {
            if (XenoarchRuntime.Session == null) return null;
            if (_scanner != null && _scanner.Equipped) return HeldToolMeshFactory.ScannerId;
            if (_probe != null && _probe.Equipped) return HeldToolMeshFactory.ProbeId;
            if (_dig != null && _dig.Equipped >= 0)
            {
                var all = DigTools.All;
                int i = _dig.Equipped;
                if (i >= 0 && i < all.Length) return all[i].itemId;
            }
            var lighting = GetComponent<PlayerLighting>() ?? GetComponentInParent<PlayerLighting>();
            if (lighting != null && lighting.FlashlightEquipped) return PlayerLighting.FlashlightId;
            return null;
        }

        static string VisualKey(string itemId, int mk) => itemId == null ? null : itemId + "#" + mk;

        /// <summary>The Sonic Excavator while Focus is Fine ("Fine focus"): same model, its own grip (HeldToolEntry.fine*).</summary>
        static bool IsFineGrip(string itemId) => itemId == SonicTools.ExcavatorId && SonicTools.IsFine(SonicToolKind.Excavator);

        void Show(string itemId, int mk)
        {
            string key = VisualKey(itemId, mk);
            if (key == _shownKey) { SetHeld(itemId != null); return; }
            if (_shownKey != null && _instances.TryGetValue(_shownKey, out var prev) && prev != null)
                prev.SetActive(false);
            _shownKey = key;
            if (itemId == null)
            {
                SetHeld(false);
                if (_arms != null) _arms.SetHeldOverride(null);
                return;
            }
            var inst = Ensure(itemId, mk, key);
            if (inst != null)
            {
                inst.SetActive(true);
                ApplyPose(inst, itemId, mk);
            }
            // Always push the raise to the arms on a tool change: a tool's own Holster() (e.g. the dig tool handing over to the scanner)
            // lowers the arm without touching _held, which used to leave the new tool shown with the arm down.
            _held = true;
            if (_arms != null) _arms.SetHeld(Hand.Right, true);
            ApplyGripOverride(itemId, mk);
        }

        void ApplyGripOverride(string itemId, int mk)
        {
            if (_arms == null) return;
            var entry = _catalog != null ? _catalog.EntryFor(itemId, mk) : null;
            _arms.SetHeldOverride(entry != null && entry.IsPistol ? _catalog.pistolHeldClip : null);
        }

        void SetHeld(bool held)
        {
            if (_held == held) return;
            _held = held;
            if (_arms != null) _arms.SetHeld(Hand.Right, held);
        }

        bool _vibrating;

        /// <summary>In-game pause (timeScale 0) or Unity editor pause: leave the instance alone so it can be dragged in the Scene view.</summary>
        static bool PoseEditPaused => Time.timeScale <= 0.001f;

        void ApplyLivePose()
        {
            if (_shownKey == null) return;
            if (!_instances.TryGetValue(_shownKey, out var inst) || inst == null) return;
            var id = CurrentId();
            if (id == null || _catalog == null) return;
            var entry = _catalog.EntryFor(id, HeldToolCatalog.MkFor(id));
            if (entry == null) return;
            if (PoseEditPaused) return;
            bool fine = IsFineGrip(id);
            bool catalogChanged = entry.PosFor(fine) != _catalogPos || entry.EulerFor(fine) != _catalogEuler || entry.ScaleFor(fine) != _catalogScale;
            if (catalogChanged) ApplyPose(inst, id, HeldToolCatalog.MkFor(id));
            ApplyUseVibration(inst, entry);
        }

        void CleanupOrphans()
        {
            var slot = _arms != null ? _arms.RightSlot : null;
            if (slot == null) return;
            for (int i = slot.childCount - 1; i >= 0; i--)
            {
                var ch = slot.GetChild(i);
                if (ch == null) continue;
                bool known = false;
                foreach (var inst in _instances.Values)
                    if (inst == ch.gameObject) { known = true; break; }
                if (known) continue;
                // Leftover copies from a failed first spawn (exception before the instance was cached).
                if (ch.GetComponent<HandheldScannerScreen>() != null
                    || ch.name.IndexOf("Handheld Scanner", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    Destroy(ch.gameObject);
            }
        }

        void ApplyPose(GameObject inst, string itemId, int mk)
        {
            var entry = _catalog != null ? _catalog.EntryFor(itemId, mk) : null;
            var align = inst.GetComponent<HeldToolAlign>();
            if (entry != null)
            {
                bool fine = IsFineGrip(itemId);
                entry.ApplyTo(inst.transform, fine);
                if (align != null) align.CopyFrom(entry, fine);
                _catalogPos = entry.PosFor(fine);
                _catalogEuler = entry.EulerFor(fine);
                _catalogScale = entry.ScaleFor(fine);
                FitHeldVisual(inst, itemId == HeldToolMeshFactory.ScannerId);
                return;
            }
            if (align != null) align.ApplyTo(inst.transform);
            FitHeldVisual(inst, itemId == HeldToolMeshFactory.ScannerId);
        }

        static void ApplyHeldLayer(GameObject inst, Transform slot)
        {
            if (inst == null || slot == null) return;
            int layer = slot.gameObject.layer;
            var trs = inst.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < trs.Length; i++) trs[i].gameObject.layer = layer;
        }

        /// <summary>Copy the hand-slot layer, and if a prefab's pivot/pose leaves the mesh far from the hand or behind
        /// the view, pull it back into a typical held position and shrink oversized models. Catalog pose still wins when
        /// it already sits in the hand (so a captured grip is kept).</summary>
        void FitHeldVisual(GameObject inst, bool scanner)
        {
            var slot = _arms != null ? _arms.RightSlot : null;
            if (inst == null || slot == null) return;
            ApplyHeldLayer(inst, slot);
            var rends = inst.GetComponentsInChildren<Renderer>(true);
            if (rends == null || rends.Length == 0) return;
            for (int i = 0; i < rends.Length; i++) if (rends[i] != null) rends[i].enabled = true;
            // Measured in HandSlot space, not world space: a world AABB changes size with the hand's animated rotation, so the
            // "too big, shrink it" test used to flip between equips (the scanner sometimes came out huge) depending on the arm pose.
            if (!SlotSpaceBounds(rends, slot, out var b)) return;
            float k = Mathf.Max(0.0001f, slot.lossyScale.x);
            float size = b.size.magnitude * k;
            if (size > 0.7f)
            {
                inst.transform.localScale *= 0.45f / size;
                if (!SlotSpaceBounds(rends, slot, out b)) return;
            }
            var delta = new Vector3(0.03f, -0.01f, 0.06f) - b.center;
            if (delta.sqrMagnitude * k * k > 0.25f * 0.25f) inst.transform.localPosition += delta;
            if (scanner) inst.transform.localScale *= 2f;
            var t = inst.transform;
            _appliedPos = t.localPosition;
            _appliedEuler = t.localEulerAngles;
            _appliedScale = t.localScale;
        }

        /// <summary>Union of the visible mesh renderers' bounds in HandSlot space (independent of the hand's animated pose).</summary>
        static bool SlotSpaceBounds(Renderer[] rends, Transform slot, out Bounds b)
        {
            b = default;
            bool any = false;
            for (int i = 0; i < rends.Length; i++)
            {
                var r = rends[i];
                if (r == null || !r.enabled || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                var lb = r.localBounds; var tr = r.transform;
                for (int c = 0; c < 8; c++)
                {
                    var corner = lb.center + Vector3.Scale(lb.extents, new Vector3((c & 1) != 0 ? 1f : -1f, (c & 2) != 0 ? 1f : -1f, (c & 4) != 0 ? 1f : -1f));
                    var p = slot.InverseTransformPoint(tr.TransformPoint(corner));
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; }
                    else b.Encapsulate(p);
                }
            }
            return any;
        }

        void ApplyUseVibration(GameObject inst, HeldToolEntry entry)
        {
            if (inst == null || entry == null) return;
            var t = inst.transform;
            // Handheld scanner stays still while pulsing / sweeping; ticks, glow and readout still run.
            bool scannerHeld = _scanner != null && _scanner.Equipped;
            if (scannerHeld || !ToolInUse || entry.vibrationAmplitude <= 0f || entry.vibrationFrequency <= 0f)
            {
                if (_vibrating)
                {
                    t.localPosition = _appliedPos;
                    t.localRotation = Quaternion.Euler(_appliedEuler);
                    _vibrating = false;
                }
                return;
            }
            _vibrating = true;
            float time = Time.time * entry.vibrationFrequency;
            float amp = entry.vibrationAmplitude;
            // Smooth Perlin noise, independent axes. Rotation scales with amplitude (1.5 mm → ~0.3°).
            float ang = amp * (0.3f / 0.0015f);
            float nx = (Mathf.PerlinNoise(time, 0.17f) - 0.5f) * 2f;
            float ny = (Mathf.PerlinNoise(0.41f, time) - 0.5f) * 2f;
            float nz = (Mathf.PerlinNoise(time, 0.73f) - 0.5f) * 2f;
            float np = (Mathf.PerlinNoise(time, 1.11f) - 0.5f) * 2f;
            float nyw = (Mathf.PerlinNoise(1.43f, time) - 0.5f) * 2f;
            float nr = (Mathf.PerlinNoise(time, 1.79f) - 0.5f) * 2f;
            t.localPosition = _appliedPos + new Vector3(nx, ny, nz) * amp;
            t.localRotation = Quaternion.Euler(_appliedEuler + new Vector3(np, nyw, nr) * ang);
        }

        GameObject Ensure(string itemId, int mk, string key)
        {
            if (_instances.TryGetValue(key, out var existing) && existing != null) return existing;
            var slot = _arms != null ? _arms.RightSlot : null;
            if (slot == null) return null;
            GameObject prefab = _catalog != null ? _catalog.PrefabFor(itemId, mk) : null;
            GameObject inst = null;
            if (prefab != null)
            {
                inst = Instantiate(prefab, slot);
                inst.name = prefab.name;
            }
            else
            {
                inst = SonicHeldModel.Build(itemId);
                if (inst != null) inst.transform.SetParent(slot, false);
                else
                {
                    if (_runtimeMats == null) _runtimeMats = HeldToolMeshFactory.MakeRuntimeMaterials();
                    inst = HeldToolMeshFactory.Build(itemId, _runtimeMats);
                    if (inst == null) return null;
                    inst.transform.SetParent(slot, false);
                }
            }
            inst.transform.SetParent(slot, false);
            // Cache before any work that can throw (e.g. a screen attach), so a failure cannot spawn a new copy every frame.
            _instances[key] = inst;
            var entry = _catalog != null ? _catalog.EntryFor(itemId, mk) : null;
            var align = inst.GetComponent<HeldToolAlign>();
            if (align == null) align = inst.AddComponent<HeldToolAlign>();
            if (entry != null)
            {
                bool fine = IsFineGrip(itemId);
                align.CopyFrom(entry, fine);
                entry.ApplyTo(inst.transform, fine);
                _catalogPos = entry.PosFor(fine);
                _catalogEuler = entry.EulerFor(fine);
                _catalogScale = entry.ScaleFor(fine);
                FitHeldVisual(inst, itemId == HeldToolMeshFactory.ScannerId);
            }
            else
            {
                align.ApplyTo(inst.transform);
                FitHeldVisual(inst, itemId == HeldToolMeshFactory.ScannerId);
            }
            if (SonicTools.KindOf(itemId) != SonicToolKind.None)
                SonicHeldModel.EnsureMuzzle(inst);
            foreach (var col in inst.GetComponentsInChildren<Collider>(true)) col.enabled = false;
            if (itemId == HeldToolMeshFactory.ScannerId)
            {
                var screen = inst.GetComponent<HandheldScannerScreen>() ?? inst.AddComponent<HandheldScannerScreen>();
                screen.Attach(inst);
            }
            return inst;
        }
    }
}
