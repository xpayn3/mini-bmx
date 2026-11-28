using System;
using System.Collections.Generic;

namespace Runout.World
{
    /// Where the stones along the trail lie, for one square of ground: Godot's terrain_chunk_builder.gd _roadside_rocks +
    /// _brink_rocks + _brink_stone, same rules and numbers, per 128 m Unity tile (the tries scale with the area: Godot's
    /// were per 48 m chunk). Engine-free (the streamer bakes it on its workers; RoadRocks.cs in Runout.Game draws it).
    ///   roadside: pebble clumps on the trail's outer third and out to 4.5 m past its edge, in patches, thickest at the
    ///             edge; now and then a 10-40 cm stone just off the dirt
    ///   brink:    one main stone (25-80 cm, bigger the further out) + a few smaller ones + pebbles, 0.8-3.5 m past the
    ///             dirt (on top of the bank), thicker in some stretches; their edge stays >= 1 m clear of the dirt (low ones
    ///             0.5 m) so a rider running wide doesn't catch them. Boulders (1-2 m) only here and there (Unity, user
    ///             2026-11-28: Godot's 6 % of clusters lined the trail with them): only in rocky stretches (a ~200 m noise),
    ///             at a low chance, >= BOULDER_GAP m apart, sunk a fifth into the ground and tilted the way they settled
    /// Mesh kinds = Poly Haven scans: dry country (b_dry > 0.45) the Namaqualand boulder + stone set, else boulder_01 /
    /// rock_09 + the stones. Godot coordinates (x, z), y = the ground's height.
    /// Not ported: Godot's "blocked" spots (signs, fences, sheds: Unity has none yet). The brink stones' colliders are
    /// RockDomes (domes in the ride's ground height, sized from the drawn meshes).
    public static class RoadRocks
    {
        public const int BOULDER01 = 0, NBOULDER02 = 1, ROCK09 = 2, STONE_A = 3;   // STONE_A .. STONE_A + 4: the stone set
        public const int KINDS = 8;
        public static readonly string[] MESH = { "boulder01", "nboulder02", "rock09", "nstone_a", "nstone_b", "nstone_c", "nstone_d", "nstone_e" };

        public struct Rock
        {
            public float x, y, z, yaw, sx, sy, sz;
            public float tiltX, tiltZ;   // rad: lying the way it settled (stones / boulders a little off upright)
            public byte kind;
            public bool dry;      // the country's tone (warm sandstone grey / cool grey)
            public bool pebble;   // small: drawn only near the camera, light mesh
            public bool solid;    // a brink stone / boulder the ride hits (Godot: a dome collider; RockDomes)
        }

        const double ROADROCK_OUT = 4.5;
        const double BRINK_CLEAR = 1.0, BRINK_CLEAR_LOW = 0.5;
        const double I38 = 1.0 / 38.0;
        const double CHUNK = 48.0;   // Godot's chunk: the try counts below are per chunk
        const int ROADROCK_TRIES = 1100, BRINK_TRIES = 2200;
        const double BOULDER_CHANCE = 0.035;   // of brink clusters past 2.4 m, in a rocky stretch (Godot: 0.06 everywhere)
        const double BOULDER_GAP = 45.0;       // m between two boulders

        static double Sm(double a, double b, double x) { double t = Math.Clamp((x - a) / (b - a), 0.0, 1.0); return t * t * (3 - 2 * t); }

        /// the ground under a stone: NaN under / at the water's edge or on a face steeper than ~40 deg (Godot ok_spot)
        static double Spot(TerrainField f, double x, double z, double minH)
        {
            double h = f.height(x, z);
            if (h < minH) return double.NaN;
            double gx = f.height(x + 0.4, z) - f.height(x - 0.4, z), gz = f.height(x, z + 0.4) - f.height(x, z - 0.4);
            if (Math.Sqrt(gx * gx + gz * gz) / 0.8 > 0.85) return double.NaN;
            return h;
        }

