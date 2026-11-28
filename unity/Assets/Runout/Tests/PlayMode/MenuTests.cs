using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using Runout.Game;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// The menus: the main menu's title + ride setup, GO builds the picked world, the pause menu stops time.
    /// Screenshots (with the UI) in Logs/menu_*.png.
    public sealed class MenuTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");
        const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;

        static IEnumerator Shot(string name)
        {
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            Directory.CreateDirectory(Shots);
            File.WriteAllBytes(Path.Combine(Shots, name), tex.EncodeToPNG());
            Object.Destroy(tex);
        }

        static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        [UnityTest]
        public IEnumerator MenuFlow()
        {
            SceneManager.LoadScene("Menu");
            yield return Frames(15);
            var menu = Object.FindFirstObjectByType<MainMenu>();
            Assert.IsNotNull(menu, "the Menu scene has the main menu");
            yield return Shot("menu_title.png");
            typeof(MainMenu).GetMethod("Setup", NP).Invoke(menu, null);
            RideSetup.seed = 777; RideSetup.biome = 3;
            yield return Frames(5);
            typeof(MenuUi).GetMethod("Refresh", NP).Invoke(menu, null);
            yield return Shot("menu_setup.png");
            typeof(MainMenu).GetMethod("Go", NP).Invoke(menu, null);
            yield return Frames(90);
            var world = Object.FindFirstObjectByType<WorldStreamer>();
            Assert.IsNotNull(world, "GO loads the world");
            Assert.AreEqual(777, world.seed, "the picked seed");
            Assert.AreEqual(3, world.biome, "the picked biome");
            var pause = Object.FindFirstObjectByType<PauseMenu>();
            Assert.IsNotNull(pause, "rides get a pause menu");
            yield return Frames(10);
            typeof(PauseMenu).GetMethod("SetOpen", NP).Invoke(pause, new object[] { true });
            yield return Frames(3);
            Assert.AreEqual(0f, Time.timeScale, "paused: time stops");
            yield return Shot("menu_pause.png");
            typeof(PauseMenu).GetMethod("SetOpen", NP).Invoke(pause, new object[] { false });
            Assert.AreEqual(1f, Time.timeScale, "resumed");
            Debug.Log("WORLDTEST menu flow ok: seed " + world.seed + " biome " + world.biome);
        }
    }
}
