using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using Runout.Game;
using Runout.Sim;
using Runout.World;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// The berms on the world trail (TerrainField.berm_shape2 / berm_style, banks from TrailCourse._bank_need): the World
    /// scene, the strongest-banked bends in the first ~3 km found from the course's BT, the bike put 30 m before each one;
    /// per berm BERMTEST lines (the bank along the bend, the cross-section at its apex: height every 0.5 m from the inside
    /// edge to past the rim, the face angle there) and shots Logs/berm_<n>_<view>.png (rider's eye into it, from the inside
    /// across the face, low along the face, high). Options in Temp/berm_test.txt: "count [minBT]".
    /// Run: Tools/run_in_editor.ps1 -Filter BermTests
    public class BermTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");

        [UnityTest]
        public IEnumerator BermShots([Values(false, true)] bool old)
        {
            Runout.World.TerrainField.OLD_BERM3 = old;   // the same berms with Godot's berm v2 (_v2 shots) and v3
            string tag = old ? "_v2" : "";
            int count = 5; double minBt = 0.25;
            string opt = Path.Combine(Application.dataPath, "..", "Temp", "berm_test.txt");
            if (File.Exists(opt))
            {
                var p = File.ReadAllText(opt).Split(new[] { ' ', '\n', '\r', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
                if (p.Length > 0) int.TryParse(p[0], out count);
                if (p.Length > 1) double.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out minBt);
            }
            RideSetup.has = true; RideSetup.seed = 4242; RideSetup.biome = 1;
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
            var T = world.Tables; var f = world.Field; var sim = boot.Sim;
            int n = T.cX.Length;

            // the bends: local peaks of |BT| at least 40 m apart, the strongest first, within the first ~3 km
            var peaks = new List<int>();
            int lim = System.Math.Min(n - 20, 1500);
            for (int i = 20; i < lim; i++)
            {
                double b = System.Math.Abs(T.cBT[i]);
                if (b < minBt) continue;
                bool peak = true;
                for (int k = -10; k <= 10 && peak; k++) if (k != 0 && System.Math.Abs(T.cBT[i + k]) > b) peak = false;
                if (peak) peaks.Add(i);
            }
            peaks.Sort((a, b) => System.Math.Abs(T.cBT[b]).CompareTo(System.Math.Abs(T.cBT[a])));
            var pick = new List<int>();
            foreach (int i in peaks) { bool far = true; foreach (int j in pick) if (System.Math.Abs(i - j) < 20) far = false; if (far) pick.Add(i); if (pick.Count >= count) break; }
            Debug.Log($"BERMTEST {peaks.Count} berm peaks over {minBt} in the first {lim * 2} m; shooting {pick.Count}");
            Assert.Greater(pick.Count, 0, "berms on the trail");

            for (int bi = 0; bi < pick.Count; bi++)
            {
                int i = pick[bi];
                double tx = T.cTX[i], tz = T.cTZ[i];
                // across: + = the side the berm stands on (higher ground 3 m out)
                double ax = -tz, az = tx;
                double hp = f.height(T.cX[i] + ax * 3, T.cZ[i] + az * 3), hm = f.height(T.cX[i] - ax * 3, T.cZ[i] - az * 3);
                if (hm > hp) { ax = -ax; az = -az; }
                // the bank along the bend
                var sb = new StringBuilder();
                for (int k = -20; k <= 20; k += 2) sb.Append($"{System.Math.Abs(T.cBT[System.Math.Clamp(i + k, 0, n - 1)]) * 57.3:0} ");
                Debug.Log($"BERMTEST berm {bi} at s={i * 2} m ({T.cX[i]:0},{T.cZ[i]:0}) kind {T.cKD[i]} half-width {T.cW[i]:0.00} radius {1.0 / System.Math.Max(1e-4, System.Math.Abs(T.cKAP[i])):0} m, VA {world.Course.VA[i] * 3.6:0} km/h; bank deg along it (every 4 m, -40..+40 m): {sb}");
                double c0 = f.height(T.cX[i], T.cZ[i]);
                var sec = new StringBuilder(); var ang = new StringBuilder();
                double prev = double.NaN;
                for (double o = -3.0; o <= 8.0; o += 0.5)
                {
                    double h = f.height(T.cX[i] + ax * o, T.cZ[i] + az * o) - c0;
                    sec.Append($"{o:0.0}:{h:0.00} ");
                    if (!double.IsNaN(prev)) ang.Append($"{System.Math.Atan2(h - prev, 0.5) * 57.3:0} ");
                    prev = h;
                }
                Debug.Log($"BERMTEST{tag} berm {bi} section (offset:height from the centre): {sec}");
                Debug.Log($"BERMTEST{tag} berm {bi} face angle per 0.5 m: {ang}");

                int i0 = System.Math.Max(0, i - 15);
                double hd = System.Math.Atan2(-T.cTZ[i0], T.cTX[i0]);
                sim.reset_at(T.cX[i0], T.cZ[i0], hd);
                int full = (2 * world.radius + 1) * (2 * world.radius + 1);
                float tw = 0f, stable = 0f;
                while (tw < 30f && stable < 1.5f) { tw += Time.deltaTime; stable = world.NearTiles >= full ? stable + Time.deltaTime : 0f; yield return null; }
                sim.reset_at(T.cX[i0], T.cZ[i0], hd);
                for (int k = 0; k < 20; k++) yield return null;

                Vector3 W(double x, double z, double up) => GodotSpace.P(new Vector3((float)x, (float)(f.height(x, z) + up), (float)z));
                double cx = T.cX[i], cz = T.cZ[i];
                Vector3 apex = W(cx + ax * 2.0, cz + az * 2.0, 0.6);
                int ie = System.Math.Min(n - 1, i0 + 3);
                Shot($"berm_{bi}_eye{tag}.png", W(T.cX[ie], T.cZ[ie], 1.9), apex, 60f);
                Shot($"berm_{bi}_inside{tag}.png", W(cx - ax * 9, cz - az * 9, 1.4), apex, 55f);
                Shot($"berm_{bi}_low{tag}.png", W(cx - ax * 1.5 - tx * 9, cz - az * 1.5 - tz * 9, 0.4), W(cx + ax * 1.5 + tx * 6, cz + az * 1.5 + tz * 6, 0.8), 50f);
                Shot($"berm_{bi}_high{tag}.png", W(cx - ax * 14, cz - az * 14, 12), W(cx + ax * 2, cz + az * 2, 0), 50f);
            }
            Debug.Log($"BERMTEST shots in {Path.GetFullPath(Shots)}");
            RideSetup.has = false;
            Runout.World.TerrainField.OLD_BERM3 = false;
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
