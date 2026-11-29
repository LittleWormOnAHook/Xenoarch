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
    /// procedural sonic placeholder). The probe and drill only appear when those items are actually owned
    /// (their equip paths already refuse if the inventory count is 0). Added by <see cref="PlayerToolsBootstrap"/>.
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
        }

        public bool HasTool => CurrentId() != null;

        /// <summary>The catalog row for the tool currently shown, if any.</summary>
        public HeldToolEntry CurrentEntry
        {
            get
            {
                var id = CurrentId();
                if (id == null || _catalog == null) return null;
                return _catalog.EntryFor(id, HeldToolCatalog.MkFor(id));
            }
        }

        /// <summary>The active held instance under the right hand slot, if any.</summary>
        public GameObject CurrentInstance
        {
            get
            {
                if (_shownKey != null && _instances.TryGetValue(_shownKey, out var inst)) return inst;
                return null;
            }
        }

        /// <summary>Copies the current instance's local pose into its catalog row. Returns the row, or null if nothing is held.</summary>
        public HeldToolEntry CaptureActivePose()
        {
            var inst = CurrentInstance;
            var entry = CurrentEntry;
            if (inst == null || entry == null) return null;
            entry.CopyFrom(inst.transform);
            var align = inst.GetComponent<HeldToolAlign>();
            if (align != null) align.CopyFrom(inst.transform);
            _appliedPos = entry.slotPosition;
            _appliedEuler = entry.slotEuler;
            _appliedScale = entry.slotScale;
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

        void Show(string itemId, int mk)
        {
            string key = VisualKey(itemId, mk);
            if (key == _shownKey) { SetHeld(itemId != null); return; }
            if (_shownKey != null && _instances.TryGetValue(_shownKey, out var prev) && prev != null)
                prev.SetActive(false);
            _shownKey = key;
            if (itemId == null) { SetHeld(false); return; }
            var inst = Ensure(itemId, mk, key);
            if (inst != null)
            {
                inst.SetActive(true);
                ApplyPose(inst, itemId, mk);
            }
            SetHeld(true);
        }

        void SetHeld(bool held)
        {
            if (_held == held) return;
            _held = held;
            if (_arms != null) _arms.SetHeld(Hand.Right, held);
        }

        void ApplyLivePose()
        {
            // Re-apply only when the catalog row changes so he can edit HeldToolCatalog in Play
            // (those edits stay) or drag the instance and then run Capture Held Tool Pose From Play.
            if (_shownKey == null) return;
            if (!_instances.TryGetValue(_shownKey, out var inst) || inst == null) return;
            var id = CurrentId();
            if (id == null || _catalog == null) return;
            var entry = _catalog.EntryFor(id, HeldToolCatalog.MkFor(id));
            if (entry == null) return;
            if (entry.slotPosition == _appliedPos && entry.slotEuler == _appliedEuler && entry.slotScale == _appliedScale)
                return;
            ApplyPose(inst, id, HeldToolCatalog.MkFor(id));
        }

        void ApplyPose(GameObject inst, string itemId, int mk)
        {
            var entry = _catalog != null ? _catalog.EntryFor(itemId, mk) : null;
            var align = inst.GetComponent<HeldToolAlign>();
            if (entry != null)
            {
                entry.ApplyTo(inst.transform);
                if (align != null) align.CopyFrom(entry);
                _appliedPos = entry.slotPosition;
                _appliedEuler = entry.slotEuler;
                _appliedScale = entry.slotScale;
                return;
            }
            if (align != null) align.ApplyTo(inst.transform);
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
                inst = SonicHeldModel.Build(itemId);   // fallback: procedural sonic model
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
            var entry = _catalog != null ? _catalog.EntryFor(itemId, mk) : null;
            var align = inst.GetComponent<HeldToolAlign>();
            if (align == null) align = inst.AddComponent<HeldToolAlign>();
            if (entry != null)
            {
                align.CopyFrom(entry);
                entry.ApplyTo(inst.transform);
                _appliedPos = entry.slotPosition;
                _appliedEuler = entry.slotEuler;
                _appliedScale = entry.slotScale;
            }
            else
                align.ApplyTo(inst.transform);
            if (SonicTools.KindOf(itemId) != SonicToolKind.None)
                SonicHeldModel.EnsureMuzzle(inst);
            foreach (var col in inst.GetComponentsInChildren<Collider>(true)) col.enabled = false;
            _instances[key] = inst;
            return inst;
        }
    }
}
