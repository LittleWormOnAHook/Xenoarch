// P4A-01 (Phase 4 Milestone 4A, 2026-12-16, A:\Xenoarch_PF only): the Planet Forge presets this project already has test scenes for.
// A PF "preset" is one of Planet Forge's shipped planet configurations (Assets/Plugins/CW/Planet Forge/Scenes, read only; PF ships
// no preset assets, each planet is configured in its scene). Only presets with a project-owned test scene (Phase 2 PFF_* / Phase 3
// PFF3_*) are listed, so nothing here is invented. Evidence: Docs/PHASE4A_UNIVERSE_RECONNECT.md section 2.
namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PfPreset
    {
        public readonly string Name, DemoScene, TestScene, Evidence;
        public readonly bool Ocean, Clouds, Snow, DigVerified;
        public PfPreset(string name, string demoScene, string testScene, bool ocean, bool clouds, bool snow, bool digVerified, string evidence)
        { Name = name; DemoScene = demoScene; TestScene = testScene; Ocean = ocean; Clouds = clouds; Snow = snow; DigVerified = digVerified; Evidence = evidence; }
        public string TestSceneName => System.IO.Path.GetFileNameWithoutExtension(TestScene);
    }

    public static class PfPlanetPresets
    {
        public const string Lunara = "Lunara", Alythar = "Alythar", Draxxor = "Draxxor", Bryndor = "Bryndor";
        const string Demo = "Assets/Plugins/CW/Planet Forge/Scenes/", Ours = "Assets/_Project/Experimental/PFFoundation/Scenes/";

        public static readonly PfPreset[] All =
        {
            new PfPreset(Lunara, Demo + "Lunara - Earth Sized (Orbit).unity", Ours + "PFF3_Lunara_Dig.unity", false, false, false, true,
                "airless grey (Gradient57), no ocean, no clouds; Phase 3 excavation verified"),
            new PfPreset(Alythar, Demo + "Alythar - Earth Sized (Surface).unity", Ours + "PFF3_Alythar_Dig.unity", true, true, false, true,
                "Earth-like: ocean, clouds, grass/tree/boulder spawners; Phase 3 excavation verified"),
            new PfPreset(Draxxor, Demo + "Draxxor - Earth Sized (Surface).unity", Ours + "PFF_Draxxor_Surface.unity", false, true, false, false,
                "dark red (Gradient35), clouds, no ocean; Phase 2 visuals only"),
            new PfPreset(Bryndor, Demo + "Bryndor - Earth Sized (Surface).unity", Ours + "PFF_Bryndor_Surface.unity", false, true, true, false,
                "grey-blue, Snow biome + IceCaps mask, clouds, no ocean; Phase 2 visuals only"),
        };

        public static PfPreset Get(string name) { foreach (var p in All) if (p.Name == name) return p; return null; }
    }
}
