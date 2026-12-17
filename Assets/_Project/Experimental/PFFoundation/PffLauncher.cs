// PFFoundation launcher (first scene of the dev build): UI Toolkit list of the test scenes; -pff-scene NAME loads one directly.
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DMI.Xenoarch.Experimental.PFFoundation
{
    public sealed class PffLauncher : MonoBehaviour
    {
        public string[] scenes = { "PFF_Alythar_Surface", "PFF_Draxxor_Surface", "PFF_Bryndor_Surface", "PFF_Lunara_5000km", "PFF_Lunara_500km", "PFF_Lunara_50km", "PFF_Ophyria_Showcase" };
        void Start()
        {
            var s = PffArgs.Get("scene"); if (s != null) { SceneManager.LoadScene(s); return; }
            var ps = Resources.Load<PanelSettings>("UI/XenoarchPanelSettings"); if (ps == null) { SceneManager.LoadScene(scenes[0]); return; }
            var doc = gameObject.AddComponent<UIDocument>(); doc.panelSettings = ps;
            var root = doc.rootVisualElement; var box = new VisualElement(); box.style.position = Position.Absolute; box.style.left = 40; box.style.top = 40;
            box.style.backgroundColor = new Color(0, 0, 0, 0.7f); box.style.paddingLeft = box.style.paddingRight = box.style.paddingTop = box.style.paddingBottom = 12;
            box.Add(new Label("Xenoarch PF Foundation test scenes (Phase 2). In a scene: F2 scripted route, F3 HUD, F10 perf snapshot, Esc quits.") { style = { color = Color.white, fontSize = 16, marginBottom = 8 } });
            foreach (var n in scenes) { var name = n; var b = new Button(() => SceneManager.LoadScene(name)) { text = name }; b.style.fontSize = 16; b.style.minWidth = 320; box.Add(b); }
            root.Add(box);
        }
        void Update() { var kb = UnityEngine.InputSystem.Keyboard.current; if (kb != null && kb.escapeKey.wasPressedThisFrame) Application.Quit(); }
    }
}
