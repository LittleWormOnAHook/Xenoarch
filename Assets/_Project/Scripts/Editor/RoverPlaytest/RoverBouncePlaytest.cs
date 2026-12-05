using System.IO;
using DMI.Xenoarch.Vehicles;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// Authorized short rover bounce playtest (t365u). Armed only by Temp/xenoarch_rover_playtest.trigger.
    /// Starts Play on Mars without saving the open edit scene, deploys a rover, drops it from rest,
    /// drives briefly, measures settle/sleep, then requests a stop via xenoarch_stopplay.trigger.
    /// Armed state lives in SessionState so it survives the Play-mode domain reload.
    /// XenoarchPlayFromBootstrap would otherwise overwrite playModeStartScene back to Bootstrap;
    /// this test re-applies Mars and, if needed, loads Mars in Play Mode.
    /// </summary>
    [InitializeOnLoad]
    static class RoverBouncePlaytest
    {
        public const string Trigger = "Temp/xenoarch_rover_playtest.trigger";
        public const string LogPath = "Logs/xenoarch_rover_playtest.txt";
        const string ArmedKey = "Xenoarch.RoverPlaytest.Armed";
        const string Mars = "Assets/_Project/Scenes/Mars_Excavation_01.unity";
        const string Bootstrap = "Assets/_Project/Scenes/Bootstrap.unity";
        const string PlayFromBootstrapPref = "DMI.Xenoarch.PlayFromBootstrap";
        const string Prefab = "Assets/_Project/Prefabs/Vehicles and Ships/Grasshoper .prefab";
        const float MaxPlaySeconds = 240f;
        static bool _armed;
        static double _enteredAt;
        static int _phase;
        static float _phaseT, _accum;
        static RoverVehicle _rover;
        static Rigidbody _rb;
        static float _peakVy, _settleStart = -1f, _sleepAt = -1f, _dropAt, _driveAt, _stopAt;
        static bool _ticking;
        static bool _wasSettled;
        static float _settledFor;
        static bool _requestedMarsLoad;

        static RoverBouncePlaytest()
        {
            EditorApplication.update += Poll;
            EditorApplication.playModeStateChanged += OnPlay;
            Application.logMessageReceived += OnUnityLog;
            EditorApplication.delayCall += ApplyMarsStartSceneIfArmed;
            if (SessionState.GetBool(ArmedKey, false) && EditorApplication.isPlaying)
            {
                _armed = true;
                _ticking = true;
                _enteredAt = EditorApplication.timeSinceStartup;
            }
        }

        static void ApplyMarsStartSceneIfArmed()
        {
            if (!SessionState.GetBool(ArmedKey, false)) return;
            if (EditorApplication.isPlaying) return;
            var asset = AssetDatabase.LoadAssetAtPath<SceneAsset>(Mars);
            if (asset != null) EditorSceneManager.playModeStartScene = asset;
        }

        static void RestoreProjectPlayStartScene()
        {
            if (EditorPrefs.GetBool(PlayFromBootstrapPref, true))
            {
                var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(Bootstrap);
                EditorSceneManager.playModeStartScene = scene;
            }
            else EditorSceneManager.playModeStartScene = null;
        }

        static void OnUnityLog(string condition, string stackTrace, LogType type)
        {
            if (!_armed && !SessionState.GetBool(ArmedKey, false)) return;
            if (string.IsNullOrEmpty(condition) || condition.IndexOf("[RoverDiag]") < 0) return;
            AppendLog("DIAG " + condition);
        }

        static void Poll()
        {
            if (_ticking) Tick();
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (!File.Exists(Trigger)) return;
            File.Delete(Trigger);
            var asset = AssetDatabase.LoadAssetAtPath<SceneAsset>(Mars);
            if (asset == null) { Log("FAIL: Mars_Excavation_01.unity not found"); return; }
            SessionState.SetBool(ArmedKey, true);
            EditorSceneManager.playModeStartScene = asset;
            EditorApplication.delayCall += ApplyMarsStartSceneIfArmed;
            _armed = true;
            _phase = 0; _phaseT = 0f; _rover = null; _rb = null;
            _peakVy = 0f; _settleStart = -1f; _sleepAt = -1f; _dropAt = 0f;
            _requestedMarsLoad = false;
            Log("Entering Play on Mars (playModeStartScene + in-Play load fallback). Open edit scene will not be saved.");
            EditorApplication.isPlaying = true;
        }

        static void OnPlay(PlayModeStateChange c)
        {
            if (c == PlayModeStateChange.ExitingEditMode && SessionState.GetBool(ArmedKey, false))
                ApplyMarsStartSceneIfArmed();

            if (c == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(ArmedKey, false))
            {
                _armed = true;
                _enteredAt = EditorApplication.timeSinceStartup;
                _ticking = true;
                _phase = 0; _phaseT = 0f;
                _requestedMarsLoad = false;
                var scn = SceneManager.GetActiveScene();
                Log("Entered Play. scene=" + scn.name + " path=" + scn.path);
                EnsureMarsLoaded();
            }
            if (c == PlayModeStateChange.ExitingPlayMode || c == PlayModeStateChange.EnteredEditMode)
                _ticking = false;
            if (c == PlayModeStateChange.EnteredEditMode)
            {
                if (SessionState.GetBool(ArmedKey, false) || _armed)
                    Log("Play exited; project playModeStartScene restored.");
                RestoreProjectPlayStartScene();
                SessionState.EraseBool(ArmedKey);
                _armed = false;
            }
        }

        static void EnsureMarsLoaded()
        {
            var scn = SceneManager.GetActiveScene();
            if (scn.path == Mars || scn.name == "Mars_Excavation_01") return;
            if (_requestedMarsLoad) return;
            _requestedMarsLoad = true;
            Log("Active scene was " + scn.name + "; loading Mars in Play (no save).");
            EditorSceneManager.LoadSceneInPlayMode(Mars, new LoadSceneParameters(LoadSceneMode.Single));
        }

        static void Tick()
        {
            if (!_armed || !EditorApplication.isPlaying)
            {
                _ticking = false;
                return;
            }
            if (EditorApplication.timeSinceStartup - _enteredAt > MaxPlaySeconds)
            {
                Log("TIMEOUT after " + MaxPlaySeconds + "s - stopping Play.");
                Finish(false);
                return;
            }
            float dt = Time.deltaTime;
            if (dt > 0.5f) dt = 0.05f;
            _phaseT += dt;
            _accum += dt;
            if (_rb != null)
            {
                float vy = _rb.linearVelocity.y;
                if (Mathf.Abs(vy) > Mathf.Abs(_peakVy)) _peakVy = vy;
                if (_accum >= 0.25f)
                {
                    _accum = 0f;
                    var v = _rb.linearVelocity;
                    var planar = new Vector3(v.x, 0f, v.z);
                    Log($"t={EditorApplication.timeSinceStartup - _enteredAt:0.0}s phase={_phase} vy={vy:0.00} planar={planar.magnitude:0.00} sleeping={_rb.IsSleeping()} posY={_rb.position.y:0.00}");
                }
            }
            switch (_phase)
            {
                case 0:
                    EnsureMarsLoaded();
                    var scn = SceneManager.GetActiveScene();
                    bool onMars = scn.path == Mars || scn.name == "Mars_Excavation_01";
                    if (onMars && Object.FindAnyObjectByType<Terrain>() != null && _phaseT > 2f)
                    {
                        Log($"Terrain ready after {_phaseT:0.0}s in scene {scn.name}.");
                        if (!SpawnRover()) { Finish(false); return; }
                        _phase = 1; _phaseT = 0f; _accum = 0f;
                    }
                    else if (_phaseT > 60f) { Log("FAIL: no terrain after 60s (scene=" + scn.name + ")"); Finish(false); }
                    break;
                case 1:
                    if (_phaseT < 0.3f) break;
                    if (_dropAt <= 0f)
                    {
                        var p = _rover.transform.position;
                        _rover.transform.position = p + Vector3.up * 2.5f;
                        _rb.linearVelocity = Vector3.zero;
                        _rb.angularVelocity = Vector3.zero;
                        _rb.WakeUp();
                        _dropAt = _phaseT;
                        _peakVy = 0f;
                        Log("Drop from rest (+2.5 m).");
                    }
                    else if (Settled() && _phaseT - _dropAt > 0.5f)
                    {
                        if (_settleStart < 0f) _settleStart = _phaseT - _dropAt;
                        if (_rb.IsSleeping() && _sleepAt < 0f) _sleepAt = _phaseT - _dropAt;
                        if (_rb.IsSleeping() || _phaseT - _dropAt > 2f && SettledFor(0.6f))
                        {
                            Log($"Drop settled in {(_settleStart >= 0f ? _settleStart : _phaseT - _dropAt):0.00}s, sleep={(_sleepAt >= 0f ? _sleepAt.ToString("0.00") + "s" : "no")}, peakVy={_peakVy:0.00}.");
                            _phase = 2; _phaseT = 0f; _driveAt = 0f; _peakVy = 0f; _settleStart = -1f; _sleepAt = -1f;
                        }
                    }
                    else if (_phaseT - _dropAt > 20f)
                    {
                        Log($"Drop did NOT settle in 20s, peakVy={_peakVy:0.00}, vy={_rb.linearVelocity.y:0.00}, sleeping={_rb.IsSleeping()}.");
                        _phase = 2; _phaseT = 0f; _driveAt = 0f; _peakVy = 0f; _settleStart = -1f; _sleepAt = -1f;
                    }
                    break;
                case 2:
                    if (_driveAt <= 0f)
                    {
                        Drive(1f);
                        _driveAt = 0.01f;
                        Log("Drive start (motor on, 8s).");
                    }
                    Drive(1f);
                    if (_phaseT > 8f)
                    {
                        Drive(0f);
                        Brake();
                        _stopAt = _phaseT;
                        Log("Drive stop, waiting to settle.");
                        _phase = 3; _phaseT = 0f; _peakVy = 0f; _settleStart = -1f; _sleepAt = -1f; _accum = 0f;
                    }
                    break;
                case 3:
                    Drive(0f); Brake();
                    if (Settled())
                    {
                        if (_settleStart < 0f) _settleStart = _phaseT;
                        if (_rb.IsSleeping() && _sleepAt < 0f) _sleepAt = _phaseT;
                        if (_rb.IsSleeping() || (_settleStart >= 0f && _phaseT - _settleStart > 0.6f))
                        {
                            Log($"After drive: settled in {(_settleStart >= 0f ? _settleStart : _phaseT):0.00}s, sleep={(_sleepAt >= 0f ? _sleepAt.ToString("0.00") + "s" : "no")}, peakVy={_peakVy:0.00}.");
                            Finish(true);
                        }
                    }
                    else if (_phaseT > 20f)
                    {
                        Log($"After drive did NOT settle in 20s, peakVy={_peakVy:0.00}, vy={_rb.linearVelocity.y:0.00}, sleeping={_rb.IsSleeping()}.");
                        Finish(false);
                    }
                    break;
            }
        }

        static bool Settled()
        {
            if (_rb == null) return false;
            var v = _rb.linearVelocity;
            var planar = new Vector3(v.x, 0f, v.z);
            return planar.magnitude < 0.15f && Mathf.Abs(v.y) < 0.15f && _rb.angularVelocity.magnitude < 0.2f;
        }

        static bool SettledFor(float seconds)
        {
            if (!Settled()) { _wasSettled = false; _settledFor = 0f; return false; }
            if (!_wasSettled) { _wasSettled = true; _settledFor = 0f; }
            _settledFor += Time.deltaTime;
            return _settledFor >= seconds;
        }

        static bool SpawnRover()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Prefab);
            if (prefab == null) { Log("FAIL: Grasshopper prefab not found"); return false; }
            var terr = Object.FindAnyObjectByType<Terrain>();
            Vector3 pos;
            if (terr != null && terr.terrainData != null)
            {
                pos = terr.transform.position + terr.terrainData.size * 0.5f;
                pos.y = terr.SampleHeight(pos) + terr.transform.position.y + 1.5f;
            }
            else pos = Vector3.up * 20f;
            var spawned = typeof(RoverVehicle).GetField("SpawningDeployed", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            if (spawned != null) spawned.SetValue(null, true);
            GameObject go;
            try { go = Object.Instantiate(prefab, pos, Quaternion.identity); }
            finally { if (spawned != null) spawned.SetValue(null, false); }
            go.name = "Grasshopper (playtest)";
            _rover = go.GetComponent<RoverVehicle>();
            if (_rover == null) { Log("FAIL: no RoverVehicle on prefab"); return false; }
            try { _rover.SnapToGround(); } catch (System.Exception e) { Log("SnapToGround: " + e.Message); }
            _rb = go.GetComponent<Rigidbody>();
            if (_rb == null) { Log("FAIL: no Rigidbody"); return false; }
            _rb.isKinematic = false;
            _rb.WakeUp();
            Log($"Spawned at {go.transform.position:F1} scene={go.scene.name} kinematic={_rb.isKinematic} mass={_rb.mass:0}");
            LogWheelSnapshot();
            return true;
        }

        static void LogWheelSnapshot()
        {
            if (_rover == null || _rover.wheels == null) return;
            int n = 0;
            foreach (var w in _rover.wheels)
            {
                if (w == null || w.collider == null) continue;
                var wc = w.collider;
                var s = wc.transform.lossyScale;
                var js = wc.suspensionSpring;
                Log($"Wheel[{n}] scale=({s.x:0.000},{s.y:0.000},{s.z:0.000}) spring={js.spring:0} damper={js.damper:0} radius={wc.radius:0.000} mass={wc.mass:0}");
                n++;
            }
            if (n == 0) Log("WARN: no wheel colliders on rover at spawn.");
        }

        static void Drive(float throttle)
        {
            if (_rover == null || _rover.wheels == null) return;
            foreach (var w in _rover.wheels)
            {
                if (w == null || w.collider == null) continue;
                w.collider.motorTorque = throttle * 800f;
                if (throttle < 0.05f) w.collider.brakeTorque = 0f;
            }
        }

        static void Brake()
        {
            if (_rover == null || _rover.wheels == null) return;
            foreach (var w in _rover.wheels)
            {
                if (w == null || w.collider == null) continue;
                w.collider.motorTorque = 0f;
                w.collider.brakeTorque = 2500f;
            }
        }

        static void Finish(bool ok)
        {
            LogWheelSnapshot();
            Log(ok ? "RESULT: playtest finished." : "RESULT: playtest finished with failures.");
            _ticking = false;
            try { File.WriteAllText("Temp/xenoarch_stopplay.trigger", "rover playtest done"); }
            catch { EditorApplication.isPlaying = false; }
        }

        static void Log(string line) => AppendLog(line);

        static void AppendLog(string line)
        {
            var s = System.DateTime.Now.ToString("HH:mm:ss.fff") + " " + line;
            if (!line.StartsWith("DIAG "))
                Debug.Log("[RoverTest] " + line);
            try { Directory.CreateDirectory("Logs"); File.AppendAllText(LogPath, s + "\n"); } catch { }
        }
    }
}