// PFFoundation Phase 3 (2026-12-15, worktree only): dynamic visual terrain clipping for native PF terrain (deliverable 6).
// Reuses the existing dig-anywhere mask (VX_DigMask.hlsl + VoxelPatchDigLayout rim fields, 9 Dec 2026) instead of a new system:
//  - the PF landscape material (shader "Space Graphics Toolkit/Landscape") gets the generated copy "Xenoarch/Experimental/PF Landscape
//    DigClip" (Resources/PffShaders, generator tools/gen_digclip.ps1; CW shader untouched) at runtime, in memory only, restored on destroy;
//  - voxel ground draws with "Xenoarch/Experimental/PFF Mega Lit DigClip", shown only around altered cells and tucked under the native
//    surface elsewhere, so the two never z-fight;
//  - up to 4 nearest live patches own a 160x160 slot of a 320x320 RG8 atlas. Fields = altered columns, OR'ed with the native hole disc
//    when the site owns an SGT cave (the cave's own shader hole opens that disc, so the voxel ground must show there).
// With no slot active the landscape renders exactly like stock SGT.
using System.Collections.Generic;
using Unity.Collections;
using SpaceGraphicsToolkit.Landscape;
using UnityEngine;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    [DefaultExecutionOrder(9000)]
    public sealed class PffDigClip : MonoBehaviour
    {
        const int Cells = 160, AtlasSize = 2 * Cells, Slots = 4; const float SiteSize = 40f;
        public static PffDigClip I;
        public static string Status = "off";
        public Material PitMaterial { get; private set; } static bool _pitTex;
        public float rimErodeCells = 0.25f, rimBandCells = 0.35f, rimShowDilateCells = 6f, /* XEN-7: was 3. Voxel ground now shows 1.5 m past the 13.5 m cut (was 0.75 m), still tucked under native where native draws, so a native rim triangle that ends past the old show edge is covered. */ rimTuckMeters = 0.04f, rimSkirtMeters = 0f /* C61: was 0.15 */, rimHideMeters = 0f /* C61: was 0.12. The sink and skirt made the voxel ground drop away under the native surface past the cut, opening a slot that grazing rays could pass through to the void past the show rim; now the voxel stays a constant 4 cm under native out to the show rim. */, rimHideRampCells = 1.5f, rimHideMarginCells = 1f;
        // C38: SGT bakes its cave hole from float landscape-local positions (positionH ~5e6 m -> 0.25-0.5 m steps) and a float hole matrix,
        // so its visible edge is jagged and up to ~1 m past the nominal radius. Our exact (double, site-local) cut disc is widened by this
        // margin so the imprecise SGT edge always lies inside it: the visible native edge is then ours, matched by the voxel show/tuck rim.
        public float sgtHoleMargin = 1.25f;
        static readonly int IdAtlas = Shader.PropertyToID("_VX_DigMaskAtlas"), IdMatrices = Shader.PropertyToID("_VX_DigMaskWorldToSite"), IdSlotOn = Shader.PropertyToID("_VX_DigMaskSlotOn"),
            IdParams = Shader.PropertyToID("_VX_DigMaskParams"), IdHeight = Shader.PropertyToID("_VX_DigMaskHeight"), IdRim = Shader.PropertyToID("_VX_DigRim"),
            IdRim2 = Shader.PropertyToID("_VX_DigRim2"), IdRim3 = Shader.PropertyToID("_VX_DigRim3");
        sealed class Slot { public PffSiteManager.Site S; public int Seen = -1; public bool HadCave; public readonly byte[] Cut = new byte[Cells * Cells], Show = new byte[Cells * Cells], Dug = new byte[Cells * Cells]; public int Born = -1; public int PfVer = -1; }
        readonly Slot[] _slots = new Slot[Slots];
        readonly Matrix4x4[] _m = new Matrix4x4[Slots];
        readonly float[] _fa = new float[Cells * Cells], _fb = new float[Cells * Cells]; readonly bool[] _mem = new bool[Cells * Cells];
        NativeArray<byte> _alt, _surf;
        readonly List<(Material m, Shader s, int q)> _swapped = new List<(Material, Shader, int)>();
        Texture2D _atlas, _dugAtlas; byte[] _bytes, _dugBytes; readonly byte[] _tmpCut = new byte[Cells * Cells], _tmpShow = new byte[Cells * Cells];
        public bool pfMaterial = true; public static string PfStatus = "off"; bool _dirty; public double MaxFieldMs; public int FieldBuilds;

        void Awake()
        {
            I = this;
            _bytes = new byte[AtlasSize * AtlasSize * 2];
            _atlas = new Texture2D(AtlasSize, AtlasSize, TextureFormat.RG16, false, true) { name = "PFF dig mask atlas", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            _atlas.SetPixelData(_bytes, 0); _atlas.Apply(false, false);
            _dugBytes = new byte[AtlasSize * AtlasSize * 2];
            _dugAtlas = new Texture2D(AtlasSize, AtlasSize, TextureFormat.RG16, false, true) { name = "PFF dug distance atlas", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            _dugAtlas.SetPixelData(_dugBytes, 0); _dugAtlas.Apply(false, false);
            Shader.SetGlobalTexture("_PffDugAtlas", _dugAtlas); Shader.SetGlobalVector("_PffGround", Vector4.zero);
            _alt = new NativeArray<byte>((Cells + 1) * (Cells + 1), Allocator.Persistent); _surf = new NativeArray<byte>((Cells + 1) * (Cells + 1), Allocator.Persistent); // C25: column grid (cells+1)^2, as VoxelPatch / BuildRimFields expect
            for (int i = 0; i < Slots; i++) { _m[i] = Matrix4x4.identity; _slots[i] = new Slot(); }
            Shader.SetGlobalTexture(IdAtlas, _atlas);
            Shader.SetGlobalVector(IdParams, new Vector4(Cells / SiteSize, Cells, 1f / AtlasSize, 0f));
            Shader.SetGlobalVector(IdHeight, new Vector4(-2f, 400f, 0f, 0f));
            Shader.SetGlobalMatrixArray(IdMatrices, _m);
            Shader.SetGlobalVector(IdSlotOn, Vector4.zero);
            PushRim();
            var pit = Shader.Find("Xenoarch/Experimental/PFF Mega Lit DigClip");
            if (pit != null && pit.isSupported) { var src = Resources.Load<Material>("PffShaders/PffPitGround"); PitMaterial = src != null ? new Material(src) : new Material(pit); PitMaterial.shader = pit; PitMaterial.name = "PFF voxel pit ground (DigClip)"; _pitTex = src != null; } // C27: reuse the hybrid voxel ground look (VoxelPatch_Moon_DigGround: regolith albedo+normal, triplanar 6 m, smoothness 0.12)
            var land = Shader.Find("Xenoarch/Experimental/PF Landscape DigClip");
            int n = 0;
            if (land != null && land.isSupported)
                foreach (var l in FindObjectsByType<SgtSphereLandscape>(FindObjectsInactive.Include))
                {
                    var mat = l.Material; if (mat == null || mat.shader == null || mat.shader.name != "Space Graphics Toolkit/Landscape") continue;
                    bool dup = false; foreach (var e in _swapped) if (e.m == mat) dup = true; if (dup) continue;
                    int q = mat.renderQueue; _swapped.Add((mat, mat.shader, q)); mat.shader = land; mat.renderQueue = q; n++;
                }
            Status = "landscape_shader=" + (land == null ? "MISSING" : land.isSupported ? "ok" : "unsupported") + " swapped=" + n + " pit_shader=" + (PitMaterial != null ? "ok" : "MISSING") + " pit_textures=" + (_pitTex ? "ok" : "MISSING");
            Debug.Log("[PFF digclip] " + Status);
        }

        void OnDestroy()
        {
            foreach (var e in _swapped) if (e.m != null) { e.m.shader = e.s; e.m.renderQueue = e.q; }
            _swapped.Clear(); Shader.SetGlobalVector(IdSlotOn, Vector4.zero);
            if (_alt.IsCreated) _alt.Dispose(); if (_surf.IsCreated) _surf.Dispose();
            if (_atlas != null) Destroy(_atlas); if (_dugAtlas != null) Destroy(_dugAtlas); Shader.SetGlobalVector("_PffGround", Vector4.zero); if (PitMaterial != null) Destroy(PitMaterial);
            if (I == this) I = null;
        }

        void PushRim()
        {
            Shader.SetGlobalVector(IdRim, new Vector4(rimErodeCells, Mathf.Max(0.1f, rimBandCells), Mathf.Max(1f, rimShowDilateCells), VoxelPatch.VoxelPatchDigLayout.RimFieldRangeCells));
            Shader.SetGlobalVector(IdRim2, new Vector4(rimTuckMeters, rimSkirtMeters, 1f, 0f));
            Shader.SetGlobalVector(IdRim3, new Vector4(rimHideMeters, Mathf.Max(0.5f, rimHideRampCells), Mathf.Max(0f, rimHideMarginCells), 0f));
        }

        static bool Live(PffSiteManager.Site s) => s != null && s.Vox != null && s.Vox.Patch != null && s.Vox.Root != null && s.Vox.S == PffVoxelSite.State.Ready;

        void LateUpdate()
        {
            var M = PffSiteManager.I; var on = Vector4.zero;
            // drop dead slots
            for (int i = 0; i < Slots; i++) if (_slots[i].S != null && !Live(_slots[i].S)) { _slots[i].S = null; _slots[i].Seen = -1; Clear(i); }
            if (M != null && PffNav.Cam != null)
            {
                // C62: the 4 slots go to the live sites nearest the camera. Before, slots were first-come and never handed back while a site stayed
                // live, so a 5th live dig spot never got one: the voxel shader discards ground with no slot, so its pit ground vanished while its SGT
                // hole stayed open (ocean through a jagged hole). Now a nearer unslotted site takes the farthest slot (10 m hysteresis, no flicker).
                Vector3 cp = PffNav.Cam.position;
                for (int pass = 0; pass < 2; pass++)
                {
                    var list = pass == 0 ? M.DigSpots : M.Sites;
                    foreach (var s in list)
                    {
                        if (!Live(s) || Has(s)) continue;
                        int free = -1; for (int i = 0; i < Slots; i++) if (_slots[i].S == null) { free = i; break; }
                        if (free < 0)
                        {
                            float worst = -1f; for (int i = 0; i < Slots; i++) { float d = (SiteCentre(_slots[i].S) - cp).sqrMagnitude; if (d > worst) { worst = d; free = i; } }
                            float dn = (SiteCentre(s) - cp).magnitude + 10f; if (free < 0 || dn * dn >= worst) continue;
                            _slots[free].S = null; Clear(free);
                        }
                        _slots[free].S = s; _slots[free].Seen = -1; _slots[free].HadCave = false;
                    }
                }
            }
            for (int i = 0; i < Slots; i++)
            {
                var sl = _slots[i]; if (sl.S == null) continue;
                var p = sl.S.Vox.Patch; bool cave = sl.S.Cave != null;
                if (cave && p.RenderOnlyEditedChunks) p.RenderOnlyEditedChunks = false; // the cave's shader hole opens the whole disc: draw the pit ground there
                int ver = p.TracksAlteredColumns ? p.AlteredColumnsVersion : 0;
                if (ver != sl.Seen || cave != sl.HadCave)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    if (sl.Born < 0) sl.Born = Time.frameCount;
                    sl.Seen = ver; sl.HadCave = cave; BuildFields(sl); CopyToAtlas(i, sl);
                    double ms = sw.Elapsed.TotalMilliseconds; if (ms > MaxFieldMs) MaxFieldMs = ms; FieldBuilds++;
                }
                _m[i] = sl.S.Vox.Root.worldToLocalMatrix; on[i] = 1f;
            }
            // C43 Planet Forge surface on the undug voxel ground: PF's own material inputs (published as globals) + per-slot planet coordinates
            bool pf = pfMaterial && !PffArgs.Has("nopf") && PffPfSurface.Update(PffNav.Land); PfStatus = PffPfSurface.Status;
            if (pf)
                for (int i = 0; i < Slots; i++)
                {
                    var sl = _slots[i]; if (sl.S == null || sl.Born < 0) continue;
                    if (sl.PfVer != PffPfSurface.Version) { PffPfSurface.PublishSlot(i, sl.S.Vox); sl.PfVer = PffPfSurface.Version; }
                }
            PffPfSurface.Push();
            Shader.SetGlobalVector("_PffGround", pf ? new Vector4(1f, 1f, 3f, 0f) /* C52b: was (1, 2, 6) */ : Vector4.zero);
            if (_dirty) { _atlas.SetPixelData(_bytes, 0); _atlas.Apply(false, false); _dugAtlas.SetPixelData(_dugBytes, 0); _dugAtlas.Apply(false, false); _dirty = false; }
            Shader.SetGlobalMatrixArray(IdMatrices, _m);
            Shader.SetGlobalVector(IdSlotOn, on);
            PushRim();
        }

        static Vector3 SiteCentre(PffSiteManager.Site s) => s.Vox.Root.TransformPoint(new Vector3(SiteSize * 0.5f, 0f, SiteSize * 0.5f)); // C62
        bool Has(PffSiteManager.Site s) { for (int i = 0; i < Slots; i++) if (_slots[i].S == s) return true; return false; }

        void BuildFields(Slot sl)
        {
            var p = sl.S.Vox.Patch;
            if (p.TracksAlteredColumns) { var a = p.AlteredColumns; for (int k = 0; k < _alt.Length && k < a.Length; k++) _alt[k] = a[k]; }
            else for (int k = 0; k < _alt.Length; k++) _alt[k] = 0;
            // C25: cut follows the surface-changed columns and show follows the altered columns (same rule as the moon dig field)
            if (p.TracksAlteredColumns) { var sc = p.SurfaceChangedColumns; for (int k = 0; k < _surf.Length && k < sc.Length; k++) _surf[k] = sc[k]; } else for (int k = 0; k < _surf.Length; k++) _surf[k] = 0;
            VoxelPatch.VoxelPatchDigLayout.BuildRimFields(_alt.AsReadOnly(), _surf.AsReadOnly(), Cells, Cells, sl.Dug, _tmpShow, _fa, _fb, _mem); // C52a: dug = CUT field (cells whose ground really moved, the edge the original rim shows strata to), not every altered-voxel column; before the hole disc is added
            if (sl.HadCave)
            {
                // the native hole disc (centre = cave position in patch space, radius = site hole radius + 0.25 m)
                var c = PffSiteManager.HoleCentrePatch(sl.S); // C36: SGT's exact double anchor (the cave transform is up to ~0.5 m off at planet scale)
                float r = sl.S.Def.holeRadius + 0.25f + Mathf.Max(0f, sgtHoleMargin), cpm = Cells / SiteSize;
                for (int j = 0; j <= Cells; j++) for (int q = 0; q <= Cells; q++) // C25: rasterise on the column points
                {
                    float x = q / cpm - c.x, z = j / cpm - c.z;
                    if (x * x + z * z <= r * r) { _alt[j * (Cells + 1) + q] = 1; _surf[j * (Cells + 1) + q] = 1; }
                }
            }
            VoxelPatch.VoxelPatchDigLayout.BuildRimFields(_alt.AsReadOnly(), _surf.AsReadOnly(), Cells, Cells, sl.Cut, sl.Show, _fa, _fb, _mem);
        }

        void CopyToAtlas(int slot, Slot sl)
        {
            int ox = (slot & 1) * Cells, oy = (slot >> 1) * Cells;
            for (int j = 0; j < Cells; j++) { int row = ((oy + j) * AtlasSize + ox) * 2, src = j * Cells; for (int q = 0; q < Cells; q++) { _bytes[row + q * 2] = sl.Cut[src + q]; _bytes[row + q * 2 + 1] = sl.Show[src + q]; _dugBytes[row + q * 2] = sl.Dug[src + q]; } }
            _dirty = true;
        }

        void Clear(int slot)
        {
            int ox = (slot & 1) * Cells, oy = (slot >> 1) * Cells;
            for (int j = 0; j < Cells; j++) { System.Array.Clear(_bytes, ((oy + j) * AtlasSize + ox) * 2, Cells * 2); System.Array.Clear(_dugBytes, ((oy + j) * AtlasSize + ox) * 2, Cells * 2); }
            _slots[slot].Born = -1; _slots[slot].PfVer = -1; PffPfSurface.ClearSlot(slot);
            _dirty = true;
        }
    }
}



