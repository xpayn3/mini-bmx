using System.Collections;
using System.IO;
using NUnit.Framework;
using Runout.Game;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// The rider's trousers (RiderPants): the playground rider on the bike, the legs photographed from the front, 3/4, side
    /// and back (Logs/pants_sheet.png, 2 x 2) + the whole rider riding (Logs/pants_ride.png, a second later).
    /// PANTS line: vertices, triangles, how far the shell sits off the body.
    public class PantsTests
    {
        [UnityTest]
        public IEnumerator PantsOnRider()
        {
            SceneManager.LoadScene("Playground");
            yield return null;
            yield return null;
            for (int i = 0; i < 90; i++) yield return null;
            var pt = Object.FindFirstObjectByType<RiderPants>();
            if (pt == null)   // (a scene / bootstrap without them: put them on here)
            {
                var hm = Object.FindFirstObjectByType<RiderHelmet>();
                Assert.NotNull(hm, "no rider in the scene");
                pt = hm.gameObject.AddComponent<RiderPants>();
#if UNITY_EDITOR
                pt.fabric = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture>("Assets/Runout/Art/Textures/denim_fabric_06/denim_fabric_06_grey_2k.jpg");
                pt.normal = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture>("Assets/Runout/Art/Textures/denim_fabric_06/denim_fabric_06_nor_gl_2k.jpg");
#endif
                pt.Build(hm.GetComponent<Animator>() ?? hm.GetComponentInChildren<Animator>());
            }
            Assert.NotNull(pt.Shell, "the pants were not built");
            var anim = pt.GetComponent<Animator>() ?? pt.GetComponentInChildren<Animator>();
            yield return null;
            Bounds b = pt.Shell.bounds;
            Debug.Log($"PANTS verts={pt.Shell.sharedMesh.vertexCount} tris={pt.Shell.sharedMesh.triangles.Length / 3} bounds={b.size} " +
                      $"mat={pt.Shell.sharedMaterial.shader.name} normal={(pt.normal != null ? pt.normal.name : "none")}");

            var camGo = new GameObject("PantsCam");
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.02f;
            var hd = camGo.AddComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
            hd.customRenderingSettings = true;
            foreach (var fs in new[] { UnityEngine.Rendering.HighDefinition.FrameSettingsField.MotionBlur, UnityEngine.Rendering.HighDefinition.FrameSettingsField.DepthOfField })
            {
                hd.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)fs] = true;
                hd.renderingPathCustomFrameSettings.SetEnabled(fs, false);
            }
            const int W = 640, H = 640;
            var rt = new RenderTexture(W, H, 24);
            cam.targetTexture = rt;
            var frame = new Texture2D(W, H, TextureFormat.RGB24, false);
            var sheet = new Texture2D(W * 2, H * 2, TextureFormat.RGB24, false);
            Transform root = anim.transform;
            Vector3 fwd = root.forward, right = root.right, c = b.center;
            Vector3[] dirs = { fwd, (fwd + right).normalized, right, -fwd };
            string dir = Path.Combine(Application.dataPath, "..", "Logs");
            Directory.CreateDirectory(dir);
            cam.fieldOfView = 30f;
            for (int i = 0; i < 4; i++)
            {
                Vector3 cc = c + Vector3.up * 0.2f;
                cam.transform.position = cc + dirs[i] * 1.5f + Vector3.up * 0.2f;
                cam.transform.LookAt(cc);
                yield return null;
                cam.Render(); cam.Render();
                RenderTexture.active = rt; frame.ReadPixels(new Rect(0, 0, W, H), 0, 0); frame.Apply(); RenderTexture.active = null;
                sheet.SetPixels((i % 2) * W, (1 - i / 2) * H, W, H, frame.GetPixels());
            }
            sheet.Apply();
            File.WriteAllBytes(Path.Combine(dir, "pants_sheet.png"), sheet.EncodeToPNG());
            // close-up of a knee from the side
            cam.fieldOfView = 16f;
            Transform knee = anim.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            cam.transform.position = knee.position + right * 1.3f + fwd * 0.4f + Vector3.up * 0.15f;
            cam.transform.LookAt(knee.position);
            yield return null;
            cam.Render(); cam.Render();
            RenderTexture.active = rt; frame.ReadPixels(new Rect(0, 0, W, H), 0, 0); frame.Apply(); RenderTexture.active = null;
            File.WriteAllBytes(Path.Combine(dir, "pants_knee.png"), frame.EncodeToPNG());
        }
    }
}