        /// the rocks on the square [x0, x0 + size] x [z0, z0 + size] (Unity absolute x / z: Godot z = -Unity z)
        public static void Bake(TerrainField f, double ux0, double uz0, double size, long seed, List<Rock> into, FieldTables course = null)
        {
            into.Clear();
            if (course != null) Gardens(f, course, ux0, uz0, size, seed, into);
            double cxg = ux0 + size * 0.5, czg = -(uz0 + size * 0.5);
            // any trail near the square at all?
            bool near = false;
            for (int i = 0; i < 25 && !near; i++)
                if (f.route_dist(cxg + (i % 5 - 2) * size / 5.0, czg + (i / 5 - 2) * size / 5.0) < size * 0.15 + TerrainField.QR) near = true;
            if (!near) return;
            double area = size * size / (CHUNK * CHUNK);
            long kx = (long)Math.Floor(ux0 / size), kz = (long)Math.Floor(uz0 / size);
            Roadside(f, ux0, uz0, size, (int)(ROADROCK_TRIES * area), new WorldRng(Mix(kx, kz, seed, 0x5bd1e995)), into);
            Brink(f, ux0, uz0, size, (int)(BRINK_TRIES * area), new WorldRng(Mix(kx, kz, seed, 0x6a09e667)), into);
        }

        /// Godot terrain_chunk_builder.gd _rock_gardens: the stones across the trail in its rock sections (TrailCourse
        /// KD ROCKS), 4 tries per centreline point, a clean line weaving through (line_a), every stone a collider. Same
        /// RNG stream per Godot 48 m chunk, so they lie where Godot puts them; a chunk belongs to the tile its centre is in.
        /// Which scan is drawn comes from a hash (Godot: _push by country + spot), never from the stream.
        static void Gardens(TerrainField f, FieldTables c, double ux0, double uz0, double size, long seed, List<Rock> into)
        {
            if (c.cKD == null || c.cX == null || c.cW == null) return;
            int n = c.cX.Length;
            // the Godot chunks whose centre lies in this tile (Unity z = -Godot z)
            var chunks = new Dictionary<(long cx, long cz), List<int>>();
            for (int i = 0; i < n - 1; i++)
            {
                if (c.cKD[i] != TrailCourse.ROCKS) continue;
                long cx = WorldRng.jround(c.cX[i] / CHUNK), cz = WorldRng.jround(c.cZ[i] / CHUNK);
                double ux = cx * CHUNK, uz = -cz * CHUNK;
                if (ux < ux0 || ux >= ux0 + size || uz < uz0 || uz >= uz0 + size) continue;
                if (!chunks.TryGetValue((cx, cz), out var l)) chunks[(cx, cz)] = l = new List<int>();
                l.Add(i);
            }
            foreach (var kv in chunks)
            {
                long cx = kv.Key.cx, cz = kv.Key.cz;
                var rk = new WorldRng(unchecked((int)(cx * 83492791L)) ^ unchecked((int)(cz * 2654435761L)) ^ unchecked((int)(seed * 40503L)) ^ 0x1b873593);
                foreach (int i in kv.Value)
                {
                    double tx = c.cTX[i], tz = c.cTZ[i];
                    double w = c.cW[i] - 0.15;
                    double line_a = Math.Sin(i * 0.23) * w * 0.55;
                    for (int k = 0; k < 4; k++)
                    {
                        double a = (rk.next() * 2 - 1) * w;
                        double u = rk.next() * TrailCourse.STEP;
                        if (Math.Abs(a - line_a) < 0.45 && rk.next() < 0.8) continue;
                        double x = c.cX[i] + tx * u - tz * a;
                        double z = c.cZ[i] + tz * u + tx * a;
                        double h = f.ground(x, z);
                        double r1 = rk.next();
                        double sc = 0.13 + r1 * r1 * 0.34;
                        double sx = sc * (1 + rk.next() * 0.5);
                        double sy = sc * (0.5 + rk.next() * 0.35);
                        double yaw = rk.next() * 6.28;
                        f.biome(x, z);
                        bool dry = f.b_dry > 0.45;
                        uint hsh = unchecked((uint)(i * 2654435761L) ^ (uint)(k * 40503) ^ (uint)seed);
                        byte kind = (byte)(dry || (hsh & 0xff) < 140 ? STONE_A + (int)((hsh >> 8) % 5) : ROCK09);
                        Add(into, x, h - sc * 0.3, z, sx, sy, sc, yaw, kind, dry, sc < 0.2);
                        var last = into[into.Count - 1];
                        last.solid = true;   // (Godot: every garden stone is a collider, the small ones too)
                        into[into.Count - 1] = last;
                    }
                }
            }
        }

        static long Mix(long kx, long kz, long seed, long salt) => unchecked((long)(uint)((uint)(kx * 3266489917L) ^ (uint)(kz * 668265263L) ^ (uint)(seed * 2246822519L) ^ (uint)salt));

