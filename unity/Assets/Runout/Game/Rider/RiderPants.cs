using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// Simple riding shorts (MTB baggies, hem below the knee) or trousers on the Humanoid rider, Mixamo-style: a second skinned mesh grown out of the character's own
    /// lower body, so the same bones and weights move it (no cloth sim, nothing can lag or explode).
    /// Built once on the rest pose: the body's triangles weighted to the hips / legs between the waist and the ankles are
    /// copied (welded, subdivided to ~1.5 cm so folds have vertices), the hems snapped straight, pushed out along the
    /// normals by a snug ease (riding trousers, not sweatpants: tighter at the waist, a little looser down the leg, a bulge over
    /// them), smoothed a little so the cloth bridges the muscle shapes instead of shrink-wrapping them, then given a few
    /// folds: creases behind / over the knee, cloth stacked above the cuffs, a couple of drag lines from the crotch.
    /// UVs are cylindrical round each leg (two panels meeting up the middle, like real trousers) in metres / `tile`, so a fabric scan (Art/Textures,
    /// Poly Haven, CC0) lies at its real size. The material is HDRP/Lit, double sided (the open hems show the inside).
    /// The model must be Read/Write enabled. Built by RideBootstrap after the helmet, before RiderView.
    public sealed class RiderPants : MonoBehaviour
    {
        [Tooltip("the fabric's grey weave (Art/Textures/<fabric>/<fabric>_grey_2k), dyed by colour")] public Texture fabric;
        [Tooltip("the fabric's normal map (<fabric>_nor_gl_2k, imported as a normal map)")] public Texture normal;
        public Color colour = new Color(0.17f, 0.18f, 0.2f);
        [Tooltip("metres the fabric scan covers")] public float tile = 0.42f;
        public float normalScale = 1.3f;
        [Range(0f, 1f)] public float smoothness = 0.12f;
        [Tooltip("waistband height above the hip joints, m")] public float waistUp = 0.12f;
        [Tooltip("shorts (hem just below the knee: MTB baggies) or full-length trousers")] public bool shorts = true;
        [Tooltip("shorts: hem this far below the knee joint, m")] public float belowKnee = 0.07f;
        [Tooltip("trousers: hem height above the ankle joint, m")] public float ankleUp = 0.045f;
        [Tooltip("x how loose the cloth sits")] public float ease = 1f;
        [Tooltip("x how deep the folds are")] public float folds = 1f;

        public SkinnedMeshRenderer Shell { get; private set; }

        const float RIDER_H = 1.77f;   // (the model's height in metres: the mesh's own units are measured against it)

        public void Build(Animator character)
        {
            if (character == null || !character.isHuman) return;
            if (Shell != null) Destroy(Shell.gameObject);
            Transform lul = character.GetBoneTransform(HumanBodyBones.LeftUpperLeg), rul = character.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            Transform lll = character.GetBoneTransform(HumanBodyBones.LeftLowerLeg), rll = character.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            Transform lft = character.GetBoneTransform(HumanBodyBones.LeftFoot), rft = character.GetBoneTransform(HumanBodyBones.RightFoot);
            Transform hips = character.GetBoneTransform(HumanBodyBones.Hips), spine = character.GetBoneTransform(HumanBodyBones.Spine);
            if (lul == null || rul == null || lll == null || rll == null || lft == null || rft == null || hips == null)
            { Debug.LogWarning("RiderPants: the character has no full leg rig"); return; }
            SkinnedMeshRenderer body = null;
            foreach (var smr in character.GetComponentsInChildren<SkinnedMeshRenderer>())
                if (smr.sharedMesh != null && System.Array.IndexOf(smr.bones, lul) >= 0 && (body == null || smr.sharedMesh.vertexCount > body.sharedMesh.vertexCount))
                    body = smr;
            if (body == null || !body.sharedMesh.isReadable) { Debug.LogWarning("RiderPants: no readable skinned body mesh"); return; }
            var src = body.sharedMesh;
            var bones = body.bones;
            var bind = src.bindposes;
            int Bi(Transform t) => t != null ? System.Array.IndexOf(bones, t) : -1;
            Vector3 Bp(int i) => i >= 0 ? bind[i].inverse.MultiplyPoint3x4(Vector3.zero) : Vector3.zero;
            int iLul = Bi(lul), iRul = Bi(rul), iLll = Bi(lll), iRll = Bi(rll), iLft = Bi(lft), iRft = Bi(rft), iHips = Bi(hips), iSpine = Bi(spine);
            if (iLul < 0 || iRul < 0 || iLft < 0 || iRft < 0) { Debug.LogWarning("RiderPants: leg bones not skinned"); return; }

            // which bones the trousers cover: the hips and everything under the upper legs except the feet (twist bones too)
            var lower = new bool[bones.Length];
            var under = new bool[bones.Length];   // spine: the waistband part
            for (int b = 0; b < bones.Length; b++)
            {
                Transform t = bones[b];
                if (t == null) continue;
                if (t == hips) { lower[b] = true; continue; }
                if (t == spine) { under[b] = true; continue; }
                if ((t.IsChildOf(lul) || t.IsChildOf(rul)) && !t.IsChildOf(lft) && !t.IsChildOf(rft)) lower[b] = true;
            }

            float k = src.bounds.size.y / RIDER_H;   // mesh units per metre
            Vector3 hipL = Bp(iLul), hipR = Bp(iRul), kneeL = Bp(iLll), kneeR = Bp(iRll), ankL = Bp(iLft), ankR = Bp(iRft);
            float waistY = (hipL.y + hipR.y) * 0.5f + waistUp * k;
            float hemY = shorts ? (kneeL.y + kneeR.y) * 0.5f - belowKnee * k : (ankL.y + ankR.y) * 0.5f + ankleUp * k;
            float sHem = Mathf.Clamp01(((hipL.y + hipR.y) * 0.5f - hemY) / ((hipL.y + hipR.y - ankL.y - ankR.y) * 0.5f + 1e-6f));   // (legs straight in the rest pose)

            // ---- the body's triangles inside the trousers, welded (its UV / normal seams split vertices)
            var sv = src.vertices;
            var sw = src.boneWeights;
            var st = src.triangles;
            var inside = new bool[sv.Length];
            for (int i = 0; i < sv.Length; i++)
            {
                var w = sw[i];
                float cover = W(w, lower) + 0.6f * W(w, under);
                inside[i] = cover >= 0.6f && sv[i].y <= waistY + 0.02f * k && sv[i].y >= hemY - 0.02f * k;
            }
            var pos = new List<Vector3>();
            var wts = new List<BoneWeight>();
            var weld = new Dictionary<Vector3Int, int>();
            var map = new int[sv.Length];
            float q = 0.0005f * k;
            for (int i = 0; i < sv.Length; i++)
            {
                map[i] = -1;
                if (!inside[i]) continue;
                var key = new Vector3Int(Mathf.RoundToInt(sv[i].x / q), Mathf.RoundToInt(sv[i].y / q), Mathf.RoundToInt(sv[i].z / q));
                if (!weld.TryGetValue(key, out int id)) { id = pos.Count; pos.Add(sv[i]); wts.Add(sw[i]); weld[key] = id; }
                map[i] = id;
            }
            var tri = new List<int>();
            for (int t = 0; t < st.Length; t += 3)
            {
                int a = map[st[t]], b = map[st[t + 1]], c = map[st[t + 2]];
                if (a < 0 || b < 0 || c < 0 || a == b || b == c || a == c) continue;
                tri.Add(a); tri.Add(b); tri.Add(c);
            }
            if (tri.Count == 0) { Debug.LogWarning("RiderPants: no lower-body triangles found"); return; }

            // ---- subdivide (4-way, shared midpoints: no cracks) until the edges are ~1.5 cm
            for (int round = 0; round < 3 && MeanEdge(pos, tri) > 0.018f * k; round++)
            {
                var mid = new Dictionary<long, int>();
                int Mid(int a, int b)
                {
                    long key2 = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    if (mid.TryGetValue(key2, out int m)) return m;
                    m = pos.Count;
                    pos.Add((pos[a] + pos[b]) * 0.5f);
                    wts.Add(Blend(wts[a], wts[b]));
                    mid[key2] = m;
                    return m;
                }
                var nt = new List<int>(tri.Count * 4);
                for (int t = 0; t < tri.Count; t += 3)
                {
                    int a = tri[t], b = tri[t + 1], c = tri[t + 2];
                    int ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
                    nt.AddRange(new[] { a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca });
                }
                tri = nt;
            }
            int n = pos.Count;

            // ---- open edges = the hems: snapped straight
            var edgeUse = new Dictionary<long, int>();
            for (int t = 0; t < tri.Count; t += 3)
                for (int e = 0; e < 3; e++)
                {
                    int a = tri[t + e], b = tri[t + (e + 1) % 3];
                    long key2 = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    edgeUse[key2] = edgeUse.TryGetValue(key2, out int c) ? c + 1 : 1;
                }
            var rim = new bool[n];
            foreach (var kv in edgeUse)
                if (kv.Value == 1) { rim[(int)(kv.Key >> 32)] = true; rim[(int)(kv.Key & 0xffffffff)] = true; }
            for (int i = 0; i < n; i++)
            {
                if (!rim[i]) continue;
                var p = pos[i];
                if (p.y < hemY + 0.06f * k) p.y = hemY;
                else if (p.y > waistY - 0.06f * k) p.y = waistY;
                pos[i] = p;
            }

            // ---- where each vertex is, read round EACH leg (like a pair of trousers is two leg panels sewn up the middle):
            // how far down it (s 0 hip joint .. 1 ankle, < 0 above the hip joint), its angle round the leg (0 = front, the
            // wrap at the back) and distance from the leg's axis; leg = the nearer one, pelvis = above the hip joints
            float lenL = (kneeL - hipL).magnitude + (ankL - kneeL).magnitude, lenR = (kneeR - hipR).magnitude + (ankR - kneeR).magnitude;
            float sKnee = 0.5f * ((kneeL - hipL).magnitude / lenL + (kneeR - hipR).magnitude / lenR);
            var legS = new float[2, n]; var legA = new float[2, n]; var legR = new float[2, n];
            var leg = new int[n]; var pelvis = new bool[n]; var waistK = new float[n];
            for (int i = 0; i < n; i++)
            {
                var p = pos[i];
                float best = float.MaxValue;
                for (int side = 0; side < 2; side++)
                {
                    Vector3 h = side == 0 ? hipL : hipR;
                    float d = SegDist(p, h, side == 0 ? kneeL : kneeR, side == 0 ? ankL : ankR, out float sv0, out Vector3 ax);
                    if (p.y > h.y) ax = new Vector3(h.x, p.y, h.z);
                    Vector3 r = p - ax; r.y = 0f;
                    legS[side, i] = sv0; legR[side, i] = r.magnitude;
                    legA[side, i] = Mathf.Atan2(r.x * (side == 1 ? -1f : 1f), r.z);   // (mirrored: same seam on both legs)
                    if (d < best) { best = d; leg[i] = side; }
                }
                float hy = leg[i] == 0 ? hipL.y : hipR.y;
                pelvis[i] = p.y > hy;
                waistK[i] = pelvis[i] ? Mathf.Clamp01((p.y - hy) / (waistY - hy + 1e-6f)) : 0f;
            }
            float S(int i) => legS[leg[i], i];
            float Ang(int i) => legA[leg[i], i];
            float Len(int i) => leg[i] == 1 ? lenR : lenL;

            // ---- normals, the ease out from the body (snug: riding trousers, not sweatpants), a light drape and the folds
            var nrm = Normals(pos, tri);
            var nb = Neighbours(n, tri);
            var offs = new float[n];
            for (int i = 0; i < n; i++)
            {
                float t;
                if (pelvis[i]) t = Mathf.Lerp(0.009f, 0.004f, waistK[i]);
                else
                {
                    float sk = S(i);
                    if (shorts) t = Curve(sk / sHem, 0f, 0.011f, 0.4f, 0.016f, 0.8f, 0.024f, 1f, 0.03f);   // baggy, flaring to the hem
                    else t = Curve(sk, 0f, 0.009f, 0.35f, 0.012f, 0.72f, 0.016f, 1f, 0.02f);
                    if (!shorts) t += 0.008f * Gauss((sk - sKnee) / 0.075f) * Mathf.Max(0f, nrm[i].z);   // knee pad under it
                }
                offs[i] = t * ease * k;
            }
            for (int i = 0; i < n; i++) pos[i] += nrm[i] * offs[i];
            for (int pass = 0; pass < 2; pass++) pos = Smooth(pos, nb, rim, 0.35f);
            nrm = Normals(pos, tri);
            for (int i = 0; i < n; i++)
            {
                float f = 0f;
                if (pelvis[i]) f += 0.002f * Mathf.SmoothStep(0.8f, 0.92f, waistK[i]);   // a waistband step
                else
                {
                    float sk = Mathf.Max(0f, S(i)), d = sk * Len(i) / k, a = Ang(i), front = nrm[i].z, sd = leg[i] * 7.3f;
                    // irregular: each fold's phase wanders round the leg and its depth comes and goes (no tidy rings)
                    float wob = 2.5f * Mathf.PerlinNoise(a * 0.9f + sd, d * 7f), amp = 0.35f + 0.9f * Mathf.PerlinNoise(a * 1.4f + 3f + sd, d * 5f);
                    // shorts: loose cloth hanging in long folds down to the hem
                    if (shorts) f += 0.0048f * amp * Mathf.SmoothStep(0.4f, 1f, sk / sHem) * (0.5f + 0.5f * Mathf.Sin(a * 6f + 1.5f * wob + sd));
                    // the knee: creases round the leg, deepest behind it where the cloth bunches
                    if (!shorts) f += 0.0032f * amp * Gauss((sk - sKnee) / 0.1f) * (0.5f + 0.5f * Mathf.Max(0f, -front)) *
                         (0.5f + 0.5f * Mathf.Sin(d * 2f * Mathf.PI / 0.05f + 1.4f * Mathf.Sin(a * 1.3f + sd) + wob));
                    // cloth stacked above the cuffs, winding
                    if (!shorts) f += 0.0042f * amp * Mathf.SmoothStep(0.8f, 0.97f, sk) *
                         (0.5f + 0.5f * Mathf.Sin(d * 2f * Mathf.PI / 0.036f + 2f * Mathf.Sin(a + sd) + wob));
                    // drag lines out of the crotch, diagonal over the front of the thighs
                    f += 0.0022f * amp * Mathf.Max(0f, front) * Gauss((sk - 0.14f) / 0.1f) *
                         (0.5f + 0.5f * Mathf.Sin((d + 0.7f * a * legR[leg[i], i] / k) * 2f * Mathf.PI / 0.08f + wob));
                }
                pos[i] += nrm[i] * (f * folds * k);
            }
            nrm = Normals(pos, tri);

            // ---- UVs: metres round / down the leg each triangle mostly belongs to (the seam where the panels meet runs
            // up the middle, front and back, as on real trousers; the wrap seam at the back of each leg is split)
            var oPos = new List<Vector3>(); var oNrm = new List<Vector3>(); var oUv = new List<Vector2>(); var oW = new List<BoneWeight>();
            var oTri = new List<int>(tri.Count);
            var outId = new Dictionary<long, int>();
            float span = tile * k;
            for (int t = 0; t < tri.Count; t += 3)
            {
                int i0 = tri[t], i1 = tri[t + 1], i2 = tri[t + 2];
                int side = leg[i0] + leg[i1] + leg[i2] >= 2 ? 1 : 0;
                float a0 = legA[side, i0], a1 = legA[side, i1], a2 = legA[side, i2];
                bool wrap = Mathf.Max(a0, Mathf.Max(a1, a2)) - Mathf.Min(a0, Mathf.Min(a1, a2)) > Mathf.PI;
                for (int c = 0; c < 3; c++)
                {
                    int i = tri[t + c];
                    float ai = legA[side, i];
                    bool shift = wrap && ai < 0f;
                    long key2 = ((long)i << 2) | ((long)side << 1) | (shift ? 1L : 0L);
                    if (!outId.TryGetValue(key2, out int o))
                    {
                        float aa = ai + (shift ? 2f * Mathf.PI : 0f);
                        float v = -legS[side, i] * (side == 1 ? lenR : lenL);
                        float r = Mathf.Max(legR[side, i], 0.05f * k);
                        o = oPos.Count;
                        oPos.Add(pos[i]); oNrm.Add(nrm[i]); oW.Add(wts[i]);
                        oUv.Add(new Vector2(aa * r / span, v / span));
                        outId[key2] = o;
                    }
                    oTri.Add(o);
                }
            }
            var mesh = new Mesh { name = "RiderPants", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.SetVertices(oPos); mesh.SetNormals(oNrm); mesh.SetUVs(0, oUv);
            mesh.boneWeights = oW.ToArray();
            mesh.bindposes = bind;
            mesh.SetTriangles(oTri, 0);
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();

            var go = new GameObject("Pants");
            go.transform.SetParent(body.transform.parent, false);
            go.transform.localPosition = body.transform.localPosition;
            go.transform.localRotation = body.transform.localRotation;
            go.transform.localScale = body.transform.localScale;
            go.layer = body.gameObject.layer;
            var shell = go.AddComponent<SkinnedMeshRenderer>();
            shell.bones = bones;
            shell.rootBone = body.rootBone;
            shell.sharedMesh = mesh;
            shell.localBounds = body.localBounds;
            shell.updateWhenOffscreen = body.updateWhenOffscreen;
            shell.sharedMaterial = Material();
            Shell = shell;
            Debug.Log($"RiderPants: {oPos.Count} vertices, {oTri.Count / 3} triangles (from {src.vertexCount}), waist {waistY / k:F2} m, hem {hemY / k:F2} m");
        }

        Material Material()
        {
            var m = new Material(Shader.Find("HDRP/Lit")) { name = "RiderPants", hideFlags = HideFlags.DontSave };
            m.SetColor("_BaseColor", colour);
            if (fabric != null) { m.SetTexture("_BaseColorMap", fabric); }
            if (normal != null) { m.SetTexture("_NormalMap", normal); m.SetFloat("_NormalScale", normalScale); }
            m.SetFloat("_Smoothness", smoothness);
            m.SetFloat("_Metallic", 0f);
            m.SetFloat("_DoubleSidedEnable", 1f); m.SetFloat("_CullMode", 0f); m.SetFloat("_CullModeForward", 0f);
            m.EnableKeyword("_DOUBLESIDED_ON");
            HDMaterial.ValidateMaterial(m);
            return m;
        }

        // ---- helpers
        static float W(BoneWeight w, bool[] set)
        {
            float x = 0f;
            if (w.boneIndex0 < set.Length && set[w.boneIndex0]) x += w.weight0;
            if (w.boneIndex1 < set.Length && set[w.boneIndex1]) x += w.weight1;
            if (w.boneIndex2 < set.Length && set[w.boneIndex2]) x += w.weight2;
            if (w.boneIndex3 < set.Length && set[w.boneIndex3]) x += w.weight3;
            return x;
        }

        static BoneWeight Blend(BoneWeight a, BoneWeight b)
        {
            var d = new Dictionary<int, float>();
            void Add(int i, float w) { if (w > 0f) d[i] = (d.TryGetValue(i, out float o) ? o : 0f) + w * 0.5f; }
            Add(a.boneIndex0, a.weight0); Add(a.boneIndex1, a.weight1); Add(a.boneIndex2, a.weight2); Add(a.boneIndex3, a.weight3);
            Add(b.boneIndex0, b.weight0); Add(b.boneIndex1, b.weight1); Add(b.boneIndex2, b.weight2); Add(b.boneIndex3, b.weight3);
            var l = new List<KeyValuePair<int, float>>(d);
            l.Sort((x, y) => y.Value.CompareTo(x.Value));
            float sum = 0f;
            for (int i = 0; i < l.Count && i < 4; i++) sum += l[i].Value;
            var r = new BoneWeight();
            if (sum <= 0f) return a;
            if (l.Count > 0) { r.boneIndex0 = l[0].Key; r.weight0 = l[0].Value / sum; }
            if (l.Count > 1) { r.boneIndex1 = l[1].Key; r.weight1 = l[1].Value / sum; }
            if (l.Count > 2) { r.boneIndex2 = l[2].Key; r.weight2 = l[2].Value / sum; }
            if (l.Count > 3) { r.boneIndex3 = l[3].Key; r.weight3 = l[3].Value / sum; }
            return r;
        }

        static float MeanEdge(List<Vector3> p, List<int> t)
        {
            double sum = 0; int c = 0;
            for (int i = 0; i < t.Count; i += 3) { sum += (p[t[i]] - p[t[i + 1]]).magnitude + (p[t[i + 1]] - p[t[i + 2]]).magnitude + (p[t[i + 2]] - p[t[i]]).magnitude; c += 3; }
            return c > 0 ? (float)(sum / c) : 0f;
        }

        /// distance from p to the polyline a-b-c, its position along it (0..1 by length) and the nearest point
        static float SegDist(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out float s, out Vector3 at)
        {
            float l1 = (b - a).magnitude, l2 = (c - b).magnitude, L = l1 + l2 + 1e-6f;
            float t1 = Mathf.Clamp01(Vector3.Dot(p - a, b - a) / (l1 * l1 + 1e-9f));
            float t2 = Mathf.Clamp01(Vector3.Dot(p - b, c - b) / (l2 * l2 + 1e-9f));
            Vector3 q1 = a + (b - a) * t1, q2 = b + (c - b) * t2;
            float d1 = (p - q1).magnitude, d2 = (p - q2).magnitude;
            // above the hip joint: keep counting upward (negative) so the pelvis test sees it
            if (d1 <= d2) { at = q1; s = Vector3.Dot(p - a, (b - a) / (l1 + 1e-9f)) / L; return d1; }
            at = q2; s = (l1 + t2 * l2) / L; return d2;
        }

        static float Gauss(float x) => Mathf.Exp(-x * x);

        static float Curve(float x, float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3)
        {
            if (x <= x1) return Mathf.Lerp(y0, y1, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(x0, x1, x)));
            if (x <= x2) return Mathf.Lerp(y1, y2, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(x1, x2, x)));
            return Mathf.Lerp(y2, y3, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(x2, x3, x)));
        }

        static Vector3[] Normals(List<Vector3> p, List<int> t)
        {
            var nr = new Vector3[p.Count];
            for (int i = 0; i < t.Count; i += 3)
            {
                Vector3 f = Vector3.Cross(p[t[i + 1]] - p[t[i]], p[t[i + 2]] - p[t[i]]);
                nr[t[i]] += f; nr[t[i + 1]] += f; nr[t[i + 2]] += f;
            }
            for (int i = 0; i < nr.Length; i++) nr[i] = nr[i].sqrMagnitude > 0f ? nr[i].normalized : Vector3.up;
            return nr;
        }

        static List<int>[] Neighbours(int n, List<int> t)
        {
            var nb = new List<int>[n];
            for (int i = 0; i < n; i++) nb[i] = new List<int>(6);
            for (int i = 0; i < t.Count; i += 3)
                for (int e = 0; e < 3; e++)
                {
                    int a = t[i + e], b = t[i + (e + 1) % 3];
                    if (!nb[a].Contains(b)) nb[a].Add(b);
                    if (!nb[b].Contains(a)) nb[b].Add(a);
                }
            return nb;
        }

        static List<Vector3> Smooth(List<Vector3> p, List<int>[] nb, bool[] fixedV, float lambda)
        {
            var o = new List<Vector3>(p);
            for (int i = 0; i < p.Count; i++)
            {
                if (fixedV[i] || nb[i].Count == 0) continue;
                Vector3 m = Vector3.zero;
                foreach (int j in nb[i]) m += p[j];
                m /= nb[i].Count;
                o[i] = p[i] + (m - p[i]) * lambda;
            }
            return o;
        }
    }
}
