using System;
using System.Collections.Generic;

namespace Runout.World
{
    /// The trail's marking, laid out once per world (Godot trail_course.gd plan_marking + the checkpoint flags): race tape on
    /// stakes along both sides where the trail needs marking (whole jump / rock / hairpin sections, the outside of road bends
    /// tighter than 75 m, 22 m round every section end; yellow / black "caution" tape in rock gardens and hairpin stacks and
    /// the 22 m before them; none along forest singletracks, where a fence runs, or on the inside of a bend tighter than the
    /// tape line), the ranch / picket fence lines (they keep the tape off their side; MarkBake draws them) and a pair of
    /// feather flags every FLAG_EVERY course points. Engine-free: MarkBake builds each tile's meshes from it.
    public sealed class TrailMarking
    {
        public struct Stake
        {
            public double x, z, s, side;
            public bool caution;
            public int prev;   // the stake the tape comes from (-1: a span starts here)
        }

        public readonly List<Stake> stakes = new List<Stake>();
        public readonly List<List<(double x, double z)>> fences = new List<List<(double, double)>>();
        public readonly List<bool> fencePicket = new List<bool>();   // the start / finish picket fences (else ranch)
        public readonly List<int> flags = new List<int>();   // centreline indices with a checkpoint (pair of flags)
        public const int FLAG_FIRST = 22, FLAG_EVERY = 60;     // (2 m points: the first pair 8 m past the start, then every 120 m)

        readonly Dictionary<long, List<int>> _tileStakes = new Dictionary<long, List<int>>();
        readonly Dictionary<long, List<int>> _tileFlags = new Dictionary<long, List<int>>();
        readonly Dictionary<long, List<(int fi, int k)>> _tileFences = new Dictionary<long, List<(int, int)>>();
        double _tile;

        static long I32(double v) => unchecked((int)(long)v);
        static long Key(long kx, long kz) => kx * 1048576L + kz;

        /// the stakes / flags whose spot lies on tile (kx, kz) of `size` m (Unity absolute: Godot z = -Unity z)
        public List<int> StakesOn(long kx, long kz) => _tileStakes.TryGetValue(Key(kx, kz), out var l) ? l : null;
        public List<int> FlagsOn(long kx, long kz) => _tileFlags.TryGetValue(Key(kx, kz), out var l) ? l : null;
        /// the fence posts on the tile (fence, post): the tile draws that post and the panel to the next one
        public List<(int fi, int k)> FencePostsOn(long kx, long kz) => _tileFences.TryGetValue(Key(kx, kz), out var l) ? l : null;
        public double TileSize => _tile;
        public long TileKey(double gx, double gz) => Key((long)Math.Floor(gx / _tile), (long)Math.Floor(-gz / _tile));

        public static TrailMarking Plan(TrailCourse C, TerrainField field, double tileSize)
        {
            var M = new TrailMarking { _tile = tileSize };
            M.Lay(C, field);
            M.Bucket(C);
            return M;
        }

