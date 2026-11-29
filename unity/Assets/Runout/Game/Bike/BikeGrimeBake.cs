using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Runout.Game
{
    /// Where dirt can gather on a bike part, baked once into its vertex colours (Godot grime_mud.gdshader's dirt map, done
    /// the Unity way: worked out once with real ray casts against the bike's own meshes instead of a 3D occupancy grid +
    /// pinning rows every frame; the values belong to the vertices, so they move with each rigid part for free):
    ///   R = spray: mud flung off the tyres. Each tyre's tread is sampled where mud leaves it (just behind the contact
    ///       patch, round the back and over the top: the wheel turns forward, so mud leaves it going back / up), each
    ///       point throws along the tread's direction of travel in a ~35 deg cone; a vertex gets what reaches it in a
    ///       straight line (a ray from the tread to it hits nothing else on the way: the down tube shields the seat tube).
    ///   G = crevice: share of short (6 cm) rays off the surface that hit other geometry (joints, welds, round the shock).
    ///   B = low / underside / facing forward (into the spray + the roost).
    ///   A = edge: sharp convex edges (dust and mud wear off them first, the paint shows through).
    /// Runs in a private physics scene (RaycastCommand batches on the job threads), ~0.2-1 s for the frame; cached by mesh
    /// in persistentDataPath/cache/grime (bump VER when the bake changes).
    public static class BikeGrimeBake
    {
        public const int VER = 12;
        const float CAV_LEN = 0.06f;      // m: crevice rays
        const int CAV_RAYS = 12;
        const int SPRAY_ANGLES = 14;      // tread points per tyre (from the contact round the back to over the top)
        const int SPRAY_ACROSS = 3;
        const float SPRAY_CONE = 6f;      // pow(cos) exponent: ~35 deg half cone
        const float SPRAY_REACH = 1.6f;   // m: falloff of the flung mud

        public struct Wheel { public Vector3 centre, axle; public float radius, halfWidth; }

        /// the bike's frame of reference in world space as drawn now: forward = rear axle -> front axle, up = the model's
        /// up made square to it, axle = across (the model node is placed by BikeRig, not the BikeView object)
        public static void Axes(Transform model, out Vector3 fwd, out Vector3 up, out Vector3 axle)
        {
            Transform wf = BikeRig.Find(model, "wheel_front"), wr = BikeRig.Find(model, "wheel_rear");
            fwd = wf != null && wr != null ? (wf.position - wr.position).normalized : model.right;
            up = (model.up - fwd * Vector3.Dot(model.up, fwd)).normalized;
            axle = Vector3.Cross(fwd, up).normalized;
        }

        /// the bike's tyres in world space, from its wheel nodes' meshes
        public static List<Wheel> FindWheels(Transform model)
        {
            Axes(model, out _, out _, out Vector3 axle);
            var o = new List<Wheel>();
            foreach (string name in new[] { "wheel_front", "wheel_rear" })
            {
                Transform w = BikeRig.Find(model, name);
                if (w == null) continue;
                var mfs = w.GetComponentsInChildren<MeshFilter>(true);
                float rad = 0f, wid = 0f; Vector3 c = w.position;
                // the tyre's size from its vertices (renderer bounds are world axis-aligned: wrong when the bike is turned)
                foreach (var mf in mfs)
                {
                    if (mf.sharedMesh == null || !mf.sharedMesh.isReadable) continue;
                    foreach (var v in mf.sharedMesh.vertices)
                    {
                        Vector3 p = mf.transform.TransformPoint(v) - c;
                        float a = Vector3.Dot(p, axle);
                        rad = Mathf.Max(rad, (p - axle * a).magnitude);
                        wid = Mathf.Max(wid, Mathf.Abs(a));
                    }
                }
                if (rad <= 0f) continue;
                o.Add(new Wheel { centre = c, axle = axle, radius = rad, halfWidth = Mathf.Clamp(wid * 0.5f, 0.015f, 0.05f) });
            }
            return o;
        }

        /// which renderers are "paint" (their material, as BikeMaterialSet named it, starts with "paint" / is our grime one)
        public static bool IsPaint(Material m) => m != null && (m.name.StartsWith("BikePaint") || m.name.ToLowerInvariant().StartsWith("paint") || m.name.StartsWith("Bike grime"));

        /// bakes (or loads) the masks for every mesh in `parts`; returns colours per renderer. `bike` = the drawn model.
        public static Dictionary<MeshFilter, Color32[]> Bake(Transform bike, List<MeshFilter> parts, out string log)
        {
            var result = new Dictionary<MeshFilter, Color32[]>();
            var wheels = FindWheels(bike);
            var todo = new List<MeshFilter>();
            var keys = new Dictionary<MeshFilter, string>();
            foreach (var mf in parts)
            {
                string key = CacheKey(bike, mf, wheels);
                keys[mf] = key;
                var c = LoadCache(key, mf.sharedMesh.vertexCount);
                if (c != null) result[mf] = c; else todo.Add(mf);
            }
            log = $"cached {result.Count}";
            if (todo.Count == 0) return result;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int rays = 0, verts = 0;
            FlippedVerts = 0;
            // a private physics scene with every bike part (the spray starts 1 cm outside the tread)
            var scene = SceneManager.CreateScene("BikeGrimeBake_" + Guid.NewGuid().ToString("N"), new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            var ps = scene.GetPhysicsScene();
            var made = new List<GameObject>();
            var tmpMeshes = new List<Mesh>();
            try
            {
                Transform wf = BikeRig.Find(bike, "wheel_front"), wr = BikeRig.Find(bike, "wheel_rear");
                foreach (var mf in bike.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh == null || !mf.sharedMesh.isReadable) continue;
                    // the collider in world space (a mirrored part's lossyScale can't say how it is placed: glTFast
                    // mirrors x, the model is turned 180 deg), so the rays see exactly what is drawn
                    var src = mf.sharedMesh;
                    var wv = src.vertices;
                    Matrix4x4 m = mf.transform.localToWorldMatrix;
                    for (int i = 0; i < wv.Length; i++) wv[i] = m.MultiplyPoint3x4(wv[i]);
                    var cm = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                    cm.vertices = wv;
                    var all = new List<int>();
                    for (int s2 = 0; s2 < src.subMeshCount; s2++) all.AddRange(src.GetTriangles(s2));
                    cm.SetTriangles(all, 0);
                    tmpMeshes.Add(cm);
                    var go = new GameObject("c_" + mf.name);
                    SceneManager.MoveGameObjectToScene(go, scene);
                    go.AddComponent<MeshCollider>().sharedMesh = cm;
                    made.Add(go);
                }
                Physics.SyncTransforms();
                Axes(bike, out Vector3 fwd, out Vector3 up, out _);
                float ground = float.MaxValue;
                foreach (var w in wheels) ground = Mathf.Min(ground, Vector3.Dot(w.centre, up) - w.radius);
                if (ground == float.MaxValue) ground = Vector3.Dot(bike.position, up);
                var sources = SpraySources(wheels, up, fwd);
                foreach (var mf in todo)
                {
                    // a wheel's own parts spin: their dirt goes by how far out they are, not by where the spray goes
                    int own = -1;
                    for (int w = 0; w < wheels.Count; w++)
                    {
                        Transform wt = BikeRig.Find(bike, w == 0 ? "wheel_front" : "wheel_rear");
                        if (wt != null && mf.transform.IsChildOf(wt)) own = w;
                    }
                    if (wheels.Count == 1 && own > 0) own = 0;
                    var cols = BakeMesh(mf, ps, sources, up, fwd, ground, own >= 0 ? wheels[own] : (Wheel?)null, ref rays);
                    verts += cols.Length;
                    result[mf] = cols;
                    SaveCache(keys[mf], cols);
                }
            }
            finally
            {
                foreach (var g in made) UnityEngine.Object.Destroy(g);
                foreach (var tm in tmpMeshes) UnityEngine.Object.Destroy(tm);
                SceneManager.UnloadSceneAsync(scene);
            }
            log = $"baked {todo.Count} meshes, {verts} vertices, {rays / 1000}k rays in {sw.ElapsedMilliseconds} ms ({FlippedVerts} vertices had their normal pointing in); cached {result.Count - todo.Count}";
            return result;
        }

        struct Src { public Vector3 p, dir; public float w; }

        static List<Src> SpraySources(List<Wheel> wheels, Vector3 up, Vector3 fwd)
        {
            var o = new List<Src>();
            foreach (var w in wheels)
            {
                for (int i = 0; i < SPRAY_ANGLES; i++)
                {
                    // from just behind the contact (bottom) round the back to over the top: angle a from straight down,
                    // towards the rear (the tread there moves back, then up, then forward over the top)
                    float a = Mathf.Lerp(0.15f, 3.3f, i / (float)(SPRAY_ANGLES - 1));
                    Vector3 rdir = -up * Mathf.Cos(a) - fwd * Mathf.Sin(a);            // centre -> tread point
                    Vector3 tang = Vector3.Cross(w.axle, rdir).normalized;                // the tread's motion there
                    if (Vector3.Dot(tang, -fwd * Mathf.Cos(a) + up * Mathf.Sin(a)) < 0f) tang = -tang;
                    // most mud leaves soon after the contact (and a little all the way round)
                    float wt = 0.15f + Mathf.Exp(-a / 0.9f);
                    for (int k = 0; k < SPRAY_ACROSS; k++)
                    {
                        float s = SPRAY_ACROSS == 1 ? 0f : Mathf.Lerp(-1f, 1f, k / (float)(SPRAY_ACROSS - 1));
                        Vector3 p = w.centre + rdir * (w.radius + 0.01f) + w.axle * (s * w.halfWidth);
                        o.Add(new Src { p = p, dir = tang, w = wt / SPRAY_ACROSS });
                    }
                }
            }
            return o;
        }

        static Color32[] BakeMesh(MeshFilter mf, PhysicsScene ps, List<Src> src, Vector3 up, Vector3 fwd, float ground, Wheel? spin, ref int rayCount)
        {
            Mesh mesh = mf.sharedMesh;
            Vector3[] V = mesh.vertices, N = mesh.normals;
            int n = V.Length;
            if (N == null || N.Length != n) { mesh.RecalculateNormals(); N = mesh.normals; }
            Matrix4x4 L2W = mf.transform.localToWorldMatrix;
            var P = new Vector3[n]; var Nw = new Vector3[n];
            for (int i = 0; i < n; i++) { P[i] = L2W.MultiplyPoint3x4(V[i]); Nw[i] = L2W.MultiplyVector(N[i]).normalized; }
            var qp = new QueryParameters(Physics.DefaultRaycastLayers, false, QueryTriggerInteraction.Ignore, true);
            var dirs = Hemisphere(CAV_RAYS);

            // ---- pass 1, crevices + which way is out: short rays fanned round +n AND round -n. Some of
            // dh.glb's vertex normals point inward (~11%: welds, inner faces, hard-edge seams in the export; not glTFast's
            // mirroring, which keeps them outward), so the geometry decides: the side whose rays hit less is outside
            // (inside a tube every ray hits the far wall). The crevice value = that side's hits. ----
            var cmds = new List<RaycastCommand>(n * CAV_RAYS * 2);
            for (int i = 0; i < n; i++)
                for (int side = 0; side < 2; side++)
                {
                    Vector3 nn = side == 0 ? Nw[i] : -Nw[i];
                    Vector3 t = Vector3.Cross(nn, Mathf.Abs(nn.y) < 0.9f ? Vector3.up : Vector3.right).normalized, bt = Vector3.Cross(nn, t);
                    Vector3 o = P[i] + nn * 0.002f;
                    for (int k = 0; k < dirs.Length; k++)
                        cmds.Add(new RaycastCommand(ps, o, t * dirs[k].x + bt * dirs[k].y + nn * dirs[k].z, qp, CAV_LEN));
                }
            var hits = Cast(cmds);
            rayCount += cmds.Count;
            var cav = new float[n];
            int flipped = 0;
            for (int i = 0; i < n; i++)
            {
                int hp = 0, hn = 0;
                for (int k = 0; k < CAV_RAYS; k++) { if (hits[(i * 2) * CAV_RAYS + k]) hp++; if (hits[(i * 2 + 1) * CAV_RAYS + k]) hn++; }
                if (hp > hn) { Nw[i] = -Nw[i]; flipped++; }
                cav[i] = Mathf.Min(hp, hn) / (float)CAV_RAYS;
            }
            FlippedVerts += flipped;

            // ---- pass 2, spray: from each tread point (in this vertex's cone, facing it) to just short of the vertex:
            // anything hit on the way shields it ----
            cmds.Clear();
            var owner = new List<int>(); var weight = new List<float>();
            for (int i = 0; i < n; i++)
            {
                if (spin.HasValue) break;   // (a wheel: radial, below)
                Vector3 nn = Nw[i];
                foreach (var s in src)
                {
                    Vector3 to = P[i] - s.p;
                    float dist = to.magnitude;
                    if (dist < 0.01f || dist > SPRAY_REACH * 2.5f) continue;
                    Vector3 d = to / dist;
                    float cone = Vector3.Dot(d, s.dir);
                    if (cone <= 0.5f) continue;
                    float face = -Vector3.Dot(nn, d);
                    if (face <= 0.05f) continue;
                    float w = s.w * Mathf.Pow(cone, SPRAY_CONE) * Mathf.Lerp(0.4f, 1f, face) / (1f + (dist / SPRAY_REACH) * (dist / SPRAY_REACH) * 3f);
                    if (w < 0.004f) continue;
                    cmds.Add(new RaycastCommand(ps, s.p, d, qp, Mathf.Max(0f, dist - 0.006f))); owner.Add(i); weight.Add(w);
                }
            }
            hits = Cast(cmds);
            rayCount += cmds.Count;
            var spray = new float[n];
            for (int k = 0; k < hits.Length; k++) if (!hits[k]) spray[owner[k]] += weight[k];

            // ---- edges: hard edges (a split vertex's normal vs its welded neighbours') + convexity over the triangles ----
            var weld = new Dictionary<Vector3Int, int>(); var wid = new int[n];
            for (int i = 0; i < n; i++)
            {
                var k = new Vector3Int(Mathf.RoundToInt(V[i].x * 1e4f), Mathf.RoundToInt(V[i].y * 1e4f), Mathf.RoundToInt(V[i].z * 1e4f));
                if (!weld.TryGetValue(k, out int j)) { j = weld.Count; weld[k] = j; }
                wid[i] = j;
            }
            var nsum = new Vector3[weld.Count];
            for (int i = 0; i < n; i++) nsum[wid[i]] += Nw[i];
            var conv = new float[n]; var convN = new int[n];
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var tr = mesh.GetTriangles(s);
                for (int q = 0; q + 2 < tr.Length; q += 3)
                    for (int e = 0; e < 3; e++)
                    {
                        int a = tr[q + e], bb = tr[q + (e + 1) % 3];
                        Vector3 ab = P[bb] - P[a]; float l = ab.magnitude;
                        if (l < 1e-5f) continue;
                        conv[a] += -Vector3.Dot(Nw[a], ab) / l; convN[a]++;
                        conv[bb] += Vector3.Dot(Nw[bb], ab) / l; convN[bb]++;
                    }
            }

            var cols = new Color32[n];
            for (int i = 0; i < n; i++)
            {
                float sp = 1f - Mathf.Exp(-spray[i] * 5f);
                float h = Vector3.Dot(P[i], up) - ground;
                float low = 1f - Mathf.Clamp01(h / 0.95f);
                if (spin.HasValue)
                {
                    // spinning: every part of the wheel passes the ground; the tyre and rim catch the most, the hub least
                    var w = spin.Value;
                    Vector3 d = P[i] - w.centre;
                    float r = (d - w.axle * Vector3.Dot(d, w.axle)).magnitude / Mathf.Max(0.05f, w.radius);
                    sp = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 0.95f, r));
                    low = 0.35f + 0.5f * sp;
                }
                float under = Mathf.Clamp01(-Vector3.Dot(Nw[i], up));
                float front = Mathf.Clamp01(Vector3.Dot(Nw[i], fwd));
                float bmask = Mathf.Clamp01(0.55f * low * low + 0.3f * under + 0.15f * front);
                float hard = 1f - Mathf.Clamp01(Vector3.Dot(Nw[i], nsum[wid[i]].normalized));
                float cv = convN[i] > 0 ? conv[i] / convN[i] : 0f;
                float edge = Mathf.Clamp01(hard * 4f + Mathf.Max(0f, cv) * 2.5f);
                cols[i] = new Color32(B(sp), B(Mathf.Clamp01(cav[i] * 1.4f)), B(bmask), B(edge));
            }
            return cols;
        }

        public static int FlippedVerts;

        static bool[] Cast(List<RaycastCommand> cmds)
        {
            var o = new bool[cmds.Count];
            const int BATCH = 1 << 18;
            for (int start = 0; start < cmds.Count; start += BATCH)
            {
                int cnt = Mathf.Min(BATCH, cmds.Count - start);
                var c = new NativeArray<RaycastCommand>(cnt, Allocator.TempJob);
                var h = new NativeArray<RaycastHit>(cnt, Allocator.TempJob);
                for (int k = 0; k < cnt; k++) c[k] = cmds[start + k];
                RaycastCommand.ScheduleBatch(c, h, 256, 1).Complete();
                for (int k = 0; k < cnt; k++) o[start + k] = h[k].collider != null;
                c.Dispose(); h.Dispose();
            }
            return o;
        }

        static byte B(float v) => (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255f);

        static Vector3[] Hemisphere(int k)
        {
            // cosine-ish spread round +z (golden angle spiral), leaning out from the surface
            var o = new Vector3[k];
            for (int i = 0; i < k; i++)
            {
                float u = (i + 0.5f) / k, r = Mathf.Sqrt(u), a = i * 2.39996f;
                o[i] = new Vector3(r * Mathf.Cos(a), r * Mathf.Sin(a), Mathf.Sqrt(Mathf.Max(0.05f, 1f - u)));
                o[i].Normalize();
            }
            return o;
        }

        // ---- cache ----
        static string CacheDir => Path.Combine(Application.persistentDataPath, "cache", "grime");

        static string CacheKey(Transform bike, MeshFilter mf, List<Wheel> wheels)
        {
            var m = mf.sharedMesh;
            unchecked
            {
                long h = 1469598103934665603L;
                void Mix(float f) { h = (h ^ Mathf.RoundToInt(f * 1000f)) * 1099511628211L; }
                Mix(VER * 0.001f); Mix(m.vertexCount); Mix(m.subMeshCount);
                var b = m.bounds; Mix(b.center.x); Mix(b.center.y); Mix(b.center.z); Mix(b.size.x); Mix(b.size.y); Mix(b.size.z);
                // (to the cm: the suspension's sag moves parts a little between rides)
                void MixC(float f) { h = (h ^ Mathf.RoundToInt(f * 100f)) * 1099511628211L; }
                foreach (var w in wheels)
                {
                    Vector3 l = bike.InverseTransformPoint(w.centre); MixC(l.x); MixC(l.y); MixC(l.z); MixC(w.radius);
                }
                Vector3 pl = bike.InverseTransformPoint(mf.transform.position); MixC(pl.x); MixC(pl.y); MixC(pl.z);
                foreach (char c in mf.name) h = (h ^ c) * 1099511628211L;
                return h.ToString("x16");
            }
        }

        static Color32[] LoadCache(string key, int count)
        {
            try
            {
                string p = Path.Combine(CacheDir, key + ".bin");
                if (!File.Exists(p)) return null;
                byte[] b = File.ReadAllBytes(p);
                if (b.Length != count * 4) return null;
                var c = new Color32[count];
                for (int i = 0; i < count; i++) c[i] = new Color32(b[i * 4], b[i * 4 + 1], b[i * 4 + 2], b[i * 4 + 3]);
                return c;
            }
            catch (Exception) { return null; }
        }

        static void SaveCache(string key, Color32[] c)
        {
            try
            {
                Directory.CreateDirectory(CacheDir);
                var b = new byte[c.Length * 4];
                for (int i = 0; i < c.Length; i++) { b[i * 4] = c[i].r; b[i * 4 + 1] = c[i].g; b[i * 4 + 2] = c[i].b; b[i * 4 + 3] = c[i].a; }
                File.WriteAllBytes(Path.Combine(CacheDir, key + ".bin"), b);
            }
            catch (Exception e) { Debug.LogWarning("BikeGrimeBake: cache not written: " + e.Message); }
        }
    }
}
