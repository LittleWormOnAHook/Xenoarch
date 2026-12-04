using System.Collections.Generic;
using DMI.Xenoarch.Galaxy;
using UnityEngine;

namespace DMI.Xenoarch.SpaceFlight
{
    /// <summary>
    /// Builds a planetary ring system on a space body from a <see cref="RingSystemDefinition"/>: the banded ring mesh and
    /// its radial profile texture, the soft ring-shadow shell on the planet, and the streamed debris field. Everything is
    /// a child of the body's <see cref="SpaceAnchor"/> (so it follows the floating origin and the impostor scaling) and
    /// lies in the planet's equatorial plane. Called once from <see cref="SpaceSystemBuilder"/>; works for any body that
    /// has a ring definition (authored Resources/Rings/&lt;bodyId&gt; or the built-in Saturn default).
    /// </summary>
    public static class PlanetRingBuilder
    {
        const int RingSegments = 360;

        public static GameObject TryAttach(SpaceAnchor anchor, CelestialBodyDefinition body, OrbitViewDefinition orbitView, SpaceFlightSettings s, int layer)
        {
            if (anchor == null || body == null) return null;
            var def = RingSystemDefinition.Resolve(body);
            if (def == null) return null;

            var ringSh = Shader.Find("Xenoarch/Space/PlanetRing");
            var shadowSh = Shader.Find("Xenoarch/Space/PlanetRingShadow");
            if (ringSh == null)
            {
                Debug.LogWarning("[Rings] Shader Xenoarch/Space/PlanetRing not found; " + body.displayName + " keeps no rings.");
                return null;
            }

            float R = anchor.radius;
            float inner = def.innerRadii * R, outer = def.outerRadii * R;
            float tilt = def.useOrbitViewTilt && orbitView != null ? orbitView.tiltDeg : def.tiltDeg;
            uint lit = (uint)SpaceSystemBuilder.SpaceLitRenderingLayer;

            var go = new GameObject("Rings");
            go.layer = layer;
            go.transform.SetParent(anchor.transform, false);
            go.transform.localRotation = Quaternion.Euler(0f, 0f, tilt);

            var profile = BakeProfile(def, out float[] density);

            var ringMat = new Material(ringSh) { name = "PlanetRing (runtime)", hideFlags = HideFlags.HideAndDontSave };
            ringMat.SetTexture("_RingTex", profile);
            ringMat.SetFloat("_PlanetRadius", R);
            ringMat.SetFloat("_InnerRadius", inner);
            ringMat.SetFloat("_OuterRadius", outer);
            ringMat.SetFloat("_Exposure", def.exposure);
            ringMat.SetFloat("_Transmit", def.transmitted);
            ringMat.SetFloat("_Scatter", def.forwardScatter);
            ringMat.SetFloat("_ScatterG", def.scatterG);
            ringMat.SetFloat("_Ambient", def.ambient);
            ringMat.SetFloat("_ShadowSoft", def.shadowSoftness);
            go.AddComponent<MeshFilter>().sharedMesh = BuildRingMesh(inner, outer);
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = ringMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.renderingLayerMask |= lit;

            if (shadowSh != null && def.ringShadowOnPlanet > 0f)
            {
                var shell = new GameObject("Ring Shadow");
                shell.layer = layer;
                shell.transform.SetParent(go.transform, false);
                shell.transform.localScale = Vector3.one * (R * 2f * 1.004f);
                int res = s != null && s.planetMesh != null ? s.planetMesh.resolution : 72;
                shell.AddComponent<MeshFilter>().sharedMesh = SpacePlanetMesh.Get(res);
                var shadowMat = new Material(shadowSh) { name = "PlanetRingShadow (runtime)", hideFlags = HideFlags.HideAndDontSave };
                shadowMat.SetTexture("_RingTex", profile);
                shadowMat.SetFloat("_PlanetRadius", R);
                shadowMat.SetFloat("_InnerRadius", inner);
                shadowMat.SetFloat("_OuterRadius", outer);
                shadowMat.SetFloat("_Strength", def.ringShadowOnPlanet);
                var smr = shell.AddComponent<MeshRenderer>();
                smr.sharedMaterial = shadowMat;
                smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                smr.receiveShadows = false;
                smr.renderingLayerMask |= lit;
            }

            if (def.debris)
            {
                // Reference impostor factor in the ring: debris is authored in "as seen from the ship" metres, ring-local = / kRef.
                float kRef = 1f;
                if (anchor.impostor && s != null)
                    SpaceFlightMath.ImpostorPlacement(new SpaceVector3d(0, 0, 0.5 * (inner + outer)), s.scale.impostorDistance, out _, out kRef);
                var deb = go.AddComponent<PlanetRingDebris>();
                deb.Init(def, R, inner, outer, Mathf.Max(1e-5f, kRef), layer, density);
            }
            return go;
        }

