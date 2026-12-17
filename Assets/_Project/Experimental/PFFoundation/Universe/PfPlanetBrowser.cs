// P4A-09 (Phase 4A review tool, 2026-12-16, A:\Xenoarch_PF only; Anthony t80u/t81u): Play-mode planet browser for the resized
// bodies. Open Assets/_Project/Experimental/PFFoundation/Scenes/PFF4A_PlanetBrowser.unity and press Play: the galaxy loads once
// (about 28 s editor freeze), then each body is visited through the EXISTING PfUniverseAdapter.BeginVisit + PfBodyScale path
// (no second manager). On-screen arrow buttons at the left/right screen edges (and PageDown/PageUp; the arrow keys already strafe in
// PffFlight and [ ] change the dig brush) step to the previous/next body, wrapping.
// P4A-10 (t82u): ( = previous, ) = next (typed characters, keyboard-layout independent); the side buttons are drawn only and
// clicked by hit-testing Mouse.current, because IMGUI buttons get no mouse events with the Input System only (activeInputHandler 1). Site registries go to an isolated cache under
// A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\scale\cache_browser unless -pff-cache is given. Existing scenes are not touched;
// direct-open scenes stay at 5,000 km R. Gravity stays unvalidated (default unchanged). Test: -pff-browsertest steps next, next,
// previous, writes browser_<run>_<stamp>.txt to -pff-out and quits with -pff-quit.
// Revert: delete this file, Scenes/PFF4A_PlanetBrowser.unity (+ .meta) and remove PffArgs.Override (P4A-09b) from PffCore.cs.
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SpaceGraphicsToolkit.Landscape;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PfPlanetBrowser : MonoBehaviour
    {
        public const string SceneName = "PFF4A_PlanetBrowser";
        public const string IsolatedCache = @"A:\Xenoarch\_AgentBackups\pf_phase4a_20261216\scale\cache_browser";
        public static PfPlanetBrowser I;

        readonly List<PfBodyDescriptor> _bodies = new List<PfBodyDescriptor>();
        int _index = -1;
        bool _busy;
        string _status = "Loading galaxy (about 28 s, the editor freezes once)...";
        double _radiusM;
        string _scene = "";
        readonly StringBuilder _log = new StringBuilder();
        GUIStyle _btn, _lbl;
        int _prevCharFrame = -1, _nextCharFrame = -1;
        bool _kbHooked;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { I = null; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (SceneManager.GetActiveScene().name != SceneName && !PffArgs.Has("browser")) return;
            if (I != null) return;
            var go = new GameObject("P4A planet browser");
            DontDestroyOnLoad(go);
            I = go.AddComponent<PfPlanetBrowser>();
        }

        void W(string s) { _log.AppendLine(s); Debug.Log("[P4A browser] " + s); }

        IEnumerator Start()
        {
            if (!PffArgs.Has("cache")) PffArgs.Override("cache", IsolatedCache);
            W("cache " + PffSiteCache.Root);
            yield return null; yield return null; // let the loading text draw once before the synchronous galaxy load
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var g = PfUniverseAdapter.LoadGalaxy();
            if (g == null) { _status = "Galaxy not loaded: " + PfUniverseAdapter.LastError; W(_status); yield break; }
            W("galaxy loaded in " + sw.ElapsedMilliseconds + " ms");
            foreach (var e in PfBodyScales.Table.bodies)
            {
                if (e == null || string.IsNullOrEmpty(e.bodyId)) continue;
                var d = PfUniverseAdapter.Resolve(e.bodyId);
                if (d != null && d.Connectable) _bodies.Add(d); else W("skip " + e.bodyId + " (no PF surface)");
            }
            var order = new StringBuilder();
            for (int i = 0; i < _bodies.Count; i++) order.Append(i + 1).Append('.').Append(_bodies[i].DisplayName).Append(i + 1 < _bodies.Count ? ", " : "");
            W(_bodies.Count + " bodies: " + order);
            if (_bodies.Count == 0) { _status = "No bodies with a PF surface"; yield break; }
            int start = _bodies.FindIndex(b => b.BodyId == "body.sol.earth");
            yield return Go(start < 0 ? 0 : start);
            if (PffArgs.Has("browsertest")) yield return SelfTest();
        }

        public void Step(int delta)
        {
            if (_busy || _bodies.Count == 0) return;
            StartCoroutine(Go(((_index + delta) % _bodies.Count + _bodies.Count) % _bodies.Count));
        }

        IEnumerator Go(int i)
        {
            _busy = true;
            var target = _bodies[i];
            _status = "Loading " + target.DisplayName + "...";
            float t0 = Time.realtimeSinceStartup;
            PfUniverseAdapter.EndVisit();
            var op = PfUniverseAdapter.BeginVisit(target.BodyId, out var d, out var why);
            if (op == null) { _status = target.DisplayName + ": " + why; W(_status); _index = i; _busy = false; yield break; }
            while (!op.isDone) yield return null;
            PffNav.Land = null; PffNav.Ready(); // same as PfUniverseTest: drop the previous scene's landscape and pick up the new one before its site manager samples
            SgtSphereLandscape land = null;
            float tw = 0;
            while (tw < 30f) { if (PffNav.Land == null) PffNav.Ready(); land = FindAnyObjectByType<SgtSphereLandscape>(); if (land != null && land.IsActivated) break; tw += Time.unscaledDeltaTime; yield return null; }
            _bodies[i] = d; // BeginVisit resolves a fresh descriptor and sets its Scale
            _index = i;
            _radiusM = land != null ? land.Radius : 0.0;
            _scene = SceneManager.GetActiveScene().name;
            _status = null;
            W(string.Format(CultureInfo.InvariantCulture, "visit {0}/{1} {2} ({3}): scene {4}, radius {5:0} m, expected {6:0} m, load {7:0.0} s",
                i + 1, _bodies.Count, d.DisplayName, d.BodyId, _scene, _radiusM, d.Scale != null ? d.Scale.RadiusM : 0.0, Time.realtimeSinceStartup - t0));
            _busy = false;
        }

        IEnumerator SelfTest()
        {
            int fails = 0;
            var seq = new[] { 1, 1, -1, -1, -1 };
            foreach (var s in seq)
            {
                int want = ((_index + s) % _bodies.Count + _bodies.Count) % _bodies.Count;
                Step(s);
                yield return null;
                while (_busy) yield return null;
                var d = _bodies[want];
                double exp = d.Scale != null ? d.Scale.RadiusM : 0.0;
                bool ok = _index == want && System.Math.Abs(_radiusM - exp) < 1.0 && _scene == d.Preset.TestSceneName;
                if (!ok) fails++;
                W((ok ? "PASS " : "FAIL ") + (s > 0 ? "next" : "previous") + " -> " + d.DisplayName + " R " + _radiusM.ToString("0", CultureInfo.InvariantCulture) + " m (expected " + exp.ToString("0", CultureInfo.InvariantCulture) + ") scene " + _scene);
                yield return new WaitForSecondsRealtime(1f);
            }
            W("RESULT " + (fails == 0 ? "PASS" : "FAIL (" + fails + ")"));
            try { var dir = PffArgs.Get("out", Application.persistentDataPath); Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "browser_" + PffArgs.Get("run", "browser") + "_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"), _log.ToString()); }
            catch (System.Exception ex) { Debug.Log("[P4A browser] report write failed: " + ex.Message); }
            if (PffArgs.Has("quit")) { yield return new WaitForSecondsRealtime(1f); Quit(); }
        }

        void OnText(char c) { if (c == '(') _prevCharFrame = Time.frameCount; else if (c == ')') _nextCharFrame = Time.frameCount; }

        void OnDisable() { if (_kbHooked && Keyboard.current != null) Keyboard.current.onTextInput -= OnText; _kbHooked = false; }

        static Rect LeftRect() { float bh = 120f; return new Rect(10f, Screen.height * 0.5f - bh * 0.5f, 80f, bh); }
        static Rect RightRect() { float bh = 120f; return new Rect(Screen.width - 80f - 10f, Screen.height * 0.5f - bh * 0.5f, 80f, bh); }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && !_kbHooked) { kb.onTextInput += OnText; _kbHooked = true; }
            bool prev = _prevCharFrame >= 0 && Time.frameCount - _prevCharFrame <= 1;
            bool next = _nextCharFrame >= 0 && Time.frameCount - _nextCharFrame <= 1;
            if (kb != null)
            {
                if (kb.pageUpKey.wasPressedThisFrame) next = true;
                if (kb.pageDownKey.wasPressedThisFrame) prev = true;
                // fallback: Shift+9 = '(', Shift+0 = ')' (US layout)
                bool shift = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
                if (shift && kb.digit9Key.wasPressedThisFrame) prev = true;
                if (shift && kb.digit0Key.wasPressedThisFrame) next = true;
            }
            _prevCharFrame = _nextCharFrame = -1;
            if (prev && !next) Step(-1); else if (next && !prev) Step(1);

            // P4A-10: click the side buttons directly (Input System); keep the cursor free while the browser runs
            if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
            if (!Cursor.visible) Cursor.visible = true;
            var ms = Mouse.current;
            if (ms != null && ms.leftButton.wasPressedThisFrame)
            {
                var p = ms.position.ReadValue(); var g = new Vector2(p.x, Screen.height - p.y);
                if (LeftRect().Contains(g)) Step(-1); else if (RightRect().Contains(g)) Step(1);
            }
        }

        void OnGUI()
        {
            if (_btn == null)
            {
                _btn = new GUIStyle(GUI.skin.button) { fontSize = 48, fontStyle = FontStyle.Bold };
                _lbl = new GUIStyle(GUI.skin.box) { fontSize = 20, alignment = TextAnchor.MiddleCenter, wordWrap = true };
            }
            float w = Screen.width, h = Screen.height;
            string info;
            if (_status != null || _index < 0) info = _status ?? "";
            else
            {
                var d = _bodies[_index];
                double dKm = _radiusM / 500.0;
                info = string.Format(CultureInfo.InvariantCulture, "{0}   ({1}/{2})\nD {3:#,0} km   (R {4:#,0} km)\npreset {5}  |  scene {6}{7}",
                    d.DisplayName, _index + 1, _bodies.Count, dKm, _radiusM / 1000.0, d.Preset != null ? d.Preset.Name : "-", _scene,
                    d.Status == PfMapStatus.Provisional ? "  (provisional)" : "");
            }
            GUI.Box(new Rect(w * 0.5f - 340f, 10f, 680f, 112f), info + "\n( or PageDown = previous     ) or PageUp = next     click < >", _lbl);
            // P4A-10: drawn only; clicks are hit-tested in Update with Mouse.current
            if (Event.current.type == EventType.Repaint)
            {
                _btn.Draw(LeftRect(), new GUIContent("<"), false, false, false, false);
                _btn.Draw(RightRect(), new GUIContent(">"), false, false, false, false);
            }
        }

#if UNITY_EDITOR
        void Quit() => UnityEditor.EditorApplication.isPlaying = false;
#else
        void Quit() => Application.Quit();
#endif
    }
}
