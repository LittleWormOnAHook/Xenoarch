using System;
using System.Collections.Generic;
using UnityEngine;

namespace DMI.Xenoarch.World
{
    /// <summary>
    /// Shared ice dressing for frozen worlds (Europa, Enceladus): chunky rugged formations and cracked ice shelves. Placed by
    /// <see cref="EuropaIceDirector"/> under a transient root (never saved). Materials come from the
    /// ambientCG Ice002 / Ice004 textures when the setup script has run; otherwise a procedural URP Lit
    /// fallback is used. Wide ranges are intentional; tick <see cref="useExtremePreset"/> to push counts
    /// and scale without overwriting the default fields.
    /// </summary>
    [CreateAssetMenu(menuName = "Xenoarch/World/Europa Ice Profile")]
    public sealed class EuropaIceProfile : ScriptableObject
    {
        public const string ResourcePath = "World/EuropaIceProfile";
        public const string EuropaBodyId = "body.sol.europa";
        public const string EnceladusBodyId = "body.sol.enceladus";

        [Tooltip("Bodies that receive this ice dressing (default: Europa and Enceladus).")]
        public List<string> bodyIds = new List<string> { EuropaBodyId, EnceladusBodyId };

        [Tooltip("When on, the director uses the Extreme values below instead of the default fields.")]
        public bool useExtremePreset;

        [Header("Chunky formations (default)")]
        [Tooltip("Scattered chunky ice blocks and pressure-ridge pieces.")]
        [Range(0, 2500)] public int formationCount = 96;
        [Tooltip("Linear pressure ridges (each is a short chain of mixed chunks).")]
        [Range(0, 80)] public int ridgeCount = 8;
        [Tooltip("Chunks per pressure ridge (min, max).")]
        public Vector2Int ridgeChunks = new Vector2Int(5, 10);
        [Tooltip("Horizontal size range of a formation (m).")]
        public Vector2 formationScale = new Vector2(2.2f, 6.5f);
        [Tooltip("Share of scattered formations that get a small group around them.")]
        [Range(0f, 1f)] public float clusterShare = 0.32f;
        [Tooltip("Steepest ground a scattered formation may sit on (deg).")]
        [Range(5f, 80f)] public float maxSlope = 28f;

        [Header("Ice shelves (default)")]
        [Tooltip("Broken, cracked ice plates seated on the surface.")]
        [Range(0, 250)] public int shelfCount = 16;
        [Tooltip("Shelf diameter range (m).")]
        public Vector2 shelfScale = new Vector2(11f, 26f);
        [Tooltip("Plate thickness (m) before sinking into the ground.")]
        [Range(0.15f, 8f)] public float shelfThickness = 0.9f;
        [Tooltip("Share of thickness buried so the lip stays walkable.")]
        [Range(0f, 0.9f)] public float shelfSink = 0.55f;
        [Tooltip("Depth of carved crack grooves (m).")]
        [Range(0.02f, 8f)] public float crackDepth = 0.45f;
        [Tooltip("Crack groove half-width (m).")]
        [Range(0.05f, 4f)] public float crackWidth = 0.38f;
        [Tooltip("Steepest ground a shelf may sit on (deg).")]
        [Range(5f, 45f)] public float shelfMaxSlope = 14f;

        [Header("Extreme preset")]
        [Range(0, 2500)] public int extremeFormationCount = 420;
        [Range(0, 80)] public int extremeRidgeCount = 22;
        public Vector2Int extremeRidgeChunks = new Vector2Int(8, 16);
        public Vector2 extremeFormationScale = new Vector2(3.2f, 11f);
        [Range(0, 250)] public int extremeShelfCount = 60;
        public Vector2 extremeShelfScale = new Vector2(16f, 42f);
        [Range(0.15f, 8f)] public float extremeShelfThickness = 1.8f;
        [Range(0f, 0.9f)] public float extremeShelfSink = 0.4f;
        [Range(0.02f, 8f)] public float extremeCrackDepth = 1.55f;
        [Range(0.05f, 4f)] public float extremeCrackWidth = 0.7f;

        [Header("Clearances (m, added to each object's own radius)")]
        public float siteClearance = 10f;
        public float zoneClearance = 14f;
        public float baseClearance = 32f;
        public float cacheClearance = 6f;
        public float nodeClearance = 4f;
        [Tooltip("Half-width of the walking corridor kept clear between the base zone and each site zone.")]
        public float pathHalfWidth = 7f;
        [Tooltip("Gap between ice pieces (scaled down inside clusters and ridges).")]
        public float spacing = 4f;
        [Tooltip("When the body has no surface-map rectangle, inset this far (m) from the terrain edge.")]
        public float edgeMargin = 48f;

        [Header("Materials (ambientCG Ice002 / Ice004; setup script fills these)")]
        public Material formationMaterial;
        public Material shelfMaterial;
        [Tooltip("Multiplies the base colour of the ice materials.")]
        public Color tint = new Color(0.92f, 0.96f, 1f, 1f);

        [Header("LOD / culling")]
        [Range(0.001f, 0.1f)] public float formationCullScreen = 0.012f;
        [Range(0.001f, 0.1f)] public float shelfCullScreen = 0.006f;

        public bool AppliesTo(string bodyId)
        {
            if (string.IsNullOrEmpty(bodyId) || bodyIds == null) return false;
            for (int i = 0; i < bodyIds.Count; i++)
                if (bodyIds[i] == bodyId) return true;
            return false;
        }

        public int FormationCount => useExtremePreset ? extremeFormationCount : formationCount;
        public int RidgeCount => useExtremePreset ? extremeRidgeCount : ridgeCount;
        public Vector2Int RidgeChunks => useExtremePreset ? extremeRidgeChunks : ridgeChunks;
        public Vector2 FormationScale => useExtremePreset ? extremeFormationScale : formationScale;
        public int ShelfCount => useExtremePreset ? extremeShelfCount : shelfCount;
        public Vector2 ShelfScale => useExtremePreset ? extremeShelfScale : shelfScale;
        public float ShelfThickness => useExtremePreset ? extremeShelfThickness : shelfThickness;
        public float ShelfSink => useExtremePreset ? extremeShelfSink : shelfSink;
        public float CrackDepth => useExtremePreset ? extremeCrackDepth : crackDepth;
        public float CrackWidth => useExtremePreset ? extremeCrackWidth : crackWidth;
    }
}