        // ---------------------------------------------------------------- ring mesh

        static Mesh BuildRingMesh(float inner, float outer)
        {
            var verts = new Vector3[(RingSegments + 1) * 2];
            var uvs = new Vector2[verts.Length];
            var tris = new int[RingSegments * 6];
            for (int i = 0; i <= RingSegments; i++)
            {
                float a = i / (float)RingSegments * Mathf.PI * 2f;
                float c = Mathf.Cos(a), sn = Mathf.Sin(a);
                verts[i * 2] = new Vector3(c * inner, 0f, sn * inner);
                verts[i * 2 + 1] = new Vector3(c * outer, 0f, sn * outer);
                uvs[i * 2] = new Vector2(0f, i / (float)RingSegments);
                uvs[i * 2 + 1] = new Vector2(1f, i / (float)RingSegments);
                if (i == RingSegments) break;
                int k = i * 6, v = i * 2;
                tris[k] = v; tris[k + 1] = v + 1; tris[k + 2] = v + 2;
                tris[k + 3] = v + 2; tris[k + 4] = v + 1; tris[k + 5] = v + 3;
            }
            var m = new Mesh { name = "PlanetRing", hideFlags = HideFlags.HideAndDontSave };
            m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt16;
            m.vertices = verts; m.uv = uvs; m.triangles = tris;
            m.RecalculateBounds();
            return m;
        }

        // ---------------------------------------------------------------- radial profile

        static float Smooth(float e0, float e1, float x)
        {
            if (e1 <= e0) return x >= e0 ? 1f : 0f;
            float t = Mathf.Clamp01((x - e0) / (e1 - e0));
            return t * t * (3f - 2f * t);
        }

        static float Hash(int n)
        {
            unchecked { uint h = (uint)n * 747796405u + 2891336453u; h = ((h >> (int)((h >> 28) + 4u)) ^ h) * 277803737u; h = (h >> 22) ^ h; return (h & 0xFFFFFF) / 16777215f; }
        }

        static float VNoise(float x, int seed)
        {
            int i = Mathf.FloorToInt(x); float f = x - i; f = f * f * (3f - 2f * f);
            return Mathf.Lerp(Hash(i * 31 + seed), Hash((i + 1) * 31 + seed), f);
        }

        /// <summary>1D texture: rgb = albedo, a = opacity over [innerRadii, outerRadii]; also returns the opacity as floats (debris density).</summary>
        static Texture2D BakeProfile(RingSystemDefinition def, out float[] density)
        {
            int w = Mathf.Clamp(def.profileResolution, 128, 2048);
            var px = new Color32[w];
            density = new float[w];
            var bands = def.bands;
            for (int i = 0; i < w; i++)
            {
                float u = (i + 0.5f) / w;
                float rr = Mathf.Lerp(def.innerRadii, def.outerRadii, u);
                float op = 0f;
                Color col = bands != null && bands.Count > 0 ? bands[0].color : Color.gray;
                if (bands != null)
                    for (int b = 0; b < bands.Count; b++)
                    {
                        var bd = bands[b];
                        float f = Mathf.Max(1e-5f, bd.feather);
                        float wgt = Smooth(bd.startRadii - f, bd.startRadii + f, rr) * (1f - Smooth(bd.endRadii - f, bd.endRadii + f, rr));
                        op = Mathf.Lerp(op, bd.opacity, wgt);
                        col = Color.Lerp(col, bd.color, wgt);
                    }
                float n = VNoise(u * 60f, def.seed) * 0.5f + VNoise(u * 210f, def.seed + 7) * 0.3f + VNoise(u * 700f, def.seed + 13) * 0.2f - 0.5f;
                op = Mathf.Clamp01(op * (1f + n * 2f * def.ringletNoise));
                col *= 1f + n * 0.5f;
                density[i] = op;
                px[i] = new Color32((byte)Mathf.Clamp(col.r * 255f, 0, 255), (byte)Mathf.Clamp(col.g * 255f, 0, 255), (byte)Mathf.Clamp(col.b * 255f, 0, 255), (byte)Mathf.Clamp(op * 255f, 0, 255));
            }
            var tex = new Texture2D(w, 1, TextureFormat.RGBA32, false, true)
            {
                name = "PlanetRingProfile", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave
            };
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }
    }
}