using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using Runout.Game;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// The garage: title menu > GARAGE opens it, the roller door rolls up, the bike stands on the floor.
    /// Shots Logs/garage_*.png (door shut, the showroom, two views round the bike).
    public sealed class GarageTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");
        const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;

        static IEnumerator Shot(string name)
        {
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            Directory.CreateDirectory(Shots);
            File.WriteAllBytes(Path.Combine(Shots, name), tex.EncodeToPNG());
            Object.Destroy(tex);
        }

        static void Set(Garage g, string field, float v) => typeof(Garage).GetField(field, NP).SetValue(g, v);

        [UnityTest]
        public IEnumerator GarageOpens()
        {
            SceneManager.LoadScene("Menu");
            yield return null; yield return null;
            var menu = Object.FindFirstObjectByType<MainMenu>();
            Assert.IsNotNull(menu);
            typeof(MainMenu).GetMethod("OpenGarage", NP).Invoke(menu, null);
            for (int i = 0; i < 30; i++) yield return null;
            var g = Object.FindFirstObjectByType<Garage>();
            Assert.IsNotNull(g, "GARAGE loads the garage");
            var bike = GameObject.Find("Bike");
            Assert.IsNotNull(bike, "the bike is on show");
            float low = float.MaxValue;
            foreach (var r in bike.GetComponentsInChildren<Renderer>()) low = Mathf.Min(low, r.bounds.min.y);
            Assert.AreEqual(0f, low, 0.01f, "the bike stands on the floor");
            yield return new WaitForSecondsRealtime(1.2f);
            yield return Shot("garage_door.png");
            yield return new WaitForSecondsRealtime(10f);   // the door rolls up (1 s + 8 s), the exposure settles
            float open = (float)typeof(Garage).GetField("_doorOpen", NP).GetValue(g);
            Assert.AreEqual(1f, open, 1e-3f, "the door is open");
            yield return Shot("garage_show.png");
            Set(g, "_orbitT", 1.4f); Set(g, "_pitchT", 14f); Set(g, "_distT", 4f);
            yield return new WaitForSecondsRealtime(2.5f);
            yield return Shot("garage_side.png");
            Set(g, "_orbitT", -0.35f); Set(g, "_pitchT", 3f); Set(g, "_distT", 7f);
            yield return new WaitForSecondsRealtime(2.5f);
            yield return Shot("garage_door_view.png");
            Debug.Log("WORLDTEST garage ok: bike low " + low.ToString("F3") + " door " + open);
        }

        /// what's out of the door: the camera in the doorway looking out, with the fog as built / off / the room dust off
        [UnityTest]
        public IEnumerator GarageOutsideViews()
        {
            SceneManager.LoadScene("Garage");
            for (int i = 0; i < 20; i++) yield return null;
            var g = Object.FindFirstObjectByType<Garage>();
            typeof(Garage).GetField("_doorOpen", NP).SetValue(g, 1f);
            typeof(Garage).GetMethod("PlaceSlats", NP).Invoke(g, null);
            g.enabled = false;
            var cam = Camera.main;
            cam.transform.SetPositionAndRotation(new Vector3(0f, 1.6f, -3.6f), Quaternion.Euler(-2f, 180f, 0f));
            cam.fieldOfView = 60f;
            yield return new WaitForSecondsRealtime(3f);
            yield return Shot("garage_out_a.png");
            var vol = Object.FindFirstObjectByType<UnityEngine.Rendering.Volume>();
            if (vol.sharedProfile.TryGet(out UnityEngine.Rendering.HighDefinition.Fog fog)) fog.enabled.Override(false);
            yield return new WaitForSecondsRealtime(2f);
            yield return Shot("garage_out_nofog.png");
            foreach (var f in Object.FindObjectsByType<UnityEngine.Rendering.HighDefinition.LocalVolumetricFog>(FindObjectsSortMode.None)) f.enabled = false;
            if (vol.sharedProfile.TryGet(out UnityEngine.Rendering.HighDefinition.Exposure ex)) { ex.mode.Override(UnityEngine.Rendering.HighDefinition.ExposureMode.Fixed); ex.fixedExposure.Override(13f); }
            yield return new WaitForSecondsRealtime(2f);
            yield return Shot("garage_out_ev13.png");
            Debug.Log("WORLDTEST garage outside shots");
        }
    }
}
