using System;
using System.Collections.Generic;
using Runout.Sim;

namespace Runout.World
{
    /// One tile's trail marking as a single mesh (engine-free arrays; WorldStreamer makes the Mesh, MarkingView draws it with
    /// Shaders/Marking/RunoutMarking.shadergraph, which moves everything in the wind on the GPU):
    ///   stakes  white fibreglass stakes with an orange cap, 20 cm in the ground (Godot TerrainGeo "stake"), a little lean
    ///   tape    red / white (caution: yellow / black) stripes 7.5 cm wide, 85 cm up, sagging 10-18 cm between stakes, TAPE_SEG
    ///           pieces each a stripe (Godot terrain_chunk_builder _tape); flutter data per vertex as Godot's tape.gdshader:
    ///           uv0 = (0 at the stakes .. 1 mid-span, ripple phase, edge +-1, alive), uv1 = (speed, ripple length, twist)
    ///   flags   a feather flag each side of the trail at every checkpoint, 1.3 m outside its edge (Godot _checkpoint_flags +
    ///           CheckpointFlags.mesh: the pole up the cloth's side bending over in a quarter ellipse to the free edge);
    ///           uv0 = the print (up, across), uv2 = (pole foot xyz in the tile, design), uv3 = (t up, s across, kind, seed)
    /// uv3.z = kind: 0 tape / stake (vertex colour), 1 flag cloth (the print), 2 flag pole. Positions in the tile's own frame:
    /// Unity x / z minus the tile's corner (Godot z = -Unity z), y as is.
    public sealed class MarkBake
    {
        public const int TAPE_SEG = 30;
        public const double TAPE_W = 0.075, TAPE_H = 0.85;
        public const double FLAG_SCALE = 1.47;   // x the flag mesh: cloth ~1.2 x 4.3 m, its bottom ~1.3 m up (Godot)
        // flag shape (Godot CheckpointFlags)
        public const double H_POLE = 3.8, CLOTH_Y0 = 0.9, CLOTH_W = 0.8, ARC_H = 0.85, POLE_R = 0.016, SINK = 0.25;
        const int NY = 22, NX = 7;

        // linear colours (Godot TerrainGeo lin()): tape red, white, yellow, black; stake white, cap orange; flag pole black
        static readonly float[][] TAPE_COLS = { Lin(0xe8322b), Lin(0xf6f5ef), Lin(0xf5c518), Lin(0x26241f) };
        static readonly float[] STAKE = Lin(0xe9e6dc), CAP = Lin(0xff6a1a);

        static MarkBake() { PoleLine(0.0); }   // (the pole table once, before any worker thread reads it)

        public readonly List<float> pos = new List<float>(), nrm = new List<float>(), col = new List<float>();
        public readonly List<float> uv0 = new List<float>(), uv1 = new List<float>(), uv2 = new List<float>(), uv3 = new List<float>();
        public readonly List<int> idx = new List<int>();
        public int Vertices => pos.Count / 3;
        double _ox, _oz;

        static float[] Lin(int hex)
        {
            float C(int v) { double c = v / 255.0; return (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4)); }
            return new[] { C((hex >> 16) & 255), C((hex >> 8) & 255), C(hex & 255), 1f };
        }

        public void Clear() { pos.Clear(); nrm.Clear(); col.Clear(); uv0.Clear(); uv1.Clear(); uv2.Clear(); uv3.Clear(); idx.Clear(); }

        int V(double gx, double y, double gz, double nx, double ny, double nz, float[] c, float a0, float a1, float a2, float a3,
              float b0, float b1, float b2, float b3, float e0, float e1, float e2, float e3, float d0, float d1, float d2, float d3)
        {
            pos.Add((float)(gx - _ox)); pos.Add((float)y); pos.Add((float)(-gz - _oz));
            nrm.Add((float)nx); nrm.Add((float)ny); nrm.Add((float)-nz);
            col.Add(c[0]); col.Add(c[1]); col.Add(c[2]); col.Add(c[3]);
            uv0.Add(a0); uv0.Add(a1); uv0.Add(a2); uv0.Add(a3);
            uv1.Add(b0); uv1.Add(b1); uv1.Add(b2); uv1.Add(b3);
            uv2.Add(e0); uv2.Add(e1); uv2.Add(e2); uv2.Add(e3);
            uv3.Add(d0); uv3.Add(d1); uv3.Add(d2); uv3.Add(d3);
            return Vertices - 1;
        }

