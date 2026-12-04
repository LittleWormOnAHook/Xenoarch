using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace DMI.Xenoarch.Rendering
{
    /// <summary>
    /// Settings for the glass's own real-time reflection capture (see <see cref="GlassLiveReflection"/>). Lives on
    /// <see cref="XenoarchGlassFX"/>; every default is usable as is.
    /// </summary>
    [Serializable]
    public sealed class GlassLiveReflectionSettings
    {
        [Tooltip("Cabin reflection: live capture of the cabin while the player is aboard (the single double-sided pane, or the inner pane of a two-pane set). Edit mode always uses the gradient.")]
        public bool innerLive = true;
        [Tooltip("Exterior reflection: live capture of the surroundings while the player is on foot outside the ship (the single double-sided pane, or the outer pane of a two-pane set).")]
        public bool outerLive = true;
        [Tooltip("Capture the exterior only when the player is outside (otherwise the gradient is used and the capture camera is released).")]
        public bool outerOnlyWhenOutside = true;
        [Tooltip("Treat the player as outside the ship (testing).")]
        public bool forcePlayerOutside;
        [Tooltip("Treat the player as aboard (testing). Wins over Force Player Outside.")]
        public bool forcePlayerInside;

        [Header("Quality")]
        [Range(32, 512)] public int innerResolution = 128;
        [Range(32, 512)] public int outerResolution = 128;
        [Tooltip("Cube faces rendered per second per capture (time slicing). 30 = a full refresh every 0.2 s, one face per ~2 frames at 60 fps.")]
        [Range(1f, 120f)] public float facesPerSecond = 30f;
        [Tooltip("Seconds a capture stays allocated after it stops being needed (avoids re-creating it when the player steps in and out).")]
        [Min(0f)] public float releaseDelaySeconds = 6f;
        public bool captureShadows;

        [Header("Cabin capture (pane seen from aboard)")]
        public LayerMask innerMask = ~(1 << 5);
        [Tooltip("Capture point = the cockpit helm + this offset (m, world up). No helm found: the inner glass bounds centre.")]
        public Vector3 innerPointOffset = new Vector3(0f, 1.2f, 0f);
        [Min(1f)] public float innerFarClip = 40f;
        [Tooltip("Box projection volume around the cabin, metres, in the ship's axes. Centre is relative to the capture point.")]
        public Vector3 cabinBoxSize = new Vector3(10f, 6f, 16f);
        public Vector3 cabinBoxCenterOffset = Vector3.zero;

        [Header("Exterior capture (pane seen from outside)")]
        public LayerMask outerMask = ~(1 << 5);
        [Tooltip("Capture point = outer glass bounds centre + this offset, in the ship's axes (m).")]
        public Vector3 outerPointOffset = new Vector3(0f, 2f, 4f);
        [Min(10f)] public float outerFarClip = 3000f;
    }

    /// <summary>
    /// The glass's own real-time reflection. It does NOT use a ReflectionProbe, so URP never blends it into other materials
    /// and the scene probes (which caused the dark spots) are not involved. A hidden camera renders one cube face at a
    /// time (time sliced) into a half-float cube RenderTexture; the glass shader samples it with box projection.
    /// The glass itself is hidden during the capture. Driven by <see cref="XenoarchGlassFX"/>.
    /// </summary>
    public sealed class GlassLiveReflection : IDisposable
    {
        sealed class Channel
        {
            public string name;
            public Camera cam;
            public RenderTexture rt;
            public int readyMask;
            public int nextFace;
            public float budget;
            public float idle;
            public bool Ready => readyMask == 63;
        }

        readonly GlassLiveReflectionSettings _s;
        readonly Channel _inner = new Channel { name = "Glass Cabin Capture" };
        readonly Channel _outer = new Channel { name = "Glass Exterior Capture" };

        /// <summary>Live cabin cube (the pane seen from aboard), or null while it is not ready / not wanted (use the gradient).</summary>
        public Texture InnerTexture => _inner.Ready && _innerActive ? _inner.rt : null;
        public Texture OuterTexture => _outer.Ready && _outerActive ? _outer.rt : null;
        public Vector3 InnerProbePos { get; private set; }
        public Vector3 InnerBoxCenter { get; private set; }
        public Vector3 InnerBoxHalf { get; private set; }
        public Matrix4x4 InnerBoxW2L { get; private set; }
        bool _innerActive, _outerActive;

        public GlassLiveReflection(GlassLiveReflectionSettings s) { _s = s; }

        /// <summary>One time-sliced update. Call every frame in Play mode. With one double-sided pane, pass the same bounds for both:
        /// the cabin cube is live while the player is aboard (<paramref name="playerOutside"/> false), the exterior cube while outside.</summary>
        public void Tick(float dt, Transform anchor, Renderer[] glass, Bounds innerBounds, Bounds outerBounds, Vector3? helmPoint, bool playerOutside)
        {
            bool wantInner = _s.innerLive && !playerOutside;
            bool wantOuter = _s.outerLive && (!_s.outerOnlyWhenOutside || playerOutside);
            _innerActive = wantInner; _outerActive = wantOuter;

            if (wantInner)
            {
                Vector3 p = helmPoint.HasValue ? helmPoint.Value + _s.innerPointOffset : innerBounds.center;
                Step(_inner, dt, p, _s.innerResolution, _s.innerMask, _s.innerFarClip, glass);
                var rot = anchor.rotation;   // the box follows the ship
                InnerProbePos = p;
                InnerBoxCenter = p + rot * _s.cabinBoxCenterOffset;
                InnerBoxHalf = _s.cabinBoxSize * 0.5f;
                InnerBoxW2L = Matrix4x4.Rotate(Quaternion.Inverse(rot));
            }
            else Idle(_inner, dt);

            if (wantOuter)
            {
                Vector3 p = outerBounds.center + anchor.rotation * _s.outerPointOffset;
                Step(_outer, dt, p, _s.outerResolution, _s.outerMask, _s.outerFarClip, glass);
            }
            else Idle(_outer, dt);
        }

        void Idle(Channel c, float dt)
        {
            if (c.cam == null && c.rt == null) return;
            c.idle += dt;
            if (c.idle >= _s.releaseDelaySeconds) Release(c);
        }

        void Step(Channel c, float dt, Vector3 point, int res, LayerMask mask, float far, Renderer[] glass)
        {
            c.idle = 0f;
            res = Mathf.Clamp(Mathf.ClosestPowerOfTwo(res), 32, 512);
            if (c.rt != null && c.rt.width != res) Release(c);
            if (c.rt == null)
            {
                c.rt = new RenderTexture(res, res, 16, RenderTextureFormat.ARGBHalf)
                {
                    name = c.name + " Cube",
                    dimension = TextureDimension.Cube,
                    useMipMap = true,
                    autoGenerateMips = true,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Trilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                c.rt.Create();
                c.readyMask = 0; c.nextFace = 0; c.budget = 0f;
            }
            if (c.cam == null)
            {
                var go = new GameObject(c.name) { hideFlags = HideFlags.HideAndDontSave };
                c.cam = go.AddComponent<Camera>();
                c.cam.enabled = false;
                c.cam.cameraType = CameraType.Reflection;
                c.cam.clearFlags = CameraClearFlags.Skybox;
                c.cam.allowHDR = true;
                c.cam.allowMSAA = false;
                c.cam.nearClipPlane = 0.1f;
                var data = go.AddComponent<UniversalAdditionalCameraData>();
                data.renderPostProcessing = false;
                data.antialiasing = AntialiasingMode.None;
                data.requiresColorOption = CameraOverrideOption.Off;
                data.requiresDepthOption = CameraOverrideOption.Off;
            }
            c.cam.cullingMask = mask;
            c.cam.farClipPlane = far;
            c.cam.transform.SetPositionAndRotation(point, Quaternion.identity);
            var cd = c.cam.GetUniversalAdditionalCameraData();
            if (cd != null) cd.renderShadows = _s.captureShadows;

            c.budget += dt * _s.facesPerSecond;
            int faces = Mathf.Min(6, Mathf.FloorToInt(c.budget));
            if (!c.Ready) faces = Mathf.Max(faces, 2);          // first fill: a few faces per frame
            if (faces <= 0) return;
            c.budget = Mathf.Max(0f, c.budget - faces);

            SetHidden(glass, true);
            try
            {
                for (int i = 0; i < faces; i++)
                {
                    c.cam.RenderToCubemap(c.rt, 1 << c.nextFace);
                    c.readyMask |= 1 << c.nextFace;
                    c.nextFace = (c.nextFace + 1) % 6;
                }
            }
            finally { SetHidden(glass, false); }
        }

        static void SetHidden(Renderer[] glass, bool hidden)
        {
            for (int i = 0; i < glass.Length; i++) if (glass[i] != null) glass[i].forceRenderingOff = hidden;
        }

        void Release(Channel c)
        {
            if (c.cam != null) { DestroyObj(c.cam.gameObject); c.cam = null; }
            if (c.rt != null) { c.rt.Release(); DestroyObj(c.rt); c.rt = null; }
            c.readyMask = 0; c.nextFace = 0; c.budget = 0f; c.idle = 0f;
        }

        static void DestroyObj(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o);
        }

        public void Dispose() { Release(_inner); Release(_outer); _innerActive = _outerActive = false; }
    }
}