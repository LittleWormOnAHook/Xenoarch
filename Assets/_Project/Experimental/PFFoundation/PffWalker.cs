// PFFoundation Phase 3 (2026-12-15, worktree only): minimal walking test player for Anthony's excavation testing (deliverable 13).
// Not a production controller. A kinematic capsule (move-and-slide with Physics.CapsuleCast, depenetration with ComputePenetration)
// under radial gravity, so it works anywhere on a sphere (Unity's CharacterController capsule is always world-Y upright, which is
// wrong away from the pole). It collides with whatever real colliders exist: native SGT chunk colliders and the voxel patch colliders.
// Safety (never through the planet): it does not drop until a real collider is found under it, and outside an active excavation
// footprint the feet are never allowed more than 1.5 m below the AUTHORITATIVE PF surface (logged as a rescue, so a rescue is a bug).
// Body is parented to the landscape and kept planet-relative, so CW floating-origin snaps are harmless.
// Controls (UI Toolkit HUD): F4 walk here / back to flight, WASD move, Shift run, Space jump, mouse look,
// LMB dig, RMB add material, [ ] brush size, F5 go to the nearest designated site, F6 save now.
// -pff-walk: start walking at once. -pff-walktest: automated walk / run / jump / dig / walk-into-pit test (runs\pff_walk_<tag>_<stamp>.txt).
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using SpaceGraphicsToolkit.Landscape;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [DefaultExecutionOrder(9500)]
    public sealed class PffWalker : MonoBehaviour
    {
        static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
        public float radius = 0.35f, height = 1.8f, eye = 1.65f, walk = 4.5f, run = 9f, jump = 5f, gravity = 9.81f, skin = 0.02f, reach = 6f;
        public float brush = 0.8f;
        public static bool Walking; public static int Landings, Rescues, NoGroundHoldFrames, StepsTaken; public static float LastStrokeMs, MaxStrokeMs;
        SgtSphereLandscape _land; Transform _body; CapsuleCollider _cap; double3 _local; float _yaw, _pitch; Vector3 _vel; bool _grounded, _waiting;
        string _groundKind = "-"; PffSiteManager.Site _digSite; float _nextStroke; float _blockMsgUntil; /* C65 */ readonly Collider[] _over = new Collider[16]; readonly RaycastHit[] _hits = new RaycastHit[16];
        Vector3 _tanF = Vector3.forward; Label _hud; UIDocument _doc;
        // automated test input
        bool _auto; Vector2 _autoMove; bool _autoRun, _autoJump, _autoDig;

        void Start()
        {
            BuildHud();
            if (PffArgs.Has("walk") || PffArgs.Has("walktest")) StartCoroutine(AutoStart());
        }

        IEnumerator AutoStart()
        {
            float w = 0; while (!PffNav.Ready() && w < 120f) { w += Time.unscaledDeltaTime; yield return null; }
            yield return new WaitForSecondsRealtime(2f);
            var dir = math.normalize(PffNav.ReadCamLocal());
            var M = PffSiteManager.I;
            if (PffArgs.Get("walk") == "site" && M != null && M.Sites.Count > 0) { PffSiteManager.Site s0 = M.Sites[0]; foreach (var s in M.Sites) if (s.Def.id.EndsWith("-S001")) s0 = s; yield return GoToSiteCo(s0); }
            else { PffNav.Place(dir * (PffNav.SurfaceR(dir) + 3.0 / PffNav.Scale)); Enter(); }
            if (PffArgs.Has("walktest")) yield return WalkTest();
        }

        // ------------------------------------------------------------------ enter / exit
        public void Enter()
        {
            _land = PffNav.Land; if (_land == null || PffNav.Cam == null) return;
            if (_body == null)
            {
                var go = new GameObject("PFF walker") { hideFlags = HideFlags.DontSave };
                go.layer = 2; // IgnoreRaycast: our own casts and the dig ray skip the body
                _body = go.transform; _cap = go.AddComponent<CapsuleCollider>(); _cap.radius = radius; _cap.height = height; _cap.center = new Vector3(0, height * 0.5f, 0);
                var rb = go.AddComponent<Rigidbody>(); rb.isKinematic = true; rb.useGravity = false;
            }
            _body.SetParent(null, false); _body.localScale = Vector3.one * (float)(_land.transform.lossyScale.x / PffNav.Scale); // C41: scene root (a child of the landscape at ~4e6 m quantised its position to 0.25-0.5 m every frame, so slow walking never moved)
            var tr = _land.transform; var cp = PffNav.Cam.position; var up = Up(cp);
            // stand on the authoritative surface under the camera (+0.3 m); wait there for a real collider
            var d = math.normalize(ToLocal(cp));
            _local = d * (PffNav.SurfaceR(d) + 0.3 / PffNav.Scale);
            _body.position = ToWorld(_local);
            var f = Vector3.ProjectOnPlane(PffNav.Cam.forward, up); if (f.sqrMagnitude < 1e-4f) f = Vector3.ProjectOnPlane(PffNav.Cam.up, up);
            _tanF = f.normalized; _yaw = 0; _pitch = 0; _vel = Vector3.zero; _waiting = true; Walking = true;
            foreach (var fl in FindObjectsByType<PffFlight>()) fl.enabled = false;
            PffGroundedFlight.Enabled = false;
            UnityEngine.Cursor.lockState = CursorLockMode.Locked; UnityEngine.Cursor.visible = false;
        }

        public void Exit()
        {
            Walking = false; foreach (var fl in FindObjectsByType<PffFlight>(FindObjectsInactive.Include)) fl.enabled = true;
            PffGroundedFlight.Enabled = true; UnityEngine.Cursor.lockState = CursorLockMode.None; UnityEngine.Cursor.visible = true;
            if (_body != null) _body.gameObject.SetActive(false);
        }

        Vector3 Up(Vector3 world) => (world - _land.transform.position).normalized;

        // ------------------------------------------------------------------ frame
        void Update()
        {
            var kb = Keyboard.current; var ms = Mouse.current;
            if (kb != null && kb.f4Key.wasPressedThisFrame) { if (Walking) Exit(); else { if (_body != null) _body.gameObject.SetActive(true); Enter(); } }
            if (!Walking || _land == null || _body == null) { UpdateHud(); return; }
            if (kb != null && kb.f6Key.wasPressedThisFrame && PffSiteManager.I != null) PffSiteManager.I.SaveAll(true);
            if (kb != null && kb.f5Key.wasPressedThisFrame) GoToSite();
            if (kb != null) { if (kb.leftBracketKey.wasPressedThisFrame) brush = Mathf.Max(0.3f, brush - 0.1f); if (kb.rightBracketKey.wasPressedThisFrame) brush = Mathf.Min(2.5f, brush + 0.1f); }

            var tr = _land.transform;
            // floating-origin snap or parent move: re-derive the world position from the planet-local one
            _body.position = ToWorld(_local); // C41: exact double re-derivation (was a float3 at planet scale)
            Vector3 up = Up(_body.position);
            _tanF = Vector3.ProjectOnPlane(_tanF, up).normalized; if (_tanF.sqrMagnitude < 0.5f) _tanF = Vector3.ProjectOnPlane(tr.forward, up).normalized;
            _body.rotation = Quaternion.LookRotation(_tanF, up);

            Vector2 mv = Vector2.zero; bool runK = false, jumpK = false, dig = false, add = false;
            if (_auto) { mv = _autoMove; runK = _autoRun; jumpK = _autoJump; _autoJump = false; dig = _autoDig; }
            else
            {
                if (kb != null) { mv = new Vector2((kb.dKey.isPressed ? 1 : 0) - (kb.aKey.isPressed ? 1 : 0), (kb.wKey.isPressed ? 1 : 0) - (kb.sKey.isPressed ? 1 : 0)); runK = kb.leftShiftKey.isPressed; jumpK = kb.spaceKey.wasPressedThisFrame; }
                if (ms != null) { var md = ms.delta.ReadValue() * 0.1f; _yaw += md.x; _pitch = Mathf.Clamp(_pitch - md.y, -85f, 85f); dig = ms.leftButton.isPressed; add = ms.rightButton.isPressed; }
            }
            _tanF = Quaternion.AngleAxis(_yaw, up) * _tanF; _yaw = 0; _body.rotation = Quaternion.LookRotation(_tanF, up);

            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            Physics.SyncTransforms(); // C24: chunk colliders / the landscape may have moved since the last physics step (origin snaps, new chunks)
            if (_waiting)
            {
                // C23: do not drop until the native LOD under the feet has converged: a collider within 0.35 m of the authoritative surface
                // for 10 frames (after a teleport SGT refines for tens of seconds and the coarse chunk can be metres off; probe C22).
                // While waiting, raise the LOD budget so convergence is quick; restored on release. Timeout 45 s -> any collider.
                if (_waitStart < 0) { _waitStart = Time.realtimeSinceStartup; _lodBudget0 = _land.LodBudget; _land.LodBudget = Mathf.Max(_lodBudget0, 0.004f); }
                double off = CollidrOffset(up, out bool any); LodOffsetM = off;
                if (any && math.abs(off) < 0.35) _goodFrames++; else _goodFrames = 0;
                float waited = Time.realtimeSinceStartup - _waitStart;
                if (_goodFrames >= 10 || (any && waited > 45f))
                {
                    _waiting = false; LastWaitS = waited; _land.LodBudget = _lodBudget0; _waitStart = -1; _goodFrames = 0;
                    // stand on the collider actually there
                    var top = _body.position + up * 30f; if (Physics.Raycast(top, -up, out var gh2, 60f, ~(1 << 2), QueryTriggerInteraction.Ignore)) _body.position = gh2.point + up * 0.02f;
                }
                else { NoGroundHoldFrames++; Place(up); UpdateHud(); return; }
            }
            Vector3 right = Vector3.Cross(up, _tanF);
            Vector3 wish = (_tanF * mv.y + right * mv.x); if (wish.sqrMagnitude > 1) wish.Normalize(); wish *= runK ? run : walk;
            float vUp = Vector3.Dot(_vel, up);
            if (_grounded) { vUp = Mathf.Max(vUp, -1f); if (jumpK) vUp = jump; }
            vUp -= gravity * dt;
            _vel = wish + up * vUp;
            MoveAndSlide(_vel * dt, up);
            // C21: ground probe reaches 0.35 m and snaps down while walking (no "air" frames on gentle downhill or LOD steps)
            bool was = _grounded; _grounded = GroundBelow(up, 0.35f, out var gd);
            if (_grounded && Vector3.Dot(_vel, up) <= 0.01f) { float drop = gd - (radius * 0.1f + 0.05f) - 0.01f; if (drop > 0.01f) MoveAndSlide(-up * drop, up); }
            if (_grounded && !was) Landings++;
            Depenetrate();
            SwapLift(up);
            SafetyFloor(up);
            _local = ToLocal(_body.position);
            if (mv.sqrMagnitude > 0.01f) StepsTaken++;
            Place(up);
            if (dig || add) Dig(add);
            TrackR(); // C41 diag
            UpdateHud();
        }

        void Place(Vector3 up)
        {
            var cam = PffNav.Cam; cam.position = _body.position + up * eye;
            cam.rotation = Quaternion.LookRotation(Quaternion.AngleAxis(_pitch, Vector3.Cross(up, _tanF)) * _tanF, up);
            PffNav.CamLocal = ToLocal(cam.position);
        }

        // C41: exact land-local <-> world in double (the landscape root sits ~4e6 m from the world origin; float Transform maths there is 0.25-0.5 m)
        double3 ToLocal(Vector3 w) { var t = _land.transform; var d = (double3)(float3)w - (double3)(float3)t.position; return math.mul(math.transpose((double3x3)new float3x3((quaternion)t.rotation)), d) / t.lossyScale.x; }
        Vector3 ToWorld(double3 l) { var t = _land.transform; return (Vector3)(float3)((double3)(float3)t.position + math.mul((double3x3)new float3x3((quaternion)t.rotation), l * t.lossyScale.x)); }

        void Ends(Vector3 pos, Vector3 up, out Vector3 a, out Vector3 b) { a = pos + up * radius; b = pos + up * (height - radius); }

        void MoveAndSlide(Vector3 delta, Vector3 up)
        {
            Vector3 pos = _body.position;
            for (int it = 0; it < 4 && delta.sqrMagnitude > 1e-8f; it++)
            {
                Ends(pos, up, out var a, out var b); float len = delta.magnitude; Vector3 dir = delta / len;
                if (Physics.CapsuleCast(a, b, radius - skin, dir, out var hit, len + skin, ~(1 << 2), QueryTriggerInteraction.Ignore))
                {
                    float go = Mathf.Max(0f, hit.distance - skin); pos += dir * go;
                    delta = Vector3.ProjectOnPlane(delta - dir * go, hit.normal);
                    // step / slope: keep walkable ground from pushing us sideways
                    if (Vector3.Dot(hit.normal, up) > 0.6f) _grounded = true;
                    else { BlockHits++; var k = KindOf(hit.collider) + ":" + hit.collider.name; _blocks[k] = (_blocks.TryGetValue(k, out var bc) ? bc : 0) + 1; BlockLast = k + " n.up=" + Vector3.Dot(hit.normal, up).ToString("0.00", Ci) + " dist=" + hit.distance.ToString("0.000", Ci) + " lift=" + Vector3.Dot(hit.point - pos, up).ToString("0.00", Ci); } // C41 diag
                }
                else { pos += delta; break; }
            }
            _body.position = pos;
        }

        void Depenetrate()
        {
            Vector3 up = Up(_body.position); Ends(_body.position, up, out var a, out var b);
            int n = Physics.OverlapCapsuleNonAlloc(a, b, radius, _over, ~(1 << 2), QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                if (_over[i] == _cap) continue;
                if (Physics.ComputePenetration(_cap, _body.position, _body.rotation, _over[i], _over[i].transform.position, _over[i].transform.rotation, out var d, out var dist))
                    _body.position += d * (dist + 0.001f);
            }
        }

        bool GroundBelow(Vector3 up, float extra, out float dist)
        {
            dist = 0; var o = _body.position + up * (radius + 0.05f);
            if (Physics.SphereCast(o, radius * 0.9f, -up, out var hit, extra + 0.1f + 0.05f, ~(1 << 2), QueryTriggerInteraction.Ignore))
            {
                dist = hit.distance; var c = hit.collider; _groundKind = KindOf(c); // C21: classify via site ownership / landscape hierarchy
                return true;
            }
            _groundKind = "none"; return false;
        }

        string KindOf(Collider c)
        {
            var M = PffSiteManager.I;
            if (M != null && M.Sites != null) foreach (var s in M.Sites) if (s.Vox != null && s.Vox.Patch != null && s.Vox.Patch.Owns(c)) return "voxel";
            if (M != null && M.NativeRoot != null && c.transform.IsChildOf(M.NativeRoot)) return "native";
            if (c.GetComponentInParent<SgtLandscape>() != null) return "native";
            return c.gameObject.name;
        }

        float _waitStart = -1, _lodBudget0; int _goodFrames; float _airT;
        public static int BlockHits; public static string BlockLast = ""; readonly System.Collections.Generic.Dictionary<string, int> _blocks = new System.Collections.Generic.Dictionary<string, int>(); // C41 diag
        string BlockSummary() { var sb = new StringBuilder(" blocks " + BlockHits); foreach (var kv in _blocks) sb.Append(" [" + kv.Key + " x" + kv.Value + "]"); sb.Append(" last {" + BlockLast + "}"); BlockHits = 0; _blocks.Clear(); BlockLast = ""; return sb.ToString(); }
        public static double LodOffsetM; public static float LastWaitS; public static int SwapLifts, DeepLifts;

        // collider surface under the feet minus the authoritative surface (m); any = a collider exists under the feet
        double CollidrOffset(Vector3 up, out bool any)
        {
            any = false; var top = _body.position + up * 30f;
            if (!Physics.Raycast(top, -up, out var h, 60f, ~(1 << 2), QueryTriggerInteraction.Ignore)) return 99;
            any = true; var l = ToLocal(h.point); var d = math.normalize(l); return (math.length(l) - PffNav.SurfaceR(d)) * PffNav.Scale;
        }

        // C23: native LOD refinement can put the new (finer) chunk surface above the feet; a cast from inside a mesh sees nothing,
        // so look from 1.5 m above the feet and step up onto it (only when not grounded).
        void SwapLift(Vector3 up)
        {
            // C24: always clamp the feet to the surface under them (single-sided chunk meshes: once the feet are below, casts miss)
            if (Physics.Raycast(_body.position + up * 1.5f, -up, out var h, 1.55f, ~(1 << 2), QueryTriggerInteraction.Ignore))
            {
                float below = 1.5f - h.distance; // > 0: surface is above the feet
                if (below > 0.01f && below < 0.6f) { if (below > 0.3f) DeepLifts++; _body.position = h.point + up * 0.01f; /* C26: max 0.6 m (step height) so pits are not climbed out of and real fall-throughs still show up as rescues */ if (Vector3.Dot(_vel, up) < 0) _vel -= up * Vector3.Dot(_vel, up); SwapLifts++; }
                if (below > -0.06f && Vector3.Dot(_vel, up) <= 0.5f) _grounded = true;
            }
            if (_grounded) _airT = 0; else _airT += Time.deltaTime;
        }

        void SafetyFloor(Vector3 up)
        {
            var l = ToLocal(_body.position); var d = math.normalize(l); double agl = (math.length(l) - PffNav.SurfaceR(d)) * PffNav.Scale;
            bool inSite = PffSiteManager.I != null && PffSiteManager.I.SiteAt(_body.position) != null;
            // C23: rescue only a real fall (no collider under the feet for 0.5 s and > 1.5 m under the authoritative surface, or > 4 m)
            bool falling = !_grounded && _airT > 0.5f && agl < -1.5;
            if (!inSite && (falling || agl < -4.0))
            {
                Rescues++; _body.position = ToWorld(d * (PffNav.SurfaceR(d) + 0.2 / PffNav.Scale)); _vel = Vector3.zero; _waiting = true; _airT = 0;
                Debug.LogWarning("[PFF walker] rescue: feet were " + agl.ToString("0.00", Ci) + " m below the authoritative surface outside any site (ground " + _groundKind + ")");
            }
        }

        public double FeetAgl() { var l = ToLocal(_body.position); var d = math.normalize(l); return (math.length(l) - PffNav.SurfaceR(d)) * PffNav.Scale; }

        // ------------------------------------------------------------------ digging (reuses PffSiteManager: dig-anywhere standby + commit, strokes, persistence)
        void Dig(bool add)
        {
            var M = PffSiteManager.I; if (M == null || Time.unscaledTime < _nextStroke) return;
            var cam = PffNav.Cam; if (!Physics.Raycast(cam.position, cam.forward, out var hit, reach, ~(1 << 2), QueryTriggerInteraction.Ignore)) return;
            var s = M.SiteAt(hit.point);
            if (s == null)
            {
                if (_digSite == null || _digSite.Vox == null || !_digSite.Vox.Contains(hit.point, 2f)) _digSite = M.StartDigSpot(hit.point);
                s = _digSite;
                if (s == null) { _blockMsgUntil = Time.unscaledTime + 3f; _nextStroke = Time.unscaledTime + 0.5f; return; } // C65: too close to another patch
            }
            // C24: SiteAt also returns the dig spot once it exists, so the ready/commit hand-off is checked on every path
            if (s.Vox == null || s.Vox.S != PffVoxelSite.State.Ready) return; // standby still building (first-stroke waits here)
            if (s.Dig && s.CommitFrame < 0) { M.CommitDigSpot(s); return; }
            if (s.Dig) _digSite = s;
            _nextStroke = Time.unscaledTime + 0.08f;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            M.Stroke(s, hit.point, brush, add);
            LastStrokeMs = (float)sw.Elapsed.TotalMilliseconds; if (LastStrokeMs > MaxStrokeMs) MaxStrokeMs = LastStrokeMs;
        }

        void GoToSite()
        {
            var M = PffSiteManager.I; if (M == null || M.Sites.Count == 0) return;
            var me = ToLocal(_body.position); PffSiteManager.Site best = null; double bd = 1e30;
            foreach (var s in M.Sites) { double dd = math.distance(math.normalize(me), s.Def.Dir); if (dd < bd) { bd = dd; best = s; } }
            StartCoroutine(GoToSiteCo(best));
        }

        // C24: a designated site only registers its native hole while the observer is >= preRegisterKm (20 km) away (fine chunks
        // must not exist yet), so a teleport goes via 30 km above the site, waits for registration, then lands 30 m from its centre.
        IEnumerator GoToSiteCo(PffSiteManager.Site site)
        {
            Walking = false; if (_body != null) _body.gameObject.SetActive(false);
            PffNav.Place(site.Def.Dir * (PffNav.SurfaceR(site.Def.Dir) + 30000.0 / PffNav.Scale)); PffNav.Look(-site.Def.Dir, PffNav.Tangent(site.Def.Dir, new double3(0, 1, 0))); // look down at the terrain
            float t = 0; while (site.S == PffSiteManager.St.Dormant && t < 6f) { t += Time.unscaledDeltaTime; yield return null; }
            yield return null;
            var dir = math.normalize(PffNav.Rotate(site.Def.Dir, PffNav.Tangent(site.Def.Dir, new double3(0, 1, 0)), 30.0 / (PffNav.Land.Radius * PffNav.Scale)));
            PffNav.Place(dir * (PffNav.SurfaceR(dir) + 3.0 / PffNav.Scale));
            if (_body != null) _body.gameObject.SetActive(true);
            Enter();
            var up = Up(_body.position); var c = PffNav.Land.transform.TransformPoint((float3)(site.Def.Dir * PffNav.SurfaceR(site.Def.Dir)));
            var f = Vector3.ProjectOnPlane(c - _body.position, up); if (f.sqrMagnitude > 1e-4f) _tanF = f.normalized;
        }

        // ------------------------------------------------------------------ HUD (UI Toolkit)
        void BuildHud()
        {
            var ps = ScriptableObject.CreateInstance<PanelSettings>(); ps.themeStyleSheet = ScriptableObject.CreateInstance<ThemeStyleSheet>(); ps.scaleMode = PanelScaleMode.ConstantPixelSize; ps.sortingOrder = 100;
            var go = new GameObject("PFF walker HUD") { hideFlags = HideFlags.DontSave }; go.transform.SetParent(transform, false);
            _doc = go.AddComponent<UIDocument>(); _doc.panelSettings = ps;
            var root = _doc.rootVisualElement; _hud = new Label(); _hud.style.position = Position.Absolute; _hud.style.left = 12; _hud.style.bottom = 12;
            _hud.style.color = Color.white; _hud.style.backgroundColor = new Color(0, 0, 0, 0.55f); _hud.style.paddingLeft = 8; _hud.style.paddingRight = 8; _hud.style.paddingTop = 4; _hud.style.paddingBottom = 4; _hud.style.fontSize = 14;
            root.Add(_hud);
        }

        void UpdateHud()
        {
            if (_hud == null) return;
            if (!Walking) { _hud.text = "F4: walk here (test player)"; return; }
            var M = PffSiteManager.I; var s = M != null && _body != null ? M.SiteAt(_body.position) : null;
            _hud.text = "WALK  " + (1f / Mathf.Max(1e-4f, Time.smoothDeltaTime)).ToString("0", Ci) + " fps | feet agl " + FeetAgl().ToString("0.00", Ci) + " m | ground " + (_waiting ? "WAITING FOR TERRAIN DETAIL (native " + LodOffsetM.ToString("0.00", Ci) + " m off)" : _groundKind) + (_grounded ? "" : " (air)")
                + " | site " + (s != null ? s.Def.id + " " + s.S : "-") + " | brush " + brush.ToString("0.0", Ci) + " m | stroke " + LastStrokeMs.ToString("0.00", Ci) + " ms | rescues " + Rescues
                + (Time.unscaledTime < _blockMsgUntil ? "\nCAN'T DIG HERE: too close to another dig patch (" + PffSiteManager.PatchSpacingMeters.ToString("0", Ci) + " m spacing). Dig inside that patch or move further away." : "") // C65
                + "\nWASD move  Shift run  Space jump  LMB dig  RMB add  [ ] brush  F5 nearest site  F6 save  F4 flight";
        }

        // ------------------------------------------------------------------ automated test
        IEnumerator WalkTest()
        {
            var log = new StringBuilder("PFF walk test | scene " + gameObject.scene.name + " | " + PffArgs.All() + "\n"); _auto = true;
            float t0 = Time.realtimeSinceStartup; while (_waiting && Time.realtimeSinceStartup - t0 < 60f) yield return null;
            log.Append("ground ready after s=").Append((Time.realtimeSinceStartup - t0).ToString("0.00", Ci)).Append(" hold_frames=").Append(NoGroundHoldFrames).Append(" ground=").Append(_groundKind).Append(" lod_wait_s=").Append(LastWaitS.ToString("0.0", Ci)).Append(" lod_offset_m=").Append(LodOffsetM.ToString("0.00", Ci)).Append('\n');
            // C41: aim the first walk straight across the S001 patch (outer boundary -> show rim -> hole centre -> out the far side)
            { var Ms = PffSiteManager.I; if (Ms != null) foreach (var s in Ms.Sites) if (s.Def.id.EndsWith("-S001") && s.Vox != null && s.Vox.Root != null) { var u0 = Up(_body.position); var g = Vector3.ProjectOnPlane(PffSiteManager.HoleCentreWorld(s) - _body.position, u0); if (g.sqrMagnitude > 1f) { _tanF = g.normalized; log.Append("aim at S001 centre from r ").Append(g.magnitude.ToString("0.0", Ci)).Append('\n'); } } }
            yield return Phase(log, "walk across S001 (15 s)", 15f, new Vector2(0f, 1f), false, false);
            yield return Phase(log, "run 15 s", 15f, new Vector2(-0.2f, 1f), true, false);
            int j0 = 0; float tj = 0; double minA = 1e9, maxA = -1e9; int fr = 0;
            while (tj < 6f) { if (j0 < 6 && _grounded) { _autoJump = true; j0++; } _autoMove = new Vector2(0, 1); fr++; double a = FeetAgl(); minA = math.min(minA, a); maxA = math.max(maxA, a); tj += Time.deltaTime; yield return null; }
            log.Append("jumps ").Append(j0).Append(" feet_agl min ").Append(minA.ToString("0.00", Ci)).Append(" max ").Append(maxA.ToString("0.00", Ci)).Append(" rescues ").Append(Rescues).Append('\n');
            // dig in front: look down 50 deg, hold dig for 6 s
            _autoMove = Vector2.zero; _pitch = 55f; _autoDig = true; float td = 0; MaxStrokeMs = 0; int strokes0 = 0; // C21: positive pitch looks down
            while (td < 8f) { td += Time.deltaTime; yield return null; }
            _autoDig = false; strokes0 = (int)MaxStrokeMs;
            var M = PffSiteManager.I; var site = _digSite;
            log.Append("dig 8 s: site ").Append(site != null ? site.Def.id + " vox=" + (site.Vox != null ? site.Vox.S.ToString() : "null") + " prep_ms=" + (site.Vox != null ? site.Vox.ReadyMs.ToString("0", Ci) : "-") + " committed=" + (site.CommitFrame >= 0) : "none")
               .Append(" max_stroke_ms ").Append(MaxStrokeMs.ToString("0.00", Ci)).Append('\n');
            // walk forward into the pit and stand in it
            _pitch = 0; yield return Phase(log, "walk into pit 4 s", 4f, new Vector2(0, 0.5f), false, false);
            yield return Phase(log, "stand 3 s", 3f, Vector2.zero, false, false);
            yield return Drops(log);
            log.Append("final: swap_lifts ").Append(SwapLifts).Append(" deep_lifts(>0.3m) ").Append(DeepLifts).Append(" landings ").Append(Landings).Append(" rescues ").Append(Rescues).Append(" no_ground_hold_frames ").Append(NoGroundHoldFrames).Append(" ground ").Append(_groundKind).Append(" feet_agl ").Append(FeetAgl().ToString("0.00", Ci))
               .Append(" in_site ").Append(M != null && M.SiteAt(_body.position) != null).Append('\n');
            if (M != null) { M.SaveAll(true); yield return new WaitForSecondsRealtime(1.5f); log.Append("events:\n").Append(PffSiteManager.EventLog).Append('\n'); }
            _auto = false;
            string dirOut = PffArgs.Get("out", Application.persistentDataPath);
            try { Directory.CreateDirectory(dirOut); File.WriteAllText(Path.Combine(dirOut, "pff_walk_" + PffArgs.Get("run", "x") + "_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"), log.ToString()); } catch (System.Exception e) { Debug.LogWarning("[PFF walker] " + e.Message); }
            if (PffArgs.Has("quit"))
            {
#if UNITY_EDITOR
                UnityEditor.EditorApplication.isPlaying = false; // C41: editor Play Mode runs end Play (never EditorApplication.Exit)
#else
                Application.Quit();
#endif
            }
        }


        // Dropped objects (realistic): 0.25 m spheres, ContinuousDynamic, radial gravity, released 2 m above the ground at rest and 10 m
        // above at 15 m/s down; on native ground ahead (parented to the landscape and world-root) and inside the dug pit. After 3 s the
        // sphere bottom is compared with the collider surface straight below (ray that ignores the sphere) and the authoritative surface.
        IEnumerator Drops(StringBuilder log)
        {
            var up = Up(_body.position); var cam = PffNav.Cam;
            var ahead = _body.position + _tanF * 4f; var pit = _digSite != null && _digSite.Vox != null ? _digSite.Vox.Frame.position : ahead;
            var cases = new (string name, Vector3 p, float h, float v, bool parent)[] {
                ("native rest 2m parented", ahead, 2f, 0f, true), ("native 10m 15m/s parented", ahead + _tanF, 10f, 15f, true),
                ("native rest 2m world-root", ahead - _tanF, 2f, 0f, false), ("native 10m 15m/s world-root", ahead + Vector3.Cross(up, _tanF), 10f, 15f, false),
                ("pit rest 2m", pit, 2f, 0f, true), ("pit 10m 15m/s", pit, 10f, 15f, true) };
            foreach (var c in cases)
            {
                var u = Up(c.p);
                float surfDist; Vector3 basep = c.p + u * 20f;
                if (!Physics.Raycast(basep, -u, out var g0, 60f, ~(1 << 2), QueryTriggerInteraction.Ignore)) { log.Append("drop ").Append(c.name).Append(": no ground under the point\n"); continue; }
                var ground = g0.point;
                var go = GameObject.CreatePrimitive(PrimitiveType.Sphere); go.name = "PFF drop obj"; go.layer = 2; Destroy(go.GetComponent<MeshRenderer>());
                if (c.parent) { go.transform.SetParent(_land.transform, true); go.transform.localScale = Vector3.one * (float)(0.5 / PffNav.Scale); } else go.transform.localScale = Vector3.one * 0.5f;
                go.transform.position = ground + u * (c.h + 0.25f);
                var rb = go.AddComponent<Rigidbody>(); rb.useGravity = false; rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic; rb.linearVelocity = -u * c.v;
                float t = 0; float minPen = 0;
                while (t < 3f)
                {
                    t += Time.fixedDeltaTime; rb.AddForce(-Up(go.transform.position) * gravity, ForceMode.Acceleration); yield return new WaitForFixedUpdate();
                    var uu = Up(go.transform.position);
                    if (Physics.Raycast(go.transform.position + uu * 3f, -uu, out var gh, 10f, ~(1 << 2), QueryTriggerInteraction.Ignore)) { float pen = (gh.distance - 3f) - 0.25f; if (pen > minPen) minPen = pen; }
                }
                var u2 = Up(go.transform.position); surfDist = float.NaN; string under = "none";
                if (Physics.Raycast(go.transform.position + u2 * 3f, -u2, out var g1, 10f, ~(1 << 2), QueryTriggerInteraction.Ignore)) { surfDist = (g1.distance - 3f) - 0.25f; under = g1.collider.name; }
                var lp = ToLocal(go.transform.position); var dd = math.normalize(lp); double agl = (math.length(lp) - PffNav.SurfaceR(dd)) * PffNav.Scale - 0.25;
                string verdict = float.IsNaN(surfDist) ? "NO_COLLIDER_BELOW" : surfDist > 0.15f ? "THROUGH_COLLIDER" : surfDist < -0.15f ? "ABOVE_COLLIDER" : "ok";
                log.Append("drop ").Append(c.name).Append(": ").Append(verdict).Append(" bottom_below_collider_m ").Append(F(surfDist)).Append(" max_pen_m ").Append(F(minPen)).Append(" bottom_agl_authoritative_m ").Append(agl.ToString("0.00", Ci)).Append(" speed_end ").Append(F(rb.linearVelocity.magnitude)).Append(" collider ").Append(under).Append('\n');
                Destroy(go); yield return null;
            }
        }
        static string F(float v) => v.ToString("0.00", Ci);

        IEnumerator Phase(StringBuilder log, string name, float secs, Vector2 mv, bool runK, bool dig)
        {
            int r0 = Rescues, frames = 0, air = 0, none = 0; double minA = 1e9, maxA = -1e9; float t = 0, worst = 0; var p0 = _body.position;
            _autoMove = mv; _autoRun = runK; _autoDig = dig;
            while (t < secs) { float dt = Time.deltaTime; t += dt; frames++; if (!_grounded) air++; if (_groundKind == "none") none++; double a = FeetAgl(); minA = math.min(minA, a); maxA = math.max(maxA, a); worst = Mathf.Max(worst, Time.unscaledDeltaTime * 1000f); if (mv.sqrMagnitude > 0) _yaw = 12f * dt; yield return null; }
            _autoMove = Vector2.zero; _autoRun = false; _autoDig = false;
            log.Append(name).Append(": frames ").Append(frames).Append(" dist_m ").Append((_body.position - p0).magnitude.ToString("0.0", Ci)).Append(" air_frames ").Append(air).Append(" no_ground_frames ").Append(none)
               .Append(" feet_agl min ").Append(minA.ToString("0.00", Ci)).Append(" max ").Append(maxA.ToString("0.00", Ci)).Append(" rescues ").Append(Rescues - r0).Append(" worst_ms ").Append(worst.ToString("0.0", Ci)).Append(" ground ").Append(_groundKind).Append(SiteR()).Append(BlockSummary()).Append('\n');
        }
        float _minR = 1e9f, _maxR = 0f; string _kinds = "";
        void TrackR()
        {
            var M = PffSiteManager.I; if (M == null) return;
            foreach (var s in M.Sites) if (s.Def.id.EndsWith("-S001") && s.Vox != null && s.Vox.Root != null) { var g = _body.position - PffSiteManager.HoleCentreWorld(s); var u = Up(_body.position); float r = (g - u * Vector3.Dot(g, u)).magnitude; _minR = Mathf.Min(_minR, r); _maxR = Mathf.Max(_maxR, r); }
            var k = _groundKind.StartsWith("VoxelChunk") ? "voxel" : _groundKind; if (!_kinds.EndsWith(k)) _kinds += (_kinds.Length > 0 ? ">" : "") + k;
        }
        string SiteR() // C41 diag: horizontal distance from the S001 hole centre (start and end of the phase are both useful; this is the end)
        {
            var M = PffSiteManager.I; if (M == null) return ""; foreach (var s in M.Sites) if (s.Def.id.EndsWith("-S001") && s.Vox != null && s.Vox.Root != null) { var g = _body.position - PffSiteManager.HoleCentreWorld(s); var u = Up(_body.position); var res = " r_S001 end " + (g - u * Vector3.Dot(g, u)).magnitude.ToString("0.0", Ci) + " min " + _minR.ToString("0.0", Ci) + " max " + _maxR.ToString("0.0", Ci) + " ground sequence " + (_kinds.Length > 300 ? _kinds.Substring(0, 300) + "..." : _kinds) + " vox_state " + s.Vox.S; _minR = 1e9f; _maxR = 0; _kinds = ""; return res; }
            return " r_S001 n/a";
        }
    }
}








