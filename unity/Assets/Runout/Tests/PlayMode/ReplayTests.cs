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
    /// The instant replay (Game/Replay): ride, open it, scrub, every camera, highlights, save + load the file, close
    /// (the ride exactly as it was), then ride from a moment in the replay. A contact sheet of the cameras:
    /// Logs/replay_cams.png. REPLAYTEST lines in the log.
    public class ReplayTests
    {
        [UnityTest]
        public IEnumerator RecordPlaySaveRideOn()
        {
            SceneManager.LoadScene("Ride");
            yield return null;
            yield return null;
            var host = Object.FindFirstObjectByType<SimHost>();
            var boot = host.GetComponent<RideBootstrap>();
            var rm = host.GetComponent<ReplayMode>();
            Assert.NotNull(rm, "the replay is added to every ride");
            var drawn = Object.FindFirstObjectByType<BikeDraw>();
            var model = drawn.rig.model;
            BikeSim sim = boot.Sim;
            // the test's own camera for the pictures, alive from the start (HDRP's exposure adapts over time; in the replay
            // time stands still, so a fresh camera would stay dark)
            int W = 480, H = 270, cols = 3;
            var rt = new RenderTexture(W, H, 24);
            var shotGo = new GameObject("ShotCam");
            var shot = shotGo.AddComponent<Camera>();
            shot.targetTexture = rt;
            // ride: pedal, weave, hop now and then
            var inp = new RideInput();
            host.overrideInput = inp;
            float t = 0f;
            while (t < 7f)
            {
                t += Time.deltaTime;
                shot.transform.SetPositionAndRotation(Camera.main.transform.position, Camera.main.transform.rotation);
                inp.set("throttle", 1.0);
                inp.set("steer", Mathf.Sin(t * 1.3f) * 0.5);
                inp.set("hop", Mathf.Repeat(t, 2.5f) > 2.2f ? 1.0 : 0.0);
                yield return null;
            }
            host.overrideInput = new RideInput();
            double x0 = sim.x, z0 = sim.z, v0 = sim.v;
            Vector3 live = model.position;
            Debug.Log($"REPLAYTEST recorded {rm.track.Count} samples, {rm.track.Length:0.0} s, {rm.track.snaps.Count} sim states ({SimState.Fields} fields), {rm.track.MemoryBytes / 1048576f:0.0} MB, segments {rm.track.segs.Count}, moving {rm.track.segs[rm.track.segs.Count - 1].moving.Count} of {rm.track.segs[rm.track.segs.Count - 1].nodes.Length}");
            Assert.Greater(rm.track.Length, 5f, "recorded the ride");

            rm.Open();
            yield return null;
            Assert.IsTrue(ReplayMode.Active, "replay open");
            Assert.AreEqual(0f, Time.timeScale, "the ride's time stands still");
            Assert.IsTrue(host.hold, "the ride holds");
            rm.Seek(rm.track.T0 + 0.2f);
            yield return null; yield return null;
            float back = Vector3.Distance(model.position, live);
            Debug.Log($"REPLAYTEST at the start the drawn bike is {back:0.0} m from where it is live");
            Assert.Greater(back, 3f, "the replay drew the bike where it was");

            // every camera, a frame each into a contact sheet
            var cam = Camera.main;
            int n = ReplayCam.NAMES.Length;
            var sheet = new Texture2D(W * cols, H * ((n + cols - 1) / cols), TextureFormat.RGB24, false);
            rm.Playing = true;
            for (int i = 0; i < n; i++)
            {
                rm.Seek(rm.track.T0 + rm.track.Length * 0.55f);
                rm.CamMode = (ReplayCam.Mode)i;
                for (int f = 0; f < 30; f++) yield return null;
                Vector3 p = cam.transform.position;
                Assert.IsFalse(float.IsNaN(p.x) || float.IsNaN(p.y), "camera " + ReplayCam.NAMES[i] + " finite");
                shot.transform.SetPositionAndRotation(cam.transform.position, cam.transform.rotation);
                shot.fieldOfView = cam.fieldOfView; shot.nearClipPlane = cam.nearClipPlane;
                shot.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, W, H), 0, 0); tex.Apply();
                RenderTexture.active = null;
                int cx = (i % cols) * W, cy = sheet.height - H - (i / cols) * H;
                sheet.SetPixels(cx, cy, W, H, tex.GetPixels());
                Object.Destroy(tex);
                Debug.Log($"REPLAYTEST camera {ReplayCam.NAMES[i]} at {GodotSpace.PInv(p)} fov {cam.fieldOfView:0} looking {cam.transform.forward}");
            }
            sheet.Apply();
            Object.Destroy(shotGo);
            File.WriteAllBytes(Path.Combine(Application.dataPath, "..", "Logs", "replay_cams.png"), sheet.EncodeToPNG());

            // highlights, slow motion, scrubbing past the end
            rm.CamMode = ReplayCam.Mode.Director;
            rm.ToggleHighlights();
            for (int f = 0; f < 60; f++) yield return null;
            rm.Seek(rm.track.T1 + 5f);
            yield return null;
            Assert.LessOrEqual(rm.PlayTime, rm.track.T1 + 1e-4f, "clamped to the end");

            // save, load back
            rm.Save();
            Assert.IsNotNull(rm.LastSaved, "saved");
            var roots = new Transform[] { host.bikeView.transform, drawn.rider.character.transform };
            var info = ReplayTrack.ReadInfo(rm.LastSaved);
            var loaded = ReplayTrack.Load(rm.LastSaved, roots, out int missing);
            Debug.Log($"REPLAYTEST saved {new FileInfo(rm.LastSaved).Length / 1024} KB, loaded {loaded.Count} samples ({loaded.Length:0.0} s), {missing} parts not found, info scene={info.scene} top={info.topSpeed * 3.6f:0} km/h");
            Assert.AreEqual(rm.track.Count, loaded.Count, "the file has every sample");
            Assert.AreEqual(0, missing, "every part found again");
            File.Delete(rm.LastSaved);

            // close: the ride exactly as it was
            rm.Close();
            Assert.IsFalse(ReplayMode.Active);
            Assert.AreEqual(1f, Time.timeScale);
            Assert.IsFalse(host.hold);
            Assert.AreEqual(x0, sim.x, "the physics' state put back"); Assert.AreEqual(z0, sim.z); Assert.AreEqual(v0, sim.v);
            Assert.Less(Vector3.Distance(model.position, live), 0.05f, "the drawn bike back where it was");
            yield return null;

            // ride from a moment in the replay
            float T1 = rm.track.T1;
            rm.Open();
            yield return null;
            float at = rm.track.T0 + 2.0f;
            rm.Seek(at);
            yield return null;
            rm.RideFromHere();
            Assert.IsFalse(ReplayMode.Active, "back riding");
            Assert.LessOrEqual(rm.track.T1, at + 1e-3f, "resumed at or before the playhead");
            Assert.Greater(rm.track.T1, at - 0.3f, "from the nearest saved moment");
            Vector3 there = rm.track.PathAt(rm.track.T1);
            float off = new Vector2((float)sim.x - there.x, (float)sim.z - there.z).magnitude;
            Debug.Log($"REPLAYTEST ride from here: {off:0.00} m from the recorded spot, v={sim.v * 3.6:0.0} km/h, track now ends {rm.track.T1:0.0} s (was {T1:0.0})");
            Assert.Less(off, 1.0f, "the ride goes on from that moment");
            Assert.Less(rm.track.T1, T1 - 1f, "what came after is dropped");
            host.overrideInput = inp;
            t = 0f;
            while (t < 2f) { t += Time.deltaTime; inp.set("throttle", 1.0); inp.set("steer", 0.0); inp.set("hop", 0.0); yield return null; }
            Assert.IsTrue(sim.is_sane(), "the ride is sane after");
            Assert.Greater(System.Math.Abs(sim.v), 1.0, "and rides on");
            Debug.Log($"REPLAYTEST rode on: v={sim.v * 3.6:0.0} km/h, crashed={sim.crash_on}, track {rm.track.Length:0.0} s");
        }
    }
}