        /// a stake's spot on the ground: null where Godot leaves it out (the start, under water, on a built jump, at a B-line)
        public static double? Plant(TerrainField f, TrailMarking.Stake st)
        {
            if (Math.Sqrt(st.x * st.x + st.z * st.z) < 10) return null;
            double h = f.height(st.x, st.z);
            if (h < -1.9 || f.jump_mask(st.x, st.z) > 0.05) return null;
            if (f.alt_dist(st.x, st.z) < 0.9 + 1.2) return null;
            return h;
        }

        /// the tile with corner (ux0, uz0) (Unity absolute), `size` m a side; S = what the ride has broken so far (null: none)
        public void Bake(TerrainField f, TrailCourse C, TrailMarking M, double ux0, double uz0, double size, MarkState S = null)
        {
            Clear();
            _ox = ux0; _oz = uz0;
            long kx = (long)Math.Floor(ux0 / size + 0.5), kz = (long)Math.Floor(uz0 / size + 0.5);
            var sk = M.StakesOn(kx, kz);
            if (sk != null)
                foreach (int k in sk)
                {
                    var st = M.stakes[k];
                    var hb = Plant(f, st);
                    if (hb == null) continue;
                    int gone = S != null ? S.gone[k] : 0;
                    if (gone == 0)
                    {
                        double ln = S != null ? S.lean[k] : 0.0;
                        if (ln > 0) StakeMesh(st.x, hb.Value, st.z, S.leanX[k] * Math.Sin(ln), S.leanZ[k] * Math.Sin(ln), Math.Cos(ln));
                        else { double r = Math.Sin(st.x * 12.9 + st.z * 78.2) * 0.04; StakeMesh(st.x, hb.Value, st.z, r, -r, 1.0); }
                    }
                    else if (gone == 1) Tube(st.x, hb.Value - 0.2, st.z, 0.3, 0.022, 0.021, 0, 0, STAKE);   // the stub it snapped off at
                    if (st.prev < 0 || (S != null && S.spanOff[k])) continue;
                    var sa = M.stakes[st.prev];
                    var ha = Plant(f, sa);
                    if (ha == null || Math.Abs(hb.Value - ha.Value) > 2) continue;
                    Tape(f, sa.x, sa.z, ha.Value, st.x, st.z, hb.Value, k, st.side, st.caution);
                }
            var fp = M.FencePostsOn(kx, kz);
            if (fp != null)
            {
                var parts = new List<FencePart>();
                foreach (var (fi, k) in fp)
                {
                    parts.Clear();
                    FenceParts(f, M, fi, k, parts, S);
                    foreach (var pt in parts) Part(pt);
                }
            }
            var fl = M.FlagsOn(kx, kz);
            if (fl != null)
                foreach (int i in fl) Flags(f, C, i);
        }

        void StakeMesh(double x, double h, double z, double tx, double tz, double up)
        {
            // 5-sided tube 1.15 m (0.2 m in the ground), then the cap; (tx, tz) = how far the top goes per metre up it
            Tube(x - tx * 0.2, h - 0.2 * up, z - tz * 0.2, 1.15, 0.022, 0.018, tx, tz, STAKE, up);
            Tube(x + tx * 0.84, h + 0.84 * up, z + tz * 0.84, 0.12, 0.024, 0.024, tx, tz, CAP, up);
        }

