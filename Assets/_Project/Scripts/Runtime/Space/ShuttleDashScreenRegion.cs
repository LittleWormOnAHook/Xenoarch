using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// One of the four Mark_2 dash glasses. In edit mode ([ExecuteAlways]) it crops the shared
    /// ShuttleDash_Atlas material to this screen's region via a MaterialPropertyBlock (never saved).
    /// ShuttleDashDisplays uses the same component at runtime for region, brightness, and ST.
    ///
    /// Left and right are from the cockpit (pilot facing the nose at -Z): P_Panel_Screen_02 is
    /// lower-left (PROCEDURES), P_Panel_Screen_03 is lower-right (IDENT). Local +X is the pilot's left.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MeshRenderer))]
    public sealed class ShuttleDashScreenRegion : MonoBehaviour
    {
        public const int AtlasW = 3072;
        public const int AtlasH = 1920;
        public const string AtlasMatName = "ShuttleDash_Atlas";

        public enum Kind
        {
            Live = 0,          // Screen_main, upper center, 1576x960 at (0, 960)
            Ident = 1,         // lower right from the cockpit, 1432x960 at (1576, 960)
            Systems = 2,       // lower center, 1497x960 at (0, 0)
            Procedures = 3     // lower left from the cockpit, 1432x960 at (1576, 0)
        }

        // Pixel rects, y = 0 at the bottom (Unity / UV).
        public static readonly RectInt LiveRect = new RectInt(0, 960, 1576, 960);
        public static readonly RectInt IdentRect = new RectInt(1576, 960, 1432, 960);
        public static readonly RectInt SystemsRect = new RectInt(0, 0, 1497, 960);
        public static readonly RectInt ProceduresRect = new RectInt(1576, 0, 1432, 960);

        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        static readonly int BaseMapStId = Shader.PropertyToID("_BaseMap_ST");
        static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        static readonly int EmissionMapStId = Shader.PropertyToID("_EmissionMap_ST");
        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int EmissionIntensityId = Shader.PropertyToID("_XEmissionIntensity");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        static readonly int MainTexStId = Shader.PropertyToID("_MainTex_ST");

        [Tooltip("Which quarter of ShuttleDash_Atlas this glass shows. Left/right are from the cockpit, not the model's +X.")]
        public Kind region = Kind.Live;
        [Tooltip("Brightness multiplier on top of the shared atlas material (base colour and emission).")]
        [Range(0f, 3f)] public float brightness = 1f;

        public RectInt PixelRect => RectFor(region);

        public static RectInt RectFor(Kind k)
        {
            switch (k)
            {
                case Kind.Ident: return IdentRect;
                case Kind.Systems: return SystemsRect;
                case Kind.Procedures: return ProceduresRect;
                default: return LiveRect;
            }
        }

        /// <summary>_BaseMap_ST mapping the mesh UV box onto this atlas region, including UV-bounds and flip.</summary>
        public Vector4 ComputeSt()
        {
            var mf = GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : null;
            DeriveUvOrientation(mesh, transform, ViewerHint(transform), out bool flipU, out bool flipV);
            return RegionSt(PixelRect, mesh, flipU, flipV);
        }

        public static Vector4 RegionSt(RectInt px, Mesh mesh, bool flipU, bool flipV)
        {
            float u0 = 0f, u1 = 1f, v0 = 0f, v1 = 1f;
            if (mesh != null && mesh.isReadable && mesh.vertexCount >= 3)
            {
                var uvs = mesh.uv;
                if (uvs != null && uvs.Length > 0)
                {
                    u0 = v0 = float.MaxValue; u1 = v1 = float.MinValue;
                    for (int i = 0; i < uvs.Length; i++)
                    {
                        if (uvs[i].x < u0) u0 = uvs[i].x; if (uvs[i].x > u1) u1 = uvs[i].x;
                        if (uvs[i].y < v0) v0 = uvs[i].y; if (uvs[i].y > v1) v1 = uvs[i].y;
                    }
                    if (u1 - u0 < 1e-4f) { u0 = 0f; u1 = 1f; }
                    if (v1 - v0 < 1e-4f) { v0 = 0f; v1 = 1f; }
                }
            }
            float rw = px.width / (float)AtlasW, rh = px.height / (float)AtlasH;
            float sx = rw / (u1 - u0) * (flipU ? -1f : 1f), sy = rh / (v1 - v0) * (flipV ? -1f : 1f);
            float ox = (flipU ? (px.x + px.width) / (float)AtlasW : px.x / (float)AtlasW) - sx * u0;
            float oy = (flipV ? (px.y + px.height) / (float)AtlasH : px.y / (float)AtlasH) - sy * v0;
            return new Vector4(sx, sy, ox, oy);
        }

        /// <summary>Apply the atlas region to this renderer. Texture defaults to the shared material (edit-mode preview); pass a runtime atlas RT from ShuttleDashDisplays.</summary>
        public void ApplyBlock(Texture atlas = null, Material mat = null)
        {
            var r = GetComponent<MeshRenderer>();
            if (r == null) return;
            mat = mat != null ? mat : r.sharedMaterial;
            if (mat == null || !IsAtlasMaterial(mat)) return;
            if (atlas == null)
                atlas = mat.HasProperty(BaseMapId) ? mat.GetTexture(BaseMapId) : null;
            if (atlas == null) return;

            var st = ComputeSt();
            float b = Mathf.Max(0f, brightness);
            var block = new MaterialPropertyBlock();
            r.GetPropertyBlock(block, 0);
            block.SetTexture(BaseMapId, atlas);
            block.SetVector(BaseMapStId, st);
            if (mat.HasProperty(MainTexId))
            {
                block.SetTexture(MainTexId, atlas);
                block.SetVector(MainTexStId, st);
            }
            if (mat.HasProperty(EmissionMapId))
            {
                block.SetTexture(EmissionMapId, atlas);
                block.SetVector(EmissionMapStId, st);
            }
            if (mat.HasProperty(BaseColorId))
            {
                Color c = mat.GetColor(BaseColorId);
                c.r *= b; c.g *= b; c.b *= b;
                block.SetColor(BaseColorId, c);
            }
            if (mat.HasProperty(EmissionColorId))
            {
                Color c = mat.GetColor(EmissionColorId);
                c.r *= b; c.g *= b; c.b *= b;
                block.SetColor(EmissionColorId, c);
            }
            if (mat.HasProperty(EmissionIntensityId))
                block.SetFloat(EmissionIntensityId, mat.GetFloat(EmissionIntensityId) * b);
            r.SetPropertyBlock(block, 0);
        }

        public void ClearBlock()
        {
            var r = GetComponent<MeshRenderer>();
            if (r != null) r.SetPropertyBlock(null, 0);
        }

        public static bool IsAtlasMaterial(Material m) =>
            m != null && !string.IsNullOrEmpty(m.name) && m.name.StartsWith(AtlasMatName);

        public static Kind KindFromCockpitPanel(Transform t)
        {
            if (t == null) return Kind.Live;
            if (t.name.Equals("Screen_Main", System.StringComparison.OrdinalIgnoreCase)) return Kind.Live;
            for (var p = t; p != null; p = p.parent)
            {
                // Pilot faces the nose (-Z): local +X is the pilot's left.
                if (p.name == "P_Panel_Screen_02") return Kind.Procedures; // lower left
                if (p.name == "P_Panel_Screen_03") return Kind.Ident;      // lower right
                if (p.name == "P_Panel_Screen_01") return Kind.Systems;    // lower center
                if (p.name == "P_Panel_Screen_04") return Kind.Live;
            }
            return Kind.Live;
        }

        static Transform CockpitFrame(Transform screen)
        {
            var displays = screen.GetComponentInParent<ShuttleDashDisplays>();
            return displays != null ? displays.transform : screen.root;
        }

        static Vector3 ViewerHint(Transform screen) =>
            screen.position + screen.TransformDirection(Vector3.back) + CockpitFrame(screen).up * 0.2f;

        // Same derivation as ShuttleDashDisplays / RoverDisplays.
        static void DeriveUvOrientation(Mesh mesh, Transform t, Vector3 viewFrom, out bool flipU, out bool flipV)
        {
            flipU = false;
            flipV = false;
            if (mesh == null || t == null || !mesh.isReadable || mesh.vertexCount < 3) return;
            var verts = mesh.vertices;
            var uvs = mesh.uv;
            var tris = mesh.triangles;
            if (uvs == null || uvs.Length < verts.Length || tris == null || tris.Length < 3) return;

            Vector3 n = Vector3.zero, c = Vector3.zero;
            float areaSum = 0f;
            for (int i = 0; i < tris.Length; i += 3)
            {
                Vector3 a = t.TransformPoint(verts[tris[i]]);
                Vector3 b = t.TransformPoint(verts[tris[i + 1]]);
                Vector3 d = t.TransformPoint(verts[tris[i + 2]]);
                Vector3 cr = Vector3.Cross(b - a, d - a);
                float area = cr.magnitude;
                if (area < 1e-12f) continue;
                n += cr;
                c += (a + b + d) * (area / 3f);
                areaSum += area;
            }
            if (areaSum < 1e-12f) return;
            c /= areaSum;
            n.Normalize();
            if (Vector3.Dot(n, viewFrom - c) < 0f) n = -n;

            Vector3 upHint = CockpitFrame(t).up;
            Vector3 up = Vector3.ProjectOnPlane(upHint, n);
            if (up.sqrMagnitude < 1e-6f) up = Vector3.ProjectOnPlane(CockpitFrame(t).forward, n);
            if (up.sqrMagnitude < 1e-6f) return;
            up.Normalize();
            Vector3 right = Vector3.Cross(n, up);
            if (right.sqrMagnitude < 1e-6f) return;
            right.Normalize();

            float sumS = 0f, sumT = 0f, sumU = 0f, sumV = 0f, sumSU = 0f, sumTV = 0f;
            int count = 0;
            for (int i = 0; i < verts.Length && i < uvs.Length; i++)
            {
                Vector3 w = t.TransformPoint(verts[i]);
                float s = Vector3.Dot(w - c, right);
                float vt = Vector3.Dot(w - c, up);
                float u = uvs[i].x, v = uvs[i].y;
                sumS += s; sumT += vt; sumU += u; sumV += v;
                sumSU += s * u; sumTV += vt * v;
                count++;
            }
            if (count < 2) return;
            float inv = 1f / count;
            flipU = (sumSU * inv - (sumS * inv) * (sumU * inv)) < 0f;
            flipV = (sumTV * inv - (sumT * inv) * (sumV * inv)) < 0f;
        }

#if UNITY_EDITOR
        void OnEnable() { if (!Application.isPlaying) ApplyBlock(); }
        void OnValidate() { if (!Application.isPlaying && isActiveAndEnabled) ApplyBlock(); }
        void OnDisable() { if (!Application.isPlaying) ClearBlock(); }
#endif
    }
}
