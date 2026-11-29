using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Runout.Game;
using Runout.Sim;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// The Megascans grass on Unity's terrain details (World/Ground/GrassScatter.cs + WorldStreamer.ApplyGrass): the World
    /// scene in Green Hills, the bike held at the trail start, the near tiles loaded, then shots from riding height, down in
    /// the verge and from above, each with the grass and without (Logs/grass_*.png); tufts per tile and the frame time
    /// both ways. Needs the scans imported (Runout > Vegetation > Import Megascans), else it's skipped.
    /// Run: Tools/test_world.ps1 -Filter GrassTests (headless) or Tools/run_in_editor.ps1 -Filter GrassTests
    public class GrassTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");

        [UnityTest]
        public IEnumerator GrassShots([Values(-1, 1)] int biome)
        {
            if (Resources.Load<Runout.Game.Vegetation.ScanPlantSet>(Runout.Game.Vegetation.ScanPlantSet.PATH) == null)
                Assert.Ignore("no Megascans imported (Runout > Vegetation > Import Megascans)");
            // -1 = the World scene's own world (what Play shows), 1 = GREEN HILLS
            RideSetup.has = biome >= 0;
            RideSetup.seed = 4242;
            RideSetup.biome = System.Math.Max(0, biome);
            string pre = biome < 0 ? "grass_scene" : "grass_b" + biome;
            SceneManager.LoadScene("World");
            yield return null;
            yield return null;
            var world = Object.FindFirstObjectByType<WorldStreamer>();
            var host = Object.FindFirstObjectByType<SimHost>();
            var inp = new RideInput();
            inp.set("brake", 1.0);
            host.overrideInput = inp;
            float t = 0f;
            while (t < 8f) { t += Time.deltaTime; yield return null; }

            var terr = Object.FindObjectsByType<Terrain>(FindObjectsSortMode.None);
            int withGrass = 0; long tufts = 0;
            foreach (var tr in terr)
            {
                var td = tr.terrainData;
                if (td.detailPrototypes == null || td.detailPrototypes.Length == 0) continue;
                withGrass++;
                for (int k = 0; k < td.detailPrototypes.Length; k++)
                {
                    var l = td.GetDetailLayer(0, 0, td.detailWidth, td.detailHeight, k);
                    foreach (var v in l) tufts += v;
                }
            }
            Debug.Log($"GRASSTEST {pre} tiles {terr.Length}, with grass {withGrass}, tufts {tufts} ({(withGrass > 0 ? tufts / withGrass : 0)} a tile), stages {world.StageReport}");
            Assert.Greater(withGrass, 0, "near tiles carry grass");

            var drawn = Object.FindFirstObjectByType<BikeDraw>();
            Vector3 c = drawn.FollowPos;
            Vector3 fwd = drawn.FollowFwd; fwd.y = 0f; fwd.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, fwd);
            var views = new List<(string name, Vector3 at, Vector3 look, float fov)>
            {
                ("eye", c - fwd * 3.5f + Vector3.up * 1.8f, c + fwd * 20f, 60f),
                ("verge", c + fwd * 2f + side * 3.2f + Vector3.up * 0.7f, c + fwd * 10f + side * 4f, 60f),
                ("low", c + side * 6f + Vector3.up * 0.35f, c + side * 6f + fwd * 8f + Vector3.up * 0.2f, 55f),
                ("high", c - fwd * 10f + Vector3.up * 16f, c + fwd * 35f, 55f),
                ("chase", c - fwd * 7f + Vector3.up * 6f, c + fwd * 12f, 60f),
            };
            foreach (var v in views) Shot($"{pre}_{v.name}.png", v.at, v.look, v.fov);

            // frame time with / without (the main camera, standing)
            var on = new List<float>();
            for (int i = 0; i < 30; i++) yield return null;
            for (int i = 0; i < 150; i++) { yield return null; on.Add(Time.unscaledDeltaTime * 1000f); }
            foreach (var tr in terr) if (tr != null) tr.drawTreesAndFoliage = false;
            foreach (var v in views) Shot($"{pre}_{v.name}_off.png", v.at, v.look, v.fov);
            var off = new List<float>();
            for (int i = 0; i < 30; i++) yield return null;
            for (int i = 0; i < 150; i++) { yield return null; off.Add(Time.unscaledDeltaTime * 1000f); }
            foreach (var tr in terr) if (tr != null) tr.drawTreesAndFoliage = true;
            Debug.Log($"GRASSTEST frames with grass: {Med(on):0.00} ms median");
            Debug.Log($"GRASSTEST frames without: {Med(off):0.00} ms median");
            Debug.Log($"GRASSTEST shots in {Path.GetFullPath(Shots)}");
            RideSetup.has = false;
        }

        static float Med(List<float> l) { l.Sort(); return l.Count > 0 ? l[l.Count / 2] : float.NaN; }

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
