using System;
using System.Collections.Generic;
using Runout.Sim;

namespace Runout.World
{
    /// The rideable shape of the rocks the world draws (RoadRocks' brink stones + boulders), for the ride physics: Godot's
    /// rock colliders + Terrain.dome_h (terrain_chunk_builder.gd _brink_stone, terrain.gd _height0). Each solid stone is a
    /// dome: the part above the ground of a stone whose middle lies `sink` under it, so the tyres roll up its flank instead
    /// of meeting a wall; a boulder too tall to roll over is a wall to the physics' edge check (BONK) as in Godot.
    /// Sized from the drawn mesh (each scan's own height and footprint), so what you see is what you hit. Pebbles and the
    /// small roadside stones have none (Godot: no colliders there either). Sim coordinates. Main thread only: tiles are
    /// added / removed as the streamer shows / drops them.
    public sealed class RockDomes
    {
        // the scans' own bounds (Art/Resources/RockScan/*_lod0.glb, mesh units: foot at y -0.12): top, half width x / z
        static readonly double[] TOP = { 0.901, 0.546, 0.317, 0.754, 0.989, 0.805, 0.506, 0.937 };
        static readonly double[] HX = { 0.649, 0.966, 0.494, 0.878, 0.994, 0.843, 0.971, 0.760 };
        static readonly double[] HZ = { 0.932, 0.470, 0.969, 0.725, 0.527, 0.799, 0.696, 0.769 };
        const double FOOTPRINT = 0.9;   // the dome a little inside the drawn outline (Godot: (sx + sc) x 0.45 of a radius-1 rock)
        const double CELL = 4.0;
        /// The middle tier (user, 2026-11-30: "do the middle tier like games"): a stone the wheels roll over (under SOAK_MAX above
        /// its ground, BikeSim's CLIMB x the wheel) is felt by the physics at Soak of its height - the suspension and the rider soak
        /// it, BikeSim adds the jolt (speed, a wheel kick, shake: _rock_jolts) - instead of a 20 cm dome bottoming the fork and
        /// throwing the bike 0.7 s into the air (F8 ride_2026-11-30_11-22-13). Drawn tyres / feet read FullHeight (the whole stone).
        /// Boulders over SOAK_MAX stay as they were. BMX_OLD_ROCKSOAK=1 = 1.
        public static double Soak = Env.raw("BMX_OLD_ROCKSOAK") != "" ? 1.0 : 0.3;
        public const double SOAK_MAX = 0.45;

        sealed class Dome { public double x, z, r, top, b, sink; public long[] cells; public GdDict col; }
        static long _ids;

        readonly Dictionary<long, List<Dome>> _cells = new Dictionary<long, List<Dome>>();
        readonly Dictionary<long, List<Dome>> _tiles = new Dictionary<long, List<Dome>>();
        public int Count { get; private set; }

        static long Key(long a, long b) => (a << 32) ^ (b & 0xffffffffL);
        static long Cell(double v) => (long)Math.Floor(v / CELL);

