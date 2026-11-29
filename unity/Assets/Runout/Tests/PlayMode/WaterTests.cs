using System.Collections;
using System.IO;
using NUnit.Framework;
using Runout.Game;
using Runout.Sim;
using Runout.World;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// The lakes + the wake (Game/World/WaterView): the World scene, the bike put on the shore of the nearest lake to the
    /// start and ridden into it at ~22 km/h; the water must switch on, the tyres must push it, and the wake must run
    /// (WATERTEST lines: pushes, steps). Shots in Logs/water_*.png (before, riding in, the V behind, from above).
    /// Run: Tools/run_in_editor.ps1 -Filter WaterTests
    public class WaterTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");

        [UnityTest]
        public IEnumerator RideIntoALake()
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
            float t = 0f;
            while (t < 4f) { t += Time.deltaTime; yield return null; }
            var f = world.Field;
            var sim = boot.Sim;
            var spawn = world.Spawn();
            double W = TerrainField.WATER;

            // the nearest water at least 0.4 m deep to the start, with a run-in of gentle dry ground into it
            double lx = 0, lz = 0, bd = 1e18;
            for (double z = spawn.z - 1600; z <= spawn.z + 1600; z += 8)
                for (double x = spawn.x - 1600; x <= spawn.x + 1600; x += 8)
                {
                    if (f.height(x, z) > W - 0.4) continue;
                    // open water: the ground 12 m round it under the water too (not a sandbar's edge)
                    if (f.height(x + 12, z) > W - 0.2 || f.height(x - 12, z) > W - 0.2 || f.height(x, z + 12) > W - 0.2 || f.height(x, z - 12) > W - 0.2) continue;
                    double d = (x - spawn.x) * (x - spawn.x) + (z - spawn.z) * (z - spawn.z);
                    if (d < bd) { bd = d; lx = x; lz = z; }
                }
            Assert.Less(bd, 1e17, "a lake within 1.6 km of the start");
            // the longest run of water through it (16 headings, up to 60 m): the bike starts 3 m in, riding along it
            double ux = 1, uz = 0, best = -1;
            for (int k = 0; k < 16; k++)
            {
                double a = k * System.Math.PI / 8, cx = System.Math.Cos(a), cz = System.Math.Sin(a), run = 0;
                while (run < 60 && f.height(lx + cx * run, lz + cz * run) < W - 0.15 && f.height(lx - cx * 3, lz - cz * 3) < W - 0.15) run += 1;
                if (run > best) { best = run; ux = -cx; uz = -cz; }   // u points back, the way the shots look from
            }
            double sx = lx + ux * 3, sz = lz + uz * 3;
            double hd = System.Math.Atan2(uz, -ux);   // forward = (cos h, 0, -sin h) = -u
            Debug.Log($"WATERTEST lake at {lx:0},{lz:0} ({System.Math.Sqrt(bd):0} m from the start, depth {W - f.height(lx, lz):0.0} m), {best:0} m of water ahead, start {sx:0.0},{sz:0.0}");
            // teleported ~1 km: wait (brakes on) for the land round it to stream in, then start again from the same spot
            sim.reset_at(sx, sz, hd);
            int full = (2 * world.radius + 1) * (2 * world.radius + 1);
            float tw = 0f, stable = 0f;
            while (tw < 30f && stable < 1.5f) { tw += Time.deltaTime; stable = world.NearTiles >= full ? stable + Time.deltaTime : 0f; yield return null; }
            Debug.Log($"WATERTEST land streamed in {tw:0.0} s ({world.NearTiles}/{full} near tiles)");
            sim.reset_at(sx, sz, hd);
            sim.v = 4.0;
            inp.v.Clear();
            inp.set("throttle", 0.25);

            var wv = world.GetComponent<WaterView>();
            Assert.NotNull(wv, "WaterView on the world");
            Vector3 Side(double along, double off, double up)
            {
                double px = sx - ux * along + uz * off, pz = sz - uz * along - ux * off;
                return GodotSpace.P(new Vector3((float)px, (float)(System.Math.Max(W, f.height(px, pz)) + up), (float)pz));
            }
            Vector3 Bike() => GodotSpace.P(new Vector3((float)sim.x, (float)sim.y + 0.5f, (float)sim.z));

            int pushes0 = wv.Pushes, steps = 0;
            bool inWater = false, shotIn = false, shotV = false;
            float tIn = -1f;
            t = 0f;
            while (t < 9f)
            {
                t += Time.deltaTime;
                yield return null;
                steps += wv.StepsRun;
                if (!inWater && world.Ground.surface(sim.x, sim.z) == 2) { inWater = true; tIn = t; Debug.Log($"WATERTEST in the water at {t:0.0} s, v {sim.v * 3.6:0} km/h, water on {wv.Wet}"); }
                
                bool wetNow = world.Ground.surface(sim.x, sim.z) == 2;
                if (!shotIn && wetNow && t > tIn + 1.2f) { var b0 = Bike(); var fw = (b0 - Side(0, 0, 0)).normalized; Shot("water_riding.png", b0 + fw * 5f + Vector3.Cross(fw, Vector3.up) * 3f + Vector3.up * 1.2f, b0, 55f); shotIn = true; }
                if (!shotV && wetNow && t > tIn + 2.6f)
                {
                    var b = Bike();
                    Shot("water_wake_top.png", b + new Vector3(0f, 12f, 0f) + (Side(0, 0, 0) - b).normalized * 4f, b, 60f);
                    Shot("water_wake_behind.png", b + (Side(0, 0, 0) - b).normalized * 7f + new Vector3(0f, 2.2f, 0f), b, 55f);
                    shotV = true;
                    // what the sim holds right now, and what HDRP's water got from the decal
                    var rt = wv.WakeTexture;
                    var prev = RenderTexture.active; RenderTexture.active = rt;
                    var rb = new Texture2D(rt.width, rt.height, TextureFormat.RGBAHalf, false, true);
                    rb.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); rb.Apply();
                    RenderTexture.active = prev;
                    float hmax = 0f, fmax = 0f; int wet = 0;
                    foreach (var c in rb.GetPixels()) { hmax = Mathf.Max(hmax, Mathf.Abs(c.r)); fmax = Mathf.Max(fmax, c.b); if (Mathf.Abs(c.r) > 0.003f) wet++; }
                    Object.Destroy(rb);
                    Debug.Log($"WATERTEST wake texture: max |h| {hmax:0.000} m, max foam {fmax:0.00}, texels moving {wet}");
                    wv.Surface.debugMode = UnityEngine.Rendering.HighDefinition.WaterDebugMode.Deformation;
                    Shot("water_debug_deform.png", b + new Vector3(0f, 12f, 0f) + (Side(0, 0, 0) - b).normalized * 4f, b, 60f);
                    wv.Surface.debugMode = UnityEngine.Rendering.HighDefinition.WaterDebugMode.Foam;
                    Shot("water_debug_foam.png", b + new Vector3(0f, 12f, 0f) + (Side(0, 0, 0) - b).normalized * 4f, b, 60f);
                    wv.Surface.debugMode = UnityEngine.Rendering.HighDefinition.WaterDebugMode.None;
                }
                if (shotV && t > tIn + 3.2f) break;
            }
            Debug.Log($"WATERTEST water on {wv.Wet}, in water {inWater}, pushes {wv.Pushes - pushes0}, wake steps {steps}, bike v {sim.v * 3.6:0} km/h crash {sim.crash_on}; shots in {Path.GetFullPath(Shots)}");
            // what the water costs: GPU frame time with the lake on vs off, the same view (FrameTimingManager)
            var ft = new FrameTiming[1];
            double Gpu(int frames)
            {
                double sum = 0; int n = 0;
                for (int i = 0; i < frames; i++)
                {
                    FrameTimingManager.CaptureFrameTimings();
                    if (FrameTimingManager.GetLatestTimings(1, ft) > 0 && ft[0].gpuFrameTime > 0) { sum += ft[0].gpuFrameTime; n++; }
                }
                return n > 0 ? sum / n : double.NaN;
            }
            inp.v.Clear(); inp.set("brake", 1.0);
            for (int k = 0; k < 2; k++)
            {
                wv.Surface.gameObject.SetActive(true);
                double on = 0; int fo = 0;
                for (int i = 0; i < 120; i++) { yield return null; if (i > 30) { double g = Gpu(1); if (!double.IsNaN(g)) { on += g; fo++; } } }
                wv.Surface.gameObject.SetActive(false);
                double off = 0; int ff = 0;
                for (int i = 0; i < 120; i++) { yield return null; if (i > 30) { double g = Gpu(1); if (!double.IsNaN(g)) { off += g; ff++; } } }
                Debug.Log($"WATERTEST GPU frame {(fo > 0 ? on / fo : double.NaN):0.00} ms with the lake, {(ff > 0 ? off / ff : double.NaN):0.00} ms without");
            }
            wv.Surface.gameObject.SetActive(true);
            Assert.IsTrue(wv.Wet, "the lake is drawn");
            Assert.IsTrue(inWater, "the bike rode into the water");
            Assert.Greater(wv.Pushes - pushes0, 10, "the tyres pushed the water");
            Assert.Greater(steps, 30, "the wake ran");
        }

        static void Shot(string file, Vector3 from, Vector3 at, float fov)
        {
            var camGo = new GameObject("WaterCam");
            var cam = camGo.AddComponent<Camera>();
            camGo.AddComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
            cam.transform.position = from;
            cam.transform.LookAt(at);
            cam.fieldOfView = fov;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 5000f;
            var rt = new RenderTexture(1600, 900, 24);
            cam.targetTexture = rt;
            for (int i = 0; i < 8; i++) cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(1600, 900, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1600, 900), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            Directory.CreateDirectory(Shots);
            File.WriteAllBytes(Path.Combine(Shots, file), tex.EncodeToPNG());
            cam.targetTexture = null;
            Object.Destroy(rt);
            Object.Destroy(tex);
            Object.Destroy(camGo);
        }
    }
}
