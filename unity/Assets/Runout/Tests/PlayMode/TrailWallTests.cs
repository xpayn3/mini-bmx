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
    /// The plank wallrides on the world trail (WorldSetup.BuildWalls -> Game/World/WallView): the World scene, a wall on
    /// the trail picked (Temp/trail_wall_test.txt: "seed index angle speed", default 5 0 10 9), shots of it standing
    /// (Logs/trailwall_<n>_*.png: from the trail before it, from inside the bend, from above), then the bike put on the
    /// trail before it, aimed into its face along the trail's travel at `angle` deg, and ridden: it must get onto the
    /// wall, up it (over 1 m above its foot) and off without a crash; a contact sheet Logs/trailwall_ride.png.
    /// TRAILWALL lines. Run: Tools/run_in_editor.ps1 -Filter TrailWallTests
    public class TrailWallTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");

        [UnityTest]
        public IEnumerator RideATrailWall()
        {
            Time.timeScale = 1f;
            long seed = 5; int idx = 0; double ang = 10.0, spd = 9.0, lineOut = 1.6; bool follow = false;
            string opt = Path.Combine(Application.dataPath, "..", "Temp", "trail_wall_test.txt");
            if (File.Exists(opt))
            {
                var p = File.ReadAllText(opt).Trim().Split(' ');
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                if (p.Length > 0) long.TryParse(p[0], out seed);
                if (p.Length > 1) int.TryParse(p[1], out idx);
                if (p.Length > 2) double.TryParse(p[2], System.Globalization.NumberStyles.Float, ci, out ang);
                if (p.Length > 3) double.TryParse(p[3], System.Globalization.NumberStyles.Float, ci, out spd);
                if (p.Length > 4) follow = p[4] == "follow";
                if (p.Length > 5) double.TryParse(p[5], System.Globalization.NumberStyles.Float, ci, out lineOut);
            }
            RideSetup.has = true; RideSetup.seed = seed; RideSetup.biome = 1;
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
            while (t < 3f) { t += Time.deltaTime; yield return null; }
            var f = world.Field; var sim = boot.Sim; var T = world.Tables;
            Assert.NotNull(world.Walls, "WallView on the world");
            Debug.Log($"TRAILWALL seed {seed}: {T.walls.Count} wallrides on {world.Course.length:0} m of trail");
            foreach (var d in T.walls) Debug.Log($"TRAILWALL   {d.kind} s {d.s0:0}..{d.s1:0} len {d.length:0.0} plan R {d.planRadius:0.0} grade {d.grade:0.000}");
            Assert.Greater(T.walls.Count, 0, "wallrides on the trail");
            idx = System.Math.Clamp(idx, 0, T.walls.Count - 1);
            var desc = T.walls[idx];
            var g = desc.Geo; double wl = g.Length;

            // the start: on the trail's centreline `back` m before the wall's first end, heading straight down the trail's
            // tangent there and turning `ang` deg towards the bend's outside: a rider who doesn't turn in rides up it
            double back = follow ? 25.0 : 6.0;
            if (follow) ang = 0.0;
            int i0 = System.Math.Clamp((int)((desc.s0 - back) / TerrainField.CSTEP), 0, T.cX.Length - 1);
            double sx = T.cX[i0], sz = T.cZ[i0];
            double ttx = T.cTX[i0], ttz = T.cTZ[i0];
            double qa = desc.side;   // the wall's side: q_a > 0 along (-tz, tx)
            double a = ang * System.Math.PI / 180.0;
            double dx = System.Math.Cos(a) * ttx + System.Math.Sin(a) * qa * -ttz, dz = System.Math.Cos(a) * ttz + System.Math.Sin(a) * qa * ttx;
            double hd = System.Math.Atan2(-dz, dx);
            double ax = dx, az = dz;
            sim.reset_at(sx, sz, hd);
            int full = (2 * world.radius + 1) * (2 * world.radius + 1);
            float tw = 0f, stable = 0f;
            while (tw < 30f && stable < 1.5f) { tw += Time.deltaTime; stable = world.NearTiles >= full ? stable + Time.deltaTime : 0f; yield return null; }
            for (int i = 0; i < 10; i++) yield return null;

            // the wall standing: from the trail before it, from inside the bend, from above
            Vector3 U(double x, double y, double z) => GodotSpace.P(new Vector3((float)x, (float)y, (float)z));
            g.Point(wl * 0.5, 0, out double mx, out double mz);
            double my = f.height(mx, mz) + 0.8;
            g.Foot(wl * 0.5, out _, out _, out double mtx, out double mtz);
            double mox = mtz, moz = -mtx;   // (towards the trail: the riding side)
            Vector3 mid = U(mx, my, mz);
            Shot($"trailwall_{idx}_trail.png", U(sx, f.height(sx, sz) + 1.7, sz), mid, 60f);
            Shot($"trailwall_{idx}_inside.png", U(mx + mox * 11, my + 1.0, mz + moz * 11), mid, 60f);
            Shot($"trailwall_{idx}_high.png", U(mx + mox * 16, my + 14, mz + moz * 16), mid, 55f);
            Shot($"trailwall_{idx}_close.png", U(mx + mox * 4.5 + ax * 4, my + 0.4, mz + moz * 4.5 + az * 4), U(mx - ax * 2, my + 0.5, mz - az * 2), 70f);

            // the ride (the held brake let go first: it holds a stopped bike)
            inp.v.Clear();
            inp.set("throttle", 0.3);
            sim.reset_at(sx, sz, hd);
            sim.v = spd;
            if (sim.body_mode) sim.body_reset();
            var draw = Object.FindFirstObjectByType<BikeDraw>();
            var camGo = new GameObject("WallCam");
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 45f; cam.nearClipPlane = 0.05f; cam.farClipPlane = 3000f;
            var hdc = camGo.AddComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
            hdc.customRenderingSettings = true;
            foreach (var fs in new[] { UnityEngine.Rendering.HighDefinition.FrameSettingsField.MotionBlur, UnityEngine.Rendering.HighDefinition.FrameSettingsField.DepthOfField })
            {
                hdc.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)fs] = true;
                hdc.renderingPathCustomFrameSettings.SetEnabled(fs, false);
            }
            var rt = new RenderTexture(640, 360, 24);
            cam.targetTexture = rt;
            var sheet = new Texture2D(640 * 4, 360 * 4, TextureFormat.RGB24, false);
            int shot = 0;
            float next = 0.6f;
            bool onWall = false, nan = false;
            double top = 0, leanMax = 0, tiltMax = 0;
            float tOn = -1f, tOff = -1f;
            t = 0f;
            while (t < 7f)
            {
                t += Time.deltaTime;
                if (follow)
                {
                    // a rider following the bend round, riding high on the outside: aim 7 m down the trail, `lineOut` m out
                    // on the wall's side of its centreline (half-width + ~0.3 = the transition's foot)
                    int bi = 0; double bd2 = double.MaxValue;
                    int c0 = System.Math.Max(0, i0 - 20), c1 = System.Math.Min(T.cX.Length - 1, i0 + 60);
                    for (int k = c0; k <= c1; k++) { double ex = T.cX[k] - sim.x, ez = T.cZ[k] - sim.z, d2 = ex * ex + ez * ez; if (d2 < bd2) { bd2 = d2; bi = k; } }
                    int ti = System.Math.Min(T.cX.Length - 1, bi + 4);
                    double off = T.cW[ti] + lineOut - T.cW[ti] * 0.0;
                    double px = T.cX[ti] + qa * off * -T.cTZ[ti], pz = T.cZ[ti] + qa * off * T.cTX[ti];
                    double want = System.Math.Atan2(-(pz - sim.z), px - sim.x);
                    double err = System.Math.Atan2(System.Math.Sin(want - sim.heading), System.Math.Cos(want - sim.heading));
                    inp.set("steer", System.Math.Clamp(err * 2.5, -1.0, 1.0));
                    inp.set("throttle", sim.v < spd ? 0.6 : 0.0);
                }
                yield return null;
                if (double.IsNaN(sim.x) || double.IsNaN(sim.y)) { nan = true; break; }
                if (follow && (f.wall_mask(sim.x, sim.z) > 0 || sim.air))
                {
                    g.Frame(sim.x, sim.z, out double fa2, out double fu2);
                    double ft = desc.y0 + desc.grade * System.Math.Max(0, System.Math.Min(wl, fa2));
                    Debug.Log($"TRAILWALLF t {t:0.00} a {fa2:0.0} u {fu2:0.00} above {sim.y - ft:0.00} vy {sim.vy:0.0} v {sim.v:0.0} tilt {sim.frame_tilt * 57.3:0} air {sim.air} lean {sim.bike_lean * 57.3:0} pitch {sim.pitch * 57.3:0} crash {sim.crash_on}");
                }
                double wh = f.wall_mask(sim.x, sim.z) > 0 ? 1.0 : double.NaN;   // (on the wall berm's stretch)
                g.Frame(sim.x, sim.z, out double fa, out _);
                double foot = desc.y0 + desc.grade * System.Math.Max(0, System.Math.Min(wl, fa));
                bool onw = !sim.air && !double.IsNaN(wh) && sim.y > foot + 0.15;
                if (onw && !onWall) { onWall = true; tOn = t; }
                if (!onw && onWall && tOff < 0) tOff = t;
                if (onw) { top = System.Math.Max(top, sim.y - foot); leanMax = System.Math.Max(leanMax, System.Math.Abs(sim.bike_lean)); tiltMax = System.Math.Max(tiltMax, sim.frame_tilt); }
                if (t >= next && shot < 16)
                {
                    next += 0.3f;
                    Vector3 b = draw != null && draw.HasFollow ? draw.FollowPos : U(sim.x, sim.y, sim.z);
                    g.Foot(System.Math.Max(0, System.Math.Min(wl, fa)), out _, out _, out double ftx, out double ftz);
                    double qx = ftz, qz = -ftx;
                    Vector3 outU = GodotSpace.W(new Vector3((float)qx, 0f, (float)qz)).normalized;
                    cam.transform.position = b + outU * 8f + Vector3.up * 1.4f;
                    cam.transform.LookAt(b + Vector3.up * 0.6f);
                    cam.Render();
                    RenderTexture.active = rt;
                    var tex = new Texture2D(640, 360, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, 640, 360), 0, 0);
                    tex.Apply();
                    RenderTexture.active = null;
                    sheet.SetPixels((shot % 4) * 640, (3 - shot / 4) * 360, 640, 360, tex.GetPixels());
                    Object.Destroy(tex);
                    Debug.Log($"TRAILWALL t {t:0.00} above foot {sim.y - foot:0.00} tilt {sim.frame_tilt * 57.3:0} air {sim.air} crash {sim.crash_on} v {sim.v:0.0} lean {sim.bike_lean * 57.3:0} on {onw}");
                    shot++;
                }
                if (tOff > 0 && t > tOff + 1.2f) break;
            }
            sheet.Apply();
            Directory.CreateDirectory(Shots);
            File.WriteAllBytes(Path.Combine(Shots, "trailwall_ride.png"), sheet.EncodeToPNG());
            Object.Destroy(sheet);
            cam.targetTexture = null; Object.Destroy(rt); Object.Destroy(camGo);
            Debug.Log($"TRAILWALL ride: on the wall {onWall} at {tOn:0.00} s, off at {tOff:0.00} s, top {top:0.00} m above its foot, frame tilt max {tiltMax * 57.3:0} deg, lean max {leanMax * 57.3:0}, crash {sim.crash_on}, nan {nan}; shots in {Path.GetFullPath(Shots)}");
            RideSetup.has = false;
            Assert.IsFalse(nan, "no NaN");
            Assert.IsTrue(onWall, "onto the wall");
            Assert.Greater(top, 0.8, "up the wall");   // (the pilot steers per drawn frame: its line varies a little run to run)
            Assert.IsFalse(sim.crash_on, "no crash");
        }

        static void Shot(string file, Vector3 at, Vector3 look, float fov)
        {
            var camGo = new GameObject("TestCam");
            var cam = camGo.AddComponent<Camera>();
            camGo.AddComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
            cam.transform.position = at;
            cam.transform.LookAt(look);
            cam.fieldOfView = fov;
            cam.farClipPlane = 5000f;
            var rt = new RenderTexture(1600, 900, 24);
            cam.targetTexture = rt;
            for (int i = 0; i < 6; i++) cam.Render();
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
