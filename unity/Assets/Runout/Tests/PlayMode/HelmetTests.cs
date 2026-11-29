using System.Collections;
using System.IO;
using NUnit.Framework;
using Runout.Game;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// The rider's helmet (RiderHelmet on the Head bone): the playground rider standing still, the head photographed from the
    /// front, 3/4, side and back (Logs/helmet_fit.png, 2 x 2) + a wider shot of the whole rider (Logs/helmet_rider.png).
    /// HELMET line: which model, where it sits against the Head bone.
    public class HelmetTests
    {
        [UnityTest]
        public IEnumerator HelmetOnHead()
        {
            SceneManager.LoadScene("Playground");
            yield return null;
            yield return null;
            for (int i = 0; i < 90; i++) yield return null;   // (settled on the bike)
            var hm = Object.FindFirstObjectByType<RiderHelmet>();
            Assert.NotNull(hm, "no RiderHelmet: RideBootstrap.helmetModel not set");
            Assert.NotNull(hm.Instance, "the helmet was not mounted");
            var anim = hm.GetComponent<Animator>() ?? hm.GetComponentInChildren<Animator>();
            Transform head = anim.GetBoneTransform(HumanBodyBones.Head);
            var rs = hm.Instance.GetComponentsInChildren<Renderer>();
            Assert.Greater(rs.Length, 0, "the helmet has no renderers");
            Bounds b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
            Debug.Log($"HELMET model={hm.model.name} renderers={rs.Length} size={b.size} centre-head={b.center - head.position} " +
                      $"mats={string.Join(",", System.Array.ConvertAll(rs[0].sharedMaterials, m => m != null ? m.shader.name : "null"))}");

            var camGo = new GameObject("HelmetCam");
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.02f;
            var hd = camGo.AddComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
            hd.customRenderingSettings = true;
            foreach (var fs in new[] { UnityEngine.Rendering.HighDefinition.FrameSettingsField.MotionBlur, UnityEngine.Rendering.HighDefinition.FrameSettingsField.DepthOfField })
            {
                hd.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)fs] = true;
                hd.renderingPathCustomFrameSettings.SetEnabled(fs, false);
            }
            const int W = 640, H = 480;
            var rt = new RenderTexture(W, H, 24);
            cam.targetTexture = rt;
            var frame = new Texture2D(W, H, TextureFormat.RGB24, false);
            var sheet = new Texture2D(W * 2, H * 2, TextureFormat.RGB24, false);
            Transform root = anim.transform;
            Vector3 fwd = root.forward, right = root.right, c = b.center;
            // (RiderView turns the model's root so its +Z is the rider's forward)
            Vector3[] dirs = { fwd, (fwd + right).normalized, right, -fwd };
            string dir = Path.Combine(Application.dataPath, "..", "Logs");
            Directory.CreateDirectory(dir);
            cam.fieldOfView = 26f;
            for (int i = 0; i < 4; i++)
            {
                cam.transform.position = c + dirs[i] * 1.1f + Vector3.up * 0.15f;
                cam.transform.LookAt(c);
                yield return null;
                cam.Render(); cam.Render();
                RenderTexture.active = rt; frame.ReadPixels(new Rect(0, 0, W, H), 0, 0); frame.Apply(); RenderTexture.active = null;
                sheet.SetPixels((i % 2) * W, (1 - i / 2) * H, W, H, frame.GetPixels());
            }
            sheet.Apply();
            File.WriteAllBytes(Path.Combine(dir, "helmet_fit.png"), sheet.EncodeToPNG());
            cam.fieldOfView = 34f;
            cam.transform.position = c + (fwd + right * 1.4f).normalized * 3.2f - Vector3.up * 0.5f;
            cam.transform.LookAt(c - Vector3.up * 0.6f);
            yield return null;
            cam.Render(); cam.Render();
            RenderTexture.active = rt; frame.ReadPixels(new Rect(0, 0, W, H), 0, 0); frame.Apply(); RenderTexture.active = null;
            File.WriteAllBytes(Path.Combine(dir, "helmet_rider.png"), frame.EncodeToPNG());
        }
    }
}
