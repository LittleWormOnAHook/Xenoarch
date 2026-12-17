using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Ship
{
    /// <summary>
    /// Caps how many additional (spot / point) lights may cast realtime shadows at once, so URP does not shrink the
    /// additional-light shadow atlas. The PC pipeline asset holds a 4096x4096 16-bit atlas (32 MB) with a High tier of
    /// 512, which fits 64 slices — enough for the Mark_1 interior's worst case of 28 slices (10 soft spots + 3 soft
    /// points x 6) even in the editor, before this budget runs. At play time this still turns shadows off on every
    /// shadowed point light (6 atlas slots each) and keeps them only on the nearest / most important
    /// <see cref="MaxShadowedSpots"/> spots (cabin roof lights, rover headlights, the player's helmet lamp). Directional
    /// lights (the sun) are untouched. Runtime instances only; originals are restored when a light becomes a winner
    /// again; nothing is saved to a prefab or scene.
    /// </summary>
    public sealed class ShipShadowBudget : MonoBehaviour
    {
        /// <summary>Shadowed spot lights allowed to keep their shadows (one atlas slot each).</summary>
        public const int MaxShadowedSpots = 8;

        const string HostName = "[Xenoarch Ship Shadow Budget]";
        const float RefreshInterval = 0.25f;
        static ShipShadowBudget s_instance;
        static readonly Dictionary<EntityId, LightShadows> s_original = new Dictionary<EntityId, LightShadows>(64);
        static readonly List<Cand> s_spots = new List<Cand>(64);
        static int s_lastKeepHash;
        // Hysteresis (t1182u): a light that already holds a shadow slot keeps it unless a challenger out-scores it by this factor,
        // and the log / hash only react to the SET of winners, not their order. Without it the 3P flight loop re-ranked and
        // toggled shadows about 0.4 times a second.
        const float KeepBonus = 1.35f;
        static readonly HashSet<EntityId> s_winners = new HashSet<EntityId>();
        static readonly HashSet<EntityId> s_seen = new HashSet<EntityId>();
        static float s_next;

        struct Cand
        {
            public Light light;
            public float score;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        { if (!DMI.Xenoarch.Core.XenoarchBootGate.Allow()) return;
            if (s_instance != null) return;
            var go = new GameObject(HostName) { hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<ShipShadowBudget>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_instance = null;
            s_original.Clear();
            s_spots.Clear();
            s_lastKeepHash = 0;
            s_winners.Clear();
            s_seen.Clear();
            s_next = 0f;
        }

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

        void Start() => Apply();
        void OnLoaded(Scene s, LoadSceneMode m) { s_next = 0f; Apply(); }

        void LateUpdate()
        {
            if (Time.unscaledTime < s_next) return;
            s_next = Time.unscaledTime + RefreshInterval;
            Apply();
        }

        /// <summary>Re-evaluate every shadowed punctual light against the camera. Safe to call often; idempotent.</summary>
        public static void Apply()
        {
            var cam = Camera.main;
            if (cam == null)
            {
                var cams = Camera.allCameras;
                if (cams != null && cams.Length > 0) cam = cams[0];
            }
            Vector3 eye = cam != null ? cam.transform.position : Vector3.zero;
            bool haveEye = cam != null;

            var found = Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude);
            s_spots.Clear();
            int offPoints = 0;

            for (int i = 0; i < found.Length; i++)
            {
                var l = found[i];
                if (l == null || !l.isActiveAndEnabled) continue;
                if (l.type != LightType.Spot && l.type != LightType.Point) continue;
                if (l.bakingOutput.lightmapBakeType == LightmapBakeType.Baked) continue;

                var id = l.GetEntityId();
                if (!s_original.ContainsKey(id))
                    s_original[id] = l.shadows;   // remember the authored mode, including already-None so we never invent shadows
                var authored = s_original[id];
                if (authored == LightShadows.None) continue;

                if (l.type == LightType.Point)
                {
                    if (l.shadows != LightShadows.None) l.shadows = LightShadows.None;
                    offPoints++;
                    continue;
                }

                float sc = Score(l, eye, haveEye);
                if (s_winners.Contains(id)) sc *= KeepBonus;   // incumbent bonus
                s_spots.Add(new Cand { light = l, score = sc });
            }

            // Highest score first. Insertion sort stays allocation-free for the usual handful of spots.
            for (int i = 1; i < s_spots.Count; i++)
            {
                var v = s_spots[i];
                int j = i - 1;
                while (j >= 0 && s_spots[j].score < v.score) { s_spots[j + 1] = s_spots[j]; j--; }
                s_spots[j + 1] = v;
            }

            int keepHash = 17;
            int keep = 0;
            s_seen.Clear();
            for (int i = 0; i < s_spots.Count; i++)
            {
                var l = s_spots[i].light;
                if (i < MaxShadowedSpots)
                {
                    var want = s_original[l.GetEntityId()];
                    if (l.shadows != want) l.shadows = want;
                    keep++;
                    s_seen.Add(l.GetEntityId());
                    unchecked { keepHash += l.GetEntityId().GetHashCode(); }   // order-independent
                }
                else if (l.shadows != LightShadows.None)
                {
                    l.shadows = LightShadows.None;
                }
            }

            s_winners.Clear();
            foreach (var w in s_seen) s_winners.Add(w);

            if (keepHash != s_lastKeepHash)
            {
                s_lastKeepHash = keepHash;
                int offSpots = s_spots.Count > MaxShadowedSpots ? s_spots.Count - MaxShadowedSpots : 0;
                Debug.Log($"[Xenoarch] Ship shadow budget: kept shadows on {keep} spot(s); shadows off on {offSpots} lesser spot(s) and {offPoints} point light(s).");
            }
        }

        static float Score(Light l, Vector3 eye, bool haveEye)
        {
            // Helmet / handheld (PlayerLighting) should never lose to a distant fixture.
            var n = l.name;
            float bonus = 0f;
            if (n.IndexOf("HelmetLamp", System.StringComparison.Ordinal) >= 0) bonus = 1e6f;
            else if (n.IndexOf("Handheld", System.StringComparison.Ordinal) >= 0) bonus = 5e5f;
            float intensity = Mathf.Max(0f, l.intensity);
            if (!haveEye) return bonus + intensity;
            float dist = (l.transform.position - eye).magnitude;
            // Lights whose range no longer reaches the camera drop quickly, so a nearby rover headlight beats a far roof lamp.
            float reach = Mathf.Max(0.25f, l.range);
            float prox = dist <= reach ? 1f : reach / dist;
            return bonus + intensity * prox / (1f + dist * 0.05f);
        }
    }
}