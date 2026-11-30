using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// A belt round the rider's waist with a carabiner clipped on the right hip, a ball chain off it and a bike-park pass
    /// on the end that streams and flaps in the air.
    /// Belt: a webbing band fitted to the body's own waist (the skinned mesh's cross-section at belt height, rest pose)
    /// with a buckle, parented to the Hips bone. Dangling part: the light way games do it (Dynamic Bone / Magica's bone
    /// cloth): a few points (carabiner, chain links, the card's top and bottom) stepped with Verlet in the world, pinned to
    /// the belt every substep, quadratic air drag from their own speed through still air (fast riding = the chain
    /// streams back, the card flaps), a little turbulence, distance constraints, kept out of the right thigh. The card's
    /// twist about its long axis is a damped spring kicked by the turbulence. Microseconds a frame; a jump in the anchor
    /// (respawn, ride from here) just resets it hanging. Runs in LateUpdate, after the rider is posed (SimHost.Update).
    [DefaultExecutionOrder(500)]
    public sealed class RiderBelt : MonoBehaviour
    {
        public Color webbing = new Color(0.07f, 0.07f, 0.08f);
        public Color carabinerColour = new Color(1f, 0.42f, 0.08f);
        [Tooltip("belt centre below the shorts' waistband / the hip joints + 0.12 m, m")] public float down = 0.005f;
        [Tooltip("x the air drag (how hard the chain + card are blown back)")] public float drag = 1f;
        [Tooltip("x the flutter")] public float flutter = 1f;
        public string passTitle = "RUNOUT";
        public string passNumber = "No. 042";

        Transform _hips;
        Vector3 _anchorLocal;            // the carabiner's top, in the Hips bone's frame
        Transform _thighA, _thighB;      // right upper / lower leg: a capsule the chain stays out of
        float _thighR;
        readonly List<Vector3> _p = new List<Vector3>(), _pp = new List<Vector3>();
        readonly List<float> _len = new List<float>(), _cd = new List<float>();
        Vector3 _lastAnchor; bool _have;
        float _tw, _twV, _time;          // card twist (rad) and its speed
        Transform _carabiner, _card;
        Mesh _chainMesh;
        GameObject _chainGo;
        readonly List<Vector3> _cv = new List<Vector3>(); readonly List<Vector3> _cn = new List<Vector3>(); readonly List<int> _ci = new List<int>();

        const int CHAIN_LINKS = 5;
        const float CARABINER = 0.062f, LINK = 0.022f, CARD_W = 0.054f, CARD_H = 0.086f, BALL_R = 0.0016f, BALL_PITCH = 0.0042f;

        public void Build(Animator character)
        {
            if (character == null || !character.isHuman) return;
            _hips = character.GetBoneTransform(HumanBodyBones.Hips);
            _thighA = character.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            _thighB = character.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            if (_hips == null || _thighA == null || _thighB == null) return;
            Transform root = character.transform;
            Transform lul = character.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            float hipY = root.InverseTransformPoint((lul.position + _thighA.position) * 0.5f).y;
            float beltY = hipY + 0.12f - down;
            Vector3 c = root.InverseTransformPoint(_hips.position); c.y = beltY;

            // ---- the waist's cross-section: per angle the furthest body vertex within 2 cm of the belt's height
            // ---- the waist's own shape at the belt's top and bottom edges: per angle the outermost skin within 7 mm of
            // each edge's height (no smoothing outwards: snug on the skin, following the torso's taper and its dips)
            const int BINS = 96;
            const float THICK = 0.004f, HIGH = 0.036f;
            var pantsOn = character.GetComponent<RiderPants>();
            float CLEAR = pantsOn != null && pantsOn.Shell != null ? 0.011f : 0.0025f;   // (over shorts' waistband, else on the skin)
            var rLo = new float[BINS]; var rHi = new float[BINS];
            float yLo = beltY - HIGH * 0.5f, yHi = beltY + HIGH * 0.5f;
            foreach (var smr in character.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (smr.sharedMesh == null || !smr.sharedMesh.isReadable || smr.name == "Pants" || smr.name == "Belt") continue;
                var baked = new Mesh();
                smr.BakeMesh(baked, true);
                foreach (var v in baked.vertices)
                {
                    Vector3 p = root.InverseTransformPoint(smr.transform.TransformPoint(v));
                    float dx = p.x - c.x, dz = p.z - c.z, r = Mathf.Sqrt(dx * dx + dz * dz);
                    if (r > 0.3f) continue;
                    int b = ((int)Mathf.Floor((Mathf.Atan2(dx, dz) / (2f * Mathf.PI) + 1f) * BINS)) % BINS;
                    if (Mathf.Abs(p.y - yLo) < 0.007f) rLo[b] = Mathf.Max(rLo[b], r);
                    if (Mathf.Abs(p.y - yHi) < 0.007f) rHi[b] = Mathf.Max(rHi[b], r);
                }
                Destroy(baked);
            }
            float[] Fill(float[] r)   // empty bins (no vertex that close): from their nearest neighbours each way
            {
                var o = (float[])r.Clone();
                for (int b = 0; b < BINS; b++)
                {
                    if (r[b] > 0f) continue;
                    int lo = 1, hi = 1;
                    while (lo < BINS && r[(b - lo + BINS) % BINS] <= 0f) lo++;
                    while (hi < BINS && r[(b + hi) % BINS] <= 0f) hi++;
                    float ra = r[(b - lo + BINS) % BINS], rb = r[(b + hi) % BINS];
                    o[b] = ra > 0f && rb > 0f ? Mathf.Lerp(ra, rb, lo / (float)(lo + hi)) : 0.15f;
                }
                // a light even smoothing (a belt doesn't dip into every vertex), never under the skin by more than a mm
                var raw = (float[])o.Clone();
                for (int pass = 0; pass < 2; pass++)
                {
                    var q = (float[])o.Clone();
                    for (int b = 0; b < BINS; b++) q[b] = Mathf.Max(raw[b] - 0.001f, (o[(b + BINS - 1) % BINS] + 2f * o[b] + o[(b + 1) % BINS]) * 0.25f);
                    o = q;
                }
                return o;
            }
            rLo = Fill(rLo); rHi = Fill(rHi);
            var rBin = new float[BINS];
            for (int b = 0; b < BINS; b++) rBin[b] = Mathf.Max(rLo[b], rHi[b]);

            // ---- the band (outer, inner, top, bottom faces) + a buckle at the front
            var go = new GameObject("Belt");
            go.transform.SetParent(root, false);
            var v3 = new List<Vector3>(); var n3 = new List<Vector3>(); var uv = new List<Vector2>(); var tr = new List<int>();
            void Ring(float dr, bool outward)   // a face round the waist (outer or inner), bottom edge on rLo, top on rHi
            {
                int start = v3.Count;
                float arc = 0f; Vector3 prev = Vector3.zero;
                for (int b = 0; b <= BINS; b++)
                {
                    int bb = b % BINS;
                    float a = (bb + 0.5f) * 2f * Mathf.PI / BINS;
                    var dir = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
                    var pl = c + dir * (rLo[bb] + CLEAR + dr) + Vector3.down * (HIGH * 0.5f);
                    var ph = c + dir * (rHi[bb] + CLEAR + dr) + Vector3.up * (HIGH * 0.5f);
                    if (b > 0) arc += (pl - prev).magnitude; prev = pl;
                    // (the normal leans with the taper)
                    Vector3 side = Vector3.Cross(Vector3.up, dir);
                    Vector3 nn = Vector3.Cross(ph - pl, side).normalized;
                    if (Vector3.Dot(nn, dir) < 0f) nn = -nn;
                    if (!outward) nn = -nn;
                    v3.Add(pl); n3.Add(nn); uv.Add(new Vector2(arc / 0.05f, 0f));
                    v3.Add(ph); n3.Add(nn); uv.Add(new Vector2(arc / 0.05f, 1f));
                }
                for (int b = 0; b < BINS; b++) { int i = start + b * 2; tr.AddRange(new[] { i, i + 1, i + 2, i + 2, i + 1, i + 3 }); }
            }
            Ring(THICK, true);
            Ring(0f, false);
            for (int side = 0; side < 2; side++)    // top / bottom: a strip from inner to outer
            {
                float y = side == 0 ? HIGH * 0.5f : -HIGH * 0.5f;
                var rr = side == 0 ? rHi : rLo;
                int s0 = v3.Count;
                for (int b = 0; b <= BINS; b++)
                {
                    int bb = b % BINS;
                    float a = (bb + 0.5f) * 2f * Mathf.PI / BINS, r = rr[bb] + CLEAR;
                    var dir = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
                    Vector3 nn = side == 0 ? Vector3.up : Vector3.down;
                    v3.Add(c + dir * r + Vector3.up * y); n3.Add(nn); uv.Add(Vector2.zero);
                    v3.Add(c + dir * (r + THICK) + Vector3.up * y); n3.Add(nn); uv.Add(Vector2.zero);
                }
                for (int b = 0; b < BINS; b++) { int i = s0 + b * 2; tr.AddRange(new[] { i, i + 2, i + 1, i + 1, i + 2, i + 3 }); }
            }
            // skinned like the body under it (each belt vertex takes the weights of the nearest body vertex), so it follows
            // the pelvis AND the lower back as the rider bends instead of lifting off rigidly
            SkinnedMeshRenderer body = null;
            foreach (var smr in character.GetComponentsInChildren<SkinnedMeshRenderer>())
                if (smr.sharedMesh != null && smr.sharedMesh.isReadable && smr.name != "Pants" && (body == null || smr.sharedMesh.vertexCount > body.sharedMesh.vertexCount)) body = smr;
            var bm = new Mesh { name = "Belt" };
            if (body != null)
            {
                Matrix4x4 toMesh = body.transform.worldToLocalMatrix * root.localToWorldMatrix;
                var bv = body.sharedMesh.vertices; var bw = body.sharedMesh.boneWeights;
                var near = new List<int>();
                float yMesh = toMesh.MultiplyPoint3x4(c).y;
                for (int i = 0; i < bv.Length; i++) if (Mathf.Abs(bv[i].y - yMesh) < 0.07f) near.Add(i);
                // only the pelvis and the spine move a belt: the thighs' share of the bum's vertices (sitting) would pull a
                // flap out of it. The 6 nearest body vertices' hip / spine weights, renormalised.
                var allowed = new HashSet<int>();
                foreach (var hb in new[] { HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest })
                { int bi = System.Array.IndexOf(body.bones, character.GetBoneTransform(hb)); if (bi >= 0) allowed.Add(bi); }
                int hipsI = System.Array.IndexOf(body.bones, _hips);
                var w = new BoneWeight[v3.Count];
                var bestI = new int[6]; var bestD = new float[6];
                var acc = new Dictionary<int, float>();
                for (int i = 0; i < v3.Count; i++)
                {
                    v3[i] = toMesh.MultiplyPoint3x4(v3[i]); n3[i] = toMesh.MultiplyVector(n3[i]).normalized;
                    for (int q = 0; q < 6; q++) { bestI[q] = -1; bestD[q] = float.MaxValue; }
                    foreach (int j in near)
                    {
                        float d = (bv[j] - v3[i]).sqrMagnitude;
                        if (d >= bestD[5]) continue;
                        int q = 5; while (q > 0 && bestD[q - 1] > d) { bestD[q] = bestD[q - 1]; bestI[q] = bestI[q - 1]; q--; }
                        bestD[q] = d; bestI[q] = j;
                    }
                    acc.Clear();
                    void Add(int b, float x) { if (x > 0f && allowed.Contains(b)) acc[b] = (acc.TryGetValue(b, out float o) ? o : 0f) + x; }
                    foreach (int j in bestI)
                    {
                        if (j < 0) continue;
                        var b = bw[j];
                        Add(b.boneIndex0, b.weight0); Add(b.boneIndex1, b.weight1); Add(b.boneIndex2, b.weight2); Add(b.boneIndex3, b.weight3);
                    }
                    var l = new List<KeyValuePair<int, float>>(acc);
                    l.Sort((x, y) => y.Value.CompareTo(x.Value));
                    float sum = 0f; for (int q = 0; q < l.Count && q < 4; q++) sum += l[q].Value;
                    var r = new BoneWeight { boneIndex0 = hipsI < 0 ? 0 : hipsI, weight0 = 1f };
                    if (sum > 0f)
                    {
                        r = new BoneWeight();
                        if (l.Count > 0) { r.boneIndex0 = l[0].Key; r.weight0 = l[0].Value / sum; }
                        if (l.Count > 1) { r.boneIndex1 = l[1].Key; r.weight1 = l[1].Value / sum; }
                        if (l.Count > 2) { r.boneIndex2 = l[2].Key; r.weight2 = l[2].Value / sum; }
                        if (l.Count > 3) { r.boneIndex3 = l[3].Key; r.weight3 = l[3].Value / sum; }
                    }
                    w[i] = r;
                }
                bm.SetVertices(v3); bm.SetNormals(n3); bm.SetUVs(0, uv); bm.SetTriangles(tr, 0);
                bm.boneWeights = w; bm.bindposes = body.sharedMesh.bindposes;
                bm.RecalculateTangents(); bm.RecalculateBounds();
                go.transform.SetParent(body.transform.parent, false);
                go.transform.localPosition = body.transform.localPosition; go.transform.localRotation = body.transform.localRotation; go.transform.localScale = body.transform.localScale;
                var sk = go.AddComponent<SkinnedMeshRenderer>();
                sk.bones = body.bones; sk.rootBone = body.rootBone; sk.sharedMesh = bm; sk.localBounds = body.localBounds;
                sk.sharedMaterial = Lit("BeltWebbing", webbing, 0.22f, 0f);
            }
            // buckle: a gunmetal plate with a raised frame, at the front
            var buckle = new GameObject("Buckle");
            buckle.transform.SetParent(root, false);
            // the character's front, from its own feet (heel -> toes); the model's +Z isn't always it
            Transform toe = character.GetBoneTransform(HumanBodyBones.RightToes), foot = character.GetBoneTransform(HumanBodyBones.RightFoot);
            Vector3 fwd = toe != null && foot != null ? root.InverseTransformDirection(toe.position - foot.position) : Vector3.forward;
            fwd.y = 0f; fwd = fwd.sqrMagnitude > 1e-8f ? fwd.normalized : Vector3.forward;
            float yaw0 = Mathf.Atan2(fwd.x, fwd.z);
            int Bin(float a) => ((int)Mathf.Round((a / (2f * Mathf.PI) + 2f) * BINS)) % BINS;
            float rf = rBin[Bin(yaw0)] + CLEAR + THICK;
            buckle.transform.localPosition = c + fwd * (rf + 0.003f);
            buckle.transform.localRotation = Quaternion.LookRotation(fwd, Vector3.up);
            buckle.AddComponent<MeshFilter>().sharedMesh = Box(new Vector3(0.052f, 0.044f, 0.006f));
            buckle.AddComponent<MeshRenderer>().sharedMaterial = Lit("BeltBuckle", new Color(0.22f, 0.23f, 0.25f), 0.7f, 1f);
            var bar = new GameObject("BuckleBar");
            bar.transform.SetParent(buckle.transform, false);
            bar.transform.localPosition = new Vector3(0f, 0f, 0.004f);
            bar.AddComponent<MeshFilter>().sharedMesh = Box(new Vector3(0.036f, 0.008f, 0.004f));
            bar.AddComponent<MeshRenderer>().sharedMaterial = Lit("BeltBuckleBar", new Color(0.55f, 0.56f, 0.58f), 0.8f, 1f);
            buckle.transform.SetParent(_hips, true);   // (the buckle is small: rigid on the pelvis is enough)

            // ---- the carabiner's clip point: the belt's bottom edge on the right hip, a little forward
            // (right of a forward-facing character = +yaw: rotations keep handedness, so this holds if the model faces -Z too)
            float aClip = yaw0 + 1.05f;   // rad from the front towards the right hip
            int bc = Bin(aClip);
            var dirC = new Vector3(Mathf.Sin(aClip), 0f, Mathf.Cos(aClip));
            Vector3 clip = c + dirC * (rBin[bc] + CLEAR + THICK + 0.012f) + Vector3.down * (HIGH * 0.3f);
            _anchorLocal = _hips.InverseTransformPoint(root.TransformPoint(clip));
            // the thigh the chain stays out of: the shorts' surface if there are shorts (baggy: ~14 cm off the bone), else the leg's
            _thighR = 0.1f;
            var pants = character.GetComponent<RiderPants>();
            if (pants != null && pants.Shell != null) _thighR = pants.shorts ? 0.15f : 0.12f;

            // ---- the dangling part's points: carabiner (top -> bottom), the ball chain, the card (top -> bottom)
            _len.Clear(); _cd.Clear();
            _len.Add(CARABINER); _cd.Add(0.6f);
            for (int i = 0; i < CHAIN_LINKS; i++) { _len.Add(LINK); _cd.Add(0.35f); }
            _len.Add(CARD_H); _cd.Add(5.5f);   // (a flat plate: far more drag than a chain)
            _have = false;

            _carabiner = new GameObject("Carabiner").transform;
            _carabiner.SetParent(root, false);
            _carabiner.gameObject.AddComponent<MeshFilter>().sharedMesh = CarabinerMesh();
            _carabiner.gameObject.AddComponent<MeshRenderer>().sharedMaterial = Lit("Carabiner", carabinerColour, 0.75f, 0.85f);
            var chainGo = new GameObject("PassChain");
            chainGo.transform.SetParent(root, false);
            _chainGo = chainGo;
            _chainMesh = new Mesh { name = "PassChain" };
            _chainMesh.MarkDynamic();
            chainGo.AddComponent<MeshFilter>().sharedMesh = _chainMesh;
            chainGo.AddComponent<MeshRenderer>().sharedMaterial = Lit("BallChain", new Color(0.72f, 0.73f, 0.75f), 0.85f, 1f);
            _card = new GameObject("BikePass").transform;
            _card.SetParent(root, false);
            _card.gameObject.AddComponent<MeshFilter>().sharedMesh = CardMesh();
            var cm = Lit("BikePass", Color.white, 0.62f, 0f);
            cm.SetTexture("_BaseColorMap", PassTexture(passTitle, passNumber));
            _card.gameObject.AddComponent<MeshRenderer>().sharedMaterial = cm;
            foreach (var t in new[] { _carabiner, chainGo.transform, _card }) t.SetParent(null, true);   // (world space: the sim places them)
            foreach (var r in new Renderer[] { _carabiner.GetComponent<Renderer>(), chainGo.GetComponent<Renderer>(), _card.GetComponent<Renderer>() })
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        }

        void OnDestroy()
        {
            if (_carabiner != null) Destroy(_carabiner.gameObject);
            if (_card != null) Destroy(_card.gameObject);
            if (_chainGo != null) Destroy(_chainGo);
            if (_chainMesh != null) Destroy(_chainMesh);
        }

        void LateUpdate()
        {
            if (_hips == null || _len.Count == 0) return;
            float dt = Time.deltaTime;
            Vector3 anchor = _hips.TransformPoint(_anchorLocal);
            if (!_have || dt > 0.1f || (anchor - _lastAnchor).sqrMagnitude > 0.6f * 0.6f) Reset(anchor);
            if (dt > 0f)
            {
                int sub = Mathf.Clamp(Mathf.CeilToInt(dt / (1f / 240f)), 1, 12);
                float h = dt / sub;
                for (int s = 0; s < sub; s++)
                {
                    _time += h;
                    Step(Vector3.Lerp(_lastAnchor, anchor, (s + 1f) / sub), h);
                }
            }
            _lastAnchor = anchor;
            Draw();
        }

        void Reset(Vector3 anchor)
        {
            _p.Clear(); _pp.Clear();
            Vector3 p = anchor;
            _p.Add(p); _pp.Add(p);
            foreach (float l in _len) { p += Vector3.down * l; _p.Add(p); _pp.Add(p); }
            _lastAnchor = anchor; _have = true; _tw = 0f; _twV = 0f;
        }

        void Step(Vector3 anchor, float h)
        {
            int n = _p.Count;
            _p[0] = anchor; _pp[0] = anchor;
            Vector3 g = Physics.gravity;
            for (int i = 1; i < n; i++)
            {
                Vector3 v = (_p[i] - _pp[i]) / h;
                float sp = v.magnitude;
                float cd = _cd[i - 1] * drag;
                // quadratic drag through still air (capped so a hitch can't flip it), turbulence growing with speed
                Vector3 a = g - v * Mathf.Min(cd * sp, 0.9f / h);
                float t = _time * (6f + i) + i * 1.7f;
                Vector3 turb = new Vector3(Mathf.PerlinNoise(t, 0.3f) - 0.5f, Mathf.PerlinNoise(0.7f, t) - 0.5f, Mathf.PerlinNoise(t, 5.1f) - 0.5f);
                a += turb * (sp * sp * 0.9f * cd / 5.5f * flutter);
                Vector3 nx = _p[i] + (_p[i] - _pp[i]) * 0.998f + a * h * h;
                _pp[i] = _p[i]; _p[i] = nx;
            }
            for (int it = 0; it < 6; it++)
            {
                for (int i = 0; i < n - 1; i++)
                {
                    Vector3 d = _p[i + 1] - _p[i];
                    float l = d.magnitude;
                    if (l < 1e-6f) continue;
                    Vector3 corr = d * ((l - _len[i]) / l);
                    if (i == 0) _p[1] -= corr;
                    else { _p[i] += corr * 0.5f; _p[i + 1] -= corr * 0.5f; }
                }
                // out of the right thigh (a capsule hip -> knee)
                Vector3 A = _thighA.position, B = _thighB.position, AB = B - A;
                for (int i = 1; i < n; i++)
                {
                    float u = Mathf.Clamp01(Vector3.Dot(_p[i] - A, AB) / AB.sqrMagnitude);
                    Vector3 q = A + AB * u, off = _p[i] - q;
                    float dist = off.magnitude;
                    if (dist < _thighR && dist > 1e-5f) _p[i] = q + off * (_thighR / dist);
                }
            }
            // the card's twist about its long axis: a damped spring kicked by the air
            int last = n - 1;
            float spd = ((_p[last] - _pp[last]) / h).magnitude;
            float kick = (Mathf.PerlinNoise(_time * 9f, 2.2f) - 0.5f) * spd * spd * 0.35f * flutter;
            _twV += (-60f * _tw - 2.5f * _twV + kick) * h;
            _tw = Mathf.Clamp(_tw + _twV * h, -1.4f, 1.4f);
        }

        void Draw()
        {
            int n = _p.Count;
            // carabiner: its spine from the clip (top) to where the chain hangs (bottom), gate facing out from the hip
            Vector3 down = (_p[1] - _p[0]).normalized;
            Vector3 outw = Vector3.ProjectOnPlane(_p[0] - _hips.position, down);
            if (outw.sqrMagnitude < 1e-8f) outw = Vector3.forward;
            _carabiner.SetPositionAndRotation(_p[0], Quaternion.LookRotation(outw.normalized, -down));
            // the card: up its long axis, its face out of the thigh, twisted by the air
            Vector3 top = _p[n - 2], bot = _p[n - 1];
            Vector3 up = (top - bot).normalized;
            Vector3 face = Vector3.ProjectOnPlane(bot - _thighA.position, up);
            face = face.sqrMagnitude > 1e-8f ? face.normalized : Vector3.forward;
            face = Quaternion.AngleAxis(_tw * Mathf.Rad2Deg, up) * face;
            _card.SetPositionAndRotation(top, Quaternion.LookRotation(face, up));
            // the ball chain: a beaded tube through the chain points (carabiner bottom .. card top), rebuilt in place
            _cv.Clear(); _cn.Clear(); _ci.Clear();
            var path = new List<Vector3>();
            for (int i = 1; i < n - 2; i++)
            {
                Vector3 p0 = _p[Mathf.Max(i - 1, 1)], p1 = _p[i], p2 = _p[i + 1], p3 = _p[Mathf.Min(i + 2, n - 2)];
                for (int s = 0; s < 4; s++) path.Add(CatmullRom(p0, p1, p2, p3, s / 4f));
            }
            path.Add(_p[n - 2]);
            const int SIDES = 6;
            float along = 0f;
            Vector3 side = Vector3.Cross(path[Mathf.Min(1, path.Count - 1)] - path[0], Vector3.up).normalized;
            if (side.sqrMagnitude < 0.5f) side = Vector3.right;
            int rings = 0;
            for (int i = 0; i < path.Count - 1; i++)
            {
                Vector3 a = path[i], b = path[i + 1], d = b - a;
                float l = d.magnitude;
                if (l < 1e-6f) continue;
                Vector3 t = d / l;
                side = Vector3.Cross(t, Vector3.Cross(side, t)).normalized;   // (carried along: no twist flips)
                Vector3 bin = Vector3.Cross(t, side);
                int steps = Mathf.Max(1, Mathf.CeilToInt(l / (BALL_PITCH * 0.25f)));
                for (int s = 0; s < steps; s++)
                {
                    Vector3 c = a + d * (s / (float)steps);
                    float bead = 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(along / BALL_PITCH * Mathf.PI));   // balls on a thin wire
                    float r = BALL_R * bead;
                    for (int k = 0; k < SIDES; k++)
                    {
                        float an = k * 2f * Mathf.PI / SIDES;
                        Vector3 nn = side * Mathf.Cos(an) + bin * Mathf.Sin(an);
                        _cv.Add(c + nn * r); _cn.Add(nn);
                    }
                    if (rings > 0)
                    {
                        int r0 = (rings - 1) * SIDES, r1 = rings * SIDES;
                        for (int k = 0; k < SIDES; k++)
                        {
                            int k1 = (k + 1) % SIDES;
                            _ci.Add(r0 + k); _ci.Add(r1 + k); _ci.Add(r0 + k1);
                            _ci.Add(r0 + k1); _ci.Add(r1 + k); _ci.Add(r1 + k1);
                        }
                    }
                    rings++;
                    along += l / steps;
                }
            }
            _chainMesh.Clear();
            _chainMesh.SetVertices(_cv); _chainMesh.SetNormals(_cn); _chainMesh.SetTriangles(_ci, 0);
            _chainMesh.RecalculateBounds();
        }

        static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * (2f * p1 + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        // ---- meshes + materials
        static Material Lit(string name, Color c, float smooth, float metal)
        {
            var m = new Material(Shader.Find("HDRP/Lit")) { name = name, hideFlags = HideFlags.DontSave };
            m.SetColor("_BaseColor", c); m.SetFloat("_Smoothness", smooth); m.SetFloat("_Metallic", metal);
            // (double sided: these little procedural pieces don't care about winding, and the card / band are thin)
            m.SetFloat("_DoubleSidedEnable", 1f); m.SetFloat("_CullMode", 0f); m.SetFloat("_CullModeForward", 0f); m.EnableKeyword("_DOUBLESIDED_ON");
            HDMaterial.ValidateMaterial(m);
            return m;
        }

        static Mesh Box(Vector3 s)
        {
            var m = new Mesh { name = "Box" };
            var v = new List<Vector3>(); var nn = new List<Vector3>(); var t = new List<int>();
            Vector3[] ax = { Vector3.right, Vector3.up, Vector3.forward };
            for (int a = 0; a < 3; a++)
                for (int sg = -1; sg <= 1; sg += 2)
                {
                    Vector3 n = ax[a] * sg, u = ax[(a + 1) % 3], w = ax[(a + 2) % 3];
                    int b = v.Count;
                    for (int k = 0; k < 4; k++)
                    {
                        float x = (k == 1 || k == 2) ? 0.5f : -0.5f, y = k >= 2 ? 0.5f : -0.5f;
                        v.Add(Vector3.Scale(n * 0.5f + u * x + w * y, s)); nn.Add(n);
                    }
                    if (sg > 0) t.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 }); else t.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                }
            m.SetVertices(v); m.SetNormals(nn); m.SetTriangles(t, 0); m.RecalculateBounds();
            return m;
        }

        /// a D-shaped climbing carabiner hanging down local -Y from its top (origin) to the chain's eye (y = -CARABINER)
        static Mesh CarabinerMesh()
        {
            var path = new List<Vector3>();
            const float H = CARABINER, W = 0.03f;
            // the D: the spine down the back (z 0), round the bottom, up the gate, round the top
            int seg = 40;
            for (int i = 0; i < seg; i++)   // in the local XY plane: top at the origin, bottom at y = -H, wider at the top (a D)
            {
                float t = i / (float)seg * 2f * Mathf.PI;
                path.Add(new Vector3(W * 0.5f * Mathf.Sin(t) * (1f - 0.25f * Mathf.Cos(t)), -H * 0.5f * (1f + Mathf.Cos(t)), 0f));
            }
            const float R = 0.0042f; const int SIDES = 8;
            var v = new List<Vector3>(); var nn = new List<Vector3>(); var tr = new List<int>();
            for (int i = 0; i < seg; i++)
            {
                Vector3 a = path[(i + seg - 1) % seg], b = path[(i + 1) % seg], c = path[i];
                Vector3 tg = (b - a).normalized, s1 = Vector3.forward, s2 = Vector3.Cross(tg, s1).normalized;
                for (int k = 0; k < SIDES; k++)
                {
                    float an = k * 2f * Mathf.PI / SIDES;
                    Vector3 d = s1 * Mathf.Cos(an) + s2 * Mathf.Sin(an);
                    v.Add(c + d * R); nn.Add(d);
                }
            }
            for (int i = 0; i < seg; i++)
                for (int k = 0; k < SIDES; k++)
                {
                    int a = i * SIDES + k, b = i * SIDES + (k + 1) % SIDES, c = ((i + 1) % seg) * SIDES + k, d = ((i + 1) % seg) * SIDES + (k + 1) % SIDES;
                    tr.AddRange(new[] { a, c, b, b, c, d });
                }
            var m = new Mesh { name = "Carabiner" };
            m.SetVertices(v); m.SetNormals(nn); m.SetTriangles(tr, 0); m.RecalculateBounds();
            return m;
        }

        /// the card: hangs from its top middle (origin) down -Y, front face +Z (left half of the texture), back -Z (right half)
        static Mesh CardMesh()
        {
            const float T = 0.0004f;
            var v = new List<Vector3>(); var nn = new List<Vector3>(); var uv = new List<Vector2>(); var tr = new List<int>();
            void Face(float z, Vector3 n, float u0, float u1, bool flip)
            {
                int b = v.Count;
                float hw = CARD_W * 0.5f;
                v.Add(new Vector3(-hw, -CARD_H, z)); v.Add(new Vector3(hw, -CARD_H, z)); v.Add(new Vector3(hw, 0f, z)); v.Add(new Vector3(-hw, 0f, z));
                for (int i = 0; i < 4; i++) nn.Add(n);
                uv.Add(new Vector2(u0, 0f)); uv.Add(new Vector2(u1, 0f)); uv.Add(new Vector2(u1, 1f)); uv.Add(new Vector2(u0, 1f));
                if (!flip) tr.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 }); else tr.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
            }
            Face(T, Vector3.forward, 0f, 0.5f, true);
            Face(-T, Vector3.back, 1f, 0.5f, false);
            var m = new Mesh { name = "BikePass" };
            m.SetVertices(v); m.SetNormals(nn); m.SetUVs(0, uv); m.SetTriangles(tr, 0);
            m.RecalculateTangents(); m.RecalculateBounds();
            return m;
        }

        /// the pass's print: front (left half) = header band, photo, rider number, barcode; back (right half) = rules text
        static Texture PassTexture(string title, string number)
        {
            const int W = 512, H = 816;
            var tex = new Texture2D(W * 2, H, TextureFormat.RGBA32, false);
            var px = new Color32[W * 2 * H];
            void Rect(int x0, int y0, int x1, int y1, Color32 c)   // (y from the TOP)
            {
                for (int y = Mathf.Max(0, y0); y < Mathf.Min(H, y1); y++)
                    for (int x = Mathf.Max(0, x0); x < Mathf.Min(W * 2, x1); x++) px[(H - 1 - y) * W * 2 + x] = c;
            }
            void Disc(int cx, int cy, int r, Color32 c)
            {
                for (int y = cy - r; y <= cy + r; y++) for (int x = cx - r; x <= cx + r; x++)
                        if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r && x >= 0 && x < W * 2 && y >= 0 && y < H) px[(H - 1 - y) * W * 2 + x] = c;
            }
            Rect(0, 0, W * 2, H, new Color32(246, 244, 238, 255));
            var orange = new Color32(255, 107, 20, 255); var ink = new Color32(24, 26, 30, 255); var grey = new Color32(150, 152, 156, 255);
            // front
            Rect(0, 70, W, 250, orange);
            Rect(40, 330, 230, 560, new Color32(190, 196, 204, 255));      // photo
            Disc(135, 410, 45, grey); Rect(65, 470, 205, 560, grey); Disc(135, 520, 70, grey);   // (a head and shoulders)
            Rect(40, 330, 230, 334, ink); Rect(40, 556, 230, 560, ink); Rect(40, 330, 44, 560, ink); Rect(226, 330, 230, 560, ink);
            var rng = new System.Random(42);
            for (int x = 60; x < W - 60;) { int w = rng.Next(2, 9); if (rng.Next(3) > 0) Rect(x, 640, x + w, 760, ink); x += w + rng.Next(2, 6); }
            Rect(260, 380, 470, 392, grey); Rect(260, 410, 430, 422, grey); Rect(260, 500, 470, 512, grey);
            // back
            Rect(W, 0, W * 2, 60, orange);
            for (int i = 0; i < 12; i++) Rect(W + 50, 130 + i * 38, W * 2 - 50 - (i * 37 % 120), 142 + i * 38, grey);
            Rect(W + 170, 620, W + 340, 790, ink); Rect(W + 190, 640, W + 320, 770, new Color32(246, 244, 238, 255)); Rect(W + 215, 665, W + 295, 745, ink);
            // the hole the chain goes through (both sides)
            Disc(W / 2, 36, 14, new Color32(70, 70, 74, 255)); Disc(W + W / 2, 36, 14, new Color32(70, 70, 74, 255));
            tex.SetPixels32(px); tex.Apply();
            // lettering over it (Barlow Condensed, GL into a render texture like BikeLogos)
            var font = Resources.Load<Font>("UI/Fonts/BarlowCondensed-Black");
            var rt = new RenderTexture(W * 2, H, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "BikePass", useMipMap = true, autoGenerateMips = false, anisoLevel = 8 };
            rt.Create();
            Graphics.Blit(tex, rt);
            Object.Destroy(tex);
            if (font != null)
            {
                string all = title + number + "BIKE PARK SEASON PASS 2026 RIDER VALID ALL LIFTS KEEP VISIBLE AT LIFT GATES NOT TRANSFERABLE";
                font.RequestCharactersInTexture(all, 128);
                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                GL.PushMatrix(); GL.LoadPixelMatrix(0, W * 2, 0, H);
                font.material.SetPass(0);
                void Text(string s, float cx, float cyTop, float capPx, Color c, float maxW)
                {
                    font.GetCharacterInfo('H', out var hci, 128);
                    float k = capPx / Mathf.Max(1, hci.maxY), w = 0f;
                    foreach (char ch in s) if (font.GetCharacterInfo(ch, out var ci, 128)) w += ci.advance * k + capPx * 0.06f;
                    if (w > maxW) { k *= maxW / w; w = maxW; }
                    float x = cx - w * 0.5f, y = H - cyTop - capPx;
                    GL.Begin(GL.QUADS); GL.Color(c);
                    foreach (char ch in s)
                    {
                        if (!font.GetCharacterInfo(ch, out var ci, 128)) continue;
                        GL.TexCoord(ci.uvBottomLeft); GL.Vertex3(x + ci.minX * k, y + ci.minY * k, 0f);
                        GL.TexCoord(ci.uvBottomRight); GL.Vertex3(x + ci.maxX * k, y + ci.minY * k, 0f);
                        GL.TexCoord(ci.uvTopRight); GL.Vertex3(x + ci.maxX * k, y + ci.maxY * k, 0f);
                        GL.TexCoord(ci.uvTopLeft); GL.Vertex3(x + ci.minX * k, y + ci.maxY * k, 0f);
                        x += ci.advance * k + capPx * 0.06f;
                    }
                    GL.End();
                }
                Color white = Color.white, inkC = new Color(0.09f, 0.1f, 0.12f);
                Text(title, W / 2, 92, 92, white, W - 60);
                Text("BIKE PARK", W / 2, 200, 34, white, W - 60);
                Text("SEASON PASS 2026", W / 2, 272, 40, inkC, W - 60);
                Text("RIDER", 365, 345, 22, new Color(0.45f, 0.46f, 0.48f), 200);
                Text(number, 365, 440, 44, inkC, 200);
                Text("ALL LIFTS", 365, 530, 22, new Color(0.45f, 0.46f, 0.48f), 200);
                Text("KEEP VISIBLE AT LIFT GATES", W + W / 2, 84, 26, inkC, W - 60);
                Text("NOT TRANSFERABLE", W + W / 2, 580, 22, new Color(0.45f, 0.46f, 0.48f), W - 60);
                GL.PopMatrix();
                RenderTexture.active = prev;
            }
            rt.GenerateMips();
            return rt;
        }
    }
}