        static void Roadside(TerrainField f, double ux0, double uz0, double size, int tries, WorldRng rn, List<Rock> into)
        {
            for (int i = 0; i < tries; i++)
            {
                double x = ux0 + rn.next() * size, z = -(uz0 + rn.next() * size);
                double r = rn.next();
                f.query(x, z);
                if (f.q_d >= TerrainField.QR) continue;
                double o = f.q_d - f.q_w;
                double inner = -0.35 * Math.Min(f.q_w, 1.6);   // small pebbles also on the trail's outer third
                if (o < inner || o > ROADROCK_OUT) continue;
                bool onTrail = o < 0.05;
                double patch = 0.35 + 0.9 * Sm(-0.3, 0.3, f.n(x - 517, z + 233, I38));
                double peak = 1.0 - 0.75 * Sm(0.3, 3.5, o);
                if (r > 0.55 * patch * peak) continue;
                if (f.jump_mask(x, z) > 0.05) continue;
                double h = Spot(f, x, z, TerrainField.WATER + 0.3);
                if (double.IsNaN(h)) continue;
                f.biome(x, z);
                bool dry = f.b_dry > 0.45;
                if (!onTrail && rn.next() < 0.22)
                {
                    double sc = 0.1 + rn.next() * rn.next() * 0.32;
                    Add(into, x, h - sc * 0.3, z, sc * (1.0 + rn.next() * 0.5), sc * 0.65, sc, rn.next() * 6.28, (byte)(STONE_A + (int)(rn.next() * 5) % 5), dry, false);
                }
                int n = 2 + (int)(rn.next() * 6);
                for (int k = 0; k < n; k++)
                {
                    double sc = (0.025 + rn.next() * rn.next() * 0.1) * (onTrail ? 0.6 : 1.0);
                    double a = rn.next() * 6.28;
                    double d = 0.1 + rn.next() * (onTrail ? 0.35 : 0.6);
                    double px = x + Math.Cos(a) * d, pz = z + Math.Sin(a) * d;
                    if (!onTrail && f.trail(px, pz) > 0.5) continue;
                    Pebble(f, into, px, pz, sc, rn, dry);
                }
            }
        }

        static void Pebble(TerrainField f, List<Rock> into, double x, double z, double sc, WorldRng rn, bool dry)
            => Add(into, x, f.height(x, z) - sc * 0.3, z, sc * 1.3, sc * 0.7, sc, rn.next() * 6.28, (byte)(STONE_A + (int)(rn.next() * 5) % 5), dry, true);