        void Lay(TrailCourse C, TerrainField field)
        {
            int n = (int)C.n;
            const double STEP = TrailCourse.STEP;
            var r = new WorldRng(C.mark_seed);
            var rr = C.runs();
            var tape0 = new byte[n]; var tape1 = new byte[n]; var caution = new byte[n];
            long lead = WorldRng.jround(22 / STEP);
            foreach (var (i0, i1, k) in rr)
            {
                for (int i = i0; i <= i1; i++)
                {
                    if (k == TrailCourse.FOREST) { }
                    else if (k != TrailCourse.ROAD) { tape0[i] = 1; tape1[i] = 1; }
                    else
                    {
                        bool nearEnd = i - i0 < lead || i1 - i < lead;
                        if (nearEnd) { tape0[i] = 1; tape1[i] = 1; }
                        else if (Math.Abs(C.KAP[i]) > 1.0 / 75) { if (C.KAP[i] > 0) tape1[i] = 1; else tape0[i] = 1; }
                    }
                    if (k == TrailCourse.ROCKS || k == TrailCourse.SWITCH) caution[i] = 1;
                }
                if (k == TrailCourse.ROCKS || k == TrailCourse.SWITCH)
                    for (long i = Math.Max(0, i0 - lead); i < i0; i++) caution[i] = 1;
            }
            // ranch fences along road runs (both or one side, gates between) and the start / finish picket fences: their side
            // gets no tape
            var fs0 = new byte[n]; var fs1 = new byte[n];
            foreach (var (i0, i1, k) in rr)
            {
                if (k != TrailCourse.ROAD || (i1 - i0) * STEP < 50 || r.next() < 0.2) continue;
                var sides = r.next() < 0.35 ? new[] { 0, 1 } : new[] { r.next() < 0.5 ? 0 : 1 };
                foreach (int sd in sides)
                {
                    double sgn = sd == 1 ? -1.0 : 1.0;
                    var posts = new List<(double, double)>();
                    double s = (i0 + lead + 2) * STEP;
                    var rg = new WorldRng(I32(C.mark_seed * 2654435761L) ^ I32(i0 * 7919L) ^ (sd * 0x51ed27));
                    int gateIn = 8 + (int)(rg.next() * 16);
                    double sEnd = (i1 - lead - 2) * STEP;
                    while (s < sEnd)
                    {
                        var p = C.at(s);
                        int i = (int)p.i;
                        double o = C.W[i] + 2.8;
                        posts.Add((p.x - p.tz * o * sgn, p.z + p.tx * o * sgn));
                        for (int j = Math.Max(0, i - 1); j <= Math.Min(n - 1, i + 1); j++) { if (sd == 1) fs1[j] = 1; else fs0[j] = 1; }
                        double kk = C.KAP[i] * sgn;
                        s += 2.4 / Math.Max(0.6, 1 - kk * o);
                        if (--gateIn <= 0)
                        {
                            if (posts.Count >= 3) { fences.Add(posts); fencePicket.Add(false); }
                            posts = new List<(double, double)>();
                            s += 2.4 * (1 + (int)(rg.next() * 2));
                            gateIn = 8 + (int)(rg.next() * 18);
                            int ge = (int)C.at(Math.Min(s, sEnd)).i;
                            for (int j = Math.Max(0, i - 1); j <= Math.Min(n - 1, ge + 1); j++) { if (sd == 1) fs1[j] = 1; else fs0[j] = 1; }
                        }
                    }
                    if (posts.Count >= 3) { fences.Add(posts); fencePicket.Add(false); }
                }
            }
            foreach (var (i0, i1, k) in rr)
            {
                if (k != TrailCourse.START && k != TrailCourse.FINISH) continue;
                foreach (double sgn in new[] { 1.0, -1.0 })
                {
                    var posts = new List<(double, double)>();
                    double s = i0 * STEP + (k == TrailCourse.START ? 4.0 : 10.0);
                    while (s < i1 * STEP - 4)
                    {
                        var p = C.at(s);
                        double o = C.W[(int)p.i] + 3.2;
                        posts.Add((p.x - p.tz * o * sgn, p.z + p.tx * o * sgn));
                        int pi = (int)p.i;
                        for (int j = Math.Max(0, pi - 1); j <= Math.Min(n - 1, pi + 1); j++) { if (sgn < 0.0) fs1[j] = 1; else fs0[j] = 1; }
                        s += 2.4;
                    }
                    if (posts.Count >= 3) { fences.Add(posts); fencePicket.Add(true); }
                }
            }
            // the stakes, each side along the course: closer in bends, linked to the one before by a span
            var raw = new List<Stake>();
            for (int sd = 0; sd < 2; sd++)
            {
                double sgn = sd == 1 ? -1.0 : 1.0;
                double s = 0.0;
                int last = -1;
                while (s < C.length)
                {
                    var p = C.at(s);
                    int i = (int)p.i;
                    double k = C.KAP[i];
                    double o = C.W[i] + 1.7;
                    bool inside = k * sgn > 0;
                    double R = 1.0 / Math.Max(1e-4, Math.Abs(k));
                    int tside = sd == 1 ? tape1[i] : tape0[i];
                    int fside = sd == 1 ? fs1[i] : fs0[i];
                    bool want = tside != 0 && fside == 0 && !(inside && R < o + 2.2);
                    if (want)
                    {
                        var st = new Stake { x = p.x - p.tz * o * sgn, z = p.z + p.tx * o * sgn, s = s, side = sgn, caution = caution[i] != 0, prev = -1 };
                        if (last >= 0 && s - raw[last].s < 9)
                        {
                            var lst = raw[last];
                            field.query((st.x + lst.x) / 2, (st.z + lst.z) / 2);
                            if (field.q_d > field.q_w + 0.4) st.prev = last;
                        }
                        raw.Add(st);
                        last = raw.Count - 1;
                    }
                    else last = -1;
                    double step = Math.Min(7.5, Math.Max(3.0, 0.32 / Math.Max(1e-4, Math.Abs(k))));
                    if (inside) step = Math.Max(step, 3.6 / Math.Max(0.25, 1.0 - o * Math.Abs(k)));
                    s += step;
                }
            }
            // both sides merged in course order
            var order = new List<int>();
            for (int j = 0; j < raw.Count; j++) order.Add(j);
            order.Sort((a, b) => raw[a].s != raw[b].s ? raw[a].s.CompareTo(raw[b].s) : a.CompareTo(b));
            var remap = new int[raw.Count];
            for (int j = 0; j < order.Count; j++) remap[order[j]] = j;
            foreach (int j in order)
            {
                var st = raw[j];
                if (st.prev >= 0) st.prev = remap[st.prev];
                stakes.Add(st);
            }
            for (int i = FLAG_FIRST; i < n - 8; i += FLAG_EVERY) flags.Add(i);
        }

        void Bucket(TrailCourse C)
        {
            for (int k = 0; k < stakes.Count; k++) Add(_tileStakes, stakes[k].x, stakes[k].z, k);
            foreach (int i in flags) Add(_tileFlags, C.X[i], C.Z[i], i);
            for (int fi = 0; fi < fences.Count; fi++)
                for (int k = 0; k < fences[fi].Count; k++)
                {
                    long key = Key((long)Math.Floor(fences[fi][k].x / _tile), (long)Math.Floor(-fences[fi][k].z / _tile));
                    if (!_tileFences.TryGetValue(key, out var l)) _tileFences[key] = l = new List<(int, int)>();
                    l.Add((fi, k));
                }
        }

        void Add(Dictionary<long, List<int>> d, double gx, double gz, int item)
        {
            long key = Key((long)Math.Floor(gx / _tile), (long)Math.Floor(-gz / _tile));
            if (!d.TryGetValue(key, out var l)) d[key] = l = new List<int>();
            l.Add(item);
        }
    }
}
