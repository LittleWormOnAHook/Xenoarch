using System.IO;
using UnityEditor;

namespace DMI.Xenoarch.EditorTools
{
    /// <summary>
    /// One-shot: the first time these scripts compile in a project without the Bootstrap scene, run the Phase 1A setup
    /// (additive scene creation; the open scene is untouched) and the smoke check. Afterwards it does nothing; use the
    /// Xenoarch menu to rerun. Delete Library/XenoarchFirstRun.done to allow it again.
    /// </summary>
    [InitializeOnLoad]
    static class XenoarchFirstRun
    {
        const string Marker = "Library/XenoarchFirstRun.done";
        /// <summary>Create this (empty) file to have the smoke check run once after the next script reload (tooling/CI hook).</summary>
        const string SmokeTrigger = "Temp/xenoarch_smoke.trigger";
        const string SystemsTrigger = "Temp/xenoarch_systems.trigger";

        /// <summary>Create this (empty) file to re-run "Create Foundation Assets" (idempotent) after the next script reload.</summary>
        const string AssetsTrigger = "Temp/xenoarch_assets.trigger";

        /// <summary>Create this (empty) file to build the first-person player and swap it into the scenes after the next reload.</summary>
        const string PlayerTrigger = "Temp/xenoarch_player.trigger";

        /// <summary>Create this (empty) file to convert Assets/_Creepy_Cat materials to URP after the next reload.</summary>
        const string ConvertTrigger = "Temp/xenoarch_convert.trigger";

        /// <summary>Create this (empty) file to add the Kade body + hand slots to XA_Player (prefab only, no scenes) after the next reload.</summary>
        const string BodyTrigger = "Temp/xenoarch_body.trigger";
        /// <summary>Phase 1B data assets (no scenes).</summary>
        const string Phase1BTrigger = "Temp/xenoarch_1b.trigger";
        /// <summary>Additive Ship_Starter pass (only runs if Ship_Starter is the open, saved scene).</summary>
        const string ShipTrigger = "Temp/xenoarch_ship1b.trigger";
        const string PolishTrigger = "Temp/xenoarch_polish.trigger";
        const string Phase1CTrigger = "Temp/xenoarch_1c.trigger";

        static XenoarchFirstRun() => EditorApplication.delayCall += TryRun;

