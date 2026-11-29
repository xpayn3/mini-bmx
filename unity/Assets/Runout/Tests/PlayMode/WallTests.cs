using System.Collections;
using System.IO;
using NUnit.Framework;
using Runout.Game;
using Runout.Levels;
using Runout.Sim;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// Wall riding in the Playground (BikeSim.Wall.cs on PlaygroundWorld's wallrides): the bike started on the flat, aimed at
    /// the wallride at 20 deg, coasting; it must go onto the wall, up its face and back off without crashing, the drawn bike
    /// lying on the wall (its wheels on the surface). Shots every 0.25 s in Logs/wall_*.png from out in front of the wall
    /// + a contact sheet. WALLTEST lines. Run: Tools/run_in_editor.ps1 -Filter WallTests
    public class WallTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");

        [UnityTest]
        public IEnumerator RideTheWallride()
        {
            Time.timeScale = 1f;   // (a paused menu left from an earlier test would stop the ride)
            SceneManager.LoadScene("Playground");
            yield return null;
            yield return null;
            var world = Object.FindFirstObjectByType<PlaygroundWorld>();
            var host = Object.FindFirstObjectByType<SimHost>();
            var boot = host.GetComponent<RideBootstrap>();
            var sim = boot.Sim;
            Assert.IsTrue(world.Walls.Count > 0, "wallrides in the playground");
            var w = world.Walls[0];
            string wid = File.Exists(Path.Combine(Application.dataPath, "..", "Temp", "wall_test.txt")) ? (File.ReadAllText(Path.Combine(Application.dataPath, "..", "Temp", "wall_test.txt")).Trim().Split(' ') is var pp && pp.Length > 2 ? pp[2] : "") : "";
            foreach (var ww in world.Walls) if (ww.id == wid) w = ww;
            var inp = new RideInput();
            host.overrideInput = inp;
            double ang = 45.0, spd = 8.0;
            if (File.Exists(Path.Combine(Application.dataPath, "..", "Temp", "wall_test.txt")))
            {
                var parts = File.ReadAllText(Path.Combine(Application.dataPath, "..", "Temp", "wall_test.txt")).Trim().Split(' ');
                ang = double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture); spd = double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            }
            V3 s = PlaygroundWorld.WallSpawn(w, ang, 10.0);
            sim.reset_at(s.x, s.z, s.y);
            for (int i = 0; i < 3; i++) yield return null;
            sim.v = spd;
            if (sim.body_mode) sim.body_reset();   // (the 3D ride keeps its own velocity: start it again at that speed)
            var draw = Object.FindFirstObjectByType<BikeDraw>();

            var camGo = new GameObject("WallCam");
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 40f;
            cam.nearClipPlane = 0.05f; cam.farClipPlane = 3000f;
            {
                var hd = camGo.AddComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
                hd.customRenderingSettings = true;
                foreach (var fs in new[] { UnityEngine.Rendering.HighDefinition.FrameSettingsField.MotionBlur, UnityEngine.Rendering.HighDefinition.FrameSettingsField.DepthOfField })
                {
                    hd.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)fs] = true;
                    hd.renderingPathCustomFrameSettings.SetEnabled(fs, false);
                }
            }
            var rt = new RenderTexture(640, 360, 24);
            cam.targetTexture = rt;
            Directory.CreateDirectory(Shots);
            var sheet = new Texture2D(640 * 4, 360 * 4, TextureFormat.RGB24, false);
            int shot = 0;
            float next = 0.4f, t = 0f;
            bool onWall = false, nan = false;
            double top = 0, leanMax = 0;
            float tOn = -1f, tOff = -1f;
            while (t < 6.5f)
            {
                t += Time.deltaTime;
                yield return null;
                if (double.IsNaN(sim.x) || double.IsNaN(sim.y) || double.IsNaN(sim.bike_lean)) { nan = true; break; }
                // on the wall: the ride on its surface
                bool onw = (!sim.air && sim.y > 0.15 && !double.IsNaN(w.Height(sim.x, sim.z)));
                if (onw && !onWall) { onWall = true; tOn = t; }
                if (!onw && onWall && tOff < 0) tOff = t;
                if (onw) { top = System.Math.Max(top, sim.y); leanMax = System.Math.Max(leanMax, System.Math.Abs(sim.bike_lean)); }
                if (t >= next && shot < 16)
                {
                    next += 0.3f;
                    // from out in front of the wall, level with the bike, 9 m off
                    Vector3 b = draw != null && draw.HasFollow ? draw.FollowPos : GodotSpace.P(new Vector3((float)sim.x, (float)sim.y, (float)sim.z));
                    w.Frame(sim.x, sim.z, out double fa, out _); w.OutAt(System.Math.Max(0, System.Math.Min(w.length, fa)), out double ox, out double oz);
                    Vector3 outU = GodotSpace.W(new Vector3((float)ox, 0f, (float)oz)).normalized;
                    cam.transform.position = b + outU * 9f + Vector3.up * 1.2f;
                    cam.transform.LookAt(b + Vector3.up * 0.6f);
                    cam.Render();
                    RenderTexture.active = rt;
                    var tex = new Texture2D(640, 360, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, 640, 360), 0, 0);
                    tex.Apply();
                    RenderTexture.active = null;
                    File.WriteAllBytes(Path.Combine(Shots, $"wall_{shot:00}.png"), tex.EncodeToPNG());
                    sheet.SetPixels((shot % 4) * 640, (3 - shot / 4) * 360, 640, 360, tex.GetPixels());
                    Object.Destroy(tex);
                    Debug.Log($"WALLTEST t {t:0.00} steps {host.Stepper.Steps} timeScale {Time.timeScale} tilt {sim.frame_tilt * 57.3:0} air {sim.air} crash {sim.crash_on} pos ({sim.x:0.00},{sim.y:0.00},{sim.z:0.00}) v {sim.v:0.0} heading {sim.heading * 57.3:0} pitch {sim.pitch * 57.3:0} lean {sim.bike_lean * 57.3:0} N {sim.body_n_f + sim.body_n_r:0} grip {sim.body_grip_f:0.00}");
                    shot++;
                }
                if (tOff > 0 && t > tOff + 1.5f) break;
            }
            sheet.Apply();
            File.WriteAllBytes(Path.Combine(Shots, "wall_sheet.png"), sheet.EncodeToPNG());
            Object.Destroy(sheet);
            cam.targetTexture = null; Object.Destroy(rt); Object.Destroy(camGo);
            Debug.Log($"WALLTEST on wall {onWall} at {tOn:0.00} s, off at {tOff:0.00} s , top {top:0.00} m, lean max {leanMax * 57.3:0} deg, crash {sim.crash_on}, nan {nan}; shots in {Path.GetFullPath(Shots)}");
            // the F8 ride log: the steps just ridden, saved and readable
            string logf = RideLog.Save("WallTests");
            var lines = File.ReadAllLines(logf);
            Debug.Log($"WALLTEST ridelog {logf} rows {lines.Length - 1} cols {lines[0].Split(',').Length}");
            Assert.Greater(lines.Length, 300, "ride log rows");
            Assert.IsFalse(nan, "no NaN");
            Assert.IsTrue(onWall, "onto the wall");
            Assert.Greater(top, 1.0, "up the wall");
            Assert.IsFalse(sim.crash_on, "no crash");
        }
    }
}