        /// the solid stones of one drawn tile (its rock list as RoadRocks baked it); replaces what the tile had
        public void SetTile(int tx, int tz, List<RoadRocks.Rock> rocks, TerrainField field)
        {
            RemoveTile(tx, tz);
            var mine = new List<Dome>();
            foreach (var k in rocks)
            {
                if (!k.solid || k.kind >= TOP.Length) continue;
                double b = field.ground(k.x, k.z);
                var d = new Dome
                {
                    x = k.x, z = k.z,
                    r = FOOTPRINT * 0.5 * (k.sx * HX[k.kind] + k.sz * HZ[k.kind]),
                    top = k.y + k.sy * TOP[k.kind],
                    b = b,
                    sink = Math.Max(0.0, b - k.y),
                };
                if (d.r < 0.05 || d.top < b + 0.02) continue;
                // the collider the physics' obstacle step reads (Godot's rock dict: x, z, r, top, base, sink)
                d.col = new GdDict(8) { id = "rock" + (++_ids) };
                d.col.set("x", d.x); d.col.set("z", d.z); d.col.set("r", d.r);
                d.col.set("top", d.top); d.col.set("base", d.b); d.col.set("sink", d.sink);
                long x0 = Cell(d.x - d.r), x1 = Cell(d.x + d.r), z0 = Cell(d.z - d.r), z1 = Cell(d.z + d.r);
                d.cells = new long[(x1 - x0 + 1) * (z1 - z0 + 1)];
                int n = 0;
                for (long cx = x0; cx <= x1; cx++)
                    for (long cz = z0; cz <= z1; cz++)
                    {
                        long key = Key(cx, cz);
                        if (!_cells.TryGetValue(key, out var l)) _cells[key] = l = new List<Dome>(4);
                        l.Add(d);
                        d.cells[n++] = key;
                    }
                mine.Add(d);
            }
            if (mine.Count > 0) { _tiles[Key(tx, tz)] = mine; Count += mine.Count; }
        }

        public void RemoveTile(int tx, int tz)
        {
            if (!_tiles.TryGetValue(Key(tx, tz), out var mine)) return;
            foreach (var d in mine)
                foreach (long key in d.cells)
                    if (_cells.TryGetValue(key, out var l)) { l.Remove(d); if (l.Count == 0) _cells.Remove(key); }
            _tiles.Remove(Key(tx, tz));
            Count -= mine.Count;
        }

        public void Clear() { _cells.Clear(); _tiles.Clear(); Count = 0; }

        /// Godot Terrain.dome_h: the dome's surface at q = (distance / r)^2 from its middle
        public static double dome_h(double b, double top, double sink, double q)
        {
            double a = top - b + sink;
            double k = a > 1e-9 ? sink / a : 0.0;
            return b - sink + a * Math.Sqrt(1.0 - q * (1.0 - k * k));
        }

        /// the rocks within 3 m of (x, z) on each axis (Godot Terrain.colliders_near's box), appended to `into`
        public void NearRocks(double x, double z, List<GdDict> into)
        {
            long x0 = Cell(x - 3.0), x1 = Cell(x + 3.0), z0 = Cell(z - 3.0), z1 = Cell(z + 3.0);
            for (long cx = x0; cx <= x1; cx++)
                for (long cz = z0; cz <= z1; cz++)
                {
                    if (!_cells.TryGetValue(Key(cx, cz), out var l)) continue;
                    foreach (var d in l)
                    {
                        if (Math.Abs(d.x - x) >= 3.0 || Math.Abs(d.z - z) >= 3.0) continue;
                        // (a dome spanning several cells is listed in each: once only)
                        if (Math.Max(x0, Cell(d.x - d.r)) != cx || Math.Max(z0, Cell(d.z - d.r)) != cz) continue;
                        into.Add(d.col);
                    }
                }
        }

        /// the highest rock surface over (x, z) as the ride physics feels it (middle-tier stones soaked), -inf = no rock there
        public double height(double x, double z) => Height(x, z, Soak);
        /// the whole drawn stone (tyres' fit, feet, ragdoll)
        public double FullHeight(double x, double z) => Height(x, z, 1.0);

        double Height(double x, double z, double soak)
        {
            if (!_cells.TryGetValue(Key(Cell(x), Cell(z)), out var l)) return double.NegativeInfinity;
            double best = double.NegativeInfinity;
            foreach (var d in l)
            {
                double dx = x - d.x, dz = z - d.z;
                double q = (dx * dx + dz * dz) / (d.r * d.r);
                if (q >= 1.0) continue;
                double h = dome_h(d.b, d.top, d.sink, q);
                if (soak < 1.0 && d.top - d.b <= SOAK_MAX && h > d.b) h = d.b + (h - d.b) * soak;
                if (h > best) best = h;
            }
            return best;
        }
    }
}
