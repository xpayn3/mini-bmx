using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
            var gv = world.GetComponent<GrassView>();
            Assert.NotNull(gv, "GrassView on the WorldStreamer");
            Debug.Log($"GRASSTEST {pre} tiles {terr.Length}, tufts held {gv.Held}, stages {world.StageReport}");
            Assert.Greater(gv.Held, 0, "near tiles carry grass");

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
            foreach (var v in views) { Shot($"{pre}_{v.name}.png", v.at, v.look, v.fov); Debug.Log($"GRASSTEST {pre} {v.name}: {gv.Drawn} tufts drawn, {gv.DrawnTris / 1e6:0.00} M triangles"); }

            // frame time with / without (the main camera, standing)
            var on = new List<float>();
            for (int i = 0; i < 30; i++) yield return null;
            for (int i = 0; i < 150; i++) { yield return null; on.Add(Time.unscaledDeltaTime * 1000f); }
            gv.show = false;
            foreach (var v in views) Shot($"{pre}_{v.name}_off.png", v.at, v.look, v.fov);
            var off = new List<float>();
            for (int i = 0; i < 30; i++) yield return null;
            for (int i = 0; i < 150; i++) { yield return null; off.Add(Time.unscaledDeltaTime * 1000f); }
            gv.show = true;
            Debug.Log($"GRASSTEST frames with grass: {Med(on):0.00} ms median");
            Debug.Log($"GRASSTEST frames without: {Med(off):0.00} ms median");
            Debug.Log($"GRASSTEST shots in {Path.GetFullPath(Shots)}");
            RideSetup.has = false;
        }

        /// The plants of each biome (GrassScatter.BiomeOf / Spread + GrassView's families): for each of meadow, dry, desert,
        /// cold, wet and forest, the nearest trail spot (of seeds 4242, 5, 12, 2, 7, 31, 123) where that family grows, the bike held
        /// there, then a riding-height and a verge shot (Logs/grass_bio_<biome>_*.png) + the tufts / bushes near.
        /// Run: Tools/run_in_editor.ps1 -Filter GrassBiomes
        [UnityTest]
        public IEnumerator GrassBiomes()
        {
            if (Resources.Load<Runout.Game.Vegetation.ScanPlantSet>(Runout.Game.Vegetation.ScanPlantSet.PATH) == null)
                Assert.Ignore("no Megascans imported");
            string[] names = { "meadow", "dry", "desert", "cold", "wet", "forest" };
            var found = new bool[Runout.World.GrassScatter.BIOMES];
            foreach (int seed in new[] { 4242, 5, 12, 2, 7, 31, 123 })
            {
                if (found.All(b => b)) break;
                RideSetup.has = true; RideSetup.seed = seed; RideSetup.biome = 0;
                SceneManager.LoadScene("World");
                yield return null;
                yield return null;
                var world = Object.FindFirstObjectByType<WorldStreamer>();
                var boot = Object.FindFirstObjectByType<RideBootstrap>();
                var host = Object.FindFirstObjectByType<SimHost>();
                var inp = new RideInput();
                inp.set("brake", 1.0);
                host.overrideInput = inp;
                float t = 0f;
                while (t < 3f) { t += Time.deltaTime; yield return null; }
                var f = world.Field;
                var tb = world.Tables;
                // trail points, every ~10th, from the start on: the first of each family (well inside it: 4 points round agree)
                for (int i = 0; i < tb.cX.Length; i += 5)
                {
                    double x = tb.cX[i], z = tb.cZ[i];
                    f.biome(x + 5, z);
                    int bio = Runout.World.GrassScatter.BiomeOf(f, 0.0);
                    if (found[bio]) continue;
                    if (f.height(x, z) < Runout.World.TerrainField.WATER + 1.0) continue;   // (a trail point in a lake)
                    bool sure = true;
                    foreach (var (ox, oz) in new[] { (20.0, 0.0), (-20.0, 0.0), (0.0, 20.0), (0.0, -20.0) })
                    {
                        f.biome(x + ox, z + oz);
                        if (Runout.World.GrassScatter.BiomeOf(f, 0.0) != bio) { sure = false; break; }
                    }
                    if (!sure) continue;
                    found[bio] = true;
                    double hd = System.Math.Atan2(-tb.cTZ[i], tb.cTX[i]);
                    boot.Sim.reset_at(x, z, hd);
                    boot.Sim.v = 0;
                    var gv = world.GetComponent<GrassView>();
                    // a long jump: wait for the land and its plants to stream in round the bike (up to 40 s)
                    t = 0f;
                    bool Under()
                    {
                        var bp = Object.FindFirstObjectByType<BikeDraw>().FollowPos;
                        foreach (var te in Terrain.activeTerrains)
                        {
                            var o = te.GetPosition(); var sz = te.terrainData.size;
                            if (bp.x >= o.x && bp.x <= o.x + sz.x && bp.z >= o.z && bp.z <= o.z + sz.z && te.terrainData.heightmapResolution >= 513) return true;
                        }
                        return false;
                    }
                    while (t < 40f && (t < 9f || gv.Drawn == 0 || !Under())) { t += Time.deltaTime; yield return null; }
                    for (int w = 0; w < 60; w++) yield return null;
                    var drawn = Object.FindFirstObjectByType<BikeDraw>();
                    Vector3 c = drawn.FollowPos;
                    Vector3 fwd = drawn.FollowFwd; fwd.y = 0f; fwd.Normalize();
                    Vector3 side = Vector3.Cross(Vector3.up, fwd);
                    string pre = $"grass_bio_{names[bio]}";
                    Shot($"{pre}_eye.png", c - fwd * 3.5f + Vector3.up * 1.8f, c + fwd * 20f, 60f);
                    Shot($"{pre}_verge.png", c + fwd * 2f + side * 3.2f + Vector3.up * 0.9f, c + fwd * 10f + side * 5f, 60f);
                    Shot($"{pre}_wide.png", c - fwd * 8f + side * 2f + Vector3.up * 5f, c + fwd * 25f + side * 6f, 60f);
                    Debug.Log($"GRASSTEST biome {names[bio]} seed {seed} trail point {i} at {x:0},{z:0} (waited {t:0} s): held {gv.Held}, drawn {gv.Drawn}, {gv.DrawnTris / 1e6:0.00} M tris");
                }
            }
            for (int b = 0; b < found.Length; b++) if (!found[b]) Debug.Log($"GRASSTEST biome {names[b]}: no trail spot found");
            RideSetup.has = false;
        }

        /// What the grass costs while riding: the same ride (Green Hills, seed 4242, full throttle 25 s) with the grass and
        /// bushes and without; frame / CPU / GPU times and spikes (WorldTests.FrameStats: GPU needs the editor, not batch
        /// mode), triangles / draw calls / shadow casters, and every Unity sampler with "Detail" or "Terrain" in its name
        /// (where the detail system's CPU time goes). Run: Tools/run_in_editor.ps1 -Filter GrassPerf
        [UnityTest]
        public IEnumerator GrassPerf()
        {
            if (Resources.Load<Runout.Game.Vegetation.ScanPlantSet>(Runout.Game.Vegetation.ScanPlantSet.PATH) == null)
                Assert.Ignore("no Megascans imported");
            // three rides: grass baked + drawn, baked but not drawn (GrassView.show off: the drawing's own cost), none at all
            foreach (int mode in new[] { 0, 1, 2 })
            {
                WorldStreamer.debugNoGrass = mode == 2;
                RideSetup.has = true; RideSetup.seed = 4242; RideSetup.biome = 1;
                SceneManager.LoadScene("World");
                yield return null;
                yield return null;
                var world = Object.FindFirstObjectByType<WorldStreamer>();
                var gv = world.GetComponent<GrassView>();
                if (mode == 1 && gv != null) gv.show = false;
                var host = Object.FindFirstObjectByType<SimHost>();
                var inp = new RideInput();
                inp.set("throttle", 1.0);
                host.overrideInput = inp;
                var tri = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render, "Triangles Count");
                var tris = new List<float>(); var drawMs = new List<float>(); var buildMs = new List<float>(); var cams = new List<float>(); var gtris = new List<float>();
                var fs = new WorldTests.FrameStats { world = world };
                double set0 = gv != null ? gv.SetTileMs : 0;
                float t = 0f;
                while (t < 20f)
                {
                    t += Time.deltaTime;
                    yield return null;
                    if (t < 3f) { if (gv != null) set0 = gv.SetTileMs; continue; }
                    fs.Add();
                    if (tri.Valid) tris.Add(tri.LastValue);
                    if (gv != null && gv.show) { drawMs.Add((float)gv.DrawMs); buildMs.Add((float)gv.BuildMs); cams.Add(gv.Cameras); gtris.Add(gv.DrawnTris); }
                }
                string tag = mode == 0 ? "DRAWN" : mode == 1 ? "BAKED ONLY" : "NONE";
                Debug.Log($"GRASSPERF {tag}: {fs.Report()}");
                Debug.Log($"GRASSPERF {tag}: triangles median {Med(tris) / 1e6:0.00} M; GrassView: draw median {Med(drawMs):0.00} ms (worst {(drawMs.Count > 0 ? drawMs.Max() : 0):0.0}), build median {Med(buildMs):0.00} ms, cameras {Med(cams):0}, grass tris {Med(gtris) / 1e6:0.00} M; SetTile since 3 s {(gv != null ? gv.SetTileMs - set0 : 0):0} ms, held {(gv != null ? gv.Held : 0)}; spikes {fs.spikes.Count}");
                foreach (var sp in fs.spikes.GetRange(0, System.Math.Min(5, fs.spikes.Count))) Debug.Log($"GRASSPERF {tag} spike {sp}");
                tri.Dispose();
            }
            WorldStreamer.debugNoGrass = false;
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
