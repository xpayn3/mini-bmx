using System.Collections;
using System.IO;
using NUnit.Framework;
using Runout.Game;
using Runout.Sim;
using Runout.World;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// Riding into the trail's marking (Game/World/MarkingPlay): the World scene, the bike put ~7 m before a span of race tape
    /// and sent square at it at ~30 km/h hands off; the tape must catch, stretch over the front and snap (strips flying, the
    /// stakes yanked), then the same into a fence panel (it must smash: pieces flying). Shots in Logs/mark_*.png.
    /// Run: Tools/run_in_editor.ps1 -Filter MarkingTests
    public class MarkingTests
    {
        static readonly string Shots = Path.Combine(Application.dataPath, "..", "Logs");

        [UnityTest]
        public IEnumerator RideThroughTapeAndFence()
        {
            SceneManager.LoadScene("World");
            yield return null;
            yield return null;
            var world = Object.FindFirstObjectByType<WorldStreamer>();
            var host = Object.FindFirstObjectByType<SimHost>();
            var boot = Object.FindFirstObjectByType<RideBootstrap>();
            var inp = new RideInput();
            inp.set("brake", 1.0);
            host.overrideInput = inp;
            float t = 0f;
            while (t < 6f) { t += Time.deltaTime; yield return null; }
            var mp = world.GetComponent<MarkingPlay>();
            Assert.NotNull(mp, "MarkingPlay on the world");
            var S = world.MarkState;
            var M = world.Marking;
            var f = world.Field;
            var sim = boot.Sim;
            var spawn = world.Spawn();

            // ---- tape: the nearest span to the start with both stakes planted, on fairly flat ground
            int best = -1; double bd = 1e18;
            for (int k = 0; k < M.stakes.Count; k++)
            {
                var st = M.stakes[k];
                if (st.prev < 0) continue;
                var a = M.stakes[st.prev];
                if (MarkBake.Plant(f, st) == null || MarkBake.Plant(f, a) == null) continue;
                double mx = (st.x + a.x) / 2, mz = (st.z + a.z) / 2;
                if (System.Math.Abs(f.height(mx + 1, mz) - f.height(mx - 1, mz)) > 0.5 || System.Math.Abs(f.height(mx, mz + 1) - f.height(mx, mz - 1)) > 0.5) continue;
                double d = (mx - spawn.x) * (mx - spawn.x) + (mz - spawn.z) * (mz - spawn.z);
                if (d > 250 * 250) continue;
                if (d < bd) { bd = d; best = k; }
            }
            Assert.GreaterOrEqual(best, 0, "a taped span near the start");
            {
                var st = M.stakes[best];
                var a = M.stakes[st.prev];
                double mx = (st.x + a.x) / 2, mz = (st.z + a.z) / 2;
                double dx = st.x - a.x, dz = st.z - a.z, L = System.Math.Sqrt(dx * dx + dz * dz);
                double nx = -dz / L, nz = dx / L;
                // from the trail's side of it (the side the trail centre is on)
                f.query(mx, mz);
                double sx = mx + nx * 7, sz = mz + nz * 7;
                if (System.Math.Abs(f.height(sx, sz) - f.height(mx, mz)) > 1.5) { sx = mx - nx * 7; sz = mz - nz * 7; nx = -nx; nz = -nz; }
                double hd = System.Math.Atan2(nz, -nx);   // heading towards the span: forward = (cos h, 0, -sin h) = (-nx, -nz)
                inp.v.Clear();
                sim.reset_at(sx, sz, hd);
                sim.v = 8.5;
                Debug.Log($"MARKTEST tape span {best} ({L:0.0} m, caution {st.caution}), bike {7} m off at 30 km/h");
                bool shotHeld = false, shotSnap = false;
                float tSnap = -1f, maxStrain = -1f;
                int maxHeld = 0, maxStrips = 0;
                var mid = GodotSpace.P(new Vector3((float)mx, (float)f.height(mx, mz) + 0.8f, (float)mz));
                var side = GodotSpace.P(new Vector3((float)(mx - dx / L * 5 + nx * 2), (float)f.height(mx, mz) + 1.4f, (float)(mz - dz / L * 5 + nz * 2)));
                t = 0f;
                while (t < 4f)
                {
                    t += Time.deltaTime;
                    yield return null;
                    maxHeld = Mathf.Max(maxHeld, mp.Held);
                    maxStrips = Mathf.Max(maxStrips, mp.Strips);
                    maxStrain = Mathf.Max(maxStrain, mp.MaxStrain);
                    if (!shotHeld && mp.Held > 0 && mp.MaxStrain > 0.02f) { Shot("mark_tape_stretch.png", side, mid, 55f); shotHeld = true; }
                    if (tSnap < 0 && S.spanOff[best] && mp.Held == 0 && mp.Strips > 0) tSnap = t;
                    if (!shotSnap && tSnap > 0 && t > tSnap + 0.35f) { Shot("mark_tape_snapped.png", side, mid, 55f); shotSnap = true; }
                }
                int leaned = 0, gone = 0;
                foreach (int k in new[] { st.prev, best }) { if (S.lean[k] > 0) leaned++; if (S.gone[k] != 0) gone++; }
                Debug.Log($"MARKTEST tape: held {maxHeld}, max strain {maxStrain:0.000}, strips {maxStrips} (now {mp.Strips}), torn {S.spanOff[best]}, snapped at {tSnap:0.00} s, stakes leaned {leaned} gone {gone}, pieces {mp.Pieces}, bike v {sim.v:0.0} crash {sim.crash_on}");
                Assert.Greater(maxHeld, 0, "the tape caught on the bike");
                Assert.IsTrue(S.spanOff[best], "the span is off its tile (torn / a strip)");
            }

            // ---- fence: the nearest panel to the start
            if (sim.crash_on) { sim.get_up(); yield return null; }
            int bf = -1, bk = -1; bd = 1e18;
            for (int fi = 0; fi < M.fences.Count; fi++)
                for (int k = 0; k + 1 < M.fences[fi].Count; k++)
                {
                    if (!MarkBake.FenceSpanOk(f, M, fi, k, out _, out _)) continue;
                    var p = M.fences[fi][k];
                    double d = (p.x - spawn.x) * (p.x - spawn.x) + (p.z - spawn.z) * (p.z - spawn.z);
                    if (d < bd) { bd = d; bf = fi; bk = k; }
                }
            if (bf < 0) { Debug.Log("MARKTEST no fence panel"); yield break; }
            {
                var P = M.fences[bf];
                double ax = P[bk].x, az = P[bk].z, bx = P[bk + 1].x, bz = P[bk + 1].z;
                double mx = (ax + bx) / 2, mz = (az + bz) / 2, dx = bx - ax, dz = bz - az, L = System.Math.Sqrt(dx * dx + dz * dz);
                double nx = -dz / L, nz = dx / L;
                double sx = mx + nx * 7, sz = mz + nz * 7;
                if (System.Math.Abs(f.height(sx, sz) - f.height(mx, mz)) > 1.5) { sx = mx - nx * 7; sz = mz - nz * 7; nx = -nx; nz = -nz; }
                double hd = System.Math.Atan2(nz, -nx);
                var mid = GodotSpace.P(new Vector3((float)mx, (float)f.height(mx, mz) + 0.6f, (float)mz));
                var side = GodotSpace.P(new Vector3((float)(mx - dx / L * 5 + nx * 3), (float)f.height(mx, mz) + 1.6f, (float)(mz - dz / L * 5 + nz * 3)));
                Shot("mark_fence_before.png", side, mid, 55f);
                int p0 = mp.Pieces;
                sim.reset_at(sx, sz, hd);
                sim.v = 9.0;
                t = 0f;
                bool shot = false;
                while (t < 3f)
                {
                    t += Time.deltaTime;
                    yield return null;
                    if (!shot && S.panelOff[bf][bk]) { shot = true; t = Mathf.Max(t, 2.4f); }
                }
                Shot("mark_fence_after.png", side, mid, 55f);
                Debug.Log($"MARKTEST fence {bf} panel {bk} ({(M.fencePicket[bf] ? "picket" : "ranch")}): smashed {S.panelOff[bf][bk]}, pieces {mp.Pieces - p0}, bike v {sim.v:0.0} crash {sim.crash_on}");
                Assert.IsTrue(S.panelOff[bf][bk], "the fence panel smashed");
            }
            Debug.Log($"MARKTEST shots in {Path.GetFullPath(Shots)}");
        }

        static void Shot(string file, Vector3 from, Vector3 at, float fov)
        {
            var camGo = new GameObject("MarkCam");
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
