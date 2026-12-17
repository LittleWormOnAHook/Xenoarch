using DMI.Xenoarch.Galaxy;
using UnityEditor;
using UnityEngine;

namespace DMI.Xenoarch.Studio.EditorTools
{
    /// <summary>
    /// DEPRECATED (2026-12-14, Anthony t37u: merge everything into the Xenoarch Studio). Every control now lives in
    /// Xenoarch Studio / Planets &amp; Terrain (Terrain, Materials &amp; Textures, Water, Save &amp; Publish). This window is kept
    /// until parity is confirmed; it draws the same shared drawers (<see cref="PlanetStudioDrawers"/>), so both stay in sync
    /// and the live-value auto-save is unchanged. Original: _AgentBackups/zeno3_studio_merge_20261214/orig/PlanetMoonStudioWindow.cs.
    /// </summary>
    public sealed class PlanetMoonStudioWindow : EditorWindow
    {
        [SerializeField] Vector2 scroll;
        [SerializeField] bool terrainFold = true, materialsFold = true, waterFold, publishFold;

        [MenuItem("Tools/Planet and Moon Studio (moved to Xenoarch Studio)", priority = 2001)]
        [MenuItem("Xenoarch/Planet and Moon Studio (moved to Xenoarch Studio)", priority = 1)]
        public static void Open()
        {
            var window = GetWindow<PlanetMoonStudioWindow>();
            window.titleContent = new GUIContent("Planet and Moon Studio");
            window.minSize = new Vector2(650, 460);
            window.Show();
        }

        void OnInspectorUpdate() { if (Application.isPlaying) Repaint(); }

        void OnGUI()
        {
            EditorGUILayout.LabelField("PLANET AND MOON STUDIO (DEPRECATED)", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Everything here has moved to Xenoarch Studio > Planets & Terrain. This window shows the same controls and saves the same way until it is retired.", MessageType.Warning);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Open Terrain")) XenoarchStudioWindow.OpenTab(PlanetStudioTabs.Terrain);
            if (GUILayout.Button("Materials & Textures")) XenoarchStudioWindow.OpenTab(PlanetStudioTabs.Materials);
            if (GUILayout.Button("Water")) XenoarchStudioWindow.OpenTab(PlanetStudioTabs.Water);
            if (GUILayout.Button("Save & Publish")) XenoarchStudioWindow.OpenTab(PlanetStudioTabs.Publish);
            EditorGUILayout.EndHorizontal();
            scroll = EditorGUILayout.BeginScrollView(scroll);
            terrainFold = EditorGUILayout.Foldout(terrainFold, "Terrain", true);
            if (terrainFold) PlanetStudioDrawers.DrawTerrainTab();
            materialsFold = EditorGUILayout.Foldout(materialsFold, "Materials and textures (Proto live)", true);
            if (materialsFold) PlanetStudioDrawers.DrawMaterialsTab();
            waterFold = EditorGUILayout.Foldout(waterFold, "Water", true);
            if (waterFold) PlanetStudioDrawers.DrawWaterTab();
            publishFold = EditorGUILayout.Foldout(publishFold, "Save and publish", true);
            if (publishFold) PlanetStudioDrawers.DrawPublishTab();
            EditorGUILayout.EndScrollView();
        }
    }
}
