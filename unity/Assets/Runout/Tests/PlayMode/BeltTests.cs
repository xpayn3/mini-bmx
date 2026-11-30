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
    /// The rider's belt, carabiner and bike pass (RiderBelt): a close-up of the right hip standing still, then pedalling
    /// 4 s and 4 frames 0.12 s apart from the side while riding (Logs/belt_sheet.png, 3 x 2: still, still from the side,
    /// then riding) + the belt from behind / in front (Logs/belt_back.png, belt_front.png). BELT lines: how far the card hangs back from straight down (deg) and its speed.
    public class BeltTests
    {
        [UnityTest]
        public IEnumerator BeltAndPassFlap()
        {
            SceneManager.LoadScene("Playground");
            yield return null;
            yield return null;
            for (int i = 0; i < 90; i++) yield return null;
            var belt = Object.FindFirstObjectByType<RiderBelt>();
            Assert.NotNull(belt, "no RiderBelt: RideBootstrap.belt off?");
            var anim = belt.GetComponent<Animator>() ?? belt.GetComponentInChildren<Animator>();
            Transform hips = anim.GetBoneTransform(HumanBodyBones.Hips), knee = anim.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            var card = GameObject.Find("BikePass").transform;
            var carab = GameObject.Find("Carabiner").transform;

            var camGo = new GameObject("BeltCam");
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.02f;
            var hd = camGo.AddComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
            hd.customRenderingSettings = true;
            foreach (var fs in new[] { UnityEngine.Rendering.HighDefinition.FrameSettingsField.MotionBlur, UnityEngine.Rendering.HighDefinition.FrameSettingsField.DepthOfField })
            {
                hd.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)fs] = true;
                hd.renderingPathCustomFrameSettings.SetEnabled(fs, false);
            }
            const int W = 560, H = 560;
            var rt = new RenderTexture(W, H, 24);
            cam.targetTexture = rt;
            var frame = new Texture2D(W, H, TextureFormat.RGB24, false);
            var sheet = new Texture2D(W * 3, H * 2, TextureFormat.RGB24, false);
            int shot = 0;
            IEnumerator Shoot(Vector3 from, Vector3 at, float fov)
            {
                cam.fieldOfView = fov;
                cam.transform.position = from; cam.transform.LookAt(at);
                cam.Render(); cam.Render();
                RenderTexture.active = rt; frame.ReadPixels(new Rect(0, 0, W, H), 0, 0); frame.Apply(); RenderTexture.active = null;
                sheet.SetPixels((shot % 3) * W, (1 - shot / 3) * H, W, H, frame.GetPixels());
                shot++;
                yield return null;
            }
            Transform root = anim.transform;
            Vector3 Out() { var o = carab.position - hips.position; o.y = 0f; return o.normalized; }
            Vector3 Mid() => (carab.position + card.position) * 0.5f;
            yield return Shoot(Mid() + Out() * 0.45f + Vector3.up * 0.05f, Mid(), 30f);
            yield return Shoot(Mid() + Out() * 1.1f + Vector3.up * 0.25f, Mid(), 34f);
            Log("still", card, carab);
            {   // a close look at the back of the belt (the rider's own front from his feet)
                Transform ft = anim.GetBoneTransform(HumanBodyBones.RightFoot), tt = anim.GetBoneTransform(HumanBodyBones.RightToes);
                Vector3 rf = tt.position - ft.position; rf.y = 0f; rf.Normalize();
                Vector3 waist = hips.position + Vector3.up * 0.12f;
                cam.fieldOfView = 40f; cam.transform.position = waist - rf * 0.7f + Vector3.up * 0.15f; cam.transform.LookAt(waist);
                cam.Render(); cam.Render();
                RenderTexture.active = rt; frame.ReadPixels(new Rect(0, 0, W, H), 0, 0); frame.Apply(); RenderTexture.active = null;
                File.WriteAllBytes(Path.Combine(Application.dataPath, "..", "Logs", "belt_back.png"), frame.EncodeToPNG());
                cam.transform.position = waist + rf * 0.7f + Vector3.up * 0.25f; cam.transform.LookAt(waist);
                cam.Render(); cam.Render();
                RenderTexture.active = rt; frame.ReadPixels(new Rect(0, 0, W, H), 0, 0); frame.Apply(); RenderTexture.active = null;
                File.WriteAllBytes(Path.Combine(Application.dataPath, "..", "Logs", "belt_front.png"), frame.EncodeToPNG());
                yield return null;
            }
            var host = Object.FindFirstObjectByType<SimHost>();
            var inp = new RideInput(); inp.set("throttle", 1.0); host.overrideInput = inp;
            float t = 0f;
            while (t < 4f) { t += Time.deltaTime; yield return null; }
            var boot = host.GetComponent<RideBootstrap>();
            Debug.Log($"BELT riding v={boot.Sim.v * 3.6:0.0} km/h");
            for (int k = 0; k < 4; k++)
            {
                float w = 0f;
                while (w < 0.12f) { w += Time.deltaTime; yield return null; }
                yield return Shoot(Mid() + Out() * 0.9f + Vector3.up * 0.15f, Mid(), 34f);
                Log("ride" + k, card, carab);
            }
            sheet.Apply();
            string dir = Path.Combine(Application.dataPath, "..", "Logs");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "belt_sheet.png"), sheet.EncodeToPNG());
        }

        static void Log(string tag, Transform card, Transform carab)
        {
            float back = Vector3.Angle(-card.up, Vector3.down);
            Debug.Log($"BELT {tag} card from vertical {back:0} deg, card top {card.position}, carabiner {carab.position}");
        }
    }
}
