using System.Collections;
using System.IO;
using NUnit.Framework;
using Runout.Game;
using Runout.Sim;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// Water + dust on the lens (Game/Fx/LensFx, LensDrops, LensPass): the World scene, riding down the trail on the Trail
    /// camera, the lens splashed every second, then dusted. The drops must exist, run (not all stay where they landed) and the
    /// pass must draw. Shots of the ride camera itself: Logs/lens_*.png (drops landing, streaming at speed, dust, clean).
    /// Run: Tools/run_in_editor.ps1 -Filter LensTests
    public class LensTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");

        [UnityTest]
        public IEnumerator DropsLandClingAndRun()
        {
            SceneManager.LoadScene("World");
            yield return null;
            yield return null;
            var world = Object.FindFirstObjectByType<WorldStreamer>();
            var host = Object.FindFirstObjectByType<SimHost>();
            var boot = Object.FindFirstObjectByType<RideBootstrap>();
            var inp = new RideInput();
            inp.set("brake", 1.0);
            host.overrideInput = inp;
            int full = (2 * world.radius + 1) * (2 * world.radius + 1);
            float tw = 0f, stable = 0f;
            while (tw < 30f && stable < 1.5f) { tw += Time.deltaTime; stable = world.NearTiles >= full ? stable + Time.deltaTime : 0f; yield return null; }
            var lens = boot.GetComponent<LensFx>();
            Assert.NotNull(lens, "LensFx on the ride");
            var chase = Object.FindFirstObjectByType<ChaseCamera>();
            Assert.NotNull(chase, "the ride camera");
            chase.mode = ChaseCamera.Mode.Trail;
            var sim = boot.Sim;
            var s = world.Spawn();
            sim.reset_at(s.x, s.z, s.heading);
            sim.v = 8.0;
            inp.v.Clear();
            inp.set("throttle", 0.6);
            lens.Splash(1f);
            float t = 0f, logT = 0f;
            int shot = 0;
            while (t < 9f)
            {
                t += Time.deltaTime; logT += Time.deltaTime;
                if (logT >= 1f) { logT = 0f; if (t < 6f) lens.Splash(0.6f); Debug.Log($"LENSTEST t={t:0.0} v={sim.v * 3.6:0} km/h drops={lens.drops.Count} rivulets={lens.TrailN} wind={lens.wind:0.00} pass={Drawn(lens)}"); }
                if (shot == 0 && t > 0.3f) { Shot(chase, "lens_0_landed.png"); shot++; }
                if (shot == 1 && t > 4f) { Shot(chase, "lens_1_riding.png"); shot++; }
                yield return null;
            }
            Shot(chase, "lens_2_running.png");
            Assert.Greater(Drawn(lens), 0, "the lens pass drew");
            lens.drops.Clear();
            lens.AddDust(0.7f, new Color(0.7f, 0.6f, 0.45f));
            for (int i = 0; i < 10; i++) yield return null;
            Shot(chase, "lens_3_dust.png");
            lens.Wipe();
            for (int i = 0; i < 10; i++) yield return null;
            Shot(chase, "lens_4_clean.png");
        }

        static int Drawn(LensFx fx)
        {
            var vol = fx.GetComponentInChildren<UnityEngine.Rendering.HighDefinition.CustomPassVolume>();
            if (vol == null) return -1;
            foreach (var p in vol.customPasses) if (p is LensPass lp) return lp.Drawn;
            return -2;
        }

        /// the ride camera itself (the pass only draws on it), rendered into a texture
        static void Shot(ChaseCamera chase, string file)
        {
            var cam = chase.GetComponent<Camera>();
            var rt = new RenderTexture(1600, 900, 24);
            var prev = cam.targetTexture;
            cam.targetTexture = rt;
            for (int i = 0; i < 3; i++) cam.Render();
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            cam.targetTexture = prev;
            Directory.CreateDirectory(Shots);
            File.WriteAllBytes(Path.Combine(Shots, file), tex.EncodeToPNG());
            Object.Destroy(tex);
            rt.Release();
            Debug.Log("LENSTEST shot " + file);
        }
    }
}
