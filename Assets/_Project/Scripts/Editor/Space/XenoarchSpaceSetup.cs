using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DMI.Xenoarch.SpaceFlight;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Space flight F0/F1 tools. Tools/Xenoarch/Space:
    ///  Setup             – creates Resources/Space/SpaceFlightSettings.asset (idempotent) and fills only EMPTY content
    ///                      slots: station prefabs (Prefabs/Space Stations, top level), asteroid pieces (Creepy Cat
    ///                      _Space_Stuff), the landable asteroid rock and the 3P ship reference. Never edits a prefab or scene.
    ///  Check             – math self-test + settings / station dock-point report → Logs/xenoarch_space_check.txt.
    ///  Toggle Space View – Play only: shows / hides the runtime Space_System view aboard the ship.
    /// Tooling triggers (polled when not playing / compiling): Temp/space_setup.trigger, Temp/space_check.trigger.
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchSpaceSetup
    {
        const string SettingsFolder = "Assets/_Project/Resources/Space";
        internal const string SettingsPath = SettingsFolder + "/SpaceFlightSettings.asset";
        const string StationsFolder = "Assets/_Project/Prefabs/Space Stations";
        const string AsteroidFolder = "Assets/_Creepy_Cat/_3D Scifi Kit Vol 3/Prefabs/Props/_Update 1.10-Spaceship Infinity_R3/_Space_Stuff";
        const string LandableRock = "Assets/_Project/Resources/World/Rocks/Rock_boulder_01.prefab";
        const string ShipPrefab = "Assets/_Project/Prefabs/Vehicles and Ships/Mark_1_StandMode.prefab";
        const string SetupTrigger = "Temp/space_setup.trigger";
        const string CheckTrigger = "Temp/space_check.trigger";
        const string SetupLog = "Logs/xenoarch_space_setup.txt";
        const string CheckLog = "Logs/xenoarch_space_check.txt";
        static double _next;

        static XenoarchSpaceSetup() { EditorApplication.update += Poll; }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < _next) return;
            _next = EditorApplication.timeSinceStartup + 1.0;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (File.Exists(SetupTrigger)) { File.Delete(SetupTrigger); Setup(); }
            if (File.Exists(CheckTrigger)) { File.Delete(CheckTrigger); Check(); }
            if (File.Exists(XenoarchStationDockPrep.Trigger)) { File.Delete(XenoarchStationDockPrep.Trigger); XenoarchStationDockPrep.Run(); }
        }

        [MenuItem("Tools/Xenoarch/Space/Setup (settings asset + content lists)")]
        public static void Setup()
        {
            var log = new StringBuilder($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} Space setup\n");
            try
            {
                if (!AssetDatabase.IsValidFolder("Assets/_Project/Resources")) AssetDatabase.CreateFolder("Assets/_Project", "Resources");
                if (!AssetDatabase.IsValidFolder(SettingsFolder)) AssetDatabase.CreateFolder("Assets/_Project/Resources", "Space");
                var s = AssetDatabase.LoadAssetAtPath<SpaceFlightSettings>(SettingsPath);
                if (s == null)
                {
                    s = ScriptableObject.CreateInstance<SpaceFlightSettings>();
                    AssetDatabase.CreateAsset(s, SettingsPath);
                    log.AppendLine($"  created {SettingsPath}");
                }
                else log.AppendLine($"  kept {SettingsPath}");

                if (s.stations.stationPrefabs.Count == 0)
                {
                    s.stations.stationPrefabs = PrefabsIn(StationsFolder, topLevelOnly: true);
                    log.AppendLine($"  station prefabs: {s.stations.stationPrefabs.Count} ({string.Join(", ", s.stations.stationPrefabs.Select(p => p.name))})");
                }
                if (s.asteroids.asteroidPrefabs.Count == 0)
                {
                    s.asteroids.asteroidPrefabs = PrefabsIn(AsteroidFolder, true).Where(p => !p.name.Contains("Field")).ToList();
                    log.AppendLine($"  asteroid prefabs: {s.asteroids.asteroidPrefabs.Count} ({string.Join(", ", s.asteroids.asteroidPrefabs.Select(p => p.name))})");
                }
                if (s.asteroids.landableAsteroidPrefab == null)
                {
                    s.asteroids.landableAsteroidPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(LandableRock);
                    log.AppendLine($"  landable asteroid: {(s.asteroids.landableAsteroidPrefab != null ? LandableRock : "MISSING " + LandableRock)}");
                }
                if (s.cameras.thirdPersonShipPrefab == null)
                {
                    s.cameras.thirdPersonShipPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ShipPrefab);   // reference only
                    log.AppendLine($"  3P ship (reference): {(s.cameras.thirdPersonShipPrefab != null ? ShipPrefab : "MISSING " + ShipPrefab)}");
                }
                if (s.thrusters.material == null)
                {
                    s.thrusters.material = AfterburnerMaterial(log);
                    log.AppendLine($"  thruster material: {(s.thrusters.material != null ? AssetDatabase.GetAssetPath(s.thrusters.material) : "FAILED")}");
                }
                EditorUtility.SetDirty(s);
                AssetDatabase.SaveAssetIfDirty(s);
                log.AppendLine("  OK");
            }
            catch (Exception e) { log.AppendLine("  ERROR " + e); }
            Write(SetupLog, log.ToString());
            Debug.Log("[Space] " + log);
        }

        internal const string FxFolder = "Assets/_Project/Art/VFX/Space";
        const string AfterburnerTex = FxFolder + "/T_SpaceAfterburner_Soft.png";
        const string AfterburnerMat = FxFolder + "/M_SpaceAfterburner_Additive.mat";

        /// <summary>Soft round sprite + URP Particles/Unlit additive material for the 3P ship's afterburners (our folder, not the vendor's).</summary>
        static Material AfterburnerMaterial(StringBuilder log)
        {
            foreach (var part in new[] { "Art", "Art/VFX", "Art/VFX/Space" })
            {
                var full = "Assets/_Project/" + part;
                if (!AssetDatabase.IsValidFolder(full)) AssetDatabase.CreateFolder(Path.GetDirectoryName(full).Replace('\\', '/'), Path.GetFileName(full));
            }
            if (!File.Exists(AfterburnerTex))
            {
                var t = SpaceThrusterFx.SoftTexture(128);
                File.WriteAllBytes(AfterburnerTex, t.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(t);
                AssetDatabase.ImportAsset(AfterburnerTex, ImportAssetOptions.ForceSynchronousImport);
                if (AssetImporter.GetAtPath(AfterburnerTex) is TextureImporter ti)
                {
                    ti.textureType = TextureImporterType.Default; ti.alphaSource = TextureImporterAlphaSource.FromInput;
                    ti.alphaIsTransparency = true; ti.wrapMode = TextureWrapMode.Clamp; ti.mipmapEnabled = true; ti.sRGBTexture = true;
                    ti.SaveAndReimport();
                }
                log.AppendLine($"  created {AfterburnerTex}");
            }
            var mat = AssetDatabase.LoadAssetAtPath<Material>(AfterburnerMat);
            if (mat == null)
            {
                var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
                if (sh == null) { log.AppendLine("  ERROR URP Particles/Unlit shader not found"); return null; }
                mat = new Material(sh);
                SpaceThrusterFx.SetupAdditive(mat, AssetDatabase.LoadAssetAtPath<Texture2D>(AfterburnerTex));
                AssetDatabase.CreateAsset(mat, AfterburnerMat);
                log.AppendLine($"  created {AfterburnerMat}");
            }
            return mat;
        }

        static List<GameObject> PrefabsIn(string folder, bool topLevelOnly)
        {
            var list = new List<GameObject>();
            if (!AssetDatabase.IsValidFolder(folder)) return list;
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { folder }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (topLevelOnly && Path.GetDirectoryName(path).Replace('\\', '/') != folder) continue;
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go != null) list.Add(go);
            }
            list.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            return list;
        }

        [MenuItem("Tools/Xenoarch/Space/Check (self-test + report)")]
        public static void Check()
        {
            var log = new StringBuilder($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} Space check\n");
            int fails = 0;
            void T(bool ok, string what) { log.AppendLine($"  {(ok ? "PASS" : "FAIL")} {what}"); if (!ok) fails++; }
            try
            {
                var s = AssetDatabase.LoadAssetAtPath<SpaceFlightSettings>(SettingsPath);
                T(s != null, $"settings asset at {SettingsPath}");
                if (s == null) s = ScriptableObject.CreateInstance<SpaceFlightSettings>();

                // Sublight: 10x at tier 0, 4x at the last tier, monotonic.
                var d = ScriptableObject.CreateInstance<SpaceFlightSettings>();
                T(Mathf.Approximately(SpaceFlightMath.SublightMultiplier(d, 0), 10f), "sublight multiplier tier 0 = 10x (defaults)");
                T(Mathf.Approximately(SpaceFlightMath.SublightMultiplier(d, d.sublight.upgradeTiers), 4f), "sublight multiplier last tier = 4x (defaults)");
                T(Mathf.Approximately(SpaceFlightMath.SublightMultiplier(d, 99), 4f), "sublight multiplier never below best");
                bool mono = true; for (int i = 1; i <= d.sublight.upgradeTiers; i++) mono &= SpaceFlightMath.SublightMultiplier(d, i) < SpaceFlightMath.SublightMultiplier(d, i - 1);
                T(mono, "sublight multiplier falls with each tier");
                T(Mathf.Approximately(SpaceFlightMath.SublightSeconds(d, 0, 12f), 120f), "sublight time = 12 s FTL x 10 = 120 s");
                log.AppendLine($"  project asset tiers: {string.Join(", ", Enumerable.Range(0, s.sublight.upgradeTiers + 1).Select(i => SpaceFlightMath.SublightMultiplier(s, i).ToString("0.##") + "x"))}");

                // Impostors: near = unchanged; far = same direction and angular size, inside the far clip, depth order kept.
                SpaceFlightMath.ImpostorPlacement(new SpaceVector3d(100, 0, 0), 50000, out var nearOff, out var nearK);
                T(nearK == 1f && nearOff == new Vector3(100, 0, 0), "impostor: near object unchanged");
                var farPos = new SpaceVector3d(3.0e9, 1.0e9, -2.0e9);
                SpaceFlightMath.ImpostorPlacement(farPos, 50000, out var farOff, out var farK);
                double angTrue = 1.0e6 / farPos.Magnitude, angImp = 1.0e6 * farK / farOff.magnitude;
                T(Vector3.Angle(farOff, farPos.ToVector3()) < 0.01f, "impostor: direction kept");
                T(Math.Abs(angTrue - angImp) / angTrue < 1e-3, "impostor: apparent size kept");
                T(farOff.magnitude < SpaceFlightMath.SpaceCameraFar(50000), "impostor: inside the space camera far clip");
                SpaceFlightMath.ImpostorPlacement(new SpaceVector3d(3.0e9, 0, 0), 50000, out var nearer, out _);
                SpaceFlightMath.ImpostorPlacement(new SpaceVector3d(4.0e9, 0, 0), 50000, out var farther, out _);
                T(farther.magnitude > nearer.magnitude, "impostor: farther object renders farther (depth order)");
                SpaceFlightMath.ImpostorPlacement(new SpaceVector3d(1.0e12, 0, 0), 50000, out var extreme, out _);
                T(extreme.magnitude < SpaceFlightMath.SpaceCameraFar(50000), "impostor: 1e12 m still inside the far clip");

                // Floating origin rule + double precision.
                T(!SpaceFlightMath.NeedsOriginShift(new SpaceVector3d(1999, 0, 0), SpaceVector3d.Zero, 2000), "origin: no shift inside the radius");
                T(SpaceFlightMath.NeedsOriginShift(new SpaceVector3d(2001, 0, 0), SpaceVector3d.Zero, 2000), "origin: shift past the radius");
                var big = new SpaceVector3d(7.5e11 + 0.25, 0, 0); var origin = new SpaceVector3d(7.5e11, 0, 0);
                T(Math.Abs((big - origin).ToVector3().x - 0.25f) < 1e-4f, "origin: 0.25 m resolved at 7.5e11 m (double)");

                // Docking names.
                T(SpaceFlightMath.IsLandingPad("LandingX", s) && SpaceFlightMath.IsLandingPad("LandingX (1)", s), "names: LandingX = pad");
                T(SpaceFlightMath.IsDockPort("Port", s) && !SpaceFlightMath.IsDockPort("Teleporter", s), "names: Port = dock (prefix only)");

                // Content report.
                var fxm = s.thrusters.material;
                T(fxm != null && fxm.shader != null && fxm.shader.name == "Universal Render Pipeline/Particles/Unlit" && Mathf.Approximately(fxm.GetFloat("_Blend"), 2f) && Mathf.Approximately(fxm.GetFloat("_Surface"), 1f),
                  $"thruster flame material is URP Particles/Unlit additive ({(fxm != null ? fxm.name + " / " + fxm.shader.name : "none")})");
                T(s.thrusters.maxScreenSize <= 0.25f && s.thrusters.sizeScale <= 1.5f, $"thruster size capped (scale {s.thrusters.sizeScale:0.##}, max screen {s.thrusters.maxScreenSize:0.##})");
                log.AppendLine($"  stations ({s.stations.stationPrefabs.Count}):");
                foreach (var p in s.stations.stationPrefabs)
                {
                    if (p == null) { log.AppendLine("    (missing)"); continue; }
                    var names = p.GetComponentsInChildren<Transform>(true).Select(t => t.name).ToList();
                    log.AppendLine($"    {p.name}: pads {names.Count(n => SpaceFlightMath.IsLandingPad(n, s))}, ports {names.Count(n => SpaceFlightMath.IsDockPort(n, s))}, " +
                                   $"spawns {names.Count(n => SpaceFlightMath.IsPlayerSpawn(n, s))}, airlocks {names.Count(n => SpaceFlightMath.IsAirlock(n, s))}, " +
                                   $"cameras {p.GetComponentsInChildren<Camera>(true).Length}, rigidbodies {p.GetComponentsInChildren<Rigidbody>(true).Length}");
                    bool full = names.Any(n => SpaceFlightMath.IsLandingPad(n, s)) && names.Any(n => SpaceFlightMath.IsDockPort(n, s)) &&
                                names.Any(n => SpaceFlightMath.IsPlayerSpawn(n, s)) && names.Any(n => SpaceFlightMath.IsAirlock(n, s));
                    T(full, $"station {p.name}: pad + port + PlayerSpawn + airlock (else the runtime visit fallback fills in)");
                    foreach (var t in p.GetComponentsInChildren<Transform>(true))
                        if (SpaceFlightMath.IsAirlock(t.name, s) || SpaceFlightMath.IsDockPort(t.name, s) || SpaceFlightMath.IsPlayerSpawn(t.name, s))
                            log.AppendLine($"      {t.name} at local {p.transform.InverseTransformPoint(t.position)}");
                }
                log.AppendLine($"  asteroid pieces: {s.asteroids.asteroidPrefabs.Count(p => p != null)}, landable rock: {(s.asteroids.landableAsteroidPrefab != null ? s.asteroids.landableAsteroidPrefab.name : "none")}, 3P ship: {(s.cameras.thirdPersonShipPrefab != null ? s.cameras.thirdPersonShipPrefab.name : "none")}");
                T(string.IsNullOrEmpty(LayerMask.LayerToName(s.general.spaceLayer)), $"space layer {s.general.spaceLayer} is unnamed (unused)");

                // F2: 3P ship size (read-only prefab load, never saved) and zoom steps.
                if (s.cameras.thirdPersonShipPrefab != null)
                {
                    var path = AssetDatabase.GetAssetPath(s.cameras.thirdPersonShipPrefab);
                    var root = PrefabUtility.LoadPrefabContents(path);
                    try
                    {
                        var rs = root.GetComponentsInChildren<Renderer>(true);
                        if (rs.Length > 0)
                        {
                            var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
                            log.AppendLine($"  3P ship {root.name}: size {b.size.x:0.#} x {b.size.y:0.#} x {b.size.z:0.#} m (x/y/z), radius {b.extents.magnitude:0.#} m, " +
                                           $"{rs.Length} renderers, {root.GetComponentsInChildren<MonoBehaviour>(true).Length} scripts (all stripped from the flight copy)");
                            var burners = root.GetComponentsInChildren<Transform>(true).Where(t => t.name.Contains(s.thrusters.nameContains)).ToArray();
                            T(burners.Length > 0, $"3P thrusters found: {burners.Length} ({string.Join(", ", burners.Select(t => t.name))}), {burners.Sum(t => t.GetComponentsInChildren<ParticleSystem>(true).Length)} particle systems");
                            log.AppendLine($"  3P zoom steps (m): {string.Join(", ", s.cameras.thirdPersonZoomSteps.Select(z => z.ToString("0")))}; the camera never goes closer than 1.3 x radius = {b.extents.magnitude * 1.3f:0} m");
                        }
                    }
                    finally { PrefabUtility.UnloadPrefabContents(root); }
                }
                var dflt = ScriptableObject.CreateInstance<SpaceFlightSettings>();
                T(dflt.cameras.thirdPersonZoomSteps.Length >= 3 && dflt.cameras.thirdPersonZoomSteps.Length <= 4, "3P zoom has 3-4 steps (defaults)");
                T(!dflt.cameras.firstPersonMouseSteer, "1P: mouse never steers (defaults)");
                T(dflt.keys.thrustForward == UnityEngine.InputSystem.Key.W && dflt.keys.thrustReverse == UnityEngine.InputSystem.Key.S && dflt.keys.turnLeft == UnityEngine.InputSystem.Key.A &&
                  dflt.keys.turnRight == UnityEngine.InputSystem.Key.D && dflt.keys.rollLeft == UnityEngine.InputSystem.Key.Q && dflt.keys.rollRight == UnityEngine.InputSystem.Key.E && dflt.keys.strafeLeft == UnityEngine.InputSystem.Key.Z && dflt.keys.strafeRight == UnityEngine.InputSystem.Key.X && dflt.keys.toggleView == UnityEngine.InputSystem.Key.V,
                  "keys: W/S thrust, A/D turn, Q/E roll, Z/X strafe, V view (defaults)");
                T(dflt.ion.fuelPerMinute > 0f && Mathf.Approximately(dflt.ftl.fullTankRangeAU, 25f), "ion burns fuel; a full FTL tank covers 25 AU (defaults)");
                {
                    var K = dflt.keys; var KK = UnityEngine.InputSystem.Key.LeftShift;
                    T(K.sublight == KK && K.boost == KK, "keys: Left Shift tap = sublight toggle, hold = boost (defaults)");
                    T(K.moveUp == UnityEngine.InputSystem.Key.Space && K.moveDown == UnityEngine.InputSystem.Key.LeftCtrl, "keys: Space up, Left Ctrl down (defaults)");
                    T(K.sublightTapSeconds > 0.1f && K.sublightTapSeconds <= 0.3f, $"sublight tap window ~0.2 s (defaults: {K.sublightTapSeconds:0.##} s)");
                    var fly = new[] { K.thrustForward, K.thrustReverse, K.turnLeft, K.turnRight, K.rollLeft, K.rollRight, K.strafeLeft, K.strafeRight, K.moveUp, K.moveDown, K.boost, K.toggleView, K.takeControls, K.cockpitFreeLook };
                    T(fly.Where(x => x != UnityEngine.InputSystem.Key.None).GroupBy(x => x).All(g => g.Count() == 1 || g.Key == K.sublight), "flight keys don't collide (Shift shared by design)");
                    var PK = s.keys;
                    log.AppendLine($"  project asset keys: sublight {PK.sublight} (tap < {PK.sublightTapSeconds:0.##} s), boost {PK.boost} (hold), up {PK.moveUp}, down {PK.moveDown}, free look {PK.cockpitFreeLook}");
                    T(dflt.ion.boostMultiplier > 1f, $"boost raises top speed (x{dflt.ion.boostMultiplier:0.##} default; project x{s.ion.boostMultiplier:0.##})");
                    var A = s.thrusterAudio;
                    T(A.engineLoop != null && A.thrustLoop != null && A.boostLoop != null, $"thruster audio loops assigned (engine {(A.engineLoop ? A.engineLoop.name : "-")}, thrust {(A.thrustLoop ? A.thrustLoop.name : "-")}, boost {(A.boostLoop ? A.boostLoop.name : "-")}, start {(A.boostStart ? A.boostStart.name : "-")})");
                    log.AppendLine($"  thruster FX: objects named *{s.thrusters.nameContains}* drive from throttle (enabled {s.thrusters.enabled})");
                    // ---- F3
                    T(K.landOrDock == UnityEngine.InputSystem.Key.G && K.landOrDock != UnityEngine.InputSystem.Key.F, "F3 keys: Land / Dock = G (F stays the helmet light) (defaults)");
                    T(PK.landOrDock != UnityEngine.InputSystem.Key.F, $"F3 project asset Land / Dock key is not F (helmet light): {PK.landOrDock}");
                    T(fly.Count(k2 => k2 == K.landOrDock) == 0, "F3 Land / Dock key doesn't collide with a flight key (defaults)");
                    float v = SpaceFlightMath.SublightCruiseSpeed(1.0e6, 6f, 10f);
                    T(Mathf.Abs(v * 60f - 1.0e6f) < 1f, $"F3 gold route: 1000 km at 6 s FTL x10 = 60 s (cruise {v:0.#} m/s)");
                    T(SpaceFlightMath.SublightCruiseSpeed(1.0e6, 6f, 4f) > v, "F3 best tier (x4) cruises faster than tier 0 (x10)");
                    double stop = SpaceFlightMath.SublightStopDistance(16000, 250, 2);
                    T(stop > 250 * 2 && stop < 16000 * 2, $"F3 log ramp-down distance sane ({stop / 1000:0.#} km from 16 km/s over 2 s)");
                    T(Mathf.Approximately(SpaceFlightMath.LogLerp(250f, 16000f, 0f), 250f) && Mathf.Abs(SpaceFlightMath.LogLerp(250f, 16000f, 1f) - 16000f) < 1f, "F3 log speed ramp endpoints");
                    SpaceFlightMath.PortDockPose(Vector3.zero, Vector3.right, Vector3.up, 10f, 5f, true, out var pp, out var pr);
                    T(Vector3.Distance(pp, new Vector3(15f, 0f, 0f)) < 0.01f && Vector3.Dot(pr * Vector3.right, (Vector3.zero - pp).normalized) > 0.99f && Vector3.Dot(pr * Vector3.up, Vector3.up) > 0.99f,
                      "F3 Port dock: ship's right side faces the port, 15 m out, upright");
                    SpaceFlightMath.PadLandPose(new Vector3(0f, 10f, 0f), Vector3.up, Vector3.forward, 8f, 1.5f, out var lp, out var lr);
                    T(Vector3.Distance(lp, new Vector3(0f, 19.5f, 0f)) < 0.01f && Vector3.Dot(lr * Vector3.up, Vector3.up) > 0.99f, "F3 pad landing: belly 1.5 m above the pad, upright, heading kept");
                    T(dflt.docking.orbitPromptRadii > 1f && dflt.docking.popupRange > 0f && dflt.sublight.accelSeconds >= 0f, "F3 docking / sublight settings present");
                    // F4: targeting + tag.
                    var tg = dflt.targeting;
                    T(dflt.keys.tagTarget == UnityEngine.InputSystem.Key.T && !fly.Contains(dflt.keys.tagTarget) && dflt.keys.tagTarget != dflt.keys.landOrDock, "F4 keys: T tags the locked target, free of flight keys and G");
                    T(tg.lockConeDeg > 0f && tg.lockBreakConeDeg > tg.lockConeDeg && tg.lockDwellSeconds >= 0f, $"F4 lock cone {tg.lockConeDeg:0.#} deg, break {tg.lockBreakConeDeg:0.#} deg, dwell {tg.lockDwellSeconds:0.##} s (defaults)");
                    float sz = SpaceTargeting.StarPointSize(100000f, 1f);
                    T(Mathf.Abs(sz - 1745.3f) < 1f, $"F4 star point size: 1 deg at 100 km = {sz:0.#} m");
                    T(SpaceTargeting.FormatDistance(500, dflt) == "500 m" && SpaceTargeting.FormatDistance(dflt.scale.metersPerAU * 2.5, dflt) == "2.50 AU", "F4 distance format: m / km / AU");
                    T(tg.showTargetHud && tg.landingMarkerRadii > 1f && tg.maxLandingMarkers > 0 && tg.maxLockedBrackets > 0, "F4 visuals: target HUD on by default, landing markers / LOCKED brackets enabled");
                    T(SpaceTargeting.FormatEta(42f) == "42 s" && SpaceTargeting.FormatEta(600f) == "10 min" && SpaceTargeting.FormatEta(-1f) == "-", "F4 popup ETA format: s / min / n.a.");
                    T(typeof(SpaceTargetHud).GetCustomAttributes(typeof(DefaultExecutionOrder), false).Length == 1, "F4 target HUD runs after targeting (execution order)");
                    // t493u: TradeHub Sol = P_Space_Base_Module_01_B with data services.
                    var hubPrefab = SpaceSystemBuilder.AuthoredStationPrefab("body.sol.tradehub", s);
                    T(hubPrefab != null && hubPrefab.name == "P_Space_Base_Module_01_B", $"TradeHub station prefab: {(hubPrefab != null ? hubPrefab.name : "NOT FOUND in stationPrefabs")}");
                    if (hubPrefab != null)
                    {
                        int pads = 0, ports = 0, spawns = 0, locks = 0;
                        foreach (var t in hubPrefab.GetComponentsInChildren<Transform>(true))
                        {
                            if (SpaceFlightMath.IsLandingPad(t.name, s)) pads++;
                            if (SpaceFlightMath.IsDockPort(t.name, s)) ports++;
                            if (SpaceFlightMath.IsPlayerSpawn(t.name, s)) spawns++;
                            if (SpaceFlightMath.IsAirlock(t.name, s)) locks++;
                        }
                        T(pads + ports > 0 && spawns > 0 && locks > 0, $"TradeHub prefab has dock points: {pads} pad(s), {ports} port(s), {spawns} PlayerSpawn, {locks} airlock(s)");
                    }
                    var hubBody = ScriptableObject.CreateInstance<DMI.Xenoarch.Galaxy.CelestialBodyDefinition>();
                    hubBody.sceneName = DMI.Xenoarch.Core.SceneNames.TradeHubSol;
                    var hubGo = new GameObject("~hubcheck"); var hubDock = hubGo.AddComponent<SpaceDockPoints>();
                    hubDock.hasAgxa = true;
                    SpaceSystemBuilder.AuthoredServices(hubBody, hubDock);
                    T(hubDock.hasVendors && hubDock.hasFuel && !hubDock.hasAgxa, $"TradeHub services from vendor data: vendors {hubDock.hasVendors}, fuel {hubDock.hasFuel}, AGXA {hubDock.hasAgxa}");
                    hubDock.stationId = "body.sol.tradehub"; hubDock.vendorScene = DMI.Xenoarch.Core.SceneNames.TradeHubSol;
                    var hubVendors = SpaceStationVisit.VendorsFor(hubDock);
                    T(hubVendors.Count == 3 && dflt.docking.visitVendors, $"TradeHub visit vendors from data: {hubVendors.Count} ({string.Join(", ", hubVendors.ConvertAll(v => v.displayName))})");
                    if (hubPrefab != null && hubVendors.Count > 0)
                    {
                        // Placement against the real Module_01_B geometry in a throwaway preview scene (open scenes untouched).
                        var pv = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
                        try
                        {
                            var inst = (GameObject)UnityEditor.PrefabUtility.InstantiatePrefab(hubPrefab, pv);
                            Transform sp = null;
                            foreach (var t in inst.GetComponentsInChildren<Transform>(true)) if (SpaceFlightMath.IsPlayerSpawn(t.name, s)) { sp = t; break; }
                            Physics.SyncTransforms();
                            var lay = SpaceStationVisit.LayoutFor(hubDock.stationId, hubPrefab.name, s);
                            var spots = SpaceStationVisit.VendorSpots(sp, hubVendors.Count, lay, s, pv.GetPhysicsScene(), pv, out int onFloor);
                            float maxD = 0f; foreach (var p in spots) maxD = Mathf.Max(maxD, Vector3.Distance(p.position, sp.position));
                            T(sp != null && spots.Count == hubVendors.Count && maxD < s.docking.visitKeepRadius, $"TradeHub vendor spots: {spots.Count} within {maxD:0.0} m of PlayerSpawn (keep radius {s.docking.visitKeepRadius:0} m)");
                            log.AppendLine($"  TradeHub vendor spots on a floor: {onFloor}/{spots.Count}{(lay != null ? " (settings layout)" : " (arc)")}");
                            foreach (var p in spots) log.AppendLine($"    spot {sp.InverseTransformPoint(p.position)} (PlayerSpawn local), dy {p.position.y - sp.position.y:0.00} m");
                        }
                        finally { UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(pv); }
                    }
                    UnityEngine.Object.DestroyImmediate(hubGo); UnityEngine.Object.DestroyImmediate(hubBody);
                    log.AppendLine($"  F4 target HUD: {(s.targeting.showTargetHud ? "on" : "off")}, landing markers within {s.targeting.landingMarkerRadii:0.#} radii (max {s.targeting.maxLandingMarkers}), LOCKED brackets max {s.targeting.maxLockedBrackets}");
                    log.AppendLine($"  F4 star points: {(s.targeting.showStarPoints ? "on" : "off")}, size {s.targeting.starPointSizeDeg:0.##} deg, brightness {s.targeting.starPointBrightness:0.#}");
                }
                UnityEngine.Object.DestroyImmediate(dflt);
                UnityEngine.Object.DestroyImmediate(d);
            }
            catch (Exception e) { log.AppendLine("  ERROR " + e); fails++; }
            log.AppendLine(fails == 0 ? "  RESULT all passed" : $"  RESULT {fails} failed");
            Write(CheckLog, log.ToString());
            Debug.Log("[Space] " + log);
        }

        [MenuItem("Tools/Xenoarch/Space/Toggle Space View (Play)")]
        static void ToggleSpaceView()
        {
            var d = SpaceFlightDirector.Instance;
            if (d == null) { Debug.LogWarning("[Space] Enter Play aboard the ship first."); return; }
            d.PreviewSpaceView = !d.PreviewSpaceView;
            Debug.Log($"[Space] Space view preview {(d.PreviewSpaceView ? "ON" : "OFF")}");
        }

        [MenuItem("Tools/Xenoarch/Space/Toggle Space View (Play)", true)]
        static bool ToggleSpaceViewValid() => EditorApplication.isPlaying;

        static void Write(string path, string text)
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, text); } catch { }
        }
    }
}
