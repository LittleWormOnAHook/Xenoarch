using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Keeps the ship's realtime spot / point shadows inside URP's 2048x2048 additional-light shadow atlas. Mark_1 ships with 7 Mixed
    /// soft-shadow spots plus 1 Mixed shadowed point light (6 atlas slots), and URP answered by shrinking every shadow map
    /// ("Reduced additional punctual light shadows resolution...", thousands of times per session). At runtime (no prefab / scene
    /// edit) this keeps shadows on the strongest <see cref="MaxShadowedSpots"/> ship spot lights (the roof lights that define the
    /// cabin look) and turns them off on the minor spots and on every shadowed ship point light. The sun / exterior shadows
    /// (directional, not in the atlas) and the player's torch are untouched. Runtime instances only; nothing is saved.
    /// </summary>
    public sealed class ShipShadowBudget : MonoBehaviour
    {
        /// <summary>Shadowed ship spot lights allowed to keep their shadows (one atlas slot each).</summary>
        public const int MaxShadowedSpots = 4;

        const string HostName = "[Xenoarch Ship Shadow Budget]";
        static ShipShadowBudget s_instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (s_instance != null) return;
            var go = new GameObject(HostName) { hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<ShipShadowBudget>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_instance = null;

        void Awake()
        {
            if (s_instance != null && s_instance != this) { Destroy(gameObject); return; }
            s_instance = this;
        }

        void OnEnable() => SceneManager.sceneLoaded += OnLoaded;
        void OnDisable()
        {
            SceneManager.sceneLoaded -= OnLoaded;
            if (s_instance == this) s_instance = null;
        }

        void Start() => StartCoroutine(ApplyLater());
        void OnLoaded(Scene s, LoadSceneMode m) => StartCoroutine(ApplyLater());

        // The ship may be placed by a director a moment after the scene loads: apply once next frame and again a few seconds later (idempotent).
        IEnumerator ApplyLater()
        {
            yield return null;
            Apply();
            yield return new WaitForSecondsRealtime(3f);
            Apply();
        }

        struct Cand { public Light light; public string path; }

        public static void Apply()
        {
            var switchers = FindObjectsByType<ShipSkinSwitcher>(FindObjectsInactive.Exclude);
            if (switchers.Length == 0) return;
            var spots = new List<Cand>();
            var disabled = new StringBuilder();
            var kept = new StringBuilder();
            int off = 0, keep = 0;
            foreach (var sw in switchers)
            {
                spots.Clear();
                foreach (var l in sw.GetComponentsInChildren<Light>(false))
                {
                    if (l == null || !l.enabled || l.shadows == LightShadows.None) continue;
                    if (l.type != LightType.Spot && l.type != LightType.Point) continue;       // directional / area never use the atlas slots
                    if (l.bakingOutput.lightmapBakeType == LightmapBakeType.Baked) continue;   // baked lights draw no realtime shadows
                    if (l.type == LightType.Point)
                    {
                        l.shadows = LightShadows.None;   // a shadowed point light burns 6 atlas slots
                        off++; Append(disabled, l, sw.transform, "point");
                    }
                    else spots.Add(new Cand { light = l, path = PathOf(l.transform, sw.transform) });
                }
                spots.Sort((a, b) =>
                {
                    int c = b.light.intensity.CompareTo(a.light.intensity);
                    return c != 0 ? c : string.CompareOrdinal(a.path, b.path);
                });
                for (int i = 0; i < spots.Count; i++)
                {
                    if (i < MaxShadowedSpots) { keep++; if (kept.Length > 0) kept.Append(", "); kept.Append(spots[i].path); continue; }
                    spots[i].light.shadows = LightShadows.None;
                    off++; Append(disabled, spots[i].light, sw.transform, "spot");
                }
            }
            if (off > 0)
                Debug.Log($"[Xenoarch] Ship shadow budget: kept shadows on {keep} hero spot(s) [{kept}]; disabled shadows on {off} minor light(s): {disabled}");
        }

        static void Append(StringBuilder sb, Light l, Transform root, string kind)
        {
            if (sb.Length > 0) sb.Append("; ");
            sb.Append(kind).Append(' ').Append(PathOf(l.transform, root)).Append(" (I=").Append(l.intensity.ToString("0.##")).Append(')');
        }

        static string PathOf(Transform t, Transform root)
        {
            var sb = new StringBuilder(t.name);
            for (var p = t.parent; p != null && p != root.parent; p = p.parent) sb.Insert(0, p.name + "/");
            return sb.ToString();
        }
    }
}