using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DMI.Xenoarch.SpaceFlight;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// One-shot (Anthony, 4 Dec 2026, t1014u): builds Isabella_FuelShip.prefab from a COPY of the Isabella
    /// (exterior hull only, one BoxCollider, no scripts / lights / interior) and points
    /// SpaceFlightSettings.emergencyFuel.freighterPrefab at it; also sets cratePrefab to P_Crate_Simple_01 if empty.
    /// The original Isabella prefab, meshes and materials are only read. Trigger: Temp/fuelship_build.trigger
    /// (edit mode only). Report: Logs/xenoarch_fuelship.txt.
    /// </summary>
    [InitializeOnLoad]
    static class FuelShipPrefabBuilder
    {
        const string Trigger = "Temp/fuelship_build.trigger";
        const string Log = "Logs/xenoarch_fuelship.txt";
        const string Src = "Assets/_Project/Prefabs/Vehicles and Ships/P_Spaceship_Isabella_Mark_1.prefab";
        const string Dst = "Assets/_Project/Prefabs/Vehicles and Ships/Isabella_FuelShip.prefab";
        const string Crate = "Assets/_Creepy_Cat/_3D Scifi Kit Vol 3/Prefabs/Props/_Update 1.00-First build/_Props/P_Crate_Simple_01.prefab";
        static double _next;

        static FuelShipPrefabBuilder() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (!File.Exists(Trigger)) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            File.Delete(Trigger);
            var sb = new StringBuilder();
            try { Build(sb); } catch (System.Exception e) { sb.AppendLine("ERROR " + e); }
            File.WriteAllText(Log, sb.ToString());
        }

        static void Build(StringBuilder sb)
        {
            sb.AppendLine($"{System.DateTime.Now:o} playing={EditorApplication.isPlaying}");
            if (AssetDatabase.LoadAssetAtPath<GameObject>(Dst) != null) sb.AppendLine("prefab exists, not rebuilt: " + Dst);
            else
            {
                var root = PrefabUtility.LoadPrefabContents(Src);
                try
                {
                    foreach (var t in root.GetComponentsInChildren<Transform>(true).ToArray())
                        if (t != null && t.gameObject != root && PrefabUtility.IsOutermostPrefabInstanceRoot(t.gameObject))
                            PrefabUtility.UnpackPrefabInstance(t.gameObject, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);

                    int comps = 0;
                    foreach (var t in root.GetComponentsInChildren<Transform>(true))
                        comps += GameObjectUtility.RemoveMonoBehavioursWithMissingScript(t.gameObject);
                    System.Type[] strip = { typeof(MonoBehaviour), typeof(Light), typeof(Collider), typeof(Rigidbody), typeof(AudioSource),
                        typeof(Camera), typeof(ReflectionProbe), typeof(LightProbeGroup), typeof(Animator), typeof(Animation), typeof(ParticleSystemRenderer), typeof(ParticleSystem) };
                    for (int pass = 0; pass < 3; pass++)
                        foreach (var ty in strip)
                            foreach (var c in root.GetComponentsInChildren(ty, true))
                                if (c != null && !(c is Transform)) { sb.AppendLine($"  strip {ty.Name} on {c.gameObject.name}"); Object.DestroyImmediate(c); comps++; }

                    var rs = root.GetComponentsInChildren<Renderer>(true);
                    var hull = rs[0].bounds; foreach (var r in rs) hull.Encapsulate(r.bounds);
                    var inner = new Bounds(hull.center, hull.size * 0.7f);
                    var rx = new Regex("interior|inside|room|corridor|seat|console|bed|spawn|door|light|cockpit_in", RegexOptions.IgnoreCase);
                    foreach (var t in root.GetComponentsInChildren<Transform>(true).ToArray())
                    {
                        if (t == null || t == root.transform) continue;
                        var r = t.GetComponent<Renderer>();
                        bool named = rx.IsMatch(t.name);
                        bool buried = r != null && inner.Contains(r.bounds.min) && inner.Contains(r.bounds.max);
                        bool empty = t.GetComponentsInChildren<Renderer>(true).Length == 0;
                        if (named || buried || empty) { sb.AppendLine($"  remove object {t.name} ({(named ? "name" : buried ? "inside hull" : "no visuals")})"); Object.DestroyImmediate(t.gameObject); }
                    }
                    rs = root.GetComponentsInChildren<Renderer>(true);
                    var lb = new Bounds(root.transform.InverseTransformPoint(rs[0].bounds.center), Vector3.zero);
                    foreach (var r in rs)
                    {
                        var b = r.bounds;
                        for (int i = 0; i < 8; i++)
                            lb.Encapsulate(root.transform.InverseTransformPoint(new Vector3(i % 2 == 0 ? b.min.x : b.max.x, (i / 2) % 2 == 0 ? b.min.y : b.max.y, i / 4 == 0 ? b.min.z : b.max.z)));
                    }
                    var box = root.AddComponent<BoxCollider>();
                    box.center = lb.center; box.size = lb.size;
                    root.name = "Isabella_FuelShip";
                    PrefabUtility.SaveAsPrefabAsset(root, Dst, out bool ok);
                    sb.AppendLine($"saved {Dst} ok={ok} componentsStripped={comps} renderersKept={rs.Length} box={lb.size}");
                }
                finally { PrefabUtility.UnloadPrefabContents(root); }
            }

            var fuel = AssetDatabase.LoadAssetAtPath<GameObject>(Dst);
            var crate = AssetDatabase.LoadAssetAtPath<GameObject>(Crate);
            foreach (var guid in AssetDatabase.FindAssets("t:SpaceFlightSettings"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var so = new SerializedObject(AssetDatabase.LoadAssetAtPath<SpaceFlightSettings>(path));
                var f = so.FindProperty("emergencyFuel.freighterPrefab");
                var c = so.FindProperty("emergencyFuel.cratePrefab");
                if (f != null && f.objectReferenceValue == null) f.objectReferenceValue = fuel;
                if (c != null && c.objectReferenceValue == null) c.objectReferenceValue = crate;
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(so.targetObject);
                sb.AppendLine($"settings {path}: freighter={(f != null ? f.objectReferenceValue?.name : "?")} crate={(c != null ? c.objectReferenceValue?.name : "?")}");
            }
            AssetDatabase.SaveAssets();
        }
    }
}