using UnityEngine;
using UnityEngine.Rendering;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Lightweight 1P helm star-streaks. Rendered on the space layer so SpaceCamera sees them outside the
    /// cockpit window and the interior overlay never clips them inside the ship. Length/speed scale with
    /// sublight cruise only (not ion, boost, or low-altitude planetary flight). FTL uses its own tunnel streaks.
    /// They fade out when stopped, docked, in 3P chase, or out of sublight.
    /// </summary>
    [DefaultExecutionOrder(250)]
    public sealed class SpaceStarTracers : MonoBehaviour
    {
        LineRenderer[] _lines;
        Vector3[] _local;
        float _weight;
        Material _mat;
        Transform _root;
        int _builtCount;

        void LateUpdate()
        {
            var d = SpaceFlightDirector.Instance;
            var s = SpaceFlightSettings.Active;
            var cfg = s != null ? s.starTracers : null;
            var rig = d != null ? d.CameraRig : null;
            var cam = rig != null ? rig.SpaceCamera : null;
            var p = d != null ? d.Pilot : null;
            bool ftl = d != null && (d.Mode == SpaceFlightMode.FtlSpool || d.Mode == SpaceFlightMode.FtlJump);
            bool sublight = p != null && (p.SublightEngaged || p.SublightSpeed > 0.01f
                || d.Mode == SpaceFlightMode.SublightCruise || SpaceArrivalGate.TracerHoldActive);
            bool want = cfg != null && cfg.enabled
                        && d != null && d.SpaceViewShown
                        && rig != null && !rig.ThirdPerson
                        && cam != null && cam.enabled
                        && p != null && p.Controlling
                        && d.Mode != SpaceFlightMode.Docked
                        && sublight && !ftl;

            float speed = 0f;
            Vector3 vel = Vector3.zero;
            if (d != null && d.Pilot != null)
            {
                vel = d.Pilot.Velocity;
                speed = Mathf.Max(d.Pilot.Speed, d.Pilot.SublightSpeed);
                if (vel.sqrMagnitude < 1e-4f && speed > 0.01f && d.Origin != null)
                    vel = d.Origin.FocusRotation * Vector3.forward * speed;
            }

            // t771: sublight arrival hold: keep the streaks at sublight pace (briefly, capped) while the destination
            // close-up streams in, instead of revealing a half-built planet.
            if (want && SpaceArrivalGate.TracerHoldActive && d.Origin != null)
            {
                float hold = Mathf.Max(cfg.speedThreshold + 1f, cfg.sublightReferenceSpeed * 0.5f);
                if (speed < hold) { speed = hold; vel = d.Origin.FocusRotation * Vector3.forward * speed; }
            }
            float target = (want && speed > cfg.speedThreshold) ? 1f : 0f;
            float fade = cfg != null ? Mathf.Max(0.05f, cfg.fadeSeconds) : 0.6f;
            _weight = Mathf.MoveTowards(_weight, target, Time.deltaTime / fade);

            if (_weight <= 0.001f || cam == null || cfg == null)
            {
                SetVisible(false);
                return;
            }

            EnsurePool(cfg, cam);
            if (_lines == null) return;
            SetVisible(true);
            Animate(cam, vel, speed, cfg);
        }

        void EnsurePool(SpaceFlightSettings.StarTracerSettings cfg, Camera cam)
        {
            int n = Mathf.Clamp(cfg.count, 0, 400);
            if (n <= 0) { SetVisible(false); return; }
            if (_root == null)
            {
                var go = new GameObject("[Star Tracers]");
                go.hideFlags = HideFlags.DontSave;
                _root = go.transform;
            }
            int layer = cam.gameObject.layer;
            _root.gameObject.layer = layer;
            if (_mat == null) _mat = MakeMaterial();
            if (_mat == null) return;

            if (_lines != null && _builtCount == n) return;
            ClearPool();
            _builtCount = n;
            _lines = new LineRenderer[n];
            _local = new Vector3[n];
            var rng = new System.Random(1701);
            for (int i = 0; i < n; i++)
            {
                var child = new GameObject("Tracer " + i);
                child.transform.SetParent(_root, false);
                child.layer = layer;
                child.hideFlags = HideFlags.DontSave;
                var lr = child.AddComponent<LineRenderer>();
                lr.positionCount = 2;
                lr.useWorldSpace = true;
                lr.shadowCastingMode = ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.textureMode = LineTextureMode.Stretch;
                lr.numCapVertices = 2;
                lr.alignment = LineAlignment.View;
                lr.sharedMaterial = _mat;
                lr.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
                _lines[i] = lr;
                _local[i] = RandomPoint(rng, cfg);
            }
        }

        void Animate(Camera cam, Vector3 vel, float speed, SpaceFlightSettings.StarTracerSettings cfg)
        {
            var ct = cam.transform;
            Vector3 fwd = ct.forward, right = ct.right, up = ct.up, origin = ct.position;
            float near = Mathf.Max(cam.nearClipPlane + 1.5f, cfg.spawnNear);
            Vector3 dir = vel.sqrMagnitude > 1e-4f ? vel.normalized : fwd;
            // Stars stream past opposite the ship's motion, in camera space so the tunnel stays framed.
            Vector3 flow = -dir;
            Vector3 flowLocal = new Vector3(Vector3.Dot(flow, right), Vector3.Dot(flow, up), Vector3.Dot(flow, fwd));

            float tLog = Mathf.InverseLerp(
                Mathf.Log(cfg.speedThreshold + 1f),
                Mathf.Log(Mathf.Max(cfg.speedThreshold + 2f, cfg.sublightReferenceSpeed) + 1f),
                Mathf.Log(speed + 1f));
            tLog = Mathf.Clamp01(tLog);
            float length = Mathf.Lerp(cfg.minLength, cfg.maxLength, tLog * tLog * (3f - 2f * tLog));
            float travel = Mathf.Lerp(cfg.minSpeed, cfg.maxSpeed, tLog);
            float width = cfg.width * Mathf.Lerp(1f, cfg.boostWidth, tLog);
            Color col = cfg.color;
            col.a *= _weight * Mathf.Lerp(0.35f, 1f, tLog);

            float depth = Mathf.Max(4f, cfg.spawnDepth);
            float radius = Mathf.Max(0.2f, cfg.spawnRadius);
            float dt = Time.deltaTime;
            for (int i = 0; i < _lines.Length; i++)
            {
                var p = _local[i];
                p += flowLocal * (travel * dt);
                // Respawn ahead of the camera when the tracer has flown past or out of the tunnel.
                if (p.z < near * 0.5f || p.z > near + depth || p.x * p.x + p.y * p.y > radius * radius * 2.4f)
                    p = new Vector3(
                        (Random.value * 2f - 1f) * radius,
                        (Random.value * 2f - 1f) * radius,
                        near + Random.value * depth);
                _local[i] = p;

                Vector3 world = origin + right * p.x + up * p.y + fwd * p.z;
                Vector3 tip = world + flow * length;
                var lr = _lines[i];
                if (lr == null) continue;
                lr.gameObject.layer = cam.gameObject.layer;
                lr.startWidth = width;
                lr.endWidth = width * 0.15f;
                lr.startColor = col;
                lr.endColor = new Color(col.r, col.g, col.b, 0f);
                lr.SetPosition(0, world);
                lr.SetPosition(1, tip);
            }
        }

        static Vector3 RandomPoint(System.Random rng, SpaceFlightSettings.StarTracerSettings cfg)
        {
            float near = Mathf.Max(1.5f, cfg.spawnNear);
            float depth = Mathf.Max(4f, cfg.spawnDepth);
            float radius = Mathf.Max(0.2f, cfg.spawnRadius);
            return new Vector3(
                ((float)rng.NextDouble() * 2f - 1f) * radius,
                ((float)rng.NextDouble() * 2f - 1f) * radius,
                near + (float)rng.NextDouble() * depth);
        }

        static Material MakeMaterial()
        {
            var shader = Shader.Find("Sprites/Default")
                         ?? Shader.Find("Universal Render Pipeline/Unlit")
                         ?? Shader.Find("Unlit/Color");
            if (shader == null) return null;
            var m = new Material(shader);
            m.name = "Star Tracer (runtime)";
            m.hideFlags = HideFlags.HideAndDontSave;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.white);
            if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
            return m;
        }

        void SetVisible(bool on)
        {
            if (_root != null && _root.gameObject.activeSelf != on)
                _root.gameObject.SetActive(on);
        }

        void ClearPool()
        {
            if (_root != null)
            {
                for (int i = _root.childCount - 1; i >= 0; i--)
                    Destroy(_root.GetChild(i).gameObject);
            }
            _lines = null;
            _local = null;
            _builtCount = 0;
        }

        void OnDestroy()
        {
            ClearPool();
            if (_root != null) Destroy(_root.gameObject);
            if (_mat != null) Destroy(_mat);
        }
    }
}