        static void Brink(TerrainField f, double ux0, double uz0, double size, int tries, WorldRng rn, List<Rock> into)
        {
            var boulders = new List<(double x, double z)>();
            for (int i = 0; i < tries; i++)
            {
                double x = ux0 + rn.next() * size, z = -(uz0 + rn.next() * size);
                double r = rn.next();
                f.query(x, z);
                if (f.q_d >= TerrainField.QR) continue;
                double o = f.q_d - f.q_w;
                if (o < 0.8 || o > 3.5) continue;
                // patchy: stretches with a cluster of stones, stretches with none (Godot's 0.35 floor lined the whole trail
                // with an even border of stones), and each side on its own
                f.query(x, z);
                double sideN = f.q_a < 0.0 ? 113.0 : -71.0;
                double patch = 1.3 * Sm(0.0, 0.45, f.n(x + 271 + sideN, z - 659, I38) + 0.3 * f.n(x - 37, z + 91, 1.0 / 9.0));
                double peak = 1.0 - 0.7 * Sm(1.4, 3.5, o);
                if (r > 1.4 * patch * peak) continue;
                if (f.trail(x, z) > 0.02) continue;
                if (f.jump_mask(x, z) > 0.0) continue;
                double h = Spot(f, x, z, TerrainField.WATER + 0.4);
                if (double.IsNaN(h)) continue;
                double big = 0.6 + rn.next() * rn.next() * 1.1 * (0.4 + 0.6 * Sm(0.8, 1.8, o));
                big = Math.Min(big, Math.Max((o - BRINK_CLEAR) / 0.95, Math.Min(0.3, (o - BRINK_CLEAR_LOW) / 0.95)));
                if (big < 0.03) continue;
                double tall = 1.0;
                double rocky = Sm(0.15, 0.45, f.n(x - 1913, z + 877, 1.0 / 210.0));   // rocky stretches of the trail
                big = Math.Min(big, 0.55 + 0.6 * rocky);   // (outside rocky stretches no near-boulder-sized brink stones either)
                if (o > 2.4 && rocky > 0.0 && rn.next() < BOULDER_CHANCE * rocky)
                {
                    bool spaced = true;
                    foreach (var b in boulders) if ((b.x - x) * (b.x - x) + (b.z - z) * (b.z - z) < BOULDER_GAP * BOULDER_GAP) { spaced = false; break; }
                    if (!spaced) continue;
                    big = 1.1 + rn.next() * rn.next() * 1.1;
                    if (o - big * 0.95 < BRINK_CLEAR) continue;
                    double fr = big * 0.75;
                    if (f.trail(x + fr, z) > 0.0 || f.trail(x - fr, z) > 0.0 || f.trail(x, z + fr) > 0.0 || f.trail(x, z - fr) > 0.0) continue;
                    tall = 1.2;
                    boulders.Add((x, z));
                }
                f.biome(x, z);
                bool dry = f.b_dry > 0.45;
                Stone(f, into, x, z, h, big, rn, tall, dry);
                int sat = (int)(rn.next() * 3.5);
                for (int k = 0; k < sat; k++)
                {
                    double a = rn.next() * 6.28, d = big * (0.55 + rn.next() * 0.55);
                    double bx = x + Math.Cos(a) * d, bz = z + Math.Sin(a) * d;
                    f.query(bx, bz);
                    if (f.q_d - f.q_w < 0.6 || f.trail(bx, bz) > 0.02 || f.jump_mask(bx, bz) > 0.0) continue;
                    double hb = Spot(f, bx, bz, TerrainField.WATER + 0.4);
                    if (double.IsNaN(hb)) continue;
                    double bsc = big * (0.25 + rn.next() * 0.4);
                    f.query(bx, bz);
                    if (f.q_d - f.q_w - bsc * 0.95 < (bsc > 0.3 ? BRINK_CLEAR : BRINK_CLEAR_LOW)) continue;
                    Stone(f, into, bx, bz, hb, bsc, rn, 1.0, dry);
                }
                int peb = 2 + (int)(rn.next() * 5);
                for (int k = 0; k < peb; k++)
                {
                    double a = rn.next() * 6.28, d = big * (0.45 + rn.next() * 0.9);
                    double px = x + Math.Cos(a) * d, pz = z + Math.Sin(a) * d;
                    if (f.trail(px, pz) > 0.3) continue;
                    Pebble(f, into, px, pz, 0.03 + rn.next() * rn.next() * 0.09, rn, dry);
                }
            }
        }

        static void Stone(TerrainField f, List<Rock> into, double x, double z, double h, double sc, WorldRng rn, double tall, bool dry)
        {
            double yaw = rn.next() * 6.28;
            if (sc < 0.2)
            {
                Add(into, x, h - sc * 0.2, z, sc * (1.0 + rn.next() * 0.5), sc * (0.65 + rn.next() * 0.4), sc, yaw, (byte)(STONE_A + (int)(rn.next() * 5) % 5), dry, true);
                return;
            }
            byte kind;
            double pick = rn.next();
            if (tall > 1.0) kind = (byte)(dry ? NBOULDER02 : BOULDER01);
            else if (dry || pick < 0.55) kind = (byte)(STONE_A + (int)(rn.next() * 5.0) % 5);
            else kind = ROCK09;
            double u = sc * (0.85 + rn.next() * 0.3);
            // settled into the ground: sunk part of its height (boulders a fifth, stones less), tilted a little off upright
            double sink = tall > 1.0 ? 0.2 : 0.08 + rn.next() * 0.07;
            double tilt = (tall > 1.0 ? 0.18 : 0.12) * rn.next(), ta = rn.next() * 6.28;
            Add(into, x, h - u * tall * sink, z, u * (0.9 + rn.next() * 0.25), u * tall, u, yaw, kind, dry, false);
            var last = into[into.Count - 1];
            last.tiltX = (float)(Math.Cos(ta) * tilt); last.tiltZ = (float)(Math.Sin(ta) * tilt);
            last.solid = true;   // (sc >= 0.2: Godot's brink stones carry a collider)
            into[into.Count - 1] = last;
        }

        static void Add(List<Rock> into, double x, double y, double z, double sx, double sy, double sz, double yaw, byte kind, bool dry, bool pebble)
            => into.Add(new Rock { x = (float)x, y = (float)y, z = (float)z, sx = (float)sx, sy = (float)sy, sz = (float)sz, yaw = (float)yaw, kind = kind, dry = dry, pebble = pebble });
    }
}