        internal static void TryRun()
        {
            if (File.Exists(AssetsTrigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(AssetsTrigger);
                XenoarchSetup.CreateFoundationAssets();
            }
            if (File.Exists(ConvertTrigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(ConvertTrigger);
                Art.VendorMaterialConverter.ConvertCreepyCat();
            }
            if (File.Exists(PlayerTrigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(PlayerTrigger);
                XenoarchPlayerBuilder.BuildAll();
            }
            if (File.Exists(BodyTrigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(BodyTrigger);
                XenoarchBodyBuilder.BuildBodyAndHands();
            }
            if (File.Exists(Phase1BTrigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(Phase1BTrigger);
                XenoarchPhase1BSetup.CreateAll();
            }
            if (File.Exists(ShipTrigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(ShipTrigger);
                XenoarchShipSceneBuilder.Run();
            }
            if (File.Exists(PolishTrigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(PolishTrigger);
                XenoarchPolishPass.Run();
            }
            if (File.Exists(Phase1CTrigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(Phase1CTrigger);
                XenoarchPhase1CSetup.CreateAll();
            }
            if (File.Exists(XenoarchProbe.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(XenoarchProbe.Trigger);
                XenoarchProbe.Run();
            }
            if (File.Exists(SystemsTrigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(SystemsTrigger);
                XenoarchMapsSetup.EnsureSystems();
            }
            if (File.Exists(XenoarchTerrainSurface.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(XenoarchTerrainSurface.Trigger);
                XenoarchTerrainSurface.Run();
            }
            if (File.Exists(XenoarchLandingZonesBuilder.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                string arg = File.ReadAllText(XenoarchLandingZonesBuilder.Trigger).Trim();
                File.Delete(XenoarchLandingZonesBuilder.Trigger);
                var allow = arg.StartsWith("allow-dirty:") ? new System.Collections.Generic.HashSet<string>(arg.Substring(12).Split(',')) : null;
                XenoarchLandingZonesBuilder.Run(allow);
            }
            if (File.Exists(XenoarchSiteLayout.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                string arg = File.ReadAllText(XenoarchSiteLayout.Trigger).Trim();
                File.Delete(XenoarchSiteLayout.Trigger);
                var allow = arg.StartsWith("allow-dirty:") ? new System.Collections.Generic.HashSet<string>(arg.Substring(12).Split(',')) : null;
                XenoarchSiteLayout.Run(allow);
            }
            if (File.Exists(XenoarchJournals.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                string arg = File.ReadAllText(XenoarchJournals.Trigger).Trim();
                File.Delete(XenoarchJournals.Trigger);
                var allow = arg.StartsWith("allow-dirty:") ? new System.Collections.Generic.HashSet<string>(arg.Substring(12).Split(',')) : null;
                XenoarchJournals.RunFromTrigger(allow);
            }
            if (File.Exists(XenoarchEconomySetup.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(XenoarchEconomySetup.Trigger);
                XenoarchEconomySetup.RunFromTrigger();
            }
            if (File.Exists(XenoarchRockSetup.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(XenoarchRockSetup.Trigger);
                XenoarchRockSetup.RunFromTrigger();
            }
            if (File.Exists(XenoarchEuropaIceSetup.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(XenoarchEuropaIceSetup.Trigger);
                XenoarchEuropaIceSetup.RunFromTrigger();
            }
            if (File.Exists(XenoarchDepthProbeSetup.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(XenoarchDepthProbeSetup.Trigger);
                XenoarchDepthProbeSetup.RunFromTrigger();
            }
            if (File.Exists(XenoarchCargoUpgradesSetup.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(XenoarchCargoUpgradesSetup.Trigger);
                XenoarchCargoUpgradesSetup.RunFromTrigger();
            }
            if (File.Exists(XenoarchHangingSwaySetup.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(XenoarchHangingSwaySetup.Trigger);
                XenoarchHangingSwaySetup.RunFromTrigger();
            }
            if (File.Exists(XenoarchHangingSwaySetup.Variant2InspectTrigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(XenoarchHangingSwaySetup.Variant2InspectTrigger);
                XenoarchHangingSwaySetup.RunVariant2Inspect();
            }
            if (File.Exists(XenoarchHangingSwaySetup.Variant2Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(XenoarchHangingSwaySetup.Variant2Trigger);
                XenoarchHangingSwaySetup.RunVariant2Setup();
            }
            if (File.Exists(XenoarchHeldToolsSetup.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(XenoarchHeldToolsSetup.Trigger);
                XenoarchHeldToolsSetup.RunFromTrigger();
            }
            if (File.Exists(XenoarchShuttleDashAtlasAssign.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                XenoarchShuttleDashAtlasAssign.TryRun();
            }
            if (File.Exists(XenoarchShaderWarmup.Trigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(XenoarchShaderWarmup.Trigger);
                var log = new System.Text.StringBuilder();
                XenoarchShaderWarmup.Run(log);
                UnityEngine.Debug.Log("[Xenoarch] " + log.ToString().TrimEnd());
            }
            if (File.Exists(SmokeTrigger) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                File.Delete(SmokeTrigger);
                XenoarchSmokeCheck.Run();
            }
            if (File.Exists(Marker) || File.Exists(XenoarchSetup.ScenePath(Core.SceneNames.Bootstrap))) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += TryRun;
                return;
            }
            File.WriteAllText(Marker, System.DateTime.Now.ToString("o"));
            UnityEngine.Debug.Log("[Xenoarch] First run: running Phase 1A setup + smoke check");
            XenoarchSetup.RunAll();
            XenoarchSmokeCheck.Run();
        }
    }
}
