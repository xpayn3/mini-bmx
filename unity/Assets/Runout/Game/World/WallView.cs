using System.Collections.Generic;
using Runout.World;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// The plank wall berms on the world trail (FieldTables.walls, placed by WorldSetup.BuildWalls). The ride sees one
    /// smooth berm: the trail's own berm grown taller and steeper there (TerrainField.berm_shape2, bs_wall), part of the
    /// ground like any other (user, 2026-11-30: "the bike sees it as one smooth berm, only visually wooden planks"; the
    /// tilted-frame wallride threw riders off). This only DRAWS it: planks laid on that surface (sampled from the field,
    /// so they sit exactly on what the tyres ride) from partway up to past its top edge, each its own length (ragged
    /// tops), and posts behind. Built once (a few walls a world), children of the streamer so the floating origin carries them.
    public sealed class WallView : MonoBehaviour
    {
        Material _plank, _post;
        public int Walls { get; private set; }
        public int Planks { get; private set; }

        const double PLANK = 0.14, GAP = 0.025, DEPTH = 0.035, LIFT = 0.06;   // (planks 6 cm proud of the ridden surface: the drawn
        // ground is a 0.25 m heightmap of it + its detail, the planks must stay in front of that)
        const double FROM = 0.45;        // m above the trail's edge the planks start (the dirt transition below them)
        const double OVER = 0.35;        // how far the planks run past the top edge (each +-1 cm)
        const int ROWS = 10;             // points up each plank

        public void Build(FieldTables t, TerrainField f)
        {
            for (int i = transform.childCount - 1; i >= 0; i--) { var c = transform.GetChild(i); if (!c.name.StartsWith("Wallride")) continue; if (Application.isPlaying) Destroy(c.gameObject); else DestroyImmediate(c.gameObject); }
            Walls = Planks = 0;
            if (t.walls == null || t.walls.Count == 0) return;
            Materials();
            foreach (var d in t.walls) Draw(t, f, d);
            Debug.Log($"WallView: {Walls} plank wall berms on the trail, {Planks} planks");
        }

        void Materials()
        {
            if (_plank != null) return;
            _plank = new Material(Shader.Find("HDRP/Lit")) { hideFlags = HideFlags.DontSave };
            var wood = Resources.Load<Texture2D>("Wood/wood_col");
            if (wood != null) { _plank.SetTexture("_BaseColorMap", wood); _plank.SetColor("_BaseColor", new Color(1.0f, 0.95f, 0.88f)); }
            else _plank.SetColor("_BaseColor", new Color(0.72f, 0.58f, 0.40f));
            var nrm = Resources.Load<Texture2D>("Wood/wood_nrm");
            if (nrm != null) { _plank.SetTexture("_NormalMap", nrm); _plank.EnableKeyword("_NORMALMAP"); }
            _plank.SetFloat("_Smoothness", 0.25f);
            _plank.SetFloat("_DoubleSidedEnable", 1f);
            _plank.SetFloat("_CullMode", 0f);
            HDMaterial.ValidateMaterial(_plank);
            _post = new Material(_plank) { hideFlags = HideFlags.DontSave };
            _post.SetColor("_BaseColor", new Color(0.75f, 0.68f, 0.6f));
        }

        // the course at arc s: point + tangent (sim)
        static void Course(FieldTables t, double s, out double x, out double z, out double tx, out double tz)
        {
            int n = t.cX.Length;
            double q = System.Math.Max(0.0, System.Math.Min(n - 1.001, s / TerrainField.CSTEP));
            int k = (int)q; double u = q - k;
            x = t.cX[k] + (t.cX[k + 1] - t.cX[k]) * u; z = t.cZ[k] + (t.cZ[k + 1] - t.cZ[k]) * u;
            tx = t.cTX[k] + (t.cTX[k + 1] - t.cTX[k]) * u; tz = t.cTZ[k] + (t.cTZ[k + 1] - t.cTZ[k]) * u;
            double l = System.Math.Sqrt(tx * tx + tz * tz); tx /= l; tz /= l;
        }

        /// one plank edge at course arc s: the berm's surface across, from FROM above the trail's edge to its top edge
        /// (where it stops rising), ROWS points (sim x, y, z); false = no wall there
        static bool Edge(FieldTables t, TerrainField f, WallDesc d, double s, double over, List<Vector3d> pts, double from = FROM)
        {
            pts.Clear();
            Course(t, s, out double cx, out double cz, out double tx, out double tz);
            double nx = d.side * -tz, nz = d.side * tx;          // out across the trail, towards the wall (q_a's side)
            int ci = System.Math.Max(0, System.Math.Min(t.cX.Length - 1, (int)(s / TerrainField.CSTEP)));
            double W = t.cW[ci];
            // the DRAWN ground (what the terrain shows: the field + its drawn detail, as WorldStreamer builds the tiles)
            double H(double o) { double qx = cx + nx * o, qz = cz + nz * o; return f.height(qx, qz) + f.drawn_detail(qx, qz, noFineGrain: true, gridBank: WorldStreamer.GRID_BANK); }
            double h0 = H(W);
            // up the berm in 5 cm steps: where it passes FROM, and where it rounds over into the crest (slope under ~40 deg
            // again past the steep face): the planks end there and run on past it straight up the face's line
            double oFrom = double.NaN, oTop = double.NaN, prev = h0, steep = 0.0;
            for (double o = W; o < W + 6.0; o += 0.05)
            {
                double h = H(o), sl = (h - prev) / 0.05;
                if (double.IsNaN(oFrom) && h - h0 >= from) oFrom = o;
                if (!double.IsNaN(oFrom)) { steep = System.Math.Max(steep, sl); if (steep > 0.9 && sl < 0.85) { oTop = o - 0.05; break; } }
                prev = h;
            }
            if (double.IsNaN(oFrom) || double.IsNaN(oTop) || oTop - oFrom < 0.15) return false;
            for (int r = 0; r < ROWS; r++)
            {
                double o = oFrom + (oTop - oFrom) * r / (ROWS - 1);
                pts.Add(new Vector3d(cx + nx * o, H(o) + LIFT, cz + nz * o));
            }
            // past the top edge: on along the face's steepest line (the planks stick up out of the berm, not out over it)
            int si = 0; double best = -1;
            for (int r = 0; r + 1 < pts.Count; r++) { var p0 = pts[r]; var p1 = pts[r + 1]; double hz = System.Math.Sqrt((p1.x - p0.x) * (p1.x - p0.x) + (p1.z - p0.z) * (p1.z - p0.z)); double sl = (p1.y - p0.y) / System.Math.Max(1e-6, hz); if (sl > best) { best = sl; si = r; } }
            var a = pts[si]; var b0 = pts[si + 1];
            var b = pts[ROWS - 1];
            double dx = b0.x - a.x, dy = b0.y - a.y, dz = b0.z - a.z, dl = System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dl > 1e-6) pts.Add(new Vector3d(b.x + dx / dl * over, b.y + dy / dl * over, b.z + dz / dl * over));
            return true;
        }

        struct Vector3d { public double x, y, z; public Vector3d(double x, double y, double z) { this.x = x; this.y = y; this.z = z; } }

        static double Hash01(int i)
        {
            uint h = (uint)i * 2654435761u; h ^= h >> 15; h *= 2246822519u; h ^= h >> 13;
            return (h & 0xffffff) / 16777216.0;
        }

        // the wood: a few tones of the same scan (fresh pine .. weathered grey), and now and then an odd one out
        static readonly Color[] TONES =
        {
            new Color(1.00f, 0.93f, 0.82f), new Color(0.96f, 0.82f, 0.64f), new Color(0.86f, 0.76f, 0.62f),
            new Color(0.74f, 0.72f, 0.68f), new Color(0.66f, 0.56f, 0.45f),
        };
        static readonly Color[] ODD = { new Color(1.0f, 0.98f, 0.86f), new Color(0.82f, 0.50f, 0.36f), new Color(0.45f, 0.40f, 0.36f) };
        const double ODD_CHANCE = 0.05;
        Material[] _tones;
        Material[] _wear;   // the tyre rub at three strengths

        void Tones()
        {
            if (_tones != null) return;
            _tones = new Material[TONES.Length + ODD.Length];
            for (int i = 0; i < _tones.Length; i++)
            {
                var m = new Material(_plank) { hideFlags = HideFlags.DontSave };
                m.SetColor("_BaseColor", i < TONES.Length ? TONES[i] : ODD[i - TONES.Length]);
                m.SetFloat("_Smoothness", i == TONES.Length ? 0.35f : 0.22f);   // (the fresh replacement: a little shinier)
                HDMaterial.ValidateMaterial(m);
                _tones[i] = m;
            }
            // tyre rub: dark rubber + dirt streaks where the wheels run, see-through, soft edged (drawn in code)
            var tex = new Texture2D(512, 64, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.DontSave };
            var px = new Color32[512 * 64];
            var rng = new System.Random(7);
            var streak = new float[64];
            for (int y = 0; y < 64; y++) streak[y] = (float)rng.NextDouble();
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 512; x++)
                {
                    float across = Mathf.Abs(y - 31.5f) / 32f;
                    float edge = Mathf.SmoothStep(1f, 0f, across);
                    // thin lines along the rub (tread lines) and a slow fade along it
                    float lines = 0.55f + 0.45f * streak[y];
                    float along = 0.6f + 0.4f * Mathf.PerlinNoise(x / 37f, y / 9f);
                    float a = edge * lines * along;
                    px[y * 512 + x] = new Color32(38, 30, 24, (byte)(Mathf.Clamp01(a) * 200));
                }
            tex.SetPixels32(px); tex.Apply(true);
            _wear = new Material[3];
            for (int i = 0; i < 3; i++)
            {
                var w = new Material(Shader.Find("HDRP/Lit")) { hideFlags = HideFlags.DontSave };
                w.SetTexture("_BaseColorMap", tex);
                w.SetColor("_BaseColor", new Color(1f, 1f, 1f, 0.35f + 0.3f * i));
                w.SetFloat("_SurfaceType", 1f);            // transparent
                w.SetFloat("_BlendMode", 0f);              // alpha
                w.SetFloat("_Smoothness", 0.15f);
                w.SetFloat("_DoubleSidedEnable", 1f);
                w.SetFloat("_CullMode", 0f);
                HDMaterial.ValidateMaterial(w);
                _wear[i] = w;
            }
        }

        // a plank's random numbers: the same every time this wall is built (hash of the wall + the plank + what)
        static double R(WallDesc d, int plank, int what) => Hash01(plank * 31 + what * 7919 + (int)(d.s0 * 13.0) + (int)(d.x0 * 3.0));

        void Draw(FieldTables t, TerrainField f, WallDesc d)
        {
            Tones();
            Course(t, d.s0, out double ox, out double oz, out _, out _);
            double oy = f.height(ox, oz);
            var V = new List<Vector3>(); var N = new List<Vector3>(); var UV = new List<Vector2>();
            var T = new List<int>[_tones.Length + 1];   // (one per tone, the posts last)
            for (int i = 0; i < T.Length; i++) T[i] = new List<int>();
            Vector3 U(Vector3d p) => new Vector3((float)(p.x - ox), (float)(p.y - oy), (float)-(p.z - oz));
            // along the course: the top line runs a little longer than the course (the outside of the bend)
            double ratio = (d.s1 - d.s0) / System.Math.Max(1.0, d.length);
            var ea = new List<Vector3d>(); var eb = new List<Vector3d>();
            var rows = new List<(double s, Vector3d p, Vector3d n)>();   // (the planks' middle line, for the tyre rub)
            int planks = 0;
            double s = d.s0 + 0.05;
            while (s < d.s1)
            {
                // this plank: its width, the gap after it, how far it leans, its tone, where its grain comes from
                double width = 0.11 + 0.06 * R(d, planks, 1), gap = 0.012 + 0.03 * R(d, planks, 2);
                double half = width * 0.5 * ratio, sc = s + half;
                double over = OVER + (R(d, planks, 3) - 0.5) * 0.02;         // (user: about the same length, a cm apart)
                double lean = (R(d, planks, 4) - 0.5) * 0.08;               // m its top end sits off square along the wall
                double from = FROM + (R(d, planks, 5) - 0.5) * 0.02;        // where it comes out of the dirt (+-1 cm)
                double lift = 0.05 + 0.03 * R(d, planks, 6);                // how proud of the ridden surface
                int tone = R(d, planks, 7) < ODD_CHANCE ? TONES.Length + (int)(R(d, planks, 8) * ODD.Length) % ODD.Length
                                                        : (int)(R(d, planks, 9) * TONES.Length) % TONES.Length;
                double gu = R(d, planks, 10) * 3.0, gv = R(d, planks, 11) * 5.0;   // its own piece of the scan (no repeats)
                bool flip = R(d, planks, 12) < 0.5;
                s += (width + gap) * ratio;
                if (!Edge(t, f, d, sc - half, over, ea, from) || !Edge(t, f, d, sc + half, over, eb, from) || ea.Count != eb.Count) { planks++; continue; }
                int m = ea.Count, c = V.Count;
                Course(t, sc, out _, out _, out double ctx, out double ctz);
                // the lean: the top end slid along the wall (the course's direction there), growing up the plank
                for (int r = 0; r < m; r++)
                {
                    double k = lean * r / (m - 1.0) + (lift - LIFT) * 0.0;
                    ea[r] = new Vector3d(ea[r].x + ctx * k, ea[r].y + (lift - LIFT), ea[r].z + ctz * k);
                    eb[r] = new Vector3d(eb[r].x + ctx * k, eb[r].y + (lift - LIFT), eb[r].z + ctz * k);
                }
                double len = 0.0;
                for (int r = 0; r < m; r++)
                {
                    if (r > 0) { var dd = Sub(ea[r], ea[r - 1]); len += System.Math.Sqrt(dd.x * dd.x + dd.y * dd.y + dd.z * dd.z); }
                    // the plank's face normal: across the plank (a -> b) x up it
                    var up = r + 1 < m ? Sub(ea[r + 1], ea[r]) : Sub(ea[r], ea[r - 1]);
                    var ac = Sub(eb[r], ea[r]);
                    var nn = Cross(ac, up);
                    double nl = System.Math.Sqrt(nn.x * nn.x + nn.y * nn.y + nn.z * nn.z);
                    if (nl > 1e-9) { nn.x /= nl; nn.y /= nl; nn.z /= nl; }
                    if (nn.y < 0) { nn.x = -nn.x; nn.y = -nn.y; nn.z = -nn.z; }
                    var na = new Vector3((float)nn.x, (float)nn.y, (float)-nn.z);
                    // UV in metres: across the plank, along its length (the grain runs along it), from its own spot in the scan
                    float va = (float)(gv + (flip ? -len : len));
                    for (int e = 0; e < 2; e++)
                    {
                        var p = e == 0 ? ea[r] : eb[r];
                        float ua = (float)(gu + e * width);
                        V.Add(U(p)); N.Add(na); UV.Add(new Vector2(ua, va));
                        var back = new Vector3d(p.x - nn.x * DEPTH, p.y - nn.y * DEPTH, p.z - nn.z * DEPTH);
                        V.Add(U(back)); N.Add(-na); UV.Add(new Vector2(ua + 0.5f, va));
                    }
                    if (r == 3) rows.Add((sc, new Vector3d((ea[r].x + eb[r].x) * 0.5, (ea[r].y + eb[r].y) * 0.5, (ea[r].z + eb[r].z) * 0.5), nn));
                }
                var TT = T[tone];
                for (int r = 0; r + 1 < m; r++)
                {
                    int f0 = c + r * 4, f1 = c + (r + 1) * 4;
                    TT.Add(f0); TT.Add(f0 + 2); TT.Add(f1); TT.Add(f0 + 2); TT.Add(f1 + 2); TT.Add(f1);             // front
                    TT.Add(f0 + 1); TT.Add(f1 + 1); TT.Add(f0 + 3); TT.Add(f0 + 3); TT.Add(f1 + 1); TT.Add(f1 + 3);   // back
                    TT.Add(f0); TT.Add(f1); TT.Add(f0 + 1); TT.Add(f0 + 1); TT.Add(f1); TT.Add(f1 + 1);             // side a
                    TT.Add(f0 + 2); TT.Add(f0 + 3); TT.Add(f1 + 2); TT.Add(f0 + 3); TT.Add(f1 + 3); TT.Add(f1 + 2); // side b
                }
                int tp = c + (m - 1) * 4;   // the end grain
                TT.Add(tp); TT.Add(tp + 1); TT.Add(tp + 2); TT.Add(tp + 1); TT.Add(tp + 3); TT.Add(tp + 2);
                planks++;
                Planks++;
                // a post behind every 7-9 planks: from just behind the top edge down to the ground behind
                if (planks % 8 == 4)
                {
                    var top = ea[m - 2];
                    var face = Sub(ea[m - 1], ea[m - 3]);
                    double hl = System.Math.Sqrt(face.x * face.x + face.z * face.z);
                    double bx = face.x / System.Math.Max(1e-6, hl), bz = face.z / System.Math.Max(1e-6, hl);   // (behind: the face rises away from the trail, so on along it level)
                    double px = top.x + bx * 0.16, pz = top.z + bz * 0.16;   // (16 cm behind the top edge: clear of the planks below it)
                    double gy = f.height(px + bx * 0.3, pz + bz * 0.3);
                    Box(V, N, UV, T[T.Length - 1], U, new Vector3d(px, System.Math.Min(gy, top.y - 0.3) - 0.2, pz), new Vector3d(px, top.y + 0.1, pz), 0.09);
                }
            }
            int tris = 0; foreach (var l in T) tris += l.Count;
            if (tris == 0) return;
            var root = new GameObject("Wallride " + d.kind) { hideFlags = HideFlags.DontSave | HideFlags.NotEditable };
            root.transform.SetParent(transform, true);
            root.transform.position = GodotSpace.P(new Vector3((float)ox, (float)oy, (float)oz));
            var mesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, hideFlags = HideFlags.DontSave };
            mesh.SetVertices(V); mesh.SetNormals(N); mesh.SetUVs(0, UV);
            mesh.subMeshCount = T.Length;
            for (int i = 0; i < T.Length; i++)
            {
                var l = T[i];
                for (int q = 0; q + 2 < l.Count; q += 3) { int w = l[q + 1]; l[q + 1] = l[q + 2]; l[q + 2] = w; }   // (z mirrored: flip the winding)
                mesh.SetTriangles(l, i);
            }
            mesh.RecalculateBounds();
            var mats = new Material[T.Length];
            for (int i = 0; i < _tones.Length; i++) mats[i] = _tones[i];
            mats[T.Length - 1] = _post;
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            root.AddComponent<MeshRenderer>().sharedMaterials = mats;
            Wear(root.transform, f, t, d, ox, oy, oz);
            Walls++;
        }

        /// the riders' tyre rub: a few dark streaks along the face where the wheels run (each its own height, length and
        /// strength), laid 1 cm in front of the planks
        void Wear(Transform root, TerrainField f, FieldTables t, WallDesc d, double ox, double oy, double oz)
        {
            var V = new List<Vector3>(); var UV = new List<Vector2>();
            var TB = new[] { new List<int>(), new List<int>(), new List<int>() };
            Vector3 U(Vector3d p) => new Vector3((float)(p.x - ox), (float)(p.y - oy), (float)-(p.z - oz));
            int lines = 3 + (int)(R(d, 900, 1) * 4);
            var pts = new List<Vector3d>();
            for (int li = 0; li < lines; li++)
            {
                double up = 0.15 + 0.55 * R(d, 901 + li, 2);           // how far up the planks (0 bottom .. 1 top edge)
                double w = 0.06 + 0.12 * R(d, 901 + li, 3);            // its width up the face (m)
                double a0 = d.s0 + (d.s1 - d.s0) * (0.05 + 0.3 * R(d, 901 + li, 4));
                double a1 = d.s1 - (d.s1 - d.s0) * (0.05 + 0.3 * R(d, 901 + li, 5));
                var T = TB[(int)(R(d, 901 + li, 6) * 3) % 3];   // (how worn: one of three strengths)
                int c0 = V.Count;
                double run = 0.0; Vector3d prevP = default; bool any = false;
                for (double s = a0; s <= a1; s += 0.25)
                {
                    if (!Edge(t, f, d, s, 0.0, pts)) continue;
                    int m = pts.Count - 1;                               // (the last point is past the top edge)
                    double fr = up * (m - 1);
                    int k = System.Math.Min(m - 2, (int)fr); double tt = fr - k;
                    var p = new Vector3d(pts[k].x + (pts[k + 1].x - pts[k].x) * tt, pts[k].y + (pts[k + 1].y - pts[k].y) * tt, pts[k].z + (pts[k + 1].z - pts[k].z) * tt);
                    var dir = Sub(pts[k + 1], pts[k]);
                    double dl = System.Math.Sqrt(dir.x * dir.x + dir.y * dir.y + dir.z * dir.z); if (dl < 1e-6) continue;
                    dir = new Vector3d(dir.x / dl, dir.y / dl, dir.z / dl);
                    if (any) { var dd = Sub(p, prevP); run += System.Math.Sqrt(dd.x * dd.x + dd.y * dd.y + dd.z * dd.z); }
                    prevP = p; any = true;
                    // 1 cm in front of the planks (they stand LIFT + lift proud of the surface the points lie on)
                    double out0 = 0.09;
                    Course(t, s, out _, out _, out double tx, out double tz);
                    double nx = d.side * -tz, nz = d.side * tx;           // (towards the wall, level)
                    var nrm = Cross(new Vector3d(tx, 0, tz), dir);
                    if (nrm.y < 0) { nrm.x = -nrm.x; nrm.y = -nrm.y; nrm.z = -nrm.z; }
                    double nl = System.Math.Sqrt(nrm.x * nrm.x + nrm.y * nrm.y + nrm.z * nrm.z); nrm = new Vector3d(nrm.x / nl, nrm.y / nl, nrm.z / nl);
                    var lo = new Vector3d(p.x - dir.x * w * 0.5 + nrm.x * (out0 - 0.06), p.y - dir.y * w * 0.5 + nrm.y * (out0 - 0.06), p.z - dir.z * w * 0.5 + nrm.z * (out0 - 0.06));
                    var hi = new Vector3d(p.x + dir.x * w * 0.5 + nrm.x * (out0 - 0.06), p.y + dir.y * w * 0.5 + nrm.y * (out0 - 0.06), p.z + dir.z * w * 0.5 + nrm.z * (out0 - 0.06));
                    V.Add(U(lo)); UV.Add(new Vector2((float)(run * 0.6 + li * 0.31), 0f));
                    V.Add(U(hi)); UV.Add(new Vector2((float)(run * 0.6 + li * 0.31), 1f));
                }
                for (int q = c0; q + 3 < V.Count; q += 2) { T.Add(q); T.Add(q + 2); T.Add(q + 1); T.Add(q + 1); T.Add(q + 2); T.Add(q + 3); }
            }
            if (TB[0].Count + TB[1].Count + TB[2].Count == 0) return;
            var mesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, hideFlags = HideFlags.DontSave };
            mesh.SetVertices(V); mesh.SetUVs(0, UV);
            mesh.subMeshCount = 3;
            for (int i = 0; i < 3; i++) { var l = TB[i]; for (int q = 0; q + 2 < l.Count; q += 3) { int w2 = l[q + 1]; l[q + 1] = l[q + 2]; l[q + 2] = w2; } mesh.SetTriangles(l, i); }
            mesh.RecalculateNormals(); mesh.RecalculateBounds();
            var go = new GameObject("tyre rub") { hideFlags = HideFlags.DontSave | HideFlags.NotEditable };
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterials = _wear;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        static Vector3d Sub(Vector3d a, Vector3d b) => new Vector3d(a.x - b.x, a.y - b.y, a.z - b.z);
        static Vector3d Cross(Vector3d a, Vector3d b) => new Vector3d(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);

        /// an upright square post from a to b (sim), w wide
        static void Box(List<Vector3> V, List<Vector3> N, List<Vector2> UV, List<int> T, System.Func<Vector3d, Vector3> U, Vector3d a, Vector3d b, double w)
        {
            float h = (float)(w * 0.5);
            Vector3 lo = U(a), hi = U(b);
            var c = new[] { new Vector3(-h, 0, -h), new Vector3(h, 0, -h), new Vector3(h, 0, h), new Vector3(-h, 0, h) };
            for (int side = 0; side < 4; side++)
            {
                Vector3 p0 = lo + c[side], p1 = lo + c[(side + 1) % 4], p2 = hi + c[(side + 1) % 4], p3 = hi + c[side];
                Vector3 n = Vector3.Cross(p1 - p0, p3 - p0).normalized;
                int k = V.Count;
                V.Add(p0); V.Add(p1); V.Add(p2); V.Add(p3);
                for (int i = 0; i < 4; i++) N.Add(n);
                UV.Add(new Vector2(0, 0)); UV.Add(new Vector2(0.2f, 0)); UV.Add(new Vector2(0.2f, 1)); UV.Add(new Vector2(0, 1));
                T.Add(k); T.Add(k + 2); T.Add(k + 1); T.Add(k); T.Add(k + 3); T.Add(k + 2);
            }
        }
    }
}
