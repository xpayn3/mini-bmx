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
    /// Ruts + tyre prints: ride the world (pedal, carve, then a locked-rear skid), the tyres dig the ground and the ride
    /// feels it (WorldGround.height lower along the path), the trail shader draws the grooves and the tread.
    /// Shots in Logs/rut_*.png. Prints RUTTEST lines.
    public sealed class RutTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");

        static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        [UnityTest]
        public IEnumerator RidingDigsAndPrints()
        {
            SceneManager.LoadScene("World");
            yield return Frames(30);
            var rb = Object.FindFirstObjectByType<RideBootstrap>();
            var host = Object.FindFirstObjectByType<SimHost>();
            var world = Object.FindFirstObjectByType<WorldStreamer>();
            var ruts = Object.FindFirstObjectByType<RutView>();
            Assert.IsNotNull(ruts, "the world has a RutView");
            for (int i = 0; i < 300 && (rb.Sim == null || world.Ground.ruts == null); i++) yield return null;
            var st = rb.Sim;
            Assert.IsNotNull(world.Ground.ruts, "the ride's ground reads the ruts");
            var inp = new RideInput();
            host.overrideInput = inp;
            // pedal, a gentle weave, then the rear locked (a skid), then roll to a stop
            float t0 = Time.time;
            var path = new System.Collections.Generic.List<Vector2>();
            while (Time.time - t0 < 7f)
            {
                float t = Time.time - t0;
                inp.set("throttle", t < 5f ? 1.0 : 0.0);
                inp.set("steer", t < 5f ? 0.25 * System.Math.Sin(t * 1.6) : 0.0);
                inp.set("brake_rear", t >= 5f ? 1.0 : 0.0);
                var f = st.fwd();
                path.Add(new Vector2((float)(st.x - f.x * st.BB_REAR), (float)(st.z - f.z * st.BB_REAR)));
                yield return null;
            }
            inp.set("brake_rear", 0.0); inp.set("brake", 1.0);
            yield return Frames(30);
            var field = ruts.Field;
            Assert.Greater(field.TileCount, 0, "the tyres dug tiles");
            float maxD = 0f, sumD = 0f; int n = 0;
            foreach (var p in path) { float d = field.Depth(p.x, p.y); maxD = Mathf.Max(maxD, d); sumD += d; n++; }
            double gField = world.Field.height(path[path.Count / 2].x, path[path.Count / 2].y);
            double gRide = world.Ground.height(path[path.Count / 2].x, path[path.Count / 2].y);
            Debug.Log($"RUTTEST tiles {field.TileCount} along the rear's path: mean {sumD / Mathf.Max(1, n) * 1000f:0.0} mm, deepest {maxD * 1000f:0.0} mm; ride ground {(gField - gRide) * 1000.0:0.0} mm under the field there; surface {world.Ground.surface(path[path.Count / 2].x, path[path.Count / 2].y)} v {st.v:0.0}");
            Assert.Greater(maxD, 0.001f, "the rear dug a groove along its path");
            // close-ups of the tracks behind the bike (Unity space = W(godot - origin))
            Vector2 a = path[path.Count - 1], b = path[Mathf.Max(0, path.Count - 90)];
            Vector3 ua = GodotSpace.P(new Vector3(a.x, (float)world.Ground.top_height(a.x, a.y), a.y));
            Vector3 ub = GodotSpace.P(new Vector3(b.x, (float)world.Ground.top_height(b.x, b.y), b.y));
            Vector3 dir = (ua - ub); dir.y = 0f; dir.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, dir);
            Shot("rut_close.png", ub - dir * 1.2f + side * 0.5f + Vector3.up * 0.9f, ub + dir * 1.5f, 50f);
            Shot("rut_skid.png", ua - dir * 1.6f + side * 0.4f + Vector3.up * 1.0f, ua - dir * 0.1f, 50f);
            Shot("rut_eye.png", ub - dir * 4f + Vector3.up * 1.7f, ub + dir * 6f, 60f);
            Shot("rut_low.png", ub - dir * 0.6f + side * 0.15f + Vector3.up * 0.25f, ub + dir * 1.5f, 55f);
            host.overrideInput = null;
        }

        static void Shot(string file, Vector3 from, Vector3 at, float fov)
        {
            var camGo = new GameObject("RutCam");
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
            Object.Destroy(tex); Object.Destroy(rt); Object.Destroy(camGo);
        }
    }
}
