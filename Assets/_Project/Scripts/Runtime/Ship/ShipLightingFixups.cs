using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// ZEN-138 runtime half of the ship lighting plan: the items that live as Ship_Starter scene overrides
    /// (the scene file is never edited for lights). For every Mark_1_StandMode in a loaded scene (skipping
    /// Mark_1_Fake and exterior copies) it:
    ///  1. disables scene-added duplicate lights (same name, same parent, same position and settings as a sibling,
    ///     e.g. Point Light (32)-(35) under Spaceship_Constellation_Body_1);
    ///  2. forces Hard shadows on the six P_Roof_03_D_LP roof spots (scene had a Hard/Soft mix);
    ///  3. trims the Bridge console-side "Point Light" from its scene override 6.63 to 2.0.
    /// Runs before ShipShadowBudget records authored shadow modes (BeforeSceneLoad) and again on sceneLoaded.
    /// Logs one [ShipLighting] line per ship.
    /// </summary>
    public static class ShipLightingFixups
    {
        static readonly HashSet<GameObject> s_done = new HashSet<GameObject>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { s_done.Clear(); SceneManager.sceneLoaded -= OnLoaded; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            SceneManager.sceneLoaded -= OnLoaded;
            SceneManager.sceneLoaded += OnLoaded;
            for (int i = 0; i < SceneManager.sceneCount; i++) Run(SceneManager.GetSceneAt(i));
        }

        static void OnLoaded(Scene s, LoadSceneMode m) => Run(s);

        static bool Under(Transform t, string name)
        {
            for (var c = t; c != null; c = c.parent)
                if (c.name == name || c.name.Contains("Ship Exterior")) return true;
            return false;
        }

        static void Run(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded) return;
            var roots = scene.GetRootGameObjects();
            for (int r = 0; r < roots.Length; r++)
            {
                var all = roots[r].GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < all.Length; i++)
                {
                    var t = all[i];
                    if (t.name != "Mark_1_StandMode" || Under(t, "Mark_1_Fake")) continue;
                    if (!s_done.Add(t.gameObject)) continue;
                    Fix(t);
                }
            }
        }

        static void Fix(Transform ship)
        {
            var lights = ship.GetComponentsInChildren<Light>(true);
            int dupes = 0, roofHard = 0, roofSeen = 0, bridgeTrim = 0;
            for (int i = 0; i < lights.Length; i++)
            {
                var a = lights[i];
                if (a == null || !a.enabled) continue;
                for (int j = 0; j < i; j++)
                {
                    var b = lights[j];
                    if (b == null || !b.enabled || b.transform.parent != a.transform.parent || b.name != a.name) continue;
                    if (b.type != a.type || Mathf.Abs(b.intensity - a.intensity) > 0.01f || Mathf.Abs(b.range - a.range) > 0.01f) continue;
                    if ((b.transform.position - a.transform.position).sqrMagnitude > 0.05f * 0.05f) continue;
                    var go = a.gameObject;
                    bool lightOnly = go.transform.childCount == 0 && go.GetComponents<Component>().Length <= 3; // Transform, Light, URP data
                    if (lightOnly) go.SetActive(false); else a.enabled = false;
                    dupes++;
                    break;
                }
            }
            for (int i = 0; i < lights.Length; i++)
            {
                var l = lights[i];
                if (l == null) continue;
                var p = l.transform.parent;
                if (l.type == LightType.Spot && l.name == "Spotlight" && p != null && p.name.StartsWith("P_Light_01")
                    && p.parent != null && p.parent.name == "P_Roof_03_D_LP")
                {
                    roofSeen++;
                    if (l.shadows == LightShadows.Soft) { l.shadows = LightShadows.Hard; roofHard++; }
                }
                if (l.type == LightType.Point && l.name == "Point Light" && p != null && p.name == "Spaceship_Constellation_Body_1"
                    && Mathf.Abs(l.intensity - 6.63f) < 0.05f)
                { l.intensity = 2.0f; bridgeTrim++; }
            }
            Debug.Log($"[ShipLighting] {ship.name} ({ship.gameObject.scene.name}): disabled {dupes} duplicate light(s); roof spots {roofSeen} found, {roofHard} Soft->Hard; bridge console point trimmed 6.63->2.0 x{bridgeTrim}.");
        }
    }
}

