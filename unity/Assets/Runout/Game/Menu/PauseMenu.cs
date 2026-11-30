using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Runout.Game
{
    /// The pause menu in a ride (Esc / pad Start): time stops (the ride steps on Time.timeScale), the sound pauses.
    /// RESUME, RESTART (the same world, from the start), NEW WORLD (a new random seed), MAIN MENU, QUIT. Added to every
    /// scene with a ride by itself (RuntimeInitializeOnLoadMethod), shown only when asked for: tests never see it.
    public sealed class PauseMenu : MenuUi
    {
        public string menuScene = "Menu";
        bool _open;
        VisualElement _panel, _column;
        RideBootstrap _ride;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Hook()
        {
            SceneManager.sceneLoaded -= OnLoaded;
            SceneManager.sceneLoaded += OnLoaded;
            OnLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
        }

        static void OnLoaded(Scene s, LoadSceneMode m)
        {
            var ride = Object.FindFirstObjectByType<RideBootstrap>();
            if (ride == null || ride.GetComponent<PauseMenu>() != null) return;
            ride.gameObject.AddComponent<PauseMenu>()._ride = ride;
        }

        void Start()
        {
            MakeDocument(200);
            root.pickingMode = PickingMode.Ignore;
            _panel = new VisualElement();
            var s = _panel.style;
            s.position = Position.Absolute; s.left = 0; s.right = 0; s.top = 0; s.bottom = 0;
            s.backgroundColor = new Color(BG.r, BG.g, BG.b, 0.82f);
            s.paddingLeft = 120; s.paddingTop = 200;
            s.flexDirection = FlexDirection.Column;
            s.display = DisplayStyle.None;
            root.Add(_panel);
            Text(_panel, "PAUSED", display, 120, INK).style.marginBottom = 50;
            _column = new VisualElement();
            _column.style.width = 560;
            _panel.Add(_column);
            NewPage(_column);
            Button("RESUME", () => SetOpen(false));
            Button("REPLAY", () => { SetOpen(false); GetComponent<ReplayMode>()?.Open(); });
            Button("RESTART", () => Ride(false));
            Button("NEW WORLD", () => Ride(true));
            Button("MAIN MENU", () => Leave(menuScene));
            Button("QUIT", Quit);
            Refresh();
        }

        void Update()
        {
            if (doc == null || ReplayMode.Busy) return;
            var kb = Keyboard.current;
            if (UiPointer.typing) kb = null;   // (typing in the tuning panel)
            var pad = Gamepad.current;
            bool toggle = (kb != null && kb.escapeKey.wasPressedThisFrame) || (pad != null && pad.startButton.wasPressedThisFrame);
            if (toggle) { SetOpen(!_open); return; }
            if (!_open) return;
            if (pad != null && pad.buttonEast.wasPressedThisFrame) { SetOpen(false); return; }
            Navigate();
        }

        void SetOpen(bool on)
        {
            _open = on;
            _panel.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
            Time.timeScale = on ? 0f : 1f;
            AudioListener.pause = on;
            UiPointer.over = on;
            if (on) { focus = 0; Refresh(); ShowCursor(); }
        }

        /// the same world again (restart) or a new random one, straight into the ride
        void Ride(bool newSeed)
        {
            RideSetup.has = true;   // (RideSetup.Apply filled it from this world when it was built)
            if (newSeed) RideSetup.seed = Random.Range(1, 999999);
            Leave(SceneManager.GetActiveScene().name);
        }

        void Leave(string scene)
        {
            Time.timeScale = 1f;
            AudioListener.pause = false;
            UiPointer.over = false;
            SceneManager.LoadScene(scene);
        }

        void OnDestroy()
        {
            if (!_open) return;
            Time.timeScale = 1f;
            AudioListener.pause = false;
            UiPointer.over = false;
        }
    }
}
