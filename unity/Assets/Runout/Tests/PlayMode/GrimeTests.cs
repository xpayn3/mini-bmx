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
    /// The frame's dust / mud masks: the bike stands in the world, BikeGrime bakes its masks, then side shots of the frame
    /// at each level (clean, dusty, fresh mud, dried + fresh, wet, the masks themselves). Shots in Logs/grime_*.png,
    /// GRIMETEST lines. Options in Temp/grime_test.txt (key=value per line): dust, mud, old, wet, flake, dist, side (-1 / 1).
    public sealed class GrimeTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");

        static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        [UnityTest]
        public IEnumerator FrameGrimeShots()
        {
            SceneManager.LoadScene("World");
            yield return Frames(30);
            var rb = Object.FindFirstObjectByType<RideBootstrap>();
            var host = Object.FindFirstObjectByType<SimHost>();
            for (int i = 0; i < 300 && rb.Sim == null; i++) yield return null;
            var inp = new RideInput();
            inp.set("brake", 1.0);
            host.overrideInput = inp;
            BikeGrime g = null;
            for (int i = 0; i < 600 && (g == null || !g.Ready); i++) { g = Object.FindFirstObjectByType<BikeGrime>(); yield return null; }
            Assert.IsNotNull(g, "the bike has a BikeGrime");
            Assert.IsTrue(g.Ready, "BikeGrime set up (shader + masks)");
            Debug.Log("GRIMETEST " + g.BakeLog);
            g.simulate = false;
            yield return Frames(60);   // settle
            Debug.Log($"GRIMETEST ground (linear) {g.ground} sRGB {g.ground.gamma} sandy {g.sandy:0.00}");

            var opt = new System.Collections.Generic.Dictionary<string, float>();
            string of = Path.Combine(Application.dataPath, "..", "Temp", "grime_test.txt");
            if (File.Exists(of))
                foreach (var line in File.ReadAllLines(of))
                {
                    var kv = line.Split('=');
                    if (kv.Length == 2 && float.TryParse(kv[1].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f)) opt[kv[0].Trim()] = f;
                }
            float O(string k, float d) => opt.TryGetValue(k, out float v) ? v : d;

            // mask stats over the paint parts
            int n = 0; float sR = 0, sG = 0, sB = 0, sA = 0;
            foreach (var mf in g.GetComponentsInChildren<MeshFilter>())
                if (mf.sharedMesh != null && mf.sharedMesh.name.EndsWith("_grime"))
                    foreach (var c in mf.sharedMesh.colors32) { sR += c.r; sG += c.g; sB += c.b; sA += c.a; n++; }
            Assert.Greater(n, 0, "the paint parts got their masks");
            Debug.Log($"GRIMETEST masks over {n} vertices: spray {sR / n / 255f:0.00} crevice {sG / n / 255f:0.00} low {sB / n / 255f:0.00} edge {sA / n / 255f:0.00}");

            var bv = g.GetComponent<BikeView>();
            BikeGrimeBake.Axes(bv != null && bv.model != null ? bv.model : g.transform, out Vector3 bf, out Vector3 bu, out Vector3 bs);
            var wheels = BikeGrimeBake.FindWheels(bv.model);
            Vector3 mid = wheels.Count == 2 ? (wheels[0].centre + wheels[1].centre) * 0.5f : bv.model.position;
            float dist = O("dist", 2.3f), side = O("side", 1f);
            Vector3 at = mid + bu * 0.2f;
            Vector3 from = at + bs * dist * side + bu * 0.25f - bf * 0.1f;
            Vector3 fromRear = at - bf * 1.5f + bs * 1.1f * side + bu * 0.55f;
            Debug.Log($"GRIMETEST wheels {wheels.Count}: r {(wheels.Count > 0 ? wheels[0].radius : 0f):0.000} half width {(wheels.Count > 0 ? wheels[0].halfWidth : 0f):0.000}");

            void Set(float d, float m, float o, float w, float fl, int view) { g.dust = d; g.mud = m; g.mudOld = o; g.wet = w; g.flake = fl; g.view = view; }
            Set(0, 0, 0, 0, 0, 0); yield return null; Shot("grime_clean.png", from, at, 40f);
            Set(1, 0, 0, 0, 0, 1); yield return null; Shot("grime_mask_rgb.png", from, at, 40f);
            Set(1, 0, 0, 0, 0, 2); yield return null; Shot("grime_mask_edge.png", from, at, 40f);
            Set(0.8f, 0, 0, 0, 0, 0); yield return null; Shot("grime_dust.png", from, at, 40f);
            Set(1f, 0.45f, 0, 0, 0, 0); yield return null; Shot("grime_mud_fresh.png", from, at, 40f);
            Set(1f, 0.75f, 0.5f, 0, 0.25f, 0); yield return null; Shot("grime_mud_dried.png", from, at, 40f);
            Shot("grime_mud_rear.png", fromRear, at, 40f);
            Shot("grime_mud_close.png", at + bs * 0.9f * side + bu * 0.05f - bf * 0.1f, at - bu * 0.1f - bf * 0.1f, 35f);
            Set(0.3f, 0.6f, 0.2f, 1f, 0, 0); yield return null; Shot("grime_wet.png", from, at, 40f);
            Set(O("dust", 1f), O("mud", 0.6f), O("old", 0.35f), O("wet", 0f), O("flake", 0.2f), 0); yield return null;
            Shot("grime_custom.png", from, at, 40f);
            host.overrideInput = null;
        }

        static void Shot(string file, Vector3 from, Vector3 at, float fov)
        {
            var camGo = new GameObject("GrimeCam");
            var cam = camGo.AddComponent<Camera>();
            camGo.AddComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
            cam.transform.position = from;
            cam.transform.LookAt(at);
            cam.fieldOfView = fov;
            cam.nearClipPlane = 0.02f;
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
            Object.Destroy(tex); Object.Destroy(rt); Object.Destroy(camGo);
        }
    }
}
