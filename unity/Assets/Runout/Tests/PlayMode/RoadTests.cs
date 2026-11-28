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
    /// The trail surface (Shaders/Terrain/RunoutRoad.hlsl on the RunoutTerrain Shader Graph): the World scene with the bike
    /// held at the trail start, the near tiles loaded, then shots from a few heights down the trail (Logs/road_*.png), the
    /// mask debug view and the plain Unity splat for comparison. Run: Tools/run_in_editor.ps1 -Filter RoadTests
    public class RoadTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");

        [UnityTest]
        public IEnumerator RoadShots()
        {
            SceneManager.LoadScene("World");
            yield return null;
            yield return null;
            var world = Object.FindFirstObjectByType<WorldStreamer>();
            var host = Object.FindFirstObjectByType<SimHost>();
            var inp = new RideInput();
            inp.set("brake", 1.0);
            host.overrideInput = inp;
            var road = world.GetComponent<RoadSurface>();
            Assert.NotNull(road, "RoadSurface on the WorldStreamer");
            // let the near ring stream in
            float t = 0f;
            while (t < 6f) { t += Time.deltaTime; yield return null; }
            var terr = Object.FindObjectsByType<Terrain>(FindObjectsSortMode.None);
            Assert.Greater(terr.Length, 8, "tiles loaded");
            var mat = terr[0].materialTemplate;
            Debug.Log($"ROADTEST tiles {terr.Length}, terrain shader {(mat != null ? mat.shader.name : "none")}, near {world.NearTiles}, stages {world.StageReport}");
            var g1 = Shader.GetGlobalTexture("_RoadRockCol"); var g2 = Shader.GetGlobalTexture("_RoadRockNr");
            Debug.Log($"ROADTEST globals rock col {(g1 != null ? g1.name + " " + g1.width + " mips " + g1.mipmapCount + " " + g1.graphicsFormat : "none")}, nr {(g2 != null ? g2.name : "none")}, origin {Shader.GetGlobalVector("_RoadOrigin")}, p0 {Shader.GetGlobalVector("_RoadParams0")}");
            var drawn = Object.FindFirstObjectByType<BikeDraw>();
            Vector3 c = drawn.FollowPos;
            Vector3 fwd = drawn.FollowFwd; fwd.y = 0f; fwd.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, fwd);
            road.debugView = 1; road.Push(); Shot("road_close_masks.png", c + fwd * 2.5f + side * 0.4f + Vector3.up * 1.1f, c + fwd * 6f, 55f); road.debugView = 0; road.Push();
