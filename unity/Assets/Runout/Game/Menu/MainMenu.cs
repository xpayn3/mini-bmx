using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Runout.Game
{
    /// The main menu (Scenes/Menu.unity): a plain 2D screen, no 3D world behind it. Title: RIDE / GARAGE / SHOP / QUIT.
    /// GARAGE = Scenes/Garage.unity (Garage: the workshop with the bike on show), SHOP = Scenes/Shop.unity (the studio). RIDE = the ride
    /// setup: the world's seed (A / Enter = a new random one, or type the digits), biome and the route style (Godot's
    /// ROUTE step: RouteStyle.BIOMES + the four sliders), then GO builds that world (RideSetup -> Scenes/World.unity).
    public sealed class MainMenu : MenuUi
    {
        public string rideScene = "World", garageScene = "Garage", shopScene = "Shop";

        enum Page { Title, Setup, Replays }
        Page _page;
        VisualElement _column;
        Label _hint;
        bool _typing;   // the seed row: digits typed replace the seed

        void Awake()
        {
            // a camera, so the screen behind the UI is cleared (the scene holds only this object)
            if (Camera.main == null)
            {
                var cam = new GameObject("Menu Camera").AddComponent<Camera>();
                cam.tag = "MainCamera";
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = BG;
                cam.cullingMask = 0;
                cam.transform.SetParent(transform, false);
            }
            Time.timeScale = 1f;
            AudioListener.pause = false;
            MakeDocument(10);
            Build();
            Title();
            ShowCursor();
        }

        void Build()
        {
            root.style.backgroundColor = BG;
            root.style.flexDirection = FlexDirection.Row;
            var left = new VisualElement();
            left.style.width = 760;
            left.style.paddingLeft = 120;
            left.style.paddingTop = 130;
            left.style.flexDirection = FlexDirection.Column;
            root.Add(left);
            var logo = Text(left, "RUNOUT", display, 168, INK);
            logo.style.letterSpacing = 4;
            logo.style.marginBottom = -18;
            Text(left, "DOWNHILL", bold, 26, HOT).style.letterSpacing = 12;
            var gap = new VisualElement();
            gap.style.height = 70;
            left.Add(gap);
            _column = new VisualElement();
            left.Add(_column);
            _hint = Text(root, "", bold, 20, DIM);
            _hint.style.position = Position.Absolute;
            _hint.style.left = 120; _hint.style.bottom = 60;
        }

        void Title()
        {
            _page = Page.Title;
            _typing = false;
            NewPage(_column);
            Button("RIDE", Setup);
            Button("GARAGE", OpenGarage);
            Button("SHOP", OpenShop);
            Button("REPLAYS", Replays);
            Button("QUIT", Quit);
            _hint.text = "↑ ↓  CHOOSE     ENTER / A  SELECT     ESC / B  QUIT";
            Refresh();
        }

        void Setup()
        {
            _page = Page.Setup;
            NewPage(_column);
            Stepper("SEED", () => RideSetup.seed.ToString() + (_typing ? "_" : ""), d => { _typing = false; RideSetup.seed = System.Math.Max(1, RideSetup.seed + d); },
                () => { _typing = false; RideSetup.seed = Random.Range(1, 999999); });
            Stepper("BIOME", () => RideSetup.BIOMES[RideSetup.biome], d => RideSetup.biome = (RideSetup.biome + d + RideSetup.BIOMES.Length) % RideSetup.BIOMES.Length);
            Stepper("JUMPS", () => Pct(RideSetup.jumps), d => RideSetup.jumps = Step(RideSetup.jumps, d, 0.25f, 0.25f, 2.5f));
            Stepper("TWISTS", () => Pct(RideSetup.twist), d => RideSetup.twist = Step(RideSetup.twist, d, 0.1f, 0.5f, 1.5f));
            Stepper("ROLLING", () => Pct(RideSetup.rolling), d => RideSetup.rolling = Step(RideSetup.rolling, d, 0.25f, 0f, 2f));
            Stepper("STEEPNESS", () => Pct(RideSetup.grade), d => RideSetup.grade = Step(RideSetup.grade, d, 0.1f, 0.5f, 1.7f));
            Button("GO", Go);
            Button("BACK", Title);
            focus = items.Count - 2;   // (GO: the setup as it stands is ready to ride)
            _hint.text = "↑ ↓  CHOOSE     ← →  CHANGE     SEED: ENTER / A = RANDOM, OR TYPE DIGITS     ESC / B  BACK";
            Refresh();
        }

        /// the saved replays (ReplayMode: K in a replay), newest first: pick one = its world is built and it plays
        void Replays()
        {
            _page = Page.Replays;
            NewPage(_column);
            var files = new System.Collections.Generic.List<System.IO.FileInfo>();
            try
            {
                var d = new System.IO.DirectoryInfo(ReplayMode.Folder);
                if (d.Exists) files.AddRange(d.GetFiles("*.replay"));
            }
            catch (System.Exception e) { Debug.LogException(e); }
            files.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            int shown = 0;
            foreach (var f in files)
            {
                if (shown >= 8) break;
                ReplayInfo info;
                try { info = ReplayTrack.ReadInfo(f.FullName); }
                catch (System.Exception) { continue; }   // (not a replay of this version: left out)
                string biome = info.biome >= 0 && info.biome < RideSetup.BIOMES.Length ? RideSetup.BIOMES[info.biome] : "";
                string label = info.date + "   " + ReplayHud.Clock(info.length) + "   " + Mathf.RoundToInt(info.topSpeed * 3.6f) + " KM/H   SEED " + info.seed + (biome != "" && info.biome > 0 ? "   " + biome : "");
                string path = f.FullName;
                var it = Button(label, () => Watch(path, info));
                it.name.style.fontSize = 26;
                shown++;
            }
            if (shown == 0) Text(page, "NO SAVED REPLAYS YET  (IN A RIDE: I = REPLAY, K = SAVE)", bold, 22, DIM).style.marginBottom = 24;
            Button("OPEN FOLDER", () => { System.IO.Directory.CreateDirectory(ReplayMode.Folder); Application.OpenURL("file:///" + ReplayMode.Folder.Replace(System.IO.Path.DirectorySeparatorChar, '/')); });
            Button("BACK", Title);
            focus = 0;
            _hint.text = "↑ ↓  CHOOSE     ENTER / A  WATCH     ESC / B  BACK";
            Refresh();
        }

        void Watch(string path, ReplayInfo info)
        {
            RideSetup.has = true;
            RideSetup.seed = info.seed; RideSetup.biome = info.biome;
            RideSetup.jumps = info.jumps; RideSetup.twist = info.twist; RideSetup.rolling = info.rolling; RideSetup.grade = info.grade;
            ReplayMode.PendingFile = path;
            string scene = string.IsNullOrEmpty(info.scene) ? rideScene : info.scene;
            if (!Application.CanStreamedLevelBeLoaded(scene)) scene = rideScene;
            SceneManager.LoadScene(scene);
        }

        static string Pct(float v) => Mathf.RoundToInt(v * 100f) + " %";
        static float Step(float v, int d, float s, float lo, float hi) => Mathf.Clamp(Mathf.Round((v + d * s) / s) * s, lo, hi);

        void OpenGarage() => SceneManager.LoadScene(garageScene);
        void OpenShop() => SceneManager.LoadScene(shopScene);

        void Go()
        {
            RideSetup.has = true;
            SceneManager.LoadScene(rideScene);
        }

        void Update()
        {
            if (doc == null) return;
            if (BackPressed()) { if (_page != Page.Title) Title(); else Quit(); return; }
            if (_page == Page.Setup && focus == 0) TypeSeed();
            Navigate();
        }

        /// the seed row: digits typed build a new seed, Backspace takes the last one off
        void TypeSeed()
        {
            var kb = Keyboard.current;
            if (kb == null) return;
            for (int k = 0; k <= 9; k++)
            {
                var key = kb[Key.Digit0 + k];
                var num = kb[Key.Numpad0 + k];
                if (!key.wasPressedThisFrame && !num.wasPressedThisFrame) continue;
                long s = _typing ? RideSetup.seed : 0;
                if (s < 99_999_999) s = s * 10 + k;
                RideSetup.seed = System.Math.Max(1, s);
                _typing = true;
                Refresh();
            }
            if (kb.backspaceKey.wasPressedThisFrame)
            {
                RideSetup.seed = System.Math.Max(1, RideSetup.seed / 10);
                _typing = true;
                Refresh();
            }
        }
    }
}
