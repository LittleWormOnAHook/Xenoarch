using DMI.Xenoarch.Audio;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Inventory;
using DMI.Xenoarch.Items;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.UI;
using DMI.Xenoarch.World;
using UnityEngine;

namespace DMI.Xenoarch.Interaction
{
    /// <summary>
    /// Temporary world pickup for an item the player dropped from the inventory. Reuses the same interact prompt as
    /// placed pickups, but is not a once-per-playthrough <see cref="WorldObjectId"/> object (it can be taken again).
    /// Persists like digging (Anthony, 4 Dec 2026, t1029u): each drop is a WorldPersistence placed entry (kind
    /// "droppedItem") replayed by PlacedWorldDirector when its surface scene loads, and forgotten once taken.
    /// </summary>
    public sealed class DroppedItemPickup : MonoBehaviour, IInteractable
    {
        public string itemId;
        public int count = 1;
        public string instanceId;
        public string entryId;
        public const string Kind = "droppedItem";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void RegisterKind() => PlacedWorldDirector.Register(Kind, e =>
        {
            if (string.IsNullOrEmpty(e.payload) || e.count <= 0) return null;
            int bar = e.payload.IndexOf('|');
            string item = bar >= 0 ? e.payload.Substring(0, bar) : e.payload;
            string inst = bar >= 0 ? e.payload.Substring(bar + 1) : null;
            var items = XenoarchRuntime.Session != null ? XenoarchRuntime.Session.Items : null;
            var p = Make(item, e.count, string.IsNullOrEmpty(inst) ? null : inst, Vector3.zero, items);
            p.entryId = e.id;
            return p.gameObject;
        });

        void Taken() { XenoarchRuntime.Session?.World?.Unplace(entryId); Destroy(gameObject); }
        void Left() { XenoarchRuntime.Session?.World?.SetPlacedCount(entryId, count); }

        public Transform InteractionTransform => transform;

        public float GetPriority(in InteractionContext c) => !string.IsNullOrEmpty(itemId) && c.Session != null ? 1f : -1f;

        public string GetPrompt(in InteractionContext c)
        {
            if (string.IsNullOrEmpty(itemId) || c.Session == null) return null;
            string name = c.Session.Items != null && c.Session.Items.TryGetItem(itemId, out var d) ? d.DisplayNameOrId : itemId;
            return "Take " + name + (count > 1 ? $" x{count}" : "");
        }

        public float GetHoldDuration(in InteractionContext c) => 0f;

        public bool TryInteract(in InteractionContext c)
        {
            var s = c.Session;
            if (s == null || string.IsNullOrEmpty(itemId) || count <= 0) return false;
            if (!string.IsNullOrEmpty(instanceId))
            {
                if (!s.Inventory.AddInstance(itemId, instanceId))
                {
                    OverflowPrompt.Offer(new ItemStack(itemId, 1, instanceId),
                        "Backpack is full. Send this item to the ship, or stash it in a nearby shuttle or rover.",
                        sent => { if (sent > 0 && this != null) Taken(); });
                    return false;
                }
                UISound.Play(UISoundEvent.Pickup);
                Taken();
                return true;
            }
            int left = s.Inventory.Add(itemId, count);
            if (left == count)
            {
                OverflowPrompt.Offer(new ItemStack(itemId, count),
                    "Backpack is full. Send this item to the ship, or stash it in a nearby shuttle or rover.",
                    sent =>
                    {
                        if (this == null) return;
                        count -= sent;
                        if (count <= 0) Taken(); else Left();
                    });
                return false;
            }
            if (left > 0) { count = left; Left(); UISound.Play(UISoundEvent.Pickup); return true; }
            UISound.Play(UISoundEvent.Pickup);
            Taken();
            return true;
        }

        /// <summary>Spawns the drop in front of the player. Returns false if there is no player or the stack is empty.</summary>
        public static bool SpawnInFrontOfPlayer(ItemStack stack, IItemLookup items)
        {
            if (stack == null || stack.IsEmpty) return false;
            var rig = PlayerRigLocator.Find();
            if (rig == null || rig.Root == null) return false;
            var origin = rig.Root.position + rig.Root.forward * 1.6f + rig.Root.up * 1.2f;
            var pos = origin;
            Vector3 up = DMI.Xenoarch.SpaceFlight.SeamlessSurface.Landed ? DMI.Xenoarch.SpaceFlight.SeamlessSurface.Up : Vector3.up;
            if (Physics.Raycast(origin + up, -up, out var hit, 8f))
                pos = hit.point + up * 0.18f;

            var p = Make(stack.itemId, Mathf.Max(1, stack.count), stack.instanceId, pos, items);
            p.entryId = PlacedWorldDirector.PlaceHere(Kind, p.gameObject, stack.itemId + "|" + (stack.instanceId ?? ""), p.count)?.id;
            return true;
        }
        static DroppedItemPickup Make(string itemId, int count, string instanceId, Vector3 pos, IItemLookup items)
        {
            string name = items != null && items.TryGetItem(itemId, out var def) ? def.DisplayNameOrId : itemId;
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "Dropped " + name;
            go.transform.position = pos;
            go.transform.localScale = new Vector3(0.28f, 0.28f, 0.28f);
            var rend = go.GetComponent<Renderer>();
            if (rend != null) rend.material.color = new Color(0.55f, 0.82f, 1f);
            var p = go.AddComponent<DroppedItemPickup>();
            p.itemId = itemId;
            p.count = Mathf.Max(1, count);
            p.instanceId = instanceId;
            return p;
        }    }
}
