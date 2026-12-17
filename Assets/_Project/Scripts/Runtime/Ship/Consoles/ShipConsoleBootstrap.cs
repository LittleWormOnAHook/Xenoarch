using System.Collections;
using System.Collections.Generic;
using DMI.Xenoarch.Interaction;
using DMI.Xenoarch.UI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Runtime hookup for Phase 1 console pop-ups. Finds lift consoles, the Communication Terminal,
    /// and the two bridge side stations by name under the loaded ship — no prefab or scene edits.
    /// </summary>
    public sealed class ShipConsoleBootstrap : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (FindAnyObjectByType<ShipConsoleBootstrap>() != null) return;
            var go = new GameObject("[Xenoarch] Ship consoles");
            DontDestroyOnLoad(go);
            go.AddComponent<ShipConsoleBootstrap>();
            go.AddComponent<ConsolePopup>();
        }

        void OnEnable() => SceneManager.sceneLoaded += OnLoaded;
        void OnDisable() => SceneManager.sceneLoaded -= OnLoaded;
        void Start() => StartCoroutine(Later());
        void OnLoaded(Scene s, LoadSceneMode m) => StartCoroutine(Later(s.name));

        // shaderfix 2026-12-08: the runtime-created "Space_System" scene (SpaceFlightDirector.SpaceSceneName) holds no
        // ship consoles, so a load of it skips the console hookup (which walks every transform). The collider fix-up
        // still runs for every load, as before.
        const string SpaceSceneName = "Space_System";

        IEnumerator Later(string loadedScene = null)
        {
            yield return null; // directors / collider bootstrap first frame
            yield return null;
            if (loadedScene != SpaceSceneName) Hookup();
            InteractableColliderBootstrap.FixAll();
        }

        void Hookup()
        {
            // shaderfix 2026-12-08: one transform snapshot for the whole hookup instead of a full scene walk per lookup
            // (FindNamed / AllTransforms were called ~10 times). Hookup only adds components, toggles active state and
            // defers Destroy, so the set of transforms cannot change while it runs; first-match order is unchanged.
            BeginSnapshot();
            try { HookupInner(); }
            finally { EndSnapshot(); }
        }

        void HookupInner()
        {
            var lift = FindAnyObjectByType<ShuttleLift>();
            HookLift("Up Console", "console.lift.up", lift);
            HookLift("Down Console", "console.lift.down", lift);
            var down2 = FindNamed("Down Console (2)", true);
            var down1 = FindNamed("Down Console (1)", true);
            if (down2 != null)
            {
                HookLift(down2, "console.lift.down2", lift);
                if (down1 != null && (down1.position - down2.position).sqrMagnitude < 0.15f * 0.15f)
                    Debug.Log("[Xenoarch] Ship consoles: skipped colocated 'Down Console (1)' (same pose as '(2)').");
                else if (down1 != null)
                    HookLift(down1, "console.lift.down1", lift);
            }
            else if (down1 != null)
                HookLift(down1, "console.lift.down1", lift);

            HookComms();
            HookBridgeStations();
            HookEngineeringHub();
            DisableOldRefiner();
            DisableTestRingLab();
        }

        void HookLift(string name, string panelId, ShuttleLift lift)
        {
            var t = FindNamed(name, true);
            if (t != null) HookLift(t, panelId, lift);
            else Debug.Log("[Xenoarch] Ship consoles: no '" + name + "' in this scene.");
        }

        void HookLift(Transform t, string panelId, ShuttleLift lift)
        {
            if (t.GetComponent<ShipConsole>() != null) return;
            var sc = t.gameObject.AddComponent<ShipConsole>();
            sc.kind = ConsoleKind.LiftSystems;
            sc.panelId = panelId;
            sc.title = "Lift  /  Systems";
            sc.lift = lift != null ? lift : t.GetComponent<ShuttleLiftConsole>()?.lift;
            Debug.Log($"[Xenoarch] Ship consoles: hooked lift '{t.name}' as {panelId}.");
        }

        void HookComms()
        {
            // Lab_Table_2 is the comms table. The old Communication Terminal
            // (P_Console_Small_01) stays hidden: it still contains P_Stool_01 /
            // Stool_01, and that stool's solid BoxCollider sits ~1.24 m beside
            // the console, in front of the placed table. Never clone the table
            // onto the terminal pose, and never reactivate the terminal.
            Transform table = null;
            foreach (var candidate in AllTransforms(true))
                if (candidate.name == "Lab_Table_2" && !InNamed(candidate, "Mark_1_Fake")) { table = candidate; break; }

            var leftover = FindNamed("Comms Lab Table", true);
            if (leftover != null)
            {
                Debug.Log("[Xenoarch] Ship consoles: removed leftover 'Comms Lab Table' clone (runtime only; scene was not edited).");
                Object.Destroy(leftover.gameObject);
            }

            HideOldCommsTerminalAndStool();

            if (table == null)
            {
                Debug.LogWarning("[Xenoarch] Ship consoles: Lab_Table_2 was not found; Comms pop-up was not hooked up.");
                return;
            }

            if (table.GetComponent<ShipConsole>() != null) return;
            if (!table.gameObject.activeSelf) table.gameObject.SetActive(true);
            var sc = table.gameObject.AddComponent<ShipConsole>();
            sc.kind = ConsoleKind.Comms;
            sc.panelId = "console.comms";
            sc.title = "Comms  /  Traffic";
            var use = table.gameObject.AddComponent<ShipConsoleUse>();
            use.console = sc;
            Debug.Log("[Xenoarch] Ship consoles: hooked Comms on '" + table.name + "'.");
        }

        /// <summary>
        /// The Communication Terminal prefab includes a stool with a solid BoxCollider.
        /// Anthony removed the chair at this station; keep the terminal hidden and that
        /// collider disabled at runtime without editing the prefab or scene.
        /// </summary>
        static void HideOldCommsTerminalAndStool()
        {
            foreach (var terminal in AllTransforms(true))
            {
                if (terminal.name != "Communication Terminal") continue;
                if (InNamed(terminal, "Mark_1_Fake")) continue;
                if (terminal.gameObject.activeSelf)
                    terminal.gameObject.SetActive(false);
                foreach (var child in terminal.GetComponentsInChildren<Transform>(true))
                {
                    if (child.name != "P_Stool_01" && child.name != "Stool_01") continue;
                    foreach (var c in child.GetComponents<Collider>())
                        if (c.enabled) c.enabled = false;
                }
            }
        }

        void HookBridgeStations()
        {
            var found = new List<Transform>();
            foreach (var t in AllTransforms(true))
                if (t.name == "P_Cockpit_Tech_03_Rev_B") found.Add(t);
            if (found.Count == 0)
            {
                Debug.Log("[Xenoarch] Ship consoles: no bridge side stations (P_Cockpit_Tech_03_Rev_B) in this scene.");
                return;
            }
            var origin = ShipOrigin(found[0]);
            found.Sort((a, b) => LocalX(a, origin).CompareTo(LocalX(b, origin)));
            // Negative / smaller local X is port on Mark_1 (x ≈ −6 / +6).
            if (found.Count == 1)
            {
                bool port = LocalX(found[0], origin) < 0f;
                HookBridge(found[0], port);
                return;
            }
            HookBridge(found[0], true);
            HookBridge(found[found.Count - 1], false);
            if (found.Count > 2)
                Debug.LogWarning($"[Xenoarch] Ship consoles: found {found.Count} P_Cockpit_Tech_03_Rev_B objects; hooked the leftmost as port and the rightmost as starboard.");
        }

        void HookBridge(Transform t, bool port)
        {
            if (t.GetComponent<ShipConsole>() != null) return;
            var sc = t.gameObject.AddComponent<ShipConsole>();
            sc.kind = ConsoleKind.BridgeStation;
            sc.panelId = port ? "console.bridge.port" : "console.bridge.starboard";
            sc.title = "Bridge Station";
            sc.port = port;
            var use = t.gameObject.AddComponent<ShipConsoleUse>();
            use.console = sc;
            Debug.Log($"[Xenoarch] Ship consoles: hooked bridge {(port ? "port" : "starboard")} station '{t.name}' as {sc.panelId}.");
        }

        void HookEngineeringHub()
        {
            RestoreNavTable();
            var table = FindEngineeringTable();
            if (table == null)
            {
                Debug.Log("[Xenoarch] Engineering Hub: no P_Holo_Table_02 in this scene.");
                return;
            }
            if (table.GetComponent<EngineeringHubWindow>() == null)
            {
                table.gameObject.AddComponent<EngineeringHubWindow>();
                Debug.Log($"[Xenoarch] Engineering Hub: hooked '{PathOf(table)}' (prompt: Use Engineering Hub). P_Holo_Table_04 remains the Navigation table.");
            }
        }

        /// <summary>
        /// P_Holo_Table_04 is the Navigation table. If an earlier hook added a hub volume
        /// there or shrank the globe collider, undo it at runtime (prefab/scene untouched).
        /// </summary>
        void RestoreNavTable()
        {
            foreach (var hub in Object.FindObjectsByType<EngineeringHubWindow>(FindObjectsInactive.Include))
            {
                if (hub == null) continue;
                if (InNamed(hub.transform, "P_Holo_Table_02") && !InNamed(hub.transform, "Mark_1_Fake")) continue;
                Debug.Log($"[Xenoarch] Engineering Hub: removed hub volume from '{PathOf(hub.transform)}' so Navigation on P_Holo_Table_04 is unchanged.");
                Object.Destroy(hub);
            }
        }


        /// <summary>
        /// The engineering table is the walkable ship's <c>P_Holo_Table_02</c>
        /// (Mark_1_StandMode / _Props / P_Holo_Table_02). Skip the inactive Mark_1_Fake
        /// look-alike (t776 / t1117) and never hook the Navigation table P_Holo_Table_04.
        /// </summary>
        static Transform FindEngineeringTable()
        {
            Transform stand = null, any = null;
            foreach (var t in AllTransforms(true))
            {
                if (t.name != "P_Holo_Table_02") continue;
                if (InNamed(t, "Mark_1_Fake")) continue;
                if (InNamed(t, "P_Holo_Table_04")) continue;
                if (InNamed(t, "Mark_1_StandMode")) { stand = t; break; }
                any ??= t;
            }
            return stand != null ? stand : any;
        }

        void DisableOldRefiner()
        {
            int n = 0;
            foreach (var r in Object.FindObjectsByType<RefinerTerminal>(FindObjectsInactive.Include))
            {
                if (r == null || r.PanelHosted) continue;
                if (r.GetComponentInParent<EngineeringHubWindow>() != null) continue;
                if (r.gameObject.name != "Refiner" && !InNamed(r.transform, "P_Interior_Room_01")) continue;
                if (r.gameObject.activeSelf)
                {
                    r.gameObject.SetActive(false);
                    n++;
                    Debug.Log($"[Xenoarch] Engineering Hub: disabled old Refiner at '{PathOf(r.transform)}' (runtime only).");
                }
                else if (r.enabled)
                {
                    r.enabled = false;
                    n++;
                }
            }
            if (n == 0) Debug.Log("[Xenoarch] Engineering Hub: no active reactor-room Refiner to disable.");
        }

        void DisableTestRingLab()
        {
            int n = 0;
            foreach (var lab in Object.FindObjectsByType<ResearchTerminal>(FindObjectsInactive.Include))
            {
                if (lab == null || lab.PanelHosted) continue;
                if (lab.GetComponentInParent<EngineeringHubWindow>() != null) continue;
                if (!InNamed(lab.transform, "InteractionTestRing") && lab.gameObject.name != "Research Laboratory") continue;
                if (!lab.gameObject.activeSelf) continue;
                lab.gameObject.SetActive(false);
                n++;
                Debug.Log($"[Xenoarch] Engineering Hub: disabled '{PathOf(lab.transform)}' (runtime only; scene was not edited).");
            }
            if (n == 0) Debug.Log("[Xenoarch] Engineering Hub: no active test-ring Research Laboratory to disable.");
        }

        static bool InNamed(Transform t, string namePart)
        {
            for (var p = t; p != null; p = p.parent)
                if (p.name != null && p.name.IndexOf(namePart, System.StringComparison.Ordinal) >= 0)
                    return true;
            return false;
        }

        static string PathOf(Transform t)
        {
            var s = t.name;
            for (var p = t.parent; p != null; p = p.parent) s = p.name + "/" + s;
            return s;
        }

                static float LocalX(Transform t, Transform origin)
        {
            if (origin == null) return t.position.x;
            return origin.InverseTransformPoint(t.position).x;
        }

        static Transform ShipOrigin(Transform hint)
        {
            var named = FindNamed("Mark_1_StandMode", true) ?? FindNamed("Spaceship_Constellation_Body_1", true);
            if (named != null) return named;
            return hint != null ? hint.root : null;
        }

        static List<Transform> _snapshot;
        static Dictionary<string, Transform> _firstByName;

        static void BeginSnapshot()
        {
            _snapshot = new List<Transform>(4096);
            foreach (var t in WalkTransforms(true)) _snapshot.Add(t);
            _firstByName = new Dictionary<string, Transform>(_snapshot.Count);
            foreach (var t in _snapshot)
                if (t != null && !_firstByName.ContainsKey(t.name)) _firstByName.Add(t.name, t);
        }

        static void EndSnapshot() { _snapshot = null; _firstByName = null; }

        static Transform FindNamed(string name, bool inactive)
        {
            if (inactive && _firstByName != null)
                return _firstByName.TryGetValue(name, out var hit) && hit != null ? hit : null;
            foreach (var t in AllTransforms(inactive))
                if (t.name == name) return t;
            return null;
        }

        static IEnumerable<Transform> AllTransforms(bool inactive)
        {
            if (inactive && _snapshot != null) return _snapshot;
            return WalkTransforms(inactive);
        }

        static IEnumerable<Transform> WalkTransforms(bool inactive)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                if (!s.isLoaded) continue;
                foreach (var root in s.GetRootGameObjects())
                    foreach (var t in root.GetComponentsInChildren<Transform>(inactive))
                        yield return t;
            }
        }
    }
}
