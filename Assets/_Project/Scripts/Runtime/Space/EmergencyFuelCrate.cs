using System.Collections;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.UI;
using DMI.Xenoarch.World;
using UnityEngine.SceneManagement;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Surface emergency fuel (Anthony, 4 Dec 2026, t1015u): a crate (existing prop, emergencyFuel.cratePrefab) falls
    /// from crateDropHeight onto terrain crateDistance from the player's view, never inside a vehicle, and Interact
    /// moves its Fuel Cells (25 u each) into the backpack. The existing Fuel Cell paths then refuel the rover / ship.
    /// Persists like digging (t1026u-t1030u): a WorldPersistence placed entry (kind "fuelCrate", scene, body, pose,
    /// cells left) is written when it lands and replayed by PlacedWorldDirector on every visit / load until emptied.
    /// </summary>
    public sealed class EmergencyFuelCrate : MonoBehaviour, IInteractable
    {
        public const string Kind = "fuelCrate";
        int _cells;
        bool _landed;
        string _entryId;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void RegisterKind() => PlacedWorldDirector.Register(Kind, e =>
        {
            var ef = SpaceFlightSettings.Active != null ? SpaceFlightSettings.Active.emergencyFuel : null;
            if (ef == null || e.count <= 0) return null;
            var c = Build(e.count, ef);
            c._landed = true;
            c._entryId = e.id;
            return c.gameObject;
        });

        public Transform InteractionTransform => transform;
        public float MaxInteractDistance => 3f;
        public float GetPriority(in InteractionContext c) => _landed && _cells > 0 ? 1f : -1f;
        public string GetPrompt(in InteractionContext c) => $"Open fuel crate ({_cells} Fuel Cells)";
        public float GetHoldDuration(in InteractionContext c) => 0.4f;

        public bool TryInteract(in InteractionContext c)
        {
            var inv = c.Session != null ? c.Session.Inventory : XenoarchRuntime.Session?.Inventory;
            if (inv == null || _cells <= 0) return false;
            int added = inv.Add(SpaceEmergencyFuel.FuelCellId, _cells);
            if (added <= 0) { Toast.Show("Backpack full.", 3f); return false; }
            _cells -= added;
            Toast.Show(_cells > 0 ? $"Took {added} Fuel Cells. Backpack full ({_cells} left in the crate)." : $"Took {added} Fuel Cells.", 3.5f);
            var w = XenoarchRuntime.Session?.World;
            if (w != null) { if (_cells <= 0) w.Unplace(_entryId); else w.SetPlacedCount(_entryId, _cells); }
            if (_cells <= 0) Destroy(gameObject, 0.1f);
            return true;
        }

        public static bool TryDrop(int cells, out string why)
        {
            why = null;
            var s = SpaceFlightSettings.Active;
            var cam = Camera.main;
            if (s == null || cam == null) { why = "No drop point."; return false; }
            var ef = s.emergencyFuel;
            Vector3 origin = cam.transform.position;
            Vector3 up = SeamlessSurface.Landed ? SeamlessSurface.Up : Vector3.up;
            Vector3 fwd = Vector3.ProjectOnPlane(cam.transform.forward, up);
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.ProjectOnPlane(Vector3.forward, up);
            fwd.Normalize();
            for (int i = 0; i < 16; i++)
            {
                float ang = (i % 8) * 45f * (i % 2 == 0 ? 1f : -1f);
                float dist = ef.crateDistance * (i < 8 ? 1f : 1.8f);
                Vector3 p = origin + Quaternion.AngleAxis(ang, up) * fwd * dist;
                Vector3 top = p + up * ef.crateDropHeight;
                if (!Physics.Raycast(top, -up, out var hit, ef.crateDropHeight * 2f + 50f, ~0, QueryTriggerInteraction.Ignore)) continue;
                if (hit.rigidbody != null || hit.collider.GetComponentInParent<Rigidbody>() != null) continue;   // landed on a vehicle / prop
                if (Vector3.Angle(hit.normal, up) > 35f) continue;
                if (Blocked(hit.point, up)) continue;
                Spawn(cells, hit.point, hit.normal, up, ef);
                return true;
            }
            why = "No clear ground for the crate.";
            return false;
        }

        static bool Blocked(Vector3 ground, Vector3 up)
        {
            var hits = Physics.OverlapBox(ground + up * 1.2f, new Vector3(1.2f, 1f, 1.2f), Quaternion.FromToRotation(Vector3.up, up), ~0, QueryTriggerInteraction.Ignore);
            foreach (var h in hits) if (h.attachedRigidbody != null || h.GetComponentInParent<Rigidbody>() != null) return true;
            return false;
        }

        static EmergencyFuelCrate Build(int cells, SpaceFlightSettings.EmergencyFuelSettings ef)
        {
            GameObject go = ef.cratePrefab != null ? Instantiate(ef.cratePrefab) : GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "EmergencyFuelCrate (runtime)";
            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true)) mb.enabled = false;
            foreach (var rb in go.GetComponentsInChildren<Rigidbody>(true)) rb.isKinematic = true;
            var crate = go.AddComponent<EmergencyFuelCrate>();
            crate._cells = cells;
            return crate;
        }

        static void Spawn(int cells, Vector3 ground, Vector3 normal, Vector3 up, SpaceFlightSettings.EmergencyFuelSettings ef)
        {
            var crate = Build(cells, ef);
            var go = crate.gameObject;
            go.transform.rotation = Quaternion.FromToRotation(Vector3.up, normal) * Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
            go.transform.position = Vector3.zero;
            float lift = 0f;
            var rs = go.GetComponentsInChildren<Renderer>(true);
            if (rs.Length > 0) { var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds); float lo = 0f; for (int i = 0; i < 8; i++) { var cnr = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z); lo = Mathf.Min(lo, Vector3.Dot(cnr, normal)); } lift = -lo; }
            Vector3 land = ground + normal * lift;
            go.transform.position = land + up * ef.crateDropHeight;
            crate.StartCoroutine(crate.Fall(land, ef.crateFallSpeed));
        }

        /// <summary>Falls straight to <paramref name="land"/> (local down on a seamless body), no physics.</summary>
        IEnumerator Fall(Vector3 land, float speed)
        {
            float v = 2f;
            while ((transform.position - land).sqrMagnitude > 0.0001f)
            {
                v = Mathf.Min(v + 9.81f * Time.deltaTime, Mathf.Max(1f, speed));
                transform.position = Vector3.MoveTowards(transform.position, land, v * Time.deltaTime);
                yield return null;
            }
            transform.position = land;
            _landed = true;
            var w = XenoarchRuntime.Session?.World;
            if (w != null && string.IsNullOrEmpty(_entryId)) _entryId = PlacedWorldDirector.PlaceHere(Kind, gameObject, null, _cells)?.id;
            Toast.Show("Fuel crate landed. Open it for Fuel Cells.", 3.5f);
        }
    }
}