var rv = world.GetComponent<RoadRocksView>();
            Shot("road_edge.png", c + fwd * 1f + side * 2.6f + Vector3.up * 0.9f, c + fwd * 9f + side * 2.2f, 60f);
            if (rv != null) { rv.show = false; Shot("road_edge_norocks.png", c + fwd * 1f + side * 2.6f + Vector3.up * 0.9f, c + fwd * 9f + side * 2.2f, 60f); rv.show = true; }
            road.profileSharpen = 0f; road.Push();
            Shot("road_edge_nosharp.png", c + fwd * 1f + side * 2.6f + Vector3.up * 0.9f, c + fwd * 9f + side * 2.2f, 60f);
            road.profileSharpen = 1f; road.lineRelief = 0f; road.scanRelief = 0f; road.trailBump = 0f; road.Push();
            Shot("road_edge_norelief.png", c + fwd * 1f + side * 2.6f + Vector3.up * 0.9f, c + fwd * 9f + side * 2.2f, 60f);
            road.lineRelief = 1f; road.scanRelief = 1f; road.trailBump = 0.9f; road.Push();
            road.debugView = 7; road.Push();
            Shot("road_edge_dbg7.png", c + fwd * 1f + side * 2.6f + Vector3.up * 0.9f, c + fwd * 9f + side * 2.2f, 60f);
            road.debugView = 0; road.Push();
            Debug.Log($"ROADTEST rocks held {(rv != null ? rv.Held : -1)}, drawn for the last shot: {(rv != null ? rv.DrawnStones : -1)} stones, {(rv != null ? rv.DrawnPebbles : -1)} pebbles");
                        Shot("road_close.png", c + fwd * 2.5f + side * 0.4f + Vector3.up * 1.1f, c + fwd * 6f, 55f);
            Shot("road_eye.png", c - fwd * 3f + Vector3.up * 1.7f, c + fwd * 18f, 60f);
            Shot("road_low.png", c + fwd * 1.5f + side * 1.2f + Vector3.up * 0.35f, c + fwd * 5f - side * 0.3f, 60f);
            Shot("road_high.png", c - fwd * 8f + Vector3.up * 14f, c + fwd * 30f, 55f);
            road.hexTiling = false; road.landPatches = 0f; road.Push();
            Shot("road_high_plainland.png", c - fwd * 8f + Vector3.up * 14f, c + fwd * 30f, 55f);
            road.hexTiling = true; road.landPatches = 0.26f; road.Push();
            road.debugView = 1; road.Push();
            Shot("road_masks.png", c - fwd * 3f + Vector3.up * 1.7f, c + fwd * 18f, 60f);
            for (int dv = 2; dv <= 6; dv++) { road.debugView = dv; road.Push(); Shot($"road_dbg{dv}.png", c - fwd * 3f + Vector3.up * 1.7f, c + fwd * 18f, 60f); }
            road.debugView = 0; road.on = 0f; road.Push();
            Shot("road_off.png", c - fwd * 3f + Vector3.up * 1.7f, c + fwd * 18f, 60f);
            road.on = 1f; road.Push();
            // the marking: the nearest checkpoint flags and a taped stretch to the start, seen from the trail
            var mk = world.Marking;
            var mv = world.GetComponent<MarkingView>();
            Debug.Log($"ROADTEST marking: {mk.stakes.Count} stakes, {mk.flags.Count} checkpoints, meshes made {(mv != null ? mv.Count : -1)}");
            var spawn = world.Spawn();
            int fi = mk.flags[0];
            var C = world.Course;
            {
                int j = Mathf.Min(fi + 2, (int)C.n - 1);
                var at = GodotSpace.P(new Vector3((float)C.X[j], (float)world.Field.height(C.X[j], C.Z[j]), (float)C.Z[j]));
                var dir = new Vector3(C.TX[j], 0f, -C.TZ[j]).normalized;
                Shot("road_flags.png", at - dir * 14f + Vector3.up * 1.8f, at + Vector3.up * 2.5f, 55f);
            }
            int best = -1; double bd = 1e18;
            for (int k = 0; k < mk.stakes.Count; k++)
            {
                var st = mk.stakes[k];
                if (st.prev < 0) continue;
                double d = (st.x - spawn.x) * (st.x - spawn.x) + (st.z - spawn.z) * (st.z - spawn.z);
                if (d < bd) { bd = d; best = k; }
            }
            if (best >= 0)
            {
                var st = mk.stakes[best];
                var sp = GodotSpace.P(new Vector3((float)st.x, (float)world.Field.height(st.x, st.z) + 0.9f, (float)st.z));
                var cen = GodotSpace.P(new Vector3((float)spawn.x, (float)world.Field.height(spawn.x, spawn.z) + 1.0f, (float)spawn.z));
                Shot("road_tape.png", sp + (cen - sp).normalized * 4f + Vector3.up * 0.6f, sp, 60f);
            }
            Debug.Log($"ROADTEST shots in {Path.GetFullPath(Shots)}");

            // what it costs: the main camera's GPU time standing at the start, road on vs off (same view, same tiles)
            var main = Camera.main;
            if (main != null)
            {
                main.transform.position = c - fwd * 3f + Vector3.up * 1.7f;
                main.transform.LookAt(c + fwd * 18f);
                var follow = main.GetComponent<ChaseCamera>();
                if (follow != null) follow.enabled = false;
                double[] Gpu(int n, System.Collections.Generic.List<double> into)
                {
                    FrameTimingManager.CaptureFrameTimings();
                    var ft = new FrameTiming[1];
                    if (FrameTimingManager.GetLatestTimings(1, ft) > 0 && ft[0].gpuFrameTime > 0) into.Add(ft[0].gpuFrameTime);
                    return null;
                }
                for (int round = 0; round < 2; round++)
                    foreach (bool onNow in new[] { true, false })
                    {
                        road.on = onNow ? 1f : 0f; road.Push();
                        var ms = new System.Collections.Generic.List<double>();
                        for (int i = 0; i < 30; i++) yield return null;
                        for (int i = 0; i < 150; i++) { yield return null; Gpu(1, ms); }
                        ms.Sort();
                        Debug.Log($"ROADTEST cost round {round} road {(onNow ? "on " : "off")}: gpu median {(ms.Count > 0 ? ms[ms.Count / 2] : double.NaN):0.00} ms, p90 {(ms.Count > 0 ? ms[ms.Count * 9 / 10] : double.NaN):0.00} ms ({ms.Count} frames)");
                    }
                road.on = 1f; road.Push();
            }
        }

        static void Shot(string file, Vector3 from, Vector3 at, float fov)
        {
            var camGo = new GameObject("RoadCam");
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