        /// a 5-sided tube from (x, y0, z), len long, its top moved (tx, tz) per metre and up per metre up (a leaning stake)
        void Tube(double x, double y0, double z, double len, double r0, double r1, double tx, double tz, float[] c, double up = 1.0)
        {
            const int S = 5;
            int b = Vertices;
            for (int e = 0; e < 2; e++)
            {
                double y = y0 + e * len * up, r = e == 0 ? r0 : r1, dx = tx * e * len, dz = tz * e * len;
                for (int k = 0; k <= S; k++)
                {
                    double a = k * 2 * Math.PI / S, cx = Math.Cos(a), cz = Math.Sin(a);
                    V(x + dx + cx * r, y, z + dz + cz * r, cx, 0, cz, c, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
                }
            }
            for (int k = 0; k < S; k++)
            {
                int a = b + k, d = b + S + 1 + k;
                idx.Add(a); idx.Add(d); idx.Add(a + 1);
                idx.Add(a + 1); idx.Add(d); idx.Add(d + 1);
            }
        }

        /// a flying stake (the whole stake, or the part above where it snapped) as its own mesh, upright, its middle at the origin
        public void StakePiece(bool whole)
        {
            Clear();
            _ox = _oz = 0;
            double len = whole ? 1.15 : 0.92, y0 = -len / 2;
            Tube(0, y0, 0, len, 0.022, 0.018, 0, 0, STAKE);
            Tube(0, y0 + (whole ? 1.04 : 0.81), 0, 0.12, 0.024, 0.024, 0, 0, CAP);
        }

        static double TapeHash(int kk, double side, int nn) { double v = Math.Sin(kk * 127.1 + side * 311.7 + nn * 74.7) * 43758.5453; return v - Math.Floor(v); }

        /// the span's TAPE_SEG + 1 points as it hangs between its stakes (sagging, kept off the ground), Godot coordinates:
        /// what is drawn, what the ride's collider lookup and the tape sim use
        public static List<V3> TapePoints(TerrainField f, double ax, double az, double ha, double bx, double bz, double hb, int kk, double side)
        {
            double dx = bx - ax, dz = bz - az, L = Math.Sqrt(dx * dx + dz * dz);
            if (L < 0.5) return null;
            double ya = ha + TAPE_H, yb = hb + TAPE_H;
            double sag = 0.1 + TapeHash(kk, side, 4) * 0.08;
            var pts = new List<V3>(TAPE_SEG + 1);
            var need = new double[TAPE_SEG + 1];
            for (int i = 0; i <= TAPE_SEG; i++)
            {
                double t = (double)i / TAPE_SEG, x = ax + dx * t, z = az + dz * t;
                double y = ya + (yb - ya) * t - Math.Sin(Math.PI * t) * sag;
                need[i] = Math.Max(0.0, f.height(x, z) + 0.35 - y);
                pts.Add(new V3(x, y, z));
            }
            // ground rising under the span: the tape is pulled taut over the highest spot, straight from each stake to it
            // (it used to be clamped point by point and followed every bump: a crumpled zigzag)
            for (int j = 1; j < TAPE_SEG; j++)
            {
                if (need[j] <= 0.0) continue;
                double tj = (double)j / TAPE_SEG;
                for (int i = 1; i < TAPE_SEG; i++)
                {
                    double ti = (double)i / TAPE_SEG;
                    double k = i <= j ? ti / tj : (1.0 - ti) / (1.0 - tj);
                    double up = need[j] * k;
                    var p = pts[i];
                    double lift = up - (p.y - (ya + (yb - ya) * ti - Math.Sin(Math.PI * ti) * sag));
                    if (lift > 0.0) pts[i] = new V3(p.x, p.y + lift, p.z);
                }
            }
            return pts;
        }

        /// the two colours of a span (linear rgba): red / white, caution yellow / black
        public static float[][] TapeColours(bool caution) => caution ? new[] { TAPE_COLS[2], TAPE_COLS[3] } : new[] { TAPE_COLS[0], TAPE_COLS[1] };

        void Tape(TerrainField f, double ax, double az, double ha, double bx, double bz, double hb, int kk, double side, bool caution)
        {
            var P = TapePoints(f, ax, az, ha, bx, bz, hb, kk, side);
            if (P == null) return;
            double dx = bx - ax, dz = bz - az, L = Math.Sqrt(dx * dx + dz * dz);
            double sx = -dz / L, sz = dx / L;
            double phase0 = (kk * 1.7 + side) % 6.28;
            float varS = (float)(0.6 + TapeHash(kk, side, 1) * 0.6), varL = (float)(0.6 + TapeHash(kk, side, 2) * 1.1), varT = (float)(0.3 + TapeHash(kk, side, 3) * 1.4);
            var cols = TapeColours(caution);
            for (int i = 0; i < TAPE_SEG; i++)
            {
                var c = cols[i & 1];
                // each piece its own 4 vertices (a hard stripe edge); edge +-1 = the tape's top / bottom
                int b = Vertices;
                for (int e = 0; e < 2; e++)
                    for (int up = 0; up < 2; up++)
                    {
                        int j = i + e;
                        double t = (double)j / TAPE_SEG;
                        float edge = up == 1 ? 1f : -1f;
                        V(P[j].x, P[j].y + edge * TAPE_W / 2, P[j].z, sx, 0, sz, c,
                          (float)Math.Sin(Math.PI * t), (float)(phase0 + t * L * 1.6), edge, 1f, varS, varL, varT, 0f, 0, 0, 0, 0, 0, 0, 0, 0);
                    }
                idx.Add(b); idx.Add(b + 1); idx.Add(b + 2);
                idx.Add(b + 2); idx.Add(b + 1); idx.Add(b + 3);
            }
        }

        // ---- wooden fences (Godot TerrainGeo FENCE_STYLES + terrain_chunk_builder _run_fence / _build_fence) ----
        public enum PartKind { Post, Rail, Picket }

        /// one wooden piece: a box (x = its length, y up, z its thickness) turned by yaw (Godot, about up), then pitch (about its
        /// own z), then roll (about its own x); a pointed top on posts and pickets
        public struct FencePart
        {
            public PartKind kind;
            public double x, y, z;           // its middle (Godot)
            public double yaw, pitch, roll;
            public double sx, sy, sz;
            public float[] col;
            public double ground;            // the ground under it (the damp foot)
            public float seed;
        }

        static readonly float[][] RANCH_COLS = { Lin(0x8b6a4a), Lin(0x9a7650), Lin(0x7d5e40), Lin(0x85704f) };
        static readonly float[][] PICKET_COLS = { Lin(0xf2efe6), Lin(0xe9e3d3), Lin(0xf6f3ea) };

        static double FH(int fi, int k, int n) { double v = Math.Sin(fi * 91.73 + k * 12.9898 + n * 78.233) * 43758.5453; return v - Math.Floor(v); }

        /// a fence post's ground height, NaN where Godot puts none (water, the start, on the trail / a jump, at a B-line)
        public static double PostOk(TerrainField f, double x, double z)
        {
            double h = f.height(x, z);
            if (h < TerrainField.WATER + 0.3 || Math.Sqrt(x * x + z * z) < 14 || f.trail(x, z) > 0.15 || f.jump_mask(x, z) > 0.02) return double.NaN;
            if (f.alt_dist(x, z) < 1.6) return double.NaN;
            return h;
        }

        /// whether fence fi has a panel from post k to k + 1 (both posts stand, no step over 0.9 m, no B-line through it)
        public static bool FenceSpanOk(TerrainField f, TrailMarking M, int fi, int k, out double ha, out double hb)
        {
            ha = hb = double.NaN;
            var P = M.fences[fi];
            if (k < 0 || k + 1 >= P.Count) return false;
            ha = PostOk(f, P[k].x, P[k].z);
            hb = PostOk(f, P[k + 1].x, P[k + 1].z);
            if (double.IsNaN(ha) || double.IsNaN(hb) || Math.Abs(ha - hb) > 0.9) return false;
            if (f.alt_dist((P[k].x + P[k + 1].x) * 0.5, (P[k].z + P[k + 1].z) * 0.5) < 1.6) return false;
            return true;
        }

        /// post k of fence fi (if a panel either side of it stands) and the panel from it to post k + 1 (rails, pickets).
        /// The same pieces every time (hashed by fence and post), whichever tile asks
        public static void FenceParts(TerrainField f, TrailMarking M, int fi, int k, List<FencePart> outp, MarkState S = null, bool post = true, bool panel = true)
        {
            bool picket = M.fencePicket[fi];
            var P = M.fences[fi];
            double postH = picket ? 1.05 : 1.2;
            var cols = picket ? PICKET_COLS : RANCH_COLS;
            bool here = FenceSpanOk(f, M, fi, k, out double ha, out double hb);
            if (post && !(S != null && S.postOff[fi][k]))
            {
                double h = here ? ha : double.NaN;
                if (!here && FenceSpanOk(f, M, fi, k - 1, out _, out double hb0)) h = hb0;
                if (!double.IsNaN(h))
                    outp.Add(new FencePart
                    {
                        kind = PartKind.Post, x = P[k].x, y = h + postH * 1.1 / 2 - 0.18, z = P[k].z, yaw = FH(fi, k, 1) * 6.28,
                        pitch = (FH(fi, k, 2) - 0.5) * 0.08, roll = (FH(fi, k, 3) - 0.5) * 0.08, sx = 0.13, sy = postH * 1.1, sz = 0.13,
                        col = Tint(cols, fi, k, 4), ground = h, seed = (float)FH(fi, k, 5)
                    });
            }
            if (!here || !panel || (S != null && S.panelOff[fi][k])) return;
            double dx = P[k + 1].x - P[k].x, dz = P[k + 1].z - P[k].z, L = Math.Sqrt(dx * dx + dz * dz);
            double yaw = Math.Atan2(-dz, dx), pitch = Math.Atan2(hb - ha, L), nx = -dz / L, nz = dx / L;
            var rails = picket ? new[] { (0.3, 0.08, 0.04), (0.72, 0.08, 0.04) } : new[] { (0.42, 0.13, 0.05), (0.85, 0.13, 0.05) };
            double off0 = picket ? -0.05 : 0.09;
            for (int ri = 0; ri < rails.Length; ri++)
            {
                var (ry, rh, rt) = rails[ri];
                double sag = (FH(fi, k, 10 + ri) - 0.5) * 0.04;
                // every other panel's rails one rail thickness further out: lapped over the neighbour's at the post (no z-fight)
                double off = off0 + (k % 2 == 1 ? Math.Sign(off0) * (rt + 0.004) : 0.0);
                outp.Add(new FencePart
                {
                    kind = PartKind.Rail, x = (P[k].x + P[k + 1].x) / 2 + nx * off, y = (ha + hb) / 2 + ry + sag, z = (P[k].z + P[k + 1].z) / 2 + nz * off,
                    yaw = yaw, pitch = pitch, sx = L + 0.12, sy = rh, sz = rt, col = Tint(cols, fi, k, 20 + ri),
                    ground = Math.Min(ha, hb), seed = (float)FH(fi, k, 30 + ri)
                });
            }
            if (picket)
            {
                int n = (int)Math.Round(L / 0.27);
                for (int i = 1; i < n; i++)
                {
                    double t = (double)i / n, hy = ha + (hb - ha) * t, hh = 0.92 + (FH(fi, k, 40 + i) - 0.5) * 0.06;
                    outp.Add(new FencePart
                    {
                        kind = PartKind.Picket, x = P[k].x + dx * t + nx * 0.02, y = hy + hh / 2 - 0.08, z = P[k].z + dz * t + nz * 0.02,
                        yaw = yaw, pitch = (FH(fi, k, 60 + i) - 0.5) * 0.05, sx = 0.085, sy = hh, sz = 0.025,
                        col = Tint(cols, fi, k, 80 + i), ground = hy, seed = (float)FH(fi, k, 100 + i)
                    });
                }
            }
        }

        static float[] Tint(float[][] cols, int fi, int k, int n)
        {
            var c = cols[(int)(FH(fi, k, n) * cols.Length) % cols.Length];
            float m = (float)(0.92 + FH(fi, k, n + 500) * 0.16);
            return new[] { c[0] * m, c[1] * m, c[2] * m, 1f };
        }

        /// a part's axes in Godot space: X along it, Y up it, Z across
        public static void PartAxes(in FencePart p, out double[] X, out double[] Y, out double[] Z)
        {
            double cy = Math.Cos(p.yaw), sy = Math.Sin(p.yaw), cp = Math.Cos(p.pitch), sp = Math.Sin(p.pitch), cr = Math.Cos(p.roll), sr = Math.Sin(p.roll);
            double[] X0 = { cy, 0, -sy }, Y0 = { 0, 1, 0 }, Z0 = { sy, 0, cy };
            var X1 = new double[3]; var Y1 = new double[3];
            for (int i = 0; i < 3; i++) { X1[i] = X0[i] * cp + Y0[i] * sp; Y1[i] = -X0[i] * sp + Y0[i] * cp; }
            Y = new double[3]; Z = new double[3];
            for (int i = 0; i < 3; i++) { Y[i] = Y1[i] * cr + Z0[i] * sr; Z[i] = -Y1[i] * sr + Z0[i] * cr; }
            X = X1;
        }

        /// a wooden part into the mesh at its place (local = true: unturned, its middle at the origin, for a flying piece's
        /// own mesh). The wood is box-mapped in metres (uv0 = along the grain, across, height above the ground, seed);
        /// uv3.z = 3 (RunoutMarking: the wood)
        public void Part(in FencePart p, bool local = false)
        {
            double[] X, Y, Z;
            if (local) { X = new double[] { 1, 0, 0 }; Y = new double[] { 0, 1, 0 }; Z = new double[] { 0, 0, 1 }; }
            else PartAxes(p, out X, out Y, out Z);
            double cx = local ? 0 : p.x, cyy = local ? 0 : p.y, cz = local ? 0 : p.z;
            bool grainY = p.kind != PartKind.Rail;
            double hx = p.sx / 2, hz = p.sz / 2;
            // posts: the box is 1 / 1.1 of the height, the point the rest; pickets 0.9 / 1.0; rails a plain box
            double total = p.sy, box = p.kind == PartKind.Post ? total / 1.1 : p.kind == PartKind.Picket ? total * 0.9 : total;
            double yb = -total / 2, yt = yb + box;
            var pf = p;
            void Q(double ax, double ay, double az, double bx, double by, double bz, double qx, double qy, double qz, double dx, double dy, double dz, double nx, double ny, double nz)
            {
                int b0 = Vertices;
                double gx = X[0] * nx + Y[0] * ny + Z[0] * nz, gy = X[1] * nx + Y[1] * ny + Z[1] * nz, gz = X[2] * nx + Y[2] * ny + Z[2] * nz;
                foreach (var (lx, ly, lz) in new[] { (ax, ay, az), (bx, by, bz), (qx, qy, qz), (dx, dy, dz) })
                {
                    double wx = cx + X[0] * lx + Y[0] * ly + Z[0] * lz, wy = cyy + X[1] * lx + Y[1] * ly + Z[1] * lz, wz = cz + X[2] * lx + Y[2] * ly + Z[2] * lz;
                    // along the grain, across it on this face; end grain (faces square to the grain) at 4x
                    double an = grainY ? Math.Abs(ny) : Math.Abs(nx);
                    double along = grainY ? ly : lx;
                    double across = grainY ? (Math.Abs(nx) > Math.Abs(nz) ? lz : lx) : (Math.Abs(ny) > Math.Abs(nz) ? lz : ly);
                    float u = (float)(an > 0.6 ? (grainY ? lx : ly) * 4 : along), v = (float)(an > 0.6 ? lz * 4 : across);
                    float foot = (float)(local ? 9.0 : pf.y + ly - pf.ground);
                    V(wx, wy, wz, gx, gy, gz, pf.col, u, v, foot, pf.seed, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3f, pf.seed);
                }
                idx.Add(b0); idx.Add(b0 + 1); idx.Add(b0 + 2);
                idx.Add(b0); idx.Add(b0 + 2); idx.Add(b0 + 3);
            }
            Q(-hx, yb, hz, hx, yb, hz, hx, yt, hz, -hx, yt, hz, 0, 0, 1);      // +z
            Q(hx, yb, -hz, -hx, yb, -hz, -hx, yt, -hz, hx, yt, -hz, 0, 0, -1);  // -z
            Q(hx, yb, hz, hx, yb, -hz, hx, yt, -hz, hx, yt, hz, 1, 0, 0);       // +x
            Q(-hx, yb, -hz, -hx, yb, hz, -hx, yt, hz, -hx, yt, -hz, -1, 0, 0);  // -x
            Q(-hx, yb, -hz, hx, yb, -hz, hx, yb, hz, -hx, yb, hz, 0, -1, 0);    // bottom
            if (p.kind == PartKind.Rail) { Q(-hx, yt, hz, hx, yt, hz, hx, yt, -hz, -hx, yt, -hz, 0, 1, 0); return; }
            // the pointed top: four sloping faces up to a point
            double ty = yb + total, hgt = ty - yt;
            var cn = new[] { (-hx, hz), (hx, hz), (hx, -hz), (-hx, -hz) };
            for (int i = 0; i < 4; i++)
            {
                var (ax, az) = cn[i]; var (bx, bz) = cn[(i + 1) % 4];
                double mx = (ax + bx) / 2, mz = (az + bz) / 2, ml = Math.Sqrt(mx * mx + mz * mz) + 1e-9, nl = Math.Sqrt(ml * ml + hgt * hgt);
                Q(ax, yt, az, bx, yt, bz, 0, ty, 0, 0, ty, 0, mx / ml * hgt / nl, ml / nl, mz / ml * hgt / nl);
            }
        }

        /// a box's corners (half sizes) for a flying piece's ground contact
        public static double[] HalfSize(in FencePart p) => new[] { p.sx / 2, p.sy / 2, p.sz / 2 };

        // ---- feather flags (Godot CheckpointFlags) ----
        static List<(double x, double y)> _pole;
        static List<double> _poleL;

        static (double x, double y) PoleLine(double u)
        {
            if (_pole == null)
            {
                var pl = new List<(double, double)>();
                var ll = new List<double>();
                double ya = H_POLE - ARC_H;
                pl.Add((0.0, CLOTH_Y0));
                for (int k = 0; k <= 60; k++)
                {
                    double th = k / 60.0 * Math.PI * 0.5;
                    pl.Add((CLOTH_W * (1.0 - Math.Cos(th)), ya + ARC_H * Math.Sin(th)));
                }
                double acc = 0;
                for (int i = 0; i < pl.Count; i++)
                {
                    if (i > 0) acc += Math.Sqrt(Math.Pow(pl[i].Item1 - pl[i - 1].Item1, 2) + Math.Pow(pl[i].Item2 - pl[i - 1].Item2, 2));
                    ll.Add(acc);
                }
                _poleL = ll; _pole = pl;
            }
            double want = Math.Clamp(u, 0, 1) * _poleL[_poleL.Count - 1];
            for (int i = 1; i < _pole.Count; i++)
                if (_poleL[i] >= want)
                {
                    double t = (want - _poleL[i - 1]) / Math.Max(1e-6, _poleL[i] - _poleL[i - 1]);
                    return (_pole[i - 1].x + (_pole[i].x - _pole[i - 1].x) * t, _pole[i - 1].y + (_pole[i].y - _pole[i - 1].y) * t);
                }
            return _pole[_pole.Count - 1];
        }

        void Flags(TerrainField f, TrailCourse C, int i)
        {
            int gate = (i - TrailMarking.FLAG_FIRST) / TrailMarking.FLAG_EVERY;
            foreach (double side in new[] { -1.0, 1.0 })
                foreach (int k in new[] { 1, 2, 3, 0, 4, 5 })
                {
                    int j = Math.Clamp(i + k, 0, (int)C.n - 1);
                    double tx = C.TX[j], tz = C.TZ[j];
                    double nx = -tz * side, nz = tx * side;
                    double bx = C.X[j] + nx * (C.W[j] + 1.3), bz = C.Z[j] + nz * (C.W[j] + 1.3);
                    double h = f.height(bx, bz);
                    if (h < TerrainField.WATER + 0.3 || f.jump_mask(bx, bz) > 0.0) continue;
                    double gx = f.height(bx + 0.5, bz) - f.height(bx - 0.5, bz), gz = f.height(bx, bz + 0.5) - f.height(bx, bz - 0.5);
                    if (Math.Sqrt(gx * gx + gz * gz) > 0.7) continue;   // not on a steep bank
                    double rr = Math.Sin(j * 12.9898 + side * 4.1) * 43758.5453;
                    rr -= Math.Floor(rr);
                    FlagMesh(bx, h, bz, gate % 2, (float)rr);
                    break;
                }
        }

        void FlagMesh(double bx, double h, double bz, int design, float seed)
        {
            double S = FLAG_SCALE;
            float fx = (float)(bx - _ox), fy = (float)h, fz = (float)(-bz - _oz);
            // the flag is built along Godot +x (cloth) / +z (its face); the shader turns it to stream downwind about its pole
            int b = Vertices;
            for (int iy = 0; iy <= NY; iy++)
                for (int ix = 0; ix <= NX; ix++)
                {
                    double t = (double)iy / NY, s = (double)ix / NX;
                    var l = PoleLine(t);
                    double rx = CLOTH_W, ry = CLOTH_Y0 + (H_POLE - CLOTH_Y0) * t;
                    double cx = l.x + (rx - l.x) * s, cy = l.y + (ry - l.y) * s;
                    V(bx + cx * S, h + cy * S, bz, 0, 0, 1, TAPE_COLS[1],
                      (float)((cy - CLOTH_Y0) / (H_POLE - CLOTH_Y0)), (float)(cx / CLOTH_W), 0, 0, 0, 0, 0, 0,
                      fx, fy, fz, design, (float)t, (float)s, 1f, seed);
                }
            for (int iy = 0; iy < NY; iy++)
                for (int ix = 0; ix < NX; ix++)
                {
                    int a = b + iy * (NX + 1) + ix, c = a + NX + 1;
                    idx.Add(a); idx.Add(c); idx.Add(a + 1);
                    idx.Add(a + 1); idx.Add(c); idx.Add(c + 1);
                }
            // the pole: a 6-sided tube from the spike up the cloth's side and over the arc to the free corner
            var path = new List<(double x, double y)> { (0, -SINK) };
            for (int k = 0; k <= 24; k++) path.Add(PoleLine(k / 24.0));
            var tip = PoleLine(1.0);
            path.Add((tip.x + 0.04, tip.y));
            const int SD = 6;
            int start = Vertices;
            for (int i = 0; i < path.Count; i++)
            {
                var p0 = path[Math.Max(0, i - 1)]; var p1 = path[Math.Min(path.Count - 1, i + 1)];
                double tgx = p1.x - p0.x, tgy = p1.y - p0.y, tl = Math.Sqrt(tgx * tgx + tgy * tgy);
                tgx /= tl; tgy /= tl;
                double a1x = tgy, a1y = -tgx;   // in the cloth's plane, square to the pole
                double r = POLE_R * (1.0 + (0.7 - 1.0) * i / path.Count);
                for (int k = 0; k <= SD; k++)
                {
                    double ang = (double)k / SD * 2 * Math.PI, ca = Math.Cos(ang), sa = Math.Sin(ang);
                    double dxl = a1x * ca, dyl = a1y * ca, dzl = sa;
                    V(bx + (path[i].x + dxl * r) * S, h + (path[i].y + dyl * r) * S, bz + dzl * r * S, dxl, dyl, dzl, TAPE_COLS[3],
                      0, 0, 0, 0, 0, 0, 0, 0, fx, fy, fz, design, 0, 0, 2f, seed);
                }
            }
            for (int i = 0; i < path.Count - 1; i++)
                for (int k = 0; k < SD; k++)
                {
                    int a = start + i * (SD + 1) + k, c = a + SD + 1;
                    idx.Add(a); idx.Add(a + 1); idx.Add(c);
                    idx.Add(a + 1); idx.Add(c + 1); idx.Add(c);
                }
        }
    }
}
