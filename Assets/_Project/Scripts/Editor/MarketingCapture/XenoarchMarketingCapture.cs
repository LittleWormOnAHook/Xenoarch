// TEMPORARY MARKETING CAPTURE UTILITY (Phase 1 marketing screenshots, t864u). Editor-only, isolated from gameplay code.
// Safe to delete this folder (Assets/_Project/Scripts/Editor/MarketingCapture) after the capture pass.
// Does nothing unless Temp/xenoarch_mcap_play.trigger or Temp/xenoarch_mcap/cmd.txt exist. Never saves scenes, prefabs,
// materials or settings assets; every runtime override (camera pose, hidden objects, quality tweaks, PlayerPrefs) is
// restored on "stop" / Play exit. Dev sessions use XenoarchRuntime.DevStart* which suppress saves.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using DMI.Xenoarch.Core;
using DMI.Xenoarch.Galaxy;
using DMI.Xenoarch.Player;
using DMI.Xenoarch.Scenes;
using DMI.Xenoarch.SpaceFlight;
using DMI.Xenoarch.Vehicles;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.EditorTools.MarketingCapture
{
    [InitializeOnLoad]
    static class XenoarchMarketingCapture
    {
        const string PlayTrigger = "Temp/xenoarch_mcap_play.trigger";
        const string Dir = "Temp/xenoarch_mcap";
        const string CmdFile = Dir + "/cmd.txt";
        const string StatusFile = Dir + "/status.txt";
        const string LogFile = "Logs/xenoarch_mcap.log";
        const string OutRoot = "A:/DMI_Marketing/Xenoarch/";
        static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        static IEnumerator _run; static double _waitUntil; static string _batch = "";
        static bool _active, _prevRunInBg, _origThird3p; static int _origThirdPref = -1;
        // camera override
        static bool _ovr; static Vector3 _camPos; static Quaternion _camRot = Quaternion.identity; static float _fov = -1f, _far = -1f, _near = -1f, _ifar = -1f; static bool _radialUp;
        static string _camMode = "world"; static Vector3 _shipOffset; static string _lookTarget; static Vector3 _adj;
        static bool _holdShip; static SpaceVector3d _shipPos; static Quaternion _shipRot; static bool _showShip;
        static readonly List<GameObject> _hidden = new List<GameObject>();
        static readonly List<Behaviour> _disabled = new List<Behaviour>();
        static float _origLod = -1f, _origShadow = -1f; static int _origMaxLod = -1;
        static int _renderedFrames; static Camera _capCam;

        static XenoarchMarketingCapture()
        {
            EditorApplication.update += Poll;
            RenderPipelineManager.beginContextRendering += BeginContext;
            RenderPipelineManager.endCameraRendering += (ctx, cam) => { if (cam == _capCam) _renderedFrames++; };
            EditorApplication.playModeStateChanged += s => { if (s == PlayModeStateChange.ExitingPlayMode) RestoreAll(); };
        }

        static void Log(string s)
        {
            try { Directory.CreateDirectory("Logs"); File.AppendAllText(LogFile, DateTime.Now.ToString("HH:mm:ss ") + s + "\n"); } catch { }
        }
        static void Status(string s) { try { Directory.CreateDirectory(Dir); File.WriteAllText(StatusFile, DateTime.Now.ToString("o") + " " + s + "\n"); } catch { } }

        static void Poll()
        {
            if (!EditorApplication.isPlaying)
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
                if (File.Exists(PlayTrigger))
                {
                    File.Delete(PlayTrigger);
                    Log("entering Play (no scene save)");
                    Status("entering play");
                    EditorApplication.isPlaying = true;
                }
                return;
            }
            if (_active) EditorApplication.QueuePlayerLoopUpdate();
            if (_run == null)
            {
                if (!File.Exists(CmdFile)) return;
                try { _batch = File.ReadAllText(CmdFile); File.Delete(CmdFile); } catch { return; }
                if (!_active) { _active = true; _prevRunInBg = Application.runInBackground; Application.runInBackground = true; }
                _run = RunBatch(_batch); _waitUntil = 0;
                Status("running");
            }
            if (EditorApplication.timeSinceStartup < _waitUntil) return;
            try
            {
                bool more = _run.MoveNext();
                if (!more) { _run = null; Status("done"); Log("batch done"); return; }
                var y = _run.Current;
                if (y is float f) _waitUntil = EditorApplication.timeSinceStartup + f;
                else if (y is double d) _waitUntil = EditorApplication.timeSinceStartup + d;
            }
            catch (Exception e) { Log("ERROR " + e); _run = null; Status("error " + e.Message.Replace('\n', ' ')); }
        }

        // ------------------------------------------------------------------ batch
        static IEnumerator RunBatch(string text)
        {
            var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("//")).ToList();
            foreach (var line in lines)
            {
                Log("> " + line);
                Status("running: " + line);
                var it = Exec(line);
                while (true)
                {
                    bool more;
                    try { more = it.MoveNext(); }
                    catch (Exception e) { Log("ERROR in '" + line + "': " + e.GetType().Name + " " + e.Message + "\n" + e.StackTrace); more = false; }
                    if (!more) break;
                    yield return it.Current;
                }
            }
        }

        static float F(string s) => float.Parse(s, CI);

        static IEnumerator Exec(string line)
        {
            var t = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            string c = t[0].ToLowerInvariant();
            string rest = line.Length > t[0].Length ? line.Substring(t[0].Length).Trim() : "";
            switch (c)
            {
                case "wait": yield return F(t[1]); break;
                case "log": Log(rest); break;
                case "menu": { var e = WaitMenu(); while (e.MoveNext()) yield return e.Current; } break;
                case "aboard": { var e = Aboard(t[1]); while (e.MoveNext()) yield return e.Current; } break;
                case "planet": { var e = Planet(t.Length > 1 ? t[1] : ""); while (e.MoveNext()) yield return e.Current; } break;
                case "helm3p": { var e = Helm3P(); while (e.MoveNext()) yield return e.Current; } break;
                case "ship": PlaceShip(t); break;
                case "shiprot": _shipRot = Quaternion.Euler(F(t[2]), F(t[1]), F(t[3])); ApplyShip(); break;
                case "shipface": FaceShip(t); break;
                case "holdship": _holdShip = t[1] == "1"; break;
                case "showship": _showShip = t[1] == "1"; break;
                case "cam": _ovr = true; _camMode = "ship"; _shipOffset = new Vector3(F(t[1]), F(t[2]), F(t[3])); break;
                case "camw": _ovr = true; _camMode = "world"; _camPos = new Vector3(F(t[1]), F(t[2]), F(t[3])); break;
                case "camrel": { _ovr = true; _camMode = "world"; var p = ResolvePoint(t[1]); _camPos = p + new Vector3(F(t[2]), F(t[3]), F(t[4])); } break;
                case "orbit": { _ovr = true; _camMode = "world"; var p = ResolvePoint(t[1]); float dist = F(t[2]), yaw = F(t[3]), pitch = F(t[4]); float h = t.Length > 5 ? F(t[5]) : 0f;
                        var up = UpAt(p); var basis = Quaternion.LookRotation(Vector3.ProjectOnPlane(Vector3.forward, up).sqrMagnitude > 1e-4f ? Vector3.ProjectOnPlane(Vector3.forward, up).normalized : Vector3.right, up);
                        _camPos = p + up * h + basis * (Quaternion.Euler(-pitch, yaw, 0f) * Vector3.back) * dist; _lookTarget = "pt:" + V(p + up * h); } break;
                case "look": _lookTarget = t[1]; _adj = t.Length > 4 ? new Vector3(F(t[3]), F(t[2]), F(t[4])) : t.Length > 3 ? new Vector3(F(t[3]), F(t[2]), 0) : Vector3.zero; break;
                case "adj": _adj = new Vector3(F(t[2]), F(t[1]), t.Length > 3 ? F(t[3]) : 0f); break;
                case "rot": _lookTarget = null; _camRot = Quaternion.Euler(F(t[2]), F(t[1]), t.Length > 3 ? F(t[3]) : 0f); break;
                case "fov": _fov = F(t[1]); break;
                case "far": _far = F(t[1]); break;
                case "near": _near = F(t[1]); break;
                case "ifar": _ifar = F(t[1]); break;
                case "radialup": _radialUp = t[1] == "1"; break;
                case "exitship": { var e = ExitShip(); while (e.MoveNext()) yield return e.Current; } break;
                case "camoff": _ovr = false; _lookTarget = null; break;
                case "shot": { var e = Shot(t[1], t.Length > 2 ? int.Parse(t[2]) : 3840, t.Length > 3 ? int.Parse(t[3]) : 2160); while (e.MoveNext()) yield return e.Current; } break;
                case "hide": Hide(rest, true); break;
                case "unhide": Hide(rest, false); break;
                case "disable": DisableComp(rest); break;
                case "quality": QualityTweak(F(t[1]), t.Length > 2 ? F(t[2]) : -1f); break;
                case "dump": Dump(t.Length > 1 ? t[1] : "dump"); break;
                case "eval": Log("= " + Describe(Eval(rest))); break;
                case "set": { int i = rest.LastIndexOf(" = ", StringComparison.Ordinal); SetMember(rest.Substring(0, i).Trim(), rest.Substring(i + 3).Trim()); } break;
                case "tmland": { var e = TmLand(t.Length > 1 ? F(t[1]) : 250f); while (e.MoveNext()) yield return e.Current; } break;
                case "tp": { var p = FindAny<FirstPersonController>(); if (p != null) p.Teleport(new Vector3(F(t[1]), F(t[2]), F(t[3])), Quaternion.Euler(0, t.Length > 4 ? F(t[4]) : 0, 0)); Log("tp " + (p != null)); } break;
                case "tpground": { var p = FindAny<FirstPersonController>(); var g = GroundAt(new Vector3(F(t[1]), 0, F(t[2]))); if (p != null && g.HasValue) p.Teleport(g.Value + Vector3.up * 0.2f, Quaternion.Euler(0, t.Length > 3 ? F(t[3]) : 0, 0)); Log("tpground " + g); } break;
                case "ground": Log("ground " + GroundAt(new Vector3(F(t[1]), 0, F(t[2])))); break;
                case "rovercall": { var e = RoverCall(); while (e.MoveNext()) yield return e.Current; } break;
                case "roverplace": { var r = RoverDirector.Instance != null ? RoverDirector.Instance.Current : null; var p = FindAny<FirstPersonController>(); bool ok = r != null && p != null && r.PlaceNear(p.transform, F(t[1])); if (r != null) r.SnapToGround(); Log("roverplace " + ok); } break;
                case "roveryaw": { var r = RoverDirector.Instance != null ? RoverDirector.Instance.Current : null; if (r != null) { var rb = r.DiagBody; var q = Quaternion.AngleAxis(F(t[1]), UpAt(r.transform.position)) * r.transform.rotation; if (rb != null) { rb.position = r.transform.position; rb.rotation = q; } r.transform.rotation = q; r.SnapToGround(); Log("roveryaw ok"); } } break;
                case "dig": { var e = Dig(t); while (e.MoveNext()) yield return e.Current; } break;
                case "timescale": Time.timeScale = F(t[1]); break;
                case "stop": RestoreAll(); Log("stopping Play"); EditorApplication.isPlaying = false; yield break;
                default: Log("unknown command " + c); break;
            }
        }

        // ------------------------------------------------------------------ flow helpers
        static T FindAny<T>() where T : UnityEngine.Object => UnityEngine.Object.FindAnyObjectByType<T>();

        static IEnumerator WaitMenu()
        {
            double t0 = EditorApplication.timeSinceStartup;
            while ((XenoarchRuntime.Instance == null || XenoarchRuntime.Session == null || SceneLoader.Busy || SceneManager.GetActiveScene().name != SceneNames.MainMenu)
                   && EditorApplication.timeSinceStartup - t0 < 120) yield return 0.2f;
            Log("menu ready: " + SceneManager.GetActiveScene().name);
        }

        static IEnumerator Aboard(string bodyId)
        {
            var rt = XenoarchRuntime.Instance; bool ok = false; string info = "";
            for (int i = 0; i < 12 && !ok; i++)
            {
                yield return 1.5f;
                while (SceneLoader.Busy) yield return 0.2f;
                yield return 0.5f;
                if (SceneLoader.Busy) continue;
                ok = rt.DevStartAboard(bodyId, out info);
            }
            Log("aboard " + ok + " " + info);
            double t0 = EditorApplication.timeSinceStartup;
            yield return 1f;
            while (SceneLoader.Busy && EditorApplication.timeSinceStartup - t0 < 180) yield return 0.25f;
            SpaceFlightDirector d = null;
            while (EditorApplication.timeSinceStartup - t0 < 220)
            {
                d = SpaceFlightDirector.Instance;
                if (d != null && d.Builder == null) d.OnFtlDropped();
                if (d != null && d.Builder != null && d.Origin != null && d.Builder.Bodies.ContainsKey(bodyId)) break;
                yield return 0.5f;
            }
            Log("space view: " + (d != null && d.Builder != null));
        }

        static IEnumerator Planet(string bodyId)
        {
            var rt = XenoarchRuntime.Instance; bool ok = false; string info = "";
            for (int i = 0; i < 12 && !ok; i++)
            {
                yield return 1.5f;
                while (SceneLoader.Busy) yield return 0.2f;
                yield return 0.5f;
                if (SceneLoader.Busy) continue;
                ok = rt.DevStartOnPlanet(bodyId, out info);
            }
            Log("planet " + ok + " " + info);
            if (!ok) yield break;
            string scene = XenoarchRuntime.Session.Location.sceneName;
            double t0 = EditorApplication.timeSinceStartup;
            while ((SceneManager.GetActiveScene().name != scene || SceneLoader.Busy || FindAny<FirstPersonController>() == null) && EditorApplication.timeSinceStartup - t0 < 300) yield return 0.25f;
            Log("on surface " + SceneManager.GetActiveScene().name);
        }

        static IEnumerator Helm3P()
        {
            var seat = FindAny<DMI.Xenoarch.Ship.CockpitSeat>();
            var p = FindAny<FirstPersonController>();
            if (seat == null || p == null) { Log("helm3p: no seat/player"); yield break; }
            if (DMI.Xenoarch.Ship.CockpitSeat.Occupied == null) seat.Sit(p);
            double t0 = EditorApplication.timeSinceStartup;
            while ((DMI.Xenoarch.Ship.CockpitSeat.Occupied == null || seat.Transitioning) && EditorApplication.timeSinceStartup - t0 < 10) yield return 0.2f;
            var d = SpaceFlightDirector.Instance;
            if (_origThirdPref < 0) { _origThirdPref = PlayerPrefs.HasKey("xa.space.thirdPerson") ? PlayerPrefs.GetInt("xa.space.thirdPerson") : -2; _origThird3p = SpaceShipPilot.ThirdPerson; }
            SpaceShipPilot.ThirdPerson = true;
            if (d != null && d.Pilot != null) d.Pilot.TakeControls();
            yield return 1f;
            Log("helm3p: seated=" + (DMI.Xenoarch.Ship.CockpitSeat.Occupied != null) + " controlling=" + (d != null && d.Pilot != null && d.Pilot.Controlling));
        }

        static SpaceAnchor Anchor(string id)
        {
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Builder == null) return null;
            if (id == "sun" || id == "star") return d.Builder.Star;
            return d.Builder.Bodies.TryGetValue(id, out var a) ? a : null;
        }

        static void PlaceShip(string[] t)
        {
            // ship <bodyId> dx dy dz <rN|aN|N>
            var d = SpaceFlightDirector.Instance; var a = Anchor(t[1]);
            if (d == null || a == null) { Log("ship: no anchor " + t[1]); return; }
            Vector3 dir;
            if (t[2].StartsWith("to:"))
            {
                var b = Anchor(t[2].Substring(3));
                if (b == null) { Log("ship: no anchor " + t[2]); return; }
                var dd = (b.position - a.position).Normalized.ToVector3();
                var flat = Quaternion.LookRotation(dd, Vector3.up);
                dir = (flat * Quaternion.Euler(-F(t[4]), F(t[3]), 0f) * Vector3.forward).normalized;   // yaw t[3], pitch(up) t[4]
            }
            else dir = new Vector3(F(t[2]), F(t[3]), F(t[4])).normalized;
            string ds = t[5]; double dist;
            float radius = a.radius;
            if (TonysMoonIds.IsBody(t[1]) && TonysMoonApproach.IsClose) radius = TonysMoonApproach.CloseUpRadiusMeters;
            if (ds.StartsWith("r")) dist = radius * double.Parse(ds.Substring(1), CI);
            else if (ds.StartsWith("a")) dist = radius + double.Parse(ds.Substring(1), CI);
            else dist = double.Parse(ds, CI);
            _shipPos = a.position + new SpaceVector3d(dir.x * dist, dir.y * dist, dir.z * dist);
            _holdShip = true;
            if (_shipRot == default(Quaternion) || _shipRot.w == 0 && _shipRot.x == 0) _shipRot = Quaternion.identity;
            ApplyShip(true);
            Log($"ship at {t[1]} dist {dist:0} m (radius {a.radius:0})");
        }

        static void FaceShip(string[] t)
        {
            var d = SpaceFlightDirector.Instance; if (d == null || d.Origin == null) return;
            Vector3 target = ResolvePoint(t[1]);
            var from = d.Origin.ToWorld(_shipPos);
            var q = Quaternion.LookRotation((target - from).normalized, Vector3.up);
            if (t.Length > 2) q = q * Quaternion.Euler(F(t[3]), F(t[2]), t.Length > 4 ? F(t[4]) : 0f);
            _shipRot = q; ApplyShip();
        }

        static void ApplyShip(bool reset = false)
        {
            var d = SpaceFlightDirector.Instance; if (d == null || d.Origin == null) return;
            if (reset) d.Origin.ResetTo(_shipPos); else d.Origin.Focus = _shipPos;
            d.Origin.FocusRotation = _shipRot;
            if (d.Pilot != null) d.Pilot.ResetMotion();
            d.StoreShipPose();
        }

        static Vector3 UpAt(Vector3 p)
        {
            // Planet-centric up for Tony's Moon / space, world up elsewhere.
            var d = SpaceFlightDirector.Instance;
            if (d != null && d.CameraRig != null && d.CameraRig.Bound && d.Origin != null && TonysMoonLanding.IsTouchedDown && !_radialUp)
                return (d.Origin.FocusRotation * (d.CameraRig.InteriorBasisInverse * Vector3.up)).normalized;   // landed frame: interior up
            if (d != null && d.Builder != null && (TonysMoonLanding.IsTouchedDown || _radialUp) && d.Builder.Bodies.TryGetValue(TonysMoonIds.BodyId, out var a) && a != null)
            {
                var cen = TonysMoonCentre();
                if (cen.HasValue) return (p - cen.Value).normalized;
            }
            return Vector3.up;
        }
        static Vector3? TonysMoonCentre()
        {
            var a = Anchor(TonysMoonIds.BodyId);
            if (a == null) return null;
            if (TonysMoonLanding.TryPoiWorld(TonysMoonIds.LookoutId, Vector3.up, a, out _, out var centre)) return centre;
            return a.transform.position;
        }


        static int SpaceLayer() { var d = SpaceFlightDirector.Instance; return d != null && d.CameraRig != null ? d.CameraRig.gameObject.layer : -1; }
        /// <summary>Interior (ship-scene) world point -> the space camera's world, when the space rig drives the view.</summary>
        static Vector3 ToView(Vector3 p)
        {
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.CameraRig == null || !d.CameraRig.Bound || d.Origin == null || !d.CameraRig.SpaceCamera.enabled) return p;
            return d.Origin.FocusWorld + d.Origin.FocusRotation * (d.CameraRig.InteriorBasisInverse * (p - d.CameraRig.InteriorPivot));
        }

        static IEnumerator ExitShip()
        {
            var seat = DMI.Xenoarch.Ship.CockpitSeat.Occupied;
            var d = SpaceFlightDirector.Instance;
            if (d != null && d.Pilot != null && d.Pilot.Controlling) d.Pilot.ReleaseControls();
            if (seat != null) { seat.Stand(); yield return 2f; }
            bool ok = TonysMoonLanding.TryExitAirlock();
            Log("exitship TryExitAirlock " + ok);
            double t0 = EditorApplication.timeSinceStartup;
            while (!TonysMoonLanding.IsOnSurface && EditorApplication.timeSinceStartup - t0 < 30) yield return 0.3f;
            Log("exitship onSurface " + TonysMoonLanding.IsOnSurface);
        }

        static Vector3 ResolvePoint(string s)
        {
            var d = SpaceFlightDirector.Instance;
            if (s == "ship") { if (d != null && d.Origin != null) return d.Origin.FocusWorld + d.Origin.FocusRotation * (d.Builder != null ? d.Builder.ShipModelCenter : Vector3.zero); return Vector3.zero; }
            if (s == "sun" || s == "star") { var a = Anchor("sun"); if (a != null) return a.transform.position; var l = RenderSettings.sun; return l != null ? -l.transform.forward * 1e6f : Vector3.up * 1e6f; }
            if (s.StartsWith("body:")) { var a = Anchor(s.Substring(5)); return a != null ? a.transform.position : Vector3.zero; }
            if (s.StartsWith("pt:")) { var p = s.Substring(3).Split(','); return new Vector3(F(p[0]), F(p[1]), F(p[2])); }
            if (s.StartsWith("dir:")) { var p = s.Substring(4).Split(','); return CamPosNow() + new Vector3(F(p[0]), F(p[1]), F(p[2])).normalized * 1e5f; }
            if (s == "rover") { var r = RoverDirector.Instance != null ? RoverDirector.Instance.Current : null; return r != null ? ToView(r.transform.position + r.transform.up * 1.5f) : Vector3.zero; }
            if (s == "player") { var p = FindAny<FirstPersonController>(); return p != null ? ToView(p.transform.position + p.transform.up * 1f) : Vector3.zero; }
            if (s.StartsWith("ipt:")) { var p = s.Substring(4).Split(','); return ToView(new Vector3(F(p[0]), F(p[1]), F(p[2]))); }
            if (s.StartsWith("obj:")) { var go = FindGo(s.Substring(4)); if (go != null) { var rs = go.GetComponentsInChildren<Renderer>(); if (rs.Length > 0) { var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds); return go.layer == SpaceLayer() ? b.center : ToView(b.center); } return go.layer == SpaceLayer() ? go.transform.position : ToView(go.transform.position); } }
            Log("ResolvePoint: unknown " + s); return Vector3.zero;
        }

        static GameObject FindGo(string name)
        {
            var go = GameObject.Find(name);
            if (go != null) return go;
            foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>()) if (g.scene.IsValid() && g.name == name) return g;
            return null;
        }

        static Vector3 CamPosNow() => _camMode == "ship" ? ShipCamPos() : _camPos;
        static Vector3 ShipCamPos()
        {
            var d = SpaceFlightDirector.Instance;
            if (d == null || d.Origin == null) return _camPos;
            return ResolvePoint("ship") + d.Origin.FocusRotation * _shipOffset;
        }

        static IEnumerator TmLand(float hover)
        {
            var d = SpaceFlightDirector.Instance;
            var anchor = Anchor(TonysMoonIds.BodyId);
            var body = XenoarchRuntime.Session.Exploration.Galaxy.FindBody(TonysMoonIds.BodyId);
            if (d == null || anchor == null) { Log("tmland: no anchor"); yield break; }
            _holdShip = false;
            var dir = (d.Origin.Focus - anchor.position).Normalized;
            d.Origin.ResetTo(anchor.position + dir * (TonysMoonApproach.CloseUpRadiusMeters + 2000.0));
            d.StoreShipPose();
            double t0 = EditorApplication.timeSinceStartup;
            while (!TonysMoonApproach.IsClose && EditorApplication.timeSinceStartup - t0 < 40) yield return 0.2f;
            yield return 8f;
            for (int i = 0; i < 6; i++)
            {
                float surf = TonysMoonLanding.SampledSurfaceRadius(dir.ToVector3());
                d.Origin.ResetTo(anchor.position + dir * (surf + hover));
                d.StoreShipPose();
                yield return 1f;
            }
            bool began = false;
            for (int i = 0; i < 10 && !began; i++) { began = TonysMoonLanding.BeginDescent(body, anchor); if (!began) yield return 1f; }
            Log("tmland descent " + began);
            t0 = EditorApplication.timeSinceStartup;
            while (!TonysMoonLanding.IsTouchedDown && EditorApplication.timeSinceStartup - t0 < 90) yield return 0.25f;
            Log("tmland touched down " + TonysMoonLanding.IsTouchedDown);
        }

        static IEnumerator RoverCall()
        {
            var dir = RoverDirector.Instance; var p = FindAny<FirstPersonController>();
            if (dir == null || p == null) { Log("rovercall: no director/player"); yield break; }
            string msg = null; bool ok = false;
            for (int i = 0; i < 12 && !ok; i++)
            {
                ok = dir.CallEmergency(out msg);
                if (!ok) { p.transform.Rotate(0f, 30f, 0f); yield return 0.5f; }
            }
            Log("rovercall " + ok + " " + msg);
        }


        // dig <siteId> <cx> <cz> <half> <step> <passes> [toolNameContains]
        static IEnumerator Dig(string[] t)
        {
            var site = DMI.Xenoarch.Excavation.ExcavationSite.Find(t[1]);
            if (site == null) { Log("dig: no site " + t[1]); yield break; }
            float cx = F(t[2]), cz = F(t[3]), half = F(t[4]), step = F(t[5]); int passes = int.Parse(t[6]);
            string want = t.Length > 7 ? t[7].ToLowerInvariant() : "";
            var defs = Resources.LoadAll<DMI.Xenoarch.Excavation.DigToolDefinition>("Excavation/DigTools");
            DMI.Xenoarch.Excavation.DigToolSpec spec = default; bool found = false;
            foreach (var d in defs) { var n = (d.spec.name ?? d.name).ToLowerInvariant() + " " + d.name.ToLowerInvariant(); if (want.Length == 0 || n.Contains(want)) { spec = d.spec; found = true; Log("dig tool " + d.name + " r=" + d.spec.radius + " crude=" + d.spec.crude); break; } }
            if (!found) { Log("dig: tools = " + string.Join(", ", defs.Select(d => d.name))); yield break; }
            int acc = 0, tot = 0;
            for (int pass = 0; pass < passes; pass++)
            {
                for (float x = cx - half; x <= cx + half + 0.001f; x += step)
                    for (float z = cz - half; z <= cz + half + 0.001f; z += step)
                    {
                        var g = GroundAt(new Vector3(x, 0, z)); if (!g.HasValue) continue;
                        var r = site.Stroke(g.Value, spec); tot++; if (r.accepted) acc++;
                    }
                yield return 0.15f;
            }
            Log($"dig {t[1]} strokes={tot} accepted={acc}");
        }

        static Vector3? GroundAt(Vector3 xz)
        {
            var up = UpAt(xz);
            var from = new Vector3(xz.x, 5000f, xz.z);
            if (Physics.Raycast(from, Vector3.down, out var h, 20000f, ~0, QueryTriggerInteraction.Ignore)) return h.point;
            var tr = Terrain.activeTerrain;
            if (tr != null) return new Vector3(xz.x, tr.SampleHeight(xz) + tr.transform.position.y, xz.z);
            return null;
        }

        // ------------------------------------------------------------------ camera override
        static Camera BaseCam()
        {
            var d = SpaceFlightDirector.Instance;
            if (d != null && d.CameraRig != null && d.CameraRig.SpaceCamera != null && d.CameraRig.SpaceCamera.enabled && d.CameraRig.Bound) return d.CameraRig.SpaceCamera;
            var main = Camera.main;
            if (main == null) return null;
            var md = main.GetUniversalAdditionalCameraData();
            if (md != null && md.renderType == CameraRenderType.Overlay)
                foreach (var c in Camera.allCameras) { var cd = c.GetUniversalAdditionalCameraData(); if (cd != null && cd.renderType == CameraRenderType.Base && cd.cameraStack != null && cd.cameraStack.Contains(main)) return c; }
            return main;
        }

        static void BeginContext(ScriptableRenderContext ctx, List<Camera> cams)
        {
            if (!EditorApplication.isPlaying) return;
            try
            {
                var d = SpaceFlightDirector.Instance;
                if (_holdShip && d != null && d.Origin != null)
                {
                    d.Origin.FocusRotation = _shipRot;
                }
                if (_showShip && d != null && d.Builder != null)
                {
                    var s = SpaceFlightSettings.Active;
                    d.Builder.EnsureShipModel(s);
                    d.Builder.ShowShipModel(true);
                    d.Builder.PoseShipModel(d.Origin.FocusWorld, d.Origin.FocusRotation, Quaternion.identity);
                }
                if (!_ovr) return;
                var cam = BaseCam(); if (cam == null) return;
                Vector3 pos = _camMode == "ship" ? ShipCamPos() : _camPos;
                Quaternion rot = _camRot;
                if (!string.IsNullOrEmpty(_lookTarget))
                {
                    var tp = ResolvePoint(_lookTarget);
                    var up = UpAt(pos);
                    if ((tp - pos).sqrMagnitude > 1e-6f) rot = Quaternion.LookRotation((tp - pos).normalized, up);
                }
                rot = rot * Quaternion.Euler(_adj.x, _adj.y, _adj.z);
                cam.transform.SetPositionAndRotation(pos, rot);
                var rig = d != null ? d.CameraRig : null;
                if (rig != null && cam == rig.SpaceCamera && rig.Interior != null && rig.Interior.cullingMask != 0 && d.Origin != null)
                {
                    var basis = Quaternion.Inverse(rig.InteriorBasisInverse);
                    var inv = Quaternion.Inverse(d.Origin.FocusRotation);
                    rig.Interior.transform.SetPositionAndRotation(rig.InteriorPivot + basis * (inv * (pos - d.Origin.FocusWorld)), basis * inv * rot);
                    if (_fov > 0) rig.Interior.fieldOfView = _fov;
                    if (_ifar > 0) rig.Interior.farClipPlane = _ifar;
                }
                if (_fov > 0) cam.fieldOfView = _fov;
                if (_far > 0) cam.farClipPlane = _far;
                if (_near > 0) cam.nearClipPlane = _near;
                var cd = cam.GetUniversalAdditionalCameraData();
                if (SpaceFlightDirector.Instance == null || SpaceFlightDirector.Instance.CameraRig == null || cam != SpaceFlightDirector.Instance.CameraRig.SpaceCamera) if (cd != null && cd.renderType == CameraRenderType.Base && cd.cameraStack != null) foreach (var o in cd.cameraStack) if (o != null) { o.transform.SetPositionAndRotation(pos, rot); if (_fov > 0) o.fieldOfView = _fov; }
            }
            catch (Exception e) { Log("BeginContext " + e.Message); }
        }

        static IEnumerator Shot(string rel, int w, int h)
        {
            string path = Path.IsPathRooted(rel) ? rel : OutRoot + rel;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var cam = BaseCam();
            if (cam == null) { Log("shot: no camera"); yield break; }
            // hide screen-space-camera canvases (HUD) for the capture
            var canv = new List<Canvas>();
            foreach (var cv in UnityEngine.Object.FindObjectsByType<Canvas>())
                if (cv.enabled && cv.isRootCanvas && cv.renderMode != RenderMode.WorldSpace) { cv.enabled = false; canv.Add(cv); }
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "MarketingCapture" };
            rt.Create();
            var prevTarget = cam.targetTexture;
            cam.targetTexture = rt; cam.ResetAspect();
            _capCam = cam; _renderedFrames = 0;
            double t0 = EditorApplication.timeSinceStartup;
            while (_renderedFrames < 4 && EditorApplication.timeSinceStartup - t0 < 8) yield return null;
            if (_renderedFrames < 4) { Log("shot: forcing cam.Render()"); cam.Render(); }
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            cam.targetTexture = prevTarget; cam.ResetAspect();
            _capCam = null;
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            rt.Release(); UnityEngine.Object.DestroyImmediate(rt);
            foreach (var cv in canv) if (cv != null) cv.enabled = true;
            Log($"shot {path} {w}x{h} cam={cam.name} frames={_renderedFrames} pos={V(cam.transform.position)} fov={cam.fieldOfView:0.#}");
        }

        static void Hide(string name, bool hide)
        {
            if (!hide) { foreach (var g in _hidden) if (g != null) g.SetActive(true); _hidden.Clear(); return; }
            int n = 0;
            foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>())
                if (g.scene.IsValid() && g.activeSelf && g.name == name) { g.SetActive(false); _hidden.Add(g); n++; }
            Log($"hid {n} '{name}'");
        }

        static void DisableComp(string typeName)
        {
            var ty = FindType(typeName); if (ty == null) { Log("disable: no type " + typeName); return; }
            int n = 0;
            foreach (var o in UnityEngine.Object.FindObjectsByType(ty)) if (o is Behaviour b && b.enabled) { b.enabled = false; _disabled.Add(b); n++; }
            Log($"disabled {n} {typeName}");
        }

        static void QualityTweak(float lodBias, float shadowDist)
        {
            if (_origLod < 0) { _origLod = QualitySettings.lodBias; _origShadow = QualitySettings.shadowDistance; _origMaxLod = QualitySettings.maximumLODLevel; }
            QualitySettings.lodBias = lodBias; QualitySettings.maximumLODLevel = 0;
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (shadowDist > 0 && urp != null) { if (_origShadow < 0) _origShadow = urp.shadowDistance; urp.shadowDistance = shadowDist; }
            Log($"quality lodBias={lodBias} level={QualitySettings.names[QualitySettings.GetQualityLevel()]} urp={(urp != null ? urp.name : "-")} shadowDist={(urp != null ? urp.shadowDistance : 0)}");
        }

        static void RestoreAll()
        {
            try
            {
                _ovr = false; _holdShip = false; _showShip = false; _lookTarget = null; _adj = Vector3.zero; _fov = _far = _near = _ifar = -1f; _radialUp = false;
                foreach (var g in _hidden) if (g != null) g.SetActive(true); _hidden.Clear();
                foreach (var b in _disabled) if (b != null) b.enabled = true; _disabled.Clear();
                if (_origLod >= 0) { QualitySettings.lodBias = _origLod; QualitySettings.maximumLODLevel = _origMaxLod; var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset; if (urp != null && _origShadow > 0) urp.shadowDistance = _origShadow; _origLod = -1; _origShadow = -1; }
                if (_origThirdPref != -1)
                {
                    if (_origThirdPref == -2) PlayerPrefs.DeleteKey("xa.space.thirdPerson"); else PlayerPrefs.SetInt("xa.space.thirdPerson", _origThirdPref);
                    PlayerPrefs.Save(); _origThirdPref = -1;
                    var f = typeof(SpaceShipPilot).GetField("s_thirdPerson", BindingFlags.NonPublic | BindingFlags.Static); if (f != null) f.SetValue(null, -1);
                }
                Time.timeScale = 1f;
                if (_active) { Application.runInBackground = _prevRunInBg; _active = false; }
                _run = null;
                Log("restored all overrides");
            }
            catch (Exception e) { Log("restore error " + e); }
        }

        // ------------------------------------------------------------------ dump
        static string V(Vector3 v) => string.Format(CI, "{0:0.##},{1:0.##},{2:0.##}", v.x, v.y, v.z);

        static void Dump(string name)
        {
            var sb = new StringBuilder();
            sb.AppendLine("time " + DateTime.Now.ToString("o"));
            for (int i = 0; i < SceneManager.sceneCount; i++) { var s = SceneManager.GetSceneAt(i); sb.AppendLine($"scene {s.name} loaded={s.isLoaded} active={(s == SceneManager.GetActiveScene())}"); }
            sb.AppendLine($"quality {QualitySettings.names[QualitySettings.GetQualityLevel()]} lodBias={QualitySettings.lodBias} rp={(GraphicsSettings.currentRenderPipeline != null ? GraphicsSettings.currentRenderPipeline.name : "-")} screen={Screen.width}x{Screen.height}");
            foreach (var c in Camera.allCameras.Concat(UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Include)).Distinct())
            {
                var cd = c.GetUniversalAdditionalCameraData();
                sb.AppendLine($"camera '{c.name}' path={PathOf(c.transform)} en={c.enabled && c.gameObject.activeInHierarchy} depth={c.depth} type={(cd != null ? cd.renderType.ToString() : "?")} stack=[{(cd != null && cd.renderType == CameraRenderType.Base && cd.cameraStack != null ? string.Join(",", cd.cameraStack.Where(x => x != null).Select(x => x.name)) : "")}] pos={V(c.transform.position)} fwd={V(c.transform.forward)} fov={c.fieldOfView:0.#} near={c.nearClipPlane} far={c.farClipPlane} mask={c.cullingMask} hdr={c.allowHDR} post={(cd != null && cd.renderPostProcessing)} aa={(cd != null ? cd.antialiasing.ToString() : "")} tgt={(c.targetTexture != null ? c.targetTexture.name : "-")}");
            }
            foreach (var cv in UnityEngine.Object.FindObjectsByType<Canvas>()) if (cv.isRootCanvas) sb.AppendLine($"canvas '{PathOf(cv.transform)}' mode={cv.renderMode} en={cv.enabled}");
            foreach (var l in UnityEngine.Object.FindObjectsByType<Light>()) if (l.type == LightType.Directional) sb.AppendLine($"dirlight '{PathOf(l.transform)}' en={l.enabled} int={l.intensity:0.##} col={l.color} fwd={V(l.transform.forward)} shadows={l.shadows} mask={l.cullingMask}");
            sb.AppendLine("RenderSettings.sun=" + (RenderSettings.sun != null ? PathOf(RenderSettings.sun.transform) : "-") + " skybox=" + (RenderSettings.skybox != null ? RenderSettings.skybox.name : "-") + $" fog={RenderSettings.fog} {RenderSettings.fogMode} dens={RenderSettings.fogDensity}");
            var d = SpaceFlightDirector.Instance;
            if (d != null && d.Origin != null)
            {
                sb.AppendLine($"space shown={d.SpaceViewShown} mode={d.Mode} focus={d.Origin.Focus} focusWorld={V(d.Origin.FocusWorld)} rot={d.Origin.FocusRotation.eulerAngles} shipRadius={(d.Builder != null ? d.Builder.ShipModelRadius : 0)} controlling={(d.Pilot != null && d.Pilot.Controlling)} 3p={SpaceShipPilot.ThirdPerson}");
                sb.AppendLine($"tonysMoon close={TonysMoonApproach.IsClose} touched={TonysMoonLanding.IsTouchedDown} onSurface={TonysMoonLanding.IsOnSurface}");
                if (d.Builder != null)
                {
                    if (d.Builder.Star != null) sb.AppendLine($"STAR {d.Builder.Star.id} pos={d.Builder.Star.position} world={V(d.Builder.Star.transform.position)} r={d.Builder.Star.radius}");
                    foreach (var kv in d.Builder.Bodies) if (kv.Value != null)
                    {
                        var a = kv.Value; double dist = SpaceVector3d.Distance(a.position, d.Origin.Focus);
                        sb.AppendLine($"body {kv.Key} kind={a.kind} r={a.radius:0} dist={dist:0} world={V(a.transform.position)} scale={a.transform.lossyScale.x:0.###} impostor={a.ImpostorFactor:0.###} active={a.gameObject.activeInHierarchy}");
                    }
                }
            }
            var p = FindAny<FirstPersonController>();
            if (p != null) sb.AppendLine($"player pos={V(p.transform.position)} seated={p.Seated} cam={(p.ViewCamera != null ? p.ViewCamera.name : "-")}");
            var rv = RoverDirector.Instance != null ? RoverDirector.Instance.Current : null;
            if (rv != null) sb.AppendLine($"rover pos={V(rv.transform.position)} rot={V(rv.transform.eulerAngles)}");
            foreach (var tr in Terrain.activeTerrains) sb.AppendLine($"terrain {tr.name} pos={V(tr.transform.position)} size={V(tr.terrainData.size)} pixelErr={tr.heightmapPixelError} basemapDist={tr.basemapDistance}");
            string[] keys = { "Dig", "Ruin", "Artifact", "Site", "Excav", "Chamber", "Monolith", "Spire", "Obelisk", "Relic", "Cache", "Shrine", "Vault", "Lander", "Shuttle", "Rover", "Ship" };
            int n = 0;
            foreach (var g in UnityEngine.Object.FindObjectsByType<Transform>())
            {
                if (n > 400) break;
                if (g.parent != null && g.parent.parent != null && g.parent.parent.parent != null) continue;
                if (keys.Any(k => g.name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)) { sb.AppendLine($"obj '{PathOf(g)}' pos={V(g.position)} active={g.gameObject.activeInHierarchy}"); n++; }
            }
            foreach (var r in SceneManager.GetActiveScene().GetRootGameObjects()) sb.AppendLine($"root '{r.name}' active={r.activeSelf} pos={V(r.transform.position)} children={r.transform.childCount}");
            Directory.CreateDirectory(Dir);
            File.WriteAllText(Dir + "/" + name + ".txt", sb.ToString());
            Log("dump written " + name);
        }

        static string PathOf(Transform t) { var s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }

        // ------------------------------------------------------------------ tiny reflection evaluator
        static Type FindType(string name)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = asm.GetType(name, false);
                if (t != null) return t;
            }
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] ts; try { ts = asm.GetTypes(); } catch { continue; }
                foreach (var t in ts) if (t.Name == name) return t;
            }
            return null;
        }

        static List<string> SplitTop(string s, char sep)
        {
            var list = new List<string>(); int depth = 0; var cur = new StringBuilder(); bool q = false;
            foreach (char ch in s)
            {
                if (ch == '"') q = !q;
                if (!q && ch == '(') depth++;
                if (!q && ch == ')') depth--;
                if (!q && depth == 0 && ch == sep) { list.Add(cur.ToString()); cur.Clear(); continue; }
                cur.Append(ch);
            }
            list.Add(cur.ToString());
            return list;
        }

        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;

        static object Eval(string expr)
        {
            var parts = SplitTop(expr.Trim(), '.');
            object cur = null; Type type = null; int idx = 0;
            if (parts[0].StartsWith("@") || parts[0].StartsWith("#"))
            {
                bool find = parts[0].StartsWith("@");
                string first = parts[0].Substring(1);
                if (!find) { cur = FindGo(first); type = typeof(GameObject); idx = 1; }
                else
                {
                    for (int k = parts.Count; k >= 1; k--)
                    {
                        string tn = first + (k > 1 ? "." + string.Join(".", parts.Skip(1).Take(k - 1)) : "");
                        var ty = FindType(tn);
                        if (ty != null) { cur = UnityEngine.Object.FindAnyObjectByType(ty, FindObjectsInactive.Include); type = ty; idx = k; break; }
                    }
                }
            }
            else
            {
                for (int k = parts.Count - 1; k >= 1; k--)
                {
                    var ty = FindType(string.Join(".", parts.Take(k)));
                    if (ty != null) { type = ty; idx = k; break; }
                }
            }
            if (type == null) throw new Exception("cannot resolve root of " + expr);
            for (; idx < parts.Count; idx++)
            {
                var p = parts[idx];
                if (cur != null) type = cur.GetType();
                int par = p.IndexOf('(');
                if (par >= 0)
                {
                    string mname = p.Substring(0, par);
                    string inner = p.Substring(par + 1, p.LastIndexOf(')') - par - 1);
                    var args = inner.Trim().Length == 0 ? new List<string>() : SplitTop(inner, ',');
                    if (mname == "GetComponent" && cur is GameObject go0) { cur = go0.GetComponent(FindType(args[0].Trim().Trim('"'))); continue; }
                    var m = type.GetMethods(All).FirstOrDefault(x => x.Name == mname && x.GetParameters().Length == args.Count);
                    if (m == null) throw new Exception($"no method {mname}/{args.Count} on {type.Name}");
                    var ps = m.GetParameters(); var vals = new object[args.Count];
                    for (int i = 0; i < args.Count; i++) vals[i] = ps[i].IsOut ? null : Conv(args[i].Trim(), ps[i].ParameterType.IsByRef ? ps[i].ParameterType.GetElementType() : ps[i].ParameterType);
                    var res = m.Invoke(m.IsStatic ? null : cur, vals);
                    for (int i = 0; i < args.Count; i++) if (ps[i].IsOut) Log($"  out {ps[i].Name} = {Describe(vals[i])}");
                    cur = res;
                }
                else
                {
                    var f = type.GetField(p, All);
                    if (f != null) { cur = f.GetValue(f.IsStatic ? null : cur); continue; }
                    var pr = type.GetProperty(p, All);
                    if (pr != null) { cur = pr.GetValue(pr.GetGetMethod(true).IsStatic ? null : cur); continue; }
                    throw new Exception($"no member {p} on {type.Name}");
                }
            }
            return cur;
        }

        static void SetMember(string expr, string value)
        {
            int dot = expr.LastIndexOf('.');
            string ownerExpr = expr.Substring(0, dot), member = expr.Substring(dot + 1);
            object owner = null; Type type = null;
            try { owner = Eval(ownerExpr); } catch { }
            type = owner != null ? owner.GetType() : FindType(ownerExpr);
            if (owner is Type tt) { type = tt; owner = null; }
            var f = type.GetField(member, All);
            if (f != null) { f.SetValue(f.IsStatic ? null : owner, Conv(value, f.FieldType)); Log($"set {expr} = {value}"); return; }
            var p = type.GetProperty(member, All);
            if (p != null) { p.SetValue(p.GetSetMethod(true).IsStatic ? null : owner, Conv(value, p.PropertyType)); Log($"set {expr} = {value}"); return; }
            throw new Exception("no settable member " + expr);
        }

        static object Conv(string s, Type t)
        {
            if (s == "null") return null;
            if (t == typeof(string)) return s.Trim('"');
            if (t == typeof(bool)) return s == "1" || s.ToLowerInvariant() == "true";
            if (t.IsEnum) return Enum.Parse(t, s, true);
            if (t == typeof(Vector3)) { var p = s.Trim('v', '(', ')').Split(':'); return new Vector3(F(p[0]), F(p[1]), F(p[2])); }
            if (t == typeof(Quaternion)) { var p = s.Trim('q', '(', ')').Split(':'); return Quaternion.Euler(F(p[0]), F(p[1]), F(p[2])); }
            if (t == typeof(Color)) { var p = s.Trim('c', '(', ')').Split(':'); return new Color(F(p[0]), F(p[1]), F(p[2]), p.Length > 3 ? F(p[3]) : 1f); }
            if (typeof(UnityEngine.Object).IsAssignableFrom(t)) { if (s.StartsWith("#")) { var go = FindGo(s.Substring(1)); return t == typeof(GameObject) ? (object)go : go != null ? go.GetComponent(t) : null; } return UnityEngine.Object.FindAnyObjectByType(t); }
            if (t == typeof(object)) return s;
            return Convert.ChangeType(s, t, CI);
        }

        static string Describe(object o)
        {
            if (o == null) return "null";
            if (o is string s) return s;
            if (o is System.Collections.IEnumerable e && !(o is Transform))
            {
                var sb = new StringBuilder("[");
                int n = 0; foreach (var x in e) { if (n++ > 60) { sb.Append("..."); break; } sb.Append(x is UnityEngine.Object uo && uo != null ? uo.name : x?.ToString()).Append("; "); }
                return sb.Append("]").ToString();
            }
            if (o is Component c) return c.GetType().Name + "@" + PathOf(c.transform) + " pos=" + V(c.transform.position);
            if (o is GameObject g) return "GO " + PathOf(g.transform) + " active=" + g.activeInHierarchy + " pos=" + V(g.transform.position);
            return o.ToString();
        }
    }
}
