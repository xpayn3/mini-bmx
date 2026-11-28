using System;
using System.Collections.Generic;
using Runout.Sim;

namespace Runout.World
{
    /// What has happened to the trail's marking during a ride (engine-free; Godot Terrain's breakables: stakes, tape spans,
    /// fence panels) and the colliders the ride finds there (Godot Terrain.colliders_near: tape every 0.4 m along a span,
    /// fence panels every 0.45 m), in sim (Godot) coordinates. MarkBake reads the arrays on the streaming workers (a tile
    /// re-bakes when `dirty` names it); the game side (Game/World/MarkingPlay) changes them on the main thread.
    public sealed class MarkState
    {
        public readonly TrailMarking M;
        readonly TerrainField _f;   // main thread only

        // stakes: lean (rad) and which way the top went (unit, Godot x / z); gone 0 standing, 1 snapped (a stub left), 2 out
        public readonly double[] lean, leanX, leanZ;
        public readonly byte[] gone;
        public readonly bool[] spanOff;      // by the span's stake k (its tape from stake prev to k): torn / a sim strip now
        public readonly bool[][] panelOff;   // [fence][post k]: the panel from post k to k + 1 smashed
        public readonly bool[][] postOff;    // [fence][post k]: that post knocked out
        /// a tile (index kx, kz: Unity absolute x / z over the tile size) whose marking changed: draw it again
        public Action<long, long> dirty;

        public sealed class Span
        {
            public int ka, kb;
            public bool caution;
            public double side, L;
            public List<V3> pts;
            public GdDict rec;
            public long tile;
        }

        public sealed class Panel
        {
            public int fi, k;
            public bool picket;
            public double ax, az, ha, bx, bz, hb;
            public GdDict rec;
            public long tile;
        }

        readonly HashSet<long> _built = new HashSet<long>();
        readonly Dictionary<long, List<GdDict>> _cells = new Dictionary<long, List<GdDict>>();
        readonly Dictionary<int, List<Span>> _stakeSpans = new Dictionary<int, List<Span>>();
        const double CELL = 8.0;

        public MarkState(TrailMarking m, TerrainField mainField)
        {
            M = m;
            _f = mainField;
            int n = m.stakes.Count;
            lean = new double[n]; leanX = new double[n]; leanZ = new double[n];
            gone = new byte[n];
            spanOff = new bool[n];
            panelOff = new bool[m.fences.Count][];
            postOff = new bool[m.fences.Count][];
            for (int i = 0; i < m.fences.Count; i++) { panelOff[i] = new bool[m.fences[i].Count]; postOff[i] = new bool[m.fences[i].Count]; }
        }

        static long CellKey(long cx, long cz) => cx * 1048576L + cz;

        /// the spans tied to stake k (built round it so far)
        public List<Span> SpansAt(int k) => _stakeSpans.TryGetValue(k, out var l) ? l : null;

        /// stake k's foot (Godot x, ground y, z), null where it isn't planted
        public V3? StakeFoot(int k)
        {
            var st = M.stakes[k];
            var h = MarkBake.Plant(_f, st);
            return h == null ? (V3?)null : new V3(st.x, h.Value, st.z);
        }

        /// where the tape ties on stake k (its top, MarkBake.TAPE_H up along it as it leans)
        public V3? StakeTie(int k)
        {
            var b = StakeFoot(k);
            if (b == null) return null;
            double s = Math.Sin(lean[k]), c = Math.Cos(lean[k]);
            return new V3(b.Value.x + leanX[k] * s * MarkBake.TAPE_H, b.Value.y + c * MarkBake.TAPE_H, b.Value.z + leanZ[k] * s * MarkBake.TAPE_H);
        }

        public void Dirty(double gx, double gz) => dirty?.Invoke((long)Math.Floor(gx / M.TileSize), (long)Math.Floor(-gz / M.TileSize));

        /// everything the ride can hit within ~8 m of (x, z) (Godot coordinates); smashed / torn ones left out
        public List<GdDict> colliders_near(double x, double z)
        {
            double T = M.TileSize;
            for (double dz = -16; dz <= 16; dz += 16)
                for (double dx = -16; dx <= 16; dx += 16) Build(x + dx, z + dz);
            var res = new List<GdDict>();
            long cx = (long)Math.Floor(x / CELL), cz = (long)Math.Floor(z / CELL);
            for (long j = cz - 1; j <= cz + 1; j++)
                for (long i = cx - 1; i <= cx + 1; i++)
                {
                    if (!_cells.TryGetValue(CellKey(i, j), out var l)) continue;
                    foreach (var c in l)
                    {
                        if (c.TryGetValue("tape", out var t) && t is GdDict sp && Gd.to_b(sp.get_o("broken", null))) continue;
                        if (c.TryGetValue("fence", out var fp) && fp is GdDict pa && Gd.to_b(pa.get_o("broken", null))) continue;
                        res.Add(c);
                    }
                }
            return res;
        }

