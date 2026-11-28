using System.Collections;
using NUnit.Framework;
using Runout.Game;
using Runout.Sim;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// The ride's procedural sound (Game/Audio/RideAudio on Runout.Audio): the World scene ridden down the trail, pedalling
    /// then coasting; Unity's own mixed output is read (AudioListener.GetOutputData) every half second next to RideAudio's
    /// controls (AUDIOTEST lines). Coasting at speed must be louder than standing, and the freewheel must click.
    /// Run: Tools/run_in_editor.ps1 -Filter AudioTests
    public class AudioTests
    {
        static float Rms()
        {
            var a = new float[2048]; var b = new float[2048];
            AudioListener.GetOutputData(a, 0);
            AudioListener.GetOutputData(b, 1);
            double s = 0;
            for (int i = 0; i < a.Length; i++) s += a[i] * a[i] + b[i] * b[i];
            return Mathf.Sqrt((float)(s / (2 * a.Length)));
        }

        [UnityTest]
        public IEnumerator RideSounds()
        {
            SceneManager.LoadScene("World");
            yield return null;
            yield return null;
            var host = Object.FindFirstObjectByType<SimHost>();
            var boot = Object.FindFirstObjectByType<RideBootstrap>();
            var inp = new RideInput();
            inp.set("brake", 1.0);
            host.overrideInput = inp;
            float t = 0f;
            while (t < 4f) { t += Time.deltaTime; yield return null; }
            var ra = boot.GetComponent<RideAudio>();
            Assert.NotNull(ra, "RideAudio on the ride");
            float still = 0f; int ns = 0;
            for (int i = 0; i < 20; i++) { yield return null; still += Rms(); ns++; }
            still /= ns;
            Debug.Log($"AUDIOTEST standing: rms {still:0.0000} | {ra.Probe}");
            // pedal 5 s, then coast 5 s (steering kept straight: the trail start runs straight for a while)
            inp.v.Clear();
            inp.set("throttle", 1.0);
            float peakRide = 0f, coastRms = 0f; int nc = 0; float next = 0f;
            t = 0f;
            while (t < 10f)
            {
                t += Time.deltaTime;
                if (t > 5f && inp.v.ContainsKey("throttle")) inp.v.Remove("throttle");
                yield return null;
                float r = Rms();
                peakRide = Mathf.Max(peakRide, r);
                if (t > 6f) { coastRms += r; nc++; }
                if (t >= next) { next += 0.5f; Debug.Log($"AUDIOTEST t {t:0.0} v {boot.Sim.v * 3.6:0} km/h air {boot.Sim.air} rms {r:0.0000} | {ra.Probe}"); }
            }
            coastRms /= Mathf.Max(1, nc);
            Debug.Log($"AUDIOTEST standing {still:0.0000}, coasting {coastRms:0.0000}, loudest {peakRide:0.0000}, near pass-bys {ra.NearPlayed}, listener {(Object.FindFirstObjectByType<AudioListener>() != null)}, output {AudioSettings.outputSampleRate} Hz, muted {AudioListener.pause}/{AudioListener.volume}");
            Assert.Greater(coastRms, still * 1.5f + 1e-4f, "riding is louder than standing");
        }
    }
}
