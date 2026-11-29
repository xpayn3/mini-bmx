using System.Collections;
using System.IO;
using NUnit.Framework;
using Runout.Game;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// The ride-feel panel (P): it is built, a slider change reaches the values the physics reads at once, and a
    /// screenshot of it open goes to Logs/tune_panel.png. Changes the Tune directly (not through the panel), so the
    /// player's saved sliders are never written.
    public class TunePanelTests
    {
        [UnityTest]
        public IEnumerator SliderReachesTheRide()
        {
            SceneManager.LoadScene("Ride");
            yield return null;
            yield return null;
            var boot = Object.FindFirstObjectByType<RideBootstrap>();
            Assert.NotNull(boot, "RideBootstrap");
            var panel = boot.GetComponent<TunePanel>();
            Assert.NotNull(panel, "the tuning panel is added in the editor");
            var t = boot.Tune;
            Assert.AreEqual(t.v["grip"], boot.Sim.T.v["grip"], 1e-12, "the ride reads the Tune's values");
            double feel = t.@base["feelGrip"], grip0 = boot.Sim.T.v["grip"];
            t.set_value("feelGrip", feel + 0.3);
            double grip1 = boot.Sim.T.v["grip"];
            Debug.Log($"TUNETEST feelGrip {feel} -> {feel + 0.3}: ride grip {grip0:0.####} -> {grip1:0.####}");
            Assert.Greater(grip1, grip0 + 1e-6, "moving Feel > Grip changes the grip the physics reads");
            typeof(TunePanel).GetMethod("Toggle", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(panel, null);
            // the new pose sliders reach the rider (they go through the rider's style each frame)
            t.set_value("floatTorso", 0.3);
            yield return null; yield return null;
            var rv = Object.FindFirstObjectByType<RiderView>();
            if (rv != null) Assert.AreEqual(0.3, rv.pose.style["floatTorso"], 1e-9, "Air float: rider sliders reach the pose");
            t.set_value("floatTorso", 0.52);
            // show the air-float rows in the shot
            var sf = (UnityEngine.UIElements.TextField)typeof(TunePanel).GetField("_search", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(panel);
            if (sf != null) sf.value = "float";
            float w = 0f; while (w < 4f) { w += Time.unscaledDeltaTime; yield return null; }   // (the editor compiles the UI shaders async: cyan first)
            yield return new WaitForEndOfFrame();
            var shot = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes(Path.Combine(Application.dataPath, "..", "Logs", "tune_panel.png"), shot.EncodeToPNG());
            Object.Destroy(shot);
            t.set_value("feelGrip", feel);
            Assert.AreEqual(grip0, boot.Sim.T.v["grip"], 1e-12, "and back");
        }
    }
}
