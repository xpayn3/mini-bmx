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
    /// The ride's dust + grit (Game/Fx/RideDust, SmokeSim, SmokePass, Grit): the World scene, the bike ridden flat out down
    /// the trail, then a skidding turn. The sim must run and hold dust (no bad cells), grit must be thrown, the pass must
    /// draw (DUSTTEST lines). Shots in Logs/dust_*.png (chase / side / behind / the skid).
    /// Options in Temp/dust_test.txt: "secs kmh" (how long to ride first, the start speed).
    /// Run: Tools/run_in_editor.ps1 -Filter DustTests
    public class DustTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");

        [UnityTest]
        public IEnumerator RideAndSkid()
        {
            float rideSecs = 6f, kmh = 30f;
            string opt = Path.Combine(Application.dataPath, "..", "Temp", "dust_test.txt");
            if (File.Exists(opt))
            {
                var a = File.ReadAllText(opt).Split(new[] { ' ', '\n', '\r' }, System.StringSplitOptions.RemoveEmptyEntries);
                if (a.Length > 0) float.TryParse(a[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out rideSecs);
                if (a.Length > 1) float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out kmh);
            }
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
            var sim = boot.Sim;
            var dust = boot.GetComponent<RideDust>();
            Assert.NotNull(dust, "RideDust on the ride");
            Debug.Log($"DUSTTEST start: sim={(dust.Sim != null && dust.Sim.Ok)} grit={(dust.Grit != null && dust.Grit.Ok)} surf={sim.surf}");
            Shot(dust, sim, "dust_0_before.png", 0);
            var s = world.Spawn();
            sim.reset_at(s.x, s.z, s.heading);
            sim.v = kmh / 3.6;
            inp.v.Clear();
            inp.set("throttle", 1.0);
            float t = 0f, logT = 0f;
            int shot = 1;
            double maxSum = 0;
            while (t < rideSecs)
            {
                t += Time.deltaTime; logT += Time.deltaTime;
                // keep on the trail: steer to the course's heading a little way on
                if (logT >= 1f)
                {
                    logT = 0f;
                    var pr = dust.Sim != null ? dust.Sim.Probe() : (0, 0f, -1);
                    maxSum = System.Math.Max(maxSum, pr.sum);
                    Debug.Log($"DUSTTEST t={t:0.0} v={sim.v * 3.6:0} km/h surf={sim.surf} air={sim.air} active={dust.Sim?.Active} steps={dust.Sim?.StepsTotal} dust_sum={pr.sum:0.0} dust_max={pr.max:0.00} bad={pr.bad} grit={dust.Grit?.Spawned} pass_frames={PassDrawn(dust)}");
                }
                if (t > shot * rideSecs / 3f && shot <= 3) { Shot(dust, sim, $"dust_{shot}_ride.png", shot - 1); shot++; }
                yield return null;
            }
            // a skidding turn: rear brake + full lock
            inp.v.Clear();
            inp.set("brake_rear", 1.0);
            inp.set("steer", 0.7);
            float ts = 0f;
            while (ts < 1.2f) { ts += Time.deltaTime; yield return null; }
            var pk = dust.Sim != null ? dust.Sim.Probe() : (0, 0f, -1);
            Debug.Log($"DUSTTEST skid: v={sim.v * 3.6:0} km/h dust_sum={pk.sum:0.0} max={pk.max:0.00} bad={pk.bad} grit={dust.Grit?.Spawned}");
            Shot(dust, sim, "dust_4_skid.png", 0);
            Shot(dust, sim, "dust_5_skid_side.png", 1);
            inp.v.Clear();
            inp.set("brake", 1.0);
            float tr = 0f;
            while (tr < 1.5f) { tr += Time.deltaTime; yield return null; }
            Shot(dust, sim, "dust_6_after.png", 2);
            var pa = dust.Sim != null ? dust.Sim.Probe() : (0, 0f, -1);
            Debug.Log($"DUSTTEST end: dust_sum={pa.sum:0.0} bad={pa.bad} grit={dust.Grit?.Spawned} max_sum={maxSum:0.0}");
            Assert.Greater(System.Math.Max(maxSum, pk.sum), 1.0, "dust in the air");
            Assert.AreEqual(0, pa.bad, "no bad cells");
        }

        static int PassDrawn(RideDust d)
        {
            var vol = d.GetComponentInChildren<UnityEngine.Rendering.HighDefinition.CustomPassVolume>();
            if (vol == null) return -1;
            foreach (var p in vol.customPasses) if (p is SmokePass sp) return sp.Drawn;
            return -2;
        }

        /// view 0: chase (behind, above), 1: side, 2: behind low
        static void Shot(RideDust dust, BikeSim sim, string file, int view)
        {
            var f = new Vector3((float)sim.fwd().x, 0f, -(float)sim.fwd().z).normalized;
            var side = Vector3.Cross(Vector3.up, f);
            Vector3 at = GodotSpace.P(new Vector3((float)sim.x, (float)sim.y, (float)sim.z)) + Vector3.up * 0.7f;
            Vector3 from = view == 0 ? at - f * 5.5f + Vector3.up * 1.8f + side * 1.2f
                : view == 1 ? at + side * 6f - f * 2.5f + Vector3.up * 0.6f
                : at - f * 4f + Vector3.up * 0.4f - side * 0.8f;
            Vector3 look = view == 1 ? at - f * 2.5f : at - f * 1.0f;
            var camGo = new GameObject("DustCam");
            var cam = camGo.AddComponent<Camera>();
            camGo.AddComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
            cam.transform.position = from;
            cam.transform.LookAt(look);
            cam.fieldOfView = 55f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 5000f;
            var rt = new RenderTexture(1600, 900, 24);
            cam.targetTexture = rt;
            for (int i = 0; i < 12; i++) cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(1600, 900, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1600, 900), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            Directory.CreateDirectory(Shots);
            File.WriteAllBytes(Path.Combine(Shots, file), tex.EncodeToPNG());
            Object.Destroy(tex); Object.Destroy(rt); Object.Destroy(camGo);
        }
    }
}