        void AddCol(GdDict c)
        {
            long key = CellKey((long)Math.Floor(c.f("x") / CELL), (long)Math.Floor(c.f("z") / CELL));
            if (!_cells.TryGetValue(key, out var l)) _cells[key] = l = new List<GdDict>();
            l.Add(c);
        }

        /// the colliders of the tile under (gx, gz), once
        void Build(double gx, double gz)
        {
            long key = M.TileKey(gx, gz);
            if (!_built.Add(key)) return;
            double T = M.TileSize;
            long kx = (long)Math.Floor(gx / T), kz = (long)Math.Floor(-gz / T);
            var sk = M.StakesOn(kx, kz);
            if (sk != null)
                foreach (int k in sk)
                {
                    var st = M.stakes[k];
                    if (st.prev < 0) continue;
                    var hb = MarkBake.Plant(_f, st);
                    var ha = MarkBake.Plant(_f, M.stakes[st.prev]);
                    if (hb == null || ha == null || Math.Abs(hb.Value - ha.Value) > 2) continue;
                    var sa = M.stakes[st.prev];
                    var pts = MarkBake.TapePoints(_f, sa.x, sa.z, ha.Value, st.x, st.z, hb.Value, k, st.side);
                    if (pts == null) continue;
                    double L = Math.Sqrt((st.x - sa.x) * (st.x - sa.x) + (st.z - sa.z) * (st.z - sa.z));
                    var sp = new Span { ka = st.prev, kb = k, caution = st.caution, side = st.side, L = L, pts = pts, tile = key };
                    var rec = new GdDict { id = "tape" + k, src = sp };
                    rec.set("broken", spanOff[k]);
                    rec.set("pts", pts);
                    rec["len"] = L; rec["ka"] = st.prev; rec["kb"] = k;
                    sp.rec = rec;
                    foreach (int e in new[] { st.prev, k })
                    {
                        if (!_stakeSpans.TryGetValue(e, out var l)) _stakeSpans[e] = l = new List<Span>();
                        l.Add(sp);
                    }
                    int n = (int)Math.Ceiling(L / 0.4);
                    for (int i = 0; i <= n; i++)
                    {
                        var p = pts[(int)Math.Round((double)i / n * MarkBake.TAPE_SEG)];
                        var c = new GdDict { id = "tc" + k + "_" + i };
                        c["x"] = p.x; c["z"] = p.z; c["r"] = 0.12; c["ceil"] = p.y + 0.1;
                        c.set("tape", rec);
                        AddCol(c);
                    }
                }
            var fp = M.FencePostsOn(kx, kz);
            if (fp != null)
                foreach (var (fi, k) in fp)
                {
                    if (!MarkBake.FenceSpanOk(_f, M, fi, k, out double ha, out double hb)) continue;
                    var P = M.fences[fi];
                    var pa = new Panel { fi = fi, k = k, picket = M.fencePicket[fi], ax = P[k].x, az = P[k].z, ha = ha, bx = P[k + 1].x, bz = P[k + 1].z, hb = hb, tile = key };
                    var rec = new GdDict { id = "fence" + fi + "_" + k, src = pa };
                    rec.set("broken", panelOff[fi][k]);
                    rec.set("style", pa.picket ? "picket" : "ranch");
                    pa.rec = rec;
                    double dx = pa.bx - pa.ax, dz = pa.bz - pa.az, L = Math.Sqrt(dx * dx + dz * dz);
                    int m = (int)Math.Ceiling(L / 0.45);
                    for (int i = 0; i <= m; i++)
                    {
                        var c = new GdDict { id = "fc" + fi + "_" + k + "_" + i };
                        c["x"] = pa.ax + dx * i / m; c["z"] = pa.az + dz * i / m; c["r"] = 0.22;
                        c.set("fence", rec);
                        c.set("fence_style", pa.picket ? "picket" : "ranch");
                        AddCol(c);
                    }
                }
        }
    }
}
